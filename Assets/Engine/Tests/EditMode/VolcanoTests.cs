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
    ///     The land volcano (§10.18) on the shipped settings and five seeds: where the list puts it and its height budget
    ///     (DEC-545), the locate range (DEC-315), the rate (DEC-735), the cone's cap and crater, the crater, lava and
    ///     caldera lakes held exactly by their rim (AD-136), no ponds or petrified logs on it, and the chunk borders.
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
            if (f.Variant == VolcanoShapes.Caldera || f.Activity == VolcanoShapes.Dormant) return LocalFluidKind.Water;
            return f.Activity == VolcanoShapes.Active ? LocalFluidKind.Lava : LocalFluidKind.None;
        }

        private static string Name(in Feature f){
            string variant = f.Variant == VolcanoShapes.Caldera ? "caldera" : "strato";
            string activity = f.Activity switch{ VolcanoShapes.Active => "active", VolcanoShapes.Dormant => "dormant", _ => "extinct" };
            return $"{variant} {activity} at {f.Centre}";
        }

        /// <summary>One volcano per variant and activity that the five seeds have, first seed first.</summary>
        private List<(uint seed, Feature f)> OnePerKind(){
            List<(uint, Feature)> picked = new();
            HashSet<int> kinds = new();
            foreach (uint seed in BiomeWorldReport.Seeds)
            foreach ((Feature f, int _) in Volcanoes(seed))
                if (kinds.Add(f.Variant * 3 + f.Activity))
                    picked.Add((seed, f));
            return picked;
        }

        /// <summary>
        ///     Every volcano stands on volcanic ground (AD-73) with BaseY ≤ 240, a rise of at least 80 and a top of at most
        ///     320 (DEC-545); its shape radius is in its variant's range, its foot under its base, its fluid the one its
        ///     variant and activity give (lava only on active volcanoes, water on dormant ones and calderas) at a level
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
                    bool caldera = f.Variant == VolcanoShapes.Caldera;
                    Assert.That(f.ShapeRadius, caldera
                        ? Is.InRange(VolcanoShapes.CalderaRadiusMin, VolcanoShapes.CalderaRadiusMax)
                        : Is.InRange(VolcanoShapes.StratoRadiusMin, VolcanoShapes.StratoRadiusMax), at);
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
                        if (list[i].Parent != index) continue;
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
            Assert.LessOrEqual(row.ListRadiusScale * VolcanoShapes.CalderaRadiusMax + row.ListRadiusAdd, row.RadiusMax);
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
                    Assert.IsFalse(parent.IsMember);
                    Assert.AreEqual(chunk[i].Type, parent.Type);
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
                bool caldera = f.Variant == VolcanoShapes.Caldera;
                int floor = int.MaxValue, crest = int.MinValue, highest = int.MinValue;
                for (int x = -reach; x <= reach; x++){
                    DensityProbeResult p = block.At(f.Centre + new int2(x, 0), out int c);
                    int top = p.Heightmap[c];
                    float r = math.abs(x);
                    // The caldera's young cone stands in its middle fifth.
                    bool floorZone = caldera ? r >= .25f * f.Crater && r <= .9f * f.Crater : r <= .5f * f.Crater;
                    if (floorZone) floor = math.min(floor, top);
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
        ///     The crater, lava and caldera lakes (AD-136): inside the lake every terrain-air voxel below the level holds
        ///     the fluid (lava never freezes), no fluid voxel touches terrain or cave air, and the built rim around the lake
        ///     stands at least at the level. Small craters are probed whole, calderas on cuts through both rims.
        /// </summary>
        [Test]
        public void Lakes_AreHeldExactlyByTheirRim(){
            List<(uint seed, Feature f)> lakes = new();
            foreach (LocalFluidKind kind in new[]{ LocalFluidKind.Lava, LocalFluidKind.Water }){
                foreach (bool caldera in new[]{ false, true }){
                    (uint seed, Feature f)? found = null;
                    foreach (uint seed in BiomeWorldReport.Seeds){
                        foreach ((Feature f, int _) in Volcanoes(seed))
                            if (f.Fluid == (byte)kind && (f.Variant == VolcanoShapes.Caldera) == caldera){
                                found = (seed, f);
                                break;
                            }

                        if (found != null) break;
                    }

                    if (found != null) lakes.Add(found.Value);
                }
            }

            Assert.IsTrue(lakes.Any(l => l.f.Fluid == (byte)LocalFluidKind.Lava), "a lava lake on the five seeds");
            Assert.IsTrue(lakes.Any(l => l.f.Fluid == (byte)LocalFluidKind.Water), "a water lake on the five seeds");
            foreach ((uint seed, Feature f) in lakes){
                WorldGenConfig cfg = _configs[seed];
                string at = $"seed {seed} {Name(f)}, level {f.Level}";
                float radius = VolcanoShapes.LakeRadius(f);
                int reach = (int)math.ceil(radius) + 4;
                IEnumerable<int2> chunks = f.Variant == VolcanoShapes.Caldera
                    ? Strip(f.Centre, reach - 40, reach, 1).Concat(Strip(f.Centre, -reach, -reach + 40, 1)).Append(Origin(f.Centre)).Concat(Along(f.Centre, f.Dir, reach - 40, reach))
                    : Enumerable.Range(0, (2 * reach / N + 2) * (2 * reach / N + 2))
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
                                Assert.GreaterOrEqual(p.Heightmap[c], f.Level, $"{at}: the rim at {column} is lower than the lake");
                            }

                            continue;
                        }

                        for (int y = 0; y < f.Level; y++){
                            int i = c * H + y;
                            if (p.Solid[i] != 0) continue;
                            ushort v = p.Voxels[i];
                            if (isLava ? v != lava : v != water && v != ice) Assert.Fail($"{at}: ({column.x}, {y}, {column.y}) holds {v} under the level");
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
        ///     Around a lava volcano and a crater or caldera lake, each chunk and its neighbours on all four sides and the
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
                int calderas = volcanoes.Count(p => p.f.Variant == VolcanoShapes.Caldera);
                int[] activity = new int[3];
                foreach ((Feature f, int _) in volcanoes) activity[f.Activity]++;
                int water = volcanoes.Count(p => p.f.Fluid == (byte)LocalFluidKind.Water), lava = volcanoes.Count(p => p.f.Fluid == (byte)LocalFluidKind.Lava);
                double waterArea = volcanoes.Where(p => p.f.Fluid == (byte)LocalFluidKind.Water).Sum(p => Math.PI * VolcanoShapes.LakeRadius(p.f) * VolcanoShapes.LakeRadius(p.f));
                double lavaArea = volcanoes.Where(p => p.f.Fluid == (byte)LocalFluidKind.Lava).Sum(p => Math.PI * VolcanoShapes.LakeRadius(p.f) * VolcanoShapes.LakeRadius(p.f));
                double shaped = volcanoes.Sum(p => Math.PI * p.f.ShapeRadius * p.f.ShapeRadius) / (4.0 * Half * Half);
                int cinders = volcanoes.Sum(p => list.Count(m => m.Parent == p.index));
                s.AppendLine(string.Format(inv,
                    "seed {0}: {1} volcanoes = {2:0.00} per 100 km²; nearest from the origin {3:0} blocks ({4}); BaseY {5}; rise {6}; " +
                    "calderas {7}, active {8}, dormant {9}, extinct {10}; water lakes {11} ({12:0} m²), lava lakes {13} ({14:0} m²); cinder cones {15}; " +
                    "under a shape {16:0.00} %",
                    seed, volcanoes.Length, volcanoes.Length / area, math.length((float2)nearest.Centre), Name(nearest), Spread(baseY, inv), Spread(rise, inv),
                    calderas, activity[VolcanoShapes.Active], activity[VolcanoShapes.Dormant], activity[VolcanoShapes.Extinct], water, waterArea, lava, lavaArea,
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
        ///     The owner's sheet (§10.18): two volcanoes per activity, one a caldera, from the five seeds. Per volcano a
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
                    .Where(p => p.f.Activity == activity && p.f.Variant == VolcanoShapes.Strato).Take(2));
            (uint seed, Feature f)? caldera = BiomeWorldReport.Seeds.SelectMany(seed => Volcanoes(seed).Select(p => (seed, p.f)))
                .Cast<(uint, Feature)?>().FirstOrDefault(p => p.Value.Item2.Variant == VolcanoShapes.Caldera);
            if (caldera != null) picked[picked.Count - 1] = caldera.Value;
            StringBuilder text = new();
            CultureInfo inv = CultureInfo.InvariantCulture;
            for (int k = 0; k < picked.Count; k++){
                (uint seed, Feature f) = picked[k];
                WorldGenConfig cfg = _configs[seed];
                int half = (int)math.min(math.ceil(f.Crater + VolcanoShapes.Band) + 120, 440);
                TopView(cfg, f, half, Path.Combine(dir, $"v{k}-top.png"));
                Cut(cfg, f, Path.Combine(dir, $"v{k}-cut.png"));
                text.AppendLine(string.Format(inv, "v{0}: seed {1} {2}: R {3}, list {4}, base {5:0}, top {6:0}, foot {7:0}, crater {8:0} wide {9:0} deep, notch {10:0}, " +
                                                   "young {11:0}, {12}; top view +-{13}; cut along x over the list radius; goto {14} {15} {16}",
                    k, seed, Name(f), f.ShapeRadius, f.Radius, f.BaseY, f.Top, f.Foot, 2 * f.Crater, f.Depth, f.Notch, f.Young,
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
