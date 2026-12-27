using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     <see cref="DensityProbe" /> for many chunks: generates as many at once as there are job workers and hands them over in
    ///     the order asked for. The chunks are the same as from one <see cref="DensityProbe.Run" /> after the other.
    /// </summary>
    internal static class Probes{
        /// <summary>Chunks generated, and so held in memory, at once.</summary>
        private static int Window => math.clamp(JobsUtility.JobWorkerCount + 1, 4, 32);

        /// <summary>The chunks at <paramref name="origins" /> one by one; each is disposed when the next is asked for.</summary>
        public static IEnumerable<DensityProbeResult> Each(CompiledNoiseGraph graph, WorldGenConfig cfg, IEnumerable<int2> origins,
            int passes = DensityChunk.PassFill, bool flora = false){
            foreach (DensityProbeResult[] row in Rows(graph, new[]{ cfg }, origins, passes, flora)) yield return row[0];
        }

        /// <summary>The chunks at <paramref name="origins" /> from two configs side by side; each pair is disposed when the next is asked for.</summary>
        public static IEnumerable<(DensityProbeResult a, DensityProbeResult b)> Pairs(CompiledNoiseGraph graph, WorldGenConfig a, WorldGenConfig b,
            IEnumerable<int2> origins, int passes = DensityChunk.PassFill, bool flora = false){
            foreach (DensityProbeResult[] row in Rows(graph, new[]{ a, b }, origins, passes, flora)) yield return (row[0], row[1]);
        }

        /// <summary>The chunks at <paramref name="origins" /> from every one of <paramref name="configs" />: one row per chunk, disposed when the next is asked for.</summary>
        public static IEnumerable<DensityProbeResult[]> Rows(CompiledNoiseGraph graph, WorldGenConfig[] configs, IEnumerable<int2> origins, int passes, bool flora){
            int2[] all = origins.ToArray();
            int step = math.max(1, Window / configs.Length);
            for (int from = 0; from < all.Length; from += step){
                int count = math.min(step, all.Length - from);
                DensityProbeResult[] made = Generate(graph, configs, new ArraySegment<int2>(all, from, count), passes, flora);
                try{
                    for (int i = 0; i < count; i++){
                        DensityProbeResult[] row = new DensityProbeResult[configs.Length];
                        Array.Copy(made, i * configs.Length, row, 0, configs.Length);
                        yield return row;
                        foreach (DensityProbeResult p in row) p.Dispose();
                    }
                }
                finally{
                    // Dispose skips what is gone already: this frees the rest when a test stops early.
                    foreach (DensityProbeResult p in made) p.Dispose();
                }
            }
        }

        /// <summary>
        ///     Whether column <paramref name="ca" /> of <paramref name="a" /> holds the same voxels as column <paramref name="cb" /> of
        ///     <paramref name="b" />, up to before <paramref name="height" />: a test that looks for differences skips such a column.
        /// </summary>
        public static unsafe bool SameVoxels(DensityProbeResult a, int ca, DensityProbeResult b, int cb, int height = DensityLayout.Height){
            return UnsafeUtility.MemCmp((ushort*)a.Voxels.GetUnsafeReadOnlyPtr() + ca * DensityLayout.Height, (ushort*)b.Voxels.GetUnsafeReadOnlyPtr() + cb * DensityLayout.Height,
                height * sizeof(ushort)) == 0;
        }

        /// <summary><see cref="SameVoxels" /> for the terrain classes of a whole column.</summary>
        public static unsafe bool SameSolid(DensityProbeResult a, int ca, DensityProbeResult b, int cb){
            return UnsafeUtility.MemCmp((byte*)a.Solid.GetUnsafeReadOnlyPtr() + ca * DensityLayout.Height, (byte*)b.Solid.GetUnsafeReadOnlyPtr() + cb * DensityLayout.Height,
                DensityLayout.Height) == 0;
        }

        /// <summary>The chunks at <paramref name="origins" /> by origin, all held at once.</summary>
        public static ProbeMap Map(CompiledNoiseGraph graph, in WorldGenConfig cfg, IEnumerable<int2> origins, int passes = DensityChunk.PassFill, bool flora = false){
            ProbeMap map = new();
            Fill(map, graph, cfg, origins, passes, flora);
            return map;
        }

        /// <summary>Puts the chunks at <paramref name="origins" /> that <paramref name="into" /> lacks into it, by origin; the caller disposes them.</summary>
        public static void Fill(IDictionary<int2, DensityProbeResult> into, CompiledNoiseGraph graph, in WorldGenConfig cfg, IEnumerable<int2> origins,
            int passes = DensityChunk.PassFill, bool flora = false){
            int2[] missing = origins.Distinct().Where(o => !into.ContainsKey(o)).ToArray();
            WorldGenConfig[] configs ={ cfg };
            for (int from = 0; from < missing.Length; from += Window)
                foreach (DensityProbeResult p in Generate(graph, configs, new ArraySegment<int2>(missing, from, math.min(Window, missing.Length - from)), passes, flora))
                    into[p.Origin] = p;
        }

        private static DensityProbeResult[] Generate(CompiledNoiseGraph graph, WorldGenConfig[] configs, ArraySegment<int2> origins, int passes, bool flora){
            return GraphEvaluator.HasGeneratedCode(graph)
                ? Generate<ShippedNoiseGraphCode>(graph, configs, origins, passes, flora)
                : Generate<InterpretedPrograms>(graph, configs, origins, passes, flora);
        }

        /// <summary>[origin][config]. Making a job binds the config's lists to the graph, so every job is made before the first one starts.</summary>
        private static DensityProbeResult[] Generate<TPrograms>(CompiledNoiseGraph graph, WorldGenConfig[] configs, ArraySegment<int2> origins, int passes,
            bool flora) where TPrograms : struct, IGraphPrograms{
            int count = origins.Count * configs.Length;
            DensityProbeResult[] results = new DensityProbeResult[count];
            DensityProbeJob<TPrograms>[] jobs = new DensityProbeJob<TPrograms>[count];
            NativeArray<JobHandle> handles = new(count, Allocator.Temp);
            int made = 0;
            try{
                for (; made < count; made++){
                    jobs[made] = DensityProbe.Create<TPrograms>(graph, configs[made % configs.Length], origins.Array![origins.Offset + made / configs.Length], passes, out results[made]);
                    jobs[made].ProbeFlora = flora;
                }

                for (int i = 0; i < count; i++) handles[i] = jobs[i].Schedule();
                JobHandle.CompleteAll(handles);
                for (int i = 0; i < count; i++) results[i].Counters = jobs[i].Counters[0];
            }
            catch{
                JobHandle.CompleteAll(handles);
                foreach (DensityProbeResult p in results) p?.Dispose();
                throw;
            }
            finally{
                for (int i = 0; i < made; i++) jobs[i].Counters.Dispose();
                handles.Dispose();
            }

            return results;
        }
    }

    /// <summary>Generated chunks by origin; they go when it is disposed.</summary>
    internal sealed class ProbeMap : Dictionary<int2, DensityProbeResult>, IDisposable{
        public void Dispose(){
            foreach (DensityProbeResult p in Values) p.Dispose();
            Clear();
        }
    }
}
