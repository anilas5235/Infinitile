using Engine.Scripts.Data;
using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Render{
    /// <summary>What <see cref="ViewWalkKernel.Run" /> walks through; the arrays hold one entry per chunk column of the window.</summary>
    internal unsafe struct ViewWalkInput{
        /// <summary>Chunk columns along each side of the window; the camera's column is the middle one.</summary>
        internal int Width;

        /// <summary>The chunk position of the window's lowest corner.</summary>
        internal int2 Origin;

        /// <summary>The camera's partition in its column, <see cref="PartitionsPerChunk" /> above the world.</summary>
        internal int StartY;

        /// <summary>The sides of its partition the camera's cell reaches, one bit each.</summary>
        internal int StartSides;

        internal FrustumPlanes Planes;

        /// <summary><see cref="ViewWalkKernel.RowsPerColumn" /> per column, addressed by <see cref="ViewWalkKernel.Slot" />.</summary>
        [NativeDisableUnsafePtrRestriction] internal ushort* Rows;

        /// <summary>Scratch, one entry per column each.</summary>
        [NativeDisableUnsafePtrRestriction] internal ushort* Inside, Walked;

        /// <summary>The result: per column (x · width + z from the lowest corner) one bit per partition, bottom first.</summary>
        [NativeDisableUnsafePtrRestriction] internal uint* Drawn;
    }

    /// <summary>
    ///     The walk of the view through the joined sides of the partitions (AD-402). A straight view never turns back along
    ///     an axis, so there is one walk per octant of directions, and each goes over the columns away from the camera once:
    ///     everything that can lead into a column is known when it comes up. The 16 partitions of a column are done together,
    ///     a bit each.
    /// </summary>
    [BurstCompile]
    internal static unsafe class ViewWalkKernel{
        private const int Sides = PartitionLinks.Sides;

        /// <summary>One row per bit of a partition's links, rounded up.</summary>
        internal const int RowsPerColumn = 44;

        private const int ReachRow = PartitionLinks.ReachShift, WildRow = PartitionLinks.WildShift;
        private const int All = (1 << PartitionsPerChunk) - 1;

        /// <summary>
        ///     Blocks the partitions are grown by for the frustum test, so the rounding of large positions never drops one
        ///     the view still touches.
        /// </summary>
        internal const float FrustumMargin = 0.5f;

        /// <summary>Where the rows of a chunk stay while the window moves: every chunk of a window has its own place.</summary>
        internal static int Slot(int2 chunk, int width){
            int x = chunk.x % width, z = chunk.y % width;
            return (x < 0 ? x + width : x) * width + (z < 0 ? z + width : z);
        }

        /// <summary>Turns the links of a column's partitions into one row of 16 bits per link.</summary>
        [BurstCompile]
        internal static void SetRows([NoAlias] ulong* links, [NoAlias] ushort* rows){
            for (int bit = 0; bit < RowsPerColumn; bit++){
                uint row = 0;
                for (int y = 0; y < PartitionsPerChunk; y++) row |= (uint)(links[y] >> bit & 1) << y;
                rows[bit] = (ushort)row;
            }
        }

        /// <returns>The partitions of the window to draw.</returns>
        [BurstCompile]
        internal static int Run(in ViewWalkInput input){
            int columns = input.Width * input.Width;
            FindInside(input);
            UnsafeUtility.MemClear(input.Walked, columns * sizeof(ushort));
            if (input.StartY < PartitionsPerChunk) // the camera's own partition counts wherever it looks
                input.Walked[columns / 2] = (ushort)(1 << input.StartY);
            for (int octant = 0; octant < 8; octant++) Walk(input, octant);
            return AddReaching(input);
        }

        /// <summary>
        ///     The partitions the pyramid of the view touches. The near plane is left out: a view passes what lies before it.
        /// </summary>
        private static void FindInside(in ViewWalkInput input){
            for (int x = 0; x < input.Width; x++)
            for (int z = 0; z < input.Width; z++){
                float2 low = (float2)(input.Origin + new int2(x, z)) * PartitionWidth - FrustumMargin;
                float2 high = low + PartitionWidth + 2f * FrustumMargin;
                int inside = All;
                for (int p = 0; p < FrustumPlanes.Count; p++){
                    if (p == FrustumPlanes.Near) continue;
                    float4 plane = input.Planes[p];
                    float at = math.dot(plane.xz, math.select(low, high, plane.xz > 0f)) + plane.w;
                    float slope = plane.y * PartitionHeight;
                    if (math.abs(slope) < 1e-4f){
                        if (at < -FrustumMargin) inside = 0;
                        continue;
                    }

                    // the partition's corner farthest along the plane's normal, solved for the partition's height
                    float limit = -(at + plane.y * (plane.y > 0f ? PartitionHeight + FrustumMargin : -FrustumMargin)) / slope;
                    limit = math.clamp(limit, -1f, PartitionsPerChunk);
                    inside &= plane.y > 0f ? All << math.max((int)math.ceil(limit), 0) : (1 << ((int)math.floor(limit) + 1)) - 1;
                }

                input.Inside[x * input.Width + z] = (ushort)inside;
            }
        }

        private static void Walk(in ViewWalkInput input, int octant){
            int width = input.Width, middle = width / 2;
            bool up = (octant & 2) == 0, above = input.StartY >= PartitionsPerChunk;
            if (above && up) return;
            int stepX = (octant & 1) == 0 ? 1 : -1, stepZ = (octant & 4) == 0 ? 1 : -1;
            // The sides a way leaves through, and the opposite ones it comes in through
            int outX = octant & 1, outY = 2 + (octant >> 1 & 1), outZ = 4 + (octant >> 2 & 1);
            int inX = outX ^ 1, inY = outY ^ 1, inZ = outZ ^ 1;

            int startX = input.StartSides >> outX & 1, startY = input.StartSides >> outY & 1, startZ = input.StartSides >> outZ & 1;

            // What enters the column of each z from the row of columns before, and what does so behind a partition not known
            ushort* fromX = stackalloc ushort[width];
            ushort* wildX = stackalloc ushort[width];
            UnsafeUtility.MemClear(fromX, width * sizeof(ushort));
            UnsafeUtility.MemClear(wildX, width * sizeof(ushort));

            for (int x = middle; x >= 0 && x < width; x += stepX){
                int fromZ = 0, wildZ = 0;
                for (int z = middle; z >= 0 && z < width; z += stepZ){
                    int column = x * width + z, inside = input.Inside[column];
                    int enterX = fromX[z] & inside, enterZ = fromZ & inside, wild = (wildX[z] | wildZ) & inside;
                    bool first = x == middle && z == middle;
                    int start = first && !above ? 1 << input.StartY : 0;
                    int enterY = above ? 1 << (PartitionsPerChunk - 1) & inside : 0;
                    if ((enterX | enterZ | wild | start | enterY) == 0){
                        fromX[z] = wildX[z] = 0;
                        fromZ = wildZ = 0;
                        continue;
                    }

                    ushort* rows = input.Rows + Slot(input.Origin + new int2(x, z), width) * RowsPerColumn;
                    int leaveY = enterX & rows[inX * Sides + outY] | enterZ & rows[inZ * Sides + outY] | start * startY;
                    enterY = Spread(enterY | Shift(leaveY, up) & inside, Shift(rows[inY * Sides + outY], up) & inside, up);

                    // Behind a partition not known everything counts: its mesh may show a gap that leads through rock
                    int reached = enterX | enterY | enterZ | start | wild;
                    wild = Spread(wild | reached & rows[WildRow], inside, up);
                    reached |= wild;
                    input.Walked[column] |= (ushort)reached;

                    fromX[z] = (ushort)(enterX & rows[inX * Sides + outX] | enterY & rows[inY * Sides + outX] |
                                        enterZ & rows[inZ * Sides + outX] | start * startX);
                    fromZ = enterX & rows[inX * Sides + outZ] | enterY & rows[inY * Sides + outZ] |
                            enterZ & rows[inZ * Sides + outZ] | start * startZ;
                    wildX[z] = (ushort)wild;
                    wildZ = wild;
                }
            }
        }

        private static int Shift(int partitions, bool up){
            return up ? partitions << 1 & All : partitions >> 1;
        }

        /// <summary>Carries <paramref name="from" /> on along the column through the partitions of <paramref name="through" />.</summary>
        private static int Spread(int from, int through, bool up){
            for (int step = 1; step < PartitionsPerChunk; step <<= 1){
                from |= through & (up ? from << step : from >> step);
                through &= up ? through << step : through >> step;
            }

            return from & All;
        }

        /// <summary>
        ///     Adds the partitions that were not reached but draw something that reaches out into one that was, over a side,
        ///     an edge or a corner. The air above the world counts as reached.
        /// </summary>
        private static int AddReaching(in ViewWalkInput input){
            int width = input.Width, count = 0;
            for (int x = 0; x < width; x++)
            for (int z = 0; z < width; z++){
                int column = x * width + z, drawn = input.Walked[column];
                ushort* rows = input.Rows + Slot(input.Origin + new int2(x, z), width) * RowsPerColumn;
                int any = 0;
                for (int side = 0; side < Sides; side++) any |= rows[ReachRow + side];
                any &= ~drawn;
                if (any != 0){
                    int found = 0;
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++){
                        int reaching = any;
                        if (dx != 0) reaching &= rows[ReachRow + (dx > 0 ? 0 : 1)];
                        if (dz != 0) reaching &= rows[ReachRow + (dz > 0 ? 4 : 5)];
                        if (reaching == 0) continue;
                        // a column outside the window is always drawn
                        bool known = x + dx >= 0 && x + dx < width && z + dz >= 0 && z + dz < width;
                        int beside = known ? input.Walked[column + dx * width + dz] : All;
                        found |= reaching & (beside | rows[ReachRow + 2] & (beside >> 1 | 1 << (PartitionsPerChunk - 1)) | rows[ReachRow + 3] & beside << 1);
                    }

                    drawn |= found;
                }

                input.Drawn[column] = (uint)drawn;
                count += math.countbits(drawn);
            }

            return count;
        }
    }
}
