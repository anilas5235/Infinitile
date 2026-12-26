using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Unity.Burst.Intrinsics.X86;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     The cave dressing (WorldGen v2 §10.19, DEC-577, DEC-578, DEC-581, AD-114…116): the rock swaps of P6b and the floor,
    ///     ceiling and wall rows of P6f, by the cave biome of each voxel (<see cref="CaveBiomes" />).
    ///     <list type="bullet">
    ///         <item>
    ///             "Carved air" is the raw carve (<see cref="DensityChunkBuffers.RawCarved" />): the carvers' space before the
    ///             skin, the seal and the pools, so the skin's cave-facing faces stay bare.
    ///         </item>
    ///         <item>
    ///             A floor voxel is rock with carved air 1…3 blocks above it and rock between; a ceiling the same downwards.
    ///             Both read their own column only. A wall voxel is rock beside carved air in the chunk (depth 1): a vertical
    ///             face flush with a chunk seam keeps its rock, because the carve across the seam is not known here (the
    ///             fallback of §10.19; the edge ring costs more than its 0.05 ms).
    ///         </item>
    ///         <item>
    ///             Only rock hosts change (<see cref="CaveConfig.DressHost" />): never soil, sand, snow, a surface top or a
    ///             stamp voxel. An ore stays too, but where a row would put a pale rock (<see cref="CaveConfig.LimeRock" />) over it, it takes its
    ///             limestone version. The work stays in the cell columns the cut visited and the ones beside them.
    ///         </item>
    ///         <item>
    ///             The open surface stays: nothing at or over a column's top terrain voxel, no floor whose air is open to the sky
    ///             (a canyon's or a crater's floor), no swap within <see cref="SwapCover" /> of the top. The volcanoes' cone rock
    ///             comes after the dressing and takes it back inside a cone, pipe, plug or dyke.
    ///         </item>
    ///         <item>
    ///             The swaps put lenses of a flattened value noise into the rock hosts of their biome's volume, in the same
    ///             cell columns; ores come after them and keep out of the voxels that are no longer hosts.
    ///         </item>
    ///         <item>
    ///             A row near lava (<see cref="CaveDressDef.NearLava" />, the glowing margins) applies only within that many
    ///             blocks of an open lava surface of the chunk and at most <see cref="MaxLavaRise" /> over it and none below it, counted through the air, so
    ///             lava behind the rock does not light a wall. Its patches come from a finer noise of their own that knows no distance, so the
    ///             rocks mix instead of lying in shells. A shore whose lava lies only across a seam keeps its other rows,
    ///             because that lava is not known here. The caves' lava ends at <see cref="CaveConfig.LavaLevel" /> or the
    ///             aquifers' highest lava (<see cref="CaveConfig.AquiferLavaMaxLevel" />), so these rows cost nothing over it.
    ///         </item>
    ///     </list>
    ///     Every input is a pure function of the position or lies in the voxel's own chunk, so the result does not depend
    ///     on which chunk computes a seam's neighbour.
    /// </summary>
    public static unsafe class CaveDressing{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Words = DensityChunkBuffers.CarveFlipWords;
        private const int CellColumns = DensityLayout.CellColumns;

        /// <summary>Most volcanoes whose vent a chunk reads.</summary>
        private const int MaxVents = 8;

        /// <summary>The most dress rows the pass reads; the settings reject more.</summary>
        internal const int MaxRows = 96;

        /// <summary>The most swap rows the pass reads, one bit each in a word; the settings reject more.</summary>
        internal const int MaxSwapRows = 64;

        /// <summary>The farthest a row near lava reaches (<see cref="CaveDressRow.NearLava" />).</summary>
        internal const int MaxLavaReach = 6;

        /// <summary>How far over a lava surface a row near lava still holds.</summary>
        internal const int MaxLavaRise = 3;

        /// <summary>The lattice cell of the noise that mixes the rocks beside lava, and how far a voxel's roll moves it (half of this either way).</summary>
        private const int LavaMixCell = 4;

        private const float LavaFray = .6f;

        /// <summary>The swaps keep this many voxels under their column's top terrain voxel: a lens never shows at the open surface.</summary>
        public const int SwapCover = 4;

        /// <summary>How far the patch noise's edges fray: a voxel's roll moves it by up to half of this.</summary>
        public const float Fray = .08f;

        /// <summary>The column's top terrain voxel at or under <paramref name="from" />, −1 without one.</summary>
        internal static int ColumnTop(ref DensityChunkBuffers b, int c, int from){
            byte* solid = b.Solid + c * H;
            int y = math.min(from, H - 1);
            for (; y >= 0 && (y & 7) != 7; y--)
                if (solid[y] == 1)
                    return y;
            for (; y >= 0; y -= 8){
                // A byte of the difference is 0 where the class is terrain; the classes stay under 128, so no borrow hides one.
                ulong d = *(ulong*)(solid + y - 7) ^ 0x0101010101010101UL;
                ulong hit = ~(d + 0x7F7F7F7F7F7F7F7FUL) & 0x8080808080808080UL;
                if (hit != 0) return y - 7 + ((63 - math.lzcnt(hit)) >> 3);
            }

            return -1;
        }

        /// <summary>The cave biome of world voxel <paramref name="p" /> from the chunk's padded store (with its ring).</summary>
        public static CaveBiome BiomeAt(int2 chunk, int3 local, uint seed, ref DensityChunkBuffers b){
            int3 p = new(chunk.x + local.x, local.y, chunk.y + local.z);
            int3 cell = CaveBiomes.CellOf(p, seed);
            return (CaveBiome)b.CaveBiomes[CaveBiomes.PaddedIndex(cell.x - (chunk.x >> 3), cell.y, cell.z - (chunk.y >> 3))];
        }

        /// <summary>Whether any cell of the padded store is not stone.</summary>
        internal static bool AnyBiome(byte* cells){
            ulong* words = (ulong*)cells;
            for (int i = 0; i < CaveBiomes.PaddedCells / 8; i++)
                if (words[i] != 0)
                    return true;
            return false;
        }

        /// <summary>
        ///     Per chunk cell: its biome + 1 where the cell and its 26 neighbours share it (a voxel there reads it whatever its
        ///     jitter), 0 elsewhere.
        /// </summary>
        internal static void Uniform(byte* cells, byte* uniform){
            const int height = CaveBiomes.CellsY, alongX = CaveBiomes.PaddedXZ * height;
            // Per cell of a column whether one of the eight cells beside it at its height differs.
            byte* mixed = stackalloc byte[height];
            for (int x = 0; x < CaveBiomes.CellsXZ; x++)
            for (int z = 0; z < CaveBiomes.CellsXZ; z++){
                byte* own = cells + CaveBiomes.PaddedIndex(x, 0, z), into = uniform + CaveBiomes.Index(x, 0, z);
                for (int y = 0; y < height; y++){
                    int o = own[y];
                    mixed[y] = (byte)((own[y - height] ^ o) | (own[y + height] ^ o) | (own[y - alongX] ^ o) | (own[y + alongX] ^ o) |
                                      (own[y - alongX - height] ^ o) | (own[y - alongX + height] ^ o) | (own[y + alongX - height] ^ o) | (own[y + alongX + height] ^ o));
                }

                for (int y = 0; y < height; y++){
                    int below = math.max(0, y - 1), above = math.min(height - 1, y + 1);
                    bool same = (mixed[below] | mixed[y] | mixed[above] | (own[below] ^ own[y]) | (own[above] ^ own[y])) == 0;
                    into[y] = same ? (byte)(own[y] + 1) : (byte)0;
                }
            }
        }

        /// <summary>
        ///     The biome of a voxel, by the uniform cells or the jittered lookup. The walks go cell column by cell column
        ///     (4 × 4), so the jitter boxes of the current one are kept (<see cref="Next" />).
        /// </summary>
        internal struct BiomeReader{
            public const int BoxCount = H / 8;

            public byte* Cells, UniformCells;
            public AquiferPass.WarpBox* Boxes;
            public int2 Chunk;
            public uint Seed;
            public ulong Known;
            public bool Any;

            /// <summary>The walk enters the next cell column.</summary>
            public void Next(){
                Known = 0;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public CaveBiome At(int x, int y, int z){
                if (!Any) return CaveBiome.Stone;
                byte u = UniformCells[CaveBiomes.Index(x >> 3, math.min(y >> 3, CaveBiomes.CellsY - 1), z >> 3)];
                return u != 0 ? (CaveBiome)(u - 1) : Jittered(x, y, z);
            }

            public CaveBiome Jittered(int x, int y, int z){
                int3 p = new(Chunk.x + x, y, Chunk.y + z);
                int box = y >> 3;
                if ((Known >> box & 1UL) == 0){
                    Known |= 1UL << box;
                    Boxes[box] = CaveBiomes.JitterBox(p, Seed);
                }

                int3 cell = CaveBiomes.CellOf(p, Boxes[box]);
                return (CaveBiome)Cells[CaveBiomes.PaddedIndex(cell.x - (Chunk.x >> 3), cell.y, cell.z - (Chunk.y >> 3))];
            }
        }

        /// <summary>
        ///     The corner values (−1…1) of a value noise on a lattice of <see cref="Cell" /> × <see cref="CellY" /> ×
        ///     <see cref="Cell" /> blocks round a chunk, each hashed the first time it is read; between them the noise runs by
        ///     <see cref="Smooth(int,int)" />. Free with <see cref="Dispose" />.
        /// </summary>
        internal struct Lattice{
            public int Cell, CellY;
            private int _firstX, _firstZ, _countZ, _countY;
            private uint _seed, _salt;
            private float* _corners;
            // Smooth of the first offsets in a lattice cell, sideways and up; a larger cell computes the rest.
            private float* _smooth, _smoothY;
            private const int Weights = 64;

            /// <summary>For the chunk at <paramref name="origin" /> and heights 0 … H − 1.</summary>
            public static Lattice Of(int cell, int cellY, uint seed, uint salt, int2 origin){
                Lattice n = new(){
                    Cell = cell, CellY = cellY, _seed = seed, _salt = salt, _firstX = DensityPasses.FloorDiv(origin.x, cell), _firstZ = DensityPasses.FloorDiv(origin.y, cell)
                };
                int countX = DensityPasses.FloorDiv(origin.x + N - 1, cell) - n._firstX + 2;
                n._countZ = DensityPasses.FloorDiv(origin.y + N - 1, cell) - n._firstZ + 2;
                n._countY = (H - 1) / cellY + 2;
                long bytes = (long)countX * n._countZ * n._countY * sizeof(float);
                n._corners = (float*)UnsafeUtility.Malloc(bytes + 2 * Weights * sizeof(float), 16, Allocator.Temp);
                UnsafeUtility.MemSet(n._corners, 0xFF, bytes); // NaN: not hashed yet
                n._smooth = n._corners + (long)countX * n._countZ * n._countY;
                n._smoothY = n._smooth + Weights;
                for (int i = 0; i < math.min(cell, Weights); i++) n._smooth[i] = Smooth(i, cell);
                for (int i = 0; i < math.min(cellY, Weights); i++) n._smoothY[i] = Smooth(i, cellY);
                return n;
            }

            public void Dispose(){
                UnsafeUtility.Free(_corners, Allocator.Temp);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly float Corner(int x, int y, int z){
                float* at = _corners + ((x - _firstX) * _countZ + z - _firstZ) * _countY + y;
                if (math.isnan(*at)) *at = Hash.Hash01(x, y, z, _seed, _salt) * 2f - 1f;
                return *at;
            }

            /// <summary>How far block <paramref name="offset" /> of a lattice cell lies between its corners sideways, smoothstep.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly float Along(int offset){
                return offset < Weights ? _smooth[offset] : Smooth(offset, Cell);
            }

            /// <summary>The same upwards.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly float Up(int offset){
                return offset < Weights ? _smoothY[offset] : Smooth(offset, CellY);
            }

            private static float Smooth(int offset, int size){
                float t = (offset + .5f) / size;
                return t * t * (3f - 2f * t);
            }
        }

        /// <summary>
        ///     The noise of a <see cref="Lattice" /> for a walk column by column: a column keeps what does not change along the
        ///     height of one lattice cell.
        /// </summary>
        internal struct ColumnNoise{
            public Lattice Lattice;
            private int _x, _z, _kx, _kz, _start, _end;
            private bool _placed;
            private float _tx, _tz, _x00, _x10, _x01, _x11;

            /// <summary>The walk goes on in the column at world (<paramref name="x" />, <paramref name="z" />).</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Column(int x, int z){
                _x = x;
                _z = z;
                _placed = false;
                _start = int.MaxValue;
                _end = int.MinValue;
            }

            private void Load(int y){
                if (!_placed){
                    _kx = DensityPasses.FloorDiv(_x, Lattice.Cell);
                    _kz = DensityPasses.FloorDiv(_z, Lattice.Cell);
                    _tx = Lattice.Along(_x - _kx * Lattice.Cell);
                    _tz = Lattice.Along(_z - _kz * Lattice.Cell);
                    _placed = true;
                }

                int k = y / Lattice.CellY;
                _start = k * Lattice.CellY;
                _end = _start + Lattice.CellY;
                _x00 = math.lerp(Lattice.Corner(_kx, k, _kz), Lattice.Corner(_kx + 1, k, _kz), _tx);
                _x10 = math.lerp(Lattice.Corner(_kx, k + 1, _kz), Lattice.Corner(_kx + 1, k + 1, _kz), _tx);
                _x01 = math.lerp(Lattice.Corner(_kx, k, _kz + 1), Lattice.Corner(_kx + 1, k, _kz + 1), _tx);
                _x11 = math.lerp(Lattice.Corner(_kx, k + 1, _kz + 1), Lattice.Corner(_kx + 1, k + 1, _kz + 1), _tx);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float At(int y){
                if (y < _start || y >= _end) Load(y);
                float ty = Lattice.Up(y - _start);
                return math.lerp(math.lerp(_x00, _x10, ty), math.lerp(_x01, _x11, ty), _tz);
            }
        }

        /// <summary>The vents (active and dormant volcanoes) the chunk lists: centre and reach squared.</summary>
        private static int Vents(in CaveConfig caves, ref DensityChunkBuffers b, float3* vents){
            int count = 0;
            if (caves.VentReach <= 0f) return 0;
            for (int i = 0; i < b.FeatureCount && count < MaxVents; i++){
                Feature f = b.Features[i];
                if (f.IsMember || f.ShapeRadius <= 0 || b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Volcano || !VolcanoUnderground.HasChamber(f)) continue;
                float reach = caves.VentReach * f.ShapeRadius;
                vents[count++] = new float3(f.Centre.x + .5f, f.Centre.y + .5f, reach * reach);
            }

            return count;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool NearVent(float3* vents, int count, float x, float z){
            for (int i = 0; i < count; i++){
                float dx = x - vents[i].x, dz = z - vents[i].y;
                if (dx * dx + dz * dz <= vents[i].z) return true;
            }

            return false;
        }

        /// <summary>
        ///     The cell columns the dressing works in: the ones the cut visited (1) and the ones beside them in the chunk (2).
        ///     False when none was visited.
        /// </summary>
        internal static bool Columns(ref DensityChunkBuffers b, byte* work){
            bool any = false;
            for (int i = 0; i < CellColumns * CellColumns; i++){
                work[i] = b.CutCells[i] != 0 ? (byte)1 : (byte)0;
                any |= work[i] != 0;
            }

            if (!any) return false;
            for (int cz = 0; cz < CellColumns; cz++)
            for (int cx = 0; cx < CellColumns; cx++){
                int i = cz * CellColumns + cx;
                if (work[i] != 0) continue;
                if ((cx > 0 && b.CutCells[i - 1] != 0) || (cx < CellColumns - 1 && b.CutCells[i + 1] != 0) ||
                    (cz > 0 && b.CutCells[i - CellColumns] != 0) || (cz < CellColumns - 1 && b.CutCells[i + CellColumns] != 0))
                    work[i] = 2;
            }

            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte WorkAt(byte* work, int x, int z){
            return work[(z >> 2) * CellColumns + (x >> 2)];
        }

        /// <summary>The voxels of <paramref name="carved" /> in word <paramref name="w" /> of a column that are rock in the finished cave.</summary>
        private static ulong Sealed(byte* solid, ulong carved, int w){
            ulong rock = 0;
            for (ulong left = carved; left != 0; left &= left - 1){
                int bit = math.tzcnt(left);
                if (solid[w * 64 + bit] == 1) rock |= 1UL << bit;
            }

            return rock;
        }

        /// <summary>
        ///     The raw carve of column <paramref name="c" /> as bits (<see cref="DensityChunkBuffers.DressMasks" />), the
        ///     <paramref name="words" /> lowest words; the rest 0. A class of 2 or more has bit 1 or 2 set.
        /// </summary>
        private static void Mask(ref DensityChunkBuffers b, int c, int words){
            byte* s = b.Solid + c * H;
            ulong* m = b.DressMasks + c * Words;
            for (int w = 0; w < Words; w++){
                if (w >= words){
                    m[w] = 0;
                    continue;
                }

                ulong bits = 0;
                if (Sse2.IsSse2Supported){
                    Unity.Burst.Intrinsics.v128 one = Sse2.set1_epi8(1);
                    for (int k = 0; k < 4; k++)
                        bits |= (ulong)(uint)Sse2.movemask_epi8(Sse2.cmpgt_epi8(Sse2.loadu_si128(s + w * 64 + k * 16), one)) << (k * 16);
                }
                else
                    for (int k = 0; k < 8; k++){
                        ulong v = *(ulong*)(s + w * 64 + k * 8);
                        ulong t = (v | (v >> 1)) & 0x0202020202020202UL;
                        bits |= (((t >> 1) * 0x0102040810204080UL) >> 56) << (k * 8);
                    }

                if (b.CarveFlipAny != 0) bits ^= b.CarveFlip[c * Words + w];
                m[w] = bits;
            }
        }

        // ------------------------------------------------------------------------------------------------------------
        // P6b: the rock swaps
        // ------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     P6b's rock swaps (DEC-578): in the cell columns the dressing works in, a rock host whose cave biome has swap rows
        ///     becomes the voxel of the first row whose lens holds, up to <paramref name="topY" />.
        /// </summary>
        internal static void Swap(NativeArray<ushort> voxels, in WorldGenConfig worldGen, int2 origin, ref DensityChunkBuffers b, int topY,
            ref CaveWorkCounters counters){
            CaveConfig caves = worldGen.Caves;
            if (!caves.Dressing || caves.SwapRows.Length == 0 || !AnyBiome(b.CaveBiomes)) return;
            byte* work = stackalloc byte[CellColumns * CellColumns];
            if (!Columns(ref b, work)) return;
            byte* uniform = stackalloc byte[CaveBiomes.Cells];
            Uniform(b.CaveBiomes, uniform);
            int swaps = math.min(caves.SwapRows.Length, MaxSwapRows);
            CaveSwapDef* rows = (CaveSwapDef*)caves.SwapRows.GetUnsafeReadOnlyPtr();
            // The rows of each biome as bits, in the order of the settings.
            ulong* rowsOf = stackalloc ulong[CaveBiomes.Count];
            for (int k = 0; k < CaveBiomes.Count; k++) rowsOf[k] = 0;
            Lattice* lens = stackalloc Lattice[swaps];
            for (int r = 0; r < swaps; r++){
                if (rows[r].Biome < CaveBiomes.Count) rowsOf[rows[r].Biome] |= 1UL << r;
                lens[r] = Lattice.Of(rows[r].Cell, rows[r].CellY, worldGen.Seed, rows[r].Salt, origin);
            }

            // The rows a biome cell may need: its biome's, or in a mixed cell those of every biome a voxel there may read.
            int top = math.min(topY, CaveBiomes.CellsY * CaveBiomes.Cell - 1);
            ulong* rowsAt = stackalloc ulong[CaveBiomes.Cells];
            for (int x = 0; x < CaveBiomes.CellsXZ; x++)
            for (int z = 0; z < CaveBiomes.CellsXZ; z++)
            for (int y = 0; y * CaveBiomes.Cell <= top; y++){
                int i = CaveBiomes.Index(x, y, z);
                rowsAt[i] = uniform[i] != 0 ? rowsOf[uniform[i] - 1] : RowsNear(b.CaveBiomes, x, y, z, rowsOf);
            }

            float3* vents = stackalloc float3[MaxVents];
            int ventCount = Vents(caves, ref b, vents);
            AquiferPass.WarpBox* boxes = stackalloc AquiferPass.WarpBox[BiomeReader.BoxCount];
            BiomeReader reader = new(){ Cells = b.CaveBiomes, UniformCells = uniform, Boxes = boxes, Chunk = origin, Seed = worldGen.Seed, Any = true };
            ushort* v = (ushort*)voxels.GetUnsafePtr();
            byte* host = (byte*)caves.DressHost.GetUnsafeReadOnlyPtr();
            int hosts = caves.DressHost.Length;
            // Per layer of a biome cell the 4 × 4 columns as bits (x · 4 + z).
            uint* open = stackalloc uint[CaveBiomes.Cell], hits = stackalloc uint[CaveBiomes.Cell];
            int* under = stackalloc int[16];
            for (int cx = 0; cx < CellColumns; cx++)
            for (int cz = 0; cz < CellColumns; cz++){
                if (work[cz * CellColumns + cx] == 0) continue;
                int column = CaveBiomes.Index(cx >> 1, 0, cz >> 1), x0 = cx * 4, z0 = cz * 4, highest = -1;
                uint vent = 0;
                for (int i = 0; i < 16; i++){
                    int x = x0 + (i >> 2), z = z0 + (i & 3);
                    under[i] = math.min(top, ColumnTop(ref b, x * N + z, topY) - SwapCover);
                    highest = math.max(highest, under[i]);
                    if (ventCount > 0 && NearVent(vents, ventCount, origin.x + x + .5f, origin.y + z + .5f)) vent |= 1u << i;
                }

                reader.Next();
                for (int cy = 0; cy * CaveBiomes.Cell <= highest; cy++){
                    ulong here = rowsAt[column + cy];
                    if (here == 0) continue;
                    bool mixed = uniform[column + cy] == 0;
                    int first = cy * CaveBiomes.Cell, layers = math.min(CaveBiomes.Cell, highest - first + 1);
                    // The voxels no row has taken yet, under their column's cover.
                    for (int y = 0; y < layers; y++){
                        uint o = 0;
                        for (int i = 0; i < 16; i++) o |= under[i] >= first + y ? 1u << i : 0u;
                        open[y] = o;
                    }

                    for (; here != 0; here &= here - 1){
                        int r = math.tzcnt(here);
                        CaveSwapDef row = rows[r];
                        uint columns = row.NearVent != 0 ? vent : 0xFFFFu;
                        if (columns == 0 || !Hits(lens[r], origin.x + x0, origin.y + z0, first, layers, row.Threshold, hits)) continue;
                        for (int y = 0; y < layers; y++)
                            for (uint left = hits[y] & open[y] & columns; left != 0; left &= left - 1){
                                int i = math.tzcnt(left), x = x0 + (i >> 2), z = z0 + (i & 3);
                                ushort* at = v + (x * N + z) * H + first + y;
                                if (*at >= hosts || host[*at] == 0){
                                    open[y] &= ~(1u << i);
                                    continue;
                                }

                                if (mixed && (byte)reader.Jittered(x, first + y, z) != row.Biome) continue;
                                *at = row.Voxel;
                                open[y] &= ~(1u << i);
                                counters.SwapVoxels++;
                            }
                    }
                }
            }

            for (int r = 0; r < swaps; r++) lens[r].Dispose();
        }

        /// <summary>More than the rounding of the noise: a box of voxels this far off the threshold is on one side of it as a whole.</summary>
        private const float Rounding = 1e-5f;

        /// <summary>
        ///     Where a lens (its noise over <paramref name="threshold" />) holds in the 4 × 4 columns from world
        ///     (<paramref name="wx" />, <paramref name="wz" />) over <paramref name="layers" /> layers from <paramref name="first" />:
        ///     the columns as bits (x · 4 + z) per layer. False where it holds nowhere. Between the corners of a lattice cell the
        ///     noise is largest and smallest at the corners of a box, so most boxes are decided by theirs.
        /// </summary>
        private static bool Hits(in Lattice n, int wx, int wz, int first, int layers, float threshold, uint* hits){
            for (int y = 0; y < layers; y++) hits[y] = 0;
            bool any = false;
            int end = first + layers;
            float* tx = stackalloc float[4], ty = stackalloc float[CaveBiomes.Cell];
            for (int xa = 0; xa < 4;){
                int kx = DensityPasses.FloorDiv(wx + xa, n.Cell), xb = math.min(4, (kx + 1) * n.Cell - wx);
                for (int x = xa; x < xb; x++) tx[x] = n.Along(wx + x - kx * n.Cell);
                for (int za = 0; za < 4;){
                    int kz = DensityPasses.FloorDiv(wz + za, n.Cell), zb = math.min(4, (kz + 1) * n.Cell - wz);
                    float4 tz = default;
                    for (int z = za; z < zb; z++) tz[z] = n.Along(wz + z - kz * n.Cell);
                    uint line = (1u << zb) - (1u << za), box = 0;
                    for (int x = xa; x < xb; x++) box |= line << (x * 4);
                    float4 px = new(tx[xa], tx[xb - 1], tx[xa], tx[xb - 1]), pz = new(tz[za], tz[za], tz[zb - 1], tz[zb - 1]);
                    for (int y = first; y < end;){
                        int k = y / n.CellY, to = math.min(end, (k + 1) * n.CellY);
                        float c000 = n.Corner(kx, k, kz), c100 = n.Corner(kx + 1, k, kz), c010 = n.Corner(kx, k + 1, kz), c110 = n.Corner(kx + 1, k + 1, kz);
                        float c001 = n.Corner(kx, k, kz + 1), c101 = n.Corner(kx + 1, k, kz + 1), c011 = n.Corner(kx, k + 1, kz + 1), c111 = n.Corner(kx + 1, k + 1, kz + 1);
                        for (int l = y; l < to; l++) ty[l - y] = n.Up(l - k * n.CellY);
                        float4 low = math.lerp(c000 + px * (c100 - c000), c001 + px * (c101 - c001), pz), high = math.lerp(c010 + px * (c110 - c010), c011 + px * (c111 - c011), pz);
                        float4 bottom = math.lerp(low, high, ty[0]), over = math.lerp(low, high, ty[to - y - 1]);
                        if (math.cmax(math.max(bottom, over)) + Rounding <= threshold){
                            y = to;
                            continue;
                        }

                        any = true;
                        if (math.cmin(math.min(bottom, over)) - Rounding > threshold){
                            for (; y < to; y++) hits[y - first] |= box;
                            continue;
                        }

                        for (int x = xa; x < xb; x++){
                            float x00 = math.lerp(c000, c100, tx[x]), x10 = math.lerp(c010, c110, tx[x]), x01 = math.lerp(c001, c101, tx[x]), x11 = math.lerp(c011, c111, tx[x]);
                            for (int l = y; l < to; l++){
                                float near = math.lerp(x00, x10, ty[l - y]), far = math.lerp(x01, x11, ty[l - y]);
                                hits[l - first] |= ((uint)math.bitmask(near + tz * (far - near) > threshold) & line) << (x * 4);
                            }
                        }

                        y = to;
                    }

                    za = zb;
                }

                xa = xb;
            }

            return any;
        }

        /// <summary>The rows of the biomes of a cell and its 26 neighbours, one of which each of its voxels reads.</summary>
        private static ulong RowsNear(byte* cells, int x, int y, int z, ulong* rowsOf){
            ulong rows = 0;
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
                rows |= rowsOf[cells[CaveBiomes.PaddedIndex(x + dx, math.clamp(y + dy, 0, CaveBiomes.CellsY - 1), z + dz)]];
            return rows;
        }

        // ------------------------------------------------------------------------------------------------------------
        // P6f: the floor, ceiling and wall rows
        // ------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     P6f (DEC-577): the rimstone terraces' rims and the pools' rows per biome first (a mossy pool's clay bed and rim,
        ///     an ice pool's frozen top), then the floor, ceiling and wall rows over the rock hosts next to carved air, up to
        ///     <paramref name="topY" />.
        /// </summary>
        internal static void Run(NativeArray<ushort> voxels, in WorldGenConfig worldGen, int2 origin, ref DensityChunkBuffers b, int topY,
            ref CaveWorkCounters counters){
            CaveConfig caves = worldGen.Caves;
            if (!caves.Dressing) return;
            ushort* v = (ushort*)voxels.GetUnsafePtr();
            Rims(v, worldGen, ref b, ref counters);
            PoolRows(v, worldGen, ref b, ref counters);
            if (caves.DressRows.Length == 0) return;
            byte* work = stackalloc byte[CellColumns * CellColumns];
            if (!Columns(ref b, work)) return;

            // The rows per biome in order, and the faces and depths each biome asks for.
            CaveDressDef* dress = (CaveDressDef*)caves.DressRows.GetUnsafeReadOnlyPtr();
            int rowCount = math.min(caves.DressRows.Length, MaxRows);
            int* order = stackalloc int[CaveBiomes.Count * MaxRows];
            int* perBiome = stackalloc int[CaveBiomes.Count];
            uint* wants = stackalloc uint[CaveBiomes.Count];
            // Per distance to the lava what each biome's rows for that distance ask for.
            uint* lavaWants = stackalloc uint[(MaxLavaReach + 1) * CaveBiomes.Count];
            for (int k = 0; k < (MaxLavaReach + 1) * CaveBiomes.Count; k++) lavaWants[k] = 0;
            for (int k = 0; k < CaveBiomes.Count; k++){
                perBiome[k] = 0;
                wants[k] = 0;
            }

            bool nearVentRows = false, anyBiome = AnyBiome(b.CaveBiomes);
            int lavaReach = 0;
            for (int r = 0; r < rowCount; r++){
                CaveDressDef d = dress[r];
                if (d.Biome >= CaveBiomes.Count) continue;
                order[d.Biome * MaxRows + perBiome[d.Biome]++] = r;
                if (d.NearLava == 0) wants[d.Biome] |= Want(d);
                else lavaWants[d.NearLava * CaveBiomes.Count + d.Biome] |= Want(d);
                nearVentRows |= d.NearVent != 0;
                if (anyBiome || d.Biome == 0) lavaReach = math.max(lavaReach, d.NearLava);
            }

            if (caves.LavaVoxel == 0) lavaReach = 0;
            int level = math.min(caves.Aquifers ? math.max(caves.LavaLevel, caves.AquiferLavaMaxLevel) : caves.LavaLevel, H - 2);
            if (level < 0) lavaReach = 0;
            // The lava as bits per column, and the voxels within reach of it; without lava in the chunk no row near lava holds.
            int lavaWords = lavaReach > 0 ? math.min(Words, ((level + lavaReach) >> 6) + 1) : 0;
            ulong* lava = null, near = null, otherAir = null;
            if (lavaReach > 0){
                // The surfaces and the air by them, the other air, the voxels within 1, 2 … reach, and two sets to work in.
                lava = (ulong*)UnsafeUtility.Malloc((lavaReach + 4) * N * N * lavaWords * sizeof(ulong), 16, Allocator.Temp);
                otherAir = lava + N * N * lavaWords;
                near = otherAir + N * N * lavaWords;
                if (!Lava(v, work, caves.LavaVoxel, level, lavaReach, lavaWords, lava, near, otherAir)) lavaReach = 0;
            }

            // No row near lava holds over this height.
            int lavaHigh = lavaReach > 0 ? level + lavaReach : -1;

            uint want = wants[0], lavaWant = 0;
            if (anyBiome)
                for (int k = 1; k < CaveBiomes.Count; k++) want |= wants[k];
            for (int d = 1; d <= lavaReach; d++)
                for (int k = 0; k < (anyBiome ? CaveBiomes.Count : 1); k++) lavaWant |= lavaWants[d * CaveBiomes.Count + k];
            if (lavaWant == 0) lavaHigh = -1;

            if ((want | lavaWant) != 0)
                Rows(v, worldGen, origin, ref b, topY, work, dress, order, perBiome, wants, want, lavaWants, lavaHigh, lavaReach, lavaWords, near, lava, otherAir, anyBiome, nearVentRows,
                    ref counters);
            if (lava != null) UnsafeUtility.Free(lava, Allocator.Temp);
        }

        private static void Rows(ushort* v, in WorldGenConfig worldGen, int2 origin, ref DensityChunkBuffers b, int topY, byte* work, CaveDressDef* dress, int* order,
            int* perBiome, uint* wants, uint want, uint* lavaWants, int lavaHigh, int lavaReach, int lavaWords, ulong* near, ulong* flood, ulong* otherAir, bool anyBiome, bool nearVentRows,
            ref CaveWorkCounters counters){
            CaveConfig caves = worldGen.Caves;
            byte* uniform = stackalloc byte[CaveBiomes.Cells];
            if (anyBiome) Uniform(b.CaveBiomes, uniform);
            AquiferPass.WarpBox* boxes = stackalloc AquiferPass.WarpBox[BiomeReader.BoxCount];
            BiomeReader reader = new(){ Cells = b.CaveBiomes, UniformCells = uniform, Boxes = boxes, Chunk = origin, Seed = worldGen.Seed, Any = anyBiome };
            float3* vents = stackalloc float3[MaxVents];
            int ventCount = nearVentRows ? Vents(caves, ref b, vents) : 0;
            ColumnNoise patch = new(){ Lattice = Lattice.Of(caves.DressPatchCell, math.max(2, caves.DressPatchCell / 2), worldGen.Seed, HashSalts.CaveDressPatch, origin) };
            ColumnNoise mix = default;
            if (lavaReach > 0) mix.Lattice = Lattice.Of(LavaMixCell, LavaMixCell, worldGen.Seed, HashSalts.CaveLavaMix, origin);

            // The raw carve of the visited columns; columns beside them read 0 for an unvisited cell column.
            int words = math.min(Words, ((topY + 4) >> 6) + 1);
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++)
                if (WorkAt(work, x, z) == 1)
                    Mask(ref b, x * N + z, words);

            ulong* zero = stackalloc ulong[Words];
            for (int w = 0; w < Words; w++) zero[w] = 0;
            byte* host = (byte*)caves.DressHost.GetUnsafeReadOnlyPtr();
            int hosts = caves.DressHost.Length;
            byte* limeRock = (byte*)caves.LimeRock.GetUnsafeReadOnlyPtr();
            ushort* limeOre = (ushort*)caves.LimeOre.GetUnsafeReadOnlyPtr();
            int limeRocks = caves.LimeRock.Length, limeOres = caves.LimeOre.Length;
            // The swaps' voxels (tuff, the volcanic lenses) are no hosts, but the rows near lava still take them.
            byte* swapped = stackalloc byte[lavaReach > 0 ? hosts : 1];
            if (lavaReach > 0){
                for (int i = 0; i < hosts; i++) swapped[i] = 0;
                for (int i = 0; i < caves.SwapRows.Length; i++)
                    if (caves.SwapRows[i].Voxel < hosts)
                        swapped[caves.SwapRows[i].Voxel] = 1;
            }

            int low = CavePass.FloorY + 1, high = math.min(topY, H - 2);
            // Per biome cell column, word and face the voxels whose biome has a row for that face.
            const int perCell = Words * Faces;
            ulong* askedAt = stackalloc ulong[CaveBiomes.CellsXZ * CaveBiomes.CellsXZ * perCell];
            for (int x = 0; x < CaveBiomes.CellsXZ; x++)
            for (int z = 0; z < CaveBiomes.CellsXZ; z++)
                Asked(anyBiome ? uniform + CaveBiomes.Index(x, 0, z) : null, wants, want, words, askedAt + (x * CaveBiomes.CellsXZ + z) * perCell);
            // The same per distance to the lava, for the rows of that distance.
            int lavaCell = lavaHigh >= 0 ? lavaReach * lavaWords * Faces : 0;
            ulong* lavaAskedAt = stackalloc ulong[math.max(1, CaveBiomes.CellsXZ * CaveBiomes.CellsXZ * lavaCell)];
            uint distances = 0;
            for (int d = 1; d <= lavaReach && lavaHigh >= 0; d++){
                uint* wantsHere = lavaWants + d * CaveBiomes.Count;
                uint all = 0;
                for (int k = 0; k < CaveBiomes.Count; k++) all |= wantsHere[k];
                if (all == 0) continue;
                distances |= 1u << d;
                for (int x = 0; x < CaveBiomes.CellsXZ; x++)
                for (int z = 0; z < CaveBiomes.CellsXZ; z++)
                    Asked(anyBiome ? uniform + CaveBiomes.Index(x, 0, z) : null, wantsHere, all, lavaWords, lavaAskedAt + (x * CaveBiomes.CellsXZ + z) * lavaCell + (d - 1) * lavaWords * Faces);
            }

            for (int cx = 0; cx < CellColumns; cx++)
            for (int cz = 0; cz < CellColumns; cz++){
                byte at = work[cz * CellColumns + cx];
                if (at == 0) continue;
                ulong* asked = askedAt + ((cx >> 1) * CaveBiomes.CellsXZ + (cz >> 1)) * perCell;
                ulong* lavaAsked = lavaAskedAt + ((cx >> 1) * CaveBiomes.CellsXZ + (cz >> 1)) * lavaCell;
                reader.Next();
                for (int x = cx * 4; x < cx * 4 + 4; x++)
                for (int z = cz * 4; z < cz * 4 + 4; z++){
                    int c = x * N + z;
                    ulong* own = at == 1 ? b.DressMasks + c * Words : zero;
                    ulong* xm = x > 0 && WorkAt(work, x - 1, z) == 1 ? b.DressMasks + (c - N) * Words : zero;
                    ulong* xp = x < N - 1 && WorkAt(work, x + 1, z) == 1 ? b.DressMasks + (c + N) * Words : zero;
                    ulong* zm = z > 0 && WorkAt(work, x, z - 1) == 1 ? b.DressMasks + (c - 1) * Words : zero;
                    ulong* zp = z < N - 1 && WorkAt(work, x, z + 1) == 1 ? b.DressMasks + (c + 1) * Words : zero;
                    bool vent = ventCount > 0 && NearVent(vents, ventCount, origin.x + x + .5f, origin.y + z + .5f);
                    // The open surface stays: no voxel at or over the column's top terrain voxel, no floor under the open sky.
                    int columnTop = ColumnTop(ref b, c, topY);
                    ushort* column = v + c * H;
                    patch.Column(origin.x + x, origin.y + z);
                    mix.Column(origin.x + x, origin.y + z);
                    for (int w = 0; w < words && w * 64 < columnTop; w++){
                        ulong c0 = own[w], cm = w > 0 ? own[w - 1] : 0, cp = w + 1 < Words ? own[w + 1] : 0;
                        ulong beside = xm[w] | xp[w] | zm[w] | zp[w];
                        if ((c0 | beside) == 0 && (cm >> 61 | cp << 61) == 0) continue;
                        ulong rock = ~c0;
                        ulong up1 = Up(c0, cp, 1), up2 = Up(c0, cp, 2), up3 = Up(c0, cp, 3);
                        ulong dn1 = Down(c0, cm, 1), dn2 = Down(c0, cm, 2), dn3 = Down(c0, cm, 3);
                        ulong f1 = rock & up1, f2 = rock & ~up1 & up2, f3 = rock & ~up1 & ~up2 & up3;
                        ulong k1 = rock & dn1, k2 = rock & ~dn1 & dn2, k3 = rock & ~dn1 & ~dn2 & dn3;
                        ulong side = rock & beside;
                        ulong lowSide = rock & (Low(xm, w) | Low(xp, w) | Low(zm, w) | Low(zp, w));
                        ulong* ask = asked + w * Faces;
                        ulong cand = f1 & ask[0] | f2 & ask[1] | f3 & ask[2] | k1 & ask[3] | k2 & ask[4] | k3 & ask[5] | side & ask[6] | lowSide & ask[7];
                        ulong shore = w < lavaWords && lavaHigh >= 0 ? near[((lavaReach - 1) * N * N + c) * lavaWords + w] : 0;
                        ulong shoreFloor = 0, shoreWall = 0;
                        if (shore != 0){
                            // Beside lava counts what the lava's own air touches. A thin wall that shows its other side to another cave stays rock there.
                            ulong* by = flood + c * lavaWords;
                            ulong top = Up(by[w], w + 1 < lavaWords ? by[w + 1] : 0, 1);
                            shoreFloor = f1 & top;
                            shoreWall = Beside(flood, x, z, lavaWords, w) & (~Beside(otherAir, x, z, lavaWords, w) | top);
                            // The seal the aquifers put between their lava and the air is carved in the raw carve: beside lava it is wall.
                            if (b.CarveFlipAny != 0) side |= Sealed(b.Solid + c * H, c0 & shore, w);
                            for (uint left = distances; left != 0; left &= left - 1){
                                int d = math.tzcnt(left);
                                ulong within = near[((d - 1) * N * N + c) * lavaWords + w];
                                if (within == 0) continue;
                                ulong* lavaAsk = lavaAsked + ((d - 1) * lavaWords + w) * Faces;
                                cand |= (shoreFloor & lavaAsk[0] | f2 & lavaAsk[1] | f3 & lavaAsk[2] | k1 & lavaAsk[3] | k2 & lavaAsk[4] | k3 & lavaAsk[5] | side & shoreWall & lavaAsk[6] |
                                         lowSide & shoreWall & lavaAsk[7]) & within;
                            }
                        }

                        while (cand != 0){
                            int bit = math.tzcnt(cand);
                            cand &= cand - 1;
                            int y = w * 64 + bit;
                            if (y < low || y > high || y >= columnTop) continue;
                            ushort id = column[y];
                            ulong m = 1ul << bit;
                            bool rockHost = id < hosts && host[id] != 0, nearLava = (shore & m) != 0;
                            // An ore a row passes: its limestone version, for the rows of pale rock.
                            ushort lime = rockHost || id >= limeOres ? (ushort)0 : limeOre[id];
                            bool lensOnly = !rockHost && lime == 0;
                            if (lensOnly && (!nearLava || id >= hosts || swapped[id] == 0)) continue;
                            counters.DressCandidates++;
                            int floor = (f1 & m) != 0 ? 1 : (f2 & m) != 0 ? 2 : (f3 & m) != 0 ? 3 : 0;
                            if (y + floor > columnTop) floor = 0;
                            int ceiling = (k1 & m) != 0 ? 1 : (k2 & m) != 0 ? 2 : (k3 & m) != 0 ? 3 : 0;
                            bool wall = (side & m) != 0, lowWall = (lowSide & m) != 0;
                            int biome = (int)reader.At(x, y, z);
                            int rows = perBiome[biome];
                            if (rows == 0) continue;
                            uint roll = Hash.Hash32(origin.x + x, y, origin.y + z, worldGen.Seed, HashSalts.CaveDressSpeck);
                            float shift = (roll & 0xFFFF) * (1f / 65536f) - .5f, fray = shift * Fray, speck = (roll >> 16) * (1f / 65536f);
                            float floorPatch = float.NaN, ceilingPatch = float.NaN, wallPatch = float.NaN, lavaPatch = float.NaN;
                            int distance = -1;
                            for (int k = 0; k < rows; k++){
                                CaveDressDef* d = dress + order[biome * MaxRows + k];
                                if (d->NearLava != 0){
                                    if (!nearLava) continue;
                                    if (distance < 0) distance = LavaDistance(near, lavaWords, c, w, m, lavaReach);
                                    if (distance > d->NearLava || distance <= d->FromLava) continue;
                                    if (d->Face == (byte)CaveDressFace.Floor ? floor == 1 && (shoreFloor & m) == 0 : d->Face != (byte)CaveDressFace.Ceiling && (shoreWall & m) == 0) continue;
                                }
                                else if (lensOnly) continue;

                                float value;
                                switch ((CaveDressFace)d->Face){
                                    case CaveDressFace.Floor:
                                        if (floor == 0 || floor > d->Depth) continue;
                                        if (float.IsNaN(floorPatch)) floorPatch = patch.At(y + floor - 1) + fray;
                                        value = floorPatch;
                                        break;
                                    case CaveDressFace.Ceiling:
                                        if (ceiling == 0 || ceiling > d->Depth) continue;
                                        if (float.IsNaN(ceilingPatch)) ceilingPatch = patch.At(y - ceiling + 1) + fray;
                                        value = ceilingPatch;
                                        break;
                                    case CaveDressFace.Wall:
                                        if (!wall) continue;
                                        if (float.IsNaN(wallPatch)) wallPatch = patch.At(y) + fray;
                                        value = wallPatch;
                                        break;
                                    default:
                                        if (!lowWall) continue;
                                        if (float.IsNaN(wallPatch)) wallPatch = patch.At(y) + fray;
                                        value = wallPatch;
                                        break;
                                }

                                if (d->NearLava != 0){
                                    if (float.IsNaN(lavaPatch)) lavaPatch = mix.At(y) + shift * LavaFray;
                                    value = lavaPatch;
                                }

                                // The fray may push the noise past ±1; a row over the whole range still takes it.
                                value = math.clamp(value, -1f, 1f);
                                if (value < d->PatchMin || value > d->PatchMax) continue;
                                if (d->Chance < 1f && speck >= d->Chance) continue;
                                if (d->NearVent != 0 && !vent) continue;
                                if (lime != 0){
                                    if (d->Voxel < limeRocks && limeRock[d->Voxel] != 0){
                                        column[y] = lime;
                                        counters.DressLimeOres++;
                                    }

                                    break;
                                }

                                column[y] = d->Voxel;
                                if (d->NearLava != 0) counters.DressNearLava++;
                                switch ((CaveDressFace)d->Face){
                                    case CaveDressFace.Floor:
                                        counters.DressFloor++;
                                        break;
                                    case CaveDressFace.Ceiling:
                                        counters.DressCeiling++;
                                        break;
                                    default:
                                        counters.DressWall++;
                                        break;
                                }

                                break;
                            }
                        }
                    }
                }
            }

            patch.Lattice.Dispose();
            if (lavaReach > 0) mix.Lattice.Dispose();
        }

        /// <summary>
        ///     Per word of a cell column and per face bit the voxels a row may ask for: in a uniform cell what its biome asks
        ///     for, in a mixed one what any biome of the chunk does. <paramref name="same" /> null: stone everywhere.
        /// </summary>
        internal static void Asked(byte* same, uint* wants, uint all, int words, ulong* asked){
            for (int w = 0; w < words; w++){
                ulong* ask = asked + w * Faces;
                for (int f = 0; f < Faces; f++) ask[f] = 0;
                for (int k = 0; k < 8; k++){
                    byte u = same == null ? (byte)1 : same[math.min(w * 8 + k, CaveBiomes.CellsY - 1)];
                    uint bits = u != 0 ? wants[u - 1] : all;
                    for (int f = 0; f < Faces; f++) ask[f] |= (ulong)(bits >> f & 1u) * 0xFFUL << (k * 8);
                }
            }
        }

        /// <summary>
        ///     What the open lava at or under <paramref name="level" /> reaches, as bits per column. Into <paramref name="near" />
        ///     the voxels within 1, 2 … <paramref name="reach" /> steps of a lava surface (lava under air) that lead through air,
        ///     sideways and up to <see cref="MaxLavaRise" /> over it but never down (for a floor only the steps sideways count), one set of columns after the other, each with the one before. Into
        ///     <paramref name="flood" /> the surfaces and the air those steps went through, two steps farther, and into
        ///     <paramref name="other" /> the rest of the air near those heights. A column the cut did not visit
        ///     (<paramref name="work" />, <see cref="Columns" />) has neither. False when the chunk has none (all then undefined).
        /// </summary>
        private static bool Lava(ushort* v, byte* work, ushort id, int level, int reach, int words, ulong* flood, ulong* near, ulong* other){
            int lowest = H, highest = -1;
            for (int c = 0; c < N * N; c++){
                ushort* column = v + c * H;
                ulong* bits = flood + c * words;
                for (int w = 0; w < words; w++) bits[w] = 0;
                if (WorkAt(work, c / N, c % N) != 1) continue;
                int hit = 0;
                for (int y = 0; y <= level; y++) hit |= column[y] == id ? 1 : 0;
                if (hit == 0) continue;
                for (int y = 0; y <= level; y++)
                    if (column[y] == id && column[y + 1] == 0){
                        bits[y >> 6] |= 1UL << (y & 63);
                        bits[(y + 1) >> 6] |= 1UL << ((y + 1) & 63);
                        lowest = math.min(lowest, y);
                        highest = math.max(highest, y);
                    }
            }

            if (highest < 0) return false;
            int from = lowest, to = math.min(words * 64 - 1, highest + MaxLavaRise + 1);
            for (int c = 0; c < N * N; c++){
                ushort* column = v + c * H;
                ulong* bits = other + c * words;
                for (int w = 0; w < words; w++) bits[w] = 0;
                if (WorkAt(work, c / N, c % N) != 1) continue;
                for (int y = from; y <= to; y++) bits[y >> 6] |= (column[y] == 0 ? 1UL : 0UL) << (y & 63);
            }

            // Each distance is the air reached before spread by a voxel, one axis after the other: up, then along x, then z.
            ulong* high = stackalloc ulong[N * N], row = stackalloc ulong[N];
            int size = N * N * words;
            ulong* last = near + reach * size, wide = last + size;
            // For the floors only the way sideways counts: the air over the lava as high as a row holds, then spread flat.
            for (int c = 0; c < N * N; c++){
                ulong* bits = wide + c * words;
                UnsafeUtility.MemCpy(bits, flood + c * words, words * sizeof(ulong));
                for (int r = 0; r < MaxLavaRise; r++)
                    for (int w = words - 1; w >= 0; w--)
                        bits[w] |= Down(bits[w], w > 0 ? bits[w - 1] : 0, 1) & other[c * words + w];
            }

            for (int d = 0; d < reach + 2; d++){
                ulong* into = d < reach ? near + d * size : last;
                for (int w = 0; w < words; w++){
                    for (int c = 0; c < N * N; c++){
                        ulong* bits = flood + c * words;
                        ulong own = bits[w];
                        high[c] = d > 0 && d < MaxLavaRise ? own | Down(own, w > 0 ? bits[w - 1] : 0, 1) : own;
                    }

                    for (int x = 0; x < N; x++){
                        for (int z = 0; z < N; z++)
                            row[z] = high[x * N + z] | (x > 0 ? high[(x - 1) * N + z] : 0) | (x < N - 1 ? high[(x + 1) * N + z] : 0);
                        for (int z = 0; z < N; z++)
                            into[(x * N + z) * words + w] = row[z] | (z > 0 ? row[z - 1] : 0) | (z < N - 1 ? row[z + 1] : 0);
                    }
                }

                for (int i = 0; i < size; i++) flood[i] |= into[i] & other[i];
                if (d < reach){
                    for (int w = 0; w < words; w++){
                        for (int c = 0; c < N * N; c++) high[c] = wide[c * words + w];
                        for (int x = 0; x < N; x++){
                            for (int z = 0; z < N; z++)
                                row[z] = high[x * N + z] | (x > 0 ? high[(x - 1) * N + z] : 0) | (x < N - 1 ? high[(x + 1) * N + z] : 0);
                            for (int z = 0; z < N; z++){
                                int i = (x * N + z) * words + w;
                                wide[i] |= (row[z] | (z > 0 ? row[z - 1] : 0) | (z < N - 1 ? row[z + 1] : 0)) & other[i];
                            }
                        }
                    }

                    // The rock right under that air, not the lava's own bed.
                    for (int c = 0; c < N * N; c++)
                        for (int w = 0; w < words; w++){
                            int i = c * words + w;
                            into[i] |= Up(wide[i] & other[i], w + 1 < words ? wide[i + 1] & other[i + 1] : 0, 1);
                        }
                }

                if (d > 0 && d < reach)
                    for (int i = 0; i < size; i++) into[i] |= into[i - size];
            }

            for (int i = 0; i < size; i++){
                flood[i] |= wide[i];
                other[i] &= ~flood[i];
            }

            return true;
        }

        /// <summary>The bits of word <paramref name="w" /> of the four columns beside (x, z) inside the chunk, together.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Beside(ulong* columns, int x, int z, int words, int w){
            ulong* own = columns + (x * N + z) * words + w;
            return (x > 0 ? *(own - N * words) : 0) | (x < N - 1 ? *(own + N * words) : 0) | (z > 0 ? *(own - words) : 0) | (z < N - 1 ? *(own + words) : 0);
        }

        /// <summary>
        ///     The distance (steps through air, each along any of the three axes) from the voxel <paramref name="bit" /> of word <paramref name="w" />
        ///     of column <paramref name="c" />, which has one within <paramref name="reach" />, to the nearest lava voxel of the
        ///     chunk. The lava across a seam is not known here and does not count.
        /// </summary>
        private static int LavaDistance(ulong* near, int words, int c, int w, ulong bit, int reach){
            for (int d = 1; d < reach; d++)
                if ((near[((d - 1) * N * N + c) * words + w] & bit) != 0)
                    return d;
            return reach;
        }

        internal const int Faces = 8;
        private const uint WantFloor1 = 1, WantFloor2 = 2, WantFloor3 = 4, WantCeiling1 = 8, WantCeiling2 = 16, WantCeiling3 = 32, WantWall = 64, WantLowWall = 128;

        /// <summary>The candidate bits a row asks for: its face at every depth up to its own.</summary>
        private static uint Want(in CaveDressDef d){
            switch ((CaveDressFace)d.Face){
                case CaveDressFace.Floor:
                    return d.Depth >= 3 ? WantFloor1 | WantFloor2 | WantFloor3 : d.Depth == 2 ? WantFloor1 | WantFloor2 : WantFloor1;
                case CaveDressFace.Ceiling:
                    return d.Depth >= 3 ? WantCeiling1 | WantCeiling2 | WantCeiling3 : d.Depth == 2 ? WantCeiling1 | WantCeiling2 : WantCeiling1;
                case CaveDressFace.Wall:
                    return WantWall;
                default:
                    return WantLowWall;
            }
        }

        /// <summary>Bit y set where bit y + <paramref name="d" /> of the column is set (the word above carries in).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ulong Up(ulong word, ulong above, int d){
            return (word >> d) | (above << (64 - d));
        }

        /// <summary>Bit y set where bit y − <paramref name="d" /> of the column is set (the word below carries in).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ulong Down(ulong word, ulong below, int d){
            return (word << d) | (below >> (64 - d));
        }

        /// <summary>Bit y set where the neighbour column is carved at y and rock one or two below: carved air low over its floor.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Low(ulong* n, int w){
            ulong c = n[w], below = w > 0 ? n[w - 1] : 0;
            ulong rockBelow = ~Down(c, below, 1) | ~Down(c, below, 2);
            return c & rockBelow;
        }

        /// <summary>
        ///     The rimstone terraces' rims: every voxel <see cref="RimstonePass" /> recorded that is still a rock host or a rock
        ///     lens (a geode's crystal stays, an ore too, in its limestone version where the rim is pale rock), in the rimstone voxel, or the sinter voxel for a volcanic cave's hot pools. A hot pool's sinter also crusts the floor round its
        ///     rim (beside a rim voxel open to the air above: the floor's top rock host in the four columns beside it, level with
        ///     it or at most <see cref="ApronDrop" /> under it, so the crust never climbs a wall).
        /// </summary>
        private static void Rims(ushort* v, in WorldGenConfig worldGen, ref DensityChunkBuffers b, ref CaveWorkCounters counters){
            ushort rim = worldGen.Caves.RimstoneVoxel, sinter = worldGen.Caves.SinterVoxel;
            if (rim == 0) return;
            for (int i = 0; i < b.RimVoxelCount; i++){
                int record = b.RimVoxels[i], at = record & ~RimstonePass.SinterBit;
                ushort id = v[at];
                if (id != 0 && (record & RimstonePass.SinterBit) == 0 && id < worldGen.Caves.LimeOre.Length && worldGen.Caves.LimeOre[id] != 0 &&
                    rim < worldGen.Caves.LimeRock.Length && worldGen.Caves.LimeRock[rim] != 0){
                    v[at] = worldGen.Caves.LimeOre[id];
                    counters.DressLimeOres++;
                    continue;
                }

                // A voxel two basins share, or one in another rim's crust, is a rim voxel already.
                if (id == 0 || id != rim && id != sinter && !Host(worldGen.Caves.DressHost, id) && !Lens(worldGen.Caves.SwapRows, id)) continue;
                bool hot = (record & RimstonePass.SinterBit) != 0 && sinter != 0;
                v[at] = hot ? sinter : rim;
                counters.RimVoxels++;
                if (hot && at % H < H - 1 && v[at + 1] == 0) Apron(v, worldGen.Caves.DressHost, sinter, at, ref counters);
            }
        }

        /// <summary>Whether <paramref name="id" /> is a voxel the rock lenses write.</summary>
        private static bool Lens(in NativeArray<CaveSwapDef> rows, ushort id){
            for (int r = 0; r < rows.Length; r++)
                if (rows[r].Voxel == id)
                    return true;
            return false;
        }

        /// <summary>How far under a hot pool's rim voxel the sinter crust still reaches the floor beside it.</summary>
        private const int ApronDrop = 3;

        private static void Apron(ushort* v, in NativeArray<byte> host, ushort sinter, int at, ref CaveWorkCounters counters){
            int x = at / (N * H), z = at / H % N, y = at % H;
            for (int d = 0; d < 4; d++){
                int nx = x + (d == 0 ? -1 : d == 1 ? 1 : 0), nz = z + (d == 2 ? -1 : d == 3 ? 1 : 0);
                if (nx < 0 || nz < 0 || nx >= N || nz >= N) continue;
                ushort* column = v + (nx * N + nz) * H;
                for (int yy = math.min(y, H - 2); yy >= math.max(1, y - ApronDrop); yy--){
                    ushort id = column[yy];
                    if (id == 0) continue;
                    // The floor's top voxel: crust it where it is a rock host and open to the air above.
                    if (column[yy + 1] == 0 && id < host.Length && host[id] != 0){
                        column[yy] = sinter;
                        counters.RimVoxels++;
                    }

                    break;
                }
            }
        }

        /// <summary>
        ///     Whether column offset (dx, dz) of a mossy pool takes the clay rim: a column beside the water unless it is one of
        ///     the gaps, a column at a corner of the water only next to such a rim column, so no rim voxel lies alone.
        /// </summary>
        internal static bool ClayRim(in FloorPoolPass.Pool pool, int dx, int dz, uint seed){
            if (!pool.IsRim(dx, dz, seed)) return false;
            if (Beside(pool, dx, dz, seed)) return !Gap(pool, dx, dz, seed);
            for (int d = 0; d < 4; d++){
                int nx = dx + (d == 0 ? -1 : d == 1 ? 1 : 0), nz = dz + (d == 2 ? -1 : d == 3 ? 1 : 0);
                if (pool.DepthAt(nx, nz, seed) == 0 && Beside(pool, nx, nz, seed) && !Gap(pool, nx, nz, seed)) return true;
            }

            return false;
        }

        private static bool Gap(in FloorPoolPass.Pool pool, int dx, int dz, uint seed){
            return Hash.Hash01((int)pool.Id + dx, dz, seed, HashSalts.FloorPool ^ 0x85EBCA6Bu) < RimstonePass.RimGap;
        }

        private static bool Beside(in FloorPoolPass.Pool pool, int dx, int dz, uint seed){
            return pool.DepthAt(dx - 1, dz, seed) > 0 || pool.DepthAt(dx + 1, dz, seed) > 0 || pool.DepthAt(dx, dz - 1, seed) > 0 || pool.DepthAt(dx, dz + 1, seed) > 0;
        }

        /// <summary>
        ///     The pools' rows per biome (DEC-581): a mossy pool's bed and most of its rim (<see cref="ClayRim" />)
        ///     at the water's level and one under it take clay where they are rock hosts; an ice pool's top water layer freezes.
        /// </summary>
        private static void PoolRows(ushort* v, in WorldGenConfig worldGen, ref DensityChunkBuffers b, ref CaveWorkCounters counters){
            CaveConfig caves = worldGen.Caves;
            NativeArray<byte> host = caves.DressHost;
            ushort water = worldGen.WaterVoxel;
            for (int i = 0; i < b.PoolCount; i++){
                FloorPoolPass.Pool pool = b.Pools[i];
                bool mossy = pool.Biome == (byte)CaveBiome.Mossy && caves.PoolClay != 0, ice = pool.Biome == (byte)CaveBiome.Ice && caves.PoolIce != 0;
                if (!mossy && !ice) continue;
                for (int dx = -pool.Reach; dx <= pool.Reach; dx++)
                for (int dz = -pool.Reach; dz <= pool.Reach; dz++){
                    int x = pool.X + dx, z = pool.Z + dz;
                    if (x < 0 || z < 0 || x >= N || z >= N) continue;
                    int c = (x * N + z) * H;
                    int k = pool.DepthAt(dx, dz, worldGen.Seed);
                    if (k > 0){
                        if (v[c + pool.Y] != water) continue;
                        if (ice){
                            // Solid ice: terrain from now on, the raw carve unchanged.
                            v[c + pool.Y] = caves.PoolIce;
                            b.TrackCarve(x, pool.Y, z, b.Solid[c + pool.Y], 1);
                            b.Solid[c + pool.Y] = 1;
                            counters.PoolDressVoxels++;
                            continue;
                        }

                        int bed = pool.Y;
                        while (bed > CavePass.FloorY && v[c + bed] == water) bed--;
                        if (Host(host, v[c + bed])){
                            v[c + bed] = caves.PoolClay;
                            counters.PoolDressVoxels++;
                        }

                        continue;
                    }

                    if (!mossy || !ClayRim(pool, dx, dz, worldGen.Seed)) continue;
                    for (int y = pool.Y - 1; y <= pool.Y; y++)
                        if (Host(host, v[c + y])){
                            v[c + y] = caves.PoolClay;
                            counters.PoolDressVoxels++;
                        }
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Host(in NativeArray<byte> host, ushort id){
            return id < host.Length && host[id] != 0;
        }
    }
}
