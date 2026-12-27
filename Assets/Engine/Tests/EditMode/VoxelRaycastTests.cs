using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The player's voxel ray (<see cref="VoxelRaycast" />) on a hand-made grid: full blocks, a snow layer, a plant
    ///     without collision and a liquid, a two-block-tall plant, a stair of two boxes and shifted plants, with the
    ///     reach and the start inside a box.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class VoxelRaycastTests{
        private const ushort Stone = 1, Layer = 2, Plant = 3, Water = 4, Shifted = 5, Tall = 6, Stair = 7, Wide = 8,
            SunkWide = 9, Pad = 10, Footed = 11;
        private const float Reach = 5f;

        // The stair's boxes: the lower half, and the upper quarter at its back (-z), as Stairs.json
        private static readonly float3[] StairBoxes = {
            float3.zero, new(1f, 0.5f, 1f),
            new(0f, 0.5f, 0f), new(1f, 1f, 0.5f)
        };

        private static readonly VoxelTargetShapes Shapes = new(new[]{
            default,
            new VoxelTarget(float3.zero, new float3(1f), VoxelRandomOffset.None, true),
            new VoxelTarget(float3.zero, new float3(1f, 0.25f, 1f), VoxelRandomOffset.None, true),
            new VoxelTarget(new float3(0.25f, 0f, 0.25f), new float3(0.75f, 0.5f, 0.75f), VoxelRandomOffset.None,
                false),
            default, // water: not targeted
            new VoxelTarget(new float3(0.25f, 0f, 0.25f), new float3(0.75f, 0.5f, 0.75f),
                VoxelRandomOffset.SidewaysAndDown, false),
            new VoxelTarget(float3.zero, new float3(1f, 2f, 1f), VoxelRandomOffset.None, false),
            new VoxelTarget(float3.zero, new float3(1f), VoxelRandomOffset.None, true, 0, 2),
            new VoxelTarget(float3.zero, new float3(1f), VoxelRandomOffset.Sideways, false),
            new VoxelTarget(float3.zero, new float3(1f, 0.5f, 1f), VoxelRandomOffset.SidewaysAndDown, false),
            new VoxelTarget(new float3(0f, -1f / 16f, 0f), new float3(1f, -1f / 16f, 1f), VoxelRandomOffset.None, true),
            new VoxelTarget(new float3(0f, -1.4f / 16f, 0f), new float3(1f, 5f / 16f, 1f), VoxelRandomOffset.Sideways, false)
        }, StairBoxes);

        private Dictionary<int3, ushort> _world;

        [SetUp]
        public void SetUp(){
            _world = new Dictionary<int3, ushort>();
        }

        private bool Cast(float3 origin, float3 direction, out VoxelHit hit){
            return VoxelRaycast.Cast(origin, direction, Reach, p => _world.TryGetValue(p, out ushort id) ? id : (ushort)0,
                Shapes, out hit);
        }

        [Test]
        public void FullBlock_IsHitOnTheFaceTheRayEnters(){
            _world[new int3(3, 0, 0)] = Stone;
            Assert.IsTrue(Cast(new float3(0.5f, 0.5f, 0.5f), new float3(1, 0, 0), out VoxelHit hit));
            Assert.AreEqual(new int3(3, 0, 0), hit.Cell);
            Assert.AreEqual(Stone, hit.Id);
            Assert.AreEqual(new int3(-1, 0, 0), hit.Normal);
            Assert.AreEqual(2.5f, hit.Distance, 1e-5f);
            Assert.AreEqual(new float3(3f, 0f, 0f), hit.BoxMin);
            Assert.AreEqual(new float3(4f, 1f, 1f), hit.BoxMax);
        }

        [Test]
        public void SnowLayer_IsHitAtItsHeight_AndMissedAbove(){
            _world[new int3(2, 0, 0)] = Layer;
            _world[new int3(4, 0, 0)] = Stone;
            // Low ray: the layer's side
            Assert.IsTrue(Cast(new float3(0.5f, 0.1f, 0.5f), new float3(1, 0, 0), out VoxelHit low));
            Assert.AreEqual(new int3(2, 0, 0), low.Cell);
            // Above the layer the ray goes on to the block behind it
            Assert.IsTrue(Cast(new float3(0.5f, 0.5f, 0.5f), new float3(1, 0, 0), out VoxelHit high));
            Assert.AreEqual(new int3(4, 0, 0), high.Cell);
            // From above: the layer's top, a quarter block up
            Assert.IsTrue(Cast(new float3(2.5f, 3f, 0.5f), new float3(0, -1, 0), out VoxelHit top));
            Assert.AreEqual(new int3(0, 1, 0), top.Normal);
            Assert.AreEqual(0.25f, top.Point.y, 1e-5f);
        }

        [Test]
        public void PlantWithoutCollision_IsTargeted_AndLiquidIsNot(){
            _world[new int3(1, 0, 0)] = Water;
            _world[new int3(2, 0, 0)] = Plant;
            _world[new int3(3, 0, 0)] = Stone;
            Assert.IsTrue(Cast(new float3(0.5f, 0.25f, 0.5f), new float3(1, 0, 0), out VoxelHit hit));
            Assert.AreEqual(Plant, hit.Id);
            Assert.AreEqual(2.25f, hit.Point.x, 1e-5f);
            // Beside the plant's box the ray passes its cell
            Assert.IsTrue(Cast(new float3(0.5f, 0.25f, 0.1f), new float3(1, 0, 0), out VoxelHit beside));
            Assert.AreEqual(Stone, beside.Id);
        }

        [Test]
        public void BoxTheRayStartsIn_IsNotHit(){
            _world[new int3(0, 0, 0)] = Plant;
            _world[new int3(0, 0, 3)] = Stone;
            Assert.IsTrue(Cast(new float3(0.5f, 0.25f, 0.5f), new float3(0, 0, 1), out VoxelHit hit));
            Assert.AreEqual(Stone, hit.Id);
        }

        [Test]
        public void BeyondReach_NothingIsHit(){
            _world[new int3(6, 0, 0)] = Stone;
            Assert.IsFalse(Cast(new float3(0.5f, 0.5f, 0.5f), new float3(1, 0, 0), out _));
            _world[new int3(5, 0, 0)] = Stone;
            Assert.IsTrue(Cast(new float3(0.5f, 0.5f, 0.5f), new float3(1, 0, 0), out VoxelHit hit));
            Assert.AreEqual(4.5f, hit.Distance, 1e-5f);
        }

        [Test]
        public void TinyDirectionComponent_DoesNotStepSideways(){
            _world[new int3(0, 0, 3)] = Stone;
            Assert.IsTrue(Cast(new float3(0.5f, 0.5f, 0.5f), new float3(-1e-10f, 0f, 1f), out VoxelHit hit));
            Assert.AreEqual(new int3(0, 0, 3), hit.Cell);
        }

        [Test]
        public void ShiftedPlant_IsHitWhereItIsDrawn(){
            int3 cell = new(7, 0, -3);
            _world[cell] = Shifted;
            float3 shift = VoxelRaycast.PlantOffset(cell.x, cell.z, VoxelRandomOffset.SidewaysAndDown);
            float3 centre = (float3)cell + new float3(0.5f, 0.25f, 0.5f) + shift;
            Assert.IsTrue(Cast(centre + new float3(0, 3f, 0), new float3(0, -1, 0), out VoxelHit hit));
            Assert.AreEqual(cell, hit.Cell);
            // The part sunk below the cell's floor is cut off
            Assert.AreEqual((float3)cell + new float3(0.25f + shift.x, 0f, 0.25f + shift.z), hit.BoxMin);
            Assert.AreEqual((float3)cell + shift, hit.Origin);
        }

        [Test]
        public void SunkPlant_LeaningOverACliff_LeavesTheFaceBelowItToTheBlock(){
            // A column whose plant leans towards -x and sinks: it hangs over the cliff edge at the cell's -x side
            int3 cell = default;
            float3 shift = float3.zero;
            for (int z = 0; z < 256 && (shift.x > -0.1f || shift.y > -0.1f); z++){
                cell = new int3(0, 1, z);
                shift = VoxelRaycast.PlantOffset(cell.x, cell.z, VoxelRandomOffset.SidewaysAndDown);
            }

            Assert.Less(shift.x, -0.1f, "a column leaning towards -x");
            Assert.Less(shift.y, -0.1f, "a column sunk into the ground");
            int3 ground = cell - new int3(0, 1, 0);
            _world[ground] = Stone;
            _world[cell] = SunkWide;
            // Along +x at the top of the cliff face, below the grass's floor: the block's face, not the grass
            float z0 = cell.z + 0.5f;
            Assert.IsTrue(Cast(new float3(-2f, cell.y + shift.y * 0.5f, z0), new float3(1, 0, 0), out VoxelHit face));
            Assert.AreEqual(ground, face.Cell);
            Assert.AreEqual(new int3(-1, 0, 0), face.Normal);
            Assert.AreEqual(0f, face.Point.x, 1e-5f);
            // Just above the floor the grass still leans out over the edge
            Assert.IsTrue(Cast(new float3(-2f, cell.y + 0.1f, z0), new float3(1, 0, 0), out VoxelHit grass));
            Assert.AreEqual(cell, grass.Cell);
            Assert.AreEqual(shift.x, grass.Point.x, 1e-5f);
            Assert.AreEqual((float)cell.y, grass.BoxMin.y, 1e-6f, "the whole box starts at the floor too");
        }

        /// <summary>
        ///     Loose stones reach a little under their cell's floor, so a tipped one shows no gap: that part is cut off for the
        ///     ray and the outline, also where the stone hangs over a cliff edge.
        /// </summary>
        [Test]
        public void StoneWithItsFootInTheGround_IsCutAtTheFloor(){
            int3 cell = default;
            float3 shift = float3.zero;
            for (int z = 0; z < 256 && shift.x > -0.1f; z++){
                cell = new int3(0, 1, z);
                shift = VoxelRaycast.PlantOffset(cell.x, cell.z, VoxelRandomOffset.Sideways);
            }

            Assert.Less(shift.x, -0.1f, "a column leaning towards -x");
            int3 ground = cell - new int3(0, 1, 0);
            _world[ground] = Stone;
            _world[cell] = Footed;
            float z0 = cell.z + 0.5f;
            Assert.IsTrue(Cast(new float3(-2f, cell.y - 0.7f / 16f, z0), new float3(1, 0, 0), out VoxelHit face));
            Assert.AreEqual(ground, face.Cell, "the top of the cliff face belongs to the block");
            Assert.IsTrue(Cast(new float3(-2f, cell.y + 1f / 16f, z0), new float3(1, 0, 0), out VoxelHit stone));
            Assert.AreEqual(cell, stone.Cell);
            Assert.AreEqual(shift.x, stone.Point.x, 1e-5f);
            Assert.AreEqual((float)cell.y, stone.BoxMin.y, 1e-6f, "the outline starts at the floor");
            Assert.AreEqual(cell.y + 5f / 16f, stone.BoxMax.y, 1e-6f);
        }

        [Test]
        public void FlatPlantBelowItsCell_IsHitWhereItLies(){
            // A lily pad: a plane a texel below its cell's floor, over the water
            int3 cell = new(2, 1, 0);
            _world[cell] = Pad;
            _world[cell - new int3(0, 1, 0)] = Water;
            Assert.IsTrue(Cast(new float3(2.5f, 3f, 0.5f), new float3(0, -1, 0), out VoxelHit above));
            Assert.AreEqual(cell, above.Cell);
            Assert.AreEqual(new int3(0, 1, 0), above.Normal);
            Assert.AreEqual(1f - 1f / 16f, above.Point.y, 1e-5f);
            Assert.AreEqual(1f - 1f / 16f, above.BoxMin.y, 1e-6f, "its frame lies there too");
            Assert.IsTrue(Cast(new float3(0.3f, 2.2f, 0.4f), new float3(2.3f, -1.2625f, 0.13f), out VoxelHit slanted));
            Assert.AreEqual(cell, slanted.Cell, "a slanted view");
            Assert.IsTrue(Cast(new float3(2.5f, 0f, 0.5f), new float3(0, 1, 0), out VoxelHit below));
            Assert.AreEqual(cell, below.Cell, "from under the water");
        }

        [Test]
        public void TallPlant_IsHitInItsUpperHalf_ThroughTheCellAbove(){
            _world[new int3(3, 0, 0)] = Tall;
            // The ray never enters the plant's own cell, only the air cell above it
            Assert.IsTrue(Cast(new float3(0.5f, 1.5f, 0.5f), new float3(1, 0, 0), out VoxelHit hit));
            Assert.AreEqual(new int3(3, 0, 0), hit.Cell);
            Assert.AreEqual(Tall, hit.Id);
            Assert.AreEqual(2.5f, hit.Distance, 1e-5f);
            Assert.AreEqual(new int3(-1, 0, 0), hit.Normal);
            Assert.AreEqual(new float3(4f, 2f, 1f), hit.BoxMax);
            // From above it is hit at its top, two blocks up
            Assert.IsTrue(Cast(new float3(3.5f, 4f, 0.5f), new float3(0, -1, 0), out VoxelHit top));
            Assert.AreEqual(new int3(3, 0, 0), top.Cell);
            Assert.AreEqual(2f, top.Point.y, 1e-5f);
        }

        [Test]
        public void TallPlant_BehindAnotherBlock_IsNotHitFirst(){
            _world[new int3(2, 1, 0)] = Stone;
            _world[new int3(3, 0, 0)] = Tall;
            Assert.IsTrue(Cast(new float3(0.5f, 1.5f, 0.5f), new float3(1, 0, 0), out VoxelHit hit));
            Assert.AreEqual(Stone, hit.Id);
        }

        [Test]
        public void Stair_IsHitAtItsBoxes_AndItsEmptyCornerLetsTheRayThrough(){
            int3 stair = new(0, 0, 2);
            _world[stair] = Stair;
            // From the front at the upper height: the upper quarter's front, half a block in
            Assert.IsTrue(Cast(new float3(0.5f, 0.75f, 5.5f), new float3(0, 0, -1), out VoxelHit front));
            Assert.AreEqual(stair, front.Cell);
            Assert.AreEqual(2.5f, front.Point.z, 1e-5f);
            Assert.AreEqual(new int3(0, 0, 1), front.Normal);
            // From above over the step: the step's top at half height
            Assert.IsTrue(Cast(new float3(0.5f, 3f, 2.75f), new float3(0, -1, 0), out VoxelHit step));
            Assert.AreEqual(stair, step.Cell);
            Assert.AreEqual(0.5f, step.Point.y, 1e-5f);
            Assert.AreEqual(new int3(0, 1, 0), step.Normal);
            // Across the empty corner the ray goes on to the block behind
            _world[new int3(3, 0, 2)] = Stone;
            Assert.IsTrue(Cast(new float3(-1.5f, 0.75f, 2.75f), new float3(1, 0, 0), out VoxelHit through));
            Assert.AreEqual(Stone, through.Id);
            // The outline draws both boxes from the voxel's corner
            Assert.AreEqual((float3)stair, front.Origin);
            Assert.AreEqual(2, Shapes.BoxCount(Stair));
            Shapes.GetBox(Stair, 1, out float3 min, out float3 max);
            Assert.AreEqual(new float3(0f, 0.5f, 0f), min);
            Assert.AreEqual(new float3(1f, 1f, 0.5f), max);
        }

        [Test]
        public void Stair_TheRayStartsInOnePart_PassesTheWholeStair(){
            int3 stair = new(0, 0, 0);
            _world[stair] = Stair;
            _world[new int3(0, 3, 0)] = Stone;
            // From inside the lower half straight up through the upper quarter: the stair is passed, as a one-box
            // voxel the ray starts in is
            Assert.IsTrue(Cast(new float3(0.5f, 0.25f, 0.25f), new float3(0, 1, 0), out VoxelHit up));
            Assert.AreEqual(Stone, up.Id);
            // From the empty corner (outside both parts) the upper quarter's riser is hit
            Assert.IsTrue(Cast(new float3(0.5f, 0.75f, 0.9f), new float3(0, 0, -1), out VoxelHit riser));
            Assert.AreEqual(stair, riser.Cell);
            Assert.AreEqual(new int3(0, 0, 1), riser.Normal);
        }

        [Test]
        public void ShiftedPlant_LeaningIntoTheNextColumn_IsHitThere(){
            // A column whose plant leans towards +x
            int3 cell = new(0, 0, 0);
            float3 shift = float3.zero;
            for (int x = 0; x < 64 && shift.x < 0.1f; x++){
                cell = new int3(x, 0, 0);
                shift = VoxelRaycast.PlantOffset(x, 0, VoxelRandomOffset.Sideways);
            }

            Assert.Greater(shift.x, 0.1f, "a column leaning towards +x");
            _world[cell] = Wide;
            // Along z through the part that leans into the next column: the plant's own cell is never walked
            float x0 = cell.x + 1f + shift.x * 0.5f;
            Assert.IsTrue(Cast(new float3(x0, 0.5f, cell.z - 2.5f), new float3(0, 0, 1), out VoxelHit hit));
            Assert.AreEqual(cell, hit.Cell);
            Assert.AreEqual((float3)cell + shift, hit.Origin);
        }

        [Test]
        public void Shapes_KnowHowFarAShapeReachesOutOfItsCell(){
            Assert.AreEqual(2f, Shapes.ReachMax.y, 1e-6f, "the tall plant");
            Assert.AreEqual(1f + VoxelRenderConstants.PlantOffsetMax, Shapes.ReachMax.x, 1e-6f, "the wide plant shifted sideways");
            Assert.AreEqual(-VoxelRenderConstants.PlantOffsetMax, Shapes.ReachMin.x, 1e-6f, "the wide plant shifted sideways");
            Assert.AreEqual(-VoxelRenderConstants.PlantOffsetDownMax, Shapes.ReachMin.y, 1e-6f, "the plant shifted down");
            Assert.AreEqual(0, Shapes.BoxCount(Water));
            Assert.AreEqual(1, Shapes.BoxCount(Plant));
            Assert.IsFalse(Shapes.TargetOf(1000).Targetable);
            Assert.AreEqual(float3.zero, VoxelTargetShapes.Empty.ReachMin);
            Assert.AreEqual(new float3(1f), VoxelTargetShapes.Empty.ReachMax);
        }

        [Test]
        public void KeepsElementBoxes_OnlyForARealShape(){
            (float3, float3) lower = (float3.zero, new float3(1f, 0.5f, 1f)), upper = (new float3(0f, 0.5f, 0f), new float3(1f, 1f, 0.5f));
            Assert.IsTrue(VoxelTargetShapes.KeepsElementBoxes(new[]{ lower, upper }, false), "stairs");
            Assert.IsFalse(VoxelTargetShapes.KeepsElementBoxes(new[]{ lower, upper }, true), "random rotation");
            Assert.IsFalse(VoxelTargetShapes.KeepsElementBoxes(new[]{ lower }, false), "one box");
            Assert.IsFalse(VoxelTargetShapes.KeepsElementBoxes(null, false), "no boxes");
            (float3, float3) plane = (new float3(0f, 0f, 0.5f), new float3(1f, 1f, 0.5f));
            Assert.IsFalse(VoxelTargetShapes.KeepsElementBoxes(new[]{ lower, plane }, false), "a plane");
            (float3, float3) cross = (float3.zero, new float3(1f, 2f, 1f));
            Assert.IsFalse(VoxelTargetShapes.KeepsElementBoxes(new[]{ cross, cross }, false), "crossed planes overlap");
            // Sea pickles: three small boxes far apart fill a fifth of the box around them
            (float3, float3)[] pickles = {
                (new float3(2f, 0f, 8f) / 16f, new float3(5f, 5f, 11f) / 16f),
                (new float3(6f, 0f, 3f) / 16f, new float3(9f, 7f, 6f) / 16f),
                (new float3(11f, 0f, 9f) / 16f, new float3(14f, 4f, 12f) / 16f)
            };
            Assert.IsFalse(VoxelTargetShapes.KeepsElementBoxes(pickles, false), "small parts far apart");
            List<(float3, float3)> slices = new();
            for (int i = 0; i < VoxelTargetShapes.MaxBoxes + 1; i++)
                slices.Add((new float3(i * 0.1f, 0f, 0f), new float3((i + 1) * 0.1f, 1f, 1f)));
            Assert.IsFalse(VoxelTargetShapes.KeepsElementBoxes(slices, false), "too many boxes");
            slices.RemoveAt(slices.Count - 1);
            Assert.IsTrue(VoxelTargetShapes.KeepsElementBoxes(slices, false), "eight boxes side by side");
        }

        /// <summary>
        ///     The ray's cost in a grass field (stone ground, half the columns shifted grass, a tenth tall grass) for
        ///     10 000 rays from eye height: with the field's shapes against the same boxes reaching no neighbour (one
        ///     lookup per walked cell, as the ray before DEC-881). Prints the voxel lookups and microseconds per ray.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public void RayCost_Report(){
            const int size = 48, rays = 10000;
            System.Random random = new(1337);
            for (int x = 0; x < size; x++)
            for (int z = 0; z < size; z++){
                _world[new int3(x, 0, z)] = Stone;
                double roll = random.NextDouble();
                if (roll < 0.1) _world[new int3(x, 1, z)] = Tall;
                else if (roll < 0.6) _world[new int3(x, 1, z)] = Wide;
            }

            // The same boxes without the tall plant's upper half and without offsets: every shape stays in its cell
            VoxelTargetShapes oneCell = new(new[]{
                default,
                new VoxelTarget(float3.zero, new float3(1f), VoxelRandomOffset.None, true),
                default, default, default, default,
                new VoxelTarget(float3.zero, new float3(1f), VoxelRandomOffset.None, false),
                default,
                new VoxelTarget(float3.zero, new float3(1f), VoxelRandomOffset.None, false)
            }, null);

            float3[] origins = new float3[rays], directions = new float3[rays];
            for (int i = 0; i < rays; i++){
                origins[i] = new float3(8f + (float)random.NextDouble() * 32f, 2.62f, 8f + (float)random.NextDouble() * 32f);
                float yaw = (float)random.NextDouble() * 2f * math.PI, pitch = math.radians(-60f + (float)random.NextDouble() * 70f);
                directions[i] = new float3(math.cos(pitch) * math.sin(yaw), math.sin(pitch), math.cos(pitch) * math.cos(yaw));
            }

            long lookups = 0;
            Func<int3, ushort> voxelAt = p => {
                lookups++;
                return _world.TryGetValue(p, out ushort id) ? id : (ushort)0;
            };
            StringBuilder report = new("Voxel ray cost, 10 000 rays in a grass field (Dictionary lookups)\n");
            foreach ((string name, VoxelTargetShapes shapes) in new[]{ ("one cell (old reach)", oneCell), ("field shapes (new)", Shapes) }){
                for (int round = 0; round < 3; round++){
                    lookups = 0;
                    int hits = 0;
                    Stopwatch watch = Stopwatch.StartNew();
                    for (int i = 0; i < rays; i++)
                        if (VoxelRaycast.Cast(origins[i], directions[i], Reach, voxelAt, shapes, out _)) hits++;
                    watch.Stop();
                    if (round == 0) continue; // warm-up
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0}: {1:0.00} lookups/ray, {2:0.00} us/ray, {3} hits", name, lookups / (double)rays,
                        watch.Elapsed.TotalMilliseconds * 1000.0 / rays, hits));
                }
            }

            TestContext.WriteLine(report.ToString());
        }

        [Test]
        public void PlantOffset_StaysInItsRange_AndIsOneValuePerColumn(){
            for (int x = -20; x < 20; x++)
            for (int z = -20; z < 20; z++){
                float3 o = VoxelRaycast.PlantOffset(x, z, VoxelRandomOffset.SidewaysAndDown);
                Assert.IsTrue(math.all(math.abs(o.xz) <= VoxelRenderConstants.PlantOffsetMax + 1e-6f), $"{x} {z}");
                Assert.IsTrue(o.y <= 0f && o.y >= -VoxelRenderConstants.PlantOffsetDownMax - 1e-6f, $"{x} {z}");
                Assert.AreEqual(o.xz, VoxelRaycast.PlantOffset(x, z, VoxelRandomOffset.Sideways).xz);
                Assert.AreEqual(0f, VoxelRaycast.PlantOffset(x, z, VoxelRandomOffset.Sideways).y);
            }

            Assert.AreEqual(float3.zero, VoxelRaycast.PlantOffset(3, 4, VoxelRandomOffset.None));
        }
    }
}
