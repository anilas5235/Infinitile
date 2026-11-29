using System;
using System.Collections.Generic;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using NUnit.Framework;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The voxel texture lookup (VoxelRegistry.SetTextureFilter): the sampler of every voxel array and the tint
    ///     masks, and the <c>_VoxelTexFilter</c> global the shaders' sharp texel lookup reads.
    /// </summary>
    [Category(TestTiers.Smoke)]
    public class TextureFilterTests{
        private readonly List<IDisposable> _disposables = new();
        private RegistryTestFixtures _fixtures;
        private Vector4 _savedGlobal;

        [SetUp]
        public void SetUp(){
            _fixtures = new RegistryTestFixtures();
            _savedGlobal = Shader.GetGlobalVector(VoxelTexFilterNameID);
        }

        [TearDown]
        public void TearDown(){
            foreach (IDisposable disposable in _disposables) disposable.Dispose();
            _disposables.Clear();
            _fixtures.DestroyAll();
            Shader.SetGlobalVector(VoxelTexFilterNameID, _savedGlobal);
        }

        private VoxelRegistry MaskedRegistry(){
            VoxelDataPackage package = _fixtures.CreatePackage("filter");
            VoxelShape cube = _fixtures.CreateShape("Cube",
                (_fixtures.CreateQuad("Up", Vector3.up), QuadDrawCondition.Up),
                (_fixtures.CreateQuad("Front", Vector3.forward), QuadDrawCondition.Forward));
            Texture2D tex = _fixtures.CreateTexture("Tex", new Color32(178, 178, 178, 255));
            Voxel grass = _fixtures.CreateVoxel("Grass", package, cube, tex);
            grass.TextureMode = Voxel.VoxelTexMode.TopBottomSides; // the sides go through the mask
            grass.top = tex;
            grass.side = _fixtures.CreateTexture("Side", new Color32(120, 90, 60, 255));
            grass.bottom = _fixtures.CreateTexture("Bottom", new Color32(120, 90, 60, 255));
            grass.biomeTint = VoxelBiomeTint.Grass;
            grass.biomeTintMask = _fixtures.CreateTexture("Mask", new Color32(178, 178, 178, 255));

            VoxelRegistry registry = new();
            _disposables.Add(registry);
            registry.Initialize(_fixtures.CreateTexture("ErrSolid", new Color32(255, 0, 255, 255)),
                _fixtures.CreateTexture("ErrTransparent", new Color32(255, 0, 255, 128)),
                _fixtures.CreateTexture("ErrFoliage", new Color32(255, 0, 255, 64)));
            registry.Register("filter", grass);
            registry.FinalizeRegistry();
            return registry;
        }

        private static IEnumerable<Texture2DArray> Arrays(VoxelRegistry registry){
            yield return registry.TextureArrayOf(MeshLayer.Solid);
            yield return registry.TextureArrayOf(MeshLayer.Transparent);
            yield return registry.TextureArrayOf(MeshLayer.Foliage);
            yield return registry.TintMaskArray;
        }

        [Test]
        public void SharpTexels_FilterEveryArrayAndSwitchTheLookupOn(){
            VoxelRegistry registry = MaskedRegistry();

            registry.SetTextureFilter(new VoxelTextureFilter(VoxelTextureFilterMode.SharpTexels, 16));

            foreach (Texture2DArray array in Arrays(registry)){
                Assert.IsNotNull(array);
                Assert.AreEqual(FilterMode.Trilinear, array.filterMode, array.name);
                Assert.AreEqual(16, array.anisoLevel, array.name);
            }

            Vector4 global = Shader.GetGlobalVector(VoxelTexFilterNameID);
            Assert.AreEqual(1f, global.x, "sharp lookup on");
            Assert.AreEqual(VoxelRegistry.TextureSize, global.y, "texels per tile");
            Assert.AreEqual(1f / VoxelRegistry.TextureSize, global.z, 1e-7f);
        }

        [Test]
        public void Trilinear_FiltersWithoutTheSharpLookup(){
            VoxelRegistry registry = MaskedRegistry();

            registry.SetTextureFilter(new VoxelTextureFilter(VoxelTextureFilterMode.Trilinear, 4));

            foreach (Texture2DArray array in Arrays(registry)){
                Assert.AreEqual(FilterMode.Trilinear, array.filterMode, array.name);
                Assert.AreEqual(4, array.anisoLevel, array.name);
            }

            Assert.AreEqual(0f, Shader.GetGlobalVector(VoxelTexFilterNameID).x, "sharp lookup off");
        }

        [Test]
        public void Point_IsThePlainPointLookup(){
            VoxelRegistry registry = MaskedRegistry();
            registry.SetTextureFilter(new VoxelTextureFilter(VoxelTextureFilterMode.SharpTexels, 16));

            registry.SetTextureFilter(new VoxelTextureFilter(VoxelTextureFilterMode.Point, 16));

            foreach (Texture2DArray array in Arrays(registry)){
                Assert.AreEqual(FilterMode.Point, array.filterMode, array.name);
                Assert.AreEqual(0, array.anisoLevel, array.name);
            }

            Assert.AreEqual(0f, Shader.GetGlobalVector(VoxelTexFilterNameID).x);
            Assert.AreEqual(VoxelTextureFilterMode.Point, registry.TextureFilter.mode);
        }

        [Test]
        public void ShippedSettings_UseSharpTexelsWithAniso16(){
            VoxelTextureFilter shipped = new RendererSettings().textureFilter;
            Assert.AreEqual(VoxelTextureFilterMode.SharpTexels, shipped.mode);
            Assert.AreEqual(16, shipped.anisoLevel);
        }
    }
}
