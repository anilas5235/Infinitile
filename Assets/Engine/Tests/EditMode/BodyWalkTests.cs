using System.Collections.Generic;
using Engine.Scripts.World.Collision;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Engine.Tests.EditMode{
    using static BodyWorld; // in here, or the namespace Player hides BodyWorld.Player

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

        // ── In a liquid ──────────────────────────────────────────────────────

        private void Swim(float time, in BodySwim swim, in BodyBox body){
            _feet = _walk.Walk(ref _world.World, _world.Shapes, _feet, swim.Speed.xz, false, Jump, Gravity, time, body, false, swim).Feet;
        }

        /// <summary>From rest to a speed along the exact curve: the way after a second is the same however it is cut.</summary>
        [Test]
        public void Swimming_IsEquallyFarAtEveryFrameRate([Values(1, 7, 30, 60, 144, 500)] int framesPerSecond, [Values] bool lava){
            _world.Fill(new int3(-4, Floor - 12, -2), new int3(8, Floor - 1, 2), lava ? Lava : Water);
            float3 start = new(-2f, Floor - 6f, 0.5f), speed = new(3f, -2f, 0.5f);
            _feet = start;
            _walk = default;
            for (int i = 0; i < framesPerSecond; i++) Swim(1f / framesPerSecond, new BodySwim{ Speed = speed }, Player);
            float3 expected = start + speed * (lava ? 0.5f : 1f) * (1f - (1f - math.exp(-BodyWalk.Drag)) / BodyWalk.Drag);
            Assert.Less(math.cmax(math.abs(expected - _feet)), 2e-3f, $"expected {expected}, was {_feet}");
            Assert.IsTrue(_walk.Swims);
        }

        [Test]
        public void Rising_ItRestsAtTheSurface([Values(1, 7, 30, 60, 144, 500)] int framesPerSecond, [Values] BodyStance stance){
            _world.Fill(new int3(-4, Floor - 8, -2), new int3(2, Floor - 1, 2), Water);
            BodyBox body = Sizes.Of(stance);
            _feet = new float3(-2f, Floor - 6f, 0.5f);
            _walk = default;
            float top = float.MinValue;
            for (int i = 0; i < 5 * framesPerSecond; i++){
                Swim(1f / framesPerSecond, new BodySwim{ Speed = new float3(0f, 3f, 0f) }, body);
                top = math.max(top, _feet.y);
            }

            float rest = Floor - 0.1f - BodyWalk.RestDepth(body);
            Assert.AreEqual(rest, _feet.y, 1e-2f);
            Assert.Less(top, rest + 0.1f, "it does not leap out");
        }

        /// <summary>A body that is set down again after it lay at the surface is upright there, not on the water.</summary>
        [Test]
        public void Fit_AtTheSurface_LetsTheLegsDown(){
            _world.Fill(new int3(-4, Floor - 8, -2), new int3(2, Floor - 1, 2), Water);
            float3 lying = new(-2f, Floor - 0.4f, 0.5f), feet = lying;
            Assert.AreEqual(BodyStance.Standing, Sizes.Fit(ref _world.World, _world.Shapes, ref feet, BodyStance.Lying));
            Assert.AreEqual(Floor - 1.5f, feet.y, 1e-3f, "as deep as it rests");
            feet = lying;
            Sizes.Fit(ref _world.World, _world.Shapes, ref feet, BodyStance.Standing);
            Assert.AreEqual(lying, feet, "one that stood stays where it was set");
            feet = lying = new float3(-8f, Floor + 3f, 0.5f);
            Assert.AreEqual(BodyStance.Standing, Sizes.Fit(ref _world.World, _world.Shapes, ref feet, BodyStance.Lying));
            Assert.AreEqual(lying, feet, "in the air as well");
        }

        /// <summary>On a stick: small moves up and down while it points sideways change nothing, lying or upright.</summary>
        [Test]
        public void Ahead_OnAStickThatIsNotStill(){
            bool ahead = false;
            BodyStance stance = BodyStance.Standing;

            void Push(float forward, bool sprints, bool expected){
                ahead = BodySizes.Ahead(ahead, stance, sprints, false, forward);
                stance = ahead ? BodyStance.Lying : BodyStance.Standing;
                Assert.AreEqual(expected, ahead, $"forward {forward}, sprint {sprints}");
            }

            foreach (float forward in new[]{ 0.1f, -0.1f, 0.2f, 0f, 0.45f, 0.1f }) Push(forward, true, false);
            Push(0.7f, true, true);
            foreach (float forward in new[]{ 0.45f, 0.55f, 0.3f, 0.5f }) Push(forward, false, true);
            Push(0.2f, true, false);
            Push(0.4f, true, false);
        }

        /// <summary>Where the voxels end that are loaded, it stops as at a wall, in the water and at the surface, and goes on once they are there.</summary>
        [Test]
        public void SwimmingWhereNothingIsLoaded_ItStops([Values(BodyStance.Standing, BodyStance.Lying)] BodyStance stance, [Values] bool climbs){
            _world.Fill(new int3(-8, Floor - 8, -2), new int3(20, Floor - 1, 2), Water);
            _world.World.LoadedTo = 3;
            BodyBox body = Sizes.Of(stance);
            float deep = climbs ? Floor - 0.1f - BodyWalk.RestDepth(body) : Floor - 5f;
            _feet = new float3(-2f, deep, 0.5f);
            _walk = default;
            BodySwim swim = new(){ Speed = new float3(5f, 0f, 0f), Climbs = climbs };
            for (int i = 0; i < 180; i++){
                Swim(1f / 60f, swim, body);
                Assert.AreEqual(deep, _feet.y, 0.02f, $"at its depth, {_feet}");
                Assert.Less(_feet.x, 2.72f, "in front of it");
            }

            Assert.Greater(_feet.x, 2.6f, "close to it");
            _world.World.LoadedTo = int.MaxValue;
            for (int i = 0; i < 60; i++) Swim(1f / 60f, swim, body);
            Assert.Greater(_feet.x, 5f, "it goes on");
        }

        /// <summary>The liquid counts in the column under the middle, up to its drawn surface or the block that closes it.</summary>
        [Test]
        public void Liquid_DepthAndSurface(){
            BodyLiquid At(float x, float y) => VoxelBoxMover.LiquidAt(ref _world.World, _world.Shapes, new float3(x, Floor + y, 0.5f), 1.8f, 2.5f);

            void Check(float x, float y, float depth, float surface, float speed, string what){
                BodyLiquid liquid = At(x, y);
                Assert.AreEqual(depth, liquid.Depth, 1e-4f, what + ": depth");
                Assert.AreEqual(surface, liquid.Surface, 1e-4f, what + ": surface");
                Assert.AreEqual(speed, liquid.Speed, what + ": speed");
            }

            _world.Fill(new int3(0, 0 + Floor, 0), new int3(0, 5 + Floor, 0), Water);
            Check(0.5f, 5f, 0.9f, 0.9f, 1f, "one block of water");
            Check(0.5f, 4.5f, 1.4f, 1.4f, 1f, "at rest");
            Check(0.5f, 0f, 1.8f, float.PositiveInfinity, 1f, "far below the surface");
            Check(0.5f, 5.95f, 0f, 0f, 0f, "above the surface, in the top cell");
            Check(1.01f, 4f, 0f, 0f, 0f, "beside it, though the body reaches into it");
            _world[0, Floor + 6, 0] = Stone;
            Check(0.5f, 5f, 1f, 1f, 1f, "under a block");
            _world[0, Floor + 6, 0] = Carpet;
            Check(0.5f, 5f, 0.9f, 0.9f, 1f, "under a carpet");
            _world[0, Floor + 4, 0] = Slab;
            Check(0.5f, 4.5f, 0.9f, 1.4f, 1f, "on a dry slab in it");
            _world[0, Floor + 4, 0] = WetSlab;
            Check(0.5f, 4.5f, 1.4f, 1.4f, 1f, "on a slab that stands in it");
            _world[0, Floor + 5, 0] = Lava;
            Check(0.5f, 4.5f, 1.4f, 1.4f, 0.5f, "partly in lava");
            Check(0.5f, 1e9f, 0f, 0f, 0f, "far above the world");
            Check(0.5f, -1e9f, 0f, 0f, 0f, "far below the world");
        }

        [Test]
        public void SwimmingAndClimbing_AllocatesNothing(){
            _world.Fill(new int3(-4, Floor - 3, -2), new int3(0, Floor - 1, 2), Water);
            _feet = new float3(-2f, Floor - 3f, 0.5f);
            BodySwim swim = new(){ Speed = new float3(3f, 3f, 0f), WadeSpeed = 3f, Climbs = true };
            Swim(0.1f, swim, Player);
            Assert.That(() => {
                for (int i = 0; i < 100; i++) Swim(0.02f, swim, Player);
            }, Is.Not.AllocatingGCMemory());
            Assert.Greater(_feet.x, 1f, "it got out");
        }

        [BurstCompile]
        private struct SwimJob : IJob{
            [ReadOnly] public CollisionShapes Shapes;
            [ReadOnly] public NativeHashMap<int3, ushort> Cells;
            public NativeReference<float3> Feet;
            public BodySwim Swim;
            public BodyBox Body;

            public void Execute(){
                Source source = new(){ Cells = Cells };
                BodyWalk walk = default;
                for (int i = 0; i < 100; i++)
                    Feet.Value = walk.Walk(ref source, Shapes, Feet.Value, Swim.Speed.xz, false, Jump, Gravity, 0.02f, Body, false, Swim).Feet;
            }

            private struct Source : IVoxelSource{
                [ReadOnly] public NativeHashMap<int3, ushort> Cells;

                public bool TryGetVoxel(int3 position, out ushort id){
                    if (!Cells.TryGetValue(position, out id)) id = position.y < Floor ? Stone : Air;
                    return true;
                }
            }
        }

        [Test]
        public void InABurstJob_ItSwimsAndClimbsTheSame(){
            _world.Fill(new int3(-4, Floor - 3, -2), new int3(0, Floor - 1, 2), Water);
            _feet = new float3(-2f, Floor - 3f, 0.5f);
            _walk = default;
            BodySwim swim = new(){ Speed = new float3(3f, 3f, 0f), WadeSpeed = 3f, Climbs = true };
            using NativeHashMap<int3, ushort> cells = new(_world.World.Cells.Count, Allocator.TempJob);
            foreach (KeyValuePair<int3, ushort> cell in _world.World.Cells) cells.Add(cell.Key, cell.Value);
            using NativeReference<float3> feet = new(_feet, Allocator.TempJob);
            new SwimJob{ Shapes = _world.Shapes, Cells = cells, Feet = feet, Swim = swim, Body = Player }.Schedule().Complete();
            for (int i = 0; i < 100; i++) Swim(0.02f, swim, Player);
            Assert.Less(math.cmax(math.abs(_feet - feet.Value)), 1e-3f, $"{_feet} and {feet.Value}");
            Assert.Greater(_feet.x, 1f, "it got out");
        }

        private BodyMoveResult Frame0(float time){
            return _walk.Walk(ref _world.World, _world.Shapes, _feet, float2.zero, false, Jump, Gravity, time, Player);
        }
    }
}
