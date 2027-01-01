using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World.Collision;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.World{
    /// <summary>
    ///     Finds the dry place a new world starts at, picked by its seed (DEC-1340): the origin is a river valley in every
    ///     world, as the climate noises are 0 there for every seed. The seed gives a list of chunks within
    ///     <see cref="Reach" /> chunks of the origin. Cheap looks into the noise graph throw out water, rivers, shores and
    ///     slopes; of the chunks that are left the first one is generated as the game builds it, and a spot is looked for in its
    ///     voxels: ground of earth or rock under the open sky, no liquid, hole or cliff beside it. When a chunk has none, the
    ///     next one of the list is tried. The same seed and settings give the same place. A world of nothing but water or
    ///     cliffs has none.
    /// </summary>
    internal static class StartPlace{
        /// <summary>How far from the origin a world may start, in chunks: 8,192 blocks.</summary>
        internal const int Reach = 256;

        /// <summary>How many chunks of the list are looked at before the search gives up.</summary>
        internal const int MaxCandidates = 4096;

        /// <summary>Chunks of the list per round.</summary>
        internal const int Batch = 32;

        /// <summary>Points of the two rings round a chunk's middle, and how far they lie from it (on the 4-block lattice).</summary>
        private const int Directions = 8, Near = 16, Far = 48;

        /// <summary>The largest difference in height, in blocks, between the middle and the two rings.</summary>
        internal const int NearRise = 5, FarRise = 24;

        /// <summary>How many points of the far ring may be water: a lake or the sea in sight is no harm.</summary>
        internal const int FarWater = 2;

        /// <summary>The river weight above which a column counts as river land, below what a river bed needs.</summary>
        internal const float RiverBank = 0.15f;

        /// <summary>Ground lies at least this many blocks above the water.</summary>
        internal const int AboveWater = 3;

        /// <summary>Round the spot: the square the player looks out of, open and level, and the one without liquid, hole or cliff.</summary>
        internal const int Open = 2, Safe = 6;

        /// <summary>The deepest drop within <see cref="Safe" />, in blocks: one can walk down it and up again.</summary>
        internal const int Drop = 3;

        /// <summary>How far the ground of the spot may lie from the height the noise graph gives in the chunk's middle, in blocks.</summary>
        internal const int FromExpected = 12;

        /// <summary>How far, in blocks, the first look has to be free to count as open, and how many ways it can go.</summary>
        internal const int Sight = 14, Views = 8;

        /// <summary>What a search did.</summary>
        internal struct Found{
            /// <summary>The first free cell above the ground.</summary>
            public int3 Feet;

            /// <summary>The way the player looks first, in degrees: the most open one.</summary>
            public float Yaw;

            /// <summary>Points looked at in the noise graph, and chunks generated.</summary>
            public int Looks, Chunks;

            /// <summary>The place of the chunk in the seed's list.</summary>
            public int Candidate;

            /// <summary>False when none of <see cref="MaxCandidates" /> chunks has a place.</summary>
            public bool Good;
        }

        /// <summary>What the search reads: the world as its chunk scheduler has it.</summary>
        internal readonly struct Source{
            public readonly CompiledNoiseGraph Graph;
            public readonly DensityTerrainGraph Terrain;
            public readonly GeneratorConfig Config;
            public readonly VoxelRegistry Registry;
            public readonly bool GeneratedCode;

            public Source(CompiledNoiseGraph graph, in DensityTerrainGraph terrain, in GeneratorConfig config, VoxelRegistry registry, bool generatedCode){
                Graph = graph;
                Terrain = terrain;
                Config = config;
                Registry = registry;
                GeneratedCode = generatedCode;
            }
        }

        /// <summary>The chunk at <paramref name="index" /> of the seed's list.</summary>
        internal static int2 Candidate(uint seed, int index){
            const uint side = 2 * Reach;
            return new int2((int)(Hash.Hash32(index, 0, seed, HashSalts.StartPlace) % side), (int)(Hash.Hash32(index, 1, seed, HashSalts.StartPlace) % side)) - Reach;
        }

        internal static Found Find(in Source source){
            WorldGenConfig worldGen = source.Config.WorldGen;
            Found found = default;
            List<(int index, int height)> dry = new(Batch);
            for (int first = 0; first < MaxCandidates; first += Batch){
                found.Looks += Look(source.Graph, worldGen, first, dry);
                foreach ((int index, int height) in dry){
                    int2 chunk = Candidate(worldGen.Seed, index);
                    found.Chunks++;
                    if (!TryChunk(source, chunk, height, out found.Feet, out found.Yaw)) continue;
                    found.Candidate = index;
                    found.Good = true;
                    return found;
                }
            }

            found.Candidate = -1;
            return found;
        }

        /// <summary>
        ///     Puts the chunks of one round that are dry and level by the noise graph into <paramref name="dry" />, in the order
        ///     of the list: first the middles of all of them, then the rings of those whose middle will do.
        /// </summary>
        /// <returns>How many points were looked at.</returns>
        private static int Look(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int first, List<(int index, int height)> dry){
            dry.Clear();
            float2[] middles = new float2[Batch];
            for (int i = 0; i < Batch; i++) middles[i] = Middle(worldGen.Seed, first + i);
            int looks = Batch;
            List<(int index, int height)> level = new(Batch);
            using (BiomeColumns c = BiomeColumnSampler.Sample(graph, worldGen.Layout, worldGen.Seed, middles, true, waterLevel: worldGen.WaterLevel))
                for (int i = 0; i < Batch; i++)
                    if (IsDry(c, i, worldGen.WaterLevel)) level.Add((first + i, c.Top[i]));

            if (level.Count == 0) return looks;
            const int ring = 2 * Directions;
            float2[] points = new float2[level.Count * ring];
            for (int i = 0; i < points.Length; i++) points[i] = Middle(worldGen.Seed, level[i / ring].index) + Offset(i % ring);
            looks += points.Length;
            using BiomeColumns r = BiomeColumnSampler.Sample(graph, worldGen.Layout, worldGen.Seed, points, true, waterLevel: worldGen.WaterLevel);
            for (int i = 0; i < level.Count; i++){
                int water = 0;
                bool fits = true;
                for (int k = 0; k < ring && fits; k++){
                    int point = i * ring + k;
                    bool near = k < Directions;
                    if (r.Wet[point] != 0) fits = !near && ++water <= FarWater;
                    else fits = (!near || IsDry(r, point, worldGen.WaterLevel)) && math.abs(r.Top[point] - level[i].height) <= (near ? NearRise : FarRise);
                }

                if (fits) dry.Add(level[i]);
            }

            return looks;
        }

        private static float2 Middle(uint seed, int index){
            return Candidate(seed, index) * ChunkWidth + ChunkWidth / 2;
        }

        private static float2 Offset(int k){
            int2 way = (k % Directions) switch{
                0 => new int2(1, 0), 1 => new int2(1, 1), 2 => new int2(0, 1), 3 => new int2(-1, 1),
                4 => new int2(-1, 0), 5 => new int2(-1, -1), 6 => new int2(0, -1), _ => new int2(1, -1)
            };
            return way * (k < Directions ? Near : Far);
        }

        private static bool IsDry(BiomeColumns c, int i, int waterLevel){
            return c.Wet[i] == 0 && c.River[i] < RiverBank && c.Top[i] >= waterLevel + AboveWater;
        }

        // ── The real chunk ───────────────────────────────────────────────────

        private static bool TryChunk(in Source source, int2 chunk, int height, out int3 feet, out float yaw){
            feet = default;
            yaw = 0f;
            if (!TryGenerate(source, chunk, out ChunkVoxelData data)) return false;
            try{
                bool found = TrySpot(data, source.Registry, source.Config.WorldGen.IceVoxel, source.Config.WorldGen.WaterLevel, height, out feet);
                yaw = found ? OpenView(data, feet) : 0f;
                feet += new int3(chunk.x * ChunkWidth, 0, chunk.y * ChunkDepth);
                return found;
            }
            finally{
                data.Dispose();
            }
        }

        /// <summary>One chunk as the game builds it, on this thread; the caller disposes it. False when its job gave nothing.</summary>
        private static bool TryGenerate(in Source source, int2 chunk, out ChunkVoxelData data){
            using NativeList<int2> jobs = new(1, Allocator.TempJob);
            using NativeParallelHashMap<int2, ChunkVoxelData> results = new(8, Allocator.TempJob);
            jobs.Add(chunk);
            if (source.GeneratedCode) Run<ShippedNoiseGraphCode>(source, jobs, results);
            else Run<InterpretedPrograms>(source, jobs, results);
            return results.TryGetValue(chunk, out data);
        }

        private static void Run<TPrograms>(in Source source, NativeList<int2> jobs, NativeParallelHashMap<int2, ChunkVoxelData> results) where TPrograms : struct, IGraphPrograms{
            DensityChunkJob<TPrograms> job = new(){ Jobs = jobs, Results = results.AsParallelWriter(), Config = source.Config, Terrain = source.Terrain };
            SlicedParallelFor.Schedule(job, 1, 1).Complete();
        }

        /// <summary>
        ///     The spot nearest to the middle of the chunk where a player can start: its feet, chunk-local. Its <see cref="Safe" />
        ///     square lies in the chunk, so nothing about it is guessed. <paramref name="expected" /> is the land's height by the
        ///     noise graph, which knows no floating islands and no volcanoes: nobody starts on one.
        /// </summary>
        internal static bool TrySpot(in ChunkVoxelData chunk, VoxelRegistry registry, ushort ice, int waterLevel, int expected, out int3 feet){
            feet = default;
            // Per column the ground under the open sky, -1 where there is none: a tree, a liquid, ice
            int[] ground = new int[ChunkWidth * ChunkDepth];
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++){
                int g = OpenGround(chunk, registry, ice, x, z);
                ground[x * ChunkDepth + z] = g >= waterLevel && math.abs(g - expected) <= FromExpected ? g : -1;
            }

            int best = int.MaxValue;
            for (int x = Safe; x < ChunkWidth - Safe; x++)
            for (int z = Safe; z < ChunkDepth - Safe; z++){
                int dx = 2 * x + 1 - ChunkWidth, dz = 2 * z + 1 - ChunkDepth, far = dx * dx + dz * dz;
                int g = ground[x * ChunkDepth + z];
                if (far >= best || g < 0 || !IsOpen(ground, x, z, g) || !IsSafe(chunk, registry, x, z, g)) continue;
                best = far;
                feet = new int3(x, g + 1, z);
            }

            return best < int.MaxValue;
        }

        /// <summary>
        ///     The way out of <see cref="Views" /> with the most free sight from the player's eyes, level (which counts more) and a little up, as a
        ///     tree's crown hides more than its trunk. Plants block it too. What lies outside the chunk counts as free. The
        ///     first one wins a draw.
        /// </summary>
        internal static float OpenView(in ChunkVoxelData chunk, int3 feet){
            float3 eye = feet + new float3(0.5f, 1.6f, 0.5f);
            int best = -1;
            float yaw = 0f;
            for (int view = 0; view < Views; view++){
                float middle = view * 360f / Views;
                int free = 0;
                for (int side = -2; side <= 2; side++)
                for (int up = 0; up <= 2; up++){
                    float turn = math.radians(middle + side * 15f);
                    free += (up == 0 ? 3 : 1) * FreeSight(chunk, eye, new float3(math.sin(turn), up * 0.2f, math.cos(turn)));
                }

                if (free <= best) continue;
                best = free;
                yaw = middle;
            }

            return yaw;
        }

        private static int FreeSight(in ChunkVoxelData chunk, float3 eye, float3 way){
            for (int step = 1; step <= Sight; step++){
                int3 at = (int3)math.floor(eye + way * step);
                if (at.x < 0 || at.z < 0 || at.x >= ChunkWidth || at.z >= ChunkDepth || at.y >= ChunkHeight) break;
                if (chunk.GetVoxel(at) != 0) return step - 1;
            }

            return Sight;
        }

        private static bool IsOpen(int[] ground, int x, int z, int height){
            for (int dx = -Open; dx <= Open; dx++)
            for (int dz = -Open; dz <= Open; dz++){
                int other = ground[(x + dx) * ChunkDepth + z + dz];
                if (other < 0 || math.abs(other - height) > 1) return false;
            }

            return true;
        }

        /// <summary>
        ///     Within <see cref="Safe" /> of the spot one walks onto something: from the player's head down to
        ///     <see cref="Drop" /> below the spot every column has earth or rock, and no liquid on it. A tree's crown or an
        ///     overhang over a hole is no floor.
        /// </summary>
        private static bool IsSafe(in ChunkVoxelData chunk, VoxelRegistry registry, int x, int z, int height){
            CollisionShapes shapes = registry.CollisionShapes;
            int from = math.min(height + 2, ChunkHeight - 1), to = math.max(height - Drop, 0);
            for (int dx = -Safe; dx <= Safe; dx++)
            for (int dz = -Safe; dz <= Safe; dz++){
                bool floor = false;
                for (int y = from; y >= to && !floor; y--){
                    ushort id = chunk.GetVoxel(new int3(x + dx, y, z + dz));
                    if (id == 0) continue;
                    if (shapes.LiquidOf(id) > 0f) return false;
                    floor = shapes.RangeOf(id).y > 0 && registry.TryGet(id, out Voxel voxel) && voxel && voxel.category is VoxelCategory.Terrain or VoxelCategory.Stone;
                }

                if (!floor) return false;
            }

            return true;
        }

        /// <summary>
        ///     The top block of earth or rock in a column when nothing solid and no liquid is over it; a tuft of grass or a layer
        ///     of snow may be. -1 when the column is something else.
        /// </summary>
        private static int OpenGround(in ChunkVoxelData chunk, VoxelRegistry registry, ushort ice, int x, int z){
            int top = -1, above = 0;
            ushort block = 0;
            for (int y = 0; y < ChunkHeight;){
                int height = chunk.RunUp(new int3(x, y, z), ChunkHeight - y, out ushort id);
                if (id != 0){
                    if (IsGround(registry, ice, id)){
                        top = y + height - 1;
                        block = id;
                        above = 0;
                    }
                    else above += BlocksSky(registry, id) ? ChunkHeight : height;
                }

                y += height;
            }

            return block != 0 && above <= 1 ? top : -1;
        }

        private static bool IsGround(VoxelRegistry registry, ushort ice, ushort id){
            return id != ice && registry.TryGet(id, out Voxel voxel) && voxel && voxel.category is VoxelCategory.Terrain or VoxelCategory.Stone &&
                   voxel.PlantGround != VoxelPlantGround.None && voxel.layers <= 1 && registry.CollisionShapes.RangeOf(id).Equals(registry.CollisionShapes.SolidRange);
        }

        /// <summary>A block one bumps into or swims in; a layer of snow is neither.</summary>
        private static bool BlocksSky(VoxelRegistry registry, ushort id){
            if (registry.CollisionShapes.LiquidOf(id) > 0f) return true;
            return registry.CollisionShapes.RangeOf(id).y > 0 && !(registry.TryGet(id, out Voxel voxel) && voxel && voxel.layers > 1);
        }
    }
}
