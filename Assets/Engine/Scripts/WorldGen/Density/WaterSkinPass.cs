using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The rock skin (§10.17): after every carver and before the aquifer, a carved air voxel
    ///     (<see cref="DensityChunkBuffers.Solid" /> 2) closer than s to water goes back to terrain (1). Water is terrain
    ///     water (terrain class open below the column's water level: the sea, lakes and rivers, and a local fluid's
    ///     level above the sea, §10.18, lava too: AD-198) and the sea caves' volume.
    ///     s lies in <see cref="CaveConfig.WaterSkin" /> and comes from a smooth 3D value
    ///     noise of the world position, so the skin is uneven and tunnels end at different distances.
    ///     <para>
    ///         Water outside the chunk is read from a ring of <see cref="RingCells" /> cell columns whose terrain class
    ///         comes from the corner program, the own ranges and the interpolation of
    ///         <see cref="DensityPasses.Terrain{TPrograms}" />, so it equals the owning chunk's class bit for bit and both
    ///         sides of a seam see the same water. The distance is the Euclidean distance between voxel centres, from a
    ///         separable transform over a water grid in slabs of rows, capped at the reach.
    ///     </para>
    /// </summary>
    internal static unsafe class WaterSkinPass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Blocks = DensityLayout.BlocksPerColumn;
        private const int Lanes = GraphLimits.MaxLanes;

        /// <summary>The largest skin the ring reaches, in blocks.</summary>
        public const int MaxReach = 8;

        /// <summary>Cell columns of the ring on each side of the chunk.</summary>
        public const int RingCells = (MaxReach + DensityLayout.CellXZ - 1) / DensityLayout.CellXZ;

        /// <summary>Cell columns per side of the chunk and its ring.</summary>
        public const int RingCellSide = DensityLayout.CellColumns + 2 * RingCells;

        /// <summary>Corner columns per side of the chunk and its ring.</summary>
        public const int RingCornerSide = RingCellSide + 1;

        /// <summary>Voxel columns per side of the water grid: the chunk and the reach on each side.</summary>
        public const int GridSide = N + 2 * MaxReach;

        /// <summary>Carved rows per slab; the grid holds them and the reach above and below.</summary>
        public const int SlabRows = 64;

        public const int GridRows = SlabRows + 2 * MaxReach;

        /// <summary>Spacing of the skin noise's lattice, in blocks.</summary>
        public const int NoiseSpacing = 8;

        /// <summary>Distances are capped at the reach plus one; this is the square of the cap at its largest.</summary>
        private const int FarD2 = (MaxReach + 1) * (MaxReach + 1);

        internal static void Run<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CaveConfig caves, uint seed, int2 chunk,
            int sea, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            // The highest water level within reach: the sea's, or a local fluid's above it.
            int waterLevel = LocalFluid.MaxLevel(b, sea);
            if (!terrain.HasCaves || caves.WaterSkin.y <= 0f || waterLevel < 1) return;
            int reach = math.min(MaxReach, (int)math.ceil(caves.WaterSkin.y));
            // A carved voxel at y ≥ waterLevel − 1 + reach lies at least reach (≥ s) from every water voxel.
            int top = math.min(H - 1, waterLevel + reach - 2), lavaLevel = caves.LavaLevel;
            int cLo = H, cHi = -1;
            for (int cell = 0; cell < DensityLayout.CellColumns * DensityLayout.CellColumns; cell++)
            for (int k = 0; k < Blocks; k++){
                if (b.CarvedBlocks[cell * Blocks + k] == 0) continue;
                int y0 = k * DensityLayout.BlockHeight, y1 = y0 + DensityLayout.BlockHeight - 1;
                if (y0 > top || y1 <= lavaLevel) continue;
                cLo = math.min(cLo, math.max(y0, lavaLevel + 1));
                cHi = math.max(cHi, math.min(y1, top));
            }

            if (cHi < cLo) return;
            // Water rows that can lie within the reach of a carved voxel.
            int wLo = math.max(0, cLo - reach), wHi = math.min(waterLevel - 1, cHi + reach);
            if (wLo > wHi) return;
            if (!Ranges(terrain, wHi, ref b) && !SeaCavePass.Near(b, chunk, reach)) return;
            counters.Caves.SkinChunks++;
            RingCorners(programs, terrain, code, seed, chunk, reach, wLo, wHi, ref b, ref counters);

            byte* wet = stackalloc byte[GridSide * GridSide];
            byte* near = stackalloc byte[GridSide * N];
            for (int s = cLo; s <= cHi; s += SlabRows){
                int e = math.min(cHi, s + SlabRows - 1);
                int gLo = math.max(0, s - reach), gHi = math.min(H - 1, e + reach);
                int rows = gHi - gLo + 1;
                if (!WaterGrid(terrain, chunk, reach, gLo, rows, math.min(gHi, waterLevel - 1), sea, ref b)) continue;
                Distances(reach, b.SkinWater, b.SkinDist, wet, near);
                Revert(caves, seed, chunk, reach, s, e, gLo, near, ref b, ref counters);
            }
        }

        /// <summary>
        ///     The open blocks of every cell column of the chunk and its ring (the chunk's from the terrain pass, the ring's
        ///     from the own ranges as the terrain pass finds them); whether any of them can hold water at or below
        ///     <paramref name="wHi" />.
        /// </summary>
        private static bool Ranges(in DensityTerrainGraph terrain, int wHi, ref DensityChunkBuffers b){
            const int size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.ChunkLatticeOffset;
            int perBlock = DensityLayout.BlockHeight / terrain.CellHeight;
            int topBlock = math.min(Blocks - 1, (int)math.floor(terrain.SlideEnd / DensityLayout.BlockHeight));
            for (int cz = 0; cz < RingCornerSide; cz++)
            for (int cx = 0; cx < RingCornerSide; cx++){
                int2 own = DensityPasses.OwnRange(terrain, ref b, (offset + cz - RingCells) * size + offset + cx - RingCells);
                int c = cz * RingCornerSide + cx;
                b.SkinOwnLow[c] = own.x;
                b.SkinOwnHigh[c] = own.y;
                b.SkinNeedLow[c] = terrain.Layers;
                b.SkinNeedHigh[c] = -1;
            }

            bool any = false;
            for (int hz = 0; hz < RingCellSide; hz++)
            for (int hx = 0; hx < RingCellSide; hx++){
                int bx = hx - RingCells, bz = hz - RingCells, h = hz * RingCellSide + hx;
                int first, last;
                if (bx >= 0 && bx < DensityLayout.CellColumns && bz >= 0 && bz < DensityLayout.CellColumns){
                    int cell = bz * DensityLayout.CellColumns + bx;
                    first = b.FirstOpen[cell];
                    last = b.LastOpen[cell];
                }
                else{
                    int c00 = hz * RingCornerSide + hx, c10 = c00 + 1, c01 = c00 + RingCornerSide, c11 = c01 + 1;
                    int minLow = math.min(math.min(b.SkinOwnLow[c00], b.SkinOwnLow[c10]), math.min(b.SkinOwnLow[c01], b.SkinOwnLow[c11]));
                    int maxHigh = math.max(math.max(b.SkinOwnHigh[c00], b.SkinOwnHigh[c10]), math.max(b.SkinOwnHigh[c01], b.SkinOwnHigh[c11]));
                    first = math.max(0, DensityPasses.CeilDiv(minLow - perBlock, perBlock));
                    last = math.min(topBlock, DensityPasses.FloorDiv(maxHigh, perBlock));
                }

                b.SkinFirst[h] = first;
                b.SkinLast[h] = last;
                // Below `first` every block is solid.
                any |= first * DensityLayout.BlockHeight <= wHi;
            }

            return any;
        }

        /// <summary>
        ///     The corner program on the ring's corner columns, on the layers of the open blocks that hold water rows
        ///     <paramref name="wLo" /> … <paramref name="wHi" />, one run per corner column (in slices of at most
        ///     <see cref="Lanes" /> layers).
        /// </summary>
        private static void RingCorners<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int reach,
            int wLo, int wHi, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int perBlock = DensityLayout.BlockHeight / terrain.CellHeight;
            int kLo = wLo / DensityLayout.BlockHeight, kHi = wHi / DensityLayout.BlockHeight;
            for (int hz = 0; hz < RingCellSide; hz++)
            for (int hx = 0; hx < RingCellSide; hx++){
                if (Inside(hx, hz) || !InReach(hx, hz, reach)) continue;
                int h = hz * RingCellSide + hx;
                int lo = math.max(kLo, b.SkinFirst[h]), hi = math.min(kHi, b.SkinLast[h]);
                if (lo > hi) continue;
                int c00 = hz * RingCornerSide + hx;
                Need(ref b, c00, lo * perBlock, (hi + 1) * perBlock);
                Need(ref b, c00 + 1, lo * perBlock, (hi + 1) * perBlock);
                Need(ref b, c00 + RingCornerSide, lo * perBlock, (hi + 1) * perBlock);
                Need(ref b, c00 + RingCornerSide + 1, lo * perBlock, (hi + 1) * perBlock);
            }

            GraphProgram program = code.Programs[terrain.CornerProgram];
            int markerRegister = -1;
            for (int o = 0; o < program.OutputCount; o++){
                GraphSlot s = code.Slots[program.OutputStart + o];
                if (s.Slot == terrain.Marker) markerRegister = s.Register;
            }

            for (int cz = 0; cz < RingCornerSide; cz++)
            for (int cx = 0; cx < RingCornerSide; cx++){
                int c = cz * RingCornerSide + cx;
                int need = b.SkinNeedHigh[c];
                if (need < b.SkinNeedLow[c]) continue;
                for (int lo = b.SkinNeedLow[c]; lo <= need; lo += Lanes)
                    CornerSlice(programs, terrain, code, seed, chunk, cx - RingCells, cz - RingCells, c, lo, math.min(need - lo + 1, Lanes), markerRegister,
                        ref b, ref counters);
            }
        }

        /// <summary>Whether ring cell column (hx, hz) holds a voxel within <paramref name="reach" /> of the chunk.</summary>
        private static bool InReach(int hx, int hz, int reach){
            int x0 = (hx - RingCells) * 4, z0 = (hz - RingCells) * 4;
            return x0 + 3 >= -reach && x0 < N + reach && z0 + 3 >= -reach && z0 < N + reach;
        }

        private static bool Inside(int hx, int hz){
            int bx = hx - RingCells, bz = hz - RingCells;
            return bx >= 0 && bx < DensityLayout.CellColumns && bz >= 0 && bz < DensityLayout.CellColumns;
        }

        private static void Need(ref DensityChunkBuffers b, int c, int lo, int hi){
            b.SkinNeedLow[c] = math.min(b.SkinNeedLow[c], lo);
            b.SkinNeedHigh[c] = math.max(b.SkinNeedHigh[c], hi);
        }

        /// <summary>The corner program on <paramref name="n" /> layers from <paramref name="lo" /> of the corner column at chunk-relative corner (cx, cz).</summary>
        private static void CornerSlice<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int cx, int cz,
            int c, int lo, int n, int markerRegister, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.ChunkLatticeOffset;
            GraphProgram program = code.Programs[terrain.CornerProgram];
            float* registers = b.Registers;
            int h = terrain.CellHeight;
            int padded = (n + 3) & ~3;
            float wx = chunk.x + 4 * cx, wz = chunk.y + 4 * cz;
            int l = (offset + cz) * size + offset + cx;
            for (int i = 0; i < padded; i++){
                registers[i] = wx;
                registers[Lanes + i] = (lo + math.min(i, n - 1)) * h;
                registers[2 * Lanes + i] = wz;
            }

            for (int i = 0; i < program.InputCount; i++){
                GraphSlot s = code.Slots[program.InputStart + i];
                float v = b.Lattice[s.Slot * size * size + l];
                float* row = registers + s.Register * Lanes;
                for (int k = 0; k < padded; k++) row[k] = v;
            }

            programs.Run(terrain.CornerProgram, code, registers, b.Scratch, n, seed, ref counters.Graph);
            float* from = registers + markerRegister * Lanes;
            float* to = b.SkinCorners + c * DensityLayout.MaxLayers + lo;
            for (int i = 0; i < n; i++) to[i] = from[i];
            counters.Graph.Corners += n;
            counters.Caves.SkinCorners += n;
        }

        private static int GridIndex(int gx, int gz){
            return (gx + MaxReach) * GridSide + gz + MaxReach;
        }

        /// <summary>
        ///     The water grid of rows <paramref name="gLo" /> … gLo + rows − 1 over the chunk and the reach around it:
        ///     1 where a voxel at y ≤ <paramref name="wTop" /> and below its column's water level is terrain water. Whether any voxel is.
        /// </summary>
        private static bool WaterGrid(in DensityTerrainGraph terrain, int2 chunk, int reach, int gLo, int rows, int wTop, int sea, ref DensityChunkBuffers b){
            byte* grid = b.SkinWater;
            for (int gx = -reach; gx < N + reach; gx++) UnsafeUtility.MemClear(grid + GridIndex(gx, -reach) * GridRows, (N + 2 * reach) * GridRows);
            if (wTop < gLo) return false;
            bool any = false;
            // Inside the chunk: the terrain class after the carvers (carved voxels were terrain).
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                byte* column = b.Solid + (x * N + z) * H;
                byte* cell = grid + GridIndex(x, z) * GridRows;
                int top = math.min(wTop, LocalFluid.Level(b, x, z, sea) - 1);
                // Below the first open block all terrain is rock.
                int from = math.max(gLo, b.FirstOpen[(z >> 2) * DensityLayout.CellColumns + (x >> 2)] * DensityLayout.BlockHeight);
                for (int y = from; y <= top; y++){
                    byte w = column[y] == 0 ? (byte)1 : (byte)0;
                    cell[y - gLo] = w;
                    any |= w != 0;
                }
            }

            // The ring: per open block from the corners, solid below the open blocks, open above them.
            int perBlock = DensityLayout.BlockHeight / terrain.CellHeight;
            const int stride = DensityLayout.MaxLayers;
            int kLo = gLo / DensityLayout.BlockHeight, kHi = wTop / DensityLayout.BlockHeight;
            for (int hz = 0; hz < RingCellSide; hz++)
            for (int hx = 0; hx < RingCellSide; hx++){
                if (Inside(hx, hz) || !InReach(hx, hz, reach)) continue;
                int x0 = (hx - RingCells) * 4, z0 = (hz - RingCells) * 4;
                int h = hz * RingCellSide + hx;
                int first = b.SkinFirst[h], last = b.SkinLast[h];
                float* c00 = b.SkinCorners + (hz * RingCornerSide + hx) * stride, c10 = c00 + stride;
                float* c01 = c00 + RingCornerSide * stride, c11 = c01 + stride;
                for (int k = math.max(kLo, first); k <= kHi; k++){
                    int baseY = k * DensityLayout.BlockHeight;
                    bool mixed = false, open = k > last;
                    if (!open){
                        int j0 = k * perBlock, j1 = j0 + perBlock;
                        bool anySolid = false, anyAir = false;
                        for (int j = j0; j <= j1; j++){
                            bool4 above = new float4(c00[j], c10[j], c01[j], c11[j]) > 0f;
                            anySolid |= math.any(above);
                            anyAir |= !math.all(above);
                        }

                        if (anySolid && anyAir){
                            mixed = true;
                            if (terrain.CellHeight == 4) GraphInterpolation.Trilinear(c00, c10, c01, c11, 4, baseY, b.Block);
                            else GraphInterpolation.Trilinear(c00, c10, c01, c11, 8, baseY, b.Block);
                        }
                        else if (!anySolid) open = true;
                        else continue;
                    }

                    int yA = math.max(baseY, gLo), yB = math.min(baseY + DensityLayout.BlockHeight - 1, wTop);
                    for (int vx = 0; vx < 4; vx++)
                    for (int vz = 0; vz < 4; vz++){
                        int gx = x0 + vx, gz = z0 + vz;
                        if (gx < -reach || gx >= N + reach || gz < -reach || gz >= N + reach) continue;
                        byte* cell = grid + GridIndex(gx, gz) * GridRows;
                        int yTop = math.min(yB, LocalFluid.Level(b, gx, gz, sea) - 1);
                        for (int y = yA; y <= yTop; y++){
                            bool w = !mixed || b.Block[(y - baseY) * 16 + vz * 4 + vx] <= 0f;
                            if (!w) continue;
                            cell[y - gLo] = 1;
                            any = true;
                        }
                    }
                }
            }

            // The sea caves' whole volume counts as water.
            any |= SeaCavePass.MarkWater(ref b, chunk, reach, gLo, math.min(wTop, sea - 1), grid, GridSide, GridRows, MaxReach);
            return any;
        }

        /// <summary>
        ///     The squared distance from every voxel of the chunk's columns (the reach around them along x) to the nearest
        ///     water voxel of <paramref name="grid" />, capped at (reach + 1)²: along y per grid column, then along z into
        ///     <paramref name="dist" />. Along y the distance of a row is the smallest of d² over the offsets d within the reach that
        ///     lead to water, so the column is laid over itself once per offset; along z the same with the columns beside it.
        ///     Always all <see cref="GridRows" /> rows: those past the slab's hold no water.
        /// </summary>
        /// <param name="grid">The water; its wet columns become the distances along y, the others stay as they are.</param>
        /// <param name="wet">Per grid column: whether it holds water.</param>
        /// <param name="near">
        ///     Per column of <paramref name="dist" />: whether a grid column within the reach along z holds water. The rows of a
        ///     column without are not written: every distance there is the cap.
        /// </param>
        internal static void Distances(int reach, byte* grid, byte* dist, byte* wet, byte* near){
            byte cap = (byte)((reach + 1) * (reach + 1));
            byte* padded = stackalloc byte[GridRows + 2 * MaxReach];
            UnsafeUtility.MemSet(padded, cap, GridRows + 2 * MaxReach);
            byte* rows = padded + MaxReach;
            for (int gx = -reach; gx < N + reach; gx++)
            for (int gz = -reach; gz < N + reach; gz++){
                int column = GridIndex(gx, gz);
                byte* cell = grid + column * GridRows;
                ulong any = 0;
                for (int w = 0; w < GridRows / sizeof(ulong); w++) any |= ((ulong*)cell)[w];
                wet[column] = any != 0 ? (byte)1 : (byte)0;
                if (any == 0) continue;
                for (int r = 0; r < GridRows; r++) rows[r] = cell[r] != 0 ? (byte)0 : cap;
                UnsafeUtility.MemCpy(cell, rows, GridRows);
                for (int dy = 1; dy <= reach; dy++){
                    Nearer(cell, rows - dy, (byte)(dy * dy));
                    Nearer(cell, rows + dy, (byte)(dy * dy));
                }
            }

            for (int gx = -reach; gx < N + reach; gx++)
            for (int z = 0; z < N; z++){
                int column = (gx + MaxReach) * N + z;
                byte* to = dist + column * GridRows;
                bool any = false;
                for (int dz = -reach; dz <= reach; dz++){
                    int from = GridIndex(gx, z + dz);
                    if (wet[from] == 0) continue;
                    if (!any) UnsafeUtility.MemSet(to, cap, GridRows);
                    any = true;
                    Nearer(to, grid + from * GridRows, (byte)(dz * dz));
                }

                near[column] = any ? (byte)1 : (byte)0;
            }
        }

        /// <summary>
        ///     Every row of <paramref name="to" /> to the smaller of itself and <paramref name="from" /> + <paramref name="d2" />. The sums stay
        ///     below 256 (at most 81 + 64), so all of it is byte arithmetic.
        /// </summary>
        private static void Nearer(byte* to, byte* from, byte d2){
            for (int r = 0; r < GridRows; r++){
                byte d = (byte)(from[r] + d2);
                to[r] = d < to[r] ? d : to[r];
            }
        }

        /// <summary>
        ///     Carved air of rows <paramref name="s" /> … <paramref name="e" /> closer than the skin to water becomes terrain. A column with
        ///     no water within the reach is skipped; in the others the distances are put together at the first carved voxel.
        /// </summary>
        private static void Revert(in CaveConfig caves, uint seed, int2 chunk, int reach, int s, int e, int gLo, byte* near, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters){
            float2 skin = caves.WaterSkin;
            int reach2 = reach * reach;
            byte* nearest = stackalloc byte[GridRows];
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                bool any = false;
                for (int dx = -reach; dx <= reach; dx++) any |= near[(x + dx + MaxReach) * N + z] != 0;
                if (!any) continue;
                byte* column = b.Solid + (x * N + z) * H;
                bool known = false;
                for (int y = s; y <= e; y++){
                    if (column[y] != 2) continue;
                    if (!known){
                        UnsafeUtility.MemSet(nearest, FarD2, GridRows);
                        for (int dx = -reach; dx <= reach; dx++){
                            int from = (x + dx + MaxReach) * N + z;
                            if (near[from] != 0) Nearer(nearest, b.SkinDist + from * GridRows, (byte)(dx * dx));
                        }

                        known = true;
                    }

                    int d2 = nearest[y - gLo];
                    if (d2 >= reach2) continue;
                    float w = Width(new int3(chunk.x + x, y, chunk.y + z), seed, skin);
                    if (d2 >= w * w) continue;
                    column[y] = 1;
                    b.TrackCarve(x, y, z, 2, 1);
                    counters.Caves.SkinVoxels++;
                }
            }
        }

        /// <summary>The skin at world voxel <paramref name="p" />: <paramref name="skin" />.x … .y from a smooth 3D value noise.</summary>
        internal static float Width(int3 p, uint seed, float2 skin){
            int3 c = p >> 3;
            float3 f = (new float3(p & (NoiseSpacing - 1)) + .5f) / NoiseSpacing;
            float3 t = f * f * (3f - 2f * f);
            int sd = (int)(seed ^ HashSalts.WaterSkin);
            float v000 = Hash01(c, sd), v100 = Hash01(c + new int3(1, 0, 0), sd), v010 = Hash01(c + new int3(0, 1, 0), sd),
                v110 = Hash01(c + new int3(1, 1, 0), sd), v001 = Hash01(c + new int3(0, 0, 1), sd), v101 = Hash01(c + new int3(1, 0, 1), sd),
                v011 = Hash01(c + new int3(0, 1, 1), sd), v111 = Hash01(c + new int3(1, 1, 1), sd);
            float x00 = math.lerp(v000, v100, t.x), x10 = math.lerp(v010, v110, t.x), x01 = math.lerp(v001, v101, t.x), x11 = math.lerp(v011, v111, t.x);
            float v = math.lerp(math.lerp(x00, x10, t.y), math.lerp(x01, x11, t.y), t.z);
            return math.lerp(skin.x, skin.y, v);
        }

        private static float Hash01(int3 c, int seed){
            return (math.hash(new int4(c, seed)) >> 8) * (1f / (1 << 24));
        }
    }
}
