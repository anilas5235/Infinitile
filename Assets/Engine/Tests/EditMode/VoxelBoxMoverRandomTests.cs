using Engine.Scripts.World.Collision;
using NUnit.Framework;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    using static BodyWorld; // in here, or the namespace Player hides BodyWorld.Player

    /// <summary>
    ///     The mover on random moves in random small worlds of every shape: never in a box, never further than asked, and along one
    ///     axis exactly as far as a slow reference that creeps forward and tests every box around it.
    /// </summary>
    [Category(TestAreas.Player)]
    public class VoxelBoxMoverRandomTests{
        private const float Creep = 1f / 256f;

        [Test]
        public void RandomMoves_Few(){
            Run(20, 100, 4711);
        }

        [Test]
        [SlowTest]
        public void RandomMoves_Many(){
            Run(200, 500, 815);
        }

        /// <summary>
        ///     A body that is held at edges and stands on something still stands after every move without a jump; and where it
        ///     is held, nothing would have carried it.
        /// </summary>
        [Test]
        public void HeldAtEdges_NeverFalls(){
            Random random = new(1157);
            int held = 0, down = 0, moves = 0;
            for (int w = 0; w < 40; w++){
                using BodyWorld world = new();
                for (int x = -6; x <= 6; x++)
                for (int z = -6; z <= 6; z++){
                    int top = random.NextInt(0, 4);
                    for (int y = 0; y < top; y++) world[x, Floor + y, z] = Stone;
                    if (random.NextBool()) world[x, Floor + top, z] = (ushort)random.NextInt(1, Kinds);
                }

                if (!VoxelBoxMover.TryFindGround(ref world.World, world.Shapes, new float3(0.5f, Floor + 8f, 0.5f), Sneaker, out float3 feet)) Assert.Fail("no ground");
                for (int m = 0; m < 250; m++){
                    float3 way = new(random.NextFloat(-0.5f, 0.5f), random.NextBool() ? 0f : -0.01f, random.NextFloat(-0.5f, 0.5f));
                    BodyMoveResult move = VoxelBoxMover.Move(ref world.World, world.Shapes, feet, way, Sneaker, true, true, true);
                    string what = $"world {w}, move {m}, feet {feet}, way {way}, to {move.Feet}";
                    Assert.IsTrue(move.Grounded, $"off an edge: {what}");
                    Assert.GreaterOrEqual(move.Feet.y - feet.y, -2f * (Sneaker.StepHeight + VoxelBoxMover.Tolerance), $"more than a step down per part: {what}");
                    Assert.Less(world.Depth(move.Feet, Sneaker), VoxelBoxMover.Tolerance + 1e-3f, $"in a box: {what}");
                    if (move.Feet.y < feet.y - 0.05f) down++;
                    moves++;

                    // Along one axis and in one part: held means that at the wanted end, and a little on, nothing is below
                    int axis = random.NextInt(2) * 2;
                    float3 single = float3.zero;
                    single[axis] = random.NextFloat(-0.27f, 0.27f);
                    BodyMoveResult one = VoxelBoxMover.Move(ref world.World, world.Shapes, move.Feet, single, Sneaker, true, true, true);
                    if (!one.HitWall && math.abs(single[axis]) - math.abs(one.Feet[axis] - move.Feet[axis]) > 1e-3f){
                        held++;
                        float3 further = single;
                        further[axis] += math.sign(single[axis]) * 2.5f * VoxelBoxMover.Tolerance;
                        BodyMoveResult free = VoxelBoxMover.Move(ref world.World, world.Shapes, move.Feet, further, Sneaker, true, true);
                        Assert.IsFalse(free.Grounded && !free.HitWall, $"held without an edge: world {w}, move {m}, feet {move.Feet}, way {single}, to {one.Feet}");
                    }
                    feet = move.Feet;
                }
            }

            TestContext.WriteLine($"{moves} moves, {held} held at an edge, {down} steps down");
            Assert.Greater(held, 300, "enough edges");
            Assert.Greater(down, 100, "enough steps down");
        }

        private static void Run(int worlds, int moves, uint seed){
            Random random = new(seed);
            int stopped = 0, stepped = 0, landed = 0;
            for (int w = 0; w < worlds; w++){
                using BodyWorld world = new();
                for (int x = -5; x <= 5; x++)
                for (int y = 0; y <= 7; y++)
                for (int z = -5; z <= 5; z++){
                    bool rim = math.max(math.abs(x), math.abs(z)) == 5 || y == 7;
                    if (rim) world[x, Floor + y, z] = Stone;
                    else if (random.NextFloat() < 0.18f) world[x, Floor + y, z] = (ushort)random.NextInt(1, Kinds);
                }

                float3 feet = new(0.5f, Floor + 1f, 0.5f);
                bool grounded = false;
                for (int m = 0; m < moves; m++){
                    // Out of whatever the start is in; a move of nothing
                    BodyMoveResult free = world.Move(feet, float3.zero, grounded);
                    feet = free.Feet;
                    if (feet.y > Floor + 7){
                        feet = new float3(random.NextInt(-4, 4) + 0.5f, Floor + random.NextInt(0, 6), random.NextInt(-4, 4) + 0.5f);
                        grounded = false;
                        continue;
                    }

                    string where = $"world {w}, move {m}, feet {feet}";
                    Assert.Less(world.Depth(feet, Player), VoxelBoxMover.Tolerance + 1e-3f, $"free at {where}");

                    int axis = random.NextInt(3);
                    float3 single = float3.zero;
                    single[axis] = random.NextFloat(-2.5f, 2.5f);
                    BodyBox flat = Player;
                    flat.StepHeight = 0f;
                    float3 end = VoxelBoxMover.Move(ref world.World, world.Shapes, feet, single, flat, false, false).Feet;
                    float reference = Reference(world, feet, axis, single[axis]);
                    Assert.AreEqual(reference, end[axis] - feet[axis], Creep + 2.5f * VoxelBoxMover.Tolerance, $"{where}, way {single}");
                    if (math.abs(end[axis] - feet[axis] - single[axis]) > 0.05f) stopped++;

                    float3 way = random.NextFloat3(-1.2f, 1.2f) * new float3(1f, random.NextBool() ? 1f : 0f, 1f);
                    BodyMoveResult move = world.Move(feet, way, grounded, random.NextBool());
                    string what = $"{where}, way {way}, to {move.Feet}";
                    Assert.Less(world.Depth(move.Feet, Player), VoxelBoxMover.Tolerance + 1e-3f, $"in a box: {what}");
                    float3 gone = move.Feet - feet;
                    // Every part of the way may take a step, each a little over its edge
                    float over = 2f * VoxelBoxMover.Tolerance * math.ceil(math.cmax(math.abs(way)) / Player.HalfWidth) + 1e-4f;
                    Assert.IsTrue(math.all(math.abs(gone.xz) <= math.abs(way.xz) + over), $"further than asked: {what}");
                    if (move.Stepped > 0.05f) stepped++;
                    if (move.Grounded && !grounded) landed++;
                    if (!move.HitWall && math.lengthsq(move.Stepped) < 1e-6f)
                        Assert.Less(math.distance(gone.xz, way.xz), 1.5f * over, $"free, but not all the way: {what}");
                    feet = move.Feet;
                    grounded = move.Grounded;
                }
            }

            TestContext.WriteLine($"{worlds * moves} moves: {stopped} stopped, {stepped} steps up, {landed} landings");
            Assert.Greater(stopped, worlds * moves / 20, "enough moves meet a box");
            Assert.Greater(stepped, worlds * moves / 1000, "enough steps");
            Assert.Greater(landed, worlds * moves / 200, "enough landings");
        }

        /// <summary>Creeps along the axis until the body would be in a box.</summary>
        private static float Reference(BodyWorld world, float3 feet, int axis, float way){
            int steps = (int)math.ceil(math.abs(way) / Creep);
            float gone = 0f;
            for (int i = 1; i <= steps; i++){
                float next = way * i / steps;
                float3 at = feet;
                at[axis] += next;
                if (world.Depth(at, Player) > VoxelBoxMover.Tolerance) break;
                gone = next;
            }

            return gone;
        }
    }
}
