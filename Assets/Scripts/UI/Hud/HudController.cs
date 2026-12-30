using System.Collections.Generic;
using Engine.Scripts.Inventory;
using Engine.Scripts.Render;
using Player;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using Cursor = UnityEngine.Cursor;

namespace UI{
    /// <summary>
    ///     The in-game HUD (UI Toolkit, Hud.uxml): crosshair, key hints, a hotbar of voxels to place, the inventory,
    ///     the debug panels (player, world, the block looked at; frame, streaming, GPU memory, culling) and the Esc
    ///     menu. All keys and gamepad buttons come from the "Hud" map of the project's input actions (see
    ///     <see cref="HudInput" />): TogglePanels (F3) shows and hides the panels, Inventory (E, gamepad Select) opens
    ///     the inventory, Console (T, or typing "/") opens the command console, Menu (Esc, gamepad Start) closes the
    ///     console or the inventory, or opens and closes the menu. The cursor is free only while the inventory, the
    ///     console or the menu is open.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public partial class HudController : MonoBehaviour{
        [SerializeField] private Texture2D crosshair;

        [Tooltip("The hotbar of a new player (no saved inventory), slots 1–9 by full name (package:name).")]
        [SerializeField] private string[] hotbarVoxels = {
            "std:Grass", "std:Dirt", "std:Stone", "std:Sand", "std:LogOak", "std:Planks", "std:Leaves", "std:Glass",
            "std:Water"
        };

        [Tooltip("The F3 debug panels show at start; hidden by default, F3 toggles them.")]
        [SerializeField] private bool showDebugPanels;

        [Tooltip("Font of the menus, the hotbar numbers and the voxel name; the default font when empty.")]
        [SerializeField] private Font displayFont;

        [Tooltip("Seconds between text refreshes of the debug panels.")]
        [SerializeField] private float refreshInterval = 0.1f;

        [SerializeField] private VoxelEditor voxelEditor;

        private PlayerManager _playerManager;

        private readonly List<HintChip> _hints = new();

        private InputAction _confirm, _hotbarNext, _hotbarPrevious, _hotbarScroll, _hotbarSlot,
            _inventory, _menuAction, _togglePanels;

        private bool _cursorFree;
        private VisualElement _crosshair, _debugLeft, _debugRight, _hintRow, _hotbarArea;
        private LookController _look;
        private PlayerControllerManager _movement;
        private PlayerInput _playerInput;

        /// <summary>The HUD's root element (the "hud" element of Hud.uxml).</summary>
        public VisualElement Root{ get; private set; }

        private void OnEnable(){
            Root = GetComponent<UIDocument>().rootVisualElement.Q("hud");
            if (Root == null) return;
            BindStatus();
            if (!voxelEditor) voxelEditor = FindFirstObjectByType<VoxelEditor>();
            _look = FindFirstObjectByType<LookController>();
            _movement = FindFirstObjectByType<PlayerControllerManager>();
            BindInput();

            _crosshair = Root.Q("crosshair");
            _crosshair.style.backgroundImage = crosshair;
            _debugLeft = Root.Q("debug-left");
            _debugRight = Root.Q("debug-right");
            _hintRow = Root.Q("hints");
            _hotbarArea = Root.Q("hotbar-area");
            ApplyDisplayFont();

            // Unity's own graphics allocations (textures, meshes, buffers, render targets); in the Editor this
            // includes the Editor's windows. Only the Editor and development players have this counter.
            _gfxMemory = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Gfx Used Memory");
            BindPanels();
            BuildHints();
            BuildHotbar();
            BindInventory();
            BindMenu();
            BindConsole();
            GameSettings.ApplyFrameCapAtStart();
            GameSettings.ApplyAntiAliasingAtStart();
            GameSettings.ApplyWindAtStart();
            ViewSettings.ApplyAtStart();
            if (voxelEditor) voxelEditor.OnVoxelIdChanged += OnVoxelIdChanged;
            SetDebugPanels(showDebugPanels);
        }

        // quitting may dispose the registry before OnDisable runs; save while it is still there
        private void OnApplicationQuit(){
            SaveBlocks();
        }

