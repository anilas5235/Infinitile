using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Render;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using static Engine.Scripts.Utils.VoxelConstants;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The point counts of a partition build come back from the GPU whenever it is done, and Unity gives a finished
    ///     read-back up a frame later. They must be there all the same when nobody asked for them in that frame.
    /// </summary>
    public class ReadBackTests{
        private ChunkIntervalStore _store;
        private PointBuilderHandler _handler;
        private PartitionBuildRequest _request;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        [TearDown]
        public void TearDown(){
            _handler?.Dispose();
            _store?.Dispose();
            _handler = null;
            _store = null;
        }

        /// <summary>A chunk of grass blocks in empty neighbours, ready to be built.</summary>
        private void PrepareGrassChunk(){
            VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
            ComputeShader pointBuilder = VoxelWorld.Instance.Settings.Renderer.pointBuilder;
            _store = new ChunkIntervalStore(18, 18, pointBuilder);
            Dictionary<int2, IntervalRange> voxelLists = new(), lightLists = new();
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++){
                int2 chunk = new(x, z);
                voxelLists[chunk] = Upload(math.all(chunk == 0) ? PlayModeFixtures.Grass : PlayModeFixtures.Air);
                lightLists[chunk] = Upload(0);
            }

            _handler = new PointBuilderHandler(pointBuilder, registry.VoxelRenderDefBuffer, registry.QuadTexPairBuffer);
            _request = new PartitionBuildRequest(new int3(0, 0, 0));
            _request.CollectLists(voxelLists, lightLists);
            Assert.IsTrue(_request.IsValid);
        }

        private IntervalRange Upload(ushort value){
            UnsafeIntervalList<ushort> list = new(1, Allocator.Temp);
            list.AddInterval(value, VoxelsPerChunk);
            IntervalRange range = default;
            _store.Upload(ref range, list);
            list.Dispose();
            return range;
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator CountsNobodyAsksForInTime_AreKept(){
            PrepareGrassChunk();
            _handler.BuildPoints(_request, _store);
            float deadline = Time.realtimeSinceStartup + 10f;
            while (!_handler.IsReadBackDone && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(_handler.TryCompleteBuild(out int[] counts), "asked every frame");
            int[] wanted = (int[])counts.Clone();
            Assert.Greater(wanted[0], 0, "the sides of the chunk are faces");

            _handler.BuildPoints(_request, _store);
            for (int frame = 0; frame < 30; frame++) yield return null;
            yield return Seconds(0.5f);
            Assert.IsTrue(_handler.IsReadBackDone);
            Assert.IsTrue(_handler.TryCompleteBuild(out counts), "nobody asked for half a second");
            CollectionAssert.AreEqual(wanted, counts);
        }

        /// <summary>
        ///     The world's builds are under way while no script runs for some frames: they are drawn all the same, and nothing
        ///     counts as a failed build.
        /// </summary>
        [UnityTest]
        [Timeout(120000)]
        public IEnumerator BuildsUnderWayWhileNoScriptRuns_AreDrawn_WithoutAnError(){
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            yield return WaitForIdle(world);
            int3 focus = world.Focus.Pos;
            HashSet<int3> partitions = new();
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
            for (int y = 0; y < PartitionsPerChunk; y++){
                int3 partition = new(focus.x + x, y, focus.z + z);
                if (world.IsBuilt(partition)) partitions.Add(partition);
            }

            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            try{
                world.RequestPartitionBuild(partitions);
                while (renderer.InFlightBuildCount == 0) yield return null;
                int builds = renderer.InFlightBuildCount;
                PlayerLoop.SetPlayerLoop(Without<Update.ScriptRunBehaviourUpdate>(loop));
                for (int frame = 0; frame < 30; frame++) yield return null;
                yield return Seconds(0.5f); // the GPU is done long before
                Assert.AreEqual(builds, renderer.InFlightBuildCount, "nobody asked meanwhile");
            }
            finally{
                PlayerLoop.SetPlayerLoop(loop);
            }

            yield return WaitForIdle(world); // a failed build logs an error, which fails the test
            while (renderer.InFlightBuildCount > 0) yield return null;
            Assert.IsEmpty(PlayModeFixtures.GetPrivateField<Dictionary<int3, int>>(renderer, "_failedBuilds"));
        }

        /// <summary>A read-back that really failed still says so, and the next build is not held back by it.</summary>
        [UnityTest]
        [Timeout(120000)]
        public IEnumerator AReadBackThatFailed_SaysSo_AndTheNextOneCounts(){
            PrepareGrassChunk();
            _handler.BuildPoints(_request, _store);
            AsyncGPUReadback.WaitAllRequests();
            yield return Seconds(0.1f);
            AsyncGPUReadbackRequest failed = default;
            Assert.IsTrue(failed.hasError);
            _handler.ReadBackEnded(failed);
            Assert.IsTrue(_handler.IsReadBackDone);
            Assert.IsFalse(_handler.TryCompleteBuild(out int[] counts));
            CollectionAssert.AreEqual(new int[counts.Length], counts);

            _handler.BuildPoints(_request, _store);
            Assert.IsFalse(_handler.IsReadBackDone);
            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(_handler.IsReadBackDone);
            Assert.IsTrue(_handler.TryCompleteBuild(out counts));
            Assert.Greater(counts[0], 0);
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator ABuildWithItsReadBack_DoesNotAllocate(){
            PrepareGrassChunk();
            void Build(){
                _handler.BuildPoints(_request, _store);
                AsyncGPUReadback.WaitAllRequests();
                _handler.TryCompleteBuild(out _);
            }

            Build();
            yield return null;
            Assert.That(Build, Is.Not.AllocatingGCMemory());
        }

        /// <summary>The loop without one of its systems.</summary>
        private static PlayerLoopSystem Without<T>(PlayerLoopSystem loop){
            if (loop.subSystemList == null) return loop;
            List<PlayerLoopSystem> kept = new();
            foreach (PlayerLoopSystem system in loop.subSystemList)
                if (system.type != typeof(T)) kept.Add(Without<T>(system));
            loop.subSystemList = kept.ToArray();
            return loop;
        }

        private static IEnumerator Seconds(float seconds){
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        private static IEnumerator WaitForIdle(VoxelWorld world){
            float deadline = Time.realtimeSinceStartup + 90f;
            while (!world.PipelineIdle){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the world did not get ready");
                yield return null;
            }
        }
    }
}
