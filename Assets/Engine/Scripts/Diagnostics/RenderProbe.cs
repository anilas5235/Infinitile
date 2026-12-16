using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Engine.Scripts.Render;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Engine.Scripts.Diagnostics{
    /// <summary>
    ///     The render probe of a player build: started with the command-line flag <c>-renderprobe</c>, it stands at the
    ///     goal run's stand pose (<see cref="GoalRunRig" />) once the world is built, switches render layers, passes
    ///     and distance limits on and off one variant at a time, and writes per variant the frame time, the GPU and CPU
    ///     times of <see cref="FrameTimingManager" />, the render counters and the points per layer to a text file,
    ///     with a screenshot of a few variants next to it, then quits. Without the flag nothing of it is created.
    ///     <para>
    ///         The GPU times need a player built with frame timing stats on (the goal-run build's
    ///         <c>-goalrunFrameTiming</c>); without them the file says so and keeps the frame times.
    ///         Optional arguments: <c>-renderprobe-out &lt;file&gt;</c>, <c>-renderprobe-draw &lt;n&gt;</c> (default 12),
    ///         <c>-renderprobe-label &lt;text&gt;</c>, <c>-renderprobe-seconds &lt;s&gt;</c> (measured per variant,
    ///         default 4), <c>-renderprobe-set &lt;layers|levers&gt;</c> (default layers).
    ///     </para>
    ///     <para>
    ///         The set <c>layers</c> switches render layers, passes and distance limits. The set <c>levers</c> sizes
    ///         render levers: the solid vertex shader exporting only the position and the packed point, the biome tint
    ///         left out (shader keywords <c>VOXEL_PROBE_SLIM_EXPORT</c>, <c>VOXEL_PROBE_NO_TINT</c>), and worlds built
    ///         without the quads that have no light at any corner or without the solid quads the camera sees from
    ///         behind (<see cref="PointBuilderHandler.DiagnosticDropDarkQuads" />,
    ///         <see cref="PointBuilderHandler.DiagnosticDropBackQuads" />).
    ///     </para>
    /// </summary>
    internal sealed class RenderProbe : MonoBehaviour{
        internal const string Flag = "-renderprobe";
        private const string OutFlag = "-renderprobe-out";
        private const string DrawFlag = "-renderprobe-draw";
        private const string LabelFlag = "-renderprobe-label";
        private const string SecondsFlag = "-renderprobe-seconds";
        private const string SetFlag = "-renderprobe-set";
        private const string LeversSet = "levers";
        private const string SlimExportKeyword = "VOXEL_PROBE_SLIM_EXPORT";
        private const string NoTintKeyword = "VOXEL_PROBE_NO_TINT";
        private const string ResultFolder = "GoalRunResults";
        private const float WarmSeconds = 1.5f;
        private const float SettleSeconds = 5f;

        private const int Solid = 0, Transparent = 1, Foliage = 2, Cutout = 3, Layers = 4;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private int _draw = 12;
        private string _outPath;
        private string _label = "";
        private float _measureSeconds = 4f;
        private bool _levers;
        private Vector3? _standCamera; // the camera position at the stand pose, from the first world
        private bool _finished;
        private readonly StringBuilder _text = new();
        private readonly FrameTiming[] _timing = new FrameTiming[1];

        /// <summary>One variant: what is switched off, and whether a screenshot is taken.</summary>
        private sealed class Variant{
            internal string Name;
            internal readonly int[] Skip = new int[Layers];
            internal readonly float[] MaxDistance = new float[Layers];
            internal bool NoClouds;
            internal float RenderScale = 1f;
            internal string Keyword; // a global shader keyword switched on for the variant, or null
            internal bool Shot;
        }

        /// <summary>How a world of the probe is built.</summary>
        private sealed class WorldBuild{
            internal string Name;
            internal bool HidePairFaces, DropDarkQuads, DropBackQuads;
        }

        private sealed class Samples{
            internal readonly List<float> Frame = new(), Gpu = new(), Main = new(), RenderThread = new();
            internal double DrawCalls, SetPass;
            internal int CounterFrames, Unfocused;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void MarkAutomatedIfRequested(){
            if (IndexOf(Environment.GetCommandLineArgs(), Flag) >= 0) AutomatedRun.Active = true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void StartIfRequested(){
            string[] args = Environment.GetCommandLineArgs();
            if (IndexOf(args, Flag) < 0) return;
            GameObject host = new("RenderProbe");
            DontDestroyOnLoad(host);
            RenderProbe probe = host.AddComponent<RenderProbe>();
            probe._outPath = Value(args, OutFlag);
            string label = Value(args, LabelFlag);
            if (!string.IsNullOrWhiteSpace(label)) probe._label = label.Trim();
            if (int.TryParse(Value(args, DrawFlag), NumberStyles.Integer, Inv, out int draw) && draw > 0)
                probe._draw = draw;
            if (float.TryParse(Value(args, SecondsFlag), NumberStyles.Float, Inv, out float seconds) && seconds > 0f)
                probe._measureSeconds = seconds;
            probe._levers = string.Equals(Value(args, SetFlag), LeversSet, StringComparison.OrdinalIgnoreCase);
        }

        private static int IndexOf(string[] args, string flag){
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }

        private static string Value(string[] args, string flag){
            int index = IndexOf(args, flag);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        private static string ExecutableFolder => Path.GetDirectoryName(Application.dataPath) ?? ".";

        private void Awake(){
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Application.runInBackground = true;
        }

        private IEnumerator Start(){
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", Inv);
            string name = "render-probe" + (_label.Length > 0 ? "-" + _label : "") + "-" + stamp;
            if (string.IsNullOrWhiteSpace(_outPath)) _outPath = Path.Combine(ExecutableFolder, ResultFolder, name + ".txt");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_outPath)) ?? ".");

            _text.AppendLine("Render probe of a player build");
            _text.AppendLine(string.Format(Inv, "started {0:yyyy-MM-dd HH:mm:ss}{1}; Unity {2}, development build {3}",
                DateTime.Now, _label.Length > 0 ? $", label '{_label}'" : "", Application.unityVersion,
                Debug.isDebugBuild ? "yes" : "no"));
            string buildInfo = Path.Combine(ExecutableFolder, "build-info.txt");
            _text.AppendLine(File.Exists(buildInfo)
                ? "build: " + File.ReadAllText(buildInfo).Trim().Replace("\r", "").Replace("\n", "; ")
                : "build: no build-info.txt next to the executable");
            _text.AppendLine(string.Format(Inv, "machine: {0}; {1} ({2}); window {3} x {4}, {5}", SystemInfo.processorType,
                SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceType, Screen.width, Screen.height,
                Screen.fullScreenMode));
            _text.AppendLine(string.Format(Inv, "draw distance {0}, stand pose of the goal run (y {1:0}, pitch {2:0}), " +
                                                "{3:0.#} s warm-up and {4:0.#} s measured per variant", _draw,
                GoalRunRig.FlightHeight, GoalRunRig.FlightPitch, WarmSeconds, _measureSeconds));

            _text.AppendLine("set: " + (_levers ? LeversSet : "layers"));
            if (_levers){
                yield return RunLevers();
                Finish(null);
                yield break;
            }

            yield return LoadWorld(new WorldBuild{ Name = "as shipped" });
            if (_finished) yield break;
            yield return Run(BaseVariants());

            // The same pose with the face between two cut-out blocks hidden (a fresh world, every partition rebuilt)
            yield return LoadWorld(new WorldBuild{ Name = "with the face between two cut-out blocks hidden", HidePairFaces = true });
            if (_finished) yield break;
            yield return Run(HiddenPairVariants());

            Finish(null);
        }

        /// <summary>
        ///     The set <c>levers</c>: the shipped world with the shader variants, then worlds without the dark quads,
        ///     without the solid quads seen from behind, and with the face between two cut-out blocks hidden. The
        ///     shipped world comes first: it gives the camera position the back-quad world is built for.
        /// </summary>
        private IEnumerator RunLevers(){
            yield return LoadWorld(new WorldBuild{ Name = "as shipped" });
            if (_finished) yield break;
            yield return Run(new List<Variant>{
                V("base", shot: true),
                V("P1 solid exports only position + packed", v => v.Keyword = SlimExportKeyword, true),
                V("P2 tint left out (solid + cut-out)", v => v.Keyword = NoTintKeyword),
                V("solid off", v => v.Skip[Solid] = 1),
                V("base (drift check)"),
                V("render scale 0.5", v => v.RenderScale = 0.5f),
                V("P1 at render scale 0.5", v => {
                    v.Keyword = SlimExportKeyword;
                    v.RenderScale = 0.5f;
                }),
                V("P2 at render scale 0.5", v => {
                    v.Keyword = NoTintKeyword;
                    v.RenderScale = 0.5f;
                }),
                V("base (drift check, end)")
            });

            yield return LoadWorld(new WorldBuild{ Name = "P3 without the quads that have no light at any corner", DropDarkQuads = true });
            if (_finished) yield break;
            yield return Run(new List<Variant>{
                V("P3 dark quads dropped: base", shot: true),
                V("P3 dark quads dropped: solid off", v => v.Skip[Solid] = 1),
                V("P3 dark quads dropped: base (drift check)")
            });

            yield return LoadWorld(new WorldBuild{ Name = "P4 without the solid quads the camera sees from behind", DropBackQuads = true });
            if (_finished) yield break;
            yield return Run(new List<Variant>{
                V("P4 back quads dropped: base", shot: true),
                V("P4 back quads dropped: P1 slim export", v => v.Keyword = SlimExportKeyword),
                V("P4 back quads dropped: base (drift check)")
            });

            yield return LoadWorld(new WorldBuild{ Name = "A+B with the face between two cut-out blocks hidden", HidePairFaces = true });
            if (_finished) yield break;
            yield return Run(new List<Variant>{
                V("A+B: base"),
                V("A+B: P1 solid exports only position + packed", v => v.Keyword = SlimExportKeyword),
                V("A+B: P2 tint left out (solid + cut-out)", v => v.Keyword = NoTintKeyword),
                V("A+B: base (drift check)")
            });
        }

        private static Variant V(string name, Action<Variant> set = null, bool shot = false){
            Variant v = new(){ Name = name, Shot = shot };
            set?.Invoke(v);
            return v;
        }

        private static List<Variant> BaseVariants(){
            return new List<Variant>{
                V("base", shot: true),
                V("solid off", v => v.Skip[Solid] = 1),
                V("leaves off (cut-out layer)", v => v.Skip[Cutout] = 1, true),
                V("blended transparent off (water, glass; its 4 passes)", v => v.Skip[Transparent] = 1),
                V("transparent + cut-out off", v => {
                    v.Skip[Transparent] = 1;
                    v.Skip[Cutout] = 1;
                }),
                V("foliage off", v => v.Skip[Foliage] = 1, true),
                V("leaves + foliage off", v => {
                    v.Skip[Cutout] = 1;
                    v.Skip[Foliage] = 1;
                }),
                V("clouds off", v => v.NoClouds = true),
                V("all voxel layers + clouds off", v => {
                    for (int l = 0; l < Layers; l++) v.Skip[l] = 1;
                    v.NoClouds = true;
                }),
                V("base (drift check)"),
                V("render scale 0.5", v => v.RenderScale = 0.5f),
                V("render scale 0.5, leaves + foliage off", v => {
                    v.RenderScale = 0.5f;
                    v.Skip[Cutout] = 1;
                    v.Skip[Foliage] = 1;
                }),
                V("foliage within 32 blocks", v => v.MaxDistance[Foliage] = 32f, true),
                V("foliage within 64 blocks", v => v.MaxDistance[Foliage] = 64f),
                V("foliage within 96 blocks", v => v.MaxDistance[Foliage] = 96f),
                V("leaves within 64 blocks", v => v.MaxDistance[Cutout] = 64f, true),
                V("leaves within 96 blocks", v => v.MaxDistance[Cutout] = 96f),
                V("leaves within 128 blocks", v => v.MaxDistance[Cutout] = 128f),
                V("leaves + foliage within 64 blocks", v => {
                    v.MaxDistance[Cutout] = 64f;
                    v.MaxDistance[Foliage] = 64f;
                }),
                V("base (drift check, end)")
            };
        }

        private static List<Variant> HiddenPairVariants(){
            return new List<Variant>{
                V("hidden pair faces: base", shot: true),
                V("hidden pair faces: leaves off", v => v.Skip[Cutout] = 1),
                V("hidden pair faces: render scale 0.5", v => v.RenderScale = 0.5f),
                V("hidden pair faces: base (drift check)")
            };
        }

        /// <summary>A fresh world at the probe's draw distance, the focus at the stand pose, built and settled.</summary>
        private IEnumerator LoadWorld(WorldBuild build){
            VoxelWorld world = VoxelWorld.Instance;
            if (world == null || world.Scheduler == null){
                Finish("no voxel world in the scene");
                yield break;
            }

            PipelineStages stages = new(world);
            float deadline = Time.realtimeSinceStartup + 300f;
            while (!stages.Idle && Time.realtimeSinceStartup < deadline) yield return null;

            if (build.DropBackQuads && !_standCamera.HasValue){
                Finish("the back-quad world needs the stand pose's camera position from an earlier world");
                yield break;
            }

            PointBuilderHandler.DiagnosticHideCutoutPairFaces = build.HidePairFaces;
            PointBuilderHandler.DiagnosticDropDarkQuads = build.DropDarkQuads;
            PointBuilderHandler.DiagnosticDropBackQuads = build.DropBackQuads;
            PointBuilderHandler.DiagnosticBackQuadCamera = _standCamera ?? Vector3.zero;
            world.Settings.Chunk.DrawDistance = _draw;
            AsyncOperation load = SceneManager.LoadSceneAsync(SceneManager.GetActiveScene().buildIndex, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            deadline = Time.realtimeSinceStartup + 60f;
            while (VoxelWorld.Instance == null || DataImporter.Instance == null || VoxelWorld.Instance.ChunkManager == null){
                if (Time.realtimeSinceStartup > deadline){
                    Finish("the engine did not start within 60 s after the scene load");
                    yield break;
                }

                yield return null;
            }

            yield return null;
            world = VoxelWorld.Instance;
            GoalRunRig.FlightBody(world.FocusTransform);
            stages = new PipelineStages(world);
            float start = Time.realtimeSinceStartup;
            while (!stages.Built){
                if (Time.realtimeSinceStartup - start > GoalRunRig.BuildTimeoutSeconds){
                    Finish("the world was not built within the timeout");
                    yield break;
                }

                yield return null;
                stages.SampleCompletion(Time.realtimeSinceStartup - start, Time.frameCount);
            }

            float built = Time.realtimeSinceStartup - start;
            float settle = Time.realtimeSinceStartup + SettleSeconds;
            while (Time.realtimeSinceStartup < settle) yield return null;

            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            Camera cam = Camera.main;
            Vector3 cameraPos = cam ? cam.transform.position : world.FocusTransform.position;
            _standCamera ??= cameraPos;
            _text.AppendLine();
            _text.AppendLine(string.Format(Inv, "World {0}: draw {1}, built in {2:0.0} s; focus at {3}, camera at {4:F2}; " +
                                                "points per layer (all partitions): solid {5:N0}, transparent {6:N0}, " +
                                                "foliage {7:N0}, cut-out {8:N0}",
                build.Name, world.Settings.Chunk.DrawDistance, built, world.FocusTransform.position, cameraPos,
                renderer.AllocatedPoints(Solid), renderer.AllocatedPoints(Transparent), renderer.AllocatedPoints(Foliage),
                renderer.AllocatedPoints(Cutout)));
            if (build.DropBackQuads && (cameraPos - PointBuilderHandler.DiagnosticBackQuadCamera).sqrMagnitude > 1e-4f)
                _text.AppendLine(string.Format(Inv, "  WARNING: the quads were dropped for a camera at {0:F2}, not where it stands",
                    PointBuilderHandler.DiagnosticBackQuadCamera));
            _text.AppendLine("| variant | frame p50 | frame p95 | GPU p50 | GPU p95 | CPU main p50 | render thread p50 | " +
                             "draw calls | SetPass | visible points solid / transp. / foliage / cut-out (pages × 256) | " +
                             "unfocused frames |");
            _text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        }

        private IEnumerator Run(List<Variant> variants){
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            UniversalRenderPipelineAsset urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            float shippedScale = urp ? urp.renderScale : 1f;
            List<CullingLayerStats> stats = new();
            using ProfilerRecorder drawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            using ProfilerRecorder setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");

            foreach (Variant variant in variants){
                for (int l = 0; l < Layers; l++){
                    renderer.DiagnosticSkipMaterials[l] = variant.Skip[l];
                    renderer.DiagnosticMaxDistance[l] = variant.MaxDistance[l];
                }

                renderer.DrawClouds = !variant.NoClouds;
                renderer.CollectCullingStats = true;
                SetProbeKeywords(variant.Keyword);
                if (urp) urp.renderScale = variant.RenderScale * shippedScale;

                float warm = Time.realtimeSinceStartup + WarmSeconds;
                while (Time.realtimeSinceStartup < warm){
                    FrameTimingManager.CaptureFrameTimings();
                    yield return null;
                }

                Samples s = new();
                float end = Time.realtimeSinceStartup + _measureSeconds;
                while (Time.realtimeSinceStartup < end){
                    yield return null;
                    s.Frame.Add(Time.unscaledDeltaTime * 1000f);
                    if (!Application.isFocused) s.Unfocused++;
                    FrameTimingManager.CaptureFrameTimings();
                    if (FrameTimingManager.GetLatestTimings(1, _timing) == 1 && _timing[0].gpuFrameTime > 0){
                        s.Gpu.Add((float)_timing[0].gpuFrameTime);
                        s.Main.Add((float)_timing[0].cpuMainThreadFrameTime);
                        s.RenderThread.Add((float)_timing[0].cpuRenderThreadFrameTime);
                    }

                    if (drawCalls.Valid){
                        s.DrawCalls += drawCalls.LastValue;
                        s.SetPass += setPass.LastValue;
                        s.CounterFrames++;
                    }
                }

                string visible = "n/a";
                if (renderer.GetCullingStats(stats) && stats.Count == Layers)
                    visible = string.Format(Inv, "{0:N0} / {1:N0} / {2:N0} / {3:N0}", stats[0].VisiblePages * 256L,
                        stats[1].VisiblePages * 256L, stats[2].VisiblePages * 256L, stats[3].VisiblePages * 256L);
                string counters = s.CounterFrames > 0
                    ? string.Format(Inv, "{0:0} | {1:0}", s.DrawCalls / s.CounterFrames, s.SetPass / s.CounterFrames)
                    : "n/a | n/a";
                _text.AppendLine(string.Format(Inv, "| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} | {10} of {11} |",
                    variant.Name, Ms(s.Frame, 0.5f), Ms(s.Frame, 0.95f), Ms(s.Gpu, 0.5f), Ms(s.Gpu, 0.95f),
                    Ms(s.Main, 0.5f), Ms(s.RenderThread, 0.5f), counters.Split('|')[0].Trim(),
                    counters.Split('|')[1].Trim(), visible, s.Unfocused, s.Frame.Count));

                if (variant.Shot){
                    string file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_outPath)) ?? ".",
                        Path.GetFileNameWithoutExtension(_outPath) + "-" + Slug(variant.Name) + ".png");
                    ScreenCapture.CaptureScreenshot(file);
                    yield return null;
                    yield return null;
                    _text.AppendLine($"  shot: {Path.GetFileName(file)}");
                }

                File.WriteAllText(_outPath, _text.ToString()); // keep what is measured if the player dies
            }

            for (int l = 0; l < Layers; l++){
                renderer.DiagnosticSkipMaterials[l] = 0;
                renderer.DiagnosticMaxDistance[l] = 0f;
            }

            renderer.DrawClouds = true;
            SetProbeKeywords(null);
            if (urp) urp.renderScale = shippedScale;
            if (!FrameTimingManager.IsFeatureEnabled())
                _text.AppendLine("  (frame timing stats are off in this build: no GPU or CPU thread times)");
        }

        /// <summary>Switches the probe's global shader keywords: <paramref name="keyword" /> on, the others off.</summary>
        private static void SetProbeKeywords(string keyword){
            foreach (string k in new[]{ SlimExportKeyword, NoTintKeyword })
                if (k == keyword) Shader.EnableKeyword(k);
                else Shader.DisableKeyword(k);
        }

        private static string Ms(List<float> values, float quantile){
            if (values.Count == 0) return "n/a";
            float[] sorted = values.ToArray();
            Array.Sort(sorted);
            int index = Mathf.Clamp(Mathf.CeilToInt(quantile * sorted.Length) - 1, 0, sorted.Length - 1);
            return sorted[index].ToString("0.00", Inv);
        }

        private static string Slug(string name){
            StringBuilder slug = new();
            foreach (char c in name){
                if (char.IsLetterOrDigit(c)) slug.Append(char.ToLowerInvariant(c));
                else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
                if (slug.Length >= 40) break;
            }

            return slug.ToString().Trim('-');
        }

        private void Finish(string problem){
            if (_finished) return;
            _finished = true;
            PointBuilderHandler.DiagnosticHideCutoutPairFaces = false;
            PointBuilderHandler.DiagnosticDropDarkQuads = false;
            PointBuilderHandler.DiagnosticDropBackQuads = false;
            SetProbeKeywords(null);
            if (problem != null) _text.AppendLine("PROBLEM: " + problem);
            _text.AppendLine(string.Format(Inv, "finished {0:yyyy-MM-dd HH:mm:ss}", DateTime.Now));
            File.WriteAllText(_outPath, _text.ToString());
            Application.Quit(problem == null ? 0 : 1);
        }
    }
}
