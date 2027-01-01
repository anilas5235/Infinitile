using System;
using System.Collections.Generic;
using Engine.Scripts.Render;
using Engine.Scripts.Screens;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Saves;
using UnityEngine;
using UnityEngine.UIElements;
using static System.FormattableString;
using Object = UnityEngine.Object;

namespace UI{
    /// <summary>
    ///     The Esc menu: a main page (Continue, Settings, Quit, the version in the corner) and the settings with two pages,
    ///     Graphics (draw distance with Apply and the GPU store it needs; the screen, see HudController.Screen.cs; VSync, frame
    ///     rate, textures, anti-aliasing and wind, applied at once) and Controls (HudController.Controls.cs). The game keeps
    ///     running while it is open; the player's input is off, the cursor is free and the panels and hotbar are hidden. The menu key goes back from the controls overview to the
    ///     Controls page and from the settings to the main page, and closes the menu from there.
    /// </summary>
    public partial class HudController{
        private static readonly Color Ink = new Color32(42, 26, 0, 255);
        private static readonly Color Paper = new Color32(244, 241, 234, 255);
        private static readonly Color ExitRed = new Color32(255, 138, 122, 255);
        private static readonly Color ApplyInk = new Color32(23, 58, 16, 255);
        private static readonly Color Accent = new Color32(242, 179, 61, 255);

        /// <summary>The name on tilted tiles in the world's colours: letter, face, bottom edge, text, tilt, lift.</summary>
        private static readonly (char Letter, Color32 Face, Color32 Edge, Color32 Text, float Tilt, float Lift)[] Logo = {
            ('I', new Color32(108, 195, 90, 255), new Color32(62, 127, 51, 255), new Color32(23, 58, 16, 255), -4f, 0f),
            ('N', new Color32(226, 210, 156, 255), new Color32(168, 149, 94, 255), new Color32(74, 61, 23, 255), 3f, -6f),
            ('F', new Color32(158, 162, 168, 255), new Color32(95, 98, 104, 255), new Color32(36, 39, 44, 255), -2f, 0f),
            ('I', new Color32(93, 147, 208, 255), new Color32(35, 74, 120, 255), new Color32(14, 36, 64, 255), 5f, -10f),
            ('N', new Color32(238, 242, 245, 255), new Color32(174, 184, 194, 255), new Color32(58, 69, 82, 255), -3f, 0f),
            ('I', new Color32(160, 124, 78, 255), new Color32(94, 68, 41, 255), new Color32(42, 28, 12, 255), 2f, -4f),
            ('T', new Color32(242, 179, 61, 255), new Color32(185, 127, 22, 255), new Color32(42, 26, 0, 255), -5f, -12f),
            ('I', new Color32(108, 195, 90, 255), new Color32(62, 127, 51, 255), new Color32(23, 58, 16, 255), 4f, 0f),
            ('L', new Color32(158, 162, 168, 255), new Color32(95, 98, 104, 255), new Color32(36, 39, 44, 255), -2f, -6f),
            ('E', new Color32(226, 210, 156, 255), new Color32(168, 149, 94, 255), new Color32(74, 61, 23, 255), 3f, 0f)
        };

        private readonly List<int> _drawChoices = new();
        private readonly List<Button> _textureTiles = new();
        private readonly List<Button> _aaTiles = new();
        private Texture2D _dimTexture;
        private Label _menuVersion;
        private VisualElement _menu, _menuMain, _menuSettings, _menuWarn, _drawLine, _textureTileRow, _aaTileRow;
        private readonly List<(Button Arrow, Func<bool> Changed)> _resets = new();
        private ChoiceField _drawField, _rateField;
        private Button _menuApply, _menuContinue, _menuSettingsButton, _menuQuit, _menuVSync, _menuWind, _settingsBack;
        private Label _menuStoreEstimate;
        private bool _menuOpen, _settingsPageOpen;
        private int _pickedDraw;
        private string _drawError; // why the last change of the draw distance failed, until something is picked

