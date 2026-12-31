using System.Collections.Generic;
using System.Text.RegularExpressions;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.EditMode{
    /// <summary>Flora rules that cannot grow what they name: the builder says so and leaves the other rules alone.</summary>
    [Category(TestAreas.Flora)]
    public class FloraConfigBuilderTests{
        private readonly List<Object> _created = new();
        private WorldGenConfig _cfg;

        [TearDown]
        public void TearDown(){
            _cfg.Dispose();
            _cfg = default;
            foreach (Object o in _created) Object.DestroyImmediate(o);
            _created.Clear();
        }

        private T Create<T>(string name) where T : ScriptableObject{
            T so = ScriptableObject.CreateInstance<T>();
            so.name = name;
            _created.Add(so);
            return so;
        }

        private void Build(params FloraRule[] rules){
            Biome biome = Create<Biome>("Meadow");
            biome.FloraRules = new List<FloraRule>(rules);
            _cfg.Biomes = new NativeArray<Biome.BiomeDef>(1, Allocator.Persistent);
            FloraConfigBuilder.Build(new[]{ biome }, _ => 7, null, 3, false, Allocator.Persistent, ref _cfg, null);
        }

        [Test]
        public void Rule_WithAnUnusableSet_PlacesNothing_AndKeepsItsShareOfTheRoll(){
            Voxel plant = Create<Voxel>("Tuft");
            plant.meshLayer = MeshLayer.Foliage;
            // Two of them: the builder reports a set only once
            TextAsset broken = new("{ }"){ name = "Broken.set" }, alsoBroken = new("{ }"){ name = "AlsoBroken.set" };
            _created.Add(broken);
            _created.Add(alsoBroken);
            LogAssert.Expect(LogType.Error, new Regex("Meadow: flora rule 1's template set Broken.set is not used"));
            LogAssert.Expect(LogType.Error, new Regex("Meadow: flora rule 3's template set AlsoBroken.set is not used"));

            Build(new FloraRule{ SpeciesVoxel = plant, Probability = .25f }, new FloraRule{ TemplateSet = broken, Probability = .125f },
                new FloraRule{ SpeciesVoxel = plant, Probability = .25f, MaxStackHeight = 3 }, new FloraRule{ SpeciesVoxel = plant, TemplateSet = alsoBroken, Probability = .125f });

            Assert.AreEqual(3, _cfg.FloraRules.Length, "the rule with nothing but the broken set is left out");
            Assert.AreEqual(3, _cfg.Biomes[0].floraRuleCount);
            Assert.AreEqual((0f, .25f), (_cfg.FloraRules[0].CumulativeStart, _cfg.FloraRules[0].CumulativeEnd));
            Assert.AreEqual((.375f, .625f), (_cfg.FloraRules[1].CumulativeStart, _cfg.FloraRules[1].CumulativeEnd), "the share before it stays empty");
            Assert.AreEqual((0, 1, 0), ((int)_cfg.FloraRules[0].MultiBlock, (int)_cfg.FloraRules[1].MultiBlock, (int)_cfg.FloraRules[2].MultiBlock), "only the stack");
            for (int i = 0; i < 3; i++) Assert.AreEqual((-1, 7), (_cfg.FloraRules[i].TemplateSet, (int)_cfg.FloraRules[i].Voxel), $"rule {i} grows its voxel");
        }

        /// <summary>A rule that leaves its share empty is rolled like any other, never grows, and moves no rule after it.</summary>
        [Test]
        public void Rule_ThatLeavesItsShareEmpty_IsRolledAndGrowsNothing(){
            Voxel plant = Create<Voxel>("Tuft");
            plant.meshLayer = MeshLayer.Foliage;
            Build(new FloraRule{ SpeciesVoxel = plant, Probability = .125f }, new FloraRule{ LeavesEmpty = true, Probability = .25f },
                new FloraRule{ SpeciesVoxel = plant, Probability = .25f });

            Assert.AreEqual(3, _cfg.Biomes[0].floraRuleCount, "it stays in the list, so the density noise scales its share as well");
            FloraRuleDef empty = _cfg.FloraRules[1];
            Assert.AreEqual((.125f, .375f, .25f), (empty.CumulativeStart, empty.CumulativeEnd, empty.Probability));
            Assert.AreEqual((0, 0, -1, int.MaxValue), ((int)empty.Voxel, (int)empty.MultiBlock, empty.TemplateSet, empty.MinHeightAboveWater), "nothing to grow, and no ground is high enough");
            Assert.AreEqual((.375f, .625f), (_cfg.FloraRules[2].CumulativeStart, _cfg.FloraRules[2].CumulativeEnd), "the rule after it");
        }

        [Test]
        public void Rule_WithoutASpecies_IsSkipped(){
            LogAssert.Expect(LogType.Warning, new Regex("Meadow: flora rule 0 needs a SpeciesVoxel or a TemplateSet"));
            Build(new FloraRule{ Probability = .25f });
            Assert.AreEqual(0, _cfg.FloraRules.Length);
        }
    }
}
