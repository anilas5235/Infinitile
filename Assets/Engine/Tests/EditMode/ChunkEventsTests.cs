using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Engine.Scripts.Data;
using Engine.Scripts.Settings;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The two events saving a world is built on: every way of writing voxels names each chunk it changed once
    ///     (<see cref="ChunkManager.ChunkEdited" />), and every way out of memory lets a chunk be copied before its data is freed
    ///     (<see cref="ChunkManager.ChunkLeaving" />).
    /// </summary>
    [Category(TestAreas.Saves)]
    public class ChunkEventsTests{
        private const ushort Stone = TestFixtures.Stone, Grass = TestFixtures.Grass;
        private static readonly int2 Here = new(0, 0), Beside = new(1, 0);

        private VoxelEngineSettings _settings;
        private ChunkManager _manager;
        private readonly List<int2> _edited = new();
        private readonly List<(int2 chunk, ushort voxel)> _left = new();
        private int3 _seen; // the voxel read when a chunk is edited or leaves, in its own chunk
        private ushort _atEdit;

        [SetUp]
        public void SetUp(){
            _settings = TestFixtures.CreateSettings(2);
            _manager = new ChunkManager(_settings);
            _manager.AddChunk(Here, TestFixtures.CreateUniformChunk(Stone), out _);
            _manager.AddChunk(Beside, TestFixtures.CreateUniformChunk(Stone), out _);
            _edited.Clear();
            _left.Clear();
            _seen = new int3(1, 5, 1);
            _manager.ChunkEdited += chunk => {
                _edited.Add(chunk.Position);
                _atEdit = chunk.VoxelData.GetVoxel(_seen);
            };
            _manager.ChunkLeaving += chunk => _left.Add((chunk.Position, chunk.VoxelData.GetVoxel(_seen)));
        }

        [TearDown]
        public void TearDown(){
            _manager?.Dispose();
            Object.DestroyImmediate(_settings);
        }

        // ── Edits ────────────────────────────────────────────────────────────

        [Test]
        public void OneVoxel_NamesItsChunk([Values(true, false)] bool remesh){
            Assert.IsTrue(_manager.SetVoxel(Grass, _seen, remesh));
            CollectionAssert.AreEqual(new[]{ Here }, _edited);
            Assert.AreEqual(Grass, _atEdit, "raised after the write");
            Assert.IsFalse(_manager.SetVoxel(Grass, _seen, remesh));
            Assert.AreEqual(1, _edited.Count, "the same voxel again is no edit");
            Assert.IsFalse(_manager.SetVoxel(Grass, new int3(5, ChunkHeight, 5), remesh));
            Assert.AreEqual(1, _edited.Count);
        }

        /// <summary>On both sides of the size from which the light is left to the light job, and over a chunk border.</summary>
        [Test]
        public void ManyVoxels_NameEachChangedChunkOnce([Values(8, ChunkManager.BulkEditLightThreshold, ChunkManager.BulkEditLightThreshold + 2, 500)] int count){
            // to and fro over the border, so the chunk changes with every write
            List<(int3, ushort)> writes = new();
            for (int i = 0; i < count; i++) writes.Add((new int3(i % 2 == 0 ? 1 : ChunkWidth + 1, 5 + i / 2, 1), Grass));
            Assert.AreEqual(count, _manager.SetVoxels(writes));
            CollectionAssert.AreEquivalent(new[]{ Here, Beside }, _edited);
            Assert.AreEqual(Grass, _atEdit, "raised after the write");

            Assert.AreEqual(0, _manager.SetVoxels(writes));
            Assert.AreEqual(2, _edited.Count, "the same voxels again are no edit");

            // one chunk gets what it has already, one is not loaded
            for (int i = 0; i < count; i++) writes[i] = (writes[i].Item1 + new int3(ChunkWidth, 0, 0), Grass);
            _edited.Clear();
            _manager.SetVoxels(writes);
            CollectionAssert.IsEmpty(_edited, "nothing changed in the chunk beside, and the one after it is not there");
        }

        [Test]
        public void Columns_NameEachChangedChunkOnce_PerCall(){
            (int3, int, ushort)[] runs ={
                (new int3(1, 2, 1), 40, Grass), (new int3(ChunkWidth, 0, 0), ChunkHeight, Stone), (new int3(2, 2, 1), 40, Grass),
                (new int3(5 * ChunkWidth, 0, 0), 10, Grass)
            };
            Assert.AreEqual(80, _manager.WriteColumns(runs, new List<(int3, int, ushort)>(), out int missed));
            Assert.AreEqual(10, missed);
            CollectionAssert.AreEqual(new[]{ Here }, _edited, "the chunk beside had this stone, the last is not loaded");
            Assert.AreEqual(Grass, _atEdit, "raised after the write");
            _manager.WriteColumns(new[]{ (new int3(1, 60, 1), 1, Grass) }, new List<(int3, int, ushort)>(), out _);
            Assert.AreEqual(2, _edited.Count, "an edit over several frames names it in each of them");
        }

        /// <summary>The voxels are written, so the edit counts even when the renderer cannot take it (no graphics memory).</summary>
        [Test]
        public void AnEditWhoseUploadFails_IsStillNamed([Values(1, 8, 500)] int count){
            _manager.OnChunkChange += _ => throw new InvalidOperationException("no memory");
            List<(int3, ushort)> writes = new();
            for (int i = 0; i < count; i++) writes.Add((new int3(1, 5 + i, 1), Grass));
            Assert.Throws<InvalidOperationException>(() => {
                if (count == 1) _manager.SetVoxel(Grass, _seen);
                else _manager.SetVoxels(writes);
            });
            Assert.AreEqual(Grass, _manager.GetVoxel(_seen));
            CollectionAssert.AreEqual(new[]{ Here }, _edited);
        }

        [Test]
        public void LoadingAChunk_IsNoEdit(){
            _manager.AddChunk(new int2(0, 1), TestFixtures.CreateUniformChunk(Grass), out _);
            CollectionAssert.IsEmpty(_edited);
        }

        // ── Leaving ──────────────────────────────────────────────────────────

        [Test]
        public void EveryWayOutOfMemory_ShowsTheChunkWithItsEdits_Once([Values("unload", "evict", "all", "dispose")] string way){
            _manager.SetVoxel(Grass, _seen);
            bool gone = false;
            _manager.OnChunkUnloaded += _ => gone = true;
            _manager.ChunkLeaving += _ => Assert.IsFalse(gone, "before anybody is told that it is gone");
            switch (way){
                case "unload":
                    Assert.IsTrue(_manager.UnloadChunk(Here));
                    Assert.IsFalse(_manager.UnloadChunk(Here));
                    CollectionAssert.AreEqual(new[]{ (Here, Grass) }, _left);
                    gone = false; // for the other one
                    _manager.UnloadChunk(Beside);
                    break;
                case "evict":
                    _manager.EvictNext();
                    Assert.AreEqual(1, _left.Count);
                    gone = false;
                    _manager.EvictNext();
                    _manager.EvictNext(); // nothing left
                    break;
                case "all":
                    _manager.OnChunkUnloaded += _ => gone = false; // one after the other
                    _manager.UnloadAll();
                    break;
                case "dispose":
                    _manager.Dispose();
                    _manager = null;
                    break;
            }

            CollectionAssert.AreEquivalent(new[]{ (Here, Grass), (Beside, Stone) }, _left);
        }

        /// <summary>A chunk that is unloaded only halfway would stop the loading: the error is said, and the chunk leaves.</summary>
        [Test]
        public void AListenerThatThrows_DoesNotStopTheUnload([Values("unload", "all", "dispose")] string way){
            int told = 0;
            _manager.ChunkLeaving += _ => throw new InvalidOperationException("no memory (this error belongs to the test)");
            _manager.OnChunkUnloaded += _ => told++;
            LogAssert.Expect(LogType.Error, new Regex("Chunk 0, 0 leaves, but not everybody could look at it.*no memory"));
            if (way != "unload") LogAssert.Expect(LogType.Error, new Regex("Chunk 1, 0 leaves, but not everybody could look at it.*no memory"));
            switch (way){
                case "unload":
                    Assert.IsTrue(_manager.UnloadChunk(Here));
                    Assert.AreEqual(1, told);
                    Assert.IsFalse(_manager.IsChunkLoaded(Here));
                    _manager.ChunkLeaving = null; // for the other chunk, at the end of the test
                    break;
                case "all":
                    _manager.UnloadAll();
                    Assert.AreEqual(2, told);
                    Assert.AreEqual(0, _manager.ChunkCount());
                    break;
                default:
                    _manager.Dispose();
                    _manager = null;
                    break;
            }
        }

        /// <summary>A chunk object goes back to a pool: what comes next under the same object is another chunk.</summary>
        [Test]
        public void AReusedChunkObject_LeavesUnderItsNewPosition(){
            _manager.UnloadChunk(Here);
            _manager.AddChunk(new int2(7, 7), TestFixtures.CreateUniformChunk(Grass), out _);
            _manager.UnloadChunk(new int2(7, 7));
            CollectionAssert.AreEqual(new[]{ (Here, Stone), (new int2(7, 7), Grass) }, _left);
        }
    }
}
