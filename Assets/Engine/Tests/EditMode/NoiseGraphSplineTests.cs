using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.WorldGen.Graph;
using NUnit.Framework;
using Unity.Mathematics;
using static Engine.Tests.EditMode.NoiseGraphTestKit;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Monotone splines whose values are constants: the compiler stores their tangents and merges equal curves. The
    ///     direct evaluation keeps working the tangents out at every position, so it is the reference, bit for bit.
    /// </summary>
    [Category(TestAreas.Terrain)]
    public class NoiseGraphSplineTests{
        private static Dictionary<string, object> Monotone(object coordinate, params Dictionary<string, object>[] points){
            Dictionary<string, object> spline = Spline(coordinate, false, points);
            spline["interpolation"] = "monotone";
            return spline;
        }

        private static int Splines(CompiledNoiseGraph graph, int mode){
            GraphProgram lattice = graph.Tables.Programs[graph.Tables.LatticeProgram];
            return graph.Tables.Instructions.Skip(lattice.InstructionStart).Take(lattice.InstructionCount).Count(i => i.Op == GraphOp.Spline && i.C == mode);
        }

        private static void AssertBits(float compiled, float direct, string where){
            if (BitConverter.SingleToInt32Bits(compiled) != BitConverter.SingleToInt32Bits(direct))
                Assert.Fail($"{where}: compiled {compiled:R}, run-time tangents {direct:R}");
        }

        /// <summary>
        ///     A curve of 1 … 16 points with the cases of the tangent rule: steep and shallow segments side by side (the
        ///     limiter), flat segments, turning points, equal neighbours and both zeros.
        /// </summary>
        private static Dictionary<string, object>[] RandomPoints(System.Random random, out float first, out float last){
            int count = random.Next(1, GraphLimits.MaxSplinePoints + 1);
            Dictionary<string, object>[] points = new Dictionary<string, object>[count];
            double at = -1.5 + random.NextDouble(), value = random.NextDouble() * 4 - 2;
            first = (float)at;
            last = first;
            for (int k = 0; k < count; k++){
                points[k] = Point(at, value);
                last = (float)at;
                at += random.Next(4) == 0 ? 0.001 + 0.01 * random.NextDouble() : 0.02 + 0.3 * random.NextDouble();
                value = random.Next(8) switch{
                    0 => value,
                    1 => 0.0,
                    2 => -0.0,
                    3 => value + 1e-6 * random.NextDouble(),
                    4 => value + 50 * (random.NextDouble() - 0.5),
                    _ => value + random.NextDouble() - 0.3
                };
            }

            return points;
        }

        [Test]
        public void StoredTangents_EqualRunTimeTangents_OnRandomCurves(){
            const int graphs = 24, curves = 20, scale = 4096;
            System.Random random = new(4711);
            for (int g = 0; g < graphs; g++){
                GraphBuilder b = new GraphBuilder().Node("c", Op("mul", ("a", "x"), ("b", 1.0 / scale)));
                List<float2> samples = new();
                for (int s = 0; s < curves; s++){
                    b.Output($"s{s}", Monotone("c", RandomPoints(random, out float first, out float last)));
                    samples.Add(new float2(first * scale, 0f));
                    samples.Add(new float2(last * scale, 0f));
                }

                for (int i = 0; i < 1500; i++) samples.Add(new float2((float)(random.NextDouble() * 7 - 2) * scale, 0f));
                using CompiledNoiseGraph graph = CompileOrFail(b.Graph);
                Assert.AreEqual(curves, Splines(graph, SplineMode.MonotoneFixed), "every constant curve stores its tangents");
                Assert.IsTrue(graph.ReferenceSplines.All(s => s.Mode == SplineMode.Monotone), "the reference works its tangents out per position");
                float2[] points = samples.ToArray();
                float[] compiled = GraphEvaluator.SampleLattice(graph, Seed, points, out _);
                float[] direct = graph.EvaluateDirect(points.Select(p => new float3(p.x, 0f, p.y)).ToList(),
                    Enumerable.Range(0, curves).Select(s => graph.Output($"s{s}").ReferenceNode).ToList(), Seed);
                for (int s = 0; s < curves; s++){
                    GraphOutputInfo o = graph.Output($"s{s}");
                    for (int p = 0; p < points.Length; p++){
                        float v = compiled[o.LatticeValue * points.Length + p];
                        AssertBits(v, direct[p * curves + s], $"graph {g}, curve {s} at {points[p].x / scale:R}");
                        if (!o.Bounds.Contains(v)) Assert.Fail($"graph {g}, curve {s} at {points[p].x / scale:R}: {v} outside {o.Bounds}");
                    }
                }
            }
        }

        /// <summary>Every 2D output of the shipped graph over a wide area and four seeds: stored tangents and merged curves against the reference.</summary>
        [Test]
        public void ShippedGraph_EqualsTheReferenceWithRunTimeTangents(){
            using CompiledNoiseGraph graph = ShippedNoiseGraph.Compile().Graph;
            Assert.Greater(Splines(graph, SplineMode.MonotoneFixed), 0);
            Assert.IsFalse(graph.ReferenceSplines.Any(s => s.Mode == SplineMode.MonotoneFixed), "the reference works its tangents out per position");
            List<GraphOutputInfo> outputs = graph.Outputs.Where(o => !o.Is3D && !o.BoundOnly).ToList();
            System.Random random = new(11);
            foreach (uint seed in new[]{ 1u, 1337u, 20261224u, 0xDEADBEEFu }){
                float2[] points = new float2[4096];
                for (int i = 0; i < points.Length; i++){
                    float range = i % 4 == 0 ? 2e6f : 4e4f;
                    points[i] = new float2((float)(random.NextDouble() - 0.5) * range, (float)(random.NextDouble() - 0.5) * range);
                }

                float[] compiled = GraphEvaluator.SampleLattice(graph, seed, points, out _);
                float[] direct = graph.EvaluateDirect(points.Select(p => new float3(p.x, 0f, p.y)).ToList(), outputs.Select(o => o.ReferenceNode).ToList(), seed);
                for (int o = 0; o < outputs.Count; o++)
                for (int p = 0; p < points.Length; p++)
                    AssertBits(compiled[outputs[o].LatticeValue * points.Length + p], direct[p * outputs.Count + o], $"{outputs[o].Name} at {points[p]}, seed {seed}");
            }

            TestContext.WriteLine($"{graph.InstructionCount} instructions, lattice splines: stored tangents {Splines(graph, SplineMode.MonotoneFixed)}, " +
                                  $"run-time {Splines(graph, SplineMode.Monotone)}, cubic {Splines(graph, SplineMode.Cubic)}, linear {Splines(graph, SplineMode.Linear)}");
        }

        /// <summary>A curve with a value that varies keeps the run-time tangents, also when another point is constant.</summary>
        [Test]
        public void ACurveWithAVaryingValue_KeepsRunTimeTangents(){
            GraphBuilder g = new GraphBuilder()
                .Node("c", Op("mul", ("a", "x"), ("b", 0.001)))
                .Node("inner", Monotone("c", Point(-1, 0.0), Point(0, 0.8), Point(1, 1.0)))
                .Output("o", Monotone(Op("mul", ("a", "z"), ("b", 0.001)), Point(-1, "inner"), Point(0, 0.5), Point(1, 2.0)));
            using CompiledNoiseGraph graph = CompileOrFail(g.Graph);
            Assert.AreEqual(1, Splines(graph, SplineMode.MonotoneFixed));
            Assert.AreEqual(1, Splines(graph, SplineMode.Monotone));
        }

        /// <summary>Equal curves over one coordinate become one spline; another coordinate, interpolation, location or value keeps its own.</summary>
        [Test]
        public void EqualCurves_BecomeOneSpline(){
            Dictionary<string, object>[] Points(double location = 0, double value = 0.5){
                return new[]{ Point(-1, 0.0), Point(location, value), Point(1, 1.0) };
            }

            int Count(params object[] splines){
                GraphBuilder g = new GraphBuilder().Node("c", Op("mul", ("a", "x"), ("b", 0.001))).Node("d", Op("mul", ("a", "z"), ("b", 0.001)));
                for (int i = 0; i < splines.Length; i++) g.Output($"o{i}", splines[i]);
                using CompiledNoiseGraph graph = CompileOrFail(g.Graph);
                float2[] at = Enumerable.Range(0, 256).Select(i => new float2(i * 9.7f - 1200f, 900f - i * 7.3f)).ToArray();
                float[] compiled = GraphEvaluator.SampleLattice(graph, Seed, at, out _);
                float[] direct = graph.EvaluateDirect(at.Select(p => new float3(p.x, 0f, p.y)).ToList(), splines.Select((_, i) => graph.Output($"o{i}").ReferenceNode).ToList(), Seed);
                for (int i = 0; i < splines.Length; i++)
                for (int p = 0; p < at.Length; p++)
                    AssertBits(compiled[graph.Output($"o{i}").LatticeValue * at.Length + p], direct[p * splines.Length + i], $"o{i} at {at[p]}");
                return graph.Tables.Instructions.Skip(graph.Tables.Programs[graph.Tables.LatticeProgram].InstructionStart)
                    .Take(graph.Tables.Programs[graph.Tables.LatticeProgram].InstructionCount).Count(i => i.Op == GraphOp.Spline);
            }

            Assert.AreEqual(1, Count(Monotone("c", Points()), Monotone("c", Points())), "equal curves");
            Assert.AreEqual(2, Count(Monotone("c", Points()), Monotone("d", Points())), "another coordinate");
            Assert.AreEqual(2, Count(Monotone("c", Points()), Monotone("c", Points(value: 0.5000001))), "another value");
            Assert.AreEqual(2, Count(Monotone("c", Points()), Monotone("c", Points(location: 0.0000001))), "another location");
            // Equal spans, values and tangents: only the locations tell these two apart.
            Assert.AreEqual(2, Count(Monotone("c", Points()), Monotone("c", Point(0, 0.0), Point(1, 0.5), Point(2, 1.0))), "the whole curve shifted");
            Assert.AreEqual(2, Count(Monotone("c", Points()), Spline("c", true, Points())), "another interpolation");
            Assert.AreEqual(2, Count(Monotone("c", Points()), Monotone("c", Points().Take(2).ToArray())), "fewer points");
            // Zero and minus zero are equal numbers, but the curve returns the sign.
            Assert.AreEqual(2, Count(Monotone("c", Points()), Monotone("c", Point(-1, -0.0), Point(0, 0.5), Point(1, 1.0))), "minus zero");

            Dictionary<string, object> Cubic(double derivative){
                return Spline("c", false, Point(-1, 0.0, 0.0), Point(0, 0.5, derivative), Point(1, 1.0, 0.0));
            }

            Assert.AreEqual(1, Count(Cubic(0.25), Cubic(0.25)), "equal cubic curves");
            Assert.AreEqual(2, Count(Cubic(0.25), Cubic(0.75)), "another derivative");
        }
    }
}
