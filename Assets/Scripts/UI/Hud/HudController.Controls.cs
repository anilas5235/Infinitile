using System;
using System.Collections.Generic;
using Engine.Scripts.Controls;
using Player;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UIElements;

namespace UI{
    /// <summary>
    ///     The Controls page of the settings: every action with its two keys and the gamepad button, built from
    ///     <see cref="KeyBindings" />, the look settings, and hold or toggle. A click on a key waits for the new one (Esc
    ///     cancels). A key another action has swaps with it; both rows are marked until the next change. The page beside it,
    ///     the drawn keyboard, is in HudController.Overview.cs.
    /// </summary>
    public partial class HudController{
        /// <summary>A row of the list, or one of the hotbar slots.</summary>
        private sealed class KeyView{
            public KeyEntry Entry;
            public VisualElement Element, Swap;
            public Button[] Caps;
            public Button Reset;
            public Label Other, SlotNumber;
        }

        private enum Picking{
            No,

            /// <summary>What was pressed to get here (the click, Enter) has to be let go of first.</summary>
            Arming,
            Waiting,

            /// <summary>The picked key is still down; it must not reach the menu or the game.</summary>
            Releasing
        }

        private readonly List<KeyView> _keyViews = new();
        private VisualElement _controlsPanel, _keyCatcher;
        private ScrollView _controlsList;
        private Button _pageGraphics, _pageControls, _controlsReset, _controlsOverview, _slotsReset;
        private Button _invertSwitch, _sprintHold, _sprintToggle, _sneakHold, _sneakToggle;
        private SliderInt _sensitivity; // in tenths, so that a step of the keyboard or the gamepad is one
        private Label _sensitivityValue;
        private VisualElement _startFlyingCap;

        private Picking _picking;
        private KeyView _pickView;
        private int _pickSlot;
        private KeyRow _swapA, _swapB;
        private string _swapKeyA, _swapKeyB;

        private void BindControls(){
            _controlsPanel = Root.Q("controls-panel");
            _controlsList = Root.Q<ScrollView>("controls-list");
            _keyCatcher = Root.Q("key-catcher");
            _pageGraphics = Root.Q<Button>("page-graphics");
            _pageControls = Root.Q<Button>("page-controls");
            _controlsReset = Root.Q<Button>("controls-reset");
            _controlsOverview = Root.Q<Button>("controls-overview");
            AddGlyph("controls-reset-icon", GlyphKind.Reset, Paper);
            AddGlyph("controls-overview-icon", GlyphKind.Keyboard, Paper);
            KeyNames.Font = displayFont;

            _keyViews.Clear();
            _controlsList.Clear();
            _picking = Picking.No;
            _pageGraphics.clicked += OpenGraphics;
            _pageControls.clicked += OpenControls;
            _controlsReset.clicked += ResetControls;
            _controlsOverview.clicked += OpenOverview;
            _controlsList.RegisterCallback<NavigationMoveEvent>(FollowFocus);
            // While a key is picked, nothing pressed reaches the menu
            foreach (Action<VisualElement> hold in new Action<VisualElement>[]{ Hold<KeyDownEvent>, Hold<KeyUpEvent>,
                         Hold<NavigationSubmitEvent>, Hold<NavigationCancelEvent>, Hold<NavigationMoveEvent> }) hold(_menu);
            BindOverview();
            InputSystem.onDeviceChange += OnDeviceChange;
        }

        private void UnbindControls(){
            InputSystem.onDeviceChange -= OnDeviceChange;
            StopPicking();
            _pageGraphics.clicked -= OpenGraphics;
            _pageControls.clicked -= OpenControls;
            _controlsReset.clicked -= ResetControls;
            _controlsOverview.clicked -= OpenOverview;
            _controlsList.UnregisterCallback<NavigationMoveEvent>(FollowFocus);
            foreach (Action<VisualElement> free in new Action<VisualElement>[]{ Free<KeyDownEvent>, Free<KeyUpEvent>,
                         Free<NavigationSubmitEvent>, Free<NavigationCancelEvent>, Free<NavigationMoveEvent> }) free(_menu);
            UnbindOverview();
        }

