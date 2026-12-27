using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     What the caves of WorldGen v2 amount to (§10) over 4096² columns around the origin, seed 1337, with
    ///     the shipped graph and settings: the mask shares (caverns, entrances on land), the carved share of every
    ///     32-block band of the terrain, the cave mouths per km², the water walls, the lava, the voxels per ore and
    ///     deposit, the connectivity of §10.5 (the share of carved voxels in a chunk that belong to a piece
    ///     of at least 1,000 voxels or reach the chunk's side), the runs per column the interval store holds (with and
    ///     without the ores), the carved share per depth tier and per side of the system field, the mouths' median size,
    ///     the gap to the nearest carved voxel (AD-261) and the cave pass's work. Writes <c>Temp/tuning-captures/cave-report.txt</c>. Prints values
    ///     and sets no limits; the placeholders are tuned towards their targets from it (the v2 port of CaveReportTests).
    /// </summary>
    [Category(TestTiers.Report)]
    [Explicit(TestTiers.ReportReason)]
    [Category(TestAreas.Caves)]
    public class DensityCaveReportTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";
        private const int Chunks = 128; // 4096 columns
        private const int Batch = 128;
        private const int H = DensityLayout.Height;
        private const int N = DensityLayout.ChunkSize;
        private const int Bands = H / 32;
        private const int MaxOres = 48;
        private const int MaxRuns = 255;
        private const int PieceMin = 1000;

        // Per-chunk counters.
        private const int CarvedBand = 0;
        private const int TerrainBand = CarvedBand + Bands;
        private const int Lava = TerrainBand + Bands;
        private const int WaterWalls = Lava + 1;
        private const int SideWaterWalls = WaterWalls + 1;
        private const int Flooded = SideWaterWalls + 1;
        private const int Carved = Flooded + 1;
        private const int Connected = Carved + 1;
        private const int Pieces = Connected + 1;
        private const int Ore = Pieces + 1;
        private const int OreBand = Ore + MaxOres;
        private const int OreExposed = OreBand + MaxOres * Bands;
        private const int RunHistogram = OreExposed + MaxOres;
        private const int OreFreeRunHistogram = RunHistogram + MaxRuns + 1;
        private const int TierCarved = OreFreeRunHistogram + MaxRuns + 1;
        private const int TierTerrain = TierCarved + 3;
        private const int Stride = TierTerrain + 3;

        // The gap row (AD-261): windows of WindowChunks² chunks at these chunk offsets on both axes, measured inside
        // GapPadding blocks of padding on a grid of 2 blocks.
        private const int WindowChunks = 18;
        private static readonly int[] WindowStarts ={ 8, 55, 102 };
        private const int GapPadding = 48;
        private const int Coarse = N / 2;
        private const int CoarseY = H / 2;
        private const int MaxGap = 256;

        /// <summary>The depth tier of a voxel (§10.19 rev. 2): 0 the top (30 or less under the column's top), 1 the deep (y 50 or less), 2 between.</summary>
        private static int Tier(int top, int y){
            return top - y <= 30 ? 0 : y <= 50 ? 1 : 2;
        }

        /// <summary>Where a chunk's surface is open, per column.</summary>
        [BurstCompile]
        private struct OpeningJob : IJob{
            [ReadOnly] public NativeArray<byte> Solid;
            [ReadOnly] public NativeArray<ushort> Voxels;
            [ReadOnly] public NativeArray<short> Heightmap;
            public ushort Water;
            public int WaterLevel;

            /// <summary>
            ///     Per column: 1 when its top voxel is carved on land and 2 under the sea, how many voxels in a row are carved
            ///     from the top down (at most 255), and 1 where water lies at the surface.
            /// </summary>
            public NativeArray<byte> Openings;

            [WriteOnly] public NativeArray<byte> Depth, SurfaceWater;

            /// <summary>
            ///     Per open column: how far below the surface the carved voxels connected to it inside this chunk go, at most
            ///     127, plus 128 when they leave the chunk's side <see cref="EntranceDepth" /> or more blocks down.
            /// </summary>
            public NativeArray<byte> Leads;

            public void Execute(){
                for (int c = 0; c < N * N; c++){
                    int top = Heightmap[c], col = c * H, depth = 0, surface = H - 1;
                    Openings[c] = (byte)(top < 0 || top >= H || Solid[col + top] < 2 ? 0 : top >= WaterLevel ? 1 : 2);
                    for (int y = math.min(top, H - 1); y >= 0 && Solid[col + y] >= 2; y--) depth++;
                    Depth[c] = (byte)math.min(depth, 255);
                    while (surface > 0 && Voxels[col + surface] == 0) surface--;
                    SurfaceWater[c] = (byte)(Voxels[col + surface] == Water ? 1 : 0);
                }

                NativeArray<byte> seen = new(N * N * H, Allocator.Temp);
                NativeList<int> stack = new(1024, Allocator.Temp), found = new(64, Allocator.Temp);
                for (int c = 0; c < N * N; c++){
                    if (Openings[c] == 0 || seen[c * H + Heightmap[c]] != 0) continue;
                    found.Clear();
                    int deep = 0, leaves = 0;
                    Visit(c * H + Heightmap[c], ref stack, ref seen);
                    while (stack.Length > 0){
                        int i = stack[^1], q = i / H, y = i % H, u = q / N, v = q % N, down = Heightmap[q] - y;
                        stack.Length--;
                        if (down == 0 && Openings[q] != 0) found.Add(q);
                        deep = math.max(deep, down);
                        if (down >= EntranceDepth && (u == 0 || u == N - 1 || v == 0 || v == N - 1)) leaves = 128;
                        if (y > 0) Visit(i - 1, ref stack, ref seen);
                        if (y < H - 1) Visit(i + 1, ref stack, ref seen);
                        if (u > 0) Visit(i - N * H, ref stack, ref seen);
                        if (u < N - 1) Visit(i + N * H, ref stack, ref seen);
                        if (v > 0) Visit(i - H, ref stack, ref seen);
                        if (v < N - 1) Visit(i + H, ref stack, ref seen);
                    }

                    foreach (int q in found) Leads[q] = (byte)(math.min(deep, 127) + leaves);
                }
            }

            private void Visit(int i, ref NativeList<int> stack, ref NativeArray<byte> seen){
                if (Solid[i] < 2 || seen[i] != 0) return;
                seen[i] = 1;
                stack.Add(i);
            }
        }

        [BurstCompile]
        private struct CaveStatsJob : IJob{
            [ReadOnly] public NativeArray<byte> Solid;
            [ReadOnly] public NativeArray<ushort> Voxels;
            [ReadOnly] public NativeArray<short> Heightmap;
            [ReadOnly] public NativeArray<ushort> OreIds, OreHosts;
            public ushort Water;
            public int WaterLevel;

            /// <summary>The counters (<see cref="Stride" />).</summary>
            public NativeArray<int> Counts;

            /// <summary>The chunk on a grid of 2 blocks ([cy][cz][cx], 1 where a voxel of the cell is carved) and the lowest top of each 2 × 2 columns.</summary>
            public NativeArray<byte> CoarseCarved;

            public NativeArray<short> CoarseTop;

            public void Execute(){
                for (int c = 0; c < N * N; c++){
                    int top = Heightmap[c];
                    int col = c * H;
                    int runs = 0, oreFree = 0;
                    ushort last = ushort.MaxValue, lastFree = ushort.MaxValue;
                    for (int y = 0; y < H; y++){
                        int i = col + y;
                        byte s = Solid[i];
                        ushort v = Voxels[i];
                        if (s != 0){
                            Counts[TerrainBand + y / 32]++;
                            Counts[TierTerrain + Tier(top, y)]++;
                        }

                        if (s >= 2){
                            Counts[TierCarved + Tier(top, y)]++;
                            Counts[CarvedBand + y / 32]++;
                            Counts[Carved]++;
                            if (s == 3) Counts[Lava]++;
                            if (s == 4) Counts[Flooded]++;
                            if (v == 0){
                                // Air carved next to water: over it, or beside it inside the chunk.
                                if (y + 1 < H && Voxels[i + 1] == Water) Counts[WaterWalls]++;
                                int x = c / N, z = c % N;
                                if ((x > 0 && Voxels[i - N * H] == Water) || (x < N - 1 && Voxels[i + N * H] == Water) ||
                                    (z > 0 && Voxels[i - H] == Water) || (z < N - 1 && Voxels[i + H] == Water)) Counts[SideWaterWalls]++;
                            }
                        }

                        ushort free = v;
                        for (int o = 0; o < OreIds.Length; o++){
                            if (v != OreIds[o]) continue;
                            Counts[Ore + o]++;
                            Counts[OreBand + o * Bands + y / 32]++;
                            int ox = c / N, oz = c % N;
                            if ((y > 0 && Voxels[i - 1] == 0) || (y + 1 < H && Voxels[i + 1] == 0) || (ox > 0 && Voxels[i - N * H] == 0) ||
                                (ox < N - 1 && Voxels[i + N * H] == 0) || (oz > 0 && Voxels[i - H] == 0) || (oz < N - 1 && Voxels[i + H] == 0))
                                Counts[OreExposed + o]++;
                            free = OreHosts[o];
                            break;
                        }

                        if (v != last) runs++;
                        if (free != lastFree) oreFree++;
                        last = v;
                        lastFree = free;
                    }

                    Counts[RunHistogram + math.min(runs, MaxRuns)]++;
                    Counts[OreFreeRunHistogram + math.min(oreFree, MaxRuns)]++;
                }

                for (int i = 0; i < CoarseCarved.Length; i++) CoarseCarved[i] = 0;
                for (int c = 0; c < N * N; c++){
                    int x = c / N, z = c % N, col = c * H;
                    for (int y = 0; y < H; y++)
                        if (Solid[col + y] >= 2)
                            CoarseCarved[((y >> 1) * Coarse + (z >> 1)) * Coarse + (x >> 1)] = 1;
                }

                for (int cz = 0; cz < Coarse; cz++)
                for (int cx = 0; cx < Coarse; cx++){
                    int c = 2 * cx * N + 2 * cz;
                    CoarseTop[cz * Coarse + cx] = (short)math.min(math.min(Heightmap[c], Heightmap[c + 1]), math.min(Heightmap[c + N], Heightmap[c + N + 1]));
                }

                // Connectivity: pieces of carved voxels (6-connected) in the chunk; a piece counts when it holds at least
                // PieceMin voxels or reaches the chunk's side.
                NativeArray<byte> seen = new(Solid.Length, Allocator.Temp);
                NativeList<int> stack = new(4096, Allocator.Temp);
                for (int i = 0; i < Solid.Length; i++){
                    if (Solid[i] < 2 || seen[i] != 0) continue;
                    seen[i] = 1;
                    stack.Add(i);
                    int size = 0;
                    bool side = false;
                    while (stack.Length > 0){
                        int j = stack[^1];
                        stack.RemoveAt(stack.Length - 1);
                        size++;
                        int y = j % H, xz = j / H, z = xz % N, x = xz / N;
                        if (x == 0 || z == 0 || x == N - 1 || z == N - 1) side = true;
                        Visit(x > 0, j - N * H, ref stack, ref seen);
                        Visit(x < N - 1, j + N * H, ref stack, ref seen);
                        Visit(z > 0, j - H, ref stack, ref seen);
                        Visit(z < N - 1, j + H, ref stack, ref seen);
                        Visit(y > 0, j - 1, ref stack, ref seen);
                        Visit(y < H - 1, j + 1, ref stack, ref seen);
                    }

                    Counts[Pieces]++;
                    if (side || size >= PieceMin) Counts[Connected] += size;
                }

                seen.Dispose();
                stack.Dispose();
            }

            private void Visit(bool inside, int j, ref NativeList<int> stack, ref NativeArray<byte> seen){
                if (!inside || Solid[j] < 2 || seen[j] != 0) return;
                seen[j] = 1;
                stack.Add(j);
            }
        }

        [Test]
        [Timeout(3600000)]
        public void ShippedDensityCaves_Report(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            Assert.IsTrue(GraphEvaluator.HasGeneratedCode(graph), "Regenerate the shipped graph code (Infinitile > Generate Noise Graph Code).");
            FixtureVoxelIds ids = new();
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            WorldGenConfig config = settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            config.Seed = DensityFixture.Seed;
            ids = DensityFixture.UseShippedSurface(ref config, graph);
            OreRuleDef[] rules = config.Caves.Ores.ToArray();
            // Every ore and deposit, its deep variant and the deep slate; "without the ores" puts back stone (deep slate
            // for a deep ore), so the run histogram shows what the ores and deposits add to the interval store.
            List<(ushort ore, ushort host)> pairs = new();
            ushort deepSlate = config.Caves.DeepSlateVoxel;
            if (deepSlate != 0) pairs.Add((deepSlate, config.Caves.DeepSlateHost));
            foreach (OreRuleDef r in rules){
                pairs.Add((r.Ore, r.Host));
                if (r.DeepOre != 0) pairs.Add((r.DeepOre, deepSlate != 0 ? deepSlate : r.Host));
                if (r.Ore < config.Caves.LimeOre.Length && config.Caves.LimeOre[r.Ore] != 0) pairs.Add((config.Caves.LimeOre[r.Ore], r.Host));
            }

            pairs = pairs.GroupBy(p => p.ore).Select(g => g.First()).Take(MaxOres).ToList();
            ushort[] oreIds = pairs.Select(p => p.ore).ToArray();
            ushort[] oreHosts = pairs.Select(p => p.host).ToArray();
            NativeArray<ushort> oreIdArray = new(oreIds, Allocator.Persistent), oreHostArray = new(oreHosts, Allocator.Persistent);
            const int columns = Chunks * N;
            long[] totals = new long[Stride];
            byte[] openings = new byte[columns * columns], openDepth = new byte[columns * columns], surfaceWater = new byte[columns * columns], leads = new byte[columns * columns];
            long[] biomeColumns = new long[32];
            CaveWorkCounters work = default;
            Assert.IsTrue(DensityTerrainGraph.TryCreate(graph, out DensityTerrainGraph caveTerrain, out string terrainError), terrainError);
            GapWindows gaps = new(CaveCarver.SystemGate.Of(caveTerrain.Graph, caveTerrain.CaveSystemEntry, config.Seed), config.WaterLevel);
            DateTime start = DateTime.Now;
            try{
                for (int b = 0; b < Chunks * Chunks; b += Batch){
                    int count = Math.Min(Batch, Chunks * Chunks - b);
                    DensityProbeResult[] results = new DensityProbeResult[count];
                    NativeArray<DensityWorkCounters>[] counters = new NativeArray<DensityWorkCounters>[count];
                    NativeArray<int>[] counts = new NativeArray<int>[count];
                    NativeArray<byte>[] open = new NativeArray<byte>[count], depth = new NativeArray<byte>[count], wet = new NativeArray<byte>[count], lead = new NativeArray<byte>[count];
                    NativeArray<byte>[] coarse = new NativeArray<byte>[count];
                    NativeArray<short>[] coarseTop = new NativeArray<short>[count];
                    NativeArray<JobHandle> handles = new(count, Allocator.Temp);
                    try{
                        for (int k = 0; k < count; k++){
                            int2 chunk = new((b + k) % Chunks, (b + k) / Chunks);
                            int2 origin = (chunk - Chunks / 2) * N;
                            DensityProbeJob<ShippedNoiseGraphCode> job =
                                DensityProbe.Create<ShippedNoiseGraphCode>(graph, config, origin, DensityChunk.PassFill, out results[k]);
                            counters[k] = job.Counters;
                            counts[k] = new NativeArray<int>(Stride, Allocator.TempJob);
                            open[k] = new NativeArray<byte>(N * N, Allocator.TempJob);
                            depth[k] = new NativeArray<byte>(N * N, Allocator.TempJob);
                            wet[k] = new NativeArray<byte>(N * N, Allocator.TempJob);
                            lead[k] = new NativeArray<byte>(N * N, Allocator.TempJob);
                            coarse[k] = new NativeArray<byte>(Coarse * Coarse * CoarseY, Allocator.TempJob);
                            coarseTop[k] = new NativeArray<short>(Coarse * Coarse, Allocator.TempJob);
                            handles[k] = new CaveStatsJob{
                                Solid = results[k].Solid, Voxels = results[k].Voxels, Heightmap = results[k].Heightmap, OreIds = oreIdArray,
                                OreHosts = oreHostArray, Water = config.WaterVoxel, WaterLevel = config.WaterLevel, Counts = counts[k],
                                CoarseCarved = coarse[k], CoarseTop = coarseTop[k]
                            }.Schedule(new OpeningJob{
                                Solid = results[k].Solid, Voxels = results[k].Voxels, Heightmap = results[k].Heightmap, Water = config.WaterVoxel,
                                WaterLevel = config.WaterLevel, Openings = open[k], Depth = depth[k], SurfaceWater = wet[k], Leads = lead[k]
                            }.Schedule(job.Schedule()));
                        }

                        JobHandle.CompleteAll(handles);
                        for (int k = 0; k < count; k++){
                            int2 chunk = new((b + k) % Chunks, (b + k) / Chunks);
                            for (int i = 0; i < Stride; i++) totals[i] += counts[k][i];
                            for (int x = 0; x < N; x++)
                            for (int z = 0; z < N; z++){
                                int at = (chunk.y * N + z) * columns + chunk.x * N + x;
                                openings[at] = open[k][x * N + z];
                                openDepth[at] = depth[k][x * N + z];
                                surfaceWater[at] = wet[k][x * N + z];
                                leads[at] = lead[k][x * N + z];
                            }

                            work.Add(counters[k][0].Caves);
                            gaps.Add(chunk, coarse[k], coarseTop[k]);
                            if (results[k].Biomes.IsCreated)
                                foreach (byte biome in results[k].Biomes)
                                    if (biome < biomeColumns.Length) biomeColumns[biome]++;
                        }
                    }
                    finally{
                        for (int k = 0; k < count; k++){
                            results[k]?.Dispose();
                            if (counters[k].IsCreated) counters[k].Dispose();
                            if (counts[k].IsCreated) counts[k].Dispose();
                            if (open[k].IsCreated) open[k].Dispose();
                            if (depth[k].IsCreated) depth[k].Dispose();
                            if (wet[k].IsCreated) wet[k].Dispose();
                            if (lead[k].IsCreated) lead[k].Dispose();
                            if (coarse[k].IsCreated) coarse[k].Dispose();
                            if (coarseTop[k].IsCreated) coarseTop[k].Dispose();
                        }

                        handles.Dispose();
                    }

                    gaps.RowDone(b / Chunks);
                }

                StringBuilder s = new();
                CultureInfo inv = CultureInfo.InvariantCulture;
                long chunks = (long)Chunks * Chunks;
                double km2 = columns * (double)columns / 1e6;
                s.AppendLine($"Density cave report, seed {DensityFixture.Seed}, {columns}² columns around the origin ({km2.ToString("F1", inv)} km²), {(DateTime.Now - start).TotalSeconds:F0} s");
                MaskShares(s, inv);
                s.AppendLine("Carved share of the terrain per 32-block band (y from … to):");
                for (int band = 0; band < Bands; band++){
                    long terrain = totals[TerrainBand + band];
                    if (terrain == 0) continue;
                    s.AppendLine($"  {band * 32,3}…{band * 32 + 31,3}: {(100.0 * totals[CarvedBand + band] / terrain).ToString("F2", inv)} % of {terrain} terrain voxels");
                }

                List<(int size, float2 at)> mouthList = new();
                int mouths = Mouths(openings, columns, 4, 1, out int mouthColumns, mouthList);
                s.AppendLine($"Cave mouths (4+ connected land columns with a carved top): {mouths} = {(mouths / km2).ToString("F1", inv)} per km²; {mouthColumns} columns");
                if (mouthList.Count > 0){
                    int[] sizes = mouthList.Select(m => m.size).OrderBy(v => v).ToArray();
                    // The column-weighted median: half of all mouth columns lie in mouths of this size or more (DEC-916).
                    long half = (sizes.Sum(v => (long)v) + 1) / 2, run = 0;
                    int weighted = sizes[^1];
                    for (int i = sizes.Length - 1; i >= 0; i--){
                        run += sizes[i];
                        if (run < half) continue;
                        weighted = sizes[i];
                        break;
                    }

                    s.AppendLine($"  mouth size (columns): median {sizes[sizes.Length / 2]}, p90 {sizes[(int)(sizes.Length * .9)]}, max {sizes[^1]}; " +
                                 $"column-weighted median {weighted}");
                }
                // The largest mouths with a spot above each (preliminary surface + 30) for the shots.
                Largest(s, graph, mouthList, 30f);
                EntrancesRow(s, inv, graph, openings, openDepth, surfaceWater, leads, columns, km2);
                List<(int size, float2 at)> seaList = new();
                int seaMouths = Mouths(openings, columns, 4, 2, out int seaColumns, seaList);
                s.AppendLine($"Seabed openings (4+ connected sea columns with a carved top): {seaMouths} = {(seaMouths / km2).ToString("F1", inv)} per km²; {seaColumns} columns");
                // Under the sea the spot lies a few blocks over the seabed.
                Largest(s, graph, seaList, 6f);
                s.AppendLine($"Carved voxels {totals[Carved]} ({(totals[Carved] / (double)chunks).ToString("F0", inv)} per chunk), lava {totals[Lava]}, flooded {totals[Flooded]} ({(totals[Flooded] / km2).ToString("F0", inv)} per km²: sea caves and floor pools)");
                s.AppendLine($"Rock skin: {work.SkinVoxels} carved voxels back to terrain ({(work.SkinVoxels / km2).ToString("F0", inv)} per km²), ran on {work.SkinChunks} of {chunks} chunks");
                s.AppendLine($"Sea caves: {work.SeaCaves} placements in chunks ({work.SeaCaveCandidates} candidates reached a chunk), {work.SeaCaveVoxels} water voxels ({(work.SeaCaveVoxels / km2).ToString("F0", inv)} per km²)");
                s.AppendLine($"Floor pools: {work.Pools} pools ({work.LargePools} large) = {(work.Pools / km2).ToString("F1", inv)} per km² of {work.PoolCandidates} candidates, {work.PoolVoxels} water voxels ({(work.PoolVoxels / (double)math.max(1L, work.Pools)).ToString("F1", inv)} per pool)");
                s.AppendLine($"Water walls: water voxels over carved air {totals[WaterWalls]} ({(totals[WaterWalls] / km2).ToString("F0", inv)} per km²), carved air beside water {totals[SideWaterWalls]} ({(totals[SideWaterWalls] / km2).ToString("F0", inv)} per km², chunk inside only)");
                string[] tierNames ={ "top (30 or less under the top)", "deep (y 50 or less)", "between" };
                s.AppendLine("Carved share of the terrain per depth tier: " + string.Join(", ", Enumerable.Range(0, 3).Select(i =>
                    $"{tierNames[i]} {(100.0 * totals[TierCarved + i] / math.max(1L, totals[TierTerrain + i])).ToString("F2", inv)} %")));
                gaps.Append(s, inv);
                s.AppendLine($"Connectivity (target ≥ 95 %): {(100.0 * totals[Connected] / math.max(1, totals[Carved])).ToString("F2", inv)} % of the carved voxels in a piece of {PieceMin}+ voxels or at the chunk side; {totals[Pieces]} pieces");
                s.AppendLine("Ore and deposit voxels per km²:");
                for (int o = 0; o < oreIds.Length; o++) s.AppendLine($"  {ids.Name(oreIds[o]),-28} {(totals[Ore + o] / km2).ToString("F0", inv)}");
                AppendOreBands(s, ids, oreIds, totals, km2, inv);
                AppendOreLadder(s, ids, oreIds, totals, km2, inv);
                long allColumns = math.max(1L, biomeColumns.Sum());
                s.AppendLine("Hard biome per column (the gem homes): " + string.Join(", ", Enumerable.Range(0, biomeColumns.Length).Where(b => biomeColumns[b] > 0)
                    .Select(b => $"{(settings.Biomes != null && b < settings.Biomes.Biomes.Count ? settings.Biomes.Biomes[b].name : b.ToString())} {(biomeColumns[b] / (double)allColumns).ToString("P1", inv)}")));
                AppendOreRegions(s, ids, rules, config.Seed, columns, inv);
                AppendRuns(s, "Runs per column (interval store)", totals, RunHistogram, inv);
                AppendRuns(s, "Runs per column without the ores", totals, OreFreeRunHistogram, inv);
                s.AppendLine($"Cave pass per chunk: blocks {(work.Blocks / (double)chunks).ToString("F0", inv)} → after the lattice bounds {(work.BlocksAfterBounds / (double)chunks).ToString("F0", inv)} → evaluated {(work.BlocksEvaluated / (double)chunks).ToString("F0", inv)}, corners {(work.Corners / (double)chunks).ToString("F0", inv)} (terrain corners for the cover {(work.TerrainCorners / (double)chunks).ToString("F0", inv)})");

                AppendCanyons(s, graph, config, chunks, km2, work, inv);
                s.AppendLine(config.Caves.Carver
                    ? $"Cave carver: {(work.CarverCaves / (double)chunks).ToString("F1", inv)} caves replayed per chunk; carved {work.CarverVoxels} voxels ({(work.CarverVoxels / km2).ToString("F0", inv)} per km²)"
                    : "Cave carver: off");
                if (config.Caves.Carver && config.Caves.DeepCarverChance > 0f)
                    s.AppendLine($"Deep carver (DEC-574): {(work.DeepCarverCaves / (double)chunks).ToString("F1", inv)} caves replayed per chunk; carved {work.DeepCarverVoxels} voxels ({(work.DeepCarverVoxels / km2).ToString("F0", inv)} per km²)");

                string text = s.ToString();
                string dir = Path.Combine(Directory.GetCurrentDirectory(), "Temp", "tuning-captures");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "cave-report.txt"), text);
                TestContext.WriteLine(text);
            }
            finally{
                oreIdArray.Dispose();
                oreHostArray.Dispose();
                config.Dispose();
            }
        }

        /// <summary>
        ///     Every ore and deposit per 32-block band (voxels per km², y from … to) and the share of its voxels with an air
        ///     neighbour inside the chunk (open to a cave or the surface).
        /// </summary>
        private static void AppendOreBands(StringBuilder s, FixtureVoxelIds ids, ushort[] oreIds, long[] totals, double km2, CultureInfo inv){
            s.AppendLine("Ore and deposit voxels per km² by 32-block band, and the share next to air:");
            StringBuilder head = new($"  {"",-24}");
            for (int band = 0; band < Bands; band++) head.Append($"{band * 32,9}");
            head.Append("  exposed");
            s.AppendLine(head.ToString());
            for (int o = 0; o < oreIds.Length; o++){
                long total = totals[Ore + o];
                if (total == 0) continue;
                StringBuilder row = new($"  {ids.Name(oreIds[o]),-24}");
                for (int band = 0; band < Bands; band++){
                    long n = totals[OreBand + o * Bands + band];
                    row.Append(n == 0 ? $"{"·",9}" : $"{(n / km2).ToString("F0", inv),9}");
                }

                row.Append($"  {(100.0 * totals[OreExposed + o] / total).ToString("F1", inv),6} %");
                s.AppendLine(row.ToString());
            }
        }

        /// <summary>
        ///     Every ore with its deep variant per 16 × 16 columns (one Minecraft chunk, a quarter of ours), the unit of the
        ///     rarity ladder (§10.6): Stone…Ore and DeepSlate…Ore together, IronBrown with DeepSlateIron.
        /// </summary>
        private static void AppendOreLadder(StringBuilder s, FixtureVoxelIds ids, ushort[] oreIds, long[] totals, double km2, CultureInfo inv){
            Dictionary<string, long> ores = new();
            for (int o = 0; o < oreIds.Length; o++){
                string name = ids.Name(oreIds[o]).Replace("std:", "");
                if (!name.EndsWith("Ore")) continue;
                string ore = name.Replace("DeepSlate", "").Replace("Stone", "").Replace("Brown", "");
                ores.TryGetValue(ore, out long n);
                ores[ore] = n + totals[Ore + o];
            }

            const double perKm2 = 1e6 / 256.0;
            s.AppendLine("Ores per 16×16 columns (stone and deep variant; our chunk holds 4×):");
            foreach (KeyValuePair<string, long> kv in ores.OrderByDescending(kv => kv.Value))
                s.AppendLine($"  {kv.Key,-16} {(kv.Value / km2 / perKm2).ToString("F2", inv),8}");
        }

        /// <summary>
        ///     Every ore region row the rules name (one per salt): its factor over the report's window every 64 blocks, the
        ///     mean, the ends and the land at ≤ 0.7 and ≥ 1.3 of it, so the totals above can be read against the window's luck.
        /// </summary>
        private static void AppendOreRegions(StringBuilder s, FixtureVoxelIds ids, OreRuleDef[] rules, uint seed, int columns, CultureInfo inv){
            HashSet<uint> seen = new();
            s.AppendLine("Ore regions over the window (factor every 64 blocks):");
            foreach (OreRuleDef r in rules){
                if (!r.HasRegion || !seen.Add(r.RegionSalt)) continue;
                List<float> f = new();
                int cells = columns / OreVeins.CellSize;
                for (int x = -cells / 2; x < cells / 2; x += 4)
                for (int z = -cells / 2; z < cells / 2; z += 4)
                    f.Add(OreVeins.RegionFactor(new int2(x, z), r, seed));
                s.AppendLine($"  salt {r.RegionSalt:X8} ({ids.Name(r.Ore)} and its group): mean {f.Average().ToString("F3", inv)}, min {f.Min().ToString("F2", inv)}, " +
                             $"max {f.Max().ToString("F2", inv)}, ≤ 0.7 {(f.Count(v => v <= .7f) / (double)f.Count).ToString("P0", inv)}, " +
                             $"≥ 1.3 {(f.Count(v => v >= 1.3f) / (double)f.Count).ToString("P0", inv)}");
            }
        }

        /// <summary>
        ///     The cave masks every 8 columns of the window, from a copy of the shipped graph with two report outputs (cave_entrance is shipped)
        ///     (the shipped graph does not output its masks; the copy runs on the interpreter).
        /// </summary>
        private static void MaskShares(StringBuilder s, CultureInfo inv){
            string json = ShippedNoiseGraph.LoadJson();
            if (!json.Contains("\"cave_mask_raise\":")){
                s.AppendLine("Masks: none; the density cover and the entrance noise replace the cavern and entrance masks.");
                return;
            }

            const string outputs = "\"outputs\": {";
            json = json.Replace(outputs, outputs + " \"cave_mask\": \"cave_mask_raise\", \"tunnel_open\": \"tunnel_open\",");
            GraphCompileResult compile = GraphCompiler.Compile(json, "cave-report.json");
            if (compile.Graph == null){
                s.AppendLine($"Mask shares: the report copy of the graph does not compile ({compile.Errors.FirstOrDefault()}).");
                return;
            }

            using CompiledNoiseGraph graph = compile.Graph;
            const int step = 8, side = Chunks * N / step;
            float2[] p = new float2[side * side];
            for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++)
                p[j * side + i] = new float2(i * step - Chunks * N / 2, j * step - Chunks * N / 2);
            float[] values = GraphEvaluator.SampleLattice(graph, DensityFixture.Seed, p, out _);
            float At(GraphOutputInfo o, int k){
                return values[o.LatticeValue * p.Length + k];
            }

            GraphOutputInfo surface = graph.Outputs.FirstOrDefault(o => o.Name == GraphOutputs.PreliminarySurface);
            GraphOutputInfo cavern = graph.Outputs.FirstOrDefault(o => o.Name == "cave_mask");
            GraphOutputInfo entrance = graph.Outputs.FirstOrDefault(o => o.Name == "cave_entrance");
            GraphOutputInfo open = graph.Outputs.FirstOrDefault(o => o.Name == "tunnel_open");
            if (surface == null || cavern == null || entrance == null || surface.LatticeValue < 0 || cavern.LatticeValue < 0 ||
                entrance.LatticeValue < 0){
                s.AppendLine("Mask shares: the graph has no cave_mask / cave_entrance outputs.");
                return;
            }

            int caverns = 0, land = 0, entrances = 0, opens = 0;
            for (int k = 0; k < p.Length; k++){
                // The raises are 0 inside the mask and 2 outside it; the edge fades over 0.1 of mask value.
                if (At(cavern, k) < 1f) caverns++;
                if (At(surface, k) < 127f) continue;
                land++;
                if (At(entrance, k) >= 0.5f) entrances++;
                if (open is{ LatticeValue: >= 0 } && At(open, k) >= 0.5f) opens++;
            }

            s.AppendLine($"Masks: caverns {(100.0 * caverns / p.Length).ToString("F1", inv)} % of the area (target about 28; lava fills every carved voxel at y ≤ LavaLevel), " +
                         $"entrances {(100.0 * entrances / math.max(1, land)).ToString("F1", inv)} % of the land (about 3), tunnels open to the surface on " +
                         $"{(100.0 * opens / math.max(1, land)).ToString("F1", inv)} % of the land (slip mask or entrance)");
        }

        /// <summary>
        ///     The canyon row: starts in the area (below the ground or absolute), carved canyon voxels, replays per chunk, and
        ///     the canyons nearest the origin with a spot over the middle of each (preliminary surface + 30).
        /// </summary>
        private static void AppendCanyons(StringBuilder s, CompiledNoiseGraph graph, in WorldGenConfig config, long chunks, double km2, in CaveWorkCounters work,
            CultureInfo inv){
            if (!config.Caves.Canyons){
                s.AppendLine("Canyons: off");
                return;
            }

            // Each start ends before water and is dropped when that leaves it too short, as in the chunks.
            List<(float2 middle, int length, bool ground)> canyons = new();
            int starts = 0, shortened = 0, dropped = 0;
            int minLength = config.Caves.CanyonWaterDistance > 0 ? math.max(1, config.Caves.CanyonMinLength) : 1;
            for (int cz = -Chunks / 2; cz < Chunks / 2; cz++)
            for (int cx = -Chunks / 2; cx < Chunks / 2; cx++){
                if (!CanyonPath.StartOf(new int2(cx, cz), config.Seed, config.Caves, out CanyonPath.Start c)) continue;
                starts++;
                int full = math.min(c.Length, CanyonPath.MaxLength);
                int length = CanyonPath.WaterEnd(graph, c, config.Seed, config.Caves, config.WaterLevel);
                if (length < minLength){
                    dropped++;
                    continue;
                }

                if (length < full) shortened++;
                canyons.Add((CanyonLocator.Middle(c, config.Seed, config.Caves, length), length, c.FromGround));
            }

            int ground = canyons.Count(c => c.ground);
            s.AppendLine($"Canyons: {starts} starts, {dropped} dropped before water, {shortened} shortened; {canyons.Count} canyons = {(canyons.Count / km2).ToString("F1", inv)} per km² " +
                         $"({ground} below the ground, {canyons.Count - ground} absolute), mean length {(canyons.Count > 0 ? canyons.Average(c => c.length) : 0).ToString("F0", inv)}; " +
                         $"carved {work.CanyonVoxels} voxels ({(work.CanyonVoxels / km2).ToString("F0", inv)} per km²); {(work.CanyonStarts / (double)chunks).ToString("F1", inv)} starts replayed per chunk; " +
                         $"chunks: {work.CanyonShortened} shortened and {work.CanyonDropped} dropped of {work.CanyonWaterTests} water tests");
            (float2 middle, int length, bool ground)[] near = canyons.OrderBy(c => math.lengthsq(c.middle)).Take(8).ToArray();
            if (near.Length == 0) return;
            float[] tops = GraphEvaluator.SampleLattice(graph, config.Seed, near.Select(c => c.middle).ToArray(), out _);
            GraphOutputInfo top = graph.Outputs.First(o => o.Name == GraphOutputs.PreliminarySurface);
            s.AppendLine("  nearest the origin: " + string.Join("; ", near.Select((c, k) =>
                $"{c.length} long, {(c.ground ? "ground" : "absolute")}, middle at tp {c.middle.x:F0} {(tops[top.LatticeValue * near.Length + k] + 30f):F0} {c.middle.y:F0}")));
        }

        /// <summary>
        ///     The mouths of the graph variants a script wrote to Temp/cave-shapes/mouths/*.json (one graph each), run by the
        ///     interpreter, so no code has to be regenerated: the mouth and entrance rows and the carved volume on a smaller
        ///     square of chunks round the origin. Writes Temp/cave-shapes/mouths/variants.txt.
        /// </summary>
        [Test]
        [Timeout(3600000)]
        public void MouthVariants_Report(){
            const string dir = "Temp/cave-shapes/mouths";
            const int chunks = 80, columns = chunks * N;
            Assume.That(Directory.Exists(dir), "no variants written");
            FixtureVoxelIds ids = new();
            StringBuilder s = new();
            CultureInfo inv = CultureInfo.InvariantCulture;
            double km2 = columns * (double)columns / 1e6;
            foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f)){
                GraphCompileResult compile = GraphCompiler.Compile(File.ReadAllText(file), file);
                Assert.IsTrue(compile.Succeeded, file + ": " + string.Join("\n", compile.Messages));
                using CompiledNoiseGraph graph = compile.Graph;
                WorldGenConfig config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath)
                    .ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
                config.Seed = DensityFixture.Seed;
                byte[] open = new byte[columns * columns], depth = new byte[columns * columns], water = new byte[columns * columns], leads = new byte[columns * columns];
                long carved = 0;
                DateTime start = DateTime.Now;
                for (int b = 0; b < chunks * chunks; b += Batch){
                    int count = Math.Min(Batch, chunks * chunks - b);
                    DensityProbeResult[] results = new DensityProbeResult[count];
                    NativeArray<DensityWorkCounters>[] counters = new NativeArray<DensityWorkCounters>[count];
                    NativeArray<byte>[] grids = new NativeArray<byte>[4 * count];
                    NativeArray<JobHandle> handles = new(count, Allocator.Temp);
                    for (int k = 0; k < count; k++){
                        int2 origin = (new int2((b + k) % chunks, (b + k) / chunks) - chunks / 2) * N;
                        DensityProbeJob<InterpretedPrograms> job =
                            DensityProbe.Create<InterpretedPrograms>(graph, config, origin, DensityChunk.PassTerrain, out results[k]);
                        counters[k] = job.Counters;
                        for (int g = 0; g < 4; g++) grids[4 * k + g] = new NativeArray<byte>(N * N, Allocator.TempJob);
                        handles[k] = new OpeningJob{
                            Solid = results[k].Solid, Voxels = results[k].Voxels, Heightmap = results[k].Heightmap, Water = config.WaterVoxel,
                            WaterLevel = config.WaterLevel, Openings = grids[4 * k], Depth = grids[4 * k + 1], SurfaceWater = grids[4 * k + 2], Leads = grids[4 * k + 3]
                        }.Schedule(job.Schedule());
                    }

                    JobHandle.CompleteAll(handles);
                    for (int k = 0; k < count; k++){
                        int2 chunk = new((b + k) % chunks, (b + k) / chunks);
                        for (int x = 0; x < N; x++)
                        for (int z = 0; z < N; z++){
                            int at = (chunk.y * N + z) * columns + chunk.x * N + x;
                            open[at] = grids[4 * k][x * N + z];
                            depth[at] = grids[4 * k + 1][x * N + z];
                            water[at] = grids[4 * k + 2][x * N + z];
                            leads[at] = grids[4 * k + 3][x * N + z];
                        }

                        carved += counters[k][0].Caves.CarvedVoxels;
                        for (int g = 0; g < 4; g++) grids[4 * k + g].Dispose();
                        results[k].Dispose();
                        counters[k].Dispose();
                    }

                    handles.Dispose();
                }

                int mouths = Mouths(open, columns, 4, 1, out int mouthColumns);
                s.AppendLine($"== {Path.GetFileNameWithoutExtension(file)}: {graph.InstructionCount} instructions, carved {carved}, {(DateTime.Now - start).TotalSeconds:F0} s; " +
                             $"mouths {(mouths / km2).ToString("F1", inv)} per km², {mouthColumns} columns; " +
                             $"seabed openings {Mouths(open, columns, 4, 2, out int seaColumns)}, {seaColumns} columns");
                EntrancesRow(s, inv, graph, open, depth, water, leads, columns, km2);
                config.Dispose();
            }

            File.WriteAllText(Path.Combine(dir, "variants.txt"), s.ToString());
            TestContext.WriteLine(s.ToString());
        }

        private const int EntranceDepth = 4, WaterReach = 8, LeadsDown = 20, RiverReach = 24;

        /// <summary>
        ///     The mouths a player sees as entrances: pieces with at least 4 columns that are open <see cref="EntranceDepth" />
        ///     or more blocks down, so shallow dents fall out. Their count, sizes and size classes, how many have surface water
        ///     within <see cref="WaterReach" /> blocks, and a spot over a mouth of each class.
        /// </summary>
        private static void EntrancesRow(StringBuilder s, CultureInfo inv, CompiledNoiseGraph graph, byte[] open, byte[] depth, byte[] water, byte[] leads, int side, double km2){
            int[] classes ={ 4, 32, 128, 512, 1024 };
            string[] names ={ "4…31", "32…127", "128…511", "512…1023", "1024+" };
            int[] count = new int[classes.Length], wet = new int[classes.Length], wide = new int[classes.Length];
            List<(int size, float2 at)>[] spots = classes.Select(_ => new List<(int size, float2 at)>()).ToArray();
            List<int> sizes = new(), piece = new();
            int down = 0, onward = 0;
            List<float2> probes = new(), round = new();
            List<int> roundOf = new();
            List<int> probeOf = new();
            bool[] seen = new bool[open.Length];
            Stack<int> stack = new();
            for (int i = 0; i < open.Length; i++){
                if (open[i] != 1 || seen[i]) continue;
                piece.Clear();
                seen[i] = true;
                stack.Push(i);
                while (stack.Count > 0){
                    int j = stack.Pop();
                    piece.Add(j);
                    int x = j % side, z = j / side;
                    foreach (int n in new[]{ x > 0 ? j - 1 : -1, x < side - 1 ? j + 1 : -1, z > 0 ? j - side : -1, z < side - 1 ? j + side : -1 }){
                        if (n < 0 || open[n] != 1 || seen[n]) continue;
                        seen[n] = true;
                        stack.Push(n);
                    }
                }

                if (piece.Count(j => depth[j] >= EntranceDepth) < 4) continue;
                int k = classes.Length - 1;
                while (piece.Count < classes[k]) k--;
                count[k]++;
                sizes.Add(piece.Count);
                spots[k].Add((piece.Count, new float2((float)piece.Average(j => j % side) - side / 2, (float)piece.Average(j => j / side) - side / 2)));
                for (int q = 0; q < piece.Count; q += math.max(1, piece.Count / 12)){
                    probes.Add(new float2(piece[q] % side - side / 2, piece[q] / side - side / 2));
                    probeOf.Add(sizes.Count - 1);
                }

                // Leads down: LeadsDown or more blocks under the surface within the chunks it opens in; the rest may still do so in the next chunk.
                if (piece.Any(j => (leads[j] & 127) >= LeadsDown)) down++;
                else if (piece.Any(j => leads[j] >= 128)) onward++;
                for (int q = 0; q < piece.Count; q += math.max(1, piece.Count / 4))
                for (int a = 0; a < 8; a++){
                    math.sincos(a * math.PI / 4f, out float sin, out float cos);
                    round.Add(math.round(new float2(piece[q] % side - side / 2, piece[q] / side - side / 2) + new float2(cos, sin) * RiverReach));
                    roundOf.Add(sizes.Count - 1);
                }

                // Wide: 5 × 5 columns open somewhere, room to walk in; the rest are cracks.
                if (piece.Any(j => j % side >= 2 && j % side < side - 2 && j / side >= 2 && j / side < side - 2 &&
                                   Enumerable.Range(0, 25).All(o => open[j + o % 5 - 2 + (o / 5 - 2) * side] == 1))) wide[k]++;
                bool atWater = false;
                foreach (int j in piece){
                    int x = j % side, z = j / side;
                    for (int d = 1; d <= WaterReach && !atWater; d++)
                        atWater = (x >= d && water[j - d] != 0) || (x < side - d && water[j + d] != 0) || (z >= d && water[j - d * side] != 0) ||
                                  (z < side - d && water[j + d * side] != 0);
                    if (atWater) break;
                }

                if (atWater) wet[k]++;
            }

            if (sizes.Count == 0) return;
            // Entrances cut into a river's bed or banks: the river output above 0 at one of about 12 of their columns.
            float[] lattice = GraphEvaluator.SampleLattice(graph, DensityFixture.Seed, probes.ToArray(), out _);
            int river = graph.Output(GraphOutputs.River).LatticeValue;
            int atRiver = Enumerable.Range(0, probes.Count).Where(q => lattice[river * probes.Count + q] > 0f).Select(q => probeOf[q]).Distinct().Count();
            lattice = GraphEvaluator.SampleLattice(graph, DensityFixture.Seed, round.ToArray(), out _);
            int nearRiver = Enumerable.Range(0, round.Count).Where(q => lattice[river * round.Count + q] > 0f).Select(q => roundOf[q]).Distinct().Count();
            sizes.Sort();
            long half = (sizes.Sum(v => (long)v) + 1) / 2, run = 0;
            int weighted = sizes[^1];
            for (int i = sizes.Count - 1; i >= 0 && run < half; i--) run += weighted = sizes[i];
            s.AppendLine($"Entrances (mouths with 4+ columns open {EntranceDepth}+ blocks down): {sizes.Count} = {(sizes.Count / km2).ToString("F1", inv)} per km²; size median {sizes[sizes.Count / 2]}, " +
                         $"p90 {sizes[(int)(sizes.Count * .9)]}, max {sizes[^1]}, column-weighted median {weighted}; surface water within {WaterReach} blocks at {wet.Sum()}, in a river's bed or banks {atRiver}, {RiverReach} blocks from one {nearRiver}; " +
                         $"lead {LeadsDown}+ blocks down {down} = {(down / km2).ToString("F1", inv)} per km², leave the chunk before that {onward}; " +
                         $"wide (5 × 5 open) {wide.Sum()} = {(wide.Sum() / km2).ToString("F1", inv)} per km²");
            s.AppendLine("  by size: " + string.Join(", ", Enumerable.Range(0, classes.Length).Select(k => $"{names[k]}: {count[k]} ({wide[k]} wide, {wet[k]} at water)")));
            for (int k = 0; k < classes.Length; k++){
                if (spots[k].Count == 0) continue;
                s.Append($"  {names[k]}");
                Largest(s, graph, spots[k].OrderBy(m => math.lengthsq(m.at)).Take(8).ToList(), 0f);
            }
        }

        /// <summary>The eight largest pieces with a spot <paramref name="over" /> blocks above the preliminary surface at each.</summary>
        private static void Largest(StringBuilder s, CompiledNoiseGraph graph, List<(int size, float2 at)> list, float over){
            (int size, float2 at)[] largest = list.OrderByDescending(m => m.size).Take(8).ToArray();
            if (largest.Length == 0) return;
            float[] tops = GraphEvaluator.SampleLattice(graph, DensityFixture.Seed, largest.Select(m => m.at).ToArray(), out _);
            GraphOutputInfo top = graph.Outputs.First(o => o.Name == GraphOutputs.PreliminarySurface);
            s.AppendLine("  largest: " + string.Join("; ", largest.Select((m, k) =>
                $"{m.size} columns at tp {m.at.x:F0} {(tops[top.LatticeValue * largest.Length + k] + over):F0} {m.at.y:F0}")));
        }

        /// <summary>The 4-connected pieces of at least <paramref name="min" /> opening columns of kind <paramref name="kind" />.</summary>
        private static int Mouths(byte[] open, int side, int min, byte kind, out int total, List<(int size, float2 at)> list = null){
            total = 0;
            int pieces = 0;
            bool[] seen = new bool[open.Length];
            Stack<int> stack = new();
            for (int i = 0; i < open.Length; i++){
                if (open[i] != kind) continue;
                total++;
                if (seen[i]) continue;
                seen[i] = true;
                stack.Push(i);
                int size = 0;
                long sx = 0, sz = 0;
                while (stack.Count > 0){
                    int j = stack.Pop();
                    size++;
                    int x = j % side, z = j / side;
                    sx += x;
                    sz += z;
                    foreach (int n in new[]{ x > 0 ? j - 1 : -1, x < side - 1 ? j + 1 : -1, z > 0 ? j - side : -1, z < side - 1 ? j + side : -1 }){
                        if (n < 0 || open[n] != kind || seen[n]) continue;
                        seen[n] = true;
                        stack.Push(n);
                    }
                }

                if (size < min) continue;
                pieces++;
                // World columns: the window starts at −side / 2 on both axes.
                list?.Add((size, new float2(sx / (float)size - side / 2, sz / (float)size - side / 2)));
            }

            return pieces;
        }

        /// <summary>
        ///     The gap row (AD-261) and the carved share by system field: the chunks of each window on a grid of 2 blocks; once
        ///     a row of windows is complete, a 3D distance transform of the carved cells and, inside the padding, the distance
        ///     of every land cell from y 11 to 4 under its column's top to the nearest carved cell, per depth tier.
        /// </summary>
        private sealed class GapWindows{
            private const int Side = WindowChunks * Coarse;
            private readonly Dictionary<int, (byte[] grid, short[] tops)> _windows = new();
            private readonly long[][] _hist ={ new long[MaxGap + 1], new long[MaxGap + 1], new long[MaxGap + 1] };
            private readonly long[] _systemCells = new long[2], _systemCarved = new long[2];
            private readonly CaveCarver.SystemGate _gate;
            private readonly int _water;
            private int _measured;

            public GapWindows(CaveCarver.SystemGate gate, int water){
                _gate = gate;
                _water = water;
            }

            private static int Window(int c){
                for (int w = 0; w < WindowStarts.Length; w++)
                    if (c >= WindowStarts[w] && c < WindowStarts[w] + WindowChunks)
                        return w;
                return -1;
            }

            public void Add(int2 chunk, NativeArray<byte> coarse, NativeArray<short> tops){
                int wx = Window(chunk.x), wz = Window(chunk.y);
                if (wx < 0 || wz < 0) return;
                int key = wz * WindowStarts.Length + wx;
                if (!_windows.TryGetValue(key, out (byte[] grid, short[] tops) w)){
                    w = (new byte[Side * Side * CoarseY], new short[Side * Side]);
                    _windows[key] = w;
                }

                int ox = (chunk.x - WindowStarts[wx]) * Coarse, oz = (chunk.y - WindowStarts[wz]) * Coarse;
                for (int cy = 0; cy < CoarseY; cy++)
                for (int cz = 0; cz < Coarse; cz++)
                for (int cx = 0; cx < Coarse; cx++)
                    w.grid[(cy * Side + oz + cz) * Side + ox + cx] = coarse[(cy * Coarse + cz) * Coarse + cx];
                for (int cz = 0; cz < Coarse; cz++)
                for (int cx = 0; cx < Coarse; cx++)
                    w.tops[(oz + cz) * Side + ox + cx] = tops[cz * Coarse + cx];
            }

            /// <summary>After chunk row <paramref name="row" />: measures and drops the windows whose last row it was.</summary>
            public void RowDone(int row){
                int wz = Window(row);
                if (wz < 0 || row != WindowStarts[wz] + WindowChunks - 1) return;
                for (int wx = 0; wx < WindowStarts.Length; wx++){
                    int key = wz * WindowStarts.Length + wx;
                    if (!_windows.TryGetValue(key, out (byte[] grid, short[] tops) w)) continue;
                    Measure(w.grid, w.tops, new int2(WindowStarts[wx], WindowStarts[wz]) * N - Chunks / 2 * N);
                    _windows.Remove(key);
                }
            }

            private void Measure(byte[] grid, short[] tops, int2 origin){
                const int pad = GapPadding / 2;
                NativeArray<float> f = new(grid.Length, Allocator.Persistent);
                try{
                    for (int i = 0; i < grid.Length; i++) f[i] = grid[i] != 0 ? 0f : EdtPass.Far;
                    // Along x, z, then y: the squared distance in cells.
                    new EdtPass{ F = f, Length = Side, Step = 1, Inner = Side, InnerStride = Side, OuterStride = Side * Side }.Schedule(Side * CoarseY, 16).Complete();
                    new EdtPass{ F = f, Length = Side, Step = Side, Inner = Side, InnerStride = 1, OuterStride = Side * Side }.Schedule(Side * CoarseY, 16).Complete();
                    new EdtPass{ F = f, Length = CoarseY, Step = Side * Side, Inner = Side, InnerStride = 1, OuterStride = Side }.Schedule(Side * Side, 16).Complete();
                    for (int z = pad; z < Side - pad; z++)
                    for (int x = pad; x < Side - pad; x++){
                        int top = tops[z * Side + x];
                        if (top < _water) continue;
                        _measured++;
                        for (int cy = 6; 2 * cy + 1 <= top - 4 && cy < CoarseY; cy++){
                            int i = (cy * Side + z) * Side + x;
                            int gap = (int)math.min(MaxGap, math.round(2f * math.sqrt(f[i])));
                            _hist[Tier(top, 2 * cy)][gap]++;
                            if (_gate.On == 0 || ((x | z | cy) & 3) != 0) continue;
                            int side = _gate.System(new float3(origin.x + 2 * x + 1, 2 * cy + 1, origin.y + 2 * z + 1)) >= CaveCarver.SystemStart ? 1 : 0;
                            _systemCells[side]++;
                            if (grid[i] != 0) _systemCarved[side]++;
                        }
                    }
                }
                finally{
                    f.Dispose();
                }
            }

            public void Append(StringBuilder s, CultureInfo inv){
                string Row(long[] h){
                    long all = h.Sum();
                    if (all == 0) return "none";
                    string P(double q){
                        long need = (long)Math.Ceiling(q * all), seen = 0;
                        for (int g = 0; g <= MaxGap; g++){
                            seen += h[g];
                            if (seen >= need) return g == MaxGap ? $"{MaxGap}+" : g.ToString(inv);
                        }

                        return "?";
                    }

                    return $"p50 {P(.5)}, p95 {P(.95)}, p99 {P(.99)}, max {P(1)}";
                }

                long[] total = new long[MaxGap + 1];
                for (int g = 0; g <= MaxGap; g++) total[g] = _hist[0][g] + _hist[1][g] + _hist[2][g];
                s.AppendLine($"Gap to the nearest carved voxel in blocks (AD-261, target p99 ≤ 48; {WindowStarts.Length * WindowStarts.Length} windows, {_measured} land columns of 2 × 2, " +
                             $"y 11 to 4 under the top, grid 2): all {Row(total)}; top tier {Row(_hist[0])}; deep tier {Row(_hist[1])}; between {Row(_hist[2])}");
                if (_gate.On != 0)
                    s.AppendLine($"Carved share by system field (cells every 8 blocks in the gap windows): S < {CaveCarver.SystemStart.ToString(inv)} " +
                                 $"{(100.0 * _systemCarved[0] / math.max(1L, _systemCells[0])).ToString("F2", inv)} % of {_systemCells[0]}, S ≥ {CaveCarver.SystemStart.ToString(inv)} " +
                                 $"{(100.0 * _systemCarved[1] / math.max(1L, _systemCells[1])).ToString("F2", inv)} % of {_systemCells[1]}");
                else s.AppendLine("Carved share by system field: the graph has no cave systems.");
            }
        }

        /// <summary>
        ///     One pass of the exact squared distance transform (Felzenszwalb and Huttenlocher) along lines of
        ///     <see cref="Length" /> cells <see cref="Step" /> apart; line l starts at (l / Inner) · OuterStride + (l % Inner) · InnerStride.
        /// </summary>
        [BurstCompile]
        private unsafe struct EdtPass : IJobParallelFor{
            public const float Far = 1e12f;
            private const int MaxLength = 512;

            [NativeDisableParallelForRestriction] public NativeArray<float> F;
            public int Length, Step, Inner, InnerStride, OuterStride;

            public void Execute(int line){
                int start = line / Inner * OuterStride + line % Inner * InnerStride;
                double* f = stackalloc double[MaxLength];
                double* z = stackalloc double[MaxLength + 1];
                int* v = stackalloc int[MaxLength];
                for (int i = 0; i < Length; i++) f[i] = F[start + i * Step];
                int k = 0;
                v[0] = 0;
                z[0] = double.NegativeInfinity;
                z[1] = double.PositiveInfinity;
                for (int q = 1; q < Length; q++){
                    double s = (f[q] + (double)q * q - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
                    while (s <= z[k]){
                        k--;
                        s = (f[q] + (double)q * q - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
                    }

                    k++;
                    v[k] = q;
                    z[k] = s;
                    z[k + 1] = double.PositiveInfinity;
                }

                k = 0;
                for (int q = 0; q < Length; q++){
                    while (z[k + 1] < q) k++;
                    double d = q - v[k];
                    F[start + q * Step] = (float)math.min(Far, d * d + f[v[k]]);
                }
            }
        }

        private static void AppendRuns(StringBuilder s, string label, long[] totals, int at, CultureInfo inv){
            long all = 0;
            for (int r = 0; r <= MaxRuns; r++) all += totals[at + r];
            string Percentile(double q){
                long need = (long)Math.Ceiling(q * all), seen = 0;
                for (int r = 0; r <= MaxRuns; r++){
                    seen += totals[at + r];
                    if (seen >= need) return r.ToString(inv);
                }

                return MaxRuns.ToString(inv);
            }

            int max = 0;
            for (int r = 0; r <= MaxRuns; r++)
                if (totals[at + r] > 0)
                    max = r;
            s.AppendLine($"{label}: p50 {Percentile(.5)}, p90 {Percentile(.9)}, p99 {Percentile(.99)}, p99.9 {Percentile(.999)}, max {max}{(max == MaxRuns ? "+" : "")}");
        }
    }
}
