using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
using Object = UnityEngine.Object;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Where the halls are (a play-test aid): finds the cavern mask patch nearest the origin on land, runs a
    ///     window of 16 × 16 chunks around it with the halls alone (a copy of the shipped graph whose cave_density is the
    ///     caverns term, on the interpreter) and prints the largest hall pieces with their size, their y range and a
    ///     teleport spot (the bottom of the piece's tallest air column). Writes
    ///     <c>Temp/tuning-captures/hall-spots.txt</c> and slices of the halls as <c>hall-slices.png</c>. Prints values and sets no limits.
    /// </summary>
    [Category(TestTiers.Report)]
    [Explicit(TestTiers.ReportReason)]
    [Category(TestAreas.Caves)]
    public class DensityHallSpotsReportTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";
        private const int Chunks = 16;
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Side = Chunks * N;
        private const int Listed = 12;

        // Piece record fields.
        private const int Size = 0, MinY = 1, MaxY = 2, SpotX = 3, SpotZ = 4, SpotY = 5, SpotRun = 6, MinX = 7, MaxX = 8, MinZ = 9, MaxZ = 10, Fields = 11;

        /// <summary>Flood fills the carved voxels of <see cref="Solid" /> (x, z, y with y fastest; carved voxels become 4) into piece records of 1,000+ voxels.</summary>
        [BurstCompile]
        private struct PiecesJob : IJob{
            public NativeArray<byte> Solid;
            public NativeList<int> Pieces;
            public NativeArray<long> Totals; // carved voxels, pieces

            private const byte Visited = 4;

            public void Execute(){
                NativeList<int> stack = new(1 << 16, Allocator.Temp);
                for (int i = 0; i < Solid.Length; i++){
                    if (Solid[i] != 2) continue;
                    Solid[i] = Visited;
                    stack.Add(i);
                    int size = 0, minY = H, maxY = -1, minX = Side, maxX = -1, minZ = Side, maxZ = -1, spotX = 0, spotZ = 0, spotY = 0, spotRun = 0;
                    while (stack.Length > 0){
                        int j = stack[^1];
                        stack.RemoveAt(stack.Length - 1);
                        size++;
                        int y = j % H, xz = j / H, x = xz % Side, z = xz / Side;
                        minY = math.min(minY, y);
                        maxY = math.max(maxY, y);
                        minX = math.min(minX, x);
                        maxX = math.max(maxX, x);
                        minZ = math.min(minZ, z);
                        maxZ = math.max(maxZ, z);
                        // The bottom of an air column: count its carved height upwards.
                        if (y == 0 || Solid[j - 1] == 1){
                            int run = 1;
                            while (y + run < H && (Solid[j + run] == 2 || Solid[j + run] == Visited)) run++;
                            if (run > spotRun){
                                spotRun = run;
                                spotX = x;
                                spotZ = z;
                                spotY = y;
                            }
                        }

                        Visit(x > 0, j - H, ref stack);
                        Visit(x < Side - 1, j + H, ref stack);
                        Visit(z > 0, j - Side * H, ref stack);
                        Visit(z < Side - 1, j + Side * H, ref stack);
                        Visit(y > 0, j - 1, ref stack);
                        Visit(y < H - 1, j + 1, ref stack);
                    }

                    Totals[0] += size;
                    Totals[1]++;
                    if (size < 1000) continue;
                    Pieces.Add(size);
                    Pieces.Add(minY);
                    Pieces.Add(maxY);
                    Pieces.Add(spotX);
                    Pieces.Add(spotZ);
                    Pieces.Add(spotY);
                    Pieces.Add(spotRun);
                    Pieces.Add(minX);
                    Pieces.Add(maxX);
                    Pieces.Add(minZ);
                    Pieces.Add(maxZ);
                }

                stack.Dispose();
            }

            private void Visit(bool inside, int j, ref NativeList<int> stack){
                if (!inside || Solid[j] != 2) return;
                Solid[j] = Visited;
                stack.Add(j);
            }
        }

        [Test]
        [Timeout(3600000)]
        public void HallSpots_Report(){
            string json = ShippedNoiseGraph.LoadJson().Replace("\r\n", "\n");
            const string output = "\"cave_density\": \"cave_density\"";
            Assert.IsTrue(json.Contains(output), "the shipped graph's cave_density output has moved; update the report");
            // The term to look at: the halls (caverns), or another cave node named in Temp/hall-term.txt (tunnels, cave_blob, …).
            string term = File.Exists("Temp/hall-term.txt") ? File.ReadAllText("Temp/hall-term.txt").Trim() : "caverns";
            // The halls have no mask (the density cover, §10.13); an older graph names it.
            bool masked = json.Contains("\"cave_mask_raise\":");
            json = json.Replace(output, $"\"cave_density\": \"{term}\"" + (masked ? ", \"cave_mask\": \"cave_mask_raise\"" : ""));
            GraphCompileResult compile = GraphCompiler.Compile(json, "hall-spots.json");
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder s = new();

            // The mask patch nearest the centre (the origin, or "x,z" in Temp/hall-centre.txt to look at another place),
            // deep inside the mask and on land.
            const int step = 16, reach = 2048;
            float2 centre = Centre();
            List<float2> points = new();
            for (int z = -reach; z <= reach; z += step)
            for (int x = -reach; x <= reach; x += step)
                points.Add(centre + new float2(x, z));
            float2[] p = points.ToArray();
            float[] values = GraphEvaluator.SampleLattice(graph, DensityFixture.Seed, p, out _);
            GraphOutputInfo mask = graph.Outputs.FirstOrDefault(o => o.Name == "cave_mask");
            GraphOutputInfo surface = graph.Outputs.First(o => o.Name == GraphOutputs.PreliminarySurface);
            int best = -1;
            for (int k = 0; k < p.Length; k++){
                if ((mask != null && values[mask.LatticeValue * p.Length + k] > 0.05f) || values[surface.LatticeValue * p.Length + k] < 135f) continue;
                if (best < 0 || math.lengthsq(p[k] - centre) < math.lengthsq(p[best] - centre)) best = k;
            }

            Assert.GreaterOrEqual(best, 0, "no cavern mask on land within the reach");
            int2 centerChunk = (int2)math.floor(p[best] / N);
            int2 corner = (centerChunk - Chunks / 2) * N;
            s.AppendLine($"Hall spots, seed {DensityFixture.Seed}: the cavern mask on land nearest ({centre.x:F0}, {centre.y:F0}) is at ({p[best].x:F0}, {p[best].y:F0}); " +
                         $"window x {corner.x}…{corner.x + Side - 1}, z {corner.y}…{corner.y + Side - 1}, the {term} term alone");

            FixtureVoxelIds ids = new();
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            WorldGenConfig config = settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            config.Seed = DensityFixture.Seed;
            NativeArray<byte> window = new(Side * Side * H, Allocator.Persistent);
            NativeList<int> pieces = new(1024, Allocator.Persistent);
            NativeArray<long> totals = new(2, Allocator.Persistent);
            int[] surfaceAt = new int[Side * Side];
            try{
                DensityFixture.UseShippedSurface(ref config, graph);
                Run(graph, config, corner, window, surfaceAt);
                WriteSlices(window, Path.Combine(OutputDir(), "hall-slices.png"));
                new PiecesJob{ Solid = window, Pieces = pieces, Totals = totals }.Run();
                int count = pieces.Length / Fields;
                s.AppendLine($"Carved by the halls: {totals[0]} voxels in {totals[1]} pieces, {count} of them 1,000+ voxels " +
                             $"({(totals[0] / (double)(Side * Side)).ToString("F2", inv)} voxels per column)");
                long big = 0;
                for (int r = 0; r < count; r++) big += pieces[r * Fields + Size];
                s.AppendLine($"Pieces of 1,000+ voxels: mean {(big / (double)math.max(1, count)).ToString("F0", inv)} voxels, " +
                             $"{(100.0 * big / math.max(1, totals[0])).ToString("F1", inv)} % of the hall voxels");
                s.AppendLine("size      y range   x range        z range        teleport (tp x y z)    air column  surface above");
                int[] order = Enumerable.Range(0, count).OrderByDescending(r => pieces[r * Fields + Size]).ToArray();
                if (order.Length > 0) WriteCloseUp(window, pieces, order[0] * Fields, Path.Combine(OutputDir(), "hall-closeup.png"));
                foreach (int r in order.Take(Listed)){
                    int b = r * Fields;
                    int x = pieces[b + SpotX], z = pieces[b + SpotZ];
                    int wx = corner.x + x, wz = corner.y + z;
                    s.AppendLine($"{pieces[b + Size],-9} {pieces[b + MinY],3}…{pieces[b + MaxY],-5} {corner.x + pieces[b + MinX],5}…{corner.x + pieces[b + MaxX],-7} " +
                                 $"{corner.y + pieces[b + MinZ],5}…{corner.y + pieces[b + MaxZ],-7} " + $"tp {wx} {pieces[b + SpotY] + 1} {wz}".PadRight(22) +
                                 $"{pieces[b + SpotRun],11}  {surfaceAt[z * Side + x],13}");
                }
            }
            finally{
                window.Dispose();
                pieces.Dispose();
                totals.Dispose();
                config.Dispose();
            }

            s.AppendLine("Slices (hall-slices.png): y " + string.Join(", ", SliceYs) + " from above, x to the right, z up; black hall air, grey terrain, blue open; hall-closeup.png: the largest hall, x–y slice (top left), z–y slice (bottom left), from above (right).");
            string text = s.ToString();
            File.WriteAllText(Path.Combine(OutputDir(), "hall-spots.txt"), text);
            TestContext.WriteLine(text);
        }

        private static readonly int[] SliceYs ={ 20, 40, 60 };

        private static string OutputDir(){
            string dir = Path.Combine(Directory.GetCurrentDirectory(), "Temp", "tuning-captures");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void WriteSlices(NativeArray<byte> window, string path){
            int width = Side * SliceYs.Length + 8 * (SliceYs.Length - 1);
            Texture2D tex = new(width, Side, TextureFormat.RGB24, false);
            Color32[] px = new Color32[tex.width * tex.height];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 255);
            for (int k = 0; k < SliceYs.Length; k++)
            for (int x = 0; x < Side; x++)
            for (int z = 0; z < Side; z++)
                px[z * tex.width + k * (Side + 8) + x] = window[(z * Side + x) * H + SliceYs[k]] switch{
                    0 => new Color32(150, 190, 235, 255),
                    1 => new Color32(130, 130, 130, 255),
                    2 => new Color32(15, 15, 15, 255),
                    _ => new Color32(220, 60, 20, 255)
                };
            tex.SetPixels32(px);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
        }

        /// <summary>
        ///     The largest hall up close, 3 pixels per voxel: on the left the x–y and the z–y slice through the middle of
        ///     its box (y 0 … 127, up is up), on the right the view from above at the middle of its y range.
        /// </summary>
        /// <summary>Where the search starts: "x,z" from Temp/hall-centre.txt when it exists (the running Editor sees no new environment), else the origin.</summary>
        private static float2 Centre(){
            const string path = "Temp/hall-centre.txt";
            string[] parts = File.Exists(path) ? File.ReadAllText(path).Trim().Split(',') : null;
            return parts is{ Length: 2 } && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                   float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)
                ? new float2(x, z)
                : float2.zero;
        }

        private static void WriteCloseUp(NativeArray<byte> window, NativeList<int> pieces, int b, string path){
            const int scale = 3, top = 128;
            int x0 = pieces[b + MinX], x1 = pieces[b + MaxX], z0 = pieces[b + MinZ], z1 = pieces[b + MaxZ];
            int sx = (x0 + x1) / 2, sz = (z0 + z1) / 2, sy = (pieces[b + MinY] + pieces[b + MaxY]) / 2;
            int w = x1 - x0 + 1, d = z1 - z0 + 1;
            int left = math.max(w, d), width = (left + 8 + w) * scale, height = math.max(2 * top + 8, d) * scale;
            Texture2D tex = new(width, height, TextureFormat.RGB24, false);
            Color32[] px = new Color32[width * height];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 255);
            void Put(int u, int v, byte s){
                Color32 c = s switch{
                    0 => new Color32(150, 190, 235, 255),
                    1 => new Color32(130, 130, 130, 255),
                    3 => new Color32(220, 60, 20, 255),
                    _ => new Color32(15, 15, 15, 255)
                };
                for (int a = 0; a < scale; a++)
                for (int e = 0; e < scale; e++)
                    px[(v * scale + e) * width + u * scale + a] = c;
            }

            for (int y = 0; y < top; y++){
                for (int x = 0; x < w; x++) Put(x, top + 8 + y, window[(sz * Side + x0 + x) * H + y]);
                for (int z = 0; z < d; z++) Put(z, y, window[((z0 + z) * Side + sx) * H + y]);
            }

            for (int x = 0; x < w; x++)
            for (int z = 0; z < d; z++)
                Put(left + 8 + x, z, window[((z0 + z) * Side + x0 + x) * H + sy]);
            tex.SetPixels32(px);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
        }

        /// <summary>The window's chunks on the interpreter (terrain and halls): their solid bytes and each column's highest solid voxel.</summary>
        private static void Run(CompiledNoiseGraph graph, in WorldGenConfig config, int2 corner, NativeArray<byte> window, int[] surfaceAt){
            const int count = Chunks * Chunks;
            DensityProbeResult[] results = new DensityProbeResult[count];
            NativeArray<DensityWorkCounters>[] counters = new NativeArray<DensityWorkCounters>[count];
            NativeArray<JobHandle> handles = new(count, Allocator.Temp);
            try{
                for (int k = 0; k < count; k++){
                    int2 origin = corner + new int2(k % Chunks, k / Chunks) * N;
                    DensityProbeJob<InterpretedPrograms> job = DensityProbe.Create<InterpretedPrograms>(graph, config, origin, DensityChunk.PassTerrain, out results[k]);
                    counters[k] = job.Counters;
                    handles[k] = job.Schedule();
                }

                JobHandle.CompleteAll(handles);
                for (int k = 0; k < count; k++){
                    int cx = k % Chunks, cz = k / Chunks;
                    NativeArray<byte> solid = results[k].Solid;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int from = (x * N + z) * H, column = (cz * N + z) * Side + cx * N + x;
                        NativeArray<byte>.Copy(solid, from, window, column * H, H);
                        int top = H - 1;
                        while (top > 0 && solid[from + top] != 1) top--;
                        surfaceAt[column] = top;
                    }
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
    }
}
