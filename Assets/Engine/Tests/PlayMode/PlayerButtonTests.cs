using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The player's held buttons (break, place, sprint, jump, crouch) act only while they are held. A press that
    ///     ends without a release, as when a device is reset because the window lost focus or the player's actions
    ///     are switched off, lets go of them. The block editor also lets go of a press held while it is off (the hold
    ///     after a teleport), and a press while it is off does not count once it is on again. The player's components
    ///     live in the game assembly, so the test reaches them by name. It runs on a test player whose actions copy the
    ///     game's (name, type, interactions), bound to a test device of its own, so the game scene's player, which may
    ///     still be loaded, never sees its input; no frame passes. While the Game view is out of focus the Editor
    ///     disables a newly added device and writes state changes to its own input buffers, not the game's, so each
    ///     test lets all input reach the game regardless of focus and restores the Input System settings afterwards.
    ///     The device reset the tests send is still the real cancel path.
    /// </summary>
    public class PlayerButtonTests{
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const string DeviceLayout = nameof(PlayerButtonTestDevice);
        private static readonly string[] Actions = { "Attack", "PlaceVoxel", "Sprint", "Jump", "Crouch" };

        private GameObject _player;
        private PlayerInput _input;
        private InputActionAsset _actions;
        private PlayerButtonTestDevice _device;
        private int _held;
        private MonoBehaviour _editor, _walking, _flying, _modes;
        private InputSettings _settings;
        private InputSettings.BackgroundBehavior _background;
        private InputSettings.EditorInputBehaviorInPlayMode _editorInput;

        [OneTimeSetUp]
        public void RegisterDevice(){
            InputSystem.RegisterLayout<PlayerButtonTestDevice>(DeviceLayout);
        }

        [OneTimeTearDown]
        public void RemoveDeviceLayout(){
            RestoreFocusSettings();
            InputSystem.RemoveLayout(DeviceLayout);
        }

        [SetUp]
        public void SetUp(){
            IgnoreFocus();
            _device = InputSystem.AddDevice<PlayerButtonTestDevice>();
            Assert.IsTrue(_device.enabled, "the test device runs while the Editor is out of focus");
            _held = 0;
            _actions = TestActions();

            _player = new GameObject("PlayerButtonTests player");
            _player.SetActive(false);
            _input = _player.AddComponent<PlayerInput>();
            _input.actions = _actions;
            _input.defaultActionMap = "Player";
            _input.notificationBehavior = PlayerNotifications.SendMessages;
            _player.AddComponent<CharacterController>();
            _editor = AddGameComponent("Player.VoxelEditor");
            _walking = AddGameComponent("Player.WalkingController");
            _flying = AddGameComponent("Player.FlyController");
            _modes = AddGameComponent("Player.PlayerControllerManager");
            _player.SetActive(true);
            CollectionAssert.Contains(_input.devices, _device, "the test player plays with the test device");
        }

        [TearDown]
        public void TearDown(){
            try{
                if (_player) Object.DestroyImmediate(_player);
                if (_actions) Object.DestroyImmediate(_actions);
                if (_device != null && _device.added) InputSystem.RemoveDevice(_device);
            }
            finally{
                RestoreFocusSettings();
            }
        }

        /// <summary>
        ///     Input reaches the game whether or not the Game view has focus: no device is disabled for the
        ///     background, and state changes go to the game's buffers.
        /// </summary>
        private void IgnoreFocus(){
            RestoreFocusSettings();
            _settings = InputSystem.settings;
            _background = _settings.backgroundBehavior;
            _editorInput = _settings.editorInputBehaviorInPlayMode;
            _settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            _settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        }

        private void RestoreFocusSettings(){
            if (!_settings) return;
            _settings.backgroundBehavior = _background;
            _settings.editorInputBehaviorInPlayMode = _editorInput;
            _settings = null;
        }

        /// <summary>The game's held buttons with their type and interactions, each bound to one test-device button.</summary>
        private static InputActionAsset TestActions(){
            InputActionAsset game =
                InputActionAsset.FromJson(File.ReadAllText(Path.Combine(Application.dataPath, "InputSystem_Actions.inputactions")));
            InputActionAsset test = ScriptableObject.CreateInstance<InputActionAsset>();
            InputActionMap map = test.AddActionMap("Player");
            try{
                foreach (string name in Actions){
                    InputAction source = game.FindAction("Player/" + name, true);
                    Assert.AreEqual(InputActionType.Button, source.type, $"{name} is a button");
                    map.AddAction(name, source.type, $"<{DeviceLayout}>/{name.ToLowerInvariant()}", source.interactions);
                }
            }
            finally{
                Object.DestroyImmediate(game);
            }

            return test;
        }

        private MonoBehaviour AddGameComponent(string typeName){
            Type type = Type.GetType(typeName + ", Assembly-CSharp");
            Assert.IsNotNull(type, $"{typeName} in the game assembly");
            return (MonoBehaviour)_player.AddComponent(type);
        }

        private void Press(int bit){
            _held |= 1 << bit;
            InputState.Change(_device, new PlayerButtonTestState{ buttons = _held });
        }

        private void Release(int bit){
            _held &= ~(1 << bit);
            InputState.Change(_device, new PlayerButtonTestState{ buttons = _held });
        }

        /// <summary>A reset as on focus loss: the Input System cancels the actions the device drives.</summary>
        private void ResetDevice(){
            _held = 0;
            InputSystem.ResetDevice(_device);
        }

        private static bool Flag(MonoBehaviour component, string field){
            FieldInfo info = component.GetType().GetField(field, Fields);
            Assert.IsNotNull(info, $"{component.GetType().Name}.{field}");
            return (bool)info.GetValue(component);
        }

        private bool Destruct => Flag(_editor, "destruct");
        private bool Place => Flag(_editor, "place");

        [Test]
        public void ClickAndRelease_BreaksWhileHeld(){
            Press(PlayerButtonTestState.Attack);
            Assert.IsTrue(Destruct, "a held attack breaks");
            Release(PlayerButtonTestState.Attack);
            Assert.IsFalse(Destruct, "a released attack stops breaking");
        }

        [Test]
        public void EveryPress_StartsAnew(){
            foreach ((int button, string field) in new[]{ (PlayerButtonTestState.Attack, "_brokeInPress"), (PlayerButtonTestState.Place, "_placedInPress") }){
                Press(button);
                _editor.GetType().GetField(field, Fields)!.SetValue(_editor, true); // as after its first voxel
                Release(button);
                Press(button);
                Assert.IsFalse(Flag(_editor, field), $"{field} is left over from the press before");
                Release(button);
            }
        }

        [Test]
        public void PressWithoutRelease_DeviceReset_StopsBreakingAndPlacing(){
            Press(PlayerButtonTestState.Attack);
            Press(PlayerButtonTestState.Place);
            Assert.IsTrue(Destruct && Place, "held buttons break and place");

            ResetDevice();
            Assert.IsFalse(Destruct, "a cancelled attack keeps breaking");
            Assert.IsFalse(Place, "a cancelled place keeps placing");
        }

        [Test]
        public void PressWithoutRelease_InputSwitchedOff_StopsBreaking(){
            Press(PlayerButtonTestState.Attack);
            _input.DeactivateInput();
            Assert.IsFalse(Destruct, "breaking goes on after the player's input was switched off");
            _input.ActivateInput();
            Release(PlayerButtonTestState.Attack);
            Assert.IsFalse(Destruct);
        }

        [Test]
        public void PressHeldThroughDisable_DoesNotBreakOnceEnabled(){
            Press(PlayerButtonTestState.Attack);
            _editor.enabled = false; // as the PlayerManager holds the player after a teleport
            _editor.enabled = true;
            Assert.IsFalse(Destruct, "a press from before the hold breaks after it");

            Release(PlayerButtonTestState.Attack);
            _editor.enabled = false;
            Press(PlayerButtonTestState.Attack);
            _editor.enabled = true;
            Assert.IsFalse(Destruct, "a press during the hold breaks after it");
            Release(PlayerButtonTestState.Attack);
            Press(PlayerButtonTestState.Attack);
            Assert.IsTrue(Destruct, "a new press breaks again");
        }

        [Test]
        public void MoveButtons_PressWithoutRelease_DeviceReset_LetGo(){
            Press(PlayerButtonTestState.Sprint);
            Press(PlayerButtonTestState.Jump);
            Press(PlayerButtonTestState.Crouch);
            Assert.IsTrue(Flag(_walking, "_sprintInput") && Flag(_walking, "_jumpInput"), "walking: sprint and jump held");
            Assert.IsTrue(Flag(_flying, "_sprintInput") && Flag(_flying, "_jumpInput") && Flag(_flying, "_crouchInput"),
                "flying: sprint, ascend and descend held");
            Assert.IsTrue(Flag(_modes, "_crouchPressed"), "crouch held");

            ResetDevice();
            Assert.IsFalse(Flag(_walking, "_sprintInput"), "walking keeps sprinting");
            Assert.IsFalse(Flag(_walking, "_jumpInput"), "walking keeps jumping");
            Assert.IsFalse(Flag(_flying, "_sprintInput"), "flying keeps sprinting");
            Assert.IsFalse(Flag(_flying, "_jumpInput"), "flying keeps ascending");
            Assert.IsFalse(Flag(_flying, "_crouchInput"), "flying keeps descending");
            Assert.IsFalse(Flag(_modes, "_crouchPressed"), "crouch stays held");
        }

        [Test]
        public void MoveButtons_ReleasedNormally_LetGo(){
            Press(PlayerButtonTestState.Sprint);
            Assert.IsTrue(Flag(_walking, "_sprintInput"), "a held sprint key");
            Release(PlayerButtonTestState.Sprint);
            Assert.IsFalse(Flag(_walking, "_sprintInput") || Flag(_flying, "_sprintInput"), "a released sprint key");
        }
    }

    /// <summary>State of <see cref="PlayerButtonTestDevice" />: one bit per held player button.</summary>
    internal struct PlayerButtonTestState : IInputStateTypeInfo{
        public const int Attack = 0, Place = 1, Sprint = 2, Jump = 3, Crouch = 4;

        [InputControl(name = "attack", layout = "Button", bit = Attack)]
        [InputControl(name = "placevoxel", layout = "Button", bit = Place)]
        [InputControl(name = "sprint", layout = "Button", bit = Sprint)]
        [InputControl(name = "jump", layout = "Button", bit = Jump)]
        [InputControl(name = "crouch", layout = "Button", bit = Crouch)]
        public int buttons;

        public FourCC format => new('P', 'B', 'T', 'D');
    }

    /// <summary>A device of the player-button test only, matching none of the game's control schemes.</summary>
    [InputControlLayout(stateType = typeof(PlayerButtonTestState))]
    internal class PlayerButtonTestDevice : InputDevice{ }
}
