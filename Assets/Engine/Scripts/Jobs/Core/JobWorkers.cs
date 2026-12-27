using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.Jobs.Core{
    /// <summary>
    ///     How many of Unity's worker threads run jobs while a world is loaded (DEC-1131, AD-388). Unity has one per
    ///     logical processor beside the main thread. When a data and a light batch keep all of them busy, the main thread,
    ///     the render thread and the graphics driver's threads share processors with them, and the frame waits. The number
    ///     holds for every job in the process, so it is put back when the world ends.
    /// </summary>
    internal static class JobWorkers{
        private static int _before; // the number to put back; 0 while nothing was changed

        /// <summary>
        ///     The workers this processor has without a limit: <see cref="JobsUtility.JobWorkerMaximumCount" /> is smaller
        ///     when <c>-job-worker-count</c> set it.
        /// </summary>
        internal static int Most => math.max(JobsUtility.JobWorkerMaximumCount, SystemInfo.processorCount - 1);

        /// <summary>
        ///     Workers to use out of <paramref name="most" /> when <paramref name="free" /> processors are to stay free: at
        ///     most a quarter of the workers is given up, so a processor with few threads still builds the world quickly.
        ///     With 2 free: 15 workers give 13, 11 give 9, 7 give 6, 3 stay 3.
        /// </summary>
        internal static int CountFor(int most, int free){
            return most - math.clamp(free, 0, most / 4);
        }

        /// <summary>
        ///     Keeps <paramref name="free" /> processors free of jobs until <see cref="PutBack" />. A number of workers that
        ///     already leaves as many free (<c>-job-worker-count</c>) stays.
        /// </summary>
        internal static void LeaveFree(int free){
            PutBack();
            int count = CountFor(Most, free);
            if (JobsUtility.JobWorkerCount <= count) return;
            _before = JobsUtility.JobWorkerCount;
            JobsUtility.JobWorkerCount = count;
        }

        /// <summary>Gives the workers back that <see cref="LeaveFree" /> took; does nothing without it.</summary>
        internal static void PutBack(){
            if (_before == 0) return;
            JobsUtility.JobWorkerCount = _before;
            _before = 0;
        }

#if UNITY_EDITOR
        /// <summary>Scripts compiled in Play mode end the world without its OnDestroy and forget the number.</summary>
        [UnityEditor.InitializeOnLoadMethod]
        private static void PutBackBeforeReload(){
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += PutBack;
        }
#endif
    }
}
