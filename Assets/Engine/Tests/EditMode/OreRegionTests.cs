using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The ore distribution of WorldGen v2 (§10.6): the ore regions (a slow 2D noise per region row that scales the veins
    ///     of the rules naming it between 1 − Strength and 1 + Strength, world mean 1), the rows of the shipped settings
    ///     (the region groups, the gem homes) and the rarity ladder of the shipped amounts.
    /// </summary>
    [Category(TestAreas.Geology)]
    public class OreRegionTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";
        private const int Size = DensityLayout.ChunkSize;

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private FixtureVoxelIds _ids;
        private WorldGenSettings _settings;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _ids = new FixtureVoxelIds();
            _settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(_settings, ShippedSettingsPath);
            _worldGen = _settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _worldGen, _graph);
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        private static OreRuleDef Region(string name, float strength = .4f, float spread = .5f, float wavelength = 1024f){
            return new OreRuleDef{
                VeinsPerCell = 1f + strength,
                RegionStrength = strength,
                RegionInvWavelength = 1f / wavelength,
                RegionInvSpread = 1f / spread,
                RegionSalt = WorldGenConfigBuilder.RegionSalt(name)
            };
        }

        /// <summary>Region factors every 4 cell columns (64 blocks) over a square of <paramref name="cells" /> cell columns.</summary>
        private static float[] Factors(in OreRuleDef def, uint seed, int cells = 1600){
            List<float> f = new();
            for (int x = -cells / 2; x < cells / 2; x += 4)
            for (int z = -cells / 2; z < cells / 2; z += 4)
                f.Add(OreVeins.RegionFactor(new int2(x, z), def, seed));
            return f.ToArray();
        }

        #region The region noise

        /// <summary>
        ///     The factor stays within 1 ± Strength, its mean over 25.6 km² is 1 (the world total is kept), and both ends
        ///     are reached on a fair share of the land, so the regions are felt.
        /// </summary>
        [Test]
        public void RegionFactor_StaysInItsRangeAndAveragesOne(){
            OreRuleDef def = Region("Test");
            float[] f = Factors(def, 1337u);
            float mean = f.Average(), min = f.Min(), max = f.Max();
            float poor = f.Count(v => v <= .7f) / (float)f.Length, rich = f.Count(v => v >= 1.3f) / (float)f.Length;
            float[] sorted = f.OrderBy(v => v).ToArray();
            TestContext.WriteLine($"mean {mean:F4}, min {min:F3}, max {max:F3}, ≤ 0.7: {poor:P1}, ≥ 1.3: {rich:P1}, p10 {sorted[f.Length / 10]:F3}, p50 {sorted[f.Length / 2]:F3}, p90 {sorted[f.Length * 9 / 10]:F3}");
            Assert.GreaterOrEqual(min, .6f - 1e-5f);
            Assert.LessOrEqual(max, 1.4f + 1e-5f);
            Assert.AreEqual(1f, mean, .02f, "the world mean stays 1");
            Assert.Greater(poor, .1f, "poor land exists");
            Assert.Greater(rich, .1f, "rich land exists");
        }

        /// <summary>The share a region keeps is its factor over the richest land's; a rule without a region keeps every vein.</summary>
        [Test]
        public void RegionShare_IsTheFactorOverTheRichestLand(){
            OreRuleDef def = Region("Test");
            for (int k = 0; k < 50; k++){
                int2 c = new(k * 37 - 900, k * 53 - 1300);
                Assert.AreEqual(OreVeins.RegionFactor(c, def, 7u) / 1.4f, OreVeins.RegionShare(c, def, 7u), 1e-6f);
            }

            OreRuleDef none = default;
            Assert.IsFalse(none.HasRegion);
            Assert.AreEqual(1f, OreVeins.RegionFactor(new int2(3, 4), none, 7u));
            Assert.AreEqual(1f, OreVeins.RegionShare(new int2(3, 4), none, 7u));
        }

        /// <summary>Rules that name the same row share its noise; another row's noise is unrelated (correlation near 0).</summary>
        [Test]
        public void RegionFactor_SameRowSameNoise_OtherRowOtherNoise(){
            float[] a = Factors(Region("CopperGold"), 1337u, 800), b = Factors(Region("CopperGold"), 1337u, 800), c = Factors(Region("Tin"), 1337u, 800);
            CollectionAssert.AreEqual(a, b);
            float ma = a.Average(), mc = c.Average();
            float cov = a.Zip(c, (x, y) => (x - ma) * (y - mc)).Sum();
            float corr = cov / math.sqrt(a.Sum(x => (x - ma) * (x - ma)) * c.Sum(y => (y - mc) * (y - mc)));
            TestContext.WriteLine($"correlation CopperGold / Tin {corr:F4}; CopperGold {ma:F3} {a.Min():F2}…{a.Max():F2}, Tin {mc:F3} {c.Min():F2}…{c.Max():F2}");
            Assert.Greater(c.Max() - c.Min(), .5f, "the other row varies too");
            Assert.Less(math.abs(corr), .2f);
        }

        /// <summary>The salt depends on the row's name only, so reordering the rows does not move a region.</summary>
        [Test]
        public void RegionSalt_FollowsTheName(){
            Assert.AreEqual(WorldGenConfigBuilder.RegionSalt("Iron"), WorldGenConfigBuilder.RegionSalt("Iron"));
            Assert.AreNotEqual(WorldGenConfigBuilder.RegionSalt("Iron"), WorldGenConfigBuilder.RegionSalt("Coal"));
        }

        /// <summary>
        ///     A region only drops veins: one rule with its region places a subset of the voxels the same rule places with
        ///     every vein kept (the richest land's count everywhere), and fewer of them.
        /// </summary>
        [Test]
        public void Region_OnlyDropsVeins(){
            OreRuleDef rule = _worldGen.Caves.Ores.ToArray().First(r => r.HasRegion && r.Shape == OreShape.Cluster && !r.FiltersBiomes);
            OreRuleDef everywhere = rule;
            everywhere.RegionStrength = 0f;
            long regional = 0, all = 0;
            foreach (int2 origin in DensityFixture.Classes.SelectMany(c => DensityFixture.Chunks(c).Take(2)).Select(c => c * Size)){
                using DensityProbeResult a = Run(rule, origin);
                using DensityProbeResult b = Run(everywhere, origin);
                for (int i = 0; i < a.Voxels.Length; i++){
                    bool ore = a.Voxels[i] == rule.Ore || (rule.DeepOre != 0 && a.Voxels[i] == rule.DeepOre);
                    bool oreAll = b.Voxels[i] == rule.Ore || (rule.DeepOre != 0 && b.Voxels[i] == rule.DeepOre);
                    if (ore){
                        regional++;
                        Assert.AreEqual(b.Voxels[i], a.Voxels[i], $"chunk {origin} voxel {i}: an ore the full rule does not place");
                    }

                    if (oreAll) all++;
                }
            }

            TestContext.WriteLine($"{_ids.Name(rule.Ore)}: {regional} with the region, {all} with every vein kept");
            Assert.Greater(regional, 0);
            Assert.Less(regional, all);
        }

        private DensityProbeResult Run(OreRuleDef rule, int2 origin){
            WorldGenConfig one = _worldGen;
            one.Caves.Ores = new NativeArray<OreRuleDef>(new[]{ rule }, Allocator.Persistent);
            try{
                return DensityProbe.Run(_graph, one, origin);
            }
            finally{
                one.Caves.Ores.Dispose();
            }
        }

        #endregion

        #region Settings

        /// <summary>A rule naming no row, a row without a name, a name used twice and a wavelength of 0 are reported.</summary>
        [Test]
        public void Validator_ReportsBadRegionRows(){
            CaveSettings c = new(){
                OreRegions = new List<OreRegion>{ new(){ Name = "A" }, new(){ Name = "A" }, new(){ Name = "", Wavelength = 0f } },
                DensityOres = new List<OreRule>{ new(){ Region = "A" }, new(){ Region = "Missing" }, new(){ Region = "" } }
            };
            List<(string field, string problem)> errors = c.InvalidRanges().ToList();
            TestContext.WriteLine(string.Join("\n", errors.Select(e => $"{e.field} {e.problem}")));
            Assert.IsTrue(errors.Any(e => e.field == "OreRegions[1].Name" && e.problem.Contains("twice")));
            Assert.IsTrue(errors.Any(e => e.field == "OreRegions[2].Name"));
            Assert.IsTrue(errors.Any(e => e.field == "OreRegions[2].Wavelength"));
            Assert.IsTrue(errors.Any(e => e.field == "DensityOres[1].Region" && e.problem.Contains("Missing")));
            Assert.IsFalse(errors.Any(e => e.field == "DensityOres[0].Region" || e.field == "DensityOres[2].Region"));
        }

        /// <summary>
        ///     Every shipped ore and swap row has a salt of its own, the ore rules take it over, and a new row in the middle of a
        ///     list leaves the others' salts alone, so their veins and lenses stay where they are.
        /// </summary>
        [Test]
        public void Shipped_RowsHaveTheirOwnSalts_ANewRowMovesNoOther(){
            CaveSettings caves = _settings.Caves;
            foreach (int[] salts in new[]{ caves.DensityOres.Select(r => r.Salt).ToArray(), caves.SwapRows.Select(r => r.Salt).ToArray() }){
                Assert.IsTrue(salts.All(s => s >= 0), "every shipped row has a salt: " + string.Join(" ", salts));
                CollectionAssert.AllItemsAreUnique(salts);
            }

            CollectionAssert.AreEqual(caves.DensityOres.Select(r => r.Salt), _worldGen.Caves.Ores.ToArray().Select(d => d.Salt));

            WorldGenSettings more = UnityEngine.Object.Instantiate(_settings);
            try{
                OreRule ore = UnityEngine.JsonUtility.FromJson<OreRule>(UnityEngine.JsonUtility.ToJson(caves.DensityOres[0]));
                ore.Salt = 1000;
                more.Caves.DensityOres.Insert(5, ore);
                CaveSwapRow lens = UnityEngine.JsonUtility.FromJson<CaveSwapRow>(UnityEngine.JsonUtility.ToJson(caves.SwapRows[0]));
                lens.Salt = 1000;
                more.Caves.SwapRows.Insert(3, lens);
                using WorldGenConfig config = more.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
                List<OreRuleDef> ores = config.Caves.Ores.ToArray().ToList();
                Assert.AreEqual(1000, ores[5].Salt);
                ores.RemoveAt(5);
                CollectionAssert.AreEqual(_worldGen.Caves.Ores.ToArray(), ores, "the other ore rules");
                uint[] before = _worldGen.Caves.SwapRows.ToArray().Select(d => d.Salt).ToArray(), after = config.Caves.SwapRows.ToArray().Select(d => d.Salt).ToArray();
                Assert.AreEqual(before.Length + 1, after.Length);
                CollectionAssert.IsSubsetOf(before, after, "the other lenses");

                more.Caves.DensityOres[0].Ore = null;
                more.Caves.DensityOres[1].Salt = -1;
                using WorldGenConfig gap = more.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
                Assert.AreEqual(1, gap.Caves.Ores[0].Salt, "a row without a salt takes its place in the list, whatever row before it is empty");
            }
            finally{
                UnityEngine.Object.DestroyImmediate(more);
            }
        }

        /// <summary>Two rows with one salt are an error, also when one of them takes its place in the list; rows without salts are none.</summary>
        [Test]
        public void Validator_ReportsSharedSalts(){
            CaveSettings c = new(){
                DensityOres = new List<OreRule>{ new(), new(){ Salt = 7 }, new(){ Salt = 7 }, new(){ Salt = 0 } },
                SwapRows = new List<CaveSwapRow>{ new(), new(), new(){ Salt = 1 } }
            };
            string[] fields = c.InvalidRanges().Select(e => e.field).Where(f => f.EndsWith(".Salt")).ToArray();
            CollectionAssert.AreEquivalent(new[]{ "DensityOres[2].Salt", "DensityOres[3].Salt", "SwapRows[2].Salt" }, fields);
        }

        private IEnumerable<OreRule> Rules(string ore){
            return _settings.Caves.DensityOres.Where(r => r.Ore && r.Ore.name == ore);
        }

        /// <summary>
        ///     The shipped region groups: copper, gold and silver share one row (porphyry belts), ruby and sapphire one
        ///     (corundum), every other ore its own; the deposits have none. Every shipped row is felt but subtle.
        /// </summary>
        [Test]
        public void Shipped_RegionGroups(){
            string Group(string ore){
                string[] names = Rules(ore).Select(r => r.Region).Distinct().ToArray();
                Assert.AreEqual(1, names.Length, $"{ore}: every rule of an ore names the same region, got {string.Join(", ", names)}");
                return names[0];
            }

            string copper = Group("StoneCopperOre");
            Assert.IsNotEmpty(copper);
            Assert.AreEqual(copper, Group("StoneGoldOre"));
            Assert.AreEqual(copper, Group("StoneSilverOre"));
            string corundum = Group("StoneRubyOre");
            Assert.IsNotEmpty(corundum);
            Assert.AreEqual(corundum, Group("StoneSapphireOre"));
            string[] own = new[]{ "StoneCoalOre", "StoneIronBrownOre", "StoneTinOre", "StoneLapisOre", "StoneDiamondOre", "StoneEmeraldOre" }.Select(Group).ToArray();
            Assert.IsTrue(own.All(n => !string.IsNullOrEmpty(n)));
            Assert.AreEqual(own.Length + 2, own.Append(copper).Append(corundum).Distinct().Count(), "the other ores each have their own region");
            Assert.IsTrue(_settings.Caves.DensityOres.Where(r => r.Hosts == OreHosts.AnyRock).All(r => string.IsNullOrEmpty(r.Region)), "deposits have no region");
            foreach (OreRegion row in _settings.Caves.OreRegions){
                Assert.Greater(row.Strength, 0f, row.Name);
                Assert.LessOrEqual(row.Strength, .5f, $"{row.Name}: the regions stay subtle");
            }
        }

        /// <summary>
        ///     Each gem has its own home: emerald the Mountain (and its child, the cloud forest), ruby Jungle and Savanna, sapphire Taiga (the cold biome), so no two
        ///     gems share a biome; the config builder resolves the same masks.
        /// </summary>
        [Test]
        public void Shipped_GemsHaveTheirOwnHomes(){
            Dictionary<string, string[]> homes = new(){
                ["StoneEmeraldOre"] = new[]{ "Mountain", "CloudForest" },
                ["StoneRubyOre"] = new[]{ "Jungle", "Savanna" },
                ["StoneSapphireOre"] = new[]{ "Taiga" }
            };
            foreach ((string gem, string[] biomes) in homes){
                OreRule[] rules = Rules(gem).ToArray();
                Assert.IsNotEmpty(rules, gem);
                foreach (OreRule r in rules)
                    CollectionAssert.AreEquivalent(biomes, r.Biomes.Select(b => b.name).ToArray(), gem);
            }

            OreRuleDef[] defs = _worldGen.Caves.Ores.ToArray();
            uint Mask(string gem) => defs.Where(d => d.Ore == _ids.ByName("std:" + gem)).Select(d => d.BiomeMask).Distinct().Single();
            uint emerald = Mask("StoneEmeraldOre"), ruby = Mask("StoneRubyOre"), sapphire = Mask("StoneSapphireOre");
            Assert.AreEqual(0u, emerald & ruby);
            Assert.AreEqual(0u, emerald & sapphire);
            Assert.AreEqual(0u, ruby & sapphire);
        }

        /// <summary>The cells hold the richest land's count: the config's VeinsPerCell is the setting's mean · (1 + Strength).</summary>
        [Test]
        public void Shipped_VeinsPerCellIsTheMeanTimesTheRichestLand(){
            List<OreRule> rules = _settings.Caves.DensityOres;
            OreRuleDef[] defs = _worldGen.Caves.Ores.ToArray();
            Assert.AreEqual(rules.Count, defs.Length, "every shipped rule resolves");
            for (int i = 0; i < defs.Length; i++){
                OreRegion row = string.IsNullOrEmpty(rules[i].Region) ? null : _settings.Caves.OreRegions.First(g => g.Name == rules[i].Region);
                float strength = row?.Strength ?? 0f;
                Assert.AreEqual(strength, defs[i].RegionStrength, 1e-6f, $"rule {i}");
                Assert.AreEqual(rules[i].VeinsPerCell * (1f + strength), defs[i].VeinsPerCell, 1e-5f, $"rule {i}");
            }
        }

        #endregion

        #region The ladder

        /// <summary>
        ///     The rarity ladder of the shipped amounts (stone and deep variant together, the regions off so the fixture's
        ///     spots do not decide it) over every fixture chunk: coal ≥ iron &gt; copper &gt; tin &gt; silver &gt; gold &gt;
        ///     lapis &gt; diamond. The amounts per km² are on the cave report.
        /// </summary>
        [Test]
        public void Shipped_OresFollowTheLadder(){
            WorldGenConfig flat = _worldGen;
            OreRuleDef[] defs = _worldGen.Caves.Ores.ToArray();
            for (int i = 0; i < defs.Length; i++){
                defs[i].VeinsPerCell /= 1f + defs[i].RegionStrength;
                defs[i].RegionStrength = 0f;
            }

            flat.Caves.Ores = new NativeArray<OreRuleDef>(defs, Allocator.Persistent);
            string[] ladder ={ "Coal", "IronBrown", "Copper", "Tin", "Silver", "Gold", "Lapis", "Diamond" };
            Dictionary<ushort, int> ore = new();
            for (int k = 0; k < ladder.Length; k++){
                ore[(ushort)_ids.ByName($"std:Stone{ladder[k]}Ore")] = k;
                ore[(ushort)_ids.ByName($"std:DeepSlate{(ladder[k] == "IronBrown" ? "Iron" : ladder[k])}Ore")] = k;
            }

            long[] n = new long[ladder.Length];
            try{
                foreach (int2 origin in DensityFixture.AllChunks().Select(e => e.Chunk * Size)){
                    using DensityProbeResult r = DensityProbe.Run(_graph, flat, origin);
                    foreach (ushort v in r.Voxels)
                        if (ore.TryGetValue(v, out int k)) n[k]++;
                }
            }
            finally{
                flat.Caves.Ores.Dispose();
            }

            TestContext.WriteLine(string.Join(", ", ladder.Select((o, k) => $"{o} {n[k]}")));
            Assert.GreaterOrEqual(n[0], n[1], "coal ≥ iron");
            for (int k = 1; k < ladder.Length - 1; k++) Assert.Greater(n[k], n[k + 1], $"{ladder[k]} > {ladder[k + 1]}");
            Assert.Greater(n[7], 0, "diamonds exist");
        }

        #endregion
    }
}
