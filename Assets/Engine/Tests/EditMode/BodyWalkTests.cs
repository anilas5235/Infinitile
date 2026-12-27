using Engine.Scripts.World.Collision;
using NUnit.Framework;
using Unity.Mathematics;
using static Engine.Tests.EditMode.BodyWorld;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Walking with gravity and jumps (<see cref="BodyWalk" />) with the player's numbers: how high a jump is and what it
    ///     reaches is the same at every frame rate and through a long hitch.
    /// </summary>
    [Category(TestAreas.Player)]
    public class BodyWalkTests{
        private const float Gravity = -25f, Jump = 1.25f, Speed = 6f;
        private BodyWorld _world;
        private BodyWalk _walk;
        private float3 _feet;

        [SetUp]
        public void SetUp(){
            _world = new BodyWorld();
            _walk = new BodyWalk{ Grounded = true };
            _feet = new float3(-2f, Floor, 0.5f);
        }

        [TearDown]
        public void TearDown(){
            _world.Dispose();
        }

        private BodyMoveResult Frame(float time, float2 speed, bool jump){
            BodyMoveResult move = _walk.Walk(ref _world.World, _world.Shapes, _feet, speed, jump, Jump, Gravity, time, Player);
            _feet = move.Feet;
            Assert.Less(_world.Depth(_feet, Player), VoxelBoxMover.Tolerance + 1e-3f, $"in a block at {_feet}");
            return move;
        }

        /// <summary>Jumps once, walking along +x, until the body stands again; the highest point over the start.</summary>
        private float JumpAlong(float speed, float frame, float hitchAt = -1f){
            float top = 0f, start = _feet.y, time = 0f;
            bool jump = true;
            do{
                float length = hitchAt >= 0f && time <= hitchAt && time + frame > hitchAt ? 0.25f : frame;
                Frame(length, new float2(speed, 0f), jump);
                jump = false;
                top = math.max(top, _feet.y - start);
                time += length;
            } while (!_walk.Grounded && time < 5f);

            Assert.IsTrue(_walk.Grounded, "landed");
            return top;
        }

        [Test]
        public void Jump_IsEquallyHighAtEveryFrameRate([Values(30, 50, 60, 120, 144, 500)] int framesPerSecond){
            float top = JumpAlong(0f, 1f / framesPerSecond);
            // Between two frames the highest point is missed by at most g/8 of the frame squared
            Assert.AreEqual(Jump, top, 0.125f * 25f / (framesPerSecond * framesPerSecond) + 1e-3f);
            Assert.AreEqual(Floor, _feet.y, 1e-4f);
        }

        [Test]
        public void Jump_ReachesOneBlock_NotOneAndAHalf([Values(10, 20, 60, 144, 500)] int framesPerSecond, [Values] bool hitch){
            float at = hitch ? 0.1f : -1f;
            _world.Fill(new int3(-1, Floor, 0), new int3(30, Floor, 0), Stone);
            JumpAlong(Speed, 1f / framesPerSecond, at);
            Assert.AreEqual(Floor + 1f, _feet.y, 1e-4f, "on the block");

            _feet = new float3(-2f, Floor, 0.5f);
            _world.Fill(new int3(-1, Floor + 1, 0), new int3(30, Floor + 1, 0), Slab);
            JumpAlong(Speed, 1f / framesPerSecond, at);
            Assert.AreEqual(Floor, _feet.y, 1e-4f, "in front of a block and a half");
            Assert.AreEqual(-1.3f, _feet.x, 1e-3f);
        }

        [Test]
        public void OneJump_NotUpTwoSteps(){
            // Steps of a block each: one jump takes one
            _world.Fill(new int3(-1, Floor, 0), new int3(30, Floor, 0), Stone);
            _world.Fill(new int3(0, Floor + 1, 0), new int3(30, Floor + 1, 0), Stone);
            JumpAlong(Speed, 1f / 60f);
            Assert.AreEqual(Floor + 1f, _feet.y, 1e-4f);
        }

        [Test]
        public void Walking_IsEquallyFastAtEveryFrameRate([Values(20, 60, 144)] int framesPerSecond){
            for (int i = 0; i < framesPerSecond; i++){
                Frame(1f / framesPerSecond, new float2(Speed, 0f), false);
                Assert.IsTrue(_walk.Grounded);
            }

            Assert.AreEqual(-2f + Speed, _feet.x, 1e-2f);
            Assert.AreEqual(Floor, _feet.y, 1e-4f);
        }

        /// <summary>
        ///     A second into a slab and a stair at every frame rate and angle to the edge: a way per frame shorter than the
        ///     tolerance must still climb.
        /// </summary>
        [Test]
        public void Step_IsClimbedAtEveryFrameRate([Values(30, 60, 144, 300, 500, 1000)] int framesPerSecond, [Values(0, 45, 75, 85)] int degrees){
            Climb(framesPerSecond, degrees, 0);
        }

        // Flatter angles than that move less per frame than a float can hold out there
        [Test]
        public void Step_IsClimbedFarFromTheCentre([Values(30, 144, 300, 500)] int framesPerSecond, [Values(0, 45)] int degrees,
            [Values(-50000, 100000)] int far){
            Climb(framesPerSecond, degrees, far);
        }

        private void Climb(int framesPerSecond, int degrees, int far){
            _world.Fill(new int3(far, Floor, -12), new int3(far + 12, Floor, 12), degrees == 45 ? Stair : Slab);
            float height = degrees == 45 ? 1f : 0.5f;
            _feet = new float3(far - 0.4f, Floor, 0.5f);
            math.sincos(math.radians(degrees), out float along, out float into);
            for (int i = 0; i < framesPerSecond; i++) Frame(1f / framesPerSecond, new float2(into, along) * Speed, false);
            Assert.AreEqual(Floor + height, _feet.y, 1e-3f, $"up on it, at {_feet}");
        }

        [Test]
        public void WalkingAlongAStep_DoesNotClimbIt(){
            _world.Fill(new int3(0, Floor, -12), new int3(3, Floor, 12), Slab);
            _feet = new float3(-0.3f, Floor, 0.5f);
            for (int i = 0; i < 60; i++) Frame(1f / 60f, new float2(Speed * 4e-8f, Speed), false);
            Assert.AreEqual(Floor, _feet.y, 1e-4f);
            Assert.AreEqual(6.5f, _feet.z, 1e-2f);
        }

        [Test]
        public void Ceiling_EndsTheJump(){
            _world.Fill(new int3(-4, Floor + 2, -2), new int3(2, Floor + 2, 2), Stone);
            int frames = 0;
            bool jump = true;
            do{
                BodyMoveResult move = Frame(1f / 120f, float2.zero, jump);
                jump = false;
                if (move.HitCeiling) Assert.LessOrEqual(_walk.VerticalSpeed, 0f, "falls again at once");
                frames++;
            } while (!_walk.Grounded && frames < 100);

            Assert.Less(frames, 25, "back down in about a fifth of a second");
        }

        [Test]
        public void WalkingOffAnEdge_FallsWithoutSpeedFromBefore(){
            _world.Fill(new int3(-5, Floor, -2), new int3(-2, Floor + 3, 2), Stone);
            _feet = new float3(-2.5f, Floor + 4f, 0.5f);
            float time = 0f;
            while (_walk.Grounded) Frame(1f / 60f, new float2(Speed, 0f), false);
            float edge = _feet.y;
            while (!_walk.Grounded && time < 3f){
                Frame(1f / 60f, float2.zero, false);
                time += 1f / 60f;
            }

            Assert.Greater(edge, Floor + 3.9f);
            Assert.AreEqual(math.sqrt(2f * 4f / 25f), time, 0.04f, "the time a fall of 4 blocks takes");
            Assert.AreEqual(Floor, _feet.y, 1e-4f);
        }

        [Test]
        public void VoxelsNotLoaded_TheBodyWaits(){
            _world.World.LoadedTo = -10;
            _walk = new BodyWalk{ VerticalSpeed = -3f };
            BodyMoveResult move = Frame0(1f);
            Assert.IsTrue(move.Waiting);
            Assert.AreEqual(new float3(-2f, Floor, 0.5f), move.Feet);
            Assert.AreEqual(-3f, _walk.VerticalSpeed, "no speed gained while it waits");
        }

        private BodyMoveResult Frame0(float time){
            return _walk.Walk(ref _world.World, _world.Shapes, _feet, float2.zero, false, Jump, Gravity, time, Player);
        }
    }
}
