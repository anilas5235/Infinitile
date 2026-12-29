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
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>The river stretches of the karst galleries (§10.19): seldom, closed on every side also across the chunks, with dry banks.</summary>
    [Category(TestAreas.Caves)]
    public sealed class RiverStretchTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height, Half = 4096;

        private CompiledNoiseGraph _graph;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            foreach (uint seed in BiomeWorldReport.Seeds){
                FixtureVoxelIds ids = new();
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, ids.Id, Allocator.Persistent, ids.VariantOf, ids.InLiquidOf, ids.LayersOf);
                cfg.Seed = seed;
                DensityFixture.UseShippedSurface(ref cfg, _graph);
                _configs[seed] = cfg;
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        private static IEnumerable<(float2 centre, float radius)> Circles(in WorldGenConfig cfg){
            List<(float2, float)> all = new();
            int k = Half / RiverStretchPass.Region;
            for (int x = -k; x < k; x++)
            for (int z = -k; z < k; z++)
                if (RiverStretchPass.Circle(new int2(x, z), cfg.Seed, cfg.Caves.RiverChance, out float2 centre, out float radius))
                    all.Add((centre, radius));
            return all;
        }

        /// <summary>The first <paramref name="each" /> circles of every seed that hold a river.</summary>
        private IEnumerable<(uint seed, float2 centre, float radius, LocatedColumn place, int columns)> Rivers(int each){
            foreach (uint seed in BiomeWorldReport.Seeds){
                int found = 0;
                foreach ((float2 centre, float radius) in Circles(_configs[seed]).OrderBy(c => math.lengthsq(c.centre))){
                    if (found == each) break;
                    if (!RiverStretchLocator.InCircle(_graph, _configs[seed], centre, radius, out LocatedColumn place, out int columns)) continue;
                    found++;
                    yield return (seed, centre, radius, place, columns);
                }
            }
        }

        [Test]
        [SlowTest]
        public void Rivers_AreSeldom(){
            StringBuilder s = new();
            int rivers = 0;
            double km2 = 0;
            foreach (uint seed in BiomeWorldReport.Seeds.Take(2)){
                int own = 0;
                foreach ((float2 centre, float radius) in Circles(_configs[seed])){
                    if (!RiverStretchLocator.InCircle(_graph, _configs[seed], centre, radius, out LocatedColumn place, out int columns)) continue;
                    own++;
                    if (own <= 12) s.AppendLine($"  seed {seed}: circle {(int2)centre} radius {radius:0}: {columns} columns, best at ({place.At.x}, {place.Top}, {place.At.y})");
                }

                int side = 2 * (Half / RiverStretchPass.Region) * RiverStretchPass.Region;
                s.AppendLine($"seed {seed}: {own} rivers");
                rivers += own;
                km2 += side * (double)side / 1e6;
            }

            TestContext.WriteLine($"{rivers} rivers on {km2:0} km²: {rivers / km2:0.00} per km²\n{s}");
            Assert.That(rivers / km2, Is.InRange(.05, 1.0));
        }

        /// <summary>What <see cref="Compare" /> found of the rivers in a block of chunks.</summary>
        private struct Tally{
            /// <summary>The lowest voxel with water of a river.</summary>
            public int Lowest;

            public int Water, Leaks, Seams, Under, Lava, Capped, Opened, Filled, Banks;

            /// <summary>Columns with new rock over four open blocks or more, at a chunk's edge and inside; the place with the most of them round it.</summary>
            public int EdgeBars, InnerBars;

            public List<int3> Bars;
            public long Dams, KeptOff;
            public HashSet<int> Levels;
            public string Where;

            public int Faults => Leaks + Under + Lava + Capped;

            public override string ToString(){
                return $"{Water} water, {Opened} opened, {Filled} filled, {Banks} with a dry bank beside, levels {Levels.DefaultIfEmpty().Min()}…{Levels.DefaultIfEmpty().Max()}, {Dams} of dams, " +
                       $"{KeptOff} columns kept off highlights, new rock over a cave in {EdgeBars} columns at chunk edges and {InnerBars} inside; " +
                       $"{Leaks} leaks ({Seams} at seams), {Under} over a hole, {Lava} beside lava, {Capped} under rock {Where}";
            }
        }

        /// <summary>
        ///     The chunks <paramref name="lo" />…<paramref name="hi" /> against the same without rivers. <paramref name="changed" /> sees every
        ///     voxel a river changed; <paramref name="ring" />: the outermost chunks must hold no river.
        /// </summary>
        private Tally Compare(uint seed, WorldGenConfig cfg, int2 lo, int2 hi, bool ring, System.Action<int3, byte, byte> changed = null){
            WorldGenConfig bare = cfg;
            bare.Caves.RiverChance = 0f;
            Dictionary<int2, (byte[] with, byte[] without)> chunks = new();
            Tally t = new(){ Lowest = H, Levels = new HashSet<int>(), Bars = new List<int3>(), Where = "" };
            List<int2> origins = new();
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++)
                origins.Add(new int2(x, z) * N);
            foreach ((DensityProbeResult a, DensityProbeResult b) in Probes.Pairs(_graph, cfg, bare, origins, DensityChunk.PassTerrain)){
                int2 at = a.Origin / N;
                CaveWorkCounters counters = a.Counters.Caves;
                if (ring && math.any(at == lo | at == hi)) Assert.AreEqual(0, counters.RiverColumns, $"chunk {at} lies outside the circle");
                t.Dams += counters.RiverDamVoxels;
                t.KeptOff += counters.RiverHighlightColumns;
                chunks[at] = (a.Solid.ToArray(), b.Solid.ToArray());
            }

            byte At(int3 p, bool river){
                int2 c = (int2)math.floor((float2)p.xz / N);
                if (!chunks.TryGetValue(c, out (byte[] with, byte[] without) chunk)) return 1;
                int2 l = p.xz - c * N;
                return (river ? chunk.with : chunk.without)[(l.x * N + l.y) * H + p.y];
            }

            int3[] sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1) };
            int sea = cfg.WaterLevel;
            foreach ((int2 c, (byte[] with, byte[] without)) in chunks)
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = 60; y < 140; y++){
                    int i = (x * N + z) * H + y;
                    byte now = with[i], old = without[i];
                    if (now == old) continue;
                    int3 p = new(c.x * N + x, y, c.y * N + z);
                    changed?.Invoke(p, old, now);
                    if (now == 1){
                        t.Filled++;
                        if (Enumerable.Range(1, 4).All(k => At(p - new int3(0, k, 0), true) == 2)){
                            if (x == 0 || x == N - 1 || z == 0 || z == N - 1) t.EdgeBars++;
                            else t.InnerBars++;
                            t.Bars.Add(p);
                        }
                    }

                    if (now == 2){
                        t.Opened++;
                        if (sides.Any(d => At(p + d, true) is 3 or 4) || At(p + new int3(0, 1, 0), true) is 3 or 4){
                            t.Leaks++;
                            if (t.Leaks < 4) t.Where += $"{p} opened beside a fluid; ";
                        }
                    }

                    if (now != CavePass.Flooded) continue;
                    t.Water++;
                    t.Lowest = math.min(t.Lowest, y);
                    // Open: a cave's air, or the sky over the sea.
                    bool Open(int3 q) => At(q, true) == 2 || At(q, true) == 0 && q.y >= sea;
                    if (Open(p - new int3(0, 1, 0)) || At(p - new int3(0, 1, 0), true) == 3) t.Under++;
                    foreach (int3 d in sides){
                        if (Open(p + d)){
                            t.Leaks++;
                            bool seam = math.any((int2)math.floor((float2)(p + d).xz / N) != c);
                            if (seam) t.Seams++;
                            if (t.Leaks < 4) t.Where += $"{p} open toward {d}{(seam ? " in the next chunk" : "")}; ";
                        }

                        if (At(p + d, true) == 3) t.Lava++;
                    }

                    byte over = At(p + new int3(0, 1, 0), true);
                    if (over == CavePass.Flooded) continue;
                    if (over != 2) t.Capped++;
                    t.Levels.Add(y);
                    if (sides.Any(d => At(p + d, true) == 1 && At(p + d + new int3(0, 1, 0), true) == 2 && At(p + d + new int3(0, 2, 0), true) == 2)) t.Banks++;
                }

            return t;
        }

        /// <summary>
        ///     Against the same chunks without rivers: the river's water has rock or water under it and on its four sides, in every
        ///     chunk and across their edges, open air over it, and never lava beside it; what was opened over it touches no older fluid.
        /// </summary>
        [Test]
        [SlowTest]
        public void Rivers_AreClosed_AcrossTheChunks(){
            AssertClosed(Rivers(1));
        }

        /// <summary>The same for one river, quick enough for every pull request.</summary>
        [Test]
        public void ARiver_IsClosed_AcrossTheChunks(){
            AssertClosed(Rivers(1).Take(1));
        }

        private void AssertClosed(IEnumerable<(uint seed, float2 centre, float radius, LocatedColumn place, int columns)> rivers){
            List<string> bad = new();
            int seen = 0;
            foreach ((uint seed, float2 centre, float radius, LocatedColumn place, int columns) in rivers){
                seen++;
                Tally t = Compare(seed, _configs[seed], (int2)math.floor((centre - radius) / N) - 1, (int2)math.floor((centre + radius) / N) + 1, true);
                string text = $"seed {seed}, circle {(int2)centre} radius {radius:0}, best at ({place.At.x}, {place.Top}, {place.At.y}): {columns} columns, {t}";
                TestContext.WriteLine(text);
                Assert.Greater(t.Water, 0, text);
                Assert.Greater(t.Lowest, _configs[seed].Caves.GeodeMaxY + ChunkPasses.GeodeReach, "SeamProbe knows no river, so none may run beside a geode: " + text);
                // Where the level steps, a dam does.
                if (t.Levels.Count > 1) Assert.Greater(t.Dams, 0, text);
                if (t.Faults > 0) bad.Add(text);
            }

            Assert.Greater(seen, 0, "rivers");
            CollectionAssert.IsEmpty(bad, string.Join("\n", bad));
        }

        /// <summary>
        ///     With a river in every region, so that some meet a cave highlight: they stop before it. No voxel of its room, its tube,
        ///     the rock round a crystal cave or the water of a lake is another one with the rivers, and the rivers' ends are closed.
        /// </summary>
        [Test]
        [SlowTest]
        public void Rivers_KeepOffTheHighlights(){
            List<string> bad = new();
            int met = 0;
            HashSet<int> kinds = new();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = _configs[seed];
                cfg.Caves.RiverChance = 1f;
                int type = cfg.Features.TypeIndex("highlight");
                Feature[] all = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1)).Where(f => f.Type == type && f.ShapeRadius > 0).ToArray();
                foreach (Feature f in all){
                    HighlightShapes.Space s = HighlightShapes.Space.Of(f);
                    // The rivers' levels.
                    if (s.Lowest > 125f || s.Highest < 75f || !NearGallery(cfg, f)) continue;
                    int inside = 0;
                    string where = "";
                    s.Bounds(out int2 lo, out int2 hi);
                    Tally t = Compare(seed, cfg, (int2)math.floor((float2)(lo - 10) / N), (int2)math.floor((float2)(hi + 10) / N), false, (p, _, _) => {
                        bool own = s.At(p.x, p.z, out HighlightShapes.Column c) && s.Takes(c, p.y) || s.InSkin(p.x, p.y, p.z) || s.NearLake(p.x, p.y, p.z, 1f);
                        if (!own) return;
                        if (inside++ == 0) where = $" first at {p}";
                    });
                    if (t.KeptOff == 0 && inside == 0) continue;
                    met++;
                    kinds.Add(f.Variant);
                    string text = $"seed {seed}, {HighlightShapes.Names[f.Variant]} at {f.Centre}: {inside} of its voxels changed{where}; {t}";
                    TestContext.WriteLine(text);
                    if (inside > 0 || t.Faults > 0) bad.Add(text);
                }
            }

            TestContext.WriteLine($"{met} highlights with a river near them, of {kinds.Count} kinds");
            CollectionAssert.IsEmpty(bad, string.Join("\n", bad));
            Assert.GreaterOrEqual(met, 5);
        }

        /// <summary>Whether a karst gallery runs within the box of the highlight.</summary>
        private bool NearGallery(in WorldGenConfig cfg, in Feature f){
            HighlightShapes.Space.Of(f).Bounds(out int2 lo, out int2 hi);
            const int step = 4;
            lo = GraphPoints.Snap(lo);
            int2 size = (hi - lo) / step + 1;
            int2[] points = new int2[size.x * size.y];
            for (int i = 0; i < points.Length; i++) points[i] = lo + new int2(i / size.y, i % size.y) * step;
            return GraphEvaluator.SamplePoints(_graph, cfg.Seed, points, new[]{ GraphOutputs.KarstGallery }, out _).Any(v => v < -.03f);
        }

        /// <summary>A changed graph can put a gallery anywhere, or give no number: then no river, instead of a read outside the chunk.</summary>
        [TestCase(102f, true)]
        [TestCase(11f, true)]
        [TestCase(10f, false)]
        [TestCase(0f, false)]
        [TestCase(-1e9f, false)]
        [TestCase(H - 9f, true)]
        [TestCase(H - 8f, false)]
        [TestCase(1e9f, false)]
        [TestCase(float.NaN, false)]
        public void Level_StaysInsideTheWorld(float height, bool runs){
            foreach (float noise in new[]{ 0f, .5f, 1f }){
                Assert.AreEqual(runs, RiverStretchPass.Level(height, noise, out short level));
                // The pass reads from four under the level to five over it.
                if (runs) Assert.That((int)level, Is.InRange(CavePass.FloorY + 4, H - 6));
                else Assert.AreEqual(0, level);
            }
        }
    }
}
