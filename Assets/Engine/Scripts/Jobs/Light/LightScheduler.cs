using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Jobs.Light{
    /// <summary>
    ///     Schedules <see cref="LightJob" /> batches for chunks whose 3 × 3 neighbourhood has voxel data and
    ///     applies the results to the chunks (<see cref="Data.Chunk.LightReady" />). Runs the incremental
    ///     <see cref="LightEditJob" /> synchronously after each voxel edit, once for the voxels of one chunk.
    /// </summary>
    internal sealed class LightScheduler : JobScheduler{
        private readonly ChunkManager _chunkManager;
        private readonly VoxelRegistry _voxelRegistry;
        private readonly VoxelWorld _world;

        /// <summary>Indicates whether the scheduler is ready to start a new batch.</summary>
        internal bool IsReady = true;

        private JobHandle _handle;
        private NativeList<int2> _jobs;
        private NativeParallelHashMap<int2, ChunkLightData> _results;
        private int _nextApply; // the next job of the batch whose light Complete applies; it continues there after a cut
        private bool _applying; // Complete is applying: a listener's CompleteIfRunning returns at once

        /// <summary>
        ///     For measurements only: true makes <see cref="Complete" /> apply the whole batch in one item of the
        ///     frame's budget, as the old collect did.
        /// </summary>
        internal bool ApplyInOneItem;

        // Reused per edit
        private NativeArray<ChunkVoxelData> _editVoxels;
        private NativeArray<ChunkLightData> _editLights;
        private NativeArray<byte> _editChangedPartitions;
        private NativeList<int3> _editPositions;
        private NativeList<ushort> _editOldVoxels;
        private readonly Data.Chunk[] _editChunks = new Data.Chunk[LightEditJob.ChunkCount];

        internal LightScheduler(VoxelEngineSettings settings, ChunkManager chunkManager, VoxelRegistry voxelRegistry,
            VoxelWorld world){
            _chunkManager = chunkManager;
            _voxelRegistry = voxelRegistry;
            _world = world;
            int batch = math.max(1, settings.Scheduler.lightBatchSize);
            _jobs = new NativeList<int2>(batch, Allocator.Domain);
            _results = new NativeParallelHashMap<int2, ChunkLightData>(batch, Allocator.Domain);
            _editVoxels = new NativeArray<ChunkVoxelData>(LightEditJob.ChunkCount, Allocator.Domain);
            _editLights = new NativeArray<ChunkLightData>(LightEditJob.ChunkCount, Allocator.Domain);
            _editChangedPartitions = new NativeArray<byte>(LightEditJob.ChunkCount * PartitionsPerChunk, Allocator.Domain);
            _editPositions = new NativeList<int3>(ChunkManager.BulkEditLightThreshold, Allocator.Domain);
            _editOldVoxels = new NativeList<ushort>(ChunkManager.BulkEditLightThreshold, Allocator.Domain);

            // The job reads the voxel data of the batch's 3 × 3 neighbourhoods
            _chunkManager.LightJobReading += CompleteIfRunning;
            _chunkManager.VoxelsEdited += OnVoxelsEdited;
        }

        /// <summary>Gets a value indicating whether the scheduled batch has completed.</summary>
        internal bool IsComplete => _handle.IsCompleted;

        /// <summary>True while a started batch's job has not finished on the worker threads.</summary>
        internal bool Running => !IsReady && !_handle.IsCompleted;

        /// <summary>Starts a Burst light job for the given chunks (all 3 × 3 neighbourhoods must be loaded).</summary>
        internal void Start(HashSet<int2> jobs){
            using StageMarker.Scope _ = VoxelProfilerMarkers.LightSchedule.Auto();
            StartRecord();
            IsReady = false;
            foreach (int2 j in jobs) _jobs.Add(j);
            if (_results.Capacity < _jobs.Length) _results.Capacity = _jobs.Length;

            LightJob job = new(){
                Jobs = _jobs,
                Chunks = _chunkManager.GetLightJobChunks(jobs),
                Table = _voxelRegistry.GetLightTable(),
                Results = _results.AsParallelWriter()
            };

            _handle = job.Schedule(_jobs.Length, 1);
        }

        /// <summary>
        ///     Waits for the batch and hands the light to the chunks (a chunk unloaded meanwhile drops its result).
        ///     Applying only assigns light data and raises <see cref="VoxelWorld.ChunkLightChanged" />, so it is safe
        ///     to run from the <see cref="CompleteIfRunning" /> callback as well; a listener's call while the light
        ///     is applied returns at once.
        ///     Items of work for <paramref name="budget" />: the light of every chunk of the batch. When the budget
        ///     runs out in between, the batch stays unfinished (<see cref="IsReady" /> false) and the next call
        ///     continues with the next chunk; <see cref="CompleteIfRunning" /> applies the rest at once.
        /// </summary>
        /// <param name="budget">The frame's budget; null means no limit.</param>
        /// <returns>True when the batch is applied; false when the budget cut the call.</returns>
        internal bool Complete(FrameBudget budget = null){
            if (IsReady || _applying) return true;
            budget ??= FrameBudget.Unlimited;
            using StageMarker.Scope _ = VoxelProfilerMarkers.LightComplete.Auto();
            _handle.Complete();

            _applying = true;
            try{
                if (ApplyInOneItem && !budget.Next()) return false;

                while (_nextApply < _jobs.Length){
                    if (!ApplyInOneItem && !budget.Next()) return false;

                    int2 pos = _jobs[_nextApply++];
                    if (!_results.TryGetValue(pos, out ChunkLightData light)) continue;

                    _results.Remove(pos); // the chunk owns the light now; Dispose must not release it
                    if (_chunkManager.ApplyLight(pos, light, out Data.Chunk chunk))
                        _world.RaiseChunkLightChanged(chunk);
                }
            }
            finally{
                _applying = false;
            }

            IsReady = true;
            _nextApply = 0;
            _jobs.Clear();
            _results.Clear();
            StopRecord();
            return true;
        }

        /// <summary>
        ///     Completes and applies the running batch before the chunk manager writes or disposes voxel data
        ///     the job reads. Applying here keeps light and voxel data consistent: an edit right after this sees
        ///     the light of the pre-edit data and updates it incrementally.
        /// </summary>
        internal void CompleteIfRunning(){
            if (IsReady || _applying) return;
            using StageMarker.Scope _ = VoxelProfilerMarkers.WaitLight.Auto();
            Complete();
        }

        /// <summary>
        ///     Incremental update after voxels of chunk <paramref name="center" /> changed: their world positions and the
        ///     voxels they held. Needs the 3 × 3 chunks around it lit; otherwise the lit ones are invalidated and re-lit by the light job.
        /// </summary>
        private void OnVoxelsEdited(int2 center, List<(int3 position, ushort old)> edits){
            using StageMarker.Scope _ = VoxelProfilerMarkers.LightEdit.Auto();
            bool allLit = true;

            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++){
                int k = LightEditJob.ChunkIndex(new int2(dx, dz));
                _chunkManager.TryGetChunk(center + new int2(dx, dz), out _editChunks[k]);
                allLit &= _editChunks[k] != null && _editChunks[k].LightReady;
            }

            if (!allLit){
                for (int k = 0; k < LightEditJob.ChunkCount; k++)
                    if (_editChunks[k] != null)
                        _chunkManager.InvalidateLight(_editChunks[k].Position);
                System.Array.Clear(_editChunks, 0, _editChunks.Length);
                return;
            }

            // No job reads light lists (the renderer copies them on the main thread), and SetVoxel already completed
            // the readers of the edited chunk's voxels, so the lists are replaced without waiting for jobs.
            for (int k = 0; k < LightEditJob.ChunkCount; k++){
                _editVoxels[k] = _editChunks[k].VoxelData;
                _editLights[k] = _editChunks[k].LightData;
            }

            _editPositions.Clear();
            _editOldVoxels.Clear();
            foreach ((int3 position, ushort old) in edits){
                _editPositions.Add(position);
                _editOldVoxels.Add(old);
            }

            new LightEditJob{
                Table = _voxelRegistry.GetLightTable(),
                Voxels = _editVoxels,
                Lights = _editLights,
                CenterChunk = center,
                Positions = _editPositions.AsArray(),
                OldVoxels = _editOldVoxels.AsArray(),
                ChangedPartitions = _editChangedPartitions
            }.Run();

            for (int k = 0; k < LightEditJob.ChunkCount; k++){
                Data.Chunk chunk = _editChunks[k];
                chunk.LightData = _editLights[k];
                bool changed = false;
                for (int y = 0; y < PartitionsPerChunk; y++){
                    if (_editChangedPartitions[k * PartitionsPerChunk + y] == 0) continue;
                    _chunkManager.FlagReMesh(new int3(chunk.Position.x, y, chunk.Position.y));
                    changed = true;
                }

                if (changed) _world.RaiseChunkLightChanged(chunk);
                _editChunks[k] = null;
            }
        }

        /// <summary>Waits for the running job without applying its results (registries are about to be released).</summary>
        internal void CompleteJob(){
            _handle.Complete();
        }

        /// <summary>Disposes all native containers; results of a batch that was never applied are released.</summary>
        internal void Dispose(){
            _chunkManager.LightJobReading -= CompleteIfRunning;
            _chunkManager.VoxelsEdited -= OnVoxelsEdited;
            _handle.Complete();

            foreach (KeyValue<int2, ChunkLightData> r in _results) r.Value.Dispose();
            _jobs.Dispose();
            _results.Dispose();
            _editVoxels.Dispose();
            _editLights.Dispose();
            _editChangedPartitions.Dispose();
            _editPositions.Dispose();
            _editOldVoxels.Dispose();
        }
    }
}
