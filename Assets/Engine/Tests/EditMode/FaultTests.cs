using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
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
    ///     Faults, scarp and unconformity of WorldGen v2 (§10.10, §10.14) on the shipped graph and settings: the
    ///     scarp stays inside the fault region, 3…10 high and never higher than the throw, with none on river water, the
    ///     coast, the ocean or Mountain ground; the datum jumps on the scarp's up side only (AD-83); the folded province's
    ///     old bands end at the cut under the young cover; the near-fault feature condition and the quartz vein's fault
    ///     preference follow the chunk's fault distance.
    /// </summary>
    [Category(TestAreas.Geology)]
    public class FaultTests{
        private const int Size = DensityLayout.ChunkSize, Height = DensityLayout.Height, Offset = DensityLayout.ChunkLatticeOffset;

        /// <summary>The scarp's smoothstep half width in fault-field units (NoiseGraph.json, fault_scarp).</summary>
        private const float ScarpHalfWidth = 0.008f;

        private static readonly string[] Outputs ={
            GraphOutputs.FaultScarp, GraphOutputs.FaultThrow, GraphOutputs.FaultRegion, GraphOutputs.FaultField, GraphOutputs.Continentalness,
            GraphOutputs.River, GraphOutputs.ProvinceA, GraphOutputs.ProvinceB
        };

        private const int OScarp = 0, OThrow = 1, ORegion = 2, OField = 3, OC = 4, ORiver = 5, OA = 6, OB = 7;

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private FixtureVoxelIds _ids;
        private BiomeSet _set;
        private BiomeLayout _layout;
        private GeologySlots _slots;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _slots = GeologySlots.Of(_graph);
            Assert.IsTrue(_slots.IsCreated, "the shipped graph has every geology output");
            Assert.GreaterOrEqual(_slots.FaultThrow, 0, "the shipped graph has fault_throw");
            _set = AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath);
            _layout = BiomeLayout.FromBiomeSet(_set);
            _ids = new FixtureVoxelIds();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _worldGen, _graph);
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        private byte BiomeId(string name){
            int id = _layout.Biomes.FindIndex(b => b.Name == name);
            Assert.GreaterOrEqual(id, 0, name);
            return (byte)id;
        }

        private ushort VoxelNamed(string name){
            for (int i = 1; i < _ids.Count; i++)
                if (_ids.VoxelOf(i) && _ids.VoxelOf(i).name == name)
                    return (ushort)i;
            Assert.Fail($"no voxel {name}");
            return 0;
        }

        /// <summary>A lattice-snapped grid of side × side points <paramref name="stride" /> apart around <paramref name="centre" />.</summary>
        private static int2[] Grid(int2 centre, int side, int stride){
            int2 start = (centre - side / 2 * stride) / 4 * 4;
            int2[] points = new int2[side * side];
            for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++)
                points[j * side + i] = start + new int2(i, j) * stride;
            return points;
        }

        private float[] Sample(uint seed, int2[] points){
            return GraphEvaluator.SamplePoints(_graph, seed, points, Outputs, out _);
        }

        /// <summary>The smallest fault-field gradient per block a crossing must have: the scarp's ramp is then at most 8 blocks wide.</summary>
        private const float MinCrossingGradient = ScarpHalfWidth / 4f;

        /// <summary>
        ///     Lattice columns on a fault trace where the scarp stands at full gate: within a block of the trace (|field| /
        ///     |gradient|, the gradient from the lattice neighbours +4 in x and z), a steep field (no flat spot where the
        ///     field only touches 0), the region gate full and some scarp; at least 256 blocks apart, nearest to
        ///     <paramref name="from" /> first.
        /// </summary>
        private List<int2> Crossings(uint seed, int2 from, int count){
            List<int2> candidates = new();
            for (int ring = 0; ring < 4 && candidates.Count < count * 8; ring++) candidates.AddRange(Candidates(seed, from + new int2(ring * 9000, -ring * 7000)));
            List<int2> found = new();
            foreach (int2 c in candidates.OrderBy(p => math.lengthsq((float2)(p - from)))){
                if (found.Count == count) break;
                if (found.All(q => math.lengthsq((float2)(q - c)) >= 256f * 256f)) found.Add(c);
            }

            return found;
        }

        private readonly Dictionary<(uint seed, int2 from), List<int2>> _candidates = new();

        /// <summary>The columns of one square of <see cref="Crossings" />, near or far apart; several tests ask for the same square.</summary>
        private List<int2> Candidates(uint seed, int2 from){
            if (_candidates.TryGetValue((seed, from), out List<int2> known)) return known;
            List<int2> candidates = new();
            int2[] grid = Grid(from, 400, 16);
            int2[] points = new int2[grid.Length * 3];
            for (int p = 0; p < grid.Length; p++){
                points[p * 3] = grid[p];
                points[p * 3 + 1] = grid[p] + new int2(4, 0);
                points[p * 3 + 2] = grid[p] + new int2(0, 4);
            }

            float[] v = Sample(seed, points);
            for (int p = 0; p < grid.Length; p++){
                int k = p * 3 * Outputs.Length;
                float f = v[k + OField];
                float2 gradient = new float2(v[k + Outputs.Length + OField] - f, v[k + 2 * Outputs.Length + OField] - f) / 4f;
                float g = math.length(gradient);
                if (g >= MinCrossingGradient && math.abs(f) < g && v[k + ORegion] > .99f && v[k + OScarp] > 1.4f) candidates.Add(grid[p]);
            }

            _candidates[(seed, from)] = candidates;
            return candidates;
        }

        #region Scarp and throw values

        /// <summary>
        ///     On five seeds, a 12 km grid: the scarp and the throw are 0 outside the fault region, the scarp stays in
        ///     0…10, the throw in 0…24, the scarp never exceeds the throw, the scarp is 0 on the down side and on the coast and
        ///     ocean ground (C below 0.03), and some ground carries a scarp.
        /// </summary>
        [Test]
        public void Scarp_StaysInsideTheFaultRegion_WithinItsHeights(){
            int2[] points = Grid(int2.zero, 384, 32);
            foreach (uint seed in BiomeWorldReport.Seeds){
                float[] v = Sample(seed, points);
                int withScarp = 0, full = 0;
                for (int p = 0; p < points.Length; p++){
                    int k = p * Outputs.Length;
                    float scarp = v[k + OScarp], faultThrow = v[k + OThrow], region = v[k + ORegion], field = v[k + OField];
                    // Over all points one text each would take longer than the sampling. The negated tests also catch a NaN.
                    string wrong = !(scarp >= 0f && scarp <= 10f + 1e-3f) ? "a scarp outside 0…10"
                        : !(faultThrow >= 0f && faultThrow <= 24f + 1e-3f) ? "a throw outside 0…24"
                        : !(scarp <= faultThrow + 1e-4f) ? "a scarp over the throw"
                        : !GeologyLayer.InFaultRegion(region) && (scarp != 0f || faultThrow != 0f) ? "a scarp or throw outside the region"
                        : field <= -ScarpHalfWidth && scarp != 0f ? "a scarp on the down side"
                        : v[k + OC] <= .03f && scarp != 0f ? "a scarp on the coast or ocean"
                        : null;
                    if (wrong != null) Assert.Fail($"seed {seed} at {points[p]}: {wrong} (scarp {scarp:R}, throw {faultThrow:R}, region {region:R}, field {field:R})");
                    if (scarp > 0f) withScarp++;
                    if (scarp >= 3f) full++;
                }

                TestContext.WriteLine($"seed {seed}: scarp on {100.0 * withScarp / points.Length:0.00} % of the grid, ≥ 3 blocks on {100.0 * full / points.Length:0.00} %");
                Assert.Greater(full, 0, $"seed {seed}: some ground carries a full scarp");
            }
        }

        /// <summary>No scarp on Mountain ground or on river water (DEC-347): the biome sampler's columns on three seeds.</summary>
        [Test]
        public void Scarp_IsNoneOnMountainGroundOrRiverWater(){
            byte mountain = BiomeId("Mountain");
            int2[] points = Grid(new int2(1000, -2000), 256, 48);
            float2[] columns = points.Select(p => (float2)p).ToArray();
            int mountainSeen = 0, riverSeen = 0;
            foreach (uint seed in BiomeWorldReport.Seeds.Take(3)){
                float[] v = Sample(seed, points);
                using BiomeColumns c = BiomeColumnSampler.Sample(_graph, _worldGen.Layout, seed, columns, waterLevel: _worldGen.WaterLevel);
                for (int p = 0; p < points.Length; p++){
                    float scarp = v[p * Outputs.Length + OScarp];
                    if (c.Biome[p] == mountain){
                        mountainSeen++;
                        Assert.AreEqual(0f, scarp, $"seed {seed}: scarp on Mountain ground at {points[p]}");
                    }

                    if (c.Wet[p] != 0 && v[p * Outputs.Length + ORiver] > 0f && v[p * Outputs.Length + OC] > .03f){
                        riverSeen++;
                        Assert.AreEqual(0f, scarp, $"seed {seed}: scarp on river water at {points[p]}");
                    }
                }
            }

            TestContext.WriteLine($"Mountain columns {mountainSeen}, river-water columns {riverSeen}");
            Assert.Greater(mountainSeen, 0);
            Assert.Greater(riverSeen, 0);
        }

        /// <summary>
        ///     At three full-gate crossings the chunk's P1g gives the throw to the up side only, as the bilinear
        ///     <c>fault_throw</c> (AD-83), and the scarp's lattice values are 0 on the down side and full on the up side; the
        ///     surface on the up side lies higher.
        /// </summary>
        [Test]
        public void Throw_IsOnTheScarpsUpSide([Values(0, 1, 2)] int which){
            List<int2> crossings = Crossings(_worldGen.Seed, new int2(512, 512), 3);
            Assert.Greater(crossings.Count, which, "full-gate fault crossings found");
            int2 origin = (int2)math.floor((float2)(crossings[which] - Size / 2) / 4f) * 4;
            using DensityProbeResult probe = DensityProbe.Run(_graph, _worldGen, origin);
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                int c = x * Size + z;
                int li = Offset + (x >> 2), lj = Offset + (z >> 2);
                float tx = (x & 3) * .25f, tz = (z & 3) * .25f;
                float f = Bilinear(probe, _slots.FaultField, li, lj, tx, tz), t = Bilinear(probe, _slots.FaultThrow, li, lj, tx, tz);
                string at = $"column {origin + new int2(x, z)}";
                Assert.AreEqual(GeologyLayer.DatumThrow(f, t), probe.FaultThrow[c], 1e-5f, at + " throw");
                if (probe.FaultSide[c] < 0) Assert.AreEqual(0f, probe.FaultThrow[c], at + " no throw on the down side");
                if (probe.FaultSide[c] > 0 && probe.Heightmap[c] >= 0 && probe.FaultDistance[c] is >= 3f and <= 10f)
                    Assert.Greater(probe.FaultThrow[c], 4f, at + " throw near the trace at full gate");
            }

            int scarpSlot = _graph.Output(GraphOutputs.FaultScarp).LatticeValue;
            for (int j = 0; j < DensityLayout.LatticeSize; j++)
            for (int i = 0; i < DensityLayout.LatticeSize; i++){
                float f = probe.Lattice[(_slots.FaultField * DensityLayout.LatticeSize + j) * DensityLayout.LatticeSize + i];
                float s = probe.Lattice[(scarpSlot * DensityLayout.LatticeSize + j) * DensityLayout.LatticeSize + i];
                if (f <= -ScarpHalfWidth) Assert.AreEqual(0f, s, $"lattice ({i}, {j}): scarp on the down side");
            }

            float step = SurfaceStep(probe, out float jump, out float meanUp, out int up, out int down);
            Assert.Greater(up, 0);
            Assert.Greater(down, 0);
            TestContext.WriteLine($"crossing {crossings[which]}: surface step {step:0.0} (up {up}, down {down}, mean top up side {meanUp:0.0}), datum jump {jump:0.0}");
            Assert.Greater(step, 1f, "the up side stands higher, the terrain's slope taken out");
        }

        /// <summary>
        ///     The surface step across the trace in a probed chunk: a least-squares fit h = a + b·x + c·z + step·side over
        ///     the land columns 3…10 blocks from the trace (side 1 up, 0 down), so the terrain's own slope across the fault
        ///     does not count; NaN when a side has no column. <paramref name="jump" /> is the largest datum jump there.
        /// </summary>
        private static float SurfaceStep(DensityProbeResult probe, out float jump, out float meanUp, out int up, out int down){
            double[,] m = new double[4, 5];
            double sumUp = 0;
            up = down = 0;
            jump = 0f;
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                int c = x * Size + z;
                float d = probe.FaultDistance[c];
                if (probe.Heightmap[c] < 0 || d < 3f || d > 10f) continue;
                double side = probe.FaultSide[c] > 0 ? 1 : 0;
                if (side > 0){
                    up++;
                    sumUp += probe.Heightmap[c];
                    jump = math.max(jump, probe.FaultThrow[c]);
                }
                else down++;
                double[] row ={ 1, x - Size / 2, z - Size / 2, side, probe.Heightmap[c] };
                for (int r = 0; r < 4; r++)
                for (int k = 0; k < 5; k++)
                    m[r, k] += row[r] * row[k];
            }

            meanUp = up > 0 ? (float)(sumUp / up) : float.NaN;
            if (up == 0 || down == 0) return float.NaN;
            for (int col = 0; col < 4; col++){
                int pivot = col;
                for (int r = col + 1; r < 4; r++)
                    if (math.abs(m[r, col]) > math.abs(m[pivot, col])) pivot = r;
                for (int k = 0; k < 5; k++) (m[col, k], m[pivot, k]) = (m[pivot, k], m[col, k]);
                if (math.abs(m[col, col]) < 1e-9) return float.NaN;
                for (int r = 0; r < 4; r++){
                    if (r == col) continue;
                    double f = m[r, col] / m[col, col];
                    for (int k = col; k < 5; k++) m[r, k] -= f * m[col, k];
                }
            }

            return (float)(m[3, 4] / m[3, 3]);
        }

        private static float Bilinear(DensityProbeResult p, int value, int i, int j, float tx, float tz){
            float a = p.LatticeAt(value, i, j), b = p.LatticeAt(value, i + 1, j), c = p.LatticeAt(value, i, j + 1), d = p.LatticeAt(value, i + 1, j + 1);
            return math.lerp(math.lerp(a, b, tx), math.lerp(c, d, tx), tz);
        }

        #endregion

        #region Unconformity

        /// <summary>
        ///     In folded-province chunks away from Mountain, the Desert and the Badlands (their own rock
        ///     rows), with the fold term off so the test knows the datum: the old StoneGrey bands lie at or under the cut
        ///     (datum − 12, the throw included) and the young Limestone cover only above it; both show.
        /// </summary>
        [Test]
        public void Unconformity_CutsTheOldBandsUnderTheYoungCover(){
            ushort grey = VoxelNamed("StoneGrey"), cover = VoxelNamed("Limestone");
            byte mountain = BiomeId("Mountain"), desert = BiomeId("Desert"), badlands = BiomeId("Badlands");
            WorldGenConfig cfg = _worldGen;
            cfg.Strata.FoldAmplitude = 0f;
            float cutOffset = -12f;
            int2[] points = Grid(new int2(-2000, 3000), 160, 128);
            float[] v = Sample(cfg.Seed, points);
            List<int2> chunks = new();
            for (int p = 0; p < points.Length && chunks.Count < 4; p++){
                int k = p * Outputs.Length;
                if (GeologyLayer.ProvinceOf(v[k + OA], v[k + OB]) != Province.Folded || v[k + OC] < .15f) continue;
                if (math.abs(v[k + OA]) < .05f || math.abs(v[k + OB]) < .05f) continue;
                chunks.Add((int2)math.floor((float2)points[p] / Size) * Size);
            }

            Assert.Greater(chunks.Count, 0, "folded inland chunks found");
            int greySeen = 0, coverSeen = 0;
            foreach (int2 origin in chunks){
                using DensityProbeResult probe = DensityProbe.Run(_graph, cfg, origin);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int c = x * Size + z;
                    if (probe.Province[c] != (byte)Province.Folded || float.IsNaN(probe.Datum[c])) continue;
                    int4 ids = probe.BlendBiomes[c];
                    bool other = false;
                    for (int q = 0; q < 4; q++)
                        other |= probe.BlendWeights[c][q] > 0f && (ids[q] == mountain || ids[q] == desert || ids[q] == badlands);
                    if (other) continue;
                    int cut = (int)math.floor(probe.Datum[c] + probe.FaultThrow[c] + cutOffset);
                    for (int y = 0; y < Height; y++){
                        ushort voxel = probe.Voxels[c * Height + y];
                        if (voxel == grey){
                            greySeen++;
                            Assert.LessOrEqual(y, cut, $"old band above the cut at {origin + new int2(x, z)}, y {y}");
                        }
                        else if (voxel == cover){
                            coverSeen++;
                            Assert.Greater(y, cut, $"young cover under the cut at {origin + new int2(x, z)}, y {y}");
                        }
                    }
                }
            }

            TestContext.WriteLine($"{chunks.Count} chunks: old band voxels {greySeen}, young cover voxels {coverSeen}");
            Assert.Greater(greySeen, 0, "the old bands show");
            Assert.Greater(coverSeen, 0, "the young cover shows");
        }

        #endregion

        #region Near fault, quartz preference

        /// <summary>
        ///     A test row with NearFault 16: every kept feature lies inside the fault region within 16 blocks of a trace, as
        ///     the chunk measures it (the point program at the centre and its lattice neighbours); the near list is part of
        ///     the list without the condition; and a chunk lists the same features as the rectangle.
        /// </summary>
        [Test]
        public void NearFault_KeepsOnlyCandidatesNearATrace(){
            FeatureType Row(float near) => new(){ Name = "test_spring", CellSize = 64, Rarity = 1f, RadiusMin = 4, RadiusMax = 8, Salt = 903, NearFault = near };
            int2 at = Crossings(_worldGen.Seed, new int2(512, 512), 1).First();
            int2 lo = at - 1024, hi = at + 1024;
            WorldGenConfig near = _worldGen, all = _worldGen;
            near.Features = FeatureConfig.Create(new[]{ Row(16f) }, _set, Allocator.Persistent);
            all.Features = FeatureConfig.Create(new[]{ Row(0f) }, _set, Allocator.Persistent);
            try{
                Assert.IsNull(FeatureList.Bind(near.Features, _graph));
                Assert.IsNull(FeatureList.Bind(all.Features, _graph));
                Feature[] kept = FeatureList.Find(_graph, near, lo, hi);
                HashSet<Feature> every = new(FeatureList.Find(_graph, all, lo, hi));
                Assert.Greater(kept.Length, 0, "features near the fault");
                Assert.Less(kept.Length, every.Count, "the condition drops some");
                string[] outputs ={ GraphOutputs.FaultField, GraphOutputs.FaultRegion };
                foreach (Feature f in kept){
                    Assert.IsTrue(every.Contains(f), $"{f} without the condition too");
                    float[] v = GraphEvaluator.SamplePoints(_graph, near.Seed, new[]{ f.Centre, f.Centre + new int2(4, 0), f.Centre + new int2(0, 4) }, outputs, out _);
                    Assert.IsTrue(GeologyLayer.InFaultRegion(v[1]), $"{f} in the fault region");
                    float d = GeologyLayer.FaultDistance(v[0], GeologyLayer.CellGradient(v[0], v[2], v[4], 0f, 0f, 0f));
                    Assert.LessOrEqual(d, 16f + 1e-3f, $"{f} within 16 of the trace");
                }

                int2 origin = (int2)math.floor((float2)at / Size) * Size;
                using DensityProbeResult probe = DensityProbe.Run(_graph, near, origin, DensityChunk.PassP1);
                HashSet<Feature> chunk = new(probe.Features.GetSubArray(0, probe.FeatureCount).ToArray());
                int m = near.Features.Types[0].ListMargin;
                HashSet<Feature> expected = new(kept.Where(f => math.all(f.Centre >= origin - m) && math.all(f.Centre <= origin + (Size - 1) + m)));
                Assert.IsTrue(expected.SetEquals(chunk), $"chunk {origin}: {chunk.Count} vs {expected.Count}");
            }
            finally{
                near.Features.Dispose();
                all.Features.Dispose();
            }
        }

        [Test]
        public void FaultPreference_IsFullWithinTheReachAndFades(){
            Assert.AreEqual(1f, GeologyLayer.FaultPreference(0f, 32f));
            Assert.AreEqual(1f, GeologyLayer.FaultPreference(32f, 32f));
            Assert.AreEqual(.5f, GeologyLayer.FaultPreference(32f + GeologyLayer.FaultPreferenceFade / 2f, 32f), 1e-6f);
            Assert.AreEqual(0f, GeologyLayer.FaultPreference(32f + GeologyLayer.FaultPreferenceFade, 32f));
            Assert.AreEqual(0f, GeologyLayer.FaultPreference(GeologyLayer.MaxFaultDistance, 60f), "outside the region");
            Assert.AreEqual(0f, GeologyLayer.FaultPreference(0f, 0f), "no reach");
            Assert.AreEqual(4f, GeologyLayer.DatumThrow(0f, 4f));
            Assert.AreEqual(0f, GeologyLayer.DatumThrow(-1e-6f, 4f));
        }

        /// <summary>
        ///     Along full-gate crossings outside the quartz vein's biomes and provinces, its fault reach adds quartz near the
        ///     trace: more vein voxels with the shipped reach than with none.
        /// </summary>
        [Test]
        public void QuartzVein_PrefersTheFaults(){
            Assert.Greater(_worldGen.Caves.VeinThird.FaultReach, 0f, "the shipped quartz vein has a fault reach");
            ushort filler = _worldGen.Caves.VeinThird.Filler;
            WorldGenConfig off = _worldGen;
            off.Caves.VeinThird.FaultReach = 0f;
            int with = 0, without = 0;
            foreach (int2 at in Crossings(_worldGen.Seed, new int2(-1536, 2048), 12)){
                int2 origin = (int2)math.floor((float2)at / Size) * Size;
                using DensityProbeResult a = DensityProbe.Run(_graph, _worldGen, origin);
                using DensityProbeResult b = DensityProbe.Run(_graph, off, origin);
                for (int i = 0; i < a.Voxels.Length; i++){
                    if (a.Voxels[i] == filler) with++;
                    if (b.Voxels[i] == filler) without++;
                }
            }

            TestContext.WriteLine($"quartz vein filler: {with} with the fault reach, {without} without");
            Assert.Greater(with, without);
        }

        /// <summary>The validators: FaultReach only on the third vein and inside its bounds; NearFault inside [0, 64).</summary>
        [Test]
        public void Validators_RefuseBadFaultFields(){
            Assert.IsTrue(FeatureRules.Errors(new[]{ new FeatureType{ Name = "bad", NearFault = 64f } }).Any(e => e.Contains("NearFault")));
            Assert.IsFalse(FeatureRules.Errors(new[]{ new FeatureType{ Name = "good", NearFault = 16f } }).Any(e => e.Contains("NearFault")));
        }

        #endregion

        #region Report

        /// <summary>
        ///     The fault report (§10.14, §13.5): per seed on a 12 km grid at stride 16 the fault region's share of the land,
        ///     the land with a scarp, the scarp trace length per km² of land (Cauchy–Crofton from the grid's sign changes),
        ///     the step height and throw at the crossings, the rivers crossed by a scarp; on seed 1337 the measured surface
        ///     step and datum jump in chunks at 20 crossings, and tour spots. Writes Temp/fault-report.txt.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void FaultReport_FiveSeeds(){
            const int side = 768, stride = 16;
            System.Text.StringBuilder sb = new();
            sb.AppendLine("Fault report (12 km grid, stride 16, five seeds)");
            int2[] points = Grid(int2.zero, side, stride);
            float2[] columns = points.Select(p => (float2)p).ToArray();
            byte mountain = BiomeId("Mountain");
            foreach (uint seed in BiomeWorldReport.Seeds){
                float[] v = Sample(seed, points);
                using BiomeColumns c = BiomeColumnSampler.Sample(_graph, _worldGen.Layout, seed, columns, waterLevel: _worldGen.WaterLevel);
                long land = 0, region = 0, scarped = 0, crossings = 0, riverCrossed = 0, riverBank = 0, mountainScarp = 0;
                List<float> steps = new(), throws = new();
                for (int j = 0; j < side; j++)
                for (int i = 0; i < side; i++){
                    int p = j * side + i, k = p * Outputs.Length;
                    if (c.Wet[p] != 0) continue;
                    land++;
                    if (GeologyLayer.InFaultRegion(v[k + ORegion])) region++;
                    if (v[k + OScarp] > .5f) scarped++;
                    if (c.Biome[p] == mountain && v[k + OScarp] > 0f) mountainScarp++;
                    for (int axis = 0; axis < 2; axis++){
                        int q = axis == 0 ? (i + 1 < side ? p + 1 : -1) : (j + 1 < side ? p + side : -1);
                        if (q < 0) continue;
                        int kq = q * Outputs.Length;
                        if ((v[k + OField] >= 0f) == (v[kq + OField] >= 0f)) continue;
                        int upK = v[k + OField] >= 0f ? k : kq, downK = upK == k ? kq : k;
                        float step = v[upK + OScarp] - v[downK + OScarp];
                        if (step <= .5f) continue;
                        crossings++;
                        steps.Add(step);
                        throws.Add(v[upK + OThrow]);
                        bool riverP = c.Wet[p] != 0 && v[k + ORiver] > 0f, riverQ = c.Wet[q] != 0 && v[kq + ORiver] > 0f;
                        if ((riverP && v[k + OScarp] > .5f) || (riverQ && v[kq + OScarp] > .5f)) riverCrossed++;
                        else if (riverP || riverQ) riverBank++;
                    }
                }

                double km2 = land * (double)stride * stride / 1e6;
                double lengthKm = math.PI / 4.0 * crossings * stride / 1000.0;
                steps.Sort();
                throws.Sort();
                sb.AppendLine($"seed {seed}: land {km2:0.0} km², fault region {100.0 * region / land:0.0} % of the land, scarp ≥ 0.5 on {100.0 * scarped / land:0.00} %");
                sb.AppendLine($"  scarp trace {lengthKm:0.0} km = {lengthKm / km2:0.000} km per km² of land ({lengthKm / (km2 * region / land):0.00} per km² of fault region)");
                sb.AppendLine($"  step at the crossings p10/p50/p90/max {Pct(steps, .1):0.0}/{Pct(steps, .5):0.0}/{Pct(steps, .9):0.0}/{Pct(steps, 1):0.0} blocks; " +
                              $"throw {Pct(throws, .1):0.0}/{Pct(throws, .5):0.0}/{Pct(throws, .9):0.0}/{Pct(throws, 1):0.0}");
                sb.AppendLine($"  rivers crossed by a scarp (scarp on the river water): {riverCrossed} (target 0), scarps ending at a river bank: {riverBank}; Mountain columns with a scarp: {mountainScarp} (target 0)");
            }

            sb.AppendLine();
            sb.AppendLine("Seed 1337, chunks at 20 crossings: surface step (fit over the tops 3…10 blocks from the trace, slope taken out) and datum jump (throw on the up side)");
            List<float> measured = new(), jumps = new();
            foreach (int2 at in Crossings(_worldGen.Seed, new int2(512, 512), 20)){
                int2 origin = (int2)math.floor((float2)(at - Size / 2) / 4f) * 4;
                using DensityProbeResult probe = DensityProbe.Run(_graph, _worldGen, origin);
                float step = SurfaceStep(probe, out float jump, out float meanUp, out _, out _);
                if (float.IsNaN(step)) continue;
                measured.Add(step);
                jumps.Add(jump);
                sb.AppendLine($"  tp {at.x} {(int)meanUp + 3} {at.y}  · surface step {step:0.0}, datum jump {jump:0.0}");
            }

            measured.Sort();
            jumps.Sort();
            sb.AppendLine($"  surface step p10/p50/p90 {Pct(measured, .1):0.0}/{Pct(measured, .5):0.0}/{Pct(measured, .9):0.0}; datum jump {Pct(jumps, .1):0.0}/{Pct(jumps, .5):0.0}/{Pct(jumps, .9):0.0}");
            sb.AppendLine();
            sb.AppendLine("Seed 1337, folded inland chunks (the shipped fold on): surface, the cut (datum + throw − 12) at the centre, and old-band / young-cover voxels in the chunk");
            ushort grey = VoxelNamed("StoneGrey"), cover = VoxelNamed("Limestone");
            int2[] foldedPoints = Grid(new int2(-2000, 3000), 160, 128);
            float[] fv = Sample(_worldGen.Seed, foldedPoints);
            int listed = 0;
            for (int p = 0; p < foldedPoints.Length && listed < 6; p += 7){
                int k = p * Outputs.Length;
                if (GeologyLayer.ProvinceOf(fv[k + OA], fv[k + OB]) != Province.Folded || fv[k + OC] < .15f) continue;
                if (math.abs(fv[k + OA]) < .05f || math.abs(fv[k + OB]) < .05f) continue;
                int2 origin = (int2)math.floor((float2)foldedPoints[p] / Size) * Size;
                using DensityProbeResult probe = DensityProbe.Run(_graph, _worldGen, origin);
                int centre = Size / 2 * Size + Size / 2;
                if (probe.Heightmap[centre] < 0 || float.IsNaN(probe.Datum[centre])) continue;
                int greys = 0, reds = 0;
                for (int i = 0; i < probe.Voxels.Length; i++){
                    if (probe.Voxels[i] == grey) greys++;
                    else if (probe.Voxels[i] == cover) reds++;
                }

                int cut = (int)math.floor(probe.Datum[centre] + probe.FaultThrow[centre] - 12f);
                sb.AppendLine($"  tp {origin.x + Size / 2} {probe.Heightmap[centre] + 3} {origin.y + Size / 2}  · surface {probe.Heightmap[centre]}, cut y {cut}, StoneGrey {greys}, Limestone {reds}");
                listed++;
            }

            string text = sb.ToString();
            System.IO.File.WriteAllText("Temp/fault-report.txt", text);
            TestContext.WriteLine(text);
        }

        private static float Pct(List<float> sorted, double q){
            return sorted.Count == 0 ? float.NaN : sorted[math.clamp((int)math.round(q * (sorted.Count - 1)), 0, sorted.Count - 1)];
        }

        #endregion
    }
}
