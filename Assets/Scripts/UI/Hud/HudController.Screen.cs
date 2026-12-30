using System;
using System.Collections.Generic;
using Engine.Scripts.Screens;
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

        private readonly List<(WindowMode Mode, Button Tile)> _modeTiles = new();
        private readonly List<Button> _hudSizeTiles = new();
        private readonly List<Vector2Int> _sizes = new();
        private VisualElement _monitorLine, _monitorRow, _sizeRow, _ask;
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
            _monitorRow = Root.Q("menu-monitor");
            _sizeRow = Root.Q("menu-resolution");
            _screenApply = Root.Q<Button>("menu-screen-apply");
            _ask = Root.Q("screen-ask");
            _askKeep = Root.Q<Button>("screen-keep");
            _askBack = Root.Q<Button>("screen-back");
            _askBackText = Root.Q<Label>("screen-back-text");
            AddGlyph("menu-screen-apply-icon", GlyphKind.Check, ApplyInk);
            AddGlyph("screen-keep-icon", GlyphKind.Check, ApplyInk);

            _modeTiles.Clear();
            VisualElement modes = Root.Q("menu-window-mode");
            modes.Clear();
            foreach (WindowMode mode in new[]{ WindowMode.Borderless, WindowMode.Exclusive, WindowMode.Window }){
                if (mode == WindowMode.Exclusive && !GameScreen.Switcher.HasExclusive) continue;
                Button tile = SmallTile(mode.ToString(), () => PickScreen(choice => {
                    choice.Mode = mode;
                    return choice;
                }));
                modes.Add(tile);
                _modeTiles.Add((mode, tile));
            }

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

        /// <summary>Lights what is picked; the monitors and sizes are listed anew, because both can change at any time.</summary>
        private void RefreshScreen(){
            ScreenSwitcher screen = GameScreen.Switcher;
            if (!_screenPicked) _pickedScreen = screen.Choice;
            _shownScreen = screen.Choice;
            _pickedMonitor = screen.MonitorOf(_pickedScreen);
            foreach ((WindowMode mode, Button tile) in _modeTiles) tile.EnableInClassList("t--on", mode == _pickedScreen.Mode);

            Show(_monitorLine, screen.Monitors.Count > 1);
            _monitorRow.Clear();
            for (int i = 0; i < screen.Monitors.Count; i++){
                int monitor = i;
                string text = MonitorName(screen.Monitors, i);
                AddChoice(_monitorRow, text, i == _pickedMonitor, i == screen.Current ? "NOW" : null, () => PickMonitor(monitor));
            }

            Vector2Int own = screen.Monitors[_pickedMonitor].Size;
            _sizes.Clear();
            _sizes.AddRange(screen.Sizes(_pickedMonitor));
            Vector2Int picked = ScreenRules.FullSize(_pickedScreen.Size, _sizes, own);
            _sizeRow.Clear();
            foreach (Vector2Int size in _sizes){
                Vector2Int value = size == own ? Vector2Int.zero : size;
                AddChoice(_sizeRow, $"{size.x} x {size.y}", size == picked, size == own ? "NATIVE" : null, () => PickScreen(choice => {
                    choice.Size = value;
                    return choice;
                }));
            }

            _sizeRow.SetEnabled(!_pickedScreen.Windowed); // a window has the size it is dragged to
            _screenApply.SetEnabled(!screen.Busy && (_pickedScreen.Mode != screen.Choice.Mode || _pickedMonitor != screen.Current ||
                                                     !_pickedScreen.Windowed && _pickedScreen.Size != screen.Choice.Size));
            ShowQuestion(screen.Asking);
        }

        /// <summary>The monitor's name, with a number when the system has none or two have the same.</summary>
        private static string MonitorName(IReadOnlyList<MonitorInfo> monitors, int index){
            string name = monitors[index].Name;
            if (name.Length == 0) return $"Monitor {index + 1}";
            for (int i = 0; i < monitors.Count; i++)
                if (i != index && monitors[i].Name == name) return $"{index + 1}: {name}";
            return name;
        }

        private static void AddChoice(VisualElement row, string text, bool on, string badge, Action clicked){
            Button tile = SmallTile(text, clicked);
            tile.EnableInClassList("t--on", on);
            VisualElement place = new(){ pickingMode = PickingMode.Ignore }; // a button with a child is not as wide as its text
            place.Add(tile);
            if (badge != null) place.Add(Text(badge, "badge"));
            row.Add(place);
        }

        private void ApplyScreen(){
            ScreenChoice choice = _pickedScreen;
            choice.Monitor = GameScreen.Switcher.Monitors[_pickedMonitor].Key;
            choice.WindowSize = GameScreen.Switcher.Choice.WindowSize;
            _screenPicked = false;
            GameScreen.Apply(choice);
            RefreshScreen();
        }

        private void OnScreenChanged(){
            if (!GameScreen.Switcher.Choice.Equals(_shownScreen)) _screenPicked = false; // switched with the key, or gone back
            if (_menuOpen) RefreshScreen();
        }

        // ── Keep it? ─────────────────────────────────────────────────────────

        private void ShowQuestion(bool ask){
            bool shown = _ask.style.display == DisplayStyle.Flex;
            if (ask == shown) return;
            Show(_ask, ask);
            _askedSeconds = -1;
            // Whoever sees nothing and presses a key goes back
            if (ask) _askBack.schedule.Execute(() => _askBack.Focus());
        }

        private void UpdateQuestion(){
            ScreenSwitcher screen = GameScreen.Switcher;
            if (!screen.Asking || screen.SecondsLeft == _askedSeconds) return;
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
