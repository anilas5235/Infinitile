using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Surface;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The wet columns around a chunk as bits, and for every wet column at a shore how open the water there is. Filled
    ///     when the first column of a chunk asks (<see cref="ShorePass" />).
    /// </summary>
    internal unsafe struct ShoreMap{
        /// <summary>Columns before the chunk on x and z: the flora ring (16), the reach of a beach (15) and that of <see cref="ShorePass.Openness" /> (15), in whole tiles.</summary>
        public const int Margin = 48;

        /// <summary>Columns along x and z: two words of bits.</summary>
        public const int Side = DensityLayout.ChunkSize + 2 * Margin;

        /// <summary>Columns along x and z of a tile, the unit in which columns past the padded biome map are computed.</summary>
        public const int Tile = 16;

        public const int Tiles = Side / Tile;

        /// <summary>[z][word]: the wet columns, and those of the padded biome map with a dry one beside them (x or z).</summary>
        public ulong* Wet, Shore;

        /// <summary>[z][x] over the padded biome map: <see cref="ShorePass.Openness" /> of a shore column, NaN until asked for.</summary>
        public float* Open;

        /// <summary>One bit per tile whose wet columns are known.</summary>
        public ulong Known;

        /// <summary>
        ///     The tiles <see cref="ShorePass.Beach" /> needs that are not known. When it leaves one here its answer may be wrong: whoever
        ///     asks for a column whose shores may lie that far out empties this first, and asks again after <see cref="ShorePass.Fill{TPrograms}" />.
        /// </summary>
        public ulong Missing;

        /// <summary>1 once <see cref="ShorePass" /> has filled the map for this chunk.</summary>
        public byte Made;

        public static ShoreMap Allocate(Allocator allocator){
            return new ShoreMap{
                Wet = (ulong*)UnsafeUtility.Malloc(2 * Side * sizeof(ulong), 64, allocator), Shore = (ulong*)UnsafeUtility.Malloc(2 * Side * sizeof(ulong), 64, allocator),
                Open = (float*)UnsafeUtility.Malloc(DensityLayout.BiomeSpan * DensityLayout.BiomeSpan * sizeof(float), 64, allocator)
            };
        }

        /// <summary>For tests: every column, [z][x]: 0 dry, 1 wet, 2 not computed.</summary>
        public readonly void CopyTo(byte* columns){
            for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++){
                bool known = Made != 0 && (Known >> z / Tile * Tiles + x / Tile & 1) != 0;
                columns[z * Side + x] = known ? (byte)(Wet[2 * z + (x >> 6)] >> (x & 63) & 1) : (byte)2;
            }
        }

        public void Free(Allocator allocator){
            UnsafeUtility.Free(Wet, allocator);
            UnsafeUtility.Free(Shore, allocator);
            UnsafeUtility.Free(Open, allocator);
        }
    }

    /// <summary>
    ///     The strip of beach sand along the water (DEC-1224). Every wet column at a shore gives a beach whose width follows how
    ///     open the water is there: wide at the sea and at lakes, a narrow rim at a pond, none at a few blocks of water. A
    ///     column is sand when it lies in the beach of one of them, so beaches meet without a line between them, and a noise
    ///     moves the land side.
    ///     <para>
    ///         A chunk asks for its own columns and for the flora ring's, and both answers must be those of the chunk that
    ///         owns the column. The two reaches together leave the padded biome map only for columns of the ring; the tiles
    ///         such an answer needs are computed as the chunk that owns them does (<see cref="Fill{TPrograms}" />).
    ///     </para>
    /// </summary>
    internal static unsafe class ShorePass{
        /// <summary>The furthest a beach reaches from the water, in columns, and the radius in which <see cref="Openness" /> counts them.</summary>
        internal const int Reach = 15;

        /// <summary>Fewer wet columns than this within <see cref="Reach" /> of a shore column give no beach.</summary>
        internal const int LeastWater = 100;

        /// <summary>
        ///     The wet share of the ring 11½ to 15 columns from a shore column at which its beach begins to widen, and at which
        ///     it is widest. At a long straight shore the share is about a half, at a round pond 22 columns wide a third.
        /// </summary>
        internal const float PondShare = 0.34f, OpenShare = 0.44f;

        /// <summary>How far the noise moves the end of the beaches towards the land, in continentalness; a pond's rim ends without it.</summary>
        internal const float EndWobble = 0.012f;

        /// <summary>The part of the wobble a narrow rim gets.</summary>
        internal const float RimWobble = 0.3f;

        /// <summary>The most the noise narrows a beach, as a part of its strength (<see cref="Wobble" />).</summary>
        private const float EdgeIn = 0.5f;

        /// <summary>The length of the noise that moves the land side, and of the one that moves the end, in blocks.</summary>
        internal const float EdgeLength = 11f, EndLength = 24f;

        /// <summary>What sets the noise at the end apart from the one at the land side.</summary>
        internal const uint EndSeed = 7;

        /// <summary>The columns of the ring 11½ to 15 columns from a column.</summary>
        private const int RingColumns = 288;

        private const int Window = 2 * Reach + 1;

        /// <summary>The half width of the row 0 … 15 rows from the middle of a disc of radius 15, and of radius 11½ (−1: none).</summary>
        private static readonly int[] Outer ={ 15, 14, 14, 14, 14, 14, 13, 13, 12, 12, 11, 10, 9, 7, 5, 0 };

        private static readonly int[] Inner ={ 11, 11, 11, 11, 10, 10, 9, 9, 8, 7, 5, 3, -1, -1, -1, -1 };

        /// <summary>
        ///     Whether chunk column (x, z) of continentalness <paramref name="continentalness" /> lies in a beach.
        ///     <paramref name="rim" /> and <paramref name="width" />: the width of a beach at a pond and at open water.
        ///     <paramref name="inland" />: the continentalness at which beaches end. <paramref name="by" />: how far the noise
        ///     moves the land side of a full beach out at most, half of it in; <see cref="Reach" /> cuts what goes beyond it.
        ///     <paramref name="least" />: shore columns less open than this (<see cref="Openness" />, 0 to 1) have no beach.
        /// </summary>
        internal static bool Beach(ref DensityChunkBuffers b, int x, int z, int2 world, uint seed, float continentalness, float rim, float width, float inland, float by, float least = 0f){
            if (!(continentalness < inland + EndWobble)) return false;
            Make(ref b);
            // Whatever the noises: this far inside the edge, and this far from the end, a column is sand.
            bool coast = continentalness < inland - EndWobble;
            float sure = coast ? by * EdgeIn : float.PositiveInfinity;
            ulong missing = b.Shore.Missing;
            float inside = Inside(ref b.Shore, x, z, rim, width, out float open, least, sure);
            if (inside >= sure){
                // More water could only widen the beach.
                b.Shore.Missing = missing;
                return true;
            }

            // The noise widens a beach by at most its whole strength.
            float strength = by > 0f ? math.lerp(RimWobble, 1f, open) : 0f;
            if (inside < -by * strength) return false;
            if (by > 0f && inside < by * EdgeIn * strength && inside < by * (Wobble(world, EdgeLength, seed) * strength)) return false;
            return coast || continentalness < inland + EndWobble * (by > 0f && open > 0f ? Wobble(world, EndLength, seed + EndSeed) * open : 0f);
        }

        /// <summary>
        ///     How far chunk column (x, z) lies inside the beaches around it, in blocks: the most that a shore column's width
        ///     exceeds its distance, negative outside. <paramref name="open" />: the openness of the nearest one
        ///     that is at least <paramref name="least" /> open (of equally near ones the first by z, then x). The search goes outwards and
        ///     ends where no shore column further out can change either, or at once when the column lies <paramref name="enough" />
        ///     inside: then the result is only a lower bound and <paramref name="open" /> is unknown. Shore columns that need a tile
        ///     nobody has computed are left out and the tile is <see cref="ShoreMap.Missing" />: only <paramref name="enough" /> is certain then.
        /// </summary>
        internal static float Inside(ref ShoreMap m, int x, int z, float rim, float width, out float open, float least = 0f, float enough = float.PositiveInfinity){
            open = 0f;
            float inside = float.NegativeInfinity, widest = math.max(math.lerp(rim, width, 0f), math.lerp(rim, width, 1f));
            int nearest = int.MaxValue;
            int2 first = int.MaxValue;
            for (int d = 0; d <= Reach; d++){
                if (d * d > nearest && widest - d <= inside) break;
                for (int dz = -d; dz <= d; dz += math.max(1, 2 * d)){
                    uint row = Row(m.Shore, x - Reach, z + dz);
                    // From the middle to either side.
                    uint right = row >> Reach, left = math.reversebits(row) >> 32 - Reach;
                    for (int side = 1; side >= -1; side -= 2)
                    for (uint half = side > 0 ? right : left; half != 0; half &= half - 1){
                        int dx = side > 0 ? math.tzcnt(half) : -1 - math.tzcnt(half), r = dx * dx + dz * dz;
                        if (r > Reach * (Reach + 1)) break;
                        float distance = math.sqrt(r);
                        if (r > nearest && widest - distance <= inside) break;
                        float at = OpennessAt(ref m, x + dx, z + dz);
                        if (!(at >= least)) continue;
                        inside = math.max(inside, math.lerp(rim, width, at) - distance);
                        if (inside >= enough) return inside;
                        if (r > nearest || r == nearest && (dz > first.x || dz == first.x && dx > first.y)) continue;
                        nearest = r;
                        first = new int2(dz, dx);
                        open = at;
                    }
                }
            }

            return inside;
        }

        /// <summary>
        ///     The noise that moves the edges of the sand, −1 to ½. The half that narrows a beach is bent flat, or its peaks would
        ///     leave holes in the sand.
        /// </summary>
        internal static float Wobble(int2 world, float length, uint seed){
            float n = SeededSimplex.Noise((float2)world / length, seed, HashSalts.ShoreEdge);
            return n > 0f ? n / (1f + n) : n;
        }

        /// <summary><see cref="Openness" /> of a shore column, or NaN with the tiles it needs in <see cref="ShoreMap.Missing" />.</summary>
        internal static float OpennessAt(ref ShoreMap m, int x, int z){
            ref float open = ref m.Open[(z + DensityLayout.BiomePadding) * DensityLayout.BiomeSpan + x + DensityLayout.BiomePadding];
            if (!math.isnan(open)) return open;
            const int near = DensityLayout.BiomePadding - Reach;
            if (math.min(x, z) < -near || math.max(x, z) >= DensityLayout.ChunkSize + near){
                ulong unknown = Tiles(x, z) & ~m.Known;
                if (unknown != 0){
                    m.Missing |= unknown;
                    return float.NaN;
                }
            }

            return open = Openness(m.Wet, x, z);
        }

        /// <summary>The tiles with a column within <see cref="Reach" /> of chunk column (x, z).</summary>
        private static ulong Tiles(int x, int z){
            int2 at = new int2(x, z) + ShoreMap.Margin, from = (at - Reach) / ShoreMap.Tile, to = (at + Reach) / ShoreMap.Tile;
            ulong tiles = 0;
            for (int tz = from.y; tz <= to.y; tz++)
            for (int tx = from.x; tx <= to.x; tx++){
                int2 first = new int2(tx, tz) * ShoreMap.Tile;
                int2 d = math.max(math.max(first - at, at - (first + ShoreMap.Tile - 1)), 0);
                if (math.dot(d, d) <= Reach * Reach) tiles |= 1ul << tz * ShoreMap.Tiles + tx;
            }

            return tiles;
        }

        /// <summary>
        ///     How open the water is at the wet chunk column (x, z), from the wet columns within <see cref="Reach" />: 0 a pond,
        ///     1 a long shore, negative too little water for a beach.
        /// </summary>
        internal static float Openness(ulong* wet, int x, int z){
            int all = 0, inner = 0;
            for (int dz = -Reach; dz <= Reach; dz++){
                uint row = Row(wet, x - Reach, z + dz);
                if (row == 0) continue;
                int d = math.abs(dz);
                all += math.countbits(row & Middle(Outer[d]));
                if (Inner[d] >= 0) inner += math.countbits(row & Middle(Inner[d]));
            }

            return all < LeastWater ? -1f : math.saturate(((float)(all - inner) / RingColumns - PondShare) / (OpenShare - PondShare));
        }

        /// <summary>The bits of a <see cref="Row" /> up to <paramref name="half" /> columns from its middle.</summary>
        private static uint Middle(int half){
            return (1u << 2 * half + 1) - 1 << Reach - half;
        }

        /// <summary>31 columns from chunk column (x, z) towards +x as bits, inside the map.</summary>
        private static uint Row(ulong* bits, int x, int z){
            ulong* row = bits + 2 * (z + ShoreMap.Margin);
            int from = x + ShoreMap.Margin, shift = from & 63;
            ulong v = row[from >> 6] >> shift;
            if (from < 64 && shift != 0) v |= row[1] << 64 - shift;
            return (uint)v & (1u << Window) - 1;
        }

        /// <summary>Fills the map of a chunk from the padded wet flags, once.</summary>
        internal static void Make(ref DensityChunkBuffers b){
            if (b.Shore.Made == 0) Make(ref b.Shore, b.Wet);
        }

        internal static void Make(ref ShoreMap m, byte* wet){
            const int span = DensityLayout.BiomeSpan, before = ShoreMap.Margin - DensityLayout.BiomePadding;
            m.Made = 1;
            UnsafeUtility.MemClear(m.Wet, 2 * ShoreMap.Side * sizeof(ulong));
            UnsafeUtility.MemClear(m.Shore, 2 * ShoreMap.Side * sizeof(ulong));
            UnsafeUtility.MemSet(m.Open, 0xFF, span * span * sizeof(float));
            for (int z = 0; z < span; z++){
                ulong* row = m.Wet + 2 * (z + before);
                for (int x = 0; x < span; x += 8){
                    // Eight flags of 0 or 1, one bit each.
                    ulong eight = *(ulong*)(wet + z * span + x) * 0x0102040810204080ul >> 56;
                    row[x + before >> 6] |= eight << (x + before & 63);
                }
            }

            // The map's outermost columns have an unknown neighbour; no beach within the flora ring reaches them.
            for (int z = before + 1; z < before + span - 1; z++){
                ulong* row = m.Wet + 2 * z;
                ulong lo = row[0], hi = row[1];
                if ((lo | hi) == 0) continue;
                ulong inLo = (lo << 1) & (lo >> 1 | hi << 63) & row[-2] & row[2], inHi = (hi << 1 | lo >> 63) & (hi >> 1) & row[-1] & row[3];
                m.Shore[2 * z] = lo & ~inLo & ~((2ul << before) - 1);
                m.Shore[2 * z + 1] = hi & ~inHi & (1ul << before + span - 65) - 1;
            }

            m.Known = m.Missing = 0;
            const int first = before / ShoreMap.Tile, last = (before + span) / ShoreMap.Tile;
            for (int tz = first; tz < last; tz++)
            for (int tx = first; tx < last; tx++)
                m.Known |= 1ul << tz * ShoreMap.Tiles + tx;
        }

        /// <summary>Computes the wet columns of every tile that is <see cref="ShoreMap.Missing" />.</summary>
        internal static void Fill<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int waterLevel,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            for (ulong tiles = b.Shore.Missing; tiles != 0; tiles &= tiles - 1){
                int tile = math.tzcnt(tiles);
                FillTile(programs, terrain, code, seed, chunk, DensityLayout.WetnessY(waterLevel), new int2(tile % ShoreMap.Tiles, tile / ShoreMap.Tiles), ref b, ref counters);
                b.Shore.Known |= 1ul << tile;
            }

            b.Shore.Missing = 0;
        }

        /// <summary>
        ///     The wet columns of tile <paramref name="tile" /> outside the padded biome map, as the chunk that owns them finds
        ///     them (<see cref="BiomePasses" />): the early-out per lattice point, then the two layers round the water's top.
        /// </summary>
        private static void FillTile<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int wetnessY, int2 tile,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int cells = ShoreMap.Tile / DensityLayout.CellXZ, corners = cells + 1;
            int2 first = tile * ShoreMap.Tile - ShoreMap.Margin;
            int2 owner = new(DensityPasses.FloorDiv(first.x, DensityLayout.ChunkSize), DensityPasses.FloorDiv(first.y, DensityLayout.ChunkSize));
            // One point more on each side: the slope channel reads its neighbours.
            const int size = corners + 2, l00 = size + 1;
            LooseRock.Patch(programs, terrain, code, seed, chunk, owner, first - DensityLayout.CellXZ, size, ref b, out float* lattice, out float* up, out float* down);
            int h = terrain.CellHeight, cy = wetnessY / h;
            float yLo = cy * h, yHi = (cy + 1) * h;
            float* surface = lattice + terrain.PreliminarySurface * size * size;

            byte* state = stackalloc byte[corners * corners];
            byte* needed = stackalloc byte[corners * corners];
            for (int j = 0; j < corners; j++)
            for (int i = 0; i < corners; i++){
                int l = l00 + j * size + i;
                state[j * corners + i] = surface[l] - yHi > down[l] ? (byte)0 : yLo - surface[l] > up[l] ? (byte)1 : (byte)2;
                needed[j * corners + i] = 0;
            }

            bool* uniform = stackalloc bool[cells * cells];
            for (int j = 0; j < cells; j++)
            for (int i = 0; i < cells; i++){
                int p = j * corners + i;
                uniform[j * cells + i] = state[p] != 2 && state[p] == state[p + 1] && state[p] == state[p + corners] && state[p] == state[p + corners + 1];
                if (!uniform[j * cells + i]) needed[p] = needed[p + 1] = needed[p + corners] = needed[p + corners + 1] = 1;
            }

            int* points = stackalloc int[corners * corners];
            int count = 0;
            for (int p = 0; p < corners * corners; p++)
                if (needed[p] != 0) points[count++] = p;
            float* layers = stackalloc float[2 * corners * corners];
            if (count > 0) Layers(programs, terrain, code, seed, chunk, first, cy, lattice, size, l00, points, count, layers, ref b, ref counters);

            float ty = (wetnessY - cy * h) * GraphInterpolation.InverseCellHeight(h);
            for (int z = 0; z < ShoreMap.Tile; z++){
                ulong bits = 0;
                for (int x = 0; x < ShoreMap.Tile; x++){
                    int i = x >> 2, j = z >> 2, p = j * corners + i;
                    bool wet;
                    if (uniform[j * cells + i]) wet = state[p] == 1;
                    else{
                        float tx = (x & 3) * 0.25f, tz = (z & 3) * 0.25f;
                        float* l = layers + 2 * p, below = l + 2 * corners;
                        float low = GraphInterpolation.Lerp(GraphInterpolation.Lerp(l[0], l[2], tx), GraphInterpolation.Lerp(below[0], below[2], tx), tz);
                        float high = GraphInterpolation.Lerp(GraphInterpolation.Lerp(l[1], l[3], tx), GraphInterpolation.Lerp(below[1], below[3], tx), tz);
                        wet = !(GraphInterpolation.Lerp(low, high, ty) > 0f);
                    }

                    if (wet) bits |= 1ul << x;
                }

                int column = tile.x * ShoreMap.Tile;
                b.Shore.Wet[2 * (tile.y * ShoreMap.Tile + z) + (column >> 6)] |= bits << (column & 63);
            }

            counters.Biomes.ShoreTiles++;
        }

        /// <summary>
        ///     The corner program on the two layers from <paramref name="cy" /> of a tile's <paramref name="points" />, without the
        ///     rock that hangs over the water; <paramref name="l00" />: the tile's first point in <paramref name="lattice" />, <paramref name="size" /> points wide.
        /// </summary>
        private static void Layers<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int2 first, int cy, float* lattice,
            int size, int l00, int* points, int count, float* layers, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int corners = ShoreMap.Tile / DensityLayout.CellXZ + 1, lanes = GraphLimits.MaxLanes;
            GraphProgram program = code.Programs[terrain.CornerProgram];
            float* registers = b.Registers;
            int n = 2 * count, padded = (n + 3) & ~3;
            for (int i = 0; i < padded; i++){
                int k = math.min(i, n - 1), p = points[k >> 1];
                registers[i] = chunk.x + first.x + 4 * (p % corners);
                registers[lanes + i] = (cy + (k & 1)) * terrain.CellHeight;
                registers[2 * lanes + i] = chunk.y + first.y + 4 * (p / corners);
            }

            for (int s = 0; s < program.InputCount; s++){
                GraphSlot slot = code.Slots[program.InputStart + s];
                float* values = lattice + slot.Slot * size * size + l00;
                float* row = registers + slot.Register * lanes;
                for (int i = 0; i < padded; i++){
                    int p = points[math.min(i, n - 1) >> 1];
                    row[i] = values[p / corners * size + p % corners];
                }
            }

            programs.Run(terrain.CornerProgram, code, registers, b.Scratch, n, seed, ref counters.Graph);
            counters.Graph.Corners += n;
            for (int o = 0; o < program.OutputCount; o++){
                GraphSlot slot = code.Slots[program.OutputStart + o];
                if (slot.Slot != terrain.Marker) continue;
                float* from = registers + slot.Register * lanes;
                for (int i = 0; i < n; i++) layers[2 * points[i >> 1] + (i & 1)] = from[i];
            }

            for (int i = 0; i < count; i++){
                int p = points[i];
                if (layers[2 * p] > 0f) continue;
                LooseRock.Drop(programs, terrain, code, seed, chunk, first.x / 4 + p % corners, first.y / 4 + p / corners, cy + 1, cy + 1, false, layers + 2 * p - cy, ref b,
                    ref counters);
            }
        }
    }
}
