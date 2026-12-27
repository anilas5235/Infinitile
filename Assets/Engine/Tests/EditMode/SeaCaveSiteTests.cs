using System;
using System.Collections.Generic;
using System.IO;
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
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The shaped sea caves (§10.19) before they are carved, on the shipped world and the five report seeds: how often they
    ///     come, that every chunk works out the same voxels, and what their shapes keep to.
    /// </summary>
    [Category(TestAreas.Caves)]
    public class SeaCaveSiteTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>Half the side of the square searched per seed.</summary>
        private const int Half = 6144;

        private const double Km2 = 4.0 * Half * Half / 1e6;

        private CompiledNoiseGraph _graph;
        private FixtureVoxelIds _ids;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, SeaCaveSite[]> _sites = new();
        private SeaCaveWork _work;

        private static SeaCaveRules Rules(uint seed, int waterLevel = 127){
            return new SeaCaveRules{ Seed = seed, WaterLevel = waterLevel, SurfChance = 1f, LinkChance = .3f, HoleChance = .9f };
        }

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
                Assert.AreEqual(127, cfg.WaterLevel, "the shipped sea");
                _sites[seed] = SeaCaveFinder.Find(_graph, cfg, Rules(seed), -Half, Half - 1, out SeaCaveWork work).Where(s => math.all(s.At >= -Half) && math.all(s.At < Half))
                    .OrderBy(s => math.lengthsq(s.At)).ToArray();
                _work.Add(work);
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        private static string At(uint seed, in SeaCaveSite s){
            return $"seed {seed}, {SeaCaveFinder.Names[(int)s.Kind]} at {(int2)s.At}";
        }

        /// <summary>The nearest <paramref name="each" /> of every kind, and of the surf caves with a way inland, over the seeds.</summary>
        private IEnumerable<(uint seed, SeaCaveSite site)> Nearest(int each){
            Func<SeaCaveSite, bool>[] groups ={ s => s.Kind == SeaCaveKind.Surf && s.Link == 0, s => s.Link != 0, s => s.Kind == SeaCaveKind.BlueHole, s => s.Kind == SeaCaveKind.Grotto };
            foreach (Func<SeaCaveSite, bool> group in groups){
                (uint, SeaCaveSite)[] found = BiomeWorldReport.Seeds.SelectMany(seed => _sites[seed].Where(group).Select((s, i) => (i, seed, s))).OrderBy(x => x.i).Take(each)
                    .Select(x => (x.seed, x.s)).ToArray();
                Assert.AreEqual(each, found.Length, "the searched squares hold enough of every kind");
                foreach ((uint, SeaCaveSite) x in found) yield return x;
            }
        }

        // ---- Places ------------------------------------------------------------------------------------------------------

        [Test]
        public void Rates_AreThePickedOnes(){
            int surf = 0, links = 0, holes = 0, grottos = 0, orphans = 0;
            foreach (SeaCaveSite s in _sites.Values.SelectMany(x => x)){
                if (s.Kind == SeaCaveKind.BlueHole) holes++;
                else if (s.Kind == SeaCaveKind.Grotto) grottos++;
                else{
                    if (s.Room != 0) surf++;
                    else orphans++;
                    if (s.Link != 0) links++;
                }
            }

            double area = Km2 * _sites.Count;
            // 1.33 km of open sea shore on every km² of the world (measured with chords of nine points on 3020 km²).
            TestContext.WriteLine($"{area:F0} km²: {surf} surf caves (one per {1.33 * area / math.max(1, surf):F1} km of sea shore), {links} ways inland, {orphans} without their room, {holes} blue holes, {grottos} grottos");
            TestContext.WriteLine($"cells {_work.Cells}, crossings {_work.Crossings}, near {_work.Near}, sites {_work.Sites}, calls {_work.Calls}, points {_work.Points}; given up: volcano {_work.Volcano}, highlight {_work.Highlight}, in large caves {_work.Hollow}; room points in caves {_work.Open}");
            Assert.That(1.33 * area / surf, Is.InRange(4.5, 8.0), "km of sea shore per surf cave");
            Assert.That(links / (double)surf, Is.InRange(.15, .4), "surf caves with a way inland");
            Assert.That((holes + grottos) / area, Is.InRange(.04, .14), "holes and grottos per km² of the world");
            Assert.Greater(holes, 0);
            Assert.Greater(grottos, 0);
            Assert.AreEqual(0, _work.Overflow, "sites past the end of the list");
        }

        /// <summary>The caves in the sea floor: about one on every 2 km² of all sea, and none far from a coast.</summary>
        [Test]
        public unsafe void FloorCaves_LieNearACoast(){
            int regions = 0, wet = 0, valid = 0, kept = 0, far = 0;
            const int half = 16;
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = _configs[seed];
                float chance = cfg.Caves.SeaCaveChance;
                for (int rx = -half; rx < half; rx++)
                for (int rz = -half; rz < half; rz++){
                    regions++;
                    cfg.Caves.SeaCaveChance = 1f;
                    Assert.IsTrue(SeaCavePath.Candidate(new int2(rx, rz), seed, cfg.Caves, out SeaCavePath.Cave cave));
                    float[] at = GraphEvaluator.SamplePoints(_graph, seed, new[]{ cave.Column(0) }, new[]{ GraphOutputs.PreliminarySurface }, out _);
                    if (at[0] < 127f) wet++;
                    cfg.Caves.SeaCaveChance = chance;
                    if (!SeaCavePath.Candidate(new int2(rx, rz), seed, cfg.Caves, out cave)) continue;
                    int2[] nodes = new int2[cave.Count];
                    for (int i = 0; i < nodes.Length; i++) nodes[i] = cave.Column(i);
                    float[] surfaces = GraphEvaluator.SamplePoints(_graph, seed, nodes, new[]{ GraphOutputs.PreliminarySurface }, out _);
                    fixed (float* s = surfaces)
                        if (!SeaCavePath.Valid(cave, s, 127, cfg.Caves))
                            continue;
                    valid++;
                    List<LocatedColumn> places = new();
                    int2 entrance = (int2)math.floor(new float2(cave.X[0], cave.Z[0]));
                    if (!SeaCavePath.Find(_graph, cfg, entrance, 1, places, 1)) continue;
                    kept++;
                    bool land = false;
                    for (int d = 0; d < 32 && !land; d++)
                    for (int r = 16; r <= 260 && !land; r += 16){
                        int2 p = GraphPoints.Snap(entrance + r * SeaCaveSites.Direction(d / 32f));
                        land = GraphEvaluator.SamplePoints(_graph, seed, new[]{ p }, new[]{ GraphOutputs.PreliminarySurface }, out _)[0] >= 127f;
                    }

                    if (!land) far++;
                }
            }

            double sea = regions * (SeaCavePath.Region / 1000.0) * (SeaCavePath.Region / 1000.0) * wet / regions;
            TestContext.WriteLine($"{sea:F0} km² of sea: {valid} candidates fit ({sea / math.max(1, valid):F2} km² each), {kept} lie near a coast ({sea / math.max(1, kept):F2} km² each)");
            Assert.AreEqual(0, far, "caves without land within 260 blocks");
            Assert.That(sea / kept, Is.InRange(1.6, 2.6), "km² of sea per cave");
        }

        /// <summary>
        ///     Every chunk with its own feature list works out the same voxels as the search of the whole square: over the
        ///     full length of a cave, and with a highlight or a cinder cone laid over its mouth, which the chunks at its far end do not list.
        /// </summary>
        [Test]
        public void EveryChunk_HasTheSameVoxels([Values("as it is", "highlight at the mouth", "volcano at the back")] string beside){
            int compared = 0, voxels = 0, dropped = 0;
            foreach ((uint seed, SeaCaveSite site) in Nearest(beside == "as it is" ? 5 : 3)){
                if (beside == "volcano at the back" && site.Kind != SeaCaveKind.Surf) continue;
                WorldGenConfig cfg = _configs[seed];
                SeaCaveShapes.Space whole = SeaCaveShapes.Space.Of(site);
                whole.Bounds(out int2 lo, out int2 hi);
                Feature[] extra = Extra(cfg, site, beside);
                // The truth: one search over the whole cave with every feature in reach.
                int2 first = (int2)math.floor((float2)lo / N) * N, last = (int2)math.floor((float2)hi / N) * N;
                Feature[] all = FeatureList.Find(_graph, cfg, first, last + N - 1).Concat(extra).ToArray();
                SeaCaveSite[] truth = SeaCaveFinder.Find(_graph, cfg, Rules(seed), new[]{ new int4(first, last + N - 1) }, new[]{ all }, 64, out SeaCaveWork work)[0];
                dropped += (int)(work.Highlight + work.Volcano);
                SeaCaveShapes.Space[] whole2 = truth.Select(s => SeaCaveShapes.Space.Of(s)).ToArray();
                for (int cx = first.x; cx <= last.x; cx += N)
                for (int cz = first.y; cz <= last.y; cz += N){
                    int2 chunk = new(cx, cz);
                    Feature[] own = FeatureList.Find(_graph, cfg, chunk, chunk + N - 1).Concat(extra.Where(f => Lists(cfg, chunk, f))).ToArray();
                    SeaCaveSite[] sites = SeaCaveFinder.Find(_graph, cfg, Rules(seed), new[]{ new int4(chunk - SeaCaveSites.Margin, chunk + N - 1 + SeaCaveSites.Margin) }, new[]{ own },
                        SeaCaveSites.Capacity, out SeaCaveWork w)[0];
                    Assert.AreEqual(0, w.Overflow);
                    SeaCaveShapes.Space[] spaces = sites.Select(s => SeaCaveShapes.Space.Of(s)).ToArray();
                    for (int x = cx; x < cx + N; x += 3)
                    for (int z = cz; z < cz + N; z += 3)
                    for (int y = 56; y < 150; y += 2){
                        bool a = spaces.Any(s => SeaCaveShapes.Contains(s, x, y, z, 140) || SeaCaveShapes.Contains(s, x, y, z, 118));
                        bool b = whole2.Any(s => SeaCaveShapes.Contains(s, x, y, z, 140) || SeaCaveShapes.Contains(s, x, y, z, 118));
                        if (a != b) Assert.Fail($"{At(seed, site)}, {beside}: chunk {chunk} has voxel ({x}, {y}, {z}) {a}, the whole search {b}");
                        if (a) voxels++;
                        compared++;
                    }
                }
            }

            TestContext.WriteLine($"{compared} voxels compared, {voxels} of them open, {dropped} rooms or sites given up");
            Assert.Greater(voxels, beside == "as it is" ? 1000 : 100, "the chunks hold sea caves");
            if (beside != "as it is") Assert.Greater(dropped, 0, "the feature laid beside the caves takes some of them");
        }

        /// <summary>A feature laid over one end of a cave: over a surf cave's mouth on the side away from its way inland, or at its far end.</summary>
        private static Feature[] Extra(in WorldGenConfig cfg, in SeaCaveSite site, string beside){
            if (beside == "as it is") return Array.Empty<Feature>();
            bool volcano = beside == "volcano at the back";
            int type = cfg.Features.TypeIndex(volcano ? "volcano" : "highlight");
            Assert.GreaterOrEqual(type, 0);
            FeatureTypeDef t = cfg.Features.Types[type];
            // The highlight just touches the mouth; the volcano just touches the end of the way inland.
            float along = volcano ? 60f + t.ShapeRadiusMax : -t.ShapeRadiusMax - 8f;
            return new[]{ new Feature{ Type = type, Centre = (int2)math.round(site.At + along * site.Dir), Radius = t.RadiusMax, ShapeRadius = t.ShapeRadiusMax, Hash = 7u, Parent = -1 } };
        }

        private static bool Lists(in WorldGenConfig cfg, int2 chunk, in Feature f){
            int margin = cfg.Features.Types[f.Type].ListMargin;
            return math.all(f.Centre >= chunk - margin) && math.all(f.Centre <= chunk + N - 1 + margin);
        }

        [Test]
        public void Lists_HoldEveryCaveOfAChunk(){
            SeaCaveRules rules = Rules(1337u);
            rules.HoleChance = 1f;
            WorldGenConfig cfg = _configs[1337u];
            // The chunks round the closest pairs of sites, and every place a chunk has in the cells.
            List<int4> boxes = new();
            foreach (SeaCaveSite s in _sites[1337u].Take(40))
                for (int k = 0; k < 9; k++){
                    int2 chunk = (int2)math.floor(s.At / N + new float2(k % 3 - 1, k / 3 - 1)) * N;
                    boxes.Add(new int4(chunk - SeaCaveSites.Margin, chunk + N - 1 + SeaCaveSites.Margin));
                }

            for (int x = -8; x < 8; x++)
            for (int z = -8; z < 8; z++)
                boxes.Add(new int4(new int2(x, z) * N - SeaCaveSites.Margin, new int2(x, z) * N + N - 1 + SeaCaveSites.Margin));
            SeaCaveSite[][] found = SeaCaveFinder.Find(_graph, cfg, rules, boxes.ToArray(), boxes.Select(_ => Array.Empty<Feature>()).ToArray(), SeaCaveSites.Capacity, out SeaCaveWork work);
            TestContext.WriteLine($"{boxes.Count} chunks, the fullest holds {found.Max(f => f.Length)} of {SeaCaveSites.Capacity}; per chunk {work.Cells / (float)boxes.Count:F2} cells, {work.Calls / (float)boxes.Count:F2} calls, {work.Points / (float)boxes.Count:F1} points");
            Assert.AreEqual(0, work.Overflow);
            Assert.Greater(found.Max(f => f.Length), 0);
            // One search of the whole square knows every cave; each chunk lists those with a part in its box.
            int2 low = int.MaxValue, high = int.MinValue;
            foreach (int4 b in boxes){
                low = math.min(low, b.xy);
                high = math.max(high, b.zw);
            }

            SeaCaveSite[] all = SeaCaveFinder.Find(_graph, cfg, rules, new[]{ new int4(low, high) }, new[]{ Array.Empty<Feature>() }, 4096, out SeaCaveWork whole)[0];
            Assert.AreEqual(0, whole.Overflow);
            for (int i = 0; i < boxes.Count; i++){
                int4 b = boxes[i];
                CollectionAssert.AreEquivalent(all.Where(s => {
                    SeaCaveShapes.Space.Of(s).Bounds(out int2 from, out int2 to);
                    return math.all(from <= b.zw) && math.all(to >= b.xy);
                }).Select(s => (s.Kind, (int2)s.At)), found[i].Select(s => (s.Kind, (int2)s.At)), $"box {b}");
            }

            // A list too short says so instead of leaving a cave out in silence.
            SeaCaveFinder.Find(_graph, cfg, rules, new[]{ new int4(-Half, -Half, Half, Half) }, new[]{ Array.Empty<Feature>() }, 2, out SeaCaveWork full);
            Assert.Greater(full.Overflow, 0);
        }

        /// <summary>A room gives way to a cave highlight, so every chunk that lists the room must list the highlight too, wherever round the room it lies.</summary>
        [Test]
        public void HighlightList_ReachesOverEveryRoom(){
            WorldGenConfig cfg = _configs[1337u];
            FeatureTypeDef t = cfg.Features.Types[cfg.Features.TypeIndex("highlight")];
            float gap = t.ShapeRadiusMax + SeaCaveShapes.HighlightGap, needed = 0f;
            foreach ((uint _, SeaCaveSite site) in Nearest(12)){
                if (site.Room == 0) continue;
                SeaCaveShapes.Space s = SeaCaveShapes.Space.Of(site);
                s.Bounds(out int2 lo, out int2 hi);
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.y; z <= hi.y; z++){
                    if (!s.At(x, z, out SeaCaveShapes.Column c) || !c.Room) continue;
                    for (int k = 0; k < 16; k++){
                        // The farthest centre in this direction that takes the room.
                        float2 d = SeaCaveSites.Direction(k / 16f);
                        float near = 0f, far = 400f;
                        while (far - near > .5f){
                            float at = .5f * (near + far);
                            if (s.Distance(new float2(x, z) + at * d, false) < gap) near = at;
                            else far = at;
                        }

                        needed = math.max(needed, SeaCaveSites.Margin + near * math.cmax(math.abs(d)));
                    }
                }
            }

            TestContext.WriteLine($"needed {needed:F0} blocks, listed {t.ListMargin}");
            Assert.Greater(needed, 100f);
            Assert.LessOrEqual(needed, t.ListMargin, "a chunk may keep a room that a highlight takes from its neighbour");
        }

        [Test]
        public void Search_KeepsToItsLimits(){
            WorldGenConfig cfg = _configs[1337u];
            foreach (int level in new[]{ -5, 8, 60, 117, 118, 200, 464, 465, 511 }){
                SeaCaveSite[] found = SeaCaveFinder.Find(_graph, cfg, Rules(1337u, level), -2048, 2048, out _);
                if (level is < 118 or > 464) Assert.IsEmpty(found, $"water level {level}");
                foreach (SeaCaveSite s in found) CheckShape(1337u, s, 7);
            }

            SeaCaveRules none = Rules(1337u);
            none.SurfChance = none.HoleChance = 0f;
            Assert.IsEmpty(SeaCaveFinder.Find(_graph, cfg, none, -Half, Half, out SeaCaveWork work));
            Assert.AreEqual(0, work.Cells);
        }

        /// <summary>Programs that write one value everywhere.</summary>
        private unsafe struct Flat : IGraphPrograms{
            public float Value;
            public ulong CodeHash => 0;
            public GraphTableSizes Sizes => default;

            public void Run(int program, in GraphCode code, float* registers, float* scratch, int lanes, uint seed, ref GraphWorkCounters counters){
                GraphProgram p = code.Programs[program];
                for (int o = 0; o < p.OutputCount; o++)
                for (int i = 0; i < lanes; i++)
                    registers[code.Slots[p.OutputStart + o].Register * GraphLimits.MaxLanes + i] = Value;
            }
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        [TestCase(127f)]
        public unsafe void Search_TakesNoGroundThatIsNone(float value){
            Assert.IsTrue(DensityTerrainGraph.TryCreate(_graph, out DensityTerrainGraph terrain, out string error), error);
            using NativeArray<float> registers = new(GraphInterpreter.RegisterFloats, Allocator.Temp), scratch = new(GraphInterpreter.ScratchFloats, Allocator.Temp);
            Assert.IsTrue(SeaCaveSites.Reader<Flat>.TryCreate(new Flat{ Value = value }, terrain, GraphCode.Of(terrain.Graph), 1u, (float*)registers.GetUnsafePtr(),
                (float*)scratch.GetUnsafePtr(), out SeaCaveSites.Reader<Flat> reader));
            SeaCaveSite* to = stackalloc SeaCaveSite[4];
            Assert.AreEqual(0, SeaCaveSites.Collect(ref reader, terrain, Rules(1u), default, -4096, 4096, to, 4));
            Assert.Greater(reader.Work.Calls, 100, "the search asked for the ground");
        }

        [Test]
        public void Locate_FindsTheNearestOfEachKind([Values] SeaCaveKind kind){
            List<LocatedColumn> places = new();
            WorldGenConfig cfg = _configs[1u];
            Assert.IsTrue(SeaCaveFinder.Locate(_graph, cfg, Rules(1u), kind, int2.zero, 2, places));
            SeaCaveSite[] own = _sites[1u].Where(s => s.Kind == kind && s.Room != 0).Take(2).ToArray();
            for (int i = 0; i < places.Count; i++){
                TestContext.WriteLine($"{SeaCaveFinder.Names[(int)kind]}: tp {places[i].At.x} {places[i].Top + 1} {places[i].At.y}");
                if (i >= own.Length) break;
                Assert.Less(math.distance(places[i].At, own[i].At), 32f, "in the order of their distance");
                if (kind != SeaCaveKind.Surf) continue;
                SeaCaveShapes.Space s = SeaCaveShapes.Space.Of(own[i]);
                Assert.IsTrue(s.At(places[i].At.x, places[i].At.y, out SeaCaveShapes.Column c));
                Assert.IsTrue(!s.TakesRoom(c, places[i].Top) && s.TakesRoom(c, places[i].Top + 1) && s.TakesRoom(c, places[i].Top + 2), "a visitor stands on the beach");
                Assert.GreaterOrEqual(places[i].Top, 126, "on dry ground");
            }
        }

        /// <summary>A kind without a chance is not searched for, and a radius under the search's first square holds.</summary>
        [Test]
        public void Locate_KeepsToChanceAndRadius([Values] SeaCaveKind kind){
            WorldGenConfig cfg = _configs[1u];
            List<LocatedColumn> places = new();
            SeaCaveRules none = Rules(1u);
            if (kind == SeaCaveKind.Surf) none.SurfChance = 0f;
            else none.HoleChance = 0f;
            Assert.IsFalse(SeaCaveFinder.Locate(_graph, cfg, none, kind, int2.zero, 1, places));
            SeaCaveSite nearest = _sites[1u].First(s => s.Kind == kind && s.Room != 0);
            Assert.IsFalse(SeaCaveFinder.Locate(_graph, cfg, Rules(1u), kind, (int2)nearest.At + 300, 1, places, 64) && math.distance(places[0].At, nearest.At) < 64f);
            places.Clear();
            Assert.IsTrue(SeaCaveFinder.Locate(_graph, cfg, Rules(1u), kind, (int2)nearest.At, 1, places, 64));
            Assert.AreEqual(1, places.Count);
        }

        /// <summary>
        ///     <c>locate</c> passes a cave by when another feature's shape holds its middle or the visitor's place. No cave of the
        ///     five seeds has one there, so a volcano is laid over real caves by hand.
        /// </summary>
        [Test]
        public unsafe void Locate_PassesCavesAnotherFeatureTakes([Values] SeaCaveKind kind){
            WorldGenConfig cfg = _configs[1u];
            FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
            int volcano = cfg.Features.TypeIndex("volcano");
            SeaCaveSite s = _sites[1u].First(s => s.Kind == kind && s.Room != 0);
            int2 at = (int2)math.round(s.At), stand = SeaCaveShapes.Stand(s).xz;

            bool Taken(int2 centre, int radius){
                Feature[] near = FeatureList.Find(_graph, cfg, math.min(at, stand), math.max(at, stand));
                Feature over = new(){ Type = volcano, Centre = centre, ShapeRadius = radius };
                return SeaCaveFinder.Taken(near.Append(over).ToArray(), types, at, stand);
            }

            Assert.IsFalse(Taken(at + 400, 100), "a volcano far away");
            Assert.IsTrue(Taken(at, 1), "over the cave's middle");
            Assert.IsTrue(Taken(stand, 1), "over the visitor's place");
        }

        // ---- Shapes ------------------------------------------------------------------------------------------------------

        [Test]
        public void Shapes_KeepToTheirBoxesAndSizes(){
            foreach ((uint seed, SeaCaveSite site) in Nearest(12)) CheckShape(seed, site, 0);
        }

        /// <summary>
        ///     One shape on the ground of its own record: inside its box, in one piece from the sea to its back, as wide and high as it
        ///     should be, water only under the sea level and none under or beside own air below it.
        /// </summary>
        private void CheckShape(uint seed, in SeaCaveSite site, int light){
            string at = At(seed, site);
            SeaCaveShapes.Space s = SeaCaveShapes.Space.Of(site);
            s.Bounds(out int2 lo, out int2 hi);
            // The search asks from the line's own points, up to half a lattice step off the place.
            float reach = site.Kind != SeaCaveKind.Surf ? SeaCaveShapes.HoleReach : (site.Link != 0 ? SeaCaveShapes.SurfReach : SeaCaveShapes.RoomReach) - 2f;
            Assert.IsTrue(math.all(lo >= site.At - reach) && math.all(hi <= site.At + reach), $"{at}: box {lo} … {hi}");
            if (light != 0) return;
            int2 from = lo - 3, size = hi - lo + 7;
            int low = 50, rows = 170 - low;
            bool[] room = new bool[size.x * size.y * rows], link = new bool[room.Length];
            int count = 0;
            for (int x = 0; x < size.x; x++)
            for (int z = 0; z < size.y; z++){
                bool any = s.At(from.x + x, from.y + z, out SeaCaveShapes.Column c);
                for (int y = low; y < low + rows; y++){
                    int i = (x * size.y + z) * rows + y - low;
                    room[i] = any && s.TakesRoom(c, y);
                    link[i] = any && s.TakesLink(c, y, H);
                    if (!room[i] && !link[i]) continue;
                    count++;
                    if (x < 3 || z < 3 || x >= size.x - 3 || z >= size.y - 3) Assert.Fail($"{at}: a voxel outside the box");
                    if (y < s.Lowest || y > s.Highest || y < c.Low || y > c.High) Assert.Fail($"{at}: height {y} outside {c.Low} … {c.High} ({s.Lowest} … {s.Highest})");
                    if (site.Kind != SeaCaveKind.Surf && y >= s.Sea) Assert.Fail($"{at}: air over the sea in a hole");
                }
            }

            // One piece, the ways inland with it.
            bool[] first = site.Room != 0 ? room : link;
            int[] own = Enumerable.Range(0, first.Length).Where(i => first[i]).ToArray();
            Assert.Greater(own.Length, 0, at);
            int start = own[own.Length / 2];
            bool[] seen = new bool[room.Length];
            Stack<int> open = new();
            open.Push(start);
            seen[start] = true;
            int reached = 0;
            while (open.Count > 0){
                int i = open.Pop(), y = i % rows, z = i / rows % size.y, x = i / rows / size.y;
                reached++;
                for (int d = 0; d < 6; d++){
                    int3 q = new int3(x, y, z) + d switch{ 0 => new int3(1, 0, 0), 1 => new int3(-1, 0, 0), 2 => new int3(0, 1, 0), 3 => new int3(0, -1, 0), 4 => new int3(0, 0, 1), _ => new int3(0, 0, -1) };
                    if (math.any(q < 0) || q.x >= size.x || q.y >= rows || q.z >= size.y) continue;
                    int j = (q.x * size.y + q.z) * rows + q.y;
                    if (seen[j] || !room[j] && !link[j]) continue;
                    seen[j] = true;
                    open.Push(j);
                }
            }

            Assert.GreaterOrEqual(reached, count - math.max(6, count / 100), $"{at}: {count - reached} of {count} voxels in loose pieces");
            if (site.Kind != SeaCaveKind.Surf || site.Room == 0) return;
            // From the sea's surface to the beach, along the middle.
            float2 side = new(-s.Dir.y, s.Dir.x);
            float roofed = 0f;
            for (float t = 0f; t < s.Deep - 3f; t += 1f){
                int2 p = (int2)math.round(s.Place + t * s.Dir + s.Bend(t) * side);
                Assert.IsTrue(s.At(p.x, p.y, out SeaCaveShapes.Column c) && c.Room, $"{at}: closed {t} blocks in");
                int free = 0;
                for (int y = math.max((int)math.ceil(c.Floor), s.Sea); y <= c.High && s.TakesRoom(c, y); y++) free++;
                Assert.GreaterOrEqual(free, 2, $"{at}: {free} blocks of air {t} blocks in (floor {c.Floor:F1}, top {c.Top:F1})");
                if (!c.Sky) roofed++;
            }

            Assert.GreaterOrEqual(roofed, 5, $"{at}: {roofed} blocks under a roof of {s.Deep}");
            Assert.That(s.Deep, Is.InRange(9f, 30f), at);
            Assert.That(2f * s.Mouth, Is.InRange(5f, 10f), at);
            Assert.That(s.Bed, Is.InRange(s.Sea - 6f, s.Sea - 4f), at);
            Assert.Greater(s.Back, s.Sea, at);
            if (site.Link != 0) Assert.GreaterOrEqual(s.Dry, SeaCaveShapes.LinkDry, at);
        }

        /// <summary>
        ///     The rock test reads the cave density at the lattice's corners: it must say of every point what the finished
        ///     caves say, or the rooms lie in large caves unseen.
        /// </summary>
        [Test]
        public void RockTest_SaysWhatTheCavesSay(){
            int open = 0, points = 0, wrong = 0, rooms = 0;
            long told = 0;
            foreach (uint seed in BiomeWorldReport.Seeds){
                // The caves of the graph alone: tunnels and canyons take little of a room.
                WorldGenConfig cfg = _configs[seed];
                cfg.Caves.Canyons = cfg.Caves.Carver = false;
                cfg.Caves.WaterSkin = float2.zero;
                cfg.Caves.SurfCaveChance = 0f;
                foreach (SeaCaveSite site in _sites[seed].Where(s => s.Kind == SeaCaveKind.Surf && s.Room != 0).Take(12)){
                    SeaCaveShapes.Space space = SeaCaveShapes.Space.Of(site);
                    int2 at = (int2)site.At;
                    SeaCaveFinder.Find(_graph, _configs[seed], Rules(seed), new[]{ new int4(at, at) }, new[]{ Array.Empty<Feature>() }, 16, out SeaCaveWork work);
                    if (work.Sites + work.Hollow != 1) continue;
                    told += work.Open;
                    int mine = 0;
                    for (int i = 0; i < SeaCaveSites.HollowPoints; i++){
                        int3 p = SeaCaveSites.HollowPoint(space, i);
                        int2 chunk = (int2)math.floor((float2)p.xz / N) * N;
                        using DensityProbeResult g = DensityProbe.Run(_graph, cfg, chunk, DensityChunk.PassTerrain);
                        int column = (p.x - chunk.x) * N + p.z - chunk.y;
                        points++;
                        if (g.Solid[column * H + p.y] > 1) mine++;
                    }

                    open += mine;
                    rooms++;
                    if (mine != work.Open){
                        wrong++;
                        TestContext.WriteLine($"{At(seed, site)}: {work.Open} points in caves told, {mine} carved");
                    }
                }
            }

            TestContext.WriteLine($"{rooms} rooms, {points} points, {open} carved, {told} told, {wrong} rooms apart");
            Assert.Greater(open, 0, "some rooms touch a cave");
            Assert.AreEqual(0, wrong);
        }

        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        [Timeout(600000)]
        public void Shapes_Sheet_Report(){
            Directory.CreateDirectory("Temp/sea-caves");
            StringBuilder text = new();
            int k = 0;
            foreach ((uint seed, SeaCaveSite site) in Nearest(6)){
                SeaCaveShapes.Space s = SeaCaveShapes.Space.Of(site);
                text.AppendLine($"{k:00} {At(seed, site)}: deep {s.Deep:F0}, dry {s.Dry:F0}, sky {s.Open:F0}, mouth {2f * s.Mouth:F0}, bed {s.Bed:F0} to {s.Back:F0}, ground {site.Ground}; foot {s.Foot}, half {s.Half:F0}, rim {s.Rim:F0}");
                Draw(_configs[seed], s, $"Temp/sea-caves/{k++:00}.png");
            }

            File.WriteAllText("Temp/sea-caves/sheet.txt", text.ToString());
        }

        /// <summary>Long section, cross sections and plans of a cave in the finished ground round it: rock, sea, other caves' air, own water and own air.</summary>
        private void Draw(in WorldGenConfig cfg, in SeaCaveShapes.Space s, string path){
            s.Bounds(out int2 lo, out int2 hi);
            int2 first = (int2)math.floor((float2)lo / N) * N, chunks = ((int2)math.floor((float2)hi / N) * N - first) / N + 1;
            Dictionary<int2, DensityProbeResult> ground = new();
            for (int x = 0; x < chunks.x; x++)
            for (int z = 0; z < chunks.y; z++)
                ground[first + new int2(x, z) * N] = DensityProbe.Run(_graph, cfg, first + new int2(x, z) * N, DensityChunk.PassTerrain);
            SeaCaveShapes.Space own = s;
            Color32 Of(float3 p){
                int3 v = (int3)math.round(p);
                int2 c = (int2)math.floor((float2)v.xz / N) * N;
                if (!ground.TryGetValue(c, out DensityProbeResult g) || v.y < 0 || v.y >= H) return new Color32(40, 40, 40, 255);
                int column = (v.x - c.x) * N + v.z - c.y, top = g.Heightmap[column];
                byte solid = g.Solid[column * H + v.y];
                bool taken = SeaCaveShapes.Contains(own, v.x, v.y, v.z, top);
                if (solid == 0) return v.y < own.Sea ? new Color32(70, 120, 210, 255) : new Color32(200, 225, 245, 255);
                if (taken) return v.y < own.Sea && own.At(v.x, v.z, out SeaCaveShapes.Column k) && own.TakesRoom(k, v.y) ? new Color32(30, 200, 210, 255) : new Color32(255, 240, 150, 255);
                return solid == 1 ? new Color32((byte)(110 + (v.y % 10 == 0 ? 15 : 0)), 100, 90, 255) : new Color32(40, 30, 30, 255);
            }

            const int scale = 4, w = 120, h = 90;
            List<Func<int, int, float3>> views = new();
            float2 at = own.Place, d = own.Dir, side = new(-d.y, d.x);
            bool surf = own.Kind == SeaCaveKind.Surf;
            int bottom = surf ? 95 : 50;
            float start = surf ? -30f : -60f;
            views.Add((i, j) => new float3((at + (start + i) * d).x, bottom + j, (at + (start + i) * d).y));
            if (surf){
                foreach (float t in new[]{ 2f, own.Deep * .5f, own.Deep * .8f })
                    views.Add((i, j) => new float3((at + t * d + (i - 60) * side).x, bottom + j, (at + t * d + (i - 60) * side).y));
                foreach (int y in new[]{ 124, 127, 129 }) views.Add((i, j) => new float3((at + (start + i) * d + (j - 45) * side).x, y, (at + (start + i) * d + (j - 45) * side).y));
            }
            else{
                views.Add((i, j) => new float3((at + (i - 60) * side).x, bottom + j, (at + (i - 60) * side).y));
                foreach (float y in new[]{ own.Floor - 2f, own.Kind == SeaCaveKind.BlueHole ? .5f * (own.Floor + own.Foot) : own.Foot + 8f, own.Foot + 3f })
                    views.Add((i, j) => new float3((at + (i - 60) * d + (j - 45) * side).x, y, (at + (i - 60) * d + (j - 45) * side).y));
            }

            int across = 4, down = (views.Count + across - 1) / across;
            Texture2D image = new(across * (w + 2) * scale, down * (h + 2) * scale, TextureFormat.RGB24, false);
            for (int k = 0; k < views.Count; k++)
            for (int i = 0; i < w; i++)
            for (int j = 0; j < h; j++){
                Color32 c = Of(views[k](i, j));
                for (int a = 0; a < scale * scale; a++) image.SetPixel((k % across * (w + 2) + i) * scale + a % scale, ((down - 1 - k / across) * (h + 2) + j) * scale + a / scale, c);
            }

            File.WriteAllBytes(path, image.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(image);
            foreach (DensityProbeResult g in ground.Values) g.Dispose();
        }
    }
}
