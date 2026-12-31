using System.Collections;
using Engine.Scripts.World;
using Measuring;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The way into the game scene from another one, as a measuring run needs it when the game starts in a menu, and
    ///     the parts of a world's start that the start probe times.
    /// </summary>
    [Category(PlayModeTestTiers.WorldStart)]
    public class WorldStartTests{
        [UnityTest]
        public IEnumerator FromAnotherScene_TheGameSceneIsLoadedOnce(){
            yield return AtRest();
            Scene menu = SceneManager.CreateScene("WorldStartTests menu");
            SceneManager.SetActiveScene(menu);
            yield return SceneManager.UnloadSceneAsync(GameScene.Name);
            Assert.IsTrue(VoxelWorld.Instance == null, "no world without its scene");

            yield return GameScene.EnsureLoaded();
            Assert.AreEqual(GameScene.Name, SceneManager.GetActiveScene().name);
            Assert.IsFalse(menu.isLoaded, "in place of the other scene");
            VoxelWorld world = VoxelWorld.Instance;
            Assert.IsNotNull(world.Settings, "the world is there at once");
            yield return GameScene.EnsureLoaded();
            Assert.AreSame(world, VoxelWorld.Instance, "a loaded game scene stays");
        }

        [UnityTest]
        public IEnumerator StartProbe_TimesThePartsInTheirOrder(){
            yield return AtRest();
            VoxelWorld old = VoxelWorld.Instance;
            WorldStartProbe.Row row = new();
            yield return WorldStartProbe.Restart(row);
            Assert.IsNull(row.Problem);
            Assert.IsTrue(old == null && VoxelWorld.Instance, "a new world");
            double[] parts = { 0d, row.Scene, row.Voxels, row.Textures, row.World, row.FirstFrame, row.Ground, row.Free, row.Built };
            CollectionAssert.IsOrdered(parts, string.Join(", ", parts));
            Assert.Greater(row.Scene, 0d);
            Assert.Greater(row.World, row.Scene);
            Assert.Greater(row.Built, row.Free, "the world goes on building after the player is free");
            Assert.Greater(row.LongestFrame, 0d);
        }

        /// <summary>The scene goes only while no job of its world runs.</summary>
        private static IEnumerator AtRest(){
            yield return PlayModeFixtures.LoadGameScene();
            float deadline = Time.realtimeSinceStartup + 120f;
            while (!PlayModeFixtures.SchedulerSleeping()){
                Assert.Less(Time.realtimeSinceStartup, deadline, "the world is built");
                yield return null;
            }
        }
    }
}
