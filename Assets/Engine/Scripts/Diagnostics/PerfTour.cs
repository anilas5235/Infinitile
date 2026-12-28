using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.Shots;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Engine.Scripts.Diagnostics{
    /// <summary>
    ///     The tour of a player build through the places of the performance suite: started with
    ///     <c>-perftour &lt;samples.json&gt;</c>, the chunk list of a suite run, it measures the frame times at every place the
    ///     player can see, writes them to <c>tour.json</c> with a picture per place, and quits. Without the flag nothing of it is
    ///     created.
    ///     <para>
    ///         One world at draw distance 12, uncapped, the player in spectator mode with the HUD hidden, the clock standing at
    ///         midday. At every place: a jump there and the time until the world round it is built, then one full turn at eye height.
    ///         At a biome also a look from <see cref="AboveHeight" /> blocks higher, and a flight of <see cref="FlightLength" /> blocks
    ///         at the height of the goal run (<see cref="GoalRunRig.FlightHeight" />), so the numbers compare with its flights; over high mountains it goes higher.
    ///     </para>
    ///     <para>
    ///         Optional arguments: <c>-perftour-out &lt;folder&gt;</c> (default: <c>GoalRunResults</c> next to the executable),
    ///         <c>-perftour-only a,b</c> (rows by name), <c>-perftour-draw &lt;n&gt;</c>, <c>-perftour-short</c> (every part a tenth as
    ///         long, to try the tour; its numbers do not count).
    ///     </para>
    /// </summary>
    internal sealed class PerfTour : MonoBehaviour{
        internal const string Flag = "-perftour";
        private const string OutFlag = "-perftour-out", OnlyFlag = "-perftour-only", DrawFlag = "-perftour-draw", ShortFlag = "-perftour-short";
        private const string ResultFolder = "GoalRunResults", ResultFile = "tour.json";

        /// <summary>Seconds of the parts, and before the first of them at a place and before each next one, where nothing is measured.</summary>
        private const float TurnSeconds = 10f, AboveSeconds = 5f, FlightSeconds = 15f, SettleSeconds = 1f;

        private const float FlightSpeed = 40f, AboveHeight = 40f;

        /// <summary>The way of a flight in blocks.</summary>
        public const float FlightLength = FlightSeconds * FlightSpeed;

        private const float LoadTimeoutSeconds = 180f, StartTimeoutSeconds = 360f, SlackSeconds = 30f;

        /// <summary>Directions a turn is split into to find the slowest.</summary>
        private const int Sectors = 36;

        /// <summary>Frames a part has room for without growing: 15 s at 2000 per second.</summary>
        private const int SampleCapacity = 30000;

        private string _listPath, _folder, _only;
        private int _draw = 12;
        private float _scale = 1f, _deadline = float.MaxValue;
        private bool _finished;
        private static int s_errors;
        private static string s_firstError = "";
        private readonly PerfTourResult _result = new();
        private readonly List<PerfTourStop> _stops = new();
        private readonly List<float> _ms = new(SampleCapacity);
        private readonly float[] _sectorMs = new float[Sectors];
        private readonly int[] _sectorFrames = new int[Sectors];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void MarkAutomatedIfRequested(){
            if (Value(Flag) == null) return;
            AutomatedRun.Active = true;
            s_errors = 0;
            s_firstError = "";
            Application.logMessageReceivedThreaded += CountErrors; // jobs log from their own threads
        }

        private static void CountErrors(string message, string stackTrace, LogType type){
            if (type is not (LogType.Error or LogType.Exception or LogType.Assert)) return;
            if (Interlocked.Increment(ref s_errors) == 1) s_firstError = message;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void StartIfRequested(){
            if (Value(Flag) is not{ } list){
                if (Array.IndexOf(Environment.GetCommandLineArgs(), Flag) < 0) return;
                Debug.LogError($"{Flag} needs the path of a chunk list");
                Application.Quit(1);
                return;
            }

            GameObject host = new("PerfTour");
            DontDestroyOnLoad(host);
            PerfTour tour = host.AddComponent<PerfTour>();
            tour._listPath = list;
            tour._folder = Value(OutFlag) ?? Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", ResultFolder);
            tour._only = Value(OnlyFlag);
            if (int.TryParse(Value(DrawFlag), NumberStyles.Integer, CultureInfo.InvariantCulture, out int draw) && draw > 0) tour._draw = draw;
            if (Array.IndexOf(Environment.GetCommandLineArgs(), ShortFlag) >= 0) tour._scale = .1f;
        }

        private static string Value(string flag){
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.FindIndex(args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        private void Awake(){
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Application.runInBackground = true;
        }

        private void Update(){
            if (_finished || Time.realtimeSinceStartup < _deadline) return;
            StopAllCoroutines();
            Finish("stopped: the tour took longer than all its waits together");
        }

        private IEnumerator Start(){
            _deadline = Time.realtimeSinceStartup + StartTimeoutSeconds;
            return RenderProbe.Guarded(Run(), e => Finish("stopped by an exception: " + e));
        }

        private IEnumerator Run(){
            Directory.CreateDirectory(_folder);
            PerfTourList list = PerfTourList.Parse(File.ReadAllText(_listPath));
            PerfTourPlace[] places = list.samples;
            if (!string.IsNullOrWhiteSpace(_only)){
                string[] names = _only.Split(',');
                places = Array.FindAll(places, p => Array.IndexOf(names, p.row) >= 0);
                if (places.Length != names.Length) throw new ArgumentException($"{OnlyFlag} names a row the list does not show: {_only}");
            }

            string info = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "build-info.txt");
            _result.date = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            _result.build = File.Exists(info) ? File.ReadAllText(info).Trim().Replace("\r", "").Replace("\n", "; ") : "";
            _result.draw = _draw;
            _result.shortened = _scale < 1f;
            _result.seed = list.seed;
            yield return FreshWorld();
            if (_finished) yield break;

            ICommandView view = null;
            while (view is not{ Released: true }){
                yield return null;
                view = CommandConsole.Active?.Context.Get<ICommandView>();
            }

            CommandContext context = CommandConsole.Active.Context;
            if (context.Get<ICommandWorldInfo>()?.Seed != list.seed) throw new InvalidOperationException($"the list is for seed {list.seed}, the world has another one");
            if (context.Get<ICommandMovement>()?.TrySetMode("spectator") != true) throw new InvalidOperationException("no spectator mode");
            if (context.Get<ICommandHud>() is{ } hud) hud.Visible = false;
            if (context.Get<ICommandClock>() is{ } clock){
                clock.Frozen = true;
                clock.TimeOfDay = ShotList.DefaultTime;
            }

            _result.workers = JobsUtility.JobWorkerCount;
            _result.cull_unreachable = VoxelWorldRenderer.Instance.CullUnreachable;
            _result.window = $"{Screen.width} x {Screen.height}, {Screen.fullScreenMode}";
            foreach (PerfTourPlace place in places){
                _deadline = Time.realtimeSinceStartup + 2f * LoadTimeoutSeconds + TurnSeconds + AboveSeconds + FlightSeconds + SlackSeconds;
                PerfTourStop stop = new(){ row = place.row, flight_share = place.flight.share };
                _stops.Add(stop);
                yield return Visit(view, place, stop);
                Write();
            }

            Finish(null);
        }

        private IEnumerator Visit(ICommandView view, PerfTourPlace place, PerfTourStop stop){
            VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
            Vector3 eye = place.eye;
            yield return Build(view, eye, 0f, 0f, stop, true);
            if (stop.problem.Length > 0) yield break;
            stop.store_pages = renderer.IntervalStoreUsedPages;
            for (int l = 0; l < 4; l++){
                stop.points += renderer.AllocatedPoints(l);
                stop.buffers += renderer.RenderBufferCount(l);
            }

            List<PerfTourPart> parts = new();
            PerfTourPart Part(string kind){
                parts.Add(new PerfTourPart{ kind = kind });
                stop.parts = parts.ToArray();
                return parts[^1];
            }

            yield return Measure(Part("turn"), TurnSeconds, t => view.SetView(eye, 360f * t, 0f), t => t);
            view.SetView(eye, parts[0].worst_yaw, 0f);
            yield return null;
            stop.shot = place.row + ".png";
            ScreenCapture.CaptureScreenshot(Path.Combine(_folder, stop.shot));
            yield return null;
            yield return null;
            if (place.flight.share <= 0f) yield break;

            PerfTourFlight flight = place.flight;
            Vector3 above = eye + Vector3.up * AboveHeight;
            yield return Measure(Part("above"), AboveSeconds, _ => view.SetView(above, flight.yaw, GoalRunRig.FlightPitch));

            Vector3 from = new(flight.x, flight.y, flight.z), way = Quaternion.Euler(0f, flight.yaw, 0f) * Vector3.forward;
            yield return Build(view, from, flight.yaw, GoalRunRig.FlightPitch, stop, false);
            if (stop.problem.Length > 0) yield break;
            yield return Measure(Part("flight"), FlightSeconds, t => view.SetView(from + way * (FlightSpeed * FlightSeconds * _scale * t), flight.yaw, GoalRunRig.FlightPitch), null, true);
        }

        /// <summary>Stands at <paramref name="eye" /> until its chunk is loaded and no stage and no build has had work for 20 frames.</summary>
        private IEnumerator Build(ICommandView view, Vector3 eye, float yaw, float pitch, PerfTourStop stop, bool record){
            view.SetView(eye, yaw, pitch);
            VoxelWorld world = VoxelWorld.Instance;
            int3 column = new(Mathf.FloorToInt(eye.x), 0, Mathf.FloorToInt(eye.z));
            float start = Time.realtimeSinceStartup, built = 0f, slowest = 0f;
            int cut = world.Scheduler.Budget.FramesCut, quiet = 0;
            yield return null; // the world takes the new focus
            while (quiet < 20){
                yield return null;
                view.SetView(eye, yaw, pitch); // a key that is pressed moves the player otherwise
                slowest = math.max(slowest, Time.unscaledDeltaTime * 1000f);
                float now = Time.realtimeSinceStartup - start;
                if (!world.PipelineIdle || !world.IsChunkLoaded(column)){
                    quiet = 0;
                    built = now;
                }
                else quiet++;
                if (now <= LoadTimeoutSeconds) continue;
                stop.problem = $"the world was not built within {LoadTimeoutSeconds:0} s";
                yield break;
            }

            if (!record) yield break;
            stop.load_seconds = built;
            stop.load_max = slowest;
            stop.load_cut = world.Scheduler.Budget.FramesCut - cut;
        }

        /// <summary>
        ///     The frames of <paramref name="seconds" />, with the view set in each of them after the player's input and before the frame
        ///     is drawn: <paramref name="pose" /> gets how much of the part is over, 0 to 1. Settles first, standing at 0.
        /// </summary>
        /// <param name="part">Takes the numbers.</param>
        /// <param name="seconds">How long the part lasts.</param>
        /// <param name="pose">Sets the view.</param>
        /// <param name="turn">For a turn: the share of the full circle, to find the slowest direction.</param>
        /// <param name="coverage">For a flight: looks how much of the world is built, as often as the goal run does.</param>
        private IEnumerator Measure(PerfTourPart part, float seconds, Action<float> pose, Func<float, float> turn = null, bool coverage = false){
            VoxelWorld world = VoxelWorld.Instance;
            PipelineStages stages = coverage ? new PipelineStages(world) : null;
            float nearLow = 1f;
            double windowSum = 0;
            int looks = 0;
            float settle = Time.realtimeSinceStartup + SettleSeconds;
            while (Time.realtimeSinceStartup < settle){
                pose(0f);
                yield return null;
            }

            _ms.Clear();
            Array.Clear(_sectorMs, 0, Sectors);
            Array.Clear(_sectorFrames, 0, Sectors);
            int cut = world.Scheduler.Budget.FramesCut, gc = GC.CollectionCount(0), unfocused = 0;
            seconds *= _scale;
            float start = Time.realtimeSinceStartup, at = 0f;
            while (at < 1f){
                pose(at);
                int sector = turn != null ? math.min((int)(turn(at) * Sectors), Sectors - 1) : 0;
                yield return null;
                // The time between the last two frames: the one just drawn with this view.
                float ms = Time.unscaledDeltaTime * 1000f;
                _ms.Add(ms);
                _sectorMs[sector] += ms;
                _sectorFrames[sector]++;
                if (!Application.isFocused) unfocused++;
                if (coverage && _ms.Count % GoalRunRig.CoverageEveryFrames == 0){
                    nearLow = math.min(nearLow, stages.Coverage(GoalRunRig.NearRadius));
                    windowSum += stages.Coverage(_draw);
                    looks++;
                }

                at = (Time.realtimeSinceStartup - start) / seconds;
            }

            FrameTimeStats.Summary s = FrameTimeStats.Summarize(_ms, 0, _ms.Count);
            part.frames = s.Count;
            part.p50 = s.P50;
            part.p95 = s.P95;
            part.p99 = s.P99;
            part.max = s.Max;
            part.over_goal = s.OverGoal;
            part.over_stutter = s.OverStutter;
            part.cut = world.Scheduler.Budget.FramesCut - cut;
            part.gc = GC.CollectionCount(0) - gc;
            part.unfocused = unfocused;
            if (looks > 0){
                part.near_low = nearLow;
                part.window_avg = (float)(windowSum / looks);
            }

            if (turn == null) yield break;
            for (int i = 0; i < Sectors; i++){
                float mean = _sectorFrames[i] > 0 ? _sectorMs[i] / _sectorFrames[i] : 0f;
                if (mean <= part.worst_ms) continue;
                part.worst_ms = mean;
                part.worst_yaw = (i + .5f) * 360f / Sectors;
            }
        }

        /// <summary>The scene loaded again with the tour's draw distance, after the world of the start has come to rest.</summary>
        private IEnumerator FreshWorld(){
            VoxelWorld world = VoxelWorld.Instance;
            if (world == null || world.Scheduler == null) throw new InvalidOperationException("no voxel world in the scene");
            PipelineStages stages = new(world);
            while (!stages.Idle) yield return null; // a job of the old world still reads its data
            world.Settings.Chunk.DrawDistance = _draw;
            AsyncOperation load = SceneManager.LoadSceneAsync(SceneManager.GetActiveScene().buildIndex, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            while (VoxelWorld.Instance == null || DataImporter.Instance == null || VoxelWorld.Instance.ChunkManager == null) yield return null;
            yield return null; // every Start has run
            if (VoxelWorld.Instance.Settings.Chunk.DrawDistance != _draw) throw new InvalidOperationException("the world did not take the draw distance");
        }

        private void Write(){
            _result.stops = _stops.ToArray();
            _result.errors = Volatile.Read(ref s_errors);
            _result.first_error = s_firstError;
            File.WriteAllText(Path.Combine(_folder, ResultFile), JsonUtility.ToJson(_result, true));
        }

        private void Finish(string problem){
            if (_finished) return;
            _finished = true;
            _result.finished = problem == null;
            _result.problem = problem ?? "";
            Application.logMessageReceivedThreaded -= CountErrors;
            try{
                Write();
            }
            catch (Exception e){
                Debug.LogException(e); // a file that cannot be written must not keep the player running
                problem ??= "the result was not written";
            }

            Application.Quit(problem == null ? 0 : 1);
        }
    }
}
