using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What saving a world needs from the running world: it is generated from its own description
    ///     (<see cref="VoxelWorld.Description" />) and not from the settings asset, and every chunk that leaves memory can be
    ///     copied before (<see cref="VoxelWorld.ChunkLeaving" />), whatever takes it out.
    /// </summary>
    [Category(PlayModeTestTiers.Saves)]
    public class WorldDescriptionTests{
        private const float Timeout = 120f;
        private const int Small = 2;

        private VoxelEngineSettings _settings;
        private int _assetSeed;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene(drawDistance: Small);
            _settings = VoxelWorld.Instance.Settings;
            _assetSeed = _settings.Seed;
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            VoxelWorld.RequestedWorld = null;
            VoxelWorld.RequestedDrawDistance = 0;
            _settings.Seed = _assetSeed;
            // the tests after this one find the asset's world
            if (WorldFailure.Happened || VoxelWorld.Instance.Description.Seed != _assetSeed) yield return LoadScene();
            else if (VoxelWorld.Instance.Kept.Count > 0) VoxelWorld.Instance.Regenerate(keepEdits: false); // without the edits of this one
        }

        // ── The description ──────────────────────────────────────────────────

        /// <summary>A world started with a seed of its own keeps it however it is built again, and the asset is not written.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator ARequestedWorld_KeepsItsSeed_HoweverItIsBuiltAgain(){
            yield return Built();
            int2 centre = VoxelWorld.Instance.Focus.Pos.xz;
            ulong asset = HashOf(centre);
            Assert.AreEqual(_assetSeed, VoxelWorld.Instance.Description.Seed);
            Assert.AreEqual(WorldGenerators.Density, VoxelWorld.Instance.Description.Generator);
            Assert.AreSame(_settings.WorldGen, VoxelWorld.Instance.Description.Settings);

            int seed = _assetSeed + 1;
            WorldGenSettings ownSettings = Object.Instantiate(_settings.WorldGen);
            VoxelWorld.RequestedWorld = new WorldDescription(seed, settings: ownSettings);
            yield return LoadScene();
            VoxelWorld.RequestedWorld = null; // a request counts at the start; this world has begun
            VoxelWorld world = VoxelWorld.Instance;
            Assert.AreEqual(seed, world.Description.Seed);
            Assert.AreEqual(_assetSeed, _settings.Seed, "the asset is not written");
            Assert.AreSame(ownSettings, world.Description.Settings);
            yield return Loaded(centre);
            ulong own = HashOf(centre);
            Assert.AreNotEqual(asset, own, "another seed is another world");

            world.Regenerate();
            Assert.AreEqual(seed, world.Description.Seed);
            yield return Loaded(centre);
            Assert.AreEqual(own, HashOf(centre), "generated again");

            Assert.IsTrue(world.ChangeDrawDistance(Small + 1));
            Assert.AreEqual(seed, world.Description.Seed);
            yield return Loaded(centre);
            Assert.AreEqual(own, HashOf(centre), "at another draw distance");

            WorldGenSettings variant = Object.Instantiate(_settings.WorldGen);
            variant.Caves.Enabled = !variant.Caves.Enabled;
            try{
                world.Regenerate(variant);
                Assert.AreEqual(seed, world.Description.Seed);
                Assert.AreSame(variant, world.Description.Settings);
            }
            finally{
                Object.Destroy(variant);
            }

            world.Regenerate();
            Assert.AreSame(ownSettings, world.Description.Settings, "back to the settings it was started with");
            yield return Loaded(centre);
            Assert.AreEqual(own, HashOf(centre), "after other settings");

            // settings that are gone may not turn into the asset's: the world would change without a word
            Object.DestroyImmediate(ownSettings);
            Assert.Throws<InvalidOperationException>(() => world.Regenerate());
            Assert.IsTrue(world.ChunkManager.IsChunkLoaded(centre), "the running world goes on");
        }

        /// <summary>A world made by a generator this version does not have is refused with a sentence, not made by another one.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AWorldOfAnUnknownGenerator_IsRefused(){
            VoxelWorld.RequestedWorld = new WorldDescription(_assetSeed, "of tomorrow");
            LogAssert.Expect(LogType.Error, new Regex("The world could not be built: "));
            yield return LoadScene();
            Assert.IsTrue(WorldFailure.Happened);
            StringAssert.Contains("\"of tomorrow\"", WorldFailure.Reason);
        }

        // ── Chunks that leave ────────────────────────────────────────────────

        /// <summary>
        ///     The edited chunk leaves with its edit, once, before anybody is told that it is gone: when the world is generated
        ///     again, built at another draw distance, and when the scene ends (as at quitting).
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator EveryEndOfAWorld_ShowsTheEditedChunk([Values("regenerate", "draw distance", "scene")] string end){
            yield return Built();
            VoxelWorld world = VoxelWorld.Instance;
            int2 chunk = world.Focus.Pos.xz + new int2(1, 0);
            int3 cell = new(chunk.x * ChunkWidth + 3, ChunkHeight - 2, chunk.y * ChunkDepth + 3);
            List<int2> edited = new();
            world.ChunkEdited += c => edited.Add(c.Position);
            Assert.IsTrue(world.ChunkManager.SetVoxel(PlayModeFixtures.Grass, cell));
            CollectionAssert.AreEqual(new[]{ chunk }, edited);

            int loaded = world.ChunkManager.ChunkCount();
            Dictionary<int2, ushort> left = new();
            bool twice = false, given = false, bare = false;
            world.ChunkLeaving += (c, gaveUp) => {
                twice |= !left.TryAdd(c.Position, c.VoxelData.GetVoxel(new int3(3, ChunkHeight - 2, 3)));
                given |= gaveUp;
                // a copy of the chunk needs the names of its voxels and the world's description
                bare |= VoxelWorld.Instance != world || !DataImporter.Instance ||
                        !DataImporter.Instance.VoxelRegistry.TryGetId("std:Stone", out ushort _);
            };
            switch (end){
                case "regenerate":
                    world.Regenerate();
                    break;
                case "draw distance":
                    Assert.IsTrue(world.ChangeDrawDistance(Small + 1));
                    break;
                default:
                    VoxelWorld.RequestedWorld = new WorldDescription(_assetSeed);
                    yield return LoadScene();
                    Assert.AreSame(_settings.WorldGen, VoxelWorld.Instance.Description.Settings, "a request without settings takes the asset's");
                    break;
            }

            Assert.GreaterOrEqual(left.Count, loaded, "every loaded chunk");
            Assert.IsFalse(twice, "once each");
            Assert.IsFalse(given);
            Assert.IsFalse(bare, "the world and the registry are still there");
            Assert.AreEqual(PlayModeFixtures.Grass, left[chunk], "with its edit");
            yield return Built();
        }

        /// <summary>
        ///     A chunk whose light cannot be handed on is unloaded and made anew. It leaves each time, and the last time, when it
        ///     is given up, the event says so.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AChunkThatIsGivenUp_LeavesWithTheMark(){
            yield return Built();
            VoxelWorld world = VoxelWorld.Instance;
            int2 lost = world.Focus.Pos.xz + new int2(1, 1);
            List<bool> left = new();
            void Fail(Chunk chunk){
                if (chunk.Position.Equals(lost)) throw new InvalidOperationException("no memory (this error belongs to the test)");
            }

            void Leaving(Chunk chunk, bool gaveUp){
                if (chunk.Position.Equals(lost)) left.Add(gaveUp);
            }

            world.ChunkLightChanged += Fail;
            world.ChunkLeaving += Leaving;
            try{
                LogAssert.Expect(LogType.Error, new Regex($"Chunk {lost.x}, {lost.y} failed, it is tried again"));
                LogAssert.Expect(LogType.Error, new Regex($"Chunk {lost.x}, {lost.y} is left out after {ChunkScheduler.MaxTries} tries"));
                Assert.IsTrue(world.ChunkManager.UnloadChunk(lost));
                yield return WaitFor(() => world.Scheduler.DataJobs.GaveUp(lost) && world.Scheduler.Idle, "the chunk was not given up");
            }
            finally{
                world.ChunkLightChanged -= Fail;
                world.ChunkLeaving -= Leaving;
            }

            // by the test, and after each try
            CollectionAssert.AreEqual(Enumerable.Repeat(false, ChunkScheduler.MaxTries).Append(true), left);
            world.Regenerate(); // a world without the hole for the tests after this one
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private static ulong HashOf(int2 chunk){
            ulong hash = 14695981039346656037ul;
            for (int z = 0; z < ChunkDepth; z++)
            for (int x = 0; x < ChunkWidth; x++)
            for (int y = 0; y < ChunkHeight; y++)
                hash = (hash ^ VoxelWorld.Instance.GetVoxel(new int3(chunk.x * ChunkWidth + x, y, chunk.y * ChunkDepth + z))) * 1099511628211ul;
            return hash;
        }

        private static IEnumerator LoadScene(){
            yield return WaitFor(() => WorldFailure.Happened || PlayModeFixtures.SchedulerSleeping(), "the world was not built");
            AsyncOperation load = GameScene.Load();
            while (!load.isDone) yield return null;
            yield return null;
        }

        private static IEnumerator Loaded(int2 chunk){
            yield return WaitFor(() => VoxelWorld.Instance.ChunkManager.IsChunkLoaded(chunk), $"chunk {chunk} was not loaded");
        }

        private static IEnumerator Built(){
            yield return null; // the first update after a rebuild wakes the stages
            yield return WaitFor(() => VoxelWorld.Instance.ChunkManager.ChunkCount() > 0 && PlayModeFixtures.SchedulerSleeping(), "the world was not built");
        }

        private static IEnumerator WaitFor(Func<bool> done, string message){
            float deadline = Time.realtimeSinceStartup + Timeout;
            while (!done()){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail(message);
                yield return null;
            }
        }
    }
}
