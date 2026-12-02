using System.Collections.Generic;
using System.Linq;
using System.Text;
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
    /// <summary>
    ///     The aquifers and the seal of WorldGen v2 (§10.8, V6a2 step 3) on the shipped graph and settings: every carved voxel
    ///     gets the class a brute-force reference gives (the window of 2 × 4 × 2 cells, the barrier, AD-66, the lava rule
    ///     and the seal, with the neighbour chunks' terrain for the halo), so the fast paths and the halo are exact; no
    ///     fluid leaks into carved air or terrain air, inside a chunk or across its seams; and a report of the flooded
    ///     shares per height band (DEC-336).
    /// </summary>
    public class DensityAquiferTests{
        private const int Height = DensityLayout.Height;
        private const int Size = DensityLayout.ChunkSize;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            FixtureVoxelIds ids = new();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _worldGen, _graph);
            Assert.IsTrue(_worldGen.Caves.Enabled, "the shipped settings carve caves");
            Assert.IsTrue(_worldGen.Caves.Aquifers, "the shipped settings have aquifers");
            Assert.IsTrue(AquiferSlots.Of(_graph).IsCreated, "the shipped graph has the aquifer outputs");
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        private static int Index(int x, int y, int z){
            return (x * Size + z) * Height + y;
        }

        /// <summary>Two chunks per class of the benchmark fixture and the hall chunks of the cave tests, as block origins.</summary>
        private static IEnumerable<int2> TestChunks(){
            return DensityFixture.Classes.SelectMany(c => DensityFixture.Chunks(c).Take(2)).Select(c => c * Size)
                .Concat(new[]{ new int2(-128, -128), new int2(-160, -64), new int2(-320, 0) });
        }

        /// <summary>The shipped settings, or a copy whose aquifers flood every cell that is not dry (threshold −1).</summary>
        private WorldGenConfig Config(bool floodAll, bool aquifers = true){
            WorldGenConfig w = _worldGen;
            if (floodAll) w.Caves.AquiferFloodThreshold = -1f;
            w.Caves.Aquifers = aquifers;
            return w;
        }

        private DensityProbeResult Probe(in WorldGenConfig w, int2 origin){
            return DensityProbe.Run(_graph, w, origin, DensityChunk.PassTerrain);
        }

        #region Against the reference

        /// <summary>
        ///     Every carved voxel above the lava level gets the class of <see cref="Reference" />, every other voxel keeps its
        ///     class: the uniform and skip paths of the substance, the candidate pruning and the halo change nothing.
        /// </summary>
        [Test]
        public void Aquifer_EqualsTheReference([Values(false, true)] bool floodAll){
            WorldGenConfig on = Config(floodAll), off = Config(floodAll, false);
            int lavaLevel = _worldGen.Caves.LavaLevel;
            long[] classes = new long[5];
            CaveWorkCounters counters = default;
            foreach (int2 origin in TestChunks()){
                using DensityProbeResult plain = Probe(off, origin);
                using DensityProbeResult carved = Probe(on, origin);
                DensityProbeResult[] sides ={
                    Probe(off, origin + new int2(-Size, 0)), Probe(off, origin + new int2(Size, 0)),
                    Probe(off, origin + new int2(0, -Size)), Probe(off, origin + new int2(0, Size))
                };
                try{
                    Reference r = new(_graph, on, origin, plain, sides);
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++)
                    for (int y = 0; y < Height; y++){
                        int i = Index(x, y, z);
                        byte before = plain.Solid[i], after = carved.Solid[i];
                        if (before != 2 || y <= lavaLevel){
                            if (after != before) Assert.Fail($"chunk {origin} ({x}, {y}, {z}): class {before} became {after} outside the aquifer's voxels");
                            continue;
                        }

                        byte expected = r.Decide(x, y, z);
                        if (after != expected)
                            Assert.Fail($"chunk {origin} ({x}, {y}, {z}): class {after}, the reference gives {expected} (substance {r.Substance(x, y, z)})");
                        classes[after]++;
                    }

                    counters.Add(carved.Counters.Caves);
                }
                finally{
                    foreach (DensityProbeResult s in sides) s.Dispose();
                }
            }

            TestContext.WriteLine($"{(floodAll ? "every aquifer flooded" : "shipped")}: air {classes[2]}, water {classes[CavePass.Flooded]}, lava {classes[3]}, rock {classes[1]}");
            TestContext.WriteLine(counters.ToString());
            Assert.Greater(classes[2], 0, "the chunks keep dry caves");
            if (!floodAll) return;
            Assert.Greater(classes[CavePass.Flooded], 0, "the chunks hold flooded caves");
            Assert.Greater(classes[1], 0, "barriers and the seal turn carved air into rock");
            Assert.Greater(counters.AquiferVoxelBlocks, 0, "some blocks need the per-voxel substance");
            Assert.Greater(counters.AquiferUniformBlocks + counters.AquiferSkippedBlocks, 0, "some blocks take a fast path");
            Assert.Greater(counters.HaloBlocks, 0, "border voxels read the halo");
        }

        /// <summary>
        ///     A brute-force copy of the aquifer (§10.8): the cells from the hash and the chunk's lattice, the nearest of all
        ///     16 window cells per voxel, the barrier against all of them, and the neighbour chunks' terrain class
        ///     (<see cref="DensityChunkBuffers.Solid" /> 0) where a neighbour voxel lies outside the chunk.
        /// </summary>
        private sealed class Reference{
            private readonly DensityProbeResult _plain;
            private readonly DensityProbeResult[] _sides;
            private readonly int2 _origin;
            private readonly uint _seed;
            private readonly CaveConfig _c;
            private readonly int _water, _lavaLevel;
            private readonly int _surface, _flood, _spread, _lava, _barrier;
            private readonly Dictionary<int3, Cell> _cells = new();
            private readonly Dictionary<int3, byte> _substance = new();

            private struct Cell{
                public int3 Centre;
                public int Kind, Level;
                public float Barrier;
            }

            public Reference(CompiledNoiseGraph graph, in WorldGenConfig w, int2 origin, DensityProbeResult plain, DensityProbeResult[] sides){
                _plain = plain;
                _sides = sides;
                _origin = origin;
                _seed = w.Seed;
                _c = w.Caves;
                _water = math.clamp(w.WaterLevel, 0, Height);
                _lavaLevel = w.Caves.LavaLevel;
                _surface = graph.Output(GraphOutputs.PreliminarySurface).LatticeValue;
                _flood = graph.Output(GraphOutputs.AquiferFloodedness).LatticeValue;
                _spread = graph.Output(GraphOutputs.AquiferSpread).LatticeValue;
                _lava = graph.Output(GraphOutputs.AquiferLava).LatticeValue;
                _barrier = graph.Output(GraphOutputs.AquiferBarrier).LatticeValue;
            }

            private static int FloorDiv(int a, int b){
                return (int)math.floor(a / (double)b);
            }

            private Cell CellAt(int i, int j, int k){
                int3 key = new(i, j, k);
                if (_cells.TryGetValue(key, out Cell cell)) return cell;
                uint h = math.hash(new int4(i, j, k, (int)_seed));
                int x = 16 * i + 4 * (1 + (int)(h % 3u)) - _origin.x;
                int z = 16 * k + 4 * (1 + (int)(h / 3u % 3u)) - _origin.y;
                int y = 12 * j + 2 + (int)(h / 9u % 8u);
                int li = DensityLayout.ChunkLatticeOffset + x / 4, lj = DensityLayout.ChunkLatticeOffset + z / 4;
                float s0 = _plain.LatticeAt(_surface, li, lj);
                float[] s ={
                    _plain.LatticeAt(_surface, li - 4, lj), _plain.LatticeAt(_surface, li + 4, lj),
                    _plain.LatticeAt(_surface, li, lj - 4), _plain.LatticeAt(_surface, li, lj + 4)
                };
                int top = 12 * j + 11, kind = 0, level = 0;
                bool sea = _c.AquiferSeaReach >= 0 && new[]{ s0 }.Concat(s).Any(v => v < _water && top >= v - _c.AquiferSeaReach);
                if (sea){
                    kind = 1;
                    level = _water;
                }
                else if (y <= s0 - 8 && _plain.LatticeAt(_flood, li, lj) > _c.AquiferFloodThreshold){
                    float lowest = math.min(s0, math.min(math.min(s[0], s[1]), math.min(s[2], s[3])));
                    level = 40 * FloorDiv(y, 40) + 20 + (int)math.round(_plain.LatticeAt(_spread, li, lj) * 2) * 5;
                    level = math.min(level, (int)math.floor(lowest) - 4);
                    float lavaNoise = _plain.LatticeAt(_lava, li, lj);
                    kind = level < _c.AquiferWaterMinLevel || level <= _c.AquiferLavaMaxLevel && math.abs(lavaNoise) > _c.AquiferLavaThreshold ? 2 : 1;
                }

                cell = new Cell{ Centre = new int3(x, y, z), Kind = kind, Level = level, Barrier = _plain.LatticeAt(_barrier, li, lj) };
                _cells[key] = cell;
                return cell;
            }

            private static byte Sub(in Cell c, int y){
                return c.Kind != 0 && y < c.Level ? (byte)c.Kind : (byte)0;
            }

            /// <summary>0 air, 1 water, 2 lava, 3 barrier at chunk-relative (x, y, z).</summary>
            public byte Substance(int x, int y, int z){
                int3 p = new(x, y, z);
                if (_substance.TryGetValue(p, out byte known)) return known;
                int x0 = 4 * FloorDiv(x, 4), z0 = 4 * FloorDiv(z, 4), y0 = 8 * (y / 8);
                int i0 = FloorDiv(_origin.x + x0 - 8, 16), k0 = FloorDiv(_origin.y + z0 - 8, 16), j0 = FloorDiv(y0, 12) - 1;
                List<Cell> cells = new(16);
                for (int dj = 0; dj < 4; dj++)
                for (int dk = 0; dk < 2; dk++)
                for (int di = 0; di < 2; di++)
                    cells.Add(CellAt(i0 + di, j0 + dj, k0 + dk));
                // DEC-431: the geometry at the warped position (exact integers, 1 / 64 block).
                int3 warp = AquiferPass.WarpBox.Of(new int3(_origin.x + x0, y0, _origin.y + z0), _seed).At(x - x0, y - y0, z - z0);
                int best = 0;
                long bestD = long.MaxValue;
                for (int c = 0; c < cells.Count; c++){
                    long d2 = AquiferPass.WarpedD2(cells[c].Centre - p, warp);
                    if (d2 < bestD){
                        bestD = d2;
                        best = c;
                    }
                }

                byte s = Sub(cells[best], y);
                foreach (Cell o in cells){
                    if (Sub(o, y) == s) continue;
                    int3 dc = o.Centre - cells[best].Centre;
                    long f = AquiferPass.WarpedD2(o.Centre - p, warp) - bestD;
                    long w = math.clamp((int)math.round(AquiferPass.BarrierBase + AquiferPass.BarrierScale * (0.5f * (cells[best].Barrier + o.Barrier))),
                        AquiferPass.BarrierMin, AquiferPass.BarrierMax);
                    if (!AquiferPass.IsBarrier(f, dc, w)) continue;
                    s = 3;
                    break;
                }

                _substance[p] = s;
                return s;
            }

            private byte Pred(int3 q){
                if (q.y <= _lavaLevel) return 0;
                byte s = Substance(q.x, q.y, q.z);
                return s == 3 ? (byte)0 : s;
            }

            private bool Open(int3 q){
                if (q.y < 0) return false;
                if (q.x < 0) return _sides[0].Solid[Index(q.x + Size, q.y, q.z)] == 0;
                if (q.x >= Size) return _sides[1].Solid[Index(q.x - Size, q.y, q.z)] == 0;
                if (q.z < 0) return _sides[2].Solid[Index(q.x, q.y, q.z + Size)] == 0;
                if (q.z >= Size) return _sides[3].Solid[Index(q.x, q.y, q.z - Size)] == 0;
                return _plain.Solid[Index(q.x, q.y, q.z)] == 0;
            }

            private static readonly int3[] Steps ={ new(0, -1, 0), new(0, 1, 0), new(-1, 0, 0), new(1, 0, 0), new(0, 0, -1), new(0, 0, 1) };

            /// <summary>The class of carved air voxel (x, y, z) after the aquifer and the seal.</summary>
            public byte Decide(int x, int y, int z){
                int3 p = new(x, y, z);
                byte s = Substance(x, y, z);
                if (s == 3) return 1;
                if (s != 0){
                    bool dry = Steps.Select(d => p + d).Any(q => q.y >= _water && q.y < Height && Open(q));
                    if (!dry){
                        if (s == 2 && Steps.Select(d => p + d).Any(q => q.y >= 0 && q.y < Height && (Pred(q) == 1 || q.y < _water && Open(q)))) return 1;
                        return s == 1 ? CavePass.Flooded : (byte)3;
                    }
                }

                // The seal: the upper and side neighbours.
                for (int d = 1; d < 6; d++){
                    int3 q = p + Steps[d];
                    if (q.y >= Height) continue;
                    if (Pred(q) != 0 || q.y < _water && Open(q)) return 1;
                }

                return 2;
            }
        }

        #endregion

        #region Leaks

        /// <summary>
        ///     No fluid leaks (§10.8): no aquifer water or lava has carved air beside or under it, or terrain air above the
        ///     sea next to it, and no aquifer lava has water next to it, inside a chunk or across its +x and +z seams.
        /// </summary>
        [Test]
        public void Aquifer_NeverLeaks([Values(false, true)] bool floodAll){
            WorldGenConfig on = Config(floodAll);
            int water = math.clamp(_worldGen.WaterLevel, 0, Height), lavaLevel = _worldGen.Caves.LavaLevel;
            long fluid = 0, seamFluid = 0;
            List<string> failures = new();

            bool IsFluid(byte cls, int y){
                return cls == CavePass.Flooded || cls == 3 && y > lavaLevel;
            }

            bool IsWater(byte cls, int y){
                return cls == CavePass.Flooded || cls == 0 && y < water;
            }

            // a: a fluid voxel's class at y; b: the class of its neighbour at y + dy (dy −1 under, 0 beside, 1 over).
            void Check(byte a, byte b, int y, int dy, string where){
                int yb = y + dy;
                if (dy <= 0 && b == 2) failures.Add($"{where}: fluid {a} with carved air {(dy < 0 ? "under" : "beside")} it");
                if (b == 0 && yb >= water) failures.Add($"{where}: fluid {a} next to terrain air above the sea");
                if (a == 3 && IsWater(b, yb)) failures.Add($"{where}: aquifer lava next to water");
            }

            foreach (int2 origin in TestChunks()){
                using DensityProbeResult c = Probe(on, origin);
                using DensityProbeResult east = Probe(on, origin + new int2(Size, 0));
                using DensityProbeResult north = Probe(on, origin + new int2(0, Size));
                NativeArray<byte> s = c.Solid;
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = lavaLevel + 1; y < Height; y++){
                    byte a = s[Index(x, y, z)];
                    if (!IsFluid(a, y)) continue;
                    fluid++;
                    string where = $"chunk {origin} ({x}, {y}, {z})";
                    Check(a, s[Index(x, y - 1, z)], y, -1, where);
                    if (y + 1 < Height){
                        byte up = s[Index(x, y + 1, z)];
                        if (up == 0 && y + 1 >= water) failures.Add($"{where}: fluid {a} under terrain air above the sea");
                        if (a == 3 && IsWater(up, y + 1)) failures.Add($"{where}: aquifer lava under water");
                    }

                    if (x > 0) Check(a, s[Index(x - 1, y, z)], y, 0, where);
                    if (x < Size - 1) Check(a, s[Index(x + 1, y, z)], y, 0, where);
                    if (z > 0) Check(a, s[Index(x, y, z - 1)], y, 0, where);
                    if (z < Size - 1) Check(a, s[Index(x, y, z + 1)], y, 0, where);
                }

                for (int k = 0; k < Size; k++)
                for (int y = lavaLevel + 1; y < Height; y++){
                    (byte, byte)[] pairs ={
                        (s[Index(Size - 1, y, k)], east.Solid[Index(0, y, k)]),
                        (s[Index(k, y, Size - 1)], north.Solid[Index(k, y, 0)])
                    };
                    foreach ((byte a, byte b) in pairs){
                        string where = $"seam of chunk {origin} at k {k}, y {y}";
                        if (IsFluid(a, y)){
                            seamFluid++;
                            Check(a, b, y, 0, where);
                        }

                        if (IsFluid(b, y)){
                            seamFluid++;
                            Check(b, a, y, 0, where);
                        }
                    }
                }
            }

            TestContext.WriteLine($"{(floodAll ? "every aquifer flooded" : "shipped")}: {fluid} aquifer fluid voxels, {seamFluid} on a seam, {failures.Count} leaks");
            Assert.IsEmpty(failures, string.Join("\n", failures.Take(10)));
            if (floodAll){
                Assert.Greater(fluid, 0, "the chunks hold aquifer fluid");
                Assert.Greater(seamFluid, 0, "aquifer fluid reaches the seams");
            }
        }

        #endregion

        #region Report

        /// <summary>
        ///     The aquifer per 32-block height band over <c>Temp/aquifer-report.size</c>² chunks (default 12²) around the
        ///     origin, seed 1337: carved voxels above the lava level and the shares the aquifer makes water, lava and rock
        ///     (barrier, seal, AD-66), written to <c>Temp/aquifer-report.txt</c> (Q2 of step 3, DEC-336). Below the table it
        ///     lists review spots (DEC-339): the chunks with the most aquifer water, barrier walls, caves under the sea and
        ///     aquifer lava, each with a standing spot in carved air beside that feature.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        [Timeout(3600000)]
        public void Aquifer_Report(){
            int n = System.IO.File.Exists("Temp/aquifer-report.size") ? int.Parse(System.IO.File.ReadAllText("Temp/aquifer-report.size").Trim()) : 12;
            const int band = 32;
            int lavaLevel = _worldGen.Caves.LavaLevel, water = math.clamp(_worldGen.WaterLevel, 0, Height);
            long[,] counts = new long[Height / band, 5];
            CaveWorkCounters counters = default;
            WorldGenConfig off = Config(false, false);
            var spots = new System.Collections.Generic.List<(long score, string line)>[4];
            for (int s = 0; s < 4; s++) spots[s] = new();
            for (int cz = 0; cz < n; cz++)
            for (int cx = 0; cx < n; cx++){
                int2 origin = new int2(cx - n / 2, cz - n / 2) * Size;
                using DensityProbeResult plain = Probe(off, origin);
                using DensityProbeResult on = Probe(_worldGen, origin);
                counters.Add(on.Counters.Caves);
                for (int i = 0; i < plain.Solid.Length; i++){
                    int y = i % Height;
                    if (y <= lavaLevel || plain.Solid[i] != 2) continue;
                    counts[y / band, 0]++;
                    byte after = on.Solid[i];
                    counts[y / band, after == 2 ? 1 : after == CavePass.Flooded ? 2 : after == 3 ? 3 : 4]++;
                }

                AddSpots(plain, on, origin, lavaLevel, water, spots);
            }

            StringBuilder sb = new();
            sb.AppendLine($"{n}² chunks around the origin, seed {DensityFixture.Seed}, sea level {water}, flood threshold {_worldGen.Caves.AquiferFloodThreshold}, " +
                          $"sea reach {_worldGen.Caves.AquiferSeaReach}, lava level ≤ {_worldGen.Caves.AquiferLavaMaxLevel} and |lava| > {_worldGen.Caves.AquiferLavaThreshold}, " +
                          $"always lava below level {_worldGen.Caves.AquiferWaterMinLevel}");
            sb.AppendLine("band       carved      air    water     lava     rock");
            long[] total = new long[5];
            for (int b = 0; b < Height / band; b++){
                if (counts[b, 0] == 0) continue;
                double c = counts[b, 0];
                sb.AppendLine($"{b * band,3}–{b * band + band - 1,3} {counts[b, 0],10} {counts[b, 1] / c,8:P1} {counts[b, 2] / c,8:P1} {counts[b, 3] / c,8:P1} {counts[b, 4] / c,8:P1}");
                for (int k = 0; k < 5; k++) total[k] += counts[b, k];
            }

            double t = math.max(1, total[0]);
            sb.AppendLine($"all     {total[0],10} {total[1] / t,8:P1} {total[2] / t,8:P1} {total[3] / t,8:P1} {total[4] / t,8:P1}");
            sb.AppendLine(counters.ToString());
            string[] titles = {
                "aquifer water surfaces (stand in the air above the water)", "barrier walls (stand in the air, the wall holds water behind it)",
                "caves under the sea (carved voxels under columns 8+ below sea level: air / water / rock)",
                "aquifer lava above the lava floor (stand in the air above the lava)"
            };
            for (int s = 0; s < 4; s++){
                sb.AppendLine();
                sb.AppendLine($"Spots: {titles[s]}");
                foreach ((long _, string line) in spots[s].OrderByDescending(p => p.score).Take(8)) sb.AppendLine("  " + line);
            }

            System.IO.Directory.CreateDirectory("Temp");
            System.IO.File.WriteAllText("Temp/aquifer-report.txt", sb.ToString());
            TestContext.WriteLine(sb.ToString());
        }

        /// <summary>
        ///     The review spots of one chunk for <see cref="Aquifer_Report" />: per kind the chunk's count and one standing
        ///     spot (world x y z) in carved air next to the feature, or none.
        /// </summary>
        private static void AddSpots(DensityProbeResult plain, DensityProbeResult on, int2 origin, int lavaLevel, int water,
            System.Collections.Generic.List<(long score, string line)>[] spots){
            byte At(int x, int z, int y) =>
                x < 0 || x >= Size || z < 0 || z >= Size || y < 0 || y >= Height ? (byte)255 : on.Solid[(x * Size + z) * Height + y];
            long[] count = new long[4];
            string[] spot = new string[4];
            long seaAir = 0, seaWater = 0, seaRock = 0;
            int2[] dirs = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };
            string[] look = { "+x (yaw 90)", "-x (yaw 270)", "+z (yaw 0)", "-z (yaw 180)" };
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                bool sea = plain.Heightmap[x * Size + z] < water - 8;
                for (int y = lavaLevel + 1; y < Height - 2; y++){
                    int i = (x * Size + z) * Height + y;
                    if (plain.Solid[i] != 2) continue;
                    byte after = on.Solid[i];
                    int wx = origin.x + x, wz = origin.y + z;
                    if (sea){
                        if (after == 2) seaAir++;
                        else if (after == CavePass.Flooded) seaWater++;
                        else seaRock++;
                        count[2]++;
                        if (spot[2] == null && after == 2) spot[2] = $"air at {wx} {y} {wz}";
                    }

                    if (after == CavePass.Flooded){
                        count[0]++;
                        if (spot[0] == null && At(x, z, y + 1) == 2 && At(x, z, y + 2) == 2) spot[0] = $"tp {wx} {y + 2} {wz} (water top y {y})";
                    }
                    else if (after == 3){
                        count[3]++;
                        if (spot[3] == null && At(x, z, y + 1) == 2 && At(x, z, y + 2) == 2) spot[3] = $"tp {wx} {y + 2} {wz} (lava top y {y})";
                    }
                    else if (after == 1){
                        count[1]++;
                        if (spot[1] != null) continue;
                        // A barrier voxel with carved air on one side and aquifer water within 6 blocks on the other.
                        for (int d = 0; d < 4 && spot[1] == null; d++){
                            int2 a = new int2(x, z) - dirs[d];
                            if (At(a.x, a.y, y) != 2 || At(a.x, a.y, y + 1) != 2) continue;
                            for (int k = 1; k <= 6; k++){
                                int2 b = new int2(x, z) + dirs[d] * k;
                                byte c = At(b.x, b.y, y);
                                if (c == CavePass.Flooded){
                                    spot[1] = $"tp {origin.x + a.x} {y} {origin.y + a.y}, look {look[d]}, wall {k} thick at y {y}";
                                    break;
                                }

                                if (c == 2 || c == 255) break;
                            }
                        }
                    }
                }
            }

            if (spot[2] != null) spot[2] += $" ({seaAir} air / {seaWater} water / {seaRock} rock)";
            for (int s = 0; s < 4; s++)
                if (spot[s] != null)
                    spots[s].Add((count[s], $"chunk {origin.x} {origin.y}: {count[s]} voxels, {spot[s]}"));
        }

        #endregion
    }
}
