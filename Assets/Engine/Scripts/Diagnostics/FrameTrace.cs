using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.World;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.LowLevel;
using PlayerLoopPhases = UnityEngine.PlayerLoop;

namespace Engine.Scripts.Diagnostics{
    /// <summary>
    ///     What every frame of a measurement did (AD-385): its time, the time of each phase of Unity's player loop, the
    ///     time and calls of every <see cref="StageMarker" />, the builds, copies and uploads, the scheduler's stage and
    ///     queues, and the GPU, main and render thread times where the player was built with frame timing stats.
    ///     Everything goes into arrays made before the first frame; the file is written when the caller asks, after the
    ///     measured frames. The hooks sit in the player loop only between <see cref="Begin" /> and <see cref="End" />.
    ///     <para>
    ///         A row runs from the start of the loop's Initialization phase, right after Unity took the frame's time, to
    ///         the same point of the next frame, so a row's work and its milliseconds belong together. A row without a
    ///         frame timing has empty cells there.
    ///     </para>
    /// </summary>
    internal sealed class FrameTrace{
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The phases of the player loop in their order; a row starts with the second one.</summary>
        private static readonly Type[] LoopPhases ={
            typeof(PlayerLoopPhases.TimeUpdate), typeof(PlayerLoopPhases.Initialization),
            typeof(PlayerLoopPhases.EarlyUpdate), typeof(PlayerLoopPhases.FixedUpdate),
            typeof(PlayerLoopPhases.PreUpdate), typeof(PlayerLoopPhases.Update),
            typeof(PlayerLoopPhases.PreLateUpdate), typeof(PlayerLoopPhases.PostLateUpdate)
        };

        /// <summary>
        ///     Systems inside the phases that are timed on their own: waiting for the last frame's present, the physics
        ///     step, the canvases, the renderers' update, the cameras' rendering, and handing the frame over.
        /// </summary>
        private static readonly Type[] LoopParts ={
            typeof(PlayerLoopPhases.TimeUpdate.WaitForLastPresentationAndUpdateTime),
            typeof(PlayerLoopPhases.FixedUpdate.PhysicsFixedUpdate),
            typeof(PlayerLoopPhases.PostLateUpdate.PlayerUpdateCanvases),
            typeof(PlayerLoopPhases.PostLateUpdate.UpdateAllRenderers),
            typeof(PlayerLoopPhases.PostLateUpdate.PlayerEmitCanvasGeometry),
            typeof(PlayerLoopPhases.PostLateUpdate.FinishFrameRendering),
            typeof(PlayerLoopPhases.PostLateUpdate.PresentAfterDraw)
        };

        private const int RowStart = 1;

        /// <summary>Marks the systems this class puts into the player loop.</summary>
        private struct Hook{ }

        private struct Row{
            internal long Start; // Stopwatch ticks
            internal float Ms, FocusX;
            internal byte Phase;
            internal sbyte Stage;
            internal int FramesCut, Collections, StoreGrows, Waiting, InFlight;
            internal int DataQueue, LightQueue, MeshQueue;
            internal int Reached, Came, Went; // partitions the view comes to; those that were not and no longer are among them
        }

        /// <summary>One frame of <see cref="FrameTimingManager" />, which hands it out some frames late.</summary>
        private struct Timing{
            internal ulong Start;
            internal float Cpu, Main, MainWait, Render, Gpu;
            internal float Submit, Present, Done; // ms after the start
        }

        private readonly Row[] _rows;
        private readonly Timing[] _timings;
        private readonly float[] _loopMs; // capacity x phases
        private readonly float[] _partMs; // capacity x parts
        private readonly float[] _markerMs; // capacity x markers
        private readonly ushort[] _markerCalls;
        private readonly int[] _counts; // capacity x StageCount
        private readonly int _markers;
        private readonly List<string> _phases = new();
        private readonly FrameTiming[] _latest = new FrameTiming[1];

