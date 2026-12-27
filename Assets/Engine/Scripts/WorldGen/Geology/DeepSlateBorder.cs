using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Noise;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The border between the ordinary rock and the deep slate (§10.6, DEC-1169): one height per column, a slow wave
    ///     with a smaller one on it, so the two rocks meet in a calm line without loose blocks. Everything up to
    ///     DeepSlateFull is deep, nothing from DeepSlateTop up is; a wave that reaches further runs flat along those limits.
    /// </summary>
    internal static unsafe class DeepSlateBorder{
        /// <summary>The middle of the border and the reach of its two waves, as shares of the height between DeepSlateFull and DeepSlateTop.</summary>
        private const float Middle = .55f, LargeReach = .45f, SmallReach = .1625f;

        /// <summary>The length of the two waves in blocks.</summary>
        private const float LargeWave = 34f, SmallWave = 14f;

        private const int Size = DensityLayout.ChunkSize, Stride = GraphPoints.Stride, Side = Size / Stride + 1, Points = Side * Side;

        /// <summary>
        ///     The highest y that is deep slate in each of the chunk's columns, [x · 32 + z]. The waves are taken on the
        ///     world lattice of stride 4 and are straight between its points, so neighbouring chunks agree.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Heights(int* heights, int2 origin, int full, int top, uint seed){
            // SimplexLanes reads and writes whole groups of four.
            const int padded = (Points + 3) & ~3;
            float* px = stackalloc float[padded], pz = stackalloc float[padded], large = stackalloc float[padded], small = stackalloc float[padded];
            Wave(large, px, pz, origin, LargeWave, seed, HashSalts.DeepSlate + 1u);
            Wave(small, px, pz, origin, SmallWave, seed, HashSalts.DeepSlate + 2u);
            float span = top - full, middle = full + span * Middle, largeReach = span * LargeReach, smallReach = span * SmallReach;
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                float border = middle + largeReach * At(large, x, z) + smallReach * At(small, x, z);
                // Deep are the voxels whose middle, y + ½, lies below the border.
                heights[x * Size + z] = math.min(top - 1, math.max(full, (int)math.ceil(border - .5f) - 1));
            }
        }

        private static void Wave(float* to, float* px, float* pz, int2 origin, float length, uint seed, uint salt){
            for (int i = 0; i < SimplexLanes.Padded(Points); i++){
                int2 p = origin + new int2(i / Side, i % Side) * Stride;
                px[i] = p.x / length;
                pz[i] = p.y / length;
            }

            SimplexLanes.Noise2(px, pz, to, Points, seed, salt);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float At(float* wave, int x, int z){
            float fx = (x & 3) * .25f, fz = (z & 3) * .25f;
            float* p = wave + (x >> 2) * Side + (z >> 2);
            return math.lerp(math.lerp(p[0], p[Side], fx), math.lerp(p[1], p[Side + 1], fx), fz);
        }
    }
}
