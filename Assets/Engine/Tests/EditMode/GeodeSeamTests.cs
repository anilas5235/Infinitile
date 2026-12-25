using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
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
    ///     The geodes at the chunks' borders (WorldGen v2 §10.6): the crystal, the hollow and the clusters are the same whichever
    ///     chunk computes a voxel, so no wall stands where a border cuts a geode, and no fluid over the border touches a hollow.
    ///     Seed 1337, shipped settings.
    /// </summary>
    public class GeodeSeamTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>
        ///     The chunks south-west of a sample's corner: a citrine geode on the border z = 608 and a celestine geode on the border
        ///     z = 1600, both in the shipped world, then a spot in plain rock, a karst, an ice and a volcanic cave region.
        /// </summary>
        private static readonly int2[] Places ={ new(0, 18), new(11, 49), new(2, 2), new(90, -36), new(-54, 54), new(-36, -36) };

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _config;
        private FixtureVoxelIds _ids;
        private HashSet<ushort> _crystals, _clusters;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            _graph = compile.Graph;
            _ids = new FixtureVoxelIds();
            _config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath)
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
            _config.Seed = DensityFixture.Seed;
            // What keeps to its chunk (pools, terraces, what stands in the caves) moves with a shifted window.
            _config.Caves.Decor.Enabled = false;
            _config.Caves.FloorPools = false;
            _config.Caves.RimstoneChance = 0f;
            _config.Caves.MossyPoolChance = 0f;
            DensityFixture.UseShippedSurface(ref _config, _graph);
            _crystals = new HashSet<ushort>();
            _clusters = new HashSet<ushort>();
            for (int k = 0; k < _config.Caves.GeodeCrystalCount; k++){
                _crystals.Add(_config.Caves.GeodeCrystals[k]);
                for (int f = 0; f < ClusterForms.Count; f++) _clusters.Add(_config.Caves.Clusters[k * ClusterForms.Count + f]);
            }

            Assert.AreEqual(4, _crystals.Count);
            Assert.Greater(_clusters.Count, 4);
        }

        [OneTimeTearDown]
        public void TearDown(){
            _config.Dispose();
            _graph?.Dispose();
        }

        private static int Index(int x, int y, int z){
            return (x * N + z) * H + y;
        }

        private bool Mine(ushort id){
            return _crystals.Contains(id) || _clusters.Contains(id);
        }

        private string Name(ushort id){
            return id == 0 ? "air" : _ids.Name(id);
        }

        /// <summary>
        ///     The world and the same world with its chunk borders half a chunk further: what lies on a border in one lies in the
        ///     middle of a chunk in the other. In every place where one of them has a geode's crystal or cluster, the other has the same.
        ///     Only a cluster on a hollow voxel that became crystal beside a fluid may be missing where that voxel lies over the border.
        /// </summary>
        [Test]
        public void Geodes_AreTheSameWhicheverChunkComputesAVoxel([Values(0, 1, 2, 3, 4, 5)] int place, [Values(false, true)] bool crowded){
            if (!crowded && place > 1) Assert.Ignore("the shipped chance only where a geode is known to stand on a border");
            WorldGenConfig cfg = _config;
            if (crowded) cfg.Caves.GeodeChance = 1f;
            const int half = N / 2;
            int geode = 0, differ = 0, onBorder = 0, onClosed = 0;
            Dictionary<string, int> kinds = new();
            StringBuilder firsts = new();
            for (int cx = 0; cx < 2; cx++)
            for (int cz = 0; cz < 2; cz++){
                int2 origin = (Places[place] + new int2(cx, cz)) * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, cfg, origin);
                foreach (int2 step in new[]{ new int2(half, 0), new int2(0, half), new int2(half, half) }){
                    using DensityProbeResult b = DensityProbe.Run(_graph, cfg, origin + step);
                    for (int x = step.x; x < N; x++)
                    for (int z = step.y; z < N; z++)
                    for (int y = 0; y < 96; y++){
                        ushort va = a.Voxels[Index(x, y, z)], vb = b.Voxels[Index(x - step.x, y, z - step.y)];
                        if (!Mine(va) && !Mine(vb)) continue;
                        geode++;
                        bool border = x == N - 1 || z == N - 1 || x == step.x || z == step.y || x == 0 || z == 0;
                        if (border) onBorder++;
                        if (va == vb) continue;
                        if (border && (_clusters.Contains(va) && vb == 0 && OnClosed(a, x, y, z) || _clusters.Contains(vb) && va == 0 && OnClosed(b, x - step.x, y, z - step.y))){
                            onClosed++;
                            continue;
                        }

                        differ++;
                        string kind = $"{Name(va)} / {Name(vb)}{(border ? "" : " (inside)")}";
                        kinds[kind] = kinds.TryGetValue(kind, out int n) ? n + 1 : 1;
                        if (differ <= 8) firsts.AppendLine($"  ({origin.x + x}, {y}, {origin.y + z}) step {step}: {Name(va)} / {Name(vb)}");
                    }
                }
            }

            string text = $"{geode} crystal and cluster voxels compared, {onBorder} of them beside a border, {onClosed} clusters missing at a fluid, {differ} differ: " +
                          string.Join(", ", kinds.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}")) + "\n" + firsts;
            TestContext.WriteLine(text);
            Assert.Greater(onBorder, 0, "a geode lies on a border");
            Assert.AreEqual(0, differ, text);
        }

        private static readonly int3[] Sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1), new(0, 1, 0), new(0, -1, 0) };

        /// <summary>Whether the voxel touches a crystal of its chunk that touches water or lava.</summary>
        private bool OnClosed(DensityProbeResult r, int x, int y, int z){
            foreach (int3 d in Sides){
                int3 q = new int3(x, y, z) + d;
                if (math.any(q < 0) || q.x >= N || q.z >= N || !_crystals.Contains(r.Voxels[Index(q.x, q.y, q.z)])) continue;
                foreach (int3 e in Sides){
                    int3 w = q + e;
                    if (math.any(w < 0) || w.x >= N || w.z >= N) continue;
                    ushort v = r.Voxels[Index(w.x, w.y, w.z)];
                    if (v == _config.WaterVoxel || v == _config.Caves.LavaVoxel) return true;
                }
            }

            return false;
        }

        /// <summary>
        ///     No water or lava lies beside a voxel a geode opened, in the chunk or over its border; some hollows end in
        ///     crystal at a fluid over the border.
        /// </summary>
        [Test]
        public void Geodes_OpenNoFluid([Values(2, 3, 4, 5)] int place){
            WorldGenConfig with = _config, without = _config;
            with.Caves.GeodeChance = 1f;
            with.Caves.GeodeMaxY = 24;
            without.Caves.Geodes = false;
            ushort water = _config.WaterVoxel, lava = _config.Caves.LavaVoxel;
            const int side = 6;
            DensityProbeResult[] on = new DensityProbeResult[side * side], off = new DensityProbeResult[side * side];
            int opened = 0, border = 0, closed = 0;
            List<string> leaks = new();
            try{
                for (int i = 0; i < side * side; i++){
                    int2 origin = (Places[place] + new int2(i / side, i % side)) * N;
                    on[i] = DensityProbe.Run(_graph, with, origin);
                    off[i] = DensityProbe.Run(_graph, without, origin);
                }

                for (int x = 0; x < side * N; x++)
                for (int z = 0; z < side * N; z++)
                for (int y = 1; y < 64; y++){
                    int at = x / N * side + z / N, i = Index(x % N, y, z % N);
                    ushort v = on[at].Voxels[i];
                    bool crystal = _crystals.Contains(v);
                    if (v != 0 && !crystal && !_clusters.Contains(v) || v == off[at].Voxels[i]) continue;
                    if (!crystal) opened++;
                    foreach (int3 d in Sides){
                        int3 q = new int3(x, y, z) + d;
                        if (math.any(q.xz < 0) || math.any(q.xz >= side * N)) continue;
                        bool over = q.x / N != x / N || q.z / N != z / N;
                        ushort w = on[q.x / N * side + q.z / N].Voxels[Index(q.x % N, q.y, q.z % N)];
                        if (crystal){
                            if (over && (w == water || w == lava)) closed++;
                            continue;
                        }

                        if (over) border++;
                        if (w == water || w == lava) leaks.Add($"{Name(w)} at {q + new int3(Places[place].x * N, 0, Places[place].y * N)}, open at {d}");
                    }
                }
            }
            finally{
                foreach (DensityProbeResult r in on.Concat(off)) r?.Dispose();
            }

            TestContext.WriteLine($"{opened} voxels opened, {border} faces over a border, {closed} faces of crystal with a fluid over the border, {leaks.Count} leaks");
            Assert.Greater(border, 100, "hollows cross the borders");
            Assert.Greater(closed, 0, "a fluid lies over a border");
            Assert.IsEmpty(leaks, string.Join("\n", leaks.Take(10)));
        }
    }
}
