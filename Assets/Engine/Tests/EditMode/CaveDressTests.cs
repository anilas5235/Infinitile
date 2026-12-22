using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The cave dressing (WorldGen v2 §10.19, P6b swaps, P6f rows, the pools per biome and the rimstone terraces): the
    ///     same result whichever chunk computes a voxel, only rock hosts change, new water is closed, and the pool kinds per
    ///     biome. Seed 1337, shipped settings; the chunks rich in a cave biome of <see cref="CaveBiomeTests" />.
    /// </summary>
    public class CaveDressTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        private static readonly (CaveBiome biome, int2 origin)[] Rich ={
            (CaveBiome.Mossy, new int2(1728, -3456)), (CaveBiome.Karst, new int2(2880, -1152)), (CaveBiome.Ice, new int2(-1728, 1728)),
            (CaveBiome.Volcanic, new int2(-1152, -1152))
        };

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _config;
        private FixtureVoxelIds _ids;
        private HashSet<ushort> _dressVoxels, _ores, _swapVoxels, _realOres;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            _graph = compile.Graph;
            _ids = new FixtureVoxelIds();
            _config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath)
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
            _config.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _config, _graph);
            CaveConfig c = _config.Caves;
            Assert.IsTrue(c.Dressing, "the shipped settings dress the caves");
            Assert.Greater(c.DressRows.Length, 0);
            Assert.Greater(c.SwapRows.Length, 0);
            _dressVoxels = new HashSet<ushort>{ c.PoolClay, c.PoolIce, c.RimstoneVoxel, c.SinterVoxel };
            foreach (CaveDressDef d in c.DressRows) _dressVoxels.Add(d.Voxel);
            _swapVoxels = new HashSet<ushort>();
            foreach (CaveSwapDef s in c.SwapRows){
                _dressVoxels.Add(s.Voxel);
                _swapVoxels.Add(s.Voxel);
            }
            _ores = new HashSet<ushort>();
            foreach (OreRuleDef o in c.Ores){
                _ores.Add(o.Ore);
                if (o.DeepOre != 0) _ores.Add(o.DeepOre);
            }

            // The veins' raw blocks come after the swaps like the ores; the ore rules also place blobs of rock (tuff,
            // gravel, diorite and the like), which are no ores for the count.
            _realOres = new HashSet<ushort>();
            for (int id = 1; id < _ids.Count; id++){
                string name = _ids.Name(id);
                if (name == null) continue;
                if (name.StartsWith("std:Raw")) _ores.Add((ushort)id);
                if ((name.StartsWith("std:Raw") || name.EndsWith("Ore")) && _ores.Contains((ushort)id)) _realOres.Add((ushort)id);
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            _config.Dispose();
            _graph?.Dispose();
        }

        private static int Index(int x, int y, int z){
            return (x * N + z) * H + y;
        }

        private static bool Air(byte solid){
            return solid == 0 || solid == 2;
        }

        /// <summary>The shipped config with the dressing off: the world of the slices before.</summary>
        private WorldGenConfig Off(WorldGenConfig cfg){
            cfg.Caves.Dressing = false;
            return cfg;
        }

        /// <summary>No floor pools, mossy pools or terraces: they keep to their chunk, so a shifted window places others.</summary>
        private WorldGenConfig NoPools(){
            WorldGenConfig cfg = _config;
            cfg.Caves.FloorPools = false;
            cfg.Caves.RimstoneChance = 0f;
            cfg.Caves.MossyPoolChance = 0f;
            return cfg;
        }

        /// <summary>
        ///     The dress map of the chunk at <paramref name="origin" />: what the dressing put in place of the voxel the world
        ///     without it has there (0 where nothing changed); <paramref name="world" /> gets the voxels without the dressing.
        /// </summary>
        private ushort[] DressMap(WorldGenConfig on, int2 origin, out ushort[] world){
            using DensityProbeResult a = DensityProbe.Run(_graph, on, origin);
            using DensityProbeResult b = DensityProbe.Run(_graph, Off(on), origin);
            ushort[] map = new ushort[DensityLayout.Voxels];
            world = b.Voxels.ToArray();
            for (int i = 0; i < map.Length; i++)
                if (a.Voxels[i] != b.Voxels[i])
                    map[i] = a.Voxels[i];
            return map;
        }

        /// <summary>
        ///     A chunk and the same world shifted by 8 or 16 voxels: every voxel both windows hold away from their seams and
        ///     edge cell columns gets the same dressing. A seam voxel's dressing in one window is the other window's or less
        ///     (a wall flush with a seam keeps its rock), never another voxel; only a lava shore's obsidian gives way to the other
        ///     rows where the lava lies across the seam.
        /// </summary>
        [Test]
        public void Dressing_IsTheSameWhicheverChunkComputesAVoxel([Values(0, 1, 2, 3)] int rich, [Values(8, 16)] int shift){
            WorldGenConfig cfg = NoPools();
            int2 origin = Rich[rich].origin;
            int differ = 0, compared = 0, dressed = 0, worldMoved = 0, seamLess = 0, seamOther = 0;
            StringBuilder firsts = new();
            foreach (int2 step in new[]{ new int2(shift, 0), new int2(0, shift) }){
                ushort[] a = DressMap(cfg, origin, out ushort[] wa);
                ushort[] b = DressMap(cfg, origin + step, out ushort[] wb);
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int2 p = new int2(x, z), q = p - step;
                    if (math.any(q < 0) || math.any(q >= N)) continue;
                    bool seamA = x == 0 || x == N - 1 || z == 0 || z == N - 1, seamB = q.x == 0 || q.x == N - 1 || q.y == 0 || q.y == N - 1;
                    bool edgeA = x < 4 || x >= N - 4 || z < 4 || z >= N - 4, edgeB = q.x < 4 || q.x >= N - 4 || q.y < 4 || q.y >= N - 4;
                    for (int y = 0; y < H; y++){
                        int i = Index(x, y, z), j = Index(q.x, y, q.y);
                        if (wa[i] != wb[j]){
                            worldMoved++;
                            continue;
                        }

                        if (a[i] != 0) dressed++;
                        if (seamA != seamB){
                            // The seam window's dressing is the other's or none.
                            ushort seam = seamA ? a[i] : b[j], inner = seamA ? b[j] : a[i];
                            // A wall flush with the seam keeps its rock: none, or the rock a swap put there.
                            // A lava shore whose lava lies across the seam keeps its other rows: obsidian only in the inner window.
                            if (seam == 0 && inner != 0 || seam != inner && _swapVoxels.Contains(seam)) seamLess++;
                            else if (inner == _config.Caves.ObsidianVoxel && seam != inner && y <= _config.Caves.LavaLevel + 3) seamLess++;
                            else if (seam != inner && seamOther++ < 8)
                                firsts.AppendLine($"  seam ({origin.x + x}, {y}, {origin.y + z}): {_ids.Name(seam)} at the seam, {_ids.Name(inner)} inside, over {_ids.Name(wa[i])}");
                            continue;
                        }

                        if (seamA || edgeA || edgeB) continue;
                        compared++;
                        if (a[i] == b[j]) continue;
                        if (differ++ < 8)
                            firsts.AppendLine($"  ({origin.x + x}, {y}, {origin.y + z}): {_ids.Name(a[i])} vs {_ids.Name(b[j])} over {_ids.Name(wa[i])}");
                    }
                }
            }

            TestContext.WriteLine($"{Rich[rich].biome} {origin} shift {shift}: {compared} voxels compared, {dressed} dressed, {differ} differ, " +
                                  $"{worldMoved} where the world without dressing moved, seam faces that keep their rock in one window {seamLess}, other {seamOther}\n{firsts}");
            Assert.Greater(dressed, 0, "the chunk is dressed at all");
            Assert.AreEqual(0, differ, firsts.ToString());
            Assert.AreEqual(0, seamOther, "a seam voxel's dressing is the other window's or none\n" + firsts);
        }

        /// <summary>
        ///     The dressing changes only rock hosts into its own voxels (or an ore moved by a swap), keeps the heightmap, and
        ///     without the swaps stays within three voxels of the cave's air or water.
        /// </summary>
        [Test]
        public void Dressing_ChangesOnlyRockHosts_NearTheCaves([Values(0, 1, 2, 3)] int rich, [Values(true, false)] bool swaps){
            WorldGenConfig on = _config;
            NativeArray<CaveSwapDef> none = new(0, Allocator.TempJob);
            if (!swaps) on.Caves.SwapRows = none;
            try{
                int2 origin = Rich[rich].origin;
                using DensityProbeResult a = DensityProbe.Run(_graph, on, origin);
                using DensityProbeResult b = DensityProbe.Run(_graph, Off(on), origin);
                Assert.AreEqual(b.Heightmap.ToArray(), a.Heightmap.ToArray(), "the heightmap stays");
                int changed = 0, wrong = 0, far = 0, solidMoved = 0;
                Dictionary<string, int> into = new();
                StringBuilder firsts = new();
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = 0; y < H; y++){
                    int i = Index(x, y, z);
                    if (a.Solid[i] != b.Solid[i]){
                        solidMoved++;
                        continue;
                    }

                    ushort va = a.Voxels[i], vb = b.Voxels[i];
                    if (va == vb) continue;
                    changed++;
                    string key = $"{_ids.Name(vb)} → {_ids.Name(va)}";
                    into[key] = into.TryGetValue(key, out int n) ? n + 1 : 1;
                    bool fromHost = Host(vb) || _ores.Contains(vb);
                    bool toDress = _dressVoxels.Contains(va) || _ores.Contains(va) || (Host(va) && _ores.Contains(vb));
                    if (!fromHost || !toDress || a.Solid[i] != 1 && a.Solid[i] != 4){
                        if (wrong++ < 8) firsts.AppendLine($"  ({x}, {y}, {z}) class {a.Solid[i]}: {key}");
                        continue;
                    }

                    if (!swaps && !_ores.Contains(va) && !_ores.Contains(vb) && !NearAir(a.Solid, x, y, z, 3)) far++;
                }

                TestContext.WriteLine($"{Rich[rich].biome} {origin} swaps {swaps}: {changed} voxels changed, {wrong} wrong, {far} far from air, " +
                                      $"{solidMoved} voxels of another class (pools, terraces)\n" +
                                      string.Join("\n", into.OrderByDescending(e => e.Value).Take(16).Select(e => $"  {e.Key}: {e.Value}")) + "\n" + firsts);
                Assert.Greater(changed, 0);
                Assert.AreEqual(0, wrong, firsts.ToString());
                Assert.AreEqual(0, far, "rows stay within three voxels of the cave");
            }
            finally{
                none.Dispose();
            }
        }

        private bool Host(ushort id){
            return id < _config.Caves.DressHost.Length && _config.Caves.DressHost[id] != 0;
        }

        private static bool NearAir(NativeArray<byte> solid, int x, int y, int z, int reach){
            for (int dx = -reach; dx <= reach; dx++)
            for (int dz = -reach; dz <= reach; dz++)
            for (int dy = -reach; dy <= reach; dy++){
                int px = x + dx, pz = z + dz, py = y + dy;
                if (px < 0 || px >= N || pz < 0 || pz >= N || py < 0 || py >= H) continue;
                byte s = solid[Index(px, py, pz)];
                if (s >= 2) return true;
            }

            return false;
        }

        /// <summary>
        ///     Water the dressing adds (mossy pools, terraces) is closed below and on its four sides by rock or water, and lies
        ///     inside the chunk; the terraces' rims are rimstone.
        /// </summary>
        [Test]
        public void NewWater_IsClosed_AndInsideTheChunk([Values(0, 1, 2, 3)] int rich){
            long water = 0, open = 0, terraces = 0, basins = 0, pools = 0, poolDress = 0, rims = 0;
            StringBuilder firsts = new();
            int2 origin = Rich[rich].origin;
            for (int k = 0; k < 9; k++){
                int2 at = origin + new int2(k % 3 - 1, k / 3 - 1) * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, Off(_config), at);
                terraces += a.Counters.Caves.Terraces;
                basins += a.Counters.Caves.TerraceBasins;
                rims += a.Counters.Caves.RimVoxels;
                pools += a.Counters.Caves.PoolsMossy;
                poolDress += a.Counters.Caves.PoolDressVoxels;
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = 1; y < H; y++){
                    int i = Index(x, y, z);
                    if (a.Solid[i] != CavePass.Flooded || b.Solid[i] == CavePass.Flooded) continue;
                    water++;
                    bool closed = x > 0 && x < N - 1 && z > 0 && z < N - 1 && !Air(a.Solid[i - 1]) && !Air(a.Solid[Index(x - 1, y, z)]) &&
                                  !Air(a.Solid[Index(x + 1, y, z)]) && !Air(a.Solid[Index(x, y, z - 1)]) && !Air(a.Solid[Index(x, y, z + 1)]);
                    if (closed) continue;
                    if (open++ < 8) firsts.AppendLine($"  ({at.x + x}, {y}, {at.y + z})");
                }
            }

            TestContext.WriteLine($"{Rich[rich].biome} {origin} and its eight neighbours: {water} new water voxels, {open} open, {terraces} terraces " +
                                  $"of {basins} basins, {rims} rim voxels, {pools} mossy pools, {poolDress} pool voxels dressed\n{firsts}");
            Assert.AreEqual(0, open, firsts.ToString());
        }

        /// <summary>No terrace basin and no hot pool fills its bounding box: a rectangle in a cave floor looks built.</summary>
        [Test]
        public void TerraceBasins_AreNoRectangles([Values(1, 3)] int rich){
            WorldGenConfig on = _config, off = Off(_config);
            on.Caves.FloorPools = off.Caves.FloorPools = false; // so every new water voxel is a basin's
            int basins = 0;
            StringBuilder failures = new();
            for (int k = 0; k < 25; k++){
                int2 at = Rich[rich].origin + new int2(k % 5 - 2, k / 5 - 2) * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, on, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, off, at);
                bool[] seen = new bool[N * N * H];
                bool New(int3 p){
                    if (math.any(p.xz < 0) || math.any(p.xz >= N)) return false;
                    int i = Index(p.x, p.y, p.z);
                    return !seen[i] && a.Solid[i] == CavePass.Flooded && b.Solid[i] != CavePass.Flooded;
                }

                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = 1; y < H; y++){
                    int3 start = new(x, y, z);
                    if (!New(start)) continue;
                    Queue<int3> open = new();
                    open.Enqueue(start);
                    seen[Index(x, y, z)] = true;
                    int3 lo = start, hi = start;
                    int size = 0;
                    while (open.Count > 0){
                        int3 p = open.Dequeue();
                        size++;
                        lo = math.min(lo, p);
                        hi = math.max(hi, p);
                        foreach (int3 d in new[]{ new int3(1, 0, 0), new int3(-1, 0, 0), new int3(0, 0, 1), new int3(0, 0, -1) }){
                            if (!New(p + d)) continue;
                            seen[Index(p.x + d.x, p.y, p.z + d.z)] = true;
                            open.Enqueue(p + d);
                        }
                    }

                    basins++;
                    int3 box = hi - lo + 1;
                    if (size == box.x * box.z) failures.AppendLine($"  ({at.x + lo.x}, {lo.y}, {at.y + lo.z}): {box.x} × {box.z}");
                }

                Assert.AreEqual(0, a.Counters.Caves.Pools);
            }

            TestContext.WriteLine($"{Rich[rich].biome}: {basins} basins\n{failures}");
            Assert.Greater(basins, 0);
            Assert.AreEqual(0, failures.Length, failures.ToString());
        }

        /// <summary>A pool rolled 4 wide is seldom the plain 3 × 3 square: it loses corners, never a side.</summary>
        [Test]
        public void SmallPools_AreUneven(){
            int square = 0;
            const int count = 2000;
            for (uint id = 1; id <= count; id++){
                int wet = 0;
                for (int dx = -3; dx <= 3; dx++)
                for (int dz = -3; dz <= 3; dz++){
                    int depth = FloorPoolPass.DepthAt(dx, dz, FloorPoolPass.UnevenRadius, 2, id * 2654435761u, 1337);
                    if (depth == 0) continue;
                    wet++;
                    Assert.LessOrEqual(math.max(math.abs(dx), math.abs(dz)), 1, "no wider than the square it replaces");
                }

                Assert.GreaterOrEqual(wet, 5);
                if (wet == 9) square++;
            }

            Assert.Less(square, count / 10);
        }

        /// <summary>A mossy pool's clay rim has gaps, but no rim column touches the water only over a corner and lies alone.</summary>
        [Test]
        public void ClayRim_HasNoLooseBlocks(){
            int kept = 0, beside = 0;
            for (uint id = 1; id <= 2000; id++){
                FloorPoolPass.Pool pool = new(){ Id = id * 2654435761u, Radius = FloorPoolPass.UnevenRadius, Depth = 2 };
                bool Rim(int dx, int dz) => CaveDressing.ClayRim(pool, dx, dz, 1337);
                bool Wet(int dx, int dz) => pool.DepthAt(dx, dz, 1337) > 0;
                for (int dx = -3; dx <= 3; dx++)
                for (int dz = -3; dz <= 3; dz++){
                    bool side = Wet(dx - 1, dz) || Wet(dx + 1, dz) || Wet(dx, dz - 1) || Wet(dx, dz + 1);
                    if (side && !Wet(dx, dz)) beside++;
                    if (!Rim(dx, dz)) continue;
                    Assert.IsFalse(Wet(dx, dz), "the rim is dry");
                    if (side) kept++;
                    else Assert.IsTrue(Rim(dx - 1, dz) || Rim(dx + 1, dz) || Rim(dx, dz - 1) || Rim(dx, dz + 1), $"pool {id}: ({dx}, {dz}) lies alone");
                }
            }

            Assert.AreEqual(1f - RimstonePass.RimGap, kept / (float)beside, .03f);
        }

        /// <summary>
        ///     The pools per biome round the chunks of each biome: mossy caves hold about twice the pools, shallower, with clay
        ///     beds and rims; an ice pool's water freezes at the top; karst caves hold terraces.
        /// </summary>
        [Test]
        public void Pools_PerBiome(){
            WorldGenConfig fewer = _config;
            fewer.Caves.MossyPoolChance = 0f;
            StringBuilder sb = new();
            CaveWorkCounters[] on = new CaveWorkCounters[Rich.Length], plain = new CaveWorkCounters[Rich.Length];
            for (int r = 0; r < Rich.Length; r++)
                for (int k = 0; k < 25; k++){
                    int2 at = Rich[r].origin + new int2(k % 5 - 2, k / 5 - 2) * N;
                    using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                    using DensityProbeResult b = DensityProbe.Run(_graph, fewer, at);
                    on[r].Add(a.Counters.Caves);
                    plain[r].Add(b.Counters.Caves);
                }

            for (int r = 0; r < Rich.Length; r++)
                sb.AppendLine($"{Rich[r].biome} {Rich[r].origin} 5 × 5 chunks: {on[r]}\n  without the mossy pools: pools mossy {plain[r].PoolsMossy}");
            TestContext.WriteLine(sb.ToString());
            CaveWorkCounters mossy = on[0], karst = on[1], ice = on[2];
            Assert.GreaterOrEqual(mossy.PoolsMossy, 1.6f * plain[0].PoolsMossy, "mossy caves hold about twice the pools");
            Assert.Greater(plain[0].PoolsMossy, 0);
            Assert.Greater(mossy.PoolDressVoxels, 0, "clay under and round the mossy pools");
            Assert.Greater(ice.PoolsIce, 0, "the ice caves hold pools");
            Assert.Greater(ice.PoolDressVoxels, 0, "an ice pool freezes at the top");
            Assert.Greater(karst.Terraces, 0, "the karst caves hold terraces");
            Assert.GreaterOrEqual(karst.TerraceBasins, 2 * karst.Terraces);
        }

        /// <summary>
        ///     The swaps take hosts the ores would use; the ores (and the veins' raw blocks) of the dressed chunks stay within a
        ///     tenth of the world without the dressing (a report as well, per biome).
        /// </summary>
        [Test]
        public void Ores_StayWithinATenth(){
            int on = 0, off = 0;
            StringBuilder sb = new();
            Dictionary<string, int> byOre = new();
            foreach ((CaveBiome biome, int2 origin) in Rich){
                int ownOn = 0, ownOff = 0;
                for (int k = 0; k < 4; k++){
                    int2 at = origin + new int2(k % 2, k / 2) * N;
                    using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                    using DensityProbeResult b = DensityProbe.Run(_graph, Off(_config), at);
                    for (int i = 0; i < DensityLayout.Voxels; i++){
                        if (_realOres.Contains(a.Voxels[i])){
                            ownOn++;
                            string key = $"{biome} {_ids.Name(a.Voxels[i])}";
                            byOre[key] = byOre.TryGetValue(key, out int n) ? n + 1 : 1;
                        }

                        if (_realOres.Contains(b.Voxels[i])){
                            ownOff++;
                            string key = $"{biome} {_ids.Name(b.Voxels[i])}";
                            byOre[key] = byOre.TryGetValue(key, out int n) ? n - 1 : -1;
                        }
                    }
                }

                sb.AppendLine($"{biome} {origin} 2 × 2 chunks: {ownOn} ore voxels with the dressing, {ownOff} without");
                on += ownOn;
                off += ownOff;
            }

            foreach (KeyValuePair<string, int> e in byOre.Where(e => e.Value != 0).OrderByDescending(e => math.abs(e.Value)).Take(24))
                sb.AppendLine($"  {e.Key}: {e.Value:+#;-#}");
            TestContext.WriteLine(sb.ToString());
            Assert.Greater(off, 0);
            Assert.That(on, Is.InRange(off * .9f, off * 1.1f), sb.ToString());
        }
        /// <summary>
        ///     An eye in the open air of the chunk 3…6 over and 4…12 beside <paramref name="target" /> (a world voxel of the
        ///     chunk at <paramref name="at" />) that sees it along air or water; the farthest one.
        /// </summary>
        private static bool Eye(DensityProbeResult p, int2 at, int3 target, out float3 eye, out float yaw, out float pitch){
            eye = default;
            yaw = pitch = 0f;
            float best = -1f;
            float3 to = new float3(target.x - at.x + .5f, target.y + 1.2f, target.z - at.y + .5f);
            for (int up = 3; up <= 6; up++)
            for (int r = 4; r <= 12; r++)
            for (int k = 0; k < 16; k++){
                float a = k * math.PI / 8f;
                float3 e = to + new float3(math.sin(a) * r, up, math.cos(a) * r);
                if (!Open(p, e, false)) continue;
                bool clear = true;
                float length = math.length(to - e);
                for (float t = .5f; t < length - .8f && clear; t += .5f) clear = Open(p, e + (to - e) * (t / length), true);
                if (!clear || length <= best) continue;
                best = length;
                eye = e + new float3(at.x, 0f, at.y);
                float3 d = to - e;
                yaw = (math.degrees(math.atan2(d.x, d.z)) + 360f) % 360f;
                pitch = math.degrees(math.atan2(-d.y, math.length(d.xz)));
            }

            return best > 0f;
        }

        private static bool Open(DensityProbeResult p, float3 local, bool water){
            int3 v = (int3)math.floor(local);
            if (math.any(v.xz < 0) || math.any(v.xz >= N) || v.y < 1 || v.y >= H) return false;
            byte s = p.Solid[Index(v.x, v.y, v.z)];
            return s == 0 || s == 2 || water && s == CavePass.Flooded;
        }

        /// <summary>
        ///     The rock beside a cave's lava, its shore and the foot of the wall over it, is obsidian in every cave biome, also at a chunk's seam where the
        ///     lava lies in the chunk itself.
        /// </summary>
        [Test]
        public void LavaShores_AreObsidian_InEveryCaveBiome(){
            ushort lava = _config.Caves.LavaVoxel, obsidian = _config.Caves.ObsidianVoxel;
            int stone = 0, volcanic = 0, bare = 0;
            StringBuilder firsts = new();
            foreach (int2 at in new[]{ new int2(544, -2880), new int2(1728, 576), new int2(-1824, 1760), new int2(-1760, 1728), new int2(-1760, 1760) }){
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult o = DensityProbe.Run(_graph, Off(_config), at);
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = CavePass.FloorY + 1; y <= _config.Caves.LavaLevel + 1; y++){
                    int i = Index(x, y, z);
                    if (a.Solid[i] != 1 || !Host(o.Voxels[i])) continue;
                    bool shore = false, open = a.Voxels[Index(x, y + 1, z)] == 0;
                    for (int d = 0; d < 4; d++){
                        int nx = x + (d == 0 ? -1 : d == 1 ? 1 : 0), nz = z + (d == 2 ? -1 : d == 3 ? 1 : 0);
                        if (nx < 0 || nz < 0 || nx >= N || nz >= N) continue;
                        shore |= a.Voxels[Index(nx, y, nz)] == lava || a.Voxels[Index(nx, y, nz)] == 0 && a.Voxels[Index(nx, y - 1, nz)] == lava;
                        open |= a.Voxels[Index(nx, y, nz)] == 0;
                    }

                    if (!shore || !open) continue;
                    CaveBiome biome = a.CaveBiomeOf(CaveBiomes.CellOf(new int3(at.x + x, y, at.y + z), _config.Seed));
                    if (biome == CaveBiome.Stone) stone++;
                    if (biome == CaveBiome.Volcanic) volcanic++;
                    if (a.Voxels[i] != obsidian && !_ores.Contains(a.Voxels[i]) && bare++ < 8) firsts.AppendLine($"  ({at.x + x}, {y}, {at.y + z}) {biome}: {_ids.Name(a.Voxels[i])}");
                }
            }

            TestContext.WriteLine($"shore voxels: stone {stone}, volcanic {volcanic}, bare {bare}\n{firsts}");
            Assert.Greater(stone, 0);
            Assert.Greater(volcanic, 0);
            Assert.AreEqual(0, bare, firsts.ToString());
        }

        /// <summary>
        ///     What stands on the lava shores of the volcanic shot spots: per voxel name and cave biome, the solid voxels with
        ///     lava beside them and air above, with the dressing on and the voxel the dressing found there.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void LavaShores_Report(){
            ushort lava = _config.Caves.LavaVoxel;
            StringBuilder sb = new();
            foreach (int2 at in new[]{ new int2(544, -2880), new int2(576, -2880), new int2(544, -2912), new int2(576, -2912), new int2(1728, 576), new int2(1728, 608), new int2(-1824, 1760), new int2(-1760, 1728), new int2(-1632, 1632) }){
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult o = DensityProbe.Run(_graph, Off(_config), at);
                Dictionary<string, int> tally = new();
                int lavaVoxels = 0;
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = 1; y < H - 1; y++){
                    int i = Index(x, y, z);
                    if (a.Voxels[i] == lava) lavaVoxels++;
                    if (a.Voxels[i] == 0 || a.Voxels[i] == lava || a.Voxels[Index(x, y + 1, z)] != 0) continue;
                    bool shore = false;
                    for (int d = 0; d < 4; d++){
                        int nx = x + (d == 0 ? -1 : d == 1 ? 1 : 0), nz = z + (d == 2 ? -1 : d == 3 ? 1 : 0);
                        if (nx >= 0 && nz >= 0 && nx < N && nz < N && a.Voxels[Index(nx, y, nz)] == lava) shore = true;
                    }

                    if (!shore) continue;
                    CaveBiome biome = a.CaveBiomeOf(CaveBiomes.CellOf(new int3(at.x + x, y, at.y + z), _config.Seed));
                    bool seam = x < 2 || z < 2 || x >= N - 2 || z >= N - 2;
                    string key = $"{_ids.Name(a.Voxels[i])} (was {_ids.Name(o.Voxels[i])}, {biome}{(seam ? ", seam" : "")}, host {_config.Caves.DressHost[o.Voxels[i]]}, solid {a.Solid[i]})";
                    tally[key] = tally.TryGetValue(key, out int n) ? n + 1 : 1;
                }

                sb.AppendLine($"chunk {at}: lava voxels {lavaVoxels}, near-lava dressing {a.Counters.Caves.DressNearLava}");
                foreach (KeyValuePair<string, int> kv in tally.OrderByDescending(k => k.Value).Take(12)) sb.AppendLine($"  {kv.Value} x {kv.Key}");
            }

            TestContext.WriteLine(sb.ToString());
        }

        /// <summary>
        ///     The rock that shows a face to air and touches lava (corners too) but is no obsidian, for one lava shore: by voxel,
        ///     cave biome, height, face and distance to the chunk's seam.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void BareShores_Report(){
            ushort lava = _config.Caves.LavaVoxel;
            StringBuilder sb = new();
            foreach (int2 at in new[]{ new int2(-1760, 1728), new int2(-1792, 1728), new int2(-1760, 1760), new int2(-1792, 1760) }){
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult o = DensityProbe.Run(_graph, Off(_config), at);
                Dictionary<string, int> tally = new();
                int shores = 0, good = 0;
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = 1; y <= 20; y++){
                    ushort id = a.Voxels[Index(x, y, z)];
                    if (id == 0 || id == lava || a.Solid[Index(x, y, z)] != 1) continue;
                    bool near = false, side = false;
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++){
                        int nx = x + dx, nz = z + dz;
                        if (nx < 0 || nz < 0 || nx >= N || nz >= N) continue;
                        ushort other = a.Voxels[Index(nx, y + dy, nz)];
                        near |= other == lava;
                        side |= other == 0 && dy == 0 && math.abs(dx) + math.abs(dz) == 1;
                    }

                    bool floor = a.Voxels[Index(x, y + 1, z)] == 0;
                    if (!near || !floor && !side) continue;
                    shores++;
                    if (id == _config.Caves.ObsidianVoxel){
                        good++;
                        continue;
                    }

                    CaveBiome biome = a.CaveBiomeOf(CaveBiomes.CellOf(new int3(at.x + x, y, at.y + z), _config.Seed));
                    int seam = math.min(math.min(x, z), math.min(N - 1 - x, N - 1 - z));
                    ushort was = o.Voxels[Index(x, y, z)];
                    string key = $"{_ids.Name(id)} (was {_ids.Name(was)}, host {_config.Caves.DressHost[was]}) {biome} y {y} {(floor ? "floor" : "wall")} seam {math.min(seam, 2)}";
                    tally[key] = tally.TryGetValue(key, out int n) ? n + 1 : 1;
                }

                sb.AppendLine($"chunk {at}: shores {shores}, obsidian {good}");
                foreach (KeyValuePair<string, int> kv in tally.OrderByDescending(k => k.Value).Take(14)) sb.AppendLine($"  {kv.Value} x {kv.Key}");
            }

            TestContext.WriteLine(sb.ToString());
        }

        /// <summary>
        ///     Cave walls flush with a chunk seam against walls inside a chunk: how many faces still show a rock host. Prints the
        ///     bare seam faces by the face the block over them has, and the first places.
        /// </summary>
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        [Test]
        public void SeamWalls_Report(){
            StringBuilder sb = new();
            foreach (int2 at in new[]{ new int2(2912, -1216), new int2(2944, -1216), Rich[0].origin, Rich[1].origin, Rich[2].origin, Rich[3].origin }){
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, _config, at + new int2(0, N));
                int seam = 0, seamBare = 0, inner = 0, innerBare = 0, underFloor = 0;
                StringBuilder firsts = new();
                for (int x = 1; x < N - 1; x++)
                for (int y = 2; y < H - 2; y++){
                    // Both sides of the seam z = 32, and the same two ways inside chunk a at z = 15 | 16.
                    for (int way = 0; way < 2; way++){
                        int i = way == 0 ? Index(x, y, N - 1) : Index(x, y, 0), o = way == 0 ? Index(x, y, 0) : Index(x, y, N - 1);
                        DensityProbeResult rock = way == 0 ? a : b, air = way == 0 ? b : a;
                        if (rock.Solid[i] == 1 && air.Solid[o] == 2){
                            seam++;
                            if (Host(rock.Voxels[i])){
                                seamBare++;
                                if (rock.Solid[i + 1] != 1 || rock.Solid[i + 2] != 1 || rock.Solid[i + 3] != 1) underFloor++;
                                if (firsts.Length < 700) firsts.Append($" ({at.x + x},{y},{at.y + (way == 0 ? N - 1 : N)} {_ids.Name(rock.Voxels[i])})");
                            }
                        }

                        int p = Index(x, y, 15 + way), q = Index(x, y, 16 - way);
                        if (a.Solid[p] != 1 || a.Solid[q] != 2) continue;
                        inner++;
                        if (Host(a.Voxels[p])) innerBare++;
                    }
                }

                sb.AppendLine($"{at}: seam faces {seam}, bare {seamBare} (within 3 under a floor {underFloor}); inner faces {inner}, bare {innerBare}\n {firsts}");
            }

            TestContext.WriteLine(sb.ToString());
        }

        /// <summary>
        ///     Places for the look: per chunk round the rich chunks, the water the dressing adds (terraces, mossy pools), the ice
        ///     pools' frozen tops and the open water of ice caves, each with its first voxel.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void PoolPlaces_Report(){
            StringBuilder sb = new();
            foreach ((CaveBiome biome, int2 origin) in Rich)
                for (int k = 0; k < 49; k++){
                    int2 at = origin + new int2(k % 7 - 3, k / 7 - 3) * N;
                    using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                    CaveWorkCounters c = a.Counters.Caves;
                    if (c.Terraces == 0 && c.PoolsMossy == 0 && c.PoolsIce == 0 && c.DressNearLava == 0) continue;
                    using DensityProbeResult b = DensityProbe.Run(_graph, Off(_config), at);
                    int water = 0, frozen = 0, obsidian = 0, openIce = 0;
                    int3 firstWater = -1, firstIce = -1, firstObsidian = -1, firstOpenIce = -1;
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++)
                    for (int y = 1; y < H; y++){
                        int i = Index(x, y, z);
                        if (y < H - 1 && a.Solid[i] == CavePass.Flooded && a.Voxels[i + 1] == 0 && a.CaveBiomeOf(CaveBiomes.CellOf(new int3(at.x + x, y, at.y + z), _config.Seed)) == CaveBiome.Ice)
                            if (openIce++ == 0) firstOpenIce = new int3(at.x + x, y, at.y + z);
                        if (a.Solid[i] == CavePass.Flooded && b.Solid[i] != CavePass.Flooded){
                            if (water++ == 0) firstWater = new int3(at.x + x, y, at.y + z);
                        }
                        else if (a.Voxels[i] == _config.Caves.PoolIce && b.Solid[i] == CavePass.Flooded){
                            if (frozen++ == 0) firstIce = new int3(at.x + x, y, at.y + z);
                        }
                        else if (a.Voxels[i] == _config.Caves.ObsidianVoxel && b.Voxels[i] != _config.Caves.ObsidianVoxel)
                            if (obsidian++ == 0) firstObsidian = new int3(at.x + x, y, at.y + z);
                    }

                    sb.AppendLine($"{biome} round {origin}: chunk {at}: terraces {c.Terraces} (sinter {c.SinterTerraces}, {c.TerraceBasins} basins), " +
                                  $"mossy pools {c.PoolsMossy}, ice pools {c.PoolsIce}; new water {water} first {firstWater}, frozen {frozen} first {firstIce}, " +
                                  $"new obsidian {obsidian} first {firstObsidian}, open water in ice cells {openIce} first {firstOpenIce}");
                    foreach (int3 target in new[]{ firstWater, firstIce, firstObsidian, firstOpenIce })
                        if (target.y > 0 && Eye(a, at, target, out float3 eye, out float yaw, out float pitch))
                            sb.AppendLine($"  eye for {target}: [{eye.x}, {eye.y}, {eye.z}] yaw {yaw:F0} pitch {pitch:F0}");
                }

            TestContext.WriteLine(sb.ToString());
        }
    }
}
