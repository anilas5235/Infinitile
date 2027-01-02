using System;
using System.Collections.Generic;
using Engine.Scripts.Screens;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UIElements;

namespace UI{
    /// <summary>
    ///     What the keyboard and the gamepad are on in a menu. There is always something, as without it no key reaches the
    ///     menu. Once keys are used a frame is drawn round it: white on the dark cards, dark on the light background. The frame
    ///     lies over the page, so nothing moves when it comes, and the mouse takes it away. In a list that scrolls, the list
    ///     follows in the same frame, and what is outside of the list is cut off.
    ///     Where a key leads to is not left to Unity, which goes by the position on the screen: every page says it itself.
    ///     A short line that is seen as a whole goes round (<see cref="Round" />), a list that scrolls has two ends. What stands
    ///     beside something else is reached with the key for that side.
    /// </summary>
    internal sealed class MenuFocus : VisualElement{
        private const float Gap = 5f;
        private const float Room = 12f; // what a list shows above and below what it scrolled to
        private const int LongestWait = 10; // frames: what is not drawn by then does not get the focus

        private readonly VisualElement _root, _light, _ring;
        private readonly Func<VisualElement> _home;
        private VisualElement _seen; // the list has been scrolled to it
        private int _tries;
        private bool _given; // the menu set the focus, not a key: the list is scrolled to it all the same

