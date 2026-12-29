using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.WorldGen.Density;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The strip of beach sand along the water (DEC-1224, <see cref="ShorePass" />) on drawn waters: how open the water is
    ///     sets its width, two waters' beaches meet without a line between them, two chunks agree at their border, and a noise
    ///     keeps its edges and its ends from running straight.
    /// </summary>
    [Category(TestAreas.Water)]
    public unsafe class ShoreSandTests{
        private const int Span = DensityLayout.BiomeSpan, Pad = DensityLayout.BiomePadding, Size = DensityLayout.ChunkSize;
        private const float Rim = 3.4f, Width = 14f, Inland = -0.11f, By = 4f, Coast = -0.3f;

        /// <summary>The columns around a chunk whose beaches read nothing outside the padded biome map.</summary>
        private const int From = 2 * ShorePass.Reach - Pad, To = Size - From;

        /// <summary>Runs <paramref name="ask" /> for every column a chunk at <paramref name="origin" /> decides by itself.</summary>
        private static T[,] Ask<T>(Func<int2, bool> water, int2 origin, Asked<T> ask){
            byte* wet = stackalloc byte[Span * Span];
            for (int z = 0; z < Span; z++)
            for (int x = 0; x < Span; x++)
                wet[z * Span + x] = water(origin + new int2(x, z) - Pad) ? (byte)1 : (byte)0;
            DensityChunkBuffers b = new(){ Wet = wet, Shore = ShoreMap.Allocate(Allocator.Temp) };
            T[,] o = new T[To - From, To - From];
            for (int x = From; x < To; x++)
            for (int z = From; z < To; z++)
                o[x - From, z - From] = ask(ref b, x, z);
            b.Shore.Free(Allocator.Temp);
            return o;
        }

        private delegate T Asked<out T>(ref DensityChunkBuffers b, int x, int z);

        private static float[,] Inside(Func<int2, bool> water, int2 origin){
            return Ask(water, origin, (ref DensityChunkBuffers b, int x, int z) => {
                if (b.Shore.Made == 0) ShorePass.Make(ref b.Shore, b.Wet);
                return ShorePass.Inside(ref b.Shore, x, z, Rim, Width, out _);
            });
        }

        private static bool[,] Beach(Func<int2, bool> water, int2 origin, Func<int2, float> continentalness, float by){
            return Ask(water, origin, (ref DensityChunkBuffers b, int x, int z) =>
                ShorePass.Beach(ref b, x, z, origin + new int2(x, z), 1337, continentalness(origin + new int2(x, z)), Rim, Width, Inland, by));
        }

        private static Func<int2, bool> Pond(float2 centre, float radius){
            return p => math.distance(p, centre) <= radius;
        }

        /// <summary>Blocks of sand on the row through the water's middle, from the water at x &lt; 0 inland, without the noise.</summary>
        private static int Blocks(Func<int2, bool> water, int row){
            bool[,] sand = Beach(water, 0, _ => Coast, 0f);
            return Enumerable.Range(0, To).TakeWhile(x => sand[x - From, row - From]).Count();
        }

        /// <summary>The sea and a lake have the wide beach, ponds up to 22 blocks across a rim of 3 to 4 blocks, a few blocks of water none.</summary>
        [TestCase(1000f, 13, 14)]
        [TestCase(40f, 13, 14)]
        [TestCase(11f, 3, 4)]
        [TestCase(7f, 3, 3)]
        [TestCase(4.5f, 0, 0)]
        public void TheWaterSetsTheWidth(float radius, int least, int most){
            Assert.That(Blocks(Pond(new float2(-radius - 0.5f, 16f), radius), 16), Is.InRange(least, most), "blocks of sand beside the water");
        }

        /// <summary>Without the noise the edge along a straight shore lies on one line: no teeth where some columns are read and others are not.</summary>
        [Test]
        public void AStraightShore_HasNoTeeth(){
            float[,] d = Inside(p => p.x < 0, 0);
            for (int x = 1; x < To; x++)
            for (int z = From + 1; z < To; z++)
                Assert.AreEqual(d[x - From, 0], d[x - From, z - From], $"{x} blocks from the water");
        }

        /// <summary>Each water keeps its own beach where two meet: the strips join, and nothing cuts them off along the middle.</summary>
        [Test]
        public void TwoWaters_JoinTheirBeaches(){
            Func<int2, bool> sea = p => p.x < -8, pond = Pond(new float2(24f, 16f), 7f);
            float[,] both = Inside(p => sea(p) || pond(p), 0), first = Inside(sea, 0), second = Inside(pond, 0);
            for (int x = From; x < To; x++)
            for (int z = From; z < To; z++)
                Assert.AreEqual(math.max(first[x - From, z - From], second[x - From, z - From]), both[x - From, z - From], $"column ({x}, {z})");
        }

        /// <summary>The noise moves the edge of a full beach by several blocks along a straight shore, and leaves no long straight piece.</summary>
        [Test]
        public void TheNoise_BendsTheEdge(){
            int[] edge = new int[256];
            for (int chunk = 0; chunk < edge.Length / Size; chunk++){
                bool[,] sand = Beach(p => p.x < 0, new int2(0, chunk * Size), _ => Coast, By);
                for (int z = 0; z < Size; z++) edge[chunk * Size + z] = Enumerable.Range(0, To).TakeWhile(x => sand[x - From, z - From]).Count();
            }

            Assert.That(edge.Max() - edge.Min(), Is.InRange(3, 7), "blocks the edge moves");
            Assert.That(edge.Min(), Is.GreaterThanOrEqualTo(11), "the beach stays wide");
            int run = 1, longest = 1;
            for (int i = 1; i < edge.Length; i++) longest = math.max(longest, run = edge[i] == edge[i - 1] ? run + 1 : 1);
            Assert.Less(longest, 12, "blocks in one line");
        }

        /// <summary>Towards the land the beaches end on a bent line; the rim of a pond ends without the noise, so it stays closed.</summary>
        [Test]
        public void TheEnd_BendsAtOpenWaterOnly(){
            // The continentalness rises along the shore, one hundredth in eight blocks as in the shipped world's coast band.
            float Slope(int2 p) => Inland + (p.y - 16) * 0.00125f;
            bool[,] sea = Beach(p => p.x < 0, 0, Slope, By), pond = Beach(Pond(new float2(-7f, 16f), 7f), 0, Slope, By);
            int[] ends = Enumerable.Range(0, 10).Select(x => Enumerable.Range(From, To - From).Count(z => sea[x - From, z - From])).ToArray();
            Assert.Greater(ends.Max() - ends.Min(), 1, "the end moves");
            for (int z = From; z < To; z++)
                if (pond[-From, z - From]) Assert.Less(z, 16, "a pond's rim ends at the line");
            Assert.IsTrue(pond[-From, 15 - From]);
        }

        /// <summary>
        ///     Jungle and CloudForest: sand only at water at least half open, mud at the other. So a pond has mud alone, a lake
        ///     sand alone, and at no size, on no side and at no end of the coast band does mud lie behind sand. Only where a lake's
        ///     beach just reaches another, closed water may a corner of its sand lie before that water's mud.
        /// </summary>
        [Test]
        public void JungleShores_HaveNoMudBehindSand(){
            const float least = 0.5f;
            List<(string Name, Func<int2, bool> Water)> waters = new();
            for (int radius = 6; radius <= 60; radius += 3){
                int r = radius;
                waters.Add(($"round, radius {r}", Pond(new float2(-r - 0.5f, 16f), r)));
            }

            for (int i = 0; i < 6; i++){
                float length = 24f + 4f * i;
                float2 shift = new(100f * i, 37f * i);
                waters.Add(($"bays {i}", p => noise.snoise((p + shift) / length) > 0.3f));
            }

            (string Name, Func<int2, float> Value)[] lands ={
                ("coast", _ => Coast), ("ends inland", p => Inland + (p.x - 10) * 0.001f), ("ends along the shore", p => Inland + (p.y - 16) * 0.001f)
            };
            int mud = 0, sand = 0, sandOnly = 0, mudOnly = 0, corners = 0;
            foreach ((string name, Func<int2, bool> water) in waters)
            foreach ((string land, Func<int2, float> value) in lands){
                if (land != "coast" && name.StartsWith("round") && !name.EndsWith("8")) continue; // two sizes at the ends are enough
                bool[,] beach = Ask(water, 0, (ref DensityChunkBuffers b, int x, int z) => !water(new int2(x, z)) &&
                    ShorePass.Beach(ref b, x, z, new int2(x, z), 1337, value(new int2(x, z)), Rim, Width, Inland, By, least));
                bool[,] free = Ask(water, 0, (ref DensityChunkBuffers b, int x, int z) =>
                    ShorePass.Beach(ref b, x, z, new int2(x, z), 1337, value(new int2(x, z)), 15f, 15f, -0.095f, 0f, least));
                int s = 0, m = 0;
                for (int x = From; x < To; x++)
                for (int z = From; z < To; z++){
                    if (beach[x - From, z - From]) s++;
                    if (water(new int2(x, z)) || beach[x - From, z - From] || free[x - From, z - From] || !Nearest(water, new int2(x, z), 6, out int2 wet)) continue;
                    m++;
                    bool behind = false;
                    for (int step = 1; step < 6 && !behind; step++){
                        int2 at = (int2)math.round(math.lerp(new float2(x, z), wet, step / 6f));
                        behind = math.cmin(at) >= From && math.cmax(at) < To && beach[at.x - From, at.y - From];
                    }

                    if (!behind) continue;
                    corners++;
                    Assert.IsFalse(name.StartsWith("round"), $"{name}, {land}: mud at ({x}, {z}) behind sand");
                }

                sand += s;
                mud += m;
                if (land != "coast" || !name.StartsWith("round")) continue;
                if (s > 0 && m == 0) sandOnly++;
                if (s == 0 && m > 0) mudOnly++;
            }

            TestContext.WriteLine($"sand {sand}, mud {mud}, of it behind a corner of sand {corners}; round waters with sand alone {sandOnly}, with mud alone {mudOnly}");
            Assert.Greater(math.min(sand, mud), 1000, "both are there");
            Assert.Less(corners, mud / 50, "corners of sand before mud");
            Assert.Greater(math.min(sandOnly, mudOnly), 3, "small waters have mud alone, large ones sand alone");
        }

        /// <summary>The wet column nearest to <paramref name="at" /> within <paramref name="reach" /> blocks.</summary>
        private static bool Nearest(Func<int2, bool> water, int2 at, int reach, out int2 wet){
            wet = default;
            int best = reach * reach + 1;
            for (int dz = -reach; dz <= reach; dz++)
            for (int dx = -reach; dx <= reach; dx++){
                int r = dx * dx + dz * dz;
                if (r >= best || !water(at + new int2(dx, dz))) continue;
                best = r;
                wet = at + new int2(dx, dz);
            }

            return best <= reach * reach;
        }

        /// <summary>
        ///     The flora ring asks for beaches whose water lies past the padded biome map. In whatever order it asks, and whatever
        ///     tiles are known by then, a column gets the answer of a map that is known altogether: a tile that matters is reported missing.
        /// </summary>
        [Test]
        public void MissingWater_IsAskedFor_AndNeverChangesAnAnswer(){
            const int ring = DensityLayout.FloraRing, tiles = ShoreMap.Tiles, first = (ShoreMap.Margin - Pad) / ShoreMap.Tile, last = (ShoreMap.Margin + Size + Pad) / ShoreMap.Tile;
            Random random = new(77);
            int asked = 0, repeated = 0, filled = 0, sand = 0;
            for (int k = 0; k < 12; k++){
                float length = 14f + 6f * k, share = random.NextFloat(-0.2f, 0.4f);
                float2 shift = random.NextFloat2(1000f);
                bool Water(int2 p) => noise.snoise((p + shift) / length) > share;
                byte* wet = stackalloc byte[Span * Span];
                for (int z = 0; z < Span; z++)
                for (int x = 0; x < Span; x++)
                    wet[z * Span + x] = Water(new int2(x, z) - Pad) ? (byte)1 : (byte)0;
                DensityChunkBuffers all = new(){ Wet = wet, Shore = ShoreMap.Allocate(Allocator.Temp) }, some = new(){ Wet = wet, Shore = ShoreMap.Allocate(Allocator.Temp) };
                ShorePass.Make(ref all.Shore, wet);
                ShorePass.Make(ref some.Shore, wet);
                for (int t = 0; t < tiles * tiles; t++){
                    if (t % tiles >= first && t % tiles < last && t / tiles >= first && t / tiles < last) continue;
                    Know(ref all.Shore, t, Water);
                    if (random.NextInt(6) < k % 4) Know(ref some.Shore, t, Water);
                }

                float least = k % 3 == 0 ? 0.5f : 0f;
                for (int i = 0; i < 700; i++){
                    int2 at = random.NextInt2(-ring, Size + ring);
                    if (math.all(at >= 0 & at < Size)) continue;
                    float value = random.NextBool() ? Coast : Inland + random.NextFloat(-0.02f, 0.02f);
                    bool Asks(ref DensityChunkBuffers b) => ShorePass.Beach(ref b, at.x, at.y, at, 1337, value, Rim, Width, Inland, By, least);
                    bool expected = Asks(ref all);
                    some.Shore.Missing = 0;
                    bool answer = Asks(ref some);
                    if (some.Shore.Missing != 0) repeated++;
                    while (some.Shore.Missing != 0){
                        Assert.AreEqual(0, some.Shore.Missing & some.Shore.Known, "a known tile is not missing");
                        for (int t = 0; t < tiles * tiles; t++)
                            if ((some.Shore.Missing >> t & 1) != 0){
                                Know(ref some.Shore, t, Water);
                                filled++;
                            }

                        some.Shore.Missing = 0;
                        answer = Asks(ref some);
                    }

                    asked++;
                    if (expected) sand++;
                    Assert.AreEqual(expected, answer, $"water {k}, column {at}");
                }

                Assert.AreEqual(0, all.Shore.Missing);
                all.Shore.Free(Allocator.Temp);
                some.Shore.Free(Allocator.Temp);
            }

            TestContext.WriteLine($"columns {asked}, of them sand {sand}, asked twice {repeated}, tiles filled {filled}");
            Assert.Greater(math.min(sand, asked - sand), 500, "sand and none");
            Assert.Greater(repeated, 50, "answers that needed more water");
        }

        /// <summary>Writes the wet columns of tile <paramref name="tile" />, as <see cref="ShorePass.Fill{TPrograms}" /> does from the terrain.</summary>
        private static void Know(ref ShoreMap m, int tile, Func<int2, bool> water){
            int2 first = new int2(tile % ShoreMap.Tiles, tile / ShoreMap.Tiles) * ShoreMap.Tile;
            for (int z = first.y; z < first.y + ShoreMap.Tile; z++)
            for (int x = first.x; x < first.x + ShoreMap.Tile; x++)
                if (water(new int2(x, z) - ShoreMap.Margin))
                    m.Wet[2 * z + (x >> 6)] |= 1ul << (x & 63);
            m.Known |= 1ul << tile;
        }

        /// <summary>The columns two chunks both decide get the same answer from both, in x and in z.</summary>
        [Test]
        public void NeighbourChunks_AgreeAtTheirBorder(){
            bool Water(int2 p) => noise.snoise((float2)p / 23f) > 0.25f;
            const int shift = 16;
            float[,] own = Inside(Water, new int2(-64, 32)), east = Inside(Water, new int2(shift - 64, 32)), north = Inside(Water, new int2(-64, 32 + shift));
            int near = 0;
            for (int x = From; x < To; x++)
            for (int z = From; z < To; z++){
                float here = own[x - From, z - From];
                if (x - shift >= From) Assert.AreEqual(here, east[x - shift - From, z - From], $"east {x} {z}");
                if (z - shift >= From) Assert.AreEqual(here, north[x - From, z - shift - From], $"north {x} {z}");
                if (here > 0f) near++;
            }

            Assert.Greater(near, 300, "the water is there");
        }
    }
}
