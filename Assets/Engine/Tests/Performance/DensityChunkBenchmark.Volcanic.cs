using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.PerformanceTesting;
using UnityEditor;

namespace Engine.Tests.Performance{
    /// <summary>
    ///     The volcanic features (volcanoes and their relatives, islands, springs, vent fields) on and off, on the same chunks:
    ///     what they cost on the six classes and what each costs where it stands, in the chunk job and downstream (DEC-541,
    ///     W2-PERF-03). Off means without their rows; their graph terms and surface rules still run.
    /// </summary>
    internal partial class DensityChunkBenchmark{
        /// <summary>The places of the feature rows, at most eight chunks each (the light, collider and point rows hold no more).</summary>
        public enum FeaturePlace{
            /// <summary>Craters, flanks, a skirt and a cinder cone.</summary>
            Volcano,

            /// <summary>Round an active volcano's pipe and chamber.</summary>
            VolcanoPipe,

            /// <summary>Summits and coasts; the shield's holds its lava lake.</summary>
            Island,

            /// <summary>Two geothermal fields, four chunks each.</summary>
            Springs,

            /// <summary>Two plugs and two maars, the middle and the edge of each.</summary>
            PlugMaar,

            /// <summary>Two vent fields.</summary>
            Vent
        }

        private readonly Dictionary<FeaturePlace, int2[]> _places = new();

        private int2[] PlaceChunks(FeaturePlace place){
            if (_places.TryGetValue(place, out int2[] chunks)) return chunks;
            chunks = (place switch{
                FeaturePlace.Volcano => VolcanoChunks,
                FeaturePlace.VolcanoPipe => PipeChunks,
                FeaturePlace.Island => DensityFixture.IslandChunks(_shipped, _game.WorldGen).Select(p => p.Chunk),
                FeaturePlace.Springs => new[]{ new int2(4855, 15681), new int2(-10257, 7042) }
                    .SelectMany(c => new[]{ new int2(-16, -16), new int2(-16, 16), new int2(16, -16), new int2(16, 16) }.Select(o => ChunkOf(c + o))),
                FeaturePlace.PlugMaar => PlugMaarChunks(),
                FeaturePlace.Vent => DensityFixture.VentChunks(_shipped, _game.WorldGen).Select(p => p.Chunk),
                _ => throw new ArgumentOutOfRangeException(nameof(place))
            }).Distinct().ToArray();
            Assert.That(chunks.Length, Is.InRange(1, 8), $"{place} chunks");
            return _places[place] = chunks;
        }

        private static int2 ChunkOf(float2 column){
            return (int2)math.floor(column / DensityLayout.ChunkSize);
        }

        private IEnumerable<int2> PlugMaarChunks(){
            Feature[] all = FeatureList.Find(_shipped, _game.WorldGen, new int2(-16384), new int2(16383));
            foreach (string name in new[]{ "plug", "maar" }){
                int type = _game.WorldGen.Features.TypeIndex(name);
                Assert.GreaterOrEqual(type, 0, $"the shipped settings have a {name} row");
                foreach (Feature f in all.Where(f => f.Type == type && f.ShapeRadius > 0).OrderBy(f => math.lengthsq((float2)f.Centre)).Take(2)){
                    yield return ChunkOf(f.Centre);
                    yield return ChunkOf(f.Centre + new float2(f.ShapeRadius, 0f));
                }
            }
        }

        /// <summary>Whether a row is one of the volcanic features (the salt domes and plutons are not).</summary>
        private static bool Volcanic(FeatureType row){
            return row.Shape != FeatureShape.None;
        }

        /// <summary>The game's config with the shipped rows without the volcanic features; the caller disposes its <c>Features</c>.</summary>
        private GeneratorConfig WithoutVolcanicRows(){
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            GeneratorConfig config = _game; // a copy of the struct: the other native containers stay shared and owned by _game
            config.WorldGen.Features = FeatureConfig.Create(settings.Features.Where(f => !Volcanic(f)).ToList(), settings.Biomes, Allocator.Persistent);
            string bind = FeatureList.Bind(config.WorldGen.Features, _shipped);
            Assert.IsNull(bind, bind);
            return config;
        }

