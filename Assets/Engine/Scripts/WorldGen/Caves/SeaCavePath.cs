using System.Collections.Generic;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     The sea caves (§10.17) as a pure function of position: each <see cref="Region" />² region holds a candidate
    ///     with <see cref="CaveConfig.SeaCaveChance" />, a chain of 3 to <see cref="MaxNodes" /> nodes from its entrance in
    ///     a slightly bending direction over <see cref="CaveConfig.SeaCaveLength" /> blocks. Each node has a horizontal
    ///     and a vertical radius (the height within <see cref="CaveConfig.SeaCaveHeight" />) and a depth below the
    ///     preliminary surface at its column: the entrance reaches above the sea floor, so the cave opens to the sea, and
    ///     the others lie under the floor. A candidate is a cave when the preliminary surface at every node lies at least
    ///     <see cref="CaveConfig.SeaCaveMinWater" /> blocks below the water level, and only near a coast: land within 96 blocks of its
    ///     entrance keeps every candidate, land within 176 three in four, land within 256 half of them. The volume between two nodes is a swept
    ///     ellipse: the column's nearest point of the segment in x and z, with the radii and centre height interpolated.
    /// </summary>
    public static class SeaCavePath{
        /// <summary>Region side in blocks; one candidate per region.</summary>
        public const int Region = 512;

        public const int MaxNodes = 5;

        /// <summary>The settings' upper bounds: length, height and the horizontal radius.</summary>
        public const int MaxLength = 80, MaxHeight = 14;

        public const float MaxRadius = 10f;

        /// <summary>How far a cave's volume reaches from its entrance, in blocks.</summary>
        public const int MaxExtent = MaxLength + (int)MaxRadius + 1;

        /// <summary>The rings round an entrance that are asked for land, and the points on each.</summary>
        public const int CoastRings = 3, CoastPoints = 8;

        /// <summary>A candidate's nodes: columns (world x, z), radii and depths below the surface; heights follow from the surface.</summary>
        public unsafe struct Cave{
            public uint Id;
            public int Count;

            /// <summary>The roll against the share of candidates that land at a ring's distance keeps.</summary>
            public float Coast;

            public fixed float X[MaxNodes], Z[MaxNodes], Rh[MaxNodes], Rv[MaxNodes], Depth[MaxNodes];

            /// <summary>Node i's column as a lattice column (the point program's input).</summary>
            public int2 Column(int i){
                return GraphPoints.Snap(new float2(X[i], Z[i]));
            }
        }

        /// <summary>One swept segment of a placed cave: its end centres and their horizontal and vertical radii.</summary>
        public struct Segment{
            public float3 A, B;
            public float2 RadiiA, RadiiB;

            /// <summary>The voxel box the segment can touch (world, inclusive).</summary>
            public int3 Lo => (int3)math.floor(math.min(A - new float3(RadiiA.x, RadiiA.y, RadiiA.x), B - new float3(RadiiB.x, RadiiB.y, RadiiB.x)));

            public int3 Hi => (int3)math.ceil(math.max(A + new float3(RadiiA.x, RadiiA.y, RadiiA.x), B + new float3(RadiiB.x, RadiiB.y, RadiiB.x)));

            /// <summary>Whether the centre of world voxel <paramref name="p" /> lies inside the segment's volume.</summary>
            public bool Contains(int3 p){
                float3 q = new float3(p) + .5f;
                float2 ab = B.xz - A.xz;
                float len2 = math.lengthsq(ab);
                float t = len2 > 1e-6f ? math.saturate(math.dot(q.xz - A.xz, ab) / len2) : 0f;
                float3 c = math.lerp(A, B, t);
                float2 r = math.lerp(RadiiA, RadiiB, t);
                float2 d = q.xz - c.xz;
                float dy = q.y - c.y;
                return math.lengthsq(d) / (r.x * r.x) + dy * dy / (r.y * r.y) < 1f;
            }
        }

        /// <summary>The region holding world column (x, z).</summary>
        public static int2 RegionOf(int2 column){
            return new int2(column.x >= 0 ? column.x / Region : (column.x + 1) / Region - 1, column.y >= 0 ? column.y / Region : (column.y + 1) / Region - 1);
        }

        /// <summary>Whether region <paramref name="region" /> holds a candidate, and its nodes.</summary>
        public static unsafe bool Candidate(int2 region, uint seed, in CaveConfig caves, out Cave cave){
            cave = default;
            if (!caves.SeaCaves || Hash.Hash01(region.x, region.y, seed, HashSalts.SeaCave) >= caves.SeaCaveChance) return false;
            uint id = Hash.Hash32(region.x, region.y, seed, HashSalts.SeaCave ^ 0x9E3779B9u);
            cave.Id = id;
            cave.Coast = Roll(id, 40, seed);
            cave.Count = 3 + (int)(Roll(id, 0, seed) * (MaxNodes - 2));
            float2 at = region * Region + new float2(Roll(id, 1, seed), Roll(id, 2, seed)) * Region;
            float2 dir = new(Roll(id, 3, seed) * 2f - 1f, Roll(id, 4, seed) * 2f - 1f);
            float len = math.sqrt(math.lengthsq(dir));
            dir = len > 1e-3f ? dir / len : new float2(1f, 0f);
            int length = caves.SeaCaveLength.x + (int)(Roll(id, 5, seed) * (caves.SeaCaveLength.y - caves.SeaCaveLength.x + 1));
            float spacing = length / (float)(cave.Count - 1);
            for (int i = 0; i < cave.Count; i++){
                if (i > 0){
                    // Bend: a sideways push, then normalise again.
                    float2 side = new(-dir.y, dir.x);
                    dir += side * ((Roll(id, 10 + i, seed) * 2f - 1f) * .6f);
                    dir /= math.sqrt(math.lengthsq(dir));
                    at += dir * spacing;
                }

                float height = caves.SeaCaveHeight.x + Roll(id, 20 + i, seed) * (caves.SeaCaveHeight.y - caves.SeaCaveHeight.x);
                float rv = .5f * height;
                float rh = math.min(MaxRadius, rv * (1f + .6f * Roll(id, 30 + i, seed)) + 1f);
                cave.X[i] = math.floor(at.x) + .5f;
                cave.Z[i] = math.floor(at.y) + .5f;
                cave.Rh[i] = rh;
                cave.Rv[i] = rv;
                // The entrance's top lies 2 above the floor; the others lie wholly under it, a little deeper each.
                cave.Depth[i] = i == 0 ? rv - 2f : rv + 1f + i;
            }

            return true;
        }

        /// <summary>The box of world columns the cave's volume can touch (inclusive).</summary>
        public static unsafe int4 Footprint(in Cave cave){
            float2 lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < cave.Count; i++){
                lo = math.min(lo, new float2(cave.X[i], cave.Z[i]) - cave.Rh[i]);
                hi = math.max(hi, new float2(cave.X[i], cave.Z[i]) + cave.Rh[i]);
            }

            return new int4((int)math.floor(lo.x), (int)math.floor(lo.y), (int)math.ceil(hi.x), (int)math.ceil(hi.y));
        }

        /// <summary>
        ///     Whether the candidate is a cave given the preliminary surface at its nodes (<paramref name="surfaces" />[i] at
        ///     <see cref="Cave.Column" /> i): every node at least <see cref="CaveConfig.SeaCaveMinWater" /> below the water level.
        /// </summary>
        public static unsafe bool Valid(in Cave cave, float* surfaces, int waterLevel, in CaveConfig caves){
            for (int i = 0; i < cave.Count; i++)
                if (!(surfaces[i] <= waterLevel - caves.SeaCaveMinWater))
                    return false;
            return true;
        }

        /// <summary>Whether land on ring <paramref name="ring" /> would keep the cave.</summary>
        public static bool AsksRing(in Cave cave, int ring){
            return cave.Coast < 1f - .25f * ring;
        }

        /// <summary>Point <paramref name="i" /> (of <see cref="CoastPoints" />) of ring <paramref name="ring" /> round the entrance, as a lattice column.</summary>
        public static unsafe int2 CoastColumn(in Cave cave, int ring, int i){
            return GraphPoints.Snap(new float2(cave.X[0], cave.Z[0]) + (96f + 80f * ring) * SeaCaveSites.Direction((i + .5f * (ring & 1)) / CoastPoints));
        }

        /// <summary>Whether one of a ring's surfaces is land.</summary>
        public static unsafe bool AnyLand(float* surfaces, int waterLevel){
            for (int i = 0; i < CoastPoints; i++)
                if (surfaces[i] >= waterLevel)
                    return true;
            return false;
        }

        /// <summary>The segments of a valid cave into <paramref name="into" />; returns how many (<see cref="Cave.Count" /> − 1).</summary>
        public static unsafe int Segments(in Cave cave, float* surfaces, Segment* into){
            for (int i = 0; i + 1 < cave.Count; i++){
                into[i] = new Segment{
                    A = new float3(cave.X[i], math.floor(surfaces[i]) - cave.Depth[i], cave.Z[i]),
                    B = new float3(cave.X[i + 1], math.floor(surfaces[i + 1]) - cave.Depth[i + 1], cave.Z[i + 1]),
                    RadiiA = new float2(cave.Rh[i], cave.Rv[i]),
                    RadiiB = new float2(cave.Rh[i + 1], cave.Rv[i + 1])
                };
            }

            return cave.Count - 1;
        }

        private static unsafe bool NearCoast(CompiledNoiseGraph graph, in WorldGenConfig worldGen, in Cave cave){
            for (int ring = 0; ring < CoastRings && AsksRing(cave, ring); ring++){
                int2[] points = new int2[CoastPoints];
                for (int i = 0; i < CoastPoints; i++) points[i] = CoastColumn(cave, ring, i);
                fixed (float* s = GraphEvaluator.SamplePoints(graph, worldGen.Seed, points, new[]{ GraphOutputs.PreliminarySurface }, out _))
                    if (AnyLand(s, worldGen.WaterLevel))
                        return true;
            }

            return false;
        }

        private static float Roll(uint id, int i, uint seed){
            return Hash.Hash01((int)id, i, seed, HashSalts.SeaCave);
        }

        /// <summary>How far <see cref="Find" /> searches.</summary>
        public const int MaxFindRadius = 4096;

        /// <summary>
        ///     The sea caves nearest to <paramref name="from" /> within <paramref name="radius" /> blocks, nearest first, as
        ///     located columns at their entrance (with the column's top terrain voxel and wet flag); the point program
        ///     decides which candidates are caves, as in the chunks.
        /// </summary>
        public static unsafe bool Find(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 from, int count, List<LocatedColumn> places, int radius = MaxFindRadius){
            CaveConfig caves = worldGen.Caves;
            if (!caves.Enabled || !caves.SeaCaves || caves.SeaCaveChance <= 0f) return false;
            int2 home = RegionOf(from);
            int r = radius / Region + 1;
            List<(float distance, int2 at)> found = new();
            for (int dz = -r; dz <= r; dz++)
            for (int dx = -r; dx <= r; dx++){
                if (!Candidate(home + new int2(dx, dz), worldGen.Seed, caves, out Cave cave)) continue;
                int2 entrance = (int2)math.floor(new float2(cave.X[0], cave.Z[0]));
                float distance = math.distance((float2)entrance, (float2)from);
                if (distance > radius) continue;
                if (!NearCoast(graph, worldGen, cave)) continue;
                int2[] points = new int2[cave.Count];
                for (int i = 0; i < cave.Count; i++) points[i] = cave.Column(i);
                float[] surfaces = GraphEvaluator.SamplePoints(graph, worldGen.Seed, points, new[]{ GraphOutputs.PreliminarySurface }, out _);
                fixed (float* s = surfaces){
                    if (!Valid(cave, s, worldGen.WaterLevel, caves)) continue;
                }

                found.Add((distance, entrance));
            }

            found.Sort((a, b) => a.distance.CompareTo(b.distance));
            foreach ((float _, int2 at) in found){
                if (places.Count >= count) break;
                BiomeLocator.Top(graph, worldGen.Layout, worldGen.Seed, at, out int top, out bool wet, worldGen.WaterLevel);
                places.Add(new LocatedColumn(at, top, wet));
            }

            return found.Count > 0;
        }
    }
}
