using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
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

        private static FeatureType LakeRow(LocalFluidKind fluid, int level = Level){
            return new FeatureType{
                Name = "v6v_test_lake", CellSize = 1024, Rarity = 1f, Spacing = 0, RadiusMin = 0, RadiusMax = 40, Salt = 911, Shape = FeatureShape.Disc,
                ShapeRadiusMin = 24, ShapeRadiusMax = 30, ListRadiusScale = 1f, Fluid = fluid, FluidLevel = level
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
            int2 lo = (int2)math.floor((float2)(lake.Centre - lake.ShapeRadius) / N), hi = (int2)math.floor((float2)(lake.Centre + lake.ShapeRadius) / N);
            List<int2> list = new();
            for (int cx = lo.x; cx <= hi.x; cx++)
            for (int cz = lo.y; cz <= hi.y; cz++)
                list.Add(new int2(cx, cz) * N);
            chunks = list.ToArray();
            return lake;
        }

        /// <summary>Probes of a set of chunks, looked up by world position.</summary>
        private sealed class Block : IDisposable{
            private readonly Dictionary<int2, DensityProbeResult> _chunks = new();

            public Block(CompiledNoiseGraph graph, in WorldGenConfig cfg, IEnumerable<int2> origins){
                foreach (int2 o in origins)
                    if (!_chunks.ContainsKey(o))
                        _chunks[o] = DensityProbe.Run(graph, cfg, o);
            }

            public DensityProbeResult this[int2 origin] => _chunks[origin];

            /// <summary>The probe holding world column <paramref name="column" />, null when none does; <paramref name="c" /> its column index.</summary>
            public DensityProbeResult At(int2 column, out int c){
                int2 origin = (int2)math.floor((float2)column / N) * N;
                int2 l = column - origin;
                c = l.x * N + l.y;
                return _chunks.TryGetValue(origin, out DensityProbeResult p) ? p : null;
            }

            public void Dispose(){
                foreach (DensityProbeResult p in _chunks.Values) p.Dispose();
            }
        }

        /// <summary>The voxels of land plants and tree trunks: none may stand in a lake.</summary>
        private static HashSet<ushort> LandFlora(in WorldGenConfig cfg){
            HashSet<ushort> set = new();
            for (int i = 0; i < cfg.FloraRules.Length; i++){
                FloraRuleDef r = cfg.FloraRules[i];
                if (r.WaterGround == 0 && r.MinHeightAboveWater >= 0 && r.Voxel != 0) set.Add(r.Voxel);
            }

            for (int i = 0; i < cfg.TreeVariants.Length; i++){
                set.Add(cfg.TreeVariants[i].TrunkVoxel);
                set.Add(cfg.TreeVariants[i].TrunkVoxelX);
                set.Add(cfg.TreeVariants[i].TrunkVoxelZ);
            }

            set.Remove(0);
            return set;
        }

        private static readonly int3[] Sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };

        private static long D2(int2 a, int2 b){
            long dx = a.x - b.x, dz = a.y - b.y;
            return dx * dx + dz * dz;
        }

        /// <summary>
        ///     Inside the disc every terrain-air voxel below the level holds the fluid, no land plant or trunk stands in
        ///     it, and no carved cave air touches it, also across the chunk borders (the rock skin of the neighbours, all
        ///     four sides and the diagonal); outside the disc the water and lava are those of the world without the row.
        /// </summary>
        [Test]
        public void Lake_FillsTheTerrainAirBelowItsLevel_InEveryChunkItCrosses([Values(LocalFluidKind.Water, LocalFluidKind.Lava)] LocalFluidKind fluid){
            WorldGenConfig none = _worldGen;
            WorldGenConfig with = With(LakeRow(fluid));
            try{
                int sea = with.WaterLevel;
                ushort water = with.WaterVoxel, lava = with.Caves.LavaVoxel, ice = with.IceVoxel;
                HashSet<ushort> land = LandFlora(with);
                Assert.Greater(land.Count, 0);
                int checkedChunks = 0, seamNeighbours = 0;
                foreach (int2 near in new[]{ new int2(0, 0), new int2(3000, -2000) }){
                    Feature lake = Lake(with, near, out int2[] chunks);
                    Assert.That(lake.ShapeRadius, Is.InRange(24, 30));
                    long inside2 = (long)lake.ShapeRadius * lake.ShapeRadius, outside2 = (long)(lake.ShapeRadius + 1) * (lake.ShapeRadius + 1);
                    // The disc's chunks and their neighbours, for the skin across the borders.
                    IEnumerable<int2> around = chunks.SelectMany(o => Enumerable.Range(0, 9).Select(k => o + new int2(k / 3 - 1, k % 3 - 1) * N));
                    using Block withBlock = new(_graph, with, around);
                    using Block noneBlock = new(_graph, none, chunks);
                    foreach (int2 origin in chunks){
                        DensityProbeResult a = noneBlock[origin], b = withBlock[origin];
                        int filled = 0;
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            int c = x * N + z;
                            long d2 = D2(origin + new int2(x, z), lake.Centre);
                            for (int y = 0; y < H; y++){
                                int i = c * H + y;
                                if (d2 < inside2){
                                    if (y >= Level || b.Solid[i] != 0) continue;
                                    ushort v = b.Voxels[i];
                                    if (v == 0) Assert.Fail($"chunk {origin} column ({x}, {z}) y {y}: terrain air below the lake's level");
                                    if (y >= sea && land.Contains(v)) Assert.Fail($"chunk {origin} ({x}, {y}, {z}): land plant or trunk {v} in the lake");
                                    if (fluid == LocalFluidKind.Lava){
                                        if (v == ice) Assert.Fail($"chunk {origin} ({x}, {y}, {z}): lava never freezes");
                                        if (y >= sea && v != lava) Assert.Fail($"chunk {origin} ({x}, {y}, {z}): {v} instead of lava");
                                    }

                                    if (y >= sea && (v == water || v == lava)) filled++;
                                    // The rock skin (§10.17) keeps carved cave air off the lake, in this chunk and its neighbours.
                                    foreach (int3 d in Sides){
                                        int3 q = new int3(origin.x + x, y, origin.y + z) + d;
                                        if (q.y < 0 || q.y >= H) continue;
                                        DensityProbeResult n = withBlock.At(q.xz, out int qc);
                                        if (n == null) continue;
                                        if (n != b) seamNeighbours++;
                                        if (n.Solid[qc * H + q.y] == 2) Assert.Fail($"world {q}: cave air beside the lake (chunk {origin} column ({x}, {z}))");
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
                Assert.Greater(seamNeighbours, 0, "the lakes reach a chunk border");
            }
            finally{
                with.Features.Dispose();
            }
        }

        /// <summary>
        ///     A water lake high enough to be cold freezes at its surface (ice at level − 1 where the column is open, with
        ///     snow or air on it, never water above); a lava lake there never does.
        /// </summary>
        [Test]
        public void Lake_FreezesWhenCold_LavaNever([Values(LocalFluidKind.Water, LocalFluidKind.Lava)] LocalFluidKind fluid){
            const int level = 400;
            WorldGenConfig with = With(LakeRow(fluid, level));
            try{
                ushort water = with.WaterVoxel, lava = with.Caves.LavaVoxel, ice = with.IceVoxel;
                int frozen = 0, open = 0;
                foreach (int2 near in new[]{ new int2(0, 0), new int2(3000, -2000) }){
                    Feature lake = Lake(with, near, out int2[] chunks);
                    long inside2 = (long)lake.ShapeRadius * lake.ShapeRadius;
                    using Block block = new(_graph, with, chunks);
                    foreach (int2 origin in chunks){
                        DensityProbeResult b = block[origin];
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            int c = x * N + z;
                            if (D2(origin + new int2(x, z), lake.Centre) >= inside2 || b.Heightmap[c] >= level - 2) continue;
                            open++;
                            ushort top = b.Voxels[c * H + level - 1], above = b.Voxels[c * H + level];
                            if (above == water || above == lava) Assert.Fail($"chunk {origin} column ({x}, {z}): fluid above the lake's level");
                            if (fluid == LocalFluidKind.Lava){
                                for (int y = with.WaterLevel; y < level; y++)
                                    if (b.Voxels[c * H + y] == ice)
                                        Assert.Fail($"chunk {origin} ({x}, {y}, {z}): lava never freezes");
                                continue;
                            }

                            if (top != ice) continue;
                            frozen++;
                            ushort under = b.Voxels[c * H + level - 2];
                            if (under != water && b.Solid[c * H + level - 2] == 0) Assert.Fail($"chunk {origin} column ({x}, {z}): {under} under the ice");
                        }
                    }
                }

                Assert.Greater(open, 0, "the lakes have open columns");
                if (fluid == LocalFluidKind.Water) Assert.Greater(frozen, 0, $"a lake at y {level} freezes somewhere ({open} open columns)");
            }
            finally{
                with.Features.Dispose();
            }
        }

        /// <summary>
        ///     Two neighbouring chunks (all four sides and the diagonal) give every column their maps share the same level
        ///     and kind (AD-189): the map is a function of the records, and both chunks list the same lakes.
        /// </summary>
        [Test]
        public unsafe void LocalFluidMaps_AgreeAcrossAllBordersAndTheDiagonal(){
            FeatureType dense = LakeRow(LocalFluidKind.Water);
            dense.Name = "v6v_test_lakes";
            // Cells of 96 keep the chunk list's worst case inside its capacity beside the shipped rows (the geothermal
            // fields list up to 11 parts each, DEC-859); the lakes still cross every border.
            dense.CellSize = 96;
            FeatureType lavaRow = LakeRow(LocalFluidKind.Lava, Level + 10);
            lavaRow.CellSize = 96;
            lavaRow.Salt = 912;
            WorldGenConfig with = With(dense, lavaRow);
            NativeArray<short> levelA = new(LocalFluid.Columns, Allocator.Temp), levelB = new(LocalFluid.Columns, Allocator.Temp);
            NativeArray<byte> kindA = new(LocalFluid.Columns, Allocator.Temp), kindB = new(LocalFluid.Columns, Allocator.Temp);
            try{
                int sea = with.WaterLevel, shared = 0, held = 0, lavaHeld = 0;
                FeatureTypeDef* types = (FeatureTypeDef*)with.Features.Types.GetUnsafeReadOnlyPtr();
                foreach (int2 centre in new[]{ new int2(0, 0), new int2(2048, -1024) })
                foreach (int2 n in new[]{ new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1), new int2(1, 1) }){
                    int2 oa = centre, ob = centre + n * N;
                    using DensityProbeResult pa = DensityProbe.Run(_graph, with, oa, DensityChunk.PassP1);
                    using DensityProbeResult pb = DensityProbe.Run(_graph, with, ob, DensityChunk.PassP1);
                    DensityChunkBuffers a = Map(pa, types, oa, levelA, kindA), b = Map(pb, types, ob, levelB, kindB);
                    for (int x = -LocalFluid.Ring; x < N + LocalFluid.Ring; x++)
                    for (int z = -LocalFluid.Ring; z < N + LocalFluid.Ring; z++){
                        int bx = x - n.x * N, bz = z - n.y * N;
                        if (!LocalFluid.Covers(bx, bz)) continue;
                        int la = LocalFluid.Level(a, x, z, sea), lb = LocalFluid.Level(b, bx, bz, sea);
                        bool va = LocalFluid.IsLava(a, x, z, sea), vb = LocalFluid.IsLava(b, bx, bz, sea);
                        if (la != lb || va != vb)
                            Assert.Fail($"chunk {oa} column ({x}, {z}) / neighbour {ob} ({bx}, {bz}): level {la} / {lb}, lava {va} / {vb}");
                        shared++;
                        if (la > sea) held++;
                        if (va) lavaHeld++;
                    }
                }

                TestContext.WriteLine($"{shared} shared map columns, {held} under a lake, {lavaHeld} of them lava");
                Assert.Greater(held, 0, "the lakes reach the shared columns");
                Assert.Greater(lavaHeld, 0, "a lava lake reaches the shared columns");
            }
            finally{
                levelA.Dispose();
                levelB.Dispose();
                kindA.Dispose();
                kindB.Dispose();
                with.Features.Dispose();
            }
        }

        /// <summary>The chunk's local fluid map from its probed list, in <paramref name="level" /> and <paramref name="kind" />.</summary>
        private static unsafe DensityChunkBuffers Map(DensityProbeResult p, FeatureTypeDef* types, int2 origin, NativeArray<short> level, NativeArray<byte> kind){
            DensityChunkBuffers b = default;
            b.Features = (Feature*)p.Features.GetUnsafeReadOnlyPtr();
            b.FeatureCount = p.FeatureCount;
            b.LocalLevel = (short*)level.GetUnsafePtr();
            b.LocalKind = (byte*)kind.GetUnsafePtr();
            LocalFluid.Build(types, origin, ref b);
            return b;
        }

        /// <summary>
        ///     A shaped row without a fluid changes no voxel away from its disc: its weight smooths the terrain only where
        ///     it is above 0 (inside the disc), plus the reach of a lattice cell and a canopy.
        /// </summary>
        [Test]
        public void ShapeWithoutFluid_ChangesNoVoxelAwayFromItsDisc(){
            WorldGenConfig none = _worldGen;
            WorldGenConfig with = With(LakeRow(LocalFluidKind.None));
            try{
                Feature lake = Lake(with, int2.zero, out int2[] chunks);
                Assert.Greater(lake.ShapeRadius, 0);
                long away2 = (long)(lake.ShapeRadius + 12) * (lake.ShapeRadius + 12);
                int compared = 0;
                foreach (int2 origin in chunks){
                    using DensityProbeResult a = DensityProbe.Run(_graph, none, origin);
                    using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        if (D2(origin + new int2(x, z), lake.Centre) < away2) continue;
                        int c = x * N + z;
                        for (int y = 0; y < H; y++)
                            if (a.Voxels[c * H + y] != b.Voxels[c * H + y])
                                Assert.Fail($"chunk {origin} ({x}, {y}, {z}): changed away from the disc");
                        compared++;
                    }
                }

                Assert.Greater(compared, 0, "columns away from the disc were compared");
            }
            finally{
                with.Features.Dispose();
            }
        }

        /// <summary>
        ///     W2-ID-02 for the feature field, the volcano shapes, the island shapes, the colour springs, the volcano's underground, the lava tubes and the local fluid: arithmetic, square roots and divisions only, so every
        ///     machine computes the same bits (no trigonometry, exponentials, logarithms, powers or UnityEngine.Mathf).
        /// </summary>
        [Test]
        public void FeatureFieldAndLocalFluid_UseOnlyExactMath(){
            System.Text.RegularExpressions.Regex banned = new(@"math\.(sin|cos|tan|asin|acos|atan2?|sinh|cosh|tanh|exp2?|exp10|log2?|log10|pow|sincos)\s*\(|Mathf\.");
            foreach (string file in new[]{ "Geology/FeatureField.cs", "Geology/LocalFluid.cs", "Geology/VolcanoShapes.cs", "Geology/RelativeShapes.cs", "Geology/IslandShapes.cs", "Geology/ColourSprings.cs", "Geology/VolcanoUnderground.cs", "Caves/LavaTubes.cs" }){
                string path = System.IO.Path.Combine(UnityEngine.Application.dataPath, "Engine/Scripts/WorldGen", file);
                string[] lines = System.IO.File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++) Assert.IsFalse(banned.IsMatch(lines[i]), $"{file}:{i + 1}: {lines[i].Trim()}");
            }
        }
    }
}
