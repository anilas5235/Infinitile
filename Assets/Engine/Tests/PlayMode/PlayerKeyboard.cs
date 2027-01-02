using System;
using System.Linq;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     A keyboard and a mouse of the test in the hands of the game's player, whose own devices wait meanwhile; a menu without a player hears them too. The keys go
    ///     the way real ones go, through the actions and their bindings, with or without a window and focus.
    /// </summary>
    internal sealed class PlayerKeyboard : IDisposable{
        private readonly PlayerInput _player;
        private readonly InputDevice[] _playersDevices;
        private readonly InputSettings.BackgroundBehavior _background;
        private readonly InputSettings.EditorInputBehaviorInPlayMode _editorInput;

        public PlayerKeyboard(){
            InputSettings settings = InputSystem.settings;
            _background = settings.backgroundBehavior;
            _editorInput = settings.editorInputBehaviorInPlayMode;
            settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            _player = Object.FindFirstObjectByType<PlayerInput>();
            _playersDevices = _player ? _player.devices.ToArray() : Array.Empty<InputDevice>();
            Keys = InputSystem.AddDevice<Keyboard>();
            Mouse = InputSystem.AddDevice<Mouse>();
            if (!_player) return;
            _player.ActivateInput();
            _player.SwitchCurrentControlScheme("Keyboard&Mouse", Keys, Mouse);
        }

        public Keyboard Keys{ get; }
        public Mouse Mouse{ get; }

        /// <summary>From the next frame on these keys are down and no others.</summary>
        public void Hold(params KeyControl[] keys){
            InputSystem.QueueStateEvent(Keys, new KeyboardState(keys.Select(key => key.keyCode).ToArray()));
        }

        public void Dispose(){
            InputSystem.RemoveDevice(Keys);
            InputSystem.RemoveDevice(Mouse);
            if (_player && _playersDevices.Length > 0) _player.SwitchCurrentControlScheme(_playersDevices);
            InputSystem.settings.backgroundBehavior = _background;
            InputSystem.settings.editorInputBehaviorInPlayMode = _editorInput;
        }
    }
}
