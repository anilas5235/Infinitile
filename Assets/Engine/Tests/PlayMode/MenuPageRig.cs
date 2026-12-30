using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The running game with its menu drawn into a picture of any size, and a keyboard and a mouse of the test. No
    ///     window is needed.
    /// </summary>
    public abstract class MenuPageRig : PlayerEdgeCaseRig{
        private PlayerKeyboard _keys;
        private RenderTexture _screen;

        /// <summary>The script on the HUD; it lives in the game's assembly.</summary>
        protected MonoBehaviour HudController{ get; private set; }

        protected VisualElement Hud{ get; private set; }
        protected PanelSettings Panel{ get; private set; }
        protected Keyboard Keys => _keys.Keys;
        protected Mouse Mouse => _keys.Mouse;

        [UnitySetUp]
        public IEnumerator SetUpMenu(){
            UIDocument document = Object.FindObjectsByType<UIDocument>(FindObjectsSortMode.None)
                .First(d => d.rootVisualElement?.Q("hud") != null);
            HudController = (MonoBehaviour)document.GetComponent("HudController");
            Hud = document.rootVisualElement.Q("hud");
            Panel = document.panelSettings;
            Screen(1920, 1080);
            _keys = new PlayerKeyboard();
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDownMenu(){
            HudController.SendMessage("SetInventory", false);
            HudController.SendMessage("SetMenu", false);
            _keys.Dispose();
            Panel.targetTexture = null;
            Object.Destroy(_screen);
            yield return null;
        }

        /// <summary>The HUD is drawn into a picture of this size; without a window it has no other place.</summary>
        protected void Screen(int width, int height){
            RenderTexture old = _screen;
            _screen = new RenderTexture(width, height, 24);
            Panel.targetTexture = _screen;
            if (old) Object.Destroy(old);
        }

        /// <summary>Opens the menu on a page of the settings, by the page's button.</summary>
        protected IEnumerator OpenSettings(string page){
            HudController.SendMessage("SetMenu", true);
            yield return null;
            Press(Hud.Q<Button>("menu-settings"));
            Press(Hud.Q<Button>(page));
            yield return Frames(2);
        }

        protected IEnumerator CloseMenu(){
            HudController.SendMessage("SetMenu", false);
            yield return Frames(2);
        }

        protected static void Press(Button button){
            Assert.IsNotNull(button);
            using NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        /// <summary>A field of the settings that opens a list; its text is what is picked.</summary>
        protected Button Field(string row) => Hud.Q(row).Q<Button>(className: "field");

        /// <summary>The entries of the list that is open.</summary>
        protected List<Button> Entries => Hud.Q("choice-list").Query<Button>(className: "entry").ToList();

        /// <summary>Opens the field's list, picks this entry.</summary>
        protected void Choose(string row, string text){
            Press(Field(row));
            Button entry = Entries.Find(e => e.text == text);
            Assert.IsNotNull(entry, $"\"{text}\" in the list of {row}");
            Press(entry);
        }

        /// <summary>What the field's list has, with the badges, for example "1920 x 1080 NATIVE NOW".</summary>
        protected List<string> Listed(string row){
            Press(Field(row));
            List<string> texts = Entries.ConvertAll(e => string.Join(" ", e.Query<Label>(className: "badge").ToList().Select(b => b.text).Prepend(e.text)));
            HudController.SendMessage("MenuBack");
            Assert.IsFalse(Shown("choice-list"), "the menu key closes the list");
            return texts;
        }

        /// <summary>The element and everything it is in are shown.</summary>
        protected bool Shown(string name){
            for (VisualElement e = Hud.Q(name); e != null; e = e.parent)
                if (e.resolvedStyle.display == DisplayStyle.None) return false;
            return Hud.Q(name) != null;
        }

        protected static IEnumerator Frames(int count){
            for (int i = 0; i < count; i++) yield return null;
        }

        /// <summary>These keys are down and no others.</summary>
        protected IEnumerator Hold(params KeyControl[] keys){
            _keys.Hold(keys);
            yield return Frames(2);
        }

        protected IEnumerator Tap(KeyControl key){
            yield return Hold(key);
            yield return Hold();
        }
    }
}
