using System;
using System.Collections.Generic;
using Engine.Scripts.World.Collision;
using NUnit.Framework;
using Unity.Mathematics;
using static Engine.Tests.EditMode.BodyWorld;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.EditMode{
    /// <summary>The lanes in water and lava: swimming, diving, climbing out, lying down and crawling.</summary>
    public partial class BodyEdgeCaseTests{
        // The surface lies 0.1 under the ground beside a pool; an upright body rests 1.4 deep, a lying one 0.3
        private const float Rests = -1.5f, LiesAt = -0.4f;

        /// <summary>Swims upright, or walks where it is dry.</summary>
        private static Keys Swim(float yaw, bool up = false, bool down = false, float speed = Walk){
            return new Keys{ Yaw = yaw, Speed = speed, Jump = up, Down = down };
        }

        /// <summary>Holds sprint and forward; lies as soon as its eye is under water.</summary>
        private static Keys Dive(float yaw, float pitch, bool up = false){
            return new Keys{ Yaw = yaw, Speed = Sprint, Pitch = pitch, Ahead = true, Jump = up };
        }

        private static List<Lane> WaterLanes(BodyWorld world){
            List<Lane> lanes = new();

            Lane New(string name, float3 start, Func<float, Keys> keys, float seconds, Func<Lane, string> end){
                Lane lane = new(world, lanes.Count, name){ Swims = true, Feet = start, Keys = keys, Seconds = seconds, End = end };
                lanes.Add(lane);
                return lane;
            }

            // A pool in the ground, 7 wide
            Lane Pool(string name, int depth, float3 start, Func<float, Keys> keys, float seconds, Func<Lane, string> end, ushort liquid = Water){
                return New(name, start, keys, seconds, end).Fill(new int3(-3, -depth, -3), new int3(3, -1, 3), liquid);
            }

            bool Near(float value, float expected) => math.abs(value - expected) < 0.03f;
            bool Out(Lane lane) => lane.Feet.x > 4.2f && lane.Feet.y > -0.01f;

            // ── Falling in, rising, sinking ──

            Pool("falling 10 blocks into deep water", 12, new float3(0.5f, 10f, 0.5f), _ => Swim(0f, speed: 0f), 1.5f, Ends(l => l.Feet.y is < -3f and > -5.5f && l.Body.Swims, "the water stops it"));
            Pool("falling 400 blocks into deep water", 30, new float3(0.5f, 400f, 0.5f), _ => Swim(0f, speed: 0f), 7f, Ends(l => l.Feet.y is < -14f and > -24f, "the water stops it"));
            Pool("falling 10 blocks into water 1 deep", 1, new float3(0.5f, 10f, 0.5f), _ => Swim(0f, speed: 0f), 1.5f, Ends(l => Near(l.Feet.y, -1f) && l.Body.Grounded && !l.Body.Swims, "it stands on the ground"));
            Pool("rising with the key held", 6, new float3(0.5f, -6f, 0.5f), _ => Swim(0f, true, speed: 0f), 4f, Ends(l => Near(l.Feet.y, Rests) && l.Highest < Rests + 0.1f, "it rests at the surface"));
            Pool("sinking without a key", 3, new float3(0.5f, Rests, 0.5f), _ => Swim(0f, speed: 0f), 4f, Ends(l => Near(l.Feet.y, -3f) && l.Body.Grounded, "it stands on the ground"));
            Pool("not yet sunk after a second", 6, new float3(0.5f, Rests, 0.5f), _ => Swim(0f, speed: 0f), 1f, Ends(l => l.Feet.y is < -1.8f and > -2.1f, "it sinks slowly"));
            Pool("diving with the key held", 6, new float3(0.5f, Rests, 0.5f), _ => Swim(0f, down: true, speed: 0f), 2.2f, Ends(l => Near(l.Feet.y, -6f) && l.Stance == BodyStance.Standing, "it is at the bottom, upright"));

            // ── Out at a bank ──

            foreach (int depth in new[]{ 1, 2, 3, 6 }){
                Pool($"out of water {depth} deep", depth, new float3(0.5f, -depth, 0.5f), _ => Swim(90f, true), 4.5f, Ends(l => Out(l) && (depth == 1 || l.Highest < 0.1f), "it gets out, without a hop"));
                Pool($"out of water {depth} deep, up a bank 1 higher", depth, new float3(0.5f, -depth, 0.5f), _ => Swim(90f, true), 4.5f, Ends(l => l.Feet.x > 4.2f && Near(l.Feet.y, 1f), "it gets onto the bank"))
                    .Fill(new int3(4, 0, -4), new int3(30, 0, 4), Stone);
            }

            Pool("at a bank 2 higher", 3, new float3(0.5f, -3f, 0.5f), _ => Swim(90f, true), 4.5f, Ends(l => l.Feet.x < 3.72f && Near(l.Feet.y, Rests), "it stays in the water"))
                .Fill(new int3(4, 0, -4), new int3(12, 1, 4), Stone);
            Pool("at a bank without the key", 3, new float3(0.5f, -3f, 0.5f), _ => Swim(90f), 3f, Ends(l => l.Feet.x < 3.72f && Near(l.Feet.y, -3f), "it stays on the ground"));
            Pool("at a bank with no room on it", 3, new float3(0.5f, -3f, 0.5f), _ => Swim(90f, true), 4.5f, Ends(l => l.Feet.x < 3.72f && Near(l.Feet.y, Rests), "it stays in the water"))
                .Fill(new int3(4, 1, -4), new int3(12, 4, 4), Stone);
            Pool("into a corner", 3, new float3(0.5f, -3f, 0.5f), _ => Swim(45f, true), 4.5f, Ends(l => math.cmax(l.Feet.xz) > 4.2f && l.Feet.y > -0.01f, "it gets out"));
            foreach ((ushort piece, string name, float height) in new[]{ (Slab, "a slab", 0.5f), (Stair, "a stair", 1f), (Layer, "a layer", 0.125f), (HighLayer, "a high layer", 0.625f) })
                Pool($"up a bank with {name} on it", 3, new float3(0.5f, -3f, 0.5f), _ => Swim(90f, true), 4.5f, Ends(l => l.Feet.x > 4.5f && Near(l.Feet.y, height), "it gets onto it"))
                    .Fill(new int3(4, 0, -4), new int3(4, 0, 4), piece).Fill(new int3(5, 0, -4), new int3(30, 0, 4), piece == Stair ? Stone : piece);
            New("out of a hole 1 x 1", new float3(0.5f, -3f, 0.5f), _ => Swim(90f, true), 3f, Ends(l => l.Feet.x > 1.2f && l.Feet.y > -0.01f, "it gets out"))
                .Fill(new int3(0, -3, 0), new int3(0, -1, 0), Water);
            Pool("out of lava", 3, new float3(0.5f, -3f, 0.5f), _ => Swim(90f, true), 7f, Ends(Out, "it gets out"), Lava);
            Pool("in lava for a second", 3, new float3(-2.5f, -3f, 0.5f), _ => Dive(90f, 0f), 1f, Ends(l => l.Feet.x is < -0.9f and > -1.8f && l.Stance == BodyStance.Standing, "it is slow and does not lie down"), Lava);

            // ── Under ice, gaps, plants ──

            Pool("out of a hole in the ice", 6, new float3(0.5f, -2.5f, 0.5f), _ => Swim(90f, true), 3f, Ends(l => l.Feet.x > 1.2f && l.Feet.y > -0.01f, "it gets out"))
                .Fill(new int3(-3, -1, -3), new int3(3, -1, 3), Stone).Put(0, -1, 0, Air);
            Pool("along under the ice", 6, new float3(-2.5f, -4f, 0.5f), _ => Swim(90f, true), 4f, Ends(l => Near(l.Feet.x, 3.7f) && Near(l.Feet.y, -2.8f), "it is under the ice"))
                .Fill(new int3(-3, -1, -3), new int3(3, -1, 3), Stone);
            foreach (int height in new[]{ 1, 2 })
                Pool($"upright through a gap {height} high", 6, new float3(-2.5f, -6f, 0.5f), _ => Swim(90f), 3f, Ends(l => l.Feet.x > 1f == (height == 2), height == 2 ? "it gets through" : "it does not get through"))
                    .Fill(new int3(0, -6, -3), new int3(0, -1, 3), Stone).Fill(new int3(0, -6, 0), new int3(0, -7 + height, 0), Water);
            Pool("lying through a gap 1 high", 6, new float3(-2.5f, -6f, 0.5f), _ => Dive(90f, -30f), 3f, Ends(l => l.Feet.x > 1f, "it gets through"))
                .Fill(new int3(0, -6, -3), new int3(0, -1, 3), Stone).Put(0, -6, 0, Water);
            New("through a tunnel 1 high, sprint let go in it", new float3(-4.5f, -6f, 0.5f), t => t < 1.6f ? Dive(90f, -30f) : Swim(90f), 6f, Ends(l => l.Feet.x > 9f && l.Stance == BodyStance.Standing, "it gets through and up again"))
                .Fill(new int3(-6, -6, -3), new int3(20, -1, 3), Water).Fill(new int3(0, -6, -3), new int3(7, -1, 3), Stone).Fill(new int3(0, -6, 0), new int3(7, -6, 0), Water);
            Pool("past plants", 3, new float3(-2.5f, -3f, 0.5f), _ => Swim(90f), 1f, Ends(l => l.Feet.x > -0.2f, "they do not slow it"))
                .Fill(new int3(-2, -3, -3), new int3(2, -1, 3), WetFlower);
            foreach ((ushort piece, string name) in new[]{ (Slab, "dry slabs"), (WetSlab, "slabs in the water") })
                Pool($"over {name} on the ground, 2 deep", 2, new float3(-2.5f, -2f, 0.5f), _ => Swim(90f, true), 5f, Ends(Out, "it gets out"))
                    .Fill(new int3(-1, -2, -3), new int3(3, -2, 3), piece);
            Pool("up under a lily pad", 3, new float3(0.5f, -3f, 0.5f), _ => Swim(90f, true, speed: 0f), 3f, Ends(l => Near(l.Feet.y, -1.8f), "it stops under the pad"))
                .Fill(new int3(-1, 0, -1), new int3(1, 0, 1), Carpet);
            Pool("up beside lily pads", 3, new float3(0.5f, -3f, 0.5f), _ => Swim(90f, true), 5f, Ends(Out, "it comes up beside them and gets out"))
                .Fill(new int3(-1, 0, -1), new int3(1, 0, 1), Carpet);

            // ── Lying down, the surface, crawling ──

            New("diving along the view", new float3(-4.5f, -3f, 0.5f), _ => Dive(90f, -45f), 2f, Ends(l => l.Stance == BodyStance.Lying && l.Feet.y < -6f && l.Feet.x > 0.5f, "it lies and goes down"))
                .Fill(new int3(-6, -12, -3), new int3(20, -1, 3), Water);
            New("lying at the surface", new float3(-4.5f, -3f, 0.5f), _ => Dive(90f, 20f), 3f, Ends(l => l.Stance == BodyStance.Lying && Near(l.Feet.y, LiesAt) && l.Feet.x > 7f, "it lies at the surface"))
                .Fill(new int3(-6, -6, -3), new int3(20, -1, 3), Water);
            New("sprinting at the surface", new float3(-4.5f, Rests, 0.5f), _ => Dive(90f, 0f, true), 2f, Ends(l => l.Stance == BodyStance.Standing && l.Feet.x < 3.5f && Near(l.Feet.y, Rests), "it stays upright and slow"))
                .Fill(new int3(-6, -6, -3), new int3(20, -1, 3), Water);
            New("sprinting on dry land", new float3(-4.5f, 0f, 0.5f), _ => Dive(90f, 0f), 1f, Ends(l => l.Stance == BodyStance.Standing && l.Feet.x > 4f, "it does not lie down"));
            New("sprinting through water 1 deep", new float3(-4.5f, -1f, 0.5f), _ => Dive(90f, 0f), 2f, Ends(l => l.Stance == BodyStance.Standing && l.Feet.x is > 1f and < 2.6f, "it wades"))
                .Fill(new int3(-6, -1, -3), new int3(20, -1, 3), Water);
            New("sprinting and jumping through water 1 deep", new float3(-4.5f, -1f, 0.5f), _ => Dive(90f, 0f, true), 2f, Ends(l => l.Feet.x is > 1f and < 2.6f && l.Highest > 0.1f, "hopping is no faster than wading"))
                .Fill(new int3(-6, -1, -3), new int3(20, -1, 3), Water);
            Pool("sprinting and jumping out of water 1 deep", 1, new float3(0.5f, -1f, 0.5f), _ => Dive(90f, 0f, true), 3f, Ends(l => l.Feet.x > 13f, "it is fast again on land"));
            New("from under water onto a beach", new float3(-4.5f, -3f, 0.5f), _ => Dive(90f, 20f), 4.5f, Ends(l => l.Stance == BodyStance.Standing && l.Feet.x > 9.5f && Near(l.Feet.y, 0f), "it comes out and gets up"))
                .Fill(new int3(-6, -4, -3), new int3(8, -1, 3), Water).Fill(new int3(0, -4, -3), new int3(8, -4, 3), Stone)
                .Fill(new int3(3, -3, -3), new int3(8, -3, 3), Stone).Fill(new int3(6, -2, -3), new int3(8, -2, 3), Stone);
            New("upright onto a beach", new float3(-4.5f, Rests, 0.5f), _ => Swim(90f, true), 7f, Ends(l => l.Feet.x > 9.2f && l.Feet.y > -0.01f, "it comes out"))
                .Fill(new int3(-6, -4, -3), new int3(8, -1, 3), Water).Fill(new int3(0, -4, -3), new int3(8, -4, 3), Stone)
                .Fill(new int3(3, -3, -3), new int3(8, -3, 3), Stone).Fill(new int3(6, -2, -3), new int3(8, -2, 3), Stone);

            // A passage from the pool into the rock, 6 long
            Lane Passage(string name, float seconds, Func<Lane, string> end, bool up = false){
                return Pool(name, 3, new float3(-2.5f, -2.5f, 0.5f), t => Dive(90f, 20f, up && t > 1f), seconds, end)
                    .Fill(new int3(4, 0, -3), new int3(9, 3, 3), Stone).Fill(new int3(4, 0, 0), new int3(9, 0, 0), Air);
            }

            Passage("out of the water into a passage 1 high", 2.2f, Ends(l => l.Stance == BodyStance.Lying && l.Feet.x is > 4.2f and < 8f && Near(l.Feet.y, 0f) && l.Highest < 0.05f, "it crawls"));
            Passage("jumping in a passage 1 high", 2.2f, Ends(l => l.Stance == BodyStance.Lying && l.Feet.x is > 4f and < 8f && l.Highest < 0.05f, "it does not jump"), true);
            Passage("through a passage 1 high", 7f, Ends(l => l.Stance == BodyStance.Standing && l.Feet.x > 10.5f && Near(l.Feet.y, 0f), "it gets up behind it"));
            Passage("into a passage a block and a half high", 2.8f, Ends(l => l.Stance == BodyStance.Sneaking && l.Feet.x is > 4.2f and < 9.7f, "it gets up as far as there is room"))
                .Fill(new int3(4, 1, 0), new int3(9, 1, 0), UpperSlab);
            New("beside a passage 1 high on dry land", new float3(-2.5f, 0f, 0.5f), _ => Dive(90f, 0f), 1.5f, Ends(l => l.Stance == BodyStance.Standing && l.Feet.x < 1.72f, "it does not crawl into it"))
                .Fill(new int3(2, 0, -3), new int3(6, 3, 3), Stone).Fill(new int3(2, 0, 0), new int3(6, 0, 0), Air);

            // ── Steps and columns of water, wading ──

            New("up a step in a river", new float3(-2.5f, Rests, 0.5f), _ => Swim(90f, true), 3f, Ends(l => l.Feet.x > 1f && Near(l.Feet.y, Rests + 2f), "it is at the upper surface"))
                .Fill(new int3(-6, -3, -3), new int3(14, -1, 3), Water).Fill(new int3(0, 0, -3), new int3(14, 1, 3), Water);
            New("down a step in a river", new float3(2.5f, Rests + 2f, 0.5f), _ => Swim(270f, true), 3f, Ends(l => l.Feet.x < -1f && Near(l.Feet.y, Rests), "it is at the lower surface"))
                .Fill(new int3(-14, -3, -3), new int3(14, -1, 3), Water).Fill(new int3(0, 0, -3), new int3(14, 1, 3), Water);
            New("up a column of water", new float3(0.5f, 0f, 0.5f), _ => Swim(0f, true, speed: 0f), 4f, Ends(l => Near(l.Feet.y, 4.5f), "it rests at the top"))
                .Fill(new int3(0, 0, 0), new int3(0, 5, 0), Water);
            New("out of the side of a column of water", new float3(0.5f, 4.5f, 0.5f), _ => Swim(90f), 2f, Ends(l => l.Feet.x > 1.5f && Near(l.Feet.y, 0f), "it falls out"))
                .Fill(new int3(0, 0, 0), new int3(0, 5, 0), Water);
            Pool("jumping in water 1 deep", 1, new float3(0.5f, -1f, 0.5f), _ => Swim(0f, true, speed: 0f), 2f, Ends(l => l.Highest is > 0.2f and < 0.26f && l.Feet.y > -1.01f && !l.Body.Swims, "it jumps as on land"));
            Pool("sneaking at an edge under water", 1, new float3(-0.5f, -1f, 0.5f), _ => Swim(90f, down: true), 2f, Ends(l => l.Feet.x is > 1.2f and < 1.3f && Near(l.Feet.y, -1f) && l.Stance == BodyStance.Sneaking, "it stands at the edge"))
                .Fill(new int3(1, -4, -3), new int3(3, -1, 3), Water);
            return lanes;
        }

        [Test]
        public void EveryLaneInWater([Values(240, 60, 10, 2, 0)] int framesPerSecond){
            using BodyWorld world = new();
            Run(WaterLanes(world), framesPerSecond);
        }

        /// <summary>Water, plants in it, ice and rock appear and vanish around a body that swims, dives and climbs.</summary>
        [Test]
        public void WaterChangesAroundASwimmingBody([Values(1u, 2u, 3u, 4u)] uint seed){
            using BodyWorld world = new();
            Random random = new(seed * 6007);
            Keys keys = default;
            float3 home = new(0.5f, -4f, 0.5f);
            Lane lane = new(world, 0, $"seed {seed}"){ Swims = true, Feet = home, Keys = _ => keys };
            lane.Fill(new int3(-8, -8, -8), new int3(8, -1, 8), Water).Start();
            ushort[] pieces = { Water, Water, Water, WetFlower, WetSlab, Lava, Air, Stone, Slab };
            int swam = 0, lay = 0;
            for (int frame = 0; frame < 1500 && lane.Fault == null; frame++){
                if (frame % 30 == 0) keys = new Keys{
                    Yaw = random.NextFloat(360f), Speed = random.NextBool() ? Sprint : Walk, Pitch = random.NextFloat(-80f, 80f),
                    Ahead = random.NextBool(), Jump = random.NextBool(), Down = random.NextInt(4) == 0
                };
                int3 cell = (int3)math.floor(lane.Feet) + random.NextInt3(new int3(-1, -1, -1), new int3(2, 3, 2));
                if (cell.y > -20) lane.Put(cell.x, cell.y, cell.z, pieces[random.NextInt(pieces.Length)]);
                lane.Move(0f, random.NextInt(40) == 0 ? 0.5f : 1f / 60f);
                if (lane.Body.Swims) swam++;
                if (lane.Stance == BodyStance.Lying) lay++;
                if (math.cmax(math.abs(lane.Feet.xz)) < 8f && lane.Feet.y is > -12f and < 6f) continue;
                lane.Feet = home;
                lane.Body = default;
                lane.Watch.Placed(home);
            }

            Assert.IsNull(lane.Finish());
            Assert.Greater(swam, 300, "it swims for long enough");
            Assert.Greater(lay, 50, "it lies for long enough");
        }
    }
}
