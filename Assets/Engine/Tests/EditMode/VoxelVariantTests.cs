using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Turned voxel variants: base ids stay as they were, every orientation gets its own id after all bases, the
    ///     lookups round-trip, variants copy their base's values, and the turned shapes and textures are correct.
    /// </summary>
    [Category(TestTiers.Smoke)]
    [Category(TestAreas.Engine)]
    public class VoxelVariantTests{
        private const string ModelPath = "VoxelDataPackages/Standard/Models/";
        private RegistryTestFixtures _fixtures;
        private readonly List<IDisposable> _disposables = new();
        private VoxelDataPackage _package;
        private Texture2D _tex;
        private VoxelRegistry _standard;

        [SetUp]
        public void SetUp(){
            _fixtures = new RegistryTestFixtures();
            _package = _fixtures.CreatePackage(RegistryTestFixtures.Prefix);
            _tex = _fixtures.CreateTexture("Tex", new Color32(10, 20, 30, 255));
        }

        [TearDown]
        public void TearDown(){
            foreach (IDisposable disposable in _disposables) disposable.Dispose();
            _disposables.Clear();
            _fixtures.DestroyAll();
        }

        [OneTimeTearDown]
        public void DisposeStandard(){
            _standard?.Dispose();
            _standard = null;
        }

        private static TextAsset Shape(string name){
            TextAsset model = Resources.Load<TextAsset>(ModelPath + name);
            Assert.IsNotNull(model, name);
            return model;
        }

        private static List<BakedQuad> Baked(string name){
            return VoxelModel.Parse(Shape(name).text, name).Bake();
        }

        private Voxel CreateVoxel(string name, TextAsset shape, VoxelFacing facing, bool topBottom){
            Voxel voxel = _fixtures.CreateVoxel(name, _package, shape, _tex);
            voxel.facing = facing;
            voxel.topBottom = topBottom;
            return voxel;
        }

        private VoxelRegistry Registry(params Voxel[] voxels){
            VoxelRegistry registry = _fixtures.CreateVoxelRegistry(voxels);
            _disposables.Add(registry);
            return registry;
        }

        /// <summary>A rotatable voxel of every mode and toggle combination, then a plain one, on the cube shape.</summary>
        private (VoxelRegistry registry, Voxel[] voxels) EveryMode(TextAsset shape){
            List<Voxel> voxels = new();
            foreach (VoxelFacing facing in Enum.GetValues(typeof(VoxelFacing)))
            foreach (bool topBottom in new[]{ false, true })
                voxels.Add(CreateVoxel($"{facing}{(topBottom ? "TB" : "")}", shape, facing, topBottom));
            voxels.Add(CreateVoxel("Plain", shape, VoxelFacing.None, false));
            return (Registry(voxels.ToArray()), voxels.ToArray());
        }

        private static ushort Id(VoxelRegistry registry, Voxel voxel){
            return registry.GetIdOrThrow(voxel.GetFullName());
        }

        /// <summary>Every orientation byte a voxel has, base first, in variant order.</summary>
        private static IEnumerable<byte> Orientations(Voxel voxel){
            int count = VoxelOrientation.Count(voxel.facing, voxel.topBottom);
            for (int index = 0; index < count; index++) yield return VoxelOrientation.AtIndex(voxel.facing, voxel.topBottom, index);
        }

        /// <summary>Quads and texture ids of one face range of a render definition.</summary>
        private static List<(QuadDef quad, ushort tex)> Quads(VoxelRegistry registry, uint2 range){
            List<(QuadDef, ushort)> quads = new();
            for (uint i = range.x; i < range.x + range.y; i++){
                uint pair = registry.QuadTexPairs[(int)i];
                quads.Add((registry.QuadArray[pair & 0xFFFF], (ushort)(pair >> 16)));
            }

            return quads;
        }

        private static IEnumerable<(QuadDrawCondition condition, uint2 range)> Ranges(Voxel.VoxelDef def){
            yield return (QuadDrawCondition.Always, def.Always);
            yield return (QuadDrawCondition.Right, def.Right);
            yield return (QuadDrawCondition.Left, def.Left);
            yield return (QuadDrawCondition.Up, def.Up);
            yield return (QuadDrawCondition.Down, def.Down);
            yield return (QuadDrawCondition.Forward, def.Front);
            yield return (QuadDrawCondition.Backward, def.Back);
        }

        private static float3[] Corners(QuadDef quad){
            return new[]{ quad.position00, quad.position01, quad.position02, quad.position03 };
        }

        #region Registry

        /// <summary>Name → id of every Standard voxel, read from the package before turned variants existed.</summary>
        private static readonly string[] StandardOrder = {
            "Stone", "Dirt", "Grass", "Water", "GrassF", "CottonBlue", "CottonGreen", "CottonRed", "CottonTan",
            "DirtGravel", "BrickGrey", "BrickRed", "Cactus", "Glass", "GrassFDead", "GrassFDry", "GreystoneRubyOre",
            "Ice", "Lava", "Leaves", "LeavesOrange", "LogBirch", "LogOak", "MushroomBrown", "MushroomRed",
            "MushroomTan", "Oven", "PlanksOak", "PlanksAcacia", "Rock", "RockMossy", "Sand", "SandGrey", "SandRed",
            "SandStoneRed", "SandStoneRedEmeraldOre", "StoneCoalOre", "StoneDiamondOre", "StoneGoldOre",
            "Gravel", "StoneGrey", "StoneIronBrownOre", "StoneCopperOre", "StoneSilverOre", "WheatStage1",
            "WheatStage2", "WheatStage3", "WheatStage4", "Workbench", "Flowers", "Snow", "StoneSlab",
            "LeavesSpruce", "LogSpruce", "DeadBush"
        };

        [Test]
        public void StandardPackage_BaseIdsMatchSnapshot(){
            VoxelRegistry registry = StandardRegistry(out Voxel[] voxels);
            Assert.AreEqual(0, registry.GetIdOrThrow("std:air"));
            for (int i = 0; i < StandardOrder.Length; i++)
                Assert.AreEqual(i + 1, registry.GetIdOrThrow("std:" + StandardOrder[i]), StandardOrder[i]);
            // Voxels appended to the package later take the next base ids, before every variant
            Assert.AreEqual(voxels.Length + 1, registry.BaseCount);
            AssertLookupsRoundTrip(registry);
        }

        [Test]
        public void StandardPackage_HasNoCombinedVoxels(){
            // DEC-203: no voxel with one material's top on another's side (the gravels are one texture all round and stay)
            List<Voxel> voxels = Resources.Load<VoxelDataPackage>("VoxelDataPackages/Standard/Standard").voxel;
            Assert.IsTrue(voxels.All(v => v), "no missing voxel in the package list");
            foreach (string name in new[]{
                         "DirtSandy", "StoneSandy", "StoneGreySandy", "SandStoneRedSandy", "StoneGrassy", "DirtSnowy", "StoneSnowy"
                     })
                Assert.IsFalse(voxels.Any(v => v.name == name), name);
        }

        /// <summary>The shipped voxels, registered once for the fixture; only read it.</summary>
        private VoxelRegistry StandardRegistry(out Voxel[] voxels){
            VoxelDataPackage package = Resources.Load<VoxelDataPackage>("VoxelDataPackages/Standard/Standard");
            Assert.IsNotNull(package);
            voxels = package.voxel.Where(v => v).ToArray();
            if (_standard != null) return _standard;
            VoxelRegistry registry = new();
            registry.Initialize(Resources.Load<Texture2D>("Artwork/TexError"), Resources.Load<Texture2D>("Artwork/TexErrorT"),
                Resources.Load<Texture2D>("Artwork/TexErrorT"));
            foreach (Voxel voxel in voxels) registry.Register(package.packagePrefix, voxel);
            registry.FinalizeRegistry();
            return _standard = registry;
        }

        [Test]
        public void EveryMode_HasFacingsTimesHalvesIds_AfterAllBases(){
            (VoxelRegistry registry, Voxel[] voxels) = EveryMode(Shape("Cube"));
            int expected = 1 + voxels.Length;
            Assert.AreEqual(expected, registry.BaseCount, "air + one base per voxel");

            int[] facings = { 1, 3, 4, 6, 5 };
            int next = registry.BaseCount;
            foreach (Voxel voxel in voxels){
                ushort baseId = Id(registry, voxel);
                Assert.Less(baseId, registry.BaseCount);
                int count = voxel.facing == VoxelFacing.Slab && voxel.topBottom
                    ? 6 // only the lying half has an upper one
                    : facings[(int)voxel.facing] * (voxel.topBottom ? 2 : 1);
                Assert.AreEqual(count, VoxelOrientation.Count(voxel.facing, voxel.topBottom), voxel.name);

                List<byte> orientations = Orientations(voxel).ToList();
                Assert.AreEqual(count, orientations.Distinct().Count(), voxel.name);
                Assert.AreEqual(baseId, registry.VariantOf(baseId, 0), voxel.name);
                // Variants follow in base order, then facing index, then top/bottom
                foreach (byte orientation in orientations.Skip(1))
                    Assert.AreEqual(next++, registry.VariantOf(baseId, orientation), $"{voxel.name} {orientation}");
                expected += count - 1;
            }

            Assert.AreEqual(expected, registry.GetAllEntries().Count);
            Assert.AreEqual(expected, registry.FirstUnknown);
            Assert.AreEqual(expected + VoxelRegistry.UnknownIds, registry.GetVoxelGenData().VoxelRenderDefs.Length);
            Assert.AreEqual(expected + VoxelRegistry.UnknownIds, registry.GetLightTable().Count);
            AssertLookupsRoundTrip(registry);
        }

        private static void AssertLookupsRoundTrip(VoxelRegistry registry){
            int count = registry.GetAllEntries().Count;
            VoxelVariantTable table = registry.GetVariantTable();
            Assert.AreEqual(count, registry.FirstUnknown, "every id with a name comes before those kept free");
            Assert.AreEqual(count + VoxelRegistry.UnknownIds, table.Count);
            ushort look = table.BaseOf((ushort)count);
            Assert.AreNotEqual(0, look);
            for (int id = count; id < table.Count; id++){
                Assert.IsFalse(registry.TryGetName((ushort)id, out _), "no voxel has an id kept free");
                Assert.AreEqual(look, table.BaseOf((ushort)id));
                Assert.AreEqual(id, table.DryOf((ushort)id));
                Assert.AreEqual(0, table.LayersOf((ushort)id));
            }

            for (ushort id = 0; id < count; id++){
                ushort baseId = registry.BaseOf(id);
                byte orientation = registry.OrientationOf(id);
                int layers = registry.LayersOf(id);
                if (layers > 1){
                    // A height variant: found by its layers, not by an orientation
                    Assert.AreEqual(id, registry.WithLayers(baseId, layers), $"height variant {id}");
                    Assert.AreEqual(id, table.WithLayers(baseId, layers), $"height variant {id}");
                    Assert.AreEqual(baseId, table.BaseOf(id));
                    Assert.Less(baseId, registry.BaseCount, $"height variant {id}");
                    continue;
                }

                Assert.AreEqual(registry.DryOf(id), registry.VariantOf(baseId, orientation), $"id {id}");
                Assert.AreEqual(registry.DryOf(id), table.DryOf(id), $"id {id}");
                Assert.AreEqual(baseId, table.BaseOf(id));
                Assert.AreEqual(orientation, table.OrientationOf(id));
                if (id < registry.BaseCount){
                    Assert.AreEqual(id, baseId, $"base {id}");
                    Assert.AreEqual(0, orientation, $"base {id}");
                }
                else Assert.Less(baseId, registry.BaseCount, $"variant {id}");
            }
        }

        [Test]
        public void VariantOf_UnknownOrientation_GivesTheBase(){
            Voxel plain = CreateVoxel("Plain", Shape("Cube"), VoxelFacing.None, false);
            Voxel log = CreateVoxel("Log", Shape("Cube"), VoxelFacing.Axis, false);
            VoxelRegistry registry = Registry(plain, log);
            ushort plainId = Id(registry, plain), logId = Id(registry, log);
            Assert.AreEqual(plainId, registry.VariantOf(plainId, VoxelOrientation.AxisX));
            Assert.AreEqual(logId, registry.VariantOf(logId, VoxelOrientation.UpsideDown), "no top/bottom");
            Assert.AreEqual(logId, registry.VariantOf(logId, 5), "Axis has three facings");
            Assert.AreNotEqual(logId, registry.VariantOf(logId, VoxelOrientation.AxisX));
        }

        [Test]
        public void Variants_ShareTheirBaseValues_AndResolveToTheBaseAsset(){
            Voxel lamp = CreateVoxel("Lamp", Shape("Cube"), VoxelFacing.Full, true);
            lamp.lightAttenuation = 3;
            lamp.lightEmission = new Vector3Int(15, 9, 3);
            lamp.glow = 77;
            lamp.collision = false;
            Voxel glass = _fixtures.CreateVoxel("Pane", _package, Shape("Half"), _tex, MeshLayer.Transparent);
            glass.facing = VoxelFacing.Horizontal;
            glass.topBottom = true;
            glass.surfaceAlpha = 0.5f;
            glass.depthFadeDistance = 4f;
            VoxelRegistry registry = Registry(lamp, glass);

            VoxelLightTable light = registry.GetLightTable();
            foreach (Voxel voxel in new[]{ lamp, glass }){
                ushort baseId = Id(registry, voxel);
                Voxel.VoxelDef baseDef = registry.GetVoxelGenData().GetRenderDef(baseId);
                foreach (byte orientation in Orientations(voxel).Skip(1)){
                    ushort id = registry.VariantOf(baseId, orientation);
                    Voxel.VoxelDef def = registry.GetVoxelGenData().GetRenderDef(id);
                    string label = $"{voxel.name} {orientation}";
                    Assert.AreEqual(id, def.Id, label);
                    Assert.AreEqual(baseDef.MeshLayer, def.MeshLayer, label);
                    Assert.AreEqual(baseDef.Collision, def.Collision, label);
                    Assert.AreEqual(baseDef.LightAttenuation, def.LightAttenuation, label);
                    Assert.AreEqual(baseDef.LightEmission, def.LightEmission, label);
                    Assert.AreEqual(baseDef.Glow, def.Glow, label);
                    Assert.AreEqual(baseDef.SurfaceAlpha, def.SurfaceAlpha, label);
                    Assert.AreEqual(baseDef.VolumeFog, def.VolumeFog, label + " (depth fade)");
                    Assert.AreEqual(baseDef.AlwaysRenderAllFaces, def.AlwaysRenderAllFaces, label);
                    Assert.AreEqual(baseDef.HidesNeighbourFaces, def.HidesNeighbourFaces, label);
                    Assert.AreEqual(light.Attenuation[baseId], light.Attenuation[id], label);
                    Assert.AreEqual(light.Emission[baseId], light.Emission[id], label);

                    Assert.IsTrue(registry.TryGet(id, out Voxel so), label);
                    Assert.AreSame(voxel, so, label);
                    Assert.IsTrue(registry.TryGetName(id, out FixedString32Bytes name), label);
                    StringAssert.StartsWith(voxel.GetFullName() + "#", name.ToString(), label);
                }
            }

            Assert.AreNotEqual(0, registry.GetVoxelGenData().GetRenderDef(Id(registry, glass)).VolumeFog);
            // The voxel map holds the assets' names only; variants resolve to their base
            Assert.AreEqual(registry.BaseCount, registry.VoxelMap.Count);
            CollectionAssert.AllItemsAreUnique(registry.GetAllEntries().Select(e => e.Value.ToString()).ToList());
        }

        [Test]
        public void VariantNames_CarryTheOrientationSuffix(){
            Voxel log = CreateVoxel("Log", Shape("Cube"), VoxelFacing.Axis, false);
            Voxel oven = CreateVoxel("Oven", Shape("Cube"), VoxelFacing.Full, true);
            VoxelRegistry registry = Registry(log, oven);
            Assert.AreEqual(registry.VariantOf(Id(registry, log), VoxelOrientation.AxisX), registry.GetIdOrThrow("std:Log#x"));
            Assert.AreEqual(registry.VariantOf(Id(registry, log), VoxelOrientation.AxisZ), registry.GetIdOrThrow("std:Log#z"));
            ushort oven0 = Id(registry, oven);
            Assert.AreEqual(registry.VariantOf(oven0, VoxelOrientation.UpsideDown), registry.GetIdOrThrow("std:Oven#u"));
            Assert.AreEqual(registry.VariantOf(oven0, VoxelOrientation.FrontNegX), registry.GetIdOrThrow("std:Oven#-x"));
            Assert.AreEqual(registry.VariantOf(oven0, VoxelOrientation.Make(VoxelOrientation.FrontPosY, true)),
                registry.GetIdOrThrow("std:Oven#+yu"));
        }

        #endregion

        #region Geometry

        [Test]
        public void RotatedQuads_StayInTheUnitCube_AndNormalsMatchTheirConditions(
            [Values("Cube", "Half", "Cross")] string shapePath){
            (VoxelRegistry registry, Voxel[] voxels) = EveryMode(Shape(shapePath));
            foreach (Voxel voxel in voxels)
            foreach (byte orientation in Orientations(voxel)){
                ushort id = registry.VariantOf(Id(registry, voxel), orientation);
                Voxel.VoxelDef def = registry.GetVoxelGenData().GetRenderDef(id);
                int quadCount = 0;
                foreach ((QuadDrawCondition condition, uint2 range) in Ranges(def))
                foreach ((QuadDef quad, _) in Quads(registry, range)){
                    string label = $"{voxel.name} {orientation} {condition}";
                    quadCount++;
                    foreach (float3 corner in Corners(quad))
                        Assert.IsTrue(math.all(corner >= -1e-5f) && math.all(corner <= 1f + 1e-5f),
                            $"{label}: corner {corner}");
                    if (condition != QuadDrawCondition.Always)
                        Assert.IsTrue(math.all(math.abs(quad.normal - VoxelOrientation.Direction(condition)) < 1e-5f),
                            $"{label}: normal {quad.normal}");
                    // Integer basis: the ambient occlusion steps one voxel along up and right
                    Assert.AreEqual(0f, math.dot(quad.up, quad.right), 1e-5f, label);
                }

                Assert.AreEqual(Baked(shapePath).Count, quadCount, $"{voxel.name} {orientation}");
            }
        }

        [Test]
        public void RotatedFullCube_CullsLikeItsBase(){
            (VoxelRegistry registry, Voxel[] voxels) = EveryMode(Shape("Cube"));
            foreach (Voxel voxel in voxels){
                Voxel.VoxelDef baseDef = registry.GetVoxelGenData().GetRenderDef(Id(registry, voxel));
                Assert.IsTrue(baseDef.HidesNeighbourFaces, voxel.name);
                foreach (byte orientation in Orientations(voxel)){
                    Voxel.VoxelDef def =
                        registry.GetVoxelGenData().GetRenderDef(registry.VariantOf(Id(registry, voxel), orientation));
                    Assert.IsTrue(def.HidesNeighbourFaces);
                    Assert.AreEqual(baseDef.MeshLayer, def.MeshLayer);
                    Assert.AreEqual(baseDef.AlwaysRenderAllFaces, def.AlwaysRenderAllFaces);
                    foreach ((QuadDrawCondition condition, uint2 range) in Ranges(def)){
                        List<(QuadDef quad, ushort tex)> quads = Quads(registry, range);
                        if (condition == QuadDrawCondition.Always){
                            Assert.AreEqual(0, quads.Count);
                            continue;
                        }

                        // One quad per face, lying on that face of the cube
                        Assert.AreEqual(1, quads.Count, $"{voxel.name} {orientation} {condition}");
                        int3 direction = VoxelOrientation.Direction(condition);
                        float plane = math.csum(math.max(direction, 0));
                        foreach (float3 corner in Corners(quads[0].quad))
                            Assert.AreEqual(plane, math.dot(corner, math.abs(direction)), 1e-5f,
                                $"{voxel.name} {orientation} {condition}");
                    }
                }
            }
        }

        [Test]
        public void PartialShapes_DoNotHideNeighbourFaces(){
            Voxel cube = CreateVoxel("Cube", Shape("Cube"), VoxelFacing.None, false);
            Voxel slab = CreateVoxel("Slab", Shape("Half"), VoxelFacing.None, true);
            Voxel plant = _fixtures.CreateVoxel("Plant", _package, Shape("Cross"), _tex, MeshLayer.Foliage);
            VoxelRegistry registry = Registry(cube, slab, plant);
            VoxelEngineRenderGenDataAssert(registry, cube, true);
            VoxelEngineRenderGenDataAssert(registry, slab, false);
            VoxelEngineRenderGenDataAssert(registry, plant, false);
            Assert.IsFalse(registry.GetVoxelGenData().GetRenderDef(
                registry.VariantOf(Id(registry, slab), VoxelOrientation.UpsideDown)).HidesNeighbourFaces);
            Assert.IsFalse(registry.GetVoxelGenData().GetRenderDef(0).HidesNeighbourFaces, "air");
        }

        /// <summary>
        ///     The floor height of the shapes standing on the block's floor across it (cube 16, slab 8), none for an
        ///     upper slab, a plant or a transparent cube.
        /// </summary>
        [Test]
        public void FloorHeight_OfCubeSlabAndOtherShapes(){
            Voxel cube = CreateVoxel("Cube", Shape("Cube"), VoxelFacing.None, false);
            Voxel slab = CreateVoxel("Slab", Shape("Half"), VoxelFacing.None, true);
            Voxel plant = _fixtures.CreateVoxel("Plant", _package, Shape("Cross"), _tex, MeshLayer.Foliage);
            Voxel glass = _fixtures.CreateVoxel("Glass", _package, Shape("Cube"), _tex, MeshLayer.Transparent);
            VoxelRegistry registry = Registry(cube, slab, plant, glass);
            Assert.AreEqual(16, registry.GetVoxelGenData().GetRenderDef(Id(registry, cube)).FloorHeight);
            Assert.AreEqual(8, registry.GetVoxelGenData().GetRenderDef(Id(registry, slab)).FloorHeight);
            Assert.AreEqual(0, registry.GetVoxelGenData().GetRenderDef(
                registry.VariantOf(Id(registry, slab), VoxelOrientation.UpsideDown)).FloorHeight, "the upper slab");
            Assert.AreEqual(0, registry.GetVoxelGenData().GetRenderDef(Id(registry, plant)).FloorHeight);
            Assert.AreEqual(0, registry.GetVoxelGenData().GetRenderDef(Id(registry, glass)).FloorHeight, "not solid");
        }

        /// <summary>
        ///     A voxel that is not solid collides on its collision box (DEC-753): the floor height is its
        ///     <c>collisionHeight</c>, 0 (a full block) when unset, and 0 without collision.
        /// </summary>
        [Test]
        public void FloorHeight_OfANonSolidVoxel_IsItsCollisionBox(){
            Voxel pad = _fixtures.CreateVoxel("Pad", _package, Shape("Cross"), _tex, MeshLayer.Foliage);
            pad.collision = true;
            pad.collisionHeight = 1;
            Voxel leaves = _fixtures.CreateVoxel("Leaves", _package, Shape("Cube"), _tex, MeshLayer.Transparent);
            leaves.collision = true;
            Voxel grass = _fixtures.CreateVoxel("Grass", _package, Shape("Cross"), _tex, MeshLayer.Foliage);
            grass.collision = false;
            grass.collisionHeight = 4;
            VoxelRegistry registry = Registry(pad, leaves, grass);
            Assert.AreEqual(1, registry.GetVoxelGenData().GetRenderDef(Id(registry, pad)).FloorHeight);
            Assert.AreEqual(0, registry.GetVoxelGenData().GetRenderDef(Id(registry, leaves)).FloorHeight, "a full block");
            Assert.AreEqual(0, registry.GetVoxelGenData().GetRenderDef(Id(registry, grass)).FloorHeight, "no collision");
        }

        /// <summary>The shipped lily pad collides on a box 1 texel high (DEC-753), so the player stands on it.</summary>
        [Test]
        public void StandardPackage_LilyPadCollidesOnAThinBox(){
            VoxelRegistry registry = StandardRegistry(out _);
            Voxel.VoxelDef def = registry.GetVoxelGenData().GetRenderDef(registry.GetIdOrThrow("std:LilyPad"));
            Assert.IsTrue(def.Collision);
            Assert.AreEqual(1, def.FloorHeight);
        }

        /// <summary>
        ///     The loose stones are one pick box around all three stones; their feet reach under the floor, but the box the
        ///     ray hits and the outline frames starts at the floor.
        /// </summary>
        [TestCase("std:Rock")]
        [TestCase("std:RockMossy")]
        public void LooseStones_ArePickedFromTheFloorUp(string name){
            VoxelRegistry registry = StandardRegistry(out _);
            ushort id = registry.GetIdOrThrow(name);
            VoxelTarget target = registry.TargetOf(id);
            Assert.Less(target.Min.y, 0f, "feet in the ground");
            Assert.Greater(target.Max.y, 0.25f);
            Assert.LessOrEqual(target.Max.y, 0.5f);
            Assert.AreEqual(1, registry.TargetShapes.BoxCount(id));
            int3 cell = new(0, 1, 0);
            Assert.IsTrue(VoxelRaycast.Cast(new float3(0.5f, 3f, 0.5f), new float3(0, -1, 0), 5f,
                p => p.Equals(cell) ? id : (ushort)0, registry.TargetShapes, out VoxelHit hit));
            Assert.AreEqual(cell, hit.Cell);
            Assert.AreEqual(1f, hit.BoxMin.y, 1e-6f);
            Assert.AreEqual(1f + target.Max.y, hit.BoxMax.y, 1e-6f);
        }

        /// <summary>
        ///     What the player targets: a cube whole, a snow layer and a slab at their height, a plant at its own shape
        ///     without collision, an in-liquid plant as its dry voxel; air and liquids not at all.
        /// </summary>
        [Test]
        public void StandardPackage_TargetBoxesFollowTheDrawnShape(){
            VoxelRegistry registry = StandardRegistry(out _);
            VoxelTarget stone = registry.TargetOf(registry.GetIdOrThrow("std:Stone"));
            Assert.IsTrue(stone.Targetable && stone.Collision, "stone");
            Assert.AreEqual(float3.zero, stone.Min);
            Assert.AreEqual(new float3(1f), stone.Max);

            ushort layer = registry.GetIdOrThrow("std:SnowLayer");
            for (int n = 1; n <= 7; n++){
                VoxelTarget t = registry.TargetOf(registry.WithLayers(layer, n));
                Assert.IsTrue(t.Targetable && t.Collision, $"{n} layers");
                Assert.AreEqual(new float3(0f), t.Min, $"{n} layers");
                Assert.AreEqual(new float3(1f, n / 8f, 1f), t.Max, $"{n} layers");
            }

            VoxelTarget slab = registry.TargetOf(registry.GetIdOrThrow("std:StoneSlab"));
            Assert.AreEqual(0.5f, slab.Max.y, 1e-6f, "slab");

            Assert.IsFalse(registry.TargetOf(0).Targetable, "air");
            Assert.IsFalse(registry.TargetOf(registry.GetIdOrThrow("std:Water")).Targetable, "water");
            Assert.IsFalse(registry.TargetOf(ushort.MaxValue).Targetable, "unknown id");

            foreach (string name in new[]{ "std:Flowers", "std:GrassF", "std:Torch", "std:CoralFanPink" }){
                VoxelTarget t = registry.TargetOf(registry.GetIdOrThrow(name));
                Assert.IsTrue(t.Targetable, name);
                Assert.IsFalse(t.Collision, name);
                Assert.IsTrue(math.all(t.Min < t.Max), name);
            }

            ushort kelp = registry.GetIdOrThrow("std:Kelp"), wet = registry.InLiquidOf(kelp);
            Assert.AreNotEqual(0, wet, "kelp stands in water");
            VoxelTarget dry = registry.TargetOf(kelp), inWater = registry.TargetOf(wet);
            Assert.IsTrue(inWater.Targetable, "kelp in water");
            Assert.AreEqual(dry.Min, inWater.Min);
            Assert.AreEqual(dry.Max, inWater.Max);
        }

        /// <summary>
        ///     The pick shapes follow the model's parts where they make a real shape: a stair is two boxes (three quarters
        ///     of the block) in all eight orientations; a sea pickle bunch (small parts far apart), crossed planes, a
        ///     tilted coral wall fan, a torch and a cube stay one box, also in water; tall grass reaches two blocks up.
        /// </summary>
        [Test]
        public void StandardPackage_PickShapesFollowTheModelParts(){
            VoxelRegistry registry = StandardRegistry(out _);
            VoxelTargetShapes shapes = registry.TargetShapes;

            ushort stairs = registry.GetIdOrThrow("std:SinterStairs");
            int orientations = 0;
            for (int i = 0; i < shapes.Count; i++){
                ushort id = (ushort)i;
                if (registry.BaseOf(id) != stairs) continue;
                orientations++;
                Assert.AreEqual(2, shapes.BoxCount(id), $"stair id {id}");
                float volume = 0f;
                for (int b = 0; b < 2; b++){
                    shapes.GetBox(id, b, out float3 min, out float3 max);
                    Assert.IsTrue(math.all(min >= -1e-5f) && math.all(max <= 1f + 1e-5f), $"stair id {id} box {b}");
                    float3 size = max - min;
                    volume += size.x * size.y * size.z;
                }

                Assert.AreEqual(0.75f, volume, 1e-4f, $"stair id {id}");
            }

            Assert.AreEqual(8, orientations, "four facings, upright and upside down");

            ushort pickles = registry.GetIdOrThrow("std:SeaPickle3");
            Assert.AreEqual(1, shapes.BoxCount(pickles), "three pickles, one box");
            ushort wet = registry.InLiquidOf(pickles);
            if (wet != 0) Assert.AreEqual(1, shapes.BoxCount(wet), "three pickles in water, one box");

            foreach (string name in new[]{
                         "std:Stone", "std:GrassF", "std:GrassFTall", "std:Torch", "std:StoneSlab", "std:CoralWallFanBlue"
                     })
                Assert.AreEqual(1, shapes.BoxCount(registry.GetIdOrThrow(name)), name);
            Assert.AreEqual(2f, registry.TargetOf(registry.GetIdOrThrow("std:GrassFTall")).Max.y, 1e-4f, "tall grass");
            Assert.GreaterOrEqual(shapes.ReachMax.y, 2f, "the ray looks below a cell for tall plants");
            Assert.Less(shapes.ReachMin.x, 0f, "the ray looks sideways for shifted plants");
        }

        /// <summary>
        ///     The lower part of the tall reeds draws its long leaves up into the next block when dry and bare stems of one
        ///     block in water; both are targeted in their own block only, so the top part above can be aimed at. The leaves
        ///     above the block take no ambient occlusion: the ground's fades out at the block's top, as in the top part.
        ///     Cut or not, the leaves show their tile once from the foot to the tips, so it runs through the joint.
        /// </summary>
        [Test]
        public void StandardPackage_TallReeds_HaveLeavesAboveTheWaterAndBareStemsInIt(){
            VoxelRegistry registry = StandardRegistry(out Voxel[] voxels);
            Voxel reeds = voxels.Single(v => v.name == "ReedsTall");
            ushort dry = Id(registry, reeds), wet = registry.InLiquidOf(dry);
            foreach ((ushort id, Texture2D tile, int blocks) in new[]{ (dry, reeds.all, 2), (wet, reeds.SlotTexture("stems"), 1) }){
                Assert.IsTrue(registry.TryGetTextureIndex(tile, MeshLayer.Foliage, out ushort texture));
                List<(QuadDef quad, ushort tex)> quads = Quads(registry, registry.GetVoxelGenData().GetRenderDef(id).Always);
                Assert.AreEqual(2 * blocks, quads.Count, "crossed planes, one pair per block");
                foreach ((QuadDef quad, ushort tex) in quads){
                    Assert.AreEqual(texture, tex, tile.name);
                    float low = math.min(math.min(quad.position00.y, quad.position01.y), math.min(quad.position02.y, quad.position03.y));
                    float high = math.max(math.max(quad.position00.y, quad.position01.y), math.max(quad.position02.y, quad.position03.y));
                    Assert.AreEqual(1f, high - low, 1e-4f, $"{tile.name}: one block high");
                    Assert.AreEqual(low < 0.5f, QuadFlags.AmbientOcclusion(quad.flags), $"{tile.name}: ambient occlusion in its own block only");
                }

                List<QuadDef> uncut = VoxelModel.Parse("{\"elements\": [" + string.Join(", ", new[]{ (-45, "north"), (45, "south") }.Select(p =>
                    $"{{\"from\": [0, 0, {(blocks == 2 ? "8.06" : "8")}], \"to\": [16, {16 * blocks}, {(blocks == 2 ? "8.06" : "8")}], " +
                    $"\"rotation\": {{\"origin\": [8, 8, 8], \"axis\": \"y\", \"angle\": {p.Item1}, \"rescale\": true}}, " +
                    $"\"faces\": {{\"{p.Item2}\": {{\"uv\": [0, 0, 16, 16]}}}}}}")) + "]}", "Uncut").Bake(new List<string>()).Select(q => q.Quad).ToList();
                foreach ((QuadDef quad, ushort _) in quads){
                    QuadDef whole = uncut.Single(q => math.distance(q.normal, quad.normal) < 1e-4f);
                    foreach ((float3 p, float2 uv, float3 wholeP, float2 wholeUv) in new[]{
                                 (quad.position00, quad.uv00, whole.position00, whole.uv00), (quad.position01, quad.uv01, whole.position01, whole.uv01),
                                 (quad.position02, quad.uv02, whole.position02, whole.uv02), (quad.position03, quad.uv03, whole.position03, whole.uv03)
                             }){
                        Assert.AreEqual(p.y / blocks, uv.y, 1e-4f, $"{tile.name}: the tile's height at y {p.y}");
                        Assert.AreEqual(wholeUv.x, uv.x, 1e-4f, $"{tile.name}: across at y {p.y}");
                        Assert.Less(math.distance(wholeP.xz, p.xz), 1e-4f, $"{tile.name}: on the uncut plane at y {p.y}");
                    }
                }

                Assert.AreEqual(blocks, quads.Max(q => math.max(q.quad.position00.y, q.quad.position03.y)), 1e-4f, tile.name);
                Assert.AreEqual(1f, registry.TargetOf(id).Max.y, 1e-4f, $"{tile.name}: targeted in its own block");
            }
        }

        /// <summary>
        ///     The shipped snow layer comes in seven heights, #2 … #7 after every other id, each its model
        ///     stretched (top at n/8, floor height 2n, open to its neighbours); eight layers are the Snow block.
        /// </summary>
        [Test]
        public void StandardPackage_SnowLayerHasSevenHeights_EightIsSnow(){
            VoxelRegistry registry = StandardRegistry(out _);
            ushort layer = registry.GetIdOrThrow("std:SnowLayer");
            Assert.Less(layer, registry.BaseCount);
            Assert.IsFalse(registry.TryGetId(new FixedString32Bytes("std:SnowLayerHalf"), out _), "SnowLayerHalf is gone");
            int count = registry.GetAllEntries().Count;
            Assert.AreEqual(1, registry.LayersOf(layer));
            Assert.AreEqual(layer, registry.WithLayers(layer, 1));
            for (int n = 2; n <= 7; n++){
                ushort id = registry.WithLayers(layer, n);
                Assert.AreEqual(registry.GetIdOrThrow("std:SnowLayer#" + n), id, $"{n} layers");
                Assert.AreEqual(count - 8 + n, id, "the heights are the last ids, in order");
                Assert.AreEqual(layer, registry.BaseOf(id));
                Assert.AreEqual(n, registry.LayersOf(id));
                Assert.AreEqual(n, registry.LayersOf(registry.WithLayers(id, n)), "from any height");
                Voxel.VoxelDef def = registry.GetVoxelGenData().GetRenderDef(id);
                Assert.AreEqual(2 * n, def.FloorHeight, $"{n} layers");
                Assert.IsFalse(def.HidesNeighbourFaces, $"{n} layers");
                Assert.IsTrue(def.Collision, "as the base");
                QuadDef top = Quads(registry, def.Always).Single().quad;
                Assert.AreEqual(n / 8f, top.position00.y, 1e-6f, $"{n} layers: the top");
                Assert.IsTrue(QuadFlags.IsInset(top.flags), $"{n} layers: the top is inset");
                Assert.IsTrue(registry.TryGet(id, out Voxel so) && so.name == "SnowLayer", "the base's asset");
            }

            Assert.AreEqual(2, registry.GetVoxelGenData().GetRenderDef(layer).FloorHeight);
            Assert.AreEqual(registry.GetIdOrThrow("std:Snow"), registry.WithLayers(layer, 8), "eight layers are Snow");
            Assert.AreEqual(0, registry.WithLayers(layer, 9));
            Assert.AreEqual(0, registry.WithLayers(layer, 0));
            Assert.AreEqual(0, registry.LayersOf(registry.GetIdOrThrow("std:Snow")));
            Assert.AreEqual(0, registry.WithLayers(registry.GetIdOrThrow("std:Stone"), 2), "not layered");
            AssertLookupsRoundTrip(registry);
        }

        /// <summary>A layer placed into a layer of the same voxel adds up, past the highest height to Snow.</summary>
        [Test]
        public void SnowLayers_StackWhenPlaced(){
            VoxelRegistry registry = StandardRegistry(out _);
            ushort layer = registry.GetIdOrThrow("std:SnowLayer"), snow = registry.GetIdOrThrow("std:Snow");
            ushort stone = registry.GetIdOrThrow("std:Stone");
            Assert.AreEqual(registry.WithLayers(layer, 2), VoxelPlacement.InCell(registry, layer, layer));
            Assert.AreEqual(registry.WithLayers(layer, 4), VoxelPlacement.InCell(registry, layer, registry.WithLayers(layer, 3)));
            Assert.AreEqual(registry.WithLayers(layer, 7), VoxelPlacement.InCell(registry, registry.WithLayers(layer, 3), registry.WithLayers(layer, 4)));
            Assert.AreEqual(snow, VoxelPlacement.InCell(registry, layer, registry.WithLayers(layer, 7)), "the eighth layer makes Snow");
            Assert.AreEqual(snow, VoxelPlacement.InCell(registry, registry.WithLayers(layer, 5), registry.WithLayers(layer, 6)), "more than eight");
            Assert.AreEqual(layer, VoxelPlacement.InCell(registry, layer, 0), "into air");
            Assert.AreEqual(layer, VoxelPlacement.InCell(registry, layer, stone), "into another block: placed as it is");
            Assert.AreEqual(stone, VoxelPlacement.InCell(registry, stone, registry.WithLayers(layer, 3)), "another block replaces the layer");
        }

        /// <summary>
        ///     A click places into the clicked cell for a voxel that gives way or a layer stacked from above, else in
        ///     front of the face; it never replaces a solid voxel (the cell above a layer's top can hold stone).
        /// </summary>
        [Test]
        public void Placing_GoesInFrontOfTheFace_AndNeverReplacesASolidVoxel(){
            VoxelRegistry registry = StandardRegistry(out _);
            ushort layer = registry.GetIdOrThrow("std:SnowLayer"), stone = registry.GetIdOrThrow("std:Stone");
            ushort flowers = registry.GetIdOrThrow("std:Flowers"), water = registry.GetIdOrThrow("std:Water");
            int3 up = new(0, 1, 0), east = new(1, 0, 0);
            Assert.AreEqual(int3.zero, VoxelPlacement.PlaceCell(registry, stone, flowers, int3.zero, east), "into a flower");
            Assert.AreEqual(int3.zero, VoxelPlacement.PlaceCell(registry, layer, layer, int3.zero, up), "a layer onto a layer");
            Assert.AreEqual(east, VoxelPlacement.PlaceCell(registry, layer, layer, int3.zero, east), "beside a layer");
            Assert.AreEqual(up, VoxelPlacement.PlaceCell(registry, stone, layer, int3.zero, up), "stone above a layer");

            foreach (ushort current in new[]{ (ushort)0, water, flowers })
                Assert.IsTrue(VoxelPlacement.CanReplace(registry, stone, current), $"stone into {current}");
            Assert.IsTrue(VoxelPlacement.CanReplace(registry, layer, layer), "stacking");
            Assert.IsFalse(VoxelPlacement.CanReplace(registry, stone, stone), "stone into stone");
            Assert.IsFalse(VoxelPlacement.CanReplace(registry, layer, stone), "a layer into stone");
            Assert.IsFalse(VoxelPlacement.CanReplace(registry, stone, layer), "stone into a layer");
            Assert.IsFalse(VoxelPlacement.CanReplace(registry, layer, registry.GetIdOrThrow("std:Snow")), "a layer into Snow");
        }

        private static void VoxelEngineRenderGenDataAssert(VoxelRegistry registry, Voxel voxel, bool hides){
            Assert.AreEqual(hides, registry.GetVoxelGenData().GetRenderDef(Id(registry, voxel)).HidesNeighbourFaces,
                voxel.name);
        }

        [Test]
        public void FourTurnsAboutY_GiveTheIdentity(){
            int3x3 quarter = VoxelOrientation.Rotation(VoxelFacing.Horizontal, VoxelOrientation.FrontPosX);
            Assert.AreEqual(int3x3.identity, math.mul(math.mul(quarter, quarter), math.mul(quarter, quarter)));
            Assert.AreEqual(math.mul(quarter, quarter),
                VoxelOrientation.Rotation(VoxelFacing.Horizontal, VoxelOrientation.FrontNegZ));
            Assert.AreEqual(math.mul(quarter, math.mul(quarter, quarter)),
                VoxelOrientation.Rotation(VoxelFacing.Full, VoxelOrientation.FrontNegX));

            foreach (BakedQuad baked in Baked("Half")){
                QuadDef quad = baked.Quad;
                QuadDef turned = quad;
                for (int i = 0; i < 4; i++) turned = QuadRegistry.Rotate(turned, quarter);
                Assert.AreEqual(quad.position00, turned.position00);
                Assert.AreEqual(quad.position01, turned.position01);
                Assert.AreEqual(quad.position02, turned.position02);
                Assert.AreEqual(quad.position03, turned.position03);
                Assert.AreEqual(quad.normal, turned.normal);
                Assert.AreEqual(quad.up, turned.up);
                Assert.AreEqual(quad.right, turned.right);
                Assert.AreEqual(quad.uv00, turned.uv00);
                Assert.AreEqual(quad.uv03, turned.uv03);
            }
        }

        [Test]
        public void Rotations_TurnTheAuthoredAxesAsSpecified(){
            int3 up = new(0, 1, 0), front = new(0, 0, 1);
            Assert.AreEqual(up, math.mul(VoxelOrientation.Rotation(VoxelFacing.Axis, VoxelOrientation.AxisY), up));
            Assert.AreEqual(0, math.mul(VoxelOrientation.Rotation(VoxelFacing.Axis, VoxelOrientation.AxisX), up).y);
            Assert.AreEqual(1, math.abs(math.mul(VoxelOrientation.Rotation(VoxelFacing.Axis, VoxelOrientation.AxisX), up).x));
            Assert.AreEqual(1, math.abs(math.mul(VoxelOrientation.Rotation(VoxelFacing.Axis, VoxelOrientation.AxisZ), up).z));

            (byte facing, int3 direction)[] fronts = {
                (VoxelOrientation.FrontPosZ, new int3(0, 0, 1)), (VoxelOrientation.FrontPosX, new int3(1, 0, 0)),
                (VoxelOrientation.FrontNegZ, new int3(0, 0, -1)), (VoxelOrientation.FrontNegX, new int3(-1, 0, 0)),
                (VoxelOrientation.FrontPosY, new int3(0, 1, 0)), (VoxelOrientation.FrontNegY, new int3(0, -1, 0))
            };
            foreach ((byte facing, int3 direction) in fronts){
                Assert.AreEqual(direction, math.mul(VoxelOrientation.Rotation(VoxelFacing.Full, facing), front), $"{facing}");
                // The upper half keeps the front and mirrors the profile vertically
                int3x3 upper = VoxelOrientation.Rotation(VoxelFacing.Full, VoxelOrientation.Make(facing, true));
                Assert.AreEqual(direction, math.mul(upper, front), $"{facing} upper");
                Assert.AreEqual(-math.mul(VoxelOrientation.Rotation(VoxelFacing.Full, facing), up), math.mul(upper, up),
                    $"{facing} upper");
                if (facing < 4)
                    Assert.AreEqual(VoxelOrientation.Rotation(VoxelFacing.Full, facing),
                        VoxelOrientation.Rotation(VoxelFacing.Horizontal, facing));
            }
        }

        [Test]
        public void LogAlongX_ShowsTheTopTextureOnItsXFaces_AndSideUvsRunAlongX(){
            Voxel log = CreateVoxel("Log", Shape("Cube"), VoxelFacing.Axis, false);
            log.TextureMode = Voxel.VoxelTexMode.TopBottomSides;
            log.top = _fixtures.CreateTexture("Top", new Color32(200, 0, 0, 255));
            log.bottom = _fixtures.CreateTexture("Bottom", new Color32(0, 200, 0, 255));
            log.side = _fixtures.CreateTexture("Side", new Color32(0, 0, 200, 255));
            VoxelRegistry registry = Registry(log);

            Voxel.VoxelDef baseDef = registry.GetVoxelGenData().GetRenderDef(Id(registry, log));
            ushort top = Quads(registry, baseDef.Up).Single().tex;
            ushort bottom = Quads(registry, baseDef.Down).Single().tex;
            ushort side = Quads(registry, baseDef.Front).Single().tex;
            Assert.AreNotEqual(top, side);
            Assert.AreNotEqual(bottom, side);
            AssertGrain(registry, baseDef.Front, new int3(0, 1, 0), "base");

            Voxel.VoxelDef x = registry.GetVoxelGenData().GetRenderDef(registry.VariantOf(Id(registry, log),
                VoxelOrientation.AxisX));
            CollectionAssert.AreEquivalent(new[]{ top, bottom },
                new[]{ Quads(registry, x.Right).Single().tex, Quads(registry, x.Left).Single().tex });
            foreach (uint2 range in new[]{ x.Up, x.Down, x.Front, x.Back }){
                Assert.AreEqual(side, Quads(registry, range).Single().tex);
                AssertGrain(registry, range, new int3(1, 0, 0), "x");
            }
        }

        /// <summary>The texture's V runs along the axis on the single quad of a face range.</summary>
        private static void AssertGrain(VoxelRegistry registry, uint2 range, int3 axis, string label){
            QuadDef quad = Quads(registry, range).Single().quad;
            float3[] corners = Corners(quad);
            float2[] uvs = { quad.uv00, quad.uv01, quad.uv02, quad.uv03 };
            bool found = false;
            for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++){
                if (uvs[i].x != uvs[j].x || uvs[i].y == uvs[j].y) continue;
                float3 along = math.normalize(corners[j] - corners[i]);
                Assert.AreEqual(1f, math.abs(math.dot(along, axis)), 1e-5f, $"{label}: V runs along {along}");
                found = true;
            }

            Assert.IsTrue(found, label);
        }

        [Test]
        public void UpperSlab_OccupiesTheUpperHalf(){
            Voxel slab = CreateVoxel("Slab", Shape("Half"), VoxelFacing.None, true);
            VoxelRegistry registry = Registry(slab);
            AssertHeight(registry, Id(registry, slab), 0f, 0.5f);
            AssertHeight(registry, registry.VariantOf(Id(registry, slab), VoxelOrientation.UpsideDown), 0.5f, 1f);
        }

        private static void AssertHeight(VoxelRegistry registry, ushort id, float min, float max){
            Voxel.VoxelDef def = registry.GetVoxelGenData().GetRenderDef(id);
            float low = float.MaxValue, high = float.MinValue;
            foreach ((_, uint2 range) in Ranges(def))
            foreach ((QuadDef quad, _) in Quads(registry, range))
            foreach (float3 corner in Corners(quad)){
                low = math.min(low, corner.y);
                high = math.max(high, corner.y);
            }

            Assert.AreEqual(min, low, 1e-5f, $"id {id}");
            Assert.AreEqual(max, high, 1e-5f, $"id {id}");
        }

        #endregion
    }
}
