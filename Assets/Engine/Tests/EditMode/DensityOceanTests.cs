using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The ocean biomes on the shipped settings: ten boxes tile the ocean bands by temperature band and depth, the
    ///     floor disks are round and found by the 3 × 3 cell search, and the water plants of the generated sea stand on
    ///     the floor inside the water, kelp ending at least one water voxel below the surface.
    /// </summary>
    public class DensityOceanTests{
        private const int Size = DensityLayout.ChunkSize;
        private const int Height = DensityLayout.Height;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        /// <summary>The temperature bands of the land table, cold to hot, and the ocean of each band.</summary>
        private static readonly float[] BandEdges ={ -1f, -0.28f, -0.087f, 0.087f, 0.28f, 1f };

        private static readonly string[] Bands ={ "Frozen", "Cold", "", "Lukewarm", "Warm" };
        private const float DeepEdge = -0.455f, CoastEdge = -0.19f;

        /// <summary>The coral reef's corner of the warm ocean: warmer, more humid and shallower than these edges.</summary>
        private const float ReefTemperature = 0.33f, ReefHumidity = 0f, ReefContinentalness = -0.42f;

        [Test]
        public void OceanBoxes_TileTheOceanBands(){
            BiomeLayout layout = BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath));
            Assert.IsTrue(BiomeLookupCompiler.TryCompile(layout.Boxes, Allocator.Persistent, out BiomeLookup lookup, out _, out string error), error);
            try{
                Random random = new(7);
                List<string> failures = new();
                for (int i = 0; i < 20000; i++){
                    float[] p = new float[BiomeBox.Parameters];
                    for (int d = 0; d < p.Length; d++) p[d] = random.NextFloat(-1f, 1f);
                    p[BiomeBox.Continentalness] = random.NextFloat(-1f, CoastEdge);
                    int band = 0;
                    while (p[BiomeBox.Temperature] >= BandEdges[band + 1]) band++;
                    string expected = (p[BiomeBox.Continentalness] < DeepEdge ? "Deep" : "") + Bands[band] + "Ocean";
                    if (p[BiomeBox.Temperature] >= ReefTemperature && p[BiomeBox.Humidity] >= ReefHumidity && p[BiomeBox.Continentalness] >= ReefContinentalness)
                        expected = "CoralReef";
                    int box = lookup.Lookup(p);
                    string got = box >= 0 ? layout.NameOf(layout.Boxes[box].Biome) : "none";
                    if (got != expected) failures.Add($"T {p[0]:F3} H {p[1]:F3} C {p[2]:F3}: {got}, expected {expected}");
                }

                Assert.IsEmpty(failures, string.Join("\n", failures.Take(12)));
                int reef = layout.IdOf("CoralReef");
                Assert.GreaterOrEqual(reef, 0, "CoralReef");
                Assert.IsTrue(layout.Biomes[reef].IsWater, "CoralReef is a water biome");
                foreach (string band in Bands)
                foreach (string deep in new[]{ "", "Deep" }){
                    int id = layout.IdOf(deep + band + "Ocean");
                    Assert.GreaterOrEqual(id, 0, deep + band + "Ocean");
                    Assert.IsTrue(layout.Biomes[id].IsWater, $"{deep}{band}Ocean is a water biome");
                }
            }
            finally{
                lookup.Dispose();
            }
        }

        /// <summary>The 3 × 3 cell search finds exactly the columns within reach of some disk centre.</summary>
        [Test]
        public void Disks_AreRoundAndFoundByTheNearCells([Values(2, 4, 6)] int rMax){
            const uint seed = 1337u, salt = 0x1234u;
            const int spacing = 12, rMin = 2;
            const float chance = 0.6f;
            List<(int x, int z, int r)> centres = new();
            for (int gx = -8; gx <= 8; gx++)
            for (int gz = -8; gz <= 8; gz++){
                if (Engine.Scripts.WorldGen.Core.Hash.Hash01(gx, gz, seed, salt) >= chance) continue;
                int px = gx * spacing + math.min(spacing - 1, (int)(Engine.Scripts.WorldGen.Core.Hash.Hash01(gx, gz, seed, salt + 1u) * spacing));
                int pz = gz * spacing + math.min(spacing - 1, (int)(Engine.Scripts.WorldGen.Core.Hash.Hash01(gx, gz, seed, salt + 2u) * spacing));
                int r = rMin + math.min(rMax - rMin, (int)(Engine.Scripts.WorldGen.Core.Hash.Hash01(gx, gz, seed, salt + 3u) * (rMax - rMin + 1)));
                centres.Add((px, pz, r));
            }

            int inside = 0;
            for (int x = -80; x < 80; x++)
            for (int z = -80; z < 80; z++){
                bool expected = centres.Any(c => (x - c.x) * (x - c.x) + (z - c.z) * (z - c.z) <= c.r * c.r);
                Assert.AreEqual(expected, SurfaceDisks.Inside(x, z, seed, salt, rMin, rMax, spacing, chance), $"column ({x}, {z})");
                if (expected) inside++;
            }

            Assert.Greater(inside, 0, "some disks");
            Assert.Less(inside, 160 * 160 / 2, "disks cover part of the floor");
        }

        /// <summary>Whether a voxel's shape reaches above its own voxel (a two-block-tall plant).</summary>
        private static bool DrawnTall(Voxel v){
            return v.model && Engine.Scripts.VoxelConfig.Data.Mesh.VoxelModel.Parse(v.model.text, v.model.name).Top > 1.001f;
        }

        /// <summary>
        ///     The ocean and coast chunks of the fixture: every water plant stands in water below the surface, on the floor
        ///     or on its own stack; a kelp stack ends with its top under at least one water voxel; seagrass and kelp grow. A plant drawn two
        ///     voxels tall has water in the voxel above it.
        /// </summary>
        [Test]
        public void WaterPlants_StandInTheWaterBelowTheSurface(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            FixtureVoxelIds ids = new();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            try{
                cfg.Seed = DensityFixture.Seed;
                ids = DensityFixture.UseShippedSurface(ref cfg, graph);
                int water = ids.ByName("std:Water"), kelp = ids.ByName("std:Kelp"), kelpTop = ids.ByName("std:KelpTop");
                int waterLevel = cfg.WaterLevel;
                Dictionary<string, int> counts = new();
                List<string> failures = new();
                IEnumerable<int2> chunks = DensityFixture.Chunks(DensityChunkClass.Ocean).Concat(DensityFixture.Chunks(DensityChunkClass.Coast));
                foreach (int2 chunk in chunks){
                    using DensityProbeResult p = DensityProbe.Run(graph, cfg, chunk * Size);
                    for (int c = 0; c < Size * Size; c++)
                    for (int y = 1; y < Height - 1; y++){
                        ushort id = p.Voxels[c * Height + y];
                        Voxel v = ids.VoxelOf(id);
                        if (!v || !v.onlyInLiquid) continue;
                        string name = ids.Name(id);
                        // The coral plants grow on the reef templates; Reefs_StayUnderWaterOnShallowFloors checks them.
                        if (name.Contains("Coral")) continue;
                        counts[name] = counts.TryGetValue(name, out int n) ? n + 1 : 1;
                        ushort below = p.Voxels[c * Height + y - 1], above = p.Voxels[c * Height + y + 1];
                        string where = $"chunk {chunk}, column {c}, y {y}: {name}";
                        if (y >= waterLevel) failures.Add($"{where} above the water level {waterLevel}");
                        Voxel under = ids.VoxelOf(below);
                        bool onStack = below == kelp && (id == kelp || id == kelpTop);
                        if (!onStack && (!under || under.onlyInLiquid || below == water)) failures.Add($"{where} stands on {ids.Name(below)}");
                        if (id == kelp && above != kelp && above != kelpTop) failures.Add($"{where} ends without its top ({ids.Name(above)} above)");
                        if (id == kelpTop && (above != water || y > waterLevel - 2)) failures.Add($"{where} reaches the surface ({ids.Name(above)} above)");
                        if (id != kelp && id != kelpTop && above != water && !(above == 0 && y == waterLevel - 1))
                            failures.Add($"{where} under {ids.Name(above)}");
                        if (DrawnTall(v) && above != water) failures.Add($"{where} is drawn two voxels tall under {ids.Name(above)}");
                    }
                }

                TestContext.WriteLine(string.Join(", ", counts.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}")));
                Assert.IsEmpty(failures, $"{failures.Count} misplaced water plants:\n" + string.Join("\n", failures.Take(12)));
                Assert.IsTrue(counts.Keys.Any(k => k.StartsWith("std:Seagrass")), "seagrass grows");
                Assert.IsTrue(counts.ContainsKey("std:KelpTop"), "kelp grows");
            }
            finally{
                cfg.Dispose();
            }
        }

        /// <summary>
        ///     The reefs of the fixture's ocean and coast chunks: every coral voxel lies in the water with at least one water
        ///     voxel above its column's highest coral, no deeper than the shallowest floor a reef may stand on, a coral plant
        ///     stands on a solid voxel (a coral block, or the floor where a head lost a block to it), a wall fan beside one.
        /// </summary>
        [Test]
        public void Reefs_StayUnderWaterOnShallowFloors(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            FixtureVoxelIds ids = new();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            try{
                cfg.Seed = DensityFixture.Seed;
                ids = DensityFixture.UseShippedSurface(ref cfg, graph);
                int water = ids.ByName("std:Water");
                int waterLevel = cfg.WaterLevel;
                // A reef stands on a floor at most MaxReefDepth water voxels deep; a mushroom sinks one layer into it.
                int lowest = waterLevel - 1 - MaxReefDepth - 1 - 1;
                int blocks = 0, plants = 0;
                List<string> failures = new();
                IEnumerable<int2> chunks = DensityFixture.Chunks(DensityChunkClass.Ocean).Concat(DensityFixture.Chunks(DensityChunkClass.Coast));
                foreach (int2 chunk in chunks){
                    using DensityProbeResult p = DensityProbe.Run(graph, cfg, chunk * Size);
                    for (int c = 0; c < Size * Size; c++){
                        int highest = -1;
                        for (int y = 1; y < Height - 1; y++){
                            ushort id = p.Voxels[c * Height + y];
                            string name = ids.Name(id);
                            if (!name.StartsWith("std:Coral") || name.Contains("Dead")) continue;
                            highest = y;
                            string where = $"chunk {chunk}, column {c}, y {y}: {name}";
                            if (y < lowest) failures.Add($"{where} below y {lowest}");
                            if (!name.StartsWith("std:CoralBlock")){
                                plants++;
                                ushort under = p.Voxels[c * Height + y - 1];
                                if (!name.StartsWith("std:CoralWallFan") && !IsSolid(under, ids)) failures.Add($"{where} stands on {ids.Name(under)}");
                                if (name.StartsWith("std:CoralWallFan") && !BesideSolid(p.Voxels, c, y, ids)) failures.Add($"{where} hangs on nothing");
                            }
                            else blocks++;
                        }

                        if (highest >= 0 && (highest > waterLevel - 2 || p.Voxels[c * Height + highest + 1] != water))
                            failures.Add($"chunk {chunk}, column {c}: the highest coral at y {highest} has {ids.Name(p.Voxels[c * Height + highest + 1])} above");
                    }
                }

                TestContext.WriteLine($"coral blocks {blocks}, coral plants {plants}");
                Assert.IsEmpty(failures, $"{failures.Count} misplaced coral voxels:\n" + string.Join("\n", failures.Take(12)));
                Assert.Greater(blocks, 0, "reefs grow in the fixture's warm shallow ocean");
                Assert.Greater(plants, 0, "the reefs carry coral plants");
            }
            finally{
                cfg.Dispose();
            }
        }

        /// <summary>The deepest floor, in water voxels above it, a reef may stand on (the reef rules' MinHeightAboveWater).</summary>
        private const int MaxReefDepth = 21;

        /// <summary>A voxel a coral plant can stand or hang on: one with collision that is not a water plant.</summary>
        private static bool IsSolid(ushort id, FixtureVoxelIds ids){
            Voxel v = ids.VoxelOf(id);
            return v && v.collision && !v.onlyInLiquid;
        }

        /// <summary>
        ///     Whether a solid voxel (a coral block, or the floor where a reef stands in a dip) lies beside (x ± 1 or z ± 1,
        ///     inside the chunk) the voxel at column c, height y.
        /// </summary>
        private static bool BesideSolid(NativeArray<ushort> voxels, int c, int y, FixtureVoxelIds ids){
            int x = c / Size, z = c % Size;
            int2[] sides ={ new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };
            foreach (int2 d in sides){
                int nx = x + d.x, nz = z + d.y;
                // A side outside the chunk cannot be read here; count it as held.
                if (nx < 0 || nz < 0 || nx >= Size || nz >= Size) return true;
                if (IsSolid(voxels[(nx * Size + nz) * Height + y], ids)) return true;
            }

            return false;
        }
    }
}