        private VoxelWorld _world;
        private bool _active, _frameTiming;
        private double _msPerStamp;
        private int _rowCount, _timingCount, _current; // the row being filled, -1 before the first
        private long _phaseStart, _partStart;
        private int _phase;

        // What the view came to in the row before
        private uint[] _reachedBits = Array.Empty<uint>();
        private int2 _reachedOrigin;
        private int _reachedWidth; // 0: nothing was left out

        /// <param name="capacity">Most frames of one measurement; later ones are counted, not kept.</param>
        internal FrameTrace(int capacity){
            // the markers register when their class is first used
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(VoxelProfilerMarkers).TypeHandle);
            _markers = StageClock.Names.Count;
            _rows = new Row[capacity];
            _timings = new Timing[capacity];
            _loopMs = new float[capacity * LoopPhases.Length];
            _partMs = new float[capacity * LoopParts.Length];
            _markerMs = new float[capacity * _markers];
            _markerCalls = new ushort[capacity * _markers];
            _counts = new int[capacity * (int)StageCount.Length];
        }

        /// <summary>Whole frames kept.</summary>
        internal int Frames => _rowCount;

        /// <summary>Frames after the capacity was used up.</summary>
        internal int Lost{ get; private set; }

        /// <summary>True when Unity takes frame timings here: a player needs to be built with them.</summary>
        internal bool TakesTimings => _frameTiming;

        /// <summary>Frame timings Unity handed out since <see cref="Begin" />.</summary>
        internal int TimingsTaken => _timingCount;

        /// <summary>Rows with a CPU and with a GPU time in the file <see cref="Write" /> wrote last.</summary>
        internal (int cpu, int gpu) TimedRows{ get; private set; }

        /// <summary>True between <see cref="Begin" /> and <see cref="End" />.</summary>
        internal bool Active => _active;

        /// <summary>Starts tracing <paramref name="world" /> from the next frame on; forgets what was traced before.</summary>
        internal void Begin(VoxelWorld world, string phase){
            End();
            _world = world;
            _rowCount = _timingCount = Lost = 0;
            _current = -1;
            _phase = -1;
            _reachedWidth = 0;
            _phases.Clear();
            // written once, so the first frames do not pay for memory the system has not handed out yet
            Array.Clear(_rows, 0, _rows.Length);
            Array.Clear(_timings, 0, _timings.Length);
            Array.Clear(_loopMs, 0, _loopMs.Length);
            Array.Clear(_partMs, 0, _partMs.Length);
            Array.Clear(_markerMs, 0, _markerMs.Length);
            Array.Clear(_markerCalls, 0, _markerCalls.Length);
            Array.Clear(_counts, 0, _counts.Length);
            BeginPhase(phase);
            _frameTiming = FrameTimingManager.IsFeatureEnabled();
            ulong frequency = _frameTiming ? FrameTimingManager.GetCpuTimerFrequency() : 0;
            _msPerStamp = frequency > 0 ? 1000.0 / frequency : 0.0;
            SetHooks(true);
            StageClock.Start();
            _active = true;
        }

        /// <summary>The rows from the running frame on belong to the phase <paramref name="name" />.</summary>
        internal void BeginPhase(string name){
            _phases.Add(name);
            if (_active && _current >= 0) _rows[_current].Phase = (byte)(_phases.Count - 1); // its row is open already
        }

        /// <summary>Stops tracing and takes the hooks out of the player loop.</summary>
        internal void End(){
            if (!_active) return;
            _active = false;
            StageClock.Stop();
            SetHooks(false);
        }

        // ── The player loop ──────────────────────────────────────────────────

