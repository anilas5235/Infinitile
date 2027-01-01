using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.Performance;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.EditMode{
    /// <summary>The dry place a new world starts at, on the shipped world with several seeds (<see cref="StartPlace" />).</summary>
    [Category(TestAreas.Saves)]
    public class StartPlaceTests{
        private PerfWorld _world;

        [OneTimeSetUp]
        public void Load(){
            _world = PerfWorld.Load();
        }

        [OneTimeTearDown]
        public void Release(){
            _world?.Dispose();
        }

        private T With<T>(int seed, Func<StartPlace.Source, T> use){
            GeneratorConfig config = new(){ Voxels = _world.Registry.VoxelMap, WorldGen = _world.Settings.ToConfig(seed, _world.Registry) };
            try{
                ChunkScheduler.BindGraph(ref config.WorldGen, _world.Settings, _world.Graph, _world.Registry);
                return use(new StartPlace.Source(_world.Graph, _world.Terrain, config, _world.Registry, GraphEvaluator.HasGeneratedCode(_world.Graph)));
            }
            finally{
                config.Dispose();
            }
        }

        [Test]
        public void ANewWorldStartsOnDryLevelGround([Values(1, 1337, -5, int.MaxValue)] int seed){
            StartPlace.Found found = With(seed, source => {
                StartPlace.Found first = StartPlace.Find(source), again = StartPlace.Find(source);
                Assert.IsTrue(first.Good, "no start place");
                Assert.AreEqual(first.Feet, again.Feet, "the same seed, the same place");
                CheckGround(source, first.Feet);
                return first;
            });
            Assert.Less(found.Chunks, 60, "chunks generated for one start");
        }

        /// <summary>A ring of blocks at eye height with one gap: the first look goes through it.</summary>
        [Test]
        public void TheFirstLookGoesTheOpenWay([Values(0f, 90f, 225f)] float yaw){
            ChunkVoxelData chunk = new(64);
            try{
                chunk.AddVoxels(0, ChunkWidth * ChunkHeight * ChunkDepth);
                int3 feet = new(16, 100, 16);
                for (int x = -4; x <= 4; x++)
                for (int z = -4; z <= 4; z++){
                    float turn = math.degrees(math.atan2(x, z)), away = math.abs((turn - yaw + 540f) % 360f - 180f);
                    if (math.max(math.abs(x), math.abs(z)) < 3 || away < 35f) continue;
                    for (int y = 0; y < 6; y++) chunk.SetVoxel(feet + new int3(x, y, z), 1);
                }

                Assert.AreEqual(yaw, StartPlace.OpenView(chunk, feet));
            }
            finally{
                chunk.Dispose();
            }
        }

        // ── One chunk by hand: level grass on dirt at height 140, the spot expected in the middle ──

        private const int Level = 140;
        private static readonly int2 Centre = new(ChunkWidth / 2, ChunkDepth / 2);

        private ushort Id(string name){
            return _world.Registry.GetIdOrThrow("std:" + name);
        }

        /// <summary>Searches a flat chunk in which <paramref name="change" /> has built something; null when it has no spot.</summary>
        private int3? Spot(Action<Action<int3, string>> change, int expected = Level){
            ChunkVoxelData chunk = new(4096);
            try{
                ushort dirt = Id("Dirt"), grass = Id("Grass");
                for (int column = 0; column < ChunkWidth * ChunkDepth; column++){
                    chunk.AddVoxels(dirt, Level);
                    chunk.AddVoxels(grass, 1);
                    chunk.AddVoxels(0, ChunkHeight - Level - 1);
                }

                ChunkVoxelData data = chunk;
                change((cell, name) => data.SetVoxel(cell, name == null ? (ushort)0 : Id(name)));
                chunk = data;
                return StartPlace.TrySpot(chunk, _world.Registry, Id("Ice"), _world.Config.WorldGen.WaterLevel, expected, out int3 feet) ? feet : null;
            }
            finally{
                chunk.Dispose();
            }
        }

        private static int Away(int3 feet, int2 from){
            return math.cmax(math.abs(feet.xz - from));
        }

        [Test]
        public void OnLevelGroundTheSpotIsTheMiddle(){
            int3? spot = Spot(_ => { });
            Assert.IsNotNull(spot);
            Assert.AreEqual(Level + 1, spot.Value.y);
            Assert.LessOrEqual(Away(spot.Value, Centre), 1);
        }

        /// <summary>A shaft, open or under something one could take for a floor, a pond and a cliff: the spot keeps its distance.</summary>
        [TestCase(null)]
        [TestCase("Leaves")]
        [TestCase("Stone")]
        public void TheSpotKeepsAwayFromAHole_AlsoUnderARoof(string roof){
            int3? spot = Spot(set => {
                for (int y = Level - 9; y <= Level; y++) set(new int3(Centre.x, y, Centre.y), null);
                if (roof != null)
                    for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++) set(new int3(Centre.x + x, Level + 3, Centre.y + z), roof);
            });
            Assert.IsNotNull(spot);
            Assert.Greater(Away(spot.Value, Centre), StartPlace.Safe);
        }

        [Test]
        public void TheSpotKeepsAwayFromWater(){
            int3? spot = Spot(set => set(new int3(Centre.x, Level, Centre.y), "Water"));
            Assert.IsNotNull(spot);
            Assert.Greater(Away(spot.Value, Centre), StartPlace.Safe);
        }

        /// <summary>Under a tree nobody starts, but its crown beside the spot does no harm: there is ground below.</summary>
        [Test]
        public void ATreeBesideTheSpotIsNoHole(){
            int3? spot = Spot(set => {
                for (int x = -2; x <= 2; x++)
                for (int z = -2; z <= 2; z++) set(new int3(Centre.x + x, Level + 3, Centre.y + z), "Leaves");
            });
            Assert.IsNotNull(spot);
            Assert.That(Away(spot.Value, Centre), Is.InRange(3 + StartPlace.Open - 1, StartPlace.Safe));
        }

        [Test]
        public void ADropOfThreeIsWalked_OneOfFourIsACliff([Values(StartPlace.Drop, StartPlace.Drop + 1)] int drop){
            int3? spot = Spot(set => {
                // everything but a strip round the middle lies deeper
                for (int x = 0; x < ChunkWidth; x++)
                for (int z = 0; z < ChunkDepth; z++)
                    if (math.abs(z - Centre.y) > 4)
                        for (int y = Level - drop + 1; y <= Level; y++) set(new int3(x, y, z), null);
            });
            Assert.IsNotNull(spot, "the lower land is level too");
            Assert.AreEqual(drop <= StartPlace.Drop, spot.Value.y == Level + 1);
        }

        [Test]
        public void ChunksWithoutAPlace(){
            Assert.IsNull(Spot(_ => { }, Level + StartPlace.FromExpected + 1), "an island or a volcano the noise graph does not know");
            Assert.IsNull(Spot(set => {
                for (int x = 4; x < ChunkWidth; x += 8)
                for (int z = 4; z < ChunkDepth; z += 8) set(new int3(x, Level, z), "Water");
            }), "ponds everywhere");
        }

        /// <summary>The place in chunks generated the ordinary way, three by three, so also over the chunk's border.</summary>
        private void CheckGround(StartPlace.Source source, int3 feet){
            int2 chunk = new((int)math.floor(feet.x / (float)ChunkWidth), (int)math.floor(feet.z / (float)ChunkDepth));
            using NativeList<int2> jobs = new(9, Allocator.TempJob);
            for (int i = 0; i < 9; i++) jobs.Add(chunk + new int2(i % 3 - 1, i / 3 - 1));
            NativeParallelHashMap<int2, ChunkVoxelData> chunks = new(16, Allocator.TempJob);
            try{
                DensityChunkJob<ShippedNoiseGraphCode> job = new(){ Jobs = jobs, Results = chunks.AsParallelWriter(), Config = source.Config, Terrain = source.Terrain };
                Engine.Scripts.Jobs.Core.SlicedParallelFor.Schedule(job, 9, 9).Complete();
                ushort At(int3 cell){
                    int2 at = new((int)math.floor(cell.x / (float)ChunkWidth), (int)math.floor(cell.z / (float)ChunkDepth));
                    return chunks[at].GetVoxel(new int3(cell.x - at.x * ChunkWidth, cell.y, cell.z - at.y * ChunkDepth));
                }

                bool Solid(int3 cell) => _world.Registry.CollisionShapes.RangeOf(At(cell)).y > 0;
                Assert.IsTrue(Solid(feet - new int3(0, 1, 0)), "ground under the feet");
                for (int y = feet.y + 1; y < ChunkHeight; y++) Assert.AreEqual(0, At(new int3(feet.x, y, feet.z)), $"open sky at y {y}");
                for (int x = -StartPlace.Safe; x <= StartPlace.Safe; x++)
                for (int z = -StartPlace.Safe; z <= StartPlace.Safe; z++){
                    bool floor = false;
                    for (int y = feet.y + 1; y >= feet.y - 1 - StartPlace.Drop && !floor; y--){
                        int3 cell = new(feet.x + x, y, feet.z + z);
                        ushort id = At(cell);
                        Assert.AreEqual(0f, _world.Registry.CollisionShapes.LiquidOf(id), $"no liquid at {cell}");
                        floor = Solid(cell) && _world.Registry.TryGet(id, out Voxel voxel) && voxel.category is VoxelCategory.Terrain or VoxelCategory.Stone;
                    }

                    Assert.IsTrue(floor, $"a hole or a cliff at {feet.x + x}, {feet.z + z}");
                }
            }
            finally{
                foreach (var entry in chunks) entry.Value.Dispose();
                chunks.Dispose();
            }
        }
    }

    /// <summary>
    ///     The start places of many seeds in numbers: how many looks and chunks each took, how long, and how the biomes are
    ///     spread. Writes Logs/start-places.txt; START_SEEDS sets how many seeds at most (2,000), and it stops after a minute.
    /// </summary>
    [Category(TestTiers.Report)]
    [Explicit(TestTiers.ReportReason)]
    [Category(TestAreas.Saves)]
    public class StartPlaceReportTests{
        [Test]
        [Timeout(300000)]
        public void ManySeeds(){
            int count = int.TryParse(Environment.GetEnvironmentVariable("START_SEEDS"), out int asked) ? asked : 2000;
            using PerfWorld world = PerfWorld.Load();
            bool generated = GraphEvaluator.HasGeneratedCode(world.Graph);
            List<StartPlace.Found> found = new();
            List<double> times = new();
            Dictionary<string, int> biomes = new();
            StringBuilder text = new();
            StringBuilder rows = new("seed\tx\ty\tz\tbiome\tlooks\tchunks\tcandidate\tms\n");
            Stopwatch all = Stopwatch.StartNew();
            for (int i = 0; i < count && all.Elapsed.TotalSeconds < 60; i++){
                int seed = i == 0 ? 1337 : i < 12 ? i : i * 7919 - count; // the first twelve are the ones looked at in pictures
                GeneratorConfig config = world.Config; // a copy; of all of it only the seed belongs to the world
                config.WorldGen.Seed = (uint)seed;
                Stopwatch watch = Stopwatch.StartNew();
                StartPlace.Found f = StartPlace.Find(new StartPlace.Source(world.Graph, world.Terrain, config, world.Registry, generated));
                double ms = watch.Elapsed.TotalMilliseconds;
                found.Add(f);
                times.Add(ms);
                using BiomeColumns c = BiomeColumnSampler.Sample(world.Graph, config.WorldGen.Layout, config.WorldGen.Seed, new[]{ new float2(f.Feet.x, f.Feet.z) }, waterLevel: config.WorldGen.WaterLevel);
                string biome = f.Good ? world.BiomeNames[c.Biome[0]] : "none";
                biomes[biome] = biomes.GetValueOrDefault(biome) + 1;
                rows.AppendLine(FormattableString.Invariant($"{seed}\t{f.Feet.x}\t{f.Feet.y}\t{f.Feet.z}\t{biome}\t{f.Looks}\t{f.Chunks}\t{f.Candidate}\t{ms:F1}"));
            }

            count = found.Count;
            times.RemoveAt(0); // compiles
            text.AppendLine(FormattableString.Invariant($"{count} seeds, {found.Count(f => !f.Good)} without a place"));
            Line("looks", found.Select(f => (double)f.Looks));
            Line("chunks", found.Select(f => (double)f.Chunks));
            Line("candidate", found.Select(f => (double)f.Candidate));
            Line("ms", times);
            foreach (KeyValuePair<string, int> b in biomes.OrderByDescending(b => b.Value)) text.AppendLine(FormattableString.Invariant($"{100.0 * b.Value / count,6:F1} %  {b.Key}"));
            File.WriteAllText("Logs/start-places.txt", text.ToString() + "\n" + rows);
            TestContext.WriteLine(text.ToString());
            Assert.IsTrue(found.All(f => f.Good));

            void Line(string name, IEnumerable<double> values){
                double[] v = values.OrderBy(x => x).ToArray();
                text.AppendLine(FormattableString.Invariant($"{name}: median {v[v.Length / 2]:F1}, p95 {v[(int)(v.Length * 0.95)]:F1}, p99 {v[(int)(v.Length * 0.99)]:F1}, most {v[^1]:F1}"));
            }
        }
    }
}
