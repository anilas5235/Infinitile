using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Utils;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The clock behind the per-frame trace (AD-385): it counts nothing while it is off, and the trace leaves the
    ///     player loop as it found it.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class FrameTraceTests{
        [TearDown]
        public void TearDown(){
            StageClock.Stop();
        }

        [Test]
        public void ClockOff_MarkersCountNothing(){
            StageClock.Start();
            StageClock.Stop();
            for (int i = 0; i < 100; i++)
                using (VoxelProfilerMarkers.FocusCheck.Auto())
                    StageClock.Add(StageCount.BuildsStarted, 1);
            for (int m = 0; m < StageClock.Names.Count; m++) Assert.AreEqual(0, StageClock.Calls(m), StageClock.Names[m]);
            for (int c = 0; c < (int)StageCount.Length; c++) Assert.AreEqual(0, StageClock.Count((StageCount)c));
        }

        [Test]
        public void ClockOn_CountsCallsAndTime(){
            int index = IndexOf("Voxel.Focus.Check");
            StageClock.Start();
            for (int i = 0; i < 3; i++)
                using (VoxelProfilerMarkers.FocusCheck.Auto()){
                    System.Threading.Thread.SpinWait(20000);
                    StageClock.Add(StageCount.PointsCopied, 7);
                }

            Assert.AreEqual(3, StageClock.Calls(index));
            Assert.Greater(StageClock.Milliseconds(index), 0f);
            Assert.AreEqual(21, StageClock.Count(StageCount.PointsCopied));
            StageClock.Clear();
            Assert.AreEqual(0, StageClock.Calls(index));
            Assert.AreEqual(0f, StageClock.Milliseconds(index));
        }

        /// <summary>A scope that was open when the clock started or stopped must not count half a time.</summary>
        [Test]
        public void ClockSwitchedInsideAScope_CountsNoNonsense(){
            int index = IndexOf("Voxel.Focus.Check");
            using (VoxelProfilerMarkers.FocusCheck.Auto()) StageClock.Start();
            Assert.AreEqual(0, StageClock.Calls(index), "opened while the clock was off");
            Assert.AreEqual(0f, StageClock.Milliseconds(index));
        }

        [Test]
        public void MarkerNames_AreAllDifferent(){
            _ = VoxelProfilerMarkers.FocusCheck;
            CollectionAssert.AllItemsAreUnique(new List<string>(StageClock.Names));
            Assert.LessOrEqual(StageClock.Names.Count, StageClock.MaxMarkers);
        }

        [Test]
        public void AMarkerIsStillAProfilerMarker(){
            ProfilerMarker marker = VoxelProfilerMarkers.FocusCheck;
            Assert.AreNotEqual(default(System.IntPtr), marker.Handle);
        }

        [Test]
        public void BeginAndEnd_LeaveThePlayerLoopAsItWas(){
            string before = Describe(PlayerLoop.GetCurrentPlayerLoop());
            FrameTrace trace = new(16);
            trace.Begin(null, "a");
            string hooked = Describe(PlayerLoop.GetCurrentPlayerLoop());
            Assert.AreNotEqual(before, hooked, "the hooks are in");
            StringAssert.Contains("(Hook)(FinishFrameRendering)(Hook)", hooked, "one before and one after a timed part");
            trace.Begin(null, "b");
            trace.End();
            Assert.AreEqual(before, Describe(PlayerLoop.GetCurrentPlayerLoop()));
            Assert.IsFalse(StageClock.On);
            trace.End();
            Assert.AreEqual(before, Describe(PlayerLoop.GetCurrentPlayerLoop()));
        }

        [Test]
        public void AnEmptyTrace_WritesTheHeadOnly(){
            FrameTrace trace = new(4);
            trace.Begin(null, "a");
            trace.End();
            string path = Path.Combine(Application.temporaryCachePath, "frame-trace-test.csv");
            trace.Write(path);
            string[] lines = File.ReadAllLines(path);
            File.Delete(path);
            Assert.AreEqual(1, lines.Length);
            StringAssert.Contains("Voxel.Focus.Check ms,Voxel.Focus.Check n", lines[0]);
            StringAssert.Contains("gpu_ms", lines[0]);
        }

        /// <summary>Two squares of 3 x 3 columns, the second one column further along x and one back along z.</summary>
        [Test]
        public void ChangesOfTheReachedSet_AreCountedWhereTheSquaresOverlap(){
            uint[] before ={ 1, 2, 3, 0b0111, 0, 5, 6, 7, 8 };
            using NativeArray<uint> same = new(before, Allocator.Temp);
            Assert.AreEqual((0, 0), FrameTrace.CountChanges(before, new int2(4, 4), same.AsReadOnly(), new int2(4, 4), 3));

            // world columns (5..7, 3..5) against (4..6, 4..6): both hold x 5 and 6, z 4 and 5
            using NativeArray<uint> now = new(new uint[]{ 99, 0b0101, 0b11, 99, 6, 0b1000, 99, 99, 99 }, Allocator.Temp);
            // (5, 4) loses one, (5, 5) gains two, (6, 4) stays, (6, 5) had 0b0111 and has 0b1000
            Assert.AreEqual((2 + 1, 1 + 3), FrameTrace.CountChanges(before, new int2(4, 4), now.AsReadOnly(), new int2(5, 3), 3));
            // squares that do not touch
            Assert.AreEqual((0, 0), FrameTrace.CountChanges(before, new int2(4, 4), now.AsReadOnly(), new int2(40, 4), 3));
        }

        /// <summary>Made-up starts whose right row is known: rows every 10 from 100 on, each frame stamped 1 before its row.</summary>
        [Test]
        public void FrameTimings_GoToTheRowTheyWereMeasuredIn(){
            long[] rows ={ 100, 110, 120, 130, 140 };
            // 40 is too old; 79 and 89 ran before the trace and come late; 119 is missing; 149 has no row yet
            long[] timings ={ 40, 79, 89, 99, 109, 129, 139, 149 };
            CollectionAssert.AreEqual(new[]{ 3, 4, -1, 5, 6 }, FrameTrace.MatchTimings(rows, timings, 50));
            CollectionAssert.AreEqual(new[]{ -1, -1, -1, -1, -1 }, FrameTrace.MatchTimings(rows, Array.Empty<long>(), 50));
            CollectionAssert.IsEmpty(FrameTrace.MatchTimings(Array.Empty<long>(), timings, 50));
        }

        /// <summary>The times Unity stamps on a frame come from the system's clock, the rows' from Stopwatch.</summary>
        [Test]
        public void TheSystemClock_IsAheadByTheSameTicks(){
            long first = FrameTrace.SystemClockAhead();
            System.Threading.Thread.Sleep(50);
            long second = FrameTrace.SystemClockAhead();
            long tenthMs = System.Diagnostics.Stopwatch.Frequency / 10000;
            Assert.That(second, Is.EqualTo(first).Within(tenthMs));
#if UNITY_EDITOR_WIN
            // the closest of some tries, as the thread may lose its core between the two reads
            long off = long.MaxValue;
            for (int i = 0; i < 16; i++)
                off = Math.Min(off, Math.Abs(System.Diagnostics.Stopwatch.GetTimestamp() + second - FrameTrace.SystemClock()));
            Assert.Less(off, tenthMs, "Stopwatch and the difference give the system's clock");
#endif
        }

        [Test]
        public void TimingsOneRowLate_AreSeen(){
            float[] ms ={ 2f, 5f, 3f, 9f, 2.5f, 4f, 7f, 2f };
            Assert.IsFalse(FrameTrace.SitOneRowLate(ms, new[]{ 2.01f, 5.01f, 3.01f, 0f, 2.51f, 4.01f, 7.01f, 0f }));
            Assert.IsTrue(FrameTrace.SitOneRowLate(ms, new[]{ 0f, 2.01f, 5.01f, 3.01f, 0f, 2.51f, 4.01f, 7.01f }));
            Assert.IsFalse(FrameTrace.SitOneRowLate(ms, new float[8]), "no timings");
            Assert.IsFalse(FrameTrace.SitOneRowLate(new[]{ 2f, 2f, 2f }, new[]{ 2f, 2f, 2f }), "every frame alike");
            float[] spike ={ 5f, 5f, 5f, 20f, 5f, 5f, 5f, 5f };
            Assert.IsFalse(FrameTrace.SitOneRowLate(spike, spike));
            Assert.IsTrue(FrameTrace.SitOneRowLate(spike, new[]{ 5f, 5f, 5f, 5f, 20f, 5f, 5f, 5f }), "one slow frame among steady ones");
        }

        [Test]
        public void TooFewTimings_AreComplainedAbout(){
            Assert.IsTrue(FrameTrace.DescribeTimings(true, 1000, 0, 0).bad);
            Assert.IsTrue(FrameTrace.DescribeTimings(true, 1000, 990, 10).bad);
            StringAssert.StartsWith("WARNING", FrameTrace.DescribeTimings(true, 1000, 0, 0).text);
            Assert.IsFalse(FrameTrace.DescribeTimings(true, 1000, 990, 870).bad);
            StringAssert.Contains("990", FrameTrace.DescribeTimings(true, 1000, 990, 870).text);
            Assert.IsFalse(FrameTrace.DescribeTimings(true, 0, 0, 0).bad);
            Assert.IsFalse(FrameTrace.DescribeTimings(false, 1000, 0, 0).bad, "a build without frame timing stats");
            StringAssert.Contains("without frame timing stats", FrameTrace.DescribeTimings(false, 1000, 0, 0).text);
        }

        /// <summary>A measuring run ends and says why when one of its coroutines throws, also a nested one.</summary>
        [Test]
        public void AnExceptionInAGuardedRun_IsHandedOn(){
            List<string> steps = new();
            Exception failed = null;
            IEnumerator Inner(bool bad){
                steps.Add("in");
                yield return null;
                if (bad) throw new InvalidOperationException("broken");
                steps.Add("out");
            }

            IEnumerator Outer(bool bad){
                yield return Inner(bad);
                steps.Add("after");
            }

            IEnumerator run = AutomatedRun.Guarded(Outer(false), e => failed = e);
            int frames = 0;
            while (run.MoveNext()) frames++;
            Assert.AreEqual(1, frames, "one frame waited, as Unity would");
            CollectionAssert.AreEqual(new[]{ "in", "out", "after" }, steps);
            Assert.IsNull(failed);

            steps.Clear();
            LogAssert.Expect(LogType.Exception, "InvalidOperationException: broken");
            run = AutomatedRun.Guarded(Outer(true), e => failed = e);
            while (run.MoveNext()){ }
            CollectionAssert.AreEqual(new[]{ "in" }, steps);
            Assert.IsInstanceOf<InvalidOperationException>(failed);
        }

        private static int IndexOf(string name){
            _ = VoxelProfilerMarkers.FocusCheck; // registers the markers
            for (int i = 0; i < StageClock.Names.Count; i++)
                if (StageClock.Names[i] == name)
                    return i;
            Assert.Fail("no marker " + name);
            return -1;
        }

        private static string Describe(PlayerLoopSystem system){
            string text = system.type?.Name ?? "root";
            if (system.subSystemList == null) return text;
            foreach (PlayerLoopSystem child in system.subSystemList) text += "(" + Describe(child) + ")";
            return text;
        }
    }
}
