using System.Collections.Generic;
using System.Text.RegularExpressions;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The table the registry builds from the plant assets: what each form gives, and that an asset that does not fit is
    ///     reported and leaves its voxels plain blocks.
    /// </summary>
    [Category(TestTiers.Smoke)]
    [Category(TestAreas.Engine)]
    public class VoxelPlantTableTests{
        private readonly List<VoxelPlant> _plants = new();
        private RegistryTestFixtures _fixtures;
        private VoxelRegistry _registry;
        private Voxel _a, _b, _c, _other;

        [SetUp]
        public void SetUp(){
            _fixtures = new RegistryTestFixtures();
            VoxelDataPackage package = _fixtures.CreatePackage("std");
            TextAsset model = _fixtures.CreateQuadModel();
            Texture2D tex = _fixtures.CreateTexture("Tex", new Color32(10, 20, 30, 255));
            _a = _fixtures.CreateVoxel("A", package, model, tex);
            _b = _fixtures.CreateVoxel("B", package, model, tex);
            _c = _fixtures.CreateVoxel("C", package, model, tex);
            _other = _fixtures.CreateVoxel("NotRegistered", package, model, tex);
            _registry = new VoxelRegistry();
            _registry.Initialize(_fixtures.CreateTexture("ErrSolid", new Color32(255, 0, 255, 255)),
                _fixtures.CreateTexture("ErrTransparent", new Color32(255, 0, 255, 128)),
                _fixtures.CreateTexture("ErrFoliage", new Color32(255, 0, 255, 64)));
            foreach (Voxel voxel in new[]{ _a, _b, _c }) _registry.Register("std", voxel);
        }

        [TearDown]
        public void TearDown(){
            _registry.Dispose();
            foreach (VoxelPlant plant in _plants) Object.DestroyImmediate(plant);
            _plants.Clear();
            _fixtures.DestroyAll();
        }

        private VoxelPlant Plant(string name, VoxelPlantForm form, Voxel voxel){
            VoxelPlant plant = ScriptableObject.CreateInstance<VoxelPlant>();
            plant.name = name;
            plant.voxel = voxel;
            plant.form = form;
            plant.holdsOn = VoxelHolder.Soil;
            _plants.Add(plant);
            return plant;
        }

        private VoxelPlantTable Build(params VoxelPlant[] plants){
            _registry.RegisterPlants(plants);
            _registry.FinalizeRegistry();
            return _registry.Plants;
        }

        private ushort Id(Voxel voxel){
            Assert.IsTrue(_registry.TryGetIdOf(voxel, out ushort id), voxel.name);
            return id;
        }

        private void AssertPlainBlocks(VoxelPlantTable table, params Voxel[] voxels){
            foreach (Voxel voxel in voxels){
                ushort id = Id(voxel);
                Assert.AreEqual(VoxelSupport.None, table.SupportOf(id), voxel.name);
                Assert.AreEqual(int3.zero, table.ToHolder(id), voxel.name);
                Assert.AreEqual(id, table.EntryOf(id), voxel.name);
                Assert.IsFalse(table.IsStacked(id) || table.HasSizes(id), voxel.name);
            }
        }

        [Test]
        public void Sizes_AreOneEntry_InTheirOrder(){
            VoxelPlant plant = Plant("P", VoxelPlantForm.Sizes, _b);
            plant.larger = new[]{ _a, _c };
            VoxelPlantTable table = Build(plant);

            Assert.AreEqual(Id(_a), table.NextSize(Id(_b)));
            Assert.AreEqual(Id(_c), table.NextSize(Id(_a)));
            Assert.AreEqual(0, table.NextSize(Id(_c)), "fully grown");
            foreach (Voxel voxel in new[]{ _a, _b, _c }){
                Assert.AreEqual(Id(_b), table.EntryOf(Id(voxel)), voxel.name);
                Assert.AreEqual(VoxelSupport.Ground, table.SupportOf(Id(voxel)), voxel.name);
                Assert.AreEqual(VoxelHolder.Soil, table.HoldsOn(Id(voxel)), voxel.name);
            }
        }

        [Test]
        public void Column_WithoutNeckAndRoot_IsMiddlesAndATip(){
            VoxelPlant plant = Plant("P", VoxelPlantForm.Column, _a);
            plant.tip = _b;
            VoxelPlantTable table = Build(plant);

            Assert.AreEqual(Id(_b), table.PieceAt(Id(_a), 0, 1));
            Assert.AreEqual(Id(_a), table.PieceAt(Id(_b), 0, 3));
            Assert.AreEqual(Id(_a), table.PieceAt(Id(_b), 1, 3));
            Assert.AreEqual(Id(_b), table.PieceAt(Id(_b), 2, 3));
            Assert.IsTrue(table.SameStack(Id(_a), Id(_b)));
            Assert.AreEqual(Id(_a), table.EntryOf(Id(_b)));
            AssertPlainBlocks(table, _c);
        }

        [Test]
        public void NoPlants_LeaveOnlyBlocks(){
            AssertPlainBlocks(Build(), _a, _b, _c);
        }

        [Test]
        public void ColumnWithoutATip_IsReported(){
            LogAssert.Expect(LogType.Warning, new Regex("Plant 'P'.*a voxel is missing"));
            AssertPlainBlocks(Build(Plant("P", VoxelPlantForm.Column, _a)), _a);
        }

        [Test]
        public void ColumnOnAWall_IsReported(){
            VoxelPlant plant = Plant("P", VoxelPlantForm.Column, _a);
            plant.tip = _b;
            plant.support = VoxelSupport.Wall;
            LogAssert.Expect(LogType.Warning, new Regex("Plant 'P'.*a column stands on the ground or hangs"));
            AssertPlainBlocks(Build(plant), _a, _b);
        }

        [Test]
        public void VoxelInTwoPlants_StaysWithTheFirst(){
            VoxelPlant second = Plant("Second", VoxelPlantForm.Sizes, _b);
            second.larger = new[]{ _a };
            LogAssert.Expect(LogType.Warning, new Regex("Plant 'Second'.*'A' belongs to another plant"));
            VoxelPlantTable table = Build(Plant("First", VoxelPlantForm.Single, _a), second);
            Assert.AreEqual(VoxelSupport.Ground, table.SupportOf(Id(_a)));
            AssertPlainBlocks(table, _b);
        }

        [Test]
        public void VoxelNamedTwiceInOnePlant_IsReported(){
            VoxelPlant plant = Plant("P", VoxelPlantForm.Sizes, _a);
            plant.larger = new[]{ _b, _a };
            LogAssert.Expect(LogType.Warning, new Regex("Plant 'P'.*'A' is named twice"));
            AssertPlainBlocks(Build(plant), _a, _b);
        }

        [Test]
        public void PiecesThatTurnDifferently_AreReported(){
            _b.topBottom = !_a.topBottom;
            VoxelPlant plant = Plant("P", VoxelPlantForm.Column, _a);
            plant.tip = _b;
            LogAssert.Expect(LogType.Warning, new Regex("Plant 'P'.*'B' turns or stands"));
            AssertPlainBlocks(Build(plant), _a, _b);
        }

        [Test]
        public void VoxelOrLiquidNotRegistered_IsReported(){
            VoxelPlant floating = Plant("Pad", VoxelPlantForm.Single, _a);
            floating.support = VoxelSupport.Liquid;
            LogAssert.Expect(LogType.Warning, new Regex("Plant 'P'.*'NotRegistered' is not registered"));
            LogAssert.Expect(LogType.Warning, new Regex("Plant 'Pad'.*the liquid it floats on"));
            AssertPlainBlocks(Build(Plant("P", VoxelPlantForm.Single, _other), floating), _a);
        }
    }
}
