using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Engine.Editor.Performance;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.ColliderMeshing;
using Engine.Scripts.Jobs.Light;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.WorldGen.Graph;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.PerformanceTesting;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelConstants;
using Debug = UnityEngine.Debug;

namespace Engine.Tests.Performance{
    /// <summary>
    ///     The full performance suite: every biome and every feature of the shipped world, one row each
    ///     (<see cref="PerfSamples.Rows" />), and for each row the time a chunk takes in every stage: generation, light,
    ///     colliders and point build, on one thread, with the counts the renderer pays for. The chunks are the game's own:
    ///     its registry, its settings, its config.
    ///     <para>
    ///         It runs on request only: <c>--filter PerfFull --filter-type category --include-explicit true</c>, or one row by
    ///         its name. The chunks of a run are in <see cref="PerfSampleFile.WrittenPath" />; put such a list at
    ///         <see cref="PerfSampleFile.PinnedPath" /> to time the same chunks on another version.
    ///     </para>
    /// </summary>
    [TestFixture, Explicit("The full performance suite, run on request"), Category(PerfTiers.Full)]
    internal class FullPerfSuite{
        private const int WarmupCount = 3, MeasurementCount = 20;

        private bool _burstSynchronous;
        private PerfWorld _world;
        private PerfSampler _sampler;
        private PerfSampleFile _pinned, _written;
        private ChunkIntervalStore _store;
        private PointBuilderHandler _handler;

        private static IEnumerable<string> RowNames => PerfSamples.Rows.Select(r => r.Name);

        [OneTimeSetUp]
        public void SetUp(){
            // Light and colliders are compiled in the background otherwise: the first row would time managed code.
            _burstSynchronous = BurstCompiler.Options.EnableBurstCompileSynchronously;
            BurstCompiler.Options.EnableBurstCompileSynchronously = true;
            Assert.IsTrue(BurstCompiler.IsEnabled && BurstRuns(), "Burst is off: the numbers would be worthless");
            _world = PerfWorld.Load();
            Assert.IsTrue(GraphEvaluator.HasGeneratedCode(_world.Graph), "the generated graph code is out of date");
            _sampler = new PerfSampler(_world);
            _pinned = PerfSampleFile.Read(PerfSampleFile.PinnedPath);
            _written = new PerfSampleFile{ all = RowNames.ToArray() };
            File.Delete(PerfSampleFile.WrittenPath); // an older run's rows are not this one's
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(PointBuildBenchmark.ShaderPath);
            _store = new ChunkIntervalStore(16384, 1024, shader); // room for the largest row: growing copies the pages
            _handler = new PointBuilderHandler(shader, _world.Registry.VoxelRenderDefBuffer, _world.Registry.QuadTexPairBuffer, _world.Registry.QuadBuffer);
            TestContext.WriteLine(_pinned == null ? "chunks: sampled" : $"chunks: pinned by {PerfSampleFile.PinnedPath}");
        }

        [OneTimeTearDown]
        public void TearDown(){
            BurstCompiler.Options.EnableBurstCompileSynchronously = _burstSynchronous;
            _handler?.Dispose();
            _store?.Dispose();
            _world?.Dispose();
        }

        [Test, Performance]
        public void Row([ValueSource(nameof(RowNames))] string name){
            PerfRow row = PerfSamples.Rows.First(r => r.Name == name);
            PerfSample pin = _pinned?.Of(name);
            if (_pinned != null && pin == null) Debug.LogWarning($"{name}: not in the pinned list, its chunks are searched");
            PerfSample sample = pin == null ? _sampler.Sample(row) : _sampler.Pinned(row, pin);
            _written.Set(sample);
            _written.Write(PerfSampleFile.WrittenPath);
            // On a pinned list the content may have gone: the numbers still compare the same chunks, but the row's name is no longer true.
            if (sample.lost.Length > 0) Debug.LogWarning($"{name}: the pinned chunks no longer hold {string.Join(", ", sample.lost)}");
            int2[] centers = sample.chunks.Select(c => new int2(c.x, c.z)).ToArray();
            Count(name, "chunks", centers.Length);
            Count(name, "lost", sample.lost.Length);

            NativeList<int2> jobs = new(centers.Length, Allocator.Persistent);
            foreach (int2 c in centers) jobs.Add(c);
            NativeParallelHashMap<int2, ChunkVoxelData> chunks = _world.Generate(centers, true);
            NativeParallelHashMap<int2, ChunkLightData> light = default;
            try{
                TimeGeneration(name, jobs);
                light = TimeLight(name, jobs, chunks);
                TimeColliders(name, centers, chunks);
                TimePoints(name, centers, chunks, light);
            }
            finally{
                if (light.IsCreated){
                    foreach (KeyValue<int2, ChunkLightData> kv in light) kv.Value.Dispose();
                    light.Dispose();
                }

                foreach (KeyValue<int2, ChunkVoxelData> kv in chunks) kv.Value.Dispose();
                chunks.Dispose();
                jobs.Dispose();
            }
        }

