using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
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
    [Category(TestAreas.Caves)]
    public class CaveDressTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        private static readonly (CaveBiome biome, int2 origin)[] Rich ={
            (CaveBiome.Mossy, new int2(1728, -3456)), (CaveBiome.Karst, new int2(2880, -1152)), (CaveBiome.Ice, new int2(-1728, 1728)),
            (CaveBiome.Volcanic, new int2(-1152, -1152))
        };

        /// <summary>Chunks with a terrace right beside older water or lava, from <see cref="OpenSides_Report" />; the last two only when <see cref="Crowded" />.</summary>
        private static readonly int2[] BesideWater ={ new(3840, -384), new(-4416, -960), new(-3648, -192) };

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _config;
        private FixtureVoxelIds _ids;
        private HashSet<ushort> _dressVoxels, _ores, _swapVoxels, _realOres, _lavaVoxels;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            _graph = compile.Graph;
            _ids = new FixtureVoxelIds();
            _config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath)
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
            _config.Seed = DensityFixture.Seed;
            // What stands and hangs in the caves has its own tests (CaveDecorTests).
            _config.Caves.Decor.Enabled = false;
            DensityFixture.UseShippedSurface(ref _config, _graph);
            CaveConfig c = _config.Caves;
            Assert.IsTrue(c.Dressing, "the shipped settings dress the caves");
            Assert.Greater(c.DressRows.Length, 0);
            Assert.Greater(c.SwapRows.Length, 0);
            _dressVoxels = new HashSet<ushort>{ c.PoolClay, c.PoolIce, c.RimstoneVoxel, c.SinterVoxel };
            _lavaVoxels = new HashSet<ushort>();
            foreach (CaveDressDef d in c.DressRows){
                _dressVoxels.Add(d.Voxel);
                if (d.NearLava > 0) _lavaVoxels.Add(d.Voxel);
            }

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

            foreach (ushort lime in c.LimeOre)
                if (lime != 0) _ores.Add(lime);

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

        /// <summary>Whether the undressed world has lava within the rows' reach in one of the two windows only (its aquifers hang on the chunk).</summary>
        private bool LavaMoved(ushort[] a, ushort[] b, int2 p, int2 q, int y){
            const int r = CaveDressing.MaxLavaReach;
            ushort lava = _config.Caves.LavaVoxel;
            for (int dx = -r; dx <= r; dx++)
            for (int dz = -r; dz <= r; dz++){
                int2 d = new(dx, dz);
                bool inA = math.all(p + d >= 0) && math.all(p + d < N), inB = math.all(q + d >= 0) && math.all(q + d < N);
                if (!inA && !inB) continue;
                for (int k = math.max(0, y - r); k <= math.min(H - 1, y + r); k++)
                    if ((inA && a[Index(p.x + dx, k, p.y + dz)] == lava) != (inB && b[Index(q.x + dx, k, q.y + dz)] == lava))
                        return true;
            }

            return false;
        }

        /// <summary>
        ///     A chunk and the same world shifted by 8 or 16 voxels: every voxel both windows hold away from their seams and
        ///     edge cell columns gets the same dressing. A seam voxel's dressing in one window is the other window's or less
        ///     (a wall flush with a seam keeps its rock), never another voxel; only the rows near lava give way to the other
        ///     rows where the lava lies across the seam.
        /// </summary>
        [Test]
        public void Dressing_IsTheSameWhicheverChunkComputesAVoxel([Values(0, 1, 2, 3)] int rich, [Values(8, 16)] int shift){
            WorldGenConfig cfg = NoPools();
            int2 origin = Rich[rich].origin;
            int differ = 0, compared = 0, dressed = 0, worldMoved = 0, seamLess = 0, seamOther = 0, lavaMoved = 0;
            StringBuilder firsts = new();
            foreach (int2 step in new[]{ new int2(shift, 0), new int2(0, shift) }){
                ushort[] a = DressMap(cfg, origin, out ushort[] wa);
                ushort[] b = DressMap(cfg, origin + step, out ushort[] wb);
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int2 p = new int2(x, z), q = p - step;
                    if (math.any(q < 0) || math.any(q >= N)) continue;
                    bool seamA = x == 0 || x == N - 1 || z == 0 || z == N - 1, seamB = q.x == 0 || q.x == N - 1 || q.y == 0 || q.y == N - 1;
                    const int edge = CaveDressing.MaxLavaReach;
                    bool edgeA = x < edge || x >= N - edge || z < edge || z >= N - edge, edgeB = q.x < edge || q.x >= N - edge || q.y < edge || q.y >= N - edge;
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
                            // A lava shore whose lava lies across the seam keeps its other rows.
                            if (seam == 0 && inner != 0 || seam != inner && _swapVoxels.Contains(seam)) seamLess++;
                            else if (_lavaVoxels.Contains(inner) && seam != inner && y <= _config.Caves.AquiferLavaMaxLevel + CaveDressing.MaxLavaReach) seamLess++;
                            else if (seam != inner && LavaMoved(wa, wb, p, q, y)) lavaMoved++;
                            else if (seam != inner && seamOther++ < 8)
                                firsts.AppendLine($"  seam ({origin.x + x}, {y}, {origin.y + z}): {_ids.Name(seam)} at the seam, {_ids.Name(inner)} inside, over {_ids.Name(wa[i])}");
                            continue;
                        }

                        if (seamA || edgeA || edgeB) continue;
                        compared++;
                        if (a[i] == b[j]) continue;
                        if (LavaMoved(wa, wb, p, q, y)){
                            lavaMoved++;
                            continue;
                        }

                        if (differ++ < 8)
                            firsts.AppendLine($"  ({origin.x + x}, {y}, {origin.y + z}): {_ids.Name(a[i])} vs {_ids.Name(b[j])} over {_ids.Name(wa[i])}");
                    }
                }
            }

            TestContext.WriteLine($"{Rich[rich].biome} {origin} shift {shift}: {compared} voxels compared, {dressed} dressed, {differ} differ, " +
                                  $"{worldMoved} where the world without dressing moved, {lavaMoved} beside lava that moved, seam faces that keep their rock in one window {seamLess}, other {seamOther}\n{firsts}");
            Assert.Greater(dressed, 0, "the chunk is dressed at all");
            Assert.AreEqual(0, differ, firsts.ToString());
            Assert.LessOrEqual(lavaMoved, dressed / 100, "few voxels lie beside lava that moved");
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
            Assert.Greater(water, 0, "no new water to look at");
            Assert.AreEqual(0, open, firsts.ToString());
        }

        /// <summary>
        ///     The sides the terraces open: every water or lava voxel with air beside or below it (water with lava, too) that the
        ///     world without the terraces does not have so, and cut rock beside the open sky. Chunk-local, a voxel per side.
        /// </summary>
        private static int Opened(DensityProbeResult with, DensityProbeResult without, int2 at, List<int3> where){
            int open = 0;
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++)
            for (int y = 1; y < H; y++){
                int i = Index(x, y, z);
                byte s = with.Solid[i];
                bool fluid = s == CavePass.Flooded || s == 3, cut = s == 2 && without.Solid[i] == 1;
                if (!fluid && !cut) continue;
                for (int d = 0; d < 5; d++){
                    int nx = x + (d == 0 ? -1 : d == 1 ? 1 : 0), nz = z + (d == 2 ? -1 : d == 3 ? 1 : 0), ny = d == 4 ? y - 1 : y;
                    if (nx < 0 || nz < 0 || nx >= N || nz >= N) continue;
                    int j = Index(nx, ny, nz);
                    byte n = with.Solid[j];
                    bool leak = cut ? n == 0 && d < 4 : Air(n) || n != s && n >= 3;
                    if (!leak || without.Solid[i] == s && without.Solid[j] == n) continue;
                    open++;
                    where?.Add(new int3(at.x + x, y, at.y + z));
                }
            }

            return open;
        }

        /// <summary>The shipped config with a pool and a terrace candidate in every cell, so they meet far more often.</summary>
        private WorldGenConfig Crowded(){
            WorldGenConfig cfg = _config;
            cfg.Caves.RimstoneChance = cfg.Caves.FloorPoolChance = cfg.Caves.FloorPoolLargeChance = cfg.Caves.MossyPoolChance = 1f;
            return cfg;
        }

        /// <summary>
        ///     Chunks where a terrace lies beside older water or lava: no basin cuts away the rock that holds the fluid beside
        ///     it, neither at its own level nor over it.
        /// </summary>
        [Test]
        public void Terraces_OpenNoOldWater([Values(false, true)] bool crowded){
            WorldGenConfig full = crowded ? Crowded() : _config, bare = full;
            bare.Caves.RimstoneChance = 0f;
            List<int3> where = new();
            foreach (int2 at in BesideWater){
                using DensityProbeResult a = DensityProbe.Run(_graph, full, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, bare, at);
                Opened(a, b, at, where);
            }

            Assert.IsEmpty(where, string.Join(" ", where.Take(12)));
        }

        /// <summary>The terraces' rims and the sinter crust take rock and the lenses in it, never an ore or a geode's crystal.</summary>
        [Test]
        public void Rims_LeaveOresAndCrystals([Values(1, 3)] int rich){
            WorldGenConfig full = Crowded(), bare = full;
            bare.Caves.RimstoneChance = 0f;
            HashSet<ushort> crystals = Crystals();
            ushort rim = _config.Caves.RimstoneVoxel, sinter = _config.Caves.SinterVoxel;
            long rims = 0;
            Dictionary<string, int> from = new();
            StringBuilder wrong = new();
            for (int k = 0; k < 49; k++){
                int2 at = Rich[rich].origin + new int2(k % 7 - 3, k / 7 - 3) * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, full, at);
                if (a.Counters.Caves.Terraces == 0) continue;
                rims += a.Counters.Caves.RimVoxels;
                using DensityProbeResult b = DensityProbe.Run(_graph, bare, at);
                for (int i = 0; i < DensityLayout.Voxels; i++){
                    ushort was = b.Voxels[i];
                    if (a.Voxels[i] == was || a.Voxels[i] != rim && a.Voxels[i] != sinter) continue;
                    string name = was == 0 ? "air" : _ids.Name(was);
                    from[name] = from.TryGetValue(name, out int n) ? n + 1 : 1;
                    if (_realOres.Contains(was) || crystals.Contains(was)) wrong.AppendLine($"  {name} at ({at.x + i / H / N}, {i % H}, {at.y + i / H % N})");
                }
            }

            TestContext.WriteLine($"{Rich[rich].biome}: {rims} rim voxels, from " + string.Join(", ", from.OrderByDescending(e => e.Value).Select(e => $"{e.Key} {e.Value}")));
            Assert.Greater(rims, 0);
            Assert.AreEqual(0, wrong.Length, wrong.ToString());
        }

        private HashSet<ushort> Crystals(){
            HashSet<ushort> crystals = new();
            for (int k = 0; k < _config.Caves.GeodeCrystalCount; k++) crystals.Add(_config.Caves.GeodeCrystals[k]);
            return crystals;
        }

        /// <summary>
        ///     With the chance at a half and the factor at 2, every geode there can be stands in the volcanic caves and
        ///     about half of them elsewhere, as without the factor.
        /// </summary>
        [Test]
        public void Geodes_AreTwiceAsCommon_InVolcanicCaves(){
            WorldGenConfig all = _config;
            all.Caves.GeodeChance = 1f;
            all.Caves.VolcanicGeodeFactor = 1f;
            WorldGenConfig half = all, twice = all;
            half.Caves.GeodeChance = twice.Caves.GeodeChance = .5f;
            twice.Caves.VolcanicGeodeFactor = 2f;
            HashSet<ushort> crystals = Crystals();
            // [volcanic or not]: the crystals of every possible geode, and those of them the half and the doubled chance keep.
            float3x2 n = default;
            float3 deep = default;
            for (int k = 0; k < 49; k++){
                int2 at = Rich[3].origin + new int2(k % 7 - 3, k / 7 - 3) * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, all, at), h = DensityProbe.Run(_graph, half, at), t = DensityProbe.Run(_graph, twice, at);
                for (int i = 0; i < DensityLayout.Voxels; i++){
                    if (!crystals.Contains(a.Voxels[i])) continue;
                    int3 p = new(at.x + i / H / N, i % H, at.y + i / H % N);
                    // A geode counts by its origin's cell, up to 16 blocks away, so at the edge of a volcanic region a crystal's own cell can differ.
                    int volcanic = 0;
                    int3 cell = CaveBiomes.CellOf(p, _config.Seed);
                    for (int d = 0; d < 27; d++)
                        if (a.CaveBiomeOf(math.clamp(cell + new int3(d % 3 - 1, d / 3 % 3 - 1, d / 9 - 1), new int3((at.x >> 3) - 1, 0, (at.y >> 3) - 1), new int3((at.x >> 3) + 4, CaveBiomes.CellsY - 1, (at.y >> 3) + 4))) == CaveBiome.Volcanic)
                            volcanic++;
                    float3 one = new(1f, h.Voxels[i] == a.Voxels[i] ? 1f : 0f, t.Voxels[i] == a.Voxels[i] ? 1f : 0f);
                    n[a.CaveBiomeOf(cell) == CaveBiome.Volcanic ? 1 : 0] += one;
                    if (volcanic == 27) deep += one;
                }
            }

            float2 other = n[0].yz / n[0].x, inside = n[1].yz / n[1].x;
            TestContext.WriteLine($"volcanic {n[1].x} crystals, kept {inside.x:P0} at a half, {inside.y:P0} doubled; elsewhere {n[0].x}, {other.x:P0} and {other.y:P0}; " +
                                  $"well inside a volcanic region {deep.x}, {deep.z} kept doubled");
            Assert.Greater(n[1].x, 1000f);
            Assert.Greater(n[0].x, 1000f);
            Assert.That(inside.x, Is.InRange(.2f, .7f));
            Assert.That(other.x, Is.InRange(.2f, .7f));
            Assert.Greater(inside.y, 1.3f * inside.x);
            Assert.Less(other.y, 1.25f * other.x);
            Assert.Greater(deep.x, 100f);
            Assert.AreEqual(deep.x, deep.z, "every geode there can be stands well inside a volcanic region");
        }

        /// <summary>Without the dressing no value of it counts, the geodes' factor included: the world is the one with all of them neutral.</summary>
        [Test]
        public void WithoutTheDressing_NoValueOfItCounts(){
            WorldGenConfig on = _config;
            on.Caves.GeodeChance = .5f;
            WorldGenConfig plain = on, off = Off(on), neutral;
            plain.Caves.VolcanicGeodeFactor = 1f;
            neutral = off;
            neutral.Caves.VolcanicGeodeFactor = 1f;
            neutral.Caves.RimstoneChance = neutral.Caves.MossyPoolChance = 0f;
            int differ = 0, control = 0;
            for (int k = 0; k < 9; k++){
                int2 at = Rich[3].origin + new int2(k % 3 - 1, k / 3 - 1) * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, off, at), b = DensityProbe.Run(_graph, neutral, at);
                using DensityProbeResult c = DensityProbe.Run(_graph, on, at), d = DensityProbe.Run(_graph, plain, at);
                for (int i = 0; i < DensityLayout.Voxels; i++){
                    if (a.Voxels[i] != b.Voxels[i]) differ++;
                    if (c.Voxels[i] != d.Voxels[i]) control++;
                }
            }

            TestContext.WriteLine($"{differ} voxels differ without the dressing, {control} with it");
            Assert.Greater(control, 0, "the factor adds a geode here");
            Assert.AreEqual(0, differ);
        }

        /// <summary>The weights a noise lattice keeps per offset are the smoothstep's, bit for bit, sideways and up.</summary>
        [Test]
        public void LatticeWeights_AreTheSmoothstep(){
            foreach (int cell in new[]{ 1, 2, 3, 6, 16, 20, 24, 32, 63, 64, 65, 200 })
            foreach (int cellY in new[]{ 1, 2, 5, 8, 10, 64, 65, 300 }){
                CaveDressing.Lattice lattice = CaveDressing.Lattice.Of(cell, cellY, 1337u, 7u, new int2(-64, 32));
                try{
                    for (int i = 0; i < cell; i++) Assert.AreEqual(math.asuint(Smoothstep(i, cell)), math.asuint(lattice.Along(i)), $"offset {i} of {cell}");
                    for (int i = 0; i < cellY; i++) Assert.AreEqual(math.asuint(Smoothstep(i, cellY)), math.asuint(lattice.Up(i)), $"height {i} of {cellY}");
                }
                finally{
                    lattice.Dispose();
                }
            }
        }

        private static float Smoothstep(int offset, int size){
            float t = (offset + .5f) / size;
            return t * t * (3f - 2f * t);
        }

        /// <summary>More rows than the passes read are an error of the settings, not rows that silently never run.</summary>
        [Test]
        public void Validator_ReportsTooManyRows(){
            CaveSettings c = new();
            for (int k = 0; k <= CaveDressing.MaxRows; k++) c.DressRows.Add(new CaveDressRow());
            for (int k = 0; k <= CaveDressing.MaxSwapRows; k++) c.SwapRows.Add(new CaveSwapRow());

            List<string> fields = c.InvalidRanges().Select(e => e.field).ToList();
            Assert.Contains(nameof(CaveSettings.DressRows), fields);
            Assert.Contains(nameof(CaveSettings.SwapRows), fields);
            c.DressRows.RemoveAt(0);
            c.SwapRows.RemoveAt(0);
            fields = c.InvalidRanges().Select(e => e.field).ToList();
            Assert.IsFalse(fields.Contains(nameof(CaveSettings.DressRows)) || fields.Contains(nameof(CaveSettings.SwapRows)));
        }

        [Test]
        public void Validator_ReportsTooManySeaCaveVoxels(){
            CaveSettings c = new();
            for (int k = 0; k < SeaCaveDressSettings.MaxVoxels; k++) c.Decor.SeaCaves.CoralFans.Add(null);
            Assert.IsFalse(c.InvalidRanges().Any(e => e.field == nameof(CaveSettings.Decor)));
            c.Decor.SeaCaves.CoralFans.Add(null);
            StringAssert.Contains(nameof(SeaCaveDressSettings.CoralFans), c.InvalidRanges().Single(e => e.field == nameof(CaveSettings.Decor)).problem);
        }

        /// <summary>A speleothem row has all four pointed pieces or none.</summary>
        [Test]
        public void Validator_ReportsAnIncompletePieceSet(){
            CaveSpeleothemRow row = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath).Caves.Decor.Speleothems.First(r => r.PieceTip);
            CaveSettings c = new();
            CaveSpeleothemRow own = new(){ Biome = row.Biome, PieceBase = row.PieceBase, PieceMiddle = row.PieceMiddle, PieceFrustum = row.PieceFrustum, PieceTip = row.PieceTip };
            c.Decor.Speleothems.Add(own);
            Assert.IsFalse(c.InvalidRanges().Any(e => e.field == nameof(CaveSettings.Decor)));
            own.PieceFrustum = null;
            Assert.IsTrue(c.InvalidRanges().Any(e => e.field == nameof(CaveSettings.Decor)));
            own.PieceBase = own.PieceMiddle = own.PieceTip = null;
            Assert.IsFalse(c.InvalidRanges().Any(e => e.field == nameof(CaveSettings.Decor)));
        }

        /// <summary>The open sides (<see cref="Opened" />) over an even grid of chunks, with the terraces' counts and the rim voxels by the voxel they replace.</summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        [Timeout(1200000)]
        public void OpenSides_Report([Values(0, 1, 2, 3)] int grid, [Values(false, true)] bool crowded){
            const int side = 48, step = 6;
            WorldGenConfig full = crowded ? Crowded() : _config, bare = full;
            bare.Caves.RimstoneChance = 0f;
            long chunks = 0, chains = 0, sinter = 0, basins = 0, water = 0, open = 0, openChunks = 0;
            StringBuilder sb = new();
            for (int k = 0; k < side * side; k++){
                int2 at = ((new int2(k % side, k / side) - side / 2) * step + new int2(grid % 2, grid / 2) * 3) * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, full, at);
                CaveWorkCounters c = a.Counters.Caves;
                chunks++;
                if (c.Terraces == 0) continue;
                chains += c.Terraces;
                sinter += c.SinterTerraces;
                basins += c.TerraceBasins;
                water += c.TerraceWater;
                using DensityProbeResult b = DensityProbe.Run(_graph, bare, at);
                List<int3> where = new();
                int n = Opened(a, b, at, where);
                if (n == 0) continue;
                open += n;
                openChunks++;
                sb.AppendLine($"  chunk ({at.x}, {at.y}): {n} open, first {where[0]} ({(a.Solid[Index(where[0].x - at.x, where[0].y, where[0].z - at.y)] == 3 ? "lava" : a.Solid[Index(where[0].x - at.x, where[0].y, where[0].z - at.y)] == 2 ? "cut" : "water")}, {c.SinterTerraces} of {c.Terraces} chains sinter)");
            }

            TestContext.WriteLine($"{chunks} chunks: {chains} chains ({sinter} sinter), {basins} basins, {water} water; {open} open sides in {openChunks} chunks\n{sb}");
        }

        /// <summary>
        ///     What the cone rock takes back by voxel type: the natural voxels (the world without the dressing) it turns to
        ///     cone rock under a volcano's top, by voxel and depth, and the sinter it would take from hot pools.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        [Timeout(1200000)]
        public void ConeTakeBack_Report(){
            const int half = 12000;
            Feature[] list = FeatureList.Find(_graph, _config, new int2(-half), new int2(half - 1));
            using NativeArray<byte> none = new(0, Allocator.Persistent);
            ushort sinterId = _config.Caves.SinterVoxel;
            byte[] table = _config.VolcanoBody.Dressed.ToArray();
            byte[] without = (byte[])table.Clone();
            if (sinterId < without.Length) without[sinterId] = 0;
            System.Array.Resize(ref table, math.max(table.Length, sinterId + 1));
            table[sinterId] = 1;
            using NativeArray<byte> withSinter = new(table, Allocator.Persistent), noSinter = new(without, Allocator.Persistent);
            WorldGenConfig natural = Off(_config), plain = Off(_config), keeping = _config, taking = _config, leaving = _config;
            natural.VolcanoBody.Dressed = keeping.VolcanoBody.Dressed = none;
            taking.VolcanoBody.Dressed = withSinter;
            leaving.VolcanoBody.Dressed = noSinter;
            Dictionary<string, int> taken = new();
            HashSet<int2> seen = new();
            long chunks = 0, sinterAll = 0, sinterTaken = 0, chains = 0, dressTaken = 0;
            StringBuilder places = new();
            foreach (Feature f in list.Where(f => f.ShapeRadius > 0).OrderBy(f => math.lengthsq((float2)f.Centre)).Take(60))
                for (int k = 0; k < 9; k++){
                    int2 at = (int2)math.floor(((float2)f.Centre + new float2(k % 3 - 1, k / 3 - 1) * f.ShapeRadius * .6f) / N) * N;
                    if (!seen.Add(at)) continue;
                    chunks++;
                    using (DensityProbeResult a = DensityProbe.Run(_graph, plain, at), b = DensityProbe.Run(_graph, natural, at))
                        for (int i = 0; i < DensityLayout.Voxels; i++){
                            if (a.Voxels[i] == b.Voxels[i]) continue;
                            int depth = a.Heightmap[i / H] - i % H;
                            string key = $"type {f.Type} variant {f.Variant}: {_ids.Name(b.Voxels[i])} → {_ids.Name(a.Voxels[i])}, {(depth <= 8 ? "1…8" : "deeper")} under the top";
                            if (!taken.TryGetValue(key, out int n)) places.AppendLine($"  {key} at ({at.x + i / H / N}, {i % H}, {at.y + i / H % N})");
                            taken[key] = n + 1;
                        }

                    using DensityProbeResult c = DensityProbe.Run(_graph, leaving, at);
                    using (DensityProbeResult e = DensityProbe.Run(_graph, keeping, at))
                        for (int i = 0; i < DensityLayout.Voxels; i++)
                            if (c.Voxels[i] != e.Voxels[i])
                                dressTaken++;
                    if (c.Counters.Caves.SinterTerraces == 0) continue;
                    chains += c.Counters.Caves.SinterTerraces;
                    using DensityProbeResult d = DensityProbe.Run(_graph, taking, at);
                    for (int i = 0; i < DensityLayout.Voxels; i++)
                        if (c.Voxels[i] == sinterId){
                            if (i % H < SinterCaveTop) sinterAll++;
                            if (d.Voxels[i] != sinterId && sinterTaken++ < 6) places.AppendLine($"  sinter at ({at.x + i / H / N}, {i % H}, {at.y + i / H % N}), feature type {f.Type}");
                        }
                }

            // The same over an even grid: the share of all hot pools' sinter that lies inside a volcano's body.
            long gridAll = 0, gridTaken = 0, gridChains = 0;
            for (int k = 0; k < 40 * 40; k++){
                int2 at = (new int2(k % 40, k / 40) - 20) * 7 * N;
                using DensityProbeResult c = DensityProbe.Run(_graph, leaving, at);
                if (c.Counters.Caves.SinterTerraces == 0) continue;
                gridChains += c.Counters.Caves.SinterTerraces;
                using DensityProbeResult d = DensityProbe.Run(_graph, taking, at);
                for (int i = 0; i < DensityLayout.Voxels; i++)
                    if (c.Voxels[i] == sinterId && i % H < SinterCaveTop){
                        gridAll++;
                        if (d.Voxels[i] != sinterId) gridTaken++;
                    }
            }

            TestContext.WriteLine($"{chunks} volcano chunks: {chains} hot chains, sinter {sinterAll}, taken by the cone {sinterTaken}; other dressing taken {dressTaken}\n" +
                                  $"even grid of 1600 chunks: {gridChains} hot chains, sinter {gridAll}, taken {gridTaken}\nnatural voxels the dressing's table takes:\n" +
                                  string.Join("\n", taken.OrderByDescending(e => e.Value).Select(e => $"  {e.Key}: {e.Value}")) + "\nplaces\n" + places);
        }

        /// <summary>Below this y sinter comes from the caves' hot pools, not from the geothermal fields at the surface.</summary>
        private const int SinterCaveTop = 60;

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
        ///     The rock beside a cave's lava, its shore and the foot of the wall over it, is magma or glowing basalt in every
        ///     cave biome, up to the aquifers' highest lava, also at a chunk's seam where the lava lies in the chunk itself.
        ///     Obsidian lies farther off and is rarer than either.
        /// </summary>
        [Test]
        public void LavaShores_Glow_InEveryCaveBiome(){
            ushort lava = _config.Caves.LavaVoxel, obsidian = _config.Caves.ObsidianVoxel;
            int stone = 0, volcanic = 0, bare = 0, high = 0, magma = 0, basalt = 0, cooled = 0;
            ushort hot = (ushort)_ids.ByName("std:Magma"), glowing = (ushort)_ids.ByName("std:BasaltGlowing");
            StringBuilder firsts = new();
            foreach (int2 at in new[]{ new int2(544, -2880), new int2(1728, 576), new int2(-1824, 1760), new int2(-1760, 1728), new int2(-1760, 1760), new int2(-1152, -1248), new int2(1728, -3424) }){
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult o = DensityProbe.Run(_graph, Off(_config), at);
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = CavePass.FloorY + 1; y <= _config.Caves.AquiferLavaMaxLevel + 1; y++){
                    int i = Index(x, y, z);
                    if (a.Solid[i] != 1 || !Host(o.Voxels[i])) continue;
                    if (a.Voxels[i] == obsidian) cooled++;
                    bool shore = false, open = a.Voxels[Index(x, y + 1, z)] == 0;
                    for (int d = 0; d < 4; d++){
                        int nx = x + (d == 0 ? -1 : d == 1 ? 1 : 0), nz = z + (d == 2 ? -1 : d == 3 ? 1 : 0);
                        if (nx < 0 || nz < 0 || nx >= N || nz >= N) continue;
                        // Only an open surface makes a shore: lava behind the rock leaves the wall before it as it is.
                        shore |= a.Voxels[Index(nx, y, nz)] == lava && a.Voxels[Index(nx, y + 1, nz)] == 0 ||
                                 a.Voxels[Index(nx, y, nz)] == 0 && a.Voxels[Index(nx, y - 1, nz)] == lava;
                        open |= a.Voxels[Index(nx, y, nz)] == 0;
                    }

                    if (!shore || !open) continue;
                    CaveBiome biome = a.CaveBiomeOf(CaveBiomes.CellOf(new int3(at.x + x, y, at.y + z), _config.Seed));
                    if (biome == CaveBiome.Stone) stone++;
                    if (biome == CaveBiome.Volcanic) volcanic++;
                    if (y > _config.Caves.LavaLevel + 1) high++;
                    if (a.Voxels[i] == hot) magma++;
                    else if (a.Voxels[i] == glowing) basalt++;
                    else if (!_ores.Contains(a.Voxels[i]) && bare++ < 8) firsts.AppendLine($"  ({at.x + x}, {y}, {at.y + z}) {biome}: {_ids.Name(a.Voxels[i])}");
                }
            }

            TestContext.WriteLine($"shore voxels: stone {stone}, volcanic {volcanic}; magma {magma}, glowing basalt {basalt}, obsidian farther off {cooled}, over the lava floor {high}, bare {bare}\n{firsts}");
            Assert.Greater(stone, 0);
            Assert.Greater(high, 0, "lava over the lava floor has its shore too");
            Assert.Greater(volcanic, 0);
            Assert.Greater(cooled, 0);
            Assert.Greater(magma, cooled);
            Assert.Greater(basalt, cooled);
            Assert.Less(bare, (magma + basalt) / 5, firsts.ToString());
        }

        /// <summary>
        ///     What glows beside a cave's lava stays low: every such voxel has an open lava surface at its height or at most a few blocks under it,
        ///     and an open side of it leads through air to one, unless its top is open.
        /// </summary>
        [Test]
        public void LavaShores_StayLow(){
            ushort lava = _config.Caves.LavaVoxel;
            HashSet<(byte biome, ushort voxel)> elsewhere = new();
            foreach (CaveDressDef d in _config.Caves.DressRows)
                if (d.NearLava == 0) elsewhere.Add((d.Biome, d.Voxel));
            int seen = 0, high = 0, through = 0;
            foreach (int2 at in new[]{ new int2(544, -2880), new int2(1728, 576), new int2(-1760, 1760), new int2(-1152, -1248), new int2(1728, -3424) }){
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult o = DensityProbe.Run(_graph, Off(_config), at);
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = CavePass.FloorY + 1; y <= _config.Caves.AquiferLavaMaxLevel + CaveDressing.MaxLavaReach + 1; y++){
                    int i = Index(x, y, z);
                    if (!_lavaVoxels.Contains(a.Voxels[i]) || a.Voxels[i] == o.Voxels[i]) continue;
                    if (elsewhere.Contains(((byte)a.CaveBiomeOf(CaveBiomes.CellOf(new int3(at.x + x, y, at.y + z), _config.Seed)), a.Voxels[i]))) continue;
                    seen++;
                    bool found = false;
                    const int reach = CaveDressing.MaxLavaReach;
                    for (int nx = math.max(0, x - reach); nx <= math.min(N - 1, x + reach) && !found; nx++)
                    for (int nz = math.max(0, z - reach); nz <= math.min(N - 1, z + reach) && !found; nz++)
                    for (int ny = math.max(0, y - CaveDressing.MaxLavaRise); ny <= y && !found; ny++)
                        found = a.Voxels[Index(nx, ny, nz)] == lava && o.Voxels[Index(nx, ny + 1, nz)] == 0;
                    if (!found) high++;
                    if (o.Voxels[Index(x, y + 1, z)] == 0) continue;
                    foreach (int3 side in new[]{ new int3(-1, 0, 0), new int3(1, 0, 0), new int3(0, 0, -1), new int3(0, 0, 1) }){
                        int3 air = new int3(x, y, z) + side;
                        if (air.x < 0 || air.z < 0 || air.x >= N || air.z >= N || o.Voxels[Index(air.x, y, air.z)] != 0) continue;
                        if (!LeadsToLava(o, air, lava, CaveDressing.MaxLavaReach + 3)) through++;
                    }
                }
            }

            TestContext.WriteLine($"{seen} voxels beside lava, {high} without a surface near under them, {through} sides open to another cave");
            Assert.Greater(seen, 0);
            Assert.AreEqual(0, high);
            Assert.AreEqual(0, through);
        }

        /// <summary>
        ///     The rocks round the lava of 5 × 5 chunks from above, at the lava floor's surface and the two layers over it, into
        ///     <c>Temp/lava-edge-map.txt</c>: L lava, M magma, G glowing basalt, O obsidian, # other rock, . air. The highest rock counts.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void LavaEdge_Map_Report(){
            const int count = 5;
            ushort lava = _config.Caves.LavaVoxel;
            Dictionary<ushort, char> marks = new(){ [(ushort)_ids.ByName("std:Magma")] = 'M', [(ushort)_ids.ByName("std:BasaltGlowing")] = 'G', [_config.Caves.ObsidianVoxel] = 'O', [lava] = 'L' };
            StringBuilder sb = new();
            foreach (int2 at in new[]{ new int2(1664, 512), new int2(-1216, -1312), new int2(480, -2944) }){
                char[,] map = new char[count * N, count * N];
                for (int cx = 0; cx < count; cx++)
                for (int cz = 0; cz < count; cz++){
                    using DensityProbeResult a = DensityProbe.Run(_graph, _config, at + new int2(cx, cz) * N);
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++){
                        int y = _config.Caves.LavaLevel + 2;
                        while (y > _config.Caves.LavaLevel - 1 && a.Voxels[Index(x, y, z)] == 0) y--;
                        ushort id = a.Voxels[Index(x, y, z)];
                        map[cx * N + x, cz * N + z] = id == 0 ? '.' : marks.TryGetValue(id, out char mark) ? mark : '#';
                    }
                }

                sb.AppendLine($"{at.x} {at.y}");
                for (int z = 0; z < count * N; z++){
                    for (int x = 0; x < count * N; x++) sb.Append(map[x, z]);
                    sb.AppendLine();
                }
            }

            System.IO.File.WriteAllText("Temp/lava-edge-map.txt", sb.ToString());
        }

        /// <summary>Whether <paramref name="steps" /> steps through the chunk's air, each along any axes, lead from an air voxel to one over lava.</summary>
        private static bool LeadsToLava(DensityProbeResult p, int3 start, ushort lava, int steps){
            HashSet<int3> seen = new(){ start };
            List<int3> edge = new(){ start };
            for (int s = 0; s <= steps && edge.Count > 0; s++){
                List<int3> next = new();
                foreach (int3 a in edge){
                    if (p.Voxels[Index(a.x, a.y - 1, a.z)] == lava) return true;
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++){
                        int3 n = a + new int3(dx, dy, dz);
                        if (n.x < 0 || n.z < 0 || n.x >= N || n.z >= N || n.y < 1 || p.Voxels[Index(n.x, n.y, n.z)] != 0 || !seen.Add(n)) continue;
                        next.Add(n);
                    }
                }

                edge = next;
            }

            return false;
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
        ///     The rock that shows a face to air and touches lava (corners too) but is neither magma nor glowing basalt, for one lava shore: by voxel,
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
                    if (id == _ids.ByName("std:Magma") || id == _ids.ByName("std:BasaltGlowing")){
                        good++;
                        continue;
                    }

                    CaveBiome biome = a.CaveBiomeOf(CaveBiomes.CellOf(new int3(at.x + x, y, at.y + z), _config.Seed));
                    int seam = math.min(math.min(x, z), math.min(N - 1 - x, N - 1 - z));
                    ushort was = o.Voxels[Index(x, y, z)];
                    string key = $"{_ids.Name(id)} (was {_ids.Name(was)}, host {_config.Caves.DressHost[was]}) {biome} y {y} {(floor ? "floor" : "wall")} seam {math.min(seam, 2)}";
                    tally[key] = tally.TryGetValue(key, out int n) ? n + 1 : 1;
                }

                sb.AppendLine($"chunk {at}: shores {shores}, glowing {good}");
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
