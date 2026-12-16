using System;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;
using static UnityEngine.GraphicsBuffer;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     Handles copying of point data from point builders into render buffers using compute shaders.
    ///     Manages point distribution across the solid, transparent, foliage and cut-out buffer managers. The solid
    ///     points are grouped by face direction on the way (<see cref="FaceDirections" />), and their pages get the
    ///     masks of the directions they hold, so the culling can skip pages that face away from the camera.
    /// </summary>
    public class CopyPointsHandler : IDisposable{
        private readonly int _copyKernelID;
        private readonly ComputeShader _copyPoints;
        private readonly GraphicsBuffer _pageCountsBuffer;
        private readonly GraphicsBuffer _solidFaceCursors; // first slot per face direction, bumped by the copy
        private readonly uint[] _cursorUpload = new uint[FaceDirectionCount];

        // Per render layer (solid, transparent, foliage, cut-out; VoxelRenderConstants.RenderLayerCount)
        private readonly RenderBufferManager[] _managers;
        private readonly GraphicsBuffer[] _pagesBuffers;
        private readonly AllocInfo[] _allocs = new AllocInfo[RenderLayerCount];

        private static readonly int[] PointsInNameIDs =
            { SolidPointsInNameID, TransparentPointsInNameID, FoliagePointsInNameID, CutoutPointsInNameID };

        private static readonly int[] PointsCopyOutNameIDs ={
            SolidPointsCopyOutNameID, TransparentPointsCopyOutNameID, FoliagePointsCopyOutNameID,
            CutoutPointsCopyOutNameID
        };

        private static readonly int[] PagesNameIDs =
            { SolidPagesNameID, TransparentPagesNameID, FoliagePagesNameID, CutoutPagesNameID };

        // upload staging, reused per copy
        internal const int MaxPagesPerPartition = (MaxPointsPerPartition + PointsPerPage - 1) / PointsPerPage;
        private readonly uint[] _pageCounts = new uint[RenderLayerCount];
        private readonly uint2[] _pageData = new uint2[MaxPagesPerPartition];

        /// <summary>
        ///     Initializes a new instance of the CopyPointsHandler class.
        /// </summary>
        /// <param name="copyPoints">The compute shader used for copying points.</param>
        /// <param name="solidBufferManager">The render buffer manager for solid points.</param>
        /// <param name="transparentBufferManager">The render buffer manager for blended transparent points.</param>
        /// <param name="foliageBufferManager">The render buffer manager for foliage points.</param>
        /// <param name="cutoutBufferManager">The render buffer manager for the cut-out points (leaves).</param>
        public CopyPointsHandler(ComputeShader copyPoints, RenderBufferManager solidBufferManager,
            RenderBufferManager transparentBufferManager, RenderBufferManager foliageBufferManager,
            RenderBufferManager cutoutBufferManager){
            _copyPoints = copyPoints;
            _copyKernelID = copyPoints.FindKernel("CopyPoints");
            _managers = new[]{ solidBufferManager, transparentBufferManager, foliageBufferManager, cutoutBufferManager };
            _pageCountsBuffer = new GraphicsBuffer(Target.Structured, RenderLayerCount, sizeof(uint));
            _solidFaceCursors = new GraphicsBuffer(Target.Structured, FaceDirectionCount, sizeof(uint));
            _pagesBuffers = new GraphicsBuffer[RenderLayerCount];
            for (int l = 0; l < RenderLayerCount; l++)
                _pagesBuffers[l] = new GraphicsBuffer(Target.Structured, PagesPerBuffer, Marshal.SizeOf<uint2>());
        }

        /// <summary>
        ///     Releases all GPU resources held by this handler.
        /// </summary>
        public void Dispose(){
            _pageCountsBuffer?.Dispose();
            _solidFaceCursors?.Dispose();
            if (_pagesBuffers == null) return;
            foreach (GraphicsBuffer buffer in _pagesBuffers) buffer?.Dispose();
        }

        /// <summary>
        ///     Copies point data from the point builder into the respective render buffers.
        /// </summary>
        /// <param name="pointBuilderHandler">The point builder handler containing built points.</param>
        /// <param name="partition">The partition coordinates for the data.</param>
        /// <param name="counts">Point counts per render layer: solid, transparent, foliage, cut-out.</param>
        internal void CopyJob(PointBuilderHandler pointBuilderHandler, int3 partition, int[] counts){
            // Empty when the build's face counts did not add up: the solid points then keep their order, unmasked
            ReadOnlySpan<int> solidFaces = pointBuilderHandler.SolidFaceCounts;
            int maxPageCount = 0;
            for (int l = 0; l < RenderLayerCount; l++){
                _allocs[l] = _managers[l].AllocBufferSpace(partition, counts[l],
                    l == RenderLayerSolid ? solidFaces : ReadOnlySpan<int>.Empty);
                _pageCounts[l] = (uint)_allocs[l].Count;
                maxPageCount = math.max(maxPageCount, _allocs[l].Count);
            }

            _pageCountsBuffer.SetData(_pageCounts);
            _copyPoints.SetBuffer(_copyKernelID, PageCountsNameID, _pageCountsBuffer);
            for (int l = 0; l < RenderLayerCount; l++) SetLayerBuffers(l, PointsOf(pointBuilderHandler, l), _allocs[l]);

            bool sortSolid = !solidFaces.IsEmpty && _allocs[RenderLayerSolid].Count > 0;
            if (sortSolid){
                uint start = 0;
                for (int d = 0; d < FaceDirectionCount; d++){
                    _cursorUpload[d] = start;
                    start += (uint)solidFaces[d];
                }

                _solidFaceCursors.SetData(_cursorUpload);
            }

            _copyPoints.SetBuffer(_copyKernelID, SolidFaceCursorsNameID, _solidFaceCursors);
            _copyPoints.SetBuffer(_copyKernelID, QuadBufferNameID, pointBuilderHandler.QuadBuffer);
            _copyPoints.SetInt(SortSolidByFaceNameID, sortSolid ? 1 : 0);

            Dispatch(_copyPoints, _copyKernelID, maxPageCount);
        }

        /// <summary>
        ///     Dispatches the CopyPoints kernel for up to <paramref name="maxPageCount" /> pages per layer: one group
        ///     of <see cref="CopyPointsThreads" /> threads per page (x) and render layer (y).
        /// </summary>
        internal static void Dispatch(ComputeShader copyPoints, int kernel, int maxPageCount){
            if (maxPageCount <= 0) return;
            copyPoints.Dispatch(kernel, maxPageCount, RenderLayerCount, 1);
        }

        private static GraphicsBuffer PointsOf(PointBuilderHandler handler, int layer){
            return layer switch{
                0 => handler.SolidPointsOut,
                1 => handler.TransparentPointsOut,
                2 => handler.FoliagePointsOut,
                _ => handler.CutoutPointsOut
            };
        }

        private void SetLayerBuffers(int layer, GraphicsBuffer pointsIn, AllocInfo alloc){
            _copyPoints.SetBuffer(_copyKernelID, PointsInNameIDs[layer], pointsIn);
            _copyPoints.SetBuffer(_copyKernelID, PointsCopyOutNameIDs[layer], GetTargetBuffer(_managers[layer], alloc));
            _copyPoints.SetBuffer(_copyKernelID, PagesNameIDs[layer], _pagesBuffers[layer]);
            if (alloc.Count <= 0) return;
            int count = alloc.CopyIndexAndCount(_pageData);
            _pagesBuffers[layer].SetData(_pageData, 0, 0, count);
        }

        /// <summary>Bytes of the page and count buffers of the copy pass.</summary>
        internal long GpuBytes{
            get{
                long bytes = Render.GpuBytes.Of(_pageCountsBuffer) + Render.GpuBytes.Of(_solidFaceCursors);
                foreach (GraphicsBuffer buffer in _pagesBuffers) bytes += Render.GpuBytes.Of(buffer);
                return bytes;
            }
        }

        private GraphicsBuffer GetTargetBuffer(RenderBufferManager bufferManager, AllocInfo allocInfo){
            int bufferIndex = allocInfo.Count > 0 ? allocInfo.BufferIndex : 0;
            return bufferManager.GetBuffer(bufferIndex);
        }
    }
}
