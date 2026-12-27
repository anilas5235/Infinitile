using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The flora pass with template plants, once with the shipped sets and once with one test set on every tree,
    ///     structure and template rule of the shipped biomes (in memory, swaps cleared, restored after): the decisions and anchors a
    ///     chunk computes for its ring equal the owning chunk's, so template plants crossing a border match on both
    ///     sides, and the pass writes only flora and template voxels.
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    [Category(TestAreas.Flora)]
    public class DensityTemplateFloraTests{
        private const int Size = DensityLayout.ChunkSize;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private FixtureVoxelIds _ids;
        private TextAsset _set;
        private readonly bool _shipped;
        private readonly List<(FloraRule rule, TextAsset set, TemplateSwap[] swaps)> _wired = new();
        private readonly Dictionary<int2, DensityProbeResult> _probes = new();

        public DensityTemplateFloraTests(bool shipped){
            _shipped = shipped;
        }

        [OneTimeSetUp]
        public void SetUp(){
            if (!_shipped){
                PlantTemplateLibrary.Extra["TestOak_A"] = PlantTemplateTests.OakJson;
                _set = new TextAsset(PlantTemplateTests.OakSetJson){ name = "TestOak.set" };
                foreach (string guid in AssetDatabase.FindAssets("t:Biome")){
                    Biome biome = AssetDatabase.LoadAssetAtPath<Biome>(AssetDatabase.GUIDToAssetPath(guid));
                    if (!biome || biome.FloraRules == null) continue;
                    foreach (FloraRule rule in biome.FloraRules)
                        if (rule != null && (rule.SpeciesTree || rule.SpeciesStructure || rule.TemplateSet)){
                            _wired.Add((rule, rule.TemplateSet, rule.TemplateSwaps));
                            rule.TemplateSet = _set;
                            rule.TemplateSwaps = null;
                        }
                }

                Assert.IsNotEmpty(_wired, "the shipped biomes have tree rules");
            }

            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _ids = new FixtureVoxelIds();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, inLiquidOf: _ids.InLiquidOf);
            _worldGen.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _worldGen, _graph);
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (DensityProbeResult p in _probes.Values) p.Dispose();
            _probes.Clear();
            _graph?.Dispose();
            _worldGen.Dispose();
            foreach ((FloraRule rule, TextAsset set, TemplateSwap[] swaps) in _wired){
                rule.TemplateSet = set;
                rule.TemplateSwaps = swaps;
            }

            _wired.Clear();
            if (!_shipped) PlantTemplateLibrary.Extra.Remove("TestOak_A");
            if (_set) Object.DestroyImmediate(_set);
        }

        private static IEnumerable<int2> Centres(){
            // The last two: a desert lake and a wide desert river, with the palm groups of their shores.
            return new[]{ DensityChunkClass.Lowland, DensityChunkClass.Massif }.Select(c => DensityFixture.Chunks(c)[0]).Append(new int2(-172, 1)).Append(new int2(-66, -92));
        }

        private DensityProbeResult Probe(int2 chunk){
            if (!_probes.TryGetValue(chunk, out DensityProbeResult p)){
                p = DensityProbe.RunFlora(_graph, _worldGen, chunk * Size);
                _probes[chunk] = p;
            }

            return p;
        }

        private static int2 Owner(int x, int z, out int lx, out int lz){
            int2 d = new(x < 0 ? -1 : x >= Size ? 1 : 0, z < 0 ? -1 : z >= Size ? 1 : 0);
            lx = x - d.x * Size;
            lz = z - d.y * Size;
            return d;
        }

        [Test]
        public void Config_UsesASetOnEveryTreeAndStructureRule(){
            if (_shipped) Assert.GreaterOrEqual(_worldGen.Templates.Sets.Length, 11, "a set per tree, bush, boulder and log kind");
            else{
                // Voxel rules with a set of their own (the icebergs) keep it; every tree and structure rule shares the test set.
                int kept = AssetDatabase.FindAssets("t:Biome")
                    .Select(g => AssetDatabase.LoadAssetAtPath<Biome>(AssetDatabase.GUIDToAssetPath(g)))
                    .Where(b => b && b.FloraRules != null)
                    .SelectMany(b => b.FloraRules)
                    .Where(rule => rule != null && rule.SpeciesVoxel && rule.TemplateSet && rule.TemplateSet != _set)
                    .Select(rule => rule.TemplateSet).Distinct().Count();
                // The geothermal fields' dead trees (DEC-858) and the warm islands' palms (DEC-869) keep their own sets too.
                int dead = _worldGen.FloraDeadTree > 0 ? 1 : 0, palms = _worldGen.FloraPalm > 0 ? 1 : 0;
                Assert.AreEqual(1 + kept + dead + palms, _worldGen.Templates.Sets.Length,
                    "one set shared by every tree and structure rule, plus the voxel rules', the dead trees' and the palms' own");
            }
            int rules = 0;
            for (int i = 0; i < _worldGen.FloraRules.Length; i++){
                FloraRuleDef d = _worldGen.FloraRules[i];
                Assert.AreEqual((-1, -1), (d.Tree, d.Structure), $"rule {i}: no procedural tree or structure");
                if (d.TemplateSet < 0) continue;
                rules++;
                Assert.AreEqual(1, (int)d.MultiBlock, $"rule {i} is a template plant");
            }

            Assert.Greater(rules, 0);
            for (int s = 0; s < _worldGen.Templates.Sets.Length; s++)
                Assert.LessOrEqual(_worldGen.Templates.Sets[s].Reach, PlantTemplate.MaxExtent, $"set {s}");
            Assert.LessOrEqual(_worldGen.FloraReach, PlantTemplate.MaxExtent, "the reach stays within 8");
            Assert.LessOrEqual(_worldGen.FloraPadding, DensityLayout.FloraRing, "the padding fits the ring");
        }

        [Test]
        public void Ring_TemplateDecisionsEqualTheOwningChunks(){
            List<string> failures = new();
            int pad = _worldGen.FloraPadding, reach = _worldGen.FloraReach, side = FloraPass.ProbeGridSide, off = DensityLayout.FloraRing;
            long templateAnchors = 0;
            foreach (int2 centre in Centres()){
                DensityProbeResult a = Probe(centre);
                for (int x = -reach; x < Size + reach; x++)
                for (int z = -reach; z < Size + reach; z++){
                    int2 d = Owner(x, z, out int lx, out int lz);
                    if (d.Equals(int2.zero)) continue;
                    DensityProbeResult b = Probe(centre + d);
                    int ia = (x + off) * side + z + off, ib = (lx + off) * side + lz + off;
                    int ruleA = a.FloraRule[ia], ruleB = FloraPlacement.IsMultiBlock(b.FloraRule[ib], _worldGen) ? b.FloraRule[ib] : -1;
                    string where = $"chunk {centre}, column ({x}, {z})";
                    if (ruleA != ruleB) failures.Add($"{where}: ring rule {ruleA}, owner rule {ruleB}");
                    else if (ruleA >= 0 && a.FloraTop[ia] != b.FloraTop[ib]) failures.Add($"{where}: ring top {a.FloraTop[ia]}, owner top {b.FloraTop[ib]}");
                    if (a.FloraAnchor[ia] != b.FloraAnchor[ib]) failures.Add($"{where}: ring anchor {a.FloraAnchor[ia]}, owner anchor {b.FloraAnchor[ib]}");
                    else if (a.FloraAnchor[ia] != 0 && ruleA >= 0 && _worldGen.FloraRules[ruleA].TemplateSet >= 0) templateAnchors++;
                }
            }

            Assert.IsEmpty(failures, $"{failures.Count} decisions differ:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(templateAnchors, 0, "the rings hold template anchors");
            TestContext.WriteLine($"{templateAnchors} template anchors in the rings (padding {pad})");
        }

        /// <summary>Every voxel the pass changes is a flora voxel or a voxel of the template palette, and template trunks grow.</summary>
        [Test]
        public void Flora_WritesOnlyFloraAndTemplateVoxels(){
            HashSet<ushort> flora = new();
            for (int i = 0; i < _worldGen.FloraRules.Length; i++){
                FloraRuleDef d = _worldGen.FloraRules[i];
                flora.UnionWith(new[]{ d.Voxel, d.TallVoxel, d.TallWetVoxel, d.TallTopVoxel });
            }

            for (int i = 0; i < _worldGen.FloraVoxels.Length; i++) flora.Add(_worldGen.FloraVoxels[i].Voxel);
            for (int i = 0; i < _worldGen.TreeVariants.Length; i++){
                TreeVariantDef v = _worldGen.TreeVariants[i];
                flora.Add(v.TrunkVoxel);
                flora.Add(v.TrunkVoxelX);
                flora.Add(v.TrunkVoxelZ);
                flora.Add(v.LeafVoxel);
                flora.Add(v.AltLeafVoxel);
            }

            for (int i = 0; i < _worldGen.Templates.PaletteIds.Length; i++) flora.Add(_worldGen.Templates.PaletteIds[i]);
            for (int i = 0; i < _worldGen.SurfaceRules.Actions.Length; i++) flora.Add(_worldGen.SurfaceRules.Actions[i].Cover);
            flora.Remove(0);
            HashSet<ushort> logIds = new();
            for (int i = 0; i < _worldGen.Templates.PaletteIds.Length; i++){
                ushort id = _worldGen.Templates.PaletteIds[i];
                if (id != 0 && _ids.Name(id).Contains("Log")) logIds.Add(id);
            }

            WorldGenConfig off = _worldGen;
            using NativeArray<FloraRuleDef> none = new(0, Allocator.Persistent);
            off.FloraRules = none;
            List<string> failures = new();
            long logs = 0;
            foreach (int2 centre in Centres()){
                DensityProbeResult on = Probe(centre);
                using DensityProbeResult plain = DensityProbe.Run(_graph, off, centre * Size);
                for (int i = 0; i < DensityLayout.Voxels; i++){
                    ushort got = on.Voxels[i], before = plain.Voxels[i];
                    if (got == before) continue;
                    if (logIds.Contains(got)) logs++;
                    if (!flora.Contains(got)) failures.Add($"chunk {centre}, voxel {i}: {_ids.Name(before)} became {_ids.Name(got)}");
                }
            }

            Assert.IsEmpty(failures, $"{failures.Count} voxels are no flora:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(logs, 0, "template trunks grow");
        }

        /// <summary>No strand of hanging moss has air above its top piece, in two chunks with willows (their set leaves out outer leaves).</summary>
        [Test]
        public void HangingMoss_HangsFromABlock(){
            if (!_shipped) Assert.Ignore("the test set has no moss");
            HashSet<ushort> moss = new[]{ "Base", "", "Tip" }.Select(p => _ids.ByName("std:HangingMoss" + p)).Select(id => (ushort)id).ToHashSet();
            foreach (int2 chunk in new int2[]{ new(81, 77), new(-480, 400) }){
                DensityProbeResult p = Probe(chunk);
                List<string> loose = new();
                int strands = 0;
                for (int i = 0; i < DensityLayout.Voxels; i++){
                    if (!moss.Contains(p.Voxels[i]) || moss.Contains(p.Voxels[i + 1])) continue;
                    strands++;
                    if (p.Voxels[i + 1] == 0) loose.Add($"voxel {i}, {_ids.Name(p.Voxels[i])}");
                }

                Assert.Greater(strands, 0, $"chunk {chunk} holds hanging moss");
                Assert.IsEmpty(loose, $"chunk {chunk}: {loose.Count} of {strands} strands hang under air:\n" + string.Join("\n", loose.Take(12)));
            }
        }

        /// <summary>A chunk generated twice gives the same voxels with templates too.</summary>
        [Test]
        public void Chunk_IsDeterministic(){
            int2 centre = Centres().First();
            using DensityProbeResult again = DensityProbe.RunFlora(_graph, _worldGen, centre * Size);
            DensityProbeResult first = Probe(centre);
            for (int i = 0; i < DensityLayout.Voxels; i++)
                if (first.Voxels[i] != again.Voxels[i])
                    Assert.Fail($"voxel {i}: {_ids.Name(first.Voxels[i])} then {_ids.Name(again.Voxels[i])}");
        }
    }
}
