using System;
using System.Collections.Generic;
using Engine.Scripts.World.Collision;
using Engine.Tests.Shared;
using NUnit.Framework;
using Unity.Mathematics;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.EditMode{
    using static BodyWorld; // in here, or the namespace Player hides BodyWorld.Player

    /// <summary>
    ///     A walking and a flying body in awkward places, as the player moves: at 240, 60, 10 and 2 frames a second and with
    ///     single frames of half a second. Every case is a lane of one small world, all bodies move in the same frames, and
    ///     <see cref="BodyWatch" /> looks at each after every frame. A failure names its lane.
    /// </summary>
    [Category(TestAreas.Body)]
    public partial class BodyEdgeCaseTests{
        private const float Walk = 6f, Sprint = 9f, Sneak = 2f, Jump = 1.25f, Gravity = -25f;
        private const int Apart = 32;

        /// <summary>What a body is asked to do in a frame; the direction in degrees, 0 to +z and 90 to +x.</summary>
        private struct Keys{
            public float Yaw, Speed, Up;
            public bool Jump;

            // Only for a lane that swims: the view's angle to the level, up positive, sprinting ahead, and the key for down
            public float Pitch;
            public bool Ahead, Down;
        }

        private sealed class Lane{
            private readonly BodyWorld _world;
            private readonly int _z;
            public readonly string Name;
            public bool Flies;
            public bool Sneaks; // low, and held at edges
            public bool Swims; // takes the stance its keys ask for, and swims where there is a liquid
            public BodyStance Stance;
            public Func<float, Keys> Keys; // by the time since the start
            public float Seconds = 3f;
            public Func<Lane, string> End; // what is wrong at the end, or null

            public float3 Feet; // from the lane's middle, y from the ground
            public float Highest;
            public BodyWalk Body;
            public BodyWatch Watch;
            public string Fault;

            /// <summary>A press switches sprinting instead of holding it.</summary>
            public bool Switches;

            private bool _ahead;

            // The eye of a lane that swims: how fast it may glide, and where it was at its highest
            public EyeGlide Eye;
            public float EyeSpeed = 8f, HighestEye;

            public Lane(BodyWorld world, int index, string name){
                _world = world;
                _z = index * Apart;
                Name = name;
            }

            private BodyBox Box => Swims ? Sizes.Of(Stance) : Sneaks ? Sneaker : Player;
            private float3 Middle => new(0f, Floor, _z);

            public Lane Put(int x, int y, int z, ushort kind){
                _world[x, Floor + y, _z + z] = kind;
                return this;
            }

            public Lane Fill(int3 from, int3 to, ushort kind){
                int3 middle = new(0, Floor, _z);
                _world.Fill(middle + from, middle + to, kind);
                return this;
            }

            public void Start(){
                Highest = Feet.y;
                Body = default;
                Stance = default;
                Watch = new BodyWatch(_world.Shapes, Box, 1f);
                Watch.Placed(Middle + Feet);
                Eye.Set(EyeOver(Stance));
                HighestEye = Feet.y + Eye.Height;
            }

            private static float EyeOver(BodyStance stance){
                return stance switch{ BodyStance.Standing => 1.7f, BodyStance.Sneaking => 1.4f, _ => 0.4f };
            }

            public void Move(float at, float time){
                Keys keys = Keys(at);
                math.sincos(math.radians(keys.Yaw), out float x, out float z);
                float3 feet = Middle + Feet;
                BodyMoveResult move;
                if (Flies){
                    move = VoxelBoxMover.Move(ref _world.World, _world.Shapes, feet, new float3(x * keys.Speed, keys.Up, z * keys.Speed) * time, Player, Body.Grounded, false);
                    Body.Grounded = move.Grounded;
                }
                else if (Swims) move = Swim(keys, new float2(x, z), feet, time);
                else move = Body.Walk(ref _world.World, _world.Shapes, feet, new float2(x, z) * keys.Speed, keys.Jump, Jump, Gravity, time, Box, Sneaks);

                Feet = move.Feet - Middle;
                Highest = math.max(Highest, Feet.y);
                Fault ??= Watch.See(ref _world.World, move.Feet, move.Waiting, time);
                if (Swims) Glide(move.Feet, time);
            }

            // The eye never leaps and is never in a block
            private void Glide(float3 feet, float time){
                float before = Eye.Height;
                Eye.Advance(time);
                Eye.KeepClear(ref _world.World, _world.Shapes, feet, Body.Speed, Box, Body.Swims);
                HighestEye = math.max(HighestEye, Feet.y + Eye.Height);
                if (math.abs(Eye.Height - before) > EyeSpeed * time + 1e-3f)
                    Fault ??= FormattableString.Invariant($"the eye leaps from {before:F3} to {Eye.Height:F3} over the feet in {time:F3} s");
                if (!VoxelBoxMover.IsFree(ref _world.World, _world.Shapes, feet + new float3(0f, Eye.Height - 0.05f, 0f), new BodyBox(0.05f, 0.1f, 0f)))
                    Fault ??= FormattableString.Invariant($"the eye is in a block, {Eye.Height:F3} over the feet");
            }

            // Lies down or gets up, on the same feet; only at the surface they go down to where it rests
            private void Take(BodyStance wanted, ref float3 feet){
                float3 before = feet;
                BodyStance stance = Sizes.Change(ref _world.World, _world.Shapes, ref feet, Stance, wanted);
                float surface = VoxelBoxMover.LiquidAt(ref _world.World, _world.Shapes, before, 0.6f, 1.8f).Surface;
                if (math.any(feet.xz != before.xz) || feet.y != before.y && (Stance != BodyStance.Lying || stance == BodyStance.Lying || surface >= 1.4f || feet.y < before.y + surface - 1.4f - 1e-3f))
                    Fault ??= FormattableString.Invariant($"from {Stance} to {stance} the feet went from {before.y - Floor:F3} to {feet.y - Floor:F3}");
                if (stance == Stance) return;
                bool lies = Stance == BodyStance.Lying || stance == BodyStance.Lying;
                Stance = stance;
                Eye.Raise(feet.y - before.y);
                Eye.To(EyeOver(stance), lies ? EyeGlide.LyingTime : EyeGlide.SneakingTime);
            }

            private BodyMoveResult Swim(Keys keys, float2 ahead, float3 feet, float time){
                _ahead = BodySizes.Ahead(_ahead, Stance, keys.Ahead, Switches, keys.Speed > 0f ? 1f : 0f);
                Take(BodySizes.Wanted(Body, Stance, keys.Down, _ahead, EyeOver(Stance)), ref feet);
                Watch.Resized(Box);
                bool moves = keys.Speed > 0f;
                math.sincos(math.radians(keys.Pitch), out float up, out float level);
                BodySwim swim = Swimming.For(Stance == BodyStance.Lying && _ahead, moves ? new float3(ahead.x * level, up, ahead.y * level) : float3.zero,
                    moves ? ahead : float2.zero, keys.Jump, keys.Down);
                return Body.Walk(ref _world.World, _world.Shapes, feet, ahead * (moves && Stance != BodyStance.Standing ? Sneak : keys.Speed), keys.Jump, Jump, Gravity,
                    time, Box, keys.Down && !Body.Swims, swim);
            }

            public string Finish(){
                string wrong = Fault ?? End?.Invoke(this);
                return wrong == null ? null : FormattableString.Invariant($"{Name}: {wrong} (feet {Feet.x:F3} {Feet.y:F3} {Feet.z:F3} from the middle, highest {Highest:F3})");
            }
        }

        private static Keys To(float yaw, float speed, bool jump = false, float up = 0f){
            return new Keys{ Yaw = yaw, Speed = speed, Jump = jump, Up = up };
        }

        private static Func<Lane, string> Ends(Func<Lane, bool> right, string what){
            return lane => right(lane) ? null : "not true at the end: " + what;
        }

        /// <summary>The lengths of the frames: frames a second, or 0 for 10 with a frame of half a second now and then.</summary>
        private static float FrameTime(int framesPerSecond, int frame){
            return framesPerSecond > 0 ? 1f / framesPerSecond : frame % 7 == 3 ? 0.5f : 0.1f;
        }

        // ── The lanes ────────────────────────────────────────────────────────

        private static List<Lane> Lanes(BodyWorld world){
            List<Lane> lanes = new();

            Lane New(string name, float3 start, Func<float, Keys> keys, float seconds, Func<Lane, string> end){
                Lane lane = new(world, lanes.Count, name){ Feet = start, Keys = keys, Seconds = seconds, End = end };
                lanes.Add(lane);
                return lane;
            }

            New("sprinting against a wall", new float3(-5.5f, 0f, 0.5f), _ => To(90f, Sprint), 2f, Ends(l => math.abs(l.Feet.x - 1.7f) < 0.012f && l.Feet.y < 0.01f, "it stands at the wall"))
                .Fill(new int3(2, 0, -5), new int3(2, 4, 5), Stone);
            New("along a wall, jumping", new float3(-9f, 0f, 1.31f), _ => To(100f, Sprint, true), 1.6f, Ends(l => l.Feet.x > -1f, "it slides along"))
                .Fill(new int3(-10, 0, 0), new int3(10, 4, 0), Stone);
            New("jumping under a ceiling 2 high", new float3(-5f, 0f, 0.5f), _ => To(90f, Walk, true), 2f, Ends(l => l.Feet.x > 4f && l.Highest < 0.21f, "it goes on under the ceiling"))
                .Fill(new int3(-6, 2, -2), new int3(8, 2, 2), Stone);
            New("up a layer, a slab and a block", new float3(-3f, 0f, 0.5f), _ => To(90f, Walk), 1.4f, Ends(l => l.Highest > 0.999f && l.Feet.x > 2f, "it walks up all three"))
                .Put(0, 0, 0, Layer).Put(1, 0, 0, Slab).Fill(new int3(2, 0, 0), new int3(9, 0, 0), Stone);
            New("falling 400 blocks onto one layer in the air", new float3(0.5f, 400f, 0.5f), _ => To(0f, 0f), 7f, Ends(l => l.Body.Grounded && math.abs(l.Feet.y - 4.125f) < 0.01f, "it lands on the layer"))
                .Put(0, 4, 0, Layer);
            New("falling 400 blocks onto the ground", new float3(0f, 400f, 0f), _ => To(0f, 0f), 7f, Ends(l => l.Body.Grounded && math.abs(l.Feet.y) < 0.01f, "it lands on the ground"));

            foreach (float z in new[]{ 0.5f, 0.32f, 0.68f })
            foreach ((ushort piece, string name, bool low) in new[]{ (Air, "nothing", true), (Layer, "a layer", true), (Carpet, "a carpet", true), (Slab, "a slab", false), (Stair, "a stair", false) })
            foreach (int height in new[]{ 2, 3 }){
                bool through = height == 3 || low;
                Lane door = New($"doorway {height} high with {name} in it, at {z}", new float3(-3f, 0f, z), _ => To(90f, Walk, height == 3), 1.5f,
                    Ends(l => l.Feet.x > 1f == through, through ? "it gets through" : "it does not get through")).Fill(new int3(0, 0, -4), new int3(0, 4, 4), Stone);
                for (int y = 0; y < height; y++) door.Put(0, y, 0, Air);
                door.Put(0, 0, 0, piece);
            }

            New("gap 1 high", new float3(-3f, 0f, 0.5f), _ => To(90f, Walk), 1.5f, Ends(l => l.Feet.x < 0f, "it does not get through"))
                .Fill(new int3(0, 0, -4), new int3(0, 4, 4), Stone).Put(0, 0, 0, Air);

            Lane diagonal = New("diagonal gap between two blocks", new float3(-0.6f, 0f, -0.6f), t => To(45f + 5f * math.round(math.sin(3f * t)), Sprint, true), 5f, Ends(l => l.Feet.x + l.Feet.z < 0.5f, "it does not slip through"));
            for (int i = 0; i < 6; i++) diagonal.Fill(new int3(i, 0, -1 - i), new int3(i, 2, -i), Stone).Fill(new int3(-1 - i, 0, i), new int3(-i, 2, i), Stone);
            diagonal.Fill(new int3(0, 0, 0), new int3(0, 2, 0), Air);

            Lane ladder = New("ladder of single blocks", new float3(-2f, 0f, 0.5f), _ => To(90f, Walk, true), 5f, Ends(l => l.Highest > 5f, "it climbs them"));
            for (int i = 0; i < 10; i++) ladder.Put(1 + i, i / 2, 0, Stone);

            New("passage 1 wide round two corners", new float3(-5.5f, 0f, 0.5f), t => To(t < 1.6f ? 110f : t < 3.2f ? 20f : 110f, Sprint, true), 4.8f, Ends(l => l.Feet.x > 4f && l.Feet.z > 4f, "it comes round both"))
                .Fill(new int3(-7, 0, -1), new int3(6, 3, 6), Stone).Fill(new int3(-6, 0, 0), new int3(0, 1, 0), Air).Fill(new int3(0, 0, 0), new int3(0, 1, 5), Air).Fill(new int3(0, 0, 5), new int3(5, 1, 5), Air);

            foreach ((ushort piece, string name) in new[]{ (HungCluster, "clusters"), (Post, "columns"), (UpperSlab, "upper slabs") })
                New($"jumping under hanging {name}", new float3(-3f, 0f, 0.5f), _ => To(90f, Walk, true), 3f, Ends(l => l.Feet.x > 8f, "it gets on"))
                    .Fill(new int3(-2, 3, 0), new int3(6, 3, 0), Stone).Fill(new int3(-2, 2, 0), new int3(6, 2, 0), piece);

            Lane flight = New("flying into a wall, a corner and the ground", new float3(-5.5f, 0f, 0.5f), t => t < 2f ? To(90f, 40f) : t < 4f ? To(45f, 40f) : t < 5f ? To(0f, 0f, false, 40f) : To(0f, 0f, false, -40f), 8f,
                Ends(l => math.abs(l.Feet.x - 3.7f) < 0.012f && math.abs(l.Feet.z - 4.7f) < 0.012f && math.abs(l.Feet.y) < 0.012f && l.Highest > 30f, "it was up and comes down in the corner"));
            flight.Flies = true;
            flight.Fill(new int3(4, 0, -6), new int3(4, 80, 6), Stone).Fill(new int3(-6, 0, 5), new int3(4, 80, 5), Stone);

            Lane NewSneak(string name, float3 start, Func<float, Keys> keys, float seconds, Func<Lane, string> end){
                Lane lane = New("sneaking " + name, start, keys, seconds, end);
                lane.Sneaks = true;
                return lane;
            }

            // The body reaches over an edge until two tolerances of it are left on the block
            const float over = 0.3f - 2f * VoxelBoxMover.Tolerance;
            NewSneak("over the edge of a block", new float3(0.5f, 1f, 0.5f), _ => To(90f, Sneak), 1.5f, Ends(l => math.abs(l.Feet.x - 1f - over) < 1e-3f && l.Feet.y > 0.999f && l.Body.Grounded, "it stands at the edge"))
                .Put(0, 0, 0, Stone);
            NewSneak("into the corner of a block", new float3(0.5f, 1f, 0.5f), _ => To(215f, Sneak), 2f, Ends(l => math.cmax(math.abs(l.Feet.xz + over)) < 1e-3f && l.Feet.y > 0.999f, "it stands at the corner"))
                .Put(0, 0, 0, Stone);
            NewSneak("along an edge", new float3(0.5f, 1f, -3f), _ => To(30f, Sneak), 2f, Ends(l => math.abs(l.Feet.x - 1f - over) < 1e-3f && l.Feet.z > 0.4f && l.Feet.y > 0.999f, "it slides along"))
                .Fill(new int3(0, 0, -5), new int3(0, 0, 5), Stone);
            NewSneak("across blocks that touch at their corners", new float3(0.5f, 1f, 0.5f), _ => To(45f, Sneak), 2f, Ends(l => l.Feet.x > 2.5f && l.Feet.z > 2.5f && l.Feet.y > 0.999f, "it goes across"))
                .Put(0, 0, 0, Stone).Put(1, 0, 1, Stone).Put(2, 0, 2, Stone).Put(3, 0, 3, Stone);
            NewSneak("against a wall at an edge", new float3(0.5f, 1f, 0.5f), _ => To(60f, Sneak), 2f, Ends(l => math.abs(l.Feet.x - 0.7f) < 0.012f && math.abs(l.Feet.z - 1f - over) < 1e-3f && l.Feet.y > 0.999f, "it stands between both"))
                .Put(0, 0, 0, Stone).Fill(new int3(1, 0, -2), new int3(1, 3, 4), Stone);
            NewSneak("from the edge it was set down at", new float3(1f + over, 1f, 0.5f), _ => To(90f, Sneak), 1f, Ends(l => math.abs(l.Feet.x - 1f - over) < 1e-3f && l.Feet.y > 0.999f, "it still stands there"))
                .Put(0, 0, 0, Stone);
            foreach ((ushort piece, string name) in new[]{ (Layer, "a layer"), (Slab, "a slab"), (Stair, "a stair") })
            foreach (float outward in new[]{ 30f, 45f, 60f, 75f }){
                float to = 90f - outward;
                NewSneak($"along an edge, {outward} degrees outward, up {name}", new float3(-0.5f, 1f, 1f + over), _ => To(to, Sneak), 5f, Ends(l => l.Feet.x > 0.5f && l.Feet.y > (piece == Stair ? 1.999f : piece == Slab ? 1.499f : 1.124f), "it gets up"))
                    .Fill(new int3(-3, 0, 0), new int3(12, 0, 0), Stone).Put(0, 1, 0, piece).Fill(new int3(1, 1, 0), new int3(12, 1, 0), piece == Stair ? Stone : piece);
            }

            NewSneak("off a slab", new float3(0.5f, 0.5f, 0.5f), _ => To(90f, Sneak), 1f, Ends(l => l.Feet.x > 1.8f && l.Feet.y < 0.01f, "a slab is no edge"))
                .Put(0, 0, 0, Slab);
            NewSneak("down stairs", new float3(4.5f, 2f, 0.5f), _ => To(270f, Sneak), 3f, Ends(l => l.Feet.x < -0.5f && l.Feet.y < 0.01f, "it walks down"))
                .Put(0, 0, 0, Stair).Put(1, 0, 0, Stone).Put(1, 1, 0, Stair).Fill(new int3(2, 0, 0), new int3(5, 1, 0), Stone);
            NewSneak("up a layer, a slab and a block", new float3(-1f, 0f, 0.5f), _ => To(90f, Sneak), 3f, Ends(l => l.Feet.y > 0.999f && l.Feet.x > 2f, "it walks up all three"))
                .Put(0, 0, 0, Layer).Put(1, 0, 0, Slab).Fill(new int3(2, 0, 0), new int3(9, 0, 0), Stone);
            NewSneak("off a block with a jump", new float3(0.5f, 1f, 0.5f), t => To(90f, Sneak, t > 0.7f), 2.5f, Ends(l => l.Feet.x > 2f && l.Feet.y < 1.3f, "it jumps off"))
                .Put(0, 0, 0, Stone);
            NewSneak("in the air over an edge", new float3(0.9f, 5.9f, 0.5f), _ => To(90f, Sneak), 1f, Ends(l => l.Feet.x > 2f && l.Feet.y < 0.01f, "nothing holds it"))
                .Put(0, 4, 0, Stone);
            foreach ((ushort low, ushort high, string name, bool through) in new[]{ (Slab, Air, "over a slab", true), (Air, UpperSlab, "under an upper slab", true), (Slab, UpperSlab, "between two slabs", false), (Air, Stone, "1 high", false) })
                NewSneak("through a gap " + name, new float3(-1.5f, 0f, 0.5f), _ => To(90f, Sneak), 2.5f, Ends(l => l.Feet.x > 1.5f == through, through ? "it gets through" : "it does not get through"))
                    .Fill(new int3(0, 0, -4), new int3(1, 4, 4), Stone).Fill(new int3(0, 0, 0), new int3(1, 0, 0), low).Fill(new int3(0, 1, 0), new int3(1, 1, 0), high);
            return lanes;
        }

        [Test]
        public void EveryLane([Values(240, 60, 10, 2, 0)] int framesPerSecond){
            using BodyWorld world = new();
            List<Lane> lanes = Lanes(world);
            Run(lanes, framesPerSecond);
        }

        private static void Run(List<Lane> lanes, int framesPerSecond){
            foreach (Lane lane in lanes) lane.Start();
            bool more = true;
            float at = 0f;
            for (int frame = 0; more; frame++){
                float time = FrameTime(framesPerSecond, frame);
                more = false;
                foreach (Lane lane in lanes){
                    if (at >= lane.Seconds || lane.Fault != null) continue;
                    lane.Move(at, time);
                    more = true;
                }

                at += time;
            }

            List<string> wrong = new();
            foreach (Lane lane in lanes)
                if (lane.Finish() is{ } fault)
                    wrong.Add(fault);
            Assert.IsEmpty(wrong, $"{wrong.Count} of {lanes.Count} lanes:\n{string.Join("\n", wrong)}");
        }

        /// <summary>Blocks appear and vanish in and around a body that runs and jumps, one in every frame.</summary>
        [Test]
        public void BlocksChangeAroundAMovingBody([Values(1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u)] uint seed){
            using BodyWorld world = new();
            Random random = new(seed * 7919);
            Keys keys = default;
            float3 home = new(0.5f, 6f, 0.5f);
            Lane lane = new(world, 0, $"seed {seed}"){ Feet = home, Keys = _ => keys };
            lane.Start();
            int inside = 0;
            for (int frame = 0; frame < 1500 && lane.Fault == null; frame++){
                if (frame % 30 == 0) keys = To(random.NextFloat(360f), random.NextBool() ? Sprint : Walk, random.NextBool());
                int3 cell = (int3)math.floor(lane.Feet) + random.NextInt3(new int3(-1, -1, -1), new int3(2, 3, 2));
                if (cell.y > -Floor) lane.Put(cell.x, cell.y, cell.z, random.NextBool() ? Air : (ushort)random.NextInt(1, Kinds));
                if (world.Depth(lane.Feet + new float3(0f, Floor, 0f), Player) > BodyWatch.Rounding) inside++;
                lane.Move(0f, random.NextInt(40) == 0 ? 0.5f : 1f / 60f);
                if (math.cmax(math.abs(lane.Feet.xz)) < 40f && lane.Feet.y > 4 - Floor) continue;
                lane.Feet = home;
                lane.Body = default;
                lane.Watch.Placed(home);
            }

            Assert.IsNull(lane.Finish());
            Assert.Greater(inside, 50, "enough blocks appear in the body");
        }

        /// <summary>A block goes away under a sneaking body: it falls. One put in front of it carries it on, as when building a bridge.</summary>
        [Test]
        public void SneakingOnABridge(){
            using BodyWorld world = new();
            Lane lane = new(world, 0, "bridge"){ Sneaks = true, Feet = new float3(0.5f, 3f, 0.5f), Keys = _ => To(90f, Sneak) };
            lane.Put(0, 2, 0, Stone).Start();
            for (int length = 1; length <= 5; length++){
                for (int i = 0; i < 60; i++) lane.Move(0f, 1f / 60f);
                Assert.AreEqual(length + 0.28f, lane.Feet.x, 1e-3f, $"at the end of {length} blocks");
                Assert.AreEqual(3f, lane.Feet.y, 1e-4f);
                Assert.IsTrue(lane.Body.Grounded);
                lane.Put(length, 2, 0, Stone);
            }

            lane.Put(5, 2, 0, Air).Put(4, 2, 0, Air);
            for (int i = 0; i < 60; i++) lane.Move(0f, 1f / 60f);
            Assert.IsNull(lane.Finish());
            Assert.AreEqual(0f, lane.Feet.y, 1e-3f, "it falls when the blocks go away");
        }

        /// <summary>The check itself finds a body in a block, in a slab, in what is not loaded and below the world, and none beside them.</summary>
        [Test]
        public void TheWatch_FindsFaults(){
            using BodyWorld world = new();
            world[3, Floor, 0] = Stone;
            world[5, Floor, 0] = Slab;
            world.World.LoadedTo = 100;
            BodyWatch watch = new(world.Shapes, Player, 2f);

            float Depth(float x, float y) => watch.Depth(ref world.World, new float3(x, y, 0.5f), out string _);
            string See(float x, float y, bool held = false) => watch.See(ref world.World, new float3(x, y, 0.5f), held, 1f);

            Assert.AreEqual(0f, Depth(0.5f, Floor), 1e-4f, "on the ground");
            Assert.AreEqual(0f, Depth(2.7f, Floor), 1e-4f, "beside the block");
            Assert.AreEqual(0.1f, Depth(2.8f, Floor), 1e-3f, "in the block");
            Assert.AreEqual(0f, Depth(5.5f, Floor + 0.5f), 1e-4f, "on the slab");
            Assert.AreEqual(0.2f, Depth(5.5f, Floor + 0.3f), 1e-3f, "in the slab");
            watch.Placed(new float3(0.5f, Floor, 0.5f));
            Assert.IsNull(See(0.6f, Floor));
            StringAssert.Contains("deep in voxel 1", See(2.8f, Floor));
            StringAssert.Contains("not loaded", See(99.9f, Floor + 3f));
            Assert.IsNull(See(99.9f, Floor + 3f), "it stands still while a chunk is gone");
            StringAssert.Contains("below the world", See(0.5f, -5f));
            Assert.IsNull(See(0.5f, Floor, true));
            Assert.IsNull(See(0.5f, Floor, true));
            StringAssert.Contains("held", See(0.5f, Floor, true));
            Assert.AreEqual(3f, watch.LongestHold);
        }
    }
}