        private void Hold<T>(VisualElement element) where T : EventBase<T>, new(){
            element.RegisterCallback<T>(SwallowWhilePicking, TrickleDown.TrickleDown);
        }

        private void Free<T>(VisualElement element) where T : EventBase<T>, new(){
            element.UnregisterCallback<T>(SwallowWhilePicking, TrickleDown.TrickleDown);
        }

        private void SwallowWhilePicking<T>(T evt) where T : EventBase<T>, new(){
            if (_picking == Picking.No) return;
            evt.StopImmediatePropagation();
            _menu.focusController?.IgnoreEvent(evt);
        }

        // ── Pages ────────────────────────────────────────────────────────────

        private void OpenGraphics(){
            ShowSettingsPage(false);
            RefreshSettings();
        }

        private void OpenControls(){
            if (_keyViews.Count == 0) BuildControls();
            ShowSettingsPage(true);
            RefreshControls();
            // Asks for the key names again, in case nobody said that the player changed the keyboard layout
            if (Keyboard.current != null) InputSystem.QueueConfigChangeEvent(Keyboard.current);
        }

        private void ShowSettingsPage(bool controls){
            Show(Root.Q("graphics-page"), !controls);
            Show(_controlsPanel, controls);
            Show(_controlsReset, controls);
            Show(_controlsOverview, controls);
            MarkPage(_pageGraphics, !controls, GlyphKind.Screen);
            MarkPage(_pageControls, controls, GlyphKind.Keyboard);
            if (!controls) LeaveControls();
        }

        private void MarkPage(Button block, bool on, GlyphKind glyph){
            block.EnableInClassList("page--on", on);
            VisualElement well = block.Q(className: "page__well");
            well.Clear();
            well.Add(new HudGlyph(glyph, on ? Ink : Paper));
        }

        /// <summary>The page goes out of sight: the marks of the last swap are gone when it comes back.</summary>
        private void LeaveControls(){
            StopPicking();
            _swapA = _swapB = null;
            ControlSettings.SaveSensitivity();
        }

        // ── The list ─────────────────────────────────────────────────────────

        private void BuildControls(){
            foreach (KeyGroup group in (KeyGroup[])Enum.GetValues(typeof(KeyGroup))){
                if (group == KeyGroup.Debug) AddLookAndHold();
                AddGroup(group);
            }
        }

        private void AddGroup(KeyGroup group){
            List<KeyEntry> entries = new();
            foreach (KeyEntry entry in KeyBindings.Entries)
                if (entry.Group == group) entries.Add(entry);
            if (entries.Count == 0) return;

            VisualElement head = Section(group.ToString());
            if (_controlsList.childCount == 1)
                foreach (string column in new[]{ "Key", "Second key", "Gamepad" }) head.Add(Text(column, "kr__col kr__head"));

            if (group == KeyGroup.Hotbar) AddSlots(entries);
            foreach (KeyEntry entry in entries){
                if (group == KeyGroup.Hotbar) break;
                AddKeyRow(entry);
                if (entry == KeyBindings.Jump) _startFlyingCap = AddFixedRow("Start flying", entry.Pad.Length > 0 ? "2 x " + entry.Pad : "");
            }

            if (group == KeyGroup.Hotbar){
                VisualElement cap = AddFixedRow("Next, previous slot", PadOf("HotbarPrevious", "HotbarNext"));
                cap.Add(new MouseGlyph(MouseGlyph.Part.Wheel, CapGrey));
                cap.Add(Text("Wheel", "key__text"));
            }

            if (group == KeyGroup.Windows) FillCap(AddFixedRow("Menu, back", PadOf("Menu")), KeyNames.Key("escape"), CapGrey);
        }

