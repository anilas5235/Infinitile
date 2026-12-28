using System;
using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Jobs.Meshing;
using Engine.Scripts.Settings;
using Engine.Scripts.ThirdParty.Priority_Queue;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The mesh stage over a grid of chunks. A partition without a voxel (air only) gets no GPU build: it becomes
    ///     active at once, and is built as soon as an edit gives it something to show. One with voxels is requested
    ///     from the renderer exactly once, also when the frame's budget cuts the dispatch or a claim evicts a chunk.
    /// </summary>
    public class EmptyPartitionTests{
        private const int Draw = 2;
        private const int Grid = Draw + 1; // the draw window and the neighbours its border columns need
        private const int MaxUpdates = 600;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        /// <summary>A chunk with grass up to <paramref name="height" /> in every column and air above.</summary>
        private static ChunkVoxelData GroundChunk(int height){
            ChunkVoxelData data = new(2 * ChunkWidth * ChunkDepth);
            for (int column = 0; column < ChunkWidth * ChunkDepth; column++){
                data.AddVoxels(PlayModeFixtures.Grass, height);
                data.AddVoxels(PlayModeFixtures.Air, ChunkHeight - height);
            }

            return data;
        }

        /// <summary>
        ///     The mesh stage over a grid of lit chunks, without a renderer: the GPU build requests are
        ///     recorded instead.
        /// </summary>
        private sealed class MeshRig : IDisposable{
            public readonly ChunkManager Manager;
            public readonly ChunkPool Pool;
            public readonly PartitionBuilder Builder;
            public readonly MeshJobStateHandler MeshHandler;

            /// <summary>Every partition a GPU build was requested for.</summary>
            public readonly HashSet<int3> Requested = new();

            /// <summary>How often a GPU build of a partition was requested.</summary>
            public readonly Dictionary<int3, int> Requests = new();

            /// <summary>The size of every batch the mesh stage started, in order (one GPU build request each).</summary>
            public readonly List<int> Batches = new();

            private readonly GameObject _worldObject;
            private readonly VoxelWorld _world;
            private readonly VoxelEngineSettings _settings;

            public MeshRig(int groundHeight){
                _settings = PlayModeFixtures.CreateSettings(Draw);
                _settings.Chunk.LoadDistanceOverride = 2 * Grid; // the chunk store must hold the whole grid
                _worldObject = new GameObject("EmptyPartitionTests.World");
                _worldObject.SetActive(false); // only the event hub is used; Awake must not run
                _world = _worldObject.AddComponent<VoxelWorld>();
                _world.PartitionBuildRequested += OnBuildRequested;

                Manager = new ChunkManager(_settings);
                Pool = new ChunkPool(_settings);
                Builder = new PartitionBuilder(_settings, Manager, Pool, _world);
                MeshHandler = new MeshJobStateHandler(_settings, Manager, Pool, Builder);
                Manager.OnRemeshRequested += MeshHandler.WakeUp; // an edit wakes the mesh stage, as in the engine

                int side = 2 * Grid + 1;
                NativeParallelHashMap<int2, ChunkVoxelData> chunks = new(side * side, Allocator.Temp);
                for (int x = -Grid; x <= Grid; x++)
                for (int z = -Grid; z <= Grid; z++)
                    chunks.Add(new int2(x, z), GroundChunk(groundHeight));
                Manager.AddChunks(chunks); // the manager owns the chunk data from here on
                chunks.Dispose();
                // Meshing waits for lit 3 x 3 neighbourhoods; this rig has no light step, so light them here
                for (int x = -Grid; x <= Grid; x++)
                for (int z = -Grid; z <= Grid; z++)
                    Manager.ApplyLight(new int2(x, z), new ChunkLightData(16), out _);
            }

            /// <summary>Loads one chunk of the grid again, lit.</summary>
            public void LoadChunk(int2 pos, int groundHeight){
                NativeParallelHashMap<int2, ChunkVoxelData> chunk = new(1, Allocator.Temp);
                chunk.Add(pos, GroundChunk(groundHeight));
                Manager.AddChunks(chunk);
                chunk.Dispose();
                Manager.ApplyLight(pos, new ChunkLightData(16), out _);
            }

            private void OnBuildRequested(HashSet<int3> partitions){
                Requested.UnionWith(partitions);
                foreach (int3 pos in partitions){
                    Requests.TryGetValue(pos, out int count);
                    Requests[pos] = count + 1;
                }

                Batches.Add(partitions.Count);
            }

            /// <summary>A focus in the centre column at partition <paramref name="y" />.</summary>
            public PriorityUtil.Focus FocusAt(int y){
                PriorityUtil.Focus focus = new(new int3(0, y, 0), new float3(0, 0, 1));
                Pool.FocusUpdate(focus);
                MeshHandler.FocusUpdate(focus);
                return focus;
            }

            /// <param name="focus">The focus of the turns.</param>
            /// <param name="budget">The main-thread budget of every frame; null: no limit.</param>
            public IEnumerator MeshUntilAsleep(PriorityUtil.Focus focus, FrameBudget budget = null){
                for (int i = 0; i < MaxUpdates && !MeshHandler.Sleeping; i++){
                    budget?.BeginFrame();
                    MeshHandler.Update(focus, budget);
                    yield return null;
                }

                Assert.IsTrue(MeshHandler.Sleeping, "the mesh stage is still busy");
            }

            public void Dispose(){
                _world.PartitionBuildRequested -= OnBuildRequested;
                Manager.Dispose();
                Pool.Dispose();
                Object.Destroy(_worldObject);
                Object.Destroy(_settings);
            }
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator PartitionsWithoutVoxels_BecomeActive_WithoutAGpuBuild(){
            // Ground in the lowest partition only; the vertical draw window of the focus holds partitions 0 to 3.
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            yield return rig.MeshUntilAsleep(focus);

            int columns = (2 * Draw + 1) * (2 * Draw + 1);
            for (int x = -Draw; x <= Draw; x++)
            for (int z = -Draw; z <= Draw; z++)
            for (int y = 0; y <= 3; y++){
                int3 pos = new(x, y, z);
                Assert.IsTrue(rig.Pool.IsPartitionActive(pos), $"{pos} is active");
                Assert.AreEqual(y == 0, rig.Requested.Contains(pos), $"{pos}: GPU build requested");
            }

            Assert.AreEqual(columns, rig.Builder.RequestedPartitions, "partitions a GPU build was requested for");
            Assert.AreEqual(3 * columns, rig.Builder.PartitionsWithoutMesh, "partitions that became active without one");
        }

        /// <summary>
        ///     DEC-232: the pool's column mask, which lets the scan skip a finished column in one test, agrees with
        ///     the per-partition state, through claims, a moved window and a reclaimed chunk.
        /// </summary>
        [UnityTest]
        [Timeout(120000)]
        public IEnumerator ColumnMasks_FollowThePartitions(){
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            yield return rig.MeshUntilAsleep(focus);
            AssertMasks(rig, "after meshing");
            Assert.AreEqual(0b1111u, rig.Pool.ActivePartitionMask(int2.zero), "the window's four layers");

            focus = rig.FocusAt(PartitionsPerChunk - 2);
            yield return rig.MeshUntilAsleep(focus);
            AssertMasks(rig, "after the window moved up");

            Assert.IsTrue(rig.Pool.TryReclaimChunk(int2.zero));
            Assert.AreEqual(0u, rig.Pool.ActivePartitionMask(int2.zero), "a reclaimed chunk has no active partition");
            AssertMasks(rig, "after a reclaim");

            focus = rig.FocusAt(1);
            yield return rig.MeshUntilAsleep(focus);            AssertMasks(rig, "after meshing the reclaimed chunk again");
            Assert.AreEqual(0b1111u, rig.Pool.ActivePartitionMask(int2.zero) & 0b1111u, "the reclaimed column is active again");
        }

        private static void AssertMasks(MeshRig rig, string when){
            for (int x = -Grid; x <= Grid; x++)
            for (int z = -Grid; z <= Grid; z++){
                uint active = rig.Pool.ActivePartitionMask(new int2(x, z));
                for (int y = 0; y < PartitionsPerChunk; y++){
                    int3 pos = new(x, y, z);
                    Assert.AreEqual(rig.Pool.IsPartitionActive(pos), (active & (1u << y)) != 0, $"{when}: {pos} active bit");
                }
            }
        }

        /// <summary>
        ///     A budget of <paramref name="items" /> items of work per frame: its clock counts the items it is asked
        ///     for instead of the time, so a test with it does not depend on the machine.
        /// </summary>
        private static FrameBudget ItemsPerFrame(int items){
            long asked = 0;
            return new FrameBudget(items, () => asked++, 1d);
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator AMeshStageTheBudgetCuts_ReachesTheSameState(){
            // Two items of work per frame: a row of the scan, a partition without a voxel, a claim in the pool
            // and the start of a batch each wait for their frame. The world ends as without a limit (see
            // PartitionsWithoutVoxels_BecomeActive_WithoutAGpuBuild).
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            FrameBudget budget = ItemsPerFrame(2);
            yield return rig.MeshUntilAsleep(focus, budget);
            Assert.Greater(budget.FramesCut, 0, "frames in which the budget stopped the turn");

            int columns = (2 * Draw + 1) * (2 * Draw + 1);
            for (int x = -Draw; x <= Draw; x++)
            for (int z = -Draw; z <= Draw; z++)
            for (int y = 0; y <= 3; y++){
                int3 pos = new(x, y, z);
                Assert.IsTrue(rig.Pool.IsPartitionActive(pos), $"{pos} is active");
                Assert.AreEqual(y == 0, rig.Requested.Contains(pos), $"{pos}: GPU build requested");
            }

            Assert.AreEqual(columns, rig.Builder.RequestedPartitions, "partitions a GPU build was requested for");
            Assert.AreEqual(3 * columns, rig.Builder.PartitionsWithoutMesh, "partitions that became active without one");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator PartitionsOfACutDispatch_ThatLeftTheDrawWindow_AreNotMadeActive(){
            // One item of work per frame: the dispatch takes its partitions from the queue (up to
            // MeshJobStateHandler.DefaultDequeueSlice entries per frame) and makes one partition without a voxel active in each of the next. When the focus moves on in between, the
            // ones that are waiting are outside the draw window and must not claim a place in the pool.
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1); // the vertical draw window holds the partitions 0 to 3
            FrameBudget budget = ItemsPerFrame(1);
            for (int i = 0; i < MaxUpdates && rig.Builder.PartitionsWithoutMesh == 0; i++){
                budget.BeginFrame();
                rig.MeshHandler.Update(focus, budget);
                yield return null;
            }

            Assert.AreEqual(1, rig.Builder.PartitionsWithoutMesh, "the first partition without a voxel");
            List<int3> waiting = PlayModeFixtures.GetPrivateField<List<int3>>(rig.MeshHandler, "_emptyPartitions");
            Assert.Greater(waiting.Count, 1, "the cut dispatch holds more partitions without a voxel");
            int3[] left = waiting.GetRange(1, waiting.Count - 1).ToArray();

            focus = rig.FocusAt(PartitionsPerChunk - 2); // the window holds the top four partitions now, all of them air
            yield return rig.MeshUntilAsleep(focus, budget);

            foreach (int3 pos in left) Assert.IsFalse(rig.Pool.IsPartitionActive(pos), $"{pos} left the draw window");
            int columns = (2 * Draw + 1) * (2 * Draw + 1);
            Assert.AreEqual(1 + 4 * columns, rig.Builder.PartitionsWithoutMesh,
                "the one before the focus moved, and the four layers of the new window");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator PartitionsWithVoxelsOfACutDispatch_ThatLeftTheDrawWindow_AreNotClaimed(){
            // Solid chunks and one item of work per frame: the dispatch claims one partition per frame. The focus jumps
            // in between, and the pool has given up the old place by the time the dispatch goes on.
            using MeshRig rig = new(ChunkHeight);
            PriorityUtil.Focus focus = rig.FocusAt(3); // the vertical draw window holds the partitions 1 to 5
            FrameBudget budget = ItemsPerFrame(1);
            List<int3> claims = PlayModeFixtures.GetPrivateField<List<int3>>(rig.MeshHandler, "_claims");
            for (int i = 0; i < MaxUpdates && !(claims.Count > 0 && rig.Pool.IsPartitionActive(claims[0])); i++){
                budget.BeginFrame();
                rig.MeshHandler.Update(focus, budget);
                yield return null;
            }

            Assert.Greater(claims.Count, 1, "the cut dispatch holds more partitions to claim");
            int3[] left = claims.GetRange(1, claims.Count - 1).ToArray();
            Assert.IsFalse(rig.Pool.IsPartitionActive(left[0]), "not claimed yet");

            yield return rig.MeshUntilAsleep(rig.FocusAt(PartitionsPerChunk - 2), budget); // the top four partitions
            foreach (int3 pos in left){
                Assert.IsFalse(rig.Pool.IsPartitionActive(pos), $"{pos} left the draw window");
                Assert.IsFalse(rig.Requested.Contains(pos), $"{pos} needs no build");
            }

            Assert.IsTrue(rig.Pool.IsPartitionActive(new int3(0, PartitionsPerChunk - 2, 0)), "the new place is built");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator SetVoxel_IntoAPartitionThatACutDispatchHolds_MeshesIt(){
            // One item of work per frame: the dispatch takes its partitions from the queue (up to
            // MeshJobStateHandler.DefaultDequeueSlice entries per frame) and makes one partition without a voxel active in each of the next. A block placed in one that is still waiting
            // gives it something to show: it must not be made active without geometry, but built like any
            // partition the edit flagged.
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            FrameBudget budget = ItemsPerFrame(1);
            for (int i = 0; i < MaxUpdates && rig.Builder.PartitionsWithoutMesh == 0; i++){
                budget.BeginFrame();
                rig.MeshHandler.Update(focus, budget);
                yield return null;
            }

            List<int3> waiting = PlayModeFixtures.GetPrivateField<List<int3>>(rig.MeshHandler, "_emptyPartitions");
            Assert.Greater(waiting.Count, 1, "the cut dispatch holds more partitions without a voxel");
            int3 partition = waiting[waiting.Count - 1];
            Assert.IsFalse(rig.Pool.IsPartitionActive(partition), "the partition still waits");
            // Inside the partition, at none of its borders
            int3 block = new(partition.x * ChunkWidth + 5, partition.y * PartitionHeight + 6, partition.z * ChunkDepth + 5);
            Assert.IsTrue(rig.Manager.SetVoxel(PlayModeFixtures.Grass, block));

            yield return rig.MeshUntilAsleep(focus, budget);
            Assert.IsTrue(rig.Requested.Contains(partition), "GPU build of the partition that holds a block now");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator ADequeueLoopTheBudgetCuts_LosesNoPartition_AndMeshesNoneTwice(){
            // The loop asks the budget for every entry and gets one item per frame: every batch is taken from the
            // queue over many frames. A cut batch is continued, not dispatched with what it has: the first batch
            // has the size it has without a limit, and every partition is meshed exactly once.
            List<int> unlimitedBatches;
            MeshJobStateHandler.DequeueCounts unlimited;
            using (MeshRig reference = new(PartitionHeight)){
                reference.MeshHandler.DequeueSlice = 0;
                yield return reference.MeshUntilAsleep(reference.FocusAt(1));
                unlimitedBatches = new List<int>(reference.Batches);
                unlimited = reference.MeshHandler.Dequeued;
            }

            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            rig.MeshHandler.DequeueSlice = 1;
            yield return rig.MeshUntilAsleep(focus, ItemsPerFrame(1));
            MeshJobStateHandler.DequeueCounts cut = rig.MeshHandler.Dequeued;
            Assert.Greater(cut.Cuts, 0, "dequeue loops the budget cut");
            Assert.AreEqual(0, unlimited.Cuts, "no cut without a slice");

            int columns = (2 * Draw + 1) * (2 * Draw + 1);
            for (int x = -Draw; x <= Draw; x++)
            for (int z = -Draw; z <= Draw; z++)
            for (int y = 0; y <= 3; y++){
                int3 pos = new(x, y, z);
                Assert.IsTrue(rig.Pool.IsPartitionActive(pos), $"{pos} is active");
                Assert.AreEqual(y == 0, rig.Requested.Contains(pos), $"{pos}: GPU build requested");
            }

            Assert.AreEqual(columns, rig.Builder.RequestedPartitions, "partitions a GPU build was requested for");
            Assert.AreEqual(3 * columns, rig.Builder.PartitionsWithoutMesh, "partitions that became active without one");
            int requested = 0;
            foreach (int batch in rig.Batches) requested += batch;
            Assert.AreEqual(columns, requested, "GPU build requests: none lost, none twice");
            Assert.AreEqual(4 * columns, cut.KeptWithVoxels + cut.KeptEmpty, "partitions the loop kept");
            Assert.AreEqual(unlimited.KeptWithVoxels, cut.KeptWithVoxels);
            Assert.AreEqual(unlimited.KeptEmpty, cut.KeptEmpty);
            Assert.AreEqual(unlimitedBatches[0], rig.Batches[0], "the first batch, cut in the loop, is completed");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator ADequeueLoopThatKeepsNothing_TakesAnEntryInEveryFrame(){
            // Entries the loop drops: partitions that are active and need no mesh. With one item per frame and one
            // entry per item the loop keeps nothing, is cut in every frame, and must still take one entry in each
            // of them until the queue is empty; then the stage sleeps.
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            yield return rig.MeshUntilAsleep(focus);

            var queue = PlayModeFixtures.GetPrivateField<SimpleFastPriorityQueue<int3, float>>(rig.MeshHandler, "Queue");
            Assert.AreEqual(0, queue.Count);
            int entries = 0;
            for (int x = -Draw; x <= Draw; x++)
            for (int z = -Draw; z <= Draw; z++){
                queue.Enqueue(new int3(x, 0, z), entries);
                entries++;
            }

            rig.MeshHandler.DequeueSlice = 1;
            rig.MeshHandler.WakeUp();
            FrameBudget budget = ItemsPerFrame(1);
            MeshJobStateHandler.DequeueCounts before = rig.MeshHandler.Dequeued;
            List<long> takenPerFrame = new();
            for (int i = 0; i < MaxUpdates && !rig.MeshHandler.Sleeping; i++){
                long calls = rig.MeshHandler.Dequeued.Calls;
                long taken = rig.MeshHandler.Dequeued.Taken;
                budget.BeginFrame();
                rig.MeshHandler.Update(focus, budget);
                if (rig.MeshHandler.Dequeued.Calls > calls) takenPerFrame.Add(rig.MeshHandler.Dequeued.Taken - taken);
                yield return null;
            }

            Assert.IsTrue(rig.MeshHandler.Sleeping, "the stage sleeps once the queue is empty");
            MeshJobStateHandler.DequeueCounts after = rig.MeshHandler.Dequeued;
            Assert.AreEqual(entries, after.Taken - before.Taken, "every entry was taken");
            Assert.AreEqual(0, after.KeptWithVoxels + after.KeptEmpty - before.KeptWithVoxels - before.KeptEmpty,
                "nothing kept");
            Assert.AreEqual(entries - 1, after.Cuts - before.Cuts, "a cut after every entry but the last");
            Assert.AreEqual(entries, takenPerFrame.Count, "frames that ran the loop");
            foreach (long taken in takenPerFrame) Assert.AreEqual(1, taken, "entries taken in a frame of the loop");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator SetVoxel_IntoAPartitionACutDequeueLoopHolds_MeshesIt(){
            // The loop asks the budget for every entry and gets one item per frame. A block placed in a partition
            // without a voxel that the loop has already kept, while the loop still fills the batch, gives it
            // something to show: it must be built like any partition the edit flagged.
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            rig.MeshHandler.DequeueSlice = 1;
            FrameBudget budget = ItemsPerFrame(1);
            List<int3> waiting = PlayModeFixtures.GetPrivateField<List<int3>>(rig.MeshHandler, "_emptyPartitions");
            for (int i = 0; i < MaxUpdates && (waiting.Count == 0 || rig.MeshHandler.Dequeued.Cuts == 0); i++){
                budget.BeginFrame();
                rig.MeshHandler.Update(focus, budget);
                yield return null;
            }

            Assert.IsTrue(PlayModeFixtures.GetPrivateField<bool>(rig.MeshHandler, "_dequeuing"), "the loop still runs");
            Assert.Greater(waiting.Count, 0, "the loop holds a partition without a voxel");
            int3 partition = waiting[waiting.Count - 1];
            Assert.IsFalse(rig.Pool.IsPartitionActive(partition), "the partition still waits");
            // Inside the partition, at none of its borders
            int3 block = new(partition.x * ChunkWidth + 5, partition.y * PartitionHeight + 6, partition.z * ChunkDepth + 5);
            Assert.IsTrue(rig.Manager.SetVoxel(PlayModeFixtures.Grass, block));

            yield return rig.MeshUntilAsleep(focus, budget);
            Assert.IsTrue(rig.Requested.Contains(partition), "GPU build of the partition that holds a block now");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator SetVoxel_IntoAPartitionWithoutVoxels_MeshesIt(){
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            yield return rig.MeshUntilAsleep(focus);
            int3 partition = new(0, 2, 0);
            int3 block = new(5, 2 * PartitionHeight + 6, 5); // inside the partition, at none of its borders
            Assert.IsFalse(rig.Requested.Contains(partition));
            rig.Requested.Clear();

            Assert.IsTrue(rig.Manager.SetVoxel(PlayModeFixtures.Grass, block));
            Assert.IsFalse(rig.MeshHandler.Sleeping, "the edit wakes the mesh stage");
            yield return rig.MeshUntilAsleep(focus);

            Assert.IsTrue(rig.Requested.Contains(partition), "GPU build of the partition that holds a block now");
            Assert.AreEqual(1, rig.Requested.Count, "the partitions around it still hold no voxel");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator RemovingTheLastBlock_BuildsThePartitionOnceMore(){
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            int3 partition = new(0, 2, 0);
            int3 block = new(5, 2 * PartitionHeight + 6, 5);
            Assert.IsTrue(rig.Manager.SetVoxel(PlayModeFixtures.Grass, block));
            yield return rig.MeshUntilAsleep(focus);
            rig.Requested.Clear();

            Assert.IsTrue(rig.Manager.SetVoxel(PlayModeFixtures.Air, block));
            yield return rig.MeshUntilAsleep(focus);

            // The partition held a voxel once, so it is built like any other
            Assert.IsTrue(rig.Requested.Contains(partition), "the GPU build removes the block's geometry");
            Assert.AreEqual(2, rig.Requests[partition], "one build with the block, one without it");
            Assert.IsFalse(rig.Manager.ShouldReMesh(partition), "nothing is left to build");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator EditsAndLightNextToAPartitionWithoutVoxels_DoNotMeshIt(){
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            yield return rig.MeshUntilAsleep(focus);
            rig.Requested.Clear();
            int3 above = new(0, 1, 0);

            // The top block of the ground borders the partition of air above it
            Assert.IsTrue(rig.Manager.SetVoxel(PlayModeFixtures.Air, new int3(5, PartitionHeight - 1, 5)));
            rig.Manager.FlagReMesh(above); // what a light change around it asks for
            Assert.IsFalse(rig.Manager.ShouldReMesh(above));
            yield return rig.MeshUntilAsleep(focus);

            Assert.IsTrue(rig.Requested.Contains(int3.zero), "the edited partition is meshed again");
            Assert.AreEqual(1, rig.Requested.Count, "and no other one");
            Assert.IsTrue(rig.Pool.IsPartitionActive(above));
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator EveryPartitionWithVoxels_IsRequestedOnce_WhateverTheBudget([Values(0, 1, 3)] int items){
            // Solid chunks: every partition of the window holds voxels. The claims of a batch wait for their frames.
            using MeshRig rig = new(ChunkHeight);
            PriorityUtil.Focus focus = rig.FocusAt(3); // the vertical draw window holds partitions 1 to 5
            yield return rig.MeshUntilAsleep(focus, items == 0 ? null : ItemsPerFrame(items));

            AssertEveryPartitionOnce(rig, 1, 5);
            Assert.AreEqual(0, rig.Builder.PartitionsWithoutMesh, "every partition holds voxels");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator AnEditWhileABatchIsClaimed_IsInItsOneBuild(){
            // The request consumes the flag and reads the voxels as they are then, so an edit between a claim and
            // the request needs no second build; one after the request does.
            using MeshRig rig = new(PartitionHeight);
            PriorityUtil.Focus focus = rig.FocusAt(1);
            FrameBudget budget = ItemsPerFrame(1);
            List<int3> claims = PlayModeFixtures.GetPrivateField<List<int3>>(rig.MeshHandler, "_claims");
            for (int i = 0; i < MaxUpdates && !(claims.Count > 0 && rig.Pool.IsPartitionActive(claims[0])); i++){
                budget.BeginFrame();
                rig.MeshHandler.Update(focus, budget);
                yield return null;
            }

            int3 claimed = claims[0];
            Assert.IsFalse(rig.Requested.Contains(claimed), "claimed, but not requested yet");
            Assert.IsTrue(rig.Manager.ShouldReMesh(claimed), "a claimed partition keeps its flag until the request");
            int3 block = new(claimed.x * ChunkWidth + 5, 5, claimed.z * ChunkDepth + 5); // at none of its borders
            Assert.IsTrue(rig.Manager.SetVoxel(PlayModeFixtures.Air, block));
            yield return rig.MeshUntilAsleep(focus, budget);
            Assert.AreEqual(1, rig.Requests[claimed], "the edit is in the build that was still to come");

            Assert.IsTrue(rig.Manager.SetVoxel(PlayModeFixtures.Grass, block));
            yield return rig.MeshUntilAsleep(focus, budget);
            Assert.AreEqual(2, rig.Requests[claimed], "an edit after the request is built once more");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator ClaimsThatEvictChunksOfTheirBatch_LoseNoPartition([Values(false, true)] bool cut){
            // A claim in a full pool reclaims the farthest pooled chunk and the world unloads its data. That chunk may
            // be of the same batch or beside it. No build may be requested without its neighbourhood, and once the
            // chunks are back every partition must get its build, once.
            using MeshRig rig = new(PartitionHeight);
            List<int2> evicted = new();
            rig.Pool.OnChunkEvicted += pos => {
                evicted.Add(pos);
                rig.Manager.UnloadChunk(pos); // what VoxelWorld does on eviction
            };
            PriorityUtil.Focus focus = rig.FocusAt(1);

            // Only the pool looks from far away: a chunk beside the focus is the farthest one in it, the fillers are
            // near. So the first claim evicts that chunk, and the next ones what the claims before them took.
            int2 beside = new(1, 0);
            rig.Pool.FocusUpdate(new PriorityUtil.Focus(new int3(-50, 0, 0), new float3(0, 0, 1)));
            rig.Pool.ClaimPartition(new int3(beside.x, 1, beside.y));
            int fillers = (Draw + 2).SquareSize() - 1; // the pool's size, as in ChunkPool, without that chunk
            for (int i = 0; i < fillers; i++) rig.Pool.ClaimPartition(new int3(-60 - i % 10, 0, i / 10));
            Assert.AreEqual(0, evicted.Count, "the pool is full, but holds every chunk");

            FrameBudget budget = cut ? ItemsPerFrame(1) : null;
            for (int i = 0; i < MaxUpdates; i++){
                budget?.BeginFrame();
                rig.MeshHandler.Update(focus, budget);
                yield return null;
                if (evicted.Count > 0 && !PlayModeFixtures.GetPrivateField<bool>(rig.MeshHandler, "_dispatching")) break;
            }

            Assert.AreEqual(beside, evicted[0], "the first claim evicted the chunk beside the focus");
            Assert.Greater(evicted.Count, 1, "and a later one a chunk of the batch itself");
            Assert.AreEqual(0, rig.Requested.Count, "every partition of the batch lies beside an unloaded chunk");

            for (int i = 0; i < fillers; i++) rig.Pool.TryReclaimChunk(new int2(-60 - i % 10, i / 10));
            foreach (int2 chunk in evicted)
                if (math.cmax(math.abs(chunk)) <= Grid && !rig.Manager.IsChunkLoaded(chunk)) rig.LoadChunk(chunk, PartitionHeight);
            // An unload takes the light of its neighbours, which the light stage of the game gives back
            for (int x = -Grid; x <= Grid; x++)
            for (int z = -Grid; z <= Grid; z++){
                Assert.IsTrue(rig.Manager.TryGetChunk(new int2(x, z), out Chunk chunk), $"chunk ({x}, {z}) is loaded");
                if (!chunk.LightReady) rig.Manager.ApplyLight(new int2(x, z), new ChunkLightData(16), out _);
            }

            evicted.Clear();
            yield return rig.MeshUntilAsleep(rig.FocusAt(1), budget);
            Assert.AreEqual(0, evicted.Count, "the pool has room now");
            AssertEveryPartitionOnce(rig, 0, 0);
        }

        /// <summary>One GPU build per partition of the window's layers, all of them active, no flag left.</summary>
        private static void AssertEveryPartitionOnce(MeshRig rig, int fromLayer, int toLayer){
            for (int x = -Draw; x <= Draw; x++)
            for (int z = -Draw; z <= Draw; z++)
            for (int y = fromLayer; y <= toLayer; y++){
                int3 pos = new(x, y, z);
                rig.Requests.TryGetValue(pos, out int requests);
                Assert.AreEqual(1, requests, $"GPU builds requested for {pos}");
                Assert.IsTrue(rig.Pool.IsPartitionActive(pos), $"{pos} is active");
                Assert.IsFalse(rig.Manager.ShouldReMesh(pos), $"{pos} is flagged, but nothing changed");
            }
        }
    }
}
