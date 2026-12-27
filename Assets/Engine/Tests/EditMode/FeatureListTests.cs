using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The feature framework of WorldGen v2 (§10.11, AD-67) on the shipped graph: the chunk's list (generated
    ///     code) equals <see cref="FeatureList.Find" /> (interpreter) on every rectangle that overlaps it, across all four
    ///     borders and the diagonal with a radius-800 row (a volcano's size); the order of the search does not matter; the
    ///     spacing follows its non-transitive rule; the rarity matches its row; the voxels (geodes included, AD-58) do not
    ///     change; the validator refuses a condition on a feature output (AD-68).
    /// </summary>
    [Category(TestAreas.Terrain)]
    public class FeatureListTests{
        private const int Size = DensityLayout.ChunkSize;

        private CompiledNoiseGraph _graph;
        private GeneratorConfig _config;
        private BiomeSet _set;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _set = AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath);
            _config = TestFixtures.CreateGeneratorConfig(Allocator.Persistent);
            _config.WorldGen.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _config.WorldGen, _graph);
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            TestFixtures.DisposeGeneratorConfig(ref _config);
        }

        /// <summary>The volcano-sized row: radius 700…800, so one feature reaches many chunks.</summary>
        private static FeatureType BigRow => new(){ Name = "test_big", CellSize = 512, Rarity = 1f, Spacing = 600, RadiusMin = 700, RadiusMax = 800, Salt = 901 };

        /// <summary>A dense row with a province set and a height condition, so the point program decides in every chunk.</summary>
        private static FeatureType ConditionRow => new(){
            Name = "test_cond", CellSize = 128, Rarity = .5f, Spacing = 200, RadiusMin = 10, RadiusMax = 20, Salt = 902,
            Provinces = ProvinceMask.Shield | ProvinceMask.OldSea,
            Conditions = new List<FeatureCondition>{ new(){ Output = GraphOutputs.SurfaceUnfeatured, Min = 110f, Max = 400f } }
        };

        /// <summary>The fixture config with <paramref name="rows" /> as its feature rows, bound to the graph; dispose only its <c>Features</c>.</summary>
        private WorldGenConfig With(params FeatureType[] rows){
            WorldGenConfig cfg = _config.WorldGen;
            cfg.Features = FeatureConfig.Create(rows, _set, Allocator.Persistent);
            Assert.IsNull(FeatureList.Bind(cfg.Features, _graph));
            return cfg;
        }

        private static HashSet<Feature> Set(IEnumerable<Feature> features){
            HashSet<Feature> set = new();
            foreach (Feature f in features) Assert.IsTrue(set.Add(f), $"{f} is listed twice");
            return set;
        }

        private static Feature[] ChunkList(DensityProbeResult probe){
            return probe.Features.GetSubArray(0, probe.FeatureCount).ToArray();
        }

        /// <summary>The features of <paramref name="all" /> that the chunk at <paramref name="origin" /> must list: centres within their type's margin.</summary>
        private static HashSet<Feature> ExpectedFor(IEnumerable<Feature> all, in FeatureConfig features, int2 origin){
            HashSet<Feature> set = new();
            foreach (Feature f in all){
                int m = features.Types[f.Type].ListMargin;
                if (math.all(f.Centre >= origin - m) && math.all(f.Centre <= origin + (Size - 1) + m)) set.Add(f);
            }

            return set;
        }

        /// <summary>
        ///     The chunk (generated code) and a large rectangle around it (interpreter) list the same features, bit for bit,
        ///     for the chunk and its neighbours across all four borders and the diagonal; the radius-800 row crosses them all.
        /// </summary>
        [Test]
        public void ChunkLists_EqualTheRectangleAcrossAllBordersAndTheDiagonal(){
            WorldGenConfig cfg = With(BigRow, ConditionRow);
            try{
                int2 start = new(2048, -1536);
                Feature[] big = FeatureList.Find(_graph, cfg, start - 4096, start + 4096);
                // The chunks sit on a feature of the condition row, so both rows cross their borders.
                Feature anchor = big.Where(f => f.Type == 1 && math.all(math.abs(f.Centre - start) < 3000))
                    .OrderBy(f => (long)(f.Centre.x - start.x) * (f.Centre.x - start.x) + (long)(f.Centre.y - start.y) * (f.Centre.y - start.y)).First();
                int2 centre = (int2)math.floor((float2)anchor.Centre / Size) * Size;
                int2[] chunks ={ centre, centre + new int2(Size, 0), centre - new int2(Size, 0), centre + new int2(0, Size), centre - new int2(0, Size), centre + Size };
                int bigSeen = 0, conditionSeen = 0;
                foreach (int2 origin in chunks){
                    using DensityProbeResult probe = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
                    HashSet<Feature> chunk = Set(ChunkList(probe));
                    HashSet<Feature> expected = ExpectedFor(big, cfg.Features, origin);
                    Assert.IsTrue(expected.SetEquals(chunk),
                        $"chunk {origin}: missing [{string.Join("; ", expected.Except(chunk))}], extra [{string.Join("; ", chunk.Except(expected))}]");
                    bigSeen += chunk.Count(f => f.Type == 0);
                    conditionSeen += chunk.Count(f => f.Type == 1);
                }

                Assert.Greater(bigSeen, chunks.Length, "the radius-800 row reaches every chunk, most more than once");
                Assert.Greater(conditionSeen, 0, "the condition row lists some features near these chunks");
                Assert.Greater(big.Count(f => f.Type == 1), 20);
            }
            finally{
                cfg.Features.Dispose();
            }
        }

        /// <summary>The chunk's list in the interpreter equals the one in the generated code (the point program's values agree).</summary>
        [Test]
        public void ChunkList_IsTheSameInTheInterpreter(){
            WorldGenConfig cfg = With(BigRow, ConditionRow);
            try{
                foreach (int2 origin in new[]{ new int2(0, 0), new int2(-4096, 2048), new int2(9984, -7040) }){
                    using DensityProbeResult generated = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
                    using DensityProbeResult interpreted = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1, true);
                    CollectionAssert.AreEqual(ChunkList(generated), ChunkList(interpreted), $"chunk {origin}");
                }
            }
            finally{
                cfg.Features.Dispose();
            }
        }

        /// <summary>The search order never matters: backwards, and split into four quadrants, the list is the same.</summary>
        [Test]
        public void List_DoesNotDependOnTheSearchOrder(){
            WorldGenConfig cfg = With(BigRow, ConditionRow);
            try{
                int2 lo = new(-3000, -1000), hi = new(1999, 3999);
                HashSet<Feature> forward = Set(FeatureList.Find(_graph, cfg, lo, hi));
                HashSet<Feature> backward = Set(FeatureList.Find(_graph, cfg, lo, hi, true));
                Assert.IsTrue(forward.SetEquals(backward), "backwards");

                int2 mid = (lo + hi) / 2;
                HashSet<Feature> quadrants = new();
                foreach ((int2 a, int2 b) in new[]{ (lo, mid), (new int2(mid.x + 1, lo.y), new int2(hi.x, mid.y)), (new int2(lo.x, mid.y + 1), new int2(mid.x, hi.y)), (mid + 1, hi) })
                    quadrants.UnionWith(FeatureList.Find(_graph, cfg, a, b));
                Assert.IsTrue(forward.SetEquals(quadrants), "the union of the quadrants");
                Assert.Greater(forward.Count, 10);
            }
            finally{
                cfg.Features.Dispose();
            }
        }

        /// <summary>
        ///     Without conditions, the list is exactly the brute-force rule: every raw candidate (rarity passed) that no raw
        ///     candidate of higher priority lies closer to than the spacing, whether or not that one survives (not transitive).
        /// </summary>
        [Test]
        public void Spacing_FollowsTheNonTransitiveRule(){
            FeatureType row = new(){ Name = "test_spacing", CellSize = 64, Rarity = .7f, Spacing = 150, RadiusMin = 0, RadiusMax = 0, Salt = 903 };
            WorldGenConfig cfg = With(row);
            try{
                FeatureTypeDef t = cfg.Features.Types[0];
                int2 lo = new(-1024, -512), hi = new(1023, 1535);
                HashSet<Feature> found = Set(FeatureList.Find(_graph, cfg, lo, hi));

                FeatureList.CellRange(lo, hi, t.SearchMargin, t.CellSize, out int2 first, out int2 last);
                List<(int2 cell, int2 centre, uint hash, uint priority)> raw = new();
                for (int gz = first.y; gz <= last.y; gz++)
                for (int gx = first.x; gx <= last.x; gx++)
                    if (FeatureList.Candidate(t, cfg.Seed, gx, gz, out int2 c, out uint h, out uint p))
                        raw.Add((new int2(gx, gz), c, h, p));
                HashSet<Feature> expected = new();
                int droppedBySpacing = 0, droppedByDroppedOnly = 0;
                foreach (var a in raw){
                    if (math.any(a.centre < lo - t.ListMargin) || math.any(a.centre > hi + t.ListMargin)) continue;
                    bool Outranks((int2 cell, int2 centre, uint hash, uint priority) b) =>
                        b.priority != a.priority ? b.priority > a.priority : b.cell.y != a.cell.y ? b.cell.y > a.cell.y : b.cell.x > a.cell.x;
                    var blockers = raw.Where(b => !b.cell.Equals(a.cell) && Outranks(b) && math.lengthsq((float2)(b.centre - a.centre)) < t.Spacing * t.Spacing).ToList();
                    if (blockers.Count > 0){
                        droppedBySpacing++;
                        continue;
                    }

                    expected.Add(new Feature{ Type = 0, Centre = a.centre, Radius = 0, Hash = a.hash, Parent = -1 });
                }

                // Count drops whose every blocker is itself dropped: a transitive rule would have kept them.
                foreach (var a in raw){
                    if (math.any(a.centre < lo) || math.any(a.centre > hi)) continue;
                    bool Outranks((int2 cell, int2 centre, uint hash, uint priority) b) =>
                        b.priority != a.priority ? b.priority > a.priority : b.cell.y != a.cell.y ? b.cell.y > a.cell.y : b.cell.x > a.cell.x;
                    var blockers = raw.Where(b => !b.cell.Equals(a.cell) && Outranks(b) && math.lengthsq((float2)(b.centre - a.centre)) < t.Spacing * t.Spacing).ToList();
                    if (blockers.Count > 0 && blockers.All(b => !expected.Any(e => e.Centre.Equals(b.centre)))) droppedByDroppedOnly++;
                }

                Assert.IsTrue(expected.SetEquals(found), $"missing [{string.Join("; ", expected.Except(found).Take(5))}], extra [{string.Join("; ", found.Except(expected).Take(5))}]");
                Assert.Greater(droppedBySpacing, 0);
                Assert.Greater(droppedByDroppedOnly, 0, "some candidates are dropped by a candidate that is itself dropped (not transitive)");
                foreach (Feature a in found)
                foreach (Feature b in found)
                    if (!a.Equals(b) && math.all(a.Centre >= lo) && math.all(a.Centre <= hi) && math.all(b.Centre >= lo) && math.all(b.Centre <= hi))
                        Assert.GreaterOrEqual(math.lengthsq((float2)(a.Centre - b.Centre)), (float)t.Spacing * t.Spacing, $"{a} and {b}");
            }
            finally{
                cfg.Features.Dispose();
            }
        }

        /// <summary>A row without spacing or conditions holds one feature in a share Rarity of its cells (binomial, ±5σ), each on the lattice inside its cell.</summary>
        [Test]
        public void Rarity_MatchesItsRow([Values(.05f, .3f, .9f)] float rarity){
            FeatureType row = new(){ Name = "test_rarity", CellSize = 64, Rarity = rarity, RadiusMin = 0, RadiusMax = 0, Salt = 904 };
            WorldGenConfig cfg = With(row);
            try{
                const int side = 160; // cells per axis
                int2 lo = new(-80 * 64), hi = lo + side * 64 - 1;
                Feature[] found = FeatureList.Find(_graph, cfg, lo, hi).Where(f => math.all(f.Centre >= lo) && math.all(f.Centre <= hi)).ToArray();
                double n = side * side, mean = n * rarity, sigma = Math.Sqrt(n * rarity * (1 - rarity));
                Assert.That(found.Length, Is.InRange(mean - 5 * sigma, mean + 5 * sigma), $"{found.Length} of {n} cells at rarity {rarity}");
                foreach (Feature f in found) Assert.IsTrue(GraphPoints.IsSnapped(f.Centre), $"{f} lies off the lattice");
                Assert.AreEqual(found.Length, found.Select(f => (int2)math.floor((float2)f.Centre / 64f)).Distinct().Count(), "one feature per cell");
            }
            finally{
                cfg.Features.Dispose();
            }
        }

        /// <summary>
        ///     The list alone changes no voxel: the chunks with and without feature rows are the same,
        ///     geodes included (they keep their own cells, AD-58).
        /// </summary>
        [Test]
        public void FeatureList_ChangesNoVoxel_GeodesIncluded(){
            WorldGenConfig none = _config.WorldGen;
            none.Features = FeatureConfig.Empty(Allocator.Persistent);
            WorldGenConfig with = With(BigRow, ConditionRow);
            try{
                foreach (int2 origin in new[]{ new int2(0, 0), new int2(2048, -1536), new int2(-6400, 4096) }){
                    using DensityProbeResult a = DensityProbe.Run(_graph, none, origin);
                    using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                    Assert.AreEqual(0, a.FeatureCount);
                    Assert.Greater(b.FeatureCount, 0);
                    Assert.IsTrue(a.Voxels.SequenceEqual(b.Voxels), $"chunk {origin}: the voxels differ");
                }
            }
            finally{
                none.Features.Dispose();
                with.Features.Dispose();
            }
        }

        /// <summary>AD-68's cycle rule: a condition on a feature output (feature_…) is refused by the validator, the builder and the binding.</summary>
        [Test]
        public void Validator_RefusesAConditionOnAFeatureOutput(){
            FeatureType row = ConditionRow;
            row.Conditions[0].Output = "feature_volcano";
            List<string> errors = FeatureRules.Errors(new[]{ row }).ToList();
            Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
            StringAssert.Contains("is a feature output", errors[0]);
            Assert.Throws<InvalidOperationException>(() => FeatureConfig.Create(new[]{ row }, _set, Allocator.Persistent).Dispose());

            FeatureConfig unknown = FeatureConfig.Create(new[]{ ConditionRow }, _set, Allocator.Persistent);
            try{
                NativeArray<FeatureConditionDef> conditions = unknown.Conditions;
                FeatureConditionDef d = conditions[0];
                d.Output = new FixedString32Bytes("feature_volcano");
                conditions[0] = d;
                StringAssert.Contains("reads a feature output", FeatureList.Bind(unknown, _graph));
                d.Output = new FixedString32Bytes("no_such_output");
                conditions[0] = d;
                StringAssert.Contains("not a 2D lattice output", FeatureList.Bind(unknown, _graph));
                Assert.IsFalse(unknown.IsBound);
            }
            finally{
                unknown.Dispose();
            }
        }

        /// <summary>The row checks: chunk-sized limits, cell size on the lattice, unique names and salts, ranges.</summary>
        [Test]
        public void Validator_RefusesBrokenRows(){
            FeatureType tooSmall = new(){ Name = "a", CellSize = 16, RadiusMin = 700, RadiusMax = 800, Spacing = 2000, Salt = 1 };
            FeatureType offLattice = new(){ Name = "b", CellSize = 130, Salt = 2 };
            FeatureType twin = new(){ Name = "b", CellSize = 128, Salt = 2, RadiusMin = 5, RadiusMax = 4, Rarity = 2f };
            string[] errors = FeatureRules.Errors(new[]{ tooSmall, offLattice, twin }).ToArray();
            string all = string.Join("\n", errors);
            StringAssert.Contains("Features[0]: a chunk searches", all);
            StringAssert.Contains("Features[1].CellSize", all);
            StringAssert.Contains("Features[2].Name \"b\" is used twice", all);
            StringAssert.Contains("Features[2].Salt 2 is used twice", all);
            StringAssert.Contains("Features[2].Rarity", all);
            StringAssert.Contains("Features[2].RadiusMin", all);
            Assert.IsEmpty(FeatureRules.Errors(new[]{ BigRow, ConditionRow }).ToArray());
        }

        /// <summary>
        ///     The shipped rows (DEC-346, DEC-358, DEC-735, DEC-823, DEC-824, DEC-837): salt_dome (Desert, old sea, low coast),
        ///     pluton (shield, high ground), volcano (volcanic mountains, its own test in <c>VolcanoTests</c>) and its relatives
        ///     plug, maar and geothermal (their own tests in <c>VolcanoRelativesTests</c>), valid and bound in the fixture.
        /// </summary>
        [Test]
        public void ShippedRows_AreSaltDomePlutonAndVolcano(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsEmpty(FeatureRules.Errors(shipped.Features).ToArray());
            FeatureConfig f = _config.WorldGen.Features;
            Assert.AreEqual(10, f.Count);
            Assert.IsTrue(f.IsBound);
            Assert.GreaterOrEqual(f.TypeIndex("volcano"), 0);
            Assert.GreaterOrEqual(f.TypeIndex("hotspot"), 0);
            Assert.GreaterOrEqual(f.TypeIndex("vent"), 0);
            Assert.GreaterOrEqual(f.TypeIndex("doline"), 0);
            Assert.GreaterOrEqual(f.TypeIndex("highlight"), 0);
            int salt = f.TypeIndex("salt_dome"), pluton = f.TypeIndex("pluton");
            Assert.GreaterOrEqual(salt, 0);
            Assert.GreaterOrEqual(pluton, 0);
            Assert.AreEqual(1 << (int)Province.OldSea, f.Types[salt].Provinces);
            Assert.AreEqual(1 << (int)Province.Shield, f.Types[pluton].Provinces);
            Assert.IsTrue(f.Types[salt].Biomes.Contains(_set.Biomes.FindIndex(b => b && b.name == "Desert")));
            // DEC-358: the pluton is province-only (AD-70) on high ground, not tied to the Mountain biome.
            Assert.IsTrue(f.Types[pluton].Biomes.IsEmpty);
            Assert.AreEqual(1, f.Types[pluton].ConditionCount);
            FeatureConditionDef high = f.Conditions[f.Types[pluton].ConditionStart];
            Assert.AreEqual(GraphOutputs.SurfaceUnfeatured, high.Output.ToString());
            Assert.AreEqual(160f, high.Min);
            Assert.AreEqual((10, 20), (f.Types[salt].RadiusMin, f.Types[salt].RadiusMax));
            Assert.AreEqual((30, 75), (f.Types[pluton].RadiusMin, f.Types[pluton].RadiusMax));
        }

        /// <summary>A job that only reads the feature conditions, as the chunk jobs do through the config.</summary>
        private struct ReadConditionsJob : IJob{
            [ReadOnly] public NativeArray<FeatureConditionDef> Conditions;
            public NativeArray<int> Sum;

            public void Execute(){
                for (int i = 0; i < Conditions.Length; i++) Sum[0] += Conditions[i].Slot;
            }
        }

        /// <summary>
        ///     <c>locate</c> runs on the live config while chunk jobs read it: on a bound config the search must not write the
        ///     conditions (review of #111: the safety system threw "locate failed" during streaming).
        /// </summary>
        [Test]
        public void FindNearest_WhileAJobReadsTheConfig_DoesNotWrite(){
            WorldGenConfig cfg = With(ConditionRow);
            NativeArray<int> sum = new(1, Allocator.TempJob);
            try{
                JobHandle reading = new ReadConditionsJob{ Conditions = cfg.Features.Conditions, Sum = sum }.Schedule();
                try{
                    Assert.DoesNotThrow(() => FeatureList.FindNearest(_graph, cfg, 0, new int2(517, -263), 4000, out _));
                }
                finally{
                    reading.Complete();
                }
            }
            finally{
                sum.Dispose();
                cfg.Features.Dispose();
            }
        }

        /// <summary><c>locate</c>'s search: the nearest feature of a type equals the nearest one in a large list around the start.</summary>
        [Test]
        public void FindNearest_IsTheNearestOfTheList(){
            WorldGenConfig cfg = With(ConditionRow);
            try{
                int2 from = new(517, -263);
                Assert.IsTrue(FeatureList.FindNearest(_graph, cfg, 0, from, 20000, out Feature nearest));
                Feature[] all = FeatureList.Find(_graph, cfg, from - 3000, from + 3000);
                static long D2(int2 a, int2 b) => (long)(a.x - b.x) * (a.x - b.x) + (long)(a.y - b.y) * (a.y - b.y);
                long best = all.Min(f => D2(f.Centre, from));
                Assert.AreEqual(best, D2(nearest.Centre, from));
                Assert.IsFalse(FeatureList.FindNearest(_graph, cfg, 5, from, 20000, out _), "an unknown type");
            }
            finally{
                cfg.Features.Dispose();
            }
        }

        /// <summary>The condition row read before the spacing (AD-142): a failing candidate blocks no other.</summary>
        private static FeatureType ConditionsFirstRow{
            get{
                FeatureType row = ConditionRow;
                row.Name = "test_cond_first";
                row.Salt = 906;
                row.ConditionsFirst = true;
                return row;
            }
        }

        /// <summary>A node row (AD-146): a disc of radius 40…60 with weights for its variant and activity.</summary>
        private static FeatureType DiscRow => new(){
            Name = "v6v_test_disc", CellSize = 1024, Rarity = .8f, Spacing = 700, RadiusMin = 0, RadiusMax = 80, Salt = 907, ConditionsFirst = true,
            Shape = FeatureShape.Disc, ShapeRadiusMin = 40, ShapeRadiusMax = 60, ListRadiusScale = 1.25f, ListRadiusAdd = 4,
            VariantWeights = new List<float>{ 1f, 2f, 1f }, ActivityWeights = new List<float>{ 0f, 1f },
            Conditions = new List<FeatureCondition>{ new(){ Output = GraphOutputs.SurfaceUnfeatured, Min = 120f, Max = 400f } }
        };

        /// <summary>Dense discs of radius 30…40 (one per 64 × 64 cell), so many lie near every chunk's lattice edge.</summary>
        private static FeatureType MarginRow => new(){
            Name = "v6v_test_margin", CellSize = 32, Rarity = .15f, Spacing = 0, RadiusMin = 0, RadiusMax = 41, Salt = 908,
            Shape = FeatureShape.Disc, ShapeRadiusMin = 41, ShapeRadiusMax = 41, ListRadiusScale = 1f
        };

        /// <summary>
        ///     The chunk's list reaches its whole padded lattice (chunk − 32 … + 33): on a 6 × 6 block of chunks every
        ///     lattice point's feature channels equal the disc field of a large rectangle's list, and neighbouring chunks
        ///     (+x, +z and the diagonal) give the same bits on the lattice points they share. Some discs reach a lattice
        ///     point from more than their radius + 31 outside the chunk, the case a margin of 31 missed, and decide its
        ///     value there (they are the nearest disc). Centres and lattice points lie on the stride-4 grid, so that case
        ///     needs a radius of 1 mod 4: a disc of 41 at chunk + 104 reaches the lattice's last row at + 64.
        /// </summary>
        [Test]
        public void NodeRows_ChunkListsCoverTheWholePaddedLattice(){
            WorldGenConfig cfg = With(MarginRow);
            const int side = 8, L = DensityLayout.LatticeSize, step = DensityLayout.CellXZ, shift = Size / DensityLayout.CellXZ;
            int2 start = new(1024, -2048);
            DensityProbeResult[,] probes = new DensityProbeResult[side, side];
            try{
                int weight = _graph.Output("feature_weight").LatticeValue, distance = _graph.Output("feature_distance").LatticeValue;
                Assert.GreaterOrEqual(weight, 0);
                Assert.GreaterOrEqual(distance, 0);
                Feature[] big = FeatureList.Find(_graph, cfg, start - 256, start + side * Size + 256);
                Assert.Greater(big.Length, 50);
                int beyondOldMargin = 0;
                for (int cx = 0; cx < side; cx++)
                for (int cz = 0; cz < side; cz++){
                    int2 origin = start + new int2(cx, cz) * Size;
                    DensityProbeResult p = probes[cx, cz] = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
                    for (int i = 0; i < L; i++)
                    for (int j = 0; j < L; j++){
                        float2 at = origin - DensityLayout.Padding + new float2(i, j) * step;
                        float w = 0f, d = 1f, tBeyond = 2f;
                        foreach (Feature f in big){
                            float dx = at.x - f.Centre.x, dz = at.y - f.Centre.y, d2 = dx * dx + dz * dz, r = f.ShapeRadius;
                            if (d2 >= r * r) continue;
                            float t = math.sqrt(d2) / r;
                            w = math.max(w, 1f - t);
                            d = math.min(d, t);
                            // The centre's distance outside the chunk (on the farther axis).
                            int2 outside = math.max(origin - f.Centre, f.Centre - (origin + Size - 1));
                            if (math.cmax(outside) > MarginRow.RadiusMax + 31) tBeyond = math.min(tBeyond, t);
                        }

                        // A disc from beyond the old margin decides the point where it is the nearest (distance and weight).
                        if (tBeyond == d) beyondOldMargin++;

                        float gw = p.LatticeAt(weight, i, j), gd = p.LatticeAt(distance, i, j);
                        if (math.abs(gw - w) > 1e-6f || math.abs(gd - d) > 1e-6f)
                            Assert.Fail($"chunk {origin}, lattice point {at}: weight {gw:R} / distance {gd:R}, the rectangle's discs give {w:R} / {d:R}");
                    }
                }

                // Neighbours share lattice points: chunk + 32 is 8 points on.
                int shared = 0;
                foreach (int2 n in new[]{ new int2(1, 0), new int2(0, 1), new int2(1, 1) })
                    for (int cx = 0; cx + n.x < side; cx++)
                    for (int cz = 0; cz + n.y < side; cz++){
                        DensityProbeResult a = probes[cx, cz], b = probes[cx + n.x, cz + n.y];
                        for (int i = n.x * shift; i < L; i++)
                        for (int j = n.y * shift; j < L; j++)
                            foreach (int value in new[]{ weight, distance }){
                                float va = a.LatticeAt(value, i, j), vb = b.LatticeAt(value, i - n.x * shift, j - n.y * shift);
                                if (BitConverter.SingleToInt32Bits(va) != BitConverter.SingleToInt32Bits(vb))
                                    Assert.Fail($"chunks {start + new int2(cx, cz) * Size} and its {n} neighbour, point ({i}, {j}): {va:R} / {vb:R}");
                                shared++;
                            }
                    }

                TestContext.WriteLine($"{big.Length} discs, {shared} shared lattice values, {beyondOldMargin} lattice points decided by a disc from beyond radius + 31");
                Assert.Greater(beyondOldMargin, 0, "some disc from beyond the old margin decides a lattice point");
            }
            finally{
                foreach (DensityProbeResult p in probes) p?.Dispose();
                cfg.Features.Dispose();
            }
        }

        /// <summary>
        ///     The conditions-first path keeps the same list staged (province program first, then the placement program) and
        ///     unstaged (the lattice program), backwards and forwards, and in the chunk (generated code) as in the rectangle.
        /// </summary>
        [Test]
        public void ConditionsFirst_StagedUnstagedReverseAndChunk_Agree(){
            WorldGenConfig cfg = With(ConditionRow, ConditionsFirstRow, DiscRow);
            try{
                int2 lo = new(-2000, -1500), hi = new(2999, 2499);
                Feature[] staged = FeatureList.Find(_graph, cfg, lo, hi);
                HashSet<Feature> forward = Set(staged);
                Assert.IsTrue(forward.SetEquals(FeatureList.Find(_graph, cfg, lo, hi, false, false)), "unstaged");
                Assert.IsTrue(forward.SetEquals(FeatureList.Find(_graph, cfg, lo, hi, true)), "backwards");
                Assert.Greater(staged.Count(f => f.Type == 1), 10);
                Assert.Greater(staged.Count(f => f.Type == 2), 0);

                foreach (int2 origin in new[]{ new int2(0, 0), new int2(-1024, 512), new int2(1536, 1024) }){
                    using DensityProbeResult probe = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
                    HashSet<Feature> chunk = Set(ChunkList(probe));
                    HashSet<Feature> expected = ExpectedFor(staged, cfg.Features, origin);
                    Assert.IsTrue(expected.SetEquals(chunk),
                        $"chunk {origin}: missing [{string.Join("; ", expected.Except(chunk))}], extra [{string.Join("; ", chunk.Except(expected))}]");
                }
            }
            finally{
                cfg.Features.Dispose();
            }
        }

        /// <summary>
        ///     A conditions-first row keeps only candidates that pass, keeps the spacing among them, and never keeps fewer
        ///     than the same row with the spacing first (a failing candidate blocks nothing).
        /// </summary>
        [Test]
        public void ConditionsFirst_KeepsPassingCandidatesAtTheSpacing(){
            WorldGenConfig cfg = With(ConditionRow, ConditionsFirstRow);
            try{
                int2 lo = new(-3000, -3000), hi = new(2999, 2999);
                Feature[] all = FeatureList.Find(_graph, cfg, lo, hi).Where(f => math.all(f.Centre >= lo) && math.all(f.Centre <= hi)).ToArray();
                Feature[] first = all.Where(f => f.Type == 1).ToArray();
                Assert.GreaterOrEqual(first.Length, all.Count(f => f.Type == 0), "conditions first keeps at least as many");
                float[] surface = GraphEvaluator.SamplePoints(_graph, cfg.Seed, first.Select(f => f.Centre).ToArray(), new[]{ GraphOutputs.SurfaceUnfeatured },
                    out _);
                for (int i = 0; i < first.Length; i++) Assert.That(surface[i], Is.InRange(110f, 400f), $"{first[i]}");
                int spacing = cfg.Features.Types[1].Spacing;
                foreach (Feature a in first)
                foreach (Feature b in first)
                    if (!a.Equals(b))
                        Assert.GreaterOrEqual(math.lengthsq((float2)(a.Centre - b.Centre)), (float)spacing * spacing, $"{a} and {b}");
            }
            finally{
                cfg.Features.Dispose();
            }
        }

        /// <summary>
        ///     A node row's own fields (AD-146): the shape radius in its range, the list radius from it, the variant and
        ///     activity from their weights, a unit direction, and the base height = <c>surface_unfeatured</c> at the centre.
        /// </summary>
        [Test]
        public void NodeRow_HashesItsFieldsAndReadsItsBase(){
            WorldGenConfig cfg = With(DiscRow);
            try{
                Feature[] found = FeatureList.Find(_graph, cfg, new int2(-6000), new int2(5999));
                Assert.Greater(found.Length, 10);
                float[] surface = GraphEvaluator.SamplePoints(_graph, cfg.Seed, found.Select(f => f.Centre).ToArray(), new[]{ GraphOutputs.SurfaceUnfeatured }, out _);
                HashSet<int> variants = new();
                for (int i = 0; i < found.Length; i++){
                    Feature f = found[i];
                    Assert.That(f.ShapeRadius, Is.InRange(40, 60), $"{f}");
                    Assert.AreEqual((int)math.ceil(1.25f * f.ShapeRadius + 4), f.Radius, $"{f}");
                    Assert.That((int)f.Variant, Is.InRange(0, 2), $"{f}");
                    Assert.AreEqual(1, f.Activity, $"{f}: activity 0 has weight 0");
                    Assert.AreEqual(1f, math.length(f.Dir), 1e-5f, $"{f}");
                    Assert.AreEqual(-1, f.Parent);
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(surface[i]), BitConverter.SingleToInt32Bits(f.BaseY), $"{f}");
                    variants.Add(f.Variant);
                }

                Assert.AreEqual(3, variants.Count, "every variant with a weight occurs");
            }
            finally{
                cfg.Features.Dispose();
            }
        }

        /// <summary>
        ///     AD-188: a feature condition reads the unfeatured world. The lifted <c>continentalness</c> (it reads the
        ///     feature channels) is refused; <c>continentalness_unlifted</c> and <c>surface_unfeatured</c> are accepted, and
        ///     the list's climate reads the unlifted C.
        /// </summary>
        [Test]
        public void Validator_RefusesAConditionThatReadsTheFeatureChannels(){
            FeatureConfig f = FeatureConfig.Create(new[]{ ConditionRow }, _set, Allocator.Persistent);
            try{
                NativeArray<FeatureConditionDef> conditions = f.Conditions;
                FeatureConditionDef d = conditions[0];
                d.Output = new FixedString32Bytes(GraphOutputs.Continentalness);
                conditions[0] = d;
                StringAssert.Contains("depends on the feature channels", FeatureList.Bind(f, _graph));
                foreach (string ok in new[]{ GraphOutputs.ContinentalnessUnlifted, GraphOutputs.SurfaceUnfeatured }){
                    d.Output = new FixedString32Bytes(ok);
                    conditions[0] = d;
                    Assert.IsNull(FeatureList.Bind(f, _graph), ok);
                }

                // Strata conditions read the chunk's lattice, features included: they may read any 2D output.
                d.Output = new FixedString32Bytes(GraphOutputs.PreliminarySurface);
                conditions[0] = d;
                Assert.IsNull(FeatureList.BindConditions(conditions, _graph, "strata"));
                Assert.IsTrue(DensityTerrainGraph.TryCreate(_graph, out DensityTerrainGraph terrain, out string error), error);
                Assert.AreEqual(_graph.Output(GraphOutputs.ContinentalnessUnlifted).LatticeValue, terrain.PlacementClimateSlot(2));
                Assert.AreEqual(_graph.Output(GraphOutputs.Continentalness).LatticeValue, terrain.ClimateSlot(2));
            }
            finally{
                f.Dispose();
            }
        }

        /// <summary>The node-row checks: the shape radius within the list radius, the weights, a fluid only with a shape.</summary>
        [Test]
        public void Validator_RefusesBrokenNodeRows(){
            FeatureType wide = DiscRow;
            wide.ShapeRadiusMax = 90;
            FeatureType farList = DiscRow;
            farList.Salt = 908;
            farList.Name = "far";
            farList.ListRadiusAdd = 30;
            FeatureType weights = DiscRow;
            weights.Salt = 909;
            weights.Name = "weights";
            weights.VariantWeights = new List<float>{ 1f, -1f };
            FeatureType fluid = ConditionRow;
            fluid.Fluid = LocalFluidKind.Water;
            fluid.FluidLevel = 200;
            string all = string.Join("\n", FeatureRules.Errors(new[]{ wide, farList, weights, fluid }));
            StringAssert.Contains("Features[0].ShapeRadiusMin", all);
            StringAssert.Contains("Features[1].ListRadiusScale", all);
            StringAssert.Contains("Features[2].VariantWeights", all);
            StringAssert.Contains("Features[3].Fluid needs a Shape", all);
            Assert.IsEmpty(FeatureRules.Errors(new[]{ DiscRow }).ToArray());
        }
    }
}