        private void SetHooks(bool on){
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            PlayerLoopSystem[] phases = loop.subSystemList;
            if (phases == null) return;
            for (int i = 0; i < phases.Length; i++){
                List<PlayerLoopSystem> systems = new(phases[i].subSystemList ?? Array.Empty<PlayerLoopSystem>());
                systems.RemoveAll(s => s.type == typeof(Hook));
                int index = Array.IndexOf(LoopPhases, phases[i].type);
                for (int s = on ? systems.Count - 1 : -1; s >= 0; s--){
                    int part = Array.IndexOf(LoopParts, systems[s].type);
                    if (part < 0) continue;
                    systems.Insert(s + 1, new PlayerLoopSystem{ type = typeof(Hook), updateDelegate = () => EndPart(part) });
                    systems.Insert(s, new PlayerLoopSystem{ type = typeof(Hook), updateDelegate = BeginPart });
                }

                if (on && index >= 0)
                    systems.Insert(0, new PlayerLoopSystem{ type = typeof(Hook), updateDelegate = () => OnPhase(index) });
                phases[i].subSystemList = systems.ToArray();
            }

            loop.subSystemList = phases;
            PlayerLoop.SetPlayerLoop(loop);
        }

        private void OnPhase(int phase){
            if (!_active) return;
            long now = Stopwatch.GetTimestamp();
            if (_phase >= 0 && _current >= 0)
                _loopMs[_current * LoopPhases.Length + _phase] += (now - _phaseStart) * (1000f / Stopwatch.Frequency);
            _phase = phase;
            _phaseStart = now;
            if (phase != RowStart) return;
            CloseRow();
            OpenRow(now);
        }

        private void BeginPart(){
            _partStart = Stopwatch.GetTimestamp();
        }

        private void EndPart(int part){
            if (_active && _current >= 0) // a phase can run more than once a frame
                _partMs[_current * LoopParts.Length + part] += (Stopwatch.GetTimestamp() - _partStart) * (1000f / Stopwatch.Frequency);
        }

        private void OpenRow(long now){
            StageClock.Clear();
            if (_rowCount >= _rows.Length){
                _current = -1;
                Lost++;
                return;
            }

            _current = _rowCount;
            _rows[_current].Start = now;
            _rows[_current].Phase = (byte)(_phases.Count - 1);
        }

        private void CloseRow(){
            if (_current < 0) return;
            ref Row row = ref _rows[_current];
            row.Ms = Time.unscaledDeltaTime * 1000f;
            for (int m = 0; m < _markers; m++){
                int calls = StageClock.Calls(m);
                if (calls == 0) continue;
                _markerMs[_current * _markers + m] = StageClock.Milliseconds(m);
                _markerCalls[_current * _markers + m] = (ushort)Mathf.Min(calls, ushort.MaxValue);
            }

            for (int c = 0; c < (int)StageCount.Length; c++)
                _counts[_current * (int)StageCount.Length + c] = (int)Math.Min(StageClock.Count((StageCount)c), int.MaxValue);
            row.Collections = GC.CollectionCount(0);
            if (_world && _world.Scheduler is{ } scheduler){
                row.FocusX = _world.FocusTransform ? _world.FocusTransform.position.x : 0f;
                row.Stage = (sbyte)scheduler.LastStage;
                row.FramesCut = scheduler.Budget.FramesCut;
                row.DataQueue = scheduler.DataQueueCount;
                row.LightQueue = scheduler.LightQueueCount;
                row.MeshQueue = scheduler.MeshQueueCount;
            }

            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            if (renderer){
                row.StoreGrows = renderer.IntervalStoreGrowCount;
                row.Waiting = renderer.PendingBuildCount;
                row.InFlight = renderer.InFlightBuildCount;
                ReadReached(renderer, ref row);
            }

            if (_frameTiming) ReadTiming();
            _rowCount++;
        }

        private void ReadReached(VoxelWorldRenderer renderer, ref Row row){
            if (!renderer.TryGetReachedBits(out NativeArray<uint>.ReadOnly bits, out int2 origin, out int width)){
                _reachedWidth = 0;
                return;
            }

            renderer.GetReachedPartitions(out row.Reached, out int _);
            if (_reachedBits.Length != bits.Length) _reachedBits = new uint[bits.Length]; // once per world
            if (_reachedWidth == width) (row.Came, row.Went) = CountChanges(_reachedBits, _reachedOrigin, bits, origin, width);
            bits.CopyTo(_reachedBits);
            _reachedOrigin = origin;
            _reachedWidth = width;
        }

