using System;
using System.Collections.Generic;
using Engine.Scripts.Screens;
using Engine.Scripts.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using Cursor = UnityEngine.Cursor;

namespace UI{
    /// <summary>
    ///     The screen on the Graphics page: window mode, monitor and resolution, which are picked first and go to
    ///     <see cref="GameScreen" /> together with Apply; the size of the HUD, the field of view and the brightness, at once.
    ///     A change that may leave no picture asks over the menu whether to keep it. The full screen key (F11, or Alt and
    ///     Enter) switches between full screen and window from anywhere.
    /// </summary>
    public partial class HudController{
        private const string LargeClass = "hud--large"; // the windows sit closer to the edges
        private const string SmallClass = "hud--small"; // the pages of the menu lie in the middle

        private readonly List<Button> _hudSizeTiles = new();
        private readonly List<Vector2Int> _sizes = new();
        private ChoiceField _modeField, _monitorField, _sizeField;
        private VisualElement _monitorLine, _screenLine, _ask;
        private Button _screenApply, _askKeep, _askBack;
        private Label _askBackText;
        private SliderInt _fov, _brightness;
        private Label _fovValue, _brightnessValue;
        private InputAction _fullScreen;
        private ScreenChoice _pickedScreen, _shownScreen;
        private int _pickedMonitor, _catchMouse, _askedSeconds;
        private bool _screenPicked; // the player picked something that is not applied yet
        private float _shippedScale;
        private PanelSettings _panelSettings;

        private void BindScreen(){
            _monitorLine = Root.Q("menu-monitor-line");
            _screenLine = Root.Q("menu-screen-line");
            _screenApply = Root.Q<Button>("menu-screen-apply");
            _ask = Root.Q("screen-ask");
            _askKeep = Root.Q<Button>("screen-keep");
            _askBack = Root.Q<Button>("screen-back");
            _askBackText = Root.Q<Label>("screen-back-text");
            AddGlyph("menu-screen-apply-icon", GlyphKind.Check, ApplyInk);
            AddGlyph("screen-keep-icon", GlyphKind.Check, ApplyInk);

            _modeField = AddChoiceField("menu-window-mode");
            _monitorField = AddChoiceField("menu-monitor");
            _sizeField = AddChoiceField("menu-resolution");

            _hudSizeTiles.Clear();
            VisualElement hudSizes = Root.Q("menu-hud-size");
            hudSizes.Clear();
            for (int i = 0; i < HudScale.Steps.Length; i++){
                int step = i;
                Button tile = SmallTile(HudScale.Steps[i].Label, () => {
                    ViewSettings.HudSize = step;
                    RefreshView();
                });
                hudSizes.Add(tile);
                _hudSizeTiles.Add(tile);
            }

            _fovValue = Root.Q<Label>("menu-fov-value");
            _fov = MenuSlider("menu-fov", ViewSettings.MinFieldOfView, ViewSettings.MaxFieldOfView, value => ViewSettings.FieldOfView = value);
            _brightnessValue = Root.Q<Label>("menu-brightness-value");
            _brightness = MenuSlider("menu-brightness", PictureBrightness.Min / PictureBrightness.Step,
                PictureBrightness.Max / PictureBrightness.Step, value => ViewSettings.Brightness = value * PictureBrightness.Step);

            AddReset("menu-hud-size", () => ViewSettings.HudSize != HudScale.Normal,
                () => ResetView(() => ViewSettings.HudSize = HudScale.Normal));
            AddReset("menu-fov", () => ViewSettings.FieldOfView != ViewSettings.DefaultFieldOfView,
                () => ResetView(() => ViewSettings.FieldOfView = ViewSettings.DefaultFieldOfView));
            AddReset("menu-brightness", () => ViewSettings.Brightness != PictureBrightness.Default,
                () => ResetView(() => ViewSettings.Brightness = PictureBrightness.Default));

            _screenApply.clicked += ApplyScreen;
            _askKeep.clicked += KeepScreen;
            _askBack.clicked += LeaveScreen;
            _ask.RegisterCallback<NavigationMoveEvent>(StayInQuestion, TrickleDown.TrickleDown);
            GameScreen.Changed += OnScreenChanged;
            GameScreen.Settled += CatchMouse;

            _panelSettings = GetComponent<UIDocument>().panelSettings;
            _shippedScale = _panelSettings.scale;
            ViewSettings.HudSizeChanged += ApplyHudSize;
            Root.RegisterCallback<GeometryChangedEvent>(OnHudResized);
            ApplyHudSize();
        }

