using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Render;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using static Engine.Scripts.Utils.VoxelConstants;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     An edit at a partition's border changes the meshes of both partitions, and both have to show it in the same frame:
    ///     with only one of them new, the face between the two is missing and one looks through the ground. The renderer is
    ///     kept busy, so that there is one free build slot when the two come up. When more partitions hang together than there are
    ///     build slots, they may follow each other, but only so that no face is missing: the wall behind a broken block first, a
    ///     placed block before the wall behind it goes.
    /// </summary>
    public class BorderSwapTests{
        private const int FewSlotsDistance = 4; // a draw distance with three build slots, fewer than a block in a corner changes meshes
        private const float Away = 7f; // the camera's distance from the middle of the edited cell

        private VoxelWorld _world;
        private readonly List<(int3 position, ushort id)> _before = new();
        private Camera _camera;
        private DistancePicture _picture;
        private readonly List<string> _wrong = new();
        private readonly List<Behaviour> _paused = new();
        private int _frames, _edits, _distance;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            _world = VoxelWorld.Instance;
            yield return AllocationTests.WaitForFocusColumn(_world, 45f, true);
            yield return Quiet();
            _before.Clear();
            _wrong.Clear();
            _frames = _edits = 0;
            _distance = _world.DrawDistance;
            _camera = new GameObject("BorderSwapTests.Camera").AddComponent<Camera>();
            _camera.enabled = false; // drawn by hand
            _camera.fieldOfView = 10f;
            _camera.nearClipPlane = 0.1f;
            _camera.farClipPlane = 1000f;
            _picture = new DistancePicture(33, 33);
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            if (_camera == null) yield break; // the set-up did not get that far
            _before.Reverse(); // a cell set twice gets its first voxel back
            _world.SetVoxels(_before);
            Object.Destroy(_camera.gameObject);
            _camera = null;
            _picture.Dispose();
            if (_world.DrawDistance != _distance) yield return At(_distance);
            foreach (Behaviour behaviour in _paused) behaviour.enabled = true;
            _paused.Clear();
            VoxelWorld.RequestedDrawDistance = 0;
            yield return Quiet();
        }

        /// <summary>Breaks and places a block at each of the six sides of a partition, at the bottom of a shaft.</summary>
        [UnityTest]
        [Timeout(240000)]
        public IEnumerator BlockAtEachSide_BothMeshesChangeInOneFrame(){
            yield return EditEachSide();
            Check(24);
        }

        /// <summary>
        ///     The same where there are fewest build slots, and a block at an edge, which needs all of them. One in the corner needs
        ///     more than there are.
        /// </summary>
        [UnityTest]
        [Timeout(420000)]
        public IEnumerator FewBuildSlots_NoFaceIsMissing(){
            foreach (MonoBehaviour behaviour in PlayModeFixtures.GetPrivateField<Transform>(_world, "focus").root.GetComponentsInChildren<MonoBehaviour>()){
                if (!behaviour.enabled) continue;
                behaviour.enabled = false; // the player would fall while the world under it is built again
                _paused.Add(behaviour);
            }

            yield return At(FewSlotsDistance);
            Assert.AreEqual(3, VoxelWorldRenderer.Instance.BuildSlots);
            yield return EditEachSide();
            _camera.gameObject.SetActive(false); // the cells are inside the rock
            int3 corner = Corner(), edge = corner + new int3(0, 0, 2);
            int3[] besideEdge ={ edge + new int3(-1, 0, 0), edge + new int3(0, -1, 0) };
            int3[] besideCorner ={ corner + new int3(-1, 0, 0), corner + new int3(0, -1, 0), corner + new int3(0, 0, -1) };
            foreach (bool busy in new[]{ true, false }){
                yield return Edit(edge, 0, besideEdge, busy, $"break at the edge, busy {busy}");
                yield return Edit(edge, Id("Stone"), besideEdge, busy, $"place at the edge, busy {busy}");
                yield return Edit(corner, 0, besideCorner, busy, $"break in the corner, busy {busy}");
                yield return Edit(corner, Id("Stone"), besideCorner, busy, $"place in the corner, busy {busy}");
            }

            yield return EditAgainAndAgain(9);
            Check(32);
        }

        private IEnumerator EditEachSide(){
            int3 corner = Corner();
            Set(Box(corner - 4, 8, "Stone"));
            yield return Quiet();
            foreach (int3 side in Sides){
                // the cell before the border on this side, away from the borders of the other two axes
                int3 cell = corner + math.select(new int3(2), math.select(new int3(0), new int3(-1), side > 0), side != 0);
                List<(int3, ushort)> shaft = Enumerable.Range(1, 4).Select(i => (cell - i * side, (ushort)0)).ToList();
                List<(int3, ushort)> filled = shaft.Select(w => (w.Item1, _world.GetVoxel(w.Item1))).ToList();
                Set(shaft);
                yield return Quiet();
                Look(cell, side);
                foreach (bool busy in new[]{ true, false }){
                    yield return Edit(cell, 0, new[]{ cell + side }, busy, $"break at {side}, busy {busy}");
                    yield return Edit(cell, Id("Stone"), new[]{ cell + side }, busy, $"place at {side}, busy {busy}");
                }

                Set(filled);
                yield return Quiet();
            }
        }

        /// <summary>Builds the world again at another draw distance.</summary>
        private IEnumerator At(int drawDistance){
            Assert.IsTrue(_world.ChangeDrawDistance(drawDistance));
            yield return null;
            yield return AllocationTests.WaitForFocusColumn(_world, 90f, true);
            yield return Quiet();
        }

        /// <summary>The cell in a partition's corner touches three others, so four meshes change.</summary>
        [UnityTest]
        [Timeout(240000)]
        public IEnumerator BlockInACorner_AllFourMeshesChangeInOneFrame(){
            int3 corner = Corner();
            Set(Box(corner - 4, 8, "Stone"));
            yield return Quiet();
            _camera.gameObject.SetActive(false); // the cell is inside the rock
            int3[] beside ={ corner + new int3(-1, 0, 0), corner + new int3(0, -1, 0), corner + new int3(0, 0, -1) };
            yield return Edit(corner, 0, beside, true, "break in the corner");
            yield return Edit(corner, Id("Stone"), beside, true, "place in the corner");
            Check(2);
        }

        /// <summary>The first block of a partition that held only air, on the ground below it.</summary>
        [UnityTest]
        [Timeout(240000)]
        public IEnumerator FirstBlockOfAnEmptyPartition_BothMeshesChangeInOneFrame(){
            int3 cell = Corner() + new int3(ChunkWidth + 16, 0, ChunkDepth + 16);
            Assert.IsFalse(_world.ChunkManager.PartitionHasVoxels(PartitionOf(cell)), "only air");
            Set(Box(cell - new int3(2, 1, 2), new int3(5, 1, 5), "Stone"));
            yield return Quiet();
            Look(cell, new int3(0, -1, 0));
            yield return Edit(cell, Id("Stone"), new[]{ cell - new int3(0, 1, 0) }, true, "the first block");
            yield return Edit(cell, 0, new[]{ cell - new int3(0, 1, 0) }, true, "broken again");
            Check(2);
        }

        /// <summary>One of the builds that wait for each other fails: the other is drawn all the same, and the failed one is tried again.</summary>
        [UnityTest]
        [Timeout(240000)]
        public IEnumerator FailedBuild_DoesNotHoldBackTheOthers(){
            int3 corner = Corner(), cell = corner + new int3(2, 0, 2), own = PartitionOf(cell), beside = own - new int3(0, 1, 0);
            Set(Box(corner - 4, 8, "Stone"));
            yield return Quiet();
            LogAssert.ignoreFailingMessages = true; // the renderer may report the failure
            FieldInfo released = null;
            object handler = null;
            try{
                int version = SetOne(cell, 0);
                yield return WaitForBuilds(own, beside);
                handler = HandlerOf(beside);
                released = handler.GetType().GetField("_disposed", BindingFlags.NonPublic | BindingFlags.Instance);
                released!.SetValue(handler, true); // its result counts as failed
                for (int frame = 0; Drawn(own) < version; frame++){
                    Assert.Less(frame, 600, "the edited partition is drawn without the failed one");
                    yield return null;
                }

                Assert.Less(Drawn(beside), version, "the build failed");
                released.SetValue(handler, false); // before the next try is read back
                for (int frame = 0; Drawn(beside) < version; frame++){
                    Assert.Less(frame, 30, "the failed one is built again at once, as one looks through the world until then");
                    yield return null;
                }
            }
            finally{
                released?.SetValue(handler, false);
                LogAssert.ignoreFailingMessages = false;
            }
        }

        /// <summary>One that only joins the build of its partner cannot be started: it has used up one try, and the second is at once.</summary>
        [UnityTest]
        [Timeout(240000)]
        public IEnumerator FailedStart_CountsOnce_AndIsTriedAtOnce(){
            int3 corner = Corner(), cell = corner + new int3(2, 0, 2), own = PartitionOf(cell), beside = own - new int3(0, 1, 0);
            Set(Box(corner - 4, 8, "Stone"));
            yield return Quiet();
            int tries = 0;
            VoxelWorldRenderer.Instance.FailsBuild = partition => partition.Equals(beside) && tries++ == 0;
            try{
                LogAssert.Expect(LogType.Error, new Regex($"Partition {beside.x}, {beside.y}, {beside.z} could not be built, it is tried again"));
                int version = SetOne(cell, 0);
                for (int frame = 0; tries == 0; frame++){
                    Assert.Less(frame, 600, "the partner is built too");
                    yield return null;
                }

                for (int frame = 0; Drawn(beside) < version || Drawn(own) < version; frame++){
                    Assert.Less(frame, 30, "both are drawn soon");
                    yield return null;
                }

                yield return Quiet();
                Assert.AreEqual(2, tries);
            }
            finally{
                VoxelWorldRenderer.Instance.FailsBuild = null;
            }
        }

        /// <summary>The chunk of one of the builds that wait for each other is unloaded: the other is drawn all the same.</summary>
        [UnityTest]
        [Timeout(240000)]
        public IEnumerator UnloadedPartition_DoesNotHoldBackTheOthers(){
            int3 corner = Corner(), cell = corner + new int3(0, 2, 2), own = PartitionOf(cell), beside = own - new int3(1, 0, 0);
            Set(Box(corner - 4, 8, "Stone"));
            yield return Quiet();
            int version = SetOne(cell, 0);
            yield return WaitForBuilds(own, beside);
            Assert.IsTrue(_world.ChunkManager.UnloadChunk(beside.xz));
            for (int frame = 0; Drawn(own) < version; frame++){
                Assert.Less(frame, 600, "the edited partition is drawn");
                yield return null;
            }

            yield return Quiet(); // the chunk is loaded again
        }

        /// <summary>
        ///     Edits follow each other at the borders of the same partitions while the meshes of the earlier ones are still being built:
        ///     each is shown, on both sides of its border in the same frame, and none waits for the last one.
        /// </summary>
        [UnityTest]
        [Timeout(240000)]
        public IEnumerator EditsThatFollowEachOther_AreAllShownSoon([Values(1, 3, 9)] int every){
            yield return EditAgainAndAgain(every);
            Check(0);
        }

        private IEnumerator EditAgainAndAgain(int every){
            int3 c = Corner();
            Set(Box(c - 4, 8, "Stone"));
            yield return Quiet();
            // Under, beside and behind the same partition: with it as many as there are build slots, so that they always fit
            (int3 cell, int3 beside)[] places = new[]{
                (c + new int3(2, 0, 2), c + new int3(2, -1, 2)), (c + new int3(0, 2, 2), c + new int3(-1, 2, 2)), (c + new int3(2, 2, 0), c + new int3(2, 2, -1))
            }.Take(VoxelWorldRenderer.Instance.BuildSlots - 1).ToArray();
            const int edits = 40;
            int frameRate = Application.targetFrameRate, vSync = QualitySettings.vSyncCount;
            List<(int3 own, int3 beside, int version, int frame)> open = new();
            List<int> waited = new();
            try{
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 60;
                for (int frame = 0; frame < edits * every || open.Count > 0; frame++){
                    Assert.Less(frame, edits * every + 600, "every edit is shown");
                    if (frame % every == 0 && frame < edits * every){
                        int edit = frame / every;
                        (int3 cell, int3 beside) = places[edit % places.Length];
                        int version = SetOne(cell, edit / places.Length % 2 == 0 ? (ushort)0 : Id("Stone"));
                        open.Add((PartitionOf(cell), PartitionOf(beside), version, frame));
                    }

                    yield return null;
                    for (int i = open.Count - 1; i >= 0; i--){
                        (int3 own, int3 beside, int version, int at) = open[i];
                        bool one = Drawn(own) >= version, other = Drawn(beside) >= version;
                        if (one != other) _wrong.Add($"edit of frame {at}, frame {frame}: the edited one {one}, the one beside it {other}");
                        if (!one || !other) continue;
                        waited.Add(frame - at + 1);
                        open.RemoveAt(i);
                    }
                }
            }
            finally{
                Application.targetFrameRate = frameRate;
                QualitySettings.vSyncCount = vSync;
            }

            waited.Sort();
            Debug.Log($"border swaps: {VoxelWorldRenderer.Instance.BuildSlots} build slots, an edit every {every} frames is shown after {waited[waited.Count / 2]} frames (median), {waited[waited.Count * 9 / 10]} (p90), " +
                      $"{waited[^1]} (longest); {_wrong.Count} frames with one side only");
            Assert.AreEqual(edits, waited.Count);
        }

        /// <summary>
        ///     Blocks are broken and placed at five borders at once, which ties six partitions together, more than there are build
        ///     slots: the wall behind each broken block is there before the block goes, and each placed one before the wall goes.
        /// </summary>
        [UnityTest]
        [Timeout(240000)]
        public IEnumerator MorePartitionsThanBuildSlots_NoFaceIsMissing(){
            int3 c = Corner();
            Set(Box(c - 4, 8, "Stone"));
            yield return Quiet();
            // Each cell lies at one border only; the partition beside it is that of the next cell
            (int3 cell, int3 side)[] chain ={
                (c + new int3(0, 2, 2), new int3(-1, 0, 0)), (c + new int3(-3, 2, 0), new int3(0, 0, -1)), (c + new int3(-3, 0, -3), new int3(0, -1, 0)),
                (c + new int3(-1, -3, -3), new int3(1, 0, 0)), (c + new int3(2, -3, -1), new int3(0, 0, 1))
            };
            List<int3> partitions = chain.Select(e => PartitionOf(e.cell)).Append(PartitionOf(chain[^1].cell + chain[^1].side)).ToList();
            Assert.AreEqual(chain.Length + 1, partitions.Distinct().Count());
            Assert.Greater(partitions.Count, VoxelWorldRenderer.Instance.BuildSlots);
            foreach (bool breaks in new[]{ true, false, true, false }){
                int[] versions = chain.Select(e => SetOne(e.cell, breaks ? (ushort)0 : Id("Stone"))).ToArray();
                // first in the queue: the one that has to wait for all others
                _world.RequestPartitionBuild(new HashSet<int3>{ breaks ? partitions[0] : partitions[^1] });
                int shown = 0;
                for (int frame = 1; shown < chain.Length; frame++){
                    Assert.Less(frame, 600, "every edit is shown");
                    yield return null;
                    shown = 0;
                    for (int i = 0; i < chain.Length; i++){
                        bool own = Drawn(partitions[i]) >= versions[i], beside = Drawn(partitions[i + 1]) >= versions[i];
                        if (own && beside) shown++;
                        if (breaks ? own && !beside : beside && !own) _wrong.Add($"{(breaks ? "break" : "place")} {i}, frame {frame}: a face is missing");
                    }

                    if (shown == chain.Length) Debug.Log($"border swaps: {partitions.Count} partitions that hang together are shown after {frame} frames");
                }

                yield return Quiet();
            }

            Check(0);
        }

        /// <summary>The engine starts the builds of an edit at a border together and draws them together without managed memory.</summary>
        [UnityTest]
        [Timeout(240000)]
        public IEnumerator Swap_DoesNotAllocate(){
            int3 corner = Corner();
            Set(Box(corner - 4, 8, "Stone"));
            int3[] partitions = new[]{ corner, corner + new int3(-1, 0, 0), corner + new int3(0, -1, 0), corner + new int3(0, 0, -1) }.Select(PartitionOf).ToArray();
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            VoxelEngineScheduler scheduler = PlayModeFixtures.GetPrivateField<VoxelEngineScheduler>(_world, "_scheduler");
            Action update = RendererStep(renderer, "Update"), lateUpdate = RendererStep(renderer, "LateUpdate");
            TestDelegate step = () => {
                scheduler.ScheduleUpdate(_world.Focus);
                update();
                lateUpdate();
            };
            for (int round = 0; round < 6; round++){
                yield return Quiet();
                int version = SetOne(corner, round % 2 == 0 ? (ushort)0 : Id("Stone"));
                // All in one frame, so that no step of the game itself takes part of it
                for (int steps = 0; !partitions.Any(IsBuilding); steps++){
                    Assert.Less(steps, 50, "the builds start");
                    Step(round);
                }

                Assert.IsTrue(partitions.All(IsBuilding), "all start in the same step");
                Assert.IsTrue(partitions.All(p => Drawn(p) < version));
                AsyncGPUReadback.WaitAllRequests();
                Step(round);
                Assert.IsTrue(partitions.All(p => Drawn(p) >= version), "all are drawn by the same step");
            }

            void Step(int round){
                if (round < 2) step(); // lists grow to their size
                else Assert.That(step, Is.Not.AllocatingGCMemory());
            }
        }

        private static Action RendererStep(VoxelWorldRenderer renderer, string method){
            return (Action)Delegate.CreateDelegate(typeof(Action), renderer, PlayModeFixtures.GetPrivateMethod(typeof(VoxelWorldRenderer), method));
        }

        private static readonly int3[] Sides ={ new(0, -1, 0), new(0, 1, 0), new(-1, 0, 0), new(1, 0, 0), new(0, 0, -1), new(0, 0, 1) };

        /// <summary>The corner of eight partitions high in the air over the focus.</summary>
        private int3 Corner(){
            // The draw distance counts upwards too
            int3 corner = _world.Focus.Pos + new int3(0, math.min(5, _world.DrawDistance), 0);
            Assert.IsTrue(_world.IsInDrawWindow(corner));
            return corner * PartitionSize;
        }

        private static ushort Id(string name){
            return DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);
        }

        private static List<(int3, ushort)> Box(int3 low, int3 size, string voxel){
            ushort id = Id(voxel);
            List<(int3, ushort)> box = new();
            for (int x = 0; x < size.x; x++)
            for (int y = 0; y < size.y; y++)
            for (int z = 0; z < size.z; z++)
                box.Add((low + new int3(x, y, z), id));
            return box;
        }

        private void Set(List<(int3 position, ushort id)> writes){
            foreach ((int3 position, ushort _) in writes) _before.Add((position, _world.GetVoxel(position)));
            _world.SetVoxels(writes);
        }

        /// <summary>Sets one voxel; the number of this write.</summary>
        private int SetOne(int3 cell, ushort id){
            Set(new List<(int3, ushort)>{ (cell, id) });
            return PlayModeFixtures.GetPrivateField<int>(_world.ChunkManager, "_version");
        }

        /// <summary>The last write the drawn mesh of a partition was built from.</summary>
        private int Drawn(int3 partition){
            return _world.ChunkManager.TryGetChunk(partition.xz, out Chunk chunk) ? PlayModeFixtures.GetPrivateField<int[]>(chunk.ViewLinks, "_drawn")[partition.y] : -1;
        }

        /// <summary>The point builder that builds a partition now, null for none.</summary>
        private static object HandlerOf(int3 partition){
            foreach (object build in PlayModeFixtures.GetPrivateField<Array>(VoxelWorldRenderer.Instance, "_inFlightBuilds")){
                Type type = build.GetType();
                if ((bool)type.GetField("Active").GetValue(build) && partition.Equals((int3)type.GetField("Partition").GetValue(build)))
                    return type.GetField("Handler").GetValue(build);
            }

            return null;
        }

        private static bool IsBuilding(int3 partition) => HandlerOf(partition) != null;

        private static IEnumerator WaitForBuilds(int3 one, int3 other){
            for (int frame = 0; !IsBuilding(one) || !IsBuilding(other); frame++){
                Assert.Less(frame, 600, "both are built at the same time");
                yield return null;
            }
        }

        private void Look(int3 cell, int3 side){
            _camera.transform.position = (Vector3)((float3)cell + 0.5f - Away * (float3)side);
            _camera.transform.rotation = Quaternion.LookRotation((float3)side, side.y != 0 ? Vector3.forward : Vector3.up);
        }

        private static int3 PartitionOf(int3 cell){
            return WorldToPartitionPos(cell);
        }

        /// <summary>Whether the drawn mesh of a partition shows the last edit: of its own voxels, or of a cell next to it.</summary>
        private bool Shows(int3 partition, bool own){
            Assert.IsTrue(_world.ChunkManager.TryGetChunk(partition.xz, out Chunk chunk));
            return own ? chunk.ViewLinks.Settled(partition.y, int.MaxValue) : chunk.ViewLinks.Count(partition.y);
        }

        /// <summary>
        ///     Sets one voxel and looks at every frame until the world is quiet again: all meshes the edit changes are the old ones
        ///     or all are the new ones, or, when they are more than the build slots, none that is new needs an old one, and the picture shows the block or the wall behind it, nothing farther.
        /// </summary>
        /// <param name="beside">A cell in each partition beside the edited one whose faces change.</param>
        /// <param name="busy">Other partitions take all build slots but one, and the mesh that must not be alone comes first.</param>
        private IEnumerator Edit(int3 cell, ushort id, int3[] beside, bool busy, string what){
            int3 own = PartitionOf(cell);
            int3[] others = beside.Select(PartitionOf).ToArray();
            foreach (int3 other in others) Assert.AreNotEqual(own, other);
            Assert.IsTrue(Shows(own, true) && others.All(o => Shows(o, false)), $"{what}: settled before; {State(own)}; {string.Join("; ", others.Select(State))}");
            _edits++;
            Set(new List<(int3, ushort)>{ (cell, id) });
            Assert.IsFalse(Shows(own, true) || others.Any(o => Shows(o, false)), $"{what}: nothing drawn yet");
            if (busy){
                HashSet<int3> requests = new(Fillers(own, others).Take(VoxelWorldRenderer.Instance.BuildSlots - 1));
                if (id == 0) requests.Add(own); // a broken block may not be gone before the wall behind it is there
                requests.UnionWith(others);
                requests.Add(own);
                _world.RequestPartitionBuild(requests);
            }

            int quiet = 0;
            for (int frame = 1; quiet < 5; frame++){
                Assert.Less(frame, 2000, $"{what}: never quiet");
                yield return null;
                _frames++;
                bool edited = Shows(own, true);
                int drawn = (edited ? 1 : 0) + others.Count(o => Shows(o, false));
                bool fits = 1 + others.Length <= VoxelWorldRenderer.Instance.BuildSlots;
                if (fits ? drawn != 0 && drawn != 1 + others.Length : id == 0 ? edited && drawn != 1 + others.Length : !edited && drawn != 0)
                    _wrong.Add($"{what}, frame {frame}: {drawn} of {1 + others.Length} meshes show it, the edited one {(Shows(own, true) ? "does" : "does not")}");
                if (_camera.gameObject.activeSelf){
                    float[] distances = _picture.Of(_camera);
                    float middle = distances[distances.Length / 2];
                    if (middle < Away - 0.6f || middle > Away + 0.6f) _wrong.Add($"{what}, frame {frame}: one sees {middle:0.0} blocks far, the wall is at {Away - 0.5f} or {Away + 0.5f}");
                    float expected = id == 0 ? Away + 0.5f : Away - 0.5f;
                    if (quiet == 4 && math.abs(middle - expected) > 0.1f) _wrong.Add($"{what}: in the end {middle:0.0} instead of {expected}");
                }

                quiet = drawn == 1 + others.Length && Idle() ? quiet + 1 : 0;
            }
        }

        /// <summary>Partitions of the ground that are drawn already.</summary>
        private IEnumerable<int3> Fillers(int3 own, int3[] others){
            int3 focus = _world.Focus.Pos;
            for (int x = -2; x <= 2; x++)
            for (int y = 0; y < 3; y++){
                int3 partition = new(focus.x + x, y, focus.z);
                if (_world.IsBuilt(partition) && _world.ChunkManager.PartitionHasVoxels(partition) && !partition.Equals(own) && !others.Contains(partition))
                    yield return partition;
            }
        }

        private string State(int3 partition){
            if (!_world.ChunkManager.TryGetChunk(partition.xz, out Chunk chunk)) return $"{partition} is not loaded";
            string numbers = string.Join(", ", new[]{ "_drawn", "_own", "_changed", "_linked" }.Select(name => $"{name} {PlayModeFixtures.GetPrivateField<int[]>(chunk.ViewLinks, name)[partition.y]}"));
            return $"{partition}: {numbers}, links {PlayModeFixtures.GetPrivateField<bool>(chunk.ViewLinks, "_hasLinks")}, active {_world.IsBuilt(partition)}, focus {_world.Focus.Pos}";
        }

        private void Check(int edits){
            Debug.Log($"border swaps: {_edits} edits, {_frames} frames, {_wrong.Count} wrong");
            Assert.AreEqual(edits, _edits);
            Assert.IsEmpty(_wrong, string.Join("\n", _wrong));
        }

        private bool Idle(){
            return _world.PipelineIdle && VoxelWorldRenderer.Instance.InFlightBuildCount == 0;
        }

        private IEnumerator Quiet(){
            float deadline = Time.realtimeSinceStartup + 120f;
            for (int quiet = 0; quiet < 5; quiet = Idle() ? quiet + 1 : 0){
                Assert.Less(Time.realtimeSinceStartup, deadline, "the world is not quiet");
                yield return null;
            }
        }
    }
}