        private static readonly Color CapGrey = new Color32(150, 160, 178, 255);

        private static string PadOf(params string[] actions){
            List<string> names = new();
            foreach (string name in actions)
                if (HudInput.Map()?.FindAction(name) is{ } action)
                    foreach (InputBinding binding in action.bindings)
                        if (binding.path.StartsWith("<Gamepad>", StringComparison.Ordinal)) names.Add(KeyNames.OfPad(binding.path));
            return string.Join(", ", names);
        }

        private static Label Text(string text, string classes){
            Label label = new(text){ pickingMode = PickingMode.Ignore };
            foreach (string name in classes.Split(' ')) label.AddToClassList(name);
            return label;
        }

        private static VisualElement Box(string classes, VisualElement parent){
            VisualElement box = new(){ pickingMode = PickingMode.Ignore };
            foreach (string name in classes.Split(' ')) box.AddToClassList(name);
            parent.Add(box);
            return box;
        }

        private VisualElement Section(string title){
            VisualElement row = Box(_controlsList.childCount == 0 ? "kr kr--section kr--first" : "kr kr--section", _controlsList);
            row.Add(Text(title, "kr__section"));
            return row;
        }

        private VisualElement Row(string name){
            VisualElement row = Box("kr", _controlsList);
            row.Add(Text(name, "kr__name"));
            return row;
        }

        private void AddKeyRow(KeyEntry entry){
            VisualElement row = Row(entry.Label);
            KeyView view = new(){ Entry = entry, Element = row, Caps = new Button[entry.Row.Slots] };
            view.Swap = Box("kr__swap", row);
            Box("kr__swap-icon", view.Swap).Add(new HudGlyph(GlyphKind.Swap, Accent));
            view.Swap.Add(view.Other = Text("", "kr__other"));
            row.Add(view.Reset = ResetButton(() => ResetKeys(view)));
            for (int slot = 0; slot < 2; slot++){
                VisualElement column = Box("kr__col", row);
                if (slot < view.Caps.Length) column.Add(view.Caps[slot] = KeyButton(view, slot));
            }

            AddPad(row, entry.Pad);
            _keyViews.Add(view);
        }

        /// <summary>The nine hotbar keys in one row; a changed one says which slot it is.</summary>
        private void AddSlots(List<KeyEntry> entries){
            VisualElement row = Row($"Slots 1 to {entries.Count}");
            row.AddToClassList("kr--slots");
            row.Add(_slotsReset = ResetButton(ResetSlots));
            VisualElement keys = Box("slots", row);
            for (int i = 0; i < entries.Count; i++){
                VisualElement slot = Box("slots__slot", keys);
                KeyView view = new(){ Entry = entries[i], Element = slot, Caps = new Button[1] };
                slot.Add(view.Caps[0] = KeyButton(view, 0));
                slot.Add(view.SlotNumber = Text($"{i + 1}", "slots__number"));
                _keyViews.Add(view);
            }
        }

        private static void AddPad(VisualElement row, string pad){
            VisualElement column = Box("kr__col", row);
            if (pad.Length > 0) Box("key key--fixed", column).Add(Text(pad, "key__text"));
        }

        /// <summary>A row the player cannot change; returns its empty key.</summary>
        private VisualElement AddFixedRow(string name, string pad){
            VisualElement row = Row(name);
            VisualElement cap = Box("key key--fixed", Box("kr__col", row));
            Box("kr__col", row);
            AddPad(row, pad);
            return cap;
        }

        private Button KeyButton(KeyView view, int slot){
            Button button = PlainButton(new Button(() => StartPicking(view, slot)));
            button.AddToClassList("key");
            return button;
        }

        private static Button ResetButton(Action clicked){
            Button button = PlainButton(new Button(clicked));
            button.AddToClassList("kr__reset");
            button.Add(new HudGlyph(GlyphKind.Reset, new Color32(200, 207, 217, 255)));
            return button;
        }

