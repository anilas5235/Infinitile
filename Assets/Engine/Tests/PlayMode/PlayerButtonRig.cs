using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     A test player with components of the game and real buttons. Its actions copy the game's (name, type,
    ///     interactions) and are bound to a test device of its own, so the game scene's player, which may still be loaded,
    ///     never sees its input. While the Game view is out of focus the Editor disables a newly added device and writes
    ///     state changes to its own input buffers, not the game's, so the rig lets all input reach the game regardless of
    ///     focus and restores the Input System settings when it is disposed.
    /// </summary>
    internal sealed class PlayerButtonRig : IDisposable{
        private const string DeviceLayout = nameof(PlayerButtonTestDevice);
        private static readonly string[] Actions = { "Attack", "PlaceVoxel", "Sprint", "Jump", "Crouch" };

        private readonly InputActionAsset _actions;
        private readonly PlayerButtonTestDevice _device;
        private readonly GameObject _player;
        private int _held;
        private InputSettings _settings;
        private InputSettings.BackgroundBehavior _background;
        private InputSettings.EditorInputBehaviorInPlayMode _editorInput;

        /// <param name="setUp">Adds the game's components while the player is still inactive.</param>
        public PlayerButtonRig(Action<PlayerButtonRig> setUp){
            InputSystem.RegisterLayout<PlayerButtonTestDevice>(DeviceLayout);
            try{
                IgnoreFocus();
                _device = InputSystem.AddDevice<PlayerButtonTestDevice>();
                Assert.IsTrue(_device.enabled, "the test device runs while the Editor is out of focus");
                _actions = TestActions();

                _player = new GameObject("PlayerButtonRig player");
                _player.SetActive(false);
                Input = _player.AddComponent<PlayerInput>();
                Input.actions = _actions;
                Input.defaultActionMap = "Player";
                Input.notificationBehavior = PlayerNotifications.SendMessages;
                setUp(this);
                _player.SetActive(true);
                CollectionAssert.Contains(Input.devices, _device, "the test player plays with the test device");
            }
            catch{
                Dispose();
                throw;
            }
        }

        public PlayerInput Input{ get; }

        public void Dispose(){
            try{
                if (_player) Object.DestroyImmediate(_player);
                if (_actions) Object.DestroyImmediate(_actions);
                if (_device != null && _device.added) InputSystem.RemoveDevice(_device);
            }
            finally{
                if (_settings){
                    _settings.backgroundBehavior = _background;
                    _settings.editorInputBehaviorInPlayMode = _editorInput;
                    _settings = null;
                }

                InputSystem.RemoveLayout(DeviceLayout);
            }
        }

        /// <summary>
        ///     Input reaches the game whether or not the Game view has focus: no device is disabled for the
        ///     background, and state changes go to the game's buffers.
        /// </summary>
        private void IgnoreFocus(){
            _settings = InputSystem.settings;
            _background = _settings.backgroundBehavior;
            _editorInput = _settings.editorInputBehaviorInPlayMode;
            _settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            _settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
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

        /// <summary>Adds a component of the game assembly, which the tests reach by name only.</summary>
        public MonoBehaviour AddGameComponent(string typeName){
            Type type = Type.GetType(typeName + ", Assembly-CSharp");
            Assert.IsNotNull(type, $"{typeName} in the game assembly");
            return (MonoBehaviour)_player.AddComponent(type);
        }

        public void AddComponent<T>() where T : Component{
            _player.AddComponent<T>();
        }

        public void Press(int bit){
            _held |= 1 << bit;
            InputState.Change(_device, new PlayerButtonTestState{ buttons = _held });
        }

        public void Release(int bit){
            _held &= ~(1 << bit);
            InputState.Change(_device, new PlayerButtonTestState{ buttons = _held });
        }

        /// <summary>A reset as on focus loss: the Input System cancels the actions the device drives.</summary>
        public void ResetDevice(){
            _held = 0;
            InputSystem.ResetDevice(_device);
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
