using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Render;
using Engine.Scripts.Render.Post;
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
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The cave biomes (WorldGen v2 §10.19, AD-110…113, AD-119, AD-263): one pure placement function equal on every chunk
    ///     border, its depth limits, the store and its lookup, the form weights of the shipped graph against the placement's
    ///     and the search for a cave of a biome. Seed 1337, shipped settings.
    /// </summary>
    [Category(TestAreas.Caves)]
    public class CaveBiomeTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>A chunk of each biome the cave biome report lists as rich.</summary>
        private static readonly (CaveBiome biome, int2 origin)[] Rich ={
            (CaveBiome.Mossy, new int2(1728, -3456)), (CaveBiome.Karst, new int2(2880, -1152)), (CaveBiome.Ice, new int2(-1728, 1728)),
            (CaveBiome.Volcanic, new int2(-1152, -1152))
        };

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _config;
        private DensityTerrainGraph _terrain;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            _graph = compile.Graph;
            FixtureVoxelIds ids = new();
            _config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath)
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            _config.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _config, _graph);
            Assert.IsTrue(DensityTerrainGraph.TryCreate(_graph, out _terrain, out string error), error);
            Assert.IsTrue(_terrain.CaveBiomes.IsCreated, "the pass finds the four weights and the patch noise");
        }

        [OneTimeTearDown]
        public void TearDown(){
            _config.Dispose();
            _graph?.Dispose();
        }

        private DensityProbeResult Run(int2 origin, int passes = DensityChunk.PassTerrain){
            return DensityProbe.Run(_graph, _config, origin, passes);
        }

        /// <summary>
        ///     Every cell of a chunk and of the ring round it is the cell its owner computes: the four sides and the four
        ///     corners. A voxel's lookup never leaves the ring, so it reads the same biome whichever chunk asks.
        /// </summary>
        [Test]
        public void Cells_AreEqualOnEveryBorder([Values(0, 1, 2, 3)] int rich){
            int differ = BorderDifferences(Rich[rich].origin, out int dressed, out _, out _);
            Assert.AreEqual(0, differ);
            Assert.Greater(dressed, 0, "the chunk has cave biomes at all");
        }

        /// <summary>
        ///     The same at a volcano's edge, where a chunk that lists the volcano borders chunks that list none: the featured
        ///     program reads the weights, the unfeatured one beside it the same values. From the skirt past R and the lower
        ///     flank of <see cref="DensityFixture.VolcanoChunks" /> outwards, the last chunk that still lists a feature.
        /// </summary>
        [Test]
        public void Cells_AreEqualOnEveryBorder_AtAVolcanosEdge([Values("active skirt past R", "dormant lower flank")] string what){
            (int2 start, Feature volcano, string _) = DensityFixture.VolcanoChunks(_graph, _config).First(c => c.What == what);
            float2 outwards = math.normalize((float2)(start * N + N / 2 - volcano.Centre));
            int2 chunk = start;
            for (int k = 1; k < 64; k++){
                int2 next = (int2)math.floor(((float2)(start * N + N / 2) + outwards * (k * N / 2f)) / N);
                using DensityProbeResult p = Run(next * N);
                if (p.FeatureCount == 0) break;
                chunk = next;
            }

            int differ = BorderDifferences(chunk * N, out int dressed, out int featured, out int plain);
            Assert.AreEqual(0, differ, $"{featured} of the 9 chunks list a feature, {plain} none");
            Assert.Greater(featured, 0, "the chunk lies at the volcano");
            Assert.Greater(plain, 0, "a neighbour lies past the volcano's list");
            TestContext.WriteLine($"{what} {chunk}: {featured} chunks with a feature, {plain} without, {dressed} cells in a cave biome");
        }

        /// <summary>
        ///     Cells of the chunk at <paramref name="origin" /> and its ring that differ from what the neighbour owning them
        ///     computes; <paramref name="featured" /> and <paramref name="plain" /> count the nine chunks that list a feature or none.
        /// </summary>
        private int BorderDifferences(int2 origin, out int dressed, out int featured, out int plain){
            using DensityProbeResult own = Run(origin);
            int differ = 0;
            dressed = featured = plain = 0;
            for (int cx = -1; cx <= 1; cx++)
            for (int cz = -1; cz <= 1; cz++){
                using DensityProbeResult other = Run(origin + new int2(cx, cz) * N);
                if (other.FeatureCount > 0) featured++;
                else plain++;
                for (int x = -1; x <= CaveBiomes.CellsXZ; x++)
                for (int z = -1; z <= CaveBiomes.CellsXZ; z++){
                    int2 there = new int2(x, z) - new int2(cx, cz) * CaveBiomes.CellsXZ;
                    if (math.any(there < -1) || math.any(there > CaveBiomes.CellsXZ)) continue;
                    for (int y = 0; y < CaveBiomes.CellsY; y++){
                        byte a = own.CaveBiomeCells[CaveBiomes.PaddedIndex(x, y, z)], b = other.CaveBiomeCells[CaveBiomes.PaddedIndex(there.x, y, there.y)];
                        if (a != b) differ++;
                        if (a != 0) dressed++;
                    }
                }
            }

            return differ;
        }

        [Test]
        public void Lookup_StaysInTheRing_AndIsAPureFunctionOfThePosition(){
            Unity.Mathematics.Random random = new(77u);
            int3 least = int.MaxValue, most = int.MinValue;
            for (int i = 0; i < 20000; i++){
                int3 p = random.NextInt3(new int3(-5000, 0, -5000), new int3(5000, H, 5000));
                int3 j = CaveBiomes.Jitter(p, CaveBiomes.JitterBox(p, _config.Seed));
                least = math.min(least, j);
                most = math.max(most, j);
                Assert.IsTrue(math.all(CaveBiomes.CellOf(p, _config.Seed) == CaveBiomes.CellOf(p, CaveBiomes.JitterBox(p, _config.Seed))));
                int3 cell = CaveBiomes.CellOf(p, _config.Seed), chunk = p >> 5;
                Assert.IsTrue(math.all(cell.xz >= chunk.xz * CaveBiomes.CellsXZ - 1) && math.all(cell.xz <= chunk.xz * CaveBiomes.CellsXZ + CaveBiomes.CellsXZ),
                    $"{p} reads cell {cell} outside its chunk's ring");
            }

            Assert.IsTrue(math.all(least >= -CaveBiomes.JitterReach) && math.all(most <= CaveBiomes.JitterReach), $"{least} … {most}");
            Assert.IsTrue(math.all(most - least >= 6), "the jitter moves on every axis");
        }

        /// <summary>No plane of cell faces stays flat: along every one the lookup moves by about 2 blocks either way.</summary>
        [Test]
        public void Lookup_BendsEveryCellFace(){
            for (int k = 0; k < 16; k++)
            for (int axis = 0; axis < 3; axis++){
                int sum = 0, up = 0, run = 0, longest = 0, last = 0;
                for (int i = 0; i < 400; i++){
                    int3 p = new(4 * i, 4 * (i % 30), 1000 + 4 * (i / 7));
                    p[axis] = 8 * k;
                    int j = CaveBiomes.Jitter(p, CaveBiomes.JitterBox(p, _config.Seed))[axis];
                    sum += math.abs(j);
                    if (j > 0) up++;
                    run = j == last ? run + 1 : 1;
                    longest = math.max(longest, run);
                    last = j;
                }

                Assert.Greater(sum, 400, $"axis {axis}, plane {8 * k}: mean {sum / 400f} blocks");
                Assert.IsTrue(up is > 100 and < 300, $"axis {axis}, plane {8 * k}: {up} of 400 upward");
                Assert.Less(longest, 16, $"axis {axis}, plane {8 * k}: flat for {longest} blocks of 4");
            }
        }

        /// <summary>
        ///     A cell equals the placement function at its centre from the point program's weights and the reference noise; ice
        ///     only below the lowest preliminary_surface around it (<see cref="CaveBiomes.IceSlopeReach" />).
        /// </summary>
        [Test]
        public void Cells_AreThePlacementAtTheirCentre([Values(0, 1, 2, 3)] int rich){
            int2 origin = Rich[rich].origin;
            using DensityProbeResult own = Run(origin);
            string[] outputs = GraphOutputs.CaveBiomes.Append(GraphOutputs.PreliminarySurface).ToArray();
            Assert.AreEqual(0, own.FeatureCount, "no feature here, so the point program reads the chunk's values");
            int seen = 0;
            for (int x = 0; x < CaveBiomes.CellsXZ; x++)
            for (int z = 0; z < CaveBiomes.CellsXZ; z++){
                int2 at = origin + new int2(x, z) * CaveBiomes.Cell + CaveBiomes.Cell / 2;
                float[] v = GraphEvaluator.SamplePoints(_graph, _config.Seed, new[]{ at }, outputs, out _);
                const int reach = CaveBiomes.IceSlopeReach, side = 2 * reach + 1;
                int2[] around = Enumerable.Range(0, side * side).Select(i => at + 4 * (new int2(i % side, i / side) - reach)).ToArray();
                float low = GraphEvaluator.SamplePoints(_graph, _config.Seed, around, new[]{ GraphOutputs.PreliminarySurface }, out _).Min();
                for (int y = 0; y < CaveBiomes.CellsY; y++){
                    float centre = y * CaveBiomes.Cell + CaveBiomes.Cell / 2;
                    float patch = CaveCarver.SystemGate.Of(_terrain.Graph, _terrain.CaveBiomes.PatchEntry, _config.Seed).Noise(new float3(at.x, centre, at.y));
                    CaveBiome expected = CaveBiomes.At(new float4(v[0], v[1], v[2], v[3]), v[4], centre, patch);
                    if (expected == CaveBiome.Ice && centre > low - CaveBiomes.IceMin) expected = CaveBiome.Stone;
                    Assert.AreEqual((byte)expected, own.CaveBiomeCells[CaveBiomes.PaddedIndex(x, y, z)], $"cell {x} {y} {z}");
                    if (expected == Rich[rich].biome) seen++;
                }
            }

            Assert.Greater(seen, 0, $"{Rich[rich].biome} in its chunk");
        }

        /// <summary>AD-113: no cave biome within 0.1 · 128 blocks of the surface, ice from 0.05 on; each inside its interval.</summary>
        [Test]
        public void DepthLimits_Hold(){
            float4 all = 1f;
            for (int i = 0; i < 4; i++){
                float4 one = 0f;
                one[i] = 1f;
                for (float y = 0f; y < 320f; y += .5f){
                    float d = 160f - y;
                    float4 w = CaveBiomes.Weights(one, 160f, y);
                    bool inside = i switch{ 0 => d >= 12.8f && y <= 50f, 1 => d >= 6.4f && d <= 64f, 2 => d >= 25.6f && d <= 115.2f, _ => d >= 12.8f };
                    Assert.AreEqual(inside ? 1f : 0f, w[i], $"weight {i} at y {y}");
                    if (d < 12.8f && i != 1) Assert.AreEqual(CaveBiome.Stone, CaveBiomes.At(one, 160f, y, 1f));
                    if (d < 6.4f) Assert.AreEqual(CaveBiome.Stone, CaveBiomes.At(all, 160f, y, 1f));
                }
            }

            // Volcanic before ice before mossy before karst; a biome of weight 0 never appears.
            Assert.AreEqual(CaveBiome.Volcanic, CaveBiomes.At(all, 100f, 45f, 1f));
            Assert.AreEqual(CaveBiome.Ice, CaveBiomes.At(all, 100f, 62f, 1f));
            Assert.AreEqual(CaveBiome.Mossy, CaveBiomes.At(new float4(1f, 0f, 1f, 1f), 160f, 62f, 1f));
            Assert.AreEqual(CaveBiome.Karst, CaveBiomes.At(new float4(1f, 0f, 0f, 1f), 160f, 62f, 1f));
            Assert.AreEqual(CaveBiome.Stone, CaveBiomes.At(0f, 160f, 60f, 1f));
        }

        /// <summary>
        ///     The form weights in the graph (AD-263): in 0…1, together at most 1, and where no depth or tier fade runs they are
        ///     the placement's weights: the same order, the same intervals.
        /// </summary>
        [Test]
        public void FormWeights_AreThePlacementWeights_AwayFromTheFades(){
            NoiseGraph graph = NoiseGraphJson.Parse(ShippedNoiseGraph.LoadJson());
            string[] forms ={ "form_volcanic", "form_ice", "form_mossy", "form_karst" };
            foreach (string f in forms) graph.Outputs[f] = f;
            GraphCompileResult compile = GraphCompiler.Compile(NoiseGraphJson.Write(graph), "forms.json");
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph g = compile.Graph;
            Unity.Mathematics.Random random = new(5u);
            int[] full = new int[4];
            int compared = 0;
            float3[] points = new float3[6000];
            for (int i = 0; i < points.Length; i++) points[i] = new float3(random.NextInt(-1500, 1500) * 4, random.NextInt(8, 130), random.NextInt(-1500, 1500) * 4);
            int[] nodes = GraphOutputs.CaveBiomes.Concat(forms).Append(GraphOutputs.PreliminarySurface).Select(n => g.Output(n).ReferenceNode).ToArray();
            float[] values = g.EvaluateDirect(points, nodes, _config.Seed);
            for (int i = 0; i < points.Length; i++){
                float3 p = points[i];
                float y = p.y, surface = values[i * 9 + 8];
                float4 column = 0f, form = 0f;
                for (int k = 0; k < 4; k++){
                    column[k] = values[i * 9 + k];
                    form[k] = values[i * 9 + 4 + k];
                    Assert.IsTrue(form[k] >= 0f && form[k] <= 1f, $"{forms[k]} = {form[k]} at {p}");
                }

                Assert.LessOrEqual(math.csum(form), 1f + 1e-5f, $"at {p}");
                float d = surface - y;
                // The fades: ice 4…9 and 60…68, mossy 22…30 and 108…122, the deep tier y 44…56, the top tier D 24…36; karst has none.
                if (d < 36f || d > 60f && d < 68f || d > 108f && d < 122f || y > 44f && y < 56f) continue;
                float4 expected = CaveBiomes.Weights(column, surface, y);
                Assert.IsTrue(math.all(math.abs(expected - form) < 1e-4f), $"at {p}, D {d}: placement {expected}, form {form}");
                compared++;
                for (int k = 0; k < 4; k++)
                    if (form[k] > .99f)
                        full[k]++;
            }

            Assert.Greater(compared, 1000);
            for (int k = 0; k < 4; k++) Assert.Greater(full[k], 0, $"{forms[k]} reaches 1 somewhere");
        }

        /// <summary>The placement's limits are the middles of the graph's fades.</summary>
        [Test]
        public void DepthLimits_AreTheMiddlesOfTheGraphsFades(){
            float Middle(string node, int side){
                Dictionary<string, object> band = (Dictionary<string, object>)((Dictionary<string, object>)NoiseGraphJson.Parse(ShippedNoiseGraph.LoadJson()).Nodes[node].Fields["b"])["b"];
                Dictionary<string, object> fade = (Dictionary<string, object>)band[side == 0 ? "a" : "b"];
                return (float)(System.Convert.ToDouble(fade["from"]) + System.Convert.ToDouble(fade["to"])) / 2f;
            }

            Assert.AreEqual(CaveBiomes.IceMin, Middle("form_ice", 0), 1f);
            Assert.AreEqual(CaveBiomes.IceMax, Middle("form_ice", 1), 1f);
            Assert.AreEqual(CaveBiomes.MossyMin, Middle("form_mossy", 0), 1f);
            Assert.AreEqual(CaveBiomes.MossyMax, Middle("form_mossy", 1), 1f);
            Dictionary<string, object> tier = (Dictionary<string, object>)NoiseGraphJson.Parse(ShippedNoiseGraph.LoadJson()).Nodes["cave_deep_tier"].Fields["a"];
            Assert.AreEqual(CaveBiomes.VolcanicTop, (float)(System.Convert.ToDouble(tier["from"]) + System.Convert.ToDouble(tier["to"])) / 2f, 1e-3f);
        }

        /// <summary>The chunk's store holds the inner cells, the counters count them, and the column biomes stay what they are.</summary>
        [Test]
        public void Store_HoldsTheCells_AndLeavesTheColumnBiomes(){
            int2 origin = Rich[0].origin;
            using DensityProbeResult own = Run(origin, DensityChunk.PassFill);
            NativeArray<byte> cells = new(CaveBiomes.Cells, Allocator.Temp);
            int dressed = 0;
            for (int x = 0; x < CaveBiomes.CellsXZ; x++)
            for (int z = 0; z < CaveBiomes.CellsXZ; z++)
            for (int y = 0; y < CaveBiomes.CellsY; y++){
                byte b = own.CaveBiomeCells[CaveBiomes.PaddedIndex(x, y, z)];
                cells[CaveBiomes.Index(x, y, z)] = b;
                if (b != 0) dressed++;
            }

            Assert.AreEqual(dressed, own.Counters.Caves.BiomeCells);
            Assert.Greater(own.Counters.Caves.BiomePatches, 0);
            ChunkVoxelData data = default;
            Assert.AreEqual(CaveBiome.Stone, data.GetCaveBiome(3, 40, 3), "no store reads stone");
            data.SetCaveBiomes(new NativeArray<byte>(CaveBiomes.Cells, Allocator.Temp));
            Assert.IsFalse(data.HasCaveBiomes, "a chunk of stone keeps no store");
            data.SetCaveBiomes(cells);
            try{
                Assert.IsTrue(data.HasCaveBiomes);
                for (int x = 0; x < N; x += 5)
                for (int z = 0; z < N; z += 5)
                for (int y = 0; y < H; y += 3)
                    Assert.AreEqual(y / 8 < CaveBiomes.CellsY ? (CaveBiome)cells[CaveBiomes.Index(x / 8, y / 8, z / 8)] : CaveBiome.Stone, data.GetCaveBiome(x, y, z));
            }
            finally{
                data.CaveBiomeCells.Dispose();
            }

            WorldGenConfig off = _config;
            off.Caves.Enabled = false;
            using DensityProbeResult without = DensityProbe.Run(_graph, off, origin, DensityChunk.PassFill);
            CollectionAssert.AreEqual(without.Biomes.ToArray(), own.Biomes.ToArray(), "column biomes");
            Assert.IsTrue(without.CaveBiomeCells.All(b => b == 0), "no caves, no cave biomes");
        }

        /// <summary>AD-119: the place lies on the floor of a cave, with a cell of the biome where it says; nearest first.</summary>
        [Test]
        public void Locate_FindsACaveOfEachBiome([Values(CaveBiome.Mossy, CaveBiome.Karst, CaveBiome.Ice, CaveBiome.Volcanic)] CaveBiome biome){
            List<LocatedColumn> places = new();
            int2 from = Rich.First(r => r.biome == biome).origin + 60;
            Assert.IsTrue(CaveLocator.FindBiome(_graph, _config, from, biome, 1, places));
            LocatedColumn place = places[0];
            int2 origin = (place.At >> 5) << 5, l = place.At - origin;
            using DensityProbeResult r = Run(origin);
            int column = (l.x * N + l.y) * H;
            Assert.AreEqual(1, r.Solid[column + place.Top], "rock underfoot");
            Assert.AreEqual(2, r.Solid[column + place.Top + 1], "open at the feet");
            Assert.AreEqual(2, r.Solid[column + place.Top + 2], "open at the head");
            bool near = false;
            for (int y = place.Top; y < math.min(place.Top + 40, CaveBiomes.CellsY * 8); y++) near |= r.CaveBiomeOf(new int3(place.At.x >> 3, y >> 3, place.At.y >> 3)) == biome;
            Assert.IsTrue(near, $"{biome} above {place.At}");
            Assert.Less(math.distance(place.At, from), 200f, "the rich chunk is near");
        }

        /// <summary>AD-117: stone leaves the water alone, a biome's middle has its colour, and the blend runs between.</summary>
        [Test]
        public void CaveWater_BlendsTheCells(){
            Assert.AreEqual(0f, CaveWaterTint.Blend(new float3(10f, 20f, 30f), _ => CaveBiome.Stone).a);
            Color under = CaveWaterTint.Blend(new float3(10f, 20f, 30f), _ => CaveBiome.Mossy);
            Assert.AreEqual(under, VoxelPostProcessHandler.UnderSky(under, VoxelPostProcessHandler.SkyExposure(0)), "a dark cave keeps the cave colour");
            Assert.AreEqual(0f, VoxelPostProcessHandler.UnderSky(under, VoxelPostProcessHandler.SkyExposure(15)).a, "open water keeps the surface's colour");
            Assert.AreEqual(under.a / 2f, VoxelPostProcessHandler.UnderSky(under, VoxelPostProcessHandler.SkyExposure(5)).a, 1e-6f, "between: linear");
            Color full = CaveWaterTint.Colors[(int)CaveBiome.Ice].linear;
            Color ice = CaveWaterTint.Blend(new float3(10f, 20f, 30f), _ => CaveBiome.Ice);
            Assert.AreEqual(full.a, ice.a, 1e-5f);
            Assert.AreEqual(full.g * full.a, ice.g, 1e-5f);
            // Ice from x 8 on: half its weight on the border, all of it half a cell inside.
            CaveBiome Half(int3 b) => b.x >= 8 ? CaveBiome.Ice : CaveBiome.Stone;
            Assert.AreEqual(full.a / 2f, CaveWaterTint.Blend(new float3(8f, 20f, 30f), Half).a, 1e-5f);
            Assert.AreEqual(full.a, CaveWaterTint.Blend(new float3(12f, 20f, 30f), Half).a, 1e-5f);
            Assert.AreEqual(0f, CaveWaterTint.Blend(new float3(4f, 20f, 30f), Half).a, 1e-5f);
        }
    }
}
