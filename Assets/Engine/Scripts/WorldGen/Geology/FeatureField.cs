using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>What a node row draws into the feature channels and the local fluid (§10.18).</summary>
    public enum FeatureShape : byte{
        /// <summary>No shape: a list-only row (strata bodies, locate); its features leave every channel neutral.</summary>
        None = 0,

        /// <summary>
        ///     A flat disc of the shape radius R: weight 1 − r / R and distance r / R inside it. With a fluid it holds a
        ///     flat lake at the row's fluid level over the disc. For tests and mods; the shipped rows draw none.
        /// </summary>
        Disc = 1
    }

    /// <summary>
    ///     The feature field (AD-148): the values of the feature input channels (<see cref="GraphInputs" />) at a
    ///     column, from the chunk's (or a tool's) feature list. One function for every caller (the chunk's lattice and
    ///     column programs, the flora ring, the tools), so the interpreter and the generated code read the same rows.
    ///     Arithmetic, square roots and divisions only (W2-ID-02): the same bits on every machine.
    /// </summary>
    public static unsafe class FeatureField{
        private const int Lanes = GraphLimits.MaxLanes;

        /// <summary>Whether any of the <paramref name="count" /> features draws a shape (a node row).</summary>
        public static bool AnyShape(Feature* list, int count, FeatureTypeDef* types){
            for (int i = 0; i < count; i++)
                if (types[list[i].Type].Shape != (byte)FeatureShape.None)
                    return true;
            return false;
        }

        /// <summary>The channels at column (x, z) into <paramref name="channels" /> (<see cref="GraphInputs.Count" /> floats).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Fill(Feature* list, int count, FeatureTypeDef* types, float x, float z, float* channels){
            for (int k = 0; k < GraphInputs.Count; k++) channels[k] = GraphInputs.Neutral(k);
            for (int i = 0; i < count; i++){
                Feature f = list[i];
                FeatureShape shape = (FeatureShape)types[f.Type].Shape;
                if (shape == FeatureShape.None || f.ShapeRadius <= 0) continue;
                float dx = x - f.Centre.x, dz = z - f.Centre.y;
                float d2 = dx * dx + dz * dz;
                float radius = f.ShapeRadius;
                if (d2 >= radius * radius) continue;
                float t = math.sqrt(d2) / radius;
                switch (shape){
                    case FeatureShape.Disc:
                        // The strongest feature wins.
                        channels[GraphInputs.Weight] = math.max(channels[GraphInputs.Weight], 1f - t);
                        channels[GraphInputs.Distance] = math.min(channels[GraphInputs.Distance], t);
                        break;
                }
            }
        }

        /// <summary>
        ///     The channels of the first <paramref name="padded" /> lanes of a register file into its input rows, at the
        ///     columns in rows 0 (x) and 2 (z). Without a shape in the list the rows keep their neutral values.
        /// </summary>
        public static void FillRows(Feature* list, int count, FeatureTypeDef* types, float* registers, int padded){
            float* channels = stackalloc float[GraphInputs.Count];
            for (int i = 0; i < padded; i++){
                Fill(list, count, types, registers[i], registers[2 * Lanes + i], channels);
                for (int k = 0; k < GraphInputs.Count; k++) registers[(GraphLimits.InputRow0 + k) * Lanes + i] = channels[k];
            }
        }
    }
}
