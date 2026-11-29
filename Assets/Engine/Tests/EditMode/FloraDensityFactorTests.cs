using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The flora density factor that the v2 surface rules read for their density conditions and the forest-floor
    ///     flag (SurfacePass): clearings at 0, groves at 2, mean 1, with the settings' default wavelength and contrast.
    /// </summary>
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
    }
}
