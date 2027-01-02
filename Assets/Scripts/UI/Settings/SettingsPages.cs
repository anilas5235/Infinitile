using System;
using System.Collections.Generic;
using Engine.Scripts.Render;
using Engine.Scripts.Screens;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using UnityEngine;
using UnityEngine.UIElements;
using static System.FormattableString;
using static UI.MenuParts;

namespace UI{
    /// <summary>What the settings need from the menu they are in.</summary>
    internal interface ISettingsHost{
        /// <summary>The menu with the settings is open, on whatever page.</summary>
        bool Shown{ get; }

        /// <summary>Opens the menu: the question whether to keep the picture stands over it.</summary>
        void ShowForQuestion();

        /// <summary>The player went back out of the settings.</summary>
        void SettingsClosed();

        /// <summary>Keys may have other names, or other actions.</summary>
        void KeysRenamed();

        /// <summary>What the keyboard and the gamepad are on in the menu.</summary>
        MenuFocus Focus{ get; }
    }

    /// <summary>
    ///     The settings, as the Esc menu and the title show them (AD-470): the pages Graphics (draw distance with Apply and the
    ///     GPU store it needs; the screen, see SettingsPages.Screen.cs; VSync, frame rate, textures, anti-aliasing and wind,
    ///     applied at once) and Controls (SettingsPages.Controls.cs). The host calls <see cref="Tick" /> every frame, also while
    ///     the settings are closed, and asks <see cref="Picking" /> before it looks at a key.
    /// </summary>
    internal sealed partial class SettingsPages : IDisposable{
        private readonly List<int> _drawChoices = new();
        private readonly List<Button> _textureTiles = new();
        private readonly List<Button> _aaTiles = new();
        private readonly List<(Button Arrow, Func<bool> Changed)> _resets = new();
        private readonly VisualElement _menuWarn, _drawLine, _textureTileRow, _aaTileRow;
        private readonly ChoiceField _drawField, _rateField;
        private readonly Button _menuApply, _menuVSync, _menuWind;
        private readonly Label _menuStoreEstimate;
        private int _pickedDraw;
        private string _drawError; // why the last change of the draw distance failed, until something is picked
        private readonly VisualElement _root, _menu, _menuSettings;
        private readonly ISettingsHost _host;
        private readonly Button _settingsBack;

        /// <param name="menu">The element over the whole screen that the settings are in, with their windows.</param>
        /// <param name="root">What everything of the document is in; gets the class for the size of the HUD.</param>
        internal SettingsPages(VisualElement menu, VisualElement root, PanelSettings panel, ISettingsHost host){
            _menu = menu;
            _root = root;
            _panelSettings = panel;
            _host = host;
            _menuSettings = _root.Q("menu-settings-page");
            _settingsBack = _root.Q<Button>("settings-back");
            _menuApply = _root.Q<Button>("menu-apply");
            _menuVSync = _root.Q<Button>("menu-vsync");
            _menuWind = _root.Q<Button>("menu-wind");
            _menuStoreEstimate = _root.Q<Label>("menu-store-estimate");
            _menuWarn = _root.Q("menu-warn");
            _drawLine = _root.Q("menu-draw-line");
            _textureTileRow = _root.Q("menu-texture-filter");
            _aaTileRow = _root.Q("menu-anti-aliasing");
            AddGlyph(_root, "settings-back-icon", GlyphKind.Back, Paper);
            AddGlyph(_root, "menu-apply-icon", GlyphKind.Check, ApplyInk);
            AddGlyph(_root, "menu-warn-icon", GlyphKind.Warning, Accent);

            BindChoices();
            _resets.Clear();
            _drawField = AddChoiceField("menu-draw-distance");
            _rateField = AddChoiceField("menu-frame-rate");
            BuildVideoTiles();
            AddReset("menu-draw-distance", () => _pickedDraw != GameSettings.DefaultDrawDistance,
                () => PickDrawDistance(GameSettings.DefaultDrawDistance));
            AddReset("menu-frame-rate", () => !GameSettings.VSync && GameSettings.FrameRate != GameSettings.DefaultFrameRate,
                () => PickFrameRate(GameSettings.DefaultFrameRate));
            AddReset("menu-texture-filter", () => GameSettings.CurrentTextureMode is{ } mode && mode != GameSettings.DefaultTextureMode,
                () => PickTextureMode(GameSettings.DefaultTextureMode));
            AddReset("menu-anti-aliasing", () => GameSettings.CurrentAntiAliasing(Camera.main) != GameSettings.DefaultAntiAliasing,
                () => PickAntiAliasing(GameSettings.DefaultAntiAliasing));
            BindScreen();
            BindControls();
            BindWays();

            _settingsBack.clicked += GoBack;
            _menuApply.clicked += ApplyMenuDrawDistance;
            _menuVSync.clicked += ToggleVSync;
            _menuWind.clicked += ToggleWind;
        }