        /// <summary>One sample group per row and column; the report reads the names <c>row/column</c>.</summary>
        private static SampleGroup Ms(string row, string column) => new($"{row}/{column}", SampleUnit.Millisecond);

        private static void Count(string row, string column, double value){
            Measure.Custom(new SampleGroup($"{row}/{column}", SampleUnit.Undefined), value);
        }

        /// <summary>Runs <paramref name="build" /> until enough rounds are timed; <paramref name="clean" /> frees what a round made, untimed.</summary>
        private static void Time(SampleGroup group, int chunks, Action build, Action clean){
            for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                Stopwatch watch = Stopwatch.StartNew();
                build();
                watch.Stop();
                clean();
                if (i >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds / chunks);
            }
        }

        private void TimeGeneration(string row, NativeList<int2> jobs){
            using NativeParallelHashMap<int2, ChunkVoxelData> results = new(math.max(8, jobs.Length), Allocator.Persistent);
            DensityChunkJob<ShippedNoiseGraphCode> job = new(){ Jobs = jobs, Results = results.AsParallelWriter(), Config = _world.Config, Terrain = _world.Terrain };
            Time(Ms(row, "generation"), jobs.Length, () => job.Run(jobs.Length), () => {
                Assert.AreEqual(jobs.Length, results.Count(), "every chunk is built");
                foreach (KeyValue<int2, ChunkVoxelData> kv in results) kv.Value.Dispose();
                results.Clear();
            });
        }

        /// <summary>Times the light and returns the last round's, for the point build.</summary>
        private NativeParallelHashMap<int2, ChunkLightData> TimeLight(string row, NativeList<int2> jobs, NativeParallelHashMap<int2, ChunkVoxelData> chunks){
            NativeParallelHashMap<int2, ChunkLightData> results = new(math.max(8, jobs.Length), Allocator.Persistent);
            LightJob job = new(){ Jobs = jobs, Chunks = chunks.AsReadOnly(), Table = _world.Registry.GetLightTable(), Results = results.AsParallelWriter() };
            void Clear(){
                Assert.AreEqual(jobs.Length, results.Count(), "every chunk is lit");
                foreach (KeyValue<int2, ChunkLightData> kv in results) kv.Value.Dispose();
                results.Clear();
            }

            Time(Ms(row, "light"), jobs.Length, () => job.Run(jobs.Length), Clear);
            job.Run(jobs.Length);
            return results;
        }

