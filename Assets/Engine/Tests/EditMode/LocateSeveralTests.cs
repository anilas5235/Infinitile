using System.Collections.Generic;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     <c>locate &lt;target&gt; &lt;count&gt;</c> on the shipped graph and settings: several places come nearest first,
    ///     at least <see cref="BiomeLocator.PlaceSeparation" /> apart (less the lattice refinement), the first is the one
    ///     the single search finds, and the peaks come highest first.
    /// </summary>
    [Category(TestAreas.Terrain)]
    public class LocateSeveralTests{
        /// <summary>How far the lattice refinement may move a place from its 16-block grid point (a step each way).</summary>
        private const float Refine = BiomeLocator.Step * 1.5f;

        private CompiledNoiseGraph _graph;
        private BiomeLayout _layout;
        private WorldGenConfig _worldGen;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _layout = BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath));
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            FixtureVoxelIds ids = new();
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        [TestCase("Plains")]
        [TestCase("Desert")]
        public void FindBiome_Several_NearestFirstAndApart(string biome){
            int id = _layout.Biomes.FindIndex(b => b.Name == biome);
            Assert.GreaterOrEqual(id, 0, biome);
            int2 from = new(517, -263);
            Assert.IsTrue(BiomeLocator.FindBiome(_graph, _worldGen.Layout, _worldGen.Seed, from, (byte)id, out int2 single, out int singleTop, out _));

            List<LocatedColumn> places = new();
            Assert.IsTrue(BiomeLocator.FindBiome(_graph, _worldGen.Layout, _worldGen.Seed, from, (byte)id, out int2 first, out _, out _,
                count: 4, places: places));
            Assert.AreEqual(4, places.Count, $"{biome}: four places");
            Assert.AreEqual(first, places[0].At);
            Assert.LessOrEqual(math.abs(math.distance(first, from) - math.distance(single, from)), Refine,
                $"{biome}: the first place is the nearest one ({first} vs {single})");

            for (int i = 0; i < places.Count; i++){
                Assert.GreaterOrEqual(places[i].Top, 0, $"{biome} place {i} has a top");
                if (i > 0)
                    Assert.GreaterOrEqual(math.distance(places[i].At, from) + 2 * Refine, math.distance(places[i - 1].At, from),
                        $"{biome}: nearest first ({places[i - 1].At}, {places[i].At})");
                for (int j = 0; j < i; j++)
                    Assert.GreaterOrEqual(math.distance(places[i].At, places[j].At), BiomeLocator.PlaceSeparation - 2 * Refine,
                        $"{biome}: places {j} and {i} apart");
            }

            TestContext.WriteLine($"{biome} from {from}: single {single} top {singleTop}; several {string.Join(", ", places.ConvertAll(p => p.At.ToString()))}");
        }

        [Test]
        public void FindPeaks_HighestFirstAndApart(){
            int2 from = new(517, -263);
            Assert.IsTrue(BiomeLocator.FindPeak(_graph, _worldGen.Layout, _worldGen.Seed, from, out int2 peak, out int peakTop));
            List<LocatedColumn> peaks = new();
            Assert.IsTrue(BiomeLocator.FindPeaks(_graph, _worldGen.Layout, _worldGen.Seed, from, 3, peaks));
            Assert.AreEqual(3, peaks.Count);
            TestContext.WriteLine($"single peak {peak} top {peakTop}; several {string.Join(", ", peaks.ConvertAll(p => $"{p.At} top {p.Top}"))}");
            // the single search refines the 24 highest grid points, this one the highest that lie apart: close, not equal
            Assert.LessOrEqual(math.abs(peaks[0].Top - peakTop), 24, $"the highest is about the single peak's height ({peak} vs {peaks[0].At})");
            for (int i = 1; i < peaks.Count; i++){
                Assert.LessOrEqual(peaks[i].Top, peaks[i - 1].Top, "highest first");
                for (int j = 0; j < i; j++)
                    Assert.GreaterOrEqual(math.distance(peaks[i].At, peaks[j].At), BiomeLocator.PlaceSeparation, "apart");
            }
        }
    }
}
