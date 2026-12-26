using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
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
            FrameTrace trace = new(4096);
            Transform body = PipelineThroughputTests.FlightBody(world.FocusTransform);
            const int frames = 240;
            float[] ms = new float[frames + 8];
            int first = Time.frameCount + 1;
            trace.Begin(world, "fly");
            try{
                yield return null;
                for (int i = 0; i < frames; i++){
                    if (i == frames / 2) trace.BeginPhase("stop");
                    if (i < frames / 2) body.position += new Vector3(1f, 0f, 0f);
                    yield return null;
                    int at = Time.frameCount - first - 1;
                    if (at >= 0 && at < ms.Length) ms[at] = Time.unscaledDeltaTime * 1000f; // the frame before this one
                }
            }
            finally{
                trace.End();
            }

            Assert.IsFalse(File.Exists(path), "nothing is written before Write");
            Assert.IsFalse(StageClock.On);
            Assert.That(trace.Frames, Is.InRange(frames - 3, frames + 3));
            Assert.AreEqual(0, trace.Lost);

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
            float Sum(string column){
                int c = Array.IndexOf(rows[0], column);
                Assert.GreaterOrEqual(c, 0, column);
                return rows.Skip(1).Sum(r => r[c].Length == 0 ? 0f : float.Parse(r[c], CultureInfo.InvariantCulture));
            }

            Assert.AreEqual("fly", rows[1][0]);
            Assert.AreEqual("stop", rows[^1][0]);
            Assert.Greater(Sum("Voxel.Focus.Check n"), 0f, "focus checks");
            Assert.Greater(Sum("n BuildsStarted"), 0f);
            Assert.Greater(Sum("n PointsCopied"), 0f);
            Assert.Greater(Sum("n BytesUploaded"), 0f);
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
            Debug.Log($"reach: {count.Partitions} partitions, {count.InView} in view, plain {count.PlainReached}, straight {count.StraightReached}; " +
                      string.Join("; ", count.Layers.Select(l => $"pages {l.Pages} fill {l.Fill:P0} points {l.Points} drawn {l.ViewPoints} plain {l.PlainPoints} straight {l.StraightPoints}")));
            Assert.IsFalse(count.InsideRock);
            Assert.Greater(count.Layers[0].ViewPoints, 0);
            foreach (ReachCount.Layer l in count.Layers){
                Assert.That(l.Fill, Is.InRange(0f, 1f));
                Assert.LessOrEqual(l.PlainPoints, l.ViewPoints);
                Assert.LessOrEqual(l.StraightPoints, l.PlainPoints);
            }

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
                    (bool plain, bool straight) = count.Reached(partition);
                    if (!plain || !straight) Assert.Fail($"ray {r} passes {cell} in partition {partition}: plain {plain}, straight {straight}");
                    if (ReachCount.Blocks(defs[chunk.VoxelData.GetData().Get(index)])){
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
    }
}
