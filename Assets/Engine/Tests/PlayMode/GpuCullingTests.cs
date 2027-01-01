using System;
using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Render;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using static Engine.Scripts.Utils.VoxelRenderConstants;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;
using Random = Unity.Mathematics.Random;
using FrustumPlanes = Engine.Scripts.Render.FrustumPlanes;
using RenderBuffer = Engine.Scripts.Render.RenderBuffer;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The GPU visible-page set of <c>PageCulling.compute</c> read back for random camera poses equals the C#
    ///     reference <see cref="FrustumCulling" /> on the live render buffers, with and without skipping the pages that
    ///     face away from the camera or hold only folded faces of far leaves; the draw path keeps both tests out of the shadow
    ///     list and the facing test away from orthographic cameras; the "all pages visible" fallback, the shadow list, per-camera state life-cycle and
    ///     view, the allocation rule for the draw path and a culling on/off frame-time comparison at a fixed viewpoint.
    /// </summary>
    public class GpuCullingTests{
        private const int RandomPoses = 50;
        private const int ShadowPoses = 10;
        private const uint Seed = 0x5EEDu;

        /// <summary>
        ///     Pages whose extreme corner lies within this distance of a plane may be classified differently by the
        ///     GPU (fp32 with different operation order) and are not counted as mismatches.
        /// </summary>
        private const float BorderlineMargin = 0.01f;

        private const int MinPagesForComparison = 256;
        private const int MinPagesForTiming = 512;

        /// <summary>
        ///     Draw distance for the timing comparison: at the suite's draw distance (6 chunks) the Editor is not GPU-bound
        ///     and culling on/off measure the same frame time, so the world is reloaded with this distance.
        /// </summary>
        private const int TimingDrawDistance = 10;

        private const int TimingWidth = 1280;
        private const int TimingHeight = 720;

        /// <summary>
        ///     The viewpoint is rendered this many times per frame so the voxel draw dominates the GPU frame (one
        ///     Editor frame is CPU-bound and its GPU time is mostly idle gaps, hiding the saving).
        /// </summary>
        private const int TimingCameraCount = 4;
        /// <summary>
        ///     Culling on and off are measured in interleaved rounds and compared by median frame time, so drift and
        ///     spikes from whatever else uses the GPU (other windows, the Scene view) cancel out as far as possible.
        /// </summary>
        private const int TimingRounds = 5;
        private const int FramesPerRound = 30;
        private const int WarmupFrames = 5;

        /// <summary>
        ///     If the per-round medians of one state spread wider than this fraction of the overall median, the
        ///     machine is too busy for a meaningful GPU comparison and only the page counts are asserted.
        /// </summary>
        private const double MaxRoundSpread = 0.3;

        private GameObject _cameraObject;
        private Camera _camera;
        private readonly Plane[] _planeScratch = new Plane[FrustumPlanes.Count];
        private readonly uint[] _args = new uint[CullList.ArgsCount];
        private readonly uint[] _pages = new uint[PagesPerBuffer];
        private readonly HashSet<uint> _gpuVisible = new();

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            _cameraObject = new GameObject("GpuCullingTests camera");
            _camera = _cameraObject.AddComponent<Camera>();
            _camera.enabled = false; // only a source of frustum planes; never renders
            _camera.fieldOfView = 70f;
            _camera.aspect = 16f / 9f;
            _camera.nearClipPlane = 0.3f;
            _camera.farClipPlane = 400f;
        }

        [TearDown]
        public void TearDown(){
            if (_cameraObject != null) Object.Destroy(_cameraObject);
        }

        #region helpers

        private static VoxelWorldRenderer Renderer(){
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            Assert.IsNotNull(renderer, "VoxelWorldRenderer missing in scene");
            return renderer;
        }

        private static GpuCuller Culler(VoxelWorldRenderer renderer){
            return PlayModeFixtures.GetPrivateField<GpuCuller>(renderer, "_culler");
        }

        private static RenderBufferManager[] Layers(VoxelWorldRenderer renderer){
            return PlayModeFixtures.GetPrivateField<RenderBufferManager[]>(renderer, "_layers");
        }

        private static Camera GameCamera(){
            Camera cam = Camera.main;
            if (cam != null) return cam;
            foreach (Camera c in Camera.allCameras)
                if (c.cameraType == CameraType.Game) return c;
            Assert.Fail("no game camera in the scene");
            return null;
        }

        private static int SolidPages(VoxelWorldRenderer renderer){
            int pages = 0;
            foreach (RenderBuffer buffer in Layers(renderer)[0].Buffers) pages += buffer.Pages.AllocatedPages;
            return pages;
        }

        /// <summary>Waits until the solid layer holds enough pages for a meaningful comparison.</summary>
        private static IEnumerator WaitForPages(VoxelWorldRenderer renderer, int minPages, float timeoutSeconds){
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (SolidPages(renderer) < minPages){
                if (Time.realtimeSinceStartup > deadline)
                    Assert.Fail($"only {SolidPages(renderer)} solid pages allocated after {timeoutSeconds}s");
                yield return null;
            }
        }

        private FrustumPlanes PlanesFor(float3 position, quaternion rotation){
            _camera.transform.SetPositionAndRotation(position, rotation);
            return FrustumPlanes.FromCamera(_camera, _planeScratch);
        }

        /// <summary>Random pose around the focus: anywhere in a 192 m cube, any orientation.</summary>
        private static (float3 position, quaternion rotation) RandomPose(ref Random random, float3 centre){
            float3 position = centre + random.NextFloat3(new float3(-96f, -32f, -96f), new float3(96f, 96f, 96f));
            return (position, random.NextQuaternionRotation());
        }

        /// <summary>Runs the kernel for one buffer and reads back the visible page set and the args.</summary>
        private uint CullAndReadBack(GpuCuller culler, RenderBuffer buffer, CullList list, in FrustumPlanes planes,
            float3 extrusion, bool cullingEnabled, bool cullBackFaces = false, float3 viewpoint = default, float foldedLeavesBeyond = 0f){
            culler.Cull(buffer, list, planes, extrusion, cullingEnabled, viewpoint, 0f, cullBackFaces, viewpoint,
                foldedLeavesBeyond: foldedLeavesBeyond);
            return ReadBack(list);
        }

        /// <summary>Reads back the visible page set and the args of a list the kernel has filled.</summary>
        private uint ReadBack(CullList list){
            list.Args.GetData(_args);
            uint count = _args[CullList.VisibleCountIndex];
            Assert.LessOrEqual(count, (uint)PagesPerBuffer, "visible count exceeds the page count");
            Assert.AreEqual(count * PointsPerPage * IndicesPerQuad, _args[0],
                "args[0] must be visible pages x points x indices per quad");
            Assert.AreEqual(1u, _args[1], "instance count");
            Assert.AreEqual(0u, _args[2], "start index");
            Assert.AreEqual(0u, _args[3], "base vertex");
            Assert.AreEqual(0u, _args[4], "start instance");

            _gpuVisible.Clear();
            if (count > 0){
                list.VisiblePages.GetData(_pages, 0, 0, (int)count);
                for (int i = 0; i < count; i++) _gpuVisible.Add(_pages[i]);
            }

            Assert.AreEqual(count, (uint)_gpuVisible.Count, "the visible list contains duplicate pages");
            return count;
        }

        /// <summary>Signed distance of the positive vertex to the nearest plane; near zero means borderline.</summary>
        private static float Margin(in PageBounds bounds, in FrustumPlanes planes){
            float margin = float.MaxValue;
            for (int i = 0; i < FrustumPlanes.Count; i++){
                float4 plane = planes[i];
                float3 positive = math.select(bounds.Min, bounds.Max, plane.xyz > 0f);
                margin = math.min(margin, math.dot(plane.xyz, positive) + plane.w);
            }

            return margin;
        }

        /// <summary>
        ///     Distance of the viewpoint from the nearest plane the facing test of the page's mask compares against;
        ///     near zero means borderline.
        /// </summary>
        private static float FacingMargin(in PageBounds bounds, float3 viewpoint){
            float3 behindMin = bounds.Min - FrustumCulling.BackFaceMargin - viewpoint;
            float3 behindMax = viewpoint - bounds.Max - FrustumCulling.BackFaceMargin;
            float margin = float.MaxValue;
            for (int axis = 0; axis < 3; axis++){
                if ((bounds.FaceMask >> (2 * axis) & 1u) != 0u) margin = math.min(margin, math.abs(behindMin[axis]));
                if ((bounds.FaceMask >> (2 * axis + 1) & 1u) != 0u) margin = math.min(margin, math.abs(behindMax[axis]));
            }

            return margin;
        }

        /// <summary>
        ///     Compares the GPU set with the C# reference for every page of the buffer; returns the number of
        ///     reference-visible pages. Borderline pages are reported but tolerated. With a
        ///     <paramref name="viewpoint" />, pages that face away from it are not visible either, nor those of leaves that are
        ///     folded beyond <paramref name="foldedLeavesBeyond" /> from it.
        /// </summary>
        private int CompareWithReference(RenderBuffer buffer, in FrustumPlanes planes, float3 extrusion,
            string context, float3? viewpoint = null, float foldedLeavesBeyond = 0f){
            int referenceVisible = 0;
            for (int page = 0; page < PagesPerBuffer; page++){
                bool hasPoints = buffer.Pages.CountsPerPage[page] > 0;
                PageBounds bounds = buffer.Pages.BoundsPerPage[page].Extrude(extrusion);
                bool facesAway = viewpoint.HasValue && FrustumCulling.FacesAway(bounds, viewpoint.Value);
                bool folded = viewpoint.HasValue && FrustumCulling.LeavesFolded(bounds, viewpoint.Value, foldedLeavesBeyond);
                bool expected = hasPoints && FrustumCulling.IsVisible(bounds, planes) && !facesAway && !folded;
                if (expected) referenceVisible++;
                bool actual = _gpuVisible.Contains((uint)page);
                if (expected == actual) continue;
                // At the limit of the leaves the two may round apart; LeafWindTests looks there, against the vertex shader
                if (foldedLeavesBeyond > 0f && folded != FrustumCulling.LeavesFolded(bounds, viewpoint!.Value, foldedLeavesBeyond + (folded ? 0.01f : -0.01f))) continue;

                float margin = Margin(bounds, planes);
                float facing = viewpoint.HasValue ? FacingMargin(bounds, viewpoint.Value) : float.MaxValue;
                Assert.Less(math.min(math.abs(margin), facing), BorderlineMargin,
                    $"{context}: page {page} {bounds} reference={expected} gpu={actual} (margin {margin}, facing {facing})");
            }

            return referenceVisible;
        }

        #endregion

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator GpuVisibleSet_MatchesCSharpReference_For50RandomPoses(){
            // For every buffer that draws, 50 random camera poses; the GPU set must equal the reference
            VoxelWorldRenderer renderer = Renderer();
            GpuCuller culler = Culler(renderer);
            yield return WaitForPages(renderer, MinPagesForComparison, 90f);

            Random random = new(Seed);
            float3 centre = GameCamera().transform.position;
            int comparedBuffers = 0;
            int nonTrivialPoses = 0;
            foreach (RenderBufferManager layer in Layers(renderer)){
                layer.RebuildBuffers(); // the GPU copy of counts and bounds must equal the CPU state
                foreach (RenderBuffer buffer in layer.Buffers){
                    if (!buffer.ShouldDraw) continue;
                    comparedBuffers++;
                    CullList list = new(buffer);
                    try{
                        for (int pose = 0; pose < RandomPoses; pose++){
                            (float3 position, quaternion rotation) = RandomPose(ref random, centre);
                            FrustumPlanes planes = PlanesFor(position, rotation);
                            uint gpuCount = CullAndReadBack(culler, buffer, list, planes, float3.zero, true);
                            int expected = CompareWithReference(buffer, planes, float3.zero,
                                $"{layer.LayerName}[{buffer.BufferIndex}] pose {pose}");
                            if (gpuCount > 0 && gpuCount < buffer.Pages.AllocatedPages) nonTrivialPoses++;
                            Assert.LessOrEqual(math.abs((int)gpuCount - expected), PagesPerBuffer / 64,
                                "GPU and reference counts differ by more than the borderline allowance");
                        }
                    }
                    finally{
                        list.Dispose();
                    }
                }
            }

            Assert.Greater(comparedBuffers, 0, "no render buffer had pages to cull");
            Assert.Greater(nonTrivialPoses, 0, "no pose produced a partially visible set");
            Debug.Log($"compared {comparedBuffers} buffers x {RandomPoses} poses; {nonTrivialPoses} poses partially visible");
        }

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator BackFacingPages_MatchTheFacingReference(){
            // The solid pages carry face masks; with the facing test on, the GPU set must equal the reference that
            // also drops the pages whose directions all face away from the viewpoint, and some pages must go
            VoxelWorldRenderer renderer = Renderer();
            GpuCuller culler = Culler(renderer);
            yield return WaitForPages(renderer, MinPagesForComparison, 90f);

            Random random = new(Seed + 2);
            float3 centre = GameCamera().transform.position;
            RenderBufferManager solid = Layers(renderer)[RenderLayerSolid];
            solid.RebuildBuffers();
            int maskedPages = 0, skippedPages = 0, comparedBuffers = 0;
            foreach (RenderBuffer buffer in solid.Buffers){
                if (!buffer.ShouldDraw) continue;
                comparedBuffers++;
                for (int page = 0; page < PagesPerBuffer; page++)
                    if (buffer.Pages.BoundsPerPage[page].FaceMask != 0u) maskedPages++;

                CullList list = new(buffer);
                try{
                    for (int pose = 0; pose < RandomPoses; pose++){
                        (float3 position, quaternion rotation) = RandomPose(ref random, centre);
                        FrustumPlanes planes = PlanesFor(position, rotation);
                        uint frustumOnly = CullAndReadBack(culler, buffer, list, planes, float3.zero, true);
                        uint facing = CullAndReadBack(culler, buffer, list, planes, float3.zero, true, true, position);
                        CompareWithReference(buffer, planes, float3.zero,
                            $"{solid.LayerName}[{buffer.BufferIndex}] facing pose {pose}", position);
                        Assert.LessOrEqual(facing, frustumOnly, "the facing test only removes pages");
                        skippedPages += (int)(frustumOnly - facing);
                    }
                }
                finally{
                    list.Dispose();
                }
            }

            Assert.Greater(comparedBuffers, 0, "no solid buffer had pages to cull");
            Assert.Greater(maskedPages, 0, "no solid page carries a face mask");
            Assert.Greater(skippedPages, 0, "no pose skipped a page that faces away");
            Debug.Log($"{maskedPages} masked solid pages; {skippedPages} page skips over {RandomPoses} poses per buffer");
        }

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator FoldedLeafPages_MatchTheReference_AndStayInTheShadowList(){
            // Through the real draw path, shadows on: where the leaves are far, the main list of the cut-out layer must leave
            // out the pages that hold nothing but faces between leaf blocks, and only those; the shadow list holds them all
            VoxelWorldRenderer renderer = Renderer();
            ComputeShader shader = PlayModeFixtures.GetPrivateField<ComputeShader>(Culler(renderer), "_shader");
            using GpuCuller culler = new(shader);
            RenderBufferManager leaves = Layers(renderer)[RenderLayerCutout];
            yield return WaitForInnerLeafPages(leaves);

            Random random = new(Seed + 4);
            float3 centre = MiddleOfAnInnerLeafPage(leaves);
            leaves.RebuildBuffers();
            int leftOut = 0, near = 0;
            for (int pose = 0; pose < RandomPoses; pose++){
                (float3 position, quaternion rotation) = RandomPose(ref random, centre);
                FrustumPlanes planes = PlanesFor(position, rotation);
                float3 extrusion = math.normalize(random.NextFloat3Direction()) * 50f;
                CameraCullState state = culler.BeginCamera(_camera, pose + 1);
                leaves.Draw(_camera, culler, state, new CullingParameters(true, true, extrusion));
                Assert.AreEqual(DetailLimits.Leaves, FarLeaves.FoldedBeyond, "the limit the shaders have");

                foreach (RenderBuffer buffer in leaves.Buffers){
                    if (!buffer.ShouldDraw || !state.TryGetLists(buffer, out BufferCullLists lists)) continue;
                    string context = $"{leaves.LayerName}[{buffer.BufferIndex}] pose {pose}";
                    ReadBack(lists.Main);
                    CompareWithReference(buffer, planes, float3.zero, context, position, FarLeaves.FoldedBeyond);
                    for (int page = 0; page < PagesPerBuffer; page++){
                        PageBounds bounds = buffer.Pages.BoundsPerPage[page];
                        if (!bounds.HoldsOnlyInnerLeaves || !FrustumCulling.IsVisible(bounds, planes)) continue;
                        if (_gpuVisible.Contains((uint)page)) near++;
                        else leftOut++;
                    }

                    ReadBack(lists.Shadow);
                    CompareWithReference(buffer, planes, extrusion, context + " shadow");
                }
            }

            Assert.Greater(leftOut, 0, "no pose had far leaves in view");
            Assert.Greater(near, 0, "no pose had near leaves in view");
            Debug.Log($"{leftOut} pages of folded faces left out, {near} near ones drawn, over {RandomPoses} poses");
        }

        /// <summary>
        ///     The same view drawn with and without the pages of folded faces, by the game's own renderer and shaders: nothing may
        ///     lie nearer or farther, from either side of the limit.
        /// </summary>
        [UnityTest]
        [Timeout(180000)]
        public IEnumerator FoldedLeafPages_DoNotShow(){
            VoxelWorldRenderer renderer = Renderer();
            RenderBufferManager leaves = Layers(renderer)[RenderLayerCutout];
            yield return WaitForInnerLeafPages(leaves);

            Camera camera = GameCamera();
            (Vector3 position, Quaternion rotation) before = (camera.transform.position, camera.transform.rotation);
            float3 crown = MiddleOfAnInnerLeafPage(leaves);
            using DistancePicture picture = new(640, 360);
            try{
                long with = 0, without = 0;
                for (int view = 0; view < 24; view++){
                    float3 way = math.mul(quaternion.RotateY(view * 0.9f), new float3(0f, 0.35f, 1f));
                    float3 eye = crown + math.normalize(way) * (30f + view * 6f); // 30 to 168 blocks away
                    camera.transform.SetPositionAndRotation(eye, quaternion.LookRotation(crown - eye, math.up()));
                    FarLeaves.DiagnosticDrawFolded = true;
                    float[] all = picture.Of(camera);
                    with += VisiblePages(renderer, leaves, camera);
                    FarLeaves.DiagnosticDrawFolded = false;
                    float[] left = picture.Of(camera);
                    without += VisiblePages(renderer, leaves, camera);
                    int differ = 0;
                    for (int i = 0; i < all.Length; i++) if (!all[i].Equals(left[i])) differ++;
                    Assert.AreEqual(0, differ, $"pixels with another distance, view {view} from {eye}");
                }

                Assert.Less(without, with, "no page was left out");
                Debug.Log($"{with} pages of leaves drawn in 24 views, {without} without the folded faces");
            }
            finally{
                FarLeaves.DiagnosticDrawFolded = false;
                camera.transform.SetPositionAndRotation(before.position, before.rotation);
            }
        }

        /// <summary>Pages of a layer in the main list of a camera's last picture.</summary>
        private static long VisiblePages(VoxelWorldRenderer renderer, RenderBufferManager layer, Camera camera){
            Assert.IsTrue(Culler(renderer).TryGetState(camera, out CameraCullState state));
            uint[] args = new uint[CullList.ArgsCount];
            long pages = 0;
            foreach (RenderBuffer buffer in layer.Buffers){
                if (!buffer.ShouldDraw || !state.TryGetLists(buffer, out BufferCullLists lists)) continue;
                lists.Main.Args.GetData(args);
                pages += args[CullList.VisibleCountIndex];
            }

            return pages;
        }

        private static IEnumerator WaitForInnerLeafPages(RenderBufferManager layer){
            float deadline = Time.realtimeSinceStartup + 120f;
            while (InnerLeafPages(layer) < 10 && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.GreaterOrEqual(InnerLeafPages(layer), 10, "pages with nothing but faces between leaf blocks");
        }

        private static int InnerLeafPages(RenderBufferManager layer){
            int pages = 0;
            foreach (RenderBuffer buffer in layer.Buffers) pages += buffer.Pages.InnerLeafPages;
            return pages;
        }

        private static float3 MiddleOfAnInnerLeafPage(RenderBufferManager layer){
            foreach (RenderBuffer buffer in layer.Buffers)
            foreach (PageBounds bounds in buffer.Pages.BoundsPerPage)
                if (bounds.HoldsOnlyInnerLeaves) return (bounds.Min + bounds.Max) * 0.5f;
            Assert.Fail("no page with nothing but faces between leaf blocks");
            return default;
        }

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator ShadowList_MatchesExtrudedReference(){
            // The shadow list tests the bounds extruded along the light; compared with IsVisibleExtruded
            VoxelWorldRenderer renderer = Renderer();
            GpuCuller culler = Culler(renderer);
            yield return WaitForPages(renderer, MinPagesForComparison, 90f);

            Random random = new(Seed + 1);
            float3 centre = GameCamera().transform.position;
            RenderBufferManager solid = Layers(renderer)[0];
            solid.RebuildBuffers();
            RenderBuffer buffer = solid.Buffers[0];
            CullList list = new(buffer);
            int grewByExtrusion = 0;
            try{
                for (int pose = 0; pose < ShadowPoses; pose++){
                    (float3 position, quaternion rotation) = RandomPose(ref random, centre);
                    FrustumPlanes planes = PlanesFor(position, rotation);
                    float3 extrusion = math.normalize(random.NextFloat3Direction()) * 50f;

                    uint mainCount = CullAndReadBack(culler, buffer, list, planes, float3.zero, true);
                    uint shadowCount = CullAndReadBack(culler, buffer, list, planes, extrusion, true);
                    CompareWithReference(buffer, planes, extrusion, $"shadow pose {pose}");
                    Assert.GreaterOrEqual(shadowCount, mainCount, "the extruded set must contain the main set");
                    if (shadowCount > mainCount) grewByExtrusion++;
                }
            }
            finally{
                list.Dispose();
            }

            Debug.Log($"{grewByExtrusion}/{ShadowPoses} shadow poses added pages beyond the main list");
        }

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator Draw_SkipsBackFacingPagesInTheMainList_ButNotInTheShadowList(){
            // Through the real draw path with the facing test and shadows on: the main list must match the reference
            // that drops the pages facing away from the camera, the shadow list the extruded reference without it
            VoxelWorldRenderer renderer = Renderer();
            ComputeShader shader = PlayModeFixtures.GetPrivateField<ComputeShader>(Culler(renderer), "_shader");
            using GpuCuller culler = new(shader);
            yield return WaitForPages(renderer, MinPagesForComparison, 90f);

            Random random = new(Seed + 3);
            float3 centre = GameCamera().transform.position;
            RenderBufferManager solid = Layers(renderer)[RenderLayerSolid];
            solid.RebuildBuffers();
            int skippedPages = 0, comparedBuffers = 0;
            for (int pose = 0; pose < ShadowPoses; pose++){
                (float3 position, quaternion rotation) = RandomPose(ref random, centre);
                FrustumPlanes planes = PlanesFor(position, rotation);
                float3 extrusion = math.normalize(random.NextFloat3Direction()) * 50f;
                CameraCullState state = culler.BeginCamera(_camera, pose + 1);
                Assert.IsTrue(state.CanCullBackFaces, "a perspective camera judges the facing");
                Assert.AreEqual(position, state.FacingViewpoint, "the facing is judged from the camera position");
                solid.Draw(_camera, culler, state, new CullingParameters(true, true, extrusion));

                foreach (RenderBuffer buffer in solid.Buffers){
                    if (!buffer.ShouldDraw || !state.TryGetLists(buffer, out BufferCullLists lists)) continue;
                    comparedBuffers++;
                    string context = $"{solid.LayerName}[{buffer.BufferIndex}] draw pose {pose}";
                    uint main = ReadBack(lists.Main);
                    int frustumOnly = 0;
                    for (int page = 0; page < PagesPerBuffer; page++)
                        if (buffer.Pages.CountsPerPage[page] > 0 &&
                            FrustumCulling.IsVisible(buffer.Pages.BoundsPerPage[page], planes)) frustumOnly++;
                    CompareWithReference(buffer, planes, float3.zero, context, position);
                    skippedPages += math.max(0, frustumOnly - (int)main);

                    Assert.IsTrue(lists.HasShadow, $"{context}: shadows are on, so the shadow list must exist");
                    ReadBack(lists.Shadow);
                    CompareWithReference(buffer, planes, extrusion, context + " shadow");
                }
            }

            Assert.Greater(comparedBuffers, 0, "no solid buffer was drawn");
            Assert.Greater(skippedPages, 0, "no pose skipped a page that faces away in the main list");
            Debug.Log($"{comparedBuffers} buffer draws; {skippedPages} main-list skips, none in the shadow list");
        }

        [UnityTest]
        public IEnumerator Draw_WithAnOrthographicCamera_DoesNotJudgeTheFacing(){
            // An orthographic view has no single viewpoint, so the draw path must not skip pages by facing there
            VoxelWorldRenderer renderer = Renderer();
            ComputeShader shader = PlayModeFixtures.GetPrivateField<ComputeShader>(Culler(renderer), "_shader");
            using GpuCuller culler = new(shader);
            yield return WaitForPages(renderer, MinPagesForComparison, 90f);

            RenderBufferManager solid = Layers(renderer)[RenderLayerSolid];
            solid.RebuildBuffers();
            float3 position = (float3)GameCamera().transform.position + new float3(0f, 64f, 0f);
            _camera.orthographic = true;
            _camera.orthographicSize = 96f;
            FrustumPlanes planes = PlanesFor(position, quaternion.Euler(math.radians(60f), 0f, 0f));
            CameraCullState state = culler.BeginCamera(_camera, 1);
            Assert.IsFalse(state.CanCullBackFaces, "an orthographic camera must not judge the facing");
            solid.Draw(_camera, culler, state, new CullingParameters(true, false, float3.zero));

            int masked = 0, comparedBuffers = 0;
            foreach (RenderBuffer buffer in solid.Buffers){
                if (!buffer.ShouldDraw || !state.TryGetLists(buffer, out BufferCullLists lists)) continue;
                comparedBuffers++;
                ReadBack(lists.Main);
                CompareWithReference(buffer, planes, float3.zero, $"{solid.LayerName}[{buffer.BufferIndex}] orthographic");
                for (int page = 0; page < PagesPerBuffer; page++)
                    if (buffer.Pages.BoundsPerPage[page].FaceMask != 0u && _gpuVisible.Contains((uint)page) &&
                        FrustumCulling.FacesAway(buffer.Pages.BoundsPerPage[page], position)) masked++;
            }

            Assert.Greater(comparedBuffers, 0, "no solid buffer was drawn");
            Assert.Greater(masked, 0, "no drawn page would have been skipped by a perspective camera at this spot");

            _camera.orthographic = false;
            Assert.IsTrue(culler.BeginCamera(_camera, 2).CanCullBackFaces, "the facing test follows the camera's projection");
        }

        [UnityTest]
        public IEnumerator CullingDisabled_AppendsEveryPageWithPoints(){
            // The fallback draws all valid pages, so the overlay and the image match the unculled path
            VoxelWorldRenderer renderer = Renderer();
            GpuCuller culler = Culler(renderer);
            yield return WaitForPages(renderer, 1, 90f);

            RenderBufferManager solid = Layers(renderer)[0];
            solid.RebuildBuffers();
            RenderBuffer buffer = solid.Buffers[0];
            FrustumPlanes planes = PlanesFor(new float3(0f, 10000f, 0f), quaternion.identity); // sees nothing
            CullList list = new(buffer);
            try{
                uint culled = CullAndReadBack(culler, buffer, list, planes, float3.zero, true);
                uint all = CullAndReadBack(culler, buffer, list, planes, float3.zero, false);
                Assert.AreEqual(0u, culled, "a camera far above the world should see no page");
                Assert.AreEqual((uint)buffer.Pages.AllocatedPages, all, "disabled culling must list every allocated page");
                for (int page = 0; page < PagesPerBuffer; page++)
                    Assert.AreEqual(buffer.Pages.CountsPerPage[page] > 0, _gpuVisible.Contains((uint)page), $"page {page}");
            }
            finally{
                list.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator CameraState_IsCreatedOnFirstSight_AndReleasedWhenDestroyedOrIdle(){
            // Per-camera buffers appear on the first BeginCamera and go away with the camera or after
            // MaxIdleFrames frames without a draw
            VoxelWorldRenderer renderer = Renderer();
            ComputeShader shader = PlayModeFixtures.GetPrivateField<ComputeShader>(Culler(renderer), "_shader");
            using GpuCuller culler = new(shader);
            GameObject temporary = new("GpuCullingTests temporary camera");
            Camera cam = temporary.AddComponent<Camera>();
            cam.enabled = false;

            CameraCullState state = culler.BeginCamera(cam, 100);
            Assert.AreEqual(1, culler.CameraCount);
            Assert.AreSame(state, culler.BeginCamera(cam, 101), "the state is reused per camera");

            culler.ReleaseStaleCameras(101 + GpuCuller.MaxIdleFrames);
            Assert.AreEqual(1, culler.CameraCount, "a camera seen exactly MaxIdleFrames ago is kept");
            culler.ReleaseStaleCameras(102 + GpuCuller.MaxIdleFrames);
            Assert.AreEqual(0, culler.CameraCount, "an idle camera is released");

            culler.BeginCamera(cam, 500);
            Assert.AreEqual(1, culler.CameraCount);
            Object.Destroy(temporary);
            yield return null; // destruction completes at the end of the frame
            culler.ReleaseStaleCameras(501);
            Assert.AreEqual(0, culler.CameraCount, "a destroyed camera is released");
        }

        [UnityTest]
        public IEnumerator BeginCamera_CullsEveryCameraWithItsOwnView_AndFollowsIt(){
            VoxelWorldRenderer renderer = Renderer();
            ComputeShader shader = PlayModeFixtures.GetPrivateField<ComputeShader>(Culler(renderer), "_shader");
            using GpuCuller culler = new(shader);
            GameObject sceneObject = new("GpuCullingTests scene view camera");
            Camera sceneCamera = sceneObject.AddComponent<Camera>();
            sceneCamera.enabled = false;
            sceneCamera.cameraType = CameraType.SceneView;
            sceneCamera.transform.SetPositionAndRotation(new Vector3(300f, 120f, -50f), Quaternion.Euler(45f, 180f, 0f));
            _camera.transform.SetPositionAndRotation(new Vector3(0f, 50f, 0f), Quaternion.identity);

            FrustumPlanes game = culler.BeginCamera(_camera, 1).Planes;
            FrustumPlanes scene = culler.BeginCamera(sceneCamera, 1).Planes;
            AssertPlanesOf(_camera, game, "game camera");
            AssertPlanesOf(sceneCamera, scene, "Scene view");
            Assert.AreNotEqual(game.P0, scene.P0, "the two cameras must look at different things");

            _camera.transform.SetPositionAndRotation(new Vector3(500f, 50f, 0f), Quaternion.Euler(0f, 90f, 0f));
            CameraCullState moved = culler.BeginCamera(_camera, 2);
            AssertPlanesOf(_camera, moved.Planes, "moved game camera");
            Assert.AreEqual((float3)_camera.transform.position, moved.FacingViewpoint, "the facing is judged from where the camera is now");
            Assert.AreNotEqual(game.P0, moved.Planes.P0, "the planes must follow the camera");
            AssertPlanesOf(sceneCamera, culler.BeginCamera(sceneCamera, 2).Planes, "Scene view after the game camera moved");

            Object.Destroy(sceneObject);
            yield return null;
        }

        private void AssertPlanesOf(Camera cam, in FrustumPlanes planes, string what){
            FrustumPlanes expected = FrustumPlanes.FromCamera(cam, _planeScratch);
            for (int i = 0; i < FrustumPlanes.Count; i++) Assert.AreEqual(expected[i], planes[i], $"{what}: plane {i}");
        }

        [UnityTest]
        public IEnumerator Draw_DoesNotAllocateAfterWarmUp(){
            // Allocation rule for the draw callback: culling and indirect draw submission per camera must be alloc-free
            VoxelWorldRenderer renderer = Renderer();
            yield return WaitForPages(renderer, 1, 90f);
            Camera cam = GameCamera();
            Action<ScriptableRenderContext, Camera> draw = (Action<ScriptableRenderContext, Camera>)Delegate
                .CreateDelegate(typeof(Action<ScriptableRenderContext, Camera>), renderer,
                    PlayModeFixtures.GetPrivateMethod(typeof(VoxelWorldRenderer), "Draw"));

            draw(default, cam); // warm-up: creates the camera state and its lists
            draw(default, cam);
            Assert.That(() => draw(default, cam), Is.Not.AllocatingGCMemory());
            yield return null;
        }

        [UnityTest]
        [Category(PlayModeTestTiers.Gate)]
        [Explicit(PlayModeTestTiers.GateReason)]
        [Timeout(600000)]
        public IEnumerator CullingOnVsOff_AtFixedViewpoint_ReducesVisiblePagesAndGpuTime(){
            // Performance comparison: same viewpoint, culling on and off, in a world with a larger draw
            // distance so the draw is GPU-bound. The visible page count must drop and, where FrameTimingManager
            // provides GPU times, the GPU frame time must drop too; CPU frame time is logged. The world is always
            // reloaded with the default draw distance before anything is asserted (no yield in finally).
            int originalDrawDistance = VoxelWorld.Instance.Settings.Chunk.DrawDistance;
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(TimingDrawDistance);
            VoxelWorldRenderer renderer = Renderer();
            GpuCuller culler = Culler(renderer);

            string failure = null;
            float deadline = Time.realtimeSinceStartup + 300f;
            while (!(PlayModeFixtures.SchedulerSleeping() && SolidPages(renderer) >= MinPagesForTiming)){
                if (Time.realtimeSinceStartup > deadline){
                    failure = $"the world did not reach a steady state with {MinPagesForTiming} solid pages in 300 s";
                    break;
                }

                yield return null;
            }

            // The test camera renders the game camera's view into a render texture every frame, independent of
            // whether the Editor's Game view is visible, at a fixed resolution (the Game view may not render at all
            // while the Test Runner covers it).
            // Created after the reload: the fixture's camera belonged to the unloaded scene.
            GameObject cameraObject = new("GpuCullingTests timing cameras");
            Camera[] cameras = new Camera[TimingCameraCount];
            RenderTexture target = new(TimingWidth, TimingHeight, 24);
            if (failure == null){
                Camera game = GameCamera(); // after the wait: the player (and its camera) spawns a few frames in
                for (int i = 0; i < TimingCameraCount; i++){
                    GameObject child = new($"camera {i}");
                    child.transform.SetParent(cameraObject.transform, false);
                    cameras[i] = child.AddComponent<Camera>();
                    cameras[i].CopyFrom(game);
                    cameras[i].targetTexture = target;
                    cameras[i].enabled = true;
                }

                yield return null;
                yield return null;
            }

            Camera cam = cameras[0];

            uint visibleOn = 0, visibleOff = 0, allocated = 0;
            int totalPages = 0;
            FrameTimes on = new(), off = new();
            if (failure == null){ // the cameras are copies and stand still, even if the player drifts
                try{
                    Assert.IsTrue(culler.TryGetState(cam, out CameraCullState state),
                        $"game camera '{cam.name}' has no cull state ({culler.CameraCount} cameras culled, frame {Time.frameCount})");
                    RenderBufferManager solid = Layers(renderer)[0];
                    solid.RebuildBuffers();
                    RenderBuffer buffer = solid.Buffers[0];
                    allocated = (uint)buffer.Pages.AllocatedPages; // same frame as the read-back
                    totalPages = SolidPages(renderer);
                    CullList list = new(buffer);
                    try{
                        visibleOn = CullAndReadBack(culler, buffer, list, state.Planes, float3.zero, true);
                        visibleOff = CullAndReadBack(culler, buffer, list, state.Planes, float3.zero, false);
                    }
                    finally{
                        list.Dispose();
                    }
                }
                catch (Exception e){
                    failure = e.Message;
                }
            }

            if (failure == null){
                for (int round = 0; round < TimingRounds; round++){
                    renderer.GpuCulling = true;
                    yield return MeasureRound(on);
                    renderer.GpuCulling = false;
                    yield return MeasureRound(off);
                }

                renderer.GpuCulling = true;
            }

            for (int i = 0; i < TimingCameraCount; i++){
                if (cameras[i] == null) continue;
                cameras[i].enabled = false;
                cameras[i].targetTexture = null;
            }

            Object.Destroy(cameraObject);
            target.Release();
            Object.Destroy(target);
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(originalDrawDistance); // later tests expect the suite's world
            Assert.IsNull(failure, failure);

            LogTiming("culling on", on);
            LogTiming("culling off", off);
            Debug.Log($"solid buffer 0 at the fixed viewpoint (draw distance {TimingDrawDistance}, {TimingCameraCount} cameras): {visibleOn} pages with culling on, {visibleOff} with culling off, {totalPages} solid pages in total");
            Assert.AreEqual(allocated, visibleOff);
            Assert.Less(visibleOn, visibleOff, "culling must remove pages at the benchmark viewpoint");
            if (!on.GpuAvailable || !off.GpuAvailable)
                Debug.LogWarning("FrameTimingManager gave no GPU times; only the page counts were checked");
            else if (on.RoundSpread > MaxRoundSpread || off.RoundSpread > MaxRoundSpread)
                Debug.LogWarning($"GPU frame times too unstable for a comparison (round spread on {on.RoundSpread:P0}, off {off.RoundSpread:P0}); only the page counts were checked");
            else
                Assert.Less(on.GpuMs, off.GpuMs, "GPU frame time must drop with culling on");
        }

        /// <summary>Per-frame CPU and GPU times of one state over all rounds, summarised by medians.</summary>
        private sealed class FrameTimes{
            private readonly List<double> _cpu = new();
            private readonly List<double> _gpu = new();
            private readonly List<double> _roundGpuMedians = new();

            public double CpuMs => Median(_cpu);
            public double GpuMs => Median(_gpu);
            public bool GpuAvailable => _gpu.Count > 0;
            public int Frames => _cpu.Count;

            /// <summary>Widest deviation of a round's GPU median from the overall GPU median, as a fraction.</summary>
            public double RoundSpread{
                get{
                    if (_roundGpuMedians.Count == 0) return 0;
                    double overall = GpuMs;
                    double spread = 0;
                    foreach (double m in _roundGpuMedians) spread = Math.Max(spread, Math.Abs(m - overall) / overall);
                    return spread;
                }
            }

            public void AddRound(List<double> cpu, List<double> gpu){
                _cpu.AddRange(cpu);
                _gpu.AddRange(gpu);
                if (gpu.Count > 0) _roundGpuMedians.Add(Median(gpu));
            }

            private static double Median(List<double> values){
                if (values.Count == 0) return 0;
                List<double> sorted = new(values);
                sorted.Sort();
                int mid = sorted.Count / 2;
                return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
            }
        }

        private static IEnumerator MeasureRound(FrameTimes into){
            FrameTiming[] timing = new FrameTiming[1];
            for (int i = 0; i < WarmupFrames; i++) yield return null;

            List<double> cpu = new(FramesPerRound);
            List<double> gpu = new(FramesPerRound);
            for (int i = 0; i < FramesPerRound; i++){
                yield return null;
                cpu.Add(Time.unscaledDeltaTime * 1000.0);
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, timing) == 1 && timing[0].gpuFrameTime > 0)
                    gpu.Add(timing[0].gpuFrameTime);
            }

            into.AddRound(cpu, gpu);
        }

        private static void LogTiming(string label, FrameTimes t){
            string gpu = t.GpuAvailable
                ? $"GPU {t.GpuMs:0.00} ms (round spread {t.RoundSpread:P0})"
                : "GPU timing unavailable (FrameTimingManager)";
            Debug.Log($"{label}: median CPU frame {t.CpuMs:0.00} ms, median {gpu}, {t.Frames} frames in {TimingRounds} rounds");
        }
    }
}
