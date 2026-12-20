using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The sea volcanoes (§10.18, DEC-538, DEC-736): the islands of a hot-spot chain by age, seamounts and crater
    ///     islands. Their record fields from the hash, the channels they draw at a column, and the chain's members. Every
    ///     height is absolute in the pre-knee coordinate S, where the sea lies at <see cref="Sea" />. An island lifts the
    ///     continentalness to <see cref="LiftTarget" /> over its land (<see cref="GraphInputs.Land" />, DEC-537), so the
    ///     biome lookup picks a land biome by climate and the rules lay beaches. Arithmetic, square roots and divisions only,
    ///     so every chunk and every tool computes the same bits.
    ///     <para>
    ///         The record fields: <see cref="Feature.Variant" /> the age of a chain island (<see cref="Shield" />…
    ///         <see cref="Guyot" />) or the crater island's form (<see cref="Ring" />, <see cref="Horseshoe" />);
    ///         <see cref="Feature.Activity" /> as the volcanoes' (an active shield, a crater island with a young cone dormant);
    ///         <see cref="Feature.Top" /> the peak, crest or top; <see cref="Feature.Foot" /> the continentalness lift;
    ///         <see cref="Feature.Crater" /> the summit pit's radius, the atoll's ring radius, the crater island's bay radius
    ///         or the seamount's flat cap; <see cref="Feature.Depth" /> the pit's, lagoon's or bay's depth;
    ///         <see cref="Feature.Notch" /> the atoll ring's width.
    ///     </para>
    /// </summary>
    public static class IslandShapes{
        /// <summary>The sea level in S (the shipped water level; the knee is the identity below 300).</summary>
        public const float Sea = 127f;

        /// <summary>The ages of a chain's islands (<see cref="Feature.Variant" />), from the young end of the line.</summary>
        public const byte Shield = 0, Forested = 1, Eroded = 2, Atoll = 3, Guyot = 4;

        /// <summary>The crater island's forms (<see cref="Feature.Variant" />): a closed ring, or a horseshoe breached toward its direction.</summary>
        public const byte Ring = 0, Horseshoe = 1;

        /// <summary>The chain (DEC-538, DEC-740): 4…6 islands 400…600 apart; the parent is the slot (n − 1) / 2.</summary>
        public const int ChainMin = 4, ChainMax = 6;

        public const float ChainSpacingMin = 400f, ChainSpacingMax = 600f;

        /// <summary>The line's directions tried: 8, π / 8 apart from the parent's direction (DEC-740).</summary>
        public const int ChainDirections = 8;

        /// <summary>A member island is kept only where its centre lies in open ocean (unlifted C under this, §10.18).</summary>
        public const float MemberOcean = -.3f;

        /// <summary>
        ///     The lifted continentalness on an island's land: inside the land biomes (over −0.19) and under the beaches'
        ///     edge (−0.11), so the coast lays sand and the splines keep the ground low.
        /// </summary>
        public const float LiftTarget = -.12f;

        /// <summary>The island weight is 1 out to this share of the radius and 0 from <see cref="IslandWeightEnd" /> on.</summary>
        public const float IslandWeightFull = .85f, IslandWeightEnd = 1.15f;

        /// <summary>The lift is full to this share of R and gone at <see cref="LiftEnd" /> R; the island's kind reaches as far.</summary>
        public const float LiftFull = .9f, LiftEnd = 1.3f;

        /// <summary>
        ///     The sizes of DEC-736 (start values, tuned in the island tour): radius and peak over the sea of the active shield,
        ///     the forested and the eroded island; the atoll's ring radius, width and lagoon depth; the guyot's top radius and
        ///     depth; the crater island's cliffs and bay (its radius is the row's); the seamount's depth under the sea.
        /// </summary>
        public const float ShieldRadiusMin = 180f, ShieldRadiusMax = 250f, ShieldPeakMin = 30f, ShieldPeakMax = 60f;

        public const float ForestedRadiusMin = 150f, ForestedRadiusMax = 220f, ForestedPeakMin = 20f, ForestedPeakMax = 45f;
        public const float ErodedRadiusMin = 120f, ErodedRadiusMax = 200f, ErodedPeakMin = 10f, ErodedPeakMax = 25f;
        public const float AtollRingMin = 120f, AtollRingMax = 220f, AtollWidthMin = 25f, AtollWidthMax = 50f, LagoonMin = 5f, LagoonMax = 15f;
        public const float GuyotTopMin = 80f, GuyotTopMax = 160f, GuyotDepthMin = 20f, GuyotDepthMax = 60f;
        public const float CliffMin = 15f, CliffMax = 40f, BayMin = 10f, BayMax = 30f, BayShareMin = .62f, BayShareMax = .72f;
        public const float SeamountDepthMin = 10f, SeamountDepthMax = 60f;

        /// <summary>The least margin under the sea of a guyot's and a seamount's top, and the least rise over the floor.</summary>
        public const float GuyotMargin = 20f, SeamountMargin = 10f, MinRise = 12f;

        /// <summary>The active shield's summit pit (a lava lake 3 under its rim) and the flat band round it.</summary>
        public const float PitMin = 10f, PitMax = 16f, PitDepthMin = 6f, PitDepthMax = 10f, PitBand = 6f;

        public const int PitLavaMargin = 3;

        /// <summary>The eroded island's sea cliff: from 0.65 of its peak down to 3 under the sea over this many blocks.</summary>
        public const float CliffWidth = 6f, CliffTop = .65f, CliffFoot = 3f;

        /// <summary>The crater island's inner wall and the flat crest band behind it.</summary>
        public const float BayWall = 10f, CrestBand = 6f;

        /// <summary>The crater island's young cone (dormant ones): radius and height over the sea.</summary>
        public const float YoungConeMin = 30f, YoungConeMax = 60f, YoungConeHeightMin = 5f, YoungConeHeightMax = 25f;

        /// <summary>The atoll's islets: 12…20 noise cells round the ring; an islet where the noise passes the threshold, 0.5…2.5 over the sea.</summary>
        public const int IsletCellsMin = 12, IsletCellsMax = 20;

        public const float IsletThreshold = -.05f, IsletRamp = .35f, IsletLow = .5f, IsletHigh = 2.5f, ReefFlat = 1.5f, LagoonRim = 15f, ReefFront = .8f;

        /// <summary>The irregular outline: R · (1 − share · lobes), the volcano's harmonics (<see cref="VolcanoShapes.Harmonics" />).</summary>
        public const float IslandLobe = .25f, AtollLobe = .15f, SeamountLobe = .2f;

        /// <summary>
        ///     Past the coast (or the base) every shape falls under the sea by <see cref="SubSlope" /> per block and a
        ///     further <see cref="SkirtDrop" /> by the list radius, <see cref="SkirtSpan" /> past R, where it lies far under the floor.
        /// </summary>
        public const float SubSlope = .35f, GuyotSlope = .55f, SkirtDrop = 60f, SkirtSpan = 200f, SeamountSkirt = 60f;

        /// <summary>The largest list radius of a chain island and of a whole chain round its middle island (the row's RadiusMax must cover it).</summary>
        public const int IslandReachMax = 250 + 200 + 1, ChainReachMax = 3 * 600 + IslandReachMax;

        /// <summary>The flora on an active shield: none to this share of R, then up to <see cref="ActiveKeep" />.</summary>
        public const float ActiveBare = .35f, ActiveSparse = .8f, ActiveKeep = .2f;

        /// <summary>
        ///     The active shield's flows (<see cref="Flows" />): the chance of each of eight directions, the hashed turn (a
        ///     tangent), the length as a share of the flank, the half width at the rim and its growth per block downslope, the
        ///     wiggle's reach.
        /// </summary>
        public const float FlowChance = .8f, FlowTurn = .3f, FlowLengthMin = .55f, FlowLengthMax = 1.05f, FlowWidth = 6f, FlowGrowth = .08f, FlowWiggle = 14f;

        /// <summary>The roll indices of the islands' own fields (the list's rolls end at 39).</summary>
        private const int RollSize = 48, RollPeak = 49, RollPit = 50, RollPitDepth = 51, RollRing = 52, RollWidth = 53, RollLagoon = 54, RollIsletCells = 55,
            RollCount = 57, RollSpacing = 58, RollYoung = 59, RollMember0 = 60, RollBay = 68, RollCone = 69, RollConeHeight = 70, RollConeSide = 71,
            RollIslet0 = 200, RollFlow0 = 100, RollFlowTurn0 = 110, RollFlowLength0 = 120;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float U(uint hash, int roll){
            return (FeatureList.Roll(hash, roll) & 0xFFFFFF) / 16777216f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Smooth(float from, float to, float x){
            float t = math.saturate((x - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Whether the feature row shape <paramref name="shape" /> draws a sea volcano.</summary>
        public static bool IsIsland(byte shape){
            return shape == (byte)FeatureShape.Hotspot || shape == (byte)FeatureShape.Seamount || shape == (byte)FeatureShape.CraterIsland;
        }

        // ---- The chain -------------------------------------------------------------------------------------------------

        /// <summary>The number of island slots of the chain round parent <paramref name="f" />: 4…6.</summary>
        public static int ChainCount(in Feature f){
            return ChainMin + (int)(FeatureList.Roll(f.Hash, RollCount) % (uint)(ChainMax - ChainMin + 1));
        }

        /// <summary>The distance between two neighbouring islands of the chain: 400…600.</summary>
        public static float ChainSpacing(in Feature f){
            return math.lerp(ChainSpacingMin, ChainSpacingMax, U(f.Hash, RollSpacing));
        }

        /// <summary>The parent's slot: the chain's middle island.</summary>
        public static int ParentSlot(int count){
            return (count - 1) / 2;
        }

        /// <summary>Whether the chain's young end lies at slot 0 (else at the last slot).</summary>
        public static bool YoungAtFirst(in Feature f){
            return (FeatureList.Roll(f.Hash, RollYoung) & 1) == 0;
        }

        /// <summary>The line's direction <paramref name="j" /> (0…7): the parent's direction turned by j · π / 8 (products only).</summary>
        public static float2 ChainDirection(in Feature f, int j){
            const float c = .9238795f, s = .38268343f;
            float2 d = f.Dir;
            for (int k = 0; k < j; k++) d = new float2(d.x * c - d.y * s, d.x * s + d.y * c);
            return d;
        }

        /// <summary>The centre of slot <paramref name="k" /> of <paramref name="count" /> along <paramref name="dir" />, on the lattice like every candidate's.</summary>
        public static int2 SlotCentre(in Feature f, float2 dir, int k, int count, float spacing){
            return GraphPoints.Snap(f.Centre + dir * ((k - ParentSlot(count)) * spacing));
        }

        /// <summary>The age of the island at place <paramref name="index" /> from the young end among the kept ones (AD-194).</summary>
        public static byte Age(int index){
            return index >= Guyot ? Guyot : (byte)index;
        }

        /// <summary>
        ///     The member island of slot <paramref name="k" /> of the chain round <paramref name="parent" /> (list index
        ///     <paramref name="parentIndex" />), with age <paramref name="age" />, at <paramref name="centre" />: its own hash and
        ///     direction; its sizes come with <see cref="Island" />.
        /// </summary>
        public static Feature Member(in Feature parent, int parentIndex, int k, byte age, int2 centre){
            uint h = FeatureList.Roll(parent.Hash, RollMember0 + k);
            return new Feature{
                Type = parent.Type, Centre = centre, Hash = h, BaseY = float.NaN, Variant = age, Member = (byte)(k + 1), Parent = (short)parentIndex,
                Dir = FeatureList.Direction(h), Level = -1
            };
        }

        // ---- The records ------------------------------------------------------------------------------------------------

        /// <summary>
        ///     A chain island's fields from its age (<see cref="Feature.Variant" />), its base height (the floor, NaN when
        ///     unknown) and <paramref name="cu" />, the unlifted continentalness at its centre (for the lift): shape radius,
        ///     list radius, heights, activity and the active shield's lava lake.
        /// </summary>
        public static void Island(ref Feature f, float cu){
            float lift = math.isnan(cu) ? 0f : math.max(0f, LiftTarget - cu);
            f.Level = -1;
            f.Fluid = (byte)LocalFluidKind.None;
            f.Foot = lift;
            float radius;
            switch (f.Variant){
                case Shield:
                    radius = math.lerp(ShieldRadiusMin, ShieldRadiusMax, U(f.Hash, RollSize));
                    f.Top = Sea + math.lerp(ShieldPeakMin, ShieldPeakMax, U(f.Hash, RollPeak));
                    f.Crater = math.lerp(PitMin, PitMax, U(f.Hash, RollPit));
                    f.Depth = math.lerp(PitDepthMin, PitDepthMax, U(f.Hash, RollPitDepth));
                    f.Activity = VolcanoShapes.Active;
                    f.Fluid = (byte)LocalFluidKind.Lava;
                    f.Level = (short)((int)math.floor(f.Top) - PitLavaMargin);
                    break;
                case Forested:
                    radius = math.lerp(ForestedRadiusMin, ForestedRadiusMax, U(f.Hash, RollSize));
                    f.Top = Sea + math.lerp(ForestedPeakMin, ForestedPeakMax, U(f.Hash, RollPeak));
                    f.Activity = VolcanoShapes.Dormant;
                    break;
                case Eroded:
                    radius = math.lerp(ErodedRadiusMin, ErodedRadiusMax, U(f.Hash, RollSize));
                    f.Top = Sea + math.lerp(ErodedPeakMin, ErodedPeakMax, U(f.Hash, RollPeak));
                    f.Activity = VolcanoShapes.Extinct;
                    break;
                case Atoll:
                    f.Crater = math.lerp(AtollRingMin, AtollRingMax, U(f.Hash, RollRing));
                    f.Notch = math.lerp(AtollWidthMin, AtollWidthMax, U(f.Hash, RollWidth));
                    f.Depth = math.lerp(LagoonMin, LagoonMax, U(f.Hash, RollLagoon));
                    f.Top = Sea;
                    radius = f.Crater + f.Notch / 2f;
                    f.Activity = VolcanoShapes.Extinct;
                    break;
                default:
                    radius = math.lerp(GuyotTopMin, GuyotTopMax, U(f.Hash, RollSize));
                    float top = Sea - math.lerp(GuyotDepthMin, GuyotDepthMax, U(f.Hash, RollPeak));
                    if (!math.isnan(f.BaseY)) top = math.max(top, f.BaseY + MinRise);
                    f.Top = math.min(top, Sea - GuyotMargin);
                    f.Foot = 0f;
                    f.Activity = VolcanoShapes.Extinct;
                    break;
            }

            f.ShapeRadius = (int)math.round(radius);
            f.Radius = f.ShapeRadius + (int)SkirtSpan;
        }

        /// <summary>A seamount's fields from its row's shape radius and its base height: its top 10…60 under the sea, at least 12 over the floor; none (shape radius 0) where that leaves no room.</summary>
        public static void Seamount(ref Feature f){
            f.Level = -1;
            f.Fluid = (byte)LocalFluidKind.None;
            f.Foot = 0f;
            f.Crater = 6f;
            if (math.isnan(f.BaseY)){
                f.ShapeRadius = 0;
                return;
            }

            float top = math.max(Sea - math.lerp(SeamountDepthMin, SeamountDepthMax, U(f.Hash, RollPeak)), f.BaseY + MinRise);
            if (top > Sea - SeamountMargin){
                f.ShapeRadius = 0;
                return;
            }

            f.Top = top;
            f.Radius = f.ShapeRadius + (int)SeamountSkirt;
        }

        /// <summary>A crater island's fields from its row's shape radius (the outer coast) and <paramref name="cu" /> (the lift): bay, cliffs, form and young cone.</summary>
        public static void CraterIsland(ref Feature f, float cu){
            f.Level = -1;
            f.Fluid = (byte)LocalFluidKind.None;
            f.Foot = math.isnan(cu) ? 0f : math.max(0f, LiftTarget - cu);
            f.Crater = f.ShapeRadius * math.lerp(BayShareMin, BayShareMax, U(f.Hash, RollBay));
            f.Top = Sea + math.lerp(CliffMin, CliffMax, U(f.Hash, RollPeak));
            f.Depth = math.lerp(BayMin, BayMax, U(f.Hash, RollLagoon));
            f.Radius = f.ShapeRadius + (int)SkirtSpan;
        }

        /// <summary>
        ///     1 for an island that lifts the land (<see cref="Feature.Foot" /> above 0), else 0: the land channel is the share
        ///     of the lift, and the graph lifts the continentalness by that share of the way up to <see cref="LiftTarget" />
        ///     (never past it), so every column of the island gets the same land biome band whatever its own ocean depth.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Lifts(in Feature f){
            return f.Foot > 0f ? 1f : 0f;
        }

        /// <summary>The radius of the active shield's lava lake (the columns that take its level).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float LakeRadius(in Feature f){
            return f.Crater + PitBand / 2f;
        }

        // ---- The channels -----------------------------------------------------------------------------------------------

        /// <summary>Under the sea past the coast or the base: from <paramref name="h0" /> at distance <paramref name="v" /> beyond it.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Submarine(in Feature f, float h0, float v, float slope, float span){
            float q = v / math.max(1f, span);
            return h0 - slope * v - SkirtDrop * q * q;
        }

        /// <summary>
        ///     The pseudo-angle of unit direction (<paramref name="c" />, <paramref name="s" />) in [0, 4): monotone in the angle,
        ///     without trigonometry.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float PseudoAngle(float c, float s){
            float p = s / math.max(1e-6f, math.abs(c) + math.abs(s));
            return c >= 0f ? s >= 0f ? p : 4f + p : 2f - p;
        }

        /// <summary>The atoll's islet noise in direction (<paramref name="c" />, <paramref name="s" />): a periodic 1D gradient noise round the ring, about −1…1.</summary>
        public static float Islets(in Feature f, float c, float s){
            int n = IsletCellsMin + (int)(FeatureList.Roll(f.Hash, RollIsletCells) % (uint)(IsletCellsMax - IsletCellsMin + 1));
            float x = PseudoAngle(c, s) * (n / 4f);
            float cell = math.floor(x), q = x - cell;
            int i0 = (int)cell % n, i1 = (i0 + 1) % n;
            float g0 = 2f * U(f.Hash, RollIslet0 + i0) - 1f, g1 = 2f * U(f.Hash, RollIslet0 + i1) - 1f;
            float t = q * q * q * (q * (q * 6f - 15f) + 10f);
            float a = g0 * q, b = g1 * (q - 1f);
            return 2f * (a + (b - a) * t);
        }

        /// <summary>The island's stretched distance (DEC-565's outline): r · R / outline, so the outline maps to R.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Stretch(in Feature f, float c, float s, float r, float lobe, float from, out float share){
            VolcanoShapes.Harmonics(f, c, s, out float lobes, out share);
            if (r <= from) return r;
            float radius = f.ShapeRadius, outline = radius * (1f - lobe * lobes);
            return from + (r - from) * (radius - from) / (outline - from);
        }

        /// <summary>
        ///     The channels of sea volcano <paramref name="f" /> (a row of <paramref name="shape" />) at (<paramref name="dx" />,
        ///     <paramref name="dz" />) from its centre, distance <paramref name="r" /> inside its list radius, into
        ///     <paramref name="channels" />: the cone in S (absolute), the crater share (the shape itself where 1), weight,
        ///     distance, the lift and the activity. Returns whether the column lies on the island (its kind's reach).
        /// </summary>
        public static unsafe bool Channels(in Feature f, FeatureShape shape, float dx, float dz, float r, float* channels){
            float c = r > 1e-3f ? dx / r : 1f, s = r > 1e-3f ? dz / r : 0f;
            float radius = f.ShapeRadius, span = f.Radius - radius;
            float cone, crater = 0f, weight, land = 0f, distance, reach;
            byte form = shape == FeatureShape.Hotspot ? f.Variant : (byte)255;
            if (shape == FeatureShape.CraterIsland){
                cone = CraterIslandCone(f, dx, dz, r, c, s, out crater, out weight, out land);
                distance = math.min(1f, r / radius);
                reach = LiftEnd * radius;
            }
            else if (shape == FeatureShape.Seamount){
                float rs = Stretch(f, c, s, r, SeamountLobe, f.Crater, out _);
                if (rs <= f.Crater) cone = f.Top;
                else if (rs <= radius){
                    float u = (rs - f.Crater) / (radius - f.Crater), p = 2.2f * u / (1f + 1.2f * u);
                    cone = f.Top - (f.Top - (f.BaseY - 8f)) * p;
                }
                else cone = Submarine(f, f.BaseY - 8f, rs - radius, SubSlope, span);

                weight = .2f * (1f - math.min(1f, rs / radius));
                distance = math.min(1f, rs / radius);
                reach = radius;
            }
            else if (form == Atoll){
                VolcanoShapes.Harmonics(f, c, s, out float lobes, out _);
                float ring = f.Crater * (1f - AtollLobe * lobes), half = f.Notch / 2f, a = r - ring;
                if (math.abs(a) <= half){
                    // An islet: a mound flat on the ring's middle, its top 0.5…2.5 over the sea by the noise, down to the reef flat
                    // at the ring's edges and where the noise falls under the threshold (the gaps).
                    float n = (Islets(f, c, s) - IsletThreshold) / IsletRamp;
                    float h = IsletLow + (IsletHigh - IsletLow) * math.saturate(n);
                    float amount = math.min(1f, 2f * (1f - a * a / (half * half))) * math.saturate(3f * n);
                    cone = Sea - ReefFlat + (h + ReefFlat) * amount;
                }
                else if (a < 0f) cone = Sea - ReefFlat - (f.Depth - ReefFlat) * Smooth(0f, LagoonRim, -a - half);
                else cone = Submarine(f, Sea - ReefFlat, a - half, ReefFront, span);

                crater = a <= half + 2f ? 1f : 1f - Smooth(half + 2f, half + 10f, a);
                weight = a <= half + 6f ? 1f : 1f - Smooth(half + 6f, half + 30f, a);
                // The lift stays where the ring's own surface holds (crater 1): a lifted column past it would grow the coast's hills.
                land = Lifts(f) * (1f - Smooth(half - 4f, half + 2f, math.abs(a)));
                distance = math.min(1f, r / radius);
                reach = ring + half + 24f;
            }
            else if (form == Guyot){
                if (r <= radius){
                    float q = r / radius;
                    cone = f.Top - 2f * q * q;
                }
                else cone = Submarine(f, f.Top - 2f, r - radius, GuyotSlope, span);

                weight = r <= radius - 8f ? 1f : 1f - Smooth(radius - 8f, radius + 10f, r);
                distance = math.min(1f, r / radius);
                reach = radius;
            }
            else{
                // The shield, forested and eroded islands: a dome over the irregular outline.
                bool shield = form == Shield, eroded = form == Eroded;
                float rin = shield ? f.Crater + PitBand : 0f;
                float rs = Stretch(f, c, s, r, IslandLobe, rin, out _);
                float top = f.Top;
                if (shield && r < f.Crater){
                    float q = r / f.Crater, floor = top - f.Depth;
                    cone = floor + (top - floor) * q * q;
                }
                else if (shield && r <= rin) cone = top;
                else if (eroded){
                    float rc = radius - CliffWidth;
                    if (rs <= rc){
                        float u = rs / rc;
                        cone = top - (1f - CliffTop) * (top - Sea) * u * u - VolcanoShapes.Gullies(f, dx, dz, r, .12f * radius, u);
                    }
                    else if (rs <= radius) cone = math.lerp(Sea + CliffTop * (top - Sea), Sea - CliffFoot, (rs - rc) / CliffWidth);
                    else cone = Submarine(f, Sea - CliffFoot, rs - radius, SubSlope, span);
                }
                else if (rs <= radius){
                    float u = (rs - rin) / (radius - rin), u2 = u * u;
                    cone = Sea + (top - Sea) * (1f - u2) * (1f - .4f * u2);
                    if (!shield) cone -= VolcanoShapes.Gullies(f, dx, dz, r, .12f * radius, u);
                }
                else cone = Submarine(f, Sea, rs - radius, SubSlope, span);

                float u1 = math.min(1f, rs / radius);
                if (shield) crater = r <= rin ? 1f : 1f - math.saturate((r - rin) / PitBand);
                // The island's own shape holds over its land: the terrain's peaks and noise fade out there (weight 1), and
                // come back over the submarine slope, so the island stays the gentle shape drawn and not the lifted hills.
                weight = 1f - Smooth(IslandWeightFull * radius, IslandWeightEnd * radius, rs);

                land = Lifts(f) * (1f - Smooth(LiftFull * radius, LiftEnd * radius, rs));
                distance = u1;
                reach = LiftEnd * radius;
                r = rs;
            }

            channels[GraphInputs.Cone] = math.max(channels[GraphInputs.Cone], cone);
            channels[GraphInputs.Crater] = math.max(channels[GraphInputs.Crater], crater);
            channels[GraphInputs.Weight] = math.max(channels[GraphInputs.Weight], weight);
            channels[GraphInputs.Distance] = math.min(channels[GraphInputs.Distance], distance);
            channels[GraphInputs.Land] = math.max(channels[GraphInputs.Land], land);
            if (r >= reach) return false;
            channels[GraphInputs.Activity] = math.max(channels[GraphInputs.Activity], f.Activity + 1);
            if (shape == FeatureShape.Hotspot && f.Variant == Shield) channels[GraphInputs.Ribbon] = math.min(channels[GraphInputs.Ribbon], Flows(f, dx, dz, r));
            return true;
        }

        /// <summary>
        ///     The active shield's fresh lava flows (DEC-557): from the pit's rim down the cone in about
        ///     <see cref="FlowChance" /> of eight directions, each turned by the hash (a tangent turn, no angle), as long as
        ///     <see cref="FlowLengthMin" />…<see cref="FlowLengthMax" /> of the flank, widening and wiggling downslope like a
        ///     volcano's ribbons (<see cref="VolcanoShapes.Wiggle" />). Returns the nearest flow's distance from its centre line in
        ///     half widths: under 1 inside a flow, <see cref="GraphInputs.NoRibbon" /> far from every flow.
        /// </summary>
        public static float Flows(in Feature f, float dx, float dz, float r){
            float rin = f.Crater + PitBand, span = LiftEnd * f.ShapeRadius - rin;
            if (r < rin - FlowWidth || span <= 0f) return GraphInputs.NoRibbon;
            float best = GraphInputs.NoRibbon;
            for (int k = 0; k < 8; k++){
                if (U(f.Hash, RollFlow0 + k) >= FlowChance) continue;
                float2 b = Compass(k);
                float j = FlowTurn * (2f * U(f.Hash, RollFlowTurn0 + k) - 1f);
                float2 u = new float2(b.x - b.y * j, b.y + b.x * j) / math.sqrt(1f + j * j);
                float t = u.x * dx + u.y * dz - rin, length = span * math.lerp(FlowLengthMin, FlowLengthMax, U(f.Hash, RollFlowLength0 + k));
                if (t < -FlowWidth || t > length) continue;
                float along = math.max(t, 0f), width = FlowWidth + FlowGrowth * along, reach = math.min(FlowWiggle, .12f * along);
                float side = u.x * dz - u.y * dx;
                if (math.abs(side) > reach + width + 1f) continue;
                float s = side - reach * VolcanoShapes.Wiggle(f, k, t);
                float tongue = math.max(0f, t - (length - width)) + math.max(0f, -t);
                best = math.min(best, math.sqrt(s * s + tongue * tongue) / width);
            }

            return best;
        }

        /// <summary>Unit vector <paramref name="k" /> of the eight compass directions, by a table (no angle).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float2 Compass(int k){
            const float d = .70710678f;
            switch (k & 7){
                case 0: return new float2(0f, 1f);
                case 1: return new float2(d, d);
                case 2: return new float2(1f, 0f);
                case 3: return new float2(d, -d);
                case 4: return new float2(0f, -1f);
                case 5: return new float2(-d, -d);
                case 6: return new float2(-1f, 0f);
                default: return new float2(-d, d);
            }
        }

        /// <summary>
        ///     The crater island's cone at a column: the bay's flat floor, the inner wall (a cliff over <see cref="BayWall" />
        ///     blocks), the crest band, the outer slope down to the sea at R, the submarine slope; a horseshoe's ring is low and
        ///     under the sea toward its direction; a dormant one's young cone stands in the bay. The crater share holds bay,
        ///     wall and crest exact; the lift covers the ring.
        /// </summary>
        private static float CraterIslandCone(in Feature f, float dx, float dz, float r, float c, float s, out float crater, out float weight, out float land){
            float radius = f.ShapeRadius, bay = f.Crater, wall = bay + BayWall, band = wall + CrestBand;
            VolcanoShapes.Harmonics(f, c, s, out _, out float share);
            float crest = Sea + (f.Top - Sea) * (.6f + .4f * share);
            if (f.Variant == Horseshoe){
                float along = f.Dir.x * c + f.Dir.y * s;
                crest = math.lerp(crest, Sea - .5f * f.Depth, Smooth(.75f, .92f, along));
            }

            float floor = Sea - f.Depth, cone;
            if (r < bay) cone = floor + .3f * f.Depth * Smooth(bay - 12f, bay, r);
            else if (r < wall) cone = math.lerp(floor + .3f * f.Depth, crest, (r - bay) / BayWall);
            else if (r < band) cone = crest;
            else if (r <= radius){
                float u = (r - band) / (radius - band), p = 2f * u / (1f + u);
                cone = crest + (Sea - 1f - crest) * p;
            }
            else cone = Submarine(f, Sea - 1f, r - radius, SubSlope, f.Radius - radius);

            if (f.Activity != VolcanoShapes.Extinct){
                // The young cone: off the centre across the bay, an island in it.
                float2 side = new float2(-f.Dir.y, f.Dir.x) * (U(f.Hash, RollConeSide) < .5f ? -1f : 1f);
                float2 centre = side * (.3f * bay);
                float rc = math.lerp(YoungConeMin, YoungConeMax, U(f.Hash, RollCone));
                float hc = math.lerp(YoungConeHeightMin, YoungConeHeightMax, U(f.Hash, RollConeHeight));
                float ex = dx - centre.x, ez = dz - centre.y, d = math.sqrt(ex * ex + ez * ez);
                if (d < rc) cone = math.max(cone, Sea + hc - (hc + f.Depth) * d / rc);
            }

            crater = r <= band + 4f ? 1f : 1f - Smooth(band + 4f, band + 14f, r);
            weight = r <= band + 4f ? 1f : 1f - Smooth(band + 4f, band + 30f, r);
            land = Lifts(f) * Smooth(bay - 24f, bay - 4f, r) * (1f - Smooth(radius, LiftEnd * radius, r));
            return cone;
        }

        /// <summary>The share of plants sea volcano <paramref name="f" /> keeps at distance <paramref name="r" />: an active shield none on its summit, then half; the rest all.</summary>
        public static float FloraKeep(in Feature f, FeatureShape shape, float r){
            if (shape != FeatureShape.Hotspot || f.Variant != Shield || f.ShapeRadius <= 0) return 1f;
            float u = r / f.ShapeRadius;
            if (u >= LiftEnd) return 1f;
            return ActiveKeep * Smooth(ActiveBare, ActiveSparse, u);
        }
    }
}
