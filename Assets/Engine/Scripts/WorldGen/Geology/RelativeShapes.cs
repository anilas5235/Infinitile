using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The volcanoes' lowland relatives (§10.18 S4): plugs, maars, lone cinder fields and geothermal fields. Their
    ///     record fields from the hash and the base height, the channels they draw at a column, and their members. Every
    ///     height is in the pre-knee coordinate S. Arithmetic, square roots and divisions only (W2-ID-02), so every chunk and
    ///     every tool computes the same bits.
    /// </summary>
    public static class RelativeShapes{
        /// <summary>The plug's tower radius: its shape radius (the talus foot) / <see cref="PlugTalusRatio" /> (DEC-823: r 10…20 for R 24…48).</summary>
        public const float PlugTalusRatio = 2.4f;

        /// <summary>The plug's height over its base: 30…70 (DEC-823), its top never over <see cref="VolcanoShapes.Cap" />.</summary>
        public const float PlugHeightMin = 30f, PlugHeightMax = 70f;

        /// <summary>
        ///     The plug's wall falls over this many blocks (the lattice stride) from the top's edge to the talus, whose top
        ///     lies at this share of the height over the base; the top domes down by <see cref="PlugDome" /> at its edge.
        /// </summary>
        public const float PlugWall = 4f, PlugTalus = .25f, PlugDome = 2f;

        /// <summary>The plug's weight is 1 up to the wall's foot + this pad, so the 3D noise leaves the tower alone.</summary>
        public const float PlugPad = 4f;

        /// <summary>
        ///     The maar (DEC-824, AD-228): crater radius = <see cref="MaarCraterShare" /> R; the crest band
        ///     <see cref="MaarBand" /> wide and BaseY + 2…5 high; the bowl's floor BaseY − (6 + 0.5 crater); the outer ring falls to
        ///     BaseY − <see cref="MaarOuterDrop" /> at R.
        /// </summary>
        public const float MaarCraterShare = .5f, MaarBand = 6f, MaarPad = 4f, MaarRingMin = 2f, MaarRingMax = 5f, MaarDepthBase = 6f, MaarDepthShare = .5f,
            MaarOuterDrop = 6f, MaarProfile = 1.2f;

        /// <summary>The maar's lake: water at floor(BaseY) − <see cref="MaarLakeMargin" /> over the crater + <see cref="MaarLakeReach" /> (inside the crest band).</summary>
        public const int MaarLakeMargin = 2;

        public const float MaarLakeReach = 3f;

        /// <summary>How deep under the base a relative's skirt reaches at its list radius, so the smooth max takes the ground there.</summary>
        public const float Skirt = 40f;

        /// <summary>
        ///     A lone cinder field's cones (DEC-827, AD-229): 3…6 members at 0.2…1.0 of the field's radius, radius 25…50, height
        ///     radius × 0.5…0.75 clamped to 15…40.
        /// </summary>
        public const int FieldConesMin = 3, FieldConesMax = 6, FieldConeRadiusMin = 25, FieldConeRadiusMax = 50;

        public const float FieldConeHeightMin = 15f, FieldConeHeightMax = 40f, FieldConeSpreadMin = .2f, FieldConeSpreadMax = 1f;

        /// <summary>
        ///     A dormant volcano's geothermal fields (DEC-826, AD-230): 0…2 members at 0.8…1.2 R of the volcano, radius
        ///     30…80 (the shape radius range of the geothermal row is the fault fields').
        /// </summary>
        public const int VolcanoFieldsMax = 2, VolcanoFieldRadiusMin = 30, VolcanoFieldRadiusMax = 80;

        public const float VolcanoFieldRingMin = .8f, VolcanoFieldRingMax = 1.2f;

        /// <summary>
        ///     The flora keeps no plant from this field share inward (DEC-828); the snow rules skip the same share (DEC-830).
        /// </summary>
        public const float FieldBare = .5f;

        /// <summary>The roll indices of the relatives' own fields (the list's rolls end at 39).</summary>
        private const int RollHeight = 48, RollRing = 49, RollCones = 50, RollCone0 = 56, RollFields = 52, RollField0 = 64;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float U(uint hash, int roll){
            return (FeatureList.Roll(hash, roll) & 0xFFFFFF) / 16777216f;
        }

        /// <summary>
        ///     A plug's or maar's heights from its base height (<see cref="Feature.BaseY" />, NaN without one: then it draws
        ///     nothing). Plug: <see cref="Feature.Crater" /> the tower radius, <see cref="Feature.Top" /> the top,
        ///     <see cref="Feature.Foot" /> the talus top. Maar: the crater radius, the crest, the bowl's floor and the lake.
        /// </summary>
        public static void Heights(ref Feature f, FeatureShape shape){
            f.Level = -1;
            f.Fluid = (byte)LocalFluidKind.None;
            if (math.isnan(f.BaseY)){
                f.ShapeRadius = 0;
                return;
            }

            float baseY = f.BaseY;
            switch (shape){
                case FeatureShape.Plug:{
                    f.Crater = f.ShapeRadius / PlugTalusRatio;
                    float h = math.lerp(PlugHeightMin, PlugHeightMax, U(f.Hash, RollHeight));
                    f.Top = math.min(baseY + h, VolcanoShapes.Cap);
                    f.Foot = baseY + PlugTalus * (f.Top - baseY);
                    break;
                }
                case FeatureShape.Maar:{
                    f.Crater = MaarCraterShare * f.ShapeRadius;
                    f.Top = baseY + math.lerp(MaarRingMin, MaarRingMax, U(f.Hash, RollRing));
                    f.Foot = baseY - (MaarDepthBase + MaarDepthShare * f.Crater);
                    f.Depth = f.Top - f.Foot;
                    int level = (int)math.floor(baseY) - MaarLakeMargin;
                    if (level >= 1){
                        f.Fluid = (byte)LocalFluidKind.Water;
                        f.Level = (short)level;
                    }

                    break;
                }
            }
        }

        /// <summary>The radius of a maar's lake: the columns that take its level.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float LakeRadius(in Feature f){
            return f.Crater + MaarLakeReach;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Smooth(float from, float to, float x){
            float t = math.saturate((x - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        /// <summary>The skirt beyond R: from <paramref name="atR" /> down to the base − <see cref="Skirt" /> at the list radius.</summary>
        private static float SkirtHeight(in Feature f, float r, float atR){
            float span = math.max(1f, f.Radius - f.ShapeRadius);
            float v = math.min(1f, (r - f.ShapeRadius) / span);
            return atR + (f.BaseY - Skirt - atR) * v;
        }

        /// <summary>
        ///     A plug's channels at distance <paramref name="r" /> from its centre, inside its list radius: the cone (the top
        ///     domes 2 down to its edge, the wall falls over 4 blocks to the talus, the talus to the base at R), the crater share
        ///     (1 on the top, so the top is the cone itself), weight and distance. Returns r / R.
        /// </summary>
        public static unsafe float Plug(in Feature f, float r, float* channels){
            float rt = f.Crater, wall = rt + PlugWall, radius = f.ShapeRadius;
            float cone, crater;
            if (r <= rt){
                float s = r / rt;
                cone = f.Top - PlugDome * s * s;
                crater = 1f;
            }
            else if (r <= wall){
                float t = (r - rt) / PlugWall;
                cone = f.Top - PlugDome + (f.Foot - (f.Top - PlugDome)) * t;
                crater = 1f - t;
            }
            else if (r <= radius){
                float u = 1f - (r - wall) / (radius - wall);
                cone = f.BaseY + (f.Foot - f.BaseY) * u * u;
                crater = 0f;
            }
            else{
                cone = SkirtHeight(f, r, f.BaseY);
                crater = 0f;
            }

            channels[GraphInputs.Cone] = math.max(channels[GraphInputs.Cone], cone);
            channels[GraphInputs.Crater] = math.max(channels[GraphInputs.Crater], crater);
            float full = wall + PlugPad;
            float w = r <= full ? 1f : 1f - Smooth(full, radius, r);
            channels[GraphInputs.Weight] = math.max(channels[GraphInputs.Weight], w);
            float d = math.min(1f, r / radius);
            channels[GraphInputs.Distance] = math.min(channels[GraphInputs.Distance], d);
            return d;
        }

        /// <summary>
        ///     A maar's channels at distance <paramref name="r" /> from its centre, inside its list radius: the bowl (s²) from its
        ///     floor to the crest, the flat crest band, the outer ring falling concavely to BaseY − 6 at R, then the skirt; the
        ///     crater share 1 to the crest band's end and 0 a band further; weight 1 to the band + 4; the distance r / R.
        ///     The crest never lies under BaseY + 2, so the lake 4 under it is held (AD-136). Returns r / R.
        /// </summary>
        public static unsafe float Maar(in Feature f, float r, float* channels){
            float rc = f.Crater, band = rc + MaarBand, radius = f.ShapeRadius;
            float cone;
            if (r < rc){
                float s = r / rc;
                cone = f.Foot + (f.Top - f.Foot) * s * s;
            }
            else if (r <= band) cone = f.Top;
            else if (r <= radius){
                float u = (r - band) / math.max(1f, radius - band);
                float p = (1f + MaarProfile) * u / (1f + MaarProfile * u);
                cone = f.Top - (f.Top - (f.BaseY - MaarOuterDrop)) * p;
            }
            else cone = SkirtHeight(f, r, f.BaseY - MaarOuterDrop);

            float crater = r <= band ? 1f : r >= band + MaarBand ? 0f : 1f - (r - band) / MaarBand;
            channels[GraphInputs.Cone] = math.max(channels[GraphInputs.Cone], cone);
            channels[GraphInputs.Crater] = math.max(channels[GraphInputs.Crater], crater);
            float full = band + MaarPad;
            float w = r <= full ? 1f : r >= radius ? 0f : 1f - Smooth(full, radius, r);
            channels[GraphInputs.Weight] = math.max(channels[GraphInputs.Weight], w);
            float d = math.min(1f, r / radius);
            channels[GraphInputs.Distance] = math.min(channels[GraphInputs.Distance], d);
            return d;
        }

        /// <summary>The number of cones of a lone cinder field.</summary>
        public static int FieldConeCount(in Feature f){
            return FieldConesMin + (int)(FeatureList.Roll(f.Hash, RollCones) % (uint)(FieldConesMax - FieldConesMin + 1));
        }

        /// <summary>
        ///     Cone <paramref name="i" /> of the lone cinder field <paramref name="parent" /> (list index <paramref name="parentIndex" />):
        ///     a member (AD-133) at 0.2…1.0 of the field's radius, the directions spread evenly from the field's own and
        ///     turned a little by the hash.
        /// </summary>
        public static Feature FieldCone(in Feature parent, int parentIndex, int i, int count){
            uint h = FeatureList.Roll(parent.Hash, RollCone0 + i);
            float2 d = VolcanoShapes.Turn(parent.Dir, i, count, .7f * U(h, 0) - .35f);
            float ring = parent.ShapeRadius * math.lerp(FieldConeSpreadMin, FieldConeSpreadMax, U(h, 1));
            int radius = FieldConeRadiusMin + (int)(FeatureList.Roll(h, 2) % (uint)(FieldConeRadiusMax - FieldConeRadiusMin + 1));
            float height = math.clamp(radius * math.lerp(.5f, .75f, U(h, 3)), FieldConeHeightMin, FieldConeHeightMax);
            return new Feature{
                Type = parent.Type, Centre = parent.Centre + (int2)math.round(d * ring), Radius = radius, Hash = h, ShapeRadius = radius, BaseY = parent.BaseY,
                Member = (byte)(i + 1), Parent = (short)parentIndex, Dir = d, Top = height, Level = -1
            };
        }

        /// <summary>The number of geothermal fields at the foot of volcano <paramref name="f" />: 0…2 on a dormant one, none otherwise.</summary>
        public static int VolcanoFieldCount(in Feature f){
            if (f.Activity != VolcanoShapes.Dormant) return 0;
            return (int)(FeatureList.Roll(f.Hash, RollFields) % (uint)(VolcanoFieldsMax + 1));
        }

        /// <summary>
        ///     Geothermal field <paramref name="i" /> at the foot of volcano <paramref name="parent" /> (list index
        ///     <paramref name="parentIndex" />), a member of type <paramref name="type" /> (the geothermal row): at 0.8…1.2 R
        ///     in a direction a third of a turn from the last, turned by the hash, radius 30…80.
        /// </summary>
        public static Feature VolcanoField(in Feature parent, int parentIndex, int type, int i){
            uint h = FeatureList.Roll(parent.Hash, RollField0 + i);
            float2 d = VolcanoShapes.Turn(parent.Dir, i + 1, 3, .7f * U(h, 0) - .35f);
            float ring = parent.ShapeRadius * math.lerp(VolcanoFieldRingMin, VolcanoFieldRingMax, U(h, 1));
            int radius = VolcanoFieldRadiusMin + (int)(FeatureList.Roll(h, 2) % (uint)(VolcanoFieldRadiusMax - VolcanoFieldRadiusMin + 1));
            return new Feature{
                Type = type, Centre = parent.Centre + (int2)math.round(d * ring), Radius = radius + GeothermalListAdd, Hash = h, ShapeRadius = radius,
                BaseY = parent.BaseY, Member = (byte)(i + 1), Parent = (short)parentIndex, Dir = d, Level = -1
            };
        }

        /// <summary>How far a geothermal field's list radius reaches past its shape radius (the stamps' reach is the chunk).</summary>
        public const int GeothermalListAdd = 16;

        /// <summary>A geothermal field's share at distance <paramref name="r" /> from its centre: 1 − r / R inside R, 0 outside.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FieldShare(in Feature f, float r){
            return r >= f.ShapeRadius ? 0f : 1f - r / f.ShapeRadius;
        }

        /// <summary>The share of plants a geothermal field keeps at distance <paramref name="r" />: none from <see cref="FieldBare" /> inward, all at its edge.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FloraKeep(in Feature f, float r){
            return math.saturate(1f - FieldShare(f, r) / FieldBare);
        }
    }
}
