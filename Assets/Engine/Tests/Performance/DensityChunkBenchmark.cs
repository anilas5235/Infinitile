using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Light;
using Engine.Scripts.VoxelConfig.Data.Internal;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.PerformanceTesting;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Voxel = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;
using VoxelLightLimits = Engine.Scripts.VoxelConfig.Data.Voxel.VoxelLightLimits;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.Performance{
    /// <summary>
    ///     The game's density generator on the six chunk classes of the benchmark fixture (DEC-147, §17.5), ms per chunk on a
    ///     single worker: the whole chunk job, and downstream (§13.5) the light and the point build of
    ///     its chunks. These are the everyday rows. The rows that switch a part off, time single passes or single places are
    ///     explicit (<see cref="PerfTiers.Detail" />); every biome and feature has its row in <see cref="FullPerfSuite" />.
    /// </summary>
    [TestFixture]
    internal partial class DensityChunkBenchmark{
        private const int WarmupCount = 3;
        private const int MeasurementCount = 20;

        private CompiledNoiseGraph _shipped;
        private GeneratorConfig _config;

        /// <summary>The shipped biomes with real voxel ids and the shipped surface rules, for the rows of the game's job.</summary>
        private GeneratorConfig _rules;

        /// <summary>
        ///     The game's config: the shipped settings with every voxel's real id (<see cref="FixtureVoxelIds" />),
        ///     the shipped surface rules and the shipped caves, lava, ores, deposits, veins and geodes.
        /// </summary>
        private GeneratorConfig _game;

        private FixtureVoxelIds _gameIds;

        /// <summary>The shipped voxel registry of the point-build rows, loaded once on first use.</summary>
        private VoxelRegistry _registry;

        private static readonly DensityChunkClass[] Classes = DensityFixture.Classes;

        [OneTimeSetUp]
        public void OneTimeSetUp(){
            GraphCompileResult shipped = ShippedNoiseGraph.Compile();
            if (!shipped.Succeeded) Assert.Fail("The shipped graph does not compile:\n" + string.Join("\n", shipped.Messages));
            _shipped = shipped.Graph;
            _config = BenchmarkFixtures.CreateGeneratorConfig(Allocator.Persistent);
            _config.WorldGen.Seed = DensityFixture.Seed;
            _config.WorldGen.DensityStoneVoxel = BenchmarkFixtures.Stone;
            DensityFixture.UseShippedBiomes(ref _config.WorldGen);
            _rules = BenchmarkFixtures.CreateGeneratorConfig(Allocator.Persistent);
            _rules.WorldGen.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _rules.WorldGen, _shipped);
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>("Assets/EngineSettings/WorldGenSettings.asset");
            Assert.IsNotNull(settings, "the shipped WorldGenSettings");
            _gameIds = new FixtureVoxelIds();
            _game = new GeneratorConfig{
                Voxels = new NativeHashMap<FixedString32Bytes, Voxel.VoxelDef>(1, Allocator.Persistent),
                WorldGen = settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, _gameIds.Id, Allocator.Persistent, inLiquidOf: _gameIds.InLiquidOf)
            };
            _game.WorldGen.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _game.WorldGen, _shipped);
            Assert.IsTrue(_game.WorldGen.Caves.Enabled, "the shipped settings carve caves");
        }

        [OneTimeTearDown]
        public void OneTimeTearDown(){
            _shipped?.Dispose();
            BenchmarkFixtures.DisposeGeneratorConfig(ref _config);
            BenchmarkFixtures.DisposeGeneratorConfig(ref _rules);
            if (_game.Voxels.IsCreated) _game.Voxels.Dispose();
            _game.WorldGen.Dispose();
            _registry?.Dispose();
            _registry = null;
        }

        private static void AssertFits<TPrograms>(CompiledNoiseGraph graph) where TPrograms : struct, IGraphPrograms{
            Assert.IsTrue(GraphEvaluator.Fits<TPrograms>(graph), $"{typeof(TPrograms).Name} is out of date; see NoiseGraphBenchmark.GeneratedCode_IsUpToDate.");
        }

        #region Generation

        // The class names are the fixture graph's: the shipped climate may put a chunk in another class.

        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunk_Shipped_P1_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            MeasureProbe<ShippedNoiseGraphCode>(_shipped, c, DensityChunk.PassP1, $"Shipped graph P1 {c} ms/chunk");
        }

        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunk_Shipped_Biomes_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            MeasureProbe<ShippedNoiseGraphCode>(_shipped, c, DensityChunk.PassBiomes, $"Shipped graph P1+P4+P2 biomes {c} ms/chunk");
        }

        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunk_Shipped_Blend_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            MeasureProbe<ShippedNoiseGraphCode>(_shipped, c, DensityChunk.PassBlend, $"Shipped graph P1+P4+P2+P3 blend {c} ms/chunk");
        }

        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Shipped_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            MeasureJob<ShippedNoiseGraphCode>(_shipped, c, $"DensityChunkJob.Run shipped graph {c} ms/chunk", _rules);
        }

        /// <summary>
        ///     What the end of the chunk job pays for the joined sides (AD-400), over chunks of the game's config and with the
        ///     game's table of what each voxel means for the view.
        /// </summary>
        [Test]
        [Performance]
        public void PartitionLinks_Game_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            AssertFits<ShippedNoiseGraphCode>(_shipped);
            DensityTerrainGraph.TryCreate(_shipped, out DensityTerrainGraph terrain, out _);
            IReadOnlyList<int2> chunks = DensityFixture.Chunks(c);
            NativeList<int2> jobs = new(8, Allocator.Persistent);
            NativeParallelHashMap<int2, ChunkVoxelData> results = new(math.max(8, chunks.Count), Allocator.Persistent);
            VoxelViewTable table = GameViewTable();
            NativeReference<int> closed = new(Allocator.Persistent);
            try{
                foreach (int2 chunk in chunks) jobs.Add(chunk);
                new DensityChunkJob<ShippedNoiseGraphCode>{ Jobs = jobs, Results = results.AsParallelWriter(), Config = _game, Terrain = terrain }.Run(jobs.Length);
                SampleGroup group = new($"PartitionLinks.OfChunk game config {c} ms/chunk", SampleUnit.Millisecond);
                for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                    Stopwatch watch = Stopwatch.StartNew();
                    foreach (int2 chunk in chunks) new LinksJob{ Data = results[chunk], Table = table, Closed = closed }.Run();
                    watch.Stop();
                    if (i >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds / chunks.Count);
                }

                Assert.Greater(closed.Value, 0, "partitions with a side that is not joined");
            }
            finally{
                DisposeChunks(results);
                results.Dispose();
                jobs.Dispose();
                table.Dispose();
                closed.Dispose();
            }
        }

        /// <summary>
        ///     What the main thread pays per chunk when the partitions of a chunk are drawn again: one of them after a single
        ///     edit, all of them after a big fill, both in one walk over the chunk's runs.
        /// </summary>
        [Test]
        [Performance]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        public void PartitionLinks_Game_Redrawn_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            AssertFits<ShippedNoiseGraphCode>(_shipped);
            DensityTerrainGraph.TryCreate(_shipped, out DensityTerrainGraph terrain, out _);
            IReadOnlyList<int2> chunks = DensityFixture.Chunks(c);
            NativeList<int2> jobs = new(8, Allocator.Persistent);
            NativeParallelHashMap<int2, ChunkVoxelData> results = new(math.max(8, chunks.Count), Allocator.Persistent);
            VoxelViewTable table = GameViewTable();
            UnsafeList<ulong> links = new(PartitionsPerChunk, Allocator.Persistent);
            links.Resize(PartitionsPerChunk);
            try{
                foreach (int2 chunk in chunks) jobs.Add(chunk);
                new DensityChunkJob<ShippedNoiseGraphCode>{ Jobs = jobs, Results = results.AsParallelWriter(), Config = _game, Terrain = terrain }.Run(jobs.Length);
                SampleGroup one = new($"PartitionLinks.OfPartitions one of a chunk {c} ms/chunk", SampleUnit.Millisecond);
                SampleGroup all = new($"PartitionLinks.OfPartitions all of a chunk {c} ms/chunk", SampleUnit.Millisecond);
                for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                    Time(one, 1u << 3, i);
                    Time(all, uint.MaxValue >> (32 - PartitionsPerChunk), i);
                }
            }
            finally{
                DisposeChunks(results);
                results.Dispose();
                jobs.Dispose();
                table.Dispose();
                links.Dispose();
            }

            return;

            void Time(SampleGroup group, uint wanted, int round){
                Stopwatch watch = Stopwatch.StartNew();
                foreach (int2 chunk in chunks) PartitionLinks.OfPartitions(results[chunk].Data, table, wanted, ref links);
                watch.Stop();
                if (round >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds / chunks.Count);
            }
        }

        /// <summary>The game's table (<see cref="VoxelRegistry.ViewTable" />) for the ids of <see cref="_gameIds" />.</summary>
        private VoxelViewTable GameViewTable(){
            _registry ??= PointBuildBenchmark.LoadShipped();
            ushort[] ids = RegistryIds(_registry, out _);
            VoxelViewTable table = new(ids.Length, Allocator.Persistent);
            int blocking = 0, reaching = 0;
            for (int id = 1; id < ids.Length; id++){
                string name = _gameIds.Name(id);
                int variant = name.IndexOfAny(new[]{ '~', '@' });
                ushort of = ids[id];
                // The name of a variant can be longer than the registry's names
                if (of == 0 && variant >= 0 && _gameIds.ByName(name[..variant]) is var plain and > 0)
                    of = name[variant] == '~' ? _registry.InLiquidOf(ids[plain]) : ids[plain];
                byte flags = _registry.ViewTable[of];
                table.Set((ushort)id, flags);
                if ((flags & VoxelViewTable.Blocks) != 0) blocking++;
                else if (flags != 0) reaching++;
            }

            Assert.AreEqual(0, table[_game.WorldGen.WaterVoxel] & VoxelViewTable.Blocks, "water");
            Assert.AreNotEqual(0, table[_game.WorldGen.WaterVoxel], "water reaches out");
            Assert.Greater(blocking, 50, "voxels that block the view");
            Assert.Greater(reaching, 20, "voxels that reach out");
            return table;
        }

        /// <summary>
        ///     The game's chunk job without and with the joined sides (AD-400), in turns within one run (without, with, with,
        ///     without), so a drift of the machine hits both alike.
        /// </summary>
        [Test]
        [Performance]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        public void DensityChunkJob_Run_Game_Links_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            AssertFits<ShippedNoiseGraphCode>(_shipped);
            DensityTerrainGraph.TryCreate(_shipped, out DensityTerrainGraph terrain, out _);
            IReadOnlyList<int2> chunks = DensityFixture.Chunks(c);
            NativeList<int2> jobs = new(8, Allocator.Persistent);
            NativeParallelHashMap<int2, ChunkVoxelData> results = new(math.max(8, chunks.Count), Allocator.Persistent);
            VoxelViewTable table = GameViewTable();
            try{
                foreach (int2 chunk in chunks) jobs.Add(chunk);
                GeneratorConfig without = _game, with = _game;
                with.View = table;
                SampleGroup groupWithout = new($"DensityChunkJob.Run game config, links off {c} ms/chunk", SampleUnit.Millisecond);
                SampleGroup groupWith = new($"DensityChunkJob.Run game config, links on {c} ms/chunk", SampleUnit.Millisecond);
                for (int i = 0; i < 2 * (WarmupCount + MeasurementCount); i++){
                    bool links = i % 4 is 1 or 2;
                    DensityChunkJob<ShippedNoiseGraphCode> job = new(){
                        Jobs = jobs, Results = results.AsParallelWriter(), Config = links ? with : without, Terrain = terrain
                    };
                    Stopwatch watch = Stopwatch.StartNew();
                    job.Run(jobs.Length);
                    watch.Stop();
                    foreach (KeyValue<int2, ChunkVoxelData> kv in results) Assert.AreEqual(links, kv.Value.Links.IsCreated);
                    DisposeChunks(results);
                    if (i >= 2 * WarmupCount) Measure.Custom(links ? groupWith : groupWithout, watch.Elapsed.TotalMilliseconds / jobs.Length);
                }
            }
            finally{
                DisposeChunks(results);
                results.Dispose();
                jobs.Dispose();
                table.Dispose();
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct LinksJob : IJob{
            public ChunkVoxelData Data;
            public VoxelViewTable Table;
            public NativeReference<int> Closed;

            public void Execute(){
                Data.CreateLinks(Table);
                for (int y = 0; y < Data.Links.Length; y++)
                    if ((Data.Links[y] & PartitionLinks.Open) != PartitionLinks.Open)
                        Closed.Value++;
                Data.Links.Dispose();
            }
        }

        /// <summary>The shipped job without surface rules (the placeholder fill): the rule cost is the difference to the row above.</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Shipped_NoRules_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            MeasureJob<ShippedNoiseGraphCode>(_shipped, c, $"DensityChunkJob.Run shipped graph without rules {c} ms/chunk");
        }

        /// <summary>P1 … P3 and the surface rules: the rule pass is the difference to the blend row.</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunk_Shipped_Rules_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            MeasureProbe<ShippedNoiseGraphCode>(_shipped, c, DensityChunk.PassFill, $"Shipped graph P1+P4+P2+P3 blend + surface rules {c} ms/chunk", _rules);
        }

        /// <summary>The parts of the game's job that <see cref="DensityChunkJob_Run_Game_CaveParts_MsPerChunk" /> measures.</summary>
        public enum GameCaves{
            /// <summary>Caves off: no cave pass, no aquifers, no P6.</summary>
            None,

            /// <summary>The cave pass and the aquifers, no P6 (obsidian, deep slate, large veins, geodes, ores).</summary>
            WithoutOres,

            /// <summary>Everything, as in the game.</summary>
            All
        }

        /// <summary>
        ///     The game's chunk job on the shipped graph with the shipped caves: caves cost WithoutOres − None, P6
        ///     (ores, deposits, deep slate, veins, geodes, obsidian) costs All − WithoutOres.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_CaveParts_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c, [Values] GameCaves part){
            GeneratorConfig config = _game; // a copy of the struct: the native containers stay shared and owned by _game
            // An empty ore list, not default: the job safety check refuses an unassigned container.
            using NativeArray<Engine.Scripts.WorldGen.Caves.OreRuleDef> noOres = new(0, Allocator.Persistent);
            CavesPart(ref config, part, noOres);
            MeasureJob<ShippedNoiseGraphCode>(_shipped, c, $"DensityChunkJob.Run game config, caves {part} {c} ms/chunk", config);
        }

        /// <summary>The game's chunk job: the six-class mean of the generator budget (DEC-235).</summary>
        [Test]
        [Performance]
        public void DensityChunkJob_Run_Game_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            MeasureJob<ShippedNoiseGraphCode>(_shipped, c, $"DensityChunkJob.Run game config, caves {GameCaves.All} {c} ms/chunk", _game);
        }

        /// <summary>
        ///     The game's job with the caves and without P6, with and without the aquifers and the seal: the aquifers cost
        ///     the difference of the two rows of a class.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_Aquifers_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c, [Values] bool aquifers){
            GeneratorConfig config = _game; // a copy of the struct: the native containers stay shared and owned by _game
            using NativeArray<Engine.Scripts.WorldGen.Caves.OreRuleDef> noOres = new(0, Allocator.Persistent);
            config.WorldGen.Caves.Aquifers = aquifers;
            config.WorldGen.Caves.Ores = noOres;
            config.WorldGen.Caves.LargeVeins = false;
            config.WorldGen.Caves.Geodes = false;
            config.WorldGen.Caves.ObsidianVoxel = 0;
            config.WorldGen.Caves.DeepSlateVoxel = 0;
            MeasureJob<ShippedNoiseGraphCode>(_shipped, c, $"DensityChunkJob.Run game config without P6, aquifers {(aquifers ? "on" : "off")} {c} ms/chunk", config);
        }

        /// <summary>
        ///     The game's job on volcano chunks, beside the six-class mean (DEC-541: a volcano chunk may cost up to 1 ms more
        ///     than its neighbours), split like <see cref="DensityChunkJob_Run_Game_CaveParts_MsPerChunk" />.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_Volcano_MsPerChunk([Values] GameCaves part){
            using NativeArray<Engine.Scripts.WorldGen.Caves.OreRuleDef> noOres = new(0, Allocator.Persistent);
            GeneratorConfig game = _game;
            CavesPart(ref game, part, noOres);
            MeasureJob<ShippedNoiseGraphCode>(_shipped, VolcanoChunks, $"DensityChunkJob.Run game config, caves {part} Volcano ms/chunk", game);
        }

        /// <summary>
        ///     Eight volcano chunks on the fixture seed (<see cref="DensityFixture.VolcanoChunks" />): craters with their lava
        ///     and water lakes, flanks, a skirt past R, an extinct crater and a cinder cone, picked from the shipped feature list
        ///     at fixed shares of each cone. Both sides of a comparison pick their own, so each times its own cones.
        /// </summary>
        private int2[] VolcanoChunks => _volcanoChunks ??= DensityFixture.VolcanoChunks(_shipped, _game.WorldGen).Select(p => p.Chunk).ToArray();

        private int2[] _volcanoChunks;

        /// <summary>
        ///     The game's job on sea-island chunks (<see cref="DensityFixture.IslandChunks" />), beside the six-class mean
        ///     (DEC-541), split like <see cref="DensityChunkJob_Run_Game_CaveParts_MsPerChunk" />; compare with the Ocean class they replace.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_Island_MsPerChunk([Values] GameCaves part){
            using NativeArray<Engine.Scripts.WorldGen.Caves.OreRuleDef> noOres = new(0, Allocator.Persistent);
            GeneratorConfig game = _game;
            CavesPart(ref game, part, noOres);
            _islandChunks ??= DensityFixture.IslandChunks(_shipped, _game.WorldGen).Select(p => p.Chunk).ToArray();
            MeasureJob<ShippedNoiseGraphCode>(_shipped, _islandChunks, $"DensityChunkJob.Run game config, caves {part} Island ms/chunk", game);
        }

        /// <summary>
        ///     The game's job on the chunks of two vent fields (<see cref="DensityFixture.VentChunks" />), beside the six-class
        ///     mean (DEC-541); compare with the Ocean class they replace.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_Vent_MsPerChunk(){
            int2[] chunks = DensityFixture.VentChunks(_shipped, _game.WorldGen).Select(p => p.Chunk).Distinct().ToArray();
            MeasureJob<ShippedNoiseGraphCode>(_shipped, chunks, "DensityChunkJob.Run game config Vent ms/chunk", _game);
        }

        /// <summary>The feature list and P1 of the game's config with and without the vent row: what looking for vent fields costs every chunk.</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void FeatureList_Build_VentRow_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c, [Values(false, true)] bool vents){
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            GeneratorConfig config = _game; // a copy of the struct: the native containers stay shared and owned by _game
            config.WorldGen.Features = FeatureConfig.Create(settings.Features.Where(f => vents || f.Shape != FeatureShape.Vent).ToList(), settings.Biomes, Allocator.Persistent);
            try{
                string bind = FeatureList.Bind(config.WorldGen.Features, _shipped);
                Assert.IsNull(bind, bind);
                MeasureProbe<ShippedNoiseGraphCode>(_shipped, c, DensityChunk.PassP1, $"Game P1 with the feature list {(vents ? "with" : "without")} the vent row {c} ms/chunk", config);
            }
            finally{
                config.WorldGen.Features.Dispose();
            }
        }

        /// <summary>
        ///     The game's job on chunks rich in cave biomes, two each of mossy, karst, ice and volcanic (seed 1337), beside
        ///     the six-class mean (AD-123).
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        [Timeout(600000)]
        public void DensityChunkJob_Run_Game_CaveBiomes_MsPerChunk(){
            MeasureJob<ShippedNoiseGraphCode>(_shipped, CaveBiomeChunks, "DensityChunkJob.Run game config CaveBiomes ms/chunk", _game);
        }

        private static readonly int2[] CaveBiomeChunks ={ new(54, -108), new(-72, 36), new(90, -36), new(-18, 72), new(-54, 54), new(-36, 0), new(-36, -36), new(18, -90) };

        /// <summary>The rows of the cave decor (§10.19): glow-worms and plants in mossy caves, magma, glowing basalt and columns in volcanic ones.</summary>
        private static readonly string[] CaveDecorRows ={ "Mossy", "Volcanic" };

        /// <summary>
        ///     Eight chunks of a cave decor row: two by two round the row's two chunks of <see cref="CaveBiomeChunks" />. Eight
        ///     is all the light rows time (their job lists hold eight chunks).
        /// </summary>
        private static int2[] DecorChunks(string row){
            int first = row == "Mossy" ? 0 : 6;
            return new[]{ CaveBiomeChunks[first], CaveBiomeChunks[first + 1] }
                .SelectMany(c => new[]{ c, c + new int2(1, 0), c + new int2(0, 1), c + new int2(1, 1) }).ToArray();
        }

        /// <summary>The game's config with or without the cave decor.</summary>
        private GeneratorConfig DecorConfig(bool decor){
            GeneratorConfig game = _game;
            game.WorldGen.Caves.Decor.Enabled = decor;
            return game;
        }

        /// <summary>The light job on the chunks of a cave decor row with and without the decor: glow-worms light, columns shade (W2-PERF-03).</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void LightJob_Run_Game_CaveDecor_MsPerChunk([ValueSource(nameof(CaveDecorRows))] string row, [Values] bool decor){
            MeasureLight(DecorChunks(row), GameLightTable(), $"LightJob.Run game config, cave decor {(decor ? "on" : "off")} {row} ms/chunk", DecorConfig(decor));
        }

        /// <summary>The rows of the surface hints and the highlights (§10.19): the dolines' shafts, the trees with roots in a mossy cave, the halls, domes, lakes and ravines, the crystal caves, the river stretches, the geodes with their clusters, and the sea caves.</summary>
        private static readonly string[] SurfaceHintRows ={ "Doline", "RootedTree", "Highlight", "Crystal", "CaveRiver", "Geode", "SeaCave" };

        private static int2[] HintChunks(string row) => row switch{
            "Doline" => DensityFixture.Dolines, "Highlight" => DensityFixture.Highlights, "Crystal" => DensityFixture.Crystals, "CaveRiver" => DensityFixture.CaveRivers,
            "Geode" => DensityFixture.Geodes, "SeaCave" => DensityFixture.SeaCaves, _ => DensityFixture.RootedTrees
        };

        /// <summary>The game's job on the chunks of a surface hint row, beside the six-class mean (DEC-541).</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_SurfaceHints_MsPerChunk([ValueSource(nameof(SurfaceHintRows))] string row){
            MeasureJob<ShippedNoiseGraphCode>(_shipped, HintChunks(row), $"DensityChunkJob.Run game config {row} ms/chunk", _game);
        }

        /// <summary>The game's job on the six classes and on the sea caves' own chunks with and without all sea caves, in turn: the search in every chunk, and the caves where a chunk holds one.</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_SeaCaves_MsPerChunk([Values("Ocean", "Coast", "Lowland", "Massif", "TallMassif", "CoastalCliff", "SeaCave")] string row){
            GeneratorConfig off = _game; // a copy of the struct: the native containers stay shared and owned by _game
            off.WorldGen.Caves.SeaCaves = false;
            IReadOnlyList<int2> chunks = row == "SeaCave" ? DensityFixture.SeaCaves : DensityFixture.Chunks((DensityChunkClass)Enum.Parse(typeof(DensityChunkClass), row));
            MeasureInTurn(chunks, ($"DensityChunkJob.Run game config, sea caves off {row} ms/chunk", Job<ShippedNoiseGraphCode>(_shipped, off)),
                ($"DensityChunkJob.Run game config, sea caves on {row} ms/chunk", Job<ShippedNoiseGraphCode>(_shipped, _game)));
        }

        /// <summary>The light job on the chunks of a surface hint row: daylight falls down a doline's shaft (W2-PERF-03).</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void LightJob_Run_Game_SurfaceHints_MsPerChunk([ValueSource(nameof(SurfaceHintRows))] string row){
            MeasureLight(HintChunks(row), GameLightTable(), $"LightJob.Run game config {row} ms/chunk");
        }

        /// <summary>The GPU point build on the chunks of a surface hint row (W2-PERF-03).</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void PointBuild_Game_SurfaceHints_MsPerChunk([ValueSource(nameof(SurfaceHintRows))] string row){
            MeasurePointBuild(HintChunks(row), _game, row);
        }

        private int2[] _islandChunks;

        /// <summary>Switches the caves of <paramref name="config" /> as <see cref="DensityChunkJob_Run_Game_CaveParts_MsPerChunk" /> does.</summary>
        private static void CavesPart(ref GeneratorConfig config, GameCaves part, NativeArray<Engine.Scripts.WorldGen.Caves.OreRuleDef> noOres){
            switch (part){
                case GameCaves.None:
                    config.WorldGen.Caves.Enabled = false;
                    break;
                case GameCaves.WithoutOres:
                    config.WorldGen.Caves.Ores = noOres;
                    config.WorldGen.Caves.LargeVeins = false;
                    config.WorldGen.Caves.Geodes = false;
                    config.WorldGen.Caves.ObsidianVoxel = 0;
                    config.WorldGen.Caves.DeepSlateVoxel = 0;
                    break;
            }
        }
        /// <summary>The flora rows: the six classes, the forest class and the cloud-forest class (AD-99, AD-207, outside the mean).</summary>
        private static IEnumerable<string> FloraRows => Classes.Select(c => c.ToString()).Append("Forest").Append("CloudForest");

        /// <summary>The chunks of a flora row.</summary>
        private static IReadOnlyList<int2> RowChunks(string row){
            return row switch{
                "Forest" => DensityFixture.Forest,
                "CloudForest" => DensityFixture.CloudForest,
                _ => DensityFixture.Chunks(Enum.Parse<DensityChunkClass>(row))
            };
        }

        /// <summary>
        ///     The game's config with or without the flora (P8). <paramref name="noFlora" /> is an empty rule list, not
        ///     default: the job safety check refuses an unassigned container. The native containers stay owned by _game.
        /// </summary>
        private GeneratorConfig GameConfig(bool flora, NativeArray<Engine.Scripts.WorldGen.Flora.FloraRuleDef> noFlora){
            GeneratorConfig config = _game;
            if (!flora) config.WorldGen.FloraRules = noFlora;
            return config;
        }

        /// <summary>The game's job with and without the flora (P8): the flora costs the difference of the two rows of a class.</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_Flora_MsPerChunk([ValueSource(nameof(FloraRows))] string row, [Values] bool flora){
            using NativeArray<Engine.Scripts.WorldGen.Flora.FloraRuleDef> noFlora = new(0, Allocator.Persistent);
            MeasureJob<ShippedNoiseGraphCode>(_shipped, RowChunks(row), $"DensityChunkJob.Run game config, flora {(flora ? "on" : "off")} {row} ms/chunk",
                GameConfig(flora, noFlora));
        }

        /// <summary>What <see cref="DensityChunkJob_Run_Game_V6gOff_MsPerChunk" /> switches off.</summary>
        public enum V6gOff{
            /// <summary>Nothing: the game's job.</summary>
            Nothing,

            /// <summary>The feature list (P1g; the strata bodies read it).</summary>
            Features,

            /// <summary>The strata rules: the datum (P1g) and P6b.</summary>
            Strata,

            /// <summary>The ore-free skin's save and restore around the ore passes (DEC-367).</summary>
            OreFree,

            /// <summary>All three.</summary>
            All
        }

        /// <summary>
        ///     The game's job with the feature and strata pieces switched off, to split their cost (DEC-374 timing): each row minus the
        ///     <see cref="V6gOff.Nothing" /> row of the same class and caves part is that piece's cost.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_V6gOff_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c, [Values] GameCaves part, [Values] V6gOff off){
            GeneratorConfig config = _game; // a copy of the struct: the native containers stay shared and owned by _game
            using NativeArray<Engine.Scripts.WorldGen.Caves.OreRuleDef> noOres = new(0, Allocator.Persistent);
            using NativeArray<Engine.Scripts.WorldGen.Geology.FeatureTypeDef> noFeatures = new(0, Allocator.Persistent);
            using NativeArray<Engine.Scripts.WorldGen.Geology.StrataRuleDef> noStrata = new(0, Allocator.Persistent);
            switch (part){
                case GameCaves.None:
                    config.WorldGen.Caves.Enabled = false;
                    break;
                case GameCaves.WithoutOres:
                    config.WorldGen.Caves.Ores = noOres;
                    config.WorldGen.Caves.LargeVeins = false;
                    config.WorldGen.Caves.Geodes = false;
                    config.WorldGen.Caves.ObsidianVoxel = 0;
                    config.WorldGen.Caves.DeepSlateVoxel = 0;
                    break;
            }

            if (off is V6gOff.Features or V6gOff.All) config.WorldGen.Features.Types = noFeatures;
            if (off is V6gOff.Strata or V6gOff.All) config.WorldGen.Strata.Rules = noStrata;
            if (off is V6gOff.OreFree or V6gOff.All) config.WorldGen.Strata.OreFreeDepth = 0;
            MeasureJob<ShippedNoiseGraphCode>(_shipped, c, $"DensityChunkJob.Run game config, caves {part}, geology off {off} {c} ms/chunk", config);
        }

        private void MeasureJob<TPrograms>(CompiledNoiseGraph graph, DensityChunkClass c, string sampleGroup, GeneratorConfig? config = null) where TPrograms : struct, IGraphPrograms{
            MeasureJob<TPrograms>(graph, DensityFixture.Chunks(c), sampleGroup, config);
        }

        private void MeasureJob<TPrograms>(CompiledNoiseGraph graph, IReadOnlyList<int2> chunks, string sampleGroup, GeneratorConfig? config = null)
            where TPrograms : struct, IGraphPrograms{
            AssertFits<TPrograms>(graph);
            DensityTerrainGraph.TryCreate(graph, out DensityTerrainGraph terrain, out _);
            NativeList<int2> jobs = new(8, Allocator.Persistent);
            // Its parallel writer cannot grow: room for every chunk, or the job stops at the first that does not fit.
            NativeParallelHashMap<int2, ChunkVoxelData> results = new(math.max(8, chunks.Count), Allocator.Persistent);
            try{
                foreach (int2 chunk in chunks) jobs.Add(chunk);
                DensityChunkJob<TPrograms> job = new(){ Jobs = jobs, Results = results.AsParallelWriter(), Config = config ?? _config, Terrain = terrain };
                SampleGroup group = new(sampleGroup, SampleUnit.Millisecond);
                for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                    Stopwatch watch = Stopwatch.StartNew();
                    job.Run(jobs.Length);
                    watch.Stop();
                    DisposeChunks(results);
                    if (i >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds / jobs.Length);
                }
            }
            finally{
                DisposeChunks(results);
                results.Dispose();
                jobs.Dispose();
            }
        }

        private void MeasureProbe<TPrograms>(CompiledNoiseGraph graph, DensityChunkClass c, int passes, string sampleGroup, GeneratorConfig? config = null)
            where TPrograms : struct, IGraphPrograms{
            AssertFits<TPrograms>(graph);
            IReadOnlyList<int2> chunks = DensityFixture.Chunks(c);
            Assert.Greater(chunks.Count, 0, "the fixture lists no chunks of this class");
            DensityProbeJob<TPrograms> job = DensityProbe.Create<TPrograms>(graph, (config ?? _config).WorldGen, int2.zero, passes, out DensityProbeResult result);
            try{
                SampleGroup group = new(sampleGroup, SampleUnit.Millisecond);
                for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                    Stopwatch watch = Stopwatch.StartNew();
                    foreach (int2 chunk in chunks){
                        job.Origin = chunk * ChunkWidth;
                        job.Run();
                    }

                    watch.Stop();
                    if (i >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds / chunks.Count);
                }
            }
            finally{
                job.Counters.Dispose();
                result.Dispose();
            }
        }

        #endregion

        #region Downstream

        /// <summary>The chunks <paramref name="centers" /> with their 3 × 3 rings, generated by the density chunk job.</summary>
        private NativeParallelHashMap<int2, ChunkVoxelData> GenerateWithRings(IReadOnlyList<int2> centers, GeneratorConfig? gameConfig = null){
            DensityTerrainGraph.TryCreate(_shipped, out DensityTerrainGraph terrain, out _);
            NativeList<int2> generate = new(9 * centers.Count, Allocator.Persistent);
            // Its parallel writer cannot grow: room for every chunk, or the job stops at the first that does not fit.
            NativeParallelHashMap<int2, ChunkVoxelData> chunks = new(9 * centers.Count, Allocator.Persistent);
            try{
                HashSet<int2> seen = new();
                foreach (int2 center in centers)
                    for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                        if (seen.Add(center + new int2(x, z)))
                            generate.Add(center + new int2(x, z));
                new DensityChunkJob<ShippedNoiseGraphCode>{ Jobs = generate, Results = chunks.AsParallelWriter(), Config = gameConfig ?? _game, Terrain = terrain }.Run(generate.Length);
            }
            finally{
                generate.Dispose();
            }

            return chunks;
        }

        /// <summary>The light job on the game's chunks: caves, lava light and every voxel's own attenuation.</summary>
        [Test]
        [Performance]
        public void LightJob_Run_Game_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            MeasureLight(DensityFixture.Chunks(c), GameLightTable(), $"LightJob.Run game config {c} ms/chunk");
        }

        private VoxelLightTable GameLightTable(){
            VoxelLightTable table = new(_gameIds.Count, Allocator.Persistent);
            table.Set(0, 0, 0);
            for (int id = 1; id < _gameIds.Count; id++){
                Voxel.VoxelDef def = GameDef(id);
                table.Set(id, def.LightAttenuation, def.LightEmission);
            }

            return table;
        }

        /// <summary>The render definition of a game voxel id, as the registry builds it (mesh layer, collision, light).</summary>
        private Voxel.VoxelDef GameDef(int id){
            Voxel v = _gameIds.VoxelOf(id);
            if (!v) return new Voxel.VoxelDef{ Id = (ushort)id, MeshLayer = MeshLayer.Air };
            return new Voxel.VoxelDef{
                Id = (ushort)id,
                MeshLayer = v.meshLayer,
                Collision = v.collision,
                LightAttenuation = (byte)math.clamp(v.lightAttenuation, 0, VoxelLightLimits.MaxLevel),
                LightEmission = VoxelLight.PackRgb(math.clamp(v.lightEmission.x, 0, VoxelLightLimits.MaxLevel),
                    math.clamp(v.lightEmission.y, 0, VoxelLightLimits.MaxLevel), math.clamp(v.lightEmission.z, 0, VoxelLightLimits.MaxLevel))
            };
        }

        /// <summary>
        ///     The light job on a flora row with and without the flora: the flora's share of the light work (the crowns'
        ///     leaves and their shade, W2-PERF-03).
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void LightJob_Run_Game_Flora_MsPerChunk([ValueSource(nameof(FloraRows))] string row, [Values] bool flora){
            using NativeArray<Engine.Scripts.WorldGen.Flora.FloraRuleDef> noFlora = new(0, Allocator.Persistent);
            MeasureLight(RowChunks(row), GameLightTable(), $"LightJob.Run game config, flora {(flora ? "on" : "off")} {row} ms/chunk", GameConfig(flora, noFlora));
        }

        /// <summary>
        ///     The light job on the volcano chunks (W2-PERF-03): the crater's lava lake, the lava channel and its banks are
        ///     emitters and shade; beside <see cref="LightJob_Run_Game_MsPerChunk" />.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void LightJob_Run_Game_Volcano_MsPerChunk(){
            MeasureLight(VolcanoChunks, GameLightTable(), "LightJob.Run game config Volcano ms/chunk");
        }

        /// <summary>
        ///     The light job on the chunks over the nearest active volcano's lava pipe and magma chamber: its crater chunk and
        ///     the chunks 40 blocks to each side of the centre, inside the chamber; beside <see cref="LightJob_Run_Game_Volcano_MsPerChunk" />.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void LightJob_Run_Game_VolcanoPipe_MsPerChunk(){
            MeasureLight(PipeChunks, GameLightTable(), "LightJob.Run game config VolcanoPipe ms/chunk");
        }

        /// <summary>The game's job on the chunks of <see cref="LightJob_Run_Game_VolcanoPipe_MsPerChunk" />, all caves on.</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_VolcanoPipe_MsPerChunk(){
            MeasureJob<ShippedNoiseGraphCode>(_shipped, PipeChunks, "DensityChunkJob.Run game config VolcanoPipe ms/chunk", _game);
        }

        /// <summary>The nearest active volcano's crater chunk and the chunks 40 blocks to each side of its centre, in chunk coordinates.</summary>
        private int2[] PipeChunks => _pipeChunks ??= new[]{ new int2(0, 0), new int2(40, 0), new int2(-40, 0), new int2(0, 40), new int2(0, -40) }
            .Select(o => (int2)math.floor((float2)(DensityFixture.VolcanoChunks(_shipped, _game.WorldGen)[0].Volcano.Centre + o) / DensityLayout.ChunkSize))
            .Distinct().ToArray();

        private int2[] _pipeChunks;

        /// <summary>
        ///     The game's job on the chunks of two geothermal fields of the fixture seed (§10.18 S4b): a big spring 50 across,
        ///     and one 47 across with a small spring, a geyser and a dried pool. Fixed chunks, so both sides of a comparison
        ///     time the same columns. Outside the six-class mean.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_Springs_MsPerChunk(){
            MeasureJob<ShippedNoiseGraphCode>(_shipped, SpringChunks, "DensityChunkJob.Run game config Springs ms/chunk", _game);
        }

        private static readonly int2[] SpringChunks = new[]{ new int2(4855, 15681), new int2(-10257, 7042) }
            .SelectMany(c => new[]{ -24, 0, 24 }.SelectMany(dx => new[]{ -24, 0, 24 }.Select(dz => (int2)math.floor((float2)(c + new int2(dx, dz)) / DensityLayout.ChunkSize))))
            .Distinct().ToArray();

        /// <summary>
        ///     The game's job on the chunks of the two terrace sheets of the fixture seed (DEC-865): the cone fields of R 77 and
        ///     R 49 on a dormant volcano, their steps, rims and cells. Fixed chunks, so both sides of a comparison time the same
        ///     columns. Outside the six-class mean.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_Terraces_MsPerChunk(){
            AssertTerraces();
            MeasureJob<ShippedNoiseGraphCode>(_shipped, TerraceChunks, "DensityChunkJob.Run game config Terraces ms/chunk", _game);
        }

        private static readonly int2[] TerraceCentres ={ new(-14149, 7580), new(-14694, 7022) };

        private static readonly int2[] TerraceChunks = TerraceCentres.SelectMany(TerraceChunksRound).Distinct().ToArray();

        private static IEnumerable<int2> TerraceChunksRound(int2 centre){
            return new[]{ -32, 0, 32 }.SelectMany(dx => new[]{ -32, 0, 32 }.Select(dz => (int2)math.floor((float2)(centre + new int2(dx, dz)) / DensityLayout.ChunkSize)));
        }

        /// <summary>
        ///     Before the timing, so the Terraces row cannot time chunks without terraces: every chunk of the row lists a terrace
        ///     sheet, and the colour spring pass writes water in each field's chunks (on a dormant cone the sheet is the only part
        ///     that does).
        /// </summary>
        private unsafe void AssertTerraces(){
            WorldGenConfig cfg = _game.WorldGen, off = cfg;
            off.VolcanoBody.Sinter = 0;
            FeatureTypeDef* types = (FeatureTypeDef*)cfg.Features.Types.GetUnsafeReadOnlyPtr();
            Feature* parts = stackalloc Feature[ColourSprings.NearMax];
            foreach (int2 centre in TerraceCentres){
                long water = 0;
                foreach (int2 chunk in TerraceChunksRound(centre).Distinct()){
                    using DensityProbeResult p = DensityProbe.Run<ShippedNoiseGraphCode>(_shipped, cfg, chunk * DensityLayout.ChunkSize);
                    using DensityProbeResult q = DensityProbe.Run<ShippedNoiseGraphCode>(_shipped, off, chunk * DensityLayout.ChunkSize);
                    ColourSprings.List((Feature*)p.Features.GetUnsafeReadOnlyPtr(), p.FeatureCount, types, cfg.WaterLevel, p.Origin, parts, out bool sheets, out _, out _,
                        out _, out _);
                    Assert.IsTrue(sheets, $"terrace chunk {chunk} (round {centre}) lists a sheet");
                    for (int i = 0; i < p.Voxels.Length; i++)
                        if (p.Voxels[i] == cfg.WaterVoxel && q.Voxels[i] != cfg.WaterVoxel)
                            water++;
                }

                Assert.Greater(water, 0, $"the terrace chunks round {centre} hold the sheet's water");
            }
        }

        /// <summary>Takes ownership of <paramref name="table" />.</summary>
        private void MeasureLight(IReadOnlyList<int2> centers, VoxelLightTable table, string sampleGroup, GeneratorConfig? gameConfig = null){
            Assert.IsTrue(BurstCompiler.Options.EnableBurstCompileSynchronously, "BurstSetup did not run");
            NativeParallelHashMap<int2, ChunkVoxelData> chunks = GenerateWithRings(centers, gameConfig);
            NativeList<int2> jobs = new(centers.Count, Allocator.Persistent);
            NativeParallelHashMap<int2, ChunkLightData> results = new(centers.Count, Allocator.Persistent);
            try{
                foreach (int2 chunk in centers) jobs.Add(chunk);
                LightJob job = new(){ Jobs = jobs, Chunks = chunks.AsReadOnly(), Table = table, Results = results.AsParallelWriter() };
                SampleGroup group = new(sampleGroup, SampleUnit.Millisecond);
                for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                    Stopwatch watch = Stopwatch.StartNew();
                    job.Run(jobs.Length);
                    watch.Stop();
                    foreach (KeyValue<int2, ChunkLightData> kv in results) kv.Value.Dispose();
                    results.Clear();
                    if (i >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds / jobs.Length);
                }
            }
            finally{
                foreach (KeyValue<int2, ChunkLightData> kv in results) kv.Value.Dispose();
                results.Dispose();
                table.Dispose();
                jobs.Dispose();
                DisposeChunks(chunks);
                chunks.Dispose();
            }
        }

        /// <summary>
        ///     Counts per class, printed (no timing): voxel runs per column (the interval store's size); visible faces per
        ///     chunk (a stone face towards air or water, inside the chunk and towards the ring chunks; the GPU mesh has
        ///     four vertices per face before merging); partitions per chunk that hold voxels and that have a visible face
        ///     (the ones the GPU pool gets a slot for).
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        public void GameChunks_RunsPerColumn([ValueSource(nameof(Classes))] DensityChunkClass c){
            CountChunks(c.ToString(), DensityFixture.Chunks(c));
        }

        /// <summary>
        ///     Every voxel of a chunk by its position. Checked against the list itself: a chunk filled only in part would
        ///     still make points and pass for a cheap one.
        /// </summary>
        private static ushort[] Voxels(ChunkVoxelData chunk){
            var list = chunk.GetData();
            ushort[] values = new ushort[list.Length];
            for (int i = 0; i < values.Length;){
                int end = list.RunEnd(i, out ushort value);
                while (i < end) values[i++] = value;
            }

            int runs = 1;
            for (int i = 1; i < values.Length; i++)
                if (values[i] != values[i - 1])
                    runs++;
            Assert.AreEqual(VoxelsPerChunk, values.Length, "voxels in the chunk's list");
            Assert.AreEqual(list.CompressedLength, runs, "runs in the expanded chunk and in its list");
            return values;
        }

        private void CountChunks(string c, IReadOnlyList<int2> centers){
            NativeParallelHashMap<int2, ChunkVoxelData> chunks = GenerateWithRings(centers);
            try{
                long runs = 0, faces = 0, occupied = 0, withFaces = 0;
                Dictionary<int2, ushort[]> expanded = new();

                ushort[] Expand(int2 key){
                    return expanded.TryGetValue(key, out ushort[] v) ? v : expanded[key] = Voxels(chunks[key]);
                }

                ushort water = _game.WorldGen.WaterVoxel;
                bool Open(int2 chunk, int x, int y, int z){
                    if (y < 0) return false;
                    if (y >= ChunkHeight) return true;
                    int2 key = chunk + new int2(x < 0 ? -1 : x >= ChunkWidth ? 1 : 0, z < 0 ? -1 : z >= ChunkDepth ? 1 : 0);
                    x = (x + ChunkWidth) % ChunkWidth;
                    z = (z + ChunkDepth) % ChunkDepth;
                    ushort id = Expand(key)[(x * ChunkDepth + z) * ChunkHeight + y];
                    return id == 0 || id == water;
                }

                foreach (int2 chunk in centers){
                    ChunkVoxelData data = chunks[chunk];
                    runs += data.GetData().CompressedLength;
                    ushort[] v = Expand(chunk);
                    for (int p = 0; p < PartitionsPerChunk; p++){
                        if (data.PartitionHasVoxels(p)) occupied++;
                        long before = faces;
                        for (int x = 0; x < ChunkWidth; x++)
                        for (int z = 0; z < ChunkDepth; z++)
                        for (int y = p * PartitionHeight; y < (p + 1) * PartitionHeight; y++){
                            ushort id = v[(x * ChunkDepth + z) * ChunkHeight + y];
                            if (id == 0 || id == water) continue;
                            if (Open(chunk, x + 1, y, z)) faces++;
                            if (Open(chunk, x - 1, y, z)) faces++;
                            if (Open(chunk, x, y + 1, z)) faces++;
                            if (Open(chunk, x, y - 1, z)) faces++;
                            if (Open(chunk, x, y, z + 1)) faces++;
                            if (Open(chunk, x, y, z - 1)) faces++;
                        }

                        if (faces > before) withFaces++;
                    }
                }

                double n = centers.Count;
                Debug.Log($"game config {c}: {runs / n:F0} runs per chunk, {runs / n / (ChunkWidth * ChunkDepth):F2} per column; " +
                          $"{faces / n:F0} visible faces per chunk; partitions with voxels {occupied / n:F2}, with visible faces {withFaces / n:F2} per chunk");
            }
            finally{
                DisposeChunks(chunks);
                chunks.Dispose();
            }
        }

        /// <summary>
        ///     The GPU point build (the render mesh: decompress kernels and BuildPoints, waited for on the CPU) of every
        ///     occupied partition of a class's chunks, ms per chunk. The fixture's voxel
        ///     ids are mapped to the shipped registry's by full name; a voxel with an in-liquid form below the sea with
        ///     water or another such voxel above it takes that form, as the generator places water plants. The center
        ///     chunks carry their light from the light job, the ring chunks one flat light value. Prints the runs per
        ///     column, the points per chunk by layer (solid; transparent: water, ice; foliage: plants; cut-out: leaves), their pages in the GPU pool and the
        ///     partitions with points per chunk, the ones the GPU pool gives a slot (W2-PERF-03).
        /// </summary>
        [Test]
        [Performance]
        public void PointBuild_Game_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            MeasurePointBuild(DensityFixture.Chunks(c), _game, $"flora on {c}");
        }

        /// <summary>The point build of the flora rows with and without the flora, as <see cref="PointBuild_Game_MsPerChunk" /> times it.</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void PointBuild_Game_Flora_MsPerChunk([ValueSource(nameof(FloraRows))] string row, [Values] bool flora){
            using NativeArray<Engine.Scripts.WorldGen.Flora.FloraRuleDef> noFlora = new(0, Allocator.Persistent);
            MeasurePointBuild(RowChunks(row), GameConfig(flora, noFlora), $"flora {(flora ? "on" : "off")} {row}");
        }

        /// <summary>
        ///     The same on the six chunks of two vent fields (<see cref="DensityFixture.VentChunks" />), with and without their
        ///     tube worms: prints the worms and the points (quads) per chunk.
        /// </summary>
        [Test]
        [Explicit("Report: prints values only, run on request")]
        [Category("Report")]
        [Performance]
        public void PointBuild_VentWorms_Report([Values] bool worms){
            GeneratorConfig config = _game; // a copy of the struct: the native containers stay shared and owned by _game
            ushort worm = config.WorldGen.VentDress.Worms;
            Assert.AreNotEqual(0, worm, "the shipped settings have tube worms");
            if (!worms) config.WorldGen.VentDress.Worms = 0;
            int2[] centers = DensityFixture.VentChunks(_shipped, _game.WorldGen).Select(p => p.Chunk).Distinct().ToArray();
            foreach (int2 chunk in centers){
                using DensityProbeResult probe = DensityProbe.RunFlora(_shipped, config.WorldGen, chunk * ChunkWidth);
                TestContext.WriteLine($"chunk {chunk}: {probe.Voxels.Count(v => v == worm)} tube worms");
            }

            MeasurePointBuild(centers, config, $"tube worms {(worms ? "on" : "off")} Vent");
        }

        /// <summary>Chunks of a coral reef of the fixture seed, close to the water's surface.</summary>
        private static readonly int2[] ReefChunks ={ new(5, -25), new(5, -24), new(5, -23), new(6, -25), new(6, -24), new(6, -23), new(7, -24), new(8, -22) };

        /// <summary>
        ///     The GPU's own time for one partition's point build (AD-387), without the wait for its read-back: the lowland's
        ///     and the high massif's chunks and a coral reef's, and the time of the partitions without a single point apart
        ///     from the rest, because those are the builds that produce nothing.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void PointBuild_Game_GpuAlone_MsPerBuild([Values("Lowland", "TallMassif", "Reef")] string row){
            MeasurePointBuild(row == "Reef" ? ReefChunks : DensityFixture.Chunks(Enum.Parse<DensityChunkClass>(row)), _game, row, true);
        }

        /// <summary>
        ///     Builds waited for as in <see cref="MeasurePointBuild" /> cost a read-back each, more than the build. Here one
        ///     build is started and repeated, and the difference of a long and a short series is the repeated GPU work.
        /// </summary>
        private static void MeasureGpuAlone(List<PartitionBuildRequest> requests, PointBuilderHandler handler, ChunkIntervalStore store, string label){
            const int shortSeries = 4, longSeries = 36;
            List<PartitionBuildRequest> empty = new(), full = new();
            foreach (PartitionBuildRequest request in requests){
                handler.BuildPoints(request, store);
                AsyncGPUReadback.WaitAllRequests();
                Assert.IsTrue(handler.TryCompleteBuild(out int[] counts));
                (counts.Sum() == 0 ? empty : full).Add(request);
            }

            TestContext.WriteLine($"PointBuild GPU alone, {label}: {full.Count} builds with points, {empty.Count} without; " +
                                  (SystemInfo.graphicsMultiThreaded
                                      ? "a render thread submits the work: an upper bound, start with -force-gfx-direct"
                                      : "no render thread"));
            foreach ((string kind, List<PartitionBuildRequest> builds) in new[]{ ("with points", full), ("without a point", empty) }){
                if (builds.Count == 0) continue;
                SampleGroup group = new($"PointBuild GPU alone, {label}, {kind} ms/build", SampleUnit.Millisecond);
                SampleGroup handing = new($"PointBuild GPU alone, {label}, {kind}, handing over ms/build", SampleUnit.Millisecond);
                for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                    double ms = 0, handed = 0;
                    foreach (PartitionBuildRequest request in builds){
                        (double all, double hand) more = Series(request, longSeries), less = Series(request, shortSeries);
                        ms += more.all - less.all;
                        handed += more.hand - less.hand;
                    }

                    if (i < WarmupCount) continue;
                    Measure.Custom(group, ms / builds.Count / (longSeries - shortSeries));
                    Measure.Custom(handing, handed / builds.Count / (longSeries - shortSeries));
                }
            }

            // The whole time, and the part in which this thread handed the dispatches over. Where the two are close, the
            // GPU waited for the CPU and the row says nothing about the GPU. With a render thread, that one submits the
            // work and its time shows in neither.
            (double all, double hand) Series(PartitionBuildRequest request, int repeats){
                Stopwatch watch = Stopwatch.StartNew();
                handler.BuildPoints(request, store);
                handler.RepeatBuild(repeats);
                double hand = watch.Elapsed.TotalMilliseconds;
                AsyncGPUReadback.WaitAllRequests();
                Assert.IsTrue(handler.TryCompleteBuild(out _));
                handler.SolidPointsOut.GetData(FirstPoint, 0, 0, 1); // the builds write it, so this waits for the last one
                watch.Stop();
                return (watch.Elapsed.TotalMilliseconds, hand);
            }
        }

        private static readonly Vertex[] FirstPoint = new Vertex[1];

        private void MeasurePointBuild(IReadOnlyList<int2> centers, GeneratorConfig config, string label, bool gpuAlone = false){
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(PointBuildBenchmark.ShaderPath);
            Assert.IsNotNull(shader, "PointBuilder.compute not found");
            _registry ??= PointBuildBenchmark.LoadShipped();
            VoxelRegistry registry = _registry;
            NativeParallelHashMap<int2, ChunkVoxelData> chunks = GenerateWithRings(centers, config);
            NativeList<int2> lightJobs = new(centers.Count, Allocator.Persistent);
            NativeParallelHashMap<int2, ChunkLightData> light = new(centers.Count, Allocator.Persistent);
            VoxelLightTable table = GameLightTable();
            ChunkIntervalStore store = null;
            PointBuilderHandler handler = null;
            try{
                foreach (int2 chunk in centers) lightJobs.Add(chunk);
                new LightJob{ Jobs = lightJobs, Chunks = chunks.AsReadOnly(), Table = table, Results = light.AsParallelWriter() }.Run(lightJobs.Length);

                ushort[] map = RegistryIds(registry, out ushort[] wet);
                store = new ChunkIntervalStore(256, 256, shader);
                handler = new PointBuilderHandler(shader, registry.VoxelRenderDefBuffer, registry.QuadTexPairBuffer, registry.QuadBuffer);
                Dictionary<int2, IntervalRange> voxelLists = new(), lightLists = new();
                ushort water = _game.WorldGen.WaterVoxel;
                int sea = _game.WorldGen.WaterLevel;
                HashSet<string> unmapped = new();
                long runs = 0;
                foreach (KeyValue<int2, ChunkVoxelData> kv in chunks){
                    var list = kv.Value.GetData();
                    if (centers.Contains(kv.Key)) runs += list.CompressedLength;
                    ushort[] values = Voxels(kv.Value);
                    ushort[] mapped = new ushort[values.Length];
                    for (int i = 0; i < values.Length; i++){
                        ushort id = values[i];
                        if (id == 0) continue;
                        ushort to = id < map.Length ? map[id] : (ushort)0;
                        if (to == 0){
                            unmapped.Add(_gameIds.Name(id));
                            continue;
                        }

                        int y = i % ChunkHeight;
                        if (wet[id] != 0 && y < sea && y + 1 < ChunkHeight){
                            ushort above = values[i + 1];
                            if (above == water || (above < wet.Length && wet[above] != 0)) to = wet[id];
                        }

                        mapped[i] = to;
                    }

                    IntervalRange voxels = default, lights = default;
                    PointBuildBenchmark.Upload(store, ref voxels, mapped);
                    if (light.TryGetValue(kv.Key, out ChunkLightData own)) store.Upload(ref lights, own.GetData());
                    else PointBuildBenchmark.Upload(store, ref lights, FlatLight);
                    voxelLists[kv.Key] = voxels;
                    lightLists[kv.Key] = lights;
                }

                Assert.IsEmpty(unmapped, "fixture voxels without a registry id: " + string.Join(", ", unmapped));
                List<PartitionBuildRequest> requests = new();
                foreach (int2 chunk in centers)
                    for (int p = 0; p < PartitionsPerChunk; p++){
                        if (!chunks[chunk].PartitionHasVoxels(p)) continue;
                        PartitionBuildRequest request = new(new int3(chunk.x, p, chunk.y));
                        request.CollectLists(voxelLists, lightLists);
                        Assert.IsTrue(request.IsValid);
                        requests.Add(request);
                    }

                if (gpuAlone){
                    MeasureGpuAlone(requests, handler, store, label);
                    return;
                }

                long solid = 0, transparent = 0, foliage = 0, cutout = 0, withPoints = 0, pages = 0;
                SampleGroup group = new($"PointBuild game config, {label} ms/chunk", SampleUnit.Millisecond);
                for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                    solid = transparent = foliage = cutout = withPoints = pages = 0;
                    Stopwatch watch = Stopwatch.StartNew();
                    foreach (PartitionBuildRequest request in requests){
                        handler.BuildPoints(request, store);
                        AsyncGPUReadback.WaitAllRequests();
                        Assert.IsTrue(handler.TryCompleteBuild(out int[] counts));
                        solid += counts[0];
                        transparent += counts[1];
                        foliage += counts[2];
                        cutout += counts[3];
                        if (counts[0] + counts[1] + counts[2] + counts[3] > 0) withPoints++;
                        foreach (int count in counts) pages += (count + VoxelRenderConstants.PointsPerPage - 1) / VoxelRenderConstants.PointsPerPage;
                    }

                    watch.Stop();
                    if (i >= WarmupCount) Measure.Custom(group, watch.Elapsed.TotalMilliseconds / centers.Count);
                }

                double n = centers.Count;
                TestContext.WriteLine($"PointBuild game config, {label}: {runs / n / (ChunkWidth * ChunkDepth):F2} runs per column; " +
                                      $"points per chunk solid {solid / n:F0}, transparent {transparent / n:F0}, foliage {foliage / n:F0}, cut-out {cutout / n:F0}, all {(solid + transparent + foliage + cutout) / n:F0}, " +
                                      $"in {pages / n:F1} pages; " +
                                      $"partitions occupied {requests.Count / n:F2}, with points {withPoints / n:F2} per chunk");
            }
            finally{
                handler?.Dispose();
                store?.Dispose();
                table.Dispose();
                foreach (KeyValue<int2, ChunkLightData> kv in light) kv.Value.Dispose();
                light.Dispose();
                lightJobs.Dispose();
                DisposeChunks(chunks);
                chunks.Dispose();
            }
        }

        /// <summary>One flat light value for the ring chunks of <see cref="PointBuild_Game_MsPerChunk" />.</summary>
        private static readonly ushort[] FlatLight = Enumerable.Repeat(VoxelLight.Pack(VoxelLightLimits.MaxLevel, 0, 0, 0), VoxelsPerChunk).ToArray();

        /// <summary>
        ///     The registry id of every fixture id (0 where none), as the game's config builds them (the placed form, the
        ///     layered variant); <paramref name="wet" /> holds the in-liquid form of every fixture id that has one.
        /// </summary>
        private ushort[] RegistryIds(VoxelRegistry registry, out ushort[] wet){
            ushort[] map = new ushort[_gameIds.Count];
            wet = new ushort[_gameIds.Count];
            for (int id = 1; id < map.Length; id++){
                string name = _gameIds.Name(id);
                int layers = 1, hash = name.IndexOf('#');
                if (hash >= 0){
                    layers = int.Parse(name[(hash + 1)..]);
                    name = name[..hash];
                }

                if (System.Text.Encoding.UTF8.GetByteCount(name) > FixedString32Bytes.UTF8MaxLengthInBytes) continue;
                if (!registry.TryGetId(new FixedString32Bytes(name), out ushort to)) continue;
                to = registry.PlacedForm(to);
                if (layers > 1) to = registry.WithLayers(to, layers);
                map[id] = to;
                ushort inLiquid = to == 0 ? (ushort)0 : registry.InLiquidOf(to);
                if (inLiquid != to) wet[id] = inLiquid;
            }

            return map;
        }

        #endregion

        private static void DisposeChunks(NativeParallelHashMap<int2, ChunkVoxelData> chunks){
            foreach (KeyValue<int2, ChunkVoxelData> kv in chunks) kv.Value.Dispose();
            chunks.Clear();
        }
    }
}
