using Engine.Scripts.WorldGen.Caves;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The cave carver pass: after the canyons and before the rock skin and the aquifer, every start cell of
    ///     <see cref="CaveCarver" /> within its reach is replayed, and the rooms and tunnels carve this chunk's terrain voxels.
    ///     Like Minecraft's carvers they ignore the surface, so they open hillsides and drop from the plains. The air is carved
    ///     air like the caves', so the rock skin, the aquifer and the seal treat it alike, and the surface pass cuts it after
    ///     its rules. Under a column whose top lies below the water level the carver keeps
    ///     <see cref="CaveConfig.CarverRoofUnderWater" /> blocks of rock (0: only the rock skin keeps it from the water). Under
    ///     a sea island's land (DEC-537) it keeps <see cref="IslandRoof" /> blocks, so no carver opens a pit in an island.
    /// </summary>
    internal static unsafe class CaveCarverPass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Blocks = DensityLayout.BlocksPerColumn;

        /// <summary>Half the diagonal of a chunk, rounded up: a tunnel within this of the chunk's middle can touch it.</summary>
        private const float HalfDiagonal = 23f;

        /// <summary>The rock the carver keeps under a sea island's land (<see cref="IslandColumns" />).</summary>
        public const int IslandRoof = 16;

        internal static void Run(in DensityTerrainGraph terrain, in CaveConfig caves, uint seed, int2 chunk, int waterLevel, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters){
            if (!terrain.HasCaves || !caves.Carver) return;
            byte* island = stackalloc byte[N * N];
            ChunkSink sink = new(){
                Island = IslandColumns(ref b, chunk, island) ? island : null, Solid = b.Solid, Heightmap = b.Heightmap, CarvedBlocks = b.CarvedBlocks, CutCells = b.CutCells, Chunk = chunk, Middle = new float2(chunk) + N * .5f,
                Roof = caves.CarverRoofUnderWater, Water = waterLevel, Lava = caves.LavaLevel
            };
            int cells = (int)math.ceil(CaveCarver.Reach(caves) / CaveCarver.CellSize) + 1;
            int2 lo = (chunk >> 4) - cells, hi = ((chunk + N - 1) >> 4) + cells;
            long caveCount = 0;
            for (int cz = lo.y; cz <= hi.y; cz++)
            for (int cx = lo.x; cx <= hi.x; cx++)
                caveCount += CaveCarver.Run(new int2(cx, cz), seed, caves, sink.Middle, HalfDiagonal, ref sink);
            counters.Caves.CarverCaves += caveCount;
            counters.Caves.CarverVoxels += sink.Voxels;
        }

        /// <summary>
        ///     Marks in <paramref name="island" /> (x · 32 + z) the columns out to the lift's end of a shield, forested or eroded
        ///     island or a crater island; false when none reaches the chunk.
        /// </summary>
        private static bool IslandColumns(ref DensityChunkBuffers b, int2 chunk, byte* island){
            bool any = false;
            for (int c = 0; c < N * N; c++) island[c] = 0;
            for (int i = 0; i < b.FeatureCount; i++){
                Geology.Feature f = b.Features[i];
                byte shape = b.FeatureTypes[f.Type].Shape;
                if (f.ShapeRadius <= 0 || (shape != (byte)Geology.FeatureShape.Hotspot && shape != (byte)Geology.FeatureShape.CraterIsland)) continue;
                if (shape == (byte)Geology.FeatureShape.Hotspot && f.Variant > Geology.IslandShapes.Eroded) continue;
                float reach = Geology.IslandShapes.LiftEnd * f.ShapeRadius;
                if (f.Centre.x + reach < chunk.x || f.Centre.x - reach > chunk.x + N || f.Centre.y + reach < chunk.y || f.Centre.y - reach > chunk.y + N) continue;
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    float dx = chunk.x + x - f.Centre.x, dz = chunk.y + z - f.Centre.y;
                    if (dx * dx + dz * dz > reach * reach) continue;
                    island[x * N + z] = 1;
                    any = true;
                }
            }

            return any;
        }

        /// <summary>
        ///     The flora's carved test (§11.4): marks the <paramref name="count" /> queries (chunk-relative terrain voxels with
        ///     their columns' top terrain voxels) that a cave's room or tunnel carves, as <see cref="Run" /> carves them in the
        ///     chunk that owns them.
        /// </summary>
        internal static void Queries(in DensityTerrainGraph terrain, in CaveConfig caves, uint seed, int2 chunk, int waterLevel, int3* queries, short* tops,
            byte* carved, int count, ref DensityWorkCounters counters){
            if (!terrain.HasCaves || !caves.Carver || count == 0) return;
            int3 lo = int.MaxValue, hi = int.MinValue;
            for (int i = 0; i < count; i++){
                lo = math.min(lo, queries[i]);
                hi = math.max(hi, queries[i]);
            }

            float2 middle = new float2(chunk) + (new float2(lo.xz) + new float2(hi.xz) + 1f) * .5f;
            float half = math.length(new float2(hi.xz - lo.xz) + 1f) * .5f + 1f;
            QuerySink sink = new(){
                Queries = queries, Tops = tops, Carved = carved, Count = count, Chunk = chunk, Middle = middle, Half = half, Lo = lo, Hi = hi,
                Roof = caves.CarverRoofUnderWater, Water = waterLevel
            };
            int cells = (int)math.ceil(CaveCarver.Reach(caves) / CaveCarver.CellSize) + 1;
            int2 cLo = ((chunk + lo.xz) >> 4) - cells, cHi = ((chunk + hi.xz) >> 4) + cells;
            for (int cz = cLo.y; cz <= cHi.y; cz++)
            for (int cx = cLo.x; cx <= cHi.x; cx++)
                CaveCarver.Run(new int2(cx, cz), seed, caves, middle, half, ref sink);
        }

        /// <summary>Tests the ellipsoids against the queries with <see cref="ChunkSink.Carve" />'s bounds and roof rule.</summary>
        private struct QuerySink : CaveCarver.ISink{
            public int3* Queries;
            public short* Tops;
            public byte* Carved;
            public int Count;
            public int2 Chunk;
            public float2 Middle;
            public float Half;
            public int3 Lo, Hi;
            public int Roof, Water;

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
                for (int i = 0; i < Count; i++){
                    if (Carved[i] != 0) continue;
                    int3 q = Queries[i];
                    int wx = Chunk.x + q.x, wz = Chunk.y + q.z, y = q.y;
                    if (wx < x0 || wx > x1 || wz < z0 || wz > z1 || y < ya || y > yb) continue;
                    float ex = (wx + .5f - centre.x) * ih, ez = (wz + .5f - centre.z) * ih;
                    float flat = ex * ex + ez * ez;
                    if (flat >= 1f) continue;
                    float ey = (y + .5f - centre.y) * iv;
                    if (ey <= floor || flat + ey * ey >= 1f) continue;
                    int top = Tops[i];
                    if (Roof > 0 && top < Water && y > top - Roof) continue;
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
                    for (int y = ya; y <= yb; y++){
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
