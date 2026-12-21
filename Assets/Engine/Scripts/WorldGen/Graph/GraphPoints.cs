using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Graph{
    /// <summary>
    ///     The point program (WorldGen v2 §10.11, AD-61, AD-89): the graph's lattice program on any list of
    ///     lattice-snapped columns (x and z multiples of <see cref="GraphLimits.LatticeStride" />), returning any set of
    ///     lattice outputs per point. A point's values equal the chunk's lattice values at that column bit for bit, so the
    ///     datum samples, the feature candidates and the aquifer probes see what the chunk sees. One code path for every
    ///     caller: <see cref="Run{TPrograms}" /> inside a chunk job, <see cref="GraphPointJob" /> and
    ///     <see cref="GraphEvaluator.SamplePoints(CompiledNoiseGraph, uint, int2[], string[], out GraphWorkCounters)" /> for tools and tests.
    /// </summary>
    public static unsafe class GraphPoints{
        public const int Stride = GraphLimits.LatticeStride;

        /// <summary>True when <paramref name="column" /> lies on the lattice (both coordinates multiples of the stride).</summary>
        public static bool IsSnapped(int2 column){
            return (column.x & (Stride - 1)) == 0 && (column.y & (Stride - 1)) == 0;
        }

        /// <summary>The lattice column nearest to <paramref name="position" /> (x, z); halves round up.</summary>
        public static int2 Snap(float2 position){
            return (int2)math.floor(position / Stride + 0.5f) * Stride;
        }

        /// <summary>
        ///     Runs program <paramref name="latticeProgram" /> (the lattice program, or a point program cut from it, AD-149)
        ///     at <paramref name="count" /> columns and writes <c>values[point · slotCount + k]</c> = lattice value
        ///     <c>slots[k]</c> (NaN for a slot the program does not write). The feature channels hold their neutral values:
        ///     a point read sees the world without features (AD-202). The registers and scratch are the caller's (<see cref="GraphInterpreter.RegisterFloats" />,
        ///     <see cref="GraphInterpreter.ScratchFloats" />); a chunk job passes its own after P1.
        /// </summary>
        internal static void Run<TPrograms>(TPrograms programs, in GraphCode code, int latticeProgram, uint seed, int2* points, int count, int* slots,
            int slotCount, float* values, float* registers, float* scratch, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (count <= 0 || slotCount <= 0) return;
            if (latticeProgram < 0){
                for (int i = 0; i < count * slotCount; i++) values[i] = float.NaN;
                return;
            }

            const int lanes = GraphLimits.MaxLanes;
            GraphProgram program = code.Programs[latticeProgram];
            for (int p0 = 0; p0 < count; p0 += lanes){
                int n = math.min(lanes, count - p0);
                int padded = (n + 3) & ~3;
                for (int i = 0; i < padded; i++){
                    int2 p = points[p0 + math.min(i, n - 1)];
                    registers[i] = p.x;
                    registers[lanes + i] = 0f;
                    registers[2 * lanes + i] = p.y;
                }

                programs.Run(latticeProgram, code, registers, scratch, n, seed, ref counters);
                for (int k = 0; k < slotCount; k++){
                    int register = -1;
                    for (int o = 0; o < program.OutputCount; o++){
                        GraphSlot s = code.Slots[program.OutputStart + o];
                        if (s.Slot == slots[k]) register = s.Register;
                    }

                    float* to = values + (long)p0 * slotCount + k;
                    if (register < 0){
                        for (int i = 0; i < n; i++) to[(long)i * slotCount] = float.NaN;
                        continue;
                    }

                    float* row = registers + register * lanes;
                    for (int i = 0; i < n; i++) to[(long)i * slotCount] = row[i];
                }

                counters.LatticePoints += n;
            }
        }

        /// <summary>Whether program <paramref name="program" /> reads input channel <paramref name="channel" />.</summary>
        public static bool ReadsInput(in GraphData d, int program, int channel){
            if (program < 0) return false;
            GraphProgram p = d.Programs[program];
            for (int i = 0; i < p.InstructionCount; i++){
                GraphInstruction ins = d.Instructions[p.InstructionStart + i];
                if (ins.Op == GraphOp.Input && ins.Aux == channel) return true;
            }

            return false;
        }

        /// <summary>
        ///     The lattice slot the slope channel (<see cref="GraphInputs.Slope" />, AD-266) is read from: the unfeatured
        ///     surface's, −1 when the lattice program does not read the channel or the graph has no such output.
        /// </summary>
        public static int SlopeSource(CompiledNoiseGraph graph){
            if (!ReadsInput(graph.Data, graph.Data.LatticeProgram, GraphInputs.Slope)) return -1;
            return graph.Output(GraphOutputs.SurfaceUnfeatured) is{ BoundOnly: false, Is3D: false, LatticeValue: >= 0 } o ? o.LatticeValue : -1;
        }

        /// <summary>
        ///     The slope channel on <paramref name="lx" /> × <paramref name="lz" /> lattice points from <paramref name="origin" />
        ///     (a multiple of 4): lattice slot <paramref name="slot" /> (the unfeatured surface) read at the points and one ring
        ///     round them, with the placement's point program when it writes the slot (the same values as every other read),
        ///     then per point (|s(x + 4) − s(x − 4)| + |s(z + 4) − s(z − 4)|) / 8 into <paramref name="slope" />[z · lx + x].
        ///     <paramref name="points" /> and <paramref name="surface" /> hold (lx + 2) · (lz + 2) entries. Leaves the input rows neutral.
        /// </summary>
        internal static void SurfaceSlope<TPrograms>(TPrograms programs, in GraphCode code, in GraphData graph, int slot, uint seed, int2 origin, int lx,
            int lz, int2* points, float* surface, float* slope, float* registers, float* scratch, ref GraphWorkCounters counters)
            where TPrograms : struct, IGraphPrograms{
            int rx = lx + 2, rz = lz + 2;
            for (int z = 0; z < rz; z++)
            for (int x = 0; x < rx; x++)
                points[z * rx + x] = origin + Stride * new int2(x - 1, z - 1);
            int program = WritesSlot(code, graph.PlacementProgram, slot) ? graph.PlacementProgram : graph.LatticeProgram;
            GraphInterpreter.NeutralInputs(registers);
            Run(programs, code, program, seed, points, rx * rz, &slot, 1, surface, registers, scratch, ref counters);
            for (int z = 0; z < lz; z++)
            for (int x = 0; x < lx; x++){
                int c = (z + 1) * rx + x + 1;
                slope[z * lx + x] = (math.abs(surface[c + 1] - surface[c - 1]) + math.abs(surface[c + rx] - surface[c - rx])) * 0.125f;
            }
        }

        /// <summary>Whether program <paramref name="program" /> writes lattice slot <paramref name="slot" />.</summary>
        internal static bool WritesSlot(in GraphCode code, int program, int slot){
            if (program < 0 || slot < 0) return false;
            GraphProgram p = code.Programs[program];
            for (int o = 0; o < p.OutputCount; o++)
                if (code.Slots[p.OutputStart + o].Slot == slot)
                    return true;
            return false;
        }

        /// <summary>
        ///     The lattice slots of <paramref name="outputs" />; throws when one is not a lattice output of
        ///     <paramref name="graph" /> (missing, 3D, bound-only).
        /// </summary>
        public static int[] Slots(CompiledNoiseGraph graph, params string[] outputs){
            int[] slots = new int[outputs.Length];
            for (int k = 0; k < outputs.Length; k++){
                GraphOutputInfo o = graph.Output(outputs[k]);
                if (o is not{ BoundOnly: false, Is3D: false, LatticeValue: >= 0 })
                    throw new ArgumentException($"\"{outputs[k]}\" is not a lattice output of the graph.");
                slots[k] = o.LatticeValue;
            }

            return slots;
        }
    }

    /// <summary>
    ///     <see cref="GraphPoints.Run{TPrograms}" /> as a job, in the interpreter (bit-equal to generated code):
    ///     <see cref="Values" /> is [point][k] for the lattice slots <see cref="Slots" />.
    /// </summary>
    [BurstCompile(FloatMode = FloatMode.Strict, CompileSynchronously = true)]
    public unsafe struct GraphPointJob : IJob{
        public GraphData Graph;

        /// <summary>The program to run: the graph's lattice program, or one of its cut point programs.</summary>
        public int Program;

        public uint Seed;
        [ReadOnly] public NativeArray<int2> Points;
        [ReadOnly] public NativeArray<int> Slots;
        [WriteOnly] public NativeArray<float> Values;
        public NativeArray<GraphWorkCounters> Counters;

        public void Execute(){
            GraphWorkCounters counters = default;
            float* registers = (float*)UnsafeUtility.Malloc(GraphInterpreter.RegisterFloats * sizeof(float), 64, Allocator.Temp);
            float* scratch = (float*)UnsafeUtility.Malloc(GraphInterpreter.ScratchFloats * sizeof(float), 64, Allocator.Temp);
            GraphInterpreter.ClearRegisters(registers);
            GraphPoints.Run(new InterpretedPrograms(), GraphCode.Of(Graph), Program, Seed, (int2*)Points.GetUnsafeReadOnlyPtr(), Points.Length,
                (int*)Slots.GetUnsafeReadOnlyPtr(), Slots.Length, (float*)Values.GetUnsafePtr(), registers, scratch, ref counters);
            Counters[0] = counters;
            UnsafeUtility.Free(registers, Allocator.Temp);
            UnsafeUtility.Free(scratch, Allocator.Temp);
        }
    }
}
