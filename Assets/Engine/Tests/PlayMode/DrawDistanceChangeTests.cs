using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.World;
using NUnit.Framework;
using UI;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     <see cref="VoxelWorld.ChangeDrawDistance" /> builds the running world again at another draw distance: the
    ///     pools, the renderer's interval store and build slots follow the new distance, the world around the focus is
    ///     built again, the settings asset keeps its value, and going back gives the original sizes. A distance the graphics
    ///     card cannot hold is refused, and a change that fails brings the old distance back.
    /// </summary>
    public class DrawDistanceChangeTests{
        private const float LoadTimeout = 120f;
        private const int Smaller = 4;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        [TearDown]
        public void TearDown(){
            VoxelWorldRenderer.MaxBufferBytesOverride = 0;
            VoxelWorld.RequestedDrawDistance = 0;
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator ChangeDrawDistance_RebuildsTheWorldAtTheNewSize_AndBack(){
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            Assert.IsNotNull(renderer, "VoxelWorldRenderer missing in scene");
            int original = world.DrawDistance;
            Assert.AreEqual(PlayModeFixtures.BaselineDrawDistance, original);
            Assert.AreNotEqual(Smaller, original);

            // The player must stay where it is while the world under it is gone. The focus is the player's camera, so
            // the scripts of the whole player object are paused, not only the camera's.
            Transform focus = PlayModeFixtures.GetPrivateField<Transform>(world, "focus");
            Transform player = focus.root;
            Vector3 stood = player.position;
            List<Behaviour> paused = new();
            foreach (MonoBehaviour behaviour in player.GetComponentsInChildren<MonoBehaviour>()){
                if (!behaviour.enabled) continue;
                behaviour.enabled = false;
                paused.Add(behaviour);
            }

            int changedTo = 0;
            Action<int> onChanged = distance => changedTo = distance;
            world.DrawDistanceChanged += onChanged;
            try{
                yield return WaitUntilBuilt(world, renderer);
                GpuMemory before = renderer.GpuMemory;
                Assert.Greater(before.IntervalStoreBytes, 0L);
                Assert.AreEqual(world.Settings.Scheduler.BuildSlotsAt(original), before.BuildSlots);

                bool gpuCulling = renderer.GpuCulling, cullUnreachable = renderer.CullUnreachable;
                renderer.GpuCulling = !gpuCulling;
                renderer.CullUnreachable = !cullUnreachable;
                Assert.IsTrue(world.ChangeDrawDistance(Smaller), "a new distance rebuilds the world");
                Assert.AreEqual(!gpuCulling, renderer.GpuCulling, "a switch set at run time stays");
                Assert.AreEqual(!cullUnreachable, renderer.CullUnreachable, "a switch set at run time stays");
                renderer.GpuCulling = gpuCulling;
                renderer.CullUnreachable = cullUnreachable;
                Assert.AreEqual(Smaller, changedTo, "DrawDistanceChanged with the new distance");
                Assert.AreEqual(Smaller, world.DrawDistance);
                Assert.AreEqual(original, world.Settings.Chunk.DrawDistance, "the settings asset keeps its value");
                Assert.AreEqual(Smaller + 3, world.Settings.Chunk.LoadDistance, "the load distance follows");

                GpuMemory smaller = renderer.GpuMemory;
                Assert.Less(smaller.IntervalStoreBytes, before.IntervalStoreBytes, "the interval store is sized anew");
                Assert.AreEqual(0, smaller.IntervalStoreUsedPages, "no chunk is uploaded yet");
                Assert.AreEqual(world.Settings.Scheduler.BuildSlotsAt(Smaller), smaller.BuildSlots);

                yield return WaitUntilBuilt(world, renderer);
                Assert.Greater(renderer.GpuMemory.IntervalStoreUsedPages, 0, "the world around the focus is uploaded");

                Assert.IsFalse(world.ChangeDrawDistance(Smaller), "the same distance changes nothing");

                Assert.IsTrue(world.ChangeDrawDistance(original));
                Assert.AreEqual(original, world.DrawDistance);
                Assert.AreEqual(before.IntervalStoreBytes, renderer.GpuMemory.IntervalStoreBytes,
                    "back at the original distance, the original store size");
                Assert.AreEqual(before.BuildSlots, renderer.GpuMemory.BuildSlots);
                yield return WaitUntilBuilt(world, renderer);
                Assert.AreEqual(stood.y, player.position.y, 0.01f, "the player stays where it stood while the world is rebuilt");

                Assert.Throws<ArgumentOutOfRangeException>(() => world.ChangeDrawDistance(0));
                Assert.Throws<ArgumentOutOfRangeException>(() => world.ChangeDrawDistance(VoxelWorld.MaxDrawDistance + 1));
            }
            finally{
                world.DrawDistanceChanged -= onChanged;
                if (world && world.DrawDistance != original) world.ChangeDrawDistance(original);
                VoxelWorld.RequestedDrawDistance = 0;
                foreach (Behaviour behaviour in paused)
                    if (behaviour)
                        behaviour.enabled = true;
            }
        }

        /// <summary>
        ///     A distance the graphics card cannot hold is refused before anything is torn down: the same world goes on, its
        ///     edits and undo steps too, and the menu says why and does not save the choice.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator DistanceTheGraphicsCardCannotHold_IsRefused_AndTheWorldGoesOn(){
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            int original = world.DrawDistance, bigger = original + 2;
            int? saved = SavedDistance;
            yield return WaitUntilBuilt(world, renderer);
            ChunkManager chunks = world.ChunkManager;
            int3 cell = EditSomething(world);
            HudPage page = new();
            try{
                VoxelWorldRenderer.MaxBufferBytesOverride = VoxelWorldRenderer.IntervalStoreBytesAt(original);
                Assert.AreEqual(original, VoxelWorld.LargestDrawDistance(VoxelWorld.MaxDrawDistance));
                Assert.AreEqual(Smaller, VoxelWorld.LargestDrawDistance(Smaller), "a smaller wish is kept");
                Assert.IsFalse(world.ChangeDrawDistance(bigger));

                page.Open();
                page.Call("PickDrawDistance", bigger);
                Assert.AreEqual($"Your graphics card does not have enough memory for draw distance {bigger}.", page.Line.text);
                Assert.IsFalse(page.Apply.enabledSelf, "Apply is off");
                page.Call("ApplyMenuDrawDistance");
                Assert.AreEqual(saved, SavedDistance, "not saved for the next start");
                page.Call("PickDrawDistance", Smaller);
                StringAssert.StartsWith("GPU interval store ", page.Line.text);
                Assert.IsTrue(page.Apply.enabledSelf);

                Assert.AreSame(chunks, world.ChunkManager, "the world was not touched");
                Assert.AreEqual(original, world.DrawDistance);
                Assert.AreEqual(0, VoxelWorld.RequestedDrawDistance);
                Assert.AreEqual(1, CommandConsole.Active.Undo.Count);
                yield return null;
            }
            finally{
                page.Close();
                SavedDistance = saved;
                CommandConsole.Active.Submit("undo");
            }

            Assert.AreEqual(0, world.GetVoxel(cell), "undo still works on this world");
        }

        /// <summary>
        ///     When the building fails half-way, the world comes back at the old distance; the menu says so and saves nothing. What was
        ///     built stays, and undo still works on it, also after a change that works.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator FailedChange_BringsTheOldDistanceBack_AndUndoWorksAfterEveryRebuild(){
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            int original = world.DrawDistance;
            int? saved = SavedDistance;
            yield return WaitUntilBuilt(world, renderer);
            int3 stone = EditSomething(world);
            HudPage page = new();
            bool failed = false;
            Action fail = () => {
                if (failed) return;
                failed = true;
                throw new InvalidOperationException("no memory (this error belongs to the test)");
            };
            world.DrawDistanceRebuilding += fail;
            try{
                page.Open();
                page.Call("PickDrawDistance", Smaller);
                LogAssert.Expect(LogType.Error, new Regex("could not be built at draw distance 4, it is built at 6 again"));
                page.Call("ApplyMenuDrawDistance");
                Assert.IsTrue(failed);
                Assert.AreEqual(original, world.DrawDistance);
                Assert.AreEqual($"Draw distance {Smaller} did not work. It is {original} again.", page.Line.text);
                Assert.AreEqual(saved, SavedDistance, "not saved for the next start");
                Assert.AreEqual(0, VoxelWorld.RequestedDrawDistance);
                Assert.AreEqual(1, CommandConsole.Active.Undo.Count);
                yield return WaitUntilBuilt(world, renderer);
                Assert.Greater(renderer.GpuMemory.IntervalStoreUsedPages, 0, "the world is there again");
                Assert.AreNotEqual(0, world.GetVoxel(stone), "and what was built in it");
                CommandConsole.Active.Submit("undo");
                Assert.AreEqual(0, world.GetVoxel(stone));

                stone = EditSomething(world, 1);
                page.Call("PickDrawDistance", Smaller);
                page.Call("ApplyMenuDrawDistance");
                Assert.AreEqual(Smaller, world.DrawDistance);
                Assert.AreEqual(Smaller, SavedDistance, "a change that worked is saved");
                Assert.AreEqual(Smaller, VoxelWorld.RequestedDrawDistance);
                yield return WaitUntilBuilt(world, renderer);
                Assert.AreNotEqual(0, world.GetVoxel(stone));
                CommandConsole.Active.Submit("undo");
                Assert.AreEqual(0, world.GetVoxel(stone));
            }
            finally{
                world.DrawDistanceRebuilding -= fail;
                page.Close();
                SavedDistance = saved;
                if (world.DrawDistance != original) world.ChangeDrawDistance(original);
                world.Regenerate(keepEdits: false); // the tests after this one find the generator's world
            }
        }

        /// <summary>A start with a distance the graphics card cannot hold builds the largest world it can hold.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator Start_WithTooMuchForTheGraphicsCard_TakesTheLargestThatFits(){
            VoxelWorldRenderer.MaxBufferBytesOverride = VoxelWorldRenderer.IntervalStoreBytesAt(Smaller + 1) - 1;
            LogAssert.Expect(LogType.Warning, new Regex("cannot hold draw distance 6; the world is built at 4"));
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(PlayModeFixtures.BaselineDrawDistance);
            Assert.AreEqual(Smaller, VoxelWorld.Instance.DrawDistance);
            Assert.AreEqual(PlayModeFixtures.BaselineDrawDistance, VoxelWorld.Instance.Settings.Chunk.DrawDistance, "the settings asset keeps its value");
            yield return WaitUntilBuilt(VoxelWorld.Instance, VoxelWorldRenderer.Instance);

            VoxelWorldRenderer.MaxBufferBytesOverride = 0;
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(PlayModeFixtures.BaselineDrawDistance);
            Assert.AreEqual(PlayModeFixtures.BaselineDrawDistance, VoxelWorld.Instance.DrawDistance);
        }

        /// <summary>Puts a stone into the air high over the focus with the console, which can undo it.</summary>
        private static int3 EditSomething(VoxelWorld world, int above = 0){
            Transform focus = PlayModeFixtures.GetPrivateField<Transform>(world, "focus");
            Vector3Int at = Vector3Int.FloorToInt(focus.position);
            int3 cell = new(at.x, 500 + above, at.z);
            CommandConsole.Active.Undo.Clear();
            Assert.IsTrue(CommandConsole.Active.Submit($"setvoxel {cell.x} {cell.y} {cell.z} std:Stone"));
            Assert.AreEqual(1, CommandConsole.Active.Undo.Count);
            Assert.AreNotEqual(0, world.GetVoxel(cell));
            return cell;
        }

        /// <summary>What the player has saved; put back after a test, null when nothing is saved.</summary>
        private static int? SavedDistance{
            get => PlayerPrefs.HasKey(SavedKey) ? PlayerPrefs.GetInt(SavedKey) : null;
            set{
                if (value is{ } distance) PlayerPrefs.SetInt(SavedKey, distance);
                else PlayerPrefs.DeleteKey(SavedKey);
                PlayerPrefs.Save();
            }
        }

        private const string SavedKey = "settings.drawDistance";

        /// <summary>The settings page of the running game.</summary>
        private sealed class HudPage{
            private readonly UIDocument _document;

            internal HudPage(){
                _document = Object.FindObjectsByType<UIDocument>(FindObjectsSortMode.None).First(d => d.rootVisualElement?.Q("hud") != null);
            }

            internal Label Line => _document.rootVisualElement.Q<Label>("menu-store-estimate");
            internal Button Apply => _document.rootVisualElement.Q<Button>("menu-apply");

            /// <summary>What a button of the settings does.</summary>
            internal void Call(string method, params object[] values){
                SettingsPages pages = PlayModeFixtures.GetPrivateField<SettingsPages>(_document.GetComponent<HudController>(), "_settings");
                PlayModeFixtures.GetPrivateMethod(typeof(SettingsPages), method).Invoke(pages, values);
            }

            private void Send(string message, object value = null) => _document.gameObject.SendMessage(message, value);

            internal void Open(){
                Send("SetMenu", true);
                Send("OpenSettingsPage");
            }

            internal void Close() => Send("SetMenu", false);
        }

        /// <summary>
        ///     The real player during a draw-distance change, shrinking and growing: frozen exactly where it stood (no
        ///     gravity, no move) while the world is rebuilt, released once the ground is built, and
        ///     then standing on the ground where it was, not sinking or falling through.
        /// </summary>
        [Category(PlayModeTestTiers.Window)]
        [Explicit(PlayModeTestTiers.WindowReason)]
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator ChangeDrawDistance_FreezesThePlayer_UntilTheGroundIsBuilt(){
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            int original = world.DrawDistance;
            Transform player = PlayModeFixtures.GetPrivateField<Transform>(world, "focus").root;
            PlayerBodyView body = new(player);
            Component manager = player.GetComponent("PlayerManager"); // game assembly: found by name
            Assert.IsNotNull(manager, "PlayerManager on the player");

            yield return WaitUntilBuilt(world, renderer);
            yield return WaitUntilStanding(player, body);
            try{
                foreach (int distance in new[]{ Smaller, original }){
                    Vector3 stood = player.position;
                    Assert.IsTrue(world.ChangeDrawDistance(distance));
                    Assert.IsTrue(Holding(manager), $"the player is held at once ({distance})");

                    int heldFrames = 0;
                    float deadline = Time.realtimeSinceStartup + LoadTimeout;
                    while (Holding(manager)){
                        Assert.Less(Vector3.Distance(stood, player.position), 1e-4f, $"frozen in place ({distance})");
                        Assert.IsFalse(body.Solid, "no move while frozen");
                        if (Time.realtimeSinceStartup > deadline) Assert.Fail($"the player was not released ({distance})");
                        heldFrames++;
                        yield return null;
                    }

                    Assert.Greater(heldFrames, 0, "held until the ground is back");
                    Assert.AreEqual(stood.y, player.position.y, 0.05f, $"released where it stood ({distance})");

                    float until = Time.realtimeSinceStartup + 1.5f;
                    while (Time.realtimeSinceStartup < until){
                        Assert.GreaterOrEqual(player.position.y, stood.y - 0.05f, $"does not sink or fall ({distance})");
                        yield return null;
                    }

                    Assert.IsTrue(body.Solid && body.Grounded, $"stands on the ground afterwards ({distance})");
                    Assert.AreEqual(stood.y, player.position.y, 0.05f, $"on the ground where it stood ({distance})");
                    yield return WaitUntilBuilt(world, renderer);
                }
            }
            finally{
                if (world && world.DrawDistance != original) world.ChangeDrawDistance(original);
                VoxelWorld.RequestedDrawDistance = 0;
            }
        }

        private static bool Holding(Component manager){
            return PlayModeFixtures.GetPrivateField<bool>(manager, "_holding");
        }

        /// <summary>Waits until the player has landed: walking, grounded and still for 0.5 s.</summary>
        private static IEnumerator WaitUntilStanding(Transform player, PlayerBodyView body){
            float deadline = Time.realtimeSinceStartup + LoadTimeout;
            float stillSince = Time.realtimeSinceStartup;
            Vector3 last = player.position;
            while (true){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the player did not land");
                bool still = body.Solid && body.Grounded && Vector3.Distance(last, player.position) < 1e-3f;
                if (!still) stillSince = Time.realtimeSinceStartup;
                else if (Time.realtimeSinceStartup - stillSince > 0.5f) yield break;
                last = player.position;
                yield return null;
            }
        }

        /// <summary>Waits until the chunk under the focus is loaded and uploaded and the scheduler sleeps.</summary>
        private static IEnumerator WaitUntilBuilt(VoxelWorld world, VoxelWorldRenderer renderer){
            Dictionary<int2, IntervalRange> lists =
                PlayModeFixtures.GetPrivateField<Dictionary<int2, IntervalRange>>(renderer, "_voxelLists");
            int2 centre = world.Focus.Pos.xz;
            float deadline = Time.realtimeSinceStartup + LoadTimeout;
            yield return null; // the first scheduler update after a rebuild wakes the stages
            while (!world.ChunkManager.IsChunkLoaded(centre) || !lists.ContainsKey(centre) ||
                   !PlayModeFixtures.SchedulerSleeping()){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail($"the world around {centre} was not built in time");
                yield return null;
            }
        }
    }
}
