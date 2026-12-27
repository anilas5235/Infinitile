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
using static Engine.Scripts.Utils.VoxelConstants;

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
            Vent,

            /// <summary>The open lava down the flank of two active volcanoes, every chunk with lava outside its lake.</summary>
            Channel,

            /// <summary>Two active shields with a flow: the chunks of its open lava, and one where it runs on as black rock.</summary>
            IslandFlow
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
                FeaturePlace.Channel => ChannelChunks(),
                FeaturePlace.IslandFlow => IslandFlowChunks(),
                _ => throw new ArgumentOutOfRangeException(nameof(place))
            }).Distinct().ToArray();
            Assert.That(chunks.Length, Is.InRange(1, 8), $"{place} chunks");
            if (place == FeaturePlace.VolcanoPipe) Assert.IsTrue(chunks.All(c => Count(c, (p, i, _) => p.Voxels[i] == _game.WorldGen.VolcanoDress.Magma) > 0), "every pipe chunk holds the crust's magma");
            return _places[place] = chunks;
        }

        private static int2 ChunkOf(float2 column){
            return (int2)math.floor(column / DensityLayout.ChunkSize);
        }

        /// <summary>The voxels of chunk <paramref name="chunk" /> in the game that <paramref name="keep" /> takes (the chunk, the voxel's index, its height over the ground).</summary>
        private int Count(int2 chunk, Func<DensityProbeResult, int, int, bool> keep){
            using DensityProbeResult p = DensityProbe.Run<ShippedNoiseGraphCode>(_shipped, _game.WorldGen, chunk * DensityLayout.ChunkSize);
            int n = 0;
            for (int c = 0; c < DensityLayout.ChunkSize * DensityLayout.ChunkSize; c++)
            for (int y = 0; y < ChunkHeight; y++)
                if (keep(p, c * ChunkHeight + y, y - p.Heightmap[c]))
                    n++;
            return n;
        }

        /// <summary>The columns of <paramref name="chunk" /> whose ground is lava: a lake lies over its ground, so none of its columns count.</summary>
        private int OpenLava(int2 chunk){
            return Count(chunk, (p, i, over) => over == 0 && p.Voxels[i] == _game.WorldGen.Caves.LavaVoxel);
        }

        /// <summary>The chunks round the line from <paramref name="centre" /> along <paramref name="way" />, <paramref name="from" />…<paramref name="to" /> blocks out, with the most open lava.</summary>
        private IEnumerable<int2> LavaChunks(float2 centre, float2 way, float from, float to, int most){
            float2 across = new(-way.y, way.x);
            List<int2> near = new();
            for (float t = from; t <= to; t += 4f)
            for (int s = -48; s <= 48; s += 8)
                near.Add(ChunkOf(centre + way * t + across * s));
            int2[] found = near.Distinct().Select(c => (c, n: OpenLava(c))).Where(p => p.n >= 10).OrderByDescending(p => p.n).Take(most).Select(p => p.c).ToArray();
            Assert.Greater(found.Length, 0, $"open lava outside the lake at {centre}");
            return found;
        }

        private IEnumerable<int2> ChannelChunks(){
            int type = _game.WorldGen.Features.TypeIndex("volcano");
            return FeatureList.Find(_shipped, _game.WorldGen, new int2(-16384), new int2(16383))
                .Where(f => f.Type == type && !f.IsMember && f.Activity == VolcanoShapes.Active).OrderBy(f => math.lengthsq((float2)f.Centre)).Take(2)
                .SelectMany(f => LavaChunks(f.Centre, f.Dir, f.Crater, f.Crater + VolcanoShapes.Band + VolcanoShapes.ChannelLength(f), 4));
        }

        private IEnumerable<int2> IslandFlowChunks(){
            const int wide = 49152, tile = 24576;
            int type = _game.WorldGen.Features.TypeIndex("hotspot");
            List<Feature> shields = new();
            for (int x = -wide; x < wide; x += tile)
            for (int z = -wide; z < wide; z += tile){
                int2 lo = new(x, z), hi = lo + tile - 1;
                shields.AddRange(FeatureList.Find(_shipped, _game.WorldGen, lo, hi).Where(f => f.Type == type && f.ShapeRadius > 0 && math.all(f.Centre >= lo) &&
                    math.all(f.Centre <= hi) && f.Fluid == (byte)LocalFluidKind.Lava && IslandShapes.HasFlow(f)));
            }

            Assert.Greater(shields.Count, 0, "a shield with a flow");
            return shields.OrderBy(f => math.lengthsq((float2)f.Centre)).Take(2).SelectMany(f => {
                float2 way = IslandShapes.FlowDirection(f);
                float rin = f.Crater + IslandShapes.PitBand;
                return LavaChunks(f.Centre, way, f.Crater, rin + IslandShapes.FlowLava(f), 2).Append(ChunkOf(f.Centre + way * (.8f * f.ShapeRadius)));
            });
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
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_VolcanicRows_MsPerChunk([ValueSource(nameof(Classes))] DensityChunkClass c){
            VolcanicRows(DensityFixture.Chunks(c), c.ToString());
        }

        /// <summary>The game's job where the volcanic features stand, with and without them, in turn: what each costs its own chunks (DEC-541).</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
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
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void DensityChunkJob_Run_Game_VolcanicSplit_MsPerChunk([Values(FeaturePlace.Volcano, FeaturePlace.VolcanoPipe, FeaturePlace.Island, FeaturePlace.Channel, FeaturePlace.IslandFlow)] FeaturePlace place){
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
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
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
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void LightJob_Run_Game_VolcanicPlaces_MsPerChunk([Values] FeaturePlace place){
            Downstream((config, volcanic) => MeasureLight(PlaceChunks(place), GameLightTable(), $"LightJob.Run game config, volcanic rows {OnOff(volcanic)} {place} ms/chunk", config));
        }

        /// <summary>The collider meshes where the volcanic features stand, with and without them.</summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void CMeshBuildJob_Run_Game_VolcanicPlaces_MsPerChunk([Values] FeaturePlace place){
            Downstream((config, volcanic) => MeasureColliders(PlaceChunks(place), GameRenderGenData(), $"CMeshBuildJob.Run game config, volcanic rows {OnOff(volcanic)} {place} ms/chunk", config));
        }

        /// <summary>
        ///     The GPU point build (the render mesh) where the volcanic features stand, with and without them; prints the points per
        ///     chunk by layer, their pages in the GPU pool and the runs per column.
        /// </summary>
        [Test]
        [Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
        [Performance]
        public void PointBuild_VolcanicPlaces_MsPerChunk([Values] FeaturePlace place){
            Downstream((config, volcanic) => MeasurePointBuild(PlaceChunks(place), config, $"volcanic rows {OnOff(volcanic)} {place}"));
        }

        private static string OnOff(bool on){
            return on ? "on" : "off";
        }

        /// <summary>Measures without, with, with and without the volcanic rows: both sides' samples lie round the same middle, so a drift hits them alike.</summary>
        private void Downstream(Action<GeneratorConfig, bool> measure){
            GeneratorConfig off = WithoutVolcanicRows();
            try{
                measure(off, false);
                measure(_game, true);
                measure(_game, true);
                measure(off, false);
            }
            finally{
                off.WorldGen.Features.Dispose();
            }
        }
    }
}