        /// <summary>
        ///     The partitions that came to a set and that left it, over the chunk columns that lie in both squares. A square
        ///     has <paramref name="width" /> columns to a side, one uint each, x · width + z from its origin.
        /// </summary>
        internal static (int came, int went) CountChanges(uint[] before, int2 beforeOrigin, NativeArray<uint>.ReadOnly now,
            int2 nowOrigin, int width){
            int2 shift = nowOrigin - beforeOrigin;
            int came = 0, went = 0;
            for (int x = math.max(0, -shift.x); x < math.min(width, width - shift.x); x++)
            for (int z = math.max(0, -shift.y); z < math.min(width, width - shift.y); z++){
                uint current = now[x * width + z], was = before[(x + shift.x) * width + z + shift.y];
                if (current == was) continue;
                came += math.countbits(current & ~was);
                went += math.countbits(was & ~current);
            }

            return (came, went);
        }

        private void ReadTiming(){
            FrameTimingManager.CaptureFrameTimings();
            if (_timingCount >= _timings.Length || FrameTimingManager.GetLatestTimings(1, _latest) != 1) return;
            FrameTiming t = _latest[0];
            if (_timingCount > 0 && _timings[_timingCount - 1].Start == t.frameStartTimestamp) return;
            _timings[_timingCount++] = new Timing{
                Start = t.frameStartTimestamp, Cpu = (float)t.cpuFrameTime, Main = (float)t.cpuMainThreadFrameTime,
                MainWait = (float)t.cpuMainThreadPresentWaitTime, Render = (float)t.cpuRenderThreadFrameTime,
                Gpu = (float)t.gpuFrameTime, Submit = After(t.firstSubmitTimestamp), Present = After(t.cpuTimePresentCalled),
                Done = After(t.cpuTimeFrameComplete)
            };

            float After(ulong stamp){
                return stamp > t.frameStartTimestamp ? (float)((stamp - t.frameStartTimestamp) * _msPerStamp) : 0f;
            }
        }

        // ── The file ─────────────────────────────────────────────────────────

