using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The cave biomes in numbers (WorldGen v2 §10.19, AD-118), seed 1337, shipped settings, on single chunks spread
    ///     over a wide square: each biome's share of the cave volume per 32-block band, and what each form does to the caves
    ///     of its region (carved share, ceiling heights) next to Temp/cave-shapes/before.json when a script wrote one. Lists
    ///     the richest chunks per biome for the pictures. Prints and writes Temp/cave-shapes/cave-biomes.txt; sets no limits.
    /// </summary>
    [Category(TestTiers.Report)]
    [Explicit(TestTiers.ReportReason)]
    [Category(TestAreas.Caves)]
    public class CaveBiomeReportTests{
        private const int H = DensityLayout.Height;
        private const int N = DensityLayout.ChunkSize;
        private const int Bands = 12, B = CaveBiomes.Count;

        /// <summary>The regions: the biomes by their weight alone (0.8 or more, no patches; stone where all weights are 0), and the fades between.</summary>
        private const int Fade = B, Regions = B + 1;

        private const int Bins = 5;

        // Counters: voxels under the top and carved ones per region and band, carved per biome and band, carved by the length of the open run.
        private const int Rock = 0, Carved = Rock + Regions * Bands, ByBiome = Carved + Regions * Bands, Runs = ByBiome + B * Bands, Stride = Runs + Regions * Bins;

        [BurstCompile]
        private unsafe struct StatsJob : IJob{
            [ReadOnly] public NativeArray<byte> Solid, Cells;
            [ReadOnly] public NativeArray<short> Heightmap;

            /// <summary>The lattice and slots of the shipped graph.</summary>
            [ReadOnly] public NativeArray<float> Lattice;

            public CaveBiomeSlots Slots;
            public int Surface;
            public int2 Origin;
            public uint Seed;
            public NativeArray<long> Counts;

            private float At(int slot, int lx, int lz){
                return Lattice[(slot * DensityLayout.LatticeSize + lz) * DensityLayout.LatticeSize + lx];
            }

            public void Execute(){
                byte* region = stackalloc byte[H];
                for (int bx = 0; bx < N / 4; bx++)
                for (int bz = 0; bz < N / 4; bz++){
                    int lx = DensityLayout.ChunkLatticeOffset + (bx | 1), lz = DensityLayout.ChunkLatticeOffset + (bz | 1);
                    float4 column = new(At(Slots.Volcanic, lx, lz), At(Slots.Ice, lx, lz), At(Slots.Mossy, lx, lz), At(Slots.Karst, lx, lz));
                    float surface = At(Surface, lx, lz);
                    for (int y = 0; y < H; y++){
                        float4 w = CaveBiomes.Weights(column, surface, y);
                        region[y] = (byte)(math.csum(w) <= 0f ? 0 : w.x >= .8f ? 4 : w.y >= .8f ? 3 : w.z >= .8f ? 1 : w.w >= .8f ? 2 : Fade);
                    }

                    for (int by = 0; by < H / 8; by++){
                        AquiferPass.WarpBox box = default;
                        bool boxed = false;
                        for (int i = 0; i < 16; i++){
                            int x = bx * 4 + (i & 3), z = bz * 4 + (i >> 2), c = x * N + z;
                            for (int y = by * 8; y < by * 8 + 8 && y <= Heightmap[c]; y++){
                                Counts[Rock + region[y] * Bands + y / 32]++;
                                if (Solid[c * H + y] < 2) continue;
                                Counts[Carved + region[y] * Bands + y / 32]++;
                                int3 p = new(Origin.x + x, y, Origin.y + z);
                                if (!boxed) box = CaveBiomes.JitterBox(p, Seed);
                                boxed = true;
                                int3 cell = CaveBiomes.CellOf(p, box);
                                Counts[ByBiome + Cells[CaveBiomes.PaddedIndex(cell.x - (Origin.x >> 3), cell.y, cell.z - (Origin.y >> 3))] * Bands + y / 32]++;
                            }
                        }
                    }

                    for (int i = 0; i < 16; i++){
                        int c = (bx * 4 + (i & 3)) * N + bz * 4 + (i >> 2), run = 0;
                        for (int y = 0; y < H; y++){
                            if (Solid[c * H + y] >= 2 && y <= Heightmap[c]){
                                run++;
                                continue;
                            }

                            if (run > 0){
                                int bin = run < 4 ? 0 : run < 9 ? 1 : run < 17 ? 2 : run < 33 ? 3 : 4;
                                Counts[Runs + region[y - 1 - run / 2] * Bins + bin] += run;
                            }

                            run = 0;
                        }
                    }
                }
            }
        }

        [Test]
        [Timeout(3600000)]
        public void CaveBiomes_Report(){
            const int side = 12, step = 18, batch = 72;
            Stopwatch watch = Stopwatch.StartNew();
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            Assert.IsTrue(GraphEvaluator.HasGeneratedCode(graph), "Regenerate the shipped graph code (Infinitile > Generate Noise Graph Code).");
            WorldGenConfig config = Config(graph);
            const string beforePath = "Temp/cave-shapes/before.json";
            using CompiledNoiseGraph before = File.Exists(beforePath) ? CompileOrFail(File.ReadAllText(beforePath)) : null;
            WorldGenConfig beforeConfig = before != null ? Config(before) : default; // its conditions hold the slots of its own graph
            Assert.IsTrue(DensityTerrainGraph.TryCreate(graph, out DensityTerrainGraph terrain, out string error), error);
            Assert.IsTrue(terrain.CaveBiomes.IsCreated, "the graph has the cave biomes");
            long[] after = new long[Stride], old = new long[Stride];
            List<(int2 origin, long[] counts)> chunks = new();
            CaveWorkCounters work = default;
            try{
                for (int first = 0; first < side * side; first += batch){
                    int count = math.min(batch, side * side - first);
                    DensityProbeResult[] a = new DensityProbeResult[count], o = new DensityProbeResult[count];
                    NativeArray<DensityWorkCounters>[] counters = new NativeArray<DensityWorkCounters>[2 * count];
                    NativeArray<long>[] counts = new NativeArray<long>[2 * count];
                    NativeArray<JobHandle> handles = new(2 * count, Allocator.Temp);
                    try{
                        for (int k = 0; k < count; k++){
                            int2 origin = (new int2((first + k) % side, (first + k) / side) - side / 2) * step * N;
                            DensityProbeJob<ShippedNoiseGraphCode> job = DensityProbe.Create<ShippedNoiseGraphCode>(graph, config, origin, DensityChunk.PassTerrain, out a[k]);
                            counters[k] = job.Counters;
                            JobHandle made = job.Schedule();
                            StatsJob stats = new(){
                                Solid = a[k].Solid, Cells = a[k].CaveBiomeCells, Heightmap = a[k].Heightmap, Lattice = a[k].Lattice, Slots = terrain.CaveBiomes,
                                Surface = terrain.PreliminarySurface, Origin = origin, Seed = config.Seed, Counts = counts[k] = new NativeArray<long>(Stride, Allocator.TempJob)
                            };
                            handles[k] = stats.Schedule(made);
                            if (before == null) continue;
                            DensityProbeJob<InterpretedPrograms> oldJob = DensityProbe.Create<InterpretedPrograms>(before, beforeConfig, origin, DensityChunk.PassTerrain, out o[k]);
                            counters[count + k] = oldJob.Counters;
                            stats.Solid = o[k].Solid;
                            stats.Heightmap = o[k].Heightmap;
                            stats.Counts = counts[count + k] = new NativeArray<long>(Stride, Allocator.TempJob);
                            handles[count + k] = stats.Schedule(JobHandle.CombineDependencies(made, oldJob.Schedule()));
                        }

                        JobHandle.CompleteAll(handles);
                        for (int k = 0; k < count; k++){
                            for (int i = 0; i < Stride; i++){
                                after[i] += counts[k][i];
                                if (before != null) old[i] += counts[count + k][i];
                            }

                            chunks.Add((a[k].Origin, counts[k].ToArray()));
                            work.Add(counters[k][0].Caves);
                        }
                    }
                    catch (Exception e){
                        TestContext.WriteLine(e.ToString()); // before the clean-up below can throw over it
                        throw;
                    }
                    finally{
                        JobHandle.CompleteAll(handles);
                        for (int k = 0; k < count; k++){
                            a[k]?.Dispose();
                            o[k]?.Dispose();
                        }

                        foreach (NativeArray<DensityWorkCounters> c in counters)
                            if (c.IsCreated) c.Dispose();
                        foreach (NativeArray<long> c in counts)
                            if (c.IsCreated) c.Dispose();
                        handles.Dispose();
                    }
                }
            }
            finally{
                config.Dispose();
                if (before != null) beforeConfig.Dispose();
            }

            CultureInfo inv = CultureInfo.InvariantCulture;
            string Pct(double part, double whole) => whole <= 0 ? "    -" : (100 * part / whole).ToString("F1", inv).PadLeft(5);
            string[] regions = CaveBiomes.Names.Select(n => n[5..]).Append("fade").ToArray();
            StringBuilder s = new();
            s.AppendLine($"Cave biomes, seed {DensityFixture.Seed}, {side}² chunks {step * N} blocks apart ({side * step * N} blocks across), {watch.Elapsed.TotalSeconds:F0} s");
            s.AppendLine("Share of the carved voxels (jittered lookup), per 32-block band: " + string.Join(" ", regions.Take(B).Select(r => r.PadLeft(8))) + "    carved");
            long[] all = new long[B];
            for (int band = 0; band < Bands; band++){
                long sum = Enumerable.Range(0, B).Sum(b => after[ByBiome + b * Bands + band]);
                if (sum == 0) continue;
                for (int b = 0; b < B; b++) all[b] += after[ByBiome + b * Bands + band];
                s.AppendLine($"  {band * 32,3}…{band * 32 + 31,3}: " + string.Join(" ", Enumerable.Range(0, B).Select(b => Pct(after[ByBiome + b * Bands + band], sum).PadLeft(8))) + $" {sum,10}");
            }

            s.AppendLine("  all    : " + string.Join(" ", all.Select(v => Pct(v, all.Sum()).PadLeft(8))) + $" {all.Sum(),10}");
            s.AppendLine($"Cells that are not stone {work.BiomeCells}, patch samples {work.BiomePatches} ({(double)work.BiomePatches / (side * side):F0} per chunk)");
            s.AppendLine("Regions (the biome's weight 0.8 or more, patches left out): rock under the top, carved share now and before, per band");
            for (int r = 0; r < Regions; r++){
                long Sum(long[] c, int from) => Enumerable.Range(0, Bands).Sum(b => c[from + r * Bands + b]);
                long rock = Sum(after, Rock), now = Sum(after, Carved), was = Sum(old, Carved);
                s.AppendLine($"  {regions[r],-8} {Pct(rock, after.Skip(Rock).Take(Regions * Bands).Sum())} % of the rock; carved {Pct(now, rock)} %, before {Pct(was, rock)} %" +
                             (was > 0 ? $" ({(100.0 * now / was - 100).ToString("+0.0;-0.0", inv)} %)" : ""));
                s.AppendLine("           bands now    " + string.Join(" ", Enumerable.Range(0, 8).Select(b => Pct(after[Carved + r * Bands + b], after[Rock + r * Bands + b]))));
                if (before != null)
                    s.AppendLine("           bands before " + string.Join(" ", Enumerable.Range(0, 8).Select(b => Pct(old[Carved + r * Bands + b], old[Rock + r * Bands + b]))));
                foreach ((string name, long[] c) in new[]{ ("now   ", after), ("before", old) })
                    s.AppendLine($"           open height {name} 1…3, 4…8, 9…16, 17…32, 33+: " + string.Join(" ", Enumerable.Range(0, Bins).Select(b =>
                        Pct(c[Runs + r * Bins + b], Enumerable.Range(0, Bins).Sum(i => c[Runs + r * Bins + i])))));
            }

            Terms(s, graph, before, regions);
            long allNow = after.Skip(Carved).Take(Regions * Bands).Sum(), allBefore = old.Skip(Carved).Take(Regions * Bands).Sum();
            s.AppendLine($"Carved in all {allNow}, before {allBefore}" + (allBefore > 0 ? $" ({(100.0 * allNow / allBefore - 100).ToString("+0.0;-0.0", inv)} %)" : ""));
            for (int b = 1; b < B; b++){
                IEnumerable<(int2 origin, long)> best = chunks.Select(c => (c.origin, Enumerable.Range(0, Bands).Sum(i => c.counts[ByBiome + b * Bands + i])))
                    .OrderByDescending(c => c.Item2).Take(6);
                s.AppendLine($"Richest chunks, {regions[b]}: " + string.Join("; ", best.Select(c => $"({c.origin.x}, {c.origin.y}) {c.Item2}")) +
                             $"; in {chunks.Count(c => Enumerable.Range(0, Bands).Sum(i => c.counts[ByBiome + b * Bands + i]) > 0)} of {chunks.Count} chunks");
            }

            Directory.CreateDirectory("Temp/cave-shapes");
            File.WriteAllText("Temp/cave-shapes/cave-biomes.txt", s.ToString());
            TestContext.WriteLine(s.ToString());
        }

        /// <summary>
        ///     The share of each region's rock the halls, the narrow and the wide tunnels open on their own (their node at 0
        ///     or below at random points, the cover left out): what a form weight does to one term, which the carved share mixes.
        /// </summary>
        private static void Terms(StringBuilder s, CompiledNoiseGraph graph, CompiledNoiseGraph before, string[] regions){
            string[] terms ={ "caverns", "tunnel_narrow", "tunnel_wide" };
            string[] weights = GraphOutputs.CaveBiomes.Append(GraphOutputs.PreliminarySurface).ToArray();
            int[] Nodes(CompiledNoiseGraph g) => terms.Select(t => Enumerable.Range(0, g.ReferenceNodeCount).First(i => g.ReferenceName(i) == t)).ToArray();
            Unity.Mathematics.Random random = new(11u);
            float3[] points = new float3[400000];
            for (int i = 0; i < points.Length; i++) points[i] = new float3(random.NextInt(-12000, 12000), random.NextInt(12, 160), random.NextInt(-12000, 12000));
            float[] values = graph.EvaluateDirect(points, Nodes(graph).Concat(weights.Select(o => graph.Output(o).ReferenceNode)).ToArray(), DensityFixture.Seed);
            float[] old = before?.EvaluateDirect(points, Nodes(before), DensityFixture.Seed);
            int per = terms.Length + weights.Length;
            int[] rock = new int[Regions];
            int[,] now = new int[Regions, terms.Length], was = new int[Regions, terms.Length];
            for (int i = 0; i < points.Length; i++){
                int o = i * per + terms.Length;
                float surface = values[o + 4], y = points[i].y;
                if (y > surface - 12) continue;
                float4 w = CaveBiomes.Weights(new float4(values[o], values[o + 1], values[o + 2], values[o + 3]), surface, y);
                int r = math.csum(w) <= 0f ? 0 : w.x >= .8f ? 4 : w.y >= .8f ? 3 : w.z >= .8f ? 1 : w.w >= .8f ? 2 : Fade;
                rock[r]++;
                for (int t = 0; t < terms.Length; t++){
                    if (values[i * per + t] <= 0f) now[r, t]++;
                    if (old != null && old[i * terms.Length + t] <= 0f) was[r, t]++;
                }
            }

            s.AppendLine("Opened by one term alone, % of the region's rock, now (before): halls, narrow tunnels, wide tunnels");
            for (int r = 0; r < Regions; r++)
                s.AppendLine($"  {regions[r],-8} " + string.Join("   ", Enumerable.Range(0, terms.Length).Select(t =>
                    $"{(100.0 * now[r, t] / math.max(1, rock[r])).ToString("F2", CultureInfo.InvariantCulture)} ({(100.0 * was[r, t] / math.max(1, rock[r])).ToString("F2", CultureInfo.InvariantCulture)})")));
        }

        private static WorldGenConfig Config(CompiledNoiseGraph graph){
            FixtureVoxelIds ids = new();
            WorldGenConfig config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>("Assets/EngineSettings/WorldGenSettings.asset")
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            config.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref config, graph);
            return config;
        }

        private static CompiledNoiseGraph CompileOrFail(string json){
            GraphCompileResult r = GraphCompiler.Compile(json, "before.json");
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            return r.Graph;
        }
    }
}
