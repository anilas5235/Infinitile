using Engine.Scripts.Commands;
using Engine.Scripts.Shots;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The view and picture commands on a fake player: pose (eye position, "~" relative to the eye, yaw and pitch
    ///     kept when left out, back), look, hud, and shots stop / status and a missing list.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class ShotCommandsTests{
        private static readonly Vector3 Feet = new(10.5f, 64f, -3.5f);
        private const float EyeHeight = 1.6f;

        private FakeView _view;
        private FakeHud _hud;
        private CommandConsole _console;

        [SetUp]
        public void SetUp(){
            _view = new FakeView{ Feet = Feet, Yaw = 30f, Pitch = 5f };
            _hud = new FakeHud();
            _console = new CommandConsole(CommandRegistry.CreateWithBuiltins()){ Player = _view };
            _console.SetService<ICommandHud>(_hud);
        }

        private static void Near(Vector3 expected, Vector3 actual, string message){
            Assert.Less(Vector3.Distance(expected, actual), 1e-3f, $"{message}: expected {expected}, was {actual}");
        }

        private string Last => _console.Lines.Count > 0 ? _console.Lines[^1].Text : null;

        [Test]
        public void Pose_PutsTheEye_AndTheView(){
            Assert.IsTrue(_console.Submit("pose 100 200.5 -50 90 20"), Last);
            Near(new Vector3(100.5f, 200.5f, -49.5f), _view.Eye, "whole x and z go to the block's middle, like tp");
            Assert.AreEqual(90f, _view.Yaw);
            Assert.AreEqual(20f, _view.Pitch);
            StringAssert.StartsWith("Eye at 100.5 200.5 -49.5", Last);
        }

        [Test]
        public void Pose_Relative_IsFromTheEye_AndKeepsTheLook(){
            Vector3 eye = _view.Eye;
            Assert.IsTrue(_console.Submit("pose ~ ~10 ~"), Last);
            Near(eye + Vector3.up * 10f, _view.Eye, "~ is the eye, not the feet");
            Assert.AreEqual(30f, _view.Yaw, "yaw kept");
            Assert.AreEqual(5f, _view.Pitch, "pitch kept");
        }

        [Test]
        public void Pose_Back_ReturnsToTheFeetBefore(){
            Assert.IsTrue(_console.Submit("pose 0 300 0"), Last);
            Assert.IsTrue(_console.Submit("back"), Last);
            Assert.AreEqual(Feet, _view.Feet);
        }

        [Test]
        public void Pose_OutsideTheWorld_Fails(){
            Assert.IsFalse(_console.Submit("pose 0 2000 0"));
            Assert.AreEqual(Feet, _view.Feet);
        }

        [Test]
        public void Look_TurnsOnly(){
            Vector3 eye = _view.Eye;
            Assert.IsTrue(_console.Submit("look 450 -10"), Last);
            Assert.AreEqual(450f, _view.Yaw);
            Assert.AreEqual(-10f, _view.Pitch);
            Near(eye, _view.Eye, "look does not move the eye");
            Assert.AreEqual("Looking yaw 90 pitch -10.", Last);
            Assert.IsTrue(_console.Submit("look"), Last);
            Assert.AreEqual("Looking yaw 90 pitch -10.", Last);
        }

        [Test]
        public void Hud_OnOff_AndShows(){
            Assert.IsTrue(_console.Submit("hud off"));
            Assert.IsFalse(_hud.Visible);
            Assert.AreEqual("HUD off.", Last);
            Assert.IsTrue(_console.Submit("hud"));
            Assert.AreEqual("HUD off.", Last);
            Assert.IsTrue(_console.Submit("hud on"));
            Assert.IsTrue(_hud.Visible);
        }

        [Test]
        public void Shots_StopAndStatus_WithoutARun(){
            Assert.IsFalse(_console.Submit("shots stop"));
            Assert.AreEqual("No shot run is going.", Last);
            Assert.IsTrue(_console.Submit("shots status"));
            StringAssert.StartsWith("Shots: ", Last);
        }

        [Test]
        public void Shots_UnknownList_Fails(){
            Assert.IsFalse(_console.Submit("shots no-such-list"));
            Assert.AreEqual("There is no shot list 'no-such-list'.", Last);
        }

        [Test]
        public void ViewCommands_WithoutAView_Fail(){
            CommandConsole bare = new(CommandRegistry.CreateWithBuiltins());
            Assert.IsFalse(bare.Submit("pose 1 2 3"));
            Assert.IsFalse(bare.Submit("look 10"));
            Assert.IsFalse(bare.Submit("hud off"));
            Assert.IsFalse(bare.Submit("shot"));
        }

        /// <summary>A player whose eye is <see cref="EyeHeight" /> over its feet; no camera.</summary>
        private sealed class FakeView : ICommandPlayer, ICommandView{
            public Vector3 Feet;
            public Vector3 Position => Feet;

            public void Teleport(Vector3 feet){
                Feet = feet;
            }

            public Vector3 Eye => Feet + Vector3.up * EyeHeight;
            public float Yaw{ get; set; }
            public float Pitch{ get; set; }
            public float MaxPitch => 80f;
            public Camera Camera => null;
            public bool Released => true;

            public void SetView(Vector3 eye, float yaw, float pitch){
                Feet = eye - Vector3.up * EyeHeight;
                Yaw = yaw;
                Pitch = Mathf.Clamp(pitch, -MaxPitch, MaxPitch);
            }
        }

        private sealed class FakeHud : ICommandHud{
            public bool Visible{ get; set; } = true;
            public void CloseConsole(){ }
        }
    }
}
