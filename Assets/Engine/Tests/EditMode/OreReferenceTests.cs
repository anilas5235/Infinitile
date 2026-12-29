using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The deep slate, the large veins and the ore rules (§10.6) against a plain version of each: one roll, one noise point and one
    ///     sphere at a time, every rule, cell and voxel asked. Both run in one compiled job, whose sine is not the managed one's.
    /// </summary>
    [Category(TestAreas.Geology)]
    public class OreReferenceTests{
        private const int N = DensityLayout.ChunkSize, Height = DensityLayout.Height, Voxels = N * N * Height;
        private const int DeepSlate = 0, Veins = 1, Ores = 2;

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _config;
        private DensityProbeResult[] _chunks;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            _graph = compile.Graph;
            FixtureVoxelIds ids = new();
            _config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath)
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent, ids.VariantOf, ids.InLiquidOf, ids.LayersOf);
            _config.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _config, _graph);

            // The rock before the passes under test: strata, caves and all, no deep slate, vein or ore.
            WorldGenConfig bare = _config;
            bare.Caves.Ores = new NativeArray<OreRuleDef>(0, Allocator.Persistent);
            bare.Caves.LargeVeins = false;
            bare.Caves.DeepSlateVoxel = 0;
            _chunks = DensityFixture.Classes.Select(c => DensityFixture.Chunks(c)[0] * N).Append(new int2(-4096, 7008)).Append(new int2(20000, -31968))
                .Select(origin => DensityProbe.Run(_graph, bare, origin)).ToArray();
            bare.Caves.Ores.Dispose();
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (DensityProbeResult p in _chunks ?? Array.Empty<DensityProbeResult>()) p.Dispose();
            _config.Dispose();
            _graph?.Dispose();
        }

        [Test]
        public void DeepSlate_EqualsTheReference(){
            Assert.IsTrue(BurstCompiler.IsEnabled, "Burst compilation is disabled in the Editor (Jobs > Burst)");
            long placed = 0;
            foreach (int2 layer in new[]{ new int2(_config.Caves.DeepSlateFull, _config.Caves.DeepSlateTop), new int2(-5, 50), new int2(0, 3), new int2(61, 62), new int2(90, 90), new int2(400, 600) }){
                WorldGenConfig w = _config;
                w.Caves.DeepSlateFull = layer.x;
                w.Caves.DeepSlateTop = layer.y;
                foreach (DensityProbeResult p in _chunks)
                foreach (int top in new[]{ Height - 1, 70, 41, 0 })
                    placed += Compare(DeepSlate, w, p, top, false, $"full {layer.x}, top {layer.y}, up to {top}");
            }

            Assert.Greater(placed, 100000);
        }

        /// <summary>The shipped veins with and without the column maps, and wider, thinner and faster ones.</summary>
        [Test]
        public void LargeVeins_EqualTheReference(){
            long placed = 0;
            for (int variant = 0; variant < 5; variant++){
                WorldGenConfig w = _config;
                ref CaveConfig c = ref w.Caves;
                if (variant == 1) c.VeinRidgeWidth = .3f;
                if (variant == 2) c.VeinToggleThreshold = .05f;
                if (variant == 3){
                    // Many ribbons in every chunk, and the ridge cells close often.
                    c.VeinToggleThreshold = .05f;
                    c.VeinRidgeWidth = .02f;
                    c.VeinRidgeFrequency *= .5f;
                    c.VeinSolidness = 1f;
                }

                if (variant == 4){
                    c.VeinEdgeFade = 0;
                    c.VeinThirdPositive = !c.VeinThirdPositive;
                    c.VeinToggleThreshold = .1f;
                }

                long here = 0;
                foreach (DensityProbeResult p in _chunks)
                foreach (bool maps in new[]{ true, false })
                    here += Compare(Veins, w, p, maps ? p.AirFrom - 1 : 77, maps, $"variant {variant}, maps {maps}");
                Assert.Greater(here, 100, $"variant {variant} places something");
                placed += here;
            }

            Assert.Greater(placed, 10000);
        }

        [Test]
        public void ShippedOres_EqualTheReference(){
            long placed = 0;
            foreach (DensityProbeResult p in _chunks)
            foreach (bool maps in new[]{ true, false })
                placed += Compare(Ores, _config, p, p.AirFrom - 1, maps, $"maps {maps}");
            Assert.Greater(placed, 10000);
        }

        /// <summary>
        ///     Random rules of every kind: hosts that only an earlier rule leaves, as its ore, its deep ore or a limestone version, that lie in
        ///     few layers or nowhere; biomes the chunk has not; veins larger than a mask; blobs and clusters with as many samples.
        /// </summary>
        [Test]
        public void RandomOres_EqualTheReference(){
            long placed = 0;
            for (uint seed = 1; seed <= 6; seed++){
                WorldGenConfig w = _config;
                w.Caves.Ores = RandomRules(new Random(seed * 7919u));
                long here = 0;
                try{
                    foreach (DensityProbeResult p in _chunks)
                        here += Compare(Ores, w, p, p.AirFrom - 1, seed % 3 != 0, $"rules {seed}");
                    Assert.Greater(here, 100, $"rules {seed} place something");
                    placed += here;
                }
                finally{
                    w.Caves.Ores.Dispose();
                }
            }

            Assert.Greater(placed, 10000);
        }

        /// <summary>One voxel among voxels that differ from it in a bit or a byte: found when it lies in the range, at its ends too.</summary>
        [Test]
        public unsafe void HasVoxel_FindsOneVoxelInTheRange(){
            using NativeArray<ushort> array = new(Voxels, Allocator.TempJob);
            ushort* vox = (ushort*)array.GetUnsafePtr();
            Random random = new(11);
            foreach (ushort voxel in new ushort[]{ 1, 255, 256, 0x7FFF, 0x8000, 60000, 0xFFFF }){
                for (int i = 0; i < Voxels; i++) vox[i] = (ushort)(voxel ^ (1 << random.NextInt(16)));
                for (int n = 0; n < 60; n++){
                    int from = random.NextInt(1, 200), to = from + random.NextInt(0, 12), y = random.NextInt(from - 1, to + 2), i = random.NextInt(N * N) * Height + y;
                    ushort before = vox[i];
                    vox[i] = voxel;
                    Assert.AreEqual(y >= from && y <= to, ChunkPasses.HasVoxel(vox, voxel, from, to), $"voxel {voxel} at {y} in {from} … {to}");
                    vox[i] = before;
                }
            }

            Assert.IsFalse(ChunkPasses.HasVoxel(vox, 7, 10, 9), "an empty range");
        }

        /// <summary>The sine table holds the bits of one sine at a time, for every count of samples in both shapes.</summary>
        [Test]
        public void Sines_HoldTheBitsOfOneSine(){
            using NativeArray<int> result = new(2, Allocator.TempJob);
            new SineJob{ Result = result }.Run();
            Assert.AreEqual(0, result[0], "samples whose sine has other bits");
            Assert.AreEqual(2 * 200 * 201 / 2, result[1], "samples compared");
        }

        [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Strict)]
        private unsafe struct SineJob : IJob{
            public NativeArray<int> Result;

            public void Execute(){
                float* sines = stackalloc float[200];
                for (int shape = 0; shape < 2; shape++)
                for (int samples = 1; samples <= 200; samples++){
                    ChunkPasses.FillSines(sines, samples, shape == 1);
                    for (int s = 0; s < samples; s++){
                        if (math.asuint(sines[s]) != OneSine(shape == 1 ? (float)s / samples : (s + .5f) / samples)) Result[0]++;
                        Result[1]++;
                    }
                }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static uint OneSine(float t){
                return math.asuint(math.sin(math.PI * t));
            }
        }

        private NativeArray<OreRuleDef> RandomRules(Random random){
            const ushort made = 50000;
            CaveConfig c = _config.Caves;
            ushort[] rocks = Enumerable.Range(1, c.HostClass.Length - 1).Where(v => c.HostClass[v] != 0).Select(v => (ushort)v).ToArray();
            ushort[] limed = Enumerable.Range(1, c.LimeOre.Length - 1).Where(v => c.LimeOre[v] != 0).Select(v => (ushort)v).ToArray();
            List<OreRuleDef> rules = new();
            for (int r = 0; r < 24; r++){
                OreShape shape = (OreShape)random.NextInt(3);
                int size = random.NextInt(5) == 0 ? random.NextInt(80, 200) : random.NextInt(1, 40), y = random.NextInt(-20, 200);
                // As many samples as the rule before, in the other shape.
                if (r % 4 == 1 && rules[r - 1].Shape == OreShape.Cluster && rules[r - 1].VeinSize.x * 4 < 200){
                    shape = OreShape.Blob;
                    size = rules[r - 1].VeinSize.x * 4;
                }

                OreRuleDef rule = new(){
                    Salt = r * 7 % 24, Shape = shape, VeinSize = new int2(size, random.NextBool() ? size : size + random.NextInt(1, 9)), MinY = y, MaxY = y + random.NextInt(0, 120),
                    VeinsPerCell = shape == OreShape.Walk ? random.NextFloat(0f, 3f) : random.NextFloat(0f, 12f / (size + 4)),
                    Hosts = (OreHosts)random.NextInt(3), Distribution = (OreDistribution)random.NextInt(2),
                    BiomeMask = random.NextInt(3) switch{ 0 => 1u << random.NextInt(32), 1 => random.NextUInt() & random.NextUInt(), _ => uint.MaxValue },
                    AirExposureDiscard = random.NextInt(3) * .5f
                };
                rule.Ore = random.NextInt(4) switch{ 0 => limed[random.NextInt(limed.Length)], 1 => rocks[random.NextInt(rocks.Length)], _ => (ushort)(made + r) };
                if (random.NextBool()) rule.DeepOre = random.NextBool() ? limed[random.NextInt(limed.Length)] : (ushort)(made + 100 + r);
                if (random.NextInt(3) == 0){
                    rule.PreferDrop = random.NextFloat();
                    rule.PreferHosts = new VoxelIds4{ X = rocks[random.NextInt(rocks.Length)] };
                }

                if (random.NextInt(3) == 0){
                    rule.RegionStrength = random.NextFloat(.1f, 1f);
                    rule.RegionInvWavelength = 1f / 300f;
                    rule.RegionInvSpread = 1.5f;
                    rule.RegionSalt = random.NextUInt();
                }

                if (rule.Hosts == OreHosts.Host){
                    OreRuleDef before = rules.Count > 0 ? rules[random.NextInt(rules.Count)] : default;
                    rule.Host = random.NextInt(6) switch{
                        0 => rocks[random.NextInt(rocks.Length)], 1 => 60000, 2 => before.DeepOre != 0 ? before.DeepOre : before.Ore,
                        3 when before.Ore < c.LimeOre.Length && c.LimeOre[before.Ore] != 0 => c.LimeOre[before.Ore], 4 => c.DeepSlateHost, _ => before.Ore
                    };
                    if (rule.Host == 0) rule.Host = c.DeepSlateHost;
                }

                rules.Add(rule);
            }

            return new NativeArray<OreRuleDef>(rules.ToArray(), Allocator.Persistent);
        }

        /// <summary>Runs both versions of <paramref name="part" /> on the chunk's voxels; the number of voxels they replace.</summary>
        private long Compare(int part, in WorldGenConfig w, DensityProbeResult p, int topY, bool maps, string what){
            using NativeArray<ushort> plain = new(p.Voxels, Allocator.TempJob), actual = new(p.Voxels, Allocator.TempJob);
            using NativeArray<int> result = new(2, Allocator.TempJob);
            new CompareJob{
                Config = w, Origin = new int3(p.Origin.x, 0, p.Origin.y), TopY = topY, Part = part, Maps = (byte)(maps ? 1 : 0), Start = p.Voxels, Plain = plain, Actual = actual,
                Hard = p.PaddedHard, BlendBiomes = p.BlendBiomes, BlendWeights = p.BlendWeights, Provinces = p.ProvinceWeights, Faults = p.FaultDistance, Result = result
            }.Run();
            int i = result[0];
            if (i >= 0)
                Assert.Fail($"{what}, chunk {p.Origin} column ({i / Height / N}, {i / Height % N}) y {i % Height}: {actual[i]} for {plain[i]}, over {p.Voxels[i]}");
            return result[1];
        }

        [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Strict)]
        private unsafe struct CompareJob : IJob{
            [ReadOnly] public WorldGenConfig Config;
            public int3 Origin;
            public int TopY, Part;
            public byte Maps;
            [ReadOnly] public NativeArray<ushort> Start;
            public NativeArray<ushort> Plain, Actual;
            [ReadOnly] public NativeArray<byte> Hard;
            [ReadOnly] public NativeArray<int4> BlendBiomes;
            [ReadOnly] public NativeArray<float4> BlendWeights, Provinces;
            [ReadOnly] public NativeArray<float> Faults;

            /// <summary>The first voxel the two differ in (−1: none), and the voxels replaced.</summary>
            public NativeArray<int> Result;

            public void Execute(){
                byte* hard = Maps != 0 ? (byte*)Hard.GetUnsafeReadOnlyPtr() : null;
                int4* biomes = Maps != 0 ? (int4*)BlendBiomes.GetUnsafeReadOnlyPtr() : null;
                float4* weights = Maps != 0 ? (float4*)BlendWeights.GetUnsafeReadOnlyPtr() : null, provinces = Maps != 0 ? (float4*)Provinces.GetUnsafeReadOnlyPtr() : null;
                float* faults = Maps != 0 ? (float*)Faults.GetUnsafeReadOnlyPtr() : null;
                ushort* plain = (ushort*)Plain.GetUnsafePtr();
                switch (Part){
                    case DeepSlate:
                        PlainDeepSlate(plain, Origin, Config, TopY);
                        ChunkPasses.PlaceDeepSlate(Actual, Origin, Config, TopY);
                        break;
                    case Veins:
                        PlainVeins(plain, Origin, Config, TopY, biomes, weights, provinces, faults);
                        ChunkPasses.PlaceLargeVeins(Actual, Origin, Config, TopY, biomes, weights, provinces, faults);
                        break;
                    default:
                        PlainOres(plain, Origin, Config, TopY, hard);
                        ChunkPasses.PlaceOres(Actual, Origin, Config, TopY, hard);
                        break;
                }

                Result[0] = -1;
                Result[1] = 0;
                for (int i = Voxels - 1; i >= 0; i--){
                    if (Plain[i] != Actual[i]) Result[0] = i;
                    if (Plain[i] != Start[i]) Result[1]++;
                }
            }
        }

        private static int Index(int3 local){
            return (local.x * N + local.z) * Height + local.y;
        }

        private static unsafe void PlainDeepSlate(ushort* vox, int3 origin, in WorldGenConfig cfg, int topY){
            ref readonly CaveConfig c = ref cfg.Caves;
            float span = c.DeepSlateTop - c.DeepSlateFull;
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int2 column = origin.xz + new int2(x, z);
                float border = c.DeepSlateFull + span * .55f + span * .45f * BorderWave(column, 34f, cfg.Seed, HashSalts.DeepSlate + 1u) +
                               span * .1625f * BorderWave(column, 14f, cfg.Seed, HashSalts.DeepSlate + 2u);
                for (int y = 0; y <= math.min(c.DeepSlateTop - 1, topY); y++){
                    int i = Index(new int3(x, y, z));
                    if (vox[i] == c.DeepSlateHost && (y <= c.DeepSlateFull || y + .5f < border)) vox[i] = c.DeepSlateVoxel;
                }
            }
        }

        /// <summary>A wave of the deep slate's border: the noise at the four corners of the column's 4 × 4 world cell, straight between them.</summary>
        private static float BorderWave(int2 column, float length, uint seed, uint salt){
            int2 cell = column >> 2;
            float2 f = (float2)(column - cell * 4) / 4f;
            float4 v = default;
            for (int k = 0; k < 4; k++) v[k] = SeededSimplex.Noise((float2)((cell + new int2(k & 1, k >> 1)) * 4) / length, seed, salt);
            return math.lerp(math.lerp(v.x, v.y, f.x), math.lerp(v.z, v.w, f.x), f.y);
        }

        /// <summary>Every noise at every corner of the 4 × 8 × 4 lattice, every voxel interpolated.</summary>
        private static unsafe void PlainVeins(ushort* vox, int3 origin, in WorldGenConfig cfg, int topY, int4* biomes, float4* weights, float4* provinces, float* faults){
            ref readonly CaveConfig c = ref cfg.Caves;
            const int nxz = N / 4 + 1, ny = Height / 8 + 1;
            float* presence = stackalloc float[N * N];
            bool thirdHere = c.VeinThird.Active && ChunkPasses.Presence(c.VeinThird, presence, biomes, weights, provinces, faults);
            NativeArray<float3> corners = new(nxz * nxz * ny, Allocator.Temp);
            for (int i = 0; i < nxz; i++)
            for (int j = 0; j < nxz; j++)
            for (int k = 0; k < ny; k++){
                float3 p = new(origin.x + i * 4, k * 8, origin.z + j * 4);
                corners[(i * nxz + j) * ny + k] = new float3(SeededSimplex.Noise(p * c.VeinToggleFrequency, cfg.Seed, HashSalts.VeinToggle),
                    SeededSimplex.Noise(p * c.VeinRidgeFrequency, cfg.Seed, HashSalts.VeinRidgeA), SeededSimplex.Noise(p * c.VeinRidgeFrequency, cfg.Seed, HashSalts.VeinRidgeB));
            }

            byte* limeRock = (byte*)c.LimeRock.GetUnsafeReadOnlyPtr();
            ushort* limeOre = (ushort*)c.LimeOre.GetUnsafeReadOnlyPtr();
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++)
            for (int y = CaveColumns.Floor + 1; y <= math.min(topY, Height - 1); y++){
                int at = Index(new int3(x, y, z)), c0 = (x / 4 * nxz + z / 4) * ny + y / 8;
                ushort v = vox[at];
                byte kind = v < c.HostClass.Length ? c.HostClass[v] : (byte)0;
                if (kind == 0 && (v >= c.LimeRock.Length || limeRock[v] != CaveConfig.LimeLens)) continue;
                float fx = x % 4 / 4f, fz = z % 4 / 4f, fy = y % 8 / 8f;
                float3 low = math.lerp(math.lerp(corners[c0], corners[c0 + nxz * ny], fx), math.lerp(corners[c0 + ny], corners[c0 + nxz * ny + ny], fx), fz);
                float3 high = math.lerp(math.lerp(corners[c0 + 1], corners[c0 + nxz * ny + 1], fx), math.lerp(corners[c0 + ny + 1], corners[c0 + nxz * ny + ny + 1], fx), fz);
                float3 n = math.lerp(low, high, fy);
                bool positive = n.x > 0f;
                LargeVeinDef type = positive ? c.VeinPositive : c.VeinNegative;
                float side = math.abs(n.x);
                if (thirdHere && positive == c.VeinThirdPositive && y >= c.VeinThird.MinY && y <= c.VeinThird.MaxY){
                    type = c.VeinThird;
                    side -= 1f - presence[x * N + z];
                }

                if (!type.Active || y < type.MinY || y > type.MaxY) continue;
                float fade = math.saturate(math.min(type.MaxY - y, y - type.MinY) / (float)c.VeinEdgeFade) * .2f - .2f;
                if (side + fade < c.VeinToggleThreshold || math.max(math.abs(n.y), math.abs(n.z)) >= c.VeinRidgeWidth) continue;
                int3 p = origin + new int3(x, y, z);
                if (Hash.Hash01(p.x, y, p.z, cfg.Seed, HashSalts.OreRibbon) >= c.VeinSolidness) continue;
                float richness = math.lerp(type.Richness.x, type.Richness.y, math.saturate((side - c.VeinToggleThreshold) / .2f));
                bool ore = Hash.Hash01(p.x, y, p.z, cfg.Seed ^ 0x9E3779B9u, HashSalts.OreRibbon) < richness
                           && SeededSimplex.Noise((float3)p * c.VeinGapFrequency, cfg.Seed, HashSalts.VeinGap) > c.VeinGapThreshold;
                ushort put = !ore ? kind != 0 ? type.Filler : (ushort)0
                    : type.Raw != 0 && Hash.Hash01(p.x, y, p.z, cfg.Seed ^ 0x85EBCA6Bu, HashSalts.OreRibbon) < c.VeinRawChance ? type.Raw
                    : OreVeins.InLime(type.DeepOre != 0 && OreVeins.Deep(kind, y, c) ? type.DeepOre : type.Ore, v, limeRock, c.LimeRock.Length, limeOre, c.LimeOre.Length);
                if (put != 0) vox[at] = put;
            }

            corners.Dispose();
        }

        private static uint Roll(uint hash, int roll){
            return Hash.Hash32(roll, 0, hash, HashSalts.OreVein);
        }

        private static float Roll01(uint hash, int roll){
            return (Roll(hash, roll) & 0xFFFFFF) / 16777216f;
        }

        /// <summary>Every rule, every cell its veins may come from, every voxel of every step or sphere by itself.</summary>
        private static unsafe void PlainOres(ushort* vox, int3 origin, in WorldGenConfig cfg, int topY, byte* hard){
            ref readonly CaveConfig c = ref cfg.Caves;
            const int cellSize = OreVeins.CellSize;
            int bottom = CaveColumns.Floor + 1;
            for (int r = 0; r < c.Ores.Length; r++){
                OreRuleDef def = c.Ores[r];
                bool walk = def.Shape == OreShape.Walk, cluster = def.Shape == OreShape.Cluster;
                int reach = walk ? def.VeinSize.y - 1 : OreVeins.BlobReach(def.VeinSize.y);
                int3 lo = new(origin.x, walk ? math.max(def.MinY, bottom) : bottom, origin.z), hi = new(origin.x + N - 1, walk ? math.min(def.MaxY, topY) : topY, origin.z + N - 1);
                if (lo.y > hi.y) continue;
                int3 first = OreVeins.Cell(lo - reach), last = OreVeins.Cell(hi + reach);
                float whole = math.floor(def.VeinsPerCell);
                for (int cx = first.x; cx <= last.x; cx++)
                for (int cy = first.y; cy <= last.y; cy++)
                for (int cz = first.z; cz <= last.z; cz++){
                    int3 cell = new(cx, cy, cz);
                    uint cellHash = Hash.Hash32(cx, cy, cz, cfg.Seed, HashSalts.OreCell);
                    int count = (int)whole + (Hash.Hash01(def.Salt, 0, cellHash, HashSalts.OreCount) < def.VeinsPerCell - whole ? 1 : 0);
                    for (int k = 0; k < count; k++){
                        uint hash = Hash.Hash32(def.Salt, k, cellHash, HashSalts.OreVein);
                        OreVein vein = new(){
                            Seed = cell * cellSize + new int3((int)(Roll(hash, 0) % cellSize), (int)(Roll(hash, 1) % cellSize), (int)(Roll(hash, 2) % cellSize)),
                            Size = def.VeinSize.x + (int)(Roll(hash, 3) % (uint)(def.VeinSize.y - def.VeinSize.x + 1)), Hash = hash
                        };
                        if (!walk && (vein.Seed.y < def.MinY || vein.Seed.y > def.MaxY)) continue;
                        float share = OreVeins.RegionShare(cell.xz, def, cfg.Seed) * (def.Distribution == OreDistribution.Triangle ? OreVeins.TriangleShare(vein.Seed.y, def) : 1f);
                        if (share < 1f && !(Roll01(hash, 13) < share)) continue;
                        if (def.FiltersBiomes && hard != null){
                            int2 at = math.clamp(vein.Seed.xz - origin.xz + DensityLayout.BiomePadding, 0, DensityLayout.BiomeSpan - 1);
                            int biome = hard[at.y * DensityLayout.BiomeSpan + at.x];
                            if (biome >= 32 || (def.BiomeMask & (1u << biome)) == 0) continue;
                        }

                        if (walk){
                            int3 v = vein.Seed;
                            for (int s = 0; s < vein.Size; s++){
                                if (s > 0) v = OreVeins.Next(vein, s, v);
                                if (math.all(v >= lo) && math.all(v <= hi)) Put(vox, v, origin, def, cfg, false);
                            }

                            continue;
                        }

                        OreVeins.BlobSegment(vein, out float3 a, out float3 b);
                        int samples = cluster ? vein.Size : math.max(1, vein.Size / 4);
                        for (int s = 0; s < samples; s++){
                            float t = cluster ? (float)s / samples : (s + .5f) / samples;
                            float3 centre = math.lerp(a, b, t) - (cluster ? .5f : 0f);
                            float spread = Roll01(Hash.Hash32(s, 1, hash, HashSalts.OreStep), 0) * vein.Size / 16f, radius = ((math.sin(math.PI * t) + 1f) * spread + 1f) * .5f;
                            int3 from = math.max(lo, (int3)math.ceil(centre - radius)), to = math.min(hi, (int3)math.floor(centre + radius));
                            for (int x = from.x; x <= to.x; x++)
                            for (int z = from.z; z <= to.z; z++)
                            for (int y = from.y; y <= to.y; y++){
                                float dxz = (x - centre.x) * (x - centre.x) + (z - centre.z) * (z - centre.z), dy = y - centre.y;
                                if (dxz <= radius * radius && dxz + dy * dy <= radius * radius) Put(vox, new int3(x, y, z), origin, def, cfg, true);
                            }
                        }
                    }
                }
            }
        }

        /// <summary>The voxel at world <paramref name="p" /> becomes the rule's ore where it is a host; <paramref name="lime" />: with the limestone versions and the lenses.</summary>
        private static unsafe void Put(ushort* vox, int3 p, int3 origin, in OreRuleDef def, in WorldGenConfig cfg, bool lime){
            ref readonly CaveConfig c = ref cfg.Caves;
            int3 l = p - origin;
            ushort v = vox[Index(l)], ore = OreVeins.OreAt(v, p.y, def, c);
            ushort* limeOre = (ushort*)c.LimeOre.GetUnsafeReadOnlyPtr();
            byte pale = v < c.LimeRock.Length ? c.LimeRock[v] : (byte)0;
            if (lime && ore != 0) ore = OreVeins.InLime(ore, v, (byte*)c.LimeRock.GetUnsafeReadOnlyPtr(), c.LimeRock.Length, limeOre, c.LimeOre.Length);
            else if (lime && pale == CaveConfig.LimeLens && !(v == c.GeodeMiddle && ChunkPasses.MayBeGeode(c, p, cfg.Seed))) ore = OreVeins.InLens(def, limeOre, c.LimeOre.Length);
            if (ore == 0 || !def.KeepsOn(v, p, cfg.Seed)) return;
            if (def.AirExposureDiscard > 0f){
                bool air = false;
                for (int side = 0; side < 6; side++){
                    int3 q = l;
                    q[side >> 1] += (side & 1) * 2 - 1;
                    air |= math.all(q >= 0) && q.x < N && q.y < Height && q.z < N && vox[Index(q)] == 0;
                }

                if (air && (def.AirExposureDiscard >= 1f || Hash.Hash01(p.x, p.y, p.z, cfg.Seed + (uint)def.Salt * 0x9E3779B9u, HashSalts.OreDiscard) < def.AirExposureDiscard)) return;
            }

            vox[Index(l)] = ore;
        }
    }
}
