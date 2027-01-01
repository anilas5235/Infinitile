using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using Unity.PerformanceTesting;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.Performance{
    /// <summary>
    ///     The cost of turning voxels into points: loading the shipped voxel package into a registry (quads, textures,
    ///     GPU buffers), and the GPU partition build (decompress kernels and BuildPoints, waited for on the CPU) of
    ///     every partition of one chunk. The chunk is a hilly surface under water with scattered blocks of every
    ///     shipped voxel and their turned and in-liquid forms, in a 3 × 3 neighbourhood.
    /// </summary>
    [TestFixture]
    internal class PointBuildBenchmark{
        private const int WarmupCount = 3;
        private const int MeasurementCount = 60; // a second and more: a shorter look sees single hitches of the PC
        private const int ChunksPerSample = 4;

        internal const string ShaderPath = "Assets/Engine/Shaders/Urp/ComputeShaders/PointBuilder.compute";

        private VoxelRegistry _registry;

        [SetUp]
        public void SetUp(){
            _registry = LoadShipped();
        }

        [TearDown]
        public void TearDown(){
            _registry?.Dispose();
            _registry = null;
        }

        [Test]
        [Performance]
        public void PointBuild_Shipped_MsPerChunk(){
            ushort[] all = AllDrawn(_registry);
            ushort[] solids = all.Where(id => _registry.GetVoxelGenData().VoxelRenderDefs[id].MeshLayer == MeshLayer.Solid)
                .ToArray();
            ushort[] liquids = all
                .Where(id => _registry.GetVoxelGenData().VoxelRenderDefs[id].MeshLayer == MeshLayer.Transparent)
                .ToArray();
            Assert.GreaterOrEqual(solids.Length, 3);
            Assert.IsNotEmpty(liquids);
            MeasureBuild("PointBuild ms/chunk", (x, y, z) => VoxelAt(x, y, z, solids, liquids, all), LightAt);
        }

        /// <summary>
        ///     The same for a chunk of closed forest: ground with a crown over it, seven leaf blocks high with holes, on trunks. Each
        ///     leaf face looks at the cells round its corners (still_corners in PointBuilder.compute).
        /// </summary>
        [Test]
        [Performance]
        public void PointBuild_Forest_MsPerChunk(){
            ushort stone = _registry.GetIdOrThrow("std:Stone"), log = _registry.GetIdOrThrow("std:LogOak"), leaves = _registry.GetIdOrThrow("std:Leaves");
            MeasureBuild("PointBuild forest ms/chunk", (x, y, z) => ForestAt(x, y, z, stone, log, leaves), (_, y, _) => (ushort)(y > 110 ? 0xF000 : 0x8000));
        }

        /// <summary>
        ///     The same forest with the copy into the render pages behind each build, which sorts the solid points and the leaves.
        ///     The next build's read-back waits for the copy before it, so its time on the graphics card is in the row, but for
        ///     what the card does while the processor prepares that build.
        /// </summary>
        [Test]
        [Performance]
        public void PointBuildAndCopy_Forest_MsPerChunk(){
            ushort stone = _registry.GetIdOrThrow("std:Stone"), log = _registry.GetIdOrThrow("std:LogOak"), leaves = _registry.GetIdOrThrow("std:Leaves");
            Material material = new(Shader.Find("Hidden/InternalErrorShader")){ name = "PointBuildBenchmark" };
            RenderBufferManager[] layers = Enumerable.Range(0, VoxelRenderConstants.RenderLayerCount).Select(_ => new RenderBufferManager(material)).ToArray();
            CopyPointsHandler copier = new(AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Engine/Shaders/Urp/ComputeShaders/CopyPoints.compute"),
                layers[0], layers[1], layers[2], layers[3]);
            try{
                MeasureBuild("PointBuild and copy forest ms/chunk", (x, y, z) => ForestAt(x, y, z, stone, log, leaves), (_, y, _) => (ushort)(y > 110 ? 0xF000 : 0x8000), copier);
            }
            finally{
                copier.Dispose();
                foreach (RenderBufferManager layer in layers) layer.Dispose();
                Object.DestroyImmediate(material);
            }
        }

        private void MeasureBuild(string row, System.Func<int, int, int, ushort> voxelAt, System.Func<int, int, int, ushort> lightAt, CopyPointsHandler copier = null){
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);
            Assert.IsNotNull(shader, "PointBuilder.compute not found");
            ChunkIntervalStore store = new(64, 32, shader);
            PointBuilderHandler handler = new(shader, _registry.VoxelRenderDefBuffer, _registry.QuadTexPairBuffer,
                _registry.QuadBuffer);
            Dictionary<int2, IntervalRange> voxelLists = new(), lightLists = new();
            try{
                int2 mainChunk = new(3, -2);
                for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++){
                    int2 chunk = mainChunk + new int2(dx, dz);
                    IntervalRange voxels = default, light = default;
                    Upload(store, ref voxels, ChunkValues(chunk, voxelAt));
                    Upload(store, ref light, ChunkValues(chunk, lightAt));
                    voxelLists[chunk] = voxels;
                    lightLists[chunk] = light;
                }

                PartitionBuildRequest[] requests = new PartitionBuildRequest[PartitionsPerChunk];
                for (int p = 0; p < PartitionsPerChunk; p++){
                    requests[p] = new PartitionBuildRequest(new int3(mainChunk.x, p, mainChunk.y));
                    requests[p].CollectLists(voxelLists, lightLists);
                    Assert.IsTrue(requests[p].IsValid);
                }

                int points = 0;
                SampleGroup group = new(row, SampleUnit.Millisecond);
                for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                    points = 0;
                    Stopwatch watch = Stopwatch.StartNew();
                    for (int c = 0; c < ChunksPerSample; c++)
                        foreach (PartitionBuildRequest request in requests){
                            handler.BuildPoints(request, store);
                            AsyncGPUReadback.WaitAllRequests();
                            Assert.IsTrue(handler.TryCompleteBuild(out int[] counts));
                            points += counts.Sum();
                            copier?.CopyJob(handler, request.Partition, counts);
                        }

                    watch.Stop();
                    if (i >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds / ChunksPerSample);
                }

                TestContext.WriteLine($"{points / ChunksPerSample} points per chunk");
            }
            finally{
                handler.Dispose();
                store.Dispose();
            }
        }

        [Test]
        [Performance]
        public void VoxelRegistry_LoadShipped_Ms(){
            SampleGroup group = new("VoxelRegistry load with plants ms", SampleUnit.Millisecond);
            for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                Stopwatch watch = Stopwatch.StartNew();
                VoxelRegistry registry = LoadShipped();
                watch.Stop();
                registry.Dispose();
                if (i >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds);
            }
        }

        internal static VoxelRegistry LoadShipped() => Engine.Editor.Performance.PerfWorld.LoadRegistry();

        /// <summary>Every id that draws something: base voxels, turned variants and in-liquid forms.</summary>
        private static ushort[] AllDrawn(VoxelRegistry registry){
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            List<ushort> ids = new();
            for (int i = 1; i < defs.Length; i++)
                if (defs[i].MeshLayer != MeshLayer.Air)
                    ids.Add((ushort)i);
            return ids.ToArray();
        }

        private static ushort VoxelAt(int x, int y, int z, ushort[] solids, ushort[] liquids, ushort[] all){
            int height = 96 + (int)(Hash(x, 0, z) % 12);
            uint h = Hash(x, y, z);
            if (y < 3) return h % 7 == 0 ? (ushort)0 : solids[0];
            if (y < height - 3) return solids[0];
            if (y < height) return solids[1];
            if (y == height) return solids[2];
            if (y <= height + 20 && h % 7 == 0) return all[h / 7 % (uint)all.Length];
            if (y <= 104) return liquids[0];
            return 0;
        }

        private static ushort ForestAt(int x, int y, int z, ushort stone, ushort log, ushort leaves){
            int height = 96 + (int)(Hash(x >> 3, 0, z >> 3) % 3);
            if (y <= height) return stone;
            if (y <= 108 && x % 6 == 0 && z % 6 == 0) return log;
            return y is >= 103 and < 110 && Hash(x, y, z) % 10 < 8 ? leaves : (ushort)0;
        }

        private static ushort LightAt(int x, int y, int z){
            return (ushort)Hash(x, y >> 2, z);
        }

        private static uint Hash(int x, int y, int z){
            uint h = (uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u;
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            return h ^ (h >> 15);
        }

        private static ushort[] ChunkValues(int2 chunk, System.Func<int, int, int, ushort> value){
            ushort[] values = new ushort[VoxelsPerChunk];
            int i = 0;
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++)
            for (int y = 0; y < ChunkHeight; y++)
                values[i++] = value(chunk.x * ChunkWidth + x, y, chunk.y * ChunkDepth + z);
            return values;
        }

        internal static void Upload(ChunkIntervalStore store, ref IntervalRange range, ushort[] values){
            UnsafeIntervalList<ushort> list = new(64, Allocator.Temp);
            int start = 0;
            for (int v = 1; v <= values.Length; v++){
                if (v < values.Length && values[v] == values[start]) continue;
                list.AddInterval(values[start], v - start);
                start = v;
            }

            store.Upload(ref range, list);
            list.Dispose();
        }
    }
}
