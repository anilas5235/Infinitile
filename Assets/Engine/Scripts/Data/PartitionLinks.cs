using System;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Data{
    /// <summary>What a voxel id means for the view, one byte per id; the voxel registry owns it.</summary>
    internal struct VoxelViewTable : IDisposable{
        /// <summary>No view passes the voxel. The lower bits: its shape reaches out of its cell over side 0 … 5.</summary>
        internal const byte Blocks = 1 << PartitionLinks.Sides;

        private const float ReachTolerance = 1e-4f;

        // Unsafe: a job may be handed a config without a table, which the safety system rejects for a native array
        private UnsafeList<byte> _flags;

        internal VoxelViewTable(int count, Allocator allocator){
            _flags = new UnsafeList<byte>(count, allocator);
            _flags.Resize(count, NativeArrayOptions.ClearMemory);
        }

        internal readonly bool IsCreated => _flags.IsCreated;

        /// <summary>The flags of the ids below <see cref="Length" />, for a loop over many voxels.</summary>
        internal readonly unsafe byte* Ptr => _flags.Ptr;

        internal readonly int Length => _flags.Length;

        /// <summary>The flags of an id; an unknown id lets the view pass.</summary>
        internal readonly byte this[ushort id] => id < _flags.Length ? _flags[id] : (byte)0;

        /// <param name="id">The voxel id.</param>
        /// <param name="def">Its definition.</param>
        /// <param name="min">Lowest corner of everything it draws, in blocks from the voxel's corner.</param>
        /// <param name="max">Highest corner of everything it draws.</param>
        internal void Set(ushort id, in Voxel.VoxelDef def, float3 min, float3 max){
            int flags = BlocksView(def) ? Blocks : 0;
            if (def.RandomOffset != VoxelRandomOffset.None){
                min.xz -= VoxelRenderConstants.PlantOffsetMax;
                max.xz += VoxelRenderConstants.PlantOffsetMax;
                if (def.RandomOffset == VoxelRandomOffset.SidewaysAndDown) min.y -= VoxelRenderConstants.PlantOffsetDownMax;
            }

            // The side of a step down to a lower liquid; which voxel makes one depends on its neighbours, so it counts for all
            if (def.Liquid || def.InLiquid != 0){
                min = math.min(min, new float3(-VoxelRenderConstants.LiquidStepOffset, -VoxelRenderConstants.LiquidSurfaceDrop, -VoxelRenderConstants.LiquidStepOffset));
                max.xz = math.max(max.xz, 1f + VoxelRenderConstants.LiquidStepOffset);
            }

            for (int axis = 0; axis < 3; axis++){
                if (max[axis] > 1f + ReachTolerance) flags |= 1 << (2 * axis);
                if (min[axis] < -ReachTolerance) flags |= 2 << (2 * axis);
            }

            Set(id, (byte)flags);
        }

        internal void Set(ushort id, byte flags){
            _flags[id] = flags;
        }

        /// <summary>
        ///     True for a voxel no view passes: solid and a full cube. Light says nothing about it, lava lets no light
        ///     through and is still drawn see-through.
        /// </summary>
        internal static bool BlocksView(in Voxel.VoxelDef def){
            return def.MeshLayer == MeshLayer.Solid && def.HidesNeighbourFaces;
        }

        public void Dispose(){
            if (_flags.IsCreated) _flags.Dispose();
        }
    }

    /// <summary>
    ///     Which sides of a partition are joined by cells a view passes (AD-400). Bit 6 · a + b of a partition's links: a
    ///     way leads from side a to side b; bit 36 + a: something the partition draws reaches out over side a. The sides are
    ///     numbered as the face directions (+x, −x, +y, −y, +z, −z), so side ^ 1 is the opposite one.
    /// </summary>
    [BurstCompile]
    internal static unsafe class PartitionLinks{
        internal const int Sides = 6;
        internal const int ReachShift = Sides * Sides;

        /// <summary>The links of a partition without a blocking voxel, and of one not known: every side joined with every other.</summary>
        internal const ulong Open = (1UL << ReachShift) - 1;

        internal const int WildShift = ReachShift + Sides;

        /// <summary>
        ///     Not known, or drawn from older voxels: everything is joined and may reach out. The bit above the others tells
        ///     it from a partition that is as open: its mesh, or the one beside it, may lack a face, and through such a gap
        ///     one sees through the rock behind it too.
        /// </summary>
        internal const ulong Unknown = (1UL << (WildShift + 1)) - 1;

        private const int Columns = PartitionWidth * PartitionDepth;
        private const int Block = 512; // runs looked at in one go

        /// <summary>The links of every partition of a chunk, bottom first, into <paramref name="links" />.</summary>
        internal static void OfChunk(in UnsafeIntervalList<ushort> voxels, in VoxelViewTable table, UnsafeList<ulong> links){
            Compute(voxels, table, uint.MaxValue >> (32 - PartitionsPerChunk), links.Ptr);
        }

        /// <summary>
        ///     The links of some partitions of a chunk in one walk over its runs, for the main thread.
        /// </summary>
        /// <param name="voxels">The chunk's voxels.</param>
        /// <param name="table">What each voxel means for the view.</param>
        /// <param name="wanted">The partitions to make them for, a bit each; at least one.</param>
        /// <param name="links">The links of every partition of the chunk; the others stay as they are.</param>
        [BurstCompile]
        internal static void OfPartitions(in UnsafeIntervalList<ushort> voxels, in VoxelViewTable table, uint wanted, ref UnsafeList<ulong> links){
            Compute(voxels, table, wanted, links.Ptr);
        }

        /// <summary>
        ///     Writes the runs a view passes as one word per column and partition, bit y set, then joins the cells of each
        ///     partition word by word.
        /// </summary>
        private static void Compute(in UnsafeIntervalList<ushort> voxels, in VoxelViewTable table, uint wanted, ulong* links){
            int first = math.tzcnt(wanted), count = 32 - math.lzcnt(wanted) - first;
            NativeArray<uint> words = new(count * Columns, Allocator.Temp);
            NativeArray<uint> pending = new(Columns, Allocator.Temp);
            NativeArray<ushort> stack = new(Columns, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            uint* open = (uint*)words.GetUnsafePtr();
            ulong* reach = stackalloc ulong[PartitionsPerChunk];
            UnsafeUtility.MemClear(reach, PartitionsPerChunk * sizeof(ulong));

            ReadRuns(voxels, table, first, count, open, reach);
            for (int p = 0; p < count; p++)
                if ((wanted >> (first + p) & 1) != 0)
                    links[first + p] = reach[p] | Join(open + p * Columns, (uint*)pending.GetUnsafePtr(), (ushort*)stack.GetUnsafePtr());
            words.Dispose();
            pending.Dispose();
            stack.Dispose();
        }

        /// <summary>
        ///     Writes the runs a view passes into <paramref name="open" />, and per partition the sides its voxels reach out
        ///     over into <paramref name="reach" />; both start empty.
        /// </summary>
        private static void ReadRuns(in UnsafeIntervalList<ushort> voxels, in VoxelViewTable table, int first, int count, uint* open, ulong* reach){
            int from = first * PartitionHeight, to = (first + count) * PartitionHeight;
            UnsafeList<UnsafeIntervalList<ushort>.Node>.ReadOnly nodes = voxels.Internal;
            UnsafeIntervalList<ushort>.Node* runs = nodes.Ptr;
            byte* flagsOf = table.Ptr;
            int known = table.Length;
            // Four of five runs are rock: the others are picked out first without a branch, which would be guessed wrong too often
            int* passing = stackalloc int[Block];
            for (int block = 0; block < nodes.Length; block += Block){
                int picked = 0, last = math.min(block + Block, nodes.Length);
                for (int n = block; n < last; n++){
                    int id = runs[n].Value;
                    passing[picked] = n;
                    picked += math.select(0, flagsOf[math.min(id, known - 1)], id < known) == VoxelViewTable.Blocks ? 0 : 1;
                }

                for (int i = 0; i < picked; i++){
                    UnsafeIntervalList<ushort>.Node* run = runs + passing[i];
                    int at = passing[i] == 0 ? 0 : run[-1].Count, flags = run->Value < known ? flagsOf[run->Value] : 0;
                    // a run may go on over the top of its column
                    while (at < run->Count){
                        int column = at / ChunkHeight, y = at - column * ChunkHeight;
                        int end = math.min(ChunkHeight, y + run->Count - at);
                        at += end - y;
                        int low = math.max(y, from), high = math.min(end, to);
                        if (low >= high) continue;
                        if ((flags & VoxelViewTable.Blocks) == 0) Pass(open, column, low - from, high - from);
                        if ((flags & ~VoxelViewTable.Blocks) != 0) Reach(reach, column, low - from, high - from, flags);
                    }
                }
            }
        }

        /// <summary>
        ///     The sides of its partition an open cell reaches through cells a view passes, one bit each.
        /// </summary>
        [BurstCompile]
        internal static int SidesFrom(in UnsafeIntervalList<ushort> voxels, in VoxelViewTable table, int x, int y, int z){
            NativeArray<uint> words = new(Columns, Allocator.Temp);
            NativeArray<uint> pending = new(Columns, Allocator.Temp);
            NativeArray<ushort> stack = new(Columns, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            ulong* reach = stackalloc ulong[1];
            uint* open = (uint*)words.GetUnsafePtr();
            ReadRuns(voxels, table, y / PartitionHeight, 1, open, reach);
            int column = x * PartitionDepth + z;
            uint cell = 1u << (y % PartitionHeight);
            int sides = (open[column] & cell) == 0
                ? 0
                : Fill(open, (uint*)pending.GetUnsafePtr(), (ushort*)stack.GetUnsafePtr(), column, cell, (1 << Sides) - 1);
            words.Dispose();
            pending.Dispose();
            stack.Dispose();
            return sides;
        }

        private static void Pass(uint* open, int column, int low, int high){
            int p = low / PartitionHeight, top = (high - 1) / PartitionHeight;
            uint first = uint.MaxValue << (low % PartitionHeight), last = uint.MaxValue >> (PartitionHeight - 1 - (high - 1) % PartitionHeight);
            if (p == top){
                open[p * Columns + column] |= first & last;
                return;
            }

            open[p * Columns + column] |= first;
            for (p++; p < top; p++) open[p * Columns + column] = uint.MaxValue;
            open[top * Columns + column] |= last;
        }

        private static void Reach(ulong* reach, int column, int low, int high, int flags){
            int x = column / PartitionDepth, z = column % PartitionDepth;
            int sideways = (x == PartitionWidth - 1 ? 1 : 0) | (x == 0 ? 2 : 0) | (z == PartitionDepth - 1 ? 16 : 0) | (z == 0 ? 32 : 0);
            for (int p = low / PartitionHeight; p * PartitionHeight < high; p++){
                int bottom = p * PartitionHeight;
                int sides = flags & (sideways | (high >= bottom + PartitionHeight ? 4 : 0) | (low <= bottom ? 8 : 0));
                reach[p] |= (ulong)sides << ReachShift;
            }
        }

        /// <summary>The joined sides of one partition; the open cells are used up.</summary>
        private static ulong Join(uint* open, uint* pending, ushort* stack){
            uint all = uint.MaxValue, any = 0;
            for (int c = 0; c < Columns; c++){
                all &= open[c];
                any |= open[c];
            }

            if (all == uint.MaxValue) return Open;
            if (any == 0) return 0;

            // The sides with an open cell: no fill can touch more, so the first that touches them all ends the search
            uint minusX = 0, plusX = 0, minusZ = 0, plusZ = 0;
            for (int i = 0; i < PartitionDepth; i++){
                minusX |= open[i];
                plusX |= open[Columns - PartitionDepth + i];
            }

            for (int x = 0; x < PartitionWidth; x++){
                minusZ |= open[x * PartitionDepth];
                plusZ |= open[x * PartitionDepth + PartitionDepth - 1];
            }

            int touchable = (plusX != 0 ? 1 : 0) | (minusX != 0 ? 2 : 0) | (int)(any >> 31) << 2 | (int)(any & 1) << 3 |
                            (plusZ != 0 ? 16 : 0) | (minusZ != 0 ? 32 : 0);
            if (touchable == 0) return 0;
            ulong most = LinksOf(touchable);

            // Only ways from side to side count, so the fills start at the border
            ulong links = 0;
            for (int c = 0; c < Columns; c++){
                int x = c / PartitionDepth, z = c % PartitionDepth;
                uint border = x == 0 || x == PartitionWidth - 1 || z == 0 || z == PartitionDepth - 1 ? uint.MaxValue : 0x80000001u;
                for (uint cells = open[c] & border; cells != 0; cells = open[c] & border){
                    links |= LinksOf(Fill(open, pending, stack, c, cells & (~cells + 1), touchable));
                    if (links == most) return links;
                }
            }

            return links;
        }

        private static ulong LinksOf(int sides){
            ulong links = 0;
            for (int a = 0; a < Sides; a++)
                if ((sides >> a & 1) != 0)
                    links |= (ulong)sides << (a * Sides);
            return links;
        }

        /// <summary>
        ///     Closes the cells joined with <paramref name="seed" /> of column <paramref name="from" /> and returns the sides
        ///     they touch. It stops when they are all of <paramref name="touchable" />, for then nobody asks for the other cells.
        /// </summary>
        private static int Fill(uint* open, uint* pending, ushort* stack, int from, uint seed, int touchable){
            int sides = 0, top = 0;
            pending[from] = seed;
            stack[top++] = (ushort)from;
            while (top > 0){
                int c = stack[--top];
                uint cells = pending[c] & open[c];
                pending[c] = 0;
                if (cells == 0) continue;
                cells = Spread(cells, open[c]);
                open[c] &= ~cells;
                sides |= (int)(cells >> 31) << 2 | (int)(cells & 1) << 3;
                int x = c / PartitionDepth, z = c % PartitionDepth;
                if (x == PartitionWidth - 1) sides |= 1;
                else Push(open, pending, stack, ref top, c + PartitionDepth, cells);
                if (x == 0) sides |= 2;
                else Push(open, pending, stack, ref top, c - PartitionDepth, cells);
                if (z == PartitionDepth - 1) sides |= 16;
                else Push(open, pending, stack, ref top, c + 1, cells);
                if (z == 0) sides |= 32;
                else Push(open, pending, stack, ref top, c - 1, cells);
                if (sides != touchable) continue;
                while (top > 0) pending[stack[--top]] = 0; // the next partition starts with an empty list
            }

            return sides;
        }

        private static void Push(uint* open, uint* pending, ushort* stack, ref int top, int c, uint cells){
            cells &= open[c];
            if (cells == 0) return;
            if (pending[c] == 0) stack[top++] = (ushort)c; // a column waits once, so the stack holds every column
            pending[c] |= cells;
        }

        /// <summary>The cells of a column joined with <paramref name="cells" /> along it, within <paramref name="open" />.</summary>
        private static uint Spread(uint cells, uint open){
            if ((open & (open + (open & (~open + 1)))) == 0) return open; // one run, as most columns have
            uint up = cells, down = cells, passUp = open, passDown = open;
            for (int step = 1; step < 32; step <<= 1){
                up |= passUp & (up << step);
                passUp &= passUp << step;
                down |= passDown & (down >> step);
                passDown &= passDown >> step;
            }

            return up | down;
        }
    }
}
