using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Render;
using Engine.Scripts.Render.Post;
using Engine.Scripts.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     Frame times where the liquids carry the cave water colour (AD-117): a camera held still over the open sea and
    ///     over three cave lakes, each view built and settled, then its frame times and GPU frame times recorded. Prints
    ///     avg, p50, p95, p99, max and the frames over 8.33 and 16.7 ms per view. It uses nothing of the cave biomes
    ///     itself, so the same test compares a world without them. The game camera and the post-process handler are off
    ///     while measuring, as in <see cref="UnderwaterCostReport" />. The report's camera is not the game's, so it draws the
    ///     partitions out of reach too (AD-402) and the caves cost more here than in the game. A timing run: it needs one focused Editor.
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class CaveWaterFrameTimeReport{
        private const int WarmupFrames = 120;
        private const int Frames = 1500;

        private static readonly (string name, Vector3 position, Vector3 euler)[] Views ={
            ("ocean-horizon: Deep Ocean, 3 above the surface, looking at the horizon", new Vector3(1600f, 130f, -2624f),
                new Vector3(3f, 45f, 0f)),
            ("ocean-down: Deep Ocean, 12 above the surface, looking down at the water", new Vector3(1600f, 139f, -2624f),
                new Vector3(45f, 45f, 0f)),
            ("lake-ice: the ice cave lake of the cave biome look shots", new Vector3(-2298.5f, 46.5f, 599.5f), new Vector3(22f, 30f, 0f)),
            ("lake-karst: the karst cave lake of the cave biome look shots", new Vector3(2899.5f, 102.5f, -1130.5f), new Vector3(22f, 60f, 0f)),
            ("lake-mossy: the mossy cave lake of the cave biome look shots", new Vector3(2905.5f, 82.5f, 2329.5f), new Vector3(22f, 330f, 0f))
        };

        [UnityTest]
        [Timeout(1200000)]
        public IEnumerator CaveWater_FrameTimes(){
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

            var root = new GameObject("CaveWaterFrameTimeReport camera");
            Camera camera = root.AddComponent<Camera>();
            camera.CopyFrom(game);
            var lines = new List<string>();
            try{
                if (handler != null) handler.enabled = false;
                UnderwaterFogFeature.Enabled = false;
                VoxelPostProcessHandler.ApplySettings(VoxelWorld.Instance.Settings.Renderer);
                focusField.SetValue(VoxelWorld.Instance, root.transform);
                game.enabled = false;
                foreach ((string name, Vector3 position, Vector3 euler) in Views){
                    root.transform.SetPositionAndRotation(position, Quaternion.Euler(euler));
                    yield return WaitUntilBuilt();
                    List<float> frame = new(Frames), gpu = new(Frames);
                    var timing = new FrameTiming[1];
                    for (int i = 0; i < WarmupFrames + Frames; i++){
                        VoxelPostProcessHandler.SetLiquidGlobals(0f);
                        yield return null;
                        if (i < WarmupFrames) continue;
                        frame.Add(Time.unscaledDeltaTime * 1000f);
                        FrameTimingManager.CaptureFrameTimings();
                        if (FrameTimingManager.GetLatestTimings(1, timing) == 1 && timing[0].gpuFrameTime > 0)
                            gpu.Add((float)timing[0].gpuFrameTime);
                    }

                    yield return new WaitForEndOfFrame();
                    SaveView(name);
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "{0}: frame {1}; {2}; GPU {3}", name,
                        FrameTimeStats.Distribution(frame, 0, frame.Count), FrameTimeStats.OverGoal(frame, 0, frame.Count),
                        FrameTimeStats.Distribution(gpu, 0, gpu.Count)));
                }
            }
            finally{
                game.enabled = true;
                if (handler != null) handler.enabled = true;
                focusField.SetValue(VoxelWorld.Instance, oldFocus);
                Object.Destroy(root);
            }

            foreach (string line in lines){
                Debug.Log("CaveWaterFrameTimeReport " + line);
                TestContext.WriteLine(line);
            }
        }

        /// <summary>Waits until the world around the new focus is built and the schedulers have slept for 2 s.</summary>
        private static IEnumerator WaitUntilBuilt(){
            yield return new WaitForSecondsRealtime(1.5f);
            float deadline = Time.realtimeSinceStartup + 240f;
            float asleepSince = -1f;
            while (Time.realtimeSinceStartup < deadline){
                if (!PlayModeFixtures.SchedulerSleeping()) asleepSince = -1f;
                else if (asleepSince < 0f) asleepSince = Time.realtimeSinceStartup;
                else if (Time.realtimeSinceStartup - asleepSince > 2f) break;
                yield return null;
            }
        }

        /// <summary>Writes the view to Temp/cave-water-frame-&lt;view&gt;.png, as proof of what was measured.</summary>
        private static void SaveView(string name){
            var picture = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(Path.Combine(Application.dataPath, "..", "Temp", $"cave-water-frame-{name.Split(':')[0]}.png"),
                picture.EncodeToPNG());
            Object.Destroy(picture);
        }
    }
}