        /// <summary>Puts a key's name on a cap: arrows and mouse buttons as a picture.</summary>
        private static void FillCap(VisualElement cap, string path, Color color){
            cap.Clear();
            if (path.Length == 0) return;
            string name = KeyNames.Of(path);
            float? turn = ArrowTurn(path);
            if (turn is{ } degrees){
                HudGlyph arrow = new(GlyphKind.Arrow, color){ style ={ rotate = new Rotate(new Angle(degrees, AngleUnit.Degree)) } };
                Box("key__arrow", cap).Add(arrow);
                return;
            }

            if (MouseGlyph.PartOf(path) is{ } part) cap.Add(new MouseGlyph(part, color));
            cap.Add(Text(name, "key__text"));
        }

        private static float? ArrowTurn(string path){
            return path switch{
                "<Keyboard>/upArrow" => 0f,
                "<Keyboard>/rightArrow" => 90f,
                "<Keyboard>/downArrow" => 180f,
                "<Keyboard>/leftArrow" => 270f,
                _ => null
            };
        }

        private void AddLookAndHold(){
            Section("Look");
            VisualElement look = Row("Sensitivity");
            look.Add(_sensitivityValue = Text("", "kr__value"));
            _sensitivity = new SliderInt(Mathf.RoundToInt(ControlSettings.MinSensitivity * 10f),
                Mathf.RoundToInt(ControlSettings.MaxSensitivity * 10f)){ fill = true, name = "look-sensitivity" };
            _sensitivity.AddToClassList("hud-slider");
            _sensitivity.RegisterValueChangedCallback(evt => {
                ControlSettings.Sensitivity = evt.newValue / 10f;
                RefreshLookAndHold();
            });
            look.Add(_sensitivity);

            VisualElement invert = Row("Invert vertical look");
            invert.Add(_invertSwitch = PlainButton(new Button(() => {
                ControlSettings.InvertLook = !ControlSettings.InvertLook;
                RefreshLookAndHold();
            })));
            _invertSwitch.AddToClassList("switch");
            Box("switch__knob", _invertSwitch);

            Section("Hold or toggle");
            AddHoldRow("Sprint", on => ControlSettings.SwitchSprint = on, out _sprintHold, out _sprintToggle);
            AddHoldRow("Sneak", on => ControlSettings.SwitchSneak = on, out _sneakHold, out _sneakToggle);
        }

        private void AddHoldRow(string name, Action<bool> set, out Button hold, out Button toggle){
            VisualElement row = Row(name);
            row.Add(hold = Choice("Hold", false));
            row.Add(toggle = Choice("Toggle", true));
            return;

            Button Choice(string text, bool value){
                Button tile = Tile(text, () => {
                    set(value);
                    RefreshLookAndHold();
                });
                tile.AddToClassList("t--small");
                return tile;
            }
        }

        // ── Refresh ──────────────────────────────────────────────────────────

