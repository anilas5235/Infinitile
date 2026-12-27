using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The sea volcanoes (§10.18) on the shipped settings and five seeds: the hot-spot chains with their ages and sizes
    ///     from the young end (DEC-740, AD-194, DEC-736), their row on the unlifted continentalness (DEC-537), the built
    ///     shapes (the islands over the sea, the guyot under it), the active shield's lava lake, the islands' own climate,
    ///     the chunk lists and the locate targets.
    /// </summary>
    [Category(TestAreas.Geology)]
    public class IslandTests{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Half the side of the square searched per seed (32 km).</summary>
        private const int Half = 16000;

        private const int Sea = (int)IslandShapes.Sea;

        private CompiledNoiseGraph _graph;
        private FixtureVoxelIds _ids;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _lists = new();
        private int _hotspot;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsNotNull(shipped);
            _ids = new FixtureVoxelIds();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, _ids.Id, Allocator.Persistent);
                cfg.Seed = seed;
                DensityFixture.UseShippedSurface(ref cfg, _graph);
                _configs[seed] = cfg;
                _hotspot = cfg.Features.TypeIndex("hotspot");
                Assert.GreaterOrEqual(_hotspot, 0, "the shipped settings have a hotspot row");
                _lists[seed] = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1));
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        private static bool Inside(int2 c){
            return math.all(c >= -Half) && math.all(c < Half);
        }

        /// <summary>The chain parents centred in the seed's square, each with its islands (the parent first, then its members).</summary>
        private List<(Feature parent, Feature[] islands)> Chains(uint seed){
            Feature[] list = _lists[seed];
            List<(Feature, Feature[])> chains = new();
            for (int i = 0; i < list.Length; i++){
                Feature f = list[i];
                if (f.Type != _hotspot || f.IsMember || !Inside(f.Centre)) continue;
                List<Feature> islands = new(){ f };
                for (int k = i + 1; k < list.Length; k++)
                    if (list[k].Type == _hotspot && list[k].IsMember && list[k].Parent == i)
                        islands.Add(list[k]);
                chains.Add((f, islands.ToArray()));
            }

            return chains;
        }

        private static string AgeName(byte age){
            return age switch{ IslandShapes.Shield => "shield", IslandShapes.Forested => "forested", _ => "guyot" };
        }

        private static string Name(in Feature f){
            return $"{AgeName(f.Variant)} island at {f.Centre}";
        }

        private float[] UnliftedC(uint seed, IEnumerable<int2> points){
            return GraphEvaluator.SamplePoints(_graph, seed, points.Select(p => GraphPoints.Snap(p)).ToArray(), new[]{ GraphOutputs.ContinentalnessUnlifted }, out _);
        }

        /// <summary>
        ///     The island row (DEC-537): an ocean row whose only condition reads the unlifted continentalness, so an island's
        ///     own lift never moves the list; conditions-first, a list radius that holds the shapes and the whole chain; the
        ///     shipped rows pass the validator. The chains are the only sea volcanoes: no other row draws an island shape.
        /// </summary>
        [Test]
        public void IslandRows_AreOceanRowsOnTheUnliftedContinentalness(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            CollectionAssert.IsEmpty(FeatureRules.Errors(shipped.Features).ToArray());
            FeatureType row = shipped.Features.Single(f => f.Name == "hotspot");
            Assert.AreEqual(FeatureShape.Hotspot, row.Shape);
            Assert.AreEqual(1, row.Conditions.Count);
            Assert.AreEqual(GraphOutputs.ContinentalnessUnlifted, row.Conditions[0].Output);
            Assert.AreEqual(-.455f, row.Conditions[0].Max, 1e-6f);
            Assert.IsTrue(row.ConditionsFirst, "the ocean is rare where the cells are large, so its condition comes first");
            Assert.LessOrEqual(row.ListRadiusScale * row.ShapeRadiusMax + row.ListRadiusAdd, row.RadiusMax);
            Assert.AreEqual(1, shipped.Features.Count(f => IslandShapes.IsIsland((byte)f.Shape)), "one island row");

            Assert.GreaterOrEqual(shipped.Features.Single(f => f.Name == "hotspot").RadiusMax, IslandShapes.ChainReachMax, "the chain's farthest island");
        }

        /// <summary>
        ///     Every chain (DEC-740, AD-194) lies in the ocean: the parent where the unlifted continentalness is under −0.455,
        ///     every island under −0.455 with deep ocean on its clearance ring (DEC-873); 1…5 islands with the ages counted from the young end (one shield, then forested
        ///     islands, the last of three or more a guyot); every island within the chain's reach of the parent and inside
        ///     its list radius; the young end still grows, the island after it is the largest and the rest shrink (DEC-736:
        ///     radius 75…90 down to 15…25, the size shares ¾, 1…0 without overlap); the shield holds a lava lake under its top, the guyot stays under the sea, the lift
        ///     brings the land up to the target and no further.
        /// </summary>
        [Test]
        public void Chains_LieInTheOcean_LargestSecond(){
            int chains = 0, islands = 0;
            int[] ages = new int[3], lengths = new int[IslandShapes.ChainMax + 1];
            foreach (uint seed in BiomeWorldReport.Seeds){
                List<(Feature parent, Feature[] islands)> all = Chains(seed);
                float[] cu = UnliftedC(seed, all.SelectMany(c => c.islands).Select(f => f.Centre));
                // The coast clearance (DEC-873): every kept island has deep ocean on its whole ring.
                Feature[] every = all.SelectMany(c => c.islands).ToArray();
                float[] rings = UnliftedC(seed, every.SelectMany(f => Enumerable.Range(0, IslandShapes.ClearPoints).Select(k => IslandShapes.ClearPoint(f.Centre, k))));
                for (int i = 0; i < every.Length; i++)
                    for (int k = 0; k < IslandShapes.ClearPoints; k++)
                        Assert.Less(rings[i * IslandShapes.ClearPoints + k], IslandShapes.ClearOcean, $"seed {seed} {Name(every[i])}: ring point {k} in deep ocean");
                int at = 0;
                foreach ((Feature parent, Feature[] chain) in all){
                    string where = $"seed {seed} chain at {parent.Centre}";
                    Assert.Less(cu[at], -.455f, $"{where}: the parent's ocean");
                    Assert.That(chain.Length, Is.InRange(1, IslandShapes.ChainMax), where);
                    lengths[chain.Length]++;
                    byte[] sorted = chain.Select(f => f.Variant).OrderBy(v => v).ToArray();
                    for (int k = 0; k < sorted.Length; k++) Assert.AreEqual(IslandShapes.Age(k, chain.Length), sorted[k], $"{where}: ages {string.Join(",", sorted)}");
                    // Over the sea the islands are sized by their share; the guyot (share 0) aside.
                    Feature[] over = chain.Where(f => f.Variant != IslandShapes.Guyot).OrderByDescending(f => f.Notch).ToArray();
                    for (int k = 1; k < over.Length; k++){
                        Assert.Less(over[k].Notch, over[k - 1].Notch, $"{where}: one share per island");
                        Assert.Less(over[k].ShapeRadius, over[k - 1].ShapeRadius, $"{where}: island {k} is smaller than the one before");
                    }
                    if (over.Length >= 2) Assert.AreEqual(IslandShapes.Forested, over[0].Variant, $"{where}: the island after the young end is the largest");

                    foreach (Feature f in chain){
                        string name = $"seed {seed} {Name(f)}";
                        Assert.Less(cu[at++], IslandShapes.MemberOcean + 1e-6f, $"{name}: in the ocean");
                        Assert.LessOrEqual(math.distance(f.Centre, parent.Centre), IslandShapes.ChainMax / 2 * IslandShapes.ChainSpacingMax + 1f, name);
                        Assert.LessOrEqual(math.distance(f.Centre, parent.Centre) + f.Radius, parent.Radius + 1f, $"{name}: inside the parent's list radius");
                        Assert.GreaterOrEqual(f.Foot, 0f, name);
                        Assert.LessOrEqual(f.Foot, IslandShapes.LiftTarget + 1.001f, name);
                        Assert.That(f.Notch, Is.InRange(0f, 1f), name);
                        ages[f.Variant]++;
                        switch (f.Variant){
                            case IslandShapes.Shield:
                                Assert.AreEqual(IslandShapes.YoungShare, f.Notch, $"{name}: the young end still grows");
                                Assert.That(f.ShapeRadius, Is.InRange(math.lerp(IslandShapes.SmallRadiusMin, IslandShapes.LargeRadiusMin, IslandShapes.YoungShare) - 1,
                                    math.lerp(IslandShapes.SmallRadiusMax, IslandShapes.LargeRadiusMax, IslandShapes.YoungShare) + 1), name);
                                Assert.AreEqual((byte)LocalFluidKind.Lava, f.Fluid, name);
                                Assert.AreEqual(VolcanoShapes.Active, f.Activity, name);
                                Assert.AreEqual((int)math.floor(f.Top) - IslandShapes.PitLavaMargin, f.Level, name);
                                Assert.Greater(f.Level, f.Top - f.Depth, $"{name}: the lake has a depth");
                                break;
                            case IslandShapes.Forested:
                                Assert.That(f.ShapeRadius, Is.InRange(IslandShapes.SmallRadiusMin - 1, IslandShapes.LargeRadiusMax + 1), name);
                                Assert.AreNotEqual(VolcanoShapes.Active, f.Activity, $"{name}: only the young end is active");
                                break;
                            default:
                                Assert.That(f.ShapeRadius, Is.InRange(IslandShapes.GuyotTopMin - 1, IslandShapes.GuyotTopMax + 1), name);
                                Assert.LessOrEqual(f.Top, IslandShapes.Sea - IslandShapes.GuyotMargin, name);
                                Assert.AreEqual(0f, f.Foot, $"{name}: a guyot lifts nothing");
                                break;
                        }

                        if (f.Variant != IslandShapes.Guyot){
                            Assert.GreaterOrEqual(f.Top - IslandShapes.Sea, IslandShapes.PeakMin - 1e-3f, name);
                            Assert.LessOrEqual(f.Top - IslandShapes.Sea, math.max(IslandShapes.PeakMin, f.ShapeRadius * IslandShapes.PeakShareMax) + 1f, name);
                        }

                        if (f.Variant != IslandShapes.Shield) Assert.AreEqual((byte)LocalFluidKind.None, f.Fluid, name);
                        islands++;
                    }

                    chains++;
                }
            }

            TestContext.WriteLine($"{chains} chains, {islands} islands on the five 32 km squares: " +
                                  string.Join(", ", Enumerable.Range(0, 3).Select(a => $"{AgeName((byte)a)} {ages[a]}")) +
                                  "; chains by length " + string.Join(", ", Enumerable.Range(1, IslandShapes.ChainMax).Select(n => $"{n}: {lengths[n]}")));
            Assert.Greater(chains, 0, "a chain on the five seeds");
            for (int a = 0; a < 3; a++) Assert.Greater(ages[a], 0, $"a {AgeName((byte)a)} island on the five seeds");
        }

        /// <summary>The first island of age <paramref name="age" /> (members too) on the five seeds, nearest the origin first.</summary>
        private (uint seed, Feature f) FirstOfAge(byte age){
            if (TryFirstOfAge(age, out uint seed, out Feature f)) return (seed, f);
            Assert.Fail($"no {AgeName(age)} island on the five seeds");
            return default;
        }

        private readonly Dictionary<uint, (uint seed, Feature f)[]> _flowShields = new();

        /// <summary>
        ///     Active shields with a lava flow, at most one per seed; they are rare, so in a wider square than the other tests'. The
        ///     search takes a second per seed: it runs when that seed is asked for.
        /// </summary>
        private IEnumerable<(uint seed, Feature f)> FlowShields(){
            const int wide = 32768;
            return BiomeWorldReport.Seeds.SelectMany(seed => _flowShields.TryGetValue(seed, out (uint, Feature)[] known) ? known : _flowShields[seed] = Enumerable.Range(0, 4)
                .SelectMany(q => {
                    int2 lo = new(q % 2 == 0 ? -wide : 0, q / 2 == 0 ? -wide : 0), hi = lo + wide - 1;
                    return FeatureList.Find(_graph, _configs[seed], lo, hi).Where(f => math.all(f.Centre >= lo) && math.all(f.Centre <= hi));
                })
                .Where(f => f.Type == _hotspot && f.ShapeRadius > 0 && f.Fluid == (byte)LocalFluidKind.Lava && IslandShapes.HasFlow(f))
                .OrderBy(f => math.lengthsq((float2)f.Centre)).Take(1).Select(f => (seed, f)).ToArray());
        }

        /// <summary>
        ///     The lava of an active shield with a flow is one piece from its lake down the slope: the outlet's middle holds it at the lake's height,
        ///     none stands over the lake, a step is at most two blocks, and it ends where <see cref="IslandShapes.FlowLava" /> says.
        /// </summary>
        [Test]
        public void ShieldFlow_RunsOutOfItsLake(){
            Assert.Greater(FlowShields().Count(), 1, "shields with a flow");
            foreach ((uint seed, Feature f) in FlowShields()){
                WorldGenConfig cfg = _configs[seed];
                ushort lava = cfg.Caves.LavaVoxel;
                float2 way = IslandShapes.FlowDirection(f);
                float rin = f.Crater + IslandShapes.PitBand, open = IslandShapes.FlowLava(f);
                string at = $"seed {seed} {Name(f)}, level {f.Level}, open {open:0}";
                int reach = (int)math.ceil(rin + open) + 8, side = 2 * reach / N + 2;
                using Block block = new(_graph, cfg, Enumerable.Range(0, side * side).Select(k => Origin(f.Centre - reach + new int2(k % side, k / side) * N)));
                Dictionary<int2, int> tops = new();
                HashSet<int2> flow = new();
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks)
                    for (int c = 0; c < N * N; c++){
                        int ground = chunk.Value.Heightmap[c], y = ground + 1;
                        while (chunk.Value.Voxels[c * H + y] == lava) y++;
                        if (chunk.Value.Voxels[c * H + --y] != lava) continue;
                        int2 column = chunk.Key + new int2(c / N, c % N);
                        tops[column] = y;
                        if (y == ground) flow.Add(column);
                        Assert.Less(y, f.Level, $"{at}: lava over the lake at {column}");
                        // No cave under the lava or, below the ground there, beside it.
                        for (; chunk.Value.Voxels[c * H + y] == lava; y--)
                            foreach (int2 o in new[]{ new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1) }){
                                DensityProbeResult n = block.At(column + o, out int nc);
                                if (n != null && y <= n.Heightmap[nc]) Assert.AreNotEqual(0, n.Voxels[nc * H + y], $"{at}: a cave beside the lava at {column}, y {y}");
                            }

                        Assert.AreNotEqual(0, chunk.Value.Voxels[c * H + y], $"{at}: a cave under the lava at {column}");
                    }

                for (float r = 0f; r <= rin; r += .5f){
                    int2 column = f.Centre + (int2)math.round(way * r);
                    Assert.IsTrue(tops.TryGetValue(column, out int top) && top == f.Level - 1, $"{at}: the outlet at {column}, r {r:0}, holds no lava at the lake's height");
                }

                // From the lake on, side by side.
                HashSet<int2> seen = new(){ f.Centre };
                Queue<int2> next = new(seen);
                while (next.Count > 0){
                    int2 a = next.Dequeue();
                    foreach (int2 o in new[]{ new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1) })
                        if (tops.TryGetValue(a + o, out int top) && math.abs(top - tops[a]) <= 2 && seen.Add(a + o)) next.Enqueue(a + o);
                }

                float down = flow.Where(seen.Contains).Select(q => math.dot(way, q - f.Centre) - rin).DefaultIfEmpty(float.MinValue).Max();
                float far = flow.Select(q => math.dot(way, q - f.Centre) - rin).DefaultIfEmpty(float.MinValue).Max();
                TestContext.WriteLine($"{at}: {flow.Count} columns of open lava, in one piece {down:0.0} down, the last {far:0.0}");
                Assert.Greater(flow.Count, 20, $"{at}: open lava on the slope");
                Assert.Greater(down, VolcanoShapes.ChannelBreak * open - 1.5f, $"{at}: the lava breaks off near the lake");
                Assert.LessOrEqual(far, open + 1f, $"{at}: lava past its end");
            }
        }

        /// <summary>The first island of age <paramref name="age" /> on the five seeds; false when there is none (guyots need a chain of three).</summary>
        private bool TryFirstOfAge(byte age, out uint seed, out Feature island){
            foreach (uint s in BiomeWorldReport.Seeds){
                Feature[] found = Chains(s).SelectMany(c => c.islands).Where(f => f.Variant == age).OrderBy(f => math.lengthsq((float2)f.Centre)).ToArray();
                if (found.Length == 0) continue;
                seed = s;
                island = found[0];
                return true;
            }

            seed = 0;
            island = default;
            return false;
        }

        /// <summary>Probes of a set of chunks of one seed, looked up by world column.</summary>
        private sealed class Block : IDisposable{
            private readonly ProbeMap _chunks;

            public Block(CompiledNoiseGraph graph, in WorldGenConfig cfg, IEnumerable<int2> origins){
                _chunks = Probes.Map(graph, cfg, origins);
            }

            public IEnumerable<KeyValuePair<int2, DensityProbeResult>> Chunks => _chunks;

            public DensityProbeResult At(int2 column, out int c){
                int2 origin = Origin(column);
                int2 l = column - origin;
                c = l.x * N + l.y;
                return _chunks.TryGetValue(origin, out DensityProbeResult p) ? p : null;
            }

            public void Dispose(){
                _chunks.Dispose();
            }
        }

        private static int2 Origin(int2 column){
            return (int2)math.floor((float2)column / N) * N;
        }

        /// <summary>Single chunks along eight lines from <paramref name="centre" /> out to <paramref name="to" /> blocks.</summary>
        private static IEnumerable<int2> Star(int2 centre, int to){
            for (int k = 0; k < 8; k++){
                float2 d = k % 2 == 0 ? new float2(k == 0 ? 1 : k == 4 ? -1 : 0, k == 2 ? 1 : k == 6 ? -1 : 0) : math.normalize(new float2(k is 1 or 7 ? 1 : -1, k is 1 or 3 ? 1 : -1));
                for (int s = 0; s <= to; s += N / 2) yield return Origin(centre + (int2)math.round(d * s));
            }
        }

        /// <summary>The built tops of every probed column within <paramref name="from" />…<paramref name="to" /> of the centre.</summary>
        private static List<int> Tops(Block block, int2 centre, float from, float to){
            return Tops(block, d => math.length(d) >= from && math.length(d) <= to, centre);
        }

        /// <summary>The built tops of every probed column whose offset from <paramref name="centre" /> passes <paramref name="keep" />.</summary>
        private static List<int> Tops(Block block, Func<float2, bool> keep, int2 centre){
            List<int> tops = new();
            foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks)
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                    if (keep(chunk.Key + new int2(x, z) - centre))
                        tops.Add(chunk.Value.Heightmap[x * N + z]);
            return tops;
        }

        /// <summary>
        ///     No island over the sea rises past its drawn peak: the lifted land under it brings no mountain of its own (the
        ///     graph drops the terrain's surface where an island lifts the land). On the five seeds' chains and the chains the
        ///     tour shows on the game's seed.
        /// </summary>
        [Test]
        public void Islands_NeverRiseOverTheirPeak(){
            List<(uint seed, Feature f)> islands = new();
            foreach (uint seed in BiomeWorldReport.Seeds)
                islands.AddRange(Chains(seed).SelectMany(c => c.islands).Select(f => (seed, f)));
            islands.AddRange(TourChains(BiomeWorldReport.Seeds[0]).SelectMany(c => c.islands).Select(f => (BiomeWorldReport.Seeds[0], f)));
            int checkedCount = 0;
            foreach ((uint seed, Feature f) in islands.Where(p => p.f.Variant != IslandShapes.Guyot && p.f.ShapeRadius > 0)){
                int highest = int.MinValue;
                // Out to where no headland reaches any more.
                int reach = (int)math.ceil(IslandShapes.CoastEnd * f.ShapeRadius);
                int2 lo = Origin(f.Centre - reach), hi = f.Centre + reach;
                List<int2> origins = new();
                for (int ox = lo.x; ox <= hi.x; ox += N)
                for (int oz = lo.y; oz <= hi.y; oz += N)
                    origins.Add(new int2(ox, oz));
                foreach (DensityProbeResult p in Probes.Each(_graph, _configs[seed], origins)){
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++)
                        if (math.distancesq(p.Origin + new float2(x, z), f.Centre) <= reach * reach)
                            highest = math.max(highest, p.Heightmap[x * N + z]);
                }

                TestContext.WriteLine($"seed {seed} {AgeName(f.Variant)} R {f.ShapeRadius} at {f.Centre}: peak {f.Top:0.0}, highest built {highest}");
                Assert.LessOrEqual(highest, f.Top + 2f, $"seed {seed} {AgeName(f.Variant)} at {f.Centre} rises past its peak");
                checkedCount++;
            }

            Assert.Greater(checkedCount, 0, "islands checked");
        }

        /// <summary>
        ///     The headlands past an island's shape radius count as inside its shape, so no pond, log, canyon or sea cave opens
        ///     in them; past <see cref="IslandShapes.CoastEnd" /> R the open sea begins again. A guyot ends at its radius.
        /// </summary>
        [Test]
        public unsafe void Headlands_LieInsideTheirIslandsShape(){
            int islands = 0, guyots = 0, land = 0;
            foreach (uint seed in BiomeWorldReport.Seeds){
                FeatureTypeDef* types = (FeatureTypeDef*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(_configs[seed].Features.Types);
                foreach (Feature island in Chains(seed).SelectMany(c => c.islands).Where(i => i.ShapeRadius > 0)){
                    Feature f = island;
                    bool guyot = f.Variant == IslandShapes.Guyot;
                    float end = guyot ? f.ShapeRadius : IslandShapes.CoastEnd * f.ShapeRadius;
                    IslandCoast coast = guyot ? default : IslandCoast.Of(f);
                    int reach = (int)math.ceil(end) + 3;
                    for (int x = -reach; x <= reach; x++)
                    for (int z = -reach; z <= reach; z++){
                        float r = math.sqrt(x * x + z * z);
                        if (r <= f.ShapeRadius) continue;
                        bool inside = FeatureField.InsideShape(&f, 1, types, f.Centre.x + x, f.Centre.y + z);
                        bool headland = r <= end && coast.Distance(x, z, r, out _) <= f.ShapeRadius;
                        if (headland) land++;
                        if (headland && !inside) Assert.Fail($"seed {seed} {Name(f)}, R {f.ShapeRadius}: the headland at ({x}, {z}) counts as open ground");
                        if (r > end && inside) Assert.Fail($"seed {seed} {Name(f)}, R {f.ShapeRadius}: the open sea at ({x}, {z}) counts as the island");
                    }

                    if (guyot) guyots++;
                    else islands++;
                }
            }

            TestContext.WriteLine($"{islands} islands with {land} columns of land past their radius, {guyots} guyots");
            Assert.Greater(land, 1000);
            Assert.Greater(guyots, 0);
        }

        /// <summary>
        ///     The shapes as built, along eight lines from the centre: the shield rises at least half its peak over the sea;
        ///     the smallest island over the sea keeps dry land; the guyot's top stays under the sea.
        /// </summary>
        [Test]
        public void Islands_BuildAsDrawn(){
            {
                (uint seed, Feature f) = FirstOfAge(IslandShapes.Shield);
                using Block block = new(_graph, _configs[seed], Star(f.Centre, f.ShapeRadius / 2));
                int highest = Tops(block, f.Centre, 0f, .5f * f.ShapeRadius).Max();
                TestContext.WriteLine($"seed {seed} {Name(f)}: top {f.Top:0}, highest built {highest}");
                Assert.GreaterOrEqual(highest, Sea + (int)(.5f * (f.Top - Sea)), $"seed {seed} {Name(f)}");
            }
            {
                (uint seed, Feature f) = BiomeWorldReport.Seeds.SelectMany(s => Chains(s).SelectMany(c => c.islands).Where(f => f.Variant == IslandShapes.Forested).Select(f => (s, f)))
                    .OrderBy(p => p.f.ShapeRadius).First();
                using Block block = new(_graph, _configs[seed], Star(f.Centre, f.ShapeRadius));
                List<int> tops = Tops(block, f.Centre, 0f, .5f * f.ShapeRadius);
                TestContext.WriteLine($"seed {seed} smallest {Name(f)}: R {f.ShapeRadius}, top {f.Top:0}, highest built {tops.Max()}, {tops.Count(t => t >= Sea)} of {tops.Count} dry");
                Assert.GreaterOrEqual(tops.Max(), Sea, $"seed {seed} {Name(f)}: the smallest island keeps dry land");
            }
            if (TryFirstOfAge(IslandShapes.Guyot, out uint guyotSeed, out Feature guyot)){
                (uint seed, Feature f) = (guyotSeed, guyot);
                using Block block = new(_graph, _configs[seed], Star(f.Centre, f.ShapeRadius));
                int highest = Tops(block, f.Centre, 0f, f.ShapeRadius).Max();
                TestContext.WriteLine($"seed {seed} {Name(f)}: top {f.Top:0}, highest built {highest}");
                Assert.LessOrEqual(highest, (int)(IslandShapes.Sea - IslandShapes.GuyotMargin) + 1, $"seed {seed} {Name(f)}");
            }
        }

        private static readonly int3[] Sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1), new(0, -1, 0) };

        /// <summary>
        ///     The active shield has at most one fresh flow (DEC-557): with it, it covers 1…12 % of the flank; without, none.
        /// </summary>
        [Test]
        public void ShieldFlows_RunDownTheCone(){
            int with = 0, without = 0;
            foreach (uint seed in BiomeWorldReport.Seeds)
            foreach (Feature f in Chains(seed).SelectMany(c => c.islands).Where(f => f.Variant == IslandShapes.Shield)){
                int inside = 0, flank = 0;
                float rin = f.Crater + IslandShapes.PitBand;
                for (int x = -f.ShapeRadius; x <= f.ShapeRadius; x += 2)
                for (int z = -f.ShapeRadius; z <= f.ShapeRadius; z += 2){
                    float r = math.sqrt(x * x + z * z);
                    if (r < rin || r > f.ShapeRadius) continue;
                    flank++;
                    if (IslandShapes.Flows(f, x, z, r, out _) < 1f) inside++;
                }

                TestContext.WriteLine($"seed {seed} {Name(f)}: flow {IslandShapes.HasFlow(f)}, {inside} of {flank} flank columns in it");
                if (IslandShapes.HasFlow(f)){
                    with++;
                    Assert.That(inside, Is.InRange(flank / 100, flank / 8), "one flow covers 1…12 % of the flank");
                }
                else{
                    without++;
                    Assert.AreEqual(0, inside, "a shield without a flow has none");
                }
            }

            Assert.Greater(with + without, 0, "shields checked");
        }

        /// <summary>
        ///     The active shield's lava lake (AD-136): inside the lake every terrain-air voxel below the level holds lava, no
        ///     lava touches air, and the rim round the lake stands at least at the level.
        /// </summary>
        [Test]
        public void ShieldLavaLake_IsHeldByItsRim([Values] bool flow){
            (uint seed, Feature f) = flow ? FlowShields().First() : FirstOfAge(IslandShapes.Shield);
            WorldGenConfig cfg = _configs[seed];
            string at = $"seed {seed} {Name(f)}, level {f.Level}";
            float radius = IslandShapes.LakeRadius(f);
            int reach = (int)math.ceil(radius) + 4;
            int side = 2 * reach / N + 2;
            using Block block = new(_graph, cfg, Enumerable.Range(0, side * side).Select(k => Origin(f.Centre - reach + new int2(k % side, k / side) * N)));
            ushort lava = cfg.Caves.LavaVoxel;
            int filled = 0, rim = 0;
            float inside2 = radius * radius, rimFar2 = (radius + 3) * (radius + 3);
            foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks){
                DensityProbeResult p = chunk.Value;
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int2 column = chunk.Key + new int2(x, z);
                    float d2 = math.lengthsq((float2)(column - f.Centre));
                    int c = x * N + z;
                    if (d2 >= inside2){
                        if (d2 < rimFar2){
                            rim++;
                            bool spill = IslandShapes.HasFlow(f) && VolcanoTests.Spills(IslandShapes.FlowDirection(f), column - f.Centre, IslandShapes.SpillHalf + IslandShapes.SpillBank);
                            Assert.GreaterOrEqual(p.Heightmap[c], spill ? f.Level - 1 : f.Level, $"{at}: the rim at {column} is lower than the lake");
                        }

                        continue;
                    }

                    for (int y = 0; y < f.Level; y++){
                        int i = c * H + y;
                        if (p.Solid[i] != 0) continue;
                        if (p.Voxels[i] != lava) Assert.Fail($"{at}: ({column.x}, {y}, {column.y}) holds {_ids.Name(p.Voxels[i])} under the level");
                        filled++;
                        foreach (int3 s in Sides){
                            int3 q = new int3(column.x, y, column.y) + s;
                            DensityProbeResult n = block.At(q.xz, out int qc);
                            if (n == null || q.y < 0) continue;
                            int qi = qc * H + q.y;
                            if (n.Solid[qi] == 2 || (n.Solid[qi] == 0 && n.Voxels[qi] == 0)) Assert.Fail($"{at}: the lava at ({column.x}, {y}, {column.y}) touches air at {q}");
                        }
                    }
                }
            }

            TestContext.WriteLine($"{at}: {filled} lava voxels, {rim} rim columns");
            Assert.GreaterOrEqual(filled, 20, $"{at}: the lake holds lava, a pool and not a speck");
            Assert.Greater(rim, 0, $"{at}: the rim was probed");
        }

        /// <summary>
        ///     Two probes that overlap by half a chunk build an island alike, voxel for voxel, across all four borders and the
        ///     diagonal: the shield's crater with its lake, the coasts of a shield and a forested island on both sides, and the
        ///     guyot's top and edge. Off are the floor pools, the cave dressing and the ores, which look only inside the chunk. The
        ///     terrain is compared everywhere, the voxels from two columns inside: the steep rules' footprint shrinks at a chunk's edge (AD-34).
        /// </summary>
        [Test]
        [Timeout(600000)]
        public void Islands_AreTheSameFromOverlappingChunks([Values(IslandShapes.Shield, IslandShapes.Forested, IslandShapes.Guyot)] byte age){
            (uint seed, Feature f) = age == IslandShapes.Shield ? FlowShields().First() : FirstOfAge(age);
            WorldGenConfig cfg = _configs[seed];
            cfg.Caves.FloorPools = false;
            cfg.Caves.Dressing = false;
            using NativeArray<OreRuleDef> noOres = new(0, Allocator.Persistent);
            cfg.Caves.Ores = noOres;
            List<string> differ = new();
            float2 along = (float2)f.Dir * f.ShapeRadius, across = new float2(-f.Dir.y, f.Dir.x) * f.ShapeRadius;
            List<(string, float2)> places = new(){ ("middle", 0f), ("edge along the chain", along), ("edge across", across), ("edge across, far side", -across) };
            if (age == IslandShapes.Shield){
                float2 way = IslandShapes.FlowDirection(f);
                places.Add(("open lava of the flow", way * (f.Crater + IslandShapes.PitBand + IslandShapes.FlowLava(f) / 2f)));
                places.Add(("flow at the coast", way * f.ShapeRadius));
            }

            int2[] shifts ={ new(16, 0), new(-16, 0), new(0, 16), new(0, -16), new(16, 16) };
            int2 Origin(float2 offset) => ((int2)math.round((float2)f.Centre + offset) & ~3) - N / 2;
            using ProbeMap chunks = Probes.Map(_graph, cfg, places.SelectMany(p => shifts.Prepend(int2.zero).Select(shift => Origin(p.Item2) + shift)));
            foreach ((string what, float2 offset) in places){
                int2 at = Origin(offset);
                DensityProbeResult a = chunks[at];
                foreach (int2 shift in shifts){
                    DensityProbeResult b = chunks[at + shift];
                    int2 from = math.max(0, shift), to = math.min(N, N + shift);
                    for (int x = from.x; x < to.x; x++)
                    for (int z = from.y; z < to.y; z++)
                    for (int y = 0; y < H; y++){
                        int ca = x * N + z, cb = (x - shift.x) * N + z - shift.y;
                        if (y == 0 && Probes.SameSolid(a, ca, b, cb) && Probes.SameVoxels(a, ca, b, cb)) break;
                        int ia = (x * N + z) * H + y, ib = ((x - shift.x) * N + z - shift.y) * H + y;
                        if (a.Solid[ia] == b.Solid[ib] && (a.Voxels[ia] == b.Voxels[ib] || x < from.x + 2 || z < from.y + 2 || x >= to.x - 2 || z >= to.y - 2)) continue;
                        differ.Add($"seed {seed} {Name(f)}, {what}, shift {shift}: ({at.x + x}, {y}, {at.y + z}) class {a.Solid[ia]} {_ids.Name(a.Voxels[ia])} from {at}, " +
                                   $"class {b.Solid[ib]} {_ids.Name(b.Voxels[ib])} from {at + shift}");
                    }
                }
            }

            Assert.IsEmpty(differ, $"{differ.Count} voxels differ, first {differ.FirstOrDefault()}");
        }

        /// <summary>
        ///     A chain whose middle island has no deep ocean round it goes whole (DEC-873): on the five squares the hot-spot
        ///     candidates that pass the row's ocean condition but fail the clearance ring list no island at their centre, and
        ///     no listed island names one of them as its parent; some such candidates exist, so the drop is exercised.
        /// </summary>
        [Test]
        public void Chains_WithAFailingMiddleIsland_AreDroppedWhole(){
            int failing = 0, candidates = 0;
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = _configs[seed];
                FeatureTypeDef t = cfg.Features.Types[_hotspot];
                FeatureList.CellRange(new int2(-Half), new int2(Half - 1), 0, t.CellSize, out int2 first, out int2 last);
                List<int2> centres = new();
                for (int gz = first.y; gz <= last.y; gz++)
                for (int gx = first.x; gx <= last.x; gx++)
                    if (FeatureList.Candidate(t, seed, gx, gz, out int2 c, out _, out _) && Inside(c))
                        centres.Add(c);
                float[] cu = UnliftedC(seed, centres);
                float[] rings = UnliftedC(seed, centres.SelectMany(c => Enumerable.Range(0, IslandShapes.ClearPoints).Select(k => IslandShapes.ClearPoint(c, k))));
                Feature[] list = _lists[seed];
                HashSet<int2> parents = new(list.Where(f => f.Type == _hotspot && f.IsMember).Select(f => list[f.Parent].Centre));
                for (int i = 0; i < centres.Count; i++){
                    if (!(cu[i] < IslandShapes.MemberOcean)) continue;
                    candidates++;
                    bool clear = true;
                    for (int k = 0; k < IslandShapes.ClearPoints; k++) clear &= rings[i * IslandShapes.ClearPoints + k] < IslandShapes.ClearOcean;
                    if (clear) continue;
                    failing++;
                    int2 centre = centres[i];
                    Assert.IsFalse(list.Any(f => f.Type == _hotspot && !f.IsMember && f.Centre.Equals(centre)), $"seed {seed}: the middle island at {centre} fails its ring but is listed");
                    Assert.IsFalse(parents.Contains(centre), $"seed {seed}: an island keeps the dropped middle island at {centre} as its parent");
                }
            }

            TestContext.WriteLine($"{candidates} hot-spot candidates in deep ocean on the five squares, {failing} with a failing ring (dropped whole)");
            Assert.Greater(failing, 0, "some middle island fails its ring, so the drop is exercised");
        }

        /// <summary>
        ///     A chain is one list (AD-133): a chunk at the far end of a chain lists the parent and every island of it, members
        ///     after the parent, and the chunk's list is part of the list of a rectangle round it.
        /// </summary>
        [Test]
        public void ChainList_IsTheSameInChunksAndRectangles(){
            (uint seed, (Feature parent, Feature[] islands) chain) = BiomeWorldReport.Seeds.SelectMany(s => Chains(s).Select(c => (s, c))).OrderByDescending(p => p.c.islands.Length).First();
            WorldGenConfig cfg = _configs[seed];
            Feature far = chain.islands.OrderByDescending(f => math.lengthsq((float2)(f.Centre - chain.parent.Centre))).First();
            HashSet<Feature> rect = new(FeatureList.Find(_graph, cfg, far.Centre - 3000, far.Centre + 3000));
            foreach (int2 n in new[]{ int2.zero, new int2(1, 0), new int2(0, -1) }){
                int2 origin = Origin(far.Centre) + n * N;
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
                Feature[] listed = p.Features.GetSubArray(0, p.FeatureCount).ToArray();
                HashSet<Feature> set = new(listed);
                foreach (Feature f in chain.islands) Assert.IsTrue(set.Contains(f), $"chunk {origin} misses the {Name(f)}");
                for (int i = 0; i < listed.Length; i++){
                    Assert.IsTrue(rect.Contains(listed[i]), $"chunk {origin}: {listed[i].Centre} is not in the rectangle's list");
                    if (listed[i].IsMember) Assert.That((int)listed[i].Parent, Is.InRange(0, i - 1), $"chunk {origin}: a member before its parent");
                }
            }
        }

        /// <summary>
        ///     The validator's bound of a chunk's list (<see cref="FeatureRules.WorstChunkList" />) holds on the real lists:
        ///     on every chunk of the five 32 km squares the fields of each row (the features a chunk lists by their own
        ///     centre, within the row's own list margin of the chunk) stay within <see cref="FeatureList.ChunkListed" />, the
        ///     entries of a row's fields with all their members (volcano cones and fields, the fields' parts, a chain's
        ///     islands, counted with their root) within that times <see cref="FeatureRules.Listed" />, and the whole list
        ///     within the worst case. The counts come from the squares' lists; on the fullest chunks and the fullest chunk of
        ///     each row a chunk's own list confirms them. Prints the measured maxima.
        /// </summary>
        [Test]
        [Timeout(600000)]
        public void ChunkLists_StayWithinTheValidatorsBound_OnFiveSeeds(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            int worst = FeatureRules.WorstChunkList(shipped.Features);
            const int side = 2 * Half / N, lo = -Half / N;
            int rows = _configs[BiomeWorldReport.Seeds[0]].Features.Count;
            Assert.AreEqual(shipped.Features.Count, rows, "one config row per settings row");
            int[] fieldMax = new int[rows], entryMax = new int[rows];
            int totalMax = 0;
            StringBuilder confirmed = new();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = _configs[seed];
                Feature[] list = _lists[seed];
                // Every entry's root (the feature listed by its own centre) and the entries each root brings.
                int[] family = new int[list.Length];
                for (int i = 0; i < list.Length; i++){
                    int root = i;
                    while (list[root].IsMember) root = list[root].Parent;
                    family[root]++;
                }

                byte[] fields = new byte[rows * side * side];
                short[] entries = new short[rows * side * side];
                for (int i = 0; i < list.Length; i++){
                    if (list[i].IsMember) continue;
                    Feature f = list[i];
                    int m = cfg.Features.Types[f.Type].ListMargin;
                    // Chunk origin o lists f when o − m ≤ centre ≤ o + 31 + m on both axes.
                    int x0 = math.max(lo, (int)math.ceil((f.Centre.x - m - (N - 1)) / (float)N)), x1 = math.min(lo + side - 1, (int)math.floor((f.Centre.x + m) / (float)N));
                    int z0 = math.max(lo, (int)math.ceil((f.Centre.y - m - (N - 1)) / (float)N)), z1 = math.min(lo + side - 1, (int)math.floor((f.Centre.y + m) / (float)N));
                    for (int cz = z0; cz <= z1; cz++)
                    for (int cx = x0; cx <= x1; cx++){
                        int k = (f.Type * side + cz - lo) * side + cx - lo;
                        fields[k]++;
                        entries[k] += (short)family[i];
                    }
                }

                int bestTotal = -1;
                int2 bestChunk = default;
                int2[] rowChunk = new int2[rows];
                int[] rowBest = new int[rows];
                for (int c = 0; c < side * side; c++){
                    int total = 0;
                    for (int t = 0; t < rows; t++){
                        int k = t * side * side + c;
                        total += entries[k];
                        fieldMax[t] = math.max(fieldMax[t], fields[k]);
                        entryMax[t] = math.max(entryMax[t], entries[k]);
                        if (entries[k] > rowBest[t]){
                            rowBest[t] = entries[k];
                            rowChunk[t] = new int2(c % side + lo, c / side + lo);
                        }
                    }

                    totalMax = math.max(totalMax, total);
                    if (total > bestTotal){
                        bestTotal = total;
                        bestChunk = new int2(c % side + lo, c / side + lo);
                    }
                }

                // A chunk's own list confirms the counts on the fullest chunk and the fullest chunk of each row.
                foreach (int2 chunk in rowChunk.Where((_, t) => rowBest[t] > 0).Append(bestChunk).Distinct()){
                    int2 o = chunk * N;
                    Feature[] own = FeatureList.Find(_graph, cfg, o, o + N - 1);
                    int expected = 0, doline = cfg.Features.TypeIndex("doline");
                    // A doline moves after it is listed, so near the margin its final place does not tell which chunks list it.
                    if (doline >= 0) own = own.Where(f => f.Type != doline).ToArray();
                    for (int t = 0; t < rows; t++)
                        if (t != doline)
                            expected += entries[(t * side + chunk.y - lo) * side + chunk.x - lo];
                    Assert.AreEqual(expected, own.Length, $"seed {seed} chunk {chunk}: the chunk's own list");
                    confirmed.Append($"{seed}:{chunk}={own.Length} ");
                }
            }

            StringBuilder s = new();
            for (int t = 0; t < rows; t++){
                FeatureType row = shipped.Features[t];
                int bound = FeatureRules.ChunkListed(row) / FeatureRules.Listed((byte)row.Shape);
                s.AppendLine($"{row.Name}: fields {fieldMax[t]} of {bound}, entries {entryMax[t]} of {FeatureRules.ChunkListed(row)}");
                Assert.LessOrEqual(fieldMax[t], bound, $"{row.Name}: fields per chunk");
                Assert.LessOrEqual(entryMax[t], FeatureRules.ChunkListed(row), $"{row.Name}: entries per chunk");
            }

            s.AppendLine($"whole list {totalMax} of the bound {worst} (capacity {FeatureList.ChunkCapacity}); confirmed {confirmed}");
            TestContext.WriteLine(s.ToString());
            Assert.LessOrEqual(totalMax, worst, s.ToString());
        }

        /// <summary>
        ///     The islands take a land biome by their own climate (DEC-537): the lift stops at the coast band, so no dry island
        ///     column lands in a biome whose boxes all start past it (Mountain, Badlands, the cloud forest), whatever the sea's depth.
        /// </summary>
        [Test]
        public void Islands_TakeAClimateBiome(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            HashSet<int> inland = new();
            for (int b = 0; b < shipped.Biomes.Count; b++){
                var boxes = shipped.Biomes.Biomes[b].Boxes;
                if (boxes.Count > 0 && boxes.All(x => x.ContinentalnessRange.x > IslandShapes.LiftTarget)) inland.Add(b);
            }

            Assert.IsNotEmpty(inland, "no biome starts past the coast band");
            int dry = 0;
            Dictionary<string, int> wrong = new();
            foreach (uint seed in BiomeWorldReport.Seeds)
            foreach (Feature f in Chains(seed).SelectMany(c => c.islands).Where(f => f.Variant != IslandShapes.Guyot).Take(3)){
                using Block block = new(_graph, _configs[seed], Star(f.Centre, f.ShapeRadius));
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks)
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int c = x * N + z;
                        if (chunk.Value.Heightmap[c] < Sea || math.distance(chunk.Key + new float2(x, z), f.Centre) > .9f * f.ShapeRadius) continue;
                        dry++;
                        byte b = chunk.Value.Biomes[c];
                        if (!inland.Contains(b)) continue;
                        string key = $"{seed} {f.Centre} {shipped.Biomes.Biomes[b].name}";
                        wrong[key] = wrong.TryGetValue(key, out int n) ? n + 1 : 1;
                    }
            }

            TestContext.WriteLine($"{dry} dry island columns checked");
            Assert.Greater(dry, 0, "no dry island column");
            Assert.IsEmpty(wrong, string.Join("; ", wrong.Select(p => $"{p.Key}: {p.Value}")));
        }

        /// <summary>
        ///     The islands' own climate (DEC-537 as slimmed): in a warm sea (the unlifted temperature over 0.1 at the centre)
        ///     the dry island columns are jungle with palms, in a cold sea (under −0.1) taiga with few trees (at most a quarter
        ///     of the warm islands' trunks per column) and no palm; never desert or plains on an island in either.
        /// </summary>
        [Test]
        public void Islands_AreTropicalOrIcelandic(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            int Biome(string name){
                for (int b = 0; b < shipped.Biomes.Count; b++)
                    if (shipped.Biomes.Biomes[b] && shipped.Biomes.Biomes[b].name == name) return b;
                Assert.Fail($"no {name} biome");
                return -1;
            }

            int jungle = Biome("Jungle"), taiga = Biome("Taiga");
            int[] warm = new int[2], cold = new int[2], palms = new int[2], logs = new int[2];
            Dictionary<ushort, bool> isPalm = new(), isLog = new();
            Dictionary<string, int> other = new();
            foreach (uint seed in BiomeWorldReport.Seeds){
                Feature[] over = Chains(seed).SelectMany(c => c.islands).Where(f => f.Variant != IslandShapes.Guyot).ToArray();
                // The placement reads the climate with the feature rows neutral: the sea's own temperature.
                float[] t = GraphEvaluator.SamplePoints(_graph, seed, over.Select(f => GraphPoints.Snap(f.Centre)).ToArray(), new[]{ GraphOutputs.Temperature }, out _);
                for (int k = 0; k < over.Length && k < 6; k++){
                    if (math.abs(t[k]) < .1f) continue;
                    bool hot = t[k] > 0f;
                    Feature f = over[k];
                    using Block block = new(_graph, _configs[seed], Star(f.Centre, f.ShapeRadius));
                    foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks)
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            int c = x * N + z;
                            if (chunk.Value.Heightmap[c] < Sea + 2 || math.distance(chunk.Key + new float2(x, z), f.Centre) > .7f * f.ShapeRadius) continue;
                            for (int y = chunk.Value.Heightmap[c] + 1; y < math.min(H, chunk.Value.Heightmap[c] + 4); y++){
                                ushort v = chunk.Value.Voxels[c * H + y];
                                if (!isPalm.TryGetValue(v, out bool palm)) isPalm[v] = palm = _ids.Name(v) == "std:LogPalm";
                                if (palm) palms[hot ? 0 : 1]++;
                                if (!isLog.TryGetValue(v, out bool log)) isLog[v] = log = _ids.Name(v).StartsWith("std:Log");
                                if (log) logs[hot ? 0 : 1]++;
                            }

                            byte b = chunk.Value.Biomes[c];
                            int[] tally = hot ? warm : cold;
                            if (b == (hot ? jungle : taiga)) tally[0]++;
                            else{
                                tally[1]++;
                                string key = $"{(hot ? "warm" : "cold")} {(b < shipped.Biomes.Count ? shipped.Biomes.Biomes[b].name : b.ToString())}";
                                other[key] = other.TryGetValue(key, out int n) ? n + 1 : 1;
                            }
                        }
                }
            }

            TestContext.WriteLine($"warm: {warm[0]} jungle, {warm[1]} other, {logs[0]} trunk voxels ({palms[0]} palm); cold: {cold[0]} taiga, {cold[1]} other, " +
                                  $"{logs[1]} trunk voxels ({palms[1]} palm); " +
                                  string.Join(", ", other.Select(p => $"{p.Key} {p.Value}")));
            Assert.Greater(warm[0] + cold[0], 0, "no island column in a warm or cold sea");
            Assert.GreaterOrEqual(warm[0], 4 * warm[1], "the warm islands are jungle");
            Assert.GreaterOrEqual(cold[0], 4 * cold[1], "the cold islands are taiga");
            if (warm[0] > 0 && cold[0] > 0)
                Assert.LessOrEqual(logs[1] / (float)(cold[0] + cold[1]), .25f * logs[0] / (warm[0] + warm[1]), "the cold islands keep few trees");
            // The palms stand only where the settings wire a palm set.
            if (warm[0] > 0 && _configs[BiomeWorldReport.Seeds[0]].FloraPalm > 0) Assert.Greater(palms[0], 0, "palms on the warm islands");
            Assert.AreEqual(0, palms[1], "no palm on a cold island");
            foreach (string name in new[]{ "Desert", "Plains" })
                Assert.IsFalse(other.Keys.Any(k => k.EndsWith(" " + name)), $"{name} on an island: {string.Join(", ", other.Keys)}");
        }

        /// <summary>`locate shield_island` and its kin find an island of that age (members too) on the five seeds.</summary>
        [Test]
        public void Locate_FindsEachAge(){
            for (int age = 0; age < Engine.Scripts.World.WorldLocator.IslandAgeTargets.Length; age++){
                int found = 0;
                foreach (uint seed in BiomeWorldReport.Seeds){
                    if (!FeatureList.FindNearest(_graph, _configs[seed], _hotspot, int2.zero, 20000, out Feature f, age, false, -1, true)) continue;
                    Assert.AreEqual(age, f.Variant, $"seed {seed}");
                    found++;
                }

                TestContext.WriteLine($"{Engine.Scripts.World.WorldLocator.IslandAgeTargets[age]}: {found} of 5 seeds within 20 km");
                Assert.Greater(found, 0, $"{Engine.Scripts.World.WorldLocator.IslandAgeTargets[age]} on the five seeds");
            }
        }

        /// <summary>
        ///     The island report (§10.18, the tuning tool): per seed in the 32 km square the chains (islands per age) per
        ///     100 km², and the hard biomes of the dry island columns along eight lines
        ///     per island; the spots for the tour. Writes Temp/island-spots.txt and the game seed's tour Temp/island-tour.json.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void IslandReport_FiveSeeds(){
            CultureInfo inv = CultureInfo.InvariantCulture;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            double area = 2.0 * Half / 1000 * (2.0 * Half / 1000) / 100;
            StringBuilder s = new(), spots = new();
            s.AppendLine("Island report (32 km square per seed)");
            Dictionary<string, int> biomes = new(), beach = new();
            List<int>[] radii ={ new(), new(), new() };
            int warm = 0, temperate = 0, cold = 0;
            foreach (uint seed in BiomeWorldReport.Seeds){
                List<(Feature parent, Feature[] islands)> chains = Chains(seed);
                foreach (Feature f in chains.SelectMany(c => c.islands)) radii[f.Variant].Add(f.ShapeRadius);
                if (chains.Count > 0)
                    foreach (float t in GraphEvaluator.SamplePoints(_graph, seed, chains.Select(c => GraphPoints.Snap(c.parent.Centre)).ToArray(), new[]{ GraphOutputs.Temperature }, out _)){
                        if (t > .1f) warm++;
                        else if (t < -.1f) cold++;
                        else temperate++;
                    }

                int[] ages = new int[3];
                foreach (Feature f in chains.SelectMany(c => c.islands)) ages[f.Variant]++;
                s.AppendLine(string.Format(inv, "seed {0}: {1} chains ({2:0.00} per 100 km²), islands {3}",
                    seed, chains.Count, chains.Count / area, string.Join(", ", Enumerable.Range(0, 3).Select(a => $"{AgeName((byte)a)} {ages[a]}"))));
                IEnumerable<Feature> all = chains.SelectMany(c => c.islands);
                foreach (Feature f in all.OrderBy(f => math.lengthsq((float2)f.Centre)))
                    spots.AppendLine(string.Format(inv, "{0} {1} {2} {3} R {4} top {5:0} lift {6:0.000}", seed, f.Centre.x, f.Centre.y, Name(f), f.ShapeRadius, f.Top, f.Foot));

                // The biomes of the dry columns on two islands of each age above the water.
                foreach (Feature f in chains.SelectMany(c => c.islands).Where(f => f.Variant != IslandShapes.Guyot).Take(4)){
                    using Block block = new(_graph, _configs[seed], Star(f.Centre, f.ShapeRadius));
                    foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks)
                        for (int c = 0; c < N * N; c++){
                            int top = chunk.Value.Heightmap[c];
                            if (top < Sea) continue;
                            if (top <= Sea + 2){
                                string ground = $"{AgeName(f.Variant)}: {_ids.Name(chunk.Value.Voxels[c * H + top])}";
                                beach[ground] = beach.TryGetValue(ground, out int m) ? m + 1 : 1;
                            }

                            byte b = chunk.Value.Biomes[c];
                            string key = $"{AgeName(f.Variant)}: {(b < shipped.Biomes.Count ? shipped.Biomes.Biomes[b].name : b.ToString())}";
                            biomes[key] = biomes.TryGetValue(key, out int n) ? n + 1 : 1;
                        }
                }
            }

            s.AppendLine();
            for (int a = 0; a < 3; a++){
                List<int> r = radii[a].OrderBy(v => v).ToList();
                if (r.Count > 0) s.AppendLine($"{AgeName((byte)a)} radius: {r.Count} islands, min {r[0]}, p50 {r[r.Count / 2]}, max {r[^1]}");
            }

            s.AppendLine($"Chains by the sea's temperature at the shield: warm {warm}, temperate {temperate}, cold {cold}");
            s.AppendLine();
            s.AppendLine("Beach columns (dry, at most 2 over the sea's level) by their top voxel, share per age:");
            foreach (IGrouping<string, KeyValuePair<string, int>> age in beach.GroupBy(p => p.Key[..p.Key.IndexOf(':')])){
                double all = age.Sum(p => p.Value);
                foreach (KeyValuePair<string, int> p in age.OrderByDescending(p => p.Value)) s.AppendLine(string.Format(inv, "  {0}: {1} ({2:0.0} %)", p.Key, p.Value, 100 * p.Value / all));
            }

            s.AppendLine();
            s.AppendLine("Dry columns by biome (up to four islands per seed, eight lines each):");
            foreach (KeyValuePair<string, int> b in biomes.OrderBy(p => p.Key)) s.AppendLine($"  {b.Key}: {b.Value}");
            s.AppendLine();
            s.AppendLine("Spots (seed x z kind):");
            s.Append(spots);
            TestContext.WriteLine(s.ToString());
            Directory.CreateDirectory("Temp");
            File.WriteAllText("Temp/island-spots.txt", s.ToString());
            File.WriteAllText("Temp/island-tour.json", Tour(BiomeWorldReport.Seeds[0]));
        }

        /// <summary>
        ///     The chains among the <paramref name="count" /> islands nearest the origin on <paramref name="seed" /> (out to
        ///     48 km, as <c>locate</c> searches): each shield with the islands within the chain's reach of it, from the young
        ///     end, and the sea's own temperature at the shield.
        /// </summary>
        private List<(Feature shield, Feature[] islands, float sea)> NearChains(uint seed, int count){
            List<Feature> near = new();
            FeatureList.FindNearest(_graph, _configs[seed], _hotspot, int2.zero, 48000, count, near, -1, false, -1, true);
            Feature[] shields = near.Where(f => f.Variant == IslandShapes.Shield && f.ShapeRadius > 0).ToArray();
            float[] seas = GraphEvaluator.SamplePoints(_graph, seed, shields.Select(f => GraphPoints.Snap(f.Centre)).ToArray(), new[]{ GraphOutputs.Temperature }, out _);
            float reach = (IslandShapes.ChainMax - 1) * IslandShapes.ChainSpacingMax + 1f;
            return shields.Select((s, k) => (s, near.Where(f => f.ShapeRadius > 0 && math.distance(f.Centre, s.Centre) <= reach)
                .OrderBy(f => math.distance(f.Centre, s.Centre)).ToArray(), seas[k])).ToList();
        }

        /// <summary>The nearest chain in a warm sea, a cold open sea and a cold sea that freezes (DEC-869), as found.</summary>
        private List<(string name, Feature shield, Feature[] islands)> TourChains(uint seed){
            List<(string, Feature, Feature[])> picks = new();
            List<(Feature shield, Feature[] islands, float sea)> chains = NearChains(seed, 40);
            (string name, Func<float, bool> sea)[] kinds ={ ("warm", t => t > .1f), ("cold-open", t => t < -.1f && t > -.5f), ("cold-ice", t => t <= -.5f) };
            foreach ((string name, Func<float, bool> sea) in kinds){
                int k = chains.FindIndex(c => sea(c.sea));
                if (k >= 0) picks.Add((name, chains[k].shield, chains[k].islands));
            }

            return picks;
        }

        /// <summary>
        ///     A shot list (the game's shot runner) of the chains <see cref="TourChains" /> picks on <paramref name="seed" />,
        ///     the game's seed: per island an overview and a low view from the water at the coast, both from the side with
        ///     the deepest sea; the shield also from above and its crater from the rim; the guyot level from beside its top.
        /// </summary>
        private string Tour(uint seed){
            CultureInfo inv = CultureInfo.InvariantCulture;
            string Shot(string name, float x, float y, float z, float yaw, float pitch) =>
                string.Format(inv, "        {{ \"name\": \"{0}\", \"pos\": [{1:0}, {2:0}, {3:0}], \"yaw\": {4:0}, \"pitch\": {5:0} }}", name, x, y, z, yaw, pitch);

            List<(string name, Feature f)> picks = new();
            foreach ((string name, Feature _, Feature[] islands) in TourChains(seed))
                for (int k = 0; k < islands.Length; k++)
                    picks.Add(($"{name}-{k}-{AgeName(islands[k].Variant)}", islands[k]));

            StringBuilder s = new();
            s.Append(string.Format(inv, "{{\n  \"name\": \"islands\",\n  \"seed\": {0},\n  \"defaults\": {{ \"time\": 12.5 }},\n  \"spots\": [\n", seed));
            for (int k = 0; k < picks.Count; k++){
                (string name, Feature f) = picks[k];
                float x = f.Centre.x, z = f.Centre.y, r = f.ShapeRadius, top = math.max(IslandShapes.Sea, f.Top);
                // The overview and the coast shot look in from the side with the deepest sea, away from any nearby coast.
                float2[] dirs = Enumerable.Range(0, 8).Select(d => new float2(math.sin(d * math.PI / 4f), math.cos(d * math.PI / 4f))).ToArray();
                float[] depth = UnliftedC(seed, dirs.Select(d => f.Centre + (int2)math.round(d * (1.3f * r + 80f))));
                float2 from = dirs[Array.IndexOf(depth, depth.Min())];
                float yaw = math.degrees(math.atan2(-from.x, -from.y));
                List<string> shots = new();
                if (f.Variant == IslandShapes.Guyot){
                    // Level with the top from beside it, and down onto it from 10 over it.
                    float2 side = (float2)f.Centre + from * (r + 25f);
                    shots.Add(Shot("profile", side.x, f.Top + 4f, side.y, yaw, 3f));
                    shots.Add(Shot("top", x + from.x * .6f * r, f.Top + 10f, z + from.y * .6f * r, yaw, 35f));
                }
                else{
                    float2 over = (float2)f.Centre + from * (r + 60f), shore = (float2)f.Centre + from * (1.3f * r + 40f);
                    shots.Add(Shot("overview", over.x, top + 60f, over.y, yaw, 24f));
                    shots.Add(Shot("coast", shore.x, IslandShapes.Sea + 4f, shore.y, yaw, 2f));
                    if (f.Variant == IslandShapes.Shield){
                        float aboveY = math.min(top + .9f * r + 60f, 245f);
                        shots.Add(Shot("above", x, aboveY, z - .58f * (aboveY - top), 0f, 60f));
                        shots.Add(Shot("crater", x, f.Top + 12f, z - f.Crater - 12f, 0f, 40f));
                    }
                }

                s.Append(string.Format(inv, "    {{\n      \"name\": \"{0}\",\n      \"at\": [{1}, {2:0}, {3}],\n      \"shots\": [\n{4}\n      ]\n    }}{5}\n",
                    name, f.Centre.x, top, f.Centre.y, string.Join(",\n", shots), k + 1 < picks.Count ? "," : ""));
            }

            s.Append("  ]\n}\n");
            return s.ToString();
        }

        /// <summary>
        ///     The owner's sheet (§10.18): one island per age from the five seeds.
        ///     Per island a top view of the built heights (hill-shaded, contours every 5, water blue, lava orange) and an x-ray
        ///     cut along x through the centre over the list radius. Writes Temp/island-sheet/i&lt;k&gt;-top.png, i&lt;k&gt;-cut.png
        ///     and spots.txt.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void IslandSheet_Report(){
            const string dir = "Temp/island-sheet";
            Directory.CreateDirectory(dir);
            List<(uint seed, Feature f)> picked = new();
            for (byte age = 0; age <= IslandShapes.Guyot; age++)
                if (TryFirstOfAge(age, out uint seed, out Feature f))
                    picked.Add((seed, f));
            StringBuilder text = new();
            CultureInfo inv = CultureInfo.InvariantCulture;
            for (int k = 0; k < picked.Count; k++){
                (uint seed, Feature f) = picked[k];
                WorldGenConfig cfg = _configs[seed];
                int half = math.min(f.ShapeRadius + 60, 420);
                TopView(cfg, f, half, Path.Combine(dir, $"i{k}-top.png"));
                Cut(cfg, f, Path.Combine(dir, $"i{k}-cut.png"));
                text.AppendLine(string.Format(inv, "i{0}: seed {1} {2}: R {3}, list {4}, base {5:0}, top {6:0}, lift {7:0.000}, crater {8:0}, share {9:0.00}, depth {10:0}, " +
                                                   "activity {11}; top view +-{12}; goto {13} {14} {15}",
                    k, seed, Name(f), f.ShapeRadius, f.Radius, f.BaseY, f.Top, f.Foot, f.Crater, f.Notch, f.Depth, f.Activity, half, f.Centre.x, math.max(Sea, (int)f.Top) + 40,
                    f.Centre.y - f.ShapeRadius - 40));
            }

            // A map of each toured chain on the game's seed: the whole line, its count and its shrinking sizes.
            uint game = BiomeWorldReport.Seeds[0];
            foreach ((string name, Feature shield, Feature[] islands) in TourChains(game)){
                float2 lo = islands.Aggregate(new float2(float.MaxValue), (m, f) => math.min(m, (float2)f.Centre - f.ShapeRadius));
                float2 hi = islands.Aggregate(new float2(float.MinValue), (m, f) => math.max(m, (float2)f.Centre + f.ShapeRadius));
                int half = math.min((int)math.cmax(hi - lo) / 2 + 60, 900);
                Feature middle = shield;
                middle.Centre = (int2)math.round((lo + hi) / 2f);
                TopView(_configs[game], middle, half, Path.Combine(dir, $"chain-{name}-top.png"));
                text.AppendLine(string.Format(inv, "chain-{0}: seed {1}, {2} islands: {3}; top view +-{4} round {5}", name, game, islands.Length,
                    string.Join(", ", islands.Select(f => $"{AgeName(f.Variant)} R {f.ShapeRadius} top {f.Top:0} at {f.Centre}")), half, middle.Centre));
            }

            File.WriteAllText(Path.Combine(dir, "spots.txt"), text.ToString());
            TestContext.WriteLine(text.ToString());
        }

        private static readonly UnityEngine.Color32 Sky = new(150, 190, 235, 255), CaveAir = new(20, 20, 20, 255), WaterColour = new(40, 90, 220, 255),
            LavaColour = new(255, 110, 20, 255), IceColour = new(235, 245, 255, 255);

        /// <summary>A voxel's sheet colour: the fluids fixed, every other voxel a muted colour from its name.</summary>
        private UnityEngine.Color32 Colour(in WorldGenConfig cfg, ushort v){
            if (v == cfg.WaterVoxel) return WaterColour;
            if (v == cfg.Caves.LavaVoxel) return LavaColour;
            if (v == cfg.IceVoxel) return IceColour;
            uint h = 2166136261u;
            foreach (char c in _ids.Name(v) ?? "?") h = (h ^ c) * 16777619u;
            return new UnityEngine.Color32((byte)(70 + h % 120), (byte)(70 + (h >> 8) % 120), (byte)(60 + (h >> 16) % 110), 255);
        }

        private void TopView(in WorldGenConfig cfg, in Feature f, int half, string path){
            int side = 2 * half;
            int[] height = new int[side * side];
            UnityEngine.Color32[] fluid = new UnityEngine.Color32[side * side];
            int2 lo = f.Centre - half;
            for (int ox = Origin(lo).x; ox < lo.x + side; ox += N)
            for (int oz = Origin(lo).y; oz < lo.y + side; oz += N){
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, new int2(ox, oz));
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int i = ox + x - lo.x, j = oz + z - lo.y;
                    if (i < 0 || j < 0 || i >= side || j >= side) continue;
                    int c = x * N + z, top = p.Heightmap[c];
                    height[j * side + i] = top;
                    ushort above = top + 1 < H ? p.Voxels[c * H + top + 1] : (ushort)0;
                    if (above == cfg.WaterVoxel || above == cfg.Caves.LavaVoxel || above == cfg.IceVoxel){
                        // Deeper water darker: the sheet shows the lagoon and the reef front.
                        int y = top + 1;
                        while (y + 1 < H && p.Voxels[c * H + y + 1] != 0) y++;
                        UnityEngine.Color32 col = Colour(cfg, p.Voxels[c * H + y]);
                        if (above == cfg.WaterVoxel){
                            float shade = math.saturate(1f - (y - top) / 40f);
                            col = new UnityEngine.Color32((byte)(col.r + 120 * shade), (byte)(col.g + 120 * shade), (byte)math.min(255, col.b + 30 * shade), 255);
                        }

                        fluid[j * side + i] = col;
                    }
                }
            }

            UnityEngine.Color32[] px = new UnityEngine.Color32[side * side];
            for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++){
                int h = height[j * side + i];
                if (fluid[j * side + i].a != 0){
                    px[j * side + i] = fluid[j * side + i];
                    continue;
                }

                int w = height[j * side + math.max(i - 1, 0)], e = height[j * side + math.min(i + 1, side - 1)];
                int s = height[math.max(j - 1, 0) * side + i], n = height[math.min(j + 1, side - 1) * side + i];
                float shade = math.saturate(.6f + .08f * (w - e + s - n));
                bool contour = h / 5 != w / 5 || h / 5 != s / 5;
                byte g = (byte)(contour ? 60 : 90 + 150 * shade);
                px[j * side + i] = new UnityEngine.Color32(g, g, g, 255);
            }

            GeologyReport.WritePng(px, side, side, path);
        }

        private void Cut(in WorldGenConfig cfg, in Feature f, string path){
            int from = f.Centre.x - f.Radius, length = 2 * f.Radius, y0 = math.max(0, Sea - 100), y1 = math.min(H, Sea + 80);
            int rows = y1 - y0;
            UnityEngine.Color32[] px = new UnityEngine.Color32[length * rows];
            int oz = Origin(f.Centre).y, lz = f.Centre.y - oz;
            for (int ox = Origin(new int2(from, 0)).x; ox < from + length; ox += N){
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, new int2(ox, oz));
                for (int x = 0; x < N; x++){
                    int i = ox + x - from;
                    if (i < 0 || i >= length) continue;
                    int c = x * N + lz, top = p.Heightmap[c];
                    for (int y = y0; y < y1; y++){
                        ushort v = p.Voxels[c * H + y];
                        UnityEngine.Color32 col = v == 0 ? y <= top ? CaveAir : Sky : Colour(cfg, v);
                        // The feature's top (red, dotted, in the air).
                        if (y == (int)f.Top && v == 0 && (i & 3) == 0) col = new UnityEngine.Color32(200, 30, 30, 255);
                        px[(y - y0) * length + i] = col;
                    }
                }
            }

            GeologyReport.WritePng(px, length, rows, path);
        }
    }
}
