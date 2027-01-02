using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Commands;
using Engine.Scripts.Data;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;
using O = Engine.Scripts.VoxelConfig.Data.Voxel.VoxelOrientation;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Placing and breaking plants with the shipped voxels in real chunks: which pieces a stacked plant gets, what
    ///     breaks off, what may be placed where, across partition and chunk borders and in water. The ground is stone up to
    ///     y 31, so a column on it starts right at a partition border.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class PlantEditTests : PlantEditFixture{
        private static readonly string[] Standing = { "Kelp", "PointedDripstone", "PointedBasalt", "Icicle" };
        private static readonly string[] Hanging = { "HangingMoss", "HangingRoots", "PointedDripstone", "PointedBasalt", "Icicle" };

        /// <summary>The pieces of a plant from its hold to its tip, written out by hand.</summary>
        private static string[] Pieces(string plant, int length, string mark){
            string[] names = plant switch{
                "Kelp" => Enumerable.Repeat("Kelp", length - 1).Append("KelpTop").ToArray(),
                "HangingMoss" or "HangingRoots" => length switch{
                    1 => new[]{ plant + "Tip" },
                    _ => Enumerable.Repeat(plant, length - 2).Prepend(plant + "Base").Append(plant + "Tip").ToArray()
                },
                _ => length switch{
                    1 => new[]{ plant + "Tip" },
                    2 => new[]{ plant + "Frustum", plant + "Tip" },
                    _ => Enumerable.Repeat(plant, length - 3).Prepend(plant + "Base").Append(plant + "Frustum").Append(plant + "Tip").ToArray()
                }
            };
            return names.Select(n => n + mark).ToArray();
        }

        /// <summary>A plant of <paramref name="length" /> grown by clicks from <paramref name="root" /> on.</summary>
        private (int3 root, int3 grow, string mark) Build(string plant, bool hanging, int length){
            int3 grow = hanging ? Down : Up, root = hanging ? new int3(8, 72, 8) : new int3(8, Ground + 1, 8);
            if (hanging) Set(root + Up, "Stone");
            if (plant == "Kelp") FillWater(root, 12);
            Assert.IsTrue(Click(plant, root - grow, grow), $"{plant} on its hold");
            for (int i = 1; i < length; i++)
                Assert.IsTrue(Click(plant, root + grow * (i / 2), new int3(1, 0, 0)), $"{plant} grows from a click on any piece");
            string mark = plant == "Kelp" ? "~" : hanging && plant is not ("HangingMoss" or "HangingRoots") ? "^" : "";
            return (root, grow, mark);
        }

        private static IEnumerable<TestCaseData> Stacks(){
            foreach (string plant in Standing) yield return new TestCaseData(plant, false).SetName($"{{m}}({plant}, standing)");
            foreach (string plant in Hanging) yield return new TestCaseData(plant, true).SetName($"{{m}}({plant}, hanging)");
        }

        // ── Stacked plants ───────────────────────────────────────────────────

        [TestCaseSource(nameof(Stacks))]
        public void Growing_GivesEveryLengthItsPieces(string plant, bool hanging){
            // Hanging from y 72 the columns cross the partition border at 64, the standing ones start on the one at 32
            (int3 root, int3 grow, string mark) = Build(plant, hanging, 1);
            for (int length = 1; length <= 10; length++){
                if (length > 1) Assert.IsTrue(Click(plant, root, new int3(0, 0, 1)));
                CollectionAssert.AreEqual(Pieces(plant, length, mark), Column(root, grow, length), $"length {length}");
                Assert.AreEqual(plant == "Kelp" ? "Water" : "", At(root + grow * length));
            }
        }

        [TestCaseSource(nameof(Stacks))]
        public void BreakingAPiece_DropsTheFarSide_AndGivesTheRestATip(string plant, bool hanging){
            for (int at = 0; at < 6; at++){
                (int3 root, int3 grow, string mark) = Build(plant, hanging, 6);
                Break(root + grow * at);
                string empty = plant == "Kelp" ? "Water" : "";
                string[] expected = (at > 0 ? Pieces(plant, at, mark) : new string[0]).Concat(Enumerable.Repeat(empty, 6 - at)).ToArray();
                CollectionAssert.AreEqual(expected, Column(root, grow, 6), $"piece {at} broken");
                if (at > 0) Break(root);
            }
        }

        [TestCaseSource(nameof(Stacks))]
        public void BreakingTheHold_DropsTheWholePlant(string plant, bool hanging){
            (int3 root, int3 grow, string _) = Build(plant, hanging, 5);
            Break(root - grow);
            Assert.AreEqual("", At(root - grow), "the hold");
            CollectionAssert.AreEqual(Enumerable.Repeat(plant == "Kelp" ? "Water" : "", 5).ToArray(), Column(root, grow, 5));
        }

        [Test]
        public void ABlockPutIntoAStack_DropsTheFarSideToo(){
            (int3 root, int3 grow, string mark) = Build("PointedDripstone", false, 6);
            Assert.IsTrue(Click("Stone", root + grow * 2, new int3(1, 0, 0)), "a plant gives way to a block");
            CollectionAssert.AreEqual(Pieces("PointedDripstone", 2, mark).Concat(new[]{ "Stone", "", "", "" }).ToArray(), Column(root, grow, 6));
        }

        [Test]
        public void AHeldButton_AddsNoSecondPiece(){
            (int3 root, int3 grow, string mark) = Build("Icicle", true, 2);
            Assert.IsFalse(Click("Icicle", root, new int3(1, 0, 0), false));
            CollectionAssert.AreEqual(Pieces("Icicle", 2, mark), Column(root, grow, 2));
        }

        [Test]
        public void StandingAndHanging_GrowUntilTheyTouch_AndStayTwo(){
            int3 floor = new(8, Ground + 1, 8);
            Set(floor + Up * 5, "Stone");
            Assert.IsTrue(Click("PointedDripstone", floor + Down, Up));
            Assert.IsTrue(Click("PointedDripstone", floor + Up * 5, Down));
            Assert.IsTrue(Click("PointedDripstone", floor, new int3(1, 0, 0)));
            Assert.IsTrue(Click("PointedDripstone", floor, new int3(1, 0, 0)));
            Assert.IsTrue(Click("PointedDripstone", floor + Up * 4, new int3(1, 0, 0)));
            string[] both = { "PointedDripstoneBase", "PointedDripstoneFrustum", "PointedDripstoneTip", "PointedDripstoneTip^", "PointedDripstoneFrustum^" };
            CollectionAssert.AreEqual(both, Column(floor, Up, 5));
            Assert.IsFalse(Click("PointedDripstone", floor, new int3(1, 0, 0)), "no room for the lower one");
            Assert.IsFalse(Click("PointedDripstone", floor + Up * 4, new int3(1, 0, 0)), "no room for the upper one");
            Break(floor + Up * 2);
            CollectionAssert.AreEqual(new[]{ "PointedDripstoneFrustum", "PointedDripstoneTip", "", "PointedDripstoneTip^", "PointedDripstoneFrustum^" },
                Column(floor, Up, 5), "the upper one keeps its pieces");
        }

        [Test]
        public void Kelp_StaysInTheWater(){
            int3 root = new(8, Ground + 1, 8);
            Assert.IsFalse(Click("Kelp", root + Down, Up), "not in air");
            FillWater(root, 3);
            Assert.IsTrue(Click("Kelp", root + Down, Up));
            Assert.IsTrue(Click("Kelp", root, Up));
            Assert.IsTrue(Click("Kelp", root, Up));
            Assert.IsFalse(Click("Kelp", root, Up), "not above the surface");
            CollectionAssert.AreEqual(new[]{ "Kelp~", "Kelp~", "KelpTop~", "" }, Column(root, Up, 4));
        }

        [Test]
        public void APickedPieceOrAnOldEntry_PlacesThePlant(){
            foreach (string piece in new[]{ "PointedBasalt", "PointedBasaltTip", "PointedBasaltFrustum", "PointedBasaltBase" })
                Assert.AreEqual(Id("PointedBasalt"), _registry.EntryOf(Id(piece)), piece);
            Assert.AreEqual(Id("Kelp"), _registry.EntryOf(_registry.InLiquidOf(Id("KelpTop"))), "a piece in water");
            Assert.AreEqual(Id("Icicle"), _registry.EntryOf(_registry.VariantOf(Id("IcicleTip"), O.UpsideDown)), "a hanging piece");
            Assert.IsTrue(Click("PointedBasaltBase", new int3(8, Ground, 8), Up));
            Assert.AreEqual("PointedBasaltTip", At(new int3(8, Ground + 1, 8)));
        }

        // ── Simple plants ────────────────────────────────────────────────────

        [Test]
        public void TallReeds_GrowOutOfTheWater_AndLeaveItWhenCut(){
            int3 bed = new(8, 72, 8), root = bed + Up;
            Set(bed, "Dirt");
            FillWater(root, 2);
            Assert.IsTrue(Click("ReedsTall", bed, Up));
            Assert.AreEqual("ReedsTallTop~", At(root));
            for (int i = 0; i < 3; i++) Assert.IsTrue(Click("ReedsTall", root, Up), "a click on it adds a piece at the top");
            Assert.IsFalse(Click("ReedsTall", root, Up), "no more than two above the water");
            _edit.Clear();
            Assert.IsFalse(_edit.PlaceAt(Id("ReedsTall"), root + Up * 4), "nor by a command");
            CollectionAssert.AreEqual(new[]{ "ReedsTall~", "ReedsTall~", "ReedsTall", "ReedsTallTop" }, Column(root, Up, 4));
            Break(root + Up * 2);
            CollectionAssert.AreEqual(new[]{ "ReedsTall~", "ReedsTallTop~", "", "" }, Column(root, Up, 4));
            Break(bed);
            CollectionAssert.AreEqual(new[]{ "Water", "Water", "", "" }, Column(root, Up, 4));

            Set(root, null);
            Set(root + Up, null);
            Set(bed, "Dirt");
            Assert.IsTrue(Click("ReedsTall", bed, Up), "on land");
            Assert.IsTrue(Click("ReedsTall", root, Up));
            Assert.IsFalse(Click("ReedsTall", root, Up), "no more than two on land");
            CollectionAssert.AreEqual(new[]{ "ReedsTall", "ReedsTallTop", "" }, Column(root, Up, 3));
        }

        [TestCase("GrassF", "Grass", "Stone")]
        [TestCase("FlowersRed", "Dirt", "BrickRed")]
        [TestCase("DeadBush", "Sand", "Stone")]
        [TestCase("MushroomRed", "LogOak", "BrickRed")]
        [TestCase("Reeds", "Sand", "PlanksOak")]
        [TestCase("Torch", "BrickRed", "StoneSlab")]
        [TestCase("Rock", "Ice", "Leaves")]
        public void AStandingPlant_NeedsItsGround(string plant, string good, string bad){
            int3 ground = new(8, Ground, 8), cell = ground + Up;
            Set(ground, bad);
            Assert.IsFalse(Click(plant, ground, Up), $"{plant} on {bad}");
            Assert.AreEqual("", At(cell));
            Set(ground, good);
            Assert.IsTrue(Click(plant, ground, Up), $"{plant} on {good}");
            Assert.AreEqual(plant, At(cell));
            Break(ground);
            Assert.AreEqual("", At(cell), "gone with its ground");
        }

        [TestCase("GlowWormThreads")]
        public void AHangingPlant_NeedsItsCeiling(string plant){
            int3 ceiling = new(8, 72, 8);
            Assert.IsFalse(Click(plant, new int3(8, Ground, 8), Up), "not on the ground");
            Set(ceiling, "Dirt");
            Assert.IsTrue(Click(plant, ceiling, Down));
            Assert.AreEqual(plant, At(ceiling + Down));
            Break(ceiling);
            Assert.AreEqual("", At(ceiling + Down));
        }

        [Test]
        public void AWaterPlant_LeavesItsWater(){
            int3 cell = new(8, Ground + 1, 8);
            FillWater(cell, 2);
            Assert.IsTrue(Click("SeagrassSmall", cell + Down, Up));
            Assert.AreEqual("SeagrassSmall~", At(cell));
            Break(cell + Down);
            Assert.AreEqual("Water", At(cell));
        }

        // ── Walls, vines, lily pads ──────────────────────────────────────────

        [Test]
        public void AWallPlant_SticksToTheClickedFace_AcrossTheChunkBorder(){
            // The wall is the last column of chunk 0, the plant the first of chunk 1
            int3 wall = new(ChunkWidth - 1, 52, 8);
            foreach (string plant in new[]{ "Vines", "WallMoss", "Lichen", "BracketFungus", "AmethystCluster" })
                foreach (int3 side in new[]{ new int3(1, 0, 0), new int3(0, 0, 1), new int3(0, 0, -1), new int3(-1, 0, 0) }){
                    Set(wall, "Stone");
                    Assert.IsTrue(Click(plant, wall, side), $"{plant} on {side}");
                    ushort id = _manager.GetVoxel(wall + side);
                    Assert.AreEqual(Id(plant), _registry.BaseOf(id));
                    Assert.AreEqual(-side, _registry.Plants.ToHolder(id), $"{plant}: its back is at the clicked face");
                    Break(wall);
                    Assert.AreEqual("", At(wall + side), $"{plant} falls with its wall");
                }
        }

        [Test]
        public void Vines_HangOnAVine_AndFallWithIt(){
            int3 wall = new(8, 72, 8), vine = wall + new int3(1, 0, 0);
            Set(wall, "Stone");
            Assert.IsTrue(Click("Vines", wall, new int3(1, 0, 0)));
            for (int i = 0; i < 9; i++) Assert.IsTrue(Click("Vines", vine, new int3(1, 0, 0)), "a click on a vine adds one below");
            CollectionAssert.AreEqual(Enumerable.Repeat("Vines", 10).ToArray(), Column(vine, Down, 10));
            Break(vine + Down * 4);
            CollectionAssert.AreEqual(Enumerable.Repeat("Vines", 4).Concat(Enumerable.Repeat("", 6)).ToArray(), Column(vine, Down, 10));
            Break(wall);
            CollectionAssert.AreEqual(Enumerable.Repeat("", 4).ToArray(), Column(vine, Down, 4));
        }

        [Test]
        public void Vines_StayWithoutTheirWall_WhileAVineAboveHoldsThem(){
            int3 wall = new(8, 72, 8), side = new(1, 0, 0);
            for (int i = 0; i < 4; i++) Set(wall + Down * i, "Stone");
            for (int i = 0; i < 4; i++) Assert.IsTrue(Click("Vines", wall + Down * i, side));
            string[] all = Enumerable.Repeat("Vines", 4).ToArray();
            Break(wall + Down);
            CollectionAssert.AreEqual(all, Column(wall + side, Down, 4), "a hole in the wall");
            Break(wall + Down * 2);
            Break(wall + Down * 3);
            CollectionAssert.AreEqual(all, Column(wall + side, Down, 4), "only the top one still has its wall");
            Break(wall);
            CollectionAssert.AreEqual(Enumerable.Repeat("", 4).ToArray(), Column(wall + side, Down, 4), "no wall left");
        }

        [Test]
        public void HangingRoots_HangOnRoots_AndFallWithThem(){
            int3 ceiling = new(8, 72, 8), roots = ceiling + Down;
            Set(ceiling, "Dirt");
            Assert.IsTrue(Click("HangingRoots", ceiling, Down));
            Assert.IsTrue(Click("HangingRoots", roots, new int3(1, 0, 0)), "a click on roots adds one below");
            CollectionAssert.AreEqual(new[]{ "HangingRootsBase", "HangingRootsTip", "" }, Column(roots, Down, 3));
            Break(ceiling);
            CollectionAssert.AreEqual(new[]{ "", "" }, Column(roots, Down, 2));
        }

        [Test]
        public void ALilyPad_FloatsOnWaterOnly(){
            int3 surface = new(8, Ground + 3, 8);
            FillWater(surface + Down * 2, 3);
            float3 eye = new(8.5f, Ground + 6.5f, 8.5f);
            _edit.Clear();
            Assert.IsTrue(_edit.TryFindSurface(Id("LilyPad"), eye, new float3(0f, -1f, 0f), 5f, out int3 cell));
            Assert.AreEqual(surface + Up, cell);
            Assert.IsTrue(_edit.PlaceAt(Id("LilyPad"), cell));
            Commit();
            Assert.AreEqual("LilyPad", At(cell));
            _edit.Clear();
            Assert.IsFalse(_edit.PlaceAt(Id("LilyPad"), new int3(20, Ground + 1, 8)), "not on stone");
            Assert.IsFalse(_edit.TryFindSurface(Id("LilyPad"), eye + new float3(12f, 0f, 0f), new float3(0f, -1f, 0f), 20f, out int3 _), "no water");
            Assert.IsTrue(Click("Stone", surface + Down * 3, Up), "a block at the bottom");
            Assert.AreEqual("LilyPad", At(cell), "the surface is still there");
            _edit.Clear();
            Assert.IsTrue(_edit.PlaceAt(0, surface));
            Commit();
            Assert.AreEqual("", At(cell), "gone with the water");
        }

        [Test]
        public void ALilyPad_IsPlacedPastOtherPads_AndIsPickedAndBroken(){
            int3 near = new(8, Ground + 1, 8);
            for (int z = 0; z < 4; z++) Set(near + new int3(0, 0, z), "Water");
            int3 pad = near + Up;
            for (int z = 0; z < 2; z++) Set(pad + new int3(0, 0, z), "LilyPad");
            // Over the first two pads down to the water of the third cell: through the cells of the pads
            float3 eye = new(8.5f, pad.y + 1.6f, 8.1f), aim = new(8.5f, pad.y - 0.1f, 10.4f);
            _edit.Clear();
            Assert.IsTrue(_edit.TryFindSurface(Id("LilyPad"), eye, aim - eye, 5f, out int3 cell));
            Assert.AreEqual(pad + new int3(0, 0, 2), cell);
            // Every aim at open water finds the cell under the crosshair
            for (float z = 10.05f; z < 11.99f; z += 0.1f){
                _edit.Clear();
                aim.z = z;
                Assert.IsTrue(_edit.TryFindSurface(Id("LilyPad"), eye, aim - eye, 5f, out cell), $"aim at z {z}");
                Assert.AreEqual((int)math.floor(z), cell.z, $"aim at z {z}");
            }

            // On a pad there is nothing to place, but the pad is picked and goes
            aim = new float3(8.5f, pad.y - 1f / 16f, 9.5f);
            _edit.Clear();
            Assert.IsFalse(_edit.TryFindSurface(Id("LilyPad"), eye, aim - eye, 5f, out cell), "there is a pad already");
            Assert.IsTrue(VoxelRaycast.Cast(eye, aim - eye, 5f, _manager.GetVoxel, _registry.TargetShapes, out VoxelHit hit));
            Assert.AreEqual(pad + new int3(0, 0, 1), hit.Cell);
            Break(hit.Cell);
            Assert.AreEqual("", At(hit.Cell));
            Assert.AreEqual("LilyPad", At(pad), "its neighbour stays");
        }

        [Test]
        public void APlantWithoutAHold_StaysUntilItsOwnHoldChanges(){
            int3 floating = new(8, 72, 8);
            Set(floating, "GrassF");
            foreach (int3 side in new[]{ new int3(1, 0, 0), new int3(0, 0, -1), Up }){
                Set(floating + side, "Stone");
                Break(floating + side);
                Assert.AreEqual("GrassF", At(floating), $"an edit at {side} leaves it");
            }

            Set(floating + Down, "Dirt");
            Break(floating + Down);
            Assert.AreEqual("", At(floating), "an edit under it takes it");
        }

        /// <summary>What the generator sets where the player cannot: it stays through edits beside it.</summary>
        [TestCase("Reeds", "Water")]
        [TestCase("FlowersRed", "Sand")]
        [TestCase("PinkPetals", "Sand")]
        [TestCase("GrassFSwamp", "Sand")]
        [TestCase("MushroomBrown", "Sand")]
        [TestCase("LilyPad", "Ice")]
        public void GeneratedPlants_OnAnotherGround_StayThroughEditsBesideThem(string plant, string ground){
            int3 bed = new(8, 72, 8);
            for (int x = 0; x < 4; x++){
                Set(bed + new int3(x, -1, 0), "Dirt");
                Set(bed + new int3(x, 0, 0), ground);
                Set(bed + new int3(x, 1, 0), plant);
            }

            Break(bed + new int3(1, 1, 0));
            CollectionAssert.AreEqual(new[]{ plant, "", plant, plant }, Column(bed + Up, new int3(1, 0, 0), 4), "only the one that was hit");
            Assert.IsFalse(Click(plant, bed + new int3(1, 0, 0), Up), "the player cannot put it back");
            Break(bed);
            Assert.AreEqual(plant, At(bed + new int3(2, 1, 0)), "its neighbour's ground");
            Break(bed + new int3(3, 0, 0));
            if (ground != "Water") Assert.AreEqual("", At(bed + new int3(3, 1, 0)), "it goes with its own");
        }

        [Test]
        public void AGeneratedCactusOnGrass_KeepsStanding(){
            int3 grass = new(8, 72, 8), root = grass + Up, side = new(1, 0, 0);
            Set(grass, "Grass");
            for (int i = 0; i < 4; i++) Set(root + Up * i, "Cactus");
            Set(root + Up * 2 + side, "Cactus");
            Set(root + side, "Stone");
            Break(root + side);
            CollectionAssert.AreEqual(Enumerable.Repeat("Cactus", 4).ToArray(), Column(root, Up, 4), "an edit beside it");
            Break(root + Up * 3);
            CollectionAssert.AreEqual(new[]{ "Cactus", "Cactus", "Cactus", "" }, Column(root, Up, 4), "a cut takes only what is above");
            Assert.AreEqual("Cactus", At(root + Up * 2 + side), "the arm");
            Break(root + Up);
            CollectionAssert.AreEqual(new[]{ "Cactus", "", "", "" }, Column(root, Up, 4));
            Assert.AreEqual("", At(root + Up * 2 + side), "the arm above the cut");
            Break(grass);
            Assert.AreEqual("", At(root));
            Set(grass, "Grass");
            Assert.IsFalse(Click("Cactus", grass, Up), "the player needs sand");
        }

        [TestCase("Stone", false)]
        [TestCase("PlanksOak", false)]
        [TestCase("Leaves", false)]
        [TestCase("Dirt", true)]
        [TestCase("Sand", true)]
        public void ACactusGroup_HoldsOnSandAndSoilOnly(string ground, bool holds){
            int3 sand = new(8, 72, 8), root = sand + Up, side = new(1, 0, 0);
            void Build(){
                Set(sand, "Sand");
                Set(sand + side, ground);
                Set(root, "Cactus");
                Set(root + side, "Cactus");
            }

            Build();
            Break(root);
            Assert.AreEqual(holds ? "Cactus" : "", At(root + side), "the one beside it");
            Build();
            Break(sand);
            CollectionAssert.AreEqual(holds ? new[]{ "Cactus", "Cactus" } : new[]{ "", "" }, Column(root, side, 2), "without the sand");

            // An arm over the block hangs on the stem
            Build();
            Set(root + side, null);
            Set(root + Up, "Cactus");
            Set(root + side, ground);
            Set(root + Up + side, "Cactus");
            Break(root);
            Assert.AreEqual(holds ? "Cactus" : "", At(root + Up + side), "the arm");
        }

        /// <summary>
        ///     A cactus group that lost its hold breaks off as a whole; the same cells go as when each one that breaks asks again for
        ///     its neighbours, which is what an edit with a <see cref="PlantEdit.Keep" /> does.
        /// </summary>
        [Test]
        public void ACactusGroup_BreaksAtOnceLikeCellByCell([Values(1, 2, 3)] int seed){
            System.Random random = new(seed);
            int3 low = new(8, 72, 8);
            int fallen = 0, stayed = 0;
            for (int round = 0; round < 20; round++){
                List<int3> cacti = new(), all = new();
                for (int x = 0; x < 4; x++)
                for (int z = 0; z < 2; z++)
                for (int y = 0; y < 8; y++){
                    int3 cell = low + new int3(x, y, z);
                    all.Add(cell);
                    string name = y == 0 ? random.Next(6) switch{ 0 => "Sand", 1 => "Dirt", 2 => "Stone", _ => null } : random.Next(3) < 2 ? "Cactus" : null;
                    Set(cell, name);
                    if (name == "Cactus") cacti.Add(cell);
                }

                foreach (int3 cell in cacti.OrderBy(_ => random.Next()).Take(6)){
                    (int3, ushort)[] Planned(System.Func<int3, ushort, bool> keep){
                        _edit.Keep = keep;
                        _edit.Clear();
                        _edit.Break(cell);
                        return _edit.Writes.OrderBy(w => w.position.x).ThenBy(w => w.position.y).ThenBy(w => w.position.z).ToArray();
                    }

                    (int3, ushort)[] cellByCell = Planned((_, _) => false), atOnce = Planned(null);
                    CollectionAssert.AreEqual(cellByCell, atOnce, $"round {round}, broken at {cell}");
                    if (atOnce.Length > 1) fallen++;
                    else stayed++;
                }

                foreach (int3 cell in all) Set(cell, null);
            }

            Assert.Greater(fallen, 5, "groups that fell");
            Assert.Greater(stayed, 5, "groups that stayed");
        }

        [Test]
        public void AGeneratedVine_StaysOnItsWall_WhenTheOneAboveGoes(){
            int3 wall = new(8, 72, 8), side = new(1, 0, 0);
            for (int i = 0; i < 3; i++) Set(wall + Up * i, "Stone");
            for (int i = 2; i >= 0; i--) Assert.IsTrue(Click("Vines", wall + Up * i, side));
            Break(wall + side + Up * 2);
            CollectionAssert.AreEqual(new[]{ "Vines", "Vines", "" }, Column(wall + side, Up, 3).Select(v => v.TrimEnd('^')).ToArray());
        }

        // ── Bulk edits ───────────────────────────────────────────────────────

        [Test]
        public void ABulkEdit_IsFollowedColumnByColumn(){
            int3 a = new(4, Ground, 4);
            for (int x = 0; x < 3; x++) Set(a + new int3(x, 0, 0), "Grass");
            Assert.IsTrue(Click("GrassF", a, Up));
            Assert.IsTrue(Click("PointedDripstone", a + new int3(1, 0, 0), Up));
            for (int i = 0; i < 4; i++) Assert.IsTrue(Click("PointedDripstone", a + new int3(1, 1, 0), new int3(1, 0, 0)));
            Assert.IsFalse(Click("Vines", a + new int3(2, 0, 0), new int3(0, 0, 1)), "no room for a vine in the ground");
            Assert.IsTrue(Click("FlowersRed", a + new int3(2, 0, 0), Up));

            // The ground of all three goes, four blocks deep; the flower's cell counts as written on purpose
            List<(int3 bottom, int height, ushort id)> runs = new(), before = new();
            for (int x = 0; x < 3; x++) runs.Add((a + new int3(x, -3, 0), 4, 0));
            _manager.WriteColumns(runs, before, out int _);
            _edit.Clear();
            int3 kept = a + new int3(2, 1, 0);
            _edit.Keep = (cell, _) => cell.Equals(kept);
            for (int i = 0; i < before.Count;) i += _edit.Follow(before, i);
            Commit();
            _edit.Keep = null;
            Assert.AreEqual("", At(a + Up), "the grass");
            CollectionAssert.AreEqual(Enumerable.Repeat("", 5).ToArray(), Column(a + new int3(1, 1, 0), Up, 5), "the dripstone");
            Assert.AreEqual("FlowersRed", At(kept));

            // A column filled with one piece gets its pieces, and a wall taken away takes its vines
            int3 b = new(ChunkWidth - 1, Ground + 1, 12);
            runs.Clear();
            before.Clear();
            runs.Add((b, 20, Id("Stone")));
            runs.Add((b + new int3(0, 0, 4), 5, Id("PointedDripstone")));
            _manager.WriteColumns(runs, before, out int _);
            Assert.IsTrue(Click("Vines", b + Up * 18, new int3(1, 0, 0)));
            _edit.Clear();
            for (int i = 0; i < before.Count;) i += _edit.Follow(before, i);
            Commit();
            CollectionAssert.AreEqual(Pieces("PointedDripstone", 5, ""), Column(b + new int3(0, 0, 4), Up, 5));
            runs.Clear();
            before.Clear();
            runs.Add((b, 20, 0));
            _manager.WriteColumns(runs, before, out int _);
            _edit.Clear();
            for (int i = 0; i < before.Count;) i += _edit.Follow(before, i);
            Commit();
            Assert.AreEqual("", At(b + Up * 18 + new int3(1, 0, 0)), "the vine in the next chunk");
        }

        // ── Console ──────────────────────────────────────────────────────────

        private static Vector3Int ToVector(int3 v){
            return new Vector3Int(v.x, v.y, v.z);
        }

        private static int3 ToInt3(Vector3Int v){
            return new int3(v.x, v.y, v.z);
        }

        /// <summary>The console's view of the test's chunks, as <see cref="VoxelWorldCommands" /> is of the running world.</summary>
        private sealed class ConsoleWorld : ICommandWorld, ICommandPlants{
            private readonly PlantEditTests _test;
            private ChunkManager Manager => _test._manager;

            public ConsoleWorld(PlantEditTests test){
                _test = test;
                Voxels = new VoxelNameIndex(test._registry.GetAllEntries().Where(e => e.Key < test._registry.BaseCount).Select(e => (e.Key, e.Value.ToString())).ToArray());
            }

            public VoxelNameIndex Voxels{ get; }
            public int Height => ChunkHeight;

            public bool IsLoaded(Vector3Int position){
                return TryGetVoxel(position, out _);
            }

            public bool SetVoxel(ushort id, Vector3Int position){
                return Manager.SetVoxel(id, ToInt3(position));
            }

            public bool TryGetVoxel(Vector3Int position, out ushort id){
                return Manager.TryGetVoxel(ToInt3(position), out id);
            }

            public int SetVoxels(IReadOnlyList<VoxelWrite> writes){
                return Manager.SetVoxels(writes.Select(w => (ToInt3(w.Position), w.Id)).ToList());
            }

            public bool ReadColumn(Vector3Int bottom, int height, List<VoxelRun> into){
                List<(int3 bottom, int height, ushort id)> runs = new();
                if (!Manager.ReadColumn(ToInt3(bottom), height, runs)) return false;
                into.AddRange(runs.Select(r => new VoxelRun(ToVector(r.bottom), r.height, r.id)));
                return true;
            }

            public int WriteColumns(IReadOnlyList<VoxelRun> runs, List<VoxelRun> changed, out int missed){
                List<(int3 bottom, int height, ushort id)> before = new();
                int set = Manager.WriteColumns(runs.Select(r => (ToInt3(r.Bottom), r.Height, r.Id)).ToList(), before, out missed);
                changed.AddRange(before.Select(r => new VoxelRun(ToVector(r.bottom), r.height, r.id)));
                return set;
            }

            public void RefreshVoxels(Vector3Int min, Vector3Int max){ }

            public bool PlanVoxel(ushort id, Vector3Int cell, List<VoxelWrite> writes, out string error){
                _test._edit.Clear();
                _test._edit.Keep = null;
                error = "no hold";
                if (!_test._edit.PlaceAt(id, ToInt3(cell))) return false;
                writes.AddRange(_test._edit.Writes.Select(w => new VoxelWrite(ToVector(w.position), w.id)));
                return true;
            }

            public int PlanAfter(IReadOnlyList<VoxelRun> before, int first, int count, System.Func<Vector3Int, ushort, bool> keep, List<VoxelWrite> writes){
                _test._edit.Clear();
                Plans++;
                return VoxelWorldCommands.PlanAfter(_test._edit, before, first, count, keep, writes, new List<(int3 bottom, int height, ushort id)>());
            }

            public int Plans;

            public bool SamePlant(ushort a, ushort b){
                return _test._registry.EntryOf(a) == _test._registry.EntryOf(b);
            }
        }

        private static void Run(CommandConsole console, string line){
            Assert.IsTrue(console.Submit(line), console.Lines.Count > 0 ? console.Lines[^1].Text : line);
            for (int i = 0; console.Tick(0); i++) Assert.Less(i, 100_000, "the edit does not end");
        }

        private ushort[] Snapshot(){
            List<ushort> cells = new();
            for (int x = 0; x < 2 * ChunkWidth; x++)
            for (int z = 0; z < 2 * ChunkDepth; z++)
            for (int y = 0; y < 3 * PartitionHeight; y++)
                cells.Add(_manager.GetVoxel(new int3(x, y, z)));
            return cells.ToArray();
        }

        [Test]
        public void SetVoxel_PlacesLikeThePlayer_AndUndoPutsAllBack(){
            CommandConsole console = new(CommandRegistry.CreateWithBuiltins()){ World = new ConsoleWorld(this) };
            int3 root = new(8, Ground + 1, 8);
            Assert.IsFalse(console.Submit($"setvoxel 8 {Ground + 3} 8 std:PointedDripstone"), "in the air");
            Assert.IsFalse(console.Submit($"setvoxel 8 {Ground + 1} 8 std:GrassF"), "on stone");
            for (int i = 0; i < 4; i++) Run(console, $"setvoxel 8 {Ground + 1 + i} 8 std:PointedDripstone");
            CollectionAssert.AreEqual(Pieces("PointedDripstone", 4, ""), Column(root, Up, 4));
            ushort[] before = Snapshot();
            Run(console, $"setvoxel 8 {Ground} 8 std:air");
            CollectionAssert.AreEqual(new[]{ "", "", "", "" }, Column(root, Up, 4));
            Run(console, "undo");
            CollectionAssert.AreEqual(before, Snapshot());
            Run(console, "undo");
            CollectionAssert.AreEqual(Pieces("PointedDripstone", 3, "").Append("").ToArray(), Column(root, Up, 4), "the pieces before the last one");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BoxCommands_CleanUpTheirEdge_AndUndoPutsAllBack(bool staged){
            // A chunk of ground with plants on it, at its wall in the next chunk, and under its top
            CommandConsole console = new(CommandRegistry.CreateWithBuiltins()){ World = new ConsoleWorld(this) };
            int3 wall = new(ChunkWidth - 1, 46, 8), hanging = new(8, 66, 8), standing = new(20, Ground + 1, 20);
            Set(wall, "Stone");
            Assert.IsTrue(Click("Vines", wall, new int3(1, 0, 0)));
            Assert.IsTrue(Click("Vines", wall + new int3(1, 0, 0), new int3(1, 0, 0)));
            Set(hanging + Up, "Stone");
            for (int i = 0; i < 6; i++) Assert.IsTrue(Click("Icicle", i == 0 ? hanging + Up : hanging, Down));
            for (int i = 0; i < 4; i++) Assert.IsTrue(Click("PointedBasalt", i == 0 ? standing + Down : standing, Up));
            ushort[] before = Snapshot();

            // Up to y 62: the last two icicle cells (61, 62) go, the first four stay
            string box = staged ? "0 26 0 31 62 31" : "0 30 0 31 62 9";
            Run(console, $"fill {box} std:air");
            Assert.IsNull(console.RunningEdit);
            CollectionAssert.AreEqual(Pieces("Icicle", 4, "^").Concat(new[]{ "", "" }).ToArray(), Column(hanging, Down, 6), "the hanging column gets a new tip");
            CollectionAssert.AreEqual(new[]{ "", "" }, Column(wall + new int3(1, 0, 0), Down, 2), "the vines in the next chunk");
            CollectionAssert.AreEqual(staged ? new[]{ "", "", "", "" } : Pieces("PointedBasalt", 4, ""), Column(standing, Up, 4));
            Run(console, "undo");
            CollectionAssert.AreEqual(before, Snapshot());

            // The ground of the standing column turns to ash, which holds it, then to leaves, which do not
            Run(console, $"replace 0 0 0 31 {Ground} 31 std:Stone std:Ash");
            CollectionAssert.AreEqual(Pieces("PointedBasalt", 4, ""), Column(standing, Up, 4));
            Run(console, $"replace 0 0 0 31 {Ground} 31 std:Ash std:Leaves");
            CollectionAssert.AreEqual(new[]{ "", "", "", "" }, Column(standing, Up, 4));
            Run(console, "undo");
            Run(console, "undo");
            CollectionAssert.AreEqual(before, Snapshot());

            // What the command writes stays, a filled column gets its pieces
            Run(console, "fill 2 56 2 2 60 2 std:PointedDripstone");
            CollectionAssert.AreEqual(Pieces("PointedDripstone", 5, ""), Column(new int3(2, 56, 2), Up, 5));
            Run(console, "undo");
            CollectionAssert.AreEqual(before, Snapshot());
        }

        [TestCase("PointedDripstone", "Stone")]
        [TestCase("Icicle", "Stone")]
        [TestCase("ReedsTall", "Dirt")]
        public void AFilledBoxOfColumns_KeepsThemAll(string plant, string ground){
            // In the air, so only the command itself keeps them, and beside each other
            ConsoleWorld world = new(this);
            CommandConsole console = new(CommandRegistry.CreateWithBuiltins()){ World = world };
            ushort[] before = Snapshot();
            string[] pieces = plant == "ReedsTall" ? new[]{ "ReedsTall", "ReedsTall", "ReedsTall", "ReedsTallTop" } : Pieces(plant, 4, "");
            Run(console, $"fill 4 70 4 6 73 6 std:{plant}");
            Assert.AreEqual(1, world.Plans, "one plan and one write for the whole box");
            for (int x = 4; x <= 6; x++)
            for (int z = 4; z <= 6; z++)
                CollectionAssert.AreEqual(pieces, Column(new int3(x, 70, z), Up, 4), $"{x} {z}");
            Run(console, "undo");
            CollectionAssert.AreEqual(before, Snapshot());

            Run(console, $"fill 4 70 4 6 73 6 std:{ground}");
            Run(console, $"replace 4 70 4 6 73 6 std:{ground} std:{plant}");
            for (int x = 4; x <= 6; x++)
            for (int z = 4; z <= 6; z++)
                CollectionAssert.AreEqual(pieces, Column(new int3(x, 70, z), Up, 4), $"replaced, {x} {z}");
            Run(console, "undo");
            Run(console, "undo");
            CollectionAssert.AreEqual(before, Snapshot());
        }

        [Test]
        public void AWideEditRunAtOnce_FollowsItsPlantsOverTheNextFrames(){
            CommandConsole console = new(CommandRegistry.CreateWithBuiltins()){ World = new ConsoleWorld(this) };
            for (int x = 0; x < ChunkWidth; x += 2) Set(new int3(x, Ground, 30), "Grass");
            for (int x = 0; x < ChunkWidth; x += 2) Assert.IsTrue(Click("GrassF", new int3(x, Ground, 30), Up));
            ushort[] before = Snapshot();
            string fill = $"fill 0 {Ground} 0 31 {Ground} 31 std:Gravel";

            Assert.IsTrue(console.Submit(fill));
            StringAssert.StartsWith("Filled 1024 blocks", console.Lines[^1].Text, "the edit itself is done and printed");
            Assert.IsNotNull(console.RunningEdit, "the plants are still to come");
            int lines = console.Lines.Count;
            while (console.Tick(0)){ }
            for (int x = 0; x < ChunkWidth; x += 2) Assert.AreEqual("", At(new int3(x, Ground + 1, 30)));
            Assert.AreEqual(lines, console.Lines.Count, "no second result line");
            Run(console, "undo");
            CollectionAssert.AreEqual(before, Snapshot());

            // The next command finishes the plants first
            Assert.IsTrue(console.Submit(fill + "; undo"), console.Lines[^1].Text);
            while (console.Tick(0)){ }
            CollectionAssert.AreEqual(before, Snapshot());
        }

        // ── The shipped voxels ───────────────────────────────────────────────

        [Test]
        [Category(TestTiers.Smoke)]
        public void ShippedPlants_SayWhatHoldsThem(){
            VoxelPlantTable plants = _registry.Plants;
            for (ushort id = 1; id < _registry.BaseCount; id++){
                Assert.IsTrue(_registry.TryGet(id, out Voxel voxel));
                // The two blocks that need a hold as well
                bool plant = voxel.meshLayer == MeshLayer.Foliage || voxel.name is "Cactus" or "MossCarpet";
                Assert.AreEqual(plant, plants.SupportOf(id) != VoxelSupport.None,
                    $"{voxel.name}: every voxel of the foliage layer belongs to a plant of its package (VoxelDataPackage.plants), a block to none");
                if (!plant) continue;
                Assert.AreEqual(VoxelHolder.None, plants.HolderOf(id), $"{voxel.name} holds nothing itself");
                if (plants.SupportOf(id) == VoxelSupport.Liquid) Assert.AreNotEqual(0, plants.FloatsOn(id), voxel.name);
                else Assert.AreNotEqual(VoxelHolder.None, plants.HoldsOn(id), $"{voxel.name}: VoxelPlant.holdsOn");
            }

            string[] entries = Enumerable.Range(1, _registry.BaseCount - 1).Where(i => _registry.Plants.IsStacked((ushort)i))
                .Select(i => _registry.EntryOf((ushort)i)).Distinct().Select(i => _registry.TryGet(i, out Voxel v) ? v.name : "").ToArray();
            CollectionAssert.IsSupersetOf(entries, new[]{ "HangingMoss", "HangingRoots", "Icicle", "Kelp", "PointedBasalt", "PointedDripstone" });
        }

        [Test]
        public void HolderKinds_OfTheShippedBlocks(){
            foreach ((string name, VoxelHolder kind) in new[]{
                         ("Grass", VoxelHolder.Soil), ("Sand", VoxelHolder.Sand), ("Stone", VoxelHolder.Rock), ("Ice", VoxelHolder.Rock),
                         ("CoralBlockBlue", VoxelHolder.Rock), ("Ash", VoxelHolder.Rock), ("LogOak", VoxelHolder.Wood), ("Leaves", VoxelHolder.Leaves),
                         ("Glass", VoxelHolder.Built), ("BrickRed", VoxelHolder.Built), ("StoneSlab", VoxelHolder.None), ("SinterStairs", VoxelHolder.None),
                         ("SnowLayer", VoxelHolder.None), ("Water", VoxelHolder.None), ("LilyPad", VoxelHolder.None)
                     })
                Assert.AreEqual(kind, _registry.Plants.HolderOf(Id(name)), name);
        }

        /// <summary>
        ///     The plants of generated chunks that the rules would not let stand where they are, by plant and by the block at
        ///     their hold. Chunks of every fixture class, of the volcano, vent, highlight and sea cave fixtures, and a wide
        ///     grid of the shipped world. Only plants known to stand on another ground at a biome's border may be
        ///     among them: any other means that the asset of the plant and the generator disagree.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void GeneratedPlants_WithoutAHold_Report(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>("Assets/EngineSettings/WorldGenSettings.asset");
            WorldGenConfig cfg = shipped.ToConfig((int)DensityFixture.Seed, _registry); // as the game builds it
            SortedDictionary<string, int> loose = new(), all = new();
            SortedDictionary<string, string> examples = new();
            try{
                // The scheduler adds the surface rules and the plant ground
                using SurfaceRuleCompileResult rules = SurfaceRuleCompiler.CompileShipped(BiomeLayout.FromBiomeSet(shipped.Biomes), cfg.Layout.Defs.ToArray(), graph,
                    name => _registry.TryGetId(name, out ushort id) ? id : -1, Allocator.Persistent);
                Assert.IsTrue(rules.Succeeded, rules.ErrorText());
                cfg.SurfaceRules.Dispose();
                cfg.SurfaceRules = rules.TakeRules();
                if (cfg.PlantGround.IsCreated) cfg.PlantGround.Dispose();
                cfg.PlantGround = PlantGroundTable.Create(_registry.GetAllEntries().Max(e => e.Key) + 1, id => _registry.TryGet((ushort)id, out Voxel v) ? v : null,
                    Allocator.Persistent);
                List<int2> chunks = DensityFixture.AllChunks().Select(c => c.Chunk).Concat(DensityFixture.Highlights).Concat(DensityFixture.Geodes)
                    .Concat(DensityFixture.VolcanoChunks(graph, cfg).Select(c => c.Chunk)).Concat(DensityFixture.IslandChunks(graph, cfg).Select(c => c.Chunk))
                    .Concat(DensityFixture.VentChunks(graph, cfg).Select(c => c.Chunk)).ToList();
                for (int x = -480; x <= 480; x += 40)
                for (int z = -480; z <= 480; z += 40)
                    chunks.Add(new int2(x, z));
                foreach (int2 chunk in chunks){
                    using DensityProbeResult p = DensityProbe.RunFlora(graph, cfg, chunk * ChunkWidth);
                    bool Read(int3 cell, out ushort id){
                        id = 0;
                        if (math.any(cell < 0) || math.any(cell >= new int3(ChunkWidth, ChunkHeight, ChunkDepth))) return false;
                        id = p.Voxels[(cell.x * ChunkWidth + cell.z) * ChunkHeight + cell.y];
                        return true;
                    }

                    PlantEdit edit = new(_registry, Read);
                    for (int x = 0; x < ChunkWidth; x++)
                    for (int z = 0; z < ChunkDepth; z++)
                    for (int y = 1; y < ChunkHeight; y++){
                        int3 cell = new(x, y, z);
                        Read(cell, out ushort id);
                        if (_registry.Plants.SupportOf(id) == VoxelSupport.None) continue;
                        _registry.TryGet(id, out Voxel plant);
                        all[plant.name] = all.GetValueOrDefault(plant.name) + 1;
                        if (edit.IsHeld(id, cell)) continue;
                        Read(cell + _registry.Plants.ToHolder(id), out ushort at);
                        string key = $"{plant.name} at {(_registry.TryGet(at, out Voxel holder) ? holder.name : "air")}";
                        loose[key] = loose.GetValueOrDefault(key) + 1;
                        if (loose[key] > 3) continue;
                        IEnumerable<string> around = Enumerable.Range(-3, 9).Select(i => Read(cell + new int3(0, i, 0), out ushort near) && _registry.TryGet(near, out Voxel v) && near != 0 ? v.name : "-");
                        examples[key] = examples.GetValueOrDefault(key) + $"\n    {new int3(chunk.x, 0, chunk.y) * ChunkWidth + cell}, from 3 below to 5 above: {string.Join(" ", around)}";
                    }
                }
            }
            finally{
                cfg.Dispose();
            }

            TestContext.WriteLine("Plants: " + string.Join(", ", all.Select(e => $"{e.Key} {e.Value}")));
            TestContext.WriteLine("Not held:\n" + string.Join("\n", loose.Select(e => $"{e.Key}: {e.Value}{examples.GetValueOrDefault(e.Key)}")));
            string[] known ={ "Cactus at Grass", "LilyPad at Ice" };
            CollectionAssert.IsEmpty(loose.Keys.Except(known), "plants the generator sets where nothing holds them");
        }
    }
}
