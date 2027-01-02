using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Screens;
using NUnit.Framework;
using Player;
using UI;
using UnityEngine;
using UnityEngine.InputSystem.Controls;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     Where the arrow keys lead in the Esc menu and its settings, with keys that go the way real ones go: row by row and
    ///     page by page, never to what is only near on the screen.
    /// </summary>
    [Category(PlayModeTestTiers.UI)]
    public class SettingsWaysTests : MenuPageRig{
        [UnityTearDown]
        public IEnumerator TearDownValues(){
            ControlSettings.Reset();
            ViewSettings.HudSize = HudScale.Normal;
            yield return null;
        }

        [UnityTest]
        public IEnumerator EscMenu_IsUsedWithKeysAlone(){
            yield return Tap(Keys.escapeKey);
            Assert.AreEqual("menu-continue", Focused?.name, "the first button has the focus");
            Assert.AreEqual("Menu", Hud.Q("menu-leave").Q<Label>().text);
            yield return Walk(Keys.upArrowKey, "menu-leave");
            yield return Walk(Keys.downArrowKey, "menu-continue", "menu-settings", "menu-leave");
            yield return Walk(Keys.leftArrowKey, "menu-leave");
            yield return Walk(Keys.upArrowKey, "menu-settings");
            yield return Tap(Keys.enterKey);
            Assert.IsTrue(Shown("menu-settings-page"));
            Assert.AreEqual("page-graphics", Focused?.name);
            yield return Tap(Keys.escapeKey);
            Assert.IsTrue(Shown("menu-main"));
            Assert.AreEqual("menu-settings", Focused?.name, "back where it came from");
            yield return Walk(Keys.upArrowKey, "menu-continue");
            yield return Tap(Keys.enterKey);
            Assert.IsFalse(Shown("menu"), "Enter goes on playing");
            Assert.IsNull(Focused, "no key reaches the closed menu");
            yield return Tap(Keys.downArrowKey);
            yield return Tap(Keys.enterKey);
            Assert.IsNull(Focused);
            Assert.IsFalse(Shown("menu"));
            yield return Tap(Keys.escapeKey);
            Assert.AreEqual("menu-continue", Focused?.name, "it starts at the top again");
            yield return Tap(Keys.escapeKey);
            Assert.IsFalse(Shown("menu"));
        }

        /// <summary>A click beside the buttons takes the focus away from everything.</summary>
        [UnityTest]
        public IEnumerator EscMenu_HasItsKeysBackAfterAClickBesideTheButtons(){
            yield return Tap(Keys.escapeKey);
            Focused.Blur();
            yield return Frames(2);
            yield return Walk(Keys.downArrowKey, "menu-settings");
        }

        [UnityTest]
        public IEnumerator Pages_AreShownOnTheWay_AndKeepTheirPlace(){
            yield return OpenSettings("page-graphics");
            yield return Tap(Keys.escapeKey);
            Assert.AreEqual("page-graphics", Focused?.name, "the menu key leads to the pages first");
            yield return Walk(Keys.leftArrowKey, "page-graphics");
            yield return Walk(Keys.upArrowKey, "settings-back", "page-controls");
            yield return Walk(Keys.downArrowKey, "settings-back");
            yield return Walk(Keys.rightArrowKey, "settings-back");
            yield return Walk(Keys.downArrowKey, "page-graphics", "page-controls");
            Assert.IsTrue(Shown("controls-list") && !Shown("graphics-list"));
            yield return Tap(Keys.rightArrowKey);
            yield return Frames(2);
            Assert.AreSame(Caps(0)[0], Focused, "the first key, not the buttons above");
            yield return Tap(Keys.downArrowKey);
            yield return Tap(Keys.rightArrowKey);
            Assert.AreSame(Caps(1)[1], Focused);
            yield return Tap(Keys.escapeKey);
            Assert.AreEqual("page-controls", Focused?.name);
            yield return Tap(Keys.enterKey);
            Assert.AreSame(Caps(1)[1], Focused, "in again where it was left");
            yield return Tap(Keys.leftArrowKey);
            yield return Walk(Keys.leftArrowKey, "page-controls");
            yield return Tap(Keys.escapeKey);
            Assert.IsTrue(Shown("menu-main"));
        }

        [UnityTest]
        public IEnumerator TheButtonsAboveTheKeys_AreItsFirstRow(){
            yield return OpenSettings("page-controls");
            Assert.AreSame(Caps(0)[0], Focused);
            yield return Walk(Keys.upArrowKey, "controls-overview", "controls-overview");
            yield return Walk(Keys.rightArrowKey, "controls-overview"); // nothing is changed, so there is nothing to reset
            yield return Tap(Keys.enterKey);
            yield return Frames(3);
            Assert.AreEqual("overview-back", Focused?.name);
            foreach (KeyControl key in Arrows) yield return Walk(key, "overview-back");
            yield return Tap(Keys.enterKey);
            yield return Frames(3);
            Assert.AreEqual("controls-overview", Focused?.name);
            ControlSettings.InvertLook = true;
            Press(Hud.Q<Button>("page-controls"));
            yield return Frames(3);
            yield return Walk(Keys.upArrowKey, "controls-overview");
            yield return Walk(Keys.rightArrowKey, "controls-reset");
            yield return Tap(Keys.enterKey);
            yield return Frames(3);
            Assert.AreEqual("controls-overview", Focused?.name, "the other button is off now");
            yield return Tap(Keys.downArrowKey);
            Assert.AreSame(Caps(0)[0], Focused);
            yield return Walk(Keys.upArrowKey, "controls-overview");
            yield return Walk(Keys.leftArrowKey, "page-controls");
        }

        [UnityTest]
        public IEnumerator UpAndDown_GoRowByRow([Values("graphics", "controls")] string page){
            yield return OpenSettings($"page-{page}");
            List<VisualElement> rows = Hud.Q<ScrollView>($"{page}-list").Children().Where(r => Stops(r).Count > 0).ToList();
            Assert.Greater(rows.Count, 8);
            for (int i = 0; i < rows.Count; i++){
                Assert.IsTrue(rows[i].Contains(Focused), $"down, row {i} \"{NameOf(rows[i])}\": the focus is on {Focused?.name}");
                Assert.IsFalse(Focused.ClassListContains("kr__reset"));
                yield return Tap(Keys.downArrowKey);
            }

            for (int i = rows.Count - 1; i >= 0; i--){
                Assert.IsTrue(rows[i].Contains(Focused), $"up, row {i} \"{NameOf(rows[i])}\": the focus is on {Focused?.name}");
                if (i > 0) yield return Tap(Keys.upArrowKey);
            }
        }

        [UnityTest]
        public IEnumerator Sideways_StaysInTheRow_OrLeadsToThePages([Values("graphics", "controls")] string page){
            yield return OpenSettings($"page-{page}");
            foreach (VisualElement row in Hud.Q<ScrollView>($"{page}-list").Children().Where(r => Stops(r).Count > 0 && r.Q<SliderInt>() == null).ToList()){
                List<VisualElement> stops = Stops(row);
                stops[0].Focus();
                yield return Tap(Keys.leftArrowKey);
                Assert.AreEqual($"page-{page}", Focused?.name, $"left of \"{NameOf(row)}\"");
                stops[0].Focus();
                for (int i = 1; i <= stops.Count; i++){
                    yield return Tap(Keys.rightArrowKey);
                    Assert.AreSame(stops[Mathf.Min(i, stops.Count - 1)], Focused, $"right in \"{NameOf(row)}\"");
                }
            }
        }

        [UnityTest]
        public IEnumerator Slider_IsSetWithLeftAndRight_AndEnterLeadsToItsArrow(){
            yield return OpenSettings("page-controls");
            SliderInt slider = Hud.Q<SliderInt>("look-sensitivity");
            int from = slider.value;
            slider.Focus();
            yield return Tap(Keys.enterKey);
            Assert.AreSame(slider, Focused, "it has no arrow");
            yield return Tap(Keys.rightArrowKey);
            yield return Tap(Keys.rightArrowKey);
            Assert.AreEqual(from + 2, slider.value);
            yield return Tap(Keys.leftArrowKey);
            Assert.AreEqual(from + 1, slider.value);
            slider.value = slider.lowValue;
            yield return Tap(Keys.leftArrowKey);
            Assert.AreEqual(slider.lowValue, slider.value);
            Assert.AreSame(slider, Focused, "at its end it leads nowhere");

            Press(Hud.Q<Button>("page-graphics"));
            yield return Frames(3);
            SliderInt view = Hud.Q<SliderInt>("menu-fov-slider");
            int shipped = view.value;
            view.Focus();
            yield return Tap(Keys.rightArrowKey);
            Assert.AreEqual(shipped + 1, view.value);
            yield return Tap(Keys.enterKey);
            Assert.IsTrue(Focused.ClassListContains("kr__reset"), "its arrow");
            yield return Tap(Keys.enterKey);
            yield return Frames(2);
            Assert.AreEqual(shipped, view.value);
            Assert.AreSame(view, Focused);
        }

        [UnityTest]
        public IEnumerator TheSecondKeys_AreAColumn(){
            yield return OpenSettings("page-controls");
            yield return Tap(Keys.rightArrowKey);
            List<VisualElement> rows = Hud.Q<ScrollView>("controls-list").Children().Where(r => Stops(r).Count > 0).ToList();
            for (int i = 0; i < rows.Count; i++){
                List<VisualElement> caps = Stops(rows[i]).Where(s => s.ClassListContains("key")).ToList();
                if (caps.Count > 1) Assert.AreSame(caps[1], Focused, $"\"{NameOf(rows[i])}\", also below the rows without keys");
                yield return Tap(Keys.downArrowKey);
            }
        }

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator HeldKey_KeepsTheFrameInTheList([Values("graphics", "controls")] string page){
            ViewSettings.HudSize = HudScale.Steps.Length - 1; // the Graphics page scrolls too
            yield return OpenSettings($"page-{page}");
            yield return Frames(3);
            ScrollView list = Hud.Q<ScrollView>($"{page}-list");
            Assert.Greater(list.contentContainer.layout.height, list.contentViewport.layout.height + 10f, "the page scrolls");
            List<VisualElement> rows = list.Children().Where(r => Stops(r).Count > 0).ToList();
            FocusWatch watch = FocusWatch.On(Hud);
            try{
                foreach ((KeyControl key, VisualElement end) in new[]{ (Keys.downArrowKey, rows[^1]), (Keys.upArrowKey, rows[0]) }){
                    float deadline = Time.realtimeSinceStartup + 30f;
                    yield return Hold(key);
                    while (!end.Contains(Focused) && Time.realtimeSinceStartup < deadline) yield return null;
                    yield return Hold();
                    Assert.IsTrue(watch.Way.Exists(end.Contains), $"{key.name} leads to \"{NameOf(end)}\"");
                    float at = list.scrollOffset.y, most = list.contentContainer.layout.height - list.contentViewport.layout.height;
                    Assert.AreEqual(end == rows[0] ? 0f : most, at, 1f, "the list is at its end, with what stands there and has no key");
                }

                Assert.IsEmpty(rows.Where(row => !watch.Way.Exists(row.Contains)).Select(NameOf), "no row is left out");
                Assert.Greater(watch.Framed, 50);
                Assert.IsEmpty(watch.Faults, string.Join("\n", watch.Faults.Take(10)));
            }
            finally{
                Object.Destroy(watch.gameObject);
            }
        }

        // ── Keys and rows ────────────────────────────────────────────────────

        private VisualElement Focused => Hud.focusController.focusedElement as VisualElement;
        private KeyControl[] Arrows => new[]{ Keys.upArrowKey, Keys.downArrowKey, Keys.leftArrowKey, Keys.rightArrowKey };

        private List<VisualElement> Caps(int row) =>
            Stops(Hud.Q<ScrollView>("controls-list").Children().Where(r => Stops(r).Count > 0).ElementAt(row)).Where(s => s.ClassListContains("key")).ToList();

        private static string NameOf(VisualElement row) => row.Q<Label>(className: "kr__name")?.text ?? row.name;

        /// <summary>What of a row can be used now, from left to right.</summary>
        private static List<VisualElement> Stops(VisualElement row) => row.resolvedStyle.display == DisplayStyle.None
            ? new List<VisualElement>()
            : row.Query<VisualElement>().Where(e => e is Button or SliderInt && e.enabledInHierarchy && e.resolvedStyle.visibility == Visibility.Visible).ToList();

        /// <summary>Presses the key once for each name, and that is what then has the focus.</summary>
        private IEnumerator Walk(KeyControl key, params string[] names){
            foreach (string name in names){
                string from = Focused?.name;
                yield return Tap(key);
                Assert.AreEqual(name, Focused?.name, $"{key.name} from {from}");
            }
        }
    }
}
