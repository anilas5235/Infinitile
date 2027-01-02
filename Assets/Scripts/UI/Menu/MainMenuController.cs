using Engine.Scripts.Render;
using Engine.Scripts.Screens;
using Engine.Scripts.Settings;
using Engine.Scripts.World;
using Saves;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using static UI.MenuParts;
using Cursor = UnityEngine.Cursor;

namespace UI{
    /// <summary>
    ///     What the game starts with (MainMenu.uxml): the title with Continue, Worlds, Settings and Quit, the saved worlds
    ///     (MainMenuController.Worlds.cs) with their small windows (MainMenuController.Windows.cs), and the settings of the Esc
    ///     menu (<see cref="SettingsPages" />). There is no world behind it. The menu key goes one step back; on the title it
    ///     does nothing.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed partial class MainMenuController : MonoBehaviour, ISettingsHost{
        [Tooltip("Font of the menu; the default font when empty.")]
        [SerializeField] private Font displayFont;

        [Tooltip("The settings the game scene builds its world with.")]
        [SerializeField] private VoxelEngineSettings engine;

        [Tooltip("The picture while a world is being opened.")]
        [SerializeField] private VisualTreeAsset openingPage;

        private enum Page{
            Title,
            Worlds,
            Settings
        }

        private UIDocument _document;
        private VisualElement _root, _title, _worldsPage;
        private Label _version, _continueName, _brokenName, _brokenWhy;
        private Button _continue, _broken, _worlds, _titleNew, _settingsButton, _quit;
        private SettingsPages _settings;
        private MenuFocus _focus;
        private InputAction _menuAction;
        private Page _page;

        private void OnEnable(){
            _document = GetComponent<UIDocument>();
            _root = _document.rootVisualElement.Q("main-menu");
            if (_root == null) return;
            ForgetLastWorld();
            GameSettings.WithoutWorld = engine;
            _title = _root.Q("title");
            _version = _root.Q<Label>("title-version");
            _version.text = Application.version; // the release build writes it, everything else says "dev"
            _worldsPage = _root.Q("worlds");
            _continue = _root.Q<Button>("title-continue");
            _continueName = _root.Q<Label>("title-continue-name");
            _broken = _root.Q<Button>("title-broken");
            _brokenName = _root.Q<Label>("title-broken-name");
            _brokenWhy = _root.Q<Label>("title-broken-why");
            _worlds = _root.Q<Button>("title-worlds");
            _titleNew = _root.Q<Button>("title-new");
            _settingsButton = _root.Q<Button>("title-settings");
            _quit = _root.Q<Button>("title-quit");
            UseFont(_root, displayFont);
            BuildLogo(_root.Q("title-logo"));
            AddGlyph(_root, "title-continue-icon", GlyphKind.Play, Ink);
            AddGlyph(_root, "title-broken-icon", GlyphKind.Warning, ExitRed);
            AddGlyph(_root, "title-new-icon", GlyphKind.Plus, Ink);
            AddGlyph(_root, "title-settings-icon", GlyphKind.Gear, Paper);
            AddGlyph(_root, "title-quit-icon", GlyphKind.Exit, ExitRed);

            _focus = new MenuFocus(_root, _title, Home);
            _settings = new SettingsPages(_root, _root, _document.panelSettings, this);
            _root.Query<Button>().ForEach(button => PlainButton(button));
            _title.RegisterCallback<NavigationMoveEvent>(MenuFocus.WalkLine, TrickleDown.TrickleDown);
            _continue.clicked += PlayLast;
            _broken.clicked += ShowLast;
            _worlds.clicked += OpenWorlds;
            _titleNew.clicked += AskNew;
            _settingsButton.clicked += OpenSettings;
            _quit.clicked += Quit;
            BindWorlds();
            BindWindows();
            ShowAsTyped(_root);
            _menuAction = HudInput.Map()?.FindAction("Menu");
            GameScreen.Switcher.Shown = true;
            GameSettings.ApplyAtStart();
            ReadWorldsFirst();
            OpenTitle();
        }

        private void OnDisable(){
            if (_root == null) return;
            CloseWindow();
            _settings.Dispose();
            UnbindWorlds();
            GameScreen.Switcher.Shown = false;
            GameSettings.WithoutWorld = null;
            HudInput.Typing = false;
        }