        private void UnbindScreen(){
            _screenApply.clicked -= ApplyScreen;
            _askKeep.clicked -= KeepScreen;
            _askBack.clicked -= LeaveScreen;
            _ask.UnregisterCallback<NavigationMoveEvent>(StayInQuestion, TrickleDown.TrickleDown);
            GameScreen.Changed -= OnScreenChanged;
            GameScreen.Settled -= CatchMouse;
            ViewSettings.HudSizeChanged -= ApplyHudSize;
            Root.UnregisterCallback<GeometryChangedEvent>(OnHudResized);
            if (_panelSettings) _panelSettings.scale = _shippedScale; // in the Editor this is the asset itself
        }

        private static Button SmallTile(string text, Action clicked){
            Button tile = Tile(text, clicked);
            tile.AddToClassList("t--small");
            return tile;
        }

        private SliderInt MenuSlider(string place, int from, int to, Action<int> set){
            VisualElement line = Root.Q(place);
            line.Clear();
            SliderInt slider = new(from, to){ fill = true, name = place + "-slider" };
            slider.AddToClassList("hud-slider");
            slider.RegisterValueChangedCallback(evt => {
                set(evt.newValue);
                RefreshView();
            });
            line.Add(slider);
            return slider;
        }

        // ── The size of the HUD ──────────────────────────────────────────────

        private void OnHudResized(GeometryChangedEvent evt){
            CloseChoices(); // its place is worked out when it opens
            ApplyHudSize();
        }

        private void ApplyHudSize(){
            RenderTexture target = _panelSettings.targetTexture;
            float scale = HudScale.For(ViewSettings.HudSize, target
                ? new Vector2(target.width, target.height)
                : new Vector2(Screen.width, Screen.height));
            float wanted = _shippedScale * scale;
            if (!Mathf.Approximately(_panelSettings.scale, wanted)) _panelSettings.scale = wanted;
            Root.EnableInClassList(LargeClass, scale > 1f);
            Root.EnableInClassList(SmallClass, scale < 1f);
        }

        /// <summary>The sliders and the HUD's size as they are now.</summary>
        private void RefreshView(){
            _fov.SetValueWithoutNotify(ViewSettings.FieldOfView);
            _fovValue.text = $"{ViewSettings.FieldOfView}°";
            _brightness.SetValueWithoutNotify(ViewSettings.Brightness / PictureBrightness.Step);
            _brightnessValue.text = $"{ViewSettings.Brightness} %";
            for (int i = 0; i < _hudSizeTiles.Count; i++) _hudSizeTiles[i].EnableInClassList("t--on", i == ViewSettings.HudSize);
            RefreshResets();
        }

        private void ResetView(Action reset){
            reset();
            ViewSettings.Save();
            RefreshView();
        }

        // ── Mode, monitor and resolution ─────────────────────────────────────

        private void PickScreen(Func<ScreenChoice, ScreenChoice> change){
            if (GameScreen.Switcher.Busy) return;
            _pickedScreen = change(_pickedScreen);
            _screenPicked = true;
            RefreshScreen();
        }

        private void PickMonitor(int monitor){
            if (monitor == _pickedMonitor) return;
            PickScreen(choice => {
                choice.Monitor = GameScreen.Switcher.Monitors[monitor].Key;
                choice.Size = Vector2Int.zero;
                return choice;
            });
        }

        /// <summary>Shows what is picked; the monitors and sizes are listed anew, because both can change at any time.</summary>
        private void RefreshScreen(){
            ScreenSwitcher screen = GameScreen.Switcher;
            if (!_screenPicked) _pickedScreen = screen.Choice;
            _shownScreen = screen.Choice;
            _pickedMonitor = screen.MonitorOf(_pickedScreen);

            _modeField.Choices.Clear();
            foreach (WindowMode mode in new[]{ WindowMode.Borderless, WindowMode.Exclusive, WindowMode.Window }){
                if (mode == WindowMode.Exclusive && !screen.HasExclusive) continue;
                _modeField.Choices.Add(new Choice(mode.ToString(), mode == _pickedScreen.Mode, () => PickScreen(choice => {
                    choice.Mode = mode;
                    return choice;
                }), Badges(mode == screen.Choice.Mode)));
            }

            RefreshChoice(_modeField);

            Show(_monitorLine, screen.Monitors.Count > 1);
            _monitorField.Choices.Clear();
            for (int i = 0; i < screen.Monitors.Count; i++){
                int monitor = i;
                _monitorField.Choices.Add(new Choice(MonitorName(screen.Monitors, i), i == _pickedMonitor, () => PickMonitor(monitor),
                    Badges(i == screen.Current)));
            }

            RefreshChoice(_monitorField);

            Vector2Int own = screen.Monitors[_pickedMonitor].Size;
            _sizes.Clear();
            _sizes.AddRange(screen.Sizes(_pickedMonitor));
            Vector2Int picked = ScreenRules.FullSize(_pickedScreen.Size, _sizes, own);
            bool full = _pickedMonitor == screen.Current && !screen.Choice.Windowed;
            Vector2Int now = ScreenRules.FullSize(screen.Choice.Size, _sizes, own);
            _sizeField.Choices.Clear();
            foreach (Vector2Int size in _sizes){
                Vector2Int value = size == own ? Vector2Int.zero : size;
                _sizeField.Choices.Add(new Choice($"{size.x} x {size.y}", size == picked, () => PickScreen(choice => {
                    choice.Size = value;
                    return choice;
                }), Badges(full && size == now, size == own)));
            }

            RefreshChoice(_sizeField);
            _sizeField.Block.parent.SetEnabled(!_pickedScreen.Windowed); // a window has the size it is dragged to
            bool other = _pickedScreen.Mode != screen.Choice.Mode || _pickedMonitor != screen.Current ||
                         !_pickedScreen.Windowed && _pickedScreen.Size != screen.Choice.Size;
            _screenApply.SetEnabled(!screen.Busy && other);
            ShowApplyLine(_screenLine, !screen.Busy && other);
            ShowQuestion(screen.Asking);
        }

