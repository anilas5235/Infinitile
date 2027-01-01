using System;
using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Jobs.Light;
using Engine.Scripts.Jobs.Meshing;
using Engine.Scripts.Render;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.World.Saves;
using Engine.Scripts.WorldGen;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.World{
    /// <summary>
    ///     Top-level world controller that wires together chunk generation, light and meshing
    ///     and exposes a simple API for querying and modifying voxels around a focus transform.
    /// </summary>
    [DefaultExecutionOrder(-101)]
    public class VoxelWorld : Singleton<VoxelWorld>{
        [SerializeField] private Transform focus;

        [SerializeField] private VoxelEngineSettings settings;

        private PartitionBuilder _partitionBuilder;
        private ChunkPool _chunkPool;
        private ChunkScheduler _chunkScheduler;
        private LightScheduler _lightScheduler;

        private Coroutine _focusUpdateRoutine;

        private bool _isFocused;
        private bool _isShuttingDown;

        private string[] _biomeNames = Array.Empty<string>(); // of the config the chunk jobs use
        private BiomeTintPalette _biomeTintPalette = BiomeTintPalette.FromBiomes(null, 0); // same order, tint map
        private Color[] _biomeWaterFogColors = Array.Empty<Color>(); // same order, for the underwater fog
        private Vector4[] _biomeAirFogs = Array.Empty<Vector4>(); // same order: the air fog, linear colour and density

        private VoxelEngineScheduler _scheduler;
        private KeptChunks _kept; // the edited chunks and those round them; it outlives the chunk store and the schedulers

        internal event Action<Chunk> ChunkChanged;
        internal event Action<Chunk> ChunkDataReady;

        /// <summary>A chunk's light was computed or changed (the renderer uploads it).</summary>
        internal event Action<Chunk> ChunkLightChanged;
        internal event Action<int2> ChunkEvicted;

        /// <summary>An edit of any kind changed voxels of the chunk (<see cref="Engine.Scripts.World.ChunkManager.ChunkEdited" />).</summary>
        internal event Action<Chunk> ChunkEdited;

        /// <summary>
        ///     A loaded chunk leaves memory, and its voxels can be copied for the last time: it is unloaded, the world is built
        ///     again, or the game ends (<see cref="Engine.Scripts.World.ChunkManager.ChunkLeaving" />). True when the chunk is given up after too many
        ///     failures (<see cref="ChunkScheduler.GaveUp" />). What failed is its upload or its light: its voxels are whole, with
        ///     every edit. A chunk whose job gives nothing is never loaded, so it never comes here. When the scene ends, the
        ///     registries and <see cref="Singleton{T}.Instance" /> are still there, but other objects of the scene may be gone.
        /// </summary>
        internal event Action<Chunk, bool> ChunkLeaving;
        internal event Action<int3> PartitionEvicted;
        internal event Action<HashSet<int3>> PartitionBuildRequested;

        /// <summary>
        ///     The world was torn down for another draw distance and is about to be built again: the old chunks are
        ///     evicted (with their events), the new ones are not loaded yet. The renderer sizes its stores again here.
        /// </summary>
        internal event Action DrawDistanceRebuilding;

        /// <summary>The world was torn down for new settings (<see cref="Regenerate" />): the old chunks are evicted.</summary>
        internal event Action Regenerating;

        /// <summary>
        ///     The world was built again with the draw distance passed (the old one when the new one failed); loading
        ///     restarts around the focus.
        /// </summary>
        public event Action<int> DrawDistanceChanged;

        /// <summary>
        ///     Every edit was dropped while the world is built again: it got another seed or generator, or the caller of
        ///     <see cref="Regenerate" /> asked for it.
        /// </summary>
        public event Action EditsDropped;

        private void DropEdits(){
            _kept.Clear();
            EditsDropped?.Invoke();
        }

        internal void RaiseChunkChanged(Chunk chunk){
            ChunkChanged?.Invoke(chunk);
        }

        internal void RaiseChunkDataReady(Chunk chunk){
            ChunkDataReady?.Invoke(chunk);
        }

        internal void RaiseChunkLightChanged(Chunk chunk){
            try{
                ChunkLightChanged?.Invoke(chunk);
            }
            catch (Exception e){
                // The light step may run inside the unload of another chunk, so nothing is unloaded here
                _lostLights.Add((chunk.Position, e.ToString()));
                return;
            }

            _chunkScheduler?.Worked(chunk.Position);
        }

        private readonly List<(int2 chunk, string why)> _lostLights = new(); // chunks whose light did not reach the renderer

        /// <summary>
        ///     A chunk whose light could not be handed on is made anew like one whose voxels could not: nobody would send that
        ///     light again, and nothing around it could be drawn. An edited one comes back with its edits.
        /// </summary>
        private void RemakeChunksWithLostLight(){
            // By index: an unload may finish the running light step, and that may add more
            for (int i = 0; i < _lostLights.Count; i++){
                (int2 chunk, string why) = _lostLights[i];
                if (!ChunkManager.IsChunkLoaded(chunk)) continue;
                _chunkScheduler.Failed(chunk, why);
                ChunkManager.UnloadChunk(chunk);
            }

            _lostLights.Clear();
        }

        internal void RaiseChunkEvicted(int2 chunkPos){
            ChunkEvicted?.Invoke(chunkPos);
        }

        private void RaiseChunkEdited(Chunk chunk){
            _kept.Edited(chunk.Position);
            ChunkEdited?.Invoke(chunk);
        }

        private void RaiseChunkLeaving(Chunk chunk){
            ChunkLeaving?.Invoke(chunk, _chunkScheduler != null && _chunkScheduler.GaveUp(chunk.Position));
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
        ///     <see cref="PartitionBuilder.RendererBehind" />.
        /// </summary>
        internal int PendingPartitionBuilds{ get; set; }

        /// <summary>What computes the noise graph (<see cref="ChunkScheduler.NoiseSource" />).</summary>
        internal string NoiseSource => _chunkScheduler?.NoiseSource;

        /// <summary>
        ///     The world around the focus is built: the world has taken the focus transform's current partition, every
        ///     stage (data, light, mesh) sleeps and no partition waits for the renderer. Builds the renderer
        ///     has already started (read-back, copy) are not counted; a caller that needs them done waits a few quiet
        ///     frames more. False while the world is not running.
        /// </summary>
        public bool PipelineIdle => FocusTaken && _scheduler.Idle && PendingPartitionBuilds == 0;

        /// <summary>
        ///     The world has taken the focus transform's current partition and the stages have been told. False between
        ///     a move and the next focus check, while the stages may still sleep around the old place.
        /// </summary>
        internal bool FocusTaken => _isFocused && _scheduler != null && !_scheduler.FocusPending &&
                                    Focus.Pos.Equals(WorldToPartitionPos(focus.position.Int3()));

        /// <summary>
        ///     Gets the voxel ID at the given world voxel position.
        /// </summary>
        /// <param name="position">World voxel position.</param>
        /// <returns>Voxel ID at the given position.</returns>
        public ushort GetVoxel(int3 position){
            return ChunkManager?.GetVoxel(position) ?? 0;
        }

        /// <summary>
        ///     Sets the voxel ID at a given world voxel position and optionally triggers a remesh.
        /// </summary>
        /// <param name="voxelId">Voxel ID to set.</param>
        /// <param name="position">World voxel position.</param>
        /// <param name="remesh">If true, the affected chunks will be re-meshed.</param>
        /// <returns><c>true</c> if the voxel could be set; otherwise, <c>false</c>.</returns>
        public bool SetVoxel(ushort voxelId, Vector3Int position, bool remesh = true){
            return ChunkManager != null && ChunkManager.SetVoxel(voxelId, position.Int3(), remesh);
        }

        /// <summary>
        ///     The voxel at a world voxel position; false when its chunk is not loaded or Y is outside the world.
        /// </summary>
        public bool TryGetVoxel(int3 position, out ushort voxelId){
            voxelId = 0;
            return ChunkManager != null && ChunkManager.TryGetVoxel(position, out voxelId);
        }

        /// <summary>
        ///     Which corners of the leaf block at <paramref name="cell" /> stand still in the wind, a bit each at x + 2y + 4z; all
        ///     eight (0xFF) for any other voxel.
        /// </summary>
        public uint StillCorners(int3 cell){
            return ChunkManager?.StillCorners(cell) ?? 0xFFu;
        }

        /// <summary>
        ///     Sets many voxels at once (e.g. a console fill): a few are one light edit per chunk, more
        ///     leave the light to the light job (see <c>ChunkManager.SetVoxels</c>). Cells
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
            return ChunkManager != null && ChunkManager.IsChunkLoaded(VoxelConstants.WorldToChunkPos(position));
        }

        /// <summary>
        ///     True once the partition at <paramref name="pos" /> is claimed: its picture is requested in the same frame or a few
        ///     later, so a player set down there does not stand on ground nobody draws.
        /// </summary>
        /// <param name="pos">Partition position.</param>
        public bool IsBuilt(int3 pos){
            return _chunkPool != null && _chunkPool.IsPartitionActive(pos);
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
        ///     Whether the chunk at <paramref name="position" /> failed too often and is not there. A body in it stands still, as it
        ///     moves only through loaded voxels.
        /// </summary>
        public bool IsLeftOut(int3 position){
            return _chunkScheduler != null && _chunkScheduler.GaveUp(WorldToChunkPos(position)) && !IsChunkLoaded(position);
        }

        /// <summary>
        ///     Whether the ground at <paramref name="position" /> will not come: the generation of its chunk, or of one up to
        ///     two away, failed too often. A chunk is lit once the eight around it are loaded, and meshed once those are lit.
        /// </summary>
        public bool CouldNotLoad(int3 position){
            if (_chunkScheduler == null) return false;
            int2 chunk = WorldToChunkPos(position);
            for (int x = -2; x <= 2; x++)
            for (int z = -2; z <= 2; z++)
                if (_chunkScheduler.GaveUp(chunk + new int2(x, z)))
                    return true;

            return false;
        }

        /// <summary>
        ///     Constructs all engine components (chunk manager, pool and schedulers)
        ///     via the <see cref="VoxelEngineProvider" />.
        /// </summary>
        private void ConstructEngineComponents(){
            WorldDescription description = Describe();
            if (_kept != null && OtherWorld(description)) DropEdits(); // the asset's seed changed before a new draw distance
            Description = description;
            _kept ??= new KeptChunks(DataImporter.Instance.VoxelRegistry, _startedAs?.Saved);
            StampChunks();
            ChunkManager = VoxelEngineProvider.Current.ChunkManager();
            ChunkManager.Plants = DataImporter.Instance.VoxelRegistry.Plants;
            ChunkManager.IsLeaves = DataImporter.Instance.VoxelRegistry.IsLeaves;
            ChunkManager.Kept = _kept;
            _kept.Loaded = ChunkManager;
            ChunkManager.OnChunkChange += RaiseChunkChanged;
            ChunkManager.OnChunkUnloaded += HandleChunkUnloaded;
            ChunkManager.ChunkEdited += RaiseChunkEdited;
            ChunkManager.ChunkLeaving += RaiseChunkLeaving;

            _chunkPool = VoxelEngineProvider.Current.ChunkPool();
            _chunkPool.OnChunkEvicted += HandleChunkEvicted;
            _chunkPool.OnPartitionEvicted += HandlePartitionEvicted;

            ConstructSchedulers(VoxelEngineProvider.Current.ChunkDataScheduler(
                ChunkManager,
                DataImporter.Instance.CreateConfig(),
                this,
                Description
            ));
            RememberBiomeNames(Description.Settings);
        }

        /// <summary>Tells the saved chunks what generates them from now on; the hash takes some milliseconds, so only when it is needed.</summary>
        private void StampChunks(){
            if (_kept.HasStore) _kept.SetStamp(ChunkStamp.Of(WorldGenerators.DensityVersion, Description.Settings.SettingsHash()));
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

            _kept.SetBiomes(_biomeNames);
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

        /// <summary>Where the world loads around, the player; false without one.</summary>
        internal bool TryGetFocus(out Vector3 position){
            position = focus ? focus.position : default;
            return focus;
        }

        /// <summary>
        ///     The rock of the deep sea's chimneys and the water of the seas in the generation config in use; 0 without
        ///     chimneys.
        /// </summary>
        internal (ushort rock, ushort water) ChimneyVoxels{
            get{
                if (_isShuttingDown || _chunkScheduler == null || !_chunkScheduler.WorldGen.IsCreated) return default;
                WorldGenConfig cfg = _chunkScheduler.WorldGen;
                return (cfg.VentDress.Chimney, cfg.WaterVoxel);
            }
        }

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
            _chunkScheduler.Kept = _kept;

            _partitionBuilder = VoxelEngineProvider.Current.PartitionBuilder(ChunkManager, _chunkPool, this);

            _lightScheduler = VoxelEngineProvider.Current.LightScheduler(
                ChunkManager,
                DataImporter.Instance.VoxelRegistry,
                this
            );

            _scheduler = VoxelEngineProvider.Current.VoxelEngineScheduler(
                _partitionBuilder,
                _chunkScheduler,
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
        ///     The scene ends, and what the world works with goes: waits for the running generation and light jobs, and shows
        ///     every loaded chunk for the last time (<see cref="ChunkLeaving" />), after <see cref="Ending" />. The world calls it when it is destroyed, and
        ///     the <see cref="DataImporter" /> before it releases the registries; the order of the two is not defined.
        /// </summary>
        internal void PrepareEnd(){
            _scheduler?.WaitForJobs();
            Action ending = Ending;
            Ending = null; // once, whoever comes first
            try{
                ending?.Invoke();
            }
            catch (Exception e){
                VoxelEngineLogger.Error<VoxelWorld>($"The last save before the world ends failed: {e}");
            }

            ChunkManager?.LeaveAll();
        }

        /// <summary>A focus no real position equals, so the next focus update always reaches the schedulers.</summary>
        private static PriorityUtil.Focus UnsetFocus => new(new int3(1, 1, 1) * int.MinValue, new float3(0, 0, 1));

        private void TryFocusUpdate(){
            using StageMarker.Scope _ = VoxelProfilerMarkers.FocusCheck.Auto();
            if (!_isFocused || _scheduler == null) return;
            PriorityUtil.Focus newFocus = new(VoxelConstants.WorldToPartitionPos(focus.position.Int3()),
                focus.forward.Float3());

            if (newFocus.Equals(Focus)) return;
            Focus = newFocus;
            _scheduler.RequestFocusUpdate(Focus);
        }

        #region API

        /// <summary>
        ///     Regenerates the world with <paramref name="worldGen" /> (null = the settings it was started with),
        ///     with the seed and the generator it was started with (a world of the asset reads the asset's seed anew), e.g. to compare configurations at the same spot. Running jobs are completed, every loaded
        ///     chunk is evicted through the normal events (the renderer releases its buffers)
        ///     and the schedulers are rebuilt; loading restarts around the focus. The settings are copied into the
        ///     generation config, so the caller keeps ownership of <paramref name="worldGen" /> and may destroy it
        ///     afterwards. Edited chunks and those round them (<see cref="KeptChunks" />) come back as they were, also with other
        ///     settings; with another seed they would stand in another world, so they go. Throws like
        ///     <see cref="WorldGenSettings.ToConfig" /> before anything is torn down.
        /// </summary>
        /// <param name="worldGen">The settings, null for those the world was started with.</param>
        /// <param name="keepEdits">False drops every edit: the whole world comes from the generator.</param>
        public void Regenerate(WorldGenSettings worldGen = null, bool keepEdits = true){
            if (_isShuttingDown) return;

            // Built first, so invalid settings throw while the running world is still intact.
            WorldDescription description = Describe(worldGen);
            ChunkScheduler chunkScheduler = VoxelEngineProvider.Current.ChunkDataScheduler(
                ChunkManager,
                DataImporter.Instance.CreateConfig(),
                this,
                description
            );

            _scheduler.CompleteRunning();
            _scheduler.Dispose(); // unsubscribes the job-completion listeners and releases the old config
            if (!keepEdits || OtherWorld(description)) DropEdits();
            _chunkPool.ReclaimAll(); // active chunks with their data, with the eviction events
            ChunkManager.UnloadAll(); // the load ring outside the draw distance
            Regenerating?.Invoke();
            _kept.WaitsForLoading = true;

            Description = description;
            StampChunks();
            ConstructSchedulers(chunkScheduler);
            RememberBiomeNames(description.Settings);
            Focus = UnsetFocus;
            TryFocusUpdate();
        }

        /// <summary>Whether edits of the running world would stand in the wrong place in <paramref name="next" />.</summary>
        private bool OtherWorld(WorldDescription next){
            return next.Seed != Description.Seed || next.Generator != Description.Generator;
        }

        /// <summary>
        ///     The world to start instead of the one of the settings asset, e.g. a saved one; null for the asset's. Read when a
        ///     world starts, so set it before the game scene loads; that world keeps it through <see cref="Regenerate" /> and
        ///     <see cref="ChangeDrawDistance" />, so settings of its own must live as long as the world. It stays set for the next
        ///     start: whoever wants the asset's world sets it back to null. It counts in a measuring run too, so none may be set there.
        /// </summary>
        public static WorldDescription RequestedWorld{ get; set; }

        private WorldDescription _startedAs; // the request this world was started with; null: the settings asset's world

        /// <summary>
        ///     What the running world is generated from; the settings asset may hold another seed. Settings passed to
        ///     <see cref="Regenerate" /> may be destroyed by now, as their owner may do so after the call.
        /// </summary>
        public WorldDescription Description{ get; private set; }

        /// <summary>
        ///     The world as it was started, with <paramref name="worldGen" /> in place of its settings when there is one. Without a
        ///     request the settings asset is read anew each time.
        /// </summary>
        private WorldDescription Describe(WorldGenSettings worldGen = null){
            if (!worldGen && _startedAs?.Settings is{ } own){
                if (!own) throw new InvalidOperationException("The settings this world was started with are gone.");
                worldGen = own;
            }

            if (!worldGen) worldGen = settings.WorldGen;
            return _startedAs == null
                ? new WorldDescription(settings.Seed, settings: worldGen)
                : new WorldDescription(_startedAs.Seed, _startedAs.Generator, worldGen);
        }

        /// <summary>Smallest draw distance <see cref="ChangeDrawDistance" /> accepts.</summary>
        public const int MinDrawDistance = 1;

        /// <summary>Largest draw distance <see cref="ChangeDrawDistance" /> accepts.</summary>
        public const int MaxDrawDistance = 32;

        /// <summary>
        ///     Draw distance a world is built with instead of the settings asset's, e.g. the player's saved choice;
        ///     0 for the asset's. Read when a world is built, so set it before the game scene loads. Ignored while
        ///     <see cref="AutomatedRun.Active" />, and lowered to what the graphics card can hold.
        ///     <see cref="ChangeDrawDistance" /> sets it as well, so a world built later (a reloaded scene) keeps the distance.
        /// </summary>
        public static int RequestedDrawDistance{ get; set; }

        /// <summary>The draw distance the running world is built with (chunks in each direction).</summary>
        public int DrawDistance => settings.Chunk.ActiveDrawDistance;

        /// <summary>The draw distance of a world nobody chose one for: the settings asset's, or what the graphics card can hold.</summary>
        public int ShippedDrawDistance => LargestDrawDistance(settings.Chunk.DrawDistance);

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
        ///     anew: the chunk store, the chunk and partition pool, the schedulers and the
        ///     renderer's stores (<see cref="DrawDistanceRebuilding" />). Loading restarts around the focus, so the
        ///     ground under the player is missing for a moment; edits stay (<see cref="KeptChunks" />), and the rest is
        ///     generated as it was started again (not with settings passed to <see cref="Regenerate" />).
        ///     The settings asset is not written: the distance is held as an override until the world is destroyed.
        ///     When the graphics card cannot hold the distance (<see cref="CanDrawAt" />), the running world is left alone; when
        ///     the building fails for another reason, the world is built again at the old distance; when that fails too, there
        ///     is no world any more (<see cref="WorldFailure" />).
        /// </summary>
        /// <param name="drawDistance">
        ///     Chunks in each direction, <see cref="MinDrawDistance" /> to <see cref="MaxDrawDistance" />.
        /// </param>
        /// <returns>
        ///     False when the world does not have the new distance now: it had it already, the graphics card cannot hold it,
        ///     the building failed, or the world is shutting down.
        /// </returns>
        public bool ChangeDrawDistance(int drawDistance){
            if (drawDistance < MinDrawDistance || drawDistance > MaxDrawDistance)
                throw new ArgumentOutOfRangeException(nameof(drawDistance), drawDistance,
                    $"the draw distance must be {MinDrawDistance} to {MaxDrawDistance}");
            if (_isShuttingDown || _scheduler == null || !CanDrawAt(drawDistance)) return false;
            int previous = DrawDistance;
            if (drawDistance == previous){
                RequestedDrawDistance = drawDistance;
                return false;
            }

            bool changed = true;
            try{
                _scheduler.CompleteRunning();
                TearDown();
                BuildAt(drawDistance);
            }
            catch (Exception e){
                VoxelEngineLogger.Error<VoxelWorld>(
                    $"The world could not be built at draw distance {drawDistance}, it is built at {previous} again: {e}");
                changed = false;
                try{
                    TearDown(); // what was made before the error, or is left of the old world
                    BuildAt(previous);
                }
                catch (Exception again){
                    WorldFailure.Report<VoxelWorld>(again);
                    gameObject.SetActive(false);
                    try{
                        TearDown(); // last, as it may be what fails
                    }
                    catch (Exception left){
                        VoxelEngineLogger.Error<VoxelWorld>($"A part of the old world could not be released: {left}");
                    }

                    return false;
                }
            }

            if (changed) RequestedDrawDistance = drawDistance;
            DrawDistanceChanged?.Invoke(DrawDistance);
            return changed;
        }

        /// <summary>Whether the graphics card can hold a world with this draw distance.</summary>
        public static bool CanDrawAt(int drawDistance){
            return VoxelWorldRenderer.FitsGraphicsCard(drawDistance);
        }

        /// <summary>The largest draw distance up to <paramref name="wanted" /> that the graphics card can hold.</summary>
        internal static int LargestDrawDistance(int wanted){
            int distance = wanted;
            while (distance > MinDrawDistance && !CanDrawAt(distance)) distance--;
            return distance;
        }

        /// <summary>
        ///     Releases the schedulers, the pool and the chunk store, with the eviction events: the renderer releases its lists
        ///     and pages. No job may run any more. Nothing stays behind, so no later frame works with released parts.
        /// </summary>
        private void TearDown(){
            if (_scheduler != null) _scheduler.Dispose(); // with the two below
            else{
                _chunkScheduler?.Dispose();
                _lightScheduler?.Dispose();
            }

            _scheduler = null;
            _chunkScheduler = null;
            _lightScheduler = null;
            _lostLights.Clear();
            _chunkPool?.ReclaimAll();
            ChunkManager?.UnloadAll();
            DisposePool();
            _chunkPool = null;
            DisposeChunkManager();
            ChunkManager = null;
            if (_kept != null) _kept.Loaded = null;
        }

        /// <summary>Builds everything that is sized from the draw distance, after <see cref="TearDown" />.</summary>
        private void BuildAt(int drawDistance){
            settings.Chunk.DrawDistanceOverride = drawDistance == settings.Chunk.DrawDistance ? 0 : drawDistance;
            DrawDistanceRebuilding?.Invoke();
            ConstructEngineComponents();
            _kept.WaitsForLoading = true;
            Focus = UnsetFocus;
            TryFocusUpdate();
        }

        /// <summary>
        ///     Samples column (<paramref name="x" />, <paramref name="z" />) with the generation config the chunks are
        ///     built from (after <see cref="Regenerate" /> the new one). In a loaded chunk the biomes and the height are the
        ///     chunk's own, with its islands, volcanoes and edits (DEC-1242). False while the world is not running.
        /// </summary>
        public bool TrySampleColumn(int x, int z, out ColumnInfo info){
            info = default;
            if (_isShuttingDown || _chunkScheduler == null) return false;
            WorldGenConfig cfg = _chunkScheduler.WorldGen;
            if (!cfg.IsCreated || !TrySampleGraph(x, z, cfg, out info)) return false;
            ReadLoadedColumn(x, z, cfg.IceVoxel, ref info);
            return true;
        }

        private CompiledNoiseGraph _sampledGraph;
        private int2 _sampledColumn;
        private ColumnInfo _sampled;

        /// <summary>
        ///     The noise graph's column from <see cref="BiomeColumnSampler" />, cached. The surface has the column's own
        ///     biome; the blend's pick is not sampled.
        /// </summary>
        private bool TrySampleGraph(int x, int z, in WorldGenConfig cfg, out ColumnInfo info){
            info = default;
            CompiledNoiseGraph graph = _chunkScheduler.Graph;
            if (graph == null || !cfg.Layout.HasBoxes) return false;
            int2 column = new(x, z);
            if (ReferenceEquals(graph, _sampledGraph) && column.Equals(_sampledColumn)){
                info = _sampled;
                return true;
            }

            using BiomeColumns c = BiomeColumnSampler.Sample(graph, cfg.Layout, cfg.Seed, new[]{ new float2(x, z) }, true, true, cfg.WaterLevel);
            info.Biome = info.SurfaceBiome = c.Biome[0] == byte.MaxValue ? -1 : c.Biome[0];
            info.Ground = c.Top[0];
            info.Temperature = c.Climate[0];
            info.Humidity = c.Climate[1];
            info.Continentalness = c.Climate[2];
            info.Erosion = c.Climate[3];
            info.Weirdness = c.Climate[4];
            if (c.Province.IsCreated && c.Province[0] < GeologyNames.Provinces.Length) info.Province = GeologyNames.Provinces[c.Province[0]];
            _sampledGraph = graph;
            _sampledColumn = column;
            _sampled = info;
            return true;
        }

        private Func<ushort, ushort, bool> _isGround;
        private ushort _ice;

        /// <summary>
        ///     Puts what the loaded chunk holds into the noise graph's <paramref name="info" />: the chunk job's biomes, which
        ///     know the islands and volcanoes the graph does not, and the highest ground block. Nothing while no chunk is loaded there.
        /// </summary>
        private void ReadLoadedColumn(int x, int z, ushort ice, ref ColumnInfo info){
            if (ChunkManager == null) return;
            int2 chunkPos = new(FloorDiv(x, ChunkWidth), FloorDiv(z, ChunkDepth));
            if (!ChunkManager.TryGetChunk(chunkPos, out Chunk chunk) || !chunk.VoxelData.HasBiomes) return;
            int2 local = new(x - chunkPos.x * ChunkWidth, z - chunkPos.y * ChunkDepth);
            byte hard = chunk.VoxelData.GetBiome(local.x, local.y), surface = chunk.VoxelData.GetSurfaceBiome(local.x, local.y);
            if (hard != byte.MaxValue) info.Biome = hard;
            if (surface != byte.MaxValue) info.SurfaceBiome = surface;
            _ice = ice;
            int top = chunk.VoxelData.TopOf(local.x, local.y, _isGround ??= IsGround);
            if (top >= 0) info.Ground = top;
        }

        /// <summary>
        ///     A block of the ground: earth or rock that carries plants, so no tree, no plant, no water, no loose stone, and no layer
        ///     of snow. Ice counts as a glacier's, but not on a liquid (<paramref name="below" />), where it is a frozen lake or sea.
        /// </summary>
        private bool IsGround(ushort id, ushort below){
            return DataImporter.Instance && DataImporter.Instance.VoxelRegistry is{ } registry && registry.TryGet(id, out Voxel voxel) &&
                   (id != _ice || VoxelPlacement.LiquidIn(registry, below) == 0) &&
                   voxel.category is VoxelCategory.Terrain or VoxelCategory.Stone && voxel.PlantGround != VoxelPlantGround.None &&
                   voxel.layers <= 1;
        }

        /// <summary>Name of biome <paramref name="index" /> of <see cref="TrySampleColumn" />; null when out of range.</summary>
        public string BiomeName(int index){
            return index >= 0 && index < _biomeNames.Length ? _biomeNames[index] : null;
        }

        /// <summary>What <see cref="TryLocate(string,Vector3,out Vector3Int,out string)" /> finds (<see cref="WorldLocator.Targets" />); empty unless the density generator runs.</summary>
        public IReadOnlyList<string> LocateTargets =>
            _isShuttingDown || _chunkScheduler == null
                ? Array.Empty<string>()
                : WorldLocator.Targets(_chunkScheduler.Graph, _chunkScheduler.WorldGen, _biomeNames);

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

        /// <summary>Up to <paramref name="count" /> places of <paramref name="target" /> round <paramref name="from" />, see <see cref="WorldLocator.TryLocate" />.</summary>
        public bool TryLocate(string target, Vector3 from, int count, List<Vector3Int> into, out string error){
            if (_isShuttingDown || _chunkScheduler == null){
                error = WorldLocator.NoGenerator;
                return false;
            }

            return WorldLocator.TryLocate(_chunkScheduler.Graph, _chunkScheduler.WorldGen, _biomeNames, target, from, count, into, out error);
        }

        /// <summary>
        ///     The dry place a new world of this seed starts at (<see cref="StartPlace" />): the middle of a block's top, where the
        ///     feet go, and the most open way to look from there in degrees. It takes some hundredths of a second. False while the world is not running, and in a world without such a place.
        /// </summary>
        public bool TryFindStart(out Vector3 feet, out float yaw){
            feet = default;
            yaw = 0f;
            if (_isShuttingDown || _chunkScheduler == null || !_chunkScheduler.WorldGen.Layout.HasBoxes) return false;
            StartPlace.Found found = StartPlace.Find(_chunkScheduler.StartSource(DataImporter.Instance.VoxelRegistry));
            feet = new Vector3(found.Feet.x + 0.5f, found.Feet.y, found.Feet.z + 0.5f);
            yaw = found.Yaw;
            return found.Good;
        }

        /// <summary>Loaded chunks and job queue lengths; zero while the world is not running.</summary>
        public WorldStats Stats{
            get{
                if (_isShuttingDown || _scheduler == null || ChunkManager == null) return default;
                return new WorldStats{
                    LoadedChunks = ChunkManager.ChunkCount(),
                    DataQueue = _scheduler.DataQueueCount,
                    LightQueue = _scheduler.LightQueueCount,
                    MeshQueue = _scheduler.MeshQueueCount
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
        internal KeptChunks Kept => _kept;

        /// <summary>
        ///     When the changed chunks took too much memory last and the edits of some were given up
        ///     (<see cref="KeptChunks.MaxBytes" />), in <see cref="Time.unscaledTime" />; negative infinity when that never happened.
        /// </summary>
        public float EditsLostAt => _kept?.LostAt ?? float.NegativeInfinity;

        // ── The saved world ──────────────────────────────────────────────────
        // The world knows what has to be written and does it; when, the game decides

        /// <summary>The world ends, and everything of it can be saved for the last time; its chunks are still there.</summary>
        public event Action Ending;

        /// <summary>
        ///     Begins to write the changed chunks to the disk (<see cref="WorldDescription.Saved" />); <see cref="UpdateSaving" /> carries
        ///     it on. Nothing in a world that is not saved, or while a save runs.
        /// </summary>
        /// <param name="everything">False: only those that left memory.</param>
        public void SaveEdits(bool everything){
            _kept?.StartSave(everything);
        }

        /// <summary>One step of the running save, at most one chunk copied; once a frame, also when the world has failed.</summary>
        public void UpdateSaving(){
            _kept?.StepSave();
        }

        /// <summary>Writes every changed chunk and waits for it. False when that did not work (<see cref="EditsProblem" />); they stay in memory.</summary>
        public bool SaveEditsNow(){
            return _kept == null || _kept.SaveNow();
        }

        /// <summary>Names of voxels the saved world had and this version does not have (<see cref="KeptChunks.MissingVoxels" />).</summary>
        public IReadOnlyList<string> MissingVoxels => _kept?.MissingVoxels ?? Array.Empty<string>();

        /// <summary>Whether there is something for <see cref="SaveEditsNow" /> to write. Looks at every kept chunk: not for every frame.</summary>
        public bool HasUnsavedEdits(){
            return _kept != null && _kept.HasUnsaved();
        }

        public bool SavingEdits => _kept is{ Saving: true };

        /// <summary>Changed chunks left memory some time ago or take much of it: a save of those is due.</summary>
        public bool EditsWait => _kept is{ CopiesWait: true };

        /// <summary>Why what was built is not all on the disk since the last save; null when it is.</summary>
        public string EditsProblem => _kept?.Problem;

        /// <summary>When saved chunks turned out damaged last, in <see cref="Time.unscaledTime" />; negative infinity when that never happened.</summary>
        public float SavedDamageAt => _kept?.DamagedAt ?? float.NegativeInfinity;

        /// <summary>Whether what was damaged then is gone, or an older state of it is there.</summary>
        public bool SavedDamageLost => _kept is{ DamageLost: true };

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

            Focus = UnsetFocus;
            try{
                StartWorld();
            }
            catch (Exception e){
                WorldFailure.Report<VoxelWorld>(e);
                TearDown();
            }
        }

        private void StartWorld(){
            VoxelEngineProvider.Initialize(new VoxelEngineProvider(), provider => provider.Settings = settings);

            _startedAs = RequestedWorld;
            if (_startedAs?.Refusal is{ } refusal) throw new InvalidOperationException(refusal);
            int requested = AutomatedRun.Active ? 0 : RequestedDrawDistance;
            int wanted = requested >= MinDrawDistance && requested <= MaxDrawDistance ? requested : settings.Chunk.DrawDistance;
            int distance = LargestDrawDistance(wanted);
            if (distance != wanted)
                VoxelEngineLogger.Warn<VoxelWorld>(
                    $"The graphics card cannot hold draw distance {wanted}; the world is built at {distance}.");
            settings.Chunk.DrawDistanceOverride = distance == settings.Chunk.DrawDistance ? 0 : distance;
            JobWorkers.LeaveFree(settings.Scheduler.freeWorkerThreads);
            ConstructEngineComponents();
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
            if (_scheduler == null) return;
            if (_lostLights.Count > 0) RemakeChunksWithLostLight();
            _scheduler.ScheduleUpdate(Focus);
            if (_kept.WaitsForLoading && PipelineIdle) _kept.WaitsForLoading = false;
            _kept.Update(); // after the evictions of this frame, so that their packing starts at once
            if (_kept.TakeNewer()) WorldFailure.Report<VoxelWorld>(new NewerFormatException(RegionFile.Newer));
        }

        /// <summary>
        ///     Cleans up engine components and disposes schedulers on destruction.
        /// </summary>
        protected override void OnDestroy(){
            _isShuttingDown = true;
            PrepareEnd(); // while Instance and the registries are there
            if (Instance == this){ // a duplicate changed nothing
                if (settings) settings.Chunk.DrawDistanceOverride = 0; // the asset object outlives the world
                JobWorkers.PutBack();
            }

            DisposePool();
            base.OnDestroy();
            _scheduler?.Dispose();
            DisposeChunkManager();
            _kept?.Dispose(); // after the jobs that read it
            _kept = null;
        }

        /// <summary>Unsubscribes from and disposes the pool.</summary>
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
            ChunkManager.ChunkEdited -= RaiseChunkEdited;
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
