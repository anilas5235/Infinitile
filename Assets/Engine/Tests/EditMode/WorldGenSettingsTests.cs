using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.EditMode{
    /// <summary>Settings asset, canonical JSON, Burst mirror and biome set.</summary>
    [Category(TestAreas.Terrain)]
    public class WorldGenSettingsTests{
        private readonly List<Object> _created = new();

        [TearDown]
        public void TearDown(){
            foreach (Object o in _created) Object.DestroyImmediate(o);
            _created.Clear();
        }

        private T Create<T>(string name) where T : ScriptableObject{
            T so = ScriptableObject.CreateInstance<T>();
            so.name = name;
            _created.Add(so);
            return so;
        }

        private Biome Biome(string name){
            return Create<Biome>(name);
        }

        private WorldGenSettings Settings(params Biome[] biomes){
            BiomeSet set = Create<BiomeSet>("Set");
            set.Biomes.AddRange(biomes);
            WorldGenSettings s = Create<WorldGenSettings>("WG");
            s.Biomes = set;
            return s;
        }

        // --- Canonical JSON -----------------------------------------------------------------------------------------

        [Test]
        public void CanonicalJson_SortsKeysAndUsesInvariantRoundTripFloats(){
            string json = CanonicalJson.Serialize(new Dictionary<string, object>{
                ["b"] = 1, ["a"] = 0.1f, ["c"] = new[]{ 2f, 0.5f }, ["d"] = BlendMethod.DistanceBlend, ["e"] = (string)null
            });
            Assert.AreEqual("{\n  \"a\": 0.1,\n  \"b\": 1,\n  \"c\": [\n    2,\n    0.5\n  ],\n  \"d\": \"DistanceBlend\",\n  \"e\": null\n}\n", json);
        }

        [Test]
        public void CanonicalJson_FloatsRoundTrip(){
            float[] values ={ 0.1f, 1f / 3f, 0.04f, 1.6f, 136.25f, -0.2f, 1e-7f, 3.4e38f };
            foreach (float v in values)
                Assert.AreEqual(v, float.Parse(CanonicalJson.Float(v), CultureInfo.InvariantCulture), $"{v}");
        }

        [Test]
        public void ToCanonicalJson_IsDeterministicAndCultureIndependent(){
            WorldGenSettings a = Settings(Biome("Plains"), Biome("Desert"));
            WorldGenSettings b = Settings(Biome("Plains"), Biome("Desert"));

            string first = a.ToCanonicalJson();
            CultureInfo previous = Thread.CurrentThread.CurrentCulture;
            try{
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                Assert.AreEqual(first, a.ToCanonicalJson(), "same instance, German culture");
                Assert.AreEqual(first, b.ToCanonicalJson(), "second instance with identical values");
            }
            finally{
                Thread.CurrentThread.CurrentCulture = previous;
            }

            StringAssert.Contains("\"Name\": \"Desert\"", first, "BiomeSet contents are inlined");
            StringAssert.Contains("\"MaterialMethod\": \"None\"", first, "class default");
            StringAssert.Contains("\"ForestFloorDensity\": 1.5", first, "no culture-specific decimal separator");
        }

        [Test]
        public void ToCanonicalJson_ChangesWhenAnyParameterChanges(){
            WorldGenSettings s = Settings(Biome("Plains"));
            string text = s.ToCanonicalJson();

            void Changes(string what, System.Action change){
                change();
                string now = s.ToCanonicalJson();
                Assert.AreNotEqual(text, now, what);
                text = now;
            }

            Changes("the water level", () => s.WaterLevel++);
            Changes("the blend width", () => s.MaterialBlendWidth = 24f);
            Changes("a cave field", () => s.Caves.LavaLevel++);
            Changes("an inlined biome field", () => s.Biomes.Biomes[0].BeachHeight++);
            Changes("the underwater flag", () => s.Biomes.Biomes[0].IsUnderwaterBiome = true);

            Assert.AreNotEqual(s.ToCanonicalJson(), s.ToCanonicalJson(42), "seed overload adds the seed");
            StringAssert.Contains("\"Seed\": 42", s.ToCanonicalJson(42));
        }

        /// <summary>Every field of a feature row that shapes the terrain takes part in the manifest: a changed value changes the text.</summary>
        [Test]
        public void ToCanonicalJson_ChangesWithEveryFieldOfAFeatureRow(){
            WorldGenSettings s = Settings(Biome("Plains"));
            FeatureType row = new(){
                Shape = FeatureShape.Disc, Fluid = LocalFluidKind.Water, VariantWeights = new List<float>{ 1f, 2f }, ActivityWeights = new List<float>{ 3f },
                Conditions = new List<FeatureCondition>{ new() }
            };
            s.Features = new List<FeatureType>{ row };
            string baseline = s.ToCanonicalJson();
            foreach (System.Reflection.FieldInfo field in typeof(FeatureType).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)){
                object before = field.GetValue(row);
                field.SetValue(row, before switch{
                    int i => i + 1,
                    float f => f + .125f,
                    bool b => !b,
                    string name => name + "x",
                    ProvinceMask => ProvinceMask.Volcanic,
                    FeatureShape => FeatureShape.Volcano,
                    LocalFluidKind => LocalFluidKind.Lava,
                    List<float> weights => weights.Select(w => w + 1f).ToList(),
                    List<Biome> => new List<Biome>{ s.Biomes.Biomes[0] },
                    List<FeatureCondition> => new List<FeatureCondition>{ new(){ Max = 2f } },
                    _ => throw new System.NotSupportedException($"{field.Name}: change a {field.FieldType.Name} here")
                });
                Assert.AreNotEqual(baseline, s.ToCanonicalJson(), $"{field.Name} is not in the manifest");
                field.SetValue(row, before);
            }

            Assert.AreEqual(baseline, s.ToCanonicalJson());
        }

        // --- Biome set ----------------------------------------------------------------------------------------------

        [Test]
        public void BiomeSet_MapsIndexToNameInAssetOrder(){
            Biome plains = Biome("Plains");
            Biome ocean = Biome("Ocean");
            WorldGenSettings s = Settings(plains, ocean);

            Assert.AreEqual(2, s.Biomes.Count);
            Assert.AreEqual("Plains", s.Biomes.NameOf(0));
            Assert.AreEqual("Ocean", s.Biomes.NameOf(1));
            Assert.AreEqual(1, s.Biomes.IndexOf(ocean));
            Assert.AreEqual("<7>", s.Biomes.NameOf(7), "out of range gives a placeholder");
            CollectionAssert.AreEqual(new[]{ "Plains", "Ocean" }, s.Biomes.Names());
        }

        // --- Burst mirror -------------------------------------------------------------------------------------------

        [Test]
        public void ToConfig_MirrorsTheBiomesInOrder(){
            Biome plains = Biome("Plains"), mountain = Biome("Mountain");
            plains.ForestFloorDensity = .5f;
            mountain.ForestFloorDensity = 1.25f;
            WorldGenSettings s = Settings(plains, mountain);
            s.WaterLevel = 99;
            WorldGenConfig cfg = s.ToConfig(1337, allocator: Allocator.Temp);
            try{
                Assert.IsTrue(cfg.IsCreated);
                Assert.AreEqual(1337u, cfg.Seed);
                Assert.AreEqual(99, cfg.WaterLevel);
                Assert.AreEqual(2, cfg.BiomeCount);
                Assert.AreEqual((.5f, 1.25f), (cfg.Biomes[0].forestFloorDensity, cfg.Biomes[1].forestFloorDensity));
                Assert.AreEqual(0, cfg.Biomes[0].floraRuleCount);
            }
            finally{
                cfg.Dispose();
            }
        }

        /// <summary>A wavelength or a blend width the passes cannot divide by is an error, not a world of NaN.</summary>
        [Test]
        public void ToConfig_RejectsInvalidScales(){
            void Rejects(string field, System.Action<WorldGenSettings> change){
                WorldGenSettings s = Create<WorldGenSettings>("WG");
                change(s);
                StringAssert.Contains(field, Assert.Throws<System.InvalidOperationException>(() => s.ToConfig(1, allocator: Allocator.Temp)).Message);
            }

            Rejects("TreesDensityWavelength", s => s.TreesDensityWavelength = 0f);
            Rejects("FlowersDensityWavelength", s => s.FlowersDensityWavelength = float.NaN);
            Rejects("Caves.VeinGapWavelength", s => s.Caves.VeinGapWavelength = float.PositiveInfinity);
            Rejects("MaterialBlendWidth", s => {
                s.MaterialMethod = BlendMethod.DistanceBlend;
                s.MaterialBlendWidth = -32f;
            });
            WorldGenSettings unused = Create<WorldGenSettings>("WG");
            unused.MaterialBlendWidth = 0f; // the width of a blend that is off
            unused.ToConfig(1, allocator: Allocator.Temp).Dispose();
        }

        [Test]
        public void ToConfig_ThrowsOnEmptyBiomeSlot(){
            WorldGenSettings s = Settings(Biome("Plains"), null);
            Assert.Throws<System.InvalidOperationException>(() => s.ToConfig(1, allocator: Allocator.Temp));
        }

        [Test]
        public void ToConfig_RejectsAnActiveBiomeWithoutBlocks(){
            // The registry only logs a broken biome (it may be inactive); the active set must still fail loudly.
            WorldGenSettings s = Settings(Biome("Plains"));
            StringAssert.Contains("Plains", Assert.Throws<System.InvalidOperationException>(
                () => s.ToConfigWithVoxelIds(1, _ => 1, Allocator.Temp)).Message);
        }

        [Test]
        public void ToConfig_WithoutBiomeSetGivesEmptyBiomes(){
            WorldGenSettings s = Create<WorldGenSettings>("WG");
            WorldGenConfig cfg = s.ToConfig(1, allocator: Allocator.Temp);
            Assert.AreEqual(0, cfg.BiomeCount);
            cfg.Dispose();
        }

        [Test]
        public void DefaultConfigs_DisposeSafely(){
            // A default GeneratorConfig carries a default WorldGenConfig that owns nothing and disposes safely.
            default(WorldGenConfig).Dispose();
            GeneratorConfig generator = default;
            Assert.IsFalse(generator.WorldGen.IsCreated);
            generator.Dispose();
        }
    }
}
