using System.Linq;
using Engine.Scripts.Render.Post;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The biomes' own air fog (AD-186): averaged over the square around the camera like the underwater fog colour,
    ///     settling over a moment, and only the cloud forest has one (DEC-726).
    /// </summary>
    public class BiomeAirFogTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        [Test]
        public void AirFog_AveragesTheDensity_AndWeighsTheColourByIt(){
            // biome 0 (no fog) left of x = 0, biome 1 (red fog) from x = 0; sampled x = -6, -2, 2, 6
            bool BiomeAt(int x, int z, out int biome){
                biome = x < 0 ? 0 : 1;
                return true;
            }

            Vector4[] fogs ={ new(0f, 0f, 1f, 0f), new(1f, 0f, 0f, 0.012f) };
            Vector4 fallback = new(0.5f, 0.5f, 0.5f, 0f);

            Vector4 border = VoxelPostProcessHandler.AverageBiomeFog(0, 0, BiomeAt, i => fogs[i], fallback);
            Assert.AreEqual(0.006f, border.w, 1e-6f, "half the samples have fog: half the density");
            Assert.AreEqual(1f, border.x, 1e-6f, "a biome without fog does not tint it");
            Assert.AreEqual(0f, border.z, 1e-6f);

            Vector4 inside = VoxelPostProcessHandler.AverageBiomeFog(40, 0, BiomeAt, i => fogs[i], fallback);
            for (int k = 0; k < 4; k++) Assert.AreEqual(fogs[1][k], inside[k], 1e-6f, "inside the foggy biome: its fog");

            Vector4 clear = VoxelPostProcessHandler.AverageBiomeFog(-40, 0, BiomeAt, i => fogs[i], fallback);
            Assert.AreEqual(0f, clear.w, "no fog");
            Assert.AreEqual(fallback.x, clear.x, "the colour stays as it was");

            bool NoneLoaded(int x, int z, out int biome){
                biome = 0;
                return false;
            }

            Assert.AreEqual(fogs[1], VoxelPostProcessHandler.AverageBiomeFog(0, 0, NoneLoaded, i => fogs[i], fogs[1]), "nothing loaded: as before");
        }

        [Test]
        public void AirFog_SettlesOverItsSeconds_AndFadesInWithItsOwnColour(){
            Vector4 target = new(1f, 0.5f, 0f, 0.01f);
            Vector4 first = VoxelPostProcessHandler.SettleAirFog(Vector4.zero, target, 1.5f, 1.5f);
            Assert.AreEqual(target.x, first.x, 1e-6f, "a fog that was off takes the new colour at once");
            Assert.AreEqual(target.w * (1f - Mathf.Exp(-1f)), first.w, 1e-6f, "63 % of the density after its seconds");

            Assert.AreEqual(target, VoxelPostProcessHandler.SettleAirFog(Vector4.zero, target, 0.02f, 0f), "0 seconds: at once");

            Vector4 fading = VoxelPostProcessHandler.SettleAirFog(target, new Vector4(1f, 0.5f, 0f, 0f), 100f, 1.5f);
            Assert.AreEqual(0f, fading.w, 1e-6f, "it fades out");
        }

        [Test]
        public void ShippedBiomes_OnlyTheCloudForestHasAFog(){
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            string[] foggy = settings.Biomes.Biomes.Where(b => b && b.FogDensity > 0f).Select(b => b.name).ToArray();
            CollectionAssert.AreEquivalent(new[]{ "CloudForest" }, foggy, "the biomes with an air fog of their own");
            foreach (var b in settings.Biomes.Biomes.Where(b => b && b.FogDensity > 0f))
                Assert.That(b.FogDensity, Is.InRange(0.001f, 0.05f), $"{b.name}: a light fog");
        }
    }
}
