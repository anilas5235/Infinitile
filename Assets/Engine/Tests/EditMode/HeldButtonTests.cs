using System.Collections.Generic;
using Engine.Scripts.Utils;
using NUnit.Framework;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The pace of the held break and place buttons: every press acts at once, a held one goes on at its interval at
    ///     every frame rate, at most once per frame and without catching up.
    /// </summary>
    [Category(TestTiers.Smoke)]
    [Category(TestAreas.Player)]
    public class HeldButtonTests{
        private const double Interval = 0.2;

        /// <summary>Holds the button for some seconds and gives the times at which it acted.</summary>
        private static List<double> Hold(HeldButton button, double frame, double seconds, double from = 0){
            List<double> times = new();
            for (int i = 0; i * frame < seconds; i++){
                double now = from + i * frame;
                if (!button.Due(now)) continue;
                button.Tried(true, now, frame);
                times.Add(now);
            }

            return times;
        }

        [TestCase(20)]
        [TestCase(30)]
        [TestCase(60)]
        [TestCase(75)]
        [TestCase(144)]
        [TestCase(1000)]
        public void Held_ActsAtOnceThenAtItsInterval_AtEveryFrameRate(int framesPerSecond){
            HeldButton button = new(Interval);
            button.Press();
            double frame = 1.0 / framesPerSecond;
            List<double> times = Hold(button, frame, 10.1);
            Assert.AreEqual(51, times.Count, "one at once and five in every second");
            for (int i = 0; i < times.Count; i++)
                Assert.That(times[i], Is.InRange(i * Interval - 1e-6, i * Interval + frame + 1e-6), $"action {i}");
        }

        [TestCase(20)]
        [TestCase(60)]
        [TestCase(144)]
        [TestCase(1000)]
        public void Held_WaitsLongerAfterTheFirst_OncePerPress(int framesPerSecond){
            const double interval = 0.15, first = 0.25;
            HeldButton button = new(interval, first);
            double frame = 1.0 / framesPerSecond;
            for (int press = 0; press < 2; press++){
                button.Press();
                List<double> times = Hold(button, frame, 3.02, press * 10);
                Assert.AreEqual(20, times.Count);
                for (int i = 1; i < times.Count; i++){
                    double due = press * 10 + first + (i - 1) * interval;
                    Assert.That(times[i], Is.InRange(due - 1e-6, due + frame + 1e-6), $"action {i}");
                }

                button.Release();
            }

            // Without a target for a while: it goes on at once and at its usual pace
            button.Press();
            button.Tried(true, 20, 0.01);
            Assert.IsFalse(button.Due(20.24));
            button.Tried(false, 20.251, 0.01);
            button.Tried(true, 21, 0.01);
            Assert.IsFalse(button.Due(21.14));
            Assert.IsTrue(button.Due(21.151), "the long pause comes again within a press");
        }

        [Test]
        public void ShortClick_BetweenTwoFrames_ActsOnce(){
            HeldButton button = new(Interval);
            button.Press();
            button.Release();
            Assert.IsTrue(button.Due(0), "the click is not lost");
            button.Tried(true, 0, 0.01);
            Assert.IsFalse(button.Due(0.01) || button.Due(10), "a released button goes on");
        }

        [Test]
        public void ShortClick_WithoutATarget_IsOver(){
            HeldButton button = new(Interval);
            button.Press();
            button.Release();
            button.Tried(false, 0, 0.01);
            Assert.IsFalse(button.Due(0.01), "a click into the air acts later");
        }

        [Test]
        public void EveryPress_ActsAtOnce(){
            HeldButton button = new(Interval);
            for (int i = 0; i < 10; i++){
                double now = i * 0.02;
                button.Press();
                Assert.IsFalse(button.Acted, "the press before counts");
                Assert.IsTrue(button.Due(now), $"click {i} waits for the pace of a held button");
                button.Tried(true, now, 0.01);
                Assert.IsFalse(button.Due(now + 0.01));
                button.Release();
            }
        }

        [Test]
        public void Held_WithoutATarget_TriesEveryFrame_AndStartsItsPaceThen(){
            HeldButton button = new(Interval);
            button.Press();
            for (int i = 0; i < 100; i++){
                Assert.IsTrue(button.Due(i * 0.01));
                button.Tried(false, i * 0.01, 0.01);
            }

            button.Tried(true, 1, 0.01);
            Assert.IsFalse(button.Due(1.19), "the time without a target is made up for");
            Assert.IsTrue(button.Due(1.2001));

            // The same when the target is gone in between
            for (int i = 0; i < 10; i++) button.Tried(false, 1.21 + i * 0.01, 0.01);
            button.Tried(true, 1.31, 0.01);
            Assert.IsFalse(button.Due(1.5));
            Assert.IsTrue(button.Due(1.5101));
        }

        [Test]
        public void LongFrame_IsNotCaughtUp(){
            HeldButton button = new(Interval);
            button.Press();
            button.Tried(true, 0, 0.01);
            Assert.IsTrue(button.Due(2));
            button.Tried(true, 2, 2);
            Assert.IsFalse(button.Due(2.01), "a long frame is caught up");
            Assert.IsFalse(button.Due(2.19));
            Assert.IsTrue(button.Due(2.2001));
        }

        [Test]
        public void Cancel_ForgetsThePress(){
            HeldButton button = new(Interval);
            button.Press();
            button.Cancel();
            Assert.IsFalse(button.Held || button.Due(0) || button.Due(10));
        }
    }
}
