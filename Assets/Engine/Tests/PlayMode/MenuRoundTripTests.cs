using System;
using System.Collections;
using System.IO;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Player;
using Saves;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     From a title without a world into a saved one and back, several times in one run and with two worlds in turn, as it
    ///     happens once the game starts in a menu. The player leaves while the world is still being built, so jobs and
    ///     read-backs run when its scene goes.
    /// </summary>
    [Category(PlayModeTestTiers.Saves)]
    public class MenuRoundTripTests{
        private const float Timeout = 120f;
        private const int Small = 2, Rounds = 6;

        private string _saves;

        private static VoxelWorld World => VoxelWorld.Instance;

        [UnitySetUp]
        public IEnumerator SetUp(){
            _saves = Path.Combine(Path.GetTempPath(), "infinitile-tests-" + Guid.NewGuid().ToString("N"));
            yield return PlayModeFixtures.LoadGameScene(drawDistance: Small);
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            if (WorldSaver.Instance) WorldSaver.Instance.QuitAnyway();
            WorldSession.Current = null;
            yield return GameScene.Load();
            yield return null;
            if (Directory.Exists(_saves)) Directory.Delete(_saves, true);
        }

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator TwoWorldsInTurn_EachKeepsItsOwn_AndNothingIsLeft(){
            yield return ToTitle();
            string[] folders ={ WorldSession.Create(_saves, "First", 4242).Folder, WorldSession.Create(_saves, "Second", 777).Folder };
            int3[] built = new int3[2];
            Vector3[] stood = new Vector3[2];
            float[] hour = new float[2];
            long graphics = 0;
            for (int round = 0; round < Rounds; round++){
                int which = round % 2;
                bool known = round >= 2;
                WorldSession session = known ? WorldSession.Open(folders[which]) : WorldSession.Create(_saves, which == 0 ? "First" : "Second", which == 0 ? 4242 : 777);
                folders[which] = session.Folder;
                WorldSession.Current = session;
                float start = Time.realtimeSinceStartup;
                yield return GameScene.Load();
                yield return null;
                PlayerManager player = Object.FindFirstObjectByType<PlayerManager>();
                Assert.IsFalse(WorldFailure.Happened, WorldFailure.Reason);
                Assert.AreEqual(session.Seed, World.Description.Seed, $"round {round}: the world that was asked for");
                yield return WaitFor(() => player.PlayerEnabled, $"round {round}: the player was not let go");

                if (known){
                    Assert.AreEqual(Torch, World.GetVoxel(built[which]), $"round {round}: what was built is there");
                    Assert.Less(Vector3.Distance(stood[which], player.Pose.Feet), 1f, $"round {round}: the player stands where they left");
                    Assert.AreEqual(hour[which], session.World.timeOfDay, 0.2f, $"round {round}: the time of day");
                }

                // Every visit puts a torch into another cell; the other world has none there
                int3 feet = new((int3)math.floor((float3)player.Pose.Feet));
                int3 cell = new(feet.x, 300 + round, feet.z);
                if (known) Assert.AreEqual(0, World.GetVoxel(new int3(feet.x, built[1 - which].y, feet.z)), $"round {round}: nothing of the other world");
                Assert.IsTrue(World.ChunkManager.SetVoxel(Torch, cell));
                built[which] = cell;
                bool working = !World.PipelineIdle;
                TestContext.WriteLine($"round {round}: played after {Time.realtimeSinceStartup - start:F1} s, leaves while it {(working ? "is being built" : "stands")}");
                Assert.IsTrue(WorldSaver.Instance.MayQuit(), WorldSaver.Instance.Problem);
                yield return ToTitle();
                stood[which] = session.Player!.Value.Feet;
                hour[which] = session.World.timeOfDay;

                Assert.IsNull(session.Problem);
                Assert.IsTrue(World == null && DataImporter.Instance == null, "no engine on the title");
                Assert.IsNull(WorldSession.Current);
                Assert.IsNull(VoxelWorld.RequestedWorld);
                Assert.IsFalse(WorldFailure.Happened, WorldFailure.Reason);
                Assert.IsFalse(WorldSession.IsPlayed(session.Folder), "nobody holds the world any more");

                yield return Resources.UnloadUnusedAssets();
                GC.Collect();
                yield return null;
                long now = Profiler.GetAllocatedMemoryForGraphicsDriver();
                TestContext.WriteLine($"round {round}: graphics {now / 1048576f:F1} MB, native {Profiler.GetTotalAllocatedMemoryLong() / 1048576f:F1} MB");
                if (round == 1){
                    graphics = now;
                    UnsafeUtility.ForgiveLeaks(); // what the first visits made once for the whole run
                }
                else if (round == Rounds - 1){
                    Assert.AreEqual(0, UnsafeUtility.CheckForLeaks(), "native memory of worlds that are gone; the log has the places");
                    Assert.Less(now, graphics * 1.05f, "graphics memory of worlds that are gone");
                }
            }
        }

        private static ushort Torch{
            get{
                Assert.IsTrue(DataImporter.Instance.VoxelRegistry.TryGetId("std:Torch", out ushort id));
                return id;
            }
        }

        /// <summary>A scene without a world in place of the game scene, at once and whatever still runs.</summary>
        private static IEnumerator ToTitle(){
            Scene title = SceneManager.CreateScene("MenuRoundTripTests title " + Guid.NewGuid().ToString("N"));
            SceneManager.SetActiveScene(title);
            yield return SceneManager.UnloadSceneAsync(GameScene.Name);
            for (int i = 0; i < 5; i++) yield return null; // read-backs that were on their way come home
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
