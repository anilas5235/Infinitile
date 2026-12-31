using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Engine.Scripts.World.Collision;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.TestTools.Constraints;
using Random = Unity.Mathematics.Random;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Engine.Tests.EditMode{
    using static BodyWorld; // in here, or the namespace Player hides BodyWorld.Player

    /// <summary>
    ///     The mover of the player's box (<see cref="VoxelBoxMover" />) against every kind of shape, with the expected places
    ///     written by hand: walls, steps up and down, ceilings, gaps, being buried, the edge of the loaded world, far from
    ///     the centre, and that it allocates nothing and runs in a Burst job.
    /// </summary>
    [Category(TestAreas.Player)]
    public class VoxelBoxMoverTests{
        private const float Near = 1e-4f;
        private BodyWorld _world;

        [SetUp]
        public void SetUp(){
            _world = new BodyWorld();
        }

        [TearDown]
        public void TearDown(){
            _world.Dispose();
        }

        private static float3 At(float x, float y, float z){
            return new float3(x, Floor + y, z);
        }

        private static void AreEqual(float3 expected, float3 actual, string what){
            Assert.Less(math.cmax(math.abs(expected - actual)), 2e-4f, $"{what}: expected {expected}, was {actual}");
        }

        // ── Every shape from every side ──────────────────────────────────────

        /// <summary>
        ///     Walking 2 blocks along +x or +z from x (z) = -1 into the voxel in cell 0: where the front of the box stops
        ///     (from the cell's corner), and how high the feet are then.
        /// </summary>
        [TestCase(Stone, 0, 0f, 0f)]
        [TestCase(Stone, 2, 0f, 0f)]
        [TestCase(Slab, 0, 1.3f, 0.5f)]
        [TestCase(UpperSlab, 0, 0f, 0f)]
        [TestCase(Stair, 0, 1.3f, 1f)] // towards its back: up both parts
        [TestCase(Stair, 2, 0f, 0f)] // along it with half the box against the high part, a whole block
        [TestCase(Layer, 0, 1.3f, 0.125f)]
        [TestCase(HighLayer, 0, 0f, 0f)] // 10/16 is higher than a step
        [TestCase(Post, 0, 0.25f, 0f)]
        [TestCase(Post, 2, 0.25f, 0f)]
        [TestCase(Cluster, 0, 1.3f, 0f, 0.1875f)] // over it and down again: its far side ends at 13/16
        [TestCase(HungCluster, 0, 0.1875f, 0f)]
        [TestCase(Carpet, 0, 1.3f, 0.0625f)]
        [TestCase(Flower, 0, 1.3f, 0f)]
        public void Walking_IntoAShape(int kind, int axis, float front, float height, float further = 0f){
            _world[0, Floor, 0] = (ushort)kind;
            float3 feet = At(0.5f, 0f, 0.5f), way = float3.zero;
            feet[axis] = -1f;
            way[axis] = 2f + further;
            BodyMoveResult move = _world.Move(feet, way);
            float3 expected = At(0.5f, height, 0.5f);
            expected[axis] = front + further - 0.3f;
            AreEqual(expected, move.Feet, "place");
            Assert.IsTrue(move.Grounded);
            Assert.AreEqual(front < 1f, move.HitWall, "hit a wall");
        }

        [TestCase(Stone, 1f)]
        [TestCase(Slab, 0.5f)]
        [TestCase(UpperSlab, 1f)]
        [TestCase(Stair, 1f)]
        [TestCase(Layer, 0.125f)]
        [TestCase(HighLayer, 0.625f)]
        [TestCase(Post, 1f)]
        [TestCase(Cluster, 0.5f)]
        [TestCase(HungCluster, 1f)]
        [TestCase(Carpet, 0.0625f)]
        [TestCase(Flower, 0f)]
        public void Falling_OntoAShape_StandsOnItsTop(int kind, float top){
            _world[0, Floor, 0] = (ushort)kind;
            BodyMoveResult move = _world.Move(At(0.5f, 9f, 0.5f), new float3(0f, -40f, 0f), false);
            AreEqual(At(0.5f, top, 0.5f), move.Feet, "place");
            Assert.IsTrue(move.Grounded);
            Assert.AreEqual(0f, move.Stepped, "a fall is no step");
        }

        [TestCase(Stone, 0.2f)]
        [TestCase(Slab, 0.2f)]
        [TestCase(UpperSlab, 0.7f)]
        [TestCase(HungCluster, 0.7f)]
        [TestCase(Flower, 2f)]
        public void Rising_UnderAShape_StopsAtItsBottom(int kind, float height){
            _world[0, Floor + 2, 0] = (ushort)kind;
            BodyMoveResult move = _world.Move(At(0.5f, 0f, 0.5f), new float3(0f, 2f, 0f));
            AreEqual(At(0.5f, height, 0.5f), move.Feet, "place");
            Assert.AreEqual(height < 2f, move.HitCeiling);
            Assert.IsFalse(move.Grounded);
        }

        // ── Steps ────────────────────────────────────────────────────────────

        [Test]
        public void InTheAir_NoStepUp(){
            _world[0, Floor, 0] = Slab;
            BodyMoveResult move = _world.Move(At(-1f, 0.2f, 0.5f), new float3(1f, 0f, 0f), false);
            Assert.AreEqual(-0.3f, move.Feet.x, Near, "a jump does not climb the slab");
            Assert.IsTrue(move.HitWall);

            move = _world.Move(At(-1f, 0f, 0.5f), new float3(1f, 0.05f, 0f));
            Assert.AreEqual(-0.3f, move.Feet.x, Near, "nor does the start of one");
        }

        [Test]
        public void Step_AddsNothingAlongTheEdge([Values(0.0125f, 0.0215f, 0.0417f, 0.1f)] float way){
            _world.Fill(new int3(0, Floor, -2), new int3(3, Floor, 3), Slab);
            float3 feet = At(-0.3f, 0f, 0.137f);
            BodyMoveResult move = _world.Move(feet, new float3(way, -0.001f, way));
            Assert.AreEqual(0.5f, move.Stepped, Near, "a step up");
            Assert.AreEqual(way, move.Feet.z - feet.z, Near, "along the edge exactly the way");
            Assert.LessOrEqual(move.Feet.x - feet.x, math.max(way, 2f * VoxelBoxMover.Tolerance) + Near, "over the edge at least two tolerances");
        }

        [Test]
        public void Step_NeedsRoomAbove(){
            _world[0, Floor, 0] = Slab;
            _world[-1, Floor + 2, 0] = Stone; // the low ceiling is over the place in front
            BodyMoveResult move = _world.Move(At(-0.5f, 0f, 0.5f), new float3(1f, 0f, 0f));
            AreEqual(At(-0.3f, 0f, 0.5f), move.Feet, "2 blocks of room are not enough to step up half a block");
        }

        /// <summary>
        ///     Out of a high room into a doorway 2 blocks high with something low on its floor: the whole step does not fit
        ///     under the lintel, the little one does. Beside a jamb and at an angle as well.
        /// </summary>
        [TestCase(Layer, 0.125f, 0f)]
        [TestCase(Carpet, 0.0625f, 0f)]
        [TestCase(Layer, 0.125f, 0.3f)]
        [TestCase(Layer, 0.125f, -0.3f)]
        public void Step_UnderALowLintel_IsOnlyAsHighAsNeeded(int kind, float height, float aside){
            _world.Fill(new int3(0, Floor, -2), new int3(2, Floor + 3, 2), Stone);
            _world.Fill(new int3(0, Floor, 0), new int3(2, Floor + 1, 0), Air);
            _world.Fill(new int3(0, Floor, 0), new int3(2, Floor, 0), (ushort)kind);
            float3 feet = At(-1f, 0f, 0.5f - aside * 0.5f); // at an angle it meets the jamb inside
            BodyMoveResult move = default;
            for (int i = 0; i < 100; i++){
                move = _world.Move(feet, new float3(0.02f, -0.01f, 0.02f * aside));
                feet = move.Feet;
            }

            Assert.AreEqual(1f, feet.x, 0.05f, "walked into the doorway");
            Assert.AreEqual(Floor + height, feet.y, Near, "on what lies in it");
            Assert.IsTrue(move.Grounded);

            // A slab there leaves 1.5 blocks: too low for the body
            _world.Fill(new int3(0, Floor, 0), new int3(2, Floor, 0), Slab);
            feet = At(-1f, 0f, 0.5f);
            for (int i = 0; i < 100; i++) feet = _world.Move(feet, new float3(0.02f, -0.01f, 0f)).Feet;
            AreEqual(At(-0.3f, 0f, 0.5f), feet, "stopped by the slab");
        }

        [Test]
        public void SlabUnderAnUpperSlab_IsWalkedUnder(){
            _world[0, Floor + 1, 0] = UpperSlab; // its bottom is 1.5 above the floor
            _world[2, Floor + 2, 0] = UpperSlab; // and this one's 2.5
            Assert.AreEqual(-0.3f, _world.Move(At(-1f, 0f, 0.5f), new float3(2f, 0f, 0f)).Feet.x, Near, "too low");
            Assert.AreEqual(3f, _world.Move(At(1.4f, 0f, 0.5f), new float3(1.6f, 0f, 0f)).Feet.x, Near, "high enough");
        }

        [Test]
        public void Stairway_UpAndDown_StaysOnTheGround(){
            for (int i = 0; i < 10; i++){
                _world[i, Floor + i, 0] = Stair;
                _world.Fill(new int3(i, Floor, 0), new int3(i, Floor + i - 1, 0), Stone);
                _world[10 + i, Floor + 9, 0] = Stone;
            }

            float3 feet = At(-1f, 0f, 0.5f);
            float highest = 0f;
            for (int i = 0; i < 150; i++){
                BodyMoveResult up = _world.Move(feet, new float3(0.075f, -0.0018f, 0f));
                Assert.IsTrue(up.Grounded, $"on the ground at {up.Feet}");
                Assert.IsFalse(up.HitWall, $"walks up without stopping at {up.Feet}");
                highest = math.max(highest, math.abs(up.Feet.y - feet.y));
                feet = up.Feet;
            }

            Assert.AreEqual(Floor + 10f, feet.y, Near, "at the top");
            Assert.AreEqual(0.5f, highest, Near, "half a block at a time");
            for (int i = 0; i < 150; i++){
                BodyMoveResult down = _world.Move(feet, new float3(-0.075f, -0.0018f, 0f));
                Assert.IsTrue(down.Grounded, $"follows the stairs down at {down.Feet}");
                feet = down.Feet;
            }

            Assert.AreEqual(Floor, feet.y, Near, "at the foot again");
        }

        [Test]
        public void EdgeOfABlock_IsWalkedOff_NotFollowed(){
            _world[0, Floor, 0] = Stone;
            BodyMoveResult move = _world.Move(At(0.5f, 1f, 0.5f), new float3(0.7f, 0f, 0f));
            Assert.IsTrue(move.Grounded, "the last bit of the box is still on it");
            move = _world.Move(move.Feet, new float3(0.2f, -0.01f, 0f));
            Assert.IsFalse(move.Grounded, "a whole block is no step down");
            Assert.AreEqual(Floor + 0.99f, move.Feet.y, Near);
        }

        // ── Corners, gaps, speed ─────────────────────────────────────────────

        [Test]
        public void Wall_StopsOnlyItsAxis(){
            _world.Fill(new int3(1, Floor, -5), new int3(1, Floor + 3, 5), Stone);
            BodyMoveResult move = _world.Move(At(0.5f, 0f, 0f), new float3(1f, 0f, 1f));
            AreEqual(At(0.7f, 0f, 1f), move.Feet, "slides along the wall");
            Assert.IsTrue(move.HitWall);
        }

        [Test]
        public void GapOfOneBlock_IsWalkedThrough(){
            _world.Fill(new int3(0, Floor, -3), new int3(0, Floor + 3, 3), Stone);
            _world[0, Floor, 0] = Air;
            _world[0, Floor + 1, 0] = Air;
            Assert.AreEqual(3f, _world.Move(At(-2f, 0f, 0.5f), new float3(5f, 0f, 0f)).Feet.x, Near, "in the middle");
            Assert.AreEqual(3f, _world.Move(At(-2f, 0f, 0.31f), new float3(5f, 0f, 0f)).Feet.x, Near, "beside the wall");
            Assert.AreEqual(-0.3f, _world.Move(At(-2f, 0f, 0.2f), new float3(5f, 0f, 0f)).Feet.x, Near, "a shoulder in the wall");
        }

        [Test]
        public void SealedRoom_IsNeverLeft_HoweverFast(){
            _world.Fill(new int3(-3, Floor, -3), new int3(3, Floor + 4, 3), Stone);
            _world.Fill(new int3(-2, Floor, -2), new int3(2, Floor + 3, 2), Air);
            _world[1, Floor, 1] = Slab;
            _world[-2, Floor, 0] = Stair;
            Random random = new(77);
            float3 feet = At(0.5f, 0f, 0.5f);
            for (int i = 0; i < 2000; i++){
                float3 way = random.NextFloat3Direction() * random.NextFloat(0f, 60f);
                BodyMoveResult move = _world.Move(feet, way, random.NextBool(), random.NextBool());
                feet = move.Feet;
                Assert.IsTrue(math.all(feet > At(-1.71f, -0.01f, -1.71f)) && math.all(feet < At(2.71f, 2.21f, 2.71f)), $"move {i}, {way}: {feet}");
                Assert.Less(_world.Depth(feet, Player), VoxelBoxMover.Tolerance + 1e-3f, $"move {i}, {way}: in a wall at {feet}");
            }
        }

        // ── In something ─────────────────────────────────────────────────────

        [Test]
        public void Buried_ComesOutOnTop(){
            _world.Fill(new int3(-5, Floor, -5), new int3(5, Floor + 9, 5), Stone);
            BodyMoveResult move = _world.Move(At(0.5f, 0f, 0.5f), float3.zero);
            AreEqual(At(0.5f, 10f, 0.5f), move.Feet, "on the fill");
            Assert.IsTrue(move.Grounded);

            _world.Fill(new int3(0, Floor + 4, 0), new int3(0, Floor + 5, 0), Air);
            AreEqual(At(0.5f, 4f, 0.5f), _world.Move(At(0.5f, 0f, 0.5f), float3.zero).Feet, "in the first room that is high enough");
        }

        [Test]
        public void ALittleInTheGround_IsLiftedOntoIt(){
            AreEqual(At(0.5f, 0f, 0.5f), _world.Move(At(0.5f, -0.3f, 0.5f), new float3(0f, -0.1f, 0f)).Feet, "on the ground");
            _world[0, Floor, 0] = Layer;
            AreEqual(At(0.9f, 0.125f, 0.5f), _world.Move(At(0.9f, 0f, 0.5f), float3.zero).Feet, "onto a layer put under its edge, not aside");
        }

        [Test]
        public void ShoulderInAWall_GoesBackIntoItsCell_NotOntoTheWall(){
            _world.Fill(new int3(1, Floor, -3), new int3(1, Floor + 20, 3), Stone);
            AreEqual(At(0.7f, 0f, 0.5f), _world.Move(At(0.9f, 0f, 0.5f), float3.zero).Feet, "beside the wall");
            Assert.IsTrue(VoxelBoxMover.TryFindGround(ref _world.World, _world.Shapes, At(1f - 1e-3f, 3f, 0.5f), Player, out float3 ground));
            AreEqual(At(0.7f, 0f, 0.5f), ground, "a teleport beside it ends at its foot");
        }

        [Test]
        public void InAColumn_GoesBesideIt_NotUpThroughTheCeiling(){
            // A low cave with a column from floor to ceiling, open on one side only
            _world.Fill(new int3(-3, Floor, -3), new int3(3, Floor + 9, 3), Stone);
            _world.Fill(new int3(0, Floor, 0), new int3(1, Floor + 2, 0), Air);
            _world.Fill(new int3(0, Floor, 0), new int3(0, Floor + 2, 0), Post);
            AreEqual(At(1.3f, 0f, 0.5f), _world.Move(At(0.4f, 0f, 0.5f), float3.zero).Feet, "in the free cell");
            Assert.IsTrue(VoxelBoxMover.TryFindGround(ref _world.World, _world.Shapes, At(0.4f, 0.5f, 0.5f), Player, out float3 ground));
            AreEqual(At(1.3f, 0f, 0.5f), ground, "a teleport into it");
            _world[1, Floor, 0] = Slab;
            AreEqual(At(1.3f, 0.5f, 0.5f), _world.Move(At(0.4f, 0f, 0.5f), float3.zero).Feet, "up by a step beside it");
        }

        // ── Ground, room, placing ────────────────────────────────────────────

        [Test]
        public void Ground_IsTheHighestBoxUnderTheWholeBox(){
            bool Find(float3 feet, out float3 at) => VoxelBoxMover.TryFindGround(ref _world.World, _world.Shapes, feet, Player, out at);
            _world[1, Floor, 0] = Slab;
            Assert.IsTrue(Find(At(0.5f, 30f, 0.5f), out float3 ground));
            AreEqual(At(0.5f, 0f, 0.5f), ground, "beside the slab");
            Assert.IsTrue(Find(At(0.8f, 30f, 0.5f), out ground));
            AreEqual(At(0.8f, 0.5f, 0.5f), ground, "its edge is over the slab");

            _world[0, Floor + 2, 0] = UpperSlab;
            Assert.IsTrue(Find(At(0.5f, 0f, 0.5f), out ground));
            AreEqual(At(0.5f, 0f, 0.5f), ground, "a player under an upper slab stands below it, not on it");

            Assert.IsTrue(Find(At(0.5f, 5000f, 0.5f), out ground), "from above the world");
            AreEqual(At(0.5f, 3f, 0.5f), ground, "the top");
        }

        [Test]
        public void Placing_NotIntoTheBody(){
            bool Can(float3 feet, int3 cell, ushort id) =>
                VoxelBoxMover.CanPlace(ref _world.World, _world.Shapes, new List<(int3, ushort)>{ (cell, id) }, feet, Player);
            int3 own = new(0, Floor, 0);
            float3 stood = At(0.5f, 0f, 0.5f);
            Assert.IsFalse(Can(stood, own, Stone));
            Assert.IsFalse(Can(stood, own + new int3(0, 1, 0), Stone), "into the head");
            Assert.IsTrue(Can(stood, own + new int3(0, 2, 0), Stone), "over the head");
            Assert.IsTrue(Can(stood, own + new int3(1, 0, 0), Stone), "beside it");
            Assert.IsTrue(Can(stood, own, Flower), "a flower stops nobody");
            Assert.IsTrue(Can(stood, own, Layer), "a layer lifts the player");
            Assert.IsFalse(Can(stood, own, Cluster));
            Assert.IsFalse(Can(stood, own, Post));
            Assert.IsFalse(Can(stood, own + new int3(0, 1, 0), HungCluster), "a hanging cluster in the head");
            Assert.IsFalse(Can(At(0.15f, 0f, 0.5f), own, Post), "its edge is in the post");
            Assert.IsTrue(Can(At(-0.1f, 0f, 0.5f), own, Post), "beside the post, in its cell");

            Assert.IsTrue(Can(At(0.5f, 1.05f, 0.5f), own, Stone), "over the block in a jump");
            Assert.IsTrue(Can(At(0.5f, 0.86f, 0.5f), own, Stone), "a little early");
            Assert.IsFalse(Can(At(0.5f, 0.8f, 0.5f), own, Stone), "too early");
            _world[0, Floor + 2, 0] = Stone;
            Assert.IsTrue(Can(At(0.5f, 0f, 0.5f), own, Layer), "a layer leaves room under a ceiling of 2 blocks");
        }

        // ── Edges of the world ───────────────────────────────────────────────

        [Test]
        public void VoxelsThatAreNotLoaded_StopTheBody(){
            _world.World.LoadedTo = 2;
            BodyMoveResult move = _world.Move(At(0.5f, 0f, 0.5f), new float3(5f, 0f, 0f));
            AreEqual(At(1.7f, 0f, 0.5f), move.Feet, "at the edge");
            Assert.IsFalse(move.Waiting);

            move = _world.Move(At(5f, 7f, 0.5f), new float3(1f, -3f, 0f), false);
            Assert.IsTrue(move.Waiting);
            Assert.AreEqual(At(5f, 7f, 0.5f), move.Feet, "it waits where it is");
            Assert.IsFalse(VoxelBoxMover.TryFindGround(ref _world.World, _world.Shapes, At(5f, 7f, 0.5f), Player, out _));
            Assert.IsFalse(VoxelBoxMover.TryFindGround(ref _world.World, _world.Shapes, At(5f, 900f, 0.5f), Player, out _), "above the world");
            Assert.IsFalse(VoxelBoxMover.TryFindGround(ref _world.World, _world.Shapes, At(1.9f, 7f, 0.5f), Player, out _), "half over the edge");
        }

        [Test]
        public void BottomAndTopOfTheWorld(){
            _world.Fill(new int3(-2, 0, -2), new int3(2, Floor, 2), Air);
            BodyMoveResult move = _world.Move(new float3(0.5f, 5f, 0.5f), new float3(0f, -50f, 0f), false);
            AreEqual(new float3(0.5f, 0f, 0.5f), move.Feet, "the world's bottom holds");
            Assert.IsTrue(move.Grounded);

            _world.Fill(new int3(0, 511, 0), new int3(0, 511, 0), Stone);
            move = _world.Move(new float3(0.5f, 600f, 0.5f), new float3(0f, -200f, 0f), false);
            AreEqual(new float3(0.5f, 512f, 0.5f), move.Feet, "on the highest block");
            move = _world.Move(move.Feet, new float3(0f, 30f, 0f));
            AreEqual(new float3(0.5f, 542f, 0.5f), move.Feet, "nothing above the world");
        }

        /// <summary>Walls and steps are the same far out, on both sides of the centre and across chunk borders.</summary>
        [Test]
        public void FarFromTheCentre_TheSameWalls([Values(-32768, -20000, -32, 32, 20000, 65536)] int far){
            _world[far, Floor, far] = Slab;
            _world[far + 1, Floor, far] = Stone;
            _world[far + 1, Floor + 1, far] = Stone;
            BodyMoveResult move = _world.Move(new float3(far - 0.5f, Floor, far + 0.5f), new float3(3f, 0f, 0f));
            float ulp = math.max(1e-4f, math.abs(far) / 4194304f);
            Assert.AreEqual(far + 0.7f, move.Feet.x, ulp, "in front of the wall");
            Assert.AreEqual(Floor + 0.5f, move.Feet.y, Near, "on the slab");
            for (int i = 0; i < 100; i++) move = _world.Move(move.Feet, new float3(0.05f, -0.01f, 0.002f));
            Assert.AreEqual(far + 0.7f, move.Feet.x, 2f * ulp, "still in front of it");
            Assert.AreEqual(Floor + 0.5f, move.Feet.y, Near);
            Assert.IsTrue(move.Grounded);
        }

        /// <summary>
        ///     As far out as the console lets one go, where a float's steps are up to a whole block: the ground is found and
        ///     holds the body on the edge of a block too, and every search ends.
        /// </summary>
        [Test]
        public void VeryFarOut_TheGroundHolds([Values(-10_000_000, -1_000_000, 131_072, 700_000, 1_000_000, 2_000_000, 10_000_000)] int far){
            foreach (float2 edge in new[]{ new float2(0f, 0f), new float2(0.5f, 0f), new float2(0.5f, 0.5f) }){
                float3 feet = new(far + edge.x, 200f, far + edge.y);
                float3 ground = Ground(feet);
                Assert.AreEqual(new float3(feet.x, Floor, feet.z), ground, "on the ground right below");
                BodyWalk walk = new();
                for (int i = 0; i < 300; i++) ground = walk.Walk(ref _world.World, _world.Shapes, ground, new float2(4f, 3f), false, 1.25f, -25f, 0.02f, Player).Feet;
                Assert.AreEqual(Floor, ground.y, "still on it");
                Assert.IsTrue(walk.Grounded);
            }

            // Without a voxel the bottom of the world is the ground, and from below it one comes up
            _world.Fill(new int3(far - 2, 0, far - 2), new int3(far + 2, Floor, far + 2), Air);
            foreach (float y in new[]{ 511f, 3f, 0f, -0.5f, -50f, -1e7f, float.MinValue }){
                Assert.AreEqual(0f, Ground(new float3(far, y, far)).y, $"from {y}");
                float3 below = new(far, math.min(y, 0f), far);
                Assert.AreEqual(0f, InTime(() => _world.Move(below, new float3(0f, -1f, 0f)).Feet).y, $"from {y}");
            }
        }

        private float3 Ground(float3 feet){
            return InTime(() => {
                bool found = VoxelBoxMover.TryFindGround(ref _world.World, _world.Shapes, feet, Player, out float3 ground);
                return found ? ground : float.NaN;
            });
        }

        // On a thread of its own: a search without an end fails here instead of holding the Editor for good
        private static float3 InTime(Func<float3> search){
            Task<float3> task = Task.Run(search);
            Assert.IsTrue(task.Wait(10000), "the search does not end");
            return task.Result;
        }

        /// <summary>
        ///     Walking about between posts, walls and steps far out never throws the body aside: a move is as long as it was
        ///     asked, and a little for an edge and the rounding.
        /// </summary>
        [Test]
        public void FarOut_NoJumpAside([Values(0, 21_000, 40_000, 100_000)] int far){
            Random random = new(99);
            for (int x = -6; x <= 6; x++)
            for (int z = -6; z <= 6; z++)
                if (math.max(math.abs(x), math.abs(z)) == 6) _world.Fill(new int3(far + x, Floor, far + z), new int3(far + x, Floor + 3, far + z), Stone);
                else if ((x != 0 || z != 0) && random.NextFloat() < 0.25f) _world[far + x, Floor, far + z] = (ushort)random.NextInt(1, Kinds);
            float3 feet = new(far + 0.5f, Floor, far + 0.5f);
            bool grounded = true;
            float2 way = float2.zero;
            for (int i = 0; i < 20000; i++){
                if (i % 40 == 0) way = random.NextFloat2Direction() * random.NextFloat(0.01f, 0.09f);
                BodyMoveResult move = _world.Move(feet, new float3(way.x, -0.05f, way.y), grounded);
                Assert.IsTrue(math.all(math.abs(move.Feet.xz - feet.xz) <= math.abs(way) + 0.03f), $"move {i} from {feet} by {way} to {move.Feet}");
                feet = move.Feet;
                grounded = move.Grounded;
            }
        }

        // ── Use ──────────────────────────────────────────────────────────────

        [Test]
        public void BadNumbers_MoveNothing(){
            float3 feet = At(0.5f, 0f, 0.5f);
            Assert.AreEqual(feet, _world.Move(feet, new float3(float.NaN, 0f, 0f)).Feet);
            Assert.AreEqual(feet, _world.Move(feet, new float3(0f, float.NegativeInfinity, 0f)).Feet);
        }

        [Test]
        public void Moving_AllocatesNothing(){
            _world[0, Floor, 0] = Stair;
            _world[1, Floor, 0] = Stone;
            float3 feet = At(-1f, 0f, 0.5f);
            _world.Move(feet, new float3(0.1f, -0.01f, 0.05f));
            Assert.That(() => {
                for (int i = 0; i < 50; i++) feet = _world.Move(feet, new float3(0.1f, -0.01f, 0.005f)).Feet;
            }, Is.Not.AllocatingGCMemory());
        }

        [BurstCompile]
        private struct MoveJob : IJob{
            [ReadOnly] public CollisionShapes Shapes;
            [ReadOnly] public NativeHashMap<int3, ushort> Cells;
            public NativeReference<BodyMoveResult> Result;
            public float3 Feet, Way;
            public BodyBox Body;

            public void Execute(){
                Source source = new(){ Cells = Cells };
                Result.Value = VoxelBoxMover.Move(ref source, Shapes, Feet, Way, Body, true, true);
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
        public void InABurstJob_TheSameMove(){
            _world[0, Floor, 0] = Slab;
            _world[1, Floor, 0] = Post;
            using NativeHashMap<int3, ushort> cells = new(4, Allocator.TempJob);
            foreach (KeyValuePair<int3, ushort> cell in _world.World.Cells) cells.Add(cell.Key, cell.Value);
            using NativeReference<BodyMoveResult> result = new(Allocator.TempJob);
            float3 feet = At(-0.7f, 0f, 0.5f), way = new(3f, -0.01f, 0.1f);
            new MoveJob{ Shapes = _world.Shapes, Cells = cells, Result = result, Feet = feet, Way = way, Body = Player }.Schedule().Complete();
            BodyMoveResult main = _world.Move(feet, way);
            AreEqual(main.Feet, result.Value.Feet, "place");
            Assert.AreEqual(main.Grounded, result.Value.Grounded);
            Assert.AreEqual(main.HitWall, result.Value.HitWall);
        }
    }
}
