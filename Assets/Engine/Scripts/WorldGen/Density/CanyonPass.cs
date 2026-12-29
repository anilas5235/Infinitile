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
    ///     <para>
    ///         Water (§10.17): a path that reaches the chunk is tested every <see cref="CanyonPath.WaterSampleSteps" /> steps with five
    ///         probes, its column and the columns <see cref="CaveConfig.CanyonWaterDistance" /> away along x and z, through
    ///         the point program. A probe is wet where the preliminary surface lies below the water level or the river
    ///         weight or the swamp weight reaches <see cref="CaveConfig.CanyonRiverWet" />. The path ends at the first wet sample, and the
    ///         radius tapers to that end; a path that ends before <see cref="CaveConfig.CanyonMinLength" /> steps is not
    ///         carved. The test reads only the start, so every chunk finds the same end.
    ///     </para>
    /// </summary>
    internal static unsafe class CanyonPass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Blocks = DensityLayout.BlocksPerColumn;

        /// <summary>Start chunks a chunk replays: (2 · <see cref="CanyonPath.ReplayChunks" /> + 1)².</summary>
        private const int MaxStarts = (2 * CanyonPath.ReplayChunks + 1) * (2 * CanyonPath.ReplayChunks + 1);

        /// <summary>The largest water distance the settings allow (the replay radius holds the probes' reach).</summary>
        public const int MaxWaterDistance = 32;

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
            // AD-202: no canyon inside a feature shape (a volcano's R); the chunk's list decides per column.
            byte* blocked = stackalloc byte[N * N];
            bool anyBlocked = Engine.Scripts.WorldGen.Geology.FeatureField.ShapeColumns(ref b, chunk, blocked);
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
                int length = math.min(starts[i].Length, CanyonPath.MaxLength);
                if (!Reaches(starts[i], length, caves, seed, chunk)) continue;
                if (caves.CanyonWaterDistance > 0){
                    length = WaterEnd(programs, terrain, code, starts[i], length, caves, seed, waterLevel, ref b, ref counters);
                    if (length < math.min(starts[i].Length, CanyonPath.MaxLength)) counters.Caves.CanyonShortened++;
                    if (length < math.max(1, caves.CanyonMinLength)){
                        counters.Caves.CanyonDropped++;
                        continue;
                    }
                }

                Carve(starts[i], length, CanyonPath.StartY(starts[i], surface, caves), caves, seed, chunk, waterLevel, anyBlocked ? blocked : null, ref b,
                    ref counters);
            }
        }

        /// <summary>
        ///     The flora's carved test (§11.4): marks the <paramref name="count" /> queries (chunk-relative terrain voxels with
        ///     their columns' top terrain voxels) that a canyon carves, as <see cref="Run{TPrograms}" /> carves them in the chunk
        ///     that owns them: the same starts, lengths, radii and roof rule.
        /// </summary>
        internal static void Queries<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CaveConfig caves, uint seed, int2 chunk,
            int waterLevel, int3* queries, short* tops, byte* carved, int count, ref DensityChunkBuffers b, ref DensityWorkCounters counters)
            where TPrograms : struct, IGraphPrograms{
            if (!terrain.HasCaves || !caves.Canyons || count == 0) return;
            int3 qLo = int.MaxValue, qHi = int.MinValue;
            for (int i = 0; i < count; i++){
                qLo = math.min(qLo, queries[i]);
                qHi = math.max(qHi, queries[i]);
            }

            int2 lo = chunk + qLo.xz, hi = chunk + qHi.xz + 1;
            // Every start chunk that may reach a query: the replay window of each query's own chunk.
            int2 homeLo = lo >> 5, homeHi = (hi - 1) >> 5;
            const int r = CanyonPath.ReplayChunks;
            float* divisors = stackalloc float[H];
            for (int sz = homeLo.y - r; sz <= homeHi.y + r; sz++)
            for (int sx = homeLo.x - r; sx <= homeHi.x + r; sx++){
                if (!CanyonPath.StartOf(new int2(sx, sz), seed, caves, out CanyonPath.Start start)) continue;
                float reach = start.Length + caves.CanyonMaxRadius + 1f;
                if (start.Column.x + reach < lo.x || start.Column.x - reach > hi.x || start.Column.y + reach < lo.y || start.Column.y - reach > hi.y) continue;
                int length = math.min(start.Length, CanyonPath.MaxLength);
                if (!ReachesBox(start, length, caves, seed, lo, hi)) continue;
                float surface = 0f;
                if (start.FromGround){
                    int2 point = CanyonPath.SurfaceColumn(start);
                    int slot = terrain.PreliminarySurface;
                    GraphPoints.Run(programs, code, terrain.Graph.LatticeProgram, seed, &point, 1, &slot, 1, &surface, b.Registers, b.Scratch, ref counters.Graph);
                }

                if (math.isnan(surface)) continue;
                // The water only shortens the path, so a path that nears no query needs no water test.
                if (!NearsQuery(start, length, CanyonPath.StartY(start, surface, caves), caves, seed, chunk, queries, carved, count)) continue;
                if (caves.CanyonWaterDistance > 0){
                    length = WaterEnd(programs, terrain, code, start, length, caves, seed, waterLevel, ref b, ref counters);
                    if (length < math.max(1, caves.CanyonMinLength)) continue;
                }

                CanyonPath.LayerDivisors(start.Id, seed, caves, divisors, H);
                CarveQueries(start, length, CanyonPath.StartY(start, surface, caves), caves, seed, chunk, waterLevel, divisors, queries, tops, carved, count, ref b);
            }
        }

        /// <summary>Whether a step of the path, with the start's largest radius, reaches the columns <paramref name="lo" /> … <paramref name="hi" />.</summary>
        private static bool ReachesBox(in CanyonPath.Start start, int length, in CaveConfig caves, uint seed, int2 lo, int2 hi){
            float3 p = new(start.Column.x + .5f, 0f, start.Column.y + .5f);
            CanyonPath.Heading h = new(start.Direction);
            float rh = start.Width;
            for (int step = 0; step < length; step++){
                if (p.x + rh >= lo.x && p.x - rh <= hi.x && p.z + rh >= lo.y && p.z - rh <= hi.y) return true;
                p += h.Direction;
                CanyonPath.Steer(ref h, start.Id, step, seed, caves);
            }

            return false;
        }

        /// <summary>
        ///     Whether a step of the path has an open query in its box (<see cref="CarveQueries" />) with the start's largest radius, which no step of
        ///     the path passes at any length.
        /// </summary>
        private static bool NearsQuery(in CanyonPath.Start start, int length, int y0, in CaveConfig caves, uint seed, int2 chunk, int3* queries, byte* carved, int count){
            float3 p = new(start.Column.x + .5f, y0 + .5f, start.Column.y + .5f);
            CanyonPath.Heading h = new(start.Direction);
            // A step's radius is the width times at most 1, but for the rounding.
            float rh = math.max(1f, start.Width) * 1.0001f, rv = rh * caves.CanyonVerticalFactor;
            for (int step = 0; step < length; step++){
                int3 lo = (int3)math.floor(p - new float3(rh, rv, rh)), hi = (int3)math.ceil(p + new float3(rh, rv, rh));
                lo.xz -= chunk;
                hi.xz -= chunk;
                for (int i = 0; i < count; i++)
                    if (carved[i] == 0 && math.all(queries[i] >= lo & queries[i] <= hi))
                        return true;
                p += h.Direction;
                CanyonPath.Steer(ref h, start.Id, step, seed, caves);
            }

            return false;
        }

        /// <summary><see cref="Carve" />'s steps tested against the queries instead of carving the chunk.</summary>
        private static void CarveQueries(in CanyonPath.Start start, int length, int y0, in CaveConfig caves, uint seed, int2 chunk, int waterLevel, float* divisors,
            int3* queries, short* tops, byte* carved, int count, ref DensityChunkBuffers b){
            float3 p = new(start.Column.x + .5f, y0 + .5f, start.Column.y + .5f);
            CanyonPath.Heading h = new(start.Direction);
            int roof = caves.CanyonRoofUnderWater;
            float flatness = 1f / math.max(1f, caves.CanyonWallFlatness);
            for (int step = 0; step < length; step++){
                float radius = CanyonPath.Radius(start.Width, step, length);
                float rh = radius, rv = radius * caves.CanyonVerticalFactor;
                int x0 = (int)math.floor(p.x - rh), x1 = (int)math.ceil(p.x + rh), z0 = (int)math.floor(p.z - rh), z1 = (int)math.ceil(p.z + rh);
                int ya = math.max(CavePass.FloorY + 1, (int)math.floor(p.y - rv)), yb = math.min(H - 1, (int)math.ceil(p.y + rv));
                for (int i = 0; i < count; i++){
                    if (carved[i] != 0) continue;
                    int3 q = queries[i];
                    int wx = chunk.x + q.x, wz = chunk.y + q.z, y = q.y;
                    if (wx < x0 || wx > x1 || wz < z0 || wz > z1 || y < ya || y > yb) continue;
                    float dy = (y + .5f - p.y) / rv;
                    float share = 1f - dy * dy * flatness;
                    if (share <= 0f) continue;
                    float r2 = radius * radius * share / divisors[y];
                    float ex = wx + .5f - p.x, ez = wz + .5f - p.z;
                    if (ex * ex + ez * ez >= r2) continue;
                    int top = tops[i];
                    if (roof > 0 && top < waterLevel && y > top - roof) continue;
                    if (b.FeatureNodes != 0 && Engine.Scripts.WorldGen.Geology.FeatureField.InsideShape(b.Features, b.FeatureCount, b.FeatureTypes, wx, wz)) continue;
                    carved[i] = 1;
                }

                p += h.Direction;
                CanyonPath.Steer(ref h, start.Id, step, seed, caves);
            }
        }

        /// <summary>Whether a step of the path, with the start's largest radius, reaches the chunk's columns.</summary>
        private static bool Reaches(in CanyonPath.Start start, int length, in CaveConfig caves, uint seed, int2 chunk){
            float3 p = new(start.Column.x + .5f, 0f, start.Column.y + .5f);
            CanyonPath.Heading h = new(start.Direction);
            float rh = start.Width;
            for (int step = 0; step < length; step++){
                if (p.x + rh >= chunk.x && p.x - rh <= chunk.x + N && p.z + rh >= chunk.y && p.z - rh <= chunk.y + N) return true;
                p += h.Direction;
                CanyonPath.Steer(ref h, start.Id, step, seed, caves);
            }

            return false;
        }

        /// <summary>The steps the path keeps before water (<see cref="CanyonPath.WaterEnd(float*, int, int, int, int, float)" />).</summary>
        private static int WaterEnd<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CanyonPath.Start start, int length,
            in CaveConfig caves, uint seed, int waterLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int2* points = stackalloc int2[CanyonPath.MaxWaterSamples * CanyonPath.WaterProbes];
            float* values = stackalloc float[CanyonPath.MaxWaterSamples * CanyonPath.WaterProbes * 3];
            int* slots = stackalloc int[3];
            slots[0] = terrain.PreliminarySurface;
            int slotCount = 1;
            if (terrain.River >= 0) slots[slotCount++] = terrain.River;
            if (terrain.Swamp >= 0) slots[slotCount++] = terrain.Swamp;
            int samples = CanyonPath.WaterProbeColumns(start, length, seed, caves, points);
            int count = samples * CanyonPath.WaterProbes;
            GraphPoints.Run(programs, code, terrain.Graph.LatticeProgram, seed, points, count, slots, slotCount, values, b.Registers, b.Scratch,
                ref counters.Graph);
            counters.Caves.CanyonWaterTests++;
            counters.Caves.CanyonProbes += count;
            return CanyonPath.WaterEnd(values, slotCount, samples, length, waterLevel, caves.CanyonRiverWet);
        }

        /// <summary>
        ///     Walks the first <paramref name="length" /> steps of the path of <paramref name="start" /> and carves the
        ///     ellipsoid of every step that reaches the chunk; the radius bulges over those steps.
        /// </summary>
        private static void Carve(in CanyonPath.Start start, int length, int y0, in CaveConfig caves, uint seed, int2 chunk, int waterLevel, byte* blocked,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            float3 p = new(start.Column.x + .5f, y0 + .5f, start.Column.y + .5f);
            CanyonPath.Heading h = new(start.Direction);
            int roof = caves.CanyonRoofUnderWater, lavaLevel = caves.LavaLevel;
            float* divisors = stackalloc float[H];
            CanyonPath.LayerDivisors(start.Id, seed, caves, divisors, H);
            float flatness = 1f / math.max(1f, caves.CanyonWallFlatness);
            for (int step = 0; step < length; step++){
                float radius = CanyonPath.Radius(start.Width, step, length);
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
                            if (column[y] != 1 || (blocked != null && blocked[c] != 0)) continue;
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
