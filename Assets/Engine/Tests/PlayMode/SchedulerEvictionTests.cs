using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Jobs.Meshing;
using Engine.Scripts.Render;
using Engine.Scripts.Settings;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     Eviction and scheduler behaviour that needs a running scene (GPU buffers): the UnloadChunk eviction
    ///     event, unloading a pooled chunk or a neighbour of a queued build, pool eviction order, and the mesh handler idling
    ///     once the vertical draw window is meshed.
    /// </summary>
    public class SchedulerEvictionTests{
        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        #region UnloadChunk eviction event

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator UnloadChunk_RaisesEvictionAndReleasesRenderBuffer(){
            // ChunkManager.UnloadChunk must tell the world, otherwise the renderer keeps the chunk's buffer until the
            // pool happens to evict the same chunk.
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            Assert.IsNotNull(renderer, "VoxelWorldRenderer missing in scene");
            Dictionary<int2, IntervalRange> buffers =
                PlayModeFixtures.GetPrivateField<Dictionary<int2, IntervalRange>>(renderer, "_voxelLists");

            int draw = world.Settings.Chunk.DrawDistance;
            int load = world.Settings.Chunk.LoadDistance;
            int2 target = default;
            bool found = false;
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!found){
                // A chunk outside draw + 1 lies beside no partition of the draw window, so unloading it costs no build.
                int2 centre = world.Focus.Pos.xz;
                for (int d = load; d >= draw + 2 && !found; d--)
                foreach (int2 offset in new[]{ new int2(d, 0), new int2(-d, 0), new int2(0, d), new int2(0, -d) }){
                    int2 candidate = centre + offset;
                    if (!world.ChunkManager.IsChunkLoaded(candidate) || !buffers.ContainsKey(candidate)) continue;
                    target = candidate;
                    found = true;
                    break;
                }

                if (Time.realtimeSinceStartup > deadline) Assert.Fail("no loaded chunk with a render buffer outside draw distance");
                yield return null;
            }

            int2? evicted = null;
            Action<int2> handler = pos => evicted = pos;
            world.ChunkEvicted += handler;
            try{
                world.ChunkManager.UnloadChunk(target);
            }
            finally{
                world.ChunkEvicted -= handler;
            }

            Assert.IsFalse(world.ChunkManager.IsChunkLoaded(target));
            Assert.AreEqual(target, evicted, "VoxelWorld.ChunkEvicted must be raised for an unloaded chunk");
            Assert.IsFalse(buffers.ContainsKey(target), "renderer must release the chunk's voxel buffer");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator UnloadChunk_OfAPooledChunk_ReclaimsItsPartitions(){
            // A pooled chunk whose data the manager unloads would keep its partitions active, so after the reload
            // nothing meshes them again (the renderer already released their pages). VoxelWorld reclaims it.
            VoxelWorld world = VoxelWorld.Instance;
            ChunkPool pool = PlayModeFixtures.GetPrivateField<ChunkPool>(world, "_chunkPool");

            int3 target = default;
            bool found = false;
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!found){
                int3 centre = world.Focus.Pos;
                for (int y = 0; y < PartitionsPerChunk && !found; y++){
                    int3 candidate = new(centre.x, y, centre.z);
                    if (!pool.IsPartitionActive(candidate)) continue;
                    target = candidate;
                    found = true;
                }

                if (Time.realtimeSinceStartup > deadline) Assert.Fail("no active partition at the focus chunk");
                yield return null;
            }

            int evictions = 0;
            Action<int2> handler = pos => {
                if (pos.Equals(target.xz)) evictions++;
            };
            world.ChunkEvicted += handler;
            try{
                world.ChunkManager.UnloadChunk(target.xz);
            }
            finally{
                world.ChunkEvicted -= handler;
            }

            for (int y = 0; y < PartitionsPerChunk; y++)
                Assert.IsFalse(pool.IsPartitionActive(new int3(target.x, y, target.z)), $"partition {y} must be reclaimed");
            Assert.AreEqual(1, evictions, "ChunkEvicted must be raised exactly once");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator PartitionBuild_WithUnloadedNeighbour_IsDroppedWithoutError(){
            // Guards the flaky UnloadChunk tests: a partition build queued before a neighbouring chunk was unloaded
            // finds no voxel or light lists for it. The renderer must drop that build quietly (the neighbour's
            // relight requests it again); an error log fails whichever test happens to be running.
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            Assert.IsNotNull(renderer, "VoxelWorldRenderer missing in scene");
            Dictionary<int2, IntervalRange> voxelLists =
                PlayModeFixtures.GetPrivateField<Dictionary<int2, IntervalRange>>(renderer, "_voxelLists");
            Dictionary<int2, IntervalRange> lightLists =
                PlayModeFixtures.GetPrivateField<Dictionary<int2, IntervalRange>>(renderer, "_lightLists");
            HashSet<int3> pendingBuilds = PlayModeFixtures.GetPrivateField<HashSet<int3>>(renderer, "_pendingBuildSet");
            Type rendererType = typeof(VoxelWorldRenderer);
            MethodInfo updatePartitions = PlayModeFixtures.GetPrivateMethod(rendererType, "UpdatePartitions");
            MethodInfo startBuilds = PlayModeFixtures.GetPrivateMethod(rendererType, "StartPendingPartitionBuilds");
            MethodInfo completeBuilds = PlayModeFixtures.GetPrivateMethod(rendererType, "CompleteFinishedPartitionBuilds");

            // Every chunk of the +x neighbour's 3 x 3 neighbourhood (the focus chunk included) needs voxel and light
            // lists, as when the mesh scheduler requests a build, so after the unload its builds lack exactly the
            // focus chunk.
            int2 target;
            int2 neighbour;
            float deadline = Time.realtimeSinceStartup + 60f;
            while (true){
                target = world.Focus.Pos.xz;
                neighbour = target + new int2(1, 0);
                bool ready = world.ChunkManager.IsChunkLoaded(target);
                for (int x = -1; x <= 1 && ready; x++)
                for (int z = -1; z <= 1 && ready; z++){
                    int2 chunk = neighbour + new int2(x, z);
                    ready = voxelLists.ContainsKey(chunk) && lightLists.ContainsKey(chunk);
                }

                if (ready) break;
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the +x neighbour's 3 x 3 chunks have no render lists");
                yield return null;
            }

            // One frame: unload the focus chunk, then queue builds of the neighbour's partitions, as if the mesh
            // scheduler had requested them just before the unload.
            world.ChunkManager.UnloadChunk(target);
            Assert.IsFalse(voxelLists.ContainsKey(target), "the renderer must release the unloaded chunk's lists");
            HashSet<int3> partitions = new();
            for (int y = 0; y < PartitionsPerChunk; y++) partitions.Add(new int3(neighbour.x, y, neighbour.y));
            updatePartitions.Invoke(renderer, new object[]{ partitions });
            Assert.IsTrue(pendingBuilds.IsSupersetOf(partitions), "the neighbour's builds must be queued");

            // Pump the renderer until those builds are dequeued (in-flight slots free up as read-backs finish).
            // Without the fix the dequeue logs "Neighbor voxel data ... not found", and the test runner fails the
            // test on that unexpected error by itself.
            for (int i = 0; i < 4096 && pendingBuilds.Overlaps(partitions); i++){
                AsyncGPUReadback.WaitAllRequests();
                completeBuilds.Invoke(renderer, null);
                startBuilds.Invoke(renderer, null);
            }

            Assert.IsFalse(pendingBuilds.Overlaps(partitions), "the queued builds were never dequeued");
        }

        #endregion

        #region Pool eviction order

        [UnityTest]
        public IEnumerator PartitionPool_Full_EvictsTheFarthestPartitionNotTheOneBehindThePlayer(){
            // The pool queues use plain distance, not the view-weighted priority (x5 behind the player), which would
            // reclaim a partition 3 behind (weighted 45) before one 6 in front (weighted 36).
            VoxelEngineSettings settings = PlayModeFixtures.CreateSettings(0);
            ChunkPool pool = new(settings); // partition pool = 1 chunk x PartitionsPerChunk
            try{
                pool.FocusUpdate(new PriorityUtil.Focus(int3.zero, new float3(1, 0, 0)));
                int3 behind = new(-3, 0, 0);
                int3 front = new(6, 0, 0);
                pool.ClaimPartition(behind);
                pool.ClaimPartition(front);
                // Fillers closer than both, up to the pool size (claimed = PartitionsPerChunk).
                List<int3> fillers = new();
                for (int y = 0; y <= 2; y++)
                for (int x = 1; x <= 2; x++)
                for (int z = -1; z <= 1; z++)
                    if (fillers.Count < PartitionsPerChunk - 2 && math.length(new float3(x, y, z)) < 3f) fillers.Add(new int3(x, y, z));
                Assert.AreEqual(PartitionsPerChunk - 2, fillers.Count, "fillers closer than the partition behind");
                foreach (int3 filler in fillers) pool.ClaimPartition(filler);
                Assert.IsTrue(pool.IsPartitionActive(behind));
                Assert.IsTrue(pool.IsPartitionActive(front));
                yield return null;

                pool.ClaimPartition(new int3(0, 1, 0)); // one over capacity: exactly one partition is reclaimed

                Assert.IsTrue(pool.IsPartitionActive(behind), "the closer partition behind the player must stay");
                Assert.IsFalse(pool.IsPartitionActive(front), "the farthest partition must be the one reclaimed");
            }
            finally{
                pool.Dispose();
                Object.Destroy(settings);
            }
        }

        #endregion

        #region Mesh handler idling

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator MeshHandler_IdlesOnceVerticalDrawWindowIsMeshed(){
            // Only the partitions inside the vertical draw window may be queued and meshed; with a focus near the
            // top the handler must not re-queue y 0..4 (outside the window) forever and never sleep.
            VoxelEngineSettings settings = PlayModeFixtures.CreateSettings(2);
            settings.Chunk.LoadDistanceOverride = 6; // chunk store must hold the 7x7 air grid below
            GameObject worldObject = new("SchedulerEvictionTests.World");
            worldObject.SetActive(false); // only the event hub is used; Awake must not run
            VoxelWorld world = worldObject.AddComponent<VoxelWorld>();

            ChunkManager manager = new(settings);
            ChunkPool pool = new(settings);
            MeshJobStateHandler meshHandler = new(settings, manager, pool, new PartitionBuilder(settings, manager, pool, world));

            try{
                NativeParallelHashMap<int2, ChunkVoxelData> chunks = new(49, Allocator.Temp);
                for (int x = -3; x <= 3; x++)
                for (int z = -3; z <= 3; z++)
                    chunks.Add(new int2(x, z), PlayModeFixtures.CreateUniformChunk(PlayModeFixtures.Air));
                manager.AddChunks(chunks);
                chunks.Dispose();
                // Meshing waits for lit 3 x 3 neighbourhoods; this rig has no light step, so light them here
                for (int x = -3; x <= 3; x++)
                for (int z = -3; z <= 3; z++)
                    manager.ApplyLight(new int2(x, z), new ChunkLightData(16), out _);

                PriorityUtil.Focus focus = new(new int3(0, PartitionsPerChunk - 1, 0), new float3(0, 0, 1));
                pool.FocusUpdate(focus);
                meshHandler.FocusUpdate(focus);

                const int maxUpdates = 600;
                int updates = 0;
                while (!meshHandler.Sleeping && updates < maxUpdates){
                    meshHandler.Update(focus);
                    updates++;
                    yield return null;
                }

                Assert.IsTrue(pool.IsPartitionActive(new int3(0, PartitionsPerChunk - 1, 0)), "focus partition meshed");
                Assert.IsTrue(meshHandler.Sleeping,
                    $"mesh handler still busy after {updates} updates with nothing left to mesh in the draw window");
            }
            finally{
                manager.Dispose();
                pool.Dispose();
                Object.Destroy(worldObject);
                Object.Destroy(settings);
            }
        }

        #endregion
    }
}
