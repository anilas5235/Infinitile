using System;
using System.Collections;
using System.IO;
using System.Text.RegularExpressions;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Screens;
using Engine.Scripts.World;
using NUnit.Framework;
using Saves;
using UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The main menu drawn into a picture of any size, with the saved worlds in a folder of the test and a keyboard of the
    ///     test. No window is needed, and neither the worlds nor the settings of the person at the PC are touched.
    /// </summary>
    public abstract class MainMenuRig{
        private const float Timeout = 120f;
        private const int Small = 2;
        protected static readonly DateTime Noon = new(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);

        private PlayerKeyboard _keys;
        private RenderTexture _screen;

        /// <summary>What is drawn, of the menu and of the HUD in the game.</summary>
        protected RenderTexture Picture => _screen;

        protected string Saves{ get; private set; }
        protected MainMenuController Menu{ get; private set; }
        protected VisualElement Root{ get; private set; }
        protected Keyboard Keys => _keys.Keys;

        [UnitySetUp]
        public IEnumerator SetUp(){
            AutomatedRun.Active = true;
            GameSettings.ForgetPicks();
            PlayModeFixtures.SetAssetDrawDistance(Small);
            Saves = Path.Combine(Path.GetTempPath(), "infinitile-tests-" + Guid.NewGuid().ToString("N"));
            SaveFolder.ForTests = Saves;
            if (WorldSaver.Instance) WorldSaver.Instance.QuitAnyway();
            _screen = new RenderTexture(1920, 1080, 24);
            _keys = new PlayerKeyboard();
            yield return Reload();
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            LogAssert.ignoreFailingMessages = false;
            WorldSession.VersionForTests = null;
            yield return Until(() => !WorldOpening.Covers, "a world is still being opened");
            if (WorldSaver.Instance) WorldSaver.Instance.QuitAnyway();
            SaveFolder.ForTests = null;
            ViewSettings.HudSize = HudScale.Normal;
            PanelSettings panel = Object.FindFirstObjectByType<UIDocument>().panelSettings;
            MenuScene.Load();
            yield return Frames(2);
            WorldSession.Current = null;
            _keys.Dispose();
            panel.targetTexture = null;
            Object.Destroy(_screen);
            if (Directory.Exists(Saves)) Directory.Delete(Saves, true);
        }

        /// <summary>The menu starts again, as after the start of the game.</summary>
        protected IEnumerator Reload(){
            MenuScene.Load();
            yield return Frames(2);
            FindMenu();
            yield return Frames(3);
        }

        protected void FindMenu(){
            Menu = Object.FindFirstObjectByType<MainMenuController>();
            Assert.IsNotNull(Menu, "the menu is there");
            UIDocument document = Menu.GetComponent<UIDocument>();
            document.panelSettings.targetTexture = _screen;
            Root = document.rootVisualElement.Q("main-menu");
        }

        protected RenderTexture Screen(int width, int height){
            RenderTexture old = _screen;
            _screen = new RenderTexture(width, height, 24);
            Menu.GetComponent<UIDocument>().panelSettings.targetTexture = _screen;
            Object.Destroy(old);
            return _screen;
        }

        // ── Worlds on the disk ───────────────────────────────────────────────

        protected WorldSession Saved(string name, DateTime played, int seed = 5, double seconds = 90){
            WorldSession session = WorldSession.Create(Saves, name, seed);
            session.Remember(12f, seconds);
            Assert.IsTrue(session.Save(), session.Problem);
            Change(session, "\"lastPlayed\": \"[^\"]*\"", $"\"lastPlayed\": \"{SaveJson.Time(played)}\"");
            return session;
        }

        protected static void Change(WorldSession session, string pattern, string with){
            string file = Path.Combine(session.Folder, WorldSession.WorldName), text = File.ReadAllText(file);
            Assert.IsTrue(Regex.IsMatch(text, pattern), pattern);
            File.WriteAllText(file, Regex.Replace(text, pattern, with));
        }

        // ── The menu ─────────────────────────────────────────────────────────

        protected Button At(string name){
            Button button = Root.Q<Button>(name);
            Assert.IsNotNull(button, name);
            return button;
        }

        /// <summary>Enter on this button, as the keyboard and the gamepad do it.</summary>
        protected void Press(string name){
            Assert.IsTrue(Shown(name), $"{name} can be seen");
            At(name).Focus();
            Press(At(name));
        }

        protected static void Press(VisualElement element){
            using NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled();
            submit.target = element;
            element.SendEvent(submit);
        }

        protected bool Shown(string name){
            VisualElement at = Root.Q(name);
            Assert.IsNotNull(at, name);
            for (; at != null; at = at.parent)
                if (at.resolvedStyle.display == DisplayStyle.None || at.resolvedStyle.visibility == Visibility.Hidden) return false;
            return true;
        }

        protected string Words(string name) => Root.Q<Label>(name).text;

        /// <summary>The name on the row with the yellow frame.</summary>
        protected string PickedName => Root.Q(className: "world--on")?.Q<Label>(className: "world__name").text;

        protected VisualElement Row(string world){
            VisualElement row = Root.Query<Button>(className: "world").Where(r => r.Q<Label>(className: "world__name").text == world).First();
            Assert.IsNotNull(row, $"{world} is in the list");
            return row;
        }

        protected IEnumerator OpenWorlds(){
            Press("title-worlds");
            yield return ListRead();
        }

        /// <summary>The list is read on another thread.</summary>
        protected IEnumerator ListRead(){
            yield return null;
            yield return Until(() => !Menu.Reading, "the list was not read");
            yield return Frames(3);
        }

        protected IEnumerator Tap(KeyControl key){
            _keys.Hold(key);
            yield return Frames(2);
            _keys.Hold();
            yield return Frames(2);
        }

        /// <summary>This key is down from now on; without one, all are up.</summary>
        protected void Hold(KeyControl key = null){
            if (key == null) _keys.Hold();
            else _keys.Hold(key);
        }

        /// <summary>The key stays down until this is so; then it is let go of.</summary>
        protected IEnumerator Held(KeyControl key, Func<bool> done){
            _keys.Hold(key);
            yield return Until(done, $"{key.name} does not lead there");
            _keys.Hold();
            yield return Frames(2);
        }

        protected static IEnumerator Frames(int count){
            for (int i = 0; i < count; i++) yield return null;
        }

        protected static IEnumerator Until(Func<bool> done, string message){
            float deadline = Time.realtimeSinceStartup + Timeout;
            while (!done()){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail(message);
                yield return null;
            }
        }
    }
}
