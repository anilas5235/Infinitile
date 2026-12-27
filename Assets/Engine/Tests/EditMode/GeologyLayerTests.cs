using System;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The geology layer of WorldGen v2 (§10.10–10.11) on the shipped graph: the geology outputs agree
    ///     bit for bit across chunk borders and between the chunk and the point program (AD-61, AD-89), P1g derives the
    ///     province, its weights and the fault facts from the bilinear lattice values, each province covers about a
    ///     quarter of the world (AD-81) and the fault region 8…12 % of the land (DEC-318).
    /// </summary>
    [Category(TestAreas.Geology)]
    public class GeologyLayerTests{
        private const int Size = DensityLayout.ChunkSize, Lattice = DensityLayout.LatticeSize, Offset = DensityLayout.ChunkLatticeOffset;

        /// <summary>The share grid: 128² points 384 blocks apart (49 km), a multiple of the lattice step.</summary>
        private const int ShareSide = 128, ShareStride = 384;

        private CompiledNoiseGraph _graph;
        private GeneratorConfig _config;
        private GeologySlots _slots;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _slots = GeologySlots.Of(_graph);
            Assert.IsTrue(_slots.IsCreated, "the shipped graph has every geology output");
            _config = TestFixtures.CreateGeneratorConfig(Allocator.Persistent);
            _config.WorldGen.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _config.WorldGen, _graph);
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            TestFixtures.DisposeGeneratorConfig(ref _config);
        }

        private int[] GeologyValues => new[]{ _slots.ProvinceA, _slots.ProvinceB, _slots.FaultField, _slots.FaultRegion, _slots.RockAge, _slots.DatumSource };

        /// <summary>Neighbouring chunks share 15 of 23 lattice columns: there the geology values must be the same bits.</summary>
        [Test]
        public void LatticeValues_AreTheSameAcrossChunkBorders([Values(0, 1)] int axis){
            int2 a = new(-64, 96), step = axis == 0 ? new int2(Size, 0) : new int2(0, Size);
            using DensityProbeResult left = DensityProbe.Run(_graph, _config.WorldGen, a, DensityChunk.PassP1);
            using DensityProbeResult right = DensityProbe.Run(_graph, _config.WorldGen, a + step, DensityChunk.PassP1);
            const int shift = Size / 4;
            int compared = 0;
            foreach (int v in GeologyValues)
                for (int j = 0; j < Lattice; j++)
                for (int i = 0; i < Lattice; i++){
                    int ri = i - (axis == 0 ? shift : 0), rj = j - (axis == 1 ? shift : 0);
                    if (ri < 0 || rj < 0) continue;
                    float l = left.LatticeAt(v, i, j), r = right.LatticeAt(v, ri, rj);
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(l), BitConverter.SingleToInt32Bits(r), $"value {v} at lattice ({i}, {j}): {l} vs {r}");
                    compared++;
                }

            Assert.AreEqual(GeologyValues.Length * Lattice * (Lattice - shift), compared);
        }

        /// <summary>The point program (AD-89) gives the chunk's lattice values, bit for bit, at the chunk's lattice points.</summary>
        [Test]
        public void PointProgram_GivesTheChunksLatticeValues([Values(false, true)] bool interpreterOnly){
            int2 origin = new(1024, -416);
            using DensityProbeResult probe = DensityProbe.Run(_graph, _config.WorldGen, origin, DensityChunk.PassP1, interpreterOnly);
            int2[] points = new int2[Lattice * Lattice];
            for (int j = 0; j < Lattice; j++)
            for (int i = 0; i < Lattice; i++)
                points[j * Lattice + i] = origin - DensityLayout.Padding + 4 * new int2(i, j);
            float[] values = GraphEvaluator.SamplePoints(_graph, _config.WorldGen.Seed, points, GraphOutputs.Geology, out _);
            int[] slots = GeologyValues;
            for (int p = 0; p < points.Length; p++)
            for (int k = 0; k < slots.Length; k++){
                float chunk = probe.LatticeAt(slots[k], p % Lattice, p / Lattice), point = values[p * slots.Length + k];
                Assert.AreEqual(BitConverter.SingleToInt32Bits(chunk), BitConverter.SingleToInt32Bits(point),
                    $"{GraphOutputs.Geology[k]} at {points[p]}: chunk {chunk}, point program {point}");
            }
        }

        [Test]
        public void PointProgram_RefusesPointsOffTheLattice(){
            Assert.Throws<ArgumentException>(() => GraphEvaluator.SamplePoints(_graph, 1u, new[]{ new int2(2, 0) }, GraphOutputs.Geology, out _));
            Assert.Throws<ArgumentException>(() => GraphPoints.Slots(_graph, "no_such_output"));
        }

        /// <summary>
        ///     P1g: at the lattice columns the province is the class of the lattice values; in every column the weights sum to 1
        ///     and pick the province as their largest, the fault side is the sign of the bilinear fault field, the distance lies
        ///     in 0…64 and is 64 outside the region, and the region flag follows the bilinear gate.
        /// </summary>
        [Test]
        public void GeologyPass_DerivesTheColumnsFromTheLattice([Values(0, 1, 2)] int place){
            int2 origin = new int2(-3200, 5120) + place * new int2(2976, -1888);
            using DensityProbeResult probe = DensityProbe.Run(_graph, _config.WorldGen, origin, DensityChunk.PassP1);
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                int c = x * Size + z;
                int li = Offset + (x >> 2), lj = Offset + (z >> 2);
                float tx = (x & 3) * 0.25f, tz = (z & 3) * 0.25f;
                float a = Bilinear(probe, _slots.ProvinceA, li, lj, tx, tz), b = Bilinear(probe, _slots.ProvinceB, li, lj, tx, tz);
                float f = Bilinear(probe, _slots.FaultField, li, lj, tx, tz), region = Bilinear(probe, _slots.FaultRegion, li, lj, tx, tz);
                string at = $"column ({origin.x + x}, {origin.y + z})";

                Assert.AreEqual((byte)GeologyLayer.ProvinceOf(a, b), probe.Province[c], at + " province");
                float4 w = probe.ProvinceWeights[c];
                Assert.AreEqual(1f, math.csum(w), 1e-5f, at + " weights");
                Assert.IsTrue(math.all(w >= 0f), at + " weights ≥ 0");
                Assert.AreEqual(probe.Province[c], MaxIndex(w), at + " the largest weight is the province");
                if ((x & 3) == 0 && (z & 3) == 0)
                    Assert.AreEqual((byte)GeologyLayer.ProvinceOf(probe.LatticeAt(_slots.ProvinceA, li, lj), probe.LatticeAt(_slots.ProvinceB, li, lj)),
                        probe.Province[c], at + " province at the lattice column");

                Assert.AreEqual(GeologyLayer.FaultSide(f), probe.FaultSide[c], at + " fault side");
                Assert.AreEqual(Math.Abs(probe.FaultSide[c]), 1, at + " side is ±1");
                bool inside = GeologyLayer.InFaultRegion(region);
                Assert.AreEqual(inside ? 1 : 0, probe.FaultRegion[c], at + " region flag");
                float d = probe.FaultDistance[c];
                Assert.That(d, Is.InRange(0f, GeologyLayer.MaxFaultDistance), at + " distance");
                if (!inside) Assert.AreEqual(GeologyLayer.MaxFaultDistance, d, at + " distance outside the region");
            }
        }

        /// <summary>Each province covers 25 % ± 8 of the world on each of the five seeds (AD-81, §10.10).</summary>
        [Test]
        public void Provinces_CoverAQuarterEachOnFiveSeeds(){
            int2[] points = ShareGrid();
            string[] outputs ={ GraphOutputs.ProvinceA, GraphOutputs.ProvinceB };
            foreach (uint seed in BiomeWorldReport.Seeds){
                float[] v = GraphEvaluator.SamplePoints(_graph, seed, points, outputs, out _);
                int[] count = new int[GeologyLayer.ProvinceCount];
                for (int p = 0; p < points.Length; p++) count[(int)GeologyLayer.ProvinceOf(v[2 * p], v[2 * p + 1])]++;
                string shares = string.Join(", ", count.Select((n, i) => $"{GeologyNames.Provinces[i]} {100.0 * n / points.Length:0.0} %"));
                TestContext.WriteLine($"seed {seed}: {shares}");
                for (int i = 0; i < count.Length; i++)
                    Assert.That((double)count[i] / points.Length, Is.InRange(0.17, 0.33), $"seed {seed}: {GeologyNames.Provinces[i]} ({shares})");
            }
        }

        /// <summary>The fault region covers 8…12 % of the land over the five seeds (DEC-318); each seed lies within 4…16 %.</summary>
        [Test]
        public void FaultRegion_CoversATenthOfTheLand(){
            float2[] points = ShareGrid().Select(p => (float2)p).ToArray();
            using BiomeLayoutData data = BiomeLayoutData.Create(BiomeLayoutTests.Shipped(), null, Allocator.Persistent);
            long land = 0, inside = 0;
            foreach (uint seed in BiomeWorldReport.Seeds){
                using BiomeColumns c = BiomeColumnSampler.Sample(_graph, data, seed, points, waterLevel: _config.WorldGen.WaterLevel);
                long seedLand = 0, seedInside = 0;
                for (int i = 0; i < points.Length; i++){
                    if (c.Wet[i] != 0) continue;
                    seedLand++;
                    if (GeologyLayer.InFaultRegion(c.FaultRegion[i])) seedInside++;
                }

                double share = seedLand > 0 ? (double)seedInside / seedLand : 0;
                TestContext.WriteLine($"seed {seed}: fault region {100 * share:0.0} % of {seedLand} land samples");
                Assert.That(share, Is.InRange(0.04, 0.16), $"seed {seed}");
                land += seedLand;
                inside += seedInside;
            }

            double pooled = (double)inside / land;
            TestContext.WriteLine($"five seeds: {100 * pooled:0.0} %");
            Assert.That(pooled, Is.InRange(0.08, 0.12));
        }

        /// <summary>The report sampler gives the chunk's province and fault values on lattice columns.</summary>
        [Test]
        public void ColumnSampler_GivesTheChunksGeologyOnLatticeColumns(){
            int2 origin = new(-736, 2208);
            using DensityProbeResult probe = DensityProbe.Run(_graph, _config.WorldGen, origin, DensityChunk.PassP1);
            float2[] points = new float2[64];
            for (int k = 0; k < points.Length; k++) points[k] = origin + 4 * new int2(k % 8, k / 8);
            using BiomeColumns c = BiomeColumnSampler.Sample(_graph, _config.WorldGen.Layout, _config.WorldGen.Seed, points);
            for (int k = 0; k < points.Length; k++){
                int x = 4 * (k % 8), z = 4 * (k / 8), col = x * Size + z;
                Assert.AreEqual(probe.Province[col], c.Province[k], $"province at {points[k]}");
                Assert.AreEqual(probe.LatticeAt(_slots.FaultField, Offset + x / 4, Offset + z / 4), c.FaultField[k], $"fault field at {points[k]}");
                Assert.AreEqual(probe.FaultRegion[col], GeologyLayer.InFaultRegion(c.FaultRegion[k]) ? 1 : 0, $"fault region at {points[k]}");
            }
        }

        [Test]
        public void ProvinceWeights_AreHardAwayFromTheBordersAndHalfOnThem(){
            Assert.AreEqual(new float4(1, 0, 0, 0), GeologyLayer.ProvinceWeights(0.5f, 0.5f));
            Assert.AreEqual(new float4(0, 0, 0, 1), GeologyLayer.ProvinceWeights(-0.5f, -0.5f));
            float4 edge = GeologyLayer.ProvinceWeights(0f, 0.5f);
            Assert.AreEqual(0.5f, edge.x, 1e-6f);
            Assert.AreEqual(0.5f, edge.z, 1e-6f);
            Assert.AreEqual(Province.OldSea, GeologyLayer.ProvinceOf(0.1f, -0.1f));
            Assert.AreEqual(Province.Folded, GeologyLayer.ProvinceOf(-0.1f, 0.1f));
            Assert.IsTrue(GeologyNames.TryParseProvince("volcanic", out Province v) && v == Province.Volcanic);
            Assert.IsFalse(GeologyNames.TryParseProvince("granite", out _));
        }

        private static int2[] ShareGrid(){
            int2[] points = new int2[ShareSide * ShareSide];
            int origin = -ShareSide / 2 * ShareStride;
            for (int j = 0; j < ShareSide; j++)
            for (int i = 0; i < ShareSide; i++)
                points[j * ShareSide + i] = new int2(origin + i * ShareStride, origin + j * ShareStride);
            return points;
        }

        /// <summary>The bilinear value as <see cref="GraphInterpolation.Bilinear" /> computes it (x first, then z).</summary>
        private static float Bilinear(DensityProbeResult probe, int value, int i, int j, float tx, float tz){
            float v00 = probe.LatticeAt(value, i, j), v10 = probe.LatticeAt(value, i + 1, j);
            float v01 = probe.LatticeAt(value, i, j + 1), v11 = probe.LatticeAt(value, i + 1, j + 1);
            return GraphInterpolation.Lerp(GraphInterpolation.Lerp(v00, v10, tx), GraphInterpolation.Lerp(v01, v11, tx), tz);
        }

        private static int MaxIndex(float4 w){
            int best = 0;
            for (int k = 1; k < 4; k++)
                if (w[k] > w[best])
                    best = k;
            return best;
        }
    }
}
