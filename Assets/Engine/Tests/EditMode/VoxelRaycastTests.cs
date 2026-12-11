using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The player's voxel ray (<see cref="VoxelRaycast" />) on a hand-made grid: full blocks, a snow layer, a plant
    ///     without collision and a liquid, with the reach and the start inside a box.
    /// </summary>
    public class VoxelRaycastTests{
        private const ushort Stone = 1, Layer = 2, Plant = 3, Water = 4, Shifted = 5;
        private const float Reach = 5f;

        private static readonly Dictionary<ushort, VoxelTarget> Targets = new(){
            [Stone] = new VoxelTarget(float3.zero, new float3(1f), VoxelRandomOffset.None, true),
            [Layer] = new VoxelTarget(float3.zero, new float3(1f, 0.25f, 1f), VoxelRandomOffset.None, true),
            [Plant] = new VoxelTarget(new float3(0.25f, 0f, 0.25f), new float3(0.75f, 0.5f, 0.75f),
                VoxelRandomOffset.None, false),
            [Shifted] = new VoxelTarget(new float3(0.25f, 0f, 0.25f), new float3(0.75f, 0.5f, 0.75f),
                VoxelRandomOffset.SidewaysAndDown, false)
        };

        private Dictionary<int3, ushort> _world;

        [SetUp]
        public void SetUp(){
            _world = new Dictionary<int3, ushort>();
        }

        private bool Cast(float3 origin, float3 direction, out VoxelHit hit){
            return VoxelRaycast.Cast(origin, direction, Reach, p => _world.TryGetValue(p, out ushort id) ? id : (ushort)0,
                id => Targets.TryGetValue(id, out VoxelTarget t) ? t : default, out hit);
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
            Assert.AreEqual((float3)cell + new float3(0.25f, 0f, 0.25f) + shift, hit.BoxMin);
        }

        [Test]
        public void PlantOffset_StaysInItsRange_AndIsOneValuePerColumn(){
            for (int x = -20; x < 20; x++)
            for (int z = -20; z < 20; z++){
                float3 o = VoxelRaycast.PlantOffset(x, z, VoxelRandomOffset.SidewaysAndDown);
                Assert.IsTrue(math.all(math.abs(o.xz) <= 0.25f + 1e-6f), $"{x} {z}");
                Assert.IsTrue(o.y <= 0f && o.y >= -0.2f - 1e-6f, $"{x} {z}");
                Assert.AreEqual(o.xz, VoxelRaycast.PlantOffset(x, z, VoxelRandomOffset.Sideways).xz);
                Assert.AreEqual(0f, VoxelRaycast.PlantOffset(x, z, VoxelRandomOffset.Sideways).y);
            }

            Assert.AreEqual(float3.zero, VoxelRaycast.PlantOffset(3, 4, VoxelRandomOffset.None));
        }
    }
}
