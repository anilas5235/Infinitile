using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Render;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The vent fields of the deep sea (§10.18) on the shipped settings and the five report seeds: where they lie, that
    ///     every chunk lists the same ones, and what their swell, crack, magma and chimneys look like in voxels.
    /// </summary>
    [Category(TestAreas.Geology)]
    public class VentTests{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Sea = (int)IslandShapes.Sea;

        /// <summary>Half the side of the square searched per seed.</summary>
        private const int Half = 16384;

        private CompiledNoiseGraph _graph;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _lists = new();
        private FixtureVoxelIds _ids;
        private int _vent, _hotspot;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = Shipped();
            _ids = new FixtureVoxelIds();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, _ids.Id, Allocator.Persistent);
                cfg.Seed = seed;
                DensityFixture.UseShippedSurface(ref cfg, _graph);
                _configs[seed] = cfg;
                _vent = cfg.Features.TypeIndex("vent");
                _hotspot = cfg.Features.TypeIndex("hotspot");
                Assert.GreaterOrEqual(_vent, 0, "the shipped settings have a vent row");
                _lists[seed] = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1));
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        private static WorldGenSettings Shipped(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsNotNull(shipped);
            return shipped;
        }

        private static bool Inside(int2 c){
            return math.all(c >= -Half) && math.all(c < Half);
        }

        /// <summary>The vent fields of <paramref name="seed" /> in its square, nearest to the origin first.</summary>
        private Feature[] Vents(uint seed){
            return _lists[seed].Where(f => f.Type == _vent && Inside(f.Centre)).OrderBy(f => math.lengthsq((float2)f.Centre)).ToArray();
        }

        /// <summary>The fields the voxel tests build: the nearest two of three seeds.</summary>
        private IEnumerable<(uint seed, Feature f)> Built(){
            return BiomeWorldReport.Seeds.Take(3).SelectMany(s => Vents(s).Take(2).Select(f => (s, f)));
        }

        private float[] Read(uint seed, IEnumerable<int2> points, string output){
            return GraphEvaluator.SamplePoints(_graph, seed, points.ToArray(), new[]{ output }, out _);
        }

        private static IEnumerable<int2> Chunks(int2 centre, int reach){
            int2 lo = (int2)math.floor((float2)(centre - reach) / N), hi = (int2)math.floor((float2)(centre + reach) / N);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++)
                yield return new int2(x, z) * N;
        }

        private static string At(uint seed, in Feature f){
            return $"seed {seed}, vent field at {f.Centre}";
        }

        // ---- The rows and the list ---------------------------------------------------------------------------------------

        /// <summary>
        ///     The shipped rows pass the validator, and it refuses a hot-spot row too short to list every chain that drops a
        ///     vent field, a vent row past its own clearance ring, and the island distance on another shape.
        /// </summary>
        [Test]
        public void Rows_AreValid_AndTheReachIsChecked(){
            WorldGenSettings shipped = UnityEngine.Object.Instantiate(Shipped());
            try{
                CollectionAssert.IsEmpty(FeatureRules.Errors(shipped.Features).ToArray());
                FeatureType vent = shipped.Features.Single(f => f.Shape == FeatureShape.Vent), chain = shipped.Features.Single(f => f.Shape == FeatureShape.Hotspot);
                Assert.IsTrue(vent.ConditionsFirst);
                Assert.Greater(vent.AvoidIslands, 0);
                Assert.GreaterOrEqual(chain.RadiusMax, FeatureRules.AvoidIslandsReach(vent));
                // Bare ground past the swell's foot stays inside the list radius.
                Assert.GreaterOrEqual(vent.ListRadiusAdd, VentShapes.BareMargin);
                CollectionAssert.IsEmpty(FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves).ToArray());
                shipped.Volcano.Rock = null;
                StringAssert.Contains("needs Volcano.Rock", string.Join("\n", FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves)));
                // What moves a field takes part in the manifest.
                string json = shipped.ToCanonicalJson();
                vent.AvoidIslands += 100;
                Assert.AreNotEqual(json, shipped.ToCanonicalJson());
                vent.AvoidIslands -= 100;
                Assert.AreEqual(json, shipped.ToCanonicalJson());

                int radius = chain.RadiusMax;
                chain.RadiusMax = FeatureRules.AvoidIslandsReach(vent) - 1;
                StringAssert.Contains("a chunk could miss the chain", string.Join("\n", FeatureRules.Errors(shipped.Features)));
                chain.RadiusMax = radius;
                chain.AvoidIslands = 100;
                StringAssert.Contains("AvoidIslands needs the Vent shape", string.Join("\n", FeatureRules.Errors(shipped.Features)));
                chain.AvoidIslands = 0;
                vent.ShapeRadiusMax = VentShapes.ClearRadius + 1;
                StringAssert.Contains("clearance ring", string.Join("\n", FeatureRules.Errors(shipped.Features)));
            }
            finally{
                UnityEngine.Object.DestroyImmediate(shipped);
            }
        }

        /// <summary>
        ///     Every vent field lies in the deep, ice-free sea with its whole ring, clear of every chain island and of the next
        ///     field; on the five seeds about one per 50…110 km². Prints the rate and the nearest per seed.
        /// </summary>
        [Test]
        public void Fields_LieInTheOpenDeepSea_ClearOfTheIslands(){
            double area = 4.0 * Half * Half / 1e6;
            int all = 0;
            foreach (uint seed in BiomeWorldReport.Seeds){
                Feature[] vents = Vents(seed), islands = _lists[seed].Where(f => f.Type == _hotspot).ToArray();
                all += vents.Length;
                Assert.IsNotEmpty(vents, $"seed {seed} has no vent field");
                float[] c = Read(seed, vents.SelectMany(f => Enumerable.Range(0, 9).Select(k => k == 8 ? f.Centre : VentShapes.ClearPoint(f.Centre, k))), GraphOutputs.ContinentalnessUnlifted);
                float[] t = Read(seed, vents.SelectMany(f => Enumerable.Range(0, 9).Select(k => k == 8 ? f.Centre : VentShapes.ClearPoint(f.Centre, k))), GraphOutputs.Temperature);
                int beside = 0;
                for (int i = 0; i < vents.Length; i++){
                    Feature f = vents[i];
                    for (int k = 0; k < 9; k++){
                        Assert.Less(c[9 * i + k], VentShapes.ClearOcean, At(seed, f));
                        Assert.GreaterOrEqual(t[9 * i + k], VentShapes.ClearTemperature, At(seed, f));
                    }

                    float island = islands.Length == 0 ? float.MaxValue : islands.Min(o => math.distance(o.Centre, f.Centre));
                    Assert.GreaterOrEqual(island, 400f, $"{At(seed, f)}: an island too near");
                    if (island < 1200f) beside++;
                    for (int j = 0; j < i; j++) Assert.GreaterOrEqual(math.distance((float2)vents[j].Centre, f.Centre), 1500f, At(seed, f));
                    Assert.That(f.Top, Is.InRange(Sea - VentShapes.DepthMax - .01f, Sea - 10f), At(seed, f));
                }

                TestContext.WriteLine($"seed {seed}: {vents.Length} vent fields, {100 * vents.Length / area:0.00} per 100 km², the nearest at {vents[0].Centre} " +
                                      $"({math.length((float2)vents[0].Centre):0} blocks), {beside} within 1200 of an island");
            }

            double rate = 100 * all / (area * BiomeWorldReport.Seeds.Length);
            TestContext.WriteLine($"{rate:0.00} per 100 km², one per {100 / rate:0} km²");
            Assert.That(rate, Is.InRange(.9, 2.0));
        }

        /// <summary>
        ///     The chains drop the same fields in every chunk. Fields within the shipped distance are too rare to test the drop,
        ///     so both rows take a longer one: with it off some fields come back, each near an island, and no chunk round such a
        ///     field lists it. The fields nearest to a chain are listed by the chunks at every end of them.
        /// </summary>
        [Test]
        public void Fields_AreTheSameInEveryChunk(){
            int dropped = 0;
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = _configs[seed], free = cfg;
                using NativeArray<FeatureTypeDef> farTypes = new(cfg.Features.Types, Allocator.TempJob), freeTypes = new(cfg.Features.Types, Allocator.TempJob);
                NativeArray<FeatureTypeDef> a = farTypes, b = freeTypes;
                FeatureTypeDef row = a[_vent], chain = a[_hotspot];
                int margin = row.RadiusMax;
                chain.RadiusMax += Far - row.AvoidIslands;
                a[_hotspot] = b[_hotspot] = chain;
                row.AvoidIslands = Far;
                a[_vent] = row;
                row.AvoidIslands = 0;
                b[_vent] = row;
                cfg.Features.Types = a;
                free.Features.Types = b;
                Feature[] with = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1)), islands = with.Where(f => f.Type == _hotspot).ToArray();
                HashSet<int2> kept = new(with.Where(f => f.Type == _vent).Select(f => f.Centre));
                Feature[] gone = FeatureList.Find(_graph, free, new int2(-Half), new int2(Half - 1)).Where(f => f.Type == _vent && Inside(f.Centre) && !kept.Contains(f.Centre)).ToArray();
                dropped += gone.Length;
                foreach (Feature f in gone){
                    Assert.Less(islands.Min(o => math.distance((float2)o.Centre, f.Centre)), Far, $"{At(seed, f)} was dropped without an island near it");
                    foreach (int2 origin in Ends(f, margin)) Assert.IsFalse(Listed(cfg, origin, f), $"{At(seed, f)}: the chunk at {origin} lists it, others drop it for an island");
                }

                foreach (Feature f in with.Where(f => f.Type == _vent && Inside(f.Centre)).OrderBy(f => islands.Length == 0 ? 0f : islands.Min(o => math.distance((float2)o.Centre, f.Centre))).Take(2))
                foreach (int2 origin in Ends(f, f.Radius))
                    Assert.IsTrue(Listed(cfg, origin, f), $"{At(seed, f)}: the chunk at {origin} misses it");
            }

            TestContext.WriteLine($"{dropped} fields dropped for an island");
            Assert.Greater(dropped, 0, "some chain drops a field, so the drop is exercised");
        }

        /// <summary>The island distance of <see cref="Fields_AreTheSameInEveryChunk" />.</summary>
        private const int Far = 2500;

        /// <summary>The chunks at the four ends and the four corners of the square of half side <paramref name="reach" /> round the centre of <paramref name="f" />.</summary>
        private static IEnumerable<int2> Ends(Feature f, int reach){
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                if (x != 0 || z != 0)
                    yield return (int2)math.floor((float2)(f.Centre + new int2(x, z) * reach) / N) * N;
        }

        private bool Listed(in WorldGenConfig cfg, int2 origin, Feature f){
            using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
            for (int i = 0; i < p.FeatureCount; i++)
                if (p.Features[i].Type == _vent && p.Features[i].Centre.Equals(f.Centre)){
                    Assert.AreEqual(f, p.Features[i], $"{At(cfg.Seed, f)}: the chunk at {origin} has another record");
                    return true;
                }

            return false;
        }

        // ---- The voxels --------------------------------------------------------------------------------------------------

        /// <summary>
        ///     The rise and its crack: the back lies some 25…30 under the sea in the median, well over the floor round it, and
        ///     the crack's middle lies clearly under its edges; nothing stands nearer to the surface than the chimneys may, no
        ///     opening and no air lies in the floor or the water, and the ground is basalt.
        /// </summary>
        [Test]
        [Timeout(600000)]
        public void Swell_RisesFromTheFloor_WithACrackAlongIt(){
            int fields = 0;
            foreach ((uint seed, Feature f) in Built()){
                WorldGenConfig cfg = _configs[seed];
                List<int> back = new(), floor = new(), bed = new(), edge = new();
                int basalt = 0, open = 0, columns = 0;
                foreach (int2 origin in Chunks(f.Centre, f.Radius)){
                    using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin);
                    for (int c = 0; c < N * N; c++){
                        float2 d = origin + new int2(c / N, c % N) - f.Centre;
                        float r = math.length(d);
                        int top = p.Heightmap[c];
                        for (int y = math.max(1, top + 1); y < Sea; y++)
                            if (p.Voxels[c * H + y] == 0)
                                Assert.Fail($"{At(seed, f)}: air in the water at {d}, y {y}");
                        if (r > f.Radius) continue;
                        float at = VentShapes.Locate(f, d.x, d.y, out float along, out float off), half = VentShapes.CrackHalf(f, along);
                        if (at > 1.05f && r < f.ShapeRadius) floor.Add(top);
                        if (at > .7f) continue;
                        columns++;
                        if (top > Sea - 1 - VentShapes.ChimneyClear) Assert.Fail($"{At(seed, f)}: the ground at {d} stands too high");
                        if (p.Solid[c * H + top] != 1) open++;
                        ushort v = p.Voxels[c * H + top];
                        if (v == cfg.VentDress.Rock || v == cfg.VentDress.Magma || v == cfg.VentDress.Glow || v == cfg.VentDress.Chimney) basalt++;
                        if (math.abs(along) < .45f * f.ShapeRadius){
                            if (math.abs(off) < .4f * half) bed.Add(top);
                            else if (math.abs(off) > half + 2f && math.abs(off) < half + 9f) edge.Add(top);
                        }

                        if (at < .45f && math.abs(off) > half + 2f) back.Add(top);
                    }
                }

                TestContext.WriteLine($"{At(seed, f)}: back {Sea - Median(back)} deep ({Sea - back.Max()}…{Sea - back.Min()}), floor {Sea - Median(floor)}, crack's edges " +
                                      $"{Sea - Median(edge)}, its bed {Sea - Median(bed)}; {basalt} of {columns} columns vent rock, {open} open");
                Assert.That(Sea - Median(back), Is.InRange(20, 38), $"{At(seed, f)}: the back's depth");
                Assert.GreaterOrEqual(Median(back) - Median(floor), 5, $"{At(seed, f)}: it rises over the floor");
                Assert.GreaterOrEqual(Median(edge) - Median(bed), 4, $"{At(seed, f)}: the crack");
                Assert.AreEqual(0, open, $"{At(seed, f)}: a cave opens in the rise");
                Assert.Greater(basalt, .97f * columns, $"{At(seed, f)}: the ground is vent rock");
                fields++;
            }

            Assert.GreaterOrEqual(fields, 4);
        }

        private static int Median(List<int> values){
            Assert.IsNotEmpty(values);
            values.Sort();
            return values[values.Count / 2];
        }

        /// <summary>
        ///     The chimneys: five to nine per field, each whole inside one chunk with a summit of its own, standing on the ground
        ///     in one piece, the main one the tallest at ten blocks or more where the sea leaves room, no top nearer to the
        ///     surface than allowed; magma lies only on the crack's floor and at the feet, and every field has some. Tube worms
        ///     stand in tufts one block high in the water at the feet, some under a leaning spire, never on magma or glowing crust.
        /// </summary>
        [Test]
        [Timeout(600000)]
        public void Chimneys_StandWholeInOneChunk_AndMagmaLiesOnlyInTheCrackAndAtTheirFeet(){
            foreach ((uint seed, Feature f) in Built()){
                WorldGenConfig cfg = _configs[seed];
                VentShapes.Chimney[] chimneys = VentShapes.Chimneys(f);
                int count = chimneys.Length, magma = 0, glow = 0, worms = 0;
                Assert.That(count, Is.InRange(VentShapes.ChimneysMin, VentShapes.ChimneysMax));
                Dictionary<int3, int> spires = new();
                Dictionary<int2, int> ground = new();
                List<int3> smoke = new();
                foreach (int2 origin in Chunks(f.Centre, f.Radius)){
                    using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin);
                    smoke.AddRange(ChimneySmokeTests.Tips(p.Voxels, cfg.VentDress.Chimney, cfg.WaterVoxel).Select(t => t.Top + new int3(origin.x, 0, origin.y)));
                    for (int c = 0; c < N * N; c++){
                        int2 w = origin + new int2(c / N, c % N);
                        int top = p.Heightmap[c];
                        ground[w] = top;
                        for (int y = top + 1; y < Sea; y++){
                            if (p.Voxels[c * H + y] == cfg.VentDress.Worms){
                                worms++;
                                Assert.AreEqual(top + 1, y, $"{At(seed, f)}: worms off the ground at {w}");
                                ushort over = p.Voxels[c * H + y + 1];
                                Assert.IsTrue(over == cfg.WaterVoxel || over == cfg.VentDress.Chimney, $"{At(seed, f)}: neither water nor a leaning chimney over the worms at {w}");
                                ushort under = p.Voxels[c * H + top];
                                Assert.IsTrue(under != cfg.VentDress.Magma && under != cfg.VentDress.Glow, $"{At(seed, f)}: worms on the heat at {w}");
                                Assert.IsTrue(chimneys.Any(m => math.distance(m.At, w) <= m.Foot + VentDress.WormFrom + VentDress.WormReach), $"{At(seed, f)}: worms off the chimneys at {w}");
                            }

                            if (p.Voxels[c * H + y] != cfg.VentDress.Chimney) continue;
                            Assert.Less(y, Sea - VentShapes.ChimneyClear, $"{At(seed, f)}: a chimney too near to the surface");
                            Assert.IsTrue(math.all(new int2(c / N, c % N) > 0) && math.all(new int2(c / N, c % N) < N - 1), $"{At(seed, f)}: a chimney at a chunk's edge at {w}");
                            spires[new int3(w.x, y, w.y)] = top;
                        }

                        ushort v = p.Voxels[c * H + top];
                        if (v == cfg.VentDress.Glow) glow++;
                        if (v != cfg.VentDress.Magma) continue;
                        magma++;
                        float2 d = w - f.Centre;
                        VentShapes.Locate(f, d.x, d.y, out float along, out float off);
                        Assert.IsTrue(math.abs(off) < VentShapes.CrackHalf(f, along) || chimneys.Any(m => math.distance(m.At, w) < m.Foot + 4.5f), $"{At(seed, f)}: magma off the crack at {w}");
                    }
                }

                // The summits: joined spire voxels of one layer with no spire over any of them. Each chimney has its own, the
                // nearest one left, and its height is that summit's over its foot.
                List<(int3 at, List<int3> all)> summits = new();
                HashSet<int3> seen = new();
                foreach (int3 s in spires.Keys){
                    if (!seen.Add(s)) continue;
                    List<int3> flat = new(){ s };
                    for (int k = 0; k < flat.Count; k++)
                        foreach (int3 side in new[]{ new int3(1, 0, 0), new int3(-1, 0, 0), new int3(0, 0, 1), new int3(0, 0, -1) })
                            if (spires.ContainsKey(flat[k] + side) && seen.Add(flat[k] + side))
                                flat.Add(flat[k] + side);
                    if (!flat.Any(q => spires.ContainsKey(q + new int3(0, 1, 0)))) summits.Add((s, flat));
                }

                int[] heights = new int[count];
                List<(int3 at, List<int3> all)> left = new(summits);
                foreach (int i in Enumerable.Range(0, count).OrderByDescending(i => chimneys[i].Height)){
                    int2 at = chimneys[i].At;
                    var own = left.Where(s => s.all.Any(q => math.all(math.abs(q.xz - at) <= 3))).OrderByDescending(s => s.at.y).ToArray();
                    if (own.Length == 0) continue;
                    heights[i] = own[0].at.y - ground[at];
                    left.Remove(own[0]);
                }

                // In one piece with the ground: from every spire voxel a way through spire voxels down to one that stands on it.
                HashSet<int3> held = new(spires.Where(s => s.Key.y == s.Value + 1).Select(s => s.Key));
                Queue<int3> open = new(held);
                while (open.Count > 0){
                    int3 q = open.Dequeue();
                    foreach (int3 s in new[]{ new int3(1, 0, 0), new int3(-1, 0, 0), new int3(0, 1, 0), new int3(0, -1, 0), new int3(0, 0, 1), new int3(0, 0, -1) })
                        if (spires.ContainsKey(q + s) && held.Add(q + s))
                            open.Enqueue(q + s);
                }

                // From its own foot: the main chimney may lean over higher ground.
                int main = Enumerable.Range(0, count).OrderByDescending(i => chimneys[i].Height).First();
                TestContext.WriteLine($"{At(seed, f)}: {count} chimneys, {string.Join(", ", chimneys.Select((m, i) => $"{m.Height:0} planned/{heights[i]} built"))}; " +
                                      $"main {heights[main]}, {summits.Count} summits, {spires.Count} voxels, {magma} magma, {glow} glowing, {worms} worms");
                Assert.AreEqual(spires.Count, held.Count, $"{At(seed, f)}: a chimney floats");
                for (int i = 0; i < count; i++) Assert.GreaterOrEqual(heights[i], (int)(.75f * chimneys[i].Height), $"{At(seed, f)}: the chimney at {chimneys[i].At} is short");
                Assert.GreaterOrEqual(heights[main], VentShapes.MainMin, $"{At(seed, f)}: the main chimney");
                Assert.GreaterOrEqual(summits.Count, count, $"{At(seed, f)}: two chimneys are one");
                // Every chimney has smoke of its own, the tallest first, and hardly anything else smokes (ChimneySmoke)
                List<int3> free = new(smoke);
                foreach (VentShapes.Chimney m in chimneys.OrderByDescending(m => m.Height)){
                    int3[] own = free.Where(t => math.distance(t.xz, m.At) <= 4f).OrderByDescending(t => t.y).ToArray();
                    Assert.IsNotEmpty(own, $"{At(seed, f)}: the chimney at {m.At} has no smoke");
                    free.Remove(own[0]);
                }

                foreach (int3 t in smoke) Assert.IsTrue(chimneys.Any(m => math.distance(t.xz, m.At) <= VentShapes.ChimneyMargin), $"{At(seed, f)}: smoke at {t}, off the chimneys");
                Assert.That(smoke.Count, Is.InRange(count, ChimneySmoke.MostPlumes), $"{At(seed, f)}: plumes");
                TestContext.WriteLine($"{smoke.Count} plumes");
                Assert.Greater(magma, 40, $"{At(seed, f)}: too little magma to see");
                Assert.Greater(worms, 20, $"{At(seed, f)}: too few worms to see");
            }
        }

        /// <summary>
        ///     The chimneys' middles over every listed field and many hashed ones: none in a chunk's margin, never two under
        ///     three blocks apart, and under <see cref="VentShapes.ChimneyApart" /> in at most one field of a hundred.
        /// </summary>
        [Test]
        public void Chimneys_StandApart(){
            Unity.Mathematics.Random random = new(5u);
            IEnumerable<Feature> hashed = Enumerable.Range(0, 20000).Select(_ => {
                Feature f = new(){ Hash = random.NextUInt(), Centre = random.NextInt2(-4000, 4000) * 4, ShapeRadius = random.NextInt(104, 127), BaseY = 75f, Dir = random.NextFloat2Direction() };
                VentShapes.Heights(ref f);
                return f;
            });
            int fields = 0, close = 0;
            float least = float.MaxValue;
            foreach (Feature f in BiomeWorldReport.Seeds.SelectMany(Vents).Concat(hashed)){
                VentShapes.Chimney[] all = VentShapes.Chimneys(f);
                Assert.That(all.Length, Is.InRange(VentShapes.ChimneysMin, VentShapes.ChimneysMax));
                float near = float.MaxValue;
                for (int i = 0; i < all.Length; i++){
                    int2 own = all[i].At - (int2)math.floor((float2)all[i].At / N) * N;
                    Assert.IsTrue(math.all(own >= VentShapes.ChimneyMargin) && math.all(own < N - VentShapes.ChimneyMargin), $"field {f.Hash:X8}: the chimney at {all[i].At} stands too near to a chunk's edge");
                    for (int j = 0; j < i; j++) near = math.min(near, math.distance((float2)all[i].At, all[j].At));
                }

                fields++;
                if (near < VentShapes.ChimneyApart) close++;
                least = math.min(least, near);
            }

            TestContext.WriteLine($"{fields} fields, {close} with two chimneys under {VentShapes.ChimneyApart} apart, the least {least:0.00}");
            Assert.GreaterOrEqual(least, 3f);
            Assert.Less(close, .01f * fields);
        }

        /// <summary>
        ///     The dress changes nothing outside the fields' shape radius, and no plant or boulder of the sea stands on the
        ///     rise, though without the vent row some grow on the same columns.
        /// </summary>
        [Test]
        [SlowTest]
        [Timeout(600000)]
        public void Fields_KeepPlantsOff_AndChangeNothingOutside(){
            int outside = 0, bare = 0, grown = 0;
            foreach ((uint seed, Feature f) in Built()){
                WorldGenConfig cfg = _configs[seed], off = cfg, none = cfg;
                off.VentDress = default;
                using NativeArray<FeatureTypeDef> types = new(cfg.Features.Types, Allocator.TempJob);
                NativeArray<FeatureTypeDef> rows = types;
                FeatureTypeDef row = rows[_vent];
                row.Rarity = 0f;
                rows[_vent] = row;
                none.Features.Types = rows;
                ushort[] own ={ cfg.WaterVoxel, cfg.VentDress.Rock, cfg.VentDress.Chimney, cfg.VentDress.Worms };
                bool first = outside == 0;
                WorldGenConfig[] configs = first ? new[]{ cfg, none, off } : new[]{ cfg, none };
                foreach (DensityProbeResult[] built in Probes.Rows(_graph, configs, Chunks(f.Centre, f.Radius + (first ? N : 0)), DensityChunk.PassFill, true)){
                    DensityProbeResult on = built[0], free = built[1], without = first ? built[2] : null;
                    int2 origin = on.Origin;
                    for (int c = 0; c < N * N; c++){
                        float2 d = origin + new int2(c / N, c % N) - f.Centre;
                        if (first && math.length(d) >= f.ShapeRadius){
                            outside++;
                            for (int y = 0; y < H; y++)
                                if (on.Voxels[c * H + y] != without.Voxels[c * H + y])
                                    Assert.Fail($"{At(seed, f)}: the dress changed {d}, y {y}, outside the field");
                        }

                        // A boulder beside the margin may reach into it, never onto the swell.
                        if (math.length(d) >= f.Radius || VentShapes.Locate(f, d.x, d.y, out _, out _) >= 1f) continue;
                        bare++;
                        if (free.Heightmap[c] < Sea - 1 && free.Voxels[c * H + free.Heightmap[c] + 1] != cfg.WaterVoxel) grown++;
                        for (int y = on.Heightmap[c] + 1; y < Sea; y++)
                            if (System.Array.IndexOf(own, on.Voxels[c * H + y]) < 0)
                                Assert.Fail($"{At(seed, f)}: {_ids.VoxelOf(on.Voxels[c * H + y])} grows on the rise at {d} ({VentShapes.Locate(f, d.x, d.y, out _, out _):0.00} of its extent), y {y}, ground {on.Heightmap[c]}");
                    }
                }
            }

            TestContext.WriteLine($"{bare} bare columns, on {grown} of them something grows without the vent row");
            Assert.Greater(outside, 10000);
            Assert.Greater(bare, 10000);
            Assert.Greater(grown, 100, "plants would grow there");
        }

        /// <summary>
        ///     The rise is the same whichever chunk builds it: chunks shifted by half a chunk give every shared column the
        ///     ground height and all voxels of the chunks on the grid, across all their borders. A chimney belongs to the chunk
        ///     that holds all of it, so where a shifted chunk cuts one, its columns are left out. The first field out past its
        ///     foot, the others round their middle.
        /// </summary>
        [Test]
        [Timeout(600000)]
        public void Fields_AreTheSameAcrossChunkBorders([Values(0, 1, 2)] int field){
            (uint seed, Feature f) = BiomeWorldReport.Seeds.Take(3).Select(s => (s, Vents(s).First())).ElementAt(field);
            int reach = field == 0 ? f.ShapeRadius + (int)VentShapes.BareMargin : 48;
            WorldGenConfig cfg = _configs[seed];
            VentShapes.Chimney[] chimneys = VentShapes.Chimneys(f);
            Dictionary<int2, (int top, ushort[] voxels)> grid = new();
            foreach (int2 origin in Chunks(f.Centre, reach + N / 2)){
                using DensityProbeResult p = DensityProbe.Run<ShippedNoiseGraphCode>(_graph, cfg, origin);
                for (int c = 0; c < N * N; c++) grid[origin + new int2(c / N, c % N)] = (p.Heightmap[c], Enumerable.Range(c * H + p.Heightmap[c], Sea - p.Heightmap[c]).Select(k => p.Voxels[k]).ToArray());
            }

            int compared = 0, spires = 0, worms = 0, cut = 0;
            foreach (int2 origin in Chunks(f.Centre, reach)){
                int2 lo = origin + N / 2, hi = lo + N - 1;
                using DensityProbeResult p = DensityProbe.Run<ShippedNoiseGraphCode>(_graph, cfg, lo);
                for (int c = 0; c < N * N; c++){
                    int2 w = lo + new int2(c / N, c % N);
                    if (!grid.TryGetValue(w, out (int top, ushort[] voxels) g)) continue;
                    compared++;
                    int top = p.Heightmap[c];
                    if (g.top != top) Assert.AreEqual(g.top, top, $"{At(seed, f)}: the ground's height at {w}");
                    ushort ground = p.Voxels[c * H + top];
                    if (chimneys.Any(m => math.all(math.abs(m.At - w) <= VentShapes.ChimneyMargin) && (math.any(m.At - VentShapes.ChimneyMargin < lo) || math.any(m.At + VentShapes.ChimneyMargin > hi)))){
                        cut++;
                        // Whether its hot spot lies on a step, and so is magma or glowing crust, only its own chunk knows.
                        if ((g.voxels[0] == cfg.VentDress.Magma || g.voxels[0] == cfg.VentDress.Glow) && (ground == cfg.VentDress.Magma || ground == cfg.VentDress.Glow)) continue;
                        Assert.AreEqual(g.voxels[0], ground, $"{At(seed, f)}: the ground's voxel at {w}, beside a cut chimney");
                        continue;
                    }

                    for (int y = top; y < Sea; y++)
                        if (g.voxels[y - top] != p.Voxels[c * H + y])
                            Assert.AreEqual(g.voxels[y - top], p.Voxels[c * H + y], $"{At(seed, f)}: the voxel at {w}, y {y}");
                    if (g.voxels.Skip(1).Contains(cfg.VentDress.Chimney)) spires++;
                    if (g.voxels.Contains(cfg.VentDress.Worms)) worms++;
                }
            }

            TestContext.WriteLine($"{compared} columns, {spires} with a chimney and {worms} with worms, {cut} beside a cut chimney");
            Assert.Greater(compared, 10000);
            Assert.Greater(spires, 0, "a chimney is compared");
            Assert.Greater(worms, 0, "worms are compared");
        }

        // ---- The report --------------------------------------------------------------------------------------------------

        /// <summary>
        ///     Writes the shot list of five vent fields on seed 1337 (the nearest in warm, temperate and cold sea, the one
        ///     nearest to an island and the one nearest to the basin's edge) to <c>Temp/world-report/vent-fields.json</c>, with
        ///     each field's chimneys in the output.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        [Timeout(600000)]
        public void ShotList_Report(){
            const uint seed = 1337;
            Feature[] vents = Vents(seed), islands = _lists[seed].Where(f => f.Type == _hotspot).ToArray();
            float[] t = Read(seed, vents.Select(f => f.Centre), GraphOutputs.Temperature), c = Read(seed, vents.Select(f => f.Centre), GraphOutputs.ContinentalnessUnlifted);
            List<(string name, Feature f)> picks = new();
            void Pick(string name, IEnumerable<int> order){
                foreach (int i in order){
                    if (picks.Any(p => p.f.Equals(vents[i]))) continue;
                    picks.Add((name, vents[i]));
                    return;
                }
            }

            int[] all = Enumerable.Range(0, vents.Length).ToArray();
            Pick("warm", all.Where(i => t[i] > .2f));
            Pick("temperate", all.Where(i => math.abs(t[i]) <= .15f));
            Pick("cold", all.Where(i => t[i] < -.15f));
            Pick("chain", all.OrderBy(i => islands.Length == 0 ? 0f : islands.Min(o => math.distance((float2)o.Centre, vents[i].Centre))));
            Pick("edge", all.OrderByDescending(i => c[i]));

            StringBuilder json = new("{\n  \"name\": \"vent-fields\",\n  \"seed\": 1337,\n  \"width\": 1920, \"height\": 1080,\n  \"spots\": [\n");
            for (int k = 0; k < picks.Count; k++){
                (string name, Feature f) = picks[k];
                Dictionary<int2, int> ground = new();
                foreach (int2 origin in Chunks(f.Centre, f.Radius)){
                    using DensityProbeResult p = DensityProbe.Run(_graph, _configs[seed], origin);
                    for (int i = 0; i < N * N; i++) ground[origin + new int2(i / N, i % N)] = p.Heightmap[i];
                }

                VentShapes.Chimney[] chimneys = VentShapes.Chimneys(f);
                VentShapes.Chimney main = chimneys.OrderByDescending(m => m.Height).First();
                TestContext.WriteLine($"{name}: {At(seed, f)}, T {Read(seed, new[]{ f.Centre }, GraphOutputs.Temperature)[0]:0.00}, rise {f.Foot:0} to y {f.Top:0}, dir {f.Dir}; chimneys " +
                                      string.Join(", ", chimneys.Select(m => $"{m.At} y {ground[m.At]} +{m.Height:0}")));

                string Look(string shot, float3 eye, float3 target, float time = 12.5f){
                    float3 d = target - eye;
                    float yaw = math.degrees(math.atan2(d.x, d.z)), pitch = math.degrees(math.atan2(-d.y, math.length(d.xz)));
                    return string.Format(CultureInfo.InvariantCulture, "        {{ \"name\": \"{0}\", \"pos\": [{1:0.0}, {2:0.0}, {3:0.0}], \"yaw\": {4:0.0}, \"pitch\": {5:0.0}, \"time\": {6:0.0} }}",
                        shot, eye.x, eye.y, eye.z, yaw, math.clamp(pitch, -80f, 80f), time);
                }

                float2 side = new(-f.Dir.y, f.Dir.x);
                float3 centre = new(f.Centre.x, f.Top - 2f, f.Centre.y), foot = new(main.At.x + .5f, ground[main.At] + 4f, main.At.y + .5f);
                // The eye keeps clear of the ground round it.
                float3 Off(float3 at, float2 way, float distance, float up){
                    float3 eye = at + new float3(way.x * distance, up, way.y * distance);
                    int high = 0;
                    for (int x = -3; x <= 3; x++)
                    for (int z = -3; z <= 3; z++)
                        high = math.max(high, ground.TryGetValue((int2)math.floor(eye.xz) + new int2(x, z), out int g) ? g : 0);
                    eye.y = math.max(eye.y, high + 3f);
                    return eye;
                }

                // The free side for the near view: the one with the lowest ground on the way.
                int Highest(float2 way) => Enumerable.Range(3, 14).Max(k => ground.TryGetValue((int2)math.floor(foot.xz + way * k), out int g) ? g : 0);
                float2 crack = Enumerable.Range(0, 16).Select(k => new float2(math.sin(k * math.PI / 8f), math.cos(k * math.PI / 8f))).OrderBy(Highest).First();
                List<string> shots = new(){
                    Look("far", Off(centre, side, 60f, 8f), centre), Look("along", Off(foot, f.Dir, 26f, 6f), foot), Look("along-back", Off(foot, -f.Dir, 26f, 6f), foot),
                    Look("chimney", Off(foot, crack, 13f, 3f), foot + new float3(0f, 1f, 0f)), Look("above", new float3(foot.x - 4f, 122f, foot.z), foot - new float3(0f, 4f, 0f)),
                    Look("far-night", Off(centre, side, 45f, 8f), centre, 0f), Look("along-night", Off(foot, f.Dir, 26f, 6f), foot, 0f), Look("chimney-night", Off(foot, crack, 13f, 3f), foot, 0f), Look("surface", Off(foot, side, 20f, 140f - foot.y), foot)
                };
                json.Append(string.Format(CultureInfo.InvariantCulture, "    {{ \"name\": \"{0}\", \"at\": [{1:0.0}, {2:0.0}, {3:0.0}], \"shots\": [\n{4}\n    ] }}{5}\n", name, foot.x, foot.y + 12f, foot.z,
                    string.Join(",\n", shots), k + 1 < picks.Count ? "," : ""));
            }

            json.Append("  ]\n}\n");
            Directory.CreateDirectory("Temp/world-report");
            File.WriteAllText("Temp/world-report/vent-fields.json", json.ToString());
        }
    }
}
