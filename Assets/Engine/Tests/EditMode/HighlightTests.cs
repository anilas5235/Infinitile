using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The cave highlights (§10.19) on the shipped settings and the five report seeds: how often they come, that every chunk lists
    ///     the same ones, and what their finished voxels hold: air, water and lava that touch no other cave, closed under the
    ///     ground and joined to the caves round them.
    /// </summary>
    public class HighlightTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>Half the side of the square searched per seed.</summary>
        private const int Half = 6144;

        private CompiledNoiseGraph _graph;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _highlights = new();
        private FixtureVoxelIds _ids;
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
                row.ShapeRadiusMax = row.RadiusMax = 80;
                row.ListRadiusAdd = 0;
                StringAssert.Contains("RadiusMax must cover the largest room", string.Join("\n", FeatureRules.Errors(shipped.Features)));
                CollectionAssert.IsEmpty(FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves).ToArray());
                shipped.Caves.Enabled = false;
                StringAssert.Contains("rooms are never carved", string.Join("\n", FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves)));
            }
            finally{
                UnityEngine.Object.DestroyImmediate(shipped);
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
                    Assert.AreNotEqual(f.Centre, HighlightShapes.Stand(f).xz * (f.Variant == (byte)HighlightKind.Ravine ? 0 : 1), "no dry ground to arrive on: " + At(seed, f));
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
            foreach ((uint seed, Feature f) in Built(4)){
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

            public bool Has(int3 p){
                return math.all(p >= Lo) && p.x < Lo.x + Size && p.z < Lo.z + Size && p.y < Lo.y + Rows;
            }
        }

        private Block Build(in WorldGenConfig cfg, in Feature f){
            HighlightShapes.Space.Of(f).Bounds(out int2 a, out int2 z1);
            int2 lo = (int2)math.floor((float2)(a - 24) / N) * N, hi = (int2)math.floor((float2)(z1 + 24) / N) * N;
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

        /// <summary>
        ///     On the finished voxels of five of each kind: no water or lava stands beside or over air at a highlight, its lake has
        ///     its fluid, no opening leads to the surface, and most lead into the caves.
        /// </summary>
        [TestCase(HighlightKind.GiantHall)]
        [TestCase(HighlightKind.DripstoneDome)]
        [TestCase(HighlightKind.CaveLake)]
        [TestCase(HighlightKind.Ravine)]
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
                int own = 0, rock = 0, air = 0, wet = 0, hot = 0, pools = 0, leaks = 0, roof = int.MaxValue;
                string leak = "";
                HashSet<int3> seen = new();
                Queue<int3> queue = new();
                bool[] mine = new bool[b.Voxels.Length];
                Dictionary<ushort, int> held = new();
                for (int x = b.Lo.x + 1; x < b.Lo.x + b.Size - 1; x++)
                for (int z = b.Lo.z + 1; z < b.Lo.z + b.Size - 1; z++){
                    if (!space.At(x, z, out HighlightShapes.Column c)) continue;
                    int top = b.Top[(x - b.Lo.x) * b.Size + z - b.Lo.z];
                    for (int y = math.max(b.Lo.y + 1, c.Low); y <= math.min(b.Lo.y + b.Rows - 2, c.High); y++){
                        if (!space.Takes(c, y) || y > top - HighlightShapes.ColumnRoof || y <= CavePass.FloorY) continue;
                        int3 p = new(x, y, z);
                        int i = b.Index(p);
                        mine[i] = true;
                        own++;
                        roof = math.min(roof, top - y);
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
                            if (b.Voxels[b.Index(p - new int3(0, 1, 0))] == water && !mine[b.Index(p - new int3(0, 1, 0))]) pools++;
                            if (seen.Count == 0 && seen.Add(p)) queue.Enqueue(p);
                        }

                        for (int d = 0; d < 6; d++){
                            ushort o = b.Voxels[b.Index(p + Sides[d])];
                            // Fluid beside or over air, seen from either side.
                            bool out1 = (v == water || v == lava) && o == 0 && d != 4, in1 = v == 0 && (o == water || o == lava) && d != 5;
                            if (!out1 && !in1) continue;
                            leaks++;
                            if (leaks <= 4) leak += $" {_ids.Name(v)} at {p} by {_ids.Name(o)} (side {d});";
                        }
                    }
                }

                // The way in: the tube's middle, a block apart.
                string way = "";
                for (float at = 0f; at <= space.TubeLength; at++){
                    int3 found = default;
                    float least = float.MaxValue;
                    for (int side = -4; side <= 4; side++){
                        int2 p = (int2)math.round(space.Middle + (space.TubeFrom + at) * space.Dir + side * new float2(-space.Dir.y, space.Dir.x));
                        if (!space.At(p.x, p.y, out HighlightShapes.Column c) || !c.Tube || c.TubeSide2 >= least) continue;
                        least = c.TubeSide2;
                        found = new int3(p.x, (int)math.round(c.TubeHeight), p.y);
                    }

                    if (least == float.MaxValue || !b.Has(found)) continue;
                    ushort v = b.Voxels[b.Index(found)], under = b.Voxels[b.Index(found - new int3(0, 1, 0))];
                    way += v == lava || under == lava ? "L" : v == water || under == water ? "w" : v == 0 ? "." : "#";
                }

                // Everything the highlight opens to.
                int beyond = 0;
                while (queue.Count > 0 && beyond < 4000){
                    int3 q = queue.Dequeue();
                    if (!mine[b.Index(q)]) beyond++;
                    foreach (int3 d in Sides){
                        int3 n = q + d;
                        if (!b.Has(n)) continue;
                        int i = b.Index(n);
                        if (b.Solid[i] != 1 && b.Voxels[i] != water && b.Voxels[i] != lava && seen.Add(n)) queue.Enqueue(n);
                    }
                }

                all++;
                if (beyond >= 1000) joined++;
                s.AppendLine($"{At(seed, f)}, y {f.Foot:0}…{f.Top:0}, half {f.ShapeRadius}, tube {f.Flow:0}: {own} voxels, {air} air, {wet} water, {hot} lava, {rock} rock, roof {roof}, {beyond} of the caves, {leaks} leaks{leak}, way in {way}; " +
                             string.Join(", ", held.OrderByDescending(h => h.Value).Take(8).Select(h => $"{_ids.Name(h.Key)} {h.Value}")));
                if (kind == HighlightKind.DripstoneDome && held.Sum(h => h.Value) > .02f * own) drip++;
                if (kind == HighlightKind.Ravine && pools > 0) bad.Add($"{At(seed, f)}: {pools} columns of water in a ravine that are not its own");
                if (leaks > 0) bad.Add($"{At(seed, f)}: {leaks} leaks:{leak}");
                if (roof < HighlightShapes.ColumnRoof) bad.Add($"{At(seed, f)}: roof {roof}");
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
