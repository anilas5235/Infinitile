using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Engine.Scripts.Data;
using Engine.Scripts.Render;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelConstants;
using static Engine.Scripts.Utils.VoxelRenderConstants;
using FrustumPlanes = Engine.Scripts.Render.FrustumPlanes;
using RenderBuffer = Engine.Scripts.Render.RenderBuffer;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Leaf blocks in the wind (<see cref="VoxelWind" />): which corners the point builder holds still, that all faces that
    ///     meet in a corner move alike (the shader's own function, run by PlantWindProbe.compute), how far they go, and that an
    ///     edit rebuilds every partition whose leaves it changes.
    /// </summary>
    [Category(TestAreas.Wind)]
    public class LeafWindTests : PlantEditFixture{
        // Four chunks and two partitions of each meet here
        private static readonly int3 Middle = new(ChunkWidth, 2 * PartitionHeight, ChunkDepth);

        private ushort[] _leaves;
        private ChunkIntervalStore _store;
        private PointBuilderHandler _handler;
        private Dictionary<int2, IntervalRange> _voxels, _lights;
        private IntervalRange _air, _light;
        private int[] _counts; // of the last build

        [SetUp]
        public void SetUpBuilder(){
            _manager.IsLeaves = _registry.IsLeaves;
            _leaves = Enumerable.Range(1, _registry.GetVoxelGenData().VoxelRenderDefs.Length - 1).Select(i => (ushort)i).Where(_registry.IsLeaves).ToArray();
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Engine/Shaders/Urp/ComputeShaders/PointBuilder.compute");
            _store = new ChunkIntervalStore(64, 32, shader);
            _handler = new PointBuilderHandler(shader, _registry.VoxelRenderDefBuffer, _registry.QuadTexPairBuffer, _registry.QuadBuffer);
            _air = _light = default;
            UploadWhole(ref _air, 0);
            UploadWhole(ref _light, 0xF000);
            _voxels = new Dictionary<int2, IntervalRange>();
            _lights = new Dictionary<int2, IntervalRange>();
            for (int x = -1; x <= 2; x++)
            for (int z = -1; z <= 2; z++){
                _voxels[new int2(x, z)] = IsLoaded(new int2(x, z)) ? default : _air;
                _lights[new int2(x, z)] = _light;
            }
        }

        [TearDown]
        public void TearDownBuilder(){
            _handler?.Dispose();
            _store?.Dispose();
            _handler = null;
            _store = null;
        }

        // ── Which corners stand still ────────────────────────────────────────

        /// <summary>
        ///     A crown of all leaf blocks with holes, wood, ground, water, snow and plants in it, over the borders of chunks and
        ///     partitions: a corner of a leaf face stands still exactly when one of the eight cells round it holds anything but
        ///     air and leaves, whichever face and partition it belongs to. So all faces that meet in a corner go the same way,
        ///     and those towards wood or water stay where their neighbours' faces are.
        /// </summary>
        [TestCase(1u)]
        [TestCase(2u)]
        public void CornersThatTouchAnythingElse_StandStill_AndAllFacesAgree(uint seed){
            ushort[] others = new[]{ "LogOak", "Stone", "Water", "Glass", "Flowers", "HangingMoss", "Vines", "SnowLayer" }.Select(Id).ToArray();
            Unity.Mathematics.Random random = new(seed);
            Fill(6, _ => {
                float r = random.NextFloat();
                return r < 0.55f ? _leaves[random.NextInt(_leaves.Length)] : r < 0.92f ? (ushort)0 : others[random.NextInt(others.Length)];
            });

            List<LeafPlace> places = new();
            Dictionary<int3, List<int>> meeting = new();
            Dictionary<int3, bool> touches = new();
            HashSet<int3> partitions = new();
            foreach (int3 partition in Partitions())
            foreach (Point p in Leaves(partition)){
                partitions.Add(partition);
                Assert.IsTrue(p.Cutout);
                for (uint c = 0; c < 4; c++){
                    float3 rest = p.Position + Corner(p, c);
                    int3 at = (int3)math.round(rest);
                    if (!rest.Equals(at)) Assert.Fail($"leaf blocks are full cubes on the grid, not at {rest}");
                    if (!touches.TryGetValue(at, out bool still)) touches[at] = still = TouchesAnythingElse(at);
                    if (still != p.IsStill(c)) Assert.Fail($"corner at {at} of the leaf in {p.Position}: still {p.IsStill(c)}, touches something {still}");
                    if (!meeting.TryGetValue(at, out List<int> faces)) meeting[at] = faces = new List<int>();
                    faces.Add(places.Count);
                    places.Add(new LeafPlace{ Rest = rest, Corner = c, Still = p.Still, Sky = (uint)(places.Count % 16) });
                }
            }

            Assert.AreEqual(8, partitions.Count, "leaves in all of them");
            int held = 0, moving = 0;
            for (int t = 0; t < 5; t++){
                float4[] sways = Probe(places, 3.0 + t * 2.7, Middle);
                foreach ((int3 at, List<int> faces) in meeting){
                    float3 sway = sways[faces[0]].xyz;
                    foreach (int i in faces)
                        if (!sway.Equals(sways[i].xyz)) Assert.Fail($"the faces that meet at {at} go {sway} and {sways[i].xyz}");
                    if (touches[at]){
                        if (!sway.Equals(float3.zero)) Assert.Fail($"the corner at {at} moves");
                        held++;
                    }
                    else if (math.length(sway) > 0.001f) moving++;
                }
            }

            TestContext.WriteLine($"{places.Count / 4} faces, {meeting.Count} corners; {held / 5} stand still, {moving / 5} move");
            Assert.Greater(held, 1000);
            Assert.Greater(moving, 1000);
        }

        /// <summary>Every leaf block of the registry moves when it stands free, and there are no others.</summary>
        [Test]
        public void EveryLeafBlock_MovesWhenItStandsFree(){
            Assert.GreaterOrEqual(_leaves.Length, 13);
            int3 cell = Middle + new int3(5, 9, 5);
            foreach (ushort leaf in _leaves){
                _manager.SetVoxel(leaf, cell);
                Point[] points = Leaves(new int3(1, 2, 1));
                Assert.AreEqual(6, points.Length, $"voxel {leaf}");
                Assert.IsTrue(points.All(p => p.Still == 0u), $"voxel {leaf}");
            }

            Set(cell + Down, "LogOak");
            Point[] onWood = Leaves(new int3(1, 2, 1));
            Assert.AreEqual(5, onWood.Length, "the log hides the face below");
            foreach (Point p in onWood)
                for (uint c = 0; c < 4; c++)
                    Assert.AreEqual((p.Position + Corner(p, c)).y < cell.y + 0.5f, p.IsStill(c), "only the upper corners move");
        }

        /// <summary>
        ///     The frame round a targeted leaf block goes with it: its eight corners take the same way as the block's own faces
        ///     there, through the outline shader's own function. Round any other voxel, and with the wind off, it stands still.
        /// </summary>
        [Test]
        public void TheOutlineOfALeafBlock_GoesWithItsCorners(){
            ushort[] others ={ Id("LogOak"), Id("Water"), Id("Flowers"), Id("SnowLayer") };
            Unity.Mathematics.Random random = new(7);
            Fill(3, _ => {
                float r = random.NextFloat();
                return r < 0.5f ? _leaves[random.NextInt(_leaves.Length)] : r < 0.95f ? (ushort)0 : others[random.NextInt(others.Length)];
            });

            List<LeafPlace> faces = new(), outline = new();
            foreach (int3 partition in Partitions())
            foreach (Point p in Leaves(partition)){
                int3 cell = (int3)math.floor(p.Position + 0.5f);
                uint still = _manager.StillCorners(cell);
                for (uint c = 0; c < 4; c++){
                    float3 rest = p.Position + Corner(p, c), box = rest - cell;
                    uint corner = (uint)math.csum((int3)math.round(box) * new int3(1, 2, 4));
                    Assert.AreEqual(p.IsStill(c), (still >> (int)corner & 1u) != 0u, $"corner {corner} of the leaf at {cell}");
                    faces.Add(new LeafPlace{ Rest = rest, Corner = c, Still = p.Still });
                    outline.Add(new LeafPlace{ Rest = rest + 0.002f * (2f * box - 1f), Corner = corner, Still = still });
                }
            }

            float most = 0f;
            for (int t = 0; t < 5; t++){
                float4[] block = Probe(faces, 3.0 + t * 2.7, Middle), frame = Probe(outline, 3.0 + t * 2.7, Middle, "ProbeOutline");
                for (int i = 0; i < block.Length; i++){
                    if (math.distance(block[i].xyz, frame[i].xyz) > 1e-5f) Assert.Fail($"at {faces[i].Rest} the block goes {block[i].xyz}, its frame {frame[i].xyz}");
                    most = math.max(most, math.length(frame[i].xyz));
                }
            }

            Assert.Greater(most, 0.02f, "it moves");
            Set(Middle, "Stone");
            Assert.AreEqual(0xFFu, _manager.StillCorners(Middle), "no leaves");
            Assert.AreEqual(0xFFu, _manager.StillCorners(new int3(-5000, 100, 0)), "nothing loaded there");
            bool on = VoxelWind.On;
            try{
                VoxelWind.On = false;
                Assert.IsTrue(Probe(outline, 5.0, Middle, "ProbeOutline").All(s => s.xyz.Equals(float3.zero)), "off");
            }
            finally{
                VoxelWind.On = on;
            }
        }

        // ── How far ──────────────────────────────────────────────────────────

        /// <summary>
        ///     Never further than the page boxes and the view have room for, sideways only, the same in every light, and not at
        ///     all far away or switched off.
        /// </summary>
        [Test]
        public void Corners_GoALittleWay(){
            Unity.Mathematics.Random random = new(5);
            List<LeafPlace> places = new();
            for (int i = 0; i < 4000; i++){
                float3 rest = random.NextInt3(new int3(-24, 100, -24), new int3(24, 148, 24)) + new int3(4000, 0, -7000);
                foreach (uint sky in new[]{ 0u, 15u }) places.Add(new LeafPlace{ Rest = rest, Corner = (uint)i % 4u, Still = 0xFu & ~(1u << i % 4), Sky = sky });
            }

            float3 camera = new(4000f, 124f, -7000f), most = 0f;
            for (int t = 0; t < 40; t++){
                float4[] sways = Probe(places, 500.0 + t * 0.83, camera);
                for (int i = 0; i < sways.Length; i += 2){
                    most = math.max(most, math.abs(sways[i].xyz));
                    if (!sways[i].xyz.Equals(sways[i + 1].xyz)) Assert.Fail($"{places[i].Rest} goes {sways[i + 1].xyz} under the sky and {sways[i].xyz} in the dark");
                }
            }

            TestContext.WriteLine($"largest shift {most}");
            Assert.LessOrEqual(math.cmax(most), LeafSwayMax);
            Assert.Greater(math.cmin(most.xz), 0.025f);
            Assert.AreEqual(0f, most.y, "sideways only");
            Assert.Less(LeafSwayMax, PlantOffsetMax, "the page boxes");
            Assert.Less(LeafSwayMax, ViewWalkKernel.FrustumMargin, "the walk through the view");

            Assert.IsTrue(Probe(places, 5.0, camera + new float3(0f, DetailLimits.Leaves + 25f, 0f)).All(s => s.xyz.Equals(float3.zero)), "far away");
            bool on = VoxelWind.On;
            try{
                VoxelWind.On = false;
                Assert.IsTrue(Probe(places, 5.0, camera).All(s => s.xyz.Equals(float3.zero)), "off");
            }
            finally{
                VoxelWind.On = on;
            }
        }

        /// <summary>
        ///     Leaves move up to two chunks from the camera: in full near it, less and less over the last blocks, without a step,
        ///     and not at all from the limit on.
        /// </summary>
        [Test]
        public void TheMovement_FadesOutWithoutAStep(){
            Assert.AreEqual(2 * ChunkWidth, DetailLimits.Shipped(Detail.Leaves));
            Assert.AreEqual(DetailLimits.Shipped(Detail.Leaves), DetailLimits.Leaves, "nothing left it changed");
            Unity.Mathematics.Random random = new(11);
            List<LeafPlace> places = new();
            for (int i = 0; i < 64; i++) places.Add(new LeafPlace{ Rest = Middle + random.NextInt3(-30, 30) });
            float3 rest = places[0].Rest, to = math.normalize(new float3(3f, 1f, -2f));
            double time = Enumerable.Range(0, 40).Select(i => 3.0 + i * 0.7).First(t => math.length(Probe(places, t, rest)[0].xyz) > 0.015f);
            float full = math.length(Probe(places, time, rest)[0].xyz), last = full, step = 0.5f;
            for (float d = 0f; d <= 100f; d += step){
                float4[] sways = Probe(places, time, rest + to * d);
                float way = math.length(sways[0].xyz);
                float expected = full * math.saturate((DetailLimits.Leaves - d) / (DetailLimits.LeavesFade * DetailLimits.Leaves));
                Assert.AreEqual(expected, way, 1e-5f, $"{d} blocks away");
                Assert.LessOrEqual(math.abs(way - last), full * 1.01f * step / (DetailLimits.LeavesFade * DetailLimits.Leaves) + 1e-5f, $"a step {d} blocks away");
                last = way;
                for (int i = 0; i < places.Count; i++)
                    if (math.distance(places[i].Rest, rest + to * d) > DetailLimits.Leaves + 0.01f && !sways[i].xyz.Equals(float3.zero))
                        Assert.Fail($"{places[i].Rest} moves beyond the limit, camera {rest + to * d}");
            }
        }

        // ── Far leaves ───────────────────────────────────────────────────────

        /// <summary>
        ///     Marked for far leaves is exactly the face between two leaf blocks of one partition. The one between two partitions
        ///     stays, and so does every face towards air, water, wood or a plant, or far leaves would have gaps.
        /// </summary>
        [Test]
        public void OnlyFacesBetweenLeavesOfOnePartition_AreMarkedInner(){
            ushort[] others ={ Id("LogOak"), Id("Water"), Id("Glass"), Id("Flowers"), Id("SnowLayer") };
            Unity.Mathematics.Random random = new(13);
            Fill(6, _ => {
                float r = random.NextFloat();
                return r < 0.7f ? _leaves[random.NextInt(_leaves.Length)] : r < 0.85f ? (ushort)0 : others[random.NextInt(others.Length)];
            });

            int inner = 0, border = 0, open = 0;
            foreach (int3 partition in Partitions())
            foreach (Point p in Leaves(partition)){
                int3 cell = (int3)math.floor(p.Position + 0.5f), behind = cell + (int3)math.round(_registry.QuadArray[p.Quad].normal);
                bool leaves = _registry.IsLeaves(_manager.GetVoxel(behind)), same = PartitionOf(behind).Equals(partition);
                if (p.Inner != (leaves && same)) Assert.Fail($"the face of {cell} towards {behind}: marked {p.Inner}, leaves there {leaves}, same partition {same}");
                if (!leaves) open++;
                else if (same) inner++;
                else border++;
            }

            TestContext.WriteLine($"{inner} between leaves, {border} of them on a border, {open} open");
            Assert.Greater(math.min(inner, math.min(border, open)), 100);
        }

        /// <summary>
        ///     Leaves turn far a partition at a time, once its whole box lies beyond the limit. Nothing on or in a far partition
        ///     moves any more, so its border fits the near one's. The wind switch has no say in it.
        /// </summary>
        [TestCase(64f)]
        [TestCase(96f)]
        public void APartition_IsFarAsAWhole_AndStillByThen(float limit){
            bool on = VoxelWind.On;
            DetailLimits.Set(Detail.Leaves, limit);
            try{
                Unity.Mathematics.Random random = new((uint)limit);
                int far = 0, near = 0;
                for (int round = 0; round < 40; round++){
                    float3 camera = random.NextFloat3(new float3(-200f, 40f, -200f), new float3(200f, 300f, 200f));
                    List<LeafPlace> blocks = new(), corners = new();
                    for (int i = 0; i < 300; i++){
                        int3 block = (int3)math.floor(camera + random.NextFloat3Direction() * random.NextFloat(limit * 0.8f, limit + 60f));
                        blocks.Add(new LeafPlace{ Rest = block });
                        corners.Add(new LeafPlace{ Rest = block + random.NextInt3(0, 2) });
                    }

                    VoxelWind.On = round % 2 == 0;
                    float4[] isFar = Probe(blocks, 9.0 + round, camera, "ProbeFar"), sways = Probe(corners, 9.0 + round, camera);
                    for (int i = 0; i < blocks.Count; i++){
                        float3 low = math.floor(blocks[i].Rest / PartitionSize) * PartitionSize;
                        float away = math.distance(camera, math.clamp(camera, low, low + PartitionSize));
                        if (math.abs(away - limit) < 0.01f) continue;
                        if (isFar[i].x > 0.5f != away > limit) Assert.Fail($"{blocks[i].Rest}, box {away} from the camera: far {isFar[i].x}");
                        if (away > limit && !sways[i].xyz.Equals(float3.zero)) Assert.Fail($"{corners[i].Rest} moves, {away} away");
                        if (away > limit) far++;
                        else near++;
                    }

                    FarLeaves.Closed = false;
                    Assert.IsTrue(Probe(blocks, 9.0, camera, "ProbeFar").All(s => s.x == 0f), "off");
                    FarLeaves.Closed = true;
                }

                Assert.Greater(math.min(far, near), 1000);
            }
            finally{
                VoxelWind.On = on;
                DetailLimits.Reset();
                FarLeaves.Closed = true;
            }
        }

        /// <summary>
        ///     The copy into the render pages puts the faces between leaf blocks behind all others of their partition: not a point
        ///     is lost or doubled, a page says truly what it holds, and at most one per partition holds both.
        /// </summary>
        [Test]
        public void TheCopy_PutsInnerFacesInPagesOfTheirOwn_AndKeepsEveryPoint(){
            Unity.Mathematics.Random random = new(17);
            Fill(12, _ => random.NextFloat() < 0.7f ? _leaves[random.NextInt(_leaves.Length)] : (ushort)0);
            ComputeShader copy = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Engine/Shaders/Urp/ComputeShaders/CopyPoints.compute");
            Material material = new(Shader.Find("Hidden/InternalErrorShader")){ name = "LeafWindTests" };
            RenderBufferManager[] layers = Enumerable.Range(0, RenderLayerCount).Select(_ => new RenderBufferManager(material)).ToArray();
            CopyPointsHandler copier = new(copy, layers[0], layers[1], layers[2], layers[3]);
            try{
                int pages = 0;
                Dictionary<int3, int> mixedIn = new(); // pages with both groups, per partition
                List<ulong> built = new(), copied = new();
                foreach (int3 partition in Partitions()){
                    Point[] points = Leaves(partition);
                    built.AddRange(points.Select(p => p.Hash));
                    Assert.AreEqual(points.Count(p => p.Inner), _handler.LeafGroupCounts[PointGroupLeafInner], "counted by the build");
                    pages += (points.Length + PointsPerPage - 1) / PointsPerPage;
                    copier.CopyJob(_handler, partition, _counts);
                }

                int inner = 0, mixed = 0, used = 0;
                foreach (RenderBuffer buffer in layers[RenderLayerCutout].Buffers){
                    int marked = 0;
                    for (int page = 0; page < PagesPerBuffer; page++){
                        int count = (int)buffer.Pages.CountsPerPage[page];
                        if (count == 0) continue;
                        Point[] points = new Point[count];
                        buffer.PointBuffer.GetData(points, 0, page * PointsPerPage, count);
                        copied.AddRange(points.Select(p => p.Hash));
                        PageBounds bounds = buffer.Pages.BoundsPerPage[page];
                        uint held = points.Aggregate(0u, (mask, p) => mask | 1u << (p.Inner ? PointGroupLeafInner : PointGroupLeaf));
                        Assert.AreEqual(held, bounds.FaceMask, $"page {page}");
                        Assert.IsTrue(points.All(p => math.all(p.Position >= bounds.Min & p.Position <= bounds.Max)), $"page {page} holds another partition's");
                        used++;
                        if (bounds.HoldsOnlyInnerLeaves) marked++;
                        else if (held >> PointGroupLeafInner != 0u){
                            mixed++;
                            int3 partition = (int3)math.floor((bounds.Min + bounds.Max) * 0.5f / PartitionSize);
                            mixedIn[partition] = mixedIn.GetValueOrDefault(partition) + 1;
                        }
                    }

                    Assert.AreEqual(marked, buffer.Pages.InnerLeafPages);
                    inner += marked;
                }

                built.Sort();
                copied.Sort();
                CollectionAssert.AreEqual(built, copied, "the pages hold the built points, each once");
                Assert.AreEqual(pages, used, "not a page more");
                Assert.IsTrue(mixedIn.Values.All(n => n == 1), "at most one page with both per partition");
                TestContext.WriteLine($"{used} pages, {inner} with inner faces only, {mixed} with both");
                Assert.Greater(inner, 30);
            }
            finally{
                copier.Dispose();
                foreach (RenderBufferManager layer in layers) layer.Dispose();
                UnityEngine.Object.DestroyImmediate(material);
            }
        }

        /// <summary>
        ///     The page culling and the vertex shader agree on which partitions are far: a page that is left out holds only faces
        ///     that the shader folds, also right at the limit and far from the origin. A page with any other leaf is never left out.
        /// </summary>
        [TestCase(64f)]
        [TestCase(96f)]
        public void APage_IsLeftOut_OnlyWhereTheShaderFoldsItsFaces(float limit){
            FrustumPlanes everything = default;
            for (int i = 0; i < FrustumPlanes.Count; i++) everything[i] = new float4(0f, 0f, 0f, 1f);
            using GpuCuller culler = new(AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Engine/Shaders/Urp/ComputeShaders/PageCulling.compute"));
            uint[] args = new uint[CullList.ArgsCount], visible = new uint[PagesPerBuffer];
            Unity.Mathematics.Random random = new((uint)limit + 1);
            DetailLimits.Set(Detail.Leaves, limit);
            try{
                int folded = 0, near = 0, atTheLimit = 0;
                foreach (int3 origin in new[]{ new int3(0, 0, 0), new int3(-4000, 0, 31250) }){ // up to a million blocks out
                    using RenderBuffer buffer = new(0);
                    using CullList list = new(buffer);
                    List<LeafPlace> blocks = new();
                    PageBounds[] pages = new PageBounds[PagesPerBuffer];
                    for (int i = 0; i < PagesPerBuffer; i++){
                        int3 partition = origin + new int3(i % 11 - 5, i / 121, i / 11 % 11 - 5);
                        int[] groups = new int[PointGroupCount];
                        groups[PointGroupLeaf] = i % 4 == 1 ? 256 : i % 4 == 2 ? 1 : 0;
                        groups[PointGroupLeafInner] = 256 - groups[PointGroupLeaf];
                        Assert.IsTrue(buffer.TryAllocPages(256, 1, PageBounds.FromPartition(partition), out AllocInfo info, groups));
                        Assert.AreEqual(i, info.GetPage(0).PageIndex);
                        pages[i] = buffer.Pages.BoundsPerPage[i];
                        blocks.Add(new LeafPlace{ Rest = partition * PartitionSize + random.NextInt3(0, PartitionSize) });
                        info.Recycle();
                    }

                    buffer.RebuildBuffers();
                    for (int round = 0; round < 60; round++){
                        float3 camera = origin * PartitionSize + random.NextFloat3(new float3(-60f, 40f, -60f), new float3(90f, 200f, 90f));
                        // Whole blocks: some partitions lie exactly at the limit; then one float further
                        if (round % 3 != 0) camera = math.round(camera / 32f) * 32f;
                        if (round % 3 == 2) camera = math.asfloat(math.asint(camera) + 1);

                        float4[] isFar = Probe(blocks, 9.0, camera, "ProbeFar");
                        Assert.AreEqual(limit, FarLeaves.FoldedBeyond, "what the shaders have");
                        culler.Cull(buffer, list, everything, float3.zero, true, camera, foldedLeavesBeyond: FarLeaves.FoldedBeyond);
                        list.Args.GetData(args);
                        int count = (int)args[CullList.VisibleCountIndex];
                        list.VisiblePages.GetData(visible, 0, 0, count);
                        HashSet<uint> drawn = new(visible.Take(count));
                        for (int i = 0; i < PagesPerBuffer; i++){
                            float3 low = math.floor(blocks[i].Rest / PartitionSize) * PartitionSize;
                            float away = math.distance(camera, math.clamp(camera, low, low + PartitionSize));
                            bool left = !drawn.Contains((uint)i), atLimit = math.abs(away - limit) < 0.01f;
                            if (left && isFar[i].x < 0.5f) Assert.Fail($"{blocks[i].Rest}, {away} from the camera {camera}: left out, but the shader draws it");
                            if (left && i % 4 is 1 or 2) Assert.Fail($"page {i} holds other leaves too");
                            if (!atLimit && left != FrustumCulling.LeavesFolded(pages[i], camera, limit)) Assert.Fail($"{pages[i]}, {away} from the camera: left out {left}");
                            if (left) folded++;
                            else if (isFar[i].x < 0.5f) near++;
                            if (atLimit) atTheLimit++;
                        }

                        culler.Cull(buffer, list, everything, float3.zero, true, camera);
                        list.Args.GetData(args);
                        Assert.AreEqual(PagesPerBuffer, (int)args[CullList.VisibleCountIndex], "without a limit");
                    }
                }

                TestContext.WriteLine($"{folded} left out, {near} near, {atTheLimit} at the limit");
                Assert.Greater(math.min(folded, near), 1000);
                Assert.Greater(atTheLimit, 100);
                // Changed in the middle of a frame: the shaders still have the old limit, so the culling must keep it too
                DetailLimits.Set(Detail.Leaves, limit + 32f);
                FarLeaves.Closed = false;
                Assert.AreEqual(limit, FarLeaves.FoldedBeyond, "the limit of the shaders, not that of the moment");
                FarLeaves.Apply();
                Assert.AreEqual(0f, FarLeaves.FoldedBeyond, "open leaves are folded nowhere");
            }
            finally{
                DetailLimits.Reset();
                FarLeaves.Closed = true;
                FarLeaves.Apply();
            }
        }

        // ── Edits ────────────────────────────────────────────────────────────

        /// <summary>
        ///     Breaks and places blocks in leaves where eight partitions meet, at an edge, at a side and within one: whenever the
        ///     leaves of a partition come out different, the edit has flagged it. A flower changes no light, so nothing else
        ///     would rebuild the partitions across the edge.
        /// </summary>
        [Test]
        public void Edits_RebuildEveryPartitionWhoseLeavesTheyChange(){
            Unity.Mathematics.Random random = new(3);
            Fill(4, _ => random.NextFloat() < 0.75f ? _leaves[0] : (ushort)0);
            int3[] partitions = Partitions().ToArray();
            int across = 0;
            foreach (int3 from in new[]{
                         new int3(-1, -1, -1), new int3(0, 0, 0), new int3(-1, 0, 0), new int3(0, -1, -1), // at the corner
                         new int3(-1, -1, -3), new int3(-1, 1, 0), new int3(2, 0, -1), new int3(-1, 2, 2), new int3(1, 2, 1) // edges, a side, within
                     })
            foreach (string now in new[]{ "Flowers", null, "Stone", "Leaves", "Water", "Leaves" }){
                ulong[] before = partitions.Select(Hash).ToArray();
                foreach (int3 partition in partitions) _manager.ReMeshStarted(partition);
                int3 cell = Middle + from;
                Set(cell, now);
                for (int i = 0; i < partitions.Length; i++){
                    if (Hash(partitions[i]) == before[i]) continue;
                    Assert.IsTrue(_manager.ShouldReMesh(partitions[i]), $"{now ?? "air"} at {from}: the leaves of partition {partitions[i]} change");
                    if (math.csum(math.abs(partitions[i] - PartitionOf(cell))) > 1) across++;
                }
            }

            Assert.Greater(across, 20, "edits reach across edges and corners");
        }

        /// <summary>Without leaves there an edit at an edge or a corner costs no further rebuild.</summary>
        [Test]
        public void Edits_WithoutLeaves_RebuildOnlyTheFaceNeighbours(){
            Fill(4, _ => Id("Stone"));
            foreach (int3 partition in Partitions()) _manager.ReMeshStarted(partition);
            Set(Middle - 1, null);
            int3 own = PartitionOf(Middle - 1);
            foreach (int3 partition in Partitions())
                Assert.AreEqual(math.csum(math.abs(partition - own)) < 2, _manager.ShouldReMesh(partition), $"partition {partition}");
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        /// <summary>Sets the cells up to <paramref name="reach" /> away from where the partitions meet.</summary>
        private void Fill(int reach, Func<int3, ushort> voxel){
            for (int x = -reach; x < reach; x++)
            for (int y = -reach; y < reach; y++)
            for (int z = -reach; z < reach; z++){
                int3 cell = Middle + new int3(x, y, z);
                _manager.SetVoxel(voxel(cell), cell);
            }
        }

        private bool TouchesAnythingElse(int3 corner){
            for (int i = 0; i < 8; i++){
                ushort id = _manager.GetVoxel(corner - new int3(i & 1, i >> 1 & 1, i >> 2));
                if (id != 0 && !_registry.IsLeaves(id)) return true;
            }

            return false;
        }

        private static bool IsLoaded(int2 chunk){
            return math.all(chunk >= 0 & chunk <= 1);
        }

        private static int3 PartitionOf(int3 cell){
            return cell / PartitionSize;
        }

        /// <summary>The eight that meet at <see cref="Middle" />.</summary>
        private static IEnumerable<int3> Partitions(){
            return Enumerable.Range(0, 8).Select(i => new int3(i & 1, 1 + (i >> 1 & 1), i >> 2));
        }

        private float3 Corner(Point p, uint c){
            QuadDef quad = _registry.QuadArray[p.Quad];
            return c switch{ 0 => quad.position00, 1 => quad.position01, 2 => quad.position02, _ => quad.position03 };
        }

        private ulong Hash(int3 partition){
            return Leaves(partition).Aggregate(0UL, (sum, p) => sum + p.Hash); // the threads write in any order
        }

        /// <summary>The leaves' points of a partition, built from the voxels the chunk manager holds, under the open sky.</summary>
        private Point[] Leaves(int3 partition){
            for (int x = 0; x <= 1; x++)
            for (int z = 0; z <= 1; z++){
                Assert.IsTrue(_manager.TryGetChunk(new int2(x, z), out Chunk chunk));
                IntervalRange range = _voxels[new int2(x, z)];
                _store.Upload(ref range, chunk.VoxelData.Data);
                _voxels[new int2(x, z)] = range;
            }

            PartitionBuildRequest request = new(partition);
            request.CollectLists(_voxels, _lights);
            Assert.IsTrue(request.IsValid);
            _handler.BuildPoints(request, _store);
            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(_handler.TryCompleteBuild(out _counts));
            Point[] points = new Point[_counts[RenderLayerCutout]];
            if (points.Length > 0) _handler.CutoutPointsOut.GetData(points, 0, 0, points.Length);
            return points;
        }

        private void UploadWhole(ref IntervalRange range, ushort value){
            UnsafeIntervalList<ushort> list = new(4, Allocator.Temp);
            list.AddInterval(value, VoxelsPerChunk);
            _store.Upload(ref range, list);
            list.Dispose();
        }

        /// <summary>The shift of each corner (xyz) by the shader at a time.</summary>
        private static float4[] Probe(List<LeafPlace> places, double time, float3 camera, string function = "ProbeLeaves"){
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Engine/Tests/EditMode/PlantWindProbe.compute");
            Assert.IsNotNull(shader, "PlantWindProbe.compute");
            int kernel = shader.FindKernel(function);
            using GraphicsBuffer input = new(GraphicsBuffer.Target.Structured, places.Count, Marshal.SizeOf<LeafPlace>());
            using GraphicsBuffer output = new(GraphicsBuffer.Target.Structured, places.Count, 16);
            input.SetData(places);
            VoxelWind.Apply(time);
            FarLeaves.Apply();
            DetailLimits.Apply();
            foreach (int id in new[]{ VoxelDetailNameID, VoxelDetailFadeNameID, VoxelWindNameID, VoxelFarLeavesNameID, VoxelWindRuleNameID, VoxelWindPhaseNameID, VoxelWindWaterPhaseNameID })
                shader.SetVector(id, Shader.GetGlobalVector(id));
            shader.SetVector("_Camera", new float4(camera, 0f));
            shader.SetInt("_PlaceCount", places.Count);
            shader.SetBuffer(kernel, "_LeafPlaces", input);
            shader.SetBuffer(kernel, "_Sways", output);
            shader.Dispatch(kernel, (places.Count + 63) / 64, 1, 1);
            float4[] sways = new float4[places.Count];
            output.GetData(sways);
            return sways;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LeafPlace{
            public float3 Rest;
            public uint Corner, Still, Sky;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point{
            private readonly float3 _position;
            private readonly uint4 _packed;

            public float3 Position => _position;
            public int Quad => (int)(_packed.x & 0xFFFF);
            public bool Cutout => (_packed.z >> 14 & 1u) != 0u;
            public uint Still => _packed.z >> 8 & 0xFu;

            public bool Inner => (_packed.x >> 30 & 1u) != 0u;

            public bool IsStill(uint c) => (Still >> (int)c & 1u) != 0u;

            public ulong Hash => math.hash(math.asuint(_position)) | (ulong)math.hash(_packed) << 32;
        }
    }
}
