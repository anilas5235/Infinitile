using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>Work of the colour springs (P6e), summed over chunks.</summary>
    public struct ColourSpringWorkCounters{
        /// <summary>Fields with a part or a fringe that reaches a chunk, those parts, and the chunk columns they wrote.</summary>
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
    ///     The geothermal fields' colour springs, terraces and geysers and their dead fringe (§10.18 S4b, DEC-837…848,
    ///     AD-234…239). A field's parts are members listed with it (<see cref="Parts" />): one big spring, 0…2 small ones and
    ///     1…2 geyser cones, each with its own ground samples (<see cref="Finish" />). A spring is a small crater built up
    ///     from the ground (DEC-845): its water and yellow mat at its level, the orange mat one higher, a Travertine rim and
    ///     a flank down to the ground; nothing outside the water and the yellow mat is cut. A spring on a slope may feed a
    ///     fan of terraces through a notch in its rim (DEC-846). P6e (<see cref="Run" />) writes them: every column's target
    ///     is a pure function of the part records and the column (<see cref="Target" />, its four neighbours' for a pool), so
    ///     a spring crosses chunk borders and every chunk writes the same voxels; the only voxels a column reads are its own.
    ///     Arithmetic, square roots, divisions and floors only (W2-ID-02).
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

        /// <summary>The big spring lies within this share of R of the field's centre; every part's crater and terrace inside <see cref="Inside" /> R.</summary>
        public const float CentreOffset = .1f, Inside = .85f;

        /// <summary>
        ///     The rings (AD-235): the water's 1-deep shallows max(<see cref="ShallowMin" />, share · r), the yellow and orange
        ///     mats max(<see cref="RingMin" />, share · r); the water's edge wobbles by ± <see cref="EdgeWobble" /> / 2, the
        ///     orange edge by ± <see cref="Fray" /> per column and by fingers of ± (r · <see cref="FingerShare" /> +
        ///     <see cref="FingerAdd" />) / 2.
        /// </summary>
        public const float ShallowShare = .22f, ShallowMin = 2f, YellowShare = .25f, OrangeShare = .35f, RingMin = 2f, EdgeWobble = 1.2f, Fray = 1.5f,
            FingerShare = .25f, FingerAdd = 2f;

        /// <summary>The bowl: the depth grows by <see cref="DepthSlope" /> per block inward from 2 to 6 + r / 4 (DEC-834: blue from 6 deep).</summary>
        public const float DepthSlope = 1.6f, DepthBase = 6f, DepthShare = .25f;

        /// <summary>
        ///     The crater (DEC-845): a Travertine rim 1…2 wide and 0…2 over the orange crown, then a flank falling one per
        ///     block, Travertine for its first <see cref="FlankTravertineMin" /> … + 2 blocks, Sinter further out. The rim's
        ///     width, height and the flank's Travertine change smoothly round the spring (<see cref="WallScale" />).
        /// </summary>
        public const int FlankTravertineMin = 3;

        public const float WallScale = 3.5f;

        /// <summary>
        ///     The ground samples: <see cref="Samples" /> points on the middle of the orange ring (<see cref="OrangeMid" />). A
        ///     spring whose samples spread more than <see cref="SteepMax" /> is dropped (DEC-848), one whose level lies under
        ///     the sea + <see cref="SeaMargin" /> too.
        /// </summary>
        public const int Samples = 8;

        public const float SteepMax = 10f;
        public const int SeaMargin = 3;

        /// <summary>
        ///     The terraces (DEC-846): down the lowest axis sample when it lies <see cref="TerraceFallMin" /> or more under the
        ///     level, a fan from <see cref="TerraceStart" /> up to <see cref="RunMax" /> long (at least <see cref="RunMin" />)
        ///     inside <see cref="Inside" /> R, half as wide as <see cref="FanHalf" /> + <see cref="FanSpread" /> · the distance;
        ///     bands of <see cref="BandLength" />, each falling with the ground, at most <see cref="BandFallMax" /> a band.
        /// </summary>
        public const int TerraceFallMin = 3, RunMax = 60, RunMin = 8;

        public const float FanHalf = 6f, FanSpread = .6f, FanWobble = 2.5f, BandLength = 8f, BandWobble = 2.8f, BandFallMax = 3f;

        /// <summary>
        ///     The terrace rims: a dam where the band's last <see cref="BandLength" /> − <see cref="DamFrom" /> blocks begin,
        ///     a side rim <see cref="SideRim" /> inside the fan's edge, ribs every <see cref="RibSpacing" /> across,
        ///     <see cref="RibWidth" /> wide and wobbling by ± <see cref="RibWobble" />.
        /// </summary>
        public const float DamFrom = 6.6f, SideRim = 1.3f, RibSpacing = 12f, RibWidth = 1.1f, RibWobble = 2f;

        /// <summary>A pool's floor by its distance to the nearest rim: yellow at the water under 1, turquoise 1 deep under 2.2, 2 deep under 3.5, else 3 deep.</summary>
        public const float PoolYellow = 1f, PoolShallow = 2.2f, PoolMiddle = 3.5f;

        /// <summary>
        ///     The half blocks (DEC-850): past each whole step of a pool's or the crater's floor a ring this wide of the
        ///     step's block as an in-water slab (half a block deeper); the orange mat's inner edge this wide as a slab.
        /// </summary>
        public const float HalfRing = .7f;

        /// <summary>The flank's half steps (DEC-850, DEC-852): of each block it falls, the middle third a stair facing down the flank, the last third a slab.</summary>
        public const float FlankStair = 1f / 3f, FlankSlab = 2f / 3f;

        /// <summary>The geyser cones (DEC-842): 4…6 high, base radius <see cref="GeyserBaseShare" /> × the height, the vent 2 under the base level.</summary>
        public const int GeyserHeightMin = 4, GeyserHeightMax = 6, VentDepth = 2;

        public const float GeyserBaseShare = .8f;

        /// <summary>Voxels of shell under every water voxel and under a cut top, and how far a cut column is built down to the ground.</summary>
        public const int Shell = 2, BuildDown = 12;

        /// <summary>
        ///     The dead fringe round a field's plain (DEC-847): <see cref="FringeShare" /> R wide, at least
        ///     <see cref="FringeMin" /> and at most <see cref="FringeMax" />; bare to <see cref="FringeBare" />, dead plants to
        ///     <see cref="FringeDead" />, then dry grass and the trees coming back.
        /// </summary>
        public const float FringeShare = .3f, FringeMin = 10f, FringeMax = 20f, FringeBare = .35f, FringeDead = .7f;

        /// <summary>The plain's edge: the field's share (<see cref="RelativeShapes.FieldShare" />) plus this share of the tree-line wobble at least <see cref="RelativeShapes.FieldBare" />, as the plain's surface rule has it.</summary>
        public const float FieldEdgeWobble = .05f;

        /// <summary>The fringe's plants: dead grass and dead bushes in the middle zone, dry grass on this share of the outer zone's plant spots.</summary>
        public const float DeadGrassShare = .35f, DeadBushShare = .07f, DryGrassShare = .3f;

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

        public static float Shallow(float r){
            return math.max(ShallowMin, ShallowShare * r);
        }

        public static float Yellow(float r){
            return math.max(RingMin, YellowShare * r);
        }

        public static float Orange(float r){
            return math.max(RingMin, OrangeShare * r);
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

        /// <summary>The ring of the ground samples, the orange mat's middle.</summary>
        public static float OrangeMid(float r){
            return r + .5f * EdgeWobble + Yellow(r) + .5f * Orange(r);
        }

        /// <summary>The farthest a spring's crater (its mats and its rim) reaches from its centre.</summary>
        public static float CraterOuter(float r){
            return RingOuter(r) + 3f;
        }

        /// <summary>The bowl's deepest depth.</summary>
        public static int DepthMax(float r){
            return (int)math.floor(DepthBase + DepthShare * r);
        }

        /// <summary>The ring a geyser's base level is sampled on: one past its cone.</summary>
        public static float GeyserFoot(float baseRadius){
            return baseRadius + 1f;
        }

        /// <summary>A terrace's first band starts this far from the spring's centre, past the crater's rim.</summary>
        public static float TerraceStart(float r){
            return math.floor(RingOuter(r) + Fray + 2f);
        }

        // ------------------------------------------------------------------ parts

        /// <summary>
        ///     The parts of field <paramref name="field" /> (list index <paramref name="fieldIndex" />) into
        ///     <paramref name="parts" /> (room for <see cref="PartsMax" />), from its hash alone: the big spring near the
        ///     centre, the small ones beside it at a third of a turn from each other, their yellow mats just apart from its
        ///     own (the orange ones may merge), the geysers on the plain clear of the springs. A part that does not fit inside
        ///     <see cref="Inside" /> R or meets an earlier one is left out. Their levels, terraces and drops come later
        ///     (<see cref="Finish" />). The count.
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
            if (math.length((float2)bigCentre - centre) + CraterOuter(big) > inside) return 0;
            parts[n++] = Part(field, fieldIndex, PartSpring, n, bigCentre, big, 0f, field.Hash ^ 0x5B1D2C3Eu);

            uint smallRoll = FeatureList.Roll(field.Hash, RollSmall) % 10u;
            int smalls = smallRoll < 3u ? 0 : smallRoll < 7u ? 1 : 2;
            for (int i = 0; i < smalls; i++){
                uint h = FeatureList.Roll(field.Hash, RollSmall + 1 + i);
                float r = math.max(SmallRadiusMin, big * math.lerp(SmallShareMin, SmallShareMax, U(h, 0)));
                float2 d = VolcanoShapes.Turn(field.Dir, i + 1, 3, .7f * U(h, 1) - .35f);
                float dist = RingInner(big) + RingInner(r) + 1f + 2f * U(h, 2);
                int2 c = bigCentre + (int2)math.round(d * dist);
                if (math.length((float2)c - centre) + CraterOuter(r) > inside || Meets(parts, n, c, true, r)) continue;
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
                if (math.length((float2)c - centre) + GeyserFoot(rb) > inside || Meets(parts, n, c, false, rb)) continue;
                parts[n++] = Part(field, fieldIndex, PartGeyser, n, c, rb, height, h);
                placed++;
            }

            return n;
        }

        /// <summary>The reach a part keeps clear round it: a spring's crater, a geyser's sample ring.</summary>
        public static float Keep(in Feature p){
            return p.Variant == PartSpring ? CraterOuter(p.Crater) : GeyserFoot(p.Crater);
        }

        /// <summary>
        ///     The least distance between two parts of a field: two springs keep their water and yellow mats apart
        ///     (<see cref="RingInner" />), a geyser keeps its cone 2 clear of a spring's mats and of another geyser's cone.
        /// </summary>
        public static float Apart(bool springA, float radiusA, bool springB, float radiusB){
            if (springA && springB) return RingInner(radiusA) + RingInner(radiusB) + 1f;
            return (springA ? RingOuter(radiusA) + 1f : GeyserFoot(radiusA) + 2f) + (springB ? RingOuter(radiusB) + 1f : GeyserFoot(radiusB) + 2f);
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
            f.ShapeRadius = (int)math.ceil(Keep(f));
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

        /// <summary>The ground samples a part takes besides its centre: a spring's ring and its four run ends, a geyser's four base samples.</summary>
        public static int SampleCount(in Feature p){
            return p.Variant == PartSpring ? Samples + 4 : 4;
        }

        /// <summary>
        ///     Sample <paramref name="k" />'s column round part <paramref name="p" />: a spring's first <see cref="Samples" />
        ///     on its orange ring's middle, then the ends of its four possible terrace runs (axis k − 8, the run
        ///     <paramref name="runs" />[k − 8] long); a geyser's on its <see cref="GeyserFoot" /> ring along the axes.
        /// </summary>
        public static int2 SamplePoint(in Feature p, int k, int* runs){
            if (p.Variant != PartSpring) return p.Centre + (int2)math.round(SampleDirection(2 * k) * GeyserFoot(p.Crater));
            if (k < Samples) return p.Centre + (int2)math.round(SampleDirection(k) * OrangeMid(p.Crater));
            int axis = k - Samples;
            return p.Centre + (int2)math.round(SampleDirection(2 * axis) * (TerraceStart(p.Crater) + runs[axis]));
        }

        /// <summary>The half-width of a terrace fan at <paramref name="rel" /> blocks past its start, its wobble at most.</summary>
        private static float FanHalfMax(float rel){
            return FanHalf + FanSpread * rel + .5f * FanWobble;
        }

        /// <summary>
        ///     How long spring <paramref name="i" /> of <paramref name="parts" /> (the <paramref name="n" /> parts of field
        ///     <paramref name="field" />) can run a terrace along axis <paramref name="axis" /> (0…3): the longest run up to
        ///     <see cref="RunMax" /> whose fan stays inside <see cref="Inside" /> R and clear of the field's other parts, from
        ///     its notch on; 0 when shorter than <see cref="RunMin" />.
        /// </summary>
        public static int RunLength(in Feature field, Feature* parts, int n, int i, int axis){
            Feature p = parts[i];
            if (p.Variant != PartSpring) return 0;
            float inside = Inside * field.ShapeRadius, s0 = TerraceStart(p.Crater), from = RingInner(p.Crater);
            float2 dir = SampleDirection(2 * axis), side = new(-dir.y, dir.x), c = p.Centre;
            for (int length = RunMax; length >= RunMin; length--){
                float half = FanHalfMax(length), end = s0 + length;
                bool ok = math.length(c + dir * end + side * half - field.Centre) <= inside && math.length(c + dir * end - side * half - field.Centre) <= inside;
                for (int k = 0; k < n && ok; k++){
                    if (k == i) continue;
                    float2 o = (float2)parts[k].Centre - c;
                    float along = math.dot(o, dir), across = math.abs(math.dot(o, side));
                    // The distance from the other part's centre to the run's box: the notch on, the fan to its end.
                    float da = math.max(0f, math.max(from - along, along - end)), db = math.max(0f, across - half);
                    ok = math.sqrt(da * da + db * db) >= Keep(parts[k]) + 2f;
                }

                if (ok) return length;
            }

            return 0;
        }

        /// <summary>
        ///     A part's heights from its centre's base <paramref name="baseY" /> and its <see cref="SampleCount" /> ground
        ///     samples (<see cref="SamplePoint" />, the runs <paramref name="runs" /> long), or a dropped part
        ///     (<see cref="Feature.ShapeRadius" /> 0) without a base or samples. A spring: its water level (<see cref="Feature.Foot" />)
        ///     the floor of its highest ring sample, dropped when the ring spreads more than <see cref="SteepMax" />; its reach
        ///     the crater and the flank down to its lowest sample; a terrace (<see cref="Feature.Dir" /> the axis,
        ///     <see cref="Feature.Notch" /> its length, <see cref="Feature.Depth" /> the ground's fall per block,
        ///     <see cref="Feature.Level" /> the first band's water) down its lowest axis sample when that lies
        ///     <see cref="TerraceFallMin" /> or more under the level. A geyser: its base level the floor of its highest base
        ///     sample. The pass leaves out a part under the sea + <see cref="SeaMargin" /> (<see cref="Live" />).
        /// </summary>
        public static void Finish(ref Feature p, float baseY, float* samples, int* runs){
            p.BaseY = baseY;
            p.Dir = float2.zero;
            p.Notch = 0f;
            p.Depth = 0f;
            p.Level = -1;
            int count = p.Variant == PartSpring ? Samples : 4;
            float lo = float.MaxValue, hi = float.MinValue;
            for (int k = 0; k < count; k++){
                float v = samples[k];
                if (math.isnan(v)) continue;
                lo = math.min(lo, v);
                hi = math.max(hi, v);
            }

            if (math.isnan(baseY) || hi < lo){
                p.ShapeRadius = 0;
                return;
            }

            float level = math.floor(hi);
            p.Foot = level;
            if (p.Variant != PartSpring){
                p.ShapeRadius = (int)math.ceil(GeyserFoot(p.Crater));
                p.Radius = p.ShapeRadius;
                return;
            }

            if (hi - lo > SteepMax){
                p.ShapeRadius = 0;
                return;
            }

            float r = p.Crater;
            p.Top = DepthMax(r);
            // The flank falls one a block from the rim (at most 2 over the crown) to the lowest sample.
            p.ShapeRadius = (int)math.ceil(RingOuter(r) + 3f + (level - math.floor(lo)) + 2f);
            p.Radius = p.ShapeRadius;

            int axis = -1;
            float lowest = float.MaxValue;
            for (int k = 0; k < Samples; k += 2){
                float v = samples[k];
                if (math.isnan(v) || runs[k / 2] < RunMin || v >= lowest) continue;
                lowest = v;
                axis = k / 2;
            }

            if (axis < 0 || level - math.floor(lowest) < TerraceFallMin) return;
            float end = samples[Samples + axis];
            if (math.isnan(end)) return;
            float s0 = TerraceStart(r), length = runs[axis], om = OrangeMid(r);
            float fall = math.max(0f, (lowest - end) / (s0 + length - om));
            if (fall * BandLength > BandFallMax) return;
            p.Dir = SampleDirection(2 * axis);
            p.Notch = length;
            p.Depth = fall;
            p.Level = (short)math.min(level - 1f, math.floor(lowest - fall * (s0 - om)));
            p.ShapeRadius = math.max(p.ShapeRadius, (int)math.ceil(s0 + length) + 1);
            p.Radius = p.ShapeRadius;
        }

        /// <summary>Whether the pass writes part <paramref name="p" />: listed, with a level, and that level <see cref="SeaMargin" /> over the sea.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Live(in Feature p, int sea){
            return p.ShapeRadius > 0 && p.Foot >= sea + SeaMargin;
        }

        /// <summary>The band the terrace's last column can lie in: its run and the band wobble.</summary>
        private static int LastBand(in Feature p){
            return (int)math.floor((p.Notch + BandWobble) / BandLength);
        }

        /// <summary>Band <paramref name="k" />'s water level.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int BandWater(in Feature p, int k){
            return p.Level - (int)math.floor(p.Depth * BandLength * k + .5f);
        }

        /// <summary>Whether spring <paramref name="p" /> runs a terrace: one was found, and its last band's water lies 2 over the sea.</summary>
        public static bool HasTerrace(in Feature p, int sea){
            return p.Notch > 0f && p.Variant == PartSpring && BandWater(p, LastBand(p)) >= sea + 2;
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

        /// <summary>
        ///     What a part wants at a column. The held kinds (water, yellow, notch, lip) win over the others, the nearest
        ///     first (smaller <see cref="Order" />); among the others the highest surface wins.
        /// </summary>
        public struct Target{
            /// <summary>The kind (<see cref="KindWater" /> …).</summary>
            public byte Kind;

            /// <summary>The top solid voxel, and the water's top (0: none) for water, a notch and a pool.</summary>
            public int Top, Water;

            /// <summary>The top voxel's block and the block it is built up with.</summary>
            public ushort Block, Fill;

            /// <summary>A cut kind: the lowest y the shell fills (non-solid voxels from here to the top turn the fill).</summary>
            public int ShellFrom;

            /// <summary>A geyser's vent: the column is open from <see cref="Low" /> up.</summary>
            public int Low;

            public bool Vent;

            /// <summary>A crater's mat or rim on ground over its top: the ground's top voxel takes the block (<see cref="Full" /> for a half).</summary>
            public bool Recolour;

            /// <summary>The top block is a lower slab or a stair: the column holds water beside it only up to <see cref="Top" /> − 1.</summary>
            public bool Half;

            /// <summary>The top block is an in-water slab: the column holds water at <see cref="Top" />.</summary>
            public bool Wet;

            /// <summary>A half's whole block, for recolouring higher ground.</summary>
            public ushort Full;

            public float Order;
        }

        /// <summary>
        ///     The target kinds: the spring's water and yellow mat, the notch's channel and lip (held: cut to the target,
        ///     they win); a terrace pool and dam (cut to the target); a crater's mat, rim and flank and a geyser cone (built
        ///     up, never cut).
        /// </summary>
        public const byte None = 0, KindWater = 1, KindYellow = 2, KindNotch = 3, KindLip = 4, KindPool = 5, KindDam = 6, KindBuild = 7, KindGeyser = 8;

        /// <summary>True for the kinds that win over every other: their water is held by their own spring.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Held(byte kind){
            return kind != None && kind <= KindLip;
        }

        /// <summary>True for the kinds that cut the column down to their target.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Cuts(byte kind){
            return kind != None && kind <= KindDam;
        }

        /// <summary>The target's surface: its water's top or its top (a build's lower bound: the ground may stand higher).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Surface(in Target t){
            return math.max(t.Top, t.Water);
        }

        /// <summary>The highest y at which the target holds water beside it: its surface, one less under a half top.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Holds(in Target t){
            return math.max(t.Half ? t.Top - 1 : t.Top, t.Water);
        }

        /// <summary>True when the target's column holds water: over its top, or in its in-water slab.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasWater(in Target t){
            return t.Water > t.Top || t.Wet;
        }

        /// <summary>
        ///     The column target of world column (x, z) from the <paramref name="count" /> live parts in
        ///     <paramref name="parts" /> (every live part that reaches the column and its four neighbours), with the seal: a
        ///     pool or notch whose water a neighbour's target would not hold turns a dam or lip. A dam's top is a lower slab
        ///     (DEC-850) unless a neighbour's water reaches it. False when no part reaches it.
        /// </summary>
        public static bool TargetOf(Feature* parts, int count, int x, int z, uint seed, int sea, in VolcanoBodyConfig blocks, out Target t){
            if (!Resolve(parts, count, x, z, seed, sea, blocks, out t)) return false;
            bool pool = (t.Kind == KindPool || t.Kind == KindNotch) && HasWater(t);
            if (!pool && t.Kind != KindDam) return true;
            int water = pool ? math.max(t.Water, t.Top) : 0, wet = int.MinValue;
            bool seal = false;
            for (int k = 0; k < 4; k++){
                int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), nz = z + (k == 2 ? 1 : k == 3 ? -1 : 0);
                if (!Resolve(parts, count, nx, nz, seed, sea, blocks, out Target n)){
                    seal |= pool;
                    continue;
                }

                // The seal only raises a surface and a dam's slab only stands where no water reaches it, so the
                // neighbours' unsealed targets decide both exactly.
                seal |= pool && Holds(n) < water;
                if (HasWater(n)) wet = math.max(wet, math.max(n.Water, n.Top));
            }

            if (seal){
                t.Kind = t.Kind == KindPool ? KindDam : KindLip;
                t.Top = t.Kind == KindDam ? water + 1 : water;
                t.Water = 0;
                t.Wet = false;
                t.Block = t.Fill = blocks.Travertine;
                t.ShellFrom = t.Top - Shell;
            }

            if (t.Kind == KindDam && blocks.TravertineSlab != 0 && wet < t.Top){
                t.Block = blocks.TravertineSlab;
                t.Half = true;
            }

            return true;
        }

        /// <summary>The column target before the seal: every part's own targets, the held ones first, then the highest.</summary>
        private static bool Resolve(Feature* parts, int count, int x, int z, uint seed, int sea, in VolcanoBodyConfig blocks, out Target best){
            best = default;
            bool any = false;
            for (int k = 0; k < count; k++){
                ref Feature p = ref parts[k];
                float2 o = new float2(x, z) - p.Centre;
                float d2 = math.dot(o, o), reach = p.ShapeRadius;
                if (d2 >= reach * reach) continue;
                float d = math.sqrt(d2);
                Target t = default;
                if (p.Variant == PartGeyser){
                    if (Geyser(p, d, blocks, ref t)) Consider(ref best, ref any, t);
                    continue;
                }

                bool terrace = HasTerrace(p, sea);
                if (Spring(p, x, z, o, d, seed, terrace, blocks, ref t)) Consider(ref best, ref any, t);
                t = default;
                if (terrace && Terrace(p, x, z, o, d, seed, blocks, ref t)) Consider(ref best, ref any, t);
            }

            return any;
        }

        private static void Consider(ref Target best, ref bool any, in Target t){
            if (!any){
                best = t;
                any = true;
                return;
            }

            bool hb = Held(best.Kind), ht = Held(t.Kind);
            if (hb != ht){
                if (ht) best = t;
                return;
            }

            if (ht){
                if (t.Order < best.Order) best = t;
                return;
            }

            int sb = Surface(best), st = Surface(t);
            if (st > sb || (st == sb && t.Order < best.Order)) best = t;
        }

        /// <summary>Whether column offset <paramref name="o" /> of spring <paramref name="p" /> lies in its notch's lane: ahead on the terrace's axis, 2…3 wide.</summary>
        private static bool InNotch(in Feature p, float2 o){
            float2 side = new(-p.Dir.y, p.Dir.x);
            if (math.dot(o, p.Dir) <= 0f) return false;
            float across = math.dot(o, side);
            float lo = (FeatureList.Roll(p.Hash, 7) & 1u) == 0u ? -1.5f : -.5f;
            return across >= lo && across < 1.5f;
        }

        /// <summary>
        ///     A spring's crater target at distance <paramref name="d" /> (DEC-845): the water bowl and the yellow mat at
        ///     the level (cut), the notch where it runs a terrace, the orange mat one higher, the rim and the flank (built up).
        /// </summary>
        private static bool Spring(in Feature p, int x, int z, float2 o, float d, uint seed, bool terrace, in VolcanoBodyConfig blocks, ref Target t){
            float r = p.Crater;
            int level = (int)p.Foot, crown = level + 1, depthMax = (int)p.Top;
            uint ps = seed ^ p.Hash;
            float2 u = d > 0f ? o / d : new float2(1f, 0f);
            float wobble = Circle(u, 4f, ps, HashSalts.ColourSpring);
            float edge = r + EdgeWobble * wobble;
            t.Order = d / CraterOuter(r);
            t.Fill = blocks.Sinter;
            if (d < edge){
                // Half a block under the yellow mat's edge, then the turquoise shallows, half a block deeper, the bowl.
                float shallow = Shallow(r), bowl = edge - shallow - (blocks.SpringFloorSlabWet != 0 ? HalfRing : 0f);
                t.Kind = KindWater;
                t.Water = level;
                t.ShellFrom = level - depthMax - Shell;
                if (d >= edge - HalfRing && blocks.MatYellowSlabWet != 0){
                    t.Top = level;
                    t.Block = blocks.MatYellowSlabWet;
                    t.Wet = true;
                }
                else if (d >= edge - shallow){
                    t.Top = level - 1;
                    t.Block = blocks.SpringFloor;
                }
                else if (d >= bowl){
                    t.Top = level - 1;
                    t.Block = blocks.SpringFloorSlabWet;
                    t.Wet = true;
                }
                else{
                    t.Top = level - math.min(depthMax, 2 + (int)math.floor(DepthSlope * (bowl - d)));
                    t.Block = blocks.Sinter;
                }

                return true;
            }

            float yellow = edge + Yellow(r) + .8f * wobble;
            if (d < yellow){
                t.Kind = KindYellow;
                t.Top = level;
                t.Block = blocks.MatYellow;
                // The columns next to the water hold it down to the bowl's floor.
                t.ShellFrom = d < r + .5f * EdgeWobble + 2f ? level - depthMax - Shell : level - Shell;
                return true;
            }

            float finger = Circle(u, 10f, ps, HashSalts.ColourSpring + 1u) * Finger(r);
            float orange = yellow + Orange(r) + .5f * Fray * wobble + finger;
            float rim = orange + Fray + 1f + math.floor(2f * (Circle(u, WallScale, ps, HashSalts.ColourSpring + 3u) + .5f));
            bool notch = terrace && InNotch(p, o);
            if (notch && d < rim){
                if (d >= rim - 1f){
                    t.Kind = KindLip;
                    t.Top = level;
                    t.Block = t.Fill = blocks.Travertine;
                    t.ShellFrom = level - Shell;
                    return true;
                }

                t.Kind = KindNotch;
                t.Water = level;
                t.Top = level - 1;
                t.Block = blocks.SpringFloor;
                t.ShellFrom = level - 1 - Shell;
                return true;
            }

            // The rim's height over the crown in half blocks, 0…4 (DEC-850: an odd count ends in a slab).
            int halves = (int)math.floor(.5f + 4f * (Circle(u, WallScale, ps, HashSalts.ColourSpring + 4u) + .5f));
            if (blocks.TravertineSlab == 0) halves &= ~1;
            int rise = halves >> 1;
            t.Kind = KindBuild;
            t.Recolour = true;
            if (d < orange + Fray){
                bool mat = d < orange - Fray || Value(x * .45f, z * .45f, ps, HashSalts.ColourSpring + 2u) > (d - (orange - Fray)) / (2f * Fray);
                if (mat){
                    t.Top = crown;
                    t.Block = t.Full = blocks.MatOrange;
                    if (d < yellow + HalfRing && blocks.MatOrangeSlab != 0){
                        // Half a block up from the yellow mat.
                        t.Block = blocks.MatOrangeSlab;
                        t.Half = true;
                    }

                    return true;
                }
            }

            if (d < rim){
                t.Top = crown + rise;
                t.Block = t.Fill = t.Full = blocks.Travertine;
                if ((halves & 1) != 0){
                    t.Top++;
                    t.Block = blocks.TravertineSlab;
                    t.Half = true;
                }

                return true;
            }

            // The flank: one down a block from the rim's top (under the notch from the level), Travertine near the rim;
            // of each block it falls the middle third a stair facing down the flank, the last third a slab.
            t.Recolour = false;
            float fall = d - rim;
            int steps = (int)math.floor(fall);
            t.Top = (notch ? level - 1 : crown + rise - 1) - steps;
            float travertine = FlankTravertineMin + math.floor(3f * (Circle(u, WallScale, ps, HashSalts.ColourSpring + 5u) + .5f));
            bool near = fall < travertine;
            t.Block = t.Fill = near ? blocks.Travertine : blocks.Sinter;
            float part = fall - steps;
            if (part >= FlankStair){
                ushort half = part < FlankSlab ? blocks.Stairs(near, Front(u)) : (ushort)0;
                if (half == 0) half = near ? blocks.TravertineSlab : blocks.SinterSlab;
                if (half != 0){
                    t.Block = half;
                    t.Half = true;
                }
            }

            return true;
        }

        /// <summary>The side a stair's low step faces for outward direction <paramref name="u" />: the nearer of ±x, ±z.</summary>
        private static int Front(float2 u){
            if (math.abs(u.x) >= math.abs(u.y)) return u.x >= 0f ? VoxelOrientation.FrontPosX : VoxelOrientation.FrontNegX;
            return u.y >= 0f ? VoxelOrientation.FrontPosZ : VoxelOrientation.FrontNegZ;
        }

        /// <summary>
        ///     A spring's terrace target (DEC-846): a fan of bands down its axis, each band's pools at its water level with
        ///     Travertine dams, side rims and ribs; a pool's floor by its distance to the nearest rim.
        /// </summary>
        private static bool Terrace(in Feature p, int x, int z, float2 o, float d, uint seed, in VolcanoBodyConfig blocks, ref Target t){
            float s0 = TerraceStart(p.Crater);
            if (math.dot(o, p.Dir) < s0 - .5f) return false;
            float rel = d - s0;
            if (rel < 0f || rel > p.Notch) return false;
            uint ps = seed ^ p.Hash;
            float half = FanHalf + FanSpread * rel + FanWobble * (Value(x / 6f, z / 6f, ps, HashSalts.ColourSpring + 6u) - .5f);
            float across = math.dot(o, new float2(-p.Dir.y, p.Dir.x)), a = math.abs(across);
            if (a > half) return false;
            float q = (rel + BandWobble * (2f * Value(x / 5f, z / 5f, ps, HashSalts.ColourSpring + 7u) - 1f)) / BandLength;
            int k = (int)math.floor(q);
            float band = (q - k) * BandLength;
            if (k < 0){
                k = 0;
                band = 0f;
            }

            int water = BandWater(p, k);
            float c = (across + RibWobble * (2f * Value(x / 3f, z / 3f, ps, HashSalts.ColourSpring + 8u) - 1f)) / RibSpacing + .5f * k;
            float rib = (c - math.floor(c)) * RibSpacing;
            t.Order = 1f + rel / p.Notch;
            t.Fill = blocks.Travertine;
            if (band >= DamFrom || a > half - SideRim || rib < RibWidth){
                t.Kind = KindDam;
                t.Top = water + 1;
                t.Block = blocks.Travertine;
                t.ShellFrom = t.Top - Shell;
                return true;
            }

            float dr = math.min(math.min(band, DamFrom - band), math.min(half - SideRim - a, math.min(rib - RibWidth, RibSpacing - rib)));
            t.Kind = KindPool;
            t.Water = water;
            // Each whole step of the floor, then a ring of its block as an in-water slab half a block deeper (DEC-850).
            if (dr < PoolYellow){
                t.Top = water;
                t.Block = blocks.MatYellow;
            }
            else if (dr < PoolYellow + HalfRing && blocks.MatYellowSlabWet != 0){
                t.Top = water;
                t.Block = blocks.MatYellowSlabWet;
                t.Wet = true;
            }
            else if (dr < PoolShallow){
                t.Top = water - 1;
                t.Block = blocks.SpringFloor;
            }
            else if (dr < PoolShallow + HalfRing && blocks.SpringFloorSlabWet != 0){
                t.Top = water - 1;
                t.Block = blocks.SpringFloorSlabWet;
                t.Wet = true;
            }
            else if (dr < PoolMiddle){
                t.Top = water - 2;
                t.Block = blocks.Travertine;
            }
            else if (dr < PoolMiddle + HalfRing && blocks.TravertineSlabWet != 0){
                t.Top = water - 2;
                t.Block = blocks.TravertineSlabWet;
                t.Wet = true;
            }
            else{
                t.Top = water - 3;
                t.Block = blocks.Travertine;
            }

            t.ShellFrom = t.Top - Shell;
            return true;
        }

        /// <summary>A geyser's target at distance <paramref name="d" />: the stepped cone on its base level, built down to the ground, and its vent.</summary>
        private static bool Geyser(in Feature p, float d, in VolcanoBodyConfig blocks, ref Target t){
            float rb = p.Crater;
            int height = (int)p.Top, level = (int)p.Foot;
            int up = 0;
            for (int j = 1; j <= height; j++){
                float rj = rb * (1f - (j - 1f) / height);
                if (d * d <= rj * rj + .25f) up = j;
            }

            if (up == 0) return false;
            t.Kind = KindGeyser;
            t.Order = d / rb;
            t.Top = level + up;
            t.Block = t.Fill = blocks.Sinter;
            t.Vent = d < .5f;
            t.Low = level - VentDepth;
            return true;
        }

        // ------------------------------------------------------------------ the fringe

        /// <summary>
        ///     Where world column (x, z) lies in the dead fringe of the fields in <paramref name="list" /> (DEC-847), as a
        ///     share of the fringe's width past the plain's edge (the plain's surface rule: the field's share plus
        ///     <see cref="FieldEdgeWobble" /> × the tree-line <paramref name="wobble" /> at least <see cref="RelativeShapes.FieldBare" />,
        ///     inside R): below 0 on the plain, 0…1 in the fringe, 2 off every field.
        /// </summary>
        public static float Fringe(Feature* list, int count, FeatureTypeDef* types, float x, float z, float wobble){
            float best = 2f;
            for (int i = 0; i < count; i++){
                Feature f = list[i];
                if (f.ShapeRadius <= 0 || IsPart(f) || types[f.Type].Shape != (byte)FeatureShape.Geothermal) continue;
                float R = f.ShapeRadius, width = math.clamp(FringeShare * R, FringeMin, FringeMax);
                float dx = x - f.Centre.x, dz = z - f.Centre.y, d2 = dx * dx + dz * dz, reach = R + width;
                if (d2 >= reach * reach) continue;
                float r = math.sqrt(d2);
                float edge = (RelativeShapes.FieldBare - (1f - r / R + FieldEdgeWobble * wobble)) * R;
                best = math.min(best, math.max(edge, r - R) / width);
            }

            return best;
        }

        /// <summary>The share of trees the fringe keeps at <paramref name="o" /> (<see cref="Fringe" />): none to <see cref="FringeDead" />, then all by its outer edge.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FringeTrees(float o){
            return o >= 1f ? 1f : math.saturate((o - FringeDead) / (1f - FringeDead));
        }

        /// <summary>
        ///     The fringe's own plant at world column (x, z), fringe share <paramref name="o" />: in the middle zone dead
        ///     grass or a dead bush by the column's hash, else 0 (none, or the biome's own plant).
        /// </summary>
        public static ushort FringePlant(in VolcanoBodyConfig blocks, int x, int z, uint seed, float o){
            if (o < FringeBare || o >= FringeDead) return 0;
            float h = Hash.Hash01(x, z, seed, HashSalts.ColourSpring + 11u);
            return h < DeadGrassShare ? blocks.DeadGrass : h < DeadGrassShare + DeadBushShare ? blocks.DeadBush : (ushort)0;
        }

        /// <summary>Whether the outer zone's plant spot at world column (x, z) turns dry grass.</summary>
        public static bool FringeDry(in VolcanoBodyConfig blocks, int x, int z, uint seed, float o){
            return blocks.DryGrass != 0 && o >= FringeDead && o < 1f && Hash.Hash01(x, z, seed, HashSalts.ColourSpring + 12u) < DryGrassShare;
        }

        // ------------------------------------------------------------------ the pass

        private struct Context{
            public ushort* Voxels;
            public byte* Solid;
            public ushort Water;
            public int High;
            public long Written;
        }

        /// <summary>The most parts and fields of fields the pass writes in one chunk.</summary>
        private const int NearMax = 64;

        /// <summary>
        ///     P6e: writes the parts of the chunk's listed fields and their fringe's ground; returns the highest y it wrote a
        ///     voxel at + 1, or <paramref name="airFrom" /> when higher.
        /// </summary>
        public static int Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b, ref ColourSpringWorkCounters counters,
            int airFrom){
            VolcanoBodyConfig blocks = cfg.VolcanoBody;
            if (b.FeatureNodes == 0 || blocks.Sinter == 0 || cfg.WaterVoxel == 0) return airFrom;
            int sea = cfg.WaterLevel;
            Feature* parts = stackalloc Feature[NearMax];
            int count = 0, fields = 0;
            bool fringe = false;
            for (int i = 0; i < b.FeatureCount && count < NearMax; i++){
                Feature f = b.Features[i];
                if (b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Geothermal || f.ShapeRadius <= 0) continue;
                if (!IsPart(f)){
                    // A field's fringe reaches past its R by its width, farther than its parts.
                    float width = math.clamp(FringeShare * f.ShapeRadius, FringeMin, FringeMax);
                    if (!Reaches(f.Centre, (int)math.ceil(f.ShapeRadius + width), origin)) continue;
                    fields++;
                    fringe |= blocks.DirtCoarse != 0;
                    continue;
                }

                // One more for the seal, which reads the neighbours of the chunk's border columns.
                if (Live(f, sea) && Reaches(f.Centre, f.ShapeRadius + 1, origin)) parts[count++] = f;
            }

            if (count == 0 && !fringe) return airFrom;
            counters.Fields += fields;
            counters.Parts += count;
            Context x = new(){ Voxels = (ushort*)voxels.GetUnsafePtr(), Solid = b.Solid, Water = cfg.WaterVoxel, High = math.max(airFrom, 1) };
            int scanFrom = math.min(H - 1, x.High);
            for (int cx = 0; cx < N; cx++)
            for (int cz = 0; cz < N; cz++){
                int wx = origin.x + cx, wz = origin.y + cz;
                if (count > 0 && TargetOf(parts, count, wx, wz, cfg.Seed, sea, blocks, out Target t)){
                    counters.Columns++;
                    Apply(ref x, cx, cz, t, scanFrom);
                    continue;
                }

                if (!fringe) continue;
                float o = Fringe(b.Features, b.FeatureCount, b.FeatureTypes, wx, wz, SurfacePass.TreeLineWobble(cfg.SurfaceRules, ref b, cx, cz));
                if (o < 0f || o >= FringeDead) continue;
                if (Ground(ref x, cx, cz, wx, wz, o, cfg, blocks, scanFrom)) counters.Columns++;
            }

            counters.Voxels += x.Written;
            return math.max(airFrom, x.High);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Reaches(int2 centre, int reach, int2 origin){
            return centre.x + reach >= origin.x && centre.x - reach < origin.x + N && centre.y + reach >= origin.y && centre.y - reach < origin.y + N;
        }

        /// <summary>
        ///     The fringe's ground at fringe share <paramref name="o" /> (DEC-847): a soil top in the bare zone turns coarse
        ///     dirt with Sinter patches that thin out, in the dead zone coarse dirt patches that thin out.
        /// </summary>
        private static bool Ground(ref Context x, int cx, int cz, int wx, int wz, float o, in WorldGenConfig cfg, in VolcanoBodyConfig blocks, int scanFrom){
            int column = (cx * N + cz) * H;
            Tops(ref x, column, scanFrom, out int top, out int ground);
            if (ground < 1 || top != ground || cfg.PlantGroundOf(x.Voxels[column + ground]) != (byte)VoxelConfig.Data.Voxel.VoxelPlantGround.Soil) return false;
            ushort block;
            if (o < FringeBare)
                block = Value(wx / 2f, wz / 2f, cfg.Seed, HashSalts.ColourSpring + 9u) > FringeBare + 1.3f * o ? blocks.Sinter : blocks.DirtCoarse;
            else if (Value(wx / 3.5f, wz / 3.5f, cfg.Seed, HashSalts.ColourSpring + 10u) < .65f - .4f * (o - FringeBare) / (FringeDead - FringeBare))
                block = blocks.DirtCoarse;
            else
                return false;
            Set(ref x, column, ground, block, 1);
            return true;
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
            if (!Cuts(t.Kind)){
                // Built up from the ground, never cut: a target under the ground only colours a mat's or rim's top.
                if (t.Top <= ground){
                    if (t.Recolour) Set(ref x, column, ground, t.Half ? t.Full : t.Block, 1);
                }
                else{
                    for (int y = ground + 1; y < t.Top; y++) Set(ref x, column, y, t.Fill, 1);
                    Set(ref x, column, t.Top, t.Block, 1);
                }

                if (t.Vent)
                    for (int y = math.max(t.Low, 1); y <= math.max(t.Top, math.max(top, ground)); y++)
                        Set(ref x, column, y, 0, 0);
                return;
            }

            int surface = Surface(t);
            // Everything above the target's surface goes: the terrain it is cut into, snow, a stream it dams.
            for (int y = math.max(top, ground); y > surface; y--) Set(ref x, column, y, 0, 0);
            // The shell and the build-up: every non-solid voxel from the shell's bottom to the top turns the fill, built
            // down to lower ground.
            int from = t.ShellFrom, lowest = math.max(1, from - BuildDown);
            while (from > lowest && x.Solid[column + from - 1] != 1) from--;
            for (int y = math.max(1, from); y < t.Top; y++)
                if (x.Solid[column + y] != 1)
                    Set(ref x, column, y, t.Fill, 1);
            if (t.Top - 1 >= 1) Set(ref x, column, t.Top - 1, t.Fill, 1);
            Set(ref x, column, t.Top, t.Block, 1);
            for (int y = t.Top + 1; y <= t.Water; y++) Set(ref x, column, y, x.Water, 0);
        }
    }
}
