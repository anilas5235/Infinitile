using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Profiling;

namespace Engine.Scripts.Utils{
    /// <summary>
    ///     A <see cref="ProfilerMarker" /> that also adds its time to the <see cref="StageClock" /> while the clock is
    ///     on (AD-385). The profiler's markers are compiled out of a release player; this one is there too, and with the
    ///     clock off it costs one test of a static field. Main thread only.
    /// </summary>
    internal readonly struct StageMarker{
        private readonly ProfilerMarker _marker;
        private readonly int _index;

        internal StageMarker(string name){
            _marker = new ProfilerMarker(name);
            _index = StageClock.Register(name);
        }

        /// <summary>The profiler's marker, for the recorders of the measurement tests.</summary>
        public static implicit operator ProfilerMarker(StageMarker marker){
            return marker._marker;
        }

        /// <summary>Opens the marker until the returned scope is disposed.</summary>
        internal Scope Auto(){
            return new Scope(this);
        }

        internal readonly ref struct Scope{
            private readonly ProfilerMarker.AutoScope _profiler;
            private readonly int _index;
            private readonly long _start; // 0: the clock was off

            internal Scope(in StageMarker marker){
                _profiler = marker._marker.Auto();
                _index = marker._index;
                _start = StageClock.On ? Stopwatch.GetTimestamp() : 0L;
            }

            public void Dispose(){
                if (_start != 0L) StageClock.AddTime(_index, Stopwatch.GetTimestamp() - _start);
                _profiler.Dispose();
            }
        }
    }

    /// <summary>What the pipeline counts for the <see cref="StageClock" />.</summary>
    internal enum StageCount{
        /// <summary>GPU point builds dispatched.</summary>
        BuildsStarted,

        /// <summary>GPU point builds whose points were copied into the render buffers.</summary>
        BuildsFinished,

        /// <summary>Points of the finished builds.</summary>
        PointsCopied,

        /// <summary>Bytes of voxel and light lists sent to the interval store.</summary>
        BytesUploaded,

        Length
    }

    /// <summary>
    ///     Main-thread time and calls per <see cref="StageMarker" />, and the <see cref="StageCount" />s, since the last
    ///     <see cref="Clear" />. Off unless a measurement switches it on: then nothing is timed, counted or allocated.
    ///     Times include the markers opened inside a marker.
    /// </summary>
    internal static class StageClock{
        /// <summary>Most markers the clock has room for.</summary>
        internal const int MaxMarkers = 96;

        private static readonly List<string> MarkerNames = new(MaxMarkers);
        private static readonly long[] Ticks = new long[MaxMarkers];
        private static readonly int[] CallCounts = new int[MaxMarkers];
        private static readonly long[] Counts = new long[(int)StageCount.Length];

        /// <summary>True while a measurement reads the clock.</summary>
        internal static bool On{ get; private set; }

        /// <summary>The markers in the order of their index.</summary>
        internal static IReadOnlyList<string> Names => MarkerNames;

        internal static int Register(string name){
            int index = MarkerNames.IndexOf(name);
            if (index >= 0) return index;
            if (MarkerNames.Count >= MaxMarkers) throw new InvalidOperationException("StageClock.MaxMarkers is too small");
            MarkerNames.Add(name);
            return MarkerNames.Count - 1;
        }

        internal static void Start(){
            Clear();
            On = true;
        }

        internal static void Stop(){
            On = false;
        }

        internal static void Clear(){
            Array.Clear(Ticks, 0, Ticks.Length);
            Array.Clear(CallCounts, 0, CallCounts.Length);
            Array.Clear(Counts, 0, Counts.Length);
        }

        internal static void AddTime(int marker, long ticks){
            Ticks[marker] += ticks;
            CallCounts[marker]++;
        }

        internal static void Add(StageCount count, long amount){
            if (On) Counts[(int)count] += amount;
        }

        internal static float Milliseconds(int marker){
            return Ticks[marker] * (1000f / Stopwatch.Frequency);
        }

        internal static int Calls(int marker){
            return CallCounts[marker];
        }

        internal static long Count(StageCount count){
            return Counts[(int)count];
        }
    }
}
