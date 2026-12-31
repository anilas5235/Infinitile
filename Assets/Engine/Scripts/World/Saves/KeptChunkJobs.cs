using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Utils.Collections;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace Engine.Scripts.World.Saves{
    /// <summary>
    ///     Packs the data of a chunk that left memory, and releases it. When that does not work nothing is released: the data
    ///     itself stays the copy.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal unsafe struct PackChunkJob : IJob{
        [ReadOnly] public ChunkNames Names;
        public ChunkVoxelData Data;
        [NativeDisableUnsafePtrRestriction] public PackedChunk* Into;

        public void Execute(){
            if (!PackedChunk.TryPack(Data, Names, out PackedChunk packed)) return;
            *Into = packed;
            Data.Dispose();
        }
    }

    /// <summary>The copy a chunk is made from again: packed, or the data itself where packing did not work.</summary>
    internal unsafe struct KeptChunkSource{
        public PackedChunk* Packed;

        /// <summary>Only there while <see cref="Packed" /> holds nothing.</summary>
        public ChunkVoxelData Raw;
    }

    /// <summary>
    ///     Makes kept chunks from their copies, in place of <c>DensityChunkJob</c>. The copies stay as they are. An index whose copy
    ///     cannot be read leaves its result empty.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal unsafe struct UnpackChunksJob : IJobParallelFor{
        [ReadOnly] public NativeArray<KeptChunkSource> Sources;
        [ReadOnly] public ChunkNames Names;
        [ReadOnly] public VoxelViewTable View;
        [WriteOnly] public NativeArray<ChunkVoxelData> Results;

        public void Execute(int index){
            KeptChunkSource source = Sources[index];
            ChunkVoxelData data;
            if (source.Packed->Bytes == null) data = CopyOf(source.Raw);
            else if (!source.Packed->TryUnpack(Names, out data)) return;
            data.CreateLinks(View);
            Results[index] = data;
        }

        private static ChunkVoxelData CopyOf(in ChunkVoxelData raw){
            int runs = raw.Data.CompressedLength, start = 0;
            ChunkVoxelData copy = new(runs + ChunkPasses.EditSlack);
            for (int n = 0; n < runs; n++){
                UnsafeIntervalList<ushort>.Node run = raw.Data.NodeAt(n);
                copy.AddVoxels(run.Value, run.Count - start);
                start = run.Count;
            }

            copy.Biomes = CopyOf(raw.Biomes);
            copy.SurfaceBiomes = CopyOf(raw.SurfaceBiomes);
            copy.CaveBiomeCells = CopyOf(raw.CaveBiomeCells);
            return copy;
        }

        private static UnsafeList<byte> CopyOf(in UnsafeList<byte> from){
            if (!from.IsCreated) return default;
            UnsafeList<byte> copy = new(from.Length, ChunkLists.Allocator);
            copy.AddRange(from);
            return copy;
        }
    }
}
