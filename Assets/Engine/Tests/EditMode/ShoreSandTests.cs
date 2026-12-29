using System;
using System.Linq;
using Engine.Scripts.WorldGen.Density;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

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
