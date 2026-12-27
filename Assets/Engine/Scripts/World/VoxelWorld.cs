using System;
using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.ColliderBake;
using Engine.Scripts.Jobs.ColliderMeshing;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Jobs.Light;
using Engine.Scripts.Render;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.World{
    /// <summary>
    ///     Top-level world controller that wires together chunk generation, meshing and colliders
    ///     and exposes a simple API for querying and modifying voxels around a focus transform.
    /// </summary>
    [DefaultExecutionOrder(-101)]
    public class VoxelWorld : Singleton<VoxelWorld>{
        [SerializeField] private Transform focus;

        [SerializeField] private VoxelEngineSettings settings;

        [SerializeField] public bool ShowGizmos;
        private CMeshBuildScheduler _cMeshBuildScheduler;
        private ChunkPool _chunkPool;
        private ChunkScheduler _chunkScheduler;
        private ColliderBakeScheduler _colliderBakeScheduler;
        private LightScheduler _lightScheduler;

        private Coroutine _focusUpdateRoutine;

        private bool _isFocused;
        private bool _isShuttingDown;

        private string[] _biomeNames = Array.Empty<string>(); // of the config the chunk jobs use
        private BiomeTintPalette _biomeTintPalette = BiomeTintPalette.FromBiomes(null, 0); // same order, tint map
        private Color[] _biomeWaterFogColors = Array.Empty<Color>(); // same order, for the underwater fog
        private Vector4[] _biomeAirFogs = Array.Empty<Vector4>(); // same order: the air fog, linear colour and density

        private VoxelEngineScheduler _scheduler;

        internal event Action<Chunk> ChunkChanged;
        internal event Action<Chunk> ChunkDataReady;

        /// <summary>A chunk's light was computed or changed (the renderer uploads it).</summary>
        internal event Action<Chunk> ChunkLightChanged;
        internal event Action<int2> ChunkEvicted;
        internal event Action<int3> PartitionEvicted;
        internal event Action<HashSet<int3>> PartitionBuildRequested;

        /// <summary>
        ///     The world was torn down for another draw distance and is about to be built again: the old chunks are
        ///     evicted (with their events), the new ones are not loaded yet. The renderer sizes its stores again here.
        /// </summary>
        internal event Action DrawDistanceRebuilding;

        /// <summary>The world was built again with the draw distance passed; loading restarts around the focus.</summary>
        public event Action<int> DrawDistanceChanged;

        internal void RaiseChunkChanged(Chunk chunk){
            ChunkChanged?.Invoke(chunk);
        }

        internal void RaiseChunkDataReady(Chunk chunk){
            ChunkDataReady?.Invoke(chunk);
        }

        internal void RaiseChunkLightChanged(Chunk chunk){
            ChunkLightChanged?.Invoke(chunk);
        }

        internal void RaiseChunkEvicted(int2 chunkPos){
            ChunkEvicted?.Invoke(chunkPos);
        }

        internal void RaisePartitionEvicted(int3 partitionPos){
            PartitionEvicted?.Invoke(partitionPos);
        }

        internal void RequestPartitionBuild(HashSet<int3> partitions){
            PartitionBuildRequested?.Invoke(partitions);
        }

        /// <summary>
        ///     Partitions that wait in the renderer for a free GPU build slot; the renderer keeps the number current
        ///     (0 without a renderer). The mesh stage holds its next batch while the renderer is behind, see
        ///     <see cref="CMeshBuildScheduler.RendererBehind" />.
        /// </summary>
        internal int PendingPartitionBuilds{ get; set; }

        /// <summary>
        ///     The world around the focus is built: the world has taken the focus transform's current partition, every
        ///     stage (data, light, mesh, collider) sleeps and no partition waits for the renderer. Builds the renderer
        ///     has already started (read-back, copy) are not counted; a caller that needs them done waits a few quiet
        ///     frames more. False while the world is not running.
        /// </summary>
        public bool PipelineIdle => _isFocused && _scheduler != null &&
                                    Focus.Pos.Equals(WorldToPartitionPos(focus.position.Int3())) &&
                                    _scheduler.Idle && PendingPartitionBuilds == 0;

        /// <summary>
        ///     Gets the voxel ID at the given world voxel position.
        /// </summary>
        /// <param name="position">World voxel position.</param>
        /// <returns>Voxel ID at the given position.</returns>
        public ushort GetVoxel(int3 position){
            return ChunkManager.GetVoxel(position);
        }

        /// <summary>
        ///     Sets the voxel ID at a given world voxel position and optionally triggers a remesh.
        /// </summary>
        /// <param name="voxelId">Voxel ID to set.</param>
        /// <param name="position">World voxel position.</param>
        /// <param name="remesh">If true, the affected chunks will be re-meshed.</param>
        /// <returns><c>true</c> if the voxel could be set; otherwise, <c>false</c>.</returns>
        public bool SetVoxel(ushort voxelId, Vector3Int position, bool remesh = true){
            return ChunkManager.SetVoxel(voxelId, position.Int3(), remesh);
        }

        /// <summary>
        ///     The voxel at a world voxel position; false when its chunk is not loaded or Y is outside the world.
        /// </summary>
        public bool TryGetVoxel(int3 position, out ushort voxelId){
            voxelId = 0;
            return ChunkManager != null && ChunkManager.TryGetVoxel(position, out voxelId);
        }

        /// <summary>
        ///     Sets many voxels at once (e.g. a console fill): a few go through <see cref="SetVoxel" /> one by one, more
        ///     relight their chunks once instead of one light edit per voxel (see <c>ChunkManager.SetVoxels</c>). Cells
        ///     whose chunk is not loaded are skipped.
        /// </summary>
        /// <returns>The number of voxels set.</returns>
        public int SetVoxels(IReadOnlyList<(int3 position, ushort id)> writes){
            return ChunkManager?.SetVoxels(writes) ?? 0;
        }

        /// <summary>
        ///     Works out what an edit changes besides its own voxel, for plants (see <see cref="PlantEdit" />); hand its
        ///     writes to <see cref="SetVoxels" />. Setting a voxel directly changes only that voxel.
        /// </summary>
        public PlantEdit CreatePlantEdit(){
            return new PlantEdit(DataImporter.Instance.VoxelRegistry, TryGetVoxel, ReadColumn);
        }

        /// <summary>
        ///     Reads cells of one column from <paramref name="bottom" /> upwards as runs of one voxel each (see
        ///     <c>ChunkManager.ReadColumn</c>); false when its chunk is not loaded.
        /// </summary>
        public bool ReadColumn(int3 bottom, int height, List<(int3 bottom, int height, ushort id)> into){
            return ChunkManager != null && ChunkManager.ReadColumn(bottom, height, into);
        }

        /// <summary>
        ///     Writes column runs of an edit that runs over several frames, without remeshing or relighting; call
        ///     <see cref="RefreshVoxels" /> once it is done (see <c>ChunkManager.WriteColumns</c>).
        /// </summary>
        /// <returns>The number of voxels that changed.</returns>
        public int WriteColumns(IReadOnlyList<(int3 bottom, int height, ushort id)> runs,
            List<(int3 bottom, int height, ushort id)> changed, out int missed){
            missed = 0;
            if (ChunkManager != null) return ChunkManager.WriteColumns(runs, changed, out missed);
            foreach ((int3 _, int height, ushort _) in runs) missed += height;
            return 0;
        }

        /// <summary>Remeshes and relights the loaded chunks of a box after <see cref="WriteColumns" />.</summary>
        public void RefreshVoxels(int3 min, int3 max){
            ChunkManager?.RefreshVoxels(min, max);
        }

        /// <summary>True once the chunk column holding the world voxel position has its data generated.</summary>
        /// <param name="position">World voxel position; only x and z are used.</param>
        public bool IsChunkLoaded(int3 position){
            return ChunkManager.IsChunkLoaded(VoxelConstants.WorldToChunkPos(position));
        }

        /// <summary>
        ///     True if the partition at <paramref name="pos" /> is active and its collider is ready: baked, or known
        ///     to be empty (a partition without a solid open face has no collider and needs no bake).
        /// </summary>
        /// <param name="pos">Partition position.</param>
        public bool IsCollidable(int3 pos){
            return _chunkPool.IsPartitionActive(pos) && _chunkPool.IsCollidable(pos);
        }

        /// <summary>
        ///     True once the partition at <paramref name="pos" /> is built: its picture is requested, so a player set down
        ///     there does not stand on ground that is not drawn yet. Moving on the voxel data needs no collider.
        /// </summary>
        /// <param name="pos">Partition position.</param>
        public bool IsBuilt(int3 pos){
            return _chunkPool.IsPartitionActive(pos);
        }

        /// <summary>
        ///     Whether the world builds the partition at <paramref name="pos" /> while the focus stays where it is now: it is
        ///     within the draw distance on every axis. Waiting for any other never ends.
        /// </summary>
        /// <param name="pos">Partition position.</param>
        public bool IsInDrawWindow(int3 pos){
            return focus && settings.Chunk.InDrawWindow(pos, WorldToPartitionPos(focus.position.Int3()));
        }

        /// <summary>
        ///     Constructs all engine components (chunk manager, pool and schedulers)
        ///     via the <see cref="VoxelEngineProvider" />.
        /// </summary>
        private void ConstructEngineComponents(){
            ChunkManager = VoxelEngineProvider.Current.ChunkManager();
            ChunkManager.OnChunkChange += RaiseChunkChanged;
            ChunkManager.OnChunkUnloaded += HandleChunkUnloaded;

            _chunkPool = VoxelEngineProvider.Current.ChunkPool(transform);
            _chunkPool.OnChunkEvicted += HandleChunkEvicted;
            _chunkPool.OnPartitionEvicted += HandlePartitionEvicted;

            ConstructSchedulers(VoxelEngineProvider.Current.ChunkDataScheduler(
                ChunkManager,
                DataImporter.Instance.CreateConfig(),
                this
            ));
            RememberBiomeNames(settings.WorldGen);
        }

        /// <summary>
        ///     Biome names and colours in config order, for <see cref="BiomeName" />,
        ///     <see cref="BiomeTintPalette" />, <see cref="BiomeWaterFogColor" /> and <see cref="BiomeAirFog" />. A missing biome gets the
        ///     default colours.
        /// </summary>
        private void RememberBiomeNames(WorldGenSettings worldGen){
            List<Biome> biomes = worldGen.ActiveBiomes();
            _biomeNames = new string[biomes.Count];
            _biomeWaterFogColors = new Color[biomes.Count];
            _biomeAirFogs = new Vector4[biomes.Count];
            MaxBiomeAirFogDensity = 0f;
            for (int i = 0; i < biomes.Count; i++){
                Biome biome = biomes[i];
                _biomeNames[i] = biome ? biome.name : null;
                _biomeWaterFogColors[i] = biome ? biome.WaterFogColor : Biome.DefaultWaterFogColor;
                Color fog = (biome ? biome.FogColor : Biome.DefaultFogColor).linear;
                _biomeAirFogs[i] = new Vector4(fog.r, fog.g, fog.b, biome ? Mathf.Max(biome.FogDensity, 0f) : 0f);
                MaxBiomeAirFogDensity = Mathf.Max(MaxBiomeAirFogDensity, _biomeAirFogs[i].w);
            }

            BiomeColorsVersion++;
            _biomeTintPalette = BiomeTintPalette.FromBiomes(biomes, BiomeColorsVersion);
        }

        /// <summary>
        ///     Water, grass and plant colours per biome index (the column biomes of
        ///     <see cref="ChunkVoxelData.Biomes" />) for the biome tint map. Replaced, not changed, when the world is
        ///     regenerated (<see cref="BiomeColorsVersion" />).
        /// </summary>
        internal BiomeTintPalette BiomeTintPalette => _biomeTintPalette;

        /// <summary>Counts the replacements of <see cref="BiomeTintPalette" />; the tint map rewrites its chunks.</summary>
        internal int BiomeColorsVersion{ get; private set; }

        /// <summary>Underwater fog colour of biome <paramref name="index" />; a new biome's default when out of range.</summary>
        internal Color BiomeWaterFogColor(int index){
            return index >= 0 && index < _biomeWaterFogColors.Length ? _biomeWaterFogColors[index] : Biome.DefaultWaterFogColor;
        }

        /// <summary>
        ///     Air fog of biome <paramref name="index" /> (AD-186): xyz = its colour (linear), w = its density per block;
        ///     none when out of range.
        /// </summary>
        internal Vector4 BiomeAirFog(int index){
            return index >= 0 && index < _biomeAirFogs.Length ? _biomeAirFogs[index] : Vector4.zero;
        }

        /// <summary>The densest air fog of the active biomes, per block; 0 when none has one.</summary>
        internal float MaxBiomeAirFogDensity{ get; private set; }

        /// <summary>
        ///     Hard biome of the loaded column (<paramref name="x" />, <paramref name="z" />) as the chunk job kept it;
        ///     false when its chunk is not loaded or has no column biomes.
        /// </summary>
        public bool TryGetColumnBiome(int x, int z, out int biome){
            biome = 0;
            if (ChunkManager == null) return false;
            int2 chunkPos = new(FloorDiv(x, ChunkWidth), FloorDiv(z, ChunkDepth));
            if (!ChunkManager.TryGetChunk(chunkPos, out Chunk chunk) || !chunk.VoxelData.HasBiomes) return false;
            biome = chunk.VoxelData.GetBiome(x - chunkPos.x * ChunkWidth, z - chunkPos.y * ChunkDepth);
            return true;
        }

        /// <summary>The cave biome of the 8³ cell that holds <paramref name="block" /> (WorldGen v2 §10.19); stone where no chunk is loaded.</summary>
        internal CaveBiome CaveBiomeAt(int3 block){
            if (ChunkManager == null) return CaveBiome.Stone;
            int2 chunkPos = new(FloorDiv(block.x, ChunkWidth), FloorDiv(block.z, ChunkDepth));
            return ChunkManager.TryGetChunk(chunkPos, out Chunk chunk)
                ? chunk.VoxelData.GetCaveBiome(block.x - chunkPos.x * ChunkWidth, block.y, block.z - chunkPos.y * ChunkDepth)
                : CaveBiome.Stone;
        }

        private static int FloorDiv(int a, int b){
            return a >= 0 ? a / b : -((-a + b - 1) / b);
        }

        /// <summary>
        ///     Constructs the job schedulers around the existing chunk manager and pool; <see cref="Regenerate" />
        ///     rebuilds them with another data scheduler.
        /// </summary>
        private void ConstructSchedulers(ChunkScheduler chunkScheduler){
            _chunkScheduler = chunkScheduler;

            _cMeshBuildScheduler = VoxelEngineProvider.Current.MeshBuildScheduler(
                ChunkManager,
                _chunkPool,
                DataImporter.Instance.VoxelRegistry,
                this
            );

            _colliderBakeScheduler = VoxelEngineProvider.Current.ColliderBakeScheduler(
                ChunkManager,
                _chunkPool
            );

            _lightScheduler = VoxelEngineProvider.Current.LightScheduler(
                ChunkManager,
                DataImporter.Instance.VoxelRegistry,
                this
            );

            _scheduler = VoxelEngineProvider.Current.VoxelEngineScheduler(
                _cMeshBuildScheduler,
                _chunkScheduler,
                _colliderBakeScheduler,
                ChunkManager,
                _chunkPool,
                _lightScheduler
            );
        }

        private void HandleChunkEvicted(int2 chunkPos){
            if (_isShuttingDown) return;

            // UnloadChunk raises ChunkEvicted itself (through OnChunkUnloaded); only a chunk the manager no
            // longer holds needs the event raised here.
            if (!ChunkManager.UnloadChunk(chunkPos)) RaiseChunkEvicted(chunkPos);
        }

        private void HandleChunkUnloaded(int2 chunkPos){
            // A pooled chunk whose data is gone keeps its partitions active, and they would never be meshed again
            // after a reload. Reclaiming it raises ChunkEvicted through HandleChunkEvicted.
            if (!_isShuttingDown && _chunkPool.TryReclaimChunk(chunkPos)) return;
            RaiseChunkEvicted(chunkPos);
        }

        private void HandlePartitionEvicted(int3 partitionPos){
            if (_isShuttingDown) return;

            RaisePartitionEvicted(partitionPos);
        }

        /// <summary>
        ///     Waits for the running generation, light, mesh and bake jobs, e.g. before the <see cref="DataImporter" />
        ///     releases the registries they read. Destruction order between the two is not defined.
        /// </summary>
        internal void WaitForJobs(){
            _scheduler?.WaitForJobs();
        }

        /// <summary>A focus no real position equals, so the next focus update always reaches the schedulers.</summary>
        private static PriorityUtil.Focus UnsetFocus => new(new int3(1, 1, 1) * int.MinValue, new float3(0, 0, 1));

        private void TryFocusUpdate(){
            using StageMarker.Scope _ = VoxelProfilerMarkers.FocusCheck.Auto();
            if (!_isFocused) return;
            PriorityUtil.Focus newFocus = new(VoxelConstants.WorldToPartitionPos(focus.position.Int3()),
                focus.forward.Float3());

            if (newFocus.Equals(Focus)) return;
            Focus = newFocus;
            _scheduler.RequestFocusUpdate(Focus);
        }

        #region API

        /// <summary>
        ///     Regenerates the world with <paramref name="worldGen" /> (null = the asset of the engine
        ///     settings), e.g. to compare configurations at the same spot. Running jobs are completed, every loaded
        ///     chunk is evicted through the normal events (the renderer releases its buffers, colliders are cleared)
        ///     and the schedulers are rebuilt; loading restarts around the focus. The settings are copied into the
        ///     generation config, so the caller keeps ownership of <paramref name="worldGen" /> and may destroy it
        ///     afterwards. Edits made to the world are lost. Throws like <see cref="WorldGenSettings.ToConfig" />
        ///     before anything is torn down.
        /// </summary>
        public void Regenerate(WorldGenSettings worldGen = null){
            if (_isShuttingDown) return;

            // Built first, so invalid settings throw while the running world is still intact.
            ChunkScheduler chunkScheduler = VoxelEngineProvider.Current.ChunkDataScheduler(
                ChunkManager,
                DataImporter.Instance.CreateConfig(),
                this,
                worldGen
            );

            _scheduler.CompleteRunning();
            _scheduler.Dispose(); // unsubscribes the job-completion listeners and releases the old config
            _chunkPool.ReclaimAll(); // pool chunks: partitions, colliders and chunk data, with eviction events
            ChunkManager.UnloadAll(); // the load ring outside the draw distance

            ConstructSchedulers(chunkScheduler);
            RememberBiomeNames(worldGen ? worldGen : settings.WorldGen);
            Focus = UnsetFocus;
            TryFocusUpdate();
        }

        /// <summary>Smallest draw distance <see cref="ChangeDrawDistance" /> accepts.</summary>
        public const int MinDrawDistance = 1;

        /// <summary>Largest draw distance <see cref="ChangeDrawDistance" /> accepts.</summary>
        public const int MaxDrawDistance = 32;

        /// <summary>
        ///     Draw distance a world is built with instead of the settings asset's, e.g. the player's saved choice;
        ///     0 for the asset's. Read when a world is built, so set it before the game scene loads. Ignored while
        ///     <see cref="AutomatedRun.Active" />. <see cref="ChangeDrawDistance" /> sets it as well, so a world
        ///     built later (a reloaded scene) keeps the distance.
        /// </summary>
        public static int RequestedDrawDistance{ get; set; }

        /// <summary>The draw distance the running world is built with (chunks in each direction).</summary>
        public int DrawDistance => settings.Chunk.ActiveDrawDistance;

        /// <summary>
        ///     The main-thread time the engine's scheduler may use in the current frame, in milliseconds, after the
        ///     frame cap; 0 when the limit is switched off or the world is not running.
        /// </summary>
        public float MainThreadBudgetMs => _scheduler?.Budget?.EffectiveMilliseconds ?? 0f;

        /// <summary>
        ///     Reads the light at a world voxel position: sky and block channels packed as in <see cref="VoxelLight" />.
        ///     False when the chunk is not loaded or not lit yet.
        /// </summary>
        public bool TryGetLight(int3 position, out ushort light){
            light = 0;
            return ChunkManager != null && ChunkManager.TryGetLight(position, out light);
        }

        /// <summary>
        ///     Builds the world again with another draw distance, in the running scene. Running jobs are completed,
        ///     every chunk is evicted through the normal events, and everything sized from the draw distance is made
        ///     anew: the chunk store, the chunk and partition pool with its objects, the schedulers and the
        ///     renderer's stores (<see cref="DrawDistanceRebuilding" />). Loading restarts around the focus, so the
        ///     ground under the player is missing for a moment; edits made to the world are lost, and the world is
        ///     generated with the settings asset's configuration again (not one passed to <see cref="Regenerate" />).
        ///     The settings asset is not written: the distance is held as an override until the world is destroyed.
        /// </summary>
        /// <param name="drawDistance">
        ///     Chunks in each direction, <see cref="MinDrawDistance" /> to <see cref="MaxDrawDistance" />.
        /// </param>
        /// <returns>False when nothing was rebuilt: the distance is the current one, or the world is shutting down.</returns>
        public bool ChangeDrawDistance(int drawDistance){
            if (drawDistance < MinDrawDistance || drawDistance > MaxDrawDistance)
                throw new ArgumentOutOfRangeException(nameof(drawDistance), drawDistance,
                    $"the draw distance must be {MinDrawDistance} to {MaxDrawDistance}");
            RequestedDrawDistance = drawDistance;
            if (_isShuttingDown || _scheduler == null || drawDistance == DrawDistance) return false;

            _scheduler.CompleteRunning();
            _scheduler.Dispose();
            _chunkPool.ReclaimAll(); // eviction events: the renderer releases its lists and pages
            ChunkManager.UnloadAll();
            DisposePool();
            _chunkPool.DestroyChunkObjects();
            DisposeChunkManager();

            settings.Chunk.DrawDistanceOverride = drawDistance == settings.Chunk.DrawDistance ? 0 : drawDistance;
            DrawDistanceRebuilding?.Invoke();

            ConstructEngineComponents();
            Focus = UnsetFocus;
            TryFocusUpdate();
            DrawDistanceChanged?.Invoke(drawDistance);
            return true;
        }

        /// <summary>
        ///     Samples column (<paramref name="x" />, <paramref name="z" />) with the generation config the chunks are
        ///     built from (after <see cref="Regenerate" /> the new one): climate fields, height, biomes and flora as
        ///     <see cref="WorldSampler.SampleColumn(int,int,in WorldGenConfig,out ColumnSample)" /> gives them. Biome
        ///     indices resolve with <see cref="BiomeName" />. False while the world is not running.
        /// </summary>
        public bool TrySampleColumn(int x, int z, out ColumnSample sample){
            sample = default;
            if (_isShuttingDown || _chunkScheduler == null) return false;
            WorldGenConfig cfg = _chunkScheduler.WorldGen;
            if (!cfg.IsCreated) return false;
            if (cfg.Generator == WorldGenerator.Density) return TrySampleDensityColumn(x, z, cfg, out sample);
            WorldSampler.SampleColumn(x, z, cfg, out sample);
            return true;
        }

        private CompiledNoiseGraph _densitySampleGraph;
        private int2 _densitySampleColumn;
        private ColumnSample _densitySample;
        private int _densitySampleProvince = -1;

        /// <summary>
        ///     The density generator's column (WorldGen v2): hard biome, top terrain voxel and the five climate values
        ///     (in [−1, 1]) from <see cref="BiomeColumnSampler" />, cached per column. The surface source is the hard
        ///     biome; the blend's pick is not sampled.
        /// </summary>
        private bool TrySampleDensityColumn(int x, int z, in WorldGenConfig cfg, out ColumnSample sample){
            sample = default;
            CompiledNoiseGraph graph = _chunkScheduler.Graph;
            if (graph == null || !cfg.Layout.HasBoxes) return false;
            int2 column = new(x, z);
            if (ReferenceEquals(graph, _densitySampleGraph) && column.Equals(_densitySampleColumn)){
                sample = _densitySample;
                return true;
            }

            using BiomeColumns c = BiomeColumnSampler.Sample(graph, cfg.Layout, cfg.Seed, new[]{ new float2(x, z) }, true, true, cfg.WaterLevel);
            int biome = c.Biome[0] == byte.MaxValue ? -1 : c.Biome[0];
            sample.HardBiome = sample.SurfaceSource = sample.DominantMaterialBiome = biome;
            sample.ColumnHeight = c.Top[0];
            sample.Height = c.Top[0];
            sample.Fields = new WorldFields{ T = c.Climate[0], F = c.Climate[1], C = c.Climate[2], E = c.Climate[3], W = c.Climate[4] };
            _densitySampleGraph = graph;
            _densitySampleColumn = column;
            _densitySample = sample;
            _densitySampleProvince = c.Province.IsCreated && c.Province[0] < GeologyNames.Provinces.Length ? c.Province[0] : -1;
            return true;
        }

        /// <summary>
        ///     The geological province of column (<paramref name="x" />, <paramref name="z" />), as
        ///     <c>locate</c> names it; false unless the density generator runs with the geology outputs.
        /// </summary>
        public bool TryGetProvince(int x, int z, out string province){
            province = null;
            if (!TrySampleColumn(x, z, out _) || _chunkScheduler?.Graph == null || !ReferenceEquals(_chunkScheduler.Graph, _densitySampleGraph) ||
                _densitySampleProvince < 0)
                return false;
            province = GeologyNames.Provinces[_densitySampleProvince];
            return true;
        }

        /// <summary>Name of biome <paramref name="index" /> of <see cref="TrySampleColumn" />; null when out of range.</summary>
        public string BiomeName(int index){
            return index >= 0 && index < _biomeNames.Length ? _biomeNames[index] : null;
        }

        /// <summary>The target of <see cref="TryLocate" /> that finds the highest peak nearby.</summary>
        public const string PeakTarget = "peak";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest river water (§9.2).</summary>
        public const string RiverTarget = "river";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest frozen river water (DEC-207, DEC-373).</summary>
        public const string FrozenRiverTarget = "frozen_river";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest cave mouth on land (§10.13).</summary>
        public const string CaveTarget = "cave";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest canyon (the middle of its path, §10.9).</summary>
        public const string CanyonTarget = "canyon";

        /// <summary>The <see cref="TryLocate(string,Vector3,out Vector3Int,out string)" /> target of the river stretches in karst galleries.</summary>
        public const string CaveRiverTarget = "cave_river";
        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest sea cave's entrance (§10.17).</summary>
        public const string SeaCaveTarget = "sea_cave";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest fault trace in the fault region.</summary>
        public const string FaultTarget = "fault";

        /// <summary>The volcanoes' member target (§10.18): the cinder cones round a volcano.</summary>
        public const string CinderConeTarget = "cinder_cone";

        /// <summary>The volcanoes by activity (§10.18), in the order of <see cref="VolcanoShapes.Extinct" />, dormant and active.</summary>
        public static readonly string[] VolcanoActivityTargets ={ "extinct_volcano", "dormant_volcano", "active_volcano" };

        /// <summary>
        ///     The islands of the hot-spot chains by age (§10.18), in the order of <see cref="IslandShapes.Shield" />,
        ///     forested and guyot.
        /// </summary>
        public static readonly string[] IslandAgeTargets ={ "shield_island", "forested_island", "guyot" };

        /// <summary>The first feature row that draws volcanoes, −1 when none.</summary>
        private static int VolcanoType(in FeatureConfig features) => ShapeType(features, FeatureShape.Volcano);

        /// <summary>The first feature row of shape <paramref name="shape" />, −1 when none.</summary>
        private static int ShapeType(in FeatureConfig features, FeatureShape shape){
            for (int i = 0; i < features.Count; i++)
                if (features.Types[i].Shape == (byte)shape)
                    return i;
            return -1;
        }

        /// <summary>
        ///     What <see cref="TryLocate" /> finds: the biome names of the layout, the provinces and <see cref="FaultTarget" />
        ///     when the graph has the geology outputs (§10.11), the feature types (their centres), <see cref="RiverTarget" />, <see cref="FrozenRiverTarget" /> (when
        ///     rivers freeze) when the graph has a river output, <see cref="CaveTarget" />, the cave biomes (<see cref="CaveBiomes.Names" />, a place inside such a cave) and
        ///     <see cref="SeaCaveTarget" /> when the world has caves, and <see cref="PeakTarget" />; empty
        ///     unless the density generator runs.
        /// </summary>
        public IReadOnlyList<string> LocateTargets{
            get{
                if (_isShuttingDown || _chunkScheduler?.Graph == null || !_chunkScheduler.WorldGen.Layout.HasBoxes) return Array.Empty<string>();
                List<string> targets = new();
                foreach (string name in _biomeNames)
                    if (!string.IsNullOrEmpty(name))
                        targets.Add(name);
                if (_chunkScheduler.Graph.Output(GraphOutputs.River) is{ BoundOnly: false, LatticeValue: >= 0 }){
                    targets.Add(RiverTarget);
                    if (_chunkScheduler.WorldGen.SurfaceRules.RiverIce >= 0) targets.Add(FrozenRiverTarget);
                }
                if (_chunkScheduler.WorldGen.Caves.Enabled){
                    targets.Add(CaveTarget);
                    if (_chunkScheduler.Graph.Output(GraphOutputs.CavePatch) != null) targets.AddRange(CaveBiomes.Names[1..]);
                    targets.Add(SeaCaveTarget);
                    if (_chunkScheduler.WorldGen.Caves is{ SeaCaves: true } and ({ SurfCaveChance: > 0f } or{ SeaHoleChance: > 0f })) targets.AddRange(SeaCaveFinder.Names);
                }
                if (_chunkScheduler.WorldGen.Caves.Canyons) targets.Add(CanyonTarget);
                if (_chunkScheduler.WorldGen.Caves is{ Enabled: true, RiverChance: > 0f } && _chunkScheduler.Graph.Output(GraphOutputs.KarstGallery) != null) targets.Add(CaveRiverTarget);

                if (GeologySlots.Of(_chunkScheduler.Graph).IsCreated){
                    targets.AddRange(GeologyNames.Provinces);
                    targets.Add(FaultTarget);
                }

                FeatureConfig features = _chunkScheduler.WorldGen.Features;
                for (int i = 0; i < features.Count; i++) targets.Add(features.Types[i].Name.ToString());
                if (VolcanoType(features) >= 0){
                    targets.Add(CinderConeTarget);
                    targets.AddRange(VolcanoActivityTargets);
                }
                if (ShapeType(features, FeatureShape.Hotspot) >= 0) targets.AddRange(IslandAgeTargets);
                if (ShapeType(features, FeatureShape.Highlight) >= 0) targets.AddRange(HighlightShapes.Names);

                targets.Add(PeakTarget);
                return targets;
            }
        }

        /// <summary>
        ///     The nearest column of a biome, of (frozen) river water or of a cave mouth, or the highest peak within <see cref="BiomeLocator.PeakRadius" />, from
        ///     the density generator's 2D program and biome lookup without generating chunks (WorldGen v2 §13.6); cave mouths
        ///     from chunks generated up to the caves (<see cref="CaveLocator" />): x and z of the column, y one block above its
        ///     top terrain voxel (at least the water level for wet columns).
        /// </summary>
        public bool TryLocate(string target, Vector3 from, out Vector3Int position, out string error){
            List<Vector3Int> places = new(1);
            bool found = TryLocate(target, from, 1, places, out error);
            position = found ? places[0] : default;
            return found;
        }

        /// <summary>
        ///     Up to <paramref name="count" /> places of <paramref name="target" /> as <see cref="TryLocate(string,Vector3,out Vector3Int,out string)" />
        ///     finds the nearest one, into <paramref name="into" />: nearest first and at least
        ///     <see cref="BiomeLocator.PlaceSeparation" /> apart for areas (biomes, rivers, cave mouths, provinces, faults);
        ///     the nearest feature centres; the highest peaks that far apart.
        /// </summary>
        public bool TryLocate(string target, Vector3 from, int count, List<Vector3Int> into, out string error){
            count = Math.Max(1, count);
            if (_isShuttingDown || _chunkScheduler?.Graph == null || !_chunkScheduler.WorldGen.Layout.HasBoxes){
                error = "Only the density generator can locate places.";
                return false;
            }

            WorldGenConfig cfg = _chunkScheduler.WorldGen;
            CompiledNoiseGraph graph = _chunkScheduler.Graph;
            int2 start = new(Mathf.FloorToInt(from.x), Mathf.FloorToInt(from.z));
            List<LocatedColumn> places = new(count);
            int feature = cfg.Features.TypeIndex(target);
            int activity = -1, age = -1;
            bool members = false;
            if (feature < 0 && string.Equals(target, CinderConeTarget, StringComparison.OrdinalIgnoreCase)){
                feature = VolcanoType(cfg.Features);
                members = true;
            }
            else if (feature < 0 && (activity = Array.FindIndex(VolcanoActivityTargets, t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase))) >= 0)
                feature = VolcanoType(cfg.Features);
            else if (feature < 0 && (age = Array.FindIndex(IslandAgeTargets, t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase))) >= 0)
                feature = ShapeType(cfg.Features, FeatureShape.Hotspot);
            else if (feature < 0 && (age = Array.FindIndex(HighlightShapes.Names, t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase))) >= 0)
                feature = ShapeType(cfg.Features, FeatureShape.Highlight);

            if (string.Equals(target, PeakTarget, StringComparison.OrdinalIgnoreCase)){
                if (count == 1){
                    if (BiomeLocator.FindPeak(graph, cfg.Layout, cfg.Seed, start, out int2 peak, out int peakTop, cfg.WaterLevel))
                        places.Add(new LocatedColumn(peak, peakTop, false));
                }
                else{
                    BiomeLocator.FindPeaks(graph, cfg.Layout, cfg.Seed, start, count, places, cfg.WaterLevel);
                }

                if (places.Count == 0){
                    error = "No peak found.";
                    return false;
                }
            }
            else if (string.Equals(target, RiverTarget, StringComparison.OrdinalIgnoreCase)){
                if (!BiomeLocator.FindRiver(graph, cfg.Layout, cfg.Seed, start, out _, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No river within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }
            else if (string.Equals(target, FrozenRiverTarget, StringComparison.OrdinalIgnoreCase)){
                if (!BiomeLocator.FindFrozenRiver(graph, cfg.Layout, cfg.Seed, start, cfg.SurfaceRules, out _, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No frozen river within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }
            else if (string.Equals(target, CaveTarget, StringComparison.OrdinalIgnoreCase)){
                if (!CaveLocator.Find(graph, cfg, start, false, count, places)){
                    error = cfg.Caves.Enabled ? $"No cave mouth within {CaveLocator.RadiusFor(count)} blocks." : "This world has no caves.";
                    return false;
                }
            }
            else if (Array.FindIndex(CaveBiomes.Names, n => string.Equals(n, target, StringComparison.OrdinalIgnoreCase)) is > 0 and var caveBiome){
                if (!CaveLocator.FindBiome(graph, cfg, start, (CaveBiome)caveBiome, count, places)){
                    error = cfg.Caves.Enabled ? $"No {CaveBiomes.Names[caveBiome]} within {CaveLocator.MaxBiomeRadius} blocks." : "This world has no caves.";
                    return false;
                }
            }
            else if (string.Equals(target, SeaCaveTarget, StringComparison.OrdinalIgnoreCase)){
                if (!SeaCavePath.Find(graph, cfg, start, count, places)){
                    error = cfg.Caves.Enabled && cfg.Caves.SeaCaves ? $"No sea cave within {SeaCavePath.MaxFindRadius} blocks." : "This world has no sea caves.";
                    return false;
                }
            }
            else if (Array.FindIndex(SeaCaveFinder.Names, n => string.Equals(n, target, StringComparison.OrdinalIgnoreCase)) is >= 0 and var seaCave){
                if (!SeaCaveFinder.Locate(graph, cfg, SeaCaveRules.Of(cfg.Caves, cfg.Seed, cfg.WaterLevel), (SeaCaveKind)seaCave, start, count, places)){
                    error = cfg.Caves.Enabled && cfg.Caves.SeaCaves ? $"No {SeaCaveFinder.Names[seaCave].Replace('_', ' ')} within {SeaCaveFinder.MaxRadius} blocks." : "This world has no sea caves.";
                    return false;
                }
            }
            else if (string.Equals(target, CaveRiverTarget, StringComparison.OrdinalIgnoreCase)){
                if (!RiverStretchLocator.Find(graph, cfg, start, count, places)){
                    error = cfg.Caves.Enabled ? $"No cave river within {RiverStretchLocator.MaxRadius} blocks." : "This world has no caves.";
                    return false;
                }
            }
            else if (string.Equals(target, CanyonTarget, StringComparison.OrdinalIgnoreCase)){
                if (!CanyonLocator.Find(graph, cfg, start, count, places)){
                    error = cfg.Caves.Canyons ? $"No canyon within {CanyonLocator.MaxRadius} blocks." : "Canyons are off.";
                    return false;
                }
            }
            else if (string.Equals(target, FaultTarget, StringComparison.OrdinalIgnoreCase)){
                if (!BiomeLocator.FindFault(graph, cfg.Layout, cfg.Seed, start, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No fault on land within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }
            else if (feature >= 0){
                List<Feature> found = new(count);
                if (count == 1){
                    if (FeatureList.FindNearest(graph, cfg, feature, start, BiomeLocator.MaxBiomeRadius, out Feature nearest, age, members, activity, age >= 0))
                        found.Add(nearest);
                }
                else{
                    FeatureList.FindNearest(graph, cfg, feature, start, BiomeLocator.MaxBiomeRadius, count, found, age, members, activity, age >= 0);
                }

                if (found.Count == 0){
                    string what = members || activity >= 0 || age >= 0 ? target.ToLowerInvariant().Replace('_', ' ') : cfg.Features.Types[feature].Name.ToString();
                    error = $"No {what} within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }

                foreach (Feature f in found){
                    byte shape = cfg.Features.Types[f.Type].Shape;
                    // A cave highlight lies deep under the ground: arrive inside it, on its floor.
                    if (shape == (byte)FeatureShape.Highlight){
                        int3 stand = HighlightShapes.Stand(f);
                        places.Add(new LocatedColumn(stand.xz, stand.y - 1, false));
                        continue;
                    }

                    // A doline's centre is its shaft: arrive on the ground beside the bowl.
                    int2 at = shape == (byte)FeatureShape.Doline ? f.Centre + new int2(f.ShapeRadius + 2, 0) : f.Centre;
                    BiomeLocator.Top(graph, cfg.Layout, cfg.Seed, at, out int top, out bool wet, cfg.WaterLevel);
                    // A volcano's centre is its crater: arrive over the crest, not inside the unfeatured ground's cone.
                    if (shape == (byte)FeatureShape.Volcano)
                        top = Math.Max(top, (int)Math.Ceiling(f.IsMember ? top + f.Top : f.Top) + 1);
                    // A plug's centre is its tower: arrive on top of it.
                    else if (shape == (byte)FeatureShape.Plug && !float.IsNaN(f.Top))
                        top = Math.Max(top, (int)Math.Ceiling(f.Top) + 1);
                    // An island's centre is its summit: arrive above it (above the water over a guyot).
                    else if (IslandShapes.IsIsland(shape) && !float.IsNaN(f.Top))
                        top = Math.Max(top, (int)Math.Ceiling(f.Top) + 1);
                    // A vent field lies on the deep sea's floor: arrive in the water over its back, not on the waves.
                    else if (shape == (byte)FeatureShape.Vent){
                        top = Math.Max(top, (int)Math.Ceiling(f.Top) + 6);
                        wet = false;
                    }

                    places.Add(new LocatedColumn(at, top, wet));
                }
            }
            else if (GeologyNames.TryParseProvince(target, out Province province) && GeologySlots.Of(graph).IsCreated){
                if (!BiomeLocator.FindProvince(graph, cfg.Layout, cfg.Seed, start, province, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No {GeologyNames.Provinces[(int)province]} land within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }
            else{
                int biome = Array.FindIndex(_biomeNames, n => string.Equals(n, target, StringComparison.OrdinalIgnoreCase));
                if (biome < 0 || biome > byte.MaxValue){
                    error = $"Unknown biome '{target}'.";
                    return false;
                }

                if (!BiomeLocator.FindBiome(graph, cfg.Layout, cfg.Seed, start, (byte)biome, out _, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No {_biomeNames[biome]} within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }

            foreach (LocatedColumn place in places){
                int y = place.Top + 1;
                if (place.Wet) y = Math.Max(y, cfg.WaterLevel + 1);
                into.Add(new Vector3Int(place.At.x, Math.Clamp(y, 0, ChunkHeight - 1), place.At.y));
            }

            error = null;
            return true;
        }

        /// <summary>
        ///     Architecture and blend methods of the generation config in use; false while the world is not
        ///     running.
        /// </summary>
        public bool TryGetGenerationMethods(out GenArchitecture architecture, out BlendMethod material,
            out BlendMethod height){
            architecture = default;
            material = height = default;
            if (_isShuttingDown || _chunkScheduler == null || !_chunkScheduler.WorldGen.IsCreated) return false;
            WorldGenConfig cfg = _chunkScheduler.WorldGen;
            architecture = cfg.Architecture;
            material = cfg.MaterialMethod;
            height = cfg.HeightMethod;
            return true;
        }

        /// <summary>Loaded chunks and job queue lengths; zero while the world is not running.</summary>
        public WorldStats Stats{
            get{
                if (_isShuttingDown || _scheduler == null || ChunkManager == null) return default;
                return new WorldStats{
                    LoadedChunks = ChunkManager.ChunkCount(),
                    DataQueue = _scheduler.DataQueueCount,
                    LightQueue = _scheduler.LightQueueCount,
                    MeshQueue = _scheduler.MeshQueueCount,
                    BakeQueue = _scheduler.BakeQueueCount
                };
            }
        }

        /// <summary>
        ///     The partition coordinates of the current focus position.
        /// </summary>
        public PriorityUtil.Focus Focus{ get; private set; }

        /// <summary>
        ///     Gets the chunk manager that stores and accesses chunk data.
        /// </summary>
        internal ChunkManager ChunkManager{ get; private set; }

        /// <summary>The scheduler of the pipeline, the pool and the focus transform, for measurements of the pipeline.</summary>
        internal VoxelEngineScheduler Scheduler => _scheduler;

        internal ChunkPool Pool => _chunkPool;
        internal Transform FocusTransform => focus;

        public VoxelEngineSettings Settings => settings;

        #endregion

        #region Unity

        /// <summary>
        ///     Initializes the singleton, configures engine settings via the provider
        ///     and constructs all core engine components.
        /// </summary>
        protected override void Awake(){
            base.Awake();
            if (Instance != this) return; // a duplicate; base.Awake destroys it

            VoxelEngineProvider.Initialize(new VoxelEngineProvider(), provider => provider.Settings = settings);

            int requested = AutomatedRun.Active ? 0 : RequestedDrawDistance;
            settings.Chunk.DrawDistanceOverride =
                requested >= MinDrawDistance && requested <= MaxDrawDistance && requested != settings.Chunk.DrawDistance
                    ? requested
                    : 0;
            JobWorkers.LeaveFree(settings.Scheduler.freeWorkerThreads);
            ConstructEngineComponents();

            Focus = UnsetFocus;
        }

        private void OnEnable(){
            if (_focusUpdateRoutine != null) StopCoroutine(_focusUpdateRoutine);
            _focusUpdateRoutine = StartCoroutine(FocusUpdateRoutine());
        }

        private void OnDisable(){
            if (_focusUpdateRoutine != null) StopCoroutine(_focusUpdateRoutine);
            _focusUpdateRoutine = null;
        }

        /// <summary>
        ///     Initializes focus state once all objects are created.
        /// </summary>
        private void Start(){
            _isFocused = focus && _scheduler != null;
            TryFocusUpdate();
        }

        private void Update(){
            _scheduler?.ScheduleUpdate(Focus);
        }

        /// <summary>
        ///     Cleans up engine components and disposes schedulers on destruction.
        /// </summary>
        protected override void OnDestroy(){
            _isShuttingDown = true;
            if (Instance == this){ // a duplicate changed nothing
                if (settings) settings.Chunk.DrawDistanceOverride = 0; // the asset object outlives the world
                JobWorkers.PutBack();
            }

            DisposePool();
            base.OnDestroy();
            _scheduler?.Dispose();
            DisposeChunkManager();
        }

        /// <summary>Unsubscribes from and disposes the pool (not its chunk objects).</summary>
        private void DisposePool(){
            if (_chunkPool == null) return;
            _chunkPool.OnChunkEvicted -= HandleChunkEvicted;
            _chunkPool.OnPartitionEvicted -= HandlePartitionEvicted;
            _chunkPool.Dispose();
        }

        private void DisposeChunkManager(){
            if (ChunkManager == null) return;
            ChunkManager.OnChunkChange -= RaiseChunkChanged;
            ChunkManager.OnChunkUnloaded -= HandleChunkUnloaded;
            ChunkManager.Dispose();
        }

        private IEnumerator FocusUpdateRoutine(){
            while (true){
                yield return new WaitForSeconds(.5f);
                TryFocusUpdate();
            }
        }

        #endregion
    }
}