        /// <summary>What a world that was played before left behind for the whole program.</summary>
        private static void ForgetLastWorld(){
            VoxelWorld.RequestedWorld = null;
            WorldBorders.Show(BorderMode.Off, 0);
            HudInput.Typing = false;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void Update(){
            if (_root == null) return;
            TakeWorlds();
            if (!EnterHeld) _enterCounts = true;
            if (!WorldOpening.Covers) HandleKeys();
            _settings.Tick();
            _focus.Tick();
        }

        private void OnApplicationFocus(bool focused){
            if (_root == null) return;
            if (!focused) _settings.LostFocus();
            else if (_entries != null) ReadWorlds(); // another game may have let go of a world
        }

        private void HandleKeys(){
            if (_settings.Picking()) return;
            HudInput.Typing = Typing;
            _settings.HandleFullScreenKey();
            if (HudInput.PressedOutsideText(_menuAction)) Back();
        }

        /// <summary>One step back, from whatever lies on top.</summary>
        internal void Back(){
            if (WorldOpening.Covers || _settings.BackFromWindow()) return;
            if (_window != null) CloseWindow();
            else if (!_settings.Back() && _page == Page.Worlds) OpenTitle();
        }

        /// <summary>Where the focus goes when nothing has it. A window to type in is left alone, and so is the question about the picture.</summary>
        private VisualElement Home(){
            if (Typing || GameScreen.Switcher.Asking) return null;
            if (_window != null) return _window == _deleteWindow ? _deleteCancel : _checkPlay;
            return _settings.IsOpen ? _settings.Home : FirstOf(_page);
        }

        /// <summary>Where the keyboard and the gamepad start on the open page; null while nothing is known of the worlds.</summary>
        private Button FirstOf(Page page){
            if (page == Page.Worlds) return PickedRow() ?? _new;
            if (page != Page.Title || _entries == null) return null;
            return !HasWorlds ? _titleNew : LastPlayable ? _continue : _worlds;
        }

        // ── Pages ────────────────────────────────────────────────────────────

        private void Go(Page page){
            _page = page;
            Say(_gone, null);
            Show(_title, page == Page.Title);
            Show(_version, page == Page.Title);
            Show(_worldsPage, page == Page.Worlds);
        }

        private void OpenTitle(){
            Go(Page.Title);
            RefreshTitle();
            _focus.Want(FirstOf(Page.Title));
        }

        private void OpenSettings(){
            Go(Page.Settings);
            _settings.Open();
        }

        bool ISettingsHost.Shown => true;
        MenuFocus ISettingsHost.Focus => _focus;

        /// <summary>The menu is always there, and the question lies over every page of it.</summary>
        void ISettingsHost.ShowForQuestion(){ }

        void ISettingsHost.SettingsClosed(){
            OpenTitle();
            _focus.Want(_settingsButton);
        }

        /// <summary>No key stands on the title.</summary>
        void ISettingsHost.KeysRenamed(){ }

        /// <summary>
        ///     Continue with the world played last; where that one cannot be played, its name and the reason, and no other world in
        ///     its place. Without any world there is only a new one to make.
        /// </summary>
        private void RefreshTitle(){
            bool any = HasWorlds, playable = LastPlayable;
            Show(_continue, any && playable);
            Show(_broken, any && !playable);
            Show(_worlds, any);
            Show(_titleNew, _entries != null && !any);
            _worlds.EnableInClassList("big--accent", any && !playable);
            _worlds.EnableInClassList("big--blue", !any || playable);
            AddGlyph(_root, "title-worlds-icon", GlyphKind.Cube, any && !playable ? Ink : Paper);
            if (!any) return;
            _continueName.text = _brokenName.text = _entries[0].Name;
            _brokenWhy.text = WorldTexts.State(_entries[0]);
        }

        private bool HasWorlds => _entries is{ Count: > 0 };
        private bool LastPlayable => HasWorlds && _entries[0].State == WorldState.Ready;

        private void PlayLast(){
            if (LastPlayable) Play(_entries[0]);
        }

        /// <summary>Leads to the world played last in the list, where the whole reason stands.</summary>
        private void ShowLast(){
            if (!HasWorlds) return;
            _picked = _entries[0].Folder;
            OpenWorlds();
        }

        private static void Quit(){
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