        private void OnDisable(){
            if (voxelEditor) voxelEditor.OnVoxelIdChanged -= OnVoxelIdChanged;
            UnbindStatus();
            UnbindConsole();
            UnbindInventory();
            UnbindMenu();
            if (_hotbarSlot != null) _hotbarSlot.performed -= OnSlotKey;
            SaveBlocks();
            _blocks.Changed -= OnBlocksChanged;
            if (_cursorFree) SetCursorFree(false);
            _gfxMemory.Dispose();
            if (VoxelWorldRenderer.Instance) VoxelWorldRenderer.Instance.CollectCullingStats = false;
        }

        private void Update(){
            if (Root == null || ShowFailure()) return;
            _frameTimeSum += Time.unscaledDeltaTime;
            _frames++;

            if (!_blocksLoaded) LoadBlocks(); // the registry fills in the DataImporter's Awake
            HandleInput();
            UpdateMouse();
            UpdateQuestion();
            UpdateConsole();
            _console?.Tick(); // a big voxel edit runs on over several frames

            if (Time.unscaledTime < _nextRefresh) return;
            _nextRefresh = Time.unscaledTime + refreshInterval;
            if (PanelsVisible){
                RefreshPlayerAndWorld();
                RefreshLookedAt();
                RefreshPerformance();
            }

            RefreshWaiting();
            if (_menuOpen) RefreshStoreEstimate();
            _frameTimeSum = 0f;
            _frames = 0;
        }

        private void BindInput(){
            InputActionMap map = HudInput.Map();
            _togglePanels = map?.FindAction("TogglePanels");
            _inventory = map?.FindAction("Inventory");
            _menuAction = map?.FindAction("Menu");
            _confirm = map?.FindAction("Confirm");
            _hotbarSlot = map?.FindAction("HotbarSlot");
            if (_hotbarSlot != null) _hotbarSlot.performed += OnSlotKey;
            _hotbarScroll = map?.FindAction("HotbarScroll");
            _hotbarPrevious = map?.FindAction("HotbarPrevious");
            _hotbarNext = map?.FindAction("HotbarNext");
            _consoleAction = map?.FindAction("Console");
            _fullScreen = map?.FindAction("FullScreen");
            BindInventoryInput(map);
        }

        private static bool Pressed(InputAction action){
            return action != null && action.WasPressedThisFrame();
        }

        private int _closedFrame = -1;

        private void HandleInput(){
            if (UpdatePicking()){
                _slashTyped = false;
                return;
            }

            HudInput.Typing = _consoleOpen || _invOpen;
            HandleFullScreenKey();
            if (HudInput.PressedOutsideText(_togglePanels)) SetDebugPanels(!showDebugPanels);
            if (_consoleOpen){
                // every other key types into the line
                if (Pressed(_menuAction)) SetConsole(false);
            }
            else if (_invOpen){
                // Letters and digits type into the search field and the Inventory key does not close it: only the
                // menu key, the gamepad's Back and the close button do.
                if (Pressed(_menuAction)) SetInventory(false);
                else HandleInventoryInput();
            }
            else if (Pressed(_menuAction)){
                MenuBack();
            }
            else if (_menuOpen || _closedFrame == Time.frameCount){
                // the key that closed the menu or the console (Enter) opens nothing, whatever the player put on it
            }
            else if (Pressed(_inventory)){
                SetInventory(true);
            }
            else if (ConsoleOpenPressed(out string consoleText)){
                ShowConsole(true, consoleText);
            }

            // a "/" typed anywhere else (the inventory's search field) opens nothing later
            _slashTyped = false;
            bool cursorFree = _invOpen || _menuOpen || _consoleOpen;
            if (cursorFree != _cursorFree) SetCursorFree(cursorFree);

            if (_cursorFree) return;
            const int size = BlockInventory.HotbarSize;
            int slot = PressedSlot();
            if (slot >= 0 && slot < size) SelectSlot(slot);

            int step = Pressed(_hotbarNext) ? 1 : Pressed(_hotbarPrevious) ? -1 : 0;
            float scroll = _hotbarScroll != null ? _hotbarScroll.ReadValue<float>() : 0f;
            if (scroll != 0f) step = scroll < 0f ? 1 : -1;
            if (step != 0) SelectSlot((_selected + step + size) % size);
        }

        /// <summary>The F3 panels are switched on and not hidden behind the menu.</summary>
        private bool PanelsVisible => showDebugPanels && !_menuOpen;

        private void SetDebugPanels(bool show){
            showDebugPanels = show;
            UpdateLayers();
            _nextRefresh = 0f;
        }

