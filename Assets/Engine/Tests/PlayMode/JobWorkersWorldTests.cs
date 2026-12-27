using System.Collections;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>A running world leaves worker threads free, and gives them back when it ends (DEC-1131).</summary>
    public class JobWorkersWorldTests{
        [UnityTest]
        [Timeout(120000)]
        public IEnumerator TheWorld_LeavesWorkersFree_AndGivesThemBack(){
            yield return PlayModeFixtures.LoadGameScene();
            yield return LeaveGameScene();
            int without = JobsUtility.JobWorkerMaximumCount; // not the count read here: a world that kept some would hide it
            Assert.AreEqual(without, JobsUtility.JobWorkerCount, "the world gave its workers back");

            yield return PlayModeFixtures.LoadGameScene();
            int free = VoxelWorld.Instance.Settings.Scheduler.freeWorkerThreads;
            int with = Mathf.Min(without, JobWorkers.CountFor(JobWorkers.Most, free));
            Debug.Log($"worker threads: {without} without a world, {JobsUtility.JobWorkerCount} with one");
            Assert.AreEqual(2, free, "the shipped settings");
            Assert.AreEqual(with, JobsUtility.JobWorkerCount);

            VoxelWorld first = VoxelWorld.Instance;
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(2);
            Assert.AreNotSame(first, VoxelWorld.Instance);
            Assert.AreEqual(with, JobsUtility.JobWorkerCount, "the world after it takes no more");

            yield return LeaveGameScene();
            Assert.AreEqual(without, JobsUtility.JobWorkerCount);
            yield return PlayModeFixtures.LoadGameScene();
        }

        private static IEnumerator LeaveGameScene(){
            Scene game = VoxelWorld.Instance.gameObject.scene;
            SceneManager.SetActiveScene(SceneManager.CreateScene("JobWorkersWorldTests " + Time.frameCount));
            yield return SceneManager.UnloadSceneAsync(game);
            Assert.IsTrue(VoxelWorld.Instance == null);
        }
    }
}
