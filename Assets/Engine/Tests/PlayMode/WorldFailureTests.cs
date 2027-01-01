using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Render;
using Engine.Scripts.Settings;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using UI;
using Unity.Mathematics;
using UnityEngine;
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

        /// <summary>The old world does not come down: with an error that passes the world is there again, else there is the page.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AWorldThatDoesNotComeDown_IsBuiltAgain_OrLeavesThePage([Values(false, true)] bool always){
            VoxelWorld world = VoxelWorld.Instance;
            int before = world.DrawDistance, evicted = 0;
            world.ChunkEvicted += _ => {
                if (evicted++ == 0 || always) throw new InvalidOperationException("no memory (this error belongs to the test)");
            };
            LogAssert.Expect(LogType.Error, new Regex("could not be built at draw distance 4"));
            if (always){
                LogAssert.Expect(LogType.Error, new Regex("The world could not be built: "));
                LogAssert.Expect(LogType.Error, new Regex("A part of the old world could not be released"));
            }

            Assert.IsFalse(world.ChangeDrawDistance(4));
            if (always){
                yield return AssertOnlyThePageIsLeft();
                yield return AssertTheNextStartWorks();
                yield break;
            }

            Assert.IsFalse(WorldFailure.Happened);
            Assert.AreEqual(before, world.DrawDistance);
            yield return WaitFor(() => PlayModeFixtures.SchedulerSleeping() && PlayerEnabled, "the world was not built again");
        }

        private IEnumerator AssertOnlyThePageIsLeft(){
            Assert.IsTrue(WorldFailure.Happened);
            Assert.IsFalse(VoxelWorld.Instance && VoxelWorld.Instance.isActiveAndEnabled, "the world is off");
            yield return FindTheGame();
            // Any further error in these frames fails the test: nothing may go on as if there were a world
            for (int i = 0; i < 60; i++) yield return null;
            Assert.IsTrue(Shown("failed"), "the page is there");
            Assert.AreEqual(WorldFailure.Reason, _hud.Q<Label>("failed-reason").text);
            Assert.IsTrue(_hud.Q<Button>("failed-leave").enabledInHierarchy);
            Assert.AreEqual(CursorLockMode.None, UnityEngine.Cursor.lockState, "the button can be clicked");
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
            AsyncOperation load = GameScene.Load();
            Assert.IsNotNull(load);
            while (!load.isDone) yield return null;
            yield return null;
        }

        // ── Chunks and partitions that fail ──────────────────────────────────

        /// <summary>
        ///     A chunk whose job gives nothing is tried three times, a second apart, with a line in the log for the first failure
        ///     and one for the last. Then the stages go to sleep, and it comes back once the focus has been away.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AChunkThatAlwaysFails_IsLeftOut_AndComesBackLater(){
            VoxelWorld world = VoxelWorld.Instance;
            ChunkScheduler jobs = world.Scheduler.DataJobs;
            int2 lost = world.Focus.Pos.xz + new int2(2, 1);
            int tries = 0, loaded = world.ChunkManager.ChunkCount();
            float last = float.NegativeInfinity, shortest = float.PositiveInfinity; // between two tries
            jobs.LosesResult = position => {
                if (!position.Equals(lost)) return false;
                tries++;
                shortest = math.min(shortest, Time.unscaledTime - last);
                last = Time.unscaledTime;
                return true;
            };
            try{
                ExpectItIsLeftOut(lost);
                Assert.IsTrue(world.ChunkManager.UnloadChunk(lost));
                Assert.IsTrue(world.ChunkManager.UnloadChunk(lost + new int2(3, 0)), "one beside it, which works");
                yield return WaitFor(() => jobs.GaveUp(lost) && world.Scheduler.Idle, "the stages did not come to rest");
                for (int i = 0; i < 30; i++) yield return null;
                Assert.AreEqual(ChunkScheduler.MaxTries, tries);
                Assert.GreaterOrEqual(shortest, 0.99f, "a short disturbance does not use up all tries");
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

        /// <summary>
        ///     An error while the chunk is handed on (its upload): out of the store again, and generated anew. Three such errors with
        ///     a chunk that works in between are not three failures in a row.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AChunkThatCannotBeHandedOn_IsMadeAnew(){
            VoxelWorld world = VoxelWorld.Instance;
            int2 position = world.Focus.Pos.xz + new int2(-2, 1);
            int handedOn = 0;
            void FailEverySecond(Engine.Scripts.Data.Chunk chunk){
                if (!chunk.Position.Equals(position) || handedOn++ % 2 == 1) return;
                throw new InvalidOperationException("no memory (this error belongs to the test)");
            }

            world.ChunkDataReady += FailEverySecond;
            try{
                for (int time = 1; time <= ChunkScheduler.MaxTries; time++){
                    ExpectAnotherTry(position);
                    Assert.IsTrue(world.ChunkManager.UnloadChunk(position));
                    int wanted = 2 * time;
                    yield return WaitFor(() => handedOn == wanted && world.Scheduler.Idle, "the chunk was not made a second time");
                    Assert.IsTrue(world.ChunkManager.IsChunkLoaded(position));
                }
            }
            finally{
                world.ChunkDataReady -= FailEverySecond;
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
                ExpectAnotherTry(position);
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

        /// <summary>
        ///     The light of four chunks beside each other is lost. Each loss uses up the frame's budget, so the light step is cut after
        ///     the first, and the unload of that chunk finishes the step with the others.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator ChunksThatLoseTheirLightTogether_AreAllMadeAnew(){
            VoxelWorld world = VoxelWorld.Instance;
            int2 corner = world.Focus.Pos.xz + new int2(1, 1);
            int2[] four ={ corner, corner + new int2(1, 0), corner + new int2(0, 1), corner + new int2(1, 1) };
            HashSet<int2> lost = new();
            int whileUnloading = 0;
            bool unloading = false;
            void FailOnce(Engine.Scripts.Data.Chunk chunk){
                if (!four.Contains(chunk.Position) || !lost.Add(chunk.Position)) return;
                if (unloading) whileUnloading++;
                System.Threading.Thread.Sleep(10);
                throw new InvalidOperationException("no memory (this error belongs to the test)");
            }

            // The world asks for the running light step before it takes a chunk out of the store
            Action before = () => unloading = true, after = () => unloading = false;
            world.ChunkLightChanged += FailOnce;
            world.ChunkManager.LightJobReading = before + world.ChunkManager.LightJobReading + after;
            try{
                foreach (int2 _ in four) LogAssert.Expect(LogType.Error, new Regex("Chunk .* failed, it is tried again")); // in any order
                foreach (int2 chunk in four) Assert.IsTrue(world.ChunkManager.UnloadChunk(chunk));
                yield return WaitFor(() => lost.Count == 4 && world.Scheduler.Idle, "the chunks were not lit again");
                Assert.Greater(whileUnloading, 0, "the case this test is for: light lost inside the unload of another chunk");
                foreach (int2 chunk in four)
                    Assert.IsTrue(world.ChunkManager.TryGetChunk(chunk, out Engine.Scripts.Data.Chunk made) && made.LightReady);
            }
            finally{
                world.ChunkLightChanged -= FailOnce;
                world.ChunkManager.LightJobReading -= before;
                world.ChunkManager.LightJobReading -= after;
            }
        }

        /// <summary>A build that fails once is drawn after the second try; one that always fails is left alone after the third.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator APartitionWhoseBuildFails_IsTriedAgain_ThreeTimesInAll([Values(false, true)] bool always){
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            int3 partition = WorldToPartitionPos((int3)math.floor((float3)_manager.transform.position) - new int3(0, 2, 0));
            Assert.IsTrue(world.IsBuilt(partition));
            var failures = PlayModeFixtures.GetPrivateField<Dictionary<int3, int>>(renderer, "_failedBuilds");
            string name = $"Partition {partition.x}, {partition.y}, {partition.z}";
            int tries = 0;
            float last = float.NegativeInfinity, shortest = float.PositiveInfinity;
            renderer.FailsBuild = position => {
                if (!position.Equals(partition)) return false;
                shortest = math.min(shortest, Time.unscaledTime - last);
                last = Time.unscaledTime;
                return tries++ == 0 || always;
            };
            try{
                LogAssert.Expect(LogType.Error, new Regex($"{name} could not be built, it is tried again"));
                if (always) LogAssert.Expect(LogType.Error, new Regex($"{name} is left out after 3 tries"));
                int wanted = always ? VoxelWorldRenderer.MaxBuildTries : 2;
                world.RequestPartitionBuild(new HashSet<int3>{ partition });
                yield return WaitFor(() => tries == wanted, "it was not tried again");
                yield return Seconds(1.5f);
                Assert.AreEqual(wanted, tries, "no try after that");
                Assert.GreaterOrEqual(shortest, 0.99f, "a second between two tries");
                Assert.AreEqual(always, failures.ContainsKey(partition), "the count ends when it is drawn");
            }
            finally{
                renderer.FailsBuild = null;
            }

            world.RequestPartitionBuild(new HashSet<int3>{ partition });
            yield return WaitFor(() => !failures.ContainsKey(partition), "a new request did not draw it");
        }

        // ── A long wait ──────────────────────────────────────────────────────

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator APlayerWhoWaitsLong_IsTold_AndNotForAShortWait(){
            // ready and not holding, so nothing lets it go again
            _manager.SendMessage("DisablePlayer");
            yield return null;
            System.Threading.Thread.Sleep(4500);
            yield return Seconds(1f);
            Assert.IsFalse(Shown("waiting"), "a usual wait says nothing, and one long frame is no long wait");
            yield return Seconds(4f);
            Assert.IsTrue(Shown("waiting"));
            Assert.AreEqual("Loading the world", _hud.Q<Label>("waiting").text);
            _manager.SendMessage("EnablePlayer");
            yield return Seconds(0.5f);
            Assert.IsFalse(Shown("waiting"));
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator LostEdits_AreTold_AndAnOpenMenuDoesNotUseUpTheTime(){
            HudController hud = Object.FindAnyObjectByType<HudController>();
            hud.ShowLost = 1.5f;
            hud.SendMessage("SetMenu", true);
            VoxelWorld.Instance.Kept.LostAt = Time.unscaledTime;
            yield return Seconds(2.5f);
            Assert.IsFalse(Shown("waiting"), "the menu hides it");
            hud.SendMessage("SetMenu", false);
            yield return Seconds(0.7f);
            Assert.IsTrue(Shown("waiting"));
            Assert.AreEqual("Too much was changed: the oldest edits are lost", _hud.Q<Label>("waiting").text);
            yield return Seconds(1.8f);
            Assert.IsFalse(Shown("waiting"), "it goes");

            VoxelWorld.Instance.Kept.LostAt = Time.unscaledTime;
            yield return Seconds(0.5f);
            Assert.IsTrue(Shown("waiting"), "more were lost");
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator APlayerWhoseGroundFailed_IsToldAtOnce_AndGoesOnWhenItComes([Values(true, false)] bool held){
            VoxelWorld world = VoxelWorld.Instance;
            int2 ground = WorldToChunkPos((int3)math.floor((float3)_manager.transform.position));
            world.Scheduler.DataJobs.LosesResult = position => position.Equals(ground);
            try{
                ExpectItIsLeftOut(ground);
                Assert.IsTrue(world.ChunkManager.UnloadChunk(ground));
                if (held) _manager.SendMessage("HoldUntilGrounded"); // else the ground goes away under a walking player
                yield return WaitFor(() => world.Scheduler.DataJobs.GaveUp(ground), "the chunk was not given up");
                yield return Seconds(0.5f);
                Assert.AreEqual(!held, PlayerEnabled);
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

        private static void ExpectAnotherTry(int2 chunk){
            LogAssert.Expect(LogType.Error, new Regex($"Chunk {chunk.x}, {chunk.y} failed, it is tried again"));
        }

        private static void ExpectItIsLeftOut(int2 chunk){
            ExpectAnotherTry(chunk);
            LogAssert.Expect(LogType.Error, new Regex($"Chunk {chunk.x}, {chunk.y} is left out after {ChunkScheduler.MaxTries} tries"));
        }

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
