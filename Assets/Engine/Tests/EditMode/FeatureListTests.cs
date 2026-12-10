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
    ///     The feature framework of WorldGen v2 (§10.11, AD-67, phase V6g G2) on the shipped graph: the chunk's list (generated
    ///     code) equals <see cref="FeatureList.Find" /> (interpreter) on every rectangle that overlaps it, across all four
    ///     borders and the diagonal with a radius-800 row (the V6v size); the order of the search does not matter; the
    ///     spacing follows its non-transitive rule; the rarity matches its row; the voxels (geodes included, AD-58) do not
    ///     change; the validator refuses a condition on a feature output (AD-68).
    /// </summary>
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

        /// <summary>The V6v-sized row: radius 700…800, so one feature reaches many chunks.</summary>
        private static FeatureType BigRow => new(){ Name = "test_big", CellSize = 512, Rarity = 1f, Spacing = 600, RadiusMin = 700, RadiusMax = 800, Salt = 901 };

        /// <summary>A dense row with a province set and a height condition, so the point program decides in every chunk.</summary>
        private static FeatureType ConditionRow => new(){
            Name = "test_cond", CellSize = 128, Rarity = .5f, Spacing = 200, RadiusMin = 10, RadiusMax = 20, Salt = 902,
            Provinces = ProvinceMask.Shield | ProvinceMask.OldSea,
            Conditions = new List<FeatureCondition>{ new(){ Output = GraphOutputs.PreliminarySurface, Min = 110f, Max = 400f } }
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

                    expected.Add(new Feature{ Type = 0, Centre = a.centre, Radius = 0, Hash = a.hash });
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
        ///     The list changes no voxel (nothing reads it before G4): the chunks with and without feature rows are the same,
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

        /// <summary>The shipped rows (DEC-346, DEC-358): salt_dome (Desert, old sea, low coast) and pluton (shield, high ground), valid and bound in the fixture.</summary>
        [Test]
        public void ShippedRows_AreSaltDomeAndPluton(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsEmpty(FeatureRules.Errors(shipped.Features).ToArray());
            FeatureConfig f = _config.WorldGen.Features;
            Assert.AreEqual(2, f.Count);
            Assert.IsTrue(f.IsBound);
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
            Assert.AreEqual(GraphOutputs.PreliminarySurface, high.Output.ToString());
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
    }
}
