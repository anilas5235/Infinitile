using System.Runtime.CompilerServices;
using Engine.Scripts.Data;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Jobs.Chunk{
    /// <summary>
    ///     The passes of a chunk job on the voxels alone: ores, large veins, geodes, deep slate, obsidian, the bedrock floor and
    ///     the writing of the runs. Every pass reads only world coordinates, the seed and the config, so a voxel is the same in
    ///     every chunk that contains it. Burst compiles them with the options of the job that calls them.
    /// </summary>
    internal static partial class ChunkPasses{
        /// <summary>
        ///     Bedrock floor: all of y 0, and y 1 and y 2 where a 3D hash falls below their share, so the floor is
        ///     ragged rather than flat (like the bedrock layer of Minecraft's terrain generator). Runs last among the
        ///     cave passes, so nothing carves it.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ApplyBottomLayer(NativeArray<ushort> vox, int3 origin, in WorldGenConfig cfg){
            ref readonly CaveConfig caves = ref cfg.Caves;
            ushort bedrock = caves.BedrockVoxel;
            if (!caves.Enabled || bedrock == 0) return;

            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++){
                int wx = origin.x + x, wz = origin.z + z;
                vox[ChunkSize.Flatten(x, 0, z)] = bedrock;
                if (Hash.Hash01(wx, 1, wz, cfg.Seed, HashSalts.BedrockLayer1) < caves.BedrockChance1)
                    vox[ChunkSize.Flatten(x, 1, z)] = bedrock;
                if (Hash.Hash01(wx, 2, wz, cfg.Seed, HashSalts.BedrockLayer2) < caves.BedrockChance2)
                    vox[ChunkSize.Flatten(x, 2, z)] = bedrock;
            }
        }

        /// <summary>
        ///     Spare nodes on top of the generated runs, so the first edits of a chunk do not grow its list.
        /// </summary>
        internal const int EditSlack = 16;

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