        private void TimeColliders(string row, int2[] centers, NativeParallelHashMap<int2, ChunkVoxelData> chunks){
            int count = centers.Length * PartitionsPerChunk;
            using NativeArray<VertexAttributeDescriptor> layout = CVertex.CreateLayout(Allocator.Persistent);
            using NativeList<int3> jobs = new(count, Allocator.Persistent);
            using NativeParallelHashMap<int3, CMeshBuildJob.PartitionJobResult> results = new(count, Allocator.Persistent);
            foreach (int2 c in centers)
                for (int p = 0; p < PartitionsPerChunk; p++)
                    jobs.Add(new int3(c.x, p, c.y));
            SampleGroup group = Ms(row, "colliders");
            for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                Mesh.MeshDataArray meshes = Mesh.AllocateWritableMeshData(count);
                CMeshBuildJob job = new(){
                    ColliderVertexParams = layout, Accessor = new ChunkAccessor(chunks.AsReadOnly()), Jobs = jobs, RenderGenData = _world.Registry.GetVoxelGenData(), Results = results.AsParallelWriter(),
                    ColliderMeshDataArray = meshes
                };
                Stopwatch watch = Stopwatch.StartNew();
                job.Run(count);
                watch.Stop();
                meshes.Dispose();
                Assert.AreEqual(count, results.Count(), "every partition is meshed");
                results.Clear();
                if (i >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds / centers.Length);
            }
        }

        /// <summary>
        ///     The point builds of every partition with voxels, each waited for with its read-back, and what they make. The chunks
        ///     round the row's are lit flat: only the faces on the row's borders look into them.
        /// </summary>
        private void TimePoints(string row, int2[] centers, NativeParallelHashMap<int2, ChunkVoxelData> chunks, NativeParallelHashMap<int2, ChunkLightData> light){
            Dictionary<int2, IntervalRange> voxelLists = new(), lightLists = new();
            Engine.Scripts.Utils.Collections.UnsafeIntervalList<ushort> flat = new(1, Allocator.Persistent);
            try{
                flat.AddInterval(VoxelLight.Pack(Engine.Scripts.VoxelConfig.Data.Voxel.VoxelLightLimits.MaxLevel, 0, 0, 0), VoxelsPerChunk);
                foreach (KeyValue<int2, ChunkVoxelData> kv in chunks){
                    IntervalRange voxels = default, lights = default;
                    _store.Upload(ref voxels, kv.Value.GetData());
                    _store.Upload(ref lights, light.TryGetValue(kv.Key, out ChunkLightData own) ? own.GetData() : flat);
                    voxelLists[kv.Key] = voxels;
                    lightLists[kv.Key] = lights;
                }

                List<PartitionBuildRequest> requests = new();
                foreach (int2 c in centers)
                    for (int p = 0; p < PartitionsPerChunk; p++){
                        if (!chunks[c].PartitionHasVoxels(p)) continue;
                        PartitionBuildRequest request = new(new int3(c.x, p, c.y));
                        request.CollectLists(voxelLists, lightLists);
                        Assert.IsTrue(request.IsValid);
                        requests.Add(request);
                    }

                long[] layers = new long[4];
                long pages = 0, drawn = 0;
                Time(Ms(row, "points"), centers.Length, () => {
                    Array.Clear(layers, 0, layers.Length);
                    pages = drawn = 0;
                    foreach (PartitionBuildRequest request in requests){
                        _handler.BuildPoints(request, _store);
                        AsyncGPUReadback.WaitAllRequests();
                        Assert.IsTrue(_handler.TryCompleteBuild(out int[] counts));
                        Assert.AreEqual(layers.Length, counts.Length, "a new point layer needs a column");
                        for (int l = 0; l < counts.Length; l++){
                            layers[l] += counts[l];
                            pages += (counts[l] + VoxelRenderConstants.PointsPerPage - 1) / VoxelRenderConstants.PointsPerPage;
                        }

                        if (counts.Sum() > 0) drawn++;
                    }
                }, () => { });

                double n = centers.Length;
                Count(row, "solid points", layers[0] / n);
                Count(row, "transparent points", layers[1] / n);
                Count(row, "foliage points", layers[2] / n);
                Count(row, "cut-out points", layers[3] / n);
                Count(row, "partitions with voxels", requests.Count / n);
                Count(row, "partitions with points", drawn / n);
                Count(row, "pages", pages / n);
                Count(row, "runs per column", centers.Sum(c => (long)chunks[c].GetData().CompressedLength) / n / (ChunkWidth * ChunkDepth));
            }
            finally{
                foreach (IntervalRange list in voxelLists.Values.Concat(lightLists.Values)){
                    IntervalRange range = list;
                    _store.Release(ref range);
                }

                flat.Dispose();
            }
        }

        /// <summary>Whether jobs run as Burst code: a compile error anywhere leaves them managed without a word.</summary>
        private static bool BurstRuns(){
            using NativeArray<int> burst = new(1, Allocator.TempJob);
            new BurstProbe{ On = burst }.Run();
            return burst[0] == 1;
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct BurstProbe : IJob{
            public NativeArray<int> On;

            public void Execute(){
                On[0] = 1;
                Managed(ref On);
            }

            [BurstDiscard]
            private static void Managed(ref NativeArray<int> on){
                on[0] = 0;
            }
        }
    }
}
