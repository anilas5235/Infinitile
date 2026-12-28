using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Light;
using Engine.Scripts.Jobs.Meshing;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.World;
using Unity.Mathematics;

namespace Engine.Scripts.Jobs.Core{
    /// <summary>
    ///     Central scheduler that orchestrates the data, light and mesh stages. Every frame one stage gets a
    ///     turn (collect its finished batch, look for work, start the next batch); the stages take turns round
    ///     robin, and a stage that sleeps or still waits for its batch passes the frame on to the next one.
    ///     The main-thread time of a turn is bounded by <see cref="SchedulerSettings.mainThreadBudgetMs" />: a turn
    ///     that runs out of it continues in the next frame (see <see cref="FrameBudget" />, <see cref="StageRing" />).
    ///     Manages separate priority queues and selects batches according to scheduler settings.
    /// </summary>
    public class VoxelEngineScheduler{
        private readonly PartitionBuilder _partitionBuilder;
        private readonly ChunkManager _chunkManager;
        private readonly ChunkPool _chunkPool;
        private readonly ChunkScheduler _chunkScheduler;

        private readonly DataJobStateHandler _dataJobHandler;
        private readonly LightJobStateHandler _lightJobHandler;
        private readonly LightScheduler _lightScheduler;
        private readonly MeshJobStateHandler _meshJobHandler;

        private readonly StageRing _ring;

        /// <summary>
        ///     Creates a new scheduler and initializes all job queues and state handlers.
        /// </summary>
        /// <param name="settings">The voxel engine settings.</param>
        /// <param name="partitionBuilder">Claims partitions and requests their geometry for the mesh stage.</param>
        /// <param name="chunkScheduler">The chunk data generation scheduler.</param>
        /// <param name="chunkManager">The chunk manager.</param>
        /// <param name="chunkPool">The chunk pool.</param>
        /// <param name="lightScheduler">The light scheduler.</param>
        internal VoxelEngineScheduler(VoxelEngineSettings settings,
            PartitionBuilder partitionBuilder,
            ChunkScheduler chunkScheduler,
            ChunkManager chunkManager,
            ChunkPool chunkPool,
            LightScheduler lightScheduler){
            _partitionBuilder = partitionBuilder;
            _lightScheduler = lightScheduler;
            _chunkScheduler = chunkScheduler;
            _chunkManager = chunkManager;
            _chunkPool = chunkPool;

            _meshJobHandler = new MeshJobStateHandler(settings, chunkManager, chunkPool, partitionBuilder);
            _lightJobHandler = new LightJobStateHandler(settings, chunkManager, chunkPool, lightScheduler,
                _meshJobHandler);
            _dataJobHandler =
                new DataJobStateHandler(settings, chunkManager, chunkPool, chunkScheduler, _lightJobHandler);

            // One profiler marker per scheduler stage
            _ring = new StageRing(
                new IPipelineStage[]{ _dataJobHandler, _lightJobHandler, _meshJobHandler },
                new[]{
                    VoxelProfilerMarkers.SchedulerData, VoxelProfilerMarkers.SchedulerLight,
                    VoxelProfilerMarkers.SchedulerMesh
                });
            Budget = new FrameBudget(settings.Scheduler.mainThreadBudgetMs,
                capShare: settings.Scheduler.cappedFrameSpareShare,
                fastCapShare: settings.Scheduler.fastCapBudgetShare);

            _chunkManager.OnRemeshRequested += OnRemesh;
            _chunkManager.OnLightInvalidated += OnLightInvalidated;
            _chunkManager.OnChunkUnloaded += OnChunkUnloaded;

            // Under a frame budget the data stage looks whether a job it would wait for still runs and tries again in
            // the next frame, instead of blocking the main thread on it.
            _chunkScheduler.EvictionReadersRunning = EvictionReadersRunning;
        }

        /// <summary>
        ///     Whether a job that the eviction of <paramref name="position" /> would wait for still runs: the light job
        ///     reading its voxel data.
        /// </summary>
        private bool EvictionReadersRunning(int2 position){
            return _chunkManager.IsReadByLightJob(position) && _lightScheduler.Running;
        }

        /// <summary>
        ///     The main-thread time the stages may spend per frame, from
        ///     <see cref="SchedulerSettings.mainThreadBudgetMs" /> and
        ///     <see cref="SchedulerSettings.cappedFrameSpareShare" /> and <see cref="SchedulerSettings.fastCapBudgetShare" />
        ///     when the world is built; under a frame cap it follows the cap that is in force in the frame
        ///     (<see cref="FrameCap" />): it grows under a cap slower than 120 frames per second and shrinks under a
        ///     faster one. The focus update is
        ///     part of it since Engine spec §16.16: the world asks for one from a check every 0.5 s, when the focus moved to
        ///     another partition or its forward vector (quantised to 45°) changed, and its parts run first in the
        ///     next ticks, one item each (see <see cref="RequestFocusUpdate" />).
        /// </summary>
        internal FrameBudget Budget{ get; set; }

