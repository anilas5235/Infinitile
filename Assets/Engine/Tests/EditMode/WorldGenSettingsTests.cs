using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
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

        private Biome Biome(string name, float amplitude, float[] weights, float erosion = 0.5f, float pv = 0f){
            Biome b = Create<Biome>(name);
            b.HeightAmplitude = amplitude;
            b.OctaveWeights = weights;
            b.TargetErosion = erosion;
            b.TargetPV = pv;
            return b;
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
                ["b"] = 1, ["a"] = 0.1f, ["c"] = new[]{ 2f, 0.5f }, ["d"] = GenArchitecture.BiomeFirst, ["e"] = (string)null
            });
            Assert.AreEqual("{\n  \"a\": 0.1,\n  \"b\": 1,\n  \"c\": [\n    2,\n    0.5\n  ],\n  \"d\": \"BiomeFirst\",\n  \"e\": null\n}\n", json);
        }

        [Test]
        public void CanonicalJson_FloatsRoundTrip(){
            float[] values ={ 0.1f, 1f / 3f, 0.04f, 1.6f, 136.25f, -0.2f, 1e-7f, 3.4e38f };
            foreach (float v in values)
                Assert.AreEqual(v, float.Parse(CanonicalJson.Float(v), CultureInfo.InvariantCulture), $"{v}");
        }

        [Test]
        public void ToCanonicalJson_IsDeterministicAndCultureIndependent(){
            WorldGenSettings a = Settings(Biome("Plains", 6f, new[]{ 1f, 0.6f }), Biome("Desert", 8f, new[]{ 1f, 0.8f }));
            WorldGenSettings b = Settings(Biome("Plains", 6f, new[]{ 1f, 0.6f }), Biome("Desert", 8f, new[]{ 1f, 0.8f }));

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
            StringAssert.Contains("\"Architecture\": \"BiomeFirst\"", first, "class default");
            StringAssert.Contains("\"TemperatureProfile\"", first, "own climate profiles are part of the manifest");
            StringAssert.Contains("\"RedistributionCurve\"", first);
            Assert.IsFalse(first.Contains("0,6"), "no culture-specific decimal separator");
        }

        [Test]
        public void ToCanonicalJson_ChangesWhenAnyParameterChanges(){
            WorldGenSettings s = Settings(Biome("Plains", 6f, new[]{ 1f }));
            string baseline = s.ToCanonicalJson();

            s.LambdaPV = 0.75f;
            string changedLambda = s.ToCanonicalJson();
            Assert.AreNotEqual(baseline, changedLambda);

            s.Biomes.Biomes[0].Jaggedness = 3f;
            string changedBiome = s.ToCanonicalJson();
            Assert.AreNotEqual(changedLambda, changedBiome, "inlined biome fields take part");

            s.Biomes.Biomes[0].IsUnderwaterBiome = true;
            string changedSubmerged = s.ToCanonicalJson();
            Assert.AreNotEqual(changedBiome, changedSubmerged, "the underwater flag takes part");
            s.BiomeHeightSmoothing = 64f;
            string changedSmoothing = s.ToCanonicalJson();
            Assert.AreNotEqual(changedSubmerged, changedSmoothing, "the classification smoothing takes part");
            s.BiomeHeightOctaves = 3;
            string changedOctaves = s.ToCanonicalJson();
            Assert.AreNotEqual(changedSmoothing, changedOctaves, "its octave count takes part");
            s.BiomeHeightPeaks = true;
            Assert.AreNotEqual(changedOctaves, s.ToCanonicalJson(), "its peak switch takes part");

            Assert.AreNotEqual(s.ToCanonicalJson(), s.ToCanonicalJson(42), "seed overload adds the seed");
            StringAssert.Contains("\"Seed\": 42", s.ToCanonicalJson(42));
        }

        /// <summary>Every field of a feature row that shapes the terrain takes part in the manifest: a changed value changes the text.</summary>
        [Test]
        public void ToCanonicalJson_ChangesWithEveryFieldOfAFeatureRow(){
            WorldGenSettings s = Settings(Biome("Plains", 6f, new[]{ 1f }));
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
            Biome plains = Biome("Plains", 6f, new[]{ 1f });
            Biome ocean = Biome("Ocean", 6f, new[]{ 1f });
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
        public void ToConfig_FlattensBiomesAndOctaveCoefficients(){
            WorldGenSettings s = Settings(
                Biome("Plains", 6f, new[]{ 1f, 0.6f, 0.3f, 0.12f, 0.05f, 0.02f }, 0.7f, -0.2f),
                Biome("Mountain", 22f, new[]{ 0.7f, 0.7f, 0.6f }, 0.15f, 0.6f)); // short weight list → zeros
            WorldGenConfig cfg = s.ToConfig(1337, allocator: Allocator.Temp);
            try{
                Assert.IsTrue(cfg.IsCreated);
                Assert.AreEqual(1337u, cfg.Seed);
                Assert.AreEqual(GenArchitecture.BiomeFirst, cfg.Architecture);
                Assert.AreEqual(6, cfg.OctaveCount);
                Assert.AreEqual(2, cfg.BiomeCount);
                CollectionAssert.AreEqual(new[]{ 512f, 256f, 128f, 64f, 32f, 16f }, cfg.OctaveWavelengths.ToArray());
                CollectionAssert.AreEqual(new[]{ 1f, 0.5f, 0.25f, 0.125f, 0.0625f, 0.03125f }, cfg.GlobalOctaveWeights.ToArray());

                Assert.AreEqual(0.7f, cfg.Biomes[0].targetErosion);
                Assert.AreEqual(-0.2f, cfg.Biomes[0].targetPV);
                Assert.AreEqual(136f, cfg.Biomes[0].heightOffset);
                Assert.AreEqual(0.6f, cfg.Biomes[1].targetPV);
                Assert.AreEqual(22f, cfg.Biomes[1].heightAmplitude);

                Assert.AreEqual(6f * 0.6f, cfg.OctaveCoefficient(0, 1), 1e-6f, "a_{0,1} = Amp × w");
                Assert.AreEqual(6f * 0.02f, cfg.OctaveCoefficient(0, 5), 1e-6f);
                Assert.AreEqual(22f * 0.7f, cfg.OctaveCoefficient(1, 0), 1e-6f);
                Assert.AreEqual(0f, cfg.OctaveCoefficient(1, 3), "missing weights are 0");
                Assert.AreEqual(12, cfg.OctaveCoefficients.Length);

                Assert.AreEqual(1.6f, cfg.Climate.WGain);
                Assert.AreEqual(0.4f, cfg.Climate.ContinentalHumidityInfluence, "coupling comes from WorldGenSettings itself");
                WorldFields f = ClimateFields.Sample(new float2(123f, -456f), cfg.Climate);
                Assert.That(f.E, Is.InRange(0f, 1f));
                Assert.That(f.PV, Is.InRange(-1f, 1f));
            }
            finally{
                cfg.Dispose();
            }
        }

        [Test]
        public void ToConfig_ThrowsOnEmptyBiomeSlot(){
            WorldGenSettings s = Settings(Biome("Plains", 6f, new[]{ 1f }), null);
            Assert.Throws<System.InvalidOperationException>(() => s.ToConfig(1, allocator: Allocator.Temp));
        }

        [Test]
        public void ToConfig_RejectsAnEmptyHeightRange(){
            // h = (H - Hmin)/(Hmax - Hmin) would be NaN or infinite.
            WorldGenSettings equal = Create<WorldGenSettings>("WG");
            equal.HeightMin = equal.HeightMax = 120f;
            WorldGenSettings inverted = Create<WorldGenSettings>("WG");
            inverted.HeightMin = 250f;
            inverted.HeightMax = 40f;
            WorldGenSettings nan = Create<WorldGenSettings>("WG");
            nan.HeightMax = float.NaN;

            foreach (WorldGenSettings s in new[]{ equal, inverted, nan })
                StringAssert.Contains("HeightMin",
                    Assert.Throws<System.InvalidOperationException>(() => s.ToConfig(1, allocator: Allocator.Temp)).Message);
        }

        [Test]
        public void ToConfig_RejectsInvalidScales(){
            WorldGenSettings octave = Create<WorldGenSettings>("WG");
            octave.OctaveWavelengths = new[]{ 512f, 0f };
            WorldGenSettings peak = Create<WorldGenSettings>("WG");
            peak.PeakWavelength = float.NaN;
            WorldGenSettings warp = Create<WorldGenSettings>("WG");
            warp.WarpWavelength = float.PositiveInfinity;
            WorldGenSettings climate = Create<WorldGenSettings>("WG");
            climate.continentalLayer.warpNoise.scale = -1800f;
            WorldGenSettings frequency = Create<WorldGenSettings>("WG");
            frequency.ClimateFrequencyScale = 0f;

            StringAssert.Contains("OctaveWavelengths[1]",
                Assert.Throws<System.InvalidOperationException>(() => octave.ToConfig(1, allocator: Allocator.Temp)).Message);
            StringAssert.Contains("PeakWavelength",
                Assert.Throws<System.InvalidOperationException>(() => peak.ToConfig(1, allocator: Allocator.Temp)).Message);
            StringAssert.Contains("WarpWavelength",
                Assert.Throws<System.InvalidOperationException>(() => warp.ToConfig(1, allocator: Allocator.Temp)).Message);
            StringAssert.Contains("continentalLayer.warpNoise.scale",
                Assert.Throws<System.InvalidOperationException>(() => climate.ToConfig(1, allocator: Allocator.Temp)).Message);
            StringAssert.Contains("ClimateFrequencyScale",
                Assert.Throws<System.InvalidOperationException>(() => frequency.ToConfig(1, allocator: Allocator.Temp)).Message);
        }

        [Test]
        public void ToConfig_RejectsAClimateWithoutOctaves(){
            // No octave normalises by a zero amplitude sum: a NaN climate that classifies to no biome.
            WorldGenSettings none = Create<WorldGenSettings>("WG");
            none.erosionProfile.octaves = 0;
            WorldGenSettings warp = Create<WorldGenSettings>("WG");
            warp.continentalLayer.warpNoise.octaves = -1;
            WorldGenSettings missing = Create<WorldGenSettings>("WG");
            missing.humidityProfile = null;

            StringAssert.Contains("erosionProfile.octaves",
                Assert.Throws<System.InvalidOperationException>(() => none.ToConfig(1, allocator: Allocator.Temp)).Message);
            StringAssert.Contains("continentalLayer.warpNoise.octaves",
                Assert.Throws<System.InvalidOperationException>(() => warp.ToConfig(1, allocator: Allocator.Temp)).Message);
            StringAssert.Contains("humidityProfile",
                Assert.Throws<System.InvalidOperationException>(() => missing.ToConfig(1, allocator: Allocator.Temp)).Message);
        }

        [Test]
        public void ToConfig_RejectsAnActiveBiomeWithoutBlocks(){
            // The registry only logs a broken biome (it may be inactive); the active set must still fail loudly.
            WorldGenSettings s = Settings(Biome("Plains", 6f, new[]{ 1f }));
            StringAssert.Contains("Plains", Assert.Throws<System.InvalidOperationException>(
                () => s.ToConfigWithVoxelIds(1, _ => 1, Allocator.Temp)).Message);
        }

        [Test]
        public void ToConfig_WithoutBiomeSetGivesEmptyBiomes(){
            WorldGenSettings s = Create<WorldGenSettings>("WG");
            WorldGenConfig cfg = s.ToConfig(1, allocator: Allocator.Temp);
            Assert.AreEqual(0, cfg.BiomeCount);
            Assert.AreEqual(0, cfg.OctaveCoefficients.Length);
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

        [Test]
        public void BiomeDef_CarriesTheExtendedFields(){
            Biome b = Biome("Snow", 14f, new[]{ 0.8f }, 0.35f, 0.3f);
            b.HeightOffset = 158f;
            b.Jaggedness = 15f;
            b.TargetHeight = 0.85f;
            Biome.BiomeDef def = b.ToStruct();
            Assert.AreEqual(0.35f, def.targetErosion);
            Assert.AreEqual(0.3f, def.targetPV);
            Assert.AreEqual(0.85f, def.targetElevation);
            Assert.AreEqual(0, def.elevationIsFloor, "the height target is two-sided by default");
            b.TargetHeightIsFloor = true;
            Assert.AreEqual(1, b.ToStruct().elevationIsFloor);
            Assert.AreEqual(0, def.isUnderwaterBiome, "any column may take a biome by default");
            b.IsUnderwaterBiome = true;
            Assert.AreEqual(1, b.ToStruct().isUnderwaterBiome);
            Assert.AreEqual(158f, def.heightOffset);
            Assert.AreEqual(14f, def.heightAmplitude);
            Assert.AreEqual(15f, def.jaggedness);
            Assert.AreEqual(0, def.floraRuleCount);
        }
    }
}
