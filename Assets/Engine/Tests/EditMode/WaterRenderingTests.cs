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
    [Category(TestAreas.Engine)]
    [Category(TestTiers.Smoke)]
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
        public void OnlyClearLiquids_ShowTheWindowAndMirrorFromInside(){
            // Lava is opaque from above, so from below its surface keeps its own look, not a flat mirror band
            Voxel water = AssetDatabase.LoadAssetAtPath<Voxel>(
                "Assets/Engine/Resources/VoxelDataPackages/Standard/Transparent/Water.asset");
            Voxel lava = AssetDatabase.LoadAssetAtPath<Voxel>(
                "Assets/Engine/Resources/VoxelDataPackages/Standard/Transparent/Lava.asset");
            Assert.IsTrue(water.postProcess.surfaceWindow, "water shows Snell's window and the mirror");
            Assert.IsFalse(lava.postProcess.surfaceWindow, "lava keeps its surface's own look from below");
            Assert.IsTrue(VoxelPostProcessHandler.MirrorOn(true, true, false));
            Assert.IsFalse(VoxelPostProcessHandler.MirrorOn(true, false, false), "no mirror in lava");
            Assert.IsFalse(VoxelPostProcessHandler.MirrorOn(false, true, false), "the settings switch it off");
            Assert.IsFalse(VoxelPostProcessHandler.MirrorOn(true, true, true), "the plain look has none");
        }

        [Test]
        public void LavaAsset_HidesEverythingFromInside(){
            // Owner: in lava nothing is seen, only a hot red-orange (fog 1.5 of 1.5 / 3, so the glowing surface and a
            // wall right by the eye still show faintly). Exp² fog (UnderwaterFog.shader)
            Voxel lava = AssetDatabase.LoadAssetAtPath<Voxel>(
                "Assets/Engine/Resources/VoxelDataPackages/Standard/Transparent/Lava.asset");
            float d = lava.postProcess.fogDensity;
            Assert.GreaterOrEqual(1f - Mathf.Exp(-4f * d * d), 0.999f, "solid fog two blocks away");
            Assert.GreaterOrEqual(1f - Mathf.Exp(-d * d), 0.85f, "nearly solid one block away");
            // The asset holds the colour in sRGB; the fog pass draws it in linear light (DEC-884)
            Color c = lava.postProcess.fogColor;
            Assert.AreEqual(new Color(1f, 0.39f, 0.12f, 1f), c, "lava's red-orange (DEC-884)");
            Color drawn = c.linear;
            Assert.Greater(drawn.r, drawn.g * 5f, "red-orange as drawn: red far above green");
            Assert.Greater(drawn.g, drawn.b * 5f, "orange, not crimson");
            Assert.Greater(lava.lightEmission.x, 0, "lit by its own glow, so the fog stays hot in the dark");
        }

        /// <summary>
        ///     The fog pass and the surface seen from inside (mirror, window glow) get the fog colour in the same linear
        ///     numbers (DEC-884); the surface's alpha carries the liquid's own light.
        /// </summary>
        [Test]
        public void FogPassAndSurface_GetTheSameLinearFogColour(){
            Color savedColor = UnderwaterFogFeature.FogColor;
            float savedGlow = UnderwaterFogFeature.SelfIllumination;
            // The globals stay set after the test; put them back so Editor views do not draw as if under water
            string[] globals = { "_VoxelLiquidView", "_VoxelLiquidMirror", "_VoxelLiquidWindow", "_VoxelLiquidFogColor" };
            Vector4[] saved = new Vector4[globals.Length];
            for (int i = 0; i < globals.Length; i++) saved[i] = Shader.GetGlobalVector(globals[i]);
            try{
                UnderwaterFogFeature.FogColor = new Color(0.03f, 0.30f, 0.80f, 1f);
                UnderwaterFogFeature.SelfIllumination = 0.25f;
                Vector4 pass = UnderwaterFogFeature.FogColorLinear;
                Color linear = UnderwaterFogFeature.FogColor.linear;
                Assert.AreEqual(linear.r, pass.x, 1e-6f);
                Assert.AreEqual(linear.g, pass.y, 1e-6f);
                Assert.AreEqual(linear.b, pass.z, 1e-6f);
                Assert.Less(pass.y, 0.30f * 0.5f, "linear light: a mid sRGB value comes out far lower");

                VoxelPostProcessHandler.SetLiquidGlobals(5f);
                Vector4 surface = Shader.GetGlobalVector("_VoxelLiquidFogColor");
                Assert.AreEqual(pass.x, surface.x, 1e-6f);
                Assert.AreEqual(pass.y, surface.y, 1e-6f);
                Assert.AreEqual(pass.z, surface.z, 1e-6f);
                Assert.AreEqual(0.25f, surface.w, 1e-6f, "the liquid's own light");
            }
            finally{
                UnderwaterFogFeature.FogColor = savedColor;
                UnderwaterFogFeature.SelfIllumination = savedGlow;
                for (int i = 0; i < globals.Length; i++) Shader.SetGlobalVector(globals[i], saved[i]);
            }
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
            Assert.AreEqual(1f, top.x, "on");
            Assert.AreEqual(VoxelPostProcessHandler.SnellWindowCos, top.y);
            Assert.AreEqual(0.02f, top.z, 1e-6f);
            Assert.AreEqual(VoxelPostProcessHandler.WindowEdgeFaded, deep.z, 1e-6f);
            // The mirror shows the deep liquid: darkened like the fog one fog length (40) below the camera
            Assert.AreEqual(0.75f * Mathf.Exp(-0.03f * 40f), top.w, 1e-5f);
            Assert.AreEqual(0.75f * Mathf.Exp(-0.03f * 60f), deep.w, 1e-5f, "darkened like the fog");
        }

        [Test]
        public void MirrorOpacity_GrowsWithDistanceToTheSurfacePoint(){
            float edge = VoxelPostProcessHandler.SnellWindowCos;
            Assert.AreEqual(0.2f, VoxelPostProcessHandler.MirrorOpacity(0.2f, 0f, edge, 1f, 48f, 1f), 1e-6f,
                "at the window's edge and close by: the surface's own opacity, no jump");
            Assert.AreEqual(0.2f + 0.8f * (1f - Mathf.Exp(-1f)),
                VoxelPostProcessHandler.MirrorOpacity(0.2f, 16f, edge, 1f, 48f, 1f), 1e-5f,
                "exponential: one e-fold at a third of the distance");
            Assert.AreEqual(0.2f + 0.8f * 0.9502f, VoxelPostProcessHandler.MirrorOpacity(0.2f, 48f, edge, 1f, 48f, 1f),
                1e-4f, "95 % of the way at the distance");
            Assert.AreEqual(1f, VoxelPostProcessHandler.MirrorOpacity(0.2f, 300f, edge, 1f, 48f, 1f), 1e-4f,
                "far: a full mirror");
            Assert.Less(VoxelPostProcessHandler.MirrorOpacity(0.2f, 6f, edge, 1f, 48f, 1f),
                VoxelPostProcessHandler.MirrorOpacity(0.2f, 12f, edge, 1f, 48f, 1f));
        }

        [Test]
        public void MirrorOpacity_GrowsWithTheAnglePastTheWindowsEdge(){
            float edge = VoxelPostProcessHandler.SnellWindowCos;
            Assert.AreEqual(1f, VoxelPostProcessHandler.MirrorOpacity(0.2f, 0f, 0f, 1f, 48f, 1f), 1e-6f,
                "grazing: a full mirror even close by");
            Assert.AreEqual(0.6f, VoxelPostProcessHandler.MirrorOpacity(0.2f, 0f, edge * 0.5f, 1f, 48f, 1f), 1e-5f,
                "half way from the edge to grazing");
            Assert.AreEqual(0.6f, VoxelPostProcessHandler.MirrorOpacity(0.2f, 0f, 0f, 1f, 48f, 0.5f), 1e-5f,
                "the angle's strength");
            Assert.AreEqual(0.2f, VoxelPostProcessHandler.MirrorOpacity(0.2f, 0f, 0f, 1f, 48f, 0f), 1e-6f,
                "strength 0: the distance alone");
            float both = VoxelPostProcessHandler.MirrorOpacity(0.2f, 16f, edge * 0.5f, 1f, 48f, 1f);
            Assert.Greater(both, VoxelPostProcessHandler.MirrorOpacity(0.2f, 16f, edge, 1f, 48f, 1f), "angle adds");
            Assert.Greater(both, VoxelPostProcessHandler.MirrorOpacity(0.2f, 0f, edge * 0.5f, 1f, 48f, 1f), "distance adds");
            Assert.AreEqual(0.9f, VoxelPostProcessHandler.MirrorOpacity(0.9f, 300f, 0f, 0.5f, 48f, 1f), 1e-6f,
                "never below the surface's own opacity");
        }

        [Test]
        public void LiquidWindow_FadesIntoTheGlowAndCarriesTheSurfacesAlpha(){
            Vector4 deep = VoxelPostProcessHandler.LiquidWindow(true, 40f, 24f, 1.6f, 0.08f, 1f);
            Assert.AreEqual(1f, deep.x, 1e-6f, "faded fully into the glow below the fade depth");
            Assert.AreEqual(1.6f, deep.y, 1e-6f);
            Assert.AreEqual(0.08f, deep.z, 1e-6f);
            Assert.AreEqual(1f, deep.w, 1e-6f, "the surface's alpha as from above");
            Assert.AreEqual(0.5f, VoxelPostProcessHandler.LiquidWindow(true, 12f, 24f, 1.6f, 0.08f, 1f).x, 1e-6f,
                "half way");
            Assert.AreEqual(new Vector4(0f, 0f, 0f, 0.6f),
                VoxelPostProcessHandler.LiquidWindow(false, 40f, 24f, 1.6f, 0.08f, 0.6f),
                "without the mirror only the alpha stays");
            Assert.AreEqual(0.05f, VoxelPostProcessHandler.LiquidWindow(true, 0f, 24f, 1.6f, 0.08f, 0f).w, 1e-6f,
                "never fully clear: still water, not glass");
            Assert.AreEqual(1.5f, VoxelPostProcessHandler.LiquidWindow(true, 0f, 24f, 1.6f, 0.08f, 3f).w, 1e-6f,
                "at most half as opaque again as from above");
            var shipped = new Engine.Scripts.Settings.RendererSettings();
            Assert.AreEqual(1f, shipped.underwaterSurfaceAlpha, "shipped: as transparent from below as from above");
            Assert.AreEqual(24f, shipped.underwaterMirrorDistance);
            Assert.AreEqual(1f, shipped.underwaterMirrorAngle);
            Assert.AreEqual(24f, shipped.underwaterWindowFadeDepth);
            Assert.AreEqual(0.15f, shipped.underwaterNearHaze, "shallows read as under water (DEC-759)");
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
