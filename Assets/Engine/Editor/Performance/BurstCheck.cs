using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;

namespace Engine.Editor.Performance{
    /// <summary>
    ///     Tells whether jobs run as Burst code. A Burst compile error in any job or direct-call method is only logged and
    ///     leaves every job of the Editor managed: about 25 times slower, with the same results.
    /// </summary>
    public static class BurstCheck{
        /// <summary>Runs a small job and reads which code it ran as. Main thread only.</summary>
        public static bool JobsRunCompiled(){
            if (!BurstCompiler.IsEnabled) return false;
            using NativeArray<int> compiled = new(1, Allocator.TempJob);
            new Probe{ Compiled = compiled }.Run();
            return compiled[0] == 1;
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct Probe : IJob{
            public NativeArray<int> Compiled;

            public void Execute(){
                Compiled[0] = 1;
                Managed(ref Compiled);
            }

            [BurstDiscard]
            private static void Managed(ref NativeArray<int> compiled){
                compiled[0] = 0;
            }
        }
    }
}
