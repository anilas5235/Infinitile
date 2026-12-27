using NUnit.Framework;
using Unity.Burst;

namespace Engine.Tests.Performance{
    /// <summary>
    ///     Compiles every job before its first run while the performance tests run. The light job is compiled in the
    ///     background otherwise: with a cold Burst cache its first row would time managed code.
    /// </summary>
    [SetUpFixture]
    internal class BurstSetup{
        private bool _before;

        [OneTimeSetUp]
        public void CompileFirst(){
            _before = BurstCompiler.Options.EnableBurstCompileSynchronously;
            BurstCompiler.Options.EnableBurstCompileSynchronously = true;
        }

        [OneTimeTearDown]
        public void Restore(){
            BurstCompiler.Options.EnableBurstCompileSynchronously = _before;
        }
    }
}
