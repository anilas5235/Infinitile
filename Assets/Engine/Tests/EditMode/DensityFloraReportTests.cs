using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The flora of the shipped world (P8) over a square of chunks around the origin: per surface biome the columns,
    ///     the trees, multi-block plants and single-block plants per 1000 columns, and look spots (the first trees per biome
    ///     whose crown crosses a chunk border, as <c>tp</c> lines), and a hash of every voxel of the chunks, so a change that
    ///     must keep the flora bit for bit can show it. Prints values and sets no limits.
    /// </summary>
    [Category(TestTiers.Report)]
    [Explicit(TestTiers.ReportReason)]
    [Category(TestAreas.Flora)]
    public class DensityFloraReportTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";
        private const int Size = DensityLayout.ChunkSize;
        private const int Height = DensityLayout.Height;
        private const int Radius = 24; // chunks, every Step-th
        private const int Step = 3;

        [Test]
        public void FloraByBiome_Report(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            FixtureVoxelIds ids = new();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            cfg.Seed = DensityFixture.Seed;
            ids = DensityFixture.UseShippedSurface(ref cfg, graph);
            try{
                HashSet<ushort> trunks = new();
                for (int i = 0; i < cfg.TreeVariants.Length; i++){
                    trunks.Add(cfg.TreeVariants[i].TrunkVoxel);
                    trunks.Add(cfg.TreeVariants[i].TrunkVoxelX);
                    trunks.Add(cfg.TreeVariants[i].TrunkVoxelZ);
                }

                trunks.Remove(0);
                int biomes = cfg.BiomeCount;
                long[] columns = new long[biomes], trees = new long[biomes], multi = new long[biomes], plants = new long[biomes];
                List<string>[] spots = Enumerable.Range(0, biomes).Select(_ => new List<string>()).ToArray();
                FloraWorkCounters total = default;
                int side = FloraPass.ProbeGridSide, off = DensityLayout.FloraRing;
                int chunks = 0;
                ulong hash = 14695981039346656037UL;
                for (int cx = -Radius; cx <= Radius; cx += Step)
                for (int cz = -Radius; cz <= Radius; cz += Step){
                    int2 origin = new int2(cx, cz) * Size;
                    using DensityProbeResult p = DensityProbe.RunFlora(graph, cfg, origin);
                    chunks++;
                    total.Add(p.Counters.Flora);
                    for (int i = 0; i < DensityLayout.Voxels; i++) hash = (hash ^ p.Voxels[i]) * 1099511628211UL;
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++){
                        int c = x * Size + z, b = p.Surface[c];
                        if (b >= biomes) continue;
                        columns[b]++;
                        int rule = p.FloraRule[(x + off) * side + z + off];
                        byte anchor = p.FloraAnchor[(x + off) * side + z + off];
                        if (rule < 0) continue;
                        if (!FloraPlacement.IsMultiBlock(rule, cfg)){
                            // A placed plant: its voxel stands over the top (or on the water).
                            int top = p.Heightmap[c];
                            ushort v = cfg.FloraRules[rule].Voxel;
                            bool placed = false;
                            for (int y = math.max(top + 1, 0); y < math.min(Height, math.max(top + 2, cfg.WaterLevel + 1)) && !placed; y++)
                                placed = p.Voxels[c * Height + y] == v;
                            if (placed) plants[b]++;
                            continue;
                        }

                        if (anchor == 0) continue;
                        int t = p.Heightmap[c];
                        bool tree = t + 1 < Height && trunks.Contains(p.Voxels[c * Height + t + 1]);
                        if (tree) trees[b]++;
                        else multi[b]++;
                        if (tree && spots[b].Count < 3 && (x <= 2 || z <= 2 || x >= Size - 3 || z >= Size - 3))
                            spots[b].Add($"tp {origin.x + x} {t + 2} {origin.y + z}");
                    }
                }

                StringBuilder sb = new();
                sb.AppendLine($"Flora report, seed {cfg.Seed}, {chunks} chunks (every {Step}th within ±{Radius} chunks):");
                sb.AppendLine("biome            columns   trees/1000  multi/1000  plants/1000   border tree spots");
                for (int b = 0; b < biomes; b++){
                    if (columns[b] == 0) continue;
                    string name = b < shipped.Biomes.Biomes.Count && shipped.Biomes.Biomes[b] ? shipped.Biomes.Biomes[b].name : $"biome {b}";
                    double k = 1000.0 / columns[b];
                    sb.AppendLine($"{name,-16} {columns[b],8}   {trees[b] * k,9:F2}  {multi[b] * k,9:F2}  {plants[b] * k,10:F1}   {string.Join("; ", spots[b])}");
                }

                sb.AppendLine(total.ToString());
                sb.AppendLine($"flora voxel hash over {chunks} chunks: 0x{hash:X16}");
                TestContext.WriteLine(sb.ToString());
                UnityEngine.Debug.Log(sb.ToString());
            }
            finally{
                cfg.Dispose();
            }
        }
    }
}
