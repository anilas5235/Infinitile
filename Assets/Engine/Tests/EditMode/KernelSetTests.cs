using System;
using System.Collections.Generic;
using Engine.Scripts.WorldGen.Blending;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The kernel taps of the DistanceBlend material stage (<see cref="KernelSet" />), which the v2 biome passes read
    ///     through the config's material kernel: the lattice stride, the taps against a reference enumeration with the
    ///     biweight weights, the phase of negative columns, and the rejection of widths that are not positive.
    /// </summary>
    [Category(TestAreas.Biomes)]
    public class KernelSetTests{
        [TestCase(2f, 1)]
        [TestCase(8f, 1)]
        [TestCase(15.9f, 1)]
        [TestCase(16f, 2)]
        [TestCase(32f, 2)]
        [TestCase(200f, 2)]
        public void KernelStride_IsClampOfFloorRadiusOverFour(float blendWidth, int stride){
            Assert.AreEqual(stride, KernelSet.StrideFor(blendWidth));
        }

        [TestCase(2f)]
        [TestCase(7f)]
        [TestCase(16f)]
        [TestCase(32f)]
        [TestCase(45f)]
        public void KernelTaps_CoverExactlyTheLatticePointsInsideRWithTheBiweightKernel(float blendWidth){
            KernelSet set = KernelSet.Build(blendWidth, Allocator.Temp, out NativeArray<KernelTap> taps);
            try{
                float r = blendWidth * 0.5f;
                int s = set.Stride;
                Assert.AreEqual(r, set.Radius);
                int reach = 0;
                for (int phase = 0; phase < s * s; phase++){
                    int px = phase % s, pz = phase / s;
                    // Reference: every lattice point with |q − p| < R, in row-major order (z outer, x inner).
                    List<int2> expected = new();
                    int bound = (int)math.ceil(r) + 2;
                    for (int dz = -bound; dz <= bound; dz++)
                    for (int dx = -bound; dx <= bound; dx++)
                        if ((dx + px) % s == 0 && (dz + pz) % s == 0 && dx * dx + dz * dz < r * r)
                            expected.Add(new int2(dx, dz));

                    Assert.AreEqual(expected.Count, set.PhaseCount[phase], $"tap count of phase {phase}");
                    for (int t = 0; t < expected.Count; t++){
                        KernelTap tap = taps[set.PhaseStart[phase] + t];
                        Assert.AreEqual(expected[t], tap.Offset, $"tap order, phase {phase}");
                        float k = 1f - (tap.Offset.x * tap.Offset.x + tap.Offset.y * tap.Offset.y) / (r * r);
                        Assert.AreEqual(k * k, tap.K, 1e-6f, "k(r) = (1 − r²/R²)²");
                        Assert.Greater(tap.K, 0f);
                        reach = math.max(reach, math.cmax(math.abs(tap.Offset)));
                    }
                }

                Assert.AreEqual(reach, set.Reach);
            }
            finally{
                taps.Dispose();
            }
        }

        [Test]
        public void KernelPhase_UsesFloorModuloForNegativeColumns(){
            KernelSet set = KernelSet.Build(32f, Allocator.Temp, out NativeArray<KernelTap> taps);
            taps.Dispose();
            Assert.AreEqual(2, set.Stride);
            Assert.AreEqual(0, set.Phase(0, 0));
            Assert.AreEqual(1, set.Phase(-1, 0));
            Assert.AreEqual(2, set.Phase(0, -1));
            Assert.AreEqual(3, set.Phase(-3, 5));
            Assert.AreEqual(0, set.Phase(-4, -6));
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void KernelTaps_RejectNonPositiveWidths(float blendWidth){
            Assert.Throws<ArgumentOutOfRangeException>(() => KernelSet.Build(blendWidth, Allocator.Temp, out _));
        }
    }
}
