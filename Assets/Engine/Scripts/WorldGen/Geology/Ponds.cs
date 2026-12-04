using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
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
    ///     the chunk's only pond. A spot fits where its whole outline and a rim of one and a half voxels are dry tops of one
    ///     biome at most <see cref="MaxStep" /> voxels apart. The pond's surface is the lowest of those tops, so the rim
    ///     holds it and higher ground inside is cut down to a low bank; it is one voxel deep at its edge and two inside when
    ///     it is large enough, a dry pan one voxel deep throughout.
    /// </summary>
    public static unsafe class Ponds{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        /// <summary>The largest height step between the tops under a pond and its rim.</summary>
        public const int MaxStep = 2;

        /// <summary>The smallest half axis of a pond that gets the two-voxel middle.</summary>
        public const float DeepFrom = 3.5f;

        /// <summary>Normalised squared radius inside which a large pond is two voxels deep.</summary>
        public const float DeepCore = .35f;

        public static void Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b){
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
                int centre = Top(voxels, cfg, ref b, top, cx, cz, p.Biomes);
                if (centre < 3) continue;
                byte biome = b.Surface[cx * N + cz];
                bool dry = p.Dry.Contains(biome);
                ushort floor = biome < floors.Length ? floors[biome] : (ushort)0;
                if (floor == 0) continue;
                int h = centre, hMax = centre;
                for (int x = cx - reach; x <= cx + reach && hMax - h <= MaxStep && h >= 0; x++)
                for (int z = cz - reach; z <= cz + reach; z++){
                    if (Inside(x - cx, z - cz, a + 1.5f, r2 + 1.5f, sin, cos) > 1f) continue;
                    int t = Top(voxels, cfg, ref b, top, x, z, p.Biomes);
                    if (b.Surface[x * N + z] != biome) t = -1;
                    h = math.min(h, t);
                    hMax = math.max(hMax, t);
                    if (h < 0 || hMax - h > MaxStep) break;
                }

                if (h < 3 || hMax - h > MaxStep) continue;
                bool deep = !dry && math.min(a, r2) >= DeepFrom;
                ushort fill = dry ? (ushort)0 : cfg.WaterVoxel;
                for (int x = cx - reach; x <= cx + reach; x++)
                for (int z = cz - reach; z <= cz + reach; z++){
                    float d = Inside(x - cx, z - cz, a, r2, sin, cos);
                    float jitter = (Hash.Hash01(origin.x + x, origin.y + z, seed, salt + 5u) - .5f) * .3f;
                    if (d > 1f + jitter) continue;
                    int c = x * N + z, column = c * H, depth = deep && d < DeepCore ? 2 : 1, columnTop = top[c];
                    for (int y = h - depth + 1; y <= columnTop; y++){
                        voxels[column + y] = y <= h ? fill : (ushort)0;
                        b.Solid[column + y] = 0;
                    }

                    voxels[column + h - depth] = floor;
                }

                return;
            }
        }

        /// <summary>The squared, normalised distance of (dx, dz) in the ellipse with half axes a and b turned by the angle.</summary>
        private static float Inside(float dx, float dz, float a, float b, float sin, float cos){
            float u = (dx * cos + dz * sin) / a, v = (dz * cos - dx * sin) / b;
            return u * u + v * v;
        }

        /// <summary>
        ///     The column's dry open top: its highest non-air voxel when that is solid terrain (not water, lava or carved)
        ///     with two solid voxels under it, in the pond biomes; −1 otherwise, also on a column a pond already took.
        /// </summary>
        private static int Top(NativeArray<ushort> voxels, in WorldGenConfig cfg, ref DensityChunkBuffers b, int* top, int x, int z, in BiomeMask biomes){
            int c = x * N + z;
            if (top[c] != -2) return top[c];
            int found = -1;
            byte s = b.Surface[c];
            if (s != 255 && biomes.Contains(s)){
                int column = c * H;
                int y = math.min(H - 2, math.max(b.Heightmap[c] + 2, cfg.WaterLevel + 1));
                while (y > 0 && voxels[column + y] == 0) y--;
                if (y > 2 && b.Solid[column + y] == 1 && b.Solid[column + y - 1] == 1 && b.Solid[column + y - 2] == 1) found = y;
            }

            top[c] = found;
            return found;
        }
    }
}
