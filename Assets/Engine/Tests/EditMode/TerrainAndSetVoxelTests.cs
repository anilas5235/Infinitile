using Engine.Scripts.Data;
using Engine.Scripts.Settings;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;

namespace Engine.Tests.EditMode{
    /// <summary>ChunkManager.SetVoxel writes inside the chunk and rejects Y outside it.</summary>
    [Category(TestAreas.Engine)]
    public class TerrainAndSetVoxelTests{
        private ChunkManager _manager;
        private NativeParallelHashMap<int2, ChunkVoxelData> _chunks;
        private VoxelEngineSettings _settings;

        [TearDown]
        public void TearDown(){
            _manager?.Dispose();
            if (_chunks.IsCreated) _chunks.Dispose();
            if (_settings != null) Object.DestroyImmediate(_settings);
        }

        #region SetVoxel

        private void CreateManagerWithStoneChunk(){
            _settings = TestFixtures.CreateSettings(2);
            _manager = new ChunkManager(_settings);
            _chunks = new NativeParallelHashMap<int2, ChunkVoxelData>(1, Allocator.Persistent);
            _chunks.Add(int2.zero, TestFixtures.CreateUniformChunk(TestFixtures.Stone));
            _manager.AddChunks(_chunks); // the manager owns the chunk data from here on
        }

        [Test]
        public void SetVoxel_InsideChunk_ReturnsTrueAndWrites(){
            CreateManagerWithStoneChunk();
            int3 position = new(5, 10, 5);
            Assert.IsTrue(_manager.SetVoxel(TestFixtures.Grass, position));
            Assert.AreEqual(TestFixtures.Grass, _manager.GetVoxel(position));
            Assert.AreEqual(TestFixtures.Stone, _manager.GetVoxel(new int3(5, 11, 5)));
        }

        [TestCase(ChunkHeight)]
        [TestCase(-1)]
        public void SetVoxel_OutsideChunkHeight_IsRejected(int y){
            // Without a Y check, y = ChunkHeight would wrap into the next column and y = -1 into the previous one.
            CreateManagerWithStoneChunk();
            bool result = true;
            Assert.DoesNotThrow(() => result = _manager.SetVoxel(TestFixtures.Grass, new int3(5, y, 5)));
            Assert.IsFalse(result, "out-of-range Y must be rejected");
            Assert.IsTrue(_manager.TryGetChunk(int2.zero, out Chunk chunk));
            Assert.AreEqual(1, chunk.VoxelData.GetData().CompressedLength, "chunk must stay uniform stone");
        }

        #endregion
    }
}
