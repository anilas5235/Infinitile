using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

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
    ///             stamp voxel, never an ore. The work stays in the cell columns the cut visited and the ones beside them.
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
    ///             A row near lava (<see cref="CaveDressDef.NearLava" />, the obsidian margins) applies only within that many
    ///             blocks of a lava voxel of the chunk: a shore whose lava lies only across a seam keeps its other rows,
    ///             because that lava is not known here. The caves' lava ends at <see cref="CaveConfig.LavaLevel" />, so these
    ///             rows cost nothing over it.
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

        /// <summary>Most volcanoes whose vent a chunk reads, and most rows of one biome and face.</summary>
        private const int MaxVents = 8, MaxRows = 64;

        /// <summary>The swaps keep this many voxels under their column's top terrain voxel: a lens never shows at the open surface.</summary>
        public const int SwapCover = 4;

        /// <summary>How far the patch noise's edges fray: a voxel's roll moves it by up to half of this.</summary>
        public const float Fray = .08f;

        /// <summary>The column's top terrain voxel at or under <paramref name="from" />, −1 without one.</summary>
        private static int ColumnTop(ref DensityChunkBuffers b, int c, int from){
            byte* solid = b.Solid + c * H;
            for (int y = math.min(from, H - 1); y >= 0; y--)
                if (solid[y] == 1)
                    return y;
            return -1;
        }

        /// <summary>The cave biome of world voxel <paramref name="p" /> from the chunk's padded store (with its ring).</summary>
        public static CaveBiome BiomeAt(int2 chunk, int3 local, uint seed, ref DensityChunkBuffers b){
            int3 p = new(chunk.x + local.x, local.y, chunk.y + local.z);
            int3 cell = CaveBiomes.CellOf(p, seed);
            return (CaveBiome)b.CaveBiomes[CaveBiomes.PaddedIndex(cell.x - (chunk.x >> 3), cell.y, cell.z - (chunk.y >> 3))];
        }

        /// <summary>Whether any cell of the padded store is not stone.</summary>
        private static bool AnyBiome(byte* cells){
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
        private static void Uniform(byte* cells, byte* uniform){
            for (int x = 0; x < CaveBiomes.CellsXZ; x++)
            for (int z = 0; z < CaveBiomes.CellsXZ; z++)
            for (int y = 0; y < CaveBiomes.CellsY; y++){
                byte own = cells[CaveBiomes.PaddedIndex(x, y, z)];
                bool same = true;
                for (int dx = -1; dx <= 1 && same; dx++)
                for (int dz = -1; dz <= 1 && same; dz++)
                for (int dy = -1; dy <= 1 && same; dy++){
                    int yy = math.clamp(y + dy, 0, CaveBiomes.CellsY - 1);
                    same = cells[CaveBiomes.PaddedIndex(x + dx, yy, z + dz)] == own;
                }

                uniform[CaveBiomes.Index(x, y, z)] = same ? (byte)(own + 1) : (byte)0;
            }
        }

        /// <summary>The biome of a voxel, by the uniform cells or the jittered lookup with a cached jitter box.</summary>
        private struct BiomeReader{
            public byte* Cells, UniformCells;
            public int2 Chunk;
            public uint Seed;
            public int3 BoxKey;
            public AquiferPass.WarpBox Box;
            public bool Any;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public CaveBiome At(int x, int y, int z){
                if (!Any) return CaveBiome.Stone;
                byte u = UniformCells[CaveBiomes.Index(x >> 3, math.min(y >> 3, CaveBiomes.CellsY - 1), z >> 3)];
                if (u != 0) return (CaveBiome)(u - 1);
                int3 p = new(Chunk.x + x, y, Chunk.y + z);
                int3 key = p & new int3(~3, ~7, ~3);
                if (math.any(key != BoxKey)){
                    BoxKey = key;
                    Box = CaveBiomes.JitterBox(p, Seed);
                }

                int3 cell = CaveBiomes.CellOf(p, Box);
                return (CaveBiome)Cells[CaveBiomes.PaddedIndex(cell.x - (Chunk.x >> 3), cell.y, cell.z - (Chunk.y >> 3))];
            }
        }

        /// <summary>
        ///     A value noise on a lattice of <see cref="Cell" /> × <see cref="CellY" /> × <see cref="Cell" /> blocks (corner
        ///     values in −1…1, smoothstep between them), keeping the corners of the last lattice cell.
        /// </summary>
        private struct LatticeNoise{
            public int Cell, CellY;
            public uint Seed, Salt;
            public int3 Key;
            public float C000, C100, C010, C110, C001, C101, C011, C111;

            public static LatticeNoise Of(int cell, int cellY, uint seed, uint salt){
                return new LatticeNoise{ Cell = cell, CellY = cellY, Seed = seed, Salt = salt, Key = new int3(int.MinValue) };
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private readonly float Corner(int x, int y, int z){
                return Hash.Hash01(x, y, z, Seed, Salt) * 2f - 1f;
            }

            public float At(int3 p){
                int3 size = new(Cell, CellY, Cell);
                int3 k = new(DensityPasses.FloorDiv(p.x, Cell), DensityPasses.FloorDiv(p.y, CellY), DensityPasses.FloorDiv(p.z, Cell));
                if (math.any(k != Key)){
                    Key = k;
                    C000 = Corner(k.x, k.y, k.z);
                    C100 = Corner(k.x + 1, k.y, k.z);
                    C010 = Corner(k.x, k.y + 1, k.z);
                    C110 = Corner(k.x + 1, k.y + 1, k.z);
                    C001 = Corner(k.x, k.y, k.z + 1);
                    C101 = Corner(k.x + 1, k.y, k.z + 1);
                    C011 = Corner(k.x, k.y + 1, k.z + 1);
                    C111 = Corner(k.x + 1, k.y + 1, k.z + 1);
                }

                float3 t = ((float3)(p - k * size) + .5f) / size;
                t = t * t * (3f - 2f * t);
                float x00 = math.lerp(C000, C100, t.x), x10 = math.lerp(C010, C110, t.x), x01 = math.lerp(C001, C101, t.x), x11 = math.lerp(C011, C111, t.x);
                return math.lerp(math.lerp(x00, x10, t.y), math.lerp(x01, x11, t.y), t.z);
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
        private static bool Columns(ref DensityChunkBuffers b, byte* work){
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

        /// <summary>
        ///     The raw carve of column <paramref name="c" /> as bits (<see cref="DensityChunkBuffers.DressMasks" />), the
        ///     <paramref name="words" /> lowest words; the rest 0. Eight voxels at a time: a class of 2 or more has bit 1 or 2 set.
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
            int swaps = math.min(caves.SwapRows.Length, MaxRows);
            uint biomes = 0;
            LatticeNoise* lens = stackalloc LatticeNoise[swaps];
            for (int r = 0; r < swaps; r++){
                CaveSwapDef d = caves.SwapRows[r];
                biomes |= 1u << d.Biome;
                lens[r] = LatticeNoise.Of(d.Cell, d.CellY, worldGen.Seed, d.Salt);
            }

            float3* vents = stackalloc float3[MaxVents];
            int ventCount = Vents(caves, ref b, vents);
            BiomeReader reader = new(){ Cells = b.CaveBiomes, UniformCells = uniform, Chunk = origin, Seed = worldGen.Seed, BoxKey = new int3(int.MinValue), Any = true };
            ushort* v = (ushort*)voxels.GetUnsafePtr();
            NativeArray<byte> host = caves.DressHost;
            int top = math.min(topY, CaveBiomes.CellsY * CaveBiomes.Cell - 1);
            short* tops = stackalloc short[N * N];
            for (int c = 0; c < N * N; c++) tops[c] = short.MinValue;
            for (int cx = 0; cx < CaveBiomes.CellsXZ; cx++)
            for (int cz = 0; cz < CaveBiomes.CellsXZ; cz++)
            for (int cy = 0; cy * CaveBiomes.Cell <= top; cy++){
                // A voxel of this cell reads it or a neighbour: skip cells where none of them has swap rows.
                bool any = false;
                for (int dx = -1; dx <= 1 && !any; dx++)
                for (int dz = -1; dz <= 1 && !any; dz++)
                for (int dy = -1; dy <= 1 && !any; dy++)
                    any = (biomes >> b.CaveBiomes[CaveBiomes.PaddedIndex(cx + dx, math.clamp(cy + dy, 0, CaveBiomes.CellsY - 1), cz + dz)] & 1u) != 0;
                if (!any) continue;
                for (int x = cx * 8; x < cx * 8 + 8; x++)
                for (int z = cz * 8; z < cz * 8 + 8; z++){
                    if (WorkAt(work, x, z) == 0) continue;
                    int c = x * N + z;
                    if (tops[c] == short.MinValue) tops[c] = (short)ColumnTop(ref b, c, topY);
                    int under = math.min(top, tops[c] - SwapCover);
                    if (cy * 8 > under) continue;
                    bool vent = ventCount > 0 && NearVent(vents, ventCount, origin.x + x + .5f, origin.y + z + .5f);
                    for (int y = cy * 8; y < cy * 8 + 8 && y <= under; y++){
                        ushort id = v[c * H + y];
                        if (id >= host.Length || host[id] == 0) continue;
                        CaveBiome biome = reader.At(x, y, z);
                        if ((biomes >> (int)biome & 1u) == 0) continue;
                        int3 p = new(origin.x + x, y, origin.y + z);
                        for (int r = 0; r < swaps; r++){
                            CaveSwapDef d = caves.SwapRows[r];
                            if (d.Biome != (byte)biome || (d.NearVent != 0 && !vent)) continue;
                            if (lens[r].At(p) <= d.Threshold) continue;
                            v[c * H + y] = d.Voxel;
                            counters.SwapVoxels++;
                            break;
                        }
                    }
                }
            }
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
            int rowCount = math.min(caves.DressRows.Length, MaxRows);
            int* order = stackalloc int[CaveBiomes.Count * MaxRows];
            int* perBiome = stackalloc int[CaveBiomes.Count];
            uint* wants = stackalloc uint[CaveBiomes.Count], lavaWants = stackalloc uint[CaveBiomes.Count];
            for (int k = 0; k < CaveBiomes.Count; k++){
                perBiome[k] = 0;
                wants[k] = lavaWants[k] = 0;
            }

            bool nearVentRows = false;
            int lavaReach = 0;
            for (int r = 0; r < rowCount; r++){
                CaveDressDef d = caves.DressRows[r];
                if (d.Biome >= CaveBiomes.Count) continue;
                order[d.Biome * MaxRows + perBiome[d.Biome]++] = r;
                if (d.NearLava == 0) wants[d.Biome] |= Want(d);
                else lavaWants[d.Biome] |= Want(d);
                nearVentRows |= d.NearVent != 0;
                lavaReach = math.max(lavaReach, d.NearLava);
            }

            if (caves.LavaVoxel == 0) lavaReach = 0;
            // No row near lava holds over this height.
            int lavaHigh = lavaReach > 0 ? caves.LavaLevel + lavaReach : -1;
            // The highest lava voxel per column, found the first time a row near lava asks (−2: not yet).
            int* lavaTops = stackalloc int[lavaReach > 0 ? N * N : 1];
            if (lavaReach > 0)
                for (int i = 0; i < N * N; i++)
                    lavaTops[i] = -2;

            bool anyBiome = AnyBiome(b.CaveBiomes);
            uint want = wants[0], lavaWant = lavaHigh >= 0 ? lavaWants[0] : 0;
            if (anyBiome)
                for (int k = 1; k < CaveBiomes.Count; k++){
                    want |= wants[k];
                    if (lavaHigh >= 0) lavaWant |= lavaWants[k];
                }

            if ((want | lavaWant) == 0) return;

            byte* uniform = stackalloc byte[CaveBiomes.Cells];
            if (anyBiome) Uniform(b.CaveBiomes, uniform);
            BiomeReader reader = new(){ Cells = b.CaveBiomes, UniformCells = uniform, Chunk = origin, Seed = worldGen.Seed, BoxKey = new int3(int.MinValue), Any = anyBiome };
            float3* vents = stackalloc float3[MaxVents];
            int ventCount = nearVentRows ? Vents(caves, ref b, vents) : 0;
            LatticeNoise patch = LatticeNoise.Of(caves.DressPatchCell, math.max(2, caves.DressPatchCell / 2), worldGen.Seed, HashSalts.CaveDressPatch);

            // The raw carve of the visited columns; columns beside them read 0 for an unvisited cell column.
            int words = math.min(Words, ((topY + 4) >> 6) + 1);
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++)
                if (WorkAt(work, x, z) == 1)
                    Mask(ref b, x * N + z, words);

            ulong* zero = stackalloc ulong[Words];
            for (int w = 0; w < Words; w++) zero[w] = 0;
            NativeArray<byte> host = caves.DressHost;
            // The swaps' voxels (tuff, the volcanic lenses) are no hosts, but the rows near lava still take them.
            byte* swapped = stackalloc byte[lavaReach > 0 ? host.Length : 1];
            if (lavaReach > 0){
                for (int i = 0; i < host.Length; i++) swapped[i] = 0;
                for (int i = 0; i < caves.SwapRows.Length; i++)
                    if (caves.SwapRows[i].Voxel < host.Length)
                        swapped[caves.SwapRows[i].Voxel] = 1;
            }

            int low = CavePass.FloorY + 1, high = math.min(topY, H - 2);
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                byte at = WorkAt(work, x, z);
                if (at == 0) continue;
                int c = x * N + z;
                ulong* own = at == 1 ? b.DressMasks + c * Words : zero;
                ulong* xm = x > 0 && WorkAt(work, x - 1, z) == 1 ? b.DressMasks + (c - N) * Words : zero;
                ulong* xp = x < N - 1 && WorkAt(work, x + 1, z) == 1 ? b.DressMasks + (c + N) * Words : zero;
                ulong* zm = z > 0 && WorkAt(work, x, z - 1) == 1 ? b.DressMasks + (c - 1) * Words : zero;
                ulong* zp = z < N - 1 && WorkAt(work, x, z + 1) == 1 ? b.DressMasks + (c + 1) * Words : zero;
                bool vent = ventCount > 0 && NearVent(vents, ventCount, origin.x + x + .5f, origin.y + z + .5f);
                // The open surface stays: no voxel at or over the column's top terrain voxel, no floor under the open sky.
                int columnTop = ColumnTop(ref b, c, topY);
                for (int w = 0; w < words && w * 64 < columnTop; w++){
                    ulong c0 = own[w], cm = w > 0 ? own[w - 1] : 0, cp = w + 1 < Words ? own[w + 1] : 0;
                    ulong rock = ~c0;
                    ulong up1 = Up(c0, cp, 1), up2 = Up(c0, cp, 2), up3 = Up(c0, cp, 3);
                    ulong dn1 = Down(c0, cm, 1), dn2 = Down(c0, cm, 2), dn3 = Down(c0, cm, 3);
                    ulong f1 = rock & up1, f2 = rock & ~up1 & up2, f3 = rock & ~up1 & ~up2 & up3;
                    ulong k1 = rock & dn1, k2 = rock & ~dn1 & dn2, k3 = rock & ~dn1 & ~dn2 & dn3;
                    ulong side = rock & (xm[w] | xp[w] | zm[w] | zp[w]);
                    ulong lowSide = rock & (Low(xm, w) | Low(xp, w) | Low(zm, w) | Low(zp, w));
                    ulong cand = Candidates(want, f1, f2, f3, k1, k2, k3, side, lowSide);
                    int under = lavaHigh - w * 64;
                    if (under >= 0) cand |= Candidates(lavaWant, f1, f2, f3, k1, k2, k3, side, lowSide) & (under >= 63 ? ulong.MaxValue : (1ul << (under + 1)) - 1);
                    while (cand != 0){
                        int bit = math.tzcnt(cand);
                        cand &= cand - 1;
                        int y = w * 64 + bit;
                        if (y < low || y > high || y >= columnTop) continue;
                        ushort id = v[c * H + y];
                        if (id >= host.Length) continue;
                        bool lensOnly = host[id] == 0;
                        if (lensOnly && (y > lavaHigh || swapped[id] == 0)) continue;
                        counters.DressCandidates++;
                        ulong m = 1ul << bit;
                        int floor = (f1 & m) != 0 ? 1 : (f2 & m) != 0 ? 2 : (f3 & m) != 0 ? 3 : 0;
                        if (y + floor > columnTop) floor = 0;
                        int ceiling = (k1 & m) != 0 ? 1 : (k2 & m) != 0 ? 2 : (k3 & m) != 0 ? 3 : 0;
                        bool wall = (side & m) != 0, lowWall = (lowSide & m) != 0;
                        CaveBiome biome = reader.At(x, y, z);
                        int rows = perBiome[(int)biome];
                        if (rows == 0) continue;
                        uint roll = Hash.Hash32(origin.x + x, y, origin.y + z, worldGen.Seed, HashSalts.CaveDressSpeck);
                        float fray = ((roll & 0xFFFF) * (1f / 65536f) - .5f) * Fray, speck = (roll >> 16) * (1f / 65536f);
                        float floorPatch = float.NaN, ceilingPatch = float.NaN, wallPatch = float.NaN;
                        int lava = -1;
                        for (int k = 0; k < rows; k++){
                            CaveDressDef d = caves.DressRows[order[(int)biome * MaxRows + k]];
                            if (lensOnly && d.NearLava == 0) continue;
                            if (d.NearLava != 0){
                                if (y > lavaHigh) continue;
                                if (lava < 0) lava = LavaDistance(v, caves.LavaVoxel, caves.LavaLevel, lavaTops, x, y, z, lavaReach);
                                if (lava == 0 || lava > d.NearLava) continue;
                            }

                            float value;
                            switch ((CaveDressFace)d.Face){
                                case CaveDressFace.Floor:
                                    if (floor == 0 || floor > d.Depth) continue;
                                    if (float.IsNaN(floorPatch)) floorPatch = patch.At(new int3(origin.x + x, y + floor - 1, origin.y + z)) + fray;
                                    value = floorPatch;
                                    break;
                                case CaveDressFace.Ceiling:
                                    if (ceiling == 0 || ceiling > d.Depth) continue;
                                    if (float.IsNaN(ceilingPatch)) ceilingPatch = patch.At(new int3(origin.x + x, y - ceiling + 1, origin.y + z)) + fray;
                                    value = ceilingPatch;
                                    break;
                                case CaveDressFace.Wall:
                                    if (!wall) continue;
                                    if (float.IsNaN(wallPatch)) wallPatch = patch.At(new int3(origin.x + x, y, origin.y + z)) + fray;
                                    value = wallPatch;
                                    break;
                                default:
                                    if (!lowWall) continue;
                                    if (float.IsNaN(wallPatch)) wallPatch = patch.At(new int3(origin.x + x, y, origin.y + z)) + fray;
                                    value = wallPatch;
                                    break;
                            }

                            // The fray may push the noise past ±1; a row over the whole range still takes it.
                            value = math.clamp(value, -1f, 1f);
                            if (value < d.PatchMin || value > d.PatchMax) continue;
                            if (d.Chance < 1f && speck >= d.Chance) continue;
                            if (d.NearVent != 0 && !vent) continue;
                            v[c * H + y] = d.Voxel;
                            if (d.NearLava != 0) counters.DressNearLava++;
                            switch ((CaveDressFace)d.Face){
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

        /// <summary>
        ///     The distance (the largest of the three axes, 1…<paramref name="reach" />) from voxel (x, y, z) to the nearest lava
        ///     voxel of the chunk at or under <paramref name="level" />, 0 for none within reach. The lava across a seam is not
        ///     known here and does not count.
        /// </summary>
        private static int LavaDistance(ushort* v, ushort lava, int level, int* lavaTops, int x, int y, int z, int reach){
            int x0 = math.max(0, x - reach), x1 = math.min(N - 1, x + reach), z0 = math.max(0, z - reach), z1 = math.min(N - 1, z + reach);
            bool any = false;
            for (int cx = x0; cx <= x1; cx++)
            for (int cz = z0; cz <= z1; cz++){
                int c = cx * N + cz;
                if (lavaTops[c] == -2){
                    ushort* column = v + c * H;
                    int top = -1;
                    for (int yy = math.min(level, H - 1); yy >= 0; yy--)
                        if (column[yy] == lava){
                            top = yy;
                            break;
                        }

                    lavaTops[c] = top;
                }

                any |= lavaTops[c] >= y - reach;
            }

            if (!any) return 0;
            int best = 0;
            for (int cx = x0; cx <= x1; cx++)
            for (int cz = z0; cz <= z1; cz++){
                int c = cx * N + cz;
                if (lavaTops[c] < y - reach) continue;
                ushort* column = v + c * H;
                for (int dy = -reach; dy <= reach; dy++){
                    int yy = y + dy;
                    if (yy < 0 || yy > level || column[yy] != lava) continue;
                    int d = math.max(math.max(math.abs(cx - x), math.abs(cz - z)), math.abs(dy));
                    if (best == 0 || d < best) best = d;
                }
            }

            return best;
        }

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

        /// <summary>The voxels of a column word on a face <paramref name="want" /> asks for.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Candidates(uint want, ulong f1, ulong f2, ulong f3, ulong k1, ulong k2, ulong k3, ulong side, ulong lowSide){
            ulong cand = 0;
            if ((want & WantFloor1) != 0) cand |= f1;
            if ((want & WantFloor2) != 0) cand |= f2;
            if ((want & WantFloor3) != 0) cand |= f3;
            if ((want & WantCeiling1) != 0) cand |= k1;
            if ((want & WantCeiling2) != 0) cand |= k2;
            if ((want & WantCeiling3) != 0) cand |= k3;
            if ((want & WantWall) != 0) cand |= side;
            if ((want & WantLowWall) != 0) cand |= lowSide;
            return cand;
        }

        /// <summary>Bit y set where bit y + <paramref name="d" /> of the column is set (the word above carries in).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Up(ulong word, ulong above, int d){
            return (word >> d) | (above << (64 - d));
        }

        /// <summary>Bit y set where bit y − <paramref name="d" /> of the column is set (the word below carries in).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Down(ulong word, ulong below, int d){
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
        ///     The rimstone terraces' rims: every voxel <see cref="RimstonePass" /> recorded that is still solid, in the rimstone
        ///     voxel, or the sinter voxel for a volcanic cave's hot pools. A hot pool's sinter also crusts the floor round its
        ///     rim (beside a rim voxel open to the air above: the floor's top rock host in the four columns beside it, level with
        ///     it or at most <see cref="ApronDrop" /> under it, so the crust never climbs a wall).
        /// </summary>
        private static void Rims(ushort* v, in WorldGenConfig worldGen, ref DensityChunkBuffers b, ref CaveWorkCounters counters){
            ushort rim = worldGen.Caves.RimstoneVoxel, sinter = worldGen.Caves.SinterVoxel;
            if (rim == 0) return;
            for (int i = 0; i < b.RimVoxelCount; i++){
                int record = b.RimVoxels[i], at = record & ~RimstonePass.SinterBit;
                ushort id = v[at];
                if (id == 0 || id == worldGen.WaterVoxel || id == worldGen.Caves.LavaVoxel) continue;
                bool hot = (record & RimstonePass.SinterBit) != 0 && sinter != 0;
                v[at] = hot ? sinter : rim;
                counters.RimVoxels++;
                if (hot && at % H < H - 1 && v[at + 1] == 0) Apron(v, worldGen.Caves.DressHost, sinter, at, ref counters);
            }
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
