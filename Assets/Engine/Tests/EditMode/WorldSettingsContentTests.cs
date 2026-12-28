using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Voxel = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The voxels the shipped world settings, their biome set and the biomes name. A field without a voxel gives id 0 to the
    ///     generator, so a deleted or forgotten voxel would become air in the world, or a rule that silently never runs (DEC-1239).
    /// </summary>
    [Category(TestTiers.Smoke)]
    [Category(TestAreas.Engine)]
    public class WorldSettingsContentTests{
        private const string SettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        /// <summary>The voxel fields whose tooltip says what an empty one means. A new field belongs here only when it does so too.</summary>
        private static readonly HashSet<string> MayBeEmpty = new(){
            "WorldGenSettings.DensityStoneVoxel", // empty: the first biome's stone
            "Biome.SnowTopBlock", "Biome.StrataBlock", "Biome.ForestFloorBlock", "Biome.MeadowBlock", "Biome.BeachBlock",
            "FloraRule.StackTopVoxel", "FloraRule.TallVoxel", "FloraRule.TallTopVoxel",
            "OreRule.DeepOre", "StrataBody.Halo", "VolcanoBodySettings.FootRock"
        };

        private WorldGenSettings _settings;

        [OneTimeSetUp]
        public void SetUp(){
            _settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(SettingsPath);
            Assert.IsNotNull(_settings, SettingsPath);
        }

        private IEnumerable<Object> Assets(){
            yield return _settings;
            yield return _settings.Biomes;
            foreach (Biome biome in _settings.Biomes.Biomes) yield return biome;
        }

        /// <summary>No reference to a deleted asset, of whatever kind: every guid in the files belongs to a file that is there.</summary>
        [Test]
        public void References_PointToAssetsThatExist(){
            List<string> dead = new();
            foreach (Object asset in Assets()){
                Assert.IsTrue(asset, "a biome slot is empty");
                string path = AssetDatabase.GetAssetPath(asset);
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                    foreach (Match m in Regex.Matches(lines[i], "guid: ([0-9a-f]{32})")){
                        string guid = m.Groups[1].Value, target = AssetDatabase.GUIDToAssetPath(guid);
                        // Unity's own assets have guids of zeros and no file
                        if (guid.StartsWith("0000000000000000")) continue;
                        if (string.IsNullOrEmpty(target) || !File.Exists(target)) dead.Add($"{path}:{i + 1} {lines[i].Trim()}");
                    }
            }

            Assert.IsEmpty(dead, "references to deleted assets:\n" + string.Join("\n", dead));
        }

        /// <summary>No empty voxel field but those that may be empty, and no empty place in a list of voxels.</summary>
        [Test]
        public void VoxelFields_AreFilled(){
            List<string> empty = new();
            int filled = 0;
            foreach (Object asset in Assets()) Walk(asset, asset.name, empty, ref filled);
            TestContext.WriteLine($"{filled} voxel references");
            Assert.Greater(filled, 500, "the walk reads the settings");
            Assert.IsEmpty(empty, "empty voxel fields:\n" + string.Join("\n", empty));
        }

        private static void Walk(object owner, string path, List<string> empty, ref int filled){
            // Speleothems without a tip are off as a whole; with one, every piece is needed.
            if (owner is CaveSpeleothemRow row && !row.Block && !row.PieceBase && !row.PieceMiddle && !row.PieceFrustum && !row.PieceTip) return;
            foreach (FieldInfo field in owner.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)){
                if (field.IsNotSerialized || !field.IsPublic && field.GetCustomAttribute<SerializeField>() == null) continue;
                object value = field.GetValue(owner);
                string name = $"{path}.{field.Name}";
                if (field.FieldType == typeof(Voxel)){
                    if ((Voxel)value) filled++;
                    else if (!Optional(owner, field)) empty.Add($"{name} ({field.DeclaringType!.Name}.{field.Name})");
                }
                else if (value is IList list){
                    for (int i = 0; i < list.Count; i++){
                        string at = $"{name}[{i}]";
                        if (field.FieldType == typeof(Voxel[]) || field.FieldType == typeof(List<Voxel>)){
                            if ((Voxel)list[i]) filled++;
                            else empty.Add(at);
                        }
                        else if (IsPart(list[i])) Walk(list[i], at, empty, ref filled);
                    }
                }
                else if (IsPart(value)) Walk(value, name, empty, ref filled);
            }
        }

        /// <summary>A serialized object of the project's own inside an asset.</summary>
        private static bool IsPart(object value){
            Type type = value?.GetType();
            return type is{ IsPrimitive: false, IsEnum: false } && value is not Object && type.Namespace != null && type.Namespace.StartsWith("Engine.") &&
                   type.IsDefined(typeof(SerializableAttribute), false);
        }

        private static bool Optional(object owner, FieldInfo field){
            string name = $"{field.DeclaringType!.Name}.{field.Name}";
            // A flora rule names one species: a voxel, a structure, a tree or a set of templates.
            if (name == "FloraRule.SpeciesVoxel") return owner is FloraRule rule && (rule.SpeciesStructure || rule.SpeciesTree || rule.TemplateSet);
            // The host counts only where the rule asks for one.
            if (name == "OreRule.Host") return owner is OreRule{ Hosts: not OreHosts.Host };
            return MayBeEmpty.Contains(name);
        }
    }
}
