using System.Collections.Generic;
using System.IO;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Utils;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The clock behind the per-frame trace (AD-385): it counts nothing while it is off, and the trace leaves the
    ///     player loop as it found it.
    /// </summary>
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
            Assert.AreNotEqual(before, Describe(PlayerLoop.GetCurrentPlayerLoop()), "the hooks are in");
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
