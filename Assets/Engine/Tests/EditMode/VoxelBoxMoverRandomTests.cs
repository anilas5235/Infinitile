using Engine.Scripts.World.Collision;
using NUnit.Framework;
using Unity.Mathematics;
using static Engine.Tests.EditMode.BodyWorld;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The mover on random moves in random small worlds of every shape: never in a box, never further than asked, and along one
    ///     axis exactly as far as a slow reference that creeps forward and tests every box around it.
    /// </summary>
    [Category("AreaPlayer")]
    public class VoxelBoxMoverRandomTests{
        private const float Creep = 1f / 256f;

        [Test]
        public void RandomMoves_Few(){
            Run(20, 100, 4711);
        }

        [Test]
        [Category(TestTiers.Slow)]
        [Explicit(TestTiers.SlowReason)]
        public void RandomMoves_Many(){
            Run(200, 500, 815);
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
