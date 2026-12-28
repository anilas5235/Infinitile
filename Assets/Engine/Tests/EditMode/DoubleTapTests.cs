using Engine.Scripts.Controls;
using NUnit.Framework;

namespace Engine.Tests.EditMode{
    /// <summary>The double tap that ends flying: quick, both presses short, and each press used once.</summary>
    [Category(TestAreas.UI)]
    public class DoubleTapTests{
        private DoubleTap _taps;

        [SetUp]
        public void SetUp(){
            _taps = default;
            _taps.Press(1.0);
        }

        /// <summary>A press for some time; whether its release ends a double tap.</summary>
        private bool Tap(double at, double held = 0.08){
            _taps.Press(at);
            return _taps.EndsWith(at + held);
        }

        [Test]
        public void TwoQuickTaps_Count([Values(0.1, 0.2, 0.34)] double apart, [Values(0.03, 0.19)] double held){
            Assert.IsFalse(Tap(10.0));
            Assert.IsTrue(Tap(10.0 + apart, held));
        }

        [Test]
        public void SlowTaps_NeverCount([Values(0.36, 0.5, 0.74, 2.0)] double apart){
            for (int i = 0; i < 20; i++) Assert.IsFalse(Tap(10.0 + i * apart), $"tap {i}");
        }

        [Test]
        public void HoldingTheKey_DoesNotCount(){
            Assert.IsFalse(Tap(10.0, 3.0), "one long press");
            Assert.IsFalse(Tap(20.0));
            Assert.IsFalse(Tap(20.2, 3.0), "a tap, then held to go on rising");
            Assert.IsFalse(Tap(23.3), "a tap right after it was held");
        }

        [Test]
        public void ASlowTapBefore_DoesNotSpoilIt(){
            Assert.IsFalse(Tap(10.0));
            Assert.IsFalse(Tap(10.6));
            Assert.IsTrue(Tap(10.8));
        }

        [Test]
        public void AfterASwitch_ItTakesTwoNewTaps(){
            Tap(10.0);
            Assert.IsTrue(Tap(10.2));
            _taps.Use();
            Assert.IsFalse(_taps.IsNew);
            Assert.IsFalse(Tap(10.4), "the third tap");
            Assert.IsFalse(_taps.IsNew);
            Assert.IsTrue(Tap(10.6), "the fourth");
            Assert.IsTrue(_taps.IsNew);
        }
    }
}
