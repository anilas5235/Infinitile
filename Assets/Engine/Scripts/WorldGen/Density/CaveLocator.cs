using System.Collections.Generic;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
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
    ///     (the top at or above the water level) or on the seabed (below it), each open at least <see cref="MinDepth" /> blocks
    ///     down, so a dent in the ground is no mouth. Its place is the piece's column nearest to the piece's centre, one
    ///     block above that column's top terrain voxel. Also finds the caves of one cave biome (<see cref="FindBiome" />).
    /// </summary>
    public static class CaveLocator{
        /// <summary>The columns a piece needs to count as a mouth, as the report counts entrances.</summary>
        public const int MinColumns = 4;

        /// <summary>How many blocks from the top down a column of a mouth is open, as the report counts entrances.</summary>
        public const int MinDepth = 4;

        /// <summary>The open voxels of a cave biome a chunk needs to count for <see cref="FindBiome" />: half a cell full.</summary>
        public const int MinBiomeVoxels = 256;

        /// <summary>How far <see cref="FindBiome" /> goes: a biome's region can lie a few kilometres away.</summary>
        public const int MaxBiomeRadius = 3072;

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
            return Search(graph, worldGen, from, seabed, CaveBiome.Stone, count, places, radius < 0 ? RadiusFor(count) : radius);
        }

        /// <summary>
        ///     Up to <paramref name="count" /> places inside caves of <paramref name="biome" /> (AD-119): the floor nearest to
        ///     the middle of a chunk's fullest cell, one block above it; order and distances as for the mouths. False when
        ///     none is found or the graph has no cave biomes.
        /// </summary>
        public static bool FindBiome(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 from, CaveBiome biome, int count, List<LocatedColumn> places,
            int radius = MaxBiomeRadius){
            return biome != CaveBiome.Stone && Search(graph, worldGen, from, false, biome, count, places, radius);
        }

        private static bool Search(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 from, bool seabed, CaveBiome biome, int count,
            List<LocatedColumn> places, int radius){
            count = math.max(1, count);
            if (!worldGen.Caves.Enabled) return false;
            int2 start = (int2)math.floor((float2)from / N);
            int rings = (radius + N - 1) / N;
            List<Mouth> found = new();
            List<Mouth> picked = new();
            bool generated = GraphEvaluator.HasGeneratedCode(graph);
            for (int k = 0; k <= rings; k++){
                // Every column of ring k lies at least (k − 1) · 32 blocks from the start.
                if (Pick(found, count, picked) && picked[^1].Distance <= (k - 1) * N) break;
                List<int2> chunks = Ring(start, k);
                if (biome != CaveBiome.Stone) WithWeight(graph, worldGen.Seed, biome, chunks);
                if (generated) Probe<ShippedNoiseGraphCode>(graph, worldGen, chunks, from, seabed, biome, radius, found);
                else Probe<InterpretedPrograms>(graph, worldGen, chunks, from, seabed, biome, radius, found);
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
        private static void Probe<TPrograms>(CompiledNoiseGraph graph, in WorldGenConfig worldGen, List<int2> chunks, int2 from, bool seabed, CaveBiome biome, int radius,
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
                    for (int i = 0; i < count; i++){
                        if (biome == CaveBiome.Stone) Mouths(results[i], worldGen.WaterLevel, from, seabed, radius, found);
                        else Caves(results[i], biome, from, radius, found);
                    }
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

        /// <summary>
        ///     Keeps the chunks where the biome's column weight is above 0 at one of the 4 × 4 cell centres: the 2D lattice
        ///     alone rules out most of the world, so the search generates chunks only inside the biome's regions. It samples the
        ///     weights without features: the volcanic weight a single volcano adds is not in it (the volcanic province is), nor
        ///     the climate of a sea island, so mossy and ice caves that only an island's climate makes are skipped.
        /// </summary>
        private static void WithWeight(CompiledNoiseGraph graph, uint seed, CaveBiome biome, List<int2> chunks){
            const int side = CaveBiomes.CellsXZ, per = side * side;
            int2[] points = new int2[chunks.Count * per];
            for (int i = 0; i < points.Length; i++)
                points[i] = chunks[i / per] * N + new int2(i % per % side, i % per / side) * CaveBiomes.Cell + CaveBiomes.Cell / 2;
            string output = biome switch{
                CaveBiome.Mossy => GraphOutputs.CaveMossy,
                CaveBiome.Karst => GraphOutputs.CaveKarst,
                CaveBiome.Ice => GraphOutputs.CaveIce,
                _ => GraphOutputs.CaveVolcanic
            };
            if (graph.Output(output) is not{ LatticeValue: >= 0 }){
                chunks.Clear();
                return;
            }

            float[] weights = GraphEvaluator.SamplePoints(graph, seed, points, new[]{ output }, out _);
            for (int c = chunks.Count - 1; c >= 0; c--){
                bool any = false;
                for (int i = 0; i < per; i++) any |= weights[c * per + i] > 0f;
                if (!any) chunks.RemoveAt(c);
            }
        }

        /// <summary>The place in the chunk's fullest cell of <paramref name="biome" />, when its caves hold <see cref="MinBiomeVoxels" /> open voxels.</summary>
        private static void Caves(DensityProbeResult r, CaveBiome biome, int2 from, int radius, List<Mouth> found){
            int open = 0, most = 0;
            int3 best = default;
            const int cell = CaveBiomes.Cell;
            for (int x = 0; x < CaveBiomes.CellsXZ; x++)
            for (int z = 0; z < CaveBiomes.CellsXZ; z++)
            for (int y = 0; y < CaveBiomes.CellsY; y++){
                if (r.CaveBiomeCells[CaveBiomes.PaddedIndex(x, y, z)] != (byte)biome) continue;
                int here = 0;
                for (int i = 0; i < cell * cell * cell; i++)
                    if (r.Solid[((x * cell + i / (cell * cell)) * N + z * cell + i / cell % cell) * H + y * cell + i % cell] == 2)
                        here++;
                open += here;
                if (here <= most) continue;
                most = here;
                best = new int3(x, y, z);
            }

            if (open < MinBiomeVoxels) return;
            // The open run nearest to the cell's middle, down to its floor: a place to stand, 2 blocks high.
            float nearest = float.MaxValue;
            int2 at = default;
            int floor = -1;
            for (int i = 0; i < cell * cell; i++){
                int2 p = new(best.x * cell + i / cell, best.z * cell + i % cell);
                int column = (p.x * N + p.y) * H;
                for (int y = best.y * cell; y < (best.y + 1) * cell; y++){
                    if (r.Solid[column + y] != 2 || r.Solid[column + y + 1] != 2) continue;
                    float d = math.lengthsq(new float3(p.x, y, p.y) - ((float3)best + .5f) * cell);
                    if (d >= nearest) break;
                    int down = y;
                    while (down > 0 && r.Solid[column + down] == 2) down--;
                    if (r.Solid[column + down] != 1) break; // lava or water below
                    nearest = d;
                    at = p;
                    floor = down;
                    break;
                }
            }

            if (floor < 0) return;
            float distance = math.distance(r.Origin + at, from);
            if (distance <= radius) found.Add(new Mouth{ At = r.Origin + at, Top = floor, Distance = distance });
        }

        /// <summary>The mouths of one generated chunk.</summary>
        private static void Mouths(DensityProbeResult r, int waterLevel, int2 from, bool seabed, int radius, List<Mouth> found){
            bool[] open = new bool[N * N];
            for (int c = 0; c < N * N; c++){
                int top = r.Heightmap[c];
                if (top < MinDepth || (top < waterLevel) != seabed) continue;
                int depth = 0;
                while (depth < MinDepth && r.Solid[c * H + top - depth] >= 2) depth++;
                open[c] = depth == MinDepth;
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
