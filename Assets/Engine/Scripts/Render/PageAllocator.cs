using System;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     Pure page bookkeeping for one <see cref="RenderBuffer" />: which of the <see cref="PagesPerBuffer" /> pages
    ///     are free, how many points each allocated page holds and the world-space bounds of the partition that owns
    ///     each page. Holds no GPU resources, so it can be unit-tested and benchmarked without a graphics device.
    /// </summary>
    internal sealed class PageAllocator : IDisposable{
        private NativeArray<uint> _countsPerPage;
        private NativeArray<PageBounds> _boundsPerPage;
        private NativeQueue<int> _freePages;

        /// <summary>
        ///     Creates an allocator with every page free.
        /// </summary>
        /// <param name="allocator">Allocator for the internal containers (the engine uses <see cref="Allocator.Domain" />).</param>
        internal PageAllocator(Allocator allocator){
            _countsPerPage = new NativeArray<uint>(PagesPerBuffer, allocator);
            _boundsPerPage = new NativeArray<PageBounds>(PagesPerBuffer, allocator);
            _freePages = new NativeQueue<int>(allocator);
            for (int i = 0; i < PagesPerBuffer; i++) _freePages.Enqueue(i);
            TotalValidPoints = 0;
        }

        /// <summary>Number of pages that are currently free.</summary>
        internal int FreePages => _freePages.Count;

        /// <summary>Number of pages that are currently allocated.</summary>
        internal int AllocatedPages => PagesPerBuffer - _freePages.Count;

        /// <summary>True when no page is allocated.</summary>
        internal bool IsEmpty => _freePages.Count == PagesPerBuffer;

        /// <summary>Sum of the point counts of all allocated pages.</summary>
        internal uint TotalValidPoints{ get; private set; }

        /// <summary>Allocated pages with nothing but faces between leaf blocks, which the culling can leave out far away.</summary>
        internal int InnerLeafPages{ get; private set; }

        /// <summary>Point count per page, indexed by page; 0 means the page is free.</summary>
        internal NativeArray<uint> CountsPerPage => _countsPerPage;

        /// <summary>World-space AABB per page from the owning partition; a free page holds an empty box.</summary>
        internal NativeArray<PageBounds> BoundsPerPage => _boundsPerPage;

        public void Dispose(){
            _countsPerPage.Dispose();
            _boundsPerPage.Dispose();
            _freePages.Dispose();
        }

        /// <summary>
        ///     Attempts to allocate <paramref name="numPages" /> pages for <paramref name="pointCount" /> points.
        ///     Pages are filled in order with up to <see cref="PointsPerPage" /> points each.
        /// </summary>
        /// <param name="pointCount">The total number of points to allocate space for.</param>
        /// <param name="numPages">The number of pages to allocate (must be at least 1).</param>
        /// <param name="bufferIndex">Buffer index stored in the resulting <see cref="AllocInfo" />.</param>
        /// <param name="bounds">Bounds of the partition the pages belong to, stored for every page.</param>
        /// <param name="allocation">The allocation info if successful, an empty allocation otherwise.</param>
        /// <param name="faceCounts">
        ///     The points per face direction when they are grouped by direction in that order (solid layer), or per point
        ///     group (leaves): each page then gets the mask of those it holds (<see cref="FaceDirections.PageMask" />). Empty:
        ///     the pages keep the mask of <paramref name="bounds" />.
        /// </param>
        /// <returns>True if allocation was successful, false if not enough free pages.</returns>
        internal bool TryAllocPages(int pointCount, int numPages, int bufferIndex, in PageBounds bounds,
            out AllocInfo allocation, ReadOnlySpan<int> faceCounts = default){
            allocation = default;
            if (numPages <= 0)
                throw new ArgumentOutOfRangeException(nameof(numPages), "Must allocate at least one page.");
            if (numPages > FreePages) return false;

            // take a pooled page list only on success, a failed attempt would never return it to the pool
            allocation = new AllocInfo(bufferIndex);

            int remainingPoints = pointCount;
            for (int i = 0; i < numPages; i++){
                int pageIndex = _freePages.Dequeue();
                int pointsForPage = math.min(PointsPerPage, remainingPoints);
                allocation.AddPage(new AllocInfo.AllocPage(pageIndex, pointsForPage));
                SetPageCount(pageIndex, (uint)pointsForPage);
                PageBounds pageBounds = faceCounts.IsEmpty
                    ? bounds
                    : bounds.WithFaceMask(FaceDirections.PageMask(faceCounts, i));
                _boundsPerPage[pageIndex] = pageBounds;
                if (pageBounds.HoldsOnlyInnerLeaves) InnerLeafPages++;

                remainingPoints -= PointsPerPage;
            }

            return true;
        }

        /// <summary>
        ///     Frees all pages of the allocation. Pages that are already free are skipped, so releasing twice is a no-op.
        /// </summary>
        /// <param name="allocInfo">The allocation whose pages are released.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if a page index is outside the buffer.</exception>
        internal void Release(in AllocInfo allocInfo){
            if (allocInfo.Count == 0) return;

            for (int i = 0; i < allocInfo.Count; i++){
                int index = allocInfo.GetPage(i).PageIndex;
                ValidOrThrow(index);
                if (IsPageFree(index)) continue;

                SetPageCount(index, 0);
                if (_boundsPerPage[index].HoldsOnlyInnerLeaves) InnerLeafPages--;
                _boundsPerPage[index] = default;
                _freePages.Enqueue(index);
            }
        }

        /// <summary>Point count stored for a page (0 = free).</summary>
        internal uint GetPageCount(int index){
            ValidOrThrow(index);
            return _countsPerPage[index];
        }

        /// <summary>Bounds stored for a page (an empty box when the page is free).</summary>
        internal PageBounds GetPageBounds(int index){
            ValidOrThrow(index);
            return _boundsPerPage[index];
        }

        private bool IsPageFree(int index){
            return _countsPerPage[index] == 0;
        }

        private void SetPageCount(int index, uint count){
            TotalValidPoints -= _countsPerPage[index];
            TotalValidPoints += count;
            _countsPerPage[index] = count;
        }

        private static void ValidOrThrow(int index){
            if (index is < 0 or >= PagesPerBuffer) throw new ArgumentOutOfRangeException(nameof(index));
        }
    }
}
