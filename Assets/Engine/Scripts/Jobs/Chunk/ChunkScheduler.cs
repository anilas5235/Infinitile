using System;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.World;
using Engine.Scripts.World.Saves;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace Engine.Scripts.Jobs.Chunk{
    /// <summary>
    ///     Schedules and manages jobs that generate chunk data, wraps <see cref="DensityChunkJob{TPrograms}" />,
    ///     tracks job lists and result maps, and forwards completed chunks to <see cref="ChunkManager" />.
    /// </summary>
    internal class ChunkScheduler{
        private readonly ChunkManager _chunkManager;
        private readonly GeneratorConfig _config;
        private readonly VoxelWorld _world;

        // The shipped noise graph, compiled once per scheduler, and whether the generated code fits it (else the
        // interpreter runs it)
        private readonly CompiledNoiseGraph _graph;
        private readonly DensityTerrainGraph _terrain;
        private readonly bool _generatedCode;

        /// <summary>
        ///     Indicates whether the scheduler is ready to start a new chunk generation batch.
        /// </summary>
        internal bool IsReady = true;

        private JobHandle _handle;
        private NativeList<int2> _jobs;
        private NativeParallelHashMap<int2, ChunkVoxelData> _results;

        // The chunks of the batch from _firstKept on are made from their copies; their results wait here until the job is over
        private int _firstKept;
        private NativeArray<KeptChunkSource> _sources;
        private NativeArray<ChunkVoxelData> _unpacked;
        private NativeArray<int2> _keptPositions;

        /// <summary>The chunks that are not generated once they have a copy; null: every chunk is generated.</summary>
        internal KeptChunks Kept{ private get; set; }

        // Where a collect the budget cut stands: the next job of the batch to add (and upload), and whether the jobs
        // that read the chunk the store evicts next were completed in an earlier item
        private int _next;
        private bool _evictionReadersDone;

        // BatchAddInOneItem only: the batch's chunks are in the store, the upload continues at _next
        private bool _added;

        /// <summary>
        ///     For measurements only (the comparison with the old collect): true adds the whole batch to
        ///     the chunk store in one item of work, with every eviction it needs, and uploads the chunks one item
        ///     each after it. False (the default) makes every eviction and every add its own item. Change it only
        ///     between two batches.
        /// </summary>
        internal bool BatchAddInOneItem;

        /// <summary>
        ///     Whether a job that reads the given chunk still runs on the worker threads (the light job); set by the
        ///     <see cref="VoxelEngineScheduler" />, null means none. Under a frame budget the collect does not wait
        ///     for such a job before an eviction: it ends the frame's turn and looks again in the next frame.
        /// </summary>
        internal Func<int2, bool> EvictionReadersRunning;

        /// <summary>
        ///     Initializes a new instance of the <see cref="ChunkScheduler" /> class with its own result collection.
        /// </summary>
        /// <param name="settings">Voxel engine settings providing chunk dimensions and load distance.</param>
        /// <param name="chunkManager">Chunk manager that receives finished chunk data.</param>
        /// <param name="config">Generator configuration used by chunk jobs; released with this scheduler, or here when this throws.</param>
        /// <param name="world">Voxel world that raises events when chunk data is ready.</param>
        /// <param name="worldGen">The settings <paramref name="config" /> was built from.</param>
        internal ChunkScheduler(
            VoxelEngineSettings settings,
            ChunkManager chunkManager,
            GeneratorConfig config,
            VoxelWorld world,
            WorldGenSettings worldGen
        ){
            _chunkManager = chunkManager;
            _config = config;
            _world = world;
            try{
                _graph = CompileDensityGraph(out _terrain, out _generatedCode);
                string drift = NoiseCodeWarning(_graph);
                if (drift != null) VoxelEngineLogger.Warn<ChunkScheduler>(drift);
                CheckLayout(worldGen, config.WorldGen, _graph);
                if (config.WorldGen.Caves.Aquifers && !_terrain.Aquifer.IsCreated)
                    UnityEngine.Debug.LogWarning("Aquifers are on, but the noise graph has no aquifer outputs (" +
                                                 string.Join(", ", GraphOutputs.Aquifer) + "): caves get no aquifers and no seal.");
                BindGraph(ref _config.WorldGen, worldGen, _graph, VoxelConfig.DataImporter.Instance != null ? VoxelConfig.DataImporter.Instance.VoxelRegistry : null);
            }
            catch{
                _graph?.Dispose();
                _config.Dispose(); // no scheduler comes out of this that would do it later
                throw;
            }
            _jobs = new NativeList<int2>(Allocator.Domain);
            _results = new NativeParallelHashMap<int2, ChunkVoxelData>(
                settings.Chunk.LoadDistance.SquareSize(),
                Allocator.Domain
            );
        }


        /// <summary>
        ///     Completes the config that <see cref="WorldGenSettings.ToConfig(int, VoxelConfig.Registry.VoxelRegistry, Allocator)" /> built, as the density chunk
        ///     job needs it: binds the feature rows and the strata to <paramref name="graph" /> and compiles the surface
        ///     rules and the plant ground with the ids of <paramref name="registry" />. Throws with every error. The config stays the caller's.
        /// </summary>
        internal static void BindGraph(ref WorldGenConfig config, WorldGenSettings settings, CompiledNoiseGraph graph, VoxelConfig.Registry.VoxelRegistry registry){
            string featureError = Engine.Scripts.WorldGen.Geology.FeatureList.Bind(config.Features, graph);
            if (featureError != null) throw new InvalidOperationException("The feature rows have errors: " + featureError);
            string strataError = Engine.Scripts.WorldGen.Geology.Strata.Bind(config.Strata, graph);
            if (strataError != null) throw new InvalidOperationException("The strata rules have errors: " + strataError);
            if (!config.Layout.HasBoxes || settings == null) return;
            SurfaceRules rules = CompileSurfaceRules(settings, config, graph, registry);
            config.SurfaceRules.Dispose(); // the builder's empty set
            config.SurfaceRules = rules;
            if (config.PlantGround.IsCreated) config.PlantGround.Dispose(); // the builder's empty table
            config.PlantGround = PlantGround(registry, Allocator.Persistent);
        }

        /// <summary>The shipped noise graph with its terrain outputs; throws when it has errors or no terrain.</summary>
        private static CompiledNoiseGraph CompileDensityGraph(out DensityTerrainGraph terrain, out bool generatedCode){
            GraphCompileResult result = ShippedNoiseGraph.Compile();
            if (!result.Succeeded)
                throw new InvalidOperationException("The noise graph has errors: " + string.Join("; ", result.Errors));
            CompiledNoiseGraph graph = result.Graph;
            if (!DensityTerrainGraph.TryCreate(graph, out terrain, out string error)){
                graph.Dispose();
                throw new InvalidOperationException(error);
            }

            generatedCode = GraphEvaluator.HasGeneratedCode(graph);
            return graph;
        }

        /// <summary>
        ///     The checks of WorldGen v2 §6.6 and §12 before the first chunk: the merged biome layout must have no
        ///     validator errors (with ε and the parameter range from the graph), and the blend kernel must fit in the
        ///     biome padding. Throws with every error.
        /// </summary>
        internal static void CheckLayout(WorldGenSettings settings, in WorldGenConfig worldGen, CompiledNoiseGraph graph){
            if (!worldGen.Layout.HasBoxes || settings == null) return;
            string countError = BiomeCountError(settings.Biomes.Count);
            if (countError != null) throw new InvalidOperationException(countError);
            LayoutValidation validation = BiomeLayoutValidator.Validate(BiomeLayout.FromBiomeSet(settings.Biomes), graph);
            if (validation.HasErrors) throw new InvalidOperationException("The biome layout has errors:\n" + validation.ErrorText());
            string blendError = BlendWidthError(worldGen.MaterialMethod, worldGen.MaterialKernel.Reach, settings.MaterialBlendWidth);
            if (blendError != null) throw new InvalidOperationException(blendError);
        }

        /// <summary>
        ///     The shipped surface rules (§7) for the BiomeSet's biomes, with block ids from the voxel registry (none in
        ///     tests without one: named blocks then drop their rules). Throws with every validator error.
        /// </summary>
        private static SurfaceRules CompileSurfaceRules(WorldGenSettings settings, in WorldGenConfig worldGen, CompiledNoiseGraph graph,
            VoxelConfig.Registry.VoxelRegistry registry){
            Func<string, int> blockByName = registry == null ? null :
                name => VoxelConfig.Registry.VoxelNames.TryMake(name, out FixedString32Bytes full) && registry.TryGetId(full, out ushort id) ? id : -1;
            using SurfaceRuleCompileResult result = SurfaceRuleCompiler.CompileShipped(BiomeLayout.FromBiomeSet(settings.Biomes), worldGen.Layout.Defs.ToArray(), graph,
                blockByName, Allocator.Persistent);
            if (!result.Succeeded) throw new InvalidOperationException("The surface rules have errors:\n" + result.ErrorText());
            return result.TakeRules();
        }

        /// <summary>The plant ground per voxel id from the registry's assets; not created without a registry.</summary>
        private static NativeArray<byte> PlantGround(VoxelConfig.Registry.VoxelRegistry registry, Allocator allocator){
            if (registry == null) return default;
            int count = 0;
            foreach (KeyValuePair<ushort, FixedString32Bytes> entry in registry.GetAllEntries()) count = math.max(count, entry.Key + 1);
            return Engine.Scripts.WorldGen.Flora.PlantGroundTable.Create(count, id => registry.TryGet((ushort)id, out VoxelConfig.Data.Voxel.Voxel v) ? v : null,
                allocator);
        }

        /// <summary>
        ///     The refusal of a biome set with more biomes than <see cref="BiomeSet.MaxBiomes" />, whose rest the world would drop without
        ///     a word (DEC-1237); null when they fit.
        /// </summary>
        internal static string BiomeCountError(int count){
            return count <= BiomeSet.MaxBiomes ? null : $"The biome set has {count} biomes; a world holds at most {BiomeSet.MaxBiomes}.";
        }

        /// <summary>
        ///     The refusal of a blend kernel that reaches past the biome padding; null when the kernel fits or the
        ///     method has no kernel.
        /// </summary>
        internal static string BlendWidthError(BlendMethod method, int reach, float width){
            if (method != BlendMethod.DistanceBlend || reach <= DensityLayout.BlendPadding - 1) return null;
            return $"MaterialBlendWidth {width} reaches {reach} columns; the biome padding allows " +
                   $"{DensityLayout.BlendPadding - 1} (a width of at most 32).";
        }

        /// <summary>The world-generation config the chunk jobs read; released with this scheduler.</summary>
        internal WorldGenConfig WorldGen => _config.WorldGen;

        /// <summary>
        ///     What to say when the generated code no longer fits <paramref name="graph" />, so that the interpreter runs it: the same
        ///     world, but slower chunks (DEC-1240); null while the code fits.
        /// </summary>
        internal static string NoiseCodeWarning(CompiledNoiseGraph graph){
            return GraphEvaluator.HasGeneratedCode(graph)
                ? null
                : "The generated noise code does not fit the noise graph: the interpreter runs it, and chunks take much longer. Run Infinitile > Generate Noise Graph Code.";
        }

        /// <summary>What computes the noise graph, for the result files of measurements.</summary>
        internal string NoiseSource => _generatedCode ? "generated noise code" : "INTERPRETED noise graph (the generated code is out of date)";

        /// <summary>What the search for a new world's start reads.</summary>
        internal StartPlace.Source StartSource(VoxelConfig.Registry.VoxelRegistry registry) => new(_graph, _terrain, _config, registry, _generatedCode);

        /// <summary>The compiled noise graph the chunks come from.</summary>
        internal CompiledNoiseGraph Graph => _graph;

        /// <summary>
        ///     Gets a value indicating whether the scheduled job has completed.
        /// </summary>
        internal bool IsComplete => _handle.IsCompleted;

        /// <summary>
        ///     Starts a Burst-compiled chunk generation job for the given list of chunk world positions.
        /// </summary>
        /// <param name="jobs">List of chunk world positions to generate.</param>
        internal void Start(HashSet<int2> jobs){
            using StageMarker.Scope _ = VoxelProfilerMarkers.DataGenSchedule.Auto();
            IsReady = false;
            foreach (int2 j in jobs)
                if (Kept == null || !Kept.HasCopy(j)) _jobs.Add(j);
            _firstKept = _jobs.Length;
            _handle = _firstKept == 0 ? default : _generatedCode ? Schedule<ShippedNoiseGraphCode>() : Schedule<InterpretedPrograms>();
            if (_firstKept < jobs.Count) ScheduleKept(jobs);
        }

        /// <summary>The chunks of the batch that have a copy, after the generated ones: they are made from it.</summary>
        private void ScheduleKept(HashSet<int2> jobs){
            int count = jobs.Count - _firstKept;
            // Not into _jobs: the generation job may run already and reads it. _unpacked last, as TakeUnpacked goes by it
            _keptPositions = new NativeArray<int2>(count, Allocator.Persistent);
            _sources = new NativeArray<KeptChunkSource>(count, Allocator.Persistent);
            _unpacked = new NativeArray<ChunkVoxelData>(count, Allocator.Persistent);
            JobHandle ready = default;
            int n = 0;
            foreach (int2 j in jobs){
                if (!Kept.HasCopy(j)) continue;
                _keptPositions[n] = j;
                _sources[n++] = Kept.BeginRead(j, out JobHandle packed); // it may still be being packed
                ready = JobHandle.CombineDependencies(ready, packed);
            }

            JobHandle unpacking = new UnpackChunksJob{ Sources = _sources, Names = Kept.Names, View = _config.View, Results = _unpacked }.Schedule(count, 1, ready);
            _handle = JobHandle.CombineDependencies(_handle, unpacking);
        }

        /// <summary>The job is over: what was made from copies joins the results.</summary>
        private void TakeUnpacked(){
            if (!_unpacked.IsCreated) return;
            for (int i = 0; i < _unpacked.Length; i++){
                _jobs.Add(_keptPositions[i]);
                if (_unpacked[i].Data.Length > 0) _results.TryAdd(_keptPositions[i], _unpacked[i]);
            }

            _unpacked.Dispose();
            _sources.Dispose();
            _keptPositions.Dispose();
        }

        private JobHandle Schedule<TPrograms>() where TPrograms : struct, IGraphPrograms{
            DensityChunkJob<TPrograms> job = new(){
                Jobs = _jobs,
                Results = _results.AsParallelWriter(),
                Config = _config,
                Terrain = _terrain
            };
            return job.Schedule(_jobs.Length, 1);
        }

        /// <summary>
        ///     Waits for the job to finish and moves its chunks into the chunk store, in the order of the batch.
        ///     Items of work for <paramref name="budget" />, per chunk of the batch: while the store is full, the
        ///     wait for the jobs that read the chunk it evicts next (the light job with the apply of its batch)
        ///     and then the eviction itself;
        ///     then adding the chunk with its upload (the world hands its voxel data to the renderer). When the
        ///     budget runs out in between, the next call continues at the item it stopped before. No other stage
        ///     runs until the batch is in (<see cref="StageRing" />), so no job starts that reads a chunk between
        ///     its wait and its eviction. Under a frame budget the wait never blocks: while a reader still runs
        ///     (<see cref="EvictionReadersRunning" />) the call returns false without an item, and the next frame
        ///     looks again.
        /// </summary>
        /// <param name="budget">The frame's budget; null means no limit.</param>
        /// <returns>
        ///     True when the batch is applied; false when the budget cut the call or a reader of the next eviction
        ///     still runs.
        /// </returns>
        internal bool Complete(FrameBudget budget = null){
            budget ??= FrameBudget.Unlimited;
            using StageMarker.Scope _ = VoxelProfilerMarkers.DataGenComplete.Auto();
            _handle.Complete();
            TakeUnpacked();

            if (BatchAddInOneItem ? !AddBatchInOneItem(budget) : !AddChunks(budget)) return false;

            _jobs.Clear();
            _next = 0;
            _evictionReadersDone = false;
            _added = false;
            IsReady = true;
            return true;
        }

        /// <summary>
        ///     Adds the batch chunk by chunk, from <see cref="_next" />: an item for the readers of the next eviction,
        ///     one for the eviction and one for the add with the upload. A chunk's data leaves the result map in the
        ///     item that adds it, so <see cref="Dispose" /> releases only the chunks that are not in the store yet.
        /// </summary>
        /// <returns>False when the budget cut the call or a reader of the next eviction still runs.</returns>
        private bool AddChunks(FrameBudget budget){
            for (; _next < _jobs.Length; _next++){
                int2 position = _jobs[_next];
                DropForTests(position);
                if (!_results.TryGetValue(position, out ChunkVoxelData data)){
                    Failed(position, _next < _firstKept ? "its job gave no result" : "its kept copy could not be read");
                    Kept?.EndRead(position);
                    continue;
                }

                // Checked again after a cut: an unload in the frames between makes the eviction unnecessary
                if (!_chunkManager.IsChunkLoaded(position) && _chunkManager.StoreFull){
                    if (!_evictionReadersDone){
                        if (budget.Limited && ReaderOfNextEvictionRuns()) return false;
                        if (!budget.Next()) return false;

                        using (VoxelProfilerMarkers.DataGenEvictWait.Auto()) _chunkManager.CompleteReadersOfNextEviction();
                        _evictionReadersDone = true;
                    }

                    if (!budget.Next()) return false;

                    // The focus may have changed the chunk to evict since its readers were completed; the unload
                    // completes the readers of the chunk it takes
                    using (VoxelProfilerMarkers.DataGenEvict.Auto()) _chunkManager.EvictNext();
                }

                _evictionReadersDone = false;
                if (!budget.Next()) return false;

                using (VoxelProfilerMarkers.DataGenAdd.Auto()){
                    _results.Remove(position); // the store owns the chunk data from here on
                    try{
                        if (!_chunkManager.AddChunk(position, data, out Data.Chunk chunk)) continue;
                        Kept?.WasLoaded(position);
                        _world.RaiseChunkDataReady(chunk);
                    }
                    catch (Exception e){
                        // In the store, but not with everybody who needs it: out again, so that it is made anew
                        Failed(position, e.ToString());
                        _chunkManager.UnloadChunk(position);
                    }
                }
            }

            _results.Clear();
            return true;
        }

        /// <summary>How often a chunk is generated when it fails, before it is left out.</summary>
        internal const int MaxTries = 3;

        private const float RetrySeconds = 1f; // between two tries, so that a short disturbance does not use them all up

        private readonly Dictionary<int2, (int tries, float next)> _failures = new(); // how often, and when it may be tried again
        private float _nextTry = float.PositiveInfinity; // the first of them that is due

        /// <summary>Tests only: a chunk this is true for gives no result, as if its job had failed.</summary>
        internal Predicate<int2> LosesResult;

        /// <summary>
        ///     Whether the chunk failed <see cref="MaxTries" /> times. It is not tried again until the focus has been away
        ///     (<see cref="ForgetFailures" />): the nearest chunks come first, so a few that always fail would keep the
        ///     world around them from loading.
        /// </summary>
        internal bool GaveUp(int2 position){
            return _failures.Count > 0 && _failures.TryGetValue(position, out (int tries, float next) failed) && failed.tries >= MaxTries;
        }

        /// <summary>Whether the chunk may be generated now: it has not failed, or its next try is due.</summary>
        internal bool MayTry(int2 position){
            return _failures.Count == 0 || !_failures.TryGetValue(position, out (int tries, float next) failed) ||
                   (failed.tries < MaxTries && UnityEngine.Time.unscaledTime >= failed.next);
        }

        /// <summary>Whether the chunk can be made or asked for now; false for one that is on its way from the disk.</summary>
        internal bool MayLoad(int2 position){
            return Kept == null || Kept.MayLoad(position);
        }

        /// <summary>
        ///     Whether the chunk has to come from the disk before it can be made; then it is asked for. It must not be generated
        ///     meanwhile: what was built there would be gone.
        /// </summary>
        internal bool WaitsForDisk(int2 position){
            return Kept != null && Kept.WaitsForDisk(position);
        }

        /// <summary>Chunks are on their way from the disk.</summary>
        internal bool DiskWaits => Kept is{ DiskWaits: true };

        /// <summary>True once after something came from the disk.</summary>
        internal bool TakeArrival(){
            return Kept != null && Kept.TakeArrival();
        }

        /// <summary>A chunk that failed waits for its next try.</summary>
        internal bool TryWaits => _nextTry < float.PositiveInfinity;

        /// <summary>True once when the next try of a chunk is due: the data stage has to look for work again then.</summary>
        internal bool TakeDueTry(){
            float now = UnityEngine.Time.unscaledTime;
            if (now < _nextTry) return false;
            _nextTry = float.PositiveInfinity;
            foreach ((int tries, float next) in _failures.Values)
                if (tries < MaxTries && next > now) _nextTry = math.min(_nextTry, next);
            return true;
        }

        /// <summary>
        ///     Counts a failure: one line in the log for the first, and one when the chunk is given up. The count ends when the
        ///     chunk's light has arrived (<see cref="Worked" />), not with its voxels, as the light may fail after them.
        /// </summary>
        internal void Failed(int2 position, string why){
            _failures.TryGetValue(position, out (int tries, float next) failed);
            float next = UnityEngine.Time.unscaledTime + RetrySeconds;
            _failures[position] = (++failed.tries, next);
            if (failed.tries < MaxTries) _nextTry = math.min(_nextTry, next);
            if (failed.tries == 1)
                VoxelEngineLogger.Error<ChunkScheduler>($"Chunk {position.x}, {position.y} failed, it is tried again: {why}");
            if (failed.tries == MaxTries)
                VoxelEngineLogger.Error<ChunkScheduler>($"Chunk {position.x}, {position.y} is left out after {MaxTries} tries: {why}");
        }

        /// <summary>The chunk is there with its light: failures before that count no more.</summary>
        internal void Worked(int2 position){
            if (_failures.Count > 0) _failures.Remove(position);
        }

        /// <summary>Gives chunks further than <paramref name="distance" /> from the focus a new chance when it comes back.</summary>
        internal void ForgetFailures(int2 focus, int distance){
            if (_failures.Count == 0) return;
            List<int2> away = new();
            foreach (int2 position in _failures.Keys)
                if (math.cmax(math.abs(position - focus)) > distance)
                    away.Add(position);
            foreach (int2 position in away) _failures.Remove(position);
        }

        private void DropForTests(int2 position){
            if (LosesResult == null || !LosesResult(position) || !_results.TryGetValue(position, out ChunkVoxelData lost)) return;
            _results.Remove(position);
            lost.Dispose();
        }

        private bool ReaderOfNextEvictionRuns(){
            return EvictionReadersRunning != null && _chunkManager.TryGetNextEviction(out int2 next) &&
                   EvictionReadersRunning(next);
        }

        /// <summary>
        ///     The old collect (see <see cref="BatchAddInOneItem" />): the whole batch with its
        ///     evictions is one item, then the upload of every chunk is one item.
        /// </summary>
        /// <returns>False when the budget cut the call.</returns>
        private bool AddBatchInOneItem(FrameBudget budget){
            if (!_added){
                if (!budget.Next()) return false;

                _chunkManager.AddChunks(_results);
                foreach (int2 position in _jobs)
                    if (_chunkManager.IsChunkLoaded(position)) Kept?.WasLoaded(position);
                    else Kept?.EndRead(position); // no result, or evicted again by the rest of the batch
                _results.Clear(); // the store owns the chunk data from here on
                _added = true;
                _next = 0;
            }

            // A chunk that was unloaded again in the frames a cut call waited is skipped
            for (; _next < _jobs.Length; _next++){
                if (!budget.Next()) return false;

                if (_chunkManager.TryGetChunk(_jobs[_next], out Data.Chunk chunk)) _world.RaiseChunkDataReady(chunk);
            }

            return true;
        }

        /// <summary>
        ///     Waits for the running job without applying its results; <see cref="Complete" /> still applies them.
        /// </summary>
        internal void CompleteJob(){
            _handle.Complete();
        }

        /// <summary>
        ///     Disposes all native containers after ensuring that the scheduled job has completed; chunk data of a
        ///     batch that was never completed is released.
        /// </summary>
        internal void Dispose(){
            _handle.Complete();
            TakeUnpacked();

            foreach (KeyValue<int2, ChunkVoxelData> r in _results) r.Value.Dispose();
            foreach (int2 position in _jobs) Kept?.EndRead(position);
            _jobs.Dispose();
            _results.Dispose();
            _config.Dispose(); // Releases the noise parameters created for this scheduler's config
            _graph?.Dispose();
        }
    }
}
