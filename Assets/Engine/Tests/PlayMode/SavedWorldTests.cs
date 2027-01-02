using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using Engine.Scripts.Render;
using Engine.Scripts.World;
using NUnit.Framework;
using Player;
using Saves;
using UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Mode = Player.PlayerControllerManager.MovementMode;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     A saved world in the running game, in a folder of the test's own: a new one starts at its dry place, a second visit
    ///     finds the player, its view, its way to move and the time of day as they were, a save that fails says so and loses
    ///     nothing, and without a session the disk stays untouched.
    /// </summary>
    [Category(PlayModeTestTiers.Saves)]
    public class SavedWorldTests{
        private const float Timeout = 120f;
        private const int Small = 2;

        private string _saves;
        private PlayerManager _player;
        private DayNightCycle _day;

        [UnitySetUp]
        public IEnumerator SetUp(){
            _saves = Path.Combine(Path.GetTempPath(), "infinitile-tests-" + Guid.NewGuid().ToString("N"));
            yield return PlayModeFixtures.LoadGameScene(drawDistance: Small);
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            bool played = WorldSession.Current != null || WorldFailure.Happened;
            if (WorldSaver.Instance) WorldSaver.Instance.QuitAnyway(); // the scene ends without another save
            if (played) yield return LoadScene(null);
            WorldSession.Current = null;
            if (File.Exists(_saves)) File.Delete(_saves);
            if (Directory.Exists(_saves)) Directory.Delete(_saves, true);
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator ANewWorldStartsAtItsDryPlace_AndAVisitLaterGoesOnWhereItEnded(){
            const int seed = 4242;
            yield return LoadScene(WorldSession.Create(_saves, "Test", seed));
            string folder = WorldSession.Current.Folder;
            Assert.AreEqual(seed, VoxelWorld.Instance.Description.Seed);
            Assert.IsTrue(VoxelWorld.Instance.TryFindStart(out Vector3 dry, out float yaw));
            Assert.AreEqual(dry, WorldSession.Current.World.SpawnFeet);
            Assert.AreEqual(0f, Mathf.DeltaAngle(yaw, _player.transform.eulerAngles.y), 0.1f, "it looks the open way");
            yield return PlayerFree();
            Assert.AreEqual(dry.x, _player.Pose.Feet.x, 0.01f);
            Assert.AreEqual(dry.z, _player.Pose.Feet.z, 0.01f);
            Assert.AreEqual(dry.y, _player.Pose.Feet.y, 1.01f, "on the ground");

            // Somewhere else, flying, looking down, in the evening
            Vector3 feet = dry + new Vector3(3.25f, 20.5f, -6.75f);
            _player.HoldUntilGrounded();
            _player.GetComponent<PlayerBody>().MoveFeetTo(feet);
            _player.GetComponent<PlayerControllerManager>().SwitchMovementMode(Mode.Flying);
            _player.transform.rotation = Quaternion.Euler(0f, 210f, 0f);
            Object.FindFirstObjectByType<LookController>().SetPitch(33f);
            _day.Speed = 0f;
            _day.TimeOfDay = 18.5f;
            yield return PlayerFree();
            yield return null;
            Assert.IsTrue(WorldSaver.Instance.MayQuit(), WorldSaver.Instance.Problem);

            yield return LoadScene(WorldSession.Open(folder));
            Assert.AreEqual(seed, VoxelWorld.Instance.Description.Seed);
            Assert.IsFalse(_player.PlayerEnabled, "held until the ground is there");
            Assert.AreEqual(18.5f, _day.TimeOfDay, 0.05f);
            AssertPose(feet);
            Assert.AreEqual(VoxelPartitionOf(feet), VoxelWorld.Instance.Focus.Pos, "the world loads around the saved place from the start");
            yield return PlayerFree();
            AssertPose(feet);
            Assert.AreEqual(Mode.Flying, _player.GetComponent<PlayerControllerManager>().Mode);

            WorldFile file = WorldFile.Parse(File.ReadAllText(Path.Combine(folder, WorldSession.WorldName)));
            Assert.AreEqual(VoxelWorld.Instance.Settings.WorldGen.SettingsHash(), file.generator.settingsHash);
            Assert.AreEqual(1, file.generator.generatorVersion);
            Assert.IsTrue(File.Exists(Path.Combine(folder, WorldSession.SettingsName)));
        }

        /// <summary>The disk fails while playing: a line says so, quitting asks, and once the disk is back everything is written.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator ASaveThatFails_SaysSo_AndQuittingAsks(){
            WorldSession session = WorldSession.Create(_saves, "Test", 7);
            File.WriteAllText(_saves, "a file stands where the folder should be");
            LogAssert.Expect(LogType.Error, new Regex("could not be saved"));
            yield return LoadScene(session);
            VisualElement hud = Object.FindFirstObjectByType<HudController>().Root;
            yield return WaitFor(() => Shown(hud, "unsaved"), "no line about the failed save");
            Assert.IsFalse(Shown(hud, "quit-ask"));
            yield return PlayerFree();

            // Edits lost at the same time have a line of their own, and both can be read
            VoxelWorld.Instance.Kept.LostAt = Time.unscaledTime;
            yield return WaitFor(() => Shown(hud, "waiting"), "no line about the lost edits");
            yield return null;
            Rect lost = hud.Q("waiting").worldBound, unsaved = hud.Q("unsaved").worldBound;
            Assert.IsTrue(Shown(hud, "unsaved"));
            Assert.Greater(unsaved.height, 20f);
            Assert.Greater(lost.height, 20f);
            Assert.Less(unsaved.yMax, lost.yMin, "one line over the other");

            LogAssert.Expect(LogType.Error, new Regex("could not be saved"));
            Object.FindFirstObjectByType<HudController>().Visible = false; // as for pictures
            Assert.IsFalse(WorldSaver.Instance.MayQuit());
            yield return null;
            yield return null;
            Assert.IsTrue(Shown(hud, "quit-ask"), "the question");
            Assert.AreEqual(Visibility.Visible, hud.Q("quit-ask").resolvedStyle.visibility, "also with the HUD hidden");
            Assert.IsFalse(Shown(hud, "unsaved"), "once is enough");

            File.Delete(_saves);
            Assert.IsTrue(WorldSaver.Instance.MayQuit());
            yield return null;
            Assert.IsFalse(Shown(hud, "quit-ask"));
            Assert.IsFalse(Shown(hud, "unsaved"));
            WorldSession read = WorldSession.Open(session.Folder);
            Assert.IsTrue(read.World.HasSpawn);
            Assert.IsNotNull(read.Player);
            Object.FindFirstObjectByType<HudController>().SetMenu(false);
        }

        /// <summary>The way to the menu did not work, and then the player closes the window of the game: from then on the question is about that.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator ClosingTheGame_AfterLeavingFailed_IsNoWayToTheMenu(){
            WorldSession session = WorldSession.Create(_saves, "Test", 7);
            File.WriteAllText(_saves, "a file stands where the folder should be");
            LogAssert.Expect(LogType.Error, new Regex("could not be saved"));
            yield return LoadScene(session);
            HudController hud = Object.FindFirstObjectByType<HudController>();
            yield return WaitFor(() => Shown(hud.Root, "unsaved"), "no line about the failed save");
            yield return PlayerFree();
            LogAssert.ignoreFailingMessages = true; // every try says it in the log
            hud.SetMenu(true);
            hud.SendMessage("LeaveToMenu");
            yield return null;
            yield return null;
            Assert.IsTrue(Shown(hud.Root, "quit-ask"));
            Label anyway = hud.Root.Q<Label>("quit-anyway-text");
            Assert.AreEqual("Leave anyway", anyway.text);

            Assert.IsFalse(WorldSaver.Instance.MayQuit(), "what the window's own button asks");
            yield return null;
            yield return null;
            Assert.IsTrue(Shown(hud.Root, "quit-ask"));
            Assert.AreEqual("Quit anyway", anyway.text);
            hud.SendMessage("LeaveToMenu");
            yield return null;
            yield return null;
            Assert.AreEqual("Leave anyway", anyway.text);

            File.Delete(_saves);
            WorldSaver.Instance.KeepPlaying();
            hud.SetMenu(false);
            LogAssert.ignoreFailingMessages = false;
        }

        /// <summary>A world that cannot be opened gives the page with its sentence, not another world.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator ARefusedWorld_IsSaidOnThePage(){
            WorldSession saved = WorldSession.Create(_saves, "A world with a rather long name", 7);
            Assert.IsTrue(saved.Save(), saved.Problem);
            File.WriteAllText(Path.Combine(saved.Folder, WorldSession.WorldName), "{ \"format\": 2 }");
            string said = Assert.Throws<WorldNotOpenedException>(() => WorldSession.OpenLastOrCreate(_saves, 1, out _)).Message;
            VoxelWorld.RequestedWorld = WorldDescription.NotOpened(said);
            LogAssert.Expect(LogType.Error, new Regex("The world could not be built: "));
            yield return LoadScene(null);
            VoxelWorld.RequestedWorld = null;
            Assert.AreEqual(said, WorldFailure.Reason);
            yield return null;
            yield return null;
            VisualElement hud = Object.FindFirstObjectByType<HudController>().Root;
            Assert.IsTrue(Shown(hud, "failed"));
            Label reason = hud.Q<Label>("failed-reason");
            Assert.AreEqual(said, reason.text);
            Assert.That(reason.layout.height, Is.GreaterThan(20f).And.LessThan(reason.resolvedStyle.maxHeight.value - 1f), "the whole sentence fits");
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator WithoutASession_NothingIsReadOrWritten(){
#if UNITY_EDITOR
            // Even where a person's Play mode would save
            bool tick = SaveFolder.InEditor;
            string before = Listing(SaveFolder.EditorPath);
            SaveFolder.InEditor = true;
            try{
                yield return LoadScene(null);
                yield return PlayerFree();
            }
            finally{
                SaveFolder.InEditor = tick;
            }

            Assert.AreEqual(before, Listing(SaveFolder.EditorPath));
#else
            yield return LoadScene(null);
#endif
            Assert.IsNull(WorldSession.Current);
            Assert.IsNull(VoxelWorld.RequestedWorld);
            Assert.IsNull(WorldSaver.Instance.Problem);
            Assert.IsTrue(WorldSaver.Instance.MayQuit());
            Assert.IsFalse(Directory.Exists(_saves));
            Assert.AreEqual(VoxelWorld.Instance.Settings.Seed, VoxelWorld.Instance.Description.Seed);
        }

        /// <summary>A world that cannot be taken over is played on, but the line says that nothing of it is kept.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AStartThatBreaks_SaysThatNothingIsSaved(){
            LogAssert.Expect(LogType.Exception, new Regex("NullReference"));
            SceneManager.sceneLoaded += TakeThePlayerAway; // after the Awake calls, before Start
            try{
                yield return LoadScene(WorldSession.Create(_saves, "Test", 7));
            }
            finally{
                SceneManager.sceneLoaded -= TakeThePlayerAway;
            }

            VisualElement hud = Object.FindFirstObjectByType<HudController>().Root;
            yield return WaitFor(() => Shown(hud, "unsaved"), "no line");
            Assert.IsNotNull(WorldSaver.Instance.Problem);
            Assert.IsTrue(WorldSaver.Instance.MayQuit(), "there is nothing to try again");
        }

        private static void TakeThePlayerAway(Scene scene, LoadSceneMode mode){
            typeof(WorldSaver).GetField("player", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(WorldSaver.Instance, null);
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private void AssertPose(Vector3 feet){
            PlayerPose pose = _player.Pose;
            Assert.Less((pose.Feet - feet).magnitude, 0.01f, $"{pose.Feet:F3} is not {feet:F3}");
            Assert.AreEqual(210f, pose.Yaw, 0.01f);
            Assert.AreEqual(33f, pose.Pitch, 0.01f);
            Assert.AreEqual(Mode.Flying, pose.Mode);
        }

        private static Unity.Mathematics.int3 VoxelPartitionOf(Vector3 feet){
            Vector3 at = feet + Vector3.up * Object.FindFirstObjectByType<PlayerBody>().feetToPosition;
            return Engine.Scripts.Utils.VoxelConstants.WorldToPartitionPos(Engine.Scripts.Utils.Extensions.VectorExtension.Int3(at));
        }

        private static string Listing(string folder){
            return Directory.Exists(folder) ? string.Join("\n", Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) : "none";
        }

        private static bool Shown(VisualElement hud, string name){
            return hud.Q(name).resolvedStyle.display == DisplayStyle.Flex;
        }

        private IEnumerator LoadScene(WorldSession session){
            yield return WaitFor(() => WorldFailure.Happened || PlayModeFixtures.SchedulerSleeping(), "the world was not built");
            if (session == null && WorldSaver.Instance) WorldSaver.Instance.QuitAnyway();
            AsyncOperation load = GameScene.Load();
            if (session != null) WorldSession.Current = session;
            while (!load.isDone) yield return null;
            yield return null;
            _player = Object.FindFirstObjectByType<PlayerManager>();
            _day = Object.FindFirstObjectByType<DayNightCycle>();
        }

        private IEnumerator PlayerFree(){
            yield return WaitFor(() => _player.PlayerEnabled, "the player was not let go");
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
