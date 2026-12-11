using Engine.Scripts.Data;
using Engine.Scripts.Render.Post;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The simple liquid rendering (DEC-119): column biomes kept with the chunk, the underwater fog colour from
    ///     the biomes and the assets it needs. The biome tint map is in <see cref="BiomeTintTests" />.
    /// </summary>
    public class WaterRenderingTests{
        private ChunkVoxelData _data;

        [TearDown]
        public void TearDown(){
            if (_data.Biomes.IsCreated) _data.Biomes.Dispose();
            _data = default;
        }

        /// <summary>Column biome = (x + 2z) % 3, in the chunk's biome order (x · depth + z) as the chunk jobs write it.</summary>
        private void WriteTestBiomes(){
            _data.CreateBiomes();
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++)
                _data.Biomes[z + x * ChunkDepth] = (byte)((x + 2 * z) % 3);
        }

        [Test]
        public void ChunkData_KeepsTheColumnBiomes(){
            Assert.IsFalse(_data.HasBiomes);
            Assert.AreEqual(0, _data.GetBiome(3, 4), "no biomes read as biome 0");

            WriteTestBiomes();

            Assert.IsTrue(_data.HasBiomes);
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++)
                Assert.AreEqual((x + 2 * z) % 3, _data.GetBiome(x, z), $"column ({x}, {z})");
        }

        [Test]
        public void FogColor_AveragesTheLoadedColumnsInLinearLight(){
            // biome 0 left of x = 0, biome 1 from x = 0; column (2, *) not loaded
            bool BiomeAt(int x, int z, out int biome){
                biome = x < 0 ? 0 : 1;
                return x != 2;
            }

            Color[] colors ={ Color.black, Color.white };
            Color fallback = Color.magenta;

            Color mixed = VoxelPostProcessHandler.AverageBiomeColor(0, 0, BiomeAt, i => colors[i], fallback);
            // sampled columns x = -6, -2, 2, 6: two black, one white (x = 2 is not loaded)
            Assert.AreEqual(Mathf.LinearToGammaSpace(1f / 3f), mixed.r, 1e-4f);
            Assert.AreEqual(1f, mixed.a);

            Color inside = VoxelPostProcessHandler.AverageBiomeColor(-20, 0, BiomeAt, i => colors[i], fallback);
            Assert.AreEqual(Color.black, inside);

            bool NoneLoaded(int x, int z, out int biome){
                biome = 0;
                return false;
            }

            Assert.AreEqual(fallback,
                VoxelPostProcessHandler.AverageBiomeColor(0, 0, NoneLoaded, i => colors[i], fallback));
        }

        [Test]
        public void PcPipeline_HasNoOpaqueCopyButADepthTexture(){
            UniversalRenderPipelineAsset asset =
                AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/Settings/PC_RPAsset.asset");
            Assert.IsNotNull(asset);
            Assert.IsFalse(asset.supportsCameraOpaqueTexture, "no shader reads the opaque colour copy");
            Assert.IsTrue(asset.supportsCameraDepthTexture, "the liquid's depth tint reads the scene depth");
        }

        [Test]
        public void WaterAsset_IsABiomeTintedLiquid(){
            Voxel water = AssetDatabase.LoadAssetAtPath<Voxel>(
                "Assets/Engine/Resources/VoxelDataPackages/Standard/Transparent/Water.asset");
            Assert.IsNotNull(water);
            Assert.AreEqual(VoxelCategory.Liquids, water.category);
            Assert.IsTrue(water.liquidSurface.biomeTint);
            Assert.Greater(water.depthFadeDistance, 0f, "the depth tint is on");
            Assert.GreaterOrEqual(water.liquidSurface.depthAlpha, water.surfaceAlpha);
            Assert.Greater(water.postProcess.sceneTint, 0f, "the scene under water takes on the fog's blue");
        }

        [Test]
        public void WaterAsset_LosesRedFirstUnderWater(){
            // DEC-665: the hue shifts with the path through the water, red first, then green
            Voxel water = AssetDatabase.LoadAssetAtPath<Voxel>(
                "Assets/Engine/Resources/VoxelDataPackages/Standard/Transparent/Water.asset");
            Vector3 absorption = water.postProcess.absorption;
            Assert.Greater(absorption.x, absorption.y, "red before green");
            Assert.Greater(absorption.y, absorption.z, "green before blue");
            Assert.Greater(absorption.z, 0f);
            Assert.AreEqual(0.011f, water.postProcess.fogDensity, 1e-6f, "DEC-665: the shipped sight under water");
            // DEC-643: red goes slower than first picked (DEC-665), so pink and yellow coral keep their hue on a
            // reef 9 to 11 deep
            Assert.AreEqual(0.08f, absorption.x, 1e-6f);
            Assert.AreEqual(0.03f, absorption.y, 1e-6f);
        }

        [Test]
        public void SnellWindow_MatchesWatersCriticalAngle(){
            // Total internal reflection beyond sin θ = 1 / 1.333 (48.6°)
            float critical = Mathf.Asin(1f / 1.333f);
            Assert.AreEqual(Mathf.Cos(critical), VoxelPostProcessHandler.SnellWindowCos, 0.002f);
        }

        [Test]
        public void LiquidView_EdgeSoftensAndMirrorDarkensWithDepth(){
            Vector4 top = VoxelPostProcessHandler.LiquidView(0f, 0.03f, 0.75f, 16f, 0.02f, 40f);
            Vector4 deep = VoxelPostProcessHandler.LiquidView(20f, 0.03f, 0.75f, 16f, 0.02f, 40f);
            Assert.AreEqual(1f, top.x, "on");
            Assert.AreEqual(VoxelPostProcessHandler.SnellWindowCos, top.y);
            Assert.AreEqual(0.02f, top.z, 1e-6f);
            Assert.AreEqual(VoxelPostProcessHandler.WindowEdgeFaded, deep.z, 1e-6f);
            // The mirror shows the deep liquid: darkened like the fog one fog length (40) below the camera
            Assert.AreEqual(0.75f * Mathf.Exp(-0.03f * 40f), top.w, 1e-5f);
            Assert.AreEqual(0.75f * Mathf.Exp(-0.03f * 60f), deep.w, 1e-5f, "darkened like the fog");
        }

        [Test]
        public void WindowFade_RunsFromClearToGlow(){
            Assert.AreEqual(0f, VoxelPostProcessHandler.WindowFade(0f, 16f));
            Assert.AreEqual(1f, VoxelPostProcessHandler.WindowFade(16f, 16f));
            Assert.AreEqual(1f, VoxelPostProcessHandler.WindowFade(40f, 16f));
            float last = -1f;
            for (float depth = 0f; depth <= 16f; depth += 1f){
                float fade = VoxelPostProcessHandler.WindowFade(depth, 16f);
                Assert.GreaterOrEqual(fade, last, $"depth {depth}");
                last = fade;
            }
        }

        [Test]
        public void AdjustedDensity_StartsDenseAndEasesToTheLiquids(){
            Assert.AreEqual(2.5f, VoxelPostProcessHandler.AdjustedDensityFactor(0f, 2.5f), 1e-6f);
            Assert.AreEqual(1f, VoxelPostProcessHandler.AdjustedDensityFactor(1f, 2.5f), 1e-6f);
            float half = VoxelPostProcessHandler.AdjustedDensityFactor(0.5f, 2.5f);
            Assert.Less(half, 2.5f);
            Assert.Greater(half, 1f);
        }

        [Test]
        public void BiomeWaterColors_StayCloseToOneBlue(){
            // The owner's look: subtle shifts around one blue, only the Swamp's water is murky.
            string[] guids = AssetDatabase.FindAssets("t:Biome",
                new[]{ "Assets/Engine/Resources/VoxelDataPackages/Standard/Bioms" });
            Assert.Greater(guids.Length, 5);
            foreach (string guid in guids){
                Biome biome = AssetDatabase.LoadAssetAtPath<Biome>(AssetDatabase.GUIDToAssetPath(guid));
                if (biome.name == "Swamp") continue;
                AssertClose(Biome.DefaultWaterColor, biome.WaterColor, 0.08f, biome.name + " water");
                AssertClose(Biome.DefaultWaterFogColor, biome.WaterFogColor, 0.13f, biome.name + " fog");
            }
        }

        private static void AssertClose(Color expected, Color actual, float delta, string what){
            Assert.AreEqual(expected.r, actual.r, delta, what + " red");
            Assert.AreEqual(expected.g, actual.g, delta, what + " green");
            Assert.AreEqual(expected.b, actual.b, delta, what + " blue");
        }
    }
}
