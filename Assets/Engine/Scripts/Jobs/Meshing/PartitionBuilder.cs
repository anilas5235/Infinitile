using System.Collections.Generic;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.World;
using Unity.Mathematics;

namespace Engine.Scripts.Jobs.Meshing{
    /// <summary>
    ///     What the mesh stage does with the partitions it took from its queue: it claims them in the pool and asks the
    ///     renderer for their geometry, which a compute shader builds. There is no job, so nothing here waits.
    /// </summary>
    internal sealed class PartitionBuilder{
        private readonly ChunkManager _chunkManager;
        private readonly ChunkPool _chunkPool;
        private readonly VoxelWorld _world;
        private readonly int _buildBacklogLimit; // waiting GPU builds up to which the next batch is dispatched

        /// <summary>Partitions whose geometry was requested since the world was built; one built again counts again.</summary>
        internal int RequestedPartitions{ get; private set; }

        /// <summary>Partitions without a voxel that became active without a GPU build.</summary>
        internal int PartitionsWithoutMesh{ get; private set; }

        internal PartitionBuilder(VoxelEngineSettings settings, ChunkManager chunkManager, ChunkPool chunkPool, VoxelWorld world){
            _chunkManager = chunkManager;
            _chunkPool = chunkPool;
            _world = world;
            // Follows the draw distance and is fixed here, when the world is built
            _buildBacklogLimit = 2 * settings.Scheduler.BuildSlotsAt(settings.Chunk.ActiveDrawDistance);
        }

        /// <summary>
        ///     True while more partitions of earlier batches wait in the renderer for a GPU build slot than two rounds
        ///     of its slots take: the slots do not run empty between two mesh batches, and the waiting list stays
        ///     short enough to follow the focus. Always false without a renderer.
        /// </summary>
        internal bool RendererBehind => _world.PendingPartitionBuilds > _buildBacklogLimit;

        /// <summary>
        ///     Makes a partition with voxels active. It keeps the remesh flag until <see cref="Request" />: one whose
        ///     build is not requested after all, because a later claim unloaded a chunk beside it, is active without
        ///     geometry, and the flag makes a scan find it once its neighbourhood is back.
        /// </summary>
        internal void Claim(int3 pos){
            if (_chunkPool.IsPartitionActive(pos) || !_chunkManager.IsChunkLoaded(pos.xz)) return;
            _chunkManager.FlagReMesh(pos);
            _chunkPool.ClaimPartition(pos);
        }

        /// <summary>
        ///     Asks the renderer for the geometry of claimed partitions, as their voxels are now. The remesh flags are
        ///     consumed here, so an edit afterwards flags its partition again and it is built once more.
        /// </summary>
        internal void Request(HashSet<int3> partitions){
            using StageMarker.Scope _ = VoxelProfilerMarkers.MeshBuildRequest.Auto();
            foreach (int3 pos in partitions) _chunkManager.ReMeshStarted(pos);
            RequestedPartitions += partitions.Count;
            _world.RequestPartitionBuild(partitions);
        }

        /// <summary>
        ///     Makes a partition without a voxel active: it has no geometry, because every face belongs to the voxel it
        ///     is a face of. No GPU build is requested. The partition counts in the pool like any other, so the pool
        ///     evicts as before; an edit that places a block in it flags it for remeshing.
        /// </summary>
        internal void ApplyEmpty(int3 pos){
            _chunkManager.ReMeshStarted(pos);
            // Already active: it has no geometry, because a partition that ever held a voxel keeps its bit
            if (_chunkPool.IsPartitionActive(pos) || !_chunkManager.IsChunkLoaded(pos.xz)) return;

            _chunkPool.ClaimPartition(pos);
            // The claim reclaims the farthest partition of a full pool, which may be this one
            if (_chunkPool.IsPartitionActive(pos)) PartitionsWithoutMesh++;
        }
    }
}
