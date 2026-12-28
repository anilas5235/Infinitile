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
    ///     GPU cost of the under-water look (DEC-665): the same views from inside the sea, and one from above it,
    ///     rendered with the look on and as before it (<see cref="VoxelPostProcessHandler.PlainLook" />: no window,
    ///     mirror or glow, no light loss, near veil, vignette or wobble; from above no Fresnel, sight, waves or anti-tiling) in
    ///     interleaved rounds, the difference of the median GPU frame times per rendered
    ///     view. The fog is set as the handler sets it for Water; the player's handler is off while measuring. Prints
    ///     only; a timing run, so it needs one focused Editor.
    ///     The report's cameras are not the game's, so both sides draw the partitions out of reach too (AD-402).
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class UnderwaterCostReport{
        private const int Width = 1920;
        private const int Height = 1080;

        /// <summary>Views rendered per frame, so the measured cost is a clear share of the GPU frame.</summary>
        private const int CameraCount = 4;

        private const int Rounds = 12;
        private const int FramesPerRound = 40;
        private const int WarmupFrames = 5;

        /// <summary>The sea's surface as the camera sees it (sea level 127, the top layer drawn lower).</summary>
        private const float SeaSurface = 126.9f;

        private static readonly (string name, Vector3 position, Vector3 euler)[] Views ={
            ("3-above-horizon: Deep Ocean kelp, 3 above the surface, looking at the horizon",
                new Vector3(1600f, 130f, -2624f), new Vector3(3f, 45f, 0f)),
            ("2-deep-side: Cold Ocean kelp, 2 deep, looking along the floor", new Vector3(-1280f, 125f, -704f),
                new Vector3(-12f, 45f, 0f)),
            ("2-deep-up: Cold Ocean, 2 deep, looking up at the surface", new Vector3(-1280f, 125f, -704f),
                new Vector3(-60f, 45f, 0f)),
            ("20-deep-side: Deep Ocean kelp, 20 deep, looking ahead", new Vector3(1600f, 107f, -2624f),
                new Vector3(-10f, 45f, 0f))
        };

        [UnityTest]
        [Timeout(1200000)]
        public IEnumerator UnderwaterLook_GpuCost_OnVsPlain(){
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

            var root = new GameObject("UnderwaterCostReport cameras");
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
                if (handler != null) handler.enabled = false;
                focusField.SetValue(VoxelWorld.Instance, root.transform);
                game.enabled = false;
                foreach ((string name, Vector3 position, Vector3 euler) in Views){
                    root.transform.SetPositionAndRotation(position, Quaternion.Euler(euler));
                    yield return WaitUntilBuilt();
                    SetWaterFog();
                    yield return ShowLook(position); // the look on, as the measured rounds set it
                    SaveView(target, name); // proof of what was measured, in Temp/

                    List<double> on = new(), plain = new();
                    for (int round = 0; round < Rounds; round++){
                        yield return Measure(on, false, position);
                        yield return Measure(plain, true, position);
                    }

                    VoxelPostProcessHandler.PlainLook = false;
                    if (on.Count == 0 || plain.Count == 0){
                        lines.Add($"{name}: FrameTimingManager gave no GPU times");
                        continue;
                    }

                    double mOn = Median(on), mPlain = Median(plain);
                    lines.Add($"{name}: GPU median look on {mOn:0.000} ms, plain {mPlain:0.000} ms, " +
                              $"cost {(mOn - mPlain) / CameraCount:0.000} ms per {Width}x{Height} view " +
                              $"({on.Count} + {plain.Count} frames, {CameraCount} views per frame, {Rounds} rounds)");
                }
            }
            finally{
                VoxelPostProcessHandler.PlainLook = false;
                UnderwaterFogFeature.Enabled = false;
                game.enabled = true;
                if (handler != null) handler.enabled = true;
                focusField.SetValue(VoxelWorld.Instance, oldFocus);
                Object.Destroy(root);
                target.Release();
                Object.Destroy(target);
            }

            foreach (string line in lines){
                Debug.Log("UnderwaterCostReport " + line);
                TestContext.WriteLine(line);
            }
        }

        /// <summary>The fog of Water.asset (Ocean fog colour) as the handler sets it for a camera in the sea.</summary>
        private static void SetWaterFog(){
            UnderwaterFogFeature.Enabled = true;
            UnderwaterFogFeature.FogColor = new Color(0.11f, 0.41f, 0.84f, 1f);
            UnderwaterFogFeature.FogDensity = 0.008f;
            UnderwaterFogFeature.DepthDarkening = 0.03f;
            UnderwaterFogFeature.SceneTint = 0f;
            UnderwaterFogFeature.SelfIllumination = 0f;
            UnderwaterFogFeature.LightLoss = new Vector2(0.005f, 0.0065f);
            UnderwaterFogFeature.SurfaceHeight = SeaSurface;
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

        /// <summary>Writes the report cameras' picture to Temp/underwater-cost-&lt;view&gt;.png.</summary>
        private static void SaveView(RenderTexture target, string name){
            RenderTexture old = RenderTexture.active;
            RenderTexture.active = target;
            var picture = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            RenderTexture.active = old;
            string file = name.Split(':')[0];
            File.WriteAllBytes(Path.Combine(Application.dataPath, "..", "Temp", $"underwater-cost-{file}.png"),
                picture.EncodeToPNG());
            Object.Destroy(picture);
        }

        /// <summary>Sets the look on for a view, as <see cref="Measure" /> does, and waits for a drawn frame.</summary>
        private static IEnumerator ShowLook(Vector3 position){
            SetLook(false, position);
            for (int i = 0; i < 3; i++){
                VoxelPostProcessHandler.SetLiquidGlobals(Mathf.Max(SeaSurface - position.y, 0f));
                yield return null;
            }

            yield return new WaitForEndOfFrame();
        }

        /// <summary>The look on or plain at a view: the surface globals, and the fog pass only under the sea.</summary>
        private static void SetLook(bool plain, Vector3 position){
            VoxelPostProcessHandler.PlainLook = plain;
            VoxelPostProcessHandler.ApplySettings(VoxelWorld.Instance.Settings.Renderer); // the surface globals
            UnderwaterFogFeature.Enabled = position.y < SeaSurface; // above the sea, no fog pass
        }

        /// <summary>Measures one round with the look on or plain; the globals are set again every frame.</summary>
        private static IEnumerator Measure(List<double> into, bool plain, Vector3 position){
            SetLook(plain, position);
            float depth = Mathf.Max(SeaSurface - position.y, 0f);
            var timing = new FrameTiming[1];
            for (int i = 0; i < WarmupFrames; i++){
                VoxelPostProcessHandler.SetLiquidGlobals(depth);
                yield return null;
            }

            for (int i = 0; i < FramesPerRound; i++){
                VoxelPostProcessHandler.SetLiquidGlobals(depth);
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
