using System.Collections.Generic;
using System.Linq;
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
    ///     The local fluid (§10.18, AD-189) on the shipped graph with a test node row that holds a flat disc lake at
    ///     y 200: inside the disc every terrain-air voxel below the level holds the fluid (water, or lava that never
    ///     freezes), in every chunk the disc crosses; outside it the water is the sea's, as without the row.
    /// </summary>
    public class LocalFluidTests{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Level = 200;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private BiomeSet _set;
        private List<FeatureType> _rows;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            // The shipped settings: their caves carve beside the lake (the rock skin keeps them off it) and they
            // name a lava voxel.
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            // The test row goes after the shipped rows: the strata bodies name their rows by index.
            _set = shipped.Biomes;
            _rows = shipped.Features;
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, new FixtureVoxelIds().Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _worldGen, _graph);
            Assert.IsTrue(_worldGen.Caves.Enabled && _worldGen.Caves.LavaVoxel != 0 && _worldGen.Caves.WaterSkin.x >= 1f,
                "the shipped settings carve caves with a rock skin and name a lava voxel");
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        private static FeatureType LakeRow(LocalFluidKind fluid){
            return new FeatureType{
                Name = "v6v_test_lake", CellSize = 1024, Rarity = 1f, Spacing = 0, RadiusMin = 0, RadiusMax = 40, Salt = 911, Shape = FeatureShape.Disc,
                ShapeRadiusMin = 24, ShapeRadiusMax = 30, ListRadiusScale = 1f, Fluid = fluid, FluidLevel = Level
            };
        }

        /// <summary>The shipped config with <paramref name="rows" /> after the shipped feature rows.</summary>
        private WorldGenConfig With(params FeatureType[] rows){
            WorldGenConfig cfg = _worldGen;
            cfg.Features = FeatureConfig.Create(_rows.Concat(rows).ToList(), _set, Allocator.Persistent);
            Assert.IsNull(FeatureList.Bind(cfg.Features, _graph));
            return cfg;
        }

        /// <summary>The lake near <paramref name="near" /> and the chunk origins its disc crosses.</summary>
        private Feature Lake(in WorldGenConfig cfg, int2 near, out int2[] chunks){
            Feature lake = FeatureList.Find(_graph, cfg, near - 600, near + 600).Where(f => f.Type == _rows.Count)
                .OrderBy(f => math.lengthsq((float2)(f.Centre - near))).First();
            HashSet<int2> set = new();
            foreach (int2 corner in new[]{ new int2(-1, -1), new int2(1, -1), new int2(-1, 1), new int2(1, 1) }){
                int2 c = lake.Centre + corner * lake.ShapeRadius;
                set.Add((int2)math.floor((float2)c / N) * N);
            }

            chunks = set.ToArray();
            return lake;
        }

        private static readonly int3[] Sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };

        private static long D2(int2 a, int2 b){
            long dx = a.x - b.x, dz = a.y - b.y;
            return dx * dx + dz * dz;
        }

        [Test]
        public void Lake_FillsTheTerrainAirBelowItsLevel_InEveryChunkItCrosses([Values(LocalFluidKind.Water, LocalFluidKind.Lava)] LocalFluidKind fluid){
            WorldGenConfig none = _worldGen;
            WorldGenConfig with = With(LakeRow(fluid));
            try{
                int sea = with.WaterLevel;
                ushort water = with.WaterVoxel, lava = with.Caves.LavaVoxel, ice = with.IceVoxel;
                int checkedChunks = 0;
                foreach (int2 near in new[]{ new int2(0, 0), new int2(3000, -2000) }){
                    Feature lake = Lake(with, near, out int2[] chunks);
                    Assert.That(lake.ShapeRadius, Is.InRange(24, 30));
                    long inside2 = (long)lake.ShapeRadius * lake.ShapeRadius, outside2 = (long)(lake.ShapeRadius + 1) * (lake.ShapeRadius + 1);
                    foreach (int2 origin in chunks){
                        using DensityProbeResult a = DensityProbe.Run(_graph, none, origin);
                        using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                        int filled = 0;
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            int c = x * N + z;
                            long d2 = D2(origin + new int2(x, z), lake.Centre);
                            for (int y = 0; y < H; y++){
                                int i = c * H + y;
                                if (d2 <= inside2){
                                    if (y >= Level || b.Solid[i] != 0) continue;
                                    if (b.Voxels[i] == 0) Assert.Fail($"chunk {origin} column ({x}, {z}) y {y}: terrain air below the lake's level");
                                    if (fluid == LocalFluidKind.Lava){
                                        if (b.Voxels[i] == ice) Assert.Fail($"chunk {origin} ({x}, {y}, {z}): lava never freezes");
                                        if (y >= sea && b.Voxels[i] != lava) Assert.Fail($"chunk {origin} ({x}, {y}, {z}): {b.Voxels[i]} instead of lava");
                                    }

                                    if (y >= sea && (b.Voxels[i] == water || b.Voxels[i] == lava)) filled++;
                                    // The rock skin (§10.17) keeps carved cave air off the lake.
                                    foreach (int3 d in Sides){
                                        int3 q = new int3(x, y, z) + d;
                                        if (math.any(q.xz < 0) || math.any(q.xz >= N) || q.y < 0 || q.y >= H) continue;
                                        if (b.Solid[(q.x * N + q.z) * H + q.y] == 2) Assert.Fail($"chunk {origin} ({q}): cave air beside the lake");
                                    }
                                }
                                else if (d2 > outside2 && y >= sea){
                                    if ((a.Voxels[i] == water) != (b.Voxels[i] == water)) Assert.Fail($"chunk {origin} ({x}, {y}, {z}): water outside the lake");
                                    if (b.Voxels[i] == lava && a.Voxels[i] != lava) Assert.Fail($"chunk {origin} ({x}, {y}, {z}): lava outside the lake");
                                }
                            }
                        }

                        if (filled > 0) checkedChunks++;
                    }
                }

                Assert.GreaterOrEqual(checkedChunks, 2, "the lakes fill voxels above the sea in at least two chunks");
            }
            finally{
                with.Features.Dispose();
            }
        }

        /// <summary>A shaped row without a fluid changes no voxel of the shipped graph (no terrain output reads the channels yet).</summary>
        [Test]
        public void ShapeWithoutFluid_ChangesNoVoxel(){
            WorldGenConfig none = _worldGen;
            WorldGenConfig with = With(LakeRow(LocalFluidKind.None));
            try{
                Feature lake = Lake(with, int2.zero, out int2[] chunks);
                Assert.Greater(lake.ShapeRadius, 0);
                foreach (int2 origin in chunks){
                    using DensityProbeResult a = DensityProbe.Run(_graph, none, origin);
                    using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                    Assert.IsTrue(a.Voxels.SequenceEqual(b.Voxels), $"chunk {origin}");
                }
            }
            finally{
                with.Features.Dispose();
            }
        }

        /// <summary>
        ///     W2-ID-02 for the feature field and the local fluid: arithmetic, square roots and divisions only, so every
        ///     machine computes the same bits (no trigonometry, exponentials, logarithms, powers or UnityEngine.Mathf).
        /// </summary>
        [Test]
        public void FeatureFieldAndLocalFluid_UseOnlyExactMath(){
            System.Text.RegularExpressions.Regex banned = new(@"math\.(sin|cos|tan|asin|acos|atan2?|sinh|cosh|tanh|exp2?|exp10|log2?|log10|pow|sincos)\s*\(|Mathf\.");
            foreach (string file in new[]{ "FeatureField.cs", "LocalFluid.cs" }){
                string path = System.IO.Path.Combine(UnityEngine.Application.dataPath, "Engine/Scripts/WorldGen/Geology", file);
                string[] lines = System.IO.File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++) Assert.IsFalse(banned.IsMatch(lines[i]), $"{file}:{i + 1}: {lines[i].Trim()}");
            }
        }
    }
}
