using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>The canyon carver: the pure path, and the carving on the shipped world with canyons forced on.</summary>
    public class CanyonTests{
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
        }

        [OneTimeTearDown]
        public void TearDown(){
            _config.Dispose();
            _graph?.Dispose();
        }

        /// <summary>The shipped config with canyons on (every chunk a start with <paramref name="chance" /> 1) and the aquifer off.</summary>
        private WorldGenConfig Forced(float chance = 1f, bool canyons = true){
            WorldGenConfig c = _config;
            c.Caves.Canyons = canyons;
            c.Caves.CanyonChance = chance;
            c.Caves.Aquifers = false;
            return c;
        }

        [Test]
        public void StartOf_IsAPureFunctionOfTheChunk(){
            CaveConfig caves = Forced().Caves;
            for (int i = -20; i < 20; i++){
                int2 chunk = new(i * 7, -i * 3);
                Assert.IsTrue(CanyonPath.StartOf(chunk, 1337u, caves, out CanyonPath.Start a));
                Assert.IsTrue(CanyonPath.StartOf(chunk, 1337u, caves, out CanyonPath.Start b));
                Assert.AreEqual(a.Id, b.Id);
                Assert.AreEqual(a.Column, b.Column);
                Assert.AreEqual(a.Direction, b.Direction);
                Assert.AreEqual(a.Length, b.Length);
                Assert.IsTrue(math.all(a.Column >= chunk * 32) && math.all(a.Column < chunk * 32 + 32), $"start {a.Column} lies in chunk {chunk}");
                Assert.That(a.Length, Is.InRange(caves.CanyonLength.x, caves.CanyonLength.y));
            }
        }

        [Test]
        public void StartOf_HitsAboutTheChance(){
            CaveConfig caves = _config.Caves;
            caves.CanyonChance = .04f;
            int hits = 0;
            const int side = 100;
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
                if (CanyonPath.StartOf(new int2(x, z), 1337u, caves, out _))
                    hits++;
            // 400 expected; ±5 standard deviations (about 20).
            Assert.That(hits, Is.InRange(300, 500));
        }

        [Test]
        public void Turn_KeepsAUnitDirectionWithinThePitch(){
            CaveConfig caves = Forced().Caves;
            Assert.IsTrue(CanyonPath.StartOf(new int2(3, 4), 1337u, caves, out CanyonPath.Start s));
            float3 d = s.Direction;
            for (int step = 0; step < 200; step++){
                d = CanyonPath.Turn(d, s.Id, step, 1337u, caves);
                Assert.AreEqual(1f, math.length(d), 1e-4f);
                Assert.LessOrEqual(math.abs(d.y), caves.CanyonMaxPitch + 1e-4f);
            }
        }

        [Test]
        public void Radius_BulgesToTheWidthInTheMiddle(){
            Assert.AreEqual(1f, CanyonPath.Radius(6f, 0, 100), 1e-4f, "the ends are at least 1");
            Assert.AreEqual(6f, CanyonPath.Radius(6f, 50, 101), 1e-3f, "the middle is the width");
            for (int step = 0; step < 100; step++) Assert.LessOrEqual(CanyonPath.Radius(6f, step, 100), 6f);
        }

        /// <summary>Two probes that overlap by half a chunk carve the overlap alike: the path does not depend on the chunk.</summary>
        [Test]
        public void Carving_IsTheSameFromOverlappingChunks([Values(0, 1)] int axis){
            WorldGenConfig on = Forced();
            int2 origin = new(160, 96), shift = axis == 0 ? new int2(16, 0) : new int2(0, 16);
            using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
            using DensityProbeResult b = DensityProbe.Run(_graph, on, origin + shift, DensityChunk.PassTerrain);
            long canyon = 0;
            const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
            for (int x = 0; x < n - shift.x; x++)
            for (int z = 0; z < n - shift.y; z++)
            for (int y = 0; y < h; y++){
                byte sa = a.Solid[((x + shift.x) * n + z + shift.y) * h + y], sb = b.Solid[(x * n + z) * h + y];
                if (sa != sb) Assert.Fail($"voxel ({origin.x + shift.x + x}, {y}, {origin.y + shift.y + z}): {sa} from one chunk, {sb} from the other");
            }

            Assert.Greater(a.Counters.Caves.CanyonVoxels, 0, "a forced canyon carves the chunk");
            canyon += a.Counters.Caves.CanyonVoxels;
            TestContext.WriteLine($"canyon voxels in the first chunk: {canyon}");
        }

        /// <summary>Off, the pass changes nothing: the chunk equals the one without the canyon rows.</summary>
        [Test]
        public void Carving_OffChangesNothing(){
            int2 origin = new(160, 96);
            using DensityProbeResult a = DensityProbe.Run(_graph, Forced(1f, false), origin, DensityChunk.PassTerrain);
            using DensityProbeResult b = DensityProbe.Run(_graph, Forced(0f), origin, DensityChunk.PassTerrain);
            for (int i = 0; i < a.Solid.Length; i++)
                if (a.Solid[i] != b.Solid[i])
                    Assert.Fail($"voxel {i}: {a.Solid[i]} off, {b.Solid[i]} with no starts");
            Assert.AreEqual(0, b.Counters.Caves.CanyonVoxels);
        }

        /// <summary>Under a column whose top lies below the water level, canyons leave the roof: no voxel they carve lies within it.</summary>
        [Test]
        public void Carving_KeepsTheRoofUnderWater(){
            WorldGenConfig on = Forced(), off = Forced(1f, false);
            int roof = on.Caves.CanyonRoofUnderWater, water = on.WaterLevel;
            Assume.That(roof, Is.GreaterThan(0));
            long wet = 0;
            foreach (int2 origin in new[]{ new int2(192, -736), new int2(352, -640) }){
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                using DensityProbeResult b = DensityProbe.Run(_graph, off, origin, DensityChunk.PassTerrain);
                const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
                for (int c = 0; c < n * n; c++){
                    int top = a.Heightmap[c];
                    if (top < 0 || top >= water) continue;
                    wet++;
                    for (int y = math.max(0, top - roof + 1); y <= top; y++)
                        if (a.Solid[c * h + y] != b.Solid[c * h + y])
                            Assert.Fail($"column {c} of chunk {origin}: a canyon carved y {y} under the top {top} below the water");
                }
            }

            Assert.Greater(wet, 0, "the chunks hold sea columns");
        }
    }
}