        /// <summary>
        ///     Writes the rows as CSV; empty cells are 0. The counters that only grow (cut frames, collections, store
        ///     grows) are written as the row's own share. The clock is the system's at the row's start, in ticks as Windows
        ///     stamps its own recordings, so that these can be laid beside the rows. A frame of the frame timing stats goes to the row that starts
        ///     where Unity stamped it.
        /// </summary>
        internal void Write(string path){
            int[] timingOf = MatchTimings();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
            using StreamWriter file = new(path, false, new UTF8Encoding(false), 1 << 16);
            StringBuilder line = new(2048);
            line.Append("phase,frame,seconds,ms,x,stage,cut,gc,store_grows,builds_waiting,builds_in_flight,data_queue," +
                        "light_queue,mesh_queue,reached,reached_came,reached_went,clock,cpu_ms,main_ms,main_wait_ms,render_ms,gpu_ms,submit_at,present_at,done_at");
            foreach (Type phase in LoopPhases) line.Append(",loop ").Append(phase.Name);
            foreach (Type part in LoopParts) line.Append(",loop ").Append(part.DeclaringType?.Name).Append('.').Append(part.Name);
            for (int c = 0; c < (int)StageCount.Length; c++) line.Append(",n ").Append((StageCount)c);
            for (int m = 0; m < _markers; m++)
                line.Append(',').Append(StageClock.Names[m]).Append(" ms,").Append(StageClock.Names[m]).Append(" n");
            file.WriteLine(line);

            int cpuRows = 0, gpuRows = 0;
            long ahead = SystemClockAhead();
            for (int i = 0; i < _rowCount; i++){
                Row row = _rows[i], before = i > 0 ? _rows[i - 1] : row;
                line.Clear();
                line.Append(_phases[row.Phase]);
                Cell(line, i);
                line.Append(',').Append(((row.Start - _rows[0].Start) / (double)Stopwatch.Frequency).ToString("0.0000", Inv));
                Cell(line, row.Ms);
                line.Append(',').Append(row.FocusX.ToString("0.0", Inv)).Append(',').Append(row.Stage);
                Cell(line, row.FramesCut - before.FramesCut);
                Cell(line, row.Collections - before.Collections);
                Cell(line, row.StoreGrows - before.StoreGrows);
                Cell(line, row.Waiting);
                Cell(line, row.InFlight);
                Cell(line, row.DataQueue);
                Cell(line, row.LightQueue);
                Cell(line, row.MeshQueue);
                Cell(line, row.Reached);
                Cell(line, row.Came);
                Cell(line, row.Went);
                line.Append(',').Append(row.Start + ahead);
                Timing timing = timingOf[i] >= 0 ? _timings[timingOf[i]] : default;
                if (timing.Cpu > 0f) cpuRows++;
                if (timing.Gpu > 0f) gpuRows++;
                Cell(line, timing.Cpu);
                Cell(line, timing.Main);
                Cell(line, timing.MainWait);
                Cell(line, timing.Render);
                Cell(line, timing.Gpu);
                Cell(line, timing.Submit);
                Cell(line, timing.Present);
                Cell(line, timing.Done);
                for (int p = 0; p < LoopPhases.Length; p++) Cell(line, _loopMs[i * LoopPhases.Length + p]);
                for (int p = 0; p < LoopParts.Length; p++) Cell(line, _partMs[i * LoopParts.Length + p]);
                for (int c = 0; c < (int)StageCount.Length; c++) Cell(line, _counts[i * (int)StageCount.Length + c]);
                for (int m = 0; m < _markers; m++){
                    Cell(line, _markerMs[i * _markers + m]);
                    Cell(line, _markerCalls[i * _markers + m]);
                }

                file.WriteLine(line);
            }

            TimedRows = (cpuRows, gpuRows);
        }

        /// <summary>
        ///     What to say about the frame timings of a trace: how many rows have them, and a warning when fewer than
        ///     half do although Unity takes them. Some frames always miss one, but never most of them.
        /// </summary>
        internal static (string text, bool bad) DescribeTimings(bool taken, int rows, int cpu, int gpu){
            if (!taken) return ("no CPU and GPU times, the player was built without frame timing stats", false);
            string text = string.Format(Inv, "CPU time in {0} and GPU time in {1} of {2} rows", cpu, gpu, rows);
            bool bad = rows > 0 && (cpu < 0.5f * rows || gpu < 0.5f * rows);
            return (bad ? "WARNING: only " + text + "; do not judge the waits from this trace" : text, bad);
        }

        /// <summary>Per row the index of its frame timing, or -1.</summary>
        private int[] MatchTimings(){
            ulong frequency = _frameTiming ? FrameTimingManager.GetCpuTimerFrequency() : 0;
            // without a frequency the stamps cannot be placed; no timing is better than one in the wrong row
            long[] rows = new long[_rowCount], timings = new long[frequency > 0 ? _timingCount : 0];
            double toTicks = frequency > 0 ? Stopwatch.Frequency / (double)frequency : 0.0;
            long ahead = SystemClockAhead();
            for (int r = 0; r < rows.Length; r++) rows[r] = _rows[r].Start + ahead;
            for (int t = 0; t < timings.Length; t++) timings[t] = (long)(_timings[t].Start * toTicks);
            int[] match = MatchTimings(rows, timings, 2 * Stopwatch.Frequency);
            float[] ms = new float[rows.Length], cpu = new float[rows.Length];
            for (int r = 0; r < rows.Length; r++){
                ms[r] = _rows[r].Ms;
                cpu[r] = match[r] >= 0 ? _timings[match[r]].Cpu : 0f;
            }

            if (!SitOneRowLate(ms, cpu)) return match;
            for (int r = 0; r < match.Length; r++) match[r] = r + 1 < match.Length ? match[r + 1] : -1;
            return match;
        }

