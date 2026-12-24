using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>What a cave highlight is (§10.19), as its record's <see cref="Feature.Variant" />.</summary>
    public enum HighlightKind : byte{
        /// <summary>A hall of 60 to 100 blocks deep down; about every second one holds a lava lake.</summary>
        GiantHall = 0,

        /// <summary>A hall of the karst with groups of dripstone columns.</summary>
        DripstoneDome = 1,

        /// <summary>A hall with a lake and a dry shore.</summary>
        CaveLake = 2,

        /// <summary>A deep narrow cleft with ledges and rock bridges.</summary>
        Ravine = 3,

        /// <summary>A small hall lined with pale gypsum and crossed by glowing crystal beams (<see cref="CrystalDress" />).</summary>
        CrystalCave = 4
    }

    /// <summary>
    ///     The cave highlights (§10.19, DEC-914): rare large rooms of the cave systems, each with a connector tube. Where they
    ///     fit, their record fields and their space; <see cref="Density.HighlightPass" /> carves them. A highlight draws no
    ///     feature channel: the ground over it is the ground without it. Arithmetic, square roots and divisions only, and every
    ///     value from the record and the world position alone, so every chunk and every tool computes the same bits.
    ///     <para>
    ///         The record fields: <see cref="Feature.ShapeRadius" /> the half length along <see cref="Space.Axis" />,
    ///         <see cref="Feature.Notch" /> the width across it as a share, <see cref="Feature.Foot" /> and
    ///         <see cref="Feature.Top" /> floor and roof, <see cref="Feature.Crater" /> a ravine's half width,
    ///         <see cref="Feature.Depth" /> how deep the lake is, <see cref="Feature.Level" /> and <see cref="Feature.Fluid" />
    ///         its fluid (the open blocks below the level; a ravine's water covers the lowest of its ground), <see cref="Feature.Dir" /> the tube's direction,
    ///         <see cref="Feature.Flow" /> its length, <see cref="Feature.Activity" /> 1 on a lake in mossy caves.
    ///     </para>
    /// </summary>
    public static unsafe class HighlightShapes{
        /// <summary>The names <c>locate</c> and the report use, by kind.</summary>
        public static readonly string[] Names ={ "giant_hall", "dripstone_dome", "cave_lake", "ravine", "crystal_cave" };

        /// <summary>The largest half length of a kind, the longest tube, and how far a highlight reaches from its centre at most.</summary>
        public const int HalfMax = 60, TubeMax = 48, ReachMax = HalfMax + TubeMax + 8;

        /// <summary>How far under the ground a centre lies at least, and the lowest one.</summary>
        public const float CentreCover = 40f, CentreMin = 15f;

        /// <summary>At and under this height a centre is deep.</summary>
        public const float DeepTop = 50f;

        /// <summary>What the cave system field reaches at the centre.</summary>
        public const float SystemMin = .5f;

        /// <summary>
        ///     The rock over the roof of the record (<see cref="Feature.Top" />) under the probed ground, and the least rock over every
        ///     carved voxel under its own column's ground. The wall noise raises a hall's roof here and there
        ///     (<see cref="Space.Highest" />), so where the ground lies low about 16 blocks of rock stand over it and never under 8.
        /// </summary>
        public const float Roof = 16f, ColumnRoof = 8f;

        /// <summary>A lake's level lies at least here: over the lava of the aquifer.</summary>
        public const int LakeMin = 57;

        /// <summary>The floor of a hall without a lake lies over the caves' lava.</summary>
        public const int FloorMin = 13;

        /// <summary>The probes of the ground over a highlight: a ring at its outline, one half way in, and two over the tube.</summary>
        public const int Outer = 16, Inner = 8, Probes = Outer + Inner + 2;

        /// <summary>How far the wall noise moves a hall's wall at most.</summary>
        public const float RoughLarge = 6f, RoughSmall = 3f;

        /// <summary>How much farther than the shape a highlight's cave biome reaches: over its walls and their dressing.</summary>
        public const float BiomeMargin = 10f;

        /// <summary>How far outside its own box (<see cref="Space.Bounds" />) a lake keeps other caves away.</summary>
        public const int ShellReach = 16;

        /// <summary>A tube's radius, how far it swings, and the steepest it runs.</summary>
        private const float TubeRadiusMin = 1.7f, TubeRadiusMax = 2.5f, TubeSwing = 2.5f, TubeSlope = .26f;

        /// <summary>The grids of a dry giant hall's boulders, great and small, and their radii.</summary>
        private const int GreatCell = 21, SmallCell = 8;

        private const float GreatMin = 2.8f, GreatMax = 6.5f, SmallMin = 1f, SmallMax = 2.3f;

        /// <summary>How thick the rock under the floor of a dry hall is at least.</summary>
        private const float FloorRock = 5f;

        /// <summary>A ravine's water: how far over its foot it stands, how deep its channel is cut, and the channel's half width as a share of the ravine's.</summary>
        internal const int RavineWater = 1;

        private const float ChannelDeep = 3f, ChannelWide = .55f;

        /// <summary>How far a ravine's uneven rock moves its walls.</summary>
        private const float CleftRough = 1.5f;

        /// <summary>A crystal cave's share of the places the dome would take, how far its wall noise moves its wall, and how thick the rock round it is kept: under its floor, and up to twice that on its walls and its roof.</summary>
        public const float CrystalShare = .4f, RoughCrystal = 2f, Skin = 2.5f;

        private const int LedgeStep = 9, LedgeWidth = 3, BridgesMax = 3;

        /// <summary>The roll indices of a highlight's own fields (the list's rolls end at 39).</summary>
        private const int RollDepth = 48, RollKind = 49, RollHalf = 50, RollWidth = 51, RollHeight = 52, RollLake = 53, RollFluid = 54, RollTube = 55,
            RollPitch = 56, RollRadius = 57, RollTurn = 58, RollBridges = 59, RollBridge0 = 60;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float U(uint hash, int roll){
            return IslandShapes.U(hash, roll);
        }

        // ---- Placing ----------------------------------------------------------------------------------------------------

        /// <summary>The height of the centre by the hash, between <see cref="CentreMin" /> and <see cref="CentreCover" /> under the ground; NaN where there is no room.</summary>
        public static float Centre(in Feature f){
            float high = f.BaseY - CentreCover;
            return high >= CentreMin ? math.lerp(CentreMin, high, U(f.Hash, RollDepth)) : float.NaN;
        }

        /// <summary>
        ///     The kind at a place with the karst's old sea (<paramref name="oldSea" />) and the cave biome weights
        ///     <paramref name="weights" /> (volcanic, ice, mossy, karst) at height <paramref name="y" />: a weighted roll per site, so
        ///     the kinds fit the caves round them.
        /// </summary>
        public static HighlightKind Kind(uint hash, bool oldSea, float4 weights, float y){
            bool deep = y <= DeepTop;
            // The shares of hall, dome, lake and ravine, summing to 1.
            float4 shares = oldSea && deep ? new float4(.25f, .55f, 0f, .2f) :
                oldSea ? new float4(0f, .65f, .25f, .1f) :
                deep ? new float4(.65f, 0f, 0f, .35f) :
                weights.y >= .5f ? new float4(0f, 0f, 0f, 1f) :
                weights.z >= .5f ? new float4(0f, 0f, .7f, .3f) : new float4(0f, 0f, .6f, .4f);
            float u = U(hash, RollKind);
            if (u < shares.x) return HighlightKind.GiantHall;
            if (u < shares.x + shares.y) return u - shares.x < (1f - CrystalShare) * shares.y ? HighlightKind.DripstoneDome : HighlightKind.CrystalCave;
            return u < shares.x + shares.y + shares.z ? HighlightKind.CaveLake : HighlightKind.Ravine;
        }

        /// <summary>
        ///     The record fields of highlight <paramref name="f" /> of kind <paramref name="kind" /> round height
        ///     <paramref name="y" />, before its ground is probed. <paramref name="mossy" />: it lies in mossy caves.
        /// </summary>
        public static void Sizes(ref Feature f, HighlightKind kind, float y, bool mossy){
            float half = U(f.Hash, RollHalf), high = U(f.Hash, RollHeight);
            f.Variant = (byte)kind;
            f.Activity = 0;
            f.Fluid = (byte)LocalFluidKind.None;
            f.Level = -1;
            f.Depth = f.Crater = 0f;
            f.Notch = math.lerp(.7f, 1f, U(f.Hash, RollWidth));
            f.Flow = math.lerp(24f, TubeMax, U(f.Hash, RollTube));
            float height;
            switch (kind){
                case HighlightKind.GiantHall:
                    f.ShapeRadius = (int)math.round(math.lerp(30f, 50f, half));
                    height = math.lerp(30f, 50f, .5f * (half + high));
                    f.Foot = math.round(math.clamp(y - .5f * height, FloorMin, 40f));
                    if (U(f.Hash, RollFluid) < .5f){
                        f.Fluid = (byte)LocalFluidKind.Lava;
                        f.Level = (short)f.Foot;
                        f.Depth = math.lerp(3f, 5f, U(f.Hash, RollLake));
                    }

                    break;
                case HighlightKind.DripstoneDome:
                    f.ShapeRadius = (int)math.round(math.lerp(25f, 40f, half));
                    height = math.lerp(25f, 40f, .5f * (half + high));
                    f.Foot = math.round(math.max(y - .5f * height, FloorMin));
                    break;
                case HighlightKind.CrystalCave:
                    f.ShapeRadius = (int)math.round(math.lerp(11f, 18f, half));
                    height = math.lerp(12f, 20f, .5f * (half + high));
                    f.Foot = math.round(math.max(y - .5f * height, FloorMin));
                    break;
                case HighlightKind.CaveLake:
                    f.ShapeRadius = (int)math.round(math.lerp(20f, 35f, half));
                    height = math.lerp(15f, 25f, .5f * (half + high));
                    f.Foot = math.round(math.max(y - .5f * height, LakeMin));
                    f.Fluid = (byte)LocalFluidKind.Water;
                    f.Level = (short)f.Foot;
                    f.Depth = math.lerp(3f, 8f, U(f.Hash, RollLake));
                    f.Activity = mossy ? (byte)1 : (byte)0;
                    break;
                default:
                    f.ShapeRadius = (int)math.round(math.lerp(30f, HalfMax, half));
                    height = math.lerp(60f, 100f, high);
                    f.Foot = math.round(math.max(y - .5f * height, 5f));
                    f.Crater = math.lerp(3.7f, 7.2f, U(f.Hash, RollWidth));
                    break;
            }

            f.Top = f.Foot + math.round(height);
            f.Radius = ReachMax;
        }

        /// <summary>Probe <paramref name="k" /> of the ground over highlight <paramref name="f" />, on the graph's point lattice.</summary>
        public static int2 Probe(in Feature f, int k){
            Space s = Space.Of(f);
            float2 at;
            if (k < Outer + Inner){
                float2 d = k < Outer ? Turn16(k) : Turn16(2 * (k - Outer));
                float share = k < Outer ? 1.05f : .55f;
                d *= share * new float2(s.Half, s.Kind == HighlightKind.Ravine ? 16f : s.Across);
                at = s.Axis * d.x + new float2(-s.Axis.y, s.Axis.x) * d.y;
            }
            else at = f.Dir * (s.TubeFrom + (k == Outer + Inner ? .5f : 1f) * s.TubeLength);

            return GraphPoints.Snap(f.Centre + at);
        }

        /// <summary>The direction of sixteenth <paramref name="k" /> of a turn.</summary>
        internal static float2 Turn16(int k){
            const float c = .92387953f, s = .38268343f, d = .70710678f;
            float2 v = (k & 3) switch{
                0 => new float2(1f, 0f),
                1 => new float2(c, s),
                2 => new float2(d, d),
                _ => new float2(s, c)
            };
            return (k >> 2 & 3) switch{
                0 => v,
                1 => new float2(-v.y, v.x),
                2 => -v,
                _ => new float2(v.y, -v.x)
            };
        }

        /// <summary>
        ///     Fits highlight <paramref name="f" /> under the ground at its probes: it sinks as far as its kind allows and shrinks to three
        ///     quarters of its height at most; false where <see cref="Roof" /> blocks of rock over it need more.
        /// </summary>
        public static bool Fit(ref Feature f, float* ground){
            HighlightKind kind = (HighlightKind)f.Variant;
            float height = f.Top - f.Foot, low = f.BaseY, rim = float.MaxValue, tube = float.MaxValue;
            if (!(low > 0f)) return false;
            for (int k = 0; k < Probes; k++){
                float g = ground[k];
                if (!(g > 0f)) return false;
                if (k >= Outer + Inner) tube = math.min(tube, g);
                else if (k < Outer && kind != HighlightKind.Ravine) rim = math.min(rim, g);
                else low = math.min(low, g);
            }

            // A hall is highest in its middle: over its outline half the height counts.
            float room = math.min(low - Roof - f.Foot, 2f * (rim - Roof - f.Foot));
            if (room < height){
                float least = kind switch{
                    HighlightKind.CaveLake => LakeMin,
                    HighlightKind.Ravine => 5f,
                    _ => FloorMin
                };
                float sink = math.ceil(math.min(height - room, f.Foot - least));
                if (sink > 0f){
                    f.Foot -= sink;
                    if (f.Level >= 0) f.Level = (short)f.Foot;
                    room += sink;
                }

                if (room < .75f * height) return false;
                height = math.floor(math.min(height, room));
            }

            f.Top = f.Foot + height;
            // A little water stands on the ground of a ravine, over the caves' lava only.
            if (kind == HighlightKind.Ravine && f.Foot >= FloorMin + 2){
                f.Fluid = (byte)LocalFluidKind.Water;
                f.Level = (short)(f.Foot + RavineWater);
                f.Depth = RavineWater + ChannelDeep;
            }

            Space s = Space.Of(f);
            return tube - Roof > math.max(s.TubeY, s.TubeY + s.Slope * s.TubeLength) + TubeRadiusMax + 1f;
        }

        // ---- Space ------------------------------------------------------------------------------------------------------

        /// <summary>A smooth 3D value noise in [0, 1) of the world position over cells of <paramref name="cell" /> blocks.</summary>
        internal static float Noise(float3 p, float cell, uint seed){
            p /= cell;
            float3 c = math.floor(p), t = p - c;
            t = t * t * (3f - 2f * t);
            int3 i = (int3)c;
            float4 near = new(Corner(i, seed), Corner(i + new int3(0, 1, 0), seed), Corner(i + new int3(0, 0, 1), seed), Corner(i + new int3(0, 1, 1), seed));
            i.x++;
            float4 far = new(Corner(i, seed), Corner(i + new int3(0, 1, 0), seed), Corner(i + new int3(0, 0, 1), seed), Corner(i + new int3(0, 1, 1), seed));
            float4 v = math.lerp(near, far, t.x);
            float2 w = math.lerp(v.xz, v.yw, t.y);
            return math.lerp(w.x, w.y, t.z);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Corner(int3 c, uint seed){
            return (math.hash(new int4(c, (int)seed)) >> 8) * (1f / (1 << 24));
        }

        /// <summary>What a column has of a highlight, before its heights are read (<see cref="Space.At" />).</summary>
        public struct Column{
            public int X, Z;

            /// <summary>The square of the distance from the middle in shares of the outline (a hall).</summary>
            public float Q2;

            /// <summary>The lowest height of the hall's air in the column (a voxel at or over it is open).</summary>
            public float Floor;

            /// <summary>How much of the floor under <see cref="Floor" /> is a fallen boulder.</summary>
            public float Fallen;

            /// <summary>The lowest voxel of the lake; <see cref="int.MaxValue" /> off it.</summary>
            public int Bed;

            /// <summary>A ravine: along its axis, across from its bent middle, and the share its ends taper to.</summary>
            public float Along, Beside, Taper;

            /// <summary>The square of the distance from the tube's line in plan, its height and its radius here.</summary>
            public float TubeSide2, TubeHeight, TubeRadius;

            public bool Room, Tube;

            /// <summary>The voxels the highlight can take in the column.</summary>
            public int Low, High;
        }

        /// <summary>The space of one highlight, solved once from its record.</summary>
        public struct Space{
            public HighlightKind Kind;
            public float2 Middle, Axis, Dir;

            /// <summary>Half the length along the axis and half the width across it.</summary>
            public float Half, Across;

            public float Foot, Top, Height, Rough, Band;

            /// <summary>The lake's level (−1: none), its depth, its middle and its half axes.</summary>
            public int Level;

            public float Depth;
            public float2 Lake, LakeAxes;

            /// <summary>Where the tube starts from the middle, its length, its height there, how it climbs and its radius.</summary>
            public float TubeFrom, TubeLength, TubeY, Slope, TubeRadius;

            /// <summary>A ravine's bridges: how many, where along the axis and how high each.</summary>
            public int Bridges;

            public float3 BridgeAlong, BridgeHigh;
            public uint Seed;

            public static Space Of(in Feature f){
                Space s = default;
                s.Kind = (HighlightKind)f.Variant;
                s.Middle = f.Centre;
                s.Dir = f.Dir;
                s.Seed = Hash.Mix(f.Hash ^ HashSalts.Highlight);
                float turn = 2f * U(f.Hash, RollTurn) - 1f;
                // The axis lies across a ravine's tube, so that the tube leaves it; a hall's lies anywhere.
                float2 axis = new float2(-f.Dir.y, f.Dir.x) + (s.Kind == HighlightKind.Ravine ? .6f : 3f) * turn * f.Dir;
                s.Axis = axis / math.sqrt(math.dot(axis, axis));
                s.Half = f.ShapeRadius;
                s.Foot = f.Foot;
                s.Top = f.Top;
                s.Height = math.max(1f, f.Top - f.Foot);
                s.Level = f.Level;
                s.Depth = f.Depth;
                s.TubeLength = f.Flow;
                s.TubeRadius = math.lerp(TubeRadiusMin, TubeRadiusMax, U(f.Hash, RollRadius));
                float pitch = TubeSlope * (2f * U(f.Hash, RollPitch) - 1f);
                if (s.Kind == HighlightKind.Ravine){
                    s.Across = f.Crater;
                    s.Rough = 0f;
                    s.TubeFrom = 0f;
                    s.TubeY = f.Foot + .3f * s.Height;
                    s.Bridges = 1 + (int)(FeatureList.Roll(f.Hash, RollBridges) % BridgesMax);
                    for (int i = 0; i < s.Bridges; i++){
                        s.BridgeAlong[i] = s.Half * .65f * (2f * (i + U(f.Hash, RollBridge0 + 2 * i)) / s.Bridges - 1f);
                        s.BridgeHigh[i] = s.Foot + s.Height * (.3f + .4f * U(f.Hash, RollBridge0 + 2 * i + 1));
                    }
                }
                else{
                    s.Across = f.Notch * f.ShapeRadius;
                    s.Rough = s.Kind switch{ HighlightKind.CaveLake => RoughSmall, HighlightKind.CrystalCave => RoughCrystal, _ => RoughLarge };
                    s.Band = s.Rough / s.Across;
                    // The distance from the middle to the outline along the tube.
                    float2 d = new(math.dot(f.Dir, s.Axis), f.Dir.y * s.Axis.x - f.Dir.x * s.Axis.y);
                    d /= new float2(s.Half, s.Across);
                    float edge = 1f / math.sqrt(math.dot(d, d));
                    s.TubeFrom = edge - s.Rough - 3f;
                    s.TubeY = f.Foot + s.TubeRadius + 1.5f;
                    // A lake lies away from the tube, so the tube leaves from the dry shore.
                    bool water = s.Kind == HighlightKind.CaveLake;
                    s.LakeAxes = (water ? .74f : .5f) * new float2(s.Half, s.Across);
                    s.Lake = s.Middle - (water ? .32f : .1f) * s.Across * f.Dir;
                }

                // The tube of a lake never goes down, and no tube down into the caves' lava.
                if (s.Kind == HighlightKind.CaveLake) pitch = math.abs(pitch);
                s.Slope = math.max(pitch, (FloorMin + 2f - s.TubeY) / s.TubeLength);
                return s;
            }

            /// <summary>
            ///     The heights that hold every own voxel, the tube's too. A hall's wall noise moves its roof as well as its walls, so it
            ///     reaches over <see cref="Top" />.
            /// </summary>
            public readonly float Highest =>
                math.max(Kind == HighlightKind.Ravine ? Top : Foot + (1f + Band) * Height + 1f, math.max(TubeY, TubeY + Slope * TubeLength) + 9f);

            /// <inheritdoc cref="Highest" />
            public readonly float Lowest => math.min(Foot - Depth - 1f, math.min(TubeY, TubeY + Slope * TubeLength) - 4f);

            /// <summary>Whether the floor voxel (<paramref name="x" />, <paramref name="y" />, <paramref name="z" />) is ground of a ravine, which holds its own water alone, or of a crystal cave, which is dry.</summary>
            public readonly bool OwnFloor(int x, int y, int z){
                return Kind is HighlightKind.Ravine or HighlightKind.CrystalCave && y >= Foot - 5f && y <= Top && At(x, z, out _);
            }

            /// <summary>
            ///     Whether the voxel lies in the highlight or closer to it than about <paramref name="room" />: a plain hull round its
            ///     room and its tube, never too small, from the record alone.
            /// </summary>
            public readonly bool Nears(int x, int y, int z, float room){
                float2 d = new float2(x, z) - Middle;
                float along = math.dot(d, Axis), across = d.y * Axis.x - d.x * Axis.y;
                bool ravine = Kind == HighlightKind.Ravine;
                if (y > Foot - Depth - room && y < (ravine ? Top : Foot + (1f + Band) * Height) + room){
                    if (ravine){
                        // The bend turns the walls, as in NearLake.
                        if (math.abs(along) < Half + room && math.abs(across - Bend(along)) < 1.2f * Across + LedgeWidth + CleftRough + 1.6f * room + 1f) return true;
                    }
                    else{
                        float2 q = new float2(along, across) / ((1f + Band) * new float2(Half, Across) + room);
                        if (math.dot(q, q) < 1f) return true;
                    }
                }

                float s = math.dot(d, Dir) - TubeFrom;
                if (s < -room || s > TubeLength + room) return false;
                // The tube's radius with its funnel and its noise, and how far its middle lies over its line.
                const float wide = 1.7f * TubeRadiusMax + .35f, over = .7f * TubeRadiusMax + 2f;
                float up = y - TubeY - Slope * s;
                return math.abs(d.y * Dir.x - d.x * Dir.y) < TubeSwing + wide + room && up > -wide - room && up < over + wide + room;
            }

            /// <summary>The box in plan that holds the highlight.</summary>
            public readonly void Bounds(out int2 lo, out int2 hi){
                float room = Kind == HighlightKind.Ravine ? Half + 20f : Half + Rough + 1f;
                float2 end = Middle + Dir * (TubeFrom + TubeLength), pad = TubeSwing + TubeRadiusMax + 2f;
                lo = (int2)math.floor(math.min(Middle - room, end - pad));
                hi = (int2)math.ceil(math.max(Middle + room, end + pad));
            }

            /// <summary>The highlight's column at (<paramref name="x" />, <paramref name="z" />); false where it has none.</summary>
            public readonly bool At(int x, int z, out Column c){
                c = default;
                c.X = x;
                c.Z = z;
                c.Bed = int.MaxValue;
                c.Low = int.MaxValue;
                c.High = int.MinValue;
                float2 d = new float2(x, z) - Middle;
                float along = math.dot(d, Axis), across = d.y * Axis.x - d.x * Axis.y;
                if (Kind == HighlightKind.Ravine) Cleft(ref c, along, across);
                else Hall(ref c, along, across);
                Tube(ref c, d);
                return c.Room || c.Tube;
            }

            private readonly void Hall(ref Column c, float along, float across){
                float2 q = new(along / Half, across / Across);
                c.Q2 = math.dot(q, q);
                float limit = 1f + Band;
                if (c.Q2 >= limit * limit) return;
                c.Room = true;
                float share = math.sqrt(c.Q2), swell = 2.5f * VolcanoDress.Value(c.X / 13f, c.Z / 13f, Seed, 1u);
                // Rubble lies against the wall.
                float foot = math.saturate((share - .72f) / .28f);
                float rise = swell + (Kind is HighlightKind.CaveLake or HighlightKind.CrystalCave ? 2f : 6f) * foot * foot * VolcanoDress.Value(c.X / 6f, c.Z / 6f, Seed, 2u);
                if (Kind == HighlightKind.GiantHall && Level < 0) {
                    c.Fallen = Boulders(c.X, c.Z);
                    rise += c.Fallen;
                }

                if (Level >= 0){
                    float2 l = new float2(c.X, c.Z) - Lake;
                    l = new float2(math.dot(l, Axis), l.y * Axis.x - l.x * Axis.y) / LakeAxes;
                    float edge = math.sqrt(math.dot(l, l)) * (1f + .35f * (VolcanoDress.Value(c.X / 9f, c.Z / 9f, Seed, 3u) - .5f));
                    // The shore climbs from the fluid's top, so no air of the hall lies beside or under it.
                    if (edge < 1f && Open(c, Level)){
                        c.Bed = Level - math.max(1, (int)math.round(Depth * (1f - edge * edge)));
                        rise = 0f;
                    }
                    else rise *= math.saturate((edge - 1.08f) * 3f);
                }

                c.Floor = Foot + rise;
                c.Low = math.min(c.Bed, (int)math.ceil(c.Floor));
                c.High = (int)math.ceil(Foot + math.sqrt(math.max(0f, limit * limit - c.Q2)) * Height);
            }

            /// <summary>How high fallen rock stands over the floor at the column, 0 beside it: great boulders, most of them toward the wall, and small ones in groups.</summary>
            private readonly float Boulders(int x, int z){
                return math.max(Boulder(x, z, GreatCell, GreatMin, GreatMax, 15u), Boulder(x, z, SmallCell, SmallMin, SmallMax, 17u));
            }

            /// <summary>The boulders of one size: at most one in a cell of a grid, wholly inside it, so a column asks its own cell only.</summary>
            private readonly float Boulder(int x, int z, int size, float least, float most, uint salt){
                int2 cell = (int2)math.floor(new float2(x, z) / size);
                uint h = Hash.Hash32(cell.x, cell.y, Seed, salt);
                float2 at = (float2)(cell * size) + most + (size - 1 - 2f * most) * new float2(h & 0xFF, h >> 8 & 0xFF) / 256f, d = at - Middle;
                // The way in stays free.
                float2 mouth = d - Dir * TubeFrom;
                if (math.dot(mouth, mouth) < (most + 7f) * (most + 7f)) return 0f;
                float2 q = new(math.dot(d, Axis) / Half, (d.y * Axis.x - d.x * Axis.y) / Across);
                float chance = salt == 15u ? .3f + .5f * math.saturate(math.dot(q, q)) : VolcanoDress.Value(at.x / 19f, at.y / 19f, Seed, 18u) > .52f ? .75f : .06f;
                if ((h >> 16 & 0xFF) >= 256f * chance) return 0f;
                float u = (h >> 24) / 256f, radius = math.lerp(least, most, u);
                d = new float2(x, z) - at;
                float left = radius * radius - math.dot(d, d) * (1f + .5f * VolcanoDress.Value(x / 3f, z / 3f, Seed, 16u));
                return left > 0f ? 1.15f * math.sqrt(left) : 0f;
            }

            /// <summary>Whether the dome over the hall holds the voxel at height <paramref name="y" /> of the column.</summary>
            private readonly bool Open(in Column c, int y){
                float e = math.max(0f, y - Foot) / Height, v = math.sqrt(c.Q2 + e * e);
                if (v <= 1f - Band) return true;
                if (v >= 1f + Band) return false;
                return v < Wall(new float3(c.X, y, c.Z));
            }

            /// <summary>Where a hall's wall runs at a place, as a share of its outline: broad bays and noses, with smaller ones on them.</summary>
            private readonly float Wall(float3 p){
                float n = .62f * Noise(p, 19f, Seed) + .38f * Noise(p, 7f, Seed ^ 0x5bd1e995u);
                return 1f + Band * math.clamp(3.4f * n - 1.7f, -1f, 1f);
            }

            /// <summary>
            ///     Whether the voxel lies in a crystal cave or in the rock kept round it: every voxel beside an own one does, so what the
            ///     room leaves of it is rock on both sides of a seam.
            /// </summary>
            public readonly bool InSkin(int x, int y, int z){
                if (Kind != HighlightKind.CrystalCave || y < Foot - HighlightShapes.Skin || y > Highest + 2f * HighlightShapes.Skin) return false;
                float2 d = new float2(x, z) - Middle;
                float3 axes = new(Half, Across, Height), q = new float3(math.dot(d, Axis), d.y * Axis.x - d.x * Axis.y, math.max(0f, y - Foot)) / axes;
                float v = math.sqrt(math.dot(q, q));
                if (v <= 1f - Band) return true;
                // The noise bends the wall, so its slope there counts double.
                q /= axes;
                float reach = 2f * HighlightShapes.Skin * math.sqrt(math.dot(q, q)) / v;
                return v < 1f + Band + reach && v < Wall(new float3(x, y, z)) + reach;
            }

            private readonly void Cleft(ref Column c, float along, float across){
                float t = along / Half;
                if (t * t >= 1f) return;
                c.Along = along;
                c.Beside = across - Bend(along);
                if (math.abs(c.Beside) > 1.2f * Across + LedgeWidth + CleftRough + 1f) return;
                c.Taper = math.sqrt(1f - t * t);
                c.Room = true;
                c.Q2 = t * t;
                c.Floor = Foot + .15f * Height * c.Q2 + 3f * VolcanoDress.Value(c.X / 7f, c.Z / 7f, Seed, 2u);
                if (Level >= 0) c.Floor -= ChannelDeep * math.saturate(1.8f * (1f - math.abs(c.Beside) / (ChannelWide * Across)));
                c.Low = (int)math.ceil(c.Floor);
                if (c.Low < Level) c.Bed = c.Low;
                c.High = (int)math.floor(Top - .25f * Height * c.Q2);
            }

            /// <summary>How far a ravine's middle lies beside its axis.</summary>
            private readonly float Bend(float along){
                return 12f * (VolcanoDress.Value(along / 24f, .5f, Seed, 4u) - .5f) + 5f * (VolcanoDress.Value(along / 9f, 30.5f, Seed, 4u) - .5f);
            }

            /// <summary>Whether a ravine is open at height <paramref name="y" /> of the column: narrower upwards, with ledges, and closed by its bridges.</summary>
            private readonly bool Split(in Column c, int y){
                float bottom = Foot + .15f * Height * c.Q2, top = Top - .25f * Height * c.Q2, h = math.saturate((y - bottom) / math.max(1f, top - bottom)), h4 = h * h * h * h;
                float beside = math.abs(c.Beside), narrow = Across * (1f - .32f * h), end = c.Taper * math.sqrt(math.max(0f, 1f - h4 * h4));
                float side = c.Beside < 0f ? 0f : 31.5f;
                // Noses and hollows in either wall.
                narrow *= .8f + .4f * VolcanoDress.Value(c.Along / 7f + side, y / 9f, Seed, 20u);
                if (beside >= end * (narrow + LedgeWidth) + CleftRough) return false;
                narrow += 2f * CleftRough * (Noise(new float3(c.X, y, c.Z), 4.5f, Seed) - .5f);
                if (beside >= end * (narrow + LedgeWidth)) return false;
                // Each step of the wall stands back by its own width, so a wider one over a narrower one leaves a ledge.
                if (beside >= end * narrow){
                    float step = math.floor((y + 5f * VolcanoDress.Value(c.Along / 15f, 8.5f + side, Seed, 5u)) / LedgeStep);
                    if (beside >= end * (narrow + LedgeWidth * VolcanoDress.Value(c.Along / 17f, step * 5.3f + side, Seed, 6u))) return false;
                }

                for (int i = 0; i < Bridges; i++){
                    float along = math.abs(c.Along - BridgeAlong[i]);
                    if (along >= 6.4f || math.abs(y - BridgeHigh[i]) > 10f) continue;
                    // An arch: wide and thick at the walls, slender in the middle, its two ends unlike each other.
                    float wall = math.saturate(beside / math.max(1f, narrow)), wall2 = wall * wall;
                    if (along >= 1.3f + 1.6f * VolcanoDress.Value(c.Beside / 4f, i * 9.5f, Seed, 7u) + 3.4f * wall2) continue;
                    float high = BridgeHigh[i] + 2.4f * (VolcanoDress.Value(c.X / 5f, c.Z / 5f, Seed, 8u) - .5f) + 1.6f * wall2;
                    float thick = 2.2f + (2.5f + 4f * VolcanoDress.Value(i * 7.5f, 3.5f + side, Seed, 7u)) * wall2;
                    if (y <= high && y > high - thick) return false;
                }

                return true;
            }

            private readonly void Tube(ref Column c, float2 d){
                float s = math.dot(d, Dir) - TubeFrom;
                if (s < 0f || s > TubeLength) return;
                float side = d.y * Dir.x - d.x * Dir.y, free = math.saturate(s / 8f);
                side -= 2f * TubeSwing * free * (VolcanoDress.Value(s / 13f, 20.5f, Seed, 9u) - .5f);
                // Its mouth in a hall opens like a funnel, on the same floor.
                float funnel = Kind == HighlightKind.Ravine ? 0f : .7f * TubeRadius * math.saturate(1f - (s - 3f) / 9f);
                float radius = TubeRadius + funnel + .7f * (VolcanoDress.Value(s / 5f, 40.5f, Seed, 9u) - .5f);
                c.TubeSide2 = side * side;
                if (c.TubeSide2 >= radius * radius) return;
                c.Tube = true;
                c.TubeRadius = radius;
                c.TubeHeight = TubeY + funnel + Slope * s + 2f * free * VolcanoDress.Value(s / 11f, 60.5f, Seed, 9u);
                c.Low = math.min(c.Low, (int)math.floor(c.TubeHeight - radius));
                c.High = math.max(c.High, (int)math.ceil(c.TubeHeight + radius));
            }

            /// <summary>Whether voxel <paramref name="y" /> of column <paramref name="c" /> is the highlight's own: air, or its fluid (<see cref="Wet" />).</summary>
            public readonly bool Takes(in Column c, int y){
                if (c.Tube){
                    float up = y - c.TubeHeight;
                    if (c.TubeSide2 + up * up < c.TubeRadius * c.TubeRadius) return true;
                }

                if (!c.Room) return false;
                if (Kind == HighlightKind.Ravine) return y >= c.Floor && Split(c, y);
                return y >= c.Bed && y < Level || y >= c.Floor && Open(c, y);
            }

            /// <summary>Whether an own voxel of the column holds the lake's fluid.</summary>
            public readonly bool Wet(in Column c, int y){
                return y >= c.Bed && y < Level;
            }

            /// <summary>
            ///     Whether voxel (<paramref name="x" />, <paramref name="y" />, <paramref name="z" />) lies beside or under the lake
            ///     and closer to it than <paramref name="width" />: never too few, where the bed is steep a little too many.
            /// </summary>
            public readonly bool NearLake(int x, int y, int z, float width){
                if (Level < 0 || y >= Level) return false;
                if (Kind == HighlightKind.Ravine){
                    float2 d = new float2(x, z) - Middle;
                    float along = math.dot(d, Axis), beside = math.abs(d.y * Axis.x - d.x * Axis.y - Bend(along));
                    // The bend turns the walls: across them it is a little less far than across the axis.
                    return math.abs(along) < Half + width && beside < 1.2f * Across + LedgeWidth + CleftRough + 1.6f * width + 1f && y > Level - Depth - width - 1f;
                }

                float2 l = new float2(x, z) - Lake;
                // The wobble of the shore's line moves it by up to a sixth.
                float2 axes = LakeAxes * 1.22f + width + 1f;
                l = new float2(math.dot(l, Axis), l.y * Axis.x - l.x * Axis.y) / axes;
                float q2 = math.dot(l, l);
                return q2 < 1f && y > Level - Depth * (1f - math.max(0f, q2 - .3f)) - 1.2f * width - 2f;
            }

            /// <summary>Whether voxel <paramref name="y" /> lies in the rock a dry hall keeps under its floor, so that it breaks into no cave below.</summary>
            public readonly bool Under(in Column c, int y){
                return c.Room && (Kind == HighlightKind.GiantHall || Kind == HighlightKind.DripstoneDome) && c.Bed == int.MaxValue && y < c.Floor && y >= c.Floor - FloorRock;
            }

            /// <summary>Whether a cave cell whose middle is <paramref name="p" /> takes the highlight's cave biome.</summary>
            public readonly bool Dresses(float3 p){
                if (Kind == HighlightKind.Ravine || p.y < Foot - Depth - BiomeMargin) return false;
                float2 d = p.xz - Middle;
                float3 q = new float3(math.dot(d, Axis), d.y * Axis.x - d.x * Axis.y, math.max(0f, p.y - Foot)) /
                           (new float3(Half, Across, Height) + BiomeMargin);
                return math.dot(q, q) < 1f;
            }
        }

        /// <summary>
        ///     Where a visitor of highlight <paramref name="f" /> arrives: the lowest open voxel of a dry column, in a hall toward
        ///     its tube, in a ravine on its bent middle, or on a bridge where lava fills the ground.
        /// </summary>
        public static int3 Stand(in Feature f){
            Space s = Space.Of(f);
            bool ravine = s.Kind == HighlightKind.Ravine;
            if (ravine && s.Foot < FloorMin)
                for (int i = 0; i < s.Bridges; i++)
                for (int step = 0; step < 5 * 24; step++){
                    int beside = step % 24, off = step / 24;
                    float side = (beside & 1) == 0 ? .5f * beside : -.5f * (beside + 1), along = (off & 1) == 0 ? .5f * off : -.5f * (off + 1);
                    int2 at = (int2)math.round(s.Middle + (s.BridgeAlong[i] + along) * s.Axis + side * new float2(-s.Axis.y, s.Axis.x));
                    if (!s.At(at.x, at.y, out Column c) || math.abs(c.Beside) > 2.5f) continue;
                    for (int y = (int)s.BridgeHigh[i] - 2; y < s.BridgeHigh[i] + 4; y++)
                        if (!s.Takes(c, y - 1) && s.Takes(c, y) && s.Takes(c, y + 1) && s.Takes(c, y + 2))
                            return new int3(at.x, y, at.y);
                }

            for (int step = 0; step < 32; step++){
                float at = ravine ? (step & 1) == 0 ? .5f * step : -.5f * (step + 1) : math.max(4f, s.TubeFrom - (s.Kind == HighlightKind.CaveLake ? 0f : 5f) - step);
                float2 p = s.Middle + at * (ravine ? new float2(-s.Axis.y, s.Axis.x) : s.Dir);
                int2 column = (int2)math.round(p);
                if (!s.At(column.x, column.y, out Column c) || !c.Room || c.Bed != int.MaxValue) continue;
                int y = (int)math.ceil(c.Floor);
                if (s.Takes(c, y) && s.Takes(c, y + 1) && s.Takes(c, y + 2)) return new int3(column.x, y, column.y);
            }

            return new int3(f.Centre.x, (int)s.TubeY, f.Centre.y);
        }

        /// <summary>The cave biome highlight <paramref name="f" /> gives the cells round it; stone: it keeps theirs.</summary>
        public static CaveBiome Biome(in Feature f){
            return (HighlightKind)f.Variant switch{
                HighlightKind.DripstoneDome or HighlightKind.CrystalCave => CaveBiome.Karst,
                HighlightKind.CaveLake when f.Activity != 0 => CaveBiome.Mossy,
                _ => CaveBiome.Stone
            };
        }

        /// <summary>Whether voxel (x, y, z) of a column whose top voxel is <paramref name="top" /> is the highlight's own.</summary>
        public static bool Contains(in Feature f, int x, int y, int z, int top){
            if (y > top - ColumnRoof || y <= Density.CavePass.FloorY) return false;
            Space s = Space.Of(f);
            return s.At(x, z, out Column c) && s.Takes(c, y);
        }
    }
}
