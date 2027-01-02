using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Saves;
using UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     Where the arrow keys lead in the main menu, with keys that go the way real ones go: every page has its own rule, and
    ///     nothing is reached only because it is near on the screen.
    /// </summary>
    [Category(PlayModeTestTiers.UI)]
    public class MainMenuWaysTests : MainMenuRig{
        private const int Many = 24;

        [UnityTest]
        public IEnumerator Title_IsOneLine_ThatGoesRound(){
            Saved("World", Noon);
            yield return Reload();
            Assert.AreSame(At("title-continue"), Focused);
            yield return Walk(Keys.downArrowKey, "title-worlds", "title-settings", "title-quit", "title-continue");
            yield return Walk(Keys.upArrowKey, "title-quit");
            yield return Walk(Keys.rightArrowKey, "title-quit");
            yield return Walk(Keys.leftArrowKey, "title-quit");
            yield return Walk(Keys.upArrowKey, "title-settings", "title-worlds", "title-continue");
            yield return HeldStops(Keys.downArrowKey, "title-quit");
            yield return Walk(Keys.downArrowKey, "title-continue");
            yield return Walk(Keys.upArrowKey, "title-quit");
            yield return HeldStops(Keys.upArrowKey, "title-continue");
            yield return Walk(Keys.upArrowKey, "title-quit");
        }

        /// <summary>A stick is pushed slowly, over several frames, and only from about half the way on it counts as a key.</summary>
        [UnityTest]
        public IEnumerator Title_GoesRoundWithAStick_AndStopsWhileItIsHeld(){
            Saved("World", Noon);
            yield return Reload();
            Gamepad pad = InputSystem.AddDevice<Gamepad>();
            try{
                yield return Tilt(pad, -0.3f, 2);
                Assert.AreSame(At("title-continue"), Focused);
                yield return Tilt(pad, -1f, 2);
                Assert.AreSame(At("title-worlds"), Focused);
                yield return Tilt(pad, 0f, 2);
                float until = Time.realtimeSinceStartup + 1.5f;
                while (Time.realtimeSinceStartup < until) yield return Tilt(pad, -0.9f, 1);
                Assert.AreSame(At("title-quit"), Focused, "held");
                yield return Tilt(pad, 0f, 2);
                yield return Tilt(pad, -0.3f, 2);
                yield return Tilt(pad, -0.8f, 2);
                Assert.AreSame(At("title-continue"), Focused, "pushed again");
                yield return Tilt(pad, 0f, 2);
                yield return Tilt(pad, 0.3f, 2);
                yield return Tilt(pad, 0.8f, 2);
                Assert.AreSame(At("title-quit"), Focused);
            }
            finally{
                InputSystem.RemoveDevice(pad);
            }
        }

        private static IEnumerator Tilt(Gamepad pad, float up, int frames){
            InputSystem.QueueStateEvent(pad, new GamepadState{ leftStick = new Vector2(0f, up) });
            yield return Frames(frames);
        }

        /// <summary>Whoever sees a button beside another one presses the key for that side.</summary>
        [UnityTest]
        public IEnumerator ButtonsSideBySide_AreReachedFromEachOther(){
            Saved("World", Noon);
            yield return Reload();
            yield return OpenWorlds();
            yield return CheckSides("worlds", "worlds-back", "worlds-new", "world-play", "world-rename", "world-delete");
            foreach ((string button, string window) in new[]{ ("worlds-new", "ask-new"), ("world-rename", "ask-rename"), ("world-delete", "ask-delete") }){
                Press(button);
                yield return Frames(3);
                yield return CheckSides(window, Root.Q(window).Query<Button>().ToList().Select(b => b.name).ToArray());
                yield return Tap(Keys.escapeKey);
            }
        }

        private IEnumerator CheckSides(string where, params string[] names){
            int pairs = 0;
            foreach (string left in names){
                Rect from = At(left).worldBound;
                string right = names.Where(n => At(n).worldBound is var b && b.xMin >= from.xMax && b.yMin < from.yMax && b.yMax > from.yMin).OrderBy(n => At(n).worldBound.xMin).FirstOrDefault();
                if (right == null) continue;
                pairs++;
                At(left).Focus();
                yield return Walk(Keys.rightArrowKey, right);
                yield return Walk(Keys.leftArrowKey, left);
            }

            Assert.Greater(pairs, 0, $"{where}: there are buttons side by side");
        }

        /// <summary>The Delete window alone with keys: it starts on Cancel, and the world goes only with the other button.</summary>
        [UnityTest]
        public IEnumerator AWorld_IsDeletedWithKeysAlone([Values("right", "down")] string way){
            Saved("First", Noon);
            Saved("Second", Noon.AddDays(-1));
            yield return Reload();
            yield return Walk(Keys.downArrowKey, "title-worlds");
            yield return Tap(Keys.enterKey);
            yield return ListRead();
            yield return Walk(Keys.rightArrowKey, "world-play");
            yield return Walk(Keys.downArrowKey, "world-rename");
            yield return Walk(way == "right" ? Keys.rightArrowKey : Keys.downArrowKey, "world-delete");
            yield return Tap(Keys.enterKey);
            yield return Frames(3);
            Assert.AreSame(At("delete-cancel"), Focused);
            yield return Tap(Keys.enterKey);
            yield return Frames(3);
            Assert.AreSame(At("world-delete"), Focused, "Enter twice deletes nothing");
            yield return Tap(Keys.enterKey);
            yield return Frames(3);
            yield return Walk(Keys.leftArrowKey, "delete-do");
            yield return Tap(Keys.enterKey);
            yield return ListRead();
            Assert.AreEqual(1, Directory.GetDirectories(Saves).Count(folder => File.Exists(Path.Combine(folder, WorldSession.WorldName))));
            Assert.AreEqual("Second", PickedName);
            Assert.AreSame(Row("Second"), Focused);
        }

        [UnityTest]
        public IEnumerator Worlds_RightLeadsFromAWorldToItsButtons_AndLeftBack(){
            for (int i = 0; i < 4; i++) Saved($"World {i}", Noon.AddDays(-i));
            yield return Reload();
            yield return Tap(Keys.downArrowKey);
            yield return Tap(Keys.enterKey);
            yield return ListRead();
            Assert.AreSame(Row("World 0"), Focused);
            yield return Tap(Keys.downArrowKey);
            yield return Tap(Keys.downArrowKey);
            Assert.AreSame(Row("World 2"), Focused);
            yield return Walk(Keys.rightArrowKey, "world-play", "world-play");
            yield return Walk(Keys.downArrowKey, "world-rename", "world-delete", "world-play");
            yield return Walk(Keys.upArrowKey, "world-delete", "world-rename");
            yield return HeldStops(Keys.downArrowKey, "world-delete");
            yield return Walk(Keys.rightArrowKey, "world-delete");
            yield return Walk(Keys.leftArrowKey, "world-rename");
            yield return Tap(Keys.leftArrowKey);
            Assert.AreSame(Row("World 2"), Focused, "back to the same world");
            Assert.AreEqual("World 2", PickedName);
            yield return Tap(Keys.leftArrowKey);
            Assert.AreSame(Row("World 2"), Focused);
            yield return Tap(Keys.upArrowKey);
            yield return Tap(Keys.upArrowKey);
            Assert.AreSame(Row("World 0"), Focused);
            yield return Walk(Keys.upArrowKey, "worlds-new", "worlds-new");
            yield return Tap(Keys.downArrowKey);
            Assert.AreSame(Row("World 0"), Focused, "from New world into the list, not to Play");
            yield return Walk(Keys.upArrowKey, "worlds-new");
            yield return Walk(Keys.upArrowKey, "worlds-new");
            yield return Walk(Keys.rightArrowKey, "worlds-new");
            yield return Walk(Keys.leftArrowKey, "worlds-back", "worlds-back");
            yield return Tap(Keys.downArrowKey);
            Assert.AreSame(Row("World 0"), Focused);
            for (int i = 0; i < 6; i++) yield return Tap(Keys.downArrowKey);
            Assert.AreSame(Row("World 3"), Focused, "the list has an end");
        }

        [UnityTest]
        public IEnumerator Worlds_RightSkipsWhatDoesNotWork(){
            LogAssert.ignoreFailingMessages = true;
            WorldSession broken = Saved("Broken", Noon), held = Saved("Busy", Noon.AddDays(-9000));
            File.WriteAllText(Path.Combine(broken.Folder, WorldSession.WorldName), "{");
            using FileStream game = new(Path.Combine(held.Folder, WorldSession.LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            yield return Reload();
            yield return OpenWorlds();
            yield return Tap(Keys.rightArrowKey);
            Assert.AreSame(At("world-delete"), Focused, "a damaged world can only be deleted");
            yield return Walk(Keys.upArrowKey, "world-delete");
            yield return Tap(Keys.leftArrowKey);
            yield return Tap(Keys.downArrowKey);
            Assert.AreSame(Row("Busy"), Focused);
            yield return Tap(Keys.rightArrowKey);
            Assert.AreSame(Row("Busy"), Focused, "with a world somebody plays there is nothing to do");
        }

        [UnityTest]
        public IEnumerator Worlds_WithoutAWorld_KeepTheKeysOnNewWorld(){
            WorldSession only = Saved("Only", Noon);
            yield return Reload();
            yield return OpenWorlds();
            Directory.Delete(only.Folder, true);
            Menu.SendMessage("OnApplicationFocus", true);
            yield return ListRead();
            Assert.AreSame(At("worlds-new"), Focused);
            yield return Walk(Keys.downArrowKey, "worlds-new");
            yield return Walk(Keys.leftArrowKey, "worlds-back");
            yield return Walk(Keys.rightArrowKey, "worlds-new");
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator HeldKey_KeepsTheFrameInTheList(){
            for (int i = 0; i < Many; i++) Saved($"World {i:00}", Noon.AddDays(-i));
            yield return Reload();
            yield return OpenWorlds();
            FocusWatch watch = FocusWatch.On(Root);
            try{
                foreach ((KeyControl key, int end) in new[]{ (Keys.downArrowKey, Many - 1), (Keys.upArrowKey, 0) }){
                    watch.Way.Clear();
                    yield return Held(key, () => PickedName == $"World {end:00}");
                    yield return Frames(3);
                    List<string> names = watch.Way.OfType<Button>().Where(b => b.ClassListContains("world")).Select(b => b.Q<Label>(className: "world__name").text).ToList();
                    IEnumerable<string> all = Enumerable.Range(0, Many).Select(i => $"World {i:00}");
                    CollectionAssert.AreEqual(end == 0 ? all.Reverse() : all, names, "one world after the other, and none left out");
                    if (end == 0) yield return Tap(Keys.downArrowKey); // the key may have gone on to New world
                }

                Assert.Greater(watch.Framed, 100);
                Assert.IsEmpty(watch.Faults, string.Join("\n", watch.Faults.Take(10)));
            }
            finally{
                Object.Destroy(watch.gameObject);
            }
        }

        // ── Windows ──────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Windows_KeepTheKeysInside(){
            Saved("World", Noon);
            yield return Reload();
            yield return OpenWorlds();
            foreach ((string button, string window) in new[]{ ("worlds-new", "ask-new"), ("world-rename", "ask-rename"), ("world-delete", "ask-delete") }){
                Press(button);
                yield return Frames(3);
                HashSet<VisualElement> seen = new();
                foreach (KeyControl key in new[]{ Keys.downArrowKey, Keys.upArrowKey, Keys.rightArrowKey, Keys.leftArrowKey })
                    for (int i = 0; i < 6; i++){
                        yield return Tap(key);
                        Assert.IsTrue(Root.Q(window).Contains(Focused), $"{window}: {key.name} leads to {Focused?.name}");
                        seen.Add(Focused);
                    }

                List<Button> buttons = Root.Q(window).Query<Button>().ToList();
                Assert.IsTrue(buttons.All(seen.Contains), $"{window}: every button is reached");
                buttons[0].Focus();
                yield return HeldStops(Keys.downArrowKey, buttons[^1].name);
                yield return Tap(Keys.downArrowKey);
                Assert.AreNotSame(buttons[^1], Focused, $"{window}: round with the key pressed again");
                yield return Tap(Keys.escapeKey);
                Assert.AreSame(At(button), Focused);
            }
        }

        /// <summary>The system repeats a key that stays down, and a line of text hears that: the Enter that opened the window is not one for it.</summary>
        [UnityTest]
        public IEnumerator HeldEnter_OpensAWindow_AndDoesNothingInIt(){
            Saved("World", Noon);
            yield return Reload();
            yield return OpenWorlds();
            foreach ((string button, string window) in new[]{ ("worlds-new", "ask-new"), ("world-rename", "ask-rename"), ("world-delete", "ask-delete") }){
                At(button).Focus();
                Hold(Keys.enterKey);
                yield return Until(() => Shown(window), window);
                for (int i = 0; i < 20; i++){
                    Return();
                    yield return null;
                    Assert.IsTrue(Shown(window) && !WorldOpening.Covers, $"{window}: held, {i}");
                }

                Hold();
                yield return Frames(2);
                if (window != "ask-rename"){
                    yield return Tap(Keys.escapeKey);
                    continue;
                }

                Hold(Keys.enterKey);
                yield return null;
                Return();
                yield return ListRead();
                Hold();
                yield return Frames(2);
                Assert.IsFalse(Shown(window), "pressed again it counts");
            }

            Assert.AreEqual(1, Directory.GetDirectories(Saves).Length);
        }

        /// <summary>What the system sends to the element with the focus, once for every repeat.</summary>
        private void Return(){
            using KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.Return, EventModifiers.None);
            key.target = Focused;
            Focused?.SendEvent(key);
        }

        /// <summary>Unity takes W, A, S and D for arrows too.</summary>
        [UnityTest]
        public IEnumerator Letters_StayInTheLineTheyAreTypedIn(){
            Press("title-new");
            yield return Frames(3);
            TextField name = Root.Q<TextField>("new-name");
            Assert.IsTrue(name.Contains(Focused) || name == Focused);
            foreach (KeyControl key in new[]{ Keys.wKey, Keys.aKey, Keys.sKey, Keys.dKey }){
                yield return Tap(key);
                Assert.IsTrue(name.Contains(Focused) || name == Focused, key.name);
            }

            yield return Tap(Keys.downArrowKey);
            Assert.IsTrue(Root.Q("new-seed").Contains(Focused) || Root.Q("new-seed") == Focused);
        }

        // ── Settings ─────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Settings_HaveTheirWayOnTheTitleToo(){
            Press("title-settings");
            yield return Frames(3);
            Assert.AreSame(At("page-graphics"), Focused);
            yield return Tap(Keys.rightArrowKey);
            Assert.IsTrue(Root.Q("menu-draw-distance").Contains(Focused), "the first row");
            yield return Tap(Keys.leftArrowKey);
            Assert.AreSame(At("page-graphics"), Focused);
            yield return Walk(Keys.downArrowKey, "page-controls");
            Assert.IsTrue(Shown("controls-list"));
            yield return Walk(Keys.upArrowKey, "page-graphics", "settings-back");
            Assert.IsTrue(Shown("graphics-list"), "Back shows no other page");
            yield return Walk(Keys.upArrowKey, "page-controls");
            Assert.IsTrue(Shown("controls-list"), "round, and the page is shown");
            yield return Walk(Keys.downArrowKey, "settings-back");
            yield return Tap(Keys.enterKey);
            yield return Frames(3);
            Assert.AreSame(At("title-settings"), Focused, "back where it came from");
        }

        // ── Keys ─────────────────────────────────────────────────────────────

        private VisualElement Focused => Root.focusController.focusedElement as VisualElement;

        /// <summary>The key is down for a good second, which is longer than any of the short lines: it ends there, and does not go round.</summary>
        private IEnumerator HeldStops(KeyControl key, string end){
            Hold(key);
            float until = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            string at = Focused?.name;
            Hold();
            yield return Frames(2);
            Assert.AreEqual(end, at, $"{key.name} is held");
        }

        /// <summary>Presses the key once for each name, and that is what then has the focus.</summary>
        private IEnumerator Walk(KeyControl key, params string[] names){
            for (int i = 0; i < names.Length; i++){
                string from = Focused?.name;
                yield return Tap(key);
                Assert.AreEqual(names[i], Focused?.name, $"{key.name} from {from}");
            }
        }
    }
}
