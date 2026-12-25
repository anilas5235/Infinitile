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
    ///     P8c (WorldGen v2 §10.19): what stands and hangs in the caves, after the flora: speleothems (DEC-579), the plants and
    ///     glow-worms of the mossy caves (DEC-580), plants and snow drifts near the mouths (AD-113, DEC-942), and on volcanic
    ///     floors the columnar basalt fields (DEC-940) and the ash in the hollows (DEC-941).
    ///     <list type="bullet">
    ///         <item>
    ///             It reads the finished voxels: the air under a column's top as bits (<see cref="Air" />), so water, lava, seals,
    ///             ponds and plants are what they are, and each part sees what the parts before it took. Everything goes into air, except the column fields and the ash,
    ///             which take the floor's rock too.
    ///         </item>
    ///         <item>
    ///             Everything stands on, under or beside a voxel that may carry it (<see cref="CaveDecorConfig.Support" />):
    ///             rock, an ore, or a voxel the dressing of that cave biome writes.
    ///         </item>
    ///         <item>
    ///             Columns, clusters and drifts lie wholly inside the chunk. Where a column's plan would cross the chunk's edge
    ///             stands a pair of cones instead, whose length every column of voxels finds from its own storey and the
    ///             plan's position, so both chunks build their half of it alike. The rest is decided voxel by voxel from its
    ///             own column and position. The open sky, a wall and a hollow are read inside the chunk only.
    ///         </item>
    ///     </list>
    /// </summary>
    public static unsafe class CaveDecor{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Words = DensityChunkBuffers.CarveFlipWords;
        private const int CellColumns = DensityLayout.CellColumns;

        /// <summary>The largest radius of a column.</summary>
        public const int MaxRadius = 5;

        /// <summary>The most threads of a glow-worm colony, and how far they hang from its centre.</summary>
        public const int MaxThreads = 32, ColonyReach = 4;

        /// <summary>The most plant rows the pass reads; the settings reject more.</summary>
        internal const int MaxPlants = 32;

        /// <summary>The least air between a floor and a ceiling that a column joins, and the most; over it stand pairs of cones.</summary>
        public const int MinGap = 3, MaxGap = 20;

        /// <summary>How far a column's own floor or ceiling may lie off the centre's.</summary>
        private const int MaxStep = 4;

        /// <summary>How far from a place near a mouth the open sky is, for plants and for snow drifts, and how deep under its column's top it lies at most.</summary>
        public const int MouthReach = 6, DriftReach = 10, MouthDepth = 13;

        /// <summary>The columns along one side of a snow drift's cell.</summary>
        internal const int DriftCell = 8;

        /// <summary>The columns along one side of a glow-worm colony's cell.</summary>
        public const int ColonyCell = 12;

        /// <summary>The most ash a chunk holds.</summary>
        private const int MaxAsh = 2048;

        private const int GroundFaces = 0, CeilingFaces = 1, WallFaces = 2;

        /// <summary>What the parts share for one chunk.</summary>
        private struct Work{
            public ushort* Voxels;
            public ulong* Air;
            public byte* Support;

            /// <summary>The top of every column; over it lies the open sky.</summary>
            public short* Tops;

            public int Supports, WordCount;
            public int2 Origin;
            public uint Seed;
            public ushort Lava;

            /// <summary>The cave highlight at the chunk, if any: no great columns of this pass stand in its room (a dome has its own, <see cref="HighlightDress" />).</summary>
            public HighlightShapes.Space Highlight;

            public bool HasHighlight;

            /// <summary>How many times the usual clusters hang and stand in the storey: more in a dripstone dome.</summary>
            public readonly float Clusters(int x, int z, int low, int high){
                return HasHighlight && Highlight.Kind == HighlightKind.DripstoneDome && InHighlight(x, z, low, high) ? HighlightDress.DomeClusters : 1f;
            }

            /// <summary>Whether the storey from <paramref name="low" /> to <paramref name="high" /> over a place in or beside the chunk lies in the highlight's room.</summary>
            public readonly bool InHighlight(int x, int z, int low, int high){
                return HasHighlight && low < Highlight.Top && high > Highlight.Foot && Highlight.At(Origin.x + x, Origin.y + z, out HighlightShapes.Column column) && column.Room;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly bool Carries(int c, int y, int bits){
                ushort id = Voxels[c * H + y];
                return id < Supports && (Support[id] & bits) != 0;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly bool IsAir(int c, int y){
                return (Air[c * Words + (y >> 6)] >> (y & 63) & 1UL) != 0;
            }

            /// <summary>Whether the voxel is cave air or lies in the open sky.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly bool IsOpen(int c, int y){
                return y > Tops[c] || IsAir(c, y);
            }

            /// <summary>Writes a voxel into air; from then on it counts as taken for the parts after it.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly void Put(int c, int y, ushort id){
                Voxels[c * H + y] = id;
                Air[c * Words + (y >> 6)] &= ~(1UL << (y & 63));
            }

            /// <summary>The storey of column <paramref name="c" /> with air at <paramref name="y" />: its lowest air voxel and the rock over it.</summary>
            public readonly bool Storey(int c, int y, out int low, out int high){
                low = high = 0;
                if (y < 1 || y >= H - 1 || !IsAir(c, y)) return false;
                ulong* a = Air + c * Words;
                int w = y >> 6;
                ulong rock = ~a[w] & (~0UL << (y & 63));
                while (rock == 0 && w + 1 < Words) rock = ~a[++w];
                high = w * 64 + math.tzcnt(rock);
                w = y >> 6;
                rock = ~a[w] & (~0UL >> (63 - (y & 63)));
                while (rock == 0 && w > 0) rock = ~a[--w];
                low = w * 64 + 64 - math.lzcnt(rock);
                return true;
            }

            /// <summary>Whether lava lies under the storey whose lowest air voxel is <paramref name="low" />: nothing grows over it.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly bool OverLava(int c, int low){
                return Lava != 0 && low > 0 && Voxels[c * H + low - 1] == Lava;
            }

            /// <summary>The next storey of column <paramref name="c" /> from <paramref name="from" /> up.</summary>
            public readonly bool Next(int c, int from, out int low, out int high){
                low = high = 0;
                ulong* a = Air + c * Words;
                int w = from >> 6;
                if (w >= WordCount) return false;
                ulong air = a[w] & (~0UL << (from & 63));
                while (air == 0){
                    if (++w >= WordCount) return false;
                    air = a[w];
                }

                return Storey(c, w * 64 + math.tzcnt(air), out low, out high);
            }

            /// <summary>Fills the air of column <paramref name="c" /> from <paramref name="from" /> up to under <paramref name="to" />.</summary>
            public readonly void Fill(int c, int from, int to, ushort id){
                for (int y = from; y < to; y++)
                    if (Voxels[c * H + y] == 0)
                        Put(c, y, id);
            }
        }

        internal static void Run(NativeArray<ushort> voxels, in WorldGenConfig worldGen, in DensityTerrainGraph terrain, int2 origin, ref DensityChunkBuffers b, int topY,
            ref CaveWorkCounters counters){
            CaveDecorConfig decor = worldGen.Caves.Decor;
            if (!decor.Enabled || !worldGen.Caves.Dressing) return;
            uint seed = worldGen.Seed;
            bool anyBiome = CaveDressing.AnyBiome(b.CaveBiomes);
            byte* cut = stackalloc byte[CellColumns * CellColumns];
            // The speleothem row of each biome.
            CaveSpeleothemDef* speleothems = (CaveSpeleothemDef*)decor.Speleothems.GetUnsafeReadOnlyPtr();
            int* rowOf = stackalloc int[CaveBiomes.Count];
            for (int k = 0; k < CaveBiomes.Count; k++) rowOf[k] = -1;
            for (int i = 0; i < decor.Speleothems.Length; i++)
                if (speleothems[i].Biome < CaveBiomes.Count)
                    rowOf[speleothems[i].Biome] = i;
            bool stoneColumn = rowOf[0] >= 0 && Hash.Hash01(origin.x, origin.y, seed, HashSalts.CaveDecor + 10) < decor.StoneColumnChance;

            // The humid land of the mouths' plants: the weight of the mossy caves per biome cell column.
            float* humid = stackalloc float[CaveBiomes.CellsXZ * CaveBiomes.CellsXZ];
            bool anyHumid = false;
            CavePlantDef* plants = (CavePlantDef*)decor.Plants.GetUnsafeReadOnlyPtr();
            int plantCount = math.min(decor.Plants.Length, MaxPlants);
            uint has = Has(b.CaveBiomes);
            bool mouthPlants = false;
            for (int i = 0; i < plantCount; i++) mouthPlants |= plants[i].NearMouth != 0;
            if (mouthPlants) anyHumid = Humid(terrain, b.Lattice, humid);
            if (!anyBiome && !anyHumid && !stoneColumn) return;
            if (!CaveDressing.Columns(ref b, cut)) return;

            Work w = new(){
                Voxels = (ushort*)voxels.GetUnsafePtr(), Air = b.DressMasks, Support = (byte*)decor.Support.GetUnsafeReadOnlyPtr(), Supports = decor.Support.Length,
                WordCount = math.min(Words, (topY >> 6) + 1), Origin = origin, Seed = seed, Lava = worldGen.Caves.LavaVoxel
            };
            short* tops = stackalloc short[N * N];
            w.Tops = tops;
            w.HasHighlight = HighlightDress.Near(ref b, origin, MaxRadius, out w.Highlight);
            if (!Air(ref w, ref b, cut, topY, tops)) return;
            if (w.HasHighlight && w.Highlight.Kind == HighlightKind.CrystalCave) LeaveOut(w);
            for (int i = 0; i < b.SeaRoomCount; i++)
                if (b.SeaRooms[i].Kind == SeaCaveKind.Surf && b.SeaRooms[i].Room)
                    LeaveOut(w, b.SeaRooms[i]);
            for (int i = 0; i < b.TubeSegmentCount; i++)
                if (b.Features[b.TubeSegments[i].Owner].Activity == VolcanoShapes.Active)
                    LeaveOut(w, b.TubeSegments[i], b.Heightmap);
            // The mouths' rows cost nothing where no cave meets the open sky.
            bool mouths = (anyHumid || (has >> (int)CaveBiome.Ice & 1u) != 0) && Mouths(w, ref b);
            anyHumid &= mouths;
            if (!anyBiome && !anyHumid && !stoneColumn) return;

            byte* uniform = stackalloc byte[CaveBiomes.Cells];
            CaveDressing.Uniform(b.CaveBiomes, uniform);
            AquiferPass.WarpBox* boxes = stackalloc AquiferPass.WarpBox[CaveDressing.BiomeReader.BoxCount];
            CaveDressing.BiomeReader reader = new(){ Cells = b.CaveBiomes, UniformCells = uniform, Boxes = boxes, Chunk = origin, Seed = seed, Any = anyBiome };
            bool mossy = (has >> (int)CaveBiome.Mossy & 1u) != 0, ice = (has >> (int)CaveBiome.Ice & 1u) != 0, volcanic = (has >> (int)CaveBiome.Volcanic & 1u) != 0;
            bool drifts = ice && mouths && decor.DriftLayer != 0 && decor.DriftBlock != 0 && decor.DriftChance > 0f;

            // The lowest top within reach: over it the place sees the sky there.
            short* open = stackalloc short[N * N], openFar = stackalloc short[drifts ? N * N : 1];
            if (anyHumid) Lowest(tops, MouthReach, open);
            if (drifts) Lowest(tops, DriftReach, openFar);

            CaveDressing.ColumnNoise patch = new(){
                Lattice = CaveDressing.Lattice.Of(worldGen.Caves.DressPatchCell, math.max(2, worldGen.Caves.DressPatchCell / 2), seed, HashSalts.CaveDressPatch, origin)
            };
            if (volcanic && (decor.Column != 0 || decor.Ash != 0)) Floors(w, decor, uniform, ref reader, ref patch, cut, ref counters);
            Speleothems(w, speleothems, rowOf, stoneColumn, anyBiome, ref reader, cut, ref counters);
            if (drifts) Drifts(w, decor, tops, openFar, ref reader, ref counters);
            if (mossy && decor.GlowWorm != 0) GlowWorms(w, decor, worldGen.WaterVoxel, ref reader, ref counters);
            if (plantCount > 0 && (anyBiome || anyHumid)) Plants(w, plants, plantCount, uniform, humid, anyHumid, tops, open, ref reader, ref patch, cut, ref counters);
            patch.Lattice.Dispose();
        }

        /// <summary>The biomes of the padded store as bits.</summary>
        private static uint Has(byte* cells){
            uint has = 0;
            for (int i = 0; i < CaveBiomes.PaddedCells; i++) has |= 1u << cells[i];
            return has;
        }

        /// <summary>The weight of the mossy caves' climate at the centre of each biome cell column; false where it is 0 everywhere.</summary>
        private static bool Humid(in DensityTerrainGraph terrain, float* lattice, float* humid){
            int slot = terrain.CaveBiomes.Mossy;
            if (!terrain.CaveBiomes.IsCreated) return false;
            const int size = DensityLayout.LatticeSize, plane = size * size, step = CaveBiomes.Cell / Graph.GraphLimits.LatticeStride;
            const int first = DensityLayout.Padding / Graph.GraphLimits.LatticeStride + step / 2;
            bool any = false;
            for (int x = 0; x < CaveBiomes.CellsXZ; x++)
            for (int z = 0; z < CaveBiomes.CellsXZ; z++){
                float v = lattice[slot * plane + (first + step * z) * size + first + step * x];
                humid[x * CaveBiomes.CellsXZ + z] = v;
                any |= v > 0f;
            }

            return any;
        }

        /// <summary>
        ///     The air under the top of every column the cut visited as bits, 0 in the others, and the tops of all columns: the
        ///     highest voxel left of the ground after the cut, or the water of a pond or a spring in it; the sea over it does
        ///     not count. False without such air.
        /// </summary>
        private static bool Air(ref Work w, ref DensityChunkBuffers b, byte* cut, int topY, short* tops){
            ulong any = 0;
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int c = x * N + z;
                ulong* air = w.Air + c * Words;
                for (int k = 0; k < Words; k++) air[k] = 0;
                ushort* v = w.Voxels + c * H;
                bool visited = cut[(z >> 2) * CellColumns + (x >> 2)] == 1;
                int top = visited ? CaveDressing.ColumnTop(ref b, c, topY) : b.Heightmap[c];
                while (top > 0 && v[top] == 0) top--;
                tops[c] = (short)top;
                if (!visited || top <= 0) continue;
                int last = top >> 6;
                for (int k = 0; k <= last; k++) air[k] = Empty(v + k * 64);
                air[last] &= ~0UL >> (63 - (top & 63));
                air[0] &= ~0UL << (CavePass.FloorY + 1);
                for (int k = 0; k <= last; k++) any |= air[k];
            }

            return any != 0;
        }

        /// <summary>Takes the air of a crystal cave out: its crystals stand alone.</summary>
        private static void LeaveOut(in Work w){
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                if (!w.Highlight.At(w.Origin.x + x, w.Origin.y + z, out HighlightShapes.Column column) || !column.Room) continue;
                ulong* air = w.Air + (x * N + z) * Words;
                for (int y = math.max(0, (int)w.Highlight.Foot - 1); y <= math.min(H - 1, column.High + 1); y++) air[y >> 6] &= ~(1UL << (y & 63));
            }
        }

        /// <summary>Takes the air of a surf cave out: it is the sea's, not the cave biome's. Its way inland stays.</summary>
        private static void LeaveOut(in Work w, in SeaCaveShapes.Space s){
            SeaCavePass.Box(s, w.Origin, 0, out int2 lo, out int2 hi);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                if (!s.At(w.Origin.x + x, w.Origin.y + z, out SeaCaveShapes.Column column) || !column.Room) continue;
                ulong* air = w.Air + (x * N + z) * Words;
                for (int k = 0; k < Words; k++)
                    for (ulong bits = air[k]; bits != 0; bits &= bits - 1){
                        int y = (k << 6) + math.tzcnt(bits);
                        if (y > column.High) break;
                        if (y >= column.Low && s.TakesRoom(column, y)) air[k] &= ~(1UL << (y & 63));
                    }
            }
        }

        /// <summary>Takes the air of a lava tube under an active volcano out: nothing grows there, and its tips are <see cref="TubeDress" />'s.</summary>
        private static void LeaveOut(in Work w, in LavaTubes.Segment tube, short* tops){
            tube.Bounds(H, out int3 lo, out int3 hi);
            for (int x = math.max(0, lo.x - w.Origin.x); x <= math.min(N - 1, hi.x - w.Origin.x); x++)
            for (int z = math.max(0, lo.z - w.Origin.y); z <= math.min(N - 1, hi.z - w.Origin.y); z++){
                int c = x * N + z;
                for (int y = math.max(0, lo.y); y <= math.min(hi.y, tops[c]); y++)
                    if (w.IsAir(c, y) && tube.Contains(w.Origin.x + x, y, w.Origin.y + z, tops[c]))
                        w.Air[c * Words + (y >> 6)] &= ~(1UL << (y & 63));
            }
        }

        /// <summary>Whether a cave opens to the sky in the chunk: a column cut from its top, or air beside a lower column's sky.</summary>
        private static bool Mouths(in Work w, ref DensityChunkBuffers b){
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int c = x * N + z, high = -1;
                ulong* air = w.Air + c * Words;
                for (int k = w.WordCount - 1; k >= 0 && high < 0; k--)
                    if (air[k] != 0)
                        high = k * 64 + 63 - math.lzcnt(air[k]);
                if (high < 0) continue;
                if (w.Tops[c] < b.Heightmap[c]) return true;
                if (x > 0 && high > w.Tops[c - N] || x < N - 1 && high > w.Tops[c + N] || z > 0 && high > w.Tops[c - 1] || z < N - 1 && high > w.Tops[c + 1]) return true;
            }

            return false;
        }

        /// <summary>The air among 64 voxels as bits.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Empty(ushort* v){
            ulong bits = 0;
            if (Sse2.IsSse2Supported){
                Unity.Burst.Intrinsics.v128 zero = Sse2.setzero_si128();
                for (int k = 0; k < 4; k++)
                    bits |= (ulong)(uint)Sse2.movemask_epi8(Sse2.packs_epi16(Sse2.cmpeq_epi16(Sse2.loadu_si128(v + k * 16), zero),
                        Sse2.cmpeq_epi16(Sse2.loadu_si128(v + k * 16 + 8), zero))) << (k * 16);
                return bits;
            }

            for (int k = 0; k < 64; k++) bits |= v[k] == 0 ? 1UL << k : 0UL;
            return bits;
        }

        /// <summary>Per column the lowest of the tops within <paramref name="reach" /> columns along x and z, inside the chunk.</summary>
        private static void Lowest(short* tops, int reach, short* lowest){
            short* along = stackalloc short[N * N];
            for (int x = 0; x < N; x++){
                int from = math.max(0, x - reach), to = math.min(N - 1, x + reach);
                for (int z = 0; z < N; z++) along[x * N + z] = tops[from * N + z];
                for (int k = from + 1; k <= to; k++)
                    for (int z = 0; z < N; z++)
                        along[x * N + z] = along[x * N + z] < tops[k * N + z] ? along[x * N + z] : tops[k * N + z];
            }

            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int from = math.max(0, z - reach), to = math.min(N - 1, z + reach);
                short low = along[x * N + from];
                for (int k = from + 1; k <= to; k++) low = low < along[x * N + k] ? low : along[x * N + k];
                lowest[x * N + z] = low;
            }
        }

        // ------------------------------------------------------------------------------------------------------------
        // The floors of volcanic caves
        // ------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     The column fields: in the patch noise's high patches the floor turns to columns, each 0…2 blocks high from a
        ///     value noise of 4 blocks and its own roll. The ash: a floor with rock at most four blocks off on three or four of
        ///     its sides, where the noise lies between the ash's and the fields' limit; a side that leaves the chunk counts as open. Its own ground does not fall away on any side.
        /// </summary>
        private static void Floors(in Work w, in CaveDecorConfig decor, byte* uniform, ref CaveDressing.BiomeReader reader, ref CaveDressing.ColumnNoise patch, byte* cut,
            ref CaveWorkCounters counters){
            uint* wants = stackalloc uint[CaveBiomes.Count];
            for (int k = 0; k < CaveBiomes.Count; k++) wants[k] = k == (int)CaveBiome.Volcanic ? 1u : 0u;
            ulong* asked = stackalloc ulong[Words * CaveDressing.Faces];
            // The ash of the chunk, and the rock it took.
            int* ashAt = stackalloc int[MaxAsh];
            ushort* ashOver = stackalloc ushort[MaxAsh];
            int ash = 0;
            for (int cx = 0; cx < CellColumns; cx++)
            for (int cz = 0; cz < CellColumns; cz++){
                if (cut[cz * CellColumns + cx] != 1) continue;
                CaveDressing.Asked(uniform + CaveBiomes.Index(cx >> 1, 0, cz >> 1), wants, 1u, w.WordCount, asked);
                reader.Next();
                for (int x = cx * 4; x < cx * 4 + 4; x++)
                for (int z = cz * 4; z < cz * 4 + 4; z++){
                    int c = x * N + z;
                    patch.Column(w.Origin.x + x, w.Origin.y + z);
                    for (int k = 0; k < w.WordCount; k++){
                        ulong* air = w.Air + c * Words;
                        ulong floors = air[k] & ~CaveDressing.Down(air[k], k > 0 ? air[k - 1] : 0, 1) & asked[k * CaveDressing.Faces];
                        if (floors == 0) continue;
                        ulong hollow = Hollow(w, x, z, k);
                        for (; floors != 0; floors &= floors - 1){
                            int y = k * 64 + math.tzcnt(floors);
                            // A floor one block thick would show the columns from below.
                            if (w.IsAir(c, y - 2) || !w.Carries(c, y - 1, CaveDecorConfig.Field) || reader.At(x, y - 1, z) != CaveBiome.Volcanic) continue;
                            uint roll = Hash.Hash32(w.Origin.x + x, y, w.Origin.y + z, w.Seed, HashSalts.CaveDecor + 8);
                            float value = patch.At(y - 1) + ((roll & 0xFFFF) * (1f / 65536f) - .5f) * CaveDressing.Fray;
                            if (decor.Column != 0 && value > decor.ColumnPatchMin){
                                w.Storey(c, y, out int low, out int high);
                                float step = Smooth(w.Origin.x + x, w.Origin.y + z, w.Seed) * 2.4f + (roll >> 16) * (1.1f / 65536f) - .25f;
                                int raised = math.clamp((int)math.floor(step), 0, math.clamp(high - low - 3, 0, 2));
                                w.Voxels[c * H + y - 1] = decor.Column;
                                w.Fill(c, y, y + raised, decor.Column);
                                counters.FieldColumns++;
                            }
                            else if (decor.Ash != 0 && (hollow >> (y & 63) & 1UL) != 0 && !Drops(w, x, z, y - 1) && value > decor.AshPatchMin && value < decor.ColumnPatchMin - .15f){
                                if (ash == MaxAsh) continue;
                                ashAt[ash] = c * H + y - 1;
                                ashOver[ash++] = w.Voxels[c * H + y - 1];
                            }
                        }
                    }
                }
            }

            // Only patches: a place with fewer than two others round it stays rock, at the chunk's edge with none.
            for (int i = 0; i < ash; i++) w.Voxels[ashAt[i]] = decor.Ash;
            byte* lone = stackalloc byte[math.max(1, ash)];
            for (int i = 0; i < ash; i++){
                int c = ashAt[i] / H, x = c / N, z = c % N, round = 0;
                bool edge = x == 0 || z == 0 || x == N - 1 || z == N - 1;
                for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    if ((dx != 0 || dz != 0) && x + dx >= 0 && z + dz >= 0 && x + dx < N && z + dz < N && w.Voxels[ashAt[i] + (dx * N + dz) * H] == decor.Ash)
                        round++;
                lone[i] = round < (edge ? 1 : 2) ? (byte)1 : (byte)0;
            }

            for (int i = 0; i < ash; i++)
                if (lone[i] != 0) w.Voxels[ashAt[i]] = ashOver[i];
                else counters.AshVoxels++;
        }

        /// <summary>Whether the ground falls away beside the floor voxel: ash lies in the bottom of a hollow, never on a step.</summary>
        private static bool Drops(in Work w, int x, int z, int y){
            int c = x * N + z;
            return x > 0 && w.IsOpen(c - N, y) || x < N - 1 && w.IsOpen(c + N, y) || z > 0 && w.IsOpen(c - 1, y) || z < N - 1 && w.IsOpen(c + 1, y);
        }

        /// <summary>Per voxel of word <paramref name="k" /> whether rock stands within four blocks on at least three of the four sides.</summary>
        private static ulong Hollow(in Work w, int x, int z, int k){
            ulong a = Side(w, x, z, -1, 0, k), b = Side(w, x, z, 1, 0, k), c = Side(w, x, z, 0, -1, k), d = Side(w, x, z, 0, 1, k);
            return a & b & (c | d) | c & d & (a | b);
        }

        private static ulong Side(in Work w, int x, int z, int dx, int dz, int k){
            ulong open = ~0UL;
            for (int s = 1; s <= 4; s++){
                int nx = x + dx * s, nz = z + dz * s;
                if (nx < 0 || nz < 0 || nx >= N || nz >= N) break;
                int n = nx * N + nz, sky = w.Tops[n] + 1 - k * 64;
                open &= w.Air[n * Words + k] | (sky >= 64 ? 0UL : sky <= 0 ? ~0UL : ~0UL << sky);
            }

            return ~open;
        }

        /// <summary>A value noise (0…1) of 4 blocks over the columns.</summary>
        private static float Smooth(int x, int z, uint seed){
            int kx = x >> 2, kz = z >> 2;
            float tx = math.smoothstep(0f, 1f, ((x & 3) + .5f) * .25f), tz = math.smoothstep(0f, 1f, ((z & 3) + .5f) * .25f);
            const uint salt = HashSalts.CaveDecor + 9;
            return math.lerp(math.lerp(Hash.Hash01(kx, kz, seed, salt), Hash.Hash01(kx + 1, kz, seed, salt), tx),
                math.lerp(Hash.Hash01(kx, kz + 1, seed, salt), Hash.Hash01(kx + 1, kz + 1, seed, salt), tx), tz);
        }

        // ------------------------------------------------------------------------------------------------------------
        // Speleothems
        // ------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     One hashed column per 4 × 4 columns looks at each of its storeys: first all columns and pairs of cones, then the
        ///     clusters on ceilings and floors, which keep off what stands there. Caves without a biome get one column in a
        ///     chunk that rolled <paramref name="stoneColumn" /> and nothing else.
        /// </summary>
        private static void Speleothems(in Work w, CaveSpeleothemDef* rows, int* rowOf, bool stoneColumn, bool anyBiome, ref CaveDressing.BiomeReader reader, byte* cut,
            ref CaveWorkCounters counters){
            if (!anyBiome && !stoneColumn) return;
            if (stoneColumn) StoneColumn(w, rows, rowOf, ref reader, cut, ref counters);
            if (!anyBiome) return;
            BorderCones(w, rows, rowOf, ref reader, ref counters);
            for (int pass = 0; pass < 2; pass++)
            for (int cx = 0; cx < CellColumns; cx++)
            for (int cz = 0; cz < CellColumns; cz++){
                if (cut[cz * CellColumns + cx] != 1) continue;
                uint pick = Hash.Hash32(w.Origin.x + cx * 4, w.Origin.y + cz * 4, w.Seed, HashSalts.CaveDecor);
                int x = cx * 4 + (int)(pick & 3u), z = cz * 4 + (int)(pick >> 2 & 3u), c = x * N + z;
                int size = Radius(Hash.Hash32(w.Origin.x + x, w.Origin.y + z, w.Seed, HashSalts.CaveDecor + 11));
                bool crosses = Crosses(x, z, size);
                reader.Next();
                for (int from = 0; w.Next(c, from, out int low, out int high); from = high){
                    if (high - low < MinGap) continue;
                    int floor = (int)reader.At(x, low - 1, z), ceiling = (int)reader.At(x, high, z);
                    uint roll = Hash.Hash32(w.Origin.x + x, low, w.Origin.y + z, w.Seed, HashSalts.CaveDecor + 1);
                    float column = (roll & 0xFFFF) * (1f / 65536f), cluster = (roll >> 16) * (1f / 65536f);
                    uint shape = Hash.Mix(roll ^ 0x9E3779B9u);
                    int row = rowOf[floor];
                    if (pass == 0){
                        if (!crosses && floor != 0 && row >= 0 && column < rows[row].ColumnChance && !w.InHighlight(x, z, low, high)) Column(w, rows[row], x, z, low, high, size, shape, ref counters);
                        continue;
                    }

                    float many = w.Clusters(x, z, low, high);
                    row = rowOf[ceiling];
                    if (row >= 0 && cluster < many * rows[row].ClusterChance) Cluster(w, rows[row], x, z, low, high, true, Hash.Mix(shape ^ 0x85EBCA6Bu), ref counters);
                    row = rowOf[floor];
                    if (row >= 0 && 1f - cluster < many * rows[row].ClusterChance * .5f) Cluster(w, rows[row], x, z, low, high, false, Hash.Mix(shape ^ 0xC2B2AE35u), ref counters);
                }
            }
        }

        /// <summary>
        ///     The one column of a chunk in its caves without a biome: the first that fits, over the places in a hashed order,
        ///     so it stands on no side of the chunk more often than on another.
        /// </summary>
        private static void StoneColumn(in Work w, CaveSpeleothemDef* rows, int* rowOf, ref CaveDressing.BiomeReader reader, byte* cut, ref CaveWorkCounters counters){
            const int places = CellColumns * CellColumns;
            uint order = Hash.Hash32(w.Origin.x, w.Origin.y, w.Seed, HashSalts.CaveDecor + 10);
            // An odd step visits every one of the places, whose number is a power of two.
            uint first = order >> 8, step = order >> 16 | 1u;
            for (uint k = 0; k < places; k++){
                int cell = (int)((first + k * step) % places), cx = cell % CellColumns, cz = cell / CellColumns;
                if (cut[cell] != 1) continue;
                uint pick = Hash.Hash32(w.Origin.x + cx * 4, w.Origin.y + cz * 4, w.Seed, HashSalts.CaveDecor);
                int x = cx * 4 + (int)(pick & 3u), z = cz * 4 + (int)(pick >> 2 & 3u), c = x * N + z;
                int size = Radius(Hash.Hash32(w.Origin.x + x, w.Origin.y + z, w.Seed, HashSalts.CaveDecor + 11));
                reader.Next();
                for (int from = 0; w.Next(c, from, out int low, out int high); from = high){
                    if (high - low < MinGap || reader.At(x, low - 1, z) != 0 || w.InHighlight(x, z, low, high)) continue;
                    uint shape = Hash.Mix(Hash.Hash32(w.Origin.x + x, low, w.Origin.y + z, w.Seed, HashSalts.CaveDecor + 1) ^ 0x9E3779B9u);
                    if (Column(w, rows[rowOf[0]], x, z, low, high, size, shape, ref counters)) return;
                }
            }
        }

        /// <summary>The radius of a column from the roll of its place: most are thin.</summary>
        private static int Radius(uint place){
            float u = (place >> 16 & 0xFF) * (1f / 256f);
            return 1 + (int)(u * u * MaxRadius);
        }

        /// <summary>Whether the plan of a column at a place in or beside the chunk crosses an edge of the chunk it stands in.</summary>
        private static bool Crosses(int x, int z, int radius){
            int ix = x & (N - 1), iz = z & (N - 1);
            return math.min(math.min(ix, iz), math.min(N - 1 - ix, N - 1 - iz)) < radius;
        }

        /// <summary>
        ///     The columns whose plan crosses an edge of the chunk, its own and those of the chunks beside it: a pair of cones in
        ///     every storey of the place. Each column of voxels takes its lengths from its own storey, biome and distance alone and
        ///     leaves three blocks of air, so nothing across the edge has to be known and no way is closed.
        /// </summary>
        private static void BorderCones(in Work w, CaveSpeleothemDef* rows, int* rowOf, ref CaveDressing.BiomeReader reader, ref CaveWorkCounters counters){
            const int beside = (MaxRadius + 3) / 4;
            float most = 0f;
            for (int k = 0; k < CaveBiomes.Count; k++)
                if (rowOf[k] >= 0 && rows[rowOf[k]].Block != 0)
                    most = math.max(most, rows[rowOf[k]].ColumnChance);
            for (int cx = -beside; cx < CellColumns + beside; cx++)
            for (int cz = -beside; cz < CellColumns + beside; cz++){
                uint pick = Hash.Hash32(w.Origin.x + cx * 4, w.Origin.y + cz * 4, w.Seed, HashSalts.CaveDecor);
                int x = cx * 4 + (int)(pick & 3u), z = cz * 4 + (int)(pick >> 2 & 3u);
                uint place = Hash.Hash32(w.Origin.x + x, w.Origin.y + z, w.Seed, HashSalts.CaveDecor + 11);
                float chance = (place & 0xFFFF) * (1f / 65536f), u = (place >> 24) * (1f / 256f);
                if (chance >= most) continue;
                int size = Radius(place);
                if (!Crosses(x, z, size) || x + size < 0 || z + size < 0 || x - size >= N || z - size >= N) continue;
                bool built = false;
                for (int px = math.max(0, x - size); px <= math.min(N - 1, x + size); px++)
                for (int pz = math.max(0, z - size); pz <= math.min(N - 1, z + size); pz++){
                    float d = Outline(w, x, z, px, pz, (int)(place & 0xFF), size);
                    if (d > size + .3f) continue;
                    int c = px * N + pz;
                    reader.Next();
                    for (int from = 0; w.Next(c, from, out int low, out int high); from = high){
                        int gap = high - low;
                        if (gap < 6 || w.InHighlight(x, z, low, high)) continue;
                        float t = math.pow(math.saturate(1f - d / (math.min(size, gap / 4 + 1) + .8f)), 1.3f), hang = math.min(size * 3 + 2 + (int)(place >> 27 & 7u), (gap - 3) * .55f);
                        int down = (int)math.round(hang * t), up = (int)math.round(math.min(hang * (.5f + .3f * u), (gap - 3) * .4f) * t);
                        int row = down > 0 ? rowOf[(int)reader.At(px, high, pz)] : -1;
                        bool centre = px == x && pz == z;
                        if (row >= 0 && rows[row].Block != 0 && size <= rows[row].MaxRadius && chance < rows[row].ColumnChance && w.Carries(c, high, 1 << rows[row].Biome)){
                            w.Fill(c, high - down, high, rows[row].Block);
                            if (centre && rows[row].Down.W != 0) Pieces(w, rows[row].Down, c, high - down - 1, -1, math.min(2, gap - down - up - 3), ref counters);
                            built = true;
                        }

                        row = up > 0 ? rowOf[(int)reader.At(px, low - 1, pz)] : -1;
                        if (row >= 0 && rows[row].Block != 0 && size <= rows[row].MaxRadius && chance < rows[row].ColumnChance && w.Carries(c, low - 1, 1 << rows[row].Biome)){
                            w.Fill(c, low, low + up, rows[row].Block);
                            built = true;
                        }
                    }
                }

                if (built) counters.SpeleoPairs++;
            }
        }

        /// <summary>The distance of a column of voxels from the middle of a plan, with an uneven outline.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Outline(in Work w, int x, int z, int px, int pz, int key, int radius){
            if (px == x && pz == z) return 0f;
            float wobble = Hash.Hash01(w.Origin.x + px, key, w.Origin.y + pz, w.Seed, HashSalts.CaveDecor + 2) - .5f;
            return math.sqrt((px - x) * (px - x) + (pz - z) * (pz - z)) + wobble * (radius <= 2 ? 1.2f : .7f);
        }

        /// <summary>
        ///     A column where floor and ceiling lie at most <see cref="MaxGap" /> apart, in the higher storeys only some, else a
        ///     pair of cones: thick at the rock, thinning to the joint or the tip. Each column of its plan starts at its own floor
        ///     and ceiling. The radius, at most <paramref name="size" />, shrinks until the way past it stays open on three sides;
        ///     false where none fits.
        /// </summary>
        private static bool Column(in Work w, in CaveSpeleothemDef row, int x, int z, int low, int high, int size, uint shape, ref CaveWorkCounters counters){
            int centre = x * N + z, gap = high - low, biome = 1 << row.Biome;
            // Without a block of its own a column is made of the floor's rock: never gravel, clay or an ore.
            if (!w.Carries(centre, low - 1, row.Block != 0 ? biome : CaveDecorConfig.Field) || !w.Carries(centre, high, biome)) return false;
            ushort block = row.Block != 0 ? row.Block : w.Voxels[centre * H + low - 1];
            bool joined = gap <= MaxGap && (gap < 9 || row.Block == 0 || (shape >> 24) < 154u);
            float u = (shape & 0xFF) * (1f / 256f), split = .35f + .3f * (shape >> 8 & 0xFF) * (1f / 256f);
            int edge = math.min(math.min(x, z), math.min(N - 1 - x, N - 1 - z));
            int radius = math.min(math.min(row.MaxRadius, size), math.min(edge, gap / 4 + 1));
            int joint = low + (int)math.round(gap * split), smallest = joined && gap <= 8 ? 0 : 1;
            for (; radius >= smallest; radius--)
                if (Passable(w, x, z, joint, radius))
                    break;
            if (radius < smallest) return false;

            // Half the width at the joint, and the cones' lengths.
            float waist = radius >= 3 ? 1.3f : .5f, hang = math.min(radius * 3 + 2 + (shape >> 16 & 7), gap * .45f), stand = hang * (.5f + .3f * u);
            for (int dx = -radius; dx <= radius; dx++)
            for (int dz = -radius; dz <= radius; dz++){
                int px = x + dx, pz = z + dz, c = px * N + pz;
                float wobble = Hash.Hash01(w.Origin.x + px, low, w.Origin.y + pz, w.Seed, HashSalts.CaveDecor + 2) - .5f;
                float d = Outline(w, x, z, px, pz, low, radius);
                if (d > radius + .3f || !w.Storey(c, joint, out int ownLow, out int ownHigh)) continue;
                float up, down;
                if (joined){
                    // How far from the joint, 0…1, the column is this wide.
                    float t = d <= waist ? 0f : math.pow(math.saturate((d - waist) / (radius + .8f - waist)), .42f);
                    up = joint + t * (high - joint);
                    down = joint - t * (joint - low);
                }
                else{
                    float t = math.pow(math.saturate(1f - d / (radius + .8f)), 1.3f);
                    up = high - hang * t + wobble;
                    down = low + stand * t + wobble;
                }

                if (math.abs(ownHigh - high) <= MaxStep && w.Carries(c, ownHigh, 0xFF)) w.Fill(c, math.max(ownLow, (int)math.ceil(up)), ownHigh, block);
                if (math.abs(ownLow - low) <= MaxStep && w.Carries(c, ownLow - 1, 0xFF)) w.Fill(c, ownLow, math.min(ownHigh, (int)math.floor(down)), block);
            }

            if (joined) counters.SpeleoColumns++;
            else{
                counters.SpeleoPairs++;
                // The tips of the cones, where the biome has pieces.
                if (row.Down.W != 0){
                    int y = high - 1;
                    while (y > low && w.Voxels[centre * H + y] != 0) y--;
                    Pieces(w, row.Down, centre, y, -1, 2, ref counters);
                    y = low;
                    while (y < high && w.Voxels[centre * H + y] != 0) y++;
                    Pieces(w, row.Up, centre, y, 1, 2, ref counters);
                }
            }

            return true;
        }

        /// <summary>Whether at least three sides stay open for three blocks past the radius; what lies outside the chunk counts as open.</summary>
        private static bool Passable(in Work w, int x, int z, int y, int radius){
            int sides = 0;
            for (int d = 0; d < 4; d++){
                int dx = d == 0 ? -1 : d == 1 ? 1 : 0, dz = d == 2 ? -1 : d == 3 ? 1 : 0;
                bool open = true;
                for (int k = 1; k <= radius + 3 && open; k++){
                    int nx = x + dx * k, nz = z + dz * k;
                    if (nx < 0 || nz < 0 || nx >= N || nz >= N) break;
                    open = w.IsOpen(nx * N + nz, y);
                }

                if (open) sides++;
            }

            return sides >= 3;
        }

        /// <summary>
        ///     A cluster of 3…8 tips within three blocks, longer in the middle, each under its own ceiling or on its own floor,
        ///     leaving at least three blocks of air.
        /// </summary>
        private static void Cluster(in Work w, in CaveSpeleothemDef row, int x, int z, int low, int high, bool hanging, uint shape, ref CaveWorkCounters counters){
            VoxelIds4 pieces = hanging ? row.Down : row.Up;
            if (pieces.W == 0) return;
            int tips = 3 + (int)(shape % 6u), placed = 0;
            for (int i = 0; i < tips; i++){
                uint h = Hash.Mix(shape + (uint)i * 0x9E3779B9u);
                float angle = (h & 0xFFFF) * (2f * math.PI / 65536f), away = i == 0 ? 0f : 1f + 2.4f * (h >> 16 & 0xFF) * (1f / 256f);
                int px = x + (int)math.round(math.cos(angle) * away), pz = z + (int)math.round(math.sin(angle) * away);
                // A tip that would hang across the edge comes back inside, so the edges get as many as the middle.
                px = px < 0 ? -1 - px : px >= N ? 2 * N - 1 - px : px;
                pz = pz < 0 ? -1 - pz : pz >= N ? 2 * N - 1 - pz : pz;
                int c = px * N + pz;
                bool found = false;
                int ownLow = 0, ownHigh = 0;
                for (int k = 0; k < 3 && !found; k++) found = w.Storey(c, hanging ? high - 1 - k : low + k, out ownLow, out ownHigh);
                if (!found || math.abs(hanging ? ownHigh - high : ownLow - low) > 3) continue;
                int length = math.clamp((int)math.round(4.3f - away - 1.8f * (h >> 24) * (1f / 256f)), 1, math.min(4, ownHigh - ownLow - 3));
                // Few lone stubs on the floor.
                if (!hanging && length == 1 && (h & 3u) != 0) continue;
                if (ownHigh - ownLow < 4 || !w.Carries(c, hanging ? ownHigh : ownLow - 1, 1 << row.Biome)) continue;
                if (Pieces(w, pieces, c, hanging ? ownHigh - 1 : ownLow, hanging ? -1 : 1, length, ref counters)) placed++;
            }

            if (placed > 0) counters.SpeleoClusters++;
        }

        /// <summary>Pointed pieces from <paramref name="y" /> on, away from the rock: one is a tip, two add the frustum, three the base, four the middle; false where the space is taken.</summary>
        private static bool Pieces(in Work w, in VoxelIds4 pieces, int c, int y, int step, int length, ref CaveWorkCounters counters){
            for (int i = 0; i < length; i++)
                if (y + i * step <= CavePass.FloorY || y + i * step >= H || w.Voxels[c * H + y + i * step] != 0)
                    return false;
            for (int i = 0; i < length; i++){
                int left = length - 1 - i;
                w.Put(c, y + i * step, left == 0 ? pieces.W : left == 1 ? pieces.Z : i == 0 ? pieces.X : pieces.Y);
                counters.SpeleoPieces++;
            }

            return true;
        }

        // ------------------------------------------------------------------------------------------------------------
        // Snow drifts
        // ------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     Snow drifts on the floors of ice caves near a mouth: mounds 5…9 across and at most two blocks high in steps of a
        ///     layer, a little higher against a wall. The snow evens out the steps of the floor only as far as
        ///     <see cref="DriftLayers(float,float,int)" /> lets it, so it lies on them and makes no wall. A drift that would cross the chunk's
        ///     edge moves inside at its full size.
        /// </summary>
        private static void Drifts(in Work w, in CaveDecorConfig decor, short* tops, short* open, ref CaveDressing.BiomeReader reader, ref CaveWorkCounters counters){
            // Snow lies on any rock, also where no ice decor grows.
            const int bits = 1 << (int)CaveBiome.Ice | CaveDecorConfig.Host;
            for (int cx = 0; cx < N / DriftCell; cx++)
            for (int cz = 0; cz < N / DriftCell; cz++){
                int2 place = DriftPlace(w.Origin, cx, cz, w.Seed, out float radius);
                int x = place.x, z = place.y, centre = x * N + z, reach = (int)math.floor(radius);
                reader.Next();
                for (int from = math.max(0, math.max(open[centre] + 1, tops[centre] - MouthDepth)); w.Next(centre, from, out int low, out int high); from = high){
                    if (low <= open[centre] || high - low < 3 || reader.At(x, low - 1, z) != CaveBiome.Ice || !w.Carries(centre, low - 1, bits)) continue;
                    uint roll = Hash.Hash32(w.Origin.x + x, low, w.Origin.y + z, w.Seed, HashSalts.CaveDecor + 7);
                    if ((roll & 0xFFFF) * (1f / 65536f) >= decor.DriftChance) continue;
                    float height = math.min(.6f + 1.3f * (roll >> 24) * (1f / 256f), radius * .5f);
                    for (int dx = -reach; dx <= reach; dx++)
                    for (int dz = -reach; dz <= reach; dz++){
                        float d = (dx * dx + dz * dz) / (radius * radius);
                        int c = (x + dx) * N + z + dz;
                        if (d >= 1f || !w.Storey(c, low, out int ownLow, out int ownHigh) && !w.Storey(c, low + 1, out ownLow, out ownHigh)) continue;
                        if (math.abs(ownLow - low) > 2 || !w.Carries(c, ownLow - 1, bits)) continue;
                        float own = Hash.Hash01(w.Origin.x + x + dx, low, w.Origin.y + z + dz, w.Seed, HashSalts.CaveDecor + 7);
                        float mound = height * (1f - d) + .15f * own + (Walled(w, x + dx, z + dz, ownLow) ? .2f : 0f);
                        int layers = math.min(DriftLayers(mound, 1f - d, low - ownLow), (ownHigh - ownLow - 1) * 8);
                        if (layers <= 0) continue;
                        int full = layers >> 3, rest = layers & 7;
                        w.Fill(c, ownLow, ownLow + full, decor.DriftBlock);
                        if (rest > 0 && w.Voxels[c * H + ownLow + full] == 0){
                            int height8 = math.min(rest, decor.DriftLayers);
                            w.Put(c, ownLow + full, height8 < 2 ? decor.DriftLayer : (ushort)(decor.DriftTwoLayers + height8 - 2));
                        }
                    }

                    counters.SnowDrifts++;
                }
            }
        }

        /// <summary>
        ///     The middle of the drift of a cell in the chunk at <paramref name="origin" /> and its <paramref name="radius" />,
        ///     which no edge shortens: the middle keeps that far inside.
        /// </summary>
        internal static int2 DriftPlace(int2 origin, int cx, int cz, uint seed, out float radius){
            uint pick = Hash.Hash32(origin.x + cx * DriftCell, origin.y + cz * DriftCell, seed, HashSalts.CaveDecor + 6);
            radius = 2.2f + 2.4f * (pick >> 16 & 0xFF) * (1f / 256f);
            int reach = (int)math.floor(radius);
            return math.clamp(new int2(cx * DriftCell + (int)(pick & 7u), cz * DriftCell + (int)(pick >> 3 & 7u)), reach, N - 1 - reach);
        }

        /// <summary>
        ///     The layers of snow over a column's own floor, which lies <paramref name="drop" /> blocks below the drift's:
        ///     the <paramref name="mound" />, thicker on a lower floor by up to three quarters of a block in the middle and by
        ///     nothing at the rim (<paramref name="middle" /> 1…0), thinner on a higher one, and at most two blocks.
        /// </summary>
        internal static int DriftLayers(float mound, float middle, int drop){
            return (int)math.round(math.min(mound + math.min(drop, .75f * middle), 2f) * 8f);
        }

        /// <summary>Whether rock stands beside the voxel in the chunk.</summary>
        private static bool Walled(in Work w, int x, int z, int y){
            return x > 0 && !w.IsOpen((x - 1) * N + z, y) || x < N - 1 && !w.IsOpen((x + 1) * N + z, y) || z > 0 && !w.IsOpen(x * N + z - 1, y) || z < N - 1 && !w.IsOpen(x * N + z + 1, y);
        }

        // ------------------------------------------------------------------------------------------------------------
        // Glow-worms and plants
        // ------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     The glow-worms: loose colonies by position alone, at most one among nine cells of <see cref="ColonyCell" />
        ///     columns, so there are long gaps between them. Their threads each take the highest mossy ceiling of their own
        ///     column, always over eight blocks of air or four over water, seldom over less, never over lava.
        /// </summary>
        private static void GlowWorms(in Work w, in CaveDecorConfig decor, ushort water, ref CaveDressing.BiomeReader reader, ref CaveWorkCounters counters){
            int2 first = (int2)math.floor((float2)(w.Origin - ColonyReach) / ColonyCell), last = (int2)math.floor((float2)(w.Origin + N - 1 + ColonyReach) / ColonyCell);
            uint limit = (uint)(decor.GlowColonyChance * 65536f);
            for (int kx = first.x; kx <= last.x; kx++)
            for (int kz = first.y; kz <= last.y; kz++){
                uint colony = Hash.Hash32(kx, kz, w.Seed, HashSalts.CaveDecor + 4);
                if ((colony & 0xFFFF) >= limit) continue;
                bool first9 = true;
                for (int k = 0; k < 9 && first9; k++){
                    uint other = k == 4 ? colony : Hash.Hash32(kx + k / 3 - 1, kz + k % 3 - 1, w.Seed, HashSalts.CaveDecor + 4);
                    first9 = (other & 0xFFFF) >= limit || other <= colony;
                }

                if (!first9) continue;
                int2 centre = new int2(kx, kz) * ColonyCell + 2 + new int2((int)(colony >> 16 & 7u), (int)(colony >> 19 & 7u)) - w.Origin;
                int threads = decor.GlowThreads.x + (int)((colony >> 22) % (uint)(decor.GlowThreads.y - decor.GlowThreads.x + 1));
                for (int i = 0; i < threads; i++){
                    uint h = Hash.Mix(colony + (uint)(i + 1) * 0x9E3779B9u);
                    // Two rolls per axis: denser in the middle.
                    int x = centre.x + (int)(h % 5u) + (int)((h >> 8) % 5u) - ColonyReach, z = centre.y + (int)((h >> 16) % 5u) + (int)((h >> 24) % 5u) - ColonyReach;
                    if (x < 0 || z < 0 || x >= N || z >= N) continue;
                    int c = x * N + z, best = 0, ceiling = 0;
                    reader.Next();
                    // Of the column's mossy ceilings the highest over its floor; water under it counts as four blocks more.
                    for (int from = 0; w.Next(c, from, out int low, out int high); from = high){
                        int gap = high - low;
                        if (gap < 4 || w.OverLava(c, low)) continue;
                        if (w.Voxels[c * H + low - 1] == water) gap += 4;
                        if (gap <= best || !w.Carries(c, high, 1 << (int)CaveBiome.Mossy) || reader.At(x, high, z) != CaveBiome.Mossy) continue;
                        best = gap;
                        ceiling = high;
                    }

                    if (best < 8 && (best == 0 || Hash.Hash01(w.Origin.x + x, ceiling, w.Origin.y + z, w.Seed, HashSalts.CaveDecor + 5) >= .15f)) continue;
                    if (w.Voxels[c * H + ceiling - 1] != 0) continue;
                    w.Put(c, ceiling - 1, decor.GlowWorm);
                    counters.GlowThreads++;
                }
            }
        }

        /// <summary>
        ///     The plant rows over the floors, ceilings and walls: a biome's own in its cells, the mouths' where the place lies
        ///     under a roof at most <see cref="MouthDepth" /> thick with the open sky within <see cref="MouthReach" /> columns, with their chance times the
        ///     mossy climate's weight. A voxel's roll is compared with the sum of all chances first, so most faces cost one hash.
        /// </summary>
        private static void Plants(in Work w, CavePlantDef* rows, int count, byte* uniform, float* humid, bool anyHumid, short* tops, short* open,
            ref CaveDressing.BiomeReader reader, ref CaveDressing.ColumnNoise patch, byte* cut, ref CaveWorkCounters counters){
            // Per place the rows and the sum of their chances, per biome and for the mouths.
            const int places = 3;
            uint* wants = stackalloc uint[CaveBiomes.Count];
            float* sums = stackalloc float[(CaveBiomes.Count + 1) * places];
            for (int i = 0; i < (CaveBiomes.Count + 1) * places; i++) sums[i] = 0f;
            for (int k = 0; k < CaveBiomes.Count; k++) wants[k] = 0;
            uint all = 0;
            for (int i = 0; i < count; i++){
                int k = rows[i].NearMouth != 0 ? CaveBiomes.Count : rows[i].Biome;
                sums[k * places + rows[i].Place] += rows[i].Chance;
                if (rows[i].NearMouth != 0) continue;
                wants[k] |= 1u << rows[i].Place;
                all |= 1u << rows[i].Place;
            }

            // The most a biome asks for, and with the mouths' rows beside it.
            float* most = stackalloc float[places], mostAtMouth = stackalloc float[places];
            for (int p = 0; p < places; p++){
                most[p] = 0f;
                for (int k = 0; k < CaveBiomes.Count; k++) most[p] = math.max(most[p], sums[k * places + p]);
                mostAtMouth[p] = math.max(most[p], sums[CaveBiomes.Count * places + p]);
            }

            ulong* asked = stackalloc ulong[Words * CaveDressing.Faces], none = stackalloc ulong[Words];
            for (int k = 0; k < Words; k++) none[k] = ~0UL;
            for (int cx = 0; cx < CellColumns; cx++)
            for (int cz = 0; cz < CellColumns; cz++){
                if (cut[cz * CellColumns + cx] != 1) continue;
                CaveDressing.Asked(uniform + CaveBiomes.Index(cx >> 1, 0, cz >> 1), wants, all, w.WordCount, asked);
                float weight = anyHumid ? humid[(cx >> 1) * CaveBiomes.CellsXZ + (cz >> 1)] : 0f;
                reader.Next();
                for (int x = cx * 4; x < cx * 4 + 4; x++)
                for (int z = cz * 4; z < cz * 4 + 4; z++){
                    int c = x * N + z;
                    // The voxels near a mouth: [near, tops).
                    int near = weight > 0f ? math.max(open[c] + 1, tops[c] - MouthDepth) : int.MaxValue;
                    ulong* air = w.Air + c * Words;
                    ulong* xm = x > 0 ? air - N * Words : none, xp = x < N - 1 ? air + N * Words : none, zm = z > 0 ? air - Words : none, zp = z < N - 1 ? air + Words : none;
                    bool placed = false;
                    for (int k = 0; k < w.WordCount; k++){
                        ulong here = air[k];
                        if (here == 0) continue;
                        ulong* ask = asked + k * CaveDressing.Faces;
                        ulong mouth = near >= k * 64 + 64 ? 0UL : near <= k * 64 ? ~0UL : ~0UL << (near & 63);
                        if ((ask[GroundFaces] | ask[CeilingFaces] | ask[WallFaces] | mouth) == 0) continue;
                        ulong floors = here & ~CaveDressing.Down(here, k > 0 ? air[k - 1] : 0, 1), ceilings = here & ~CaveDressing.Up(here, k + 1 < Words ? air[k + 1] : 0, 1);
                        ulong walls = here & ~(xm[k] & xp[k] & zm[k] & zp[k]);
                        floors &= ask[GroundFaces] | mouth;
                        ceilings &= ask[CeilingFaces] | mouth;
                        walls &= ask[WallFaces] | mouth;
                        for (ulong left = floors | ceilings | walls; left != 0; left &= left - 1){
                            int bit = math.tzcnt(left), y = k * 64 + bit;
                            counters.DecorCandidates++;
                            uint roll = Hash.Hash32(w.Origin.x + x, y, w.Origin.y + z, w.Seed, HashSalts.CaveDecor + 3);
                            bool atMouth = (mouth >> bit & 1UL) != 0;
                            // The places one after the other, each with a roll of its own.
                            for (int p = 0; p < places; p++, roll = Hash.Mix(roll)){
                                if (((p == GroundFaces ? floors : p == CeilingFaces ? ceilings : walls) >> bit & 1UL) == 0) continue;
                                float u = (roll & 0xFFFFFF) * (1f / 16777216f);
                                if (u >= (atMouth ? mostAtMouth[p] : most[p])) continue;
                                if (!placed){
                                    patch.Column(w.Origin.x + x, w.Origin.y + z);
                                    placed = true;
                                }

                                if (Plant(w, rows, count, p, x, z, y, u, roll >> 24, atMouth ? weight : 0f, xm, xp, zm, zp, ref reader, ref patch)){
                                    counters.CavePlants++;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>Tries the rows of place <paramref name="p" /> at an air voxel; the rows share the roll <paramref name="u" />.</summary>
        private static bool Plant(in Work w, CavePlantDef* rows, int count, int p, int x, int z, int y, float u, uint turn, float weight, ulong* xm, ulong* xp, ulong* zm, ulong* zp,
            ref CaveDressing.BiomeReader reader, ref CaveDressing.ColumnNoise patch){
            int c = x * N + z, facing = 0, rock = c, rockY = p == GroundFaces ? y - 1 : p == CeilingFaces ? y + 1 : y;
            if (w.Voxels[c * H + y] != 0) return false;
            if (p == WallFaces){
                // One of the sides with rock, from a hashed side on.
                int k = y >> 6, s = y & 63, tries = 0;
                for (; tries < 4; tries++){
                    facing = (int)(turn + (uint)tries & 3u);
                    ulong* beside = facing == 0 ? zm : facing == 1 ? xm : facing == 2 ? zp : xp;
                    if ((beside[k] >> s & 1UL) != 0) continue;
                    rock = c + (facing == 0 ? -1 : facing == 1 ? -N : facing == 2 ? 1 : N);
                    // Wall plants keep to bare rock: on moss they would not show.
                    if (w.Carries(rock, y, CaveDecorConfig.Host)) break;
                }

                if (tries == 4) return false;
            }

            int biome = (int)reader.At(x, rockY, z);
            float value = float.NaN;
            for (int i = 0; i < count; i++){
                CavePlantDef* row = rows + i;
                if (row->Place != p) continue;
                bool mouth = row->NearMouth != 0;
                if (mouth ? weight <= 0f : row->Biome != biome) continue;
                if (!w.Carries(rock, rockY, mouth ? CaveDecorConfig.Host : 1 << biome)) continue;
                if (float.IsNaN(value)) value = math.clamp(patch.At(rockY), -1f, 1f);
                if (value < row->PatchMin || value > row->PatchMax) continue;
                float chance = mouth ? row->Chance * weight : row->Chance;
                if (u >= chance){
                    u -= chance;
                    continue;
                }

                if (w.Storey(c, y, out int low, out int _) && w.OverLava(c, low)) return false;
                w.Voxels[c * H + y] = row->Voxels[facing];
                return true;
            }

            return false;
        }
    }
}
