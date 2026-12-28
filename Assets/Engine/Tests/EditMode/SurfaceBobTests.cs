using Engine.Scripts.World.Collision;
using NUnit.Framework;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>The slow swing of the eye at the surface of a liquid (<see cref="SurfaceBob" />).</summary>
    [Category(TestAreas.Body)]
    public class SurfaceBobTests{
        private const float Fine = 1f / 1000f;

        // The eye of a body that rests at the surface is this far above it
        private const float EyeAboveSurface = 0.3f;

        private static SurfaceBob After(float seconds, float step = Fine){
            SurfaceBob bob = default;
            for (int i = 1; i <= (int)math.round(seconds / step); i++) bob.Advance(true, step);
            return bob;
        }

        [Test]
        public void Swings_SlowlyAndNeverAboveItsPlace(){
            SurfaceBob bob = default;
            float height = 0f, speed = 0f, lowest = 0f;
            int turns = 0;
            for (int i = 0; i < 20000; i++){
                bob.Advance(true, Fine);
                float now = (bob.Height - height) / Fine;
                Assert.That(bob.Height, Is.InRange(-SurfaceBob.Depth - 1e-5f, 0f));
                Assert.Less(math.abs(now), 0.25f, "slow");
                if (speed < 0f && now > 0f) turns++;
                lowest = math.min(lowest, bob.Height);
                (height, speed) = (bob.Height, now == 0f ? speed : now);
            }

            Assert.AreEqual(-SurfaceBob.Depth, lowest, 1e-3f, "all the way down");
            Assert.AreEqual(20f / SurfaceBob.Period, turns, 1f, "swings in 20 s");
            Assert.Greater(EyeAboveSurface - SurfaceBob.Depth, 0.15f, "the eye stays well above the surface");
        }

        [Test]
        public void IsTheSameAtEveryFrameRate([Values(5, 30, 60, 144)] int framesPerSecond, [Values(1, 3, 7)] int seconds){
            Assert.AreEqual(After(seconds).Height, After(seconds, 1f / framesPerSecond).Height, 1e-3f);
        }

        /// <summary>Stopped at any moment it comes back to its place softly, and stays there.</summary>
        [Test]
        public void EndsSoftly([Values(0.2f, 0.9f, 1.25f, 2f, 3.1f, 3.75f)] float seconds){
            SurfaceBob bob = After(seconds);
            float height = bob.Height;
            for (int i = 0; i < 1000; i++){
                bob.Advance(i is >= 200 and < 400, Fine); // stops, goes on for a moment and stops again
                Assert.Less(math.abs(bob.Height - height), 0.6f * Fine, $"no leap after {i} ms");
                height = bob.Height;
            }

            Assert.AreEqual(0f, bob.Height);
            Assert.IsFalse(bob.Moving);
            bob.Advance(true, 0.05f);
            Assert.AreEqual(0f, bob.Height, 1e-3f, "and begins again at its place");
        }
    }
}
