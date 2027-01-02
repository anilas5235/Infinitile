using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Scripts.Controls;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Screens;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem.Controls;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The Graphics page in the running game, on a screen that only pretends: no window is switched. The player's own
    ///     saved settings are neither read nor written.
    /// </summary>
    [Category(PlayModeTestTiers.UI)]
    public class GraphicsPageTests : MenuPageRig{
        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly string[] SaveKeys ={ "settings.screen", "settings.fieldOfView", "settings.brightness", "settings.hudSize" };
        private static readonly Type ViewSettings = typeof(UI.ViewSettings);
        private static readonly Vector2Int Hd = new(1920, 1080), Uhd = new(3840, 2160);

        private PretendScreen _window;
        private List<ScreenChoice> _saved;
        private bool[] _players;

        [UnitySetUp]
        public IEnumerator SetUpPage(){
            Assert.IsTrue(AutomatedRun.Active, "nothing the test changes is saved for the player");
            _players = SaveKeys.Select(PlayerPrefs.HasKey).ToArray();
            _window = new PretendScreen(Uhd, Hd);
            _saved = new List<ScreenChoice>();
            GameScreen.Use(new ScreenSwitcher(_window, _saved.Add));
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDownPage(){
            Set("FieldOfView", 60);
            Set("Brightness", 100);
            Set("HudSize", HudScale.Normal);
            GameScreen.Use(null);
            CollectionAssert.AreEqual(_players, SaveKeys.Select(PlayerPrefs.HasKey), "nothing was saved for the player");
            yield return null;
        }

        // ── Window mode, monitor, resolution ─────────────────────────────────

        [UnityTest]
        public IEnumerator Page_ShowsWhatIsThere_AndApplyWaitsForAnother(){
            yield return OpenPage();
            CollectionAssert.AreEqual(new[]{ "Borderless NOW", "Exclusive", "Window" }, Listed("menu-window-mode"));
            Assert.AreEqual("Borderless", Field("menu-window-mode").text);
            CollectionAssert.AreEqual(new[]{ "Monitor A NOW", "Monitor B" }, Listed("menu-monitor"));
            CollectionAssert.AreEqual(new[]{ "3840 x 2160 NATIVE NOW", "3200 x 1800", "2560 x 1440", "1920 x 1080", "1600 x 900", "1280 x 720" },
                Listed("menu-resolution"));
            Assert.AreEqual("3840 x 2160", Field("menu-resolution").text);
            Assert.AreEqual("NATIVE", Field("menu-resolution").Q<Label>(className: "badge").text);
            Assert.IsFalse(Shown("menu-screen-apply"), "nothing to apply");
            Assert.IsFalse(Shown("menu-draw-line"));

            Choose("menu-window-mode", "Window");
            yield return null;
            Assert.IsTrue(Shown("menu-screen-apply") && Apply.enabledSelf);
            CollectionAssert.AreEqual(new[]{ "Borderless NOW", "Exclusive", "Window" }, Listed("menu-window-mode"), "what runs is still marked");
            Assert.IsFalse(Hud.Q("menu-resolution").enabledSelf, "a window has the size it is dragged to");
            Assert.IsEmpty(_window.Calls, "nothing happens before Apply");
            Choose("menu-window-mode", "Borderless");
            yield return null;
            Assert.IsFalse(Shown("menu-screen-apply") || Apply.enabledSelf);

            _window.Connected.RemoveAt(1);
            yield return Wait(() => !Shown("menu-monitor-line"), "one monitor: nothing to pick");
        }

        [UnityTest]
        public IEnumerator SafeChange_IsThereAtOnce(){
            yield return OpenPage();
            Choose("menu-window-mode", "Window");
            Press(Apply);
            yield return Wait(() => !GameScreen.Switcher.Busy, "the window is there");
            Assert.AreEqual(WindowMode.Window, _window.Mode);
            Assert.IsFalse(Shown("screen-ask"));
            Assert.IsFalse(Shown("menu-screen-apply") || Apply.enabledSelf);
            Assert.AreEqual("Window", Field("menu-window-mode").text);
            Assert.AreEqual(WindowMode.Window, _saved[^1].Mode);
        }

        [UnityTest]
        public IEnumerator RiskyChange_AsksOverTheMenu(){
            yield return OpenPage();
            foreach (string answer in new[]{ "Esc", "Go back", "Keep" }){
                Choose("menu-window-mode", "Exclusive");
                Choose("menu-resolution", "1920 x 1080");
                Press(Apply);
                yield return Wait(() => Shown("screen-ask"), "the question");
                Assert.AreEqual(WindowMode.Exclusive, _window.Mode);
                Assert.AreEqual(Hd, _window.Size);
                yield return Frames(3);
                Assert.AreSame(Hud.Q("screen-back"), Hud.focusController.focusedElement, "whoever sees nothing and presses a key goes back");
                foreach (KeyControl key in new[]{ Keys.leftArrowKey, Keys.rightArrowKey, Keys.upArrowKey, Keys.downArrowKey })
                    foreach (string at in new[]{ "screen-keep", "screen-back" }){
                        yield return Tap(key);
                        Assert.AreSame(Hud.Q(at), Hud.focusController.focusedElement, key.name);
                    }

                StringAssert.IsMatch(@"^Go back \(1[45]\)$", Hud.Q<Label>("screen-back-text").text);
                Assert.IsEmpty(_saved);

                if (answer == "Esc") yield return Tap(Keys.escapeKey);
                else Press(Hud.Q<Button>(answer == "Keep" ? "screen-keep" : "screen-back"));
                yield return Wait(() => !Shown("screen-ask") && !GameScreen.Switcher.Busy, answer);
                Assert.IsTrue(Shown("graphics-list"), "the page is still open");
                Assert.AreEqual(answer == "Keep" ? WindowMode.Exclusive : WindowMode.Borderless, _window.Mode, answer);
                Assert.AreEqual($"{_window.Mode}", Field("menu-window-mode").text, answer);
                Assert.AreEqual($"{_window.Size.x} x {_window.Size.y}", Field("menu-resolution").text, answer);
                Assert.AreSame(Field("menu-window-mode"), Hud.focusController.focusedElement, "keys and gamepad go on from here");
            }

            Assert.AreEqual(Hd, _saved[^1].Size);
        }

        /// <summary>The new picture can come after the player has left the menu, and even opened something else.</summary>
        [UnityTest]
        public IEnumerator Question_ComesEvenWhenTheMenuWasClosed([Values("", "console")] string open){
            yield return OpenPage();
            Choose("menu-window-mode", "Exclusive");
            _window.Delay = 60;
            Press(Apply);
            for (int i = 0; i < 3; i++) yield return Tap(Keys.escapeKey); // out of the page, the settings and the menu
            Assert.IsFalse(Shown("menu"));
            Assert.IsFalse(Shown("screen-ask"));
            if (open == "console") yield return Tap(Keys.tKey);
            Assert.IsTrue(GameScreen.Switcher.Busy, "still on its way");
            yield return Wait(() => Shown("screen-ask"), "the question");
            yield return Frames(3);
            Assert.IsFalse(Shown("con-bar"));
            Assert.AreSame(Hud.Q("screen-back"), Hud.focusController.focusedElement);
            _window.Delay = 0;
            Press(Hud.Q<Button>("screen-keep"));
            yield return Frames(2);
            Assert.IsFalse(Shown("screen-ask"));
            Assert.AreEqual(WindowMode.Exclusive, _saved[^1].Mode);
        }

        [UnityTest]
        public IEnumerator OtherMonitor_IsPicked(){
            yield return OpenPage();
            Choose("menu-monitor", "Monitor B");
            CollectionAssert.AreEqual(new[]{ "1920 x 1080 NATIVE" }, Listed("menu-resolution"));
            Press(Apply);
            yield return Wait(() => Shown("screen-ask"), "the question");
            Press(Hud.Q<Button>("screen-keep"));
            Assert.AreEqual(1, _window.On);
            Assert.AreEqual("Monitor B", _saved[^1].Monitor);
        }

        // ── The lists ────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator List_IsWalkedAndPickedWithTheKeys(){
            yield return OpenPage();
            Field("menu-resolution").Focus();
            yield return Tap(Keys.enterKey);
            yield return Frames(3);
            Assert.IsTrue(Shown("choice-list"));
            Assert.AreEqual("3840 x 2160", Focused, "it starts on what is picked");
            Color block = Entries[0].resolvedStyle.backgroundColor, ink = Entries[0].resolvedStyle.color;
            Assert.IsTrue(block.a == 1f && block.grayscale > ink.grayscale + 0.4f, $"what is picked stands out: {ink} on {block}");
            yield return Tap(Keys.upArrowKey);
            Assert.AreEqual("3840 x 2160", Focused, "the list has an end");
            yield return Tap(Keys.downArrowKey);
            yield return Tap(Keys.downArrowKey);
            Assert.AreEqual("2560 x 1440", Focused);
            yield return Tap(Keys.rightArrowKey);
            Assert.AreEqual("2560 x 1440", Focused, "nothing beside the list is reached");
            yield return Tap(Keys.enterKey);
            yield return Frames(2);
            Assert.IsFalse(Shown("choice-list"));
            Assert.AreEqual("2560 x 1440", Field("menu-resolution").text);
            Assert.AreSame(Field("menu-resolution"), Hud.focusController.focusedElement);
            yield return Tap(Keys.downArrowKey);
            Assert.AreSame(Apply, Hud.focusController.focusedElement, "the button is the next thing below");
        }

        [UnityTest]
        public IEnumerator List_ClosesAloneAndPicksNothing(){
            yield return OpenPage();
            string before = Field("menu-frame-rate").text;
            foreach (string how in new[]{ "Esc", "cancel", "a click beside it" }){
                Press(Field("menu-frame-rate"));
                yield return Frames(3);
                Assert.IsTrue(Shown("choice-list"), how);
                if (how == "Esc") yield return Tap(Keys.escapeKey);
                else{
                    using EventBase evt = how == "cancel" ? NavigationCancelEvent.GetPooled() : PointerDownEvent.GetPooled();
                    evt.target = how == "cancel" ? (VisualElement)Hud.focusController.focusedElement : Hud.Q("choice-layer");
                    Hud.Q("choice-layer").SendEvent(evt);
                }

                yield return Frames(2);
                Assert.IsFalse(Shown("choice-layer"), how);
                Assert.IsTrue(Shown("graphics-list"), $"{how}: the page is still open");
                Assert.AreEqual(before, Field("menu-frame-rate").text, how);
            }

            Press(Field("menu-frame-rate"));
            yield return Tap(Keys.f11Key);
            yield return Wait(() => _window.Mode == WindowMode.Window, "a window");
            HudController.SendMessage("SetMenu", false);
            HudController.SendMessage("SetMenu", true);
            yield return Frames(2);
            Assert.IsFalse(Shown("choice-layer"), "no list is left open");
        }

        /// <summary>The page is short enough for a usual screen; only a button that waits may make it longer.</summary>
        [UnityTest]
        public IEnumerator Page_NeedsNoScrolling_AtTheShippedSize(){
            yield return OpenPage();
            yield return Frames(3);
            ScrollView list = Hud.Q<ScrollView>("graphics-list");
            Assert.LessOrEqual(list.contentContainer.layout.height, list.contentViewport.layout.height + 0.5f);
            Rect before = Field("menu-resolution").worldBound;
            Choose("menu-draw-distance", "4");
            yield return Frames(3);
            Assert.IsTrue(list.verticalScroller.resolvedStyle.display == DisplayStyle.Flex, "the waiting button makes it longer");
            Rect after = Field("menu-resolution").worldBound;
            Assert.AreEqual((before.xMin, before.xMax), (after.xMin, after.xMax), "the bar moves nothing sideways");
        }

        // ── The key ──────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator F11_Switches_WhateverIsOpen(){
            WindowMode mode = WindowMode.Borderless;
            foreach (string open in new[]{ "SetMenu", "SetInventory", "", "" }){
                if (open != "") HudController.SendMessage(open, true);
                yield return Frames(2);
                mode = mode == WindowMode.Window ? WindowMode.Borderless : WindowMode.Window;
                yield return Tap(Keys.f11Key);
                yield return Wait(() => _window.Mode == mode && !GameScreen.Switcher.Busy, $"{mode} with \"{open}\"");
                if (open != "") HudController.SendMessage(open, false);
            }

            yield return Tap(Keys.tKey); // the console
            yield return Frames(3);
            Assert.IsTrue(Shown("con-bar"));
            yield return Tap(Keys.f11Key);
            yield return Wait(() => _window.Mode == WindowMode.Window, "while a command is typed");
            Assert.IsTrue(Shown("con-bar"));
            yield return Tap(Keys.escapeKey);
        }

        [UnityTest]
        public IEnumerator AltAndEnter_DoesTheSame_AndNothingElse(){
            yield return OpenPage();
            Button vsync = Hud.Q<Button>("menu-vsync");
            vsync.Focus();
            bool was = vsync.ClassListContains("switch--on");
            yield return Hold(Keys.leftAltKey);
            yield return Hold(Keys.leftAltKey, Keys.enterKey);
            yield return Hold();
            yield return Wait(() => _window.Mode == WindowMode.Window, "a window");
            Assert.AreEqual(was, vsync.ClassListContains("switch--on"), "the button under the cursor is not pressed");
            Assert.AreEqual("Window", Field("menu-window-mode").text, "the menu shows it");
        }

        [UnityTest]
        public IEnumerator FullScreenKey_CanBeAnother(){
            KeyTable table = (KeyTable)typeof(UI.KeyBindings).GetProperty("Table", Statics)!.GetValue(null);
            yield return OpenSettings("page-controls");
            VisualElement row = Hud.Q<ScrollView>("controls-list").contentContainer.Children()
                .First(r => r.Q<Label>(className: "kr__name")?.text == "Full screen");
            try{
                Press(row.Q<Button>(className: "key"));
                yield return Frames(3);
                yield return Tap(Keys.kKey);
                yield return CloseMenu();
                yield return Tap(Keys.f11Key);
                yield return Frames(3);
                Assert.IsEmpty(_window.Calls, "the old key does nothing");
                yield return Tap(Keys.kKey);
                yield return Wait(() => _window.Mode == WindowMode.Window, "the new key switches");
            }
            finally{
                table.ResetAll();
                typeof(UI.KeyBindings).GetMethod("Commit", Statics)!.Invoke(null, null);
            }
        }

        /// <summary>The system may let go of the mouse when the window changes. Without a game window Unity catches no mouse at all.</summary>
        [Category(PlayModeTestTiers.Window)]
        [Explicit(PlayModeTestTiers.WindowReason)]
        [UnityTest]
        public IEnumerator Mouse_IsCaughtAgain_OnlyWhilePlaying(){
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            yield return Tap(Keys.f11Key);
            yield return Wait(() => _window.Mode == WindowMode.Window, "a window");
            yield return Frames(4);
            Assert.AreEqual(CursorLockMode.Locked, UnityEngine.Cursor.lockState);

            HudController.SendMessage("SetMenu", true);
            yield return Tap(Keys.f11Key);
            yield return Wait(() => _window.Mode == WindowMode.Borderless, "full screen");
            yield return Frames(4);
            Assert.AreEqual(CursorLockMode.None, UnityEngine.Cursor.lockState, "free in the menu");
        }

        // ── The view ─────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator FieldOfViewAndBrightness_ActAtOnce_AndLeaveNothingAtTheDefault(){
            yield return OpenPage();
            Assert.AreEqual(60f, Camera.fieldOfView, "the shipped picture");
            Assert.AreEqual("60°", Hud.Q<Label>("menu-fov-value").text);
            Assert.AreEqual("100 %", Hud.Q<Label>("menu-brightness-value").text);
            Assert.IsFalse(Curve(out float _), "the shipped picture has no curve");

            SliderInt fov = Hud.Q<SliderInt>("menu-fov-slider"), brightness = Hud.Q<SliderInt>("menu-brightness-slider");
            fov.value = 95;
            brightness.value = brightness.highValue;
            Assert.AreEqual(95f, Camera.fieldOfView);
            Assert.AreEqual("95°", Hud.Q<Label>("menu-fov-value").text);
            Assert.AreEqual("150 %", Hud.Q<Label>("menu-brightness-value").text);
            Assert.IsTrue(Curve(out float brighter));
            Assert.Greater(brighter, 0f);
            brightness.value = brightness.lowValue;
            Assert.IsTrue(Curve(out float darker));
            Assert.Less(darker, 0f);

            fov.value = 60;
            brightness.value = 100 / PictureBrightness.Step;
            Assert.AreEqual(60f, Camera.fieldOfView);
            Assert.IsFalse(Curve(out float _), "no curve again");
        }

        [UnityTest]
        public IEnumerator SavedView_IsThereAfterAStart(){
            int[] players = SaveKeys.Skip(1).Select(key => PlayerPrefs.GetInt(key, int.MinValue)).ToArray();
            void Restart() => ViewSettings.GetMethod("ForgetLastSession", Statics)!.Invoke(null, null);
            try{
                AutomatedRun.Active = false;
                Set("FieldOfView", 80);
                Set("Brightness", 120);
                Set("HudSize", 0);
                Restart();
                Camera.fieldOfView = 60f;
                PictureBrightness.Set(PictureBrightness.Default);
                ViewSettings.GetMethod("ApplyAtStart", Statics)!.Invoke(null, null);
                Assert.AreEqual(80f, Camera.fieldOfView);
                Assert.AreEqual(120, PictureBrightness.Percent);
                Assert.AreEqual(0, ViewSettings.GetProperty("HudSize", Statics)!.GetValue(null));
            }
            finally{
                AutomatedRun.Active = true;
                for (int i = 0; i < players.Length; i++)
                    if (players[i] == int.MinValue) PlayerPrefs.DeleteKey(SaveKeys[i + 1]);
                    else PlayerPrefs.SetInt(SaveKeys[i + 1], players[i]);
                Restart();
            }

            HudController.enabled = false; // the restart forgot who listens
            HudController.enabled = true;
            yield return null;
            Assert.AreEqual(60, ViewSettings.GetProperty("FieldOfView", Statics)!.GetValue(null), "a test starts with the shipped view");
        }

        private static bool Curve(out float offset){
            if (!VolumeManager.instance.isInitialized) Camera.main!.Render(); // without a window nothing may have been drawn yet
            VolumeStack stack = VolumeManager.instance.CreateStack();
            VolumeManager.instance.Update(stack, null, ~0);
            LiftGammaGain curve = stack.GetComponent<LiftGammaGain>();
            offset = curve.gamma.value.w;
            bool active = curve.IsActive();
            VolumeManager.instance.DestroyStack(stack);
            return active;
        }

        // ── The size of the HUD ──────────────────────────────────────────────

        /// <summary>At every step nothing of the menu, the inventory and the hotbar leaves the screen or its box.</summary>
        [UnityTest]
        public IEnumerator EveryHudSize_FitsEveryScreen(){
            List<string> faults = new();
            foreach ((int width, int height) in new[]{ (1280, 720), (3840, 2160), (1024, 768), (2560, 1080) }){
                Screen(width, height);
                for (int step = 0; step < HudScale.Steps.Length; step++){
                    Set("HudSize", step);
                    yield return Frames(4);
                    string at = $"{width} x {height}, {HudScale.Steps[step].Label}";
                    Inside(faults, at, "hotbar", "hotbar");
                    HudController.SendMessage("SetInventory", true);
                    yield return Frames(4);
                    // At the shipped size it lies on the hotbar of very wide screens
                    bool laidOut = step != HudScale.Normal || width * 9 <= height * 16;
                    if (laidOut) Inside(faults, at, "inventory", "inv-panel", "hotbar");
                    if (laidOut && Hud.Q("inv-panel").worldBound.Overlaps(Hud.Q("hotbar").worldBound)) faults.Add($"{at}: the inventory lies on the hotbar");
                    List<VisualElement> slots = Hud.Q("inv-backpack-grid").Children().ToList();
                    if (slots.Count(slot => slot.worldBound.yMin < slots[0].worldBound.yMin + 1f) != 12) faults.Add($"{at}: not twelve slots in a row");
                    if (slots[^1].worldBound.yMax > Hud.Q("inv-sort").worldBound.yMin) faults.Add($"{at}: the slots lie under the buttons");
                    if (Hud.Q("inv-sort").worldBound.yMax > Hud.Q("inv-page").worldBound.yMax) faults.Add($"{at}: the buttons leave the page");
                    HudController.SendMessage("SetInventory", false);

                    HudController.SendMessage("SetMenu", true);
                    yield return Frames(3);
                    Inside(faults, at, "main page", "menu-main", "menu-version");
                    foreach (VisualElement text in Hud.Q("menu-main").Query(className: "big__text").ToList())
                        if (text.worldBound.xMax > text.parent.worldBound.xMax - 4f) faults.Add($"{at}: \"{((Label)text).text}\" leaves its button");
                    yield return OpenPage();
                    yield return Frames(2);
                    Inside(faults, at, "settings", "menu-settings-page");
                    Rect list = Hud.Q("graphics-list").Q("unity-content-viewport").worldBound;
                    foreach (VisualElement e in Hud.Q("graphics-list").Query(className: "t").ToList()
                                 .Concat(Hud.Q("graphics-list").Query(className: "kr__name").ToList())
                                 .Concat(Hud.Q("graphics-list").Query(className: "hud-slider").ToList())
                                 .Concat(Hud.Q("graphics-list").Query(className: "apply").ToList()))
                        if (e.worldBound.width > 0f && (e.worldBound.xMin < list.xMin - 1f || e.worldBound.xMax > list.xMax + 1f))
                            faults.Add($"{at}: \"{(e as TextElement)?.text ?? e.name}\" at {e.worldBound} leaves the list {list}");
                    foreach (VisualElement row in Hud.Q("graphics-list").Query(className: "kr").ToList()){
                        VisualElement name = row.Q(className: "kr__name"), tiles = row.Q(className: "kr__tiles");
                        if (name == null || tiles == null || tiles.childCount == 0 || row.resolvedStyle.display == DisplayStyle.None) continue;
                        if (tiles.Children().Min(t => t.worldBound.xMin) < name.worldBound.xMax - 1f)
                            faults.Add($"{at}: the tiles lie on \"{((Label)name).text}\"");
                        if (tiles.Children().Max(t => t.worldBound.yMax) > row.worldBound.yMax + 1f)
                            faults.Add($"{at}: the tiles leave the row \"{((Label)name).text}\"");
                    }

                    Vector2 off = Hud.Q("menu-settings-page").worldBound.center - Hud.worldBound.center;
                    if (off.magnitude > 2f) faults.Add($"{at}: the card lies {off} beside the middle");
                    foreach (string field in new[]{ "menu-draw-distance", "menu-window-mode", "menu-monitor", "menu-resolution", "menu-frame-rate" }){
                        Hud.Q<ScrollView>("graphics-list").ScrollTo(Field(field));
                        yield return Frames(2);
                        Press(Field(field));
                        yield return Frames(3);
                        Rect box = Hud.Q("choice-list").worldBound, card = Hud.Q("menu-settings-page").worldBound;
                        if (box.height < 60f || box.xMin < card.xMin || box.yMin < card.yMin || box.xMax > card.xMax || box.yMax > card.yMax)
                            faults.Add($"{at}: the list of {field} at {box} leaves the card {card}");
                        if (box.Overlaps(Field(field).worldBound)) faults.Add($"{at}: the list of {field} lies on its field");
                        foreach (Button entry in Entries)
                            if (entry.MeasureTextSize(entry.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined).x >
                                entry.contentRect.width + 0.5f) faults.Add($"{at}: \"{entry.text}\" is cut off");
                        HudController.SendMessage("MenuBack");
                    }

                    Press(Hud.Q<Button>("page-controls"));
                    Press(Hud.Q<Button>("controls-overview"));
                    yield return Frames(4);
                    Inside(faults, at, "overview", "overview-back", "overview-board", "overview-legend", "overview-mouse");
                    HudController.SendMessage("SetMenu", false);
                }
            }

            Assert.IsEmpty(faults, string.Join("\n", faults));
        }

        private void Inside(List<string> faults, string at, string what, params string[] names){
            Rect all = Hud.worldBound;
            foreach (string name in names){
                Rect box = Hud.Q(name).worldBound;
                if (!Shown(name)) faults.Add($"{at}, {what}: {name} is not shown");
                else if (box.xMin < all.xMin - 1f || box.yMin < all.yMin - 1f || box.xMax > all.xMax + 1f || box.yMax > all.yMax + 1f)
                    faults.Add($"{at}, {what}: {name} at {box} leaves the screen {all}");
            }
        }

        [UnityTest]
        public IEnumerator HudSize_IsPickedOnThePage_AndTheShippedOneIsUntouched(){
            yield return OpenPage();
            float shipped = Panel.scale;
            Assert.AreEqual(1f, shipped);
            CollectionAssert.AreEqual(new[]{ "Normal" }, Lit("menu-hud-size"));
            float width = Hud.layout.width;
            Press(Tile("menu-hud-size", "Large"));
            yield return Frames(3);
            Assert.AreEqual(1.25f, Panel.scale, 0.001f);
            Assert.AreEqual(width / 1.25f, Hud.layout.width, 1f);
            Press(Tile("menu-hud-size", "Small"));
            yield return Frames(3);
            Assert.AreEqual(0.8f, Panel.scale, 0.001f);
            HudController.enabled = false; // in the Editor the panel settings are the asset itself
            Assert.AreEqual(shipped, Panel.scale);
            HudController.enabled = true;
            Set("HudSize", HudScale.Normal);
            yield return Frames(3);
            Assert.AreEqual(shipped, Panel.scale);
        }

        // ── Back to the shipped value ────────────────────────────────────────

        private static readonly string[] ResetRows ={ "menu-draw-distance", "menu-frame-rate", "menu-hud-size", "menu-fov", "menu-brightness",
            "menu-texture-filter", "menu-anti-aliasing" };

        private static readonly string[] ResetKeys ={ "settings.drawDistance", "settings.frameRate", "settings.vSync", "settings.hudSize",
            "settings.fieldOfView", "settings.brightness", "settings.textureFilter", "settings.antiAliasing" };

        [UnityTest]
        public IEnumerator Arrow_IsThereWhileChanged_AndPutsTheShippedValueBack(){
            yield return WithShippedValues(Check());

            IEnumerator Check(){
                yield return OpenPage();
                CollectionAssert.AreEqual(ResetRows, Hud.Q("graphics-list").Query(className: "kr__reset").ToList()
                    .Select(arrow => arrow.parent.Children().First(e => ResetRows.Contains(e.name)).name), "these rows have an arrow and no others");
                Assert.IsEmpty(ResetRows.Where(ArrowShown), "nothing is changed");
                Assert.AreEqual("Uncapped", Field("menu-frame-rate").text);
                Dictionary<string, Rect> places = ResetRows.ToDictionary(row => row, row => Hud.Q(row).worldBound);
                float value = Hud.Q("menu-fov-value").worldBound.xMin;

                Saving(ChangeAll);
                Set("HudSize", HudScale.Normal); // the places can be compared
                Assert.AreEqual(1, PlayerPrefs.GetInt("settings.antiAliasing"));
                yield return Frames(2);
                foreach (string row in ResetRows){
                    Rect box = Hud.Q(row).worldBound;
                    Assert.AreEqual((places[row].xMin, places[row].xMax), (box.xMin, box.xMax), $"{row}: the arrow moves nothing");
                    Assert.LessOrEqual(Arrow(row).worldBound.xMax, box.xMin, $"{row}: it is left of the control");
                }

                Assert.AreEqual(value, Hud.Q("menu-fov-value").worldBound.xMin);
                Press(Tile("menu-hud-size", "Small"));
                yield return Frames(3);
                foreach (string row in ResetRows) Assert.IsTrue(ArrowShown(row), row);
                foreach (string row in ResetRows){
                    Arrow(row).Focus();
                    Saving(() => Press(Arrow(row)));
                    yield return Frames(2);
                    Assert.IsFalse(ArrowShown(row), row);
                    Assert.IsTrue(Hud.focusController.focusedElement is VisualElement focused && Hud.Q(row).Contains(focused),
                        $"{row}: the control has the focus, not {Hud.focusController.focusedElement}");
                }

                Assert.AreEqual($"{VoxelWorld.Instance.DrawDistance}", Field("menu-draw-distance").text);
                Assert.IsFalse(Shown("menu-draw-line"), "the pick is taken back");
                Assert.AreEqual("Uncapped", Field("menu-frame-rate").text);
                Assert.AreEqual(-1, Application.targetFrameRate);
                CollectionAssert.AreEqual(new[]{ "Normal" }, Lit("menu-hud-size"));
                Assert.AreEqual(1f, Panel.scale);
                Assert.AreEqual(60f, Camera.fieldOfView);
                Assert.IsFalse(Curve(out float _), "no curve");
                CollectionAssert.AreEqual(new[]{ "Sharp" }, Lit("menu-texture-filter"));
                CollectionAssert.AreEqual(new[]{ "SMAA" }, Lit("menu-anti-aliasing"));
                Assert.AreEqual(AntialiasingMode.SubpixelMorphologicalAntiAliasing, Camera.GetUniversalAdditionalCameraData().antialiasing);
                foreach ((string key, int saved) in new[]{ ("frameRate", 0), ("hudSize", HudScale.Normal), ("fieldOfView", 60), ("brightness", 100),
                             ("textureFilter", (int)VoxelTextureFilterMode.SharpTexels), ("antiAliasing", 2) })
                    Assert.AreEqual(saved, PlayerPrefs.GetInt("settings." + key, -1), $"{key} is saved");
            }
        }

        /// <summary>
        ///     A world with another draw distance: the arrow picks the shipped one, and the button that builds the world
        ///     again waits as after a pick by hand, because the player's changes to the world would be lost.
        /// </summary>
        [UnityTest]
        public IEnumerator ArrowOfTheDrawDistance_PicksAndRebuildsNothing(){
            yield return OpenPage();
            VoxelWorld world = VoxelWorld.Instance;
            int shipped = world.ShippedDrawDistance;
            Assert.AreEqual(world.Settings.Chunk.DrawDistance, shipped);
            int other = shipped == 8 ? 10 : 8;
            try{
                world.Settings.Chunk.DrawDistanceOverride = other; // within one frame, the engine does not see it
                Press(Hud.Q<Button>("page-graphics"));
                Assert.AreEqual($"{other}", Field("menu-draw-distance").text);
                Assert.IsTrue(Arrow("menu-draw-distance").ClassListContains("kr__reset--on"));
                Press(Arrow("menu-draw-distance"));
                Assert.AreEqual($"{shipped}", Field("menu-draw-distance").text);
                Assert.AreEqual(other, world.DrawDistance);
                Assert.IsTrue(Hud.Q("menu-draw-line").style.display == DisplayStyle.Flex && Hud.Q("menu-apply").enabledSelf);
                Assert.IsFalse(Arrow("menu-draw-distance").ClassListContains("kr__reset--on"));
            }
            finally{
                world.Settings.Chunk.DrawDistanceOverride = 0;
            }
        }

        [UnityTest]
        public IEnumerator ArrowOfTheFrameRate_IsAwayWhileVSyncCaps(){
            yield return WithShippedValues(Check());

            IEnumerator Check(){
                yield return OpenPage();
                Choose("menu-frame-rate", "60");
                yield return Frames(2);
                Assert.IsTrue(ArrowShown("menu-frame-rate"));
                Press(Hud.Q<Button>("menu-vsync"));
                yield return Frames(2);
                Assert.IsFalse(ArrowShown("menu-frame-rate"));
                Press(Hud.Q<Button>("menu-vsync"));
                yield return Frames(2);
                Assert.IsTrue(ArrowShown("menu-frame-rate"));
            }
        }

        [UnityTest]
        public IEnumerator Arrow_IsReachedWithTheKeys_AndNeverInTheWay(){
            yield return WithShippedValues(Check());

            IEnumerator Check(){
                yield return OpenPage();
                ChangeAll();
                Press(Tile("menu-hud-size", "Normal")); // the page keeps its size
                yield return Frames(3);
                List<string> way = new();
                Field("menu-draw-distance").Focus();
                for (int i = 0; i < 16; i++){
                    VisualElement at = Hud.focusController.focusedElement as VisualElement;
                    way.Add(at?.ClassListContains("kr__reset") == true ? "arrow" : ResetRows.FirstOrDefault(row => Hud.Q(row).Contains(at)) ?? at?.name);
                    yield return Tap(Keys.downArrowKey);
                }

                Assert.IsFalse(way.Contains("arrow"), string.Join(", ", way));
                CollectionAssert.IsSubsetOf(ResetRows, way, string.Join(", ", way));

                foreach (string row in new[]{ "menu-frame-rate", "menu-texture-filter" }){
                    Hud.Q(row).Q<Button>().Focus();
                    yield return Tap(Keys.leftArrowKey);
                    Assert.AreSame(Arrow(row), Hud.focusController.focusedElement, $"{row}: left of the control");
                    yield return Tap(Keys.enterKey);
                    yield return Frames(2);
                    Assert.IsFalse(ArrowShown(row), row);
                    Assert.IsTrue(Hud.Q(row).Contains(Hud.focusController.focusedElement as VisualElement), $"{row}: the focus stays in the row");
                }
            }
        }

        /// <summary>The arrow comes under the pointer while the slider is dragged past its end.</summary>
        [UnityTest]
        public IEnumerator Arrow_TakesNoPointerFromASliderThatIsDragged(){
            yield return OpenPage();
            SliderInt slider = Hud.Q<SliderInt>("menu-brightness-slider");
            Vector2 from = slider.Q("unity-dragger").worldBound.center, to = Arrow("menu-brightness").worldBound.center;
            Point(EventType.MouseDown, from);
            for (int i = 1; i <= 10; i++){
                Point(EventType.MouseDrag, Vector2.Lerp(from, to, i / 10f));
                yield return null;
            }

            Assert.AreEqual(slider.lowValue, slider.value, "the slider follows the pointer");
            Assert.IsTrue(ArrowShown("menu-brightness"));
            Point(EventType.MouseUp, to);
            yield return Frames(2);
            Assert.AreEqual(PictureBrightness.Min, PictureBrightness.Percent, "letting go over the arrow is no click on it");
            Point(EventType.MouseDown, to);
            Point(EventType.MouseUp, to);
            yield return Frames(2);
            Assert.AreEqual(PictureBrightness.Default, PictureBrightness.Percent, "a click is");
        }

        private void Point(EventType type, Vector2 at){
            Event system = new(){ type = type, mousePosition = at, button = 0, clickCount = 1 };
            using EventBase evt = type switch{
                EventType.MouseDown => PointerDownEvent.GetPooled(system),
                EventType.MouseUp => PointerUpEvent.GetPooled(system),
                _ => PointerMoveEvent.GetPooled(system)
            };
            Hud.panel.visualTree.SendEvent(evt);
        }

        private Button Arrow(string row) => Hud.Q(row).parent.Q<Button>(className: "kr__reset");
        private bool ArrowShown(string row) => Arrow(row).resolvedStyle.visibility == Visibility.Visible;

        private void ChangeAll(){
            Choose("menu-draw-distance", "4");
            Choose("menu-frame-rate", "60");
            Press(Tile("menu-hud-size", "Small"));
            Hud.Q<SliderInt>("menu-fov-slider").value = 80;
            Hud.Q<SliderInt>("menu-brightness-slider").value = 120 / PictureBrightness.Step;
            Press(Tile("menu-texture-filter", "Pixel"));
            Press(Tile("menu-anti-aliasing", "FXAA"));
        }

        /// <summary>Saves as in the player's game; within one frame, so that nothing else does.</summary>
        private static void Saving(Action action){
            AutomatedRun.Active = false;
            try{
                action();
            }
            finally{
                AutomatedRun.Active = true;
            }
        }

        /// <summary>Runs without anything saved; the player's saved values and the shipped picture are back afterwards.</summary>
        private IEnumerator WithShippedValues(IEnumerator test){
            int?[] players = ResetKeys.Select(key => PlayerPrefs.HasKey(key) ? PlayerPrefs.GetInt(key) : (int?)null).ToArray();
            int frameRate = Application.targetFrameRate, vSync = QualitySettings.vSyncCount;
            VoxelTextureFilterMode? textures = DataImporter.RequestedTextureFilterMode;
            foreach (string key in ResetKeys) PlayerPrefs.DeleteKey(key);
            UI.GameSettings.ForgetPicks();
            try{
                while (test.MoveNext()) yield return test.Current;
            }
            finally{
                for (int i = 0; i < ResetKeys.Length; i++)
                    if (players[i] is{ } value) PlayerPrefs.SetInt(ResetKeys[i], value);
                    else PlayerPrefs.DeleteKey(ResetKeys[i]);
                PlayerPrefs.Save();
                UI.GameSettings.ForgetPicks();
                Application.targetFrameRate = frameRate;
                QualitySettings.vSyncCount = vSync;
                DataImporter.Instance.ChangeTextureFilterMode(VoxelWorld.Instance.Settings.Renderer.textureFilter.mode);
                DataImporter.RequestedTextureFilterMode = textures;
                Camera.GetUniversalAdditionalCameraData().antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            }
        }

        // ── New sizes of the picture ─────────────────────────────────────────

        /// <summary>
        ///     Another resolution makes every picture of the renderer anew. After the first round through the sizes nothing
        ///     more may pile up, neither pictures nor memory of the graphics card.
        /// </summary>
        [UnityTest]
        public IEnumerator SwitchingTheSizeAgainAndAgain_KeepsNoOldPictures(){
            Vector2Int[] sizes ={ new(1280, 720), Hd, new(2560, 1440), new(1024, 768) };
            int first = 0;
            long memory = 0;
            for (int round = 0; round < 6; round++){
                foreach (Vector2Int size in sizes){
                    RenderTexture target = RenderTexture.GetTemporary(size.x, size.y, 24);
                    Camera.targetTexture = target;
                    for (int i = 0; i < 3; i++){
                        Camera.Render();
                        yield return null;
                    }

                    Camera.targetTexture = null;
                    RenderTexture.ReleaseTemporary(target);
                }

                yield return Frames(20); // Unity drops temporary pictures after some frames
                int pictures = Resources.FindObjectsOfTypeAll<RenderTexture>().Length;
                long used = Profiler.GetAllocatedMemoryForGraphicsDriver() / (1024 * 1024);
                Debug.Log($"round {round}: {pictures} pictures, {used} MB");
                if (round == 1) (first, memory) = (pictures, used);
                if (round <= 1) continue;
                Assert.LessOrEqual(pictures, first + 2, $"pictures after round {round}");
                Assert.LessOrEqual(used, memory + 40, $"MB after round {round}");
            }
        }

        // ── The page ─────────────────────────────────────────────────────────

        private Button Apply => Hud.Q<Button>("menu-screen-apply");

        private IEnumerator OpenPage(){
            yield return OpenSettings("page-graphics");
            Assert.IsTrue(Shown("graphics-list"), "the page is open");
        }

        private List<Button> Tiles(string row) => Hud.Q(row).Query<Button>(className: "t").ToList();
        private List<string> Lit(string row) => Tiles(row).Where(tile => tile.ClassListContains("t--on")).Select(tile => tile.text).ToList();
        private string Focused => (Hud.focusController.focusedElement as Button)?.text;
        private Button Tile(string row, string text) => Tiles(row).Find(tile => tile.text == text);
        private static void Set(string setting, int value) => ViewSettings.GetProperty(setting, Statics)!.SetValue(null, value);

        /// <summary>Until it is so; the window takes some frames.</summary>
        private static IEnumerator Wait(Func<bool> so, string what){
            float limit = Time.realtimeSinceStartup + 5f;
            while (!so()){
                Assert.Less(Time.realtimeSinceStartup, limit, what);
                yield return null;
            }
        }
    }
}
