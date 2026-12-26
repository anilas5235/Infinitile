using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The rooted trees (§10.19, DEC-582): a tree over a mossy cave sends its roots down to it. Under its trunk the ground
    ///     turns to rooted soil down to the cave's ceiling, a few columns beside it show rooted soil at the trunk's foot and in
    ///     the ceiling, and roots of one to three pieces hang under them. Every column is decided from its own voxels, the trunk's place and hashes, never
    ///     from another column, so a tree across a chunk's edge gets the same roots from both chunks.
    /// </summary>
    internal static unsafe class TreeRoots{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>How deep under the ground the cave's ceiling lies at most, and how much ground it has over it at least.</summary>
        public const int MaxDepth = 48, MinDepth = 4;

        /// <summary>How far the roots reach from a trunk column along x and z.</summary>
        public const int Reach = 2;

        private const float FootChance = .4f, SideChance = .75f, SideRoots = .6f, FarRoots = .3f;

        /// <summary>Whether a mossy cave can lie in or beside the chunk: without one no tree looks down.</summary>
        internal static bool Any(in WorldGenConfig cfg, ref DensityChunkBuffers b){
            CaveDecorConfig decor = cfg.Caves.Decor;
            if (!decor.Enabled || !cfg.Caves.Dressing || !cfg.Caves.Enabled || decor.RootSoil == 0 && decor.Roots == 0) return false;
            for (int i = 0; i < CaveBiomes.PaddedCells; i++)
                if (b.CaveBiomes[i] == (byte)CaveBiome.Mossy)
                    return true;
            return false;
        }

        /// <summary>The roots of a trunk column at chunk-relative (<paramref name="tx" />, <paramref name="tz" />) whose lowest voxel stands on <paramref name="ground" />.</summary>
        internal static void Grow(ushort* vox, in WorldGenConfig cfg, int2 origin, int tx, int tz, int ground, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (!Near(tx, tz, ground, ref b)) return;
            for (int dx = -Reach; dx <= Reach; dx++)
            for (int dz = -Reach; dz <= Reach; dz++){
                int x = tx + dx, z = tz + dz, away = math.abs(dx) + math.abs(dz);
                if ((uint)x >= N || (uint)z >= N || away > 3) continue;
                int wx = origin.x + x, wz = origin.y + z;
                // One roll per column and use, so two trees side by side agree on the columns between them.
                float roll = Hash.Hash01(wx, wz, cfg.Seed, HashSalts.TreeRoots), hang = Hash.Hash01(wx, wz, cfg.Seed, HashSalts.TreeRoots + 1);
                if (away == 1 && roll >= SideChance || away > 1 && hang >= FarRoots) continue;
                ushort* column = vox + (x * N + z) * H;
                int from = away == 0 ? ground : b.Heightmap[x * N + z];
                if (!Ceiling(column, cfg, origin, x, z, from, ref b, out int ceiling)) continue;
                CaveDecorConfig decor = cfg.Caves.Decor;
                if (decor.RootSoil != 0){
                    if (away == 0)
                        for (int y = ceiling; y <= from; y++) Root(column + y, cfg);
                    else if (away == 1){
                        for (int y = ceiling; y < ceiling + 1 + (int)(hang * 2.99f); y++) Root(column + y, cfg);
                        if (roll < FootChance * SideChance && cfg.PlantGroundOf(column[from]) == (byte)VoxelPlantGround.Soil) column[from] = decor.RootSoil;
                    }
                }

                if (away == 0) counters.Flora.RootedTrunks++;
                if (decor.Roots == 0 || away == 1 && hang >= SideRoots) continue;
                int length = away == 0 ? 1 + (int)(hang * 2.99f) : away == 1 ? 1 + (int)(roll * 2.6f) : 1;
                int hung = 0;
                for (; hung < length; hung++){
                    // The last one keeps a block of air under it.
                    int y = ceiling - 1 - hung;
                    if (y - 1 <= CavePass.FloorY || column[y] != 0 || column[y - 1] != 0) break;
                }

                for (int k = 0; k < hung; k++)
                    column[ceiling - 1 - k] = k == hung - 1 ? decor.RootsTip : k == 0 ? decor.RootsBase : decor.Roots;
            }
        }

        /// <summary>
        ///     Whether a cell the <see cref="Ceiling" /> of a column round the trunk can ask for is mossy: a few cells to read before
        ///     each of those columns is walked down.
        /// </summary>
        private static bool Near(int tx, int tz, int ground, ref DensityChunkBuffers b){
            const int jitter = CaveBiomes.JitterReach;
            int2 lo = math.max(0, new int2(tx, tz) - Reach), hi = math.min(N - 1, new int2(tx, tz) + Reach);
            if (math.any(lo > hi)) return false;
            int low = ground, high = ground;
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int top = b.Heightmap[x * N + z];
                low = math.min(low, top);
                high = math.max(high, top);
            }

            int2 from = (lo - jitter) >> 3, to = (hi + jitter) >> 3;
            int yFrom = math.clamp((low - MaxDepth - jitter) >> 3, 0, CaveBiomes.CellsY - 1), yTo = math.clamp((high + jitter) >> 3, 0, CaveBiomes.CellsY - 1);
            for (int x = from.x; x <= to.x; x++)
            for (int z = from.y; z <= to.y; z++){
                int cell = CaveBiomes.PaddedIndex(x, 0, z);
                for (int y = yFrom; y <= yTo; y++)
                    if (b.CaveBiomes[cell + y] == (byte)CaveBiome.Mossy)
                        return true;
            }

            return false;
        }

        /// <summary>
        ///     The ceiling of the first cave under voxel <paramref name="from" /> of a column: its rock's lowest voxel. False where none
        ///     lies within reach, where it holds a liquid at its top, or where it is no mossy cave.
        /// </summary>
        private static bool Ceiling(ushort* column, in WorldGenConfig cfg, int2 origin, int x, int z, int from, ref DensityChunkBuffers b, out int ceiling){
            ceiling = 0;
            if (from <= 0 || from >= H || column[from] == 0) return false;
            int last = math.max(CavePass.FloorY + 1, from - MaxDepth);
            int y = from;
            // Roots another trunk of the same tree has hung there count as the cave's air.
            while (y >= last && column[y] != 0 && !IsRoots(column[y], cfg.Caves.Decor)){
                if (column[y] == cfg.WaterVoxel || column[y] == cfg.Caves.LavaVoxel) return false;
                y--;
            }

            if (y < last || from - y < MinDepth) return false;
            ceiling = y + 1;
            int3 cell = CaveBiomes.CellOf(new int3(origin.x + x, ceiling, origin.y + z), cfg.Seed);
            return b.CaveBiomes[CaveBiomes.PaddedIndex(cell.x - (origin.x >> 3), cell.y, cell.z - (origin.y >> 3))] == (byte)CaveBiome.Mossy;
        }

        /// <summary>Whether voxel <paramref name="id" /> is a piece of the hanging roots.</summary>
        internal static bool IsRoots(ushort id, in CaveDecorConfig decor){
            return id == decor.Roots || id == decor.RootsBase || id == decor.RootsTip;
        }

        private static void Root(ushort* voxel, in WorldGenConfig cfg){
            if (Takes(*voxel, cfg)) *voxel = cfg.Caves.Decor.RootSoil;
        }

        /// <summary>Whether voxel <paramref name="id" /> is soil, sand or rock that roots and the dolines' limestone may take: no plant, liquid, block of a structure or other matter.</summary>
        internal static bool Takes(ushort id, in WorldGenConfig cfg){
            byte ground = cfg.PlantGroundOf(id);
            if (ground is (byte)VoxelPlantGround.Soil or (byte)VoxelPlantGround.Sand) return true;
            ref readonly CaveDecorConfig decor = ref cfg.Caves.Decor;
            return id < decor.Support.Length && decor.Support[id] != 0;
        }
    }
}
