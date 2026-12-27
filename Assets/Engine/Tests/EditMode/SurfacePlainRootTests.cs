using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The plain roots of the surface rules (AD-345): in a chunk without a feature's shape a voxel walks a graph that
    ///     lacks the tests its run already answers. They must give the action of the full graph, whatever the other tests
    ///     say, and the same voxels in the shipped world.
    /// </summary>
    [Category(TestAreas.Terrain)]
    public class SurfacePlainRootTests{
        private CompiledNoiseGraph _graph;
        private WorldGenConfig _game;
        private FixtureVoxelIds _ids;
        private string[] _names;

        /// <summary>The biomes with every plain root set to the full one: each voxel walks the graphs as if there were no plain roots.</summary>
        private NativeArray<BiomeRules> _unfolded;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>("Assets/EngineSettings/WorldGenSettings.asset");
            Assert.IsNotNull(settings, "the shipped WorldGenSettings");
            _ids = new FixtureVoxelIds();
            _game = settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
            _game.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _game, _graph);
            _names = BiomeLayoutTests.Shipped().Palette();
            _unfolded = new NativeArray<BiomeRules>(_game.SurfaceRules.Biomes, Allocator.Persistent);
            for (int i = 0; i < _unfolded.Length; i++){
                BiomeRules b = _unfolded[i];
                b.PlainDry = b.PlainWet = b.PlainCovered = b.Root;
                b.PlainInterior = b.Interior;
                _unfolded[i] = b;
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            if (_unfolded.IsCreated) _unfolded.Dispose();
            _graph?.Dispose();
            _game.Dispose();
        }

        private WorldGenConfig Unfolded(){
            WorldGenConfig w = _game; // a copy that shares the arrays
            w.SurfaceRules.Biomes = _unfolded;
            return w;
        }

        #region Graphs

        [Test]
        public void PlainRoots_DecideLikeTheFullGraph_WhateverTheOtherTestsSay(){
            SurfaceRules rules = _game.SurfaceRules;
            RuleNode[] nodes = rules.Nodes.ToArray();
            Dictionary<(byte, int, int), int> keys = new();
            int[] key = new int[nodes.Length];
            for (int i = 0; i < nodes.Length; i++){
                (byte, int, int) k = (nodes[i].Kind, nodes[i].A, nodes[i].B);
                if (!keys.TryGetValue(k, out key[i])) key[i] = keys[k] = keys.Count;
            }

            // What a neutral feature channel gives each plain test on it: 0 not such a test, else 1 false, 2 true.
            byte[] neutral = new byte[rules.Flags.Length];
            for (int channel = 0; channel < GraphInputs.Count; channel++){
                GraphOutputInfo o = channel == GraphInputs.Slope ? null : _graph.Output("feature_" + GraphInputs.Names[channel]);
                if (o == null) continue;
                for (int i = 0; i < neutral.Length; i++){
                    ColumnFlagDef f = rules.Flags[i];
                    if (f.Kind != ColumnFlagKind.Noise || rules.Outputs[f.Output].Lattice != o.LatticeValue) continue;
                    float v = GraphInputs.Neutral(channel);
                    neutral[i] = v >= f.A && v < f.B ? (byte)2 : (byte)1;
                }
            }

            Assert.Greater(neutral.Count(n => n != 0), 10, "the shipped rules test the feature channels");
            Random random = new(0x51ACE5u);
            float[] roll = new float[keys.Count];
            HashSet<int> actions = new();

            for (int id = 0; id < rules.Biomes.Length; id++){
                BiomeRules b = rules.Biomes[id];
                if (b.HasRules == 0) continue;
                foreach ((string name, int full, int plain, bool? sky, bool? wet) in new (string, int, int, bool?, bool?)[]{
                             ("dry", b.Root, b.PlainDry, true, false), ("wet", b.Root, b.PlainWet, true, true),
                             ("covered", b.Root, b.PlainCovered, false, null), ("interior", b.Interior, b.PlainInterior, null, null)
                         })
                    for (int trial = 0; trial < 600; trial++){
                        for (int i = 0; i < roll.Length; i++) roll[i] = random.NextFloat();
                        float chance = random.NextFloat(.1f, .95f);
                        int water = wet switch{ false => 0, true => random.NextInt(1, trial % 2 == 0 ? 6 : 300), _ => trial % 3 == 0 ? 0 : random.NextInt(1, 300) };

                        int Walk(int node){
                            while (node >= 0){
                                RuleNode n = nodes[node];
                                bool pass = n.Kind switch{
                                    RuleNodeKind.SkyOpen when sky != null => sky.Value,
                                    RuleNodeKind.WaterDepth => water >= n.A && water <= n.B,
                                    RuleNodeKind.Flag when neutral[n.A] != 0 => neutral[n.A] == 2,
                                    _ => roll[key[node]] < chance
                                };
                                node = pass ? n.OnTrue : n.OnFalse;
                            }

                            return -node - 1;
                        }

                        int expected = Walk(full);
                        actions.Add(expected);
                        Assert.AreEqual(expected, Walk(plain), $"{_names[id]}, {name}, water {water}: the plain root gives another action");
                    }
            }

            TestContext.WriteLine($"{actions.Count} of {rules.Actions.Length} actions reached");
            Assert.Greater(actions.Count, 20, "the random tests reach many rules");
        }

        [Test]
        public void PlainRoots_HoldNoTestTheirRunAnswers(){
            SurfaceRules rules = _game.SurfaceRules;
            for (int id = 0; id < rules.Biomes.Length; id++){
                BiomeRules b = rules.Biomes[id];
                if (b.HasRules == 0) continue;
                foreach (int root in new[]{ b.PlainDry, b.PlainWet, b.PlainCovered }){
                    List<RuleNode> nodes = Reachable(rules, root);
                    Assert.IsFalse(nodes.Any(n => n.Kind == RuleNodeKind.SkyOpen), $"{_names[id]}: a sky_open test");
                    Assert.Less(nodes.Count, Reachable(rules, b.Root).Count, $"{_names[id]}: no test folded");
                }

                Assert.IsFalse(Reachable(rules, b.PlainDry).Any(n => n.Kind == RuleNodeKind.WaterDepth), $"{_names[id]}: a water test on a dry run");
                // The interior ranges split at the full graph's thresholds only.
                HashSet<int> thresholds = rules.Thresholds.ToArray().Skip(b.ThresholdStart).Take(b.ThresholdCount).ToHashSet();
                foreach (RuleNode n in Reachable(rules, b.PlainInterior)){
                    Assert.That(n.Kind, Is.EqualTo(RuleNodeKind.Flag).Or.EqualTo(RuleNodeKind.YAtLeast), $"{_names[id]}: a run test in the interior");
                    if (n.Kind == RuleNodeKind.YAtLeast) Assert.IsTrue(thresholds.Contains(n.A), $"{_names[id]}: an interior y test without a threshold");
                }
            }
        }

        private const string Climate =
            "'climate': { 'lapse': 0.0055, 'lapseFrom': 124, 'snowTemperature': -0.473, 'iceTemperature': -0.6, 'treeLineBelowSnow': 15, 'treeLineFloor': 170, " +
            "'nearWaterDistance': 16 }";

        /// <summary>The compiled rules of one rule that asks for <paramref name="condition" /> (with ' for "), on the top voxel of a run or everywhere.</summary>
        private SurfaceRuleCompileResult CompileRule(string condition, bool floor, CompiledNoiseGraph graph = null){
            string test = floor ? "{ 'all': [" + condition + ", 'floor'] }" : condition;
            string json = "{ 'formatVersion': 1, " + Climate + ", 'default': [{ 'name': 'a', 'if': " + test + ", 'then': { 'block': '@top' } }] }";
            SurfaceRuleCompileResult r = SurfaceRuleCompiler.Compile(SurfaceRuleSet.Parse(json.Replace('\'', '"'), BiomeLayout.BaseSourceName, "test.json"), _names,
                _game.Layout.Defs.ToArray(), graph ?? _graph, _ids.ByName, Allocator.Persistent);
            Assert.IsTrue(r.Succeeded, r.ErrorText());
            return r;
        }

        /// <summary>What is left of the rule's condition: 'T' it holds, 'F' it never holds, '?' the voxel still tests it.</summary>
        private static char Left(in SurfaceRules rules, int root){
            if (root == -1) return 'F';
            return Reachable(rules, root).Any(n => n.Kind != RuleNodeKind.DepthAbove) ? '?' : 'T';
        }

        /// <summary>
        ///     One rule per kind of condition: what the roots of a dry top run, a top run under water and a covered run leave of
        ///     it. The full root always tests it.
        /// </summary>
        [TestCase("'sky_open'", "TTF")]
        [TestCase("{ 'not': 'sky_open' }", "FFT")]
        [TestCase("'dry'", "TF?")]
        [TestCase("{ 'water_depth': [1, 3] }", "F??")]
        [TestCase("{ 'water_depth': [0, 3] }", "T??")]
        [TestCase("{ 'noise_threshold': { 'name': 'feature_weight', 'min': 0.001 } }", "FFF")]
        [TestCase("{ 'noise_threshold': { 'name': 'feature_weight', 'max': 0.45 } }", "TTT")]
        [TestCase("{ 'noise_threshold': { 'name': 'feature_distance', 'min': 0.95 } }", "TTT")]
        [TestCase("{ 'noise_threshold': { 'name': 'feature_ribbon', 'max': 1 } }", "FFF")]
        [TestCase("{ 'noise_threshold': { 'name': 'feature_weight', 'min': 0.001, 'wobble': 'snow_wobble', 'by': 0.1 } }", "???")]
        [TestCase("{ 'noise_threshold': { 'name': 'continentalness', 'min': 0 } }", "???")]
        public void PlainRoots_FoldACondition_OnlyWhereTheRunAnswersIt(string condition, string expected){
            using SurfaceRuleCompileResult r = CompileRule(condition, true);
            SurfaceRules rules = r.Rules;
            BiomeRules b = rules.Biomes[0];
            Assert.AreEqual('?', Left(rules, b.Root), "the full root");
            Assert.AreEqual(expected, $"{Left(rules, b.PlainDry)}{Left(rules, b.PlainWet)}{Left(rules, b.PlainCovered)}", "dry, wet, covered");
        }

        [TestCase("{ 'noise_threshold': { 'name': 'feature_weight', 'min': 0.001 } }", 'F')]
        [TestCase("{ 'noise_threshold': { 'name': 'feature_weight', 'max': 0.45 } }", 'T')]
        [TestCase("{ 'noise_threshold': { 'name': 'continentalness', 'min': 0 } }", '?')]
        public void PlainInterior_FoldsFeatureTestsOnly(string condition, char expected){
            using SurfaceRuleCompileResult r = CompileRule(condition, false);
            SurfaceRules rules = r.Rules;
            Assert.AreEqual('?', Left(rules, rules.Biomes[0].Interior), "the full interior graph");
            Assert.AreEqual(expected, Left(rules, rules.Biomes[0].PlainInterior), "the plain interior graph");
        }

        /// <summary>Which graph a run walks: a feature's shape in the chunk keeps every test, then the sky decides, then the water.</summary>
        [TestCase(0, true, 0, false, 2)]
        [TestCase(0, true, 1, false, 3)]
        [TestCase(0, false, 0, false, 4)]
        [TestCase(0, false, 7, false, 4)]
        [TestCase(1, true, 0, false, 1)]
        [TestCase(1, true, 1, false, 1)]
        [TestCase(1, false, 0, false, 1)]
        [TestCase(0, true, 0, true, 1)]
        [TestCase(0, false, 0, true, 1)]
        public void Root_FollowsFeaturesThenSkyThenWater(int featureNodes, bool sky, int waterDepth, bool fullEvaluation, int expected){
            BiomeRules b = new(){ Root = 1, PlainDry = 2, PlainWet = 3, PlainCovered = 4, Interior = 5, PlainInterior = 6 };
            SurfaceRules rules = new(){ FullEvaluation = fullEvaluation };
            Assert.AreEqual(expected, SurfacePass.Root(rules, b, featureNodes, sky, waterDepth));
            Assert.AreEqual(featureNodes != 0 ? 5 : 6, SurfacePass.InteriorRoot(b, featureNodes), "the interior graph");
        }

        /// <summary>
        ///     Every input channel is sorted by hand: a feature's (neutral without a feature's shape, so the plain roots fold it)
        ///     or one that is filled in other chunks too. A new channel fails here until it is in one of the lists.
        /// </summary>
        [Test]
        public void EveryInputChannel_IsAFeaturesOrNot(){
            string[] features ={ "cone", "crater", "add", "weight", "distance", "activity", "land", "ribbon", "lava", "kind", "field" };
            string[] others ={ "surface_slope" };
            Assert.AreEqual(GraphInputs.Count, GraphInputs.Names.Length);
            CollectionAssert.AreEquivalent(features.Concat(others), GraphInputs.Names, "a channel this test does not sort");
            CollectionAssert.AreEqual(features, Enumerable.Range(0, GraphInputs.Count).Where(GraphInputs.IsFeature).Select(c => GraphInputs.Names[c]));
            Assert.IsFalse(GraphInputs.IsFeature(GraphInputs.Count), "an unknown channel stays tested");
        }

        /// <summary>
        ///     An output with an operation on a feature channel, or of the slope channel (filled in every chunk), is no neutral
        ///     channel. A flora density's name means the density in every graph, also when an output has that name.
        /// </summary>
        [Test]
        public void OutputsThatAreNoBareFeatureChannel_StayTested(){
            string json = File.ReadAllText("Assets/Engine/Resources/WorldGen/NoiseGraph.json").Replace("\r\n", "\n");
            foreach ((string section, string added) in new[]{
                         ("\"nodes\": {", "\"test_half_weight\": { \"op\": \"mul\", \"a\": \"feature_weight\", \"b\": 0.5 }, " +
                                          "\"test_slope\": { \"op\": \"feature\", \"channel\": \"surface_slope\" },"),
                         ("\"outputs\": {", "\"test_half_weight\": \"test_half_weight\", \"test_slope\": \"test_slope\", \"density:trees\": \"feature_weight\",")
                     }){
                Assert.AreEqual(2, json.Split(new[]{ section }, StringSplitOptions.None).Length, $"one {section} in the shipped graph");
                json = json.Replace(section, section + added);
            }

            GraphCompileResult compiled = GraphCompiler.Compile(json, "test.json");
            Assert.IsTrue(compiled.Succeeded, string.Join("\n", compiled.Messages));
            using CompiledNoiseGraph graph = compiled.Graph;
            foreach ((string name, char expected) in new[]{ ("feature_weight", 'F'), ("test_half_weight", '?'), ("test_slope", '?'), ("density:trees", '?') }){
                using SurfaceRuleCompileResult r = CompileRule("{ 'noise_threshold': { 'name': '" + name + "', 'min': 0.001 } }", true, graph);
                SurfaceRules rules = r.Rules;
                Assert.AreEqual(expected, Left(rules, rules.Biomes[0].PlainDry), name);
            }
        }

        private static List<RuleNode> Reachable(in SurfaceRules rules, int root){
            List<RuleNode> found = new();
            HashSet<int> seen = new();
            Stack<int> stack = new();
            stack.Push(root);
            while (stack.Count > 0){
                int n = stack.Pop();
                if (n < 0 || !seen.Add(n)) continue;
                found.Add(rules.Nodes[n]);
                stack.Push(rules.Nodes[n].OnTrue);
                stack.Push(rules.Nodes[n].OnFalse);
            }

            return found;
        }

        #endregion

        #region Built chunks

        /// <summary>One chunk per class and seed, an even grid at the fixture seed, and the chunks of volcanoes, islands and vent fields.</summary>
        private IEnumerable<(uint Seed, int2 Chunk)> SampleChunks(){
            foreach (DensityChunkClass c in DensityFixture.Classes)
                foreach (int2 chunk in DensityFixture.Chunks(c).Take(3))
                    yield return (DensityFixture.Seed, chunk);
            foreach (uint seed in new[]{ 42u, 90210u, 7u })
                for (int x = -2; x < 2; x++)
                for (int z = -2; z < 2; z++)
                    yield return (seed, new int2(x * 37 + 5, z * 41 - 3));
            foreach (int2 chunk in FeatureChunks()) yield return (DensityFixture.Seed, chunk);
        }

        private IEnumerable<int2> FeatureChunks(){
            return DensityFixture.VolcanoChunks(_graph, _game).Select(v => v.Chunk).Concat(DensityFixture.IslandChunks(_graph, _game).Select(v => v.Chunk))
                .Concat(DensityFixture.VentChunks(_graph, _game).Select(v => v.Chunk));
        }

        [Test]
        public void PlainRoots_EqualTheFullGraph_OnEveryVoxel(){
            WorldGenConfig unfolded = Unfolded(), full = _game;
            full.SurfaceRules.FullEvaluation = true;
            long before = 0, after = 0;
            int plain = 0, featured = 0;
            foreach ((uint seed, int2 chunk) in SampleChunks()){
                WorldGenConfig now = _game;
                now.Seed = unfolded.Seed = full.Seed = seed;
                using DensityProbeResult built = DensityProbe.Run(_graph, now, chunk * DensityLayout.ChunkSize);
                foreach ((string name, WorldGenConfig reference) in new[]{ ("without plain roots", unfolded), ("full evaluation", full) }){
                    using DensityProbeResult expected = DensityProbe.Run(_graph, reference, chunk * DensityLayout.ChunkSize);
                    ushort[] voxels = built.Voxels.ToArray(), was = expected.Voxels.ToArray();
                    if (!voxels.AsSpan().SequenceEqual(was)){
                        int i = Enumerable.Range(0, was.Length).First(k => voxels[k] != was[k]);
                        Assert.Fail($"seed {seed}, chunk {chunk}, column {i / DensityLayout.Height}, y {i % DensityLayout.Height}: {voxels[i]}, {name} {was[i]}");
                    }

                    if (name == "full evaluation") continue;
                    before += expected.Counters.Surface.Nodes;
                    after += built.Counters.Surface.Nodes;
                    if (built.Counters.Surface.Nodes < expected.Counters.Surface.Nodes) plain++;
                    else featured++;
                }
            }

            TestContext.WriteLine($"{plain} chunks on the plain roots, {featured} on the full one; tests {before} -> {after}");
            Assert.Greater(plain, 30, "chunks on the plain roots");
            Assert.Greater(featured, 5, "chunks with a feature's shape, on the full root");
        }

        /// <summary>
        ///     The surf caves, blue holes and grottos open ground and put water in it in chunks without a feature's shape: the
        ///     voxels and the flora over them stay those of the full graph, in the caves' chunks and the ones around them.
        /// </summary>
        [Test]
        public void PlainRoots_EqualTheFullGraph_RoundTheSeaCaves(){
            WorldGenConfig unfolded = Unfolded(), full = _game;
            full.SurfaceRules.FullEvaluation = true;
            long rooms = 0, floors = 0;
            int plain = 0, caves = 0;
            IEnumerable<int2> chunks = DensityFixture.SeaCaves.SelectMany(c => Enumerable.Range(0, 9).Select(i => c + new int2(i / 3 - 1, i % 3 - 1))).Distinct();
            foreach (DensityProbeResult[] row in Probes.Rows(_graph, new[]{ _game, unfolded, full }, chunks.Select(c => c * DensityLayout.ChunkSize), DensityChunk.PassFill, true)){
                DensityProbeResult built = row[0], was = row[1], every = row[2];
                int2 chunk = built.Origin / DensityLayout.ChunkSize;
                Assert.IsTrue(built.Voxels.AsSpan().SequenceEqual(was.Voxels.AsSpan()), $"chunk {chunk}: other voxels than without the plain roots");
                Assert.IsTrue(built.Voxels.AsSpan().SequenceEqual(every.Voxels.AsSpan()), $"chunk {chunk}: other voxels than the full evaluation");
                rooms += built.Counters.Caves.SeaRoomVoxels;
                floors += built.Counters.Surface.ExposedFloors;
                if (built.Counters.Caves.SeaRoomVoxels == 0) continue;
                caves++;
                if (built.Counters.Surface.Nodes < was.Counters.Surface.Nodes) plain++;
            }

            TestContext.WriteLine($"{caves} chunks with sea cave voxels ({rooms}), {plain} of them on the plain roots, {floors} exposed floors");
            Assert.GreaterOrEqual(plain, DensityFixture.SeaCaves.Length, "sea cave chunks on the plain roots");
            Assert.Greater(floors, 0, "floors the cut exposed");
        }

        /// <summary>The tests the surface pass walks per chunk column, without and with the plain roots, on the benchmark chunks.</summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void RuleNodes_Report(){
            StringBuilder sb = new("rule tests per column (surface pass, game config)\n");
            sb.Append($"{"class",-14}{"without",10}{"with",10}{"saved",8}{"full voxels",13}{"featured chunks",17}\n");
            double sumBefore = 0, sumAfter = 0;

            void Row(string name, IReadOnlyList<int2> chunks, bool mean){
                SurfaceWorkCounters before = default, after = default;
                int featured = 0;
                foreach (int2 chunk in chunks){
                    using DensityProbeResult a = DensityProbe.Run(_graph, Unfolded(), chunk * DensityLayout.ChunkSize);
                    using DensityProbeResult b = DensityProbe.Run(_graph, _game, chunk * DensityLayout.ChunkSize);
                    before.Add(a.Counters.Surface);
                    after.Add(b.Counters.Surface);
                    if (a.Counters.Surface.Nodes == b.Counters.Surface.Nodes) featured++;
                }

                double columns = chunks.Count * DensityLayout.Columns, was = before.Nodes / columns, now = after.Nodes / columns;
                if (mean){
                    sumBefore += was;
                    sumAfter += now;
                }

                sb.Append($"{name,-14}{was,10:F1}{now,10:F1}{1 - now / was,8:P0}{after.FullVoxels / columns,13:F2}{featured,11} of {chunks.Count}\n");
            }

            foreach (DensityChunkClass c in DensityFixture.Classes) Row(c.ToString(), DensityFixture.Chunks(c), true);
            int n = DensityFixture.Classes.Length;
            sb.Append($"{"mean",-14}{sumBefore / n,10:F1}{sumAfter / n,10:F1}{1 - sumAfter / sumBefore,8:P0}\n");
            Row("features", FeatureChunks().ToList(), false);
            int walks = _game.SurfaceRules.Nodes.Length;
            sb.Append($"{walks} nodes in all graphs\n");
            TestContext.WriteLine(sb.ToString());
        }

        #endregion
    }
}
