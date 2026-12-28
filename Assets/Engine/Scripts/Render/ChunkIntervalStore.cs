using System;
using System.Runtime.InteropServices;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.Utils.Logger;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelRenderConstants;
using static UnityEngine.GraphicsBuffer;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     One structured GPU buffer for the compressed interval lists of every loaded chunk, voxel ids and light
    ///     alike. Each list is a range of pages (<see cref="IntervalPages" />); the decompress kernels find the pages
    ///     of a list through a page table (<see cref="WritePageTable" />). Chunk uploads create no managed objects, and
    ///     memory follows the actual list lengths instead of a fixed length per chunk.
    /// </summary>
    internal sealed class ChunkIntervalStore : IDisposable{
        private const int MaxCopyGroups = 65535;

        /// <summary>Bytes of one element of a list (a uint2).</summary>
        internal const int BytesPerInterval = 2 * sizeof(uint);

        private readonly ComputeShader _copyShader;
        private readonly int _copyKernel;
        private readonly IntervalPages _pages;
        // Reused upload staging; native, so growing it for a longer list than any before allocates no managed memory.
        private NativeArray<uint2> _staging;

        /// <summary>Creates the store with every page free.</summary>
        /// <param name="pageCount">Initial pages (<see cref="IntervalPages.PageSize" /> elements each).</param>
        /// <param name="slotCount">Lists the bookkeeping is sized for.</param>
        /// <param name="pointBuilder">PointBuilder.compute; its CopyIntervals kernel copies the store when it grows.</param>
        internal ChunkIntervalStore(int pageCount, int slotCount, ComputeShader pointBuilder){
            _pages = new IntervalPages(pageCount, slotCount);
            _copyShader = pointBuilder;
            _copyKernel = pointBuilder.FindKernel("CopyIntervals");
            Buffer = CreateBuffer(pageCount);
        }

        /// <summary>The store buffer (uint2 per element). Replaced when the store grows; bind it per dispatch.</summary>
        internal GraphicsBuffer Buffer{ get; private set; }

        internal IntervalPages Pages => _pages;

        /// <summary>Times the store buffer was replaced by a larger one.</summary>
        internal int GrowCount{ get; private set; }

        /// <summary>Bytes of the store buffer.</summary>
        internal long GpuBytes => Render.GpuBytes.Of(Buffer);

        public void Dispose(){
            if (_staging.IsCreated) _staging.Dispose();
            Buffer?.Dispose();
            Buffer = null;
        }

        /// <summary>
        ///     Writes an interval list to <paramref name="range" />'s pages, resizing it as needed. Element 0 holds
        ///     (interval count, last end index), followed by (value, exclusive end) per interval.
        /// </summary>
        internal void Upload(ref IntervalRange range, UnsafeIntervalList<ushort> data){
            int intervalCount = data.CompressedLength;
            int length = intervalCount + 1;

            if (!_staging.IsCreated || _staging.Length < length){
                int capacity = math.max(length, _staging.IsCreated ? _staging.Length * 2 : 0);
                if (_staging.IsCreated) _staging.Dispose();
                _staging = new NativeArray<uint2>(capacity, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            }

            NativeArray<uint2> staging = _staging;
            new StageJob{ Data = data, Staging = staging }.Run();

            if (!_pages.TryResize(ref range, length)){
                Grow(IntervalPages.PagesFor(length));
                if (!_pages.TryResize(ref range, length)) throw new InvalidOperationException("Interval store full after growing.");
            }

            // One SetData per run of consecutive store pages; a new list usually gets a single run.
            int pageCount = IntervalPages.PagesFor(length);
            int runStart = 0;
            for (int p = 1; p <= pageCount; p++){
                if (p < pageCount && _pages.GetPage(range, p) == _pages.GetPage(range, p - 1) + 1) continue;
                int start = runStart * IntervalPages.PageSize;
                int count = math.min(p * IntervalPages.PageSize, length) - start;
                Buffer.SetData(staging, start, _pages.GetPage(range, runStart) * IntervalPages.PageSize, count);
                runStart = p;
            }
        }

        /// <summary>Writes a list to the staging memory in the store's format. A job only for Burst: a list has thousands of intervals.</summary>
        [BurstCompile]
        private struct StageJob : IJob{
            [ReadOnly] public UnsafeIntervalList<ushort> Data;
            [WriteOnly] public NativeArray<uint2> Staging;

            public void Execute(){
                int count = Data.CompressedLength;
                uint end = 0;
                for (int i = 0; i < count; i++){
                    UnsafeIntervalList<ushort>.Node node = Data.NodeAt(i);
                    end = (uint)node.Count;
                    Staging[i + 1] = new uint2(node.Value, end);
                }

                Staging[0] = new uint2((uint)count, end);
            }
        }

        /// <summary>Frees the list's pages; releasing "no list" is a no-op.</summary>
        internal void Release(ref IntervalRange range){
            _pages.Release(ref range);
        }

        /// <summary>
        ///     Writes the store page of each page of <paramref name="range" /> to <paramref name="table" />.
        /// </summary>
        /// <returns>The number of entries written.</returns>
        internal int WritePageTable(in IntervalRange range, uint[] table, int offset){
            int pageCount = IntervalPages.PagesFor(range.Length);
            for (int p = 0; p < pageCount; p++) table[offset + p] = (uint)_pages.GetPage(range, p);
            return pageCount;
        }

        /// <summary>
        ///     Rare: replaces the buffer by one with at least <paramref name="minFreePages" /> more free pages and copies
        ///     the old contents on the GPU. Allocates a managed buffer object.
        /// </summary>
        private void Grow(int minFreePages){
            int added = math.max(minFreePages, _pages.PageCount / 2);
            GraphicsBuffer grown = CreateBuffer(_pages.PageCount + added);

            int count = _pages.PageCount * IntervalPages.PageSize;
            int groups = math.min((count + CopyIntervalsThreads - 1) / CopyIntervalsThreads, MaxCopyGroups);
            _copyShader.SetBuffer(_copyKernel, CopySourceNameID, Buffer);
            _copyShader.SetBuffer(_copyKernel, CopyTargetNameID, grown);
            _copyShader.SetInt(CopyCountNameID, count);
            _copyShader.SetInt(CopyStrideNameID, groups * CopyIntervalsThreads);
            _copyShader.Dispatch(_copyKernel, groups, 1, 1);

            Buffer.Dispose();
            Buffer = grown;
            _pages.AddPages(added);
            GrowCount++;
            VoxelEngineLogger.Info<ChunkIntervalStore>(
                $"Interval store grown to {_pages.PageCount} pages ({_pages.PageCount * IntervalPages.PageSize} intervals)");
        }

        private static GraphicsBuffer CreateBuffer(int pageCount){
            GraphicsBuffer buffer = Render.GpuBytes.Made(
                new GraphicsBuffer(Target.Structured, pageCount * IntervalPages.PageSize, Marshal.SizeOf<uint2>()), "chunk data");
            // The largest buffer of all, so the one a driver refuses first: here the driver's own pointer is looked at too.
            // That waits for the render thread, which is fine: the store is made at a start or a new draw distance, and
            // hardly ever grows. Only on Direct3D 11, where a good buffer is known to have its pointer at once.
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || buffer.GetNativeBufferPtr() != IntPtr.Zero) return buffer;
            long bytes = Render.GpuBytes.Of(buffer);
            buffer.Dispose();
            throw Render.GpuBytes.Refused("chunk data", bytes);
        }
    }
}
