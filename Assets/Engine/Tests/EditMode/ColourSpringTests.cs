using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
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
    ///     The geothermal fields and their colour springs (§10.18, DEC-834, DEC-837…859, AD-233…240) on the shipped settings
    ///     and five seeds: the row, the fields round faults and dormant volcanoes, the parts inside their field, every chunk
    ///     listing the same parts, the pass writing exactly its targets with the water held, the plain open and free of snow,
    ///     and its dead fringe.
    /// </summary>
    public class ColourSpringTests{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Half the side of the square searched per seed (32 km).</summary>
        private const int Half = 16000;

        private CompiledNoiseGraph _graph;
        private FixtureVoxelIds _ids;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _lists = new();
        private int _volcano, _geothermal, _surface;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _surface = _graph.Output(GraphOutputs.PreliminarySurface).LatticeValue;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsNotNull(shipped);
            _ids = new FixtureVoxelIds();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, _ids.Id, Allocator.Persistent, inLiquidOf: _ids.InLiquidOf);
                cfg.Seed = seed;
                DensityFixture.UseShippedSurface(ref cfg, _graph);
                _configs[seed] = cfg;
                _volcano = cfg.Features.TypeIndex("volcano");
                _geothermal = cfg.Features.TypeIndex("geothermal");
                Assert.IsTrue(_volcano >= 0 && _geothermal >= 0, "the shipped settings have the volcano and the geothermal row");
                _lists[seed] = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1));
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        private static bool InSquare(in Feature f){
            return math.all(f.Centre >= -Half) && math.all(f.Centre < Half);
        }

        private static int2 Origin(int2 column){
            return (int2)math.floor((float2)column / N) * N;
        }

        /// <summary>The chunks that cover the square of half side <paramref name="reach" /> round <paramref name="centre" />.</summary>
        private static IEnumerable<int2> Around(int2 centre, int reach){
            int2 lo = Origin(centre - reach), hi = Origin(centre + reach);
            for (int x = lo.x; x <= hi.x; x += N)
            for (int z = lo.y; z <= hi.y; z += N)
                yield return new int2(x, z);
        }

        /// <summary>A geothermal field of a seed's list: its index, whether a dormant volcano carries it, and its parts.</summary>
        private struct Field{
            public uint Seed;
            public int Index;
            public Feature F;
            public bool OfVolcano;
            public Feature[] Parts;
        }

        /// <summary>The geothermal fields centred in the seed's square, fault fields and volcano fields, with their parts.</summary>
        private IEnumerable<Field> Fields(uint seed){
            Feature[] list = _lists[seed];
            for (int i = 0; i < list.Length; i++){
                Feature f = list[i];
                if (f.Type != _geothermal || ColourSprings.IsPart(f) || !InSquare(f)) continue;
                bool ofVolcano = f.IsMember && list[f.Parent].Type == _volcano;
                yield return new Field{
                    Seed = seed, Index = i, F = f, OfVolcano = ofVolcano, Parts = list.Where(p => p.IsMember && p.Parent == i && ColourSprings.IsPart(p)).ToArray()
                };
            }
        }

        private IEnumerable<Field> AllFields(){
            return BiomeWorldReport.Seeds.SelectMany(Fields);
        }

        private static bool Live(in Feature p, int sea){
            return ColourSprings.Live(p, sea);
        }

        /// <summary>Up to two fault fields and two volcano fields with a live big spring, the first with a dried pool if any has one.</summary>
        private List<Field> SomeFields(){
            List<Field> all = AllFields().Where(f => f.Parts.Any(p => p.Variant == ColourSprings.PartSpring && Live(p, _configs[f.Seed].WaterLevel))).ToList();
            List<Field> picked = new();
            Field dried = all.FirstOrDefault(f => f.Parts.Any(p => p.Variant == ColourSprings.PartPool && p.Top > 0f && Live(p, _configs[f.Seed].WaterLevel)));
            if (dried.Parts != null) picked.Add(dried);
            foreach (bool ofVolcano in new[]{ false, true })
                picked.AddRange(all.Where(f => f.OfVolcano == ofVolcano && !picked.Any(p => p.Seed == f.Seed && p.Index == f.Index)).Take(ofVolcano ? 2 : 2 - picked.Count));
            Field cascade = TerraceFields().FirstOrDefault(f => !picked.Any(p => p.Seed == f.Seed && p.Index == f.Index));
            if (cascade.Parts != null) picked.Add(cascade);
            return picked;
        }

        /// <summary>The volcano fields with a live terrace cascade (DEC-865), the most cascades first.</summary>
        private IEnumerable<Field> TerraceFields(){
            return AllFields().Where(f => f.OfVolcano).Select(f => (f, n: f.Parts.Count(p => p.Variant == ColourSprings.PartTerrace && Live(p, _configs[f.Seed].WaterLevel))))
                .Where(e => e.n > 0).OrderByDescending(e => e.n).Select(e => e.f);
        }

        /// <summary>The dry half blocks (DEC-850): the lower slabs; the flanks keep whole blocks (DEC-854).</summary>
        private static HashSet<ushort> DryHalves(in VolcanoBodyConfig b){
            HashSet<ushort> ids = new(){
                b.TravertineSlab, b.MatOrangeSlab
            };
            ids.Remove(0);
            return ids;
        }

        /// <summary>The in-water slabs (DEC-851, DEC-853).</summary>
        private static HashSet<ushort> WetSlabs(in VolcanoBodyConfig b){
            HashSet<ushort> ids = new(){ b.MatYellowSlabWet, b.SpringFloorSlabWet, b.MatOrangeSlabWet, b.TravertineSlabWet };
            ids.Remove(0);
            return ids;
        }

        /// <summary>Every block of the springs and pools: the whole ones (the dried pools' coarse dirt too), the halves and the in-water slabs.</summary>
        private static HashSet<ushort> SpringBlocks(in VolcanoBodyConfig b){
            HashSet<ushort> ids = new(){ b.Sinter, b.SpringFloor, b.MatYellow, b.MatOrange, b.Travertine, b.DirtCoarse };
            ids.UnionWith(DryHalves(b));
            ids.UnionWith(WetSlabs(b));
            ids.Remove(0);
            return ids;
        }

        private static void Count(Dictionary<string, int> tally, string key){
            tally[key] = tally.TryGetValue(key, out int n) ? n + 1 : 1;
        }

        private static string Tally(Dictionary<string, int> tally){
            return string.Join(", ", tally.OrderByDescending(e => e.Value).Select(e => $"{e.Key} {e.Value}"));
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The row and the parts.
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     The geothermal row (DEC-834, DEC-837, AD-233): conditions first, the volcanic province near a fault, its own shape,
        ///     no fluid on the row, a distance from the volcanoes, R 30…80 with the list radius 16 past it; and the blocks of
        ///     the springs and the fringe named, each its own voxel.
        /// </summary>
        [Test]
        public void Row_IsTheGeothermalField(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsEmpty(FeatureRules.Errors(shipped.Features).ToArray());
            FeatureType row = shipped.Features.Single(f => f.Name == "geothermal");
            Assert.AreEqual(FeatureShape.Geothermal, row.Shape);
            Assert.AreEqual(ProvinceMask.Volcanic, row.Provinces);
            Assert.IsTrue(row.ConditionsFirst);
            Assert.AreEqual(LocalFluidKind.None, row.Fluid);
            Assert.Greater(row.AvoidVolcano, 0);
            Assert.Greater(row.NearFault, 0f, "near a fault");
            Assert.AreEqual((30, 80), (row.ShapeRadiusMin, row.ShapeRadiusMax));
            Assert.AreEqual(RelativeShapes.GeothermalListAdd, row.ListRadiusAdd);
            Assert.LessOrEqual(row.ListRadiusScale * row.ShapeRadiusMax + row.ListRadiusAdd, row.RadiusMax);
            Assert.IsTrue(row.Conditions.Any(c => c.Output == GraphOutputs.SurfaceUnfeatured), "a height condition");
            Assert.IsFalse(shipped.Features.Any(f => f.Name == "cinder_field"), "no cinder fields (DEC-833)");

            VolcanoBodyConfig blocks = _configs[BiomeWorldReport.Seeds[0]].VolcanoBody;
            (string name, ushort id)[] named ={
                ("std:Sinter", blocks.Sinter), ("std:SpringFloor", blocks.SpringFloor), ("std:MatYellow", blocks.MatYellow), ("std:MatOrange", blocks.MatOrange),
                ("std:Travertine", blocks.Travertine), ("std:DirtCoarse", blocks.DirtCoarse), ("std:GrassFDead", blocks.DeadGrass), ("std:DeadBush", blocks.DeadBush),
                ("std:GrassFDry", blocks.DryGrass), ("std:TravertineSlab", blocks.TravertineSlab),
                ("std:MatOrangeSlab", blocks.MatOrangeSlab), ("std:MatYellowSlab~Water", blocks.MatYellowSlabWet),
                ("std:SpringFloorSlab~Water", blocks.SpringFloorSlabWet)
            };
            foreach ((string name, ushort id) in named) Assert.AreEqual(name, _ids.Name(id));
            Assert.AreEqual(named.Length, named.Select(n => n.id).Distinct().Count(), "own blocks");
        }

        /// <summary>
        ///     How far the ground (without the springs) may rise over a cut column's level: the plain's spread under a part
        ///     (<see cref="ColourSprings.SteepMax" />). A part on a volcano's cone would read the unfeatured ground and cut a
        ///     shaft into the cone.
        /// </summary>
        private const int ShaftMax = (int)ColourSprings.SteepMax;

        /// <summary>A geothermal row takes one variant at most: a field's <see cref="Feature.Variant" /> marks its parts (<see cref="ColourSprings.IsPart" />).</summary>
        [Test]
        public void Rows_GeothermalTakesOneVariant(){
            FeatureType Row(params float[] weights){
                return new FeatureType{ Name = "g", Shape = FeatureShape.Geothermal, CellSize = 512, ShapeRadiusMin = 30, ShapeRadiusMax = 80, RadiusMax = 96, VariantWeights = weights.ToList() };
            }

            Assert.IsTrue(FeatureRules.Errors(new[]{ Row(1f, 1f) }).Any(e => e.Contains("VariantWeights takes at most one")));
            Assert.IsFalse(FeatureRules.Errors(new[]{ Row(1f) }).Any(e => e.Contains("VariantWeights takes at most one")));
        }

        /// <summary>
        ///     The bound of one row's fields in a chunk's list (<see cref="FeatureList.ChunkListed" />) is tight where it
        ///     claims one or two: the listed square's corners take two centres a spacing of its diagonal apart, and the
        ///     widest three points in it (one corner, the two others 15° off its sides, √6 − √2 of the side apart) take a
        ///     third one just under 1.0353 of the side; just past either the bound drops.
        /// </summary>
        [Test]
        public void ChunkListed_OneOrTwoFields_AreTheGeometry(){
            const int cell = 64;
            foreach (int margin in new[]{ 40, 129, 493, 833, 2293 }){
                double side = DensityLayout.ChunkSize - 1 + 2.0 * margin;
                // Two corners of the square, exactly its diagonal apart.
                int diagonal = (int)Math.Floor(side * Math.Sqrt(2.0));
                Assert.GreaterOrEqual(FeatureList.ChunkListed(margin, cell, diagonal), 2, $"margin {margin}: two corners fit at spacing {diagonal}");
                Assert.AreEqual(1, FeatureList.ChunkListed(margin, cell, diagonal + 1), $"margin {margin}: one field past the diagonal");
                // Three points: (0, 0), (side, side · tan 15°), (side · tan 15°, side) are √6 − √2 of the side apart.
                int three = (int)Math.Floor(side * (Math.Sqrt(6.0) - Math.Sqrt(2.0)));
                Assert.GreaterOrEqual(FeatureList.ChunkListed(margin, cell, three), 3, $"margin {margin}: three fit at spacing {three}");
                Assert.LessOrEqual(FeatureList.ChunkListed(margin, cell, (int)Math.Ceiling(side * 1.0353) + 1), 2, $"margin {margin}: at most two past 1.0353 of the side");
            }
        }

        /// <summary>The shipped rows' worst chunk list, pinned (see <see cref="Rows_WorstChunkListIsPinned" />).</summary>
        private const int ShippedWorstChunkList = 73;

        /// <summary>
        ///     The shipped rows' worst case of one chunk's feature list (<see cref="FeatureRules.WorstChunkList" />) is pinned,
        ///     so a new row or a larger part count shows here with its margin to <see cref="FeatureList.ChunkCapacity" />
        ///     instead of only when the validator refuses the rows. Re-pin with the reason; past the capacity the rows do not
        ///     build at all. The fields list up to <see cref="ColourSprings.PartsMax" /> parts each, a volcano its cones and
        ///     up to two fields with theirs, a hot-spot chain its five islands; a row whose spacing allows it lists one or two fields (<see cref="ChunkListed_OneOrTwoFields_AreTheGeometry" />),
        ///     and the cave highlights' row up to four.
        /// </summary>
        [Test]
        public void Rows_WorstChunkListIsPinned(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            int worst = FeatureRules.WorstChunkList(shipped.Features);
            string rows = string.Join(", ", shipped.Features.Select(t => $"{t.Name} {FeatureRules.ChunkListed(t)}"));
            TestContext.WriteLine($"worst chunk list {worst} of {FeatureList.ChunkCapacity}: {rows}");
            Assert.LessOrEqual(worst, FeatureList.ChunkCapacity, $"the shipped rows overflow a chunk's list: {rows}");
            Assert.AreEqual(ShippedWorstChunkList, worst,
                $"the shipped rows' worst chunk list moved to {worst} of {FeatureList.ChunkCapacity} ({FeatureList.ChunkCapacity - worst} left): {rows}; re-pin with the reason");
        }

        /// <summary>
        ///     Every field's parts (DEC-838…842, DEC-845…848, DEC-858, DEC-859, AD-234, AD-235), on the five seeds: listed right after
        ///     their field, one big spring 33…50 across first, 0…2 small ones at 0.4…0.6 of it 18…29 across (DEC-864), 1…2 geyser cones 4…6 high, 3…6
        ///     pools r 2…4 (some dried up); every part's crater (a geyser's sample ring, a pool's orange edge) inside 0.85 R
        ///     and clear of the others (two springs' yellow mats apart); a live spring's reach past its crater and flank, and
        ///     no outlet (DEC-863). Fields round faults and round dormant volcanoes, small springs, geysers, wet and dried
        ///     pools on the seeds.
        /// </summary>
        [Test]
        public void Parts_FitInsideTheirFields(){
            Dictionary<string, int> tally = new();
            foreach (Field field in AllFields()){
                Feature f = field.F;
                Feature[] list = _lists[field.Seed];
                int sea = _configs[field.Seed].WaterLevel;
                string at = $"seed {field.Seed} field at {f.Centre}, R {f.ShapeRadius}";
                Count(tally, field.OfVolcano ? "volcano fields" : "fault fields");
                if (field.Parts.Length == 0){
                    Count(tally, "fields without parts");
                    continue;
                }

                Assert.LessOrEqual(field.Parts.Length, ColourSprings.PartsMax, at);
                // The parts follow their field in the list.
                int first = Array.IndexOf(list, field.Parts[0]);
                Assert.Greater(first, field.Index, at);
                Feature big = field.Parts[0];
                // A cascade takes the slot of a part the cone dropped, the big spring's too (DEC-865).
                Feature[] cascades = field.Parts.Where(p => p.Variant == ColourSprings.PartTerrace).ToArray();
                if (cascades.Length > 0) CheckCascades(field, cascades, tally);
                if (big.Variant == ColourSprings.PartTerrace) big = new Feature{ Variant = ColourSprings.PartSpring, Crater = ColourSprings.RadiusMax, Centre = f.Centre };
                else{
                    Assert.AreEqual(ColourSprings.PartSpring, big.Variant, $"{at}: the big spring first");
                    Assert.That(big.Crater, Is.InRange(ColourSprings.RadiusMin, ColourSprings.RadiusMax), at);
                    Assert.That(ColourSprings.Diameter(big.Crater), Is.InRange(ColourSprings.BigDiameterMin - 1e-3f, ColourSprings.BigDiameterMax + 1e-3f), $"{at}: the big spring's diameter");
                    Assert.LessOrEqual(math.distance(big.Centre, f.Centre), ColourSprings.CentreOffset * f.ShapeRadius + 1f, at);
                }
                int springs = field.Parts.Count(p => p.Variant == ColourSprings.PartSpring) + (field.Parts[0].Variant == ColourSprings.PartTerrace ? 1 : 0);
                int geysers = field.Parts.Count(p => p.Variant == ColourSprings.PartGeyser);
                int pools = field.Parts.Count(p => p.Variant == ColourSprings.PartPool);
                Assert.LessOrEqual(springs, 1 + ColourSprings.SmallMax, at);
                Assert.That(geysers, Is.InRange(0, ColourSprings.GeysersMax), at);
                Assert.That(pools, Is.InRange(0, ColourSprings.PoolsMax), at);
                Count(tally, $"{springs - 1} small");
                Count(tally, $"{geysers} geysers");
                Count(tally, $"{pools} pools");
                for (int i = 0; i < field.Parts.Length; i++){
                    Feature p = field.Parts[i];
                    if (p.Variant == ColourSprings.PartTerrace) continue;
                    bool spring = p.Variant == ColourSprings.PartSpring, pool = p.Variant == ColourSprings.PartPool;
                    string pat = $"{at}: part {i} ({(spring ? "spring" : pool ? "pool" : "geyser")}) at {p.Centre}";
                    Assert.AreEqual(f.Type, p.Type, pat);
                    Assert.LessOrEqual(math.distance(p.Centre, f.Centre) + ColourSprings.Keep(p), ColourSprings.Inside * f.ShapeRadius + 1e-3f, $"{pat}: inside 0.85 R");
                    if (spring && i > 0){
                        Assert.That(p.Crater, Is.InRange(ColourSprings.SmallRadiusMin, math.clamp(ColourSprings.SmallShareMax * big.Crater, ColourSprings.SmallRadiusMin, ColourSprings.SmallRadiusMax) + 1e-3f), pat);
                        Assert.That(ColourSprings.Diameter(p.Crater), Is.InRange(ColourSprings.SmallDiameterMin - 1e-3f, ColourSprings.SmallDiameterMax + 1e-3f), $"{pat}: the diameter");
                    }
                    if (pool){
                        Assert.That(p.Crater, Is.InRange(ColourSprings.PoolRadiusMin, ColourSprings.PoolRadiusMax), pat);
                        Assert.IsTrue(p.Top == 0f || p.Top == 1f, $"{pat}: wet or dried");
                    }
                    else if (!spring){
                        Assert.That(p.Top, Is.InRange(ColourSprings.GeyserHeightMin, ColourSprings.GeyserHeightMax), pat);
                        Assert.AreEqual(ColourSprings.GeyserBaseShare * p.Top, p.Crater, 1e-4f, pat);
                    }

                    for (int k = 0; k < i; k++){
                        Feature q = field.Parts[k];
                        if (q.Variant == ColourSprings.PartTerrace) continue;
                        float apart = ColourSprings.Apart(q.Variant, q.Crater, p.Variant, p.Crater);
                        Assert.GreaterOrEqual(math.distance(p.Centre, q.Centre), apart - 1e-3f, $"{pat}: meets part {k}");
                    }

                    if (p.ShapeRadius <= 0){
                        Count(tally, p.Level == ColourSprings.ConeSlot ? "dropped: on the cone" : math.isnan(p.BaseY) ? "dropped: no base" : "dropped: steep");
                        continue;
                    }

                    if (!Live(p, sea)){
                        Count(tally, "dropped: near the sea");
                        continue;
                    }

                    Count(tally, spring ? i == 0 ? "big springs" : "small springs" : pool ? p.Top > 0f ? "dried pools" : "wet pools" : "geyser cones");
                    if (field.OfVolcano){
                        // Off the cone: no column the part reaches lies inside the volcano's shape radius (DEC-864).
                        Feature volcano = list[f.Parent];
                        Assert.GreaterOrEqual(math.distance(p.Centre, volcano.Centre), volcano.ShapeRadius + p.ShapeRadius - 1e-3f, $"{pat}: off the cone of the volcano at {volcano.Centre}");
                        Count(tally, "volcano field parts off the cone");
                    }

                    Assert.AreEqual(math.floor(p.Foot), p.Foot, $"{pat}: a whole level");
                    if (spring && i > 0 && p.Foot != big.Foot) Count(tally, "small springs on their own level");
                    if (!spring){
                        Assert.AreEqual((int)math.ceil(pool ? ColourSprings.PoolOuter(p.Crater) : ColourSprings.GeyserFoot(p.Crater)), p.ShapeRadius, pat);
                        continue;
                    }

                    Assert.AreEqual(ColourSprings.DepthMax(p.Crater), p.Top, pat);
                    Assert.GreaterOrEqual(p.ShapeRadius, ColourSprings.RingOuter(p.Crater) + 5f, $"{pat}: the crater and its flank");
                    Assert.AreEqual(-1, p.Level, pat);
                    Assert.AreEqual((0f, 0f), (p.Notch, p.Depth), $"{pat}: no outlet");
                }
            }

            TestContext.WriteLine(Tally(tally));
            foreach (string kind in new[]{ "fault fields", "volcano fields", "big springs", "small springs", "geyser cones", "wet pools", "dried pools", "cascades" })
                Assert.Greater(tally.TryGetValue(kind, out int n) ? n : 0, 0, $"{kind} on the five seeds ({Tally(tally)})");
        }

        /// <summary>
        ///     A volcano field's terrace sheet (DEC-865): only there, at most one, in a slot the cone freed; on its field
        ///     (its centre and R, its reach over the plain), its volcano's way and distance, a step height of 1 … 3.
        /// </summary>
        private void CheckCascades(Field field, Feature[] cascades, Dictionary<string, int> tally){
            Feature f = field.F;
            string at = $"seed {field.Seed} field at {f.Centre}, R {f.ShapeRadius}";
            Assert.IsTrue(field.OfVolcano, $"{at}: terraces only on a volcano field");
            Assert.AreEqual(1, cascades.Length, $"{at}: one sheet");
            Feature volcano = _lists[field.Seed][f.Parent];
            Feature t = cascades[0];
            string pat = $"{at}: sheet of step {t.Activity}";
            Assert.AreEqual(f.Centre, t.Centre, $"{pat}: on its field");
            Assert.AreEqual((float)f.ShapeRadius, t.Depth, pat);
            Assert.GreaterOrEqual(t.ShapeRadius, (ColourSprings.SheetPlain + ColourSprings.SheetEdgeWobble) * f.ShapeRadius, $"{pat}: its reach over the plain");
            Assert.AreEqual(math.distance(f.Centre, volcano.Centre), t.BaseY, 1e-3f, $"{pat}: its volcano's distance");
            Assert.AreEqual(0f, math.distance(ColourSprings.VolcanoCentre(t), volcano.Centre), .01f, $"{pat}: its volcano's way");
            Assert.That((int)t.Activity, Is.InRange(1, ColourSprings.StepVariants), $"{pat}: its step height");
            Count(tally, "cascades");
            Count(tally, $"sheets of step {t.Activity}");
        }

        /// <summary>
        ///     The parts are one list (AD-234): round a field with a dried pool and a volcano field's spring, every chunk the
        ///     part's reach meets lists it with the same record (its base, its level) as the 32 km list, its field before it, and the
        ///     rectangle round them lists the same.
        /// </summary>
        [Test]
        public void ChunkLists_AgreeOnTheParts(){
            List<Field> fields = SomeFields().Take(1).Concat(SomeFields().Where(f => f.OfVolcano).Take(1)).Concat(TerraceFields().Take(1)).ToList();
            Assert.Greater(fields.Count, 0, "a field with a live spring");
            int chunks = 0;
            foreach (Field field in fields){
                WorldGenConfig cfg = _configs[field.Seed];
                foreach (Feature p in field.Parts.Where(p => p.ShapeRadius > 0)){
                    string at = $"seed {field.Seed} part at {p.Centre} of the field at {field.F.Centre}";
                    Feature[] rect = FeatureList.Find(_graph, cfg, p.Centre - p.ShapeRadius, p.Centre + p.ShapeRadius);
                    Assert.IsTrue(rect.Contains(p), $"{at}: the rectangle's list");
                    foreach (int2 origin in Around(p.Centre, p.ShapeRadius)){
                        using DensityProbeResult probe = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
                        Feature[] list = probe.Features.GetSubArray(0, probe.FeatureCount).ToArray();
                        int i = Array.IndexOf(list, p);
                        Assert.GreaterOrEqual(i, 0, $"{at}: chunk {origin} misses it");
                        Assert.That((int)list[i].Parent, Is.InRange(0, i - 1), $"{at}: chunk {origin}");
                        Assert.AreEqual(field.F, list[list[i].Parent], $"{at}: chunk {origin}: its field");
                        chunks++;
                    }
                }
            }

            TestContext.WriteLine($"{chunks} chunks compared");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The pass.
        // ---------------------------------------------------------------------------------------------------------------

        private static readonly int3[] Sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1), new(0, -1, 0) };

        /// <summary>Probes of a set of chunks of one seed, looked up by world column.</summary>
        private sealed class Block : IDisposable{
            private readonly Dictionary<int2, DensityProbeResult> _chunks = new();

            public Block(CompiledNoiseGraph graph, in WorldGenConfig cfg, IEnumerable<int2> origins){
                foreach (int2 o in origins)
                    if (!_chunks.ContainsKey(o))
                        _chunks[o] = DensityProbe.Run(graph, cfg, o);
            }

            public IEnumerable<KeyValuePair<int2, DensityProbeResult>> Chunks => _chunks;

            public DensityProbeResult At(int2 column, out int c){
                int2 origin = Origin(column);
                int2 l = column - origin;
                c = l.x * N + l.y;
                return _chunks.TryGetValue(origin, out DensityProbeResult p) ? p : null;
            }

            public void Dispose(){
                foreach (DensityProbeResult p in _chunks.Values) p.Dispose();
            }
        }

        private static readonly string[] KindNames ={ "none", "water", "yellow", "dry", "pool", "dam", "build", "geyser" };

        /// <summary>The highest solid voxel of chunk column <paramref name="c" /> as the pass sees it (not air, solid), −1 when none.</summary>
        private static int GroundOf(DensityProbeResult p, int c){
            for (int y = H - 1; y >= 0; y--)
                if (p.Voxels[c * H + y] != 0 && p.Solid[c * H + y] != 0)
                    return y;
            return -1;
        }

        /// <summary>
        ///     The terrace sheets' ground (DEC-865) over <paramref name="chunks" />: each column's uncut terrain top from its own
        ///     chunk's heightmap, −1 one column past them (the pass reads the owning chunk's through its ring, bit for bit).
        /// </summary>
        private sealed class SheetGroundGrid{
            public readonly short[] Heights;
            public readonly int Stride;
            public readonly int2 Origin;

            public SheetGroundGrid(IEnumerable<KeyValuePair<int2, DensityProbeResult>> chunks){
                List<KeyValuePair<int2, DensityProbeResult>> list = chunks.ToList();
                int2 lo = list.Select(c => c.Key).Aggregate(math.min) - 1, hi = list.Select(c => c.Key).Aggregate(math.max) + N;
                Origin = lo;
                Stride = hi.y - lo.y + 1;
                Heights = Enumerable.Repeat((short)-1, (hi.x - lo.x + 1) * Stride).ToArray();
                foreach (KeyValuePair<int2, DensityProbeResult> c in list)
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++)
                        Heights[(c.Key.x + x - lo.x) * Stride + c.Key.y + z - lo.y] = c.Value.Heightmap[x * N + z];
            }

            public int At(int2 column){
                return Heights[(column.x - Origin.x) * Stride + column.y - Origin.y];
            }

            /// <summary>The view the pass reads, with chunk <paramref name="chunk" />'s lattice for the slope.</summary>
            public unsafe ColourSprings.SheetGround View(short* heights, DensityProbeResult chunk, int surface){
                const int size = DensityLayout.LatticeSize;
                return new ColourSprings.SheetGround{
                    Heights = heights, Stride = Stride, HeightsOrigin = Origin, Surface = (float*)chunk.Lattice.GetUnsafeReadOnlyPtr() + surface * size * size,
                    LatticeOrigin = chunk.Origin - DensityLayout.Padding
                };
            }
        }

        /// <summary>
        ///     The pass (P6e, DEC-845…847, DEC-858, DEC-859, DEC-862, AD-235…239) round up to four fields, against the same
        ///     chunks without it: a column no part's target reaches keeps every voxel but, in the fringe's bare and dead zones,
        ///     its top (coarse dirt, or Sinter in the bare zone); a cut column (water, yellow mat, dried pool) wears its block
        ///     under water up to its level and no water above; a built column (mat, rim, flank, cone) keeps its ground and
        ///     stands on it up to its target in its fill, or colours its top; the water and the yellow mat lie at a spring's
        ///     or a pool's level, its orange mat or rim a slab on a whole block at it; the
        ///     shallows are one deep over SpringFloor and a big spring of r 7 or more at least 6 deep (DEC-834); every water
        ///     voxel the pass writes has no air beside or under it and none freezes; the counters count the work.
        /// </summary>
        [Test]
        public unsafe void Pass_WritesItsTargets_AndHoldsItsWater(){
            List<Field> fields = SomeFields();
            Assert.GreaterOrEqual(fields.Count, 2, "fields with a live spring on the five seeds");
            ColourSpringWorkCounters total = default;
            Dictionary<string, int> kinds = new(), halves = new();
            long water = 0, untouched = 0, fringe = 0, onPlain = 0, offPlain = 0;
            int buildUp = 0, cutDeepest = int.MinValue, cascadeCut = int.MinValue, cascadeBuild = 0;
            long cascadeColumns = 0, cascadeCutOver3 = 0, cascadeBuildOver4 = 0;
            string cascadeCutAt = "";
            foreach (Field field in fields){
                WorldGenConfig cfg = _configs[field.Seed], off = cfg;
                // The springs alone: a snow drift at a cave's mouth looks at the ground they change.
                cfg.Caves.Decor.Enabled = off.Caves.Decor.Enabled = false;
                VolcanoBodyConfig blocks = cfg.VolcanoBody;
                HashSet<ushort> dry = DryHalves(blocks), wetSlabs = WetSlabs(blocks);
                off.VolcanoBody.Sinter = 0;
                int sea = cfg.WaterLevel;
                FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
                string at = $"seed {field.Seed} field at {field.F.Centre}, R {field.F.ShapeRadius}";
                HashSet<int2> origins = new();
                foreach (Feature p in field.Parts.Where(p => Live(p, sea)))
                    origins.UnionWith(Around(p.Centre, p.ShapeRadius + 1));
                using Block on = new(_graph, cfg, origins);
                using Block bare = new(_graph, off, origins);
                SheetGroundGrid grid = new(bare.Chunks);
                Dictionary<int2, int> deepest = new();
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in on.Chunks){
                    DensityProbeResult p = chunk.Value, q = bare.At(chunk.Key, out _);
                    total.Add(p.Counters.Springs);
                    Assert.AreEqual(0, q.Counters.Springs.Parts, $"{at}: springs without Sinter");
                    Feature* list = (Feature*)p.Features.GetUnsafeReadOnlyPtr();
                    Feature[] listed = p.Features.GetSubArray(0, p.FeatureCount).ToArray()
                        .Where(x => x.Type == _geothermal && ColourSprings.IsPart(x) && Live(x, sea)).ToArray();
                    Feature[] springs = listed.Where(x => x.Variant == ColourSprings.PartSpring).ToArray();
                    Feature[] waters = listed.Where(x => x.Variant != ColourSprings.PartGeyser).ToArray();
                    Feature[] cascades = listed.Where(x => x.Variant == ColourSprings.PartTerrace).ToArray();
                    fixed (Feature* parts = listed)
                    fixed (short* heights = grid.Heights)
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            int2 column = chunk.Key + new int2(x, z);
                            int c = x * N + z, ground = GroundOf(q, c);
                            ColourSprings.SheetGround sheetGround = grid.View(heights, q, _surface);
                            if (!ColourSprings.TargetOf(parts, listed.Length, column.x, column.y, cfg.Seed, sea, blocks, sheetGround, out ColourSprings.Target t)){
                                float o = ColourSprings.Fringe(list, p.FeatureCount, types, column.x, column.y, p.TreeLineWobble[c]);
                                for (int y = 0; y < H; y++){
                                    ushort now = p.Voxels[c * H + y], was = q.Voxels[c * H + y];
                                    if (now == was) continue;
                                    bool top = y == ground && o >= 0f && o < ColourSprings.FringeDead;
                                    if (top && (now == blocks.DirtCoarse || (now == blocks.Sinter && o < ColourSprings.FringeBare))){
                                        fringe++;
                                        continue;
                                    }

                                    Assert.Fail($"{at}: ({column.x}, {y}, {column.y}) changed from {_ids.Name(was)} to {_ids.Name(now)} outside every part (fringe {o:0.00})");
                                }

                                untouched++;
                                continue;
                            }

                            Count(kinds, KindNames[t.Kind]);
                            string cat = $"{at}: column {column}, {KindNames[t.Kind]}";
                            // A pool, a geyser and a small spring lie on the plain, clear of the fringe (DEC-864); a cascade
                            // starts up the cone above it and may leave it (DEC-865 look 1).
                            bool cascade = t.Kind is ColourSprings.KindPool or ColourSprings.KindDam;
                            if (cascade && ColourSprings.Fringe(list, p.FeatureCount, types, column.x, column.y, p.TreeLineWobble[c]) >= 0f) offPlain++;

                            foreach (Feature part in listed)
                                if (part.Variant != ColourSprings.PartTerrace && (part.Variant != ColourSprings.PartSpring || part.Member != 1))
                                    if (math.distance(column, part.Centre) <= ColourSprings.Keep(part)){
                                        Assert.Less(ColourSprings.Fringe(list, p.FeatureCount, types, column.x, column.y, p.TreeLineWobble[c]), 0f,
                                            $"{cat}: part at {part.Centre} on the plain");
                                        onPlain++;
                                    }
                            if (ColourSprings.Cuts(t.Kind)){
                                // No shaft: the ground the pass cuts lies near its level, as on the plain it was measured on (a cone does not raise it).
                                int cut = ground - ColourSprings.Surface(t);
                                cutDeepest = math.max(cutDeepest, cut);
                                if (cascade){
                                    cascadeColumns++;
                                    if (cut > 3) cascadeCutOver3++;
                                    if (cut > cascadeCut){
                                        cascadeCut = cut;
                                        cascadeCutAt = $"{column} {KindNames[t.Kind]}";
                                    }
                                }
                                Assert.LessOrEqual(cut, ShaftMax, $"{cat}: a shaft, the ground at {ground} over the level {ColourSprings.Surface(t)}");
                                // A step cuts at most its step height less two under its uncut ground (DEC-865 look 4).
                                if (cascade) Assert.LessOrEqual(grid.At(column) - ColourSprings.Surface(t), 1, $"{cat}: cut into the uncut ground at {grid.At(column)}");
                                Assert.AreEqual(_ids.Name(t.Block), _ids.Name(p.Voxels[c * H + t.Top]), $"{cat}: the top block at y {t.Top}");
                                for (int y = t.Top + 1; y <= t.Water; y++)
                                    Assert.AreEqual(cfg.WaterVoxel, p.Voxels[c * H + y], $"{cat}: water at y {y}");
                                int surface = ColourSprings.Surface(t);
                                Assert.AreNotEqual(cfg.WaterVoxel, p.Voxels[c * H + surface + 1], $"{cat}: water over the level");
                                if (t.Kind == ColourSprings.KindWater){
                                    Feature owner = waters.OrderBy(s => math.distance(s.Centre, column) / s.Crater).First();
                                    int depth = t.Water - t.Top;
                                    deepest[owner.Centre] = math.max(deepest.TryGetValue(owner.Centre, out int d) ? d : 0, depth);
                                    if (depth == 1) Assert.IsTrue(t.Block == blocks.SpringFloor || t.Block == blocks.SpringFloorSlabWet, $"{cat}: the shallows over SpringFloor");
                                    if (depth == 0) Assert.AreEqual(blocks.MatYellowSlabWet, t.Block, $"{cat}: the yellow mat's edge half under water");
                                    Assert.IsTrue(waters.Any(s => s.Foot == t.Water), $"{cat}: water at a spring's or a pool's level");
                                }

                                if (t.Kind == ColourSprings.KindYellow) Assert.IsTrue(waters.Any(s => s.Foot == t.Top), $"{cat}: the yellow mat at {t.Top}");
                                if (t.Kind == ColourSprings.KindDry) Assert.AreEqual(blocks.DirtCoarse, t.Block, $"{cat}: a dried pool's floor");
                                // A sheet's pool at one of its steps' water, a rim one over a step.
                                // A sheet reaching the column (two fields of one volcano may list two) set its step.
                                int[] steps = cascades.Select(x => ColourSprings.StepWater(x, grid.At(column))).ToArray();
                                if (t.Kind == ColourSprings.KindPool) Assert.Contains(t.Water, steps, $"{cat}: a pool at its column's step water");
                                if (t.Kind == ColourSprings.KindDam){
                                    // A rim no pool at its water keeps lies flush with its ground (look 5 review).
                                    if (t.Top == grid.At(column) && !steps.Contains(t.Top - 1)) Count(kinds, "flush rim");
                                    else Assert.Contains(t.Top - 1, steps, $"{cat}: a rim one over its column's step water");
                                    Count(kinds, "rim");
                                    // A rim on a chunk edge decided by a step in the next chunk: its ground came from the ring (FloraRing).
                                    if ((x == 0 || x == N - 1 || z == 0 || z == N - 1) && grid.At(column) >= 0) Count(kinds, "seam rim");
                                }
                                continue;
                            }

                            // A built column is never cut: its ground stays, the vent aside.
                            if (t.Vent){
                                for (int y = math.max(1, t.Low); y <= t.Top; y++) Assert.AreEqual(0, p.Voxels[c * H + y], $"{cat}: the open vent at y {y}");
                                continue;
                            }

                            Assert.AreNotEqual(0, p.Solid[c * H + ground], $"{cat}: the ground at y {ground} stays");
                            if (t.Top > ground){
                                Assert.AreEqual(_ids.Name(t.Block), _ids.Name(p.Voxels[c * H + t.Top]), $"{cat}: the top block at y {t.Top}");
                                for (int y = ground + 1; y < t.Top; y++)
                                    Assert.AreEqual(_ids.Name(t.Half && t.Full != 0 && y == t.Top - 1 ? t.Full : t.Fill), _ids.Name(p.Voxels[c * H + y]), $"{cat}: built up at y {y}");
                                if (t.Half && t.Full != 0 && t.Top - 1 == ground)
                                    Assert.AreEqual(_ids.Name(t.Full), _ids.Name(p.Voxels[c * H + ground]), $"{cat}: the half's whole block at y {ground}");
                                buildUp = math.max(buildUp, t.Top - ground);
                                if (cascade){
                                    cascadeBuild = math.max(cascadeBuild, t.Top - ground);
                                    if (t.Top - ground > 4) cascadeBuildOver4++;
                                }
                            }
                            else if (t.Recolour)
                                Assert.AreEqual(_ids.Name(t.Half ? t.Full : t.Block), _ids.Name(p.Voxels[c * H + ground]), $"{cat}: the top coloured at y {ground}");
                            else
                                Assert.AreEqual(q.Voxels[c * H + ground], p.Voxels[c * H + ground], $"{cat}: the flank under the ground leaves it");

                            // A spring's orange mat and a pool's orange rim a slab on a whole block at its level (DEC-862, DEC-864).
                            if (t.Block == blocks.MatOrange || t.Block == blocks.MatOrangeSlab)
                                Assert.IsTrue(waters.Any(s => s.Foot == t.Top) || waters.Any(s => s.Foot + 1 == t.Top && t.Half && t.Full == blocks.MatOrange),
                                    $"{cat}: an orange mat at {t.Top}");
                        }

                    for (int i = 0; i < N * N * H; i++){
                        ushort v = p.Voxels[i];
                        if (v == cfg.IceVoxel && q.Voxels[i] != cfg.IceVoxel) Assert.Fail($"{at}: ice from the pass in chunk {chunk.Key}");
                        if (v != q.Voxels[i]){
                            if (dry.Contains(v)) Count(halves, "slab");
                            if (wetSlabs.Contains(v)) Count(halves, "in-water slab");
                        }

                        if ((v != cfg.WaterVoxel && !wetSlabs.Contains(v)) || q.Voxels[i] == v) continue;
                        water++;
                        int c = i / H, y = i % H;
                        int3 w = new(chunk.Key.x + c / N, y, chunk.Key.y + c % N);
                        foreach (int3 s in Sides){
                            int3 n = w + s;
                            DensityProbeResult np = on.At(n.xz, out int nc);
                            if (np == null) continue;
                            ushort beside = np.Voxels[nc * H + n.y];
                            if (beside == 0) Assert.Fail($"{at}: the spring water at {w} touches air at {n}");
                            // A half block holds no water at its own height (DEC-850).
                            if (s.y == 0 && dry.Contains(beside)) Assert.Fail($"{at}: the spring water at {w} beside {_ids.Name(beside)} at {n}");
                        }
                    }
                }

                foreach (Feature p in field.Parts.Where(p => Live(p, sea) && p.Variant == ColourSprings.PartSpring && p.Crater >= 7f)){
                    Assert.IsTrue(deepest.TryGetValue(p.Centre, out int d), $"{at}: the spring at {p.Centre} wrote no water");
                    Assert.GreaterOrEqual(d, 6, $"{at}: the spring at {p.Centre} (r {p.Crater:0.0}) is {d} deep");
                }
            }

            TestContext.WriteLine($"{total}; {water} water voxels written, {untouched} columns untouched, {fringe} fringe tops, {onPlain} part columns on the plain, {offPlain} cascade columns off it, highest build-up {buildUp}, deepest cut {cutDeepest}; cascades: {cascadeColumns} cut columns, {cascadeCutOver3} cut over 3, deepest {cascadeCut} at {cascadeCutAt}, {cascadeBuildOver4} built over 4, highest {cascadeBuild}; " +
                                  $"targets {Tally(kinds)}; halves {Tally(halves)}");
            foreach (string half in new[]{ "slab", "in-water slab" }) Assert.IsTrue(halves.ContainsKey(half), $"the springs use {half}s ({Tally(halves)})");
            Assert.Greater(total.Parts, 0, "the chunks reach the parts");
            Assert.AreEqual(0, total.Dropped, "parts left out past the list's cap");
            Assert.Greater(water, 0, "the springs hold water");
            Assert.Greater(onPlain, 0, "pools, geysers or small springs checked against the plain");
            List<string> want = new(){ "water", "yellow", "build", "geyser" };
            if (fields.Any(f => f.Parts.Any(p => p.Variant == ColourSprings.PartPool && p.Top > 0f && Live(p, _configs[f.Seed].WaterLevel)))) want.Add("dry");
            if (fields.Any(f => f.Parts.Any(p => p.Variant == ColourSprings.PartTerrace && Live(p, _configs[f.Seed].WaterLevel)))){
                want.Add("pool");
                want.Add("dam");
            }
            foreach (string kind in want) Assert.IsTrue(kinds.ContainsKey(kind), $"targets of kind {kind} ({Tally(kinds)})");
            // The sheets' rims lie flush where no pool keeps them and on chunk edges from the ring's ground (DEC-865).
            if (want.Contains("dam"))
                foreach (string rim in new[]{ "flush rim", "seam rim" })
                    Assert.Greater(kinds.TryGetValue(rim, out int n) ? n : 0, 0, $"{rim}s ({Tally(kinds)})");
        }

        /// <summary>
        ///     The terrace sheets beside their fields' other parts (DEC-865) on every seed: round each live part of up to two
        ///     sheet fields a seed, out to the reach a sheet keeps clear of it and three past, every water voxel the pass writes
        ///     has no air beside or under it, across the chunk seams too (each chunk lists the parts its seal reads); some
        ///     part's reach crosses a seam.
        /// </summary>
        [Test]
        public unsafe void Terraces_HoldTheirWater_BesideTheirParts(){
            int seeds = 0, fieldsChecked = 0, partsChecked = 0, atSeams = 0;
            long water = 0;
            foreach (IGrouping<uint, Field> group in TerraceFields().GroupBy(f => f.Seed)){
                seeds++;
                foreach (Field field in group.Take(2)){
                    WorldGenConfig cfg = _configs[field.Seed], off = cfg;
                    off.VolcanoBody.Sinter = 0;
                    int sea = cfg.WaterLevel;
                    HashSet<ushort> wetSlabs = WetSlabs(cfg.VolcanoBody);
                    Feature[] others = field.Parts.Where(p => Live(p, sea) && p.Variant != ColourSprings.PartTerrace).ToArray();
                    if (others.Length == 0) continue;
                    fieldsChecked++;
                    string at = $"seed {field.Seed} field at {field.F.Centre}, R {field.F.ShapeRadius}";
                    HashSet<int2> origins = new();
                    foreach (Feature p in others){
                        int reach = (int)math.ceil(math.max(p.ShapeRadius, ColourSprings.Keep(p) + ColourSprings.SheetClear)) + 3;
                        List<int2> around = Around(p.Centre, reach).ToList();
                        partsChecked++;
                        if (around.Count > 1) atSeams++;
                        origins.UnionWith(around);
                    }

                    using Block on = new(_graph, cfg, origins);
                    using Block bare = new(_graph, off, origins);
                    foreach (KeyValuePair<int2, DensityProbeResult> chunk in on.Chunks){
                        DensityProbeResult p = chunk.Value, q = bare.At(chunk.Key, out _);
                        for (int i = 0; i < N * N * H; i++){
                            ushort v = p.Voxels[i];
                            if ((v != cfg.WaterVoxel && !wetSlabs.Contains(v)) || q.Voxels[i] == v) continue;
                            water++;
                            int c = i / H, y = i % H;
                            int3 w = new(chunk.Key.x + c / N, y, chunk.Key.y + c % N);
                            foreach (int3 s in Sides){
                                int3 n = w + s;
                                DensityProbeResult np = on.At(n.xz, out int nc);
                                if (np != null && np.Voxels[nc * H + n.y] == 0) Assert.Fail($"{at}: the water at {w} touches air at {n}");
                            }
                        }
                    }
                }
            }

            TestContext.WriteLine($"{seeds} seeds with sheets, {fieldsChecked} fields with other parts, {partsChecked} parts ({atSeams} across a seam), {water} water voxels written");
            Assert.Greater(partsChecked, 0, "sheet fields with other live parts");
            Assert.Greater(atSeams, 0, "a part whose reach crosses a chunk seam");
            Assert.Greater(water, 0, "water written round the parts");
        }

        /// <summary>
        ///     A terrace sheet with a geyser 5 columns short of a chunk seam (DEC-865, the #213 review): the geyser's cone stays
        ///     in its chunk, but the reach the sheet keeps clear of it crosses the seam. Each of the two chunks' lists
        ///     (<see cref="ColourSprings.List" />) gives every one of its columns the target all the parts give it, so the chunks
        ///     agree on the columns the seal reads across the seam; past the seam the geyser clears some sheet columns.
        /// </summary>
        [Test]
        public unsafe void List_AgreesAcrossTheSeam_BesideAGeyser(){
            const int sea = 60, size = DensityLayout.LatticeSize;
            uint seed = BiomeWorldReport.Seeds[0];
            VolcanoBodyConfig blocks = _configs[seed].VolcanoBody;
            FeatureTypeDef[] types ={ new(){ Shape = (byte)FeatureShape.Geothermal } };
            Feature field = new(){ Type = 0, Variant = ColourSprings.PartField, Centre = new int2(N / 2, 8), ShapeRadius = 40, Hash = 0x9E3779B9u };
            Feature sheet = ColourSprings.Sheet(field, new Feature{ Centre = new int2(-300, 8), ShapeRadius = 400 });
            // The ground falls 0.3 a block to +x (steep enough for steps); the geyser's cone r 2.5 stays short of the seam at N,
            // the sheet keeps clear of it to 5.5 (to N, past the seam).
            static float Ground(int x){
                return 200f - .3f * x;
            }

            Feature geyser = new(){
                Type = 0, Variant = ColourSprings.PartGeyser, Centre = new int2(N - 5, 8), Crater = 2.5f, Top = 4f, Foot = math.floor(Ground(N - 5)), ShapeRadius = 4
            };
            Assert.Greater(ColourSprings.Keep(geyser) + ColourSprings.SheetClear, 5f, "the cleared reach crosses the seam");
            Feature[] list ={ field, sheet, geyser }, all ={ sheet, geyser }, only ={ sheet };
            int2 lo = new(-48, -48);
            const int stride = 128;
            short[] heights = new short[stride * stride];
            for (int x = 0; x < stride; x++)
            for (int z = 0; z < stride; z++)
                heights[x * stride + z] = (short)math.floor(Ground(lo.x + x));
            float[] lattice = new float[size * size];
            Feature[] parts = new Feature[ColourSprings.NearMax];
            int mismatched = 0, cleared = 0, compared = 0;
            string first = "";
            fixed (Feature* l = list, a = all, s = only, ps = parts)
            fixed (FeatureTypeDef* ty = types)
            fixed (short* h = heights)
            fixed (float* lat = lattice)
                foreach (int2 origin in new[]{ new int2(0, 0), new int2(N, 0) }){
                    int2 latticeOrigin = origin - DensityLayout.Padding;
                    for (int lz = 0; lz < size; lz++)
                    for (int lx = 0; lx < size; lx++)
                        lattice[lz * size + lx] = Ground(latticeOrigin.x + 4 * lx);
                    ColourSprings.SheetGround view = new(){ Heights = h, Stride = stride, HeightsOrigin = lo, Surface = lat, LatticeOrigin = latticeOrigin };
                    int count = ColourSprings.List(l, list.Length, ty, sea, origin, ps, out bool sheets, out _, out _, out _, out _);
                    Assert.IsTrue(sheets, $"chunk {origin} lists the sheet");
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 c = origin + new int2(x, z);
                        bool inChunk = ColourSprings.TargetOf(ps, count, c.x, c.y, seed, sea, blocks, view, out ColourSprings.Target got);
                        bool truth = ColourSprings.TargetOf(a, all.Length, c.x, c.y, seed, sea, blocks, view, out ColourSprings.Target want);
                        compared++;
                        if (inChunk != truth || got.Kind != want.Kind || got.Top != want.Top || got.Water != want.Water || got.Block != want.Block ||
                            got.Half != want.Half || got.Wet != want.Wet){
                            if (mismatched++ == 0)
                                first = $"column {c} in chunk {origin}: {KindNames[inChunk ? got.Kind : 0]} top {got.Top} water {got.Water}, all parts give " +
                                        $"{KindNames[truth ? want.Kind : 0]} top {want.Top} water {want.Water}";
                        }

                        bool stepAlone = ColourSprings.TargetOf(s, 1, c.x, c.y, seed, sea, blocks, view, out ColourSprings.Target alone) &&
                                         alone.Kind is ColourSprings.KindPool or ColourSprings.KindDam;
                        if (origin.x == N && stepAlone && !(truth && want.Kind is ColourSprings.KindPool or ColourSprings.KindDam)) cleared++;
                    }
                }

            TestContext.WriteLine($"{compared} columns compared, {mismatched} differ, {cleared} sheet columns past the seam cleared by the geyser");
            Assert.Greater(cleared, 0, "sheet columns past the seam the geyser clears");
            Assert.AreEqual(0, mismatched, $"the chunks disagree with all the parts: {first}");
        }

        /// <summary>
        ///     The chunk's window of unsealed targets (the pass resolves each column once, DEC-865, the #213 review): over the
        ///     chunks of the first terrace field's sheet, the targets through the window (<see cref="ColourSprings.WindowTargets" />)
        ///     are those <see cref="ColourSprings.TargetOf" /> gives, which resolves every column it reads anew; some are pools
        ///     and some rims.
        /// </summary>
        [Test]
        public unsafe void Window_GivesTheTargetsResolveGives(){
            Field field = TerraceFields().First();
            WorldGenConfig cfg = _configs[field.Seed], off = cfg;
            off.VolcanoBody.Sinter = 0;
            int sea = cfg.WaterLevel;
            Feature t = field.Parts.First(p => p.Variant == ColourSprings.PartTerrace);
            using Block bare = new(_graph, off, Around(t.Centre, t.ShapeRadius + 1));
            SheetGroundGrid grid = new(bare.Chunks);
            FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
            System.Reflection.FieldInfo[] members = typeof(ColourSprings.Target).GetFields();
            Feature[] parts = new Feature[ColourSprings.NearMax];
            ColourSprings.Target[] got = new ColourSprings.Target[N * N];
            byte[] hit = new byte[N * N];
            int windowed = 0, pools = 0, rims = 0, mismatched = 0;
            string first = "";
            fixed (Feature* ps = parts)
            fixed (short* heights = grid.Heights)
            fixed (ColourSprings.Target* g = got)
            fixed (byte* h = hit)
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in bare.Chunks){
                    DensityProbeResult p = chunk.Value;
                    int count = ColourSprings.List((Feature*)p.Features.GetUnsafeReadOnlyPtr(), p.FeatureCount, types, sea, chunk.Key, ps, out _, out _, out _, out _,
                        out int dropped);
                    Assert.AreEqual(0, dropped, $"chunk {chunk.Key} leaves parts out");
                    ColourSprings.SheetGround view = grid.View(heights, p, _surface);
                    if (!ColourSprings.WindowTargets(ps, count, chunk.Key, cfg.Seed, sea, cfg.VolcanoBody, view, g, h)) continue;
                    windowed++;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 c = chunk.Key + new int2(x, z);
                        bool truth = ColourSprings.TargetOf(ps, count, c.x, c.y, cfg.Seed, sea, cfg.VolcanoBody, view, out ColourSprings.Target want);
                        int i = x * N + z;
                        bool same = (h[i] != 0) == truth;
                        if (same && truth){
                            object a = g[i], b = want;
                            same = members.All(m => Equals(m.GetValue(a), m.GetValue(b)));
                            if (want.Kind == ColourSprings.KindPool) pools++;
                            if (want.Kind == ColourSprings.KindDam) rims++;
                        }

                        if (same) continue;
                        if (mismatched++ == 0)
                            first = $"column {c}: window {KindNames[h[i] != 0 ? g[i].Kind : 0]} top {g[i].Top} water {g[i].Water}, resolved {KindNames[truth ? want.Kind : 0]} " +
                                    $"top {want.Top} water {want.Water}";
                    }
                }

            TestContext.WriteLine($"seed {field.Seed} field at {field.F.Centre}: {windowed} chunks through the window, {pools} pools, {rims} rims, {mismatched} differ");
            Assert.Greater(windowed, 0, "chunks that list the sheet");
            Assert.Greater(pools, 0, "pools through the window");
            Assert.Greater(rims, 0, "rims through the window");
            Assert.AreEqual(0, mismatched, $"the window and the resolved targets differ: {first}");
        }

        /// <summary>A chunk reached by more parts than its list holds (<see cref="ColourSprings.NearMax" />) counts the ones it leaves out.</summary>
        [Test]
        public unsafe void List_CountsThePartsPastItsCap(){
            const int sea = 60, extra = 6;
            FeatureTypeDef[] types ={ new(){ Shape = (byte)FeatureShape.Geothermal } };
            Feature[] list = Enumerable.Range(0, ColourSprings.NearMax + extra).Select(i => new Feature{
                Type = 0, Variant = ColourSprings.PartGeyser, Centre = new int2(i % N, i / N), Crater = 2.5f, Top = 4f, Foot = 100f, ShapeRadius = 4
            }).ToArray();
            Feature[] parts = new Feature[ColourSprings.NearMax];
            fixed (Feature* l = list, ps = parts)
            fixed (FeatureTypeDef* ty = types){
                int count = ColourSprings.List(l, list.Length, ty, sea, int2.zero, ps, out _, out _, out _, out _, out int dropped);
                Assert.AreEqual(ColourSprings.NearMax, count, "the list is full");
                Assert.AreEqual(extra, dropped, "the parts past the cap are counted");
            }
        }

        /// <summary>
        ///     The dead fringe past the plain's edge (DEC-847) round up to four fields: the bare zone wears coarse dirt or Sinter
        ///     where its top was soil and grows no plant; the dead zone grows only dead grass and dead bushes; no living tree
        ///     stands in either or on the plain's edge, only bleached snags (DEC-858), and some do; the outer zone grows some
        ///     dry grass.
        /// </summary>
        [Test]
        public unsafe void Fringe_IsBareThenDeadThenDry(){
            List<Field> fields = SomeFields();
            Dictionary<string, int> tally = new();
            foreach (Field field in fields){
                Feature f = field.F;
                WorldGenConfig cfg = _configs[field.Seed];
                VolcanoBodyConfig blocks = cfg.VolcanoBody;
                int sea = cfg.WaterLevel;
                FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
                float width = math.clamp(ColourSprings.FringeShare * f.ShapeRadius, ColourSprings.FringeMin, ColourSprings.FringeMax);
                string at = $"seed {field.Seed} field at {f.Centre}, R {f.ShapeRadius}";
                foreach (int2 origin in Around(f.Centre, (int)math.ceil(f.ShapeRadius + width))){
                    // Only the chunks the ring round the plain's edge crosses (the edge wobbles inward by up to half R).
                    float2 near = math.clamp((float2)f.Centre, origin, origin + N), far = math.select((float2)origin, origin + N, f.Centre < origin + N / 2);
                    if (math.distance(near, f.Centre) > f.ShapeRadius + width || math.distance(far, f.Centre) < .4f * f.ShapeRadius) continue;
                    using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin);
                    Feature* list = (Feature*)p.Features.GetUnsafeReadOnlyPtr();
                    Feature[] listed = p.Features.GetSubArray(0, p.FeatureCount).ToArray()
                        .Where(x => x.Type == _geothermal && ColourSprings.IsPart(x) && Live(x, sea)).ToArray();
                    // Whether a target reaches the column does not hang on the ground one past the chunk (only the seal reads it).
                    SheetGroundGrid grid = new(new[]{ new KeyValuePair<int2, DensityProbeResult>(origin, p) });
                    fixed (short* heights = grid.Heights)
                    fixed (Feature* parts = listed)
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            int2 column = origin + new int2(x, z);
                            int c = x * N + z;
                            float o = ColourSprings.Fringe(list, p.FeatureCount, types, column.x, column.y, p.TreeLineWobble[c]);
                            if (o < -ColourSprings.DeadTreeIn || o >= 1f || ColourSprings.TargetOf(parts, listed.Length, column.x, column.y, cfg.Seed, sea, blocks, grid.View(heights, p, _surface), out _))
                                continue;
                            int ground = GroundOf(p, c);
                            if (ground < 0 || ground + 1 >= H) continue;
                            ushort top = p.Voxels[c * H + ground], above = p.Voxels[c * H + ground + 1];
                            if (_ids.Name(above) == "std:LogBleached"){
                                Count(tally, o < 0f ? "snag logs on the plain" : "snag logs in the fringe");
                                continue;
                            }

                            if (o < 0f) continue;
                            string zone = o < ColourSprings.FringeBare ? "bare" : o < ColourSprings.FringeDead ? "dead" : "outer";
                            string pat = $"{at}: {zone} zone at {column} (fringe {o:0.00}), {_ids.Name(above)} on {_ids.Name(top)}";
                            Count(tally, zone);
                            if (zone != "outer") Assert.IsFalse(_ids.Name(above).Contains("Log"), $"{pat}: a living tree");
                            if (top == blocks.DirtCoarse) Count(tally, "coarse dirt");
                            if (cfg.VoxelClassOf(above) != Engine.Scripts.WorldGen.Flora.FloraVoxelClass.Foliage) continue;
                            if (zone == "bare") Assert.Fail($"{pat}: a plant");
                            if (zone == "dead") Assert.IsTrue(above == blocks.DeadGrass || above == blocks.DeadBush, $"{pat}: a living plant");
                            if (above == blocks.DeadGrass || above == blocks.DeadBush) Count(tally, "dead plants");
                            if (above == blocks.DryGrass) Count(tally, "dry grass");
                        }
                }
            }

            TestContext.WriteLine($"{fields.Count} fields: {Tally(tally)}");
            foreach (string kind in new[]{ "bare", "dead", "outer", "coarse dirt", "dead plants", "dry grass", "snag logs in the fringe" })
                Assert.Greater(tally.TryGetValue(kind, out int n) ? n : 0, 0, $"{kind} in the fringes ({Tally(tally)})");
        }

        /// <summary>
        ///     The plain is open and free of snow and ice (DEC-840, DEC-843): no column with a field share of at least 0.15 wears
        ///     snow, a snow layer or ice on top, on the probed fields and the highest field of the five seeds, and most of it
        ///     wears Sinter or a spring's blocks.
        /// </summary>
        [Test]
        public unsafe void Plains_AreSinterAndSnowFree(){
            List<Field> fields = SomeFields();
            Field highest = AllFields().OrderByDescending(f => f.F.BaseY).First();
            if (!fields.Any(f => f.Seed == highest.Seed && f.Index == highest.Index)) fields.Add(highest);
            int inner = 0, light = 0;
            Dictionary<string, int> tops = new();
            foreach (Field field in fields){
                Feature f = field.F;
                WorldGenConfig cfg = _configs[field.Seed];
                HashSet<ushort> spring = SpringBlocks(cfg.VolcanoBody);
                FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
                float* ch = stackalloc float[GraphInputs.Count];
                foreach (int2 origin in Around(f.Centre, f.ShapeRadius / 2)){
                    using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin);
                    Feature* list = (Feature*)p.Features.GetUnsafeReadOnlyPtr();
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = origin + new int2(x, z);
                        FeatureField.Fill(list, p.FeatureCount, types, column.x, column.y, ch);
                        if (ch[GraphInputs.Field] < RelativeShapes.FieldBare) continue;
                        int c = x * N + z, top = -1;
                        for (int y = H - 1; y >= 0 && top < 0; y--)
                            if (p.Voxels[c * H + y] != 0)
                                top = y;
                        if (top < 0) continue;
                        inner++;
                        ushort v = p.Voxels[c * H + top];
                        string name = _ids.Name(v);
                        Count(tops, name);
                        if (spring.Contains(v) || v == cfg.WaterVoxel) light++;
                        if (name.Contains("Snow") || name.Contains("Ice"))
                            Assert.Fail($"seed {field.Seed} field at {f.Centre}: {name} on top at {column}, field share {ch[GraphInputs.Field]:0.00}");
                    }
                }
            }

            TestContext.WriteLine($"{fields.Count} fields, {inner} plain columns, {light} light: {Tally(tops)}");
            Assert.Greater(inner, 0, "the plains were probed");
            Assert.Greater(light, inner / 2, $"the plains wear Sinter ({Tally(tops)})");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The report.
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     The terrace sheets (DEC-865 look 4, the tuning tool): per volcano field with a sheet its step height and, over its
        ///     chunks with the pass on, its plain's columns, those steep enough, its pools and rims and their levels.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public unsafe void Sheets_Report(){
            StringBuilder s = new();
            foreach (Field field in AllFields().Where(f => f.OfVolcano)){
                Feature f = field.F;
                Feature[] sheets = field.Parts.Where(p => p.Variant == ColourSprings.PartTerrace).ToArray();
                if (sheets.Length == 0) continue;
                Feature t = sheets[0];
                WorldGenConfig cfg = _configs[field.Seed], off = cfg;
                off.VolcanoBody.Sinter = 0;
                int sea = cfg.WaterLevel;
                using Block bare = new(_graph, off, Around(t.Centre, t.ShapeRadius + 1));
                SheetGroundGrid grid = new(bare.Chunks);
                long plain = 0, steep = 0, pools = 0, rims = 0;
                int lo = int.MaxValue, hi = int.MinValue;
                Feature[] parts = field.Parts.Where(p => Live(p, sea)).ToArray();
                fixed (Feature* ps = parts)
                fixed (short* heights = grid.Heights)
                    foreach (KeyValuePair<int2, DensityProbeResult> chunk in bare.Chunks){
                        ColourSprings.SheetGround view = grid.View(heights, chunk.Value, _surface);
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            int2 column = chunk.Key + new int2(x, z);
                            if (math.distance(column, t.Centre) > ColourSprings.SheetPlain * t.Depth) continue;
                            plain++;
                            if (view.Slope(column.x, column.y) >= ColourSprings.SlopeMin) steep++;
                            if (!ColourSprings.TargetOf(ps, parts.Length, column.x, column.y, cfg.Seed, sea, cfg.VolcanoBody, view, out ColourSprings.Target target)) continue;
                            if (target.Kind == ColourSprings.KindPool){
                                pools++;
                                lo = math.min(lo, target.Water);
                                hi = math.max(hi, target.Water);
                            }
                            else if (target.Kind == ColourSprings.KindDam) rims++;
                        }
                    }

                s.AppendLine($"seed {field.Seed} field {f.Centre} R {f.ShapeRadius}: step {t.Activity}, plain {plain} columns, steep {steep}, pools {pools}, rims {rims}, water {lo}…{hi}");
            }

            TestContext.WriteLine(s.ToString());
        }

        /// <summary>
        ///     The colour springs report (the tuning tool and the tour's spots): per seed in the 32 km square the fault and
        ///     volcano fields, their parts by kind, the parts dropped as too steep or near the sea, the largest
        ///     crater build-up (from a spring's reach: its level over its lowest sample), and every live part's spot. Writes
        ///     Temp/springs-spots.txt.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public void SpringsReport_FiveSeeds(){
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder s = new(), spots = new();
            s.AppendLine("Colour springs report (32 km square per seed)");
            foreach (uint seed in BiomeWorldReport.Seeds){
                Dictionary<string, int> tally = new();
                int sea = _configs[seed].WaterLevel, buildUp = 0;
                int2 highest = default;
                foreach (Field field in Fields(seed).OrderBy(f => math.lengthsq((float2)f.F.Centre))){
                    Count(tally, field.OfVolcano ? "volcano fields" : "fault fields");
                    spots.AppendLine(string.Format(inv, "{0} {1} {2} {3} R {4} base {5:0}", seed, field.F.Centre.x, field.F.Centre.y,
                        field.OfVolcano ? "volcano_field" : "fault_field", field.F.ShapeRadius, field.F.BaseY));
                    foreach (Feature p in field.Parts){
                        string kind = p.Variant == ColourSprings.PartGeyser ? "geyser" : p.Variant == ColourSprings.PartPool ? p.Top > 0f ? "dried pool" : "pool" :
                            p.Variant == ColourSprings.PartTerrace ? "cascade" : p.Member == 1 ? "big" : "small";
                        if (!Live(p, sea)){
                            Count(tally, p.ShapeRadius > 0 ? $"{kind} dropped near the sea" : p.Level == ColourSprings.ConeSlot ? $"{kind} dropped on the cone" :
                                math.isnan(p.BaseY) ? $"{kind} dropped without a base" : $"{kind} dropped as too steep or off the plain");
                            continue;
                        }

                        if (p.Variant == ColourSprings.PartTerrace){
                            Count(tally, kind);
                            spots.AppendLine(string.Format(inv, "{0} {1} {2}   terraces of step {3} on R {4:0}", seed, p.Centre.x, p.Centre.y, p.Activity, p.Depth));
                            continue;
                        }

                        Count(tally, kind);
                        if (p.Variant == ColourSprings.PartSpring){
                            int up = p.ShapeRadius - (int)math.ceil(ColourSprings.RingOuter(p.Crater) + 5f) + 2;
                            if (up > buildUp){
                                buildUp = up;
                                highest = p.Centre;
                            }
                        }

                        spots.AppendLine(string.Format(inv, "{0} {1} {2}   {3} r {4:0.0}{5} level {6:0}", seed, p.Centre.x, p.Centre.y, kind, p.Crater,
                            p.Variant == ColourSprings.PartSpring ? string.Format(inv, " ({0:0} across)", ColourSprings.Diameter(p.Crater)) : "", p.Foot));
                    }
                }

                s.AppendLine($"seed {seed}: {Tally(tally)}; largest crater build-up about {buildUp} at {highest}");
            }

            s.AppendLine();
            s.AppendLine("Spots (seed x z kind):");
            s.Append(spots);
            TestContext.WriteLine(s.ToString());
            Directory.CreateDirectory("Temp");
            File.WriteAllText("Temp/springs-spots.txt", s.ToString());
        }
    }
}
