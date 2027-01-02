using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Engine.Scripts.Data;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.World.Saves;
using NUnit.Framework;
using Saves;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Debug = UnityEngine.Debug;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What a save costs while the player flies and builds (<see cref="KeptChunks.StepSave" />, <see cref="SavedChunks" />), in a
    ///     saved world with a built place of 121 chunks that all change before every save. The player flies out and back,
    ///     and edits something ten times a second while the built place is loaded; in half of the flights one save follows the other, which is far more than the
    ///     game does, in the other half nothing is written. Order without, with, with, without, twice. Prints the frames of both, the
    ///     main thread's part of a save per frame, how long quitting waits and how long the game stands still when the player switches
    ///     to another program (DEC-1363), and what the main thread does when as many chunks as may be
    ///     asked for come from the disk in one frame (<see cref="KeptChunks.MostWants" />), which has no limit per frame. The other
    ///     test has saves with a pause between them, as the game has, and says what else happened in the slow frames. A timing run: it
    ///     needs one focused Editor, and its numbers are higher than a player's.
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class SavedBlocksCostReport{
        private const float FlightChunks = 12f, ChunksPerSecond = 2f;
        private const int Around = 5;

        private static readonly bool[] Order ={ false, true, true, false };

        private readonly List<string> _lines = new();
        private readonly List<int2> _chunks = new();
        private readonly List<double> _steps = new(20000), _waits = new();
        private VoxelWorld _world;
        private ushort _stone;
        private int _edits, _saves;
        private string _folder;
        private Transform _player;

        [UnityTest]
        [Timeout(900000)]
        public IEnumerator SavingWhileBuilding_Cost(){
            yield return Begin();
            Transform player = _player;
            Vector3 start = player.position;
            int vSync = QualitySettings.vSyncCount, cap = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            try{
                yield return Flight(player, start, false, false); // the first one over new land is slower than any other
                foreach (bool on in Order.Concat(Order)) yield return Flight(player, start, on);
            }
            finally{
                QualitySettings.vSyncCount = vSync;
                Application.targetFrameRate = cap;
            }

            foreach (int count in new[]{ 0, 1, 12, _chunks.Count }) yield return SwitchingAway(count);
            yield return Arrivals(player, start);
            _lines.Add($"{_saves} saves; " + Says("the main thread's part of a save in a frame", _steps, 1000, "µs"));
            _lines.Add(Says($"quitting with {_chunks.Count} changed chunks waits", _waits, 1, "ms"));
            yield return End();
        }

        private IEnumerator Begin(){
            _lines.Clear();
            _chunks.Clear();
            _steps.Clear();
            _waits.Clear();
            _edits = _saves = 0;
            _folder = Path.Combine(Path.GetTempPath(), "infinitile-tests-" + Guid.NewGuid().ToString("N"));
            yield return PlayModeFixtures.LoadGameScene();
            WorldSession session = WorldSession.Create(_folder, "Test", 4242);
            AsyncOperation load = GameScene.Load();
            WorldSession.Current = session;
            while (!load.isDone) yield return null;
            yield return null;
            _world = VoxelWorld.Instance;
            WorldSaver.Instance.enabled = false; // the test says when something is saved
            yield return Quiet();
            Assert.IsTrue(DataImporter.Instance.VoxelRegistry.TryGetId("std:Stone", out _stone));
            for (int x = -Around; x <= Around; x++)
            for (int z = -Around; z <= Around; z++)
                _chunks.Add(_world.Focus.Pos.xz + new int2(x, z));
            _lines.Add($"draw distance {_world.DrawDistance}, Burst {BurstCompiler.Options.EnableBurstCompilation}, its safety checks {BurstCompiler.Options.EnableBurstSafetyChecks}");

            _player = _world.FocusTransform.root;
            foreach (MonoBehaviour behaviour in _player.GetComponentsInChildren<MonoBehaviour>()) behaviour.enabled = false; // they would hold the player or let it fall
        }

        private IEnumerator End(){
            WorldSaver.Instance.QuitAnyway();
            AsyncOperation load = GameScene.Load();
            while (!load.isDone) yield return null;
            Directory.Delete(_folder, true);
            foreach (string line in _lines){
                Debug.Log("SavedBlocksCostReport " + line);
                TestContext.WriteLine(line);
            }
        }

        private const float TripSeconds = 28f, SaveEvery = 3.5f, Pause = 2f, SlowFrame = 14f;
        private const int Few = 12;

        private struct Frame{
            internal double At, Ms, Step, SinceWrite; // how long ago the thread began a file, in ms
            internal int Collections, Written, Arrived;
            internal bool Saving;
        }

        private sealed class Trip{
            internal int Changed; // before each save; 0: nothing is saved
            internal readonly List<Frame> Frames = new(12000);
            internal readonly List<(double From, double To)> Saves = new();
        }

        /// <summary>
        ///     One save, then a pause: flights without saves (0), with all chunks changed before each save, and with <see cref="Few" />.
        ///     Each kind is as often early as late. The frames while a save runs are compared with those at the same moments of the
        ///     flights without one.
        /// </summary>
        [UnityTest]
        [Timeout(900000)]
        public IEnumerator SavingNowAndThen_Cost(){
            yield return Begin();
            Vector3 start = _player.position;
            int all = _chunks.Count, arrived = 0, written = 0;
            long wrote = 0;
            void Arrived(Chunk _) => arrived++;
            _world.ChunkDataReady += Arrived;
            WorldSession.Current.Blocks.BeforeWrite = _ => {
                Interlocked.Increment(ref written);
                Interlocked.Exchange(ref wrote, Stopwatch.GetTimestamp());
            };
            int vSync = QualitySettings.vSyncCount, cap = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            List<Trip> trips = new();
            try{
                yield return Fly(new Trip(), TripSeconds / 2f); // does not count
                foreach (int changed in new[]{ 0, all, Few, 0, 0, Few, all, 0 }){
                    Trip trip = new(){ Changed = changed };
                    trips.Add(trip);
                    yield return Fly(trip, TripSeconds);
                }
            }
            finally{
                QualitySettings.vSyncCount = vSync;
                Application.targetFrameRate = cap;
                _world.ChunkDataReady -= Arrived;
            }

            List<Trip> without = trips.Where(trip => trip.Changed == 0).ToList();
            foreach (Trip trip in trips) _lines.Add(Frames($"flight, {Name(trip.Changed)}", trip.Frames));
            foreach (int changed in new[]{ all, Few }){
                List<Trip> with = trips.Where(trip => trip.Changed == changed).ToList();
                List<(double From, double To)> saves = with.SelectMany(trip => trip.Saves).ToList();
                _lines.Add(Says($"a save, {Name(changed)}, takes", saves.Select(save => save.To - save.From).ToList(), 1000, "ms"));
                _lines.Add(Frames($"while a save runs, {Name(changed)}", with.SelectMany(trip => trip.Frames.Where(frame => frame.Saving))));
                _lines.Add(Frames($"the same moments without one, {without.Count} times", saves.SelectMany(save => without.SelectMany(trip => trip.Frames.Where(frame => frame.At >= save.From && frame.At <= save.To)))));
            }

            _lines.Add(Says("the main thread's part of a save in a frame", trips.SelectMany(trip => trip.Frames.Where(frame => frame.Saving)).Select(frame => frame.Step).ToList(), 1000, "µs"));
            List<Frame> every = trips.SelectMany(trip => trip.Frames).ToList();
            _lines.Add($"in all flights: {every.Sum(frame => frame.Written)} files begun, {every.Sum(frame => frame.Collections)} collections, {every.Sum(frame => frame.Arrived)} chunks arrived");
            foreach (Trip trip in trips)
            foreach (Frame frame in trip.Frames.Where(frame => frame.Ms > SlowFrame))
                _lines.Add(FormattableString.Invariant($"slow frame, {Name(trip.Changed)}, at {frame.At:F2} s: {frame.Ms:F2} ms, {(frame.Saving ? "a save runs" : "no save runs")}, its part {frame.Step:F2} ms, {frame.Written} files begun, the last {frame.SinceWrite:F0} ms ago, {frame.Collections} collections, {frame.Arrived} chunks arrived"));
            yield return End();

            IEnumerator Fly(Trip trip, float length){
                foreach (int2 chunk in _chunks) Edit(chunk);
                yield return Quiet();
                Assert.IsTrue(_world.SaveEditsNow(), _world.EditsProblem);
                yield return Quiet();
                double began = Time.realtimeSinceStartupAsDouble, nextEdit = 0, nextSave = 0.5, from = -1;
                int edited = 0;
                for (double time = 0; time < length; time = Time.realtimeSinceStartupAsDouble - began){
                    float leg = TripSeconds / 4f, way = leg - math.abs((float)time % (2f * leg) - leg); // out and back, twice
                    _player.position = start + new Vector3(ChunkWidth * ChunksPerSecond * way, 0f, 0f);
                    if (time >= nextEdit){
                        nextEdit += 0.1;
                        int2 chunk = _chunks[edited++ % Few];
                        if (_world.ChunkManager.IsChunkLoaded(chunk)) Edit(chunk);
                    }

                    Frame frame = new(){ At = time };
                    int collections = GC.CollectionCount(0), arrivedBefore = arrived, writtenBefore = Volatile.Read(ref written);
                    long step = Stopwatch.GetTimestamp();
                    if (time >= nextSave && from < 0){
                        // Counted as changed without an edit: that many meshes at once would hide the save
                        foreach (int2 chunk in _chunks.Take(trip.Changed == Few ? Few : all))
                            if (_world.ChunkManager.IsChunkLoaded(chunk) || _world.Kept.HasCopy(chunk)) _world.Kept.Edited(chunk);
                        if (trip.Changed > 0){
                            _world.SaveEdits(true);
                            from = time;
                        }

                        nextSave += SaveEvery;
                    }

                    frame.Saving = from >= 0;
                    _world.UpdateSaving(); // in every flight, as the game does it
                    frame.Step = (Stopwatch.GetTimestamp() - step) * 1000.0 / Stopwatch.Frequency;
                    yield return null;
                    frame.Ms = Time.unscaledDeltaTime * 1000.0;
                    frame.Collections = GC.CollectionCount(0) - collections;
                    frame.Arrived = arrived - arrivedBefore;
                    frame.Written = Volatile.Read(ref written) - writtenBefore;
                    frame.SinceWrite = (Stopwatch.GetTimestamp() - Interlocked.Read(ref wrote)) * 1000.0 / Stopwatch.Frequency;
                    trip.Frames.Add(frame);
                    if (from < 0 || _world.SavingEdits) continue;
                    double to = Time.realtimeSinceStartupAsDouble - began;
                    trip.Saves.Add((from, to));
                    nextSave = math.max(nextSave, to + Pause);
                    from = -1;
                }

                _player.position = start;
                yield return Quiet();
            }
        }

        private static string Name(int changed){
            return changed == 0 ? "not saving" : $"{changed} changed chunks a save";
        }

        private static string Frames(string what, IEnumerable<Frame> frames){
            List<double> times = frames.Select(frame => frame.Ms).ToList();
            return times.Count == 0 ? what + ": no frame" : Says(what, times, 1, "ms") + $"; {times.Count(f => f > 8.33)} over 8.33, {times.Count(f => f > 16.7)} over 16.7";
        }

        private IEnumerator Flight(Transform player, Vector3 start, bool saves, bool counts = true){
            foreach (int2 chunk in _chunks) Edit(chunk);
            yield return Quiet();
            List<double> frames = new(20000);
            float length = 2f * FlightChunks / ChunksPerSecond, began = Time.realtimeSinceStartup, nextEdit = 0f;
            int edited = 0;
            for (float time = 0f; time < length; time = Time.realtimeSinceStartup - began){
                player.position = start + new Vector3(ChunkWidth * ChunksPerSecond * math.min(time, length - time), 0f, 0f);
                if (time >= nextEdit){
                    nextEdit += 0.1f;
                    int2 chunk = _chunks[edited++ % _chunks.Count];
                    if (_world.ChunkManager.IsChunkLoaded(chunk)) Edit(chunk);
                }

                if (saves){
                    long step = Stopwatch.GetTimestamp();
                    if (!_world.SavingEdits){
                        _world.SaveEdits(true);
                        _saves++;
                    }

                    _world.UpdateSaving();
                    if (counts) _steps.Add((Stopwatch.GetTimestamp() - step) * 1000.0 / Stopwatch.Frequency);
                }

                yield return null;
                frames.Add(Time.unscaledDeltaTime * 1000.0);
            }

            player.position = start;
            yield return Quiet();
            foreach (int2 chunk in _chunks) Edit(chunk);
            long wait = Stopwatch.GetTimestamp();
            Assert.IsTrue(_world.SaveEditsNow(), _world.EditsProblem);
            if (!counts) yield break;
            _waits.Add((Stopwatch.GetTimestamp() - wait) * 1000.0 / Stopwatch.Frequency);
            _lines.Add(Says($"flight, {(saves ? "saving" : "not saving")}", frames, 1, "ms") + $"; {frames.Count(f => f > 8.33)} over 8.33, {frames.Count(f => f > 16.7)} over 16.7");
        }

        /// <summary>The event of the lost focus, with so many chunks changed since the last save.</summary>
        private IEnumerator SwitchingAway(int changed){
            WorldSaver saver = WorldSaver.Instance;
            saver.AwayPause = 0f;
            List<double> times = new();
            for (int round = 0; round < 12; round++){
                for (int i = 0; i < changed; i++) Edit(_chunks[i]);
                yield return Quiet();
                long began = Stopwatch.GetTimestamp();
                saver.SendMessage("OnApplicationFocus", false);
                double time = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                Assert.IsFalse(_world.HasUnsavedEdits(), _world.EditsProblem);
                if (round >= 2) times.Add(time);
                yield return null;
            }

            _lines.Add(Says($"switching away with {changed} changed chunks", times, 1, "ms"));
        }

        /// <summary>
        ///     From far away the built place is asked for as the data stage does it, and all answers are there before the next step
        ///     takes them: the worst that one frame can get.
        /// </summary>
        private IEnumerator Arrivals(Transform player, Vector3 start){
            KeptChunks kept = _world.Kept;
            long clean = kept.MaxCleanBytes;
            kept.MaxCleanBytes = 0; // what the disk has as well leaves memory at once
            player.position = start + new Vector3(ChunkWidth * 60f, 0f, 0f);
            yield return new WaitForSecondsRealtime(1f);
            yield return Quiet();
            List<double> times = new();
            for (int round = 0; round < 12; round++){
                int asked = 0;
                foreach (int2 chunk in _chunks)
                    if (asked < KeptChunks.MostWants && !_world.ChunkManager.IsChunkLoaded(chunk) && !kept.HasCopy(chunk) && kept.WaitsForDisk(chunk)) asked++;
                Assert.AreEqual(KeptChunks.MostWants, asked);
                Thread.Sleep(600);
                long step = Stopwatch.GetTimestamp();
                _world.UpdateSaving();
                double time = (Stopwatch.GetTimestamp() - step) * 1000.0 / Stopwatch.Frequency;
                Assert.AreEqual(asked, _chunks.Count(chunk => kept.HasCopy(chunk)), "all in one step");
                if (round >= 2) times.Add(time); // the first ones are slower than any other
                yield return null;
                yield return null;
            }

            kept.MaxCleanBytes = clean;
            _lines.Add(Says($"{KeptChunks.MostWants} chunks from the disk in one frame", times, 1, "ms"));
        }

        private static string Says(string what, List<double> times, double scale, string unit){
            times.Sort();
            return FormattableString.Invariant(
                $"{what}: median {times[times.Count / 2] * scale:F2} {unit}, p95 {times[(int)(times.Count * 0.95)] * scale:F2}, p99 {times[(int)(times.Count * 0.99)] * scale:F2}, longest {times[^1] * scale:F2} ({times.Count})");
        }

        private void Edit(int2 chunk){
            Assert.IsTrue(_world.ChunkManager.SetVoxel(_stone, new int3(chunk.x * ChunkWidth + _edits % 30, 400 + _edits / 30 % 90, chunk.y * ChunkDepth + 5 + _edits / 2700 % 20)));
            _edits++;
        }

        private IEnumerator Quiet(){
            float deadline = Time.realtimeSinceStartup + 60f;
            for (int quiet = 0; quiet < 10; quiet = _world.PipelineIdle && !_world.Kept.IsPacking ? quiet + 1 : 0){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the world does not come to rest");
                yield return null;
            }
        }
    }
}
