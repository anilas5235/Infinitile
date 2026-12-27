using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The rock skin of WorldGen v2 (§10.17) on the shipped graph and settings: every carved air voxel closer than its
    ///     skin width to terrain water goes back to terrain and no other voxel changes, against a brute-force reference that
    ///     reads the water from the chunk and its eight neighbour chunks' own terrain, so the ring outside the chunk is
    ///     exact on every seam.
    /// </summary>
    [Category(TestAreas.Caves)]
    public class DensityWaterSkinTests{
        private const int Height = DensityLayout.Height;
        private const int Size = DensityLayout.ChunkSize;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            FixtureVoxelIds ids = new();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _worldGen, _graph);
            Assert.IsTrue(_worldGen.Caves.Enabled, "the shipped settings carve caves");
            Assert.Greater(_worldGen.Caves.WaterSkin.y, 0f, "the shipped settings keep a rock skin");
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        private static int Index(int x, int y, int z){
            return (x * Size + z) * Height + y;
        }

        /// <summary>
        ///     Ocean and coast chunks of the benchmark fixture, the Desert lake over a canyon, the Forest canyon near the sea
        ///     level, the Savanna canyon by a river, and two chunks whose caves come near water of a neighbour chunk, as block origins.
        /// </summary>
        private static IEnumerable<int2> TestChunks(){
            return new[]{ DensityChunkClass.Ocean, DensityChunkClass.Coast, DensityChunkClass.CoastalCliff }
                .SelectMany(c => DensityFixture.Chunks(c).Take(2)).Select(c => c * Size)
                .Concat(new[]{ new int2(1504, -768), new int2(1536, -768), new int2(192, 32), new int2(1376, 192), new int2(-1120, -1216), new int2(1248, -960) });
        }

        /// <summary>The shipped settings without the aquifer and the sea caves, with or without the skin.</summary>
        private WorldGenConfig Config(bool skin){
            WorldGenConfig w = _worldGen;
            w.Caves.Aquifers = false;
            w.Caves.SeaCaves = false;
            w.Caves.FloorPools = false;
            if (!skin) w.Caves.WaterSkin = float2.zero;
            return w;
        }

        /// <summary>The shipped skin (0), a narrow one and the widest the pass reaches.</summary>
        [Test]
        public void Skin_EqualsTheReference([Values(0, 2, WaterSkinPass.MaxReach)] int widest){
            WorldGenConfig on = Config(true), off = Config(false);
            if (widest > 0) on.Caves.WaterSkin = new float2(widest * .5f, widest);
            float2 skin = on.Caves.WaterSkin;
            int reach = (int)math.ceil(skin.y), water = math.clamp(on.WaterLevel, 0, Height), lavaLevel = on.Caves.LavaLevel;
            int side = Size + 2 * reach;
            // The columns within the reach, nearest first, so the search stops where a column alone is farther than the best water.
            List<int2> beside = new();
            for (int dx = -reach; dx <= reach; dx++)
            for (int dz = -reach; dz <= reach; dz++)
                if (dx * dx + dz * dz < reach * reach)
                    beside.Add(new int2(dx, dz));
            beside.Sort((a, b) => math.lengthsq(a).CompareTo(math.lengthsq(b)));

            List<string> failures = new();
            long carvedNearWater = 0, reverted = 0, fromRing = 0, counted = 0;
            foreach (int2 origin in TestChunks()){
                using ProbeMap around = Probes.Map(_graph, off, Enumerable.Range(0, 9).Select(k => origin + new int2(k / 3 - 1, k % 3 - 1) * Size), DensityChunk.PassTerrain);
                using DensityProbeResult after = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                DensityProbeResult before = around[origin];
                counted += after.Counters.Caves.SkinVoxels;
                // Over the chunk and the reach around it, from each owner's own terrain class: how far over or under a voxel the nearest terrain water of its column is.
                int rows = water + reach;
                int[] toWet = new int[side * side * rows];
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++){
                    DensityProbeResult src = around[origin + new int2(dx, dz) * Size];
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++){
                        int gx = dx * Size + x + reach, gz = dz * Size + z + reach;
                        if (gx < 0 || gx >= side || gz < 0 || gz >= side) continue;
                        int column = (gx * side + gz) * rows, last = -2 * Height;
                        for (int y = 0; y < rows; y++){
                            if (y < water && src.Solid[Index(x, y, z)] == 0) last = y;
                            toWet[column + y] = y - last;
                        }

                        last = 3 * Height;
                        for (int y = rows - 1; y >= 0; y--){
                            if (toWet[column + y] == 0) last = y;
                            toWet[column + y] = math.min(toWet[column + y], last - y);
                        }
                    }
                }

                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 0; y < Height; y++){
                    int i = Index(x, y, z);
                    byte expected = before.Solid[i];
                    if (expected == 2 && y > lavaLevel && y < water + reach){
                        int best = int.MaxValue;
                        int2 nearest = default;
                        foreach (int2 o in beside){
                            int across = o.x * o.x + o.y * o.y;
                            if (across >= best) break;
                            int up = toWet[((x + o.x + reach) * side + z + o.y + reach) * rows + y], distance = across + up * up;
                            if (distance >= best || distance >= reach * reach) continue;
                            best = distance;
                            nearest = new int2(x, z) + o;
                        }

                        if (best != int.MaxValue){
                            carvedNearWater++;
                            float w = WaterSkinPass.Width(new int3(origin.x + x, y, origin.y + z), on.Seed, skin);
                            if (best < w * w){
                                expected = 1;
                                reverted++;
                                if (nearest.x < 0 || nearest.x >= Size || nearest.y < 0 || nearest.y >= Size) fromRing++;
                            }
                        }
                    }

                    if (after.Solid[i] != expected && failures.Count < 50)
                        failures.Add($"chunk {origin} ({x}, {y}, {z}): class {after.Solid[i]}, the reference gives {expected} (before the skin {before.Solid[i]})");
                }
            }

            TestContext.WriteLine($"skin {skin.x}…{skin.y}: {carvedNearWater} carved voxels within the reach of water, {reverted} back to terrain " +
                                  $"({fromRing} by water outside their chunk), counter {counted}");
            Assert.IsEmpty(failures, string.Join("\n", failures.Take(12)));
            Assert.AreEqual(reverted, counted, "the counter counts the voxels the skin turned back");
            Assert.Greater(reverted, 0, "the chunks hold carved voxels near water");
            Assert.Greater(fromRing, 0, "some voxels are decided by water in a neighbour chunk");
        }

        /// <summary>
        ///     The distances to the water (<see cref="WaterSkinPass.Distances" />) on random grids, for every reach: along y as two
        ///     walks per grid column give them, then along z over every pair of columns; the columns it calls dry have no water within the reach.
        /// </summary>
        [Test]
        public unsafe void Distances_EqualTheWalks(){
            const int side = WaterSkinPass.GridSide, rows = WaterSkinPass.GridRows, margin = WaterSkinPass.MaxReach;
            using NativeArray<byte> water = new(side * side * rows, Allocator.Persistent), walked = new(side * side * rows, Allocator.Persistent),
                dist = new(side * Size * rows, Allocator.Persistent), wet = new(side * side, Allocator.Persistent), near = new(side * Size, Allocator.Persistent);
            byte* grid = (byte*)water.GetUnsafePtr(), y1 = (byte*)walked.GetUnsafePtr(), d2 = (byte*)dist.GetUnsafePtr(), isWet = (byte*)wet.GetUnsafePtr(),
                isNear = (byte*)near.GetUnsafePtr();
            int dryColumns = 0, wetColumns = 0;
            for (int reach = 1; reach <= WaterSkinPass.MaxReach; reach++)
            for (int seed = 0; seed < 3; seed++){
                System.Random rng = new(100 * reach + seed);
                int cap = reach + 1;
                UnsafeUtility.MemClear(grid, water.Length);
                for (int gx = margin - reach; gx < side - margin + reach; gx++)
                for (int gz = margin - reach; gz < side - margin + reach; gz++){
                    // Most columns dry, in patches; some hold single voxels, some a body of water.
                    if ((gx / 13 + gz / 17 + seed) % 2 == 0 || rng.Next(3) != 0) continue;
                    byte* cell = grid + (gx * side + gz) * rows;
                    for (int n = rng.Next(1, 4); n > 0; n--) cell[rng.Next(rows)] = 1;
                    int from = rng.Next(rows), to = math.min(rows, from + rng.Next(0, 30));
                    for (int r = from; r < to; r++) cell[r] = 1;
                }

                for (int c = 0; c < side * side; c++){
                    byte* cell = grid + c * rows, walk = y1 + c * rows;
                    int d = cap;
                    for (int r = 0; r < rows; r++) walk[r] = (byte)(d = cell[r] != 0 ? 0 : math.min(d + 1, cap));
                    d = cap;
                    for (int r = rows - 1; r >= 0; r--){
                        d = math.min(d + 1, walk[r]);
                        walk[r] = (byte)(d * d);
                    }
                }

                WaterSkinPass.Distances(reach, grid, d2, isWet, isNear);
                for (int gx = margin - reach; gx < side - margin + reach; gx++)
                for (int z = 0; z < Size; z++){
                    bool dry = isNear[gx * Size + z] == 0;
                    if (dry) dryColumns++;
                    else wetColumns++;
                    for (int r = 0; r < rows; r++){
                        int expected = cap * cap;
                        for (int dz = -reach; dz <= reach; dz++) expected = math.min(expected, y1[(gx * side + z + margin + dz) * rows + r] + dz * dz);
                        int actual = dry ? cap * cap : d2[(gx * Size + z) * rows + r];
                        if (actual != expected) Assert.Fail($"reach {reach}, seed {seed}, column ({gx}, {z}), row {r}: {actual}, expected {expected}{(dry ? " (called dry)" : "")}");
                    }
                }
            }

            Assert.Greater(dryColumns, 0, "some columns have no water near");
            Assert.Greater(wetColumns, 0, "some columns have");
        }

        /// <summary>The skin width stays within the setting's range and varies over it.</summary>
        [Test]
        public void Width_StaysInItsRangeAndVaries(){
            float2 skin = _worldGen.Caves.WaterSkin;
            float lo = float.MaxValue, hi = float.MinValue;
            for (int x = -64; x < 64; x += 3)
            for (int y = 40; y < 140; y += 3)
            for (int z = -64; z < 64; z += 3){
                float w = WaterSkinPass.Width(new int3(x, y, z), _worldGen.Seed, skin);
                lo = math.min(lo, w);
                hi = math.max(hi, w);
            }

            TestContext.WriteLine($"skin {skin.x}…{skin.y}: widths {lo:F2}…{hi:F2}");
            Assert.GreaterOrEqual(lo, skin.x);
            Assert.LessOrEqual(hi, skin.y);
            Assert.Greater(hi - lo, .6f * (skin.y - skin.x), "the width varies over most of its range");
        }

        #region Sea caves

        /// <summary>
        ///     The sea caves nearest the origin (§10.17): each floods terrain under sea columns in its entrance chunk, opens
        ///     to the sea, holds no water beside carved air or terrain air above the sea, keeps every carved air voxel at
        ///     least the smallest skin away, and two chunks that overlap by half a chunk agree on every shared voxel.
        /// </summary>
        [Test]
        [SlowTest]
        public void SeaCaves_FloodUnderTheSeaApartFromTheCaves(){
            WorldGenConfig w = _worldGen;
            Assume.That(w.Caves.SeaCaves, "the shipped settings have sea caves");
            w.Caves.FloorPools = false;
            int water = math.clamp(w.WaterLevel, 0, Height);
            float minSkin = w.Caves.WaterSkin.x;
            List<Engine.Scripts.WorldGen.Biomes.LocatedColumn> places = new();
            Assert.IsTrue(SeaCavePath.Find(_graph, w, int2.zero, 3, places), "sea caves within 2048 blocks of the origin");
            List<string> failures = new();
            long flooded = 0, open = 0, caves = 0;
            foreach (Engine.Scripts.WorldGen.Biomes.LocatedColumn place in places){
                int2 origin = (int2)math.floor((float2)place.At / Size) * Size;
                using DensityProbeResult a = DensityProbe.Run(_graph, w, origin, DensityChunk.PassTerrain);
                using DensityProbeResult b = DensityProbe.Run(_graph, w, origin + new int2(Size / 2, 0), DensityChunk.PassTerrain);
                caves += a.Counters.Caves.SeaCaves;
                List<int3> water4 = new(), air = new();
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 0; y < Height; y++){
                    byte s = a.Solid[Index(x, y, z)];
                    if (s == 2) air.Add(new int3(x, y, z));
                    if (s != CavePass.Flooded) continue;
                    water4.Add(new int3(x, y, z));
                    if (y >= water || a.Heightmap[x * Size + z] >= water - 1)
                        failures.Add($"chunk {origin} ({x}, {y}, {z}): flooded outside a sea column below the water level");
                    foreach (int3 d in new[]{ new int3(0, 1, 0), new int3(0, -1, 0), new int3(1, 0, 0), new int3(-1, 0, 0), new int3(0, 0, 1), new int3(0, 0, -1) }){
                        int3 q = new int3(x, y, z) + d;
                        if (q.x < 0 || q.x >= Size || q.z < 0 || q.z >= Size || q.y < 0 || q.y >= Height) continue;
                        byte n = a.Solid[Index(q.x, q.y, q.z)];
                        if (n == 2 || n == 0 && q.y >= water) failures.Add($"chunk {origin} ({x}, {y}, {z}): flooded beside class {n} at y {q.y}");
                        if (n == 0 && q.y < water) open++;
                    }
                }

                flooded += water4.Count;
                foreach (int3 p in air)
                foreach (int3 q in water4)
                    if (math.lengthsq(p - q) < minSkin * minSkin){
                        failures.Add($"chunk {origin}: carved air {p} within {math.sqrt(math.lengthsq(p - q)):F1} of sea cave water {q}");
                        break;
                    }

                for (int x = 0; x < Size / 2; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 0; y < Height; y++){
                    byte sa = a.Solid[Index(x + Size / 2, y, z)], sb = b.Solid[Index(x, y, z)];
                    if (sa != sb) failures.Add($"chunk {origin}, voxel ({x + Size / 2}, {y}, {z}): {sa} from this chunk, {sb} from the shifted one");
                }
            }

            TestContext.WriteLine($"{places.Count} sea caves at {string.Join(", ", places.Select(p => p.At))}: {caves} placed in their chunks, {flooded} flooded voxels, " +
                                  $"{open} faces open to the sea");
            Assert.IsEmpty(failures, string.Join("\n", failures.Take(12)));
            Assert.Greater(flooded, 0, "the entrance chunks hold sea cave water");
            Assert.Greater(open, 0, "the caves open to the sea");
        }

        /// <summary>Candidates: about the chance per region, nodes within the extent, the length and height within the settings.</summary>
        [Test]
        public unsafe void SeaCavePath_StaysWithinItsSettings(){
            CaveConfig caves = _worldGen.Caves;
            int candidates = 0, regions = 0;
            for (int rz = -20; rz < 20; rz++)
            for (int rx = -20; rx < 20; rx++){
                regions++;
                if (!SeaCavePath.Candidate(new int2(rx, rz), _worldGen.Seed, caves, out SeaCavePath.Cave cave)) continue;
                candidates++;
                Assert.That(cave.Count, Is.InRange(3, SeaCavePath.MaxNodes));
                float2 entrance = new(cave.X[0], cave.Z[0]);
                for (int i = 0; i < cave.Count; i++){
                    Assert.LessOrEqual(math.distance(new float2(cave.X[i], cave.Z[i]), entrance) + cave.Rh[i], SeaCavePath.MaxExtent);
                    Assert.That(2f * cave.Rv[i], Is.InRange((float)caves.SeaCaveHeight.x, caves.SeaCaveHeight.y + 1e-4f));
                    Assert.LessOrEqual(cave.Rh[i], SeaCavePath.MaxRadius);
                }

                Assert.Less(cave.Depth[0], cave.Rv[0], "the entrance reaches above the floor");
                for (int i = 1; i < cave.Count; i++) Assert.Greater(cave.Depth[i], cave.Rv[i], "the other nodes lie under the floor");
            }

            double share = candidates / (double)regions;
            TestContext.WriteLine($"{candidates} candidates in {regions} regions ({share:P1}, chance {caves.SeaCaveChance:P0})");
            Assert.That(share, Is.InRange(caves.SeaCaveChance * .7, caves.SeaCaveChance * 1.3));
        }

        #endregion

        /// <summary>
        ///     Floor pools on the benchmark fixture's chunks: they only turn terrain or carved air into water; every pool voxel rests on
        ///     rock or water, has rock or water beside it and carved air or water above it, lies at or above the lowest y
        ///     and away from the chunk's border; each pool fits the size ranges; a chunk shifted by half its width digs the
        ///     same small pools.
        /// </summary>
        [Test]
        public void FloorPools_RestOnRockFlushWithTheFloor(){
            WorldGenConfig on = _worldGen, off = _worldGen;
            Assume.That(on.Caves.FloorPools, "the shipped settings have floor pools");
            off.Caves.FloorPools = false;
            int minY = on.Caves.FloorPoolMinY;
            List<string> failures = new();
            long voxels = 0, counted = 0, candidates = 0, pools = 0, large = 0;
            int widest = 0;
            List<(int width, string spot)> spots = new();
            int2 seamChunk = new(int.MinValue);
            int3[] faces ={ new(0, 1, 0), new(0, -1, 0), new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1) };
            IEnumerable<int2> chunks = System.Enum.GetValues(typeof(DensityChunkClass)).Cast<DensityChunkClass>()
                .SelectMany(c => DensityFixture.Chunks(c)).Select(c => c * Size);
            foreach (int2 origin in chunks){
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                using DensityProbeResult b = DensityProbe.Run(_graph, off, origin, DensityChunk.PassTerrain);
                counted += a.Counters.Caves.PoolVoxels;
                candidates += a.Counters.Caves.PoolCandidates;
                large += a.Counters.Caves.LargePools;
                bool[] pool = new bool[Size * Size * Height];
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 0; y < Height; y++){
                    int i = Index(x, y, z);
                    byte sa = a.Solid[i], sb = b.Solid[i];
                    if (sa == sb) continue;
                    if (sb != 1 && sb != 2 || sa != CavePass.Flooded){
                        failures.Add($"chunk {origin} ({x}, {y}, {z}): class {sb} became {sa}");
                        continue;
                    }

                    pool[i] = true;
                    voxels++;
                    if (y < minY) failures.Add($"chunk {origin} ({x}, {y}, {z}): pool water below y {minY}");
                }

                bool[] seen = new bool[pool.Length];
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 0; y < Height; y++){
                    int i = Index(x, y, z);
                    if (!pool[i]) continue;
                    foreach (int3 d in faces){
                        int3 q = new int3(x, y, z) + d;
                        if (q.x < 0 || q.x >= Size || q.z < 0 || q.z >= Size){
                            failures.Add($"chunk {origin} ({x}, {y}, {z}): pool water on the chunk's border");
                            continue;
                        }

                        byte n = a.Solid[Index(q.x, q.y, q.z)];
                        bool ok = d.y > 0 ? n == 2 || n == CavePass.Flooded : n == 1 || n == CavePass.Flooded;
                        if (!ok) failures.Add($"chunk {origin} ({x}, {y}, {z}): pool water beside class {n} at {d}");
                    }

                    if (seen[i]) continue;
                    // One pool: its connected water, its width in x and z and its depth.
                    Queue<int3> open = new();
                    open.Enqueue(new int3(x, y, z));
                    seen[i] = true;
                    int3 lo = new(x, y, z), hi = lo;
                    while (open.Count > 0){
                        int3 p = open.Dequeue();
                        lo = math.min(lo, p);
                        hi = math.max(hi, p);
                        foreach (int3 d in faces){
                            int3 q = p + d;
                            if (q.x < 0 || q.x >= Size || q.z < 0 || q.z >= Size || q.y < 0 || q.y >= Height) continue;
                            int j = Index(q.x, q.y, q.z);
                            if (!pool[j] || seen[j]) continue;
                            seen[j] = true;
                            open.Enqueue(q);
                        }
                    }

                    int width = math.max(hi.x - lo.x, hi.z - lo.z) + 1, depth = hi.y - lo.y + 1;
                    if (width > FloorPoolPass.LargeWidthMax || depth > FloorPoolPass.LargeDepthMax)
                        failures.Add($"chunk {origin}: pool at {lo} is {width} wide and {depth} deep");
                    pools++;
                    widest = math.max(widest, width);
                    int3 mid = (lo + hi) / 2;
                    spots.Add((width, $"tp {origin.x + mid.x} {hi.y + 3} {origin.y + mid.z} ({width} wide, {depth} deep)"));
                    if (seamChunk.x == int.MinValue && lo.x >= Size / 2) seamChunk = origin;
                }
            }

            if (seamChunk.x != int.MinValue){
                // The small pools' cells are 16 wide, so a chunk shifted by half its width holds the same ones; the large
                // candidate belongs to the chunk itself, so it is off here.
                WorldGenConfig small = on;
                small.Caves.FloorPoolLargeChance = 0f;
                using DensityProbeResult a = DensityProbe.Run(_graph, small, seamChunk, DensityChunk.PassTerrain);
                using DensityProbeResult b = DensityProbe.Run(_graph, small, seamChunk + new int2(Size / 2, 0), DensityChunk.PassTerrain);
                for (int x = 0; x < Size / 2; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 0; y < Height; y++){
                    byte sa = a.Solid[Index(x + Size / 2, y, z)], sb = b.Solid[Index(x, y, z)];
                    if ((sa == CavePass.Flooded) != (sb == CavePass.Flooded))
                        failures.Add($"chunk {seamChunk}, voxel ({x + Size / 2}, {y}, {z}): {sa} from this chunk, {sb} from the shifted one");
                }
            }

            TestContext.WriteLine($"floor pools: {candidates} candidates, {pools} pools ({large} large, widest {widest}), {voxels} water voxels; seam checked at {seamChunk}");
            TestContext.WriteLine("widest pools: " + string.Join("; ", spots.OrderByDescending(s => s.width).Take(8).Select(s => s.spot)));
            Assert.IsEmpty(failures, string.Join("\n", failures.Take(12)));
            Assert.AreEqual(voxels, counted, "the counter matches the pool voxels");
            Assert.Greater(pools, 0, "the fixture's chunks hold floor pools");
            Assert.AreNotEqual(int.MinValue, seamChunk.x, "a pool to check across the seam");
        }

        /// <summary>The ring and the grid fit the largest skin the settings allow.</summary>
        [Test]
        public void Constants_FitTheReach(){
            Assert.GreaterOrEqual(WaterSkinPass.RingCells * DensityLayout.CellXZ, WaterSkinPass.MaxReach, "the ring covers the reach");
            Assert.LessOrEqual(WaterSkinPass.RingCells, DensityLayout.ChunkLatticeOffset, "the ring's corners stay on the padded lattice");
            Assert.LessOrEqual(_worldGen.Caves.WaterSkin.y, WaterSkinPass.MaxReach);
            Assert.AreEqual(8, WaterSkinPass.NoiseSpacing, "the noise uses a shift by 3");
        }
    }
}
