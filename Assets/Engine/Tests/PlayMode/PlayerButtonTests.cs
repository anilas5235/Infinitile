using System.Reflection;
using Engine.Scripts.Diagnostics;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The player's held buttons (break, place, sprint, jump, crouch) act only while they are held. A press that
    ///     ends without a release, as when a device is reset because the window lost focus or the player's actions
    ///     are switched off, lets go of them. The block editor also lets go of a press held while it is off (the hold
    ///     after a teleport), and a press while it is off does not count once it is on again. It runs on the test player
    ///     of <see cref="PlayerButtonRig" />; no frame passes. The device reset the tests send is still the real cancel
    ///     path. What a press does to the world is tested in <see cref="BreakPlacePaceTests" />.
    /// </summary>
    public class PlayerButtonTests{
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private PlayerButtonRig _rig;
        private MonoBehaviour _editor, _walking, _flying, _modes;

        [SetUp]
        public void SetUp(){
            AutomatedRun.Active = true; // the player's own keys and hold or toggle stay out of the tests
            _rig = new PlayerButtonRig(rig => {
                _editor = rig.AddGameComponent<Player.VoxelEditor>();
                _walking = rig.AddGameComponent<Player.WalkingController>();
                _flying = rig.AddGameComponent<Player.FlyController>();
                _modes = rig.AddGameComponent<Player.PlayerControllerManager>();
            });
        }

        [TearDown]
        public void TearDown(){
            _rig?.Dispose();
            _rig = null;
        }

        private void Press(int bit) => _rig.Press(bit);
        private void Release(int bit) => _rig.Release(bit);
        private void ResetDevice() => _rig.ResetDevice();

        private static bool Flag(MonoBehaviour component, string field){
            FieldInfo info = component.GetType().GetField(field, Members);
            Assert.IsNotNull(info, $"{component.GetType().Name}.{field}");
            return (bool)info.GetValue(component);
        }

        private bool Held(string property){
            PropertyInfo info = _editor.GetType().GetProperty(property, Members);
            Assert.IsNotNull(info, $"VoxelEditor.{property}");
            return (bool)info.GetValue(_editor);
        }

        private bool Breaking => Held("Breaking");
        private bool Placing => Held("Placing");

        [Test]
        public void ClickAndRelease_BreaksWhileHeld(){
            Press(PlayerButtonTestState.Attack);
            Assert.IsTrue(Breaking, "a held attack breaks");
            Release(PlayerButtonTestState.Attack);
            Assert.IsFalse(Breaking, "a released attack stops breaking");
        }

        [Test]
        public void PressWithoutRelease_DeviceReset_StopsBreakingAndPlacing(){
            Press(PlayerButtonTestState.Attack);
            Assert.IsTrue(Breaking, "a held button breaks");
            ResetDevice();
            Assert.IsFalse(Breaking, "a cancelled attack keeps breaking");

            Press(PlayerButtonTestState.Place);
            Assert.IsTrue(Placing, "a held button places");
            ResetDevice();
            Assert.IsFalse(Placing, "a cancelled place keeps placing");
        }

        [Test]
        public void BothButtons_BreakingWins_AndPlacingNeedsANewPress(){
            Press(PlayerButtonTestState.Place);
            Press(PlayerButtonTestState.Attack);
            Assert.IsTrue(Breaking && !Placing, "breaking lets go of the held place button");
            Release(PlayerButtonTestState.Attack);
            Assert.IsFalse(Placing, "placing goes on by itself after breaking");
            Release(PlayerButtonTestState.Place);

            Press(PlayerButtonTestState.Attack);
            Press(PlayerButtonTestState.Place);
            Assert.IsTrue(Breaking && !Placing, "a place press while breaking counts");
            Release(PlayerButtonTestState.Attack);
            Assert.IsFalse(Placing);
            Release(PlayerButtonTestState.Place);
            Press(PlayerButtonTestState.Place);
            Assert.IsTrue(Placing, "a new press places again");
        }

        [Test]
        public void PressWithoutRelease_InputSwitchedOff_StopsBreaking(){
            Press(PlayerButtonTestState.Attack);
            _rig.Input.DeactivateInput();
            Assert.IsFalse(Breaking, "breaking goes on after the player's input was switched off");
            _rig.Input.ActivateInput();
            Release(PlayerButtonTestState.Attack);
            Assert.IsFalse(Breaking);
        }

        [Test]
        public void PressHeldThroughDisable_DoesNotBreakOnceEnabled(){
            Press(PlayerButtonTestState.Attack);
            _editor.enabled = false; // as the PlayerManager holds the player after a teleport
            _editor.enabled = true;
            Assert.IsFalse(Breaking, "a press from before the hold breaks after it");

            Release(PlayerButtonTestState.Attack);
            _editor.enabled = false;
            Press(PlayerButtonTestState.Attack);
            _editor.enabled = true;
            Assert.IsFalse(Breaking, "a press during the hold breaks after it");
            Release(PlayerButtonTestState.Attack);
            Press(PlayerButtonTestState.Attack);
            Assert.IsTrue(Breaking, "a new press breaks again");
        }

        [Test]
        public void MoveButtons_PressWithoutRelease_DeviceReset_LetGo(){
            Press(PlayerButtonTestState.Sprint);
            Press(PlayerButtonTestState.Jump);
            Press(PlayerButtonTestState.Crouch);
            Assert.IsTrue(Flag(_walking, "_sprintInput") && Flag(_walking, "_jumpInput") && Flag(_walking, "_sneakInput"), "walking: sprint, jump and sneak held");
            Assert.IsTrue(Flag(_flying, "_sprintInput") && Flag(_flying, "_jumpInput") && Flag(_flying, "_crouchInput"),
                "flying: sprint, ascend and descend held");
            Assert.IsTrue(Flag(_modes, "_crouchPressed"), "crouch held");

            ResetDevice();
            Assert.IsFalse(Flag(_walking, "_sprintInput"), "walking keeps sprinting");
            Assert.IsFalse(Flag(_walking, "_jumpInput"), "walking keeps jumping");
            Assert.IsFalse(Flag(_walking, "_sneakInput"), "walking keeps sneaking");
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
            Press(PlayerButtonTestState.Crouch);
            Assert.IsTrue(Flag(_walking, "_sneakInput"), "a held sneak key");
            Release(PlayerButtonTestState.Crouch);
            Assert.IsFalse(Flag(_walking, "_sneakInput"), "a released sneak key");
        }
    }
}
