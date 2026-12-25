using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Render;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     GPU cost of the cloud pass: the same views rendered with the clouds on and off in interleaved rounds, the
    ///     difference of the median GPU frame times per rendered view. Four views at noon: looking up into the clouds,
    ///     at the horizon, from the height of the clouds and from above them. Prints only; a timing run, so it needs one focused Editor.
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class SkyCostReport{
        private const int Width = 1920;
        private const int Height = 1080;

        /// <summary>Views rendered per frame, so the measured pass is a clear share of the GPU frame.</summary>
        private const int CameraCount = 4;

        private const int Rounds = 6;
        private const int FramesPerRound = 40;
        private const int WarmupFrames = 5;

        private static readonly (string name, Vector3 position, Vector3 euler)[] Views ={
            ("clouds overhead", new Vector3(0f, 200f, 0f), new Vector3(-35f, 120f, 0f)),
            ("horizon", new Vector3(0f, 200f, 0f), new Vector3(-5f, 200f, 0f)),
            ("cloud height", new Vector3(0f, 315f, 0f), new Vector3(0f, 200f, 0f)),
            ("above", new Vector3(0f, 430f, 0f), new Vector3(35f, 200f, 0f))
        };

        [UnityTest]
        [Timeout(900000)]
        public IEnumerator CloudPass_GpuCost_OnVsOff(){
            yield return PlayModeFixtures.LoadGameScene();
            float deadline = Time.realtimeSinceStartup + 120f;
            while (!PlayModeFixtures.SchedulerSleeping() && Time.realtimeSinceStartup < deadline) yield return null;

            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            Assert.IsNotNull(renderer, "VoxelWorldRenderer missing in scene");
            Assert.IsNotNull(PlayModeFixtures.GetPrivateField<VoxelClouds>(renderer, "_clouds"),
                "the shipped settings draw no clouds");
            DayNightCycle cycle = Object.FindFirstObjectByType<DayNightCycle>();
            if (cycle != null){
                cycle.Speed = 0f;
                cycle.TimeOfDay = 12.5f;
            }

            Camera game = Camera.main;
            Assert.IsNotNull(game, "no main camera");
            var root = new GameObject("SkyCostReport cameras");
            var target = new RenderTexture(Width, Height, 24);
            var cameras = new Camera[CameraCount];
            for (int i = 0; i < CameraCount; i++){
                var child = new GameObject($"camera {i}");
                child.transform.SetParent(root.transform, false);
                cameras[i] = child.AddComponent<Camera>();
                cameras[i].CopyFrom(game);
                cameras[i].targetTexture = target;
            }

            var lines = new List<string>();
            try{
                foreach ((string name, Vector3 position, Vector3 euler) in Views){
                    root.transform.SetPositionAndRotation(position, Quaternion.Euler(euler));
                    for (int i = 0; i < 30; i++) yield return null; // chunks around the view

                    List<double> on = new(), off = new();
                    for (int round = 0; round < Rounds; round++){
                        renderer.DrawClouds = true;
                        yield return Measure(on);
                        renderer.DrawClouds = false;
                        yield return Measure(off);
                    }

                    renderer.DrawClouds = true;
                    if (on.Count == 0 || off.Count == 0){
                        lines.Add($"{name}: FrameTimingManager gave no GPU times");
                        continue;
                    }

                    double mOn = Median(on), mOff = Median(off);
                    lines.Add($"{name}: GPU median clouds on {mOn:0.000} ms, off {mOff:0.000} ms, " +
                              $"pass {(mOn - mOff) / CameraCount:0.000} ms per {Width}x{Height} view " +
                              $"({on.Count} + {off.Count} frames, {CameraCount} views per frame)");
                }
            }
            finally{
                renderer.DrawClouds = true;
                Object.Destroy(root);
                target.Release();
                Object.Destroy(target);
            }

            foreach (string line in lines){
                Debug.Log("SkyCostReport " + line);
                TestContext.WriteLine(line);
            }
        }

        private static IEnumerator Measure(List<double> into){
            var timing = new FrameTiming[1];
            for (int i = 0; i < WarmupFrames; i++) yield return null;
            for (int i = 0; i < FramesPerRound; i++){
                yield return null;
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, timing) == 1 && timing[0].gpuFrameTime > 0)
                    into.Add(timing[0].gpuFrameTime);
            }
        }

        private static double Median(List<double> values){
            var sorted = new List<double>(values);
            sorted.Sort();
            int mid = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        }
    }
}
