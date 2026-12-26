using Engine.Scripts.Data;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.Utils.Extensions;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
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

            WriteToChunkData(chunkVoxels, out voxelData);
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

            ApplyBottomLayer(vox, origin, config.WorldGen);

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

        /// <summary>
        ///     Spare nodes on top of the generated runs, so the first edits of a chunk do not grow its list.
        /// </summary>
        private const int EditSlack = 16;

        /// <summary>
        ///     Initial node capacity of the Temp run list; it grows for chunks with more runs.
        /// </summary>
        private const int TempRunCapacity = 4096;

        /// <summary>
        ///     Writes uncompressed voxel data into the chunk using run-length encoding (RLE) compaction.
        ///     The runs go into a Temp list first and are then copied into a list of their exact size: a fixed
        ///     reservation would hold hundreds of KiB per loaded chunk, far more than the runs of a generated chunk.
        ///     A run ends where a voxel differs from the one before it, so <see cref="NextChange" /> looks for that in
        ///     words of several voxels.
        /// </summary>
        /// <param name="airFrom">
        ///     The layer from which on every voxel of <paramref name="vox" /> is air: those layers are added as runs of
        ///     air without reading them (DEC-232; the density generator's chunks end below the build height).
        /// </param>
        internal static unsafe void WriteToChunkData(NativeArray<ushort> vox, out ChunkVoxelData data, int airFrom = ChunkHeight){
            UnsafeIntervalList<ushort> runs = new(TempRunCapacity, Allocator.Temp);
            ushort last = 0;
            int run = 0;
            bool hasLast = false;
            int read = math.clamp(airFrom, 0, ChunkSize.y);
            int air = ChunkSize.y - read;
            ushort* voxels = (ushort*)vox.GetUnsafeReadOnlyPtr();
            for (int x = 0; x < ChunkSize.x; x++)
            for (int z = 0; z < ChunkSize.z; z++){
                if (read > 0){
                    // The heights of a column lie next to each other
                    ushort* column = voxels + ChunkSize.Flatten(x, 0, z);
                    if (!hasLast || column[0] != last){
                        if (hasLast) runs.AddInterval(last, run);
                        last = column[0];
                        run = 0;
                        hasLast = true;
                    }

                    int from = 0;
                    for (int y = NextChange(column, 1, read); y < read; y = NextChange(column, y + 1, read)){
                        runs.AddInterval(last, run + y - from);
                        last = column[y];
                        run = 0;
                        from = y;
                    }

                    run += read - from;
                }

                if (air == 0) continue;
                if (hasLast && last == 0){
                    run += air;
                    continue;
                }

                if (hasLast) runs.AddInterval(last, run);
                last = 0;
                run = air;
                hasLast = true;
            }

            if (hasLast && run > 0) runs.AddInterval(last, run);

            data = new ChunkVoxelData(runs.CompressedLength + EditSlack);
            int start = 0;
            for (int n = 0; n < runs.CompressedLength; n++){
                UnsafeIntervalList<ushort>.Node node = runs.NodeAt(n);
                data.AddVoxels(node.Value, node.Count - start);
                start = node.Count;
            }

            runs.Dispose();
        }

        /// <summary>
        ///     The first height from <paramref name="y" /> (at least 1) on whose voxel differs from the one below it, or
        ///     <paramref name="end" />: a column against itself one voxel lower, 16 voxels at a time, then 4.
        /// </summary>
        private static unsafe int NextChange(ushort* column, int y, int end){
            for (; y + 16 <= end; y += 16){
                ulong* here = (ulong*)(column + y), below = (ulong*)(column + y - 1);
                if (((here[0] ^ below[0]) | (here[1] ^ below[1]) | (here[2] ^ below[2]) | (here[3] ^ below[3])) != 0) break;
            }

            for (; y + 4 <= end; y += 4){
                ulong differ = *(ulong*)(column + y) ^ *(ulong*)(column + y - 1);
                if (differ != 0) return y + (math.tzcnt(differ) >> 4);
            }

            while (y < end && column[y] == column[y - 1]) y++;
            return y;
        }
    }
}
