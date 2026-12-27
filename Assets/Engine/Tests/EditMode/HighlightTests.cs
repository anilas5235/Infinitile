using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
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
    ///     The cave highlights (§10.19) on the shipped settings and the five report seeds: how often they come, that every chunk lists
    ///     the same ones, and what their finished voxels hold: air, water and lava that touch no other cave, closed under the
    ///     ground and joined to the caves round them.
    /// </summary>
    [Category(TestAreas.Caves)]
    public class HighlightTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>Half the side of the square searched per seed.</summary>
        private const int Half = 6144;

        private CompiledNoiseGraph _graph;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _highlights = new();
        private FixtureVoxelIds _ids;
        private readonly List<NativeArray<FeatureTypeDef>> _copies = new();
        private int _type;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            _ids = new FixtureVoxelIds();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
                cfg.Seed = seed;
                DensityFixture.UseShippedSurface(ref cfg, _graph);
                _configs[seed] = cfg;
                _type = cfg.Features.TypeIndex("highlight");
                Assert.GreaterOrEqual(_type, 0, "the shipped settings have a highlight row");
                _highlights[seed] = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1))
                    .Where(f => f.Type == _type && math.all(f.Centre >= -Half) && math.all(f.Centre < Half)).OrderBy(f => math.lengthsq((float2)f.Centre)).ToArray();
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            foreach (NativeArray<FeatureTypeDef> types in _copies) types.Dispose();
            _copies.Clear();
            _graph?.Dispose();
        }

        private static string Name(in Feature f){
            return HighlightShapes.Names[f.Variant];
        }

        private static string At(uint seed, in Feature f){
            return $"seed {seed}, {Name(f)} at {f.Centre}";
        }

        /// <summary>The highlights the voxel tests build: the nearest <paramref name="each" /> of every kind over the seeds.</summary>
        private IEnumerable<(uint seed, Feature f)> Built(int each){
            for (int kind = 0; kind < HighlightShapes.Names.Length; kind++){
                List<(uint, Feature)> found = new();
                for (int i = 0; found.Count < each && i < 400; i++)
                    foreach (uint seed in BiomeWorldReport.Seeds){
                        Feature[] own = _highlights[seed].Where(f => f.Variant == kind).ToArray();
                        if (i < own.Length && found.Count < each) found.Add((seed, own[i]));
                    }

                foreach ((uint, Feature) f in found) yield return f;
            }
        }

        // ---- Placing -----------------------------------------------------------------------------------------------------

        [Test]
        public void Row_IsValid(){
            WorldGenSettings shipped = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath));
            try{
                CollectionAssert.IsEmpty(FeatureRules.Errors(shipped.Features).ToArray());
                FeatureType row = shipped.Features.Single(f => f.Shape == FeatureShape.Highlight);
                TestContext.WriteLine($"the worst chunk lists {FeatureRules.WorstChunkList(shipped.Features)} of {FeatureList.ChunkCapacity}");
                int spacing = row.Spacing;
                row.Spacing = 2 * HighlightShapes.ReachMax - 1;
                StringAssert.Contains("Spacing must keep two rooms apart", string.Join("\n", FeatureRules.Errors(shipped.Features)));
                row.Spacing = spacing;
                shipped.Features.Add(row);
                StringAssert.Contains("only one highlight row may be active", string.Join("\n", FeatureRules.Errors(shipped.Features)));
                shipped.Features.RemoveAt(shipped.Features.Count - 1);
                row.ShapeRadiusMax = row.RadiusMax = 80;
                row.ListRadiusAdd = 0;
                StringAssert.Contains("RadiusMax must cover the largest room", string.Join("\n", FeatureRules.Errors(shipped.Features)));
                CollectionAssert.IsEmpty(FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves).ToArray());
                int lava = shipped.Caves.LavaLevel, aquifer = shipped.Caves.AquiferLavaMaxLevel;
                shipped.Caves.LavaLevel = HighlightShapes.FloorMin;
                StringAssert.Contains("lava stands in its rooms", string.Join("\n", FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves)));
                shipped.Caves.LavaLevel = lava;
                shipped.Caves.AquiferLavaMaxLevel = HighlightShapes.LakeMin;
                StringAssert.Contains("lakes lie beside lava", string.Join("\n", FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves)));
                shipped.Caves.AquiferLavaMaxLevel = aquifer;
                shipped.Caves.Enabled = false;
                StringAssert.Contains("rooms are never carved", string.Join("\n", FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves)));
            }
            finally{
                UnityEngine.Object.DestroyImmediate(shipped);
            }
        }

        /// <summary>A graph without what the kinds and places read is refused by name, instead of a world without highlights.</summary>
        [TestCase(GraphOutputs.CaveMossy)]
        [TestCase(GraphOutputs.ProvinceA)]
        [TestCase("cave_system")]
        [TestCase(GraphOutputs.CavePatch)]
        public void Row_NeedsItsPartsOfTheGraph(string part){
            NoiseGraph graph = NoiseGraphJson.Parse(ShippedNoiseGraph.LoadJson());
            // Another name is another noise; the caves themselves still find it.
            string json = part is "cave_system" or GraphOutputs.CavePatch ? NoiseGraphJson.Write(graph).Replace($"\"{part}\"", $"\"{part}_renamed\"") : null;
            if (json == null){
                Assert.IsTrue(graph.Outputs.Remove(part));
                json = NoiseGraphJson.Write(graph);
            }

            GraphCompileResult r = GraphCompiler.Compile(json, "no-" + part + ".json");
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            FeatureConfig features = _configs[DensityFixture.Seed].Features;
            try{
                StringAssert.Contains($"\"{part}\"", FeatureList.Bind(features, r.Graph));
            }
            finally{
                r.Graph.Dispose();
                Assert.IsNull(FeatureList.Bind(features, _graph));
            }
        }

        /// <summary>For shot lists: where the bridges of a ravine are, and a free place 15 blocks before each, a little higher.</summary>
        private static string Views(in Feature f){
            HighlightShapes.Space s = HighlightShapes.Space.Of(f);
            string text = "";
            for (int i = 0; i < s.Bridges; i++){
                int3 bridge = new((int2)math.round(Middle(s, s.BridgeAlong[i])), (int)s.BridgeHigh[i]);
                text += $", bridge ({bridge.x}, {bridge.z}, {bridge.y})";
                float along = s.BridgeAlong[i] + (s.BridgeAlong[i] > 0f ? -15f : 15f);
                text += $" from ({Middle(s, along).x:0}, {bridge.z + 7}, {Middle(s, along).y:0})";
            }

            return text;
        }

        /// <summary>The middle of a ravine's open width at a place along its axis.</summary>
        private static float2 Middle(in HighlightShapes.Space s, float along){
            float2 best = s.Middle + along * s.Axis;
            float least = float.MaxValue;
            for (float side = -8f; side <= 8f; side += .5f){
                float2 p = s.Middle + along * s.Axis + side * new float2(-s.Axis.y, s.Axis.x);
                if (!s.At((int)math.round(p.x), (int)math.round(p.y), out HighlightShapes.Column c) || math.abs(c.Beside) >= least) continue;
                least = math.abs(c.Beside);
                best = p;
            }

            return best;
        }

        /// <summary>About one highlight per km² of land over the five seeds, of all kinds, each with its room under the ground.</summary>
        [Test]
        public void Highlights_AreRare_AndOfEveryKind(){
            int[] kinds = new int[HighlightShapes.Names.Length];
            int all = 0;
            double land = 0;
            StringBuilder s = new();
            foreach (uint seed in BiomeWorldReport.Seeds){
                const int step = 64, side = 2 * Half / step;
                int2[] grid = Enumerable.Range(0, side * side).Select(i => new int2(i % side, i / side) * step - Half).ToArray();
                float[] v = GraphEvaluator.SamplePoints(_graph, seed, grid, new[]{ GraphOutputs.SurfaceUnfeatured }, out _);
                float sea = _configs[seed].WaterLevel;
                double km2 = v.Count(g => g > sea) * (double)step * step / 1e6;
                Feature[] own = _highlights[seed];
                Feature[] dry = own.Where(f => f.BaseY > sea).ToArray();
                foreach (Feature f in dry) kinds[f.Variant]++;
                all += dry.Length;
                land += km2;
                s.AppendLine($"seed {seed}: {dry.Length} on {km2:0.0} km² of land ({dry.Length / km2:0.00} per km²), {own.Length - dry.Length} under the sea; {own.Count(f => f.Level >= 0 && f.Fluid == 2)} with lava");
                foreach (Feature f in own.GroupBy(f => f.Variant * 8 + f.Fluid * 2 + f.Activity).OrderBy(g => g.Key).SelectMany(g => g.Take(5)))
                    s.AppendLine($"  {Name(f)} at {f.Centre}, ground {f.BaseY:0}, y {f.Foot:0}…{f.Top:0}, half {f.ShapeRadius}, width {f.Notch:0.00}/{f.Crater:0.0}, level {f.Level}, depth {f.Depth:0.0}, tube {f.Flow:0}, moss {f.Activity}, arrive at {HighlightShapes.Stand(f)}, tube toward {f.Dir}, axis {HighlightShapes.Space.Of(f).Axis}{Views(f)}");
                for (int i = 0; i < own.Length; i++){
                    Feature f = own[i];
                    Assert.LessOrEqual(f.Top, f.BaseY - HighlightShapes.Roof, At(seed, f));
                    Assert.AreEqual(1f, math.length(f.Dir), 1e-3f, At(seed, f));
                    Assert.AreNotEqual(new int3(f.Centre.x, (int)HighlightShapes.Space.Of(f).TubeY, f.Centre.y), HighlightShapes.Stand(f), "no dry ground to arrive on: " + At(seed, f));
                    Assert.GreaterOrEqual(HighlightShapes.Stand(f).y, HighlightShapes.FloorMin - 1, "arrives over the lava: " + At(seed, f));
                    for (int j = 0; j < i; j++) Assert.GreaterOrEqual(math.distance((float2)own[j].Centre, f.Centre), 2f * HighlightShapes.ReachMax, At(seed, f));
                }
            }

            s.AppendLine($"{all} on {land:0} km² of land: {all / land:0.00} per km²; " + string.Join(", ", kinds.Select((n, k) => $"{HighlightShapes.Names[k]} {n} ({n / land:0.00} per km²)")));
            TestContext.WriteLine(s);
            Assert.That(all / land, Is.InRange(.7, 1.3));
            foreach (int n in kinds) Assert.Greater(n, 0);
        }

        /// <summary>The chunks at every end of a highlight list it with the same record, and so does a search of one column.</summary>
        [Test]
        public void Highlights_AreTheSameInEveryChunk(){
            foreach ((uint seed, Feature f) in Built(3)){
                Feature[] one = FeatureList.Find(_graph, _configs[seed], f.Centre, f.Centre).Where(o => o.Type == _type && o.Centre.Equals(f.Centre)).ToArray();
                Assert.AreEqual(f, one.Single(), At(seed, f));
                for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++){
                    int2 origin = (int2)math.floor((float2)(f.Centre + new int2(x, z) * HighlightShapes.ReachMax) / N) * N;
                    using DensityProbeResult p = DensityProbe.Run(_graph, _configs[seed], origin, DensityChunk.PassP1);
                    Feature[] same = Enumerable.Range(0, p.FeatureCount).Select(i => p.Features[i]).Where(o => o.Type == _type && o.Centre.Equals(f.Centre)).ToArray();
                    Assert.AreEqual(1, same.Length, $"{At(seed, f)}: the chunk at {origin}");
                    Assert.AreEqual(f, same[0], $"{At(seed, f)}: the chunk at {origin} has another record");
                }
            }
        }

        /// <summary>A highlight's columns, box and lowest and highest voxel agree with its voxels, and a visitor arrives inside.</summary>
        [Test]
        public void Shapes_StayInTheirBounds(){
            foreach ((uint seed, Feature f) in Built(2)){
                HighlightShapes.Space s = HighlightShapes.Space.Of(f);
                s.Bounds(out int2 lo, out int2 hi);
                int reach = HighlightShapes.ReachMax;
                Assert.IsTrue(math.all(lo >= f.Centre - reach) && math.all(hi <= f.Centre + reach), $"{At(seed, f)}: {lo}…{hi}");
                int open = 0;
                for (int x = f.Centre.x - reach; x <= f.Centre.x + reach; x++)
                for (int z = f.Centre.y - reach; z <= f.Centre.y + reach; z++){
                    if (!s.At(x, z, out HighlightShapes.Column c)) continue;
                    for (int y = 0; y < 256; y++){
                        if (!s.Takes(c, y)) continue;
                        open++;
                        if (x < lo.x || z < lo.y || x > hi.x || z > hi.y) Assert.Fail($"{At(seed, f)}: ({x}, {y}, {z}) lies outside its box");
                        if (y < s.Lowest || y > s.Highest) Assert.Fail($"{At(seed, f)}: ({x}, {y}, {z}) lies outside {s.Lowest}…{s.Highest}");
                        if (y < c.Low || y > c.High) Assert.Fail($"{At(seed, f)}: ({x}, {y}, {z}) lies outside {c.Low}…{c.High}");
                    }
                }

                int3 stand = HighlightShapes.Stand(f);
                TestContext.WriteLine($"{At(seed, f)}: {open} voxels, arrive at {stand}");
                Assert.Greater(open, 2000, At(seed, f));
                Assert.IsTrue(HighlightShapes.Contains(f, stand.x, stand.y, stand.z, 400) && HighlightShapes.Contains(f, stand.x, stand.y + 1, stand.z, 400), $"{At(seed, f)}: {stand}");
            }
        }

        // ---- Voxels ------------------------------------------------------------------------------------------------------

        /// <summary>The finished voxels of the whole chunks round a highlight.</summary>
        private sealed class Block{
            public int3 Lo;
            public int Size, Rows;
            public ushort[] Voxels;
            public byte[] Solid;
            public short[] Top;

            public int Index(int3 p){
                return ((p.x - Lo.x) * Size + p.z - Lo.z) * Rows + p.y - Lo.y;
            }

            /// <summary>The index of the voxel beside <paramref name="i" /> on <paramref name="side" /> of <see cref="Sides" />; -1 outside the block.</summary>
            public int Beside(int i, int side){
                int column = i / Rows;
                return side switch{
                    0 => column / Size < Size - 1 ? i + Size * Rows : -1,
                    1 => column / Size > 0 ? i - Size * Rows : -1,
                    2 => column % Size < Size - 1 ? i + Rows : -1,
                    3 => column % Size > 0 ? i - Rows : -1,
                    4 => i % Rows < Rows - 1 ? i + 1 : -1,
                    _ => i % Rows > 0 ? i - 1 : -1
                };
            }

            public bool Has(int3 p){
                return math.all(p >= Lo) && p.x < Lo.x + Size && p.z < Lo.z + Size && p.y < Lo.y + Rows;
            }
        }

        /// <summary>The block round a highlight, its chunks' edges moved by <paramref name="shift" /> columns.</summary>
        private Block Build(in WorldGenConfig cfg, in Feature f, int shift = 0){
            HighlightShapes.Space.Of(f).Bounds(out int2 a, out int2 z1);
            int2 lo = (int2)math.floor((float2)(a - 24 - shift) / N) * N + shift, hi = (int2)math.floor((float2)(z1 + 24 - shift) / N) * N + shift;
            int size = math.max(hi.x - lo.x, hi.y - lo.y) + N, low = math.max(0, (int)f.Foot - 40), rows = math.min(H, (int)f.Top + 40) - low;
            Block b = new(){ Lo = new int3(lo.x, low, lo.y), Size = size, Rows = rows, Voxels = new ushort[size * size * rows], Solid = new byte[size * size * rows], Top = new short[size * size] };
            int side = size / N;
            const int batch = 16;
            for (int first = 0; first < side * side; first += batch){
                int count = math.min(batch, side * side - first);
                DensityProbeResult[] results = new DensityProbeResult[count];
                NativeArray<DensityWorkCounters>[] counters = new NativeArray<DensityWorkCounters>[count];
                using NativeArray<JobHandle> handles = new(count, Allocator.Temp);
                NativeArray<JobHandle> open = handles;
                for (int k = 0; k < count; k++){
                    int2 at = new int2((first + k) / side, (first + k) % side) * N;
                    DensityProbeJob<ShippedNoiseGraphCode> job = DensityProbe.Create<ShippedNoiseGraphCode>(_graph, cfg, lo + at, DensityChunk.PassFill, out results[k]);
                    counters[k] = job.Counters;
                    open[k] = job.Schedule();
                }

                JobHandle.CompleteAll(open);
                for (int k = 0; k < count; k++){
                    int2 at = new int2((first + k) / side, (first + k) % side) * N;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int from = (x * N + z) * H + low, to = ((at.x + x) * size + at.y + z) * rows;
                        NativeArray<ushort>.Copy(results[k].Voxels, from, b.Voxels, to, rows);
                        NativeArray<byte>.Copy(results[k].Solid, from, b.Solid, to, rows);
                        b.Top[(at.x + x) * size + at.y + z] = results[k].Heightmap[x * N + z];
                    }

                    results[k].Dispose();
                    counters[k].Dispose();
                }
            }

            return b;
        }

        private static readonly int3[] Sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1), new(0, 1, 0), new(0, -1, 0) };

        /// <summary>The voxels of the block that are the highlight's by its shape, without those on the block's outside; column by column from the lowest up.</summary>
        private static List<int3> Shape(in HighlightShapes.Space space, Block b){
            List<int3> shape = new();
            for (int x = b.Lo.x + 1; x < b.Lo.x + b.Size - 1; x++)
            for (int z = b.Lo.z + 1; z < b.Lo.z + b.Size - 1; z++){
                if (!space.At(x, z, out HighlightShapes.Column c)) continue;
                for (int y = math.max(b.Lo.y + 1, c.Low); y <= math.min(b.Lo.y + b.Rows - 2, c.High); y++)
                    if (space.Takes(c, y))
                        shape.Add(new int3(x, y, z));
            }

            return shape;
        }

        /// <summary>
        ///     The voxels through which a highlight opens to the surface: its own open voxels beside the air or the sea over the
        ///     ground, and voxels of its shape under too little rock that are open only because of it.
        /// </summary>
        private int Holes(in WorldGenConfig cfg, in Feature f, Block b, List<int3> shape, out string where){
            Block without = null;
            int holes = 0, sideways = 0;
            where = "";
            foreach (int3 p in shape){
                int i = b.Index(p);
                if (b.Solid[i] is 0 or 1) continue;
                int top = b.Top[(p.x - b.Lo.x) * b.Size + p.z - b.Lo.z];
                string how = null;
                if (p.y > top - HighlightShapes.ColumnRoof){
                    without ??= Build(Without(cfg), f);
                    if (without.Solid[i] == 1) how = $"{top - p.y} under the ground";
                }
                else
                    for (int d = 0; d < Sides.Length; d++)
                        if (how == null && b.Solid[b.Beside(i, d)] == 0){
                            how = $"open toward {Sides[d]}";
                            if (Sides[d].y == 0) sideways++;
                        }
                if (how != null && holes++ < 3) where += $"{p} {how}; ";
            }

            if (holes > 0) where += $"{sideways} of them sideways";
            return holes;
        }

        /// <summary><paramref name="cfg" /> with the highlights switched off. Its feature types are a copy to dispose with the test.</summary>
        private WorldGenConfig Without(WorldGenConfig cfg){
            NativeArray<FeatureTypeDef> types = new(cfg.Features.Types, Allocator.Persistent);
            _copies.Add(types);
            FeatureTypeDef row = types[_type];
            row.Rarity = 0f;
            types[_type] = row;
            cfg.Features.Types = types;
            return cfg;
        }

        /// <summary>Whether two free blocks over each other lead from the far end of the tube into the room.</summary>
        private static bool WayIn(in HighlightShapes.Space space, Block b){
            Queue<int3> queue = new();
            bool[] seen = new bool[b.Voxels.Length];
            // Marks the voxel, so that the search below asks the shape about each only once.
            bool FreeAndNew(int3 p){
                if (!b.Has(p) || p.y + 1 >= b.Lo.y + b.Rows) return false;
                int i = b.Index(p);
                if (seen[i] || b.Voxels[i] != 0 || b.Voxels[i + 1] != 0) return false;
                return seen[i] = true;
            }

            for (int x = b.Lo.x; x < b.Lo.x + b.Size; x++)
            for (int z = b.Lo.z; z < b.Lo.z + b.Size; z++){
                float along = math.dot(new float2(x, z) - space.Middle, space.Dir) - space.TubeFrom;
                if (along < space.TubeLength - 3f || !space.At(x, z, out HighlightShapes.Column c) || !c.Tube) continue;
                for (int y = c.Low; y <= c.High; y++){
                    int3 p = new(x, y, z);
                    if (space.Takes(c, y) && FreeAndNew(p)) queue.Enqueue(p);
                }
            }

            while (queue.Count > 0){
                int3 q = queue.Dequeue();
                if (space.At(q.x, q.z, out HighlightShapes.Column c) && c.Room && !c.Tube) return true;
                foreach (int3 d in Sides){
                    int3 n = q + d;
                    if (FreeAndNew(n) && space.At(n.x, n.z, out c) && space.Takes(c, n.y)) queue.Enqueue(n);
                }
            }

            return false;
        }

        /// <summary>
        ///     On the finished voxels of the highlights with the least rock between them and the ground, over their roofs or beside
        ///     them: none opens to the surface. Most of them on land: under the sea the rock skin keeps every cave closed too.
        /// </summary>
        [Test]
        [SlowTest]
        public void Highlights_NearTheSurface_StayClosed(){
            const int step = 4;
            // A slope can open a room sideways: what its columns' ground falls to beside them counts.
            List<(float rock, uint seed, Feature f)> tight = new();
            foreach (uint seed in BiomeWorldReport.Seeds){
                List<int2> points = new();
                List<(Feature f, int first, int side)> rooms = new();
                foreach (Feature f in _highlights[seed]){
                    int side = 2 * ((HighlightShapes.HalfMax + 24) / step) + 1;
                    rooms.Add((f, points.Count, side));
                    for (int i = 0; i < side * side; i++) points.Add(f.Centre + step * (new int2(i / side, i % side) - side / 2));
                }

                float[] ground = GraphEvaluator.SamplePoints(_graph, seed, points.ToArray(), new[]{ GraphOutputs.SurfaceUnfeatured }, out _);
                foreach ((Feature f, int first, int side) in rooms){
                    HighlightShapes.Space space = HighlightShapes.Space.Of(f);
                    float rock = float.MaxValue;
                    for (int x = 1; x < side - 1; x++)
                    for (int z = 1; z < side - 1; z++){
                        int2 at = points[first + x * side + z];
                        if (!space.At(at.x, at.y, out HighlightShapes.Column c)) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        for (int dz = -1; dz <= 1; dz++) rock = math.min(rock, ground[first + (x + dx) * side + z + dz] - c.High);
                    }

                    tight.Add((rock, seed, f));
                }
            }

            List<string> bad = new();
            foreach ((float rock, uint seed, Feature f) in tight.OrderBy(t => t.rock).GroupBy(t => t.f.BaseY > _configs[t.seed].WaterLevel + 10).SelectMany(g => g.Take(g.Key ? 9 : 3))){
                Block b = Build(_configs[seed], f);
                int holes = Holes(_configs[seed], f, b, Shape(HighlightShapes.Space.Of(f), b), out string where);
                TestContext.WriteLine($"{At(seed, f)}: about {rock:0} blocks of rock, {holes} openings {where}");
                if (holes > 0) bad.Add($"{At(seed, f)}: {holes} openings to the surface: {where}");
            }

            CollectionAssert.IsEmpty(bad, string.Join("\n", bad));
        }

        /// <summary>
        ///     Ravines in karst caves, where rimstone terraces grow, hold their own water alone, also where every candidate for a pool
        ///     or a terrace stands.
        /// </summary>
        [Test]
        public void Ravines_TakeNoPoolsOfTheCaves(){
            List<(uint seed, Feature f)> karst = new();
            foreach (uint seed in BiomeWorldReport.Seeds){
                Feature[] own = _highlights[seed].Where(f => f.Variant == (byte)HighlightKind.Ravine).ToArray();
                float[] v = GraphEvaluator.SamplePoints(_graph, seed, own.Select(f => f.Centre).ToArray(), new[]{ GraphOutputs.CaveKarst }, out _);
                karst.AddRange(own.Where((_, i) => v[i] >= .9f).Take(3).Select(f => (seed, f)));
            }

            Assert.GreaterOrEqual(karst.Count, 6, "ravines in karst caves");
            List<string> bad = new();
            int tried = 0;
            foreach ((uint seed, Feature f) in karst){
                WorldGenConfig cfg = _configs[seed];
                cfg.Caves.FloorPoolChance = cfg.Caves.FloorPoolLargeChance = cfg.Caves.RimstoneChance = 1f;
                Block b = Build(cfg, f);
                HighlightShapes.Space space = HighlightShapes.Space.Of(f);
                // The control: pools in the caves round the ravine, without its own water and the sea's.
                int foreign = 0, around = 0;
                for (int x = b.Lo.x + 1; x < b.Lo.x + b.Size - 1; x++)
                for (int z = b.Lo.z + 1; z < b.Lo.z + b.Size - 1; z++)
                for (int y = b.Lo.y + 1; y < b.Lo.y + b.Rows - 1; y++){
                    int3 p = new(x, y, z);
                    if (b.Voxels[b.Index(p)] != cfg.WaterVoxel || b.Voxels[b.Index(p + new int3(0, 1, 0))] != 0) continue;
                    bool own = space.At(x, z, out HighlightShapes.Column c) && c.Room;
                    if (own && space.Takes(c, y + 1) && !space.Wet(c, y)) foreign++;
                    else if (!(own && space.Wet(c, y)) && y < cfg.WaterLevel - 8) around++;
                }

                TestContext.WriteLine($"{At(seed, f)}: {foreign} columns of foreign water, {around} in the caves round it");
                if (around > 0) tried++;
                if (foreign > 0) bad.Add($"{At(seed, f)}: {foreign} columns of water that are not its own");
            }

            CollectionAssert.IsEmpty(bad, string.Join("\n", bad));
            Assert.GreaterOrEqual(tried, 6, "ravines with pools in the caves round them");
        }

        /// <summary>
        ///     What stands in the rooms is the same in a chunk and in the chunks moved by half a chunk: columns, boulders and
        ///     glow-worms go on across every edge. Without the pools and terraces, whose places are the chunk's own.
        /// </summary>
        [Test]
        public void Dress_ContinuesAcrossTheChunks(){
            Dictionary<HighlightKind, int> dressed = new();
            List<string> bad = new();
            foreach ((uint seed, Feature f) in Built(4)){
                HighlightKind kind = (HighlightKind)f.Variant;
                bool boulders = kind == HighlightKind.GiantHall && f.Level < 0, worms = kind == HighlightKind.CaveLake && f.Activity != 0;
                if (kind != HighlightKind.DripstoneDome && !boulders && !worms) continue;
                WorldGenConfig cfg = _configs[seed];
                cfg.Caves.FloorPools = false;
                cfg.Caves.RimstoneChance = 0f;
                cfg.Caves.Geodes = false;
                cfg.Caves.Decor.Enabled = false;
                Block a = Build(cfg, f), b = Build(cfg, f, N / 2);
                // The caves' ordinary dressing has edges of its own: only the highlight's dress is compared, on boulders the rock under it.
                int deep = cfg.Caves.DeepSlateVoxel, dress = boulders ? cfg.Caves.DeepSlateHost : worms ? cfg.Caves.Decor.GlowWorm : _ids.ByName("std:Dripstone");
                HighlightShapes.Space space = HighlightShapes.Space.Of(f);
                int differ = 0, own = 0;
                string where = "";
                for (int x = math.max(a.Lo.x, b.Lo.x); x < math.min(a.Lo.x + a.Size, b.Lo.x + b.Size); x++)
                for (int z = math.max(a.Lo.z, b.Lo.z); z < math.min(a.Lo.z + a.Size, b.Lo.z + b.Size); z++){
                    if (!space.At(x, z, out HighlightShapes.Column c) || !c.Room) continue;
                    for (int y = (int)math.floor(c.Floor - c.Fallen); y <= c.High; y++){
                        int3 p = new(x, y, z);
                        bool boulder = y < c.Floor;
                        if (!a.Has(p) || !b.Has(p) || !boulder && !space.Takes(c, y)) continue;
                        ushort va = a.Voxels[a.Index(p)], vb = b.Voxels[b.Index(p)];
                        if (va == dress && boulder == boulders) own++;
                        if (boulder != boulders || va == dress == (vb == dress) || boulders && va != deep && vb != deep) continue;
                        if (differ++ < 3) where += $"{p} {_ids.Name(va)} and {_ids.Name(vb)}; ";
                    }
                }

                TestContext.WriteLine($"{At(seed, f)}: {own} voxels of dress, {differ} differ {where}");
                dressed[kind] = dressed.GetValueOrDefault(kind) + own;
                if (differ > 0) bad.Add($"{At(seed, f)}: {differ} voxels differ: {where}");
            }

            CollectionAssert.IsEmpty(bad, string.Join("\n", bad));
            foreach (HighlightKind kind in new[]{ HighlightKind.GiantHall, HighlightKind.DripstoneDome, HighlightKind.CaveLake })
                Assert.Greater(dressed.GetValueOrDefault(kind), 20, $"{kind}: something stands in the rooms compared");
        }

        /// <summary>
        ///     Crystal caves: gypsum, crystal and clusters alone stand in the room and round it, the same in chunks moved by half a
        ///     chunk; every beam stands in the rock, and every cluster sits with its back on the lining or a beam.
        /// </summary>
        [Test]
        public unsafe void CrystalCaves_AreLinedAndSeamless(){
            (uint seed, Feature f)[] caves = Built(4).Where(b => b.f.Variant == (byte)HighlightKind.CrystalCave).ToArray();
            Assert.AreEqual(4, caves.Length, "crystal caves");
            int3[] back ={ new(0, 0, -1), new(-1, 0, 0), new(0, 0, 1), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0) };
            List<string> bad = new();
            CrystalDress.Beam* beams = stackalloc CrystalDress.Beam[CrystalDress.BeamsMax];
            foreach ((uint seed, Feature f) in caves){
                WorldGenConfig cfg = _configs[seed];
                ushort lining = cfg.Caves.Decor.CrystalLining, crystal = cfg.Caves.Decor.Crystal;
                Dictionary<ushort, int> forms = Enumerable.Range(0, ClusterForms.Count).ToDictionary(k => cfg.Caves.Clusters[ClusterForms.Gypsum * ClusterForms.Count + k], k => k);
                Assert.AreEqual(ClusterForms.Count, forms.Count, "forms of a cluster");
                Block a = Build(cfg, f), b = Build(cfg, f, N / 2);
                HighlightShapes.Space space = HighlightShapes.Space.Of(f);
                int count = CrystalDress.Beams(space, beams), open = 0, linings = 0, crystals = 0, clusters = 0, differ = 0, foreign = 0, loose = 0, bare = 0;
                string where = "";
                bool Open(int3 p) => space.At(p.x, p.z, out HighlightShapes.Column c) && c.Room && !c.Tube && space.Takes(c, p.y);
                int reach = (int)space.Half + 4;
                for (int x = f.Centre.x - reach; x <= f.Centre.x + reach; x++)
                for (int z = f.Centre.y - reach; z <= f.Centre.y + reach; z++)
                for (int y = (int)space.Foot - 3; y <= (int)space.Highest + 1; y++){
                    int3 p = new(x, y, z);
                    ushort v = a.Voxels[a.Index(p)];
                    bool own = Open(p), beside = !own && Sides.Any(d => Open(p + d)) && !(space.At(x, z, out HighlightShapes.Column c) && c.Tube);
                    if (!own && !beside) continue;
                    if (v != b.Voxels[b.Index(p)] && differ++ < 3) where += $"{p} {_ids.Name(v)} and {_ids.Name(b.Voxels[b.Index(p)])}; ";
                    if (own && v == 0) open++;
                    else if (v == lining) linings++;
                    else if (v == crystal) crystals++;
                    else if (forms.TryGetValue(v, out int form)){
                        clusters++;
                        ushort rock = a.Voxels[a.Index(p + back[form >> 1])];
                        if (rock != lining && rock != crystal && loose++ < 3) where += $"{p} a cluster on {_ids.Name(rock)}; ";
                    }
                    else if (foreign++ < 3) where += $"{p} {_ids.Name(v)}; ";
                }

                for (int k = 0; k < count; k++)
                    if (Open((int3)math.round(beams[k].From))) bare++;
                TestContext.WriteLine($"{At(seed, f)}, half {space.Half}, across {space.Across:0}, high {space.Height}: {count} beams, {open} air, {linings} gypsum, {crystals} crystal, {clusters} clusters; {differ} differ, {foreign} foreign, {loose} loose, {bare} beams off the rock {where}");
                if (differ + foreign + loose + bare > 0) bad.Add($"{At(seed, f)}: {differ} differ, {foreign} foreign, {loose} loose, {bare} beams off the rock: {where}");
                if (count < 4 || linings < 200 || crystals < 150 || clusters < 50) bad.Add($"{At(seed, f)}: too bare");
            }

            CollectionAssert.IsEmpty(bad, string.Join("\n", bad));
        }

        /// <summary>With <see cref="FeatureType.Rarity" /> 0 the chunks of the benchmark's highlights are those of a world without the row.</summary>
        [Test]
        public void RarityZero_IsTheWorldWithoutTheRow(){
            WorldGenSettings shipped = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath));
            WorldGenConfig on = _configs[DensityFixture.Seed], off = Without(on), none = default;
            try{
                Assert.AreEqual(1, shipped.Features.RemoveAll(f => f.Shape == FeatureShape.Highlight));
                none = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
                none.Seed = DensityFixture.Seed;
                DensityFixture.UseShippedSurface(ref none, _graph);
                // The fixture takes the shipped rows again.
                BiomeSet biomes = AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath);
                none.Features.Dispose();
                none.Features = FeatureConfig.Create(shipped.Features, biomes, Allocator.Persistent);
                Assert.IsNull(FeatureList.Bind(none.Features, _graph));
                none.Strata.Dispose();
                none.Strata = StrataConfig.Create(shipped.Strata, biomes, _ids.Id, Allocator.Persistent, shipped.Features);
                Assert.IsNull(Strata.Bind(none.Strata, _graph));
                foreach (int2 chunk in DensityFixture.Highlights){
                    using DensityProbeResult a = DensityProbe.RunFlora(_graph, off, chunk * N), b = DensityProbe.RunFlora(_graph, none, chunk * N), c = DensityProbe.RunFlora(_graph, on, chunk * N);
                    int[] differ = Enumerable.Range(0, a.Voxels.Length).Where(i => a.Voxels[i] != b.Voxels[i]).ToArray();
                    if (differ.Length > 0) Assert.Fail($"chunk {chunk} has {differ.Length} voxels that differ: " + string.Join(", ", differ.Take(6).Select(i => $"y {i % H} {_ids.Name(a.Voxels[i])} and {_ids.Name(b.Voxels[i])}")));
                    Assert.IsFalse(a.Voxels.ToArray().SequenceEqual(c.Voxels.ToArray()), $"chunk {chunk} has no highlight at all");
                }
            }
            finally{
                none.Dispose();
                UnityEngine.Object.DestroyImmediate(shipped);
            }
        }

        /// <summary>
        ///     The flora's carved test for the voxels round a chunk (<see cref="HighlightPass.Queries" />) equals what the chunk that
        ///     owns them carves (<see cref="HighlightPass.Carve" />). Asked in solid rock with the ground so low that the least
        ///     rock over a voxel cuts the rooms, which the shipped world hardly has.
        /// </summary>
        [Test]
        public unsafe void Queries_EqualTheOwnersCarving(){
            FeatureTypeDef* types = stackalloc FeatureTypeDef[1];
            types[0] = default;
            types[0].Shape = (byte)FeatureShape.Highlight;
            const int reach = 16;
            DensityChunkBuffers b = DensityChunkBuffers.Allocate(1, 1, 1, Allocator.Persistent);
            NativeArray<int3> queries = new(16, Allocator.Persistent);
            NativeArray<short> tops = new(16, Allocator.Persistent);
            NativeArray<byte> carved = new(16, Allocator.Persistent);
            try{
                b.FeatureTypes = types;
                b.FeatureCount = b.Highlights = 1;
                int[] cuts = new int[HighlightShapes.Names.Length];
                foreach ((uint seed, Feature found) in Built(2)){
                    Feature f = found;
                    f.Type = 0;
                    b.Features[0] = f;
                    int2 chunk = (int2)math.floor((float2)f.Centre / N) * N;
                    int cut = 0, open = 0;
                    // A ground that slopes, so that a voxel nine under it lies in the room, over it and under it.
                    short Ground(int2 at) => (short)(int)(math.lerp(f.Foot, f.Top, .6f) + 12 + math.floor(.25f * (at.x - f.Centre.x)) + (at.y & 3));
                    HighlightShapes.Space space = HighlightShapes.Space.Of(f);
                    const int depths = 10;
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++){
                        int2 at = chunk + new int2(dx, dz) * N;
                        UnsafeUtility.MemClear(b.Solid, DensityLayout.Columns * H);
                        for (int c = 0; c < DensityLayout.Columns; c++){
                            b.Heightmap[c] = Ground(at + new int2(c / N, c % N));
                            UnsafeUtility.MemSet(b.Solid + c * H, 1, b.Heightmap[c] + 1);
                        }

                        DensityWorkCounters counters = default;
                        HighlightPass.Carve(at, 0, ref b, ref counters);
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            int2 l = new int2(x, z) + at - chunk;
                            if (dx == 0 && dz == 0 || math.any(l < -reach) || math.any(l >= N + reach)) continue;
                            short top = b.Heightmap[x * N + z];
                            for (int k = 0; k < depths; k++){
                                queries[k] = new int3(l.x, top - (int)HighlightShapes.ColumnRoof + 1 - k, l.y);
                                tops[k] = top;
                                carved[k] = 0;
                            }

                            HighlightPass.Queries(chunk, (int3*)queries.GetUnsafePtr(), (short*)tops.GetUnsafePtr(), (byte*)carved.GetUnsafePtr(), depths, ref b);
                            for (int k = 0; k < depths; k++){
                                if (carved[k] != (b.Solid[(x * N + z) * H + queries[k].y] == 1 ? 0 : 1)) Assert.Fail($"{At(seed, f)}: {queries[k]} {top - queries[k].y} under its ground: carved {carved[k]}");
                                if (carved[k] != 0) open++;
                                if (k == 0 && space.At(at.x + x, at.y + z, out HighlightShapes.Column column) && space.Takes(column, queries[k].y)) cut++;
                            }
                        }
                    }

                    TestContext.WriteLine($"{At(seed, f)}: {open} carved, {cut} kept by the rock over them");
                    Assert.Greater(open, 0, $"{At(seed, f)}: nothing carved round the chunk");
                    cuts[f.Variant] += cut;
                }

                // A small room may lie in its own chunk but for its lowest rows.
                for (int k = 0; k < cuts.Length; k++) Assert.Greater(cuts[k], 0, $"{HighlightShapes.Names[k]}: the ground cuts nothing");
            }
            finally{
                b.Dispose();
                queries.Dispose();
                tops.Dispose();
                carved.Dispose();
            }
        }

        /// <summary>
        ///     On the finished voxels of five of each kind: no water or lava stands beside or over air at a highlight, its lake has
        ///     its fluid, no opening leads to the surface, and most lead into the caves.
        /// </summary>
        [TestCase(HighlightKind.GiantHall)]
        [TestCase(HighlightKind.DripstoneDome)]
        [TestCase(HighlightKind.CaveLake)]
        [TestCase(HighlightKind.Ravine)]
        [TestCase(HighlightKind.CrystalCave)]
        public void Highlights_AreSealed_AndJoinTheCaves(HighlightKind kind){
            StringBuilder s = new();
            List<string> bad = new();
            int joined = 0, all = 0;
            int drip = 0;
            foreach ((uint seed, Feature f) in Built(5).Where(b => b.f.Variant == (byte)kind)){
                WorldGenConfig cfg = _configs[seed];
                Block b = Build(cfg, f);
                HighlightShapes.Space space = HighlightShapes.Space.Of(f);
                ushort water = cfg.WaterVoxel, lava = cfg.Caves.LavaVoxel;
                List<int3> shape = Shape(space, b);
                int own = 0, rock = 0, air = 0, wet = 0, hot = 0, pools = 0, leaks = 0, roof = int.MaxValue, holes = Holes(cfg, f, b, shape, out string hole);
                string leak = "";
                bool[] seen = new bool[b.Voxels.Length];
                bool any = false;
                Queue<int> queue = new();
                bool[] mine = new bool[b.Voxels.Length];
                Dictionary<ushort, int> held = new();
                foreach (int3 p in shape){
                    int i = b.Index(p), top = b.Top[(p.x - b.Lo.x) * b.Size + p.z - b.Lo.z];
                    if (p.y > top - HighlightShapes.ColumnRoof || p.y <= CavePass.FloorY) continue;
                    mine[i] = true;
                    own++;
                    roof = math.min(roof, top - p.y);
                    ushort v = b.Voxels[i];
                    if (v != 0 && v != water && v != lava) held[v] = held.GetValueOrDefault(v) + 1;
                    if (b.Solid[i] == 1){
                        rock++;
                        continue;
                    }

                    if (v == water) wet++;
                    else if (v == lava) hot++;
                    else{
                        air++;
                        if (b.Voxels[i - 1] == water && !mine[i - 1]) pools++;
                        if (!any){
                            any = seen[i] = true;
                            queue.Enqueue(i);
                        }
                    }

                    for (int d = 0; d < 6; d++){
                        ushort o = b.Voxels[b.Beside(i, d)];
                        // Fluid beside or over air, seen from either side.
                        bool out1 = (v == water || v == lava) && o == 0 && d != 4, in1 = v == 0 && (o == water || o == lava) && d != 5;
                        if (!out1 && !in1) continue;
                        leaks++;
                        if (leaks <= 4) leak += $" {_ids.Name(v)} at {p} by {_ids.Name(o)} (side {d});";
                    }
                }

                bool through = WayIn(space, b);

                // Everything the highlight opens to.
                int beyond = 0;
                while (queue.Count > 0 && beyond < 4000){
                    int q = queue.Dequeue();
                    if (!mine[q]) beyond++;
                    for (int d = 0; d < Sides.Length; d++){
                        int i = b.Beside(q, d);
                        if (i < 0 || seen[i] || b.Solid[i] == 1 || b.Voxels[i] == water || b.Voxels[i] == lava) continue;
                        seen[i] = true;
                        queue.Enqueue(i);
                    }
                }

                all++;
                if (beyond >= 1000) joined++;
                s.AppendLine($"{At(seed, f)}, y {f.Foot:0}…{f.Top:0}, half {f.ShapeRadius}, tube {f.Flow:0}: {own} voxels, {air} air, {wet} water, {hot} lava, {rock} rock, roof {roof}, {beyond} of the caves, {leaks} leaks{leak}, {(through ? "a" : "no")} way in; " +
                             string.Join(", ", held.OrderByDescending(h => h.Value).Take(8).Select(h => $"{_ids.Name(h.Key)} {h.Value}")));
                if (kind == HighlightKind.DripstoneDome && held.Sum(h => h.Value) > .02f * own) drip++;
                if (kind == HighlightKind.Ravine && pools > 0) bad.Add($"{At(seed, f)}: {pools} columns of water in a ravine that are not its own");
                if (leaks > 0) bad.Add($"{At(seed, f)}: {leaks} leaks:{leak}");
                if (holes > 0) bad.Add($"{At(seed, f)}: {holes} openings to the surface: {hole}");
                if (!through) bad.Add($"{At(seed, f)}: no way of two free blocks from the tube's far end into the room");
                if (f.Level >= 0 && f.Fluid == (byte)LocalFluidKind.Water && wet < (kind == HighlightKind.Ravine ? 10 : 200)) bad.Add($"{At(seed, f)}: {wet} voxels of water");
                if (f.Level >= 0 && f.Fluid == (byte)LocalFluidKind.Lava && hot < 200) bad.Add($"{At(seed, f)}: {hot} voxels of lava");
                if (rock > own / 20) bad.Add($"{At(seed, f)}: {rock} of {own} voxels are rock");
            }

            s.AppendLine($"{joined} of {all} join the caves");
            TestContext.WriteLine(s);
            CollectionAssert.IsEmpty(bad, string.Join("\n", bad));
            if (kind == HighlightKind.DripstoneDome) Assert.AreEqual(all, drip, "domes with dripstone columns");
            Assert.GreaterOrEqual(joined, .8f * all, "highlights that join the caves");
        }
    }
}
