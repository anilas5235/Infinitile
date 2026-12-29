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
    [Category(TestAreas.Caves)]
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
            Dictionary<string, object> slope = graph.Nodes["cave_slope_closed"].Fields;
            Assert.AreEqual("smoothstep", slope["op"]);
            Assert.AreEqual(CaveCarver.SurfaceGateSlope, ((float)(double)slope["from"] + (float)(double)slope["to"]) / 2f, 1e-6f,
                "the carver's surface gate sits in the middle of the mouth fade");
            // A noise the pass does not find turns its gate off without a word.
            Assert.IsTrue(DensityTerrainGraph.TryCreate(_graph, out DensityTerrainGraph terrain, out string error), error);
            Assert.GreaterOrEqual(terrain.CaveSystemEntry, 0, "the pass finds the system noise");
            Assert.AreNotEqual(0, terrain.SlopeInput, "the pass reads the slope");
            Assert.GreaterOrEqual(terrain.River, 0, "the pass reads the river output");
        }

        /// <summary>
        ///     Both carvers drop the caves that start outside a cave system (S under <see cref="CaveCarver.SystemStart" />, AD-260):
        ///     a start cell wholly outside replays nothing and one wholly inside replays all of its caves unchanged.
        /// </summary>
        [Test]
        public void Starts_OutsideACaveSystemAreDropped([Values(false, true)] bool deep){
            CaveConfig caves = Carver(1f, deep: 1f).Caves;
            CaveCarver.Starts starts = deep ? CaveCarver.Deep(caves) : CaveCarver.Main(caves);
            Assert.IsTrue(DensityTerrainGraph.TryCreate(_graph, out DensityTerrainGraph terrain, out string error), error);
            CaveCarver.SystemGate gate = CaveCarver.SystemGate.Of(terrain.Graph, terrain.CaveSystemEntry, _config.Seed);
            int outside = 0, inside = 0;
            long dropped = 0, kept = 0;
            for (int x = -100; x < 100; x += 5)
            for (int z = -100; z < 100; z += 5){
                int2 cell = new(x, z);
                float lo = 1f, hi = 0f;
                for (int y = starts.Y.x; y <= starts.Y.y; y += 3)
                for (int k = 0; k < 4; k++){
                    float s = gate.System(new float3(cell.x + (k & 1), 0f, cell.y + (k >> 1)) * CaveCarver.CellSize + new float3(0f, y, 0f));
                    lo = math.min(lo, s);
                    hi = math.max(hi, s);
                }

                // The margin covers the points between the samples.
                bool isOut = hi < CaveCarver.SystemStart - .1f, isIn = lo > CaveCarver.SystemStart + .1f;
                if (!isOut && !isIn) continue;
                float2 near = new(cell * CaveCarver.CellSize);
                ListSink all = new(){ Carved = new List<float4>(), Verticals = new List<float>() }, gated = new(){ Carved = new List<float4>(), Verticals = new List<float>() };
                int free = CaveCarver.Run(cell, _config.Seed, caves, starts, near, 0f, ref all);
                int left = CaveCarver.Run(cell, _config.Seed, caves, starts, gate, near, 0f, ref gated);
                if (isOut){
                    outside++;
                    dropped += free;
                    Assert.AreEqual(0, left, $"cell {cell}, S {lo}…{hi}: a cave starts outside the systems");
                    Assert.IsEmpty(gated.Carved, $"cell {cell}");
                }
                else{
                    inside++;
                    kept += left;
                    Assert.AreEqual(free, left, $"cell {cell}, S {lo}…{hi}: a cave inside a system was dropped");
                    CollectionAssert.AreEqual(all.Carved, gated.Carved, $"cell {cell}");
                }
            }

            TestContext.WriteLine($"{outside} cells outside, {dropped} caves dropped; {inside} cells inside, {kept} caves kept");
            Assert.Greater(dropped, 0, "the cells outside had caves to drop");
            Assert.Greater(kept, 0, "the cells inside have caves");
        }

        /// <summary>The pass replays the gated caves: its counters equal the replays with the gate, and it drops some.</summary>
        [Test]
        public void Pass_ReplaysOnlyTheCavesOfTheSystems(){
            const int n = DensityLayout.ChunkSize;
            WorldGenConfig c = Carver(1f, deep: 1f);
            Assert.IsTrue(DensityTerrainGraph.TryCreate(_graph, out DensityTerrainGraph terrain, out string error), error);
            CaveCarver.SystemGate gate = CaveCarver.SystemGate.Of(terrain.Graph, terrain.CaveSystemEntry, c.Seed);
            int cells = (int)math.ceil(CaveCarver.Reach(c.Caves) / CaveCarver.CellSize) + 1;
            long all = 0, gated = 0;
            foreach (int2 origin in new[]{ new int2(160, 96), new int2(-1024, 512), new int2(2048, -1536) }){
                using DensityProbeResult p = DensityProbe.Run(_graph, c, origin, DensityChunk.PassTerrain);
                long[] counted ={ p.Counters.Caves.CarverCaves, p.Counters.Caves.DeepCarverCaves };
                for (int k = 0; k < 2; k++){
                    CaveCarver.Starts starts = k == 0 ? CaveCarver.Main(c.Caves) : CaveCarver.Deep(c.Caves);
                    long expected = 0;
                    ListSink sink = new(){ Carved = new List<float4>(), Verticals = new List<float>() };
                    int2 lo = (origin >> 4) - cells, hi = ((origin + n - 1) >> 4) + cells;
                    for (int z = lo.y; z <= hi.y; z++)
                    for (int x = lo.x; x <= hi.x; x++){
                        expected += CaveCarver.Run(new int2(x, z), c.Seed, c.Caves, starts, gate, new float2(origin) + n * .5f, CaveCarverPass.HalfDiagonal, ref sink);
                        all += CaveCarver.Run(new int2(x, z), c.Seed, c.Caves, starts, new float2(origin) + n * .5f, CaveCarverPass.HalfDiagonal, ref sink);
                        sink.Carved.Clear();
                        sink.Verticals.Clear();
                    }

                    Assert.AreEqual(expected, counted[k], $"chunk {origin}, {(k == 0 ? "main" : "deep")} carver");
                    gated += expected;
                }
            }

            TestContext.WriteLine($"{gated} of {all} caves replayed");
            Assert.Greater(gated, 0);
            Assert.Less(gated, all, "some caves start outside the systems");
        }

        /// <summary>
        ///     Chunks (chunk coordinates) for the carver's surface gate (AD-266), nearest the origin first: land where the slope over
        ///     8 blocks crosses the gate, or with <paramref name="river" /> a river's bed on ground steep enough for a mouth.
        /// </summary>
        internal static List<int2> GateChunks(CompiledNoiseGraph graph, bool river, int waterLevel){
            const int half = 48, side = 8, step = DensityLayout.ChunkSize / side;
            int surface = graph.Output(GraphOutputs.SurfaceUnfeatured).LatticeValue, weight = graph.Output(GraphOutputs.River).LatticeValue;
            List<int2> chunks = new(), found = new();
            for (int z = -half; z < half; z++)
            for (int x = -half; x < half; x++)
                chunks.Add(new int2(x, z));
            chunks.Sort((p, q) => math.dot(p, p) != math.dot(q, q) ? math.dot(p, p) - math.dot(q, q) : p.x != q.x ? p.x - q.x : p.y - q.y);
            if (river){
                float2[] centres = chunks.ConvertAll(c => new float2(c * DensityLayout.ChunkSize + DensityLayout.ChunkSize / 2)).ToArray();
                float[] at = GraphEvaluator.SampleLattice(graph, DensityFixture.Seed, centres, out _);
                int k = 0;
                chunks = chunks.FindAll(_ => at[weight * centres.Length + k++] > 0f);
            }

            foreach (int2 chunk in chunks){
                float2[] points = new float2[side * side * 5];
                for (int i = 0; i < side * side; i++){
                    float2 p = chunk * DensityLayout.ChunkSize + new int2(i % side, i / side) * step;
                    points[5 * i] = p;
                    points[5 * i + 1] = p + new float2(4, 0);
                    points[5 * i + 2] = p - new float2(4, 0);
                    points[5 * i + 3] = p + new float2(0, 4);
                    points[5 * i + 4] = p - new float2(0, 4);
                }

                float[] v = GraphEvaluator.SampleLattice(graph, DensityFixture.Seed, points, out _);
                int open = 0, closed = 0, bed = 0;
                for (int i = 0; i < side * side; i++){
                    int s = surface * points.Length + 5 * i;
                    if (!river && v[s] < waterLevel) continue;
                    float slope = (math.abs(v[s + 1] - v[s + 2]) + math.abs(v[s + 3] - v[s + 4])) / 8f;
                    if (slope < CaveCarver.SurfaceGateSlope) closed++;
                    else if (v[weight * points.Length + 5 * i] > 0f) bed++;
                    else open++;
                }

                if (river ? bed > 0 : open >= side && closed >= side) found.Add(chunk);
                if (found.Count == 24) break;
            }

            return found;
        }

        /// <summary>
        ///     Under flat ground and in a river's bed the carver keeps the top blocks and carves below them, and there too the
        ///     carving is bit-equal from the overlapping chunks on all four sides and the diagonals.
        /// </summary>
        [Test]
        public void SurfaceGate_KeepsTheTopAndIsTheSameFromOverlappingChunks([Values(false, true)] bool river){
            const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
            WorldGenConfig on = Carver(1f, deep: 1f), off = Carver(0f, false);
            // The large floor pool belongs to a chunk of the grid, so half a chunk further it is another one.
            on.Caves.FloorPools = off.Caves.FloorPools = false;
            int weight = _graph.Output(GraphOutputs.River).LatticeValue, surface = _graph.Output(GraphOutputs.SurfaceUnfeatured).LatticeValue, chunks = 0;
            int swamp = _graph.Output(GraphOutputs.SwampWeight).LatticeValue;
            long kept = 0, flat = 0, steep = 0;
            foreach (int2 chunk in GateChunks(_graph, river, on.WaterLevel)){
                int2 origin = chunk * n;
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                // The slope below is read from the chunk's own lattice, which holds the unfeatured surface only away from shaped features.
                if (VolcanoUndergroundTests.Shaped(a, on)) continue;
                using DensityProbeResult plain = DensityProbe.Run(_graph, off, origin, DensityChunk.PassTerrain);
                long held = 0;
                for (int x = 0; x < n; x++)
                for (int z = 0; z < n; z++){
                    int c = x * n + z, top = a.Heightmap[c];
                    if (top < CaveCarver.SurfaceGateDepth) continue;
                    float slope = Slope(a, surface, x, z);
                    bool bed = Lattice(a, weight, x, z) > 0f || Lattice(a, swamp, x, z) >= CaveCarver.SurfaceGateSwamp, closed = bed || slope < CaveCarver.SurfaceGateSlope - 1e-4f;
                    bool above = true;
                    for (int y = top; y > top - CaveCarver.SurfaceGateDepth && above; y--) above = a.Solid[c * h + y] == plain.Solid[c * h + y];
                    if (closed) Assert.IsTrue(above, $"chunk {chunk}, column ({x}, {z}), slope {slope}, river bed or swamp {bed}: the carver took one of the top blocks");
                    if (closed) flat++;
                    else if (!above) steep++;
                    // The carver took the block right under the kept ones: only the gate stopped it.
                    int under = c * h + top - CaveCarver.SurfaceGateDepth;
                    if (closed && a.Solid[under] != plain.Solid[under]) held++;
                }

                if (held == 0) continue;
                kept += held;
                for (int d = 0; d < 9; d++){
                    int2 shift = new int2(d % 3 - 1, d / 3 - 1) * (n / 2);
                    if (shift.Equals(int2.zero)) continue;
                    using DensityProbeResult b = DensityProbe.Run(_graph, on, origin + shift, DensityChunk.PassTerrain);
                    for (int x = math.max(0, shift.x); x < n + math.min(0, shift.x); x++)
                    for (int z = math.max(0, shift.y); z < n + math.min(0, shift.y); z++)
                    for (int y = 0; y < h; y++){
                        byte sa = a.Solid[(x * n + z) * h + y], sb = b.Solid[((x - shift.x) * n + z - shift.y) * h + y];
                        if (sa != sb) Assert.Fail($"voxel ({origin.x + x}, {y}, {origin.y + z}), shift {shift}: {sa} from one chunk, {sb} from the other");
                    }
                }

                if (++chunks == 2) break;
            }

            TestContext.WriteLine($"{chunks} chunks, {flat} closed columns, {kept} columns where only the gate stopped the carver, {steep} steep columns opened");
            Assert.Greater(kept, 0, "the gate holds the carver somewhere in the chunks");
        }

        /// <summary>The slope over 8 blocks of the lattice value <paramref name="surface" /> at a column, as the slope channel defines it.</summary>
        private static float Slope(DensityProbeResult p, int surface, int x, int z){
            const int size = DensityLayout.LatticeSize;
            int px = x + DensityLayout.Padding, pz = z + DensityLayout.Padding, first = surface * size * size;
            float4 corner = default;
            for (int k = 0; k < 4; k++){
                int i = first + ((pz >> 2) + (k >> 1)) * size + (px >> 2) + (k & 1);
                corner[k] = (math.abs(p.Lattice[i + 1] - p.Lattice[i - 1]) + math.abs(p.Lattice[i + size] - p.Lattice[i - size])) / 8f;
            }

            return math.lerp(math.lerp(corner.x, corner.y, (px & 3) * .25f), math.lerp(corner.z, corner.w, (px & 3) * .25f), (pz & 3) * .25f);
        }

        private static float Lattice(DensityProbeResult p, int slot, int x, int z){
            const int size = DensityLayout.LatticeSize;
            int px = x + DensityLayout.Padding, pz = z + DensityLayout.Padding, i = slot * size * size + (pz >> 2) * size + (px >> 2);
            float tx = (px & 3) * .25f, tz = (pz & 3) * .25f;
            return math.lerp(math.lerp(p.Lattice[i], p.Lattice[i + 1], tx), math.lerp(p.Lattice[i + size], p.Lattice[i + size + 1], tx), tz);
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
