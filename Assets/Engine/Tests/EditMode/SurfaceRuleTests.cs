using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.Utils;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The surface rules of WorldGen v2 (§7, §8) on the shipped graph, layout and rule file with real voxel
    ///     ids: the validator's errors and warnings, the merge of the test mod's rule file, the interior plan against full
    ///     evaluation on every voxel, the snow line and tree line formulas, ice only at y 123 below T_ice, no snow or ice
    ///     in never-snow biomes, and the v1 surface behaviour on built columns (the ports of BeachTests,
    ///     SurfaceCoverTests and UnderwaterTopBlockTests: beach band, shallow sand, underwater top, steep and alpine rock,
    ///     meadow below the tree line, the under layers, snow over all).
    /// </summary>
    [Category(TestAreas.Terrain)]
    public class SurfaceRuleTests{
        private const int Size = DensityLayout.ChunkSize;
        private const int Height = DensityLayout.Height;

        private CompiledNoiseGraph _graph;
        private GeneratorConfig _config;
        private FixtureVoxelIds _ids;

        /// <summary>The dark rock the rules mix into rock by the rock_mix noise (DEC-182); the oracle cannot see the noise.</summary>
        private static ushort _darkRock;

        /// <summary>
        ///     The rock deposits that replace stone after the surface rules (DEC-191, DEC-264): granite, diorite, andesite and
        ///     marble; they reach the rock faces, and the oracle cannot see them.
        /// </summary>
        private static readonly HashSet<ushort> RockVariety = new();

        /// <summary>The ground-variety tops the rules mix into dry floors below the tree line and into floors 4+ under water by the ground_mix noise (DEC-187, DEC-190).</summary>
        private static readonly HashSet<ushort> GroundVariety = new();
        private BiomeLayout _layout;
        private string[] _names;
        private Biome.BiomeDef[] _defs;
        private int _waterLevel;
        private int WetY => DensityLayout.WetnessY(_waterLevel);

        /// <summary>Sample chunks by kind (snow, ice, coast, lowland, hot), found from the climate at chunk centres.</summary>
        private Dictionary<string, List<DensityProbeResult>> _kinds;

        private List<DensityProbeResult> _chunks;

        /// <summary>The lowest T at a sampled chunk centre under 12 blocks of water or more (for the ice search's message).</summary>
        private float _coldestWater;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _config = TestFixtures.CreateGeneratorConfig(Allocator.Persistent);
            _config.WorldGen.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _config.WorldGen, _graph);
            // The rules are checked on the uncarved terrain: caves may open any surface (DEC-77) and the oracle does not see them;
            // the cave tests check the carved columns (as the flora tests, DEC-72).
            _config.WorldGen.Caves.Enabled = false;
            _darkRock = (ushort)_ids.ByName("std:StoneGrey");
            RockVariety.Clear();
            foreach (string name in new[]{ "std:Granite", "std:Diorite", "std:Andesite", "std:Marble" })
                RockVariety.Add((ushort)_ids.ByName(name));
            GroundVariety.Clear();
            foreach (string name in new[]{
                         "std:Litter", "std:LitterLeaves", "std:LitterLeavesDirtRed", "std:DirtCoarse", "std:DirtCoarseRed", "std:Mud", "std:Peat", "std:Moss", "std:MossDirtRed",
                         "std:Cobblestone", "std:Gravel", "std:Clay"
                     })
                GroundVariety.Add((ushort)_ids.ByName(name));
            FloorPatchBlocks.Clear();
            foreach (string name in new[]{ "std:Sand", "std:Gravel", "std:Clay" }) FloorPatchBlocks.Add((ushort)_ids.ByName(name));
            _layout = BiomeLayoutTests.Shipped();
            _names = _layout.Palette();
            _defs = _config.WorldGen.Layout.Defs.ToArray();
            _waterLevel = _config.WorldGen.WaterLevel;
            Assert.AreEqual(WorldGenSettings.DefaultWaterLevel, _waterLevel, "the tests assume the shipped water level");

            _kinds = new Dictionary<string, List<DensityProbeResult>>();
            HashSet<int2> done = new();
            _chunks = new List<DensityProbeResult>();
            foreach ((string kind, int2 chunk) in SampleChunks()){
                if (!_kinds.TryGetValue(kind, out List<DensityProbeResult> list)) _kinds[kind] = list = new List<DensityProbeResult>();
                if (!done.Add(chunk)){
                    list.Add(_chunks.First(c => c.Origin.Equals(chunk * Size)));
                    continue;
                }

                DensityProbeResult probe = DensityProbe.Run(_graph, _config.WorldGen, chunk * Size);
                _chunks.Add(probe);
                list.Add(probe);
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            if (_chunks != null)
                foreach (DensityProbeResult c in _chunks)
                    c.Dispose();
            _graph?.Dispose();
            TestFixtures.DisposeGeneratorConfig(ref _config);
        }

        private ref SurfaceRules Rules => ref _config.WorldGen.SurfaceRules;

        /// <summary>
        ///     Up to four chunks per kind, nearest to the origin first, from T and the preliminary surface at the centres
        ///     of a grid of chunks: snow (surface 8 above the centre's snow line), alpine (between its tree line + 4 and snow line − 6), ice (T &lt; −0.68, surface &lt; 112), frozen river (river output ≥ 0.3 under the water, cold enough for river ice), coast (surface within 2 of
        ///     the water), lowland (surface 135 … 165) and hot (T &gt; 0.45, dry).
        /// </summary>
        private IEnumerable<(string Kind, int2 Chunk)> SampleChunks(){
            const int radius = 240, step = 4, perKind = 4;
            List<int2> chunks = new();
            for (int z = -radius; z <= radius; z += step)
            for (int x = -radius; x <= radius; x += step)
                chunks.Add(new int2(x, z));
            chunks = chunks.OrderBy(c => math.lengthsq(c)).ThenBy(c => c.y).ThenBy(c => c.x).ToList();
            float2[] points = chunks.Select(c => new float2(c.x * Size + Size / 2, c.y * Size + Size / 2)).ToArray();
            float[] values = GraphEvaluator.SampleLattice(_graph, _config.WorldGen.Seed, points, out _);
            int tSlot = Rules.TemperatureSlot, sSlot = Rules.PreliminarySurfaceSlot;
            int riverSlot = _graph.Outputs.First(o => o.Name == SurfaceRuleSet.RiverOutput).LatticeValue;
            Assert.GreaterOrEqual(tSlot, 0);
            Assert.GreaterOrEqual(sSlot, 0);
            Dictionary<string, int> found = new();
            _coldestWater = float.PositiveInfinity;
            for (int i = 0; i < chunks.Count; i++){
                float t = values[tSlot * points.Length + i], s = values[sSlot * points.Length + i], river = values[riverSlot * points.Length + i];
                if (s < 112f) _coldestWater = math.min(_coldestWater, t);
                // Snow and alpine from the chunk centre's own lines, so a climate refit keeps the samples.
                int snowLine = Rules.ColdThreshold(t, 0f, Rules.SnowTemperature), treeLine = Rules.TreeLine(t, 0f);
                string kind = s >= snowLine + 8f && s >= 160f ? "snow"
                    : s >= treeLine + 4f && s < snowLine - 6f ? "alpine"
                    : t < -0.68f && s < 112f ? "ice"
                    : river >= 0.3f && s < _waterLevel && Rules.RiverIceColdAnyWobble(WetY, t) ? "frozen river"
                    : math.abs(s - _waterLevel) < 2f ? "coast"
                    : s >= 135f && s <= 165f && t <= 0.45f ? "lowland"
                    : t > 0.45f && s > _waterLevel + 4 ? "hot"
                    : null;
                if (kind == null) continue;
                found.TryGetValue(kind, out int n);
                if (n >= perKind) continue;
                found[kind] = n + 1;
                yield return (kind, chunks[i]);
            }
        }

        private List<DensityProbeResult> Kind(string kind){
            Assert.IsTrue(_kinds.TryGetValue(kind, out List<DensityProbeResult> list) && list.Count > 0,
                $"no {kind} chunk within the search grid (kinds found: {string.Join(", ", _kinds.Select(k => $"{k.Key} {k.Value.Count}"))}; coldest deep water T {_coldestWater})");
            return list;
        }

        private static ushort VoxelAt(DensityProbeResult r, int x, int y, int z){
            return r.Voxels[(x * Size + z) * Height + y];
        }

        private string Name(int id){
            return _ids.Name(id);
        }

        /// <summary>Packed or blue ice lies within 40 of the water surface in column (x, z): an iceberg stands there.</summary>
        private bool IsBerg(DensityProbeResult r, int x, int z){
            int packed = _ids.ByName("std:PackedIce"), blue = _ids.ByName("std:BlueIce");
            for (int y = math.max(0, WetY - 40); y <= math.min(Height - 1, WetY + 40); y++){
                int id = VoxelAt(r, x, y, z);
                if (id > 0 && (id == packed || id == blue)) return true;
            }

            return false;
        }

        private ushort SnowBlock(in Biome.BiomeDef def){
            return def.snowTopBlock != 0 ? def.snowTopBlock : (ushort)_ids.ByName("std:Snow");
        }

        private ushort SnowLayer => (ushort)_ids.ByName("std:SnowLayer");

        /// <summary>The snow layer id with <paramref name="layers" /> layers.</summary>
        private ushort SnowLayerWith(int layers){
            return (ushort)_ids.ByName(layers == 1 ? "std:SnowLayer" : "std:SnowLayer#" + layers);
        }

        /// <summary>The layers of a snow layer id, 1 … 7; 0 for any other voxel.</summary>
        private int SnowLayersOf(ushort id){
            string name = Name(id);
            if (name == "std:SnowLayer") return 1;
            return name.StartsWith("std:SnowLayer#", StringComparison.Ordinal) && int.TryParse(name.Substring(14), out int n) ? n : 0;
        }

        private bool IsSnowLayer(ushort id){
            return SnowLayersOf(id) > 0;
        }

        /// <summary>The heights of the shipped snow layer: one to seven layers, eight is the Snow block.</summary>
        private const int SnowLayerCount = 7;

        /// <summary>
        ///     The ground under snow (DEC-178, DEC-180, DEC-181, DEC-205): bare rock on steep faces (rise ≥ 4), rock on ledges
        ///     (rise 2–3), a snow block at the foot of a step, above the tree line and on steps (rise 1), else the under block.
        /// </summary>
        private ushort SnowGround(in Biome.BiomeDef def, int y, int treeLine, int rise, bool foot){
            if (rise >= 2 && def.rockBlock != 0) return def.rockBlock;
            return foot || y >= treeLine || rise >= 1 ? SnowBlock(def) : Under(def);
        }

        /// <summary>
        ///     The snow on the snow ground (see <see cref="SnowGround" />), as deep as the column's snow depth: none on
        ///     steep faces, at most two layers on ledges, two more in the drift at the foot of a step (DEC-205), none more
        ///     above the tree line, at most four on steps, else the depth; always at least one layer.
        /// </summary>
        private ushort SnowCover(in Biome.BiomeDef def, int y, int treeLine, int rise, bool foot, int depth){
            if (rise >= 4 && def.rockBlock != 0) return 0;
            int add = 0, max = SnowLayerCount;
            if (rise >= 2 && def.rockBlock != 0) max = 2;
            else if (foot) add = 2;
            else if (y < treeLine && rise >= 1) max = 4;
            return SnowLayerWith(math.clamp(depth + add, 1, max));
        }

        /// <summary>
        ///     A frozen bank (DEC-229, AD-48): a dry floor with rise under 4 outside the never-snow biomes, its under, beach or
        ///     rock block (the bank keeps the shore's sand and cliff rock) topped with a snow layer, in a frozen river's band
        ///     (the probe's <c>frozen_river</c> flag: cold enough for river ice and the river output at the column or a wet
        ///     probe nearby, AD-48) and with a wet probe within the near-water distance, as the rule's <c>near_water</c>.
        ///     <see cref="FrozenRiverBanks_CarryASnowLayer" /> checks that banks get them.
        /// </summary>
        private bool IsFrozenBank(DensityProbeResult r, int x, int z, int h){
            int c = x * Size + z;
            Biome.BiomeDef def = _defs[r.Surface[c]];
            if (h < 0 || h + 1 < _waterLevel || h + 1 >= Height || def.neverSnows != 0 || r.Rise[c] >= 4) return false;
            ushort top = VoxelAt(r, x, h, z);
            if (VoxelAt(r, x, h + 1, z) != SnowLayer || !(Writes(def, Under(def), top) || top == def.beachBlock || top == def.rockBlock)) return false;
            if (r.FrozenRiver[c] == 0) return false;
            // The probes of near_water: every fourth column of the padded biome map around the chunk.
            const int pad = DensityLayout.BiomePadding;
            int reach = Rules.RiverIceReach;
            for (int qx = (x + pad - reach + 3) & ~3; qx <= x + pad + reach; qx += 4)
            for (int qz = (z + pad - reach + 3) & ~3; qz <= z + pad + reach; qz += 4){
                int dx = qx - pad - x, dz = qz - pad - z;
                if (qx < 0 || qz < 0 || qx >= DensityLayout.BiomeSpan || qz >= DensityLayout.BiomeSpan || dx * dx + dz * dz > reach * reach) continue;
                if (r.PaddedWetAt(qx - pad, qz - pad)) return true;
            }

            return false;
        }

        /// <summary>The block the shipped bank rule writes in a biome at a rise, or 0 (DEC-711, DEC-775).</summary>
        private ushort BankBlock(string biome, int rise){
            return biome switch{
                "Jungle" or "Swamp" or "CloudForest" => (ushort)_ids.ByName("std:Mud"),
                "Taiga" or "Mountain" when rise >= 2 => (ushort)_ids.ByName("std:Gravel"),
                "Plains" or "CherryGrove" or "Forest" or "BirchForest" or "AutumnForest" when rise >= 2 => (ushort)_ids.ByName("std:DirtCoarse"),
                "Savanna" when rise >= 2 => (ushort)_ids.ByName("std:DirtCoarseRed"),
                _ => 0
            };
        }

        /// <summary>
        ///     A dry top 0 or 1 above the water near a wet column, where the bank rule may fire (acceptance only): within the
        ///     rules' near_water distance 16, the mud strip's 6 in Jungle and Swamp (every wet column, not only the rule's probes).
        /// </summary>
        private bool OnBank(DensityProbeResult r, int x, int z, int h){
            string name = _names[r.Surface[x * Size + z]];
            return h - WetY >= 0 && h - WetY <= 1 && WetWithin(r, x, z, name is "Jungle" or "Swamp" or "CloudForest" ? 6 : 16);
        }

        /// <summary>A glacier top (DEC-215, DEC-228): std:Ice on a dry Mountain floor.</summary>
        private bool IsGlacier(DensityProbeResult r, int x, int z, int h){
            return h >= 0 && h + 1 >= _waterLevel && VoxelAt(r, x, h, z) == _config.WorldGen.IceVoxel && _names[r.Surface[x * Size + z]] is "Mountain" or "CloudForest";
        }

        /// <summary>
        ///     A glacier lies above the snow line (its temperature is colder than the snow's, with the same wobble), its ice
        ///     fills at most the top three voxels of the run, and it stays bare (AD-46).
        /// </summary>
        private void AssertGlacier(DensityProbeResult r, int x, int z, int h, string where){
            int c = x * Size + z;
            Assert.GreaterOrEqual(h, r.SnowLine[c], $"{where}: a glacier below the snow line");
            // The ice runs down from the top, at most three voxels; at a glacier's edge the lower voxels may be too warm
            // (the temperature rises downwards with the lapse rate).
            bool ice = true;
            for (int d = 1; d <= 3 && r.IsSolid(x, h - d, z); d++){
                bool here = VoxelAt(r, x, h - d, z) == _config.WorldGen.IceVoxel;
                Assert.IsFalse(here && (!ice || d == 3), $"{where}, depth {d}: glacier ice not in one run of at most three voxels from the top");
                ice &= here;
            }
            if (h + 1 < Height){
                ushort above = VoxelAt(r, x, h + 1, z);
                Assert.IsFalse(IsSnowLayer(above), $"{where}: snow on a glacier");
            }
        }

        /// <summary>Whether a direct neighbour column inside the chunk lies higher (the rule's step_foot, DEC-205).</summary>
        private static bool StepFoot(DensityProbeResult r, int x, int z){
            int h = r.Heightmap[x * Size + z];
            if (h < 0) return false;
            return x > 0 && r.Heightmap[(x - 1) * Size + z] > h || x < Size - 1 && r.Heightmap[(x + 1) * Size + z] > h ||
                   z > 0 && r.Heightmap[x * Size + z - 1] > h || z < Size - 1 && r.Heightmap[x * Size + z + 1] > h;
        }

        /// <summary>Whether <paramref name="block" /> is one of the biome's own surface blocks (then it may lie there without snow).</summary>
        private static bool IsOwnBlock(in Biome.BiomeDef def, ushort block){
            return block == def.topBlock || block == def.underBlock || block == def.stoneBlock || block == def.underwaterTopBlock ||
                   block == def.beachBlock || block == def.meadowBlock || block == def.forestFloorBlock || block == def.rockBlock;
        }

        #region Validator and merge

        private SurfaceRuleCompileResult Compile(SurfaceRuleSet set, BiomeLayout layout = null, Biome.BiomeDef[] defs = null, CompiledNoiseGraph graph = null){
            layout ??= _layout;
            return SurfaceRuleCompiler.Compile(set, layout.Palette(), defs ?? _defs, graph ?? _graph, _ids.ByName, Allocator.Persistent, layout);
        }

        /// <summary>A rule file from <paramref name="json" /> with ' for ".</summary>
        private static SurfaceRuleSet Parse(string json){
            return SurfaceRuleSet.Parse(json.Replace('\'', '"'), BiomeLayout.BaseSourceName, "test.json");
        }

        private const string Climate =
            "'climate': { 'lapse': 0.0055, 'lapseFrom': 124, 'snowTemperature': -0.473, 'snowWobble': 'snow_wobble', 'iceTemperature': -0.6, " +
            "'iceWobble': 'ice_wobble', 'treeLineBelowSnow': 15, 'treeLineFloor': 170, 'nearWaterDistance': 16, 'beachShape': 'beach_shape' }";

        /// <summary>A rule file with the shipped climate and the given default list.</summary>
        private static SurfaceRuleSet WithDefault(string rules){
            return Parse("{ 'formatVersion': 1, " + Climate + ", 'default': [" + rules + "] }");
        }

        private static string Errors(SurfaceRuleCompileResult r){
            return string.Join("\n", r.Messages);
        }

        private static void AssertError(SurfaceRuleCompileResult r, string kind){
            Assert.IsTrue(r.Messages.Any(m => m.Severity == LayoutSeverity.Error && m.Kind == kind), $"expected a \"{kind}\" error:\n{Errors(r)}");
        }

        [Test]
        public void ShippedRules_CompileWithoutErrors_AndEveryBiomeHasRules(){
            using SurfaceRuleCompileResult r = SurfaceRuleCompiler.CompileShipped(_layout, _defs, _graph, _ids.ByName, Allocator.Persistent);
            Assert.IsTrue(r.Succeeded, r.ErrorText());
            foreach (LayoutMessage m in r.Messages) TestContext.WriteLine(m);
            for (int b = 0; b < _names.Length; b++) Assert.IsTrue(r.Rules.HasRulesFor(b), $"{_names[b]} has no rules");
            Assert.LessOrEqual(r.Rules.Biomes.Max(x => math.max(x.RAbove, x.RBelow)), SurfaceRules.MaxDepthBound);
            Assert.AreEqual(1, r.Rules.Ice, "some biome snows, so water freezes");
        }

        /// <summary>
        ///     DEC-374: a rule whose biome test excludes a biome does not raise that biome's depth bound. Only the Desert
        ///     walks its run tops 8 deep for <c>desert_sand</c> (DEC-368); every other biome stays at the shore and slope
        ///     rules' 4, so the sand costs nothing outside the Desert.
        /// </summary>
        [Test]
        public void ShippedRules_DepthBoundIsPerBiome_DesertSandRaisesOnlyTheDesert(){
            using SurfaceRuleCompileResult r = SurfaceRuleCompiler.CompileShipped(_layout, _defs, _graph, _ids.ByName, Allocator.Persistent);
            Assert.IsTrue(r.Succeeded, r.ErrorText());
            for (int b = 0; b < _names.Length; b++)
                Assert.AreEqual(_names[b] == "Desert" ? 8 : 4, r.Rules.Biomes[b].RAbove, $"{_names[b]} R_above");
        }

        [Test]
        public void DepthBound_SkipsRulesTheBiomeCanNeverMatch(){
            SurfaceRuleSet set = WithDefault(
                "{ 'name': 'deep', 'if': { 'all': [{ 'stone_depth_above': 7 }, { 'biome': 'Desert' }] }, 'then': { 'block': '@top' } }," +
                "{ 'name': 'not_desert', 'if': { 'all': [{ 'stone_depth_above': 6 }, { 'not': { 'biome': ['Desert'] } }] }, 'then': { 'block': '@top' } }," +
                "{ 'name': 'under', 'if': { 'stone_depth_above': 3 }, 'then': { 'block': '@under' } }");
            using SurfaceRuleCompileResult r = Compile(set);
            Assert.IsTrue(r.Succeeded, r.ErrorText());
            for (int b = 0; b < _names.Length; b++)
                Assert.AreEqual(_names[b] == "Desert" ? 7 : 6, r.Rules.Biomes[b].RAbove, $"{_names[b]} R_above");
        }

        /// <summary>
        ///     DEC-313: the period-7 bands left the surface rules for P6b's strata rules, so a rule file with a
        ///     <c>"strata"</c> block or a <c>"bands"</c> action is refused, and <c>@strata</c> is no slot any more.
        /// </summary>
        [Test]
        public void StrataBands_AreRefused(){
            static bool Refused(SurfaceRuleSet set) => set.Messages.Any(m => m.Severity == LayoutSeverity.Error && m.Text.Contains("WorldGenSettings.Strata"));
            Assert.IsTrue(Refused(Parse("{ 'formatVersion': 1, " + Climate + ", 'strata': { 'period': 7, 'thickness': 2 }, 'default': [] }")), "the strata block");
            Assert.IsTrue(Refused(WithDefault("{ 'name': 'a', 'if': 'floor', 'then': { 'bands': { 'palette': [ '@stone' ] } } }")), "the bands action");
            using SurfaceRuleCompileResult r = Compile(WithDefault("{ 'name': 'a', 'if': 'floor', 'then': { 'block': '@strata' } }"));
            AssertError(r, "block");
        }

        [Test]
        public void Validator_ReportsUnknownSlotsBlocksAndOutputs(){
            using (SurfaceRuleCompileResult r = Compile(WithDefault("{ 'name': 'a', 'if': 'floor', 'then': { 'block': '@nope' } }")))
                AssertError(r, "block");
            using (SurfaceRuleCompileResult r = Compile(WithDefault("{ 'name': 'a', 'if': 'floor', 'then': { 'block': 'std:NoSuchVoxel' } }")))
                AssertError(r, "block");
            // A cover is a block name too (DEC-178).
            using (SurfaceRuleCompileResult r = Compile(WithDefault("{ 'name': 'a', 'if': 'floor', 'then': { 'block': '@top', 'cover': 'std:NoSuchVoxel' } }")))
                AssertError(r, "block");
            using (SurfaceRuleCompileResult r = Compile(WithDefault("{ 'name': 'a', 'if': 'floor', 'then': { 'block': '@top', 'cover': 'std:SnowLayer' } }"))){
                Assert.IsTrue(r.Succeeded, Errors(r));
                Assert.IsTrue(r.Rules.Actions.Any(a => a.Cover == (ushort)_ids.ByName("std:SnowLayer")), "the cover reaches the compiled action");
            }

            Assert.IsTrue(WithDefault("{ 'name': 'a', 'then': { 'block': '@top', 'cover': 3 } }").Messages.Any(m => m.Severity == LayoutSeverity.Error),
                "a cover that is not a block name");
            using (SurfaceRuleCompileResult r = Compile(WithDefault(
                       "{ 'name': 'a', 'if': { 'noise_threshold': { 'name': 'no_such_output', 'min': 0 } }, 'then': { 'block': '@top' } }")))
                AssertError(r, "output");
        }

        /// <summary>A disk's radius must fit its cell, so the 3 × 3 cell search finds every disk that reaches a column.</summary>
        [Test]
        public void Disk_NeedsSpacingAtLeastItsRadius(){
            Assert.IsFalse(WithDefault("{ 'name': 'a', 'if': { 'disk': { 'radius': [2, 6], 'spacing': 12, 'chance': 0.5, 'salt': 'sand' } }, 'then': { 'block': '@top' } }")
                .Messages.Any(m => m.Severity == LayoutSeverity.Error), "a disk that fits its cell");
            Assert.IsTrue(WithDefault("{ 'name': 'a', 'if': { 'disk': { 'radius': [2, 6], 'spacing': 5, 'chance': 0.5, 'salt': 'sand' } }, 'then': { 'block': '@top' } }")
                .Messages.Any(m => m.Severity == LayoutSeverity.Error), "a radius beyond the cell size");
        }

        /// <summary>River ice reads the wet probes within nearWaterDistance (AD-48); they lie every 4 blocks, so less than 4 is an error.</summary>
        [Test]
        public void Validator_ReportsRiverIceWithoutAWetProbeInReach(){
            string climate = Climate.Replace("'nearWaterDistance': 16", "'nearWaterDistance': 3, 'riverIceTemperature': -0.45");
            using (SurfaceRuleCompileResult r = Compile(Parse("{ 'formatVersion': 1, " + climate + ", 'default': [{ 'name': 'a', 'then': { 'block': '@top' } }] }")))
                AssertError(r, "climate");
            // Without river ice the same distance is fine.
            string plain = Climate.Replace("'nearWaterDistance': 16", "'nearWaterDistance': 3");
            using (SurfaceRuleCompileResult r = Compile(Parse("{ 'formatVersion': 1, " + plain + ", 'default': [{ 'name': 'a', 'then': { 'block': '@top' } }] }")))
                Assert.IsFalse(r.Messages.Any(m => m.Severity == LayoutSeverity.Error && m.Kind == "climate"), Errors(r));
        }

        /// <summary>river(min) (§7.2, §9.2) is noise_threshold on the graph's river output, and a non-number is an error.</summary>
        [Test]
        public void RiverCondition_IsANoiseThresholdOnTheRiverOutput(){
            SurfaceRuleSet set = WithDefault("{ 'name': 'a', 'if': { 'river': 0.3 }, 'then': { 'block': '@top' } }");
            Assert.IsFalse(set.Messages.Any(m => m.Severity == LayoutSeverity.Error), string.Join("\n", set.Messages));
            NoiseCondition c = set.Default[0].Condition as NoiseCondition;
            Assert.IsNotNull(c, "river parses into a noise threshold");
            Assert.AreEqual(SurfaceRuleSet.RiverOutput, c.Name);
            Assert.AreEqual(0.3f, c.Min);
            Assert.AreEqual(float.PositiveInfinity, c.Max);
            using (SurfaceRuleCompileResult r = Compile(set))
                Assert.IsTrue(r.Succeeded, "the shipped graph has a river output:\n" + Errors(r));
            Assert.IsTrue(WithDefault("{ 'name': 'a', 'if': { 'river': 'x' }, 'then': { 'block': '@top' } }").Messages.Any(m => m.Severity == LayoutSeverity.Error),
                "river takes a number");
        }

        /// <summary>near_water takes an optional distance of its own (the mud strip along the water), 1 … 16 (the biome padding).</summary>
        [Test]
        public void NearWater_TakesADistanceUpToTheBiomePadding(){
            SurfaceRuleSet set = WithDefault("{ 'name': 'a', 'if': { 'near_water': 6 }, 'then': { 'block': '@top' } }, " +
                                             "{ 'name': 'b', 'if': 'near_water', 'then': { 'block': '@top' } }");
            Assert.IsFalse(set.Messages.Any(m => m.Severity == LayoutSeverity.Error), string.Join("\n", set.Messages));
            Assert.AreEqual(6, (set.Default[0].Condition as NearWaterCondition)?.Distance, "the rule's own distance");
            Assert.AreEqual(0, (set.Default[1].Condition as NearWaterCondition)?.Distance, "the climate's distance");
            using (SurfaceRuleCompileResult r = Compile(set))
                Assert.IsTrue(r.Succeeded, Errors(r));
            foreach (string bad in new[]{ "0", "17", "'x'" })
                Assert.IsTrue(WithDefault("{ 'name': 'a', 'if': { 'near_water': " + bad + " }, 'then': { 'block': '@top' } }").Messages
                    .Any(m => m.Severity == LayoutSeverity.Error), $"near_water {bad}");
        }

        /// <summary>water_edge takes 1 … 4 columns, wide_water is a word of its own, shore a rim and a width; all compile into column tests.</summary>
        [Test]
        public void WaterEdgeAndWideWater_Parse(){
            SurfaceRuleSet set = WithDefault("{ 'name': 'a', 'if': { 'all': [{ 'water_edge': 2 }, 'wide_water', { 'shore': { 'rim': 3, 'width': 12, 'open': 0.5 } }] }, 'then': { 'block': '@top' } }");
            Assert.IsFalse(set.Messages.Any(m => m.Severity == LayoutSeverity.Error), string.Join("\n", set.Messages));
            using (SurfaceRuleCompileResult r = Compile(set))
                Assert.IsTrue(r.Succeeded, Errors(r));
            foreach (string bad in new[]{ "0", "5", "'x'" })
                Assert.IsTrue(WithDefault("{ 'name': 'a', 'if': { 'water_edge': " + bad + " }, 'then': { 'block': '@top' } }").Messages
                    .Any(m => m.Severity == LayoutSeverity.Error), $"water_edge {bad}");
            foreach (string bad in new[]{
                         "'shore': 3", "'shore': { 'rim': 3 }", "'shore': { 'rim': 5, 'width': 4 }", "'shore': { 'rim': 3, 'width': 16 }",
                         "'shore': { 'rim': 3, 'width': 12, 'inland': 'x' }", "'shore': { 'rim': 3, 'width': 12, 'by': -2 }",
                         "'shore': { 'rim': 3, 'width': 12, 'open': 2 }"
                     })
                Assert.IsTrue(WithDefault("{ 'name': 'a', 'if': { " + bad + " }, 'then': { 'block': '@top' } }").Messages
                    .Any(m => m.Severity == LayoutSeverity.Error), bad);
        }

        [Test]
        public void Validator_ReportsDuplicateNamesAndUnknownBiomes(){
            // Twice in one list: the merge refuses the second; the same name in globalBefore and a biome list: the compiler.
            SurfaceRuleSet twice = WithDefault("{ 'name': 'a', 'if': 'floor', 'then': { 'block': '@top' } }, { 'name': 'a', 'then': { 'block': '@stone' } }");
            Assert.IsTrue(twice.Messages.Any(m => m.Severity == LayoutSeverity.Error && m.Kind == "rule"), string.Join("\n", twice.Messages));
            SurfaceRuleSet across = Parse("{ 'formatVersion': 1, " + Climate + ", 'globalBefore': [{ 'name': 'a', 'if': 'floor', 'then': { 'block': '@top' } }], " +
                                          "'default': [{ 'name': 'a', 'then': { 'block': '@stone' } }] }");
            using (SurfaceRuleCompileResult r = Compile(across))
                AssertError(r, "duplicate");
            using (SurfaceRuleCompileResult r = Compile(WithDefault(
                       "{ 'name': 'a', 'if': { 'biome': ['Atlantis'] }, 'then': { 'block': '@top' } }")))
                AssertError(r, "biome");
        }

        [Test]
        public void Validator_ReportsDepthBoundsAboveEightAndTooManyInteriorThresholds(){
            using (SurfaceRuleCompileResult r = Compile(WithDefault("{ 'name': 'a', 'if': { 'stone_depth_above': 9 }, 'then': { 'block': '@under' } }")))
                AssertError(r, "depth");
            // Four y thresholds in the interior: one more than the plan allows.
            using (SurfaceRuleCompileResult r = Compile(WithDefault(string.Join(", ",
                       Enumerable.Range(0, 4).Select(i => $"{{ 'name': 'y{i}', 'if': {{ 'y_above': {140 + 10 * i} }}, 'then': {{ 'block': '@stone' }} }}")))))
                AssertError(r, "interior");
            // A run-level test on voxels deeper than every stone depth bound.
            using (SurfaceRuleCompileResult r = Compile(WithDefault("{ 'name': 'a', 'if': 'dry', 'then': { 'block': '@under' } }")))
                AssertError(r, "interior");
        }

        [Test]
        public void Validator_WarnsAboutIceThatCanBeWarmerThanSnow(){
            // A warning since DEC-176: frozen water may meet a snowless shore.
            SurfaceRuleSet set = Parse("{ 'formatVersion': 1, " + Climate.Replace("'iceTemperature': -0.6", "'iceTemperature': -0.45") +
                                       ", 'default': [{ 'name': 'top', 'if': 'floor', 'then': { 'block': '@top' } }] }");
            using SurfaceRuleCompileResult r = Compile(set);
            Assert.IsTrue(r.Succeeded, r.ErrorText());
            Assert.IsTrue(r.Messages.Any(m => m.Severity == LayoutSeverity.Warning && m.Kind == "climate" && m.Text.Contains("can be warmer than snow")), Errors(r));
        }

        [Test]
        public void Wobble_MovesANoiseThreshold_AndScalesAYLimit(){
            // DEC-562: a threshold edge moved by a wobble output ("wobble", "by") swings in and out as one calm line.
            using SurfaceRuleCompileResult r = Compile(WithDefault(
                "{ 'name': 'a', 'if': { 'all': ['floor', { 'noise_threshold': { 'name': 'patch_mix', 'min': 0.5, 'wobble': 'tree_line_wobble', 'by': 0.01 } }, " +
                "{ 'y_above': { 'y': 200, 'wobble': 'tree_line_wobble', 'by': 2 } }] }, 'then': { 'block': '@top' } }"));
            Assert.IsTrue(r.Succeeded, r.ErrorText());
            Assert.IsTrue(r.Rules.Flags.ToArray().Any(f => f.Kind == ColumnFlagKind.NoiseWobble && Math.Abs(f.C - .01f) < 1e-7f && f.D >= 0 && f.Output >= 0),
                "a noise threshold with a wobble");
            Assert.IsTrue(r.Rules.Ints.ToArray().Any(i => i.Kind == ColumnIntKind.YAbove && i.B == 2f && i.Output >= 0), "a y limit with a scaled wobble");
            using SurfaceRuleCompileResult plain = Compile(WithDefault("{ 'name': 'a', 'if': { 'all': ['floor', { 'noise_threshold': { 'name': 'patch_mix', 'min': 0.5 } }] }, 'then': { 'block': '@top' } }"));
            Assert.IsTrue(plain.Succeeded, plain.ErrorText());
            Assert.IsFalse(plain.Rules.Flags.ToArray().Any(f => f.Kind == ColumnFlagKind.NoiseWobble), "no wobble: the plain noise threshold");
        }

        [Test]
        public void RiverIce_IsOptional_AndShippedFreezesRiversWhereTheLandSnows(){
            // DEC-207: frozen rivers as a sheet on the valleys slice where the river limit holds; without the
            // setting rivers freeze like the sea.
            using (SurfaceRuleCompileResult shipped = SurfaceRuleCompiler.CompileShipped(_layout, _defs, _graph, _ids.ByName, Allocator.Persistent)){
                Assert.IsTrue(shipped.Succeeded, shipped.ErrorText());
                Assert.GreaterOrEqual(shipped.Rules.RiverIce, 0, "the shipped rules read the river output for the ice");
                // DEC-780: the river freezes at the snow limit with the snow wobble, so it freezes where the land at the water's height has snow.
                Assert.AreEqual(shipped.Rules.SnowTemperature, shipped.Rules.RiverIceTemperature, 1e-6f, "the river ice limit is the snow limit");
                Assert.GreaterOrEqual(shipped.Rules.RiverIceWobble, 0, "the river ice has a wobble");
                Assert.AreEqual(shipped.Rules.SnowWobble, shipped.Rules.RiverIceWobble, "the river ice wobble is the snow wobble");
                Assert.Greater(shipped.Rules.RiverIceWobbleBound, 0f);
                Assert.Greater(shipped.Rules.RiverIceMin, 0f, "a minimum of 0 would freeze the sea too");
            }

            SurfaceRuleSet set = Parse("{ 'formatVersion': 1, " + Climate + ", 'default': [{ 'name': 'top', 'if': 'floor', 'then': { 'block': '@top' } }] }");
            Assert.IsTrue(float.IsNaN(set.Climate.RiverIceTemperature));
            using SurfaceRuleCompileResult r = Compile(set);
            Assert.IsTrue(r.Succeeded, r.ErrorText());
            Assert.AreEqual(-1, r.Rules.RiverIce);
        }

        [Test]
        public void Validator_WarnsWhenANeverSnowBiomeReachesSnowTemperatures(){
            using (SurfaceRuleCompileResult shipped = SurfaceRuleCompiler.CompileShipped(_layout, _defs, _graph, _ids.ByName, Allocator.Persistent))
                foreach (LayoutMessage m in shipped.Messages.Where(m => m.Kind == "never-snow"))
                    TestContext.WriteLine("shipped: " + m);

            BiomeLayout cold = BiomeLayoutTests.Shipped();
            int desert = Array.IndexOf(cold.Palette(), "Desert");
            Assert.GreaterOrEqual(desert, 0);
            foreach (LayoutBox box in cold.Boxes)
                if (box.Biome == desert)
                    box.Min[0] = -1f;
            using SurfaceRuleCompileResult r = SurfaceRuleCompiler.CompileShipped(cold, _defs, _graph, _ids.ByName, Allocator.Persistent);
            Assert.IsTrue(r.Succeeded, r.ErrorText());
            Assert.IsTrue(r.Messages.Any(m => m.Severity == LayoutSeverity.Warning && m.Kind == "never-snow" && m.Biome == "Desert"), Errors(r));
        }

        [Test]
        public void ModMerge_InsertsBeforeTheAnchorInsideTheSequence_ForItsBiomeOnly(){
            SurfaceRuleSet set = SurfaceRuleSet.Shipped();
            set.AddModJson("TestMod", "Rules.json", File.ReadAllText(BiomeLayoutTests.TestModPath + "Rules.json"));
            Assert.IsFalse(set.HasErrors, string.Join("\n", set.Messages));

            List<SurfaceRule> heath = set.ListFor("Heath");
            Assert.IsTrue(SurfaceRuleSet.Find(heath, "heath_moss", out List<SurfaceRule> container, out int index), "heath_moss is missing");
            Assert.AreEqual("top", container[index + 1].Name, "heath_moss goes right before top");
            Assert.IsFalse(SurfaceRuleSet.Find(set.ListFor("Plains"), "heath_moss", out _, out _), "Plains keeps the default list");
            Assert.IsFalse(SurfaceRuleSet.Find(set.Default, "heath_moss", out _, out _), "the default list is unchanged");

            BiomeLayout layout = BiomeLayoutTests.WithTestMod();
            GraphCompileResult graph = BiomeLayoutTests.TestModGraph();
            Assert.IsTrue(graph.Succeeded, string.Join("\n", graph.Messages));
            using CompiledNoiseGraph g = graph.Graph;
            BiomeLayoutData data = BiomeLayoutData.Create(layout, _ids.Id, Allocator.Persistent);
            try{
                using SurfaceRuleCompileResult r = Compile(set, layout, data.Defs.ToArray(), g);
                Assert.IsTrue(r.Succeeded, r.ErrorText());
                Assert.IsTrue(r.Rules.HasRulesFor(Array.IndexOf(layout.Palette(), "Heath")));
            }
            finally{
                data.Dispose();
            }
        }

        [Test]
        public void ModMerge_UnknownAnchorAndDuplicateAppend_AreErrorsThatAddNothing(){
            SurfaceRuleSet set = SurfaceRuleSet.Shipped();
            int before = set.Default.Count;
            set.AddModJson("Bad", "Rules.json", "{ 'formatVersion': 1, 'default': [ { 'name': 'x', 'then': { 'block': '@stone' } }, { 'before': 'no_such_rule', 'rule': { 'name': 'y', 'then': { 'block': '@stone' } } } ] }".Replace('\'', '"'));
            Assert.IsTrue(set.Messages.Any(m => m.Kind == "anchor"), string.Join("\n", set.Messages));
            Assert.AreEqual(before, set.Default.Count, "a file with errors adds nothing");

            SurfaceRuleSet dup = SurfaceRuleSet.Shipped();
            dup.AddModJson("Dup", "Rules.json", "{ 'formatVersion': 1, 'default': [ { 'name': 'stone', 'then': { 'block': '@stone' } } ] }".Replace('\'', '"'));
            Assert.IsTrue(dup.Messages.Any(m => m.Kind == "rule"), string.Join("\n", dup.Messages));
        }

        #endregion

        #region Formulas

        [Test]
        public void ColdThreshold_IsTheLowestColdY_AndFollowsTheSnowLineFormula(){
            SurfaceRules rules = Rules;
            float[] wobbles ={ -0.033f, 0f, 0.021f };
            for (float t = -1.2f; t <= 1.2f; t += 0.0137f)
                foreach (float w in wobbles){
                    int y = rules.ColdThreshold(t, w, rules.SnowTemperature);
                    const int none = VoxelConstants.ChunkHeight;
                    Assert.That(y, Is.InRange(0, none));
                    if (y < none) Assert.IsTrue(rules.ColdAt(y, t, w, rules.SnowTemperature), $"T {t} w {w}: y {y} is not cold");
                    if (y > 0) Assert.IsFalse(rules.ColdAt(y - 1, t, w, rules.SnowTemperature), $"T {t} w {w}: y {y - 1} is cold already");
                    if (y > 0 && y < none){
                        float formula = rules.LapseFrom + (t + w - rules.SnowTemperature) / rules.Lapse;
                        Assert.That(y, Is.InRange((int)math.floor(formula), (int)math.ceil(formula) + 1), $"T {t} w {w}");
                    }
                }

            // DEC-244: the snow line lies at y 255 at T_snow + 128 L (the pooled median Mountain T of the calibration, −0.150).
            int median = rules.ColdThreshold(rules.SnowTemperature + 128f * rules.Lapse, 0f, rules.SnowTemperature);
            Assert.That(median, Is.InRange(255, 256));
        }

        [Test]
        public void TreeLine_NeverLiesBelowItsFloor_AndTheGapBelowTheSnowLine(){
            SurfaceRules rules = Rules;
            for (float t = -1.2f; t <= 1.2f; t += 0.0137f){
                int tree = rules.TreeLine(t, 0f);
                Assert.GreaterOrEqual(tree, (int)rules.TreeLineFloor);
                // The floor holds with the wobble too (§8.5).
                Assert.GreaterOrEqual(rules.TreeLine(t, -8f), (int)rules.TreeLineFloor, $"T {t}, wobble -8");
                float free = rules.LapseFrom + (t - rules.TreeTemperature) / rules.Lapse;
                if (free <= rules.TreeLineFloor + 1f || free >= 360f) continue;
                int snow = rules.ColdThreshold(t, 0f, rules.SnowTemperature);
                // DEC-244: 22 blocks below the snow line.
                Assert.That(snow - tree, Is.InRange(21, 23), $"T {t}");
            }
        }

        #endregion

        #region Built chunks

        [Test]
        public void InteriorPlan_EqualsFullEvaluation_OnEveryVoxel(){
            WorldGenConfig full = _config.WorldGen; // a copy that shares the arrays
            full.SurfaceRules.FullEvaluation = true;
            long interior = 0, voxels = 0;
            foreach (DensityProbeResult plan in _chunks){
                using DensityProbeResult reference = DensityProbe.Run(_graph, full, plan.Origin);
                interior += plan.Counters.Surface.InteriorVoxels;
                for (int i = 0; i < plan.Voxels.Length; i++){
                    voxels++;
                    if (plan.Voxels[i] == reference.Voxels[i]) continue;
                    int c = i / Height, y = i % Height;
                    Assert.Fail($"chunk {plan.Origin}, column ({c / Size}, {c % Size}), y {y}: plan {Name(plan.Voxels[i])}, full {Name(reference.Voxels[i])}");
                }
            }

            TestContext.WriteLine($"{voxels} voxels in {_chunks.Count} chunks, {interior} from the interior plan");
            Assert.Greater(interior, 0, "the plan filled no interior voxel");
        }

        [Test]
        public void Snow_CoversDryTopsFromTheSnowLine_OutsideNeverSnowBiomes(){
            int snow = 0, aboveLine = 0, drifts = 0, deep = 0, glaciers = 0, banks = 0;
            foreach (DensityProbeResult r in _chunks)
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, h = r.Heightmap[c];
                    if (h < 0 || h >= Height - 1) continue;
                    if (IsGlacier(r, x, z, h)){
                        AssertGlacier(r, x, z, h, $"chunk {r.Origin} column ({x}, {z}) y {h}");
                        glaciers++;
                        continue;
                    }

                    Biome.BiomeDef def = _defs[r.Surface[c]];
                    ushort block = SnowBlock(def), top = VoxelAt(r, x, h, z), above = VoxelAt(r, x, h + 1, z);
                    bool dry = h + 1 >= _waterLevel;
                    bool expected = dry && h >= r.SnowLine[c] && def.neverSnows == 0 && block != 0;
                    if (dry && h >= r.SnowLine[c]) aboveLine++;
                    string where = $"chunk {r.Origin} column ({x}, {z}) y {h} {_names[r.Surface[c]]}, snow line {r.SnowLine[c]}, tree line {r.TreeLine[c]}";
                    if (expected){
                        // Rock under a layer on steep slopes, a snow block above the tree line and on steps, else the under block
                        // with a snow layer on top (DEC-178, DEC-180).
                        bool foot = StepFoot(r, x, z);
                        ushort ground = SnowGround(def, h, r.TreeLine[c], r.Rise[c], foot);
                        ushort cover = SnowCover(def, h, r.TreeLine[c], r.Rise[c], foot, r.SnowDepth[c]);
                        Assert.IsTrue(Writes(def, ground, top), $"{where}, rise {r.Rise[c]}, foot {foot}: {Name(top)} instead of {Name(ground)}");
                        if (cover != 0)
                            Assert.AreEqual(cover, above, $"{where}, rise {r.Rise[c]}, foot {foot}, depth {r.SnowDepth[c]}: {Name(above)} instead of {Name(cover)}");
                        else Assert.IsFalse(IsSnowLayer(above), $"{where}, rise {r.Rise[c]}: snow on a steep face");
                        if (cover != 0 && foot && !(r.Rise[c] >= 2 && def.rockBlock != 0)) drifts++;
                        if (SnowLayersOf(cover) >= 4) deep++;

                        snow++;
                    }
                    else if (IsFrozenBank(r, x, z, h))
                        banks++;
                    else{
                        if (!IsOwnBlock(def, block)) Assert.AreNotEqual(block, top, $"{where}: snow below the snow line or in a never-snow biome");
                        Assert.IsFalse(IsSnowLayer(above), $"{where}: a snow layer below the snow line or in a never-snow biome");
                    }
                }

            TestContext.WriteLine($"{snow} snow tops ({drifts} step feet with a drift, {deep} with four layers or more), {aboveLine} dry tops above the snow line, {glaciers} glacier tops, {banks} frozen banks below it");
            Assert.Greater(snow, 0, "no snow in the sample chunks");
            Assert.Greater(glaciers, 0, "no glacier in the sample chunks");
            Assert.Greater(drifts, 0, "no step foot took a drift");
            Assert.Greater(deep, 0, "no snow four layers deep or more in the sample chunks");
            Assert.IsTrue(Kind("snow").Any(r => Enumerable.Range(0, Size * Size).Any(c => r.Heightmap[c] >= r.SnowLine[c])), "no snow chunk reaches its snow line");
        }

        [Test]
        public void ForestPlainsTaiga_HaveNoGroundPatches(){
            // DEC-205: no moss, leaf litter or coarse dirt patches in these three; Taiga keeps its litter forest floor.
            ushort litter = (ushort)_ids.ByName("std:Litter");
            ushort[] patches = { (ushort)_ids.ByName("std:Moss"), (ushort)_ids.ByName("std:LitterLeaves"), (ushort)_ids.ByName("std:DirtCoarse") };
            int columns = 0;
            foreach (DensityProbeResult r in _chunks)
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, h = r.Heightmap[c];
                    string name = _names[r.Surface[c]];
                    if (h < 0 || name is not ("Forest" or "BirchForest" or "Plains" or "CherryGrove" or "Taiga")) continue;
                    columns++;
                    ushort top = VoxelAt(r, x, h, z);
                    string where = $"{name} at chunk {r.Origin} ({x}, {z}) y {h}";
                    // The coarse dirt lip of a steep bank (DEC-711) is no patch.
                    if (top == BankBlock(name, r.Rise[c]) && OnBank(r, x, z, h)) continue;
                    Assert.IsFalse(patches.Contains(top), $"{Name(top)} patch in {where}");
                    if (name != "Taiga") Assert.AreNotEqual(litter, top, $"litter patch in {where}");
                }

            TestContext.WriteLine($"{columns} Forest, Plains and Taiga columns");
            Assert.Greater(columns, 0, "no Forest, Plains or Taiga column in the sample chunks");
        }

        [Test]
        public void AutumnForest_HasLeafLitterPatches(){
            // DEC-789: leaf-litter patches (ground_leaves_autumn, patch_mix ≥ 0.49) on about 18 % of the Autumn Forest's
            // dry ground. 3 × 3 chunks around an Autumn Forest spot of the shipped seed (3712, −1632).
            ushort leaves = (ushort)_ids.ByName("std:LitterLeaves");
            int2 centre = new int2(3712, -1632) / Size;
            int columns = 0, litter = 0;
            for (int cz = -1; cz <= 1; cz++)
            for (int cx = -1; cx <= 1; cx++){
                using DensityProbeResult r = DensityProbe.Run(_graph, _config.WorldGen, (centre + new int2(cx, cz)) * Size);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, h = r.Heightmap[c];
                    if (h < _waterLevel || _names[r.Surface[c]] != "AutumnForest" || VoxelAt(r, x, h + 1, z) == _config.WorldGen.WaterVoxel) continue;
                    columns++;
                    if (VoxelAt(r, x, h, z) == leaves) litter++;
                }
            }

            double share = columns > 0 ? (double)litter / columns : 0;
            TestContext.WriteLine($"{litter} leaf-litter tops in {columns} dry Autumn Forest columns ({share:P1})");
            Assert.Greater(columns, 1000, "the spot lies in the Autumn Forest");
            Assert.That(share, Is.InRange(0.08, 0.30), "leaf litter on about 18 % of the Autumn Forest ground");
        }

        /// <summary>
        ///     Every height of the snow layer on the sea ice counts as the ice's snow, so a solid template voxel (an iceberg)
        ///     replaces it; the full snow block, water and ice do not.
        /// </summary>
        [Test]
        public void IceSnowCover_CoversEveryHeightOfTheSnowLayer(){
            SurfaceAction cover = Rules.IceSnowCover;
            Assert.AreEqual(SnowLayer, cover.Cover, "the sea ice carries the snow layer");
            for (int layers = 1; layers <= 7; layers++)
                Assert.IsTrue(Engine.Scripts.WorldGen.Density.FloraPass.IsLayer(SnowLayerWith(layers), cover), $"{layers} layers");
            Assert.IsFalse(Engine.Scripts.WorldGen.Density.FloraPass.IsLayer((ushort)_ids.ByName("std:Snow"), cover), "the full snow block");
            Assert.IsFalse(Engine.Scripts.WorldGen.Density.FloraPass.IsLayer(_config.WorldGen.WaterVoxel, cover), "water");
            Assert.IsFalse(Engine.Scripts.WorldGen.Density.FloraPass.IsLayer(_config.WorldGen.IceVoxel, cover), "ice");
            Assert.IsFalse(Engine.Scripts.WorldGen.Density.FloraPass.IsLayer(0, cover), "air");
        }

        [Test]
        public void Ice_FormsOnlyAtTheWaterLayer_OverOpenColdWater_OrAsGlaciers(){
            int ice = 0, thin = 0, thick = 0;
            ushort iceId = _config.WorldGen.IceVoxel;
            Assert.AreNotEqual(0, iceId);
            foreach (DensityProbeResult r in _chunks)
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, h = r.Heightmap[c];
                    // A glacier's ice (DEC-215) fills the top three voxels of a dry Mountain floor; other ice only at the water layer.
                    bool glacier = IsGlacier(r, x, z, h);
                    for (int y = 0; y < Height; y++)
                        if (y != WetY && VoxelAt(r, x, y, z) == iceId && !(glacier && y >= h - 2 && y <= h))
                            Assert.Fail($"chunk {r.Origin} column ({x}, {z}): ice at y {y}");
                    if (glacier) continue;
                    // An iceberg (packed or blue ice, only the iceberg templates place them) replaces the sea ice and its snow.
                    if (IsBerg(r, x, z)) continue;
                    Biome.BiomeDef def = _defs[r.Surface[c]];
                    bool expected = h < WetY && r.IceCold[c] != 0 && def.neverSnows == 0;
                    bool found = VoxelAt(r, x, WetY, z) == iceId;
                    Assert.AreEqual(expected, found, $"chunk {r.Origin} column ({x}, {z}) {_names[r.Surface[c]]}, top {h}, T {r.ColumnTemperature[c]}");
                    if (!found) continue;
                    ice++;
                    // The snow on the sea ice, the thicker the colder the column (ColumnClimate's layers), at most iceSnowMaxLayers.
                    ushort snow = VoxelAt(r, x, WetY + 1, z);
                    int layers = r.IceCold[c] - 1;
                    ushort want = layers > 0 ? SnowLayerWith(math.min(layers, Rules.IceSnowCover.CoverMax)) : (ushort)0;
                    Assert.AreEqual(want, snow, $"chunk {r.Origin} column ({x}, {z}): snow on the ice, {layers} layers");
                    if (SnowLayersOf(snow) == 1) thin++;
                    if (SnowLayersOf(snow) > 1) thick++;
                }

            TestContext.WriteLine($"{ice} ice voxels, {thin} with one snow layer, {thick} with more");
            Assert.Greater(thin + thick, 0, "no snow on the sea ice in the sample chunks");
            Assert.Greater(Rules.IceSnowCover.CoverMax, 1, "the sea ice snow takes more than one layer");
            Kind("ice");
            Assert.Greater(ice, 0, "no ice in the sample chunks");
        }

        /// <summary>
        ///     DEC-229, DEC-780: the dry banks of frozen rivers carry snow. River ice forms only where the land at the water's
        ///     height snows, so the snow rule covers most banks and the bank rule the rest. A bank is a dry column next to
        ///     river ice, with rise under 4 (steeper faces stay bare, as above the snow line) outside the never-snow biomes.
        ///     The valley water is wider than the valleys slice, so the rule reads the river band at the wet probes
        ///     nearby (AD-48); a few banks miss it where the nearest wet probe lies outside the band.
        /// </summary>
        [Test]
        public void FrozenRiverBanks_CarryASnowLayer(){
            int banks = 0, snowy = 0;
            ushort iceId = _config.WorldGen.IceVoxel;
            foreach (DensityProbeResult r in Kind("frozen river"))
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, h = r.Heightmap[c];
                    if (h < 0 || h + 1 < _waterLevel || r.Rise[c] >= 4 || _defs[r.Surface[c]].neverSnows != 0) continue;
                    bool besideIce = false;
                    for (int k = 0; k < 4; k++){
                        int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), nz = z + (k == 2 ? 1 : k == 3 ? -1 : 0);
                        if (nx >= 0 && nz >= 0 && nx < Size && nz < Size && VoxelAt(r, nx, WetY, nz) == iceId) besideIce = true;
                    }

                    if (!besideIce) continue;
                    banks++;
                    if (IsFrozenBank(r, x, z, h) || Name(VoxelAt(r, x, h, z)).StartsWith("std:Snow") || Name(VoxelAt(r, x, h + 1, z)).StartsWith("std:Snow")) snowy++;
                }

            TestContext.WriteLine($"{snowy} of {banks} banks beside river ice carry snow");
            Assert.Greater(banks, 0, "no bank beside river ice in the frozen-river chunks");
            Assert.AreEqual(banks, snowy, "every frozen-river bank carries snow");
        }

        /// <summary>
        ///     <c>locate frozen_river</c> (DEC-373): the found column is river water whose chunk column carries the bank
        ///     rule's <c>frozen_river</c> flag, its chunk has river ice at the wetness layer, no point of the coarse grid
        ///     clearly nearer is frozen river water, and the steep frozen banks around it are rock four deep.
        /// </summary>
        [Test]
        public void LocateFrozenRiver_FindsRiverWaterTheChunksFreeze(){
            WorldGenConfig cfg = _config.WorldGen;
            int2 from = new(100, -50);
            Assert.IsTrue(BiomeLocator.FindFrozenRiver(_graph, cfg.Layout, cfg.Seed, from, cfg.SurfaceRules, out int2 at, out int top, out bool wet, _waterLevel),
                "no frozen river");
            Assert.IsTrue(wet, $"frozen river at {at} is wet");
            Assert.Less(top, WetY, $"frozen river at {at} has water above its bed");

            int2 chunk = (int2)math.floor((float2)at / Size);
            using DensityProbeResult r = DensityProbe.Run(_graph, cfg, chunk * Size);
            int2 local = at - chunk * Size;
            Assert.AreEqual(1, r.FrozenRiver[local.x * Size + local.y], $"frozen_river flag at {at}");
            ushort iceId = cfg.IceVoxel;
            int ice = 0;
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++)
                if (VoxelAt(r, x, WetY, z) == iceId)
                    ice++;
            TestContext.WriteLine($"frozen river at {at}, {math.distance(at, from):F0} blocks away, {ice} ice voxels in its chunk");
            Assert.Greater(ice, 0, $"no river ice in the chunk of the frozen river at {at}");

            // Around the found river, every steep frozen bank (rise 3, the floor at most 3 above the wetness layer) has its
            // biome's rock in the four voxels under its rock floor (frozen_bank_cliff): frozen_bank writes only the floor,
            // and shore_cliff, which has the same conditions, writes the voxels under it.
            int cliffs = 0;
            for (int cz = -3; cz <= 3; cz++)
            for (int cx = -3; cx <= 3; cx++){
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, (chunk + new int2(cx, cz)) * Size);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, h = p.Heightmap[c];
                    Biome.BiomeDef def = _defs[p.Surface[c]];
                    if (p.Rise[c] < 3 || h - WetY < 0 || h - WetY >= 4 || def.rockBlock == 0 || !IsFrozenBank(p, x, z, h)) continue;
                    cliffs++;
                    for (int d = 1; d <= 4 && p.IsSolid(x, h - d, z); d++)
                        Assert.IsTrue(Writes(def, def.rockBlock, VoxelAt(p, x, h - d, z)),
                            $"steep frozen bank at chunk {p.Origin} ({x}, {z}), depth {d}: wants {Name(def.rockBlock)}, found {Name(VoxelAt(p, x, h - d, z))}");
                }
            }

            TestContext.WriteLine($"{cliffs} steep frozen bank columns around it");

            float distance = math.distance(at, from);
            int2 origin = (int2)math.floor((float2)from / BiomeLocator.Step) * BiomeLocator.Step;
            int reach = (int)distance / BiomeLocator.Step + 1;
            List<float2> closer = new();
            for (int z = -reach; z <= reach; z++)
            for (int x = -reach; x <= reach; x++){
                float2 p = origin + new float2(x, z) * BiomeLocator.Step;
                if (math.distance(p, from) < distance - 24) closer.Add(p);
            }

            using BiomeColumns n = BiomeColumnSampler.Sample(_graph, cfg.Layout, cfg.Seed, closer.ToArray(), climate: true, waterLevel: _waterLevel);
            for (int i = 0; i < closer.Count; i++)
                Assert.IsFalse(n.River[i] >= BiomeLocator.RiverMin && n.Wet[i] != 0 && Rules.RiverIceColdAnyWobble(WetY, n.Climate[i]),
                    $"frozen river at {closer[i]} is nearer than {at}");
        }

        [Test]
        public void NeverSnowBiomes_HaveNoSnowAndNoIce(){
            int columns = 0;
            ushort iceId = _config.WorldGen.IceVoxel;
            foreach (DensityProbeResult r in _chunks)
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, h = r.Heightmap[c];
                    Biome.BiomeDef def = _defs[r.Surface[c]];
                    if (def.neverSnows == 0 || h < 0) continue;
                    columns++;
                    ushort block = SnowBlock(def);
                    if (!IsOwnBlock(def, block)) Assert.AreNotEqual(block, VoxelAt(r, x, h, z), $"snow in {_names[r.Surface[c]]} at chunk {r.Origin} ({x}, {z})");
                    if (h + 1 < Height) Assert.IsFalse(IsSnowLayer(VoxelAt(r, x, h + 1, z)), $"a snow layer in {_names[r.Surface[c]]} at chunk {r.Origin} ({x}, {z})");
                    Assert.AreNotEqual(iceId, VoxelAt(r, x, WetY, z), $"ice in {_names[r.Surface[c]]} at chunk {r.Origin} ({x}, {z})");
                }

            TestContext.WriteLine($"{columns} never-snow columns");
            Assert.Greater(columns, 0, "no never-snow biome in the sample chunks");
            Kind("hot");
        }

        /// <summary>
        ///     A block a rule may write: the block itself, or the dark rock and rock deposits for the rock block. No strata:
        ///     the rules write plain stone since DEC-313, and P6b's strata run with the caves, which these tests switch off.
        /// </summary>
        private static bool Writes(in Biome.BiomeDef def, ushort expected, ushort actual){
            if (expected == actual) return true;
            return expected == def.rockBlock && (actual == _darkRock || RockVariety.Contains(actual));
        }

        private static ushort Top(in Biome.BiomeDef def){
            return def.topBlock != 0 ? def.topBlock : def.underBlock != 0 ? def.underBlock : def.stoneBlock;
        }

        private static ushort Under(in Biome.BiomeDef def){
            return def.underBlock != 0 ? def.underBlock : def.stoneBlock;
        }

        /// <summary>A wet probe of the padded map within <paramref name="r" /> blocks (a little wider than the rule's probes, for acceptance only).</summary>
        private static bool WetWithin(DensityProbeResult p, int x, int z, int r){
            for (int dz = -r; dz <= r; dz++)
            for (int dx = -r; dx <= r; dx++){
                int px = x + dx, pz = z + dz;
                if (dx * dx + dz * dz > r * r || px < -16 || pz < -16 || px > 47 || pz > 47) continue;
                if (p.PaddedWetAt(px, pz)) return true;
            }

            return false;
        }

        /// <summary>The river_bed rule's threshold on the river output (SurfaceRules.json).</summary>
        internal const float RiverBedMin = 0.3f;

        /// <summary>The blocks the river_bed rule writes in a biome (DEC-195): sand (the beach block), clay, gravel, mud in a swamp.</summary>
        private HashSet<ushort> RiverBed(in Biome.BiomeDef def){
            HashSet<ushort> set = new(){ (ushort)_ids.ByName("std:Gravel"), (ushort)_ids.ByName("std:Clay"), (ushort)_ids.ByName("std:Mud") };
            if (def.beachBlock != 0) set.Add(def.beachBlock);
            return set;
        }

        /// <summary>The graph's river output at each column of <paramref name="r" />, [x · 32 + z], sampled at the column.</summary>
        private float[] RiverAt(DensityProbeResult r){
            float2[] points = new float2[Size * Size];
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++)
                points[x * Size + z] = new float2(r.Origin.x + x, r.Origin.y + z);
            float[] values = GraphEvaluator.SampleLattice(_graph, _config.WorldGen.Seed, points, out _);
            int slot = _graph.Outputs.First(o => o.Name == SurfaceRuleSet.RiverOutput).LatticeValue;
            float[] river = new float[points.Length];
            Array.Copy(values, slot * points.Length, river, 0, points.Length);
            return river;
        }

        /// <summary>
        ///     The shipped rule order on a column's top run, written out (§7.4, the v1 surfaces as rules): what the top
        ///     voxel and the four under it must be. Beach band and dense forest depend on noise the test does not see,
        ///     so a beach or forest-floor top is accepted where the rule could fire, and otherwise the order goes on.
        /// </summary>
        [Test]
        public void TopRuns_FollowTheV1SurfaceOrder(){
            Dictionary<string, int> seen = new();
            void Count(string what){
                seen.TryGetValue(what, out int n);
                seen[what] = n + 1;
            }

            foreach (DensityProbeResult r in _chunks){
                float[] river = RiverAt(r);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z, h = r.Heightmap[c];
                    if (h < 8 || h >= Height - 1) continue;
                    int id = r.Surface[c];
                    Biome.BiomeDef def = _defs[id];
                    int depth = math.max(0, _waterLevel - (h + 1));
                    bool dry = depth == 0;
                    bool steep = r.Rise[c] >= 4, alpine = h >= r.TreeLine[c];
                    ushort top = VoxelAt(r, x, h, z);
                    // DEC-257: the Mountain's alpine grass ends at y 200 plus the tree-line wobble (±8); inside the wobble
                    // band either block is right. So does the cloud forest's (AD-184).
                    bool mountain = _names[id] is "Mountain" or "CloudForest";
                    bool aboveAlpineGrass = mountain && (h >= MountainGrassTop + TreeLineWobble ||
                                                         h >= MountainGrassTop - TreeLineWobble && top != def.meadowBlock);
                    string where = $"chunk {r.Origin} column ({x}, {z}) y {h} {_names[id]} (water {depth}, rise {r.Rise[c]}, tree line {r.TreeLine[c]}, snow line {r.SnowLine[c]})";

                    // A glacier (DEC-215) comes first in global-before and stays bare (AD-46).
                    if (IsGlacier(r, x, z, h)){
                        AssertGlacier(r, x, z, h, where);
                        Count("glacier");
                        continue;
                    }

                    // The beach rule could fire here (its band noise is not visible to the test).
                    bool beachPossible = dry && def.beachBlock != 0 && h - WetY < math.max(1, (int)def.beachHeight) && WetWithin(r, x, z, 20);

                    // The bank rule (DEC-711, DEC-775) after the beach: a lip on steep banks, mud in Jungle and Swamp.
                    ushort bankBlock = BankBlock(_names[id], r.Rise[c]);
                    bool bankPossible = dry && bankBlock != 0 && OnBank(r, x, z, h);

                    // The floor.
                    string rule;
                    ushort expected;
                    bool beachTop = false, bankTop = false;
                    if (dry && h >= r.SnowLine[c] && def.neverSnows == 0){
                        rule = "snow";
                        bool foot = StepFoot(r, x, z);
                        expected = SnowGround(def, h, r.TreeLine[c], r.Rise[c], foot);
                        ushort cover = SnowCover(def, h, r.TreeLine[c], r.Rise[c], foot, r.SnowDepth[c]);
                        if (cover != 0) Assert.AreEqual(cover, VoxelAt(r, x, h + 1, z), $"{where}: no {Name(cover)} over the snow ground");
                    }
                    // A frozen river's bank (DEC-229): the under block with a snow layer, last in global-before.
                    else if (IsFrozenBank(r, x, z, h)){
                        rule = "frozen_bank";
                        expected = top;
                    }
                    // The floor patches come first under water: clay, gravel and sand by noise, which the oracle cannot see, so
                    // any of the three passes where it differs from the plain floor the rules below would give.
                    else if (depth >= 1 && FloorPatchBlocks.Contains(top) &&
                             top != (depth <= 3 && def.beachBlock != 0 ? def.beachBlock : def.underwaterTopBlock != 0 ? def.underwaterTopBlock : Top(def))){
                        rule = "floor_disk";
                        expected = top;
                    }
                    // The river bed (DEC-195): mud in a swamp, else sand, clay or gravel by ground_mix. The rule reads the
                    // river output bilinearly from the lattice; the test samples it at the column, so it accepts a bed block
                    // a little either side of the threshold.
                    else if (depth >= 1 && river[c] >= RiverBedMin - 0.1f && RiverBed(def).Contains(top)){
                        rule = "river_bed";
                        expected = top;
                    }
                    else if (depth >= 1 && river[c] >= RiverBedMin + 0.1f){
                        Assert.Fail($"{where}: river {river[c]:0.00}, the river_bed rule wants a bed block, found {Name(top)}");
                        return;
                    }
                    else if (depth >= 1 && depth <= 3 && def.beachBlock != 0){
                        rule = "shallow_floor";
                        expected = def.beachBlock;
                    }
                    else if (depth >= 1){
                        rule = "underwater_top";
                        expected = def.underwaterTopBlock != 0 ? def.underwaterTopBlock : Top(def);
                    }
                    else if (dry && r.Rise[c] >= 3 && h - WetY < 4 && def.rockBlock != 0 && WetWithin(r, x, z, 20) &&
                             Writes(def, def.rockBlock, top)){
                        rule = "shore_cliff";
                        expected = def.rockBlock;
                    }
                    else if (beachPossible && top == def.beachBlock){
                        rule = "beach";
                        expected = def.beachBlock;
                        beachTop = true;
                    }
                    else if (bankPossible && top == bankBlock){
                        rule = "bank";
                        expected = bankBlock;
                        bankTop = true;
                    }
                    // Steep slopes keep their top (DEC-177): only the layers under it turn to rock.
                    else if (alpine && def.rockBlock != 0){
                        rule = "alpine";
                        expected = def.rockBlock;
                    }
                    else if (def.forestFloorBlock != 0 && top == def.forestFloorBlock){
                        rule = "forest_floor";
                        expected = def.forestFloorBlock;
                    }
                    else if (!alpine && def.meadowGround != 0 && def.meadowBlock != 0 && !aboveAlpineGrass){
                        rule = "meadow";
                        expected = def.meadowBlock;
                    }
                    else{
                        rule = "top";
                        expected = Top(def);
                    }

                    // Ground variety (DEC-187, DEC-190) may replace the top, meadow or forest floor of a dry floor below the tree line,
                    // and the floor 4 or more blocks under water.
                    // DEC-204: steep floors of the grass biomes take the biome's rock in patches (ground_steep_rock).
                    if (top != expected && (GroundVariety.Contains(top) || steep && top == def.rockBlock) &&
                        (dry && !alpine && rule is "top" or "meadow" or "forest_floor" || rule == "underwater_top" && depth >= 4))
                        Count(dry ? "ground" : "underwater mix");
                    else{
                        Assert.IsTrue(Writes(def, expected, top), $"{where}: rule {rule} wants {Name(expected)}, found {Name(top)}");
                        Count(rule);
                    }

                    // The four voxels under the floor, while the run goes on.
                    for (int d = 1; d <= 5; d++){
                        int y = h - d;
                        if (!r.IsSolid(x, y, z)) break;
                        ushort under;
                        string underRule;
                        if (dry && r.Rise[c] >= 2 && y >= r.SnowLine[c] && def.neverSnows == 0 && def.rockBlock != 0 && d <= 4){
                            underRule = "snow rock";
                            under = def.rockBlock;
                        }
                        // A floor patch writes its block one voxel deep, also where it matches the plain floor; a top of the same block
                        // from underwater_mix has the under block below.
                        else if (depth >= 1 && d == 1 && FloorPatchBlocks.Contains(top) && VoxelAt(r, x, y, z) == top){
                            underRule = "floor_disk";
                            under = top;
                        }
                        else if (rule == "shore_cliff" && d <= 4){
                            underRule = "shore_cliff";
                            under = def.rockBlock;
                        }
                        // A steep frozen bank's floor is rock (frozen_bank_cliff), and so are the four voxels under it:
                        // frozen_bank writes only the floor, and shore_cliff (the same conditions) the voxels under it.
                        else if (rule == "frozen_bank" && r.Rise[c] >= 3 && h - WetY >= 0 && h - WetY < 4 && def.rockBlock != 0 && d <= 4){
                            underRule = "frozen_bank_cliff";
                            under = def.rockBlock;
                            if (d == 1) Count("frozen_bank_cliff (under)");
                        }
                        else if (bankTop && d <= 2){
                            underRule = "bank";
                            under = bankBlock;
                        }
                        else if (dry && beachTop && d <= 2){
                            underRule = "beach";
                            under = def.beachBlock;
                        }
                        else if ((rule == "snow" && beachPossible || rule == "frozen_bank" && (beachPossible || h - WetY <= 2 && WetWithin(r, x, z, 20))) &&
                                 d <= 2 && VoxelAt(r, x, y, z) == def.beachBlock){
                            underRule = "beach under snow";
                            under = def.beachBlock;
                        }
                        // Under a frozen or snowy bank's floor (written before) the bank rule still writes the two voxels below.
                        else if (rule is "snow" or "frozen_bank" && bankPossible && d <= 2 && VoxelAt(r, x, y, z) == bankBlock){
                            underRule = "bank under snow";
                            under = bankBlock;
                        }
                        // below_tree_line is a per-voxel test: the rock under an alpine top stops at the tree line.
                        else if (dry && !beachTop && (steep || y >= r.TreeLine[c]) && def.rockBlock != 0 && d <= 4){
                            underRule = steep ? "steep" : "alpine";
                            under = def.rockBlock;
                        }
                        else if (d <= 4){
                            underRule = "under";
                            under = Under(def);
                        }
                        else{
                            underRule = "stone";
                            under = def.stoneBlock;
                        }

                        ushort actual = VoxelAt(r, x, y, z);
                        Assert.IsTrue(Writes(def, under, actual), $"{where}, depth {d}: rule {underRule} wants {Name(under)}, found {Name(actual)}");
                        if (d == 1 && underRule == "steep") Count("steep (under)");
                    }
                }
            }

            TestContext.WriteLine(string.Join(", ", seen.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} {kv.Value}")));
            // Only the Mountain sets a MeadowBlock (alpine grass below y 200, DEC-257), so the sample chunks need not reach it.
            foreach (string rule in new[]{ "snow", "shallow_floor", "underwater_top", "beach", "steep (under)", "alpine", "top", "ground" })
                Assert.IsTrue(seen.ContainsKey(rule), $"no column took the {rule} rule in the sample chunks");
            Kind("coast");
            Kind("lowland");
            Kind("alpine");
        }

        #endregion

        /// <summary>The blocks the water floors take in noise patches.</summary>
        private readonly HashSet<ushort> FloorPatchBlocks = new();

        /// <summary>The <c>y_above</c> limit of the shipped meadow rule on the Mountain (DEC-257).</summary>
        private const int MountainGrassTop = 200;

        /// <summary>The amplitude of the shipped <c>tree_line_wobble</c> output, which wobbles that limit.</summary>
        private const int TreeLineWobble = 8;
    }
}
