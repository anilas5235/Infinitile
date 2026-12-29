using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Unity.Mathematics;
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
    ///         default 4).
    ///     </para>
    ///     <para>
    ///         With <c>-renderprobe-at x,y,z,yaw,pitch</c> (several poses separated by semicolons) or
    ///         <c>-renderprobe-list &lt;file&gt;</c> (a shot list, <see cref="Shots.ShotList" />) it measures at those
    ///         poses instead (AD-386): one world, the player in spectator mode with the HUD hidden and the clock
    ///         standing, so liquids and fog look as in the game, and a shorter list of variants, some of them while the
    ///         view turns once round. A pose waits until the world around it is built. <c>-renderprobe-only &lt;text&gt;</c>
    ///         measures only the variants with that text in their name. <c>-renderprobe-reach</c> adds the count of <see cref="ReachCount" /> per pose,
    ///         and <c>-renderprobe-reach-only</c> counts without measuring.
    ///     </para>
    /// </summary>
    internal sealed class RenderProbe : MonoBehaviour{
        internal const string Flag = "-renderprobe";
        private const string OutFlag = "-renderprobe-out";
        private const string DrawFlag = "-renderprobe-draw";
        private const string LabelFlag = "-renderprobe-label";
        private const string SecondsFlag = "-renderprobe-seconds";
        private const string AtFlag = "-renderprobe-at";
        private const string ListFlag = "-renderprobe-list";
        private const string ReachFlag = "-renderprobe-reach";
        private const string ReachOnlyFlag = "-renderprobe-reach-only";
        private const string OnlyFlag = "-renderprobe-only";
        private const string ResultFolder = "GoalRunResults";
        private const float WarmSeconds = 1.5f;
        private const float SettleSeconds = 5f;
        private const float PoseSettleSeconds = 1f;
        private const float PoseTimeoutSeconds = 180f;
        private const float LoadTimeoutSeconds = 360f; // the old world's end and the engine's start
        private const float SlackSecondsPerVariant = 5f;
        private const int SlugLength = 40, PoseSlugLength = 100;

        private const int Solid = 0, Transparent = 1, Foliage = 2, Cutout = 3, Layers = 4;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private int _draw = 12;
        private string _outPath;
        private string _label = "";
        private float _measureSeconds = 4f;
        private bool _reach, _measure = true;
        private string _only; // null: every variant
        private readonly List<ProbePose> _poses = new();
        private int? _poseSeed;
        private string _argumentProblem;
        private bool _finished;
        private float _deadline = float.MaxValue;
        private readonly StringBuilder _text = new();
        private readonly FrameTiming[] _timing = new FrameTiming[1];

        /// <summary>One variant: what is switched off, and whether a screenshot is taken.</summary>
        private sealed class Variant{
            internal string Name;
            internal readonly int[] Skip = new int[Layers];
            internal readonly float[] MaxDistance = new float[Layers];
            internal bool NoClouds;
            internal bool? CullUnreachable; // null: as shipped
            internal bool Wind = true;
            internal readonly List<(Detail Part, float Blocks)> Limits = new(); // other than shipped
            internal bool LeavesOpen; // far leaves as near ones, still beyond their limit
            internal bool Smoke = true;
            internal float RenderScale = 1f;
            internal bool Shot;
            internal bool Turning; // the view turns once round while it is measured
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
            probe._measure = IndexOf(args, ReachOnlyFlag) < 0;
            probe._reach = !probe._measure || IndexOf(args, ReachFlag) >= 0;
            probe._only = Value(args, OnlyFlag);
            string at = Value(args, AtFlag), list = Value(args, ListFlag);
            if (at != null) ProbePose.TryParse(at, probe._poses, out probe._argumentProblem);
            if (list != null && probe._argumentProblem == null)
                ProbePose.TryReadList(list, probe._poses, out probe._poseSeed, out probe._argumentProblem);
            if (probe._argumentProblem == null && probe._reach && probe._poses.Count == 0)
                probe._argumentProblem = $"{ReachFlag} needs poses ({AtFlag} or {ListFlag})";
            if (probe._argumentProblem == null && IndexOf(args, OnlyFlag) >= 0 && (probe._poses.Count == 0 || probe.PoseVariants().Count == 0))
                probe._argumentProblem = $"{OnlyFlag} needs poses and a text that is in the name of a variant";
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

        private void Update(){
            if (_finished || Time.realtimeSinceStartup < _deadline) return;
            StopAllCoroutines();
            Finish("stopped: the run took longer than all its waits together");
        }

        private IEnumerator Start(){
            float variants = (_measureSeconds + WarmSeconds + SlackSecondsPerVariant) *
                             (_poses.Count > 0 ? _poses.Count * PoseVariants().Count : BaseVariants().Count + HiddenPairVariants().Count);
            float waits = _poses.Count > 0
                ? LoadTimeoutSeconds + (_poses.Count + 1) * (PoseTimeoutSeconds + SlackSecondsPerVariant)
                : 2f * (LoadTimeoutSeconds + GoalRunRig.BuildTimeoutSeconds + SettleSeconds);
            _deadline = Time.realtimeSinceStartup + variants + waits;
            return Guarded(Measure(), e => Finish("stopped by an exception: " + e));
        }

        /// <summary>
        ///     Runs a coroutine with the ones it yields; an exception ends it and goes to <paramref name="failed" />, where
        ///     Unity would drop the coroutine and let the player run on for ever.
        /// </summary>
        internal static IEnumerator Guarded(IEnumerator run, Action<Exception> failed){
            Stack<IEnumerator> open = new();
            open.Push(run);
            while (open.Count > 0){
                object next;
                try{
                    if (!open.Peek().MoveNext()){
                        open.Pop();
                        continue;
                    }

                    next = open.Peek().Current;
                }
                catch (Exception e){
                    Debug.LogException(e);
                    failed(e);
                    yield break;
                }

                if (next is IEnumerator inner) open.Push(inner);
                else yield return next;
            }
        }

        private IEnumerator Measure(){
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
            if (_argumentProblem != null){
                Finish(_argumentProblem);
                yield break;
            }

            if (_poses.Count > 0){
                yield return RunPoses();
                if (!_finished) Finish(null);
                yield break;
            }

            _text.AppendLine(string.Format(Inv, "draw distance {0}, stand pose of the goal run (y {1:0}, pitch {2:0}), " +
                                                "{3:0.#} s warm-up and {4:0.#} s measured per variant", _draw,
                GoalRunRig.FlightHeight, GoalRunRig.FlightPitch, WarmSeconds, _measureSeconds));

            yield return LoadWorld(false);
            if (_finished) yield break;
            yield return Run(BaseVariants());

            // The same pose with the face between two cut-out blocks hidden (a fresh world, every partition rebuilt)
            yield return LoadWorld(true);
            if (_finished) yield break;
            yield return Run(HiddenPairVariants());

            Finish(null);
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

        private List<Variant> PoseVariants(){
            List<Variant> variants = new(){
                V("base", shot: true),
                V("solid off", v => v.Skip[Solid] = 1),
                V("leaves off (cut-out layer)", v => v.Skip[Cutout] = 1),
                V("blended transparent off (water, glass)", v => v.Skip[Transparent] = 1),
                V("foliage off", v => v.Skip[Foliage] = 1),
                V("clouds off", v => v.NoClouds = true),
                V("all voxel layers + clouds off", v => {
                    for (int l = 0; l < Layers; l++) v.Skip[l] = 1;
                    v.NoClouds = true;
                }),
                V("render scale 0.5", v => v.RenderScale = 0.5f),
                V("partitions out of reach drawn", v => v.CullUnreachable = false),
                V("partitions out of reach left out", v => v.CullUnreachable = true, true),
                V("partitions out of reach left out, again", v => v.CullUnreachable = true),
                V("partitions out of reach drawn, again", v => v.CullUnreachable = false),
                V("wind off", v => v.Wind = false),
                V("wind on", shot: true),
                V("wind on, again"),
                V("wind off, again", v => v.Wind = false),
                V("leaf far off", v => v.LeavesOpen = true, true),
                V("leaf far 64", v => v.Limits.Add((Detail.Leaves, 64f)), true),
                V("leaf far 96", v => v.Limits.Add((Detail.Leaves, 96f)), true),
                V("leaf far off, again", v => v.LeavesOpen = true),
                V("plants moving to 96", v => v.Limits.Add((Detail.Plants, 96f))),
                V("plants moving to 128", v => v.Limits.Add((Detail.Plants, 128f)), true),
                V("plants moving to 128, again", v => v.Limits.Add((Detail.Plants, 128f))),
                V("plants moving to 96, again", v => v.Limits.Add((Detail.Plants, 96f))),
                V("liquids and caustics without limit", v => NoLimit(v, Detail.Liquids | Detail.Caustics), true),
                V("liquids to 64", v => NoLimit(v, Detail.Caustics)),
                V("caustics to 128", v => NoLimit(v, Detail.Liquids)),
                V("liquids to 64, caustics to 128", null, true),
                V("liquids and caustics without limit, again", v => NoLimit(v, Detail.Liquids | Detail.Caustics)),
                V("smoke off", v => v.Smoke = false),
                V("smoke on", shot: true),
                V("smoke on, again"),
                V("smoke off, again", v => v.Smoke = false),
                V("turning, partitions out of reach drawn", v => Turn(v, false)),
                V("turning, partitions out of reach left out", v => Turn(v, true)),
                V("turning, partitions out of reach left out, again", v => Turn(v, true)),
                V("turning, partitions out of reach drawn, again", v => Turn(v, false)),
                V("base (drift check)")
            };
            if (_only != null) variants.RemoveAll(v => !v.Name.Contains(_only, StringComparison.OrdinalIgnoreCase));
            return variants;

            static void NoLimit(Variant v, Detail parts) => v.Limits.Add((parts, DetailLimits.None));

            static void Turn(Variant v, bool cull){
                v.Turning = true;
                v.CullUnreachable = cull;
            }
        }

        private static List<Variant> HiddenPairVariants(){
            return new List<Variant>{
                V("hidden pair faces: base", shot: true),
                V("hidden pair faces: leaves off", v => v.Skip[Cutout] = 1),
                V("hidden pair faces: render scale 0.5", v => v.RenderScale = 0.5f),
                V("hidden pair faces: base (drift check)")
            };
        }

        /// <summary>One world at the probe's draw distance, then every pose: wait for it, measure, count.</summary>
        private IEnumerator RunPoses(){
            _text.AppendLine(string.Format(Inv, "draw distance {0}, {1} pose(s), {2:0.0} s warm-up and {3:0.#} s measured " +
                                                "per variant; spectator, HUD hidden, clock standing", _draw, _poses.Count,
                WarmSeconds, _measureSeconds));
            yield return LoadScene(false);
            if (_finished) yield break;

            ICommandView view = null;
            float deadline = Time.realtimeSinceStartup + PoseTimeoutSeconds;
            while (view is not{ Released: true }){
                if (Time.realtimeSinceStartup > deadline){
                    Finish("no released player with a view");
                    yield break;
                }

                yield return null;
                view = CommandConsole.Active?.Context.Get<ICommandView>();
            }

            CommandContext context = CommandConsole.Active.Context;
            if (_poseSeed is{ } seed && context.Get<ICommandWorldInfo>()?.Seed != seed){
                Finish($"the poses are for seed {seed}, the world has another one");
                yield break;
            }

            if (context.Get<ICommandMovement>()?.TrySetMode("spectator") != true){
                Finish("no spectator mode");
                yield break;
            }

            if (context.Get<ICommandHud>() is{ } hud) hud.Visible = false;
            ICommandClock clock = context.Get<ICommandClock>();
            if (clock != null) clock.Frozen = true;
            foreach (ProbePose pose in _poses){
                if (clock != null) clock.TimeOfDay = pose.TimeOfDay;
                view.SetView(pose.Eye, pose.Yaw, pose.Pitch);
                float start = Time.realtimeSinceStartup;
                yield return WaitForPose(pose);
                float waited = Time.realtimeSinceStartup - start;
                float settle = Time.realtimeSinceStartup + PoseSettleSeconds;
                while (Time.realtimeSinceStartup < settle) yield return null;

                VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
                _text.AppendLine();
                _text.AppendLine(string.Format(Inv, "Pose {0}: eye {1}, yaw {2:0.#}, pitch {3:0.#}, {4:0.0} h; {5} after " +
                                                    "{6:0.0} s; points per layer (all partitions): solid {7:N0}, " +
                                                    "transparent {8:N0}, foliage {9:N0}, cut-out {10:N0}",
                    pose.Name, view.Eye, view.Yaw, view.Pitch, pose.TimeOfDay,
                    VoxelWorld.Instance.PipelineIdle ? "built" : "NOT BUILT", waited,
                    renderer.AllocatedPoints(Solid), renderer.AllocatedPoints(Transparent),
                    renderer.AllocatedPoints(Foliage), renderer.AllocatedPoints(Cutout)));
                if (_measure){
                    AppendTableHead();
                    yield return Run(PoseVariants(), pose.Name + " ", yaw => Aim(view, pose, yaw));
                }

                Aim(view, pose);
                if (_reach) AppendReach(ReachCount.Count(VoxelWorld.Instance, renderer, view.Camera));
                File.WriteAllText(_outPath, _text.ToString());
            }
        }

        /// <summary>Puts the view back to the pose where something moved it; otherwise it only looks.</summary>
        private static void Aim(ICommandView view, ProbePose pose, float turned = 0f){
            float yaw = pose.Yaw + turned;
            if ((view.Eye - pose.Eye).sqrMagnitude > 1e-4f || Mathf.Abs(Mathf.DeltaAngle(view.Yaw, yaw)) > 0.01f ||
                Mathf.Abs(view.Pitch - pose.Pitch) > 0.01f)
                view.SetView(pose.Eye, yaw, pose.Pitch);
        }

        /// <summary>Until the pose's chunk is loaded and no stage and no build has had work for 20 frames.</summary>
        private static IEnumerator WaitForPose(ProbePose pose){
            int3 column = new(Mathf.FloorToInt(pose.Eye.x), 0, Mathf.FloorToInt(pose.Eye.z));
            float deadline = Time.realtimeSinceStartup + PoseTimeoutSeconds;
            int quiet = 0;
            while (quiet < 20 && Time.realtimeSinceStartup < deadline){
                yield return null;
                VoxelWorld world = VoxelWorld.Instance;
                quiet = world.PipelineIdle && world.IsChunkLoaded(column) ? quiet + 1 : 0;
            }
        }

        private void AppendReach(ReachCount.Result count){
            _text.AppendLine();
            _text.AppendLine(string.Format(Inv, "Reach count: {0:N0} partitions, {1:N0} in the frustum; the plain walk reaches " +
                                                "{2:N0}, the straight walk {3:N0}, in a wider frustum {4:N0}, in all " +
                                                "directions {5:N0}{6}", count.Partitions, count.InView,
                count.PlainReached, count.StraightReached, count.WideReached, count.PartitionReached, count.NoView ? "; the eye is in rock or below the world, all count as reached" : ""));
            _text.AppendLine("| layer | pages | page fill | points | in the frustum: points (pages) | of these the plain walk " +
                             "leaves out | the straight walk leaves out | in a wider frustum | in all directions |");
            _text.AppendLine("|---|---|---|---|---|---|---|---|---|");
            string[] names ={ "solid", "transparent", "foliage", "cut-out" };
            for (int l = 0; l < count.Layers.Length; l++){
                ReachCount.Layer c = count.Layers[l];
                _text.AppendLine(string.Format(Inv, "| {0} | {1:N0} | {2:0.0} % | {3:N0} | {4:N0} ({5:N0}) | {6:N0} ({7:0.0} %) | " +
                                                    "{8:N0} ({9:0.0} %) | {10:N0} ({11:0.0} %) | {12:N0} ({13:0.0} %) |", names[l], c.Pages, 100f * c.Fill, c.Points,
                    c.ViewPoints, c.ViewPages, c.ViewPoints - c.PlainPoints, Share(c.ViewPoints - c.PlainPoints, c.ViewPoints),
                    c.ViewPoints - c.StraightPoints, Share(c.ViewPoints - c.StraightPoints, c.ViewPoints),
                    c.ViewPoints - c.WidePoints, Share(c.ViewPoints - c.WidePoints, c.ViewPoints),
                    c.ViewPoints - c.PartitionPoints, Share(c.ViewPoints - c.PartitionPoints, c.ViewPoints)));
            }
        }

        private static double Share(long part, long whole){
            return whole > 0 ? 100.0 * part / whole : 0.0;
        }

        /// <summary>A fresh world at the probe's draw distance, the focus at the stand pose, built and settled.</summary>
        private IEnumerator LoadWorld(bool hidePairFaces){
            yield return LoadScene(hidePairFaces);
            if (_finished) yield break;

            VoxelWorld world = VoxelWorld.Instance;
            GoalRunRig.FlightBody(world.FocusTransform);
            PipelineStages stages = new(world);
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
            _text.AppendLine();
            _text.AppendLine(string.Format(Inv, "World {0}: draw {1}, built in {2:0.0} s; focus at {3}; points per layer " +
                                                "(all partitions): solid {4:N0}, transparent {5:N0}, foliage {6:N0}, " +
                                                "cut-out {7:N0}",
                hidePairFaces ? "with the face between two cut-out blocks hidden" : "as shipped",
                world.Settings.Chunk.DrawDistance, built, world.FocusTransform.position,
                renderer.AllocatedPoints(Solid), renderer.AllocatedPoints(Transparent), renderer.AllocatedPoints(Foliage),
                renderer.AllocatedPoints(Cutout)));
            AppendTableHead();
        }

        private void AppendTableHead(){
            _text.AppendLine($"Partitions out of reach are {(VoxelWorld.Instance.Settings.Renderer.cullUnreachable ? "left out" : "drawn")} where a row does not name them.");
            _text.AppendLine();
            _text.AppendLine("| variant | frame p50 | frame p95 | GPU p50 | GPU p95 | CPU main p50 | render thread p50 | " +
                             "draw calls | SetPass | visible points solid / transp. / foliage / cut-out (pages × 256) | " +
                             "unfocused frames |");
            _text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        }

        /// <summary>The scene loaded again at the probe's draw distance, up to the frame after everything started.</summary>
        private IEnumerator LoadScene(bool hidePairFaces){
            VoxelWorld world = VoxelWorld.Instance;
            if (world == null || world.Scheduler == null){
                Finish("no voxel world in the scene");
                yield break;
            }

            PipelineStages stages = new(world);
            float deadline = Time.realtimeSinceStartup + 300f;
            while (!stages.Idle && Time.realtimeSinceStartup < deadline) yield return null;

            PointBuilderHandler.DiagnosticHideCutoutPairFaces = hidePairFaces;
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
        }

        /// <param name="variants">What is switched off, one after the other.</param>
        /// <param name="shotPrefix">In front of the variant's name in the names of the screenshots.</param>
        /// <param name="aim">
        ///     Puts the camera back in every frame, after the player's input and before the frame is drawn, so the mouse
        ///     cannot turn the view; null where nothing moves it.
        /// </param>
        private IEnumerator Run(List<Variant> variants, string shotPrefix = "", Action<float> aim = null){
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            UniversalRenderPipelineAsset urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            float shippedScale = urp ? urp.renderScale : 1f;
            bool shippedCull = VoxelWorld.Instance.Settings.Renderer.cullUnreachable;
            List<CullingLayerStats> stats = new();
            using ProfilerRecorder drawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            using ProfilerRecorder setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");

            DetailLimits.Marked = false; // the colours are a shader variant of their own
            foreach (Variant variant in variants){
                for (int l = 0; l < Layers; l++){
                    renderer.DiagnosticSkipMaterials[l] = variant.Skip[l];
                    renderer.DiagnosticMaxDistance[l] = variant.MaxDistance[l];
                }

                renderer.DrawClouds = !variant.NoClouds;
                renderer.CullUnreachable = variant.CullUnreachable ?? shippedCull;
                VoxelWind.On = variant.Wind;
                DetailLimits.Reset();
                foreach ((Detail part, float blocks) in variant.Limits) DetailLimits.Set(part, blocks);
                FarLeaves.Closed = !variant.LeavesOpen;
                renderer.DrawSmoke = variant.Smoke;
                renderer.CollectCullingStats = true;
                if (urp) urp.renderScale = variant.RenderScale * shippedScale;

                float warm = Time.realtimeSinceStartup + WarmSeconds;
                while (Time.realtimeSinceStartup < warm){
                    aim?.Invoke(0f);
                    FrameTimingManager.CaptureFrameTimings();
                    yield return null;
                }

                Samples s = new();
                float begin = Time.realtimeSinceStartup, end = begin + _measureSeconds;
                while (Time.realtimeSinceStartup < end){
                    yield return null;
                    aim?.Invoke(variant.Turning ? 360f * (Time.realtimeSinceStartup - begin) / _measureSeconds : 0f);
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
                        Path.GetFileNameWithoutExtension(_outPath) + "-" + Slug(shotPrefix + variant.Name,
                            aim != null ? PoseSlugLength : SlugLength) + ".png");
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
            renderer.DrawSmoke = true;
            renderer.CullUnreachable = shippedCull;
            DetailLimits.Reset();
            FarLeaves.Closed = true;
            if (urp) urp.renderScale = shippedScale;
            if (!FrameTimingManager.IsFeatureEnabled())
                _text.AppendLine("  (frame timing stats are off in this build: no GPU or CPU thread times)");
        }

        private static string Ms(List<float> values, float quantile){
            if (values.Count == 0) return "n/a";
            float[] sorted = values.ToArray();
            Array.Sort(sorted);
            int index = Mathf.Clamp(Mathf.CeilToInt(quantile * sorted.Length) - 1, 0, sorted.Length - 1);
            return sorted[index].ToString("0.00", Inv);
        }

        private static string Slug(string name, int length){
            StringBuilder slug = new();
            foreach (char c in name){
                if (char.IsLetterOrDigit(c)) slug.Append(char.ToLowerInvariant(c));
                else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
                if (slug.Length >= length) break;
            }

            return slug.ToString().Trim('-');
        }

        private void Finish(string problem){
            if (_finished) return;
            _finished = true;
            PointBuilderHandler.DiagnosticHideCutoutPairFaces = false;
            if (problem != null) _text.AppendLine("PROBLEM: " + problem);
            _text.AppendLine(string.Format(Inv, "finished {0:yyyy-MM-dd HH:mm:ss}", DateTime.Now));
            try{
                File.WriteAllText(_outPath, _text.ToString());
            }
            catch (Exception e){
                Debug.LogException(e); // a file that cannot be written must not keep the player running
                problem ??= "the result was not written";
            }

            Application.Quit(problem == null ? 0 : 1);
        }
    }
}
