using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Classify{
    /// <summary>The kernel of the smoothed classification height (DEC-121).</summary>
    public static class ClassHeight{
        /// <summary>Lattice spacing of the raw and smoothed nodes in blocks.</summary>
        public const int NodeStride = 32;

        /// <summary>Largest kernel radius in nodes; <see cref="WorldGenConfig.ClassHeightWeights" /> holds 2r + 1 weights.</summary>
        public const int MaxRadius = 7;

        /// <summary>
        ///     Normalised 1D Gaussian weights for standard deviation <paramref name="sigma" /> (blocks), cut at 1.5 σ
        ///     (rounded up to whole nodes); empty when <paramref name="sigma" /> is 0 (smoothing off).
        /// </summary>
        public static FixedList64Bytes<float> Weights(float sigma){
            FixedList64Bytes<float> weights = new();
            if (!(sigma > 0f)) return weights;
            int r = math.min(MaxRadius, (int)math.ceil(1.5f * sigma / NodeStride));
            float sum = 0f;
            for (int k = -r; k <= r; k++){
                float x = k * NodeStride / sigma;
                float w = math.exp(-0.5f * x * x);
                weights.Add(w);
                sum += w;
            }

            for (int k = 0; k < weights.Length; k++) weights[k] /= sum;
            return weights;
        }
    }
}
