using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Render.Post;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The biomes' own air fog (AD-186): averaged over the square around the camera like the underwater fog colour,
    ///     settling over a moment, veiling the sky as it grows, none in caves, and only the cloud forest has one (DEC-726).
    /// </summary>
    [Category(TestAreas.Engine)]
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
        public void AirFog_CountsTheLoadedColumns_SoAPartlyLoadedSquareIsSampledAgain(){
            bool HalfLoaded(int x, int z, out int biome){
                biome = 1;
                return x >= 0;
            }

            Vector4[] fogs ={ Vector4.zero, new(1f, 0f, 0f, 0.004f) };
            VoxelPostProcessHandler.AverageBiomeFog(0, 0, HalfLoaded, i => fogs[i], Vector4.zero, out int count);
            Assert.AreEqual(VoxelPostProcessHandler.FogColorSamples / 2, count, "half of the square is loaded");
            Assert.Less(count, VoxelPostProcessHandler.FogColorSamples, "so the handler keeps the column open and samples again");
            VoxelPostProcessHandler.AverageBiomeColor(40, 0, HalfLoaded, i => Color.white, Color.black, out count);
            Assert.AreEqual(VoxelPostProcessHandler.FogColorSamples, count, "all loaded: the column is kept");
        }

        [Test]
        public void SkyVeil_GrowsWithTheDensity_AndCavesGetNoMist(){
            Assert.AreEqual(0f, VoxelPostProcessHandler.SkyVeilStrength(0f, 0.004f), "no fog, no veil");
            Assert.AreEqual(0.0025f, VoxelPostProcessHandler.SkyVeilStrength(1e-5f, 0.004f), 1e-6f,
                "a trace of fog at the border veils the sky only as much");
            Assert.AreEqual(0.25f, VoxelPostProcessHandler.SkyVeilStrength(0.001f, 0.004f), 1e-6f, "a quarter of the density, a quarter of the veil");
            Assert.AreEqual(1f, VoxelPostProcessHandler.SkyVeilStrength(0.004f, 0.004f), "inside the biome: the full veil");

            Assert.AreEqual(0f, VoxelPostProcessHandler.SkyExposure(0), "a dark cave: no mist");
            Assert.AreEqual(0f, VoxelPostProcessHandler.SkyExposure(VoxelPostProcessHandler.AirFogSkyLightMin), "deep in a cave mouth: none yet");
            Assert.AreEqual(1f, VoxelPostProcessHandler.SkyExposure(VoxelPostProcessHandler.AirFogSkyLightFull), "a little shade: all of it");
            Assert.AreEqual(1f, VoxelPostProcessHandler.SkyExposure(15), "open sky: all of it");
            Assert.AreEqual(0.5f, VoxelPostProcessHandler.SkyExposure(5), 1e-6f, "between: linear");
        }

        [Test]
        public void AirFog_FadesOutAboveTheGround(){
            Assert.AreEqual(30, VoxelPostProcessHandler.AirFogHeightFull, "full fog up to 30 blocks above the ground (DEC-797)");
            Assert.AreEqual(60, VoxelPostProcessHandler.AirFogHeightGone, "none from 60 blocks above the ground (DEC-797)");
            Assert.AreEqual(1f, VoxelPostProcessHandler.HeightFade(0f), "on the ground");
            Assert.AreEqual(1f, VoxelPostProcessHandler.HeightFade(30f), "30 above: still all of it");
            Assert.AreEqual(0.5f, VoxelPostProcessHandler.HeightFade(45f), 1e-6f, "45 above: half");
            Assert.AreEqual(0f, VoxelPostProcessHandler.HeightFade(60f), "60 above: gone");
            Assert.AreEqual(0f, VoxelPostProcessHandler.HeightFade(float.MaxValue), "no ground found below");
            Assert.AreEqual(1f, VoxelPostProcessHandler.HeightFade(-3f), "below a ledge: all of it");
        }

        [Test]
        public void Shaders_KeepTheMistOffNearCaveWalls_AndDrawItInFrontOfFarCaveMouths(){
            const string dir = "Assets/Engine/Shaders/Urp/Shaders/";
            string common = File.ReadAllText(dir + "VoxelShaderCommon.hlsl");
            Assert.AreEqual(VoxelPostProcessHandler.AirFogSkyLightMin, Define(common, "BIOME_FOG_SKY_MIN"),
                "the surfaces fade in from the same sky light as the camera");
            Assert.AreEqual(VoxelPostProcessHandler.AirFogSkyLightFull, Define(common, "BIOME_FOG_SKY_FULL"));
            Assert.AreEqual(24, Define(common, "BIOME_FOG_CLEAR"), "the clear air in front of a dark surface (DEC-1225)");
            StringAssert.Contains("const float clear_air = min(dist, BIOME_FOG_CLEAR) * (1.0f - biome_fog_exposure(sky));", common,
                "all of the way under the open sky, without the clear air where no sky light is");
            StringAssert.Contains("biome_fog_amount(dist - clear_air)", common, "the mist over the rest of the way");
            StringAssert.Contains("if (fog > 0.0f) result = lerp(result, horizon_fog_color(normalize(to)), fog);", common,
                "the horizon fog stays as it is: far overhangs and crown undersides still fade into the sky");
            Assert.AreEqual(1, Regex.Matches(common, @"biome_fog_exposure\(").Count - 1, "only the biome mist uses the sky light ramp");

            // every lit voxel surface passes its own sky light; the plain overload is for the open air only
            foreach (string shader in new[]{ "SolidVoxel.shader", "CutoutVoxel.shader", "TransparentVoxel.shader" }){
                string code = File.ReadAllText(dir + shader);
                MatchCollection calls = Regex.Matches(code, @"apply_horizon_fog\(([^;]*?)\)\s*,\s*[^;]*;|apply_horizon_fog\(([^;]*)\);");
                Assert.Greater(calls.Count, 0, shader);
                foreach (Match call in calls)
                    StringAssert.Contains("face_sky_light(IN.packed, IN.faceUv)", call.Value, $"{shader}: {call.Value.Trim()}");
            }
        }

        private static int Define(string code, string name){
            Match m = Regex.Match(code, $@"#define\s+{name}\s+([0-9.]+)f?");
            Assert.IsTrue(m.Success, name);
            return (int)float.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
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
