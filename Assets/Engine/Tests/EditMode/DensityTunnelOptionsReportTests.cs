using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The three tunnel options of DEC-143 / DEC-151 side by side: reads the candidate graphs
    ///     <c>Temp/tunnel-options/&lt;option&gt;-tunnels.json</c> (cave_density = the tunnels alone) and
    ///     <c>&lt;option&gt;-full.json</c> (all cave terms), runs a window of 16 × 16 chunks around the origin on the
    ///     interpreter and prints per option: the carved share, the passable share (carved voxels in a 2 × 2 × 2 cube of
    ///     carved air, §10.3), the pieces of the window and the share in pieces of 1,000+ voxels, the largest piece, and
    ///     the graph work of the full graph per chunk (3D noise samples, instruction lanes, interpolated values). Writes
    ///     slices of the tunnels as <c>Temp/tunnel-options/&lt;option&gt;-slices.png</c> and the table as
    ///     <c>report.txt</c>. Prints values and sets no limits.
    /// </summary>
    [Category(TestTiers.Report)]
    [Explicit(TestTiers.ReportReason)]
    [Category(TestAreas.Caves)]
    public class DensityTunnelOptionsReportTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";
        private const int Chunks = 16;
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Side = Chunks * N;
        private const int PieceMin = 1000;
        private static readonly string[] Options ={ "o1", "o2", "o3" };
        private static readonly int[] SliceYs ={ 24, 56, 96 };

        // Window counters.
        private const int Carved = 0, InCube = 1, Pieces = 2, InBigPieces = 3, Largest = 4, Terrain = 5, Stride = 6;

        /// <summary>The window's counters; <see cref="Solid" /> (x, z, y with y fastest) is cleared by the flood fill.</summary>
        [BurstCompile]
        private struct WindowStatsJob : IJob{
            public NativeArray<byte> Solid;
            public NativeArray<long> Out;

            private static int Index(int x, int z, int y){
                return (z * Side + x) * H + y;
            }

            public void Execute(){
                for (int x = 0; x < Side; x++)
                for (int z = 0; z < Side; z++)
                for (int y = 0; y < H; y++){
                    byte s = Solid[Index(x, z, y)];
                    if (s != 0) Out[Terrain]++;
                    if (s < 2) continue;
                    Out[Carved]++;
                    bool found = false;
                    for (int dx = -1; dx <= 0 && !found; dx++)
                    for (int dz = -1; dz <= 0 && !found; dz++)
                    for (int dy = -1; dy <= 0 && !found; dy++){
                        bool all = true;
                        for (int k = 0; k < 8 && all; k++){
                            int cx = x + dx + (k & 1), cz = z + dz + ((k >> 1) & 1), cy = y + dy + (k >> 2);
                            all = cx >= 0 && cz >= 0 && cy >= 0 && cx < Side && cz < Side && cy < H && Solid[Index(cx, cz, cy)] >= 2;
                        }

                        found = all;
                    }

                    if (found) Out[InCube]++;
                }

                NativeList<int> stack = new(1 << 16, Allocator.Temp);
                for (int i = 0; i < Solid.Length; i++){
                    if (Solid[i] < 2) continue;
                    Solid[i] = 0;
                    stack.Add(i);
                    long size = 0;
                    while (stack.Length > 0){
                        int j = stack[^1];
                        stack.RemoveAt(stack.Length - 1);
                        size++;
                        int y = j % H, xz = j / H, x = xz % Side, z = xz / Side;
                        Visit(x > 0, j - H, ref stack);
                        Visit(x < Side - 1, j + H, ref stack);
                        Visit(z > 0, j - Side * H, ref stack);
                        Visit(z < Side - 1, j + Side * H, ref stack);
                        Visit(y > 0, j - 1, ref stack);
                        Visit(y < H - 1, j + 1, ref stack);
                    }

                    Out[Pieces]++;
                    if (size >= PieceMin) Out[InBigPieces] += size;
                    Out[Largest] = math.max(Out[Largest], size);
                }

                stack.Dispose();
            }

            private void Visit(bool inside, int j, ref NativeList<int> stack){
                if (!inside || Solid[j] < 2) return;
                Solid[j] = 0;
                stack.Add(j);
            }
        }

        [Test]
        [Timeout(3600000)]
        public void TunnelOptions_Report(){
            string dir = Path.Combine(Directory.GetCurrentDirectory(), "Temp", "tunnel-options");
            if (!File.Exists(Path.Combine(dir, "o3-full.json"))) Assert.Ignore("Write the candidate graphs first (tunnel_options.py).");
            FixtureVoxelIds ids = new();
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            WorldGenConfig config = settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            config.Seed = DensityFixture.Seed;
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder s = new();
            s.AppendLine($"Tunnel options, seed {DensityFixture.Seed}, {Side}² columns around the origin, interpreter");
            s.AppendLine("option  carved %  passable %  pieces  in 1000+ %  largest   | full graph per chunk: 3D noise  instr lanes  interp values  time ms");
            try{
                bool surface = false;
                foreach (string option in Options){
                    using CompiledNoiseGraph tunnels = CompileOption(dir, option + "-tunnels.json");
                    using CompiledNoiseGraph full = CompileOption(dir, option + "-full.json");
                    if (!surface){
                        ids = DensityFixture.UseShippedSurface(ref config, full);
                        surface = true;
                    }

                    NativeArray<byte> window = new(Side * Side * H, Allocator.Persistent);
                    NativeArray<long> stats = new(Stride, Allocator.Persistent);
                    try{
                        Run(tunnels, config, window, out _, out _);
                        WriteSlices(window, Path.Combine(dir, option + "-slices.png"));
                        new WindowStatsJob{ Solid = window, Out = stats }.Run();
                        Run(full, config, default, out DensityWorkCounters work, out double ms);
                        double chunks = Chunks * Chunks;
                        long carved = stats[Carved];
                        s.AppendLine($"{option,-6}  {(100.0 * carved / math.max(1, stats[Terrain])).ToString("F2", inv),8}  " +
                                     $"{(100.0 * stats[InCube] / math.max(1, carved)).ToString("F2", inv),10}  {stats[Pieces],6}  " +
                                     $"{(100.0 * stats[InBigPieces] / math.max(1, carved)).ToString("F2", inv),10}  {stats[Largest],8}  | " +
                                     $"{(work.Graph.NoiseSamples3D / chunks).ToString("F0", inv),24}  {(work.Graph.InstructionLanes / chunks).ToString("F0", inv),11}  " +
                                     $"{(work.Graph.InterpolatedValues / chunks).ToString("F0", inv),13}  {(ms / chunks).ToString("F1", inv),7}");
                    }
                    finally{
                        window.Dispose();
                        stats.Dispose();
                    }
                }
            }
            finally{
                config.Dispose();
            }

            s.AppendLine("Slices (<option>-slices.png): y " + string.Join(", ", SliceYs) + " from above, then x–y at the window's middle z; black carved, red lava, grey terrain, blue open.");
            string text = s.ToString();
            File.WriteAllText(Path.Combine(dir, "report.txt"), text);
            TestContext.WriteLine(text);
        }

        private static CompiledNoiseGraph CompileOption(string dir, string file){
            GraphCompileResult r = GraphCompiler.Compile(File.ReadAllText(Path.Combine(dir, file)), file);
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            return r.Graph;
        }

        /// <summary>The window's chunks on the interpreter (terrain and caves); copies their solid bytes when <paramref name="window" /> is created.</summary>
        private static void Run(CompiledNoiseGraph graph, in WorldGenConfig config, NativeArray<byte> window, out DensityWorkCounters work, out double ms){
            work = default;
            const int count = Chunks * Chunks;
            DensityProbeResult[] results = new DensityProbeResult[count];
            NativeArray<DensityWorkCounters>[] counters = new NativeArray<DensityWorkCounters>[count];
            NativeArray<JobHandle> handles = new(count, Allocator.Temp);
            Stopwatch watch = Stopwatch.StartNew();
            try{
                for (int k = 0; k < count; k++){
                    int2 origin = (new int2(k % Chunks, k / Chunks) - Chunks / 2) * N;
                    DensityProbeJob<InterpretedPrograms> job = DensityProbe.Create<InterpretedPrograms>(graph, config, origin, DensityChunk.PassTerrain, out results[k]);
                    counters[k] = job.Counters;
                    handles[k] = job.Schedule();
                }

                JobHandle.CompleteAll(handles);
                ms = watch.Elapsed.TotalMilliseconds;
                for (int k = 0; k < count; k++){
                    work.Add(counters[k][0]);
                    if (!window.IsCreated) continue;
                    int cx = k % Chunks, cz = k / Chunks;
                    NativeArray<byte> solid = results[k].Solid;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++)
                        NativeArray<byte>.Copy(solid, (x * N + z) * H, window, ((cz * N + z) * Side + cx * N + x) * H, H);
                }
            }
            finally{
                for (int k = 0; k < count; k++){
                    results[k]?.Dispose();
                    if (counters[k].IsCreated) counters[k].Dispose();
                }

                handles.Dispose();
            }
        }

        private static void WriteSlices(NativeArray<byte> window, string path){
            const int top = 160; // the x–y slice shows y 0 … 159
            int width = Side * SliceYs.Length + 8 * (SliceYs.Length - 1);
            Texture2D tex = new(width, Side + 8 + top, TextureFormat.RGB24, false);
            Color32[] px = new Color32[tex.width * tex.height];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 255);
            Color32 Of(byte s){
                return s switch{
                    0 => new Color32(150, 190, 235, 255),
                    1 => new Color32(130, 130, 130, 255),
                    2 => new Color32(15, 15, 15, 255),
                    _ => new Color32(220, 60, 20, 255)
                };
            }

            // Texture rows run bottom-up: the y slices on top, the x–y slice below them.
            for (int k = 0; k < SliceYs.Length; k++)
            for (int x = 0; x < Side; x++)
            for (int z = 0; z < Side; z++)
                px[(top + 8 + z) * tex.width + k * (Side + 8) + x] = Of(window[(z * Side + x) * H + SliceYs[k]]);
            for (int x = 0; x < Side; x++)
            for (int y = 0; y < top; y++)
                px[y * tex.width + x] = Of(window[(Side / 2 * Side + x) * H + y]);
            tex.SetPixels32(px);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }
}
