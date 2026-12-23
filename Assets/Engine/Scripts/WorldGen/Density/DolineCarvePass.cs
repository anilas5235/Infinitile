using Engine.Scripts.WorldGen.Geology;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The dolines' shafts (§10.19, W2-CAV-02: features carve): carved air like the lava tubes', after the cave carver
    ///     and before the rock skin and the aquifer, which keep it from water as they do every cave. It reads the chunk's
    ///     feature list and the world position alone, so both chunks at a seam carve the same voxels.
    /// </summary>
    internal static unsafe class DolineCarvePass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        private static bool IsDoline(ref DensityChunkBuffers b, in Feature f){
            return b.FeatureTypes[f.Type].Shape == (byte)FeatureShape.Doline && f.ShapeRadius > 0;
        }

        internal static void Run(int2 chunk, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (b.FeatureNodes == 0) return;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (!IsDoline(ref b, f)) continue;
                int reach = (int)math.ceil(f.Crater + DolineShapes.ShaftPad);
                int2 lo = math.max(0, f.Centre - reach - chunk), hi = math.min(N - 1, f.Centre + reach - chunk);
                if (math.any(lo > hi)) continue;
                int high = 0;
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.y; z <= hi.y; z++)
                    high = math.max(high, b.Heightmap[x * N + z]);
                for (int y = math.max(CavePass.FloorY + 1, (int)f.Foot); y <= math.min(H - 1, high); y++){
                    float3 axis = DolineShapes.Shaft(f, y);
                    for (int x = lo.x; x <= hi.x; x++)
                    for (int z = lo.y; z <= hi.y; z++){
                        int c = x * N + z;
                        if (y > b.Heightmap[c] || b.Solid[c * H + y] != 1 || DolineShapes.Outside(f, axis, chunk.x + x, y, chunk.y + z) > 0f) continue;
                        int cell = (z >> 2) * DensityLayout.CellColumns + (x >> 2);
                        b.Solid[c * H + y] = 2;
                        b.CutCells[cell] = 1;
                        b.CarvedBlocks[cell * DensityLayout.BlocksPerColumn + y / DensityLayout.BlockHeight] = 1;
                        counters.Caves.DolineVoxels++;
                    }
                }
            }
        }

        /// <summary>The flora's carved test (§11.4) for the shafts, as <see cref="VolcanoCarvePass.Queries" />.</summary>
        internal static void Queries(int2 chunk, int3* queries, short* tops, byte* carved, int count, ref DensityChunkBuffers b){
            if (b.FeatureNodes == 0) return;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (!IsDoline(ref b, f)) continue;
                for (int q = 0; q < count; q++)
                    if (carved[q] == 0 && queries[q].y > CavePass.FloorY && DolineShapes.Contains(f, chunk.x + queries[q].x, queries[q].y, chunk.y + queries[q].z, tops[q]))
                        carved[q] = 1;
            }
        }
    }
}
