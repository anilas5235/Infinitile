using System;
using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Render;
using Engine.Scripts.Settings;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What the game does when something does not work: a world that cannot be built leaves a page with the reason and
    ///     Quit instead of an empty sky, a chunk that always fails is tried a few times and left out while the rest of the
    ///     world loads, and a player who waits too long for the ground is told so. The player and the HUD live in the game
    ///     assembly, so the test reaches them by name.
    /// </summary>
    public class WorldFailureTests{
        private const float Timeout = 120f;

        private MonoBehaviour _manager;
        private VisualElement _hud;
        private Action _restore; // the settings asset outlives a test that stops half-way

        [TearDown]
        public void PutTheSettingsBack(){
            _restore?.Invoke();
            _restore = null;
        }

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            yield return FindTheGame();
            yield return WaitFor(PlayModeFixtures.SchedulerSleeping, "the world was not built");
            yield return WaitFor(() => PlayerEnabled, "the player was not ready");
        }

        // ── No world ─────────────────────────────────────────────────────────

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AWorldThatCannotStart_LeavesAPageWithTheReason_AndTheNextStartWorks([Values("world", "renderer")] string part){
            VoxelEngineSettings settings = VoxelWorld.Instance.Settings;
            WorldGenSettings worldGen = settings.WorldGen;
            ComputeShader culling = settings.Renderer.pageCulling;
            _restore = () => {
                settings.WorldGen = worldGen;
                settings.Renderer.pageCulling = culling;
            };
            if (part == "world") settings.WorldGen = null;
            else settings.Renderer.pageCulling = null;
            LogAssert.Expect(LogType.Error, new Regex("The world could not be built: "));
            yield return LoadScene();
            yield return AssertOnlyThePageIsLeft();
            if (part == "world") StringAssert.Contains("a WorldGenSettings asset must be assigned", WorldFailure.Reason);
            PutTheSettingsBack();
            yield return AssertTheNextStartWorks();
        }

        /// <summary>A change of the draw distance that fails, and then the way back fails too.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AChangeOfTheDrawDistanceWithNoWayBack_LeavesThePage(){
            VoxelWorld world = VoxelWorld.Instance;
            world.DrawDistanceRebuilding += () => throw new InvalidOperationException("no memory (this error belongs to the test)");
            LogAssert.Expect(LogType.Error, new Regex("could not be built at draw distance 4"));
            LogAssert.Expect(LogType.Error, new Regex("The world could not be built: "));
            Assert.IsFalse(world.ChangeDrawDistance(4));
            yield return AssertOnlyThePageIsLeft();
            StringAssert.StartsWith("no memory", WorldFailure.Reason);
            yield return AssertTheNextStartWorks();
        }

        private IEnumerator AssertOnlyThePageIsLeft(){
            Assert.IsTrue(WorldFailure.Happened);
            Assert.IsFalse(VoxelWorld.Instance && VoxelWorld.Instance.isActiveAndEnabled, "the world is off");
            yield return FindTheGame();
            // Any further error in these frames fails the test: nothing may go on as if there were a world
            for (int i = 0; i < 60; i++) yield return null;
            Assert.IsTrue(Shown("failed"), "the page is there");
            Assert.AreEqual(WorldFailure.Reason, _hud.Q<Label>("failed-reason").text);
            Assert.IsTrue(_hud.Q<Button>("failed-quit").enabledInHierarchy);
            Assert.AreEqual(CursorLockMode.None, UnityEngine.Cursor.lockState, "Quit can be clicked");
            Assert.IsFalse(PlayerEnabled);
        }

        private IEnumerator AssertTheNextStartWorks(){
            yield return LoadScene();
            Assert.IsFalse(WorldFailure.Happened, "forgotten");
            yield return PlayModeFixtures.LoadGameScene();
            yield return FindTheGame();
            yield return WaitFor(() => PlayerEnabled, "the player was not ready in the new world");
            Assert.IsFalse(Shown("failed"));
        }

        private static IEnumerator LoadScene(){
            AsyncOperation load = SceneManager.LoadSceneAsync(PlayModeFixtures.SceneName, LoadSceneMode.Single);
            Assert.IsNotNull(load);
            while (!load.isDone) yield return null;
            yield return null;
        }

        // ── Chunks and partitions that fail ──────────────────────────────────

        /// <summary>
        ///     A chunk whose job gives nothing is tried three times with one line in the log. Then the stages go to sleep, and
        ///     it comes back once the focus has been away.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AChunkThatAlwaysFails_IsLeftOut_AndComesBackLater(){
            VoxelWorld world = VoxelWorld.Instance;
            ChunkScheduler jobs = world.Scheduler.DataJobs;
            int2 lost = world.Focus.Pos.xz + new int2(2, 1);
            int tries = 0, loaded = world.ChunkManager.ChunkCount();
            jobs.LosesResult = position => {
                if (!position.Equals(lost)) return false;
                tries++;
                return true;
            };
            try{
                LogAssert.Expect(LogType.Error, new Regex($"Chunk {lost.x}, {lost.y} could not be generated"));
                Assert.IsTrue(world.ChunkManager.UnloadChunk(lost));
                Assert.IsTrue(world.ChunkManager.UnloadChunk(lost + new int2(3, 0)), "one beside it, which works");
                yield return WaitFor(() => jobs.GaveUp(lost) && world.Scheduler.Idle, "the stages did not come to rest");
                for (int i = 0; i < 30; i++) yield return null;
                Assert.AreEqual(ChunkScheduler.MaxTries, tries);
                Assert.IsFalse(world.ChunkManager.IsChunkLoaded(lost));
                Assert.AreEqual(loaded - 1, world.ChunkManager.ChunkCount(), "all the others are there");
                Assert.IsTrue(world.CouldNotLoad(BlockIn(lost + new int2(1, 1))), "a neighbour gets no light");
                Assert.IsTrue(world.CouldNotLoad(BlockIn(lost + new int2(2, 0))), "so the next one gets no mesh");
                Assert.IsFalse(world.CouldNotLoad(BlockIn(lost + new int2(3, 0))));
            }
            finally{
                jobs.LosesResult = null;
            }

            ComeBack(world, lost);
            yield return WaitFor(() => world.ChunkManager.IsChunkLoaded(lost), "the chunk did not come back");
            Assert.IsFalse(world.CouldNotLoad(BlockIn(lost)));
        }

        /// <summary>An error while the chunk is handed on (its upload): out of the store again, and generated anew.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AChunkThatCannotBeHandedOn_IsMadeAnew(){
            VoxelWorld world = VoxelWorld.Instance;
            int2 position = world.Focus.Pos.xz + new int2(-2, 1);
            int errors = 0;
            void FailOnce(Engine.Scripts.Data.Chunk chunk){
                if (!chunk.Position.Equals(position) || errors++ > 0) return;
                throw new InvalidOperationException("no memory (this error belongs to the test)");
            }

            world.ChunkDataReady += FailOnce;
            try{
                LogAssert.Expect(LogType.Error, new Regex($"Chunk {position.x}, {position.y} could not be generated"));
                Assert.IsTrue(world.ChunkManager.UnloadChunk(position));
                yield return WaitFor(() => errors == 2 && world.Scheduler.Idle, "the chunk was not made a second time");
                Assert.IsTrue(world.ChunkManager.IsChunkLoaded(position));
                Assert.IsFalse(world.Scheduler.DataJobs.GaveUp(position));
            }
            finally{
                world.ChunkDataReady -= FailOnce;
            }
        }

        /// <summary>Light that does not reach the renderer is sent by nobody again: the chunk is made anew.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AChunkWhoseLightCannotBeHandedOn_IsMadeAnew(){
            VoxelWorld world = VoxelWorld.Instance;
            int2 position = world.Focus.Pos.xz + new int2(1, -2);
            int errors = 0, unloads = 0;
            void FailOnce(Engine.Scripts.Data.Chunk chunk){
                if (!chunk.Position.Equals(position) || errors++ > 0) return;
                throw new InvalidOperationException("no memory (this error belongs to the test)");
            }

            void Count(int2 chunk) => unloads += chunk.Equals(position) ? 1 : 0;
            world.ChunkLightChanged += FailOnce;
            world.ChunkManager.OnChunkUnloaded += Count;
            try{
                LogAssert.Expect(LogType.Error, new Regex($"Chunk {position.x}, {position.y} could not be generated"));
                Assert.IsTrue(world.ChunkManager.UnloadChunk(position));
                yield return WaitFor(() => errors >= 2 && world.Scheduler.Idle, "the chunk was not lit a second time");
                Assert.AreEqual(2, unloads, "by the test, and after the error");
                Assert.IsTrue(world.ChunkManager.TryGetChunk(position, out Engine.Scripts.Data.Chunk made) && made.LightReady);
            }
            finally{
                world.ChunkLightChanged -= FailOnce;
                world.ChunkManager.OnChunkUnloaded -= Count;
            }
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator APartitionWhoseBuildFails_IsTriedThreeTimes_WithOneLine(){
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            int3 partition = new(5000, 3, 5000); // nobody else asks for it
            LogAssert.Expect(LogType.Error, new Regex("Partition 5000, 3, 5000 could not be built"));
            var retries = PlayModeFixtures.GetPrivateField<System.Collections.Generic.List<(int3, float)>>(renderer, "_retries");
            var failed = PlayModeFixtures.GetPrivateMethod(typeof(VoxelWorldRenderer), "BuildFailed");
            for (int i = 1; i <= 4; i++){
                failed.Invoke(renderer, new object[]{ partition, "this error belongs to the test" });
                Assert.AreEqual(i < 3 ? 1 : 0, retries.Count, "waits for another try after {0}", i);
                if (i == 1){
                    yield return Seconds(0.3f);
                    Assert.AreEqual(1, retries.Count, "not at once");
                }

                yield return Seconds(1.2f);
                Assert.AreEqual(0, retries.Count, "it had its turn");
            }

            PlayModeFixtures.GetPrivateField<System.Collections.Generic.Dictionary<int3, int>>(renderer, "_failedBuilds").Clear();
        }

        // ── A long wait ──────────────────────────────────────────────────────

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator APlayerWhoWaitsLong_IsTold_AndNotForAShortWait(){
            // ready and not holding, so nothing lets it go again
            _manager.SendMessage("DisablePlayer");
            yield return Seconds(1f);
            Assert.IsFalse(Shown("waiting"), "a usual wait says nothing");
            yield return Seconds(4f);
            Assert.IsTrue(Shown("waiting"));
            Assert.AreEqual("Loading the world", _hud.Q<Label>("waiting").text);
            _manager.SendMessage("EnablePlayer");
            yield return Seconds(0.5f);
            Assert.IsFalse(Shown("waiting"));
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator APlayerWhoseGroundFailed_IsToldAtOnce_AndGoesOnWhenItComes(){
            VoxelWorld world = VoxelWorld.Instance;
            int2 ground = WorldToChunkPos((int3)math.floor((float3)_manager.transform.position));
            world.Scheduler.DataJobs.LosesResult = position => position.Equals(ground);
            try{
                LogAssert.Expect(LogType.Error, new Regex($"Chunk {ground.x}, {ground.y} could not be generated"));
                Assert.IsTrue(world.ChunkManager.UnloadChunk(ground));
                _manager.SendMessage("HoldUntilGrounded");
                yield return WaitFor(() => world.Scheduler.DataJobs.GaveUp(ground), "the chunk was not given up");
                yield return Seconds(0.5f);
                Assert.IsFalse(PlayerEnabled);
                Assert.IsTrue(Shown("waiting"));
                Assert.AreEqual("This place could not be loaded", _hud.Q<Label>("waiting").text);
            }
            finally{
                world.Scheduler.DataJobs.LosesResult = null;
            }

            ComeBack(world, ground);
            yield return WaitFor(() => PlayerEnabled, "the player was not released");
            yield return Seconds(0.5f);
            Assert.IsFalse(Shown("waiting"));
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private static void ComeBack(VoxelWorld world, int2 chunk){
            world.Scheduler.DataJobs.ForgetFailures(chunk + 1000, 10); // the focus was far away
            world.Scheduler.FocusUpdate(world.Focus);
        }

        private static int3 BlockIn(int2 chunk){
            return new int3(chunk.x * ChunkWidth + 3, 100, chunk.y * ChunkDepth + 3);
        }

        private IEnumerator FindTheGame(){
            yield return null;
            _manager = Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None).First(b => b.GetType().Name == "PlayerManager");
            _hud = Object.FindObjectsByType<UIDocument>(FindObjectsSortMode.None).Select(d => d.rootVisualElement?.Q("hud")).First(h => h != null);
        }

        private bool PlayerEnabled => (bool)_manager.GetType().GetProperty("PlayerEnabled").GetValue(_manager);

        private bool Shown(string element) => _hud.Q(element).style.display == DisplayStyle.Flex;

        private static IEnumerator Seconds(float seconds){
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        private static IEnumerator WaitFor(Func<bool> done, string message){
            float deadline = Time.realtimeSinceStartup + Timeout;
            while (!done()){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail(message);
                yield return null;
            }
        }
    }
}
