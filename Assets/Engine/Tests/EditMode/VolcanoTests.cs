using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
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
    ///     The land volcano (§10.18) on the shipped settings and five seeds: where the list puts it and its height budget
    ///     (DEC-545), the locate range (DEC-315), the rate (DEC-735), the cone's cap and crater, the crater and lava
    ///     lakes held exactly by their rim (AD-136), no ponds or petrified logs on it, and the chunk borders.
    /// </summary>
    public class VolcanoTests{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Half the side of the square searched per seed (32 km).</summary>
        private const int Half = 16000;

        /// <summary>DEC-735: about 0.55 per 100 km²; the test takes DEC-545's 0.4…0.9 with room for five 32 km squares.</summary>
        private const double RateMin = .3, RateMax = .9;

        private const int PeakCap = 383;

        private CompiledNoiseGraph _graph;
        private FixtureVoxelIds _ids;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _lists = new();
        private int _type;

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
                _type = cfg.Features.TypeIndex("volcano");
                Assert.GreaterOrEqual(_type, 0, "the shipped settings have a volcano row");
                _lists[seed] = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1));
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        /// <summary>The volcanoes (not their cinder cones) centred in the seed's square, with their list index.</summary>
        private (Feature f, int index)[] Volcanoes(uint seed){
            Feature[] list = _lists[seed];
            return list.Select((f, i) => (f, i)).Where(p => p.f.Type == _type && !p.f.IsMember && math.all(p.f.Centre >= -Half) && math.all(p.f.Centre < Half))
                .ToArray();
        }

        private static LocalFluidKind ExpectedFluid(in Feature f){
            if (f.Activity == VolcanoShapes.Dormant) return LocalFluidKind.Water;
            return f.Activity == VolcanoShapes.Active ? LocalFluidKind.Lava : LocalFluidKind.None;
        }

        private static string Name(in Feature f){
            string activity = f.Activity switch{ VolcanoShapes.Active => "active", VolcanoShapes.Dormant => "dormant", _ => "extinct" };
            return $"{activity} at {f.Centre}";
        }

        /// <summary>One volcano per activity that the five seeds have, first seed first.</summary>
        private List<(uint seed, Feature f)> OnePerKind(){
            List<(uint, Feature)> picked = new();
            HashSet<int> kinds = new();
            foreach (uint seed in BiomeWorldReport.Seeds)
            foreach ((Feature f, int _) in Volcanoes(seed))
                if (kinds.Add(f.Activity))
                    picked.Add((seed, f));
            return picked;
        }

        /// <summary>
        ///     Every volcano stands on volcanic ground (AD-73) with BaseY ≤ 240, a rise of at least 60 (DEC-567) and a top of at most
        ///     320 (DEC-545); every one is a stratovolcano with its shape radius in 220…450 (DEC-561, DEC-567), its foot under its
        ///     base, its fluid the one its activity gives (lava only on active volcanoes, water on dormant ones) at a level
        ///     under its lowest crest; it carries 3…8 cinder cones in a ring 1…1.6 R; the rate lies within DEC-735's bounds.
        /// </summary>
        [Test]
        public void Volcanoes_SitOnVolcanicGround_WithinTheHeightBudget(){
            int total = 0;
            StringBuilder rates = new();
            double area = 2.0 * Half / 1000 * (2.0 * Half / 1000) / 100;
            foreach (uint seed in BiomeWorldReport.Seeds){
                Feature[] list = _lists[seed];
                (Feature f, int index)[] volcanoes = Volcanoes(seed);
                Assert.Greater(volcanoes.Length, 0, $"seed {seed}: no volcano in the 32 km square");
                float[] v = GraphEvaluator.SamplePoints(_graph, seed, volcanoes.Select(p => p.f.Centre).ToArray(), new[]{ GraphOutputs.ProvinceA, GraphOutputs.ProvinceB },
                    out _);
                for (int k = 0; k < volcanoes.Length; k++){
                    (Feature f, int index) = volcanoes[k];
                    string at = $"seed {seed} {Name(f)}";
                    Assert.AreEqual(Province.Volcanic, GeologyLayer.ProvinceOf(v[2 * k], v[2 * k + 1]), at);
                    Assert.LessOrEqual(f.BaseY, 240f, at);
                    Assert.GreaterOrEqual(f.Top - f.BaseY, VolcanoShapes.MinRise, at);
                    Assert.LessOrEqual(f.Top, VolcanoShapes.Cap, at);
                    Assert.LessOrEqual(f.Foot, f.BaseY - VolcanoShapes.FootMargin, at);
                    Assert.AreEqual(VolcanoShapes.Strato, f.Variant, at);
                    Assert.That(f.ShapeRadius, Is.InRange(VolcanoShapes.StratoRadiusMin, VolcanoShapes.StratoRadiusMax), at);
                    Assert.GreaterOrEqual(f.Radius, f.ShapeRadius, at);
                    Assert.Greater(f.Crater, 0f, at);
                    Assert.Greater(f.Depth, 0f, at);
                    Assert.AreEqual((byte)ExpectedFluid(f), f.Fluid, at);
                    if (f.Fluid != 0){
                        float crest = VolcanoShapes.SmoothMin(f.Top - f.Notch, VolcanoShapes.SoftCap, VolcanoShapes.SoftCapK);
                        Assert.LessOrEqual(f.Level, crest - VolcanoShapes.WaterMargin, at);
                        Assert.Greater(f.Level, f.Top - f.Depth, $"{at}: the lake has a depth");
                    }

                    int members = 0;
                    for (int i = 0; i < list.Length; i++){
                        // A dormant volcano's geothermal fields are members of their own row (VolcanoRelativesTests).
                        if (list[i].Parent != index || list[i].Type != f.Type) continue;
                        Feature m = list[i];
                        members++;
                        Assert.IsTrue(m.IsMember, at);
                        Assert.AreEqual(f.Type, m.Type, at);
                        float d = math.distance(m.Centre, f.Centre);
                        Assert.That(d, Is.InRange(VolcanoShapes.CinderRingMin * f.ShapeRadius - 1f, VolcanoShapes.CinderRingMax * f.ShapeRadius + 1f), $"{at}: cinder cone {m.Member}");
                        Assert.That(m.Top, Is.InRange(VolcanoShapes.CinderHeightMin, VolcanoShapes.CinderHeightMax), $"{at}: cinder cone {m.Member}");
                    }

                    Assert.That(members, Is.InRange(VolcanoShapes.CinderMin, VolcanoShapes.CinderMax), at);
                }

                total += volcanoes.Length;
                rates.Append(FormattableString.Invariant($"seed {seed}: {volcanoes.Length / area:0.00} per 100 km², "));
            }

            double pooled = total / (area * BiomeWorldReport.Seeds.Length);
            TestContext.WriteLine(rates + FormattableString.Invariant($"pooled {pooled:0.00}"));
            Assert.That(pooled, Is.InRange(RateMin, RateMax), rates.ToString());
        }

        /// <summary>
        ///     The list's own volcano row binds Mountain and the cloud forest (AD-206) on the volcanic province, with the
        ///     surface condition of DEC-545 and a shape radius that fits its list radius.
        /// </summary>
        [Test]
        public void VolcanoRow_IsVolcanicMountainGround(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            FeatureType row = shipped.Features.Single(f => f.Name == "volcano");
            Assert.AreEqual(ProvinceMask.Volcanic, row.Provinces);
            CollectionAssert.AreEquivalent(new[]{ "Mountain", "CloudForest" }, row.Biomes.Select(b => b.name));
            Assert.AreEqual(1, row.Conditions.Count);
            Assert.AreEqual(GraphOutputs.SurfaceUnfeatured, row.Conditions[0].Output);
            Assert.AreEqual(240f, row.Conditions[0].Max);
            Assert.AreEqual(FeatureShape.Volcano, row.Shape);
            Assert.LessOrEqual(row.ListRadiusScale * VolcanoShapes.StratoRadiusMax + row.ListRadiusAdd, row.RadiusMax);
        }

        /// <summary>`locate volcano` finds one within 20 km of the origin on each of the five seeds (DEC-315).</summary>
        [Test]
        public void Locate_FindsAVolcanoWithin20Km_OnFiveSeeds(){
            foreach (uint seed in BiomeWorldReport.Seeds){
                Assert.IsTrue(FeatureList.FindNearest(_graph, _configs[seed], _type, int2.zero, 20000, out Feature f), $"seed {seed}");
                Assert.IsFalse(f.IsMember, $"seed {seed}: a cinder cone, not the volcano");
                TestContext.WriteLine($"seed {seed}: {Name(f)}, {math.length((float2)f.Centre):0} blocks from the origin");
            }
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

        private static int2 Origin(int2 column){
            return (int2)math.floor((float2)column / N) * N;
        }

        /// <summary>The chunks a row of columns along x crosses, from <paramref name="from" /> to <paramref name="to" />, with the rows beside it.</summary>
        private static IEnumerable<int2> Strip(int2 centre, int from, int to, int beside = 0){
            for (int x = from; x <= to + N; x += N)
            for (int s = -beside; s <= beside; s++)
                yield return Origin(centre + new int2(math.min(x, to), s * N));
        }

        /// <summary>The chunks round a line from <paramref name="centre" /> along <paramref name="dir" />, <paramref name="from" /> to <paramref name="to" /> blocks out, with their eight neighbours (the notch, the rim's lowest side).</summary>
        private static IEnumerable<int2> Along(int2 centre, float2 dir, int from, int to){
            for (int d = from; d <= to + N / 2; d += N / 2){
                int2 o = Origin(centre + (int2)math.round(dir * math.min(d, to)));
                for (int k = 0; k < 9; k++) yield return o + new int2(k / 3 - 1, k % 3 - 1) * N;
            }
        }

        /// <summary>The chunks round every arm of the lava flow of <paramref name="f" />, with their neighbours, from <paramref name="from" /> blocks off the centre to <paramref name="to" /> down the flow.</summary>
        private static IEnumerable<int2> Down(Feature f, float from, float to){
            float rin = f.Crater + VolcanoShapes.Band;
            for (int arm = 0; arm < VolcanoShapes.FlowArms(f); arm++)
            for (float r = from; r <= rin + to + 8f; r += 8f){
                int2 o = Origin(f.Centre + (int2)math.round(f.Dir * r + Perp(f.Dir) * VolcanoShapes.FlowCentre(f, arm, r - rin, out _)));
                for (int k = 0; k < 9; k++) yield return o + new int2(k / 3 - 1, k % 3 - 1) * N;
            }
        }

        /// <summary>
        ///     The list of a volcano row is one list (AD-133): the chunks round a volcano list it with all its cinder cones,
        ///     every member after its parent in the chunk's own list, and every feature a chunk lists is in the list of a
        ///     rectangle round them; the rectangle's list is the same searched backwards and unstaged.
        /// </summary>
        [Test]
        public void VolcanoList_IsTheSameInChunksRectanglesAndEveryOrder(){
            uint seed = BiomeWorldReport.Seeds[0];
            WorldGenConfig cfg = _configs[seed];
            (Feature f, int index) = Volcanoes(seed).First();
            int2 lo = f.Centre - 3000, hi = f.Centre + 3000;
            Feature[] rect = FeatureList.Find(_graph, cfg, lo, hi);
            HashSet<Feature> forward = new(rect);
            Assert.IsTrue(forward.SetEquals(FeatureList.Find(_graph, cfg, lo, hi, true)), "backwards");
            Assert.IsTrue(forward.SetEquals(FeatureList.Find(_graph, cfg, lo, hi, false, false)), "unstaged");
            Feature[] family = _lists[seed].Where(m => m.Type == _type && (m.Centre.Equals(f.Centre) || (m.IsMember && _lists[seed][m.Parent].Centre.Equals(f.Centre))))
                .ToArray();
            Assert.Greater(family.Length, VolcanoShapes.CinderMin, "the volcano and its cinder cones");
            foreach (int2 n in new[]{ int2.zero, new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1), new int2(1, 1) }){
                int2 origin = Origin(f.Centre) + n * N;
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, origin, DensityChunk.PassP1);
                Feature[] chunk = p.Features.GetSubArray(0, p.FeatureCount).ToArray();
                HashSet<Feature> listed = new(chunk);
                foreach (Feature m in family) Assert.IsTrue(listed.Contains(m), $"chunk {origin} misses {m.Centre} (member {m.Member})");
                for (int i = 0; i < chunk.Length; i++){
                    Assert.IsTrue(forward.Contains(chunk[i]), $"chunk {origin}: {chunk[i].Centre} is not in the rectangle's list");
                    if (!chunk[i].IsMember) continue;
                    Assert.That((int)chunk[i].Parent, Is.InRange(0, i - 1), $"chunk {origin}: a member before its parent");
                    Feature parent = chunk[chunk[i].Parent];
                    if (parent.IsMember){
                        // A volcano's geothermal field lists its parts after it (AD-234): the only members of a member.
                        Assert.IsTrue(ColourSprings.IsPart(chunk[i]) && cfg.Features.Types[parent.Type].Shape == (byte)FeatureShape.Geothermal,
                            $"chunk {origin}: {chunk[i].Centre} is the member of a member but no field's part");
                        continue;
                    }

                    if (chunk[i].Type != parent.Type)
                        Assert.AreEqual((byte)FeatureShape.Geothermal, cfg.Features.Types[chunk[i].Type].Shape, $"chunk {origin}: a member of another row that is no geothermal field");
                    Assert.That(math.distance(chunk[i].Centre, parent.Centre), Is.LessThanOrEqualTo(VolcanoShapes.CinderRingMax * parent.ShapeRadius + 1f));
                }
            }
        }

        /// <summary>
        ///     On one volcano of each kind: the built crater floor lies at least the crater depth − 2 under the rim's crest
        ///     (a cut through the centre along x), the crest stays under the soft cap 330, and no column of the probed
        ///     chunks rises over the peak cap 383 (DEC-314, DEC-543).
        /// </summary>
        [Test]
        public void Cone_HasItsCrater_UnderTheCaps(){
            List<(uint seed, Feature f)> kinds = OnePerKind();
            Assert.GreaterOrEqual(kinds.Count, 3, "at least three kinds of volcano on the five seeds");
            foreach ((uint seed, Feature f) in kinds){
                string at = $"seed {seed} {Name(f)}";
                int reach = (int)math.ceil(f.Crater + VolcanoShapes.Band) + 8;
                using Block block = new(_graph, _configs[seed], Strip(f.Centre, -reach, reach));
                int floor = int.MaxValue, crest = int.MinValue, highest = int.MinValue;
                for (int x = -reach; x <= reach; x++){
                    DensityProbeResult p = block.At(f.Centre + new int2(x, 0), out int c);
                    int top = p.Heightmap[c];
                    float r = math.abs(x);
                    if (r <= .5f * f.Crater) floor = math.min(floor, top);
                    if (r >= f.Crater && r <= f.Crater + VolcanoShapes.Band){
                        crest = math.max(crest, top);
                        Assert.LessOrEqual(top, (int)VolcanoShapes.SoftCap, $"{at}: the rim at x {x}");
                    }
                }

                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks)
                    highest = math.max(highest, chunk.Value.Heightmap.Max());
                TestContext.WriteLine($"{at}: crest {crest}, floor {floor}, depth {f.Depth:0.0}, highest {highest}");
                Assert.GreaterOrEqual(crest - floor, f.Depth - 2f, $"{at}: crest {crest}, floor {floor}");
                Assert.LessOrEqual(highest, PeakCap, at);
            }
        }

        private static readonly int3[] Sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1), new(0, -1, 0) };

        /// <summary>
        ///     The crater and lava lakes (AD-136): inside the lake every terrain-air voxel below the level holds
        ///     the fluid (lava never freezes), no fluid voxel touches terrain or cave air, and the built rim around the lake
        ///     stands at least at the level. The craters are probed whole.
        /// </summary>
        [Test]
        public void Lakes_AreHeldExactlyByTheirRim(){
            List<(uint seed, Feature f)> lakes = new();
            foreach (LocalFluidKind kind in new[]{ LocalFluidKind.Lava, LocalFluidKind.Water }){
                (uint seed, Feature f)? found = null;
                foreach (uint seed in BiomeWorldReport.Seeds){
                    foreach ((Feature f, int _) in Volcanoes(seed))
                        if (f.Fluid == (byte)kind){
                            found = (seed, f);
                            break;
                        }

                    if (found != null) break;
                }

                if (found != null) lakes.Add(found.Value);
            }

            Assert.IsTrue(lakes.Any(l => l.f.Fluid == (byte)LocalFluidKind.Lava), "a lava lake on the five seeds");
            Assert.IsTrue(lakes.Any(l => l.f.Fluid == (byte)LocalFluidKind.Water), "a water lake on the five seeds");
            foreach ((uint seed, Feature f) in lakes){
                WorldGenConfig cfg = _configs[seed];
                string at = $"seed {seed} {Name(f)}, level {f.Level}";
                float radius = VolcanoShapes.LakeRadius(f);
                int reach = (int)math.ceil(radius) + 4;
                IEnumerable<int2> chunks = Enumerable.Range(0, (2 * reach / N + 2) * (2 * reach / N + 2))
                    .Select(k => Origin(f.Centre - reach + new int2(k % (2 * reach / N + 2), k / (2 * reach / N + 2)) * N));
                using Block block = new(_graph, cfg, chunks);
                ushort water = cfg.WaterVoxel, ice = cfg.IceVoxel, lava = cfg.Caves.LavaVoxel;
                bool isLava = f.Fluid == (byte)LocalFluidKind.Lava;
                int filled = 0, rim = 0;
                float inside2 = radius * radius, rimFar2 = (radius + 3) * (radius + 3);
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks){
                    DensityProbeResult p = chunk.Value;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = chunk.Key + new int2(x, z);
                        float d2 = math.lengthsq((float2)(column - f.Centre));
                        int c = x * N + z;
                        if (d2 >= inside2){
                            if (d2 < rimFar2){
                                rim++;
                                // Only where the lava spills into its channel the ground is as high as the lava, never lower.
                                bool spill = isLava && Spills(f.Dir, column - f.Centre, VolcanoShapes.SpillHalf + VolcanoShapes.SpillBank);
                                Assert.GreaterOrEqual(p.Heightmap[c], spill ? f.Level - 1 : f.Level, $"{at}: the rim at {column} is lower than the lake");
                            }

                            continue;
                        }

                        for (int y = 0; y < f.Level; y++){
                            int i = c * H + y;
                            if (p.Solid[i] != 0) continue;
                            ushort v = p.Voxels[i];
                            if (isLava ? v != lava : v != water && v != ice) Assert.Fail($"{at}: ({column.x}, {y}, {column.y}) holds {_ids.Name(v)} under the level, solid {p.Solid[i]}, top {p.Heightmap[c]}");
                            filled++;
                            foreach (int3 s in Sides){
                                int3 q = new int3(column.x, y, column.y) + s;
                                DensityProbeResult n = block.At(q.xz, out int qc);
                                if (n == null || q.y < 0) continue;
                                int qi = qc * H + q.y;
                                if (n.Solid[qi] == 2 || (n.Solid[qi] == 0 && n.Voxels[qi] == 0))
                                    Assert.Fail($"{at}: the fluid at ({column.x}, {y}, {column.y}) touches air at {q}");
                            }
                        }

                        ushort above = p.Voxels[c * H + f.Level];
                        if (p.Solid[c * H + f.Level] == 0 && (above == lava || above == water))
                            Assert.Fail($"{at}: fluid above the level at {column}");
                    }
                }

                TestContext.WriteLine($"{at}: {filled} fluid voxels, {rim} rim columns, {block.Chunks.Count()} chunks");
                Assert.Greater(filled, 0, $"{at}: the lake holds fluid");
                Assert.Greater(rim, 0, $"{at}: the rim was probed");
            }
        }

        /// <summary>
        ///     No pond and no petrified log on a volcano (AD-202): with ponds and logs forced into every chunk and every
        ///     biome, the columns inside its shape radius (less the reach of a canopy) are the same as without them, while
        ///     chunks well outside it change.
        /// </summary>
        [Test]
        public void PondsAndLogs_StayOffTheVolcano(){
            uint seed = BiomeWorldReport.Seeds[0];
            (Feature f, int _) = Volcanoes(seed).First();
            WorldGenConfig without = _configs[seed];
            Assert.IsTrue(without.Strata.Logs.VoxelY != 0, "the shipped settings name a log voxel");
            without.Strata.Ponds.Chance = 0f;
            without.Strata.Logs.Buried = 0f;
            without.Strata.Logs.Surface = 0f;
            WorldGenConfig with = _configs[seed];
            BiomeMask all = new(){ W0 = ulong.MaxValue, W1 = ulong.MaxValue, W2 = ulong.MaxValue, W3 = ulong.MaxValue };
            with.Strata.Ponds.Chance = 1f;
            with.Strata.Ponds.Biomes = all;
            with.Strata.Ponds.Dry = default;
            with.Strata.Logs.Biomes = all;
            with.Strata.Logs.Buried = 1f;
            with.Strata.Logs.Surface = 1f;
            NativeArray<ushort> floors = new(256, Allocator.Persistent);
            try{
                for (int i = 0; i < floors.Length; i++) floors[i] = with.Strata.Logs.VoxelY;
                with.Strata.PondFloors = floors;
                float keep = f.ShapeRadius - 10f;
                List<int2> inside = new(){ Origin(f.Centre) };
                for (int k = 0; k < 8; k++){
                    float2 d = VolcanoShapes.RingDirection(2 * k);
                    inside.Add(Origin(f.Centre + (int2)math.round(d * .5f * keep)));
                    inside.Add(Origin(f.Centre + (int2)math.round(d * (keep - N))));
                }

                List<int2> outside = Enumerable.Range(0, 8).Select(k => Origin(f.Centre + (int2)math.round(VolcanoShapes.RingDirection(2 * k) * (f.Radius + 300f)))).ToList();
                int same = 0, changedOutside = 0;
                foreach (int2 origin in inside.Distinct()){
                    using DensityProbeResult a = DensityProbe.Run(_graph, without, origin);
                    using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        if (math.lengthsq((float2)(origin + new int2(x, z) - f.Centre)) >= keep * keep) continue;
                        int c = x * N + z;
                        for (int y = 0; y < H; y++)
                            if (a.Voxels[c * H + y] != b.Voxels[c * H + y])
                                Assert.Fail($"{Name(f)}: a pond or log at ({origin.x + x}, {y}, {origin.y + z})");
                        same++;
                    }
                }

                foreach (int2 origin in outside.Distinct()){
                    using DensityProbeResult a = DensityProbe.Run(_graph, without, origin);
                    using DensityProbeResult b = DensityProbe.Run(_graph, with, origin);
                    if (!a.Voxels.SequenceEqual(b.Voxels)) changedOutside++;
                }

                TestContext.WriteLine($"{Name(f)}: {same} columns unchanged inside, {changedOutside} of {outside.Distinct().Count()} chunks outside changed");
                Assert.Greater(changedOutside, 0, "the forced ponds and logs land somewhere outside the volcano");
            }
            finally{
                floors.Dispose();
            }
        }

        /// <summary>
        ///     Around a lava volcano and a crater lake, each chunk and its neighbours on all four sides and the
        ///     diagonal agree on every shared lattice value of the preliminary surface (bit for bit) and on every shared
        ///     column of the local fluid map (AD-189).
        /// </summary>
        [Test]
        public unsafe void Borders_AgreeOnTheLatticeAndTheLocalFluid(){
            int surface = _graph.Output(GraphOutputs.PreliminarySurface).LatticeValue;
            List<(uint seed, Feature f)> lakes = new();
            foreach (uint seed in BiomeWorldReport.Seeds)
            foreach ((Feature f, int _) in Volcanoes(seed))
                if (f.Fluid != 0 && lakes.All(l => l.f.Fluid != f.Fluid))
                    lakes.Add((seed, f));
            Assert.AreEqual(2, lakes.Count, "a lava and a water lake on the five seeds");
            NativeArray<short> levelA = new(LocalFluid.Columns, Allocator.Temp), levelB = new(LocalFluid.Columns, Allocator.Temp);
            NativeArray<byte> kindA = new(LocalFluid.Columns, Allocator.Temp), kindB = new(LocalFluid.Columns, Allocator.Temp);
            try{
                int shared = 0, held = 0, lattice = 0;
                foreach ((uint seed, Feature f) in lakes){
                    WorldGenConfig cfg = _configs[seed];
                    FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
                    int sea = cfg.WaterLevel;
                    // The chunk where the lake's edge crosses the +x axis, so the lake meets its borders.
                    int2 oa = Origin(f.Centre + new int2((int)VolcanoShapes.LakeRadius(f), 0));
                    foreach (int2 n in new[]{ new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1), new int2(1, 1) }){
                        int2 ob = oa + n * N;
                        using DensityProbeResult pa = DensityProbe.Run(_graph, cfg, oa, DensityChunk.PassP1);
                        using DensityProbeResult pb = DensityProbe.Run(_graph, cfg, ob, DensityChunk.PassP1);
                        for (int i = 0; i < DensityLayout.LatticeSize; i++)
                        for (int j = 0; j < DensityLayout.LatticeSize; j++){
                            int bi = i - n.x * (N / 4), bj = j - n.y * (N / 4);
                            if (bi < 0 || bj < 0 || bi >= DensityLayout.LatticeSize || bj >= DensityLayout.LatticeSize) continue;
                            float va = pa.LatticeAt(surface, i, j), vb = pb.LatticeAt(surface, bi, bj);
                            if (BitConverter.SingleToInt32Bits(va) != BitConverter.SingleToInt32Bits(vb))
                                Assert.Fail($"seed {seed}: lattice ({i}, {j}) of {oa} = {va}, of {ob} = {vb}");
                            lattice++;
                        }

                        DensityChunkBuffers a = Map(pa, types, oa, levelA, kindA), b = Map(pb, types, ob, levelB, kindB);
                        for (int x = -LocalFluid.Ring; x < N + LocalFluid.Ring; x++)
                        for (int z = -LocalFluid.Ring; z < N + LocalFluid.Ring; z++){
                            int bx = x - n.x * N, bz = z - n.y * N;
                            if (!LocalFluid.Covers(bx, bz)) continue;
                            int la = LocalFluid.Level(a, x, z, sea), lb = LocalFluid.Level(b, bx, bz, sea);
                            bool va = LocalFluid.IsLava(a, x, z, sea), vb = LocalFluid.IsLava(b, bx, bz, sea);
                            if (la != lb || va != vb) Assert.Fail($"seed {seed}: {oa} ({x}, {z}) / {ob} ({bx}, {bz}): level {la} / {lb}, lava {va} / {vb}");
                            shared++;
                            if (la > sea) held++;
                        }
                    }
                }

                TestContext.WriteLine($"{lattice} shared lattice values, {shared} shared map columns, {held} under a lake");
                Assert.Greater(held, 0, "the lakes reach the shared columns");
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

        // ---------------------------------------------------------------------------------------------------------------
        // The dress: surface rules, flows, the lava channel and the flora thinning.
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>Single chunks along lines from the volcano's centre out to <paramref name="to" /> blocks, one line per direction.</summary>
        private static IEnumerable<int2> Lines(int2 centre, IEnumerable<float2> dirs, int to){
            foreach (float2 d in dirs)
                for (int s = 0; s <= to; s += N / 2)
                    yield return Origin(centre + (int2)math.round(d * s));
        }

        private static float2 Perp(float2 d){
            return new float2(-d.y, d.x);
        }

        /// <summary>The cone's nests (<see cref="VolcanoBody" />): the only blocks besides its rock inside the cone.</summary>
        private static HashSet<ushort> Nests(in WorldGenConfig cfg){
            HashSet<ushort> set = new(){ cfg.VolcanoBody.Obsidian, cfg.VolcanoBody.Sulfur, cfg.VolcanoBody.Ash };
            set.Remove(0);
            return set;
        }

        /// <summary>True for a deepslate ore, the cone's own kind of ore (DEC-566).</summary>
        private static bool ConeOre(in WorldGenConfig cfg, ushort v){
            return v != 0 && v < cfg.VolcanoBody.Deep.Length && cfg.VolcanoBody.Deep[v] == v;
        }

        /// <summary>The depth of the volcano gate's dress under a column's top (the surface rules' stone depth 4).</summary>
        private const int DressDepth = 4;

        /// <summary>True when the cone takes voxel <paramref name="v" /> over (a rock host, a strata rock, an ore that is not deepslate).</summary>
        private static bool Foreign(in WorldGenConfig cfg, ushort v){
            // A deepslate ore is the cone's own kind of ore (DEC-566).
            return v < cfg.VolcanoBody.Foreign.Length && cfg.VolcanoBody.Foreign[v] != 0 && cfg.VolcanoBody.Deep[v] != v;
        }

        /// <summary>The voxel ids the dress tests read.</summary>
        private (ushort ash, ushort basalt, ushort tuff, ushort lava) DressIds(in WorldGenConfig cfg){
            return ((ushort)_ids.ByName("std:Ash"), (ushort)_ids.ByName("std:Basalt"), (ushort)_ids.ByName("std:Tuff"), cfg.Caves.LavaVoxel);
        }

        /// <summary>
        ///     The flows (§10.18): ribbon 0 leaves the notch straight down the volcano's direction, every ribbon runs inside
        ///     its fan and length, no flow reaches the far side, and the lava channel lies on ribbon 0 of active volcanoes only,
        ///     ending within its 30…80 blocks.
        /// </summary>
        [Test]
        public void Ribbons_LeaveTheNotch_AndTheChannelIsShort(){
            int checkedVolcanoes = 0, channels = 0;
            foreach (uint seed in BiomeWorldReport.Seeds)
            foreach ((Feature f, int _) in Volcanoes(seed)){
                string at = $"seed {seed} {Name(f)}";
                float rin = f.Crater + VolcanoShapes.Band;
                int n = VolcanoShapes.RibbonCount(f);
                Assert.That(n, Is.InRange(VolcanoShapes.RibbonMin, VolcanoShapes.RibbonMax), at);
                for (int k = 0; k < n; k++){
                    float2 u = VolcanoShapes.RibbonDirection(f, k, n);
                    Assert.AreEqual(1f, math.length(u), 1e-4f, at);
                    // Inside the fan: the tangent of the turn from the notch's direction.
                    float tan = math.abs(u.x * f.Dir.y - u.y * f.Dir.x) / math.dot(u, f.Dir);
                    Assert.LessOrEqual(tan, VolcanoShapes.RibbonFan + 1e-4f, $"{at}: ribbon {k}");
                    Assert.LessOrEqual(VolcanoShapes.RibbonLength(f, k), VolcanoShapes.RibbonLengthMax * (f.ShapeRadius - rin) + 1e-3f, at);
                }

                // Across ribbon 0, 10 blocks past the crest band's start (the wiggle moves it sideways): inside the flow;
                // on the far side: no flow.
                float ribbon = GraphInputs.NoRibbon, lava = GraphInputs.NoRibbon;
                for (float side = -30f; side <= 30f; side += .5f){
                    float2 q = f.Dir * (rin + 10f) + Perp(f.Dir) * side;
                    VolcanoShapes.Ribbons(f, q.x, q.y, math.length(q), out float rb, out float lv);
                    ribbon = math.min(ribbon, rb);
                    lava = math.min(lava, lv);
                }

                Assert.Less(ribbon, .5f, $"{at}: on ribbon 0");
                float2 p = -f.Dir * (rin + 60f);
                VolcanoShapes.Ribbons(f, p.x, p.y, math.length(p), out float far, out float farLava);
                Assert.AreEqual(GraphInputs.NoRibbon, far, $"{at}: no flow on the far side");
                Assert.AreEqual(GraphInputs.NoRibbon, farLava, at);
                if (f.Activity != VolcanoShapes.Active){
                    Assert.AreEqual(GraphInputs.NoRibbon, lava, $"{at}: a channel off an active volcano");
                }
                else{
                    Assert.Less(lava, .5f, $"{at}: the channel down the notch");
                    float length = VolcanoShapes.ChannelLength(f);
                    float flank = f.ShapeRadius - rin;
                    Assert.That(length, Is.InRange(.1f * flank, VolcanoShapes.ChannelShare * VolcanoShapes.FlowEndMax * flank), at);
                    // Past its end the channel is gone, wherever the wiggle puts it.
                    for (float side = -80f; side <= 80f; side += .5f){
                        float2 q = f.Dir * (rin + length + .5f) + Perp(f.Dir) * side;
                        VolcanoShapes.Ribbons(f, q.x, q.y, math.length(q), out _, out float past);
                        Assert.GreaterOrEqual(past, 1f, $"{at}: lava past the channel's end");
                    }

                    channels++;
                }

                checkedVolcanoes++;
            }

            TestContext.WriteLine($"{checkedVolcanoes} volcanoes, {channels} lava channels");
            Assert.Greater(channels, 0, "an active volcano on the five seeds");
        }

        /// <summary>
        ///     The dress by activity (AD-143) on one volcano of each kind, along four lines from the centre to R: ash only out
        ///     to about 0.6 R on active volcanoes and inside the crater and rim on dormant ones, none on extinct ones; lava on top
        ///     of the ground outside the lake only on active volcanoes, inside the channel's reach down the notch; every kind
        ///     shows basalt or tuff; meadow only under the mountain ceiling (DEC-560) and no foreign rock on top above the base
        ///     (DEC-559).
        /// </summary>
        [Test]
        public unsafe void Dress_FollowsTheActivity(){
            List<(uint seed, Feature f)> kinds = OnePerKind();
            Assert.GreaterOrEqual(kinds.Count, 3, "at least three kinds of volcano on the five seeds");
            StringBuilder s = new();
            foreach ((uint seed, Feature f) in kinds){
                WorldGenConfig cfg = _configs[seed];
                (ushort ash, ushort basalt, ushort tuff, ushort lava) = DressIds(cfg);
                FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
                float* channels = stackalloc float[GraphInputs.Count];
                string at = $"seed {seed} {Name(f)}";
                float rin = f.Crater + VolcanoShapes.Band, lake = VolcanoShapes.LakeRadius(f);
                // The lattice blurs the rules' distance and crater by up to a cell.
                float ashActive = .68f * f.ShapeRadius + 6f, ashDormant = rin + VolcanoShapes.Band / 2f + 6f;
                float2[] dirs ={ f.Dir, -f.Dir, Perp(f.Dir), -Perp(f.Dir) };
                using Block block = new(_graph, cfg, Lines(f.Centre, dirs, f.ShapeRadius));
                int columns = 0, ashTops = 0, rockTops = 0, lavaTops = 0, meadowTops = 0;
                ushort meadow = (ushort)_ids.ByName("std:Grass");
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks){
                    DensityProbeResult p = chunk.Value;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = chunk.Key + new int2(x, z);
                        float2 d = column - f.Centre;
                        float r = math.length(d);
                        if (r >= f.ShapeRadius) continue;
                        int c = x * N + z, top = p.Heightmap[c];
                        if (top < 0) continue;
                        ushort v = p.Voxels[c * H + top];
                        columns++;
                        // Ground over the cone's own height plus its margin (a mountain spur) wears its own biome's dress (DEC-568).
                        bool cone = top <= VolcanoBody.Ceiling(f, column.x, column.y);
                        if (cone && top > f.BaseY && VolcanoShapes.Weight(f, VolcanoShapes.Reach(f, d.x, d.y, r)) >= .2f && Foreign(cfg, v)) Assert.Fail($"{at}: {_ids.Name(v)} on top at {column}, r {r:0}, top {top}");
                        if (cone && v == meadow && top > MeadowCap + 2f * TreeLineWobbleMax)
                            Assert.Fail($"{at}: meadow at {column} on top {top}, over the mountain ceiling");
                        if (v == ash){
                            ashTops++;
                            // Cinder cones wear their own ash (distance 0.95 and over).
                            FeatureField.Fill((Feature*)p.Features.GetUnsafeReadOnlyPtr(), p.FeatureCount, types, column.x, column.y, channels);
                            if (channels[GraphInputs.Distance] >= .9f) continue;
                            string where = $"{at}: ash at {column}, r {r:0}";
                            if (f.Activity == VolcanoShapes.Extinct) Assert.Fail($"{where} on an extinct volcano");
                            if (f.Activity == VolcanoShapes.Dormant) Assert.LessOrEqual(r, ashDormant, $"{where}, outside the dormant crater and rim");
                            if (f.Activity == VolcanoShapes.Active) Assert.LessOrEqual(r, ashActive, $"{where}, past 0.68 R");
                        }
                        else if (v == basalt || v == tuff) rockTops++;
                        else if (v == meadow && f.Activity != VolcanoShapes.Active) meadowTops++;
                        else if (v == lava && r > lake){
                            lavaTops++;
                            string where = $"{at}: lava on the ground at {column}, r {r:0}";
                            Assert.AreEqual(VolcanoShapes.Active, f.Activity, $"{where} off an active volcano");
                            Assert.LessOrEqual(r, 1.2f * (rin + VolcanoShapes.ChannelLength(f)) + VolcanoShapes.StemWiggle + VolcanoShapes.ArmWiggle + 2f, $"{where}, past the channel");
                            Assert.Greater(math.dot(d, f.Dir), 0f, $"{where}, on the far side");
                        }
                    }
                }

                s.AppendLine($"{at}: dir ({f.Dir.x:0.000}, {f.Dir.y:0.000}), crater {f.Crater:0}, R {f.ShapeRadius:0}, {columns} columns, ash {ashTops}, basalt/tuff {rockTops}, meadow {meadowTops}, channel lava {lavaTops}");
                Assert.Greater(rockTops, 0, $"{at}: basalt or tuff");
                if (f.Activity == VolcanoShapes.Active) Assert.Greater(ashTops, 0, $"{at}: ash on an active volcano");
                if (f.Activity == VolcanoShapes.Extinct) Assert.Greater(meadowTops, columns / 10, $"{at}: an extinct volcano's green flanks");
            }

            TestContext.WriteLine(s.ToString());
        }

        /// <summary>Whether (<paramref name="d" />) from a crater's centre lies within <paramref name="half" /> of the line its lava leaves it along.</summary>
        internal static bool Spills(float2 way, float2 d, float half){
            return math.dot(way, d) > 0f && math.abs(way.x * d.y - way.y * d.x) <= half;
        }

        /// <summary>
        ///     The lava of an active volcano is one piece from the lake down the channel: every column of the outlet's middle holds lava at the
        ///     lake's height as far as the crest, the flow then goes down a step at a time, and below the open lava it cools: magma, then
        ///     glowing crust, then black rock to its end in the ash.
        /// </summary>
        [Test]
        public void LavaLake_SpillsIntoItsChannel_AndCools(){
            List<(uint seed, Feature f)> active = BiomeWorldReport.Seeds.SelectMany(seed => Volcanoes(seed).Select(p => (seed, p.f)))
                .Where(p => p.f.Activity == VolcanoShapes.Active).ToList();
            Assert.Greater(active.Count, 1, "active volcanoes on the five seeds");
            foreach ((uint seed, Feature f) in active){
                WorldGenConfig cfg = _configs[seed];
                ushort lava = cfg.Caves.LavaVoxel;
                VolcanoDressConfig dress = cfg.VolcanoDress;
                string at = $"seed {seed} {Name(f)}, level {f.Level}";
                float rin = f.Crater + VolcanoShapes.Band, length = VolcanoShapes.FlowLength(f), open = VolcanoShapes.ChannelLength(f);
                using Block block = new(_graph, cfg, Down(f, 0f, length));
                VolcanoShapes.LavaFlow flow = VolcanoShapes.LavaFlow.OfVolcano(_graph, f, seed);
                int columns = 0, wet = 0, arms = flow.Arms, whole = flow.Whole;
                float magma = 0f, glow = 0f, rock = 0f;
                int magmas = 0, glows = 0, rocks = 0;
                bool ended = false;
                Dictionary<string, int> other = new();
                for (int arm = 0; arm < arms; arm++){
                    int before = f.Level - 1, lowest = int.MaxValue;
                    for (float r = 0f; r < rin + length - 6f; r += .5f){
                        // The middle of the flow, down this arm.
                        float t = r - rin, way = VolcanoShapes.FlowWay(f, arm, t);
                        if (way > length - 6f) break;
                        int2 column = f.Centre + (int2)math.round(f.Dir * r + Perp(f.Dir) * VolcanoShapes.FlowCentre(f, arm, t, out _));
                        DensityProbeResult p = block.At(column, out int c);
                        if (p == null) continue;
                        int top = p.Heightmap[c];
                        int y = H - 1;
                        while (y > 0 && p.Voxels[c * H + y] == 0) y--;
                        ushort v = p.Voxels[c * H + y];
                        // Rising land has ended the arm: no lava and no crust go on up it.
                        if (t > flow.Stop[arm] - VolcanoDress.TongueTo){
                            Assert.AreNotEqual(lava, v, $"{at}: lava past the end of arm {arm} at {column}");
                            continue;
                        }

                        // The whole flow runs down: rolls of the ground lift it by a few blocks at most.
                        if (lowest < int.MaxValue) Assert.LessOrEqual(top, lowest + 4, $"{at}: arm {arm} climbs the land at {column}, r {r:0}");
                        if (t > 0f) lowest = math.min(lowest, top);
                        // A block short of the first clots: the column is rounded.
                        if (way < VolcanoShapes.FlowBreak * open - 1f){
                            Assert.AreEqual(lava, v, $"{at}: {_ids.Name(v)} on the lava's way at {column}, arm {arm}, r {r:0}, top {top}");
                            // A bend across the slope may step up by a block.
                            Assert.LessOrEqual(y, before + 1, $"{at}: the lava climbs at {column}, arm {arm}, r {r:0}");
                            if (t < 0f) Assert.AreEqual(f.Level - 1, y, $"{at}: the lava leaves the lake's height before the crest ends, at {column}, r {r:0}");
                            before = math.min(before, y);
                            wet++;
                            continue;
                        }

                        // Snow lies on the cooled flow of a high volcano.
                        if (SnowOrIce(v)) continue;
                        if (v == lava){
                            Assert.Less(way, open + 1f, $"{at}: lava past its end at {column}");
                            continue;
                        }

                        if (way > open + 2f && way < .85f * length) Assert.GreaterOrEqual(y, top, $"{at}: a hole in the cooled flow at {column}");
                        columns++;

                        if (v == dress.Magma){ magma += way; magmas++; }
                        else if (v == dress.Glow){ glow += way; glows++; }
                        else if (v == cfg.VolcanoBody.Rock){ rock += way; rocks++; }
                        else other[_ids.Name(v)] = other.TryGetValue(_ids.Name(v), out int had) ? had + 1 : 1;
                        ended |= arm == whole && v == cfg.VolcanoBody.Rock && way > .85f * length - 6f;
                    }
                }

                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks)
                    for (int c = 0; c < N * N; c++){
                        int y = chunk.Value.Heightmap[c] + 1;
                        while (chunk.Value.Voxels[c * H + y] == lava) y++;
                        if (chunk.Value.Voxels[c * H + --y] == lava) Assert.Less(y, f.Level, $"{at}: lava over the lake at {chunk.Key + new int2(c / N, c % N)}");
                    }

                Assert.AreEqual(0f, KeepAt(cfg, f, f.Centre + (int2)math.round(f.Dir * (rin + .95f * length) + Perp(f.Dir) * VolcanoShapes.FlowCentre(f, whole, .95f * length, out _))),
                    $"{at}: plants on the end of the tongue");
                TestContext.WriteLine($"{at}: flow {length:0}, {arms} arms, open {open:0}, {wet} steps of lava, then {columns}: magma {magmas} at {magma / math.max(1, magmas):0}, glow {glows} at {glow / math.max(1, glows):0}, rock {rocks} at {rock / math.max(1, rocks):0}");
                Assert.Greater(magmas, 0, $"{at}: magma where the lava ends");
                // Rising land ended every arm in its open lava.
                if (Enumerable.Range(0, arms).All(arm => flow.Stop[arm] < open)) continue;
                Assert.Greater(rocks, columns / 4, $"{at}: black rock below; {columns} columns, magma {magmas}, glow {glows}, {string.Join(", ", other)}");
                Assert.Less(magma / magmas, rock / rocks, $"{at}: the flow cools downhill");
                Assert.IsTrue(ended || flow.Stop[whole] < length, $"{at}: the black tongue reaches the flow's end");
            }
        }

        /// <summary>The share of plants volcano <paramref name="f" /> alone keeps at <paramref name="column" />.</summary>
        private static unsafe float KeepAt(in WorldGenConfig cfg, Feature f, int2 column){
            return FeatureField.FloraKeep(&f, 1, (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr(), column.x, column.y);
        }

        /// <summary>Snow and ice: the snow rules lie under the volcano's dress and may fill a hollow deeper than its top voxels.</summary>
        private bool SnowOrIce(ushort v){
            string n = _ids.Name(v);
            return n.Contains("Snow") || n.Contains("Ice");
        }

        /// <summary>The tree-line wobble's largest value (the graph's tree_line_wobble amplitude).</summary>
        private const float TreeLineWobbleMax = 8f;

        /// <summary>The meadow line on a volcano (rules volcano_green and volcano_summit): y 200 plus twice the tree-line wobble (DEC-562).</summary>
        private const float MeadowCap = 200f;

        /// <summary>
        ///     The cone rock (DEC-558, DEC-559, AD-216, AD-217) on one volcano of each activity, along four lines from the
        ///     centre to R: from the body's start under the base up to the top no voxel is foreign rock (an ore, a rock host
        ///     other than the cone's, a strata rock) and none under the top voxel is soil or sand; nests of obsidian, sulfur or ash sit only under the top 3 voxels of
        ///     their column (the dress wears the same blocks on top), sulfur never in an extinct cone. The floors of the
        ///     lava tubes wear the dress too.
        /// </summary>
        [Test]
        public void Cone_IsVolcanicRock_WithNestsInside(){
            List<(uint seed, Feature f)> kinds = OnePerKind();
            Assert.GreaterOrEqual(kinds.Count, 3, "at least three kinds of volcano on the five seeds");
            int nestVoxels = 0, bodyVoxels = 0, oreVoxels = 0;
            foreach ((uint seed, Feature f) in kinds){
                WorldGenConfig cfg = _configs[seed];
                Assert.IsTrue(cfg.VolcanoBody.On, "the shipped settings carry the cone rock");
                HashSet<ushort> nests = Nests(cfg), dress = new(){ cfg.VolcanoDress.Magma, cfg.VolcanoDress.Glow, cfg.VolcanoDress.Scoria, cfg.VolcanoDress.DarkScoria };
                LavaTubes.Segment[] tubes = LavaTubes.OfVolcano(_graph, f, seed, cfg.WaterLevel);
                VolcanoUnderground.Pipe pipe = VolcanoUnderground.PipeOf(f);
                string at = $"seed {seed} {Name(f)}";
                float2[] dirs ={ f.Dir, -f.Dir, Perp(f.Dir), -Perp(f.Dir) };
                using Block block = new(_graph, cfg, Lines(f.Centre, dirs, f.ShapeRadius));
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks){
                    DensityProbeResult p = chunk.Value;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = chunk.Key + new int2(x, z);
                        float2 d = column - f.Centre;
                        float r = math.length(d), w = VolcanoShapes.Weight(f, VolcanoShapes.Reach(f, d.x, d.y, r));
                        int c = x * N + z, top = p.Heightmap[c];
                        if (w < .2f || top < 0) continue;
                        int start = math.max(1, (int)math.floor(f.BaseY - VolcanoBody.BodyDepth * w) + 1);
                        int end = math.min(top, VolcanoBody.Ceiling(f, column.x, column.y));
                        for (int y = start; y <= end; y++){
                            ushort v = p.Voxels[c * H + y];
                            bodyVoxels++;
                            if (ConeOre(cfg, v)) oreVoxels++;
                            // The cone's own blocks only (DEC-558, DEC-566); open and carved voxels, fluids, snow and ice keep theirs, the dress its top.
                            bool own = v == cfg.VolcanoBody.Rock || v == cfg.VolcanoBody.FootRock || nests.Contains(v) || ConeOre(cfg, v) || SnowOrIce(v);
                            // The crust round the lava pipe has its own test (Chamber_LiesInItsCrust).
                            bool crust = VolcanoUnderground.HasLavaPipe(f) && math.distance((float2)column, pipe.Axis(y)) <= pipe.RadiusAt(y) + VolcanoDress.CrustMax;
                            // The dress on a tube's floor (Tubes_AreDressedByTheirVolcano).
                            bool tubeFloor = dress.Contains(v) && tubes.Any(s => s.Contains(column.x, y + 1, column.y, top));
                            if (!own && !crust && !tubeFloor && p.Solid[c * H + y] == 1 && y <= top - DressDepth)
                                Assert.Fail($"{at}: {_ids.Name(v)} in the cone at ({column.x}, {y}, {column.y}), r {r:0}, top {top}");
                            byte ground = cfg.PlantGroundOf(v);
                            if (y < top && p.Solid[c * H + y] != 0 && (ground == (byte)Engine.Scripts.VoxelConfig.Data.Voxel.VoxelPlantGround.Soil
                                                                     || ground == (byte)Engine.Scripts.VoxelConfig.Data.Voxel.VoxelPlantGround.Sand))
                                Assert.Fail($"{at}: {_ids.Name(v)} under the top in the cone at ({column.x}, {y}, {column.y}), r {r:0}, top {top}");
                            // The dress wears the same blocks on top; a nest lies deeper.
                            if (!nests.Contains(v) || y > top - VolcanoBody.NestDepth) continue;
                            nestVoxels++;
                            if (v == cfg.VolcanoBody.Sulfur) Assert.AreNotEqual(VolcanoShapes.Extinct, f.Activity, $"{at}: sulfur in an extinct cone");
                        }
                    }
                }
            }

            TestContext.WriteLine($"{bodyVoxels} cone voxels, {nestVoxels} nest voxels, {oreVoxels} deepslate ore voxels");
            Assert.Greater(nestVoxels, 0, "nests inside the cones");
            Assert.Greater(oreVoxels, 0, "deepslate ores inside the cones");
        }

        /// <summary>
        ///     The cone rock changes nothing outside the volcano's outline (DEC-565) and nothing above the cone's own height
        ///     plus its margin (DEC-568): ground standing higher inside the outline, a mountain spur, keeps its rock. Chunks
        ///     on eight lines from the centre to past the outline on the first volcanoes of the five seeds, with the cone rock
        ///     on and off.
        /// </summary>
        [Test]
        public void ConeRock_StaysUnderTheConeAndInsideTheOutline(){
            int volcanoes = 0;
            long outside = 0, above = 0, spur = 0, changed = 0;
            foreach (uint seed in BiomeWorldReport.Seeds)
            foreach ((Feature f, int _) in Volcanoes(seed).Take(2)){
                volcanoes++;
                WorldGenConfig cfg = _configs[seed];
                // The cone rock alone: the dress also lies on the cinder cones outside the outline, and the caves' decor grows on the rock it finds.
                cfg.VolcanoDress = default;
                cfg.Caves.Decor.Enabled = false;
                WorldGenConfig off = cfg;
                off.VolcanoBody.Rock = 0;
                Assert.IsFalse(off.VolcanoBody.On, "a config without the cone rock");
                string at = $"seed {seed} {Name(f)}";
                List<int2> origins = new();
                for (int k = 0; k < 8; k++){
                    float2 d = VolcanoShapes.RingDirection(k);
                    foreach (float u in new[]{ .35f, .55f, .7f, .85f, 1f, 1.1f })
                        origins.Add(Origin(f.Centre + (int2)math.round(d * u * f.ShapeRadius)));
                }

                using Block on = new(_graph, cfg, origins);
                using Block bare = new(_graph, off, origins);
                int2 spurAt = default;
                int spurMost = 0;
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in on.Chunks){
                    DensityProbeResult p = chunk.Value, q = bare.At(chunk.Key, out _);
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = chunk.Key + new int2(x, z);
                        float2 d = column - f.Centre;
                        int c = x * N + z, ceiling = VolcanoBody.Ceiling(f, column.x, column.y);
                        bool inside = VolcanoShapes.Reach(f, d.x, d.y, math.length(d)) < f.ShapeRadius;
                        if (inside && q.Heightmap[c] - ceiling > spurMost){
                            spurMost = q.Heightmap[c] - ceiling;
                            spurAt = column;
                        }

                        for (int y = 0; y < H; y++){
                            int i = c * H + y;
                            if (inside && y <= ceiling){
                                if (p.Voxels[i] != q.Voxels[i]) changed++;
                                continue;
                            }

                            if (inside) above++;
                            else outside++;
                            if (inside && q.Solid[i] != 0 && Foreign(cfg, q.Voxels[i])) spur++;
                            if (p.Voxels[i] != q.Voxels[i])
                                Assert.Fail($"{at}: ({column.x}, {y}, {column.y}) {_ids.Name(q.Voxels[i])} became {_ids.Name(p.Voxels[i])}, " +
                                            $"{(inside ? $"above the ceiling {ceiling}" : "outside the outline")}");
                        }
                    }
                }

                if (spurMost > 0) TestContext.WriteLine($"{at}: ground up to {spurMost} over the ceiling at {spurAt}");
            }

            TestContext.WriteLine($"{volcanoes} volcanoes: {changed} voxels taken under the ceilings, {above} voxels above them " +
                                  $"({spur} of foreign rock kept), {outside} outside the outlines");
            Assert.Greater(changed, 0, "the cone rock takes voxels under the ceilings");
            Assert.Greater(outside, 0, "columns outside the outlines compared");
        }

        /// <summary>
        ///     The flora on a volcano keeps the mountain trees' ceiling whatever biome the cone stands in (DEC-560): on an
        ///     extinct and a dormant volcano no plant of a tree-line rule grows over y 200 plus the wobble.
        /// </summary>
        [Test]
        public void Flora_KeepsTheMountainCeilingOnVolcanoes(){
            int trees = 0;
            foreach (byte activity in new[]{ VolcanoShapes.Extinct, VolcanoShapes.Dormant }){
                (uint seed, Feature f) = BiomeWorldReport.Seeds.SelectMany(s => Volcanoes(s).Select(p => (s, p.f))).First(p => p.f.Activity == activity);
                WorldGenConfig cfg = _configs[seed];
                float rin = f.Crater + VolcanoShapes.Band;
                const int off = DensityLayout.FloraRing, side = FloraPass.ProbeGridSide;
                foreach (float2 d in new[]{ f.Dir, -f.Dir, Perp(f.Dir), -Perp(f.Dir) })
                foreach (int2 origin in new[]{ .1f, .3f, .5f, .7f }.Select(u => Origin(f.Centre + (int2)math.round(d * (rin + u * (f.ShapeRadius - rin))))).Distinct()){
                    using DensityProbeResult p = DensityProbe.RunFlora(_graph, cfg, origin);
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int rule = p.FloraRule[(x + off) * side + z + off];
                        if (rule < 0 || cfg.FloraRules[rule].TreeLine == 0) continue;
                        int2 column = origin + new int2(x, z);
                        float2 dd = column - f.Centre;
                        if (VolcanoShapes.Reach(f, dd.x, dd.y, math.length(dd)) >= f.ShapeRadius) continue;
                        trees++;
                        int top = p.Heightmap[x * N + z];
                        Assert.LessOrEqual(top, VolcanoShapes.TreeLineCeiling + TreeLineWobbleMax, $"seed {seed} {Name(f)}: a tree-line plant at {column} on top {top}");
                    }
                }
            }

            TestContext.WriteLine($"{trees} tree-line plants on the cones");
            Assert.Greater(trees, 0, "plants of tree-line rules on the cones");
        }

        /// <summary>
        ///     The lava channel (AD-144, AD-147) on two active volcanoes: every column with lava on its ground outside the lake
        ///     holds 1…3 lava voxels on basalt, every voxel beside them at their height is lava, basalt, its dress, a cone
        ///     nest or, over the ground there, air unless it lies deeper than the bank in higher ground, and the channel holds lava.
        /// </summary>
        [Test]
        public void LavaChannel_IsShallow_BetweenBasaltBanks(){
            List<(uint seed, Feature f)> active = BiomeWorldReport.Seeds.SelectMany(seed => Volcanoes(seed).Select(p => (seed, p.f)))
                .Where(p => p.f.Activity == VolcanoShapes.Active).Take(2).ToList();
            Assert.Greater(active.Count, 0, "an active volcano on the five seeds");
            foreach ((uint seed, Feature f) in active){
                WorldGenConfig cfg = _configs[seed];
                (ushort _, ushort basalt, ushort _, ushort lava) = DressIds(cfg);
                HashSet<ushort> nests = Nests(cfg);
                // The dress puts magma, glowing crust and scoria on the banks (§10.18).
                nests.UnionWith(new[]{ cfg.VolcanoDress.Magma, cfg.VolcanoDress.Glow, cfg.VolcanoDress.Scoria, cfg.VolcanoDress.DarkScoria });
                string at = $"seed {seed} {Name(f)}";
                float rin = f.Crater + VolcanoShapes.Band, lake = VolcanoShapes.LakeRadius(f);
                using Block block = new(_graph, cfg, Down(f, rin - 8f, VolcanoShapes.ChannelLength(f)));
                int columns = 0, voxels = 0;
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks){
                    DensityProbeResult p = chunk.Value;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int2 column = chunk.Key + new int2(x, z);
                        if (math.length((float2)(column - f.Centre)) <= lake) continue;
                        int c = x * N + z, top = p.Heightmap[c];
                        if (top < 0 || p.Voxels[c * H + top] != lava) continue;
                        int depth = 0;
                        while (top - depth >= 0 && p.Voxels[c * H + top - depth] == lava) depth++;
                        Assert.That(depth, Is.InRange(1, 3), $"{at}: lava {depth} deep at {column}");
                        int under = c * H + top - depth;
                        Assert.IsTrue(p.Voxels[under] == basalt || nests.Contains(p.Voxels[under]) || ConeOre(cfg, p.Voxels[under]), $"{at}: under the lava at {column}: {_ids.Name(p.Voxels[under])}");
                        for (int k = 0; k < depth; k++){
                            int y = top - k;
                            foreach (int3 side in Sides){
                                if (side.y != 0) continue;
                                int2 q = column + side.xz;
                                DensityProbeResult n = block.At(q, out int qc);
                                if (n == null) continue;
                                // Above the neighbour's ground: air; in its top 4 voxels: the bank; deeper: the wall of higher ground.
                                int nt = n.Heightmap[qc];
                                if (nt - y > 3) continue;
                                ushort w = n.Voxels[qc * H + y];
                                if (w != lava && w != basalt && (w != 0 || y <= nt) && !nests.Contains(w) && !ConeOre(cfg, w))
                                    Assert.Fail($"{at}: beside the lava at ({column.x}, {y}, {column.y}): {_ids.Name(w)} at {q}, its top {nt}: "
                                                + string.Join(", ", Enumerable.Range(0, 14).Select(k2 => nt + 2 - k2).Where(yy => yy >= 0 && yy < H)
                                                    .Select(yy => $"{yy} {_ids.Name(n.Voxels[qc * H + yy])} s{n.Solid[qc * H + yy]}"))
                                                + $" | lava column top {top}: "
                                                + string.Join(", ", Enumerable.Range(0, 10).Select(k2 => top + 2 - k2).Where(yy => yy >= 0 && yy < H)
                                                    .Select(yy => $"{yy} {_ids.Name(p.Voxels[c * H + yy])} s{p.Solid[c * H + yy]}")));
                            }

                            voxels++;
                        }

                        columns++;
                    }
                }

                TestContext.WriteLine($"{at}: dir ({f.Dir.x:0.000}, {f.Dir.y:0.000}), crater {f.Crater:0}, R {f.ShapeRadius:0}, channel {VolcanoShapes.ChannelLength(f):0} long, {columns} lava columns, {voxels} lava voxels");
                Assert.Greater(columns, 10, $"{at}: the channel holds lava");
            }
        }

        /// <summary>
        ///     No cave opens at the channel: on every active volcano of the five seeds' lists, and on one with a cave right through its
        ///     flow, the open lava has no gap in it, no air under it or, below the ground there, beside it, and none lies in the cave below.
        /// </summary>
        [Test]
        public void LavaChannel_IsClosedToTheCaves(){
            uint first = BiomeWorldReport.Seeds[0];
            int2 far = new(-33328, 14356);
            List<(uint seed, Feature f)> active = BiomeWorldReport.Seeds.SelectMany(seed => Volcanoes(seed).Select(p => (seed, p.f)))
                .Concat(FeatureList.Find(_graph, _configs[first], far - 64, far + 64).Where(f => f.Type == _type && !f.IsMember && f.Centre.Equals(far)).Select(f => (first, f)))
                .Where(p => p.Item2.Activity == VolcanoShapes.Active).ToList();
            Assert.IsTrue(active.Any(p => p.f.Centre.Equals(far)), "the volcano with a cave through its flow");
            int closed = 0;
            List<string> open = new();
            foreach ((uint seed, Feature f) in active){
                WorldGenConfig cfg = _configs[seed];
                ushort lava = cfg.Caves.LavaVoxel;
                VolcanoShapes.LavaFlow flow = VolcanoShapes.LavaFlow.OfVolcano(_graph, f, seed);
                using Block block = new(_graph, cfg, Down(f, f.Crater, VolcanoShapes.ChannelLength(f)));
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks)
                    for (int c = 0; c < N * N; c++){
                        DensityProbeResult p = chunk.Value;
                        int2 column = chunk.Key + new int2(c / N, c % N);
                        float2 d = column - f.Centre;
                        int top = p.Heightmap[c];
                        if (top < f.Level - 1 && math.length(d) <= VolcanoShapes.LakeRadius(f) || VolcanoShapes.OpenLava(f, d.x, d.y, math.length(d), ref flow) >= 1f) continue;
                        string at = $"seed {seed} {Name(f)}, ({column.x}, {top}, {column.y})";
                        if (p.Voxels[c * H + top] != lava){
                            open.Add($"{at}: {_ids.Name(p.Voxels[c * H + top])} in the lava");
                            continue;
                        }

                        int y = top;
                        for (; p.Voxels[c * H + y] == lava; y--)
                            foreach (int3 side in Sides){
                                if (side.y != 0) continue;
                                DensityProbeResult n = block.At(column + side.xz, out int nc);
                                if (n != null && y <= n.Heightmap[nc] && n.Voxels[nc * H + y] == 0) open.Add($"{at}: a cave beside it");
                            }

                        if (p.Voxels[c * H + y] == 0) open.Add($"{at}: a cave under it");
                        for (int k = y; k > top - 60; k--)
                            if (p.Voxels[c * H + k] == lava) open.Add($"{at}: a second lava at {k}");
                        while (p.Solid[c * H + y] == 1 && y > top - 2 * VolcanoDress.SealDepth) y--;
                        if (p.Solid[c * H + y] == 2) closed++;
                    }
            }

            TestContext.WriteLine($"{active.Count} active volcanoes, {closed} columns of lava over a cave, {open.Count} open to it");
            Assert.Greater(closed + open.Count, 20, "caves under the channels");
            Assert.IsEmpty(open.Take(5), $"{open.Count} places where the lava lies open to a cave");
        }

        /// <summary>
        ///     The flora thinning (DEC-534): on an active volcano's upper flank no column whose share is 0 keeps a plant, while
        ///     the columns the volcano does not thin keep their rolls.
        /// </summary>
        [Test]
        public unsafe void Flora_NoPlantWhereTheActiveVolcanoIsBare(){
            (uint seed, Feature f) = BiomeWorldReport.Seeds.SelectMany(s => Volcanoes(s).Select(p => (s, p.f))).First(p => p.f.Activity == VolcanoShapes.Active);
            WorldGenConfig cfg = _configs[seed];
            FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
            float rin = f.Crater + VolcanoShapes.Band;
            int bare = 0, thinned = 0, rolled = 0;
            const int off = DensityLayout.FloraRing, side = FloraPass.ProbeGridSide;
            foreach (float2 d in new[]{ f.Dir, -f.Dir, Perp(f.Dir), -Perp(f.Dir) })
            foreach (int2 origin in new[]{ .2f, .45f, .7f }.Select(u => Origin(f.Centre + (int2)math.round(d * (rin + u * (f.ShapeRadius - rin))))).Distinct()){
                using DensityProbeResult p = DensityProbe.RunFlora(_graph, cfg, origin);
                Feature* list = (Feature*)p.Features.GetUnsafeReadOnlyPtr();
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int2 column = origin + new int2(x, z);
                    float keep = FeatureField.FloraKeep(list, p.FeatureCount, types, column.x, column.y);
                    int rule = p.FloraRule[(x + off) * side + z + off];
                    if (rule >= 0) rolled++;
                    if (keep > 0f && keep < 1f) thinned++;
                    if (keep > 0f) continue;
                    bare++;
                    Assert.Less(rule, 0, $"seed {seed} {Name(f)}: a plant at {column}, where the volcano keeps none");
                }
            }

            TestContext.WriteLine($"seed {seed} {Name(f)}: {bare} bare columns, {thinned} thinned, {rolled} with a plant");
            Assert.Greater(bare, 0, "the probe reaches the bare upper flank");
            Assert.Greater(rolled, 0, "plants grow where the volcano keeps them");
        }

        /// <summary>
        ///     The thinning curve (DEC-534, AD-215): 1 off a volcano and on extinct ones; on an active one 1 under weight 0.25
        ///     and 0 over 0.6; on a dormant one 1 under 0.45, 0.3 over 0.75, never rising up the cone.
        /// </summary>
        [Test]
        public void FloraKeep_FollowsTheActivity(){
            foreach ((uint _, Feature f) in OnePerKind()){
                float last = 2f;
                for (float r = 0; r < f.ShapeRadius; r += 2f){
                    float w = VolcanoShapes.Weight(f, r), keep = VolcanoShapes.FloraKeep(f, r);
                    string at = $"{Name(f)} r {r} weight {w:0.000}";
                    switch (f.Activity){
                        case VolcanoShapes.Active:
                            if (w <= VolcanoShapes.ActiveFull) Assert.AreEqual(1f, keep, at);
                            if (w >= VolcanoShapes.ActiveBare) Assert.AreEqual(0f, keep, at);
                            break;
                        case VolcanoShapes.Dormant:
                            if (w <= VolcanoShapes.DormantThinFrom) Assert.AreEqual(1f, keep, at);
                            if (w >= VolcanoShapes.DormantThinTo) Assert.AreEqual(VolcanoShapes.DormantKeep, keep, 1e-6f, at);
                            break;
                        default:
                            Assert.AreEqual(1f, keep, at);
                            break;
                    }

                    // Outward the share never falls.
                    Assert.LessOrEqual(last == 2f ? keep : last, keep + 1e-6f, at);
                    last = keep;
                }
            }
        }

        /// <summary>
        ///     The flow channels of a chunk's list are the same in its neighbours on all four sides and the diagonal: a band of
        ///     columns across each border near an active volcano's channel gets the same ribbon and lava values, bit for bit,
        ///     from either chunk's list.
        /// </summary>
        [Test]
        public unsafe void Borders_AgreeOnTheFlows(){
            (uint seed, Feature f) = BiomeWorldReport.Seeds.SelectMany(s => Volcanoes(s).Select(p => (s, p.f))).First(p => p.f.Activity == VolcanoShapes.Active);
            WorldGenConfig cfg = _configs[seed];
            FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
            int2 oa = Origin(f.Centre + (int2)math.round(f.Dir * (f.Crater + VolcanoShapes.Band + 20f)));
            float* ca = stackalloc float[GraphInputs.Count], cb = stackalloc float[GraphInputs.Count];
            int compared = 0, inFlow = 0;
            using DensityProbeResult pa = DensityProbe.Run(_graph, cfg, oa, DensityChunk.PassP1);
            foreach (int2 n in new[]{ new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1), new int2(1, 1) }){
                using DensityProbeResult pb = DensityProbe.Run(_graph, cfg, oa + n * N, DensityChunk.PassP1);
                for (int x = -LocalFluid.Ring; x < N + LocalFluid.Ring; x++)
                for (int z = -LocalFluid.Ring; z < N + LocalFluid.Ring; z++){
                    float wx = oa.x + x, wz = oa.y + z;
                    FeatureField.Fill((Feature*)pa.Features.GetUnsafeReadOnlyPtr(), pa.FeatureCount, types, wx, wz, ca);
                    FeatureField.Fill((Feature*)pb.Features.GetUnsafeReadOnlyPtr(), pb.FeatureCount, types, wx, wz, cb);
                    for (int k = 0; k < GraphInputs.Count; k++)
                        if (BitConverter.SingleToInt32Bits(ca[k]) != BitConverter.SingleToInt32Bits(cb[k]))
                            Assert.Fail($"seed {seed}: channel {GraphInputs.Names[k]} at ({wx}, {wz}): {ca[k]} from {oa}, {cb[k]} from {oa + n * N}");
                    compared++;
                    if (ca[GraphInputs.Ribbon] < 1f) inFlow++;
                }
            }

            TestContext.WriteLine($"{compared} columns compared, {inFlow} in a flow");
            Assert.Greater(inFlow, 0, "the band crosses a flow");
        }

        /// <summary>The volcanic grounds carry no soil plants (AD-141): Ash, Sulfur, Sulfide, Black sand, Basalt, Tuff and Obsidian are rock.</summary>
        [Test]
        public void VolcanicGrounds_AreRock(){
            WorldGenConfig cfg = _configs[BiomeWorldReport.Seeds[0]];
            foreach (string name in new[]{ "std:Ash", "std:Sulfur", "std:Sulfide", "std:BlackSand", "std:Basalt", "std:Tuff", "std:Obsidian" }){
                int id = _ids.ByName(name);
                Assert.Greater(id, 0, name);
                Assert.AreEqual((byte)Engine.Scripts.VoxelConfig.Data.Voxel.VoxelPlantGround.Rock, cfg.PlantGroundOf((ushort)id), name);
            }
        }

        /// <summary>`locate active_volcano` and its kin find a volcano of that activity (§10.18) on the five seeds.</summary>
        [Test]
        public void Locate_FindsEachActivity(){
            for (int activity = 0; activity < 3; activity++){
                int found = 0;
                foreach (uint seed in BiomeWorldReport.Seeds){
                    if (!FeatureList.FindNearest(_graph, _configs[seed], _type, int2.zero, 20000, out Feature f, -1, false, activity)) continue;
                    Assert.AreEqual(activity, f.Activity, $"seed {seed}");
                    Assert.IsFalse(f.IsMember, $"seed {seed}");
                    found++;
                }

                Assert.Greater(found, 0, $"{Engine.Scripts.World.WorldLocator.VolcanoActivityTargets[activity]} on the five seeds");
            }
        }

        /// <summary>
        ///     The dress report (§10.18 report rows): per activity, on up to two volcanoes of the five seeds along four lines from
        ///     the centre to R, the top blocks and the plant columns per weight band with the mean share the thinning keeps;
        ///     the ground lava of each active volcano's channel. Writes Temp/volcano-dress.txt.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public unsafe void VolcanoDressReport_FiveSeeds(){
            float[] bands ={ 0f, .25f, .45f, .6f, .75f, 1.01f };
            StringBuilder s = new();
            s.AppendLine("Volcano dress report (four lines from the centre to R per volcano; top block shares and plant columns per weight band)");
            foreach (byte activity in new[]{ VolcanoShapes.Active, VolcanoShapes.Dormant, VolcanoShapes.Extinct }){
                foreach ((uint seed, Feature f) in BiomeWorldReport.Seeds.SelectMany(seed => Volcanoes(seed).Select(p => (seed, p.f))).Where(p => p.f.Activity == activity).Take(2)){
                    WorldGenConfig cfg = _configs[seed];
                    (ushort ash, ushort basalt, ushort tuff, ushort lava) = DressIds(cfg);
                    float2[] dirs ={ f.Dir, -f.Dir, Perp(f.Dir), -Perp(f.Dir) };
                    int bandCount = bands.Length - 1;
                    int[] cols = new int[bandCount], ashN = new int[bandCount], rockN = new int[bandCount], meadowN = new int[bandCount], plants = new int[bandCount];
                    ushort meadow = (ushort)_ids.ByName("std:Grass");
                    double[] keepSum = new double[bandCount];
                    int groundLava = 0;
                    float lake = VolcanoShapes.LakeRadius(f);
                    using (Block block = new(_graph, cfg, Lines(f.Centre, dirs, f.ShapeRadius)))
                        foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks){
                            DensityProbeResult p = chunk.Value;
                            for (int x = 0; x < N; x++)
                            for (int z = 0; z < N; z++){
                                int2 column = chunk.Key + new int2(x, z);
                                float r = math.length((float2)(column - f.Centre));
                                if (r >= f.ShapeRadius) continue;
                                int c = x * N + z, top = p.Heightmap[c];
                                if (top < 0 || top + 1 >= H) continue;
                                float2 dd = column - f.Centre;
                                float w = VolcanoShapes.Weight(f, VolcanoShapes.Reach(f, dd.x, dd.y, r));
                                int band = 0;
                                while (band < bandCount - 1 && w >= bands[band + 1]) band++;
                                ushort v = p.Voxels[c * H + top], above = p.Voxels[c * H + top + 1];
                                cols[band]++;
                                keepSum[band] += VolcanoShapes.FloraKeep(f, r);
                                if (v == ash) ashN[band]++;
                                if (v == basalt || v == tuff) rockN[band]++;
                                if (v == meadow) meadowN[band]++;
                                if (v == lava && r > lake) groundLava++;
                                string a = _ids.Name(above);
                                if (above != 0 && above != lava && above != cfg.WaterVoxel && above != cfg.IceVoxel && !a.StartsWith("std:SnowLayer")) plants[band]++;
                            }
                        }

                    s.AppendLine($"seed {seed} {Name(f)} R {f.ShapeRadius}: ground lava {groundLava} columns (channel {VolcanoShapes.ChannelLength(f):0})");
                    for (int b = 0; b < bandCount; b++){
                        if (cols[b] == 0) continue;
                        s.AppendLine(FormattableString.Invariant(
                            $"  weight {bands[b]:0.00}-{math.min(1f, bands[b + 1]):0.00}: {cols[b],6} columns, ash {100.0 * ashN[b] / cols[b],5:0.0} %, basalt/tuff {100.0 * rockN[b] / cols[b],5:0.0} %, meadow {100.0 * meadowN[b] / cols[b],5:0.0} %, plants {100.0 * plants[b] / cols[b],5:0.0} %, mean keep {keepSum[b] / cols[b]:0.00}"));
                    }
                }
            }

            TestContext.WriteLine(s.ToString());
            Directory.CreateDirectory("Temp");
            File.WriteAllText("Temp/volcano-dress.txt", s.ToString());
        }

        /// <summary>
        ///     The volcano report (§10.18, the tuning tool): per seed in the 32 km square the rate per 100 km², the nearest
        ///     volcano from the origin, BaseY, rise and top, variants and activities, lakes and lava lakes (count, area),
        ///     the cinder cones, the share of the square under a volcano's shape, and the spots for the tour. Writes
        ///     Temp/volcano-spots.txt.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public void VolcanoReport_FiveSeeds(){
            CultureInfo inv = CultureInfo.InvariantCulture;
            double area = 2.0 * Half / 1000 * (2.0 * Half / 1000) / 100;
            StringBuilder s = new(), spots = new();
            s.AppendLine("Volcano report (32 km square per seed)");
            foreach (uint seed in BiomeWorldReport.Seeds){
                (Feature f, int index)[] volcanoes = Volcanoes(seed);
                Feature[] list = _lists[seed];
                FeatureList.FindNearest(_graph, _configs[seed], _type, int2.zero, 20000, out Feature nearest);
                float[] baseY = volcanoes.Select(p => p.f.BaseY).OrderBy(v => v).ToArray();
                float[] rise = volcanoes.Select(p => p.f.Top - p.f.BaseY).OrderBy(v => v).ToArray();
                int[] activity = new int[3];
                foreach ((Feature f, int _) in volcanoes) activity[f.Activity]++;
                int water = volcanoes.Count(p => p.f.Fluid == (byte)LocalFluidKind.Water), lava = volcanoes.Count(p => p.f.Fluid == (byte)LocalFluidKind.Lava);
                double waterArea = volcanoes.Where(p => p.f.Fluid == (byte)LocalFluidKind.Water).Sum(p => Math.PI * VolcanoShapes.LakeRadius(p.f) * VolcanoShapes.LakeRadius(p.f));
                double lavaArea = volcanoes.Where(p => p.f.Fluid == (byte)LocalFluidKind.Lava).Sum(p => Math.PI * VolcanoShapes.LakeRadius(p.f) * VolcanoShapes.LakeRadius(p.f));
                double shaped = volcanoes.Sum(p => Math.PI * p.f.ShapeRadius * p.f.ShapeRadius) / (4.0 * Half * Half);
                int cinders = volcanoes.Sum(p => list.Count(m => m.Parent == p.index && m.Type == p.f.Type));
                s.AppendLine(string.Format(inv,
                    "seed {0}: {1} volcanoes = {2:0.00} per 100 km²; nearest from the origin {3:0} blocks ({4}); BaseY {5}; rise {6}; " +
                    "active {7}, dormant {8}, extinct {9}; water lakes {10} ({11:0} m²), lava lakes {12} ({13:0} m²); cinder cones {14}; " +
                    "under a shape {15:0.00} %",
                    seed, volcanoes.Length, volcanoes.Length / area, math.length((float2)nearest.Centre), Name(nearest), Spread(baseY, inv), Spread(rise, inv),
                    activity[VolcanoShapes.Active], activity[VolcanoShapes.Dormant], activity[VolcanoShapes.Extinct], water, waterArea, lava, lavaArea,
                    cinders, 100 * shaped));
                foreach ((Feature f, int _) in volcanoes.OrderBy(p => math.lengthsq((float2)p.f.Centre)))
                    spots.AppendLine(string.Format(inv, "{0} {1} {2} {3} R {4} top {5:0} crater {6:0} depth {7:0} {8}", seed, f.Centre.x, f.Centre.y, Name(f),
                        f.ShapeRadius, f.Top, 2 * f.Crater, f.Depth, f.Fluid == 0 ? "no lake" : $"{(LocalFluidKind)f.Fluid} lake at {f.Level}"));
            }

            s.AppendLine();
            s.AppendLine("Spots (seed x z kind):");
            s.Append(spots);
            TestContext.WriteLine(s.ToString());
            Directory.CreateDirectory("Temp");
            File.WriteAllText("Temp/volcano-spots.txt", s.ToString());
        }

        /// <summary>
        ///     The owner's sheet (§10.18): two volcanoes per activity from the five seeds. Per volcano a
        ///     top view of the built heights round the crater (hill-shaded, contours every 10, water blue, lava orange, ice
        ///     white) and an x-ray cut along x through the centre over the whole list radius (every voxel coloured by
        ///     kind). Writes Temp/volcano-sheet/v&lt;k&gt;-top.png, v&lt;k&gt;-cut.png and spots.txt.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void VolcanoSheet_Report(){
            const string dir = "Temp/volcano-sheet";
            Directory.CreateDirectory(dir);
            List<(uint seed, Feature f)> picked = new();
            foreach (byte activity in new[]{ VolcanoShapes.Active, VolcanoShapes.Dormant, VolcanoShapes.Extinct })
                picked.AddRange(BiomeWorldReport.Seeds.SelectMany(seed => Volcanoes(seed).Select(p => (seed, p.f)))
                    .Where(p => p.f.Activity == activity).Take(2));
            StringBuilder text = new();
            CultureInfo inv = CultureInfo.InvariantCulture;
            for (int k = 0; k < picked.Count; k++){
                (uint seed, Feature f) = picked[k];
                WorldGenConfig cfg = _configs[seed];
                int half = (int)math.min(math.ceil(f.Crater + VolcanoShapes.Band) + 120, 440);
                TopView(cfg, f, half, Path.Combine(dir, $"v{k}-top.png"));
                Cut(cfg, f, Path.Combine(dir, $"v{k}-cut.png"));
                text.AppendLine(string.Format(inv, "v{0}: seed {1} {2}: R {3}, list {4}, base {5:0}, top {6:0}, foot {7:0}, crater {8:0} wide {9:0} deep, notch {10:0}, " +
                                                   "{11}; top view +-{12}; cut along x over the list radius; goto {13} {14} {15}",
                    k, seed, Name(f), f.ShapeRadius, f.Radius, f.BaseY, f.Top, f.Foot, 2 * f.Crater, f.Depth, f.Notch,
                    f.Fluid == 0 ? "no lake" : $"{(LocalFluidKind)f.Fluid} lake at {f.Level}", half, f.Centre.x + (int)(f.Crater + 40), (int)f.Top + 40, f.Centre.y));
            }

            File.WriteAllText(Path.Combine(dir, "spots.txt"), text.ToString());
            TestContext.WriteLine(text.ToString());
        }

        private static readonly UnityEngine.Color32 Sky = new(150, 190, 235, 255), CaveAir = new(20, 20, 20, 255), WaterColour = new(40, 90, 220, 255),
            LavaColour = new(255, 110, 20, 255), IceColour = new(235, 245, 255, 255);

        /// <summary>A voxel's sheet colour: the fluids fixed, every other voxel a muted colour from its name.</summary>
        private UnityEngine.Color32 Colour(in WorldGenConfig cfg, ushort v){
            if (v == cfg.WaterVoxel) return WaterColour;
            if (v == cfg.Caves.LavaVoxel) return LavaColour;
            if (v == cfg.IceVoxel) return IceColour;
            uint h = 2166136261u;
            foreach (char c in _ids.Name(v) ?? "?") h = (h ^ c) * 16777619u;
            return new UnityEngine.Color32((byte)(70 + h % 120), (byte)(70 + (h >> 8) % 120), (byte)(60 + (h >> 16) % 110), 255);
        }

        private void TopView(in WorldGenConfig cfg, in Feature f, int half, string path){
            int side = 2 * half;
            int[] height = new int[side * side];
            UnityEngine.Color32[] fluid = new UnityEngine.Color32[side * side];
            int2 lo = f.Centre - half;
            for (int ox = Origin(lo).x; ox < lo.x + side; ox += N)
            for (int oz = Origin(lo).y; oz < lo.y + side; oz += N){
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, new int2(ox, oz));
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int i = ox + x - lo.x, j = oz + z - lo.y;
                    if (i < 0 || j < 0 || i >= side || j >= side) continue;
                    int c = x * N + z, top = p.Heightmap[c];
                    height[j * side + i] = top;
                    ushort above = top + 1 < H ? p.Voxels[c * H + top + 1] : (ushort)0;
                    if (above == cfg.WaterVoxel || above == cfg.Caves.LavaVoxel || above == cfg.IceVoxel){
                        int y = top + 1;
                        while (y + 1 < H && p.Voxels[c * H + y + 1] != 0) y++;
                        fluid[j * side + i] = Colour(cfg, p.Voxels[c * H + y]);
                    }
                }
            }

            UnityEngine.Color32[] px = new UnityEngine.Color32[side * side];
            for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++){
                int h = height[j * side + i];
                if (fluid[j * side + i].a != 0){
                    px[j * side + i] = fluid[j * side + i];
                    continue;
                }

                int w = height[j * side + math.max(i - 1, 0)], e = height[j * side + math.min(i + 1, side - 1)];
                int s = height[math.max(j - 1, 0) * side + i], n = height[math.min(j + 1, side - 1) * side + i];
                float shade = math.saturate(.6f + .08f * (w - e + s - n));
                bool contour = h / 10 != w / 10 || h / 10 != s / 10;
                byte g = (byte)(contour ? 60 : 90 + 150 * shade);
                px[j * side + i] = new UnityEngine.Color32(g, g, g, 255);
            }

            GeologyReport.WritePng(px, side, side, path);
        }

        private void Cut(in WorldGenConfig cfg, in Feature f, string path){
            int from = f.Centre.x - f.Radius, length = 2 * f.Radius, y0 = math.max(0, (int)f.Foot - 60), y1 = math.min(H, 345);
            int rows = y1 - y0;
            UnityEngine.Color32[] px = new UnityEngine.Color32[length * rows];
            int oz = Origin(f.Centre).y, lz = f.Centre.y - oz;
            for (int ox = Origin(new int2(from, 0)).x; ox < from + length; ox += N){
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, new int2(ox, oz));
                for (int x = 0; x < N; x++){
                    int i = ox + x - from;
                    if (i < 0 || i >= length) continue;
                    int c = x * N + lz, top = p.Heightmap[c];
                    for (int y = y0; y < y1; y++){
                        ushort v = p.Voxels[c * H + y];
                        UnityEngine.Color32 col = v == 0 ? y <= top ? CaveAir : Sky : Colour(cfg, v);
                        // The levels: the top (red), the soft cap 330 and the lake level (dotted).
                        if ((y == (int)f.Top || y == (int)VolcanoShapes.SoftCap || (f.Fluid != 0 && y == f.Level)) && v == 0 && (i & 3) == 0) col = new UnityEngine.Color32(200, 30, 30, 255);
                        px[(y - y0) * length + i] = col;
                    }
                }
            }

            GeologyReport.WritePng(px, length, rows, path);
        }

        private static string Spread(float[] sorted, CultureInfo inv){
            if (sorted.Length == 0) return "-";
            float At(double q) => sorted[(int)math.min(sorted.Length - 1, math.floor(q * sorted.Length))];
            return string.Format(inv, "min {0:0} / p50 {1:0} / max {2:0}", sorted[0], At(.5), sorted[^1]);
        }
    }
}
