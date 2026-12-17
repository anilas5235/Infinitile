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
    ///     The volcanoes' lowland relatives (§10.18 S4) on the shipped settings and five seeds: the rows (DEC-823…830,
    ///     AD-225…232), where the list puts them and away from the volcanoes, the dormant volcanoes' geothermal fields, the
    ///     chunk borders, the maar lakes held exactly, the plug's tower and body, the geothermal stamps inside their chunk and
    ///     field, no ponds and no snow in a field, the kind channel and the work counters.
    /// </summary>
    public class VolcanoRelativesTests{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Half the side of the square searched per seed (32 km).</summary>
        private const int Half = 16000;

        private static readonly string[] Rows ={ "plug", "maar", "cinder_field", "geothermal" };

        private CompiledNoiseGraph _graph;
        private FixtureVoxelIds _ids;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _lists = new();
        private int _volcano, _plug, _maar, _cinderField, _geothermal;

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
                _plug = cfg.Features.TypeIndex("plug");
                _maar = cfg.Features.TypeIndex("maar");
                _cinderField = cfg.Features.TypeIndex("cinder_field");
                _geothermal = cfg.Features.TypeIndex("geothermal");
                Assert.IsTrue(_volcano >= 0 && _plug >= 0 && _maar >= 0 && _cinderField >= 0 && _geothermal >= 0, "the shipped settings have the volcano and its relatives");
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

        /// <summary>The features of a row (not members) centred in the seed's square, with their list index.</summary>
        private (Feature f, int index)[] Of(uint seed, int type){
            return _lists[seed].Select((f, i) => (f, i)).Where(p => p.f.Type == type && !p.f.IsMember && InSquare(p.f)).ToArray();
        }

        /// <summary>The geothermal fields round the dormant volcanoes in the seed's square.</summary>
        private (Feature f, Feature parent)[] VolcanoFields(uint seed){
            Feature[] list = _lists[seed];
            return list.Where(f => f.Type == _geothermal && f.IsMember && InSquare(list[f.Parent])).Select(f => (f, list[f.Parent])).ToArray();
        }

        /// <summary>The first feature of a row on the five seeds that <paramref name="where" /> accepts.</summary>
        private (uint seed, Feature f) First(int type, Func<Feature, bool> where = null){
            foreach (uint seed in BiomeWorldReport.Seeds)
            foreach ((Feature f, int _) in Of(seed, type))
                if (where == null || where(f))
                    return (seed, f);
            Assert.Fail($"no {RowName(type)} on the five seeds");
            return default;
        }

        private string RowName(int type){
            return type == _plug ? "plug" : type == _maar ? "maar" : type == _cinderField ? "cinder field" : type == _geothermal ? "geothermal field" : "volcano";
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

        /// <summary>The column's highest non-air voxel, −1 when none (the probe's heightmap is the terrain's, before the stamps).</summary>
        private static int TopOf(DensityProbeResult p, int c){
            for (int y = H - 1; y >= 0; y--)
                if (p.Voxels[c * H + y] != 0)
                    return y;
            return -1;
        }

        private bool SnowOrIce(ushort v){
            string n = _ids.Name(v);
            return n.Contains("Snow") || n.Contains("Ice");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The rows and the list.
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     The four rows (DEC-823…827, AD-225): conditions first, the volcanic province, shaped, no fluid on the row (the
        ///     maar's lake comes from its record), a distance from the volcanoes, the shape radii of the picks, and valid.
        /// </summary>
        [Test]
        public void Rows_AreTheVolcanicLowland(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsEmpty(FeatureRules.Errors(shipped.Features).ToArray());
            (string name, FeatureShape shape, int min, int max)[] picks ={
                ("plug", FeatureShape.Plug, 24, 48), ("maar", FeatureShape.Maar, 25, 60), ("cinder_field", FeatureShape.CinderField, 120, 180),
                ("geothermal", FeatureShape.Geothermal, RelativeShapes.VolcanoFieldRadiusMin, RelativeShapes.VolcanoFieldRadiusMax)
            };
            foreach ((string name, FeatureShape shape, int min, int max) in picks){
                FeatureType row = shipped.Features.Single(f => f.Name == name);
                Assert.AreEqual(ProvinceMask.Volcanic, row.Provinces, name);
                Assert.IsTrue(row.ConditionsFirst, name);
                Assert.AreEqual(shape, row.Shape, name);
                Assert.AreEqual(LocalFluidKind.None, row.Fluid, name);
                Assert.Greater(row.AvoidVolcano, 0, name);
                Assert.AreEqual((min, max), (row.ShapeRadiusMin, row.ShapeRadiusMax), name);
                Assert.LessOrEqual(row.ListRadiusScale * row.ShapeRadiusMax + row.ListRadiusAdd, row.RadiusMax, name);
                Assert.IsTrue(row.Conditions.Any(c => c.Output == GraphOutputs.SurfaceUnfeatured), $"{name}: a height condition");
            }

            Assert.Greater(shipped.Features.Single(f => f.Name == "geothermal").NearFault, 0f, "the fault fields lie near a fault (DEC-826)");
        }

        /// <summary>
        ///     Every relative in the five 32 km squares stands on the volcanic province with its base inside its row's height
        ///     conditions, its shape radius in range, and no volcano's shape radius plus the row's distance reaching its centre
        ///     (AD-225). The records: the plug's tower R / 2.4, 30…70 high under the cap, its talus at 0.25 h; the maar's crest
        ///     2…5 over the base, its lake 2 under the base; the cinder fields' 3…6 cones; at least one of each row on the seeds.
        /// </summary>
        [Test]
        public void Relatives_SitOnTheirGround_AwayFromVolcanoes(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            StringBuilder s = new();
            int[] counts = new int[4];
            foreach (uint seed in BiomeWorldReport.Seeds){
                Feature[] list = _lists[seed];
                Feature[] volcanoes = list.Where(v => v.Type == _volcano && !v.IsMember && v.ShapeRadius > 0).ToArray();
                for (int k = 0; k < Rows.Length; k++){
                    int type = _configs[seed].Features.TypeIndex(Rows[k]);
                    FeatureType row = shipped.Features.Single(f => f.Name == Rows[k]);
                    (Feature f, int index)[] found = Of(seed, type);
                    counts[k] += found.Length;
                    if (found.Length == 0) continue;
                    float[] v = GraphEvaluator.SamplePoints(_graph, seed, found.Select(p => p.f.Centre).ToArray(), new[]{ GraphOutputs.ProvinceA, GraphOutputs.ProvinceB },
                        out _);
                    for (int i = 0; i < found.Length; i++){
                        (Feature f, int index) = found[i];
                        string at = $"seed {seed} {Rows[k]} at {f.Centre}";
                        Assert.AreEqual(Province.Volcanic, GeologyLayer.ProvinceOf(v[2 * i], v[2 * i + 1]), at);
                        FeatureCondition height = row.Conditions.First(c => c.Output == GraphOutputs.SurfaceUnfeatured);
                        Assert.That(f.BaseY, Is.InRange(height.Min, height.Max), at);
                        Assert.That(f.ShapeRadius, Is.InRange(row.ShapeRadiusMin, row.ShapeRadiusMax), at);
                        foreach (Feature vol in volcanoes){
                            float reach = vol.ShapeRadius + row.AvoidVolcano;
                            Assert.Greater(math.distancesq(f.Centre, vol.Centre), reach * reach, $"{at}: within reach of the volcano at {vol.Centre}");
                        }

                        if (type == _plug){
                            Assert.AreEqual(f.ShapeRadius / RelativeShapes.PlugTalusRatio, f.Crater, 1e-4f, at);
                            Assert.LessOrEqual(f.Top, VolcanoShapes.Cap, at);
                            if (f.Top < VolcanoShapes.Cap) Assert.That(f.Top - f.BaseY, Is.InRange(RelativeShapes.PlugHeightMin, RelativeShapes.PlugHeightMax + 1e-3f), at);
                            Assert.AreEqual(f.BaseY + RelativeShapes.PlugTalus * (f.Top - f.BaseY), f.Foot, 1e-3f, at);
                            Assert.AreEqual(0, f.Fluid, at);
                        }
                        else if (type == _maar){
                            Assert.AreEqual(RelativeShapes.MaarCraterShare * f.ShapeRadius, f.Crater, 1e-4f, at);
                            Assert.That(f.Top - f.BaseY, Is.InRange(RelativeShapes.MaarRingMin, RelativeShapes.MaarRingMax + 1e-3f), at);
                            Assert.AreEqual((byte)LocalFluidKind.Water, f.Fluid, at);
                            Assert.AreEqual((int)math.floor(f.BaseY) - RelativeShapes.MaarLakeMargin, f.Level, at);
                            Assert.Less(f.Foot, f.Level, $"{at}: the lake has a depth");
                        }
                        else if (type == _cinderField){
                            Feature[] cones = list.Where(m => m.IsMember && m.Parent == index).ToArray();
                            Assert.That(cones.Length, Is.InRange(RelativeShapes.FieldConesMin, RelativeShapes.FieldConesMax), at);
                            foreach (Feature m in cones){
                                Assert.AreEqual(f.Type, m.Type, at);
                                Assert.LessOrEqual(math.distance(m.Centre, f.Centre), RelativeShapes.FieldConeSpreadMax * f.ShapeRadius + 1f, at);
                                Assert.That(m.ShapeRadius, Is.InRange(RelativeShapes.FieldConeRadiusMin, RelativeShapes.FieldConeRadiusMax), at);
                                Assert.That(m.Top, Is.InRange(RelativeShapes.FieldConeHeightMin, RelativeShapes.FieldConeHeightMax), at);
                                Assert.LessOrEqual(math.distance(m.Centre, f.Centre) + m.ShapeRadius, f.Radius, $"{at}: the list radius covers cone {m.Member}");
                            }
                        }
                    }
                }
            }

            for (int k = 0; k < Rows.Length; k++) s.Append($"{Rows[k]} {counts[k]}, ");
            TestContext.WriteLine(s.ToString());
            for (int k = 0; k < Rows.Length; k++) Assert.Greater(counts[k], 0, $"{Rows[k]} on the five seeds");
        }

        /// <summary>
        ///     The dormant volcanoes' geothermal fields (DEC-826, AD-230): 0…2 per dormant volcano and none on the others, members
        ///     of the geothermal row in a ring of 0.8…1.2 R, radius 30…80, the list radius 16 past it; some on the five seeds.
        /// </summary>
        [Test]
        public void DormantVolcanoes_CarryTheirFields(){
            int fields = 0, dormant = 0;
            foreach (uint seed in BiomeWorldReport.Seeds){
                Feature[] list = _lists[seed];
                for (int i = 0; i < list.Length; i++){
                    Feature v = list[i];
                    if (v.Type != _volcano || v.IsMember || !InSquare(v)) continue;
                    Feature[] own = list.Where(m => m.IsMember && m.Parent == i && m.Type == _geothermal).ToArray();
                    string at = $"seed {seed} volcano at {v.Centre}, activity {v.Activity}";
                    if (v.Activity != VolcanoShapes.Dormant){
                        Assert.AreEqual(0, own.Length, at);
                        continue;
                    }

                    dormant++;
                    Assert.LessOrEqual(own.Length, RelativeShapes.VolcanoFieldsMax, at);
                    foreach (Feature m in own){
                        fields++;
                        float d = math.distance(m.Centre, v.Centre);
                        Assert.That(d, Is.InRange(RelativeShapes.VolcanoFieldRingMin * v.ShapeRadius - 1f, RelativeShapes.VolcanoFieldRingMax * v.ShapeRadius + 1f), at);
                        Assert.That(m.ShapeRadius, Is.InRange(RelativeShapes.VolcanoFieldRadiusMin, RelativeShapes.VolcanoFieldRadiusMax), at);
                        Assert.AreEqual(m.ShapeRadius + RelativeShapes.GeothermalListAdd, m.Radius, at);
                        Assert.LessOrEqual(d + m.Radius, v.Radius, $"{at}: the volcano's list radius covers its field");
                    }
                }
            }

            TestContext.WriteLine($"{dormant} dormant volcanoes, {fields} fields round them");
            Assert.Greater(fields, 0, "a geothermal field round a dormant volcano on the five seeds");
        }

        /// <summary>
        ///     The relatives are one list (AD-133): round one of each row and one volcano field the chunks list every feature of
        ///     its family, every member after its parent, and every feature a chunk lists is in the list of a rectangle round
        ///     them, which is the same searched backwards and unstaged.
        /// </summary>
        [Test]
        public void Lists_AreTheSameInChunksRectanglesAndEveryOrder(){
            List<(uint seed, Feature f)> picked = new(){ First(_plug), First(_maar), First(_cinderField), First(_geothermal) };
            (uint fieldSeed, (Feature f, Feature parent) field) = BiomeWorldReport.Seeds.SelectMany(seed => VolcanoFields(seed).Select(p => (seed, p))).First();
            picked.Add((fieldSeed, field.f));
            foreach ((uint seed, Feature f) in picked){
                WorldGenConfig cfg = _configs[seed];
                string at = $"seed {seed} {RowName(f.Type)} at {f.Centre}";
                int2 lo = f.Centre - 2000, hi = f.Centre + 2000;
                Feature[] rect = FeatureList.Find(_graph, cfg, lo, hi);
                HashSet<Feature> forward = new(rect);
                Assert.IsTrue(forward.Contains(f), at);
                Assert.IsTrue(forward.SetEquals(FeatureList.Find(_graph, cfg, lo, hi, true)), $"{at}: backwards");
                Assert.IsTrue(forward.SetEquals(FeatureList.Find(_graph, cfg, lo, hi, false, false)), $"{at}: unstaged");
                foreach (int2 n in new[]{ int2.zero, new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1), new int2(1, 1) }){
                    int2 origin = Origin(f.Centre) + n * N;
                    using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
                    Feature[] chunk = p.Features.GetSubArray(0, p.FeatureCount).ToArray();
                    Assert.IsTrue(chunk.Contains(f), $"{at}: chunk {origin} misses it");
                    for (int i = 0; i < chunk.Length; i++){
                        Assert.IsTrue(forward.Contains(chunk[i]), $"{at}: chunk {origin} lists {chunk[i].Centre}, which is not in the rectangle's list");
                        if (!chunk[i].IsMember) continue;
                        Assert.That((int)chunk[i].Parent, Is.InRange(0, i - 1), $"{at}: chunk {origin}: a member before its parent");
                    }
                }
            }
        }

        /// <summary>The features of <paramref name="all" /> that are not members, with their centre within their type's list margin of [lo, hi].</summary>
        private static HashSet<Feature> Within(IEnumerable<Feature> all, in FeatureConfig features, int2 lo, int2 hi){
            HashSet<Feature> set = new();
            foreach (Feature f in all){
                if (f.IsMember) continue;
                int m = features.Types[f.Type].ListMargin;
                if (math.all(f.Centre >= lo - m) && math.all(f.Centre <= hi + m)) set.Add(f);
            }

            return set;
        }

        /// <summary>
        ///     The volcanoes' distance rule (AD-225) does not depend on the rectangle, the search order or the chunk: round the
        ///     first volcano of three seeds, four rectangles that cut its avoid ring each list, forwards, backwards and unstaged,
        ///     the same features as a large rectangle round them, and the chunks on eight lines across the ring list what the
        ///     large rectangle gives them.
        /// </summary>
        [Test]
        public void AvoidRule_DoesNotDependOnTheRectangleOrTheSearchOrder(){
            int rects = 0, chunks = 0, ringRelatives = 0;
            foreach (uint seed in BiomeWorldReport.Seeds.Take(3)){
                Feature v = _lists[seed].FirstOrDefault(x => x.Type == _volcano && !x.IsMember && InSquare(x));
                if (v.ShapeRadius <= 0) continue;
                WorldGenConfig cfg = _configs[seed];
                int2 c = v.Centre;
                Feature[] big = FeatureList.Find(_graph, cfg, c - 4000, c + 4000);
                int ring = v.ShapeRadius + 80;
                ringRelatives += big.Count(f => !f.IsMember && f.Type != _volcano && math.distance(f.Centre, c) < ring + 400);
                (int2 lo, int2 hi)[] cuts ={
                    (c + new int2(-ring - 300, -200), c + new int2(-ring + 100, 600)), (c + new int2(ring - 50, -ring), c + new int2(ring + 700, 40)),
                    (c + new int2(-150, ring - 60), c + new int2(150, ring + 60)), (c - ring, c + ring)
                };
                foreach ((int2 lo, int2 hi) in cuts){
                    string at = $"seed {seed} volcano at {c}, rectangle {lo}…{hi}";
                    Feature[] forward = FeatureList.Find(_graph, cfg, lo, hi);
                    HashSet<Feature> set = new(forward);
                    Assert.IsTrue(set.SetEquals(FeatureList.Find(_graph, cfg, lo, hi, true)), $"{at}: backwards");
                    Assert.IsTrue(set.SetEquals(FeatureList.Find(_graph, cfg, lo, hi, false, false)), $"{at}: unstaged");
                    HashSet<Feature> own = Within(forward, cfg.Features, lo, hi), expected = Within(big, cfg.Features, lo, hi);
                    Assert.IsTrue(expected.SetEquals(own), $"{at}: missing [{string.Join("; ", expected.Except(own))}], extra [{string.Join("; ", own.Except(expected))}]");
                    rects++;
                }

                for (int k = 0; k < 8; k++){
                    float2 d = VolcanoShapes.RingDirection(2 * k);
                    foreach (int s in new[]{ ring - 64, ring, ring + 64 }){
                        int2 origin = Origin(c + (int2)math.round(d * s));
                        using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
                        HashSet<Feature> own = Within(p.Features.GetSubArray(0, p.FeatureCount).ToArray(), cfg.Features, origin, origin + (N - 1));
                        HashSet<Feature> expected = Within(big, cfg.Features, origin, origin + (N - 1));
                        Assert.IsTrue(expected.SetEquals(own),
                            $"seed {seed} chunk {origin}: missing [{string.Join("; ", expected.Except(own))}], extra [{string.Join("; ", own.Except(expected))}]");
                        chunks++;
                    }
                }
            }

            TestContext.WriteLine($"{rects} rectangles and {chunks} chunks compared; {ringRelatives} relatives within 400 blocks of an avoid ring");
            Assert.Greater(rects, 0, "a volcano on the first three seeds");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The borders, the channels and the maar lake.
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     Round one of each row and a volcano field, each chunk and its neighbours on all four sides and the diagonal agree
        ///     on every shared lattice value of the preliminary surface (bit for bit), on every feature channel of the band of
        ///     columns round the chunk (kind and field share included), and on every shared column of the local fluid map
        ///     (AD-189).
        /// </summary>
        [Test]
        public unsafe void Borders_AgreeOnTheLatticeChannelsAndLocalFluid(){
            int surface = _graph.Output(GraphOutputs.PreliminarySurface).LatticeValue;
            List<(uint seed, Feature f)> picked = new(){ First(_plug), First(_maar), First(_cinderField), First(_geothermal) };
            (uint fieldSeed, (Feature f, Feature parent) field) = BiomeWorldReport.Seeds.SelectMany(seed => VolcanoFields(seed).Select(p => (seed, p))).First();
            picked.Add((fieldSeed, field.f));
            NativeArray<short> levelA = new(LocalFluid.Columns, Allocator.Temp), levelB = new(LocalFluid.Columns, Allocator.Temp);
            NativeArray<byte> kindA = new(LocalFluid.Columns, Allocator.Temp), kindB = new(LocalFluid.Columns, Allocator.Temp);
            float* ca = stackalloc float[GraphInputs.Count], cb = stackalloc float[GraphInputs.Count];
            try{
                int lattice = 0, shared = 0, held = 0, channels = 0, inKind = 0;
                foreach ((uint seed, Feature f) in picked){
                    WorldGenConfig cfg = _configs[seed];
                    FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
                    int sea = cfg.WaterLevel;
                    // The chunk where the shape's edge (the maar's lake edge) crosses the +x axis, so the shape meets its borders.
                    float edge = f.Type == _maar ? RelativeShapes.LakeRadius(f) : f.Type == _plug ? f.Crater : .7f * f.ShapeRadius;
                    int2 oa = Origin(f.Centre + new int2((int)edge, 0));
                    using DensityProbeResult pa = DensityProbe.Run(_graph, cfg, oa, DensityChunk.PassP1);
                    foreach (int2 n in new[]{ new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1), new int2(1, 1) }){
                        int2 ob = oa + n * N;
                        using DensityProbeResult pb = DensityProbe.Run(_graph, cfg, ob, DensityChunk.PassP1);
                        for (int i = 0; i < DensityLayout.LatticeSize; i++)
                        for (int j = 0; j < DensityLayout.LatticeSize; j++){
                            int bi = i - n.x * (N / 4), bj = j - n.y * (N / 4);
                            if (bi < 0 || bj < 0 || bi >= DensityLayout.LatticeSize || bj >= DensityLayout.LatticeSize) continue;
                            float va = pa.LatticeAt(surface, i, j), vb = pb.LatticeAt(surface, bi, bj);
                            if (BitConverter.SingleToInt32Bits(va) != BitConverter.SingleToInt32Bits(vb))
                                Assert.Fail($"seed {seed} {RowName(f.Type)}: lattice ({i}, {j}) of {oa} = {va}, of {ob} = {vb}");
                            lattice++;
                        }

                        for (int x = -LocalFluid.Ring; x < N + LocalFluid.Ring; x++)
                        for (int z = -LocalFluid.Ring; z < N + LocalFluid.Ring; z++){
                            float wx = oa.x + x, wz = oa.y + z;
                            FeatureField.Fill((Feature*)pa.Features.GetUnsafeReadOnlyPtr(), pa.FeatureCount, types, wx, wz, ca);
                            FeatureField.Fill((Feature*)pb.Features.GetUnsafeReadOnlyPtr(), pb.FeatureCount, types, wx, wz, cb);
                            for (int k = 0; k < GraphInputs.Count; k++)
                                if (BitConverter.SingleToInt32Bits(ca[k]) != BitConverter.SingleToInt32Bits(cb[k]))
                                    Assert.Fail($"seed {seed} {RowName(f.Type)}: channel {GraphInputs.Names[k]} at ({wx}, {wz}): {ca[k]} from {oa}, {cb[k]} from {ob}");
                            channels++;
                            if (ca[GraphInputs.Kind] >= GraphInputs.KindPlug) inKind++;
                        }

                        DensityChunkBuffers a = Map(pa, types, oa, levelA, kindA), b = Map(pb, types, ob, levelB, kindB);
                        for (int x = -LocalFluid.Ring; x < N + LocalFluid.Ring; x++)
                        for (int z = -LocalFluid.Ring; z < N + LocalFluid.Ring; z++){
                            int bx = x - n.x * N, bz = z - n.y * N;
                            if (!LocalFluid.Covers(bx, bz)) continue;
                            int la = LocalFluid.Level(a, x, z, sea), lb = LocalFluid.Level(b, bx, bz, sea);
                            if (la != lb) Assert.Fail($"seed {seed} {RowName(f.Type)}: {oa} ({x}, {z}) / {ob} ({bx}, {bz}): level {la} / {lb}");
                            shared++;
                            if (la > sea) held++;
                        }
                    }
                }

                TestContext.WriteLine($"{lattice} shared lattice values, {channels} columns of channels ({inKind} of a relative's kind), {shared} shared map columns, {held} under a lake");
                Assert.Greater(inKind, 0, "the bands cross the relatives");
                Assert.Greater(held, 0, "the maar's lake reaches the shared columns");
            }
            finally{
                levelA.Dispose();
                levelB.Dispose();
                kindA.Dispose();
                kindB.Dispose();
            }
        }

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
        ///     The kind channel (AD-226): a relative's kind at its centre, the volcano's (1) at a volcano's crater, none far
        ///     from every feature; the field share 1 at a field's centre and 0 at its edge.
        /// </summary>
        [Test]
        public unsafe void KindChannel_NamesTheRelative(){
            float* ch = stackalloc float[GraphInputs.Count];
            foreach ((int type, float kind) in new[]{ (_plug, GraphInputs.KindPlug), (_maar, GraphInputs.KindMaar), (_cinderField, GraphInputs.KindCinderField), (_geothermal, GraphInputs.KindGeothermal) }){
                (uint seed, Feature f) = First(type);
                WorldGenConfig cfg = _configs[seed];
                FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, Origin(f.Centre), DensityChunk.PassP1);
                Feature* list = (Feature*)p.Features.GetUnsafeReadOnlyPtr();
                FeatureField.Fill(list, p.FeatureCount, types, f.Centre.x, f.Centre.y, ch);
                Assert.AreEqual(kind, ch[GraphInputs.Kind], $"seed {seed} {RowName(type)} at {f.Centre}");
                if (type == _geothermal){
                    Assert.AreEqual(1f, ch[GraphInputs.Field], 1e-6f, "the field's centre");
                    FeatureField.Fill(list, p.FeatureCount, types, f.Centre.x + f.ShapeRadius, f.Centre.y, ch);
                    Assert.AreEqual(0f, ch[GraphInputs.Field], 1e-6f, "the field's edge");
                }

                // On the lattice the kind and field stay neutral.
                FeatureField.Fill(list, p.FeatureCount, types, f.Centre.x, f.Centre.y, ch, false);
                Assert.AreEqual(GraphInputs.Neutral(GraphInputs.Kind), ch[GraphInputs.Kind], "lattice");
                Assert.AreEqual(GraphInputs.Neutral(GraphInputs.Field), ch[GraphInputs.Field], "lattice");
            }

            foreach (uint seed in BiomeWorldReport.Seeds){
                Feature v = _lists[seed].FirstOrDefault(x => x.Type == _volcano && !x.IsMember && InSquare(x));
                if (v.ShapeRadius <= 0) continue;
                WorldGenConfig cfg = _configs[seed];
                FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, Origin(v.Centre), DensityChunk.PassP1);
                FeatureField.Fill((Feature*)p.Features.GetUnsafeReadOnlyPtr(), p.FeatureCount, types, v.Centre.x, v.Centre.y, ch);
                Assert.AreEqual(GraphInputs.KindVolcano, ch[GraphInputs.Kind], $"seed {seed} volcano at {v.Centre}");
                return;
            }

            Assert.Fail("no volcano on the five seeds");
        }

        private static readonly int3[] Sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1), new(0, -1, 0) };

        /// <summary>
        ///     The maar lakes (AD-136, AD-228) on two maars: inside the lake every terrain-air voxel under the level holds water or
        ///     ice, no water touches terrain or cave air, the rim round the lake stands at least at the level, the inner wall
        ///     above the water wears tuff and the crest band none (the biome's green ring, DEC-824).
        /// </summary>
        [Test]
        public void MaarLakes_AreHeldExactlyByTheirRim(){
            List<(uint seed, Feature f)> maars = BiomeWorldReport.Seeds.SelectMany(seed => Of(seed, _maar).Select(p => (seed, p.f))).Take(2).ToList();
            Assert.Greater(maars.Count, 0, "a maar on the five seeds");
            foreach ((uint seed, Feature f) in maars){
                WorldGenConfig cfg = _configs[seed];
                string at = $"seed {seed} maar at {f.Centre}, level {f.Level}";
                float radius = RelativeShapes.LakeRadius(f);
                using Block block = new(_graph, cfg, Around(f.Centre, (int)math.ceil(f.Crater + RelativeShapes.MaarBand) + 4));
                ushort water = cfg.WaterVoxel, ice = cfg.IceVoxel, tuff = (ushort)_ids.ByName("std:Tuff");
                int filled = 0, rim = 0, wall = 0, wallTuff = 0, crest = 0, crestTuff = 0;
                Dictionary<string, int> tops = new();
                float inside2 = radius * radius, rimFar2 = (radius + 3) * (radius + 3);
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks){
                    DensityProbeResult p = chunk.Value;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = chunk.Key + new int2(x, z);
                        float d2 = math.lengthsq((float2)(column - f.Centre));
                        int c = x * N + z;
                        float r = math.sqrt(d2);
                        int top = p.Heightmap[c];
                        bool open = top >= 0 && p.Solid[c * H + top] == 1;
                        if (open && r < f.Crater - 1f && top >= f.Level + 1){
                            wall++;
                            if (p.Voxels[c * H + top] == tuff) wallTuff++;
                            Count(tops, $"wall {_ids.Name(p.Voxels[c * H + top])}");
                        }
                        else if (open && r > f.Crater + 1f && r < f.Crater + RelativeShapes.MaarBand - 1f){
                            crest++;
                            if (p.Voxels[c * H + top] == tuff) crestTuff++;
                            Count(tops, $"crest {_ids.Name(p.Voxels[c * H + top])}");
                        }

                        if (d2 >= inside2){
                            if (d2 < rimFar2){
                                rim++;
                                Assert.GreaterOrEqual(p.Heightmap[c], f.Level, $"{at}: the rim at {column} is lower than the lake");
                            }

                            continue;
                        }

                        for (int y = 0; y < f.Level; y++){
                            int i = c * H + y;
                            if (p.Solid[i] != 0) continue;
                            ushort v = p.Voxels[i];
                            if (v != water && v != ice) Assert.Fail($"{at}: ({column.x}, {y}, {column.y}) holds {_ids.Name(v)} under the level, top {p.Heightmap[c]}");
                            filled++;
                            foreach (int3 s in Sides){
                                int3 q = new int3(column.x, y, column.y) + s;
                                DensityProbeResult n = block.At(q.xz, out int qc);
                                if (n == null || q.y < 0) continue;
                                int qi = qc * H + q.y;
                                if (n.Solid[qi] == 2 || (n.Solid[qi] == 0 && n.Voxels[qi] == 0))
                                    Assert.Fail($"{at}: the water at ({column.x}, {y}, {column.y}) touches air at {q}");
                            }
                        }

                        int lvl = c * H + f.Level;
                        if (p.Solid[lvl] == 0 && p.Voxels[lvl] == water) Assert.Fail($"{at}: water above the level at {column}");
                    }
                }

                TestContext.WriteLine($"{at}: {filled} water voxels, {rim} rim columns, wall {wall} ({wallTuff} tuff), crest {crest} ({crestTuff} tuff): {Tally(tops)}");
                Assert.Greater(filled, 0, $"{at}: the lake holds water");
                Assert.Greater(rim, 0, $"{at}: the rim was probed");
                Assert.Greater(wall, 0, $"{at}: the inner wall was probed");
                Assert.Greater(wallTuff, wall / 2, $"{at}: tuff on the inner wall ({Tally(tops)})");
                Assert.Greater(crest, 0, $"{at}: the crest band was probed");
                Assert.LessOrEqual(crestTuff, crest / 10, $"{at}: the crest band stays green ({Tally(tops)})");
            }
        }

        /// <summary>
        ///     The plugs (DEC-823, AD-227) on two plugs: the tower's columns stand within a few blocks of the top and wear basalt
        ///     (a cave entrance may open in the top: those columns are counted apart and must stay the minority), and the body from 20 under the base to the top holds no foreign rock and, under the top, no soil or sand.
        /// </summary>
        [Test]
        public void Plugs_StandAsBasaltTowers(){
            List<(uint seed, Feature f)> plugs = BiomeWorldReport.Seeds.SelectMany(seed => Of(seed, _plug).Select(p => (seed, p.f))).Take(2).ToList();
            Assert.Greater(plugs.Count, 0, "a plug on the five seeds");
            foreach ((uint seed, Feature f) in plugs){
                WorldGenConfig cfg = _configs[seed];
                ushort basalt = (ushort)_ids.ByName("std:Basalt");
                string at = $"seed {seed} plug at {f.Centre}, R {f.ShapeRadius}, tower {f.Crater:0.0}, base {f.BaseY:0}, top {f.Top:0}";
                float reach = f.Crater + RelativeShapes.PlugWall;
                using Block block = new(_graph, cfg, Around(f.Centre, (int)math.ceil(reach) + 1));
                int tower = 0, basaltTops = 0, carved = 0, body = 0;
                Dictionary<string, int> towerTops = new();
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks){
                    DensityProbeResult p = chunk.Value;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = chunk.Key + new int2(x, z);
                        float r = math.length((float2)(column - f.Centre));
                        int c = x * N + z, top = p.Heightmap[c];
                        if (r > reach || top < 0) continue;
                        if (r <= f.Crater - 4f && p.Solid[c * H + top] >= 2) carved++;
                        else if (r <= f.Crater - 4f){
                            tower++;
                            Assert.That(top, Is.InRange((int)(f.Top - RelativeShapes.PlugDome) - 4, (int)f.Top + 3), $"{at}: the tower at {column}");
                            if (p.Voxels[c * H + top] == basalt) basaltTops++;
                            Count(towerTops, _ids.Name(p.Voxels[c * H + top]));
                        }

                        int start = math.max(1, (int)math.floor(f.BaseY) - VolcanoBody.PlugRoot);
                        for (int y = start; y <= math.min(top, (int)math.ceil(f.Top) + 1); y++){
                            int i = c * H + y;
                            if (p.Solid[i] != 1) continue;
                            ushort v = p.Voxels[i];
                            body++;
                            if (v < cfg.VolcanoBody.Foreign.Length && cfg.VolcanoBody.Foreign[v] != 0 && cfg.VolcanoBody.Deep[v] != v)
                                Assert.Fail($"{at}: {_ids.Name(v)} in the body at ({column.x}, {y}, {column.y}), top {top}");
                            byte ground = cfg.PlantGroundOf(v);
                            if (y < top && (ground == (byte)Engine.Scripts.VoxelConfig.Data.Voxel.VoxelPlantGround.Soil
                                            || ground == (byte)Engine.Scripts.VoxelConfig.Data.Voxel.VoxelPlantGround.Sand))
                                Assert.Fail($"{at}: {_ids.Name(v)} under the top in the body at ({column.x}, {y}, {column.y}), top {top}");
                        }
                    }
                }

                TestContext.WriteLine($"{at}: {tower} tower columns ({basaltTops} basalt tops: {Tally(towerTops)}), {carved} carved by a cave entrance, {body} body voxels");
                Assert.Greater(tower, 0, $"{at}: the tower was probed");
                Assert.Less(carved, tower, $"{at}: cave entrances in the top");
                Assert.GreaterOrEqual(basaltTops, tower * 9 / 10, $"{at}: basalt on the tower ({Tally(towerTops)})");
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The geothermal fields: stamps, ponds, snow and the counters.
        // ---------------------------------------------------------------------------------------------------------------

        private static void Count(Dictionary<string, int> tally, string key){
            tally[key] = tally.TryGetValue(key, out int n) ? n + 1 : 1;
        }

        private static string Tally(Dictionary<string, int> tally){
            return string.Join(", ", tally.OrderByDescending(e => e.Value).Select(e => $"{e.Key} {e.Value}"));
        }

        /// <summary>Up to two fault fields and two volcano fields on the five seeds.</summary>
        private List<(uint seed, Feature f)> SomeFields(){
            List<(uint, Feature)> fields = BiomeWorldReport.Seeds.SelectMany(seed => Of(seed, _geothermal).Select(p => (seed, p.f))).Take(2).ToList();
            fields.AddRange(BiomeWorldReport.Seeds.SelectMany(seed => VolcanoFields(seed).Select(p => (seed, p.f))).Take(2));
            return fields;
        }

        /// <summary>The largest reach of a stamp past its centre (a pool's half axis and rim, a terrace run's lips).</summary>
        private const int StampReach = GeothermalStamps.TerraceSpacing * (GeothermalStamps.TerraceStepsMax - 1) + 3;

        /// <summary>
        ///     The stamps (AD-137, AD-231) on two fault fields and two volcano fields, with the stamps on and off: every changed
        ///     voxel lies near a field of the chunk's list, the stamps' water stands on and beside non-air voxels (no water hangs
        ///     over air or leaks into it), no stamp water freezes, the counters count fields, attempts and stamps of every kind on
        ///     the probed chunks.
        /// </summary>
        [Test]
        public void Stamps_StayInTheirFields_AndHoldTheirWater(){
            List<(uint seed, Feature f)> fields = SomeFields();
            Assert.GreaterOrEqual(fields.Count, 2, "geothermal fields on the five seeds");
            GeothermalWorkCounters total = default;
            long changed = 0, water = 0;
            foreach ((uint seed, Feature f) in fields){
                WorldGenConfig cfg = _configs[seed], off = cfg;
                Assert.AreNotEqual(0, cfg.VolcanoBody.Travertine, "the shipped settings name Travertine");
                off.VolcanoBody.Travertine = 0;
                string at = $"seed {seed} field at {f.Centre}, R {f.ShapeRadius}";
                List<int2> origins = Around(f.Centre, f.ShapeRadius).ToList();
                using Block on = new(_graph, cfg, origins);
                using Block bare = new(_graph, off, origins);
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in on.Chunks){
                    DensityProbeResult p = chunk.Value, q = bare.At(chunk.Key, out _);
                    total.Add(p.Counters.Stamps);
                    Assert.AreEqual(0, q.Counters.Stamps.Attempts, $"{at}: stamps with Travertine off");
                    Feature[] listed = p.Features.GetSubArray(0, p.FeatureCount).ToArray().Where(x => x.Type == _geothermal && x.ShapeRadius > 0).ToArray();
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = chunk.Key + new int2(x, z);
                        int c = x * N + z;
                        bool near = listed.Any(g => math.distancesq(g.Centre, column) < (g.ShapeRadius + StampReach) * (g.ShapeRadius + StampReach));
                        for (int y = 0; y < H; y++){
                            int i = c * H + y;
                            if (p.Voxels[i] == q.Voxels[i]) continue;
                            changed++;
                            if (!near) Assert.Fail($"{at}: ({column.x}, {y}, {column.y}) changed from {_ids.Name(q.Voxels[i])} to {_ids.Name(p.Voxels[i])} away from every field");
                            if (p.Voxels[i] == cfg.IceVoxel) Assert.Fail($"{at}: stamp ice at ({column.x}, {y}, {column.y})");
                            if (p.Voxels[i] != cfg.WaterVoxel) continue;
                            water++;
                            foreach (int3 s in Sides){
                                int3 w = new int3(column.x, y, column.y) + s;
                                DensityProbeResult n = on.At(w.xz, out int wc);
                                if (n == null) continue;
                                if (n.Voxels[wc * H + w.y] == 0) Assert.Fail($"{at}: the stamp water at ({column.x}, {y}, {column.y}) leaks into the air at {w}");
                            }
                        }
                    }
                }
            }

            TestContext.WriteLine($"{total}; {changed} voxels changed, {water} stamp water voxels");
            Assert.Greater(total.Fields, 0, "the chunks reach the fields");
            Assert.GreaterOrEqual(total.Attempts, total.Pools + total.Terraces + total.Geysers + total.Crusts);
            Assert.Greater(total.Pools + total.Terraces + total.Geysers + total.Crusts, 0, "stamps in the fields");
            Assert.Greater(changed, 0, "the stamps change voxels");
        }

        /// <summary>
        ///     No pond in a geothermal field (the ponds stay off every feature shape): with ponds forced into every chunk and
        ///     biome, the columns inside the fields are the same as without them, while chunks well away from them change.
        /// </summary>
        [Test]
        public void Ponds_StayOutOfTheFields(){
            List<(uint seed, Feature f)> fields = SomeFields().Take(2).ToList();
            int same = 0, changedAway = 0;
            foreach ((uint seed, Feature f) in fields){
                WorldGenConfig without = _configs[seed], with = without;
                without.Strata.Ponds.Chance = 0f;
                BiomeMask all = new(){ W0 = ulong.MaxValue, W1 = ulong.MaxValue, W2 = ulong.MaxValue, W3 = ulong.MaxValue };
                with.Strata.Ponds.Chance = 1f;
                with.Strata.Ponds.Biomes = all;
                with.Strata.Ponds.Dry = default;
                NativeArray<ushort> floors = new(256, Allocator.Persistent);
                try{
                    for (int i = 0; i < floors.Length; i++) floors[i] = with.VolcanoBody.Travertine;
                    with.Strata.PondFloors = floors;
                    foreach (int2 origin in Around(f.Centre, f.ShapeRadius)){
                        using DensityProbeResult a = DensityProbe.Run(_graph, without, origin);
                        using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            if (math.distancesq(f.Centre, origin + new int2(x, z)) >= (float)f.ShapeRadius * f.ShapeRadius) continue;
                            int c = x * N + z;
                            for (int y = 0; y < H; y++)
                                if (a.Voxels[c * H + y] != b.Voxels[c * H + y])
                                    Assert.Fail($"seed {seed} field at {f.Centre}: a pond at ({origin.x + x}, {y}, {origin.y + z})");
                            same++;
                        }
                    }

                    foreach (int k in Enumerable.Range(0, 4)){
                        int2 origin = Origin(f.Centre + (int2)math.round(VolcanoShapes.RingDirection(4 * k) * (f.ShapeRadius + 400f)));
                        using DensityProbeResult a = DensityProbe.Run(_graph, without, origin);
                        using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                        if (!a.Voxels.SequenceEqual(b.Voxels)) changedAway++;
                    }
                }
                finally{
                    floors.Dispose();
                }
            }

            TestContext.WriteLine($"{same} field columns unchanged, {changedAway} chunks away from the fields changed");
            Assert.Greater(same, 0);
            Assert.Greater(changedAway, 0, "the forced ponds land somewhere away from the fields");
        }

        /// <summary>
        ///     The inner field is open and free of snow and ice (DEC-830): no column with a field share of at least 0.5 wears
        ///     snow, a snow layer or ice on top, on every field the other tests probe and the coldest field of the five seeds; a
        ///     good share of it wears the Sinter ground (DEC-828, DEC-829).
        /// </summary>
        [Test]
        public unsafe void InnerFields_AreSnowFree(){
            List<(uint seed, Feature f)> fields = SomeFields();
            int inner = 0, sinter = 0;
            foreach ((uint seed, Feature f) in fields){
                WorldGenConfig cfg = _configs[seed];
                FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
                float* ch = stackalloc float[GraphInputs.Count];
                ushort sinterId = cfg.VolcanoBody.Sinter;
                Assert.AreNotEqual(cfg.VolcanoBody.Travertine, sinterId, "the shipped settings name their own Sinter (DEC-829)");
                foreach (int2 origin in Around(f.Centre, f.ShapeRadius / 2)){
                    using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin);
                    Feature* list = (Feature*)p.Features.GetUnsafeReadOnlyPtr();
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = origin + new int2(x, z);
                        FeatureField.Fill(list, p.FeatureCount, types, column.x, column.y, ch);
                        if (ch[GraphInputs.Field] < RelativeShapes.FieldBare) continue;
                        int c = x * N + z, top = TopOf(p, c);
                        if (top < 0) continue;
                        inner++;
                        ushort v = p.Voxels[c * H + top];
                        if (v == sinterId) sinter++;
                        if (SnowOrIce(v)) Assert.Fail($"seed {seed} field at {f.Centre}: {_ids.Name(v)} on top at {column}, field share {ch[GraphInputs.Field]:0.00}");
                    }
                }
            }

            TestContext.WriteLine($"{inner} inner field columns, {sinter} with Sinter on top");
            Assert.Greater(inner, 0, "the inner fields were probed");
            Assert.Greater(sinter, inner / 4, "the inner fields wear their light ground");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The report.
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>The sample step of the province grid of the report.</summary>
        private const int Grid = 256;

        /// <summary>
        ///     The relatives report (§10.18 S4, the tuning tool): per seed in the 32 km square the count and rate of each row per
        ///     100 km² of the volcanic province and of its lowland (the plugs', maars' and cinder fields' height conditions),
        ///     the volcano fields and their share of all fields, the nearest of each row from the origin, and the spots for the
        ///     tour. Writes Temp/relatives-spots.txt.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void RelativesReport_FiveSeeds(){
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder s = new(), spots = new();
            s.AppendLine("Volcano relatives report (32 km square per seed; rates per 100 km² of the volcanic province / of its lowland)");
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            FeatureType plugRow = shipped.Features.Single(f => f.Name == "plug");
            float lowMin = plugRow.Conditions.First(c => c.Output == GraphOutputs.SurfaceUnfeatured).Min, lowMax = plugRow.Conditions.First(c => c.Output == GraphOutputs.SurfaceUnfeatured).Max;
            FeatureCondition cont = plugRow.Conditions.FirstOrDefault(c => c.Output == GraphOutputs.ContinentalnessUnlifted);
            foreach (uint seed in BiomeWorldReport.Seeds){
                List<int2> points = new();
                for (int x = -Half; x < Half; x += Grid)
                for (int z = -Half; z < Half; z += Grid)
                    points.Add(new int2(x + Grid / 2, z + Grid / 2));
                string[] outputs = cont != null
                    ? new[]{ GraphOutputs.ProvinceA, GraphOutputs.ProvinceB, GraphOutputs.SurfaceUnfeatured, GraphOutputs.ContinentalnessUnlifted }
                    : new[]{ GraphOutputs.ProvinceA, GraphOutputs.ProvinceB, GraphOutputs.SurfaceUnfeatured };
                float[] v = GraphEvaluator.SamplePoints(_graph, seed, points.ToArray(), outputs, out _);
                int volcanic = 0, lowland = 0, o = outputs.Length;
                for (int i = 0; i < points.Count; i++){
                    if (GeologyLayer.ProvinceOf(v[o * i], v[o * i + 1]) != Province.Volcanic) continue;
                    volcanic++;
                    float h = v[o * i + 2];
                    if (h >= lowMin && h <= lowMax && (cont == null || (v[o * i + 3] >= cont.Min && v[o * i + 3] <= cont.Max))) lowland++;
                }

                double cell = Grid / 1000.0 * (Grid / 1000.0) / 100.0, provinceArea = volcanic * cell, lowArea = lowland * cell;
                s.AppendLine(string.Format(inv, "seed {0}: volcanic province {1:0.0} × 100 km², its lowland {2:0.00} × 100 km²", seed, provinceArea, lowArea));
                foreach (string name in Rows){
                    int type = _configs[seed].Features.TypeIndex(name);
                    (Feature f, int index)[] found = Of(seed, type);
                    string nearest = FeatureList.FindNearest(_graph, _configs[seed], type, int2.zero, 20000, out Feature n)
                        ? string.Format(inv, "{0:0} blocks ({1})", math.length((float2)n.Centre), n.Centre)
                        : "none within 20 km";
                    s.AppendLine(string.Format(inv, "  {0}: {1} = {2:0.00} per 100 km² of province, {3:0.00} of lowland; nearest {4}", name, found.Length,
                        provinceArea > 0 ? found.Length / provinceArea : 0, lowArea > 0 ? found.Length / lowArea : 0, nearest));
                    foreach ((Feature f, int _) in found.OrderBy(p => math.lengthsq((float2)p.f.Centre)))
                        spots.AppendLine(string.Format(inv, "{0} {1} {2} {3} R {4} base {5:0} top {6:0}", seed, f.Centre.x, f.Centre.y, name, f.ShapeRadius, f.BaseY,
                            f.Type == _plug || f.Type == _maar ? f.Top : f.BaseY));
                }

                (Feature f, Feature parent)[] vf = VolcanoFields(seed);
                int faultFields = Of(seed, _geothermal).Length;
                s.AppendLine(string.Format(inv, "  volcano fields {0} ({1:0} % of all fields)", vf.Length, vf.Length + faultFields > 0 ? 100.0 * vf.Length / (vf.Length + faultFields) : 0));
                foreach ((Feature f, Feature parent) in vf)
                    spots.AppendLine(string.Format(inv, "{0} {1} {2} geothermal_volcano R {3} volcano {4}", seed, f.Centre.x, f.Centre.y, f.ShapeRadius, parent.Centre));
            }

            s.AppendLine();
            s.AppendLine("Spots (seed x z kind):");
            s.Append(spots);
            TestContext.WriteLine(s.ToString());
            Directory.CreateDirectory("Temp");
            File.WriteAllText("Temp/relatives-spots.txt", s.ToString());
        }
    }
}
