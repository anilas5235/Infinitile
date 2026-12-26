using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>The lattice slots of the graph's aquifer outputs (§10.8, <see cref="GraphOutputs.Aquifer" />).</summary>
    public struct AquiferSlots{
        public int Floodedness, Spread, Lava, Barrier;

        public readonly bool IsCreated => Floodedness >= 0;

        public static AquiferSlots None => new(){ Floodedness = -1, Spread = -1, Lava = -1, Barrier = -1 };

        /// <summary>The slots of <paramref name="graph" />'s aquifer outputs; <see cref="None" /> unless it has all of them as 2D lattice outputs.</summary>
        public static AquiferSlots Of(CompiledNoiseGraph graph){
            int[] s = new int[GraphOutputs.Aquifer.Length];
            for (int k = 0; k < s.Length; k++){
                GraphOutputInfo o = graph.Output(GraphOutputs.Aquifer[k]);
                if (o is not{ BoundOnly: false, Is3D: false, LatticeValue: >= 0 }) return None;
                s[k] = o.LatticeValue;
            }

            return new AquiferSlots{ Floodedness = s[0], Spread = s[1], Lava = s[2], Barrier = s[3] };
        }
    }

    /// <summary>
    ///     P4c and P4d (§10.8): the aquifer state of every carved voxel above the lava level, and the seal.
    ///     <list type="bullet">
    ///         <item>
    ///             Cells of 16 × 12 × 16 with a hashed centre (x and z on the lattice), each dry or lava (a flooded cell
    ///             whose level makes it lava, <see cref="IsLava" />; the aquifer holds no water, §10.17), from
    ///             <see cref="GraphOutputs.PreliminarySurface" /> at the centre and ±16 in x and z and the aquifer noises at
    ///             the centre: all lattice values.
    ///         </item>
    ///         <item>
    ///             A voxel's substance: the nearest centre c1 of its block's window (2 × 4 × 2 cells) gives air or
    ///             lava at its y; the voxel is a barrier (rock) where a cell k of another substance has its
    ///             bisector with c1 closer than b / 4, b = 2…4 from the barrier noise: walls b / 2 = 1…2 thick.
    ///             Both are read at the warped position (<see cref="WarpBox" />), so the walls bend. The
    ///             substance is a pure function of the position (<see cref="Block" />), so every chunk agrees on it.
    ///         </item>
    ///         <item>
    ///             Within <see cref="CaveConfig.AquiferSurfaceDepth" /> under the surface (the lowest preliminary surface at
    ///             the corners of the voxel's 4 × 4 block column) the band is dry: no lava and no barrier, so own levels
    ///             never show near the land surface.
    ///         </item>
    ///         <item>
    ///             A carved voxel takes it: a barrier is rock; lava stays out of a voxel beside or over terrain air above
    ///             the sea; lava beside terrain water is rock; air whose upper or side neighbour is predicted lava or terrain
    ///             water is rock (the seal). "Predicted" is the neighbour's substance whether
    ///             it is carved or not, so the seal needs no neighbour's caves and is leak-free across chunk borders.
    ///         </item>
    ///         <item>
    ///             The only fact of another chunk it reads is the terrain class of the voxels just outside the chunk,
    ///             which the halo computes exactly as that chunk's terrain pass does, lazily per 4 × 8 × 4 block where
    ///             a border voxel needs it.
    ///         </item>
    ///     </list>
    /// </summary>
    public static unsafe class AquiferPass{
        /// <summary>Cell size in x and z, and in y.</summary>
        public const int CellXZ = 16, CellY = 12;

        /// <summary>
        ///     The barrier width b (half-thickness b / 4 per side): <see cref="BarrierBase" /> + <see cref="BarrierScale" /> ·
        ///     the mean barrier noise, clamped to <see cref="BarrierMin" /> … <see cref="BarrierMax" />, so walls are 1…2
        ///     thick.
        /// </summary>
        public const int BarrierMin = 2, BarrierMax = 4, BarrierBase = 3, BarrierScale = 2;

        /// <summary>A cell whose centre lies above its local surface − this is dry.</summary>
        public const int DryDepth = 8;

        /// <summary>
        ///     A flooded cell's level: <see cref="LevelStep" /> · floor(y / step) + <see cref="LevelOffset" /> + spread ·
        ///     <see cref="SpreadRange" />, snapped to multiples of <see cref="LevelSnap" /> so neighbouring pools share a
        ///     surface more often.
        /// </summary>
        public const int LevelStep = 40, LevelOffset = 20, SpreadRange = 10, LevelSnap = 5;

        /// <summary>
        ///     The wall warp: the substance geometry (nearest centre and barrier) is read at p + warp(p),
        ///     so walls bend instead of lying on the flat bisector. Two octaves of smoothed integer value noise: a bend of
        ///     up to <see cref="WarpBend" /> blocks on a lattice of <see cref="WarpSpacing" /> whose values are mostly near
        ///     the extremes, plus a wiggle of up to <see cref="WarpWiggle" /> on a lattice of <see cref="WiggleSpacing" />.
        ///     Together at most <see cref="WarpAmplitude" /> blocks per axis, the most the 2 × 2 cell window allows. The
        ///     levels stay at the true y. Exact integer math, so the job and the managed reference agree bit for bit.
        /// </summary>
        public const int WarpSpacing = 16, WarpBend = 3, WiggleSpacing = 8, WarpWiggle = 1, WarpAmplitude = WarpBend + WarpWiggle;

        /// <summary>The warp's unit: 1 / 64 block.</summary>
        public const int WarpUnit = 64;

        /// <summary>Substances: air, lava and the barrier (rock).</summary>
        public const byte Air = 0, Lava = 1, Barrier = 2;

        /// <summary>Cells along x and z of a chunk's table (cell −1 … 2 from the chunk's first cell).</summary>
        public const int TableXZ = 4;

        /// <summary>Lowest cell y (j) of the table and its layers: j −1 … 44.</summary>
        public const int MinJ = -1, TableLayers = 46;

        public const int TableCells = TableXZ * TableXZ * TableLayers;

        /// <summary>Blocks along x and z of the region the substance is computed on: the chunk's 8 and one on each side.</summary>
        public const int RegionXZ = DensityLayout.CellColumns + 2;

        public const int RegionBlocks = RegionXZ * RegionXZ * DensityLayout.BlocksPerColumn;

        /// <summary>ulongs per region block: lava and barrier lanes, two words each.</summary>
        public const int MaskWords = 4;

        /// <summary>Halo cell columns: 8 on each side of the chunk (x −1, x 32, z −1, z 32).</summary>
        public const int HaloColumns = 4 * DensityLayout.CellColumns;

        public const int HaloBlocks = HaloColumns * DensityLayout.BlocksPerColumn;

        private const int Window = 16;
        private const int Blocks = DensityLayout.BlocksPerColumn;
        private const int Height = DensityLayout.Height;
        private const int N = DensityLayout.ChunkSize;

        /// <summary>
        ///     Runs after <see cref="CavePass" />: every carved air voxel (<see cref="DensityChunkBuffers.Solid" /> 2) above
        ///     <paramref name="lavaLevel" /> becomes lava (3), rock (1) or stays air.
        /// </summary>
        internal static void Run<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CaveConfig caves, uint seed, int2 chunk,
            int waterLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (!terrain.HasCaves || !terrain.Aquifer.IsCreated || !caves.Aquifers) return;
            int lavaLevel = caves.LavaLevel;
            int byLo = Blocks, byHi = -1;
            for (int i = 0; i < DensityLayout.CellColumns * DensityLayout.CellColumns * Blocks; i++)
                if (b.CarvedBlocks[i] != 0){
                    int k = i % Blocks;
                    byLo = math.min(byLo, k);
                    byHi = math.max(byHi, k);
                }

            if (byHi < 0) return;
            int jjLo = math.max(0, FloorDiv(8 * math.max(0, byLo - 1), CellY)), jjHi = math.min(TableLayers - 1, FloorDiv(8 * math.min(Blocks - 1, byHi + 1), CellY) + 3);
            Cells(terrain, caves, seed, chunk, jjLo, jjHi, ref b, ref counters);
            UnsafeUtility.MemClear(b.AquiferBlockDone, RegionBlocks);
            UnsafeUtility.MemClear(b.HaloDone, HaloBlocks);
            for (int h = 0; h < HaloColumns; h++) b.HaloFirst[h] = int.MinValue;

            Context ctx = new(){ WaterLevel = waterLevel, MaxLevel = LocalFluid.MaxLevel(b, waterLevel), LavaLevel = lavaLevel, Chunk = chunk, Seed = seed };
            int* tops = stackalloc int[TableXZ * TableXZ];
            LavaTops(jjLo, jjHi, tops, ref b);
            for (int cell = 0; cell < DensityLayout.CellColumns * DensityLayout.CellColumns; cell++){
                int bx = cell % DensityLayout.CellColumns, bz = cell / DensityLayout.CellColumns;
                ctx.LavaTop = LavaTop(tops, bx, bz);
                for (int k = byLo; k <= byHi; k++){
                    if (b.CarvedBlocks[cell * Blocks + k] == 0) continue;
                    counters.Caves.AquiferBlocks++;
                    if (Quiet(terrain, bx, k, bz, ref ctx, ref b, ref counters)){
                        counters.Caves.AquiferQuietBlocks++;
                        continue;
                    }

                    for (int vx = 0; vx < 4; vx++)
                    for (int vz = 0; vz < 4; vz++){
                        int x = bx * 4 + vx, z = bz * 4 + vz;
                        byte* column = b.Solid + (x * N + z) * Height;
                        for (int ly = 0; ly < DensityLayout.BlockHeight; ly++){
                            int y = k * DensityLayout.BlockHeight + ly;
                            if (y <= lavaLevel || column[y] != 2) continue;
                            byte state = Decide(programs, terrain, code, ref ctx, x, y, z, ref b, ref counters);
                            column[y] = state;
                            b.TrackCarve(x, y, z, 2, state);
                        }
                    }
                }
            }
        }

        /// <summary>
        ///     Whether the aquifer puts lava into the voxels <paramref name="at" /> (chunk-relative, in the chunk or one column beside it)
        ///     where they are carved: its substance there, before what dries or seals it. For passes after <see cref="Run{TPrograms}" />,
        ///     whose table this one takes over.
        /// </summary>
        internal static void Lavas(in DensityTerrainGraph terrain, in CaveConfig caves, uint seed, int2 chunk, int3* at, byte* lava, int count,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            UnsafeUtility.MemClear(lava, count);
            if (!terrain.HasCaves || !terrain.Aquifer.IsCreated || !caves.Aquifers) return;
            int lo = int.MaxValue, hi = int.MinValue;
            for (int i = 0; i < count; i++){
                if (at[i].y <= caves.LavaLevel) continue;
                lo = math.min(lo, at[i].y >> 3);
                hi = math.max(hi, at[i].y >> 3);
            }

            if (hi < lo) return;
            Cells(terrain, caves, seed, chunk, math.max(0, FloorDiv(8 * lo, CellY)), math.min(TableLayers - 1, FloorDiv(8 * hi, CellY) + 3), ref b, ref counters);
            UnsafeUtility.MemClear(b.AquiferBlockDone, RegionBlocks);
            Context ctx = new(){ LavaLevel = caves.LavaLevel, Chunk = chunk, Seed = seed };
            for (int i = 0; i < count; i++)
                if (Pred(at[i], ref ctx, ref b, ref counters) == Lava)
                    lava[i] = 1;
        }

        private struct Context{
            /// <summary>The sea's level, and the highest water level of the chunk and its ring (a local fluid's, §10.18).</summary>
            public int WaterLevel, MaxLevel, LavaLevel;

            /// <summary>From this y on no lava cell reaches the block column <see cref="Quiet" /> looks at, nor the ones beside it (<see cref="LavaTop" />).</summary>
            public int LavaTop;

            public int2 Chunk;
            public uint Seed;
        }

        /// <summary>The highest level of the lava cells of table layers <paramref name="jjLo" /> … <paramref name="jjHi" /> per table column (k · 4 + i), the lowest int where there is none.</summary>
        private static void LavaTops(int jjLo, int jjHi, int* tops, ref DensityChunkBuffers b){
            for (int t = 0; t < TableXZ * TableXZ; t++){
                tops[t] = int.MinValue;
                for (int jj = jjLo; jj <= jjHi; jj++){
                    int c = jj * TableXZ * TableXZ + t;
                    if (b.AquiferCells[c].w != 0) tops[t] = math.max(tops[t], b.AquiferLevels[c]);
                }
            }
        }

        /// <summary>
        ///     The highest lava level of the table columns in the windows of block column (bx, bz) and the ones beside it. A block of
        ///     these columns that starts at or above it has air in every window cell, so its masks are empty.
        /// </summary>
        private static int LavaTop(int* tops, int bx, int bz){
            int iiHi = WindowFrom(bx + 1) + 1, kkHi = WindowFrom(bz + 1) + 1, top = int.MinValue;
            for (int kk = WindowFrom(bz - 1); kk <= kkHi; kk++)
            for (int ii = WindowFrom(bx - 1); ii <= iiHi; ii++)
                top = math.max(top, tops[kk * TableXZ + ii]);
            return top;
        }

        /// <summary>The first of the two table cells along x (or z) in the window of block <paramref name="block" /> (−1 … 8).</summary>
        private static int WindowFrom(int block){
            return FloorDiv(4 * block - 8, CellXZ) + 1;
        }

        /// <summary>
        ///     Whether no voxel of block (bx, k, bz), of the blocks beside it and of the one above it that lies in the chunk and
        ///     below <paramref name="maxLevel" /> is terrain air or water. The terrain pass writes class 0 only into blocks it
        ///     does not mark as rock (<paramref name="states" />, <see cref="DensityChunkBuffers.BlockState" />, 1), and no pass before this one writes it.
        /// </summary>
        internal static bool RockAround(byte* states, int bx, int k, int bz, int maxLevel){
            const int columns = DensityLayout.CellColumns;
            int y0 = k * DensityLayout.BlockHeight;
            if (y0 >= maxLevel) return true;
            byte* state = states + (bz * columns + bx) * Blocks + k;
            return state[0] == 1 && (y0 + DensityLayout.BlockHeight >= maxLevel || k + 1 >= Blocks || state[1] == 1)
                                 && (bx == 0 || state[-Blocks] == 1) && (bx == columns - 1 || state[Blocks] == 1)
                                 && (bz == 0 || state[-columns * Blocks] == 1) && (bz == columns - 1 || state[columns * Blocks] == 1);
        }

        /// <summary>Whether the halo is closed (<see cref="ClosedHalo" />) on every side where block (bx, k, bz) touches it, or starts at or above <paramref name="maxLevel" />.</summary>
        internal static bool ClosedBorder(in DensityTerrainGraph terrain, int bx, int k, int bz, int maxLevel, ref DensityChunkBuffers b){
            const int columns = DensityLayout.CellColumns;
            return k * DensityLayout.BlockHeight >= maxLevel ||
                   (bx != 0 || ClosedHalo(terrain, 0, bz, -1, bz, k, ref b)) && (bx != columns - 1 || ClosedHalo(terrain, 1, bz, columns, bz, k, ref b)) &&
                   (bz != 0 || ClosedHalo(terrain, 2, bx, bx, -1, k, ref b)) && (bz != columns - 1 || ClosedHalo(terrain, 3, bx, bx, columns, k, ref b));
        }

        /// <summary>
        ///     Whether <see cref="Decide{TPrograms}" /> keeps every carved voxel of block (bx, k, bz) above the lava level
        ///     air: the block holds no lava or barrier; the blocks above and beside its carved voxels hold no lava; and below
        ///     the water level no voxel next to them is terrain air or water (inside the chunk from the classes,
        ///     outside from the halo's open range). Where no lava cell reaches and the blocks around are rock, that holds
        ///     whichever voxels are carved, and none is read.
        /// </summary>
        private static bool Quiet(in DensityTerrainGraph terrain, int bx, int k, int bz, ref Context ctx, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            int y0 = k * DensityLayout.BlockHeight, yFrom = math.max(y0, ctx.LavaLevel + 1), yTop = y0 + DensityLayout.BlockHeight - 1;
            bool dry = y0 >= ctx.LavaTop, rock = RockAround(b.BlockState, bx, k, bz, ctx.MaxLevel);
            if (dry && rock && ClosedBorder(terrain, bx, k, bz, ctx.MaxLevel, ref b)) return true;
            bool any = false, west = false, east = false, south = false, north = false, top = false;
            for (int lx = 0; lx < 4; lx++)
            for (int lz = 0; lz < 4; lz++){
                byte* column = b.Solid + ((4 * bx + lx) * N + 4 * bz + lz) * Height;
                for (int y = yFrom; y <= yTop; y++){
                    if (column[y] != 2) continue;
                    any = true;
                    west |= lx == 0;
                    east |= lx == 3;
                    south |= lz == 0;
                    north |= lz == 3;
                    top |= y == yTop;
                }
            }

            if (!any) return true;
            if (!dry){
                ulong* m = Masks(bx, k, bz, ref ctx, ref b, ref counters);
                if ((m[0] | m[1] | m[2] | m[3]) != 0) return false;
                if (west && HasFluid(bx - 1, k, bz, ref ctx, ref b, ref counters) || east && HasFluid(bx + 1, k, bz, ref ctx, ref b, ref counters) ||
                    south && HasFluid(bx, k, bz - 1, ref ctx, ref b, ref counters) || north && HasFluid(bx, k, bz + 1, ref ctx, ref b, ref counters) ||
                    top && k + 1 < Blocks && HasFluid(bx, k + 1, bz, ref ctx, ref b, ref counters))
                    return false;
            }

            if (y0 >= ctx.MaxLevel) return true;
            // Outside the chunk: the side neighbours lie in halo block k, which is closed below the halo column's open range.
            const int columns = DensityLayout.CellColumns;
            if (west && bx == 0 && !ClosedHalo(terrain, 0, bz, -1, bz, k, ref b)) return false;
            if (east && bx == columns - 1 && !ClosedHalo(terrain, 1, bz, columns, bz, k, ref b)) return false;
            if (south && bz == 0 && !ClosedHalo(terrain, 2, bx, bx, -1, k, ref b)) return false;
            if (north && bz == columns - 1 && !ClosedHalo(terrain, 3, bx, bx, columns, k, ref b)) return false;
            // Inside the chunk: the seal's neighbours lie at y0 … y0 + 8 in the block's columns and the ring around them.
            if (rock) return true;
            int yHi = math.min(y0 + DensityLayout.BlockHeight, ctx.MaxLevel - 1);
            for (int x = math.max(0, 4 * bx - 1); x <= math.min(N - 1, 4 * bx + 4); x++)
            for (int z = math.max(0, 4 * bz - 1); z <= math.min(N - 1, 4 * bz + 4); z++){
                byte* column = b.Solid + (x * N + z) * Height;
                int colTop = math.min(yHi, LocalFluid.Level(b, x, z, ctx.WaterLevel) - 1);
                for (int y = y0; y <= colTop; y++)
                    if (column[y] == 0)
                        return false;
            }

            return true;
        }

        /// <summary>Whether halo block k of halo cell column (hx, hz) on <paramref name="side" /> lies below its open range, so none of its voxels is open.</summary>
        private static bool ClosedHalo(in DensityTerrainGraph terrain, int side, int along, int hx, int hz, int k, ref DensityChunkBuffers b){
            int h = side * DensityLayout.CellColumns + along;
            if (b.HaloFirst[h] == int.MinValue) HaloRange(terrain, hx, hz, h, ref b);
            return k < b.HaloFirst[h];
        }

        /// <summary>Whether block (bx, by, bz) holds lava.</summary>
        private static bool HasFluid(int bx, int by, int bz, ref Context ctx, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            ulong* m = Masks(bx, by, bz, ref ctx, ref b, ref counters);
            return (m[0] | m[1]) != 0;
        }

        /// <summary>The class of the carved air voxel (x, y, z) after the aquifer and the seal.</summary>
        private static byte Decide<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, ref Context ctx, int x, int y, int z,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            byte s = Sub(x, y, z, ref ctx, ref b, ref counters);
            if (s == Barrier){
                counters.Caves.BarrierVoxels++;
                return 1;
            }

            if (s == Lava){
                // No lava beside terrain air above the sea.
                bool dry = false;
                for (int d = 0; d < 6 && !dry; d++){
                    int3 q = Neighbour(x, y, z, d);
                    int level = Level(ref ctx, q, ref b);
                    // Open sky right over the water level is the water's surface; anything else open above it dries it.
                    if (q.y >= level && q.y < Height && !(d == 1 && q.y == level) &&
                        Open(programs, terrain, code, ref ctx, q, ref b, ref counters)) dry = true;
                }

                if (!dry){
                    for (int d = 0; d < 6; d++){
                        int3 q = Neighbour(x, y, z, d);
                        if (q.y < 0 || q.y >= Height) continue;
                        if (q.y < Level(ref ctx, q, ref b) && Open(programs, terrain, code, ref ctx, q, ref b, ref counters)){
                            counters.Caves.LavaSealedVoxels++;
                            return 1;
                        }
                    }

                    counters.Caves.AquiferLavaVoxels++;
                    return 3;
                }

                counters.Caves.DriedVoxels++;
            }

            // The seal: air under or beside predicted fluid or terrain water is rock.
            for (int d = 1; d < 6; d++){
                int3 q = Neighbour(x, y, z, d);
                if (q.y >= Height) continue;
                if (Pred(q, ref ctx, ref b, ref counters) != Air ||
                    q.y < Level(ref ctx, q, ref b) && Open(programs, terrain, code, ref ctx, q, ref b, ref counters)){
                    counters.Caves.SealedVoxels++;
                    return 1;
                }
            }

            return 2;
        }

        /// <summary>The water level of q's column (inside the chunk or one voxel outside it): the sea's, or a local fluid's above it.</summary>
        private static int Level(ref Context ctx, int3 q, ref DensityChunkBuffers b){
            return LocalFluid.Level(b, q.x, q.z, ctx.WaterLevel);
        }

        /// <summary>Neighbour d of (x, y, z): 0 below, 1 above, 2…5 the sides.</summary>
        private static int3 Neighbour(int x, int y, int z, int d){
            return d switch{
                0 => new int3(x, y - 1, z),
                1 => new int3(x, y + 1, z),
                2 => new int3(x - 1, y, z),
                3 => new int3(x + 1, y, z),
                4 => new int3(x, y, z - 1),
                _ => new int3(x, y, z + 1)
            };
        }

        /// <summary>The predicted fluid of q: its substance above the lava level, barriers and air as <see cref="Air" />.</summary>
        private static byte Pred(int3 q, ref Context ctx, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (q.y <= ctx.LavaLevel) return Air;
            byte s = Sub(q.x, q.y, q.z, ref ctx, ref b, ref counters);
            return s == Barrier ? Air : s;
        }

        /// <summary>Whether q (inside the chunk or one voxel outside it) is terrain air or water: <see cref="DensityChunkBuffers.Solid" /> 0.</summary>
        private static bool Open<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, ref Context ctx, int3 q, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (q.y < 0) return false;
            if (q.x >= 0 && q.x < N && q.z >= 0 && q.z < N) return b.Solid[(q.x * N + q.z) * Height + q.y] == 0;
            int side, along, hx, hz;
            if (q.x < 0){
                side = 0;
                along = q.z >> 2;
                hx = -1;
                hz = along;
            }
            else if (q.x >= N){
                side = 1;
                along = q.z >> 2;
                hx = DensityLayout.CellColumns;
                hz = along;
            }
            else if (q.z < 0){
                side = 2;
                along = q.x >> 2;
                hx = along;
                hz = -1;
            }
            else{
                side = 3;
                along = q.x >> 2;
                hx = along;
                hz = DensityLayout.CellColumns;
            }

            int h = side * DensityLayout.CellColumns + along;
            if (b.HaloFirst[h] == int.MinValue) HaloRange(terrain, hx, hz, h, ref b);
            int k = q.y >> 3;
            if (k < b.HaloFirst[h]) return false;
            if (k > b.HaloLast[h]) return true;
            int hb = h * Blocks + k;
            if (b.HaloDone[hb] == 0){
                HaloBlock(programs, terrain, code, ctx.Seed, ctx.Chunk, hx, hz, k, b.HaloMasks + 2 * hb, ref b, ref counters);
                b.HaloDone[hb] = 1;
            }

            int lane = (q.y & 7) * 16 + (q.z & 3) * 4 + (q.x & 3);
            return (b.HaloMasks[2 * hb + (lane >> 6)] & (1ul << (lane & 63))) == 0;
        }

        /// <summary>The open blocks of halo cell column (hx, hz), as <see cref="DensityPasses.Terrain{TPrograms}" /> finds them for its own chunk.</summary>
        private static void HaloRange(in DensityTerrainGraph terrain, int hx, int hz, int h, ref DensityChunkBuffers b){
            int perBlock = DensityLayout.BlockHeight / terrain.CellHeight;
            int topBlock = math.min(Blocks - 1, (int)math.floor(terrain.SlideEnd / DensityLayout.BlockHeight));
            int minLow = int.MaxValue, maxHigh = int.MinValue;
            for (int dz = 0; dz <= 1; dz++)
            for (int dx = 0; dx <= 1; dx++){
                int l = (DensityLayout.ChunkLatticeOffset + hz + dz) * DensityLayout.LatticeSize + DensityLayout.ChunkLatticeOffset + hx + dx;
                int2 own = DensityPasses.OwnRange(terrain, ref b, l);
                minLow = math.min(minLow, own.x);
                maxHigh = math.max(maxHigh, own.y);
            }

            b.HaloFirst[h] = math.max(0, DensityPasses.CeilDiv(minLow - perBlock, perBlock));
            b.HaloLast[h] = math.min(topBlock, DensityPasses.FloorDiv(maxHigh, perBlock));
        }

        /// <summary>
        ///     The terrain class of open block <paramref name="k" /> of halo cell column (hx, hz) into <paramref name="mask" />
        ///     (bit set: terrain), with the corner program, the sign test and the interpolation of
        ///     <see cref="DensityPasses" />' Classify, so it equals the owning chunk's class bit for bit.
        /// </summary>
        private static void HaloBlock<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int hx, int hz, int k,
            ulong* mask, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int stride = DensityLayout.MaxLayers;
            const int size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.ChunkLatticeOffset;
            int h = terrain.CellHeight;
            int perBlock = DensityLayout.BlockHeight / h;
            int j0 = k * perBlock, n = perBlock + 1;
            GraphProgram program = code.Programs[terrain.CornerProgram];
            int markerRegister = -1;
            for (int o = 0; o < program.OutputCount; o++){
                GraphSlot s = code.Slots[program.OutputStart + o];
                if (s.Slot == terrain.Marker) markerRegister = s.Register;
            }

            float* registers = b.Registers;
            for (int c = 0; c < 4; c++){
                int cx = hx + (c & 1), cz = hz + (c >> 1);
                int l = (offset + cz) * size + offset + cx;
                int padded = (n + 3) & ~3;
                for (int i = 0; i < padded; i++){
                    registers[i] = chunk.x + 4 * cx;
                    registers[GraphLimits.MaxLanes + i] = (j0 + math.min(i, n - 1)) * h;
                    registers[2 * GraphLimits.MaxLanes + i] = chunk.y + 4 * cz;
                }

                for (int i = 0; i < program.InputCount; i++){
                    GraphSlot s = code.Slots[program.InputStart + i];
                    float v = b.Lattice[s.Slot * size * size + l];
                    float* row = registers + s.Register * GraphLimits.MaxLanes;
                    for (int q = 0; q < padded; q++) row[q] = v;
                }

                programs.Run(terrain.CornerProgram, code, registers, b.Scratch, n, seed, ref counters.Graph);
                float* from = registers + markerRegister * GraphLimits.MaxLanes;
                float* to = b.HaloCorners + c * stride + j0;
                for (int i = 0; i < n; i++) to[i] = from[i];
                counters.Graph.Corners += n;
                counters.Caves.HaloCorners += n;
            }

            counters.Caves.HaloBlocks++;
            float* c00 = b.HaloCorners, c10 = c00 + stride, c01 = c00 + 2 * stride, c11 = c00 + 3 * stride;
            bool anySolid = false, anyAir = false;
            for (int j = j0; j <= j0 + perBlock; j++){
                bool4 above = new float4(c00[j], c10[j], c01[j], c11[j]) > 0f;
                anySolid |= math.any(above);
                anyAir |= !math.all(above);
            }

            if (!anyAir || !anySolid){
                ulong all = anyAir ? 0ul : ~0ul;
                mask[0] = all;
                mask[1] = all;
                return;
            }

            int baseY = k * DensityLayout.BlockHeight;
            if (h == 4) GraphInterpolation.Trilinear(c00, c10, c01, c11, 4, baseY, b.Block);
            else GraphInterpolation.Trilinear(c00, c10, c01, c11, 8, baseY, b.Block);
            ulong m0 = 0, m1 = 0;
            for (int lane = 0; lane < 64; lane++){
                if (b.Block[lane] > 0f) m0 |= 1ul << lane;
                if (b.Block[64 + lane] > 0f) m1 |= 1ul << lane;
            }

            mask[0] = m0;
            mask[1] = m1;
        }

        /// <summary>The substance at (x, y, z), chunk-relative, x and z in −4 … 35: from its block's masks, computed on first use.</summary>
        private static byte Sub(int x, int y, int z, ref Context ctx, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            ulong* m = Masks(x >> 2, y >> 3, z >> 2, ref ctx, ref b, ref counters);
            int lane = (y & 7) * 16 + (z & 3) * 4 + (x & 3);
            int w = lane >> 6;
            ulong bit = 1ul << (lane & 63);
            if ((m[2 + w] & bit) != 0) return Barrier;
            return (m[w] & bit) != 0 ? Lava : Air;
        }

        /// <summary>The masks of block (bx, by, bz) (bx and bz in −1 … 8), computed on first use.</summary>
        private static ulong* Masks(int bx, int by, int bz, ref Context ctx, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            int r = ((bz + 1) * RegionXZ + bx + 1) * Blocks + by;
            ulong* m = b.AquiferMasks + r * MaskWords;
            if (b.AquiferBlockDone[r] == 0){
                Block(bx, by, bz, ctx.Chunk, ctx.Seed, m, ref b, ref counters);
                b.AquiferBlockDone[r] = 1;
            }

            return m;
        }

        /// <summary>
        ///     The substance of every lane of block (bx, by, bz) (chunk-relative, bx and bz in −1 … 8) into
        ///     <paramref name="m" />: lava and barrier lanes. A pure function of the block's world position and the
        ///     lattice. The layers in the band under the surface stay dry.
        /// </summary>
        public static void Block(int bx, int by, int bz, int2 chunk, uint seed, ulong* m, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters){
            counters.Caves.AquiferMaskBlocks++;
            int x0 = 4 * bx, y0 = 8 * by, z0 = 4 * bz;
            int cap = b.AquiferCaps[(bz + 1) * RegionXZ + bx + 1];
            if (y0 >= cap){
                for (int w = 0; w < MaskWords; w++) m[w] = 0;
                return;
            }

            int ii0 = WindowFrom(bx), kk0 = WindowFrom(bz), jj0 = FloorDiv(y0, CellY);
            int* cells = stackalloc int[Window];
            int n = 0;
            for (int dj = 0; dj < 4; dj++)
            for (int dk = 0; dk < 2; dk++)
            for (int di = 0; di < 2; di++)
                cells[n++] = ((jj0 + dj) * TableXZ + kk0 + dk) * TableXZ + ii0 + di;

            for (int w = 0; w < MaskWords; w++) m[w] = 0;

            // A cell's substance over the block's layers is a step: its kind on the layers below its level, air above.
            byte* kinds = stackalloc byte[Window];
            int* fills = stackalloc int[Window];
            bool uniform = true;
            for (int c = 0; c < Window; c++){
                int kind = b.AquiferCells[cells[c]].w;
                int fill = kind == 0 ? 0 : math.clamp(b.AquiferLevels[cells[c]] - y0, 0, 8);
                kinds[c] = fill == 0 ? Air : (byte)kind;
                fills[c] = fill;
                uniform &= kinds[c] == kinds[0] && fill == fills[0];
            }

            // Uniform: every window cell has the same substance at every y of the block, so no barrier and no search.
            if (uniform){
                counters.Caves.AquiferUniformBlocks++;
                for (int ly = 0; ly < fills[0]; ly++) FillLayer(m, ly, kinds[0]);
                DryBand(m, y0, cap);
                return;
            }

            byte* profile = stackalloc byte[Window * 8];
            for (int c = 0; c < Window; c++)
            for (int ly = 0; ly < 8; ly++)
                profile[c * 8 + ly] = ly < fills[c] ? kinds[c] : Air;

            // Candidates: a cell that some other cell beats everywhere in the block is never the nearest.
            // f_nm(p) = |p − c_m|² − |p − c_n|² = 2 p · (c_n − c_m) + |c_m|² − |c_n|², linear, so its extremes are at the corners.
            // The geometry is read at the warped p, which stays within WarpAmplitude of the block.
            int3 lo = new int3(x0, y0, z0) - WarpAmplitude, hi = new int3(x0 + 3, y0 + 7, z0 + 3) + WarpAmplitude;
            bool* candidate = stackalloc bool[Window];
            for (int c = 0; c < Window; c++){
                bool cand = true;
                int3 cc = b.AquiferCells[cells[c]].xyz;
                for (int o = 0; o < Window && cand; o++){
                    if (o == c) continue;
                    if (FRange(cc, b.AquiferCells[cells[o]].xyz, lo, hi).y < 0) cand = false;
                }

                candidate[c] = cand;
            }

            // A layer where every window cell has one substance needs no search and has no barrier.
            int mixed = 0;
            for (int ly = 0; ly < 8; ly++){
                bool same = true;
                for (int c = 1; c < Window; c++) same &= profile[c * 8 + ly] == profile[ly];
                if (same) FillLayer(m, ly, profile[ly]);
                else mixed |= 1 << ly;
            }

            // Per voxel of the mixed layers, at the warped position (in 1 / WarpUnit blocks).
            counters.Caves.AquiferVoxelBlocks++;
            WarpBox warp = WarpBox.Of(new int3(chunk.x + x0, y0, chunk.y + z0), seed);
            int3* centre = stackalloc int3[Window];
            for (int c = 0; c < Window; c++) centre[c] = b.AquiferCells[cells[c]].xyz;
            // Barrier widths per pair of window cells, on first use (0: not yet).
            byte* widths = stackalloc byte[Window * Window];
            UnsafeUtility.MemClear(widths, Window * Window);
            long* d2 = stackalloc long[Window];
            for (int lane = 0; lane < GraphLimits.MaxLanes; lane++){
                int ly = lane >> 4, lx = lane & 3, lz = (lane >> 2) & 3;
                if ((mixed & (1 << ly)) == 0) continue;
                int3 p = new(x0 + lx, y0 + ly, z0 + lz);
                int3 wp = warp.At(lx, ly, lz);
                int best = -1;
                long bestD = long.MaxValue;
                for (int c = 0; c < Window; c++){
                    if (!candidate[c]){
                        d2[c] = -1;
                        continue;
                    }

                    d2[c] = WarpedD2(centre[c] - p, wp);
                    if (d2[c] < bestD){
                        bestD = d2[c];
                        best = c;
                    }
                }

                byte s = profile[best * 8 + ly];
                bool barrier = false;
                for (int o = 0; o < Window && !barrier; o++){
                    if (profile[o * 8 + ly] == s) continue;
                    long f = (d2[o] >= 0 ? d2[o] : WarpedD2(centre[o] - p, wp)) - bestD;
                    byte* width = widths + best * Window + o;
                    if (*width == 0) *width = (byte)Width(ref b, cells[best], cells[o]);
                    barrier = IsBarrier(f, centre[o] - centre[best], *width);
                }

                int w = lane >> 6;
                ulong bit = 1ul << (lane & 63);
                if (barrier) m[2 + w] |= bit;
                else if (s == Lava) m[w] |= bit;
            }

            DryBand(m, y0, cap);
        }

        /// <summary>The layers of the block from y <paramref name="cap" /> up are dry: no lava, no barrier.</summary>
        private static void DryBand(ulong* m, int y0, int cap){
            for (int ly = math.max(0, cap - y0); ly < 8; ly++){
                int w = ly >> 2;
                ulong layer = 0xFFFFul << ((ly & 3) * 16);
                m[w] &= ~layer;
                m[2 + w] &= ~layer;
            }
        }

        /// <summary>Every lane of layer <paramref name="ly" /> as substance <paramref name="s" />.</summary>
        private static void FillLayer(ulong* m, int ly, byte s){
            if (s == Air) return;
            int w = ly >> 2;
            m[w] |= 0xFFFFul << ((ly & 3) * 16);
        }

        /// <summary>Min and max over the box lo…hi of f(p) = |p − co|² − |p − cn|².</summary>
        private static int2 FRange(int3 cn, int3 co, int3 lo, int3 hi){
            int3 g = 2 * (cn - co);
            int3 a = g * lo, c = g * hi;
            int k = math.dot(co, co) - math.dot(cn, cn);
            return new int2(math.csum(math.min(a, c)) + k, math.csum(math.max(a, c)) + k);
        }

        /// <summary>|c − p'|² in 1 / WarpUnit² blocks², with <paramref name="toCentre" /> = c − p and the warp <paramref name="warp" /> (1 / WarpUnit blocks): p' = p + warp.</summary>
        public static long WarpedD2(int3 toCentre, int3 warp){
            int3 d = toCentre * WarpUnit - warp;
            return (long)d.x * d.x + (long)d.y * d.y + (long)d.z * d.z;
        }

        /// <summary>
        ///     Whether the warped point lies within b / 4 of the bisector of two centres <paramref name="dc" /> apart:
        ///     4 f² ≤ |dc|² · b², f = <see cref="WarpedD2" /> of the other centre − that of the nearest.
        /// </summary>
        public static bool IsBarrier(long f, int3 dc, long width){
            const long unit2 = (long)WarpUnit * WarpUnit;
            return 4 * f * f <= (long)math.dot(dc, dc) * width * width * unit2 * unit2;
        }

        /// <summary>
        ///     The warp at the 8 corners of a 4 × 8 × 4 block, in 1 / <see cref="WarpUnit" /> blocks, and its trilinear
        ///     value at a voxel of the block. Corners are shared with the neighbour blocks, so the warp is
        ///     continuous.
        /// </summary>
        public struct WarpBox{
            public int3 C000, C100, C010, C110, C001, C101, C011, C111;

            /// <summary>The corners of the block whose lowest voxel is at world position <paramref name="o" />.</summary>
            public static WarpBox Of(int3 o, uint seed){
                return new WarpBox{
                    C000 = Corner(o, seed), C100 = Corner(o + new int3(4, 0, 0), seed),
                    C010 = Corner(o + new int3(0, 8, 0), seed), C110 = Corner(o + new int3(4, 8, 0), seed),
                    C001 = Corner(o + new int3(0, 0, 4), seed), C101 = Corner(o + new int3(4, 0, 4), seed),
                    C011 = Corner(o + new int3(0, 8, 4), seed), C111 = Corner(o + new int3(4, 8, 4), seed)
                };
            }

            /// <summary>The warp at voxel (lx, ly, lz) of the block, floored to 1 / <see cref="WarpUnit" /> blocks.</summary>
            public readonly int3 At(int lx, int ly, int lz){
                int ax = 4 - lx, ay = 8 - ly, az = 4 - lz;
                int3 sum = C000 * (ax * ay * az) + C100 * (lx * ay * az) + C010 * (ax * ly * az) + C110 * (lx * ly * az)
                           + C001 * (ax * ay * lz) + C101 * (lx * ay * lz) + C011 * (ax * ly * lz) + C111 * (lx * ly * lz);
                return sum >> 7;
            }
        }

        /// <summary>
        ///     The warp at a block corner (x, z multiples of 4, y of 8), in 1 / <see cref="WarpUnit" /> blocks: the bend
        ///     octave plus the wiggle octave.
        /// </summary>
        public static int3 Corner(int3 p, uint seed){
            return Octave(p, WarpSpacing, seed ^ 0x5F3759DFu, WarpBend, true) + Octave(p, WiggleSpacing, seed ^ 0x2545F491u, WarpWiggle, false);
        }

        /// <summary>
        ///     One octave of value noise on a lattice of <paramref name="spacing" /> (16 or 8): hashed values per axis,
        ///     either −255…255 or, when <paramref name="extreme" />, ±192…255 with a random sign so most places bend near
        ///     the full amount; smoothstep weights in 1 / 64; scaled to at most <paramref name="amplitude" /> blocks.
        /// </summary>
        private static int3 Octave(int3 p, int spacing, uint salt, int amplitude, bool extreme){
            int3 g = new(FloorDiv(p.x, spacing), FloorDiv(p.y, spacing), FloorDiv(p.z, spacing));
            int3 t = p - g * spacing;
            int sx = Smooth(t.x, spacing), sy = Smooth(t.y, spacing), sz = Smooth(t.z, spacing);
            int3 n = int3.zero;
            for (int c = 0; c < 8; c++){
                int dx = c & 1, dy = (c >> 1) & 1, dz = c >> 2;
                int w = (dx == 0 ? 64 - sx : sx) * (dy == 0 ? 64 - sy : sy) * (dz == 0 ? 64 - sz : sz);
                uint h = math.hash(new int4(g.x + dx, g.y + dy, g.z + dz, (int)salt));
                int3 v = new((int)(h & 255u), (int)((h >> 8) & 255u), (int)((h >> 16) & 255u));
                if (extreme){
                    int3 sign = new int3((int)((h >> 24) & 1u), (int)((h >> 25) & 1u), (int)((h >> 26) & 1u)) * 2 - 1;
                    v = sign * (192 + (v & 63));
                }
                else v = 2 * v - 255;

                n += v * w;
            }

            long scale = amplitude * WarpUnit;
            const long range = 255L * 64 * 64 * 64;
            return new int3(FloorDiv(n.x * scale, range), FloorDiv(n.y * scale, range), FloorDiv(n.z * scale, range));
        }

        /// <summary>Smoothstep 3t² − 2t³ in 1 / 64 at t = <paramref name="offset" /> / <paramref name="spacing" />, offset a multiple of 4.</summary>
        private static int Smooth(int offset, int spacing){
            if (spacing == WiggleSpacing) return offset == 0 ? 0 : 32;
            return (offset >> 2) switch{ 0 => 0, 1 => 10, 2 => 32, _ => 54 };
        }

        private static int FloorDiv(long a, long b){
            long q = a / b;
            return (int)(q * b > a ? q - 1 : q);
        }

        /// <summary>The barrier width b between cells a and c (symmetric): base + scale · their mean barrier noise, clamped.</summary>
        private static int Width(ref DensityChunkBuffers b, int a, int c){
            float noise = 0.5f * (b.AquiferBarrierNoise[a] + b.AquiferBarrierNoise[c]);
            return math.clamp((int)math.round(BarrierBase + BarrierScale * noise), BarrierMin, BarrierMax);
        }

        /// <summary>
        ///     The table's cells of layers <paramref name="jjLo" /> … <paramref name="jjHi" />: the hashed centre
        ///     (chunk-relative), the kind (<see cref="Air" /> dry or <see cref="Lava" />), the level and the barrier noise (§10.8).
        /// </summary>
        private static void Cells(in DensityTerrainGraph terrain, in CaveConfig caves, uint seed, int2 chunk, int jjLo, int jjHi,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            const int size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.ChunkLatticeOffset;
            float* surface = b.Lattice + terrain.PreliminarySurface * size * size;
            float* flood = b.Lattice + terrain.Aquifer.Floodedness * size * size;
            float* spread = b.Lattice + terrain.Aquifer.Spread * size * size;
            float* lava = b.Lattice + terrain.Aquifer.Lava * size * size;
            float* barrier = b.Lattice + terrain.Aquifer.Barrier * size * size;
            int i0 = (chunk.x >> 4) - 1, k0 = (chunk.y >> 4) - 1;
            for (int jj = jjLo; jj <= jjHi; jj++)
            for (int kk = 0; kk < TableXZ; kk++)
            for (int ii = 0; ii < TableXZ; ii++){
                int j = MinJ + jj;
                uint h = math.hash(new int4(i0 + ii, j, k0 + kk, (int)seed));
                int x = CellXZ * (ii - 1) + 4 * (1 + (int)(h % 3u));
                int z = CellXZ * (kk - 1) + 4 * (1 + (int)(h / 3u % 3u));
                int y = CellY * j + 2 + (int)(h / 9u % 8u);
                int l = (offset + z / 4) * size + offset + x / 4;
                float s0 = surface[l];
                float4 s = new(surface[l - 4], surface[l + 4], surface[l - 4 * size], surface[l + 4 * size]);
                int kind = 0, level = 0;
                if (y <= s0 - DryDepth && flood[l] > caves.AquiferFloodThreshold){
                    float lowest = math.min(s0, math.cmin(s));
                    level = LevelStep * FloorDiv(y, LevelStep) + LevelOffset + (int)math.round(spread[l] * (SpreadRange / LevelSnap)) * LevelSnap;
                    level = math.min(level, (int)math.floor(lowest) - math.max(caves.AquiferSurfaceDepth, 4));
                    // A flooded cell holds lava or stays dry: the aquifer holds no water (§10.17).
                    if (IsLava(caves, level, lava[l])) kind = Lava;
                    else level = 0;
                }

                int c = (jj * TableXZ + kk) * TableXZ + ii;
                b.AquiferCells[c] = new int4(x, y, z, kind);
                b.AquiferLevels[c] = level;
                b.AquiferBarrierNoise[c] = barrier[l];
            }

            // The band under the surface per block column of the region: from the lowest corner of the block's lattice square.
            for (int bz = -1; bz <= DensityLayout.CellColumns; bz++)
            for (int bx = -1; bx <= DensityLayout.CellColumns; bx++){
                int cap = int.MaxValue;
                if (caves.AquiferSurfaceDepth > 0){
                    int l = (offset + bz) * size + offset + bx;
                    float lowest = math.min(math.min(surface[l], surface[l + 1]), math.min(surface[l + size], surface[l + size + 1]));
                    if (!math.isnan(lowest)) cap = (int)math.floor(lowest) - caves.AquiferSurfaceDepth;
                }

                b.AquiferCaps[(bz + 1) * RegionXZ + bx + 1] = cap;
            }
        }

        /// <summary>
        ///     A flooded cell holds lava when its level lies below <see cref="CaveConfig.AquiferWaterMinLevel" /> (no water
        ///     aquifers down there), or at most <see cref="CaveConfig.AquiferLavaMaxLevel" /> with |lava noise| above
        ///     the threshold.
        /// </summary>
        public static bool IsLava(in CaveConfig caves, int level, float lavaNoise){
            return level < caves.AquiferWaterMinLevel || level <= caves.AquiferLavaMaxLevel && math.abs(lavaNoise) > caves.AquiferLavaThreshold;
        }

        private static int FloorDiv(int a, int b){
            int q = a / b;
            return q * b > a ? q - 1 : q;
        }
    }
}
