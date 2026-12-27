using System;
using Engine.Scripts.Data;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The joined sides of a partition from the chunk's runs (AD-400) against the plain cell by cell fill of the reach
    ///     count, and the rule when they count (AD-401): open at once, closed only with the new mesh.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class PartitionLinksTests{
        private const ushort Rock = TestFixtures.Stone, Plant = 4;
        private const byte ReachesUp = 1 << 2, ReachesPlusX = 1 << 0;

        private VoxelViewTable _table;
        private VoxelEngineSettings _settings;
        private ChunkManager _manager;

        [SetUp]
        public void SetUp(){
            _table = new VoxelViewTable(8, Allocator.Persistent);
            _table.Set(Rock, VoxelViewTable.Blocks);
            _table.Set(Plant, ReachesUp | ReachesPlusX);
        }

        [TearDown]
        public void TearDown(){
            _manager?.Dispose();
            _manager = null;
            if (_settings != null) UnityEngine.Object.DestroyImmediate(_settings);
            _table.Dispose();
        }

        private static ChunkVoxelData Chunk(Func<int, int, int, ushort> voxel){
            ChunkVoxelData data = new(4096);
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++)
            for (int y = 0; y < ChunkHeight; y++)
                data.AddVoxels(voxel(x, y, z), 1);
            return data;
        }

        /// <summary>The links of every partition by the cell by cell fill.</summary>
        private static ulong[] Slow(ChunkVoxelData data){
            NativeArray<ushort> voxels = new(VoxelsPerChunk, Allocator.Persistent);
            NativeArray<byte> blocking = new(ushort.MaxValue + 1, Allocator.Persistent);
            NativeArray<ulong> links = new(PartitionsPerChunk, Allocator.Persistent);
            NativeArray<byte> closed = new(PartitionWidth * PartitionHeight * PartitionDepth, Allocator.Persistent);
            NativeArray<int> stack = new(closed.Length, Allocator.Persistent);
            NativeReference<int> sides = new(Allocator.Persistent);
            try{
                blocking[Rock] = 1;
                int at = 0;
                foreach (var node in data.Data.Internal)
                    for (; at < node.Count; at++)
                        voxels[at] = node.Value;
                new PartitionLinksJob{
                    Voxels = voxels, Blocking = blocking, Links = links, From = new int3(-1), FromSides = sides, Closed = closed, Stack = stack
                }.Run();
                return links.ToArray();
            }
            finally{
                voxels.Dispose();
                blocking.Dispose();
                links.Dispose();
                closed.Dispose();
                stack.Dispose();
                sides.Dispose();
            }
        }

        private void AssertSameAsSlow(Func<int, int, int, ushort> voxel, string what){
            const ulong Untouched = ulong.MaxValue;
            ChunkVoxelData data = Chunk(voxel);
            UnsafeList<ulong> again = new(PartitionsPerChunk, Allocator.Persistent);
            again.Resize(PartitionsPerChunk);
            for (int p = 0; p < PartitionsPerChunk; p++) again[p] = Untouched;
            try{
                data.CreateLinks(_table);
                ulong[] slow = Slow(data);
                const uint some = 0b0101_0010_0110_1000;
                for (int p = 0; p < PartitionsPerChunk; p++){
                    Assert.AreEqual(slow[p], data.Links[p] & PartitionLinks.Open, $"{what}, partition {p}");
                    again[p] = Untouched;
                    PartitionLinks.OfPartitions(data.Data, _table, 1u << p, ref again);
                    Assert.AreEqual(data.Links[p], again[p], $"{what}, partition {p} on its own");
                    again[p] = Untouched;
                }

                PartitionLinks.OfPartitions(data.Data, _table, some, ref again);
                for (int p = 0; p < PartitionsPerChunk; p++)
                    Assert.AreEqual((some >> p & 1) != 0 ? data.Links[p] : Untouched, again[p], $"{what}, partition {p} of some");
            }
            finally{
                again.Dispose();
                data.Dispose();
            }
        }

        [Test]
        public void TheLinks_AreThoseOfTheCellByCellFill(){
            AssertSameAsSlow((_, _, _) => 0, "air");
            AssertSameAsSlow((_, _, _) => Rock, "rock");
            AssertSameAsSlow((_, y, _) => y < 100 ? Rock : (ushort)0, "ground");
            AssertSameAsSlow((x, y, z) => y % 32 == 10 && z == 20 ? (ushort)0 : Rock, "tunnels");
            AssertSameAsSlow((x, y, z) => (x + y + z) % 2 == 0 ? (ushort)0 : Rock, "cells that touch at edges only");
            AssertSameAsSlow((x, y, z) => x == 5 && z == 7 ? (ushort)0 : Rock, "a shaft over every partition");

            // from nearly empty to nearly full, a density of its own per partition, some with long caves
            Unity.Mathematics.Random random = new(20261227);
            for (int round = 0; round < 2; round++){
                float3 shift = random.NextFloat3() * 100f;
                int seed = round;
                AssertSameAsSlow((x, y, z) => {
                    float share = (y / PartitionHeight + 0.5f) / PartitionsPerChunk;
                    bool rock = seed % 2 == 0
                        ? random.NextFloat() < share
                        : noise.snoise(new float3(x, y, z) / 9f + shift) < share * 1.6f - 0.8f;
                    return rock ? Rock : random.NextFloat() < 0.1f ? Plant : (ushort)0;
                }, $"round {round}");
            }
        }

        [Test]
        public void AShapeThatReachesOut_IsNotedOnlyAtItsBorder(){
            ulong Bits(int3 cell){
                ChunkVoxelData data = Chunk((x, y, z) => math.all(new int3(x, y, z) == cell) ? Plant : (ushort)0);
                try{
                    data.CreateLinks(_table);
                    for (int p = 0; p < PartitionsPerChunk; p++)
                        if (p != cell.y / PartitionHeight)
                            Assert.AreEqual(PartitionLinks.Open, data.Links[p]);
                    return data.Links[cell.y / PartitionHeight] >> PartitionLinks.ReachShift;
                }
                finally{
                    data.Dispose();
                }
            }

            Assert.AreEqual(0UL, Bits(new int3(10, 40, 10)), "in the middle");
            Assert.AreEqual((ulong)ReachesUp, Bits(new int3(10, 63, 10)), "in the top layer");
            Assert.AreEqual((ulong)ReachesPlusX, Bits(new int3(31, 40, 10)), "at the +x border");
            Assert.AreEqual((ulong)(ReachesUp | ReachesPlusX), Bits(new int3(31, 31, 10)), "at the edge between both");
            Assert.AreEqual(0UL, Bits(new int3(0, 32, 0)), "a border it does not reach over");
        }

        [Test]
        public void TheTable_TakesTheShapeWithItsOffset(){
            byte Flags(MeshLayer layer, bool hides, VoxelRandomOffset offset, float3 min, float3 max){
                _table.Set(5, new Voxel.VoxelDef{ MeshLayer = layer, HidesNeighbourFaces = hides, RandomOffset = offset }, min, max);
                return _table[5];
            }

            Assert.AreEqual(VoxelViewTable.Blocks, Flags(MeshLayer.Solid, true, VoxelRandomOffset.None, 0f, 1f), "a full block");
            Assert.AreEqual(0, Flags(MeshLayer.Transparent, true, VoxelRandomOffset.None, 0f, 1f), "glass");
            Assert.AreEqual(0, Flags(MeshLayer.Solid, false, VoxelRandomOffset.None, 0f, new float3(1f, 0.5f, 1f)), "a slab");
            Assert.AreEqual(ReachesUp, Flags(MeshLayer.Foliage, false, VoxelRandomOffset.None, 0f, new float3(1f, 2f, 1f)), "a tall plant");
            Assert.AreEqual(0b110011, Flags(MeshLayer.Foliage, false, VoxelRandomOffset.Sideways, 0f, 1f), "shifted to the sides");
            Assert.AreEqual(0b111011, Flags(MeshLayer.Foliage, false, VoxelRandomOffset.SidewaysAndDown, 0f, 1f), "and down");
            Assert.AreEqual(0, _table[ushort.MaxValue], "an unknown id");

            const int step = 0b111011; // over the sides and down, never up
            _table.Set(5, new Voxel.VoxelDef{ MeshLayer = MeshLayer.Transparent, Liquid = true }, 0f, 1f);
            Assert.AreEqual(step, _table[5], "the side of a liquid's step");
            _table.Set(5, new Voxel.VoxelDef{ MeshLayer = MeshLayer.Foliage, InLiquid = 1 }, 0.2f, 0.8f);
            Assert.AreEqual(step, _table[5], "the liquid round a plant");
        }

        [Test]
        public void AWrite_Opens_AndOnlyAMeshThatHasSeenIt_Closes(){
            ChunkViewLinks links = new();
            links.Load(10, true, 1u << 3);
            links.Upload();
            Assert.IsFalse(links.Count(3), "no mesh yet");
            Assert.IsFalse(links.Draw(3, 10), "the links came with the chunk");
            Assert.IsTrue(links.Count(3));

            links.Write(3, 11);
            Assert.IsFalse(links.Count(3), "open in the moment of the write");
            Assert.Less(links.Uploaded, links.Written);
            Assert.IsFalse(links.Draw(3, 10), "a build that was running already");
            Assert.IsFalse(links.Count(3));
            Assert.IsFalse(links.Draw(3, -1), "a build that may have missed a write");
            Assert.IsFalse(links.Count(3));
            Assert.IsTrue(links.Draw(3, 11), "the mesh is up to date, the links are not");
            Assert.IsFalse(links.Count(3));
            links.Link(3);
            Assert.IsTrue(links.Count(3));

            links.WriteNextTo(3, 12);
            Assert.IsFalse(links.Count(3), "a face may have changed");
            Assert.AreEqual(11, links.Written, "but none of its voxels");
            Assert.IsFalse(links.Draw(3, 12), "the links are still those of its voxels");
            Assert.IsTrue(links.Count(3));
            Assert.IsTrue(links.Settled(3, 12));
            links.Release(3);
            Assert.IsFalse(links.Count(3), "nothing is drawn, so nothing is hidden");
            Assert.IsFalse(links.Settled(3, 12));
            Assert.IsTrue(links.Settled(4, 12), "a partition without voxels draws nothing");

            links.Draw(3, 12);
            links.Load(20, true, 1u << 3);
            links.Draw(3, 12); // a build of the chunk that stood here before
            Assert.IsFalse(links.Count(3));
            links.Load(21, false, 1u << 3);
            Assert.IsFalse(links.Draw(3, 21));
            Assert.IsFalse(links.Count(3), "a chunk without links");
        }

        #region Chunk manager

        /// <summary>3 × 3 chunks and one more on every side, rock up to y 99, all uploaded and drawn.</summary>
        private void CreateManager(){
            _settings = TestFixtures.CreateSettings(2);
            _manager = new ChunkManager(_settings);
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                AddRock(new int2(x, z));
            foreach (int2 side in new[]{ new int2(2, 0), new int2(-2, 0), new int2(0, 2), new int2(0, -2) })
                for (int across = -1; across <= 1; across++)
                    AddRock(side + side.yx / 2 * across);

            Draw();
        }

        private void AddRock(int2 position){
            ChunkVoxelData data = new(2 * ChunkWidth * ChunkDepth);
            for (int column = 0; column < ChunkWidth * ChunkDepth; column++){
                data.AddVoxels(Rock, 100);
                data.AddVoxels(0, ChunkHeight - 100);
            }

            data.CreateLinks(_table);
            Assert.IsTrue(_manager.AddChunk(position, data, out _));
            _manager.VoxelsUploaded(position);
        }

        private void Draw(){
            for (int x = -2; x <= 2; x++)
            for (int z = -2; z <= 2; z++)
            for (int y = 0; y < PartitionsPerChunk; y++)
                _manager.PartitionDrawn(new int3(x, y, z), _manager.BuildVersion(int2.zero), _table);
        }

        private bool IsOpen(int x, int y, int z) => _manager.ViewLinksOf(new int3(x, y, z)) == PartitionLinks.Unknown;

        [Test]
        public void AnEdit_OpensItsPartitionAndTheNeighboursItTouches_UntilTheyAreDrawnAgain(){
            CreateManager();
            _manager.OnChunkChange += c => _manager.VoxelsUploaded(c.Position);
            Assert.AreEqual(0UL, _manager.ViewLinksOf(int3.zero));
            Assert.AreEqual(PartitionLinks.Open, _manager.ViewLinksOf(new int3(0, 5, 0)));
            Assert.IsTrue(IsOpen(7, 0, 7), "a chunk that is not loaded");

            int before = _manager.BuildVersion(int2.zero);
            Assert.IsTrue(_manager.SetVoxel(0, new int3(31, 40, 5)));
            Assert.IsTrue(IsOpen(0, 1, 0));
            Assert.IsTrue(IsOpen(1, 1, 0), "the neighbour whose face shows now");
            Assert.IsFalse(IsOpen(-1, 1, 0));
            Assert.IsFalse(IsOpen(0, 0, 0));

            _manager.PartitionDrawn(new int3(0, 1, 0), before, _table);
            Assert.IsTrue(IsOpen(0, 1, 0), "the build started before the edit");
            Draw();
            Assert.AreEqual(1UL, _manager.ViewLinksOf(new int3(0, 1, 0)), "one hollow at +x");
            Assert.AreEqual(0UL, _manager.ViewLinksOf(new int3(1, 1, 0)));

            _manager.PartitionReleased(new int3(0, 1, 0));
            Assert.IsTrue(IsOpen(0, 1, 0));
        }

        [Test]
        public void ANeighbourWithAnOldMesh_KeepsThePartitionOpen([Values(0, 1, 2, 3, 4, 5)] int side){
            CreateManager();
            _manager.OnChunkChange += c => _manager.VoxelsUploaded(c.Position);
            int3 late = new(0, 1, 0), way = int3.zero, hollow = new(5, 45, 7);
            int axis = side / 2;
            way[axis] = side % 2 == 0 ? 1 : -1;
            hollow[axis] = late[axis] * 32 + (side % 2 == 0 ? 31 : 0);
            int3 beside = late + way;
            Assert.IsTrue(_manager.SetVoxel(0, hollow));
            Draw();
            Assert.IsFalse(IsOpen(beside.x, beside.y, beside.z));

            // the hollow is filled again: the rock beside it loses the face that showed there
            Assert.IsTrue(_manager.SetVoxel(Rock, hollow));
            _manager.PartitionDrawn(beside, _manager.BuildVersion(int2.zero), _table);
            Assert.IsTrue(IsOpen(beside.x, beside.y, beside.z), "the mesh with the block in front of it is not drawn yet");
            _manager.PartitionDrawn(late, _manager.BuildVersion(int2.zero), _table);
            Assert.IsFalse(IsOpen(beside.x, beside.y, beside.z));

            _manager.PartitionReleased(late);
            Assert.IsTrue(IsOpen(beside.x, beside.y, beside.z), "nothing is drawn beside it");
        }

        [Test]
        public void TheFirstPartitionDrawnAfterABigFill_LinksTheOthersToo_ButTheyWaitForTheirMesh(){
            CreateManager();
            System.Collections.Generic.List<(int3, int, ushort)> changed = new();
            _manager.WriteColumns(new[]{ (new int3(4, 1, 4), 97, (ushort)0) }, changed, out _);
            _manager.VoxelsUploaded(int2.zero);
            _manager.PartitionDrawn(new int3(0, 0, 0), _manager.BuildVersion(int2.zero), _table);
            Assert.IsTrue(IsOpen(0, 1, 0), "its old mesh is still drawn");
            Draw();
            Assert.AreEqual(0b000100UL << 12, _manager.ViewLinksOf(new int3(0, 0, 0)), "a shaft from the top, closed below");
            Assert.AreEqual(0b001100UL << 12 | 0b001100UL << 18, _manager.ViewLinksOf(new int3(0, 1, 0)), "a shaft through it");
            Assert.AreEqual(0b001100UL << 12 | 0b001100UL << 18, _manager.ViewLinksOf(new int3(0, 2, 0)));

            // a write after the links were made counts again
            Assert.IsTrue(_manager.SetVoxel(Rock, new int3(4, 40, 4)));
            _manager.VoxelsUploaded(int2.zero);
            Assert.IsTrue(IsOpen(0, 1, 0));
            Draw();
            Assert.AreEqual(0b000100UL << 12 | 0b001000UL << 18, _manager.ViewLinksOf(new int3(0, 1, 0)), "the shaft is blocked");
        }

        [Test]
        public void TheFirstVoxelOfAPartition_KeepsTheOnesItTouchesOpenUntilItIsDrawn(){
            CreateManager();
            _manager.OnChunkChange += c => _manager.VoxelsUploaded(c.Position);
            Assert.IsTrue(_manager.SetVoxel(Rock, new int3(31, 5 * 32, 5)));
            Assert.IsTrue(_manager.SetVoxel(Rock, new int3(32, 4 * 32 + 31, 5)));
            _manager.PartitionDrawn(new int3(1, 4, 0), _manager.BuildVersion(int2.zero), _table);
            Assert.AreEqual(PartitionLinks.Open, _manager.ViewLinksOf(new int3(1, 4, 0)), "nothing beside it was written at its border");
            _manager.PartitionDrawn(new int3(0, 5, 0), -1, _table);
            Assert.IsTrue(_manager.SetVoxel(Rock, new int3(32, 5 * 32, 5)));
            _manager.PartitionDrawn(new int3(1, 5, 0), _manager.BuildVersion(int2.zero), _table);
            Assert.IsTrue(IsOpen(1, 5, 0), "the build beside it may have missed a write");
            Draw();
            Assert.IsFalse(IsOpen(1, 5, 0));
        }

        [Test]
        public void AWriteWithoutARebuild_OpensThePartitionsItTouchesToo(){
            CreateManager();
            Assert.IsTrue(_manager.SetVoxel(0, new int3(31, 40, 5), false));
            Assert.IsTrue(IsOpen(0, 1, 0));
            Assert.IsTrue(IsOpen(1, 1, 0));
        }

        [Test]
        public void ABigFill_OpensThePartitionsItTouchesAtOnce(){
            CreateManager();
            System.Collections.Generic.List<(int3, int, ushort)> changed = new();
            _manager.WriteColumns(new[]{ (new int3(0, 32, 31), 32, (ushort)0) }, changed, out _);
            Assert.IsTrue(IsOpen(0, 1, 0));
            Assert.IsTrue(IsOpen(-1, 1, 0));
            Assert.IsTrue(IsOpen(0, 1, 1));
            Assert.IsTrue(IsOpen(0, 0, 0), "below");
            Assert.IsTrue(IsOpen(0, 2, 0), "above");
            Assert.IsFalse(IsOpen(-1, 0, 0));
            Assert.IsFalse(IsOpen(1, 0, 0));
        }

        [Test]
        public void ABigFill_StaysOpenUntilItIsUploaded(){
            CreateManager();
            System.Collections.Generic.List<(int3, int, ushort)> changed = new();
            Assert.AreEqual(ChunkHeight - 100, _manager.WriteColumns(new[]{ (new int3(4, 100, 4), ChunkHeight - 100, Rock) }, changed, out _));
            Assert.IsTrue(IsOpen(0, 3, 0));
            Assert.IsTrue(IsOpen(0, PartitionsPerChunk - 1, 0));
            Assert.AreEqual(-1, _manager.BuildVersion(int2.zero), "a build now would miss the fill");
            Draw();
            Assert.IsTrue(IsOpen(0, 3, 0));

            _manager.OnChunkChange += c => _manager.VoxelsUploaded(c.Position);
            _manager.RefreshVoxels(new int3(4, 100, 4), new int3(4, ChunkHeight - 1, 4));
            Assert.IsTrue(IsOpen(0, 3, 0));
            Draw();
            Assert.IsFalse(IsOpen(0, 3, 0));
        }

        [Test]
        public void AnUnloadedNeighbour_OpensTheChunksBesideIt(){
            CreateManager();
            Assert.IsTrue(_manager.UnloadChunk(new int2(1, 0)));
            Assert.IsTrue(IsOpen(1, 0, 0));
            Assert.IsTrue(IsOpen(0, 0, 0), "its border faces may differ after a reload");
            Assert.IsFalse(IsOpen(-1, 0, 0));

            AddRock(new int2(1, 0));
            Assert.IsTrue(IsOpen(0, 0, 0));
            Draw();
            Assert.IsFalse(IsOpen(0, 0, 0));
            Assert.IsFalse(IsOpen(1, 0, 0));
        }

        #endregion
    }
}
