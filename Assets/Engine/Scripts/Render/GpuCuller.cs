using System;
using System.Collections.Generic;
using Engine.Scripts.Utils;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelRenderConstants;
using static UnityEngine.GraphicsBuffer;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     GPU frustum culling of render pages. Owns the <c>PageCulling.compute</c> kernels, the shared
    ///     <see cref="QuadIndices" /> the culled lists are drawn with, and one <see cref="CameraCullState" /> per camera
    ///     that renders, created on first sight and released when the camera is destroyed or has not rendered for
    ///     <see cref="MaxIdleFrames" /> frames. Every draw of a <see cref="RenderBuffer" /> first runs
    ///     <see cref="Cull" /> for that buffer and camera.
    /// </summary>
    internal sealed class GpuCuller : IDisposable{
        /// <summary>Frames a camera may stay unseen before its buffers are released (about 5 s at 60 Hz).</summary>
        internal const int MaxIdleFrames = 300;

        /// <summary>Indices of <see cref="QuadIndices" />: enough for every point of a full render buffer.</summary>
        internal const int QuadIndexCount = RenderBufferSize * IndicesPerQuad;

        private static readonly int CullGroups = (PagesPerBuffer + CullThreads - 1) / CullThreads;

        private readonly ComputeShader _shader;
        private readonly int _cullKernel;
        private readonly int _argsKernel;
        private readonly Dictionary<Camera, CameraCullState> _cameras = new();
        private readonly List<Camera> _stale = new(); // reused when releasing camera states
        private readonly Plane[] _planeScratch = new Plane[FrustumPlanes.Count];
        private readonly int[] _reachedWindow = new int[3];
        private readonly Vector4[] _planeUpload = new Vector4[FrustumPlanes.Count];
        private FrustumPlanes _gamePlanes; // last unfrozen game-camera frustum, used by every camera while frozen
        private float3 _gameViewpoint; // and its position and projection, for the facing test while frozen
        private bool _gameOrthographic;
        private Matrix4x4 _gameInverseViewProjection;
        private bool _hasGamePlanes;
        private bool _isDisposed;
        private readonly GraphicsBuffer _noPartitions = new(Target.Structured, 1, sizeof(uint)); // bound where none are given

        /// <param name="pageCullingShader">The <c>PageCulling.compute</c> asset (kernels CullPages and WriteArgs).</param>
        internal GpuCuller(ComputeShader pageCullingShader){
            _shader = pageCullingShader ?? throw new ArgumentNullException(nameof(pageCullingShader));
            _cullKernel = _shader.FindKernel("CullPages");
            _argsKernel = _shader.FindKernel("WriteArgs");
            QuadIndices = CreateQuadIndices();
        }

        /// <summary>
        ///     The 32-bit index buffer every voxel layer draws with: quad q is the triangles 4q, 4q+1, 4q+2 and
        ///     4q+2, 4q+1, 4q+3, so the vertex shader runs once per corner (<see cref="VerticesPerQuad" />) and the
        ///     GPU reuses the two shared corners. Made once; the same for every buffer, camera and layer.
        /// </summary>
        internal GraphicsBuffer QuadIndices{ get; }

        /// <summary>Number of cameras that currently own culling buffers.</summary>
        internal int CameraCount => _cameras.Count;

        /// <summary>Bytes of the quad indices and the cull lists of every camera.</summary>
        internal long GpuBytes{
            get{
                long bytes = Render.GpuBytes.Of(QuadIndices) + Render.GpuBytes.Of(_noPartitions);
                foreach (KeyValuePair<Camera, CameraCullState> pair in _cameras) bytes += pair.Value.GpuBytes;
                return bytes;
            }
        }

        public void Dispose(){
            if (_isDisposed) return;
            foreach (KeyValuePair<Camera, CameraCullState> pair in _cameras) pair.Value.Dispose();
            _cameras.Clear();
            QuadIndices.Dispose();
            _noPartitions.Dispose();
            _isDisposed = true;
        }

        private static GraphicsBuffer CreateQuadIndices(){
            var buffer = new GraphicsBuffer(Target.Index, QuadIndexCount, sizeof(uint));
            var indices = new NativeArray<uint>(QuadIndexCount, Allocator.Persistent,
                NativeArrayOptions.UninitializedMemory);
            try{
                for (int q = 0, i = 0; q < RenderBufferSize; q++, i += IndicesPerQuad){
                    uint v = (uint)(q * VerticesPerQuad);
                    indices[i] = v;
                    indices[i + 1] = v + 1;
                    indices[i + 2] = v + 2;
                    indices[i + 3] = v + 2;
                    indices[i + 4] = v + 1;
                    indices[i + 5] = v + 3;
                }

                buffer.SetData(indices);
            }
            finally{
                indices.Dispose();
            }

            return buffer;
        }

        /// <summary>
        ///     Returns the state of <paramref name="cam" /> for this frame, creating it on first sight, and refreshes
        ///     its frustum planes and viewpoint unless culling is frozen. While frozen, every camera culls with
        ///     the last unfrozen frustum and viewpoint of the game camera, so the Scene view (or a detached game camera)
        ///     shows exactly the pages the game camera kept and nothing it culled.
        /// </summary>
        internal CameraCullState BeginCamera(Camera cam, bool freeze, int frame){
            if (!_cameras.TryGetValue(cam, out CameraCullState state)){
                state = new CameraCullState();
                _cameras.Add(cam, state);
            }

            state.LastUsedFrame = frame;
            if (!freeze){
                SetOwnView(state, cam);
                if (cam.cameraType == CameraType.Game){
                    _gamePlanes = state.Planes;
                    _gameViewpoint = state.FacingViewpoint;
                    _gameOrthographic = cam.orthographic;
                    _gameInverseViewProjection = (cam.projectionMatrix * cam.worldToCameraMatrix).inverse;
                    _hasGamePlanes = true;
                }
            }
            else if (_hasGamePlanes){
                state.Planes = _gamePlanes;
                state.FacingViewpoint = _gameViewpoint;
                state.CanCullBackFaces = !_gameOrthographic;
                state.HasPlanes = true;
            }
            else if (!state.HasPlanes) SetOwnView(state, cam);

            return state;
        }

        private void SetOwnView(CameraCullState state, Camera cam){
            state.Planes = FrustumPlanes.FromCamera(cam, _planeScratch);
            state.FacingViewpoint = cam.transform.position;
            // the facing test judges from one point, which an orthographic view does not have
            state.CanCullBackFaces = !cam.orthographic;
            state.HasPlanes = true;
        }

        /// <summary>
        ///     The frustum every camera uses while culling is frozen (inverse view-projection of the game
        ///     camera at its last unfrozen frame), for drawing it as a gizmo. False until a game camera has rendered.
        /// </summary>
        internal bool TryGetFrozenFrustum(out Matrix4x4 inverseViewProjection){
            inverseViewProjection = _gameInverseViewProjection;
            return _hasGamePlanes;
        }

        /// <summary>
        ///     Builds the visible page list and indirect args of <paramref name="list" /> for one render
        ///     buffer: the cull kernel appends every page with points whose (extruded) AABB touches the frustum and,
        ///     with <paramref name="cullBackFaces" />, whose face directions do not all face away from
        ///     <paramref name="facingViewpoint" />; the counter is copied into the args and the args kernel writes the
        ///     index count.
        /// </summary>
        /// <param name="buffer">Render buffer whose pages are tested.</param>
        /// <param name="list">Per-camera list and args for that buffer.</param>
        /// <param name="planes">Frustum planes of the camera.</param>
        /// <param name="extrusion">Light direction times shadow distance for the shadow list, zero otherwise.</param>
        /// <param name="cullingEnabled">False appends every page with points ("all valid pages visible").</param>
        /// <param name="cameraPosition">World position of the camera, for <paramref name="maxDistance" />.</param>
        /// <param name="maxDistance">
        ///     Pages whose bounds lie farther than this from the camera are skipped; 0 or less = no limit. Only with
        ///     <paramref name="cullingEnabled" />.
        /// </param>
        /// <param name="cullBackFaces">
        ///     Skips the pages whose face directions (<see cref="PageBounds.FaceMask" />) all face away from
        ///     <paramref name="facingViewpoint" />: the solid quads that Cull Back would drop after the vertex shader.
        ///     Only for a list drawn from that viewpoint (not the shadow list), and only with
        ///     <paramref name="cullingEnabled" />. Pages without a mask are never skipped for it.
        /// </param>
        /// <param name="facingViewpoint">The camera position the facing is judged from.</param>
        /// <param name="reached">
        ///     Skips the pages of the partitions that are not in it; the default skips none. Only for a list drawn from the
        ///     camera it was made for (not the shadow list), and only with <paramref name="cullingEnabled" />.
        /// </param>
        internal void Cull(RenderBuffer buffer, CullList list, in FrustumPlanes planes, float3 extrusion,
            bool cullingEnabled, float3 cameraPosition = default, float maxDistance = 0f, bool cullBackFaces = false,
            float3 facingViewpoint = default, in ReachedPartitions reached = default){
            using StageMarker.Scope _ = VoxelProfilerMarkers.RenderCulling.Auto();

            planes.CopyTo(_planeUpload);
            list.VisiblePages.SetCounterValue(0);

            _shader.SetBuffer(_cullKernel, CountsPerPageNameID, buffer.CountsPerPageBuffer);
            _shader.SetBuffer(_cullKernel, PageBoundsNameID, buffer.PageBoundsBuffer);
            _shader.SetBuffer(_cullKernel, VisiblePagesNameID, list.VisiblePages);
            _shader.SetVectorArray(FrustumPlanesNameID, _planeUpload);
            _shader.SetVector(ShadowExtrusionNameID, new Vector4(extrusion.x, extrusion.y, extrusion.z, 0f));
            _shader.SetInt(PagesPerBufferNameID, PagesPerBuffer);
            _shader.SetInt(PointsPerPageNameID, PointsPerPage);
            _shader.SetInt(CullingEnabledNameID, cullingEnabled ? 1 : 0);
            _shader.SetVector(CameraPositionNameID, new Vector4(cameraPosition.x, cameraPosition.y, cameraPosition.z, 0f));
            _shader.SetFloat(MaxDistanceSqNameID, maxDistance > 0f ? maxDistance * maxDistance : 0f);
            _shader.SetInt(CullBackFacesNameID, cullBackFaces ? 1 : 0);
            _shader.SetVector(FacingViewpointNameID,
                new Vector4(facingViewpoint.x, facingViewpoint.y, facingViewpoint.z, 0f));
            _shader.SetBuffer(_cullKernel, ReachedPartitionsNameID, reached.Bits ?? _noPartitions);
            _reachedWindow[0] = reached.Origin.x;
            _reachedWindow[1] = reached.Origin.y;
            _reachedWindow[2] = reached.Width;
            _shader.SetInts(ReachedWindowNameID, _reachedWindow);
            _shader.Dispatch(_cullKernel, CullGroups, 1, 1);

            GraphicsBuffer.CopyCount(list.VisiblePages, list.Args, CullList.VisibleCountOffsetBytes);

            _shader.SetBuffer(_argsKernel, ArgsBufferNameID, list.Args);
            _shader.SetInt(PointsPerPageNameID, PointsPerPage);
            _shader.Dispatch(_argsKernel, 1, 1, 1);
        }

        /// <summary>
        ///     Releases the buffers of cameras that were destroyed or have not rendered for
        ///     <see cref="MaxIdleFrames" /> frames. Call once per frame from the main thread.
        /// </summary>
        internal void ReleaseStaleCameras(int frame){
            foreach (KeyValuePair<Camera, CameraCullState> pair in _cameras){
                if (pair.Key == null || frame - pair.Value.LastUsedFrame > MaxIdleFrames) _stale.Add(pair.Key);
            }

            for (int i = 0; i < _stale.Count; i++){
                Camera cam = _stale[i];
                _cameras[cam].Dispose();
                _cameras.Remove(cam);
            }

            _stale.Clear();
        }

        /// <summary>Looks up the state of a camera without creating one (debug overlay, tests).</summary>
        internal bool TryGetState(Camera cam, out CameraCullState state){
            return _cameras.TryGetValue(cam, out state);
        }
    }

    /// <summary>
    ///     Everything one camera needs to cull and draw: its frustum planes (kept while culling is frozen)
    ///     and, per <see cref="RenderBuffer" />, a main and an optional shadow <see cref="CullList" />.
    /// </summary>
    internal sealed class CameraCullState : IDisposable{
        private readonly Dictionary<RenderBuffer, BufferCullLists> _buffers = new();

        internal FrustumPlanes Planes;
        internal bool HasPlanes;

        /// <summary>The position page facing is judged from (the game camera's while culling is frozen).</summary>
        internal float3 FacingViewpoint;

        /// <summary>False for an orthographic view, which has no single viewpoint to judge the facing from.</summary>
        internal bool CanCullBackFaces;

        /// <summary>The partitions this camera's view can come to; the default leaves nothing out.</summary>
        internal ReachedPartitions Reached;
        internal int LastUsedFrame;

        public void Dispose(){
            foreach (KeyValuePair<RenderBuffer, BufferCullLists> pair in _buffers) pair.Value.Dispose();
            _buffers.Clear();
        }

        /// <summary>The lists of <paramref name="buffer" /> for this camera, created lazily.</summary>
        internal BufferCullLists GetLists(RenderBuffer buffer){
            if (_buffers.TryGetValue(buffer, out BufferCullLists lists)) return lists;
            lists = new BufferCullLists(buffer);
            _buffers.Add(buffer, lists);
            return lists;
        }

        internal bool TryGetLists(RenderBuffer buffer, out BufferCullLists lists){
            return _buffers.TryGetValue(buffer, out lists);
        }

        /// <summary>Bytes of the cull lists of this camera.</summary>
        internal long GpuBytes{
            get{
                long bytes = 0;
                foreach (KeyValuePair<RenderBuffer, BufferCullLists> pair in _buffers) bytes += pair.Value.GpuBytes;
                return bytes;
            }
        }
    }

    /// <summary>Main-pass and shadow-pass (created on first use) lists of one buffer for one camera.</summary>
    internal sealed class BufferCullLists : IDisposable{
        private readonly RenderBuffer _buffer;
        private CullList _shadow;

        internal BufferCullLists(RenderBuffer buffer){
            _buffer = buffer;
            Main = new CullList(buffer);
        }

        internal CullList Main{ get; }

        /// <summary>Shadow list, allocated on first access.</summary>
        internal CullList Shadow => _shadow ??= new CullList(_buffer);

        internal bool HasShadow => _shadow != null;

        /// <summary>Bytes of the main and the shadow list.</summary>
        internal long GpuBytes => Main.GpuBytes + (_shadow?.GpuBytes ?? 0L);

        public void Dispose(){
            Main.Dispose();
            _shadow?.Dispose();
            _shadow = null;
        }
    }

    /// <summary>
    ///     One visible page list with its indirect args and the property block that binds both (plus the point and
    ///     count buffers of the owning <see cref="RenderBuffer" />) for the vertex shader.
    /// </summary>
    internal sealed class CullList : IDisposable{
        /// <summary>
        ///     Args layout of the indexed draw: [0] index count, [1] instance count, [2] start index, [3] base vertex,
        ///     [4] start instance, [5] visible pages.
        /// </summary>
        internal const int ArgsCount = 6;

        internal const int VisibleCountIndex = 5;
        internal const int VisibleCountOffsetBytes = VisibleCountIndex * sizeof(uint);
        private static readonly uint[] DefaultArgs = { 0u, 1u, 0u, 0u, 0u, 0u };

        private NativeArray<uint> _readback;
        private AsyncGPUReadbackRequest _pendingReadback;
        private bool _readbackPending;

        internal CullList(RenderBuffer buffer){
            VisiblePages = new GraphicsBuffer(Target.Append, PagesPerBuffer, sizeof(uint));
            Args = new GraphicsBuffer(Target.IndirectArguments, ArgsCount, sizeof(uint));
            Args.SetData(DefaultArgs);
            PropertyBlock = new MaterialPropertyBlock();
            PropertyBlock.SetBuffer(PointDataNameID, buffer.PointBuffer);
            PropertyBlock.SetBuffer(CountsPerPageNameID, buffer.CountsPerPageBuffer);
            PropertyBlock.SetBuffer(VisiblePagesNameID, VisiblePages);
        }

        internal GraphicsBuffer VisiblePages{ get; }
        internal GraphicsBuffer Args{ get; }
        internal MaterialPropertyBlock PropertyBlock{ get; }

        /// <summary>Bytes of the page list and the args.</summary>
        internal long GpuBytes => Render.GpuBytes.Of(VisiblePages) + Render.GpuBytes.Of(Args);

        /// <summary>Visible page count of the last completed read-back (debug overlay only).</summary>
        internal uint LastVisibleCount{ get; private set; }

        public void Dispose(){
            if (_readbackPending) _pendingReadback.WaitForCompletion(); // never free an array a read-back targets
            _readbackPending = false;
            VisiblePages.Dispose();
            Args.Dispose();
            if (_readback.IsCreated) _readback.Dispose();
        }

        /// <summary>
        ///     Polls the previous read-back of the args and starts a new one, so the overlay shows the visible
        ///     page count with one frame of latency. Only called while the overlay is on.
        /// </summary>
        internal void UpdateVisibleCountReadback(){
            if (_readbackPending){
                if (!_pendingReadback.done) return;
                _readbackPending = false;
                if (!_pendingReadback.hasError) LastVisibleCount = _readback[VisibleCountIndex];
            }

            if (!_readback.IsCreated) _readback = new NativeArray<uint>(ArgsCount, Allocator.Persistent);
            _pendingReadback = AsyncGPUReadback.RequestIntoNativeArray(ref _readback, Args);
            _readbackPending = true;
        }
    }
}