        public void Dispose(){
            UnbindChoices();
            UnbindScreen();
            UnbindControls();
            UnbindWays();
            _settingsBack.clicked -= GoBack;
            _menuApply.clicked -= ApplyMenuDrawDistance;
            _menuVSync.clicked -= ToggleVSync;
            _menuWind.clicked -= ToggleWind;
        }

        // ── Open, close ──────────────────────────────────────────────────────

        internal bool IsOpen{ get; private set; }

        /// <summary>Shows the settings on the Graphics page.</summary>
        internal void Open(){
            IsOpen = true;
            Show(_menuSettings, true);
            ForgetWays();
            OpenGraphics();
            _host.Focus.Want(_pageGraphics);
        }

        internal void Close(){
            IsOpen = false;
            Leave();
            HideOverview();
            Show(_menuSettings, false);
        }

        /// <summary>The menu goes out of sight: an open list and the picking of a key end, and the values are written.</summary>
        internal void Leave(){
            CloseChoices();
            LeaveControls();
        }

        /// <summary>
        ///     The menu key, first part: closes what lies over the menu, an open list or the question about the picture. False
        ///     when nothing does.
        /// </summary>
        internal bool BackFromWindow(){
            if (_choiceCancelled == Time.frameCount) return true;
            if (_openChoice != null) CloseChoices();
            else if (GameScreen.Switcher.Asking) LeaveScreen();
            else return false;
            return true;
        }

        /// <summary>
        ///     The menu key, second part: back from the overview, with keys from inside a page to the line of pages, or out of
        ///     the settings. False when they are not open.
        /// </summary>
        internal bool Back(){
            if (_overviewOpen) CloseOverview();
            else if (!IsOpen) return false;
            else if (!_host.Focus.Keys || !LeavePage()) GoBack();
            return true;
        }

        private void GoBack(){
            Close();
            _host.SettingsClosed();
        }

        /// <summary>Once a frame, after <see cref="Picking" />.</summary>
        internal void Tick(){
            UpdateQuestion();
            UpdateChoices();
        }

        /// <summary>
        ///     The arrow of a row of the Graphics page, left of its control. It does what picking the shipped value by hand
        ///     does; its room stays when it is not there.
        /// </summary>
        private void AddReset(string place, Func<bool> changed, Action reset){
            VisualElement control = _root.Q(place);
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

        /// <summary>
        ///     Shows the current choices: the draw distance, VSync and the saved frame cap. Without a world only draw distances
        ///     the graphics card holds are there, as a pick counts at once and nothing would say that it does not work.
        /// </summary>
        private void RefreshSettings(){
            bool world = VoxelWorld.Instance;
            int current = GameSettings.CurrentDrawDistance;
            _drawChoices.Clear();
            foreach (int distance in GameSettings.DrawDistances)
                if (world || VoxelWorld.CanDrawAt(distance)) _drawChoices.Add(distance);
            foreach (int other in new[]{ current, GameSettings.DefaultDrawDistance })
                if (other > 0 && !_drawChoices.Contains(other)) _drawChoices.Add(other);
            _drawChoices.Sort();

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
            if (!VoxelWorld.Instance) GameSettings.ChangeNextDrawDistance(distance); // no world to build again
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
        internal void RefreshStoreEstimate(){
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

            float now = HudController.Mb(renderer.GpuMemory.IntervalStoreBytes);
            _menuStoreEstimate.text = _pickedDraw == world.DrawDistance
                ? Invariant($"GPU interval store {now:F0} MB")
                : Invariant($"GPU interval store {now:F0} to {HudController.Mb(VoxelWorldRenderer.IntervalStoreBytesAt(_pickedDraw)):F0} MB");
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
    }
}
