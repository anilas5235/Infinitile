using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Engine.Scripts.Render;
using Engine.Scripts.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     GPU cost of the caustics under water: the same views rendered with the caustics on and off in interleaved
    ///     rounds, the difference of the median GPU frame times per rendered view. Three views at noon: a shallow Ocean
    ///     floor from just under the surface, a river from above, and dry land as a control. The world loads around
    ///     each view (the world's focus follows the report's cameras), and the game camera is off while measuring.
    ///     Prints only; a timing run, so it needs one focused Editor.
    ///     The report's cameras are not the game's, so both sides draw the partitions out of reach too (AD-402).
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class CausticsCostReport{
        private const int Width = 1920;
        private const int Height = 1080;

        /// <summary>Views rendered per frame, so the measured cost is a clear share of the GPU frame.</summary>
        private const int CameraCount = 4;

        private const int Rounds = 12;
        private const int FramesPerRound = 40;
        private const int WarmupFrames = 5;

        private static readonly (string name, Vector3 position, Vector3 euler)[] Views ={
            ("ocean floor 8-11 deep, from under the surface", new Vector3(-317.5f, 125.5f, -263.5f),
                new Vector3(45f, 0f, 0f)),
            ("river from above", new Vector3(-99.5f, 131f, -181.5f), new Vector3(60f, 0f, 0f)),
            ("dry land (control)", new Vector3(-256.5f, 165f, -160.5f), new Vector3(55f, 0f, 0f))
        };

        [UnityTest]
        [Timeout(1200000)]
        public IEnumerator Caustics_GpuCost_OnVsOff(){
            yield return PlayModeFixtures.LoadGameScene();
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            Assert.IsNotNull(renderer, "VoxelWorldRenderer missing in scene");
            Assert.IsTrue(VoxelWorld.Instance.Settings.Renderer.caustics, "the shipped settings have no caustics");
            DayNightCycle cycle = Object.FindFirstObjectByType<DayNightCycle>();
            if (cycle != null){
                cycle.Speed = 0f;
                cycle.TimeOfDay = 12.5f;
            }

            Camera game = Camera.main;
            Assert.IsNotNull(game, "no main camera");
            FieldInfo focusField = typeof(VoxelWorld).GetField("focus", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(focusField, "VoxelWorld.focus not found");
            var oldFocus = (Transform)focusField.GetValue(VoxelWorld.Instance);

            var root = new GameObject("CausticsCostReport cameras");
            var target = new RenderTexture(Width, Height, 24);
            var cameras = new Camera[CameraCount];
            for (int i = 0; i < CameraCount; i++){
                var child = new GameObject($"camera {i}");
                child.transform.SetParent(root.transform, false);
                cameras[i] = child.AddComponent<Camera>();
                cameras[i].CopyFrom(game);
                child.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity); // CopyFrom moved it
                cameras[i].targetTexture = target;
            }

            var lines = new List<string>();
            try{
                focusField.SetValue(VoxelWorld.Instance, root.transform);
                game.enabled = false;
                foreach ((string name, Vector3 position, Vector3 euler) in Views){
                    root.transform.SetPositionAndRotation(position, Quaternion.Euler(euler));
                    yield return WaitUntilBuilt();
                    yield return new WaitForEndOfFrame();
                    SaveView(target, name); // proof of what was measured, in Temp/

                    List<double> on = new(), off = new();
                    for (int round = 0; round < Rounds; round++){
                        renderer.DrawCaustics = true;
                        yield return Measure(on);
                        renderer.DrawCaustics = false;
                        yield return Measure(off);
                    }

                    renderer.DrawCaustics = true;
                    if (on.Count == 0 || off.Count == 0){
                        lines.Add($"{name}: FrameTimingManager gave no GPU times");
                        continue;
                    }

                    double mOn = Median(on), mOff = Median(off);
                    lines.Add($"{name}: GPU median caustics on {mOn:0.000} ms, off {mOff:0.000} ms, " +
                              $"cost {(mOn - mOff) / CameraCount:0.000} ms per {Width}x{Height} view " +
                              $"({on.Count} + {off.Count} frames, {CameraCount} views per frame, {Rounds} rounds)");
                }
            }
            finally{
                renderer.DrawCaustics = true;
                game.enabled = true;
                focusField.SetValue(VoxelWorld.Instance, oldFocus);
                Object.Destroy(root);
                target.Release();
                Object.Destroy(target);
            }

            foreach (string line in lines){
                Debug.Log("CausticsCostReport " + line);
                TestContext.WriteLine(line);
            }
        }

        /// <summary>
        ///     Waits until the world around the new focus is built: the world reads its focus every 0.5 s, so first a
        ///     second for the move to reach the schedulers, then until they have slept for a whole second.
        /// </summary>
        private static IEnumerator WaitUntilBuilt(){
            yield return new WaitForSecondsRealtime(1.5f);
            float deadline = Time.realtimeSinceStartup + 240f;
            float asleepSince = -1f;
            while (Time.realtimeSinceStartup < deadline){
                if (!PlayModeFixtures.SchedulerSleeping()) asleepSince = -1f;
                else if (asleepSince < 0f) asleepSince = Time.realtimeSinceStartup;
                else if (Time.realtimeSinceStartup - asleepSince > 1f) break;
                yield return null;
            }

            for (int i = 0; i < 30; i++) yield return null;
        }

        /// <summary>Writes the report cameras' picture to Temp/caustics-cost-&lt;view&gt;.png.</summary>
        private static void SaveView(RenderTexture target, string name){
            RenderTexture old = RenderTexture.active;
            RenderTexture.active = target;
            var picture = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            RenderTexture.active = old;
            string file = name.Split(' ')[0] + "-" + name.Split(' ')[1];
            File.WriteAllBytes(Path.Combine(Application.dataPath, "..", "Temp", $"caustics-cost-{file}.png"),
                picture.EncodeToPNG());
            Object.Destroy(picture);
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
