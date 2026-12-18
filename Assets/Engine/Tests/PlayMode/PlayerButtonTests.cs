using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The player's held buttons (break, place, sprint, jump, crouch) act only while they are held. A press that
    ///     ends without a release, as when a device is reset because the window lost focus or the player's actions
    ///     are switched off, lets go of them. The block editor also lets go of a press held while it is off (the hold
    ///     after a teleport), and a press while it is off does not count once it is on again. The player's components
    ///     live in the game assembly, so the test reaches them by name; it runs on a test player with the game's
    ///     actions, a simulated mouse and keyboard, in no world and without a frame.
    /// </summary>
    public class PlayerButtonTests : InputTestFixture{
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private GameObject _player;
        private PlayerInput _input;
        private MonoBehaviour _editor, _walking, _flying, _modes;
        private Mouse _mouse;
        private Keyboard _keyboard;

        public override void Setup(){
            base.Setup();
            _mouse = InputSystem.AddDevice<Mouse>();
            _keyboard = InputSystem.AddDevice<Keyboard>();
            InputActionAsset actions =
                InputActionAsset.FromJson(File.ReadAllText(Path.Combine(Application.dataPath, "InputSystem_Actions.inputactions")));

            _player = new GameObject("PlayerButtonTests player");
            _player.SetActive(false);
            _input = _player.AddComponent<PlayerInput>();
            _input.actions = actions;
            _input.defaultActionMap = "Player";
            _input.notificationBehavior = PlayerNotifications.SendMessages;
            _player.AddComponent<CharacterController>();
            _editor = AddGameComponent("Player.VoxelEditor");
            _walking = AddGameComponent("Player.WalkingController");
            _flying = AddGameComponent("Player.FlyController");
            _modes = AddGameComponent("Player.PlayerControllerManager");
            _player.SetActive(true);
            Assert.AreEqual("Keyboard&Mouse", _input.currentControlScheme, "the player plays with mouse and keyboard");
        }

        public override void TearDown(){
            if (_player){
                Object.Destroy(_input.actions);
                Object.DestroyImmediate(_player);
            }

            base.TearDown();
        }

        private MonoBehaviour AddGameComponent(string typeName){
            Type type = Type.GetType(typeName + ", Assembly-CSharp");
            Assert.IsNotNull(type, $"{typeName} in the game assembly");
            return (MonoBehaviour)_player.AddComponent(type);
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
            Press(_mouse.leftButton);
            Assert.IsTrue(Destruct, "a held left button breaks");
            Release(_mouse.leftButton);
            Assert.IsFalse(Destruct, "a released left button stops breaking");
        }

        [Test]
        public void PressWithoutRelease_DeviceReset_StopsBreakingAndPlacing(){
            Press(_mouse.leftButton);
            Press(_mouse.rightButton);
            Assert.IsTrue(Destruct && Place, "held buttons break and place");

            // the Input System resets a device when the window loses focus: the actions are cancelled, not released
            InputSystem.ResetDevice(_mouse);
            Assert.IsFalse(Destruct, "a cancelled attack keeps breaking");
            Assert.IsFalse(Place, "a cancelled place keeps placing");
        }

        [Test]
        public void PressWithoutRelease_InputSwitchedOff_StopsBreaking(){
            Press(_mouse.leftButton);
            _input.DeactivateInput();
            Assert.IsFalse(Destruct, "breaking goes on after the player's input was switched off");
            _input.ActivateInput();
            Release(_mouse.leftButton);
            Assert.IsFalse(Destruct);
        }

        [Test]
        public void PressHeldThroughDisable_DoesNotBreakOnceEnabled(){
            Press(_mouse.leftButton);
            _editor.enabled = false; // as the PlayerManager holds the player after a teleport
            _editor.enabled = true;
            Assert.IsFalse(Destruct, "a press from before the hold breaks after it");

            Release(_mouse.leftButton);
            _editor.enabled = false;
            Press(_mouse.leftButton);
            _editor.enabled = true;
            Assert.IsFalse(Destruct, "a press during the hold breaks after it");
            Release(_mouse.leftButton);
            Press(_mouse.leftButton);
            Assert.IsTrue(Destruct, "a new press breaks again");
        }

        [Test]
        public void MoveButtons_PressWithoutRelease_DeviceReset_LetGo(){
            Press(_keyboard.leftShiftKey);
            Press(_keyboard.spaceKey);
            Press(_keyboard.leftCtrlKey);
            Assert.IsTrue(Flag(_walking, "_sprintInput") && Flag(_walking, "_jumpInput"), "walking: sprint and jump held");
            Assert.IsTrue(Flag(_flying, "_sprintInput") && Flag(_flying, "_jumpInput") && Flag(_flying, "_crouchInput"),
                "flying: sprint, ascend and descend held");
            Assert.IsTrue(Flag(_modes, "_crouchPressed"), "crouch held");

            InputSystem.ResetDevice(_keyboard);
            Assert.IsFalse(Flag(_walking, "_sprintInput"), "walking keeps sprinting");
            Assert.IsFalse(Flag(_walking, "_jumpInput"), "walking keeps jumping");
            Assert.IsFalse(Flag(_flying, "_sprintInput"), "flying keeps sprinting");
            Assert.IsFalse(Flag(_flying, "_jumpInput"), "flying keeps ascending");
            Assert.IsFalse(Flag(_flying, "_crouchInput"), "flying keeps descending");
            Assert.IsFalse(Flag(_modes, "_crouchPressed"), "crouch stays held");
        }

        [Test]
        public void MoveButtons_ReleasedNormally_LetGo(){
            Press(_keyboard.leftShiftKey);
            Release(_keyboard.leftShiftKey);
            Assert.IsFalse(Flag(_walking, "_sprintInput") || Flag(_flying, "_sprintInput"), "a released sprint key");
        }
    }
}