        /// <summary>
        ///     Shows what goes with the current state: the menu hides the panels, hints, hotbar and crosshair; the
        ///     inventory and the console hide the crosshair.
        /// </summary>
        private void UpdateLayers(){
            bool play = !_menuOpen;
            Show(_debugLeft, PanelsVisible);
            Show(_debugRight, PanelsVisible);
            Show(_hintRow, play);
            Show(_hotbarArea, play);
            Show(_crosshair, play && !_invOpen && !_consoleOpen);
            Root.EnableInClassList("hud--inventory", _invOpen);
            if (VoxelWorldRenderer.Instance) VoxelWorldRenderer.Instance.CollectCullingStats = PanelsVisible;
            RefreshHints();
        }

        /// <summary>
        ///     A HUD button without Unity's button look (the block styles itself, hover and press included); the shared
        ///     <c>hud-btn</c> class centres its text, which Unity's <c>unity-button</c> class did before. It stays
        ///     focusable, so the menu can be walked with keys and the gamepad; the inventory's buttons turn that off (the
        ///     inventory has its own pad cursor).
        /// </summary>
        private static T PlainButton<T>(T button) where T : Button{
            button.RemoveFromClassList(Button.ussClassName);
            button.AddToClassList("hud-btn");
            return button;
        }

        private static void Show(VisualElement element, bool show){
            if (element != null) element.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>
        ///     Unlocks the cursor and stops looking and editing while the inventory, the console or the menu is open.
        /// </summary>
        private void SetCursorFree(bool free){
            _cursorFree = free;
            Cursor.lockState = free ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = free;
            if (_look) _look.enabled = !free;
            if (!voxelEditor) return;
            // a held player (after a teleport) gets its editor back from the PlayerManager when it lets go
            voxelEditor.enabled = !free && !PlayerHeld();
            voxelEditor.ReleaseButtons();
        }

        private bool PlayerHeld(){
            if (!_playerManager) _playerManager = FindFirstObjectByType<PlayerManager>();
            return _playerManager && !_playerManager.PlayerEnabled;
        }

        /// <summary>Turns the player's input off while the inventory, the console or the menu is open, and on again.</summary>
        private void SetPlayerInput(bool active){
            // Looked up on every switch-off: the player may spawn after the HUD, or be replaced.
            if (!active) _playerInput = FindFirstObjectByType<PlayerInput>();
            if (!_playerInput) return;
            if (!active) _playerInput.DeactivateInput();
            // In teardown the PlayerInput may already be disabled; it activates itself when enabled again.
            else if (_playerInput.isActiveAndEnabled) _playerInput.ActivateInput();
        }

        /// <summary>
        ///     The display font on the menu and the hotbar; their children inherit it. Its glyphs cover Latin text,
        ///     digits and common punctuation, but no arrows.
        /// </summary>
        private void ApplyDisplayFont(){
            KeyNames.Font = displayFont; // before any key gets its name
            if (!displayFont) return;
            StyleFontDefinition font = new(FontDefinition.FromFont(displayFont));
            Root.Query(className: "lil").ForEach(element => element.style.unityFontDefinition = font);
            Root.Q("hotbar").style.unityFontDefinition = font;
        }

        // ── Key hints ────────────────────────────────────────────────────────

        private void BuildHints(){
            _hintRow.Clear();
            _hints.Clear();
            AddHint(_togglePanels, "panels");
            AddHint(_inventory, "inventory");
            AddHint(_menuAction, "menu");
        }

        private void AddHint(InputAction action, string text){
            string key = HudInput.KeyOf(action);
            if (key.Length == 0) return;
            VisualElement chip = new(){ pickingMode = PickingMode.Ignore };
            chip.AddToClassList("hint");
            Label keyLabel = new(key){ pickingMode = PickingMode.Ignore };
            keyLabel.AddToClassList("hint__key");
            Label textLabel = new(text){ pickingMode = PickingMode.Ignore };
            textLabel.AddToClassList("hint__text");
            chip.Add(keyLabel);
            chip.Add(textLabel);
            _hintRow.Add(chip);
            _hints.Add(new HintChip{ Action = action, Text = textLabel, Base = text });
        }

        /// <summary>The panels hint says what F3 does next: show or hide them.</summary>
        private void RefreshHints(){
            foreach (HintChip hint in _hints)
                if (hint.Action == _togglePanels)
                    hint.Text.text = showDebugPanels ? "hide panels" : "show panels";
        }

        private class HintChip{
            public InputAction Action;
            public string Base;
            public Label Text;
        }
    }
}
