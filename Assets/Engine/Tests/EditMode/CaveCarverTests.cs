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
    /// <summary>Minecraft's cave carver: the pure replay of a start cell, and the carving on the shipped world.</summary>
    public class CaveCarverTests{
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
        ///     The shipped config with only the carver among the carvers, at <paramref name="chance" />, the deep carver at
        ///     <paramref name="deep" /> (off unless asked), the aquifer off unless asked.
        /// </summary>
        private WorldGenConfig Carver(float chance, bool on = true, bool aquifers = false, float deep = 0f){
            WorldGenConfig c = _config;
            c.Caves.Canyons = false;
            c.Caves.Carver = on;
            c.Caves.CarverChance = chance;
            c.Caves.DeepCarverChance = deep;
            c.Caves.Aquifers = aquifers;
            return c;
        }

        /// <summary>Collects every ellipsoid a replay carves, with no area limit.</summary>
        private struct ListSink : CaveCarver.ISink{
            public List<float4> Carved;
            public List<float> Verticals;

            public bool Reaches(float3 p, int step, int steps, float width){
                return true;
            }

            public void Carve(float3 centre, float horizontal, float vertical, float floor){
                Carved.Add(new float4(centre, horizontal));
                Verticals.Add(vertical);
            }
        }

        private static List<float4> Replay(int2 cell, in CaveConfig caves, out List<float> verticals){
            return Replay(cell, caves, CaveCarver.Main(caves), out verticals);
        }

        private static List<float4> Replay(int2 cell, in CaveConfig caves, in CaveCarver.Starts starts, out List<float> verticals){
            ListSink sink = new(){ Carved = new List<float4>(), Verticals = new List<float>() };
            CaveCarver.Run(cell, 1337u, caves, starts, new float2(cell * CaveCarver.CellSize), 0f, ref sink);
            verticals = sink.Verticals;
            return sink.Carved;
        }

        [Test]
        public void Replay_IsAPureFunctionOfTheCell(){
            CaveConfig caves = Carver(1f).Caves;
            for (int i = 0; i < 40; i++){
                int2 cell = new(i * 7 - 90, 31 - i * 3);
                List<float4> a = Replay(cell, caves, out _), b = Replay(cell, caves, out _);
                CollectionAssert.AreEqual(a, b, $"cell {cell}");
            }
        }

        /// <summary>The carver's own sine stays within 1e-5 of the library's over many turns either way.</summary>
        [Test]
        public void Sin_MatchesTheLibrary(){
            float worst = 0f;
            for (int i = -20000; i <= 20000; i++){
                float x = i * 1.7e-3f;
                worst = math.max(worst, math.abs(CaveCarver.Sin(x) - (float)System.Math.Sin(x)));
            }

            TestContext.WriteLine($"worst error {worst:E2}");
            Assert.Less(worst, 1e-5f);
        }

        [Test]
        public void Starts_HitAboutTheChanceAndMostCellsHoldFewCaves(){
            CaveConfig caves = Carver(.15f).Caves;
            int starts = 0;
            const int side = 120;
            for (int x = 0; x < side; x++)
            for (int z = 0; z < side; z++)
                if (CaveCarver.IsStart(new int2(x, z), _config.Seed, caves))
                    starts++;
            double share = starts / (double)(side * side);
            TestContext.WriteLine($"start share {share:P2}");
            Assert.That(share, Is.InRange(.13, .17));
        }

        /// <summary>The ellipsoids stay within the reach of their cell, inside the y range plus their radius, and the radii within their bounds.</summary>
        [Test]
        public void Ellipsoids_StayWithinTheReachAndTheBounds(){
            CaveConfig caves = Carver(1f).Caves;
            float reach = CaveCarver.Reach(caves), maxR = CaveCarver.MaxRadius(caves);
            int cells = 0, ellipsoids = 0;
            for (int i = 0; i < 200; i++){
                int2 cell = new(i * 13 - 1300, i * 5 - 400);
                List<float4> carved = Replay(cell, caves, out List<float> verticals);
                if (carved.Count > 0) cells++;
                float2 corner = cell * CaveCarver.CellSize;
                for (int k = 0; k < carved.Count; k++){
                    float4 e = carved[k];
                    ellipsoids++;
                    float2 d = math.max(0f, math.max(corner - e.xz, e.xz - (corner + CaveCarver.CellSize)));
                    Assert.LessOrEqual(math.length(d) + e.w, reach, $"cell {cell}: ellipsoid at {e.xyz} r {e.w} beyond the reach");
                    Assert.LessOrEqual(e.w, maxR + 1e-3f, $"cell {cell}: radius {e.w}");
                    Assert.Greater(verticals[k], 0f);
                    Assert.That(e.y, Is.InRange(caves.CarverY.x - caves.CarverRange, caves.CarverY.y + caves.CarverRange), $"cell {cell}: y {e.y}");
                }
            }

            TestContext.WriteLine($"cells with caves {cells} of 200, ellipsoids {ellipsoids}");
            Assert.Greater(cells, 60, "most start cells hold a cave");
        }

        [Test]
        public void Carving_IsTheSameFromOverlappingChunks([Values(0, 1)] int axis, [Values(false, true)] bool aquifers){
            WorldGenConfig on = Carver(1f, aquifers: aquifers);
            int2 origin = new(160, 96), shift = axis == 0 ? new int2(16, 0) : new int2(0, 16);
            using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
            using DensityProbeResult b = DensityProbe.Run(_graph, on, origin + shift, DensityChunk.PassTerrain);
            const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
            for (int x = 0; x < n - shift.x; x++)
            for (int z = 0; z < n - shift.y; z++)
            for (int y = 0; y < h; y++){
                byte sa = a.Solid[((x + shift.x) * n + z + shift.y) * h + y], sb = b.Solid[(x * n + z) * h + y];
                if (sa != sb) Assert.Fail($"voxel ({origin.x + shift.x + x}, {y}, {origin.y + shift.y + z}): {sa} from one chunk, {sb} from the other");
            }

            Assert.Greater(a.Counters.Caves.CarverVoxels, 0, "every cell a start: the carver carves the chunk");
            TestContext.WriteLine($"carver: caves {a.Counters.Caves.CarverCaves}, voxels {a.Counters.Caves.CarverVoxels}");
        }

        /// <summary>Off, the pass changes nothing: the chunk equals the one with no starts.</summary>
        [Test]
        public void Carving_OffChangesNothing(){
            int2 origin = new(160, 96);
            using DensityProbeResult a = DensityProbe.Run(_graph, Carver(1f, false), origin, DensityChunk.PassTerrain);
            using DensityProbeResult b = DensityProbe.Run(_graph, Carver(0f), origin, DensityChunk.PassTerrain);
            for (int i = 0; i < a.Solid.Length; i++)
                if (a.Solid[i] != b.Solid[i])
                    Assert.Fail($"voxel {i}: {a.Solid[i]} off, {b.Solid[i]} with no starts");
            Assert.AreEqual(0, b.Counters.Caves.CarverVoxels);
        }

        /// <summary>The carver ignores the surface: with every cell a start, some land columns lose their top voxel.</summary>
        [Test]
        public void Carving_OpensTheLandSurface(){
            WorldGenConfig on = Carver(1f), off = Carver(1f, false);
            int water = on.WaterLevel;
            long opened = 0, land = 0;
            int2[] chunks ={ new(160, 96), new(-320, 448), new(640, -160) };
            foreach (int2 origin in chunks){
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                using DensityProbeResult b = DensityProbe.Run(_graph, off, origin, DensityChunk.PassTerrain);
                const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
                for (int c = 0; c < n * n; c++){
                    int top = b.Heightmap[c];
                    if (top < water || top >= h) continue;
                    land++;
                    if (b.Solid[c * h + top] == 1 && a.Solid[c * h + top] != 1) opened++;
                }
            }

            TestContext.WriteLine($"land columns {land}, opened by the carver {opened}");
            Assert.Greater(land, 0);
            Assert.Greater(opened, 0, "carver tunnels reach the land surface");
        }

        /// <summary>
        ///     The carver's gates repeat the graph's (AD-260, AD-266): the system field's fade, the start threshold in the
        ///     middle of the halls' gate, and the surface gate in the middle of the mouth fade over the slope.
        /// </summary>
        [Test]
        public void CarverGates_MatchTheShippedGraph(){
            NoiseGraph graph = NoiseGraphJson.Parse(ShippedNoiseGraph.LoadJson());
            Dictionary<string, object> s = graph.Nodes["cave_s"].Fields;
            Assert.AreEqual(CaveCarver.SystemFrom, (float)(double)s["from"], "cave_s from");
            Assert.AreEqual(CaveCarver.SystemTo, (float)(double)s["to"], "cave_s to");
            Assert.IsTrue(s["in"] is Dictionary<string, object> cell && cell["in"] is Dictionary<string, object> f && (string)f["noise"] == DensityTerrainGraph.CaveSystemNoise,
                "cave_s reads the system noise directly, as the carver does");
            Dictionary<string, object> gate = graph.Nodes["cave_s_gate"].Fields;
            Assert.AreEqual(CaveCarver.SystemStart, ((float)(double)gate["from"] + (float)(double)gate["to"]) / 2f, 1e-6f, "starts at the middle of the halls' gate");
            Dictionary<string, object> slope = (Dictionary<string, object>)graph.Nodes["cave_slope_closed"].Fields["b"];
            Assert.AreEqual("smoothstep", slope["op"]);
            Assert.AreEqual(CaveCarver.SurfaceGateSlope, ((float)(double)slope["from"] + (float)(double)slope["to"]) / 2f, 1e-6f,
                "the carver's surface gate sits in the middle of the mouth fade");
        }

        /// <summary>The slope channel's bound holds the steepest slope the surface's range allows.</summary>
        [Test]
        public void SlopeBound_HoldsTheSurfaceRange(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            GraphBounds surface = graph.Output(GraphOutputs.SurfaceUnfeatured).Bounds;
            float steepest = 2f * (surface.Max - surface.Min) / 8f;
            Assert.GreaterOrEqual(GraphInputs.Bounds(GraphInputs.Slope).Max, steepest,
                $"surface {surface.Min}…{surface.Max}: two differences over 8 blocks reach {steepest}");
        }

        #region The deep carver (DEC-574)

        /// <summary>The shipped rows: Minecraft's <c>cave_extra_underground</c> chance 0.07, its starts moved into the deep tier, y 11…50 (DEC-922); the main carver keeps DEC-477's.</summary>
        [Test]
        public void ShippedDeepCarver_HasMinecraftsRows(){
            CaveConfig caves = _config.Caves;
            Assert.IsTrue(caves.Carver, "the shipped settings run the carver");
            Assert.AreEqual(.07f, caves.DeepCarverChance, 1e-6f);
            Assert.AreEqual(new int2(11, 50), caves.DeepCarverY, "the deep carver starts in the deep tier, y 11…50 (DEC-922)");
            Assert.AreEqual(.08f, caves.CarverChance, 1e-6f, "the main carver keeps DEC-477's chance");
            Assert.AreEqual(new int2(72, 244), caves.CarverY);
        }

        /// <summary>
        ///     The deep starts hit about their chance, from their own rolls: the cells that hold both carvers' caves are
        ///     about the product of the chances, not the smaller chance, so the two carvers do not share their cells.
        /// </summary>
        [Test]
        public void DeepStarts_HitAboutTheChanceOnTheirOwnRolls(){
            CaveConfig caves = _config.Caves;
            CaveCarver.Starts main = CaveCarver.Main(caves), deep = CaveCarver.Deep(caves);
            int starts = 0, both = 0;
            const int side = 160;
            for (int x = 0; x < side; x++)
            for (int z = 0; z < side; z++){
                int2 cell = new(x - side / 2, z - side / 2);
                bool d = CaveCarver.IsStart(cell, _config.Seed, deep);
                if (d) starts++;
                if (d && CaveCarver.IsStart(cell, _config.Seed, main)) both++;
            }

            double share = starts / (double)(side * side), shared = both / (double)(side * side);
            TestContext.WriteLine($"deep start share {share:P2}, cells with both carvers {shared:P2}");
            Assert.That(share, Is.InRange(.058, .082));
            Assert.That(shared, Is.InRange(.002, .011), "about 0.08 × 0.07 = 0.56 % of the cells hold both");
        }

        /// <summary>The main carver's start rolls are unchanged by the deep carver: its replay equals the one with the deep carver off.</summary>
        [Test]
        public void MainReplay_IgnoresTheDeepCarver(){
            CaveConfig on = Carver(1f, deep: 1f).Caves, off = Carver(1f).Caves;
            for (int i = 0; i < 30; i++){
                int2 cell = new(i * 11 - 150, 40 - i * 7);
                CollectionAssert.AreEqual(Replay(cell, off, out _), Replay(cell, on, out _), $"cell {cell}");
            }
        }

        /// <summary>A deep replay is a pure function of the cell, stays within the reach, and starts deep: its ellipsoids lie within a range of y 11…50.</summary>
        [Test]
        public void DeepReplay_IsPureAndStartsDeep(){
            CaveConfig caves = Carver(1f, deep: 1f).Caves;
            CaveCarver.Starts deep = CaveCarver.Deep(caves);
            Assert.LessOrEqual(deep.Y.y, 50, "the deep carver starts at y ≤ 50 (DEC-922)");
            float reach = CaveCarver.Reach(caves);
            double sumDeep = 0, sumMain = 0;
            int nDeep = 0, nMain = 0;
            for (int i = 0; i < 120; i++){
                int2 cell = new(i * 13 - 700, i * 5 - 300);
                List<float4> a = Replay(cell, caves, deep, out _), b = Replay(cell, caves, deep, out _);
                CollectionAssert.AreEqual(a, b, $"cell {cell}");
                float2 corner = cell * CaveCarver.CellSize;
                foreach (float4 e in a){
                    float2 d = math.max(0f, math.max(corner - e.xz, e.xz - (corner + CaveCarver.CellSize)));
                    Assert.LessOrEqual(math.length(d) + e.w, reach, $"cell {cell}: ellipsoid at {e.xyz} beyond the reach");
                    Assert.That(e.y, Is.InRange(deep.Y.x - caves.CarverRange, deep.Y.y + caves.CarverRange), $"cell {cell}: y {e.y}");
                    sumDeep += e.y;
                    nDeep++;
                }

                foreach (float4 e in Replay(cell, caves, CaveCarver.Main(caves), out _)){
                    sumMain += e.y;
                    nMain++;
                }
            }

            TestContext.WriteLine($"mean y: deep {sumDeep / math.max(1, nDeep):F1} ({nDeep} ellipsoids), main {sumMain / math.max(1, nMain):F1} ({nMain})");
            Assert.Greater(nDeep, 0);
            Assert.Less(sumDeep / nDeep, sumMain / math.max(1, nMain) - 60.0, "deep caves lie well below the main carver's");
        }

        /// <summary>The deep carving is bit-equal from overlapping chunks, carves only through the deep rows, and nothing with its chance 0.</summary>
        [Test]
        public void DeepCarving_IsTheSameFromOverlappingChunks([Values(0, 1)] int axis){
            WorldGenConfig on = Carver(0f, deep: 1f);
            int2 origin = new(160, 96), shift = axis == 0 ? new int2(16, 0) : new int2(0, 16);
            using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
            using DensityProbeResult b = DensityProbe.Run(_graph, on, origin + shift, DensityChunk.PassTerrain);
            const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
            for (int x = 0; x < n - shift.x; x++)
            for (int z = 0; z < n - shift.y; z++)
            for (int y = 0; y < h; y++){
                byte sa = a.Solid[((x + shift.x) * n + z + shift.y) * h + y], sb = b.Solid[(x * n + z) * h + y];
                if (sa != sb) Assert.Fail($"voxel ({origin.x + shift.x + x}, {y}, {origin.y + shift.y + z}): {sa} from one chunk, {sb} from the other");
            }

            Assert.AreEqual(0, a.Counters.Caves.CarverVoxels, "the main carver has no starts");
            Assert.Greater(a.Counters.Caves.DeepCarverVoxels, 0, "every cell a deep start: the deep carver carves the chunk");
            using DensityProbeResult off = DensityProbe.Run(_graph, Carver(0f), origin, DensityChunk.PassTerrain);
            Assert.AreEqual(0, off.Counters.Caves.DeepCarverVoxels + off.Counters.Caves.DeepCarverCaves, "chance 0: no deep caves");
            TestContext.WriteLine($"deep carver: caves {a.Counters.Caves.DeepCarverCaves}, voxels {a.Counters.Caves.DeepCarverVoxels}");
        }

        #endregion

        /// <summary>With a roof set, the carver leaves it under a column whose top lies below the water level.</summary>
        [Test]
        public void Carving_KeepsTheRoofUnderWaterWhenSet(){
            WorldGenConfig on = Carver(1f), off = Carver(1f, false);
            on.Caves.CarverRoofUnderWater = 2;
            on.Caves.CarverY = new int2(100, 126);
            int roof = on.Caves.CarverRoofUnderWater, water = on.WaterLevel;
            long wet = 0;
            int2[] sea ={ new(192, -736), new(352, -640) };
            foreach (int2 origin in sea){
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                using DensityProbeResult b = DensityProbe.Run(_graph, off, origin, DensityChunk.PassTerrain);
                const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
                for (int c = 0; c < n * n; c++){
                    int top = a.Heightmap[c];
                    if (top < 0 || top >= water) continue;
                    wet++;
                    for (int y = math.max(0, top - roof + 1); y <= top; y++)
                        if (a.Solid[c * h + y] != b.Solid[c * h + y])
                            Assert.Fail($"column {c} of chunk {origin}: the carver carved y {y} under the top {top} below the water");
                }
            }

            Assert.Greater(wet, 0, "the chunks hold sea columns");
        }
    }
}
