using System.Collections.Generic;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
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
    ///     <c>locate cave</c> and the seabed search on the shipped world, seed 1337 (§13.6). The rock skin keeps carved air
    ///     away from the sea (§10.17), so the only carved tops on the seabed are the sea caves' entrances.
    /// </summary>
    [Category(TestAreas.Caves)]
    public class CaveLocatorTests{
        private CompiledNoiseGraph _graph;
        private WorldGenConfig _config;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            _graph = compile.Graph;
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            FixtureVoxelIds ids = new();
            _config = settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            _config.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _config, _graph);
        }

        [OneTimeTearDown]
        public void TearDown(){
            _config.Dispose();
            _graph?.Dispose();
        }

        /// <summary>The top terrain voxel of the found column is carved, on land or on the seabed as asked.</summary>
        private void AssertMouth(LocatedColumn place, bool seabed){
            int2 chunk = (int2)math.floor((float2)place.At / DensityLayout.ChunkSize) * DensityLayout.ChunkSize;
            using DensityProbeResult probe = DensityProbe.Run(_graph, _config, chunk, DensityChunk.PassTerrain);
            int2 l = place.At - chunk;
            int c = l.x * DensityLayout.ChunkSize + l.y;
            Assert.AreEqual(probe.Heightmap[c], place.Top, $"top at {place.At}");
            Assert.GreaterOrEqual(probe.Solid[c * DensityLayout.Height + place.Top], 2, $"carved top at {place.At}");
            if (seabed) Assert.Less(place.Top, _config.WaterLevel, $"seabed at {place.At}");
            else Assert.GreaterOrEqual(place.Top, _config.WaterLevel, $"land at {place.At}");
        }

        [TestCase(56, 244, false)]
        [TestCase(-678, -268, true)]
        public void Find_ReturnsACarvedTopNearAKnownMouth(int x, int z, bool seabed){
            List<LocatedColumn> places = new();
            Assert.IsTrue(CaveLocator.Find(_graph, _config, new int2(x, z), seabed, 1, places));
            Assert.AreEqual(1, places.Count);
            Assert.Less(math.distance(places[0].At, new int2(x, z)), 64f, "the cave report lists a large mouth here");
            AssertMouth(places[0], seabed);
        }

        /// <summary>The ring search stops early; a full search to just inside the found distance finds nothing.</summary>
        [TestCase(600, 600, false)]
        [TestCase(-600, -200, true)]
        public void Find_NoMouthLiesNearerThanTheOneFound(int x, int z, bool seabed){
            int2 from = new(x, z);
            List<LocatedColumn> places = new();
            Assert.IsTrue(CaveLocator.Find(_graph, _config, from, seabed, 1, places));
            AssertMouth(places[0], seabed);
            float d = math.distance(places[0].At, from);
            List<LocatedColumn> nearer = new();
            Assert.IsFalse(CaveLocator.Find(_graph, _config, from, seabed, 1, nearer, (int)math.ceil(d) - 1),
                nearer.Count > 0 ? $"{nearer[0].At} is nearer than {places[0].At}" : "");
        }

        [Test]
        public void Find_SeveralAreNearestFirstAndApart(){
            List<LocatedColumn> places = new();
            int2 from = new(0, 400);
            Assert.IsTrue(CaveLocator.Find(_graph, _config, from, false, 3, places));
            Assert.AreEqual(3, places.Count);
            for (int i = 0; i < places.Count; i++){
                AssertMouth(places[i], false);
                if (i > 0) Assert.LessOrEqual(math.distance(places[i - 1].At, from), math.distance(places[i].At, from));
                for (int j = 0; j < i; j++) Assert.GreaterOrEqual(math.distance(places[i].At, places[j].At), BiomeLocator.PlaceSeparation);
            }
        }

        [Test]
        public void Find_NothingWithoutCaves(){
            WorldGenConfig off = _config;
            off.Caves.Enabled = false;
            List<LocatedColumn> places = new();
            Assert.IsFalse(CaveLocator.Find(_graph, off, new int2(56, 244), false, 1, places));
            Assert.AreEqual(0, places.Count);
        }
    }
}