        private void RefreshControls(){
            bool slotsChanged = false;
            foreach (KeyView view in _keyViews){
                KeyRow row = view.Entry.Row;
                bool swapped = row == _swapA || row == _swapB;
                for (int slot = 0; slot < view.Caps.Length; slot++){
                    Button cap = view.Caps[slot];
                    bool picked = _picking != Picking.No && view == _pickView && slot == _pickSlot;
                    if (picked){
                        cap.Clear();
                        cap.Add(Text(". . .", "key__text"));
                    }
                    else FillCap(cap, row[slot], Paper);

                    cap.EnableInClassList("key--pick", picked);
                    cap.EnableInClassList("key--empty", !picked && row[slot].Length == 0);
                    cap.EnableInClassList("key--missing", !picked && slot == 0 && !row.HasKey);
                    cap.EnableInClassList("key--swapped", !picked && swapped && row[slot].Length > 0 &&
                                                                (row[slot] == _swapKeyA || row[slot] == _swapKeyB));
                }

                view.Element.EnableInClassList("kr--pick", _picking != Picking.No && view == _pickView);
                view.Element.EnableInClassList("kr--swapped", swapped && view.SlotNumber == null);
                if (view.SlotNumber != null){
                    slotsChanged |= row.Changed;
                    Show(view.SlotNumber, row.Changed);
                    continue;
                }

                view.Reset.EnableInClassList("kr__reset--on", row.Changed);
                Show(view.Swap, swapped);
                if (swapped) view.Other.text = LabelOf(row == _swapA ? _swapB : _swapA);
            }

            _slotsReset?.EnableInClassList("kr__reset--on", slotsChanged);
            _controlsList.EnableInClassList("list--picking", _picking != Picking.No);
            if (_startFlyingCap != null){
                _startFlyingCap.Clear();
                if (KeyBindings.Jump.Row.HasKey){
                    _startFlyingCap.Add(Text("2 x", "key__text key__times"));
                    VisualElement key = Box("key__inner", _startFlyingCap);
                    FillCap(key, KeyBindings.Jump.Row[0], CapGrey);
                }
            }

            RefreshLookAndHold();
        }

        private static string LabelOf(KeyRow row){
            foreach (KeyEntry entry in KeyBindings.Entries)
                if (entry.Row == row) return entry.Label;
            return "";
        }

        private void RefreshLookAndHold(){
            _controlsReset.SetEnabled(KeyBindings.Table.Changed || ControlSettings.Changed);
            if (_sensitivity == null) return;
            _sensitivity.SetValueWithoutNotify(Mathf.RoundToInt(ControlSettings.Sensitivity * 10f));
            _sensitivityValue.text = FormattableString.Invariant($"{ControlSettings.Sensitivity:0.0}");
            _invertSwitch.EnableInClassList("switch--on", ControlSettings.InvertLook);
            _sprintHold.EnableInClassList("t--on", !ControlSettings.SwitchSprint);
            _sprintToggle.EnableInClassList("t--on", ControlSettings.SwitchSprint);
            _sneakHold.EnableInClassList("t--on", !ControlSettings.SwitchSneak);
            _sneakToggle.EnableInClassList("t--on", ControlSettings.SwitchSneak);
        }

        private void FollowFocus(NavigationMoveEvent evt){
            _controlsList.schedule.Execute(() => {
                if (_controlsList.focusController?.focusedElement is VisualElement focused && _controlsList.Contains(focused))
                    _controlsList.ScrollTo(focused);
            });
        }

        // ── Changing keys ────────────────────────────────────────────────────

        private void StartPicking(KeyView view, int slot){
            if (_picking != Picking.No) return;
            _picking = Picking.Arming;
            _pickView = view;
            _pickSlot = slot;
            _swapA = _swapB = null;
            // Off, so that a key the game has does not act while it is picked
            InputSystem.actions.FindActionMap("Hud")?.Disable();
            Show(_keyCatcher, true);
            RefreshControls();
        }

        private void StopPicking(){
            if (_picking == Picking.No) return;
            _picking = Picking.No;
            _pickView = null;
            HudInput.Map();
            Show(_keyCatcher, false);
            RefreshControls();
        }

        /// <summary>A key pressed in another window is not meant for the page.</summary>
        private void OnApplicationFocus(bool focused){
            if (!focused && _picking != Picking.No) _picking = Picking.Releasing;
        }