        private void BindMenu(){
            _menu = Root.Q("menu");
            _menuMain = Root.Q("menu-main");
            _menuSettings = Root.Q("menu-settings-page");
            _menuVersion = Root.Q<Label>("menu-version");
            _menuVersion.text = Application.version; // the release build writes it, everything else says "dev"
            _menuContinue = Root.Q<Button>("menu-continue");
            _menuSettingsButton = Root.Q<Button>("menu-settings");
            _menuQuit = Root.Q<Button>("menu-quit");
            _settingsBack = Root.Q<Button>("settings-back");
            _menuApply = Root.Q<Button>("menu-apply");
            _menuVSync = Root.Q<Button>("menu-vsync");
            _menuWind = Root.Q<Button>("menu-wind");
            _menuStoreEstimate = Root.Q<Label>("menu-store-estimate");
            _menuWarn = Root.Q("menu-warn");
            _drawLine = Root.Q("menu-draw-line");
            _textureTileRow = Root.Q("menu-texture-filter");
            _aaTileRow = Root.Q("menu-anti-aliasing");

            BuildLogo(Root.Q("menu-logo"));
            _dimTexture = DimGradient();
            Root.Q("menu-dim").style.backgroundImage = _dimTexture;
            AddGlyph("menu-continue-icon", GlyphKind.Play, Ink);
            AddGlyph("menu-settings-icon", GlyphKind.Gear, Paper);
            AddGlyph("menu-quit-icon", GlyphKind.Exit, ExitRed);
            AddGlyph("settings-back-icon", GlyphKind.Back, Paper);
            AddGlyph("menu-apply-icon", GlyphKind.Check, ApplyInk);
            AddGlyph("menu-warn-icon", GlyphKind.Warning, Accent);

            BindChoices();
            _resets.Clear();
            _drawField = AddChoiceField("menu-draw-distance");
            _rateField = AddChoiceField("menu-frame-rate");
            BuildVideoTiles();
            AddReset("menu-draw-distance", () => VoxelWorld.Instance && _pickedDraw != VoxelWorld.Instance.ShippedDrawDistance,
                () => PickDrawDistance(VoxelWorld.Instance.ShippedDrawDistance));
            AddReset("menu-frame-rate", () => !GameSettings.VSync && GameSettings.FrameRate != GameSettings.DefaultFrameRate,
                () => PickFrameRate(GameSettings.DefaultFrameRate));
            AddReset("menu-texture-filter", () => GameSettings.CurrentTextureMode is{ } mode && mode != GameSettings.DefaultTextureMode,
                () => PickTextureMode(GameSettings.DefaultTextureMode));
            AddReset("menu-anti-aliasing", () => GameSettings.CurrentAntiAliasing(Camera.main) != GameSettings.DefaultAntiAliasing,
                () => PickAntiAliasing(GameSettings.DefaultAntiAliasing));
            BindScreen();
            BindControls();

            // Without Unity's button look: the blocks style themselves, hover and press included.
            _menu.Query<Button>().ForEach(button => PlainButton(button));

            _menuContinue.clicked += CloseMenu;
            _menuSettingsButton.clicked += OpenSettingsPage;
            _menuQuit.clicked += Quit;
            _settingsBack.clicked += OpenMainPage;
            _menuApply.clicked += ApplyMenuDrawDistance;
            _menuVSync.clicked += ToggleVSync;
            _menuWind.clicked += ToggleWind;
            _menu.style.display = DisplayStyle.None;
        }

        private void UnbindMenu(){
            if (_menu == null) return;
            if (_menuOpen) SetMenu(false);
            UnbindChoices();
            UnbindScreen();
            UnbindControls();
            _menuContinue.clicked -= CloseMenu;
            _menuSettingsButton.clicked -= OpenSettingsPage;
            _menuQuit.clicked -= Quit;
            _settingsBack.clicked -= OpenMainPage;
            _menuApply.clicked -= ApplyMenuDrawDistance;
            _menuVSync.clicked -= ToggleVSync;
            _menuWind.clicked -= ToggleWind;
            if (_dimTexture) Object.Destroy(_dimTexture);
        }

