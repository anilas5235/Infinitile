using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelRenderConstants;
using static UnityEngine.GraphicsBuffer;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     Manages a single render buffer for storing and rendering voxel point data.
    ///     Page bookkeeping lives in <see cref="PageAllocator" />; this class owns the GPU side: the point buffer plus
    ///     the per-page count and bounds buffers the culling kernel reads. The visible page lists and indirect args are
    ///     per camera and live in <see cref="CameraCullState" />.
    /// </summary>
    internal class RenderBuffer : IDisposable{
        /// <summary>
        ///     The bounds of every draw for a camera at <paramref name="eye" />. Points are already in world space, so they
        ///     only have to be large enough to never cull; they go with the camera, as the world has no edge. Every
        ///     layer has the same bounds, round the camera, so to URP the liquids are the nearest of their queue and come last in
        ///     it: whatever has to lie over a liquid needs a later queue (MeshAndRenderPipeline.md, "Drawing order").
        /// </summary>
        internal static Bounds DrawBoundsAt(Vector3 eye){
            return new Bounds(eye, Vector3.one * 100000);
        }

        private readonly PageAllocator _pages;
        private bool _shouldDraw;

        private bool _stateBufferDirty;

        /// <summary>
        ///     Initializes a new instance of the RenderBuffer class.
        /// </summary>
        /// <param name="bufferIndex">The index of this buffer.</param>
        public RenderBuffer(int bufferIndex){
            BufferIndex = bufferIndex;
            _pages = new PageAllocator(Allocator.Domain);
            try{
                PointBuffer = Render.GpuBytes.Made(new GraphicsBuffer(Target.Structured, RenderBufferSize, Marshal.SizeOf<Vertex>()), "voxel points");
                CountsPerPageBuffer = Render.GpuBytes.Made(new GraphicsBuffer(Target.Structured, PagesPerBuffer, sizeof(uint)), "page counts");
                PageBoundsBuffer = Render.GpuBytes.Made(new GraphicsBuffer(Target.Structured, PagesPerBuffer, Marshal.SizeOf<PageBounds>()), "page boxes");
            }
            catch{
                Dispose();
                throw;
            }
        }

        /// <summary>
        ///     Gets the GPU buffer containing vertex/point data.
        /// </summary>
        public GraphicsBuffer PointBuffer{ get; }

        /// <summary>Points per page on the GPU (0 = free page); read by the culling kernel and the vertex shader.</summary>
        internal GraphicsBuffer CountsPerPageBuffer{ get; }

        /// <summary>World-space AABB per page on the GPU; read by the culling kernel.</summary>
        internal GraphicsBuffer PageBoundsBuffer{ get; }

        /// <summary>Bytes of the point, count and bounds buffers.</summary>
        internal long GpuBytes => Render.GpuBytes.Of(PointBuffer) + Render.GpuBytes.Of(CountsPerPageBuffer) +
                                  Render.GpuBytes.Of(PageBoundsBuffer);

        /// <summary>CPU-side page state (counts and bounds), the reference for the GPU copies.</summary>
        internal PageAllocator Pages => _pages;

        /// <summary>
        ///     Gets the number of free pages available in this buffer.
        /// </summary>
        public int FreePages => _pages.FreePages;

        /// <summary>
        ///     Gets the index of this buffer within the buffer manager.
        /// </summary>
        public int BufferIndex{ get; }

        /// <summary>True while the buffer holds at least one allocated page.</summary>
        internal bool ShouldDraw => _shouldDraw;

        /// <summary>
        ///     Releases all GPU resources held by this buffer.
        /// </summary>
        public void Dispose(){
            PointBuffer?.Dispose();
            CountsPerPageBuffer?.Dispose();
            PageBoundsBuffer?.Dispose();
            _pages.Dispose();
        }

        /// <summary>
        ///     Attempts to allocate pages in this buffer for the given point count.
        /// </summary>
        /// <param name="pointCount">The total number of points to allocate space for.</param>
        /// <param name="numPages">The number of pages to allocate.</param>
        /// <param name="bounds">Bounds of the partition the points belong to.</param>
        /// <param name="allocation">The allocation info if successful, default otherwise.</param>
        /// <param name="faceCounts">Points per face direction or group of leaves, in that order (solid, cut-out layer); empty otherwise.</param>
        /// <returns>True if allocation was successful, false if not enough free pages.</returns>
        public bool TryAllocPages(int pointCount, int numPages, in PageBounds bounds, out AllocInfo allocation,
            ReadOnlySpan<int> faceCounts = default){
            if (!_pages.TryAllocPages(pointCount, numPages, BufferIndex, bounds, out allocation, faceCounts))
                return false;

            _stateBufferDirty = true;
            if (!_shouldDraw) _shouldDraw = true;
            return true;
        }

        /// <summary>
        ///     Clears all pages specified in the allocation, freeing them for reuse.
        /// </summary>
        /// <param name="allocInfo">The allocation info containing pages to clear.</param>
        public void ClearPage(in AllocInfo allocInfo){
            if (allocInfo.Count == 0) return;

            _pages.Release(allocInfo);

            _stateBufferDirty = true;
            if (_shouldDraw && _pages.IsEmpty) _shouldDraw = false;
        }

        /// <summary>
        ///     Culls this buffer's pages for <paramref name="cam" /> and draws the visible ones with indexed indirect
        ///     rendering through the culler's shared <see cref="GpuCuller.QuadIndices" />. With shadows on, a second
        ///     list of pages whose extruded bounds reach the frustum is drawn as shadow casters only; that list keeps
        ///     the pages that face away from the camera, the light sees them, and every page of leaves.
        /// </summary>
        /// <param name="materials">
        ///     The materials to draw the visible pages with, in order; the first also draws the shadow casters.
        /// </param>
        /// <param name="cam">The camera to render with.</param>
        /// <param name="culler">The culler that dispatches the kernels.</param>
        /// <param name="state">The camera's culling state (planes and per-buffer lists).</param>
        /// <param name="parameters">Culling switches and the shadow extrusion for this frame.</param>
        /// <param name="skipMaterials">Bit i set: <paramref name="materials" />[i] is not drawn (diagnostics).</param>
        /// <param name="maxDistance">Pages farther from the camera are not drawn; 0 = no limit.</param>
        public void Draw(IReadOnlyList<Material> materials, Camera cam, GpuCuller culler, CameraCullState state,
            in CullingParameters parameters, int skipMaterials = 0, float maxDistance = 0f){
            if (!_shouldDraw) return;

            BufferCullLists lists = state.GetLists(this);
            Vector3 eye = cam.transform.position;
            Bounds bounds = DrawBoundsAt(eye);

            culler.Cull(this, lists.Main, state.Planes, float3.zero, parameters.CullingEnabled,
                eye, maxDistance, parameters.CullBackFaces && state.CanCullBackFaces,
                state.FacingViewpoint, state.Reached, FarLeaves.FoldedBeyond);
            // the main pass does not cast shadows, but still receives them when they are on
            for (int i = 0; i < materials.Count; i++)
                if ((skipMaterials & (1 << i)) == 0)
                    Graphics.DrawProceduralIndirect(materials[i], bounds, MeshTopology.Triangles,
                        culler.QuadIndices, lists.Main.Args, 0, cam, lists.Main.PropertyBlock, ShadowCastingMode.Off,
                        parameters.Shadows);

            if (!parameters.Shadows) return;
            culler.Cull(this, lists.Shadow, state.Planes, parameters.ShadowExtrusion, parameters.CullingEnabled);
            Graphics.DrawProceduralIndirect(materials[0], bounds, MeshTopology.Triangles, culler.QuadIndices,
                lists.Shadow.Args, 0, cam, lists.Shadow.PropertyBlock, ShadowCastingMode.ShadowsOnly, true);
        }

        /// <summary>
        ///     Uploads the page counts and bounds to the GPU if the page state has changed. The visible page lists
        ///     are rebuilt per camera and frame by the culling kernel, so nothing else is derived here.
        /// </summary>
        public void RebuildBuffers(){
            if (!_stateBufferDirty) return;

            CountsPerPageBuffer.SetData(_pages.CountsPerPage);
            PageBoundsBuffer.SetData(_pages.BoundsPerPage);

            _stateBufferDirty = false;
        }
    }

    /// <summary>Per-frame culling switches handed from <see cref="VoxelWorldRenderer" /> to every buffer draw.</summary>
    internal readonly struct CullingParameters{
        /// <summary>False draws every page with points.</summary>
        public readonly bool CullingEnabled;

        /// <summary>True adds the shadow-caster draw with the extruded list.</summary>
        public readonly bool Shadows;

        /// <summary>Main light direction times shadow distance.</summary>
        public readonly float3 ShadowExtrusion;

        /// <summary>
        ///     True skips the pages of the main list whose face directions all face away from the camera (solid layer;
        ///     the other layers' pages carry no face mask). The image must not change.
        /// </summary>
        public readonly bool CullBackFaces;

        public CullingParameters(bool cullingEnabled, bool shadows, float3 shadowExtrusion, bool cullBackFaces = true){
            CullingEnabled = cullingEnabled;
            Shadows = shadows;
            ShadowExtrusion = shadowExtrusion;
            CullBackFaces = cullBackFaces;
        }
    }
}
