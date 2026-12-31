using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     <see cref="WorldGenSettings.SettingsHash" /> tells whether the settings of a saved world are still the ones of today, so it
    ///     must see every field that can change the world. The test finds the fields itself: a new one that is neither written
    ///     into the JSON nor on the list of exceptions fails.
    /// </summary>
    [Category(TestAreas.Terrain)]
    public class WorldGenSettingsHashTests{
        /// <summary>
        ///     Fields that change no voxel, as type and field name. Only what the player sees or an Editor window shows may stand
        ///     here; everything else belongs into <c>WorldGenSettingsJson</c>.
        /// </summary>
        private static readonly string[] NotInTheWorld ={
            "Biome.RepresentativeColor", "Biome.WaterColor", "Biome.WaterFogColor", "Biome.GrassColor", "Biome.FoliageColor", "Biome.LitterColor",
            "Biome.FogColor", "Biome.FogDensity", "BiomeSet.ImplausibleNeighbours"
        };

        private readonly List<Object> _created = new();
        private int _names;

        [TearDown]
        public void TearDown(){
            foreach (Object o in _created) Object.DestroyImmediate(o);
            _created.Clear();
            PlantTemplateLibrary.Extra.Clear();
        }

        // --- Every field --------------------------------------------------------------------------------------------

        [Test]
        public void EveryFieldOfTheSettings_IsInTheJson_OrOnTheListOfExceptions(){
            WorldGenSettings settings = (WorldGenSettings)Filled(typeof(WorldGenSettings));
            string Json() => WorldGenSettingsJson.Serialize(settings, null, false);
            string baseline = Json();
            List<string> missing = new();
            HashSet<string> unused = new(NotInTheWorld);
            int seen = 0;
            Walk(settings, "WorldGenSettings", (path, change, restore) => {
                seen++;
                change();
                bool written = Json() != baseline;
                restore();
                string exception = NotInTheWorld.FirstOrDefault(path.Replace(" (empty)", "").Split(" > ").Contains);
                if (exception == null && !written) missing.Add(path);
                if (exception != null && !written) unused.Remove(exception);
            });
            Assert.AreEqual(baseline, Json(), "the test puts every value back");
            Assert.IsEmpty(missing, "Not in WorldGenSettingsJson: a saved world would not notice a change of\n" + string.Join("\n", missing));
            Assert.IsEmpty(unused, "On the list of exceptions, but gone or in the JSON");
            TestContext.WriteLine($"{seen} values changed one by one");
            Assert.Greater(seen, 300, "the walk goes through the nested rows");
        }

        /// <summary>Calls <paramref name="visit" /> with a change and its way back for every value under <paramref name="owner" />.</summary>
        private void Walk(object owner, string path, Action<string, Action, Action> visit){
            string type = owner.GetType().Name;
            foreach (FieldInfo field in Fields(owner.GetType()))
                Visit(field.FieldType, $"{path} > {type}.{field.Name}", () => field.GetValue(owner), v => field.SetValue(owner, v), visit);
        }

        private void Visit(Type type, string path, Func<object> get, Action<object> set, Action<string, Action, Action> visit){
            object value = get();
            Type element = ElementOf(type);
            if (element != null){
                visit(path + " (empty)", () => set(ListOf(type)), () => set(value));
                IList list = (IList)value;
                Visit(element, path, () => list[0], v => list[0] = v, visit);
            }
            else if (IsRow(type) || type == typeof(BiomeSet) || (type == typeof(Biome) && path.EndsWith("BiomeSet.Biomes", StringComparison.Ordinal))){
                if (type.IsValueType) // a copy: write it back with every change
                    foreach (FieldInfo field in Fields(type))
                        Visit(field.FieldType, $"{path} > {type.Name}.{field.Name}", () => field.GetValue(get()), v => {
                            object row = get();
                            field.SetValue(row, v);
                            set(row);
                        }, visit);
                else Walk(value, path, visit);
            }
            else visit(path, () => set(Other(type, value)), () => set(value));
        }

        /// <summary>An object with no field at its default: one row in every list, an asset in every reference, every switch on.</summary>
        private object Filled(Type type){
            Type element = ElementOf(type);
            if (element != null) return ListOf(type, Filled(element));
            if (type == typeof(TextAsset)) return Set("{}");
            if (type == typeof(string)) return "text" + _names++;
            if (type.IsPrimitive || type.IsEnum || type.Namespace == "UnityEngine") return Other(type, Activator.CreateInstance(type));
            object made;
            if (typeof(ScriptableObject).IsAssignableFrom(type)){
                ScriptableObject asset = ScriptableObject.CreateInstance(type);
                asset.name = type.Name + _names++;
                _created.Add(asset);
                if (type != typeof(WorldGenSettings) && type != typeof(BiomeSet) && type != typeof(Biome)) return asset; // the JSON has its name
                made = asset;
            }
            else made = Activator.CreateInstance(type);

            foreach (FieldInfo field in Fields(type))
                field.SetValue(made, field.FieldType == typeof(Biome) || (ElementOf(field.FieldType) == typeof(Biome) && type != typeof(BiomeSet))
                    ? BiomeReference(field.FieldType)
                    : Filled(field.FieldType));
            return made;
        }

        private object BiomeReference(Type type){
            Biome biome = ScriptableObject.CreateInstance<Biome>();
            biome.name = "Biome" + _names++;
            _created.Add(biome);
            return type == typeof(Biome) ? biome : ListOf(type, biome);
        }

        /// <summary>A value of the same type that differs from <paramref name="value" /> and is no default.</summary>
        private object Other(Type type, object value){
            if (type.IsEnum){
                object zero = Enum.ToObject(type, 0);
                return Enum.GetValues(type).Cast<object>().FirstOrDefault(v => !v.Equals(value) && !v.Equals(zero)) ?? zero;
            }

            switch (value){
                case bool b: return !b;
                case int i: return i + 1;
                case uint u: return u + 1;
                case byte n: return (byte)(n + 1);
                case ushort s: return (ushort)(s + 1);
                case float f: return f + .125f;
                case string text: return text + "x";
                case Vector2 v: return v + new Vector2(.125f, .25f);
                case Vector2Int v: return v + new Vector2Int(1, 2);
                case Color c: return new Color(c.r + .125f, c.g, c.b, 1f);
                case Color32 c: return new Color32((byte)(c.r + 1), c.g, c.b, 255);
                case TextAsset: return Set("{}");
                case Biome: return BiomeReference(typeof(Biome));
                case ScriptableObject: return Filled(type);
                default: throw new NotSupportedException($"The settings have a field of type {type.Name}: say here how to change one.");
            }
        }

        private TextAsset Set(string text){
            TextAsset file = new(text){ name = "File" + _names++ + PlantTemplateLibrary.SetSuffix };
            _created.Add(file);
            return file;
        }

        private static IEnumerable<FieldInfo> Fields(Type type){
            return type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(f => !f.IsInitOnly && !f.IsNotSerialized && (f.IsPublic || f.IsDefined(typeof(SerializeField))));
        }

        private static Type ElementOf(Type type){
            if (type.IsArray) return type.GetElementType();
            return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;
        }

        private static object ListOf(Type type, params object[] items){
            IList list = type.IsArray ? Array.CreateInstance(ElementOf(type), items.Length) : (IList)Activator.CreateInstance(type);
            for (int i = 0; i < items.Length; i++)
                if (type.IsArray) list[i] = items[i];
                else list.Add(items[i]);
            return list;
        }

        /// <summary>A class or struct of the settings, whose fields count one by one.</summary>
        private static bool IsRow(Type type){
            return !type.IsPrimitive && !type.IsEnum && type != typeof(string) && type.Namespace != "UnityEngine" && !typeof(Object).IsAssignableFrom(type);
        }

        // --- The hash -----------------------------------------------------------------------------------------------

        [Test]
        public void ShippedSettings_HaveAHash_ThatNamesEveryFileOfTheGenerator(){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>("Assets/EngineSettings/WorldGenSettings.asset");
            Assert.IsNotNull(shipped);
            StringAssert.IsMatch("^sha1:[0-9a-f]{40}$", shipped.SettingsHash());
            Assert.AreEqual(shipped.SettingsHash(), shipped.SettingsHash());
            string json = shipped.ToCanonicalJson();
            StringAssert.Contains($"\"NoiseGraph\": \"{WorldGenSettingsJson.Hash(ShippedNoiseGraph.LoadJson())}\"", json);
            StringAssert.Contains($"\"SurfaceRules\": \"{WorldGenSettingsJson.Hash(SurfaceRuleSet.LoadShippedJson())}\"", json);
            string[] sets = shipped.Biomes.Biomes.SelectMany(b => b.FloraRules).Select(r => r.TemplateSet)
                .Append(shipped.Volcano.DeadTrees).Append(shipped.Volcano.PalmTrees).Where(s => s).Select(s => s.name).Distinct().ToArray();
            Assert.Greater(sets.Length, 5);
            foreach (string set in sets) StringAssert.IsMatch($"\"Standard/{set}\": \"sha1:[0-9a-f]{{40}}\"", json);
        }

        /// <summary>Git writes other line ends on Windows than on Linux; a world saved on one must be the same on the other.</summary>
        [Test]
        public void Hash_DoesNotSeeTheLineEnds_ButEveryCharacter(){
            Assert.AreEqual(WorldGenSettingsJson.Hash("{\n1\n}"), WorldGenSettingsJson.Hash("{\r\n1\r\n}"));
            Assert.AreNotEqual(WorldGenSettingsJson.Hash("{\n1\n}"), WorldGenSettingsJson.Hash("{\n2\n}"));
            Assert.AreEqual("sha1:a9993e364706816aba3e25717850c26c9cd0d89d", WorldGenSettingsJson.Hash("abc"), "SHA-1's own example");
        }

        [Test]
        public void Hash_ChangesWithATemplateSet_AndWithATemplateItNames(){
            const string name = "hash-test-tree";
            WorldGenSettings settings = (WorldGenSettings)Filled(typeof(WorldGenSettings));
            TextAsset set = Set($"{{\"formatVersion\": {PlantTemplate.FormatVersion}, \"kind\": \"set\", \"name\": \"t\", \"templates\": [{{\"file\": \"{name}\"}}]}}");
            settings.Biomes.Biomes[0].FloraRules[0].TemplateSet = set;
            PlantTemplateLibrary.Extra[name] = "one";
            string one = settings.SettingsHash();
            PlantTemplateLibrary.Extra[name] = "two";
            string two = settings.SettingsHash();
            Assert.AreNotEqual(one, two, "the template's text");
            PlantTemplateLibrary.Extra[name] = "one";
            Assert.AreEqual(one, settings.SettingsHash());

            TextAsset other = Set(set.text + " ");
            other.name = set.name;
            settings.Biomes.Biomes[0].FloraRules[0].TemplateSet = other;
            Assert.AreNotEqual(one, settings.SettingsHash(), "the set's text, under the same name");
        }
    }
}
