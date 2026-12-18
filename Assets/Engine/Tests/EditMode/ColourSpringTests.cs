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
    ///     The geothermal fields and their colour springs (§10.18, DEC-834, DEC-837…844, AD-233…240) on the shipped settings
    ///     and five seeds: the row, the fields round faults and dormant volcanoes, the parts inside their field, every chunk
    ///     listing the same parts, the pass writing exactly its targets with the water held, and the plain open and free of snow.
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
        private int _volcano, _geothermal;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsNotNull(shipped);
            _ids = new FixtureVoxelIds();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, _ids.Id, Allocator.Persistent);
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

        /// <summary>Up to two fault fields and two volcano fields with a live big spring, the first with a terrace if any has one.</summary>
        private List<Field> SomeFields(){
            List<Field> all = AllFields().Where(f => f.Parts.Any(p => p.Variant == ColourSprings.PartSpring && Live(p, _configs[f.Seed].WaterLevel))).ToList();
            List<Field> picked = new();
            Field terrace = all.FirstOrDefault(f => f.Parts.Any(p => p.Notch > 0f && Live(p, _configs[f.Seed].WaterLevel)));
            if (terrace.Parts != null) picked.Add(terrace);
            foreach (bool ofVolcano in new[]{ false, true })
                picked.AddRange(all.Where(f => f.OfVolcano == ofVolcano && !picked.Any(p => p.Seed == f.Seed && p.Index == f.Index)).Take(ofVolcano ? 2 : 2 - picked.Count));
            return picked;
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
        ///     no fluid on the row, a distance from the volcanoes, R 30…80 with the list radius 16 past it; and the four blocks
        ///     of the springs named, each its own voxel.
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
                ("std:Sinter", blocks.Sinter), ("std:SpringFloor", blocks.SpringFloor), ("std:MatYellow", blocks.MatYellow), ("std:MatOrange", blocks.MatOrange)
            };
            foreach ((string name, ushort id) in named) Assert.AreEqual(name, _ids.Name(id));
            Assert.AreEqual(named.Length, named.Select(n => n.id).Distinct().Count(), "four own blocks");
        }

        /// <summary>
        ///     Every field's parts (DEC-838…842, AD-234…236), on the five seeds: listed right after their field, one big spring
        ///     r 5…16 first, 0…2 small ones at 0.4…0.6 of it on its level, 1…2 geyser cones 4…6 high; every part's platform (a
        ///     geyser's with its blend) inside 0.85 R and clear of the others (two springs' yellow mats apart); a live part's platform level its base's floor; a terrace on an
        ///     axis with 2…5 steps of 1…3. Fields round faults and round dormant volcanoes, small springs, geysers and terraces
        ///     on the seeds.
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
                Assert.AreEqual(ColourSprings.PartSpring, big.Variant, $"{at}: the big spring first");
                Assert.That(big.Crater, Is.InRange(ColourSprings.RadiusMin, ColourSprings.RadiusMax), at);
                Assert.LessOrEqual(math.distance(big.Centre, f.Centre), ColourSprings.CentreOffset * f.ShapeRadius + 1f, at);
                int springs = field.Parts.Count(p => p.Variant == ColourSprings.PartSpring), geysers = field.Parts.Count(p => p.Variant == ColourSprings.PartGeyser);
                Assert.LessOrEqual(springs, 1 + ColourSprings.SmallMax, at);
                Assert.That(geysers, Is.InRange(0, ColourSprings.GeysersMax), at);
                Count(tally, $"{springs - 1} small");
                Count(tally, $"{geysers} geysers");
                for (int i = 0; i < field.Parts.Length; i++){
                    Feature p = field.Parts[i];
                    string pat = $"{at}: part {i} ({(p.Variant == ColourSprings.PartSpring ? "spring" : "geyser")}) at {p.Centre}";
                    Assert.AreEqual(f.Type, p.Type, pat);
                    float keep = p.Variant == ColourSprings.PartSpring ? ColourSprings.Platform(p.Crater) : ColourSprings.Keep(p);
                    Assert.LessOrEqual(math.distance(p.Centre, f.Centre) + keep, ColourSprings.Inside * f.ShapeRadius + 1e-3f, $"{pat}: inside 0.85 R");
                    if (p.Variant == ColourSprings.PartSpring && i > 0)
                        Assert.That(p.Crater, Is.InRange(ColourSprings.SmallRadiusMin, math.max(ColourSprings.SmallRadiusMin, ColourSprings.SmallShareMax * big.Crater) + 1e-3f), pat);
                    if (p.Variant == ColourSprings.PartGeyser){
                        Assert.That(p.Top, Is.InRange(ColourSprings.GeyserHeightMin, ColourSprings.GeyserHeightMax), pat);
                        Assert.AreEqual(ColourSprings.GeyserBaseShare * p.Top, p.Crater, 1e-4f, pat);
                    }

                    for (int k = 0; k < i; k++){
                        Feature q = field.Parts[k];
                        float apart = ColourSprings.Apart(q.Variant == ColourSprings.PartSpring, q.Crater, p.Variant == ColourSprings.PartSpring, p.Crater);
                        Assert.GreaterOrEqual(math.distance(p.Centre, q.Centre), apart - 1e-3f, $"{pat}: meets part {k}");
                    }

                    if (p.ShapeRadius <= 0){
                        Count(tally, math.isnan(p.BaseY) ? "dropped: no base" : "dropped: steep");
                        continue;
                    }

                    if (!Live(p, sea)){
                        Count(tally, "under the sea");
                        continue;
                    }

                    Count(tally, p.Variant == ColourSprings.PartSpring ? i == 0 ? "big springs" : "small springs" : "geyser cones");
                    Assert.AreEqual(math.floor(p.BaseY), p.Foot, pat);
                    if (p.Variant == ColourSprings.PartSpring && i > 0) Assert.AreEqual(big.Foot, p.Foot, $"{pat}: on the big spring's level");
                    if (p.Notch <= 0f) continue;
                    Count(tally, "terraces");
                    Assert.AreEqual(ColourSprings.PartSpring, p.Variant, pat);
                    Assert.AreEqual(1f, math.abs(p.Dir.x) + math.abs(p.Dir.y), pat);
                    Assert.IsTrue(p.Dir.x == 0f || p.Dir.y == 0f, $"{pat}: a terrace on an axis");
                    Assert.That(p.Notch, Is.InRange(ColourSprings.StepsMin, ColourSprings.StepsMax), pat);
                    Assert.That(p.Depth, Is.InRange(1, ColourSprings.DropMax), pat);
                }
            }

            TestContext.WriteLine(Tally(tally));
            foreach (string kind in new[]{ "fault fields", "volcano fields", "big springs", "small springs", "geyser cones", "terraces" })
                Assert.Greater(tally.TryGetValue(kind, out int n) ? n : 0, 0, $"{kind} on the five seeds ({Tally(tally)})");
        }

        /// <summary>
        ///     The parts are one list (AD-234): round a terraced spring and a volcano field's spring, every chunk the part's reach
        ///     meets lists it with the same record (its base, its terrace) as the 32 km list, its field before it, and the
        ///     rectangle round them lists the same.
        /// </summary>
        [Test]
        public void ChunkLists_AgreeOnTheParts(){
            List<Field> fields = SomeFields().Take(1).Concat(SomeFields().Where(f => f.OfVolcano).Take(1)).ToList();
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

        /// <summary>
        ///     The pass (P6e, AD-235…239) round up to four fields, against the same chunks without it: a column no part's target
        ///     reaches keeps every voxel; a spring's or pool's column wears its block under water up to the level and nothing
        ///     above, a ring or lip its block on top, a geyser its cone and open vent; the rim is one deep over SpringFloor and
        ///     a big spring of r 7 or more at least 6 deep (DEC-834); every water voxel the pass writes has no air beside or
        ///     under it and none freezes; the counters count the work.
        /// </summary>
        [Test]
        public unsafe void Pass_WritesItsTargets_AndHoldsItsWater(){
            List<Field> fields = SomeFields();
            Assert.GreaterOrEqual(fields.Count, 2, "fields with a live spring on the five seeds");
            ColourSpringWorkCounters total = default;
            Dictionary<string, int> kinds = new();
            long water = 0, untouched = 0;
            foreach (Field field in fields){
                WorldGenConfig cfg = _configs[field.Seed], off = cfg;
                VolcanoBodyConfig blocks = cfg.VolcanoBody;
                off.VolcanoBody.Sinter = 0;
                int sea = cfg.WaterLevel;
                string at = $"seed {field.Seed} field at {field.F.Centre}, R {field.F.ShapeRadius}";
                HashSet<int2> origins = new();
                foreach (Feature p in field.Parts.Where(p => Live(p, sea)))
                    origins.UnionWith(Around(p.Centre, p.ShapeRadius + 1));
                using Block on = new(_graph, cfg, origins);
                using Block bare = new(_graph, off, origins);
                Dictionary<int2, int> deepest = new();
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in on.Chunks){
                    DensityProbeResult p = chunk.Value, q = bare.At(chunk.Key, out _);
                    total.Add(p.Counters.Springs);
                    Assert.AreEqual(0, q.Counters.Springs.Parts, $"{at}: springs without Sinter");
                    Feature[] listed = p.Features.GetSubArray(0, p.FeatureCount).ToArray()
                        .Where(x => x.Type == _geothermal && ColourSprings.IsPart(x) && Live(x, sea)).ToArray();
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = chunk.Key + new int2(x, z);
                        int c = x * N + z;
                        ColourSprings.Target best = default;
                        Feature owner = default;
                        bool any = false;
                        foreach (Feature part in listed){
                            if (!ColourSprings.TargetAt(part, column.x, column.y, cfg.Seed, sea, blocks, out ColourSprings.Target t)) continue;
                            if (any && t.Order >= best.Order) continue;
                            best = t;
                            owner = part;
                            any = true;
                        }

                        if (!any){
                            for (int y = 0; y < H; y++)
                                if (p.Voxels[c * H + y] != q.Voxels[c * H + y])
                                    Assert.Fail($"{at}: ({column.x}, {y}, {column.y}) changed from {_ids.Name(q.Voxels[c * H + y])} to {_ids.Name(p.Voxels[c * H + y])} outside every part");
                            untouched++;
                            continue;
                        }

                        Count(kinds, best.Kind.ToString());
                        string cat = $"{at}: column {column}, kind {best.Kind}";
                        if (best.Kind == ColourSprings.KindBlend) continue;
                        int top = c * H + best.Top;
                        // A geyser's vent stays open through its platform.
                        ushort topWant = best.Kind == ColourSprings.KindGeyser && best.Vent ? (ushort)0 : best.Block;
                        Assert.AreEqual(_ids.Name(topWant), _ids.Name(p.Voxels[top]), $"{cat}: the top block at y {best.Top}");
                        switch (best.Kind){
                            case ColourSprings.KindWater:
                            case ColourSprings.KindPool:
                                for (int y = best.Top + 1; y <= best.Water; y++)
                                    Assert.AreEqual(cfg.WaterVoxel, p.Voxels[c * H + y], $"{cat}: water at y {y}");
                                Assert.AreNotEqual(cfg.WaterVoxel, p.Voxels[c * H + best.Water + 1], $"{cat}: water over the level");
                                if (best.Kind == ColourSprings.KindWater){
                                    int depth = best.Water - best.Top;
                                    deepest[owner.Centre] = math.max(deepest.TryGetValue(owner.Centre, out int d) ? d : 0, depth);
                                    if (depth == 1) Assert.AreEqual(blocks.SpringFloor, best.Block, cat);
                                }

                                break;
                            case ColourSprings.KindGeyser:
                                for (int y = best.Top + 1; y <= best.Cone; y++){
                                    ushort want = best.Vent ? (ushort)0 : blocks.Sinter;
                                    Assert.AreEqual(want, p.Voxels[c * H + y], $"{cat}: the cone at y {y}");
                                }

                                break;
                        }
                    }

                    for (int i = 0; i < N * N * H; i++){
                        if (p.Voxels[i] == cfg.IceVoxel && q.Voxels[i] != cfg.IceVoxel) Assert.Fail($"{at}: ice from the pass in chunk {chunk.Key}");
                        if (p.Voxels[i] != cfg.WaterVoxel || q.Voxels[i] == cfg.WaterVoxel) continue;
                        water++;
                        int c = i / H, y = i % H;
                        int3 w = new(chunk.Key.x + c / N, y, chunk.Key.y + c % N);
                        foreach (int3 s in Sides){
                            int3 n = w + s;
                            DensityProbeResult np = on.At(n.xz, out int nc);
                            if (np == null) continue;
                            if (np.Voxels[nc * H + n.y] == 0) Assert.Fail($"{at}: the spring water at {w} touches air at {n}");
                        }
                    }
                }

                foreach (Feature p in field.Parts.Where(p => Live(p, sea) && p.Variant == ColourSprings.PartSpring && p.Crater >= 7f)){
                    Assert.IsTrue(deepest.TryGetValue(p.Centre, out int d), $"{at}: the spring at {p.Centre} wrote no water");
                    Assert.GreaterOrEqual(d, 6, $"{at}: the spring at {p.Centre} (r {p.Crater:0.0}) is {d} deep");
                }
            }

            TestContext.WriteLine($"{total}; {water} water voxels written, {untouched} columns untouched; targets {Tally(kinds)}");
            Assert.Greater(total.Parts, 0, "the chunks reach the parts");
            Assert.Greater(water, 0, "the springs hold water");
            foreach (byte kind in new[]{ ColourSprings.KindWater, ColourSprings.KindRing, ColourSprings.KindGeyser, ColourSprings.KindBlend })
                Assert.IsTrue(kinds.ContainsKey(kind.ToString()), $"targets of kind {kind} ({Tally(kinds)})");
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
                VolcanoBodyConfig blocks = cfg.VolcanoBody;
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
                        if (v == blocks.Sinter || v == blocks.SpringFloor || v == blocks.MatYellow || v == blocks.MatOrange || v == cfg.WaterVoxel) light++;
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
        ///     The colour springs report (the tuning tool and the tour's spots): per seed in the 32 km square the fault and
        ///     volcano fields, their parts by kind, the terraces and the dropped parts, and every live part's spot. Writes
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
                int sea = _configs[seed].WaterLevel;
                foreach (Field field in Fields(seed).OrderBy(f => math.lengthsq((float2)f.F.Centre))){
                    Count(tally, field.OfVolcano ? "volcano fields" : "fault fields");
                    spots.AppendLine(string.Format(inv, "{0} {1} {2} {3} R {4} base {5:0}", seed, field.F.Centre.x, field.F.Centre.y,
                        field.OfVolcano ? "volcano_field" : "fault_field", field.F.ShapeRadius, field.F.BaseY));
                    foreach (Feature p in field.Parts){
                        string kind = p.Variant == ColourSprings.PartGeyser ? "geyser" : p.Member == 1 ? "big" : "small";
                        if (!Live(p, sea)){
                            Count(tally, $"{kind} dropped");
                            continue;
                        }

                        Count(tally, kind);
                        if (p.Notch > 0f) Count(tally, "terraces");
                        spots.AppendLine(string.Format(inv, "{0} {1} {2}   {3} r {4:0.0} level {5:0}{6}", seed, p.Centre.x, p.Centre.y, kind, p.Crater, p.Foot,
                            p.Notch > 0f ? string.Format(inv, " terrace {0} steps of {1} toward ({2}, {3})", p.Notch, p.Depth, p.Dir.x, p.Dir.y) : ""));
                    }
                }

                s.AppendLine($"seed {seed}: {Tally(tally)}");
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
