using Engine.Scripts.Inventory;
using Engine.Scripts.Render;
using Inventory;
using Player;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using static UI.MenuParts;
using Cursor = UnityEngine.Cursor;

namespace UI{
    /// <summary>
    ///     The in-game HUD (UI Toolkit, Hud.uxml): crosshair, a hotbar of voxels to place, the inventory,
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

        [Tooltip("The F3 debug panels show at start; hidden by default, F3 toggles them.")]
        [SerializeField] private bool showDebugPanels;

        [Tooltip("Font of the menus, the hotbar numbers and the voxel name; the default font when empty.")]
        [SerializeField] private Font displayFont;

        [Tooltip("Seconds between text refreshes of the debug panels.")]
        [SerializeField] private float refreshInterval = 0.1f;

        [SerializeField] private VoxelEditor voxelEditor;

        [Tooltip("What the hotbar and the inventory show; the one of the player in the scene when empty.")]
        [SerializeField] private PlayerInventory inventory;

        private PlayerManager _playerManager;

        private InputAction _confirm, _hotbarNext, _hotbarPrevious, _hotbarScroll, _hotbarSlot,
            _inventory, _menuAction, _togglePanels;

        private bool _cursorFree;
        private int _catchMouse; // frames until the mouse is caught again
        private VisualElement _crosshair, _debugLeft, _debugRight, _hotbarArea;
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
            if (!inventory) inventory = FindFirstObjectByType<PlayerInventory>();
            _look = FindFirstObjectByType<LookController>();
            _movement = FindFirstObjectByType<PlayerControllerManager>();
            BindInput();

            _crosshair = Root.Q("crosshair");
            _crosshair.style.backgroundImage = crosshair;
            _debugLeft = Root.Q("debug-left");
            _debugRight = Root.Q("debug-right");
            _hotbarArea = Root.Q("hotbar-area");
            UseFont(Root, displayFont);
            ShowAsTyped(Root);
            if (displayFont) Root.Q("hotbar").style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromFont(displayFont));

            // Unity's own graphics allocations (textures, meshes, buffers, render targets); in the Editor this
            // includes the Editor's windows. Only the Editor and development players have this counter.
            _gfxMemory = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Gfx Used Memory");
            BindPanels();
            BuildHotbar();
            BindInventory();
            BindMenu();
            BindConsole();
            GameSettings.ApplyAtStart();
            SetDebugPanels(showDebugPanels);
        }

        private void OnDisable(){
            UnbindStatus();
            UnbindConsole();
            UnbindInventory();
            UnbindMenu();
            if (_hotbarSlot != null) _hotbarSlot.performed -= OnSlotKey;
            UnbindHotbar();
            if (_cursorFree) SetCursorFree(false);
            _gfxMemory.Dispose();
            if (VoxelWorldRenderer.Instance) VoxelWorldRenderer.Instance.CollectCullingStats = false;
        }

        private void OnApplicationFocus(bool focused){
            if (!focused) _settings?.LostFocus();
        }

        private void Update(){
            if (Root == null || ShowFailure()) return;
            _frameTimeSum += Time.unscaledDeltaTime;
            _frames++;

            HandleInput();
            UpdateMouse();
            _settings.Tick();
            if (_menuOpen) _focus.Tick();
            UpdateSaving();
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
            if (_menuOpen) _settings.RefreshStoreEstimate();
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
            BindInventoryInput(map);
        }

        private static bool Pressed(InputAction action){
            return action != null && action.WasPressedThisFrame();
        }

        private int _closedFrame = -1;

        private void HandleInput(){
            if (WorldOpening.Covers) return;
            if (_settings.Picking()){
                _slashTyped = false;
                return;
            }

            HudInput.Typing = _consoleOpen || _invOpen;
            _settings.HandleFullScreenKey();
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
            if (slot >= 0 && slot < size) inventory.Select(slot);

            int step = Pressed(_hotbarNext) ? 1 : Pressed(_hotbarPrevious) ? -1 : 0;
            float scroll = _hotbarScroll != null ? _hotbarScroll.ReadValue<float>() : 0f;
            if (scroll != 0f) step = scroll < 0f ? 1 : -1;
            if (step != 0) inventory.Select((inventory.Selected + step + size) % size);
        }

        /// <summary>The F3 panels are switched on and not hidden behind the menu.</summary>
        private bool PanelsVisible => showDebugPanels && !_menuOpen;

        private void SetDebugPanels(bool show){
            showDebugPanels = show;
            UpdateLayers();
            _nextRefresh = 0f;
        }

        /// <summary>
        ///     Shows what goes with the current state: the menu hides the panels, hotbar and crosshair; the
        ///     inventory and the console hide the crosshair.
        /// </summary>
        private void UpdateLayers(){
            bool play = !_menuOpen;
            Show(_debugLeft, PanelsVisible);
            Show(_debugRight, PanelsVisible);
            Show(_hotbarArea, play);
            Show(_crosshair, play && !_invOpen && !_consoleOpen);
            Root.EnableInClassList("hud--inventory", _invOpen);
            if (VoxelWorldRenderer.Instance) VoxelWorldRenderer.Instance.CollectCullingStats = PanelsVisible;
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