        /// <summary>
        ///     Times several variants of the chunk job in turn on the same chunks (forwards, then backwards, and so on), so a
        ///     drift of the machine hits them alike: one sample per variant and round, ms per chunk.
        /// </summary>
        private static void MeasureInTurn(IReadOnlyList<int2> chunks, params (string Group, Action<NativeList<int2>, NativeParallelHashMap<int2, Engine.Scripts.Data.ChunkVoxelData>> Run)[] variants){
            NativeList<int2> jobs = new(8, Allocator.Persistent);
            NativeParallelHashMap<int2, Engine.Scripts.Data.ChunkVoxelData> results = new(math.max(8, chunks.Count), Allocator.Persistent);
            try{
                foreach (int2 chunk in chunks) jobs.Add(chunk);
                SampleGroup[] groups = variants.Select(v => new SampleGroup(v.Group, SampleUnit.Millisecond)).ToArray();
                for (int i = 0; i < WarmupCount + MeasurementCount; i++)
                for (int k = 0; k < variants.Length; k++){
                    int v = i % 2 == 0 ? k : variants.Length - 1 - k;
                    Stopwatch watch = Stopwatch.StartNew();
                    variants[v].Run(jobs, results);
                    watch.Stop();
                    Assert.AreEqual(chunks.Count, results.Count(), $"{variants[v].Group}: every chunk is built");
                    DisposeChunks(results);
                    if (i >= WarmupCount) Measure.Custom(groups[v], watch.Elapsed.TotalMilliseconds / chunks.Count);
                }
            }
            finally{
                DisposeChunks(results);
                results.Dispose();
                jobs.Dispose();
            }
        }

        /// <summary>One variant of <see cref="MeasureInTurn" />: the chunk job on <paramref name="graph" /> with <paramref name="config" />.</summary>
        private static Action<NativeList<int2>, NativeParallelHashMap<int2, Engine.Scripts.Data.ChunkVoxelData>> Job<TPrograms>(CompiledNoiseGraph graph, GeneratorConfig config)
            where TPrograms : struct, IGraphPrograms{
            AssertFits<TPrograms>(graph);
            DensityTerrainGraph.TryCreate(graph, out DensityTerrainGraph terrain, out _);
            return (jobs, results) => new DensityChunkJob<TPrograms>{ Jobs = jobs, Results = results.AsParallelWriter(), Config = config, Terrain = terrain }.Run(jobs.Length);
        }

        /// <summary>The game's job on the six classes with and without the volcanic rows, in turn: the lists, and the shapes where a class chunk holds one.</summary>
        [Test]
        [Performance]
        public void DensityChunkJob_Run_Game_VolcanicRows_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            VolcanicRows(DensityFixture.Chunks(c), c.ToString());
        }

        /// <summary>The game's job where the volcanic features stand, with and without them, in turn: what each costs its own chunks (DEC-541).</summary>
        [Test]
        [Performance]
        public void DensityChunkJob_Run_Game_VolcanicPlaces_MsPerChunk([Values] FeaturePlace place){
            VolcanicRows(PlaceChunks(place), place.ToString());
        }

        private void VolcanicRows(IReadOnlyList<int2> chunks, string name){
            GeneratorConfig off = WithoutVolcanicRows();
            try{
                MeasureInTurn(chunks, ($"DensityChunkJob.Run game config, volcanic rows off {name} ms/chunk", Job<ShippedNoiseGraphCode>(_shipped, off)),
                    ($"DensityChunkJob.Run game config, volcanic rows on {name} ms/chunk", Job<ShippedNoiseGraphCode>(_shipped, _game)));
            }
            finally{
                off.WorldGen.Features.Dispose();
            }
        }

        /// <summary>
        ///     Where the cost of a volcanic place comes from: the game's job built up in steps on the same chunks, with the volcanic
        ///     rows and without them. A step minus the one before is that part's cost, and the difference between on and off is what the
        ///     feature adds to it: shape (ground, rules and cone rock), caves in the added rock, ores, dress (the feature only), flora.
        /// </summary>
        [Test]
        [Performance]
        public void DensityChunkJob_Run_Game_VolcanicSplit_MsPerChunk([Values(FeaturePlace.Volcano, FeaturePlace.VolcanoPipe, FeaturePlace.Island)] FeaturePlace place){
            GeneratorConfig off = WithoutVolcanicRows();
            try{
                Split(PlaceChunks(place), place.ToString(), ("off", off), ("on", _game));
            }
            finally{
                off.WorldGen.Features.Dispose();
            }
        }

