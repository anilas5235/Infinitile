using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The volcanoes' surface dress (§10.18) on the shipped settings and seed: each chunk is built with the dress and
    ///     without it, so what the dress did is what differs. Scoria on the cinder cones, magma and glowing crust only near
    ///     the lava of active volcanoes, columns on the plugs and the warm islands' rocky headlands, which only build up.
    /// </summary>
    [Category(TestAreas.Geology)]
    public class VolcanoDressTests{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Half the side of the square searched: the shipped seed's nearest warm islands lie 27 km out.</summary>
        private const int Half = 32000;

        private const uint Seed = 1337;

        private CompiledNoiseGraph _graph;
        private FixtureVoxelIds _ids;
        private WorldGenConfig _on, _off;
        private Feature[] _list;
        private int _volcano, _plug, _hotspot;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsNotNull(shipped);
            _ids = new FixtureVoxelIds();
            WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)Seed, _ids.Id, Allocator.Persistent);
            cfg.Seed = Seed;
            DensityFixture.UseShippedSurface(ref cfg, _graph);
            _on = cfg;
            // A copy that shares the arrays: only _on is disposed.
            _off = cfg;
            _off.VolcanoDress = default;
            _volcano = cfg.Features.TypeIndex("volcano");
            _plug = cfg.Features.TypeIndex("plug");
            _hotspot = cfg.Features.TypeIndex("hotspot");
            _list = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1));
        }

        [OneTimeTearDown]
        public void TearDown(){
            _on.Dispose();
            _graph?.Dispose();
        }

        private Feature[] Of(int type, Func<Feature, bool> keep){
            return _list.Where(f => f.Type == type && f.ShapeRadius > 0 && math.all(math.abs(f.Centre) < Half) && keep(f))
                .OrderBy(f => math.lengthsq((float2)f.Centre)).ToArray();
        }

        /// <summary>The first <paramref name="most" /> features of <paramref name="type" /> that <paramref name="keep" /> takes, by their distance from the origin; the test fails when there is none.</summary>
        private Feature[] Some(int type, int most, Func<Feature, bool> keep){
            Feature[] found = Of(type, keep).Take(most).ToArray();
            Assert.Greater(found.Length, 0, "no feature to look at");
            return found;
        }

        /// <summary>The origins of the chunks a square of half side <paramref name="reach" /> round the centre of <paramref name="f" /> touches.</summary>
        private static IEnumerable<int2> Around(Feature f, int reach){
            int2 lo = (int2)math.floor((float2)(f.Centre - reach) / N), hi = (int2)math.floor((float2)(f.Centre + reach) / N);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++)
                yield return new int2(x, z) * N;
        }

        /// <summary>Calls <paramref name="see" /> with both builds, the column's world place and index, for every column round <paramref name="f" />.</summary>
        private void Compare(Feature f, int reach, Action<DensityProbeResult, DensityProbeResult, int2, int> see){
            // Without the cave decor: it hangs on the rock, so it differs wherever the dress does.
            WorldGenConfig with = _on, without = _off;
            with.Caves.Decor.Enabled = without.Caves.Decor.Enabled = false;
            foreach ((DensityProbeResult on, DensityProbeResult off) in Probes.Pairs(_graph, with, without, Around(f, reach)))
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                    see(on, off, on.Origin + new int2(x, z), x * N + z);
        }


        /// <summary>
        ///     A sea island is no round plate: its coast comes in and out in bays and headlands, and its bays lie nearer the
        ///     centre than its headlands. Its columns stand only at some stretches of the coast.
        /// </summary>
        [Test]
        public void SeaIslands_HaveBaysAndHeadlands_AndColumnsOnlyAtSome(){
            int seen = 0, withColumns = 0;
            foreach (Feature f in Of(_hotspot, v => v.Variant != IslandShapes.Guyot && v.ShapeRadius >= IslandCoast.SmallIsland).Take(12)){
                IslandCoast coast = IslandCoast.Of(f);
                const int steps = 180;
                float least = float.MaxValue, most = 0f;
                int turns = 0, columns = 0, last = 0;
                float before = 0f;
                for (int i = 0; i <= steps; i++){
                    float a = 2f * math.PI * i / steps, r = f.ShapeRadius * IslandShapes.CoastEnd;
                    float2 u = new(math.cos(a), math.sin(a));
                    while (r > 1f && coast.Distance(u.x * r, u.y * r, r, out _) > f.ShapeRadius) r -= .5f;
                    least = math.min(least, r);
                    most = math.max(most, r);
                    int way = i == 0 || math.abs(r - before) < 1f ? 0 : r > before ? 1 : -1;
                    if (way != 0 && last != 0 && way != last) turns++;
                    if (way != 0) last = way;
                    before = r;
                    if (VolcanoDress.FieldBare(f, (int)math.floor(f.Centre.x + u.x * r), (int)math.floor(f.Centre.y + u.y * r))) columns++;
                }

                seen++;
                if (columns > 0) withColumns++;
                TestContext.WriteLine($"island at {f.Centre}, R {f.ShapeRadius}: coast {least:0}..{most:0}, {turns} turns, columns on {100f * columns / steps:0} % of it");
                Assert.Less(most, f.ShapeRadius * IslandShapes.CoastEnd - .4f, "the coast stays inside its bound");
                Assert.Greater(most, least * 1.25f, "bays and headlands");
                Assert.GreaterOrEqual(turns, 6, "the coast goes in and out");
                Assert.Less(columns, steps / 2, "columns only at some stretches");
            }

            Assert.Greater(seen, 4);
            Assert.Greater(withColumns, seen / 2);
        }

        /// <summary>The ice patches of a cold island go down past its steps' faces, so no black rock shows between two of them.</summary>
        [Test]
        public void ColdIslands_HaveNoBlackLineUnderTheirIce(){
            int ice = 0, black = 0;
            foreach (Feature f in Of(_hotspot, v => v.Variant != IslandShapes.Guyot && v.ShapeRadius >= IslandCoast.SmallIsland).Take(12))
                foreach (int2 origin in Around(f, f.ShapeRadius)){
                    using DensityProbeResult on = DensityProbe.Run(_graph, _on, origin);
                    for (int c = 0; c < N * N; c++){
                        int top = on.Heightmap[c];
                        if (top <= 131 || on.Voxels[c * H + top] != _on.IceVoxel) continue;
                        ice++;
                        if (on.Voxels[c * H + top - 1] == _on.VolcanoBody.Rock) black++;
                    }
                }

            TestContext.WriteLine($"{ice} ice tops, {black} with the cone rock right under them");
            Assert.Greater(ice, 200);
            Assert.LessOrEqual(black, ice / 100);
        }

        /// <summary>A young island has no pale sand and no bare grey stone, and its black summit is one piece round the pit: no level black patches farther out.</summary>
        [Test]
        public void YoungIslands_HaveNoPaleGround_AndNoBlackPatches(){
            int pale = _ids.ByName("std:Sand"), stone = _ids.ByName("std:Stone");
            foreach (Feature f in Some(_hotspot, 5, v => v.Variant == IslandShapes.Shield && v.ShapeRadius >= IslandCoast.SmallIsland && !IslandShapes.HasFlow(v))){
                IslandCoast coast = IslandCoast.Of(f);
                int land = 0, far = 0, patches = 0;
                float summit = f.Crater + IslandShapes.PitBand + .45f * f.ShapeRadius;
                foreach (int2 origin in Around(f, (int)math.ceil(IslandShapes.CoastEnd * f.ShapeRadius))){
                    using DensityProbeResult on = DensityProbe.Run(_graph, _on, origin);
                    for (int x = 1; x < N - 1; x++)
                    for (int z = 1; z < N - 1; z++){
                        int c = x * N + z, top = on.Heightmap[c];
                        float2 d = origin + new int2(x, z) - f.Centre;
                        float r = math.length(d);
                        if (top < 126) continue;
                        // Past R only the headlands are the island's.
                        if (r > f.ShapeRadius){
                            if (coast.Distance(d.x, d.y, r, out _) > f.ShapeRadius) continue;
                            far++;
                        }

                        land++;
                        ushort v = on.Voxels[c * H + top];
                        Assert.AreNotEqual(pale, v, $"pale sand at {origin + new int2(x, z)}, y {top}, on the island at {f.Centre}");
                        Assert.AreNotEqual(stone, v, $"grey stone at {origin + new int2(x, z)}, y {top}, on the island at {f.Centre}");
                        bool level = on.Heightmap[c - 1] == top && on.Heightmap[c + 1] == top && on.Heightmap[c - N] == top && on.Heightmap[c + N] == top;
                        if (level && top > 131 && r > summit && v == _on.VolcanoBody.Rock) patches++;
                    }
                }

                TestContext.WriteLine($"island at {f.Centre}, R {f.ShapeRadius}: {land} columns of land, {far} of them past R, {patches} level black ones off the summit");
                Assert.Greater(land, 500);
                Assert.LessOrEqual(patches, land / 100);
            }
        }

        /// <summary>The black sea floor before a young island is black on the sides of its steps too, down to two blocks.</summary>
        [Test]
        public void YoungIslands_BlackSeaFloor_HasNoPaleSteps(){
            ushort black = (ushort)_ids.ByName("std:BlackSand");
            foreach (Feature f in Some(_hotspot, 3, v => v.Variant == IslandShapes.Shield && v.ShapeRadius >= IslandCoast.SmallIsland)){
                int steps = 0;
                Dictionary<ushort, int> other = new();
                foreach (int2 origin in Around(f, (int)(1.3f * f.ShapeRadius))){
                    using DensityProbeResult on = DensityProbe.Run(_graph, _on, origin);
                    for (int x = 1; x < N - 1; x++)
                    for (int z = 1; z < N - 1; z++){
                        int c = x * N + z, top = on.Heightmap[c];
                        if (top is >= 125 or < 116 || on.Voxels[c * H + top] != black) continue;
                        int low = math.min(math.min(on.Heightmap[c - 1], on.Heightmap[c + 1]), math.min(on.Heightmap[c - N], on.Heightmap[c + N]));
                        if (low > top - 2) continue;
                        steps++;
                        ushort v = on.Voxels[c * H + top - 1];
                        if (v != black && v != _on.VolcanoBody.Rock && v != _on.VolcanoDress.Columns) other[v] = other.GetValueOrDefault(v) + 1;
                    }
                }

                TestContext.WriteLine($"island at {f.Centre}, R {f.ShapeRadius}: {steps} steps in the black sea floor, other blocks in them: {string.Join(", ", other.Select(o => $"{o.Key} x {o.Value}"))}");
                Assert.Greater(steps, 20);
                Assert.IsEmpty(other);
            }
        }
        /// <summary>
        ///     The cone rock turns the cave dressing's voxels in a cone back to rock, scoria, magma and glowing basalt too: the
        ///     volcanoes' own dress comes after it. Only columnar basalt stays, and none of them is foreign rock.
        /// </summary>
        [Test]
        public void ConeRock_TakesTheCaveDressBack(){
            VolcanoDressConfig d = _on.VolcanoDress;
            ushort[] taken ={ d.Scoria, d.DarkScoria, d.Magma, d.Glow }, own = taken.Append(d.Columns).ToArray();
            ushort control = _on.Caves.PoolClay;
            Assert.AreNotEqual(0, control);
            CaveConfig caves = _on.Caves;
            Assert.IsTrue(caves.Dressing);
            using NativeArray<CaveDressDef> rows = new(own.Select(v => new CaveDressDef{ Voxel = v }).ToArray(), Allocator.Temp);
            caves.DressRows = rows;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            VolcanoBodyConfig body = VolcanoBodyConfig.Create(shipped.Volcano, d, caves, _on.Strata, _ids.Id, Allocator.Temp, _on.Biomes);
            foreach (ushort v in taken.Concat(new[]{ control, caves.PoolIce, caves.RimstoneVoxel, caves.SinterVoxel }))
                Assert.IsTrue(v != 0 && v < body.Dressed.Length && body.Dressed[v] == 1, $"{_ids.Name(v)} goes in a cone");
            foreach (ushort v in own){
                Assert.AreNotEqual(0, v);
                Assert.IsTrue(v >= body.Foreign.Length || body.Foreign[v] == 0, $"{_ids.Name(v)} is no foreign rock");
            }

            Assert.IsTrue(d.Columns >= body.Dressed.Length || body.Dressed[d.Columns] == 0, "columnar basalt stays as a cave's voxel");
            body.Dispose();
        }

        [Test]
        public void Settings_CarryTheDress(){
            VolcanoDressConfig d = _on.VolcanoDress;
            Assert.AreEqual(_ids.ByName("std:Scoria"), d.Scoria);
            Assert.AreEqual(_ids.ByName("std:ScoriaDark"), d.DarkScoria);
            Assert.AreEqual(_ids.ByName("std:Magma"), d.Magma);
            Assert.AreEqual(_ids.ByName("std:BasaltGlowing"), d.Glow);
            Assert.AreEqual(_ids.ByName("std:BasaltColumnar"), d.Columns);
        }

        /// <summary>A cinder cone is dark scoria under a red cap with a few broad lanes of black basalt, on the columns <see cref="VolcanoDress.CinderBare" /> names and no plants there; no single blocks.</summary>
        [TestCase(VolcanoShapes.Active)]
        [TestCase(VolcanoShapes.Dormant)]
        public void CinderCones_AreDarkUnderARedCap(byte activity){
            foreach (Feature f in Some(_volcano, 3, v => v.IsMember && v.Activity == activity)){
                int bare = 0, scoria = 0, red = 0;
                HashSet<int2> basalt = new();
                Compare(f, f.ShapeRadius, (on, off, column, c) => {
                    float2 d = column - f.Centre;
                    int top = on.Heightmap[c];
                    Assert.AreEqual(off.Heightmap[c], top, $"the dress moved the ground at {column}");
                    if (top < 1 || math.length(d) >= f.ShapeRadius || !VolcanoDress.CinderBare(f, d.x, d.y)) return;
                    ushort v = on.Voxels[c * H + top];
                    // A cave's mouth.
                    if (v == 0) return;
                    bare++;
                    if (v == _on.VolcanoDress.DarkScoria) scoria++;
                    else if (v == _on.VolcanoDress.Scoria){
                        red++;
                        Assert.LessOrEqual(math.length(d), (VolcanoDress.Cap + VolcanoDress.CapSwing / 2f) * f.ShapeRadius, $"red on the flank at {column}");
                    }
                    else if (v == _on.VolcanoBody.Rock) basalt.Add(column);
                });
                int single = basalt.Count(p => !basalt.Contains(p + new int2(1, 0)) && !basalt.Contains(p - new int2(1, 0)) && !basalt.Contains(p + new int2(0, 1)) && !basalt.Contains(p - new int2(0, 1)));
                TestContext.WriteLine($"cinder cone at {f.Centre}, R {f.ShapeRadius}, activity {activity}: {bare} bare columns, {scoria} dark scoria, {red} red, {basalt.Count} basalt, {single} of them single");
                Assert.Greater(bare, 300);
                Assert.GreaterOrEqual(scoria + red + basalt.Count, bare * 95 / 100);
                Assert.GreaterOrEqual(scoria, bare * 6 / 10, "dark scoria is the cone's main ground");
                Assert.That(red, Is.InRange(bare / 50, bare * 3 / 10), "the red cap is small");
                Assert.Greater(basalt.Count, bare / 25, "a lane of basalt");
                Assert.LessOrEqual(single, bare / 100, "no speckle");
            }
        }

        /// <summary>Magma lies right at the lava lake and channel of an active volcano and glowing crust a little farther out, none far from the lava.</summary>
        [Test]
        public void ActiveVolcano_GlowsAtItsLava(){
            Feature f = Of(_volcano, v => !v.IsMember && v.Activity == VolcanoShapes.Active && v.Fluid == (byte)LocalFluidKind.Lava).First();
            List<int2> lava = new(), magma = new(), glow = new();
            Compare(f, (int)f.Crater + 40, (on, off, column, c) => {
                bool wet = false, hot = false, warm = false;
                for (int y = math.max(0, on.Heightmap[c] - 4); y < math.min(H, on.Heightmap[c] + 24); y++){
                    ushort v = on.Voxels[c * H + y];
                    wet |= v == _on.Caves.LavaVoxel;
                    if (v == off.Voxels[c * H + y]) continue;
                    hot |= v == _on.VolcanoDress.Magma;
                    warm |= v == _on.VolcanoDress.Glow;
                }

                if (wet) lava.Add(column);
                if (hot) magma.Add(column);
                if (warm) glow.Add(column);
            });
            float Far(List<int2> of, out float mean){
                float[] d = of.Select(o => lava.Min(l => math.distance(o, l))).ToArray();
                mean = d.Average();
                return d.Max();
            }

            Assert.Greater(magma.Count, 40);
            Assert.Greater(glow.Count, 40);
            float magmaFar = Far(magma, out float magmaMean), glowFar = Far(glow, out float glowMean);
            TestContext.WriteLine($"active volcano at {f.Centre}: {lava.Count} lava, {magma.Count} magma columns to {magmaFar:0.0} (mean {magmaMean:0.0}), {glow.Count} glowing to {glowFar:0.0} (mean {glowMean:0.0})");
            Assert.LessOrEqual(magmaFar, VolcanoDress.MagmaMax + 4f);
            Assert.LessOrEqual(glowFar, VolcanoDress.GlowReach + 4f);
            Assert.Less(magmaMean, glowMean);
        }

        [Test]
        public void ActiveShield_GlowsAtItsLavaAndOnItsFlow(){
            Feature f = Of(_hotspot, v => v.Variant == IslandShapes.Shield && v.Fluid == (byte)LocalFluidKind.Lava).First();
            (int magma, int glow) = Heat(f, (int)(f.ShapeRadius * IslandShapes.LiftEnd));
            TestContext.WriteLine($"shield at {f.Centre}: {magma} magma, {glow} glowing crust");
            Assert.Greater(magma, 5);
            Assert.Greater(glow, 20);
        }

        /// <summary>The flow covers the beach sand and the snow: it runs as lava rock into the sea.</summary>
        [Test]
        public void ActiveShield_FlowReachesTheSea(){
            foreach (Feature f in Some(_hotspot, 2, h => IslandShapes.HasFlow(h) && h.Fluid == (byte)LocalFluidKind.Lava)) FlowReachesTheSea(f);
        }

        private void FlowReachesTheSea(Feature f){
            HashSet<ushort> lava = new(){ _on.VolcanoBody.Rock, _on.VolcanoDress.Glow, _on.VolcanoDress.Magma, _on.Caves.LavaVoxel };
            int flow = 0, covered = 0, beach = 0, open = 0;
            Compare(f, (int)(IslandShapes.LiftEnd * f.ShapeRadius), (on, off, column, c) => {
                float2 d = (float2)(column - f.Centre);
                float r = math.length(d);
                if (on.Heightmap[c] > 0 && on.Voxels[c * H + on.Heightmap[c]] == _on.Caves.LavaVoxel) open++;
                if (r < f.Crater + 8f || on.Heightmap[c] < IslandShapes.Sea || IslandShapes.Flows(f, d.x, d.y, r, out _) >= 1f) return;
                flow++;
                if (on.Heightmap[c] < IslandShapes.Sea + 3) beach++;
                if (lava.Contains(on.Voxels[c * H + on.Heightmap[c]])) covered++;
            });
            TestContext.WriteLine($"flow at {f.Centre}: {flow} columns, {beach} of them low, {covered} of lava rock, {open} of open lava");
            Assert.Greater(beach, 5, "the flow comes down to the water");
            Assert.Greater(open, 20, "open lava runs out of the lake over the ground");
            Assert.AreEqual(flow, covered);
        }

        /// <summary>Neither a dormant nor an extinct volcano has any glow.</summary>
        [TestCase(VolcanoShapes.Dormant)]
        [TestCase(VolcanoShapes.Extinct)]
        public void QuietVolcano_HasNoGlow(byte activity){
            Feature f = Of(_volcano, v => !v.IsMember && v.Activity == activity).First();
            Assert.AreEqual((0, 0), Heat(f, (int)f.Crater + 40, (int)f.BaseY), $"glow on the quiet volcano at {f.Centre}");
        }

        /// <summary>
        ///     The magma chamber of an active or dormant volcano and the active pipe lie in a crust: magma and glowing crust mixed at
        ///     the lava, then basalt with a little obsidian; it reaches no farther than <see cref="VolcanoDress.CrustMax" /> and a
        ///     block, no lava changes, and an extinct volcano has none.
        /// </summary>
        [TestCase(VolcanoShapes.Active)]
        [TestCase(VolcanoShapes.Dormant)]
        [TestCase(VolcanoShapes.Extinct)]
        public void Chamber_LiesInItsCrust(byte activity){
            Feature f = Of(_volcano, v => !v.IsMember && v.Activity == activity).First();
            VolcanoUnderground.Chamber ch = VolcanoUnderground.ChamberOf(f);
            VolcanoUnderground.Pipe pipe = VolcanoUnderground.PipeOf(f);
            Dictionary<ushort, int> near = new(), far = new(), shaft = new();
            int bare = 0, touching = 0;
            // Of the unchanged voxels only those round the chamber count.
            int low = math.max(1, (int)(ch.Centre.y - ch.HalfHeight) - 3), high = math.min((int)f.BaseY, (int)(ch.Centre.y + ch.HalfHeight) + 4);
            Compare(f, (int)ch.HalfWidth + 9, (on, off, column, c) => {
                bool same = Probes.SameVoxels(on, c, off, c);
                if (same && math.distance((float2)column + .5f, ch.Centre.xz) > ch.HalfWidth + 2f) return;
                for (int y = same ? low : 1; y < (same ? high : (int)f.BaseY); y++){
                    ushort v = on.Voxels[c * H + y], was = off.Voxels[c * H + y];
                    if (v == was && (y < low || y >= high)) continue;
                    float3 at = new(column.x + .5f, y + .5f, column.y + .5f);
                    bool shell = VolcanoUnderground.HasChamber(f) && ch.Value(at) >= 1f && ch.Grown(at, 1f) < 1f;
                    if (shell && was != 0 && was != _on.Caves.LavaVoxel){
                        touching++;
                        if (v == was && v != _on.VolcanoBody.Rock) bare++;
                    }

                    if (v == was) continue;
                    if (was == _on.Caves.LavaVoxel) Assert.Fail($"lava changed at {column}, y {y}");
                    if (was == 0) Assert.Fail($"a cave was filled at {column}, y {y}");
                    bool atChamber = VolcanoUnderground.HasChamber(f) && ch.Grown(at, VolcanoDress.CrustMax + 2f) < 1f;
                    float beside = math.distance((float2)column, pipe.Axis(y)) - pipe.RadiusAt(y);
                    bool atPipe = VolcanoUnderground.HasLavaPipe(f) && y >= pipe.Lowest && beside <= VolcanoDress.CrustMax;
                    if (!atChamber && !atPipe) Assert.Fail($"{_ids.Name(v)} far from the lava at {column}, y {y}");
                    Dictionary<ushort, int> to = !atChamber ? shaft : ch.Grown(at, 2f) < 1f ? near : far;
                    to[v] = to.GetValueOrDefault(v) + 1;
                }
            });
            string Said(Dictionary<ushort, int> of) => string.Join(", ", of.Select(p => $"{_ids.Name(p.Key)} {p.Value}"));
            TestContext.WriteLine($"activity {activity} at {f.Centre}, chamber {2 * ch.HalfWidth:0} x {2 * ch.HalfHeight:0}: at the lava {Said(near)}; farther {Said(far)}; at the pipe {Said(shaft)}; {bare} of {touching} rock voxels at the lava unchanged");
            if (activity == VolcanoShapes.Extinct){
                Assert.IsEmpty(near);
                Assert.IsEmpty(far);
                Assert.IsEmpty(shaft);
                return;
            }

            VolcanoDressConfig d = _on.VolcanoDress;
            int all = near.Values.Sum();
            Assert.Greater(near.GetValueOrDefault(d.Magma), all / 5);
            Assert.Greater(near.GetValueOrDefault(d.Glow), all / 5);
            Assert.Greater(far.GetValueOrDefault(_on.VolcanoBody.Rock), far.Values.Sum() / 2);
            Assert.That(far.GetValueOrDefault(_on.VolcanoBody.Obsidian), Is.InRange(1, far.Values.Sum() / 8));
            Assert.Less(bare, touching / 20, "the crust closes round the lava");
            if (activity == VolcanoShapes.Active) Assert.Greater(shaft.GetValueOrDefault(d.Magma) + shaft.GetValueOrDefault(d.Glow), 100, "the pipe glows");
        }

        /// <summary>The magma and glowing crust the dress wrote round <paramref name="f" />; the caves' own are the same in both builds.</summary>
        private (int magma, int glow) Heat(Feature f, int reach, int from = 100){
            int magma = 0, glow = 0;
            Compare(f, reach, (on, off, column, c) => {
                for (int i = c * H + from; i < (c + 1) * H; i++){
                    ushort v = on.Voxels[i];
                    if (v == 0 || v == off.Voxels[i]) continue;
                    if (v == _on.VolcanoDress.Magma) magma++;
                    else if (v == _on.VolcanoDress.Glow) glow++;
                    if (off.Voxels[i] == _on.Caves.LavaVoxel) Assert.Fail($"the dress wrote over lava at {column}, y {i - c * H}");
                }
            });
            return (magma, glow);
        }

        /// <summary>
        ///     The column fields only build up, only where <see cref="VolcanoDress.FieldBare" /> keeps the plants off, and in
        ///     whole columns with no gap under their top; the island's coast shows columns, and they run on under the sea.
        /// </summary>
        [TestCase(IslandShapes.Shield)]
        [TestCase(IslandShapes.Forested)]
        public void ColumnFields_OnlyBuildUp_AndKeepPlantsOff(byte age){
            // A neighbouring island's field may lie in the same chunks.
            Feature[] found = Of(_hotspot, v => v.Variant == age), islands = Of(_hotspot, _ => true);
            int raised = 0, columns = 0, seen = 0;
            foreach (Feature f in found){
                raised = columns = 0;
                List<int2> wet = new(), dry = new();
                HashSet<int> heights = new();
                Compare(f, (int)VolcanoDress.FieldReach(f) + 2, (on, off, column, c) => {
                    int top = on.Heightmap[c], before = off.Heightmap[c];
                    if (top < before) Assert.Fail($"the dress dug at {column}");
                    if (top >= 1 && on.Voxels[c * H + top] == _on.VolcanoDress.Columns) columns++;
                    if (top >= (int)IslandShapes.Sea - 1) dry.Add(column);
                    if (top == before) return;
                    if (top < (int)IslandShapes.Sea - 1 && VolcanoDress.FieldBare(f, column.x, column.y)) wet.Add(column);
                    raised++;
                    heights.Add(top);
                    if (before >= (int)IslandShapes.Sea - 1 && top - before > VolcanoDress.FieldRise) Assert.Fail($"the cliff stands {top - before} high out of the land at {column}");
                    if (!islands.Any(i => VolcanoDress.FieldBare(i, column.x, column.y))) Assert.Fail($"plants may stand on the raised column at {column}");
                    for (int y = before + 1; y <= top; y++)
                        if (on.Solid[c * H + y] != 1) Assert.Fail($"a gap in the column at {column}, y {y}");
                });
                // The nearest dry column to a wet one has a neighbour that is not dry.
                HashSet<int2> land = new(dry);
                int2[] edge = dry.Where(l => !land.Contains(l + new int2(1, 0)) || !land.Contains(l - new int2(1, 0)) || !land.Contains(l + new int2(0, 1)) || !land.Contains(l - new int2(0, 1))).ToArray();
                List<float> shore = wet.Select(w => edge.Min(l => math.distance(l, w))).OrderBy(d => d).ToList();
                float far = shore.Count == 0 ? 0f : shore[shore.Count * 19 / 20];
                TestContext.WriteLine($"{(age == IslandShapes.Shield ? "shield" : "forested")} at {f.Centre}, R {f.ShapeRadius}: {raised} raised columns on {heights.Count} heights, {columns} column tops, {wet.Count} raised under water, most out to {far:0} blocks off the shore, all to {shore.LastOrDefault():0}");
                if (raised == 0) continue; // A cold island has none.
                Assert.Greater(wet.Count, 200, "the columns run on under the sea");
                Assert.That(far, Is.InRange(f.ShapeRadius < IslandCoast.SmallIsland ? 4f : 9f, 17f), "how far the columns run out");
                Assert.Greater(heights.Count, 3, "the field is stepped");
                if (++seen == 2) break;
            }

            Assert.Greater(seen, 0, "an island with a column field");
        }

        /// <summary>A cold island keeps its black shore: no column field and no columnar coast; the caves under it may have columns.</summary>
        [Test]
        public void ColdIsland_HasNoBasaltCoast(){
            Feature f = Of(_hotspot, v => v.Variant == IslandShapes.Shield).First();
            int cold = 0, columns = 0;
            Compare(f, (int)VolcanoDress.FieldReach(f) + 2, (on, off, column, c) => {
                if (on.Voxels[c * H + math.max(0, on.Heightmap[c])] == _ids.ByName("std:Snow")) cold++;
                if (off.Heightmap[c] != on.Heightmap[c]) Assert.Fail($"the dress moved the ground at {column}");
                for (int y = 0; y < H; y++)
                    if (on.Voxels[c * H + y] == _on.VolcanoDress.Columns && off.Voxels[c * H + y] != _on.VolcanoDress.Columns) columns++;
            });
            TestContext.WriteLine($"cold shield at {f.Centre}, R {f.ShapeRadius}: {cold} snow tops");
            Assert.Greater(cold, 500, "the nearest shield of the shipped seed is cold");
            Assert.AreEqual(0, columns);
        }

        /// <summary>
        ///     Beside a column field the flora ring decides as the chunk that owns the column: the field's raised ground, which
        ///     only its own chunk knows, sways no plant's decision, so none is cut at a chunk border.
        /// </summary>
        [Test]
        public void ColumnFields_DoNotCutPlantsAtChunkBorders(){
            Feature f = Of(_hotspot, h => h.Variant == IslandShapes.Forested && Raises(h)).First();
            using (ProbeMap built = Probes.Map(_graph, _on, Around(f, (int)VolcanoDress.FieldReach(f)), flora: true)){
                const int off = DensityLayout.FloraRing, side = FloraPass.ProbeGridSide;
                int reach = _on.FloraReach, anchors = 0, raised = 0;
                List<string> failures = new();
                foreach ((int2 origin, DensityProbeResult a) in built)
                for (int x = -reach; x < N + reach; x++)
                for (int z = -reach; z < N + reach; z++){
                    int2 at = origin + new int2(x, z), own = (int2)math.floor((float2)at / N) * N, l = at - own;
                    if (own.Equals(origin) || !built.TryGetValue(own, out DensityProbeResult b)) continue;
                    int ia = (x + off) * side + z + off, ib = (l.x + off) * side + l.y + off;
                    int rule = FloraPlacement.IsMultiBlock(b.FloraRule[ib], _on) ? b.FloraRule[ib] : -1;
                    if (a.FloraRule[ia] != rule || a.FloraAnchor[ia] != b.FloraAnchor[ib] || rule >= 0 && a.FloraTop[ia] != b.FloraTop[ib])
                        failures.Add($"{at} from chunk {origin}: rule {a.FloraRule[ia]} / {rule}, anchor {a.FloraAnchor[ia]} / {b.FloraAnchor[ib]}, top {a.FloraTop[ia]} / {b.FloraTop[ib]}");
                    if (b.FloraAnchor[ib] != 0) anchors++;
                    // Both rings know the ground as it was before the field.
                    int here = a.RingHeights[(x + FloraRing.Reach) * FloraRing.Side + z + FloraRing.Reach], there = b.RingHeights[(l.x + FloraRing.Reach) * FloraRing.Side + l.y + FloraRing.Reach];
                    if (here != there) failures.Add($"{at} from chunk {origin}: ground {here}, its own chunk {there}");
                    if (b.Heightmap[l.x * N + l.y] != there) raised++;
                }

                TestContext.WriteLine($"forested island at {f.Centre}: {built.Count} chunks, {anchors} plants and {raised} raised columns near borders");
                Assert.IsEmpty(failures, $"{failures.Count} decisions differ:\n" + string.Join("\n", failures.Take(12)));
                Assert.Greater(anchors, 20);
                Assert.Greater(raised, 20);
            }
        }

        /// <summary>Whether the dress raises a column field on island <paramref name="f" />.</summary>
        private bool Raises(Feature f){
            bool any = false;
            Compare(f, (int)VolcanoDress.FieldReach(f), (on, off, _, c) => any |= on.Heightmap[c] != off.Heightmap[c]);
            return any;
        }

        /// <summary>Without its voxel a part of the dress keeps no plants off, and on a cold island the column fields keep none off.</summary>
        [Test]
        public unsafe void WithoutADress_NothingStaysBare(){
            Feature cone = Of(_volcano, v => v.IsMember).First(), island = Of(_hotspot, h => h.Variant == IslandShapes.Forested).First();
            FeatureTypeDef* types = (FeatureTypeDef*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(_on.Features.Types);
            Assert.AreEqual(0f, FeatureField.FloraKeep(&cone, 1, types, cone.Centre.x, cone.Centre.y));
            Assert.Greater(FeatureField.FloraKeep(&cone, 1, types, cone.Centre.x, cone.Centre.y, false), 0f);
            int reach = (int)VolcanoDress.FieldReach(island), bare = 0;
            for (int x = -reach; x <= reach; x += 2)
            for (int z = -reach; z <= reach; z += 2){
                int2 at = island.Centre + new int2(x, z);
                if (FeatureField.FloraKeep(&island, 1, types, at.x, at.y) <= 0f) bare++;
                Assert.Greater(FeatureField.FloraKeep(&island, 1, types, at.x, at.y, true, false), 0f, $"no columns, yet bare at {at}");
                Assert.Greater(FeatureField.FloraKeep(&island, 1, types, at.x, at.y, true, true, -.01f), 0f, $"cold, yet bare at {at}");
            }

            Assert.Greater(bare, 20);
        }

        /// <summary>A plug's tower shows columns, and the dress leaves its shape alone.</summary>
        [Test]
        public void Plugs_AreColumns(){
            Feature f = Of(_plug, _ => true).First();
            int columns = 0, basalt = 0;
            Compare(f, (int)math.ceil(f.Crater) + (int)RelativeShapes.PlugWall, (on, off, column, c) => {
                Assert.AreEqual(off.Heightmap[c], on.Heightmap[c], $"the dress moved the plug's ground at {column}");
                if (math.length((float2)(column - f.Centre)) > f.Crater) return;
                for (int y = (int)f.BaseY; y <= on.Heightmap[c]; y++){
                    if (on.Voxels[c * H + y] == _on.VolcanoDress.Columns) columns++;
                    else if (on.Voxels[c * H + y] == _on.VolcanoBody.Rock) basalt++;
                }
            });
            TestContext.WriteLine($"plug at {f.Centre}: {columns} columns, {basalt} plain basalt");
            Assert.Greater(columns, 500);
            Assert.AreEqual(0, basalt);
        }
    }
}