        /// <summary>
        ///     The last focus update has run and all three stages sleep: nothing to load, light or mesh around the focus. A
        ///     chunk that failed and waits for its next try is still to load.
        /// </summary>
        internal bool Idle => !FocusPending && _dataJobHandler.Sleeping && _lightJobHandler.Sleeping &&
                              _meshJobHandler.Sleeping && !_chunkScheduler.TryWaits;

        /// <summary>The state handlers and job schedulers of the stages, for measurements of the pipeline.</summary>
        internal DataJobStateHandler DataHandler => _dataJobHandler;

        internal LightJobStateHandler LightHandler => _lightJobHandler;
        internal MeshJobStateHandler MeshHandler => _meshJobHandler;
        internal ChunkScheduler DataJobs => _chunkScheduler;
        internal LightScheduler LightJobs => _lightScheduler;
        internal PartitionBuilder PartitionBuilds => _partitionBuilder;

        /// <summary>
        ///     Executes a scheduler tick: the first stage in round-robin order that has main-thread work gets the
        ///     frame, and the stage after it is first in line on the next tick. So at most one stage applies a batch
        ///     per frame, no frame is left unused while any stage has work, and a busy stage cannot starve the others.
        ///     A turn that uses up the frame's budget stops between two items of work and continues on the next
        ///     tick, before any other stage.
        /// </summary>
        /// <param name="focus">The focus position (e.g., player chunk root).</param>
        internal void ScheduleUpdate(PriorityUtil.Focus focus){
            // The frame cap is read every frame: a settings menu can change it while the world runs
            Budget.BeginFrame(Budget.FollowsCap ? FrameCap.PeriodMs() : 0f);
            LongestFocusItemMs = 0f;
            if (_chunkScheduler.TakeDueTry()) _dataJobHandler.WakeUp();
            if (FocusPending && !RunFocusParts()){
                // The budget ran out between two parts: no stage works on queues that are only partly updated
                LastStage = -1;
                Budget.EndFrame();
                return;
            }

            LastStage = _ring.Turn(focus, Budget);
            Budget.EndFrame();
        }

        /// <summary>
        ///     The stage that had the last frame's turn (0 data, 1 light, 2 mesh), or -1 when no stage had
        ///     work; for measurements.
        /// </summary>
        internal int LastStage{ get; private set; } = -1;

        #region Focus update

        /// <summary>
        ///     The parts of a focus update, one item of the frame's budget each: the three stage queues (prune the
        ///     entries outside the window, reprioritise the rest), the store's eviction queue and the pool's chunk
        ///     and partition queues.
        /// </summary>
        internal const int FocusParts = 6;

        private PriorityUtil.Focus _pendingFocus;
        private int _focusPart = FocusParts;

        /// <summary>
        ///     For measurements (Engine spec §16.16): when true, <see cref="RequestFocusUpdate" /> runs the whole focus update at
        ///     once, outside the budget, as before Engine spec §16.16.
        /// </summary>
        internal bool FocusInOneItem;

        /// <summary>
        ///     True while parts of the last requested focus update have not run yet, or chunks of the place the focus
        ///     jumped away from are left.
        /// </summary>
        internal bool FocusPending => _focusPart < FocusParts || _chunkPool.LeftBehind;

        /// <summary>The parts of the last requested focus update that have not run yet.</summary>
        internal int FocusPartsLeft => FocusParts - _focusPart;

        /// <summary>
        ///     The longest part of the focus update in the last frame in milliseconds, with the bookkeeping around
        ///     it; 0 in a frame without one. Only measured while <see cref="FrameBudget.TimeItems" /> is on.
        /// </summary>
        internal float LongestFocusItemMs{ get; private set; }

        /// <summary>
        ///     Asks for a focus update: it runs at the start of the next ticks (see <see cref="ScheduleUpdate" />),
        ///     one part per item of the frame's budget, before any stage has its turn. A request while parts of an
        ///     older one are left starts the parts again with the new focus.
        /// </summary>
        /// <param name="focus">The new focus position.</param>
        internal void RequestFocusUpdate(PriorityUtil.Focus focus){
            if (FocusInOneItem){
                _focusPart = FocusParts;
                FocusUpdate(focus);
                return;
            }

            _pendingFocus = focus;
            _focusPart = 0;
        }

        /// <summary>
        ///     Runs the pending parts of the focus update while the budget allows, then after a jump the evictions of
        ///     the old place, one item each (<see cref="ChunkPool.EvictLeftBehind" />). Under a frame budget an eviction
        ///     never waits for a job that still reads the chunk: the frame ends there, as in the collect of the data
        ///     stage. Returns false when the budget ran out, or such a job runs, before the last one.
        /// </summary>
        private bool RunFocusParts(){
            bool finished = true;
            using (VoxelProfilerMarkers.FocusUpdate.Auto()){
                while (FocusPending){
                    if (ReaderOfNextLeftBehindRuns() || !Budget.Next()){
                        finished = false;
                        break;
                    }

                    if (_focusPart < FocusParts) FocusPart(_focusPart++, _pendingFocus);
                    else _chunkPool.EvictLeftBehind();
                }
            }

            Budget.EndItem();
            if (Budget.TimeItems) LongestFocusItemMs = Budget.LongestItemMs;
            return finished;
        }

