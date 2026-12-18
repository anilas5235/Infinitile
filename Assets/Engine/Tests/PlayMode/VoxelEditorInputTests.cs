using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The player's block editor breaks only while the attack button is held. A press that ends without a release,
    ///     as when a device is reset because the window lost focus or the player's actions are switched off, lets go of
    ///     breaking. So does a press held while the editor is off (the hold after a teleport), and a press while it is
    ///     off does not count once it is on again. The editor lives in the game assembly, so the test reaches it by
    ///     name; it runs on a test player with the game's actions and a simulated mouse, in no world.
    /// </summary>
    public class VoxelEditorInputTests : InputTestFixture{
        private GameObject _player;
        private PlayerInput _input;
        private MonoBehaviour _editor;
        private Mouse _mouse;

        public override void Setup(){
            base.Setup();
            _mouse = InputSystem.AddDevice<Mouse>();
            InputSystem.AddDevice<Keyboard>();

            Type editorType = Type.GetType("Player.VoxelEditor, Assembly-CSharp");
            Assert.IsNotNull(editorType, "Player.VoxelEditor in the game assembly");
            InputActionAsset actions =
                InputActionAsset.FromJson(File.ReadAllText(Path.Combine(Application.dataPath, "InputSystem_Actions.inputactions")));

            _player = new GameObject("VoxelEditorInputTests player");
            _player.SetActive(false);
            _input = _player.AddComponent<PlayerInput>();
            _input.actions = actions;
            _input.defaultActionMap = "Player";
            _input.notificationBehavior = PlayerNotifications.SendMessages;
            _editor = (MonoBehaviour)_player.AddComponent(editorType);
            _player.SetActive(true);
            Assert.AreEqual("Keyboard&Mouse", _input.currentControlScheme, "the player plays with the mouse");
        }

        public override void TearDown(){
            if (_player){
                Object.Destroy(_input.actions);
                Object.DestroyImmediate(_player);
            }

            base.TearDown();
        }

        private bool Destruct => (bool)_editor.GetType().GetField("destruct").GetValue(_editor);
        private bool Place => (bool)_editor.GetType().GetField("place").GetValue(_editor);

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
    }
}
