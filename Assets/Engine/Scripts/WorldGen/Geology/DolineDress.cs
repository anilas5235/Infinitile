using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     P6v (§10.19): the limestone of the dolines (<see cref="DolineShapes" />): the ribs and the rim of the bowl and the
    ///     shaft's wall, over soil and rock; an ore in them takes its limestone version (<see cref="CaveConfig.LimeOre" />). It reads the record and the column alone, so both chunks at a seam write the same;
    ///     a chunk that lists no doline does nothing. Before the flora, which keeps off the bare rock (<see cref="FeatureField.FloraKeep" />).
    /// </summary>
    internal static unsafe class DolineDress{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>How deep the bare rock of the bowl reaches: past the soil.</summary>
        private const int RibDepth = 4;

        internal static void Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b){
            ushort rock = cfg.Caves.Decor.DolineRock;
            if (b.FeatureNodes == 0 || rock == 0) return;
            ushort* vox = (ushort*)voxels.GetUnsafePtr();
            float3* axis = stackalloc float3[H];
            int ores = 0;
            ushort* ore = null;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Doline) continue;
                if (ore == null){
                    ores = OreIds(cfg.Caves, rock);
                    ushort* table = stackalloc ushort[ores + 1];
                    FillOres(cfg.Caves, table, ores);
                    ore = table;
                }

                int2 lo = math.max(0, f.Centre - f.ShapeRadius - origin), hi = math.min(N - 1, f.Centre + f.ShapeRadius - origin);
                float wall = f.Crater + DolineShapes.ShaftPad + DolineShapes.WallWidth;
                // The shaft's axis per height, known up to here: filled as the columns reach higher.
                int foot = math.max(CavePass.FloorY + 1, (int)f.Foot), known = foot;
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.y; z <= hi.y; z++){
                    int c = x * N + z, top = b.Heightmap[c], wx = origin.x + x, wz = origin.y + z;
                    float dx = wx - f.Centre.x, dz = wz - f.Centre.y;
                    ushort* column = vox + c * H;
                    // The surface rules bare single blocks of grey stone on the bowl's steps: those are limestone too.
                    if (DolineShapes.Bare(f, dx, dz) || Rock(column[top], cfg) && DolineShapes.Share(f, dx, dz) < 1f)
                        for (int y = math.max(0, top - RibDepth + 1); y <= top; y++)
                            Set(column + y, rock, ore, ores, cfg);
                    if (dx * dx + dz * dz > wall * wall) continue;
                    for (; known < top; known++) axis[known] = DolineShapes.Shaft(f, known);
                    for (int y = foot; y < top; y++)
                        if (column[y] != 0 && DolineShapes.Outside(f, axis[y], wx, y, wz) <= DolineShapes.WallWidth)
                            Set(column + y, rock, ore, ores, cfg);
                }
            }
        }

        private static bool Rock(ushort id, in WorldGenConfig cfg){
            return id != 0 && cfg.PlantGroundOf(id) == (byte)VoxelPlantGround.Rock && TreeRoots.Takes(id, cfg);
        }

        private static void Set(ushort* voxel, ushort rock, ushort* ore, int ores, in WorldGenConfig cfg){
            ushort v = *voxel;
            if (v == 0 || !TreeRoots.Takes(v, cfg)) return;
            *voxel = v < ores && ore[v] != 0 ? ore[v] : rock;
        }

        /// <summary>The length of the table of <see cref="FillOres" />: past every ore and every version; 0 when <paramref name="rock" /> is not pale.</summary>
        private static int OreIds(in CaveConfig c, ushort rock){
            if (!c.LimeRock.IsCreated || rock >= c.LimeRock.Length || c.LimeRock[rock] == 0 || !c.LimeOre.IsCreated) return 0;
            int length = c.LimeOre.Length;
            for (int id = 0; id < c.LimeOre.Length; id++) length = math.max(length, c.LimeOre[id] + 1);
            return length;
        }

        /// <summary>What stays of an ore in the limestone, per voxel id: its version, and a version itself; 0 for any other voxel.</summary>
        private static void FillOres(in CaveConfig c, ushort* ore, int ores){
            UnsafeUtility.MemClear(ore, ores * sizeof(ushort));
            for (int id = 0; id < c.LimeOre.Length && id < ores; id++){
                ushort lime = c.LimeOre[id];
                if (lime == 0) continue;
                ore[id] = lime;
                ore[lime] = lime;
            }
        }
    }
}
