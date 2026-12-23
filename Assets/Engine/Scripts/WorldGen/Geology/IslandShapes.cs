using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Noise;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The sea volcanoes (§10.18, DEC-538, DEC-736): the islands of a hot-spot chain by age. Their record fields from the hash, the channels they draw at a column, and the chain's members. Every
    ///     height is absolute in the pre-knee coordinate S, where the sea lies at <see cref="Sea" />. An island lifts the
    ///     continentalness to <see cref="LiftTarget" /> over its land (<see cref="GraphInputs.Land" />, DEC-537), so the
    ///     biome lookup picks a land biome by climate and the rules lay beaches. Arithmetic, square roots and divisions only,
    ///     so every chunk and every tool computes the same bits.
    ///     <para>
    ///         The record fields: <see cref="Feature.Variant" /> the age of a chain island (<see cref="Shield" />,
    ///         <see cref="Forested" />, <see cref="Guyot" />); <see cref="Feature.Activity" /> as the volcanoes' (the shield
    ///         active); <see cref="Feature.Top" /> the peak or the guyot's top; <see cref="Feature.Foot" /> the continentalness
    ///         lift; <see cref="Feature.Crater" /> the summit pit's radius; <see cref="Feature.Depth" /> the pit's depth;
    ///         <see cref="Feature.Notch" /> the island's size share along the chain (the young end ¾, the next 1, 0 the smallest).
    ///     </para>
    /// </summary>
    public static class IslandShapes{
        /// <summary>The sea level in S (the shipped water level; the knee is the identity below 300).</summary>
        public const float Sea = 127f;

        /// <summary>
        ///     The ages of a chain's islands (<see cref="Feature.Variant" />), from the young end of the line: the active
        ///     shield first, then dormant forested islands, the last of three or more sunk under the sea.
        /// </summary>
        public const byte Shield = 0, Forested = 1, Guyot = 2;

        /// <summary>The chain (DEC-538, DEC-740): 3…5 islands 220…320 apart; the parent is the slot (n − 1) / 2.</summary>
        public const int ChainMin = 3, ChainMax = 5;

        public const float ChainSpacingMin = 220f, ChainSpacingMax = 320f;

        /// <summary>The line's directions tried: 8, π / 8 apart from the parent's direction (DEC-740).</summary>
        public const int ChainDirections = 8;

        /// <summary>A member island is kept only where its centre lies in open ocean (unlifted C under this, §10.18).</summary>
        public const float MemberOcean = -.455f;

        /// <summary>
        ///     The coast clearance (DEC-873): the <see cref="ClearPoints" /> points <see cref="ClearRadius" /> round an island's
        ///     centre must all lie in deep ocean (unlifted C under <see cref="ClearOcean" />), or the island is dropped; a chain
        ///     whose middle island fails is dropped whole.
        /// </summary>
        public const int ClearPoints = 8, ClearRadius = 400;

        public const float ClearOcean = -.2f;

        /// <summary>
        ///     Point <paramref name="k" /> of the clearance ring round <paramref name="centre" /> (a lattice column): whole
        ///     offsets on the lattice, so every point is one the point program may read.
        /// </summary>
        public static int2 ClearPoint(int2 centre, int k){
            const int d = 284; // ClearRadius / √2 on the lattice
            switch (k & 7){
                case 0: return centre + new int2(ClearRadius, 0);
                case 1: return centre + new int2(d, d);
                case 2: return centre + new int2(0, ClearRadius);
                case 3: return centre + new int2(-d, d);
                case 4: return centre + new int2(-ClearRadius, 0);
                case 5: return centre + new int2(-d, -d);
                case 6: return centre + new int2(0, -ClearRadius);
                default: return centre + new int2(d, -d);
            }
        }

        /// <summary>Whether the <see cref="ClearPoints" /> unlifted continentalness values at <paramref name="values" /> all lie in deep ocean (NaN fails).</summary>
        public static unsafe bool Clear(float* values){
            for (int k = 0; k < ClearPoints; k++)
                if (!(values[k] < ClearOcean))
                    return false;
            return true;
        }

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
        ///     The sizes (DEC-736 as slimmed): the young end still grows (<see cref="YoungShare" />), the island after it is the
        ///     largest with radius <see cref="LargeRadiusMin" />…<see cref="LargeRadiusMax" />, and the rest shrink to the last one over the sea's
        ///     <see cref="SmallRadiusMin" />…<see cref="SmallRadiusMax" />; a peak is that share of the radius over the sea,
        ///     at least <see cref="PeakMin" />. The guyot's top radius and its depth under the sea.
        /// </summary>
        public const float LargeRadiusMin = 75f, LargeRadiusMax = 90f, SmallRadiusMin = 15f, SmallRadiusMax = 25f;

        /// <summary>The young end's size share: smaller than the island after it, and no radius in common with a share of 1 or ½.</summary>
        public const float YoungShare = .75f;

        public const float PeakShareMin = .22f, PeakShareMax = .35f, PeakMin = 4f;
        public const float GuyotTopMin = 15f, GuyotTopMax = 30f, GuyotDepthMin = 15f, GuyotDepthMax = 35f;

        /// <summary>The least margin under the sea of a guyot's top, and the least rise over the floor.</summary>
        public const float GuyotMargin = 12f, MinRise = 8f;

        /// <summary>The active shield's summit pit (a lava lake under its rim) and the flat band round it.</summary>
        public const float PitMin = 6.5f, PitMax = 9f, PitDepthMin = 5f, PitDepthMax = 7f, PitBand = 4f;

        public const int PitLavaMargin = 2;

        /// <summary>
        ///     The coast (<see cref="IslandCoast" />): its mean distance in shares of R, how far the hashed skew pushes it to one
        ///     side (so the summit lies off the island's middle), the least and most shares of the double and triple waves
        ///     round it, and the bounds of the sum.
        /// </summary>
        public const float CoastMean = .86f, CoastSkew = .19f, CoastTwoMin = .05f, CoastTwoMax = .14f, CoastThreeMin = .03f, CoastThreeMax = .09f, CoastLeast = .5f,
            CoastMost = 1.06f;

        /// <summary>
        ///     The bays, headlands, ridges and valleys: position noise on the stretched distance, its reach and its wavelength
        ///     in shares of R (a wavelength at least so many blocks), growing in over <see cref="NoiseRamp" /> of R past the pit.
        /// </summary>
        public const float BigReach = .3f, BigSpan = .55f, BigSpanMin = 16f, SmallReach = .09f, SmallSpan = .2f, SmallSpanMin = 9f, NoiseRamp = .45f;

        /// <summary>No coast lies past this share of R: from 1 to it the noise fades to the plain distance.</summary>
        public const float CoastEnd = 1.25f;

        /// <summary>
        ///     The rocky headlands: the half width as the chord of the unit circle, the share of R they stand out by, and the
        ///     height of the ledge over their shore, at most this share of the island's own.
        /// </summary>
        public const float CragWidthMin = .38f, CragWidthMax = .58f, CragOut = .1f, CragHeight = 7f, CragShare = .32f, CragEdge = 6f;

        /// <summary>The slopes: concave toward the coast by up to this much where the slow noise (this span, in shares of R) says so, else a dome.</summary>
        public const float SlopeSag = .65f, SlopeSpan = .9f;

        /// <summary>
        ///     Past the coast (or the base) every shape falls under the sea by <see cref="SubSlope" /> per block and a
        ///     further <see cref="SkirtDrop" /> by <see cref="SkirtSpan" /> past R, where it lies far under the floor; every
        ///     island draws its shape out to there (<see cref="Reach" />), the chain's middle island too.
        /// </summary>
        public const float SubSlope = .35f, GuyotSlope = .55f, SkirtDrop = 60f, SkirtSpan = 150f;

        /// <summary>
        ///     The largest list radius of a chain island, how far an island's centre may lie from the chain's middle one, and the largest list radius of a whole chain round it, with the lattice snap
        ///     of a slot's centre (the row's RadiusMax must cover it).
        /// </summary>
        public const int IslandReachMax = 90 + 150 + 1, ChainCentreMax = 2 * 320 + GraphLimits.LatticeStride - 1, ChainReachMax = ChainCentreMax + IslandReachMax;

        /// <summary>The flora on an active shield: none to this share of R, then up to <see cref="ActiveKeep" />.</summary>
        public const float ActiveBare = .35f, ActiveSparse = .8f, ActiveKeep = .2f;

        /// <summary>The share of its trees a sea island keeps in a sparse biome (the cold seas' look: none).</summary>
        public const float SparseKeep = 0f;

        /// <summary>The island kind's reach as a share of the island's own (the lift's end): past it the beach is the sea's.</summary>
        public const float KindReach = 1.25f;

        /// <summary>
        ///     The summit distance of a shield, for its black summit: <see cref="SummitPit" /> at the pit's edge and twice that,
        ///     where the bare rock ends, <see cref="SummitNarrow" />…<see cref="SummitWide" /> of R farther out, by a noise of the
        ///     direction alone (<see cref="SummitLobes" /> is its circle). So the rock runs down in tongues, and none of it lies
        ///     apart from the pit. Past <see cref="SummitEnd" /> widths no tongue reaches, so the noise is left out there.
        /// </summary>
        public const float SummitPit = .15f, SummitNarrow = .03f, SummitWide = .3f, SummitLobes = 1.1f, SummitEnd = 1.5f;

        /// <summary>The share of the palms a warm island drops, so its coast is not a wall of palms.</summary>
        public const float PalmDrop = .2f;

        /// <summary>
        ///     The active shield's flow (<see cref="Flows" />): the chance it has one (in one of eight directions) and the hashed
        ///     turn (a tangent). The lake spills over the pit's rim into one stem; <see cref="ForkMin" />…<see cref="ForkMax" /> of the way down it
        ///     forks into two or, with <see cref="ThirdArm" />, three arms that part by <see cref="ArmSpreadMin" />…<see cref="ArmSpreadMax" />
        ///     blocks a block. One arm reaches the sea floor, the others end between <see cref="ArmLengthMin" /> and 1 of the way. The half widths of the
        ///     stem and the arms swing by <see cref="FlowSwing" /> along them, and each wiggles by up to <see cref="FlowWiggle" />.
        /// </summary>
        public const float FlowChance = .6f, FlowTurn = .3f, FlowStem = 2.6f, FlowArmMin = 1.4f, FlowArmMax = 2.1f, ForkMin = .14f, ForkMax = .26f,
            ThirdArm = .45f, ArmSpreadMin = .36f, ArmSpreadMax = .62f, ArmLengthMin = .6f, FlowWiggle = 4f, FlowSwing = .4f;

        /// <summary>The open lava on the flow: so many blocks from the pit's rim down it, over the last of them in clots.</summary>
        public const float FlowLavaMin = 5f, FlowLavaMax = 11f;

        /// <summary>The outlet of the pit's lava lake, as <see cref="VolcanoShapes.SpillHalf" />.</summary>
        public const float SpillHalf = 4f, SpillBank = 5f;

        /// <summary>The roll indices of the islands' own fields (the list's rolls end at 39).</summary>
        private const int RollSize = 48, RollPeak = 49, RollPit = 50, RollPitDepth = 51, RollCount = 57, RollSpacing = 58, RollYoung = 59, RollMember0 = 60,
            RollFlow0 = 100, RollFlowTurn0 = 110, RollFlowOne = 130, RollFork = 131, RollArm0 = 132, RollFlowLava = 144;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float U(uint hash, int roll){
            return (FeatureList.Roll(hash, roll) & 0xFFFFFF) / 16777216f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float Smooth(float from, float to, float x){
            float t = math.saturate((x - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Whether the feature row shape <paramref name="shape" /> draws a sea volcano.</summary>
        public static bool IsIsland(byte shape){
            return shape == (byte)FeatureShape.Hotspot;
        }

        // ---- The chain -------------------------------------------------------------------------------------------------

        /// <summary>The number of island slots of the chain round parent <paramref name="f" />: 3…5.</summary>
        public static int ChainCount(in Feature f){
            return ChainMin + (int)(FeatureList.Roll(f.Hash, RollCount) % (uint)(ChainMax - ChainMin + 1));
        }

        /// <summary>The distance between two neighbouring islands of the chain: 220…320.</summary>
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

        /// <summary>
        ///     The age of the island at place <paramref name="index" /> from the young end among the <paramref name="kept" />
        ///     ones (AD-194): the first the shield, the last of three or more a guyot, the rest forested.
        /// </summary>
        public static byte Age(int index, int kept){
            if (index == 0) return Shield;
            return kept >= 3 && index == kept - 1 ? Guyot : Forested;
        }

        /// <summary>
        ///     The size share of the island at place <paramref name="index" /> among the <paramref name="kept" /> ones: the
        ///     still growing young end <see cref="YoungShare" />, the next one 1, down to 0 at the last island over the sea
        ///     (the guyot keeps 0).
        /// </summary>
        public static float SizeShare(int index, int kept){
            if (index == 0) return YoungShare;
            int over = kept >= 3 ? kept - 1 : kept;
            if (index >= over) return 0f;
            if (index == 1 || over <= 2) return 1f;
            return 1f - (index - 1) / (float)(over - 2);
        }

        /// <summary>
        ///     The member island of slot <paramref name="k" /> of the chain round <paramref name="parent" /> (list index
        ///     <paramref name="parentIndex" />), with age <paramref name="age" /> and size share <paramref name="share" />, at
        ///     <paramref name="centre" />: its own hash and direction; its sizes come with <see cref="Island" />.
        /// </summary>
        public static Feature Member(in Feature parent, int parentIndex, int k, byte age, float share, int2 centre){
            uint h = FeatureList.Roll(parent.Hash, RollMember0 + k);
            return new Feature{
                Type = parent.Type, Centre = centre, Hash = h, BaseY = float.NaN, Variant = age, Notch = share, Member = (byte)(k + 1),
                Parent = (short)parentIndex, Dir = FeatureList.Direction(h), Level = -1
            };
        }

        // ---- The records ------------------------------------------------------------------------------------------------

        /// <summary>
        ///     A chain island's fields from its age (<see cref="Feature.Variant" />), its size share (<see cref="Feature.Notch" />),
        ///     its base height (the floor, NaN when unknown) and <paramref name="cu" />, the unlifted continentalness at its
        ///     centre (for the lift): shape radius, list radius, heights, activity and the active shield's lava lake.
        /// </summary>
        public static void Island(ref Feature f, float cu){
            float lift = math.isnan(cu) ? 0f : math.max(0f, LiftTarget - cu);
            f.Level = -1;
            f.Fluid = (byte)LocalFluidKind.None;
            f.Foot = lift;
            float u = U(f.Hash, RollSize), radius;
            if (f.Variant == Guyot){
                radius = math.lerp(GuyotTopMin, GuyotTopMax, u);
                float top = Sea - math.lerp(GuyotDepthMin, GuyotDepthMax, U(f.Hash, RollPeak));
                if (!math.isnan(f.BaseY)) top = math.max(top, f.BaseY + MinRise);
                f.Top = math.min(top, Sea - GuyotMargin);
                f.Foot = 0f;
                f.Activity = VolcanoShapes.Extinct;
            }
            else{
                radius = math.lerp(math.lerp(SmallRadiusMin, SmallRadiusMax, u), math.lerp(LargeRadiusMin, LargeRadiusMax, u), math.saturate(f.Notch));
                f.Top = Sea + math.max(PeakMin, radius * math.lerp(PeakShareMin, PeakShareMax, U(f.Hash, RollPeak)));
                f.Activity = VolcanoShapes.Dormant;
                if (f.Variant == Shield){
                    f.Crater = math.lerp(PitMin, PitMax, U(f.Hash, RollPit));
                    f.Depth = math.lerp(PitDepthMin, PitDepthMax, U(f.Hash, RollPitDepth));
                    f.Activity = VolcanoShapes.Active;
                    f.Fluid = (byte)LocalFluidKind.Lava;
                    f.Level = (short)((int)math.floor(f.Top) - PitLavaMargin);
                }
            }

            f.ShapeRadius = (int)math.round(radius);
            f.Radius = f.ShapeRadius + (int)SkirtSpan;
        }

        /// <summary>
        ///     How far an island draws its shape: <see cref="SkirtSpan" /> past its shape radius, the same for a chain's middle
        ///     island, whose list radius also covers its members.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Reach(in Feature f){
            return f.ShapeRadius + SkirtSpan;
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

        /// <summary>How high the ledge over the shore of a rocky headland of <paramref name="f" /> stands.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Cliff(in Feature f){
            return math.min(CragHeight, CragShare * (f.Top - Sea));
        }

        /// <summary>
        ///     The channels of sea volcano <paramref name="f" /> (a row of <paramref name="shape" />) at (<paramref name="dx" />,
        ///     <paramref name="dz" />) from its centre, distance <paramref name="r" /> inside <see cref="Reach" />, into
        ///     <paramref name="channels" />: the cone in S (absolute), the crater share (the shape itself where 1), weight,
        ///     distance, the lift and the activity; the flow channel only when <paramref name="columns" />. Returns whether the
        ///     column lies on the island (its kind's reach).
        /// </summary>
        public static unsafe bool Channels(in Feature f, FeatureShape shape, float dx, float dz, float r, float* channels, bool columns = true){
            float radius = f.ShapeRadius, span = SkirtSpan;
            float cone, crater = 0f, weight, land = 0f, distance, reach;
            if (f.Variant == Guyot){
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
                // The shield and the forested islands: ridges, valleys and uneven slopes over the irregular coast.
                bool shield = f.Variant == Shield;
                float rin = shield ? f.Crater + PitBand : 0f;
                float rs = IslandCoast.Of(f).Distance(dx, dz, r, out float crag);
                float uneven = math.saturate(.5f + .9f * SeededSimplex.Noise(new float2(dx, dz) / (SlopeSpan * radius), f.Hash, HashSalts.IslandCoast + 2u));
                float top = f.Top;
                if (shield && r < f.Crater){
                    float q = r / f.Crater, floor = top - f.Depth;
                    cone = floor + (top - floor) * q * q;
                }
                else if (shield && r <= rin) cone = top;
                else if (rs <= radius){
                    float u = (rs - rin) / (radius - rin), u2 = u * u;
                    float sag = uneven * (1f - crag);
                    cone = Sea + (top - Sea) * (1f - u2) * (1f - .4f * u2) * (1f - SlopeSag * sag * u);
                    // A rocky headland ends in a ledge over the water.
                    cone = math.min(top, cone + Cliff(f) * crag * Smooth(0f, CragEdge, radius - rs));
                }
                else cone = Submarine(f, Sea, rs - radius, SubSlope, span);

                // The outlet of the lava lake where the flow leaves it.
                if (shield && f.Fluid == (byte)LocalFluidKind.Lava && cone > f.Level - .5f && HasFlow(f)){
                    float2 way = FlowDirection(f);
                    float side = math.abs(way.x * dz - way.y * dx);
                    if (way.x * dx + way.y * dz > 0f && side < SpillHalf + SpillBank)
                        cone = math.lerp(f.Level - .5f, cone, Smooth(SpillHalf, SpillHalf + SpillBank, side));
                }

                float u1 = math.min(1f, rs / radius);
                if (shield) crater = r <= rin ? 1f : 1f - math.saturate((r - rin) / PitBand);
                // The island's own shape holds over its land: the terrain's peaks and noise fade out there (weight 1), and
                // come back over the submarine slope, so the island stays the gentle shape drawn and not the lifted hills.
                weight = 1f - Smooth(IslandWeightFull * radius, IslandWeightEnd * radius, rs);

                land = Lifts(f) * (1f - Smooth(LiftFull * radius, LiftEnd * radius, rs));
                distance = !shield ? u1 : r <= rin ? SummitPit * r / rin : math.min(1f, SummitPit * (1f + (r - rin) / (radius * Summit(f, dx, dz, r - rin, r))));
                reach = LiftEnd * radius;
                r = rs;
            }

            channels[GraphInputs.Cone] = math.max(channels[GraphInputs.Cone], cone);
            channels[GraphInputs.Crater] = math.max(channels[GraphInputs.Crater], crater);
            channels[GraphInputs.Weight] = math.max(channels[GraphInputs.Weight], weight);
            channels[GraphInputs.Distance] = math.min(channels[GraphInputs.Distance], distance);
            channels[GraphInputs.Land] = math.max(channels[GraphInputs.Land], land);
            // The island's kind reaches a little past its lift, so the surface rules dress its whole beach.
            if (r >= KindReach * reach) return false;
            // As far as its kind: the beach of a young island is black to its last headland.
            channels[GraphInputs.Activity] = math.max(channels[GraphInputs.Activity], f.Activity + 1);
            if (r >= reach) return true;
            if (columns && f.Variant == Shield){
                float flow = Flows(f, dx, dz, math.sqrt(dx * dx + dz * dz), out float t);
                channels[GraphInputs.Ribbon] = math.min(channels[GraphInputs.Ribbon], flow);
                float open = FlowLava(f);
                if (flow < 2f && t < open){
                    float q = math.max(0f, t) / open, lava = flow / LavaShare(q);
                    channels[GraphInputs.Lava] = math.min(channels[GraphInputs.Lava], lava < 1f && VolcanoShapes.Open(f, q, t, dx + dz) ? lava : math.max(flow, 1.5f));
                }
            }

            return true;
        }

        /// <summary>How far the bare summit of <paramref name="f" /> runs down from the pit toward (<paramref name="dx" />, <paramref name="dz" />), in shares of R.</summary>
        private static float Summit(in Feature f, float dx, float dz, float past, float r){
            if (past > SummitEnd * SummitWide * f.ShapeRadius) return SummitWide;
            float lobe = SeededSimplex.Noise(new float2(dx, dz) * (SummitLobes / r), f.Hash, HashSalts.IslandCoast + 3u);
            return math.lerp(SummitNarrow, SummitWide, math.saturate(.5f + .9f * lobe));
        }

        /// <summary>
        ///     Whether the active shield has its one fresh lava flow (DEC-557), with <see cref="FlowChance" />.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasFlow(in Feature f){
            return f.Variant == Shield && U(f.Hash, RollFlowOne) < FlowChance;
        }

        /// <summary>The unit direction from the centre of <paramref name="f" /> its flow runs in (<see cref="Flows" />); meaningless without one.</summary>
        public static float2 FlowDirection(in Feature f){
            int k = (int)(U(f.Hash, RollFlow0) * 8f) & 7;
            float2 b = Compass(k);
            float j = FlowTurn * (2f * U(f.Hash, RollFlowTurn0 + k) - 1f);
            return new float2(b.x - b.y * j, b.y + b.x * j) / math.sqrt(1f + j * j);
        }

        /// <summary>How far the open lava runs down the flow of <paramref name="f" /> from the pit's rim.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FlowLava(in Feature f){
            return math.lerp(FlowLavaMin, FlowLavaMax, U(f.Hash, RollFlowLava));
        }

        /// <summary>
        ///     The open lava's half width as a share of the flow's, at <paramref name="q" /> of its length: it leaves the lake wide
        ///     and narrows to a tongue.
        /// </summary>
        public static float LavaShare(float q){
            return math.lerp(1.35f, .4f, Smooth(0f, 1f, q));
        }

        /// <summary>
        ///     The active shield's fresh lava flow (DEC-557), if <see cref="HasFlow" />: from the pit's lava over its rim down the
        ///     cone in one of eight directions, turned by the hash (a tangent turn, no angle), first one stem and then two or
        ///     three arms with land between them, over the coast and into the sea to the lift's end. Returns the distance from
        ///     the nearest centre line in half widths: under 1 inside the flow, <see cref="GraphInputs.NoRibbon" /> far from it;
        ///     <paramref name="t" /> is how far down from the pit's rim the point lies.
        /// </summary>
        public static float Flows(in Feature f, float dx, float dz, float r, out float t){
            float rin = f.Crater + PitBand, span = LiftEnd * f.ShapeRadius - rin;
            t = 0f;
            if (r < f.Crater / 2f || span <= 0f || !HasFlow(f)) return GraphInputs.NoRibbon;
            float2 u = FlowDirection(f);
            t = u.x * dx + u.y * dz - rin;
            if (t < -PitBand - f.Crater / 2f || t > span) return GraphInputs.NoRibbon;
            float side = u.x * dz - u.y * dx, along = math.max(t, 0f), fork = span * math.lerp(ForkMin, ForkMax, U(f.Hash, RollFork));
            float past = math.max(0f, along - fork), reach = math.min(FlowWiggle, .12f * along);
            if (math.abs(side) > ArmSpreadMax * past + reach + 2f * (1f + FlowSwing) * FlowStem + 1f) return GraphInputs.NoRibbon;
            float best = GraphInputs.NoRibbon;
            if (t < fork + FlowStem) best = Arm(f, 40, side, t, reach, FlowStem, t - fork);
            if (past <= 0f) return best;
            int arms = U(f.Hash, RollArm0) < ThirdArm ? 3 : 2, whole = (int)(FeatureList.Roll(f.Hash, RollArm0 + 1) % (uint)arms);
            for (int i = 0; i < arms; i++){
                int roll = RollArm0 + 2 + 3 * i;
                // The middle of three arms runs on straight; the outer ones part from it to either side.
                float spread = arms == 3 && i == 2 ? .2f * U(f.Hash, roll) - .1f : math.lerp(ArmSpreadMin, ArmSpreadMax, U(f.Hash, roll)) * (i == 0 ? -1f : 1f);
                float width = math.lerp(FlowArmMin, FlowArmMax, U(f.Hash, roll + 1));
                float end = i == whole ? span : span * math.lerp(ArmLengthMin, 1f, U(f.Hash, roll + 2));
                // It leaves the stem in a bend, not a corner.
                float aside = spread * past * past / (past + 4f);
                best = math.min(best, Arm(f, 8 * (i + 6), side - aside, t, reach, width, i == whole ? 0f : t - end + width));
            }

            return best;
        }

        /// <summary>
        ///     The distance from the centre line of one piece of the flow in its half widths: <paramref name="side" /> beside it,
        ///     <paramref name="width" /> its half width, <paramref name="over" /> how far past its end (rounded off there).
        /// </summary>
        private static float Arm(in Feature f, int noise, float side, float t, float reach, float width, float over){
            width *= 1f + FlowSwing * VolcanoShapes.Wiggle(f, noise + 1, 4f * t);
            float s = side - reach * VolcanoShapes.Wiggle(f, noise, 2f * t), tongue = math.max(0f, over);
            return math.min(GraphInputs.NoRibbon, math.sqrt(s * s + tongue * tongue) / width);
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

        /// <summary>The palms' share of a warm island's trees: <see cref="PalmInland" /> inland, all from <see cref="PalmCoast" /> R out (DEC-869).</summary>
        public const float PalmInland = .3f, PalmFrom = .3f, PalmCoast = .7f;

        /// <summary>
        ///     The share of the trees of island <paramref name="f" /> (over the sea) at distance <paramref name="r" /> that are
        ///     palms where its land lies in a palm biome: <see cref="PalmInland" /> on its middle, rising to all toward the
        ///     coast; 0 past the lift's end.
        /// </summary>
        public static float PalmShare(in Feature f, float r){
            if (f.ShapeRadius <= 0 || f.Variant == Guyot) return 0f;
            float u = r / f.ShapeRadius;
            if (u >= LiftEnd) return 0f;
            return math.lerp(PalmInland, 1f, Smooth(PalmFrom, PalmCoast, u));
        }

        /// <summary>The share of plants sea volcano <paramref name="f" /> keeps at distance <paramref name="r" />: an active shield none on its summit, then half; the rest all.</summary>
        public static float FloraKeep(in Feature f, FeatureShape shape, float r){
            if (shape != FeatureShape.Hotspot || f.Variant != Shield || f.ShapeRadius <= 0) return 1f;
            float u = r / f.ShapeRadius;
            if (u >= LiftEnd) return 1f;
            return ActiveKeep * Smooth(ActiveBare, ActiveSparse, u);
        }
    }

    /// <summary>
    ///     The coast of a sea island over the sea: a skewed outline with bays and headlands, one or two of them rocky. It holds
    ///     the island's rolls only, so a pass makes it once per island and a single point's sampler for that point;
    ///     <see cref="Distance" /> is what the island's shape, its flow's mouth and the dress read.
    /// </summary>
    public struct IslandCoast{
        private const int RollSkew = 170, RollTwo = 171, RollThree = 172, RollTwoShare = 173, RollThreeShare = 174, RollCrag = 175, RollCragSide = 176, RollCragTurn0 = 177,
            RollCragWidth0 = 179;

        /// <summary>The islands of a shape radius under this one are small: one rocky headland, not two.</summary>
        public const int SmallIsland = 40;

        /// <summary>The headland grows out of the island between these shares of R and is whole this far inside its half width.</summary>
        private const float CragFrom = .35f, CragFull = .75f, CragSoft = .6f;

        private float _radius, _rin, _two, _three;
        private float2 _skew, _p2, _p3, _crag0, _crag1, _width;
        private uint _hash;

        /// <summary>The coast of <paramref name="f" />, a shield or forested island.</summary>
        public static IslandCoast Of(in Feature f){
            IslandCoast o = new(){
                _radius = f.ShapeRadius, _rin = f.Variant == IslandShapes.Shield ? f.Crater + IslandShapes.PitBand : 0f, _hash = f.Hash,
                _skew = VolcanoShapes.Phase(f.Hash, RollSkew), _p2 = VolcanoShapes.Phase(f.Hash, RollTwo), _p3 = VolcanoShapes.Phase(f.Hash, RollThree),
                _two = math.lerp(IslandShapes.CoastTwoMin, IslandShapes.CoastTwoMax, IslandShapes.U(f.Hash, RollTwoShare)),
                _three = math.lerp(IslandShapes.CoastThreeMin, IslandShapes.CoastThreeMax, IslandShapes.U(f.Hash, RollThreeShare)),
                _width = new float2(math.lerp(IslandShapes.CragWidthMin, IslandShapes.CragWidthMax, IslandShapes.U(f.Hash, RollCragWidth0)),
                    math.lerp(IslandShapes.CragWidthMin, IslandShapes.CragWidthMax, IslandShapes.U(f.Hash, RollCragWidth0 + 1)))
            };
            // The rocky headlands lie on either side of the island, off the way of its flow.
            float2 d = IslandShapes.HasFlow(f) ? IslandShapes.FlowDirection(f) : VolcanoShapes.Phase(f.Hash, RollCrag);
            float side = (FeatureList.Roll(f.Hash, RollCragSide) & 1) == 0 ? 1f : -1f;
            o._crag0 = Turned(d, side, IslandShapes.U(f.Hash, RollCragTurn0));
            o._crag1 = f.ShapeRadius < SmallIsland ? o._crag0 : Turned(d, -side, IslandShapes.U(f.Hash, RollCragTurn0 + 1));
            return o;
        }

        /// <summary>The unit vector 85…130 degrees from <paramref name="d" />, to the <paramref name="side" />, by <paramref name="roll" />.</summary>
        private static float2 Turned(float2 d, float side, float roll){
            float2 v = side * new float2(-d.y, d.x) + (.09f - .93f * roll) * d;
            return v / math.sqrt(math.dot(v, v));
        }

        /// <summary>Whether (<paramref name="dx" />, <paramref name="dz" />), <paramref name="r" /> from the centre, lies within <paramref name="margin" /> blocks of a rocky headland's sector.</summary>
        public readonly bool NearCrag(float dx, float dz, float r, float margin){
            if (r < CragFrom * _radius - margin) return false;
            float2 p = new(dx, dz);
            float a = _width.x * r + margin, b = _width.y * r + margin;
            return math.distancesq(p, r * _crag0) < a * a || math.distancesq(p, r * _crag1) < b * b;
        }

        /// <summary>
        ///     The distance of (<paramref name="dx" />, <paramref name="dz" />), <paramref name="r" /> from the centre, stretched so
        ///     that the coast lies at R: <paramref name="r" /> itself on the summit pit and at least that from
        ///     <see cref="IslandShapes.CoastEnd" /> R on. <paramref name="crag" /> is how much of a rocky headland it is, 0…1.
        /// </summary>
        public readonly float Distance(float dx, float dz, float r, out float crag){
            crag = 0f;
            if (r <= _rin || r < 1e-3f) return r;
            float2 n = new float2(dx, dz) / r;
            float c2 = n.x * n.x - n.y * n.y, s2 = 2f * n.x * n.y, c3 = c2 * n.x - s2 * n.y, s3 = s2 * n.x + c2 * n.y;
            float outline = _radius * math.clamp(IslandShapes.CoastMean + IslandShapes.CoastSkew * math.dot(n, _skew) + _two * (c2 * _p2.x + s2 * _p2.y) + _three * (c3 * _p3.x + s3 * _p3.y),
                IslandShapes.CoastLeast, IslandShapes.CoastMost);
            float near = math.max(1f - math.distance(n, _crag0) / _width.x, 1f - math.distance(n, _crag1) / _width.y);
            crag = IslandShapes.Smooth(0f, CragSoft, near) * IslandShapes.Smooth(CragFrom * _radius, CragFull * _radius, r);
            float big = SeededSimplex.Noise(new float2(dx, dz) / math.max(IslandShapes.BigSpanMin, IslandShapes.BigSpan * _radius), _hash, HashSalts.IslandCoast);
            float small = SeededSimplex.Noise(new float2(dx, dz) / math.max(IslandShapes.SmallSpanMin, IslandShapes.SmallSpan * _radius), _hash, HashSalts.IslandCoast + 1u);
            float d = _rin + (r - _rin) * (_radius - _rin) / (outline - _rin);
            d += _radius * IslandShapes.Smooth(0f, IslandShapes.NoiseRamp * _radius, r - _rin) *
                 (IslandShapes.BigReach * big * (1f - .6f * crag) + IslandShapes.SmallReach * small - IslandShapes.CragOut * crag);
            d = math.max(d, _rin);
            return math.lerp(d, math.max(d, r), IslandShapes.Smooth(_radius, IslandShapes.CoastEnd * _radius, r));
        }
    }
}
