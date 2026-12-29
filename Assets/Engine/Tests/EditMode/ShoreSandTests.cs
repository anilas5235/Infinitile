using System;
using System.Collections.Generic;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using NUnit.Framework;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The strip of beach sand along the water (DEC-1224, <see cref="SurfacePass.ShoreWidth" />) on drawn waters: its edge
    ///     follows the shore without the 4-block steps of the probes, two chunks agree at their border, the size of the water
    ///     sets how wide it is, and a noise keeps its edges and its ends from running straight.
    /// </summary>
    [Category(TestAreas.Water)]
    public unsafe class ShoreSandTests{
        private const int Pad = DensityLayout.BiomePadding, Span = DensityLayout.BiomeSpan, Lattice = DensityLayout.LatticeSize, Size = DensityLayout.ChunkSize;
        private const int WaterLevel = 127;
        private const float Rim = 3f, Width = 13f, Inland = -0.11f, By = 6f;

        /// <summary>The distance and the share of low ground of every column 16 blocks around the chunk at <paramref name="origin" />.</summary>
        private static (float distance, float low)[,] Distances(Func<int2, bool> water, Func<int2, float> ground, int2 origin){
            byte[] wet = new byte[Span * Span];
            for (int z = 0; z < Span; z++)
            for (int x = 0; x < Span; x++)
                wet[z * Span + x] = water(origin + new int2(x, z) - Pad) ? (byte)1 : (byte)0;
            float[] surface = new float[Lattice * Lattice];
            for (int j = 0; j < Lattice; j++)
            for (int i = 0; i < Lattice; i++)
                surface[j * Lattice + i] = ground(origin + new int2(i, j) * DensityLayout.CellXZ - Pad);
            const int ring = 16, n = Size + 2 * ring;
            (float, float)[,] o = new (float, float)[n, n];
            ulong* rows = stackalloc ulong[SurfacePass.WetRowCount];
            byte* cells = stackalloc byte[SurfacePass.WetRowCount * SurfacePass.WetRowCount];
            fixed (byte* w = wet)
                SurfacePass.WetRows(w, rows, cells);
            fixed (float* s = surface)
                for (int x = 0; x < n; x++)
                for (int z = 0; z < n; z++)
                    o[x, z] = (SurfacePass.ShoreDistance(rows, cells, x - ring, z - ring), SurfacePass.ShoreLowGround(rows, cells, s, WaterLevel, x - ring, z - ring));
            return o;
        }

        /// <summary>Along a straight shore the edge of a strip of any width stays on one line: no tooth where a probe lies.</summary>
        [Test]
        public void AStraightShore_HasAStraightEdge([Values(0, 1)] int shift){
            (float distance, float low)[,] d = Distances(p => p.x < shift, _ => WaterLevel, 0);
            for (int x = 16 + shift; x < 48; x++){
                float min = float.MaxValue, max = float.MinValue;
                for (int z = 0; z < 64; z++){
                    min = math.min(min, d[x, z].distance);
                    max = math.max(max, d[x, z].distance);
                    Assert.IsTrue(x == 16 + shift || d[x, z].distance >= d[x - 1, z].distance, "further from the water, never nearer");
                }

                Assert.Less(max - min, 0.1f, $"{x - 16 - shift + 1} blocks from the water");
            }

            Assert.That(d[16 + shift + 7, 20].distance, Is.InRange(4f, 8f), "about 8 blocks from the water");
        }

        /// <summary>
        ///     From the water to the end of the reach the distance never jumps, so no edge stops at the reach however wide the strip
        ///     is there.
        /// </summary>
        [Test]
        public void TheDistance_RunsSmoothlyToTheEndOfItsReach([Values(0, 1)] int shift){
            (float distance, float low)[,] d = Distances(p => p.x < shift, _ => WaterLevel, 0);
            for (int x = 17 + shift; x < 40; x++){
                float step = d[x, 24].distance - d[x - 1, 24].distance;
                Assert.That(step, Is.InRange(0f, 2.2f), $"{x - 16 - shift + 1} blocks from the water");
            }

            Assert.AreEqual(SurfacePass.ShoreReach, d[34 + shift, 24].distance, "nothing beyond the reach");
        }

        /// <summary>
        ///     The width without noise: the rim in raised ground, the full width at low ground, the rim again where the band ends and
        ///     nothing beyond. The noise moves a full beach's edge by several blocks, a rim's by about two at most, and the end too.
        /// </summary>
        [Test]
        public void TheNoise_MovesTheEdgeAndTheEnd(){
            float W(float low, float c, float noise) => SurfacePass.ShoreWidth(low, c, Rim, Width, Inland, By, noise);
            const float coast = -0.3f;
            Assert.AreEqual(Rim, W(0f, coast, 0f), 1e-4f);
            Assert.AreEqual(Width, W(1f, coast, 0f), 1e-4f);
            Assert.AreEqual(Rim, W(1f, Inland - 1e-5f, 0f), 0.05f);
            Assert.AreEqual(0f, W(1f, Inland, 0f));
            Assert.That(W(2f, coast, -0.35f) - W(2f, coast, 0.35f), Is.InRange(3f, 6f), "a full beach");
            Assert.Less(W(1f, coast, 0.35f), W(2f, coast, 0.35f) - 2f, "the change to the rim moves too");
            Assert.That(W(0f, coast, -0.35f) - W(0f, coast, 0.35f), Is.InRange(1f, 2f), "a rim");
            Assert.Greater(W(1f, Inland + 0.001f, 0.35f), 0f, "the band ends further inland");
            Assert.AreEqual(0f, W(1f, Inland - 0.001f, -0.35f), "and nearer the water");
        }

        /// <summary>The columns two chunks both decide (the flora ring) get the same distance from both, in x and in z.</summary>
        [Test]
        public void NeighbourChunks_AgreeAtTheirBorder(){
            bool Water(int2 p) => noise.snoise((float2)p / 23f) > 0.25f;
            float Ground(int2 p) => WaterLevel + 1.5f * noise.snoise((float2)p / 41f + 100f);
            (float, float)[,] own = Distances(Water, Ground, new int2(-64, 32)), east = Distances(Water, Ground, new int2(-32, 32)), north = Distances(Water, Ground, new int2(-64, 64));
            int near = 0;
            for (int x = 0; x < 64; x++)
            for (int z = 0; z < 64; z++){
                if (x >= 32) Assert.AreEqual(own[x, z], east[x - 32, z], $"east {x} {z}");
                if (z >= 32) Assert.AreEqual(own[x, z], north[x, z - 32], $"north {x} {z}");
                if (own[x, z].Item1 < SurfacePass.ShoreReach) near++;
            }

            Assert.Greater(near, 1000, "the water is there");
        }

        /// <summary>
        ///     A round pond in raised ground: none under 30 columns of water, a rim of one to three blocks round 150 columns, and
        ///     at a lake the same rim, or the wide beach where the smooth ground reaches the water.
        /// </summary>
        [TestCase(3f, 0f, 0f, 0.5f)]
        [TestCase(7f, 0f, 1f, 3.5f)]
        [TestCase(30f, 0f, 2f, 5f)]
        [TestCase(30f, 1f, 11f, 16f)]
        public void TheWaterSetsTheWidth(float radius, float low, float from, float to){
            float sum = 0f;
            for (int shift = 0; shift < 4; shift++){
                // The waterline runs through the chunk's middle; the row through the pond's centre crosses the strip.
                float2 centre = new(16 - radius, 16 + shift);
                (float distance, float low)[,] d = Distances(p => math.distance(p, centre) <= radius, _ => WaterLevel + 1f - low, 0);
                float w = math.lerp(Rim, Width, low);
                for (int x = 16 + 17; x < 64; x++)
                    if (d[x, 32 + shift].distance < w) sum += 0.25f;
            }

            Assert.That(sum, Is.InRange(from, to), "blocks of sand beside the water");
        }
    }
}
