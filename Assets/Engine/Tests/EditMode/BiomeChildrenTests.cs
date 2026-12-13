using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using NUnit.Framework;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Child biomes (AD-184): a new biome starts as a copy of its parent and takes its boxes out of the parent's, so
    ///     every surface rule and every rule list that names the parent also names the child, the child takes the
    ///     parent's implausible pairs, and it keeps the parent's ground blocks. A missed name would leave a child without
    ///     its parent's ground (a bank lip, rock on steep ground, a stratum, a pond floor).
    /// </summary>
    public class BiomeChildrenTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        /// <summary>Parent → children. The cloud forest (Mountain) and the Cherry Grove (Plains) join with their slices.</summary>
        private static readonly Dictionary<string, string[]> Children = new(){
            ["Forest"] = new[]{ "BirchForest", "AutumnForest" } // DEC-720, DEC-723
        };

        private static IEnumerable<string> Parents => Children.Keys;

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
                    else if (e.propertyType == SerializedPropertyType.Generic && e.FindPropertyRelative("Biome") is{ objectReferenceValue: Biome eb }){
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
                foreach (BiomePair pair in set.ImplausibleNeighbours.Where(x => x.First == p || x.Second == p)){
                    Biome other = pair.First == p ? pair.Second : pair.First;
                    Assert.IsTrue(set.ImplausibleNeighbours.Any(x => x.First == c && x.Second == other || x.First == other && x.Second == c),
                        $"{name} takes {parent}'s implausible pair with {other.name}");
                }

                Assert.AreEqual(p.TopBlock, c.TopBlock, name + " TopBlock");
                Assert.AreEqual(p.UnderwaterTopBlock, c.UnderwaterTopBlock, name + " UnderwaterTopBlock");
                Assert.AreEqual(p.UnderBlock, c.UnderBlock, name + " UnderBlock");
                Assert.AreEqual(p.StoneBlock, c.StoneBlock, name + " StoneBlock");
                Assert.AreEqual(p.RockBlock, c.RockBlock, name + " RockBlock");
                Assert.AreEqual(p.BeachBlock, c.BeachBlock, name + " BeachBlock");
                Assert.AreEqual(p.SnowTopBlock, c.SnowTopBlock, name + " SnowTopBlock");
                Assert.AreEqual(p.MeadowBlock, c.MeadowBlock, name + " MeadowBlock");
                Assert.AreEqual(p.NeverSnows, c.NeverSnows, name + " NeverSnows");
                Assert.AreEqual(p.FreezesWater, c.FreezesWater, name + " FreezesWater");
                Assert.AreEqual(p.IsUnderwaterBiome, c.IsUnderwaterBiome, name + " IsUnderwaterBiome");
                CollectionAssert.AreEqual(p.StrataPalette, c.StrataPalette, name + " StrataPalette");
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
