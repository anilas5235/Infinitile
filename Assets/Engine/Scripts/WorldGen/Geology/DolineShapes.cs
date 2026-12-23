using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The dolines of the karst land (§10.19, DEC-582): a soft green funnel with ribs of limestone and a shaft in its middle
    ///     that ends in the karst gallery under it. Their record fields, the height the bowl takes away
    ///     (<see cref="GraphInputs.Add" />, the only channel they draw, so the surface, the biome and the plants follow by
    ///     themselves), the shaft's space and the bare rock; <see cref="Density.DolineCarvePass" /> carves the shaft and
    ///     <see cref="DolineDress" /> writes the limestone. Arithmetic, square roots and divisions only, so every chunk and
    ///     every tool computes the same bits.
    ///     <para>
    ///         The record fields: <see cref="Feature.Depth" /> the bowl's depth, <see cref="Feature.Crater" /> the shaft's
    ///         radius, <see cref="Feature.Notch" /> the bowl's width across its long axis as a share, <see cref="Feature.Top" />
    ///         the ground at the bowl's middle, <see cref="Feature.Foot" /> the shaft's lowest voxel.
    ///     </para>
    /// </summary>
    public static class DolineShapes{
        /// <summary>The bowl's depth, at most <see cref="DepthShare" /> of its radius, so its sides stay walkable.</summary>
        public const float DepthMin = 6f, DepthMax = 10f, DepthShare = .55f;

        /// <summary>The shaft's radius, how far its axis swings, and how much wider it is over its last blocks.</summary>
        public const float ShaftMin = 2.5f, ShaftMax = 3.4f, ShaftSwing = 2f, ShaftFlare = 1f;

        /// <summary>The most the shaft's outline lies outside its radius, for bounds.</summary>
        public const float ShaftPad = ShaftSwing + ShaftFlare + 1.5f;

        /// <summary>The largest shape radius of a doline row: the ground is probed on rings outside it.</summary>
        public const int RadiusMax = 24;

        /// <summary>
        ///     The probes: <see cref="Probes" /> places, half of them <see cref="NearRing" /> outside the bowl, half <see cref="FarRing" />.
        ///     The near ones and the middle lie within <see cref="MaxRise" /> blocks of height, and no probe lies under <see cref="MinGround" />:
        ///     no river, lake or shore near the bowl.
        /// </summary>
        public const int Probes = 16, NearRing = 2, FarRing = 20;

        public const float MaxRise = 7f, MinGround = 131f;

        /// <summary>
        ///     A doline moves to the best of <see cref="Moves" /> places over a gallery, its own first, the others <see cref="MoveReach" />
        ///     blocks round it; that place lies at most <see cref="GalleryMax" /> outside the gallery's plan (under 0: inside).
        ///     Its row's list radius covers the move.
        /// </summary>
        public const int Moves = 9, MoveReach = 8;

        public const float GalleryMax = -.018f;

        /// <summary>The bowl's middle lies at least this high, over the sea and the rivers.</summary>
        public const float MinFloor = 132f;

        /// <summary>The length of the shaft from the bowl to the gallery's level: under the cave cover, and not too deep.</summary>
        public const float ShaftLengthMin = 14f, ShaftLengthMax = 60f;

        /// <summary>What the cave system field has to reach at the gallery's level: there the galleries run at full width.</summary>
        public const float SystemMin = .4f;

        /// <summary>
        ///     The bare rock: a ring round the shaft, and ribs that run from it up the bowl to this share of its radius, where a noise
        ///     round the bowl (<see cref="RibTurns" /> lattice cells per radian) passes <see cref="RibMin" />, rising by <see cref="RibTaper" />
        ///     to the rim, so they run out upwards; a second one of <see cref="RibSpan" /> blocks breaks them up by <see cref="RibBreak" />.
        /// </summary>
        public const float RimWidth = 1.6f, RibTo = .92f, RibTurns = 3f, RibMin = .54f, RibTaper = .34f, RibSpan = 3f, RibBreak = .3f;

        /// <summary>The share of the trees and other tall plants that stand in the bowl, and how far round it: the bowl stays a clearing.</summary>
        public const float TreeKeep = .06f, TreeMargin = 2f;

        /// <summary>How thick the shaft's limestone wall is.</summary>
        public const float WallWidth = 1.5f;

        private const float Lobe = .26f, LobeSpan = 7f;

        /// <summary>The roll indices of a doline's own fields (the list's rolls end at 39).</summary>
        private const int RollDepth = 48, RollShaft = 49, RollWidth = 50, RollX = 51, RollZ = 52;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float U(uint hash, int roll){
            return IslandShapes.U(hash, roll);
        }

        /// <summary>Place <paramref name="k" /> of the <see cref="Moves" /> round doline <paramref name="f" />, on the graph's point lattice.</summary>
        public static int2 Move(in Feature f, int k){
            return f.Centre + (k switch{
                0 => int2.zero,
                1 => new int2(1, 0),
                2 => new int2(-1, 0),
                3 => new int2(0, 1),
                4 => new int2(0, -1),
                5 => new int2(1, 1),
                6 => new int2(-1, 1),
                7 => new int2(1, -1),
                _ => new int2(-1, -1)
            }) * (k < 5 ? MoveReach : MoveReach / 2);
        }

        /// <summary>Probe <paramref name="k" /> round doline <paramref name="f" />, on the graph's point lattice.</summary>
        public static int2 Probe(in Feature f, int k){
            float r = f.ShapeRadius + (k < Probes / 2 ? NearRing : FarRing), d = .70710678f * r;
            float2 p = (k & 7) switch{
                0 => new float2(r, 0f),
                1 => new float2(d, d),
                2 => new float2(0f, r),
                3 => new float2(-d, d),
                4 => new float2(-r, 0f),
                5 => new float2(-d, -d),
                6 => new float2(0f, -r),
                _ => new float2(d, -d)
            };
            return GraphPoints.Snap(f.Centre + (int2)math.round(p));
        }

        /// <summary>
        ///     The middle of doline <paramref name="f" /> beside the lattice point it was read at: half a lattice cell off along x and
        ///     z. On the point itself the bowl's interpolated height would crease along a straight line through its middle.
        /// </summary>
        public static int2 Middle(in Feature f){
            return f.Centre + new int2(U(f.Hash, RollX) < .5f ? -2 : 2, U(f.Hash, RollZ) < .5f ? -2 : 2);
        }

        /// <summary>
        ///     The record fields of doline <paramref name="f" /> over a gallery at <paramref name="level" />, from its hash, its base
        ///     height and the ground at its probes; false where it does not fit (steep or wet ground, a gallery too near or too deep).
        /// </summary>
        public static unsafe bool Fit(ref Feature f, float level, float* ground){
            f.Depth = math.min(math.lerp(DepthMin, DepthMax, U(f.Hash, RollDepth)), DepthShare * f.ShapeRadius);
            f.Crater = math.lerp(ShaftMin, ShaftMax, U(f.Hash, RollShaft));
            f.Notch = math.lerp(.8f, 1f, U(f.Hash, RollWidth));
            f.Top = f.BaseY - f.Depth;
            f.Foot = math.floor(level) - 1f;
            if (!(f.Top >= MinFloor)) return false;
            float length = f.Top - level;
            if (!(length >= ShaftLengthMin && length <= ShaftLengthMax)) return false;
            float low = f.BaseY, high = f.BaseY;
            for (int k = 0; k < Probes; k++){
                if (!(ground[k] >= MinGround)) return false;
                if (k >= Probes / 2) continue;
                low = math.min(low, ground[k]);
                high = math.max(high, ground[k]);
            }

            return high - low <= MaxRise;
        }

        /// <summary>The distance from the middle of <paramref name="f" /> in shares of the bowl's uneven outline: 1 at its rim, which stays inside the shape radius.</summary>
        public static float Share(in Feature f, float dx, float dz){
            float along = f.Dir.x * dx + f.Dir.y * dz, across = (f.Dir.x * dz - f.Dir.y * dx) / f.Notch;
            float lobe = VolcanoDress.Value((f.Centre.x + dx) / LobeSpan, (f.Centre.y + dz) / LobeSpan, f.Hash, HashSalts.Doline);
            return math.sqrt(along * along + across * across) * (1f + Lobe * lobe) / f.ShapeRadius;
        }

        /// <summary>What the bowl of <paramref name="f" /> adds to the ground at (<paramref name="dx" />, <paramref name="dz" />) from its middle: 0 at its rim, −depth from the shaft's edge inwards.</summary>
        public static float Height(in Feature f, float dx, float dz){
            float t = Share(f, dx, dz);
            if (t >= 1f) return 0f;
            float edge = (f.Crater + 1f) / f.ShapeRadius;
            t = math.max(0f, t - edge) / (1f - edge);
            float s = 1f - t * t;
            return -f.Depth * s * s;
        }

        /// <summary>The shaft's middle at height <paramref name="y" />, and in z its radius there.</summary>
        public static float3 Shaft(in Feature f, int y){
            float swing = ShaftSwing * math.saturate((f.Top - y) / 12f);
            float x = 2f * VolcanoDress.Value(y / 9f, .5f, f.Hash, HashSalts.Doline + 1u) - 1f, z = 2f * VolcanoDress.Value(y / 9f, 7.5f, f.Hash, HashSalts.Doline + 1u) - 1f;
            float radius = f.Crater + .8f * (VolcanoDress.Value(y / 6f, 14.5f, f.Hash, HashSalts.Doline + 1u) - .5f) + ShaftFlare * math.saturate((f.Foot + 7f - y) / 5f);
            return new float3(f.Centre + swing * new float2(x, z), radius);
        }

        /// <summary>
        ///     How far column (<paramref name="x" />, <paramref name="z" />) lies outside the shaft of <paramref name="axis" />
        ///     (<see cref="Shaft" /> at <paramref name="y" />): 0 or less inside, uneven by half a block.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Outside(in Feature f, in float3 axis, int x, int y, int z){
            float2 d = new float2(x, z) - axis.xy;
            float r = math.sqrt(d.x * d.x + d.y * d.y);
            if (r > axis.z + WallWidth + 1f) return r - axis.z;
            return r - axis.z + VolcanoDress.Value(x / 3f, z / 3f + (y >> 1) * .37f, f.Hash, HashSalts.Doline + 2u) - .5f;
        }

        /// <summary>Whether the shaft of <paramref name="f" /> takes voxel (x, y, z) of a column whose top voxel is <paramref name="top" />.</summary>
        public static bool Contains(in Feature f, int x, int y, int z, int top){
            if (y > top || y < f.Foot) return false;
            float reach = f.Crater + ShaftPad, dx = x - f.Centre.x, dz = z - f.Centre.y;
            return dx * dx + dz * dz <= reach * reach && Outside(f, Shaft(f, y), x, y, z) <= 0f;
        }

        /// <summary>Whether the ground at (<paramref name="dx" />, <paramref name="dz" />) from the middle of <paramref name="f" /> is bare rock, which carries no plant.</summary>
        public static bool Bare(in Feature f, float dx, float dz){
            float d2 = dx * dx + dz * dz, rim = f.Crater + RimWidth;
            if (d2 >= (float)f.ShapeRadius * f.ShapeRadius) return false;
            if (d2 < rim * rim) return true;
            float t = Share(f, dx, dz);
            if (t >= RibTo) return false;
            float2 turn = new float2(dx, dz) * (RibTurns / math.sqrt(d2));
            float rib = VolcanoDress.Value(turn.x, turn.y, f.Hash, HashSalts.Doline + 3u);
            return rib + RibBreak * (VolcanoDress.Value((f.Centre.x + dx) / RibSpan, (f.Centre.y + dz) / RibSpan, f.Hash, HashSalts.Doline + 4u) - .5f) > RibMin + RibTaper * t;
        }

        /// <summary>The share of the tall plants that stay at (<paramref name="dx" />, <paramref name="dz" />) from the middle of <paramref name="f" />.</summary>
        public static float Trees(in Feature f, float dx, float dz){
            float reach = f.ShapeRadius + TreeMargin;
            return dx * dx + dz * dz < reach * reach ? TreeKeep : 1f;
        }
    }
}
