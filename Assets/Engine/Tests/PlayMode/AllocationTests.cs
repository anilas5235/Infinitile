using System;
using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Render;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using static Engine.Scripts.Utils.VoxelConstants;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     Smoke test (scene loads, terrain around the focus becomes collidable, no errors) and the allocation
    ///     rule: the per-frame engine step allocates no managed memory during flight.
    /// </summary>
    public class AllocationTests{
        private const int FlightFrames = 300;
        // A fixed distance per frame, not speed * deltaTime: headless frames are too short to move the focus far.
        // 300 * 0.5 units cross several chunk borders, so new chunks load during flight.
        private const float FlightStepPerFrame = 0.5f;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            // The flight switches the player off: the next test gets the scene as it ships
            yield return PipelineThroughputTests.FreshSceneAfterFlight();
        }

        private static bool FocusColumnCollidable(VoxelWorld world){
            int3 focus = world.Focus.Pos;
            for (int y = 0; y < PartitionsPerChunk; y++)
                if (world.IsCollidable(new int3(focus.x, y, focus.z))) return true;
            return false;
        }

        internal static IEnumerator WaitForFocusColumn(VoxelWorld world, float timeoutSeconds, bool failOnTimeout){
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!FocusColumnCollidable(world)){
                if (Time.realtimeSinceStartup > deadline){
                    if (failOnTimeout) Assert.Fail($"no collidable partition around the focus after {timeoutSeconds}s");
                    yield break;
                }

                yield return null;
            }
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator SampleScene_GeneratesAndMeshesAroundFocus_WithoutErrors(){
            // The game scene reaches a playable state within 30 s and logs no warnings or errors on the way. Plain
            // log lines do not count: the renderer may still build the partitions an earlier test left queued (the
            // scheduler sleeps before the GPU builds are done) and reports the growth of its render buffers.
            List<string> problems = new();

            void CollectProblem(string condition, string stackTrace, LogType type){
                if (type != LogType.Log) problems.Add($"[{type}] {condition}");
            }

            Application.logMessageReceived += CollectProblem;
            try{
                VoxelWorld world = VoxelWorld.Instance;
                yield return WaitForFocusColumn(world, 30f, true);
                Assert.Greater(world.ChunkManager.ChunkCount(), 0);
            }
            finally{
                Application.logMessageReceived -= CollectProblem;
            }

            Assert.IsEmpty(problems, string.Join("\n", problems));
        }

        internal static IEnumerator WaitForSteadyState(VoxelEngineScheduler scheduler, float timeoutSeconds){
            // Measure the steady state: the world around the focus is generated, meshed and collided, so every
            // handler sleeps once. One-time warm-up work (first job schedules, render buffer growth) is over.
            DataJobStateHandler data = PlayModeFixtures.GetPrivateField<DataJobStateHandler>(scheduler, "_dataJobHandler");
            MeshJobStateHandler mesh = PlayModeFixtures.GetPrivateField<MeshJobStateHandler>(scheduler, "_meshJobHandler");
            ColliderJobStateHandler collider =
                PlayModeFixtures.GetPrivateField<ColliderJobStateHandler>(scheduler, "_colliderJobHandler");
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!(data.Sleeping && mesh.Sleeping && collider.Sleeping)){
                if (Time.realtimeSinceStartup > deadline)
                    Assert.Fail($"the scheduler did not reach a steady state within {timeoutSeconds}s");
                yield return null;
            }
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator EngineStep_DoesNotAllocateDuringFlight(){
            // Scheduler update, renderer update and buffer rebuild must not allocate managed memory while the focus
            // flies through loaded and loading terrain.
            yield return FlightDoesNotAllocate(120f);
        }

        /// <summary>
        ///     The flight of <see cref="EngineStep_DoesNotAllocateDuringFlight" /> in the loaded world, whatever its
        ///     draw distance: waits for the steady state, flies <see cref="FlightFrames" /> frames along +x and
        ///     asserts that no engine step allocated.
        /// </summary>
        internal static IEnumerator FlightDoesNotAllocate(float steadyStateTimeoutSeconds){
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            Assert.IsNotNull(renderer, "VoxelWorldRenderer missing in scene");
            yield return WaitForFocusColumn(world, 45f, false);

            VoxelEngineScheduler scheduler = PlayModeFixtures.GetPrivateField<VoxelEngineScheduler>(world, "_scheduler");
            yield return WaitForSteadyState(scheduler, steadyStateTimeoutSeconds);
            Transform focus = PlayModeFixtures.GetPrivateField<Transform>(world, "focus");
            Action rendererUpdate = (Action)Delegate.CreateDelegate(typeof(Action), renderer,
                PlayModeFixtures.GetPrivateMethod(typeof(VoxelWorldRenderer), "Update"));
            Action rendererLateUpdate = (Action)Delegate.CreateDelegate(typeof(Action), renderer,
                PlayModeFixtures.GetPrivateMethod(typeof(VoxelWorldRenderer), "LateUpdate"));

            TestDelegate engineStep = () => {
                scheduler.ScheduleUpdate(world.Focus);
                rendererUpdate();
                rendererLateUpdate();
            };

            int allocatingFrames = 0;
            int firstAllocatingFrame = -1;
            Transform body = PipelineThroughputTests.FlightBody(focus);
            Vector3 start = body.position;
            for (int frame = 0; frame < FlightFrames; frame++){
                body.position += new Vector3(FlightStepPerFrame, 0f, 0f);
                try{
                    Assert.That(engineStep, Is.Not.AllocatingGCMemory());
                }
                catch (AssertionException){
                    allocatingFrames++;
                    if (firstAllocatingFrame < 0) firstAllocatingFrame = frame;
                }

                yield return null;
            }

            Debug.Log($"flight covered {(focus.position - start).magnitude:0} units; {allocatingFrames}/{FlightFrames} frames allocated");
            // How full the shared interval store got.
            IntervalPages pages = PlayModeFixtures.GetPrivateField<ChunkIntervalStore>(renderer, "_intervalStore").Pages;
            Debug.Log($"interval store: {pages.UsedPageCount} pages used, peak {pages.PeakUsedPageCount} of {pages.PageCount}");
            Assert.Greater((focus.position - start).magnitude, ChunkWidth, "the flight must cross a chunk border");
            Assert.AreEqual(0, allocatingFrames,
                $"{allocatingFrames} of {FlightFrames} frames allocated managed memory (first at frame {firstAllocatingFrame})");
        }

        [UnityTest]
        public IEnumerator FocusUpdate_DoesNotAllocate(){
            // Allocation rule for the state handlers: re-prioritising the queues on a focus change must not allocate.
            VoxelWorld world = VoxelWorld.Instance;
            VoxelEngineScheduler scheduler = PlayModeFixtures.GetPrivateField<VoxelEngineScheduler>(world, "_scheduler");
            // The rule holds for the built world: while a fresh one builds, the queues still grow to their size
            yield return WaitForSteadyState(scheduler, 120f);
            PriorityUtil.Focus original = world.Focus;
            PriorityUtil.Focus shifted = new(original.Pos + new int3(1, 0, 0), original.Forward);
            try{
                Assert.That(() => scheduler.FocusUpdate(shifted), Is.Not.AllocatingGCMemory());
            }
            finally{
                scheduler.FocusUpdate(original);
            }

            yield return null;
        }
    }
}
