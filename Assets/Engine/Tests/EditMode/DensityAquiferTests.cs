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
    ///     The aquifers and the seal of WorldGen v2 (§10.8) on the shipped graph and settings: every carved voxel
    ///     gets the class a brute-force reference gives (the window of 2 × 4 × 2 cells, the barrier, the dry rule beside terrain air, the lava rule
    ///     and the seal, with the neighbour chunks' terrain for the halo), so the fast paths and the halo are exact; no
    ///     fluid leaks into carved air or terrain air, inside a chunk or across its seams; and a report of the flooded
    ///     shares per height band.
    /// </summary>
    [Category(TestAreas.Caves)]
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

        /// <summary>The Desert lake over a canyon (seed 1337): the lake and the canyon under and beside it.</summary>
        private static readonly int2[] LakeChunks ={ new(1504, -768), new(1536, -768) };

        /// <summary>Mountain and cliff chunks of the benchmark fixture, and the same half a chunk on, as block origins: their borders cut steep walls.</summary>
        private static IEnumerable<int2> FloodedWalls =>
            new[]{ DensityChunkClass.Massif, DensityChunkClass.TallMassif, DensityChunkClass.CoastalCliff }
                .SelectMany(c => DensityFixture.Chunks(c).Take(2)).SelectMany(c => new[]{ c * Size, c * Size + new int2(16, 12) });

        /// <summary>Chunks whose caves come near water, some of it in a neighbour chunk (seed 1337).</summary>
        private static readonly int2[] SeaChunks ={ new(192, 32), new(1376, 192), new(-1120, -1216), new(1248, -960) };

        /// <summary>Two chunks per class of the benchmark fixture, the hall chunks of the cave tests and the lake chunks, as block origins.</summary>
        private static IEnumerable<int2> TestChunks(){
            return DensityFixture.Classes.SelectMany(c => DensityFixture.Chunks(c).Take(2)).Select(c => c * Size)
                .Concat(new[]{ new int2(-128, -128), new int2(-160, -64), new int2(-320, 0) }).Concat(LakeChunks);
        }

        /// <summary>The shipped settings, or a copy whose aquifers flood every cell that is not dry (threshold −1).</summary>
        private WorldGenConfig Config(bool floodAll, bool aquifers = true){
            WorldGenConfig w = _worldGen;
            if (floodAll) w.Caves.AquiferFloodThreshold = -1f;
            w.Caves.Aquifers = aquifers;
            // The other water (sea caves, floor pools, the dressing's pools and terraces) has its own tests.
            w.Caves.SeaCaves = false;
            w.Caves.FloorPools = false;
            w.Caves.Dressing = false;
            return w;
        }

        private DensityProbeResult Probe(in WorldGenConfig w, int2 origin){
            return DensityProbe.Run(_graph, w, origin, DensityChunk.PassTerrain);
        }

        #region Against the reference

        /// <summary>
        ///     Every carved voxel above the lava level gets the class of <see cref="Reference" />, every other voxel keeps its
        ///     class: the uniform path of the substance, the candidate pruning and the halo change nothing.
        /// </summary>
        [Test]
        public void Aquifer_EqualsTheReference([Values(false, true)] bool floodAll){
            WorldGenConfig on = Config(floodAll), off = Config(floodAll, false);
            long[] classes = new long[5];
            CaveWorkCounters counters = default;
            foreach (int2 origin in TestChunks()) AgainstTheReference(on, off, origin, classes, ref counters);

            TestContext.WriteLine($"{(floodAll ? "every aquifer flooded" : "shipped")}: air {classes[2]}, water {classes[CavePass.Flooded]}, lava {classes[3]}, rock {classes[1]}");
            TestContext.WriteLine(counters.ToString());
            Assert.Greater(classes[2], 0, "the chunks keep dry caves");
            Assert.AreEqual(0, classes[CavePass.Flooded], "the aquifer holds no water");
            if (!floodAll) return;
            Assert.Greater(classes[3], 0, "the chunks hold aquifer lava");
            Assert.Greater(classes[1], 0, "barriers and the seal turn carved air into rock");
            Assert.Greater(counters.AquiferVoxelBlocks, 0, "some blocks need the per-voxel substance");
            Assert.Greater(counters.AquiferUniformBlocks, 0, "some blocks take the uniform fast path");
            Assert.Greater(counters.HaloBlocks, 0, "border voxels read the halo");
        }

        /// <summary>
        ///     The same without the rock skin and with every cell dry, so carved air lies right beside the sea: all rock is the
        ///     seal against its water, in the chunk and across its borders, and no lava block hides a block taken as quiet.
        /// </summary>
        [Test]
        public void Aquifer_BesideTheSea_EqualsTheReference(){
            WorldGenConfig on = Config(false), off = Config(false, false);
            on.Caves.WaterSkin = off.Caves.WaterSkin = float2.zero;
            on.Caves.AquiferFloodThreshold = off.Caves.AquiferFloodThreshold = 2f;
            long[] classes = new long[5];
            CaveWorkCounters counters = default;
            foreach (int2 origin in TestChunks().Concat(SeaChunks)) AgainstTheReference(on, off, origin, classes, ref counters);
            TestContext.WriteLine($"air {classes[2]}, lava {classes[3]}, rock {classes[1]}\n{counters}");
            Assert.AreEqual(0, classes[3], "no cell holds lava");
            Assert.Greater(classes[1], 0, "the seal closes carved air beside the sea");
        }

        /// <summary>
        ///     The same with the sea far up the mountains, whose steep walls then stand in water, some of them at a chunk's border.
        /// </summary>
        [Test]
        public void Aquifer_BesideFloodedWalls_EqualsTheReference(){
            WorldGenConfig on = Config(false), off = Config(false, false);
            on.WaterLevel = off.WaterLevel = 230;
            on.Caves.WaterSkin = off.Caves.WaterSkin = float2.zero;
            on.Caves.AquiferFloodThreshold = off.Caves.AquiferFloodThreshold = 2f;
            long[] classes = new long[5];
            CaveWorkCounters counters = default;
            foreach (int2 origin in FloodedWalls) AgainstTheReference(on, off, origin, classes, ref counters);
            TestContext.WriteLine($"air {classes[2]}, rock {classes[1]}\n{counters}");
            Assert.Greater(classes[1], 0, "the seal closes carved air beside the water");
        }

        /// <summary>
        ///     The rule the aquifer (<see cref="AquiferPass.RockAround" />) and the rock skin's search for water rest on: with every cave, sea
        ///     cave, pool and volcano of the shipped settings, no pass opens terrain air or water (class 0) in a block the terrain marks as rock.
        /// </summary>
        [Test]
        public void RockBlocks_HoldNoTerrainAirOrWater([Values(false, true)] bool floodAll){
            WorldGenConfig w = _worldGen;
            if (floodAll) w.Caves.AquiferFloodThreshold = -1f;
            Assert.IsTrue(w.Caves.SeaCaves && w.Caves.FloorPools && w.Caves.Dressing, "the shipped settings have all the other water");
            IEnumerable<int2> origins = DensityFixture.AllChunks().Select(c => c.Chunk).Concat(DensityFixture.VolcanoChunks(_graph, w).Select(c => c.Chunk))
                .Concat(DensityFixture.IslandChunks(_graph, w).Select(c => c.Chunk)).Concat(DensityFixture.VentChunks(_graph, w).Select(c => c.Chunk))
                .Concat(DensityFixture.Dolines).Concat(DensityFixture.Highlights).Concat(DensityFixture.Crystals).Concat(DensityFixture.CaveRivers)
                .Concat(DensityFixture.SeaCaves).Concat(DensityFixture.Tubes).Concat(DensityFixture.Geodes)
                .Select(c => c * Size).Concat(TestChunks()).Concat(SeaChunks).Concat(FloodedWalls).Distinct();
            long[] classes = new long[5];
            int chunks = 0;
            foreach (DensityProbeResult p in Probes.Each(_graph, w, origins, DensityChunk.PassTerrain)){
                int2 origin = p.Origin;
                chunks++;
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 0; y < Height; y++){
                    if (p.BlockState[(z / 4 * DensityLayout.CellColumns + x / 4) * DensityLayout.BlocksPerColumn + y / DensityLayout.BlockHeight] != 1) continue;
                    byte solid = p.Solid[Index(x, y, z)];
                    if (solid == 0) Assert.Fail($"chunk at {origin}: terrain air or water at ({x}, {y}, {z}) in a block of rock");
                    classes[solid]++;
                }
            }

            TestContext.WriteLine($"{chunks} chunks, in blocks of rock: rock {classes[1]}, air {classes[2]}, lava {classes[3]}, water {classes[CavePass.Flooded]}");
            Assert.Greater(classes[2], 0, "caves in blocks of rock");
            Assert.Greater(classes[CavePass.Flooded], 0, "water caves in blocks of rock");
        }

        /// <summary>
        ///     The block states answer for the voxels: a block has rock around it exactly where none of its own voxels below the highest
        ///     water level, nor any that touches them from the side or from above inside the chunk, lies in a block that is not all rock.
        /// </summary>
        [Test]
        public unsafe void RockAround_AnswersForTheVoxels(){
            const int cells = DensityLayout.CellColumns, blocks = Height / DensityLayout.BlockHeight;
            Unity.Mathematics.Random random = new(77);
            byte* states = stackalloc byte[cells * cells * blocks];
            int rocks = 0;
            for (int round = 0; round < 12; round++){
                for (int i = 0; i < cells * cells * blocks; i++) states[i] = (byte)(random.NextInt(8) != 0 ? 1 : random.NextInt(2) * 2);
                int maxLevel = random.NextInt(0, Height + 1);

                // Terrain air or water may lie at (x, y, z).
                bool Open(int x, int y, int z){
                    return x >= 0 && x < Size && z >= 0 && z < Size && y < maxLevel && states[(z / 4 * cells + x / 4) * blocks + y / DensityLayout.BlockHeight] != 1;
                }

                for (int bx = 0; bx < cells; bx++)
                for (int bz = 0; bz < cells; bz++)
                for (int k = 0; k < blocks; k++){
                    bool open = false;
                    for (int v = 0; v < 4 * 4 * DensityLayout.BlockHeight && !open; v++){
                        int x = bx * 4 + v % 4, z = bz * 4 + v / 4 % 4, y = k * DensityLayout.BlockHeight + v / 16;
                        open = Open(x, y, z) || Open(x - 1, y, z) || Open(x + 1, y, z) || Open(x, y, z - 1) || Open(x, y, z + 1) || Open(x, y + 1, z);
                    }

                    bool rock = AquiferPass.RockAround(states, bx, k, bz, maxLevel);
                    if (rock == open) Assert.Fail($"block ({bx}, {k}, {bz}), level {maxLevel}: rock around it {rock}, open voxels {open}");
                    if (rock) rocks++;
                }
            }

            Assert.Greater(rocks, 1000);
        }

        /// <summary>
        ///     The border is closed exactly for a block that has no voxel below the highest water level beside a halo block at or above the
        ///     first open one of its halo column. The halo's ranges are given, so no terrain is read.
        /// </summary>
        [Test]
        public unsafe void ClosedBorder_AnswersForTheHalo(){
            const int cells = DensityLayout.CellColumns, blocks = Height / DensityLayout.BlockHeight;
            Unity.Mathematics.Random random = new(78);
            int* first = stackalloc int[AquiferPass.HaloColumns];
            DensityChunkBuffers b = default;
            b.HaloFirst = first;
            DensityTerrainGraph none = default;
            int closed = 0, opened = 0;
            for (int round = 0; round < 40; round++){
                for (int h = 0; h < AquiferPass.HaloColumns; h++) first[h] = random.NextInt(0, blocks + 1);
                int maxLevel = random.NextInt(0, Height + 1);
                for (int bx = 0; bx < cells; bx++)
                for (int bz = 0; bz < cells; bz++)
                for (int k = 0; k < blocks; k++){
                    // The halo columns lie west, east, south and north, eight each.
                    bool open = bx == 0 && k >= first[bz] || bx == cells - 1 && k >= first[cells + bz] || bz == 0 && k >= first[2 * cells + bx] ||
                                bz == cells - 1 && k >= first[3 * cells + bx];
                    bool expected = !open || k * DensityLayout.BlockHeight >= maxLevel, got = AquiferPass.ClosedBorder(none, bx, k, bz, maxLevel, ref b);
                    if (got != expected) Assert.Fail($"block ({bx}, {k}, {bz}), level {maxLevel}: closed {got}, expected {expected}");
                    if (got) closed++;
                    else opened++;
                }
            }

            Assert.Greater(closed, 1000);
            Assert.Greater(opened, 1000);
        }

        /// <summary>
        ///     Checks every voxel of the chunk at <paramref name="origin" /> against <see cref="Reference" />, adds the
        ///     carved classes and the cave counters, and returns the reference.
        /// </summary>
        private Reference AgainstTheReference(in WorldGenConfig on, in WorldGenConfig off, int2 origin, long[] classes, ref CaveWorkCounters counters){
            int lavaLevel = on.Caves.LavaLevel;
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
                return r;
            }
            finally{
                foreach (DensityProbeResult s in sides) s.Dispose();
            }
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
            private readonly Dictionary<int3, (List<Cell> Cells, AquiferPass.WarpBox Warp)> _blocks = new();

            public struct Cell{
                /// <summary>Chunk-relative.</summary>
                public int3 Centre;

                public int Kind, Level;
                public float Barrier;
            }

            /// <summary>The cells the reference has built so far.</summary>
            public IEnumerable<Cell> KnownCells => _cells.Values;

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

            /// <summary>World cell (i, j, k), from this chunk's lattice.</summary>
            public Cell CellAt(int i, int j, int k){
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
                int kind = 0, level = 0;
                if (y <= s0 - 8 && _plain.LatticeAt(_flood, li, lj) > _c.AquiferFloodThreshold){
                    float lowest = math.min(s0, math.min(math.min(s[0], s[1]), math.min(s[2], s[3])));
                    level = 40 * FloorDiv(y, 40) + 20 + (int)math.round(_plain.LatticeAt(_spread, li, lj) * 2) * 5;
                    level = math.min(level, (int)math.floor(lowest) - math.max(_c.AquiferSurfaceDepth, 4));
                    float lavaNoise = _plain.LatticeAt(_lava, li, lj);
                    // Lava or dry: the aquifer holds no water.
                    if (level < _c.AquiferWaterMinLevel || level <= _c.AquiferLavaMaxLevel && math.abs(lavaNoise) > _c.AquiferLavaThreshold) kind = 2;
                    else level = 0;
                }

                cell = new Cell{ Centre = new int3(x, y, z), Kind = kind, Level = level, Barrier = _plain.LatticeAt(_barrier, li, lj) };
                _cells[key] = cell;
                return cell;
            }

            /// <summary>The lowest y of the dry band under the surface of the block column at (x0, z0): from its lowest preliminary surface corner.</summary>
            public int Cap(int x0, int z0){
                int li = DensityLayout.ChunkLatticeOffset + x0 / 4, lj = DensityLayout.ChunkLatticeOffset + z0 / 4;
                float lowest = math.min(math.min(_plain.LatticeAt(_surface, li, lj), _plain.LatticeAt(_surface, li + 1, lj)),
                    math.min(_plain.LatticeAt(_surface, li, lj + 1), _plain.LatticeAt(_surface, li + 1, lj + 1)));
                if (float.IsNaN(lowest)) return int.MaxValue;
                return (int)math.floor(lowest) - _c.AquiferSurfaceDepth;
            }

            private static byte Sub(in Cell c, int y){
                return c.Kind != 0 && y < c.Level ? (byte)c.Kind : (byte)0;
            }

            /// <summary>From where up <see cref="SubstanceOnce" /> is air all the way in a column, whatever its cells hold.</summary>
            public int DryFrom(int x, int z){
                return _c.AquiferSurfaceDepth > 0 ? math.clamp(Cap(4 * FloorDiv(x, 4), 4 * FloorDiv(z, 4)), 0, Height) : Height;
            }

            /// <summary>0 air, 2 lava, 3 barrier at chunk-relative (x, y, z).</summary>
            public byte Substance(int x, int y, int z){
                int3 p = new(x, y, z);
                if (!_substance.TryGetValue(p, out byte s)) _substance[p] = s = SubstanceOnce(x, y, z);
                return s;
            }

            /// <summary><see cref="Substance" /> for a caller that asks for each voxel once: its result is not remembered.</summary>
            public byte SubstanceOnce(int x, int y, int z){
                int3 p = new(x, y, z);
                int x0 = 4 * FloorDiv(x, 4), z0 = 4 * FloorDiv(z, 4), y0 = 8 * (y / 8);
                int3 block = new(x0, y0, z0);
                if (!_blocks.TryGetValue(block, out (List<Cell> Cells, AquiferPass.WarpBox Warp) entry)){
                    int i0 = FloorDiv(_origin.x + x0 - 8, 16), k0 = FloorDiv(_origin.y + z0 - 8, 16), j0 = FloorDiv(y0, 12) - 1;
                    List<Cell> window = new(16);
                    for (int dj = 0; dj < 4; dj++)
                    for (int dk = 0; dk < 2; dk++)
                    for (int di = 0; di < 2; di++)
                        window.Add(CellAt(i0 + di, j0 + dj, k0 + dk));
                    entry = (window, AquiferPass.WarpBox.Of(new int3(_origin.x + x0, y0, _origin.y + z0), _seed));
                    _blocks[block] = entry;
                }

                // The band under the surface stays dry.
                if (_c.AquiferSurfaceDepth > 0 && y >= Cap(x0, z0)) return 0;

                List<Cell> cells = entry.Cells;
                // The geometry at the warped position q = p + warp, in doubles: the warp is in 1 / 64 block, so every
                // distance here is exact and the order of the cells is the job's.
                int3 warp = entry.Warp.At(x - x0, y - y0, z - z0);
                double3 q = new double3(p) + new double3(warp) / AquiferPass.WarpUnit;
                int best = 0;
                double bestD = double.MaxValue;
                for (int c = 0; c < cells.Count; c++){
                    double d2 = math.lengthsq(new double3(cells[c].Centre) - q);
                    if (d2 < bestD){
                        bestD = d2;
                        best = c;
                    }
                }

                // A barrier where q lies within b / 4 of the bisector of the nearest centre and a centre of another
                // substance: (|o − q|² − |n − q|²) / (2 |o − n|) ≤ b / 4, squared.
                byte s = Sub(cells[best], y);
                foreach (Cell o in cells){
                    if (Sub(o, y) == s) continue;
                    double f = math.lengthsq(new double3(o.Centre) - q) - bestD;
                    double dc2 = math.lengthsq(new double3(o.Centre - cells[best].Centre));
                    int w = math.clamp((int)math.round(AquiferPass.BarrierBase + AquiferPass.BarrierScale * (0.5f * (cells[best].Barrier + o.Barrier))),
                        AquiferPass.BarrierMin, AquiferPass.BarrierMax);
                    if (4 * f * f > dc2 * w * w) continue;
                    s = 3;
                    break;
                }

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
                    bool dry = Steps.Where((d, i) => !(i == 1 && y + 1 == _water)).Select(d => p + d).Any(q => q.y >= _water && q.y < Height && Open(q));
                    if (!dry){
                        if (Steps.Select(d => p + d).Any(q => q.y >= 0 && q.y < Height && q.y < _water && Open(q))) return 1;
                        return 3;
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
                        if (up == 0 && y + 1 >= water && !(a == CavePass.Flooded && y + 1 == water)) failures.Add($"{where}: fluid {a} under terrain air above the sea");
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

        #region Across the seam

        /// <summary>
        ///     One substance per world position (§10.8): the reference built from a chunk's lattice and the one built from
        ///     its +x or +z neighbour's give bit-equal shared cells (centre, kind, level, barrier noise) and the same
        ///     substance on both sides of the seam, so both chunks' seals predict the same fluid there.
        /// </summary>
        [Test]
        public void Aquifer_SameOnBothSidesOfASeam([Values(false, true)] bool floodAll){
            WorldGenConfig on = Config(floodAll), off = Config(floodAll, false);
            int lavaLevel = _worldGen.Caves.LavaLevel;
            long cells = 0, voxels = 0, fluid = 0;
            foreach (int2 origin in TestChunks()){
                using ProbeMap chunks = Probes.Map(_graph, off, new[]{ origin, origin + new int2(Size, 0), origin + new int2(0, Size) }, DensityChunk.PassTerrain);
                DensityProbeResult a = chunks[origin];
                foreach (bool alongX in new[]{ true, false }){
                    int2 step = alongX ? new int2(Size, 0) : new int2(0, Size);
                    DensityProbeResult b = chunks[origin + step];
                    Reference ra = new(_graph, on, origin, a, alongX ? new[]{ null, b, null, null } : new[]{ null, null, null, b });
                    Reference rb = new(_graph, on, origin + step, b, alongX ? new[]{ a, null, null, null } : new[]{ null, null, a, null });
                    // The world cells both tables hold: the two cell columns next to the seam.
                    int i0 = (origin.x >> 4) + (alongX ? 1 : -1), k0 = (origin.y >> 4) + (alongX ? -1 : 1);
                    for (int j = AquiferPass.MinJ; j < AquiferPass.MinJ + AquiferPass.TableLayers; j++)
                    for (int dk = 0; dk < (alongX ? 4 : 2); dk++)
                    for (int di = 0; di < (alongX ? 2 : 4); di++){
                        Reference.Cell ca = ra.CellAt(i0 + di, j, k0 + dk), cb = rb.CellAt(i0 + di, j, k0 + dk);
                        int3 wa = ca.Centre + new int3(origin.x, 0, origin.y), wb = cb.Centre + new int3(origin.x + step.x, 0, origin.y + step.y);
                        if (!wa.Equals(wb) || ca.Kind != cb.Kind || ca.Level != cb.Level || math.asint(ca.Barrier) != math.asint(cb.Barrier))
                            Assert.Fail($"chunk {origin}, cell ({i0 + di}, {j}, {k0 + dk}): centre {wa} / {wb}, kind {ca.Kind} / {cb.Kind}, level {ca.Level} / {cb.Level}, " +
                                        $"barrier {ca.Barrier:R} / {cb.Barrier:R} from the two chunks");
                        cells++;
                    }

                    // The voxels on both sides of the seam, which each chunk's seal reads from the other.
                    for (int k = 0; k < Size; k++)
                    for (int side = Size - 1; side <= Size; side++){
                        int2 inA = alongX ? new int2(side, k) : new int2(k, side), inB = inA - step;
                        // Over both columns' bands both chunks say air.
                        int dry = math.max(ra.DryFrom(inA.x, inA.y), rb.DryFrom(inB.x, inB.y));
                        for (int y = lavaLevel + 1; y < dry; y++){
                            byte sa = ra.SubstanceOnce(inA.x, y, inA.y), sb = rb.SubstanceOnce(inB.x, y, inB.y);
                            if (sa != sb) Assert.Fail($"chunk {origin}, {(alongX ? "+x" : "+z")} seam, k {k}, y {y}, side {side}: substance {sa} from this chunk, {sb} from the neighbour");
                            voxels++;
                            if (sa == 1 || sa == 2) fluid++;
                        }
                    }
                }
            }

            TestContext.WriteLine($"{(floodAll ? "every aquifer flooded" : "shipped")}: {cells} shared cells, {voxels} seam voxels under the dry band, {fluid} of them fluid");
            Assert.Greater(voxels, 0);
            if (floodAll) Assert.Greater(fluid, 0, "fluid reaches the seams");
        }

        #endregion

        #region The warp and the constants

        /// <summary>
        ///     The warp stays within ±<see cref="AquiferPass.WarpAmplitude" /> blocks per axis at block corners and inside
        ///     blocks, over many positions and seeds; the candidate pruning is exact only under this bound. The bend octave
        ///     reaches near its full amount.
        /// </summary>
        [Test]
        public void Warp_StaysWithinItsAmplitude(){
            System.Random rng = new(1234);
            int limit = AquiferPass.WarpAmplitude * AquiferPass.WarpUnit, max = 0;
            for (int n = 0; n < 20000; n++){
                uint seed = (uint)rng.Next();
                int3 o = new(4 * rng.Next(-250000, 250000), 8 * rng.Next(0, Height / 8), 4 * rng.Next(-250000, 250000));
                int3 corner = AquiferPass.Corner(o, seed);
                int3 inside = AquiferPass.WarpBox.Of(o, seed).At(rng.Next(0, 4), rng.Next(0, 8), rng.Next(0, 4));
                max = math.max(max, math.cmax(math.abs(corner)));
                if (math.cmax(math.abs(corner)) > limit) Assert.Fail($"corner {o}, seed {seed}: warp {corner}");
                if (math.cmax(math.abs(inside)) > limit) Assert.Fail($"block {o}, seed {seed}: warp {inside}");
            }

            TestContext.WriteLine($"largest warp component {max} / {AquiferPass.WarpUnit} blocks, limit {limit}");
            Assert.Greater(max, (AquiferPass.WarpBend - 1) * AquiferPass.WarpUnit, "the bend reaches near its full amount");
        }

        /// <summary>
        ///     <see cref="AquiferPass.IsBarrier" /> is the geometric rule: the warped point lies within b / 4 of the bisector
        ///     of the nearer centre and the other one, measured in doubles on random points, centres, warps and widths.
        /// </summary>
        [Test]
        public void IsBarrier_IsTheDistanceToTheBisector(){
            System.Random rng = new(4321);
            int walls = 0, open = 0;
            for (int n = 0; n < 100000; n++){
                int3 p = new(rng.Next(-20, 20), rng.Next(-20, 20), rng.Next(-20, 20));
                int3 warp = new(rng.Next(-256, 257), rng.Next(-256, 257), rng.Next(-256, 257));
                int3 a = new(rng.Next(-16, 16), rng.Next(-16, 16), rng.Next(-16, 16)), c = new(rng.Next(-16, 16), rng.Next(-16, 16), rng.Next(-16, 16));
                if (a.Equals(c)) continue;
                int width = rng.Next(AquiferPass.BarrierMin, AquiferPass.BarrierMax + 1);
                long da = AquiferPass.WarpedD2(a - p, warp), dc = AquiferPass.WarpedD2(c - p, warp);
                if (dc < da) (a, c, da, dc) = (c, a, dc, da);
                bool barrier = AquiferPass.IsBarrier(dc - da, c - a, width);

                double3 q = new double3(p) + new double3(warp) / AquiferPass.WarpUnit;
                double3 normal = math.normalize(new double3(c - a));
                double distance = math.dot(0.5 * (new double3(a) + new double3(c)) - q, normal);
                if (math.abs(distance - width / 4.0) < 1e-9) continue;
                if (distance <= width / 4.0 != barrier)
                    Assert.Fail($"point {p} + {warp} / 64, centres {a} and {c}, width {width}: {distance} from the bisector, IsBarrier {barrier}");
                if (barrier) walls++;
                else open++;
            }

            TestContext.WriteLine($"{walls} points in a wall, {open} outside");
            Assert.Greater(walls, 1000);
            Assert.Greater(open, 1000);
        }

        /// <summary>The tables and margins that are written out for the current constants still match them.</summary>
        [Test]
        public void Constants_MatchTheirTables(){
            Assert.AreEqual(0, AquiferPass.SpreadRange % AquiferPass.LevelSnap, "the spread is a whole number of level snaps");
            Assert.AreEqual(16, AquiferPass.WarpSpacing, "the smoothstep table of the bend is written for spacing 16");
            Assert.AreEqual(8, AquiferPass.WiggleSpacing, "the smoothstep table of the wiggle is written for spacing 8");
            Assert.AreEqual(AquiferPass.WarpBend + AquiferPass.WarpWiggle, AquiferPass.WarpAmplitude);
            Assert.LessOrEqual(AquiferPass.WarpAmplitude, 4, "the 2 × 2 cell window and the lattice padding hold the warp to ±4 blocks");
            // Cell centres lie at chunk-relative −12 … 44; the level cap samples the surface 16 blocks to each side.
            int lowest = -AquiferPass.CellXZ + 4, highest = AquiferPass.CellXZ * (AquiferPass.TableXZ - 2) + 12, reach = 4 * DensityLayout.CellXZ;
            Assert.GreaterOrEqual(lowest - reach, -DensityLayout.Padding, "the cap samples stay on the padded lattice (low side)");
            Assert.LessOrEqual(highest + reach, Size + DensityLayout.Padding, "the cap samples stay on the padded lattice (high side)");
            Assert.GreaterOrEqual(AquiferPass.CellY * (AquiferPass.MinJ + AquiferPass.TableLayers), Height, "the table's layers reach the top of the world");
        }

        #endregion

        #region Final voxels and the sea

        /// <summary>
        ///     No leak on the final voxel ids, after the fill and every pass that rewrites voxels (geodes, veins, deposits):
        ///     no water or lava has air (id 0) beside or under it where the fluid is an aquifer's or the air is not terrain
        ///     air (carved air, a geode hollow), inside a chunk or across its +x and +z seams.
        /// </summary>
        [Test]
        public void FinalVoxels_NeverLeak([Values(false, true)] bool floodAll){
            WorldGenConfig w = Config(floodAll);
            ushort water = w.WaterVoxel, lava = w.Caves.LavaVoxel;
            int lavaLevel = w.Caves.LavaLevel;
            long fluid = 0, seams = 0;
            List<string> failures = new();

            // Fluid at (pa, ia) with (pb, ib) beside or under it; ia is [x][z][y].
            void Check(DensityProbeResult pa, int ia, int y, DensityProbeResult pb, int ib){
                ushort id = pa.Voxels[ia];
                if (id != water && id != lava || pb.Voxels[ib] != 0) return;
                byte cls = pa.Solid[ia];
                bool aquifer = cls == CavePass.Flooded || cls == 3 && y > lavaLevel;
                if (!aquifer && pb.Solid[ib] == 0) return;
                int column = ia / Height;
                int2 at = pa.Origin + new int2(column / Size, column % Size), next = pb.Origin + new int2(ib / Height / Size, ib / Height % Size);
                failures.Add($"{(id == water ? "water" : "lava")} (class {cls}) at ({at.x}, {y}, {at.y}) next to air of class {pb.Solid[ib]} at ({next.x}, {ib % Height}, {next.y})");
            }

            foreach (int2 origin in TestChunks()){
                using DensityProbeResult c = DensityProbe.Run(_graph, w, origin);
                using DensityProbeResult east = DensityProbe.Run(_graph, w, origin + new int2(Size, 0));
                using DensityProbeResult north = DensityProbe.Run(_graph, w, origin + new int2(0, Size));
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 1; y < Height; y++){
                    int i = Index(x, y, z);
                    ushort id = c.Voxels[i];
                    if (id == water || id == lava) fluid++;
                    Check(c, i, y, c, Index(x, y - 1, z));
                    if (x + 1 < Size){
                        Check(c, i, y, c, Index(x + 1, y, z));
                        Check(c, Index(x + 1, y, z), y, c, i);
                    }

                    if (z + 1 < Size){
                        Check(c, i, y, c, Index(x, y, z + 1));
                        Check(c, Index(x, y, z + 1), y, c, i);
                    }
                }

                for (int k = 0; k < Size; k++)
                for (int y = 0; y < Height; y++){
                    int ia = Index(Size - 1, y, k), ib = Index(0, y, k);
                    Check(c, ia, y, east, ib);
                    Check(east, ib, y, c, ia);
                    ia = Index(k, y, Size - 1);
                    ib = Index(k, y, 0);
                    Check(c, ia, y, north, ib);
                    Check(north, ib, y, c, ia);
                    seams += 2;
                }
            }

            TestContext.WriteLine($"{(floodAll ? "every aquifer flooded" : "shipped")}: {fluid} fluid voxels, {seams} seam pairs, {failures.Count} leaks");
            Assert.IsEmpty(failures, string.Join("\n", failures.Take(10)));
            Assert.Greater(fluid, 0);
        }


        #endregion

        #region Report

        /// <summary>
        ///     The aquifer per 32-block height band over <c>Temp/aquifer-report.size</c>² chunks (default 12²) around the
        ///     origin, seed 1337: carved voxels above the lava level and the shares the shipped settings leave air or make
        ///     water, lava and rock (the rock skin, barrier, seal), written to <c>Temp/aquifer-report.txt</c>. The aquifer
        ///     holds no water, so the water share must stay 0. Below the table it lists review spots: water in carved air
        ///     (none expected), barrier walls, caves under the sea and aquifer lava, each with a standing spot in carved air
        ///     beside that feature.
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
                          $"lava level ≤ {_worldGen.Caves.AquiferLavaMaxLevel} and |lava| > {_worldGen.Caves.AquiferLavaThreshold}, " +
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
                "water in carved air (none expected: the aquifer holds no water)", "barrier walls (stand in the air, the wall holds water behind it)",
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
