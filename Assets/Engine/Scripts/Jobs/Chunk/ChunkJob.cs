using Engine.Scripts.Data;
using Engine.Scripts.Utils.Extensions;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Jobs.Chunk{
    /// <summary>
    ///     Parallel job that procedurally generates chunk data (terrain, vegetation)
    ///     for multiple chunks in parallel.
    ///     The job calls <c>WorldSampler</c>, so it compiles synchronously with strict float mode; a Mono
    ///     fallback during async compilation or a relaxed float mode could otherwise change the generated world.
    /// </summary>
    [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Strict)]
    internal partial struct ChunkJob : IJobParallelFor{
        [ReadOnly] public NativeList<int2> Jobs; // Chunk world positions
        [WriteOnly] public NativeParallelHashMap<int2, ChunkVoxelData>.ParallelWriter Results; // Result mapping
        [ReadOnly] public GeneratorConfig Config;

        /// <summary>
        ///     Executes chunk generation for the given job index and writes the result into the hash map.
        /// </summary>
        /// <param name="index">Index of the chunk position in the <see cref="Jobs" /> list.</param>
        public void Execute(int index){
            int2 position = Jobs[index];
            GenerateChunkData(position, out ChunkVoxelData voxelData);
            Results.TryAdd(position, voxelData);
        }

        /// <summary>
        ///     Generates all voxel data for a given chunk (terrain, caves, vegetation).
        /// </summary>
        private void GenerateChunkData(int2 chunkPos, out ChunkVoxelData voxelData){
            int surfaceArea = ChunkSize.x * ChunkSize.z;

            int3 chunkWorldPos = ChunkSize.MemberMultiply(chunkPos.x, 0, chunkPos.y);

            NativeArray<ushort> chunkVoxels = new(VoxelsPerChunk, Allocator.Temp);
            NativeArray<ChunkColumn> chunkColumns = new(surfaceArea, Allocator.Temp);

            GenerateVoxels(ref Config, chunkWorldPos, chunkVoxels, chunkColumns, true);

            ChunkPasses.WriteToChunkData(chunkVoxels, out voxelData);
            WriteBiomes(chunkColumns, ref voxelData);

            chunkVoxels.Dispose();
            chunkColumns.Dispose();
        }

        /// <summary>
        ///     The voxels of one chunk-sized block at <paramref name="origin" /> (a multiple of the chunk size is not
        ///     required: every pass is a function of world coordinates), in pass order: column maps, flora decisions,
        ///     surface cover, terrain fill, the ores and cave passes, the bottom layer, then the vegetation. Shared by the chunk
        ///     job and the region queries (slices, cave volume), so they see the same world.
        /// </summary>
        /// <param name="vox">Chunk-sized voxel buffer, written completely.</param>
        /// <param name="columns">Chunk-sized column buffer, written completely.</param>
        /// <param name="flora">
        ///     Decide and place the vegetation; without it the flora ring is not sampled and the columns keep no flora
        ///     species.
        /// </param>
        internal static void GenerateVoxels(ref GeneratorConfig config, int3 origin, NativeArray<ushort> vox,
            NativeArray<ChunkColumn> columns, bool flora){
            FloraGrid floraGrid = new(flora ? config.WorldGen.FloraPadding : 0, Allocator.Temp);

            PrepareChunkMaps(ref config, ref origin, columns, ref floraGrid);
            if (flora) DecideFlora(ref floraGrid, columns, origin, config.WorldGen);
            ApplySurfaceCover(columns, origin, config.WorldGen, floraGrid.Cache);

            FillTerrain(vox, columns, ref config);
            CaveColumnData caves = default;
            if (config.WorldGen.Caves.Enabled){
                PlaceOres(vox, origin, config.WorldGen);
                caves = new CaveColumnData(floraGrid.Padding, Allocator.Temp);
                PrepareCaveColumns(ref caves, columns, config.WorldGen);
                if (flora) RegisterCaveProbes(ref caves, floraGrid, columns, origin, config.WorldGen);
                CarveCaverns(vox, caves, origin, config.WorldGen);
                CarveWorms(vox, ref caves, origin, config.WorldGen, floraGrid.Cache);
                FillLava(vox, caves, origin, config.WorldGen);
            }

            ChunkPasses.ApplyBottomLayer(vox, origin, config.WorldGen);

            if (flora) PlaceVegetation(vox, columns, floraGrid, ref caves, origin, ref config);

            caves.Dispose();
            floraGrid.Dispose();
        }

        /// <summary>
        ///     Keeps the hard biome of every column with the chunk (<see cref="ChunkVoxelData.Biomes" />), for the
        ///     water's biome colour. Same column order as <paramref name="columns" />.
        /// </summary>
        internal static void WriteBiomes(NativeArray<ChunkColumn> columns, ref ChunkVoxelData data){
            data.CreateBiomes();
            for (int i = 0; i < columns.Length; i++) data.Biomes[i] = (byte)math.min((int)columns[i].Biome, byte.MaxValue);
        }
    }
}