        /// <summary>The same steps on ordinary land and open sea, to read a volcanic place beside: an island's chunk is land where the sea was.</summary>
        [Test]
        [Performance]
        public void DensityChunkJob_Run_Game_LandSplit_MsPerChunk([Values(DensityChunkClass.Ocean, DensityChunkClass.Coast, DensityChunkClass.Lowland, DensityChunkClass.Massif)] DensityChunkClass c){
            Split(DensityFixture.Chunks(c), c.ToString(), ("on", _game));
        }

        private void Split(IReadOnlyList<int2> chunks, string name, params (string Rows, GeneratorConfig Config)[] sides){
            using NativeArray<Engine.Scripts.WorldGen.Caves.OreRuleDef> noOres = new(0, Allocator.Persistent);
            using NativeArray<Engine.Scripts.WorldGen.Flora.FloraRuleDef> noFlora = new(0, Allocator.Persistent);
            List<(string, Action<NativeList<int2>, NativeParallelHashMap<int2, Engine.Scripts.Data.ChunkVoxelData>>)> variants = new();
            foreach ((string rows, GeneratorConfig config) in sides){
                string[] steps ={ "1 shape", "2 caves", "3 ores", "4 dress", "5 flora" };
                for (int step = 0; step < steps.Length; step++){
                    GeneratorConfig part = config;
                    CavesPart(ref part, (GameCaves)math.min(step, (int)GameCaves.All), noOres);
                    if (step < 3) part.WorldGen.VolcanoDress = default;
                    if (step < 4) part.WorldGen.FloraRules = noFlora;
                    variants.Add(($"DensityChunkJob.Run split, volcanic rows {rows} {name} {steps[step]} ms/chunk", Job<ShippedNoiseGraphCode>(_shipped, part)));
                }
            }

            MeasureInTurn(chunks, variants.ToArray());
        }

        /// <summary>The light job where the volcanic features stand, with and without them (lava lakes and channels, magma, glowing basalt, open water).</summary>
        [Test]
        [Performance]
        public void LightJob_Run_Game_VolcanicPlaces_MsPerChunk([Values] FeaturePlace place, [Values(false, true)] bool volcanic){
            Downstream(volcanic, config => MeasureLight(PlaceChunks(place), true, GameLightTable(), $"LightJob.Run game config, volcanic rows {OnOff(volcanic)} {place} ms/chunk", config));
        }

        /// <summary>The collider meshes where the volcanic features stand, with and without them.</summary>
        [Test]
        [Performance]
        public void CMeshBuildJob_Run_Game_VolcanicPlaces_MsPerChunk([Values] FeaturePlace place, [Values(false, true)] bool volcanic){
            Downstream(volcanic, config => MeasureColliders(PlaceChunks(place), true, GameRenderGenData(), $"CMeshBuildJob.Run game config, volcanic rows {OnOff(volcanic)} {place} ms/chunk", config));
        }

        /// <summary>
        ///     The GPU point build (the render mesh) where the volcanic features stand, with and without them; prints the points per
        ///     chunk by layer, their pages in the GPU pool and the runs per column.
        /// </summary>
        [Test]
        [Performance]
        public void PointBuild_VolcanicPlaces_MsPerChunk([Values] FeaturePlace place, [Values(false, true)] bool volcanic){
            Downstream(volcanic, config => MeasurePointBuild(PlaceChunks(place), config, $"volcanic rows {OnOff(volcanic)} {place}"));
        }

        private static string OnOff(bool on){
            return on ? "on" : "off";
        }

        private void Downstream(bool volcanic, Action<GeneratorConfig> measure){
            if (volcanic){
                measure(_game);
                return;
            }

            GeneratorConfig off = WithoutVolcanicRows();
            try{
                measure(off);
            }
            finally{
                off.WorldGen.Features.Dispose();
            }
        }
    }
}
