using System.Collections.Generic;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Settings;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     What the chunk pool gives up when the focus moves: after a jump every chunk beyond the load distance, the
    ///     farthest first and one at a time; nothing in a flight.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class ChunkPoolTests{
        private const int Draw = 2;
        private const int Load = Draw + 3;

        private VoxelEngineSettings _settings;
        private ChunkPool _pool;
        private List<int2> _evicted;

        [SetUp]
        public void SetUp(){
            _settings = TestFixtures.CreateSettings(Draw);
            _pool = new ChunkPool(_settings);
            _evicted = new List<int2>();
            _pool.OnChunkEvicted += _evicted.Add;
            _pool.FocusUpdate(Focus(0));
            for (int x = -Draw; x <= Draw; x++)
            for (int z = -Draw; z <= Draw; z++)
                _pool.ClaimPartition(new int3(x, 3, z));
        }

        [TearDown]
        public void TearDown(){
            _pool.Dispose();
            Object.DestroyImmediate(_settings);
        }

        private static PriorityUtil.Focus Focus(int x){
            return new PriorityUtil.Focus(new int3(x, 3, 0), new float3(1, 0, 0));
        }

        private void EvictAll(){
            while (_pool.LeftBehind) _pool.EvictLeftBehind();
        }

        [Test]
        public void AFlight_EvictsNothing(){
            for (int x = ChunkPool.MaxFlightChunks; x <= 40; x += ChunkPool.MaxFlightChunks){
                _pool.FocusUpdate(Focus(x));
                Assert.IsFalse(_pool.LeftBehind, $"at {x}");
            }

            _pool.EvictLeftBehind();
            Assert.IsEmpty(_evicted);
        }

        [Test]
        public void AJump_EvictsWhatIsBeyondTheLoadDistance_TheFarthestFirst(){
            // Focus at 5: the chunks at x -2 and -1 lie 7 and 6 away, those at 0 lie on the load distance
            _pool.FocusUpdate(Focus(Load));
            Assert.IsTrue(_pool.LeftBehind);
            Assert.IsEmpty(_evicted, "the focus update itself evicts nothing");

            _pool.EvictLeftBehind();
            Assert.AreEqual(1, _evicted.Count, "one chunk per call");
            EvictAll();
            Assert.AreEqual(2 * (2 * Draw + 1), _evicted.Count);
            for (int i = 0; i < _evicted.Count; i++) Assert.AreEqual(i < 2 * Draw + 1 ? -2 : -1, _evicted[i].x, $"eviction {i}");
            Assert.IsFalse(_pool.IsPartitionActive(new int3(-1, 3, 0)));
            Assert.IsTrue(_pool.IsPartitionActive(new int3(0, 3, 0)), "inside the load distance a chunk stays");
        }

        [Test]
        public void AFarJump_LeavesNothing(){
            _pool.FocusUpdate(Focus(1000));
            EvictAll();
            Assert.AreEqual((2 * Draw + 1) * (2 * Draw + 1), _evicted.Count);
        }

        [Test]
        public void ANewFocusBeforeTheLastEviction_CountsFromTheNewPlace(){
            _pool.FocusUpdate(Focus(Load));
            _pool.EvictLeftBehind();
            _pool.FocusUpdate(Focus(Load + 1)); // a step on: the rest of the old place still goes
            Assert.IsTrue(_pool.LeftBehind);
            EvictAll();
            Assert.AreEqual(3 * (2 * Draw + 1), _evicted.Count);

            _pool.FocusUpdate(Focus(1000));
            _pool.FocusUpdate(Focus(0)); // back at once: what is left lies around the focus again
            Assert.IsFalse(_pool.LeftBehind);
        }
    }
}
