using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The strata core of WorldGen v2 (§10.10, §10.14) on the shipped graph and settings: the datum is a
    ///     world-anchored B-spline that the chunk and the tools compute alike (to the last bit between chunks, to 0.001 against the managed tools); P6b replaces only its hosts, never
    ///     a surface-top voxel, stays out of the deep slate (the basement rule aside) and keeps the rock skin on gentle bare
    ///     rock; the ores stay within ±10 % of the world without strata; the validator refuses surface-top hosts (AD-86).
    /// </summary>
    [Category(TestAreas.Geology)]
    public unsafe class StrataTests{
        private const int Size = DensityLayout.ChunkSize, Height = DensityLayout.Height;

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private FixtureVoxelIds _ids;
        private BiomeSet _set;
        private BiomeLayout _layout;

        /// <summary>The strata switched off: an empty rule list (a default config cannot be scheduled).</summary>
        private StrataConfig _noStrata;

        /// <summary>Empty body and ribbon lists, to switch the bodies and ribbons off one by one.</summary>
        private NativeArray<StrataBodyDef> _noBodies;

        private NativeArray<StrataRibbonDef> _noRibbons;

        /// <summary>
        ///     The shipped settings have no ribbon since the owner removed the basalt dyke; the ribbon tests run the former
        ///     dyke row (4…8 wide, wavelength 1400, pieces, 3 under the top, volcanic province).
        /// </summary>
        private StrataConfig _testRibbons;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _set = AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath);
            _layout = BiomeLayout.FromBiomeSet(_set);
            _ids = new FixtureVoxelIds();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _worldGen, _graph);
            Assert.IsTrue(_worldGen.Caves.Enabled, "the shipped settings carve caves");
            Assert.Greater(_worldGen.Strata.Count, 0, "the shipped settings have strata rules");
            Assert.IsTrue(_worldGen.Strata.IsBound, "the strata conditions are bound");
            // These compare the strata, ores and veins on and off; the cave dressing reacts to each (its rows take only the
            // hosts left) and has its own tests (CaveDressTests).
            _worldGen.Caves.Dressing = false;
            _noStrata = StrataConfig.Empty(Allocator.Persistent);
            _noBodies = new NativeArray<StrataBodyDef>(0, Allocator.Persistent);
            _noRibbons = new NativeArray<StrataRibbonDef>(0, Allocator.Persistent);
            Assert.Greater(_worldGen.Strata.BodyCount, 0, "the shipped settings have strata bodies");
            StrataSettings ribbonOnly = new(){
                Ribbons = new List<StrataRibbon>{
                    new(){
                        Name = "test_dyke", Voxel = AssetDatabase.LoadAssetAtPath<VoxelAsset>(AssetDatabase.GUIDToAssetPath("3b29abe32f694b70b78b037e7e386227")),
                        Wavelength = 1400f, WidthMin = 4f, WidthMax = 8f, WidthWavelength = 24f, PieceWavelength = 300f, PieceThreshold = 0f, TopDepth = 3f,
                        Provinces = (ProvinceMask)(1 << (int)Province.Volcanic), Salt = 1
                    }
                }
            };
            _testRibbons = StrataConfig.Create(ribbonOnly, _set, _ids.Id, Allocator.Persistent, shipped.Features);
            Assert.AreEqual(1, _testRibbons.RibbonCount, "the test ribbon row converts");
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
            _noStrata.Dispose();
            _noBodies.Dispose();
            _noRibbons.Dispose();
            _testRibbons.Dispose();
        }

        /// <summary>The shipped strata with or without the bodies, and with the test ribbon or none; without the petrified logs (P6d, a pass of their own).</summary>
        private StrataConfig StrataWith(bool bodies, bool ribbons){
            StrataConfig s = _worldGen.Strata;
            s.Logs = default;
            if (!bodies) s.Bodies = _noBodies;
            s.Ribbons = ribbons ? _testRibbons.Ribbons : _noRibbons;
            return s;
        }

        #region Datum

        /// <summary>The uniform cubic B-spline reproduces a linear field exactly, so a plane datum stays a plane.</summary>
        [Test]
        public void Datum_ReproducesALinearField(){
            const int stride = 64;
            Strata.ControlRange(new int2(-300, 40), new int2(-300 + 95, 40 + 95), stride, out int2 first, out int2 last);
            int2 n = last - first + 1;
            float[] values = new float[n.x * n.y];
            for (int gz = 0; gz < n.y; gz++)
            for (int gx = 0; gx < n.x; gx++)
                values[gz * n.x + gx] = 3f * (first.x + gx) - 2f * (first.y + gz) + 100f;
            fixed (float* v = values)
                for (int x = -300; x < -300 + 96; x += 7)
                for (int z = 40; z < 40 + 96; z += 5){
                    float expected = 3f * x / stride - 2f * z / stride + 100f;
                    Assert.AreEqual(expected, Strata.DatumAt(new int2(x, z), stride, first, n.x, v), 1e-3f, $"({x}, {z})");
                }
        }

        /// <summary>
        ///     The chunk's datum equals the tools' to 0.001 blocks (the point program through <see cref="GraphEvaluator.SamplePoints(CompiledNoiseGraph, uint, int2[], string[], out GraphWorkCounters)" />
        ///     and <see cref="Strata.DatumAt" /> on a wider control range; Burst against managed, so not bit for bit), and it is continuous across the chunk borders.
        /// </summary>
        [Test]
        public void Datum_ChunkEqualsTools_AndIsContinuousAcrossBorders(){
            int stride = _worldGen.Strata.DatumStride;
            int2 origin = new(-64, 96);
            int2 lo = origin - 64, hi = origin + 2 * Size + 63;
            Strata.ControlRange(lo, hi, stride, out int2 first, out int2 last);
            int2 n = last - first + 1;
            int2[] points = new int2[n.x * n.y];
            for (int gz = 0; gz < n.y; gz++)
            for (int gx = 0; gx < n.x; gx++)
                points[gz * n.x + gx] = (first + new int2(gx, gz)) * stride;
            float[] values = GraphEvaluator.SamplePoints(_graph, _worldGen.Seed, points, new[]{ GraphOutputs.StrataDatumSource }, out _);
            using DensityProbeResult a = DensityProbe.Run(_graph, _worldGen, origin);
            using DensityProbeResult b = DensityProbe.Run(_graph, _worldGen, origin + new int2(Size, 0));
            using DensityProbeResult c = DensityProbe.Run(_graph, _worldGen, origin + new int2(0, Size));
            fixed (float* v = values){
                foreach (DensityProbeResult r in new[]{ a, b, c })
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++){
                        float tools = _worldGen.Strata.DatumBase + Strata.DatumAt(r.Origin + new int2(x, z), stride, first, n.x, v);
                        // The chunk runs Burst and the tools run managed, so the last bit may differ; the chunks agree
                        // among themselves bit for bit (both Burst, the same world control points).
                        Assert.AreEqual(tools, r.Datum[x * Size + z], 1e-3f, $"datum at {r.Origin + new int2(x, z)}: chunk {r.Datum[x * Size + z]}, tools {tools}");
                    }
            }

            for (int k = 0; k < Size; k++){
                Assert.Less(math.abs(a.Datum[(Size - 1) * Size + k] - b.Datum[k]), 3f, $"x border, z {k}");
                Assert.Less(math.abs(a.Datum[k * Size + Size - 1] - c.Datum[k * Size]), 3f, $"z border, x {k}");
            }
        }

        #endregion

        #region P6b

        /// <summary>The config with P6 reduced to the deep slate (no ores, veins, geodes or obsidian), with or without the strata; dispose its ore array.</summary>
        private WorldGenConfig OnlyDeepSlate(bool strata){
            WorldGenConfig w = _worldGen;
            w.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            w.Caves.LargeVeins = false;
            w.Caves.Geodes = false;
            w.Caves.ObsidianVoxel = 0;
            if (!strata) w.Strata = _noStrata;
            return w;
        }

        private ushort VoxelNamed(string name){
            for (int i = 1; i < _ids.Count; i++)
                if (_ids.VoxelOf(i) && _ids.VoxelOf(i).name == name)
                    return (ushort)i;
            Assert.Fail($"no voxel {name}");
            return 0;
        }

        private static int OpenTop(DensityProbeResult r, int column, ushort water){
            int top = Height - 1;
            while (top >= 0 && (r.Voxels[column * Height + top] == 0 || r.Voxels[column * Height + top] == water)) top--;
            return top;
        }

        private byte BiomeId(string name){
            int id = _layout.Biomes.FindIndex(b => b.Name == name);
            Assert.GreaterOrEqual(id, 0, name);
            return (byte)id;
        }

        /// <summary>
        ///     Three chunks well inside <paramref name="biome" />: of the 13 × 13 chunks around its column nearest to the origin
        ///     (which lies on a border), the three with the most columns where its blend weight is at least 0.6 (the rules ask 0.5 ± the edge noise).
        ///     The Mountain is searched from a massif of its own: its patch nearest to the origin is a sliver beside the cloud forest.
        /// </summary>
        private IEnumerable<int2> ChunksOf(string biome){
            byte id = BiomeId(biome);
            int2 from = biome == "Mountain" ? new int2(60, 52) * Size : int2.zero;
            Assert.IsTrue(BiomeLocator.FindBiome(_graph, _worldGen.Layout, _worldGen.Seed, from, id, out int2 at, out _, out _), biome);
            int2 o = (int2)math.floor((float2)at / Size) * Size;
            List<(int2 origin, int inside)> found = new();
            const int side = 13;
            IEnumerable<int2> around = Enumerable.Range(0, side * side).Select(k => o + (new int2(k / side, k % side) - side / 2) * Size);
            foreach (DensityProbeResult r in Probes.Each(_graph, _worldGen, around, Engine.Scripts.Jobs.Chunk.DensityChunk.PassBlend)){
                int inside = 0;
                for (int c = 0; c < DensityLayout.Columns; c++)
                    if (math.dot(math.select(float4.zero, r.BlendWeights[c], r.BlendBiomes[c] == id), 1f) >= .6f)
                        inside++;
                found.Add((r.Origin, inside));
            }

            List<int2> best = found.OrderByDescending(f => f.inside).Take(3).Where(f => f.inside > 0).Select(f => f.origin).ToList();
            Assert.AreEqual(3, best.Count, $"no chunks inside {biome} near {at}");
            TestContext.WriteLine($"{biome}: chunks {string.Join(", ", best)} ({string.Join(", ", found.OrderByDescending(f => f.inside).Take(3).Select(f => f.inside))} columns inside)");
            return best;
        }

        private static readonly string[] StrataBiomes ={ "Badlands", "Desert", "Mountain", "CloudForest", "Plains", "CherryGrove", "Forest", "BirchForest", "AutumnForest", "Taiga", "Swamp", "Jungle", "Ocean" };

        /// <summary>
        ///     DEC-312, AD-86: every voxel P6b changes held a host of its rule (an explicit host or the rock class) and no
        ///     surface-top voxel, and now holds a strata voxel; nothing changes below DeepSlateFull but the basement rule's
        ///     Stone and its deep slate; the first 2 voxels of gentle bare rock keep the biome rock outside the no-skin
        ///     biomes (DEC-342; the Badlands, and the Desert since DEC-365); and each strata biome gets layers.
        /// </summary>
        [Test]
        public void Strata_ReplaceOnlyTheirHosts_AndKeepTheSkin([ValueSource(nameof(StrataBiomes))] string biome){
            StrataConfig s = _worldGen.Strata;
            CaveConfig caves = _worldGen.Caves;
            HashSet<ushort> ruleVoxels = new(), explicitHosts = new();
            for (int r = 0; r < s.Count; r++) ruleVoxels.Add(s.Rules[r].Voxel);
            for (int i = 0; i < s.Hosts.Length; i++) explicitHosts.Add(s.Hosts[i]);
            HashSet<ushort> tops = new(Strata.SurfaceTops(_set).Select(v => _ids.Id(v)));
            ushort pan = VoxelNamed("RockSalt"), water = VoxelNamed("Water");
            bool SaltToTheTop(DensityProbeResult r, int i){
                int c = i / Height, top = OpenTop(r, c, water);
                if (i % Height > top) return false;
                for (int y = i % Height; y <= top; y++)
                    if (r.Voxels[c * Height + y] != pan)
                        return false;
                return true;
            }

            WorldGenConfig with = OnlyDeepSlate(true), without = OnlyDeepSlate(false);
            // The strata rules alone: the bodies, ribbons and ponds cut the ground and have their own tests below.
            with.Strata = StrataWith(false, false);
            with.Strata.Ponds.Chance = 0f;
            long changed = 0;
            Dictionary<ushort, long> written = new();
            List<string> failures = new();
            try{
                foreach ((DensityProbeResult a, DensityProbeResult b) in Probes.Pairs(_graph, without, with, ChunksOf(biome))){
                    int2 origin = a.Origin;
                    for (int i = 0; i < a.Voxels.Length && failures.Count < 20; i++){
                        if (i % Height == 0 && Probes.SameVoxels(a, i / Height, b, i / Height)){
                            i += Height - 1;
                            continue;
                        }

                        ushort before = a.Voxels[i], after = b.Voxels[i];
                        if (before == after) continue;
                        // The salt pans belong to the surface rules and read the datum, which the world without strata
                        // lacks: RockSalt that reaches the open top without a break.
                        if (after == pan && SaltToTheTop(b, i)) continue;
                        changed++;
                        written[after] = written.TryGetValue(after, out long seen) ? seen + 1 : 1;
                        int y = i % Height;
                        void Fail(string why) => failures.Add($"chunk {origin} column {i / Height} y {y}: {_ids.Name(before)} -> {_ids.Name(after)} ({why})");
                        bool basement = after == caves.DeepSlateHost || after == caves.DeepSlateVoxel;
                        if (!ruleVoxels.Contains(after) && !basement) Fail("not a strata voxel");
                        bool rock = before < caves.HostClass.Length && caves.HostClass[before] == CaveConfig.RockHost;
                        if (!rock && !explicitHosts.Contains(before)) Fail("not a host");
                        if (tops.Contains(before)) Fail("a surface-top voxel");
                        if (y < caves.DeepSlateFull && !basement) Fail("below the deep slate");
                        if (after == caves.DeepSlateVoxel && y >= caves.DeepSlateTop) Fail("deep slate above its top");
                    }

                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++){
                        int c = x * Size + z, top = a.Heightmap[c];
                        int4 ids = a.BlendBiomes[c];
                        float4 w = a.BlendWeights[c];
                        if (top < 1 || MaskWeight(s.NoSkinBiomes, ids, w) >= .5f || a.Rise[c] >= Strata.GentleRise) continue;
                        int column = c * Height;
                        ushort v = a.Voxels[column + top];
                        if (!(v < caves.HostClass.Length && caves.HostClass[v] == CaveConfig.RockHost)) continue;
                        for (int d = 0; d < s.SkinDepth; d++)
                            if (a.Voxels[column + top - d] != b.Voxels[column + top - d])
                                failures.Add($"chunk {origin} ({x}, {z}): the skin voxel {d} under the gentle bare-rock top {top} became {_ids.Name(b.Voxels[column + top - d])}");
                    }
                }
            }
            finally{
                with.Caves.Ores.Dispose();
                without.Caves.Ores.Dispose();
            }

            TestContext.WriteLine($"{biome}: {changed} voxels changed by P6b in 3 chunks: " +
                                  string.Join(", ", written.OrderByDescending(e => e.Value).Select(e => $"{_ids.Name(e.Key)} {e.Value}")));
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.Greater(changed, 0, $"no strata in {biome}");
        }

        /// <summary>
        ///     The buried layers (the Taiga's peat and ground ice) stay under the lowest ground within <see cref="Strata.BuriedReach" /> blocks to
        ///     the sides, so they show on no cliff; they are still there under level ground.
        /// </summary>
        [Test]
        public void BuriedLayers_StayUnderTheLowGroundBesideThem(){
            ushort peat = VoxelNamed("Peat"), ice = VoxelNamed("Ice");
            // Without the dressing no ice cave writes its own ice.
            WorldGenConfig cfg = _worldGen;
            cfg.Caves.Dressing = false;
            int peats = 0, ices = 0, steep = 0, taiga = _layout.IdOf("Taiga");
            List<string> failures = new();
            // A cliff coast in the Taiga, where the peat used to show.
            int2[] chunks = (from x in Enumerable.Range(-160, 11) from z in Enumerable.Range(161, 8) select new int2(x, z) * Size).ToArray();
            foreach (DensityProbeResult p in Probes.Each(_graph, cfg, chunks))
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, low = int.MaxValue;
                    if (p.Surface[c] != taiga) continue;
                    for (int i = math.max(0, x - Strata.BuriedReach); i <= math.min(Size - 1, x + Strata.BuriedReach); i++)
                    for (int j = math.max(0, z - Strata.BuriedReach); j <= math.min(Size - 1, z + Strata.BuriedReach); j++) low = math.min(low, p.Heightmap[i * Size + j]);
                    if (p.Heightmap[c] - low >= 10) steep++;
                    // The top voxel is the surface's (a frozen pond), and the sea freezes at its level under an overhang too.
                    for (int y = 0; y < p.Heightmap[c]; y++){
                        ushort id = p.Voxels[c * Height + y];
                        if (id != peat && (id != ice || y == cfg.WaterLevel - 1)) continue;
                        if (id == peat) peats++;
                        else ices++;
                        if (y > low && failures.Count < 12) failures.Add($"{_ids.Name(id)} {p.Origin.x + x} {y} {p.Origin.y + z}: the ground beside it goes down to {low}");
                    }
                }

            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.Greater(peats, 200, "peat under level ground");
            Assert.Greater(ices, 200, "ground ice under level ground");
            Assert.Greater(steep, 200, "the sample holds cliffs");
        }

        private static float MaskWeight(in BiomeMask mask, int4 ids, float4 w){
            float s = 0f;
            for (int k = 0; k < 4; k++)
                if (ids[k] != 255 && mask.Contains(ids[k]))
                    s += w[k];
            return s;
        }

        /// <summary>
        ///     DEC-367: in the ore-free biomes (the Badlands and the Desert) the voxels from OreFreeDepth under the lowest top
        ///     of a column and its in-chunk neighbours up to its top are the same as in the world without ores, large veins
        ///     and geodes; deeper down the ores still come (the biomes keep their ores, DEC-343), but only in host rock, so
        ///     the Desert's sand stays clean however deep it lies (DEC-368).
        /// </summary>
        [TestCase("Badlands")]
        [TestCase("Desert")]
        public void OreFree_SurfaceKeepsNoOres(string biome){
            StrataConfig s = _worldGen.Strata;
            Assert.IsFalse(s.OreFreeBiomes.IsEmpty, "the shipped settings name ore-free biomes");
            Assert.Greater(s.OreFreeDepth, 0);
            Assert.IsTrue(s.OreFreeBiomes.Contains(BiomeId(biome)), $"{biome} is ore-free at the surface");
            CaveConfig caves = _worldGen.Caves;
            WorldGenConfig noOres = OnlyDeepSlate(true);
            long kept = 0, oresBelow = 0;
            List<string> failures = new();
            try{
                foreach (int2 origin in ChunksOf(biome)){
                    using DensityProbeResult plain = DensityProbe.Run(_graph, noOres, origin);
                    using DensityProbeResult full = DensityProbe.Run(_graph, _worldGen, origin);
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++){
                        int c = x * Size + z, top = plain.Heightmap[c];
                        if (top < 0 || MaskWeight(s.OreFreeBiomes, plain.BlendBiomes[c], plain.BlendWeights[c]) < .5f) continue;
                        int low = top;
                        for (int dx = -1; dx <= 1; dx++)
                        for (int dz = -1; dz <= 1; dz++){
                            int nx = x + dx, nz = z + dz;
                            if (nx < 0 || nz < 0 || nx >= Size || nz >= Size || plain.Heightmap[nx * Size + nz] < 0) continue;
                            low = math.min(low, plain.Heightmap[nx * Size + nz]);
                        }

                        int lo = math.max(0, low - s.OreFreeDepth), column = c * Height;
                        for (int y = lo; y <= top && failures.Count < 20; y++){
                            kept++;
                            if (plain.Voxels[column + y] != full.Voxels[column + y])
                                failures.Add($"chunk {origin} ({x}, {z}) y {y} (top {top}, lowest {low}): {_ids.Name(plain.Voxels[column + y])} -> {_ids.Name(full.Voxels[column + y])}");
                        }

                        for (int y = 0; y < lo; y++){
                            ushort before = plain.Voxels[column + y];
                            if (before == full.Voxels[column + y]) continue;
                            oresBelow++;
                            if (!(before < caves.HostClass.Length && caves.HostClass[before] != 0) && !(before < caves.LimeRock.Length && caves.LimeRock[before] != 0) && failures.Count < 20)
                                failures.Add($"chunk {origin} ({x}, {z}) y {y}: no host rock {_ids.Name(before)} -> {_ids.Name(full.Voxels[column + y])}");
                        }
                    }
                }
            }
            finally{
                noOres.Caves.Ores.Dispose();
            }

            TestContext.WriteLine($"{biome}: {kept} voxels near the surface kept, {oresBelow} voxels below changed by ores, veins and geodes");
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.Greater(kept, 0, $"no ore-free columns in the {biome} chunks");
            Assert.Greater(oresBelow, 0, $"{biome} lost its ores below the surface");
        }

        /// <summary>
        ///     DEC-368: the Desert's sand on gentle ground open to the sky (dry or under water) is 1 to 9 voxels deep (the rule depth bound R ≤ 8, §7.6), varies (thin and deep
        ///     columns both occur), and is 1 voxel deep on a column whose direct in-chunk neighbour lies 3 or more lower (a
        ///     cliff edge; a cliff across a chunk border is not seen, like <c>step_foot</c>).
        /// </summary>
        [Test]
        public void DesertSand_DepthOneToNineThinAtInChunkEdges(){
            ushort sand = 0;
            for (int i = 1; i < _ids.Count; i++)
                if (_ids.VoxelOf(i) && _ids.VoxelOf(i).name == "Sand")
                    sand = (ushort)i;
            Assert.AreNotEqual(0, sand, "the Sand voxel");
            byte desert = BiomeId("Desert");
            int[] histogram = new int[12];
            int edges = 0;
            List<string> failures = new();
            foreach (int2 origin in ChunksOf("Desert")){
                using DensityProbeResult r = DensityProbe.Run(_graph, _worldGen, origin);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, top = r.Heightmap[c], column = c * Height;
                    if (top < 0 || r.Surface[c] != desert || r.Voxels[column + top] != sand) continue;
                    int depth = 0;
                    while (top - depth >= 0 && r.Voxels[column + top - depth] == sand) depth++;
                    histogram[math.min(depth, 11)]++;
                    if (depth > 9 && failures.Count < 20) failures.Add($"chunk {origin} ({x}, {z}): sand {depth} deep");
                    bool edge = false;
                    for (int d = 0; d < 4; d++){
                        int nx = x + (d == 0 ? 1 : d == 1 ? -1 : 0), nz = z + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        if (nx < 0 || nz < 0 || nx >= Size || nz >= Size) continue;
                        int t = r.Heightmap[nx * Size + nz];
                        if (t >= 0 && t <= top - 3) edge = true;
                    }

                    if (!edge) continue;
                    edges++;
                    if (depth > 1 && failures.Count < 20) failures.Add($"chunk {origin} ({x}, {z}): cliff edge with sand {depth} deep");
                }
            }

            TestContext.WriteLine($"sand depth histogram 1..10, >10: {string.Join(" ", histogram.Skip(1))}; cliff-edge columns {edges}");
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.Greater(histogram.Skip(1).Take(3).Sum(), 0, "no thin sand (1–3)");
            Assert.Greater(histogram.Skip(6).Take(5).Sum(), 0, "no deep sand (6–9)");
        }

        /// <summary>
        ///     Report (P6c): per pond biome, the chunks whose pond roll passes in 41 × 41 chunks around the biome spots nearest
        ///     to five starts and whose middle column lies in the biome; a chunk holds a pond when at least 8 of its biome columns have the
        ///     biome's floor as their open top under at most two water voxels (dry: under air). Prints the share that fits,
        ///     the ponds per km² that gives, the largest pond and up to four spots.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void Ponds_Report(){
            const int R = 41;
            ushort water = VoxelNamed("Water");
            PondSettings ponds = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath).Strata.Ponds;
            float chance = _worldGen.Strata.Ponds.Chance;
            foreach (PondBiome pb in ponds.Biomes){
                byte id = BiomeId(pb.Biome.name);
                ushort floor = VoxelNamed(pb.Floor.name);
                int rolled = 0, found = 0, largest = 0;
                List<string> spots = new();
                HashSet<int2> seen = new();
                foreach (int2 from in new[]{ int2.zero, new int2(8000, 0), new int2(0, 8000), new int2(-8000, 0), new int2(0, -8000) }){
                    if (!BiomeLocator.FindBiome(_graph, _worldGen.Layout, _worldGen.Seed, from, id, out int2 at, out _, out _)) continue;
                    int2 centre = (int2)math.floor((float2)at / Size) * Size;
                    for (int i = -R / 2; i <= R / 2; i++)
                    for (int j = -R / 2; j <= R / 2; j++){
                        int2 origin = centre + new int2(i, j) * Size;
                        if (!seen.Add(origin)) continue;
                        if (Engine.Scripts.WorldGen.Core.Hash.Hash01(origin.x, origin.y, _worldGen.Seed, Engine.Scripts.WorldGen.Core.HashSalts.Pond) >= chance) continue;
                        using DensityProbeResult r = DensityProbe.Run(_graph, _worldGen, origin);
                        if (r.Surface[Size / 2 * Size + Size / 2] != id) continue;
                        rolled++;
                        int columns = 0, first = -1, surface = 0;
                        for (int c = 0; c < Size * Size; c++){
                            int top = OpenTop(r, c, water);
                            if (r.Surface[c] != id || top < 0 || top + 3 >= Height || r.Voxels[c * Height + top] != floor) continue;
                            int y = top + 1;
                            if (!pb.Dry)
                                while (y <= top + 2 && r.Voxels[c * Height + y] == water) y++;
                            if (r.Voxels[c * Height + y] != 0 || (!pb.Dry && y == top + 1)) continue;
                            columns++;
                            if (first < 0){
                                first = c;
                                surface = y;
                            }
                        }

                        if (columns < 8) continue;
                        found++;
                        largest = math.max(largest, columns);
                        if (spots.Count < 4) spots.Add($"({origin.x + first / Size}, {surface}, {origin.y + first % Size})");
                    }
                }

                double fits = found / (double)math.max(1, rolled);
                TestContext.WriteLine($"{pb.Biome.name} ({pb.Floor.name}{(pb.Dry ? ", dry" : "")}): {found} ponds in {rolled} rolled chunks of the biome ({fits:0 %} fit), " +
                                      $"about {fits * chance * 1e6 / (Size * Size):0.0} per km², the largest {largest} columns; at {string.Join(" ", spots)}");
            }
        }

        /// <summary>
        ///     The salt pans (§10.10, P6c): in 7 × 7 chunks around three Deserts, a RockSalt top open to the air lies only in
        ///     the Desert, sunk one voxel under every neighbour that is not part of the same pan (a hollow cut into flat
        ///     ground). The pans are rare, so their count and size come from the chunks whose pond roll passes in 31 × 31
        ///     chunks around the same Deserts: there is at least one, each chunk holds at most one pan, and none is larger than
        ///     650 columns (a pan with both half axes at the largest).
        /// </summary>
        [Test]
        public void SaltPans_AreSmallHollowsInFlatDesert(){
            const int R = 7, Span = R * Size;
            ushort salt = VoxelNamed("RockSalt"), water = VoxelNamed("Water");
            byte desert = BiomeId("Desert");
            int pans = 0, desertTops = 0, largest = 0, pieces = 0;
            List<string> failures = new();
            HashSet<int2> seen = new();
            foreach (int2 from in new[]{ int2.zero, new int2(8000, 0), new int2(0, 8000) }){
                if (!BiomeLocator.FindBiome(_graph, _worldGen.Layout, _worldGen.Seed, from, desert, out int2 at, out _, out _)) continue;
                int2 o = (int2)math.floor((float2)at / Size) * Size - R / 2 * Size;
                if (!seen.Add(o)) continue;
                bool[] pan = new bool[Span * Span];
                int[] tops = new int[Span * Span];
                for (int i = 0; i < R; i++)
                for (int j = 0; j < R; j++){
                    using DensityProbeResult r = DensityProbe.Run(_graph, _worldGen, o + new int2(i, j) * Size);
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++){
                        int c = x * Size + z, top = OpenTop(r, c, water), w = (i * Size + x) * Span + j * Size + z;
                        tops[w] = top;
                        if (top < 0 || top + 1 >= Height) continue;
                        if (r.Surface[c] == desert) desertTops++;
                        if (r.Voxels[c * Height + top] != salt || r.Voxels[c * Height + top + 1] != 0) continue;
                        pans++;
                        pan[w] = true;
                        if (r.Surface[c] != desert && failures.Count < 20) failures.Add($"chunk {r.Origin} column ({x}, {z}) y {top}: a salt pan outside the Desert");
                    }
                }

                Stack<int> open = new();
                bool[] visited = new bool[pan.Length];
                for (int s = 0; s < pan.Length; s++){
                    if (!pan[s] || visited[s]) continue;
                    int size = 0, sx = s / Span, sz = s % Span;
                    bool sunk = true;
                    visited[s] = true;
                    open.Push(s);
                    while (open.Count > 0){
                        int q = open.Pop(), qx = q / Span, qz = q % Span;
                        size++;
                        foreach (int2 d in new[]{ new int2(-1, 0), new int2(1, 0), new int2(0, -1), new int2(0, 1) }){
                            int nx = qx + d.x, nz = qz + d.y;
                            if (nx < 0 || nz < 0 || nx >= Span || nz >= Span) continue;
                            int n = nx * Span + nz;
                            if (pan[n]){
                                if (visited[n]) continue;
                                visited[n] = true;
                                open.Push(n);
                            }
                            else if (tops[n] < tops[q] + 1) sunk = false;
                        }
                    }

                    pieces++;
                    largest = math.max(largest, size);
                    if (!sunk && failures.Count < 20) failures.Add($"window {o} column ({sx}, {sz}): a salt pan with a lower neighbour (not a hollow)");
                }
            }

            const int Rolled = 31;
            int rolled = 0, rolledPans = 0;
            float chance = _worldGen.Strata.Ponds.Chance;
            foreach (int2 o in seen){
                int2 centre = o + R / 2 * Size;
                for (int i = -Rolled / 2; i <= Rolled / 2; i++)
                for (int j = -Rolled / 2; j <= Rolled / 2; j++){
                    int2 origin = centre + new int2(i, j) * Size;
                    if (Engine.Scripts.WorldGen.Core.Hash.Hash01(origin.x, origin.y, _worldGen.Seed, Engine.Scripts.WorldGen.Core.HashSalts.Pond) >= chance) continue;
                    rolled++;
                    using DensityProbeResult r = DensityProbe.Run(_graph, _worldGen, origin);
                    bool[] pan = new bool[Size * Size];
                    for (int c = 0; c < Size * Size; c++){
                        int top = OpenTop(r, c, water);
                        pan[c] = top >= 0 && top + 1 < Height && r.Voxels[c * Height + top] == salt && r.Voxels[c * Height + top + 1] == 0;
                    }

                    int inChunk = 0;
                    Stack<int> open = new();
                    for (int s = 0; s < pan.Length; s++){
                        if (!pan[s]) continue;
                        int size = 0;
                        pan[s] = false;
                        open.Push(s);
                        while (open.Count > 0){
                            int q = open.Pop(), qx = q / Size, qz = q % Size;
                            size++;
                            if (qx > 0 && pan[q - Size]){ pan[q - Size] = false; open.Push(q - Size); }
                            if (qx < Size - 1 && pan[q + Size]){ pan[q + Size] = false; open.Push(q + Size); }
                            if (qz > 0 && pan[q - 1]){ pan[q - 1] = false; open.Push(q - 1); }
                            if (qz < Size - 1 && pan[q + 1]){ pan[q + 1] = false; open.Push(q + 1); }
                        }

                        if (size < 4) continue;
                        inChunk++;
                        largest = math.max(largest, size);
                    }

                    rolledPans += inChunk;
                    if (inChunk > 1 && failures.Count < 20) failures.Add($"chunk {origin}: {inChunk} salt pans in one chunk");
                }
            }

            TestContext.WriteLine($"salt pans: {pans} of {desertTops} Desert tops ({pans / (double)math.max(1, desertTops):0.00 %}) in {seen.Count} windows of {R} × {R} chunks, {pieces} pieces; " +
                                  $"{rolledPans} pans in {rolled} rolled chunks of {seen.Count} × {Rolled} × {Rolled}, the largest {largest} columns");
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.Greater(desertTops, 10000, "too few Desert tops to judge");
            Assert.Greater(rolledPans, 0, "no salt pans");
            Assert.LessOrEqual(largest, 650, "a salt pan larger than 650 columns");
        }

        /// <summary>
        ///     The petrified logs (§10.10, P6d): the shipped settings place them in the Badlands only. In 5 × 5 chunks around
        ///     the Badlands spots nearest to three starts, run with the shipped settings (counts printed) and with denser logs
        ///     (3 buried per chunk, one on the ground in every chunk), the log voxels lie in straight runs along x or z (no
        ///     voxel has log neighbours along both), no run is longer than two logs end to end, and the denser run has logs
        ///     buried at least two under the top and logs on the ground.
        /// </summary>
        [Test]
        public void PetrifiedLogs_LieStraightInTheRockAndOnTheGround(){
            const int R = 5;
            ushort log = VoxelNamed("PetrifiedWood"), water = VoxelNamed("Water");
            byte badlands = BiomeId("Badlands");
            LogDef d = _worldGen.Strata.Logs;
            Assert.IsTrue(d.Any, "the shipped settings have petrified logs");
            for (int b = 0; b < 256; b++)
                Assert.AreEqual(b == badlands, d.Biomes.Contains(b), $"biome {b}: petrified logs belong to the Badlands only");
            List<int2> windows = new();
            foreach (int2 from in new[]{ int2.zero, new int2(8000, 0), new int2(0, 8000) }){
                if (!BiomeLocator.FindBiome(_graph, _worldGen.Layout, _worldGen.Seed, from, badlands, out int2 at, out _, out _)) continue;
                int2 o = (int2)math.floor((float2)at / Size) * Size - R / 2 * Size;
                if (!windows.Contains(o)) windows.Add(o);
            }

            List<string> failures = new();
            WorldGenConfig dense = _worldGen;
            dense.Strata.Logs.Buried = 3f;
            dense.Strata.Logs.Surface = 1f;
            Scan(_worldGen, "shipped", out _, out _);
            Scan(dense, "denser", out int denseBuried, out int denseGround);
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.Greater(denseBuried, 0, "no buried logs");
            Assert.Greater(denseGround, 0, "no logs on the ground");
            return;

            void Scan(in WorldGenConfig cfg, string name, out int buried, out int onGround){
                int voxels = 0, exposed = 0;
                buried = onGround = 0;
                List<string> spots = new(), cuts = new();
                foreach (int2 o in windows)
                    for (int i = 0; i < R; i++)
                    for (int j = 0; j < R; j++){
                        using DensityProbeResult r = DensityProbe.Run(_graph, cfg, o + new int2(i, j) * Size);
                        for (int x = 0; x < Size; x++)
                        for (int z = 0; z < Size; z++){
                            int c = x * Size + z, top = OpenTop(r, c, water);
                            for (int y = 1; y < Height - 1; y++){
                                if (r.Voxels[c * Height + y] != log) continue;
                                voxels++;
                                bool xs = (x > 0 && r.Voxels[(c - Size) * Height + y] == log) || (x < Size - 1 && r.Voxels[(c + Size) * Height + y] == log);
                                bool zs = (z > 0 && r.Voxels[(c - 1) * Height + y] == log) || (z < Size - 1 && r.Voxels[(c + 1) * Height + y] == log);
                                string where = $"{name}: chunk {r.Origin} ({x}, {z}) y {y}";
                                if (xs && zs && failures.Count < 20) failures.Add(where + ": log neighbours along x and z");
                                int run = 1;
                                if (xs)
                                    for (int k = x + 1; k < Size && r.Voxels[(k * Size + z) * Height + y] == log; k++) run++;
                                else if (zs)
                                    for (int k = z + 1; k < Size && r.Voxels[(x * Size + k) * Height + y] == log; k++) run++;
                                if (run > 2 * d.LengthMax && failures.Count < 20) failures.Add(where + $": a run of {run} logs");
                                if (y == top && r.Voxels[c * Height + y + 1] == 0){
                                    onGround++;
                                    if (spots.Count < 4) spots.Add($"({r.Origin.x + x}, {y}, {r.Origin.y + z})");
                                }
                                else if (top >= 0 && y <= top - 2){
                                    buried++;
                                    bool open = (x > 0 && r.Voxels[(c - Size) * Height + y] == 0) || (x < Size - 1 && r.Voxels[(c + Size) * Height + y] == 0) ||
                                                (z > 0 && r.Voxels[(c - 1) * Height + y] == 0) || (z < Size - 1 && r.Voxels[(c + 1) * Height + y] == 0);
                                    if (open){
                                        exposed++;
                                        if (cuts.Count < 4) cuts.Add($"({r.Origin.x + x}, {y}, {r.Origin.y + z})");
                                    }
                                }
                            }
                        }
                    }

                TestContext.WriteLine($"petrified logs, {name}: {voxels} voxels in {windows.Count} windows of {R} × {R} chunks, {buried} buried ({exposed} open to the air on a slope or cliff), " +
                                      $"{onGround} on the ground; on the ground at {string.Join(" ", spots)}; in a slope at {string.Join(" ", cuts)}");
            }
        }

        /// <summary>
        ///     AD-70, AD-87: per ore, the ore voxels stay within ±10 % of the same world without strata (no shipped row names
        ///     PreferHosts), on two chunks per fixture class; ores with fewer than 200 voxels there are only printed. The ores
        ///     added on top in strata voxels (an ore rule hosted by a strata rule's voxel, or a strata rule that writes an ore,
        ///     the coal seam) may only rise.
        /// </summary>
        [Test]
        public void Ores_StayWithinTenPercentOfTheWorldWithoutStrata(){
            HashSet<ushort> ores = new();
            for (int r = 0; r < _worldGen.Caves.Ores.Length; r++){
                OreRuleDef d = _worldGen.Caves.Ores[r];
                Assert.IsTrue(d.PreferDrop <= 0f, $"ore rule {r} names PreferHosts; this test assumes none does");
                if (d.Ore != 0) ores.Add(d.Ore);
                if (d.DeepOre != 0) ores.Add(d.DeepOre);
            }

            HashSet<ushort> layers = new(), onTop = new();
            for (int r = 0; r < _worldGen.Strata.Count; r++) layers.Add(_worldGen.Strata.Rules[r].Voxel);
            for (int r = 0; r < _worldGen.Caves.Ores.Length; r++){
                OreRuleDef d = _worldGen.Caves.Ores[r];
                if (d.Hosts == OreHosts.Host && layers.Contains(d.Host)) onTop.Add(d.Ore);
            }

            foreach (ushort v in layers)
                if (ores.Contains(v))
                    onTop.Add(v);
            Assert.IsNotEmpty(onTop, "the shipped settings add ores on top in strata voxels");
            // An ore in limestone counts as the ore: the strata bring the limestone, so its version alone can only rise.
            Dictionary<ushort, ushort> plainOf = new();
            for (int v = 1; v < _worldGen.Caves.LimeOre.Length; v++){
                ushort lime = _worldGen.Caves.LimeOre[v];
                if (lime != 0) plainOf.TryAdd(lime, (ushort)v);
            }

            // Without the deep variants apart: the limestone version stands for both.
            ushort Ore(ushort v){
                if (plainOf.TryGetValue(v, out ushort ore)) return ore;
                return v < _worldGen.Caves.LimeOre.Length && _worldGen.Caves.LimeOre[v] != 0 ? plainOf[_worldGen.Caves.LimeOre[v]] : v;
            }

            ores = ores.Select(Ore).ToHashSet();
            onTop = onTop.Select(Ore).ToHashSet();
            WorldGenConfig without = _worldGen;
            without.Strata = _noStrata;
            Dictionary<ushort, long> a = ores.ToDictionary(o => o, _ => 0L), b = ores.ToDictionary(o => o, _ => 0L);
            foreach (int2 origin in DensityFixture.Classes.SelectMany(c => DensityFixture.Chunks(c).Take(2)).Select(c => c * Size)){
                using DensityProbeResult plain = DensityProbe.Run(_graph, without, origin);
                using DensityProbeResult layered = DensityProbe.Run(_graph, _worldGen, origin);
                for (int i = 0; i < plain.Voxels.Length; i++){
                    ushort was = Ore(plain.Voxels[i]), now = Ore(layered.Voxels[i]);
                    if (a.ContainsKey(was)) a[was]++;
                    if (b.ContainsKey(now)) b[now]++;
                }
            }

            List<string> failures = new();
            foreach (ushort ore in ores){
                double ratio = b[ore] / (double)math.max(1, a[ore]);
                bool added = onTop.Contains(ore);
                TestContext.WriteLine($"{_ids.Name(ore)}: {a[ore]} without strata, {b[ore]} with ({ratio - 1:+0.0 %;-0.0 %}){(added ? ", added on top" : "")}");
                if (a[ore] >= 200 && (added ? ratio < .9 : math.abs(ratio - 1) > .1)) failures.Add($"{_ids.Name(ore)}: {a[ore]} -> {b[ore]}");
            }

            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        /// <summary>
        ///     The deep ore variant by depth (§10.6): below the full deep slate for every host, below the deep-slate top for deep
        ///     rock, so tuff near the surface keeps the plain ore; without a deep slate layer, by the host class alone; host
        ///     mode Host and AnyRock never take it.
        /// </summary>
        [Test]
        public void DeepOreVariant_FollowsTheDepth(){
            const ushort stone = 1, tuff = 2, ore = 10, deep = 11;
            CaveConfig caves = default;
            caves.HostClass = new NativeArray<byte>(4, Allocator.Temp);
            try{
                caves.HostClass[stone] = CaveConfig.RockHost;
                caves.HostClass[tuff] = CaveConfig.DeepRockHost;
                caves.DeepSlateTop = 72;
                caves.DeepSlateFull = 64;
                OreRuleDef rule = new(){ Ore = ore, DeepOre = deep, Hosts = OreHosts.Rock };
                Assert.AreEqual(ore, OreVeins.OreAt(tuff, 100, rule, caves), "tuff above the deep-slate top");
                Assert.AreEqual(deep, OreVeins.OreAt(tuff, 70, rule, caves), "tuff between DeepSlateFull and DeepSlateTop");
                Assert.AreEqual(ore, OreVeins.OreAt(stone, 70, rule, caves), "stone between DeepSlateFull and DeepSlateTop");
                Assert.AreEqual(deep, OreVeins.OreAt(stone, 63, rule, caves), "stone below the full deep slate");
                Assert.AreEqual(0, OreVeins.OreAt(3, 10, rule, caves), "no host");
                caves.DeepSlateTop = 0;
                Assert.AreEqual(deep, OreVeins.OreAt(tuff, 200, rule, caves), "no deep slate layer: by host");
                Assert.AreEqual(ore, OreVeins.OreAt(stone, 10, rule, caves), "no deep slate layer: by host");
                caves.DeepSlateTop = 72;
                rule.Hosts = OreHosts.AnyRock;
                Assert.AreEqual(ore, OreVeins.OreAt(tuff, 10, rule, caves), "AnyRock keeps the ore");
            }
            finally{
                caves.HostClass.Dispose();
            }
        }

        #endregion

        #region Bodies and ribbons

        /// <summary>Every voxel P6b may write or overwrite: the rock and deep-rock hosts and the voxels of every rule, body, halo and ribbon.</summary>
        private HashSet<ushort> RockLike(){
            StrataConfig s = _worldGen.Strata;
            CaveConfig caves = _worldGen.Caves;
            HashSet<ushort> rock = new();
            for (int v = 1; v < caves.HostClass.Length; v++)
                if (caves.HostClass[v] == CaveConfig.RockHost || caves.HostClass[v] == CaveConfig.DeepRockHost)
                    rock.Add((ushort)v);
            for (int i = 0; i < s.Count; i++) rock.Add(s.Rules[i].Voxel);
            for (int i = 0; i < s.BodyCount; i++){
                rock.Add(s.Bodies[i].Voxel);
                if (s.Bodies[i].Halo != 0) rock.Add(s.Bodies[i].Halo);
            }

            for (int i = 0; i < s.RibbonCount; i++) rock.Add(s.Ribbons[i].Voxel);
            for (int i = 0; i < _testRibbons.RibbonCount; i++) rock.Add(_testRibbons.Ribbons[i].Voxel);
            for (int i = 0; i < s.Hosts.Length; i++) rock.Add(s.Hosts[i]);
            return rock;
        }

        /// <summary>
        ///     The landscape check of the bodies and ribbons: between <paramref name="a" /> and <paramref name="b" />
        ///     only rock changes into rock, so air, water, lava, soil, sand, snow and ice stay where they are and the surface
        ///     keeps its shape; the first SkinDepth voxels of gentle bare rock keep the biome rock outside the no-skin biomes.
        /// </summary>
        private void LandscapeUnchanged(DensityProbeResult a, DensityProbeResult b, HashSet<ushort> rock, List<string> failures){
            StrataConfig s = _worldGen.Strata;
            CaveConfig caves = _worldGen.Caves;
            for (int i = 0; i < a.Voxels.Length && failures.Count < 20; i++){
                ushort before = a.Voxels[i], after = b.Voxels[i];
                if (before != after && (!rock.Contains(before) || !rock.Contains(after)))
                    failures.Add($"chunk {a.Origin} column {i / Height} y {i % Height}: {_ids.Name(before)} -> {_ids.Name(after)} (not rock to rock)");
            }

            for (int c = 0; c < DensityLayout.Columns && failures.Count < 20; c++){
                int top = a.Heightmap[c];
                if (top != b.Heightmap[c]) failures.Add($"chunk {a.Origin} column {c}: the top moved {top} -> {b.Heightmap[c]}");
                if (top < 1 || MaskWeight(s.NoSkinBiomes, a.BlendBiomes[c], a.BlendWeights[c]) >= .5f || a.Rise[c] >= Strata.GentleRise) continue;
                ushort v = a.Voxels[c * Height + top];
                if (!(v < caves.HostClass.Length && caves.HostClass[v] == CaveConfig.RockHost)) continue;
                for (int d = 0; d < s.SkinDepth; d++)
                    if (a.Voxels[c * Height + top - d] != b.Voxels[c * Height + top - d])
                        failures.Add($"chunk {a.Origin} column {c}: the skin voxel {d} under the gentle bare-rock top {top} became {_ids.Name(b.Voxels[c * Height + top - d])}");
            }
        }

        private int FeatureType(string name){
            for (int i = 0; i < _worldGen.Features.Count; i++)
                if (_worldGen.Features.Types[i].Name == name)
                    return i;
            Assert.Fail($"no feature type {name}");
            return -1;
        }

        /// <summary>
        ///     §10.10 bodies: the nearest salt dome is a RockSalt plug from y 30 up to at least 10 blocks under the
        ///     surface, the nearest pluton a granite dome with a marble halo; around both only rock turns into rock (the
        ///     landscape keeps its shape, AD-86) and the gentle bare rock keeps its skin. The bodies' chunk is compared with
        ///     the same chunk without the bodies.
        /// </summary>
        [TestCase("salt_dome")]
        [TestCase("pluton")]
        public void Bodies_FillTheirFeature_AndLeaveTheLandscape(string feature){
            int type = FeatureType(feature);
            Assert.IsTrue(FeatureList.FindNearest(_graph, _worldGen, type, int2.zero, 20000, out Feature f), $"no {feature} within 20 km");
            StrataBodyDef body = default;
            for (int i = 0; i < _worldGen.Strata.BodyCount; i++)
                if (_worldGen.Strata.Bodies[i].FeatureType == type)
                    body = _worldGen.Strata.Bodies[i];
            Assert.AreNotEqual(0, body.Voxel, $"no body on {feature}");
            HashSet<ushort> rock = RockLike();
            WorldGenConfig with = OnlyDeepSlate(true), without = OnlyDeepSlate(true);
            with.Strata.Logs = default;
            without.Strata = StrataWith(false, true);
            List<string> failures = new();
            int bodyVoxels = 0, haloVoxels = 0;
            int[] rows = new int[Height];
            HashSet<int3> cells = new();
            try{
                int2 centre = (int2)math.floor((float2)f.Centre / Size) * Size;
                foreach (int2 origin in new[]{ centre, centre + new int2(Size, 0), centre - new int2(0, Size) }){
                    using DensityProbeResult a = DensityProbe.Run(_graph, without, origin);
                    using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                    LandscapeUnchanged(a, b, rock, failures);
                    for (int c = 0; c < DensityLayout.Columns; c++){
                        int top = b.Heightmap[c], highest = -1, lowest = int.MaxValue;
                        for (int y = 0; y < Height; y++){
                            int i = c * Height + y;
                            if (a.Voxels[i] == b.Voxels[i]) continue;
                            if (b.Voxels[i] == body.Voxel){
                                bodyVoxels++;
                                rows[y]++;
                                cells.Add(new int3(origin.x + c / Size, y, origin.y + c % Size));
                                highest = math.max(highest, y);
                                lowest = math.min(lowest, y);
                            }
                            else if (body.Halo != 0 && b.Voxels[i] == body.Halo) haloVoxels++;
                        }

                        if (highest < 0 || body.Shape != StrataBodyShape.Plug) continue;
                        if (highest > top - body.TopMin) failures.Add($"chunk {origin} column {c}: the plug reaches y {highest}, {top - highest} under the top {top}");
                        if (lowest < body.Bottom) failures.Add($"chunk {origin} column {c}: the plug starts at y {lowest}, under its bottom {body.Bottom}");
                    }
                }
            }
            finally{
                with.Caves.Ores.Dispose();
                without.Caves.Ores.Dispose();
            }

            // The taper: a plug is narrower low (its stem) than high (its head), a dome wider low than high.
            int yLo = System.Array.FindIndex(rows, n => n > 0), yHi = System.Array.FindLastIndex(rows, n => n > 0);
            float low = yLo < 0 ? 0f : Band(rows, yLo, yHi, .2f), high = yLo < 0 ? 0f : Band(rows, yLo, yHi, .7f);
            // The outline changes with height: part of the narrow end's row lies outside the wide end's row (a straight,
            // only tapered body would hold its narrow rows inside its wide ones).
            int outside = 0, narrowRow = 0;
            if (yLo >= 0){
                bool plugShape = body.Shape == StrataBodyShape.Plug;
                int yNarrow = yLo + (int)((yHi - yLo) * (plugShape ? .2f : .7f)), yWide = yLo + (int)((yHi - yLo) * (plugShape ? .7f : .2f));
                foreach (int3 cell in cells){
                    if (cell.y != yNarrow) continue;
                    narrowRow++;
                    if (!cells.Contains(new int3(cell.x, yWide, cell.z))) outside++;
                }
            }

            TestContext.WriteLine($"{feature} at {f.Centre} r {f.Radius}: {bodyVoxels} body and {haloVoxels} halo voxels in 3 chunks; y {yLo}…{yHi}, " +
                                  $"{low:0} voxels per row at 20 %, {high:0} at 70 %; {outside} of {narrowRow} narrow-end columns outside the wide end");
            if (yLo >= 0 && (body.Drift > 0f || body.Lobe > 0f) && outside == 0)
                failures.Add($"the {feature} keeps one outline at every height: its narrow end lies inside its wide end");
            if (yLo >= 0 && body.Taper > 0f && body.Shape == StrataBodyShape.Plug && low >= high)
                failures.Add($"the plug has no stem: {low:0} voxels per row low, {high:0} high");
            if (yLo >= 0 && body.Taper > 0f && body.Shape == StrataBodyShape.Dome && low <= high)
                failures.Add($"the dome is not wider low: {low:0} voxels per row low, {high:0} high");
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.Greater(bodyVoxels, 1000, $"the {feature} body is (nearly) missing");
            if (body.Halo != 0) Assert.Greater(haloVoxels, 0, $"the {feature} has no halo");
        }

        /// <summary>The mean body voxels per row over 5 rows from <paramref name="share" /> of the way up y [lo, hi].</summary>
        private static float Band(int[] rows, int lo, int hi, float share){
            int y0 = lo + (int)((hi - lo) * share), sum = 0;
            for (int y = y0; y < y0 + 5; y++) sum += rows[math.min(y, rows.Length - 1)];
            return sum / 5f;
        }

        /// <summary>
        ///     §10.10 ribbons: in the volcanic province the basalt dykes: some of the 5 × 5 chunks around the province's
        ///     nearest column get one, each is a wall no wider than its WidthMax (columns per chunk at most (WidthMax + 2) ·
        ///     1.5 chunk sides), it stays TopDepth under the column top, and only rock turns into rock. The chunks are
        ///     compared with the same chunks without the ribbons.
        /// </summary>
        [TestCase(Province.Volcanic, "std:Basalt")]
        public void Ribbons_AreThinWalls_AndLeaveTheLandscape(Province province, string voxel){
            ushort id = (ushort)_ids.ByName(voxel);
            Assert.IsTrue(BiomeLocator.FindProvince(_graph, _worldGen.Layout, _worldGen.Seed, int2.zero, province, out int2 found, out _), $"no {province} province");
            int2 at = RibbonSpot(id, province, found, out StrataRibbonDef def);
            int maxColumns = (int)((def.WidthMax + 2f) * Size * 1.5f);
            HashSet<ushort> rock = RockLike();
            WorldGenConfig with = OnlyDeepSlate(true), without = OnlyDeepSlate(true);
            with.Strata = StrataWith(true, true);
            without.Strata = StrataWith(true, false);
            List<string> failures = new();
            int chunks = 0, ribbonVoxels = 0, inProvince = 0, anyVoxel = 0;
            try{
                int2 o = (int2)math.floor((float2)at / Size) * Size;
                for (int i = -2; i <= 2; i++)
                for (int j = -2; j <= 2; j++){
                    int2 origin = o + new int2(i, j) * Size;
                    using DensityProbeResult a = DensityProbe.Run(_graph, without, origin);
                    using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                    LandscapeUnchanged(a, b, rock, failures);
                    int columns = 0;
                    for (int c = 0; c < DensityLayout.Columns; c++){
                        int highest = -1;
                        for (int y = 0; y < Height; y++){
                            int k = c * Height + y;
                            if (a.Voxels[k] == b.Voxels[k] || b.Voxels[k] != id) continue;
                            highest = y;
                            ribbonVoxels++;
                        }

                        if (highest < 0) continue;
                        columns++;
                        if (highest > b.Heightmap[c] - def.TopDepth)
                            failures.Add($"chunk {origin} column {c}: the ribbon reaches y {highest}, less than {def.TopDepth} under the top {b.Heightmap[c]}");
                    }

                    if (columns > 0) chunks++;
                    for (int c = 0; c < DensityLayout.Columns; c++){
                        if (b.Province[c] == (byte)province) inProvince++;
                        for (int y = 0; y < Height; y++)
                            if (b.Voxels[c * Height + y] == id) anyVoxel++;
                    }
                    if (columns > maxColumns) failures.Add($"chunk {origin}: {columns} ribbon columns, more than {maxColumns} for a wall of {def.WidthMax}");
                }
            }
            finally{
                with.Caves.Ores.Dispose();
                without.Caves.Ores.Dispose();
            }

            TestContext.WriteLine($"{province} (first column {found}), ribbon spot {at}: {voxel} ribbons in {chunks} of 25 chunks, {ribbonVoxels} voxels");
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.Greater(chunks, 0, $"no {voxel} ribbon in the 25 chunks around {at} (from {found}; {inProvince} province columns, {anyVoxel} {voxel} voxels in all)");
        }

        /// <summary>
        ///     A column near <paramref name="from" /> where the province's ribbon of <paramref name="voxel" /> should run: its
        ///     line noise changes sign within 8 blocks and its piece noise passes, and the column lies in the province. A
        ///     ribbon at wavelength 700…900 crosses a 5 × 5 chunk window only now and then, so the window goes where the
        ///     noise says.
        /// </summary>
        private int2 RibbonSpot(ushort voxel, Province province, int2 from, out StrataRibbonDef d){
            d = default;
            bool any = false;
            for (int r = 0; r < _testRibbons.RibbonCount && !any; r++){
                d = _testRibbons.Ribbons[r];
                any = d.Voxel == voxel && ((d.Provinces >> (int)province) & 1) != 0;
            }

            Assert.IsTrue(any, $"no ribbon of voxel {voxel} in province {province}");
            uint seed = _worldGen.Seed;
            List<int2> spots = new();
            const int step = 8, reach = 1024;
            for (int z = -reach; z <= reach; z += step)
            for (int x = -reach; x <= reach; x += step){
                int2 p = from + new int2(x, z);
                float n = SeededSimplex.Noise((float2)p * d.Frequency, seed, d.Salt);
                float nx = SeededSimplex.Noise((float2)(p + new int2(step, 0)) * d.Frequency, seed, d.Salt);
                float nz = SeededSimplex.Noise((float2)(p + new int2(0, step)) * d.Frequency, seed, d.Salt);
                if (n * nx > 0f && n * nz > 0f) continue;
                if (d.HasPieces && SeededSimplex.Noise((float2)p * d.PieceFrequency, seed, d.Salt + 2) < d.PieceThreshold + .1f) continue;
                spots.Add(p);
            }

            spots.Sort((a, b) => math.lengthsq((float2)(a - from)).CompareTo(math.lengthsq((float2)(b - from))));
            int tries = 0;
            foreach (int2 p in spots){
                if (++tries > 40) break;
                int2 co = (int2)math.floor((float2)p / Size) * Size;
                using DensityProbeResult r = DensityProbe.Run(_graph, _worldGen, co);
                if (r.Province[(p.x - co.x) * Size + p.y - co.y] == (byte)province) return p;
            }

            Assert.Fail($"no ribbon spot of {province} within {reach} blocks of {from} ({spots.Count} sign changes, {tries} tried)");
            return from;
        }

        #endregion

        #region Validator

        private static VoxelAsset Voxel(string name){
            VoxelAsset v = ScriptableObject.CreateInstance<VoxelAsset>();
            v.name = name;
            return v;
        }

        /// <summary>AD-86: a rule whose hosts hold a biome's top (soil, sand) is refused; the biome's own stone and rock are allowed.</summary>
        [Test]
        public void Validator_RefusesSurfaceTopHosts(){
            VoxelAsset grass = Voxel("TestGrass"), dirt = Voxel("TestDirt"), stone = Voxel("TestStone"), band = Voxel("TestBand");
            Biome biome = ScriptableObject.CreateInstance<Biome>();
            BiomeSet set = ScriptableObject.CreateInstance<BiomeSet>();
            try{
                biome.TopBlock = grass;
                biome.UnderBlock = dirt;
                biome.StoneBlock = stone;
                set.Biomes = new List<Biome>{ biome };
                StrataSettings s = new(){ Rules = new List<StrataRule>{ new(){ Voxel = band, Hosts = new List<VoxelAsset>{ stone }, Salt = 1 } } };
                Assert.IsEmpty(StrataRules.Errors(s, Strata.SurfaceTops(set)).ToList(), "the stone block is a host");
                s.Rules[0].Hosts.Add(dirt);
                List<string> errors = StrataRules.Errors(s, Strata.SurfaceTops(set)).ToList();
                Assert.IsTrue(errors.Any(e => e.Contains("TestDirt") && e.Contains("a surface-top voxel")), string.Join("\n", errors));
            }
            finally{
                Object.DestroyImmediate(set);
                Object.DestroyImmediate(biome);
                foreach (VoxelAsset v in new[]{ grass, dirt, stone, band }) Object.DestroyImmediate(v);
            }
        }

        /// <summary>The other checks: the stride, the period above the thickness, distinct salts, a voxel per rule.</summary>
        [Test]
        public void Validator_RefusesBadStrideThicknessSaltAndMissingVoxel(){
            VoxelAsset band = Voxel("TestBand");
            try{
                StrataSettings s = new(){
                    DatumStride = 30,
                    Rules = new List<StrataRule>{
                        new(){ Voxel = band, Period = 6, ThicknessMin = 2, ThicknessMax = 6, Salt = 1 },
                        new(){ Voxel = null, Salt = 1 }
                    }
                };
                List<string> errors = StrataRules.Errors(s, null).ToList();
                string text = string.Join("\n", errors);
                Assert.IsTrue(errors.Any(e => e.Contains("DatumStride")), text);
                Assert.IsTrue(errors.Any(e => e.Contains("below the Period")), text);
                Assert.IsTrue(errors.Any(e => e.Contains("used twice")), text);
                Assert.IsTrue(errors.Any(e => e.Contains("Voxel is missing")), text);
                Assert.IsEmpty(StrataRules.Errors(new StrataSettings(), null).ToList(), "the defaults are valid");
            }
            finally{
                Object.DestroyImmediate(band);
            }
        }

        /// <summary>A body names a feature type and keeps its halo inside the feature's smallest radius; a ribbon stays at most 8 wide.</summary>
        [Test]
        public void Validator_RefusesUnknownFeatureWideHaloAndWideRibbon(){
            VoxelAsset salt = Voxel("TestSalt"), rim = Voxel("TestRim"), dyke = Voxel("TestDyke"), water = Voxel("TestWater"), bedrock = Voxel("TestBedrock");
            try{
                List<FeatureType> features = new(){ new FeatureType{ Name = "dome", RadiusMin = 10, RadiusMax = 20, Spacing = 64 } };
                StrataSettings s = new(){
                    Bodies = new List<StrataBody>{
                        new(){ Feature = "dome", Voxel = salt, Halo = rim, HaloMin = 2, HaloMax = 4, Salt = 1 },
                        new(){ Feature = "nowhere", Voxel = salt, Salt = 2 }
                    },
                    Ribbons = new List<StrataRibbon>{ new(){ Voxel = dyke, WidthMin = 1, WidthMax = 3, Salt = 1 } }
                };
                List<string> errors = StrataRules.Errors(s, null, features).ToList();
                Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
                Assert.IsTrue(errors[0].Contains("\"nowhere\" is no feature type"), errors[0]);
                s.Bodies.RemoveAt(1);
                s.Bodies[0].HaloMax = 10;
                s.Ribbons[0].WidthMax = 9;
                errors = StrataRules.Errors(s, null, features).ToList();
                string text = string.Join("\n", errors);
                Assert.IsTrue(errors.Any(e => e.Contains("HaloMax 10 must be below the radius 10")), text);
                Assert.IsTrue(errors.Any(e => e.Contains("WidthMax")), text);

                // A body feature spaced tighter than 2 · (RadiusMax + the bend fade) / 3, a liquid and the bedrock are refused.
                s.Bodies[0].HaloMax = 4;
                s.Ribbons[0].WidthMax = 3;
                Assert.IsEmpty(StrataRules.Errors(s, null, features, bedrock).ToList(), "the fixed settings are valid");
                features[0].Spacing = 20;
                errors = StrataRules.Errors(s, null, features, bedrock).ToList();
                Assert.IsTrue(errors.Any(e => e.Contains("the spacing 20")), string.Join("\n", errors));
                features[0].Spacing = 64;
                water.category = Engine.Scripts.VoxelConfig.Data.Voxel.VoxelCategory.Liquids;
                s.Ribbons[0].Voxel = water;
                s.Bodies[0].Hosts = new List<VoxelAsset>{ bedrock };
                errors = StrataRules.Errors(s, null, features, bedrock).ToList();
                text = string.Join("\n", errors);
                Assert.IsTrue(errors.Any(e => e.Contains("Ribbons[0].Voxel TestWater is a liquid")), text);
                Assert.IsTrue(errors.Any(e => e.Contains("Hosts holds TestBedrock, a liquid or the bedrock")), text);
            }
            finally{
                foreach (VoxelAsset v in new[]{ salt, rim, dyke, water, bedrock }) Object.DestroyImmediate(v);
            }
        }

        #endregion
    }
}
