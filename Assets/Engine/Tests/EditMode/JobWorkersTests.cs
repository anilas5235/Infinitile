using Engine.Scripts.Jobs.Core;
using NUnit.Framework;
using Unity.Jobs.LowLevel.Unsafe;

namespace Engine.Tests.EditMode{
    /// <summary>The number of worker threads a world leaves for the rendering (DEC-1131).</summary>
    [Category(TestAreas.Engine)]
    public class JobWorkersTests{
        private int _count;

        [SetUp]
        public void SetUp(){
            JobWorkers.PutBack();
            _count = JobsUtility.JobWorkerCount;
        }

        [TearDown]
        public void TearDown(){
            JobWorkers.PutBack();
            JobsUtility.JobWorkerCount = _count;
        }

        [TestCase(15, 2, 13)]
        [TestCase(31, 2, 29)]
        [TestCase(11, 2, 9)]
        [TestCase(7, 2, 6)]
        [TestCase(5, 2, 4)]
        [TestCase(3, 2, 3)]
        [TestCase(1, 2, 1)]
        [TestCase(0, 2, 0)]
        [TestCase(15, 0, 15)]
        [TestCase(15, -1, 15)]
        [TestCase(15, 100, 12)]
        public void CountFor_GivesUpAtMostAQuarter(int most, int free, int expected){
            Assert.AreEqual(expected, JobWorkers.CountFor(most, free));
        }

        [Test]
        public void LeaveFree_HoldsUntilPutBack(){
            int most = JobsUtility.JobWorkerMaximumCount;
            int left = System.Math.Min(most, JobWorkers.CountFor(JobWorkers.Most, 2));
            JobsUtility.JobWorkerCount = most;
            JobWorkers.LeaveFree(2);
            Assert.AreEqual(left, JobsUtility.JobWorkerCount);
            JobWorkers.LeaveFree(2);
            Assert.AreEqual(left, JobsUtility.JobWorkerCount, "a second world takes no more");
            JobWorkers.PutBack();
            Assert.AreEqual(most, JobsUtility.JobWorkerCount);
            JobsUtility.JobWorkerCount = 1;
            JobWorkers.PutBack();
            Assert.AreEqual(1, JobsUtility.JobWorkerCount, "nothing left to put back");
        }

        [Test]
        public void LeaveFree_KeepsASmallerNumber(){
            JobsUtility.JobWorkerCount = 1;
            JobWorkers.LeaveFree(2);
            Assert.AreEqual(1, JobsUtility.JobWorkerCount);
            JobWorkers.PutBack();
            Assert.AreEqual(1, JobsUtility.JobWorkerCount);
        }
    }
}
