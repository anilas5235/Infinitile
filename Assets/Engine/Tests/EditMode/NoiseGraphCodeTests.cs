using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.WorldGen.Graph;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Tests.EditMode.NoiseGraphTestKit;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Generated graph code: the committed files are what the generator makes, the code gives the interpreter's
    ///     values bit for bit (every operation, 2D and 3D, both cell heights) and any other graph runs in the
    ///     interpreter.
    /// </summary>
    [Category(TestAreas.Terrain)]
    public class NoiseGraphCodeTests{
        private const string TestCodePath = "Assets/Engine/Tests/EditMode/NoiseGraphTestCode.cs";

        private static readonly int2[] Origins ={ new(0, 0), new(-736, -32), new(12800, 9600) };
        private static readonly uint[] Seeds ={ 1u, 0xDEADBEEFu };

        /// <summary>
        ///     Every operation a program can hold: noises 2D and 3D (simplex, fBm, ridged, shifted on each axis, by a
        ///     node and by a constant), the constant forms of the arithmetic, the unary kernels, clamp, smoothstep,
        ///     range choice, lerp, y gradient, cubic and linear splines with node values, markers of both cell heights,
        ///     a per-column output and a noise in the voxel program, the feature input channels (lattice, per column and
        ///     through the lattice into the voxel program) and a placement output (a cut point program).
        /// </summary>
        internal static GraphBuilder AllOperations(){
            return new GraphBuilder()
                .Noise("base", NoiseKind.Simplex2, 1, 300f)
                .Noise("detail", NoiseKind.Simplex2, 3, 180f)
                .Noise("ridges", NoiseKind.Simplex2, 2, 240f)
                .Noise("volume", NoiseKind.Simplex3, 2, 60f, 30f)
                .Noise("folds", NoiseKind.Simplex3, 2, 80f, 20f)
                .Noise("grain", NoiseKind.Simplex3, 1, 24f)
                .Node("warped", Op("shift", ("in", Noise("fbm", "detail")), ("x", Op("mul", ("a", Noise("simplex2", "base")), ("b", 40.0))), ("z", 17.5)))
                .Node("ridge", Noise("ridged", "ridges"))
                .Node("k1", Op("add", ("a", "warped"), ("b", 0.25)))
                .Node("k2", Op("sub", ("a", "k1"), ("b", 0.5)))
                .Node("k3", Op("sub", ("a", 0.75), ("b", "k2")))
                .Node("k4", Op("mul", ("a", "k3"), ("b", 3.0)))
                .Node("k5", Op("min", ("a", "k4"), ("b", 0.9)))
                .Node("k6", Op("max", ("a", "k5"), ("b", -0.9)))
                .Node("u1", Op("abs", ("in", "warped")))
                .Node("u2", Op("neg", ("in", "u1")))
                .Node("u3", Op("square", ("in", "k6")))
                .Node("u4", Op("cube", ("in", "warped")))
                .Node("u5", Op("half_negative", ("in", "warped")))
                .Node("u6", Op("quarter_negative", ("in", "warped")))
                .Node("u7", Op("soft_clamp", ("in", Op("mul", ("a", "warped"), ("b", 2.5)))))
                .Node("clamped", Op("clamp", ("in", "ridge"), ("min", 0.2), ("max", 0.8)))
                .Node("smooth", Op("smoothstep", ("in", "warped"), ("from", -0.3), ("to", 0.6)))
                .Node("choice", Op("range_choice", ("in", "warped"), ("inRange", "u3"), ("outRange", "u4"), ("min", -0.2), ("max", 0.3)))
                .Node("mix", Op("lerp", ("t", "smooth"), ("a", 0.25), ("b", "ridge")))
                .Node("curve", Spline("warped", false, Point(-1, -0.5, 0.3), Point(0, "u7"), Point(0.5, 0.2, -1), Point(1, 0.8)))
                .Node("steps", Spline("ridge", true, Point(0, 0.0), Point(0.5, "clamped"), Point(1, 1.0)))
                .Node("flat_sum", Op("add", ("a", Op("add", ("a", Op("add", ("a", "k6"), ("b", "u2"))), ("b", Op("add", ("a", "u5"), ("b", "u6"))))),
                    ("b", Op("add", ("a", Op("add", ("a", "choice"), ("b", "mix"))), ("b", Op("add", ("a", "curve"), ("b", "steps")))))))
                .Node("surface", Op("add", ("a", Op("add", ("a", 64.0), ("b", Op("mul", ("a", "curve"), ("b", 40.0))))),
                    ("b", Op("mul", ("a", Op("feature", ("channel", "weight"))), ("b", 10.0)))))
                .Node("density_in", Op("add", ("a", Op("mul", ("a", Op("sub", ("a", "surface"), ("b", "y"))), ("b", 1.0 / 64.0))),
                    ("b", Op("mul", ("a", Op("shift", ("in", Noise("fbm", "volume")), ("y", Op("mul", ("a", "warped"), ("b", 12.0))))), ("b", 0.5)))))
                .Node("density", Op("interpolated", ("in", "density_in"), ("cellHeight", 8.0)))
                .Node("cave_in", Op("add", ("a", Noise("ridged", "folds")),
                    ("b", Op("y_gradient", ("fromY", 0.0), ("toY", 96.0), ("fromValue", -0.4), ("toValue", 0.3)))))
                .Node("cave", Op("interpolated", ("in", "cave_in"), ("cellHeight", 4.0)))
                .Output("flat", "flat_sum")
                .Output("u1", "u1")
                .Output("fed", Op("add", ("a", "k1"), ("b", Op("min", ("a", Op("feature", ("channel", "land"))), ("b", 1.0)))))
                .Output("ribbon", new Dictionary<string, object>{ ["node"] = Op("mul", ("a", Op("feature", ("channel", "ribbon"))), ("b", 2.0)), ["perColumn"] = true })
                .Output("placed", new Dictionary<string, object>{ ["node"] = "k6", ["placement"] = true })
                .Output("surface", new Dictionary<string, object>{ ["node"] = "surface", ["perColumn"] = true })
                .Output("density", Op("soft_clamp", ("in", "density")))
                .Output("cave", Op("min", ("a", "cave"), ("b", Op("max", ("a", "density"), ("b", Op("mul", ("a", Op("sub", ("a", "y"), ("b", "surface"))), ("b", -0.05)))))))
                .Output("grain", Op("add", ("a", "density"), ("b", Op("mul", ("a", Noise("simplex3", "grain")), ("b", 0.1)))));
        }

        /// <summary>The generated code of the test graphs, as the committed test file must hold it.</summary>
        private static string GenerateTestCode(){
            using CompiledNoiseGraph all = CompileOrFail(AllOperations().Graph);
            using CompiledNoiseGraph caves = CompileOrFail(NoiseGraphEquivalenceTests.TerrainCaves().Graph);
            return NoiseGraphCodeGenerator.Generate("Engine.Tests.EditMode", "the noise graph code tests", ("AllOperationsGraphCode", all),
                ("TerrainCavesGraphCode", caves));
        }

        private static void AssertUpToDate(string path, string expected, string how){
            if (!NoiseGraphCodeGenerator.IsUpToDate(path, expected, out string fresh))
                Assert.Fail($"{path} is out of date: {how} (the generated text is in {fresh}).");
        }

        private static void AssertSame(NativeArray<float> interpreted, NativeArray<float> generated, string what){
            Assert.AreEqual(interpreted.Length, generated.Length, what);
            for (int i = 0; i < interpreted.Length; i++)
                if (BitConverter.SingleToInt32Bits(interpreted[i]) != BitConverter.SingleToInt32Bits(generated[i]))
                    Assert.Fail($"{what}[{i}]: interpreter {interpreted[i]:R}, generated {generated[i]:R}");
        }

        private static void AssertSameRegion(GraphRegionResult interpreted, GraphRegionResult generated, string label){
            AssertSame(interpreted.Lattice, generated.Lattice, $"{label} lattice");
            AssertSame(interpreted.Columns, generated.Columns, $"{label} columns");
            AssertSame(interpreted.Columns2D, generated.Columns2D, $"{label} interpolated columns");
            AssertSame(interpreted.Corners, generated.Corners, $"{label} corners");
            AssertSame(interpreted.Voxels, generated.Voxels, $"{label} voxels");
            Assert.AreEqual(interpreted.Counters.ToString(), generated.Counters.ToString(), $"{label} work counters");
        }

        private static void CheckAgainstInterpreter<TPrograms>(CompiledNoiseGraph graph, string label) where TPrograms : struct, IGraphPrograms{
            Assert.AreEqual(graph.CodeHash, default(TPrograms).CodeHash, $"{typeof(TPrograms).Name} is out of date");
            Assert.AreEqual(graph.Sizes, default(TPrograms).Sizes, $"{typeof(TPrograms).Name} is out of date");
            foreach (int2 origin in Origins)
            foreach (uint seed in Seeds){
                using GraphRegionResult interpreted = GraphEvaluator.EvaluateRegion(graph, seed, origin, new int2(32, 32), true, true, true);
                using GraphRegionResult generated = GraphEvaluator.EvaluateRegion<TPrograms>(graph, seed, origin, new int2(32, 32), true, true);
                AssertSameRegion(interpreted, generated, $"{label} at {origin}, seed {seed}");
            }
        }

        [Test]
        public void ShippedCode_IsUpToDate(){
            AssertUpToDate(NoiseGraphCodeGenerator.ShippedPath, NoiseGraphCodeGenerator.GenerateShipped(), "run Infinitile > Generate Noise Graph Code");
        }

        [Test]
        public void TestCode_IsUpToDate(){
            AssertUpToDate(TestCodePath, GenerateTestCode(), "replace it with the generated text");
        }

        [Test]
        public void ShippedCode_EqualsTheInterpreter_BitForBit(){
            GraphCompileResult result = ShippedNoiseGraph.Compile();
            Assert.IsTrue(result.Succeeded, string.Join("\n", result.Messages));
            using CompiledNoiseGraph graph = result.Graph;
            Assert.IsTrue(GraphEvaluator.HasGeneratedCode(graph), "The shipped graph should run as generated code.");
            foreach (int2 origin in Origins)
            foreach (uint seed in Seeds){
                using GraphRegionResult interpreted = GraphEvaluator.EvaluateRegion(graph, seed, origin, new int2(32, 32), true, true, true);
                using GraphRegionResult generated = GraphEvaluator.EvaluateRegion(graph, seed, origin, new int2(32, 32), true, true);
                AssertSameRegion(interpreted, generated, $"shipped graph at {origin}, seed {seed}");
            }
        }

        [Test]
        public void AllOperations_GeneratedCodeEqualsTheInterpreter_BitForBit(){
            using CompiledNoiseGraph graph = CompileOrFail(AllOperations().Graph);
            CollectionAssert.IsSupersetOf(graph.Programs.Select(p => p.Stage),
                new[]{ GraphStage.Lattice, GraphStage.Column, GraphStage.Corner, GraphStage.Voxel, GraphStage.Point });
            CheckAgainstInterpreter<AllOperationsGraphCode>(graph, "all operations");
        }

        /// <summary>
        ///     The feature input rows (AD-148) as a chunk fills them: the lattice, column and placement programs of the
        ///     generated code read the same channel values as the interpreter, bit for bit, at values inside each channel's bounds.
        /// </summary>
        [Test]
        public unsafe void FeatureInputs_GeneratedCodeEqualsTheInterpreter_WithFilledRows(){
            using CompiledNoiseGraph graph = CompileOrFail(AllOperations().Graph);
            GraphData data = graph.Data;
            Assert.GreaterOrEqual(data.PlacementProgram, 0, "the placement output gives a cut point program");
            GraphCode code = GraphCode.Of(data);
            const int lanes = GraphLimits.MaxLanes;
            int floats = GraphInterpreter.RegisterFloats;
            float* a = (float*)UnsafeUtility.Malloc(floats * sizeof(float), 64, Allocator.Temp);
            float* b = (float*)UnsafeUtility.Malloc(floats * sizeof(float), 64, Allocator.Temp);
            float* scratch = (float*)UnsafeUtility.Malloc(GraphInterpreter.ScratchFloats * sizeof(float), 64, Allocator.Temp);
            try{
                Unity.Mathematics.Random random = new(12345u);
                foreach (int program in new[]{ data.LatticeProgram, data.ColumnProgram, data.PlacementProgram }){
                    Assert.GreaterOrEqual(program, 0);
                    GraphInterpreter.ClearRegisters(a);
                    for (int i = 0; i < lanes; i++){
                        a[i] = 4 * random.NextInt(-4000, 4000);
                        a[2 * lanes + i] = 4 * random.NextInt(-4000, 4000);
                        for (int k = 0; k < GraphInputs.Count; k++){
                            GraphBounds bounds = GraphInputs.Bounds(k);
                            a[(GraphLimits.InputRow0 + k) * lanes + i] = random.NextFloat(bounds.Min, bounds.Max);
                        }
                    }

                    UnsafeUtility.MemCpy(b, a, floats * sizeof(float));
                    GraphWorkCounters ca = default, cb = default;
                    new InterpretedPrograms().Run(program, code, a, scratch, lanes, Seeds[1], ref ca);
                    default(AllOperationsGraphCode).Run(program, code, b, scratch, lanes, Seeds[1], ref cb);
                    GraphProgram p = code.Programs[program];
                    for (int o = 0; o < p.OutputCount; o++){
                        int register = code.Slots[p.OutputStart + o].Register;
                        for (int i = 0; i < lanes; i++)
                            Assert.AreEqual(BitConverter.SingleToInt32Bits(a[register * lanes + i]), BitConverter.SingleToInt32Bits(b[register * lanes + i]),
                                $"program {program} output {o} lane {i}");
                    }
                }
            }
            finally{
                UnsafeUtility.Free(a, Allocator.Temp);
                UnsafeUtility.Free(b, Allocator.Temp);
                UnsafeUtility.Free(scratch, Allocator.Temp);
            }
        }

        /// <summary>
        ///     The shipped graph with every feature channel filled (random values within each channel's bound, on 10⁵
        ///     lattice columns): every lattice output stays inside its static bound (the interval rules, AD-148), and the
        ///     generated code gives the interpreter's bits on a sample of the batches.
        /// </summary>
        [Test]
        [SlowTest]
        public unsafe void ShippedCode_WithFilledRows_EqualsTheInterpreterAndKeepsItsStaticBounds(){
            GraphCompileResult result = ShippedNoiseGraph.Compile();
            Assert.IsTrue(result.Succeeded, string.Join("\n", result.Messages));
            using CompiledNoiseGraph graph = result.Graph;
            GraphData data = graph.Data;
            GraphCode code = GraphCode.Of(data);
            GraphProgram p = code.Programs[data.LatticeProgram];
            // The bound of each lattice value, from the outputs that name it.
            Dictionary<int, GraphBounds> bounds = new();
            foreach (GraphOutputInfo o in graph.Outputs)
                if (!o.BoundOnly && !o.Is3D && o.LatticeValue >= 0)
                    bounds[o.LatticeValue] = o.Bounds;
            const int lanes = GraphLimits.MaxLanes, batches = 100000 / lanes + 1, compareEvery = 32;
            int floats = GraphInterpreter.RegisterFloats;
            float* a = (float*)UnsafeUtility.Malloc(floats * sizeof(float), 64, Allocator.Temp);
            float* b = (float*)UnsafeUtility.Malloc(floats * sizeof(float), 64, Allocator.Temp);
            float* scratch = (float*)UnsafeUtility.Malloc(GraphInterpreter.ScratchFloats * sizeof(float), 64, Allocator.Temp);
            try{
                Unity.Mathematics.Random random = new(4242u);
                int checkedValues = 0;
                for (int batch = 0; batch < batches; batch++){
                    GraphInterpreter.ClearRegisters(a);
                    for (int i = 0; i < lanes; i++){
                        a[i] = 4 * random.NextInt(-50000, 50000);
                        a[2 * lanes + i] = 4 * random.NextInt(-50000, 50000);
                        for (int k = 0; k < GraphInputs.Count; k++){
                            GraphBounds c = GraphInputs.Bounds(k);
                            // Mostly inside, sometimes exactly on an end of the bound.
                            float v = random.NextFloat(c.Min, c.Max);
                            int end = random.NextInt(8);
                            a[(GraphLimits.InputRow0 + k) * lanes + i] = end == 0 ? c.Min : end == 1 ? c.Max : v;
                        }
                    }

                    bool compare = batch % compareEvery == 0;
                    if (compare) UnsafeUtility.MemCpy(b, a, floats * sizeof(float));
                    GraphWorkCounters cb = default, ca = default;
                    default(ShippedNoiseGraphCode).Run(data.LatticeProgram, code, a, scratch, lanes, Seeds[0], ref ca);
                    if (compare) new InterpretedPrograms().Run(data.LatticeProgram, code, b, scratch, lanes, Seeds[0], ref cb);
                    for (int o = 0; o < p.OutputCount; o++){
                        GraphSlot slot = code.Slots[p.OutputStart + o];
                        bool bounded = bounds.TryGetValue(slot.Slot, out GraphBounds bound);
                        for (int i = 0; i < lanes; i++){
                            float v = a[slot.Register * lanes + i];
                            if (bounded && !(v >= bound.Min && v <= bound.Max))
                                Assert.Fail($"lattice value {slot.Slot} = {v:R} outside its bound [{bound.Min:R}, {bound.Max:R}] at ({a[i]}, {a[2 * lanes + i]})");
                            if (compare && BitConverter.SingleToInt32Bits(v) != BitConverter.SingleToInt32Bits(b[slot.Register * lanes + i]))
                                Assert.Fail($"lattice value {slot.Slot}: generated {v:R}, interpreter {b[slot.Register * lanes + i]:R}");
                            checkedValues++;
                        }
                    }
                }

                Assert.Greater(checkedValues, 100000);
            }
            finally{
                UnsafeUtility.Free(a, Allocator.Temp);
                UnsafeUtility.Free(b, Allocator.Temp);
                UnsafeUtility.Free(scratch, Allocator.Temp);
            }
        }

        /// <summary>
        ///     The cut point programs (AD-149) give every output they compute with the bits of the lattice program, so a
        ///     placement read equals the chunk's (unfeatured) lattice value.
        /// </summary>
        [Test]
        public void CutPointPrograms_EqualTheLatticeProgram(){
            GraphCompileResult result = ShippedNoiseGraph.Compile();
            Assert.IsTrue(result.Succeeded, string.Join("\n", result.Messages));
            using CompiledNoiseGraph graph = result.Graph;
            GraphData data = graph.Data;
            Assert.GreaterOrEqual(data.ProvinceProgram, 0);
            Assert.GreaterOrEqual(data.PlacementProgram, 0);
            string[] placed = graph.Outputs.Where(o => o.Placement).Select(o => o.Name).ToArray();
            CollectionAssert.IsSupersetOf(placed, new[]{ GraphOutputs.ContinentalnessUnlifted, GraphOutputs.SurfaceUnfeatured, GraphOutputs.ProvinceA });
            Assert.IsTrue(graph.Output(GraphOutputs.Continentalness).DependsOnInput, "C is lifted");
            Assert.IsFalse(graph.Output(GraphOutputs.ContinentalnessUnlifted).DependsOnInput);
            Assert.IsTrue(graph.Programs[data.PlacementProgram].Instructions < graph.Programs[data.LatticeProgram].Instructions,
                "the placement program is a cut of the lattice program");
            Unity.Mathematics.Random random = new(777u);
            int2[] points = Enumerable.Range(0, 300).Select(_ => 4 * random.NextInt2(-20000, 20000)).ToArray();
            int[] slots = GraphPoints.Slots(graph, placed);
            foreach (int program in new[]{ data.ProvinceProgram, data.PlacementProgram }){
                float[] cut = GraphEvaluator.SamplePoints(graph, Seeds[0], points, placed, out _, program);
                float[] full = GraphEvaluator.SamplePoints(graph, Seeds[0], points, placed, out _);
                for (int i = 0; i < points.Length; i++)
                for (int k = 0; k < slots.Length; k++){
                    float c = cut[i * slots.Length + k];
                    if (float.IsNaN(c)) continue; // not computed by this program
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(full[i * slots.Length + k]), BitConverter.SingleToInt32Bits(c), $"{placed[k]} at {points[i]}");
                }
            }
        }

        /// <summary>
        ///     The programs a chunk runs: the chunk program gives every value but the per-column outputs' with the bits of the
        ///     lattice program, and with filled feature rows the featured program also gives the unfeatured surface with the bits
        ///     of a read with neutral rows, in the interpreter and in the generated code.
        /// </summary>
        [Test]
        public unsafe void ChunkPrograms_EqualTheLatticeProgram_AndCarryTheUnfeaturedSurface(){
            GraphCompileResult result = ShippedNoiseGraph.Compile();
            Assert.IsTrue(result.Succeeded, string.Join("\n", result.Messages));
            using CompiledNoiseGraph graph = result.Graph;
            GraphData data = graph.Data;
            GraphCode code = GraphCode.Of(data);
            Assert.AreNotEqual(data.LatticeProgram, data.ChunkProgram, "the per-column outputs leave the chunk's program");
            Assert.GreaterOrEqual(data.FeaturedProgram, 0);
            Assert.Less(graph.Programs[data.ChunkProgram].Instructions, graph.Programs[data.LatticeProgram].Instructions);
            foreach (GraphOutputInfo o in graph.Outputs)
                if (o.LatticeValue >= 0)
                    Assert.AreEqual(o.InChunkLattice, GraphPoints.WritesSlot(code, data.ChunkProgram, o.LatticeValue), o.Name);
            int surface = graph.Output(GraphOutputs.SurfaceUnfeatured).LatticeValue;
            const int lanes = GraphLimits.MaxLanes;
            int floats = GraphInterpreter.RegisterFloats;
            float* full = (float*)UnsafeUtility.Malloc(floats * sizeof(float), 64, Allocator.Temp);
            float* cut = (float*)UnsafeUtility.Malloc(floats * sizeof(float), 64, Allocator.Temp);
            float* neutral = (float*)UnsafeUtility.Malloc(floats * sizeof(float), 64, Allocator.Temp);
            float* scratch = (float*)UnsafeUtility.Malloc(GraphInterpreter.ScratchFloats * sizeof(float), 64, Allocator.Temp);
            GraphWorkCounters counters = default;
            int Register(int program, int slot){
                GraphProgram p = data.Programs[program];
                for (int o = 0; o < p.OutputCount; o++)
                    if (data.Slots[p.OutputStart + o].Slot == slot)
                        return data.Slots[p.OutputStart + o].Register;
                return -1;
            }

            try{
                Unity.Mathematics.Random random = new(99u);
                int moved = 0;
                for (int batch = 0; batch < 24; batch++){
                    GraphInterpreter.ClearRegisters(full);
                    for (int i = 0; i < lanes; i++){
                        full[i] = 4 * random.NextInt(-8000, 8000);
                        full[2 * lanes + i] = 4 * random.NextInt(-8000, 8000);
                    }

                    UnsafeUtility.MemCpy(neutral, full, floats * sizeof(float));
                    for (int k = 0; k < GraphInputs.Count; k++){
                        if (k == GraphInputs.Slope) continue;
                        GraphBounds bounds = GraphInputs.Bounds(k);
                        for (int i = 0; i < lanes; i++) full[(GraphLimits.InputRow0 + k) * lanes + i] = random.NextFloat(bounds.Min, bounds.Max);
                    }

                    bool interpret = batch % 4 == 0;
                    foreach (int program in new[]{ data.ChunkProgram, data.FeaturedProgram }){
                        float* reference = (float*)UnsafeUtility.Malloc(floats * sizeof(float), 64, Allocator.Temp);
                        UnsafeUtility.MemCpy(reference, full, floats * sizeof(float));
                        UnsafeUtility.MemCpy(cut, full, floats * sizeof(float));
                        default(ShippedNoiseGraphCode).Run(data.LatticeProgram, code, reference, scratch, lanes, Seeds[0], ref counters);
                        if (interpret) new InterpretedPrograms().Run(program, code, cut, scratch, lanes, Seeds[0], ref counters);
                        else default(ShippedNoiseGraphCode).Run(program, code, cut, scratch, lanes, Seeds[0], ref counters);
                        for (int v = 0; v < data.LatticeValueCount; v++){
                            int from = Register(program, v), to = Register(data.LatticeProgram, v);
                            if (from < 0) continue;
                            for (int i = 0; i < lanes; i++)
                                Assert.AreEqual(BitConverter.SingleToInt32Bits(reference[to * lanes + i]), BitConverter.SingleToInt32Bits(cut[from * lanes + i]),
                                    $"program {program}, lattice value {v}, lane {i}");
                        }

                        if (program == data.FeaturedProgram){
                            float* bare = (float*)UnsafeUtility.Malloc(floats * sizeof(float), 64, Allocator.Temp);
                            UnsafeUtility.MemCpy(bare, neutral, floats * sizeof(float));
                            default(ShippedNoiseGraphCode).Run(data.LatticeProgram, code, bare, scratch, lanes, Seeds[0], ref counters);
                            int from = Register(program, data.NeutralSurface), to = Register(data.LatticeProgram, surface);
                            Assert.GreaterOrEqual(from, 0);
                            for (int i = 0; i < lanes; i++){
                                Assert.AreEqual(BitConverter.SingleToInt32Bits(bare[to * lanes + i]), BitConverter.SingleToInt32Bits(cut[from * lanes + i]),
                                    $"unfeatured surface, lane {i}");
                                if (reference[to * lanes + i] != bare[to * lanes + i]) moved++;
                            }

                            UnsafeUtility.Free(bare, Allocator.Temp);
                        }

                        UnsafeUtility.Free(reference, Allocator.Temp);
                    }
                }

                Assert.Greater(moved, 1000, "the features move the surface, so the two differ");
            }
            finally{
                UnsafeUtility.Free(full, Allocator.Temp);
                UnsafeUtility.Free(cut, Allocator.Temp);
                UnsafeUtility.Free(neutral, Allocator.Temp);
                UnsafeUtility.Free(scratch, Allocator.Temp);
            }
        }

        [Test]
        public void TerrainCaves_GeneratedCodeEqualsTheInterpreter_BitForBit(){
            using CompiledNoiseGraph graph = CompileOrFail(NoiseGraphEquivalenceTests.TerrainCaves().Graph);
            CheckAgainstInterpreter<TerrainCavesGraphCode>(graph, "terrain and caves");
        }

        [Test]
        public void ChangedGraph_RunsInTheInterpreter(){
            GraphCompileResult shipped = ShippedNoiseGraph.Compile();
            Assert.IsTrue(shipped.Succeeded, string.Join("\n", shipped.Messages));
            using CompiledNoiseGraph graph = shipped.Graph;

            NoiseGraph edited = NoiseGraphJson.Parse(ShippedNoiseGraph.LoadJson());
            NoiseDefinition noise = edited.Noises.Values.First();
            noise.Amplitude *= 0.5f;
            GraphCompileResult changed = GraphCompiler.Compile(edited, "edited.json");
            Assert.IsTrue(changed.Succeeded, string.Join("\n", changed.Messages));
            using CompiledNoiseGraph other = changed.Graph;

            Assert.AreNotEqual(graph.CodeHash, other.CodeHash);
            Assert.IsTrue(GraphEvaluator.HasGeneratedCode(graph));
            Assert.IsFalse(GraphEvaluator.HasGeneratedCode(other));
            Assert.IsNull(Engine.Scripts.Jobs.Chunk.ChunkScheduler.NoiseCodeWarning(graph), "no warning while the code fits");
            StringAssert.Contains("does not fit", Engine.Scripts.Jobs.Chunk.ChunkScheduler.NoiseCodeWarning(other));
            Assert.Throws<ArgumentException>(() => GraphEvaluator.EvaluateRegion<ShippedNoiseGraphCode>(other, 1u, int2.zero, new int2(16, 16), false));
        }

        /// <summary>Claims the shipped graph's code hash with other table sizes, as a graph with a colliding hash would.</summary>
        private unsafe struct CollidingPrograms : IGraphPrograms{
            public ulong CodeHash => default(ShippedNoiseGraphCode).CodeHash;
            public GraphTableSizes Sizes => new(1, 1, 1, 1, 1, 0, 0);

            public void Run(int program, in GraphCode code, float* registers, float* scratch, int lanes, uint seed, ref GraphWorkCounters counters){
                code.Run(code.Programs[program], registers, scratch, lanes, seed, ref counters);
            }
        }

        [Test]
        public void SameHashWithOtherTableSizes_RunsNoGeneratedCode(){
            GraphCompileResult shipped = ShippedNoiseGraph.Compile();
            Assert.IsTrue(shipped.Succeeded, string.Join("\n", shipped.Messages));
            using CompiledNoiseGraph graph = shipped.Graph;
            Assert.AreEqual(default(ShippedNoiseGraphCode).Sizes, graph.Sizes);
            Assert.IsTrue(GraphEvaluator.Fits<ShippedNoiseGraphCode>(graph));
            Assert.IsFalse(GraphEvaluator.Fits<CollidingPrograms>(graph));
            Assert.Throws<ArgumentException>(() => GraphEvaluator.EvaluateRegion<CollidingPrograms>(graph, 1u, int2.zero, new int2(16, 16), false));
        }

        [Test]
        public void CodeHash_IsStableAcrossCompiles(){
            using CompiledNoiseGraph a = CompileOrFail(AllOperations().Graph), b = CompileOrFail(AllOperations().Graph);
            Assert.AreEqual(a.CodeHash, b.CodeHash);
            Assert.AreNotEqual(0UL, a.CodeHash);
        }
    }
}
