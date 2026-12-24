using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Graph;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The flora's carved test outside the chunk (§11.4): whether the carvers of the chunk that owns a voxel carve it,
    ///     before the rock skin, the seal and the floor pools. A terrain voxel is carved where the cave density is at most 0
    ///     (the cave pass's block evaluation, done here for the one block that holds it), inside a sea cave under a sea
    ///     column, inside a cave carver's room or tunnel, inside a canyon, inside a volcano's lava tube, chamber or active pipe, inside a doline's shaft, or inside a cave highlight, each with the roof rule its pass keeps. Every
    ///     input is a pure function of the position, so the answer equals the owning chunk's raw carve
    ///     (<see cref="DensityChunkBuffers.RawCarved" />).
    /// </summary>
    internal static unsafe class FloraCarve{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Lanes = GraphLimits.MaxLanes;
        private const int Blocks = DensityLayout.BlocksPerColumn;

        /// <summary>Blocks whose cave values are kept while the queries are answered.</summary>
        private const int MemoBlocks = 16;

        /// <summary>
        ///     Answers the <paramref name="count" /> queries (chunk-relative terrain voxels outside the chunk, each with the
        ///     top terrain voxel of its column in <paramref name="tops" />): <paramref name="carved" />[i] becomes 1 where the
        ///     owning chunk's carvers carve the voxel.
        /// </summary>
        internal static void Answer<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CaveConfig caves, uint seed, int2 chunk,
            int waterLevel, int3* queries, short* tops, byte* carved, int count, ref DensityChunkBuffers b, ref DensityWorkCounters counters)
            where TPrograms : struct, IGraphPrograms{
            UnsafeUtility.MemClear(carved, count);
            if (count == 0 || !caves.Enabled) return;
            counters.Flora.CarveQueries += count;

            // Sea caves: the chunk's segments reach the skin's reach around it, which holds every flora query.
            for (int i = 0; i < count; i++){
                int3 q = queries[i];
                if (q.y <= CavePass.FloorY || q.y > waterLevel - 1 || tops[i] >= waterLevel - 1) continue;
                int3 w = new(chunk.x + q.x, q.y, chunk.y + q.z);
                for (int s = 0; s < b.SeaCaveSegmentCount && carved[i] == 0; s++)
                    if (b.SeaCaveSegments[s].Contains(w))
                        carved[i] = 1;
            }

            VolcanoCarvePass.Queries(chunk, queries, tops, carved, count, ref b);
            DolineCarvePass.Queries(chunk, queries, tops, carved, count, ref b);
            HighlightPass.Queries(chunk, queries, tops, carved, count, ref b);
            if (!terrain.HasCaves) return;
            CaveDensity(programs, terrain, code, seed, chunk, queries, carved, count, ref b, ref counters);
            if (caves.Carver) CaveCarverPass.Queries(terrain, caves, seed, chunk, waterLevel, queries, tops, carved, count, ref b, ref counters);
            if (caves.Canyons) CanyonPass.Queries(programs, terrain, code, caves, seed, chunk, waterLevel, queries, tops, carved, count, ref b, ref counters);
        }

        /// <summary>The cave density at the queries not yet carved: the cave pass's evaluation of each query's block, once per block.</summary>
        private static void CaveDensity<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int3* queries,
            byte* carved, int count, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int3* keys = stackalloc int3[MemoBlocks];
            byte* kinds = stackalloc byte[MemoBlocks]; // 0 carves nothing, 1 values kept
            float* values = stackalloc float[MemoBlocks * Lanes];
            int memo = 0, next = 0;
            int topBlock = math.min(Blocks - 1, (int)math.floor(terrain.SlideEnd / DensityLayout.BlockHeight));
            for (int i = 0; i < count; i++){
                if (carved[i] != 0) continue;
                int3 q = queries[i];
                if (q.y <= CavePass.FloorY) continue;
                int k = q.y / DensityLayout.BlockHeight;
                if (k > topBlock) continue;
                int3 key = new(DensityPasses.FloorDiv(q.x, 4), k, DensityPasses.FloorDiv(q.z, 4));
                int slot = -1;
                for (int m = 0; m < memo; m++)
                    if (math.all(keys[m] == key)){
                        slot = m;
                        break;
                    }

                if (slot < 0){
                    slot = memo < MemoBlocks ? memo++ : next;
                    next = (slot + 1) % MemoBlocks;
                    keys[slot] = key;
                    kinds[slot] = Block(programs, terrain, code, seed, chunk, key.x, key.z, k, values + slot * Lanes, ref b, ref counters) ? (byte)1 : (byte)0;
                }

                if (kinds[slot] == 0) continue;
                int lx = q.x - key.x * 4, lz = q.z - key.z * 4, ly = q.y - k * DensityLayout.BlockHeight;
                if (values[slot * Lanes + ly * 16 + lz * 4 + lx] <= 0f) carved[i] = 1;
            }
        }

        /// <summary>
        ///     The cave values of block k of chunk-relative cell column (cx, cz) as <see cref="CavePass" /> computes them: the
        ///     interval bounds pick the markers the block needs and drop blocks no term can carve; then the voxel program on
        ///     its 128 voxels. False when the bounds show the block carves nothing.
        /// </summary>
        private static bool Block<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int cx, int cz, int k,
            float* cave, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            counters.Flora.CaveBlocks++;
            GraphData graph = terrain.Graph;
            GraphProgram program = code.Programs[graph.VoxelProgram];
            int markers = graph.MarkerCount;
            int terms = terrain.TermInstructions.Length;
            int* watch = stackalloc int[DensityTerrainGraph.MaxTerms + 2];
            int* termRow = stackalloc int[DensityTerrainGraph.MaxTerms];
            int watched = 0;
            for (int t = 0; t < terms; t++) Watch(watch, ref watched, terrain.TermInstructions[t]);
            int guardRow = -1, farRow = -1;
            if (terrain.CoverGuard >= 0) Watch(watch, ref watched, terrain.CoverGuard);
            if (terrain.CoverTerm >= 0) Watch(watch, ref watched, terrain.CoverFar);
            for (int t = 0; t < terms; t++) termRow[t] = Row(watch, watched, terrain.TermInstructions[t]);
            if (terrain.CoverGuard >= 0) guardRow = Row(watch, watched, terrain.CoverGuard);
            if (terrain.CoverTerm >= 0) farRow = Row(watch, watched, terrain.CoverFar);
            uint terrainBit = 1u << terrain.Marker;

            // Pass 1: the terms that may carve and the markers they need.
            uint mask;
            if (terms == 0) mask = terrain.CaveMarkers;
            else{
                Intervals(terrain, code, program, chunk, cx, cz, k, 0u, null, null, null, null, ref b);
                GraphIntervals.Run(program, code.Instructions, code.Entries, code.Octaves, code.Points, b.IntervalLo, b.IntervalHi, 1, watch, watched, b.Watched);
                mask = 0;
                bool carve = false;
                for (int t = 0; t < terms; t++)
                    if (b.Watched[termRow[t] * Lanes] <= 0f){
                        uint m = terrain.TermMarkers[t];
                        if (t == terrain.CoverTerm && b.Watched[farRow * Lanes] > 0f) m &= ~terrainBit;
                        mask |= m;
                        carve = true;
                    }

                if (!carve) return false;
                if (guardRow >= 0 && (b.Watched[guardRow * Lanes] - terrain.CoverGuardFrom) * terrain.CoverGuardScale >= 1f) mask &= ~terrainBit;
            }

            // The needed markers' corner layers at the block's four corner columns (indexed by layer, as the cave pass keeps them).
            float* corners = stackalloc float[32 * 4 * 3];
            float** c00 = stackalloc float*[32];
            float** c10 = stackalloc float*[32];
            float** c01 = stackalloc float*[32];
            float** c11 = stackalloc float*[32];
            for (int m = 0; m < markers; m++){
                if ((mask & (1u << m)) == 0) continue;
                int perBlock = DensityLayout.BlockHeight / graph.MarkerCellHeights[m];
                int lo = k * perBlock;
                float* at = corners + m * 12;
                MarkerCorners(programs, terrain, code, seed, chunk, m, cx, cz, lo, perBlock + 1, at, ref b, ref counters);
                c00[m] = at - lo;
                c10[m] = at + 3 - lo;
                c01[m] = at + 6 - lo;
                c11[m] = at + 9 - lo;
            }

            // Pass 2: the cave output's bound with those corners; above 0 the block carves nothing.
            Intervals(terrain, code, program, chunk, cx, cz, k, mask, c00, c10, c01, c11, ref b);
            GraphIntervals.Run(program, code.Instructions, code.Entries, code.Octaves, code.Points, b.IntervalLo, b.IntervalHi, 1, null, 0, null);
            if (b.IntervalLo[terrain.CaveRegister * Lanes] > 0f) return false;

            // The voxel program on the block.
            const int size = DensityLayout.LatticeSize, offset = DensityLayout.ChunkLatticeOffset;
            float* registers = b.Registers;
            int l00 = (offset + cz) * size + offset + cx;
            int baseY = k * DensityLayout.BlockHeight;
            for (int lane = 0; lane < Lanes; lane++){
                registers[lane] = chunk.x + cx * 4 + (lane & 3);
                registers[Lanes + lane] = baseY + (lane >> 4);
                registers[2 * Lanes + lane] = chunk.y + cz * 4 + ((lane >> 2) & 3);
            }

            for (int s = 0; s < program.InputCount; s++){
                GraphSlot slot = code.Slots[program.InputStart + s];
                float* row = registers + slot.Register * Lanes;
                if (slot.Source == GraphSlotSource.Lattice){
                    float* v = b.Lattice + slot.Slot * size * size + l00;
                    float* columns = b.Block;
                    GraphInterpolation.Bilinear(v[0], v[1], v[size], v[size + 1], columns);
                    float4* c = (float4*)columns;
                    for (int q = 0; q < Lanes / 4; q++) ((float4*)row)[q] = c[q & 3];
                    continue;
                }

                int m = slot.Slot;
                if ((mask & (1u << m)) == 0){
                    GraphBounds bound = graph.MarkerBounds[m];
                    float mid = 0.5f * (bound.Min + bound.Max);
                    for (int q = 0; q < Lanes / 4; q++) ((float4*)row)[q] = mid;
                    continue;
                }

                if (graph.MarkerCellHeights[m] == 4) GraphInterpolation.Trilinear(c00[m], c10[m], c01[m], c11[m], 4, baseY, row);
                else GraphInterpolation.Trilinear(c00[m], c10[m], c01[m], c11[m], 8, baseY, row);
            }

            programs.Run(graph.VoxelProgram, code, registers, b.Scratch, Lanes, seed, ref counters.Graph);
            float* output = registers + terrain.CaveRegister * Lanes;
            for (int i = 0; i < Lanes; i++) cave[i] = output[i];
            return true;
        }

        /// <summary>
        ///     The voxel program's input intervals for one block (lane 0, padded to four): x, y, z, the hull of each lattice
        ///     value's four corners, and each marker in <paramref name="corner" /> the hull of its corners over the block, else
        ///     its global bound (the cave pass's <c>FillIntervals</c> for one block).
        /// </summary>
        private static void Intervals(in DensityTerrainGraph terrain, in GraphCode code, in GraphProgram program, int2 chunk, int cx, int cz, int k, uint corner,
            float** c00, float** c10, float** c01, float** c11, ref DensityChunkBuffers b){
            const int size = DensityLayout.LatticeSize, offset = DensityLayout.ChunkLatticeOffset;
            float* lo = b.IntervalLo, hi = b.IntervalHi;
            float x0 = chunk.x + 4 * cx, z0 = chunk.y + 4 * cz;
            for (int i = 0; i < 4; i++){
                lo[i] = x0;
                hi[i] = x0 + 3f;
                lo[Lanes + i] = k * DensityLayout.BlockHeight;
                hi[Lanes + i] = k * DensityLayout.BlockHeight + DensityLayout.BlockHeight - 1;
                lo[2 * Lanes + i] = z0;
                hi[2 * Lanes + i] = z0 + 3f;
            }

            int l00 = (offset + cz) * size + offset + cx;
            for (int s = 0; s < program.InputCount; s++){
                GraphSlot slot = code.Slots[program.InputStart + s];
                float* rl = lo + slot.Register * Lanes, rh = hi + slot.Register * Lanes;
                float vl, vh;
                if (slot.Source == GraphSlotSource.Lattice){
                    float* v = b.Lattice + slot.Slot * size * size + l00;
                    vl = math.min(math.min(v[0], v[1]), math.min(v[size], v[size + 1]));
                    vh = math.max(math.max(v[0], v[1]), math.max(v[size], v[size + 1]));
                }
                else{
                    int m = slot.Slot;
                    GraphBounds bound = terrain.Graph.MarkerBounds[m];
                    vl = bound.Min;
                    vh = bound.Max;
                    if ((corner & (1u << m)) != 0){
                        int perBlock = DensityLayout.BlockHeight / terrain.Graph.MarkerCellHeights[m];
                        float4 l = float.PositiveInfinity, h = float.NegativeInfinity;
                        for (int j = k * perBlock; j <= (k + 1) * perBlock; j++){
                            float4 c = new(c00[m][j], c10[m][j], c01[m][j], c11[m][j]);
                            l = math.min(l, c);
                            h = math.max(h, c);
                        }

                        vl = math.cmin(l);
                        vh = math.cmax(h);
                    }
                }

                for (int i = 0; i < 4; i++){
                    rl[i] = vl;
                    rh[i] = vh;
                }
            }
        }

        /// <summary>
        ///     Marker <paramref name="m" />'s corner program on <paramref name="layers" /> layers from <paramref name="lo" /> of
        ///     the four corner columns of cell column (cx, cz), into <paramref name="to" /> (three floats per corner: c00, c10,
        ///     c01, c11).
        /// </summary>
        private static void MarkerCorners<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int m, int cx,
            int cz, int lo, int layers, float* to, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int size = DensityLayout.LatticeSize, offset = DensityLayout.ChunkLatticeOffset;
            int index = terrain.Graph.MarkerPrograms[m];
            GraphProgram program = code.Programs[index];
            int h = terrain.Graph.MarkerCellHeights[m];
            int register = -1;
            for (int o = 0; o < program.OutputCount; o++){
                GraphSlot s = code.Slots[program.OutputStart + o];
                if (s.Slot == m) register = s.Register;
            }

            float* registers = b.Registers;
            int n = 4 * layers;
            int padded = (n + 3) & ~3;
            for (int i = 0; i < padded; i++){
                int lane = math.min(i, n - 1);
                int corner = lane / layers, layer = lane - corner * layers;
                registers[i] = chunk.x + 4 * (cx + (corner & 1));
                registers[Lanes + i] = (lo + layer) * h;
                registers[2 * Lanes + i] = chunk.y + 4 * (cz + (corner >> 1));
            }

            for (int s = 0; s < program.InputCount; s++){
                GraphSlot slot = code.Slots[program.InputStart + s];
                float* row = registers + slot.Register * Lanes;
                for (int i = 0; i < padded; i++){
                    int corner = math.min(i, n - 1) / layers;
                    int l = (offset + cz + (corner >> 1)) * size + offset + cx + (corner & 1);
                    row[i] = b.Lattice[slot.Slot * size * size + l];
                }
            }

            programs.Run(index, code, registers, b.Scratch, n, seed, ref counters.Graph);
            float* from = registers + register * Lanes;
            for (int i = 0; i < n; i++){
                int corner = i / layers, layer = i - corner * layers;
                to[corner * 3 + layer] = from[i];
            }

            counters.Graph.Corners += n;
            counters.Flora.CaveCorners += n;
        }

        private static void Watch(int* watch, ref int count, int ins){
            int at = 0;
            while (at < count && watch[at] < ins) at++;
            if (at < count && watch[at] == ins) return;
            for (int k = count; k > at; k--) watch[k] = watch[k - 1];
            watch[at] = ins;
            count++;
        }

        private static int Row(int* watch, int count, int ins){
            for (int k = 0; k < count; k++)
                if (watch[k] == ins)
                    return k;
            return -1;
        }
    }
}
