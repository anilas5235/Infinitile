using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The flora density factor that the v2 surface rules read for their density conditions and the forest-floor
    ///     flag (SurfacePass): clearings at 0, groves at 2, mean 1, with the settings' default wavelength and contrast.
    /// </summary>
    [Category(TestAreas.Flora)]
    public class FloraDensityFactorTests{
        [Test]
        public void DensityFactor_SpansZeroToTwoWithMeanOne(){
            WorldGenSettings s = ScriptableObject.CreateInstance<WorldGenSettings>();
            float wavelength = s.FlowersDensityWavelength, contrast = s.FlowersDensityContrast;
            Object.DestroyImmediate(s);
            float sum = 0f, min = float.MaxValue, max = float.MinValue;
            const int n = 512;
            for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++){
                float m = FloraPlacement.DensityFactor(x, z, TestFixtures.Seed, (int)FloraDensity.Flowers, wavelength, contrast);
                sum += m;
                min = math.min(min, m);
                max = math.max(max, m);
            }

            Assert.AreEqual(0f, min, "clearings");
            Assert.AreEqual(2f, max, "groves");
            Assert.AreEqual(1f, sum / (n * n), .03f, "mean");
        }

        /// <summary>Four columns at once give the bits of each by itself, in compiled code.</summary>
        [Test]
        public void DensityFactor4_HoldsTheBitsOfTheSingleColumns(){
            using NativeArray<int> result = new(2, Allocator.TempJob);
            new LaneJob{ Result = result }.Run();
            Assert.AreEqual(0, result[0], "factors with other bits");
            Assert.Greater(result[1], 100000, "factors between the clamps");
        }

        [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Strict)]
        private struct LaneJob : IJob{
            public NativeArray<int> Result;

            public void Execute(){
                Random random = new(5);
                for (int n = 0; n < 100000; n++){
                    int2 at = random.NextInt2(-3000000, 3000000);
                    int noise = random.NextInt(4);
                    float wavelength = random.NextFloat(5f, 400f), contrast = random.NextFloat(.2f, 4f);
                    float4 four = FloraPlacement.DensityFactor4(at.x, at.y, TestFixtures.Seed, noise, wavelength, contrast);
                    for (int l = 0; l < 4; l++){
                        float one = FloraPlacement.DensityFactor(at.x, at.y + l, TestFixtures.Seed, noise, wavelength, contrast);
                        if (math.asuint(one) != math.asuint(four[l])) Result[0]++;
                        if (one > 0f && one < 2f) Result[1]++;
                    }
                }
            }
        }
    }
}