        private static string[] Badges(bool now, bool native = false){
            return (native, now) switch{
                (true, true) => new[]{ Native, Now },
                (true, false) => new[]{ Native },
                (false, true) => new[]{ Now },
                _ => Array.Empty<string>()
            };
        }

        /// <summary>The monitor's name, with a number when the system has none or two have the same.</summary>
        private static string MonitorName(IReadOnlyList<MonitorInfo> monitors, int index){
            string name = monitors[index].Name;
            if (name.Length == 0) return $"Monitor {index + 1}";
            for (int i = 0; i < monitors.Count; i++)
                if (i != index && monitors[i].Name == name) return $"{index + 1}: {name}";
            return name;
        }

        private void ApplyScreen(){
            ScreenChoice choice = _pickedScreen;
            choice.Monitor = GameScreen.Switcher.Monitors[_pickedMonitor].Key;
            choice.WindowSize = GameScreen.Switcher.Choice.WindowSize;
            _screenPicked = false;
            GameScreen.Apply(choice);
            RefreshScreen();
            _modeField.Block.Focus(); // the button is gone
        }

        private void OnScreenChanged(){
            if (!GameScreen.Switcher.Choice.Equals(_shownScreen)) _screenPicked = false; // switched with the key, or gone back
            if (GameScreen.Switcher.Asking && !_menuOpen && !WorldFailure.Happened){
                // The menu was closed before the new picture came: the question stands over it
                if (_consoleOpen) SetConsole(false);
                SetMenu(true);
            }

            if (_menuOpen) RefreshScreen();
        }

        // ── Keep it? ─────────────────────────────────────────────────────────

        private void ShowQuestion(bool ask){
            bool shown = _ask.style.display == DisplayStyle.Flex;
            if (ask == shown) return;
            Show(_ask, ask);
            _askedSeconds = -1;
            if (!ask) _modeField.Block.Focus();
        }

        private void UpdateQuestion(){
            ScreenSwitcher screen = GameScreen.Switcher;
            if (!screen.Asking) return;
            // Whoever sees nothing and presses a key goes back. The button takes the focus once it is drawn.
            Focusable focused = Root.focusController?.focusedElement;
            if (focused != _askBack && focused != _askKeep) _askBack.Focus();
            if (screen.SecondsLeft == _askedSeconds) return;
            _askedSeconds = screen.SecondsLeft;
            _askBackText.text = $"Go back ({_askedSeconds})";
        }

        private void KeepScreen() => GameScreen.Switcher.Keep();
        private void LeaveScreen() => GameScreen.Switcher.GoBack();

        /// <summary>The two buttons are all there is while the question stands.</summary>
        private void StayInQuestion(NavigationMoveEvent evt){
            bool onKeep = _ask.focusController?.focusedElement == _askKeep;
            (onKeep ? _askBack : _askKeep).Focus();
            evt.StopImmediatePropagation();
            _ask.focusController?.IgnoreEvent(evt);
        }

        // ── The key for full screen ──────────────────────────────────────────

        private static bool AltHeld => Keyboard.current is{ } keys && keys.altKey.isPressed;

        /// <summary>Alt and Enter does the same as the key everywhere on Windows; Unity's own switch for it is off.</summary>
        private void HandleFullScreenKey(){
            Keyboard keys = Keyboard.current;
            bool altEnter = AltHeld && (keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame);
            if (altEnter || HudInput.PressedOutsideText(_fullScreen)) GameScreen.Toggle();
        }

        /// <summary>
        ///     The system may let go of the mouse, or hold it inside the old window, when the window changes: let go and catch
        ///     it again a frame later.
        /// </summary>
        private void CatchMouse(){
            _catchMouse = 2;
        }

        private void UpdateMouse(){
            if (_catchMouse == 0 || _cursorFree) return;
            _catchMouse--;
            Cursor.lockState = _catchMouse > 0 ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }
}
