using System;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The four geological provinces (§10.10, DEC-344): the signs of <c>province_a</c> and <c>province_b</c> (AD-81).
    ///     The values are the world format: a saved or reported province keeps its number.
    /// </summary>
    public enum Province : byte{
        /// <summary>a ≥ 0, b ≥ 0: old crystalline basement (granite, plutons).</summary>
        Shield = 0,

        /// <summary>a ≥ 0, b &lt; 0: sedimentary basin of an old sea (limestone, salt, chalk).</summary>
        OldSea = 1,

        /// <summary>a &lt; 0, b ≥ 0: folded and tilted layers (the unconformity, G5).</summary>
        Folded = 2,

        /// <summary>a &lt; 0, b &lt; 0: volcanic ground (basalt, tuff; volcanoes in V6v).</summary>
        Volcanic = 3
    }

    /// <summary>The lattice slots of the geology outputs (§10.11) in a compiled graph; all −1 when the graph lacks any of them.</summary>
    public struct GeologySlots{
        public int ProvinceA, ProvinceB, FaultField, FaultRegion, RockAge, DatumSource;

        /// <summary>The optional <c>fault_throw</c> output (G5); −1 without it (no layer jump).</summary>
        public int FaultThrow;

        public readonly bool IsCreated => ProvinceA >= 0;

        public static GeologySlots None => new(){ ProvinceA = -1, ProvinceB = -1, FaultField = -1, FaultRegion = -1, RockAge = -1, DatumSource = -1, FaultThrow = -1 };

        /// <summary>The slots of <paramref name="graph" />'s geology outputs; <see cref="None" /> unless it has all of them as lattice outputs.</summary>
        public static GeologySlots Of(CompiledNoiseGraph graph){
            int[] s = new int[GraphOutputs.Geology.Length];
            for (int k = 0; k < s.Length; k++){
                GraphOutputInfo o = graph.Output(GraphOutputs.Geology[k]);
                if (o is not{ BoundOnly: false, Is3D: false, LatticeValue: >= 0 }) return None;
                s[k] = o.LatticeValue;
            }

            GraphOutputInfo t = graph.Output(GraphOutputs.FaultThrow);
            int throwSlot = t is{ BoundOnly: false, Is3D: false, LatticeValue: >= 0 } ? t.LatticeValue : -1;
            return new GeologySlots{
                ProvinceA = s[0], ProvinceB = s[1], FaultField = s[2], FaultRegion = s[3], RockAge = s[4], DatumSource = s[5], FaultThrow = throwSlot
            };
        }
    }

    /// <summary>Province names as <c>locate</c> and the report write them (managed only; Burst code uses <see cref="GeologyLayer" />).</summary>
    public static class GeologyNames{
        /// <summary>By <see cref="Province" /> value.</summary>
        public static readonly string[] Provinces ={ "shield", "old_sea", "folded", "volcanic" };

        /// <summary>The province of the name <paramref name="name" /> (case-insensitive); false for an unknown name.</summary>
        public static bool TryParseProvince(string name, out Province province){
            int i = Array.FindIndex(Provinces, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            province = (Province)math.max(0, i);
            return i >= 0;
        }
    }

    /// <summary>
    ///     The geology layer's column facts from the graph's values (§10.10, §10.11): one set of functions for the chunk's
    ///     P1g (<see cref="GeologyPass" />), the world report, the preview and <c>locate</c>, so all four agree (AD-67).
    /// </summary>
    public static class GeologyLayer{
        public const int ProvinceCount = 4;

        /// <summary>
        ///     Half width of the province border in noise units: the border weights ramp over |a| or |b| &lt; this. The
        ///     province noises change by about 0.002 per block, so the ramp is about 20 blocks wide (rules fade across it).
        /// </summary>
        public const float ProvinceBorder = 0.02f;

        /// <summary>A column is in the fault region (DEC-318) where <c>fault_region</c> is at least this.</summary>
        public const float FaultRegionInside = 0.5f;

        /// <summary>Largest fault distance kept, in blocks; farther columns read this.</summary>
        public const float MaxFaultDistance = 64f;

        /// <summary>Blocks past a fault preference's reach (the quartz vein's FaultReach, G5) over which it fades out.</summary>
        public const float FaultPreferenceFade = 16f;

        /// <summary>
        ///     The fault preference at a column (G5): 1 within <paramref name="reach" /> blocks of the trace, 0 from
        ///     <paramref name="reach" /> + <see cref="FaultPreferenceFade" />; 0 for a reach of 0 and outside the fault region
        ///     (whose distance reads <see cref="MaxFaultDistance" />).
        /// </summary>
        public static float FaultPreference(float distance, float reach){
            return reach > 0f && distance < MaxFaultDistance ? 1f - math.smoothstep(reach, reach + FaultPreferenceFade, distance) : 0f;
        }

        /// <summary>The province of a column from its two province values (AD-81).</summary>
        public static Province ProvinceOf(float a, float b){
            return (Province)((a >= 0f ? 0 : 2) + (b >= 0f ? 0 : 1));
        }

        /// <summary>
        ///     The border weights of the four provinces (by <see cref="Province" /> value), summing to 1: the province of
        ///     the column holds at least half, its neighbours take over across <see cref="ProvinceBorder" />.
        /// </summary>
        public static float4 ProvinceWeights(float a, float b){
            float wa = math.smoothstep(-ProvinceBorder, ProvinceBorder, a), wb = math.smoothstep(-ProvinceBorder, ProvinceBorder, b);
            return new float4(wa * wb, wa * (1f - wb), (1f - wa) * wb, (1f - wa) * (1f - wb));
        }

        public static bool InFaultRegion(float region){
            return region >= FaultRegionInside;
        }

        /// <summary>The side of the fault trace (the zero line of <c>fault_field</c>): 1 up side, −1 down side (AD-83).</summary>
        public static sbyte FaultSide(float field){
            return field >= 0f ? (sbyte)1 : (sbyte)-1;
        }

        /// <summary>
        ///     The datum's jump at a column (G5, AD-83): the bilinear <c>fault_throw</c> on the up side, 0 on the down side,
        ///     so the layers break sharply where the scarp (the same field's smoothstep) rises.
        /// </summary>
        public static float DatumThrow(float field, float faultThrow){
            return field >= 0f ? math.max(0f, faultThrow) : 0f;
        }

        /// <summary>
        ///     Distance to the fault trace in blocks from the field and its gradient per block (first order, |f| / |∇f|),
        ///     at most <see cref="MaxFaultDistance" />.
        /// </summary>
        public static float FaultDistance(float field, float2 gradient){
            float g = math.length(gradient);
            return g > 1e-9f ? math.min(MaxFaultDistance, math.abs(field) / g) : MaxFaultDistance;
        }

        /// <summary>
        ///     The fault field's gradient per block inside a lattice cell with corners f00, f10, f01, f11 (x then z) at
        ///     the cell position (tx, tz) in 0…1, as the bilinear interpolation has it.
        /// </summary>
        public static float2 CellGradient(float f00, float f10, float f01, float f11, float tx, float tz){
            const float inverse = 1f / GraphLimits.LatticeStride;
            float dx = ((f10 - f00) * (1f - tz) + (f11 - f01) * tz) * inverse;
            float dz = ((f01 - f00) * (1f - tx) + (f11 - f10) * tx) * inverse;
            return new float2(dx, dz);
        }
    }
}
