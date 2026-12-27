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
    ///     The cave decor (WorldGen v2 §10.19, P8c, <see cref="CaveDecor" />): it only fills air (or turns a volcanic floor
    ///     into columns and ash), everything is carried, the passages stay open, and what is decided by position is the same
    ///     whichever chunk computes it. Seed 1337, shipped settings.
    /// </summary>
    [Category(TestAreas.Caves)]
    public class CaveDecorTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>Chunks rich in each cave biome, two each (those of the benchmark), then one with snow drifts and one with plants at a mouth.</summary>
        private static readonly (string what, int2 origin)[] Chunks ={
            ("mossy", new int2(1728, -3456)), ("mossy", new int2(-2304, 1152)), ("karst", new int2(2880, -1152)), ("karst", new int2(-576, 2304)),
            ("ice", new int2(-1728, 1728)), ("ice", new int2(-1152, 0)), ("volcanic", new int2(-1152, -1152)), ("volcanic", new int2(576, -2880)),
            ("drifts", new int2(-1696, 1824)), ("mouth", new int2(1568, -3392))
        };

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _config;
        private FixtureVoxelIds _ids;
        private Dictionary<ushort, string> _pieces;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            _graph = compile.Graph;
            _ids = new FixtureVoxelIds();
            _config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath)
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
            _config.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _config, _graph);
            // The roots of the trees over the caves come with the flora and have their own test (SurfaceHintTests).
            _config.Caves.Decor.RootSoil = _config.Caves.Decor.Roots = 0;
            CaveDecorConfig d = _config.Caves.Decor;
            Assert.IsTrue(d.Enabled, "the shipped settings decorate the caves");
            Assert.AreEqual(4, d.Speleothems.Length);
            Assert.Greater(d.Plants.Length, 0);
            Assert.AreEqual(7, d.DriftLayers);
            _pieces = new Dictionary<ushort, string>();
            foreach (CaveSpeleothemDef s in d.Speleothems){
                if (s.Up.W == 0) continue;
                for (int i = 0; i < 4; i++){
                    Assert.AreNotEqual(s.Up[i], s.Down[i], "a hanging piece is turned");
                    _pieces[s.Up[i]] = "up" + i;
                    _pieces[s.Down[i]] = "down" + i;
                }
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

        private static WorldGenConfig Off(WorldGenConfig cfg){
            cfg.Caves.Decor.Enabled = false;
            return cfg;
        }

        private static bool Inside(int x, int z){
            return x >= 0 && z >= 0 && x < N && z < N;
        }

        /// <summary>
        ///     Against the world without the decor: only air changes, or a floor under air into columns or ash; the heightmap
        ///     stays; and what the decor put there is carried: tips in their order from the rock on, hanging plants under a full
        ///     block, standing ones on one, wall plants with rock behind them, and every block of a column ends on older rock.
        /// </summary>
        [Test]
        public void Decor_FillsOnlyAir_AndIsCarried(){
            CaveDecorConfig d = _config.Caves.Decor;
            HashSet<ushort> blocks = new(){ d.Column, d.DriftBlock };
            foreach (CaveSpeleothemDef s in d.Speleothems) blocks.Add(s.Block);
            blocks.Remove(0);
            HashSet<ushort> hanging = new(){ d.GlowWorm }, standing = new(), wall = new();
            foreach (CavePlantDef p in d.Plants)
                for (int i = 0; i < 4; i++)
                    (p.Place == (byte)CavePlantPlace.Wall ? wall : p.Place == (byte)CavePlantPlace.Ceiling ? hanging : standing).Add(p.Voxels[i]);
            Dictionary<string, int> placed = new();
            StringBuilder wrong = new();
            int bad = 0;
            CaveWorkCounters sum = default;
            foreach ((string what, int2 at) in Chunks){
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, Off(_config), at);
                sum.Add(a.Counters.Caves);
                Assert.AreEqual(b.Heightmap.ToArray(), a.Heightmap.ToArray(), "the heightmap stays");
                Assert.AreEqual(b.AirFrom, a.AirFrom);
                bool Rock(int x, int y, int z){
                    return b.Voxels[Index(x, y, z)] != 0 && b.Voxels[Index(x, y, z)] != _config.WaterVoxel && b.Voxels[Index(x, y, z)] != _config.Caves.LavaVoxel;
                }

                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = 1; y < H - 1; y++){
                    int i = Index(x, y, z);
                    ushort to = a.Voxels[i], from = b.Voxels[i];
                    if (to == from) continue;
                    string key = what + " " + _ids.Name(to);
                    placed[key] = placed.TryGetValue(key, out int n) ? n + 1 : 1;
                    string problem = null;
                    if (from != 0){
                        if (to != d.Column && to != d.Ash) problem = "replaces " + _ids.Name(from);
                        else if (b.Voxels[i + 1] != 0) problem = "a floor without air over it";
                        else if (from >= d.Support.Length || (d.Support[from] & CaveDecorConfig.Field) == 0) problem = "takes " + _ids.Name(from);
                    }
                    else if (_pieces.TryGetValue(to, out string piece)){
                        int back = piece.StartsWith("up") ? -1 : 1, k = piece[^1] - '0';
                        ushort behind = a.Voxels[i + back];
                        bool chain = _pieces.TryGetValue(behind, out string other);
                        if (chain ? other[..^1] != piece[..^1] || other[^1] - '0' >= k && !(k == 1 && other[^1] == '1') : !Rock(x, y + back, z) && !blocks.Contains(behind))
                            problem = "piece " + piece + " on " + _ids.Name(behind);
                    }
                    // A stone cave's column is made of the floor's own rock.
                    else if (blocks.Contains(to) || to < d.Support.Length && (d.Support[to] & CaveDecorConfig.Field) != 0 || _ids.Name(to).StartsWith("std:SnowLayer")){
                        int lo = y, hi = y;
                        while (b.Voxels[Index(x, lo, z)] == 0 && a.Voxels[Index(x, lo, z)] != 0) lo--;
                        while (b.Voxels[Index(x, hi, z)] == 0 && a.Voxels[Index(x, hi, z)] != 0) hi++;
                        if (!Rock(x, lo, z) && !Rock(x, hi, z)) problem = "hangs in the air";
                    }
                    else if (hanging.Contains(to)){
                        int low = y;
                        while (low > 0 && b.Voxels[Index(x, low, z)] == 0) low--;
                        problem = !Rock(x, y + 1, z) ? "nothing over it" : b.Voxels[Index(x, low, z)] == _config.Caves.LavaVoxel ? "over lava" : null;
                    }
                    else if (standing.Contains(to)) problem = Rock(x, y - 1, z) ? null : "nothing under it";
                    else if (wall.Contains(to)){
                        CavePlantDef p = d.Plants.ToArray().First(q => Enumerable.Range(0, 4).Any(k => q.Voxels[k] == to) && q.Place == (byte)CavePlantPlace.Wall);
                        int f = Enumerable.Range(0, 4).First(k => p.Voxels[k] == to);
                        int nx = x + (f == 1 ? -1 : f == 3 ? 1 : 0), nz = z + (f == 0 ? -1 : f == 2 ? 1 : 0);
                        problem = Inside(nx, nz) && Rock(nx, y, nz) ? null : "no rock behind it";
                    }
                    else problem = "no decor voxel";

                    if (problem != null && bad++ < 12) wrong.AppendLine($"  {what} ({at.x + x}, {y}, {at.y + z}) {_ids.Name(to)}: {problem}");
                }
            }

            TestContext.WriteLine(string.Join("\n", placed.OrderBy(e => e.Key).Select(e => $"  {e.Key}: {e.Value}")));
            TestContext.WriteLine($"columns {sum.SpeleoColumns}, pairs {sum.SpeleoPairs}, clusters {sum.SpeleoClusters}, pieces {sum.SpeleoPieces}, plants {sum.CavePlants}, " +
                                  $"threads {sum.GlowThreads}, drifts {sum.SnowDrifts}, field columns {sum.FieldColumns}, ash {sum.AshVoxels}, rolled {sum.DecorCandidates}\n{wrong}");
            Assert.AreEqual(0, bad, wrong.ToString());
            Assert.Greater(sum.SpeleoColumns, 0);
            Assert.Greater(sum.SpeleoClusters, 0);
            Assert.Greater(sum.CavePlants, 0);
            Assert.Greater(sum.GlowThreads, 0);
            Assert.Greater(sum.FieldColumns, 0);
            Assert.Greater(sum.AshVoxels, 0);
            Assert.Greater(sum.SnowDrifts, 0);
            foreach (string at in new[]{ "Fern", "Lichen" }) Assert.IsTrue(placed.Keys.Any(k => k.StartsWith("mouth std:" + at)), $"{at} near a mouth");
        }

        /// <summary>A snow drift keeps its size at the chunk's edge and lies wholly inside its chunk: the plans of 400 chunks.</summary>
        [Test]
        public void SnowDrifts_KeepTheirSizeAtTheEdge(){
            const int cells = N / CaveDecor.DriftCell;
            double[] radii = new double[2];
            int[] plans = new int[2];
            for (int k = 0; k < 400; k++)
            for (int cx = 0; cx < cells; cx++)
            for (int cz = 0; cz < cells; cz++){
                int2 at = CaveDecor.DriftPlace(new int2(k % 20, k / 20) * N, cx, cz, DensityFixture.Seed, out float radius);
                int reach = (int)math.floor(radius);
                Assert.IsTrue(math.all(at - reach >= 0) && math.all(at + reach < N), $"a drift of radius {radius} at {at} stays inside");
                Assert.LessOrEqual(math.cmax(math.abs(at - (new int2(cx, cz) * CaveDecor.DriftCell + CaveDecor.DriftCell / 2))), CaveDecor.DriftCell / 2, "and in its cell");
                int where = cx == 0 || cz == 0 || cx == cells - 1 || cz == cells - 1 ? 0 : 1;
                radii[where] += radius;
                plans[where]++;
            }

            TestContext.WriteLine($"mean radius {radii[0] / plans[0]:F2} in the outer cells, {radii[1] / plans[1]:F2} farther in");
            Assert.AreEqual(radii[1] / plans[1], radii[0] / plans[0], .1);
        }

        /// <summary>A drift's snow is at most two blocks thick, thin at the rim whatever the floor does, and thicker on lower floors only.</summary>
        [Test]
        public void SnowDrifts_LieOnTheStepsOfTheFloor(){
            for (int drop = -2; drop <= 2; drop++)
            for (float middle = 0f; middle <= 1f; middle += .125f){
                float mound = 1.9f * middle + .35f;
                int layers = CaveDecor.DriftLayers(mound, middle, drop);
                Assert.LessOrEqual(layers, 16);
                Assert.LessOrEqual(layers, CaveDecor.DriftLayers(mound, middle, 0) + 6 * middle + 1);
                if (drop < 2) Assert.LessOrEqual(layers, CaveDecor.DriftLayers(mound, middle, drop + 1));
            }

            // The rim keeps under half a block even over a drop, where a wall of snow would stand.
            Assert.Less(CaveDecor.DriftLayers(.35f, 0f, 2), 4);
        }

        /// <summary>
        ///     Cones on both sides of a chunk's edge belong together: the pairs whose plan crosses it go on in the next chunk
        ///     about as often as a column does inside one, and the outermost columns hold no less rock than the inner ones.
        /// </summary>
        [Test]
        public void Speleothems_GoOnAcrossTheEdge(){
            string report = AcrossTheEdge(3, null, out double across, out double inside, out double outer, out double inner);
            TestContext.WriteLine(report);
            Assert.Greater(across, .6 * inside, report);
            Assert.Greater(outer, .5 * inner, report);
        }

        /// <summary>Every chunk with a stone column in its caves without a biome: the columns stand on all sides of their chunks alike.</summary>
        [Test]
        public void StoneColumns_StandAnywhereInTheirChunk(){
            WorldGenConfig on = _config;
            on.Caves.Decor.StoneColumnChance = 1f;
            using NativeArray<CaveSpeleothemDef> stone = new(_config.Caves.Decor.Speleothems.Where(s => s.Biome == 0).ToArray(), Allocator.TempJob);
            using NativeArray<CavePlantDef> bare = new(0, Allocator.TempJob);
            on.Caves.Decor.Speleothems = stone;
            on.Caves.Decor.Plants = bare;
            int found = 0;
            float2 sum = 0f;
            for (int k = 0; k < 40; k++){
                int2 at = new int2(k % 8, k / 8) * 11 * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, on, at);
                Assert.LessOrEqual(a.Counters.Caves.SpeleoColumns, 1);
                if (a.Counters.Caves.SpeleoColumns == 0) continue;
                using DensityProbeResult b = DensityProbe.Run(_graph, Off(on), at);
                int n = 0;
                float2 middle = 0f;
                for (int i = 0; i < DensityLayout.Voxels; i++){
                    if (a.Voxels[i] == b.Voxels[i] || b.Voxels[i] != 0) continue;
                    middle += new float2(i / H / N, i / H % N);
                    n++;
                }

                if (n == 0) continue;
                sum += middle / n;
                found++;
            }

            TestContext.WriteLine($"{found} columns, on average at {sum / math.max(1, found)}");
            Assert.Greater(found, 15);
            Assert.IsTrue(math.all(math.abs(sum / found - (N - 1) * .5f) < 5f), $"on average at {sum / found}");
        }

        /// <summary>Glow-worms, hanging roots and mushrooms only in mossy caves, floors of basalt columns and ash only in volcanic ones.</summary>
        [Test]
        public void Decor_KeepsToItsCaveBiome(){
            CaveDecorConfig d = _config.Caves.Decor;
            int wrong = 0, seen = 0;
            StringBuilder firsts = new();
            foreach ((string what, int2 at) in Chunks){
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, Off(_config), at);
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = 1; y < H - 1; y++){
                    ushort v = a.Voxels[Index(x, y, z)];
                    if (v == b.Voxels[Index(x, y, z)]) continue;
                    CaveBiome wants;
                    int rock;
                    if (v == d.GlowWorm) (wants, rock) = (CaveBiome.Mossy, y + 1);
                    else if (v == d.Ash || v == d.Column && b.Voxels[Index(x, y, z)] != 0) (wants, rock) = (CaveBiome.Volcanic, y);
                    else if (_ids.Name(v).StartsWith("std:Mushroom")) (wants, rock) = (CaveBiome.Mossy, y - 1);
                    else if (_ids.Name(v) == "std:HangingRootsTip") (wants, rock) = (CaveBiome.Mossy, y + 1);
                    else continue;
                    seen++;
                    CaveBiome biome = a.CaveBiomeOf(CaveBiomes.CellOf(new int3(at.x + x, rock, at.y + z), _config.Seed));
                    if (biome != wants && wrong++ < 8) firsts.AppendLine($"  {what} ({at.x + x}, {y}, {at.y + z}) {_ids.Name(v)} in {biome}");
                }
            }

            Assert.Greater(seen, 0);
            Assert.AreEqual(0, wrong, firsts.ToString());
        }

        /// <summary>The bare rock of a volcano's cone carries the decor of volcanic caves and the plants at a mouth, not that of the mossy, karst and ice ones.</summary>
        [Test]
        public void ConeRock_CarriesNoDecorOfTheCoolCaves(){
            NativeArray<byte> support = _config.Caves.Decor.Support;
            int rock = support[_config.VolcanoBody.Rock], stone = support[_ids.ByName("std:Stone")];
            foreach (CaveBiome cool in new[]{ CaveBiome.Mossy, CaveBiome.Karst, CaveBiome.Ice }){
                Assert.AreEqual(0, rock & 1 << (int)cool, $"{cool} on the cone's rock");
                Assert.AreNotEqual(0, stone & 1 << (int)cool, $"{cool} on stone");
            }

            Assert.AreNotEqual(0, rock & 1 << (int)CaveBiome.Volcanic);
            Assert.AreNotEqual(0, rock & CaveDecorConfig.Host, "plants at a mouth and snow");
        }

        /// <summary>
        ///     Without what hangs on the chunk's edges (speleothems and drifts), a chunk and the same world shifted by 8 or 16
        ///     voxels put the same decor at every voxel away from their seams.
        /// </summary>
        [Test]
        public void Decor_IsTheSameWhicheverChunkComputesAVoxel([Values(0, 6)] int chunk, [Values(8, 16)] int shift){
            WorldGenConfig on = _config;
            on.Caves.FloorPools = false;
            on.Caves.RimstoneChance = on.Caves.MossyPoolChance = 0f;
            on.Caves.Decor.DriftLayer = 0;
            NativeArray<CaveSpeleothemDef> none = new(0, Allocator.TempJob);
            on.Caves.Decor.Speleothems = none;
            try{
                int2 origin = Chunks[chunk].origin;
                // The open sky is read up to MouthReach columns away, lava as far as its rows reach.
                const int edge = 7;
                int differ = 0, compared = 0, other = 0;
                StringBuilder firsts = new();
                foreach (int2 step in new[]{ new int2(shift, 0), new int2(0, shift) }){
                    using DensityProbeResult a = DensityProbe.Run(_graph, on, origin);
                    using DensityProbeResult a0 = DensityProbe.Run(_graph, Off(on), origin);
                    using DensityProbeResult b = DensityProbe.Run(_graph, on, origin + step);
                    using DensityProbeResult b0 = DensityProbe.Run(_graph, Off(on), origin + step);
                    for (int x = edge; x < N - edge; x++)
                    for (int z = edge; z < N - edge; z++){
                        int2 q = new int2(x, z) - step;
                        if (math.any(q < edge) || math.any(q >= N - edge)) continue;
                        for (int y = 1; y < H; y++){
                            int i = Index(x, y, z), j = Index(q.x, y, q.y);
                            bool dressed = a.Voxels[i] != a0.Voxels[i] || b.Voxels[j] != b0.Voxels[j];
                            if (!dressed) continue;
                            // Where the cave itself differs (its walls hang on the chunk), so may what stands on them.
                            if (!SameAround(a0, b0, i, j)){
                                other++;
                                continue;
                            }

                            compared++;
                            if (a.Voxels[i] != b.Voxels[j] && differ++ < 8)
                                firsts.AppendLine($"  ({origin.x + x}, {y}, {origin.y + z}): {_ids.Name(a.Voxels[i])} vs {_ids.Name(b.Voxels[j])}");
                        }
                    }
                }

                TestContext.WriteLine($"{Chunks[chunk].what} shift {shift}: {compared} decor voxels compared, {differ} differ, {other} left out in caves that differ themselves\n{firsts}");
                Assert.AreEqual(0, differ, firsts.ToString());
                Assert.Greater(compared, 0);
                Assert.Less(other, compared / 4);
            }
            finally{
                none.Dispose();
            }
        }

        private static bool SameAround(DensityProbeResult a, DensityProbeResult b, int i, int j){
            foreach (int step in new[]{ 0, 1, -1, H, -H, H * N, -H * N }){
                int k = i + step, l = j + step;
                if (k < 0 || l < 0 || k >= a.Voxels.Length || l >= b.Voxels.Length) continue;
                if (a.Voxels[k] != b.Voxels[l]) return false;
            }

            // Down to the floor under it, for the lava.
            for (; i % H > 0; i--, j--){
                if (a.Voxels[i] != b.Voxels[j]) return false;
                if (a.Voxels[i] != 0) break;
            }

            return true;
        }

        /// <summary>The caves stay passable: of the open pieces of 1000 and more voxels in a chunk, 97 % of the open voxels still hang together with their piece.</summary>
        [Test]
        public void Speleothems_LeaveThePassagesOpen(){
            StringBuilder sb = new();
            int pieces = 0;
            foreach ((string what, int2 at) in Chunks){
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, Off(_config), at);
                int[] before = Pieces(b, null, out Dictionary<int, int> sizes), after = Pieces(a, _pieces, out _);
                foreach (KeyValuePair<int, int> piece in sizes.Where(e => e.Value >= 1000)){
                    Dictionary<int, int> parts = new();
                    int open = 0;
                    for (int i = 0; i < before.Length; i++){
                        if (before[i] != piece.Key || after[i] == 0) continue;
                        open++;
                        parts[after[i]] = parts.TryGetValue(after[i], out int n) ? n + 1 : 1;
                    }

                    pieces++;
                    float largest = parts.Values.DefaultIfEmpty(0).Max() / (float)math.max(1, open);
                    sb.AppendLine($"  {what} {at}: {piece.Value} open voxels, {open} left, the largest part {largest:P1}");
                    Assert.Greater(largest, .97f, sb.ToString());
                }
            }

            TestContext.WriteLine(sb.ToString());
            Assert.Greater(pieces, 0);
        }

        /// <summary>The open voxels under the ground by connected piece (1…, 0 for rock); a voxel of <paramref name="soft" /> counts as open.</summary>
        private static int[] Pieces(DensityProbeResult p, Dictionary<ushort, string> soft, out Dictionary<int, int> sizes){
            int[] of = new int[DensityLayout.Voxels];
            sizes = new Dictionary<int, int>();
            Stack<int> stack = new();
            bool Open(int i){
                int top = p.Heightmap[i / H];
                return i % H < top && (p.Voxels[i] == 0 || soft != null && soft.ContainsKey(p.Voxels[i]));
            }

            int next = 0;
            for (int s = 0; s < of.Length; s++){
                if (of[s] != 0 || !Open(s)) continue;
                next++;
                int size = 0;
                of[s] = next;
                stack.Push(s);
                while (stack.Count > 0){
                    int i = stack.Pop();
                    size++;
                    int y = i % H, z = i / H % N, x = i / H / N;
                    void Visit(int k){
                        if (of[k] != 0 || !Open(k)) return;
                        of[k] = next;
                        stack.Push(k);
                    }

                    if (y > 0) Visit(i - 1);
                    if (y < H - 1) Visit(i + 1);
                    if (z > 0) Visit(i - H);
                    if (z < N - 1) Visit(i + H);
                    if (x > 0) Visit(i - H * N);
                    if (x < N - 1) Visit(i + H * N);
                }

                sizes[next] = size;
            }

            return of;
        }

        /// <summary>
        ///     For the tuning and the look: what the decor places over the chunks round the rich ones, per 16 × 16 blocks of
        ///     the biome's floor, and for each kind the chunks with the most of it with one of its places.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void Decor_Report([Values(0, 2, 4, 6)] int chunk, [Values(6)] int reach){
            CaveDecorConfig d = _config.Caves.Decor;
            int2 middle = Chunks[chunk].origin;
            CaveWorkCounters sum = default;
            long[] floor = new long[CaveBiomes.Count];
            Dictionary<string, List<(int n, int3 at)>> spots = new();
            Dictionary<string, int> total = new();
            for (int cx = -reach; cx <= reach; cx++)
            for (int cz = -reach; cz <= reach; cz++){
                int2 at = middle + new int2(cx, cz) * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, Off(_config), at);
                sum.Add(a.Counters.Caves);
                Dictionary<string, (int n, int3 at)> here = new();
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                for (int y = 1; y < b.Heightmap[x * N + z]; y++){
                    int i = Index(x, y, z);
                    if (b.Voxels[i] == 0 && b.Voxels[i - 1] != 0) floor[(int)a.CaveBiomeOf(CaveBiomes.CellOf(new int3(at.x + x, y - 1, at.y + z), _config.Seed))]++;
                    if (a.Voxels[i] == b.Voxels[i]) continue;
                    string name = _ids.Name(a.Voxels[i]).Split('#', '@')[0];
                    total[name] = total.TryGetValue(name, out int t) ? t + 1 : 1;
                    here[name] = (here.TryGetValue(name, out (int n, int3 at) e) ? e.n + 1 : 1, new int3(at.x + x, y, at.y + z));
                }

                foreach (KeyValuePair<string, (int n, int3 at)> e in here){
                    if (!spots.TryGetValue(e.Key, out List<(int, int3)> list)) spots[e.Key] = list = new List<(int, int3)>();
                    list.Add(e.Value);
                }
            }

            StringBuilder sb = new($"decor round {Chunks[chunk].what} {middle}, {2 * reach + 1}² chunks\nfloor voxels: ");
            for (int k = 0; k < CaveBiomes.Count; k++) sb.Append($"{(CaveBiome)k} {floor[k]}, ");
            double per = 256.0 / math.max(1, floor[1 + chunk / 2]);
            sb.AppendLine($"\nper 256 floor voxels of the biome: columns {sum.SpeleoColumns * per:F2}, pairs {sum.SpeleoPairs * per:F2}, clusters {sum.SpeleoClusters * per:F2}, " +
                          $"pieces {sum.SpeleoPieces * per:F2}, plants {sum.CavePlants * per:F2}, threads {sum.GlowThreads * per:F2}; drifts {sum.SnowDrifts}, field columns {sum.FieldColumns}, ash {sum.AshVoxels}");
            foreach (string name in total.Keys.OrderBy(n => n))
                sb.AppendLine($"  {name}: {total[name]}; most at " + string.Join(", ", spots[name].OrderByDescending(e => e.n).Take(5).Select(e => $"{e.n} ({e.at.x} {e.at.y} {e.at.z})")));
            TestContext.WriteLine(sb.ToString());
        }

        /// <summary>What the shot list shows: the voxels of each subject, the rich chunks to search round, and how many places.</summary>
        private static readonly (string name, int middle, int places, string[] voxels)[] Subjects ={
            ("karst-columns", 2, 3, new[]{ "Dripstone" }), ("karst-tips", 2, 3, new[]{ "PointedDripstoneTip" }), ("glow-worms", 0, 3, new[]{ "GlowWormThreads" }),
            ("roots", 0, 1, new[]{ "HangingRootsTip" }), ("mushrooms", 0, 2, new[]{ "MushroomBrown", "MushroomTan", "MushroomRed" }), ("wall-moss", 0, 2, new[]{ "WallMoss" }),
            ("magma", 6, 3, new[]{ "Magma" }), ("glowing", 6, 2, new[]{ "BasaltGlowing" }), ("column-field", 6, 3, new[]{ "BasaltColumnar" }), ("ash", 6, 2, new[]{ "Ash" }),
            ("basalt-tips", 6, 2, new[]{ "PointedBasaltTip" }), ("scoria", 6, 2, new[]{ "Scoria" }), ("ice-columns", 4, 2, new[]{ "PackedIce" }), ("icicles", 4, 2, new[]{ "IcicleTip" }),
            ("drifts", 4, 2, new[]{ "Snow", "SnowLayer" }), ("mouth", 0, 2, new[]{ "Fern", "Lichen" }), ("mouth-b", 6, 2, new[]{ "Fern", "Lichen" }), ("stone-column", 2, 1, new[]{ "Stone", "DeepSlate" }),
            ("lava-karst", 2, 3, new[]{ "Magma" }), ("lava-moss", 0, 2, new[]{ "Magma" }), ("lava-ice", 4, 1, new[]{ "Magma" }), ("obsidian", 6, 2, new[]{ "Obsidian" })
        };

        /// <summary>
        ///     Writes a shot list over the decor (<c>Temp/cave-decor-shots.json</c>): for each subject the chunks with the most
        ///     of it and one with an ordinary amount, seen from the open air voxel that has the most of it in view.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void Decor_ShotList_Report(){
            List<string> spots = new();
            foreach (IGrouping<int, (string name, int middle, int places, string[] voxels)> round in Subjects.GroupBy(e => e.middle)){
                Dictionary<string, List<(int count, int2 at)>> best = round.ToDictionary(e => e.name, _ => new List<(int, int2)>());
                for (int cx = -6; cx <= 6; cx++)
                for (int cz = -6; cz <= 6; cz++){
                    int2 at = Chunks[round.Key].origin + new int2(cx, cz) * N;
                    using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                    using DensityProbeResult b = DensityProbe.Run(_graph, WithoutDecorAndDress(), at);
                    foreach ((string name, int _, int _, string[] voxels) in round) best[name].Add((Placed(a, b, voxels).Count, at));
                }

                foreach ((string name, int _, int places, string[] voxels) in round)
                    // The fullest chunks, and one with an ordinary amount.
                    foreach ((int count, int2 at) in best[name].OrderByDescending(e => e.count).Take(places)
                                 .Append(best[name].Where(e => e.count > 0).OrderBy(e => e.count).Skip(best[name].Count(e => e.count > 0) / 2).FirstOrDefault())){
                        if (count == 0) continue;
                        using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                        using DensityProbeResult b = DensityProbe.Run(_graph, WithoutDecorAndDress(), at);
                        if (!View(a, Placed(a, b, voxels), out float3 eye, out float3 d, out int seen)) continue;
                        eye += new float3(at.x, 0f, at.y);
                        int yaw = (int)((math.degrees(math.atan2(d.x, d.z)) + 360f) % 360f), pitch = math.clamp((int)math.degrees(math.atan2(-d.y, math.length(d.xz))), -80, 80);
                        string label = count == best[name].Max(e => e.count) || spots.Count(e => e.Contains($"\"{name}-")) < places ? name : name + "-ordinary";
                        string pos = string.Format(System.Globalization.CultureInfo.InvariantCulture, "[{0:F1}, {1:F1}, {2:F1}]", eye.x, eye.y, eye.z);
                        spots.Add($"    {{ \"name\": \"{label}-{spots.Count(e => e.Contains($"\"{name}-")) + 1}\", \"shots\": [ {{ \"name\": \"view\", \"pos\": {pos}, \"yaw\": {yaw}, \"pitch\": {pitch} }} ] }}");
                        TestContext.WriteLine($"{name} chunk {at}: {count} placed, {seen} in view from {pos}");
                    }
            }

            System.IO.File.WriteAllText("Temp/cave-decor-shots.json",
                "{\n  \"name\": \"cave-decor\",\n  \"seed\": 1337,\n  \"width\": 1920,\n  \"height\": 1080,\n  \"defaults\": { \"time\": 12.5 },\n  \"spots\": [\n" +
                string.Join(",\n", spots) + "\n  ]\n}\n");
        }

        private WorldGenConfig WithoutDecorAndDress(){
            WorldGenConfig cfg = Off(_config);
            cfg.Caves.Dressing = false;
            return cfg;
        }

        /// <summary>The voxels with one of the names that <paramref name="b" /> does not have, every eighth.</summary>
        private List<int3> Placed(DensityProbeResult a, DensityProbeResult b, string[] names){
            List<int3> placed = new();
            HashSet<ushort> ids = new();
            for (ushort id = 1; id < _ids.Count; id++)
                if (names.Contains(_ids.Name(id).Split(':')[^1].Split('#', '@')[0]))
                    ids.Add(id);
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++)
            for (int y = 1; y < H - 1; y++)
                if (ids.Contains(a.Voxels[Index(x, y, z)]) && a.Voxels[Index(x, y, z)] != b.Voxels[Index(x, y, z)])
                    placed.Add(new int3(x, y, z));
            return placed;
        }

        /// <summary>Of 1500 hashed open voxels the one with the most of <paramref name="targets" /> 5…20 blocks off in one view.</summary>
        private static bool View(DensityProbeResult p, List<int3> targets, out float3 eye, out float3 direction, out int seen){
            eye = direction = default;
            seen = 0;
            if (targets.Count == 0) return false;
            Random random = new(7);
            List<int3> some = targets.OrderBy(_ => random.NextInt()).Take(160).ToList();
            for (int i = 0; i < 1500; i++){
                int3 t = some[random.NextInt(some.Count)], e = t + random.NextInt3(new int3(-14, -5, -14), new int3(15, 9, 15));
                if (e.x < 1 || e.z < 1 || e.x >= N - 1 || e.z >= N - 1 || e.y < 2 || e.y >= H - 2) continue;
                bool open = true;
                for (int k = 0; k < 7 && open; k++) open = p.Voxels[Index(e.x + (k == 1 ? 1 : k == 2 ? -1 : 0), e.y + (k == 3 ? 1 : k == 4 ? -1 : 0), e.z + (k == 5 ? 1 : k == 6 ? -1 : 0))] == 0;
                if (!open) continue;
                float3 from = (float3)e + .5f, look = math.normalizesafe((float3)t + .5f - from);
                int count = 0;
                foreach (int3 q in some){
                    float3 to = (float3)q + .5f - from;
                    float length = math.length(to);
                    if (length < 5f || length > 20f || math.dot(to / length, look) < .82f) continue;
                    bool clear = true;
                    for (float s = 1f; s < length - 1.2f && clear; s += .7f){
                        int3 v = (int3)math.floor(from + to * (s / length));
                        clear = p.Voxels[Index(v.x, v.y, v.z)] == 0;
                    }

                    if (clear) count++;
                }

                if (count <= seen) continue;
                (seen, eye, direction) = (count, from, look);
            }

            return seen > 0;
        }

        /// <summary>
        ///     Whether the chunk's edge shows in the speleothems, over karst chunks: the blocks and pieces per column of voxels by
        ///     its distance to the edge, a map of them from above (<c>Temp/speleothem-map.txt</c>), and how often a block of a column has another beside it across the edge and across the middle.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void Speleothems_ByDistanceToTheEdge_Report(){
            TestContext.WriteLine(AcrossTheEdge(6, "Temp/speleothem-map.txt", out _, out _, out _, out _));
        }

        /// <summary>
        ///     Over the karst chunks within <paramref name="reach" /> of a rich one: the share of the blocks of columns with
        ///     another beside them across the edge and across the middle, and the blocks per column of voxels in the outer three
        ///     rings and in the ones farther in; a map from above into <paramref name="mapFile" />.
        /// </summary>
        private string AcrossTheEdge(int reach, string mapFile, out double across, out double inside, out double outer, out double inner){
            ushort block = _config.Caves.Decor.Speleothems.ToArray().First(s => s.Biome == (byte)CaveBiome.Karst).Block;
            long[] blocks = new long[N / 2], tips = new long[N / 2];
            int[] map = new int[(2 * reach + 1) * N * (2 * reach + 1) * N];
            long atEdge = 0, overEdge = 0, atMiddle = 0, overMiddle = 0;
            bool[][] last = new bool[2 * reach + 1][];
            for (int cx = -reach; cx <= reach; cx++)
            for (int cz = -reach; cz <= reach; cz++){
                int2 at = Chunks[2].origin + new int2(cx, cz) * N;
                using DensityProbeResult a = DensityProbe.Run(_graph, _config, at);
                using DensityProbeResult b = DensityProbe.Run(_graph, Off(_config), at);
                bool Placed(int x, int y, int z) => a.Voxels[Index(x, y, z)] == block && b.Voxels[Index(x, y, z)] != block;
                bool[] first = new bool[N * H], end = new bool[N * H];
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int edge = math.min(math.min(x, z), math.min(N - 1 - x, N - 1 - z));
                    for (int y = 1; y < H - 1; y++){
                        if (_pieces.ContainsKey(a.Voxels[Index(x, y, z)])) tips[edge]++;
                        if (!Placed(x, y, z)) continue;
                        blocks[edge]++;
                        map[((cx + reach) * N + x) * (2 * reach + 1) * N + (cz + reach) * N + z]++;
                        if (x == 0) first[z * H + y] = true;
                        if (x == N - 1) end[z * H + y] = true;
                        if (x != N / 2) continue;
                        atMiddle++;
                        if (Placed(x - 1, y, z)) overMiddle++;
                    }
                }

                if (last[cz + reach] != null)
                    for (int i = 0; i < first.Length; i++){
                        if (!first[i]) continue;
                        atEdge++;
                        if (last[cz + reach][i]) overEdge++;
                    }

                last[cz + reach] = end;
            }

            StringBuilder sb = new("distance to the edge: blocks, pieces per column of voxels in that ring\n");
            for (int e = 0; e < N / 2; e++) sb.AppendLine($"  {e,2}: {blocks[e] / (4.0 * (N - 1 - 2 * e)),7:F1} {tips[e] / (4.0 * (N - 1 - 2 * e)),7:F1}");
            across = overEdge / (double)math.max(1, atEdge);
            inside = overMiddle / (double)math.max(1, atMiddle);
            double Rings(int from, int to) => Enumerable.Range(from, to - from).Sum(e => blocks[e]) / Enumerable.Range(from, to - from).Sum(e => 4.0 * (N - 1 - 2 * e));
            outer = Rings(0, 3);
            inner = Rings(3, N / 2);
            sb.AppendLine($"a block beside it: across the edge {across:P1} of {atEdge}, across the middle {inside:P1} of {atMiddle}; blocks per column {outer:F1} in the outer three rings, {inner:F1} farther in");
            if (mapFile != null) System.IO.File.WriteAllText(mapFile, string.Join(" ", map));
            return sb.ToString();
        }
    }
}
