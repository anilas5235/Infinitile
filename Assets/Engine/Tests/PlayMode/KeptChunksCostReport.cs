using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.World.Saves;
using NUnit.Framework;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Debug = UnityEngine.Debug;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What it costs to keep the edited chunks (<see cref="KeptChunks" />), in the running world, once switched off (an edited
    ///     chunk is freed and generated again, as before there were kept ones) and once on, in the order off, on, on, off, the flights twice over. First the unload of
    ///     single chunks on the main thread, the hand-over in it, and the look at the packed ones once a frame; then the frames while the player
    ///     flies away from a built place and back. Prints median, p95 and the longest, and the size of a copy. What a worker needs for one
    ///     chunk: the report in the EditMode fixture <c>KeptChunksTests</c>. A timing run: it needs one focused Editor, and its
    ///     numbers are higher than a player's.
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class KeptChunksCostReport{
        private const int Rounds = 5; // the first is left out
        private const float FlightChunks = 26f, ChunksPerSecond = 3f; // out of the draw distance and the pool, and back

        private static readonly int Keep = StageClock.Register("Voxel.Chunk.Keep"), Unload = StageClock.Register("Voxel.Chunk.Unload");
        private static readonly bool[] Order ={ false, true, true, false };

        private readonly List<string> _lines = new();
        private readonly List<int2> _chunks = new();
        private VoxelWorld _world;
        private KeptChunks _kept;
        private ushort _stone;
        private int _edits;

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator KeepingChunks_Cost(){
            yield return PlayModeFixtures.LoadGameScene();
            _world = VoxelWorld.Instance;
            _kept = _world.Kept;
            Assert.IsTrue(DataImporter.Instance.VoxelRegistry.TryGetId("std:Stone", out _stone));
            for (int x = -3; x <= 3; x++)
            for (int z = -3; z <= 3; z++)
                _chunks.Add(_world.Focus.Pos.xz + new int2(x, z));
            _lines.Add($"draw distance {_world.DrawDistance}, Burst {BurstCompiler.Options.EnableBurstCompilation}, its safety checks {BurstCompiler.Options.EnableBurstSafetyChecks}");

            Transform player = _world.FocusTransform.root;
            Vector3 start = player.position;
            List<MonoBehaviour> paused = player.GetComponentsInChildren<MonoBehaviour>().Where(b => b.enabled).ToList();
            foreach (MonoBehaviour behaviour in paused) behaviour.enabled = false; // they would hold the player or let it fall
            int vSync = QualitySettings.vSyncCount, cap = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            try{
                yield return Unloads();
                yield return Flight(player, start, false, false); // the first one over new land is slower than any other
                foreach (bool on in Order.Concat(Order)) yield return Flight(player, start, on);
            }
            finally{
                StageClock.Stop();
                QualitySettings.vSyncCount = vSync;
                Application.targetFrameRate = cap;
                player.position = start;
                foreach (MonoBehaviour behaviour in paused) behaviour.enabled = true;
                _world.ChunkManager.Kept = _world.Scheduler.DataJobs.Kept = _kept;
            }

            _world.Regenerate(keepEdits: false);
            yield return Quiet();
            foreach (string line in _lines){
                Debug.Log("KeptChunksCostReport " + line);
                TestContext.WriteLine(line);
            }
        }

        private IEnumerator Unloads(){
            Dictionary<string, List<double>> times = new();
            void Add(string what, double ms){
                if (!times.TryGetValue(what, out List<double> list)) times.Add(what, list = new List<double>());
                list.Add(ms * 1000);
            }

            double bytes = 0;
            StageClock.Start();
            foreach (bool on in Order){
                Use(on);
                for (int round = 0; round < Rounds; round++){
                    yield return Quiet();
                    Edit();
                    yield return Quiet();
                    foreach (int2 chunk in _chunks){
                        float keep = StageClock.Milliseconds(Keep), unload = StageClock.Milliseconds(Unload);
                        Assert.IsTrue(_world.ChunkManager.UnloadChunk(chunk));
                        Assert.AreEqual(on, _kept.HasCopy(chunk));
                        if (round == 0) continue;
                        Add($"unload of an edited chunk, {Name(on)}", StageClock.Milliseconds(Unload) - unload);
                        if (on) Add("of it the hand-over to the packing", StageClock.Milliseconds(Keep) - keep);
                    }

                    if (!on) continue;
                    long start = Stopwatch.GetTimestamp();
                    _kept.Update();
                    if (round > 0) Add($"the look at {_chunks.Count} chunks that left, once a frame", (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
                    float deadline = Time.realtimeSinceStartup + 10f;
                    while (_kept.IsPacking && Time.realtimeSinceStartup < deadline) _kept.Update();
                    bytes = (double)_kept.Bytes / _kept.CopyCount;
                }
            }

            StageClock.Stop();
            _lines.Add(FormattableString.Invariant($"a copy takes {bytes / 1024:F1} KB; {KeptChunks.ShippedMaxBytes >> 20} MB hold {KeptChunks.ShippedMaxBytes / bytes:F0}"));
            foreach ((string what, List<double> list) in times){
                list.Sort();
                _lines.Add(FormattableString.Invariant($"{what}: median {list[list.Count / 2]:F1} µs, p95 {list[(int)(list.Count * 0.95)]:F1} µs, longest {list[^1]:F1} µs ({list.Count})"));
            }
        }

        /// <summary>The frames of a flight away from the built place and back, over chunks that all leave memory and return.</summary>
        private IEnumerator Flight(Transform player, Vector3 start, bool on, bool counts = true){
            Use(on);
            yield return Quiet();
            Edit();
            yield return Quiet();
            List<double> frames = new(20000);
            bool left = false;
            float length = 2f * FlightChunks / ChunksPerSecond, began = Time.realtimeSinceStartup;
            for (float time = 0f; time < length; time = Time.realtimeSinceStartup - began){
                player.position = start + new Vector3(ChunkWidth * ChunksPerSecond * math.min(time, length - time), 0f, 0f);
                yield return null;
                frames.Add(Time.unscaledDeltaTime * 1000.0);
                left |= !_world.ChunkManager.IsChunkLoaded(_chunks[^1]);
            }

            player.position = start;
            yield return Quiet();
            Assert.IsTrue(left, "the built place left memory");
            Assert.AreEqual(on, _world.GetVoxel(Cell(_chunks[^1])) == _stone, "it is there again, only when it was kept");
            if (!counts) yield break;
            frames.Sort();
            _lines.Add(FormattableString.Invariant(
                $"flight, {Name(on)}: median {frames[frames.Count / 2]:F2} ms, p95 {frames[(int)(frames.Count * 0.95)]:F2}, p99 {frames[(int)(frames.Count * 0.99)]:F2}, longest {frames[^1]:F2}; {frames.Count(f => f > 8.33)} over 8.33, {frames.Count(f => f > 16.7)} over 16.7 of {frames.Count}"));
        }

        private static string Name(bool on){
            return on ? "kept" : "not kept";
        }

        /// <summary>Keeps edited chunks from now on, or drops every edit when it leaves memory. Nothing may be loading.</summary>
        private void Use(bool on){
            _kept.Clear();
            _world.ChunkManager.Kept = _world.Scheduler.DataJobs.Kept = on ? _kept : null;
        }

        private int3 Cell(int2 chunk){
            return new int3(chunk.x * ChunkWidth + 5, 400 + _edits, chunk.y * ChunkDepth + 5);
        }

        private void Edit(){
            _edits++;
            foreach (int2 chunk in _chunks) Assert.IsTrue(_world.ChunkManager.SetVoxel(_stone, Cell(chunk)));
        }

        private IEnumerator Quiet(){
            float deadline = Time.realtimeSinceStartup + 60f;
            for (int quiet = 0; quiet < 10; quiet = _world.PipelineIdle && !_kept.IsPacking ? quiet + 1 : 0){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the world does not come to rest");
                yield return null;
            }
        }
    }
}
