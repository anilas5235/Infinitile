using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Engine.Scripts.Data;
using Engine.Scripts.Render.Post;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     Main renderer component for the voxel world, managing partition building and rendering.
    ///     Handles async GPU work for geometry generation and updates render buffers.
    /// </summary>
    [RequireComponent(typeof(VoxelWorld))]
    public class VoxelWorldRenderer : Singleton<VoxelWorldRenderer>{
        /// <summary>Solid render buffers made at start (the varied surfaces fill one at the baseline draw distance).</summary>
        internal const int SolidInitialBuffers = 2;

        /// <summary>
        ///     Cut-out render buffers made at start, as for the solid layer: a buffer made mid-flight allocates, and the
        ///     leaves at the shipped draw distance fill several.
        /// </summary>
        internal const int CutoutInitialBuffers = 2;

        /// <summary>
        ///     Reference to the VoxelWorld instance.
        /// </summary>
        public VoxelWorld world;

        // Builds in request order; the set is the truth, so a released partition leaves a stale queue entry that is
        // skipped when it comes up.
        private Queue<int3> _pendingBuilds = new();
        private readonly HashSet<int3> _pendingBuildSet = new();
        private readonly HashSet<int3> _requestedPartitions = new();

        // each chunk's voxel and light interval lists live in one shared store
        private readonly Dictionary<int2, IntervalRange> _voxelLists = new();
        private readonly Dictionary<int2, IntervalRange> _lightLists = new();

        /// <summary>
        ///     Pages the interval store starts with per list: <see cref="InitialIntervalsPerColumn" /> intervals per
        ///     voxel column. The store is shared, so a longer list just takes more pages while the total fits.
        /// </summary>
        private const int InitialPagesPerList =
            (ChunkWidth * ChunkDepth * InitialIntervalsPerColumn + 1 + IntervalPages.PageSize - 1) / IntervalPages.PageSize;

        /// <summary>
        ///     Intervals per voxel column the interval store is sized for at start-up. The sprint flight of the goal
        ///     run over the terrain with caves and flora peaks at about 15 per column over the whole store (75,620 of
        ///     100,450 pages at draw distance 12, 33,926 of 43,378 at 6); the rest is headroom. A store that does not
        ///     fit grows: it allocates a buffer 1.5 times the size and copies the whole store on the GPU in one frame,
        ///     which costs 17 to 23 ms at draw distance 12. Normal play must not need it.
        /// </summary>
        private const int InitialIntervalsPerColumn = 20;

        /// <summary>
        ///     Bytes of the interval store a world built with <paramref name="drawDistance" /> starts with: two lists
        ///     (voxel data and light) per chunk of the chunk store, <see cref="InitialPagesPerList" /> pages each.
        /// </summary>
        public static long IntervalStoreBytesAt(int drawDistance){
            int chunkStoreSize = (ChunkSettings.LoadDistanceAt(drawDistance) + 2).SquareSize();
            return 2L * chunkStoreSize * InitialPagesPerList * IntervalPages.PageSize * sizeof(uint) * 2;
        }

        /// <summary>For tests: the most bytes a single GPU buffer may have, instead of the graphics card's own limit; 0 for that.</summary>
        internal static long MaxBufferBytesOverride;

        /// <summary>
        ///     Whether the graphics card allows the largest buffer of a world built with <paramref name="drawDistance" />, the
        ///     interval store. Many cards allow only a quarter of their memory for one buffer; Unity throws for a
        ///     larger one.
        /// </summary>
        public static bool FitsGraphicsCard(int drawDistance){
            long limit = MaxBufferBytesOverride > 0 ? MaxBufferBytesOverride : SystemInfo.maxGraphicsBufferSize;
            return limit <= 0 || IntervalStoreBytesAt(drawDistance) <= limit; // 0: there is no graphics card that could say
        }

        private ChunkIntervalStore _intervalStore;
        private bool _buffersRebuildPending;

        private CopyPointsHandler _copyPointsHandler;
        private RenderBufferManager _foliageBufferManager;
        private RenderBufferManager _cutoutBufferManager;

        private GpuCuller _culler;
        private ViewWalk _viewWalk; // made when it is first needed
        private ReachedPartitions _reached; // of the game camera's last unfrozen frame
        private Camera _statsCamera; // the game camera whose page counts GetCullingStats reports
        private RenderBufferManager[] _layers; // fixed array for per-frame loops

        [Header("Culling debug")]
        [Tooltip("GPU page culling; off draws every page with points. Initialised from RendererSettings.gpuCulling.")]
        [SerializeField] private bool gpuCulling = true;

        [Tooltip("Skips solid pages whose face directions all face away from the camera; the image must not change.")]
        [SerializeField] private bool cullBackFacePages = true;

        [Tooltip("Leaves out the partitions no view from the game camera can come to; the image must not change. Initialised from RendererSettings.cullUnreachable.")]
        [SerializeField] private bool cullUnreachable = true;

        [Tooltip("Keeps the game camera's frustum: every camera (Scene view included) then draws exactly what the game camera kept. A gizmo shows the frozen frustum.")]
        [SerializeField] private bool freezeCulling;

        [Tooltip("Reads back the visible page counts of the game camera for GetCullingStats.")]
        [SerializeField] private bool collectCullingStats;

        /// <summary>
        ///     GPU frustum culling on/off at runtime (initialised from <see cref="RendererSettings.gpuCulling" />).
        ///     Off falls back to "every page with points is visible"; the image must not change.
        /// </summary>
        public bool GpuCulling{ get => gpuCulling; set => gpuCulling = value; }

        /// <summary>
        ///     Skips the solid pages whose face directions all face away from the camera (with <see cref="GpuCulling" />
        ///     on). Off draws them and lets the rasteriser drop their back faces; the image must not change.
        /// </summary>
        public bool CullBackFacePages{ get => cullBackFacePages; set => cullBackFacePages = value; }

        /// <summary>
        ///     Leaves out the partitions no view from the game camera can come to (with <see cref="GpuCulling" /> on), see
        ///     <see cref="RendererSettings.cullUnreachable" />. Off draws them; the image must not change.
        /// </summary>
        public bool CullUnreachable{ get => cullUnreachable; set => cullUnreachable = value; }

        /// <summary>
        ///     Partitions the game camera's view comes to of all those in the square the walk looks at, the ones not loaded yet
        ///     included; false while nothing is left out for it.
        /// </summary>
        public bool GetReachedPartitions(out int reached, out int all){
            reached = _reached.Bits != null ? _viewWalk.Reached : 0;
            all = _reached.Width * _reached.Width * PartitionsPerChunk;
            return _reached.Bits != null;
        }

        /// <summary>
        ///     The same as bits, one uint per chunk column of a square of <paramref name="width" /> from <paramref name="origin" />,
        ///     as in <see cref="ReachedPartitions" />. Only for reading at once: the next walk writes over them.
        /// </summary>
        internal bool TryGetReachedBits(out NativeArray<uint>.ReadOnly bits, out int2 origin, out int width){
            bool any = _reached.Bits != null;
            bits = any ? _viewWalk.Drawn : default;
            origin = _reached.Origin;
            width = _reached.Width;
            return any;
        }

        /// <summary>
        ///     Keeps the last unfrozen frustum of the game camera and culls every camera with it, so you can
        ///     fly out (Scene view, or a free game camera) and look at what was culled. The frozen frustum is drawn
        ///     as a yellow gizmo in the Scene view.
        /// </summary>
        public bool FreezeCulling{ get => freezeCulling; set => freezeCulling = value; }

        /// <summary>
        ///     Draws the cloud layer (when the settings have a cloud material); off skips the pass, for comparing its
        ///     cost.
        /// </summary>
        public bool DrawClouds{ get; set; } = true;

        /// <summary>
        ///     Draws the caustics under water (when the settings switch them on); off disables the shader keyword, for
        ///     comparing their cost.
        /// </summary>
        public bool DrawCaustics{ get; set; } = true;

        /// <summary>Draws the smoke over the deep sea's chimneys; off skips it, for comparing its cost.</summary>
        public bool DrawSmoke{ get; set; } = true;

        /// <summary>
        ///     Reads back the visible page counts of the game camera every frame for <see cref="GetCullingStats" />.
        ///     Debug only: the read-backs cost GPU sync points.
        /// </summary>
        public bool CollectCullingStats{ get => collectCullingStats; set => collectCullingStats = value; }

        private InFlightBuild[] _inFlightBuilds;
        private PartitionBuildRequest[] _buildRequests; // one reusable request per in-flight slot
        private const int MaxSwapChain = 32; // partitions looked at when they do not all fit into the build slots
        private readonly List<int3> _swapGroup = new(MaxSwapChain), _swapChain = new(MaxSwapChain); // of the builds that start now; reused
        private int _lastGroup;
        private bool _isDestroyed;
        private int _maxInFlight = 1;

        /// <summary>Partitions this renderer builds on the GPU at the same time, each with its own point builder.</summary>
        internal int BuildSlots => _maxInFlight;

        /// <summary>Partitions queued for a GPU build that has not finished yet.</summary>
        internal int PendingBuildCount => _pendingBuildSet.Count;

        /// <summary>Builds the GPU works on or whose point counts are not read back yet.</summary>
        internal int InFlightBuildCount{
            get{
                int builds = 0;
                if (_inFlightBuilds == null) return builds;
                foreach (InFlightBuild build in _inFlightBuilds)
                    if (build.Active) builds++;
                return builds;
            }
        }

        /// <summary>Diagnostics: times the shared interval store was replaced by a larger buffer.</summary>
        internal int IntervalStoreGrowCount => _intervalStore?.GrowCount ?? 0;

        /// <summary>Diagnostics: pages of the interval store (capacity).</summary>
        internal int IntervalStorePages => _intervalStore?.Pages.PageCount ?? 0;

        /// <summary>Diagnostics: pages of the interval store in use now.</summary>
        internal int IntervalStoreUsedPages => _intervalStore?.Pages.UsedPageCount ?? 0;

        /// <summary>Diagnostics: the most pages of the interval store in use at once.</summary>
        internal int IntervalStorePeakPages => _intervalStore?.Pages.PeakUsedPageCount ?? 0;

        /// <summary>
        ///     Diagnostics: per render layer (solid 0, transparent 1, foliage 2, cut-out 3) the materials not drawn,
        ///     bit i for the layer's material i. All zero in the game.
        /// </summary>
        internal readonly int[] DiagnosticSkipMaterials = new int[VoxelRenderConstants.RenderLayerCount];

        /// <summary>
        ///     Diagnostics: per layer the distance in blocks beyond which its pages are not drawn; 0 = no limit (the
        ///     game).
        /// </summary>
        internal readonly float[] DiagnosticMaxDistance = new float[VoxelRenderConstants.RenderLayerCount];

        /// <summary>Diagnostics: points held by a render layer's partitions (solid 0, transparent 1, foliage 2, cut-out 3).</summary>
        internal long AllocatedPoints(int layer){
            return _layers != null && layer >= 0 && layer < _layers.Length ? _layers[layer].AllocatedPoints : 0;
        }

        /// <summary>Diagnostics: the render buffers of a layer, for a count of their pages.</summary>
        internal IReadOnlyList<RenderBuffer> LayerBuffers(int layer){
            return _layers[layer].Buffers;
        }

        /// <summary>Diagnostics: render buffers of the layers solid (0), transparent (1), foliage (2) and cut-out (3).</summary>
        internal int RenderBufferCount(int layer){
            return _layers != null && layer >= 0 && layer < _layers.Length ? _layers[layer].Buffers.Count : 0;
        }

        /// <summary>
        ///     The GPU memory of the engine's own buffers right now: the interval store, the render buffers, the build
        ///     slots and the rest (culling, copy pass, voxel definitions). Read-only; sums a few dozen buffers, so read
        ///     it a few times per second at most.
        /// </summary>
        public GpuMemory GpuMemory{
            get{
                if (_isDestroyed || _intervalStore == null) return default;
                long buildSlotBytes = 0;
                if (_pointBuilderHandlers != null)
                    foreach (PointBuilderHandler handler in _pointBuilderHandlers)
                        buildSlotBytes += handler?.GpuBytes ?? 0L;
                long otherBytes = (_culler?.GpuBytes ?? 0L) + (_viewWalk?.GpuBytes ?? 0L) + (_copyPointsHandler?.GpuBytes ?? 0L);
                DataImporter importer = DataImporter.Instance;
                if (importer && importer.VoxelRegistry != null) otherBytes += importer.VoxelRegistry.GpuBytes;
                return new GpuMemory(
                    _intervalStore.GpuBytes, IntervalStorePages, IntervalStoreUsedPages, IntervalStorePeakPages,
                    IntervalStoreGrowCount, RenderBufferCount(0), RenderBufferCount(1) + RenderBufferCount(3),
                    RenderBufferCount(2),
                    (_solidBufferManager?.GpuBytes ?? 0L) + (_transparentBufferManager?.GpuBytes ?? 0L) +
                    (_foliageBufferManager?.GpuBytes ?? 0L) + (_cutoutBufferManager?.GpuBytes ?? 0L),
                    _maxInFlight, buildSlotBytes, otherBytes);
            }
        }

        private PointBuilderHandler[] _pointBuilderHandlers;

        private VoxelEngineSettings _settings;

        private RenderBufferManager _solidBufferManager;

        // biome water colour of the drawn chunks for the liquid shader, sized from the draw distance
        private BiomeTintMap _biomeTint;
        private RenderBufferManager _transparentBufferManager;

        // blocky cloud layer drawn after the transparent voxels; null without a cloud material
        private VoxelClouds _clouds;

        /// <summary>The crumbs of broken blocks; null without their shaders in the settings.</summary>
        public BreakCrumbs Crumbs{ get; private set; }

        /// <summary>The smoke over the deep sea's chimneys; null without its shader in the settings.</summary>
        public ChimneySmoke Smoke{ get; private set; }

        // borders of chunks and partitions as lines; null without its shader
        private WorldBorders _borders;

        protected override void Awake(){
            base.Awake();

            // resolve the world before its settings are read; OnEnable's fallback runs too late for Awake
            if (world == null) world = GetComponent<VoxelWorld>();
            if (world == null) world = VoxelWorld.Instance;
            _settings = world.Settings;
            VoxelLightingGlobals.SetDefaults(); // lit without a DayNightCycle, which overrides these per frame
            if (_settings.Renderer.skyMaterial) RenderSettings.skybox = _settings.Renderer.skyMaterial;
            UpdateSkyGlobals();
            // once: a change of the draw distance creates the resources again and leaves the switches as they are
            GpuCulling = _settings.Renderer.gpuCulling;
            CullUnreachable = _settings.Renderer.cullUnreachable;
            try{
                CreateResources();
            }
            catch (Exception e){
                WorldFailure.Report<VoxelWorldRenderer>(e);
                ReleaseResources();
            }
        }

        /// <summary>
        ///     Creates everything sized from the draw distance (build slots with their point builders, the interval
        ///     store, the request bookkeeping) and the render buffers, the culler and the copy pass that use them.
        /// </summary>
        private void CreateResources(){
            // The build slots follow the draw distance; every slot owns a point builder with its GPU buffers, so a
            // world with a short draw distance holds fewer of them. Fixed here, when the world is built.
            _maxInFlight = _settings.Scheduler.BuildSlotsAt(_settings.Chunk.ActiveDrawDistance);

            // sized for the partition pool so the request bookkeeping does not grow during flight
            int partitionPoolSize = _settings.Chunk.ActiveDrawDistance.SquareSize() * PartitionsPerChunk;
            _requestedPartitions.EnsureCapacity(partitionPoolSize);
            _pendingBuilds = new Queue<int3>(partitionPoolSize);
            _pendingBuildSet.EnsureCapacity(partitionPoolSize);
            AllocInfo.PrewarmPageLists(partitionPoolSize * 3); // solid, transparent and foliage per partition

            RendererSettings rSettings = _settings.Renderer;

            // One interval store sized for the chunks the manager's store can hold (same formula as ChunkManager),
            // two lists per chunk (voxel data and light).
            int chunkStoreSize = (_settings.Chunk.LoadDistance + 2).SquareSize();
            int listCount = 2 * chunkStoreSize;
            _intervalStore = new ChunkIntervalStore(listCount * InitialPagesPerList, listCount, rSettings.pointBuilder);
            _voxelLists.EnsureCapacity(chunkStoreSize);
            _lightLists.EnsureCapacity(chunkStoreSize);

            _inFlightBuilds = new InFlightBuild[_maxInFlight];
            _buildRequests = new PartitionBuildRequest[_maxInFlight];
            for (int i = 0; i < _maxInFlight; i++) _buildRequests[i] = new PartitionBuildRequest(default);

            // Two solid buffers from the start: the varied surfaces of WorldGen v2 fill one at the baseline draw
            // distance 6, and a buffer made mid-flight allocates; the shipped draw distance makes more anyway.
            _solidBufferManager = new RenderBufferManager(rSettings.solidMaterial, SolidInitialBuffers);
            // The transparent layer's cut-out blocks (leaves) have a buffer of their own, drawn with the opaque
            // blocks; the blended passes of the transparent material then walk only glass and liquids.
            _transparentBufferManager = new RenderBufferManager(rSettings.transparentMaterial);
            _foliageBufferManager = new RenderBufferManager(rSettings.foliageMaterial, sway: VoxelRenderConstants.PlantSwayMax);
            _cutoutBufferManager = new RenderBufferManager(rSettings.cutoutMaterial, CutoutInitialBuffers);
            WarnIfNoCutoutMaterial(rSettings.transparentMaterial, rSettings.cutoutMaterial);
            _layers = new[]{ _solidBufferManager, _transparentBufferManager, _foliageBufferManager, _cutoutBufferManager };

            _culler = new GpuCuller(rSettings.pageCulling);

            VoxelRegistry voxelRegistry = DataImporter.Instance.VoxelRegistry;
            _pointBuilderHandlers = new PointBuilderHandler[_maxInFlight];
            for (int i = 0; i < _pointBuilderHandlers.Length; i++){
                _pointBuilderHandlers[i] = new PointBuilderHandler(
                    rSettings.pointBuilder,
                    voxelRegistry.VoxelRenderDefBuffer,
                    voxelRegistry.QuadTexPairBuffer
                );
            }

            _copyPointsHandler = new CopyPointsHandler(
                rSettings.copyPoints,
                _solidBufferManager,
                _transparentBufferManager,
                _foliageBufferManager,
                _cutoutBufferManager
            );

            _biomeTint = new BiomeTintMap(_settings.Chunk.ActiveDrawDistance, world.BiomeTintPalette);
            _biomeTint.SetGlobals();

            if (rSettings.clouds && rSettings.cloudMaterial) _clouds = new VoxelClouds(rSettings.cloudMaterial);
            if (rSettings.crumbShader && rSettings.crumbColours)
                Crumbs = Ornament(() => new BreakCrumbs(rSettings, world), "Broken blocks throw no crumbs");
            if (rSettings.smokeShader)
                Smoke = Ornament(() => new ChimneySmoke(rSettings.smokeShader, world), "The chimneys do not smoke");
            if (rSettings.borderShader) _borders = new WorldBorders(rSettings.borderShader);
        }

        /// <summary>
        ///     Updates pending and in-flight partition builds each frame.
        /// </summary>
        private void Update(){
            if (_isDestroyed) return;

            CompleteFinishedPartitionBuilds();
            StartPendingPartitionBuilds();
            ReportPendingBuilds();
            RestoreBiomeTint();
            UpdateSkyGlobals();
            if (DrawSmoke && Smoke != null && world.TryGetFocus(out Vector3 eye)) Smoke.Update(eye);
        }

        /// <summary>
        ///     The sky from the sky material blended by the sun's height (<see cref="SkyPalette" />), the horizon fog
        ///     from the draw distance, and the sun direction. The fog covers the outer ring of the drawn chunks, one
        ///     chunk wide: it is full at the nearest edge of the square, wherever the camera stands in its chunk.
        /// </summary>
        private void UpdateSkyGlobals(){
            RendererSettings rSettings = _settings.Renderer;
            Material sky = rSettings.skyMaterial;
            bool keyed = sky && sky.HasProperty(VoxelRenderConstants.SkyDuskHorizonColorNameID);
            UpdateSky(keyed ? sky : null, RenderSettings.sun);
            float power = keyed ? sky.GetFloat(VoxelRenderConstants.SkyGradientPowerNameID) : 1f;
            float end = _settings.Chunk.ActiveDrawDistance * ChunkWidth;
            VoxelLightingGlobals.SetHorizonFog(rSettings.horizonFog && keyed, power, end - ChunkWidth, end,
                rSettings.fogSteepness);

            Light sun = RenderSettings.sun;
            VoxelLightingGlobals.SetSunDirection(sun ? -sun.transform.forward : Vector3.zero);
            VoxelLightingGlobals.SetFaceShadeStrength(rSettings.faceShadeStrength);
            VoxelCaustics.Apply(rSettings, DrawCaustics);
            VoxelWind.Apply(Time.timeAsDouble);
            DetailLimits.Apply();
            FarLeaves.Apply();
            VoxelPostProcessHandler.ApplySettings(rSettings);
            VoxelPostProcessHandler.ApplyAirFogSettings(rSettings);
        }

        /// <summary>
        ///     The sky's globals: the keys of <paramref name="sky" /> blended by the height of <paramref name="sun" />,
        ///     and the sun light's frame that carries the sun, the moon and the stars. Without a sky material the sky
        ///     is plain white; without a sun it stays at day and shows no bodies or stars.
        /// </summary>
        private static void UpdateSky(Material sky, Light sun){
            if (sky == null){
                VoxelLightingGlobals.SetSky(SkyState.White, Vector4.zero, 0f, false, Matrix4x4.identity);
                return;
            }

            float sunY = sun ? -sun.transform.forward.y : 1f;
            Matrix4x4 rotation = sun ? Matrix4x4.Rotate(Quaternion.Inverse(sun.transform.rotation)) : Matrix4x4.identity;
            VoxelLightingGlobals.SetSky(SkyPalette.Evaluate(sky, sunY), SkyPalette.Bodies(sky),
                sky.GetFloat(VoxelRenderConstants.SkyStarDensityNameID), sun, rotation);
        }

        /// <summary>
        ///     Rebuilds render buffers if changes were made during this frame.
        /// </summary>
        private void LateUpdate(){
            if (_isDestroyed) return;
            _culler?.ReleaseStaleCameras(Time.frameCount);
            RebuildBuffers();
        }

        /// <summary>Hands the GPU the counts and boxes of the pages that changed.</summary>
        private void RebuildBuffers(){
            if (!_buffersRebuildPending) return;

            using StageMarker.Scope _ = VoxelProfilerMarkers.RenderRebuildBuffers.Auto();
            _solidBufferManager.RebuildBuffers();
            _transparentBufferManager.RebuildBuffers();
            _foliageBufferManager.RebuildBuffers();
            _cutoutBufferManager.RebuildBuffers();
            _buffersRebuildPending = false;
        }

        /// <summary>
        ///     Registers event handlers for world changes and rendering.
        /// </summary>
        private void OnEnable(){
            if (world == null) world = VoxelWorld.Instance;
            RenderPipelineManager.beginCameraRendering += Draw;
            world.ChunkChanged += HandleChunkChange;
            world.ChunkDataReady += HandleChunkDataReady;
            world.ChunkLightChanged += HandleChunkLightChanged;
            world.ChunkEvicted += RemoveChunkData;
            world.PartitionEvicted += RemovePartitionRenderData;
            world.PartitionBuildRequested += UpdatePartitions;
            world.DrawDistanceRebuilding += HandleDrawDistanceRebuilding;
            world.Regenerating += HandleRegenerating;
        }

        /// <summary>
        ///     Unregisters event handlers when disabled.
        /// </summary>
        private void OnDisable(){
            RenderPipelineManager.beginCameraRendering -= Draw;
            if (world == null) return;

            world.ChunkChanged -= HandleChunkChange;
            world.ChunkDataReady -= HandleChunkDataReady;
            world.ChunkLightChanged -= HandleChunkLightChanged;
            world.ChunkEvicted -= RemoveChunkData;
            world.PartitionEvicted -= RemovePartitionRenderData;
            world.PartitionBuildRequested -= UpdatePartitions;
            world.DrawDistanceRebuilding -= HandleDrawDistanceRebuilding;
            world.Regenerating -= HandleRegenerating;
            world.PendingPartitionBuilds = 0; // nobody builds them while the renderer is off
        }

        /// <summary>
        ///     Cleans up all GPU resources when the renderer is destroyed.
        /// </summary>
        protected override void OnDestroy(){
            base.OnDestroy();
            _isDestroyed = true;
            ReleaseResources();
            VoxelCaustics.Release();
        }

        /// <summary>
        ///     The world is built again with another draw distance; its chunks are evicted already. Everything sized
        ///     from the old distance is released and created anew, the render buffers too, so a shorter distance
        ///     gives their GPU memory back.
        /// </summary>
        private void HandleDrawDistanceRebuilding(){
            if (_isDestroyed) return;
            ReleaseResources();
            _buffersRebuildPending = false;
            world.PendingPartitionBuilds = 0;
            CreateResources();
        }

        private void HandleRegenerating(){
            Crumbs?.Clear();
        }

        private void ReleaseResources(){
            // every resource is released on its own, so one failing Dispose does not leak the rest; and forgotten, so a
            // failed creation leaves nothing behind that looks usable
            SafeDispose(_copyPointsHandler);
            _copyPointsHandler = null;

            // each handler waits for its pending read-back and releases its resources independently.
            if (_pointBuilderHandlers != null){
                foreach (PointBuilderHandler handler in _pointBuilderHandlers)
                    SafeDispose(handler);
            }

            _pointBuilderHandlers = null;
            _maxInFlight = 0;

            _reached = default;
            SafeDispose(_viewWalk);
            _viewWalk = null;
            SafeDispose(_culler); // per-camera lists before the buffers they point at
            _culler = null;
            SafeDispose(_solidBufferManager);
            SafeDispose(_transparentBufferManager);
            SafeDispose(_foliageBufferManager);
            SafeDispose(_cutoutBufferManager);
            _solidBufferManager = _transparentBufferManager = _foliageBufferManager = _cutoutBufferManager = null;
            _layers = null;

            SafeDispose(_intervalStore);
            _intervalStore = null;
            SafeDispose(_biomeTint);
            _biomeTint = null;
            SafeDispose(_clouds);
            _clouds = null;
            SafeDispose(Crumbs);
            Crumbs = null;
            SafeDispose(Smoke);
            Smoke = null;
            SafeDispose(_borders);
            _borders = null;

            _pendingBuilds.Clear();
            _pendingBuildSet.Clear();
            _requestedPartitions.Clear();
            _failedBuilds.Clear();
            _retries.Clear();

            _voxelLists.Clear();
            _lightLists.Clear();
        }

        /// <summary>Without a cut-out material the leaves and other cut-out blocks are not drawn.</summary>
        internal static void WarnIfNoCutoutMaterial(Material transparent, Material cutout){
            if (transparent != null && cutout == null)
                VoxelEngineLogger.Warn<VoxelWorldRenderer>(
                    $"No cut-out material next to '{transparent.name}' (RendererSettings.cutoutMaterial): leaves and " +
                    "other cut-out blocks are not drawn.");
        }

        /// <summary>Creates something the world can do without: a failure is logged and gives null.</summary>
        private static T Ornament<T>(Func<T> create, string without) where T : class{
            try{
                return create();
            }
            catch (Exception e){
                VoxelEngineLogger.Error<VoxelWorldRenderer>($"{without}: {e}");
                return null;
            }
        }

        private static void SafeDispose(IDisposable resource){
            try{
                resource?.Dispose();
            }
            catch (Exception e){
                VoxelEngineLogger.Error<VoxelWorldRenderer>($"Failed to release a render resource: {e}");
            }
        }

        /// <summary>
        ///     Handles chunk change events by updating the voxel data buffer.
        /// </summary>
        /// <param name="chunk">The chunk that changed.</param>
        private void HandleChunkChange(Chunk chunk){
            AddOrUpdateChunk(chunk.Position, chunk.VoxelData.GetData());
            world.ChunkManager.VoxelsUploaded(chunk.Position);
            Smoke?.Look(chunk.Position);
        }

        /// <summary>
        ///     Handles chunk data ready events by updating the voxel data buffer.
        /// </summary>
        /// <param name="chunk">The chunk whose data is ready.</param>
        private void HandleChunkDataReady(Chunk chunk){
            AddOrUpdateChunk(chunk.Position, chunk.VoxelData.GetData());
            world.ChunkManager.VoxelsUploaded(chunk.Position);
            Smoke?.Look(chunk.Position);
        }

        /// <summary>
        ///     Uploads a chunk's light after the light job or an edit changed it.
        /// </summary>
        /// <param name="chunk">The chunk whose light changed.</param>
        private void HandleChunkLightChanged(Chunk chunk){
            AddOrUpdateLight(chunk.Position, chunk.LightData.GetData());
        }

        /// <summary>
        ///     Culls and draws all render buffers for the given camera. Runs once per camera that renders,
        ///     from <see cref="RenderPipelineManager.beginCameraRendering" />.
        /// </summary>
        /// <param name="context">The scriptable render context.</param>
        /// <param name="cam">The camera to render with.</param>
        private void Draw(ScriptableRenderContext context, Camera cam){
            using StageMarker.Scope _ = VoxelProfilerMarkers.RenderDraw.Auto();
            if (_isDestroyed || _culler == null) return;
            // The draws go to layer 0; a camera that does not render it (Inspector and Project previews) never shows
            // voxels, so it gets no cull state, buffers or dispatches.
            if ((cam.cullingMask & 1) == 0) return;

            // A camera drawn by a script before LateUpdate: the new points are there already, and the old counts and boxes
            // do not belong to them any more
            RebuildBuffers();
            CameraCullState state = _culler.BeginCamera(cam, FreezeCulling, Time.frameCount);
            state.Reached = ReachedFor(cam, state);
            CullingParameters parameters = BuildCullingParameters();

            for (int l = 0; l < _layers.Length; l++)
                _layers[l].Draw(cam, _culler, state, parameters, DiagnosticSkipMaterials[l], DiagnosticMaxDistance[l]);
            if (DrawClouds) _clouds?.Draw(cam);
            Crumbs?.Draw(cam);
            if (DrawSmoke) Smoke?.Draw(cam);
            _borders?.Draw(cam);

            if (CollectCullingStats && cam.cameraType == CameraType.Game) UpdateStatsReadbacks(cam, state);
        }

        /// <summary>
        ///     The partitions to draw for a camera: only the game's own leaves any out, and while culling is frozen every
        ///     camera draws what that one kept.
        /// </summary>
        private ReachedPartitions ReachedFor(Camera cam, CameraCullState state){
            bool on = CullUnreachable && GpuCulling;
            if (!on) _reached = default;
            if (FreezeCulling) return _reached;
            if (cam.cameraType != CameraType.Game || !cam.CompareTag("MainCamera")) return default;
            _reached = default;
            // an orthographic view does not come from one point
            if (!on || cam.orthographic || world.ChunkManager == null) return default;
            _viewWalk ??= new ViewWalk(_settings.Chunk.LoadDistance);
            return _reached = _viewWalk.Update(cam, state.Planes, world.ChunkManager, DataImporter.Instance.VoxelRegistry.ViewTable);
        }

        /// <summary>
        ///     The shadow list tests page bounds extruded along the main light by the shadow distance. Without
        ///     a main light or with shadows off only the main pass is drawn.
        /// </summary>
        private CullingParameters BuildCullingParameters(){
            bool shadows = _settings.Renderer.shadows != ShadowCastingMode.Off;
            float3 extrusion = float3.zero;
            if (shadows){
                Light sun = RenderSettings.sun;
                if (sun == null) shadows = false;
                else extrusion = (float3)sun.transform.forward * ShadowDistance();
            }

            return new CullingParameters(GpuCulling, shadows, extrusion, CullBackFacePages);
        }

        private static float ShadowDistance(){
            RenderPipelineAsset asset = GraphicsSettings.currentRenderPipeline;
            if (asset is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset urp) return urp.shadowDistance;
            return QualitySettings.shadowDistance;
        }

        /// <summary>Polls and re-requests the visible page counts of every buffer for the culling stats.</summary>
        private void UpdateStatsReadbacks(Camera cam, CameraCullState state){
            _statsCamera = cam;
            for (int l = 0; l < _layers.Length; l++){
                IReadOnlyList<RenderBuffer> buffers = _layers[l].Buffers;
                for (int b = 0; b < buffers.Count; b++){
                    if (!state.TryGetLists(buffers[b], out BufferCullLists lists)) continue;
                    lists.Main.UpdateVisibleCountReadback();
                    if (lists.HasShadow) lists.Shadow.UpdateVisibleCountReadback();
                }
            }
        }

        /// <summary>
        ///     Fills <paramref name="stats" /> (cleared first) with the visible and allocated pages per layer for the
        ///     game camera. The visible counts are read back while <see cref="CollectCullingStats" /> is on, a few frames
        ///     late. False before a game camera was culled with the collection on.
        /// </summary>
        public bool GetCullingStats(List<CullingLayerStats> stats){
            stats.Clear();
            if (_isDestroyed || _layers == null || _statsCamera == null ||
                !_culler.TryGetState(_statsCamera, out CameraCullState state)) return false;

            for (int l = 0; l < _layers.Length; l++){
                RenderBufferManager layer = _layers[l];
                IReadOnlyList<RenderBuffer> buffers = layer.Buffers;
                CullingLayerStats layerStats = new(){ Layer = layer.LayerName, Buffers = buffers.Count };
                for (int b = 0; b < buffers.Count; b++){
                    layerStats.AllocatedPages += buffers[b].Pages.AllocatedPages;
                    if (!state.TryGetLists(buffers[b], out BufferCullLists lists)) continue;
                    layerStats.VisiblePages += lists.Main.LastVisibleCount;
                    if (lists.HasShadow) layerStats.ShadowPages += lists.Shadow.LastVisibleCount;
                }

                stats.Add(layerStats);
            }

            return true;
        }

#if UNITY_EDITOR
        private static readonly Vector3[] FrustumCorners = new Vector3[8];

        /// <summary>Draws the frozen game-camera frustum in the Scene view while culling is frozen.</summary>
        private void OnDrawGizmos(){
            if (!freezeCulling || _culler == null || !_culler.TryGetFrozenFrustum(out Matrix4x4 inverseViewProjection))
                return;

            // corners of the clip-space cube (GL convention: z from -1 near to +1 far) back in world space
            for (int i = 0; i < 8; i++){
                Vector3 ndc = new((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f);
                FrustumCorners[i] = inverseViewProjection.MultiplyPoint(ndc);
            }

            Gizmos.color = Color.yellow;
            for (int i = 0; i < 8; i++){
                if ((i & 1) == 0) Gizmos.DrawLine(FrustumCorners[i], FrustumCorners[i | 1]); // x edges
                if ((i & 2) == 0) Gizmos.DrawLine(FrustumCorners[i], FrustumCorners[i | 2]); // y edges
                if ((i & 4) == 0) Gizmos.DrawLine(FrustumCorners[i], FrustumCorners[i | 4]); // near-far edges
            }
        }
#endif

        /// <summary>
        ///     Requests that render buffers be rebuilt on the next LateUpdate.
        /// </summary>
        private void RequestBuffersRebuild(){
            if (_isDestroyed) return;
            _buffersRebuildPending = true;
        }

        /// <summary>
        ///     Processes partition update requests from the world.
        /// </summary>
        /// <param name="partitions">The set of partitions to update.</param>
        private void UpdatePartitions(HashSet<int3> partitions){
            if (_isDestroyed || partitions == null) return;

            foreach (int3 partition in partitions){
                _requestedPartitions.Add(partition);
                EnqueuePartitionBuild(partition);
            }

            ReportPendingBuilds();
        }

        /// <summary>Tells the world how many builds wait for a slot; the mesh stage paces its batches with it.</summary>
        private void ReportPendingBuilds(){
            if (world != null) world.PendingPartitionBuilds = _pendingBuildSet.Count;
        }

        /// <summary>
        ///     Adds a partition to the build queue if not already present.
        /// </summary>
        /// <param name="partition">The partition to build.</param>
        private void EnqueuePartitionBuild(int3 partition){
            if (_isDestroyed) return;
            if (!_pendingBuildSet.Add(partition)) return;

            _pendingBuilds.Enqueue(partition);
        }

        /// <summary>
        ///     Starts pending partition builds up to the max in-flight limit. Partitions an edit changed together
        ///     (<see cref="ChunkManager.SwapSides" />) start in one frame, from the same voxels, and wait for each other at the end
        ///     (<see cref="CompleteFinishedPartitionBuilds" />). While not enough slots are free for them, nothing else starts.
        /// </summary>
        private void StartPendingPartitionBuilds(){
            if (_pointBuilderHandlers == null || _pointBuilderHandlers.Length == 0) return;

            using StageMarker.Scope _ = VoxelProfilerMarkers.PointBuildDispatch.Auto();
            if (_retries.Count > 0) RetryFailedBuilds();
            int free = _maxInFlight - InFlightBuildCount;
            int left = _pendingBuilds.Count; // of those that were queued before now
            while (left > 0 && free > 0){
                int3 partition = _pendingBuilds.Peek();
                if (!_pendingBuildSet.Contains(partition)){ // released or built with another since it was queued
                    _pendingBuilds.Dequeue();
                    left--;
                    continue;
                }

                bool swap = CollectSwapGroup(partition);
                if (swap && (_swapGroup.Count > free || IsAnyBuildInFlight(_swapGroup))) break;

                if (_swapGroup.Contains(partition)){ // otherwise it still waits for those that start before it
                    _pendingBuilds.Dequeue();
                    left--;
                    if (!swap && IsBuildInFlight(partition)){
                        _pendingBuilds.Enqueue(partition);
                        continue;
                    }
                }

                _lastGroup++;
                foreach (int3 member in _swapGroup)
                    if (TryStartBuild(member, swap, member.Equals(partition))) free--;
            }
        }

        /// <summary>
        ///     Fills <see cref="_swapGroup" /> with a partition and those that change in the same frame, over their own partners
        ///     too. When these are more than there are build slots, it takes some of them that may be drawn before the rest: none
        ///     of them needs one that is not among them (<see cref="ChunkManager.SwapAfter" />). The partition itself may then
        ///     have to wait. Only when more than fit all need each other are they cut anywhere.
        /// </summary>
        /// <returns>Whether they have to be drawn in one frame, or before others: not for a partition without partners.</returns>
        private bool CollectSwapGroup(int3 partition){
            if (CollectSwap(partition, false, _swapGroup, _maxInFlight)) return _swapGroup.Count > 1;
            CollectSwap(partition, true, _swapChain, MaxSwapChain);
            foreach (int3 first in _swapChain)
                if (CollectSwap(first, true, _swapGroup, _maxInFlight)) return true;
            CollectSwap(partition, true, _swapGroup, _maxInFlight);
            return true;
        }

        /// <summary>
        ///     A partition with its partners and theirs, or only with those that may not be drawn later than it. A partner that is not
        ///     active has no mesh yet and is left out.
        /// </summary>
        /// <returns>False when there are more than <paramref name="most" />.</returns>
        private bool CollectSwap(int3 partition, bool onlyNeeded, List<int3> into, int most){
            into.Clear();
            into.Add(partition);
            ChunkManager manager = world.ChunkManager;
            if (manager == null) return true;
            for (int i = 0; i < into.Count; i++){
                for (int sides = onlyNeeded ? manager.SwapAfter(into[i]) : manager.SwapSides(into[i]); sides != 0; sides &= sides - 1){
                    int3 beside = into[i] + ChunkManager.SwapDirections[math.tzcnt(sides)];
                    if (into.Contains(beside) || !world.IsBuilt(beside)) continue;
                    if (into.Count == most) return false;
                    into.Add(beside);
                }
            }

            return true;
        }

        /// <summary>Starts one build in a free slot; false when a chunk beside it is not there, then nobody waits for it.</summary>
        /// <param name="partition">The partition.</param>
        /// <param name="swap">Whether it is drawn together with the others of its group, and before later ones.</param>
        /// <param name="requested">Whether its turn has come; one that only joins keeps its place when it cannot be built.</param>
        private bool TryStartBuild(int3 partition, bool swap, bool requested){
            if (requested) _pendingBuildSet.Remove(partition);
            int slot = 0;
            while (_inFlightBuilds[slot].Active) slot++;

            PartitionBuildRequest request = _buildRequests[slot];
            request.Reset(partition);
            request.CollectLists(_voxelLists, _lightLists);

            // A chunk of the 3 x 3 neighbourhood was unloaded since the request; the relight re-requests the build.
            if (!request.IsValid){
                world.ChunkManager?.ForgetSwap(partition);
                return false;
            }

            EnsureBiomeTint(PartitionToChunkPos(partition));

            PointBuilderHandler handler = _pointBuilderHandlers[slot];
            _requestedPartitions.Add(partition);
            try{
                if (FailsBuild != null && FailsBuild(partition)) throw new InvalidOperationException("this error belongs to a test");
                handler.BuildPoints(request, _intervalStore);
            }
            catch (Exception e){
                _pendingBuildSet.Remove(partition); // one that only joined: its own turn would be a second failure
                world.ChunkManager?.ForgetSwap(partition);
                BuildFailed(partition, e.ToString(), swap);
                return false;
            }

            _pendingBuildSet.Remove(partition);
            world.ChunkManager?.BuildStarted(partition);
            _inFlightBuilds[slot] = new InFlightBuild(partition, handler, world.ChunkManager?.BuildVersion(PartitionToChunkPos(partition)) ?? -1, _lastGroup, swap);
            StageClock.Add(StageCount.BuildsStarted, 1);
            return true;
        }

        /// <summary>
        ///     Writes the biome colours of the chunk and its eight neighbours into the tint map before the chunk's
        ///     first partition is drawn (a no-op once the map holds them): the blend near a chunk edge reads the
        ///     neighbour's texels, which the 3 x 3 neighbourhood of a build always has loaded.
        /// </summary>
        private void EnsureBiomeTint(int2 chunkPos){
            if (_biomeTint == null || world.ChunkManager == null) return;
            using StageMarker.Scope _ = VoxelProfilerMarkers.BiomeTintUpload.Auto();
            BiomeTintPalette palette = world.BiomeTintPalette;
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++){
                int2 pos = chunkPos + new int2(dx, dz);
                if (_biomeTint.Owns(pos) && palette.Version == _biomeTintVersion) continue;
                if (!world.ChunkManager.TryGetChunk(pos, out Chunk chunk)) continue;
                // A build queued before the player turned back can take the slot of a chunk that is in sight now
                if (_biomeTint.Ensure(pos, chunk.VoxelData, palette)) _biomeTintRestored = false;
            }

            _biomeTintVersion = palette.Version;
        }

        private int _biomeTintVersion = int.MinValue;

        /// <summary>
        ///     When the focus has come to another chunk or a slot has changed its owner: writes the colours of the chunks it came back to, which are
        ///     still drawn but lost their place in the tint map to chunks on the other side (DEC-1221). A few per
        ///     frame; they are at the edge of the drawn square, in the horizon fog.
        /// </summary>
        private void RestoreBiomeTint(){
            if (_biomeTint == null || world.ChunkManager == null) return;
            int2 focus = world.Focus.Pos.xz;
            if (!focus.Equals(_biomeTintFocus)){
                _biomeTintFocus = focus;
                _biomeTintRestored = false;
            }

            if (_biomeTintRestored) return;
            using StageMarker.Scope _ = VoxelProfilerMarkers.BiomeTintUpload.Auto();
            for (int i = 0; i < BiomeTintsRestoredPerFrame; i++){
                if (!_biomeTint.TryGetDisplaced(focus, _settings.Chunk.ActiveDrawDistance + 1, out int2 chunk)){
                    _biomeTintRestored = true;
                    return;
                }

                if (world.ChunkManager.TryGetChunk(chunk, out Chunk data))
                    _biomeTint.Ensure(chunk, data.VoxelData, world.BiomeTintPalette);
                else _biomeTint.Forget(chunk);
            }
        }

        private const int BiomeTintsRestoredPerFrame = 2;
        private int2 _biomeTintFocus;
        private bool _biomeTintRestored;

        /// <summary>Tests only: the build of a partition this is true for fails.</summary>
        internal Predicate<int3> FailsBuild;

        internal const int MaxBuildTries = 3;
        private const float RetrySeconds = 1f; // between two tries, so that a short disturbance does not use them all up
        private readonly List<(int3 partition, float at)> _retries = new();
        private readonly Dictionary<int3, int> _failedBuilds = new(); // how often each partition's build has failed

        /// <summary>
        ///     Builds the partition again, a few times: an error that passes leaves no hole, and one that stays does not keep
        ///     the build slots busy. One line in the log for the first failure, and one when the partition is left out.
        /// </summary>
        /// <param name="partition">The partition.</param>
        /// <param name="why">The error.</param>
        /// <param name="swap">The others of its group are drawn, so one looks through the world until it is there: the second try is at once.</param>
        private void BuildFailed(int3 partition, string why, bool swap){
            _failedBuilds.TryGetValue(partition, out int tries);
            _failedBuilds[partition] = ++tries;
            string name = $"Partition {partition.x}, {partition.y}, {partition.z}";
            if (tries == 1) VoxelEngineLogger.Error<VoxelWorldRenderer>($"{name} could not be built, it is tried again: {why}");
            if (tries == MaxBuildTries) VoxelEngineLogger.Error<VoxelWorldRenderer>($"{name} is left out after {MaxBuildTries} tries: {why}");
            if (swap && tries == 1) EnqueuePartitionBuild(partition);
            else if (tries < MaxBuildTries) _retries.Add((partition, Time.unscaledTime + RetrySeconds));
        }

        private void RetryFailedBuilds(){
            for (int i = _retries.Count - 1; i >= 0; i--){
                (int3 partition, float at) = _retries[i];
                if (Time.unscaledTime < at) continue;
                _retries.RemoveAt(i);
                if (_requestedPartitions.Contains(partition)) EnqueuePartitionBuild(partition); // else released meanwhile
            }
        }

        private bool IsBuildInFlight(int3 partition){
            for (int i = 0; i < _inFlightBuilds.Length; i++){
                InFlightBuild build = _inFlightBuilds[i];
                if (build.Active && build.Partition.Equals(partition)) return true;
            }

            return false;
        }

        private bool IsAnyBuildInFlight(List<int3> partitions){
            foreach (int3 partition in partitions)
                if (IsBuildInFlight(partition)) return true;
            return false;
        }

        /// <summary>
        ///     Whether the point counts of a build are read back, and those of all swap groups up to its own: an earlier one may have
        ///     faces that this one needs.
        /// </summary>
        private bool MayBeDrawn(in InFlightBuild asked){
            if (!asked.Handler.IsReadBackDone) return false;
            foreach (InFlightBuild build in _inFlightBuilds)
                if (build.Active && build.Swap && build.Group <= asked.Group && !build.Handler.IsReadBackDone) return false;
            return true;
        }

        /// <summary>
        ///     Completes finished partition builds and applies their results, those of a swap group all in one frame.
        /// </summary>
        private void CompleteFinishedPartitionBuilds(){
            using StageMarker.Scope _ = VoxelProfilerMarkers.PointBuildComplete.Auto();
            bool updatedPartitions = false;

            for (int i = 0; i < _maxInFlight; i++){
                InFlightBuild build = _inFlightBuilds[i];
                if (!build.Active) continue;
                if (!MayBeDrawn(build)) continue;

                _inFlightBuilds[i] = default;

                try{
                    bool built = build.Handler.TryCompleteBuild(out int[] pointCounts);
                    if (_isDestroyed) return;
                    if (!_requestedPartitions.Contains(build.Partition)) continue;

                    // Zero counts from a failed read-back would release the partition's pages for good: keep its
                    // geometry and build it again.
                    if (!built){
                        BuildFailed(build.Partition, "the point counts could not be read back", build.Swap);
                        continue;
                    }

                    // A newer build is coming; but the others of a swap group are drawn now and need this one
                    if (!build.Swap && _pendingBuildSet.Contains(build.Partition)) continue;

                    using (VoxelProfilerMarkers.PointBuildCopy.Auto())
                        _copyPointsHandler.CopyJob(build.Handler, build.Partition, pointCounts);
                    world.ChunkManager?.PartitionDrawn(build.Partition, build.Version, DataImporter.Instance.VoxelRegistry.ViewTable);
                    if (StageClock.On){
                        StageClock.Add(StageCount.BuildsFinished, 1);
                        StageClock.Add(StageCount.PointsCopied, Total(pointCounts));
                    }

                    updatedPartitions = true;
                    if (_failedBuilds.Count > 0) _failedBuilds.Remove(build.Partition);
                }
                catch (Exception e){
                    BuildFailed(build.Partition, e.ToString(), build.Swap);
                }
            }

            if (updatedPartitions) RequestBuffersRebuild();
        }

        private static long Total(int[] pointCounts){
            long points = 0;
            foreach (int count in pointCounts) points += count;
            return points;
        }

        /// <summary>
        ///     Adds or updates a chunk's voxel data in the interval store.
        /// </summary>
        /// <param name="chunk">The chunk position.</param>
        /// <param name="voxelData">The voxel data to store.</param>
        private void AddOrUpdateChunk(int2 chunk, UnsafeIntervalList<ushort> voxelData){
            using StageMarker.Scope _ = VoxelProfilerMarkers.GpuUploadChunk.Auto();
            // validate before the old list is touched, otherwise a rejected update leaves a broken list in the map
            // that the next partition build reads
            if (voxelData.Length != VoxelsPerChunk) throw new Exception("Voxel data length mismatch!");
            UploadIntervals(_voxelLists, chunk, voxelData);
        }

        /// <summary>
        ///     Adds or updates a chunk's light in the interval store (same format as the voxel data).
        /// </summary>
        /// <param name="chunk">The chunk position.</param>
        /// <param name="lightData">The light data to store.</param>
        private void AddOrUpdateLight(int2 chunk, UnsafeIntervalList<ushort> lightData){
            using StageMarker.Scope _ = VoxelProfilerMarkers.GpuUploadChunk.Auto();
            if (lightData.Length != VoxelsPerChunk) throw new Exception("Light data length mismatch!");
            UploadIntervals(_lightLists, chunk, lightData);
        }

        /// <summary>
        ///     Writes an interval list to the chunk's list in <paramref name="lists" />, keeping its pages in
        ///     the interval store where they still fit.
        /// </summary>
        private void UploadIntervals(Dictionary<int2, IntervalRange> lists, int2 chunk, UnsafeIntervalList<ushort> data){
            if (_isDestroyed) return;
            lists.TryGetValue(chunk, out IntervalRange range);
            _intervalStore.Upload(ref range, data);
            lists[chunk] = range;
            StageClock.Add(StageCount.BytesUploaded, (data.CompressedLength + 1) * ChunkIntervalStore.BytesPerInterval);
        }

        /// <summary>
        ///     Removes a chunk's voxel data and light from the interval store when evicted.
        /// </summary>
        /// <param name="chunk">The chunk position.</param>
        private void RemoveChunkData(int2 chunk){
            using StageMarker.Scope _ = VoxelProfilerMarkers.RenderRelease.Auto();
            if (_voxelLists.Remove(chunk, out IntervalRange voxelList)) _intervalStore.Release(ref voxelList);
            if (_lightLists.Remove(chunk, out IntervalRange lightList)) _intervalStore.Release(ref lightList);
            _biomeTint?.Forget(chunk);
            Smoke?.Forget(chunk);
        }

        /// <summary>
        ///     Removes render data for a partition when it's evicted.
        /// </summary>
        /// <param name="partition">The partition position.</param>
        private void RemovePartitionRenderData(int3 partition){
            if (_isDestroyed) return;
            using StageMarker.Scope _ = VoxelProfilerMarkers.RenderRelease.Auto();

            _requestedPartitions.Remove(partition);
            _pendingBuildSet.Remove(partition);
            if (_failedBuilds.Count > 0) _failedBuilds.Remove(partition);
            // The result of a build that still runs is from before the release: a newer request replaces it
            for (int i = 0; i < _maxInFlight; i++)
                if (_inFlightBuilds[i].Active && _inFlightBuilds[i].Partition.Equals(partition)) _inFlightBuilds[i] = _inFlightBuilds[i].Alone();
            world.ChunkManager?.PartitionReleased(partition);

            bool changed = false;
            changed |= _solidBufferManager.ReleasePartition(partition);
            changed |= _transparentBufferManager.ReleasePartition(partition);
            changed |= _foliageBufferManager.ReleasePartition(partition);
            changed |= _cutoutBufferManager.ReleasePartition(partition);

            if (!changed) return;

            RequestBuffersRebuild();
        }

        /// <summary>
        ///     Represents an in-flight partition build operation.
        /// </summary>
        private struct InFlightBuild{
            /// <summary>
            ///     True while this slot holds a build.
            /// </summary>
            public readonly bool Active;

            /// <summary>
            ///     The point builder handler responsible for this build.
            /// </summary>
            public readonly PointBuilderHandler Handler;

            /// <summary>
            ///     The partition coordinates being built.
            /// </summary>
            public readonly int3 Partition;

            /// <summary>The last write to the voxels the build sees.</summary>
            public readonly int Version;

            /// <summary>Builds that started together have the same number, later ones a higher one.</summary>
            public readonly int Group;

            /// <summary>Whether the builds of the group are drawn from the same frame on, and later groups not before them.</summary>
            public readonly bool Swap;

            /// <summary>
            ///     Initializes a new instance of the InFlightBuild class.
            /// </summary>
            /// <param name="partition">The partition position.</param>
            /// <param name="handler">The point builder handler; its read-back state tells when the build is done.</param>
            /// <param name="version">The last write the build sees (<see cref="ChunkManager.BuildVersion" />).</param>
            /// <param name="group">The number of the builds it started with.</param>
            /// <param name="swap">Whether these are drawn together.</param>
            public InFlightBuild(int3 partition, PointBuilderHandler handler, int version, int group, bool swap){
                Group = group;
                Swap = swap;
                Version = version;
                Active = true;
                Partition = partition;
                Handler = handler;
            }

            /// <summary>The same build, which no other waits for.</summary>
            public InFlightBuild Alone(){
                return new InFlightBuild(Partition, Handler, Version, Group, false);
            }
        }
    }

    /// <summary>
    ///     Contains metadata about a partition for GPU processing.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PartitionMetadata{
        /// <summary>
        ///     The partition grid coordinates.
        /// </summary>
        public int3 PartitionPos;

        /// <summary>
        ///     The world space position of the partition.
        /// </summary>
        public int3 PartitionWorldPos;
    }
}
