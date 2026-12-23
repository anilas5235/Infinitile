using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The land volcano's shape (§10.18): its record fields from the hash and the base height, the channels it draws
    ///     at a column, its cinder cones and its lake. Every height is in the pre-knee coordinate S. Arithmetic, square
    ///     roots and divisions only (W2-ID-02), so every chunk and every tool computes the same bits.
    ///     <para>
    ///         The cone: the crest T = BaseY + rise (≤ 320, DEC-545) on a ring <see cref="Band" /> wide round the crater,
    ///         a concave flank down to the foot F at the shape radius R, then a skirt that keeps falling to the list
    ///         radius, where the cone is far under the ground. F lies under the unfeatured ground on a ring at R
    ///         (<see cref="FootSamples" /> reads), so the flank meets the mountains round it inside R and never stands on a
    ///         pedestal. The crater bowl rises from its floor to the crest; one notch along the feature's direction lowers
    ///         the crest and fades down the flank. The crest never lies under T − notch, so a lake at that height − 2 is held
    ///         by the rim the graph builds (AD-189).
    ///     </para>
    /// </summary>
    public static class VolcanoShapes{
        /// <summary>The one variant (<see cref="Feature.Variant" />): every land volcano is a stratovolcano (DEC-561).</summary>
        public const byte Strato = 0;

        /// <summary>The activities (<see cref="Feature.Activity" />, the row's activity weights in this order); the channel holds activity + 1.</summary>
        public const byte Extinct = 0, Dormant = 1, Active = 2;

        /// <summary>The crest's highest value in S: base + rise ≤ 320 (DEC-545); the graph's soft cap toward 330 then rounds it by about a block.</summary>
        public const float Cap = 320f;

        /// <summary>The graph's soft cap (DEC-314, DEC-543): smooth_min(cone, 330) with k = 20.</summary>
        public const float SoftCap = 330f, SoftCapK = 20f;

        /// <summary>The smallest rise above the base (DEC-545, DEC-567).</summary>
        public const float MinRise = 60f;

        /// <summary>The shape radius R in blocks (DEC-531, DEC-567): 220…450.</summary>
        public const int StratoRadiusMin = 220, StratoRadiusMax = 450;

        /// <summary>The rise drawn from the hash before the cap clamps it: 60…120 (DEC-545, DEC-567).</summary>
        public const float StratoRiseMin = 60f, StratoRiseMax = 120f;

        /// <summary>The stratovolcano's crater width 20…60, × rise / 120 under a rise of 120, never under 16 (AD-196).</summary>
        public const float CraterWidthMin = 20f, CraterWidthMax = 60f, CraterWidthFloor = 16f;

        /// <summary>The crest band round the crater: flat at the crest, so the lattice never undercuts the rim next to the lake.</summary>
        public const float Band = 8f;

        /// <summary>The flank's concavity a: p(u) = (1 + a) u / (1 + a u), steep under the crest, gentle at the foot.</summary>
        public const float Profile = 1.2f;

        /// <summary>
        ///     How far the skirt falls under the foot between R and the list radius beyond the flank's own slope, and the
        ///     least depth under the foot it reaches at the list radius, where the cone stops: that deep it lies more than
        ///     the smooth max's reach under any ground, so the stop leaves no step.
        /// </summary>
        public const float SkirtDrop = 150f, SkirtFloor = 300f;

        /// <summary>The foot lies this far under the lowest unfeatured ground of the ring at R (and under BaseY).</summary>
        public const float FootMargin = 10f;

        /// <summary>The reads of the unfeatured ground on the ring at R.</summary>
        public const int FootSamples = 16;

        /// <summary>The lake's level under the crest's lowest point: water 2 (AD-189), lava 3 (§10.18).</summary>
        public const int WaterMargin = 2, LavaMargin = 3;

        /// <summary>The cinder cones round a volcano (members, AD-133): 3…8 in a ring of 1…1.6 R, radius 40…80, 25…60 high.</summary>
        public const int CinderMin = 3, CinderMax = 8, CinderRadiusMin = 40, CinderRadiusMax = 80;

        public const float CinderHeightMin = 25f, CinderHeightMax = 60f, CinderRingMin = 1f, CinderRingMax = 1.6f;

        /// <summary>A cinder cone's weight at its vent: under the fades of the graph (0.3), so it keeps its ground's detail.</summary>
        public const float CinderWeight = .25f;

        /// <summary>The share of the volcano's weight 1 that reaches past the crest band, so the 3D noise is 0 over every lattice corner of the lake.</summary>
        public const float WeightPad = 4f;

        /// <summary>
        ///     The gullies (DEC-561): 12…20 radial grooves down the flank, spread evenly round the volcano from its direction
        ///     (each nudged a little, one near the notch), 3…8 deep, from 8 blocks past the crest band, full 40 past it, gone at R;
        ///     their half width grows from 3 by 0.04 per block down the slope.
        /// </summary>
        public const int GullyMin = 12, GullyMax = 20;

        public const float GullyDepthMin = 3f, GullyDepthMax = 8f, GullyStart = 8f, GullyFull = 40f, GullyWidth = 3f, GullyWidthGrowth = .04f;

        /// <summary>
        ///     The flows (§10.18, AD-213): 3…6 ribbons leave the notch. Ribbon 0 runs straight down the notch's direction, the
        ///     others half on each side of it, spread over a fan of ±<see cref="RibbonFan" /> (a tangent, about 31°); each runs
        ///     45…95 % of the flank (ribbon 0 at least 60 %), wiggles sideways by a 1D gradient noise of wavelength 80 whose
        ///     reach grows from 0 at the notch to 12, widens from a half width of 3 by 0.02 per block and ends in a round tongue.
        /// </summary>
        public const int RibbonMin = 3, RibbonMax = 6;

        public const float RibbonFan = .6f, RibbonLengthMin = .45f, RibbonLengthMax = .95f, RibbonZeroLengthMin = .6f, RibbonWidth = 3f,
            RibbonWidthGrowth = .02f, RibbonWiggle = 12f, RibbonWiggleGrowth = .1f, RibbonWavelength = 80f;

        /// <summary>
        ///     The lava channel (AD-144) on ribbon 0 of an active volcano: the lake spills through the notch
        ///     (<see cref="SpillHeight" />) and runs down the flank to a share <see cref="FlowEndMin" />…<see cref="FlowEndMax" />
        ///     of it, open lava only on the first <see cref="ChannelShare" /> of that way. The lava narrows from
        ///     <see cref="ChannelWide" /> to <see cref="ChannelThin" /> half width, breaks up from <see cref="FlowBreak" /> of its length on
        ///     (an island's from <see cref="ChannelBreak" />) and is gone at its end; the cooled flow goes on as rock (<see cref="VolcanoDress" />). The lava input channel holds the
        ///     distance from its centre line in half widths, so the rules draw lava under 1 and its banks to 2.
        /// </summary>
        public const float FlowEndMin = .46f, FlowEndMax = .58f, ChannelShare = .5f, ChannelWide = 4.5f, ChannelThin = 1.7f, ChannelBreak = .45f, FlowBreak = .6f;

        /// <summary>
        ///     The flow's way (<see cref="FlowCentre" />): one winding stem that forks <see cref="FlowForkMin" />…<see cref="FlowForkMax" /> of the
        ///     open lava's length down into two arms, or three with <see cref="ArmThird" />, with land between them. The outer arms part
        ///     from the stem by <see cref="ArmSpreadMin" />…<see cref="ArmSpreadMax" /> blocks a block; one arm runs the whole length, the others
        ///     end at <see cref="ArmEndMin" />…<see cref="ArmEndMax" /> of it. The stem bends by up to <see cref="StemWiggle" />, each arm by up to
        ///     <see cref="ArmWiggle" /> more, both growing from 0, and the width swings by <see cref="FlowSwing" />.
        /// </summary>
        public const float FlowForkMin = .16f, FlowForkMax = .3f, ArmThird = .5f, ArmSpreadMin = .4f, ArmSpreadMax = .65f, ArmEndMin = .6f, ArmEndMax = .9f, ArmWide = 3f,
            ArmBend = 8f, StemWiggle = 14f, StemWiggleGrowth = .5f, ArmWiggle = 16f, ArmWiggleGrowth = .4f, FlowSwing = .35f;

        /// <summary>The open lava ends where the ground stands more than this over the cone (<see cref="OverCone" />).</summary>
        internal const float FlowStop = 5f;

        /// <summary>The noise lines of the flow's bends (<see cref="Wiggle" />), after the ribbons'.</summary>
        private const int WiggleStem = 6;

        /// <summary>The lava has filled the gullies on its way: none within this many blocks of the ground the arms may reach, all of them so many farther.</summary>
        private const float GullyClear = 14f, GullyClearSoft = 18f;

        /// <summary>The clots the lava breaks up into: this long down the flow and this wide across it.</summary>
        private const float ClotLength = 4f, ClotWidth = 2.2f;

        /// <summary>
        ///     The lake's outlet: over this half width the crest lies level with the lake's top voxel along the notch's direction,
        ///     and it rises to the crest over so many blocks more on each side. The half width is the lava's and more
        ///     than a lattice cell, so the interpolation keeps the lava level.
        /// </summary>
        public const float SpillHalf = 7f, SpillBank = 5f;

        /// <summary>
        ///     The flora thinning (DEC-534, AD-215): an active volcano keeps every plant under weight 0.25 and none over 0.6;
        ///     a dormant one every plant under 0.45 and a share fading to 30 % at 0.75; an extinct one every plant (its tree
        ///     line and soil decide).
        /// </summary>
        public const float ActiveBare = .6f, ActiveFull = .25f, DormantThinFrom = .45f, DormantThinTo = .75f, DormantKeep = .3f;

        /// <summary>
        ///     The trees' ceiling on a volcano, the mountain trees' (DEC-560): whatever biome a cone stands in, no tree grows
        ///     over it (plus the tree-line wobble); the surface rules lay meadow only below the same height.
        /// </summary>
        public const float TreeLineCeiling = 200f;

        /// <summary>
        ///     The irregular outline (DEC-565): past the crest band the cone reaches R · (1 − <see cref="Lobe" /> · q) in each
        ///     direction, q in 0…1 from the 2nd…4th harmonics of the direction with hashed phases and weights; the flank's
        ///     profile is <see cref="Profile" /> times <see cref="ProfileSpreadMin" />…<see cref="ProfileSpreadMax" /> by a
        ///     second such mix. The crater and the crest band stay round, so the lake keeps its rim.
        /// </summary>
        public const float Lobe = .3f, ProfileSpreadMin = .5f, ProfileSpreadMax = 1.5f;

        /// <summary>The roll indices of the volcano's own fields (the list's rolls end at 39).</summary>
        private const int RollRadius = 48, RollRise = 49, RollCrater = 50, RollCinders = 54,
            RollGullies = 55, RollGullyPhase = 47, RollGullyWobble = 46, RollCinder0 = 56, RollRibbons = 64, RollRibbon0 = 65, RollRibbonLength0 = 72,
            RollChannel = 79, RollFork = 110, RollWiggle0 = 128, RollLobe = 80, RollProfile = 86;

        /// <summary>cos and sin of 2π / n for n = 3…8: constants, no trigonometry at run time.</summary>
        private static float2 Step(int n){
            switch (n){
                case 3: return new float2(-.5f, .8660254f);
                case 4: return new float2(0f, 1f);
                case 5: return new float2(.309017f, .95105654f);
                case 6: return new float2(.5f, .8660254f);
                case 7: return new float2(.6234898f, .7818315f);
                default: return new float2(.70710677f, .70710677f);
            }
        }

        /// <summary>
        ///     Unit direction <paramref name="dir" /> turned <paramref name="i" /> times by 2π / <paramref name="n" /> (n = 3…8),
        ///     then by a small turn of tangent <paramref name="j" />: products and a square root, no angle.
        /// </summary>
        public static float2 Turn(float2 dir, int i, int n, float j){
            float2 step = Step(n);
            float2 d = dir;
            for (int k = 0; k < i; k++) d = new float2(d.x * step.x - d.y * step.y, d.x * step.y + d.y * step.x);
            float2 turn = new float2(1f, j) / math.sqrt(1f + j * j);
            return new float2(d.x * turn.x - d.y * turn.y, d.x * turn.y + d.y * turn.x);
        }

        /// <summary>cos and sin of 2π / n for n = 12…20 (the gullies' spacing).</summary>
        private static float2 GullyStep(int n){
            switch (n){
                case 12: return new float2(.8660254f, .5f);
                case 13: return new float2(.885456f, .4647232f);
                case 14: return new float2(.9009689f, .4338837f);
                case 15: return new float2(.9135455f, .4067366f);
                case 16: return new float2(.9238795f, .3826834f);
                case 17: return new float2(.9324722f, .3612417f);
                case 18: return new float2(.9396926f, .3420201f);
                case 19: return new float2(.9458172f, .3246995f);
                default: return new float2(.9510565f, .309017f);
            }
        }

        /// <summary>
        ///     How deep the gullies cut the flank at (<paramref name="dx" />, <paramref name="dz" />) from the centre,
        ///     distance <paramref name="r" /> past the crest band's start <paramref name="rin" />, at flank share
        ///     <paramref name="u" />: the deepest groove there (cross and dot products, no angle). 0 on the crest band, so the
        ///     rim and the lake keep their heights.
        /// </summary>
        public static float Gullies(in Feature f, float dx, float dz, float r, float rin, float u){
            if (r <= rin + GullyStart || u >= 1f) return 0f;
            float ramp = Smooth(rin + GullyStart, rin + GullyFull, r) * (1f - u);
            if (f.Activity == Active){
                float down = f.Dir.x * dx + f.Dir.y * dz - rin, beside = math.abs(f.Dir.x * dz - f.Dir.y * dx), lane = GullyClear + ArmSpreadMax * math.max(0f, down);
                if (down > 0f) ramp *= math.max(Smooth(lane, lane + GullyClearSoft, beside), Smooth(FlowLength(f), FlowLength(f) + 2f * GullyClearSoft, down));
                if (ramp <= 0f) return 0f;
            }

            int n = GullyMin + (int)(FeatureList.Roll(f.Hash, RollGullies) % (uint)(GullyMax - GullyMin + 1));
            float2 step = GullyStep(n);
            float phase = U(f.Hash, RollGullyPhase), wobble = U(f.Hash, RollGullyWobble);
            float width = GullyWidth + GullyWidthGrowth * (r - rin);
            float2 g = f.Dir;
            float deepest = 0f;
            for (int k = 0; k < n; k++){
                // Each groove leaves its even spot by up to ±0.12 rad (tan), so the flank does not read as spokes.
                float j = .24f * Frac(wobble + .754878f * k) - .12f, inv = 1f / math.sqrt(1f + j * j);
                float2 gk = new float2(g.x - g.y * j, g.y + g.x * j) * inv;
                float along = gk.x * dx + gk.y * dz;
                if (along > 0f){
                    float side = math.abs(gk.x * dz - gk.y * dx);
                    if (side < width){
                        float q = side / width, t = 1f - q * q;
                        // The golden-ratio sequence gives each groove its own depth without a roll per groove.
                        float depth = GullyDepthMin + (GullyDepthMax - GullyDepthMin) * Frac(phase + .618034f * k);
                        deepest = math.max(deepest, depth * t * t);
                    }
                }

                g = new float2(g.x * step.x - g.y * step.y, g.x * step.y + g.y * step.x);
            }

            return deepest * ramp;
        }

        private static float Frac(float x) => x - math.floor(x);

        /// <summary>A hashed unit vector (a phase without trigonometry): two 16-bit halves of a roll, normalised.</summary>
        internal static float2 Phase(uint hash, int roll){
            uint h = FeatureList.Roll(hash, roll);
            float2 v = new float2((h & 0xFFFF) / 32768f - 1f, (h >> 16) / 32768f - 1f);
            float l = v.x * v.x + v.y * v.y;
            return l > 1e-4f ? v / math.sqrt(l) : new float2(1f, 0f);
        }

        /// <summary>
        ///     The outline share <paramref name="lobes" /> and the profile share <paramref name="profile" /> (both 0…1) in
        ///     direction (<paramref name="c" />, <paramref name="s" />), a unit vector: cos and sin of 2θ, 3θ and 4θ by the
        ///     double- and triple-angle products, no trigonometry.
        /// </summary>
        internal static void Harmonics(in Feature f, float c, float s, out float lobes, out float profile){
            float c2 = c * c - s * s, s2 = 2f * c * s;
            float c3 = c2 * c - s2 * s, s3 = s2 * c + c2 * s;
            float c4 = c2 * c2 - s2 * s2, s4 = 2f * c2 * s2;
            float2 p2 = Phase(f.Hash, RollLobe), p3 = Phase(f.Hash, RollLobe + 1), p4 = Phase(f.Hash, RollLobe + 2);
            float a2 = .5f + U(f.Hash, RollLobe + 3), a3 = .25f + .5f * U(f.Hash, RollLobe + 4), a4 = .35f * U(f.Hash, RollLobe + 5);
            float l = (a2 * (c2 * p2.x + s2 * p2.y) + a3 * (c3 * p3.x + s3 * p3.y) + a4 * (c4 * p4.x + s4 * p4.y)) / (a2 + a3 + a4);
            lobes = .5f + .5f * l;
            float2 q2 = Phase(f.Hash, RollProfile), q3 = Phase(f.Hash, RollProfile + 1);
            profile = .5f + .5f * (.6f * (c2 * q2.x + s2 * q2.y) + .4f * (c3 * q3.x + s3 * q3.y));
        }

        /// <summary>
        ///     The column's distance on the round cone (DEC-565): <paramref name="r" /> inside the crest band, past it
        ///     stretched so the irregular outline maps to R. Weight, flora share, cone rock and distance channel read it.
        /// </summary>
        public static float Reach(in Feature f, float dx, float dz, float r){
            float rin = f.Crater + Band;
            if (r <= rin) return r;
            Harmonics(f, dx / r, dz / r, out float lobes, out _);
            float outline = f.ShapeRadius * (1f - Lobe * lobes);
            return rin + (r - rin) * (f.ShapeRadius - rin) / (outline - rin);
        }

        /// <summary>The unit direction k · π / 8 (k = 0…15) of the foot ring.</summary>
        public static float2 RingDirection(int k){
            const float c1 = .9238795f, s1 = .38268343f, c2 = .70710677f;
            float2 q;
            switch (k & 3){
                case 0: q = new float2(1f, 0f); break;
                case 1: q = new float2(c1, s1); break;
                case 2: q = new float2(c2, c2); break;
                default: q = new float2(s1, c1); break;
            }

            // Quarter turns: (x, z) → (−z, x).
            for (int i = 0; i < (k >> 2); i++) q = new float2(-q.y, q.x);
            return q;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float U(uint hash, int roll){
            return (FeatureList.Roll(hash, roll) & 0xFFFFFF) / 16777216f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Smooth(float from, float to, float x){
            float t = math.saturate((x - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        /// <summary>smooth_min(a, b) with width k, as the graph builds it: min(a, b) − max(k − |a − b|, 0)² / (4 k).</summary>
        public static float SmoothMin(float a, float b, float k){
            float m = math.max(k - math.abs(a - b), 0f);
            return math.min(a, b) - m * m * (.25f / k);
        }

        /// <summary>
        ///     A volcano's shape radius R, and its list radius from the row's rule (⌈scale · R + add⌉, at most the row's
        ///     largest radius).
        /// </summary>
        public static void Radii(ref Feature f, in FeatureTypeDef t){
            f.ShapeRadius = StratoRadiusMin + (int)(FeatureList.Roll(f.Hash, RollRadius) % (uint)(StratoRadiusMax - StratoRadiusMin + 1));
            f.Radius = math.min(t.RadiusMax, (int)math.ceil(t.ListRadiusScale * f.ShapeRadius + t.ListRadiusAdd));
        }

        /// <summary>
        ///     A volcano's heights from its base height (<see cref="Feature.BaseY" />) and the lowest unfeatured ground
        ///     <paramref name="ringMin" /> on the ring at R (NaN when unknown): crest, foot, crater, depth, notch and
        ///     the lake.
        /// </summary>
        public static void Heights(ref Feature f, float ringMin){
            float baseY = f.BaseY;
            float riseHash = math.lerp(StratoRiseMin, StratoRiseMax, U(f.Hash, RollRise));
            float rise = math.min(riseHash, Cap - baseY);
            f.Top = baseY + rise;
            float lowest = math.isnan(ringMin) ? baseY : math.min(baseY, ringMin);
            f.Foot = lowest - FootMargin;
            float width = math.lerp(CraterWidthMin, CraterWidthMax, U(f.Hash, RollCrater)) * math.min(1f, rise / 120f);
            width = math.max(CraterWidthFloor, width);
            f.Crater = width / 2f;
            f.Depth = .4f * width + 4f;
            if (f.Activity == Extinct) f.Depth *= .5f;
            f.Notch = .35f * f.Depth;

            // The lake (AD-189): its level from the crest's lowest point after the soft cap, never from a noise.
            float crest = SmoothMin(f.Top - f.Notch, SoftCap, SoftCapK);
            if (f.Activity == Dormant){
                f.Fluid = (byte)LocalFluidKind.Water;
                f.Level = (short)((int)math.floor(crest) - WaterMargin);
            }
            else if (f.Activity == Active){
                f.Fluid = (byte)LocalFluidKind.Lava;
                f.Level = (short)((int)math.floor(crest) - LavaMargin);
                Harmonics(f, f.Dir.x, f.Dir.y, out float lobes, out _);
                f.Flow = (f.ShapeRadius * (1f - Lobe * lobes) - (f.Crater + Band)) * math.lerp(FlowEndMin, FlowEndMax, U(f.Hash, RollChannel));
            }
            else{
                f.Fluid = (byte)LocalFluidKind.None;
                f.Level = -1;
            }
        }

        /// <summary>The radius of a volcano's lake: the crater and half the crest band (the columns that take its level).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float LakeRadius(in Feature f){
            return f.Crater + Band / 2f;
        }

        /// <summary>The number of cinder cones of volcano <paramref name="f" />.</summary>
        public static int CinderCount(in Feature f){
            return CinderMin + (int)(FeatureList.Roll(f.Hash, RollCinders) % (uint)(CinderMax - CinderMin + 1));
        }

        /// <summary>
        ///     Cinder cone <paramref name="i" /> of volcano <paramref name="parent" /> (list index <paramref name="parentIndex" />):
        ///     a member (AD-133) in the ring 1…1.6 R, its directions spread evenly round the volcano's from its direction
        ///     and turned a little by the hash.
        /// </summary>
        public static Feature Cinder(in Feature parent, int parentIndex, int i, int count){
            uint h = FeatureList.Roll(parent.Hash, RollCinder0 + i);
            float2 d = Turn(parent.Dir, i, count, .7f * U(h, 0) - .35f);
            float ring = parent.ShapeRadius * math.lerp(CinderRingMin, CinderRingMax, U(h, 1));
            int radius = CinderRadiusMin + (int)(FeatureList.Roll(h, 2) % (uint)(CinderRadiusMax - CinderRadiusMin + 1));
            float height = math.clamp(radius * math.lerp(.5f, .75f, U(h, 3)), CinderHeightMin, CinderHeightMax);
            return new Feature{
                Type = parent.Type, Centre = parent.Centre + (int2)math.round(d * ring), Radius = radius, Hash = h, ShapeRadius = radius, BaseY = parent.BaseY,
                Variant = parent.Variant, Activity = parent.Activity, Member = (byte)(i + 1), Parent = (short)parentIndex, Dir = d, Top = height, Level = -1
            };
        }

        /// <summary>
        ///     The volcano's weight at distance <paramref name="r" /> on the round cone (<see cref="Reach" />): 1 over the crater, the crest band and a lattice step
        ///     past it, smooth to 0 at R.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Weight(in Feature f, float r){
            float full = f.Crater + Band + WeightPad;
            if (r <= full) return 1f;
            if (r >= f.ShapeRadius) return 0f;
            float u = (r - full) / (f.ShapeRadius - full);
            return 1f - u * u * (3f - 2f * u);
        }

        /// <summary>
        ///     A volcano's channels at a column (<paramref name="dx" />, <paramref name="dz" />) from its centre, distance
        ///     <paramref name="r" /> inside its list radius, into <paramref name="channels" />; returns its weight there.
        /// </summary>
        public static unsafe float Volcano(in Feature f, float dx, float dz, float r, float* channels){
            float radius = f.ShapeRadius, rin = f.Crater + Band;
            float cone = ConeHeight(f, dx, dz, r, out float rs);
            channels[GraphInputs.Cone] = math.max(channels[GraphInputs.Cone], cone);
            float crater = r <= rin ? 1f : r >= rin + Band ? 0f : 1f - (r - rin) / Band;
            channels[GraphInputs.Crater] = math.max(channels[GraphInputs.Crater], crater);
            float w = Weight(f, rs);
            channels[GraphInputs.Weight] = math.max(channels[GraphInputs.Weight], w);
            channels[GraphInputs.Distance] = math.min(channels[GraphInputs.Distance], math.min(1f, rs / radius));
            return w;
        }

        /// <summary>
        ///     The cone's height at a column (<paramref name="dx" />, <paramref name="dz" />) from the centre, distance
        ///     <paramref name="r" />, before the graph's soft cap and blend; <paramref name="rs" /> is the distance on the round
        ///     cone (<see cref="Reach" />).
        /// </summary>
        public static float ConeHeight(in Feature f, float dx, float dz, float r, out float rs){
            float radius = f.ShapeRadius;
            float rc = f.Crater, rin = rc + Band;
            float top = f.Top, foot = f.Foot;
            // Past the crest band the round cone is read at the stretched distance, with this direction's profile.
            float profile = Profile;
            rs = r;
            if (r > rin){
                Harmonics(f, dx / r, dz / r, out float lobes, out float share);
                float outline = radius * (1f - Lobe * lobes);
                rs = rin + (r - rin) * (radius - rin) / (outline - rin);
                profile = Profile * math.lerp(ProfileSpreadMin, ProfileSpreadMax, share);
            }

            // The notch along the direction (a dot product, no angle): 1 on the line, 0 past about 25°.
            float along = r > 1e-3f ? (f.Dir.x * dx + f.Dir.y * dz) / r : 0f;
            float notch = f.Notch * Smooth(.9f, 1f, along);
            float rim = top - notch;
            float cone;
            if (r < rc){
                float s = r / rc;
                float floor = top - f.Depth;
                cone = floor + (rim - floor) * s * s;
            }
            else if (r <= rin) cone = rim;
            else if (rs <= radius){
                float u = (rs - rin) / (radius - rin);
                float p = (1f + profile) * u / (1f + profile * u);
                cone = top - (top - foot) * p - notch * (1f - u) - Gullies(f, dx, dz, r, rin, u);
            }
            else{
                float v = rs - radius, span = math.max(1f, f.Radius - radius);
                float slope = (top - foot) / ((1f + profile) * (radius - rin));
                float drop = math.max(SkirtDrop, SkirtFloor - slope * span);
                cone = foot - slope * v - drop / (span * span) * v * v;
            }

            // The outlet of the lava lake: the crest is cut down to the lava's top voxel.
            if (f.Fluid == (byte)LocalFluidKind.Lava && f.Dir.x * dx + f.Dir.y * dz > 0f){
                float side = math.abs(f.Dir.x * dz - f.Dir.y * dx), spill = SpillHeight(f);
                if (cone > spill && side < SpillHalf + SpillBank) cone = math.lerp(spill, cone, Smooth(SpillHalf, SpillHalf + SpillBank, side));
            }

            return cone;
        }

        /// <summary>
        ///     The cone's height in the outlet of the lava lake of <paramref name="f" />, before the graph's soft cap: after it the
        ///     ground's top voxel is the lava's (<see cref="SmoothMin" /> solved for its first value).
        /// </summary>
        public static float SpillHeight(in Feature f){
            float level = f.Level - .5f, under = SoftCap - level;
            if (under >= SoftCapK) return level;
            return SoftCap + SoftCapK - 2f * math.sqrt(SoftCapK * math.max(0f, under));
        }

        /// <summary>The number of flow ribbons of volcano <paramref name="f" />.</summary>
        public static int RibbonCount(in Feature f){
            return RibbonMin + (int)(FeatureList.Roll(f.Hash, RollRibbons) % (uint)(RibbonMax - RibbonMin + 1));
        }

        /// <summary>
        ///     The unit direction of ribbon <paramref name="k" /> of <paramref name="n" />: the volcano's own for ribbon 0; the
        ///     odd ones on one side of it and the even ones on the other, each side's spread evenly over the fan and nudged by
        ///     the hash (a tangent turn, no angle).
        /// </summary>
        public static float2 RibbonDirection(in Feature f, int k, int n){
            if (k == 0) return f.Dir;
            int perSide = n / 2, m = (k + 1) / 2;
            float j = RibbonFan * (m - .35f + .3f * U(f.Hash, RollRibbon0 + k)) / perSide;
            if ((k & 1) == 0) j = -j;
            return new float2(f.Dir.x - f.Dir.y * j, f.Dir.y + f.Dir.x * j) / math.sqrt(1f + j * j);
        }

        /// <summary>The length of ribbon <paramref name="k" /> along its direction from the crest band's start, a share of the flank.</summary>
        public static float RibbonLength(in Feature f, int k){
            float span = f.ShapeRadius - (f.Crater + Band);
            return span * math.lerp(k == 0 ? RibbonZeroLengthMin : RibbonLengthMin, RibbonLengthMax, U(f.Hash, RollRibbonLength0 + k));
        }

        /// <summary>How far the lava flow of <paramref name="f" /> runs from the crest band's end down its direction, the cooled rock included.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FlowLength(in Feature f){
            return f.Flow;
        }

        /// <summary>The length of the open lava from the notch (an active volcano's ribbon 0).</summary>
        public static float ChannelLength(in Feature f){
            return ChannelShare * FlowLength(f);
        }

        /// <summary>
        ///     Where (<paramref name="dx" />, <paramref name="dz" />) lies on the lava flow of active volcano <paramref name="f" />, with
        ///     <paramref name="r" /> its distance from the centre: <paramref name="t" /> blocks down it from the crest band's end
        ///     (from half a crater before it, inside the lake: the bowl may rise to the outlet's height before the crest), <paramref name="s" /> blocks beside the centre line of its nearest arm (<see cref="FlowWay" /> makes <paramref name="t" /> the way down that arm),
        ///     <paramref name="half" /> the lava's half width there. False farther than <paramref name="wide" /> beside it or off its ends.
        /// </summary>
        public static bool OnFlow(in Feature f, float dx, float dz, float r, float wide, out float t, out float s, out float half){
            float rin = f.Crater + Band;
            t = f.Dir.x * dx + f.Dir.y * dz - rin;
            s = 0f;
            half = ChannelWide;
            float length = FlowLength(f);
            if (r >= f.ShapeRadius || t < -Band - f.Crater / 2f || t > length) return false;
            float side = f.Dir.x * dz - f.Dir.y * dx, along = math.max(t, 0f), past = math.max(0f, along - FlowFork(f));
            if (math.abs(side) > math.min(StemWiggle, StemWiggleGrowth * along) + ArmSpreadMax * past + math.min(ArmWiggle, ArmWiggleGrowth * past) + 1.2f * wide) return false;
            if (past <= 0f){
                s = side - FlowCentre(f, 0, t, out _);
                half = FlowHalf(f, 0, t, t);
                return true;
            }

            // The arm whose edge is nearest.
            int arms = FlowArms(f);
            float best = float.MaxValue, at = t;
            for (int arm = 0; arm < arms; arm++){
                float way = FlowWay(f, arm, at);
                if (way > length) continue;
                float beside = side - FlowCentre(f, arm, at, out float slant), width = FlowHalf(f, arm, at, way);
                beside *= slant;
                if (math.abs(beside) - width >= best) continue;
                best = math.abs(beside) - width;
                t = way;
                s = beside;
                half = width;
            }

            return best < float.MaxValue;
        }

        /// <summary>How many arms the flow of <paramref name="f" /> forks into: two, or three with <see cref="ArmThird" />.</summary>
        public static int FlowArms(in Feature f){
            return U(f.Hash, RollFork + 1) < ArmThird ? 3 : 2;
        }

        /// <summary>The arm that runs the flow's whole length.</summary>
        public static int FlowWhole(in Feature f){
            return (int)(FeatureList.Roll(f.Hash, RollFork + 2) % (uint)FlowArms(f));
        }

        /// <summary>Where the flow forks, in blocks down it from the crest band's end.</summary>
        public static float FlowFork(in Feature f){
            return ChannelLength(f) * math.lerp(FlowForkMin, FlowForkMax, U(f.Hash, RollFork));
        }

        /// <summary>
        ///     The way down arm <paramref name="arm" /> at <paramref name="t" /> blocks down the flow, stretched on a shorter arm so that each
        ///     ends at <see cref="FlowLength" />: its lava breaks up and cools at the same shares of it.
        /// </summary>
        public static float FlowWay(in Feature f, int arm, float t){
            float fork = FlowFork(f), length = FlowLength(f);
            if (t <= fork || arm == FlowWhole(f)) return t;
            float end = length * math.lerp(ArmEndMin, ArmEndMax, U(f.Hash, RollFork + 5 + 2 * arm));
            return fork + (t - fork) * (length - fork) / (end - fork);
        }

        /// <summary>
        ///     How far beside the flow's direction the centre line of arm <paramref name="arm" /> lies, <paramref name="t" /> blocks down it: the
        ///     stem's bends, and past the fork the arm's way to its side and its own bends. <paramref name="slant" /> turns a
        ///     distance along the side into one across the arm.
        /// </summary>
        public static float FlowCentre(in Feature f, int arm, float t, out float slant){
            float along = math.max(t, 0f), past = along - FlowFork(f), centre = math.min(StemWiggle, StemWiggleGrowth * along) * Wiggle(f, WiggleStem, 2f * along);
            slant = 1f;
            if (past <= 0f) return centre;
            float roll = U(f.Hash, RollFork + 4 + 2 * arm);
            // The middle one of three arms runs on straight; the outer ones part from it to either side, in a bend, not a corner.
            float spread = arm == 2 ? .2f * roll - .1f : math.lerp(ArmSpreadMin, ArmSpreadMax, roll) * (arm == 0 ? -1f : 1f);
            slant = math.lerp(1f, 1f / math.sqrt(1f + spread * spread), math.saturate(past / ArmBend));
            return centre + spread * past * past / (past + ArmBend) + math.min(ArmWiggle, ArmWiggleGrowth * past) * Wiggle(f, WiggleStem + 2 + arm, 2f * past);
        }

        /// <summary>The lava's half width on arm <paramref name="arm" />, <paramref name="t" /> blocks down the flow and <paramref name="way" /> down the arm: the stem's, past the fork narrower.</summary>
        private static float FlowHalf(in Feature f, int arm, float t, float way){
            float q = Smooth(0f, 1f, math.max(way, 0f) / ChannelLength(f)), half = math.lerp(ChannelWide, ChannelThin, q), past = t - FlowFork(f);
            if (past > 0f) half = math.lerp(half, math.lerp(ArmWide, ChannelThin, q), math.saturate(past / ArmBend));
            // The lake's outlet keeps its width.
            return half * (1f + FlowSwing * math.saturate(t / 8f) * Wiggle(f, WiggleStem + 1, 4f * math.max(t, 0f)));
        }

        /// <summary>
        ///     Whether the lava of a flow is still open at <paramref name="q" /> of its length: all of it up to
        ///     <paramref name="from" />, then in clots, fewer and fewer, and none from 1 on.
        /// </summary>
        internal static bool Open(in Feature f, float q, float t, float s, float from = ChannelBreak){
            if (q <= from) return true;
            if (q >= 1f) return false;
            float left = 1f - (q - from) / (1f - from);
            return VolcanoDress.Value(t / ClotLength, s / ClotWidth, f.Hash, HashSalts.VolcanoDress + 16u) < .22f + .56f * left;
        }

        /// <summary>
        ///     The sideways wiggle of ribbon <paramref name="k" /> at <paramref name="t" /> blocks along it, in −1…1: a 1D gradient
        ///     noise (quintic fade) of wavelength <see cref="RibbonWavelength" />, its gradients from the hash.
        /// </summary>
        public static float Wiggle(in Feature f, int k, float t){
            float x = t / RibbonWavelength;
            float cell = math.floor(x), q = x - cell;
            int i = (int)cell;
            float g0 = 2f * U(f.Hash, RollWiggle0 + 32 * k + i) - 1f, g1 = 2f * U(f.Hash, RollWiggle0 + 32 * k + i + 1) - 1f;
            float s = q * q * q * (q * (q * 6f - 15f) + 10f);
            float a = g0 * q, b = g1 * (q - 1f);
            return 2f * (a + (b - a) * s);
        }

        /// <summary>
        ///     How far the ground <paramref name="surface" /> stands over the cone of <paramref name="f" />: other land rises
        ///     through it there. The lava ends where that is over <see cref="FlowStop" />, so no arm climbs a neighbouring slope.
        /// </summary>
        internal static float OverCone(in Feature f, float dx, float dz, float r, float surface){
            return surface - ConeHeight(f, dx, dz, r, out _);
        }

        /// <summary>
        ///     The open lava of active volcano <paramref name="f" /> at (<paramref name="dx" />, <paramref name="dz" />) from its centre,
        ///     distance <paramref name="r" />: how far from the flow's centre line in half widths of the lava, under 1 on it;
        ///     <see cref="GraphInputs.NoRibbon" /> far from it.
        /// </summary>
        internal static float OpenLava(in Feature f, float dx, float dz, float r){
            if (r < f.Crater / 2f || !OnFlow(f, dx, dz, r, 2f * ChannelWide, out float t, out float s, out float half)) return GraphInputs.NoRibbon;
            float q = math.max(0f, t) / ChannelLength(f);
            if (q >= 1f) return GraphInputs.NoRibbon;
            float lava = math.abs(s) / half;
            // Between the clots the flow's crust: the banks' rock.
            return lava < 1f && !Open(f, q, t, s, FlowBreak) ? 1.5f : lava;
        }

        /// <summary>
        ///     The flows at (<paramref name="dx" />, <paramref name="dz" />) from the volcano's centre, distance <paramref name="r" />
        ///     inside its shape radius: the nearest ribbon's distance from its centre line in half widths (under 1 inside a flow,
        ///     <see cref="GraphInputs.NoRibbon" /> far from every flow) and the open lava's (its own half width; active volcanoes
        ///     only). Dot and cross products along each ribbon's direction, no angle. With <paramref name="channelOnly" /> only
        ///     ribbon 0, the one that carries the lava.
        /// </summary>
        public static void Ribbons(in Feature f, float dx, float dz, float r, out float ribbon, out float lava, bool channelOnly = false){
            ribbon = GraphInputs.NoRibbon;
            lava = GraphInputs.NoRibbon;
            float rin = f.Crater + Band;
            if (r >= f.ShapeRadius || r < f.Crater / 2f) return;
            if (f.Activity == Active) lava = OpenLava(f, dx, dz, r);
            if (r < rin - Band / 2f) return;
            int n = RibbonCount(f), last = channelOnly ? 1 : n;
            for (int k = 0; k < last; k++){
                float2 u = RibbonDirection(f, k, n);
                float t = u.x * dx + u.y * dz - rin, length = RibbonLength(f, k);
                if (t < 0f || t > length) continue;
                float width = RibbonWidth + RibbonWidthGrowth * t, reach = math.min(RibbonWiggle, RibbonWiggleGrowth * t);
                float side = u.x * dz - u.y * dx;
                // Far to the side of this ribbon: no noise needed.
                if (math.abs(side) > reach + width + 1f) continue;
                float s = side - reach * Wiggle(f, k, t);
                float tongue = math.max(0f, t - (length - (RibbonWidth + RibbonWidthGrowth * length)));
                ribbon = math.min(ribbon, math.sqrt(s * s + tongue * tongue) / width);
            }
        }

        /// <summary>
        ///     The share of plants volcano <paramref name="f" /> keeps at distance <paramref name="r" /> from its centre (DEC-534),
        ///     from its weight there and its activity.
        /// </summary>
        public static float FloraKeep(in Feature f, float r){
            float w = Weight(f, r);
            switch (f.Activity){
                case Active: return 1f - Smooth(ActiveFull, ActiveBare, w);
                case Dormant: return 1f - (1f - DormantKeep) * Smooth(DormantThinFrom, DormantThinTo, w);
                default: return 1f;
            }
        }

        /// <summary>
        ///     A cinder cone's channels at distance <paramref name="r" /> inside its radius: an added cone with a flat-topped
        ///     crater and a soft foot (it stands on whatever ground lies there), and a small weight.
        /// </summary>
        public static unsafe void CinderCone(in Feature f, float r, float* channels){
            const float tc = .25f, a = .3f;
            float t = r / f.ShapeRadius;
            float x = math.min(1f, (1f - t) / (1f - tc));
            float g = (x < a ? x * x / (2f * a) : x - a / 2f) / (1f - a / 2f);
            float h = f.Top * g;
            if (t < tc){
                float q = t / tc;
                h -= .3f * f.Top * (1f - q * q);
            }

            // Overlapping cones take the higher one (h ≥ 0.7 · top inside the crater), so they never stack into a plateau.
            channels[GraphInputs.Add] = math.max(channels[GraphInputs.Add], h);
            channels[GraphInputs.Weight] = math.max(channels[GraphInputs.Weight], CinderWeight * (1f - t));
        }
    }
}
