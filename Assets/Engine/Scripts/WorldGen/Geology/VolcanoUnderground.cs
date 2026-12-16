using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The land volcano's underground (§10.18): the magma chamber (DEC-813), the vent pipe (DEC-569), the plug of a
    ///     quiet pipe and the radial dykes (DEC-816, AD-218), all from the volcano's record alone, so every chunk that lists
    ///     the volcano computes the same shapes. Arithmetic, square roots and divisions only (W2-ID-02).
    ///     <para>
    ///         The chamber lies under the volcano's centre on active and dormant volcanoes: a flat ellipsoid, round in x and
    ///         z, lava (carved lava, AD-192) up to its level and an air dome above. An active volcano's pipe is lava from the
    ///         chamber's middle up to its column's top voxel under the crater's lava lake, a pillar through the dome; a quiet
    ///         one is a basalt plug of the same shape. The pipe runs straight up with a little noise (DEC-819): its axis wanders
    ///         a few blocks and its radius wobbles along the height, both fading out at the chamber's middle and at the
    ///         crater floor. Positions are voxel centres (x + 0.5, y + 0.5, z + 0.5).
    ///     </para>
    /// </summary>
    public static class VolcanoUnderground{
        /// <summary>
        ///     The chamber's middle y and its half width (x, z) and half height: DEC-819 doubled DEC-813's size to 80…160 wide
        ///     and 20…40 high; the middle at y 34…60 keeps the floor at y 14 or higher.
        /// </summary>
        public const int ChamberYMin = 34, ChamberYMax = 60;

        public const float ChamberHalfWidthMin = 40f, ChamberHalfWidthMax = 80f, ChamberHalfHeightMin = 10f, ChamberHalfHeightMax = 20f;

        /// <summary>The chamber's lava fills it up to its middle plus this share of the half height (AD-219); the rest is the dome.</summary>
        public const float ChamberLavaShare = .25f;

        /// <summary>The vent pipe's radius: 2…4 (DEC-819; DEC-569 had 3…6).</summary>
        public const int PipeRadiusMin = 2, PipeRadiusMax = 4;

        /// <summary>
        ///     The pipe's noise (DEC-819): the axis wanders up to <see cref="PipeWander" /> blocks in x and z (1D gradient noise
        ///     over y, wavelength <see cref="PipeWanderWavelength" />) and the radius by up to <see cref="PipeWobble" />
        ///     (wavelength <see cref="PipeWobbleWavelength" />); no voxel of the pipe lies more than radius +
        ///     <see cref="PipeSwing" /> from the volcano's centre.
        /// </summary>
        public const float PipeWander = 3f, PipeWanderWavelength = 40f, PipeWobble = 1f, PipeWobbleWavelength = 16f, PipeSwing = PipeWander * 1.4142136f + PipeWobble;

        /// <summary>An extinct volcano's plug starts at y 24…60 (it has no chamber).</summary>
        public const int PlugBottomMin = 24, PlugBottomMax = 60;

        /// <summary>
        ///     The chamber's and the pipe's own seal (AD-219): carved air or water of another carver within this distance of
        ///     their lava (outside the chamber) becomes rock, so no cave meets the lava from the side or below.
        /// </summary>
        public const float Shell = 1.5f;

        /// <summary>No voxel of a chamber or a pipe lies farther than this from the volcano's axis (in x and z).</summary>
        private const float ContainsReach = ChamberHalfWidthMax + PipeRadiusMax + PipeSwing + 1f;

        /// <summary>
        ///     The radial dykes (DEC-816, AD-222): 2…4 vertical basalt walls 2…4 thick along hashed directions, from two
        ///     blocks past the pipe out to 0.5…0.8 R, from the chamber's middle (an extinct volcano's plug bottom) up to
        ///     10…30 under the column's top and never over the cone's height.
        /// </summary>
        public const int DykeMin = 2, DykeMax = 4, DykeThickMin = 2, DykeThickMax = 4;

        public const float DykeReachMin = .5f, DykeReachMax = .8f, DykeBelowMin = 10f, DykeBelowMax = 30f;

        /// <summary>The roll indices (the volcano shapes use 46…87 and 128 up).</summary>
        private const int RollChamberY = 88, RollChamberWidth = 89, RollChamberHeight = 90, RollPipe = 91, RollPlug = 92, RollDykes = 300, RollDyke0 = 301,
            RollWanderX = 400, RollWanderZ = 440, RollWobble = 480;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float U(uint hash, int roll){
            return (FeatureList.Roll(hash, roll) & 0xFFFFFF) / 16777216f;
        }

        /// <summary>Whether volcano <paramref name="f" /> has a magma chamber: active and dormant ones (DEC-533, DEC-813).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasChamber(in Feature f){
            return !f.IsMember && f.Activity != VolcanoShapes.Extinct;
        }

        /// <summary>Whether volcano <paramref name="f" />'s pipe holds lava: an active one (DEC-569); the others are plugged with basalt.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasLavaPipe(in Feature f){
            return !f.IsMember && f.Activity == VolcanoShapes.Active;
        }

        /// <summary>A volcano's chamber: the centre (x, z of the volcano), its half axes and the highest lava layer.</summary>
        public struct Chamber{
            public float3 Centre;
            public float HalfWidth, HalfHeight;

            /// <summary>Voxels at or under this layer inside the ellipsoid are lava; above it the dome is air.</summary>
            public int Level;

            /// <summary>The ellipsoid's value at a voxel centre: under 1 inside.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly float Value(float3 p){
                float3 d = p - Centre;
                return (d.x * d.x + d.z * d.z) / (HalfWidth * HalfWidth) + d.y * d.y / (HalfHeight * HalfHeight);
            }

            /// <summary>The ellipsoid's value with both half axes grown by <paramref name="by" />.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly float Grown(float3 p, float by){
                float3 d = p - Centre;
                float a = HalfWidth + by, h = HalfHeight + by;
                return (d.x * d.x + d.z * d.z) / (a * a) + d.y * d.y / (h * h);
            }
        }

        /// <summary>The chamber of volcano <paramref name="f" /> (whether it has one: <see cref="HasChamber" />).</summary>
        public static Chamber ChamberOf(in Feature f){
            float y = ChamberYMin + (int)(FeatureList.Roll(f.Hash, RollChamberY) % (uint)(ChamberYMax - ChamberYMin + 1));
            float a = math.lerp(ChamberHalfWidthMin, ChamberHalfWidthMax, U(f.Hash, RollChamberWidth));
            float h = math.lerp(ChamberHalfHeightMin, ChamberHalfHeightMax, U(f.Hash, RollChamberHeight));
            return new Chamber{
                Centre = new float3(f.Centre.x + .5f, y + .5f, f.Centre.y + .5f), HalfWidth = a, HalfHeight = h,
                Level = (int)math.floor(y + ChamberLavaShare * h)
            };
        }

        /// <summary>The vent pipe's (and plug's) radius of volcano <paramref name="f" />.</summary>
        public static int PipeRadius(in Feature f){
            return PipeRadiusMin + (int)(FeatureList.Roll(f.Hash, RollPipe) % (uint)(PipeRadiusMax - PipeRadiusMin + 1));
        }

        /// <summary>A hashed unit direction: a point in the ring ¼…1 of the square, normalised (four tries, else +x).</summary>
        private static float2 Direction(uint hash, int roll){
            for (int i = 0; i < 4; i++){
                float2 q = new(2f * U(hash, roll + 2 * i) - 1f, 2f * U(hash, roll + 2 * i + 1) - 1f);
                float l2 = q.x * q.x + q.y * q.y;
                if (l2 < .0625f || l2 > 1f) continue;
                return q / math.sqrt(l2);
            }

            return new float2(1f, 0f);
        }

        /// <summary>1D gradient noise in about −1…1 at <paramref name="x" /> ≥ 0 (quintic fade, gradients from rolls <paramref name="roll" /> + cell).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Noise(uint hash, int roll, float x){
            int i = (int)math.floor(x);
            float f = x - i, g0 = 2f * U(hash, roll + i) - 1f, g1 = 2f * U(hash, roll + i + 1) - 1f;
            float s = f * f * f * (f * (f * 6f - 15f) + 10f);
            return 2f * math.lerp(g0 * f, g1 * (f - 1f), s);
        }

        /// <summary>
        ///     A volcano's pipe (or plug): straight up the volcano's axis with a little noise (DEC-819), from the chamber's middle
        ///     (or the plug's bottom) to the crater floor.
        /// </summary>
        public struct Pipe{
            public float2 Centre;
            public float Bottom, Span;
            public int Radius, Lowest;
            public uint Hash;

            /// <summary>The noise's weight at layer <paramref name="y" />: 0 at the bottom and at the crater floor, 1 between.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private readonly float Fade(int y){
                float t = math.saturate((y + .5f - Bottom) / Span);
                return math.min(1f, 6f * t * (1f - t));
            }

            /// <summary>The axis (world x, z) at layer <paramref name="y" />.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly float2 Axis(int y){
                float w = PipeWander * Fade(y), s = math.max(0, y) / PipeWanderWavelength;
                // z on a lattice shifted by half a cell: the noise is zero on its own lattice, so a shared one would pull the
                // axis back to the centre every wavelength.
                return Centre + w * new float2(Noise(Hash, RollWanderX, s), Noise(Hash, RollWanderZ, s + .5f));
            }

            /// <summary>The radius at layer <paramref name="y" />, at least 1.5.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly float RadiusAt(int y){
                return math.max(1.5f, Radius + PipeWobble * Fade(y) * Noise(Hash, RollWobble, math.max(0, y) / PipeWobbleWavelength));
            }

            /// <summary>Whether column (x, z) at layer <paramref name="y" /> lies in the pipe's section (any height).</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly bool Inside(int x, int y, int z){
                float2 d = new float2(x, z) - Axis(y);
                float r = RadiusAt(y);
                return d.x * d.x + d.y * d.y <= r * r;
            }
        }

        /// <summary>The pipe of volcano <paramref name="f" />.</summary>
        public static Pipe PipeOf(in Feature f){
            int bottom = PipeBottom(f);
            return new Pipe{
                Centre = new float2(f.Centre.x, f.Centre.y), Radius = PipeRadius(f), Lowest = bottom, Bottom = bottom,
                Span = math.max(1f, f.Top - f.Depth - bottom), Hash = f.Hash
            };
        }

        /// <summary>
        ///     The lowest layer of the pipe or plug: the chamber's middle on active and dormant volcanoes, a hashed y on extinct
        ///     ones.
        /// </summary>
        public static int PipeBottom(in Feature f){
            if (HasChamber(f)) return (int)math.floor(ChamberOf(f).Centre.y);
            return PlugBottomMin + (int)(FeatureList.Roll(f.Hash, RollPlug) % (uint)(PlugBottomMax - PlugBottomMin + 1));
        }

        /// <summary>
        ///     Whether voxel (x, y, z) lies in the pipe of volcano <paramref name="f" />, under its column's top voxel
        ///     <paramref name="top" /> (the plug as well as the lava pipe).
        /// </summary>
        public static bool InPipe(in Feature f, int x, int y, int z, int top){
            Pipe p = PipeOf(f);
            return y >= p.Lowest && y <= top && p.Inside(x, y, z);
        }

        /// <summary>The number of radial dykes of volcano <paramref name="f" />.</summary>
        public static int DykeCount(in Feature f){
            return DykeMin + (int)(FeatureList.Roll(f.Hash, RollDykes) % (uint)(DykeMax - DykeMin + 1));
        }

        /// <summary>A radial dyke: its unit direction, half thickness, reach from the centre and how far under the column's top it stops.</summary>
        public struct Dyke{
            public float2 Dir;
            public float HalfThick, Reach, Below;

            /// <summary>Where the dyke starts along its direction: 2 blocks past the pipe's radius.</summary>
            public float Inner;
        }

        /// <summary>Dyke <paramref name="k" /> of volcano <paramref name="f" />: a hashed direction (a point in the ring ¼…1 of the square, normalised).</summary>
        public static Dyke DykeOf(in Feature f, int k){
            int roll = RollDyke0 + 8 * k;
            float2 v = Direction(f.Hash, roll);

            int thick = DykeThickMin + (int)(FeatureList.Roll(f.Hash, roll + 5) % (uint)(DykeThickMax - DykeThickMin + 1));
            return new Dyke{
                Dir = v, HalfThick = thick * .5f, Reach = f.ShapeRadius * math.lerp(DykeReachMin, DykeReachMax, U(f.Hash, roll + 6)),
                Below = math.lerp(DykeBelowMin, DykeBelowMax, U(f.Hash, roll + 7)), Inner = PipeRadius(f) + 2f
            };
        }

        /// <summary>Whether column (x, z) lies in dyke <paramref name="d" /> of volcano <paramref name="f" /> (outside the pipe).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool InDyke(in Feature f, in Dyke d, int x, int z){
            float dx = x - f.Centre.x, dz = z - f.Centre.y;
            float along = d.Dir.x * dx + d.Dir.y * dz;
            if (along < d.Inner || along > d.Reach) return false;
            return math.abs(d.Dir.x * dz - d.Dir.y * dx) < d.HalfThick;
        }

        /// <summary>
        ///     Whether voxel (x, y, z) is carved by the chamber or the pipe of volcano <paramref name="f" /> (before their seal):
        ///     inside the chamber's ellipsoid, or inside an active volcano's pipe under its column's top voxel <paramref name="top" />.
        ///     The cave dressing reads it (DEC-818), and the flora's carved test.
        /// </summary>
        public static bool Contains(in Feature f, int x, int y, int z, int top){
            float dx = x - f.Centre.x, dz = z - f.Centre.y;
            if (dx * dx + dz * dz > ContainsReach * ContainsReach) return false;
            if (HasChamber(f) && ChamberOf(f).Value(new float3(x + .5f, y + .5f, z + .5f)) < 1f) return true;
            return HasLavaPipe(f) && InPipe(f, x, y, z, top);
        }
    }
}
