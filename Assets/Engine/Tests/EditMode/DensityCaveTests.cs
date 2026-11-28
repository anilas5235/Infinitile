using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The caves, ores and bedrock of WorldGen v2 (§10, phase V6a) on the shipped graph and the shipped settings:
    ///     the cave pass against the full lattice (W2-DEN-03, the interval skip is exact), the carving and fluid rules
    ///     (W2-CAV-01, W2-FLD-02, W2-FLD-03), bedrock (W2-CAV-06), ores and rock deposits on their host only
    ///     (W2-CAV-05), passable tunnels (W2-CAV-04) and the cave cells (W2-CAV-08).
    /// </summary>
    public class DensityCaveTests{
        private const int Height = DensityLayout.Height;
        private const int Size = DensityLayout.ChunkSize;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private FixtureVoxelIds _ids;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _ids = new FixtureVoxelIds();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _worldGen, _graph);
            Assert.IsTrue(_worldGen.Caves.Enabled, "the shipped settings carve caves");
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        /// <summary>Two chunks per class of the benchmark fixture (the tall massif among them, DEC-227), as block origins.</summary>
        private static IEnumerable<int2> SomeChunks(){
            return DensityFixture.Classes.SelectMany(c => DensityFixture.Chunks(c).Take(2)).Select(c => c * Size);
        }

        private static IEnumerable<int2> AllChunks(){
            return DensityFixture.AllChunks().Select(e => e.Chunk * Size);
        }

        private WorldGenConfig WithoutCaves(){
            WorldGenConfig w = _worldGen;
            w.Caves.Enabled = false;
            return w;
        }

        private static int Index(int x, int y, int z){
            return (x * Size + z) * Height + y;
        }

        #region The cave pass against the full lattice

        /// <summary>
        ///     Every voxel of the chunk carved exactly where the full lattice says (W2-DEN-03): terrain of the uncarved
        ///     chunk, above y 2, below the water margin and with cave density ≤ 0, lava at y ≤ LavaLevel, everything else
        ///     unchanged. The full lattice computes every corner and every voxel, so the interval skip of the cave pass
        ///     (AD-57) must drop only blocks that carve nothing.
        /// </summary>
        [Test]
        public void CavePass_EqualsTheFullLattice([ValueSource(nameof(SomeChunks))] int2 origin){
            AssertExact(_graph, origin);
        }

        /// <summary>
        ///     The same where cave_density has no instruction to watch: the output is one interpolated node (a marker), or
        ///     a min reads a marker directly (the first tunnel option of DEC-143). Runs on the interpreter.
        /// </summary>
        [TestCase("tunnels_whole")]
        [TestCase("cave_mixed")]
        public void CavePass_EqualsTheFullLattice_WithMarkerTerms(string output){
            const string whole = "\"tunnels_whole\": { \"op\": \"interpolated\", \"cellHeight\": 8, \"in\": { \"op\": \"sub\", \"a\": { \"op\": \"max\", " +
                                 "\"a\": { \"op\": \"abs\", \"in\": { \"op\": \"fbm\", \"noise\": \"tunnel_a\" } }, \"b\": { \"op\": \"abs\", \"in\": { \"op\": \"fbm\", \"noise\": \"tunnel_b\" } } }, \"b\": 0.182 } },";
            const string mixed = "\"cave_mixed\": { \"op\": \"min\", \"a\": { \"op\": \"min\", \"a\": \"caverns\", \"b\": \"tunnels_whole\" }, \"b\": \"lava_pockets\" },";
            string json = ShippedNoiseGraph.LoadJson();
            Assert.IsTrue(json.Contains("\"cave_density\": \"cave_density\""), "the shipped graph outputs its cave_density node");
            json = json.Replace("\"nodes\": {", "\"nodes\": { " + whole + " " + mixed)
                .Replace("\"cave_density\": \"cave_density\"", $"\"cave_density\": \"{output}\"");
            GraphCompileResult r = GraphCompiler.Compile(json, output + ".json");
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            foreach (int2 origin in SomeChunks().Take(3)) AssertExact(graph, origin);
        }

        private void AssertExact(CompiledNoiseGraph graph, int2 origin){
            using DensityProbeResult plain = DensityProbe.Run(graph, WithoutCaves(), origin, DensityChunk.PassTerrain);
            using DensityProbeResult carved = DensityProbe.Run(graph, _worldGen, origin, DensityChunk.PassTerrain);
            using GraphRegionResult full = GraphEvaluator.EvaluateRegion(graph, _worldGen.Seed, origin, new int2(Size, Size), true, false, true);
            int output = graph.Output(GraphOutputs.CaveDensity).VoxelOutput;
            Assert.GreaterOrEqual(output, 0, "cave_density is a voxel output");
            int waterLevel = math.clamp(_worldGen.WaterLevel, 0, Height), margin = _worldGen.CaveWaterMargin, lavaLevel = _worldGen.Caves.LavaLevel;
            long carvedVoxels = 0;
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                int top = plain.Heightmap[x * Size + z];
                Assert.AreEqual(top, carved.Heightmap[x * Size + z], "the heightmap is taken before the carve");
                int keepFrom = margin > 0 && top < waterLevel - 1 ? top - margin + 1 : Height;
                for (int y = 0; y < Height; y++){
                    byte before = plain.Solid[Index(x, y, z)];
                    Assert.LessOrEqual(before, 1, "without caves nothing is carved");
                    float d = full.Voxel(output, x, y, z);
                    bool carve = before == 1 && y > CavePass.FloorY && y < keepFrom && d <= 0f;
                    byte expected = carve ? (byte)(y <= lavaLevel ? 3 : 2) : before;
                    byte actual = carved.Solid[Index(x, y, z)];
                    if (actual != expected)
                        Assert.Fail($"voxel ({origin.x + x}, {y}, {origin.y + z}) is class {actual}, the full lattice gives {expected} (cave density {d:R}).");
                    if (carve) carvedVoxels++;
                }
            }

            CaveWorkCounters c = carved.Counters.Caves;
            TestContext.WriteLine($"chunk {origin}: {carvedVoxels} carved; blocks {c.Blocks} → {c.BlocksAfterBounds} → {c.BlocksEvaluated}, {c.Corners} corners");
            Assert.AreEqual(carvedVoxels, c.CarvedVoxels + c.LavaVoxels, "the counters count every carved voxel");
            Assert.Greater(carvedVoxels, 0, "the chunk holds caves");
        }

        #endregion

        #region Rules

        /// <summary>
        ///     Over the fixture's 48 chunks: no water or ice voxel of the uncarved chunk changes (W2-FLD-02), nothing is
        ///     carved at y ≤ 2 (W2-CAV-01), every carved voxel at y ≤ LavaLevel is lava, lava lies nowhere else and carved voxels above it are air
        ///     (W2-FLD-03), y 0 is bedrock (W2-CAV-06), and the chunks hold caves and lava.
        /// </summary>
        [Test]
        public void Caves_KeepTheFluidAndBedrockRules(){
            ushort water = _worldGen.WaterVoxel, ice = _worldGen.IceVoxel, lava = _worldGen.Caves.LavaVoxel, bedrock = _worldGen.Caves.BedrockVoxel;
            Assert.AreNotEqual(0, lava, "lava resolves");
            Assert.AreNotEqual(0, bedrock, "bedrock resolves");
            int lavaLevel = _worldGen.Caves.LavaLevel;
            long carvedVoxels = 0, lavaVoxels = 0, openings = 0, waterWalls = 0, sideWalls = 0, flooded = 0;
            foreach (int2 origin in AllChunks()){
                using DensityProbeResult plain = DensityProbe.Run(_graph, WithoutCaves(), origin);
                using DensityProbeResult carved = DensityProbe.Run(_graph, _worldGen, origin);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, top = plain.Heightmap[c];
                    string where = $"chunk {origin} column ({x}, {z})";
                    Assert.AreEqual(bedrock, carved.Voxels[c * Height], where + ": y 0 is bedrock");
                    for (int y = 0; y < Height; y++){
                        int i = Index(x, y, z);
                        ushort before = plain.Voxels[i], after = carved.Voxels[i];
                        byte cls = carved.Solid[i];
                        if (before == water || (ice != 0 && before == ice)) Assert.AreEqual(before, after, $"{where} y {y}: water is never carved");
                        if (after == lava){
                            lavaVoxels++;
                            Assert.LessOrEqual(y, lavaLevel, $"{where}: lava at y {y}");
                        }

                        if (cls < 2) continue;
                        carvedVoxels++;
                        Assert.Greater(y, CavePass.FloorY, $"{where}: carved at y {y}");
                        if (cls == CavePass.Flooded){
                            // The sea rule (§9.1): flooded voxels are water, below the water level and above the lava.
                            flooded++;
                            Assert.AreEqual(water, after, $"{where} y {y}: a flooded voxel is water, not {_ids.Name(after)}");
                            Assert.Less(y, _worldGen.WaterLevel, $"{where}: flooded at y {y}");
                            Assert.Greater(y, lavaLevel, $"{where}: flooded at y {y}");
                            continue;
                        }

                        // Above the lava a carved voxel is air, or the layer a surface rule lays on the cave floor below it (snow, litter).
                        bool floorLayer = y > lavaLevel && after != 0 && carved.Solid[i - 1] == 1;
                        if (!floorLayer) Assert.AreEqual(y <= lavaLevel ? lava : (ushort)0, after, $"{where} y {y}: a carved voxel is {(y <= lavaLevel ? "lava" : "air")}, not {_ids.Name(after)}");
                        if (y == top) openings++;
                        if (after != 0) continue;
                        if (y + 1 < Height && carved.Voxels[i + 1] == water) waterWalls++;
                        if ((x > 0 && carved.Voxels[i - Size * Height] == water) || (x < Size - 1 && carved.Voxels[i + Size * Height] == water) ||
                            (z > 0 && carved.Voxels[i - Height] == water) || (z < Size - 1 && carved.Voxels[i + Height] == water)) sideWalls++;
                    }
                }
            }

            TestContext.WriteLine($"{carvedVoxels} carved voxels ({lavaVoxels} lava), {openings} columns open at their surface, {waterWalls} water voxels over carved air, {sideWalls} carved air voxels beside water, {flooded} flooded by the sea rule");
            Assert.Greater(carvedVoxels, 100000, "the chunks hold caves");
            Assert.Greater(lavaVoxels, 100, "the chunks hold lava");
            Assert.Greater(openings, 0, "some cave opens to the sky");
        }

        /// <summary>
        ///     Against the same chunks without ore rules, every changed voxel is the ore of a rule whose host the voxel
        ///     was and whose range holds its y (W2-CAV-05); ores never replace carved voxels; every deposit and the coal
        ///     appear.
        /// </summary>
        [Test]
        public void Ores_ReplaceOnlyTheirHostInTheirRange(){
            OreRuleDef[] rules = _worldGen.Caves.Ores.ToArray();
            Assert.GreaterOrEqual(rules.Length, 14, "the shipped v2 ore and deposit rules resolve (DensityOres)");
            Assert.IsTrue(rules.Any(r => r.Shape == OreShape.Blob), "the rock deposits are blobs (DEC-191)");
            WorldGenConfig withoutOres = _worldGen;
            withoutOres.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            Dictionary<ushort, long> placed = new();
            try{
                foreach (int2 origin in AllChunks().Where((_, k) => k % 3 == 0)){
                    using DensityProbeResult plain = DensityProbe.Run(_graph, withoutOres, origin);
                    using DensityProbeResult ores = DensityProbe.Run(_graph, _worldGen, origin);
                    for (int i = 0; i < plain.Voxels.Length; i++){
                        ushort before = plain.Voxels[i], after = ores.Voxels[i];
                        if (before == after) continue;
                        int y = i % Height;
                        string where = $"chunk {origin} voxel {i / Height} y {y}: {_ids.Name(before)} → {_ids.Name(after)}";
                        Assert.AreNotEqual(0, before, where + " (an ore in air)");
                        Assert.IsTrue(rules.Any(r => r.Ore == after && r.Host == before && y >= r.MinY && y <= r.MaxY), where);
                        placed.TryGetValue(after, out long n);
                        placed[after] = n + 1;
                    }
                }
            }
            finally{
                withoutOres.Caves.Ores.Dispose();
            }

            TestContext.WriteLine(string.Join(", ", placed.OrderByDescending(kv => kv.Value).Select(kv => $"{_ids.Name(kv.Key)} {kv.Value}")));
            foreach (string name in new[]{ "std:Granite", "std:Diorite", "std:Andesite", "std:Marble", "std:StoneCoalOre" }){
                int id = _ids.ByName(name);
                Assert.IsTrue(placed.ContainsKey((ushort)id), $"no {name} in the chunks");
            }
        }

        /// <summary>
        ///     The caves are passable (W2-CAV-04): nearly every carved air voxel lies in a 2 × 2 × 2 cube of carved air,
        ///     so the interpolation leaves no beads and no slits.
        /// </summary>
        [Test]
        public void Caves_ArePassable(){
            long air = 0, inCube = 0;
            foreach (int2 origin in AllChunks().Where((_, k) => k % 2 == 0)){
                using DensityProbeResult carved = DensityProbe.Run(_graph, _worldGen, origin, DensityChunk.PassTerrain);
                NativeArray<byte> s = carved.Solid;
                bool Open(int x, int y, int z){
                    return x >= 0 && z >= 0 && x < Size && z < Size && y >= 0 && y < Height && s[Index(x, y, z)] >= 2;
                }

                for (int x = 1; x < Size - 1; x++)
                for (int z = 1; z < Size - 1; z++)
                for (int y = 1; y < Height - 1; y++){
                    if (s[Index(x, y, z)] != 2) continue;
                    air++;
                    bool found = false;
                    for (int dx = -1; dx <= 0 && !found; dx++)
                    for (int dy = -1; dy <= 0 && !found; dy++)
                    for (int dz = -1; dz <= 0 && !found; dz++){
                        bool all = true;
                        for (int k = 0; k < 8 && all; k++) all = Open(x + dx + (k & 1), y + dy + ((k >> 1) & 1), z + dz + (k >> 2));
                        found = all;
                    }

                    if (found) inCube++;
                }
            }

            double share = air > 0 ? (double)inCube / air : 0;
            TestContext.WriteLine($"{inCube} of {air} carved air voxels in a 2 × 2 × 2 cube of carved air ({share:P2})");
            Assert.Greater(air, 10000);
            Assert.GreaterOrEqual(share, 0.95, "the caves are at least 2 blocks wide");
        }

        #endregion

        #region Graph

        /// <summary>
        ///     The shipped cave terms (W2-CAV-08, DEC-155): the caverns and the lava pockets on cells 4 high, the terrain and
        ///     the tunnels' a and b on cells 8 high (the third tunnel option of DEC-143), and no cave marker in the terrain.
        /// </summary>
        [Test]
        public void ShippedCaves_UseTheirCells(){
            Assert.IsTrue(DensityTerrainGraph.TryCreate(_graph, out DensityTerrainGraph terrain, out string error), error);
            Assert.IsTrue(terrain.HasCaves, "the shipped graph has cave_density");
            int[] heights = _graph.Tables.MarkerCellHeights.ToArray();
            CollectionAssert.AreEquivalent(new[]{ 8, 4, 8, 8, 4 }, heights, "terrain 8, caverns 4, tunnels a and b 8, lava pockets 4");
            Assert.AreEqual(0u, terrain.CaveMarkers & (1u << terrain.Marker), "the terrain marker feeds no cave term");
        }

        #endregion
    }
}
