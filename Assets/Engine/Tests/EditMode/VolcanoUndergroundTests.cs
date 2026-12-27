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
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The land volcano's underground (§10.18, DEC-569, DEC-813…818, AD-218…224) on the shipped settings and five seeds:
    ///     the chunk borders, the chamber full of lava inside its ellipsoid, the active pipe from the chamber
    ///     to the lava lake, the plug and the dykes as cone rock, the lava tubes passable under the surface with their mouths
    ///     and skylights and away from water, their node surface, and the work counters.
    /// </summary>
    [Category(TestAreas.Geology)]
    public class VolcanoUndergroundTests{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Half = 16000;

        private CompiledNoiseGraph _graph;
        private FixtureVoxelIds _ids;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();
        private readonly Dictionary<uint, Feature[]> _lists = new();
        private int _type;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            Assert.IsNotNull(shipped);
            _ids = new FixtureVoxelIds();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, _ids.Id, Allocator.Persistent);
                cfg.Seed = seed;
                DensityFixture.UseShippedSurface(ref cfg, _graph);
                _configs[seed] = cfg;
                _type = cfg.Features.TypeIndex("volcano");
                Assert.GreaterOrEqual(_type, 0, "the shipped settings have a volcano row");
                _lists[seed] = FeatureList.Find(_graph, cfg, new int2(-Half), new int2(Half - 1));
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        private IEnumerable<(uint seed, Feature f)> All(){
            foreach (uint seed in BiomeWorldReport.Seeds)
            foreach (Feature f in _lists[seed])
                if (f.Type == _type && !f.IsMember && math.all(f.Centre >= -Half) && math.all(f.Centre < Half))
                    yield return (seed, f);
        }

        private (uint seed, Feature f) First(byte activity){
            return All().First(p => p.f.Activity == activity);
        }

        private static string Name(in Feature f){
            string activity = f.Activity switch{ VolcanoShapes.Active => "active", VolcanoShapes.Dormant => "dormant", _ => "extinct" };
            return $"{activity} at {f.Centre}";
        }

        private int Sea(uint seed){
            return math.clamp(_configs[seed].WaterLevel, 0, H);
        }

        private static int2 Origin(int2 column){
            return (int2)math.floor((float2)column / N) * N;
        }

        /// <summary>Probes of a set of chunks of one seed, looked up by world column.</summary>
        private sealed class Block : IDisposable{
            private readonly ProbeMap _chunks;

            public Block(CompiledNoiseGraph graph, in WorldGenConfig cfg, IEnumerable<int2> origins){
                _chunks = Probes.Map(graph, cfg, origins);
            }

            public IEnumerable<KeyValuePair<int2, DensityProbeResult>> Chunks => _chunks;

            public DensityProbeResult At(int2 column, out int c){
                int2 origin = Origin(column);
                int2 l = column - origin;
                c = l.x * N + l.y;
                return _chunks.TryGetValue(origin, out DensityProbeResult p) ? p : null;
            }

            public byte SolidAt(int x, int y, int z){
                DensityProbeResult p = At(new int2(x, z), out int c);
                return p == null || y < 0 || y >= H ? (byte)255 : p.Solid[c * H + y];
            }

            public ushort VoxelAt(int x, int y, int z){
                DensityProbeResult p = At(new int2(x, z), out int c);
                return p == null || y < 0 || y >= H ? (ushort)0 : p.Voxels[c * H + y];
            }

            public void Dispose(){
                _chunks.Dispose();
            }
        }

        /// <summary>The chunks a box of columns covers.</summary>
        private static IEnumerable<int2> Box(int2 lo, int2 hi){
            for (int x = Origin(lo).x; x <= hi.x; x += N)
            for (int z = Origin(lo).y; z <= hi.y; z += N)
                yield return new int2(x, z);
        }

        /// <summary>The chunks a list of tube pieces crosses.</summary>
        private static IEnumerable<int2> Along(LavaTubes.Segment[] segments){
            foreach (LavaTubes.Segment s in segments){
                s.Bounds(H, out int3 lo, out int3 hi);
                foreach (int2 o in Box(lo.xz, hi.xz)) yield return o;
            }
        }

        private static readonly int3[] Six ={ new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };

        /// <summary>
        ///     W2-ARC-04: two probes that overlap by half a chunk build the overlap alike, voxel for voxel (the terrain classes
        ///     and the final ids, caves, carver, canyons, skin, aquifer and flora on; off are the floor pools, which are placed per
        ///     chunk, and the ores, whose air-exposure discard looks only inside the chunk: a half-chunk shift moves both), across
        ///     all four borders and the diagonal: over an active volcano's chamber and pipe, across the chamber's side wall (its shell and
        ///     seal) and over a tube. The work counters count the work.
        /// </summary>
        [Test]
        public void Underground_IsTheSameFromOverlappingChunks(){
            (uint seed, Feature f) = First(VolcanoShapes.Active);
            WorldGenConfig cfg = _configs[seed];
            cfg.Caves.FloorPools = false;
            // The dressing's walls flush with a seam keep their rock (its own shift test is in CaveDressTests).
            cfg.Caves.Dressing = false;
            using NativeArray<OreRuleDef> noOres = new(0, Allocator.Persistent);
            cfg.Caves.Ores = noOres;
            LavaTubes.Segment[] tubes = LavaTubes.OfVolcano(_graph, f, seed, Sea(seed));
            Assert.Greater(tubes.Length, 0, $"seed {seed} {Name(f)}: a tube");
            LavaTubes.Segment mid = tubes[math.min(3, tubes.Length - 1)];
            int2 tube = (int2)math.floor((mid.A.xz + mid.B.xz) * .5f) & ~3;
            int2 vent = f.Centre & ~3;
            // The chamber's side wall with its shell and seal, on the chamber's x axis.
            int2 side = new int2(f.Centre.x + (int)math.round(VolcanoUnderground.ChamberOf(f).HalfWidth), f.Centre.y) & ~3;
            int2[] shifts ={ new(16, 0), new(-16, 0), new(0, 16), new(0, -16), new(16, 16) };
            foreach ((string what, int2 at) in new[]{ ("chamber and pipe", vent - 16), ("chamber side", side - 16), ("tube", tube - 16) }){
                using DensityProbeResult a = DensityProbe.Run(_graph, cfg, at);
                CaveWorkCounters k = a.Counters.Caves;
                TestContext.WriteLine($"{what} at {at}: {k}");
                if (what == "tube"){
                    Assert.Greater(k.VolcanoTubes, 0, "tubes replayed");
                    Assert.Greater(k.TubePoints, 0, "node M read");
                    Assert.Greater(k.TubeVoxels, 0, "tube voxels carved");
                    Assert.AreEqual(0, k.TubeOverflow);
                }
                else{
                    Assert.Greater(k.VolcanoDeep, 0, "a chamber or pipe reaches the chunk");
                    Assert.Greater(k.ChamberVoxels, 0, "chamber voxels");
                    if (what != "chamber side") Assert.Greater(k.PipeVoxels, 0, "pipe voxels");
                }

                foreach (int2 shift in shifts){
                    using DensityProbeResult b = DensityProbe.Run(_graph, cfg, at + shift);
                    int2 from = math.max(0, shift), to = math.min(N, N + shift);
                    for (int x = from.x; x < to.x; x++)
                    for (int z = from.y; z < to.y; z++)
                    for (int y = 0; y < H; y++){
                        int ia = (x * N + z) * H + y, ib = ((x - shift.x) * N + z - shift.y) * H + y;
                        if (a.Solid[ia] != b.Solid[ib] || a.Voxels[ia] != b.Voxels[ib])
                            Assert.Fail($"{what}, shift {shift}: ({at.x + x}, {y}, {at.y + z}) class {a.Solid[ia]} {_ids.Name(a.Voxels[ia])} from {at}, " +
                                        $"class {b.Solid[ib]} {_ids.Name(b.Voxels[ib])} from {at + shift}");
                    }
                }
            }
        }

        /// <summary>
        ///     The mouths' slope comes from the chunk's own lattice where no feature shapes it and from a second read of the
        ///     unfeatured surface elsewhere (AD-266): on every side of a volcano the last chunk that lists it and the first that
        ///     does not carve their half-chunk overlap alike, with a carver start in every cell.
        /// </summary>
        [Test]
        public void Mouths_AreTheSameWhereAVolcanosListEnds(){
            (uint seed, Feature f) = First(VolcanoShapes.Active);
            WorldGenConfig cfg = _configs[seed];
            cfg.Caves.FloorPools = false;
            cfg.Caves.CarverChance = cfg.Caves.DeepCarverChance = 1f;
            long carved = 0;
            foreach (int2 way in new[]{ new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1) }){
                int2 at = Origin(f.Centre);
                int step = 0;
                for (; step < 256; step++, at += way * (N / 2)){
                    using DensityProbeResult p = DensityProbe.Run(_graph, cfg, at, DensityChunk.PassP1);
                    if (!Shaped(p, cfg)) break;
                }

                Assert.That(step, Is.InRange(1, 255), $"way {way}: the volcano's list ends");
                int2 shift = way * (N / 2);
                using DensityProbeResult a = DensityProbe.Run(_graph, cfg, at - shift, DensityChunk.PassTerrain), b = DensityProbe.Run(_graph, cfg, at, DensityChunk.PassTerrain);
                Assert.IsTrue(Shaped(a, cfg) && !Shaped(b, cfg), $"way {way}: one chunk with the volcano, one without");
                carved += b.Counters.Caves.CarverVoxels;
                int2 from = math.max(0, shift), to = math.min(N, N + shift);
                for (int x = from.x; x < to.x; x++)
                for (int z = from.y; z < to.y; z++)
                for (int y = 0; y < H; y++){
                    byte sa = a.Solid[(x * N + z) * H + y], sb = b.Solid[((x - shift.x) * N + z - shift.y) * H + y];
                    if (sa != sb) Assert.Fail($"way {way}: ({at.x - shift.x + x}, {y}, {at.y - shift.y + z}) class {sa} with the volcano in the list, {sb} without");
                }
            }

            Assert.Greater(carved, 0, "the carver runs there");
        }

        /// <summary>Whether a feature that shapes the terrain is in the chunk's list; a cave highlight lies under it and leaves it alone.</summary>
        internal static bool Shaped(DensityProbeResult p, in WorldGenConfig cfg){
            for (int i = 0; i < p.FeatureCount; i++)
                if (cfg.Features.Types[p.Features[i].Type].Shape is not 0 and not (byte)FeatureShape.Highlight)
                    return true;
            return false;
        }

        /// <summary>A chunk that lists no volcano does no volcano work: every volcano counter is 0.</summary>
        [Test]
        public void Counters_AreZeroAwayFromVolcanoes(){
            uint seed = BiomeWorldReport.Seeds[0];
            int2 origin = int2.zero;
            for (int k = 0; k < 64; k++){
                using DensityProbeResult p = DensityProbe.Run(_graph, _configs[seed], origin, DensityChunk.PassP1);
                bool listed = false;
                for (int i = 0; i < p.FeatureCount; i++) listed |= p.Features[i].Type == _type;
                if (!listed) break;
                origin += new int2(2048, 0);
            }

            using DensityProbeResult q = DensityProbe.Run(_graph, _configs[seed], origin);
            CaveWorkCounters c = q.Counters.Caves;
            Assert.AreEqual(0, c.VolcanoTubes + c.TubePoints + c.TubeSegments + c.TubeVoxels + c.VolcanoDeep + c.ChamberVoxels + c.PipeVoxels + c.VolcanoSealVoxels,
                $"chunk {origin}: {c}");
        }

        /// <summary>
        ///     DEC-813, DEC-822, AD-192, AD-219: on an active and a dormant volcano every voxel inside the chamber's ellipsoid
        ///     or the active pipe (not terrain air) is carved lava, with no air dome; no lava of the chamber or the pipe touches
        ///     another carver's air or water outside them, and no chamber lava touches another carver's lava (their seal,
        ///     which runs on these volcanoes). An extinct volcano has no chamber.
        /// </summary>
        [Test]
        public void Chamber_IsFullOfLavaInsideItsEllipsoid(){
            Assert.IsFalse(VolcanoUnderground.HasChamber(First(VolcanoShapes.Extinct).f), "an extinct volcano has no chamber");
            long sealed_ = 0;
            foreach (byte activity in new[]{ VolcanoShapes.Active, VolcanoShapes.Dormant }){
                (uint seed, Feature f) = First(activity);
                string at = $"seed {seed} {Name(f)}";
                VolcanoUnderground.Chamber ch = VolcanoUnderground.ChamberOf(f);
                Assert.That(ch.Centre.y, Is.InRange(VolcanoUnderground.ChamberYMin, VolcanoUnderground.ChamberYMax + 1), at);
                int reach = (int)math.ceil(ch.HalfWidth) + 3;
                using Block block = new(_graph, _configs[seed], Box(f.Centre - reach, f.Centre + reach));
                bool pipe = VolcanoUnderground.HasLavaPipe(f);
                VolcanoUnderground.Pipe shape = VolcanoUnderground.PipeOf(f);
                long lava = 0;
                int y0 = (int)math.floor(ch.Centre.y - ch.HalfHeight) - 3, y1 = (int)math.ceil(ch.Centre.y + ch.HalfHeight) + 3;
                for (int x = f.Centre.x - reach; x <= f.Centre.x + reach; x++)
                for (int z = f.Centre.y - reach; z <= f.Centre.y + reach; z++){
                    DensityProbeResult p = block.At(new int2(x, z), out int c);
                    int top = p.Heightmap[c];
                    for (int y = y0; y <= y1; y++){
                        byte s = p.Solid[c * H + y];
                        bool inside = ch.Value(new float3(x + .5f, y + .5f, z + .5f)) < 1f;
                        bool inPipe = pipe && y >= shape.Lowest && y <= top && shape.Inside(x, y, z);
                        if (!inside && !inPipe || s == 0) continue;
                        Assert.AreEqual(3, s, $"{at}: ({x}, {y}, {z}), in the chamber {inside}, in the pipe {inPipe}");
                        lava++;
                        foreach (int3 d in Six){
                            int3 q = new int3(x, y, z) + d;
                            byte n = block.SolidAt(q.x, q.y, q.z);
                            // Lava beside foreign air or water; chamber lava beside foreign lava.
                            if (n != 2 && n != 4 && (n != 3 || !inside)) continue;
                            DensityProbeResult pq = block.At(q.xz, out int cq);
                            bool own = ch.Value(new float3(q.x + .5f, q.y + .5f, q.z + .5f)) < 1f ||
                                       pipe && pq != null && q.y >= shape.Lowest && q.y <= pq.Heightmap[cq] && shape.Inside(q.x, q.y, q.z);
                            if (!own)
                                Assert.Fail($"{at}: lava at ({x}, {y}, {z}) beside {(n == 2 ? "cave air" : n == 3 ? "lava" : "water")} at {q}");
                        }
                    }
                }

                long seal = block.Chunks.Sum(k => (long)k.Value.Counters.Caves.VolcanoSealVoxels);
                sealed_ += seal;
                TestContext.WriteLine($"{at}: chamber at y {ch.Centre.y:0} {2 * ch.HalfWidth:0} wide {2 * ch.HalfHeight:0} high: {lava} lava, {seal} voxels sealed");
                Assert.Greater(lava, 0, at);
            }

            Assert.Greater(sealed_, 0, "the seal ran");
        }

        /// <summary>
        ///     DEC-569, DEC-819, AD-220: the pipe runs up the volcano's axis with a little noise (it wanders, at most
        ///     <see cref="VolcanoUnderground.PipeWander" /> per axis, and is centred at both ends); an active volcano's pipe is lava (or terrain air) from the chamber's middle up to its
        ///     column's top voxel, and the crater's lava lake lies on it; a dormant or extinct volcano's plug and every
        ///     volcano's dykes are cone rock (no foreign rock) under the cone (AD-218).
        /// </summary>
        [Test]
        public void Pipe_JoinsTheChamberToTheLake_AndPlugsAndDykesAreConeRock(){
            foreach (byte activity in new[]{ VolcanoShapes.Active, VolcanoShapes.Dormant, VolcanoShapes.Extinct }){
                (uint seed, Feature f) = First(activity);
                WorldGenConfig cfg = _configs[seed];
                string at = $"seed {seed} {Name(f)}";
                VolcanoUnderground.Pipe shape = VolcanoUnderground.PipeOf(f);
                int r = shape.Radius, bottom = shape.Lowest;
                int floor = (int)math.floor(shape.Bottom + shape.Span);
                Assert.Less(math.length(shape.Axis(bottom) - shape.Centre), .5f, $"{at}: the axis starts at the centre");
                Assert.Less(math.length(shape.Axis(floor) - shape.Centre), .5f, $"{at}: the axis ends at the crater floor's centre");
                float most = 0f;
                for (int y = bottom; y <= floor; y++){
                    float2 o = math.abs(shape.Axis(y) - shape.Centre);
                    Assert.LessOrEqual(math.cmax(o), VolcanoUnderground.PipeWander + .01f, $"{at}: the axis at y {y}");
                    Assert.That(shape.RadiusAt(y), Is.InRange(r - VolcanoUnderground.PipeWobble - .01f, r + VolcanoUnderground.PipeWobble + .01f), $"{at}: the radius at y {y}");
                    most = math.max(most, math.length(o));
                }

                Assert.Greater(most, .5f, $"{at}: the axis wanders");
                int reach = r + (int)math.ceil(VolcanoUnderground.PipeSwing) + 1;
                List<int2> origins = Box(f.Centre - reach, f.Centre + reach).ToList();
                VolcanoUnderground.Dyke dyke = VolcanoUnderground.DykeOf(f, 0);
                int2 along = f.Centre + (int2)math.round(dyke.Dir * ((reach + 2f + dyke.Reach) * .5f));
                origins.Add(Origin(along));
                using Block block = new(_graph, cfg, origins);
                long pipe = 0, plug = 0, wall = 0, lake = 0;
                bool lava = VolcanoUnderground.HasLavaPipe(f);
                for (int x = f.Centre.x - reach; x <= f.Centre.x + reach; x++)
                for (int z = f.Centre.y - reach; z <= f.Centre.y + reach; z++){
                    DensityProbeResult p = block.At(new int2(x, z), out int c);
                    int top = p.Heightmap[c];
                    int end = lava ? top : math.min(top - 1, VolcanoBody.Ceiling(f, x, z));
                    for (int y = bottom; y <= end; y++){
                        if (!shape.Inside(x, y, z)) continue;
                        if (!lava){
                            if (Plugged(cfg, p, c, y, at, x, z)) plug++;
                            continue;
                        }

                        byte s = p.Solid[c * H + y];
                        if (s != 3 && s != 0) Assert.Fail($"{at}: pipe ({x}, {y}, {z}) class {s} {_ids.Name(p.Voxels[c * H + y])}, top {top}");
                        pipe++;
                    }

                    if (!lava || top < floor - 2 || !shape.Inside(x, top, z)) continue;
                    Assert.AreEqual(cfg.Caves.LavaVoxel, p.Voxels[c * H + top + 1], $"{at}: the lava lake over the pipe at ({x}, {z})");
                    lake++;
                }

                // The dyke's middle column, from the bottom to its top.
                DensityProbeResult pd = block.At(along, out int cd);
                int dykeEnd = math.min(pd.Heightmap[cd] - (int)dyke.Below, VolcanoBody.Ceiling(f, along.x, along.y) - VolcanoBody.ConeMargin);
                Assert.IsTrue(VolcanoUnderground.InDyke(f, dyke, along.x, along.y), $"{at}: {along} in the dyke");
                for (int y = bottom; y <= dykeEnd; y++)
                    if (Plugged(cfg, pd, cd, y, at, along.x, along.y))
                        wall++;
                TestContext.WriteLine($"{at}: pipe r {r} from y {bottom} to the floor at {floor}, wandering up to {most:0.0}: " +
                                      $"{pipe} lava voxels, {lake} lake columns over it, {plug} plug voxels; dyke 0 at {along} to y {dykeEnd}: {wall} voxels");
                if (lava){
                    Assert.Greater(pipe, 0, at);
                    Assert.Greater(lake, 0, $"{at}: the lake over the pipe");
                }
                else Assert.Greater(plug, 0, at);
                Assert.Greater(wall, 0, $"{at}: the dyke");
            }
        }

        /// <summary>Whether voxel y of column c is solid and fails unless it is the cone's rock, a nest or an ore's deepslate kind.</summary>
        private bool Plugged(in WorldGenConfig cfg, DensityProbeResult p, int c, int y, string at, int x, int z){
            if (p.Solid[c * H + y] != 1) return false;
            ushort v = p.Voxels[c * H + y];
            VolcanoBodyConfig body = cfg.VolcanoBody;
            bool own = v == body.Rock || v == body.FootRock || v == body.Obsidian || v == body.Sulfur || v == body.Ash || body.Deep.Contains(v);
            if (!own && v < body.Foreign.Length && body.Foreign[v] != 0) Assert.Fail($"{at}: {_ids.Name(v)} at ({x}, {y}, {z})");
            return true;
        }

        /// <summary>
        ///     DEC-533, DEC-814, DEC-815, W2-CAV-04, DEC-470: on one volcano of each activity every tube's floor is open along
        ///     its centre line (two voxels high), its roof lies under the built ground away from the mouth, it opens at its
        ///     mouth, a skylight's shaft reaches the column's top, no tube air touches terrain water (the rock skin), every
        ///     node's surface lies over the sea level + 2, and each tube has at most two skylights.
        /// </summary>
        [Test]
        public void Tubes_ArePassableUnderTheSurface_OpenAtTheirMouths_AwayFromWater(){
            int tubesSeen = 0, mouths = 0, open = 0, closed = 0, under = 0, over = 0, lights = 0, lightsOpen = 0, breaches = 0;
            float worstRoof = float.MinValue;
            string worstAt = "";
            foreach (byte activity in new[]{ VolcanoShapes.Active, VolcanoShapes.Dormant, VolcanoShapes.Extinct }){
                (uint seed, Feature f) = First(activity);
                WorldGenConfig cfg = _configs[seed];
                string at = $"seed {seed} {Name(f)}";
                LavaTubes.Segment[] segs = LavaTubes.OfVolcano(_graph, f, seed, Sea(seed));
                if (segs.Length == 0){
                    TestContext.WriteLine($"{at}: no tube long enough");
                    continue;
                }

                // Split into tubes: a tube's pieces run end to end, its skylights follow it.
                List<List<LavaTubes.Segment>> tubes = new();
                List<int> skylights = new();
                foreach (LavaTubes.Segment s in segs){
                    if (s.Kind == LavaTubes.Skylight){
                        skylights[^1]++;
                        continue;
                    }

                    if (tubes.Count == 0 || tubes[^1][^1].Kind != LavaTubes.Tube || math.any(tubes[^1][^1].B != s.A)){
                        tubes.Add(new List<LavaTubes.Segment>());
                        skylights.Add(0);
                    }

                    tubes[^1].Add(s);
                }

                Assert.LessOrEqual(tubes.Count, LavaTubes.TubesMax, at);
                foreach (int k in skylights) Assert.LessOrEqual(k, LavaTubes.SkylightMax, $"{at}: skylights per tube");
                // Every node's surface over the sea (DEC-470: the tubes end before the sea and open rivers).
                float2[] at2 = segs.Where(s => s.Kind == LavaTubes.Tube).SelectMany(s => new[]{ s.A.xz, s.B.xz }).ToArray();
                int2[] nodes = at2.Select(GraphPoints.Snap).ToArray();
                float[] m = GraphEvaluator.SamplePoints(_graph, seed, nodes, new[]{ GraphOutputs.SurfaceUnfeatured }, out _);
                for (int i = 0; i < m.Length; i++)
                    Assert.GreaterOrEqual(LavaTubes.NodeSurface(f, at2[i].x, at2[i].y, m[i]), Sea(seed) + LavaTubes.SeaMargin, $"{at}: a node over the sea");

                using Block block = new(_graph, cfg, Along(segs));
                HashSet<(float3, float3)> mouthPieces = new();
                foreach (List<LavaTubes.Segment> tube in tubes){
                    tubesSeen++;
                    for (int i = 0; i < tube.Count; i++){
                        LavaTubes.Segment s = tube[i];
                        bool mouth = i >= tube.Count - LavaTubes.MouthNodes;
                        if (mouth) mouthPieces.Add((s.A, s.B));
                        for (float t = 0f; t < 1f; t += 1f / LavaTubes.NodeStep){
                            float3 q = math.lerp(s.A, s.B, t);
                            int x = (int)math.floor(q.x), z = (int)math.floor(q.z);
                            int floor = (int)math.ceil(q.y - LavaTubes.Floor * s.HalfHeight - .5f);
                            if (block.SolidAt(x, floor, z) != 1 && block.SolidAt(x, floor + 1, z) != 1) open++;
                            else closed++;
                            if (mouth) continue;
                            DensityProbeResult p = block.At(new int2(x, z), out int c);
                            float roof = q.y + s.HalfHeight - p.Heightmap[c];
                            if (roof > worstRoof){
                                worstRoof = roof;
                                worstAt = $"{at} at ({x}, {q.y:0}, {z})";
                            }

                            if (roof < 0f) under++;
                            else over++;
                        }
                    }

                    // The mouth: tube air at the last node beside terrain air.
                    LavaTubes.Segment last = tube[^1];
                    bool daylight = false;
                    int3 end = (int3)math.floor(last.B);
                    for (int dx = -3; dx <= 3 && !daylight; dx++)
                    for (int dz = -3; dz <= 3 && !daylight; dz++)
                    for (int dy = -4; dy <= 4 && !daylight; dy++){
                        int3 v = end + new int3(dx, dy, dz);
                        if (block.SolidAt(v.x, v.y, v.z) != 2) continue;
                        foreach (int3 d in Six)
                            if (block.SolidAt(v.x + d.x, v.y + d.y, v.z + d.z) == 0)
                                daylight = true;
                    }

                    if (daylight) mouths++;
                }

                foreach (LavaTubes.Segment s in segs.Where(s => s.Kind == LavaTubes.Skylight)){
                    lights++;
                    int x = (int)math.floor(s.A.x), z = (int)math.floor(s.A.z);
                    DensityProbeResult p = block.At(new int2(x, z), out int c);
                    if (p.Solid[c * H + p.Heightmap[c]] != 1) lightsOpen++;
                }

                // No tube air beside water; no tube air under the open sky away from the mouths and the skylights.
                ushort water = cfg.WaterVoxel;
                List<(int3 lo, int3 hi)> shafts = new();
                foreach (LavaTubes.Segment s in segs.Where(s => s.Kind == LavaTubes.Skylight)){
                    s.Bounds(H, out int3 slo, out int3 shi);
                    shafts.Add((slo - 2, shi + 2));
                }

                foreach (LavaTubes.Segment s in segs){
                    bool exempt = s.Kind == LavaTubes.Skylight || mouthPieces.Contains((s.A, s.B));
                    s.Bounds(H, out int3 lo, out int3 hi);
                    for (int x = lo.x; x <= hi.x; x++)
                    for (int z = lo.z; z <= hi.z; z++){
                        DensityProbeResult p = block.At(new int2(x, z), out int c);
                        if (p == null) continue;
                        int top = p.Heightmap[c];
                        for (int y = math.max(3, lo.y); y <= math.min(hi.y, top + 1); y++){
                            if (p.Solid[c * H + y] != 2 || !s.Contains(x, y, z, top)) continue;
                            // Terrain water (sea, rivers, lakes); a floor pool in the tube is the pools' own.
                            foreach (int3 d in Six)
                                if (block.SolidAt(x + d.x, y + d.y, z + d.z) == 0 && block.VoxelAt(x + d.x, y + d.y, z + d.z) == water)
                                    Assert.Fail($"{at}: tube air at ({x}, {y}, {z}) beside water");
                            if (exempt || block.SolidAt(x, y + 1, z) != 0) continue;
                            int3 v = new(x, y, z);
                            if (shafts.Any(b => math.all(v >= b.lo) && math.all(v <= b.hi))) continue;
                            if (breaches++ < 5) TestContext.WriteLine($"{at}: tube air at ({x}, {y}, {z}) under the sky");
                        }
                    }
                }
            }

            TestContext.WriteLine($"{tubesSeen} tubes: floor open at {open} of {open + closed} centre-line samples, roof under the ground at {under} of {under + over} " +
                                  $"(highest roof {worstRoof:0.0} over the ground, {worstAt}), {breaches} tube voxels under the open sky away from the mouths and skylights, " +
                                  $"{mouths} mouths open, {lightsOpen} of {lights} skylights open");
            Assert.AreEqual(0, breaches, "the roof stays closed away from the mouths and the skylights");
            Assert.Greater(tubesSeen, 0, "tubes on the three volcanoes");
            Assert.GreaterOrEqual(open, .95 * (open + closed), "the floor is open along the centre line");
            Assert.GreaterOrEqual(under, .97 * (under + over), "the roof lies under the built ground");
            Assert.GreaterOrEqual(mouths, (int)math.ceil(.8 * tubesSeen), "the mouths open to the sky");
            Assert.AreEqual(lights, lightsOpen, "every skylight opens its column's top");
        }

        /// <summary>
        ///     The tubes' dress is the same from overlapping chunks, over a stretch of a tube near the crater and one farther out
        ///     of an active volcano: every block beside a tube's air, and every tip, voxel for voxel. The ores and pools, which are
        ///     placed per chunk, are off.
        /// </summary>
        [Test]
        public void TubeDress_IsTheSameFromOverlappingChunks(){
            (uint seed, Feature f) = First(VolcanoShapes.Active);
            WorldGenConfig cfg = _configs[seed];
            cfg.Caves.FloorPools = false;
            using NativeArray<OreRuleDef> noOres = new(0, Allocator.Persistent);
            cfg.Caves.Ores = noOres;
            LavaTubes.Segment[] tubes = LavaTubes.OfVolcano(_graph, f, seed, Sea(seed)).Where(s => s.Kind == LavaTubes.Tube).ToArray();
            VoxelIds4 down = cfg.Caves.Decor.Speleothems.First(r => r.Biome == (byte)CaveBiome.Volcanic).Down;
            HashSet<ushort> dress = new(){ cfg.VolcanoDress.DarkScoria, cfg.VolcanoBody.Sulfur, cfg.VolcanoDress.Scoria, cfg.VolcanoDress.Glow, cfg.VolcanoDress.Magma, down.Z, down.W };
            int checkedBlocks = 0, dressed = 0;
            foreach (int i in new[]{ 2, tubes.Length / 3 }){
                int2 at = ((int2)math.floor((tubes[i].A.xz + tubes[i].B.xz) * .5f) & ~3) - 16;
                using DensityProbeResult a = DensityProbe.Run(_graph, cfg, at);
                foreach (int2 shift in new[]{ new int2(16, 0), new int2(-16, 0), new int2(0, 16), new int2(0, -16), new int2(16, 16) }){
                    using DensityProbeResult b = DensityProbe.Run(_graph, cfg, at + shift);
                    int2 from = math.max(0, shift), to = math.min(N, N + shift);
                    for (int x = from.x; x < to.x; x++)
                    for (int z = from.y; z < to.y; z++){
                        int ca = x * N + z, cb = (x - shift.x) * N + z - shift.y;
                        LavaTubes.Segment[] here = tubes.Where(s => Over(s, at + new int2(x, z))).ToArray();
                        for (int y = 1; here.Length > 0 && y < a.Heightmap[ca]; y++){
                            if (!here.Any(s => s.Contains(at.x + x, y, at.y + z, a.Heightmap[ca], 1f))) continue;
                            ushort va = a.Voxels[ca * H + y], vb = b.Voxels[cb * H + y];
                            checkedBlocks++;
                            if (dress.Contains(va)) dressed++;
                            if (va != vb && (dress.Contains(va) || dress.Contains(vb)))
                                Assert.Fail($"shift {shift}: ({at.x + x}, {y}, {at.y + z}) {_ids.Name(va)} from {at}, {_ids.Name(vb)} from {at + shift}");
                        }
                    }
                }
            }

            TestContext.WriteLine($"{checkedBlocks} blocks compared, {dressed} of the dress");
            Assert.Greater(dressed, 200, "the dress is in the compared blocks");
            return;

            // Whether the column may hold blocks of the segment, or one beside it.
            static bool Over(LavaTubes.Segment s, int2 column){
                s.Bounds(H, out int3 lo, out int3 hi);
                return math.all(column >= lo.xz - 2) && math.all(column <= hi.xz + 2);
            }
        }

        /// <summary>What lies on and round the air of a volcano's tubes: blocks by name, and the places of what must not be there.</summary>
        private sealed class TubeSurvey{
            /// <summary>The dress on the floors, on every other block beside the air, and what stands in the air besides the tips.</summary>
            public readonly Dictionary<string, int> Floor = new(), Wall = new(), Inside = new();

            public readonly List<string> Failures = new();
            public readonly HashSet<int3> Cracks = new(), Sulfur = new();
            public int Tips;

            public int Dress => Floor.Values.Sum() + Wall.Values.Sum();

            public override string ToString(){
                return $"floor {string.Join(", ", Floor)}; walls {string.Join(", ", Wall)}; {Tips} tips; in the air {string.Join(", ", Inside)}";
            }
        }

        private TubeSurvey SurveyTubes(uint seed, in Feature f, in WorldGenConfig cfg){
            TubeSurvey found = new();
            LavaTubes.Segment[] segs = LavaTubes.OfVolcano(_graph, f, seed, Sea(seed)).Where(s => s.Kind == LavaTubes.Tube).ToArray();
            using Block block = new(_graph, cfg, Along(segs));
            ushort glow = cfg.VolcanoDress.Glow, magma = cfg.VolcanoDress.Magma, sulfur = cfg.VolcanoBody.Sulfur;
            HashSet<ushort> dress = new(){ cfg.VolcanoDress.DarkScoria, cfg.VolcanoDress.Scoria, glow, magma, sulfur };
            VoxelIds4 down = cfg.Caves.Decor.Speleothems.First(r => r.Biome == (byte)CaveBiome.Volcanic).Down;
            HashSet<int3> seen = new();
            string at = $"seed {seed} {Name(f)}";
            foreach (LavaTubes.Segment s in segs){
                s.Bounds(H, out int3 lo, out int3 hi);
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++){
                    DensityProbeResult p = block.At(new int2(x, z), out int c);
                    for (int y = lo.y; y <= hi.y; y++){
                        if (!s.Contains(x, y, z, p.Heightmap[c]) || p.Solid[c * H + y] != 2) continue;
                        ushort own = block.VoxelAt(x, y, z);
                        foreach (int3 d in Six){
                            int3 q = new int3(x, y, z) + d;
                            if (!seen.Add(q) || block.SolidAt(q.x, q.y, q.z) != 1) continue;
                            ushort v = block.VoxelAt(q.x, q.y, q.z);
                            if (!dress.Contains(v)) continue;
                            bool floor = block.SolidAt(q.x, q.y + 1, q.z) == 2;
                            Dictionary<string, int> to = floor ? found.Floor : found.Wall;
                            to[_ids.Name(v)] = to.GetValueOrDefault(_ids.Name(v)) + 1;
                            if (v == sulfur) found.Sulfur.Add(q);
                            if (!floor || v != glow && v != magma) continue;
                            found.Cracks.Add(q);
                            if (block.VoxelAt(q.x, q.y + 1, q.z) == 0) continue;
                            found.Failures.Add($"{at}: {_ids.Name(block.VoxelAt(q.x, q.y + 1, q.z))} on the {_ids.Name(v)} at {q}");
                        }

                        if (own != 0 && own != down.W && own != down.Z && seen.Add(new int3(x, -y - H, z))) found.Inside[_ids.Name(own)] = found.Inside.GetValueOrDefault(_ids.Name(own)) + 1;
                        if (own != down.W || !seen.Add(new int3(x, -y, z))) continue;
                        found.Tips++;
                        int top = block.VoxelAt(x, y + 1, z) == down.Z ? y + 2 : y + 1;
                        if (block.SolidAt(x, top, z) != 1) found.Failures.Add($"{at}: a tip at ({x}, {y}, {z}) hangs from nothing");
                        for (int k = 1; k <= 3; k++)
                            if (block.SolidAt(x, y - k, z) != 2)
                                found.Failures.Add($"{at}: rock {k} under the tip at ({x}, {y}, {z})");
                    }
                }
            }

            TestContext.WriteLine($"{at}: {found}");
            return found;
        }

        /// <summary>
        ///     The tubes' dress (DEC-584): dark and red scoria on the floors of all and nowhere else, glowing cracks only on the
        ///     floors of an active volcano's, with sulfur beside them, and tips that hang from rock with three blocks of the tube
        ///     under them. Nothing else stands in an active volcano's tubes; snow and the plants of a mouth may in the others.
        ///     Without the cave dressing the tubes have their basalt alone; a foot rock of the cone's own gets the same dress.
        /// </summary>
        [Test]
        public void Tubes_AreDressedByTheirVolcano(){
            foreach (byte activity in new[]{ VolcanoShapes.Active, VolcanoShapes.Dormant, VolcanoShapes.Extinct }){
                (uint seed, Feature f) = First(activity);
                WorldGenConfig cfg = _configs[seed];
                bool active = activity == VolcanoShapes.Active;
                foreach (ushort floorBlock in new[]{ cfg.VolcanoDress.DarkScoria, cfg.VolcanoDress.Scoria })
                    Assert.IsTrue((cfg.Caves.Decor.Support[floorBlock] & CaveDecorConfig.Host) != 0, $"{_ids.Name(floorBlock)} carries no snow");
                TubeSurvey t = SurveyTubes(seed, f, cfg);
                Assert.IsEmpty(t.Failures, string.Join("\n", t.Failures.Take(20)));
                Assert.IsTrue(t.Floor.ContainsKey(_ids.Name(cfg.VolcanoDress.DarkScoria)) && t.Floor.ContainsKey(_ids.Name(cfg.VolcanoDress.Scoria)) && t.Tips > 0, $"{Name(f)}: scoria and tips");
                Assert.AreEqual(active, t.Floor.ContainsKey(_ids.Name(cfg.VolcanoDress.Glow)), $"{Name(f)}: glowing cracks");
                Assert.AreEqual(active, t.Floor.ContainsKey(_ids.Name(cfg.VolcanoBody.Sulfur)), $"{Name(f)}: sulfur");
                Assert.IsEmpty(t.Wall, $"{Name(f)}: dress on a wall or a ceiling");
                if (active) Assert.IsEmpty(t.Inside, $"{Name(f)}: something stands in an active volcano's tubes");
                int alone = t.Sulfur.Count(q => !t.Cracks.Any(k => math.all(math.abs(k - q) <= 3)));
                TestContext.WriteLine($"{alone} of {t.Sulfur.Count} sulfur blocks more than three from a crack");
                Assert.AreEqual(0, alone, $"{Name(f)}: sulfur away from the cracks");

                WorldGenConfig bare = cfg;
                bare.Caves.Dressing = false;
                TubeSurvey none = SurveyTubes(seed, f, bare);
                Assert.AreEqual(0, none.Dress + none.Tips, $"{Name(f)}: dress without the cave dressing");

                WorldGenConfig foot = cfg;
                Assert.AreNotEqual(0, cfg.VolcanoDress.Columns, "the basalt columns, which no cone has inside");
                foot.VolcanoBody.FootRock = cfg.VolcanoDress.Columns;
                Assert.AreEqual(t.Dress, SurveyTubes(seed, f, foot).Dress, $"{Name(f)}: the dress on a foot rock of its own");
            }
        }

        /// <summary>
        ///     Nothing grows or hangs in the tubes of the active volcanoes of five seeds besides the dress' own tips; only the snow
        ///     of the ground above lies in some openings, and none of it on a glowing crack.
        /// </summary>
        [Test]
        public void ActiveTubes_HoldOnlyTheirDress(){
            int volcanoes = 0;
            foreach ((uint seed, Feature f) in All().Where(p => p.f.Activity == VolcanoShapes.Active)){
                TubeSurvey t = SurveyTubes(seed, f, _configs[seed]);
                Assert.IsEmpty(t.Failures, string.Join("\n", t.Failures.Take(20)));
                Assert.IsEmpty(t.Inside.Keys.Where(n => !n.StartsWith("std:SnowLayer")), $"seed {seed} {Name(f)}: in the tubes' air");
                volcanoes++;
            }

            Assert.GreaterOrEqual(volcanoes, 5, "active volcanoes on the five seeds");
        }

        /// <summary>
        ///     DEC-987: no skylight of any tube lies on an active volcano's lava flow or right beside it, and the flow closes no
        ///     tube: wherever a tube or a shaft reaches its column's top, that is open.
        /// </summary>
        [Test]
        public void Tubes_StayOpenUnderTheLavaFlow(){
            const float tongue = VolcanoDress.TongueTo + VolcanoDress.TongueFray / 2f;
            int volcanoes = 0, lights = 0, tops = 0;
            List<string> wrong = new();
            foreach ((uint seed, Feature f) in All().Where(p => p.f.Activity == VolcanoShapes.Active)){
                LavaTubes.Segment[] segs = LavaTubes.OfVolcano(_graph, f, seed, Sea(seed));
                if (segs.Length == 0) continue;
                volcanoes++;
                foreach (LavaTubes.Segment s in segs.Where(s => s.Kind == LavaTubes.Skylight)){
                    lights++;
                    float2 d = s.A.xz - (float2)f.Centre;
                    if (VolcanoShapes.OnFlow(f, d.x, d.y, math.length(d), tongue + s.HalfWidth, out _, out float beside, out float half) &&
                        math.abs(beside) < math.max(half, tongue) + s.HalfWidth) wrong.Add($"seed {seed} {Name(f)}: a skylight on the flow at {s.A}");
                }

                // The pieces that come near their column's top: the shafts and the mouths.
                List<LavaTubes.Segment> up = new();
                for (int i = 0; i < segs.Length; i++)
                    if (segs[i].Kind == LavaTubes.Skylight || i + 1 == segs.Length || segs[i + 1].Kind == LavaTubes.Skylight || math.any(segs[i + 1].A != segs[i].B)) up.Add(segs[i]);
                using Block block = new(_graph, _configs[seed], Along(up.ToArray()));
                foreach (KeyValuePair<int2, DensityProbeResult> chunk in block.Chunks)
                    for (int c = 0; c < N * N; c++){
                        int2 column = chunk.Key + new int2(c / N, c % N);
                        int top = chunk.Value.Heightmap[c];
                        if (!up.Any(s => s.Contains(column.x, top, column.y, top))) continue;
                        tops++;
                        if (chunk.Value.Solid[c * H + top] == 1)
                            wrong.Add($"seed {seed} {Name(f)}: {_ids.Name(chunk.Value.Voxels[c * H + top])} closes a tube at ({column.x}, {top}, {column.y})");
                    }
            }

            TestContext.WriteLine($"{volcanoes} active volcanoes, {lights} skylights, {tops} open tops");
            Assert.Greater(volcanoes, 3);
            Assert.Greater(lights, 0);
            Assert.IsEmpty(wrong, $"{wrong.Count} wrong of {lights} skylights and {tops} tops; {string.Join("\n", wrong.Take(12))}");
        }

        /// <summary>
        ///     AD-135: the node surface (the feature-free M joined to the volcano's cone and cinder cones) follows the chunk's
        ///     own preliminary surface at the node's lattice column: within 6 blocks at 90 % of the nodes (the graph fades the
        ///     mountain's detail on the upper cone, the node surface does not).
        /// </summary>
        [Test]
        public void NodeSurface_FollowsThePreliminarySurface(){
            int slot = _graph.Output(GraphOutputs.PreliminarySurface).LatticeValue;
            Assert.GreaterOrEqual(slot, 0);
            const int size = DensityLayout.LatticeSize;
            int near = 0, far = 0;
            float worst = 0f;
            foreach (byte activity in new[]{ VolcanoShapes.Active, VolcanoShapes.Dormant, VolcanoShapes.Extinct }){
                (uint seed, Feature f) = First(activity);
                LavaTubes.Segment[] segs = LavaTubes.OfVolcano(_graph, f, seed, Sea(seed));
                int2[] points = segs.Where(s => s.Kind == LavaTubes.Tube).Select(s => GraphPoints.Snap(s.A.xz)).Distinct().Take(24).ToArray();
                if (points.Length == 0) continue;
                float[] m = GraphEvaluator.SamplePoints(_graph, seed, points, new[]{ GraphOutputs.SurfaceUnfeatured }, out _);
                for (int i = 0; i < points.Length; i++){
                    int2 origin = Origin(points[i]);
                    using DensityProbeResult p = DensityProbe.Run(_graph, _configs[seed], origin, DensityChunk.PassP1);
                    int2 l = (points[i] - (origin - DensityLayout.Padding)) / DensityLayout.CellXZ;
                    float built = p.Lattice[slot * size * size + l.y * size + l.x];
                    float node = LavaTubes.NodeSurface(f, points[i].x, points[i].y, m[i]);
                    float d = math.abs(node - built);
                    worst = math.max(worst, d);
                    if (d <= 6f) near++;
                    else far++;
                }
            }

            TestContext.WriteLine($"{near} of {near + far} nodes within 6 blocks of the preliminary surface, worst {worst:0.0}");
            Assert.Greater(near + far, 0);
            Assert.GreaterOrEqual(near, .9 * (near + far));
        }

        /// <summary>W2-CAV-04 for the cross-section: the narrowest tube is at least 2 voxels wide on its floor and 3 high, whatever its height in the layer.</summary>
        [Test]
        public void TubeCrossSection_IsTwoWideAndThreeHigh(){
            float a = LavaTubes.HalfWidthMin, h = LavaTubes.HeightFactor * a + LavaTubes.HeightAdd;
            for (float fy = 0f; fy < 1f; fy += .125f)
            for (float fz = 0f; fz < 1f; fz += .125f){
                LavaTubes.Segment s = new(){ A = new float3(0f, 100f + fy, 10f + fz), B = new float3(40f, 100f + fy, 10f + fz), HalfWidth = a, HalfHeight = h, Kind = LavaTubes.Tube };
                int lowest = int.MaxValue, highest = int.MinValue;
                for (int y = 90; y < 110; y++)
                    if (s.Contains(20, y, 10, 0)){
                        lowest = math.min(lowest, y);
                        highest = math.max(highest, y);
                    }

                Assert.GreaterOrEqual(highest - lowest + 1, 3, $"height at offset ({fy}, {fz})");
                int wide = 0;
                for (int z = 0; z < 20; z++)
                    if (s.Contains(20, lowest, z, 0))
                        wide++;
                Assert.GreaterOrEqual(wide, 2, $"floor width at offset ({fy}, {fz})");
            }
        }
        /// <summary>
        ///     DEC-821: the cone rock takes a biome's own rock fill too. The active volcano of seed 1337 at (−11736, 5980) stands
        ///     half on Badlands, whose fill is terracotta (no strata rule): along x from 150 blocks west of the vent to the vent,
        ///     no voxel between the cone rock's start and its ceiling (under the top) is terracotta or other foreign rock.
        /// </summary>
        [Test]
        public void ConeRock_TakesTheBiomeRockFill_OnBadlands(){
            const uint seed = 1337;
            Feature f = _lists[seed].First(v => v.Type == _type && !v.IsMember && math.all(v.Centre == new int2(-11736, 5980)));
            WorldGenConfig cfg = _configs[seed];
            int terracotta = _ids.ByName("std:TerracottaOrange");
            Assert.IsTrue(terracotta < cfg.VolcanoBody.Foreign.Length && cfg.VolcanoBody.Foreign[terracotta] != 0, "the Badlands' fill is foreign rock");
            int z = f.Centre.y;
            using Block block = new(_graph, cfg, Box(new int2(f.Centre.x - 150, z), new int2(f.Centre.x, z)));
            long checkedVoxels = 0;
            for (int x = f.Centre.x - 150; x <= f.Centre.x; x++){
                DensityProbeResult p = block.At(new int2(x, z), out int c);
                float dx = x - f.Centre.x, d = math.abs(dx);
                float w = VolcanoShapes.Weight(f, VolcanoShapes.Reach(f, dx, 0f, d));
                int start = math.max(1, (int)math.floor(f.BaseY - VolcanoBody.BodyDepth * w) + 1);
                int end = math.min(p.Heightmap[c] - 1, VolcanoBody.Ceiling(f, x, z));
                for (int y = start; y <= end; y++){
                    if (p.Solid[c * H + y] == 0) continue;
                    ushort v = p.Voxels[c * H + y];
                    // An ore stays as its deepslate kind (DEC-566).
                    bool deep = v < cfg.VolcanoBody.Deep.Length && cfg.VolcanoBody.Deep[v] == v;
                    if (!deep && v < cfg.VolcanoBody.Foreign.Length && cfg.VolcanoBody.Foreign[v] != 0)
                        Assert.Fail($"{Name(f)}: foreign rock {_ids.Name(v)} at ({x}, {y}, {z}) inside the cone");
                    checkedVoxels++;
                }
            }

            TestContext.WriteLine($"{Name(f)}: {checkedVoxels} cone voxels west of the vent, no foreign rock");
            Assert.Greater(checkedVoxels, 1000);
        }

        /// <summary>
        ///     The report rows of the underground (§13.5), every volcano of the five 32 km squares: tubes, their length and
        ///     skylights, the chamber's volume (its ellipsoid), and for the active ones the lava voxels over the ground
        ///     within the shape radius (lake, channel). Writes Temp/volcano-underground.txt.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void UndergroundReport_FiveSeeds(){
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder s = new("Volcano underground report (32 km square per seed)\n");
            List<double> lengths = new(), lights = new(), chambers = new(), lavas = new();
            foreach ((uint seed, Feature f) in All()){
                LavaTubes.Segment[] segs = LavaTubes.OfVolcano(_graph, f, seed, Sea(seed));
                double length = segs.Where(t => t.Kind == LavaTubes.Tube).Sum(t => (double)math.distance(t.A, t.B));
                int light = segs.Count(t => t.Kind == LavaTubes.Skylight);
                lengths.Add(length);
                lights.Add(light);
                string chamber = "no chamber", surface = "";
                if (VolcanoUnderground.HasChamber(f)){
                    VolcanoUnderground.Chamber c = VolcanoUnderground.ChamberOf(f);
                    double volume = 4.0 / 3.0 * Math.PI * c.HalfWidth * c.HalfWidth * c.HalfHeight;
                    chambers.Add(volume);
                    chamber = string.Format(inv, "chamber {0:0} m³", volume);
                }

                if (f.Activity == VolcanoShapes.Active){
                    ushort lava = _configs[seed].Caves.LavaVoxel;
                    long count = 0;
                    foreach (int2 o in Box(f.Centre - f.ShapeRadius, f.Centre + f.ShapeRadius)){
                        using DensityProbeResult p = DensityProbe.Run<ShippedNoiseGraphCode>(_graph, _configs[seed], o);
                        for (int c = 0; c < N * N; c++)
                            for (int y = math.max(1, p.Heightmap[c] - 3); y < H; y++)
                                if (p.Voxels[c * H + y] == lava)
                                    count++;
                    }

                    lavas.Add(count);
                    surface = $", {count} lava voxels in the lake and the channel";
                }

                s.AppendLine(string.Format(inv, "seed {0} {1}: {2} tubes, {3:0} blocks long together, {4} skylights; {5}{6}", seed, Name(f), LavaTubes.Count(f), length, light, chamber, surface));
            }

            foreach ((string what, List<double> values) in new[]{ ("tube length", lengths), ("skylights", lights), ("chamber volume", chambers), ("surface lava of an active volcano", lavas) }){
                double[] v = values.OrderBy(x => x).ToArray();
                if (v.Length > 0) s.AppendLine(string.Format(inv, "{0}: {1} volcanoes, min {2:0}, p50 {3:0}, mean {4:0.0}, max {5:0}", what, v.Length, v[0], v[v.Length / 2], v.Average(), v[^1]));
            }

            TestContext.WriteLine(s.ToString());
            Directory.CreateDirectory("Temp");
            File.WriteAllText("Temp/volcano-underground.txt", s.ToString());
        }

        /// <summary>
        ///     The owner's x-ray sheet (§10.18): one volcano per activity and a second active one. Per volcano a cut along x
        ///     through the axis from y 0 to 345 (pipe, plug, chamber, dykes), a plan of its square with the tubes drawn under the
        ///     hill-shaded ground (black: open tube air, white: skylights and mouths, red: tube space the skin or another pass
        ///     filled) and a slice at the dykes' middle height, and a section along tube 0 (the ground, the tube, its skylights and
        ///     mouth). Writes Temp/volcano-underground/u&lt;k&gt;-*.png and spots.txt.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void UndergroundSheet_Report(){
            const string dir = "Temp/volcano-underground";
            Directory.CreateDirectory(dir);
            List<(uint seed, Feature f)> picked = new(){ First(VolcanoShapes.Active), First(VolcanoShapes.Dormant), First(VolcanoShapes.Extinct) };
            picked.Add(All().Where(p => p.f.Activity == VolcanoShapes.Active).Skip(1).First());
            StringBuilder text = new();
            CultureInfo inv = CultureInfo.InvariantCulture;
            for (int k = 0; k < picked.Count; k++){
                (uint seed, Feature f) = picked[k];
                WorldGenConfig cfg = _configs[seed];
                LavaTubes.Segment[] segs = LavaTubes.OfVolcano(_graph, f, seed, Sea(seed));
                int r = VolcanoUnderground.PipeRadius(f), bottom = VolcanoUnderground.PipeBottom(f);
                int slice = math.max(bottom + 4, (int)f.BaseY - 50);
                SheetCut(cfg, f, Path.Combine(dir, $"u{k}-cut.png"));
                SheetPlan(cfg, f, segs, slice, Path.Combine(dir, $"u{k}-plan.png"), Path.Combine(dir, $"u{k}-slice.png"));
                string tube = SheetTube(cfg, segs, Path.Combine(dir, $"u{k}-tube.png"));
                string chamber = VolcanoUnderground.HasChamber(f)
                    ? string.Format(inv, "chamber y {0:0} {1:0} wide {2:0} high", VolcanoUnderground.ChamberOf(f).Centre.y,
                        2 * VolcanoUnderground.ChamberOf(f).HalfWidth, 2 * VolcanoUnderground.ChamberOf(f).HalfHeight)
                    : "no chamber";
                int2 light = segs.Where(s => s.Kind == LavaTubes.Skylight).Select(s => (int2)math.floor(s.A.xz)).DefaultIfEmpty(f.Centre).First();
                LavaTubes.Segment mouth = segs.LastOrDefault(s => s.Kind == LavaTubes.Tube);
                text.AppendLine(string.Format(inv,
                    "u{0}: seed {1} {2}: R {3}, base {4:0}, top {5:0}; {6}; pipe r {7} from y {8} ({9}); {10} dykes; {11} tubes, {12} pieces; slice at y {13}; {14}; " +
                    "goto skylight {15} {16}, mouth {17:0} {18:0} {19:0}, chamber {20} {21} {22}",
                    k, seed, Name(f), f.ShapeRadius, f.BaseY, f.Top, chamber, r, bottom, VolcanoUnderground.HasLavaPipe(f) ? "lava" : "plug",
                    VolcanoUnderground.DykeCount(f), LavaTubes.Count(f), segs.Length, slice, tube, light.x, light.y, mouth.B.x, mouth.B.y + 2, mouth.B.z,
                    f.Centre.x + r + 3, VolcanoUnderground.HasChamber(f) ? (int)VolcanoUnderground.ChamberOf(f).Centre.y : bottom, f.Centre.y));
                text.AppendLine(TubeLog(f, seed));
                foreach (LavaTubes.Segment s in segs.Where(s => s.Kind == LavaTubes.Skylight))
                    text.AppendLine(string.Format(inv, "    skylight at {0:0} {1:0} {2:0} (tube centre)", s.A.x, s.A.y, s.A.z));
                LavaTubes.Segment[] pieces = segs.Where(s => s.Kind == LavaTubes.Tube).ToArray();
                if (pieces.Length > 0){
                    LavaTubes.Segment m = pieces[pieces.Length / 3];
                    float2 d = math.normalizesafe(m.B.xz - m.A.xz);
                    text.AppendLine(string.Format(inv, "    inside a tube at {0:0.0} {1:0.0} {2:0.0}, looking along {3:0.00} {4:0.00}", m.A.x, m.A.y, m.A.z, d.x, d.y));
                }
            }

            File.WriteAllText(Path.Combine(dir, "spots.txt"), text.ToString());
            TestContext.WriteLine(text.ToString());
        }

        /// <summary>Per tube of <paramref name="f" />: its node count and where and why it stops (the sea, the cap, the ribbon's end).</summary>
        private unsafe string TubeLog(in Feature f, uint seed){
            StringBuilder s = new();
            float2* xz = stackalloc float2[LavaTubes.MaxNodes];
            int2* points = stackalloc int2[LavaTubes.MaxNodes];
            for (int k = 0; k < LavaTubes.Count(f); k++){
                int nodes = LavaTubes.Nodes(f, k, xz, points);
                int2[] pts = new int2[nodes];
                for (int i = 0; i < nodes; i++) pts[i] = points[i];
                float[] m = nodes > 0 ? GraphEvaluator.SamplePoints(_graph, seed, pts, new[]{ GraphOutputs.SurfaceUnfeatured }, out _) : Array.Empty<float>();
                string why = "the ribbon's end";
                int kept = nodes;
                for (int i = 0; i < nodes; i++){
                    float sf = LavaTubes.NodeSurface(f, xz[i].x, xz[i].y, m[i]);
                    if (float.IsNaN(m[i]) || sf < Sea(seed) + LavaTubes.SeaMargin){
                        why = $"surface {sf:0} under the sea + 2 at node {i}";
                        kept = i;
                        break;
                    }

                    if (sf > LavaTubes.MaxSurface){
                        why = $"surface {sf:0} over the cap at node {i}";
                        kept = i;
                        break;
                    }
                }

                s.Append($"    tube {k}: ribbon {VolcanoShapes.RibbonLength(f, k):0} long, {nodes} nodes, kept {kept} (stops at {why}); M ");
                s.AppendLine(string.Join(" ", m.Select(v => v.ToString("0", CultureInfo.InvariantCulture))));
            }

            return s.ToString().TrimEnd();
        }

        private static readonly UnityEngine.Color32 SkyColour = new(150, 190, 235, 255), AirColour = new(15, 15, 15, 255), WaterColour = new(40, 90, 220, 255),
            LavaColour = new(255, 110, 20, 255), IceColour = new(235, 245, 255, 255), TubeColour = new(0, 0, 0, 255), LightColour = new(255, 255, 255, 255),
            FilledColour = new(220, 30, 30, 255);

        /// <summary>A voxel's sheet colour: fluids fixed, the volcanic rocks by name, every other voxel a muted colour from its name.</summary>
        private UnityEngine.Color32 SheetColour(in WorldGenConfig cfg, ushort v){
            if (v == cfg.WaterVoxel) return WaterColour;
            if (v == cfg.Caves.LavaVoxel) return LavaColour;
            if (v == cfg.IceVoxel) return IceColour;
            string name = _ids.Name(v) ?? "?";
            if (name.Contains("Basalt")) return new UnityEngine.Color32(45, 45, 62, 255);
            if (name.Contains("Obsidian")) return new UnityEngine.Color32(100, 40, 130, 255);
            if (name.Contains("Sulfur")) return new UnityEngine.Color32(220, 210, 60, 255);
            if (name.Contains("Ash")) return new UnityEngine.Color32(120, 112, 105, 255);
            if (name.Contains("Tuff")) return new UnityEngine.Color32(175, 165, 120, 255);
            if (name.Contains("Deepslate")) return new UnityEngine.Color32(92, 92, 98, 255);
            if (name.EndsWith(":Stone")) return new UnityEngine.Color32(150, 150, 150, 255);
            uint h = 2166136261u;
            foreach (char c in name) h = (h ^ c) * 16777619u;
            return new UnityEngine.Color32((byte)(110 + h % 90), (byte)(110 + (h >> 8) % 90), (byte)(100 + (h >> 16) % 90), 255);
        }

        private UnityEngine.Color32 VoxelColour(in WorldGenConfig cfg, DensityProbeResult p, int c, int y){
            ushort v = p.Voxels[c * H + y];
            return v == 0 ? y <= p.Heightmap[c] ? AirColour : SkyColour : SheetColour(cfg, v);
        }

        /// <summary>
        ///     A vertical cut along x through the volcano's centre, shifted in z per layer to the pipe's axis, so the noisy pipe
        ///     stays in the picture from the chamber to the crater.
        /// </summary>
        private void SheetCut(in WorldGenConfig cfg, in Feature f, string path){
            VolcanoUnderground.Pipe shape = VolcanoUnderground.PipeOf(f);
            float2 dir = new(1f, 0f), across = new(0f, 1f);
            int half = f.ShapeRadius + 40, length = 2 * half, rows = math.min(H, 346);
            UnityEngine.Color32[] px = new UnityEngine.Color32[length * rows];
            Dictionary<int2, DensityProbeResult> probes = new();
            try{
                for (int y = 0; y < rows; y++){
                    float side = math.dot(shape.Axis(y) - shape.Centre, across);
                    for (int i = 0; i < length; i++){
                        float2 q = shape.Centre + across * side + dir * (i - half);
                        int2 column = (int2)math.floor(q + .5f), origin = Origin(column);
                        if (!probes.TryGetValue(origin, out DensityProbeResult p)) probes[origin] = p = DensityProbe.Run(_graph, cfg, origin);
                        int2 l = column - origin;
                        px[y * length + i] = VoxelColour(cfg, p, l.x * N + l.y, y);
                    }
                }
            }
            finally{
                foreach (DensityProbeResult p in probes.Values) p.Dispose();
            }

            GeologyReport.WritePng(px, length, rows, path);
        }

        private void SheetPlan(in WorldGenConfig cfg, in Feature f, LavaTubes.Segment[] segs, int slice, string planPath, string slicePath){
            int half = f.ShapeRadius + 16, side = 2 * half;
            int2 lo = f.Centre - half;
            int[] height = new int[side * side];
            byte[] mark = new byte[side * side];
            UnityEngine.Color32[] cut = new UnityEngine.Color32[side * side];
            for (int ox = Origin(lo).x; ox < lo.x + side; ox += N)
            for (int oz = Origin(lo).y; oz < lo.y + side; oz += N){
                List<LavaTubes.Segment> near = new();
                foreach (LavaTubes.Segment s in segs){
                    s.Bounds(H, out int3 a, out int3 b);
                    if (b.x >= ox && a.x < ox + N && b.z >= oz && a.z < oz + N) near.Add(s);
                }

                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, new int2(ox, oz));
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int i = ox + x - lo.x, j = oz + z - lo.y;
                    if (i < 0 || j < 0 || i >= side || j >= side) continue;
                    int c = x * N + z, top = p.Heightmap[c], wx = ox + x, wz = oz + z;
                    height[j * side + i] = top;
                    cut[j * side + i] = VoxelColour(cfg, p, c, slice);
                    foreach (LavaTubes.Segment s in near){
                        s.Bounds(H, out int3 a, out int3 b);
                        for (int y = math.max(1, a.y); y <= math.min(b.y, H - 1); y++){
                            if (!s.Contains(wx, y, wz, top)) continue;
                            byte solid = p.Solid[c * H + y];
                            byte m = solid == 1 ? (byte)3 : s.Kind == LavaTubes.Skylight || y >= top ? (byte)2 : (byte)1;
                            if (m > mark[j * side + i]) mark[j * side + i] = m;
                        }
                    }
                }
            }

            UnityEngine.Color32[] px = new UnityEngine.Color32[side * side];
            for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++){
                int h = height[j * side + i];
                int w = height[j * side + math.max(i - 1, 0)], e = height[j * side + math.min(i + 1, side - 1)];
                int s = height[math.max(j - 1, 0) * side + i], n = height[math.min(j + 1, side - 1) * side + i];
                float shade = math.saturate(.6f + .08f * (w - e + s - n));
                bool contour = h / 20 != w / 20 || h / 20 != s / 20;
                byte g = (byte)(contour ? 70 : 100 + 140 * shade);
                px[j * side + i] = mark[j * side + i] switch{
                    3 => FilledColour,
                    2 => LightColour,
                    1 => TubeColour,
                    _ => new UnityEngine.Color32(g, g, g, 255)
                };
            }

            GeologyReport.WritePng(px, side, side, planPath);
            GeologyReport.WritePng(cut, side, side, slicePath);
        }

        /// <summary>The section along tube 0, one column per block of its centre line; returns its length and openings.</summary>
        private string SheetTube(in WorldGenConfig cfg, LavaTubes.Segment[] segs, string path){
            List<LavaTubes.Segment> tube = new();
            foreach (LavaTubes.Segment s in segs){
                if (s.Kind != LavaTubes.Tube) continue;
                if (tube.Count > 0 && math.any(tube[^1].B != s.A)) break;
                tube.Add(s);
            }

            if (tube.Count == 0) return "no tube";
            List<int2> columns = new();
            foreach (LavaTubes.Segment s in tube){
                float l = math.length(s.B.xz - s.A.xz);
                for (float t = 0f; t < l; t += 1f) columns.Add((int2)math.floor(math.lerp(s.A.xz, s.B.xz, t / l)));
            }

            int y0 = math.max(0, (int)tube.Min(s => math.min(s.A.y, s.B.y)) - 20), y1 = math.min(H, (int)tube.Max(s => math.max(s.A.y, s.B.y)) + 40);
            int rows = y1 - y0, length = columns.Count;
            UnityEngine.Color32[] px = new UnityEngine.Color32[length * rows];
            Dictionary<int2, List<int>> byChunk = new();
            for (int i = 0; i < length; i++){
                int2 o = Origin(columns[i]);
                if (!byChunk.TryGetValue(o, out List<int> list)) byChunk[o] = list = new List<int>();
                list.Add(i);
            }

            foreach (KeyValuePair<int2, List<int>> e in byChunk){
                using DensityProbeResult p = DensityProbe.Run(_graph, cfg, e.Key);
                foreach (int i in e.Value){
                    int2 l = columns[i] - e.Key;
                    int c = l.x * N + l.y;
                    for (int y = y0; y < y1; y++) px[(y - y0) * length + i] = VoxelColour(cfg, p, c, y);
                }
            }

            GeologyReport.WritePng(px, length, rows, path);
            int lights = segs.Count(s => s.Kind == LavaTubes.Skylight);
            return $"tube 0 {length} long, y {y0}..{y1}, {lights} skylights in all";
        }
    }
}
