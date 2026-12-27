using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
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
    ///     What shows the caves from above (§10.19): the dolines of the karst land on the shipped settings and the five report
    ///     seeds (where they lie, that every chunk lists the same ones, that their shaft reaches a cave), and the roots of the
    ///     trees over mossy caves.
    /// </summary>
    [Category(TestAreas.Caves)]
    public class SurfaceHintTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>Half the side of the square searched per seed.</summary>
        private const int Half = 6144;

        private CompiledNoiseGraph _graph;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _dolines = new();

        /// <summary>Every other feature with a shape of its own on the seeds' squares, members included.</summary>
        private readonly Dictionary<uint, Feature[]> _others = new();

        private FixtureVoxelIds _ids;
        private int _type;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            _ids = new FixtureVoxelIds();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, _ids.Id, Allocator.Persistent, _ids.VariantOf, _ids.InLiquidOf, _ids.LayersOf);
                cfg.Seed = seed;
                DensityFixture.UseShippedSurface(ref cfg, _graph);
                _configs[seed] = cfg;
                _type = cfg.Features.TypeIndex("doline");
                Assert.GreaterOrEqual(_type, 0, "the shipped settings have a doline row");
                Feature[] found = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1));
                // A cave highlight lies deep under the ground, so a doline may stand over it.
                _others[seed] = found.Where(f => f.Type != _type && f.ShapeRadius > 0 && _configs[seed].Features.Types[f.Type].Shape != (byte)FeatureShape.Highlight).ToArray();
                _dolines[seed] = found.Where(f => f.Type == _type && math.all(f.Centre >= -Half) && math.all(f.Centre < Half))
                    .OrderBy(f => math.lengthsq((float2)f.Centre)).ToArray();
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        private static string At(uint seed, in Feature f){
            return $"seed {seed}, doline at {f.Centre}";
        }

        /// <summary>The dolines the voxel tests build: the nearest of every seed.</summary>
        private IEnumerable<(uint seed, Feature f)> Built(int perSeed){
            return BiomeWorldReport.Seeds.SelectMany(s => _dolines[s].Take(perSeed).Select(f => (s, f)));
        }

        /// <summary>The lattice point doline <paramref name="f" /> was read at: its middle lies half a lattice cell beside it.</summary>
        private static int2 Read(Feature f){
            return new[]{ new int2(2, 2), new int2(-2, 2), new int2(2, -2), new int2(-2, -2) }.Select(d => f.Centre + d)
                .First(p => DolineShapes.Middle(new Feature{ Hash = f.Hash, Centre = p }).Equals(f.Centre));
        }

        // ---- The dolines -------------------------------------------------------------------------------------------------

        /// <summary>The shipped row passes the validator, which refuses a bowl past its probes and weights the shape does not use.</summary>
        [Test]
        public void Row_IsValid(){
            WorldGenSettings shipped = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath));
            try{
                CollectionAssert.IsEmpty(FeatureRules.Errors(shipped.Features).ToArray());
                FeatureType row = shipped.Features.Single(f => f.Shape == FeatureShape.Doline);
                Assert.IsTrue(row.ConditionsFirst);
                int radius = row.ShapeRadiusMax;
                row.ShapeRadiusMax = DolineShapes.RadiusMax + 1;
                StringAssert.Contains("on a doline row", string.Join("\n", FeatureRules.Errors(shipped.Features)));
                row.ShapeRadiusMax = radius;
                string json = shipped.ToCanonicalJson();
                CollectionAssert.IsEmpty(FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves).ToArray());
                shipped.Caves.Decor.DolineRock = null;
                StringAssert.Contains("needs Caves.Decor.DolineRock", string.Join("\n", FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves)));
                shipped.Caves.Enabled = false;
                StringAssert.Contains("needs Caves.Enabled", string.Join("\n", FeatureRules.DressErrors(shipped.Features, shipped.Volcano, shipped.Caves)));
                shipped.Caves.Enabled = true;
                Assert.AreNotEqual(json, shipped.ToCanonicalJson(), "the doline's rock takes part in the manifest");
            }
            finally{
                UnityEngine.Object.DestroyImmediate(shipped);
            }
        }

        /// <summary>A graph without the galleries' level is refused by name, instead of a world without dolines.</summary>
        [Test]
        public void Row_NeedsTheGalleriesOfTheGraph(){
            NoiseGraph graph = NoiseGraphJson.Parse(ShippedNoiseGraph.LoadJson());
            Assert.IsTrue(graph.Outputs.Remove(GraphOutputs.KarstGalleryLevel));
            GraphCompileResult r = GraphCompiler.Compile(NoiseGraphJson.Write(graph), "no-galleries.json");
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            FeatureConfig features = _configs[DensityFixture.Seed].Features;
            try{
                StringAssert.Contains(GraphOutputs.KarstGalleryLevel, FeatureList.Bind(features, r.Graph));
            }
            finally{
                r.Graph.Dispose();
                Assert.IsNull(FeatureList.Bind(features, _graph));
            }
        }

        /// <summary>One to two dolines per km² of old-sea land on the five seeds, single, over a gallery, on fairly flat ground above the rivers.</summary>
        [Test]
        public void Dolines_AreRare_AndLieOverAGallery(){
            int all = 0;
            double land = 0;
            foreach (uint seed in BiomeWorldReport.Seeds){
                Feature[] own = _dolines[seed];
                const int step = 64;
                int2[] grid = Enumerable.Range(0, 2 * Half / step * (2 * Half / step)).Select(i => new int2(i % (2 * Half / step), i / (2 * Half / step)) * step - Half).ToArray();
                float[] v = GraphEvaluator.SamplePoints(_graph, seed, grid, new[]{ GraphOutputs.CaveKarst, GraphOutputs.SurfaceUnfeatured }, out _);
                double km2 = Enumerable.Range(0, grid.Length).Count(i => v[2 * i] >= .5f && v[2 * i + 1] > DolineShapes.MinGround) * (double)step * step / 1e6;
                all += own.Length;
                land += km2;
                TestContext.WriteLine($"seed {seed}: {own.Length} dolines on {km2:0.0} km² of old-sea land ({own.Length / math.max(km2, .01):0.00} per km²), the nearest " +
                                      string.Join(", ", own.Take(4).Select(f => $"{f.Centre} (r {f.ShapeRadius}, depth {f.Depth:0.0}, ground {f.BaseY:0}, shaft to {f.Foot:0})")));
                for (int i = 0; i < own.Length; i++){
                    Feature f = own[i];
                    float[] at = GraphEvaluator.SamplePoints(_graph, seed, new[]{ Read(f) }, new[]{ GraphOutputs.KarstGallery, GraphOutputs.KarstGalleryLevel, GraphOutputs.CaveKarst }, out _);
                    // Where the province thins out the gallery closes, and the shaft would end in rock.
                    Assert.GreaterOrEqual(at[2], .8f, At(seed, f));
                    Assert.LessOrEqual(at[0], DolineShapes.GalleryMax, At(seed, f));
                    Assert.AreEqual(math.floor(at[1]) - 1f, f.Foot, At(seed, f));
                    Assert.That(f.Depth, Is.InRange(DolineShapes.DepthMin, DolineShapes.DepthMax), At(seed, f));
                    for (int j = 0; j < i; j++) Assert.GreaterOrEqual(math.distance((float2)own[j].Centre, f.Centre), 180f, At(seed, f));
                }
            }

            TestContext.WriteLine($"{all} on {land:0} km²: {all / land:0.00} per km² of old-sea land");
            Assert.That(all / land, Is.InRange(.8, 2.2));
        }

        /// <summary>
        ///     No doline cuts into a volcano, its cinder cones or the fields at its foot: the row keeps clear of volcanoes. The small
        ///     features far from one (plugs, maars, geothermal fields) are too rare on karst land for a check of their own.
        /// </summary>
        [Test]
        public void Dolines_KeepClearOfVolcanoes(){
            int apart = 0, all = 0;
            foreach (uint seed in BiomeWorldReport.Seeds)
                foreach (Feature f in _dolines[seed]){
                    all++;
                    foreach (Feature o in _others[seed]){
                        float gap = math.distance((float2)f.Centre, o.Centre) - f.ShapeRadius - o.ShapeRadius;
                        if (gap > 0f) continue;
                        FeatureTypeDef t = _configs[seed].Features.Types[o.Type];
                        Assert.IsFalse(o.IsMember || t.Shape == (byte)FeatureShape.Volcano, $"{At(seed, f)}: {t.Name} at {o.Centre}, radius {o.ShapeRadius}");
                        TestContext.WriteLine($"{At(seed, f)}: {t.Name} at {o.Centre}, radius {o.ShapeRadius}");
                        apart++;
                    }
                }

            TestContext.WriteLine($"{apart} of {all} dolines meet a small feature");
            Assert.LessOrEqual(apart, all / 50);
        }

        /// <summary>The chunks at every end of a doline list it with the same record.</summary>
        [Test]
        public void Dolines_AreTheSameInEveryChunk(){
            // The timing rows of the surface hints time chunks that have them.
            foreach (int2 chunk in DensityFixture.Dolines)
                Assert.IsTrue(_dolines[DensityFixture.Seed].Any(f => math.all((int2)math.floor((float2)f.Centre / N) == chunk)), $"no doline in the timed chunk {chunk}");
            foreach ((uint seed, Feature f) in Built(6))
                for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++){
                    int2 origin = (int2)math.floor((float2)(f.Centre + new int2(x, z) * f.ShapeRadius) / N) * N;
                    using DensityProbeResult p = DensityProbe.Run(_graph, _configs[seed], origin, DensityChunk.PassP1);
                    Feature[] same = Enumerable.Range(0, p.FeatureCount).Select(i => p.Features[i]).Where(o => o.Type == _type && o.Centre.Equals(f.Centre)).ToArray();
                    Assert.AreEqual(1, same.Length, $"{At(seed, f)}: the chunk at {origin}");
                    Assert.AreEqual(f, same[0], $"{At(seed, f)}: the chunk at {origin} has another record");
                }
        }

        /// <summary>A square of whole chunks round a point, with its voxels and solids by world position.</summary>
        private sealed class Block{
            public int2 Lo;
            public int Size;
            public ushort[] Voxels;
            public byte[] Solid;
            public short[] Top;

            public int Column(int x, int z){
                return (x - Lo.x) * Size + z - Lo.y;
            }

            public bool Has(int x, int z){
                return x >= Lo.x && z >= Lo.y && x < Lo.x + Size && z < Lo.y + Size;
            }

            public ushort At(int x, int y, int z){
                return Voxels[Column(x, z) * H + y];
            }
        }

        private Block Build(in WorldGenConfig cfg, int2 centre, int reach){
            int2 lo = (int2)math.floor((float2)(centre - reach) / N) * N, hi = (int2)math.floor((float2)(centre + reach) / N) * N;
            int size = math.max(hi.x - lo.x, hi.y - lo.y) + N;
            Block b = new(){ Lo = lo, Size = size, Voxels = new ushort[size * size * H], Solid = new byte[size * size * H], Top = new short[size * size] };
            for (int cx = 0; cx < size; cx += N)
            for (int cz = 0; cz < size; cz += N){
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, lo + new int2(cx, cz));
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int from = (x * N + z) * H, to = ((cx + x) * size + cz + z) * H;
                    NativeArray<ushort>.Copy(p.Voxels, from, b.Voxels, to, H);
                    NativeArray<byte>.Copy(p.Solid, from, b.Solid, to, H);
                    b.Top[(cx + x) * size + cz + z] = p.Heightmap[x * N + z];
                }
            }

            return b;
        }

        /// <summary>
        ///     The bowl lies clearly under its rim, the shaft in its middle is open from the sky to its foot and dry, with
        ///     limestone round its mouth, and at least nineteen of twenty lead into a cave of a thousand voxels or more.
        /// </summary>
        [Test]
        [Timeout(600000)]
        public void Dolines_LeadIntoACave(){
            int all = 0, open = 0;
            foreach ((uint seed, Feature f) in Built(5)){
                WorldGenConfig cfg = _configs[seed];
                Block b = Build(cfg, f.Centre, 40);
                ushort rock = cfg.Caves.Decor.DolineRock, lava = cfg.Caves.LavaVoxel;
                HashSet<ushort> limes = cfg.Caves.LimeOre.Where(v => v != 0).ToHashSet();
                List<int> rim = new(), bowl = new();
                int limestone = 0, ring = 0, wet = 0;
                string other = "";
                for (int x = f.Centre.x - f.ShapeRadius - 4; x <= f.Centre.x + f.ShapeRadius + 4; x++)
                for (int z = f.Centre.y - f.ShapeRadius - 4; z <= f.Centre.y + f.ShapeRadius + 4; z++){
                    float r = math.distance(new float2(x, z), f.Centre);
                    int top = b.Top[b.Column(x, z)];
                    if (r > f.ShapeRadius && r < f.ShapeRadius + 3) rim.Add(top);
                    if (r < f.Crater + 2f) bowl.Add(top);
                    if (!DolineShapes.Bare(f, x - f.Centre.x, z - f.Centre.y) || b.Solid[b.Column(x, z) * H + top] != 1) continue;
                    ring++;
                    if (b.At(x, top, z) == rock || limes.Contains(b.At(x, top, z))) limestone++;
                    else other = _ids.Name(b.At(x, top, z));
                }

                // The shaft, layer by layer round its axis, then everything it opens to below its foot's top.
                Queue<int3> queue = new();
                HashSet<int3> seen = new();
                int closed = 0;
                for (int y = (int)f.Foot; y <= (int)f.Top; y++){
                    float3 axis = DolineShapes.Shaft(f, y);
                    int3 at = new((int)math.round(axis.x), y, (int)math.round(axis.y));
                    ushort v = b.At(at.x, at.y, at.z);
                    if (v == cfg.WaterVoxel || v == lava) wet++;
                    else if (b.Solid[b.Column(at.x, at.z) * H + at.y] == 1) closed++;
                    else if (y <= (int)f.Foot + 4 && seen.Add(at)) queue.Enqueue(at);
                }

                while (queue.Count > 0 && seen.Count < 6000){
                    int3 q = queue.Dequeue();
                    foreach (int3 d in new[]{ new int3(1, 0, 0), new int3(-1, 0, 0), new int3(0, 1, 0), new int3(0, -1, 0), new int3(0, 0, 1), new int3(0, 0, -1) }){
                        int3 n = q + d;
                        if (!b.Has(n.x, n.z) || n.y < 1 || n.y > f.Foot + 14 || b.Solid[b.Column(n.x, n.z) * H + n.y] == 1 || b.At(n.x, n.y, n.z) == cfg.WaterVoxel) continue;
                        if (seen.Add(n)) queue.Enqueue(n);
                    }
                }

                rim.Sort();
                bowl.Sort();
                int deep = rim[rim.Count / 2] - bowl[bowl.Count / 2];
                all++;
                if (seen.Count >= 1000 && closed == 0) open++;
                TestContext.WriteLine($"{At(seed, f)}: rim {rim[rim.Count / 2]}, {deep} deep (planned {f.Depth:0.0}), shaft {f.Top - f.Foot:0} long, {closed} closed and {wet} wet layers, " +
                                      $"{limestone} of {ring} bare columns limestone {other}, {seen.Count} voxels of cave; ground at the rim " +
                                      string.Join(", ", new[]{ new int2(-1, 0), new int2(1, 0), new int2(0, -1), new int2(0, 1) }.Select(d => f.Centre + d * (f.ShapeRadius + 1)).Select(p => $"{p.x} {b.Top[b.Column(p.x, p.y)]} {p.y}")));
                Assert.AreEqual(0, wet, $"{At(seed, f)}: liquid in the shaft");
                Assert.GreaterOrEqual(deep, 3, $"{At(seed, f)}: no bowl");
                Assert.GreaterOrEqual(limestone, .95f * ring, $"{At(seed, f)}: the ribs are not limestone");
            }

            Assert.GreaterOrEqual(all, 12);
            Assert.GreaterOrEqual(open, .95f * all, "shafts that lead into a cave");
        }

        /// <summary>
        ///     Against the same chunks without the dolines' limestone: an ore in a shaft's wall or a rib takes its limestone version, one
        ///     that has it already stays, and everything else that changes becomes limestone.
        /// </summary>
        [Test]
        public void Dolines_KeepTheirOres(){
            WorldGenConfig cfg = _configs[DensityFixture.Seed], bare = cfg;
            bare.Caves.Decor.DolineRock = 0;
            ushort rock = cfg.Caves.Decor.DolineRock;
            HashSet<ushort> versions = cfg.Caves.LimeOre.Where(v => v != 0).ToHashSet();
            int limestone = 0, ores = 0, kept = 0;
            List<string> wrong = new();
            foreach (Feature f in _dolines[DensityFixture.Seed].Take(12)){
                Block without = Build(bare, f.Centre, f.ShapeRadius), with = Build(cfg, f.Centre, f.ShapeRadius);
                float wall = f.Crater + DolineShapes.ShaftPad;
                for (int i = 0; i < with.Voxels.Length; i++){
                    ushort was = without.Voxels[i], now = with.Voxels[i];
                    int3 at = new(with.Lo.x + i / H / with.Size, i % H, with.Lo.y + i / H % with.Size);
                    ushort version = was < cfg.Caves.LimeOre.Length ? cfg.Caves.LimeOre[was] : (ushort)0;
                    if (was == now){
                        // Counted near the shaft only: the rest of the chunk has its own.
                        if (versions.Contains(was) && at.y >= f.Foot && math.distance(at.xz, f.Centre) < wall) kept++;
                        continue;
                    }

                    // The plants on the walls ask for the rock under them, so other rock has other ones.
                    if (!TreeRoots.Takes(was, cfg) && !TreeRoots.Takes(now, cfg)) continue;
                    if (version != 0 && now == version) ores++;
                    else if (version == 0 && !versions.Contains(was) && now == rock) limestone++;
                    else wrong.Add($"{_ids.Name(was)} -> {_ids.Name(now)} at {at}");
                }
            }

            TestContext.WriteLine($"{limestone} voxels to limestone, {ores} ores to their version, {kept} versions beside the shafts stay");
            Assert.IsEmpty(wrong, string.Join("\n", wrong.Take(12)));
            Assert.Greater(limestone, 0);
            Assert.Greater(ores, 0);
            Assert.Greater(kept, 100, "the ores that stood in limestone already stay");
        }

        // ---- The rooted trees --------------------------------------------------------------------------------------------

        /// <summary>
        ///     With the roots on, the only voxels that change are rock and soil turned to rooted soil and air turned to roots, all
        ///     within reach of a trunk; every string of roots hangs from rock, soil or rooted soil, has air under it,
        ///     is at most three pieces long (DEC-1107) and is made of the base, a middle and the tip, a single one of the tip
        ///     alone. Some trees at a chunk's edge have roots in both chunks.
        /// </summary>
        [Test]
        [Timeout(600000)]
        public void Roots_OnlyChangeTheGroundUnderATree_AndHangFromACeiling(){
            WorldGenConfig cfg = _configs[DensityFixture.Seed], off = cfg;
            CaveDecorConfig decor = cfg.Caves.Decor;
            Assert.AreNotEqual(0, decor.RootSoil);
            Assert.AreNotEqual(0, decor.Roots);
            Assert.AreEqual(("std:HangingRootsBase", "std:HangingRoots", "std:HangingRootsTip"), (_ids.Name(decor.RootsBase), _ids.Name(decor.Roots), _ids.Name(decor.RootsTip)));
            off.Caves.Decor.RootSoil = 0;
            off.Caves.Decor.Roots = 0;
            // The roots come before the decor, whose pieces then find another ceiling.
            HashSet<ushort> pieces = new(decor.Plants.SelectMany(p => new[]{ p.Voxels.X, p.Voxels.Y, p.Voxels.Z, p.Voxels.W })
                .Concat(decor.Speleothems.SelectMany(p => Enumerable.Range(0, 4).SelectMany(k => new[]{ p.Up[k], p.Down[k] }))).Append(decor.GlowWorm));
            pieces.Remove(0);
            pieces.Remove(decor.RootsTip);
            Dictionary<ushort, bool> log = new();
            int soil = 0, roots = 0, across = 0, trees = 0, bases = 0, middles = 0;
            List<string> spots = new();
            Dictionary<int2, int> chunks = new();
            foreach (int2 centre in new[]{ new int2(1728, -3456), new int2(-2304, 1152) }){
                const int half = 4 * N - 1, reach = TreeRoots.Reach;
                Block a = Build(cfg, centre, half), b = Build(off, centre, half);
                // The columns with a trunk that starts within two blocks over the ground, and those with new roots under a ceiling.
                HashSet<int2> trunks = new(), hung = new();
                for (int x = a.Lo.x; x < a.Lo.x + a.Size; x++)
                for (int z = a.Lo.y; z < a.Lo.y + a.Size; z++){
                    int top = a.Top[a.Column(x, z)];
                    for (int y = top; y <= math.min(H - 1, top + 2); y++){
                        ushort v = a.At(x, y, z);
                        if (!log.TryGetValue(v, out bool is_)) log[v] = is_ = v != 0 && _ids.Name(v).Contains("Log");
                        if (is_) trunks.Add(new int2(x, z));
                    }
                }

                for (int x = a.Lo.x + reach; x < a.Lo.x + a.Size - reach; x++)
                for (int z = a.Lo.y + reach; z < a.Lo.y + a.Size - reach; z++){
                    bool changed = false;
                    for (int y = 1; y < H - 1; y++){
                        ushort v = a.At(x, y, z), was = b.At(x, y, z);
                        if (v == was || pieces.Contains(v)) continue;
                        // A single root of the decor gives way to a longer string.
                        if (pieces.Contains(was) || TreeRoots.IsRoots(was, decor)) was = 0;
                        if (v == was) continue;
                        string at = $"({x}, {y}, {z})";
                        changed = true;
                        if (v == decor.RootSoil){
                            soil++;
                            Assert.IsTrue(TreeRoots.Takes(was, cfg), $"rooted soil in place of {_ids.Name(was)} at {at}");
                            continue;
                        }

                        Assert.IsTrue(TreeRoots.IsRoots(v, decor), $"another voxel changed at {at}: {_ids.Name(was)} to {_ids.Name(v)}");
                        Assert.AreEqual(0, was, $"roots in {_ids.Name(was)} at {at}");
                        roots++;
                        int2 owner = (int2)math.floor(new float2(x, z) / N);
                        chunks[owner] = chunks.TryGetValue(owner, out int hanging) ? hanging + 1 : 1;
                        if (hung.Add(new int2(x, z)) && spots.Count < 12) spots.Add($"{at} under ground {a.Top[a.Column(x, z)]}");
                        ushort over = a.At(x, y + 1, z), under = a.At(x, y - 1, z);
                        bool first = !TreeRoots.IsRoots(over, decor), last = !TreeRoots.IsRoots(under, decor);
                        Assert.AreEqual(_ids.Name(last ? decor.RootsTip : first ? decor.RootsBase : decor.Roots), _ids.Name(v), $"the piece at {at}");
                        int length = 1;
                        while (first && y - length > 0 && TreeRoots.IsRoots(a.At(x, y - length, z), decor)) length++;
                        Assert.LessOrEqual(length, 3, $"the length of the roots from {at} down");
                        if (v == decor.RootsBase) bases++;
                        if (v == decor.Roots) middles++;
                        Assert.IsTrue(!first || TreeRoots.Takes(over, cfg) || over == decor.RootSoil, $"roots hang from {_ids.Name(over)} at {at}");
                        Assert.IsTrue(under == 0 || !last || pieces.Contains(under), $"{_ids.Name(under)} under the roots at {at}");
                    }

                    if (!changed) continue;
                    bool near = false;
                    for (int dx = -reach; dx <= reach && !near; dx++)
                    for (int dz = -reach; dz <= reach && !near; dz++)
                        near = math.abs(dx) + math.abs(dz) <= 3 && trunks.Contains(new int2(x + dx, z + dz));
                    Assert.IsTrue(near, $"no trunk within reach of the roots in column ({x}, {z})");
                }

                foreach (int2 t in trunks){
                    int2 chunk = (int2)math.floor((float2)t / N);
                    int here = 0, there = 0;
                    for (int dx = -reach; dx <= reach; dx++)
                    for (int dz = -reach; dz <= reach; dz++){
                        int2 c = t + new int2(dx, dz);
                        if (math.abs(dx) + math.abs(dz) > 3 || !hung.Contains(c)) continue;
                        if (((int2)math.floor((float2)c / N)).Equals(chunk)) here++;
                        else there++;
                    }

                    if (here > 0) trees++;
                    if (here > 0 && there > 0) across++;
                }
            }

            TestContext.WriteLine($"{trees} trunk columns with roots, {across} with roots on both sides of a chunk's edge: {soil} rooted soil, {roots} roots ({bases} bases, {middles} middles); at {string.Join(", ", spots)}");
            TestContext.WriteLine($"roots per chunk: {string.Join(", ", chunks.OrderByDescending(p => p.Value).Take(12).Select(p => $"({p.Key.x}, {p.Key.y}) {p.Value}"))}");
            // The timing rows of the surface hints time chunks that have them.
            foreach (int2 chunk in DensityFixture.RootedTrees) Assert.IsTrue(chunks.ContainsKey(chunk), $"no roots in the timed chunk {chunk}");
            Assert.Greater(trees, 10);
            Assert.Greater(roots, 20);
            Assert.Greater(bases, 0, "roots of two pieces");
            Assert.Greater(middles, 0, "roots of three pieces");
            Assert.Greater(across, 0, "a tree at a chunk's edge");
        }
    }
}
