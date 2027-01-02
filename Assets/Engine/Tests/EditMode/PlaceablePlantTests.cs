using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using static Engine.Scripts.VoxelConfig.Data.Voxel.VoxelHolder;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Everything the player can place that needs a hold, one test per inventory entry: clicked on every side of every
    ///     kind of block, in air and in water, then picked, broken, and left without its hold. What each may stand on is
    ///     written out by hand in <see cref="Rows" />; a new plant without a row fails.
    /// </summary>
    [Category(TestTiers.Smoke)]
    [Category(TestAreas.Engine)]
    public class PlaceablePlantTests : PlantEditFixture{
        private const VoxelHolder AnyBlock = Soil | Sand | Rock | Wood | Built, Seabed = Soil | Sand | Rock;
        private static readonly int3[] Floor = { new(0, 1, 0) }, Ceiling = { new(0, -1, 0) }, FloorAndCeiling = { new(0, 1, 0), new(0, -1, 0) };
        private static readonly int3[] Walls = { new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1) }, Nowhere = { };
        private static readonly int3[] Faces = Walls.Concat(FloorAndCeiling).ToArray();

        /// <summary>Entries, the faces of a block they go on, the blocks, and whether they live in water, in air, or in both (null).</summary>
        private static readonly (string names, int3[] faces, VoxelHolder on, bool? water)[] Rows = {
            ("GrassFSwamp FlowersBlue FlowersRed FlowersYellow PinkPetals WheatStage1", Floor, Soil, false),
            ("GrassF GrassFDead GrassFDry Flowers DeadBush", Floor, Soil | Sand, false),
            ("Fern Reeds", Floor, Soil | Sand | Rock, false),
            ("ReedsTall", Floor, Seabed, null),
            ("MushroomBrown MushroomRed MushroomTan", Floor, Soil | Rock | Wood, false),
            ("Cactus", Floor, Sand, false),
            ("MossCarpet", Floor, AnyBlock | Leaves, false),
            ("Rock RockMossy Torch", Floor, AnyBlock, false),
            ("CoralBranchDeadBlue CoralBranchDeadPink CoralBranchDeadYellow CoralFanDeadBlue CoralFanDeadPink CoralFanDeadYellow", Floor, Seabed, false),
            ("CoralWallFanDeadBlue CoralWallFanDeadPink CoralWallFanDeadYellow", Walls, Seabed, false),
            ("Kelp SeagrassSmall SeaPickle1 TubeSponge TubeWorm", Floor, Seabed, true),
            ("CoralBranchBlue CoralBranchPink CoralBranchYellow CoralFanBlue CoralFanPink CoralFanYellow", Floor, Seabed, true),
            ("CoralWallFanBlue CoralWallFanPink CoralWallFanYellow", Walls, Seabed, true),
            ("PointedDripstone PointedBasalt Icicle", FloorAndCeiling, AnyBlock, false),
            ("HangingMoss HangingRoots GlowWormThreads", Ceiling, Soil | Rock | Wood | Leaves, false),
            ("AmethystCluster CelestineCluster CitrineCluster GypsumCrystalCluster QuartzCluster", Faces, AnyBlock, false),
            ("WallMoss Lichen", Faces, Soil | Rock | Wood | Leaves | Built, false),
            ("Vines", Walls, Soil | Rock | Wood | Leaves | Built, false),
            ("BracketFungus", Walls, Soil | Rock | Wood | Leaves, false),
            ("LilyPad", Nowhere, None, false)
        };

        /// <summary>The blocks clicked on: what each is to a plant, written out by hand.</summary>
        private static readonly (string name, VoxelHolder kind)[] Blocks = {
            ("Grass", Soil), ("Dirt", Soil), ("Sand", Sand), ("Stone", Rock), ("Gravel", Rock), ("Ice", Rock), ("Snow", Rock), ("CoralBlockBlue", Rock),
            ("LogOak", Wood), ("PlanksOak", Wood), ("Leaves", Leaves), ("BrickRed", Built), ("Glass", Built),
            ("StoneSlab", None), ("SinterStairs", None), ("SnowLayer", None), ("Cactus", None), ("MossCarpet", None), ("LilyPad", None)
        };

        /// <summary>Plants of several sizes, smallest first; each is one entry.</summary>
        private static readonly string[] Stages = {
            "SeagrassSmall SeagrassMedium Seagrass SeagrassTall", "SeaPickle1 SeaPickle2 SeaPickle3 SeaPickle4",
            "WheatStage1 WheatStage2 WheatStage3 WheatStage4", "GrassF GrassFTall"
        };

        private static IEnumerable<string> Names => Rows.SelectMany(r => r.names.Split(' '));

        /// <summary>The first piece of a plant: a stacked one starts with its tip.</summary>
        private static string FirstPiece(string plant){
            return plant switch{
                "Kelp" => "KelpTop",
                "ReedsTall" => "ReedsTallTop",
                "PointedDripstone" or "PointedBasalt" or "Icicle" or "HangingMoss" or "HangingRoots" => plant + "Tip",
                _ => plant
            };
        }

        [Test]
        public void EveryEntryThatNeedsAHold_HasItsRow(){
            List<string> entries = new();
            for (ushort id = 1; id < _registry.BaseCount; id++)
                if (_registry.EntryOf(id) == id && _registry.Plants.SupportOf(id) != VoxelSupport.None){
                    Assert.IsTrue(_registry.TryGet(id, out Voxel voxel));
                    entries.Add(voxel.name);
                }

            CollectionAssert.AreEquivalent(Names, entries, "a plant of the inventory without a row here, or a row without a plant");
        }

        [Test]
        public void EveryFoliageVoxel_IsAnEntry_OrAPieceOrStageOfOne(){
            HashSet<string> names = new(Names);
            for (ushort id = 1; id < _registry.BaseCount; id++){
                Assert.IsTrue(_registry.TryGet(id, out Voxel voxel) && _registry.TryGet(_registry.EntryOf(id), out Voxel _));
                if (voxel.meshLayer != MeshLayer.Foliage) continue;
                _registry.TryGet(_registry.EntryOf(id), out Voxel entry);
                Assert.IsTrue(names.Contains(entry.name), $"{voxel.name} belongs to {entry.name}");
            }
        }

        [TestCaseSource(nameof(Names))]
        public void Placed_OnEveryBlock_OnEveryFace_InAirAndInWater(string plant){
            (string _, int3[] faces, VoxelHolder on, bool? inWater) = Rows.First(r => r.names.Split(' ').Contains(plant));
            int3 block = new(8, 72, 8);
            List<string> wrong = new();
            foreach ((string ground, VoxelHolder kind) in Blocks)
            foreach (int3 face in Faces)
            foreach (bool water in new[]{ false, true }){
                int3 cell = block + face;
                string empty = water ? "Water" : "", at = $"{plant} on {ground}, face {face}, in {(water ? "water" : "air")}: ";
                Set(block, ground);
                Set(cell, water ? "Water" : null);
                bool expected = (on & kind) != 0 && water == (inWater ?? water) && faces.Any(f => f.Equals(face));
                if (Click(plant, block, face) != expected){
                    wrong.Add(at + (expected ? "refused" : $"placed {At(cell)}"));
                }
                else if (!expected){
                    if (At(cell) != empty || At(block) != ground) wrong.Add(at + "refused, but something changed");
                }
                else{
                    string placed = At(cell);
                    if (placed.TrimEnd('~', '^') != FirstPiece(plant) || placed.Contains('~') != water) wrong.Add(at + $"became {placed}");
                    if (At(block) != ground) wrong.Add(at + "changed its block");
                    string[] before = Around(cell);
                    Click(plant, cell, face, false);
                    if (!Around(cell).SequenceEqual(before)) wrong.Add(at + "a held button went on");
                    if (!Picked(cell, face)) wrong.Add(at + "cannot be picked");
                    Break(cell);
                    if (At(cell) != empty || At(block) != ground) wrong.Add(at + $"broken, it leaves {At(cell)} on {At(block)}");
                    Assert.IsTrue(Click(plant, block, face), at + "again");
                    Break(block);
                    if (At(cell) != empty) wrong.Add(at + "stays without its block");
                    Set(block, ground);
                    Set(cell, water ? "Water" : null);
                    Assert.IsTrue(Click(plant, block, face), at + "again");
                    _edit.Clear();
                    _edit.PlaceAt(Id("StoneSlab"), block);
                    Commit();
                    if (At(cell) != empty) wrong.Add(at + "stays on a slab put in place of its block");
                }

                Set(cell, null);
                Set(block, null);
            }

            Assert.IsEmpty(wrong, $"{wrong.Count} wrong:\n" + string.Join("\n", wrong.Take(25)));
        }

        private string[] Around(int3 cell){
            return Faces.Select(f => At(cell + f)).Prepend(At(cell)).ToArray();
        }

        /// <summary>Whether the player's ray hits the voxel of a cell from three sides in front of its hold.</summary>
        private bool Picked(int3 cell, int3 face){
            ushort id = _manager.GetVoxel(cell);
            VoxelTarget target = _registry.TargetOf(id);
            float3 middle = cell + VoxelRaycast.PlantOffset(cell.x, cell.z, target.Offset) + (target.Min + target.Max) * 0.5f;
            foreach (float3 tilt in new[]{ new float3(0.31f, 0.27f, 0.23f), new float3(-0.29f, -0.21f, 0.33f), new float3(0.05f, 0.11f, -0.35f) }){
                float3 eye = middle + ((float3)face + tilt) * 2.5f;
                if (!VoxelRaycast.Cast(eye, middle - eye, 5f, _manager.GetVoxel, _registry.TargetShapes, out VoxelHit hit) || !hit.Cell.Equals(cell)) return false;
            }

            return true;
        }

        [TestCaseSource(nameof(Stages))]
        public void ClicksOnAPlantOfStages_MakeItLarger_UntilItIsGrown(string chain){
            string[] stages = chain.Split(' ');
            bool water = Rows.First(r => r.names.Split(' ').Contains(stages[0])).water == true;
            string mark = water ? "~" : "", empty = water ? "Water" : "";
            int3 block = new(8, 72, 8), cell = block + Up;
            Set(block, "Dirt");
            if (water) FillWater(cell, 3);
            Assert.IsTrue(Click(stages[0], block, Up));
            for (int i = 0; i < stages.Length; i++){
                Assert.AreEqual(Id(stages[0]), _registry.EntryOf(Id(stages[i])), $"{stages[i]} is no entry of its own");
                Assert.AreEqual(stages[i] + mark, At(cell));
                Assert.IsFalse(Click(stages[0], cell, Up, false), "not while the button is held");
                // A piece picked or saved earlier does the same as the entry
                Assert.AreEqual(i < stages.Length - 1, Click(stages[i], cell, Up), $"a click on {stages[i]}");
                Assert.AreEqual(empty, At(cell + Up), "it grows in its cell");
            }

            Break(cell);
            Assert.AreEqual(empty, At(cell), "all of it goes");
            foreach (string stage in stages){
                _edit.Clear();
                Assert.IsTrue(_edit.PlaceAt(Id(stage), cell), $"setvoxel {stage}");
                Commit();
                Assert.AreEqual(stage + mark, At(cell), "a command puts the stage it names");
                Break(block);
                Assert.AreEqual(empty, At(cell), $"{stage} goes with its ground");
                Set(block, "Dirt");
            }
        }

        [TestCase("Seagrass", "SeagrassTall")]
        [TestCase("GrassF", "GrassFTall")]
        public void AStageTallerThanItsCell_NeedsTheCellAbove(string stage, string tall){
            int3 block = new(8, 72, 8), cell = block + Up;
            Set(block, "Dirt");
            bool water = stage == "Seagrass";
            if (water) FillWater(cell, 1);
            _edit.Clear();
            Assert.IsTrue(_edit.PlaceAt(Id(stage), cell));
            Commit();
            if (water) Assert.IsFalse(Click(stage, cell, Up), "it would stand out of the water");
            Set(cell + Up, "Stone");
            Assert.IsFalse(Click(stage, cell, Up), "under a block");
            Set(cell + Up, water ? "Water" : null);
            Assert.IsTrue(Click(stage, cell, Up));
            Assert.AreEqual(tall + (water ? "~" : ""), At(cell));
        }

        [Test]
        public void ACactus_StandsOnSand_WithItsArms_AndFallsWhereItIsCut(){
            int3 sand = new(8, 72, 8), root = sand + Up, side = new(1, 0, 0);
            Set(sand, "Sand");
            Assert.IsTrue(Click("Cactus", sand, Up));
            for (int i = 0; i < 4; i++) Assert.IsTrue(Click("Cactus", root + Up * i, Up), "on top of itself");
            Assert.IsTrue(Click("Cactus", root + Up * 2, side), "an arm");
            Assert.IsTrue(Click("Cactus", root + Up * 2 + side, side), "a longer arm");
            Assert.IsTrue(Click("Cactus", root + Up * 2 + side * 2, Up), "bent up");
            CollectionAssert.AreEqual(new[]{ "Cactus", "Cactus", "" }, Column(root + Up * 2 + side * 2, Up, 3));
            Break(root + Up * 2 + side);
            CollectionAssert.AreEqual(new[]{ "", "", "" }, Column(root + Up * 2 + side, Up, 3), "the arm goes where it is cut");
            CollectionAssert.AreEqual(new[]{ "", "", "" }, Column(root + Up * 2 + side * 2, Up, 3), "to its end");
            CollectionAssert.AreEqual(Enumerable.Repeat("Cactus", 5).ToArray(), Column(root, Up, 5), "the stem stays");
            Assert.IsTrue(Click("Cactus", root + Up * 3, side));
            Break(root + Up);
            CollectionAssert.AreEqual(new[]{ "Cactus", "", "", "", "" }, Column(root, Up, 5));
            Assert.AreEqual("", At(root + Up * 3 + side), "the arm above the cut");
            Break(sand);
            Assert.AreEqual("", At(root));
        }
    }
}
