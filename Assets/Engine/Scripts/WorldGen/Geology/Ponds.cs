using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The ponds as the jobs read them (<see cref="PondSettings" />, §10.10); the floor voxel per biome id is
    ///     <see cref="StrataConfig.PondFloors" />.
    /// </summary>
    public struct PondDef{
        /// <summary>Biomes with ponds, and those whose ponds are dry pans.</summary>
        public BiomeMask Biomes, Dry;

        public float Chance;
        public int Attempts, RadiusMin, RadiusMax;

        public readonly bool Any => Chance > 0f && Attempts > 0 && !Biomes.IsEmpty;
    }

    /// <summary>
    ///     P6c (§10.10): small shallow ponds cut into flat open ground, each biome with its own floor; in the dry biomes a
    ///     dry pan (salt, clay) instead. A pond
    ///     lies inside one chunk, so the chunk decides it alone: a few rolled spots per chunk, the first that fits becomes
    ///     the chunk's only pond. A spot fits where its whole outline and a rim of two voxels are dry tops of one biome at
    ///     most <see cref="MaxStep" /> voxels apart. The pond's surface is the lowest of those tops, so the rim holds it;
    ///     the first rim voxel is cut down to that level and the second to one above it, so the shore steps down one voxel at a
    ///     time. The outline is an ellipse whose radius waves gently with the angle. The pond is one voxel deep at its edge
    ///     and two inside when it is large enough, a dry pan one voxel deep throughout.
    /// </summary>
    public static unsafe class Ponds{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        /// <summary>The largest height step between the tops under a pond and its rim.</summary>
        public const int MaxStep = 2;

        /// <summary>The smallest half axis of a pond that gets the two-voxel middle.</summary>
        public const float DeepFrom = 3.5f;

        /// <summary>Normalised squared radius inside which a large pond is two voxels deep.</summary>
        public const float DeepCore = .35f;

        /// <summary>How far the outline's radius dips inwards at most, as a share of the ellipse radius.</summary>
        public const float Wave = .15f;

        /// <summary>The rim voxels around a pond that are checked and cut into a shore.</summary>
        public const int Shore = 2;

        public static void Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b){
            b.AnyPond = 0;
            PondDef p = cfg.Strata.Ponds;
            NativeArray<ushort> floors = cfg.Strata.PondFloors;
            if (!p.Any || !floors.IsCreated) return;
            uint seed = cfg.Seed;
            if (Hash.Hash01(origin.x, origin.y, seed, HashSalts.Pond) >= p.Chance) return;
            int reach = p.RadiusMax + 2;
            if (2 * reach >= N) return;
            int* top = stackalloc int[N * N];
            for (int c = 0; c < N * N; c++) top[c] = -2;
            for (int k = 0; k < p.Attempts; k++){
                uint salt = HashSalts.Pond + 1u + (uint)k * 7u;
                int cx = reach + (int)(Hash.Hash01(origin.x, k, origin.y, seed, salt) * (N - 2 * reach));
                int cz = reach + (int)(Hash.Hash01(origin.x, k, origin.y, seed, salt + 1u) * (N - 2 * reach));
                float a = math.lerp(p.RadiusMin, p.RadiusMax, Hash.Hash01(origin.x, k, origin.y, seed, salt + 2u));
                float r2 = math.lerp(p.RadiusMin, p.RadiusMax, Hash.Hash01(origin.x, k, origin.y, seed, salt + 3u));
                math.sincos(Hash.Hash01(origin.x, k, origin.y, seed, salt + 4u) * math.PI, out float sin, out float cos);
                float2 phase = new float2(Hash.Hash01(origin.x, k, origin.y, seed, salt + 5u), Hash.Hash01(origin.x, k, origin.y, seed, salt + 6u)) * 2f * math.PI;
                int centre = Top(voxels, cfg, ref b, top, cx, cz, p.Biomes, origin);
                if (centre < 3) continue;
                byte biome = b.Surface[cx * N + cz];
                bool dry = p.Dry.Contains(biome);
                ushort floor = biome < floors.Length ? floors[biome] : (ushort)0;
                if (floor == 0) continue;
                int h = centre, hMax = centre;
                for (int x = cx - reach; x <= cx + reach && hMax - h <= MaxStep && h >= 0; x++)
                for (int z = cz - reach; z <= cz + reach; z++){
                    if (Inside(x - cx, z - cz, a + Shore, r2 + Shore, sin, cos, phase) > 1f) continue;
                    int t = Top(voxels, cfg, ref b, top, x, z, p.Biomes, origin);
                    if (b.Surface[x * N + z] != biome) t = -1;
                    h = math.min(h, t);
                    hMax = math.max(hMax, t);
                    if (h < 0 || hMax - h > MaxStep) break;
                }

                if (h < 3 || hMax - h > MaxStep) continue;
                bool deep = !dry && math.min(a, r2) >= DeepFrom;
                ushort fill = dry ? (ushort)0 : cfg.WaterVoxel;
                UnsafeUtility.MemClear(b.PondDepth, N * N);
                b.AnyPond = 1;
                for (int x = cx - reach; x <= cx + reach; x++)
                for (int z = cz - reach; z <= cz + reach; z++){
                    float d = Inside(x - cx, z - cz, a, r2, sin, cos, phase);
                    int c = x * N + z, column = c * H, columnTop = top[c];
                    if (d > 1f){
                        // The shore: ring s is cut down to s − 1 above the pond's surface, keeping the column's top voxel.
                        for (int s = 1; s <= Shore; s++){
                            if (Inside(x - cx, z - cz, a + s, r2 + s, sin, cos, phase) > 1f) continue;
                            int bank = h + s - 1;
                            if (columnTop > bank){
                                voxels[column + bank] = voxels[column + columnTop];
                                for (int y = bank + 1; y <= columnTop; y++){
                                    voxels[column + y] = 0;
                                    b.Solid[column + y] = 0;
                                }
                            }

                            break;
                        }

                        continue;
                    }

                    int depth = deep && d < DeepCore ? 2 : 1;
                    for (int y = h - depth + 1; y <= columnTop; y++){
                        voxels[column + y] = y <= h ? fill : (ushort)0;
                        b.Solid[column + y] = 0;
                    }

                    voxels[column + h - depth] = floor;
                    b.PondDepth[c] = (byte)depth;
                }

                return;
            }
        }

        /// <summary>
        ///     The squared, normalised distance of (dx, dz) in the ellipse with half axes a and b turned by the angle, its
        ///     radius waved inwards by up to <see cref="Wave" /> with the angle (two and three waves round, at the phases).
        /// </summary>
        private static float Inside(float dx, float dz, float a, float b, float sin, float cos, float2 phase){
            float u = (dx * cos + dz * sin) / a, v = (dz * cos - dx * sin) / b;
            float angle = math.atan2(v, u);
            float wave = .5f + .3f * math.sin(2f * angle + phase.x) + .2f * math.sin(3f * angle + phase.y);
            float radius = 1f - Wave * wave;
            return (u * u + v * v) / (radius * radius);
        }

        /// <summary>
        ///     The column's dry open top: its highest non-air voxel when that is solid terrain (not water, lava or carved)
        ///     with two solid voxels under it, in the pond biomes and outside every feature shape (a volcano's R, §10.18); −1
        ///     otherwise, also on a column a pond already took.
        /// </summary>
        private static int Top(NativeArray<ushort> voxels, in WorldGenConfig cfg, ref DensityChunkBuffers b, int* top, int x, int z, in BiomeMask biomes, int2 origin){
            int c = x * N + z;
            if (top[c] != -2) return top[c];
            int found = -1;
            byte s = b.Surface[c];
            if (s != 255 && biomes.Contains(s) &&
                (b.FeatureNodes == 0 || !FeatureField.InsideShape(b.Features, b.FeatureCount, b.FeatureTypes, origin.x + x, origin.y + z))){
                int column = c * H;
                int y = math.min(H - 2, math.max(b.Heightmap[c] + 2, LocalFluid.ColumnLevel(b, c, cfg.WaterLevel) + 1));
                while (y > 0 && voxels[column + y] == 0) y--;
                if (y > 2 && b.Solid[column + y] == 1 && b.Solid[column + y - 1] == 1 && b.Solid[column + y - 2] == 1) found = y;
            }

            top[c] = found;
            return found;
        }
    }
}
