using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The petrified logs as the jobs read them (<see cref="PetrifiedLogSettings" />, §10.10); the host voxels are
    ///     <see cref="StrataConfig.LogHosts" />.
    /// </summary>
    public struct LogDef{
        /// <summary>The log voxel upright and lying along x and z (the upright id when the voxel has no axis variants).</summary>
        public ushort VoxelY, VoxelX, VoxelZ;

        public BiomeMask Biomes;

        /// <summary>Buried logs per chunk (the fraction rolled), and the share of chunks with one log on the ground.</summary>
        public float Buried, Surface;

        public int LengthMin, LengthMax, DepthMin, DepthMax, SurfaceLengthMin, SurfaceLengthMax;

        public readonly bool Any => VoxelY != 0 && !Biomes.IsEmpty && (Buried > 0f || Surface > 0f);
    }

    /// <summary>
    ///     P6d (§10.10): petrified tree trunks lying along x or z, one voxel thick. Buried ones lie level at a rolled depth
    ///     under the top of their middle column and replace only host rock, so a cliff or slope cuts them open; a log on
    ///     the ground lies on a run of equal dry tops. A log lies inside its chunk, so the chunk decides it alone.
    /// </summary>
    public static unsafe class PetrifiedLogs{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        /// <summary>Spots a chunk with a log on the ground tries; the first on level ground gets it.</summary>
        public const int SurfaceAttempts = 6;

        public static void Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b){
            LogDef d = cfg.Strata.Logs;
            NativeArray<ushort> hosts = cfg.Strata.LogHosts;
            if (!d.Any || !hosts.IsCreated) return;
            uint seed = cfg.Seed;
            float extra = d.Buried - math.floor(d.Buried);
            int buried = (int)d.Buried + (Hash.Hash01(origin.x, origin.y, seed, HashSalts.PetrifiedLog) < extra ? 1 : 0);
            for (int k = 0; k < buried; k++){
                uint salt = HashSalts.PetrifiedLog + 16u + (uint)k * 8u;
                Roll(origin, k, seed, salt, d.LengthMin, d.LengthMax, out bool alongX, out int len, out int x0, out int z0);
                int mx = alongX ? x0 + len / 2 : x0, mz = alongX ? z0 : z0 + len / 2;
                int top = Top(voxels, cfg, ref b, mx, mz, d.Biomes, origin);
                if (top < 0) continue;
                int y = top - (d.DepthMin + (int)(Hash.Hash01(origin.x, k, origin.y, seed, salt + 4u) * (d.DepthMax - d.DepthMin + 1)));
                if (y < 1) continue;
                ushort log = alongX ? d.VoxelX : d.VoxelZ;
                for (int i = 0; i < len; i++){
                    int at = ((alongX ? x0 + i : x0) * N + (alongX ? z0 : z0 + i)) * H + y;
                    if (hosts.Contains(voxels[at])) voxels[at] = log;
                }
            }

            if (Hash.Hash01(origin.x, origin.y, seed, HashSalts.PetrifiedLog + 1u) >= d.Surface) return;
            for (int k = 0; k < SurfaceAttempts; k++){
                uint salt = HashSalts.PetrifiedLog + 512u + (uint)k * 8u;
                Roll(origin, k, seed, salt, d.SurfaceLengthMin, d.SurfaceLengthMax, out bool alongX, out int len, out int x0, out int z0);
                int level = -1;
                for (int i = 0; i < len; i++){
                    int t = Top(voxels, cfg, ref b, alongX ? x0 + i : x0, alongX ? z0 : z0 + i, d.Biomes, origin);
                    if (t < 0 || (level >= 0 && t != level) || t + 1 >= H){
                        level = -2;
                        break;
                    }

                    level = t;
                }

                if (level < 0) continue;
                ushort log = alongX ? d.VoxelX : d.VoxelZ;
                for (int i = 0; i < len; i++){
                    int at = ((alongX ? x0 + i : x0) * N + (alongX ? z0 : z0 + i)) * H + level + 1;
                    voxels[at] = log;
                    b.Solid[at] = 1;
                }

                return;
            }
        }

        /// <summary>A log's direction, length and first voxel, rolled so the whole log lies in the chunk.</summary>
        private static void Roll(int2 origin, int k, uint seed, uint salt, int lengthMin, int lengthMax, out bool alongX, out int len, out int x0, out int z0){
            alongX = Hash.Hash01(origin.x, k, origin.y, seed, salt) < .5f;
            len = math.clamp(lengthMin + (int)(Hash.Hash01(origin.x, k, origin.y, seed, salt + 1u) * (lengthMax - lengthMin + 1)), 1, N);
            int along = (int)(Hash.Hash01(origin.x, k, origin.y, seed, salt + 2u) * (N - len + 1));
            int across = (int)(Hash.Hash01(origin.x, k, origin.y, seed, salt + 3u) * N);
            along = math.clamp(along, 0, N - len);
            across = math.clamp(across, 0, N - 1);
            x0 = alongX ? along : across;
            z0 = alongX ? across : along;
        }

        /// <summary>
        ///     The column's dry open top in the log biomes: its highest non-air voxel when that is solid terrain (not water,
        ///     lava or carved) outside every feature shape; −1 otherwise.
        /// </summary>
        private static int Top(NativeArray<ushort> voxels, in WorldGenConfig cfg, ref DensityChunkBuffers b, int x, int z, in BiomeMask biomes, int2 origin){
            int c = x * N + z;
            byte s = b.Surface[c];
            if (s == 255 || !biomes.Contains(s)) return -1;
            // No log inside a feature shape (a volcano's R, §10.18).
            if (b.FeatureNodes != 0 && FeatureField.InsideShape(b.Features, b.FeatureCount, b.FeatureTypes, origin.x + x, origin.y + z)) return -1;
            int column = c * H;
            int y = math.min(H - 2, math.max(b.Heightmap[c] + 2, LocalFluid.ColumnLevel(b, c, cfg.WaterLevel) + 1));
            while (y > 0 && voxels[column + y] == 0) y--;
            return y > 0 && b.Solid[column + y] == 1 ? y : -1;
        }
    }
}
