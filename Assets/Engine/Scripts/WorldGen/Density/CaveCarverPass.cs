using Engine.Scripts.WorldGen.Caves;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The cave carver pass: after the canyons and before the rock skin and the aquifer, every start cell of
    ///     <see cref="CaveCarver" /> within its reach is replayed, and the rooms and tunnels carve this chunk's terrain voxels:
    ///     first the main carver's starts, then the deep carver's (DEC-574, <see cref="CaveCarver.Deep" />).
    ///     Like Minecraft's carvers they ignore the surface, so they open hillsides and drop from the plains. The air is carved
    ///     air like the caves', so the rock skin, the aquifer and the seal treat it alike, and the surface pass cuts it after
    ///     its rules. Under a column whose top lies below the water level the carver keeps
    ///     <see cref="CaveConfig.CarverRoofUnderWater" /> blocks of rock (0: only the rock skin keeps it from the water). Under
    ///     a sea island's land (DEC-537) it keeps <see cref="IslandRoof" /> blocks, so no carver opens a pit in an island.
    ///     When the graph names cave systems a cave starts only inside one, and when it reads the surface slope the carver
    ///     keeps the top <see cref="CaveCarver.SurfaceGateDepth" /> blocks of flat columns and of river beds (AD-260, AD-266).
    /// </summary>
    internal static unsafe class CaveCarverPass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Blocks = DensityLayout.BlocksPerColumn;

        /// <summary>Half the diagonal of a chunk, rounded up: a tunnel within this of the chunk's middle can touch it.</summary>
        internal const float HalfDiagonal = 23f;

        /// <summary>The rock the carver keeps under a sea island's land (<see cref="IslandColumns" />).</summary>
        public const int IslandRoof = 16;

        internal static void Run(in DensityTerrainGraph terrain, in CaveConfig caves, uint seed, int2 chunk, int waterLevel, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters){
            if (!terrain.HasCaves || !caves.Carver) return;
            short* ceiling = stackalloc short[N * N];
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int c = x * N + z;
                ceiling[c] = (short)(terrain.SlopeInput != 0 && !SurfaceOpen(b.SurfaceSlope, b.Lattice, terrain.River, terrain.Swamp, x, z) ? b.Heightmap[c] - CaveCarver.SurfaceGateDepth : H);
            }

            byte* island = stackalloc byte[N * N];
            ChunkSink sink = new(){
                Island = IslandColumns(ref b, chunk, island) ? island : null, Solid = b.Solid, Heightmap = b.Heightmap, CarvedBlocks = b.CarvedBlocks, CutCells = b.CutCells, Chunk = chunk, Middle = new float2(chunk) + N * .5f,
                Roof = caves.CarverRoofUnderWater, Water = waterLevel, Lava = caves.LavaLevel, Ceiling = ceiling
            };
            CaveCarver.SystemGate gate = CaveCarver.SystemGate.Of(terrain.Graph, terrain.CaveSystemEntry, seed);
            int cells = (int)math.ceil(CaveCarver.Reach(caves) / CaveCarver.CellSize) + 1;
            int2 lo = (chunk >> 4) - cells, hi = ((chunk + N - 1) >> 4) + cells;
            // The main carver, then the deep carver (DEC-574): the same tunnels and rooms from their own starts.
            CaveCarver.Starts main = CaveCarver.Main(caves), deep = CaveCarver.Deep(caves);
            long caveCount = 0;
            for (int cz = lo.y; cz <= hi.y; cz++)
            for (int cx = lo.x; cx <= hi.x; cx++)
                caveCount += CaveCarver.Run(new int2(cx, cz), seed, caves, main, gate, sink.Middle, HalfDiagonal, ref sink);
            counters.Caves.CarverCaves += caveCount;
            counters.Caves.CarverVoxels += sink.Voxels;
            if (deep.Chance <= 0f) return;
            sink.Voxels = 0;
            caveCount = 0;
            for (int cz = lo.y; cz <= hi.y; cz++)
            for (int cx = lo.x; cx <= hi.x; cx++)
                caveCount += CaveCarver.Run(new int2(cx, cz), seed, caves, deep, gate, sink.Middle, HalfDiagonal, ref sink);
            counters.Caves.DeepCarverCaves += caveCount;
            counters.Caves.DeepCarverVoxels += sink.Voxels;
        }

        /// <summary>The most island discs a chunk's list holds (hot-spot entries times chain length, with room to spare).</summary>
        private const int MaxIslands = 64;

        /// <summary>
        ///     Writes the discs (centre x, centre z, reach²) out to the lift's end of the shield and forested islands of the
        ///     chunk's list into <paramref name="discs" />; returns how many.
        /// </summary>
        private static int Islands(ref DensityChunkBuffers b, float3* discs){
            int n = 0;
            for (int i = 0; i < b.FeatureCount && n < MaxIslands; i++){
                Geology.Feature f = b.Features[i];
                byte shape = b.FeatureTypes[f.Type].Shape;
                if (f.ShapeRadius <= 0 || shape != (byte)Geology.FeatureShape.Hotspot || f.Variant == Geology.IslandShapes.Guyot) continue;
                float reach = Geology.IslandShapes.LiftEnd * f.ShapeRadius;
                discs[n++] = new float3(f.Centre.x, f.Centre.y, reach * reach);
            }

            return n;
        }

        /// <summary>Whether the world column (<paramref name="wx" />, <paramref name="wz" />) lies under one of the island discs.</summary>
        private static bool UnderIsland(float3* discs, int count, int wx, int wz){
            for (int d = 0; d < count; d++){
                float dx = wx - discs[d].x, dz = wz - discs[d].y;
                if (dx * dx + dz * dz <= discs[d].z) return true;
            }

            return false;
        }

        /// <summary>
        ///     Marks in <paramref name="island" /> (x · 32 + z) the columns out to the lift's end of a shield or forested
        ///     island; false when none reaches the chunk.
        /// </summary>
        private static bool IslandColumns(ref DensityChunkBuffers b, int2 chunk, byte* island){
            float3* discs = stackalloc float3[MaxIslands];
            int count = Islands(ref b, discs);
            if (count == 0) return false;
            bool any = false;
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                bool under = UnderIsland(discs, count, chunk.x + x, chunk.y + z);
                island[x * N + z] = under ? (byte)1 : (byte)0;
                any |= under;
            }

            return any;
        }

        /// <summary>
        ///     The flora's carved test (§11.4): marks the <paramref name="count" /> queries (chunk-relative terrain voxels with
        ///     their columns' top terrain voxels) that a cave's room or tunnel carves, as <see cref="Run" /> carves them in the
        ///     chunk that owns them.
        /// </summary>
        internal static void Queries(in DensityTerrainGraph terrain, in CaveConfig caves, uint seed, int2 chunk, int waterLevel, int3* queries, short* tops,
            byte* carved, int count, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (!terrain.HasCaves || !caves.Carver || count == 0) return;
            float3* discs = stackalloc float3[MaxIslands];
            int islands = Islands(ref b, discs), roof = caves.CarverRoofUnderWater;
            float* slope = terrain.SlopeInput != 0 ? b.SurfaceSlope : null;
            // The roof rules and the surface gate do not depend on the cave: a query they keep closed is none.
            int* open = (int*)UnsafeUtility.Malloc(count * sizeof(int), 16, Allocator.Persistent);
            int left = 0;
            int3 lo = int.MaxValue, hi = int.MinValue;
            for (int i = 0; i < count; i++){
                int3 q = queries[i];
                int top = tops[i];
                lo = math.min(lo, q);
                hi = math.max(hi, q);
                if (carved[i] != 0 || roof > 0 && top < waterLevel && q.y > top - roof) continue;
                if (slope != null && q.y > top - CaveCarver.SurfaceGateDepth && !SurfaceOpen(slope, b.Lattice, terrain.River, terrain.Swamp, q.x, q.z)) continue;
                if (islands > 0 && q.y > top - IslandRoof && UnderIsland(discs, islands, chunk.x + q.x, chunk.y + q.z)) continue;
                open[left++] = i;
            }

            if (left == 0){
                UnsafeUtility.Free(open, Allocator.Persistent);
                return;
            }

            float2 middle = new float2(chunk) + (new float2(lo.xz) + new float2(hi.xz) + 1f) * .5f;
            float half = math.length(new float2(hi.xz - lo.xz) + 1f) * .5f + 1f;
            QuerySink sink = new(){ Queries = queries, Open = open, Carved = carved, Count = left, Chunk = chunk, Middle = middle, Half = half, Lo = lo, Hi = hi };
            CaveCarver.SystemGate gate = CaveCarver.SystemGate.Of(terrain.Graph, terrain.CaveSystemEntry, seed);
            int cells = (int)math.ceil(CaveCarver.Reach(caves) / CaveCarver.CellSize) + 1;
            int2 cLo = ((chunk + lo.xz) >> 4) - cells, cHi = ((chunk + hi.xz) >> 4) + cells;
            CaveCarver.Starts main = CaveCarver.Main(caves), deep = CaveCarver.Deep(caves);
            for (int cz = cLo.y; cz <= cHi.y; cz++)
            for (int cx = cLo.x; cx <= cHi.x; cx++){
                CaveCarver.Run(new int2(cx, cz), seed, caves, main, gate, middle, half, ref sink);
                CaveCarver.Run(new int2(cx, cz), seed, caves, deep, gate, middle, half, ref sink);
            }

            UnsafeUtility.Free(open, Allocator.Persistent);
        }

        /// <summary>
        ///     Whether the carver may open the top of chunk column (x, z) (AD-266): the surface slope, bilinear from the
        ///     lattice like every lattice value, reaches <see cref="CaveCarver.SurfaceGateSlope" />, and no river runs there
        ///     and no swamp lies there (slots <paramref name="river" /> and <paramref name="swamp" />, −1 without them). A pure function of the column, so the chunk and its
        ///     neighbours' flora queries agree.
        /// </summary>
        private static bool SurfaceOpen(float* slope, float* lattice, int river, int swamp, int x, int z){
            return SurfacePass.Lattice(slope, 0, x, z) >= CaveCarver.SurfaceGateSlope && (river < 0 || SurfacePass.Lattice(lattice, river, x, z) <= 0f) &&
                   (swamp < 0 || SurfacePass.Lattice(lattice, swamp, x, z) < CaveCarver.SurfaceGateSwamp);
        }

        /// <summary>Tests the ellipsoids against the queries the roof rules, the surface gate and the island rule leave open, with <see cref="ChunkSink.Carve" />'s bounds.</summary>
        private struct QuerySink : CaveCarver.ISink{
            public int3* Queries;

            /// <summary>The <see cref="Count" /> open queries.</summary>
            public int* Open;

            public byte* Carved;
            public int Count;
            public int2 Chunk;
            public float2 Middle;
            public float Half;
            public int3 Lo, Hi;

            public bool Reaches(float3 p, int step, int steps, float width){
                float reach = steps - step + width + 2f + Half;
                return math.lengthsq(p.xz - Middle) <= reach * reach;
            }

            public void Carve(float3 centre, float horizontal, float vertical, float floor){
                if (horizontal <= 0f || vertical <= 0f) return;
                int x0 = (int)math.floor(centre.x - horizontal), x1 = (int)math.ceil(centre.x + horizontal);
                int z0 = (int)math.floor(centre.z - horizontal), z1 = (int)math.ceil(centre.z + horizontal);
                int ya = math.max(CavePass.FloorY + 1, (int)math.floor(centre.y - vertical)), yb = math.min(H - 1, (int)math.ceil(centre.y + vertical));
                if (x1 < Chunk.x + Lo.x || x0 > Chunk.x + Hi.x || z1 < Chunk.y + Lo.z || z0 > Chunk.y + Hi.z || yb < Lo.y || ya > Hi.y) return;
                float ih = 1f / horizontal, iv = 1f / vertical;
                for (int k = 0; k < Count; k++){
                    int i = Open[k];
                    if (Carved[i] != 0) continue;
                    int3 q = Queries[i];
                    int wx = Chunk.x + q.x, wz = Chunk.y + q.z, y = q.y;
                    if (wx < x0 || wx > x1 || wz < z0 || wz > z1 || y < ya || y > yb) continue;
                    float ex = (wx + .5f - centre.x) * ih, ez = (wz + .5f - centre.z) * ih;
                    float flat = ex * ex + ez * ez;
                    if (flat >= 1f) continue;
                    float ey = (y + .5f - centre.y) * iv;
                    if (ey <= floor || flat + ey * ey >= 1f) continue;
                    Carved[i] = 1;
                }
            }
        }

        /// <summary>Carves the ellipsoids into this chunk's columns and ends the tunnels that cannot reach it.</summary>
        private struct ChunkSink : CaveCarver.ISink{
            /// <summary>Per column (x · 32 + z), 1 under a sea island's land; null: none here.</summary>
            public byte* Island;

            public byte* Solid;
            public short* Heightmap;
            public byte* CarvedBlocks;
            public byte* CutCells;
            public int2 Chunk;
            public float2 Middle;
            public int Roof, Water, Lava;
            public long Voxels;

            /// <summary>Per column (x · 32 + z): the highest y the carver may carve (the surface gate).</summary>
            public short* Ceiling;

            /// <summary>
            ///     A tunnel moves at most one block a step, so from here it reaches no further than its remaining steps plus
            ///     its radius; the chunk's voxels lie within <see cref="HalfDiagonal" /> of its middle.
            /// </summary>
            public bool Reaches(float3 p, int step, int steps, float width){
                float reach = steps - step + width + 2f + HalfDiagonal;
                return math.lengthsq(p.xz - Middle) <= reach * reach;
            }

            public void Carve(float3 centre, float horizontal, float vertical, float floor){
                if (horizontal <= 0f || vertical <= 0f) return;
                int x0 = math.max(0, (int)math.floor(centre.x - horizontal) - Chunk.x), x1 = math.min(N - 1, (int)math.ceil(centre.x + horizontal) - Chunk.x);
                int z0 = math.max(0, (int)math.floor(centre.z - horizontal) - Chunk.y), z1 = math.min(N - 1, (int)math.ceil(centre.z + horizontal) - Chunk.y);
                if (x0 > x1 || z0 > z1) return;
                int ya = math.max(CavePass.FloorY + 1, (int)math.floor(centre.y - vertical)), yb = math.min(H - 1, (int)math.ceil(centre.y + vertical));
                float ih = 1f / horizontal, iv = 1f / vertical;
                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++){
                    float ex = (Chunk.x + x + .5f - centre.x) * ih, ez = (Chunk.y + z + .5f - centre.z) * ih;
                    float flat = ex * ex + ez * ez;
                    if (flat >= 1f) continue;
                    int c = x * N + z;
                    byte* column = Solid + c * H;
                    int top = Heightmap[c];
                    int cell = (z >> 2) * DensityLayout.CellColumns + (x >> 2);
                    int last = math.min(yb, Ceiling[c]);
                    for (int y = ya; y <= last; y++){
                        float ey = (y + .5f - centre.y) * iv;
                        if (ey <= floor || flat + ey * ey >= 1f || column[y] != 1) continue;
                        if (Roof > 0 && top < Water && y > top - Roof) continue;
                        if (Island != null && Island[c] != 0 && y > top - IslandRoof) continue;
                        Voxels++;
                        CutCells[cell] = 1;
                        if (y <= Lava){
                            column[y] = 3;
                            continue;
                        }

                        column[y] = 2;
                        CarvedBlocks[cell * Blocks + y / DensityLayout.BlockHeight] = 1;
                    }
                }
            }
        }
    }
}