        /// <param name="root">The menu, over the whole screen.</param>
        /// <param name="light">The page without a card behind it; null when there is none.</param>
        /// <param name="home">Where the focus starts on what is open; null when that looks after the focus itself.</param>
        internal MenuFocus(VisualElement root, VisualElement light, Func<VisualElement> home){
            _root = root;
            _light = light;
            _home = home;
            name = "focus-area";
            pickingMode = PickingMode.Ignore;
            AddToClassList("focus-area");
            _ring = new VisualElement{ name = "focus-ring", pickingMode = PickingMode.Ignore };
            _ring.AddToClassList("focus-ring");
            Add(_ring);
            style.display = DisplayStyle.None;
            root.Add(this);
            root.RegisterCallback<NavigationMoveEvent>(_ => Keys = true, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationSubmitEvent>(_ => Keys = true, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerDownEvent>(_ => Keys = false, TrickleDown.TrickleDown);
        }

        /// <summary>The menu was last used with keys, not with the mouse.</summary>
        internal bool Keys{ get; private set; }

        /// <summary>Takes the focus once it is drawn: before that nothing can have it.</summary>
        internal VisualElement Wanted{ get; private set; }

        internal VisualElement Current => _root.focusController?.focusedElement as VisualElement;

        internal void Want(VisualElement element){
            Wanted = element;
            _tries = 0;
        }

        /// <summary>The menu closes: no key may reach it, and it opens again without a frame.</summary>
        internal void Release(){
            Want(null);
            Keys = false;
            if (Current is{ } at && _root.Contains(at)) at.Blur();
            _seen = null;
            Tick(false);
        }

        /// <summary>Once a frame after the keys, as the page may scroll or change under the frame.</summary>
        internal void Tick(bool open = true){
            if (open && !GameScreen.Switcher.Asking) Give();
            VisualElement at = open ? Current : null;
            bool there = at != null && at != _root && at.worldBound.width > 0f && IsShown(at);
            if (there && at != _seen){
                if (Keys || _given) Reveal(at);
                _seen = at;
                _given = false;
            }

            Rect area = default;
            bool show = there && Keys && Area(at, out area);
            if (show != (style.display == DisplayStyle.Flex)) style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            if (!show) return;
            _ring.EnableInClassList("focus-ring--dark", _light != null && _light.Contains(at));
            Rect box = _root.WorldToLocal(at.worldBound);
            Place(this, area);
            Place(_ring, new Rect(box.position - area.position + new Vector2(Gap, Gap), box.size)); // the area itself begins a gap further out
        }

        private void Give(){
            if (Wanted != null){
                Wanted.Focus();
                if (Current != Wanted && ++_tries < LongestWait) return;
                _given = Current == Wanted;
                _seen = null;
                Want(null);
            }

            if (Current is not{ } at || !_root.Contains(at) || !CanHave(at)) _home()?.Focus();
        }

        /// <summary>The list the element is in, else the whole menu. False when nothing of the element is in sight.</summary>
        private bool Area(VisualElement at, out Rect area){
            VisualElement view = at.GetFirstAncestorOfType<ScrollView>()?.contentViewport;
            area = _root.WorldToLocal((view ?? _root).worldBound);
            return view == null || view.worldBound.Overlaps(at.worldBound);
        }

        private static void Place(VisualElement element, Rect at){
            element.style.left = at.xMin - Gap;
            element.style.top = at.yMin - Gap;
            element.style.width = at.width + 2f * Gap;
            element.style.height = at.height + 2f * Gap;
        }

        /// <summary>
        ///     Scrolls the element's row into view, with the heading above it if it has one, and at the first and the last row
        ///     that keys reach to the end of the list. At once: Unity's own ScrollTo may wait for the layout, and the frame would
        ///     stand outside of the list meanwhile.
        /// </summary>
        private static void Reveal(VisualElement at){
            if (at.GetFirstAncestorOfType<ScrollView>() is not{ } list) return;
            VisualElement content = list.contentContainer, row = at;
            while (row.hierarchy.parent != content) row = row.hierarchy.parent;
            float top = row.layout.yMin - Room, bottom = row.layout.yMax + Room;
            float view = list.contentViewport.layout.height, now = list.scrollOffset.y, to = now;
            int index = content.hierarchy.IndexOf(row), count = content.hierarchy.childCount;
            bool first = true, last = true;
            for (int i = 0; i < count; i++)
                if (i != index && HasStop(content.hierarchy[i])) (first, last) = (first && i > index, last && i < index);
            bool headed = index > 0 && content.hierarchy[index - 1].ClassListContains("kr--section");
            to = Mathf.Min(to, first ? 0f : headed ? content.hierarchy[index - 1].layout.yMin : top);
            to = Mathf.Max(to, last ? content.layout.height - view : bottom - view);
            to = Mathf.Min(to, top); // the row itself before everything else
            to = Mathf.Clamp(to, 0f, Mathf.Max(content.layout.height - view, 0f));
            if (!Mathf.Approximately(to, now)) list.scrollOffset = new Vector2(list.scrollOffset.x, to);
        }

        private static bool HasStop(VisualElement row) =>
            CanHave(row) || row.Query<VisualElement>().Where(e => e is Button or SliderInt && CanHave(e)).First() != null;

        // ── For the ways through a page ──────────────────────────────────────

        internal static bool CanHave(VisualElement element) =>
            element is{ focusable: true, enabledInHierarchy: true } && element.resolvedStyle.visibility == Visibility.Visible && IsShown(element);

        private static bool IsShown(VisualElement element){
            for (; element != null; element = element.hierarchy.parent)
                if (element.resolvedStyle.display == DisplayStyle.None) return false;
            return true;
        }

        /// <summary>Those of the elements that can have the focus now.</summary>
        internal static List<VisualElement> Stops(params VisualElement[] elements){
            List<VisualElement> stops = new();
            foreach (VisualElement element in elements)
                if (CanHave(element)) stops.Add(element);
            return stops;
        }

        /// <summary>The next one along the line; at its ends, for what is not in it, and for a key of the other direction, null.</summary>
        internal static VisualElement Next(List<VisualElement> line, VisualElement from, int step){
            int at = line.IndexOf(from), to = at + step;
            return step == 0 || at < 0 || to < 0 || to >= line.Count ? null : line[to];
        }

        /// <summary>
        ///     Like <see cref="Next" />, and past an end it goes on at the other one. Not for a key that is held: that stops at
        ///     the end, and only pressed again it goes round.
        /// </summary>
        internal static VisualElement Round(NavigationMoveEvent evt, List<VisualElement> line, VisualElement from, int step){
            if (Next(line, from, step) is{ } next) return next;
            return step != 0 && line.Contains(from) && IsNew(evt) ? line[step > 0 ? 0 : line.Count - 1] : null;
        }

        /// <summary>
        ///     The key went down in this frame; else it is held, and Unity repeats it. The keys are those of Unity's own action
        ///     for the ways in a menu, which takes a stick for four keys too. Tab is none of them and always counts as new.
        /// </summary>
        private static bool IsNew(NavigationMoveEvent evt){
            if (evt.direction is NavigationMoveEvent.Direction.Next or NavigationMoveEvent.Direction.Previous) return true;
            if (Keyboard.current is{ } keys && (Down(keys.upArrowKey, keys.downArrowKey, keys.leftArrowKey, keys.rightArrowKey) || Down(keys.wKey, keys.sKey, keys.aKey, keys.dKey))) return true;
            if (Gamepad.current is{ } pad && (Down(pad.dpad.up, pad.dpad.down, pad.dpad.left, pad.dpad.right) || Pushed(pad.leftStick) || Pushed(pad.rightStick))) return true;
            return Joystick.current is{ } joystick && Pushed(joystick.stick);

            static bool Down(ButtonControl up, ButtonControl down, ButtonControl left, ButtonControl right) =>
                up.wasPressedThisFrame || down.wasPressedThisFrame || left.wasPressedThisFrame || right.wasPressedThisFrame;

            static bool Pushed(StickControl stick) => Down(stick.up, stick.down, stick.left, stick.right);
        }

        /// <summary>-1 for up, 1 for down, else 0. The Tab key goes the same way.</summary>
        internal static int Vertical(NavigationMoveEvent evt) => evt.direction switch{
            NavigationMoveEvent.Direction.Up or NavigationMoveEvent.Direction.Previous => -1,
            NavigationMoveEvent.Direction.Down or NavigationMoveEvent.Direction.Next => 1,
            _ => 0
        };

        /// <summary>-1 for left, 1 for right, else 0.</summary>
        internal static int Sideways(NavigationMoveEvent evt) => evt.direction switch{
            NavigationMoveEvent.Direction.Left => -1,
            NavigationMoveEvent.Direction.Right => 1,
            _ => 0
        };

        /// <summary>The page has answered the key: the focus goes there, or stays for null, and Unity moves nothing.</summary>
        internal static void Go(EventBase evt, VisualElement to){
            FocusController focus = (evt.currentTarget as VisualElement)?.focusController;
            to?.Focus();
            evt.StopImmediatePropagation();
            focus?.IgnoreEvent(evt);
        }

        /// <summary>A page that is one line of buttons: up and down go round them, left and right do nothing.</summary>
        internal static void WalkLine(NavigationMoveEvent evt){
            VisualElement page = (VisualElement)evt.currentTarget;
            Go(evt, Round(evt, Buttons(page), page.focusController?.focusedElement as VisualElement, Vertical(evt)));
        }

        /// <summary>A question with its buttons side by side: every key goes round them, and none leads out.</summary>
        internal static void WalkQuestion(NavigationMoveEvent evt){
            VisualElement window = (VisualElement)evt.currentTarget, at = window.focusController?.focusedElement as VisualElement;
            List<VisualElement> line = Buttons(window);
            Go(evt, line.Contains(at) ? Round(evt, line, at, Vertical(evt) + Sideways(evt)) : line.Count > 0 ? line[0] : null);
        }

        private static List<VisualElement> Buttons(VisualElement page) => page.Query<Button>().ToList().ConvertAll<VisualElement>(button => button).FindAll(CanHave);
    }
}
