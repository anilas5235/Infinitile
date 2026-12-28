using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.Utils.Extensions;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     ChunkPasses.WriteToChunkData packing order round-trips through ChunkVoxelData.GetVoxel, and ChunkLightData
    ///     (chunk-wide 16-bit light) round trips.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class ChunkDataTests{
        private bool _hasVoxelData;
        private ChunkVoxelData _voxelData;
        private bool _hasLightData;
        private ChunkLightData _lightData;

        [TearDown]
        public void TearDown(){
            if (_hasVoxelData) _voxelData.Dispose();
            if (_hasLightData) _lightData.Dispose();
            _hasVoxelData = _hasLightData = false;
        }

        /// <summary>Runs the real ChunkPasses.WriteToChunkData on a voxel buffer.</summary>
        internal static ChunkVoxelData WriteToChunkData(NativeArray<ushort> vox){
            ChunkPasses.WriteToChunkData(vox, out ChunkVoxelData data);
            return data;
        }

        [Test]
        public void ChunkLists_ArePersistent_NotDomain(){
            // The chunk and light jobs create these lists on worker threads. Unity's tracking of Allocator.Domain
            // is not safe against that (see ChunkLists.Allocator): the Editor crashed in DomainUnloadAutoFree on the
            // script reload after Play mode. Every way to create a list must stay off Allocator.Domain.
            NativeArray<ushort> vox = new(TerrainLikeBuffer(1), Allocator.Temp);
            _voxelData = WriteToChunkData(vox); // the path of the chunk job
            _hasVoxelData = true;
            vox.Dispose();
            _lightData = ChunkLightData.CreateEmpty(64); // the path of the light jobs
            _hasLightData = true;
            ChunkLightData dark = new(16); // the path of a new chunk
            ChunkVoxelData direct = new(16);
            try{
                Assert.AreEqual(Allocator.Persistent, _voxelData.Data.Allocator, "chunk job result");
                Assert.AreEqual(Allocator.Persistent, _lightData.Data.Allocator, "light job result");
                Assert.AreEqual(Allocator.Persistent, dark.Data.Allocator, "dark light of a new chunk");
                Assert.AreEqual(Allocator.Persistent, direct.Data.Allocator, "voxel list");
            }
            finally{
                dark.Dispose();
                direct.Dispose();
            }
        }

        private static ushort[] TerrainLikeBuffer(int seed){
            System.Random rng = new(seed);
            ushort[] vox = new ushort[VoxelsPerChunk];
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++){
                int height = rng.Next(90, 140);
                for (int y = 0; y < ChunkHeight; y++){
                    ushort v = y < height - 4 ? TestFixtures.Stone :
                        y < height ? TestFixtures.Dirt :
                        y == height ? TestFixtures.Grass : TestFixtures.Air;
                    if (rng.Next(50) == 0) v = (ushort)rng.Next(0, 6);
                    vox[ChunkSize.Flatten(x, y, z)] = v;
                }
            }

            return vox;
        }

        private static ushort[] NoiseBuffer(int seed){
            System.Random rng = new(seed);
            ushort[] vox = new ushort[VoxelsPerChunk];
            for (int i = 0; i < vox.Length; i++) vox[i] = (ushort)rng.Next(0, 3);
            return vox;
        }

        private void AssertRoundTrip(ushort[] expected){
            using NativeArray<ushort> vox = new(expected, Allocator.Persistent);
            _voxelData = WriteToChunkData(vox);
            _hasVoxelData = true;
            Assert.AreEqual(VoxelsPerChunk, _voxelData.GetData().Length);
            for (int x = 0; x < ChunkWidth; x++)
            for (int y = 0; y < ChunkHeight; y++)
            for (int z = 0; z < ChunkDepth; z++){
                ushort e = expected[ChunkSize.Flatten(x, y, z)];
                ushort actual = _voxelData.GetVoxel(new int3(x, y, z));
                if (e != actual) Assert.Fail($"({x},{y},{z}): expected {e}, got {actual}");
            }
        }

        [Test]
        public void WriteToChunkData_TerrainLikeBuffer_ReadsBackIdentically(){
            AssertRoundTrip(TerrainLikeBuffer(42));
        }

        [Test]
        public void WriteToChunkData_RandomBuffer_ReadsBackIdentically(){
            AssertRoundTrip(NoiseBuffer(7));
        }

        [Test]
        public void WriteToChunkData_PacksInXzyOrderMatchingFlatten(){
            // Columns differ only in their (x, z) index: packing must produce one run per column in x-major, z, y order.
            ushort[] vox = new ushort[VoxelsPerChunk];
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++)
            for (int y = 0; y < ChunkHeight; y++)
                vox[ChunkSize.Flatten(x, y, z)] = (ushort)(x * ChunkDepth + z);
            using NativeArray<ushort> native = new(vox, Allocator.Persistent);
            _voxelData = WriteToChunkData(native);
            _hasVoxelData = true;
            Assert.AreEqual(ChunkWidth * ChunkDepth, _voxelData.Data.CompressedLength);
            int i = 0;
            foreach (Scripts.Utils.Collections.UnsafeIntervalList<ushort>.Node node in _voxelData.Data.Internal){
                Assert.AreEqual(i, node.Value, "run order");
                Assert.AreEqual((i + 1) * ChunkHeight, node.Count, "run end");
                i++;
            }
        }

        /// <summary>
        ///     The packing voxel by voxel: <see cref="ChunkPasses.WriteToChunkData" /> finds the ends of the runs several voxels at a
        ///     time and has to give the same runs.
        /// </summary>
        private static ChunkVoxelData PackVoxelByVoxel(NativeArray<ushort> vox, int airFrom){
            UnsafeIntervalList<ushort> runs = new(4096, Allocator.Temp);
            ushort last = 0;
            int run = 0;
            for (int i = 0; i < VoxelsPerChunk; i++){
                ushort voxel = i % ChunkHeight < airFrom ? vox[i] : (ushort)0;
                if (run > 0 && voxel != last){
                    runs.AddInterval(last, run);
                    run = 0;
                }

                last = voxel;
                run++;
            }

            runs.AddInterval(last, run);
            ChunkVoxelData data = new(runs.CompressedLength + 16);
            int start = 0;
            for (int n = 0; n < runs.CompressedLength; n++){
                data.AddVoxels(runs.NodeAt(n).Value, runs.NodeAt(n).Count - start);
                start = runs.NodeAt(n).Count;
            }

            runs.Dispose();
            return data;
        }

        /// <summary>Packs the buffer both ways and compares every run, the capacity and the occupied partitions.</summary>
        internal static void AssertPacksLikeVoxelByVoxel(NativeArray<ushort> vox, int airFrom, string what){
            ChunkPasses.WriteToChunkData(vox, out ChunkVoxelData actual, airFrom);
            try{
                AssertRunsOf(vox, airFrom, actual, what);
            }
            finally{
                actual.Dispose();
            }
        }

        /// <summary>Compares packed chunk data with the buffer packed voxel by voxel.</summary>
        internal static void AssertRunsOf(NativeArray<ushort> vox, int airFrom, in ChunkVoxelData actual, string what){
            ChunkVoxelData expected = PackVoxelByVoxel(vox, airFrom);
            try{
                Assert.AreEqual(expected.Data.CompressedLength, actual.Data.CompressedLength, $"{what}: runs");
                for (int n = 0; n < expected.Data.CompressedLength; n++){
                    UnsafeIntervalList<ushort>.Node e = expected.Data.NodeAt(n), a = actual.Data.NodeAt(n);
                    if (e.Value != a.Value || e.Count != a.Count) Assert.Fail($"{what}: run {n} is {a.Value} up to {a.Count}, expected {e.Value} up to {e.Count}");
                }

                Assert.AreEqual(expected.Data.Length, actual.Data.Length, $"{what}: length");
                Assert.AreEqual(expected.Data.Capacity, actual.Data.Capacity, $"{what}: capacity");
                Assert.AreEqual(expected.OccupiedPartitions, actual.OccupiedPartitions, $"{what}: occupied partitions");
            }
            finally{
                expected.Dispose();
            }
        }

        /// <summary>
        ///     Runs of every length around the words the packing reads, at every offset, also over column borders, and ids that
        ///     differ in one bit only; read to the top and with an air layer from several heights.
        /// </summary>
        [Test]
        public void WriteToChunkData_EqualsThePackingVoxelByVoxel(){
            int[] airLayers ={ 0, 1, 2, 3, 4, 5, 15, 16, 17, 18, 21, 200, ChunkHeight - 1, ChunkHeight };
            using NativeArray<ushort> vox = new(VoxelsPerChunk, Allocator.Persistent);
            for (int seed = 0; seed < 12; seed++){
                System.Random rng = new(seed);
                int longest = new[]{ 1, 2, 5, 20, 40, 700 }[seed % 6];
                NativeArray<ushort> buffer = vox;
                for (int i = 0; i < VoxelsPerChunk;){
                    ushort id = (ushort)(seed < 6 ? rng.Next(0, 3) : 1 << rng.Next(0, 16));
                    for (int left = rng.Next(1, longest + 1); left > 0 && i < VoxelsPerChunk; left--) buffer[i++] = id;
                }

                foreach (int airFrom in airLayers) AssertPacksLikeVoxelByVoxel(vox, airFrom, $"runs up to {longest}, seed {seed}, air from {airFrom}");
            }

            foreach (ushort id in new ushort[]{ 0, TestFixtures.Stone }){
                NativeArray<ushort> buffer = vox;
                for (int i = 0; i < VoxelsPerChunk; i++) buffer[i] = id;
                foreach (int airFrom in airLayers) AssertPacksLikeVoxelByVoxel(vox, airFrom, $"all {id}, air from {airFrom}");
            }
        }

        [Test]
        public void WriteToChunkData_ReservesForTheRunsOnly(){
            // A fixed reservation of VoxelsPerChunk / 4 nodes held 512 KiB per loaded chunk.
            using NativeArray<ushort> vox = new(TerrainLikeBuffer(42), Allocator.Persistent);
            _voxelData = WriteToChunkData(vox);
            _hasVoxelData = true;
            int runs = _voxelData.Data.CompressedLength;
            Assert.GreaterOrEqual(_voxelData.Data.Capacity, runs);
            Assert.LessOrEqual(_voxelData.Data.Capacity, runs * 2, "capacity follows the run count");
        }

        [Test]
        public void SetVoxel_ReturnsFalseWhenUnchanged(){
            _voxelData = TestFixtures.CreateUniformChunk(TestFixtures.Stone);
            _hasVoxelData = true;
            int3 pos = new(3, 70, 9);
            Assert.IsFalse(_voxelData.SetVoxel(pos, TestFixtures.Stone));
            Assert.IsTrue(_voxelData.SetVoxel(pos, TestFixtures.Grass));
            Assert.AreEqual(TestFixtures.Grass, _voxelData.GetVoxel(pos));
            Assert.IsFalse(_voxelData.SetVoxel(pos, TestFixtures.Grass));
            Assert.AreEqual(TestFixtures.Stone, _voxelData.GetVoxel(pos + new int3(0, 1, 0)));
            Assert.AreEqual(TestFixtures.Stone, _voxelData.GetVoxel(pos - new int3(0, 1, 0)));
        }

        #region Light data

        [Test]
        public void ChunkLightData_StartsDark_CoversWholeChunk(){
            _lightData = new ChunkLightData(16);
            _hasLightData = true;
            Assert.IsTrue(_lightData.IsCreated);
            Assert.AreEqual(VoxelsPerChunk, _lightData.GetData().Length);
            Assert.AreEqual(1, _lightData.GetData().CompressedLength);
            Assert.AreEqual(0, _lightData.GetLight(new int3(0, 0, 0)));
            Assert.AreEqual(0, _lightData.GetLight(new int3(31, ChunkHeight - 1, 31)));
            Assert.IsFalse(default(ChunkLightData).IsCreated);
        }

        [Test]
        public void ChunkLightData_SetLight_GetLight_RoundTrip(){
            _lightData = new ChunkLightData(16);
            _hasLightData = true;
            int3 pos = new(1, 200, 3);
            ushort light = VoxelLight.Pack(12, 15, 9, 3);
            Assert.IsTrue(_lightData.SetLight(pos, light));
            Assert.AreEqual(light, _lightData.GetLight(pos));
            Assert.IsFalse(_lightData.SetLight(pos, light), "unchanged");
            Assert.AreEqual(0, _lightData.GetLight(pos + new int3(1, 0, 0)));
            Assert.AreEqual(0, _lightData.GetLight(pos + new int3(0, 1, 0)));
            Assert.AreEqual(0, _lightData.GetLight(pos + new int3(0, 0, 1)));
        }

        [Test]
        public void ChunkLightData_UsesVoxelFlattenOrder(){
            // Same layout as the voxel data, so a column (x, z) is one contiguous run of ChunkHeight values.
            _lightData = ChunkLightData.CreateEmpty(16);
            _hasLightData = true;
            _lightData.AddLights(VoxelLight.FullSky, ChunkHeight); // column (0, 0)
            _lightData.AddLights(0, VoxelsPerChunk - ChunkHeight);
            Assert.AreEqual(VoxelLight.FullSky, _lightData.GetLight(new int3(0, 0, 0)));
            Assert.AreEqual(VoxelLight.FullSky, _lightData.GetLight(new int3(0, ChunkHeight - 1, 0)));
            Assert.AreEqual(0, _lightData.GetLight(new int3(0, 0, 1)));
            Assert.AreEqual(0, _lightData.GetLight(new int3(1, 0, 0)));
        }

        [Test]
        public void VoxelLight_PackAndChannels(){
            ushort light = VoxelLight.Pack(14, 15, 9, 3);
            Assert.AreEqual(14, VoxelLight.GetSky(light));
            Assert.AreEqual(15, VoxelLight.GetRed(light));
            Assert.AreEqual(9, VoxelLight.GetGreen(light));
            Assert.AreEqual(3, VoxelLight.GetBlue(light));
            Assert.AreEqual((14 << 12) | (15 << 8) | (9 << 4) | 3, light, "sky(4) | R(4) | G(4) | B(4)");
            Assert.AreEqual(VoxelLight.Pack(14, 15, 2, 3), VoxelLight.With(light, VoxelLight.Green, 2));
            Assert.AreEqual(0xF000, VoxelLight.FullSky);
        }

        #endregion
    }
}
