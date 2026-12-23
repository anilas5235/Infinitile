using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     The lava tubes of a land volcano (§10.18, DEC-814, DEC-815, AD-135, AD-221): 1…3 per volcano, one under each of
    ///     its first flow ribbons (their hidden centre lines, AD-213), as a path of nodes every <see cref="NodeStep" />
    ///     blocks replayed from the volcano's record by every chunk that lists it. A node's depth is measured from the
    ///     node surface: the feature-free mountain M (<c>surface_unfeatured</c> at the node's lattice column) joined to
    ///     the volcano's own cone and its cinder cones as the graph joins them (<see cref="NodeSurface" />), so it depends
    ///     on no other feature. The tube ends before the sea and before the knee's high ground; its upper end is closed,
    ///     its lower end rises into an open mouth, and 0…2 skylights open its roof. Arithmetic, square roots and
    ///     divisions only (W2-ID-02).
    ///     <para>
    ///         The pieces are <see cref="Segment" />s: a tube segment is a capsule between two nodes with an elliptic
    ///         cross-section and a flat floor; a skylight is a vertical shaft from the tube's centre line up to the column's
    ///         top voxel. <see cref="Contains" /> is the carve: the tube pass carves exactly its terrain voxels, the cave dressing dresses
    ///         beside them (DEC-818) and the flora's carved test asks it for the ring.
    ///     </para>
    /// </summary>
    public static unsafe class LavaTubes{
        /// <summary>Tubes per volcano: 1…3 (DEC-814).</summary>
        public const int TubesMin = 1, TubesMax = 3;

        /// <summary>A tube starts this far down its ribbon from the crest band's start (its upper end closed, the lake far above it).</summary>
        public const float Start = 16f;

        /// <summary>Blocks between two nodes along the ribbon.</summary>
        public const float NodeStep = 8f;

        /// <summary>The most nodes one tube holds (a flank of at most 450 − 18 blocks, 95 % of it) and the fewest a tube keeps.</summary>
        public const int MaxNodes = 56, MinNodes = 4;

        /// <summary>The roof's depth under the node surface (DEC-533: 5…15), one per tube.</summary>
        public const float DepthMin = 5f, DepthMax = 15f;

        /// <summary>
        ///     The cross-section: half width 1.6…2.6 per tube (3…5 wide, DEC-533), half height 1.15 × the half width + 0.3,
        ///     the floor flat at <see cref="Floor" /> of the half height under the centre line, so it is at least 2 wide and
        ///     3 high (W2-CAV-04).
        /// </summary>
        public const float HalfWidthMin = 1.6f, HalfWidthMax = 2.6f, HeightFactor = 1.15f, HeightAdd = .3f, Floor = .7f;

        /// <summary>The last nodes that climb to the surface: the mouth (DEC-815), its last node's centre a block over the node surface.</summary>
        public const int MouthNodes = 2;

        /// <summary>Skylights per tube (0…2), never on the first two nodes or next to the mouth; their shafts are a half block wider than the tube.</summary>
        public const int SkylightMax = 2, SkylightFirstNode = 2;

        public const float SkylightPad = .5f;

        /// <summary>No skylight of an active volcano's tubes lies on its lava flow or this close beside it.</summary>
        public const float ChannelClear = 2f;

        /// <summary>
        ///     A tube ends before a node whose node surface lies under the sea level + <see cref="SeaMargin" /> (before the sea
        ///     and open rivers, DEC-470; a river the cone buries in M does not stop it) or over <see cref="MaxSurface" />, where the graph's knee starts bending the ground.
        /// </summary>
        public const int SeaMargin = 2;

        public const float MaxSurface = 316f;

        /// <summary>The roll indices (the volcano shapes use 46…87 and 128 up, the underground 88…92 and 300 up).</summary>
        private const int RollCount = 93, RollTube0 = 94;

        /// <summary>Kinds of a <see cref="Segment" />.</summary>
        public const byte Tube = 0, Skylight = 1;

        /// <summary>
        ///     A piece of a tube. <see cref="Tube" />: the capsule from <see cref="A" /> to <see cref="B" /> (centre line, xz
        ///     distance to its projection, the floor flat). <see cref="Skylight" />: a shaft of radius <see cref="HalfWidth" />
        ///     round A's column from A's layer up to the column's top voxel.
        /// </summary>
        public struct Segment{
            public float3 A, B;
            public float HalfWidth, HalfHeight;
            public byte Kind;

            /// <summary>The volcano's index in the chunk's feature list (set by the chunk's pass; 0 elsewhere).</summary>
            public short Owner;

            /// <summary>The bounding box of its voxels (inclusive), the shaft's up to <paramref name="height" /> − 1.</summary>
            public readonly void Bounds(int height, out int3 lo, out int3 hi){
                if (Kind == Skylight){
                    lo = new int3((int)math.floor(A.x - HalfWidth), (int)math.floor(A.y), (int)math.floor(A.z - HalfWidth));
                    hi = new int3((int)math.ceil(A.x + HalfWidth), height - 1, (int)math.ceil(A.z + HalfWidth));
                    return;
                }

                float3 pad = new(HalfWidth, HalfHeight, HalfWidth);
                lo = (int3)math.floor(math.min(A, B) - pad);
                hi = (int3)math.ceil(math.max(A, B) + pad);
            }

            /// <summary>
            ///     Whether voxel (x, y, z) (its centre) lies inside, grown by <paramref name="grow" /> blocks; a shaft only under
            ///     its column's top voxel <paramref name="top" />.
            /// </summary>
            public readonly bool Contains(int x, int y, int z, int top, float grow = 0f){
                float px = x + .5f, py = y + .5f, pz = z + .5f;
                if (Kind == Skylight){
                    if (y < (int)math.floor(A.y) || y > top) return false;
                    float sx = px - A.x, sz = pz - A.z, r = HalfWidth + grow;
                    return sx * sx + sz * sz < r * r;
                }

                float dx = B.x - A.x, dz = B.z - A.z, l2 = dx * dx + dz * dz;
                float t = l2 > 1e-6f ? math.saturate(((px - A.x) * dx + (pz - A.z) * dz) / l2) : 0f;
                float qx = A.x + t * dx, qy = A.y + t * (B.y - A.y), qz = A.z + t * dz;
                float ex = px - qx, ez = pz - qz, ey = py - qy;
                float a = HalfWidth + grow, h = HalfHeight + grow;
                if (ey < -(Floor * HalfHeight + grow)) return false;
                return (ex * ex + ez * ez) / (a * a) + ey * ey / (h * h) < 1f;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float U(uint hash, int roll){
            return (FeatureList.Roll(hash, roll) & 0xFFFFFF) / 16777216f;
        }

        /// <summary>The number of tubes of volcano <paramref name="f" /> (never more than its ribbons).</summary>
        public static int Count(in Feature f){
            int n = TubesMin + (int)(FeatureList.Roll(f.Hash, RollCount) % (uint)(TubesMax - TubesMin + 1));
            return math.min(n, VolcanoShapes.RibbonCount(f));
        }

        /// <summary>The largest distance from the volcano's centre any tube or shaft reaches: its shape radius.</summary>
        public static float Reach(in Feature f){
            return f.ShapeRadius;
        }

        /// <summary>
        ///     The node columns of tube <paramref name="k" /> of volcano <paramref name="f" /> into <paramref name="xz" /> (world
        ///     x, z on the ribbon's centre line, its wiggle included) and the lattice columns their M is read at into
        ///     <paramref name="points" />; returns the node count (at most <see cref="MaxNodes" />).
        /// </summary>
        public static int Nodes(in Feature f, int k, float2* xz, int2* points){
            int n = VolcanoShapes.RibbonCount(f);
            float2 u = VolcanoShapes.RibbonDirection(f, k, n), v = new(-u.y, u.x);
            float rin = f.Crater + VolcanoShapes.Band, length = VolcanoShapes.RibbonLength(f, k);
            int count = 0;
            for (float t = Start; t <= length && count < MaxNodes; t += NodeStep){
                float reach = math.min(VolcanoShapes.RibbonWiggle, VolcanoShapes.RibbonWiggleGrowth * t);
                float side = reach * VolcanoShapes.Wiggle(f, k, t);
                float2 p = new float2(f.Centre.x, f.Centre.y) + u * (rin + t) + v * side;
                xz[count] = p;
                points[count] = GraphPoints.Snap(p);
                count++;
            }

            return count;
        }

        /// <summary>The graph's smooth maximum: max(a, b) + max(k − |a − b|, 0)² / (4 k).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SmoothMax(float a, float b, float k){
            float m = math.max(k - math.abs(a - b), 0f);
            return math.max(a, b) + m * m * (.25f / k);
        }

        /// <summary>
        ///     The node surface at (x, z) (AD-135): the feature-free mountain <paramref name="m" /> joined to the volcano's cone
        ///     under the soft cap by the graph's smooth maximum, plus its cinder cones; past the crest band, so the crater
        ///     weight is 0. Under the cap the knee leaves it as it is.
        /// </summary>
        public static float NodeSurface(in Feature f, float x, float z, float m){
            float dx = x - f.Centre.x, dz = z - f.Centre.y;
            float cone = VolcanoShapes.ConeHeight(f, dx, dz, math.sqrt(dx * dx + dz * dz), out _);
            float capped = VolcanoShapes.SmoothMin(cone, VolcanoShapes.SoftCap, VolcanoShapes.SoftCapK);
            float s = SmoothMax(m, capped, VolcanoShapes.SoftCapK);
            float add = 0f;
            int cinders = VolcanoShapes.CinderCount(f);
            float* channels = stackalloc float[GraphInputs.Count];
            channels[GraphInputs.Add] = 0f;
            channels[GraphInputs.Weight] = 0f;
            for (int i = 0; i < cinders; i++){
                Feature c = VolcanoShapes.Cinder(f, 0, i, cinders);
                float cx = x - c.Centre.x, cz = z - c.Centre.y, d2 = cx * cx + cz * cz;
                if (d2 >= (float)c.ShapeRadius * c.ShapeRadius) continue;
                VolcanoShapes.CinderCone(c, math.sqrt(d2), channels);
                add = math.max(add, channels[GraphInputs.Add]);
            }

            return s + math.clamp(add, -64f, 64f);
        }

        /// <summary>
        ///     The segments of tube <paramref name="k" /> of volcano <paramref name="f" /> from its <paramref name="nodes" />
        ///     node columns <paramref name="xz" /> and their M <paramref name="m" /> into <paramref name="into" /> (room for
        ///     <paramref name="capacity" />); returns the count written, 0 when the tube is too short. The node y and the
        ///     ends depend only on the record and M, so every chunk builds the same pieces.
        /// </summary>
        public static int Build(in Feature f, int k, float2* xz, float* m, int nodes, int seaLevel, Segment* into, int capacity){
            int roll = RollTube0 + 10 * k;
            float depth = math.lerp(DepthMin, DepthMax, U(f.Hash, roll));
            float a = math.lerp(HalfWidthMin, HalfWidthMax, U(f.Hash, roll + 1)), h = HeightFactor * a + HeightAdd;
            float3* at = stackalloc float3[MaxNodes];
            int kept = 0;
            for (int i = 0; i < nodes; i++){
                if (math.isnan(m[i])) break;
                float s = NodeSurface(f, xz[i].x, xz[i].y, m[i]);
                if (s < seaLevel + SeaMargin || s > MaxSurface) break;
                at[kept++] = new float3(xz[i].x, s, xz[i].y);
            }

            if (kept < MinNodes) return 0;
            // The centre line: the roof `depth` under the node surface, the last nodes climbing to a block over it.
            for (int i = 0; i < kept; i++){
                float s = at[i].y, deep = s - depth - h;
                int fromEnd = kept - 1 - i;
                at[i].y = fromEnd < MouthNodes ? math.lerp(deep, s + 1f, (float)(MouthNodes - fromEnd) / MouthNodes) : deep;
            }

            int count = 0;
            for (int i = 0; i + 1 < kept && count < capacity; i++)
                into[count++] = new Segment{ A = at[i], B = at[i + 1], HalfWidth = a, HalfHeight = h, Kind = Tube };

            // Skylights on hashed nodes between the second node and the mouth.
            int span = kept - MouthNodes - 1 - SkylightFirstNode;
            int lights = (int)(FeatureList.Roll(f.Hash, roll + 2) % (uint)(SkylightMax + 1));
            for (int j = 0; j < lights && span > 0 && count < capacity; j++){
                int node = SkylightFirstNode + (int)(FeatureList.Roll(f.Hash, roll + 3 + j) % (uint)span);
                // None where the lava flow lies or right beside it: the flow would close it.
                float2 off = new float2(at[node].x, at[node].z) - f.Centre;
                float pad = ChannelClear + a + SkylightPad;
                if (f.Activity == VolcanoShapes.Active && VolcanoShapes.OnFlow(f, off.x, off.y, math.length(off), VolcanoDress.TongueReach + pad, out _, out float beside, out float half) &&
                    math.abs(beside) < math.max(half, VolcanoDress.TongueReach) + pad) continue;
                into[count++] = new Segment{ A = at[node], B = at[node], HalfWidth = a + SkylightPad, HalfHeight = h, Kind = Skylight };
            }

            return count;
        }

        /// <summary>
        ///     Every piece of every tube of volcano <paramref name="f" />, with the graph's point evaluation for M (tools, the
        ///     report, tests): the pieces the chunks build.
        /// </summary>
        public static Segment[] OfVolcano(CompiledNoiseGraph graph, in Feature f, uint seed, int seaLevel){
            System.Collections.Generic.List<Segment> list = new();
            float2* xz = stackalloc float2[MaxNodes];
            int2* points = stackalloc int2[MaxNodes];
            Segment* built = stackalloc Segment[MaxNodes + SkylightMax];
            int tubes = Count(f);
            for (int k = 0; k < tubes; k++){
                int nodes = Nodes(f, k, xz, points);
                if (nodes < MinNodes) continue;
                int2[] p = new int2[nodes];
                for (int i = 0; i < nodes; i++) p[i] = points[i];
                float[] m = GraphEvaluator.SamplePoints(graph, seed, p, new[]{ GraphOutputs.SurfaceUnfeatured }, out _);
                int count;
                fixed (float* mp = m) count = Build(f, k, xz, mp, nodes, seaLevel, built, MaxNodes + SkylightMax);
                for (int i = 0; i < count; i++) list.Add(built[i]);
            }

            return list.ToArray();
        }

        /// <summary>
        ///     Whether voxel (x, y, z) (world) lies in one of the <paramref name="count" /> segments, its column's top voxel
        ///     <paramref name="top" />: the tubes' carve (the cave dressing's test, DEC-818).
        /// </summary>
        public static bool Contains(Segment* segments, int count, int x, int y, int z, int top){
            for (int i = 0; i < count; i++)
                if (segments[i].Contains(x, y, z, top))
                    return true;
            return false;
        }
    }
}
