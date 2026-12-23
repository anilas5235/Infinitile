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
    public class SurfaceHintTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>Half the side of the square searched per seed.</summary>
        private const int Half = 6144;

        private CompiledNoiseGraph _graph;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _dolines = new();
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
                _dolines[seed] = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1)).Where(f => f.Type == _type && math.all(f.Centre >= -Half) && math.all(f.Centre < Half))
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
                shipped.Caves.Decor.DolineRock = null;
                Assert.AreNotEqual(json, shipped.ToCanonicalJson(), "the doline's rock takes part in the manifest");
            }
            finally{
                UnityEngine.Object.DestroyImmediate(shipped);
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
                    float[] at = GraphEvaluator.SamplePoints(_graph, seed, new[]{ Read(f) }, new[]{ GraphOutputs.KarstGallery, GraphOutputs.KarstGalleryLevel }, out _);
                    Assert.LessOrEqual(at[0], DolineShapes.GalleryMax, At(seed, f));
                    Assert.AreEqual(math.floor(at[1]) - 1f, f.Foot, At(seed, f));
                    Assert.That(f.Depth, Is.InRange(DolineShapes.DepthMin, DolineShapes.DepthMax), At(seed, f));
                    for (int j = 0; j < i; j++) Assert.GreaterOrEqual(math.distance((float2)own[j].Centre, f.Centre), 180f, At(seed, f));
                }
            }

            TestContext.WriteLine($"{all} on {land:0} km²: {all / land:0.00} per km² of old-sea land");
            Assert.That(all / land, Is.InRange(.8, 2.2));
        }

        /// <summary>The chunks at every end of a doline list it with the same record.</summary>
        [Test]
        public void Dolines_AreTheSameInEveryChunk(){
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
                List<int> rim = new(), bowl = new();
                int limestone = 0, ring = 0, wet = 0;
                string other = "";
                for (int x = f.Centre.x - f.ShapeRadius - 4; x <= f.Centre.x + f.ShapeRadius + 4; x++)
                for (int z = f.Centre.y - f.ShapeRadius - 4; z <= f.Centre.y + f.ShapeRadius + 4; z++){
                    float r = math.distance(new float2(x, z), f.Centre);
                    int top = b.Top[b.Column(x, z)];
                    if (r > f.ShapeRadius && r < f.ShapeRadius + 3) rim.Add(top);
                    if (r > f.Crater + 1.5f && r < f.Crater + 3.5f) bowl.Add(top);
                    if (!DolineShapes.Bare(f, x - f.Centre.x, z - f.Centre.y) || b.Solid[b.Column(x, z) * H + top] != 1) continue;
                    ring++;
                    if (b.At(x, top, z) == rock) limestone++;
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

        // ---- The rooted trees --------------------------------------------------------------------------------------------

        /// <summary>
        ///     With the roots on, the only voxels that change are rock and soil under a tree turned to rooted soil and air under a
        ///     cave's ceiling turned to roots; every root hangs from rock, soil or another root and has air under the last one.
        /// </summary>
        [Test]
        [Timeout(600000)]
        public void Roots_OnlyChangeTheGroundUnderATree_AndHangFromACeiling(){
            WorldGenConfig cfg = _configs[DensityFixture.Seed], off = cfg;
            CaveDecorConfig decor = cfg.Caves.Decor;
            Assert.AreNotEqual(0, decor.RootSoil);
            Assert.AreNotEqual(0, decor.Roots);
            off.Caves.Decor.RootSoil = 0;
            off.Caves.Decor.Roots = 0;
            // The roots come before the decor, whose pieces then find another ceiling.
            HashSet<ushort> pieces = new(decor.Plants.SelectMany(p => new[]{ p.Voxels.X, p.Voxels.Y, p.Voxels.Z, p.Voxels.W })
                .Concat(decor.Speleothems.SelectMany(p => Enumerable.Range(0, 4).SelectMany(k => new[]{ p.Up[k], p.Down[k] }))).Append(decor.GlowWorm));
            pieces.Remove(0);
            pieces.Remove(decor.Roots);
            long trunks = 0;
            int soil = 0, roots = 0, chunks = 0;
            List<string> spots = new();
            for (int cx = -4; cx < 4; cx++)
            for (int cz = -4; cz < 4; cz++)
                foreach (int2 centre in new[]{ new int2(1728, -3456), new int2(-2304, 1152) }){
                    int2 origin = centre + new int2(cx, cz) * N;
                    using DensityProbeResult a = DensityProbe.Run(_graph, cfg, origin);
                    if (a.Counters.Flora.RootedTrunks == 0) continue;
                    using DensityProbeResult b = DensityProbe.Run(_graph, off, origin);
                    trunks += a.Counters.Flora.RootedTrunks;
                    chunks++;
                    int before = roots;
                    for (int i = 0; i < a.Voxels.Length; i++){
                        ushort v = a.Voxels[i], was = b.Voxels[i];
                        if (v == was || pieces.Contains(v)) continue;
                        if (pieces.Contains(was)) was = 0;
                        if (v == was) continue;
                        int2 w = origin + new int2(i / H / N, i / H % N);
                        if (v == decor.RootSoil){
                            soil++;
                            Assert.AreNotEqual(0, was, $"rooted soil in the air at {w}, y {i % H}");
                            Assert.AreNotEqual(cfg.WaterVoxel, was);
                        }
                        else{
                            Assert.AreEqual(decor.Roots, v, $"another voxel changed at {w}, y {i % H}: {_ids.Name(was)} to {_ids.Name(v)}");
                            roots++;
                            if (roots == before + 1 && spots.Count < 12) spots.Add($"({w.x}, {i % H}, {w.y}) under ground {b.Heightmap[i / H]}");
                            Assert.AreEqual(0, was, $"roots in {_ids.Name(was)} at {w}, y {i % H}");
                            Assert.AreNotEqual(0, a.Voxels[i + 1], $"roots hang from nothing at {w}, y {i % H}");
                            Assert.AreNotEqual(cfg.WaterVoxel, a.Voxels[i - 1], $"roots touch water at {w}, y {i % H}");
                        }
                    }
                }

            TestContext.WriteLine($"{trunks} rooted trunk columns in {chunks} of 128 chunks: {soil} rooted soil, {roots} roots; at {string.Join(", ", spots)}");
            Assert.Greater(trunks, 10);
            Assert.Greater(roots, 20);
        }
    }
}
