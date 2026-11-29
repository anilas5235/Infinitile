using System.Collections;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Registry;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The game's video setting for the voxel textures: DataImporter.ChangeTextureFilterMode switches the running
    ///     world's arrays at once, with the settings asset's anisotropic level, and keeps the pick for a world built
    ///     later; a test run loads with the shipped filter.
    /// </summary>
    public class TextureFilterChangeTests{
        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        [TearDown]
        public void TearDown(){
            DataImporter.RequestedTextureFilterMode = null;
        }

        [UnityTest]
        public IEnumerator ChangeTextureFilterMode_SwitchesTheRunningWorldAndIsKept(){
            yield return null;
            DataImporter importer = DataImporter.Instance;
            Assert.IsNotNull(importer, "the game scene has a DataImporter");
            VoxelRegistry registry = importer.VoxelRegistry;
            Assert.IsTrue(registry.IsFinalized);
            VoxelTextureFilter shipped = importer.world.Settings.Renderer.textureFilter;
            Assert.AreEqual(shipped, registry.TextureFilter, "a test run loads with the settings asset's filter");

            try{
                importer.ChangeTextureFilterMode(VoxelTextureFilterMode.Point);
                Assert.AreEqual(VoxelTextureFilterMode.Point, registry.TextureFilter.mode);
                Assert.AreEqual(FilterMode.Point, registry.TextureArrayOf(MeshLayer.Solid).filterMode);
                Assert.AreEqual(VoxelTextureFilterMode.Point, DataImporter.RequestedTextureFilterMode,
                    "kept for a world built later");

                importer.ChangeTextureFilterMode(VoxelTextureFilterMode.SharpTexels);
                Assert.AreEqual(FilterMode.Trilinear, registry.TextureArrayOf(MeshLayer.Foliage).filterMode);
                Assert.AreEqual(shipped.anisoLevel, registry.TextureArrayOf(MeshLayer.Foliage).anisoLevel,
                    "the anisotropic level stays the settings asset's");
            }
            finally{
                importer.ChangeTextureFilterMode(shipped.mode);
            }

            Assert.AreEqual(shipped, registry.TextureFilter);
        }
    }
}
