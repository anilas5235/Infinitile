using System;
using System.Collections.Generic;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     <see cref="SeaCaveSites.Collect{TPrograms}" /> for a list of rectangles, in the interpreter (bit-equal to the generated
    ///     code): what the chunks find, for the tools and tests.
    /// </summary>
    [BurstCompile(FloatMode = FloatMode.Strict, CompileSynchronously = true)]
    internal unsafe struct SeaCaveSearchJob : IJob{
        public DensityTerrainGraph Terrain;
        public SeaCaveRules Rules;

        /// <summary>The rectangles: first column (x, z) and last column (x, z).</summary>
        [ReadOnly] public NativeArray<int4> Boxes;

        /// <summary>The features listed for each rectangle: [first, count] into <see cref="Features" />.</summary>
        [ReadOnly] public NativeArray<int2> Listed;

        [ReadOnly] public NativeArray<Feature> Features;
        [ReadOnly] public NativeArray<FeatureTypeDef> Types;

        /// <summary>Each rectangle's sites, <see cref="Capacity" /> places apiece.</summary>
        [WriteOnly] public NativeArray<SeaCaveSite> Sites;

        public int Capacity;
        [WriteOnly] public NativeArray<int> Counts;
        public NativeArray<SeaCaveWork> Work;

        public void Execute(){
            float* registers = (float*)UnsafeUtility.Malloc(GraphInterpreter.RegisterFloats * sizeof(float), 64, Allocator.Temp);
            float* scratch = (float*)UnsafeUtility.Malloc(GraphInterpreter.ScratchFloats * sizeof(float), 64, Allocator.Temp);
            GraphInterpreter.ClearRegisters(registers);
            bool any = SeaCaveSites.Reader<InterpretedPrograms>.TryCreate(new InterpretedPrograms(), Terrain, GraphCode.Of(Terrain.Graph), Rules.Seed, registers, scratch,
                out SeaCaveSites.Reader<InterpretedPrograms> reader);
            for (int i = 0; i < Boxes.Length; i++){
                SeaCaveSites.Neighbours near = new(){
                    Features = (Feature*)Features.GetUnsafeReadOnlyPtr() + Listed[i].x, Count = Listed[i].y, Types = (FeatureTypeDef*)Types.GetUnsafeReadOnlyPtr()
                };
                Counts[i] = any ? SeaCaveSites.Collect(ref reader, Terrain, Rules, near, Boxes[i].xy, Boxes[i].zw, (SeaCaveSite*)Sites.GetUnsafePtr() + (long)i * Capacity, Capacity) : 0;
            }

            Work[0] = reader.Work;
            UnsafeUtility.Free(registers, Allocator.Temp);
            UnsafeUtility.Free(scratch, Allocator.Temp);
        }
    }

    /// <summary>The managed search for the shaped sea caves (§10.19): <c>locate</c>, the reports and the tests.</summary>
    public static class SeaCaveFinder{
        /// <summary>The names <c>locate</c> and the report use, by <see cref="SeaCaveKind" />.</summary>
        public static readonly string[] Names ={ "surf_cave", "blue_hole", "sea_grotto" };

        /// <summary>How far <see cref="Locate" /> searches: the holes and grottos lie a few kilometres apart.</summary>
        public const int MaxRadius = 8192;

        /// <summary>The side of the squares <see cref="Locate" /> searches outwards by.</summary>
        private const int Step = 2048;

        /// <summary>The sea caves with a part in the columns <paramref name="lo" /> … <paramref name="hi" /> (inclusive).</summary>
        public static SeaCaveSite[] Find(CompiledNoiseGraph graph, in WorldGenConfig worldGen, in SeaCaveRules rules, int2 lo, int2 hi, out SeaCaveWork work){
            int2 cells = (hi - lo) / SeaCaveSites.Cell + 4, holes = (hi - lo) / SeaCaveSites.HoleCell + 3;
            return Find(graph, worldGen, rules, new[]{ new int4(lo, hi) }, new[]{ FeatureList.Find(graph, worldGen, lo, hi) }, cells.x * cells.y + holes.x * holes.y, out work)[0];
        }

        /// <summary>
        ///     The sea caves of each rectangle in <paramref name="boxes" /> beside the features listed for it, at most
        ///     <paramref name="capacity" /> each (more count as <see cref="SeaCaveWork.Overflow" />).
        /// </summary>
        internal static SeaCaveSite[][] Find(CompiledNoiseGraph graph, in WorldGenConfig worldGen, in SeaCaveRules rules, int4[] boxes, Feature[][] features, int capacity,
            out SeaCaveWork work){
            if (!DensityTerrainGraph.TryCreate(graph, out DensityTerrainGraph terrain, out string error)) throw new ArgumentException(error);
            List<Feature> all = new();
            int2[] listed = new int2[boxes.Length];
            for (int i = 0; i < boxes.Length; i++){
                listed[i] = new int2(all.Count, features[i].Length);
                all.AddRange(features[i]);
            }

            using NativeArray<int4> boxArray = new(boxes, Allocator.TempJob);
            using NativeArray<int2> listedArray = new(listed, Allocator.TempJob);
            using NativeArray<Feature> featureArray = new(all.ToArray(), Allocator.TempJob);
            using NativeArray<FeatureTypeDef> none = new(0, Allocator.TempJob);
            using NativeArray<SeaCaveSite> sites = new(boxes.Length * capacity, Allocator.TempJob);
            using NativeArray<int> counts = new(boxes.Length, Allocator.TempJob);
            using NativeArray<SeaCaveWork> works = new(1, Allocator.TempJob);
            new SeaCaveSearchJob{
                Terrain = terrain, Rules = rules, Boxes = boxArray, Listed = listedArray, Features = featureArray, Types = worldGen.Features.Count > 0 ? worldGen.Features.Types : none,
                Sites = sites, Capacity = capacity, Counts = counts, Work = works
            }.Run();
            work = works[0];
            SeaCaveSite[][] found = new SeaCaveSite[boxes.Length][];
            for (int i = 0; i < boxes.Length; i++) found[i] = sites.GetSubArray(i * capacity, counts[i]).ToArray();
            return found;
        }

        /// <summary>
        ///     The <paramref name="count" /> sea caves of <paramref name="kind" /> nearest to <paramref name="from" />, nearest first,
        ///     as the columns a visitor arrives in (<see cref="SeaCaveShapes.Stand" />); false when none lies within <paramref name="radius" />.
        /// </summary>
        public static bool Locate(CompiledNoiseGraph graph, in WorldGenConfig worldGen, in SeaCaveRules rules, SeaCaveKind kind, int2 from, int count, List<LocatedColumn> places,
            int radius = MaxRadius){
            if (!((kind == SeaCaveKind.Surf ? rules.SurfChance : rules.HoleChance) > 0f)) return false;
            List<(float distance, SeaCaveSite site)> found = new();
            List<int3> stands = new();
            for (int r = math.min(radius, Step);; r = math.min(radius, r + Step)){
                found.Clear();
                stands.Clear();
                foreach (SeaCaveSite site in Find(graph, worldGen, rules, from - r, from + r, out _)){
                    float distance = math.distance(site.At, from);
                    if (site.Kind == kind && site.Room != 0 && distance <= r) found.Add((distance, site));
                }

                found.Sort((a, b) => a.distance.CompareTo(b.distance));
                for (int i = 0; i < found.Count && stands.Count < count; i++)
                    if (Stands(graph, worldGen, found[i].site, out int3 stand)) stands.Add(stand);
                if (stands.Count >= count || r >= radius) break;
            }

            foreach (int3 stand in stands) places.Add(new LocatedColumn(stand.xz, stand.y - 1, kind != SeaCaveKind.Surf));
            return stands.Count > 0;
        }

        /// <summary>The visitor's place in a cave; false where another feature's shape takes its columns (<see cref="SeaCavePass.Taken" />), there or at the cave's middle.</summary>
        private static unsafe bool Stands(CompiledNoiseGraph graph, in WorldGenConfig worldGen, in SeaCaveSite site, out int3 stand){
            stand = SeaCaveShapes.Stand(site);
            if (worldGen.Features.Count == 0) return true;
            int2 at = (int2)math.round(site.At);
            return !Taken(FeatureList.Find(graph, worldGen, math.min(at, stand.xz), math.max(at, stand.xz)), (FeatureTypeDef*)worldGen.Features.Types.GetUnsafeReadOnlyPtr(), at, stand.xz);
        }

        /// <summary>Whether the shape of one of <paramref name="near" /> holds a cave's middle <paramref name="at" /> or the visitor's place <paramref name="stand" />.</summary>
        internal static unsafe bool Taken(Feature[] near, FeatureTypeDef* types, int2 at, int2 stand){
            fixed (Feature* list = near)
                return FeatureField.InsideShape(list, near.Length, types, at.x, at.y) || FeatureField.InsideShape(list, near.Length, types, stand.x, stand.y);
        }
    }
}
