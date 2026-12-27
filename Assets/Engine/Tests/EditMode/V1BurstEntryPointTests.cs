using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Blending;
using Engine.Scripts.WorldGen.Classify;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Height;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Burst;
using Unity.Mathematics;
using BlendWeights = Engine.Scripts.WorldGen.Blending.BlendWeights;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The Burst direct-call entry points of the v1 generator, still in the runtime. A Burst compile
    ///     error in one of them is only logged at domain reload and disables Burst for every job in the Editor, the v2
    ///     generator's included; compiling each as a function pointer surfaces it as a test failure. Kept from the v1
    ///     tests that were deleted (WorldSamplerTests, BlendingTests); delete with the v1 code.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class V1BurstEntryPointTests{
        private delegate void SampleColumnFn(int x, int z, in WorldGenConfig cfg, out ColumnSample sample);

        private delegate void SampleCachedFn(int x, int z, in WorldGenConfig cfg, in BlendCache cache, out ColumnSample sample);

        private delegate int ClassifyFn(in float2 q, in WorldGenConfig cfg);

        private delegate int ClassifyWithGridFn(in float2 q, in WorldGenConfig cfg, in ClassHeightGrid grid);

        private delegate void FillFn(ref ClassHeightGrid grid, in WorldGenConfig cfg);

        private delegate void BiomeHeightFn(in float2 p, in BlendWeights weights, in WorldGenConfig cfg,
            out float height, out float unclamped);

        [SetUp]
        public void SetUp(){
            Assert.IsTrue(BurstCompiler.IsEnabled, "Burst compilation is disabled in the Editor (Jobs > Burst)");
        }

        [Test]
        public void WorldSampler_EntryPointsCompileWithBurst(){
            Assert.IsTrue(BurstCompiler.CompileFunctionPointer<SampleColumnFn>(WorldSampler.SampleColumn).IsCreated, "SampleColumn");
            Assert.IsTrue(BurstCompiler.CompileFunctionPointer<SampleCachedFn>(WorldSampler.SampleColumn).IsCreated, "SampleColumn (cached)");
            Assert.IsTrue(BurstCompiler.CompileFunctionPointer<ClassifyFn>(WorldSampler.ClassifyAt).IsCreated, "ClassifyAt");
            Assert.IsTrue(BurstCompiler.CompileFunctionPointer<ClassifyFn>(WorldSampler.ClassifyWarpedAt).IsCreated, "ClassifyWarpedAt");
            Assert.IsTrue(BurstCompiler.CompileFunctionPointer<ClassifyWithGridFn>(WorldSampler.ClassifyAt).IsCreated, "ClassifyAt (grid)");
        }

        [Test]
        public void ClassHeightAndBiomeHeight_EntryPointsCompileWithBurst(){
            Assert.IsTrue(BurstCompiler.CompileFunctionPointer<FillFn>(ClassHeight.Fill).IsCreated, "ClassHeight.Fill");
            Assert.IsTrue(BurstCompiler.CompileFunctionPointer<BiomeHeightFn>(BiomeFirstHeight.Sample).IsCreated, "BiomeFirstHeight.Sample");
        }
    }
}
