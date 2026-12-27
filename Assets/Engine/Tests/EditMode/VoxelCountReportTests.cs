using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     How many of a voxel with a model a generated chunk holds, and how many quads that makes: per surface biome over
    ///     the ground, per cave biome under it, with the fullest chunks as teleport targets. Prints values and sets no limits.
    /// </summary>
    [Category(TestTiers.Report)]
    [Explicit(TestTiers.ReportReason)]
    [Category(TestAreas.Terrain)]
    public class VoxelCountReportTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";
        private const int Size = DensityLayout.ChunkSize, Height = DensityLayout.Height;

        /// <summary>The voxels counted, by their asset name. RockSalt is a solid block, not a loose stone.</summary>
        private static readonly Regex Counted = new("^(Mushroom|BracketFungus|CoralBranch|CoralFan|CoralWallFan|PointedDripstone|PointedBasalt|Icicle|Rock$|RockMossy$)");

        [Test]
        [TestCase("wide", 0, 0, 96, 6)]
        [TestCase("mossy caves", 54, -108, 6, 1)]
        [TestCase("mossy caves", -72, 36, 6, 1)]
        [Timeout(900000)]
        public void ModelVoxels_PerChunk_Report(string what, int middleX, int middleZ, int radius, int step){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            FixtureVoxelIds ids = new();
            WorldGenConfig cfg = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath)
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent, ids.VariantOf, ids.InLiquidOf, ids.LayersOf);
            cfg.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref cfg, graph);
            try{
                BiomeLayout layout = BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath));
                // The base voxel per id: 0 not asked yet, -1 not counted.
                List<Voxel> voxels = new();
                Dictionary<ushort, int> of = new(){ [0] = -1 };
                int Of(ushort id){
                    if (of.TryGetValue(id, out int known)) return known;
                    Voxel v = ids.VoxelOf(id);
                    int at = -1;
                    if (v && Counted.IsMatch(v.name)){
                        at = voxels.IndexOf(v);
                        if (at < 0){
                            at = voxels.Count;
                            voxels.Add(v);
                        }
                    }

                    return of[id] = at;
                }

                // Per place (biome or cave biome): the chunks with it, and per voxel the count in every chunk.
                Dictionary<string, List<(Dictionary<int, int> n, int3 at)>> places = new();
                int chunks = 0;
                for (int cx = middleX - radius; cx <= middleX + radius; cx += step)
                for (int cz = middleZ - radius; cz <= middleZ + radius; cz += step){
                    int2 origin = new int2(cx, cz) * Size;
                    using DensityProbeResult p = DensityProbe.Run(graph, cfg, origin);
                    chunks++;
                    Dictionary<string, (Dictionary<int, int> n, int3 at)> here = new();
                    int[] columns = new int[256];
                    for (int c = 0; c < Size * Size; c++) columns[p.Surface[c]]++;
                    // A biome counts as here from a quarter of the chunk on, so that a thin edge does not lower its mean.
                    for (int b = 0; b < columns.Length; b++)
                        if (columns[b] >= Size * Size / 4) here[layout.NameOf(b)] = (new Dictionary<int, int>(), default);
                    for (int c = 0; c < Size * Size; c++){
                        int top = p.Heightmap[c];
                        for (int y = 1; y < Height; y++){
                            ushort id = p.Voxels[c * Height + y];
                            if (id == 0) continue;
                            int v = Of(id);
                            if (v < 0) continue;
                            int3 at = new(origin.x + c / Size, y, origin.y + c % Size);
                            string place = y > top ? layout.NameOf(p.Surface[c]) : "caves " + p.CaveBiomeOf(CaveBiomes.CellOf(at, cfg.Seed));
                            if (!here.TryGetValue(place, out (Dictionary<int, int> n, int3 at) e)) e = (new Dictionary<int, int>(), at);
                            e.n[v] = e.n.TryGetValue(v, out int n) ? n + 1 : 1;
                            here[place] = (e.n, at);
                        }
                    }

                    foreach (KeyValuePair<string, (Dictionary<int, int> n, int3 at)> e in here){
                        if (!places.TryGetValue(e.Key, out List<(Dictionary<int, int>, int3)> list)) places[e.Key] = list = new List<(Dictionary<int, int>, int3)>();
                        list.Add(e.Value);
                    }
                }

                int[] quads = voxels.Select(v => v.model ? VoxelModel.Parse(v.model.text, v.model.name).Bake().Count : 0).ToArray();
                StringBuilder sb = new($"{what}: {chunks} chunks round chunk ({middleX}, {middleZ}); a place is listed with the chunks that hold it\n");
                foreach (string place in places.Keys.OrderBy(k => k, StringComparer.Ordinal)){
                    List<(Dictionary<int, int> n, int3 at)> list = places[place];
                    if (list.All(e => e.n.Count == 0)) continue;
                    sb.AppendLine($"{place}, {list.Count} chunks:");
                    for (int v = 0; v < voxels.Count; v++){
                        (int n, int3 at)[] full = list.Select(e => (n: e.n.TryGetValue(v, out int n) ? n : 0, e.at)).OrderByDescending(e => e.n).ToArray();
                        if (full[0].n == 0) continue;
                        double mean = full.Average(e => (double)e.n);
                        sb.AppendLine($"  {voxels[v].name,-24} mean {mean,6:F1}  p95 {full[full.Length / 20].n,4}  most {full[0].n,4}  quads each {quads[v],3}, mean {mean * quads[v],7:F0}, most {full[0].n * quads[v],6}   " +
                                      string.Join("; ", full.Take(3).Where(e => e.n > 0).Select(e => $"{e.n} tp {e.at.x} {e.at.y + 2} {e.at.z}")));
                    }
                }

                TestContext.WriteLine(sb.ToString());
                UnityEngine.Debug.Log(sb.ToString());
            }
            finally{
                cfg.Dispose();
            }
        }
    }
}
