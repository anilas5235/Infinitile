using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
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
    ///     The ores in pale rock (WorldGen v2 §10.6): in limestone, in the calcite and flowstone lenses and under the karst
    ///     caves' flowstone and dripstone an ore takes its limestone version, at every height. Seed 1337, shipped settings.
    /// </summary>
    [Category(TestAreas.Geology)]
    public class LimeOreTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>A place rich in karst caves (<see cref="CaveBiomeTests" />), and one in ice and one in mossy caves, whose rock is not pale.</summary>
        private static readonly int2 Karst = new(2880, -1152), Ice = new(-1728, 1728), Mossy = new(1728, -3456);

        public enum Caves{ Karst, Ice, Mossy }

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _config;
        private FixtureVoxelIds _ids;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            _graph = compile.Graph;
            _ids = new FixtureVoxelIds();
            _config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath)
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
            _config.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _config, _graph);
            // The pieces that stand and hang in the caves cover rock and ores alike.
            _config.Caves.Decor.Enabled = false;
        }

        [OneTimeTearDown]
        public void TearDown(){
            _config.Dispose();
            _graph?.Dispose();
        }

        private ushort Lime(ushort ore){
            return ore < _config.Caves.LimeOre.Length ? _config.Caves.LimeOre[ore] : (ushort)0;
        }

        private bool Pale(ushort rock){
            return rock < _config.Caves.LimeRock.Length && _config.Caves.LimeRock[rock] != 0;
        }

        /// <summary>
        ///     The rules with every ore that has a limestone version switched off, or every rule (<paramref name="none" />). The rules keep
        ///     their places, which their veins hang on.
        /// </summary>
        private NativeArray<OreRuleDef> Rules(bool none){
            OreRuleDef[] rules = _config.Caves.Ores.ToArray();
            for (int r = 0; r < rules.Length; r++)
                if (none || Lime(rules[r].Ore) != 0) rules[r].VeinsPerCell = 0f;
            return new NativeArray<OreRuleDef>(rules, Allocator.Persistent);
        }

        private static IEnumerable<int2> Around(int2 origin, int side){
            for (int k = 0; k < side * side; k++) yield return origin + new int2(k % side - side / 2, k / side - side / 2) * N;
        }

        /// <summary>Every ore with a deep variant has a limestone version, its deep variant the same one, and no two ores share one.</summary>
        [Test]
        public void EveryOre_HasALimestoneVersion(){
            CaveConfig c = _config.Caves;
            Dictionary<ushort, ushort> oreOf = new();
            foreach (OreRuleDef rule in c.Ores){
                if (rule.Hosts != OreHosts.Rock) continue;
                ushort lime = Lime(rule.Ore);
                Assert.AreNotEqual(0, lime, _ids.Name(rule.Ore));
                Assert.AreEqual("std:Limestone" + _ids.Name(rule.Ore).Replace("std:Stone", "").Replace("Brown", ""), _ids.Name(lime));
                if (rule.DeepOre != 0) Assert.AreEqual(lime, Lime(rule.DeepOre), _ids.Name(rule.DeepOre));
                if (oreOf.TryGetValue(lime, out ushort other)) Assert.AreEqual(other, rule.Ore, _ids.Name(lime));
                oreOf[lime] = rule.Ore;
                Assert.AreEqual(0, Lime(lime), "the version has none itself");
                Assert.IsFalse(lime < c.HostClass.Length && c.HostClass[lime] != 0, "a version is no host");
            }

            Assert.AreEqual(11, oreOf.Count);
            foreach (string rock in new[]{ "std:Limestone", "std:Calcite", "std:Flowstone", "std:Dripstone" })
                Assert.IsTrue(Pale((ushort)_ids.ByName(rock)), rock);
            Assert.AreEqual(CaveConfig.LimeHost, c.LimeRock[_ids.ByName("std:Limestone")]);
            Assert.AreEqual(CaveConfig.LimeLens, c.LimeRock[_ids.ByName("std:Calcite")]);
        }

        /// <summary>
        ///     Against the same chunks without the ores: where pale rock lies in that world an ore has its limestone version, and in
        ///     any other rock it never has. The rock deposits stay in both worlds, since an ore may lie in one that lies in
        ///     limestone; the large veins stand alone, without deposits and ores in their filler. A cave row or a pool that lays other
        ///     rock (magma, clay) over limestone leaves its ore as it is.
        /// </summary>
        [Test]
        public void Ores_TakeTheVersionOfTheirRock([Values] Caves caves, [Values(true, false)] bool veins){
            WorldGenConfig full = _config, bare = _config;
            full.Caves.LargeVeins = veins;
            bare.Caves.LargeVeins = false;
            bare.Caves.Ores = Rules(veins);
            if (veins) full.Caves.Ores = bare.Caves.Ores;
            HashSet<ushort> versions = _config.Caves.LimeOre.Where(v => v != 0).ToHashSet();
            HashSet<ushort> covers = _config.Caves.DressRows.Select(d => d.Voxel).Append(_config.Caves.PoolClay).Append(_config.Caves.PoolIce).Where(v => !Pale(v)).ToHashSet();
            Dictionary<string, int> into = new();
            StringBuilder wrong = new();
            int failures = 0, pale = 0, deep = 0;
            try{
                IEnumerable<int2> chunks = Around(caves switch{ Caves.Karst => Karst, Caves.Ice => Ice, _ => Mossy }, 5);
                foreach ((DensityProbeResult rock, DensityProbeResult ores) in Probes.Pairs(_graph, bare, full, chunks)){
                    int2 at = rock.Origin;
                    for (int i = 0; i < DensityLayout.Voxels; i++){
                        if (i % H == 0 && Probes.SameVoxels(rock, i / H, ores, i / H)){
                            i += H - 1;
                            continue;
                        }

                        ushort was = rock.Voxels[i], now = ores.Voxels[i];
                        // A coal seam of the strata is there without the ores too.
                        if (was == now) continue;
                        bool version = versions.Contains(now);
                        if (!version && Lime(now) == 0) continue;
                        string key = $"{_ids.Name(was)} -> {_ids.Name(now)}";
                        into[key] = into.TryGetValue(key, out int n) ? n + 1 : 1;
                        if (version){
                            pale++;
                            if (i % H < _config.Caves.DeepSlateFull) deep++;
                        }

                        if (version != Pale(was) && !(version && covers.Contains(was)) && failures++ < 12) wrong.AppendLine($"  ({at.x + i / H / N}, {i % H}, {at.y + i / H % N}): {key}");
                    }
                }
            }
            finally{
                bare.Caves.Ores.Dispose();
            }

            TestContext.WriteLine($"{pale} in pale rock, {deep} of them in the deep slate's heights\n" + string.Join("\n", into.OrderByDescending(e => e.Value).Take(40).Select(e => $"  {e.Key}: {e.Value}")));
            Assert.AreEqual(0, failures, wrong.ToString());
            if (caves != Caves.Karst) return;
            Assert.Greater(pale, 0);
            if (veins) return;
            Assert.Greater(deep, 0);
            foreach (string lens in new[]{ "std:Calcite", "std:Flowstone", "std:Dripstone" })
                Assert.IsTrue(into.Keys.Any(k => k.StartsWith(lens + " ") && k.Contains("std:Limestone")), "no ore in " + lens);
        }

        /// <summary>
        ///     Against the same settings without limestone versions only ores change, each into its own version, and lens rock that
        ///     now takes ore, in a large vein a raw block too. The veins themselves do not move, and their filler stays out of the lenses.
        ///     Ores and large veins apart.
        /// </summary>
        [Test]
        public void TheVersions_MoveNoVein([Values(true, false)] bool large){
            WorldGenConfig now = _config;
            now.Caves.LargeVeins = large;
            now.Caves.Ores = large ? Rules(true) : new NativeArray<OreRuleDef>(_config.Caves.Ores, Allocator.Persistent);
            WorldGenConfig old = now;
            old.Caves.LimeOre = new NativeArray<ushort>(1, Allocator.Persistent);
            old.Caves.LimeRock = new NativeArray<byte>(1, Allocator.Persistent);
            Dictionary<string, int> into = new();
            StringBuilder wrong = new();
            int failures = 0;
            HashSet<ushort> versions = _config.Caves.LimeOre.Where(v => v != 0).ToHashSet(), veins = new();
            foreach (LargeVeinDef d in new[]{ _config.Caves.VeinPositive, _config.Caves.VeinNegative, _config.Caves.VeinThird }){
                veins.Add(d.Raw);
            }

            try{
                foreach (int2 at in Around(Karst, 5)){
                    using DensityProbeResult a = DensityProbe.Run(_graph, old, at);
                    using DensityProbeResult b = DensityProbe.Run(_graph, now, at);
                    for (int i = 0; i < DensityLayout.Voxels; i++){
                        ushort was = a.Voxels[i], has = b.Voxels[i];
                        if (was == has) continue;
                        string key = $"{_ids.Name(was)} -> {_ids.Name(has)}";
                        into[key] = into.TryGetValue(key, out int n) ? n + 1 : 1;
                        bool own = Lime(was) != 0 && Lime(was) == has, lens = Pale(was) && (versions.Contains(has) || large && veins.Contains(has));
                        if (!own && !lens && failures++ < 12) wrong.AppendLine($"  ({at.x + i / H / N}, {i % H}, {at.y + i / H % N}): {key}");
                    }
                }
            }
            finally{
                old.Caves.LimeOre.Dispose();
                old.Caves.LimeRock.Dispose();
                now.Caves.Ores.Dispose();
            }

            TestContext.WriteLine(string.Join("\n", into.OrderByDescending(e => e.Value).Select(e => $"  {e.Key}: {e.Value}")));
            Assert.Greater(into.Count, 0);
            Assert.AreEqual(0, failures, wrong.ToString());
        }

        /// <summary>
        ///     Against the same karst caves without their dressing, whose rock is grey and black: the lenses and the cave rows lose next
        ///     to none of its ores. The calcite where a geode may lie takes none, which is the little that goes.
        /// </summary>
        [Test]
        public void TheDressing_LosesNoOres(){
            WorldGenConfig plain = _config, dressed = _config;
            plain.Caves.LargeVeins = dressed.Caves.LargeVeins = false;
            plain.Caves.Dressing = false;
            HashSet<ushort> versions = _config.Caves.LimeOre.Where(v => v != 0).ToHashSet();
            Dictionary<string, int> into = new();
            int ores = 0, lost = 0;
            foreach (int2 at in Around(Karst, 5)){
                using DensityProbeResult a = DensityProbe.Run(_graph, plain, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, dressed, at);
                for (int i = 0; i < DensityLayout.Voxels; i++){
                    if (Lime(a.Voxels[i]) == 0 && !versions.Contains(a.Voxels[i])) continue;
                    ores++;
                    ushort now = b.Voxels[i];
                    if (Lime(now) != 0 || versions.Contains(now)) continue;
                    lost++;
                    string key = now == 0 ? "air" : _ids.Name(now);
                    into[key] = into.TryGetValue(key, out int n) ? n + 1 : 1;
                }
            }

            string text = $"{ores} ores, {lost} lost: " + string.Join(", ", into.OrderByDescending(e => e.Value).Select(e => $"{e.Key} {e.Value}"));
            TestContext.WriteLine(text);
            Assert.Greater(ores, 1000);
            Assert.LessOrEqual(lost, .02f * ores, text);
        }

        /// <summary>A volcano's body takes a limestone version for foreign rock and makes it the deepslate kind of its ore.</summary>
        [Test]
        public void TheVolcanoes_KnowTheVersions(){
            Assert.IsTrue(_config.VolcanoBody.On);
            foreach (OreRuleDef rule in _config.Caves.Ores){
                ushort lime = Lime(rule.Ore);
                if (lime == 0) continue;
                Assert.Less(lime, _config.VolcanoBody.Foreign.Length, _ids.Name(lime));
                Assert.AreNotEqual(0, _config.VolcanoBody.Foreign[lime], _ids.Name(lime));
                Assert.AreEqual(_config.VolcanoBody.Deep[rule.Ore], _config.VolcanoBody.Deep[lime], _ids.Name(lime));
                if (rule.DeepOre != 0) Assert.AreEqual(rule.DeepOre, _config.VolcanoBody.Deep[lime], _ids.Name(lime));
            }
        }

        /// <summary>The calcite shell of a geode takes no ore, also with a geode in every cell; the crystal and the hollow neither.</summary>
        [Test]
        public void Geodes_KeepTheirShells(){
            WorldGenConfig many = _config;
            many.Caves.GeodeChance = 1f;
            many.Caves.LargeVeins = false;
            // Without the lenses all calcite is a geode's.
            many.Caves.SwapRows = new NativeArray<CaveSwapDef>(0, Allocator.Persistent);
            many.Caves.RimstoneChance = 0f;
            WorldGenConfig bare = many;
            bare.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            int shell = 0, ored = 0;
            try{
                foreach (int2 at in Around(Karst, 3)){
                    using DensityProbeResult a = DensityProbe.Run(_graph, bare, at);
                    using DensityProbeResult b = DensityProbe.Run(_graph, many, at);
                    for (int i = 0; i < DensityLayout.Voxels; i++){
                        if (a.Voxels[i] != _config.Caves.GeodeMiddle) continue;
                        shell++;
                        if (b.Voxels[i] != a.Voxels[i]) ored++;
                    }
                }
            }
            finally{
                many.Caves.SwapRows.Dispose();
                bare.Caves.Ores.Dispose();
            }

            TestContext.WriteLine($"{shell} shell voxels, {ored} changed by the ores");
            Assert.Greater(shell, 1000);
            Assert.AreEqual(0, ored);
        }
    }
}
