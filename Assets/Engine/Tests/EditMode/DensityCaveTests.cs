using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The caves, ores and bedrock of WorldGen v2 (§10) on the shipped graph and the shipped settings:
    ///     the cave pass against the full lattice (§5.4, the interval skip is exact), the carving and fluid rules
    ///     (§10.1, §9.1), bedrock (§10.7), ores and rock deposits on their host only
    ///     (§10.6), passable tunnels (§10.3) and the cave cells (§10.2).
    /// </summary>
    [Category(TestAreas.Caves)]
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
            // These compare passes on and off; the cave dressing reacts to each (its rows take only the hosts left) and has
            // its own tests (CaveDressTests).
            _worldGen.Caves.Dressing = false;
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

        /// <summary>Caves without the aquifer (§10.8), canyons, the cave carver and the rock skin (§10.17), so every carved voxel keeps the cave pass's class.</summary>
        private WorldGenConfig WithoutAquifers(){
            WorldGenConfig w = _worldGen;
            w.Caves.Aquifers = false;
            w.Caves.Canyons = false;
            w.Caves.Carver = false;
            w.Caves.WaterSkin = float2.zero;
            w.Caves.FloorPools = false;
            return w;
        }

        private static int Index(int x, int y, int z){
            return (x * Size + z) * Height + y;
        }

        #region The cave pass against the full lattice

        /// <summary>
        ///     Every voxel of the chunk carved exactly where the full lattice says (§5.4): terrain of the uncarved
        ///     chunk, above y 2 and with cave density ≤ 0, lava at y ≤ LavaLevel, everything else
        ///     unchanged. The full lattice computes every corner and every voxel, so the interval skip of the cave pass
        ///     (AD-57) must drop only blocks that carve nothing.
        /// </summary>
        [Test]
        public void CavePass_EqualsTheFullLattice([ValueSource(nameof(SomeChunks))] int2 origin){
            AssertExact(_graph, origin, false);
        }

        /// <summary>The same on chunks with halls, so the exact check sees carved voxels.</summary>
        [Test]
        public void CavePass_EqualsTheFullLattice_InHalls([ValueSource(nameof(HallChunks))] int2 origin){
            AssertExact(_graph, origin);
        }

        /// <summary>Block origins of chunks that hold halls on the shipped graph (the hall spots report, seed 1337).</summary>
        private static IEnumerable<int2> HallChunks(){
            return new[]{ new int2(-128, -128), new int2(-160, -64), new int2(-320, 0) }; // (96, 160) held only lava pockets (DEC-288)
        }

        /// <summary>
        ///     The same where cave_density has no instruction to watch: the output is one interpolated node (a marker), or
        ///     a min reads a marker directly (the first tunnel option of DEC-143). In cave_zero the density of every cave
        ///     voxel is exactly 0, which still carves. Runs on the interpreter.
        /// </summary>
        [TestCase("tunnels_whole")]
        [TestCase("cave_mixed")]
        [TestCase("cave_zero")]
        public void CavePass_EqualsTheFullLattice_WithMarkerTerms(string output){
            const string whole = "\"tunnels_whole\": { \"op\": \"interpolated\", \"cellHeight\": 8, \"in\": { \"op\": \"sub\", \"a\": { \"op\": \"max\", " +
                                 "\"a\": { \"op\": \"abs\", \"in\": { \"op\": \"fbm\", \"noise\": \"tunnel_narrow_a\" } }, \"b\": { \"op\": \"abs\", \"in\": { \"op\": \"fbm\", \"noise\": \"tunnel_narrow_b\" } } }, \"b\": 0.182 } },";
            const string mixed = "\"cave_mixed\": { \"op\": \"min\", \"a\": \"caverns\", \"b\": \"tunnels_whole\" },";
            const string zero = "\"cave_zero\": { \"op\": \"max\", \"a\": \"tunnels_whole\", \"b\": 0 },";
            string json = ShippedNoiseGraph.LoadJson();
            Assert.IsTrue(json.Contains("\"cave_density\": \"cave_density\""), "the shipped graph outputs its cave_density node");
            json = json.Replace("\"nodes\": {", "\"nodes\": { " + whole + " " + mixed + " " + zero)
                .Replace("\"cave_density\": \"cave_density\"", $"\"cave_density\": \"{output}\"");
            GraphCompileResult r = GraphCompiler.Compile(json, output + ".json");
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            foreach (int2 origin in SomeChunks().Take(3)) AssertExact(graph, origin);
        }

        /// <returns>The voxels carved in the chunk.</returns>
        private long AssertExact(CompiledNoiseGraph graph, int2 origin, bool requireCaves = true){
            using DensityProbeResult plain = DensityProbe.Run(graph, WithoutCaves(), origin, DensityChunk.PassTerrain);
            using DensityProbeResult carved = DensityProbe.Run(graph, WithoutAquifers(), origin, DensityChunk.PassTerrain);
            using GraphRegionResult full = GraphEvaluator.EvaluateRegion(graph, _worldGen.Seed, origin, new int2(Size, Size), true, false, true);
            int output = graph.Output(GraphOutputs.CaveDensity).VoxelOutput;
            Assert.GreaterOrEqual(output, 0, "cave_density is a voxel output");
            int lavaLevel = _worldGen.Caves.LavaLevel;
            long carvedVoxels = 0;
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                int top = plain.Heightmap[x * Size + z];
                Assert.AreEqual(top, carved.Heightmap[x * Size + z], "the heightmap is taken before the carve");
                for (int y = 0; y < Height; y++){
                    byte before = plain.Solid[Index(x, y, z)];
                    if (before > 1) Assert.Fail($"voxel ({origin.x + x}, {y}, {origin.y + z}) is class {before}: without caves nothing is carved");
                    float d = full.Voxel(output, x, y, z);
                    bool carve = before == 1 && y > CavePass.FloorY && d <= 0f;
                    byte expected = carve ? (byte)(y <= lavaLevel ? 3 : 2) : before;
                    byte actual = carved.Solid[Index(x, y, z)];
                    if (actual != expected)
                        Assert.Fail($"voxel ({origin.x + x}, {y}, {origin.y + z}) is class {actual}, the full lattice gives {expected} (cave density {d:R}).");
                    if (carve) carvedVoxels++;
                }
            }

            CaveWorkCounters c = carved.Counters.Caves;
            TestContext.WriteLine($"chunk {origin}: {carvedVoxels} carved; blocks {c.Blocks} → {c.BlocksAfterBounds} → {c.BlocksEvaluated}, {c.Corners} corners " +
                                  $"({c.TerrainCorners} terrain corners for the cover; the terrain pass computed {carved.Counters.Corners})");
            Assert.AreEqual(carvedVoxels, c.CarvedVoxels + c.LavaVoxels, "the counters count every carved voxel");
            if (requireCaves) Assert.Greater(carvedVoxels, 0, "the chunk holds caves");
            return carvedVoxels;
        }

        #endregion

        #region Galleries (DEC-572)

        /// <summary>The province border's half width in noise units (<see cref="Engine.Scripts.WorldGen.Geology.GeologyLayer.ProvinceBorder" />).</summary>
        private const float Border = 0.02f;

        /// <summary>
        ///     The shipped graph with the galleries as its only cave term: the entrances, halls and tunnels read 1 (never
        ///     carve), so every voxel the cave pass carves is a gallery's. Runs on the interpreter.
        /// </summary>
        private static CompiledNoiseGraph GalleriesOnly(){
            NoiseGraph g = NoiseGraphJson.Parse(ShippedNoiseGraph.LoadJson());
            Assert.IsTrue(g.Nodes.ContainsKey("galleries"), "the shipped graph has the galleries (DEC-572)");
            foreach (string name in new[]{ "cave_entrances_island", "caverns", "tunnels" }){
                Assert.IsTrue(g.Nodes.ContainsKey(name), name);
                g.Nodes[name] = new GraphNodeDefinition{ Name = name, Fields = new Dictionary<string, object>{ ["op"] = "const", ["value"] = 1.0 } };
            }

            GraphCompileResult r = GraphCompiler.Compile(NoiseGraphJson.Write(g), "galleries-only.json");
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            return r.Graph;
        }

        /// <summary>
        ///     Block origins of chunks whose 5 × 5 lattice corners all lie well inside the old-sea province
        ///     (<paramref name="inside" />: province_a above the border and province_b below it, so the old-sea weight is 1
        ///     on every voxel) or all well outside it (old-sea weight 0 on every voxel), on a grid of chunks 256 blocks apart.
        /// </summary>
        private List<int2> ProvinceChunks(bool inside, int want){
            List<int2> found = new();
            const int corners = Size / 4 + 1;
            for (int ring = 0; ring <= 24 && found.Count < want; ring++)
            for (int i = -ring; i <= ring && found.Count < want; i++)
            for (int j = -ring; j <= ring && found.Count < want; j++){
                if (math.max(math.abs(i), math.abs(j)) != ring) continue;
                int2 origin = new int2(i, j) * 256;
                int2[] points = new int2[corners * corners];
                for (int cx = 0; cx < corners; cx++)
                for (int cz = 0; cz < corners; cz++)
                    points[cx * corners + cz] = origin + 4 * new int2(cx, cz);
                float[] v = GraphEvaluator.SamplePoints(_graph, _worldGen.Seed, points, new[]{ "province_a", "province_b" }, out _);
                bool all = true;
                for (int p = 0; p < points.Length && all; p++){
                    float a = v[p * 2], b = v[p * 2 + 1];
                    all = inside ? a > Border && b < -Border : a < -Border || b > Border;
                }

                if (all) found.Add(origin);
            }

            Assert.AreEqual(want, found.Count, $"found {found.Count} of {want} chunks {(inside ? "inside" : "outside")} the old sea");
            return found;
        }

        /// <summary>
        ///     The cave pass carves exactly where the full lattice says on old-sea chunks, with the galleries alone (so the
        ///     check sees gallery voxels) and with the shipped graph: the galleries' block skip (the level's interval) is exact.
        /// </summary>
        [Test]
        public void CavePass_EqualsTheFullLattice_InGalleries(){
            using CompiledNoiseGraph galleries = GalleriesOnly();
            long carved = 0;
            foreach (int2 origin in ProvinceChunks(true, 16)){
                long here = AssertExact(galleries, origin, false);
                if (here > 0) AssertExact(_graph, origin, false);
                carved += here;
                if (carved > 2000) break;
            }

            TestContext.WriteLine($"gallery voxels checked {carved}");
            Assert.Greater(carved, 0, "the old-sea chunks hold galleries");
        }

        /// <summary>No gallery outside the old-sea province (DEC-572): chunks with old-sea weight 0 carve nothing with the galleries alone.</summary>
        [Test]
        public void Galleries_StayInTheOldSea(){
            using CompiledNoiseGraph galleries = GalleriesOnly();
            WorldGenConfig w = WithoutAquifers();
            w.Caves.SeaCaves = false;
            foreach (int2 origin in ProvinceChunks(false, 12)){
                using DensityProbeResult r = DensityProbe.Run(galleries, w, origin, DensityChunk.PassTerrain);
                Assert.AreEqual(0, r.Counters.Caves.CarvedVoxels + r.Counters.Caves.LavaVoxels, $"chunk {origin} lies outside the old sea and carves galleries");
            }
        }

        /// <summary>
        ///     The galleries are level walkways at least 2 blocks wide and tall (§10.19): every gallery voxel lies within its
        ///     level's band (L in y 82…122 since DEC-922, half-height at most 3, rough at most 0.9), and every one under the full cover (24
        ///     or more under the top) and away from the chunk's side is walkway (a carved neighbour across x or z and one along
        ///     y) or a niche of the rough wall that touches walkway.
        /// </summary>
        [Test]
        public void Galleries_AreLevelWalkwaysAtLeastTwoBlocksWide(){
            using CompiledNoiseGraph galleries = GalleriesOnly();
            WorldGenConfig w = WithoutAquifers();
            w.Caves.SeaCaves = false;
            long voxels = 0, checkedVoxels = 0, niches = 0;
            List<string> failures = new();
            foreach (int2 origin in ProvinceChunks(true, 16)){
                using DensityProbeResult r = DensityProbe.Run(galleries, w, origin, DensityChunk.PassTerrain);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int top = r.Heightmap[x * Size + z];
                    for (int y = CavePass.FloorY + 1; y < Height; y++){
                        if (r.Solid[Index(x, y, z)] != 2) continue;
                        voxels++;
                        if (y < 78 || y > 126) failures.Add($"({origin.x + x}, {y}, {origin.y + z}): outside the levels' band");
                        if (x < 2 || z < 2 || x > Size - 3 || z > Size - 3 || y > top - 24) continue;
                        checkedVoxels++;
                        if (Walkway(r, x, y, z)) continue;
                        niches++;
                        if (!Walkway(r, x - 1, y, z) && !Walkway(r, x + 1, y, z) && !Walkway(r, x, y, z - 1) && !Walkway(r, x, y, z + 1) &&
                            !Walkway(r, x, y - 1, z) && !Walkway(r, x, y + 1, z))
                            failures.Add($"({origin.x + x}, {y}, {origin.y + z}): neither walkway nor a niche beside it");
                    }
                }

                if (checkedVoxels > 4000) break;
            }

            TestContext.WriteLine($"gallery voxels {voxels}, checked for width {checkedVoxels}, niches of the rough wall {niches}");
            Assert.IsEmpty(failures, $"{failures.Count} gallery voxels:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(checkedVoxels, 0, "the old-sea chunks hold galleries under the cover");
            Assert.Less(niches, checkedVoxels / 20, "the walkway is most of the gallery");
        }

        /// <summary>A carved voxel with a carved neighbour across x or z and one along y.</summary>
        private static bool Walkway(DensityProbeResult r, int x, int y, int z){
            if (r.Solid[Index(x, y, z)] != 2) return false;
            bool side = r.Solid[Index(x - 1, y, z)] == 2 || r.Solid[Index(x + 1, y, z)] == 2 || r.Solid[Index(x, y, z - 1)] == 2 ||
                        r.Solid[Index(x, y, z + 1)] == 2;
            bool up = r.Solid[Index(x, y - 1, z)] == 2 || r.Solid[Index(x, y + 1, z)] == 2;
            return side && up;
        }

        #endregion

        #region Rules

        /// <summary>
        ///     Ice that reaches the open air through ice and water is frozen water; buried ice lenses are rock history (strata).
        /// </summary>
        private static bool FrozenWater(DensityProbeResult r, int x, int y, int z, ushort water, ushort ice){
            while (y < Height && (r.Voxels[Index(x, y, z)] == ice || r.Voxels[Index(x, y, z)] == water)) y++;
            return y >= Height || r.Solid[Index(x, y, z)] == 0;
        }

        /// <summary>
        ///     Over the fixture's 48 chunks: no water or ice voxel of the uncarved chunk changes, nothing is
        ///     carved at y ≤ 2, every carved voxel at y ≤ LavaLevel (10) is lava, lava above it only in an
        ///     aquifer (§10.8) and carved voxels above it air or the aquifer's water, so no pocket remains, y 0 is
        ///     bedrock, and the chunks hold caves and lava.
        /// </summary>
        [Test]
        public void Caves_KeepTheFluidAndBedrockRules(){
            ushort water = _worldGen.WaterVoxel, ice = _worldGen.IceVoxel, lava = _worldGen.Caves.LavaVoxel, bedrock = _worldGen.Caves.BedrockVoxel;
            Assert.AreNotEqual(0, lava, "lava resolves");
            Assert.AreNotEqual(0, bedrock, "bedrock resolves");
            int lavaLevel = _worldGen.Caves.LavaLevel;
            Assert.AreEqual(10, lavaLevel, "carved voxels at y ≤ 10 are lava");
            long carvedVoxels = 0, lavaVoxels = 0, openings = 0, waterWalls = 0, sideWalls = 0, flooded = 0;
            foreach ((DensityProbeResult plain, DensityProbeResult carved) in Probes.Pairs(_graph, WithoutCaves(), _worldGen, AllChunks())){
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, top = plain.Heightmap[c];
                    string where = $"chunk {plain.Origin} column ({x}, {z})";
                    Assert.AreEqual(bedrock, carved.Voxels[c * Height], where + ": y 0 is bedrock");
                    for (int y = 0; y < Height; y++){
                        int i = Index(x, y, z);
                        ushort before = plain.Voxels[i], after = carved.Voxels[i];
                        byte cls = carved.Solid[i];
                        if (before != after && (before == water || (ice != 0 && before == ice && FrozenWater(plain, x, y, z, water, ice))))
                            Assert.Fail($"{where} y {y}: water is never carved, not {_ids.Name(after)}");
                        if (after == lava){
                            lavaVoxels++;
                            if (y > lavaLevel && cls != 3) Assert.Fail($"{where}: lava at y {y} outside an aquifer (class {cls})");
                        }

                        if (cls < 2) continue;
                        carvedVoxels++;
                        if (y <= CavePass.FloorY) Assert.Fail($"{where}: carved at y {y}");
                        if (cls == CavePass.Flooded){
                            // The aquifer (§10.8): flooded voxels are water above the lava; water next to lava is obsidian (section 10.4).
                            flooded++;
                            if (after != _worldGen.Caves.ObsidianVoxel && after != water)
                                Assert.Fail($"{where} y {y}: a flooded voxel is water, not {_ids.Name(after)}");
                            if (y <= lavaLevel) Assert.Fail($"{where}: flooded at y {y}");
                            continue;
                        }

                        if (cls == 3 && y > lavaLevel){
                            if (after != lava) Assert.Fail($"{where} y {y}: an aquifer lava voxel is lava, not {_ids.Name(after)}");
                            continue;
                        }

                        // Above the lava a carved voxel is air, or the layer a surface rule lays on the cave floor below it (snow, litter).
                        bool floorLayer = y > lavaLevel && after != 0 && carved.Solid[i - 1] == 1;
                        if (!floorLayer && after != (y <= lavaLevel ? lava : (ushort)0))
                            Assert.Fail($"{where} y {y}: a carved voxel is {(y <= lavaLevel ? "lava" : "air")}, not {_ids.Name(after)}");
                        if (y == top) openings++;
                        if (after != 0) continue;
                        if (y + 1 < Height && carved.Voxels[i + 1] == water) waterWalls++;
                        if ((x > 0 && carved.Voxels[i - Size * Height] == water) || (x < Size - 1 && carved.Voxels[i + Size * Height] == water) ||
                            (z > 0 && carved.Voxels[i - Height] == water) || (z < Size - 1 && carved.Voxels[i + Height] == water)) sideWalls++;
                    }
                }
            }

            TestContext.WriteLine($"{carvedVoxels} carved voxels ({lavaVoxels} lava), {openings} columns open at their surface, {waterWalls} water voxels over carved air, {sideWalls} carved air voxels beside water, {flooded} flooded by the aquifer");
            Assert.Greater(carvedVoxels, 100000, "the chunks hold caves");
            Assert.Greater(lavaVoxels, 100, "the chunks hold lava");
            // Openings: with tunnels off only the rare entrances open halls to the sky; the cave report counts them per km².
        }

        /// <summary>
        ///     Against the same chunks without ore rules, every changed voxel is the ore of a rule that one of its hosts
        ///     turns into it (§10.6): the voxel itself, or a host an earlier rule put there; within the reach of the
        ///     rule's y range; never in air or water. Every deposit, the tuff and the coal appear, and below the deep
        ///     slate the deep variants.
        /// </summary>
        [Test]
        public void Ores_ReplaceOnlyTheirHostInTheirRange(){
            OreRuleDef[] rules = _worldGen.Caves.Ores.ToArray();
            NativeArray<byte> hostClass = _worldGen.Caves.HostClass;
            Assert.GreaterOrEqual(rules.Length, 30, "the shipped v2 ore and deposit rules resolve (DensityOres)");
            Assert.IsTrue(rules.Any(r => r.Shape == OreShape.Blob), "the rock deposits are blobs");
            Assert.IsTrue(rules.Any(r => r.Shape == OreShape.Cluster && r.Hosts == OreHosts.Rock && r.DeepOre != 0), "the ores are Minecraft clusters with deep variants");
            List<ushort> hosts = new();
            for (int v = 1; v < hostClass.Length; v++)
                if (hostClass[v] != 0) hosts.Add((ushort)v);

            NativeArray<ushort> limeOre = _worldGen.Caves.LimeOre;
            NativeArray<byte> limeRock = _worldGen.Caves.LimeRock;

            bool Made(ushort before, ushort after, int y){
                // A limestone version: only in pale rock, and made like the ore itself in any rock.
                if (Enumerable.Range(1, limeOre.Length - 1).Any(o => limeOre[o] == after))
                    return before < limeRock.Length && limeRock[before] != 0 && Enumerable.Range(1, limeOre.Length - 1).Any(o => limeOre[o] == after && Made(hosts[0], (ushort)o, y));
                foreach (OreRuleDef r in rules){
                    int reach = r.Shape == OreShape.Walk ? 0 : OreVeins.BlobReach(r.VeinSize.y);
                    if (y < r.MinY - reach || y > r.MaxY + reach) continue;
                    if (OreVeins.OreFor(before, r, hostClass) == after) return true;
                    if (hostClass.Length > before && hostClass[before] != 0 && hosts.Any(h => OreVeins.OreFor(h, r, hostClass) == after)) return true;
                }

                return false;
            }

            WorldGenConfig withoutOres = _worldGen;
            withoutOres.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            Dictionary<ushort, long> placed = new();
            try{
                HashSet<(ushort, ushort, int)> made = new();
                foreach ((DensityProbeResult plain, DensityProbeResult ores) in Probes.Pairs(_graph, withoutOres, _worldGen, AllChunks().Where((_, k) => k % 3 == 0))){
                    for (int i = 0; i < plain.Voxels.Length; i++){
                        ushort before = plain.Voxels[i], after = ores.Voxels[i];
                        if (before == after) continue;
                        int y = i % Height;
                        // Each change only once per height: millions of voxels change, in few ways.
                        if (made.Add((before, after, y)) && (before == 0 || before == _worldGen.WaterVoxel || !Made(before, after, y)))
                            Assert.Fail($"chunk {plain.Origin} voxel {i / Height} y {y}: {_ids.Name(before)} -> {_ids.Name(after)}");
                        placed.TryGetValue(after, out long n);
                        placed[after] = n + 1;
                    }
                }
            }
            finally{
                withoutOres.Caves.Ores.Dispose();
            }

            TestContext.WriteLine(string.Join(", ", placed.OrderByDescending(kv => kv.Value).Select(kv => $"{_ids.Name(kv.Key)} {kv.Value}")));
            foreach (string name in new[]{ "std:Granite", "std:Diorite", "std:Andesite", "std:Marble", "std:Tuff", "std:StoneCoalOre", "std:StoneIronBrownOre",
                         "std:DeepSlateIronOre" }){
                int id = _ids.ByName(name);
                Assert.IsTrue(placed.ContainsKey((ushort)id), $"no {name} in the chunks");
            }
        }

        /// <summary>
        ///     A rule with air-exposure discard 1 (Minecraft's buried rows) puts no voxel next to air inside the chunk; the
        ///     same rule without the discard does.
        /// </summary>
        [Test]
        public void Ores_BuriedRuleNeverTouchesAir(){
            OreRuleDef coal = _worldGen.Caves.Ores.ToArray().First(r => r.Shape == OreShape.Cluster);
            coal.Distribution = OreDistribution.Uniform;
            coal.MinY = 3;
            coal.MaxY = 200;
            coal.VeinsPerCell = 6f;
            coal.BiomeMask = uint.MaxValue;
            long exposed0 = Exposed(coal, 0f, out long placed0), exposed1 = Exposed(coal, 1f, out long placed1);
            TestContext.WriteLine($"discard 0: {placed0} placed, {exposed0} next to air; discard 1: {placed1} placed, {exposed1} next to air");
            Assert.Greater(exposed0, 0, "without the discard some ore lies next to a cave");
            Assert.Greater(placed1, 0);
            Assert.AreEqual(0, exposed1, "the buried rule leaves every voxel next to air out");
        }

        private long Exposed(OreRuleDef rule, float discard, out long placed){
            rule.AirExposureDiscard = discard;
            WorldGenConfig one = _worldGen;
            one.Caves.Ores = new NativeArray<OreRuleDef>(new[]{ rule }, Allocator.Persistent);
            long exposed = 0;
            placed = 0;
            try{
                foreach (int2 origin in SomeChunks()){
                    using DensityProbeResult r = DensityProbe.Run(_graph, one, origin);
                    NativeArray<ushort> v = r.Voxels;
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++)
                    for (int y = 1; y < Height - 1; y++){
                        ushort id = v[Index(x, y, z)];
                        if (id != rule.Ore && id != rule.DeepOre) continue;
                        placed++;
                        bool air = v[Index(x, y - 1, z)] == 0 || v[Index(x, y + 1, z)] == 0 || (x > 0 && v[Index(x - 1, y, z)] == 0) ||
                                   (x < Size - 1 && v[Index(x + 1, y, z)] == 0) || (z > 0 && v[Index(x, y, z - 1)] == 0) || (z < Size - 1 && v[Index(x, y, z + 1)] == 0);
                        if (air) exposed++;
                    }
                }
            }
            finally{
                one.Caves.Ores.Dispose();
            }

            return exposed;
        }

        /// <summary>A rule whose biome filter names no biome of the map places nothing; the same rule for every biome places ore.</summary>
        [Test]
        public void Ores_BiomeFilterGatesTheSeedColumn(){
            OreRuleDef rule = _worldGen.Caves.Ores.ToArray().First(r => r.Shape == OreShape.Cluster);
            rule.Distribution = OreDistribution.Uniform;
            rule.MinY = 3;
            rule.MaxY = 300;
            rule.VeinsPerCell = 4f;
            rule.BiomeMask = 1u << 31;
            Exposed(rule, 0f, out long none);
            rule.BiomeMask = uint.MaxValue;
            Exposed(rule, 0f, out long all);
            Assert.AreEqual(0, none, "no vein starts outside the filter's biomes");
            Assert.Greater(all, 0);
        }

        /// <summary>
        ///     The large ore veins (section 10.5): against the same chunks without them, every changed voxel was rock and is
        ///     the ore, deep ore, raw block or filler of a vein type, within that type's y range; both toggle sides' types
        ///     appear, and ore stays the smaller part of a vein (richness 10 to 30 percent of the filled voxels, the third
        ///     type its own), and each type's raw block replaces about its share of the ore.
        /// </summary>
        [Test]
        public void LargeVeins_FillRockWithTheirTypes(){
            CaveConfig c = _worldGen.Caves;
            Assert.IsTrue(c.LargeVeins, "the shipped settings have large veins");
            WorldGenConfig without = _worldGen;
            without.Caves.LargeVeins = false;
            without.Caves.Geodes = false;
            without.Caves.GeodeClusterChance = 0f;
            without.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            WorldGenConfig with = without;
            with.Caves.LargeVeins = true;
            long positiveOre = 0, positiveFill = 0, negativeOre = 0, negativeFill = 0, thirdOre = 0, thirdFill = 0, raw = 0;
            LargeVeinDef third = c.VeinThird;
            Dictionary<ushort, string> rawSpots = new();
            try{
                foreach (int2 origin in AllChunks()){
                    using DensityProbeResult plain = DensityProbe.Run(_graph, without, origin);
                    using DensityProbeResult veins = DensityProbe.Run(_graph, with, origin);
                    for (int i = 0; i < plain.Voxels.Length; i++){
                        ushort before = plain.Voxels[i], after = veins.Voxels[i];
                        if (before == after) continue;
                        int y = i % Height;
                        string where = $"chunk {origin} voxel {i / Height} y {y}: {_ids.Name(before)} -> {_ids.Name(after)}";
                        bool pale = before < c.LimeRock.Length && c.LimeRock[before] != 0;
                        Assert.IsTrue(pale || before < c.HostClass.Length && c.HostClass[before] != 0, where + " (not rock)");
                        bool Lime(ushort ore) => pale && ore < c.LimeOre.Length && c.LimeOre[ore] != 0 && c.LimeOre[ore] == after;
                        if (pale) Assert.IsTrue(after >= c.LimeOre.Length || c.LimeOre[after] == 0, where + " (not the limestone version)");
                        bool inPositive = y >= c.VeinPositive.MinY && y <= c.VeinPositive.MaxY;
                        bool inNegative = y >= c.VeinNegative.MinY && y <= c.VeinNegative.MaxY;
                        bool inThird = third.Active && y >= third.MinY && y <= third.MaxY;
                        if (after != 0 && (after == c.VeinPositive.Raw || after == c.VeinNegative.Raw || after == third.Raw)){
                            raw++;
                            int column = i / Height;
                            rawSpots.TryAdd(after, $"{_ids.Name(after)} at ({origin.x + column / Size}, {y}, {origin.y + column % Size})");
                        }
                        if (inThird && (Lime(third.Ore) || after == third.Ore || after == third.DeepOre || (after == third.Raw && after != 0))) thirdOre++;
                        else if (inThird && after == third.Filler) thirdFill++;
                        else if (inPositive && (Lime(c.VeinPositive.Ore) || after == c.VeinPositive.Ore || after == c.VeinPositive.DeepOre || (after == c.VeinPositive.Raw && after != 0))) positiveOre++;
                        else if (inPositive && after == c.VeinPositive.Filler) positiveFill++;
                        else if (inNegative && (Lime(c.VeinNegative.Ore) || after == c.VeinNegative.Ore || after == c.VeinNegative.DeepOre || (after == c.VeinNegative.Raw && after != 0))) negativeOre++;
                        else if (inNegative && after == c.VeinNegative.Filler) negativeFill++;
                        else Assert.Fail(where + " (not a vein voxel of its range)");
                    }
                }
            }
            finally{
                without.Caves.Ores.Dispose();
            }

            TestContext.WriteLine($"positive: {positiveOre} ore, {positiveFill} filler; negative: {negativeOre} ore, {negativeFill} filler; " +
                                  $"third: {thirdOre} ore, {thirdFill} filler; raw blocks: {raw}; " +
                                  string.Join(", ", rawSpots.Values));
            Assert.Greater(positiveOre, 0, "the positive vein type places ore");
            Assert.Greater(negativeOre, 0, "the negative vein type places ore");
            Assert.Less(positiveOre, positiveFill, "ore is the smaller part of a vein");
            Assert.Less(negativeOre, negativeFill, "ore is the smaller part of a vein");
            if (third.Active && thirdFill > 0)
                Assert.LessOrEqual(thirdOre, (long)math.ceil(thirdFill * third.Richness.y * 1.5f), "the third type keeps to its own richness");
            if (c.VeinPositive.Raw == 0 || c.VeinNegative.Raw == 0) return;
            double expected = (positiveOre + negativeOre + thirdOre) * c.VeinRawChance;
            Assert.Greater(raw, (long)(expected * .5), "raw blocks replace about their share of the ore");
            Assert.Less(raw, (long)math.ceil(expected * 2), "raw blocks replace about their share of the ore");
        }

        /// <summary>
        ///     The third large-vein type (quartz with gold, sections 10.5 and 10.10): in 5 × 5 chunk windows around the shield
        ///     province and two hill spots, every voxel it places lies in a column where its biomes' blend weight or its
        ///     provinces' border weight is above zero, within its y range, and the windows hold some of it. Ore stays the
        ///     smaller part, at about its own richness.
        /// </summary>
        [Test]
        public void LargeVeins_ThirdTypeStaysInItsBiomesAndProvinces(){
            CaveConfig c = _worldGen.Caves;
            LargeVeinDef third = c.VeinThird;
            Assert.IsTrue(third.Active && third.Filtered, "the shipped settings have a filtered third vein type");
            Assert.IsTrue(Engine.Scripts.WorldGen.Biomes.BiomeLocator.FindProvince(_graph, _worldGen.Layout, _worldGen.Seed, int2.zero,
                Engine.Scripts.WorldGen.Geology.Province.Shield, out int2 shield, out _), "no shield province");
            WorldGenConfig without = _worldGen;
            without.Caves.LargeVeins = false;
            without.Caves.Geodes = false;
            without.Caves.GeodeClusterChance = 0f;
            without.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            WorldGenConfig with = without;
            with.Caves.LargeVeins = true;
            long ore = 0, filler = 0, outside = 0, raw = 0;
            string rawSpot = "none";
            List<string> failures = new();
            try{
                foreach (int2 centre in new[]{ shield, new int2(760, -138), new int2(-662, 738) }){
                    int2 o = (int2)math.floor((float2)centre / Size) * Size;
                    for (int i = -2; i <= 2; i++)
                    for (int j = -2; j <= 2; j++){
                        int2 origin = o + new int2(i, j) * Size;
                        using DensityProbeResult plain = DensityProbe.Run(_graph, without, origin);
                        using DensityProbeResult veins = DensityProbe.Run(_graph, with, origin);
                        for (int col = 0; col < DensityLayout.Columns; col++){
                            float presence = Presence(third, veins.BlendBiomes[col], veins.BlendWeights[col], veins.ProvinceWeights[col]);
                            for (int y = third.MinY; y <= math.min(third.MaxY, Height - 1); y++){
                                int k = col * Height + y;
                                ushort after = veins.Voxels[k];
                                if (plain.Voxels[k] == after) continue;
                                bool isOre = (third.Ore < c.LimeOre.Length && c.LimeOre[third.Ore] != 0 && after == c.LimeOre[third.Ore]) || after == third.Ore || after == third.DeepOre || (third.Raw != 0 && after == third.Raw);
                                if (!isOre && after != third.Filler) continue;
                                if (isOre) ore++;
                                else filler++;
                                if (third.Raw != 0 && after == third.Raw && raw++ == 0)
                                    rawSpot = $"{_ids.Name(after)} at ({origin.x + col / Size}, {y}, {origin.y + col % Size})";
                                if (presence > 0f) continue;
                                outside++;
                                if (failures.Count < 10) failures.Add($"chunk {origin} column {col} y {y}: {_ids.Name(after)} outside its biomes and provinces");
                            }
                        }
                    }
                }
            }
            finally{
                without.Caves.Ores.Dispose();
            }

            TestContext.WriteLine($"third vein around the shield {shield} and two hill spots: {ore} ore ({raw} raw, first {rawSpot}), {filler} filler, {outside} outside");
            Assert.IsEmpty(failures, $"{outside} voxels outside:\n" + string.Join("\n", failures));
            Assert.Greater(filler, 0, "the windows hold the third vein type");
            Assert.Less(ore, filler, "ore is the smaller part of a vein");
            Assert.LessOrEqual(ore, (long)math.ceil(filler * third.Richness.y * 1.5f), "the third type keeps to its own richness");
        }

        /// <summary>The larger of the type's biome blend weight and province border weight at one column, as the pass reads it.</summary>
        private static float Presence(in LargeVeinDef type, int4 ids, float4 w, float4 provinces){
            float p = 0f;
            for (int k = 0; k < 4; k++)
                if (ids[k] >= 0 && ids[k] < 32 && (type.BiomeMask & (1u << ids[k])) != 0)
                    p += w[k];
            float q = 0f;
            for (int k = 0; k < 4; k++)
                if ((type.Provinces & (1u << k)) != 0)
                    q += provinces[k];
            return math.max(p, q);
        }

        /// <summary>
        ///     The clusters in the geodes: in voxels that are hollow without them, each with its back on crystal of its own geode's kind,
        ///     in the chance's share of the free places, and with chance 0 none. In the chunk's edge columns the back may lie over the border
        ///     (<see cref="GeodeSeamTests" /> looks there).
        /// </summary>
        [Test]
        public void GeodeClusters_SitOnTheCrystal(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            WorldGenConfig own = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
            own.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref own, _graph);
            own.Caves.Dressing = false;
            CaveConfig c = own.Caves;
            Assert.Greater(c.GeodeClusterChance, 0f);
            WorldGenConfig without = own;
            without.Caves.GeodeChance = math.max(c.GeodeChance, .33f);
            WorldGenConfig with = without;
            without.Caves.GeodeClusterChance = 0f;
            Dictionary<ushort, int> forms = Enumerable.Range(0, ClusterForms.Gypsum * ClusterForms.Count).ToDictionary(k => c.Clusters[k], k => k);
            int3[] back ={ new(0, 0, -1), new(-1, 0, 0), new(0, 0, 1), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0) };
            int clusters = 0, free = 0, atEdge = 0;
            int[] kinds = new int[ClusterForms.Gypsum];
            bool[] isForm = new bool[ushort.MaxValue + 1];
            foreach (ushort id in forms.Keys) isForm[id] = true;
            foreach ((DensityProbeResult plain, DensityProbeResult dressed) in Probes.Pairs(_graph, without, with, AllChunks())){
                int2 origin = plain.Origin;
                for (int i = 0; i < dressed.Voxels.Length; i++){
                    ushort before = plain.Voxels[i], after = dressed.Voxels[i];
                    if (isForm[before]) Assert.Fail("a cluster with chance 0");
                    // The open sky has no crystal beside it.
                    if (before == after && (before != 0 || i % Height >= 200)) continue;
                    int column = i / Height;
                    int3 p = new(column / Size, i % Height, column % Size);
                    bool edge = p.x == 0 || p.x == Size - 1 || p.z == 0 || p.z == Size - 1;
                    if (before == 0 && !edge)
                        foreach (int3 d in back)
                            if (IsCrystal(plain.Voxels[Index(p.x + d.x, p.y + d.y, p.z + d.z)])){
                                free++;
                                break;
                            }

                    if (before == after) continue;
                    string where = $"chunk {origin} {p}: {_ids.Name(before)} -> {_ids.Name(after)}";
                    // The cave decor may take a neighbour's place another way beside a cluster.
                    if (!forms.TryGetValue(after, out int form)) continue;
                    Assert.AreEqual(0, before, where);
                    int3 q = p + back[form % ClusterForms.Count >> 1];
                    if (edge){
                        atEdge++;
                        if (math.any(q.xz < 0) || math.any(q.xz >= Size)) continue;
                    }

                    Assert.AreEqual(c.GeodeCrystals[form / ClusterForms.Count], dressed.Voxels[Index(q.x, q.y, q.z)], where + " (its back is off the crystal)");
                    if (edge) continue;
                    kinds[form / ClusterForms.Count]++;
                    clusters++;
                }
            }

            TestContext.WriteLine($"{clusters} clusters in {free} free places at the crystal ({clusters / (double)free:P0}); by kind {string.Join(", ", kinds)}; {atEdge} more in the edge columns");
            Assert.Greater(atEdge, 0);
            foreach (int n in kinds) Assert.Greater(n, 0);
            Assert.That(clusters / (double)free, Is.InRange(.6 * c.GeodeClusterChance, 1.3 * c.GeodeClusterChance));
            own.Dispose();

            bool IsCrystal(ushort v){
                return v != 0 && (v == c.GeodeCrystals[0] || v == c.GeodeCrystals[1] || v == c.GeodeCrystals[2] || v == c.GeodeCrystals[3]);
            }
        }

        /// <summary>
        ///     Geodes (section 10.5): against the same chunks without them, every changed voxel was rock and is now hollow,
        ///     crystal, middle or outer shell, at most the reach from the geode y range; the chunks hold geodes with all
        ///     three shells, and no hollow voxel lies next to water or lava.
        /// </summary>
        [Test]
        public void Geodes_ShellRockAroundAHollow(){
            CaveConfig c = _worldGen.Caves;
            Assert.IsTrue(c.Geodes, "the shipped settings have geodes");
            WorldGenConfig without = _worldGen;
            without.Caves.Geodes = false;
            without.Caves.GeodeClusterChance = 0f;
            without.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            WorldGenConfig with = without;
            with.Caves.Geodes = true;
            // At least 0.083 per cell, so the fixture keeps its geodes when the shipped chance is tuned down (DEC-327: 0.042).
            with.Caves.GeodeChance = math.max(c.GeodeChance, .083f);
            HashSet<ushort> crystals = new();
            for (int k = 0; k < c.GeodeCrystalCount; k++) crystals.Add(c.GeodeCrystals[k]);
            long hollow = 0, crystal = 0, middle = 0, outer = 0;
            HashSet<ushort> kinds = new();
            try{
                foreach (int2 origin in AllChunks()){
                    using DensityProbeResult plain = DensityProbe.Run(_graph, without, origin);
                    using DensityProbeResult geodes = DensityProbe.Run(_graph, with, origin);
                    NativeArray<ushort> v = geodes.Voxels;
                    for (int i = 0; i < v.Length; i++){
                        ushort before = plain.Voxels[i], after = v[i];
                        if (before == after) continue;
                        int y = i % Height;
                        string where = $"chunk {origin} voxel {i / Height} y {y}: {_ids.Name(before)} -> {_ids.Name(after)}";
                        Assert.IsTrue(before < c.HostClass.Length && c.HostClass[before] != 0, where + " (not rock)");
                        Assert.IsTrue(y >= c.GeodeMinY - 16 && y <= c.GeodeMaxY + 16, where + " (out of the geode range)");
                        if (after == 0){
                            hollow++;
                            int column = i / Height, x = column / Size, z = column % Size;
                            foreach (ushort fluid in new[]{ _worldGen.WaterVoxel, c.LavaVoxel }){
                                bool next = v[Index(x, y - 1, z)] == fluid || v[Index(x, y + 1, z)] == fluid ||
                                            (x > 0 && v[Index(x - 1, y, z)] == fluid) || (x < Size - 1 && v[Index(x + 1, y, z)] == fluid) ||
                                            (z > 0 && v[Index(x, y, z - 1)] == fluid) || (z < Size - 1 && v[Index(x, y, z + 1)] == fluid);
                                Assert.IsFalse(next, where + $" (a hollow next to {_ids.Name(fluid)})");
                            }
                        }
                        else if (crystals.Contains(after)){
                            crystal++;
                            kinds.Add(after);
                        }
                        else if (after == c.GeodeMiddle) middle++;
                        else if (after == c.GeodeOuter) outer++;
                        else Assert.Fail(where + " (not a geode voxel)");
                    }
                }
            }
            finally{
                without.Caves.Ores.Dispose();
            }

            TestContext.WriteLine($"{hollow} hollow, {crystal} crystal ({string.Join(", ", kinds.Select(k => _ids.Name(k)))}), {middle} middle, {outer} outer");
            Assert.Greater(hollow, 0, "the chunks hold a geode hollow");
            Assert.Greater(crystal, 0);
            Assert.Greater(middle, 0);
            Assert.Greater(outer, middle, "the outer shell is the largest");
        }

        /// <summary>
        ///     No lava voxel has water on one of its six sides inside a chunk, with the shipped settings and with a copy whose
        ///     aquifers flood every cell that is not dry (threshold −1, at every level), which holds the most aquifer lava. The
        ///     aquifer holds no water (§10.17), and the rock skin, the sea caves' placement and the floor pools' rock rims keep
        ///     the other water away from lava, so no obsidian is needed; the obsidian rule (section 10.4) stays as a guard.
        /// </summary>
        [Test]
        public void Lava_NeverTouchesWater(){
            CaveConfig c = _worldGen.Caves;
            Assert.AreNotEqual(0, c.ObsidianVoxel, "the shipped settings turn water next to lava into obsidian");
            WorldGenConfig floodAll = _worldGen;
            floodAll.Caves.AquiferFloodThreshold = -1f;
            floodAll.Caves.AquiferWaterMinLevel = int.MinValue;
            CountLavaAndObsidian(_worldGen, out long lavaShipped, out _);
            CountLavaAndObsidian(floodAll, out long lavaFlooded, out long obsidian);
            TestContext.WriteLine($"shipped: {lavaShipped} lava voxels; every aquifer flooded: {lavaFlooded} lava voxels, {obsidian} obsidian");
            Assert.Greater(lavaShipped, 0);
            Assert.Greater(lavaFlooded, lavaShipped, "flooding every aquifer holds more lava");
        }

        private void CountLavaAndObsidian(WorldGenConfig worldGen, out long lavaVoxels, out long obsidian){
            ushort water = worldGen.WaterVoxel, lava = worldGen.Caves.LavaVoxel, obsidianVoxel = worldGen.Caves.ObsidianVoxel;
            lavaVoxels = 0;
            obsidian = 0;
            foreach (int2 origin in AllChunks()){
                using DensityProbeResult r = DensityProbe.Run(_graph, worldGen, origin);
                NativeArray<ushort> v = r.Voxels;
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 1; y < Height - 1; y++){
                    ushort id = v[Index(x, y, z)];
                    if (id == obsidianVoxel) obsidian++;
                    if (id != lava) continue;
                    lavaVoxels++;
                    bool wet = v[Index(x, y - 1, z)] == water || v[Index(x, y + 1, z)] == water || (x > 0 && v[Index(x - 1, y, z)] == water) ||
                               (x < Size - 1 && v[Index(x + 1, y, z)] == water) || (z > 0 && v[Index(x, y, z - 1)] == water) || (z < Size - 1 && v[Index(x, y, z + 1)] == water);
                    Assert.IsFalse(wet, $"chunk {origin}: lava next to water at ({x}, {y}, {z})");
                }
            }
        }

        /// <summary>
        ///     The chunk seams, which the in-chunk passes cannot see: across the +x and +z border of every
        ///     fixture chunk, no lava voxel has water or air beside it in the other chunk. The lava floor lies at y ≤ LavaLevel
        ///     and the aquifer decides only above it, so water meets it inside one column; aquifer lava keeps rock
        ///     beside water and air through its predicted neighbours (§10.8); a geode hollow on a chunk
        ///     edge at or below the lava level stays crystal (AD-58).
        /// </summary>
        [Test]
        public void Lava_NeverMeetsWaterOrAirAcrossAChunkSeam(){
            SeamCounts s = new();
            foreach (int2 origin in AllChunks()){
                using DensityProbeResult a = DensityProbe.Run(_graph, _worldGen, origin);
                using (DensityProbeResult east = DensityProbe.Run(_graph, _worldGen, origin + new int2(Size, 0))) CheckSeam(a, east, true, s);
                using (DensityProbeResult north = DensityProbe.Run(_graph, _worldGen, origin + new int2(0, Size))) CheckSeam(a, north, false, s);
            }

            TestContext.WriteLine(s.Summary);
            Assert.IsEmpty(s.Failures, string.Join("\n", s.Failures.Take(10)));
            Assert.Greater(s.LavaSeamVoxels, 0, "the seams cross lava");
        }

        /// <summary>
        ///     Where geode crystal faces lava across a chunk seam (the hollow voxels the seam rule keeps crystal, AD-58) in
        ///     <c>Temp/geode-lava-seams.size</c>² chunks (default 24²) around the origin, seed 1337: spots to look at in
        ///     the game, written to <c>Temp/geode-lava-seams.txt</c>. Asserts the seam rule of
        ///     <see cref="Lava_NeverMeetsWaterOrAirAcrossAChunkSeam" /> over the whole area as well.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        [Timeout(3600000)]
        public void GeodeLavaSeams_Report(){
            int n = System.IO.File.Exists("Temp/geode-lava-seams.size") ? int.Parse(System.IO.File.ReadAllText("Temp/geode-lava-seams.size").Trim()) : 24;
            SeamCounts s = new();
            DensityProbeResult[] previous = new DensityProbeResult[n], current = new DensityProbeResult[n];
            try{
                for (int cz = 0; cz < n; cz++){
                    for (int cx = 0; cx < n; cx++){
                        current[cx] = DensityProbe.Run(_graph, _worldGen, new int2(cx - n / 2, cz - n / 2) * Size);
                        if (cx > 0) CheckSeam(current[cx - 1], current[cx], true, s);
                        if (cz > 0) CheckSeam(previous[cx], current[cx], false, s);
                    }

                    if (cz > 0)
                        foreach (DensityProbeResult p in previous)
                            p.Dispose();
                    (previous, current) = (current, previous);
                }
            }
            finally{
                foreach (DensityProbeResult p in previous) p?.Dispose();
            }

            string text = $"{n}² chunks around the origin, seed {DensityFixture.Seed}: {s.Summary}\n" +
                          string.Join("\n", s.Spots.Select(p => $"crystal at seam next to lava: tp {p.x} {p.y} {p.z}"));
            System.IO.Directory.CreateDirectory("Temp");
            System.IO.File.WriteAllText("Temp/geode-lava-seams.txt", text);
            TestContext.WriteLine(text);
            Assert.IsEmpty(s.Failures, string.Join("\n", s.Failures.Take(10)));
        }

        private class SeamCounts{
            public long LavaSeamVoxels, SeamCrystals;
            public readonly List<string> Failures = new();
            public readonly List<int3> Spots = new();

            public string Summary => $"{LavaSeamVoxels} lava voxels on a seam, {SeamCrystals} geode crystals facing lava across it, {Failures.Count} lava voxels facing water or air";
        }

        /// <summary>Compares the last layer of <paramref name="a" /> with the first of <paramref name="b" />, its +x (or +z) neighbour.</summary>
        private void CheckSeam(DensityProbeResult a, DensityProbeResult b, bool alongX, SeamCounts s){
            CaveConfig c = _worldGen.Caves;
            ushort lava = c.LavaVoxel, water = _worldGen.WaterVoxel;
            for (int k = 0; k < Size; k++)
            for (int y = 0; y < Height; y++){
                int ia = alongX ? Index(Size - 1, y, k) : Index(k, y, Size - 1), ib = alongX ? Index(0, y, k) : Index(k, y, 0);
                ushort va = a.Voxels[ia], vb = b.Voxels[ib];
                if (va != lava && vb != lava) continue;
                s.LavaSeamVoxels++;
                bool aLava = va == lava;
                ushort other = aLava ? vb : va;
                int2 at = aLava ? a.Origin + (alongX ? new int2(Size - 1, k) : new int2(k, Size - 1)) : b.Origin + (alongX ? new int2(0, k) : new int2(k, 0));
                if (other == water || other == 0) s.Failures.Add($"lava at ({at.x}, {y}, {at.y}) faces {(other == 0 ? "air" : "water")} across the seam");
                for (int g = 0; g < c.GeodeCrystalCount; g++)
                    if (other == c.GeodeCrystals[g]){
                        s.SeamCrystals++;
                        int2 crystal = aLava ? b.Origin + (alongX ? new int2(0, k) : new int2(k, 0)) : a.Origin + (alongX ? new int2(Size - 1, k) : new int2(k, Size - 1));
                        s.Spots.Add(new int3(crystal.x, y, crystal.y));
                    }
            }
        }

        /// <summary>
        ///     The deep slate layer (§10.6, DEC-1169): in every column all of the stone is deep slate up to the border's height and
        ///     none above it, whether the fill or the strata's basement rule placed it, so no block lies loose within a column.
        /// </summary>
        [Test]
        public unsafe void DeepSlate_EndsAtTheBorder(){
            CaveConfig c = _worldGen.Caves;
            Assert.AreNotEqual(0, c.DeepSlateVoxel, "the shipped settings have the deep slate layer");
            WorldGenConfig withoutOres = _worldGen;
            withoutOres.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            WorldGenConfig withoutStrata = withoutOres;
            withoutStrata.Strata = StrataConfig.Empty(Allocator.Persistent);
            long[] slate = new long[Height], stone = new long[Height];
            int* heights = stackalloc int[Size * Size];
            List<string> failures = new();
            int basementSlate = 0, basementStone = 0;
            try{
                // The chunks of the Badlands, where the basement rule turns the terracotta into the two rocks.
                int2[] badlands ={ new(-1920, -2816), new(-1888, -2816) };
                foreach (int2 origin in SomeChunks().Concat(badlands)){
                    using DensityProbeResult r = DensityProbe.Run(_graph, withoutOres, origin);
                    DeepSlateBorder.Heights(heights, origin, c.DeepSlateFull, c.DeepSlateTop, _worldGen.Seed);
                    for (int i = 0; i < r.Voxels.Length; i++){
                        int y = i % Height, column = i / Height;
                        bool isSlate = r.Voxels[i] == c.DeepSlateVoxel, isStone = r.Voxels[i] == c.DeepSlateHost;
                        if (isSlate) slate[y]++;
                        else if (isStone) stone[y]++;
                        // The lowest layers belong to the bottom of the world.
                        if (y >= 3 && failures.Count < 20 && (isSlate ? y > heights[column] : isStone && y <= heights[column]))
                            failures.Add($"chunk {origin} column ({column / Size}, {column % Size}) y {y}: {(isSlate ? "deep slate above" : "stone below")} the border, which is deep up to {heights[column]}");
                    }

                    if (!badlands.Contains(origin)) continue;
                    using DensityProbeResult plain = DensityProbe.Run(_graph, withoutStrata, origin);
                    for (int i = 0; i < r.Voxels.Length; i++){
                        int y = i % Height;
                        if (y <= c.DeepSlateFull || y >= c.DeepSlateTop || plain.Voxels[i] == c.DeepSlateVoxel || plain.Voxels[i] == c.DeepSlateHost) continue;
                        if (r.Voxels[i] == c.DeepSlateVoxel) basementSlate++;
                        else if (r.Voxels[i] == c.DeepSlateHost) basementStone++;
                    }
                }
            }
            finally{
                withoutOres.Caves.Ores.Dispose();
                withoutStrata.Strata.Dispose();
            }

            TestContext.WriteLine($"placed by the basement rule at the border: {basementSlate} deep slate, {basementStone} stone; " + string.Join(", ", Enumerable.Range(c.DeepSlateFull, c.DeepSlateTop - c.DeepSlateFull + 1)
                .Select(y => $"y {y}: {slate[y] / (float)math.max(1, slate[y] + stone[y]):P0} of {slate[y] + stone[y]}")));
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.IsTrue(basementSlate > 1000 && basementStone > 1000, "the Badlands' chunks show the basement rule at the border");
            for (int y = c.DeepSlateFull + 1; y < c.DeepSlateTop; y++) Assert.IsTrue(slate[y] > 0 && stone[y] > 0, $"both rocks at y {y}");
        }

        /// <summary>
        ///     The border's shape over 16 × 16 chunks on both sides of the origin: it stays between DeepSlateFull and
        ///     DeepSlateTop, uses every height between them, and moves by one block at most from a column to the next. A step of two
        ///     is possible elsewhere, about once in ten million neighbours; that the chunks agree at their edges to the block is
        ///     shown by the reference in <see cref="OreReferenceTests" />.
        /// </summary>
        [Test]
        public unsafe void DeepSlateBorder_IsACalmWave(){
            const int chunks = 16, side = chunks * Size;
            int full = _worldGen.Caves.DeepSlateFull, top = _worldGen.Caves.DeepSlateTop;
            int[] all = new int[side * side], share = new int[Height];
            int* heights = stackalloc int[Size * Size];
            for (int cx = 0; cx < chunks; cx++)
            for (int cz = 0; cz < chunks; cz++){
                DeepSlateBorder.Heights(heights, (new int2(cx, cz) - chunks / 2) * Size, full, top, _worldGen.Seed);
                for (int i = 0; i < Size * Size; i++) all[(cx * Size + i / Size) * side + cz * Size + i % Size] = heights[i];
            }

            int steps = 0, largest = 0, atSeams = 0;
            for (int x = 0; x < side; x++)
            for (int z = 0; z < side; z++){
                int h = all[x * side + z];
                Assert.IsTrue(h >= full && h < top, $"column ({x}, {z}) is deep up to {h}");
                share[h]++;
                for (int k = 0; k < 2; k++){
                    int2 next = new int2(x, z) + (k == 0 ? new int2(1, 0) : new int2(0, 1));
                    if (math.any(next >= side)) continue;
                    int step = math.abs(all[next.x * side + next.y] - h);
                    if (step > 0) steps++;
                    largest = math.max(largest, step);
                    if (next[k] % Size == 0) atSeams = math.max(atSeams, step);
                }
            }

            TestContext.WriteLine($"largest step {largest}, at the chunks' edges {atSeams}, a step at {steps / (2f * side * side):P1} of the neighbours; " +
                                  string.Join(", ", Enumerable.Range(full, top - full).Select(y => $"y {y}: {share[y] / (float)(side * side):P1}")));
            Assert.LessOrEqual(largest, 1, "the border has no cliffs");
            for (int y = full; y < top; y++) Assert.Greater(share[y], 0, $"no column is deep up to y {y}");
        }

        /// <summary>
        ///     The caves are passable (§10.3): in the halls and tunnels nearly every carved air voxel lies in a 2 × 2 × 2
        ///     cube of carved air, so the interpolation leaves no beads and no slits. The shipped caves add the entrances,
        ///     whose thin rims give them a looser floor.
        /// </summary>
        [Test]
        public void Caves_ArePassable(){
            string json = ShippedNoiseGraph.LoadJson().Replace("\r\n", "\n");
            const string output = "\"cave_density\": \"cave_density\"";
            Assert.IsTrue(json.Contains(output), "the shipped graph's cave_density output has moved; update the test");
            json = json.Replace("\"nodes\": {", "\"nodes\": {\n    \"cave_density_wide\": {\"a\": \"caverns\", \"b\": \"tunnels\", \"op\": \"min\"},")
                .Replace(output, "\"cave_density\": \"cave_density_wide\"");
            GraphCompileResult wide = GraphCompiler.Compile(json, "caves-halls-and-tunnels.json");
            Assert.IsTrue(wide.Succeeded, string.Join("\n", wide.Messages));
            using CompiledNoiseGraph wideGraph = wide.Graph;
            double wideShare = Passable(wideGraph, out long wideAir), share = Passable(_graph, out long air);
            TestContext.WriteLine($"halls and tunnels: {wideShare:P2} of {wideAir} carved air voxels in a 2 × 2 × 2 cube of carved air; shipped {share:P2} of {air}");
            Assert.Greater(wideAir, 10000);
            Assert.GreaterOrEqual(wideShare, 0.95, "the halls and tunnels are at least 2 blocks wide");
            Assert.GreaterOrEqual(share, 0.85, "the entrances stay a small part of the caves");
        }

        private double Passable(CompiledNoiseGraph graph, out long air){
            long inCube = 0;
            air = 0;
            foreach (int2 origin in AllChunks().Where((_, k) => k % 2 == 0)){
                using DensityProbeResult carved = DensityProbe.Run(graph, WithoutAquifers(), origin, DensityChunk.PassTerrain);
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

            return air > 0 ? (double)inCube / air : 0;
        }

        #endregion

        #region The scheduled job

        /// <summary>
        ///     The scheduled Burst job, as the chunk scheduler runs it on a worker thread: the lists it creates there must
        ///     not be Allocator.Domain (see ChunkLists.Allocator; the Editor crashed in DomainUnloadAutoFree).
        /// </summary>
        [Test]
        public void DensityChunkJob_Result_IsNotDomainAllocated(){
            Schedule(int2.zero, (_, data) => {
                Assert.AreEqual(Allocator.Persistent, data.Data.Allocator, "voxels");
                Assert.IsTrue(data.HasBiomes, "the shipped layout writes the column biomes");
                Assert.AreEqual(Allocator.Persistent, data.Biomes.Allocator.ToAllocator, "biomes");
                Assert.AreEqual(Allocator.Persistent, data.SurfaceBiomes.Allocator.ToAllocator, "surface biomes");
            });
        }

        /// <summary>The runs of the scheduled job, so of its compiled packing, are those of the chunk's voxels packed one by one.</summary>
        [Test]
        public void DensityChunkJob_Result_HoldsTheRunsOfTheVoxels(){
            foreach (DensityChunkClass c in DensityFixture.Classes)
                Schedule(DensityFixture.Chunks(c)[0], (chunk, data) => {
                    using DensityProbeResult p = DensityProbe.Run(_graph, _worldGen, chunk * Size);
                    ChunkDataTests.AssertRunsOf(p.Voxels, Height, data, $"{c} {chunk}");
                });
        }

        private void Schedule(int2 chunk, System.Action<int2, ChunkVoxelData> check){
            if (GraphEvaluator.HasGeneratedCode(_graph)) ScheduleOneChunk<ShippedNoiseGraphCode>(chunk, check);
            else ScheduleOneChunk<InterpretedPrograms>(chunk, check);
        }

        private void ScheduleOneChunk<TPrograms>(int2 chunk, System.Action<int2, ChunkVoxelData> check) where TPrograms : struct, IGraphPrograms{
            Assert.IsTrue(DensityTerrainGraph.TryCreate(_graph, out DensityTerrainGraph terrain, out string error), error);
            NativeList<int2> jobs = new(1, Allocator.TempJob);
            jobs.Add(chunk);
            NativeParallelHashMap<int2, ChunkVoxelData> results = new(1, Allocator.TempJob);
            NativeHashMap<FixedString32Bytes, Engine.Scripts.VoxelConfig.Data.Voxel.Voxel.VoxelDef> voxels = new(1, Allocator.TempJob);
            try{
                new DensityChunkJob<TPrograms>{
                    Jobs = jobs, Results = results.AsParallelWriter(),
                    Config = new GeneratorConfig{ Voxels = voxels, WorldGen = _worldGen }, Terrain = terrain
                }.Schedule(jobs.Length, 1).Complete();

                Assert.IsTrue(results.TryGetValue(chunk, out ChunkVoxelData data));
                check(chunk, data);
            }
            finally{
                foreach (KeyValue<int2, ChunkVoxelData> r in results) r.Value.Dispose();
                results.Dispose();
                voxels.Dispose();
                jobs.Dispose();
            }
        }

        #endregion

        #region Graph

        /// <summary>
        ///     The shipped cave terms (§10.2, DEC-155): the caverns and the entrance blob on cells 4 high (the lava
        ///     pockets went, DEC-288), the terrain and the tunnels' four noises and roughness and the system field (AD-260) on cells 8 high (O3, DEC-267);
        ///     no cave marker in the terrain. The terrain marker reaches the caves only through the density cover, whose guard
        ///     the cave pass watches (AD-64). The terms are the blob, the narrow tunnels and the cover lerp, whose near
        ///     operand is min(blob, narrow).
        /// </summary>
        [Test]
        public void ShippedCaves_UseTheirCells(){
            Assert.IsTrue(DensityTerrainGraph.TryCreate(_graph, out DensityTerrainGraph terrain, out string error), error);
            Assert.IsTrue(terrain.HasCaves, "the shipped graph has cave_density");
            int[] heights = _graph.Tables.MarkerCellHeights.ToArray();
            CollectionAssert.AreEquivalent(new[]{ 8, 4, 4, 8, 8, 8, 8, 8, 8 }, heights,
                "terrain 8, caverns 4, the entrance blob 4, the narrow and wide tunnel noises, the roughness and the system field 8");
            Assert.AreNotEqual(0u, terrain.CaveMarkers & (1u << terrain.Marker), "the density cover reads the terrain marker");
            Assert.GreaterOrEqual(terrain.CoverGuard, 0, "the cover's guard is watched");
            Assert.AreEqual(-1f, terrain.CoverGuardFrom, "guard smoothstep from −1");
            Assert.AreEqual(1f, terrain.CoverGuardScale, "guard smoothstep over 1 block");
            Assert.AreEqual(3, terrain.TermInstructions.Length, "the terms: the entrance blob, the narrow tunnels and the cover lerp");
            Assert.GreaterOrEqual(terrain.CoverTerm, 0, "the cover lerp (entrances to halls and wide tunnels) is a term with its far operand watched");
        }

        /// <summary>
        ///     The validator's proof of AD-64: cave_density may read the terrain marker only through a cave_cover output of
        ///     the form max(depth, guard) with smoothsteps; any other path is refused.
        /// </summary>
        [TestCase("{\"a\": \"cave_density\", \"b\": \"terrain_density\", \"op\": \"min\"}", "outside")]
        [TestCase("{\"a\": \"cave_density\", \"b\": {\"a\": \"caverns\", \"b\": \"terrain_density\", \"op\": \"mul\"}, \"op\": \"min\"}", "outside")]
        public void CaveDensity_ReadsTheTerrainOnlyThroughTheCover(string node, string message){
            string json = ShippedNoiseGraph.LoadJson();
            const string output = "\"cave_density\": \"cave_density\"";
            Assert.IsTrue(json.Contains(output));
            json = json.Replace("\"nodes\": {", "\"nodes\": { \"cave_test\": " + node + ",").Replace(output, "\"cave_density\": \"cave_test\"");
            GraphCompileResult r = GraphCompiler.Compile(json, "cover-test.json");
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            Assert.IsFalse(DensityTerrainGraph.TryCreate(graph, out _, out string error), "refused");
            StringAssert.Contains(message, error);
        }

        /// <summary>Without a cave_cover output, or with one of another shape, a cave_density that reads the terrain marker is refused.</summary>
        [TestCase("\"cave_cover\": \"cave_cover\",", "", "only through")]
        [TestCase("\"cave_cover\": \"cave_cover\",", "\"cave_cover\": \"cave_cover_depth\",", "max(depth, guard)")]
        [TestCase("\"cave_cover\": \"cave_cover\",", "\"cave_cover\": \"cave_cover_flat\",", "max(depth, guard)")]
        public void CaveCover_MustHaveTheGuardShape(string from, string to, string message){
            string json = ShippedNoiseGraph.LoadJson().Replace("\r\n", "\n");
            const string flat = "\"cave_cover_flat\": {\"a\": \"cave_cover_depth\", \"b\": {\"a\": \"y\", \"b\": 0.001, \"op\": \"mul\"}, \"op\": \"max\"},";
            Assert.IsTrue(json.Contains(from));
            json = json.Replace("\"nodes\": {", "\"nodes\": { " + flat).Replace(from, to);
            GraphCompileResult r = GraphCompiler.Compile(json, "cover-shape.json");
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            Assert.IsFalse(DensityTerrainGraph.TryCreate(graph, out _, out string error), "refused");
            StringAssert.Contains(message, error);
        }

        #endregion
    }
}
