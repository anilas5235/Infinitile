using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Engine.Scripts.Render;
using Engine.Scripts.Render.Post;
using Engine.Scripts.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     GPU cost of the biome air fog (AD-186, DEC-792): the same cloud-forest views rendered with the shipped fog on
    ///     and off (density 0, the shaders' uniform branch skips the mist) in interleaved rounds, on-off then off-on, the
    ///     difference of the median GPU frame times per rendered view. The player's handler is off while measuring and the
    ///     globals are set every frame as it sets them. Prints only; a timing run, so it needs one focused Editor.
    ///     The report's cameras are not the game's, so both sides draw the partitions out of reach too (AD-402).
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class BiomeFogCostReport{
        private const int Width = 1920;
        private const int Height = 1080;

        /// <summary>Views rendered per frame, so the measured cost is a clear share of the GPU frame.</summary>
        private const int CameraCount = 4;

        private const int Rounds = 12;
        private const int FramesPerRound = 40;
        private const int WarmupFrames = 5;

        /// <summary>The cloud forest's shipped fog: colour (0.82, 0.86, 0.84), density 0.004.</summary>
        private static readonly Color FogColor = new(0.82f, 0.86f, 0.84f, 1f);

        private const float FogDensity = 0.004f;

        private static readonly (string name, Vector3 position, Vector3 euler)[] Views ={
            ("eye: cloud forest at eye height, looking east", new Vector3(600f, 186f, -330f), new Vector3(5f, 90f, 0f)),
            ("16up: cloud forest 16 above the ground, over the crowns", new Vector3(600f, 201f, -330f), new Vector3(12f, 90f, 0f)),
            ("46up: cloud forest 46 above the ground, the whole valley", new Vector3(600f, 231f, -330f), new Vector3(35f, 90f, 0f))
        };

        [UnityTest]
        [Timeout(1200000)]
        public IEnumerator AirFog_GpuCost_OnVsOff(){
            yield return PlayModeFixtures.LoadGameScene();
            Assert.IsNotNull(VoxelWorldRenderer.Instance, "VoxelWorldRenderer missing in scene");
            DayNightCycle cycle = Object.FindFirstObjectByType<DayNightCycle>();
            if (cycle != null){
                cycle.Speed = 0f;
                cycle.TimeOfDay = 12.5f;
            }

            Camera game = Camera.main;
            Assert.IsNotNull(game, "no main camera");
            VoxelPostProcessHandler handler = Object.FindFirstObjectByType<VoxelPostProcessHandler>();
            FieldInfo focusField = typeof(VoxelWorld).GetField("focus", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(focusField, "VoxelWorld.focus not found");
            var oldFocus = (Transform)focusField.GetValue(VoxelWorld.Instance);

            var root = new GameObject("BiomeFogCostReport cameras");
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

            Color linear = FogColor.linear;
            var fog = new Vector4(linear.r, linear.g, linear.b, FogDensity);
            var lines = new List<string>();
            try{
                if (handler != null) handler.enabled = false;
                UnderwaterFogFeature.Enabled = false;
                focusField.SetValue(VoxelWorld.Instance, root.transform);
                game.enabled = false;
                foreach ((string name, Vector3 position, Vector3 euler) in Views){
                    root.transform.SetPositionAndRotation(position, Quaternion.Euler(euler));
                    yield return WaitUntilBuilt();
                    for (int i = 0; i < 3; i++){
                        VoxelPostProcessHandler.SetAirFogGlobals(fog, true);
                        yield return null;
                    }

                    yield return new WaitForEndOfFrame();
                    SaveView(target, name); // proof of what was measured, in Temp/

                    List<double> on = new(), off = new();
                    for (int round = 0; round < Rounds; round++){
                        bool onFirst = round % 2 == 0; // A B, then B A
                        yield return Measure(onFirst ? on : off, fog, onFirst);
                        yield return Measure(onFirst ? off : on, fog, !onFirst);
                    }

                    if (on.Count == 0 || off.Count == 0){
                        lines.Add($"{name}: FrameTimingManager gave no GPU times");
                        continue;
                    }

                    double mOn = Median(on), mOff = Median(off);
                    lines.Add($"{name}: GPU median fog on {mOn:0.000} ms, off {mOff:0.000} ms, " +
                              $"cost {(mOn - mOff) / CameraCount:0.000} ms per {Width}x{Height} view " +
                              $"({on.Count} + {off.Count} frames, {CameraCount} views per frame, {Rounds} rounds)");
                }
            }
            finally{
                VoxelPostProcessHandler.SetAirFogGlobals(Vector4.zero, false);
                game.enabled = true;
                if (handler != null) handler.enabled = true;
                focusField.SetValue(VoxelWorld.Instance, oldFocus);
                Object.Destroy(root);
                target.Release();
                Object.Destroy(target);
            }

            foreach (string line in lines){
                Debug.Log("BiomeFogCostReport " + line);
                TestContext.WriteLine(line);
            }
        }

        /// <summary>Writes the report cameras' picture to Temp/biome-fog-cost-&lt;view&gt;.png.</summary>
        private static void SaveView(RenderTexture target, string name){
            RenderTexture old = RenderTexture.active;
            RenderTexture.active = target;
            var picture = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            RenderTexture.active = old;
            string file = name.Split(':')[0];
            File.WriteAllBytes(Path.Combine(Application.dataPath, "..", "Temp", $"biome-fog-cost-{file}.png"),
                picture.EncodeToPNG());
            Object.Destroy(picture);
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
        }

        /// <summary>
        ///     Measures one round with the fog on or off; the globals are set again every frame. GPU times arrive a few
        ///     frames late and not for every frame, so each frame reads the latest eight and keeps every frame of this
        ///     round (started after the warm-up) once.
        /// </summary>
        private static IEnumerator Measure(List<double> into, Vector4 fog, bool on){
            var timing = new FrameTiming[8];
            for (int i = 0; i < WarmupFrames; i++){
                VoxelPostProcessHandler.SetAirFogGlobals(fog, on);
                yield return null;
            }

            FrameTimingManager.CaptureFrameTimings();
            ulong after = 0;
            uint n = FrameTimingManager.GetLatestTimings((uint)timing.Length, timing);
            for (int k = 0; k < n; k++) after = System.Math.Max(after, timing[k].frameStartTimestamp);
            var seen = new HashSet<ulong>();
            for (int i = 0; i < FramesPerRound + 4; i++){
                if (i < FramesPerRound) VoxelPostProcessHandler.SetAirFogGlobals(fog, on);
                yield return null;
                FrameTimingManager.CaptureFrameTimings();
                n = FrameTimingManager.GetLatestTimings((uint)timing.Length, timing);
                for (int k = 0; k < n; k++)
                    if (timing[k].gpuFrameTime > 0 && timing[k].frameStartTimestamp > after && seen.Add(timing[k].frameStartTimestamp))
                        into.Add(timing[k].gpuFrameTime);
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
