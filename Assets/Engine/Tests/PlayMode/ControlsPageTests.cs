using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Scripts.Controls;
using Engine.Scripts.Diagnostics;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The Controls page in the running game: keys are changed on the real page with a keyboard and a mouse of the test,
    ///     and then the game is asked what it does. No window is needed. The player's own saved keys are neither read nor
    ///     written.
    /// </summary>
    [Category(PlayModeTestTiers.UI)]
    public class ControlsPageTests : PlayerEdgeCaseRig{
        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Type KeyBindings = Type.GetType("UI.KeyBindings, Assembly-CSharp", true);
        private static readonly Type ControlSettings = Type.GetType("Player.ControlSettings, Assembly-CSharp", true);

        private MonoBehaviour _hudController;
        private VisualElement _hud;
        private PanelSettings _panel;
        private RenderTexture _screen;
        private Keyboard _keyboard;
        private Mouse _mouse;
        private PlayerInput _playerInput;
        private InputDevice[] _playersDevices;
        private InputSettings.BackgroundBehavior _background;
        private InputSettings.EditorInputBehaviorInPlayMode _editorInput;

        [UnitySetUp]
        public IEnumerator SetUpPage(){
            InputSettings settings = InputSystem.settings;
            _background = settings.backgroundBehavior;
            _editorInput = settings.editorInputBehaviorInPlayMode;
            settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;

            UIDocument document = Object.FindObjectsByType<UIDocument>(FindObjectsSortMode.None)
                .First(d => d.rootVisualElement?.Q("hud") != null);
            _hudController = (MonoBehaviour)document.GetComponent("HudController");
            _hud = document.rootVisualElement.Q("hud");
            _panel = document.panelSettings;
            Screen(1920, 1080);

            _playerInput = Object.FindFirstObjectByType<PlayerInput>();
            _playersDevices = _playerInput.devices.ToArray();
            _keyboard = InputSystem.AddDevice<Keyboard>();
            _mouse = InputSystem.AddDevice<Mouse>();
            _playerInput.ActivateInput();
            _playerInput.SwitchCurrentControlScheme("Keyboard&Mouse", _keyboard, _mouse);
            Shipped();
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDownPage(){
            _hudController.SendMessage("SetInventory", false);
            _hudController.SendMessage("SetMenu", false);
            Shipped();
            InputSystem.RemoveDevice(_keyboard);
            InputSystem.RemoveDevice(_mouse);
            if (_playersDevices.Length > 0) _playerInput.SwitchCurrentControlScheme(_playersDevices);
            _panel.targetTexture = null;
            Object.Destroy(_screen);
            InputSystem.settings.backgroundBehavior = _background;
            InputSystem.settings.editorInputBehaviorInPlayMode = _editorInput;
            yield return null;
        }

        // ── Changing keys ────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator PickedKey_ActsInsteadOfTheOldOne_AndIsShown(){
            yield return OpenPage();
            yield return Pick(Caps("Inventory")[0], _keyboard.kKey);
            Assert.AreEqual("K", TextOf(Caps("Inventory")[0]));
            yield return Pick(Caps("Slot 4")[0], _keyboard.qKey);
            Assert.AreEqual("Q", TextOf(Caps("Slot 4")[0]));
            Assert.AreEqual("Q", SlotCorner(3), "the corner of the hotbar slot");
            CollectionAssert.Contains(Texts(_hud, "hint__key"), "K", "the hints");
            yield return ClosePage();

            yield return Tap(_keyboard.eKey);
            Assert.IsFalse(Shown("inventory"), "the old key does nothing");
            yield return Tap(_keyboard.kKey);
            Assert.IsTrue(Shown("inventory"), "the new key opens the inventory");
            yield return Tap(_keyboard.escapeKey);
            Assert.IsFalse(Shown("inventory"));

            yield return Tap(_keyboard.digit1Key);
            Assert.IsTrue(SlotOn(0));
            yield return Tap(_keyboard.digit4Key);
            Assert.IsTrue(SlotOn(0), "the old key does nothing");
            yield return Tap(_keyboard.qKey);
            Assert.IsTrue(SlotOn(3), "the new key picks the slot");
        }

        [UnityTest]
        public IEnumerator SecondKey_ActsBesideTheFirst(){
            yield return OpenPage();
            Assert.AreEqual("", TextOf(Caps("Inventory")[1]));
            yield return Pick(Caps("Inventory")[1], _keyboard.numpad5Key);
            Assert.AreEqual("Num 5", TextOf(Caps("Inventory")[1]));
            yield return Pick(Caps("Slot 7")[1], _keyboard.qKey);
            Assert.AreEqual("7", SlotCorner(6), "the hotbar shows the first key");
            yield return ClosePage();
            foreach (KeyControl key in new[]{ _keyboard.digit7Key, _keyboard.qKey }){
                yield return Tap(_keyboard.digit1Key);
                Assert.IsTrue(SlotOn(0));
                yield return Tap(key);
                Assert.IsTrue(SlotOn(6), $"{key.name} picks slot 7");
            }

            foreach (KeyControl key in new[]{ _keyboard.eKey, _keyboard.numpad5Key }){
                yield return Tap(key);
                Assert.IsTrue(Shown("inventory"), $"{key.name} opens the inventory");
                yield return Tap(_keyboard.escapeKey);
            }
        }

        /// <summary>In a slow frame a key can be down and up again before the game looks.</summary>
        [UnityTest]
        public IEnumerator SlotKey_DownAndUpWithinOneFrame_PicksItsSlot(){
            yield return Tap(_keyboard.digit1Key);
            Assert.IsTrue(SlotOn(0));
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.Digit5));
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
            yield return Frames(2);
            Assert.IsTrue(SlotOn(4));
        }

        [UnityTest]
        public IEnumerator Esc_ChangesNothing_AndTheMenuStays(){
            yield return OpenPage();
            string before = Table.Save();
            Press(Caps("Sprint")[0]);
            yield return Frames(3);
            Assert.IsTrue(Shown("key-catcher"), "the page waits for a key");
            yield return Tap(_keyboard.escapeKey);
            Assert.IsFalse(Shown("key-catcher"), "it waits no longer");
            Assert.IsTrue(Shown("menu") && Shown("menu-settings-page") && Shown("controls-list"), "the page is still open");
            Assert.AreEqual(before, Table.Save());
            Assert.AreEqual("L Shift", TextOf(Caps("Sprint")[0]));

            yield return Tap(_keyboard.pKey);
            Assert.AreEqual(before, Table.Save(), "a key pressed after that is no pick");
            yield return Tap(_keyboard.escapeKey);
            Assert.IsTrue(Shown("menu-main"), "Esc leads back again");
        }

        [UnityTest]
        public IEnumerator KeyInUse_SwapsTheTwo(){
            yield return OpenPage();
            yield return Pick(Caps("Sprint")[0], _keyboard.wKey);
            Assert.AreEqual("W", TextOf(Caps("Sprint")[0]));
            Assert.AreEqual("L Shift", TextOf(Caps("Forward")[0]));
            yield return ClosePage();

            InputAction move = InputSystem.actions.FindAction("Player/Move"), sprint = InputSystem.actions.FindAction("Player/Sprint");
            yield return Hold(_keyboard.leftShiftKey);
            Assert.AreEqual(Vector2.up, move.ReadValue<Vector2>(), "L Shift walks");
            Assert.IsFalse(sprint.IsPressed());
            yield return Hold(_keyboard.wKey);
            Assert.AreEqual(Vector2.zero, move.ReadValue<Vector2>());
            Assert.IsTrue(sprint.IsPressed(), "W sprints");
            yield return Hold();
        }

        [UnityTest]
        public IEnumerator Reset_OfOneAction_AndOfThePage(){
            yield return OpenPage();
            yield return Pick(Caps("Inventory")[0], _keyboard.kKey);
            yield return Pick(Caps("Move mode")[0], _keyboard.mKey);
            Press(RowOf("Inventory").Q<Button>(className: "kr__reset"));
            yield return null;
            Assert.AreEqual("E", TextOf(Caps("Inventory")[0]));
            Assert.AreEqual("M", TextOf(Caps("Move mode")[0]), "the other one keeps its new key");

            Set("SwitchSprint", true);
            Set("Sensitivity", 2f);
            Press(_hud.Q<Button>("controls-reset"));
            yield return null;
            Assert.AreEqual("G", TextOf(Caps("Move mode")[0]));
            Assert.IsFalse(Table.Changed);
            Assert.IsFalse((bool)Get("SwitchSprint"));
            Assert.AreEqual(1f, (float)Get("Sensitivity"));
            yield return ClosePage();
            yield return Tap(_keyboard.eKey);
            Assert.IsTrue(Shown("inventory"), "the shipped key acts again");
        }

        /// <summary>Saves and starts the page anew, as the next start of the game does, under a name of the test's own.</summary>
        [UnityTest]
        public IEnumerator SavedKeys_AreThereAfterAStart(){
            FieldInfo saveName = KeyBindings.GetField("_savedKey", Statics);
            string own = (string)saveName.GetValue(null), players = PlayerPrefs.GetString(own, "none");
            const string test = "test.controlsPage";
            yield return OpenPage();
            yield return Pick(Caps("Sprint")[0], _keyboard.wKey);
            yield return Pick(Caps("Inventory")[1], _keyboard.numpad5Key);
            string keys = Table.Save();
            try{
                saveName.SetValue(null, test);
                AutomatedRun.Active = false;
                Call("Commit");
                Assert.AreEqual(keys, PlayerPrefs.GetString(test, ""), "the keys are saved");
                Call("ForgetLastSession");
                Call("Ensure");
            }
            finally{
                AutomatedRun.Active = true;
                saveName.SetValue(null, own);
                PlayerPrefs.DeleteKey(test);
            }

            Assert.AreEqual(keys, Table.Save(), "the same keys after the start");
            Assert.AreEqual(players, PlayerPrefs.GetString(own, "none"), "the player's own keys");
            _hudController.enabled = false;
            _hudController.enabled = true;
            yield return OpenPage();
            Assert.AreEqual("W", TextOf(Caps("Sprint")[0]));
            yield return ClosePage();
            yield return Tap(_keyboard.numpad5Key);
            Assert.IsTrue(Shown("inventory"), "the saved second key acts");

            Table.Load("Hud/HotbarSlot/4=<Keyboard>/q", _ => true); // saved when a slot had one key only
            Assert.AreEqual("Hud/HotbarSlot/4=<Keyboard>/q|", Table.Save());
        }

        // ── Playing ──────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator SprintAndSneakOnToggle_InARealWalk(){
            yield return Room(12);
            yield return Enter(new float3(0.5f, 0f, -11f));
            float walk = Get<float>(Controller(false), "moveSpeed"), sneak = Get<float>(Controller(false), "sneakSpeed");
            Look(0f);
            yield return Speed(walk * 1.5f, "sprinting while the key is held", _keyboard.leftShiftKey);
            yield return Speed(walk, "walking once it is let go");

            yield return OpenPage();
            foreach (string row in new[]{ "Sprint", "Sneak" })
                Press(RowsOf(row).Select(r => r.Query<Button>().ToList().Find(b => b.text == "Toggle")).First(b => b != null));
            yield return ClosePage();

            yield return Tap(_keyboard.leftShiftKey);
            yield return Speed(walk * 1.5f, "sprinting after one press");
            yield return Tap(_keyboard.leftShiftKey);
            yield return Speed(walk, "walking after the next");
            yield return Tap(_keyboard.leftCtrlKey);
            yield return Speed(sneak, "sneaking after one press");
            Assert.IsTrue(Body.Sneaking);
            yield return Tap(_keyboard.leftCtrlKey);
            yield return Speed(walk, "walking after the next");
            Assert.IsFalse(Body.Sneaking);
        }

        [UnityTest]
        public IEnumerator MouseTurnsTheViewEquallyFar_AtAnyFrameRate(){
            MonoBehaviour look = (MonoBehaviour)Camera.transform.root.GetComponentInChildren(Type.GetType("Player.LookController, Assembly-CSharp", true));
            Transform turned = look.transform;
            List<Vector2> turns = new();
            foreach (int rate in new[]{ 30, 240 }){
                Time.captureDeltaTime = 1f / rate;
                yield return null;
                turned.rotation = Quaternion.identity;
                look.GetType().GetMethod("SetPitch")!.Invoke(look, new object[]{ 0f });
                int steps = rate / 5; // a fifth of a second
                for (int i = 0; i < steps; i++){
                    InputSystem.QueueStateEvent(_mouse, new MouseState{ delta = new Vector2(480f, -240f) / steps });
                    yield return null;
                }

                yield return null;
                turns.Add(new Vector2(turned.eulerAngles.y, (float)look.GetType().GetProperty("Pitch")!.GetValue(look)));
            }

            Assert.AreEqual(40f, turns[0].x, 0.1f, "480 counts at sensitivity 1");
            Assert.AreEqual(20f, turns[0].y, 0.1f, "240 counts down");
            Assert.AreEqual(turns[0].x, turns[1].x, 0.1f, "as far to the side at 240 frames a second as at 30");
            Assert.AreEqual(turns[0].y, turns[1].y, 0.1f, "as far down");
        }

        /// <summary>The hotbar and the hints are written before the page is opened for the first time.</summary>
        [UnityTest]
        public IEnumerator LettersTheFontLacks_AreEnglish_FromTheStart(){
            yield return OpenPage();
            yield return Pick(Caps("Slot 4")[0], _keyboard.qKey);
            yield return ClosePage();
            const string letters = "qwertyuiopasdfghjklzxcvbnm", russian = "йцукенгшщзфывапролдячсмить";
            for (int i = 0; i < letters.Length; i++){
                KeyControl key = _keyboard.TryGetChildControl<KeyControl>(letters[i].ToString());
                _ = key.displayName; // asks the system once, after that the name stays
                typeof(InputControl).GetProperty("displayName")!.GetSetMethod(true).Invoke(key, new object[]{ russian[i].ToString() });
            }

            Type.GetType("UI.KeyNames, Assembly-CSharp", true).GetProperty("Font", Statics)!.SetValue(null, null); // as when the game starts
            _hudController.enabled = false;
            _hudController.enabled = true;
            yield return Frames(2);
            Assert.AreEqual("Q", SlotCorner(3));
            CollectionAssert.Contains(Texts(_hud, "hint__key"), "E", "the hint of the inventory");
        }

        // ── The main page of the menu ────────────────────────────────────────

        [UnityTest]
        public IEnumerator Menu_ShowsTheVersion_OnItsMainPage(){
            _hudController.SendMessage("SetMenu", true);
            yield return Frames(2);
            Label version = _hud.Q<Label>("menu-version");
            Assert.AreEqual(Application.version, version.text);
            Assert.IsNotEmpty(version.text);
            Assert.IsTrue(Shown("menu-version"));
            foreach ((int width, int height) in new[]{ (1920, 1080), (1024, 768) }){
                Screen(width, height);
                yield return Frames(4);
                Rect at = version.worldBound, all = _hud.worldBound;
                Assert.IsTrue(at.width > 0f && at.xMin >= all.xMin && at.yMax <= all.yMax, $"{width} x {height}: at {at} on {all}");
                Assert.IsFalse(at.Overlaps(_hud.Q("menu-quit").worldBound), $"{width} x {height}: below the buttons");
            }

            Press(_hud.Q<Button>("menu-settings"));
            yield return Frames(2);
            Assert.IsFalse(Shown("menu-version"), "not beside the settings");
        }

        // ── The look of the page ─────────────────────────────────────────────

        [UnityTest]
        public IEnumerator EveryKeyStandsInItsColumn(){
            yield return OpenPage();
            yield return Pick(Caps("Console")[0], _keyboard.backspaceKey); // a wide one
            foreach ((int width, int height) in new[]{ (1920, 1080), (1024, 768) }){
                Screen(width, height);
                yield return Frames(4);
                List<Rect> columns = Page.Query(className: "kr__head").ToList().Select(head => head.worldBound).ToList();
                Assert.AreEqual(3, columns.Count);
                foreach (VisualElement cap in Page.Query(className: "key").ToList()){
                    Rect at = cap.worldBound, column = columns[ColumnOf(cap)];
                    Assert.IsTrue(at.xMin >= column.xMin - 1f && at.xMax <= column.xMax + 1f,
                        $"{width} x {height}: the key \"{TextOf(cap)}\" at {at.xMin:0} to {at.xMax:0} leaves its column at " +
                        $"{column.xMin:0} to {column.xMax:0}");
                }
            }
        }

        [UnityTest]
        public IEnumerator Overview_ShowsTheChange(){
            yield return OpenPage();
            yield return Pick(Caps("Inventory")[0], _keyboard.kKey);
            yield return Pick(Caps("Slot 7")[1], _keyboard.qKey);
            Press(_hud.Q<Button>("controls-overview"));
            yield return Frames(4);
            Assert.AreEqual("Inventory", ActionOn("K"));
            Assert.AreEqual("", ActionOn("E"), "the old key is free");
            foreach (string key in new[]{ "7", "Q" }) Assert.AreEqual("Slot 7", ActionOn(key));
        }

        // ── The page ─────────────────────────────────────────────────────────

        private ScrollView Page => _hud.Q<ScrollView>("controls-list");

        private IEnumerator OpenPage(){
            _hudController.SendMessage("SetMenu", true);
            yield return null;
            Press(_hud.Q<Button>("menu-settings"));
            Press(_hud.Q<Button>("page-controls"));
            yield return Frames(2);
            Assert.IsTrue(Shown("controls-list"), "the page is open");
        }

        private IEnumerator ClosePage(){
            _hudController.SendMessage("SetMenu", false);
            yield return Frames(2);
        }

        /// <summary>Clicks a key on the page and presses the new one.</summary>
        private IEnumerator Pick(Button cap, KeyControl key){
            Press(cap);
            yield return Frames(3);
            Assert.AreEqual(". . .", TextOf(cap), "the page waits for a key");
            yield return Tap(key);
            Assert.IsFalse(Shown("key-catcher"), "the page has its key");
        }

        private static void Press(Button button){
            Assert.IsNotNull(button);
            using NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private IEnumerable<VisualElement> RowsOf(string name){
            return Page.contentContainer.Children().Where(row => row.Q<Label>(className: "kr__name")?.text == name);
        }

        private VisualElement RowOf(string name){
            VisualElement row = RowsOf(name).FirstOrDefault();
            Assert.IsNotNull(row, $"the row \"{name}\"");
            return row;
        }

        private List<Button> Caps(string row) => RowOf(row).Query<Button>(className: "key").ToList();

        /// <summary>Key, second key or gamepad.</summary>
        private static int ColumnOf(VisualElement cap){
            VisualElement column = cap;
            while (column != null && !column.ClassListContains("kr__col")) column = column.parent;
            Assert.IsNotNull(column, $"the key \"{TextOf(cap)}\" stands in a column");
            return column.parent.Children().Where(c => c.ClassListContains("kr__col")).ToList().IndexOf(column);
        }

        private static List<string> Texts(VisualElement on, string name) => on.Query<Label>(className: name).ToList().Select(l => l.text).ToList();
        private static string TextOf(VisualElement cap) => string.Join(" ", Texts(cap, "key__text"));
        private string SlotCorner(int slot) => _hud.Q("hotbar")[slot].Q<Label>(className: "hs__num").text;
        private bool SlotOn(int slot) => _hud.Q("hotbar")[slot].ClassListContains("hs--on");

        /// <summary>What the overview has on the key of this name, "" for nothing.</summary>
        private string ActionOn(string key){
            VisualElement on = _hud.Q("overview-board").Children().FirstOrDefault(k => k.Q<Label>(className: "ok__name")?.text == key);
            Assert.IsNotNull(on, $"the key {key} in the picture");
            return on.Q<Label>(className: "ok__action")?.text ?? "";
        }

        /// <summary>The element and everything it is in are shown.</summary>
        private bool Shown(string name){
            for (VisualElement e = _hud.Q(name); e != null; e = e.parent)
                if (e.resolvedStyle.display == DisplayStyle.None) return false;
            return _hud.Q(name) != null;
        }

        /// <summary>The HUD is drawn into a picture of this size; without a window it has no other place.</summary>
        private void Screen(int width, int height){
            RenderTexture old = _screen;
            _screen = new RenderTexture(width, height, 24);
            _panel.targetTexture = _screen;
            if (old) Object.Destroy(old);
        }

        // ── The keys ─────────────────────────────────────────────────────────

        private static KeyTable Table => (KeyTable)KeyBindings.GetProperty("Table", Statics)!.GetValue(null);
        private static void Call(string method) => KeyBindings.GetMethod(method, Statics)!.Invoke(null, null);
        private static object Get(string setting) => ControlSettings.GetProperty(setting, Statics)!.GetValue(null);
        private static void Set(string setting, object value) => ControlSettings.GetProperty(setting, Statics)!.SetValue(null, value);

        private static void Shipped(){
            Assert.IsTrue(AutomatedRun.Active, "nothing the test changes is saved for the player");
            Table.ResetAll();
            Call("Commit");
            ControlSettings.GetMethod("Reset", Statics)!.Invoke(null, null);
        }

        private static IEnumerator Frames(int count){
            for (int i = 0; i < count; i++) yield return null;
        }

        /// <summary>These keys are down and no others.</summary>
        private IEnumerator Hold(params KeyControl[] keys){
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(keys.Select(key => key.keyCode).ToArray()));
            yield return Frames(2);
        }

        private IEnumerator Tap(KeyControl key){
            yield return Hold(key);
            yield return Hold();
        }

        /// <summary>Walks forward for a few frames, with these keys held as well.</summary>
        private IEnumerator Speed(float expected, string what, params KeyControl[] with){
            yield return Hold(with.Append(_keyboard.wKey).ToArray());
            float from = Feet.z;
            const int frames = 12;
            yield return Frames(frames);
            float speed = (Feet.z - from) / (frames * Frame);
            yield return Hold();
            Assert.AreEqual(expected, speed, 0.02f * expected, what);
        }
    }
}
