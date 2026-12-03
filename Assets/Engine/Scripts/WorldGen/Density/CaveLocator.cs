using System.Collections.Generic;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     Finds cave mouths by generating chunks. The noise caves have no 2D output to search, so the chunks run up to the
    ///     terrain and cave passes in square rings of chunks around the start, nearest ring first. A mouth is a piece of at
    ///     least <see cref="MinColumns" /> 4-connected columns of one chunk whose top terrain voxel the caves carved: on land
    ///     (the top at or above the water level) or on the seabed (below it). Its place is the piece's column nearest to the
    ///     piece's centre, one block above that column's top terrain voxel.
    /// </summary>
    public static class CaveLocator{
        /// <summary>The columns a piece needs to count as a mouth, as the cave report counts them.</summary>
        public const int MinColumns = 4;

        /// <summary>How far the search for one mouth goes, and the search for several.</summary>
        public const int MaxRadius = 512, MaxListRadius = 1024;

        /// <summary>Chunks generated at once.</summary>
        private const int Batch = 64;

        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>How far a search for <paramref name="count" /> places goes.</summary>
        public static int RadiusFor(int count){
            return count > 1 ? MaxListRadius : MaxRadius;
        }

        /// <summary>
        ///     Up to <paramref name="count" /> mouths on land (or on the seabed with <paramref name="seabed" />) within
        ///     <paramref name="radius" /> blocks of <paramref name="from" /> (x, z), into <paramref name="places" />: the
        ///     nearest first and, for more than one, at least <see cref="BiomeLocator.PlaceSeparation" /> apart. A negative
        ///     radius takes <see cref="RadiusFor" />. False when none is found or the world has no caves.
        /// </summary>
        public static bool Find(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 from, bool seabed, int count, List<LocatedColumn> places,
            int radius = -1){
            count = math.max(1, count);
            if (!worldGen.Caves.Enabled) return false;
            if (radius < 0) radius = RadiusFor(count);
            int2 start = (int2)math.floor((float2)from / N);
            int rings = (radius + N - 1) / N;
            List<Mouth> found = new();
            List<Mouth> picked = new();
            bool generated = GraphEvaluator.HasGeneratedCode(graph);
            for (int k = 0; k <= rings; k++){
                // Every column of ring k lies at least (k − 1) · 32 blocks from the start.
                if (Pick(found, count, picked) && picked[^1].Distance <= (k - 1) * N) break;
                List<int2> chunks = Ring(start, k);
                if (generated) Probe<ShippedNoiseGraphCode>(graph, worldGen, chunks, from, seabed, radius, found);
                else Probe<InterpretedPrograms>(graph, worldGen, chunks, from, seabed, radius, found);
            }

            Pick(found, count, picked);
            foreach (Mouth m in picked) places.Add(new LocatedColumn(m.At, m.Top, false));
            return picked.Count > 0;
        }

        private struct Mouth{
            public int2 At;
            public int Top;
            public float Distance;
        }

        /// <summary>The nearest mouths, at least <see cref="BiomeLocator.PlaceSeparation" /> apart; true when <paramref name="count" /> were found.</summary>
        private static bool Pick(List<Mouth> found, int count, List<Mouth> picked){
            picked.Clear();
            found.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            foreach (Mouth m in found){
                bool apart = true;
                foreach (Mouth p in picked) apart &= math.distance(m.At, p.At) >= BiomeLocator.PlaceSeparation;
                if (!apart) continue;
                picked.Add(m);
                if (picked.Count == count) return true;
            }

            return false;
        }

        /// <summary>The chunks at Chebyshev distance <paramref name="k" /> from <paramref name="centre" />.</summary>
        private static List<int2> Ring(int2 centre, int k){
            List<int2> ring = new();
            if (k == 0){
                ring.Add(centre);
                return ring;
            }

            for (int i = -k; i <= k; i++){
                ring.Add(centre + new int2(i, -k));
                ring.Add(centre + new int2(i, k));
            }

            for (int j = -k + 1; j <= k - 1; j++){
                ring.Add(centre + new int2(-k, j));
                ring.Add(centre + new int2(k, j));
            }

            return ring;
        }

        /// <summary>Generates <paramref name="chunks" /> up to the caves and adds their mouths within <paramref name="radius" />.</summary>
        private static void Probe<TPrograms>(CompiledNoiseGraph graph, in WorldGenConfig worldGen, List<int2> chunks, int2 from, bool seabed, int radius,
            List<Mouth> found) where TPrograms : struct, IGraphPrograms{
            for (int first = 0; first < chunks.Count; first += Batch){
                int count = math.min(Batch, chunks.Count - first);
                DensityProbeResult[] results = new DensityProbeResult[count];
                NativeArray<DensityWorkCounters>[] counters = new NativeArray<DensityWorkCounters>[count];
                NativeArray<JobHandle> handles = new(count, Allocator.Temp);
                try{
                    for (int i = 0; i < count; i++){
                        DensityProbeJob<TPrograms> job =
                            DensityProbe.Create<TPrograms>(graph, worldGen, chunks[first + i] * N, DensityChunk.PassTerrain, out results[i]);
                        counters[i] = job.Counters;
                        handles[i] = job.Schedule();
                    }

                    JobHandle.CompleteAll(handles);
                    for (int i = 0; i < count; i++) Mouths(results[i], worldGen.WaterLevel, from, seabed, radius, found);
                }
                finally{
                    JobHandle.CompleteAll(handles);
                    for (int i = 0; i < count; i++){
                        results[i]?.Dispose();
                        if (counters[i].IsCreated) counters[i].Dispose();
                    }

                    handles.Dispose();
                }
            }
        }

        /// <summary>The mouths of one generated chunk.</summary>
        private static void Mouths(DensityProbeResult r, int waterLevel, int2 from, bool seabed, int radius, List<Mouth> found){
            bool[] open = new bool[N * N];
            for (int c = 0; c < N * N; c++){
                int top = r.Heightmap[c];
                if (top < 0 || r.Solid[c * H + top] < 2) continue;
                open[c] = (top < waterLevel) == seabed;
            }

            bool[] seen = new bool[N * N];
            List<int> piece = new();
            Stack<int> stack = new();
            for (int c = 0; c < N * N; c++){
                if (!open[c] || seen[c]) continue;
                piece.Clear();
                seen[c] = true;
                stack.Push(c);
                while (stack.Count > 0){
                    int j = stack.Pop();
                    piece.Add(j);
                    int x = j / N, z = j % N;
                    Visit(x > 0, j - N);
                    Visit(x < N - 1, j + N);
                    Visit(z > 0, j - 1);
                    Visit(z < N - 1, j + 1);
                }

                if (piece.Count < MinColumns) continue;
                float2 centre = 0;
                foreach (int j in piece) centre += new float2(j / N, j % N);
                centre /= piece.Count;
                int best = piece[0];
                foreach (int j in piece)
                    if (math.distancesq(new float2(j / N, j % N), centre) < math.distancesq(new float2(best / N, best % N), centre))
                        best = j;
                int2 at = r.Origin + new int2(best / N, best % N);
                float d = math.distance(at, from);
                if (d > radius) continue;
                found.Add(new Mouth{ At = at, Top = r.Heightmap[best], Distance = d });
            }

            void Visit(bool inside, int j){
                if (!inside || !open[j] || seen[j]) return;
                seen[j] = true;
                stack.Push(j);
            }
        }
    }
}
