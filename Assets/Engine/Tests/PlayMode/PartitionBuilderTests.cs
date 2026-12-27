using System;
using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Meshing;
using Engine.Scripts.Settings;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What the mesh stage does with one partition: the claim in the pool, the build request and the remesh flag
    ///     between the two.
    /// </summary>
    public class PartitionBuilderTests{
        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        /// <summary>3 x 3 chunks of grass around the origin.</summary>
        private sealed class Rig : IDisposable{
            private readonly GameObject _worldObject;
            private readonly VoxelWorld _world;
            private readonly VoxelEngineSettings _settings;

            public readonly ChunkManager Manager;
            public readonly ChunkPool Pool;
            public readonly PartitionBuilder Builder;
            public readonly List<int3> Requested = new();

            public Rig(){
                _settings = PlayModeFixtures.CreateSettings(2);
                _worldObject = new GameObject("PartitionBuilderTests.World");
                _worldObject.SetActive(false); // Awake must not run; only the event hub is used
                _world = _worldObject.AddComponent<VoxelWorld>();
                _world.PartitionBuildRequested += OnRequested;
                Manager = new ChunkManager(_settings);
                Pool = new ChunkPool(_settings);
                Builder = new PartitionBuilder(_settings, Manager, Pool, _world);

                NativeParallelHashMap<int2, ChunkVoxelData> chunks = new(9, Allocator.Temp);
                for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                    chunks.Add(new int2(x, z), PlayModeFixtures.CreateUniformChunk(PlayModeFixtures.Grass));
                Manager.AddChunks(chunks); // the manager owns the chunk data from here on
                chunks.Dispose();
            }

            private void OnRequested(HashSet<int3> partitions) => Requested.AddRange(partitions);

            public void Dispose(){
                _world.PartitionBuildRequested -= OnRequested;
                Manager.Dispose();
                Pool.Dispose();
                Object.Destroy(_worldObject);
                Object.Destroy(_settings);
            }
        }

        [Test]
        public void Claim_MakesThePartitionActive_AndFlagsItUntilItsRequest(){
            // Without the flag a partition whose build is not requested after all would stay active without geometry.
            using Rig rig = new();
            int3 pos = new(0, 2, 0);
            rig.Builder.Claim(pos);
            Assert.IsTrue(rig.Pool.IsPartitionActive(pos));
            Assert.IsTrue(rig.Manager.ShouldReMesh(pos), "claimed, but not requested");
            Assert.AreEqual(0, rig.Requested.Count);

            rig.Builder.Request(new HashSet<int3>{ pos });
            Assert.IsFalse(rig.Manager.ShouldReMesh(pos), "the request consumes the flag");
            CollectionAssert.AreEqual(new[]{ pos }, rig.Requested);
            Assert.AreEqual(1, rig.Builder.RequestedPartitions);
        }

        [Test]
        public void SetVoxel_AfterTheRequest_FlagsThePartitionAgain(){
            using Rig rig = new();
            int3 pos = new(0, 1, 0);
            rig.Builder.Claim(pos);
            rig.Builder.Request(new HashSet<int3>{ pos });
            Assert.IsTrue(rig.Manager.SetVoxel(PlayModeFixtures.Air, new int3(5, PartitionHeight + 6, 5)));
            Assert.IsTrue(rig.Manager.ShouldReMesh(pos), "an edit after the request must be built");
        }

        [Test]
        public void Claim_OfAnUnloadedChunk_ClaimsNothing(){
            // A claim before it in the batch may have evicted the chunk.
            using Rig rig = new();
            rig.Manager.UnloadChunk(int2.zero);
            int3 pos = new(0, 2, 0);
            Assert.DoesNotThrow(() => rig.Builder.Claim(pos));
            Assert.IsFalse(rig.Pool.IsPartitionActive(pos));
            Assert.DoesNotThrow(() => rig.Builder.ApplyEmpty(pos));
            Assert.IsFalse(rig.Pool.IsPartitionActive(pos));
        }

        [Test]
        public void Claim_OfAnActivePartition_ChangesNothing(){
            // A partition built again after an edit is active already.
            using Rig rig = new();
            int3 pos = new(0, 2, 0);
            rig.Builder.Claim(pos);
            Assert.DoesNotThrow(() => rig.Builder.Claim(pos));
            Assert.AreEqual(1u << pos.y, rig.Pool.ActivePartitionMask(pos.xz));
        }
    }
}
