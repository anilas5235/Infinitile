using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The shaped sea caves (§10.19) as the shipped world carves them, on the caves of each kind nearest the origin of three
    ///     seeds: what is water and what is air, that they open to the sea and to no other cave, their ground, and that chunks agree.
    /// </summary>
    [Category(TestAreas.Caves)]
    public class DensitySeaCaveTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height, Sea = 127, Half = 6144;

        private static readonly int3[] Six ={ new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1), new(0, 1, 0), new(0, -1, 0) };

        private CompiledNoiseGraph _graph;
        private FixtureVoxelIds _ids;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, SeaCaveSite[]> _sites = new();

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            _ids = new FixtureVoxelIds();
            foreach (uint seed in BiomeWorldReport.Seeds.Take(3)){
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
                cfg.Seed = seed;
                DensityFixture.UseShippedSurface(ref cfg, _graph);
                _configs[seed] = cfg;
                _sites[seed] = SeaCaveFinder.Find(_graph, cfg, SeaCaveRules.Of(cfg.Caves, seed, cfg.WaterLevel), -Half, Half - 1, out _)
                    .Where(s => math.all(math.abs(s.At) < Half)).OrderBy(s => math.lengthsq(s.At)).ToArray();
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        [Test]
        public void Margin_HoldsEveryGroundTheFloraAsksFor(){
            WorldGenConfig cfg = _configs.Values.First();
            int widest = 0;
            foreach (TemplateDef t in cfg.Templates.Templates)
                for (int i = t.ContactStart; i < t.ContactStart + t.ContactCount; i++) widest = math.max(widest, math.cmax(math.abs(cfg.Templates.Columns[i])));
            TestContext.WriteLine($"anchors {cfg.FloraReach} out, contacts {widest} further");
            Assert.Greater(widest, 0);
            Assert.LessOrEqual(cfg.FloraReach + widest, SeaCaveSites.Margin, "a plant may stand on ground whose sea caves the chunk does not list");
        }

        /// <summary>The settings' coral fans hang on all four sides, under water, each side with its own voxel.</summary>
        [Test]
        public void WallFans_HaveAVoxelForEverySide(){
            SeaCaveDressConfig d = _configs.Values.First().Caves.Decor.SeaCaves;
            Assert.Greater(d.Colours, 0);
            for (int i = 0; i < d.Colours; i++){
                ushort[] sides ={ d.WallBack[i], d.WallLeft[i], d.WallFront[i], d.WallRight[i] };
                CollectionAssert.DoesNotContain(sides, (ushort)0, $"colour {i}");
                Assert.AreEqual(4, sides.Distinct().Count(), $"colour {i}: {string.Join(", ", sides.Select(v => _ids.Name(v)))}");
                foreach (ushort v in sides) StringAssert.Contains("~", _ids.Name(v), "the form under water");
            }
        }

        /// <summary>The chunks round a cave, made when they are asked for.</summary>
        private sealed class World : IDisposable{
            private readonly Dictionary<int2, DensityProbeResult> _chunks = new();
            private readonly CompiledNoiseGraph _graph;
            private readonly int _shift;
            private readonly bool _flora;

            // The chunk asked for last: a scan stays in one for a while.
            private DensityProbeResult _last;
            public WorldGenConfig Cfg;

            public World(CompiledNoiseGraph graph, in WorldGenConfig cfg, int shift = 0, bool flora = false){
                _graph = graph;
                Cfg = cfg;
                _shift = shift;
                _flora = flora;
            }

            public DensityProbeResult Chunk(int2 origin){
                if (!_chunks.TryGetValue(origin, out DensityProbeResult p))
                    _chunks[origin] = p = _flora ? DensityProbe.RunFlora(_graph, Cfg, origin) : DensityProbe.Run(_graph, Cfg, origin);
                return p;
            }

            /// <summary>Generates the chunks of a box of columns, many at once.</summary>
            public void Prepare(int2 lo, int2 hi){
                List<int2> origins = new();
                for (int x = Origin(lo).x; x <= hi.x; x += N)
                for (int z = Origin(lo).y; z <= hi.y; z += N)
                    origins.Add(new int2(x, z));
                Probes.Fill(_chunks, _graph, Cfg, origins, flora: _flora);
            }

            private int2 Origin(int2 column){
                return (int2)math.floor((float2)(column - _shift) / N) * N + _shift;
            }

            private (DensityProbeResult, int) At(int x, int z){
                if (_last == null || x < _last.Origin.x || z < _last.Origin.y || x >= _last.Origin.x + N || z >= _last.Origin.y + N) _last = Chunk(Origin(new int2(x, z)));
                return (_last, (x - _last.Origin.x) * N + z - _last.Origin.y);
            }

            public byte Solid(int3 p){
                (DensityProbeResult c, int i) = At(p.x, p.z);
                return c.Solid[i * H + p.y];
            }

            public ushort Voxel(int3 p){
                (DensityProbeResult c, int i) = At(p.x, p.z);
                return c.Voxels[i * H + p.y];
            }

            public int Top(int x, int z){
                (DensityProbeResult c, int i) = At(x, z);
                return c.Heightmap[i];
            }

            public CaveWorkCounters Work(){
                CaveWorkCounters sum = default;
                foreach (DensityProbeResult p in _chunks.Values) sum.Add(p.Counters.Caves);
                return sum;
            }

            public void Dispose(){
                foreach (DensityProbeResult p in _chunks.Values) p.Dispose();
            }
        }

        private static string At(uint seed, in SeaCaveSite s){
            return $"seed {seed}, {SeaCaveFinder.Names[(int)s.Kind]} at {(int2)s.At}";
        }

        private IEnumerable<(uint seed, SeaCaveSite site)> Nearest(SeaCaveKind kind, int each, Func<SeaCaveSite, bool> also = null){
            (uint, SeaCaveSite)[] found = _sites.SelectMany(p => p.Value.Where(s => s.Kind == kind && s.Room != 0 && (also == null || also(s))).Select((s, i) => (i, p.Key, s)))
                .OrderBy(x => x.i).Take(each).Select(x => (x.Key, x.s)).ToArray();
            Assert.AreEqual(each, found.Length, $"caves of the kind {kind}");
            return found;
        }

        /// <summary>The box of a cave with <paramref name="pad" /> voxels round it.</summary>
        private static void Box(in SeaCaveShapes.Space s, int pad, World world, out int3 lo, out int3 hi){
            s.Bounds(out int2 a, out int2 b);
            world.Prepare(a - pad, b + pad);
            int top = s.Sea + 2;
            for (int x = a.x; x <= b.x; x += 2)
            for (int z = a.y; z <= b.y; z += 2)
                if (s.At(x, z, out _)) top = math.max(top, world.Top(x, z));
            lo = new int3(a.x - pad, math.max(3, s.Lowest - pad), a.y - pad);
            hi = new int3(b.x + pad, math.min(H - 2, math.min(top, s.Highest) + pad), b.y + pad);
        }

        /// <summary>The caves of the seed near a cave: one volume with it.</summary>
        private SeaCaveShapes.Space[] Near(uint seed, in SeaCaveSite site){
            float2 at = site.At;
            return _sites[seed].Where(o => math.distance(o.At, at) < 260f).Select(o => SeaCaveShapes.Space.Of(o)).ToArray();
        }

        private static bool Own(SeaCaveShapes.Space[] caves, World world, int3 p, out bool link){
            int top = world.Top(p.x, p.z);
            link = false;
            foreach (SeaCaveShapes.Space s in caves){
                if (!s.At(p.x, p.z, out SeaCaveShapes.Column c)) continue;
                if (s.Under(top) && s.Opens(c, p.y, top)) return true;
                link |= s.TakesLink(c, p.y, top);
            }

            return false;
        }

        /// <summary>
        ///     Where a cave lies the sea fills it to its level and air is over that; nothing in or beside it holds water over
        ///     air or beside it; a surf cave's dry back is reached from the open sea; no other cave opens into one except by
        ///     its way inland; and no rock hangs loose in an inlet.
        /// </summary>
        [Test]
        public void Caves_HoldTheSeaAndNothingElse([Values] SeaCaveKind kind){
            Check(Nearest(kind, kind == SeaCaveKind.Surf ? 12 : 4));
        }

        /// <summary>The same for surf caves with a way inland: some of them lead into another cave.</summary>
        [Test]
        public void Links_LeadInland(){
            Assert.That(Check(Nearest(SeaCaveKind.Surf, 12, s => s.Link != 0)), Is.InRange(3, 12), "ways inland that meet a cave");
        }

        private int Check(IEnumerable<(uint seed, SeaCaveSite site)> places){
            List<string> failures = new();
            int meeting = 0;
            foreach ((uint seed, SeaCaveSite site) in places){
                SeaCaveKind kind = site.Kind;
                using World world = new(_graph, _configs[seed]);
                int before = failures.Count;
                void Fail(string what){
                    if (failures.Count < before + 6) failures.Add($"{At(seed, site)}: {what}");
                }

                SeaCaveShapes.Space s = SeaCaveShapes.Space.Of(site);
                SeaCaveShapes.Space[] caves = Near(seed, site);
                Box(s, 4, world, out int3 lo, out int3 hi);
                int own = 0, dry = 0, joined = 0;
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++){
                    int top = world.Top(x, z);
                    bool any = s.At(x, z, out SeaCaveShapes.Column c) && c.Room && s.Under(top);
                    for (int y = lo.y; y <= hi.y; y++){
                        int3 p = new(x, y, z);
                        byte solid = world.Solid(p);
                        if (any && s.Opens(c, y, top)){
                            own++;
                            if (y >= Sea) dry++;
                            if (y < Sea ? solid != CavePass.Flooded : solid != 2) Fail($"{p} is class {solid} inside the cave (ground to {top})");
                            if (y >= Sea)
                                foreach (int3 d in Six){
                                    int3 q = p + d;
                                    if (world.Solid(q) == 2 && q.y <= world.Top(q.x, q.z) && !Own(caves, world, q, out bool link) && !link) Fail($"another cave opens beside {p}, at {q}");
                                }
                        }

                        ushort v = world.Voxel(p);
                        if (v != world.Cfg.WaterVoxel) continue;
                        foreach (int3 d in Six)
                            if (d.y <= 0 && world.Voxel(p + d) == 0) Fail($"water at {p} over or beside air at {p + d}");
                    }
                }

                // From the sea before the mouth through water and air to the visitor's place.
                int3 stand = SeaCaveShapes.Stand(site), from = new((int2)(kind == SeaCaveKind.Surf ? s.Place - 15f * s.Dir : s.Shaft), Sea - 1);
                from = new int3(from.x, Sea - 1, from.y);
                if (kind != SeaCaveKind.Surf) stand = new int3((int)s.Hall.x, (int)s.Foot + 6, (int)s.Hall.y);
                bool Free(int3 p) => world.Solid(p) is 0 or 2 or CavePass.Flooded;
                HashSet<int3> seen = new();
                Queue<int3> next = new();
                if (Free(from)) next.Enqueue(from);
                seen.Add(from);
                while (next.Count > 0){
                    int3 p = next.Dequeue();
                    foreach (int3 d in Six){
                        int3 q = p + d;
                        if (math.any(q < lo) || math.any(q > hi) || q.y > Sea + 12 || !Free(q) || !seen.Add(q)) continue;
                        next.Enqueue(q);
                    }
                }

                if (!seen.Contains(stand)) Fail($"{stand} is not reached from the sea at {from}");

                // What is solid in the box hangs together with its rim; the ground has a loose voxel here and there without a cave too.
                int3 size = hi - lo + 1;
                int Index(int3 p) => ((p.x - lo.x) * size.z + p.z - lo.z) * size.y + p.y - lo.y;
                byte[] solids = new byte[size.x * size.y * size.z];
                bool[] held = new bool[solids.Length];
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++)
                for (int y = lo.y; y <= hi.y; y++){
                    int3 p = new(x, y, z);
                    solids[Index(p)] = world.Solid(p);
                    if (solids[Index(p)] != 1 || !(x == lo.x || x == hi.x || z == lo.z || z == hi.z || y == lo.y || y == hi.y)) continue;
                    held[Index(p)] = true;
                    next.Enqueue(p);
                }

                while (next.Count > 0){
                    int3 p = next.Dequeue();
                    foreach (int3 d in Six){
                        int3 q = p + d;
                        if (math.any(q < lo) || math.any(q > hi) || solids[Index(q)] != 1 || held[Index(q)]) continue;
                        held[Index(q)] = true;
                        next.Enqueue(q);
                    }
                }

                int loose = 0;
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++)
                for (int y = lo.y; y <= hi.y; y++)
                    if (solids[Index(new int3(x, y, z))] == 1 && !held[Index(new int3(x, y, z))] && s.At(x, z, out SeaCaveShapes.Column over) && over.Room && ++loose == 3)
                        Fail($"loose rock at {new int3(x, y, z)}");

                if (site.Link != 0){
                    for (int x = lo.x; x <= hi.x; x++)
                    for (int z = lo.z; z <= hi.z; z++)
                    for (int y = lo.y; y <= hi.y; y++){
                        int3 p = new(x, y, z);
                        if (world.Solid(p) != 2 || Own(caves, world, p, out bool link) || !link) continue;
                        foreach (int3 d in Six)
                            if (world.Solid(p + d) == 2 && !Own(caves, world, p + d, out bool same) && !same) joined++;
                    }
                }

                if (joined > 0) meeting++;
                CaveWorkCounters work = world.Work();
                TestContext.WriteLine($"{At(seed, site)}: {own} voxels ({dry} dry), loose {loose}, link {(site.Link == 0 ? "none" : joined > 0 ? $"meets a cave ({joined} faces)" : "dead end")}, sealed {work.SeaCaveSealVoxels}, ground {work.SeaCaveGround}, plants {work.SeaCavePlants}, highlights {work.HighlightVoxels}");
            }

            Assert.IsEmpty(failures, string.Join("\n", failures));
            return meeting;
        }

        /// <summary>Chunks laid over a cave half a chunk apart make the same voxels of it, their dress included.</summary>
        [Test]
        public void Chunks_AgreeOnACave([Values] SeaCaveKind kind){
            List<string> failures = new();
            foreach ((uint seed, SeaCaveSite site) in Nearest(kind, 3)){
                // Pools, ponds and logs pick their places by chunk.
                WorldGenConfig cfg = _configs[seed];
                cfg.Caves.FloorPools = false;
                cfg.Caves.RiverChance = 0f;
                using World a = new(_graph, cfg), b = new(_graph, cfg, N / 2);
                SeaCaveShapes.Space s = SeaCaveShapes.Space.Of(site);
                Box(s, 2, a, out int3 lo, out int3 hi);
                b.Prepare(lo.xz, hi.xz);
                bool[] near = NearRoom(s, lo, hi);
                int compared = 0, apart = 0, seal = 0, at = 0;
                HashSet<ushort> own = new(Dress(cfg.Caves.Decor.SeaCaves, false)), walls = new(Dress(cfg.Caves.Decor.SeaCaves, true));
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++){
                    bool any = s.At(x, z, out SeaCaveShapes.Column c);
                    for (int y = lo.y; y <= hi.y; y++, at++){
                        // The seal's rock lies up to two blocks beside a room.
                        if (!any && !near[at]) continue;
                        int3 p = new(x, y, z);
                        compared++;
                        if (!any) seal++;
                        ushort va = a.Voxel(p), vb = b.Voxel(p);
                        bool dress = (own.Contains(va) || own.Contains(vb)) && va != vb && !walls.Contains(va) && !walls.Contains(vb) && c.Room;
                        if (a.Solid(p) == b.Solid(p) && !dress) continue;
                        if (apart++ < 3) failures.Add($"{At(seed, site)}: {p} is class {a.Solid(p)} ({_ids.Name(va)}) and {b.Solid(p)} ({_ids.Name(vb)})");
                    }
                }

                TestContext.WriteLine($"{At(seed, site)}: {compared} voxels compared, {seal} of them beside the cave, {apart} apart");
                Assert.Greater(seal, 0);
            }

            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        /// <summary>For every voxel of the box, [x][z][y], whether one of the cave's room lies within two blocks of it on every axis.</summary>
        private static bool[] NearRoom(in SeaCaveShapes.Space s, int3 lo, int3 hi){
            const int far = 2;
            int3 size = hi - lo + 1;
            bool[] near = new bool[size.x * size.y * size.z];
            for (int x = -far; x < size.x + far; x++)
            for (int z = -far; z < size.z + far; z++){
                if (!s.At(lo.x + x, lo.z + z, out SeaCaveShapes.Column c) || !c.Room) continue;
                for (int y = -far; y < size.y + far; y++){
                    if (!s.TakesRoom(c, lo.y + y)) continue;
                    for (int nx = math.max(0, x - far); nx <= math.min(size.x - 1, x + far); nx++)
                    for (int nz = math.max(0, z - far); nz <= math.min(size.z - 1, z + far); nz++)
                    for (int ny = math.max(0, y - far); ny <= math.min(size.y - 1, y + far); ny++)
                        near[(nx * size.z + nz) * size.y + ny] = true;
                }
            }

            return near;
        }

        private static IEnumerable<ushort> Dress(SeaCaveDressConfig d, bool wall){
            VoxelIds4[] sets = wall ? new[]{ d.WallBack, d.WallLeft, d.WallFront, d.WallRight } : new[]{ d.Blocks, d.Branches, d.Fans, d.Pickles, d.Grass };
            return sets.SelectMany(s => new[]{ s.X, s.Y, s.Z, s.W }).Append(wall ? (ushort)0 : d.Sponge).Append(wall ? (ushort)0 : d.TubeSponge).Where(v => v != 0);
        }

        /// <summary>
        ///     The dress of each kind is there, and every plant stands in water on ground, or on a wall; the beach of a surf cave
        ///     holds no pool, plant or cave decor.
        /// </summary>
        [Test]
        public void Dress_StandsOnItsGround([Values] SeaCaveKind kind){
            List<string> failures = new();
            HashSet<int3> sides = new();
            foreach ((uint seed, SeaCaveSite site) in Nearest(kind, 4)){
                WorldGenConfig cfg = _configs[seed];
                SeaCaveDressConfig d = cfg.Caves.Decor.SeaCaves;
                using World world = new(_graph, cfg);
                SeaCaveShapes.Space s = SeaCaveShapes.Space.Of(site);
                Box(s, 1, world, out int3 lo, out int3 hi);
                HashSet<ushort> standing = new(Dress(d, false).Where(v => v != d.Sponge && v != d.Blocks.X && v != d.Blocks.Y && v != d.Blocks.Z && v != d.Blocks.W));
                // Where the rock of each wall fan lies: behind its front.
                Dictionary<ushort, int3> hanging = new();
                foreach ((VoxelIds4 side, int3 rock) in new[]{ (d.WallBack, new int3(0, 0, -1)), (d.WallLeft, new int3(-1, 0, 0)), (d.WallFront, new int3(0, 0, 1)), (d.WallRight, new int3(1, 0, 0)) })
                    for (int i = 0; i < d.Colours; i++) hanging[side[i]] = rock;
                Dictionary<string, int> found = new();
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++){
                    if (!s.At(x, z, out SeaCaveShapes.Column c) || !c.Room) continue;
                    for (int y = lo.y; y <= hi.y; y++){
                        int3 p = new(x, y, z);
                        ushort v = world.Voxel(p);
                        if (v == d.Sand || v == d.Gravel || v == d.Sponge || standing.Contains(v) || hanging.ContainsKey(v)){
                            string name = _ids.Name(v).Split('~')[0].Split('@')[0];
                            found[name] = found.GetValueOrDefault(name) + 1;
                        }

                        if (standing.Contains(v) && world.Solid(p - new int3(0, 1, 0)) != 1) failures.Add($"{At(seed, site)}: {_ids.Name(v)} at {p} stands on nothing");
                        if (hanging.TryGetValue(v, out int3 rock)){
                            sides.Add(rock);
                            ushort behind = world.Voxel(p + rock);
                            if (behind != d.Blocks.X && behind != d.Blocks.Y && behind != d.Blocks.Z && behind != d.Blocks.W) failures.Add($"{At(seed, site)}: {_ids.Name(v)} at {p} hangs on {_ids.Name(behind)}");
                        }

                        if (kind == SeaCaveKind.Surf && y >= Sea && y <= world.Top(x, z) && s.TakesRoom(c, y) && v != 0) failures.Add($"{At(seed, site)}: {_ids.Name(v)} at {p} in the cave's air");
                    }
                }

                TestContext.WriteLine($"{At(seed, site)}: {string.Join(", ", found.OrderByDescending(f => f.Value).Select(f => $"{f.Value} {f.Key}"))}");
                Assert.IsTrue(found.ContainsKey("std:Sand"), "sand");
                if (kind == SeaCaveKind.Surf) Assert.IsTrue(found.ContainsKey("std:Gravel"), "gravel");
                else Assert.IsTrue(found.Keys.Any(k => k.StartsWith("std:Coral")), "corals");
            }

            Assert.IsEmpty(failures, string.Join("\n", failures.Take(12)));
            if (kind == SeaCaveKind.BlueHole) Assert.AreEqual(4, sides.Count, "fans on the walls of all four sides");
        }

        /// <summary>The flora's carved test outside a chunk says what the chunk that owns the voxel carved, on every chunk a cave touches.</summary>
        [Test]
        public void FloraTest_SaysWhatTheOwnerCarves([Values] SeaCaveKind kind){
            const int reach = FloraPass.ProbeReach, side = N + 2 * reach, depth = FloraPass.ProbeDepth;
            int compared = 0, carved = 0;
            List<string> failures = new();
            foreach ((uint seed, SeaCaveSite site) in Nearest(kind, 2)){
                using World world = new(_graph, _configs[seed], 0, true);
                SeaCaveShapes.Space.Of(site).Bounds(out int2 lo, out int2 hi);
                int2 first = (int2)math.floor((float2)(lo - reach) / N) * N, last = (int2)math.floor((float2)(hi + reach) / N) * N;
                for (int cx = first.x; cx <= last.x; cx += N)
                for (int cz = first.y; cz <= last.y; cz += N){
                    DensityProbeResult a = world.Chunk(new int2(cx, cz));
                    for (int x = -reach; x < N + reach; x++)
                    for (int z = -reach; z < N + reach; z++){
                        if (x >= 0 && x < N && z >= 0 && z < N) continue;
                        int2 at = new(cx + x, cz + z), origin = (int2)math.floor((float2)at / N) * N;
                        DensityProbeResult b = world.Chunk(origin);
                        for (int k = 0; k < depth; k++){
                            byte got = a.RingCarved[((x + reach) * side + z + reach) * depth + k], owner = b.OwnRaw[((at.x - origin.x) * N + at.y - origin.y) * depth + k];
                            compared++;
                            if (owner == 1) carved++;
                            // 255: the ring has no ground there.
                            if ((got == 255 ? 0 : got) != (owner == 1 ? 1 : 0) && failures.Count < 12) failures.Add($"{At(seed, site)}: column {at}, {k} under the top: {got} from chunk ({cx}, {cz}), {owner} from its own");
                        }
                    }
                }
            }

            TestContext.WriteLine($"{compared} voxels compared, {carved} carved");
            Assert.Greater(carved, 0);
            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        /// <summary>The chances at 0 leave no room, and a world without sea caves has neither kind.</summary>
        [Test]
        public void Chances_SwitchTheKindsOff(){
            (uint seed, SeaCaveSite site) = Nearest(SeaCaveKind.Surf, 1).Single();
            WorldGenConfig cfg = _configs[seed];
            int2 origin = (int2)math.floor(site.At / N) * N;
            using (DensityProbeResult on = DensityProbe.Run(_graph, cfg, origin)) Assert.Greater(on.Counters.Caves.SeaRoomVoxels, 0);
            cfg.Caves.SurfCaveChance = cfg.Caves.SeaHoleChance = 0f;
            using DensityProbeResult none = DensityProbe.Run(_graph, cfg, origin);
            Assert.AreEqual(0, none.Counters.Caves.SeaRooms);
            cfg = _configs[seed];
            cfg.Caves.SeaCaves = false;
            using DensityProbeResult off = DensityProbe.Run(_graph, cfg, origin);
            Assert.AreEqual(0, off.Counters.Caves.SeaRooms + off.Counters.Caves.SeaCaves);
        }
    }
}
