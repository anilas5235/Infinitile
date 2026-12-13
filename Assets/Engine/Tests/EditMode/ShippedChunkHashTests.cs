using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The shipped world pinned: the voxels of two fixture chunks per class, generated with the shipped settings
    ///     (graph, surface rules, caves, aquifers, rock skin, strata, ponds, logs and flora), and the shipped feature
    ///     rows' features with their centre in a 16 × 16 km square (the chunks' own lists are mostly empty). A
    ///     change that must not touch the shipped world keeps both hashes; one that does re-records them on purpose.
    /// </summary>
    public class ShippedChunkHashTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        /// <summary>FNV-1a over every voxel of the chunks, in class order.</summary>
        private const ulong ExpectedVoxels = 0xC168C38E98B1C399UL;

        /// <summary>FNV-1a over the features with their centre in the square (type, centre, radius), sorted.</summary>
        private const ulong ExpectedLists = 0x5954CF00C380EE4AUL;

        private const ulong Offset = 14695981039346656037UL, Prime = 1099511628211UL;

        [Test]
        public void ShippedChunks_VoxelsAndFeatureListsKeepTheirHashes(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, new FixtureVoxelIds().Id, Allocator.Persistent);
            cfg.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref cfg, graph);
            try{
                ulong voxels = Offset, lists = Offset;
                int chunks = 0;
                // The list of a large rectangle, cut to the centres inside it, so a wider list margin keeps the hash.
                int2 lo = new(-8192, -8192), hi = new(8191, 8191);
                Feature[] all = FeatureList.Find(graph, cfg, lo, hi).Where(f => math.all(f.Centre >= lo) && math.all(f.Centre <= hi))
                    .OrderBy(f => f.Type).ThenBy(f => f.Centre.x).ThenBy(f => f.Centre.y).ToArray();
                foreach (Feature f in all)
                foreach (int v in new[]{ f.Type, f.Centre.x, f.Centre.y, f.Radius })
                    lists = (lists ^ (uint)v) * Prime;
                StringBuilder sb = new();
                foreach (DensityChunkClass c in DensityFixture.Classes)
                foreach (int2 chunk in DensityFixture.Chunks(c).Take(2)){
                    int2 origin = chunk * DensityLayout.ChunkSize;
                    using DensityProbeResult p = DensityProbe.RunFlora(graph, cfg, origin);
                    ulong own = Offset;
                    for (int i = 0; i < DensityLayout.Voxels; i++) own = (own ^ p.Voxels[i]) * Prime;
                    voxels = (voxels ^ own) * Prime;
                    sb.AppendLine($"{c} {chunk}: voxels 0x{own:X16}, {p.FeatureCount} listed features");
                    chunks++;
                }

                sb.Insert(0, $"shipped chunks: {chunks}, voxel hash 0x{voxels:X16}, list hash 0x{lists:X16} over {all.Length} features in the square\n");
                TestContext.WriteLine(sb.ToString());
                UnityEngine.Debug.Log(sb.ToString());
                Assert.AreEqual(ExpectedVoxels, voxels, $"the shipped voxels moved: 0x{voxels:X16}");
                Assert.AreEqual(ExpectedLists, lists, $"the shipped feature lists moved: 0x{lists:X16}");
            }
            finally{
                cfg.Dispose();
            }
        }
    }
}
