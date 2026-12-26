using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.WorldGen.Core;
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
    ///     The flora pass (P8) on the shipped graph and settings, caves on: what a chunk computes for the ring around it
    ///     (heights, run below the top, flora decisions, anchors, the carved test) equals what the neighbour that owns each
    ///     column computes for it, so plants crossing a chunk border match on both sides; and the pass writes flora voxels only.
    /// </summary>
    public class DensityFloraTests{
        private const int Size = DensityLayout.ChunkSize;
        private const int Height = DensityLayout.Height;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private FixtureVoxelIds _ids;
        private readonly Dictionary<int2, DensityProbeResult> _probes = new();

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _ids = new FixtureVoxelIds();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, inLiquidOf: _ids.InLiquidOf);
            _worldGen.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _worldGen, _graph);
            Assert.IsTrue(_worldGen.Caves.Enabled, "the shipped settings carve caves");
            Assert.IsTrue(_worldGen.HasFlora, "the shipped settings have flora rules");
            Assert.LessOrEqual(_worldGen.FloraPadding, DensityLayout.FloraRing, "the flora padding fits the ring");
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (DensityProbeResult p in _probes.Values) p.Dispose();
            _probes.Clear();
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        /// <summary>
        ///     Centre chunks (chunk coordinates): one per land class of the benchmark fixture, the hall chunks of the cave
        ///     tests, the Desert lake over a canyon, two volcano flanks and the sea islands' summits and coasts, where the
        ///     carver keeps its island roof in the owner and in the ring alike.
        /// </summary>
        private IEnumerable<int2> Centres(){
            return new[]{ DensityChunkClass.Coast, DensityChunkClass.Lowland, DensityChunkClass.Massif, DensityChunkClass.CoastalCliff }
                .Select(c => DensityFixture.Chunks(c)[0])
                .Concat(new[]{ new int2(-4, -4), new int2(-5, -2), new int2(47, -24) })
                // An active volcano's upper flank and a dormant one's mid flank, where the volcano thins the flora.
                .Concat(ThinningChunks().Select(p => p.Chunk))
                .Concat(IslandChunks().Select(p => p.Chunk));
        }

        /// <summary>The island chunks of the benchmark: the shield's and the forested island's summits and coasts, and a guyot top.</summary>
        private (int2 Chunk, Feature Island, string What)[] IslandChunks(){
            return _islands ??= DensityFixture.IslandChunks(_graph, _worldGen);
        }

        private (int2 Chunk, Feature Island, string What)[] _islands;

        /// <summary>The ring tests reach the sea islands: the fixture finds a shield and a forested island with land.</summary>
        [Test]
        public void IslandChunks_HoldIslandLand(){
            (int2 Chunk, Feature Island, string What)[] picks = IslandChunks();
            Assert.GreaterOrEqual(picks.Count(p => p.Island.Variant != IslandShapes.Guyot), 2, "a shield and a forested island");
            foreach ((int2 chunk, Feature f, string what) in picks){
                DensityProbeResult p = Probe(chunk);
                int land = 0;
                for (int c = 0; c < Size * Size; c++)
                    if (p.Heightmap[c] >= _worldGen.WaterLevel)
                        land++;
                TestContext.WriteLine($"{what} chunk {chunk} (island at {f.Centre}, R {f.ShapeRadius}): {land} land columns");
                if (f.Variant != IslandShapes.Guyot && what.EndsWith("summit")) Assert.Greater(land, 0, $"{what} chunk {chunk}: island land");
            }
        }

        /// <summary>The volcano chunks where the flora thins: the active upper flank and the dormant mid flank of the benchmark's picks.</summary>
        private (int2 Chunk, Feature Volcano, string What)[] ThinningChunks(){
            return _thinning ??= DensityFixture.VolcanoChunks(_graph, _worldGen).Where(p => p.What is "active upper flank" or "dormant mid flank").ToArray();
        }

        private (int2 Chunk, Feature Volcano, string What)[] _thinning;

        /// <summary>Each volcano chunk of the ring tests lies where its volcano thins the flora: some column keeps under every plant.</summary>
        [Test]
        public void VolcanoChunks_LieWhereTheFloraThins(){
            (int2 Chunk, Feature Volcano, string What)[] picks = ThinningChunks();
            Assert.AreEqual(2, picks.Length, "two thinning chunks");
            foreach ((int2 chunk, Feature f, string what) in picks){
                float least = 1f;
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    float2 d = chunk * Size + new int2(x, z) - f.Centre;
                    least = math.min(least, VolcanoShapes.FloraKeep(f, VolcanoShapes.Reach(f, d.x, d.y, math.length(d))));
                }

                TestContext.WriteLine($"{what} chunk {chunk} (volcano at {f.Centre}, R {f.ShapeRadius}): least keep {least:0.000}");
                Assert.Less(least, 1f, $"{what} chunk {chunk}: the volcano thins the flora there");
            }
        }

        private static readonly int2[] Neighbours ={
            new(-1, -1), new(-1, 0), new(-1, 1), new(0, -1), new(0, 1), new(1, -1), new(1, 0), new(1, 1)
        };

        private DensityProbeResult Probe(int2 chunk){
            if (!_probes.TryGetValue(chunk, out DensityProbeResult p)){
                p = DensityProbe.RunFlora(_graph, _worldGen, chunk * Size);
                _probes[chunk] = p;
            }

            return p;
        }

        /// <summary>The chunk offset of chunk-relative column (x, z) (−1, 0 or 1 per axis) and its column in that chunk.</summary>
        private static int2 Owner(int x, int z, out int lx, out int lz){
            int2 d = new(x < 0 ? -1 : x >= Size ? 1 : 0, z < 0 ? -1 : z >= Size ? 1 : 0);
            lx = x - d.x * Size;
            lz = z - d.y * Size;
            return d;
        }

        private static int RunBelow(DensityProbeResult p, int lx, int lz){
            int top = p.Heightmap[lx * Size + lz], below = 0;
            while (below < FloraRing.MaxRunBelow && top - below - 1 >= 0 && p.Solid[(lx * Size + lz) * Height + top - below - 1] != 0) below++;
            return below;
        }

        [Test]
        public void Ring_HeightsEqualTheOwningChunks(){
            List<string> failures = new();
            long compared = 0;
            foreach (int2 centre in Centres()){
                DensityProbeResult a = Probe(centre);
                for (int x = -FloraRing.Reach; x < Size + FloraRing.Reach; x++)
                for (int z = -FloraRing.Reach; z < Size + FloraRing.Reach; z++){
                    int2 d = Owner(x, z, out int lx, out int lz);
                    if (d.Equals(int2.zero)) continue;
                    DensityProbeResult b = Probe(centre + d);
                    int i = (x + FloraRing.Reach) * FloraRing.Side + z + FloraRing.Reach;
                    int expected = b.Heightmap[lx * Size + lz], got = a.RingHeights[i];
                    int expectedBelow = expected < 0 ? 0 : RunBelow(b, lx, lz), gotBelow = a.RingRunBelow[i];
                    compared++;
                    if (got != expected || expected >= 0 && gotBelow != expectedBelow)
                        failures.Add($"chunk {centre}, column ({x}, {z}): ring top {got} below {gotBelow}, owner top {expected} below {expectedBelow}");
                }
            }

            Assert.IsEmpty(failures, $"{failures.Count} of {compared} ring columns differ:\n" + string.Join("\n", failures.Take(12)));
        }

        /// <summary>
        ///     The rolls the chunk's columns share pick the rule each column picks by itself, for every biome, at the shore and away from it, for
        ///     its own roll and for rolls close to the bounds; and no roll past a bound picks what the bound rules out. Also with rules so
        ///     dense that a column's probabilities pass 1 and are scaled down, which no shipped biome has.
        /// </summary>
        [Test]
        public void Rolls_PickWhatTheColumnPicksAlone([Values(1f, 8f)] float denser){
            WorldGenConfig config = _worldGen;
            NativeArray<FloraRuleDef> rules = new(_worldGen.FloraRules, Allocator.TempJob);
            for (int r = 0; r < rules.Length; r++){
                FloraRuleDef rule = rules[r];
                rule.Probability *= denser;
                rules[r] = rule;
            }

            config.FloraRules = rules;
            int picked = 0, past = 0, exceeding = 0;
            try{
                foreach (int2 origin in new[]{ new int2(0, 0), new int2(-4096, 7008), new int2(1600, -768) }){
                    FloraPass.Rolls rolls = FloraPass.Rolls.Allocate(config);
                    try{
                        for (int biome = 0; biome < config.BiomeCount; biome++){
                            Engine.Scripts.VoxelConfig.Data.Generation.Biome.BiomeDef def = config.Biomes[biome];
                            FloraPass.Rolls.Bounds bounds = rolls.Of(biome, config);
                            if (bounds.MayExceed) exceeding++;
                            for (int x = -DensityLayout.FloraRing; x < Size + DensityLayout.FloraRing; x += 3)
                            for (int z = -DensityLayout.FloraRing; z < Size + DensityLayout.FloraRing; z++)
                            for (int k = 0; k < 4; k++){
                                int wx = origin.x + x, wz = origin.y + z;
                                float u = Hash.Hash01(wx, wz, config.Seed + (uint)k, HashSalts.FloraSpecies);
                                if (k == 1) u = math.min(bounds.MultiBlock, 1f) * (.97f + .04f * u);
                                if (k == 2) u = math.min(bounds.All, 1f) * (.97f + .04f * u);
                                foreach (bool shore in new[]{ false, true }){
                                    int alone = FloraPlacement.PickRule(wx, wz, u, def, config, shore), rule = rolls.Pick(origin, x, z, u, biome, config, shore);
                                    if (rule != alone) Assert.Fail($"biome {biome} column ({wx}, {wz}) roll {u} shore {shore}: rule {rule}, alone {alone}");
                                    if (rule >= 0) picked++;
                                    if (!shore && u >= bounds.All){
                                        past++;
                                        Assert.AreEqual(-1, alone, "past every rule");
                                    }

                                    if (u >= (shore ? bounds.ShoreMultiBlock : bounds.MultiBlock)) Assert.IsFalse(FloraPlacement.IsMultiBlock(alone, config), "past the multi-block rules");
                                }
                            }
                        }
                    }
                    finally{
                        rolls.Dispose();
                    }
                }
            }
            finally{
                rules.Dispose();
            }

            Assert.Greater(picked, 10000);
            if (denser > 1f) Assert.Greater(exceeding, 0, "biomes whose probabilities may pass 1");
            else Assert.Greater(past, 10000);
        }

        /// <summary>The bound a blend is tested with is the highest one of the biomes in the padded map, wherever they lie in it, and of no other.</summary>
        [Test]
        public unsafe void Widest_IsTheHighestBoundInTheMap(){
            const int span = DensityLayout.BiomeSpan;
            FloraPass.Rolls bounds = FloraPass.Rolls.Allocate(_worldGen);
            byte* hard = stackalloc byte[span * span];
            DensityChunkBuffers b = default;
            b.Hard = hard;
            Unity.Mathematics.Random random = new(21);
            HashSet<float> seen = new();
            try{
                for (int round = 0; round < 300; round++){
                    // One biome everywhere, another in one column, now and then in the first or the last.
                    int most = random.NextInt(_worldGen.BiomeCount), other = random.NextInt(_worldGen.BiomeCount), at = round % 3 == 0 ? 0 : round % 3 == 1 ? span * span - 1 : random.NextInt(span * span);
                    for (int i = 0; i < span * span; i++) hard[i] = (byte)(i == at ? other : most);
                    float expected = 0f;
                    foreach (int biome in new[]{ most, other })
                        if (_worldGen.Biomes[biome].floraRuleCount != 0) expected = math.max(expected, bounds.Of(biome, _worldGen).ShoreMultiBlock);
                    FloraPass.Rolls rolls = FloraPass.Rolls.Allocate(_worldGen);
                    float widest = rolls.Widest(_worldGen, b);
                    rolls.Dispose();
                    Assert.AreEqual(expected, widest, $"biomes {most} and {other}, the second at {at}");
                    seen.Add(widest);
                }
            }
            finally{
                bounds.Dispose();
            }

            Assert.Greater(seen.Count, 5, "different bounds");
        }

        /// <summary>Chunks beside a palm group of a desert shore, which stands close enough to their border to lie in their ring.</summary>
        private static readonly int2[] PalmGroupCentres ={ new(-65, -92), new(-66, -91), new(-76, 123) };

        [Test]
        public void Ring_DecisionsEqualTheOwningChunks(){
            List<string> failures = new();
            int pad = _worldGen.FloraPadding, reach = _worldGen.FloraReach, side = FloraPass.ProbeGridSide, off = DensityLayout.FloraRing;
            long candidates = 0, anchors = 0, groupAnchors = 0, undecided = 0;
            foreach (int2 centre in Centres().Concat(PalmGroupCentres)){
                DensityProbeResult a = Probe(centre);
                for (int x = -pad; x < Size + pad; x++)
                for (int z = -pad; z < Size + pad; z++){
                    int2 d = Owner(x, z, out int lx, out int lz);
                    if (d.Equals(int2.zero)) continue;
                    DensityProbeResult b = Probe(centre + d);
                    int ia = (x + off) * side + z + off, ib = (lx + off) * side + lz + off;
                    int ruleA = a.FloraRule[ia], ruleB = FloraPlacement.IsMultiBlock(b.FloraRule[ib], _worldGen) ? b.FloraRule[ib] : -1;
                    string where = $"chunk {centre}, column ({x}, {z})";
                    bool near = x >= -reach && x < Size + reach && z >= -reach && z < Size + reach;
                    if (ruleA == FloraPass.Undecided){
                        // Left out: it outranks no candidate within reach whose spacing disc holds it.
                        if (near) failures.Add($"{where}: undecided within reach");
                        undecided++;
                        continue;
                    }

                    if (ruleA != ruleB) failures.Add($"{where}: ring rule {ruleA}, owner rule {ruleB}");
                    else if (ruleA >= 0){
                        candidates++;
                        if (a.FloraTop[ia] != b.FloraTop[ib]) failures.Add($"{where}: ring top {a.FloraTop[ia]}, owner top {b.FloraTop[ib]}");
                    }

                    if (!near) continue;
                    if (a.FloraAnchor[ia] != b.FloraAnchor[ib]) failures.Add($"{where}: ring anchor {a.FloraAnchor[ia]}, owner anchor {b.FloraAnchor[ib]}");
                    else if (a.FloraAnchor[ia] != 0){
                        anchors++;
                        if (ruleA >= 0 && _worldGen.FloraRules[ruleA].GroupCell > 0) groupAnchors++;
                    }
                }
            }

            Assert.IsEmpty(failures, $"{failures.Count} decisions differ:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(candidates, 0, "the rings hold multi-block candidates");
            Assert.Greater(anchors, 0, "the rings hold anchors");
            Assert.Greater(groupAnchors, 0, "the rings hold anchors of rules with a group cell");
            TestContext.WriteLine($"{candidates} ring candidates, {anchors} ring anchors, {groupAnchors} of them of group cells, {undecided} columns left undecided");
        }

        [Test]
        public void Ring_CarvedTestEqualsTheOwningChunks(){
            CarvedTestEqualsTheOwners(Centres(), Probe);
        }

        /// <summary>
        ///     The same where the cave carver's surface gate decides (AD-266), with a start in every cell: chunks half steep and
        ///     half flat, and steep river beds.
        /// </summary>
        [Test]
        public void Ring_CarvedTestEqualsTheOwningChunksAtTheSurfaceGate([Values(false, true)] bool river){
            WorldGenConfig config = _worldGen;
            config.Caves.CarverChance = config.Caves.DeepCarverChance = 1f;
            Dictionary<int2, DensityProbeResult> probes = new();
            try{
                List<int2> centres = CaveCarverTests.GateChunks(_graph, river, config.WaterLevel);
                Assert.IsNotEmpty(centres, "chunks at the surface gate");
                CarvedTestEqualsTheOwners(centres, chunk => {
                    if (!probes.TryGetValue(chunk, out DensityProbeResult p)) probes[chunk] = p = DensityProbe.RunFlora(_graph, config, chunk * Size);
                    return p;
                });
            }
            finally{
                foreach (DensityProbeResult p in probes.Values) p.Dispose();
            }
        }

        /// <summary>
        ///     The same with a canyon in most start chunks, so many paths end in the ring or pass right beside it: the shipped ones, and thin
        ///     ones with rock kept under the water; and with many carver caves under such a roof, at the sea islands too, whose land keeps its own.
        /// </summary>
        [Test]
        public void Ring_CarvedTestEqualsTheOwningChunksAtManyCarvers([Values(0, 1, 2)] int kind){
            WorldGenConfig config = _worldGen;
            config.Caves.CanyonChance = kind == 2 ? 0f : .6f;
            config.Caves.CarverChance = config.Caves.DeepCarverChance = kind == 2 ? 1f : 0f;
            if (kind == 1) config.Caves.CanyonMaxRadius = 1f;
            if (kind > 0) config.Caves.CanyonRoofUnderWater = config.Caves.CarverRoofUnderWater = 5;
            Dictionary<int2, DensityProbeResult> probes = new();
            try{
                CarvedTestEqualsTheOwners(kind == 2 ? Centres().Take(6).Concat(IslandChunks().Select(p => p.Chunk)) : Centres().Take(6), chunk => {
                    if (!probes.TryGetValue(chunk, out DensityProbeResult p)) probes[chunk] = p = DensityProbe.RunFlora(_graph, config, chunk * Size);
                    return p;
                });
            }
            finally{
                foreach (DensityProbeResult p in probes.Values) p.Dispose();
            }
        }

        /// <summary>
        ///     The same at the shafts of the karst dolines, on chunks that have one in the ring beside them: without its own term
        ///     (<see cref="DolineCarvePass.Queries" />) a tree of the neighbour would stand over the hole.
        /// </summary>
        [Test]
        public void Ring_CarvedTestEqualsTheOwningChunksAtTheDolines(){
            const int half = 6144;
            int type = _worldGen.Features.TypeIndex("doline"), reach = FloraPass.ProbeReach;
            Feature[] dolines = FeatureList.Find(_graph, _worldGen, new int2(-half), new int2(half - 1)).Where(f => f.Type == type).OrderBy(f => math.lengthsq((float2)f.Centre)).ToArray();
            List<int2> centres = new();
            foreach (Feature f in dolines){
                int2 own = (int2)math.floor((float2)f.Centre / Size), at = f.Centre - own * Size;
                int2 side = at.x < reach - 2 ? new int2(-1, 0) : at.x >= Size - reach + 2 ? new int2(1, 0) : at.y < reach - 2 ? new int2(0, -1) : at.y >= Size - reach + 2 ? new int2(0, 1) : int2.zero;
                if (!side.Equals(int2.zero) && centres.Count < 4) centres.Add(own + side);
            }

            Assert.GreaterOrEqual(centres.Count, 3, "dolines at a chunk's edge");
            CarvedTestEqualsTheOwners(centres, Probe);
        }

        private static void CarvedTestEqualsTheOwners(IEnumerable<int2> centres, System.Func<int2, DensityProbeResult> probe){
            List<string> failures = new();
            int reach = FloraPass.ProbeReach, depth = FloraPass.ProbeDepth, side = Size + 2 * reach;
            long terrain = 0, carved = 0;
            foreach (int2 centre in centres){
                DensityProbeResult a = probe(centre);
                for (int x = -reach; x < Size + reach; x++)
                for (int z = -reach; z < Size + reach; z++){
                    int2 d = Owner(x, z, out int lx, out int lz);
                    if (d.Equals(int2.zero)) continue;
                    DensityProbeResult b = probe(centre + d);
                    for (int k = 0; k < depth; k++){
                        byte got = a.RingCarved[((x + reach) * side + z + reach) * depth + k];
                        byte owner = b.OwnRaw[(lx * Size + lz) * depth + k];
                        bool expected = owner == 1;
                        if (got == 255){
                            if (expected) failures.Add($"chunk {centre}, voxel ({x}, top − {k}, {z}): no terrain in the ring, the owner carved it");
                            continue;
                        }

                        terrain++;
                        if (got == 1) carved++;
                        if (got == 1 != expected)
                            failures.Add($"chunk {centre}, voxel ({x}, top − {k}, {z}): ring carved {got}, owner raw carve {expected}");
                    }
                }
            }

            Assert.IsEmpty(failures, $"{failures.Count} of {terrain} voxels differ:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(carved, 0, "the rings hold carved voxels near the surface");
        }

        /// <summary>The air layer the chunk job writes without reading (DEC-232) lies above every plant.</summary>
        [Test]
        public void AirLayer_LiesAboveTheFlora(){
            foreach (int2 centre in Centres()){
                DensityProbeResult p = Probe(centre);
                int airFrom = p.AirFrom;
                for (int column = 0; column < Size * Size; column++)
                for (int y = airFrom; y < Height; y++)
                    if (p.Voxels[column * Height + y] != 0)
                        Assert.Fail($"chunk {centre}: {_ids.Name(p.Voxels[column * Height + y])} at y {y} in column {column}, air from {airFrom}");
            }
        }

        /// <summary>Every voxel the pass changes becomes a flora voxel (a plant, a trunk, leaves, a structure's block, a snow layer), and trees grow.</summary>
        [Test]
        public void Flora_WritesOnlyFloraVoxels(){
            HashSet<ushort> flora = new();
            for (int i = 0; i < _worldGen.FloraRules.Length; i++){
                flora.Add(_worldGen.FloraRules[i].Voxel);
                flora.Add(_worldGen.FloraRules[i].TopVoxel);
                flora.UnionWith(new[]{ _worldGen.FloraRules[i].TallVoxel, _worldGen.FloraRules[i].TallWetVoxel, _worldGen.FloraRules[i].TallTopVoxel });
            }
            for (int i = 0; i < _worldGen.FloraVoxels.Length; i++) flora.Add(_worldGen.FloraVoxels[i].Voxel);
            HashSet<ushort> trunks = new();
            for (int i = 0; i < _worldGen.TreeVariants.Length; i++){
                TreeVariantDef v = _worldGen.TreeVariants[i];
                trunks.Add(v.TrunkVoxel);
                trunks.Add(v.TrunkVoxelX);
                trunks.Add(v.TrunkVoxelZ);
                flora.Add(v.LeafVoxel);
                flora.Add(v.AltLeafVoxel);
            }

            // Template plants: every palette voxel is flora, and their logs count as trunks.
            for (int i = 0; i < _worldGen.Templates.PaletteIds.Length; i++){
                ushort id = _worldGen.Templates.PaletteIds[i];
                flora.Add(id);
                if (id != 0 && _ids.Name(id).Contains("Log")) trunks.Add(id);
            }

            flora.UnionWith(trunks);
            for (int i = 0; i < _worldGen.SurfaceRules.Actions.Length; i++) flora.Add(_worldGen.SurfaceRules.Actions[i].Cover);
            flora.Remove(0);

            WorldGenConfig off = _worldGen;
            using NativeArray<FloraRuleDef> none = new(0, Allocator.Persistent);
            off.FloraRules = none;
            List<string> failures = new();
            long changed = 0, trunkVoxels = 0;
            foreach (int2 centre in Centres()){
                DensityProbeResult on = Probe(centre);
                using DensityProbeResult plain = DensityProbe.Run(_graph, off, centre * Size);
                for (int i = 0; i < DensityLayout.Voxels; i++){
                    ushort got = on.Voxels[i], before = plain.Voxels[i];
                    if (got == before) continue;
                    changed++;
                    if (trunks.Contains(got)) trunkVoxels++;
                    if (!flora.Contains(got)) failures.Add($"chunk {centre}, voxel {i}: {_ids.Name(before)} became {_ids.Name(got)}");
                }
            }

            Assert.IsEmpty(failures, $"{failures.Count} voxels are no flora:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(changed, 0, "the pass places flora");
            Assert.Greater(trunkVoxels, 0, "trees grow");
        }
    }
}
