using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Data;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.World.Saves;
using NUnit.Framework;
using Player;
using Saves;
using UI;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using static Engine.Scripts.Utils.VoxelConstants;
using Mode = Player.PlayerControllerManager.MovementMode;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What was built in a saved world is there at the next visit, in the running game with real files in a folder of the test's
    ///     own: after quitting, also in the middle of a save, after walking away and at another draw distance, and with a disk
    ///     that fails (<see cref="SavedChunks" />, <see cref="WorldSaver" />).
    /// </summary>
    [Category(PlayModeTestTiers.Saves)]
    public class SavedBlocksTests{
        private const float Timeout = 120f;
        private const int Small = 2;

        private string _saves, _folder;
        private PlayerManager _player;

        private static VoxelWorld World => VoxelWorld.Instance;

        [UnitySetUp]
        public IEnumerator SetUp(){
            _saves = Path.Combine(Path.GetTempPath(), "infinitile-tests-" + Guid.NewGuid().ToString("N"));
            yield return PlayModeFixtures.LoadGameScene(drawDistance: Small);
            WorldSession session = WorldSession.Create(_saves, "Test", 4242);
            _folder = session.Folder;
            yield return LoadScene(session);
            yield return Built();
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            if (WorldSaver.Instance) WorldSaver.Instance.QuitAnyway();
            yield return LoadScene(null);
            WorldSession.Current = null;
            if (Directory.Exists(_saves)) Directory.Delete(_saves, true);
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator WhatWasBuilt_IsThereAtTheNextVisit(){
            int2 centre = World.Focus.Pos.xz;
            Build(centre);
            yield return Built();
            Dictionary<int2, (ushort, int)[]> built = Voxels();
            Assert.IsTrue(WorldSaver.Instance.MayQuit(), WorldSaver.Instance.Problem);
            int kept = World.Kept.Count;

            yield return LoadScene(WorldSession.Open(_folder));
            Assert.AreEqual(kept, World.Kept.Count, "known from the first frame on");
            yield return Built();
            AssertSame(built, "at the next visit");
            Assert.IsTrue(World.Kept.IsEdited(centre));
            Assert.AreEqual((0L, 0), (World.Kept.Bytes, World.Kept.EditsLost));

            // Away and back: nothing of it needs memory, as the disk has it
            yield return PlayerFree();
            Vector3 here = _player.Pose.Feet;
            _player.GetComponent<PlayerControllerManager>().SwitchMovementMode(Mode.Flying);
            yield return Go(here + new Vector3(40 * ChunkWidth, 60f, 0f));
            Assert.IsFalse(World.ChunkManager.IsChunkLoaded(centre));
            Assert.AreEqual(0L, World.Kept.Bytes);
            World.Kept.MaxCleanBytes = 0;
            World.Kept.Update();
            World.Kept.MaxCleanBytes = 16 << 20;
            yield return Go(here);
            AssertSame(built, "from the disk, after walking away");

            Assert.IsTrue(World.ChangeDrawDistance(Small + 1));
            yield return Built();
            AssertSame(built, "at another draw distance");
            World.Regenerate();
            yield return Built();
            AssertSame(built, "built again");
            Assert.IsNull(WorldSaver.Instance.Problem);
            Assert.IsTrue(World.ChangeDrawDistance(Small));
            yield return Built();
        }

        /// <summary>The game ends while a save runs, and the world or the object that saves it goes first: the last edit is on the disk.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AnEndInTheMiddleOfASave_LosesNothing([Values] bool worldFirst){
            int2 centre = World.Focus.Pos.xz;
            Build(centre);
            yield return Built();
            World.SaveEdits(true);
            for (int i = 0; i < 4; i++) yield return null;
            Assert.IsTrue(World.SavingEdits);
            int3 last = Cell(centre, 20, 300, 20);
            Assert.IsTrue(World.ChunkManager.SetVoxel(Id("Torch"), last));
            Dictionary<int2, (ushort, int)[]> built = Voxels();
            if (worldFirst) Object.Destroy(World.gameObject);
            else Object.Destroy(WorldSaver.Instance.gameObject);
            yield return null;
            Assert.IsNull(WorldSession.Current is{ Problem: { } problem } ? problem : null);

            yield return LoadScene(WorldSession.Open(_folder), false);
            yield return Built();
            AssertSame(built, "at the next visit");
            Assert.AreEqual(Id("Torch"), World.GetVoxel(last));
        }

        /// <summary>
        ///     The player switches to another program while a save runs. No frame follows, so all of it has to be on the disk when the
        ///     event is over; then the game ends without a word, as in a crash.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator SwitchingAway_WritesEverythingAtOnce([Values] bool whileSaving){
            int2 centre = World.Focus.Pos.xz;
            Build(centre);
            yield return Built();
            if (whileSaving){
                World.SaveEdits(true);
                for (int i = 0; i < 4; i++) yield return null;
                Assert.IsTrue(World.SavingEdits);
                Assert.IsTrue(World.ChunkManager.SetVoxel(Id("Torch"), Cell(centre, 20, 300, 20)));
            }

            Dictionary<int2, (ushort, int)[]> built = Voxels();
            SwitchAway();
            Assert.IsFalse(World.SavingEdits);
            Assert.IsFalse(World.HasUnsavedEdits());
            Assert.IsNull(WorldSaver.Instance.Problem);
            WorldSession.Current.Finish(); // its own thread
            WorldSaver.Instance.QuitAnyway();
            yield return LoadScene(WorldSession.Open(_folder));
            yield return Built();
            AssertSame(built, "at the next visit");
        }

        /// <summary>Back and forth saves once, and not at all when nothing has changed; a disk that fails is said and costs nothing.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator SwitchingAwayAgain_SavesOnlyWhatIsNew_AndNotEachTime(){
            int2 centre = World.Focus.Pos.xz;
            string file = Path.Combine(_folder, SavedChunks.FolderName, RegionFile.NameOf(RegionFile.RegionOf(centre)));
            yield return PlayerFree();
            for (int i = 0; i < 60; i++) yield return null; // it stands still
            int3 cell = Cell(centre, 20, 300, 20);
            Assert.IsTrue(World.ChunkManager.SetVoxel(Id("Torch"), cell));
            SwitchAway();
            byte[] first = File.ReadAllBytes(file);
            Assert.IsTrue(World.ChunkManager.SetVoxel(Id("Stone"), cell));
            yield return null;
            SwitchAway();
            CollectionAssert.AreEqual(first, File.ReadAllBytes(file), "a moment later");
            Assert.IsTrue(World.HasUnsavedEdits());

            // A save that failed does not count: the next time is not too soon, also right after one that worked
            WorldSaver.Instance.AwayPause = 0f;
            LogAssert.ignoreFailingMessages = true;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) WorldSaver.Instance.SendMessage("OnApplicationFocus", false);
            LogAssert.ignoreFailingMessages = false;
            Assert.IsNotNull(WorldSaver.Instance.Problem);
            WorldSaver.Instance.SendMessage("OnApplicationPause", true);
            Assert.IsTrue(World.HasUnsavedEdits(), "the same moment is no second try");
            yield return null;
            SwitchAway();
            Assert.IsNull(WorldSaver.Instance.Problem);
            WorldSaver.Instance.AwayPause = 3600f;
            Assert.IsTrue(World.ChunkManager.SetVoxel(Id("Granite"), cell));
            yield return null;
            SwitchAway();
            Assert.IsTrue(World.HasUnsavedEdits(), "too soon after one that worked");

            // The same when only the small files failed
            WorldSaver.Instance.AwayPause = 0f;
            string manifest = Path.Combine(_folder, WorldSession.WorldName);
            WorldSession.Current.Finish(); // its thread may still have the file
            LogAssert.ignoreFailingMessages = true;
            using (new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.None)){
                SwitchAway();
                WorldSession.Current.Finish();
            }

            LogAssert.ignoreFailingMessages = false;
            Assert.IsFalse(World.HasUnsavedEdits());
            Assert.IsNotNull(WorldSaver.Instance.Problem);
            WorldSaver.Instance.AwayPause = 3600f;
            yield return null;
            SwitchAway();
            WorldSession.Current.Finish();
            Assert.IsNull(WorldSaver.Instance.Problem);
            WorldSaver.Instance.AwayPause = 0f;
            yield return null;
            Assert.IsTrue(World.ChunkManager.SetVoxel(Id("Dirt"), cell));
            SwitchAway();
            byte[] second = File.ReadAllBytes(file);
            CollectionAssert.AreNotEqual(first, second);
            Assert.IsFalse(World.HasUnsavedEdits());
            WorldSession.Current.Finish();
            byte[] world = File.ReadAllBytes(manifest);
            yield return null;
            SwitchAway();
            WorldSession.Current.Finish();
            CollectionAssert.AreEqual(second, File.ReadAllBytes(file));
            CollectionAssert.AreEqual(world, File.ReadAllBytes(manifest), "nothing has changed");

            Assert.IsTrue(World.ChunkManager.SetVoxel(Id("Torch"), cell));
            yield return null;
            LogAssert.ignoreFailingMessages = true;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) SwitchAway();
            LogAssert.ignoreFailingMessages = false;
            Assert.IsNotNull(WorldSaver.Instance.Problem);
            Assert.IsTrue(World.HasUnsavedEdits(), "it stays in memory");
            yield return null;
            SwitchAway();
            Assert.IsNull(WorldSaver.Instance.Problem);
            Assert.IsFalse(World.HasUnsavedEdits());
        }

        /// <summary>The disk fails for the blocks only: the line, the question, and nothing is lost once it works again.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator BlocksThatCannotBeSaved_AreSaid_AndKept(){
            int2 centre = World.Focus.Pos.xz;
            string regions = Path.Combine(_folder, SavedChunks.FolderName);
            Assert.IsFalse(Directory.Exists(regions));
            File.WriteAllText(regions, "a file stands where the folder should be");
            Build(centre);
            yield return Built();
            Dictionary<int2, (ushort, int)[]> built = Voxels();
            LogAssert.ignoreFailingMessages = true;
            Assert.IsFalse(WorldSaver.Instance.MayQuit());
            Assert.IsTrue(WorldSaver.Instance.QuitRefused);
            WorldSaver.Instance.KeepPlaying();
            VisualElement hud = Object.FindFirstObjectByType<HudController>().Root;
            yield return WaitFor(() => Shown(hud, "unsaved"), "no line about the failed save");

            // A world that fails then has a page of its own, and it asks as well
            Assert.IsFalse(WorldSaver.Instance.MayQuit());
            File.Delete(regions);
            Assert.IsTrue(WorldSaver.Instance.MayQuit(), WorldSaver.Instance.Problem);
            LogAssert.ignoreFailingMessages = false;
            yield return null;
            yield return null;
            Assert.IsFalse(Shown(hud, "unsaved"));
            yield return LoadScene(WorldSession.Open(_folder));
            yield return Built();
            AssertSame(built, "at the next visit");
        }

        /// <summary>Blocks of a newer version: the world is not opened, so nothing is generated over them, and the page says it.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator BlocksOfANewerVersion_StopTheWorld(){
            int2 centre = World.Focus.Pos.xz;
            Build(centre);
            Assert.IsTrue(WorldSaver.Instance.MayQuit());
            WorldSaver.Instance.QuitAnyway();
            string file = Path.Combine(_folder, SavedChunks.FolderName, RegionFile.NameOf(RegionFile.RegionOf(centre)));
            byte[] bytes = File.ReadAllBytes(file);
            RegionFile.Put16(bytes, 4, RegionFile.Format + 1);
            RegionFile.Put32(bytes, 6, Crc32.Of(bytes, 0, 6));
            WorldSession session = WorldSession.Open(_folder);
            LogAssert.ignoreFailingMessages = true;
            yield return LoadScene(session, true, () => File.WriteAllBytes(file, bytes));
            yield return null;
            LogAssert.ignoreFailingMessages = false;
            Assert.IsTrue(WorldFailure.Happened);
            StringAssert.Contains("newer version", WorldFailure.Reason);
            Assert.IsTrue(Shown(Object.FindFirstObjectByType<HudController>().Root, "failed"));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(file));
            Assert.Throws<WorldNotOpenedException>(() => WorldSession.OpenLastOrCreate(_saves, 1, out _));
        }

        /// <summary>The world fails while it is played and the disk does as well: its page says so and offers to quit all the same.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AFailedWorldThatCannotBeSaved_Asks(){
            int2 centre = World.Focus.Pos.xz;
            string regions = Path.Combine(_folder, SavedChunks.FolderName);
            File.WriteAllText(regions, "a file stands where the folder should be");
            Build(centre);
            yield return Built();
            LogAssert.ignoreFailingMessages = true;
            WorldFailure.Report<VoxelWorld>(new InvalidOperationException("the world broke (this error belongs to the test)"));
            yield return null;
            yield return null;
            VisualElement hud = Object.FindFirstObjectByType<HudController>().Root;
            Assert.IsTrue(Shown(hud, "failed"));
            Assert.IsFalse(Shown(hud, "failed-anyway"), "nobody has tried yet");
            Assert.IsFalse(WorldSaver.Instance.MayQuit());
            yield return null;
            yield return null;
            Assert.IsTrue(Shown(hud, "failed-anyway"));
            StringAssert.Contains("could not be saved", hud.Q<Label>("failed-reason").text);
            Object.FindFirstObjectByType<HudController>().SendMessage("LeaveToMenu");
            yield return null;
            yield return null;
            Assert.AreEqual("Leave anyway", hud.Q<Label>("failed-anyway-text").text);
            Assert.IsFalse(WorldSaver.Instance.MayQuit(), "what the window's own button asks");
            yield return null;
            yield return null;
            Assert.AreEqual("Quit anyway", hud.Q<Label>("failed-anyway-text").text);
            File.Delete(regions);
            Assert.IsTrue(WorldSaver.Instance.MayQuit(), WorldSaver.Instance.Problem);
            LogAssert.ignoreFailingMessages = false;
            yield return null;
            yield return null;
            Assert.IsFalse(Shown(hud, "failed-anyway"));
            using SavedChunks store = SavedChunks.Open(_folder);
            Assert.IsTrue(store.Known().Any(known => known.chunk.Equals(centre) && known.edited), "the blocks are on the disk");
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        /// <summary>Blocks in the air over two chunks, and a hole in the ground.</summary>
        private static void Build(int2 chunk){
            List<(int3, ushort)> writes = new();
            string[] names ={ "Stone", "Torch", "Dirt", "Granite" };
            for (int x = 20; x < 44; x++)
            for (int z = 4; z < 20; z++){
                writes.Add((Cell(chunk, x, 300 + x % 7, z), Id(names[(x + z) % names.Length])));
                for (int y = 90; y < 130; y++) writes.Add((Cell(chunk, x, y, z), 0));
            }

            World.SetVoxels(writes);
        }

        /// <summary>As Unity does it: both, one after the other.</summary>
        private static void SwitchAway(){
            WorldSaver.Instance.SendMessage("OnApplicationFocus", false);
            WorldSaver.Instance.SendMessage("OnApplicationPause", true);
        }

        private static int3 Cell(int2 chunk, int x, int y, int z){
            return new int3(chunk.x * ChunkWidth + x, y, chunk.y * ChunkDepth + z);
        }

        private static ushort Id(string name){
            Assert.IsTrue(DataImporter.Instance.VoxelRegistry.TryGetId("std:" + name, out ushort id), name);
            return id;
        }

        private static Dictionary<int2, (ushort, int)[]> Voxels(){
            Dictionary<int2, (ushort, int)[]> all = new();
            int2 centre = World.Focus.Pos.xz;
            for (int x = -Small; x <= Small; x++)
            for (int z = -Small; z <= Small; z++){
                Assert.IsTrue(World.ChunkManager.TryGetChunk(centre + new int2(x, z), out Chunk chunk));
                (ushort, int)[] runs = new (ushort, int)[chunk.VoxelData.Data.CompressedLength];
                for (int i = 0; i < runs.Length; i++) runs[i] = (chunk.VoxelData.Data.NodeAt(i).Value, chunk.VoxelData.Data.NodeAt(i).Count);
                all.Add(chunk.Position, runs);
            }

            return all;
        }

        private static void AssertSame(Dictionary<int2, (ushort, int)[]> was, string when){
            Dictionary<int2, (ushort, int)[]> now = Voxels();
            foreach ((int2 chunk, (ushort, int)[] runs) in was) Assert.IsTrue(runs.SequenceEqual(now[chunk]), $"{chunk} {when}");
        }

        private static bool Shown(VisualElement hud, string name){
            return hud.Q(name).resolvedStyle.display == DisplayStyle.Flex;
        }

        private IEnumerator Go(Vector3 feet){
            _player.HoldUntilGrounded();
            _player.GetComponent<PlayerBody>().MoveFeetTo(feet);
            yield return null;
            yield return null;
            yield return Built();
        }

        private IEnumerator LoadScene(WorldSession session, bool worldThere = true, Action between = null){
            if (worldThere) yield return WaitFor(() => WorldFailure.Happened || PlayModeFixtures.SchedulerSleeping(), "the world was not built");
            if (session == null && WorldSaver.Instance) WorldSaver.Instance.QuitAnyway();
            AsyncOperation load = GameScene.Load();
            if (session != null) WorldSession.Current = session;
            between?.Invoke();
            while (!load.isDone) yield return null;
            yield return null;
            _player = Object.FindFirstObjectByType<PlayerManager>();
        }

        private IEnumerator PlayerFree(){
            yield return WaitFor(() => _player.PlayerEnabled, "the player was not let go");
        }

        private static IEnumerator Built(){
            int quiet = 0;
            yield return WaitFor(() => (quiet = World.PipelineIdle && !World.Kept.IsPacking ? quiet + 1 : 0) > 5, "the world was not built");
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
