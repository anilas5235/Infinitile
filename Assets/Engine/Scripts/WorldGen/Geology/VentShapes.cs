using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The vent fields of the deep sea (§10.18): a long, low swell on the sea floor with a bent crack along its back. Their
    ///     record fields from the hash, the height they add at a column (<see cref="GraphInputs.Add" />, the only channel they
    ///     draw, so the biome and the surface rules stay the sea's) and the places of their chimneys;
    ///     <see cref="VentDress" /> writes the rock. Arithmetic, square roots and divisions only, so every chunk and every tool
    ///     computes the same bits.
    ///     <para>
    ///         The record fields: <see cref="Feature.Top" /> the height the swell's back aims at, <see cref="Feature.Foot" /> how
    ///         far it rises over the floor at the centre, <see cref="Feature.Notch" /> its half width, <see cref="Feature.Crater" />
    ///         the crack's half width, <see cref="Feature.Depth" /> the crack's depth, <see cref="Feature.Dir" /> the direction it runs in.
    ///     </para>
    /// </summary>
    public static class VentShapes{
        /// <summary>
        ///     The clearance ring: <see cref="ClearPoints" /> points <see cref="ClearRadius" /> round the centre that must all lie
        ///     in the deep sea (unlifted C under <see cref="ClearOcean" />) and out of the sea ice (<see cref="ClearTemperature" />).
        /// </summary>
        public const int ClearPoints = 8, ClearRadius = 128;

        public const float ClearOcean = -.455f, ClearTemperature = -.28f;

        /// <summary>How deep under the sea the swell's back aims, its least and most rise, and its half width.</summary>
        public const float DepthMin = 25f, DepthMax = 30f, RiseMin = 8f, RiseMax = 40f, HalfWidthMin = 45f, HalfWidthMax = 60f;

        /// <summary>Half the swell's length in shares of the shape radius; with the bend and the lobes no part of it leaves the shape radius.</summary>
        public const float HalfLength = .86f;

        /// <summary>The swell's outline: it bends to one side and in an S by these shares of its half length, and swings by ± <see cref="Lobe" /> over <see cref="LobeSpan" /> blocks.</summary>
        public const float BendMax = .16f, SnakeMax = .12f, Lobe = .12f, LobeSpan = 41f;

        /// <summary>The bumps on the swell: ± half of this over so many blocks.</summary>
        public const float Bump = 5f, BumpSpan = 17f;

        /// <summary>
        ///     The crack: its half width and depth, the wall's run, the swing of its line and of its width along it, and the
        ///     shares of the half length between which it closes.
        /// </summary>
        public const float CrackMin = 8f, CrackMax = 12f, CrackDepthMin = 10f, CrackDepthMax = 13f, CrackWall = 4f, CrackSwing = 5f, CrackSwingSpan = 23f,
            CrackNarrow = .3f, CrackNarrowSpan = 29f, CrackWhole = .5f, CrackEnd = .82f;

        /// <summary>The chimneys: so many in so many groups, the main one's height, the others' and their most as a share of the main one's.</summary>
        public const int ChimneysMin = 5, ChimneysMax = 9, GroupsMin = 2, GroupsMax = 3;

        public const float MainMin = 11f, MainMax = 14f, OtherMin = 4f, OtherMax = 8f, OtherShare = .62f;

        /// <summary>How far a chimney's middle keeps from its chunk's edge: its foot's radius, its lean and its foot's flare fit in between.</summary>
        public const int ChimneyMargin = 6;

        /// <summary>No chimney's top comes nearer to the sea's surface than this.</summary>
        public const int ChimneyClear = 8;

        /// <summary>How far past the swell's foot no plant grows, in blocks.</summary>
        public const float BareMargin = 10f;

        /// <summary>The roll indices of a vent field's own fields (the list's rolls end at 39).</summary>
        private const int RollWidth = 48, RollTop = 49, RollCrack = 50, RollDepth = 51, RollBend = 52, RollSnake = 53, RollCount = 54, RollGroups = 55, RollMain = 56, RollGroup0 = 60,
            RollChimney0 = 80;

        /// <summary>The rolls a chimney takes from <see cref="RollChimney0" /> on.</summary>
        private const int ChimneyRolls = 10;

        /// <summary>Point <paramref name="k" /> of the clearance ring round <paramref name="centre" /> (a lattice column), on the lattice.</summary>
        public static int2 ClearPoint(int2 centre, int k){
            const int r = ClearRadius, d = 88; // ClearRadius / √2 on the lattice
            switch (k & 7){
                case 0: return centre + new int2(r, 0);
                case 1: return centre + new int2(d, d);
                case 2: return centre + new int2(0, r);
                case 3: return centre + new int2(-d, d);
                case 4: return centre + new int2(-r, 0);
                case 5: return centre + new int2(-d, -d);
                case 6: return centre + new int2(0, -r);
                default: return centre + new int2(d, -d);
            }
        }

        /// <summary>Whether the ring's (unlifted continentalness, temperature) pairs at <paramref name="values" /> all lie in the deep sea off the ice (NaN fails).</summary>
        public static unsafe bool Clear(float* values){
            for (int k = 0; k < ClearPoints; k++)
                if (!(values[2 * k] < ClearOcean && values[2 * k + 1] >= ClearTemperature))
                    return false;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float U(uint hash, int roll){
            return IslandShapes.U(hash, roll);
        }

        /// <summary>The record fields of vent field <paramref name="f" /> from its hash and its base height (the floor at its centre; NaN: no swell).</summary>
        public static void Heights(ref Feature f){
            f.Notch = math.lerp(HalfWidthMin, HalfWidthMax, U(f.Hash, RollWidth));
            f.Crater = math.lerp(CrackMin, CrackMax, U(f.Hash, RollCrack));
            f.Depth = math.lerp(CrackDepthMin, CrackDepthMax, U(f.Hash, RollDepth));
            float top = IslandShapes.Sea - math.lerp(DepthMin, DepthMax, U(f.Hash, RollTop));
            f.Foot = math.isnan(f.BaseY) ? 0f : math.clamp(top - f.BaseY, RiseMin, RiseMax);
            f.Top = math.isnan(f.BaseY) ? top : f.BaseY + f.Foot;
        }

        // ---- The line ----------------------------------------------------------------------------------------------------

        /// <summary>How far the swell's middle line lies to the side at <paramref name="q" /> (shares of the half length from the centre).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Bend(in Feature f, float q){
            float bend = BendMax * (2f * U(f.Hash, RollBend) - 1f), snake = SnakeMax * (2f * U(f.Hash, RollSnake) - 1f);
            return HalfLength * f.ShapeRadius * q * (bend * q + snake * (1f - q * q));
        }

        /// <summary>How far the crack's middle line lies off the swell's at <paramref name="along" /> blocks from the centre.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Swing(in Feature f, float along){
            return CrackSwing * (2f * VolcanoDress.Value(along / CrackSwingSpan, .5f, f.Hash, HashSalts.VentField) - 1f);
        }

        /// <summary>The crack's half width at <paramref name="along" /> blocks from the centre; 0 past its ends.</summary>
        public static float CrackHalf(in Feature f, float along){
            float q = math.abs(along) / (HalfLength * f.ShapeRadius);
            if (q >= CrackEnd) return 0f;
            float narrow = 1f - CrackNarrow * VolcanoDress.Value(along / CrackNarrowSpan, 1.5f, f.Hash, HashSalts.VentField);
            return f.Crater * narrow * (1f - IslandShapes.Smooth(CrackWhole, CrackEnd, q));
        }

        /// <summary>
        ///     Where the point (<paramref name="dx" />, <paramref name="dz" />) from the centre of <paramref name="f" /> lies on it:
        ///     <paramref name="along" /> its line, <paramref name="off" /> the crack's middle in blocks (signed); returns the
        ///     distance from the swell's middle line and centre in shares of its extent, 1 at its foot.
        /// </summary>
        public static float Locate(in Feature f, float dx, float dz, out float along, out float off){
            along = f.Dir.x * dx + f.Dir.y * dz;
            float half = HalfLength * f.ShapeRadius, q = along / half;
            float side = f.Dir.x * dz - f.Dir.y * dx - Bend(f, q), v = side / f.Notch;
            off = side - Swing(f, along);
            float lobe = 2f * VolcanoDress.Value((f.Centre.x + dx) / LobeSpan, (f.Centre.y + dz) / LobeSpan, f.Hash, HashSalts.VentField + 1u) - 1f;
            return math.sqrt(q * q + v * v) * (1f + Lobe * lobe);
        }

        /// <summary>The height vent field <paramref name="f" /> adds at (<paramref name="dx" />, <paramref name="dz" />) from its centre; 0 past its foot.</summary>
        public static float Height(in Feature f, float dx, float dz){
            float d = Locate(f, dx, dz, out float along, out float off);
            if (d >= 1f || f.Foot <= 0f) return 0f;
            float body = (1f - d * d) * (1f - d * d);
            float bump = VolcanoDress.Value((f.Centre.x + dx) / BumpSpan, (f.Centre.y + dz) / BumpSpan, f.Hash, HashSalts.VentField + 2u) - .5f;
            float half = CrackHalf(f, along), height = body * (f.Foot + Bump * bump);
            if (half <= 1f) return height;
            // A narrow end of the crack is shallow too.
            float cut = f.Depth * math.min(1f, half / (.6f * f.Crater));
            return height - cut * (1f - IslandShapes.Smooth(half - CrackWall, half + 1f, math.abs(off)));
        }

        /// <summary>Whether plants keep off (<paramref name="dx" />, <paramref name="dz" />) from the centre of <paramref name="f" />: on the swell and a margin round it.</summary>
        public static bool Bare(in Feature f, float dx, float dz){
            return dx * dx + dz * dz < (float)f.Radius * f.Radius && Locate(f, dx, dz, out _, out _) < 1f + BareMargin / f.Notch;
        }

        // ---- The chimneys ------------------------------------------------------------------------------------------------

        /// <summary>One chimney: the column it stands on, its height, its foot's and tip's radius, and where its lower and its whole length lean to.</summary>
        public struct Chimney{
            public int2 At;
            public float Height, Foot, Tip;
            public float2 Bow, Lean;
        }

        /// <summary>The number of chimneys of vent field <paramref name="f" />.</summary>
        public static int ChimneyCount(in Feature f){
            return ChimneysMin + (int)(FeatureList.Roll(f.Hash, RollCount) % (uint)(ChimneysMax - ChimneysMin + 1));
        }

        /// <summary>
        ///     Chimney <paramref name="i" /> of vent field <paramref name="f" />: in groups along the crack's edges, the first
        ///     one of a hashed group the tallest. Its middle keeps <see cref="ChimneyMargin" /> off its chunk's edges, so one
        ///     chunk holds all of it (AD-137) and measures its foot.
        /// </summary>
        public static Chimney ChimneyAt(in Feature f, int i){
            int groups = GroupsMin + (int)(FeatureList.Roll(f.Hash, RollGroups) % (uint)(GroupsMax - GroupsMin + 1)), g = i % groups, place = i / groups;
            float half = HalfLength * f.ShapeRadius;
            // The groups' even places along the crack, each off it by a roll.
            float q = (g - .5f * (groups - 1)) * (groups == 2 ? .5f : .4f) + .14f * (U(f.Hash, RollGroup0 + 3 * g) - .5f);
            float along = q * half, crack = CrackHalf(f, along);
            int tall = (int)(FeatureList.Roll(f.Hash, RollMain) % (uint)groups);
            // The main chimney's group stands on the crack's rim, where its top clears the back; the others in the crack and at its edge.
            float reach = g == tall ? crack + math.lerp(1f, 3f, U(f.Hash, RollGroup0 + 3 * g + 2)) : crack * math.lerp(.55f, 1.05f, U(f.Hash, RollGroup0 + 3 * g + 2));
            float off = (U(f.Hash, RollGroup0 + 3 * g + 1) < .5f ? -1f : 1f) * reach;
            float side = off + Swing(f, along) + Bend(f, q);
            float2 at = f.Centre + f.Dir * along + new float2(-f.Dir.y, f.Dir.x) * side;
            int roll = RollChimney0 + ChimneyRolls * i;
            if (place > 0){
                // Round the group's first chimney, a third of a turn apart.
                float2 u = FeatureList.Direction(FeatureList.Roll(f.Hash, RollChimney0 + ChimneyRolls * g));
                for (int k = 1; k < place; k++) u = new float2(-.5f * u.x - .8660254f * u.y, .8660254f * u.x - .5f * u.y);
                at += u * math.lerp(5f, 8f, U(f.Hash, roll + 1));
            }

            int2 p = (int2)math.floor(at), chunk = (int2)math.floor((float2)p / Density.DensityLayout.ChunkSize) * Density.DensityLayout.ChunkSize;
            p = chunk + math.clamp(p - chunk, ChimneyMargin, Density.DensityLayout.ChunkSize - 1 - ChimneyMargin);
            bool main = place == 0 && g == tall;
            float most = math.lerp(MainMin, MainMax, U(f.Hash, RollChimney0 + ChimneyRolls * tall + 2));
            float height = main ? most : math.lerp(OtherMin, math.min(OtherMax, OtherShare * most), U(f.Hash, roll + 2));
            float2 lean = FeatureList.Direction(FeatureList.Roll(f.Hash, roll + 3)), bow = FeatureList.Direction(FeatureList.Roll(f.Hash, roll + 4));
            return new Chimney{
                At = p, Height = height, Foot = main ? math.lerp(2f, 2.5f, U(f.Hash, roll + 5)) : math.lerp(1.2f, 1.9f, U(f.Hash, roll + 5)),
                Tip = main ? .6f : .55f, Lean = lean * (height * math.lerp(.08f, .16f, U(f.Hash, roll + 6))), Bow = bow * (main ? math.lerp(.9f, 1.5f, U(f.Hash, roll + 7)) : math.lerp(.4f, 1f, U(f.Hash, roll + 7)))
            };
        }
    }
}
