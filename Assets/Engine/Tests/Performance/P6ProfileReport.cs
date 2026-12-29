using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.Performance{
    /// <summary>
    ///     Report tests for P6 of the density chunk job (§10.6: obsidian, deep slate, large veins, geodes, ores and rock
    ///     deposits) on the game config: <see cref="P6Split_Report" /> times every sub-pass and every ore rule alone on
    ///     the voxels it sees in the job; <see cref="P6VoxelHash_Report" /> prints a hash of the generated voxels over a
    ///     fixed chunk set, so a look-neutral change of P6 shows the same hash before and after.
    /// </summary>
    [TestFixture]
    [Explicit("Report: prints values only, run on request")]
    [Category("Report")]
    internal class P6ProfileReport{
        private const int Repeat = 4, Samples = 5;

        private CompiledNoiseGraph _shipped;
        private WorldGenConfig _game;
        private FixtureVoxelIds _ids;
        private DensityTerrainGraph _terrain;

        [OneTimeSetUp]
        public void OneTimeSetUp(){
            GraphCompileResult shipped = ShippedNoiseGraph.Compile();
            if (!shipped.Succeeded) Assert.Fail("The shipped graph does not compile:\n" + string.Join("\n", shipped.Messages));
            _shipped = shipped.Graph;
            Assert.IsTrue(GraphEvaluator.Fits<ShippedNoiseGraphCode>(_shipped), "ShippedNoiseGraphCode is out of date");
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>("Assets/EngineSettings/WorldGenSettings.asset");
            Assert.IsNotNull(settings, "the shipped WorldGenSettings");
            _ids = new FixtureVoxelIds();
            _game = settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
            _game.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _game, _shipped);
            Assert.IsTrue(_game.Caves.Enabled, "the shipped settings carve caves");
            DensityTerrainGraph.TryCreate(_shipped, out _terrain, out _);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown(){
            _shipped?.Dispose();
            _game.Dispose();
        }

        #region Jobs

        /// <summary>The chunk up to the fill (and the bottom layer) with P6 switched off; the voxels P6 starts from.</summary>
        [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Strict)]
        private unsafe struct StartJob : IJob{
            public DensityTerrainGraph Terrain;
            [ReadOnly] public WorldGenConfig WorldGen;
            public int2 Origin;
            public NativeArray<ushort> Voxels;
            public NativeArray<byte> Hard;
            public NativeArray<int> AirFrom;

            public void Execute(){
                DensityWorkCounters counters = default;
                DensityChunkBuffers b = DensityChunkBuffers.Allocate(Terrain.Graph, Allocator.Temp);
                AirFrom[0] = DensityChunk.Run(default(ShippedNoiseGraphCode), Terrain, WorldGen, Origin, DensityChunk.PassFill, Voxels, default, ref b, ref counters);
                if (WorldGen.Layout.HasBoxes) UnsafeUtility.MemCpy(Hard.GetUnsafePtr(), b.Hard, Hard.Length);
                b.Dispose();
            }
        }

        private const int PartCopy = 0, PartObsidian = 1, PartDeepSlate = 2, PartStrata = 3, PartVeins = 4, PartGeodes = 5, PartOres = 6;

        /// <summary>The passes up to the blend plus the copies: what <see cref="PartStrata" />'s time holds besides P6b.</summary>
        private const int PartStrataBase = 7;

        /// <summary>
        ///     <see cref="Repeat" /> times: the source voxels into the work buffer, then one P6 part on them. P6b needs the
        ///     chunk buffers, so its parts first run the passes up to the blend once (<see cref="PartStrataBase" /> times that).
        /// </summary>
        [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Strict)]
        private unsafe struct PartJob : IJob{
            public DensityTerrainGraph Terrain;
            [ReadOnly] public NativeArray<ushort> Source;
            public NativeArray<ushort> Work;
            [ReadOnly] public WorldGenConfig WorldGen;
            [ReadOnly] public NativeArray<byte> Hard;
            public int3 Origin;
            public int TopY, Part, Repeat;

            public void Execute(){
                byte* hard = WorldGen.Layout.HasBoxes ? (byte*)Hard.GetUnsafeReadOnlyPtr() : null;
                bool strata = Part == PartStrata || Part == PartStrataBase;
                DensityChunkBuffers b = default;
                if (strata){
                    DensityWorkCounters counters = default;
                    b = DensityChunkBuffers.Allocate(Terrain.Graph, Allocator.Temp);
                    DensityChunk.Run(default(ShippedNoiseGraphCode), Terrain, WorldGen, Origin.xz, DensityChunk.PassBlend, Work, default, ref b, ref counters);
                }

                for (int r = 0; r < Repeat; r++){
                    UnsafeUtility.MemCpy(Work.GetUnsafePtr(), Source.GetUnsafeReadOnlyPtr(), (long)Source.Length * sizeof(ushort));
                    switch (Part){
                        case PartObsidian: ChunkPasses.PlaceObsidian(Work, WorldGen); break;
                        case PartDeepSlate: ChunkPasses.PlaceDeepSlate(Work, Origin, WorldGen, TopY); break;
                        case PartStrata:
                            if (WorldGen.Layout.HasBoxes && Terrain.Geology.IsCreated){
                                Strata.Run(Work, WorldGen, Origin.xz, ref b, TopY);
                                // DEC-367: the chunk saves the ore-free skin before the ores and restores it after; both count here.
                                Strata.OreFreeSkin skin = Strata.SaveOreFree(Work, WorldGen, ref b, TopY);
                                Strata.RestoreOreFree(Work, ref skin);
                            }

                            break;
                        case PartVeins: ChunkPasses.PlaceLargeVeins(Work, Origin, WorldGen, TopY); break;
                        case PartGeodes: ChunkPasses.PlaceGeodes(Work, Origin, WorldGen, TopY); break;
                        case PartOres: ChunkPasses.PlaceOres(Work, Origin, WorldGen, TopY, hard); break;
                    }
                }

                if (strata) b.Dispose();
            }
        }

        #endregion

        private WorldGenConfig WithoutP6(){
            WorldGenConfig w = _game;
            w.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            w.Caves.LargeVeins = false;
            w.Caves.Geodes = false;
            w.Caves.ObsidianVoxel = 0;
            w.Caves.DeepSlateVoxel = 0;
            w.Strata = StrataConfig.Empty(Allocator.Persistent);
            return w;
        }

        /// <summary>One chunk's state before P6: the voxels, the padded hard biomes and the top layer P6 may touch.</summary>
        private sealed class Start : IDisposable{
            public NativeArray<ushort> Voxels = new(VoxelsPerChunk, Allocator.Persistent);
            public NativeArray<byte> Hard = new(DensityLayout.BiomeSpan * DensityLayout.BiomeSpan, Allocator.Persistent);
            public int TopY;
            public int2 Chunk;

            public void Dispose(){
                Voxels.Dispose();
                Hard.Dispose();
            }
        }

        private Start Generate(int2 chunk, in WorldGenConfig worldGen){
            Start s = new(){ Chunk = chunk };
            using NativeArray<int> airFrom = new(1, Allocator.Persistent);
            new StartJob{ Terrain = _terrain, WorldGen = worldGen, Origin = chunk * ChunkWidth, Voxels = s.Voxels, Hard = s.Hard, AirFrom = airFrom }.Run();
            s.TopY = airFrom[0] - 1;
            return s;
        }

        /// <summary>Median ms of one run of <paramref name="part" /> on <paramref name="source" />, the copy included.</summary>
        private double Time(NativeArray<ushort> source, NativeArray<ushort> work, in WorldGenConfig worldGen, Start s, int part){
            PartJob job = new(){
                Terrain = _terrain, Source = source, Work = work, WorldGen = worldGen, Hard = s.Hard, Origin = new int3(s.Chunk.x * ChunkWidth, 0, s.Chunk.y * ChunkWidth), TopY = s.TopY,
                Part = part, Repeat = Repeat
            };
            job.Run(); // warm-up
            double[] samples = new double[Samples];
            for (int i = 0; i < Samples; i++){
                Stopwatch watch = Stopwatch.StartNew();
                job.Run();
                watch.Stop();
                samples[i] = watch.Elapsed.TotalMilliseconds / Repeat;
            }

            Array.Sort(samples);
            return samples[Samples / 2];
        }

        /// <summary>Runs <paramref name="part" /> once on <paramref name="source" /> into <paramref name="into" />.</summary>
        private void Apply(NativeArray<ushort> source, NativeArray<ushort> into, in WorldGenConfig worldGen, Start s, int part){
            new PartJob{
                Terrain = _terrain, Source = source, Work = into, WorldGen = worldGen, Hard = s.Hard, Origin = new int3(s.Chunk.x * ChunkWidth, 0, s.Chunk.y * ChunkWidth), TopY = s.TopY,
                Part = part, Repeat = 1
            }.Run();
        }

        /// <summary>
        ///     Per class (and over all fixture chunks): the ms per chunk of each P6 part on the voxels it sees in the job
        ///     (obsidian on the fill, deep slate after it, …), the copy subtracted; each ore rule alone on the voxels
        ///     before the ores (as rule 0, so its veins lie elsewhere than in the game but cost the same on average);
        ///     and all ore rules together as in the game, which should match the sum of the rules.
        /// </summary>
        [Test]
        [Timeout(1800000)]
        public void P6Split_Report(){
            WorldGenConfig without = WithoutP6();
            int rules = _game.Caves.Ores.Length;
            string[] parts = { "obsidian", "deep slate", "strata (P6b)", "large veins", "geodes", "ores (all rules)" };
            Dictionary<DensityChunkClass, double[]> partMs = new();
            Dictionary<DensityChunkClass, double[]> ruleMs = new();
            NativeArray<ushort> a = new(VoxelsPerChunk, Allocator.Persistent), b = new(VoxelsPerChunk, Allocator.Persistent), work = new(VoxelsPerChunk, Allocator.Persistent);
            try{
                foreach (DensityChunkClass c in DensityFixture.Classes){
                    double[] p = new double[parts.Length];
                    double[] r = new double[rules];
                    IReadOnlyList<int2> chunks = DensityFixture.Chunks(c);
                    foreach (int2 chunk in chunks){
                        using Start s = Generate(chunk, without);
                        double copy = Time(s.Voxels, work, _game, s, PartCopy);
                        // The chain of states: fill → obsidian → deep slate → strata → veins → geodes → ores.
                        a.CopyFrom(s.Voxels);
                        for (int part = PartObsidian; part <= PartOres; part++){
                            if (part == PartOres)
                                for (int k = 0; k < rules; k++){
                                    WorldGenConfig one = _game;
                                    one.Caves.Ores = _game.Caves.Ores.GetSubArray(k, 1);
                                    r[k] += math.max(0, Time(a, work, one, s, PartOres) - copy);
                                }

                            double baseMs = part == PartStrata ? Time(a, work, _game, s, PartStrataBase) : copy;
                            p[part - 1] += math.max(0, Time(a, work, _game, s, part) - baseMs);
                            Apply(a, b, _game, s, part);
                            (a, b) = (b, a);
                        }
                    }

                    for (int i = 0; i < p.Length; i++) p[i] /= chunks.Count;
                    for (int i = 0; i < r.Length; i++) r[i] /= chunks.Count;
                    partMs[c] = p;
                    ruleMs[c] = r;
                }
            }
            finally{
                a.Dispose();
                b.Dispose();
                work.Dispose();
                without.Caves.Ores.Dispose();
                without.Strata.Dispose();
            }

            DensityChunkClass[] classes = DensityFixture.Classes;
            StringBuilder sb = new();
            sb.Append("P6 split, ms per chunk (median of ").Append(Samples).Append(" × ").Append(Repeat).Append(", copy subtracted)\n");
            sb.Append($"{"part",-44}");
            foreach (DensityChunkClass c in classes) sb.Append($"{c,13}");
            sb.Append($"{"mean",9}\n");

            void Row(string name, Func<DensityChunkClass, double> ms){
                sb.Append($"{name,-44}");
                foreach (DensityChunkClass c in classes) sb.Append($"{ms(c),13:F3}");
                sb.Append($"{classes.Average(ms),9:F3}\n");
            }

            for (int i = 0; i < parts.Length; i++){
                int k = i;
                Row(parts[k], c => partMs[c][k]);
            }

            Row("P6 total (sum of parts)", c => partMs[c].Sum());
            sb.Append("\nore rules alone (as rule 0, on the voxels before the ores):\n");
            for (int k = 0; k < rules; k++){
                OreRuleDef d = _game.Caves.Ores[k];
                int rule = k;
                string name = $"{k,2} {_ids.Name(d.Ore).Replace("std:", "")} {d.Shape} {d.Hosts} y{d.MinY}-{d.MaxY} n{d.VeinsPerCell:0.###} s{d.VeinSize.x}-{d.VeinSize.y}";
                Row(name.Length > 43 ? name.Substring(0, 43) : name, c => ruleMs[c][rule]);
            }

            Row("sum of the rules", c => ruleMs[c].Sum());
            TestContext.WriteLine(sb.ToString());
            UnityEngine.Debug.Log(sb.ToString());
        }

        /// <summary>
        ///     FNV-1a over the voxels of the game config's chunk (P6 included, the bottom layer last) and its air layer, for
        ///     every fixture chunk at the fixture seed and an 8 × 8 block of chunks at three seeds; with the counts of the
        ///     P6 voxels, so the hash covers each of them. A look-neutral change of P6 keeps every hash.
        /// </summary>
        [Test]
        [Timeout(1800000)]
        public void P6VoxelHash_Report(){
            List<(uint Seed, int2 Chunk)> set = DensityFixture.AllChunks().Select(e => (DensityFixture.Seed, e.Chunk)).ToList();
            foreach (uint seed in new[]{ DensityFixture.Seed, 42u, 90210u })
                for (int x = -4; x < 4; x++)
                for (int z = -4; z < 4; z++)
                    set.Add((seed, new int2(x * 3 + 1, z * 3 - 2)));

            HashSet<ushort> p6 = new(){ _game.Caves.ObsidianVoxel, _game.Caves.DeepSlateVoxel, _game.Caves.GeodeOuter, _game.Caves.GeodeMiddle };
            for (int i = 0; i < _game.Caves.GeodeCrystalCount; i++) p6.Add(_game.Caves.GeodeCrystals[i]);
            foreach (OreRuleDef d in _game.Caves.Ores){
                p6.Add(d.Ore);
                p6.Add(d.DeepOre);
            }

            foreach (ushort lime in _game.Caves.LimeOre) p6.Add(lime);

            foreach (LargeVeinDef v in new[]{ _game.Caves.VeinPositive, _game.Caves.VeinNegative }){
                p6.Add(v.Ore);
                p6.Add(v.DeepOre);
                p6.Add(v.Filler);
            }

            p6.Remove(0);
            Dictionary<ushort, long> counts = new();
            StringBuilder sb = new();
            ulong total = 14695981039346656037UL;
            uint lastSeed = 0;
            ulong seedHash = 14695981039346656037UL;
            {
                foreach ((uint seed, int2 chunk) in set){
                    if (seed != lastSeed && lastSeed != 0){
                        sb.Append($"seed {lastSeed}: 0x{seedHash:X16}\n");
                        seedHash = 14695981039346656037UL;
                    }

                    lastSeed = seed;
                    WorldGenConfig w = _game;
                    w.Seed = seed;
                    using Start s = Generate(chunk, w);
                    ulong h = 14695981039346656037UL;
                    for (int i = 0; i < s.Voxels.Length; i++){
                        ushort v = s.Voxels[i];
                        h = (h ^ (byte)v) * 1099511628211UL;
                        h = (h ^ (byte)(v >> 8)) * 1099511628211UL;
                        if (p6.Contains(v)){
                            counts.TryGetValue(v, out long n);
                            counts[v] = n + 1;
                        }
                    }

                    h = (h ^ (uint)s.TopY) * 1099511628211UL;
                    seedHash = (seedHash ^ h) * 1099511628211UL;
                    total = (total ^ h) * 1099511628211UL;
                }
            }

            sb.Append($"seed {lastSeed}: 0x{seedHash:X16}\n");
            sb.Insert(0, $"P6 voxel hash over {set.Count} chunks: 0x{total:X16}\n");
            sb.Append("P6 voxels: ").Append(string.Join(", ", counts.OrderByDescending(kv => kv.Value).Select(kv => $"{_ids.Name(kv.Key).Replace("std:", "")} {kv.Value}"))).Append('\n');
            TestContext.WriteLine(sb.ToString());
            UnityEngine.Debug.Log(sb.ToString());
        }

        /// <summary>The chunks rich in a cave biome of <c>DensityChunkBenchmark</c>: two each of mossy, karst, ice and volcanic.</summary>
        private static readonly int2[] CaveBiomeChunks ={ new(54, -108), new(-72, 36), new(90, -36), new(-18, 72), new(-54, 54), new(-36, 0), new(-36, -36), new(18, -90) };

        /// <summary>
        ///     The parts of the cave dressing (§10.19), ms per chunk of the whole chunk job as steps from the dressing off: the
        ///     pools, terraces and the biome cells round the chunk, then the rock swaps, then the floor, ceiling and wall rows, then the cave decor and
        ///     in it the plants, the speleothems, and the rest (glow-worms, drifts, column fields, ash);
        ///     per class and over the chunks rich in cave biomes.
        /// </summary>
        [Test]
        [Timeout(1800000)]
        public void DressSplit_Report(){
            WorldGenConfig off = _game, pools = _game, swaps = _game, rows = _game, speleothems = _game, plants = _game;
            off.Caves.Dressing = false;
            pools.Caves.SwapRows = new NativeArray<CaveSwapDef>(0, Allocator.Persistent);
            pools.Caves.DressRows = swaps.Caves.DressRows = new NativeArray<CaveDressDef>(0, Allocator.Persistent);
            pools.Caves.Decor.Enabled = swaps.Caves.Decor.Enabled = rows.Caves.Decor.Enabled = false;
            speleothems.Caves.Decor.Plants = new NativeArray<CavePlantDef>(0, Allocator.Persistent);
            plants.Caves.Decor.Speleothems = new NativeArray<CaveSpeleothemDef>(0, Allocator.Persistent);
            foreach (int i in new[]{ 0, 1 }){
                CaveDecorConfig d = i == 0 ? speleothems.Caves.Decor : plants.Caves.Decor;
                d.GlowWorm = d.DriftLayer = d.Column = d.Ash = 0;
                if (i == 0) speleothems.Caves.Decor = d;
                else plants.Caves.Decor = d;
            }

            WorldGenConfig[] steps ={ off, pools, swaps, rows, _game, speleothems, plants };
            StringBuilder sb = new($"cave dressing, ms per chunk (median of {Samples}): off, + pools and terraces, + swaps, + rows, dressing | + decor; speleothems alone, plants alone\n");
            try{
                double[] sum = new double[steps.Length];
                foreach ((string name, IReadOnlyList<int2> chunks) in DensityFixture.Classes.Select(c => (c.ToString(), DensityFixture.Chunks(c))).Append(("CaveBiomes", CaveBiomeChunks))){
                    double[] ms = new double[steps.Length];
                    foreach (int2 chunk in chunks)
                        for (int i = 0; i < steps.Length; i++){
                            Generate(chunk, steps[i]).Dispose(); // warm-up
                            double[] samples = new double[Samples];
                            for (int k = 0; k < Samples; k++){
                                Stopwatch watch = Stopwatch.StartNew();
                                Generate(chunk, steps[i]).Dispose();
                                samples[k] = watch.Elapsed.TotalMilliseconds;
                            }

                            Array.Sort(samples);
                            ms[i] += samples[Samples / 2] / chunks.Count;
                        }

                    if (name != "CaveBiomes")
                        for (int i = 0; i < ms.Length; i++) sum[i] += ms[i] / DensityFixture.Classes.Length;
                    sb.Append($"{name,-14}{ms[0],9:F3}{ms[1] - ms[0],9:F3}{ms[2] - ms[1],9:F3}{ms[3] - ms[2],9:F3}{ms[3] - ms[0],9:F3} |{ms[4] - ms[3],9:F3}{ms[5] - ms[3],9:F3}{ms[6] - ms[3],9:F3}\n");
                }

                sb.Append($"{"class mean",-14}{sum[0],9:F3}{sum[1] - sum[0],9:F3}{sum[2] - sum[1],9:F3}{sum[3] - sum[2],9:F3}{sum[3] - sum[0],9:F3} |{sum[4] - sum[3],9:F3}{sum[5] - sum[3],9:F3}{sum[6] - sum[3],9:F3}\n");
            }
            finally{
                pools.Caves.SwapRows.Dispose();
                pools.Caves.DressRows.Dispose();
                speleothems.Caves.Decor.Plants.Dispose();
                plants.Caves.Decor.Speleothems.Dispose();
            }

            TestContext.WriteLine(sb.ToString());
            UnityEngine.Debug.Log(sb.ToString());
        }

        /// <summary>
        ///     FNV-1a over the voxels of the chunks rich in cave biomes and the eight around each, and of the volcano chunks: a
        ///     look-neutral change of the cave dressing keeps both hashes (<see cref="P6VoxelHash_Report" /> holds few cave biomes).
        /// </summary>
        [Test]
        [Timeout(1800000)]
        public void DressVoxelHash_Report(){
            List<int2> biomes = new();
            foreach (int2 c in CaveBiomeChunks)
                for (int k = 0; k < 9; k++)
                    biomes.Add(c + new int2(k % 3 - 1, k / 3 - 1));
            StringBuilder sb = new();
            foreach ((string name, List<int2> set) in new[]{ ("cave biome", biomes), ("volcano", DensityFixture.VolcanoChunks(_shipped, _game).Select(p => p.Chunk).ToList()) }){
                ulong h = 14695981039346656037UL;
                foreach (int2 chunk in set){
                    using Start s = Generate(chunk, _game);
                    foreach (ushort v in s.Voxels){
                        h = (h ^ (byte)v) * 1099511628211UL;
                        h = (h ^ (byte)(v >> 8)) * 1099511628211UL;
                    }
                }

                sb.Append($"dress voxel hash over {set.Count} {name} chunks: 0x{h:X16}\n");
            }

            TestContext.WriteLine(sb.ToString());
            UnityEngine.Debug.Log(sb.ToString());
        }
    }
}
