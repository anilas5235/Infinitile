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
            Assert.AreEqual(0f, water.postProcess.sceneTint, "no flat tint: the colour comes from the light lost per block");
        }

        [Test]
        public void WaterAsset_LosesRedFirstUnderWater(){
            // Light is lost per block of path through the water, red first, then green, blue least
            Voxel water = AssetDatabase.LoadAssetAtPath<Voxel>(
                "Assets/Engine/Resources/VoxelDataPackages/Standard/Transparent/Water.asset");
            var loss = new Vector2(water.postProcess.lightLossBase, water.postProcess.lightLossStrength);
            Vector4 k = UnderwaterFogFeature.LossPerChannel(water.postProcess.fogColor, loss);
            Assert.AreEqual(1f, k.w, "the loss is on");
            Assert.Greater(k.x, k.y, "red before green");
            Assert.Greater(k.y, k.z, "green before blue");
            Assert.Greater(k.z, 0f, "the deeps go dark in blue too");
            Assert.AreEqual(0.008f, water.postProcess.fogDensity, 1e-6f, "DEC-695: the shipped sight under water");
            Assert.AreEqual(0.005f, water.postProcess.lightLossBase, 1e-6f, "DEC-695: picked live");
            Assert.AreEqual(0.0065f, water.postProcess.lightLossStrength, 1e-6f, "DEC-695: picked live");
        }

        [Test]
        public void LossPerChannel_FollowsTheLiquidsColour(){
            var loss = new Vector2(0.008f, 0.0128f);
            // Ocean blue: the channel the colour lacks most goes first
            Vector4 ocean = UnderwaterFogFeature.LossPerChannel(new Color(0.03f, 0.3f, 0.8f), loss);
            Assert.AreEqual(0.008f + 0.0128f * -Mathf.Log(0.03f / 0.8f), ocean.x, 1e-6f);
            Assert.AreEqual(0.008f + 0.0128f * -Mathf.Log(0.3f / 0.8f), ocean.y, 1e-6f);
            Assert.AreEqual(0.008f, ocean.z, 1e-6f, "the brightest channel loses only the base");
            // A green swamp keeps its green
            Vector4 swamp = UnderwaterFogFeature.LossPerChannel(new Color(0.18f, 0.3f, 0.16f), loss);
            Assert.Less(swamp.y, swamp.x);
            Assert.Less(swamp.y, swamp.z);
            // A missing channel is capped, and no loss means off
            Vector4 pure = UnderwaterFogFeature.LossPerChannel(new Color(0f, 0f, 1f), loss);
            Assert.AreEqual(0.008f + 0.0128f * 4f, pure.x, 1e-6f);
            Assert.AreEqual(Vector4.zero, UnderwaterFogFeature.LossPerChannel(Color.blue, Vector2.zero));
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
            Assert.AreEqual(1f, top.x, "on, a full mirror");
            Assert.AreEqual(0.6f, VoxelPostProcessHandler.LiquidView(0f, 0.03f, 0.75f, 16f, 0.02f, 40f, 0.6f).x, 1e-6f,
                "the mirror lets the world beyond show through");
            Assert.AreEqual(VoxelPostProcessHandler.SnellWindowCos, top.y);
            Assert.AreEqual(0.02f, top.z, 1e-6f);
            Assert.AreEqual(VoxelPostProcessHandler.WindowEdgeFaded, deep.z, 1e-6f);
            // The mirror shows the deep liquid: darkened like the fog one fog length (40) below the camera
            Assert.AreEqual(0.75f * Mathf.Exp(-0.03f * 40f), top.w, 1e-5f);
            Assert.AreEqual(0.75f * Mathf.Exp(-0.03f * 60f), deep.w, 1e-5f, "darkened like the fog");
        }

        [Test]
        public void MirrorOpacity_GrowsWithDepth(){
            Assert.AreEqual(0.35f, VoxelPostProcessHandler.MirrorOpacity(0f, 0.35f, 1f, 24f), 1e-6f, "see out near the top");
            Assert.AreEqual(0.675f, VoxelPostProcessHandler.MirrorOpacity(12f, 0.35f, 1f, 24f), 1e-6f, "half way");
            Assert.AreEqual(1f, VoxelPostProcessHandler.MirrorOpacity(40f, 0.35f, 1f, 24f), 1e-6f, "deep: a full mirror");
            Assert.Less(VoxelPostProcessHandler.MirrorOpacity(3f, 0.35f, 1f, 24f),
                VoxelPostProcessHandler.MirrorOpacity(6f, 0.35f, 1f, 24f));
        }

        [Test]
        public void LiquidWindow_ClearSurfaceKeepsTheWindowOpenAtDepth(){
            Vector4 clear = VoxelPostProcessHandler.LiquidWindow(true, 40f, 24f, 1.6f, 0.08f, 1f);
            Assert.AreEqual(0f, clear.x, 1e-6f, "a clear surface does not fade into the glow with depth");
            Assert.AreEqual(1.6f, clear.y, 1e-6f);
            Assert.AreEqual(0.08f, clear.z, 1e-6f);
            Assert.AreEqual(1f, clear.w, 1e-6f);
            Vector4 asAbove = VoxelPostProcessHandler.LiquidWindow(true, 40f, 24f, 1.6f, 0.08f, 0f);
            Assert.AreEqual(1f, asAbove.x, 1e-6f, "clarity 0 keeps the fade into the glow");
            Assert.AreEqual(0.5f, VoxelPostProcessHandler.LiquidWindow(true, 40f, 24f, 1.6f, 0.08f, 0.5f).x, 1e-6f);
            Assert.AreEqual(new Vector4(0f, 0f, 0f, 1f),
                VoxelPostProcessHandler.LiquidWindow(false, 40f, 24f, 1.6f, 0.08f, 1f),
                "without the mirror only the clarity stays");
            Assert.AreEqual(1f, new Engine.Scripts.Settings.RendererSettings().underwaterSurfaceClarity,
                "shipped: the surface seen from below is clear");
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
