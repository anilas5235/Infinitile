using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The sea caves (§10.17, <see cref="SeaCavePath" />). <see cref="Prepare{TPrograms}" /> runs before the rock
    ///     skin: it finds the candidates whose volume reaches the chunk or the skin's reach around it and keeps those the
    ///     point program finds under the sea, as segments, so the skin keeps every carver's air away from their whole
    ///     volume. <see cref="Carve" /> runs after the skin: inside a segment, a terrain voxel below the water level in a
    ///     column whose top terrain voxel lies below the water level becomes flooded (<see cref="CavePass.Flooded" />),
    ///     so the cave holds water like the sea it opens to. Every input is a pure function of the position, so both
    ///     sides of a seam agree.
    /// </summary>
    internal static unsafe class SeaCavePass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Segments a chunk keeps: up to four regions' caves.</summary>
        public const int MaxSegments = 4 * (SeaCavePath.MaxNodes - 1);

        internal static void Prepare<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CaveConfig caves, uint seed,
            int2 chunk, int waterLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            b.SeaCaveSegmentCount = 0;
            if (!caves.SeaCaves || caves.SeaCaveChance <= 0f) return;
            int margin = SeaCavePath.MaxExtent + WaterSkinPass.MaxReach;
            int2 lo = SeaCavePath.RegionOf(chunk - margin), hi = SeaCavePath.RegionOf(chunk + N - 1 + margin);
            int reach = WaterSkinPass.MaxReach;
            int2* points = stackalloc int2[SeaCavePath.MaxNodes];
            float* surfaces = stackalloc float[SeaCavePath.MaxNodes];
            int slot = terrain.PreliminarySurface;
            for (int rz = lo.y; rz <= hi.y; rz++)
            for (int rx = lo.x; rx <= hi.x; rx++){
                if (!SeaCavePath.Candidate(new int2(rx, rz), seed, caves, out SeaCavePath.Cave cave)) continue;
                int4 f = SeaCavePath.Footprint(cave);
                if (f.z < chunk.x - reach || f.x >= chunk.x + N + reach || f.w < chunk.y - reach || f.y >= chunk.y + N + reach) continue;
                counters.Caves.SeaCaveCandidates++;
                for (int i = 0; i < cave.Count; i++) points[i] = cave.Column(i);
                GraphPoints.Run(programs, code, terrain.Graph.LatticeProgram, seed, points, cave.Count, &slot, 1, surfaces, b.Registers, b.Scratch,
                    ref counters.Graph);
                if (!SeaCavePath.Valid(cave, surfaces, waterLevel, caves)) continue;
                if (b.SeaCaveSegmentCount + cave.Count - 1 > MaxSegments) continue;
                b.SeaCaveSegmentCount += SeaCavePath.Segments(cave, surfaces, b.SeaCaveSegments + b.SeaCaveSegmentCount);
                counters.Caves.SeaCaves++;
            }
        }

        /// <summary>
        ///     Marks the sea caves' volume below <paramref name="wTop" /> in the skin's water grid (rows from
        ///     <paramref name="gLo" />, columns within <paramref name="reach" /> of the chunk); whether any voxel is.
        /// </summary>
        internal static bool MarkWater(ref DensityChunkBuffers b, int2 chunk, int reach, int gLo, int wTop, byte* grid, int gridSide, int gridRows,
            int gridMargin){
            bool any = false;
            for (int s = 0; s < b.SeaCaveSegmentCount; s++){
                SeaCavePath.Segment seg = b.SeaCaveSegments[s];
                int3 lo = math.max(seg.Lo, new int3(chunk.x - reach, gLo, chunk.y - reach));
                int3 hi = math.min(seg.Hi, new int3(chunk.x + N + reach - 1, wTop, chunk.y + N + reach - 1));
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++){
                    // AD-202: no sea cave inside a feature shape (a volcano's R).
                    if (b.FeatureNodes != 0 && Engine.Scripts.WorldGen.Geology.FeatureField.InsideShape(b.Features, b.FeatureCount, b.FeatureTypes, x, z)) continue;
                    byte* cell = grid + ((x - chunk.x + gridMargin) * gridSide + z - chunk.y + gridMargin) * gridRows;
                    for (int y = lo.y; y <= hi.y; y++){
                        if (!seg.Contains(new int3(x, y, z))) continue;
                        cell[y - gLo] = 1;
                        any = true;
                    }
                }
            }

            return any;
        }

        /// <summary>Floods the terrain voxels inside the sea caves under sea columns (after the skin, before the aquifer).</summary>
        internal static void Carve(int2 chunk, int waterLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            for (int s = 0; s < b.SeaCaveSegmentCount; s++){
                SeaCavePath.Segment seg = b.SeaCaveSegments[s];
                int3 lo = math.max(seg.Lo, new int3(chunk.x, CavePass.FloorY + 1, chunk.y));
                int3 hi = math.min(seg.Hi, new int3(chunk.x + N - 1, waterLevel - 1, chunk.y + N - 1));
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++){
                    int c = (x - chunk.x) * N + z - chunk.y;
                    if (b.Heightmap[c] >= waterLevel - 1) continue;
                    if (b.FeatureNodes != 0 && Engine.Scripts.WorldGen.Geology.FeatureField.InsideShape(b.Features, b.FeatureCount, b.FeatureTypes, x, z)) continue;
                    byte* column = b.Solid + c * H;
                    bool any = false;
                    for (int y = lo.y; y <= hi.y; y++){
                        if (column[y] != 1 || !seg.Contains(new int3(x, y, z))) continue;
                        column[y] = CavePass.Flooded;
                        // The sea caves are part of the raw carve: a voxel the skin refilled is carved again.
                        b.ClearCarveFlip(x - chunk.x, y, z - chunk.y);
                        counters.Caves.SeaCaveVoxels++;
                        any = true;
                    }

                    if (any) b.CutCells[((z - chunk.y) >> 2) * DensityLayout.CellColumns + ((x - chunk.x) >> 2)] = 1;
                }
            }
        }
    }
}
