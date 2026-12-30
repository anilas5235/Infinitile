using Engine.Scripts.Jobs.Core;
using NUnit.Framework;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>Priority ordering, Focus and vertical view directions.</summary>
    [Category(TestAreas.Engine)]
    public class PriorityUtilTests{
        private static PriorityUtil.Focus LookingForward(){
            return new PriorityUtil.Focus(int3.zero, new float3(0, 0, 1));
        }

        private static float Prio(int3 position, PriorityUtil.Focus focus){
            return PriorityUtil.DistPriority(ref position, ref focus);
        }

        private static float Prio(int2 position, PriorityUtil.Focus focus){
            return PriorityUtil.DistPriority(ref position, ref focus);
        }

        #region Eviction priority

        [Test]
        public void EvictionPriority_IgnoresViewDirection(){
            // Eviction must not weight chunks behind the player x5.
            PriorityUtil.Focus focus = LookingForward();
            int3 behind = new(0, 0, -3);
            int3 front = new(0, 0, 3);
            int3 far = new(0, 0, 6);
            Assert.AreEqual(PriorityUtil.EvictionPriority(ref behind, ref focus), PriorityUtil.EvictionPriority(ref front, ref focus));
            Assert.Greater(PriorityUtil.EvictionPriority(ref behind, ref focus), PriorityUtil.EvictionPriority(ref far, ref focus),
                "the farther chunk must have the lower (first dequeued) priority");

            int2 behind2 = new(0, -3);
            int2 front2 = new(0, 3);
            int2 far2 = new(0, 6);
            Assert.AreEqual(PriorityUtil.EvictionPriority(ref behind2, ref focus), PriorityUtil.EvictionPriority(ref front2, ref focus));
            Assert.Greater(PriorityUtil.EvictionPriority(ref behind2, ref focus), PriorityUtil.EvictionPriority(ref far2, ref focus));
        }

        [Test]
        public void EvictionPriority_RanksBySquareRing(){
            // The loaded areas are squares: the corner of ring 8 (8·√2 ≈ 11.3 away) must stay before anything in ring 9
            // or 10, or the corners are evicted and regenerated over and over.
            PriorityUtil.Focus focus = LookingForward();
            int2 corner = new(8, -8);
            int2 axisOutside = new(0, 9);
            int2 axisFarther = new(10, 0);
            float cornerPrio = PriorityUtil.EvictionPriority(ref corner, ref focus);
            Assert.Greater(cornerPrio, PriorityUtil.EvictionPriority(ref axisOutside, ref focus));
            Assert.Greater(PriorityUtil.EvictionPriority(ref axisOutside, ref focus),
                PriorityUtil.EvictionPriority(ref axisFarther, ref focus));

            // Within a ring the straight-line distance breaks the tie: the corner goes first.
            int2 axisSameRing = new(8, 0);
            Assert.Greater(PriorityUtil.EvictionPriority(ref axisSameRing, ref focus), cornerPrio);

            int3 corner3 = new(5, 5, -5);
            int3 axisOutside3 = new(0, 6, 0);
            Assert.Greater(PriorityUtil.EvictionPriority(ref corner3, ref focus),
                PriorityUtil.EvictionPriority(ref axisOutside3, ref focus));

            int3 origin = int3.zero;
            Assert.AreEqual(0f, PriorityUtil.EvictionPriority(ref origin, ref focus));
        }

        #endregion

        #region Priority ordering

        [Test]
        public void DistPriority_CloserIsLowerValue(){
            PriorityUtil.Focus focus = LookingForward();
            Assert.AreEqual(0f, Prio(int3.zero, focus));
            Assert.Less(Prio(new int3(0, 0, 1), focus), Prio(new int3(0, 0, 5), focus));
            Assert.Less(Prio(new int3(1, 0, 0), focus), Prio(new int3(3, 0, 0), focus));
            Assert.Less(Prio(new int3(0, 1, 0), focus), Prio(new int3(0, 4, 0), focus));

            Assert.AreEqual(0f, Prio(int2.zero, focus));
            Assert.Less(Prio(new int2(0, 1), focus), Prio(new int2(0, 5), focus));
            Assert.Less(Prio(new int2(1, 0), focus), Prio(new int2(3, 0), focus));
        }

        [Test]
        public void DistPriority_InViewDirectionRanksBeforeBehind(){
            PriorityUtil.Focus focus = LookingForward();
            Assert.Less(Prio(new int3(0, 0, 5), focus), Prio(new int3(0, 0, -5), focus));
            Assert.Less(Prio(new int3(0, 0, 5), focus), Prio(new int3(5, 0, 0), focus), "ahead before sideways");
            Assert.Less(Prio(new int3(5, 0, 0), focus), Prio(new int3(0, 0, -5), focus), "sideways before behind");
            Assert.Less(Prio(new int2(0, 5), focus), Prio(new int2(0, -5), focus));
            Assert.Less(Prio(new int2(0, 5), focus), Prio(new int2(5, 0), focus));
        }

        [Test]
        public void Focus_EqualityAndHashCode(){
            PriorityUtil.Focus a = new(new int3(1, 2, 3), new float3(0, 0, 1));
            PriorityUtil.Focus b = new(new int3(1, 2, 3), new float3(0, 0, 1));
            PriorityUtil.Focus quantisedSame = new(new int3(1, 2, 3), new float3(0.1f, 0.05f, 5f));
            PriorityUtil.Focus otherPos = new(new int3(1, 2, 4), new float3(0, 0, 1));
            PriorityUtil.Focus otherDir = new(new int3(1, 2, 3), new float3(1, 0, 0));

            Assert.IsTrue(a.Equals(b));
            Assert.IsTrue(a.Equals((object)b));
            Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
            Assert.IsTrue(a.Equals(quantisedSame), "forward is quantised to 45 degree steps");
            Assert.AreEqual(a.GetHashCode(), quantisedSame.GetHashCode());
            Assert.IsFalse(a.Equals(otherPos));
            Assert.IsFalse(a.Equals(otherDir));
            Assert.IsFalse(a.Equals(null));
        }

        #endregion

        #region Vertical forward

        [Test]
        public void DistPriority2D_VerticalForward_GivesFinitePriorities(){
            // Forward (0, ±1, 0) has xz = (0, 0); the 2D overload must not produce NaN.
            PriorityUtil.Focus up = new(int3.zero, new float3(0, 1, 0));
            PriorityUtil.Focus down = new(int3.zero, new float3(0, -1, 0));
            int2 position = new(3, 4);
            Assert.IsTrue(float.IsFinite(Prio(position, up)), $"up: {Prio(position, up)}");
            Assert.IsTrue(float.IsFinite(Prio(position, down)), $"down: {Prio(position, down)}");
            Assert.Less(Prio(new int2(1, 0), up), Prio(new int2(5, 0), up), "closer still ranks first");
        }

        [Test]
        public void DistPriority3D_VerticalForward_GivesFinitePriorities(){
            PriorityUtil.Focus up = new(int3.zero, new float3(0, 1, 0));
            int3 position = new(3, 4, 5);
            Assert.IsTrue(float.IsFinite(Prio(position, up)));
            Assert.Less(Prio(new int3(0, 2, 0), up), Prio(new int3(0, -2, 0), up), "looking up: above ranks before below");
        }

        #endregion
    }
}