        /// <summary>Waits for the new key; true while it does, and the keys do nothing else.</summary>
        private bool UpdatePicking(){
            switch (_picking){
                case Picking.No: return false;
                case Picking.Arming:
                    if (!AnyDown()) _picking = Picking.Waiting;
                    return true;
                case Picking.Waiting:
                    if (CancelPressed()){
                        _picking = Picking.Releasing;
                        return true;
                    }

                    if (PressedKey() is not{ } key) return true;
                    KeyRow row = _pickView.Entry.Row;
                    _swapKeyA = key;
                    _swapKeyB = row[_pickSlot];
                    _swapB = KeyBindings.Table.Assign(row, _pickSlot, key);
                    _swapA = _swapB == null ? null : row;
                    CommitKeys();
                    _picking = Picking.Releasing;
                    return true;
                default:
                    if (!AnyDown()) StopPicking();
                    return true;
            }
        }

        private static readonly string[] MouseButtons = { KeyNames.LeftButton, KeyNames.RightButton, KeyNames.MiddleButton,
            KeyNames.BackButton, KeyNames.ForwardButton };

        private static ButtonControl MouseButton(int index){
            Mouse mouse = Mouse.current;
            return index switch{
                0 => mouse.leftButton,
                1 => mouse.rightButton,
                2 => mouse.middleButton,
                3 => mouse.backButton,
                _ => mouse.forwardButton
            };
        }

        private static bool AnyDown(){
            if (Keyboard.current != null)
                foreach (KeyControl key in Keyboard.current.allKeys)
                    if (key is{ isPressed: true } && KeyNames.CanBind(key)) return true;
            if (Keyboard.current?.escapeKey.isPressed == true) return true;
            if (Mouse.current != null)
                for (int i = 0; i < MouseButtons.Length; i++)
                    if (MouseButton(i).isPressed) return true;
            Gamepad pad = Gamepad.current;
            return pad != null && (pad.buttonSouth.isPressed || pad.buttonEast.isPressed || pad.startButton.isPressed);
        }

        /// <summary>Esc, or B or Start of the gamepad.</summary>
        private static bool CancelPressed(){
            Gamepad pad = Gamepad.current;
            return Keyboard.current?.escapeKey.wasPressedThisFrame == true ||
                   pad != null && (pad.buttonEast.wasPressedThisFrame || pad.startButton.wasPressedThisFrame);
        }

        private static string PressedKey(){
            if (Keyboard.current != null)
                foreach (KeyControl key in Keyboard.current.allKeys)
                    if (key is{ wasPressedThisFrame: true } && KeyNames.CanBind(key)) return KeyNames.Key(key.name);
            if (Mouse.current != null)
                for (int i = 0; i < MouseButtons.Length; i++)
                    if (MouseButton(i).wasPressedThisFrame) return MouseButtons[i];
            return null;
        }

        private void ResetKeys(KeyView view){
            KeyBindings.Table.Reset(view.Entry.Row);
            KeysChanged();
        }

        private void ResetSlots(){
            foreach (KeyView view in _keyViews)
                if (view.SlotNumber != null) KeyBindings.Table.Reset(view.Entry.Row);
            KeysChanged();
        }

        /// <summary>Everything on the page as shipped: the keys, the look and hold or toggle.</summary>
        private void ResetControls(){
            KeyBindings.Table.ResetAll();
            ControlSettings.Reset();
            KeysChanged();
        }

        /// <summary>The player has another keyboard or keyboard layout: the keys may have other names.</summary>
        private void OnDeviceChange(InputDevice device, InputDeviceChange change){
            if (device is not Keyboard || change is not (InputDeviceChange.ConfigurationChanged or InputDeviceChange.Added)) return;
            ShowKeyNames();
            if (_keyViews.Count > 0) RefreshControls();
            _boardSize = Vector2.zero;
            DrawIfNew();
        }

        private void KeysChanged(){
            _swapA = _swapB = null;
            CommitKeys();
            RefreshControls();
        }

        private void CommitKeys(){
            KeyBindings.Commit();
            ShowKeyNames();
        }

        /// <summary>The keys that stand outside the menu: on the hotbar and in the hints.</summary>
        private void ShowKeyNames(){
            RefreshSlotKeys();
            BuildHints();
            RefreshHints();
        }
    }
}
