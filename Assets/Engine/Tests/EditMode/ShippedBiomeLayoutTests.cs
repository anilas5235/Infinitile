using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The biome layout of the shipped settings: both blend stages are on, and only the cold biomes take snow and ice.
    /// </summary>
    [Category(TestAreas.Biomes)]
    public class ShippedBiomeLayoutTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private static WorldGenSettings LoadShipped(){
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            return settings;
        }

        [Test]
        public void ShippedSettings_BlendBothStages(){
            WorldGenSettings settings = LoadShipped();
            Assert.AreEqual(BlendMethod.DistanceBlend, settings.MaterialMethod);
            Assert.AreEqual(BlendMethod.DistanceBlend, settings.HeightMethod);
        }

        [Test]
        public void ShippedBiomes_OnlyColdBiomesTakeSnowAndIce(){
            // Snow and ice stay in the biomes that want them (DEC-65); a cold Plains column stays green. The
            // Snow biome is out of the shipped set and only Mountain carries snow.
            string[] cold = { "Mountain", "CloudForest" }; // the cloud forest keeps the Mountain's snow (AD-184)
            List<Biome> biomes = LoadShipped().Biomes.Biomes;
            foreach (Biome biome in biomes){
                Assert.IsNotNull(biome, "BiomeSet entry");
                bool wanted = System.Array.IndexOf(cold, biome.name) >= 0;
                Assert.AreEqual(wanted, biome.FreezesWater, $"{biome.name}: FreezesWater");
                if (!wanted) Assert.IsNull(biome.SnowTopBlock, $"{biome.name}: SnowTopBlock");
            }

            // Mountain keeps its snow line (§8.2).
            Biome mountain = biomes.Find(b => b.name == "Mountain");
            Assert.IsNotNull(mountain, "Mountain");
            Assert.IsNotNull(mountain.SnowTopBlock, "Mountain: SnowTopBlock");
        }
    }
}
