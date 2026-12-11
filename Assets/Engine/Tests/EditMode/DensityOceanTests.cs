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
        ///     Chunks around the frozen band of the fixture seed (the review's open-water spot −640, −128 among them) and two
        ///     Deep Frozen Ocean patches.
        /// </summary>
        private static IEnumerable<int2> FrozenChunks(){
            for (int cx = -24; cx <= -16; cx += 2)
            for (int cz = -8; cz <= 0; cz += 2)
                yield return new int2(cx, cz);
            for (int cx = -86; cx <= -76; cx += 2)
            for (int cz = -46; cz <= -40; cz += 2)
                yield return new int2(cx, cz);
            for (int cx = -82; cx <= -74; cx += 2)
            for (int cz = 18; cz <= 26; cz += 2)
                yield return new int2(cx, cz);
        }

        /// <summary>
        ///     Open water (surface open to the sky above the floor) of each frozen ocean in the sample and how much of it is
        ///     ice; disagreements between the voxels and the column climate go to <paramref name="failures" />.
        /// </summary>
        private static Dictionary<string, (int open, int ice)> FrozenCover(CompiledNoiseGraph graph, in WorldGenConfig cfg, FixtureVoxelIds ids,
            BiomeLayout layout, List<string> failures){
            Dictionary<int, string> frozen = new(){ [layout.IdOf("FrozenOcean")] = "FrozenOcean", [layout.IdOf("DeepFrozenOcean")] = "DeepFrozenOcean" };
            Dictionary<string, (int open, int ice)> cover = new(){ ["FrozenOcean"] = (0, 0), ["DeepFrozenOcean"] = (0, 0) };
            int ice = ids.ByName("std:Ice"), surface = cfg.WaterLevel - 1;
            foreach (int2 chunk in FrozenChunks()){
                using DensityProbeResult p = DensityProbe.Run(graph, cfg, chunk * Size);
                for (int c = 0; c < Size * Size; c++){
                    if (!frozen.TryGetValue(p.Surface[c], out string name) || p.Heightmap[c] >= surface) continue;
                    if (IsBerg(p.Voxels[c * Height + surface], ids)) continue;
                    bool isIce = p.Voxels[c * Height + surface] == ice;
                    (int open, int iced) = cover[name];
                    cover[name] = (open + 1, iced + (isIce ? 1 : 0));
                    if (failures != null && isIce != (p.IceCold[c] != 0))
                        failures.Add($"chunk {chunk}, column {c}: T {p.ColumnTemperature[c]:F3}, ice {isIce}, climate {p.IceCold[c]}");
                }
            }

            return cover;
        }

        /// <summary>Packed or blue ice: only the iceberg templates place them.</summary>
        private static bool IsBerg(int id, FixtureVoxelIds ids){
            return id > 0 && (id == ids.ByName("std:PackedIce") || id == ids.ByName("std:BlueIce"));
        }

        /// <summary>
        ///     The icebergs of the frozen oceans float: every berg column keeps at least one water voxel between its lowest
        ///     berg voxel and the floor, no snow layer lies inside a berg (berg above and below it) except in a notch at the water
        ///     line, where the template leaves air and the sea ice's snow stays, and the bergs that stand at the water line
        ///     replace the snow on the sea ice whatever its height.
        /// </summary>
        [Test]
        public void Icebergs_FloatInTheFrozenOceansAndReplaceTheSnowOnTheIce(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenConfig cfg = ShippedConfig(graph, out FixtureVoxelIds ids);
            try{
                int waterLevel = cfg.WaterLevel, columns = 0, overSnow = 0, notches = 0;
                int maxLayers = math.max(1, (int)cfg.SurfaceRules.IceSnowCover.CoverMax);
                int[] replaced = new int[8];
                List<string> failures = new();
                foreach (int2 chunk in FrozenChunks()){
                    using DensityProbeResult p = DensityProbe.Run(graph, cfg, chunk * Size);
                    for (int c = 0; c < Size * Size; c++){
                        int lowest = -1;
                        for (int y = math.max(1, waterLevel - 40); y < math.min(Height - 1, waterLevel + 40); y++){
                            int id = p.Voxels[c * Height + y];
                            if (!IsBerg(id, ids)) continue;
                            if (lowest < 0) lowest = y;
                            string below = ids.Name(p.Voxels[c * Height + y - 1]);
                            if (below.StartsWith("std:SnowLayer", System.StringComparison.Ordinal) && IsBerg(p.Voxels[c * Height + y - 2], ids)){
                                if (y - 1 == waterLevel) notches++;
                                else failures.Add($"chunk {chunk}, column {c}, y {y}: {below} inside a berg");
                            }
                        }

                        if (lowest < 0) continue;
                        columns++;
                        if (lowest - p.Heightmap[c] < 2)
                            failures.Add($"chunk {chunk}, column {c}: berg bottom {lowest} over floor {p.Heightmap[c]}");
                        int layers = p.IceCold[c] > 1 ? math.min(p.IceCold[c] - 1, maxLayers) : 0;
                        if (layers > 0 && IsBerg(p.Voxels[c * Height + waterLevel], ids)){
                            overSnow++;
                            replaced[math.min(layers, 7)]++;
                        }
                    }
                }

                TestContext.WriteLine($"{columns} berg columns, {notches} water-line notches with snow, {overSnow} at the water line over snowy ice; by snow layers 1…7: " +
                                      string.Join(", ", replaced.Skip(1)));
                Assert.IsEmpty(failures, $"{failures.Count} failures:\n" + string.Join("\n", failures.Take(12)));
                Assert.Greater(columns, 50, "icebergs stand in the frozen oceans of the sample");
                Assert.Greater(overSnow, 0, "some bergs stand on snowy sea ice at the water line");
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

        private static WorldGenConfig ShippedConfig(CompiledNoiseGraph graph, out FixtureVoxelIds ids){
            ids = new FixtureVoxelIds();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            cfg.Seed = DensityFixture.Seed;
            ids = DensityFixture.UseShippedSurface(ref cfg, graph);
            return cfg;
        }

        /// <summary>
        ///     The frozen oceans freeze from their band edge with wide leads: over open water of a Frozen or Deep Frozen Ocean
        ///     surface the top water voxel is ice exactly where the column's climate says so, and about three quarters of it is.
        /// </summary>
        [Test]
        public void FrozenOceans_FreezeFromTheirBandEdgeWithLeads(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenConfig cfg = ShippedConfig(graph, out FixtureVoxelIds ids);
            try{
                BiomeLayout layout = BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath));
                List<string> failures = new();
                Dictionary<string, (int open, int ice)> cover = FrozenCover(graph, cfg, ids, layout, failures);
                foreach ((string name, (int open, int ice)) in cover)
                    TestContext.WriteLine($"{name}: {open} open-water columns, {ice} ice ({(open > 0 ? 100f * ice / open : 0f):F1} %)");
                Assert.IsEmpty(failures, $"{failures.Count} columns disagree with the climate:\n" + string.Join("\n", failures.Take(12)));
                (int fOpen, int fIce) = cover["FrozenOcean"];
                Assert.Greater(fOpen, 500, "the sample holds frozen ocean");
                Assert.That(fIce / (float)fOpen, Is.InRange(0.65f, 0.85f), "about three quarters of the frozen ocean's water is ice");
                (int dOpen, int dIce) = cover["DeepFrozenOcean"];
                if (dOpen >= 200) Assert.That(dIce / (float)dOpen, Is.InRange(0.65f, 0.9f), "the deep frozen ocean freezes as much or a little more");
            }
            finally{
                cfg.Dispose();
            }
        }

        /// <summary>Chunks whose centre column has a Deep Frozen Ocean surface, on a coarse grid around the origin, for picking a sample.</summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public void DeepFrozenOcean_FindChunks_Report(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenConfig cfg = ShippedConfig(graph, out FixtureVoxelIds _);
            try{
                BiomeLayout layout = BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath));
                int deep = layout.IdOf("DeepFrozenOcean"), frozen = layout.IdOf("FrozenOcean");
                System.Text.StringBuilder sb = new("Deep frozen chunks (cx, cz: deep columns, frozen columns)\n");
                for (int cx = -96; cx <= 96; cx += 6)
                for (int cz = -96; cz <= 96; cz += 6){
                    using DensityProbeResult p = DensityProbe.Run(graph, cfg, new int2(cx, cz) * Size);
                    int d = 0, f = 0;
                    for (int c = 0; c < Size * Size; c++){
                        if (p.Surface[c] == deep) d++;
                        else if (p.Surface[c] == frozen) f++;
                    }

                    if (d > 0) sb.AppendLine($"{cx}, {cz}: {d}, {f}");
                }

                UnityEngine.Debug.Log(sb.ToString());
            }
            finally{
                cfg.Dispose();
            }
        }

        /// <summary>The ice cover of the frozen oceans for a grid of sea-ice temperatures and wobble factors, for tuning.</summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public void FrozenOceans_IceCoverSweep_Report(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenConfig cfg = ShippedConfig(graph, out FixtureVoxelIds ids);
            try{
                BiomeLayout layout = BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath));
                int[] frozen ={ layout.IdOf("FrozenOcean"), layout.IdOf("DeepFrozenOcean") };
                NativeArray<Biome.BiomeDef> defs = cfg.Layout.Defs;
                Biome.BiomeDef[] keep = frozen.Select(i => defs[i]).ToArray();
                System.Text.StringBuilder sb = new("limit wobble  Frozen%  DeepFrozen%\n");
                foreach (float limit in new[]{ -0.19f, -0.22f, -0.25f, -0.28f })
                foreach (float wobble in new[]{ 1.5f, 2f, 2.5f, 3f, 3.5f, 4f }){
                    for (int k = 0; k < frozen.Length; k++){
                        Biome.BiomeDef d = keep[k];
                        d.ownSeaIce = 1;
                        d.seaIceTemperature = limit;
                        d.seaIceWobbleExtra = wobble - 1f;
                        defs[frozen[k]] = d;
                    }

                    Dictionary<string, (int open, int ice)> cover = FrozenCover(graph, cfg, ids, layout, null);
                    float Pct((int open, int ice) c) => c.open > 0 ? 100f * c.ice / c.open : float.NaN;
                    sb.AppendLine($"{limit,5:F2} {wobble,5:F1}  {Pct(cover["FrozenOcean"]),6:F1}  {Pct(cover["DeepFrozenOcean"]),6:F1}" +
                                  $"   (open {cover["FrozenOcean"].open} / {cover["DeepFrozenOcean"].open})");
                }

                for (int k = 0; k < frozen.Length; k++) defs[frozen[k]] = keep[k];
                TestContext.WriteLine(sb.ToString());
                UnityEngine.Debug.Log("Ice cover sweep\n" + sb);
            }
            finally{
                cfg.Dispose();
            }
        }
    }
}