        private bool ReaderOfNextLeftBehindRuns(){
            return Budget.Limited && _focusPart == FocusParts && _chunkScheduler.EvictionReadersRunning != null &&
                   _chunkScheduler.EvictionReadersRunning(_chunkPool.NextLeftBehind);
        }

        private void FocusPart(int part, PriorityUtil.Focus focus){
            switch (part){
                case 0:
                    using (VoxelProfilerMarkers.FocusData.Auto()) _dataJobHandler.FocusUpdate(focus);
                    break;
                case 1:
                    using (VoxelProfilerMarkers.FocusLight.Auto()) _lightJobHandler.FocusUpdate(focus);
                    break;
                case 2:
                    using (VoxelProfilerMarkers.FocusMesh.Auto()) _meshJobHandler.FocusUpdate(focus);
                    break;
                case 3:
                    using (VoxelProfilerMarkers.FocusChunkStore.Auto()) _chunkManager.FocusUpdate(focus);
                    break;
                case 4:
                    using (VoxelProfilerMarkers.FocusPool.Auto()) _chunkPool.FocusUpdateChunks(focus);
                    break;
                default:
                    using (VoxelProfilerMarkers.FocusPool.Auto()) _chunkPool.FocusUpdatePartitions(focus);
                    break;
            }
        }

        /// <summary>
        ///     Runs every part of a focus update at once, outside the budget: prunes and reprioritises the queues
        ///     of the stages, the store and the pool. Drops the parts of a requested update that are left. For
        ///     <see cref="FocusInOneItem" /> and tests; the world asks with <see cref="RequestFocusUpdate" />.
        /// </summary>
        /// <param name="focus">The new focus position.</param>
        internal void FocusUpdate(PriorityUtil.Focus focus){
            _focusPart = FocusParts;
            using StageMarker.Scope _ = VoxelProfilerMarkers.FocusUpdate.Auto();
            for (int part = 0; part < FocusParts; part++) FocusPart(part, focus);
            while (_chunkPool.LeftBehind) _chunkPool.EvictLeftBehind();
        }

        #endregion

        /// <summary>
        ///     Handles remesh requests by waking up the mesh job handler.
        /// </summary>
        private void OnRemesh(){
            _meshJobHandler.WakeUp();
        }

        /// <summary>
        ///     A chunk's data was unloaded, e.g. by the pool reclaiming it; one inside the load distance must be
        ///     generated again even if the focus does not move.
        /// </summary>
        private void OnChunkUnloaded(int2 _){
            _dataJobHandler.WakeUp();
        }

        /// <summary>A chunk lost its light (neighbour unloaded, edit next to unlit chunks).</summary>
        private void OnLightInvalidated(){
            _lightJobHandler.WakeUp();
        }

        /// <summary>
        ///     Completes and applies every running batch (data, light) so the scheduler can be disposed without a job
        ///     that still reads chunk data.
        /// </summary>
        internal void CompleteRunning(){
            if (!_chunkScheduler.IsReady) _chunkScheduler.Complete();
            _lightScheduler.Complete(); // returns at once when idle
        }

        /// <summary>
        ///     Waits for every running job without applying results, before data the jobs read (registries) is released.
        /// </summary>
        internal void WaitForJobs(){
            _chunkScheduler.CompleteJob();
            _lightScheduler.CompleteJob();
        }

        /// <summary>
        ///     Cleans up all sub-scheduler resources and event handlers.
        /// </summary>
        internal void Dispose(){
            _chunkScheduler.EvictionReadersRunning = null;
            _chunkScheduler.Dispose();
            _lightScheduler.Dispose();

            if (_chunkManager == null) return;
            _chunkManager.OnRemeshRequested -= OnRemesh;
            _chunkManager.OnLightInvalidated -= OnLightInvalidated;
            _chunkManager.OnChunkUnloaded -= OnChunkUnloaded;
        }

        #region RuntimeStatsAPI

        /// <summary>
        ///     Gets the average execution time of data generation jobs.
        /// </summary>
        public float DataAvgTiming => _chunkScheduler.AvgTime;

        /// <summary>
        ///     Gets the average execution time of light jobs.
        /// </summary>
        public float LightAvgTiming => _lightScheduler.AvgTime;

        /// <summary>
        ///     Gets the number of chunks in the light queue.
        /// </summary>
        public int LightQueueCount => _lightJobHandler.QueueCount;

        /// <summary>
        ///     Gets the number of chunks in the data generation queue.
        /// </summary>
        public int DataQueueCount => _dataJobHandler.QueueCount;

        /// <summary>
        ///     Gets the number of partitions in the mesh building queue.
        /// </summary>
        public int MeshQueueCount => _meshJobHandler.QueueCount;

        #endregion
    }
}
