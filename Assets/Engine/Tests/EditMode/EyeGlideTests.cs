using Engine.Scripts.World.Collision;
using NUnit.Framework;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The way of the eye between two stances (<see cref="EyeGlide" />): soft at both ends, the same up and down and at
    ///     every frame rate, and without a jerk where it turns round.
    /// </summary>
    [Category(TestAreas.Body)]
    public class EyeGlideTests{
        private const float Upright = 1.7f, Sneaking = 1.4f, Lying = 0.4f, Fine = 1f / 4000f;

        private static EyeGlide At(float height){
            EyeGlide eye = default;
            eye.Set(height);
            return eye;
        }

        private static EyeGlide After(float seconds, float from, float to){
            EyeGlide eye = At(from);
            eye.To(to, EyeGlide.LyingTime);
            eye.Advance(seconds);
            return eye;
        }

        [Test]
        public void StartsAndEndsSoftly_AndIsTheSameUpAndDown(){
            const float time = EyeGlide.LyingTime;
            Assert.AreEqual(Upright, After(0f, Upright, Lying).Height);
            Assert.AreEqual(1.05f, After(0.5f * time, Upright, Lying).Height, 1e-4f, "half the way in half the time");
            Assert.Less(Upright - After(0.1f * time, Upright, Lying).Height, 0.04f, "a soft start");
            Assert.Less(After(0.9f * time, Upright, Lying).Height - Lying, 0.04f, "a soft end");
            Assert.IsTrue(After(0.99f * time, Upright, Lying).Moving);
            Assert.IsFalse(After(time, Upright, Lying).Moving);
            Assert.AreEqual(Lying, After(time, Upright, Lying).Height);
            for (float t = 0f; t < time; t += 0.01f)
                Assert.AreEqual(Upright - After(t, Upright, Lying).Height, After(t, Lying, Upright).Height - Lying, 1e-5f, $"after {t} s");
        }

        [Test]
        public void IsTheSameAtEveryFrameRate([Values(7, 30, 60, 144, 500)] int framesPerSecond){
            EyeGlide eye = At(Upright);
            eye.To(Lying, EyeGlide.LyingTime);
            for (int frame = 1; frame <= framesPerSecond; frame++){
                eye.Advance(1f / framesPerSecond);
                Assert.AreEqual(After((float)frame / framesPerSecond, Upright, Lying).Height, eye.Height, 1e-4f, $"frame {frame}");
            }
        }

        /// <summary>Changed at any moment, once and a second time: no leap, no jerk, and never beyond the two heights.</summary>
        [Test]
        public void TurnsRoundSoftly([Values(0.02f, 0.06f, 0.125f, 0.2f, 0.245f)] float first, [Values(0.03f, 0.1f, 0.24f)] float second,
            [Values(Upright, Sneaking)] float back){
            EyeGlide eye = At(Upright);
            eye.To(Lying, EyeGlide.LyingTime);
            float height = Upright, speed = 0f;
            int turned = (int)math.round(first / Fine), again = turned + (int)math.round(second / Fine);
            for (int i = 0; i < 4000; i++){
                if (i == turned) eye.To(back, EyeGlide.LyingTime);
                if (i == again) eye.To(Upright, EyeGlide.LyingTime);
                eye.Advance(Fine);
                float now = (eye.Height - height) / Fine;
                Assert.Less(math.abs(now), 9f, $"speed after {i * Fine} s");
                Assert.Less(math.abs(now - speed), 0.2f, $"change of the speed after {i * Fine} s");
                Assert.That(eye.Height, Is.InRange(Lying - 1e-3f, Upright + 1e-3f));
                (height, speed) = (eye.Height, now);
            }

            Assert.AreEqual(Upright, eye.Height);
            Assert.IsFalse(eye.Moving);
        }

        /// <summary>The feet are moved under the eye: it stays where it is and goes on to its new place.</summary>
        [Test]
        public void Raise_KeepsTheEyeInItsPlace(){
            EyeGlide eye = At(Lying);
            eye.Raise(-1.1f);
            eye.To(Upright, EyeGlide.LyingTime);
            Assert.AreEqual(Lying + 1.1f, eye.Height, 1e-6f);
            float before = eye.Height;
            for (int i = 0; i < 100; i++){
                eye.Advance(0.003f);
                Assert.GreaterOrEqual(eye.Height, before, "straight to it");
                before = eye.Height;
            }

            Assert.AreEqual(Upright, eye.Height);
        }

        /// <summary>The feet go down under an eye that is still on its way down: seen from outside it turns round without a jerk.</summary>
        [Test]
        public void Raise_OnTheWay_KeepsItsSpeed([Values(0.05f, 0.125f, 0.2f)] float after, [Values(-1.1f, -0.4f)] float feet){
            EyeGlide eye = After(after, Upright, Lying);
            float height = eye.Height, speed = (After(after + Fine, Upright, Lying).Height - height) / Fine;
            eye.Raise(feet);
            eye.To(Upright, EyeGlide.LyingTime);
            while (eye.Moving){
                eye.Advance(Fine);
                float now = (eye.Height + feet - height) / Fine;
                Assert.Less(math.abs(now - speed), 0.35f, $"change of the speed at {eye.Height}");
                (height, speed) = (eye.Height + feet, now);
            }

            Assert.AreEqual(Upright, eye.Height);
        }
    }
}
