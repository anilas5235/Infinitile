using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The canyon carver: after the noise caves and before the aquifer, every canyon start within
    ///     <see cref="CanyonPath.ReplayChunks" /> chunks is replayed, and the ellipsoids along its path carve this chunk's
    ///     terrain voxels. Canyon air is carved air like the caves', so the aquifer and the seal treat it alike. Under a
    ///     column whose top lies below the water level the canyon keeps <see cref="CaveConfig.CanyonRoofUnderWater" />
    ///     blocks of rock (0: it opens the seabed). A ground start lies below the preliminary surface at its column, read
    ///     through the point program, so every chunk that replays it finds the same height.
    /// </summary>
    internal static unsafe class CanyonPass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Blocks = DensityLayout.BlocksPerColumn;

        /// <summary>Start chunks a chunk replays: (2 · <see cref="CanyonPath.ReplayChunks" /> + 1)².</summary>
        private const int MaxStarts = (2 * CanyonPath.ReplayChunks + 1) * (2 * CanyonPath.ReplayChunks + 1);

        internal static void Run<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CaveConfig caves, uint seed, int2 chunk,
            int waterLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (!terrain.HasCaves || !caves.Canyons) return;
            CanyonPath.Start* starts = stackalloc CanyonPath.Start[MaxStarts];
            int2* points = stackalloc int2[MaxStarts];
            float* surfaces = stackalloc float[MaxStarts];
            int2 home = chunk >> 5;
            int count = 0, grounds = 0;
            const int r = CanyonPath.ReplayChunks;
            for (int dz = -r; dz <= r; dz++)
            for (int dx = -r; dx <= r; dx++){
                if (!CanyonPath.StartOf(home + new int2(dx, dz), seed, caves, out CanyonPath.Start start)) continue;
                // The path stays within its length of the start; skip it when that cannot reach the chunk.
                float reach = start.Length + caves.CanyonMaxRadius + 1f;
                int2 lo = chunk, hi = chunk + N;
                if (start.Column.x + reach < lo.x || start.Column.x - reach > hi.x || start.Column.y + reach < lo.y || start.Column.y - reach > hi.y) continue;
                starts[count++] = start;
                if (start.FromGround) points[grounds++] = CanyonPath.SurfaceColumn(start);
            }

            if (count == 0) return;
            // The ground starts' heights: the preliminary surface through the point program, bit-equal in every chunk.
            if (grounds > 0){
                int slot = terrain.PreliminarySurface;
                GraphPoints.Run(programs, code, terrain.Graph.LatticeProgram, seed, points, grounds, &slot, 1, surfaces, b.Registers, b.Scratch,
                    ref counters.Graph);
            }

            int g = 0;
            for (int i = 0; i < count; i++){
                float surface = starts[i].FromGround ? surfaces[g++] : 0f;
                if (math.isnan(surface)) continue;
                counters.Caves.CanyonStarts++;
                Carve(starts[i], CanyonPath.StartY(starts[i], surface, caves), caves, seed, chunk, waterLevel, ref b, ref counters);
            }
        }

        /// <summary>Walks the path of <paramref name="start" /> and carves the ellipsoid of every step that reaches the chunk.</summary>
        private static void Carve(in CanyonPath.Start start, int y0, in CaveConfig caves, uint seed, int2 chunk, int waterLevel, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters){
            float3 p = new(start.Column.x + .5f, y0 + .5f, start.Column.y + .5f);
            CanyonPath.Heading h = new(start.Direction);
            int roof = caves.CanyonRoofUnderWater, lavaLevel = caves.LavaLevel;
            float* divisors = stackalloc float[H];
            CanyonPath.LayerDivisors(start.Id, seed, caves, divisors, H);
            float flatness = 1f / math.max(1f, caves.CanyonWallFlatness);
            for (int step = 0; step < start.Length; step++){
                float radius = CanyonPath.Radius(start.Width, step, start.Length);
                float rh = radius, rv = radius * caves.CanyonVerticalFactor;
                int x0 = math.max(0, (int)math.floor(p.x - rh) - chunk.x), x1 = math.min(N - 1, (int)math.ceil(p.x + rh) - chunk.x);
                int z0 = math.max(0, (int)math.floor(p.z - rh) - chunk.y), z1 = math.min(N - 1, (int)math.ceil(p.z + rh) - chunk.y);
                if (x0 <= x1 && z0 <= z1){
                    int ya = math.max(CavePass.FloorY + 1, (int)math.floor(p.y - rv)), yb = math.min(H - 1, (int)math.ceil(p.y + rv));
                    for (int y = ya; y <= yb; y++){
                        float dy = (y + .5f - p.y) / rv;
                        float share = 1f - dy * dy * flatness;
                        if (share <= 0f) continue;
                        float r2 = radius * radius * share / divisors[y];
                        for (int x = x0; x <= x1; x++)
                        for (int z = z0; z <= z1; z++){
                            float ex = chunk.x + x + .5f - p.x, ez = chunk.y + z + .5f - p.z;
                            if (ex * ex + ez * ez >= r2) continue;
                            int c = x * N + z;
                            byte* column = b.Solid + c * H;
                            if (column[y] != 1) continue;
                            int top = b.Heightmap[c];
                            if (roof > 0 && top < waterLevel && y > top - roof) continue;
                            counters.Caves.CanyonVoxels++;
                            int cell = (z >> 2) * DensityLayout.CellColumns + (x >> 2);
                            b.CutCells[cell] = 1;
                            if (y <= lavaLevel){
                                column[y] = 3;
                                continue;
                            }

                            column[y] = 2;
                            b.CarvedBlocks[cell * Blocks + y / DensityLayout.BlockHeight] = 1;
                        }
                    }
                }

                p += h.Direction;
                CanyonPath.Steer(ref h, start.Id, step, seed, caves);
            }
        }
    }
}
