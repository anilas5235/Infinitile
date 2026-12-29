using System.Collections.Generic;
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
    /// <summary>The canyon carver: the pure path, and the carving on the shipped world with canyons forced on.</summary>
    [Category(TestAreas.Caves)]
    public class CanyonTests{
        private CompiledNoiseGraph _graph;
        private WorldGenConfig _config;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            _graph = compile.Graph;
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            FixtureVoxelIds ids = new();
            _config = settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            _config.Seed = DensityFixture.Seed;
        }

        [OneTimeTearDown]
        public void TearDown(){
            _config.Dispose();
            _graph?.Dispose();
        }

        /// <summary>
        ///     The shipped config with canyons on (every chunk a start with <paramref name="chance" /> 1), the aquifer off
        ///     unless asked, and no rock skin, so the canyon carver is seen alone.
        /// </summary>
        private WorldGenConfig Forced(float chance = 1f, bool canyons = true, bool aquifers = false){
            WorldGenConfig c = _config;
            c.Caves.Canyons = canyons;
            c.Caves.CanyonChance = chance;
            c.Caves.Aquifers = aquifers;
            c.Caves.WaterSkin = float2.zero;
            c.Caves.FloorPools = false;
            return c;
        }

        [Test]
        public void StartOf_IsAPureFunctionOfTheChunk(){
            CaveConfig caves = Forced().Caves;
            for (int i = -20; i < 20; i++){
                int2 chunk = new(i * 7, -i * 3);
                Assert.IsTrue(CanyonPath.StartOf(chunk, 1337u, caves, out CanyonPath.Start a));
                Assert.IsTrue(CanyonPath.StartOf(chunk, 1337u, caves, out CanyonPath.Start b));
                Assert.AreEqual(a.Id, b.Id);
                Assert.AreEqual(a.Column, b.Column);
                Assert.AreEqual(a.Direction, b.Direction);
                Assert.AreEqual(a.Length, b.Length);
                Assert.IsTrue(math.all(a.Column >= chunk * 32) && math.all(a.Column < chunk * 32 + 32), $"start {a.Column} lies in chunk {chunk}");
                Assert.That(a.Length, Is.InRange(caves.CanyonLength.x, caves.CanyonLength.y));
            }
        }

        [Test]
        public void StartOf_HitsAboutTheChance(){
            CaveConfig caves = _config.Caves;
            caves.CanyonChance = .04f;
            int hits = 0;
            const int side = 100;
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
                if (CanyonPath.StartOf(new int2(x, z), 1337u, caves, out _))
                    hits++;
            // 400 expected; ±5 standard deviations (about 20).
            Assert.That(hits, Is.InRange(300, 500));
        }

        [Test]
        public void StartOf_SplitsGroundAndAbsoluteStarts(){
            CaveConfig caves = Forced().Caves;
            int ground = 0;
            const int count = 2000;
            for (int i = 0; i < count; i++){
                Assert.IsTrue(CanyonPath.StartOf(new int2(i, -i), 1337u, caves, out CanyonPath.Start s));
                if (s.FromGround){
                    ground++;
                    int depth = 150 - CanyonPath.StartY(s, 150.7f, caves);
                    Assert.That(depth, Is.InRange(caves.CanyonDepth.x, caves.CanyonDepth.y), "a ground start lies its depth below the surface");
                }
                else{
                    Assert.That(CanyonPath.StartY(s, 150.7f, caves), Is.InRange(caves.CanyonStartY.x, caves.CanyonStartY.y));
                }
            }

            // The share of ground starts, ±5 standard deviations (about 0.056 for 2000 at 0.5).
            Assert.AreEqual(caves.CanyonGroundShare, ground / (float)count, .06f);
        }

        [Test]
        public void SurfaceColumn_LiesOnTheLatticeNearTheStart(){
            CaveConfig caves = Forced().Caves;
            for (int i = 0; i < 200; i++){
                Assert.IsTrue(CanyonPath.StartOf(new int2(-i, 2 * i), 1337u, caves, out CanyonPath.Start s));
                int2 column = CanyonPath.SurfaceColumn(s);
                Assert.IsTrue(GraphPoints.IsSnapped(column));
                Assert.LessOrEqual(math.cmax(math.abs(column - s.Column)), GraphPoints.Stride / 2);
            }
        }

        [Test]
        public void Steer_KeepsAUnitDirectionWithinThePitch(){
            CaveConfig caves = Forced().Caves;
            Assert.IsTrue(CanyonPath.StartOf(new int2(3, 4), 1337u, caves, out CanyonPath.Start s));
            CanyonPath.Heading h = new(s.Direction);
            float turned = 0f;
            for (int step = 0; step < 200; step++){
                float3 before = h.Direction;
                CanyonPath.Steer(ref h, s.Id, step, 1337u, caves);
                Assert.AreEqual(1f, math.length(h.Direction), 1e-4f);
                Assert.LessOrEqual(math.abs(h.Direction.y), caves.CanyonMaxPitch + 1e-4f);
                Assert.LessOrEqual(math.abs(h.YawRate), 8f);
                Assert.LessOrEqual(math.abs(h.PitchRate), 10f);
                turned += math.acos(math.clamp(math.dot(math.normalize(before.xz), math.normalize(h.Direction.xz)), -1f, 1f));
            }

            Assert.Greater(turned, .5f, "the path winds");
        }

        [Test]
        public void LayerDivisors_HoldForSomeLayersAndNarrowUpToTwice(){
            CaveConfig caves = Forced().Caves;
            float[] a = CanyonPath.LayerDivisors(77u, 1337u, caves, DensityLayout.Height);
            int changes = 0;
            for (int y = 0; y < a.Length; y++){
                Assert.GreaterOrEqual(a[y], 1f);
                Assert.LessOrEqual(a[y], 4f + 1e-4f);
                if (y > 0 && a[y] != a[y - 1]) changes++;
            }

            float layers = a.Length / (float)math.max(1, changes);
            Assert.That(layers, Is.InRange(2f, 4.5f), $"a divisor holds {layers:F2} layers on average");
            caves.CanyonWidthJitter = 0f;
            foreach (float k in CanyonPath.LayerDivisors(77u, 1337u, caves, DensityLayout.Height)) Assert.AreEqual(1f, k);
        }

        [Test]
        public void Radius_BulgesToTheWidthInTheMiddle(){
            Assert.AreEqual(1f, CanyonPath.Radius(6f, 0, 100), 1e-4f, "the ends are at least 1");
            Assert.AreEqual(6f, CanyonPath.Radius(6f, 50, 101), 1e-3f, "the middle is the width");
            for (int step = 0; step < 100; step++) Assert.LessOrEqual(CanyonPath.Radius(6f, step, 100), 6f);
        }

        /// <summary>Two probes that overlap by half a chunk carve the overlap alike: the path does not depend on the chunk.</summary>
        [Test]
        public void Carving_IsTheSameFromOverlappingChunks([Values(0, 1)] int axis, [Values(false, true)] bool aquifers){
            WorldGenConfig on = Forced(aquifers: aquifers);
            int2 origin = new(160, 96), shift = axis == 0 ? new int2(16, 0) : new int2(0, 16);
            using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
            using DensityProbeResult b = DensityProbe.Run(_graph, on, origin + shift, DensityChunk.PassTerrain);
            long canyon = 0;
            const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
            for (int x = 0; x < n - shift.x; x++)
            for (int z = 0; z < n - shift.y; z++)
            for (int y = 0; y < h; y++){
                byte sa = a.Solid[((x + shift.x) * n + z + shift.y) * h + y], sb = b.Solid[(x * n + z) * h + y];
                if (sa != sb) Assert.Fail($"voxel ({origin.x + shift.x + x}, {y}, {origin.y + shift.y + z}): {sa} from one chunk, {sb} from the other");
            }

            Assert.Greater(a.Counters.Caves.CanyonVoxels, 0, "a forced canyon carves the chunk");
            canyon += a.Counters.Caves.CanyonVoxels;
            TestContext.WriteLine($"canyon voxels in the first chunk: {canyon}");
        }

        /// <summary>Off, the pass changes nothing: the chunk equals the one without the canyon rows.</summary>
        [Test]
        public void Carving_OffChangesNothing(){
            int2 origin = new(160, 96);
            using DensityProbeResult a = DensityProbe.Run(_graph, Forced(1f, false), origin, DensityChunk.PassTerrain);
            using DensityProbeResult b = DensityProbe.Run(_graph, Forced(0f), origin, DensityChunk.PassTerrain);
            for (int i = 0; i < a.Solid.Length; i++)
                if (a.Solid[i] != b.Solid[i])
                    Assert.Fail($"voxel {i}: {a.Solid[i]} off, {b.Solid[i]} with no starts");
            Assert.AreEqual(0, b.Counters.Caves.CanyonVoxels);
        }

        /// <summary>Chunks whose columns lie mostly under the sea with the shipped settings.</summary>
        private static readonly int2[] SeaChunks ={ new(192, -736), new(352, -640) };

        /// <summary>With a roof set, canyons leave it under a column whose top lies below the water level: no voxel they carve lies within it.</summary>
        [Test]
        public void Carving_KeepsTheRoofUnderWaterWhenSet(){
            WorldGenConfig on = Forced(), off = Forced(1f, false);
            on.Caves.CanyonRoofUnderWater = 2;
            on.Caves.CanyonWaterDistance = 0;
            int roof = on.Caves.CanyonRoofUnderWater, water = on.WaterLevel;
            long wet = 0;
            foreach (int2 origin in SeaChunks){
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                using DensityProbeResult b = DensityProbe.Run(_graph, off, origin, DensityChunk.PassTerrain);
                const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
                for (int c = 0; c < n * n; c++){
                    int top = a.Heightmap[c];
                    if (top < 0 || top >= water) continue;
                    wet++;
                    for (int y = math.max(0, top - roof + 1); y <= top; y++)
                        if (a.Solid[c * h + y] != b.Solid[c * h + y])
                            Assert.Fail($"column {c} of chunk {origin}: a canyon carved y {y} under the top {top} below the water");
                }
            }

            Assert.Greater(wet, 0, "the chunks hold sea columns");
        }

        /// <summary>
        ///     Without a roof (the shipped setting) canyons cut the seabed: ground starts at depth 0 put each start's first
        ///     ellipsoid on the surface, so the sea columns at the starts lose their top voxel.
        /// </summary>
        [Test]
        public void Carving_CutsTheSeabedWithoutARoof(){
            WorldGenConfig on = Forced(), off = Forced(1f, false);
            on.Caves.CanyonGroundShare = 1f;
            on.Caves.CanyonDepth = int2.zero;
            on.Caves.CanyonWaterDistance = 0;
            Assume.That(on.Caves.CanyonRoofUnderWater, Is.EqualTo(0));
            int water = on.WaterLevel;
            long cut = 0;
            string diag = "";
            foreach (int2 origin in SeaChunks){
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                using DensityProbeResult b = DensityProbe.Run(_graph, off, origin, DensityChunk.PassTerrain);
                const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
                int sea = 0, gap = int.MaxValue, topMin = int.MaxValue, topMax = int.MinValue, hiCut = -1;
                for (int c = 0; c < n * n; c++){
                    int top = b.Heightmap[c];
                    for (int y = 0; y < h; y++)
                        if (a.Solid[c * h + y] != b.Solid[c * h + y]) hiCut = math.max(hiCut, y);
                    if (top < 0 || top >= water) continue;
                    sea++;
                    topMin = math.min(topMin, top);
                    topMax = math.max(topMax, top);
                    for (int y = top; y >= 0; y--)
                        if (a.Solid[c * h + y] != b.Solid[c * h + y]){
                            gap = math.min(gap, top - y);
                            break;
                        }
                    if (b.Solid[c * h + top] == 1 && a.Solid[c * h + top] != 1) cut++;
                }

                diag += $" | chunk {origin}: canyon voxels {a.Counters.Caves.CanyonVoxels}, starts {a.Counters.Caves.CanyonStarts}, sea columns {sea} (top {topMin}…{topMax}), highest change y {hiCut}, smallest gap under a sea top {gap}";
            }

            TestContext.WriteLine($"sea columns whose top a canyon carved: {cut}{diag}");
            Assert.Greater(cut, 0, diag);
        }

        [Test]
        public void Locator_FindsTheNearestCanyonsInOrder(){
            CaveConfig caves = Forced(.04f).Caves;
            List<CanyonLocator.Found> found = new();
            int2 from = new(500, -300);
            Assert.IsTrue(CanyonLocator.Find(caves, 1337u, from, 5, found));
            Assert.AreEqual(5, found.Count);
            for (int i = 0; i < found.Count; i++){
                Assert.LessOrEqual(found[i].Distance, CanyonLocator.MaxRadius);
                if (i > 0) Assert.GreaterOrEqual(found[i].Distance, found[i - 1].Distance);
                Assert.AreEqual(found[i].Middle, CanyonLocator.Middle(found[i].Start, 1337u, caves), "the place is the path's middle");
            }

            caves.Canyons = false;
            Assert.IsFalse(CanyonLocator.Find(caves, 1337u, from, 5, found), "nothing when canyons are off");
        }

        /// <summary>
        ///     The chunk under a located canyon's middle is carved by canyons: the locator and the pass agree on the path and
        ///     on where water ends it.
        /// </summary>
        [Test]
        public void Locator_PointsAtACarvedChunk(){
            WorldGenConfig on = Forced(.04f);
            List<Engine.Scripts.WorldGen.Biomes.LocatedColumn> places = new();
            Assert.IsTrue(CanyonLocator.Find(_graph, on, new int2(0, 0), 3, places));
            foreach (Engine.Scripts.WorldGen.Biomes.LocatedColumn place in places){
                int2 origin = (place.At >> 5) * DensityLayout.ChunkSize;
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                Assert.Greater(a.Counters.Caves.CanyonVoxels, 0, $"canyon voxels in the chunk at {origin}");
            }
        }

        /// <summary>
        ///     The water test (§10.17) on starts around the sea chunks and on land, against a walk of its own: every sample before a
        ///     path's end has five dry probes (the preliminary surface at or above the water level, the river weight under
        ///     the threshold), the sample at a shortened end has a wet one, and some paths are shortened while others keep
        ///     their length.
        /// </summary>
        [Test]
        public void WaterEnd_EndsAtTheFirstWetSample(){
            CaveConfig caves = Forced().Caves;
            int water = _config.WaterLevel, d = caves.CanyonWaterDistance;
            Assume.That(d, Is.GreaterThan(0), "the shipped settings test canyons against water");
            string[] outputs ={ GraphOutputs.PreliminarySurface, GraphOutputs.River, GraphOutputs.SwampWeight };
            int shortened = 0, full = 0, tested = 0;
            // Start chunks around the sea chunks and around the land chunk of the carving tests.
            List<int2> chunks = new();
            for (int cz = -26; cz <= -18; cz += 2)
            for (int cx = 2; cx <= 14; cx += 2)
                chunks.Add(new int2(cx, cz));
            for (int cz = -4; cz <= 10; cz += 2)
            for (int cx = -2; cx <= 12; cx += 2)
                chunks.Add(new int2(cx, cz));
            foreach (int2 chunk in chunks){
                if (!CanyonPath.StartOf(chunk, _config.Seed, caves, out CanyonPath.Start start)) continue;
                int length = math.min(start.Length, CanyonPath.MaxLength);
                int end = CanyonPath.WaterEnd(_graph, start, _config.Seed, caves, water);
                tested++;
                if (end < length) shortened++;
                else full++;
                float3 p = new(start.Column.x + .5f, 0f, start.Column.y + .5f);
                CanyonPath.Heading h = new(start.Direction);
                for (int step = 0; step <= math.min(end, length - 1); step++){
                    if (step % CanyonPath.WaterSampleSteps == 0){
                        float2 c = p.xz;
                        int2[] probes ={
                            GraphPoints.Snap(c), GraphPoints.Snap(c + new float2(d, 0f)), GraphPoints.Snap(c - new float2(d, 0f)),
                            GraphPoints.Snap(c + new float2(0f, d)), GraphPoints.Snap(c - new float2(0f, d))
                        };
                        float[] v = GraphEvaluator.SamplePoints(_graph, _config.Seed, probes, outputs, out _);
                        bool wet = false;
                        for (int k = 0; k < probes.Length; k++) wet |= v[3 * k] < water || math.max(v[3 * k + 1], v[3 * k + 2]) >= caves.CanyonRiverWet;
                        if (step < end) Assert.IsFalse(wet, $"start {start.Column}: sample at step {step} before the end {end} is wet");
                        else Assert.IsTrue(wet, $"start {start.Column}: the end sample at step {step} is dry");
                    }

                    p += h.Direction;
                    CanyonPath.Steer(ref h, start.Id, step, _config.Seed, caves);
                }
            }

            TestContext.WriteLine($"{tested} starts: {shortened} shortened by water, {full} full length");
            Assert.Greater(shortened, 0, "some paths reach water");
            Assert.Greater(full, 0, "some paths stay dry");
        }

        /// <summary>
        ///     The pass applies the water test: around the sea chunks with every chunk a start, some canyons are shortened
        ///     and some dropped, and none is when the test is off.
        /// </summary>
        [Test]
        public void Carving_EndsBeforeWater(){
            WorldGenConfig on = Forced(), off = Forced();
            off.Caves.CanyonWaterDistance = 0;
            long shortened = 0, dropped = 0, tests = 0, offTests = 0, onVoxels = 0, offVoxels = 0;
            foreach (int2 origin in SeaChunks){
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                using DensityProbeResult b = DensityProbe.Run(_graph, off, origin, DensityChunk.PassTerrain);
                shortened += a.Counters.Caves.CanyonShortened;
                dropped += a.Counters.Caves.CanyonDropped;
                tests += a.Counters.Caves.CanyonWaterTests;
                offTests += b.Counters.Caves.CanyonWaterTests + b.Counters.Caves.CanyonShortened + b.Counters.Caves.CanyonDropped;
                onVoxels += a.Counters.Caves.CanyonVoxels;
                offVoxels += b.Counters.Caves.CanyonVoxels;
            }

            TestContext.WriteLine($"water tests {tests}: {shortened} shortened, {dropped} dropped; canyon voxels {onVoxels} with the test, {offVoxels} without");
            Assert.Greater(shortened, 0);
            Assert.Greater(dropped, 0);
            Assert.AreEqual(0, offTests, "off, no start is tested");
            Assert.Less(onVoxels, offVoxels, "under the sea the test removes canyon space");
        }
    }
}
