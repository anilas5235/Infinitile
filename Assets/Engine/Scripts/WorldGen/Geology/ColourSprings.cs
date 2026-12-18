using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>Work of the colour springs (P6e), summed over chunks.</summary>
    public struct ColourSpringWorkCounters{
        /// <summary>Fields with a part that reaches a chunk, those parts, and the chunk columns they wrote.</summary>
        public long Fields, Parts, Columns;

        /// <summary>Voxels the pass wrote.</summary>
        public long Voxels;

        public void Add(in ColourSpringWorkCounters o){
            Fields += o.Fields;
            Parts += o.Parts;
            Columns += o.Columns;
            Voxels += o.Voxels;
        }

        public override string ToString(){
            return $"springs: fields {Fields}, parts {Parts}, columns {Columns}, voxels {Voxels}";
        }
    }

    /// <summary>
    ///     The geothermal fields' colour springs and geysers (§10.18 S4b, DEC-837…844, AD-234…239). A field's parts are
    ///     members listed with it (<see cref="Parts" />): one big spring, 0…2 small ones and 1…2 geyser cones, each with its
    ///     own base height and eight samples of the ground round it (<see cref="Finish" />). P6e (<see cref="Run" />) writes
    ///     them: every column's target is a pure function of the part records and the column, so a spring crosses chunk
    ///     borders and every chunk writes the same voxels; the only voxels a column reads are its own (its top, to cut or
    ///     build up). Arithmetic, square roots, divisions and floors only (W2-ID-02).
    /// </summary>
    public static unsafe class ColourSprings{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        /// <summary>The part a geothermal row's entry is (its <see cref="Feature.Variant" />): the field, a spring, a geyser.</summary>
        public const byte PartField = 0, PartSpring = 1, PartGeyser = 2;

        /// <summary>The most parts a field lists after it: one big spring, <see cref="SmallMax" /> small ones and <see cref="GeysersMax" /> geysers.</summary>
        public const int SmallMax = 2, GeysersMax = 2, PartsMax = 1 + SmallMax + GeysersMax;

        /// <summary>
        ///     The big spring's water radius (DEC-838): 5…16, growing from the field's smallest R to its largest
        ///     (<see cref="FieldRadiusMin" /> + <see cref="FieldRadiusSpan" />), ± <see cref="RadiusJitter" /> / 2 by the hash.
        /// </summary>
        public const float RadiusMin = 5f, RadiusMax = 16f, FieldRadiusMin = 30f, FieldRadiusSpan = 50f, RadiusJitter = 4f;

        /// <summary>A small spring's radius is this share of the big one's (DEC-839), at least <see cref="SmallRadiusMin" />.</summary>
        public const float SmallShareMin = .4f, SmallShareMax = .6f, SmallRadiusMin = 3f;

        /// <summary>The big spring lies within this share of R of the field's centre; every part's platform inside <see cref="Inside" /> R.</summary>
        public const float CentreOffset = .1f, Inside = .85f;

        /// <summary>
        ///     The rings (AD-235): the 1-deep rim max(<see cref="RimMin" />, share · r), the yellow and orange mats max(
        ///     <see cref="RingMin" />, share · r), the apron max(<see cref="ApronMin" />, share · r); the water's edge wobbles by
        ///     ± <see cref="EdgeWobble" /> / 2, the orange edge by ± <see cref="Fray" /> per column and by fingers of ± (r ·
        ///     <see cref="FingerShare" /> + <see cref="FingerAdd" />) / 2.
        /// </summary>
        public const float RimShare = .22f, RimMin = 2f, YellowShare = .25f, OrangeShare = .35f, RingMin = 2f, ApronShare = .4f, ApronMin = 3f,
            EdgeWobble = 1.2f, Fray = 1.5f, FingerShare = .25f, FingerAdd = 2f;

        /// <summary>The bowl: the depth grows by <see cref="DepthSlope" /> per block inward from 2 to 6 + r / 4 (DEC-834: blue from 6 deep).</summary>
        public const float DepthSlope = 1.6f, DepthBase = 6f, DepthShare = .25f;

        /// <summary>The ground round a platform is blended over this many blocks (DEC-844); a geyser's over <see cref="GeyserBlend" />.</summary>
        public const float Blend = 6f, GeyserBlend = 4f;

        /// <summary>
        ///     The ground samples: <see cref="Samples" /> points on a ring <see cref="SampleOut" /> past the blend. A spring whose
        ///     samples spread more than <see cref="SteepMax" /> is dropped, one whose base lies under the sea + <see cref="SeaMargin" /> too.
        /// </summary>
        public const int Samples = 8;

        public const float SampleOut = 4f, SteepMax = 16f;
        public const int SeaMargin = 3;

        /// <summary>
        ///     The terraces (DEC-841, AD-236): where an axis sample lies <see cref="TerraceFallMin" /> or more under the
        ///     platform, n = clamp(fall / 2, 2, 5) steps of <see cref="StepLength" /> (a 3-long pool and its lip), each
        ///     clamp(fall / (n + 1), 1, 3) under the last.
        /// </summary>
        public const int TerraceFallMin = 3, StepsMin = 2, StepsMax = 5, StepLength = 4, DropMax = 3;

        /// <summary>The geyser cones (DEC-842): 4…6 high, base radius <see cref="GeyserBaseShare" /> × the height, the vent 2 under the platform.</summary>
        public const int GeyserHeightMin = 4, GeyserHeightMax = 6, VentDepth = 2;

        public const float GeyserBaseShare = .8f;

        /// <summary>Voxels of Sinter under every water voxel and under a platform's top, and how far a lip or pool is built down to the ground.</summary>
        public const int Shell = 2, PlatformShell = 3, BuildDown = 12;

        /// <summary>Roll indices of the field's hash for its parts (the list's rolls end at 39, the relatives' at 69).</summary>
        private const int RollBig = 80, RollSmall = 84, RollGeyser = 92;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float U(uint hash, int roll){
            return (FeatureList.Roll(hash, roll) & 0xFFFFFF) / 16777216f;
        }

        /// <summary>True for a field's spring or geyser (not the field).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsPart(in Feature f){
            return f.Variant != PartField;
        }

        // ------------------------------------------------------------------ sizes

        public static float Rim(float r){
            return math.max(RimMin, RimShare * r);
        }

        public static float Yellow(float r){
            return math.max(RingMin, YellowShare * r);
        }

        public static float Orange(float r){
            return math.max(RingMin, OrangeShare * r);
        }

        public static float Apron(float r){
            return math.max(ApronMin, ApronShare * r);
        }

        public static float Finger(float r){
            return FingerShare * r + FingerAdd;
        }

        /// <summary>The farthest a spring's water and yellow mat reach from its centre: two springs of a field keep these apart, so their orange mats may merge.</summary>
        public static float RingInner(float r){
            return r + .5f * EdgeWobble + Yellow(r) + .4f;
        }

        /// <summary>The farthest a spring's mats reach from its centre.</summary>
        public static float RingOuter(float r){
            return r + .5f * EdgeWobble + Yellow(r) + Orange(r) + .75f + .5f * Finger(r) + Fray;
        }

        /// <summary>The platform's radius: the mats and the apron, all at the platform's level.</summary>
        public static float Platform(float r){
            return RingOuter(r) + Apron(r);
        }

        /// <summary>The bowl's deepest depth.</summary>
        public static int DepthMax(float r){
            return (int)math.floor(DepthBase + DepthShare * r);
        }

        /// <summary>A geyser's platform radius.</summary>
        public static float GeyserPlatform(float baseRadius){
            return baseRadius + 1f;
        }

        // ------------------------------------------------------------------ parts

        /// <summary>
        ///     The parts of field <paramref name="field" /> (list index <paramref name="fieldIndex" />) into
        ///     <paramref name="parts" /> (room for <see cref="PartsMax" />), from its hash alone: the big spring near the
        ///     centre, the small ones beside it at a third of a turn from each other, their yellow mats just apart from its
        ///     own (the orange ones may merge; they stand on the big one's level, see <see cref="Finish" />), the geysers on
        ///     the plain clear of the springs. A part that does not fit inside <see cref="Inside" /> R or meets an earlier one
        ///     is left out. Their base heights, terraces and drops come later (<see cref="Finish" />). The count.
        /// </summary>
        public static int Parts(in Feature field, int fieldIndex, Feature* parts){
            if (field.ShapeRadius <= 0) return 0;
            float fieldR = field.ShapeRadius, inside = Inside * fieldR;
            float2 centre = field.Centre;
            float big = math.clamp(RadiusMin + (RadiusMax - RadiusMin) * (fieldR - FieldRadiusMin) / FieldRadiusSpan + RadiusJitter * (U(field.Hash, RollBig) - .5f),
                RadiusMin, RadiusMax);
            float2 offset = VolcanoShapes.Turn(field.Dir, 0, 3, U(field.Hash, RollBig + 1) - .5f) * (CentreOffset * fieldR * U(field.Hash, RollBig + 2));
            int n = 0;
            int2 bigCentre = field.Centre + (int2)math.round(offset);
            if (math.length((float2)bigCentre - centre) + Platform(big) > inside) return 0;
            parts[n++] = Part(field, fieldIndex, PartSpring, n, bigCentre, big, 0f, field.Hash ^ 0x5B1D2C3Eu);

            uint smallRoll = FeatureList.Roll(field.Hash, RollSmall) % 10u;
            int smalls = smallRoll < 3u ? 0 : smallRoll < 7u ? 1 : 2;
            for (int i = 0; i < smalls; i++){
                uint h = FeatureList.Roll(field.Hash, RollSmall + 1 + i);
                float r = math.max(SmallRadiusMin, big * math.lerp(SmallShareMin, SmallShareMax, U(h, 0)));
                float2 d = VolcanoShapes.Turn(field.Dir, i + 1, 3, .7f * U(h, 1) - .35f);
                float dist = RingInner(big) + RingInner(r) + 1f + 2f * U(h, 2);
                int2 c = bigCentre + (int2)math.round(d * dist);
                if (math.length((float2)c - centre) + Platform(r) > inside || Meets(parts, n, c, true, r)) continue;
                parts[n++] = Part(field, fieldIndex, PartSpring, n, c, r, 0f, h);
            }

            int geysers = FeatureList.Roll(field.Hash, RollGeyser) % 10u < 4u ? 2 : 1;
            for (int i = 0, placed = 0; i < 6 && placed < geysers; i++){
                uint h = FeatureList.Roll(field.Hash, RollGeyser + 1 + i);
                int height = GeyserHeightMin + (int)(FeatureList.Roll(h, 0) % (uint)(GeyserHeightMax - GeyserHeightMin + 1));
                float rb = GeyserBaseShare * height;
                float2 d = VolcanoShapes.Turn(field.Dir, i, 6, .7f * U(h, 1) - .35f);
                float dist = math.lerp(.3f, .75f, U(h, 2)) * fieldR;
                int2 c = field.Centre + (int2)math.round(d * dist);
                if (math.length((float2)c - centre) + GeyserPlatform(rb) + GeyserBlend > inside || Meets(parts, n, c, false, rb)) continue;
                parts[n++] = Part(field, fieldIndex, PartGeyser, n, c, rb, height, h);
                placed++;
            }

            return n;
        }

        /// <summary>The reach a part keeps clear round it: a spring's platform, a geyser's platform and blend.</summary>
        public static float Keep(in Feature p){
            return p.Variant == PartSpring ? Platform(p.Crater) : GeyserPlatform(p.Crater) + GeyserBlend;
        }

        /// <summary>
        ///     The least distance between two parts of a field: two springs keep their water and yellow mats apart
        ///     (<see cref="RingInner" />), a geyser keeps its platform 2 clear of a spring's mats and of another geyser's platform.
        /// </summary>
        public static float Apart(bool springA, float radiusA, bool springB, float radiusB){
            if (springA && springB) return RingInner(radiusA) + RingInner(radiusB) + 1f;
            return (springA ? RingOuter(radiusA) + 1f : GeyserPlatform(radiusA) + 2f) + (springB ? RingOuter(radiusB) + 1f : GeyserPlatform(radiusB) + 2f);
        }

        /// <summary>Whether a part at <paramref name="c" /> (a spring or a geyser of <paramref name="radius" />) comes nearer than <see cref="Apart" /> to one of the first <paramref name="n" /> parts.</summary>
        private static bool Meets(Feature* parts, int n, int2 c, bool spring, float radius){
            for (int k = 0; k < n; k++)
                if (math.length((float2)(c - parts[k].Centre)) < Apart(parts[k].Variant == PartSpring, parts[k].Crater, spring, radius))
                    return true;
            return false;
        }

        private static Feature Part(in Feature field, int fieldIndex, byte part, int member, int2 centre, float radius, float height, uint hash){
            Feature f = new(){
                Type = field.Type, Centre = centre, Hash = hash, Variant = part, Member = (byte)member, Parent = (short)fieldIndex, Crater = radius,
                Top = height, Level = -1, BaseY = float.NaN
            };
            f.ShapeRadius = (int)math.ceil(part == PartSpring ? Platform(radius) + Blend : GeyserPlatform(radius) + GeyserBlend);
            f.Radius = f.ShapeRadius;
            return f;
        }

        /// <summary>The unit direction of ground sample <paramref name="k" /> (0…7, every eighth of a turn; the even ones are the axes).</summary>
        public static float2 SampleDirection(int k){
            const float s = .70710677f;
            switch (k & 7){
                case 0: return new float2(1f, 0f);
                case 1: return new float2(s, s);
                case 2: return new float2(0f, 1f);
                case 3: return new float2(-s, s);
                case 4: return new float2(-1f, 0f);
                case 5: return new float2(-s, -s);
                case 6: return new float2(0f, -1f);
                default: return new float2(s, -s);
            }
        }

        /// <summary>Sample <paramref name="k" />'s column round part <paramref name="p" /> (a spring's: past its blend; a geyser has none).</summary>
        public static int2 SamplePoint(in Feature p, int k){
            return p.Centre + (int2)math.round(SampleDirection(k) * (Platform(p.Crater) + Blend + SampleOut));
        }

        /// <summary>
        ///     A part's heights from its base <paramref name="baseY" /> (a small spring gets the big one's, NaN when that one
        ///     is dropped, so a field's springs share one level and their merged mats hold the water) and, for a spring, its <see cref="Samples" /> ground
        ///     samples: the platform's level (<see cref="Feature.Foot" />), or a dropped part (<see cref="Feature.ShapeRadius" /> 0)
        ///     without a base or (a spring) too steep; the pass leaves out a part under the sea + <see cref="SeaMargin" /> and a
        ///     terrace whose last pool would not lie 2 over the sea (<see cref="Live" />); a spring's terrace (<see cref="Feature.Dir" /> an axis,
        ///     <see cref="Feature.Notch" /> its steps, <see cref="Feature.Depth" /> its drop per step). The terraces of the
        ///     field's springs are checked against its other parts and its plain afterwards (<see cref="ClearTerraces" />).
        /// </summary>
        public static void Finish(ref Feature p, float baseY, float* samples){
            p.BaseY = baseY;
            if (math.isnan(baseY)){
                p.ShapeRadius = 0;
                return;
            }

            float level = math.floor(baseY);
            p.Foot = level;
            p.Dir = float2.zero;
            p.Notch = 0f;
            p.Depth = 0f;
            if (p.Variant != PartSpring) return;
            p.Top = DepthMax(p.Crater);
            float lo = float.MaxValue, hi = float.MinValue, lowest = float.MaxValue;
            int axis = -1;
            for (int k = 0; k < Samples; k++){
                float v = samples[k];
                if (math.isnan(v)) continue;
                lo = math.min(lo, v);
                hi = math.max(hi, v);
                if ((k & 1) == 0 && v < lowest){
                    lowest = v;
                    axis = k;
                }
            }

            if (hi > lo && hi - lo > SteepMax){
                p.ShapeRadius = 0;
                return;
            }

            if (axis < 0) return;
            int fall = (int)(level - math.floor(lowest));
            if (fall < TerraceFallMin) return;
            int steps = math.clamp(fall / 2, StepsMin, StepsMax);
            int drop = math.clamp(fall / (steps + 1), 1, DropMax);
            p.Dir = SampleDirection(axis);
            p.Notch = steps;
            p.Depth = drop;
            int reach = TerraceStart(p) + StepLength * steps + 2;
            p.ShapeRadius = math.max(p.ShapeRadius, reach + 4);
            p.Radius = p.ShapeRadius;
        }

        /// <summary>Drops the terraces of the field's parts that leave <see cref="Inside" /> R or come near another part.</summary>
        public static void ClearTerraces(in Feature field, Feature* parts, int n){
            float inside = Inside * field.ShapeRadius;
            for (int i = 0; i < n; i++){
                ref Feature p = ref parts[i];
                if (p.ShapeRadius <= 0 || p.Notch <= 0f) continue;
                int2 dir = (int2)p.Dir;
                int2 side = new(-dir.y, dir.x);
                int start = TerraceStart(p), end = start + StepLength * (int)p.Notch;
                bool ok = true;
                // The run's four corners inside the plain, and the run clear of every other live part.
                for (int c = 0; c < 4 && ok; c++){
                    int2 q = p.Centre + dir * (c < 2 ? start : end) + side * ((c & 1) == 0 ? -4 : 4);
                    ok = math.length((float2)(q - field.Centre)) <= inside;
                }

                for (int k = 0; k < n && ok; k++){
                    if (k == i || parts[k].ShapeRadius <= 0) continue;
                    float2 o = parts[k].Centre - p.Centre;
                    float along = math.clamp(math.dot(o, (float2)dir), start, end);
                    float2 nearest = (float2)dir * along;
                    ok = math.length(o - nearest) >= Keep(parts[k]) + 4f;
                }

                if (ok) continue;
                p.Dir = float2.zero;
                p.Notch = 0f;
                p.Depth = 0f;
                p.ShapeRadius = (int)math.ceil(Platform(p.Crater) + Blend);
                p.Radius = p.ShapeRadius;
            }
        }

        /// <summary>Whether the pass writes part <paramref name="p" />: listed, with a base, and its platform <see cref="SeaMargin" /> over the sea.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Live(in Feature p, int sea){
            return p.ShapeRadius > 0 && p.Foot >= sea + SeaMargin;
        }

        /// <summary>The terrace's first step starts this far from the spring's centre along its axis, on the platform's edge.</summary>
        public static int TerraceStart(in Feature p){
            return (int)math.floor(Platform(p.Crater));
        }

        // ------------------------------------------------------------------ noise

        /// <summary>A smooth value noise in [0, 1) at (x, z) over the integer lattice, hashed from the seed and salt.</summary>
        private static float Value(float x, float z, uint seed, uint salt){
            float fx = math.floor(x), fz = math.floor(z);
            int ix = (int)fx, iz = (int)fz;
            float tx = x - fx, tz = z - fz;
            tx = tx * tx * (3f - 2f * tx);
            tz = tz * tz * (3f - 2f * tz);
            float a = Hash.Hash01(ix, iz, seed, salt), b = Hash.Hash01(ix + 1, iz, seed, salt);
            float c = Hash.Hash01(ix, iz + 1, seed, salt), d = Hash.Hash01(ix + 1, iz + 1, seed, salt);
            return math.lerp(math.lerp(a, b, tx), math.lerp(c, d, tx), tz);
        }

        /// <summary>The value noise on the unit circle at direction <paramref name="u" />, scaled by <paramref name="scale" />: a calm wobble round a centre, no angle.</summary>
        private static float Circle(float2 u, float scale, uint seed, uint salt){
            return Value(u.x * scale + 64f, u.y * scale + 64f, seed, salt) - .5f;
        }

        // ------------------------------------------------------------------ the column targets

        /// <summary>What a part wants at a column; the smaller <see cref="Order" /> wins.</summary>
        public struct Target{
            /// <summary>The kind: none, water, terrace pool, terrace lip, geyser, ring top, blend.</summary>
            public byte Kind;

            /// <summary>The top solid voxel (water: the floor), and the water's top (the level) for water and pools.</summary>
            public int Top, Water;

            /// <summary>The top voxel's block (0: the column's own for a blend).</summary>
            public ushort Block;

            /// <summary>The lowest y the shell fills (non-solid voxels from here to the top turn Sinter).</summary>
            public int ShellFrom;

            /// <summary>A geyser's cone: solid up to here; the vent column stays open from the platform − 2.</summary>
            public int Cone;

            public bool Vent;
            public float Order;
        }

        public const byte None = 0, KindWater = 1, KindPool = 2, KindLip = 3, KindGeyser = 4, KindRing = 5, KindBlend = 6;

        /// <summary>Part <paramref name="p" />'s target at world column (x, z); false when the column is outside its reach.</summary>
        public static bool TargetAt(in Feature p, int x, int z, uint seed, int sea, in VolcanoBodyConfig blocks, out Target t){
            t = default;
            float2 o = new float2(x, z) - p.Centre;
            float d2 = math.dot(o, o), reach = p.ShapeRadius;
            if (!Live(p, sea) || d2 >= reach * reach) return false;
            float d = math.sqrt(d2);
            int level = (int)p.Foot;
            if (p.Variant == PartGeyser) return Geyser(p, d, level, blocks, ref t);
            if (p.Notch > 0f && p.Foot - p.Notch * p.Depth >= sea + 2 && Terrace(p, x, z, level, blocks, ref t)) return true;
            float r = p.Crater;
            float platform = Platform(r);
            if (d >= platform){
                float s = (d - platform) / Blend;
                if (s >= 1f) return false;
                t.Kind = KindBlend;
                t.Order = KindBlend + s;
                t.Top = level;
                // The share of the platform's level in the blend, a smoothstep from 1 at the platform to 0 outside.
                t.Cone = (int)math.floor(1000f * (1f - s * s * (3f - 2f * s)));
                return true;
            }

            uint ps = seed ^ p.Hash;
            float2 u = d > 0f ? o / d : new float2(1f, 0f);
            float wobble = Circle(u, 4f, ps, HashSalts.ColourSpring);
            float edge = r + EdgeWobble * wobble;
            float rim = Rim(r);
            int depthMax = DepthMax(r);
            t.Order = d / platform;
            t.ShellFrom = level - PlatformShell;
            if (d < edge){
                t.Kind = KindWater;
                t.Order += KindWater;
                t.Water = level;
                int depth = d >= edge - rim ? 1 : math.min(depthMax, 2 + (int)math.floor(DepthSlope * (edge - rim - d)));
                t.Top = level - depth;
                t.Block = depth == 1 ? blocks.SpringFloor : blocks.Sinter;
                t.ShellFrom = level - depthMax - Shell;
                return true;
            }

            t.Kind = KindRing;
            t.Order += KindRing;
            t.Top = level;
            // The columns next to the water hold it down to the bowl's floor.
            if (d < r + .5f * EdgeWobble + 2f) t.ShellFrom = level - depthMax - Shell;
            float yellow = edge + Yellow(r) + .8f * wobble;
            if (d < yellow){
                t.Block = blocks.MatYellow;
                return true;
            }

            float finger = Circle(u, 10f, ps, HashSalts.ColourSpring + 1u) * Finger(r);
            float orange = yellow + Orange(r) + .5f * Fray * wobble + finger;
            if (d < orange - Fray){
                t.Block = blocks.MatOrange;
                return true;
            }

            if (d < orange + Fray){
                float fray = Value(x * .45f, z * .45f, ps, HashSalts.ColourSpring + 2u);
                t.Block = fray > (d - (orange - Fray)) / (2f * Fray) ? blocks.MatOrange : blocks.Sinter;
                return true;
            }

            t.Block = blocks.Sinter;
            return true;
        }

        /// <summary>The terrace run's target at (x, z), when it holds the column.</summary>
        private static bool Terrace(in Feature p, int x, int z, int level, in VolcanoBodyConfig blocks, ref Target t){
            int2 dir = (int2)p.Dir, side = new(-dir.y, dir.x);
            int2 o = new int2(x, z) - p.Centre;
            int along = o.x * dir.x + o.y * dir.y - TerraceStart(p), across = o.x * side.x + o.y * side.y;
            int steps = (int)p.Notch, drop = (int)p.Depth;
            if (along < 0 || along >= StepLength * steps) return false;
            int k = along / StepLength, local = along - k * StepLength;
            int half = math.max(1, 2 - k / 2);
            int a = math.abs(across);
            if (a > half + 1) return false;
            int pool = level - (k + 1) * drop;
            bool lip = local == StepLength - 1 || a == half + 1;
            t.Order = KindPool + (float)along / (StepLength * steps);
            if (lip){
                t.Kind = KindLip;
                t.Top = pool;
                t.Block = blocks.Sinter;
                t.ShellFrom = pool - Shell;
                return true;
            }

            t.Kind = KindPool;
            t.Water = pool;
            t.Top = pool - 1;
            t.Block = k == 0 ? blocks.SpringFloor : k == steps - 1 ? blocks.MatOrange : blocks.MatYellow;
            t.ShellFrom = pool - 1 - Shell;
            return true;
        }

        /// <summary>A geyser's target at distance <paramref name="d" />: the stepped cone, its vent, its platform and its blend.</summary>
        private static bool Geyser(in Feature p, float d, int level, in VolcanoBodyConfig blocks, ref Target t){
            float rb = p.Crater, platform = GeyserPlatform(rb);
            int height = (int)p.Top;
            if (d >= platform){
                float s = (d - platform) / GeyserBlend;
                if (s >= 1f) return false;
                t.Kind = KindBlend;
                t.Order = KindBlend + s;
                t.Top = level;
                t.Cone = (int)math.floor(1000f * (1f - s * s * (3f - 2f * s)));
                return true;
            }

            t.Kind = KindGeyser;
            t.Order = KindGeyser + d / platform;
            t.Top = level;
            t.Block = blocks.Sinter;
            t.ShellFrom = level - PlatformShell;
            int up = 0;
            for (int j = 1; j <= height; j++){
                float rj = rb * (1f - (j - 1f) / height);
                if (d * d <= rj * rj + .25f) up = j;
            }

            t.Cone = level + up;
            t.Vent = d < .5f;
            return true;
        }

        // ------------------------------------------------------------------ the pass

        private struct Context{
            public ushort* Voxels;
            public byte* Solid;
            public ushort Water, Sinter;
            public int High;
            public long Written;
        }

        /// <summary>
        ///     P6e: writes the parts of the chunk's listed fields; returns the highest y it wrote a voxel at + 1, or
        ///     <paramref name="airFrom" /> when higher.
        /// </summary>
        public static int Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b, ref ColourSpringWorkCounters counters,
            int airFrom){
            VolcanoBodyConfig blocks = cfg.VolcanoBody;
            if (b.FeatureNodes == 0 || blocks.Sinter == 0 || cfg.WaterVoxel == 0) return airFrom;
            int sea = cfg.WaterLevel;
            int* near = stackalloc int[64];
            int count = 0;
            long fields = 0;
            int lastParent = -1;
            for (int i = 0; i < b.FeatureCount && count < 64; i++){
                Feature f = b.Features[i];
                if (b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Geothermal || !IsPart(f) || !Live(f, sea)) continue;
                int reach = f.ShapeRadius;
                if (f.Centre.x + reach < origin.x || f.Centre.x - reach >= origin.x + N || f.Centre.y + reach < origin.y || f.Centre.y - reach >= origin.y + N)
                    continue;
                near[count++] = i;
                if (f.Parent != lastParent) fields++;
                lastParent = f.Parent;
            }

            if (count == 0) return airFrom;
            counters.Fields += fields;
            counters.Parts += count;
            Context x = new(){
                Voxels = (ushort*)voxels.GetUnsafePtr(), Solid = b.Solid, Water = cfg.WaterVoxel, Sinter = blocks.Sinter, High = math.max(airFrom, 1)
            };
            int scanFrom = math.min(H - 1, x.High);
            for (int cx = 0; cx < N; cx++)
            for (int cz = 0; cz < N; cz++){
                Target best = default;
                bool any = false;
                for (int k = 0; k < count; k++){
                    if (!TargetAt(b.Features[near[k]], origin.x + cx, origin.y + cz, cfg.Seed, sea, blocks, out Target t)) continue;
                    if (any && t.Order >= best.Order) continue;
                    best = t;
                    any = true;
                }

                if (!any) continue;
                counters.Columns++;
                Apply(ref x, cx, cz, best, scanFrom);
            }

            counters.Voxels += x.Written;
            return math.max(airFrom, x.High);
        }

        private static void Set(ref Context x, int column, int y, ushort voxel, byte solid){
            if (y < 1 || y >= H) return;
            int i = column + y;
            if (x.Voxels[i] == voxel && x.Solid[i] == solid) return;
            x.Voxels[i] = voxel;
            x.Solid[i] = solid;
            x.Written++;
            if (voxel != 0) x.High = math.max(x.High, y + 1);
        }

        /// <summary>The column's highest non-air voxel, and its highest solid voxel (−1 when none).</summary>
        private static void Tops(ref Context x, int column, int from, out int top, out int solid){
            top = solid = -1;
            for (int y = from; y > 0; y--){
                if (x.Voxels[column + y] == 0) continue;
                if (top < 0) top = y;
                if (x.Solid[column + y] == 1){
                    solid = y;
                    return;
                }
            }
        }

        private static void Apply(ref Context x, int cx, int cz, in Target t, int scanFrom){
            int column = (cx * N + cz) * H;
            Tops(ref x, column, scanFrom, out int top, out int ground);
            if (ground < 1) return;
            if (t.Kind == KindBlend){
                // The column's own top blended toward the platform; a column under a fluid or a snow layer keeps its ground.
                if (top != ground) return;
                int want = (int)math.floor(ground + (t.Top - ground) * (t.Cone / 1000f) + .5f);
                Move(ref x, column, ground, want);
                return;
            }

            int surface = t.Kind == KindGeyser ? math.max(t.Top, t.Cone) : t.Kind == KindWater || t.Kind == KindPool ? t.Water : t.Top;
            // Everything above the part's surface goes: the terrain it is cut into, snow, a stream it dams.
            for (int y = math.max(top, ground); y > surface; y--) Set(ref x, column, y, 0, 0);
            // The shell and the build-up: every non-solid voxel from the shell's bottom to the top turns Sinter; a lip or pool
            // standing over lower ground is built down to it.
            int from = t.ShellFrom;
            if (t.Kind == KindLip || t.Kind == KindPool || t.Kind == KindGeyser || t.Kind == KindRing){
                int lowest = math.max(1, from - BuildDown);
                while (from > lowest && x.Solid[column + from - 1] != 1) from--;
            }

            for (int y = math.max(1, from); y < t.Top; y++)
                if (x.Solid[column + y] != 1)
                    Set(ref x, column, y, x.Sinter, 1);
            if (t.Top - 1 >= 1 && t.Kind != KindGeyser) Set(ref x, column, t.Top - 1, x.Sinter, 1);
            Set(ref x, column, t.Top, t.Block, 1);
            switch (t.Kind){
                case KindWater:
                case KindPool:
                    for (int y = t.Top + 1; y <= t.Water; y++) Set(ref x, column, y, x.Water, 0);
                    break;
                case KindGeyser:
                    for (int y = t.Top + 1; y <= t.Cone; y++) Set(ref x, column, y, x.Sinter, 1);
                    if (t.Vent)
                        for (int y = t.Top - VentDepth; y <= t.Cone; y++)
                            Set(ref x, column, y, 0, 0);
                    break;
            }
        }

        /// <summary>Moves the column's top three voxels from <paramref name="ground" /> to <paramref name="want" />: cut down, or built up with its third.</summary>
        private static void Move(ref Context x, int column, int ground, int want){
            if (want == ground || ground < 3 || want < 3 || want >= H - 1) return;
            ushort a = x.Voxels[column + ground], b = x.Voxels[column + ground - 1], c = x.Voxels[column + ground - 2];
            byte sa = x.Solid[column + ground], sb = x.Solid[column + ground - 1], sc = x.Solid[column + ground - 2];
            if (want < ground)
                for (int y = ground; y > want; y--)
                    Set(ref x, column, y, 0, 0);
            else
                for (int y = ground + 1; y <= want - 3; y++)
                    Set(ref x, column, y, c, sc);
            Set(ref x, column, want, a, sa);
            Set(ref x, column, want - 1, b, sb);
            Set(ref x, column, want - 2, c, sc);
        }
    }
}
