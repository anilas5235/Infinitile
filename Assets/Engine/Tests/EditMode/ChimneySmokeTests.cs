using System.Linq;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Render;
using Engine.Scripts.Utils.Extensions;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.EditMode{
    /// <summary>Which blocks of a chunk smoke (<see cref="ChimneySmoke.FindTips" />); the shipped vent fields are in <see cref="VentTests" />.</summary>
    [Category(TestAreas.Engine)]
    public class ChimneySmokeTests{
        private const ushort Rock = 7, Water = 9, Stone = 3;
        private const int Sea = 60;

        private NativeArray<ushort> _voxels;

        [SetUp]
        public void SetUp(){
            _voxels = new NativeArray<ushort>(VoxelsPerChunk, Allocator.Persistent);
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++){
                Column(x, z, 0, 20, Stone);
                Column(x, z, 20, Sea, Water);
            }
        }

        [TearDown]
        public void TearDown(){
            _voxels.Dispose();
        }

        private void Column(int x, int z, int from, int to, ushort voxel){
            for (int y = from; y < to; y++) _voxels[ChunkSize.Flatten(new int3(x, y, z))] = voxel;
        }

        /// <summary>The tips <see cref="ChimneySmoke" /> finds in a chunk's voxels.</summary>
        internal static unsafe ChimneySmoke.Stack[] Tips(NativeArray<ushort> voxels, ushort rock, ushort water, int most = 16){
            ChunkPasses.WriteToChunkData(voxels, out Scripts.Data.ChunkVoxelData data);
            try{
                ChimneySmoke.Stack* tips = stackalloc ChimneySmoke.Stack[most];
                int count = ChimneySmoke.FindTips(data.Data, rock, water, tips, most);
                ChimneySmoke.Stack[] all = new ChimneySmoke.Stack[count];
                for (int i = 0; i < count; i++) all[i] = tips[i];
                return all;
            }
            finally{
                data.Dispose();
            }
        }

        private int3[] Tops(){
            return Tips(_voxels, Rock, Water).Select(t => t.Top).ToArray();
        }

        [Test]
        public void Chimney_SmokesAtItsHighestBlock_WithTheWaterOverIt(){
            Column(10, 10, 20, 24, Rock);
            Column(11, 10, 20, 27, Rock);
            Column(11, 11, 24, 30, Rock); // leans: its foot stands on the block beside it
            ChimneySmoke.Stack[] tips = Tips(_voxels, Rock, Water);
            Assert.AreEqual(1, tips.Length);
            Assert.AreEqual(new int3(11, 29, 11), tips[0].Top);
            Assert.AreEqual(10, tips[0].Height, "down to the lowest foot");
            Assert.AreEqual(Sea - 30, tips[0].Water);
        }

        [Test]
        public void ChimneyUnderAStep_SmokesBesideTheFootOfAHigherOne(){
            for (int x = 0; x <= 11; x++)
            for (int z = 0; z < ChunkDepth; z++)
                Column(x, z, 20, 30, Stone);
            Column(9, 10, 30, 38, Rock);
            Column(11, 10, 30, 33, Rock);
            Column(13, 10, 20, 26, Rock);
            Assert.AreEqual(new[]{ new int3(9, 37, 10), new int3(13, 25, 10) }, Tops().OrderBy(t => t.x).ToArray());
        }

        [Test]
        public void SmallChimney_BesideTheLeaningTipOfATallOne_HasItsOwnSmoke(){
            Column(9, 10, 20, 33, Rock);
            Column(12, 10, 20, 25, Rock);
            Assert.AreEqual(new[]{ new int3(9, 32, 10), new int3(12, 24, 10) }, Tops().OrderBy(t => t.x).ToArray());
        }

        [Test]
        public void BrokenTip_SmokesFromTheBlockBelow(){
            Column(10, 10, 20, 28, Rock);
            Assert.AreEqual(new[]{ new int3(10, 27, 10) }, Tops());
            Column(10, 10, 27, 28, Water);
            Assert.AreEqual(new[]{ new int3(10, 26, 10) }, Tops());
        }

        [Test]
        public void EqualTops_SmokeOnce_AndChimneysApartEachOnTheirOwn(){
            for (int x = 10; x < 12; x++)
            for (int z = 10; z < 12; z++)
                Column(x, z, 20, 28, Rock);
            Column(20, 10, 20, 25, Rock);
            Column(31, 31, 20, 25, Rock); // the chunk's last column
            Assert.AreEqual(new[]{ new int3(10, 27, 10), new int3(20, 24, 10), new int3(31, 24, 31) }, Tops().OrderBy(t => t.x).ToArray());
        }

        [Test]
        public void LowOnes_ThoseInTheAir_AndCoveredOnes_DoNotSmoke(){
            Column(5, 5, 20, 22, Rock); // two blocks: the crust round a chimney's foot
            Column(15, 5, 20, Sea + 4, Rock); // out of the water
            Column(25, 5, 20, 26, Rock);
            Column(25, 5, 26, 27, Stone);
            Column(5, 25, ChunkHeight - 4, ChunkHeight, Rock); // up to the top of the world, water in the next column
            Column(5, 26, 0, 20, Water);
            Assert.IsEmpty(Tops());
        }

        [Test]
        public void MoreThanFit_AreLeftOut(){
            for (int x = 1; x < ChunkWidth; x += 5)
            for (int z = 1; z < ChunkDepth; z += 5)
                Column(x, z, 20, 25, Rock);
            Assert.AreEqual(16, Tips(_voxels, Rock, Water).Length);
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++)
                Column(x, z, 20, 25, Rock);
            Assert.DoesNotThrow(() => Tops(), "far more stacks than are looked at");
        }
    }
}
