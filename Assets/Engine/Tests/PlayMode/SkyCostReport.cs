using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Engine.Scripts.Render;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     GPU cost of the cloud pass: the GPU time of the pass itself, and as a control the median GPU frame time of the
    ///     same views with the clouds on and off in interleaved rounds. The frame times drift by more than the pass
    ///     costs, so their difference says little; compare the pass times. Four views at noon: looking up into the clouds,
    ///     at the horizon, from the height of the clouds and from above them. The clouds stand still, so every run sees
    ///     the same ones. Prints only; a timing run, so it needs one focused Editor.
    ///     The report's cameras are not the game's, so both sides draw the partitions out of reach too (AD-402).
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
            // in clear sky, where a ray walks about as far as on the average of the clear places at this height
            ("cloud height", new Vector3(-90f, 315f, 6f), new Vector3(0f, 200f, 0f)),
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
            var clouds = PlayModeFixtures.GetPrivateField<VoxelClouds>(renderer, "_clouds");
            Assert.IsNotNull(clouds, "the shipped settings draw no clouds");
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

            // a copy without drift, the material asset stays as it is
            FieldInfo materialField = typeof(VoxelClouds).GetField("_material", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(materialField, "VoxelClouds._material not found");
            var shipped = (Material)materialField.GetValue(clouds);
            var still = new Material(shipped);
            still.SetFloat("_Speed", 0f);
            if (still.HasProperty("_VeilSpeed")) still.SetFloat("_VeilSpeed", 0f);
            materialField.SetValue(clouds, still);

            // the pass of the game's own camera must not count: that camera draws nothing meanwhile
            int gameMask = game.cullingMask;
            game.cullingMask = 0;
            Recorder pass = Recorder.Get("Voxel Clouds");
            Assert.IsTrue(pass.isValid, "no sampler of the cloud pass");
            pass.enabled = true;
            var lines = new List<string>();
            try{
                foreach ((string name, Vector3 position, Vector3 euler) in Views){
                    root.transform.SetPositionAndRotation(position, Quaternion.Euler(euler));
                    for (int i = 0; i < 30; i++) yield return null; // chunks around the view

                    List<double> on = new(), off = new(), passTimes = new();
                    for (int round = 0; round < Rounds; round++){
                        renderer.DrawClouds = true;
                        yield return Measure(on, pass, passTimes);
                        renderer.DrawClouds = false;
                        yield return Measure(off);
                    }

                    renderer.DrawClouds = true;
                    if (on.Count == 0 || off.Count == 0){
                        lines.Add($"{name}: FrameTimingManager gave no GPU times");
                        continue;
                    }

                    string own = passTimes.Count == 0
                        ? "no GPU times"
                        : $"{Median(passTimes) / CameraCount:0.0000} ms per {Width}x{Height} view";
                    lines.Add($"{name}: GPU cloud pass {own} ({passTimes.Count} frames, {CameraCount} views each); " +
                              $"whole frame with clouds {Median(on):0.000} ms, without {Median(off):0.000} ms; " +
                              $"p95 with {Percentile(on, 0.95):0.000} ms, without {Percentile(off, 0.95):0.000} ms");
                }
            }
            finally{
                renderer.DrawClouds = true;
                pass.enabled = false;
                game.cullingMask = gameMask;
                materialField.SetValue(clouds, shipped);
                Object.Destroy(still);
                Object.Destroy(root);
                target.Release();
                Object.Destroy(target);
            }

            foreach (string line in lines){
                Debug.Log("SkyCostReport " + line);
                TestContext.WriteLine(line);
            }
        }

        private static IEnumerator Measure(List<double> into, Recorder pass = null, List<double> passTimes = null){
            var timing = new FrameTiming[1];
            for (int i = 0; i < WarmupFrames; i++) yield return null;
            for (int i = 0; i < FramesPerRound; i++){
                yield return null;
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, timing) == 1 && timing[0].gpuFrameTime > 0)
                    into.Add(timing[0].gpuFrameTime);
                if (pass != null && pass.gpuElapsedNanoseconds > 0) passTimes.Add(pass.gpuElapsedNanoseconds / 1e6);
            }
        }

        private static double Median(List<double> values){
            return Percentile(values, 0.5);
        }

        /// <summary>The value below which the share <paramref name="p" /> of the values lies, between two of them.</summary>
        private static double Percentile(List<double> values, double p){
            var sorted = new List<double>(values);
            sorted.Sort();
            double at = p * (sorted.Count - 1);
            int low = (int)at, high = System.Math.Min(low + 1, sorted.Count - 1);
            return sorted[low] + (sorted[high] - sorted[low]) * (at - low);
        }
    }
}