        /// <summary>
        ///     True when the timings' CPU times follow the row before theirs better than their own. Unity stamps a frame
        ///     right at the start of its row, in the Editor a moment before it and in a player with a window a moment after
        ///     it, so by the stamp alone a player's timings all come one row late.
        /// </summary>
        /// <param name="ms">Per row its time.</param>
        /// <param name="cpu">Per row the CPU time of its timing, 0 without one.</param>
        internal static bool SitOneRowLate(float[] ms, float[] cpu){
            double own = 0.0, before = 0.0; // sums, not medians: among steady frames only the few slow ones tell
            for (int r = 1; r < ms.Length; r++){
                if (cpu[r] <= 0f) continue;
                own += Math.Abs(cpu[r] - ms[r]);
                before += Math.Abs(cpu[r] - ms[r - 1]);
            }

            return before < own;
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceCounter(out long count);

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceFrequency(out long perSecond);

        /// <summary>The system's clock in <see cref="Stopwatch" />'s ticks, or -1.</summary>
        internal static long SystemClock(){
            if (!QueryPerformanceFrequency(out long perSecond) || perSecond <= 0 || !QueryPerformanceCounter(out long count)) return -1;
            return perSecond == Stopwatch.Frequency ? count : (long)(count * (Stopwatch.Frequency / (double)perSecond));
        }
#endif

        /// <summary>
        ///     How many of its own ticks <see cref="Stopwatch" /> is behind the system's clock, with which Unity stamps a
        ///     frame. On Windows Mono's Stopwatch starts at 0 with the program and the system's clock with the machine.
        ///     Elsewhere both are taken as the same clock.
        /// </summary>
        internal static long SystemClockAhead(){
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            long ahead = 0, shortest = long.MaxValue;
            for (int i = 0; i < 16; i++){ // the closest pair of reads: the thread may lose its core between two
                long before = Stopwatch.GetTimestamp();
                long system = SystemClock();
                if (system < 0) return 0;
                long after = Stopwatch.GetTimestamp();
                if (after - before >= shortest) continue;
                shortest = after - before;
                ahead = system - before - shortest / 2;
            }

            return ahead;
#else
            return 0;
#endif
        }

        /// <summary>
        ///     Per row the last timing that starts after the row before it and not after the row itself, or -1. The last,
        ///     because the first row also gets the frames from before the trace, which come late.
        /// </summary>
        /// <param name="rowStarts">When each row starts, ascending.</param>
        /// <param name="timingStarts">When each timed frame starts, ascending, on the same clock.</param>
        /// <param name="oldest">A timing this much older than the first row is left out.</param>
        internal static int[] MatchTimings(long[] rowStarts, long[] timingStarts, long oldest){
            int[] match = new int[rowStarts.Length];
            Array.Fill(match, -1);
            int row = 0;
            for (int t = 0; t < timingStarts.Length; t++){
                if (rowStarts.Length > 0 && timingStarts[t] < rowStarts[0] - oldest) continue;
                while (row < rowStarts.Length && rowStarts[row] < timingStarts[t]) row++;
                if (row < rowStarts.Length) match[row] = t;
            }

            return match;
        }

        private static void Cell(StringBuilder line, int value){
            line.Append(',');
            if (value != 0) line.Append(value);
        }

        private static void Cell(StringBuilder line, float value){
            line.Append(',');
            if (value != 0f) line.Append(value.ToString("0.####", Inv));
        }

        /// <summary>The traced rows' own milliseconds and the sum of their player loop phases, for the tests.</summary>
        internal (float ms, float loopMs) FrameAt(int row){
            float sum = 0f;
            for (int p = 0; p < LoopPhases.Length; p++) sum += _loopMs[row * LoopPhases.Length + p];
            return (_rows[row].Ms, sum);
        }
    }
}
