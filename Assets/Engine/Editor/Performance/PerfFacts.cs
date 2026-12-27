using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Engine.Editor.Performance{
    /// <summary>
    ///     What one generated chunk holds, as counts by name. A row of the performance suite asks for some of them, so a
    ///     chunk that lost its content never stands for it.
    ///     <list type="bullet">
    ///         <item><c>MossBlock</c>: voxels of an asset, its variants included</item>
    ///         <item><c>Caves.TubeVoxels</c>, <c>Springs.Parts</c>, <c>Flora.RootedTrunks</c>, <c>Surface.IceVoxels</c>: the generator's own work counters</item>
    ///         <item><c>set:Oak</c>: plants of a template set whose trunk stands in the chunk</item>
    ///         <item><c>biome:Taiga</c>, <c>province:shield</c>: columns</item>
    ///         <item><c>feature:volcano</c>: features of a row whose shape reaches the chunk; <c>volcano:active_volcano</c>, <c>volcano:cone</c>, <c>island:guyot</c>,
    ///         <c>highlight:ravine</c>, <c>highlight:lava</c>, <c>spring:geyser</c>: the same by their kind</item>
    ///         <item><c>lava.open</c>: columns whose ground is lava; <c>coral.high</c>: living corals near the surface; <c>river.points</c>: lattice points in a river;
    ///         <c>river.frozen</c>: columns of frozen river; <c>fault.columns</c>: columns beside a fault with a step</item>
    ///     </list>
    /// </summary>
    public sealed class PerfFacts{
        /// <summary>How far below the sea level a coral counts as near the surface.</summary>
        private const int HighCoral = 10;

        /// <summary>The step of a fault, and the distance from its trace, that count.</summary>
        private const float FaultStep = 4f, FaultReach = 32f;

        private static readonly (string Prefix, FieldInfo Group, FieldInfo Field)[] Counters =
            new[]{ nameof(DensityWorkCounters.Caves), nameof(DensityWorkCounters.Springs), nameof(DensityWorkCounters.Flora), nameof(DensityWorkCounters.Surface) }
                .Select(g => typeof(DensityWorkCounters).GetField(g))
                .SelectMany(g => g.FieldType.GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f.FieldType == typeof(long)).Select(f => (g.Name, g, f))).ToArray();

        private readonly Dictionary<string, long> _counts = new();

        public int2 Chunk{ get; private set; }

        /// <summary>The highest terrain voxel in the middle of the chunk, −1 for none.</summary>
        public int Top{ get; private set; }

        /// <summary>Every count that is not 0.</summary>
        public IReadOnlyDictionary<string, long> Counts => _counts;

        /// <summary>The names of the work counters of the caves, as they appear here.</summary>
        public static IEnumerable<string> CaveCounters => Counters.Where(c => c.Prefix == nameof(DensityWorkCounters.Caves)).Select(c => c.Prefix + "." + c.Field.Name);

        public static bool IsCounter(string fact){
            return Counters.Any(c => c.Prefix + "." + c.Field.Name == fact);
        }

        /// <summary>A count, 0 when the chunk has none.</summary>
        public long this[string fact] => _counts.TryGetValue(fact, out long n) ? n : 0;

        private void Add(string fact, long count){
            if (count != 0) _counts[fact] = this[fact] + count;
        }

        /// <summary>The facts of <paramref name="chunks" />, generated side by side on the workers with the game's own passes.</summary>
        public static PerfFacts[] Of(PerfWorld world, IReadOnlyList<int2> chunks){
            if (!GraphEvaluator.HasGeneratedCode(world.Graph)) throw new InvalidOperationException("The generated graph code is out of date.");
            int n = chunks.Count, voxels = world.VoxelNames.Length;
            DensityProbeResult[] probes = new DensityProbeResult[n];
            NativeArray<DensityWorkCounters>[] counters = new NativeArray<DensityWorkCounters>[n];
            NativeArray<int>[] ids = new NativeArray<int>[n], columns = new NativeArray<int>[n];
            using NativeArray<byte> coral = new(world.VoxelNames.Select(v => (byte)(v.StartsWith("Coral", StringComparison.Ordinal) && !v.Contains("Dead") ? 1 : 0)).ToArray(), Allocator.TempJob);
            JobHandle all = default;
            try{
                for (int i = 0; i < n; i++){
                    DensityProbeJob<ShippedNoiseGraphCode> probe = DensityProbe.Create<ShippedNoiseGraphCode>(world.Graph, world.Config.WorldGen, chunks[i] * DensityLayout.ChunkSize,
                        DensityChunk.PassFill, out probes[i]);
                    probe.ProbeFlora = true;
                    counters[i] = probe.Counters;
                    ids[i] = new NativeArray<int>(voxels, Allocator.TempJob);
                    columns[i] = new NativeArray<int>(CountJob.Columns, Allocator.TempJob);
                    JobHandle built = probe.Schedule();
                    all = JobHandle.CombineDependencies(all, new CountJob{
                        Voxels = probes[i].Voxels, Heightmap = probes[i].Heightmap, Surface = probes[i].Surface, Province = probes[i].Province, FrozenRiver = probes[i].FrozenRiver,
                        FaultRegion = probes[i].FaultRegion, FaultDistance = probes[i].FaultDistance, FaultThrow = probes[i].FaultThrow, Coral = coral,
                        Lava = world.Config.WorldGen.Caves.LavaVoxel, CoralFrom = world.Config.WorldGen.WaterLevel - HighCoral, Ids = ids[i], Counts = columns[i]
                    }.Schedule(built));
                }

                JobHandle.ScheduleBatchedJobs();
                all.Complete();
                PerfFacts[] facts = new PerfFacts[n];
                for (int i = 0; i < n; i++) facts[i] = Read(world, chunks[i], probes[i], counters[i][0], ids[i], columns[i]);
                return facts;
            }
            finally{
                all.Complete();
                for (int i = 0; i < n; i++){
                    probes[i]?.Dispose();
                    if (counters[i].IsCreated) counters[i].Dispose();
                    if (ids[i].IsCreated) ids[i].Dispose();
                    if (columns[i].IsCreated) columns[i].Dispose();
                }
            }
        }

        private static PerfFacts Read(PerfWorld world, int2 chunk, DensityProbeResult p, in DensityWorkCounters counters, NativeArray<int> ids, NativeArray<int> columns){
            const int size = DensityLayout.ChunkSize;
            PerfFacts facts = new(){ Chunk = chunk, Top = p.Heightmap[size / 2 * size + size / 2] };
            for (int id = 1; id < ids.Length; id++) facts.Add(world.VoxelNames[id], ids[id]);
            foreach ((string prefix, FieldInfo group, FieldInfo field) in Counters) facts.Add(prefix + "." + field.Name, (long)field.GetValue(group.GetValue(counters)));
            for (int b = 0; b < world.BiomeNames.Length; b++) facts.Add("biome:" + world.BiomeNames[b], columns[CountJob.Biomes + b]);
            for (int i = 0; i < GeologyNames.Provinces.Length; i++) facts.Add("province:" + GeologyNames.Provinces[i], columns[CountJob.Provinces + i]);
            facts.Add("lava.open", columns[CountJob.OpenLava]);
            facts.Add("coral.high", columns[CountJob.Corals]);
            facts.Add("river.frozen", columns[CountJob.Frozen]);
            facts.Add("fault.columns", columns[CountJob.Fault]);

            for (int x = 0; x < size; x++)
            for (int z = 0; z < size; z++){
                int g = (x + DensityLayout.FloraRing) * FloraPass.ProbeGridSide + z + DensityLayout.FloraRing, rule = p.FloraRule[g];
                if (p.FloraAnchor[g] != 0 && rule >= 0 && world.RuleSets[rule] != null) facts.Add("set:" + world.RuleSets[rule], 1);
            }

            if (world.Graph.Output(GraphOutputs.River) is{ BoundOnly: false, LatticeValue: >= 0 } river)
                for (int i = 0; i < DensityLayout.LatticeSize; i++)
                for (int j = 0; j < DensityLayout.LatticeSize; j++)
                    if (p.LatticeAt(river.LatticeValue, i, j) >= BiomeLocator.RiverMin)
                        facts.Add("river.points", 1);

            float2 lo = chunk * size;
            for (int i = 0; i < p.FeatureCount; i++){
                Feature f = p.Features[i];
                float reach = f.ShapeRadius > 0 ? f.ShapeRadius : f.Radius;
                if (math.distance(f.Centre, math.clamp(f.Centre, lo, lo + size)) > reach) continue;
                FeatureTypeDef type = world.Config.WorldGen.Features.Types[f.Type];
                facts.Add("feature:" + type.Name, 1);
                foreach (string kind in Kinds((FeatureShape)type.Shape, f)) facts.Add(kind, 1);
            }

            return facts;
        }

        /// <summary>The names <see cref="Kinds" /> gives.</summary>
        public static IEnumerable<string> KindNames => WorldLocator.VolcanoActivityTargets.Append("cone").Select(n => "volcano:" + n).Concat(WorldLocator.IslandAgeTargets.Select(n => "island:" + n))
            .Concat(HighlightShapes.Names.Append("lava").Select(n => "highlight:" + n)).Append("spring:geyser");

        /// <summary>What a feature is within its row: the age of an island, the activity of a volcano.</summary>
        private static IEnumerable<string> Kinds(FeatureShape shape, Feature f){
            switch (shape){
                case FeatureShape.Volcano:
                    yield return "volcano:" + (f.IsMember ? "cone" : WorldLocator.VolcanoActivityTargets[f.Activity]);
                    break;
                case FeatureShape.Hotspot:
                    yield return "island:" + WorldLocator.IslandAgeTargets[f.Variant];
                    break;
                case FeatureShape.Highlight:
                    yield return "highlight:" + HighlightShapes.Names[f.Variant];
                    if (f.Fluid == (byte)LocalFluidKind.Lava) yield return "highlight:lava";
                    break;
                case FeatureShape.Geothermal when ColourSprings.IsPart(f) && f.Variant == ColourSprings.PartGeyser:
                    yield return "spring:geyser";
                    break;
            }
        }

        /// <summary>The voxel ids of a chunk and its column facts, counted in one pass.</summary>
        [BurstCompile]
        private struct CountJob : IJob{
            public const int Biomes = 0, Provinces = 256, OpenLava = 260, Corals = 261, Frozen = 262, Fault = 263, Columns = 264;

            [ReadOnly] public NativeArray<ushort> Voxels;
            [ReadOnly] public NativeArray<short> Heightmap;
            [ReadOnly] public NativeArray<byte> Surface, Province, FrozenRiver, FaultRegion, Coral;
            [ReadOnly] public NativeArray<float> FaultDistance, FaultThrow;
            public ushort Lava;
            public int CoralFrom;
            public NativeArray<int> Ids, Counts;

            public void Execute(){
                for (int c = 0; c < DensityLayout.Columns; c++){
                    int ground = Heightmap[c];
                    for (int y = 0; y < DensityLayout.Height; y++){
                        ushort id = Voxels[c * DensityLayout.Height + y];
                        Ids[id]++;
                        if (Coral[id] != 0 && y >= CoralFrom) Counts[Corals]++;
                    }

                    if (ground >= 0 && Voxels[c * DensityLayout.Height + ground] == Lava) Counts[OpenLava]++;
                    Counts[Biomes + Surface[c]]++;
                    if (Province[c] < 4) Counts[Provinces + Province[c]]++;
                    if (FrozenRiver[c] != 0) Counts[Frozen]++;
                    if (FaultRegion[c] != 0 && math.abs(FaultDistance[c]) <= FaultReach && FaultThrow[c] > FaultStep) Counts[Fault]++;
                }
            }
        }
    }
}
