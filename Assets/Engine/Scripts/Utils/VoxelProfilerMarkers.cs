
namespace Engine.Scripts.Utils{
    /// <summary>
    ///     One <see cref="StageMarker" /> per pipeline stage. All names start with "Voxel." so the
    ///     stages can be filtered in the Profiler.
    /// </summary>
    internal static class VoxelProfilerMarkers{
        // Scheduler ticks (VoxelEngineScheduler round robin)
        internal static readonly StageMarker SchedulerData = new("Voxel.Scheduler.Data");
        internal static readonly StageMarker SchedulerLight = new("Voxel.Scheduler.Light");
        internal static readonly StageMarker SchedulerMesh = new("Voxel.Scheduler.Mesh");
        internal static readonly StageMarker SchedulerCollider = new("Voxel.Scheduler.Collider");

        // Data generation (ChunkScheduler / ChunkJob)
        internal static readonly StageMarker DataGenSchedule = new("Voxel.DataGen.Schedule");
        internal static readonly StageMarker DataGenComplete = new("Voxel.DataGen.Complete");

        // The items of the data collect, inside DataGenComplete: per chunk of the batch the wait for the jobs that
        // read the chunk the store evicts next, its eviction, and the add with the upload to the renderer
        internal static readonly StageMarker DataGenEvictWait = new("Voxel.DataGen.EvictWait");
        internal static readonly StageMarker DataGenEvict = new("Voxel.DataGen.Evict");
        internal static readonly StageMarker DataGenAdd = new("Voxel.DataGen.Add");

        // Light (LightScheduler / LightJob / LightEditJob)
        internal static readonly StageMarker LightSchedule = new("Voxel.Light.Schedule");
        internal static readonly StageMarker LightComplete = new("Voxel.Light.Complete");
        internal static readonly StageMarker LightEdit = new("Voxel.Light.Edit");

        // Collider mesh build (CMeshBuildScheduler / CMeshBuildJob)
        internal static readonly StageMarker MeshBuildSchedule = new("Voxel.MeshBuild.Schedule");
        internal static readonly StageMarker MeshBuildComplete = new("Voxel.MeshBuild.Complete");

        // Collider bake (ColliderBakeScheduler / ColliderBuildJob)
        internal static readonly StageMarker ColliderBakeSchedule = new("Voxel.ColliderBake.Schedule");
        internal static readonly StageMarker ColliderBakeComplete = new("Voxel.ColliderBake.Complete");

        // GPU side (VoxelWorldRenderer and handlers)
        internal static readonly StageMarker GpuUploadChunk = new("Voxel.GpuUpload.ChunkData");
        internal static readonly StageMarker PointBuildDispatch = new("Voxel.PointBuild.Dispatch");
        internal static readonly StageMarker PointBuildCopy = new("Voxel.PointBuild.Copy");
        internal static readonly StageMarker RenderRebuildBuffers = new("Voxel.Render.RebuildBuffers");
        internal static readonly StageMarker RenderCulling = new("Voxel.Render.Culling");
        internal static readonly StageMarker RenderDraw = new("Voxel.Render.Draw");
        internal static readonly StageMarker PointBuildComplete = new("Voxel.PointBuild.Complete");
        internal static readonly StageMarker RenderRelease = new("Voxel.Render.Release");
        internal static readonly StageMarker BiomeTintUpload = new("Voxel.GpuUpload.BiomeTint");

        // The three steps of a stage's turn (JobStateHandler.Update), whatever the stage
        internal static readonly StageMarker SchedulerCollect = new("Voxel.Scheduler.Collect");
        internal static readonly StageMarker SchedulerScan = new("Voxel.Scheduler.Scan");
        internal static readonly StageMarker SchedulerDispatch = new("Voxel.Scheduler.Dispatch");

        // Focus update: the check every 0.5 s whether the focus moved (VoxelWorld.TryFocusUpdate), then the update and
        // its parts (VoxelEngineScheduler.FocusUpdate)
        internal static readonly StageMarker FocusCheck = new("Voxel.Focus.Check");
        internal static readonly StageMarker FocusUpdate = new("Voxel.Focus.Update");
        internal static readonly StageMarker FocusData = new("Voxel.Focus.Data");
        internal static readonly StageMarker FocusLight = new("Voxel.Focus.Light");
        internal static readonly StageMarker FocusMesh = new("Voxel.Focus.Mesh");
        internal static readonly StageMarker FocusCollider = new("Voxel.Focus.Collider");
        internal static readonly StageMarker FocusChunkStore = new("Voxel.Focus.ChunkStore");
        internal static readonly StageMarker FocusPool = new("Voxel.Focus.Pool");

        // The main thread waits for a job that still runs, because data the job reads is about to change
        internal static readonly StageMarker WaitColliderBake = new("Voxel.Wait.ColliderBake");
        internal static readonly StageMarker WaitMeshBuild = new("Voxel.Wait.MeshBuild");
        internal static readonly StageMarker WaitLight = new("Voxel.Wait.Light");

        // Eviction and reuse (ChunkManager, ChunkPool)
        internal static readonly StageMarker ChunkUnload = new("Voxel.Chunk.Unload");
        internal static readonly StageMarker PoolClaimPartition = new("Voxel.Pool.ClaimPartition");
        internal static readonly StageMarker PoolReclaimChunk = new("Voxel.Pool.ReclaimChunk");
        internal static readonly StageMarker PoolActivateChunk = new("Voxel.Pool.ActivateChunk");
        internal static readonly StageMarker PoolDeactivateChunk = new("Voxel.Pool.DeactivateChunk");
        internal static readonly StageMarker PartitionClear = new("Voxel.Partition.Clear");

        // Parts of the mesh batch apply, and the collider assignment of a partition
        internal static readonly StageMarker MeshBuildClaim = new("Voxel.MeshBuild.Claim");
        internal static readonly StageMarker MeshBuildApply = new("Voxel.MeshBuild.Apply");

        // The start of every mesh collect (also of a resumed one): Complete of the mesh job and the wait for a
        // running collider bake, before the first claim. The same bake wait inside a pool claim is not in here
        internal static readonly StageMarker MeshBuildWaitBake = new("Voxel.MeshBuild.WaitBake");

        // The dispatch of the mesh stage taking its partitions from the queue, before the claims of the empty
        // partitions and the start of the mesh job
        internal static readonly StageMarker MeshBuildDequeue = new("Voxel.MeshBuild.Dequeue");
        internal static readonly StageMarker ColliderAssign = new("Voxel.Collider.Assign");
    }
}
