using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Scripts.Screens;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using NUnit.Framework;
using Player;
using Saves;
using UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The main menu: what the title offers for the worlds that are there, the list, the small windows, the way into a world
    ///     and back, and that all of it works without a mouse.
    /// </summary>
    [Category(PlayModeTestTiers.UI)]
    public class MainMenuTests : MainMenuRig{
        // ── Title ────────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator WithoutAWorld_TheTitleOffersANewOne(){
            Assert.IsTrue(Shown("title-new") && Shown("title-settings") && Shown("title-quit"));
            Assert.IsFalse(Shown("title-continue") || Shown("title-broken") || Shown("title-worlds"));
            Assert.AreSame(At("title-new"), Root.focusController.focusedElement);
            Assert.AreEqual(CursorLockMode.None, UnityEngine.Cursor.lockState);
            Assert.IsFalse(Directory.Exists(Saves), "looking makes no folder");
            yield break;
        }

        [UnityTest]
        public IEnumerator ContinueNamesTheWorldPlayedLast_AlsoWhenItIsBroken(){
            Saved("Old", Noon);
            WorldSession last = Saved("Last", Noon.AddDays(1));
            yield return Reload();
            Assert.IsTrue(Shown("title-continue"));
            Assert.AreEqual("Last", Words("title-continue-name"));
            Assert.AreSame(At("title-continue"), Root.focusController.focusedElement);

            WorldSession.VersionForTests = "2.9.0";
            Change(last, "\"lastSaved\": \"[^\"]*\"", "\"lastSaved\": \"3.0.0\"");
            yield return Reload();
            Assert.IsFalse(Shown("title-continue"), "no other world in its place");
            Assert.AreEqual("Last", Words("title-broken-name"));
            Assert.AreEqual("Needs version 3.0.0", Words("title-broken-why"));
            Press("title-broken");
            yield return ListRead();
            Assert.AreEqual("Last", PickedName);
            Assert.IsFalse(At("world-play").enabledSelf);
            StringAssert.Contains("3.0.0", Words("world-why"));
        }

        // ── List ─────────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator TheListShowsEveryWorld_AndThePaneWhatIsKnown(){
            Saved("Harbour", DateTime.UtcNow.AddMinutes(1), 1337, 12 * 3600 + 300);
            WorldSession held = Saved("Busy", Noon.AddDays(1));
            WorldSession broken = Saved("Broken", Noon);
            File.WriteAllText(Path.Combine(broken.Folder, WorldSession.WorldName), "{");
            LogAssert.ignoreFailingMessages = true;
            using FileStream game = new(Path.Combine(held.Folder, WorldSession.LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            yield return Reload();
            yield return OpenWorlds();
            Assert.AreEqual(3, Root.Query<Button>(className: "world").ToList().Count);
            Assert.AreEqual("Harbour", PickedName);
            CollectionAssert.AreEqual(new[]{ "12 h 5 min", "1337" }, Root.Query<Label>(className: "fact__value").ToList().Select(l => l.text).Skip(1));
            Assert.IsTrue(At("world-play").enabledSelf);
            Assert.IsFalse(Shown("world-why"));

            Row("Busy").Focus();
            yield return Frames(2);
            Assert.AreEqual("Busy", Words("world-name"), "the pane goes with the focus");
            Assert.AreEqual("Already open", Row("Busy").Q<Label>(className: "state__text").text);
            Assert.IsFalse(At("world-play").enabledSelf);
            Assert.IsFalse(Shown("world-delete"), "a world somebody plays is left alone");

            Row(Path.GetFileName(broken.Folder)).Focus();
            yield return Frames(2);
            Assert.IsFalse(At("world-play").enabledSelf);
            Assert.IsTrue(Shown("world-why") && Shown("world-delete"));
            Assert.IsFalse(Shown("world-rename"));
            Press(Row(Path.GetFileName(broken.Folder)));
            yield return Frames(3);
            Assert.AreNotSame(At("world-delete"), Root.focusController.focusedElement, "Enter on a world never leads to Delete");
        }

        [UnityTest]
        public IEnumerator RenameAndDelete_ChangeTheListAndTheDisk(){
            WorldSession first = Saved("First", Noon.AddDays(2)), second = Saved("Second", Noon.AddDays(1));
            yield return Reload();
            yield return OpenWorlds();
            Press("world-rename");
            yield return Frames(3);
            TextField name = Root.Q<TextField>("rename-name");
            Assert.AreEqual("First", name.value);
            name.value = "   ";
            Press("rename-do");
            yield return null;
            Assert.IsTrue(Shown("ask-rename") && Shown("rename-problem"), "the window stays and says why");
            name.value = "Hill";
            Press("rename-do");
            yield return ListRead();
            Assert.IsFalse(Shown("ask-rename"));
            Assert.AreEqual("Hill", PickedName);
            Assert.AreEqual("Hill", WorldSession.Open(first.Folder).Name);

            Press("world-delete");
            yield return Frames(3);
            Assert.AreSame(At("delete-cancel"), Root.focusController.focusedElement, "Enter twice deletes nothing");
            StringAssert.Contains("Hill", Words("delete-title"));
            Press("delete-cancel");
            yield return null;
            Assert.IsTrue(Directory.Exists(first.Folder));
            Press("world-delete");
            yield return Frames(3);
            Press("delete-do");
            yield return ListRead();
            Assert.IsFalse(Directory.Exists(first.Folder));
            Assert.IsTrue(Directory.Exists(second.Folder));
            Assert.AreEqual("Second", PickedName);
            Press("world-delete");
            yield return Frames(3);
            Press("delete-do");
            yield return ListRead();
            Assert.IsTrue(Shown("worlds-nothing"));
            Assert.IsFalse(Shown("worlds-pane"));
            Press("worlds-back");
            yield return null;
            Assert.IsTrue(Shown("title-new"));
        }

        /// <summary>The list is read again while a window is open, and its world is not in it any more: no other one takes its place.</summary>
        [UnityTest]
        public IEnumerator AWorldThatGoes_ClosesItsWindow_AndNoOtherIsTouched([Values("delete", "rename")] string what){
            WorldSession first = Saved("First", Noon.AddDays(2)), second = Saved("Second", Noon.AddDays(1));
            yield return Reload();
            yield return OpenWorlds();
            Press("world-" + what);
            yield return Frames(3);
            if (what == "rename") Root.Q<TextField>("rename-name").value = "Hill";
            Directory.Delete(first.Folder, true);
            Menu.SendMessage("OnApplicationFocus", true);
            yield return ListRead();
            Press(At(what + "-do"));
            yield return ListRead();
            Assert.IsTrue(Directory.Exists(second.Folder), "the other world is still there");
            Assert.AreEqual("Second", WorldSession.Open(second.Folder).Name);
            Assert.IsFalse(Shown("ask-" + what));
            Assert.AreEqual("\"First\" is no longer there", Words("worlds-gone"));
            Assert.IsTrue(Shown("worlds-gone"));
            Assert.AreSame(Row("Second"), Root.focusController.focusedElement, "and not one of its buttons");

            Press("world-" + what);
            yield return Frames(3);
            Assert.IsFalse(Shown("worlds-gone"), "said once");
        }

        /// <summary>The list on the screen does not know it yet when the button is pressed.</summary>
        [UnityTest]
        public IEnumerator AWorldThatIsGoneAlready_IsSaidAfterTheButton([Values("delete", "rename")] string what){
            WorldSession first = Saved("First", Noon.AddDays(2)), second = Saved("Second", Noon.AddDays(1));
            yield return Reload();
            yield return OpenWorlds();
            Press("world-" + what);
            yield return Frames(3);
            Directory.Delete(first.Folder, true);
            Press(what + "-do");
            yield return ListRead();
            Assert.IsTrue(Directory.Exists(second.Folder));
            Assert.IsFalse(Shown("ask-" + what));
            Assert.AreEqual("\"First\" is no longer there", Words("worlds-gone"));
        }

        [UnityTest]
        public IEnumerator AWorldThatGoes_WhileItIsAskedFor_LeadsToTheList(){
            WorldSession first = Saved("First", Noon.AddDays(2)), second = Saved("Second", Noon.AddDays(1));
            Change(first, "\"settingsHash\": \"[^\"]*\"", "\"settingsHash\": \"another\"");
            yield return Reload();
            Press("title-continue");
            yield return Until(() => !WorldOpening.Covers, "the picture stays");
            yield return Frames(3);
            Assert.IsTrue(Shown("ask-check"));
            Directory.Delete(first.Folder, true);
            Menu.SendMessage("OnApplicationFocus", true);
            yield return ListRead();
            Press(At("check-play"));
            yield return ListRead();
            Assert.IsFalse(WorldOpening.Covers, "no other world opens");
            Assert.IsFalse(Shown("ask-check"));
            Assert.IsTrue(Shown("worlds"));
            Assert.AreEqual("\"First\" is no longer there", Words("worlds-gone"));
            Assert.AreEqual("Second", PickedName);
            Assert.IsTrue(Directory.Exists(second.Folder));
        }

        // ── Names ────────────────────────────────────────────────────────────

        /// <summary>A name is shown as it was typed, whatever it looks like: a part that nobody can see would be missing when it counts.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator NamesAndSeeds_AreNeverTakenForAStyle(){
            const string name = "<alpha=#00>A", seed = "<size=0>7";
            WorldSession saved = Saved(name, Noon);
            Change(saved, "\"seedText\": \"[^\"]*\"", $"\"seedText\": \"{seed}\"");
            Change(saved, "\"settingsHash\": \"[^\"]*\"", "\"settingsHash\": \"another\"");
            yield return Reload();
            AssertPlain("title", Root.Q("title"), name);
            yield return OpenWorlds();
            AssertPlain("list", Root.Q("worlds-list"), name);
            AssertPlain("pane", Root.Q("worlds-pane"), name);
            AssertPlain("seed", Root.Q("world-facts"), seed);
            Press("world-delete");
            yield return Frames(3);
            AssertPlain("delete", Root.Q("ask-delete"), name);
            Menu.Back();
            Press("world-rename");
            yield return Frames(3);
            AssertPlain("rename", Root.Q("ask-rename"), name);
            Menu.Back();
            Assert.IsEmpty(Root.Query<TextElement>().Where(e => e.enableRichText && e.text.Length > 0).ToList().Select(e => $"{e.name} {e.text}"), "the whole menu");

            Press("world-play");
            yield return Until(() => !WorldOpening.Covers, "the picture stays");
            yield return Frames(3);
            Press("check-play");
            yield return null;
            AssertPlain("opening", Object.FindFirstObjectByType<WorldOpening>().GetComponent<UIDocument>().rootVisualElement, name);
            yield return Playing();
            HudController hud = Object.FindFirstObjectByType<HudController>();
            hud.SetMenu(true);
            yield return Frames(2);
            AssertPlain("Esc menu", hud.Root, name);
            Assert.IsFalse(hud.Root.Q<Label>("failed-reason").enableRichText, "a reason may have the name in it");
        }

        private static void AssertPlain(string where, VisualElement page, string text){
            List<TextElement> shown = page.Query<TextElement>().Where(e => e.text.Contains(text)).ToList();
            Assert.IsNotEmpty(shown, $"{where} shows it");
            Assert.IsEmpty(shown.Where(e => e.enableRichText).Select(e => e.name), where);
        }

        // ── Into a world and back ────────────────────────────────────────────

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator ANewWorldIsPlayed_LeftForTheMenu_AndContinued(){
            PanelSettings panel = Menu.GetComponent<UIDocument>().panelSettings;
            ViewSettings.HudSize = HudScale.Steps.Length - 1; // both menus change the one panel they share
            float large = panel.scale;
            Press("title-new");
            yield return Frames(3);
            Assert.AreEqual("World 1", Root.Q<TextField>("new-name").value);
            Root.Q<TextField>("new-name").value = "Meadow";
            Root.Q<TextField>("new-seed").value = "coral";
            Press(At("new-create"));
            Press(At("new-create"));
            Assert.IsTrue(WorldOpening.Covers);
            yield return Playing();
            string folder = WorldSession.Folders(Saves).Single();
            Assert.AreEqual("Meadow", WorldSession.Current.Name);
            Assert.AreEqual(WorldFolders.Seed("coral"), VoxelWorld.Instance.Description.Seed);

            Assert.AreEqual(large, panel.scale, "the HUD is as large as the menu");
            yield return Leave("Meadow");
            Assert.AreEqual(large, panel.scale);
            Assert.IsFalse(WorldSession.IsPlayed(folder), "nobody holds the world any more");
            Assert.IsNull(VoxelWorld.RequestedWorld);
            Assert.AreEqual(CursorLockMode.None, UnityEngine.Cursor.lockState);
            Assert.AreEqual("Meadow", Words("title-continue-name"));
            Press("title-continue");
            Press(At("title-continue"));
            yield return Playing();
            Assert.AreEqual(folder, WorldSession.Current.Folder);
            Assert.AreEqual("coral", WorldSession.Current.World.seedText);
            yield return Leave("Meadow");
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator WhatThePlayerShouldKnow_IsAskedBeforeTheWorldOpens(){
            WorldSession saved = Saved("Village", Noon);
            File.WriteAllText(Path.Combine(saved.Folder, "voxels.json"), "{ \"format\": 1, \"voxels\": [ { \"name\": \"std:Torch\" }, { \"name\": \"std:MarbleStairs\" } ] }");
            Change(saved, "\"settingsHash\": \"[^\"]*\"", "\"settingsHash\": \"another\"");
            yield return Reload();
            Press("title-continue");
            yield return Until(() => !WorldOpening.Covers, "the picture stays");
            yield return Frames(3);
            Assert.IsTrue(Shown("ask-check"));
            Assert.AreEqual("1 kind of block is missing", Words("check-title"));
            StringAssert.Contains("does not have it.", Words("check-missing"));
            Assert.AreEqual("Marble stairs", Root.Q("check-list").Q<Label>().text);
            Assert.IsTrue(Shown("check-changed"));
            Assert.IsNull(WorldSession.Current);
            Assert.IsFalse(WorldSession.IsPlayed(saved.Folder), "nobody holds it while the question stands");
            Press("check-play");
            yield return Playing();
            Assert.AreEqual(saved.Folder, WorldSession.Current.Folder);
        }

        [UnityTest]
        public IEnumerator AWorldThatIsTakenMeanwhile_LeadsToTheListWithTheReason(){
            WorldSession saved = Saved("Shared", Noon);
            yield return Reload();
            using (new FileStream(Path.Combine(saved.Folder, WorldSession.LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)){
                Press("title-continue");
                yield return Until(() => !WorldOpening.Covers, "the picture stays");
                yield return ListRead();
                Assert.AreEqual(MenuScene.Name, SceneManager.GetActiveScene().name);
                Assert.AreEqual("Shared", PickedName);
                Assert.IsTrue(Shown("world-why"));
                Assert.IsFalse(At("world-play").enabledSelf);
            }

            Menu.SendMessage("OnApplicationFocus", true);
            yield return ListRead();
            Assert.IsTrue(At("world-play").enabledSelf, "the other game has let go of it");
        }

        private static IEnumerator Playing(){
            yield return Until(() => SceneManager.GetActiveScene().name == GameScene.Name, "the game scene");
            Assert.IsFalse(WorldFailure.Happened, WorldFailure.Reason);
            PlayerManager player = Object.FindFirstObjectByType<PlayerManager>();
            yield return Until(() => !WorldOpening.Covers, "the picture stays");
            Assert.IsTrue(player.PlayerEnabled, "the picture goes when the player can move");
        }

        private IEnumerator Leave(string world){
            HudController hud = Object.FindFirstObjectByType<HudController>();
            hud.SetMenu(true);
            yield return Frames(2);
            Assert.AreEqual(world, hud.Root.Q<Label>("menu-world").text);
            Press(hud.Root.Q<Button>("menu-leave"));
            yield return Until(() => SceneManager.GetActiveScene().name == MenuScene.Name, "the menu");
            yield return Frames(2);
            FindMenu();
            yield return Frames(3);
            Assert.IsTrue(VoxelWorld.Instance == null && DataImporter.Instance == null, "no engine on the title");
        }

        // ── Keys ─────────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Escape_GoesOneStepBackFromEverywhere(){
            Saved("World 1", Noon);
            yield return Reload();
            yield return OpenWorlds();
            foreach ((string button, string window) in new[]{ ("worlds-new", "ask-new"), ("world-rename", "ask-rename"), ("world-delete", "ask-delete") }){
                Press(button);
                yield return Frames(3);
                Assert.IsTrue(Shown(window), window);
                yield return Tap(Keys.escapeKey);
                Assert.IsFalse(Shown(window), window);
                Assert.IsTrue(Shown("worlds"));
                Assert.AreSame(At(button), Root.focusController.focusedElement, "the focus is back where it was");
            }

            yield return Tap(Keys.escapeKey);
            Assert.IsTrue(Shown("title") && !Shown("worlds"));
            Press("title-settings");
            yield return Frames(2);
            Assert.IsTrue(Shown("menu-settings-page") && !Shown("title"));
            yield return Tap(Keys.escapeKey);
            Assert.IsTrue(Shown("title") && !Shown("menu-settings-page"));
            yield return Tap(Keys.escapeKey);
            Assert.IsTrue(Shown("title"), "on the title it does nothing");
        }

        [UnityTest]
        public IEnumerator EveryButtonIsReachedWithoutAMouse(){
            Saved("One", Noon);
            Saved("Two", Noon.AddDays(1));
            yield return Reload();
            AssertAllReached(Root.Q("title"));
            yield return OpenWorlds();
            AssertAllReached(Root.Q("worlds"));
            foreach (string button in new[]{ "worlds-new", "world-rename", "world-delete" }){
                Press(button);
                yield return Frames(3);
                AssertAllReached(Root.Q(button == "worlds-new" ? "ask-new" : button == "world-rename" ? "ask-rename" : "ask-delete"));
                Menu.Back();
                yield return Frames(2);
            }
        }

        /// <summary>From what has the focus, the four directions lead to every button of the page and never out of it.</summary>
        private void AssertAllReached(VisualElement page){
            FocusController focus = Root.focusController;
            HashSet<VisualElement> wanted = page.Query<Button>().Where(b => b.enabledInHierarchy && IsShown(b)).ToList().ToHashSet<VisualElement>();
            HashSet<Focusable> seen = new(){ focus.focusedElement };
            Queue<Focusable> open = new(seen);
            while (open.Count > 0){
                Focusable from = open.Dequeue();
                foreach (NavigationMoveEvent.Direction direction in new[]{ NavigationMoveEvent.Direction.Up, NavigationMoveEvent.Direction.Down, NavigationMoveEvent.Direction.Left, NavigationMoveEvent.Direction.Right }){
                    from.Focus();
                    using (NavigationMoveEvent move = NavigationMoveEvent.GetPooled(direction)){
                        move.target = (VisualElement)focus.focusedElement;
                        ((VisualElement)focus.focusedElement).SendEvent(move);
                    }

                    Focusable to = focus.focusedElement;
                    Assert.IsTrue(to is VisualElement at && page.Contains(at), $"{page.name}: {direction} from {(from as VisualElement)?.name} stays on the page");
                    if (seen.Add(to)) open.Enqueue(to);
                }
            }

            wanted.ExceptWith(seen.OfType<VisualElement>());
            Assert.IsEmpty(wanted.Select(b => b.name == "" ? string.Join(" ", b.GetClasses()) : b.name), $"{page.name}: not reached");
        }

        private static bool IsShown(VisualElement element){
            for (; element != null; element = element.parent)
                if (element.resolvedStyle.display == DisplayStyle.None) return false;
            return true;
        }

        // ── Settings ─────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator SettingsWithoutAWorld_CountForTheNextOne(){
            string[] keys ={ "settings.drawDistance", "settings.textureFilter" };
            int[] Kept() => keys.Select(key => PlayerPrefs.GetInt(key, -1)).ToArray();
            int[] players = Kept();
            int distance = VoxelWorld.RequestedDrawDistance;
            VoxelTextureFilterMode? textures = DataImporter.RequestedTextureFilterMode;
            try{
                Press("title-settings");
                yield return Frames(3);
                Button field = Root.Q("menu-draw-distance").Q<Button>(className: "field");
                int picked = field.text == "8" ? 6 : 8;
                Press(field);
                Press(Root.Q("choice-list").Query<Button>(className: "entry").Where(e => e.text == $"{picked}").First());
                yield return Frames(2);
                Assert.AreEqual($"{picked}", field.text);
                Assert.AreEqual(picked, VoxelWorld.RequestedDrawDistance);
                Assert.IsFalse(Shown("menu-draw-line"), "nothing to apply without a world");
                foreach (Button tile in Root.Q("menu-texture-filter").Query<Button>(className: "t").ToList()){
                    Press(tile);
                    Assert.IsTrue(tile.ClassListContains("t--on"), tile.text);
                    Assert.AreEqual(GameSettings.CurrentTextureMode, DataImporter.RequestedTextureFilterMode);
                    CollectionAssert.AreEqual(players, Kept(), "nothing is saved for the player");
                }
            }
            finally{
                GameSettings.ForgetPicks();
                VoxelWorld.RequestedDrawDistance = distance;
                DataImporter.RequestedTextureFilterMode = textures;
            }
        }
    }
}
