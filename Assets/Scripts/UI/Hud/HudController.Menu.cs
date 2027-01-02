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
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     The Esc menu: a main page (the world's name, Continue, Settings, the way out to the main menu, the version) and the settings
    ///     (<see cref="SettingsPages" />). The game keeps running while it is open; the player's input is off, the cursor is
    ///     free and the panels and hotbar are hidden. The menu key goes one step back in the settings, and closes the menu from
    ///     its main page.
    /// </summary>
    public partial class HudController : ISettingsHost{
        private Texture2D _dimTexture;
        private Label _menuVersion;
        private VisualElement _menu, _menuMain;
        private Button _menuContinue, _menuSettingsButton, _menuLeave;
        private SettingsPages _settings;
        private MenuFocus _focus;
        private bool _menuOpen;

        private void BindMenu(){
            _menu = Root.Q("menu");
            _menuMain = Root.Q("menu-main");
            _menuVersion = Root.Q<Label>("menu-version");
            _menuVersion.text = Application.version; // the release build writes it, everything else says "dev"
            _menuContinue = Root.Q<Button>("menu-continue");
            _menuSettingsButton = Root.Q<Button>("menu-settings");
            _menuLeave = Root.Q<Button>("menu-leave");

            BuildLogo(Root.Q("menu-logo"));
            _dimTexture = DimGradient();
            Root.Q("menu-dim").style.backgroundImage = _dimTexture;
            AddGlyph(Root, "menu-continue-icon", GlyphKind.Play, Ink);
            AddGlyph(Root, "menu-settings-icon", GlyphKind.Gear, Paper);
            AddGlyph(Root, "menu-leave-icon", GlyphKind.Exit, ExitRed);

            _focus = new MenuFocus(_menu, null, Home);
            _settings = new SettingsPages(_menu, Root, GetComponent<UIDocument>().panelSettings, this);
            GameScreen.Settled += CatchMouse;

            // Without Unity's button look: the blocks style themselves, hover and press included.
            _menu.Query<Button>().ForEach(button => PlainButton(button));

            _menuContinue.clicked += CloseMenu;
            _menuSettingsButton.clicked += OpenSettingsPage;
            _menuLeave.clicked += LeaveToMenu;
            _menuMain.RegisterCallback<NavigationMoveEvent>(MenuFocus.WalkLine, TrickleDown.TrickleDown);
            _menu.style.display = DisplayStyle.None;
        }

        private void UnbindMenu(){
            if (_menu == null) return;
            if (_menuOpen) SetMenu(false);
            _menuMain.UnregisterCallback<NavigationMoveEvent>(MenuFocus.WalkLine, TrickleDown.TrickleDown);
            _settings.Dispose();
            GameScreen.Settled -= CatchMouse;
            _menuContinue.clicked -= CloseMenu;
            _menuSettingsButton.clicked -= OpenSettingsPage;
            _menuLeave.clicked -= LeaveToMenu;
            if (_dimTexture) Object.Destroy(_dimTexture);
        }

        // ── Open, close, pages ───────────────────────────────────────────────

        /// <summary>Opens the menu on its main page, or closes it.</summary>
        public void SetMenu(bool open){
            if (_menu == null) return;
            if (open && _invOpen) SetInventory(false);
            if (!open){
                _settings.Leave();
                _closedFrame = Time.frameCount;
            }

            _menuOpen = open;
            GameScreen.Switcher.Shown = open;
            _menu.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
            SetPlayerInput(!open);
            UpdateLayers();
            if (open) OpenMainPage(_menuContinue);
            else _focus.Release();
        }

        /// <summary>Where the focus goes when nothing has it; the question about a failed save looks after itself.</summary>
        private VisualElement Home() => QuitAsked ? null : _settings.IsOpen ? _settings.Home : _menuContinue;


        /// <summary>The menu key: closes an open list, else back from the overview or the settings, else open or close the menu.</summary>
        private void MenuBack(){
            if (_settings.BackFromWindow()) return;
            if (QuitAsked) WorldSaver.Instance.KeepPlaying();
            else if (!_menuOpen || !_settings.Back()) SetMenu(!_menuOpen);
        }

        bool ISettingsHost.Shown => _menuOpen;
        MenuFocus ISettingsHost.Focus => _focus;

        /// <summary>The menu was closed before the new picture came: the question stands over it.</summary>
        void ISettingsHost.ShowForQuestion(){
            if (WorldFailure.Happened) return;
            if (_consoleOpen) SetConsole(false);
            SetMenu(true);
        }

        void ISettingsHost.SettingsClosed(){
            OpenMainPage(_menuSettingsButton);
        }

        /// <summary>The keys that stand outside the menu: on the hotbar.</summary>
        void ISettingsHost.KeysRenamed(){
            RefreshSlotKeys();
        }

        private void CloseMenu(){
            SetMenu(false);
        }

        private void OpenMainPage(Button start){
            _settings.Close();
            Root.Q<Label>("menu-world").text = WorldSession.Current?.Name ?? "";
            Show(_menuMain, true);
            Show(_menuVersion, true);
            _focus.Want(start);
        }

        private void OpenSettingsPage(){
            Show(_menuMain, false);
            Show(_menuVersion, false);
            _settings.Open();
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
