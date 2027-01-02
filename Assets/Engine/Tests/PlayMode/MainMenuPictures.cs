using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using Saves;
using UI;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Engine.Tests.PlayMode{
    /// <summary>Draws every screen of the main menu into <c>Logs/menu</c>, to be looked at.</summary>
    [Explicit(PlayModeTestTiers.ReportReason)]
    [Category(PlayModeTestTiers.Report)]
    public class MainMenuPictures : MainMenuRig{
        private string _prefix;

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator EveryScreen(){
            LogAssert.ignoreFailingMessages = true;
            yield return Save("title-empty");
            Change(Saved("Desert town", DateTime.UtcNow.AddDays(1), 1), "\"lastSaved\": \"[^\"]*\"", "\"lastSaved\": \"99.0.0\"");
            WorldSession.VersionForTests = "2.1.0";
            yield return Reload();
            yield return Save("title-broken");
            yield return OpenWorlds();
            foreach (string folder in Directory.GetDirectories(Saves)) Directory.Delete(folder, true);
            Menu.SendMessage("OnApplicationFocus", true);
            yield return Save("worlds-empty"); // as after the last world was deleted
            Worlds();
            yield return Reload();
            yield return OpenWorlds();
            Directory.Delete(Directory.GetDirectories(Saves, "river-house-*")[0], true);
            Menu.SendMessage("OnApplicationFocus", true);
            yield return ListRead();
            yield return Save("worlds-gone"); // another program took the picked world away
            foreach (string folder in Directory.GetDirectories(Saves)) Directory.Delete(folder, true);
            Worlds();
            yield return Reload();
            foreach ((string name, int width, int height) in new[]{ ("hd", 1920, 1080), ("uhd", 3840, 2160), ("4-3", 1600, 1200), ("small", 1280, 720) }){
                _prefix = name + "-";
                Screen(width, height);
                yield return Reload();
                yield return Screens(name == "hd");
            }

            _prefix = "large-";
            Screen(1920, 1080);
            ViewSettings.HudSize = Engine.Scripts.Screens.HudScale.Steps.Length - 1;
            yield return Reload();
            yield return Screens(false);
        }

        private IEnumerator Screens(bool all){
            yield return Save("title");
            if (all){
                using (NavigationMoveEvent down = NavigationMoveEvent.GetPooled(NavigationMoveEvent.Direction.Down)){
                    down.target = At("title-continue");
                    At("title-continue").SendEvent(down);
                }

                yield return Save("title-keys");
            }

            yield return OpenWorlds();
            yield return Frames(4);
            yield return Save("worlds");
            foreach ((string button, string name) in new[]{ ("worlds-new", "new"), ("world-rename", "rename"), ("world-delete", "delete") }){
                Press(button);
                yield return Save(name);
                Menu.Back();
                yield return Frames(2);
            }

            if (!all){
                yield return Longest(Row("River house"), "worlds");
                Menu.Back();
                yield return Frames(2);
                Press("title-settings");
                yield return Pages(Root);
                yield break;
            }

            foreach (string world in new[]{ "Desert town", "Test flight", "Snow castle" }){
                Row(world).Focus();
                yield return Save("worlds-" + world.Replace(' ', '-').ToLowerInvariant());
            }

            Root.Q<Button>(className: "world").Focus();
            using (NavigationMoveEvent move = NavigationMoveEvent.GetPooled(NavigationMoveEvent.Direction.Down)){
                move.target = Root.Q<Button>(className: "world");
                Root.Q<Button>(className: "world").SendEvent(move);
            }

            yield return Save("worlds-keys");
            Row("Coral bay").Focus();
            yield return Frames(2);
            Press("world-play");
            yield return Until(() => !WorldOpening.Covers, "the picture stays");
            yield return Save("check");
            Menu.Back();
            Menu.Back();
            yield return Frames(2);
            Press("title-settings");
            yield return Save("settings");
            Menu.Back();
            yield return Frames(2);
            Press("title-continue");
            yield return Save("opening", 2);
            yield return Until(() => !WorldOpening.Covers, "the picture stays");
            HudController hud = UnityEngine.Object.FindFirstObjectByType<HudController>();
            hud.SetMenu(true);
            yield return Save("pause");
            _prefix += "pause-";
            yield return Tap(Keys.downArrowKey);
            yield return Save("keys");
            yield return Tap(Keys.enterKey);
            yield return Pages(hud.GetComponent<UIDocument>().rootVisualElement);
            _prefix = _prefix.Replace("pause-", "");
            MenuScene.Load();
            yield return Frames(3);
            FindMenu();
            yield return Frames(3);
        }

        /// <summary>Both pages of the settings, on the way down with the key held, and at the end.</summary>
        private IEnumerator Pages(VisualElement root){
            foreach (string page in new[]{ "graphics", "controls" }){
                yield return Frames(3);
                Press(root.Q<Button>($"page-{page}"));
                yield return Frames(3);
                yield return Save(page);
                yield return Longest(null, page);
            }
        }

        private IEnumerator Longest(VisualElement from, string name){
            from?.Focus();
            Hold(Keys.downArrowKey);
            yield return new WaitForSecondsRealtime(0.8f);
            yield return Save(name + "-held");
            yield return new WaitForSecondsRealtime(3f);
            Hold();
            yield return Save(name + "-end");
        }

        private void Worlds(){
            DateTime now = DateTime.UtcNow;
            Saved("River house", now.AddMinutes(-20), 1337, 12 * 3600 + 300);
            WorldSession coral = Saved("Coral bay", now.AddDays(-1), 77, 3 * 3600 + 2400);
            File.WriteAllText(Path.Combine(coral.Folder, "voxels.json"), "{ \"format\": 1, \"voxels\": [ { \"name\": \"std:MarbleStairs\" }, { \"name\": \"std:RedLantern\" }, { \"name\": \"std:OakFence\" } ] }");
            Change(coral, "\"settingsHash\": \"[^\"]*\"", "\"settingsHash\": \"another\"");
            Change(Saved("Snow castle", now.AddDays(-4), 902114, 8 * 3600 + 720), "\"seedText\": \"\"", "\"seedText\": \"the quick brown fox jumps over the lazy dog and runs away at last\"");
            WorldSession desert = Saved("Desert town", now.AddDays(-5), 88231, 5 * 3600 + 1800);
            Change(desert, "\"lastSaved\": \"[^\"]*\"", "\"lastSaved\": \"2.3.0\"");
            Change(desert, "\"format\": 1", "\"format\": 2");
            WorldSession broken = Saved("Test flight", now.AddDays(-9), 5, 1200);
            File.WriteAllText(Path.Combine(broken.Folder, WorldSession.WorldName), "{ \"name\": \"Test flight\" }");
            foreach (string file in Directory.GetFiles(broken.Folder)) File.SetLastWriteTimeUtc(file, now.AddDays(-9)); // its own time is gone
            Saved("The long road to the northern li", now.AddDays(-12), 3, 31 * 3600 + 120);
            Saved("Volcano", now.AddDays(-20), 55, 2 * 3600 + 900);
            Saved("Old oak", now.AddDays(-400), 9, 3900);
        }

        private IEnumerator Save(string name, int after = 4){
            RenderTexture from = Picture;
            if (after > 2) yield return new WaitForSecondsRealtime(0.3f); // a pressed button comes up again
            yield return Frames(after - 1);
            RenderTexture.active = from; // the panel draws over what is there, as over the world on the screen
            GL.Clear(true, true, new Color(0.45f, 0.6f, 0.75f));
            RenderTexture.active = null;
            yield return null;
            Texture2D picture = new(from.width, from.height, TextureFormat.RGB24, false);
            RenderTexture.active = from;
            picture.ReadPixels(new Rect(0, 0, from.width, from.height), 0, 0);
            RenderTexture.active = null;
            string folder = Path.Combine(Application.dataPath, "..", "Logs", "menu");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, _prefix + name + ".png"), picture.EncodeToPNG());
            UnityEngine.Object.Destroy(picture);
        }
    }
}
