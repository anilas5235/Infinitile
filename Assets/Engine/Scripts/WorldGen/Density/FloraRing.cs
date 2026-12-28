using System;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Surface;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The uncut terrain around a chunk as the chunks that own it see it (§11.4): the top terrain voxel of every column
    ///     within <see cref="Reach" /> of the chunk, the solid voxels under it and the terrain class of any voxel there.
    ///     Inside the chunk it copies the terrain pass; outside, a cell column is computed when first asked for, from the
    ///     own ranges, the corner program and the interpolation of <see cref="DensityPasses.Terrain{TPrograms}" />, so it
    ///     equals the owning chunk's terrain bit for bit. The corner layers are kept per corner column. Temp, per chunk.
    /// </summary>
    internal unsafe struct FloraRing : IDisposable{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Lanes = GraphLimits.MaxLanes;

        /// <summary>Columns around the chunk with heights: the ring, the footprint of the rules' rise and sand depth, a crown.</summary>
        public const int Reach = 28;

        public const int Side = N + 2 * Reach;
        public const int CellSide = Side / DensityLayout.CellXZ;
        public const int CornerSide = CellSide + 1;

        /// <summary>Solid voxels under the top that the rules can tell apart (their deepest depth bound plus one).</summary>
        public const int MaxRunBelow = SurfaceRules.MaxDepthBound + 1;

        private const int ReachCells = Reach / DensityLayout.CellXZ;

        /// <summary>[(x + Reach) · Side + z + Reach]: the top terrain voxel (−1 none) and the solid voxels under it (at most <see cref="MaxRunBelow" />).</summary>
        public short* Heights;

        public byte* RunBelow;

        /// <summary>[hz · CellSide + hx]: 1 when the cell column's heights are known.</summary>
        private byte* _cellDone;

        /// <summary>[corner][layer] of the terrain marker, with the computed layer range per corner column.</summary>
        private float* _corners;

        private int* _cornerLo, _cornerHi;
        private int _markerRegister;
        private Allocator _allocator;

        public static FloraRing Allocate(Allocator allocator){
            return new FloraRing{
                _allocator = allocator,
                Heights = (short*)UnsafeUtility.Malloc(Side * Side * sizeof(short), 64, allocator),
                RunBelow = (byte*)UnsafeUtility.Malloc(Side * Side, 64, allocator),
                _cellDone = (byte*)UnsafeUtility.Malloc(CellSide * CellSide, 64, allocator),
                _corners = (float*)UnsafeUtility.Malloc(CornerSide * CornerSide * DensityLayout.MaxLayers * sizeof(float), 64, allocator),
                _cornerLo = (int*)UnsafeUtility.Malloc(CornerSide * CornerSide * sizeof(int), 64, allocator),
                _cornerHi = (int*)UnsafeUtility.Malloc(CornerSide * CornerSide * sizeof(int), 64, allocator)
            };
        }

        public void Dispose(){
            UnsafeUtility.Free(Heights, _allocator);
            UnsafeUtility.Free(RunBelow, _allocator);
            UnsafeUtility.Free(_cellDone, _allocator);
            UnsafeUtility.Free(_corners, _allocator);
            UnsafeUtility.Free(_cornerLo, _allocator);
            UnsafeUtility.Free(_cornerHi, _allocator);
        }

        /// <summary>Takes the chunk's own heights from the terrain pass, without what the volcanoes' dress raised, which no other chunk's ring knows (<see cref="DensityChunkBuffers.Solid" /> non-zero is uncut terrain).</summary>
        public void Reset(in DensityTerrainGraph terrain, in GraphCode code, ref DensityChunkBuffers b){
            UnsafeUtility.MemClear(_cellDone, CellSide * CellSide);
            for (int i = 0; i < CornerSide * CornerSide; i++){
                _cornerLo[i] = DensityLayout.MaxLayers;
                _cornerHi[i] = -1;
            }

            GraphProgram program = code.Programs[terrain.CornerProgram];
            _markerRegister = -1;
            for (int o = 0; o < program.OutputCount; o++){
                GraphSlot s = code.Slots[program.OutputStart + o];
                if (s.Slot == terrain.Marker) _markerRegister = s.Register;
            }

            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int top = b.Heightmap[x * N + z] - (b.AnyRaised != 0 ? b.Raised[x * N + z] : 0);
                byte* column = b.Solid + (x * N + z) * H;
                int below = 0;
                while (below < MaxRunBelow && top - below - 1 >= 0 && column[top - below - 1] != 0) below++;
                int i = Index(x, z);
                Heights[i] = (short)top;
                RunBelow[i] = (byte)below;
            }

            for (int cz = 0; cz < DensityLayout.CellColumns; cz++)
            for (int cx = 0; cx < DensityLayout.CellColumns; cx++)
                _cellDone[(cz + ReachCells) * CellSide + cx + ReachCells] = 1;
        }

        public static int Index(int x, int z){
            return (x + Reach) * Side + z + Reach;
        }

        /// <summary>Whether chunk-relative column (x, z) lies within the ring's reach.</summary>
        public static bool Covers(int x, int z){
            return x >= -Reach && x < N + Reach && z >= -Reach && z < N + Reach;
        }

        /// <summary>The heights of the ring as the rules read them, clipped to the chunk that owns column (x, z).</summary>
        public readonly SurfacePass.HeightView View(int x, int z){
            int x0 = DensityPasses.FloorDiv(x, N) * N, z0 = DensityPasses.FloorDiv(z, N) * N;
            return new SurfacePass.HeightView{ Heights = Heights, Stride = Side, Origin = -Reach, X0 = x0, Z0 = z0, X1 = x0 + N - 1, Z1 = z0 + N - 1 };
        }

        /// <summary>Makes the heights of every column in x0 … x1 × z0 … z1 (chunk-relative, inside the reach) known.</summary>
        public void Ensure<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int x0, int z0, int x1, int z1,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int hx0 = (math.max(x0, -Reach) + Reach) >> 2, hx1 = (math.min(x1, N + Reach - 1) + Reach) >> 2;
            int hz0 = (math.max(z0, -Reach) + Reach) >> 2, hz1 = (math.min(z1, N + Reach - 1) + Reach) >> 2;
            for (int hz = hz0; hz <= hz1; hz++)
            for (int hx = hx0; hx <= hx1; hx++)
                if (_cellDone[hz * CellSide + hx] == 0)
                    Cell(programs, terrain, code, seed, chunk, hx, hz, ref b, ref counters);
        }

        /// <summary>Whether voxel (x, y, z) of the uncut terrain is solid; chunk-relative, inside the reach.</summary>
        public bool Solid<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int x, int y, int z,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (y < 0) return true;
            if (y >= H) return false;
            if ((uint)x < N && (uint)z < N) return b.Solid[(x * N + z) * H + y] != 0;
            int i = Index(x, z);
            Ensure(programs, terrain, code, seed, chunk, x, z, x, z, ref b, ref counters);
            int top = Heights[i];
            if (y > top) return false;
            if (y >= top - RunBelow[i]) return true;
            int hx = (x + Reach) >> 2, hz = (z + Reach) >> 2;
            int cx = hx - ReachCells, cz = hz - ReachCells;
            int2 range = OpenBlocks(terrain, ref b, cx, cz);
            int k = y / DensityLayout.BlockHeight;
            if (k < range.x) return true;
            if (k > range.y) return false;
            int perBlock = DensityLayout.BlockHeight / terrain.CellHeight;
            float* c00 = CornerLayers(programs, terrain, code, seed, chunk, cx, cz, k * perBlock, (k + 1) * perBlock, ref b, ref counters);
            float* c10 = CornerLayers(programs, terrain, code, seed, chunk, cx + 1, cz, k * perBlock, (k + 1) * perBlock, ref b, ref counters);
            float* c01 = CornerLayers(programs, terrain, code, seed, chunk, cx, cz + 1, k * perBlock, (k + 1) * perBlock, ref b, ref counters);
            float* c11 = CornerLayers(programs, terrain, code, seed, chunk, cx + 1, cz + 1, k * perBlock, (k + 1) * perBlock, ref b, ref counters);
            int state = BlockState(c00, c10, c01, c11, k, perBlock);
            if (state != 2) return state == 1;
            int baseY = k * DensityLayout.BlockHeight;
            if (terrain.CellHeight == 4) GraphInterpolation.Trilinear(c00, c10, c01, c11, 4, baseY, b.Block);
            else GraphInterpolation.Trilinear(c00, c10, c01, c11, 8, baseY, b.Block);
            return b.Block[(y - baseY) * 16 + ((z + Reach) & 3) * 4 + ((x + Reach) & 3)] > 0f;
        }

        /// <summary>The first and last open block of chunk-relative cell column (cx, cz), as the terrain pass finds them.</summary>
        private static int2 OpenBlocks(in DensityTerrainGraph terrain, ref DensityChunkBuffers b, int cx, int cz){
            const int size = DensityLayout.LatticeSize, offset = DensityLayout.ChunkLatticeOffset;
            int perBlock = DensityLayout.BlockHeight / terrain.CellHeight;
            int topBlock = math.min(DensityLayout.BlocksPerColumn - 1, (int)math.floor(terrain.SlideEnd / DensityLayout.BlockHeight));
            int l = (offset + cz) * size + offset + cx;
            int2 o00 = DensityPasses.OwnRange(terrain, ref b, l), o10 = DensityPasses.OwnRange(terrain, ref b, l + 1);
            int2 o01 = DensityPasses.OwnRange(terrain, ref b, l + size), o11 = DensityPasses.OwnRange(terrain, ref b, l + size + 1);
            int minLow = math.min(math.min(o00.x, o10.x), math.min(o01.x, o11.x));
            int maxHigh = math.max(math.max(o00.y, o10.y), math.max(o01.y, o11.y));
            return new int2(math.max(0, DensityPasses.CeilDiv(minLow - perBlock, perBlock)), math.min(topBlock, DensityPasses.FloorDiv(maxHigh, perBlock)));
        }

        /// <summary>0 all air, 1 all solid, 2 mixed: block k's corner layers all agree in sign or not (the terrain pass's test).</summary>
        private static int BlockState(float* c00, float* c10, float* c01, float* c11, int k, int perBlock){
            bool anySolid = false, anyAir = false;
            for (int j = k * perBlock; j <= (k + 1) * perBlock; j++){
                bool4 above = new float4(c00[j], c10[j], c01[j], c11[j]) > 0f;
                anySolid |= math.any(above);
                anyAir |= !math.all(above);
            }

            return anySolid && anyAir ? 2 : anySolid ? 1 : 0;
        }

        /// <summary>The heights and the solid run under the top of the 16 columns of ring cell column (hx, hz).</summary>
        private void Cell<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int hx, int hz,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            _cellDone[hz * CellSide + hx] = 1;
            counters.Flora.RingCells++;
            int cx = hx - ReachCells, cz = hz - ReachCells;
            int2 range = OpenBlocks(terrain, ref b, cx, cz);
            int first = range.x, last = range.y;
            int perBlock = DensityLayout.BlockHeight / terrain.CellHeight;
            int solidTop = math.clamp(first, 0, DensityLayout.BlocksPerColumn) * DensityLayout.BlockHeight;
            int* top = stackalloc int[16];
            int* below = stackalloc int[16];
            byte* done = stackalloc byte[16];
            for (int i = 0; i < 16; i++){
                top[i] = -1;
                below[i] = 0;
                done[i] = 0;
            }

            int open = 0;
            if (first <= last){
                float* c00 = CornerLayers(programs, terrain, code, seed, chunk, cx, cz, first * perBlock, (last + 1) * perBlock, ref b, ref counters);
                float* c10 = CornerLayers(programs, terrain, code, seed, chunk, cx + 1, cz, first * perBlock, (last + 1) * perBlock, ref b, ref counters);
                float* c01 = CornerLayers(programs, terrain, code, seed, chunk, cx, cz + 1, first * perBlock, (last + 1) * perBlock, ref b, ref counters);
                float* c11 = CornerLayers(programs, terrain, code, seed, chunk, cx + 1, cz + 1, first * perBlock, (last + 1) * perBlock, ref b, ref counters);
                for (int k = last; k >= first && open < 16; k--){
                    int state = BlockState(c00, c10, c01, c11, k, perBlock);
                    int baseY = k * DensityLayout.BlockHeight;
                    if (state == 2){
                        if (terrain.CellHeight == 4) GraphInterpolation.Trilinear(c00, c10, c01, c11, 4, baseY, b.Block);
                        else GraphInterpolation.Trilinear(c00, c10, c01, c11, 8, baseY, b.Block);
                    }

                    for (int ly = DensityLayout.BlockHeight - 1; ly >= 0; ly--)
                    for (int v = 0; v < 16; v++){
                        if (done[v] != 0) continue;
                        bool solid = state == 2 ? b.Block[ly * 16 + v] > 0f : state == 1;
                        if (top[v] < 0){
                            if (solid) top[v] = baseY + ly;
                            continue;
                        }

                        if (solid && below[v] < MaxRunBelow) below[v]++;
                        if (!solid || below[v] >= MaxRunBelow){
                            done[v] = 1;
                            open++;
                        }
                    }
                }
            }

            // Below the open blocks every voxel is solid.
            for (int v = 0; v < 16; v++){
                if (done[v] != 0) continue;
                if (top[v] < 0){
                    top[v] = solidTop - 1;
                    below[v] = math.min(MaxRunBelow, math.max(0, top[v]));
                }
                else below[v] = math.min(MaxRunBelow, below[v] + solidTop);
            }

            for (int v = 0; v < 16; v++){
                int x = cx * 4 + (v & 3), z = cz * 4 + (v >> 2);
                int i = Index(x, z);
                Heights[i] = (short)top[v];
                RunBelow[i] = (byte)below[v];
            }
        }

        /// <summary>Corner layers <paramref name="lo" /> … <paramref name="hi" /> of chunk-relative corner column (cx, cz), computed once.</summary>
        private float* CornerLayers<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int cx, int cz, int lo,
            int hi, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int c = (cz + ReachCells) * CornerSide + cx + ReachCells;
            float* to = _corners + c * DensityLayout.MaxLayers;
            int have0 = _cornerLo[c], have1 = _cornerHi[c];
            if (have1 < have0){
                Run(programs, terrain, code, seed, chunk, cx, cz, lo, hi, true, to, ref b, ref counters);
                _cornerLo[c] = lo;
                _cornerHi[c] = hi;
                return to;
            }

            if (lo < have0) Run(programs, terrain, code, seed, chunk, cx, cz, lo, have0 - 1, true, to, ref b, ref counters);
            if (hi > have1) Run(programs, terrain, code, seed, chunk, cx, cz, have1 + 1, hi, to[have1] > 0f, to, ref b, ref counters);
            _cornerLo[c] = math.min(lo, have0);
            _cornerHi[c] = math.max(hi, have1);
            return to;
        }

        /// <summary>
        ///     The corner program on layers <paramref name="lo" /> … <paramref name="hi" /> of one corner column
        ///     (the terrain pass's inputs), without the rock that hangs in the air; <paramref name="rockBelow" />: layer lo − 1 is standing rock.
        /// </summary>
        private void Run<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int cx, int cz, int lo, int hi,
            bool rockBelow, float* to, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int size = DensityLayout.LatticeSize, offset = DensityLayout.ChunkLatticeOffset;
            GraphProgram program = code.Programs[terrain.CornerProgram];
            float* registers = b.Registers;
            int h = terrain.CellHeight;
            float wx = chunk.x + 4 * cx, wz = chunk.y + 4 * cz;
            int l = (offset + cz) * size + offset + cx;
            for (int from = lo; from <= hi; from += Lanes){
                int n = math.min(hi - from + 1, Lanes);
                int padded = (n + 3) & ~3;
                for (int i = 0; i < padded; i++){
                    registers[i] = wx;
                    registers[Lanes + i] = (from + math.min(i, n - 1)) * h;
                    registers[2 * Lanes + i] = wz;
                }

                for (int i = 0; i < program.InputCount; i++){
                    GraphSlot s = code.Slots[program.InputStart + i];
                    float v = b.Lattice[s.Slot * size * size + l];
                    float* row = registers + s.Register * Lanes;
                    for (int k = 0; k < padded; k++) row[k] = v;
                }

                programs.Run(terrain.CornerProgram, code, registers, b.Scratch, n, seed, ref counters.Graph);
                float* result = registers + _markerRegister * Lanes;
                for (int i = 0; i < n; i++) to[from + i] = result[i];
                counters.Graph.Corners += n;
                counters.Flora.RingCorners += n;
            }

            // The first layers asked for reach under the column's own range (OpenBlocks).
            LooseRock.Drop(programs, terrain, code, seed, chunk, cx, cz, lo, hi, rockBelow, to, ref b, ref counters);
        }

        /// <summary>
        ///     The graph's column program at <paramref name="count" /> chunk-relative columns, into
        ///     <paramref name="values" />[output · <paramref name="count" /> + i] (the per-column outputs the rules and the blend read).
        /// </summary>
        public static void ColumnValues<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int2* columns,
            int count, float* values, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            GraphData graph = terrain.Graph;
            if (graph.ColumnOutputCount == 0 || count == 0) return;
            GraphProgram program = code.Programs[graph.ColumnProgram];
            float* registers = b.Registers;
            for (int from = 0; from < count; from += Lanes){
                int n = math.min(Lanes, count - from);
                int padded = (n + 3) & ~3;
                for (int i = 0; i < padded; i++){
                    int2 c = columns[from + math.min(i, n - 1)];
                    registers[i] = chunk.x + c.x;
                    registers[Lanes + i] = 0f;
                    registers[2 * Lanes + i] = chunk.y + c.y;
                }

                if (b.FeatureNodes != 0) Engine.Scripts.WorldGen.Geology.FeatureField.FillRows(b.Features, b.FeatureCount, b.FeatureTypes, registers, padded, true, b.LavaFlows, b.LavaFlowCount);
                programs.Run(graph.ColumnProgram, code, registers, b.Scratch, n, seed, ref counters.Graph);
                for (int o = 0; o < program.OutputCount; o++){
                    GraphSlot s = code.Slots[program.OutputStart + o];
                    float* row = registers + s.Register * Lanes;
                    for (int i = 0; i < n; i++) values[s.Slot * count + from + i] = row[i];
                }

                counters.Graph.ColumnPoints += n;
            }

            if (b.FeatureNodes != 0) GraphInterpreter.NeutralInputs(registers);
        }
    }
}
