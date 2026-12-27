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
            int without = JobsUtility.JobWorkerCount;

            yield return PlayModeFixtures.LoadGameScene();
            int free = VoxelWorld.Instance.Settings.Scheduler.freeWorkerThreads;
            int with = Mathf.Min(without, JobWorkers.CountFor(JobsUtility.JobWorkerMaximumCount, free));
            Debug.Log($"worker threads: {without} without a world, {JobsUtility.JobWorkerCount} with one");
            Assert.AreEqual(2, free, "the shipped settings");
            Assert.AreEqual(with, JobsUtility.JobWorkerCount);

            yield return PlayModeFixtures.LoadGameScene();
            Assert.AreEqual(with, JobsUtility.JobWorkerCount, "a second world takes no more");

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