        private void BuildLogo(VisualElement logo){
            logo.Clear();
            foreach (var tile in Logo){
                VisualElement face = new(){ pickingMode = PickingMode.Ignore };
                face.AddToClassList("logo__tile");
                face.style.backgroundColor = (Color)tile.Face;
                face.style.borderBottomColor = (Color)tile.Edge;
                face.style.rotate = new Rotate(new Angle(tile.Tilt, AngleUnit.Degree));
                face.style.translate = new Translate(0, tile.Lift);
                Label letter = new(tile.Letter.ToString()){ pickingMode = PickingMode.Ignore };
                letter.AddToClassList("logo__letter");
                letter.style.color = (Color)tile.Text;
                face.Add(letter);
                logo.Add(face);
            }
        }

        /// <summary>Dark on the left, where the menu sits, fading towards the right of the screen.</summary>
        private static Texture2D DimGradient(){
            const int width = 64;
            Texture2D texture = new(width, 1, TextureFormat.RGBA32, false){
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave
            };
            Color32[] pixels = new Color32[width];
            for (int x = 0; x < width; x++){
                float t = x / (width - 1f);
                pixels[x] = new Color32(8, 10, 14, (byte)(255 * Mathf.Lerp(0.78f, 0.22f, t)));
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private void AddGlyph(string well, GlyphKind kind, Color color){
            VisualElement element = Root.Q(well);
            element.Clear();
            element.Add(new HudGlyph(kind, color));
        }

        private static Button Tile(string text, Action clicked){
            Button tile = PlainButton(new Button(clicked){ text = text });
            tile.AddToClassList("t");
            return tile;
        }

        // ── Open, close, pages ───────────────────────────────────────────────

        /// <summary>Opens the menu on its main page, or closes it.</summary>
        public void SetMenu(bool open){
            if (_menu == null) return;
            if (open && _invOpen) SetInventory(false);
            if (!open){
                CloseChoices();
                LeaveControls();
                _closedFrame = Time.frameCount;
            }

            _menuOpen = open;
            GameScreen.Switcher.Shown = open;
            _menu.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
            SetPlayerInput(!open);
            UpdateLayers();
            if (open) OpenMainPage();
            else _menu.Blur();
        }

        /// <summary>The menu key: closes an open list, else back from the overview or the settings, else open or close the menu.</summary>
        private void MenuBack(){
            if (_choiceCancelled == Time.frameCount) return;
            if (_openChoice != null) CloseChoices();
            else if (GameScreen.Switcher.Asking) LeaveScreen();
            else if (QuitAsked) KeepPlaying();
            else if (_menuOpen && _overviewOpen) CloseOverview();
            else if (_menuOpen && _settingsPageOpen) OpenMainPage();
            else SetMenu(!_menuOpen);
        }

        private void CloseMenu(){
            SetMenu(false);
        }

        private void OpenMainPage(){
            _settingsPageOpen = false;
            CloseChoices();
            LeaveControls();
            HideOverview();
            Show(_menuMain, true);
            Show(_menuVersion, true);
            Show(_menuSettings, false);
        }

        private void OpenSettingsPage(){
            _settingsPageOpen = true;
            Show(_menuMain, false);
            Show(_menuVersion, false);
            Show(_menuSettings, true);
            OpenGraphics();
        }

        // ── Settings page ────────────────────────────────────────────────────

        /// <summary>
        ///     The arrow of a row of the Graphics page, left of its control. It does what picking the shipped value by hand
        ///     does; its room stays when it is not there.
        /// </summary>
        private void AddReset(string place, Func<bool> changed, Action reset){
            VisualElement control = Root.Q(place);
            VisualElement row = control.parent;
            row.Q(className: "kr__reset")?.RemoveFromHierarchy();
            Button arrow = ResetButton(reset, () => control.Q(className: "t--on") ?? control[0]);
            arrow.EnableInClassList("kr__reset--tiles", control[0].ClassListContains("t--small"));
            row.Insert(1, arrow); // after the name
            _resets.Add((arrow, changed));
        }

        /// <summary>An arrow is there only while its setting differs from the shipped value.</summary>
        private void RefreshResets(){
            foreach ((Button arrow, Func<bool> changed) in _resets) arrow.EnableInClassList("kr__reset--on", changed());
        }

        /// <summary>Shows the current choices: the world's draw distance, VSync and the saved frame cap.</summary>
        private void RefreshSettings(){
            VoxelWorld world = VoxelWorld.Instance;
            int current = world ? world.DrawDistance : 0;
            _drawChoices.Clear();
            _drawChoices.AddRange(GameSettings.DrawDistances);
            foreach (int other in new[]{ current, world ? world.ShippedDrawDistance : 0 })
                if (other > 0 && !_drawChoices.Contains(other)) _drawChoices.Add(other);
            _drawChoices.Sort();

            _drawField.Block.parent.SetEnabled(world);
            _pickedDraw = current;
            _drawError = null;
            RefreshDrawField();
            RefreshDisplaySettings();
            RefreshVideoSettings();
            _screenPicked = false;
            RefreshScreen();
            RefreshView();
        }

        private void PickDrawDistance(int distance){
            _pickedDraw = distance;
            _drawError = null;
            RefreshDrawField();
        }

        private void RefreshDrawField(){
            VoxelWorld world = VoxelWorld.Instance;
            _drawField.Choices.Clear();
            foreach (int distance in _drawChoices)
                _drawField.Choices.Add(new Choice($"{distance}", distance == _pickedDraw, () => PickDrawDistance(distance),
                    Badges(world && distance == world.DrawDistance)));
            RefreshChoice(_drawField);
            _menuApply.SetEnabled(world && _pickedDraw > 0 && _pickedDraw != world.DrawDistance && VoxelWorld.CanDrawAt(_pickedDraw));
            RefreshStoreEstimate();
            RefreshResets();
        }

        /// <summary>
        ///     The GPU interval store now and at the picked draw distance, from the store's own sizing; or that the graphics
        ///     card cannot hold the picked one, or that the last change failed.
        /// </summary>
        private void RefreshStoreEstimate(){
            if (_menuStoreEstimate == null) return;
            VoxelWorld world = VoxelWorld.Instance;
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            if (!world || !renderer || _pickedDraw <= 0){
                _menuStoreEstimate.text = "";
                ShowApplyLine(_drawLine, false);
                return;
            }

            string refused = _drawError ?? (VoxelWorld.CanDrawAt(_pickedDraw)
                ? null
                : $"Your graphics card does not have enough memory for draw distance {_pickedDraw}.");
            _menuStoreEstimate.EnableInClassList("estimate--refused", refused != null);
            Show(_menuWarn, refused == null);
            ShowApplyLine(_drawLine, refused != null || _pickedDraw != world.DrawDistance);
            if (refused != null){
                _menuStoreEstimate.text = refused;
                return;
            }

            float now = Mb(renderer.GpuMemory.IntervalStoreBytes);
            _menuStoreEstimate.text = _pickedDraw == world.DrawDistance
                ? Invariant($"GPU interval store {now:F0} MB")
                : Invariant($"GPU interval store {now:F0} to {Mb(VoxelWorldRenderer.IntervalStoreBytesAt(_pickedDraw)):F0} MB");
        }

        /// <summary>
        ///     Builds the world again at the picked draw distance around the player, who is frozen in place until the
        ///     ground under them is built again (the player listens to the world for that). The choice is saved for the next
        ///     start once the world has it; when it failed, the menu says so.
        /// </summary>
        private void ApplyMenuDrawDistance(){
            VoxelWorld world = VoxelWorld.Instance;
            int picked = _pickedDraw;
            if (!world || picked <= 0 || picked == world.DrawDistance) return;
            bool changed = world.ChangeDrawDistance(picked);
            if (changed) GameSettings.DrawDistance = picked;
            RefreshSettings();
            if (!changed){
                _drawError = $"Draw distance {picked} did not work. It is {world.DrawDistance} again.";
                RefreshStoreEstimate();
            }

            _drawField.Block.Focus(); // the button is gone
            _nextRefresh = 0f;
        }

        private void ToggleVSync(){
            GameSettings.VSync = !GameSettings.VSync;
            GameSettings.ApplyFrameCap();
            RefreshDisplaySettings();
        }

        private void PickFrameRate(int rate){
            if (GameSettings.VSync) return;
            GameSettings.FrameRate = rate;
            GameSettings.ApplyFrameCap();
            RefreshDisplaySettings();
        }

        /// <summary>VSync switch first; the frame rate is off while VSync caps the frames.</summary>
        private void RefreshDisplaySettings(){
            bool vSync = GameSettings.VSync;
            _menuVSync.EnableInClassList("switch--on", vSync);
            int saved = Array.IndexOf(GameSettings.FrameRates, GameSettings.FrameRate) < 0
                ? GameSettings.FrameRates[^1]
                : GameSettings.FrameRate;
            _rateField.Choices.Clear();
            foreach (int rate in GameSettings.FrameRates)
                _rateField.Choices.Add(new Choice(rate > 0 ? $"{rate}" : "Uncapped", rate == saved, () => PickFrameRate(rate)));
            RefreshChoice(_rateField);
            _rateField.Block.parent.SetEnabled(!vSync);
            RefreshResets();
        }

        // ── Video ────────────────────────────────────────────────────────────

        private void BuildVideoTiles(){
            _textureTileRow.Clear();
            _aaTileRow.Clear();
            _textureTiles.Clear();
            _aaTiles.Clear();

            foreach ((string label, VoxelTextureFilterMode mode) in GameSettings.TextureModes){
                Button tile = SmallTile(label, () => PickTextureMode(mode));
                _textureTileRow.Add(tile);
                _textureTiles.Add(tile);
            }

            foreach ((string label, GameSettings.AntiAliasing mode) in GameSettings.AntiAliasingModes){
                Button tile = SmallTile(label, () => PickAntiAliasing(mode));
                _aaTileRow.Add(tile);
                _aaTiles.Add(tile);
            }
        }

        private void PickTextureMode(VoxelTextureFilterMode mode){
            if (GameSettings.CurrentTextureMode == null) return;
            GameSettings.ChangeTextureMode(mode);
            RefreshVideoSettings();
        }

        private void PickAntiAliasing(GameSettings.AntiAliasing mode){
            GameSettings.ChangeAntiAliasing(Camera.main, mode);
            RefreshVideoSettings();
        }

        private void ToggleWind(){
            GameSettings.ChangeWind(!VoxelWind.On);
            RefreshVideoSettings();
        }

        /// <summary>
        ///     Lights the texture mode, the anti-aliasing and the wind the game draws with now; the texture tiles are off until
        ///     the world has loaded.
        /// </summary>
        private void RefreshVideoSettings(){
            VoxelTextureFilterMode? mode = GameSettings.CurrentTextureMode;
            for (int i = 0; i < _textureTiles.Count; i++)
                _textureTiles[i].EnableInClassList("t--on", GameSettings.TextureModes[i].Mode == mode);
            _textureTileRow.SetEnabled(mode.HasValue);

            GameSettings.AntiAliasing aa = GameSettings.CurrentAntiAliasing(Camera.main);
            for (int i = 0; i < _aaTiles.Count; i++)
                _aaTiles[i].EnableInClassList("t--on", GameSettings.AntiAliasingModes[i].Mode == aa);

            _menuWind.EnableInClassList("switch--on", VoxelWind.On);
            RefreshResets();
        }

        /// <summary>Leaves Play mode in the Editor, once the world is saved; quits the player otherwise, which asks the saver itself.</summary>
        private static void Quit(){
#if UNITY_EDITOR
            if (!WorldSaver.Instance || WorldSaver.Instance.MayQuit()) UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
