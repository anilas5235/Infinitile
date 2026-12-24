using System.Collections.Generic;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The river stretches of the karst galleries (§10.19, DEC-581, DEC-999): seldom, and then the galleries within a wide
    ///     circle carry a shallow river in a bed cut into their floor.
    ///     <list type="bullet">
    ///         <item>
    ///             Where: each <see cref="Region" />² region holds a circle with <see cref="CaveConfig.RiverChance" />; most chunks
    ///             stop at that hash. In the circle the river runs where the gallery's plan (<see cref="GraphOutputs.KarstGallery" />) lies
    ///             far enough inside its walls, so dry banks stay.
    ///         </item>
    ///         <item>
    ///             Level: one block under the usual floor, from the gallery's own level (<see cref="GraphOutputs.KarstGalleryLevel" />),
    ///             in steps of a block. A column where the next one has another level is a sill of rock, flush with the higher
    ///             water, so the river steps down where the gallery does, over a dam of rimstone (the dressing writes its voxel).
    ///         </item>
    ///         <item>
    ///             Not in or near a cave highlight (<see cref="HighlightRoom" />), whose record both chunks at a seam list.
    ///         </item>
    ///         <item>
    ///             Closed: plan and level are functions of the position alone, also for the columns round the chunk. Every
    ///             column beside the river that holds none is rock as deep as the water stands. A river column over a deeper
    ///             cave stays open, and its neighbours become the bank; at the chunk's edge it gets a bed instead, because
    ///             the next chunk counts on its water.
    ///         </item>
    ///     </list>
    /// </summary>
    internal static unsafe class RiverStretchPass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Side of a region, and its circle's least and largest radius; the circle lies inside its region.</summary>
        public const int Region = 384;

        public const float RadiusMin = 80f, RadiusMax = 150f;

        /// <summary>One block across a gallery in units of its plan and shape terms.</summary>
        private const float Block = .018f;

        /// <summary>How far inside the walls the river runs, in blocks: at least, and what noise adds; two deep from <see cref="Deep" /> on.</summary>
        private const float Margin = .9f, MarginNoise = 1.1f, Deep = 2.3f;

        /// <summary>The water's level under the gallery's, and how far noise moves the places where it steps.</summary>
        private const float Drop = 2.7f, StepNoise = .16f;

        /// <summary>The rock over the water the river cuts away at most, and the open blocks under its bed over which it does not run.</summary>
        private const int CutMax = 2, HollowMin = 2;

        /// <summary>
        ///     How far a river stays from a cave highlight, on every side: more than the rock round a crystal cave and what the river
        ///     cuts over and under its level. The hull reaches at most 100 blocks from the centre, less than the list does.
        /// </summary>
        internal const float HighlightRoom = 8f;

        private const int Side = N + 3;

        /// <summary>The circle of the region of a column; false: the region has none.</summary>
        internal static bool Circle(int2 region, uint seed, float chance, out float2 centre, out float radius){
            uint h = Hash.Hash32(region.x, region.y, seed, HashSalts.CaveRiver);
            centre = default;
            radius = 0f;
            if ((h & 0xFFFF) >= 65536f * chance) return false;
            uint g = Hash.Mix(h ^ 0x9E3779B9u);
            radius = math.lerp(RadiusMin, RadiusMax, (h >> 16) / 65536f);
            centre = (float2)region * Region + math.lerp(radius + 4f, Region - radius - 4f, new float2(g & 0xFFFF, g >> 16) / 65536f);
            return true;
        }

        /// <summary>The water's level where the gallery's lies at <paramref name="height" />; false (0) too near the ends of the world, or without a number.</summary>
        internal static bool Level(float height, float noise, out short level){
            level = 0;
            if (!(height > CavePass.FloorY + 8 && height < H - 8)) return false;
            level = (short)math.floor(height - Drop + StepNoise * (2f * noise - 1f));
            return true;
        }

        internal static void Run(in DensityTerrainGraph terrain, in CaveConfig caves, uint seed, int2 chunk, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (caves.RiverChance <= 0f || math.any(terrain.GallerySlots < 0)) return;
            int2 region = (int2)math.floor(((float2)chunk + N / 2) / Region);
            if (!Circle(region, seed, caves.RiverChance, out float2 centre, out float radius)) return;
            float2 near = math.clamp(centre, chunk - 1, chunk + N + 1) - centre;
            if (math.dot(near, near) >= radius * radius) return;

            const int lattice = DensityLayout.LatticeSize, first = DensityLayout.ChunkLatticeOffset - 1;
            float* plans = b.Lattice + terrain.GallerySlots.x * lattice * lattice, levels = b.Lattice + terrain.GallerySlots.y * lattice * lattice;
            float least = float.MaxValue;
            for (int z = first; z <= first + N / 4 + 2; z++)
            for (int x = first; x <= first + N / 4 + 2; x++) least = math.min(least, plans[z * lattice + x]);
            if (least >= -Margin * Block) return;

            // The columns −1…33 round the chunk: whether the river's plan holds them, how deep, and the level.
            byte* depth = stackalloc byte[Side * Side];
            short* level = stackalloc short[Side * Side];
            for (int x = 0; x < Side; x++)
            for (int z = 0; z < Side; z++){
                int2 at = new(x - 1 + DensityLayout.Padding, z - 1 + DensityLayout.Padding), p = at >> 2;
                float tx = (at.x & 3) * .25f, tz = (at.y & 3) * .25f;
                int q = p.y * lattice + p.x, i = x * Side + z;
                float plan = math.lerp(math.lerp(plans[q], plans[q + 1], tx), math.lerp(plans[q + lattice], plans[q + lattice + 1], tx), tz) / Block;
                float height = math.lerp(math.lerp(levels[q], levels[q + 1], tx), math.lerp(levels[q + lattice], levels[q + lattice + 1], tx), tz);
                int2 w = chunk + at - DensityLayout.Padding;
                depth[i] = 0;
                if (!Level(height, HighlightShapes.Noise(new float3(w.x, 0f, w.y), 7f, seed ^ HashSalts.CaveRiver), out level[i])) continue;
                float2 d = w - centre;
                if (plan >= -Margin || math.dot(d, d) >= radius * radius) continue;
                float inside = -plan - MarginNoise * HighlightShapes.Noise(new float3(w.x, 40f, w.y), 9f, seed ^ HashSalts.CaveRiver);
                if (inside > Margin) depth[i] = (byte)(inside > Deep ? 2 : 1);
            }

            // The cave highlights keep their own floors and water.
            for (int f = 0; f < b.FeatureCount && b.Highlights != 0; f++){
                if (!HighlightPass.Is(ref b, b.Features[f])) continue;
                HighlightShapes.Space s = HighlightShapes.Space.Of(b.Features[f]);
                for (int x = 0; x < Side; x++)
                for (int z = 0; z < Side; z++){
                    int i = x * Side + z;
                    if (depth[i] == 0 || !s.Nears(chunk.x + x - 1, level[i], chunk.y + z - 1, HighlightRoom)) continue;
                    depth[i] = 0;
                    counters.Caves.RiverHighlightColumns++;
                }
            }

            // The sills: the columns whose next one has another level, up to the higher one.
            short* sill = stackalloc short[Side * Side];
            UnsafeUtility.MemClear(sill, Side * Side * sizeof(short));
            for (int x = 0; x < Side - 1; x++)
            for (int z = 0; z < Side - 1; z++){
                int i = x * Side + z;
                if (level[i] == level[i + 1] && level[i] == level[i + Side]) continue;
                if (depth[i] != 0) sill[i] = (short)math.max(level[i], math.max(level[i + 1], level[i + Side]));
                depth[i] = 0;
            }

            // The chunk's own: 1 over a cave that goes on below, 0 closed over the water.
            byte* hollow = stackalloc byte[Side * Side];
            UnsafeUtility.MemClear(hollow, Side * Side);
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int i = (x + 1) * Side + z + 1;
                if (depth[i] == 0) continue;
                byte* solid = b.Solid + (x * N + z) * H;
                int w = level[i], open = 0;
                while (open <= CutMax && solid[w + 1 + open] == 1) open++;
                bool runs = open <= CutMax && solid[w + 1 + open] == 2 && solid[w + 2 + open] == 2;
                for (int y = w - depth[i]; y <= w && runs; y++) runs = solid[y] is 1 or 2;
                if (!runs){
                    depth[i] = 0;
                    continue;
                }

                if (x == 0 || x == N - 1 || z == 0 || z == N - 1) continue;
                bool over = true;
                for (int k = 0; k <= HollowMin && over; k++) over = solid[w - depth[i] - k] == 2;
                if (over) hollow[i] = 1;
            }

            for (int i = 0; i < Side * Side; i++)
                if (hollow[i] != 0) depth[i] = 0;
            // Water that lost its neighbour to a hollow is the bank.
            for (int x = 1; x <= N; x++)
            for (int z = 1; z <= N; z++){
                int i = x * Side + z;
                if (depth[i] != 0 && (hollow[i - 1] | hollow[i + 1] | hollow[i - Side] | hollow[i + Side]) != 0) hollow[i] = 2;
            }

            for (int i = 0; i < Side * Side; i++)
                if (hollow[i] == 2) depth[i] = 0;

            bool any = false;
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int i = (x + 1) * Side + z + 1, c = x * N + z;
                byte* solid = b.Solid + c * H;
                if (depth[i] != 0){
                    int w = level[i];
                    Put(x, w - depth[i], z, solid, 1, ref b);
                    for (int y = w - depth[i] + 1; y <= w; y++) Put(x, y, z, solid, CavePass.Flooded, ref b);
                    for (int y = w + 1; solid[y] == 1; y++) Put(x, y, z, solid, 2, ref b);
                    int cell = (z >> 2) * DensityLayout.CellColumns + (x >> 2);
                    b.CutCells[cell] = 1;
                    for (int y = w - 1; y <= w + CutMax + 1; y++) b.CarvedBlocks[cell * DensityLayout.BlocksPerColumn + y / DensityLayout.BlockHeight] = 1;
                    counters.Caves.RiverVoxels += depth[i];
                    counters.Caves.RiverColumns++;
                    any = true;
                    continue;
                }

                if (hollow[i] == 1) continue;
                int low = int.MaxValue, high = -1;
                Beside(i - 1);
                Beside(i + 1);
                Beside(i - Side);
                Beside(i + Side);
                if (high < 0) continue;
                for (int y = low; y <= high; y++)
                    if (solid[y] is 2 or 3){
                        Put(x, y, z, solid, 1, ref b);
                        counters.Caves.RiverSealVoxels++;
                    }

                // Where the water steps down the step is a dam of rimstone.
                for (int y = math.max(low, sill[i] - 2); y <= sill[i] && b.RimVoxelCount < RimstonePass.MaxRimVoxels; y++)
                    if (solid[y] == 1){
                        b.RimVoxels[b.RimVoxelCount++] = c * H + y;
                        counters.Caves.RiverDamVoxels++;
                    }

                void Beside(int n){
                    if (depth[n] == 0) return;
                    low = math.min(low, level[n] - depth[n] + 1);
                    high = math.max(high, level[n]);
                }
            }

            if (any) counters.Caves.RiverChunks++;
        }

        private static void Put(int x, int y, int z, byte* solid, byte now, ref DensityChunkBuffers b){
            byte old = solid[y];
            if (old == now) return;
            b.TrackCarve(x, y, z, old, now);
            solid[y] = now;
        }
    }

    /// <summary>Finds river stretches: the circles whose galleries run, by the graph alone, then a chunk of each for a place to stand.</summary>
    public static class RiverStretchLocator{
        /// <summary>The search radius in blocks.</summary>
        public const int MaxRadius = 6144;

        /// <summary>
        ///     Up to <paramref name="count" /> stretches nearest to <paramref name="from" />, one per circle: a column in the
        ///     water with the most river round it, its top the water's surface.
        /// </summary>
        public static bool Find(CompiledNoiseGraph graph, in WorldGenConfig cfg, int2 from, int count, List<LocatedColumn> places, int radius = MaxRadius){
            if (!cfg.Caves.Enabled || cfg.Caves.RiverChance <= 0f || graph.Output(GraphOutputs.KarstGallery) is not{ LatticeValue: >= 0 }) return false;
            List<(float distance, float2 centre, float radius)> circles = new();
            int2 lo = (int2)math.floor((float2)(from - radius) / RiverStretchPass.Region), hi = (int2)math.floor((float2)(from + radius) / RiverStretchPass.Region);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++)
                if (RiverStretchPass.Circle(new int2(x, z), cfg.Seed, cfg.Caves.RiverChance, out float2 centre, out float r) && math.distance(centre, from) <= radius)
                    circles.Add((math.distance(centre, from), centre, r));
            circles.Sort((a, b) => a.distance.CompareTo(b.distance));
            int before = places.Count;
            foreach ((float _, float2 centre, float r) in circles){
                if (places.Count - before >= count) break;
                if (InCircle(graph, cfg, centre, r, out LocatedColumn place, out _)) places.Add(place);
            }

            return places.Count > before;
        }

        /// <summary>The best place of a circle and its river's columns in all chunks; false without a river of at least 60 columns.</summary>
        internal static bool InCircle(CompiledNoiseGraph graph, in WorldGenConfig cfg, float2 centre, float radius, out LocatedColumn place, out int columns){
            const int n = DensityLayout.ChunkSize, h = DensityLayout.Height, step = 8;
            place = default;
            columns = 0;
            int2 lo = (int2)math.floor((centre - radius) / n), hi = (int2)math.floor((centre + radius) / n);
            const int per = n / step;
            List<int2> chunks = new();
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++) chunks.Add(new int2(x, z));
            int2[] points = new int2[chunks.Count * per * per];
            for (int i = 0; i < points.Length; i++) points[i] = chunks[i / (per * per)] * n + new int2(i % per, i / per % per) * step + step / 2;
            float[] plan = GraphEvaluator.SamplePoints(graph, cfg.Seed, points, new[]{ GraphOutputs.KarstGallery }, out _);
            int most = 0;
            for (int c = 0; c < chunks.Count; c++){
                bool runs = false;
                for (int i = 0; i < per * per; i++) runs |= plan[c * per * per + i] < .06f;
                if (!runs) continue;
                using DensityProbeResult r = DensityProbe.Run(graph, cfg, chunks[c] * n, DensityChunk.PassTerrain);
                int here = (int)r.Counters.Caves.RiverColumns;
                columns += here;
                if (here <= most) continue;
                most = here;
                // The water column with the most water round it, nearest to the chunk's middle.
                float best = float.MinValue;
                for (int x = 2; x < n - 2; x++)
                for (int z = 2; z < n - 2; z++)
                for (int y = 70; y < 130; y++){
                    if (r.Solid[(x * n + z) * h + y] != CavePass.Flooded || r.Solid[(x * n + z) * h + y + 1] != 2) continue;
                    float score = -.1f * math.distance(new float2(x, z), n / 2f);
                    for (int dx = -2; dx <= 2; dx++)
                    for (int dz = -2; dz <= 2; dz++)
                        if (r.Solid[((x + dx) * n + z + dz) * h + y] == CavePass.Flooded)
                            score++;
                    if (score <= best) continue;
                    best = score;
                    place = new LocatedColumn(chunks[c] * n + new int2(x, z), y, true);
                }
            }

            return columns >= 60 && most > 0;
        }
    }
}
