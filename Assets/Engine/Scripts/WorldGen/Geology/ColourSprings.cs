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
    ///     The geothermal fields' colour springs, pools and geysers and their dead fringe (§10.18 S4b, DEC-837…863,
    ///     AD-234…239). A field's parts are members listed with it (<see cref="Parts" />): one big spring, 0…2 small ones,
    ///     1…2 geyser cones and 3…6 pools, each with its own ground samples (<see cref="Finish" />). A spring is a small
    ///     crater built up from the ground (DEC-845): its water and the yellow mat flush at its level, the orange mat a
    ///     slab higher on a whole block (DEC-862), a Travertine rim and a flank down to the ground; nothing outside the water and the yellow mat is cut;
    ///     no outlet (DEC-856, DEC-863). A pool is a sunken pond with a yellow rim, or a dried one (DEC-859). P6e
    ///     (<see cref="Run" />) writes them: every column's target is a pure function of the part records and the column
    ///     (<see cref="Target" />), so a spring crosses chunk borders and every chunk writes the same voxels; the only
    ///     voxels a column reads are its own. Arithmetic, square roots, divisions and floors only: the same bits on every machine.
    /// </summary>
    public static unsafe class ColourSprings{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        /// <summary>
        ///     The part a geothermal row's entry is (its <see cref="Feature.Variant" />): the field, a spring, a geyser, a pool,
        ///     a terrace cascade on a volcano's cone (DEC-865).
        /// </summary>
        public const byte PartField = 0, PartSpring = 1, PartGeyser = 2, PartPool = 3, PartTerrace = 4;

        /// <summary>
        ///     The most parts a field lists after it: one big spring, <see cref="SmallMax" /> small ones,
        ///     <see cref="GeysersMax" /> geysers and <see cref="PoolsMax" /> pools.
        /// </summary>
        public const int SmallMax = 2, GeysersMax = 2, PoolsMin = 3, PoolsMax = 6, PartsMax = 1 + SmallMax + GeysersMax + PoolsMax;

        /// <summary>
        ///     The pools (DEC-859, DEC-864), flat with the plain: water radius <see cref="PoolRadiusMin" />…<see cref="PoolRadiusMax" />
        ///     one deep, a yellow rim <see cref="PoolRim" /> wide at the level, outside it an orange fringe about
        ///     <see cref="PoolOrange" /> wide (± <see cref="Fray" /> / 2) that only colours the ground; <see cref="PoolDryShare" />
        ///     of them dried up: a coarse dirt patch at the level in the orange fringe. A pool whose rim samples spread more
        ///     than <see cref="PoolSteepMax" /> is dropped.
        /// </summary>
        public const float PoolRadiusMin = 2f, PoolRadiusMax = 4f, PoolRim = 1f, PoolOrange = 1f, PoolDryShare = .35f, PoolSteepMax = 4f;

        /// <summary>
        ///     The big spring's water radius (DEC-838, DEC-864): 8.4375…13.75 (a <see cref="Diameter" /> of 33…50), growing from the field's smallest R to its largest
        ///     (<see cref="FieldRadiusMin" /> + <see cref="FieldRadiusSpan" />), ± <see cref="RadiusJitter" /> / 2 by the hash.
        /// </summary>
        public const float RadiusMin = 8.4375f, RadiusMax = 13.75f, FieldRadiusMin = 30f, FieldRadiusSpan = 50f, RadiusJitter = 4f;

        /// <summary>
        ///     A small spring's radius is this share of the big one's (DEC-839), within
        ///     <see cref="SmallRadiusMin" />…<see cref="SmallRadiusMax" /> (a <see cref="Diameter" /> of 18…29, DEC-864).
        /// </summary>
        public const float SmallShareMin = .4f, SmallShareMax = .6f, SmallRadiusMin = 3.75f, SmallRadiusMax = 7.1875f;

        /// <summary>The springs' typical diameters across their rims (DEC-864): the big one's, a small one's.</summary>
        public const float BigDiameterMin = 33f, BigDiameterMax = 50f, SmallDiameterMin = 18f, SmallDiameterMax = 29f;

        /// <summary>The big spring lies within this share of R of the field's centre; every part's crater inside <see cref="Inside" /> R.</summary>
        public const float CentreOffset = .1f, Inside = .85f;

        /// <summary>
        ///     The rings (AD-235): the water's 1-deep shallows max(<see cref="ShallowMin" />, share · r), the yellow and orange
        ///     mats max(<see cref="RingMin" />, share · r); the water's edge wobbles by ± <see cref="EdgeWobble" /> / 2, the
        ///     orange edge by ± <see cref="Fray" /> per column and by fingers of ± (r · <see cref="FingerShare" /> +
        ///     <see cref="FingerAdd" />) / 2.
        /// </summary>
        public const float ShallowShare = .22f, ShallowMin = 2f, YellowShare = .25f, OrangeShare = .35f, RingMin = 1f, EdgeWobble = 1.2f, Fray = 1.5f,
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
        ///     The half blocks (DEC-850): past each whole step of a spring's or a pool's water floor a ring this wide of the
        ///     step's block as an in-water slab (half a block deeper).
        /// </summary>
        public const float HalfRing = .7f;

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

        /// <summary>
        ///     The dead trees (DEC-858): the share of the trees the fields drop that stand dead, from <see cref="DeadTreeIn" />
        ///     of the fringe's width inside the plain's edge (none) to <see cref="DeadTreeFull" /> past it (all of the share),
        ///     and the columns a snag keeps clear of a part's reach.
        /// </summary>
        public const float DeadTreeShare = .7f, DeadTreeIn = .6f, DeadTreeFull = .12f, DeadTreeClear = 4f;

        /// <summary>The plain's edge: the field's share (<see cref="RelativeShapes.FieldShare" />) plus this share of the tree-line wobble at least <see cref="RelativeShapes.FieldBare" />, as the plain's surface rule has it.</summary>
        public const float FieldEdgeWobble = .05f;

        /// <summary>The fringe's plants: dead grass and dead bushes in the middle zone, dry grass on this share of the outer zone's plant spots.</summary>
        public const float DeadGrassShare = .35f, DeadBushShare = .07f, DryGrassShare = .3f;

        /// <summary>Roll indices of the field's hash for its parts (the list's rolls end at 39, the relatives' at 69).</summary>
        private const int RollBig = 80, RollSmall = 84, RollGeyser = 92, RollPool = 100, RollTerrace = 120;

        /// <summary>
        ///     The terrace cascades on a dormant volcano's cone (DEC-865, amends DEC-856 for the volcano fields): where a
        ///     volcano field's parts meet the cone (<see cref="OffCone" />) they make way for <see cref="TerracesMin" />…
        ///     <see cref="TerracesMax" /> cascades, at most one per freed slot, tried at <see cref="TerraceTries" /> tops.
        /// </summary>
        public const int TerracesMin = 3, TerracesMax = 4, TerraceTries = 18;

        /// <summary>
        ///     A cascade's source (DEC-865): a small turquoise pool r <see cref="SourceRadiusMin" />…<see cref="SourceRadiusMax" />
        ///     (± <see cref="SourceWobble" /> / 2), a yellow ring <see cref="SourceYellow" /> wide flush with its water, a
        ///     Travertine rim <see cref="SourceRim" /> wide round it.
        /// </summary>
        public const float SourceRadiusMin = 2f, SourceRadiusMax = 3f, SourceWobble = 1f, SourceYellow = 1f, SourceRim = 1.3f;

        /// <summary>
        ///     The fan below the source (DEC-865, fine and Mammoth-like): <see cref="RunMin" />…<see cref="RunMax" /> long down the
        ///     fall line, half as wide as <see cref="FanHalf" /> + <see cref="FanSpread" /> · the distance (± <see cref="FanWobble" /> / 2);
        ///     a step every <see cref="BandLength" /> (± <see cref="BandWobble" />) falling 1…<see cref="FallMax" /> (as steep as
        ///     the slope, DEC-865 look 1), at least <see cref="BandsMin" /> steps.
        /// </summary>
        public const int RunMin = 24, RunMax = 64, BandsMin = 4, BandsMax = 12, FallMax = 4;

        public const float FanHalf = 7f, FanSpread = .3f, FanWobble = 2f, BandLength = 5.5f, BandWobble = 1.2f;

        /// <summary>
        ///     The terrace rims, Travertine half a block over their pools: a dam <see cref="DamWidth" /> wide at a band's lower end,
        ///     a side rim <see cref="SideRim" /> inside the fan's edge, ribs every <see cref="RibSpacing" /> across,
        ///     <see cref="RibWidth" /> wide and wobbling by ± <see cref="RibWobble" />.
        /// </summary>
        public const float DamWidth = 1.2f, SideRim = 1.2f, RibSpacing = 8f, RibWidth = 1f, RibWobble = 1.5f;

        /// <summary>
        ///     Where a cascade may run: inside <see cref="TerraceReach" /> of the field's R, its end on the field (DEC-865
        ///     looks 1…3: it starts up the cone above the plain and runs down into the field; no tree stands within
        ///     <see cref="TreeClear" /> of it, <see cref="NearCascade" />), its top inside the volcano's shape radius, where the ground falls at least <see cref="FallMin" /> over
        ///     <see cref="ProbeDistance" /> blocks (only on slopes steep enough, DEC-865 look 1; none on flat ground, DEC-856) and
        ///     the kept steps' middle ground lies at least <see cref="SlopeMin" /> · its distance under the top's; a step's pool
        ///     cuts at most <see cref="CutMax" /> into the ground and stands at most <see cref="LiftMax" /> over it, else the
        ///     cascade ends there.
        /// </summary>
        public const float TerraceReach = 2f, TreeClear = 6f, ProbeDistance = 10f, FallMin = 2.5f, SlopeMin = .22f, CutMax = 3f, LiftMax = 4f;

        /// <summary>The ground samples of a cascade: its top and the 8 probes, then <see cref="BandSamples" /> per step.</summary>
        public const int Probes = 8, BandSamples = 5;

        /// <summary>The <see cref="Feature.Level" /> a part dropped by the cone (<see cref="OffCone" />) leaves in its slot: free for a terrace.</summary>
        public const short ConeSlot = -2;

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

        /// <summary>
        ///     A spring's typical diameter across its rim: the water, the yellow and the orange mat and the rim at their mean
        ///     widths (the wobbles, the fingers and the fray even out; the rim 1…3 past the fray, 1.5 on average).
        /// </summary>
        public static float Diameter(float r){
            return 2f * (r + Yellow(r) + Orange(r) + Fray + 1.5f);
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

        /// <summary>
        ///     The plain check (DEC-864): every part but the big spring needs the plain under
        ///     <see cref="PlainPoints" /> points on a ring <see cref="PlainMargin" /> past its reach (<see cref="Keep" />);
        ///     the plain's edge wobbles with the tree line, so it is measured there (<see cref="OnPlain" />).
        /// </summary>
        public const int PlainPoints = 16;

        public const float PlainMargin = 2f;

        /// <summary>Whether part <paramref name="p" /> is checked against the plain's edge: every part but a field's big spring.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool PlainChecked(in Feature p){
            return p.ShapeRadius > 0 && p.Variant != PartTerrace && !(p.Variant == PartSpring && p.Member == 1);
        }

        /// <summary>Point <paramref name="k" /> (0 … <see cref="PlainPoints" /> − 1) of part <paramref name="p" />'s plain check.</summary>
        public static int2 PlainPoint(in Feature p, int k){
            // Every sixteenth of a turn from constants: no sines, the same bits on every machine.
            const float c = .9238795f, s = .38268343f, h = .70710677f;
            float2 d;
            switch (k & 15){
                case 0: d = new float2(1f, 0f); break;
                case 1: d = new float2(c, s); break;
                case 2: d = new float2(h, h); break;
                case 3: d = new float2(s, c); break;
                case 4: d = new float2(0f, 1f); break;
                case 5: d = new float2(-s, c); break;
                case 6: d = new float2(-h, h); break;
                case 7: d = new float2(-c, s); break;
                case 8: d = new float2(-1f, 0f); break;
                case 9: d = new float2(-c, -s); break;
                case 10: d = new float2(-h, -h); break;
                case 11: d = new float2(-s, -c); break;
                case 12: d = new float2(0f, -1f); break;
                case 13: d = new float2(s, -c); break;
                case 14: d = new float2(h, -h); break;
                default: d = new float2(c, -s); break;
            }

            return p.Centre + (int2)math.round(d * (Keep(p) + PlainMargin));
        }

        /// <summary>
        ///     Whether every plain point of part <paramref name="p" /> lies on field <paramref name="field" />'s plain, the
        ///     tree-line wobble <paramref name="wobble" />[k] at point k: its share 1 − r / R plus
        ///     <see cref="FieldEdgeWobble" /> × the wobble at least <see cref="RelativeShapes.FieldBare" /> (the plain's surface rule).
        /// </summary>
        public static bool OnPlain(in Feature p, in Feature field, float* wobble){
            for (int k = 0; k < PlainPoints; k++){
                float r = math.distance(PlainPoint(p, k), field.Centre);
                if (1f - r / field.ShapeRadius + FieldEdgeWobble * wobble[k] < RelativeShapes.FieldBare) return false;
            }

            return true;
        }

        /// <summary>
        ///     Whether part <paramref name="p" />'s whole reach stays off volcano <paramref name="volcano" />'s cone (DEC-864):
        ///     the cone's outline lies within the volcano's shape radius (<see cref="VolcanoShapes.Reach" />) and its weight is 0
        ///     past it, so there the ground is the unfeatured ground the part was measured on. Inside it the cone raises the
        ///     ground and a part's cut kinds would sink shafts into it.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool OffCone(in Feature p, in Feature volcano){
            return math.distance(p.Centre, volcano.Centre) >= volcano.ShapeRadius + p.ShapeRadius;
        }

        /// <summary>The ring a pool's ground samples lie on: its orange rim's middle.</summary>
        public static float PoolSample(float r){
            return r + PoolRim + .5f * PoolOrange;
        }

        /// <summary>The farthest a pool's water, yellow and orange rim reach from its centre.</summary>
        public static float PoolOuter(float r){
            return r + .5f * EdgeWobble + PoolRim + PoolOrange + .5f * Fray + 1f;
        }

        // ------------------------------------------------------------------ parts

        /// <summary>
        ///     The parts of field <paramref name="field" /> (list index <paramref name="fieldIndex" />) into
        ///     <paramref name="parts" /> (room for <see cref="PartsMax" />), from its hash alone: the big spring near the
        ///     centre, the small ones beside it at a third of a turn from each other, their yellow mats just apart from its
        ///     own (the orange ones may merge), the geysers and the pools on the plain clear of the springs. A part that does
        ///     not fit inside <see cref="Inside" /> R or meets an earlier one is left out. Their levels and drops come
        ///     later (<see cref="Finish" />). The count.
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
                float r = math.clamp(big * math.lerp(SmallShareMin, SmallShareMax, U(h, 0)), SmallRadiusMin, SmallRadiusMax);
                float2 d = VolcanoShapes.Turn(field.Dir, i + 1, 3, .7f * U(h, 1) - .35f);
                float dist = RingInner(big) + RingInner(r) + 1f + 2f * U(h, 2);
                int2 c = bigCentre + (int2)math.round(d * dist);
                if (math.length((float2)c - centre) + CraterOuter(r) > inside || Meets(parts, n, c, PartSpring, r)) continue;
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
                if (math.length((float2)c - centre) + GeyserFoot(rb) > inside || Meets(parts, n, c, PartGeyser, rb)) continue;
                parts[n++] = Part(field, fieldIndex, PartGeyser, n, c, rb, height, h);
                placed++;
            }

            int pools = PoolsMin + (int)(FeatureList.Roll(field.Hash, RollPool) % (uint)(PoolsMax - PoolsMin + 1));
            for (int i = 0, placed = 0; i < 2 * PoolsMax && placed < pools; i++){
                uint h = FeatureList.Roll(field.Hash, RollPool + 1 + i);
                float r = math.lerp(PoolRadiusMin, PoolRadiusMax, U(h, 0));
                float2 d = VolcanoShapes.Turn(field.Dir, i, 2 * PoolsMax, .8f * U(h, 1) - .4f);
                int2 c = field.Centre + (int2)math.round(d * (math.lerp(.25f, .65f, U(h, 2)) * fieldR));
                if (math.length((float2)c - centre) + PoolOuter(r) > inside || Meets(parts, n, c, PartPool, r)) continue;
                // The pool's Top: 1 for a dried one.
                parts[n++] = Part(field, fieldIndex, PartPool, n, c, r, U(h, 3) < PoolDryShare ? 1f : 0f, h);
                placed++;
            }

            return n;
        }

        /// <summary>The reach a part keeps clear round it: a spring's crater, a geyser's sample ring, a pool's orange edge, a cascade's fan.</summary>
        public static float Keep(in Feature p){
            return p.Variant switch{
                PartSpring => CraterOuter(p.Crater),
                PartPool => PoolOuter(p.Crater),
                PartTerrace => TerraceStart(p.Crater) + p.Notch + 1f,
                _ => GeyserFoot(p.Crater)
            };
        }

        /// <summary>
        ///     The least distance between two parts (<paramref name="partA" />, <paramref name="partB" />: <see cref="PartSpring" />
        ///     …) of a field: two springs keep their water and yellow mats apart (<see cref="RingInner" />), a geyser keeps
        ///     its cone 2 clear of a spring's mats and of another geyser's cone, a pool its orange edge 1 clear of every other.
        /// </summary>
        public static float Apart(byte partA, float radiusA, byte partB, float radiusB){
            if (partA == PartSpring && partB == PartSpring) return RingInner(radiusA) + RingInner(radiusB) + 1f;
            return Clear(partA, radiusA) + Clear(partB, radiusB);
        }

        private static float Clear(byte part, float radius){
            return part == PartSpring ? RingOuter(radius) + 1f : part == PartPool ? PoolOuter(radius) + .5f : GeyserFoot(radius) + 2f;
        }

        /// <summary>Whether a part <paramref name="part" /> of <paramref name="radius" /> at <paramref name="c" /> comes nearer than <see cref="Apart" /> to one of the first <paramref name="n" /> parts.</summary>
        private static bool Meets(Feature* parts, int n, int2 c, byte part, float radius){
            for (int k = 0; k < n; k++)
                if (math.length((float2)(c - parts[k].Centre)) < Apart(parts[k].Variant, parts[k].Crater, part, radius))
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

        /// <summary>The ground samples a part takes besides its centre: a spring's ring, a geyser's and a pool's four.</summary>
        public static int SampleCount(in Feature p){
            return p.Variant == PartSpring ? Samples : 4;
        }

        /// <summary>
        ///     Sample <paramref name="k" />'s column round part <paramref name="p" />: a spring's <see cref="Samples" /> on its
        ///     orange ring's middle; a geyser's on its <see cref="GeyserFoot" /> ring along the axes, a pool's on its
        ///     <see cref="PoolSample" /> ring.
        /// </summary>
        public static int2 SamplePoint(in Feature p, int k){
            if (p.Variant == PartPool) return p.Centre + (int2)math.round(SampleDirection(2 * k) * PoolSample(p.Crater));
            if (p.Variant != PartSpring) return p.Centre + (int2)math.round(SampleDirection(2 * k) * GeyserFoot(p.Crater));
            return p.Centre + (int2)math.round(SampleDirection(k) * OrangeMid(p.Crater));
        }

        /// <summary>
        ///     A part's heights from its centre's base <paramref name="baseY" /> and its <see cref="SampleCount" /> ground
        ///     samples (<see cref="SamplePoint" />), or a dropped part
        ///     (<see cref="Feature.ShapeRadius" /> 0) without a base or samples. A spring: its water level (<see cref="Feature.Foot" />)
        ///     the floor of its highest ring sample, dropped when the ring spreads more than <see cref="SteepMax" />; its reach
        ///     the crater and the flank down to its lowest sample. A geyser: its base level the floor of its highest base sample. A pool:
        ///     its level the floor of its lowest rim sample, dropped when they spread more than <see cref="PoolSteepMax" />.
        ///     The pass leaves out a part under the sea + <see cref="SeaMargin" /> (<see cref="Live" />).
        /// </summary>
        public static void Finish(ref Feature p, float baseY, float* samples){
            p.BaseY = baseY;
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

            if (p.Variant == PartPool){
                if (hi - lo > PoolSteepMax){
                    p.ShapeRadius = 0;
                    return;
                }

                p.Foot = math.floor(lo);
                p.ShapeRadius = (int)math.ceil(PoolOuter(p.Crater));
                p.Radius = p.ShapeRadius;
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
        }

        /// <summary>
        ///     Whether the pass writes part <paramref name="p" />: listed, with a level, and that level <see cref="SeaMargin" /> over
        ///     the sea; a cascade's last step too.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Live(in Feature p, int sea){
            return p.ShapeRadius > 0 && p.Foot >= sea + SeaMargin && (p.Variant != PartTerrace || BandWater(p, p.Activity - 1) >= sea + SeaMargin);
        }

        // ------------------------------------------------------------------ terraces (DEC-865)

        /// <summary>The number of cascades field <paramref name="field" /> wants on its volcano's cone, before its freed slots cap it.</summary>
        public static int TerraceCount(in Feature field){
            return TerracesMin + (int)(FeatureList.Roll(field.Hash, RollTerrace) % (uint)(TerracesMax - TerracesMin + 1));
        }

        /// <summary>The tops' places across the field's slope, as shares of R: side by side, so the cascades run down beside each other.</summary>
        private static float Across(int i){
            switch (i % 6){
                case 0: return 0f;
                case 1: return .4f;
                case 2: return -.4f;
                case 3: return .2f;
                case 4: return -.2f;
                default: return .6f;
            }
        }

        /// <summary>
        ///     Try <paramref name="i" /> (0 … <see cref="TerraceTries" /> − 1) of field <paramref name="field" />'s cascades:
        ///     its top 1.3…1.8 R up the slope from the field's centre towards the volcano (the field's direction points away
        ///     from it), past the field's edge on the steep cone (DEC-865 looks 1…3), the second six 0.9…1.3 R, the third
        ///     six 0.5…0.9 R, side by side across it (<see cref="Across" />, ± 0.05 R); its source
        ///     radius from the hash. No level yet (<see cref="FinishTerrace" />).
        /// </summary>
        public static Feature TerraceTop(in Feature field, int i){
            uint h = FeatureList.Roll(field.Hash, RollTerrace + 1 + i);
            float2 up = -field.Dir, side = new(-up.y, up.x);
            float along = i < 6 ? math.lerp(1.3f, 1.8f, U(h, 1)) : i < 12 ? math.lerp(.9f, 1.3f, U(h, 1)) : math.lerp(.5f, .9f, U(h, 1)), across = Across(i) + .1f * U(h, 0) - .05f;
            int2 top = field.Centre + (int2)math.round((up * along + side * across) * field.ShapeRadius);
            return new Feature{
                Type = field.Type, Centre = top, Hash = h, Variant = PartTerrace, Crater = math.lerp(SourceRadiusMin, SourceRadiusMax, U(h, 2)), Level = -1,
                BaseY = float.NaN
            };
        }

        /// <summary>Where a cascade's fan starts, its distance from the top: past the source's water, yellow ring and rim.</summary>
        public static float TerraceStart(float r){
            return r + .5f * SourceWobble + SourceYellow + SourceRim;
        }

        /// <summary>The fan's half width at <paramref name="rel" /> blocks past its start, its wobble at most.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FanHalfMax(float rel){
            return FanHalf + FanSpread * rel + .5f * FanWobble;
        }

        /// <summary>The discs that stand for a cascade's reach: its source (0), then one every 2 blocks down its fan.</summary>
        private static int Discs(float length){
            return length < 0f ? 1 : 2 + (int)math.floor(length / 2f);
        }

        private static void Disc(int2 top, float2 dir, float r, float length, int j, out float2 centre, out float radius){
            float s0 = TerraceStart(r);
            if (j == 0){
                centre = top;
                radius = s0;
                return;
            }

            float rel = math.min(2f * (j - 1), length);
            centre = (float2)top + dir * (s0 + rel);
            radius = FanHalfMax(rel) + 1f;
        }

        /// <summary>
        ///     Whether a cascade from <paramref name="top" /> (source radius <paramref name="r" />) down <paramref name="dir" />,
        ///     <paramref name="length" /> long (below 0: its source alone), fits: its top on <paramref name="volcano" />'s cone
        ///     (inside the shape radius), inside <see cref="TerraceReach" /> of the field's R and ending on it, clear of the field's
        ///     <paramref name="n" /> live <paramref name="parts" /> by their reach + 2 and of the <paramref name="m" />
        ///     cascades placed before by 1 (<see cref="Discs" /> stand for each).
        /// </summary>
        public static bool TerraceFits(in Feature field, in Feature volcano, Feature* parts, int n, Feature* terraces, int m, int2 top, float2 dir, float r,
            float length){
            if (math.distance(top, volcano.Centre) >= volcano.ShapeRadius) return false;
            // Near its field, from up the cone; its run ends on the field (DEC-865 looks 1…3).
            float inside = TerraceReach * field.ShapeRadius;
            int discs = Discs(length);
            for (int j = 0; j < discs; j++){
                Disc(top, dir, r, length, j, out float2 c, out float rad);
                float d = math.distance(c, field.Centre);
                if (d + rad > inside || (j == discs - 1 && length >= 0f && d > field.ShapeRadius)) return false;
                for (int k = 0; k < n; k++)
                    if (parts[k].ShapeRadius > 0 && math.distance(c, parts[k].Centre) < rad + Keep(parts[k]) + 2f)
                        return false;
                for (int k = 0; k < m; k++){
                    Feature t = terraces[k];
                    int others = Discs(t.Notch);
                    for (int q = 0; q < others; q++){
                        Disc(t.Centre, t.Dir, t.Crater, t.Notch, q, out float2 c2, out float rad2);
                        if (math.distance(c, c2) < rad + rad2 + 1f) return false;
                    }
                }
            }

            return true;
        }

        /// <summary>The longest run <see cref="RunMax" /> … <see cref="RunMin" /> (in steps of 2) that <see cref="TerraceFits" />; 0 when none.</summary>
        public static int TerraceLength(in Feature field, in Feature volcano, Feature* parts, int n, Feature* terraces, int m, int2 top, float2 dir, float r){
            for (int length = RunMax; length >= RunMin; length -= 2)
                if (TerraceFits(field, volcano, parts, n, terraces, m, top, dir, r, length))
                    return length;
            return 0;
        }

        /// <summary>Probe <paramref name="k" /> (0 … <see cref="Probes" /> − 1) round a cascade's top: <see cref="ProbeDistance" /> away every eighth of a turn.</summary>
        public static int2 ProbePoint(int2 top, int k){
            return top + (int2)math.round(SampleDirection(k) * ProbeDistance);
        }

        /// <summary>
        ///     The ways down from a cascade's top into <paramref name="order" /> (room for <see cref="Probes" />): the probes
        ///     (<paramref name="ground" />[1 + k]) lying under the top's ground (<paramref name="ground" />[0]) by
        ///     <see cref="FallMin" /> or more, the lowest first (the first probe on a tie); their count, 0 on flat ground. The
        ///     cascade takes the first whose run fits.
        /// </summary>
        public static int TerraceFalls(float* ground, int* order){
            float top = ground[0];
            if (math.isnan(top)) return 0;
            int n = 0;
            for (int k = 0; k < Probes; k++){
                float v = ground[1 + k];
                if (math.isnan(v) || v > top - FallMin) continue;
                // Insertion by depth: a later probe goes behind every one as low or lower.
                int at = n;
                while (at > 0 && ground[1 + order[at - 1]] > v){
                    order[at] = order[at - 1];
                    at--;
                }

                order[at] = k;
                n++;
            }

            return n;
        }

        /// <summary>The cone's fall line at a cascade's top <paramref name="top" />: straight away from the volcano's centre (DEC-865 look 1).</summary>
        public static float2 Radial(int2 top, int2 centre){
            float2 d = top - centre;
            return math.lengthsq(d) > 0f ? math.normalize(d) : new float2(0f, -1f);
        }

        /// <summary>The fall line's probe, <see cref="ProbeDistance" /> down <see cref="Radial" />: the ground sample after the 8 probes.</summary>
        public static int2 RadialPoint(int2 top, int2 centre){
            return top + (int2)math.round(Radial(top, centre) * ProbeDistance);
        }

        /// <summary>
        ///     A cascade's way down from <paramref name="top" /> and its run (0: none): the cone's fall line first, where its probe
        ///     (<paramref name="ground" />[1 + <see cref="Probes" />]) lies <see cref="FallMin" /> or more under the top
        ///     (<paramref name="ground" />[0]), on a cone level across the slope; then the falling probes, lowest first
        ///     (<see cref="TerraceFalls" />); the first whose run fits (<see cref="TerraceLength" />). <paramref name="falls" />
        ///     counts the ways tried.
        /// </summary>
        public static int TerraceWay(in Feature field, in Feature volcano, Feature* parts, int n, Feature* terraces, int m, int2 top, float r, float* ground, int* ways,
            out float2 dir, out int falls){
            dir = float2.zero;
            int probes = TerraceFalls(ground, ways);
            falls = probes;
            float g0 = ground[0], gr = ground[1 + Probes];
            if (!math.isnan(g0) && !math.isnan(gr) && gr <= g0 - FallMin){
                falls++;
                dir = Radial(top, volcano.Centre);
                int length = TerraceLength(field, volcano, parts, n, terraces, m, top, dir, r);
                if (length > 0) return length;
            }

            for (int w = 0; w < probes; w++){
                dir = SampleDirection(ways[w]);
                int length = TerraceLength(field, volcano, parts, n, terraces, m, top, dir, r);
                if (length > 0) return length;
            }

            return 0;
        }

        /// <summary>The steps a run <paramref name="length" /> long can reach, its band wobble included.</summary>
        public static int BandCount(float length){
            return math.min(BandsMax, (int)math.floor((length + BandWobble) / BandLength) + 1);
        }

        /// <summary>
        ///     Ground sample <paramref name="j" /> (0 the fan's middle, 1 and 2 half way out to each side, 3 and 4 at its edges) of step
        ///     <paramref name="k" />, half way down the step, of a cascade from <paramref name="top" /> down <paramref name="dir" />.
        /// </summary>
        public static int2 BandPoint(int2 top, float2 dir, float r, float length, int k, int j){
            float rel = math.min((k + .5f) * BandLength, length);
            float2 c = (float2)top + dir * (TerraceStart(r) + rel);
            float side = j == 0 ? 0f : ((j & 1) == 1 ? 1f : -1f) * (j <= 2 ? .5f : .95f) * (FanHalf + FanSpread * rel);
            return (int2)math.round(c + new float2(-dir.y, dir.x) * side);
        }

        /// <summary>
        ///     A cascade's levels from its top's ground <paramref name="topGround" /> and its steps' <paramref name="samples" />
        ///     (<see cref="BandSamples" /> per step, <paramref name="bands" /> steps): the source's water at the top's
        ///     ground (<see cref="Feature.Foot" />), then each step 1…<see cref="FallMax" /> lower, down to its samples' mean
        ///     ground, <see cref="Feature.Top" /> two bits a step: its fall − 1. The cascade ends before a step whose pool would cut
        ///     more than <see cref="CutMax" /> into the ground or stand more than <see cref="LiftMax" /> over it; false (no
        ///     cascade) under <see cref="BandsMin" /> steps.
        /// </summary>
        public static bool FinishTerrace(ref Feature t, float topGround, float* samples, int bands, float length, float2 dir){
            if (math.isnan(topGround)) return false;
            int source = (int)math.floor(topGround), water = source, kept = 0;
            uint mask = 0;
            float drop = 0f;
            for (int k = 0; k < bands; k++){
                float lo = float.MaxValue, hi = float.MinValue, sum = 0f;
                bool known = true;
                for (int j = 0; j < BandSamples; j++){
                    float v = samples[k * BandSamples + j];
                    known &= !math.isnan(v);
                    lo = math.min(lo, v);
                    hi = math.max(hi, v);
                    sum += v;
                }

                if (!known) break;
                // The step's water at its samples' mean ground: half cut in, half built up (DEC-865 look 2).
                int fall = math.clamp(water - (int)math.floor(sum / BandSamples), 1, FallMax);
                int w = water - fall;
                if (hi - w > CutMax || w - lo > LiftMax) break;
                mask |= (uint)(fall - 1) << (2 * k);
                water = w;
                kept = k + 1;
                drop = topGround - samples[k * BandSamples];
            }

            if (kept < BandsMin) return false;
            // Only on a slope steep enough: the last kept step's middle ground lies far enough under the top's.
            float reach = TerraceStart(t.Crater) + math.min((kept - .5f) * BandLength, length);
            if (drop < SlopeMin * reach) return false;
            // Every column's step lies among the kept ones, its band wobble included.
            float run = math.min(length, kept * BandLength - BandWobble - .01f);
            t.Dir = dir;
            t.Foot = source;
            t.Top = mask;
            t.Activity = (byte)kept;
            t.Notch = run;
            t.BaseY = topGround;
            t.Level = -1;
            t.ShapeRadius = (int)math.ceil(TerraceStart(t.Crater) + run + 1f);
            t.Radius = t.ShapeRadius;
            return true;
        }

        /// <summary>Step <paramref name="k" />'s water level (−1: the source's): each step 1 + its two bits in <see cref="Feature.Top" /> under the last.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int BandWater(in Feature p, int k){
            if (k < 0) return (int)p.Foot;
            uint bits = (uint)p.Top & ((4u << (2 * k)) - 1u);
            return (int)p.Foot - (k + 1) - math.countbits(bits & 0x555555u) - 2 * math.countbits(bits & 0xAAAAAAu);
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
        ///     What a part wants at a column. The held kinds (water, yellow) win over the others, the nearest
        ///     first (smaller <see cref="Order" />); among the others the highest surface wins.
        /// </summary>
        public struct Target{
            /// <summary>The kind (<see cref="KindWater" /> …).</summary>
            public byte Kind;

            /// <summary>The top solid voxel, and the water's top (0: none) for water.</summary>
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

            /// <summary>The top block is a lower slab: the column holds water beside it only up to <see cref="Top" /> − 1.</summary>
            public bool Half;

            /// <summary>The top block is an in-water slab: the column holds water at <see cref="Top" />.</summary>
            public bool Wet;

            /// <summary>A half's whole block: the block under a built half, and the colour of higher ground.</summary>
            public ushort Full;

            public float Order;
        }

        /// <summary>
        ///     The target kinds: a spring's, a pool's or a cascade's source's water and yellow rim (held: cut to the target,
        ///     they win); a dried pool's floor, a cascade's step pool and its rims (cut to the target; a pool its neighbours
        ///     do not hold turns a rim, <see cref="TargetOf" />); a crater's orange mat, rim and flank and a geyser cone
        ///     (built up, never cut).
        /// </summary>
        public const byte None = 0, KindWater = 1, KindYellow = 2, KindDry = 3, KindPool = 4, KindDam = 5, KindBuild = 6, KindGeyser = 7;

        /// <summary>True for the kinds that win over every other: their water is held by their own spring.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Held(byte kind){
            return kind != None && kind <= KindYellow;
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
        ///     <paramref name="parts" /> (every live part that reaches the column and its four neighbours), with the seal
        ///     (DEC-865): a cascade's step pool whose water a neighbour's target would not hold turns a rim one over it. A
        ///     rim's top is a lower slab (DEC-850) unless a neighbour's water reaches it. False when no part reaches it.
        /// </summary>
        public static bool TargetOf(Feature* parts, int count, int x, int z, uint seed, int sea, in VolcanoBodyConfig blocks, out Target t){
            if (!Resolve(parts, count, x, z, seed, sea, blocks, out t)) return false;
            bool pool = t.Kind == KindPool && HasWater(t);
            if (!pool && t.Kind != KindDam) return true;
            int water = pool ? t.Water : 0, wet = int.MinValue;
            bool seal = false;
            for (int k = 0; k < 4; k++){
                int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), nz = z + (k == 2 ? 1 : k == 3 ? -1 : 0);
                if (!Resolve(parts, count, nx, nz, seed, sea, blocks, out Target n)){
                    seal |= pool;
                    continue;
                }

                // The seal only raises a surface and a rim's slab only stands where no water reaches it, so the
                // neighbours' unsealed targets decide both exactly.
                seal |= pool && Holds(n) < water;
                if (HasWater(n)) wet = math.max(wet, math.max(n.Water, n.Top));
            }

            if (seal){
                t.Kind = KindDam;
                t.Top = water + 1;
                t.Water = 0;
                t.Wet = false;
                t.Block = t.Fill = blocks.Travertine;
                t.ShellFrom = t.Top - Shell;
            }

            if (blocks.TravertineSlab != 0 && wet < t.Top){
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
                bool hit = p.Variant switch{
                    PartGeyser => Geyser(p, d, blocks, ref t),
                    PartPool => Pool(p, x, z, o, d, seed, blocks, ref t),
                    PartTerrace => Terrace(p, x, z, o, d, seed, blocks, ref t),
                    _ => Spring(p, x, z, o, d, seed, blocks, ref t)
                };
                if (hit) Consider(ref best, ref any, t);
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

        /// <summary>
        ///     The floor under water at level <paramref name="level" /> at distance <paramref name="d" /> inside the water's
        ///     edge <paramref name="edge" /> (a spring's or a pool's): half a block under the yellow mat's edge, the
        ///     turquoise shallows <paramref name="shallow" /> wide, half a block deeper, then the bowl down to
        ///     <paramref name="depthMax" />.
        /// </summary>
        private static void WaterFloor(float d, float edge, float shallow, int level, int depthMax, in VolcanoBodyConfig blocks, ref Target t){
            float bowl = edge - shallow - (blocks.SpringFloorSlabWet != 0 ? HalfRing : 0f);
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
        }

        /// <summary>
        ///     A spring's crater target at distance <paramref name="d" /> (DEC-845): the water bowl and the yellow mat (cut)
        ///     flush with the water, the orange mat (built up) a whole block at the level under a slab (DEC-862), then the
        ///     rim and the flank (built up).
        /// </summary>
        private static bool Spring(in Feature p, int x, int z, float2 o, float d, uint seed, in VolcanoBodyConfig blocks, ref Target t){
            float r = p.Crater;
            int level = (int)p.Foot, crown = level + 1, depthMax = (int)p.Top;
            uint ps = seed ^ p.Hash;
            float2 u = d > 0f ? o / d : new float2(1f, 0f);
            float wobble = Circle(u, 4f, ps, HashSalts.ColourSpring);
            float edge = r + EdgeWobble * wobble;
            t.Order = d / CraterOuter(r);
            t.Fill = blocks.Sinter;
            if (d < edge){
                WaterFloor(d, edge, Shallow(r), level, depthMax, blocks, ref t);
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
            // The rim's height over the crown in half blocks, 0…3 (DEC-850: an odd count ends in a slab; DEC-862: half a
            // block lower on average than 0…4).
            int halves = (int)math.floor(.5f + 3f * (Circle(u, WallScale, ps, HashSalts.ColourSpring + 4u) + .5f));
            if (blocks.TravertineSlab == 0) halves &= ~1;
            int rise = halves >> 1;
            t.Kind = KindBuild;
            t.Recolour = true;
            if (d < orange + Fray){
                bool mat = d < orange - Fray || Value(x * .45f, z * .45f, ps, HashSalts.ColourSpring + 2u) > (d - (orange - Fray)) / (2f * Fray);
                if (mat){
                    // A whole block at the level and a slab on it, half a block over the yellow mat (DEC-862); on higher
                    // ground its top coloured.
                    t.Top = level;
                    t.Block = t.Full = blocks.MatOrange;
                    if (blocks.MatOrangeSlab != 0){
                        t.Top = crown;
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

            // The flank: one down a block from the rim's top, Travertine near the rim; whole blocks only (DEC-854).
            t.Recolour = false;
            float fall = d - rim;
            t.Top = crown + rise - 1 - (int)math.floor(fall);
            float travertine = FlankTravertineMin + math.floor(3f * (Circle(u, WallScale, ps, HashSalts.ColourSpring + 5u) + .5f));
            t.Block = t.Fill = fall < travertine ? blocks.Travertine : blocks.Sinter;
            return true;
        }

        /// <summary>
        ///     A pool's target at distance <paramref name="d" /> (DEC-859, DEC-864), flat at its level: its water one deep
        ///     over SpringFloor and a yellow rim (cut), or a dried one's coarse dirt patch (cut); outside a frayed orange
        ///     fringe at the level (built up, colouring higher ground).
        /// </summary>
        private static bool Pool(in Feature p, int x, int z, float2 o, float d, uint seed, in VolcanoBodyConfig blocks, ref Target t){
            float r = p.Crater;
            int level = (int)p.Foot;
            bool dry = p.Top > 0f;
            uint ps = seed ^ p.Hash;
            float2 u = d > 0f ? o / d : new float2(1f, 0f);
            float wobble = Circle(u, 3f, ps, HashSalts.ColourSpring + 14u);
            float edge = r + EdgeWobble * wobble, rim = edge + PoolRim + .6f * wobble;
            t.Order = d / PoolOuter(r);
            t.Fill = blocks.Sinter;
            if (d < edge){
                if (!dry){
                    t.Kind = KindWater;
                    t.Top = level - 1;
                    t.Water = level;
                    t.Block = blocks.SpringFloor;
                    t.ShellFrom = t.Top - Shell;
                    return true;
                }

                t.Kind = KindDry;
                t.Top = level;
                t.Block = blocks.DirtCoarse != 0 ? blocks.DirtCoarse : blocks.Sinter;
                t.ShellFrom = t.Top - Shell;
                return true;
            }

            if (!dry && d < rim){
                t.Kind = KindYellow;
                t.Top = level;
                t.Block = blocks.MatYellow;
                t.ShellFrom = level - 1 - Shell;
                return true;
            }

            if (d >= rim + PoolOrange + Fray * (Value(x * .45f, z * .45f, ps, HashSalts.ColourSpring + 15u) - .5f)) return false;
            t.Kind = KindBuild;
            t.Recolour = true;
            t.Top = level;
            t.Block = t.Full = blocks.MatOrange;
            return true;
        }

        /// <summary>
        ///     A cascade's target at distance <paramref name="d" /> from its top (DEC-865): the source, a small turquoise pool
        ///     with a yellow ring flush with its water and a Travertine rim; below it the fan of steps, each step's pools at its
        ///     water with Travertine dams at its lower end, side rims and ribs, the pools cooling down the cascade: yellow in
        ///     its upper third, orange in the middle, white Travertine at the bottom, each a whole block flush at the water by
        ///     the rims, then its in-water slab, then one deep.
        /// </summary>
        private static bool Terrace(in Feature p, int x, int z, float2 o, float d, uint seed, in VolcanoBodyConfig blocks, ref Target t){
            float r = p.Crater, s0 = TerraceStart(r);
            int source = (int)p.Foot;
            uint ps = seed ^ p.Hash;
            t.Fill = blocks.Travertine;
            if (d < s0){
                float2 u = d > 0f ? o / d : new float2(1f, 0f);
                float edge = r + SourceWobble * Circle(u, 3f, ps, HashSalts.ColourSpring + 13u);
                t.Order = d / s0;
                if (d < edge){
                    t.Kind = KindWater;
                    t.Water = source;
                    t.ShellFrom = source - 2 - Shell;
                    t.Fill = blocks.Sinter;
                    if (d >= edge - HalfRing && blocks.MatYellowSlabWet != 0){
                        t.Top = source;
                        t.Block = blocks.MatYellowSlabWet;
                        t.Wet = true;
                    }
                    else{
                        t.Top = d >= edge - 1.5f ? source - 1 : source - 2;
                        t.Block = blocks.SpringFloor;
                    }

                    return true;
                }

                if (d < edge + SourceYellow){
                    t.Kind = KindYellow;
                    t.Top = source;
                    t.Block = blocks.MatYellow;
                    t.ShellFrom = source - 2 - Shell;
                    return true;
                }

                t.Kind = KindDam;
                t.Top = source + 1;
                t.Block = blocks.Travertine;
                t.ShellFrom = t.Top - Shell;
                return true;
            }

            if (math.dot(o, p.Dir) < s0 - .5f) return false;
            float rel = d - s0;
            if (rel > p.Notch) return false;
            float half = FanHalf + FanSpread * rel + FanWobble * (Value(x / 6f, z / 6f, ps, HashSalts.ColourSpring + 6u) - .5f);
            float across = math.dot(o, new float2(-p.Dir.y, p.Dir.x)), a = math.abs(across);
            if (a > half) return false;
            int bands = p.Activity;
            float q = (rel + BandWobble * (2f * Value(x / 5f, z / 5f, ps, HashSalts.ColourSpring + 7u) - 1f)) / BandLength;
            int k = (int)math.floor(q);
            float band = (q - k) * BandLength;
            if (k < 0){
                k = 0;
                band = 0f;
            }
            else if (k >= bands){
                k = bands - 1;
                band = BandLength;
            }

            int water = BandWater(p, k);
            float c = (across + RibWobble * (2f * Value(x / 3f, z / 3f, ps, HashSalts.ColourSpring + 8u) - 1f)) / RibSpacing + .5f * k;
            float rib = (c - math.floor(c)) * RibSpacing, damFrom = BandLength - DamWidth;
            t.Order = 1f + rel / math.max(1f, p.Notch);
            if (band >= damFrom || a > half - SideRim || rib < RibWidth){
                t.Kind = KindDam;
                t.Top = water + 1;
                t.Block = blocks.Travertine;
                t.ShellFrom = t.Top - Shell;
                return true;
            }

            // The pool's colour cools down the cascade (DEC-865 look 1, more orange): yellow on the top quarter of the steps,
            // white Travertine on the last, orange between; by the rims its block flush at the water, then its in-water slab.
            int zone = k >= bands - 1 ? 2 : k < math.max(1, bands / 4) ? 0 : 1;
            ushort block = zone == 0 ? blocks.MatYellow : zone == 1 ? blocks.MatOrange : blocks.Travertine;
            ushort slab = zone == 0 ? blocks.MatYellowSlabWet : zone == 1 ? blocks.MatOrangeSlabWet : blocks.TravertineSlabWet;
            float dr = math.min(math.min(band, damFrom - band), math.min(half - SideRim - a, math.min(rib - RibWidth, RibSpacing - rib)));
            t.Kind = KindPool;
            t.Water = water;
            t.Block = block;
            if (dr < 1f) t.Top = water;
            else if (dr < 1f + HalfRing && slab != 0){
                t.Top = water;
                t.Block = slab;
                t.Wet = true;
            }
            else
                t.Top = water - 1;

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

        /// <summary>
        ///     Whether a tree the fields keep from world column (x, z), fringe share <paramref name="o" />, stands there dead
        ///     (DEC-858): by the column's hash under <see cref="DeadTreeShare" />, rising from none <see cref="DeadTreeIn" />
        ///     of the fringe's width inside the plain's edge to its full share at <see cref="DeadTreeFull" />, up to the
        ///     fringe's outer zone; and clear of every live part's reach by <see cref="DeadTreeClear" />, so no snag stands in
        ///     a spring, its flank or its runoff. Reads only the position and the feature list.
        /// </summary>
        public static bool DeadTree(Feature* list, int count, FeatureTypeDef* types, float x, float z, uint seed, float o){
            if (o >= FringeDead) return false;
            float share = DeadTreeShare * math.saturate((o + DeadTreeIn) / (DeadTreeFull + DeadTreeIn));
            if (!(Hash.Hash01((int)x, (int)z, seed, HashSalts.ColourSpring + 16u) < share)) return false;
            for (int i = 0; i < count; i++){
                Feature p = list[i];
                if (p.ShapeRadius <= 0 || !IsPart(p) || types[p.Type].Shape != (byte)FeatureShape.Geothermal) continue;
                float reach = p.ShapeRadius + DeadTreeClear, dx = x - p.Centre.x, dz = z - p.Centre.y;
                if (dx * dx + dz * dz < reach * reach) return false;
            }

            return true;
        }

        /// <summary>
        ///     Whether world column (x, z) lies on a cascade of the list or within <see cref="TreeClear" /> of its source or fan
        ///     (DEC-865 look 3): no tree stands there, living or dead. Reads only the position and the feature list.
        /// </summary>
        public static bool NearCascade(Feature* list, int count, FeatureTypeDef* types, float x, float z){
            for (int i = 0; i < count; i++){
                Feature p = list[i];
                if (p.ShapeRadius <= 0 || p.Variant != PartTerrace || types[p.Type].Shape != (byte)FeatureShape.Geothermal || !IsPart(p)) continue;
                float2 o = new(x - p.Centre.x, z - p.Centre.y);
                float d = math.length(o), s0 = TerraceStart(p.Crater);
                if (d > p.ShapeRadius + TreeClear) continue;
                if (d < s0 + TreeClear) return true;
                if (math.dot(o, p.Dir) < s0 - .5f - TreeClear) continue;
                float rel = d - s0;
                if (rel > p.Notch + TreeClear) continue;
                if (math.abs(math.dot(o, new float2(-p.Dir.y, p.Dir.x))) <= FanHalfMax(math.max(0f, rel)) + TreeClear) return true;
            }

            return false;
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

                // A cascade's seal reads the targets one column past the chunk too.
                if (Live(f, sea) && Reaches(f.Centre, f.ShapeRadius + (f.Variant == PartTerrace ? 1 : 0), origin)) parts[count++] = f;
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
                    // A half stands on its whole block, the ground's top included.
                    if (t.Half && t.Full != 0 && t.Top - 1 >= 1) Set(ref x, column, t.Top - 1, t.Full, 1);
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
