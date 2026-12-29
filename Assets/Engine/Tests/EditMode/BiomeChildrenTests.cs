using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Child biomes (AD-184): a new biome starts as a copy of its parent and takes its boxes out of the parent's, so
    ///     every surface rule and every rule list that names the parent also names the child, the child takes the
    ///     parent's implausible pairs, and it keeps the parent's ground blocks. A missed name would leave a child without
    ///     its parent's ground (a bank lip, rock on steep ground, a stratum, a pond floor).
    /// </summary>
    [Category(TestAreas.Biomes)]
    public class BiomeChildrenTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        /// <summary>Parent → children, from the world report's table (<see cref="BiomeWorldReport.ParentOf" />).</summary>
        private static readonly Dictionary<string, string[]> Children =
            BiomeWorldReport.ParentOf.GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.Select(p => p.Key).ToArray());

        private static IEnumerable<string> Parents => Children.Keys;

        /// <summary>Implausible pairs a child takes beyond its parent's (AD-184: the cloud forest also takes the Jungle's).</summary>
        private static readonly Dictionary<string, string[]> ExtraPairs = new(){ ["CloudForest"] = new[]{ "Badlands", "Desert" } };

        /// <summary>
        ///     Children with a flora of their own instead of the parent's (DEC-500, DEC-725: the cloud forest grows cloud trees,
        ///     not the Mountain's conifers; DEC-722: the Cherry Grove grows cherries instead of the Plains trees); their tree
        ///     rules still end where the parent's do.
        /// </summary>
        private static readonly HashSet<string> OwnFlora = new(){ "CloudForest", "CherryGrove" };

        /// <summary>Children with trees of their own that keep every other rule of the parent: its plants, stones and bank flora.</summary>
        private static readonly HashSet<string> OwnTreesOnly = new(){ "CherryGrove" };

        [TestCaseSource(nameof(Parents))]
        public void SurfaceRules_NameTheChildrenWhereverTheyNameTheParent(string parent){
            SurfaceRuleSet set = SurfaceRuleSet.Shipped();
            Assert.IsFalse(set.HasErrors, string.Join("\n", set.Messages.Select(m => m.ToString())));
            List<string> naming = new(), missing = new();
            foreach (SurfaceRule rule in set.GlobalBefore.Concat(set.Default).Concat(set.GlobalAfter).Concat(set.Biomes.Values.SelectMany(l => l)))
                Visit(rule, parent, naming, missing);
            foreach (string child in Children[parent])
                Assert.AreEqual(set.Biomes.ContainsKey(parent), set.Biomes.ContainsKey(child), $"{child}: a rule list of its own exactly when {parent} has one");

            TestContext.WriteLine($"{parent} is named by: {string.Join(", ", naming)}");
            Assert.IsNotEmpty(naming, $"some rule names {parent}");
            Assert.IsEmpty(missing, $"rules that name {parent} but not each of its children");
        }

        [TestCaseSource(nameof(Parents))]
        public void SettingsLists_NameTheChildrenWhereverTheyNameTheParent(string parent){
            // Every list of the world settings that holds biomes (strata rows, pond floors, bog logs …): a list with the
            // parent holds the children, and a pond entry of a child has the parent's floor.
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            List<string> naming = new(), missing = new();
            SerializedProperty p = new SerializedObject(settings).GetIterator();
            while (p.Next(true)){
                if (!p.isArray || p.propertyType != SerializedPropertyType.Generic || p.arraySize == 0) continue;
                List<(string name, string extra)> entries = new();
                for (int i = 0; i < p.arraySize; i++){
                    SerializedProperty e = p.GetArrayElementAtIndex(i);
                    if (e.propertyType == SerializedPropertyType.ObjectReference && e.objectReferenceValue is Biome b) entries.Add((b.name, ""));
                    else if (e.propertyType == SerializedPropertyType.Generic && e.FindPropertyRelative("Biome") is{ propertyType: SerializedPropertyType.ObjectReference, objectReferenceValue: Biome eb }){
                        SerializedProperty floor = e.FindPropertyRelative("Floor"), dry = e.FindPropertyRelative("Dry");
                        entries.Add((eb.name, $"{(floor != null ? floor.objectReferenceValue?.name : "")}/{(dry != null ? dry.boolValue.ToString() : "")}"));
                    }
                }

                (string name, string extra) own = entries.FirstOrDefault(x => x.name == parent);
                if (own.name == null) continue;
                naming.Add(p.propertyPath);
                foreach (string child in Children[parent]){
                    (string name, string extra) c = entries.FirstOrDefault(x => x.name == child);
                    if (c.name == null) missing.Add($"{p.propertyPath} lacks {child}");
                    else if (c.extra != own.extra) missing.Add($"{p.propertyPath}: {child} has {c.extra}, {parent} {own.extra}");
                }
            }

            TestContext.WriteLine($"{parent} is named by: {string.Join(", ", naming)}");
            Assert.IsEmpty(missing);
        }

        [TestCaseSource(nameof(Parents))]
        public void Children_AreActive_TakeTheParentsPairs_AndKeepItsGround(string parent){
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            BiomeSet set = settings.Biomes;
            Biome p = set.Biomes.Single(b => b && b.name == parent);
            foreach (string name in Children[parent]){
                Biome c = set.Biomes.SingleOrDefault(b => b && b.name == name);
                Assert.IsNotNull(c, $"{name} is in the active set");
                Assert.Greater(set.IndexOf(c), set.IndexOf(p), $"{name} comes after {parent}, so no id moves (AD-176)");
                Assert.IsNotEmpty(c.Boxes, $"{name} has boxes");
                List<string> pairs = PairsOf(set, p);
                if (ExtraPairs.TryGetValue(name, out string[] extra)) pairs.AddRange(extra);
                CollectionAssert.AreEquivalent(pairs, PairsOf(set, c), $"{name} has exactly {parent}'s implausible pairs and its own extra ones");

                Assert.AreEqual(p.TopBlock, c.TopBlock, name + " TopBlock");
                Assert.AreEqual(p.UnderwaterTopBlock, c.UnderwaterTopBlock, name + " UnderwaterTopBlock");
                Assert.AreEqual(p.UnderBlock, c.UnderBlock, name + " UnderBlock");
                Assert.AreEqual(p.StoneBlock, c.StoneBlock, name + " StoneBlock");
                Assert.AreEqual(p.RockBlock, c.RockBlock, name + " RockBlock");
                Assert.AreEqual(p.BeachBlock, c.BeachBlock, name + " BeachBlock");
                Assert.AreEqual(p.SnowTopBlock, c.SnowTopBlock, name + " SnowTopBlock");
                // The CloudForest's meadow lies on dark soil, the Mountain's on grey (DEC-1253)
                if (name == "CloudForest") Assert.AreEqual("GrassDirtDark", c.MeadowBlock.name, name + " MeadowBlock");
                else Assert.AreEqual(p.MeadowBlock, c.MeadowBlock, name + " MeadowBlock");
                Assert.AreEqual(p.NeverSnows, c.NeverSnows, name + " NeverSnows");
                Assert.AreEqual(p.FreezesWater, c.FreezesWater, name + " FreezesWater");
                Assert.AreEqual(p.IsUnderwaterBiome, c.IsUnderwaterBiome, name + " IsUnderwaterBiome");
                CollectionAssert.AreEqual(p.StrataPalette, c.StrataPalette, name + " StrataPalette");
            }
        }

        /// <summary>
        ///     The child's flora is the parent's with other odds and leaf swaps (DEC-721, DEC-724): every rule of the child
        ///     equals a rule of the parent and every rule of the parent has one in the child, compared field by field without
        ///     <see cref="FloraRule.Probability" />, <see cref="FloraRule.TemplateSwaps" /> and
        ///     <see cref="FloraRule.OnlyInFootBelt" /> (the Autumn Forest's larch is the belt larch outside the belt).
        /// </summary>
        [TestCaseSource(nameof(Parents))]
        public void Children_HaveTheParentsFloraRules_UpToOddsAndLeafSwaps(string parent){
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            Biome p = settings.Biomes.Biomes.Single(b => b && b.name == parent);
            List<string> own = p.FloraRules.Select(Structure).ToList();
            Assert.IsNotEmpty(own, $"{parent} has flora rules");
            foreach (string name in Children[parent]){
                Biome c = settings.Biomes.Biomes.Single(b => b && b.name == name);
                if (OwnFlora.Contains(name)){
                    AssertTreesEndLikeTheParents(p, c);
                    if (OwnTreesOnly.Contains(name)){
                        List<string> kept = c.FloraRules.Select(Structure).ToList();
                        for (int i = 0; i < p.FloraRules.Count; i++)
                            if (!p.FloraRules[i].StopsAtTreeLine)
                                Assert.Contains(own[i], kept, $"{parent} rule {i} (no tree) has a copy in {name}");
                    }

                    continue;
                }

                List<string> child = c.FloraRules.Select(Structure).ToList();
                for (int i = 0; i < child.Count; i++)
                    Assert.Contains(child[i], own, $"{name} rule {i} is a rule of {parent} up to odds and leaf swaps");
                for (int i = 0; i < own.Count; i++)
                    Assert.Contains(own[i], child, $"{parent} rule {i} has a copy in {name}");
                TestContext.WriteLine($"{name}: {child.Count} rules, {parent}: {own.Count}");
            }
        }

        /// <summary>
        ///     A child with a flora of its own: its tree rules (those that stop at the tree line) need soil and thin out and end
        ///     at the same line as the parent's tree rules (fade and ceiling, DEC-716, DEC-777; a parent whose trees do not thin
        ///     out, as the Plains', gives no fade and no ceiling).
        /// </summary>
        private static void AssertTreesEndLikeTheParents(Biome parent, Biome child){
            FloraRule[] own = parent.FloraRules.Where(r => r.StopsAtTreeLine).ToArray();
            FloraRule[] trees = child.FloraRules.Where(r => r.StopsAtTreeLine).ToArray();
            Assert.IsNotEmpty(own, $"{parent.name} has tree rules");
            Assert.IsNotEmpty(trees, $"{child.name} has tree rules");
            FloraRule reference = own.FirstOrDefault(r => r.TreeLineFade > 0);
            int fade = reference?.TreeLineFade ?? 0, ceiling = reference?.TreeLineCeiling ?? 0;
            foreach (FloraRule r in trees){
                Assert.IsTrue(r.RequiresSoil, $"{child.name}: a tree rule needs soil");
                Assert.AreEqual(fade, r.TreeLineFade, $"{child.name}: a tree rule thins out like {parent.name}'s");
                Assert.AreEqual(ceiling, r.TreeLineCeiling, $"{child.name}: a tree rule ends at {parent.name}'s line");
            }

            TestContext.WriteLine($"{child.name}: {child.FloraRules.Count} rules of its own, {trees.Length} tree rules");
        }

        private static string Structure(FloraRule rule){
            FloraRule copy = UnityEngine.JsonUtility.FromJson<FloraRule>(UnityEngine.JsonUtility.ToJson(rule));
            copy.Probability = 0;
            copy.TemplateSwaps = null;
            copy.OnlyInFootBelt = false;
            return UnityEngine.JsonUtility.ToJson(copy);
        }

        private static List<string> PairsOf(BiomeSet set, Biome b){
            return set.ImplausibleNeighbours.Where(x => x.First == b || x.Second == b).Select(x => (x.First == b ? x.Second : x.First).name).ToList();
        }

        /// <summary>
        ///     DEC-799: the Cherry Grove's petals lie in patches on about a quarter of its ground. The share of columns that
        ///     roll petals, over a 64 × 64 grid of columns 40 blocks apart (the density noises do not depend on the biome),
        ///     with the per-column scaling of the rule intervals when they sum past 1 (<see cref="FloraPlacement" />).
        /// </summary>
        [Test]
        public void CherryGrove_PetalsCoverAboutAQuarter(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            Biome grove = shipped.Biomes.Biomes.Find(b => b && b.name == "CherryGrove");
            Assert.IsNotNull(grove, "CherryGrove");
            int petal = grove.FloraRules.FindIndex(r => r.SpeciesVoxel && r.SpeciesVoxel.name == "PinkPetals");
            Assert.GreaterOrEqual(petal, 0, "the Cherry Grove has a petal rule");
            WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, new FixtureVoxelIds().Id, Allocator.Persistent);
            try{
                float4[] factors = new float4[64 * 64];
                for (int i = 0; i < 64; i++)
                for (int j = 0; j < 64; j++){
                    float4 f = 1f;
                    for (int n = 0; n < 4; n++) f[n] = FloraPlacement.DensityFactor(-1280 + 40 * i, -1280 + 40 * j, n, cfg);
                    factors[i * 64 + j] = f;
                }

                FloraRule rule = grove.FloraRules[petal];
                float share = RuleShare(grove, petal, factors, rule.Probability, rule.DensityMin);
                TestContext.WriteLine($"petal share {100 * share:0.0} %");
                Assert.That(share, Is.InRange(0.2f, 0.3f), "petals on about a quarter of the grove's ground");
            }
            finally{
                cfg.Dispose();
            }
        }

        /// <summary>
        ///     The mean share of columns that roll rule <paramref name="rule" /> of <paramref name="biome" /> with its
        ///     probability and minimum set to <paramref name="p" /> and <paramref name="min" />, over columns with the
        ///     density factors <paramref name="factors" />: p' = p · lerp(1, m, k) per rule, scaled to a sum of 1 when the
        ///     column's rules exceed it, as <see cref="FloraPlacement" /> rolls them.
        /// </summary>
        private static float RuleShare(Biome biome, int rule, float4[] factors, float p, float min){
            double sum = 0;
            foreach (float4 f in factors){
                float total = 0, own = 0;
                for (int r = 0; r < biome.FloraRules.Count; r++){
                    FloraRule d = biome.FloraRules[r];
                    float rp = r == rule ? p : d.Probability, rmin = r == rule ? min : d.DensityMin;
                    float m = f[(int)d.DensityNoise], q = d.DensityInfluence > 0f ? m < rmin ? 0f : rp * math.lerp(1f, m, d.DensityInfluence) : rp;
                    total += q;
                    if (r == rule) own = q;
                }

                sum += own / math.max(1f, total);
            }

            return (float)(sum / factors.Length);
        }

        /// <summary>
        ///     Tour spots of the children in a 16 × 16 km square of the shipped world: per child up to six dry columns deep
        ///     inside it (every sample 64 and 128 blocks away in the eight directions is the same biome), at least 1024 blocks
        ///     apart, nearest to the origin first; then up to six river points where a child meets its parent; and the dry
        ///     share of each biome in the square.
        /// </summary>
        [Test, Explicit, Category(TestTiers.Report)]
        public void ChildSpots_Report(){
            GraphCompileResult compiled = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compiled.Succeeded, string.Join("\n", compiled.Messages));
            using CompiledNoiseGraph graph = compiled.Graph;
            FixtureVoxelIds ids = new();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            try{
                BiomeLayout layout = BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath));
                const int half = 8192, step = 32, side = 2 * half / step + 1;
                float2[] grid = new float2[side * side];
                for (int i = 0; i < side; i++)
                for (int j = 0; j < side; j++)
                    grid[i * side + j] = new float2(-half + i * step, -half + j * step);
                using BiomeColumns c = BiomeColumnSampler.Sample(graph, cfg.Layout, DensityFixture.Seed, grid, true, true, cfg.WaterLevel);
                int Id(int i, int j) => i < 0 || j < 0 || i >= side || j >= side ? -1 : c.Biome[i * side + j];
                System.Text.StringBuilder sb = new();
                Dictionary<int, int> dry = new();
                int dryAll = 0;
                for (int k = 0; k < c.Count; k++){
                    if (c.Wet[k] != 0 || c.Biome[k] == byte.MaxValue) continue;
                    dryAll++;
                    dry[c.Biome[k]] = dry.TryGetValue(c.Biome[k], out int n) ? n + 1 : 1;
                }

                IEnumerable<int> order = Enumerable.Range(0, c.Count).OrderBy(k => math.abs(grid[k].x) + math.abs(grid[k].y));
                foreach ((string parent, string[] children) in Children)
                foreach (string child in children){
                    int id = layout.Biomes.FindIndex(b => b.Name == child), pid = layout.Biomes.FindIndex(b => b.Name == parent);
                    sb.AppendLine($"{child}: dry share {(dry.TryGetValue(id, out int d) ? 100.0 * d / dryAll : 0):0.00} % of the dry samples");
                    List<float2> inside = new(), border = new();
                    foreach (int k in order){
                        int i = k / side, j = k % side;
                        if (c.Biome[k] != id) continue;
                        if (c.Wet[k] == 0 && inside.Count < 6 && inside.All(q => math.distance(q, grid[k]) >= 1024f)){
                            bool deep = true;
                            for (int di = -4; di <= 4 && deep; di += 2)
                            for (int dj = -4; dj <= 4 && deep; dj += 2)
                                deep = Id(i + di, j + dj) == id;
                            if (deep){
                                inside.Add(grid[k]);
                                sb.AppendLine($"  inside {grid[k].x} {grid[k].y} top {c.Top[k]}");
                            }
                        }

                        if (c.Wet[k] != 0 && border.Count < 6 && border.All(q => math.distance(q, grid[k]) >= 1024f) &&
                            (Id(i + 2, j) == pid || Id(i - 2, j) == pid || Id(i, j + 2) == pid || Id(i, j - 2) == pid)){
                            border.Add(grid[k]);
                            sb.AppendLine($"  river by {parent} {grid[k].x} {grid[k].y} top {c.Top[k]}");
                        }
                    }
                }

                // The Autumn Forest's leaf-litter patches (surface rule ground_leaves_autumn): patch_mix over its dry samples.
                int autumn = layout.Biomes.FindIndex(b => b.Name == "AutumnForest");
                int2[] at = Enumerable.Range(0, c.Count).Where(k => c.Wet[k] == 0 && c.Biome[k] == autumn).Select(k => (int2)grid[k]).ToArray();
                if (at.Length > 0){
                    float[] mix = GraphEvaluator.SamplePoints(graph, DensityFixture.Seed, at, new[]{ "patch_mix" }, out _);
                    System.Array.Sort(mix);
                    sb.AppendLine($"AutumnForest patch_mix over {mix.Length} dry samples: " + string.Join(", ",
                        new[]{ 0.7, 0.75, 0.8, 0.82, 0.85, 0.9 }.Select(q => $"q{q:0.00} {mix[(int)(q * (mix.Length - 1))]:0.000}")));
                }

                // The cloud forest's moss patches (ground_moss_cloud, low patch_mix) and how much of it lies under the meadow edge.
                int cloud = layout.Biomes.FindIndex(b => b.Name == "CloudForest");
                int[] cl = Enumerable.Range(0, c.Count).Where(k => c.Wet[k] == 0 && c.Biome[k] == cloud).ToArray();
                if (cl.Length > 0){
                    float[] mix = GraphEvaluator.SamplePoints(graph, DensityFixture.Seed, cl.Select(k => (int2)grid[k]).ToArray(), new[]{ "patch_mix" }, out _);
                    System.Array.Sort(mix);
                    sb.AppendLine($"CloudForest patch_mix over {mix.Length} dry samples: " + string.Join(", ",
                        new[]{ 0.2, 0.25, 0.3, 0.33, 0.35, 0.4 }.Select(q => $"q{q:0.00} {mix[(int)(q * (mix.Length - 1))]:0.000}")));
                    int[] tops = cl.Select(k => (int)c.Top[k]).OrderBy(h => h).ToArray();
                    sb.AppendLine($"CloudForest tops: p10 {tops[tops.Length / 10]}, p50 {tops[tops.Length / 2]}, p90 {tops[tops.Length * 9 / 10]}; " +
                                  $"under y 192 {100.0 * tops.Count(h => h < 192) / tops.Length:0.0} %, under 200 {100.0 * tops.Count(h => h < 200) / tops.Length:0.0} %, under 208 {100.0 * tops.Count(h => h < 208) / tops.Length:0.0} %");
                }

                // The Cherry Grove's petal patches: the share of its dry columns that roll petals (off the banks, before the
                // ground checks), for the shipped rule and a few probabilities and minimums around it.
                int grove = layout.Biomes.FindIndex(b => b.Name == "CherryGrove");
                Biome groveAsset = shipped.Biomes.Biomes.Find(b => b && b.name == "CherryGrove");
                int[] gs = Enumerable.Range(0, c.Count).Where(k => c.Wet[k] == 0 && c.Biome[k] == grove).ToArray();
                // Grove spots for the tour: dry samples below the tree line ranked by the Cherry Grove samples in the 5 × 5
                // square around them (32 apart), at least 512 blocks from each other.
                List<float2> groveSpots = new();
                foreach (int k in gs.Where(k => c.Top[k] < 190).OrderByDescending(k => {
                             int n = 0;
                             for (int di = -2; di <= 2; di++)
                             for (int dj = -2; dj <= 2; dj++)
                                 if (Id(k / side + di, k % side + dj) == grove) n++;
                             return n;
                         }).ThenBy(k => math.abs(grid[k].x) + math.abs(grid[k].y))){
                    if (groveSpots.Count >= 8) break;
                    if (groveSpots.Any(q => math.distance(q, grid[k]) < 512f)) continue;
                    groveSpots.Add(grid[k]);
                    int same = 0;
                    for (int di = -2; di <= 2; di++)
                    for (int dj = -2; dj <= 2; dj++)
                        if (Id(k / side + di, k % side + dj) == grove) same++;
                    sb.AppendLine($"  grove spot {grid[k].x} {grid[k].y} top {c.Top[k]} ({same}/25 around)");
                }

                if (gs.Length > 0 && groveAsset){
                    int petal = groveAsset.FloraRules.FindIndex(r => r.SpeciesVoxel && r.SpeciesVoxel.name == "PinkPetals");
                    float4[] factors = gs.Select(k => {
                        float4 f = 1f;
                        for (int n = 0; n < 4; n++) f[n] = FloraPlacement.DensityFactor((int)grid[k].x, (int)grid[k].y, n, cfg);
                        return f;
                    }).ToArray();

                    float Share(float p, float min) => RuleShare(groveAsset, petal, factors, p, min);

                    FloraRule shippedPetal = groveAsset.FloraRules[petal];
                    sb.AppendLine($"CherryGrove petals over {gs.Length} dry samples: shipped p {shippedPetal.Probability} min {shippedPetal.DensityMin} → {100 * Share(shippedPetal.Probability, shippedPetal.DensityMin):0.0} %; " +
                                  $"nominal sum {groveAsset.FloraRules.Sum(r => r.Probability):0.000}");
                    foreach (float p in new[]{ 0.2f, 0.25f, 0.3f, 0.35f, 0.45f, 0.55f })
                        sb.AppendLine($"  p {p:0.00}: " + string.Join(", ", new[]{ 0.6f, 0.8f, 1f, 1.2f, 1.4f }.Select(min => $"min {min:0.0} {100 * Share(p, min):0.0} %")));
                }

                sb.AppendLine("dry shares: " + string.Join(", ", dry.OrderByDescending(x => x.Value).Select(x => $"{layout.NameOf(x.Key)} {100.0 * x.Value / dryAll:0.0} %")));
                TestContext.WriteLine(sb.ToString());
            }
            finally{
                cfg.Dispose();
            }
        }

        private static void Visit(SurfaceRule rule, string parent, List<string> naming, List<string> missing){
            List<BiomeCondition> conditions = new();
            Collect(rule.Condition, conditions);
            foreach (BiomeCondition b in conditions.Where(b => b.Names.Contains(parent))){
                naming.Add(rule.Name);
                foreach (string child in Children[parent])
                    if (!b.Names.Contains(child))
                        missing.Add($"{rule.Name} lacks {child}");
            }

            if (rule.Action is SequenceAction s)
                foreach (SurfaceRule r in s.Rules)
                    Visit(r, parent, naming, missing);
        }

        private static void Collect(RuleCondition c, List<BiomeCondition> into){
            switch (c){
                case BiomeCondition b: into.Add(b); break;
                case NotCondition n: Collect(n.Inner, into); break;
                case ListCondition l:
                    foreach (RuleCondition i in l.Items) Collect(i, into);
                    break;
            }
        }
    }
}
