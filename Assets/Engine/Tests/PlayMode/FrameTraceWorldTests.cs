using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Scripts.Commands;
using Engine.Scripts.Data;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The measuring tools in the game's world: the per-frame trace of a flight (AD-385), and the count of what the
    ///     camera cannot reach (AD-386) against rays through the voxels.
    /// </summary>
    public class FrameTraceWorldTests{
        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            yield return PipelineThroughputTests.FreshSceneAfterFlight();
        }

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator ATracedFlight_AccountsForItsFrames(){
            VoxelWorld world = VoxelWorld.Instance;
            yield return AllocationTests.WaitForFocusColumn(world, 45f, true);
            string path = Path.Combine(Application.temporaryCachePath, "frame-trace-flight.csv");
            if (File.Exists(path)) File.Delete(path);
            FrameTrace trace = new(1 << 15);
            Transform body = PipelineThroughputTests.FlightBody(world.FocusTransform);
            const int flown = 120;
            int frames = 0;
            List<float> ms = new(1 << 15);
            Camera camera = Camera.main;
            RenderTexture picture = new(64, 36, 24);
            int first = Time.frameCount + 1;
            trace.Begin(world, "fly");
            try{
                yield return null;
                Assert.AreEqual(first, Time.frameCount);
                // long enough for two focus checks, however fast the frames are
                float end = Time.realtimeSinceStartup + 1.2f;
                for (; frames < 2 * flown || Time.realtimeSinceStartup < end; frames++){
                    if (frames == flown) trace.BeginPhase("stop");
                    if (frames < flown) body.position += new Vector3(1f, 0f, 0f);
                    yield return null;
                    ms.Add(Time.unscaledDeltaTime * 1000f); // the frame before this one
                    if (!Application.isBatchMode) continue;
                    camera.targetTexture = picture; // without a window no camera draws by itself, and nothing is walked for it
                    camera.Render();
                    camera.targetTexture = null;
                }
            }
            finally{
                trace.End();
                UnityEngine.Object.Destroy(picture);
            }

            Assert.IsFalse(File.Exists(path), "nothing is written before Write");
            Assert.IsFalse(StageClock.On);
            Assert.That(trace.Frames, Is.InRange(frames - 3, frames + 3));
            Assert.AreEqual(0, trace.Lost);
            for (int i = 0; i < Mathf.Min(trace.Frames, ms.Count); i++)
                Assert.AreEqual(ms[i], trace.FrameAt(i).ms, 0.001f, $"row {i} has the time Unity gave its frame");

            // a row's phases add up to its time (the gap is Unity's own work between the hooks)
            float allMs = 0f, allLoop = 0f;
            for (int i = 0; i < trace.Frames; i++){
                (float rowMs, float loopMs) = trace.FrameAt(i);
                allMs += rowMs;
                allLoop += loopMs;
            }

            Debug.Log($"trace: {trace.Frames} frames, {allMs:0.0} ms, phases {allLoop:0.0} ms");
            Assert.That(allLoop, Is.InRange(allMs * 0.9f, allMs * 1.1f));

            trace.Write(path);
            string[][] rows = File.ReadAllLines(path).Select(l => l.Split(',')).ToArray();
            File.Delete(path);
            Assert.AreEqual(trace.Frames + 1, rows.Length);
            Assert.IsTrue(rows.All(r => r.Length == rows[0].Length), "every row has every column");
            // the Editor takes timings (without a window none of the GPU); they stand in the right rows
            (string timings, bool _) = FrameTrace.DescribeTimings(trace.TakesTimings, trace.Frames, trace.TimedRows.cpu, trace.TimedRows.gpu);
            Debug.Log($"trace: {timings}, {trace.TimingsTaken} taken");
            Assert.IsTrue(trace.TakesTimings);
            Assert.Greater(trace.TimingsTaken, trace.Frames / 2, "Unity handed out timings");
            Assert.Greater(trace.TimedRows.cpu, trace.Frames / 2, "the timings found their rows");
            int cpu = Array.IndexOf(rows[0], "cpu_ms"), time = Array.IndexOf(rows[0], "ms");
            float Off(int shift){
                List<float> off = new();
                for (int r = 3; r < rows.Length - 2; r++)
                    if (rows[r][cpu].Length > 0)
                        off.Add(Mathf.Abs(float.Parse(rows[r][cpu], CultureInfo.InvariantCulture) -
                                          float.Parse(rows[r + shift][time], CultureInfo.InvariantCulture)));
                off.Sort();
                return off[off.Count / 2];
            }

            Debug.Log($"trace: cpu_ms is {Off(0):0.000} ms from its row's ms, {Off(-1):0.000} from the row before, {Off(1):0.000} from the next");
            Assert.Less(Off(0), Mathf.Min(Off(-1), Off(1)));

            // a part is inside its phase, and the game renders in the one that is named after it
            Assert.Greater(Sum("loop PostLateUpdate.FinishFrameRendering"), 0f);
            Assert.LessOrEqual(Sum("loop PostLateUpdate.FinishFrameRendering"), Sum("loop PostLateUpdate"));
            Assert.LessOrEqual(Sum("loop TimeUpdate.WaitForLastPresentationAndUpdateTime"), Sum("loop TimeUpdate"));
            if (!Application.isBatchMode) Assert.Greater(Sum("present_at"), 0f); // nothing is presented without a window

            float Sum(string column){
                int c = Array.IndexOf(rows[0], column);
                Assert.GreaterOrEqual(c, 0, column);
                return rows.Skip(1).Sum(r => r[c].Length == 0 ? 0f : float.Parse(r[c], CultureInfo.InvariantCulture));
            }

            Assert.AreEqual("fly", rows[1][0]);
            Assert.AreEqual("stop", rows[^1][0]);
            Assert.AreEqual(flown, rows.Count(r => r[0] == "fly"), "the frame a phase begins in belongs to it");
            Assert.Greater(Sum("Voxel.Focus.Check n"), 0f, "focus checks");
            Assert.Greater(Sum("n BuildsStarted"), 0f);
            Assert.Greater(Sum("n PointsCopied"), 0f);
            Assert.Greater(Sum("n BytesUploaded"), 0f);
            if (VoxelWorldRenderer.Instance.CullUnreachable){
                Assert.Greater(Sum("Voxel.Render.Walk n"), 0f, "walks");
                Assert.Greater(Sum("reached"), 0f, "partitions the view comes to");
                Assert.Greater(Sum("reached_came") + Sum("reached_went"), 0f, "the set changes on a flight");
            }

            int clock = Array.IndexOf(rows[0], "clock"), seconds = Array.IndexOf(rows[0], "seconds");
            double ticks = long.Parse(rows[^1][clock]) - long.Parse(rows[1][clock]);
            Assert.AreEqual(double.Parse(rows[^1][seconds], CultureInfo.InvariantCulture),
                ticks / System.Diagnostics.Stopwatch.Frequency, 0.0002, "the clock runs with the seconds");
        }

        /// <summary>Row by row the trace's time is the frame time Unity reports for the same frame.</summary>
        [UnityTest]
        [Timeout(120000)]
        public IEnumerator ASlowFrame_IsSlowInItsOwnRow(){
            yield return AllocationTests.WaitForFocusColumn(VoxelWorld.Instance, 45f, true);
            FrameTrace trace = new(256);
            trace.Begin(VoxelWorld.Instance, "a");
            try{
                for (int i = 0; i < 10; i++) yield return null;
                System.Threading.Thread.Sleep(150);
                for (int i = 0; i < 10; i++) yield return null;
            }
            finally{
                trace.End();
            }

            int[] slow = Enumerable.Range(0, trace.Frames).Where(i => trace.FrameAt(i).ms > 140f).ToArray();
            Assert.IsNotEmpty(slow);
            foreach (int i in slow)
                Assert.That(trace.FrameAt(i).loopMs, Is.EqualTo(trace.FrameAt(i).ms).Within(20f), $"row {i} holds the work of its own time");
        }

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator TheReachCount_ReachesWhatRaysSee(){
            VoxelWorld world = VoxelWorld.Instance;
            yield return AllocationTests.WaitForFocusColumn(world, 45f, true);
            float deadline = Time.realtimeSinceStartup + 120f;
            while (!world.PipelineIdle && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(world.PipelineIdle, "the world is built");

            Camera camera = Camera.main;
            ReachCount.Result count = ReachCount.Count(world, VoxelWorldRenderer.Instance, camera);
            Debug.Log($"reach: {count.Partitions} partitions, {count.InView} in view, plain {count.PlainReached}, straight {count.StraightReached}, " +
                      $"wide {count.WideReached}, partition {count.PartitionReached}; " +
                      string.Join("; ", count.Layers.Select(l => $"pages {l.Pages} fill {l.Fill:P0} points {l.Points} drawn {l.ViewPoints} plain {l.PlainPoints} straight {l.StraightPoints}")));
            Assert.IsFalse(count.NoView);
            Assert.Greater(count.Layers[0].ViewPoints, 0);
            foreach (ReachCount.Layer l in count.Layers){
                Assert.That(l.Fill, Is.InRange(0f, 1f));
                Assert.LessOrEqual(l.PlainPoints, l.ViewPoints);
                Assert.LessOrEqual(l.StraightPoints, l.PlainPoints);
                Assert.LessOrEqual(l.StraightPoints, l.WidePoints);
                Assert.LessOrEqual(l.WidePoints, l.PartitionPoints);
            }

            // from below the world nothing stands between the eye and its underside
            GameObject below = new("below"){ hideFlags = HideFlags.HideAndDontSave };
            below.transform.SetPositionAndRotation(new Vector3(camera.transform.position.x, -20f, camera.transform.position.z), Quaternion.Euler(-30f, 0f, 0f));
            Camera underneath = below.AddComponent<Camera>();
            underneath.enabled = false;
            ReachCount.Result fromBelow = ReachCount.Count(world, VoxelWorldRenderer.Instance, underneath);
            UnityEngine.Object.DestroyImmediate(below);
            Assert.IsTrue(fromBelow.NoView);
            Assert.AreEqual(fromBelow.Partitions, fromBelow.StraightReached);
            Assert.AreEqual(fromBelow.Layers[0].ViewPoints, fromBelow.Layers[0].StraightPoints);

            var defs = DataImporter.Instance.VoxelRegistry.GetVoxelGenData().VoxelRenderDefs;
            int hits = 0;
            float3 eye = camera.transform.position;
            for (int r = 0; r < 4000; r++){
                Ray ray = camera.ViewportPointToRay(new Vector3((r % 80 + 0.5f) / 80f, (r / 80 + 0.5f) / 50f));
                float3 dir = ray.direction;
                int3 cell = (int3)math.floor(eye), step = (int3)math.sign(dir);
                float3 delta = 1f / math.max(math.abs(dir), 1e-6f);
                float3 next = math.select(eye - cell, 1f - (eye - cell), dir > 0f) * delta;
                for (int i = 0; i < 400; i++){
                    if (cell.y is < 0 or >= ChunkHeight) break;
                    int2 pos = WorldToChunkPos(cell);
                    if (!world.ChunkManager.TryGetChunk(pos, out Chunk chunk)) break;
                    int index = ((cell.x - pos.x * ChunkWidth) * ChunkDepth + (cell.z - pos.y * ChunkDepth)) * ChunkHeight + cell.y;
                    // every partition the ray passes, not only the last: water, leaves and plants are drawn there too
                    int3 partition = new(pos.x, cell.y / PartitionHeight, pos.y);
                    (bool plain, bool straight, bool wide, bool fromPartition) = count.Reached(partition);
                    if (!plain || !straight || !wide || !fromPartition)
                        Assert.Fail($"ray {r} passes {cell} in partition {partition}: plain {plain}, straight {straight}, wide {wide}, partition {fromPartition}");
                    if (VoxelViewTable.BlocksView(defs[chunk.VoxelData.GetData().Get(index)])){
                        hits++;
                        break;
                    }

                    int axis = next.x < next.y ? next.x < next.z ? 0 : 2 : next.y < next.z ? 1 : 2;
                    next[axis] += delta[axis];
                    cell[axis] += step[axis];
                }
            }

            Debug.Log($"reach: {hits} of 4000 rays hit rock");
            Assert.Greater(hits, 200);
        }

        /// <summary>The voxels that reach out of their cell, by the shipped set.</summary>
        private static void CheckReaches(){
            var registry = DataImporter.Instance.VoxelRegistry;
            int Flags(string name) => registry.ViewTable[registry.GetIdOrThrow("std:" + name)];
            const int sides = 0b110011, up = 0b000100, down = 0b001000;
            Assert.AreEqual(VoxelViewTable.Blocks, Flags("Stone"));
            Assert.AreEqual(0, Flags("Glass"));
            Assert.AreEqual(0, Flags("CoralWallFanBlue"));
            Assert.AreEqual(sides | down, Flags("GrassF"), "shifted and sunk");
            Assert.AreEqual(sides | up, Flags("GrassFTall"), "shifted, taller than its cell");
            Assert.AreEqual(sides, Flags("Reeds"), "shifted");
            Assert.AreEqual(down, Flags("LilyPad"), "lies on the water below");
            Assert.AreEqual(sides | down, Flags("Water"), "the side of a step to lower water");
            Assert.AreEqual(sides | down, Flags("Lava"), "the side of a step to lower lava");
        }

        /// <summary>
        ///     The links the game made (AD-400) against those of the count's plain fill, for every loaded chunk.
        /// </summary>
        /// <returns>How many partitions count now, that is, are neither unknown nor waiting for their mesh.</returns>
        private static int CheckLinks(VoxelWorld world){
            var defs = DataImporter.Instance.VoxelRegistry.GetVoxelGenData().VoxelRenderDefs;
            NativeArray<byte> blocking = new(ushort.MaxValue + 1, Allocator.Persistent);
            for (int i = 0; i < defs.Length; i++) blocking[i] = (byte)(VoxelViewTable.BlocksView(defs[i]) ? 1 : 0);
            NativeArray<ushort> voxels = new(VoxelsPerChunk, Allocator.Persistent);
            NativeArray<ulong> links = new(PartitionsPerChunk, Allocator.Persistent);
            NativeArray<byte> closed = new(PartitionWidth * PartitionHeight * PartitionDepth, Allocator.Persistent);
            NativeArray<int> stack = new(closed.Length, Allocator.Persistent);
            NativeReference<int> sides = new(Allocator.Persistent);
            int counting = 0, partial = 0;
            try{
                int2 centre = WorldToChunkPos((int3)math.floor((float3)world.FocusTransform.position));
                int radius = world.Settings.Chunk.LoadDistance;
                for (int x = -radius; x <= radius; x++)
                for (int z = -radius; z <= radius; z++){
                    if (!world.ChunkManager.TryGetChunk(centre + new int2(x, z), out Chunk chunk)) continue;
                    int at = 0;
                    foreach (var node in chunk.VoxelData.GetData().Internal)
                        for (; at < node.Count; at++) voxels[at] = node.Value;
                    new PartitionLinksJob{
                        Voxels = voxels, Blocking = blocking, Links = links, From = new int3(-1), FromSides = sides, Closed = closed, Stack = stack
                    }.Run();
                    for (int y = 0; y < PartitionsPerChunk; y++){
                        int3 partition = new(chunk.Position.x, y, chunk.Position.y);
                        Assert.AreEqual(links[y], chunk.VoxelData.Links[y] & PartitionLinks.Open, $"partition {partition}");
                        if (links[y] != 0 && links[y] != PartitionLinks.Open) partial++;
                        if (world.ChunkManager.ViewLinksOf(partition) != PartitionLinks.Unknown) counting++;
                    }
                }
            }
            finally{
                blocking.Dispose();
                voxels.Dispose();
                links.Dispose();
                closed.Dispose();
                stack.Dispose();
                sides.Dispose();
            }

            Assert.Greater(partial, 0, "partitions with some sides joined");
            return counting;
        }

        /// <summary>
        ///     Breaking and placing a block at a partition border while the world draws: both partitions are open from the
        ///     edit on and close again with their new meshes, with the links of the voxels as they are then.
        /// </summary>
        [UnityTest]
        [Timeout(180000)]
        public IEnumerator TheLinks_OpenWithAnEdit_AndCloseWithItsMesh(){
            VoxelWorld world = VoxelWorld.Instance;
            yield return AllocationTests.WaitForFocusColumn(world, 45f, true);
            float deadline = Time.realtimeSinceStartup + 120f;
            while (!world.PipelineIdle && Time.realtimeSinceStartup < deadline) yield return null;
            for (int i = 0; i < 20; i++) yield return null;
            Assert.Greater(CheckLinks(world), 100, "partitions whose links count");
            CheckReaches();

            // the last cell of the focus chunk's lowest rock partition along x
            int2 chunkPos = WorldToChunkPos((int3)math.floor((float3)world.FocusTransform.position));
            int3 inside = new(chunkPos.x, 0, chunkPos.y), beside = inside + new int3(1, 0, 0);
            Vector3Int cell = new(chunkPos.x * ChunkWidth + ChunkWidth - 1, 8, chunkPos.y * ChunkDepth + 5);
            ushort old = world.GetVoxel(new int3(cell.x, cell.y, cell.z));
            Assert.IsTrue(VoxelViewTable.BlocksView(DataImporter.Instance.VoxelRegistry.GetVoxelGenData().VoxelRenderDefs[old]), "rock to break");
            try{
                foreach (ushort id in new ushort[]{ 0, old, 0 }){
                    Assert.AreNotEqual(PartitionLinks.Unknown, world.ChunkManager.ViewLinksOf(inside));
                    Assert.AreNotEqual(PartitionLinks.Unknown, world.ChunkManager.ViewLinksOf(beside));
                    world.SetVoxel(id, cell);
                    Assert.AreEqual(PartitionLinks.Unknown, world.ChunkManager.ViewLinksOf(inside), "open in the same frame");
                    Assert.AreEqual(PartitionLinks.Unknown, world.ChunkManager.ViewLinksOf(beside), "and the one beside it");
                    int frames = 0;
                    deadline = Time.realtimeSinceStartup + 30f;
                    while ((world.ChunkManager.ViewLinksOf(inside) == PartitionLinks.Unknown || world.ChunkManager.ViewLinksOf(beside) == PartitionLinks.Unknown) &&
                           Time.realtimeSinceStartup < deadline){
                        yield return null;
                        frames++;
                    }

                    Assert.AreNotEqual(PartitionLinks.Unknown, world.ChunkManager.ViewLinksOf(inside), "closed again");
                    Assert.AreNotEqual(PartitionLinks.Unknown, world.ChunkManager.ViewLinksOf(beside), "closed again beside it");
                    Assert.Greater(frames, 1, "the mesh needs a dispatch and a read-back");
                    CheckLinks(world);
                }
            }
            finally{
                world.SetVoxel(old, cell);
            }
        }

        /// <summary>
        ///     The count at the six places of render-poses.json at draw distance 12, written to Temp/world-report/reach.txt:
        ///     which share of the drawn points each walk leaves out.
        /// </summary>
        [UnityTest]
        [Explicit(PlayModeTestTiers.ReportReason)]
        [Category(PlayModeTestTiers.Report)]
        [Timeout(900000)]
        public IEnumerator ReachCount_AtTheRenderPoses_Report(){
            List<ProbePose> poses = new();
            Assert.IsTrue(ProbePose.TryReadList("Docs/Tools/shots/render-poses.json", poses, out int? seed, out string problem), problem);
            yield return PlayModeFixtures.LoadGameScene(180f, 12);
            VoxelWorld world = VoxelWorld.Instance;
            Assert.AreEqual(seed ?? 0, world.Settings.Seed);
            ICommandView view = null;
            float deadline = Time.realtimeSinceStartup + 120f;
            while (view is not { Released: true } && Time.realtimeSinceStartup < deadline){
                yield return null;
                view = CommandConsole.Active?.Context.Get<ICommandView>();
            }

            Assert.IsNotNull(view);
            Assert.IsTrue(CommandConsole.Active.Context.Get<ICommandMovement>().TrySetMode("spectator"));
            StringBuilder text = new($"draw distance {world.DrawDistance}; per place and layer: points in the frustum; left out by the straight walk " +
                                     "in the frustum, by the one in a wider frustum, by the one in all directions\n");
            foreach (ProbePose pose in poses){
                view.SetView(pose.Eye, pose.Yaw, pose.Pitch);
                int3 column = new(Mathf.FloorToInt(pose.Eye.x), 0, Mathf.FloorToInt(pose.Eye.z));
                deadline = Time.realtimeSinceStartup + 120f;
                int quiet = 0;
                while (quiet < 20 && Time.realtimeSinceStartup < deadline){
                    yield return null;
                    quiet = world.PipelineIdle && world.IsChunkLoaded(column) ? quiet + 1 : 0;
                }

                Assert.AreEqual(20, quiet, $"{pose.Name} is built");
                CheckLinks(world);
                view.Camera.aspect = 16f / 9f; // a run without a window has another shape
                ReachCount.Result c = ReachCount.Count(world, VoxelWorldRenderer.Instance, view.Camera);
                view.Camera.ResetAspect();
                text.AppendLine($"{pose.Name}: {c.InView} partitions in view; reached {c.StraightReached} / {c.WideReached} / {c.PartitionReached}" +
                                (c.NoView ? "; NO VIEW" : ""));
                string[] names ={ "solid", "transparent", "foliage", "cut-out" };
                for (int l = 0; l < c.Layers.Length; l++){
                    ReachCount.Layer layer = c.Layers[l];
                    float Out(long points) => layer.ViewPoints > 0 ? 100f * (layer.ViewPoints - points) / layer.ViewPoints : 0f;
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,-12}{1,10} {2,6:0.0} % {3,6:0.0} % {4,6:0.0} %", names[l],
                        layer.ViewPoints, Out(layer.StraightPoints), Out(layer.WidePoints), Out(layer.PartitionPoints)));
                }
            }

            Directory.CreateDirectory("Temp/world-report");
            File.WriteAllText("Temp/world-report/reach.txt", text.ToString());
            Debug.Log(text.ToString());
        }
    }
}
