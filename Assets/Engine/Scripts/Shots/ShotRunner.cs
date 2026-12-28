using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Engine.Scripts.Commands;
using Engine.Scripts.World;
using Unity.Mathematics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Engine.Scripts.Shots{
    /// <summary>
    ///     Takes the pictures of a <see cref="ShotList" /> in the running game (DEC-897…899). The player goes to
    ///     Spectator, the clock stops at the list's time and the HUD is hidden. Per spot the player's eye is moved there
    ///     once and the runner waits until the world around it is built (<see cref="VoxelWorld.PipelineIdle" /> for
    ///     <see cref="QuietFrames" /> frames and <see cref="QuietSeconds" />, at most <see cref="SpotTimeoutSeconds" />);
    ///     then every shot of the spot is taken, one per frame: the eye is posed and the player's camera renders into a
    ///     texture of the list's size, written as a PNG. A shot with <c>hud</c> is a screen capture at the Game view's
    ///     size instead. At the end mode, clock, HUD and view are put back and <c>manifest.json</c> is written next to
    ///     the pictures. Started by the console command <c>shots</c> or, from a shell, by <see cref="Run" />.
    /// </summary>
    public sealed class ShotRunner : MonoBehaviour{
        /// <summary>Frames the world must stay built in a row before a spot counts as ready.</summary>
        public const int QuietFrames = 10;

        /// <summary>Seconds the world must stay built before a spot counts as ready.</summary>
        public const float QuietSeconds = 0.3f;

        /// <summary>Longest wait for a spot; after it the spot's shots are taken anyway and marked as timed out.</summary>
        public const float SpotTimeoutSeconds = 90f;

        public const string ManifestName = "manifest.json";

        private static ShotRunner _running;

        private readonly Stopwatch _clockRun = new();
        private ICommandClock _clock;
        private CommandConsole _console;
        private bool[] _timedOut;
        private string[] _errors;
        private ICommandHud _hud;
        private ShotList _list;
        private int? _worldSeed;
        private ICommandMovement _movement;
        private string _out, _source;
        private Phase _phase;
        private int _quiet, _shot, _spot, _taken, _captureFrame;
        private int _rewaitShot = -1; // the shot that already waited once for its own chunk
        private float _quietSince, _waitStart;
        private float[] _renderMs, _waitMs;
        private RenderTexture _rt;
        private DateTime _started;
        private Texture2D _texture;
        private ICommandView _view;
        private VoxelWorld _world;

        // what the run puts back at the end
        private string _oldMode;
        private float _oldTime, _oldYaw, _oldPitch, _oldFov;
        private bool _oldFrozen, _oldHud, _hasClock;
        private Vector3 _oldEye, _oldFeet;
        private ICommandPlayer _player;

        private enum Phase{
            Move,
            Wait,
            Shoot,
            HudCapture,
            Done
        }

        /// <summary>What the runner does or did last, e.g. "spot 2/3 cone-east: waiting" or "done 30/30 …".</summary>
        public static string Status{ get; private set; } = "idle";

        public static bool IsRunning => _running;

        /// <summary>The folder of the running or last run; null before the first.</summary>
        public static string LastFolder{ get; private set; }

        /// <summary>Where <c>shots &lt;name&gt;</c> looks for lists given by name: Docs/Tools/shots in the project.</summary>
        public static string ListFolder => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Docs", "Tools", "shots"));

        /// <summary>Where a run writes when no folder is given: Temp/shots in the Editor, the player's data folder in a build.</summary>
        public static string DefaultRoot => Application.isEditor
            ? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Temp", "shots"))
            : Path.Combine(Application.persistentDataPath, "Shots");

        // ── Starting and stopping ────────────────────────────────────────────

        /// <summary>
        ///     Starts a list with the game console's player, clock and HUD, for a shell script's one eval. Returns at
        ///     once with the start line, or the reason it did not start; follow <see cref="Status" /> and wait for the
        ///     manifest.
        /// </summary>
        /// <param name="list">A file path, or the name of a list in <see cref="ListFolder" />.</param>
        /// <param name="outFolder">Where the pictures go; a new folder under <see cref="DefaultRoot" /> when null.</param>
        public static string Run(string list, string outFolder = null){
            CommandConsole console = CommandConsole.Active;
            if (console == null) return "Not started: there is no game console (the HUD is missing).";
            Start(console.Context, list, outFolder, out string message);
            return message;
        }

        /// <summary>Reads a list (a path, or a name in <see cref="ListFolder" />) and starts it.</summary>
        public static bool Start(CommandContext context, string list, string outFolder, out string message){
            if (_running){
                message = "A shot run is going: " + Status;
                return false;
            }

            string path = FindList(list);
            if (path == null){
                message = $"There is no shot list '{list}'.";
                return false;
            }

            if (!ShotList.TryParse(File.ReadAllText(path), out ShotList shots, out string error)){
                message = $"{Path.GetFileName(path)}: {error}.";
                return false;
            }

            return Start(context, shots, outFolder, path, out message);
        }

        /// <summary>Starts a parsed list; <paramref name="source" /> is noted in the manifest.</summary>
        public static bool Start(CommandContext context, ShotList list, string outFolder, string source, out string message){
            if (_running){
                message = "A shot run is going: " + Status;
                return false;
            }

            ICommandView view = context?.Get<ICommandView>();
            ICommandMovement movement = context?.Get<ICommandMovement>();
            if (view == null || !view.Camera || movement == null){
                message = "There is no player camera to shoot with.";
                return false;
            }

            VoxelWorld world = VoxelWorld.Instance;
            if (!world){
                message = "There is no world.";
                return false;
            }

            ICommandWorldInfo info = context.Get<ICommandWorldInfo>();
            if (list.Seed.HasValue && info != null && info.Seed != list.Seed.Value){
                message = $"The list is for seed {list.Seed.Value}; this world has seed {info.Seed}.";
                return false;
            }

            string folder = string.IsNullOrEmpty(outFolder)
                ? Path.Combine(DefaultRoot, $"{list.Name}-{DateTime.Now:yyyyMMdd-HHmmss}")
                : Path.GetFullPath(outFolder);
            try{
                Directory.CreateDirectory(folder);
            }
            catch (Exception e){
                message = $"Cannot write to {folder}: {e.Message}";
                return false;
            }

            ShotRunner runner = new GameObject("ShotRunner").AddComponent<ShotRunner>();
            runner.Begin(context, list, folder, source, view, movement, world);
            message = $"Shooting {list.Shots.Count} shots at {list.Spots.Count} spots into {folder}.";
            return true;
        }

        /// <summary>Stops the running list after the shot it is on; what is taken stays, the manifest says "stopped".</summary>
        public static bool Stop(){
            if (!_running) return false;
            _running.Finish("stopped");
            return true;
        }

        /// <summary>The file of a list given as a path or as a name in <see cref="ListFolder" />; null when there is none.</summary>
        public static string FindList(string list){
            if (string.IsNullOrWhiteSpace(list)) return null;
            if (File.Exists(list)) return Path.GetFullPath(list);
            string named = Path.Combine(ListFolder, list);
            if (File.Exists(named)) return named;
            return File.Exists(named + ".json") ? named + ".json" : null;
        }

        // ── The run ──────────────────────────────────────────────────────────

        private void Begin(CommandContext context, ShotList list, string folder, string source, ICommandView view,
            ICommandMovement movement, VoxelWorld world){
            _running = this;
            _console = context.Console;
            _list = list;
            _out = folder;
            _source = source;
            _view = view;
            _movement = movement;
            _world = world;
            _clock = context.Get<ICommandClock>();
            _hud = context.Get<ICommandHud>();
            _worldSeed = context.Get<ICommandWorldInfo>()?.Seed ?? _list.Seed;
            LastFolder = folder;

            int spots = list.Spots.Count, shots = list.Shots.Count;
            _waitMs = new float[spots];
            _timedOut = new bool[spots];
            _renderMs = new float[shots];
            _errors = new string[shots];

            _oldMode = movement.Mode;
            _oldEye = view.Eye;
            _player = context.Player;
            _oldFeet = _player?.Position ?? default;
            _oldYaw = view.Yaw;
            _oldPitch = view.Pitch;
            _oldFov = view.Camera.fieldOfView;
            _hasClock = _clock != null;
            if (_hasClock){
                _oldTime = _clock.TimeOfDay;
                _oldFrozen = _clock.Frozen;
                _clock.Frozen = true;
            }

            _oldHud = _hud?.Visible ?? false;
            if (_hud != null) _hud.Visible = false;
            movement.TrySetMode("spectator");

            _rt = new RenderTexture(list.Width, list.Height, 24);
            _texture = new Texture2D(list.Width, list.Height, TextureFormat.RGB24, false);
            _started = DateTime.Now;
            _clockRun.Restart();
            _spot = list.Shots[0].Spot;
            _phase = Phase.Move;
            Status = "starting";
        }

        private void Update(){
            if (_phase == Phase.Done) return;
            try{
                Step();
            }
            catch (Exception e){
                Debug.LogException(e);
                Finish("failed: " + e.Message);
            }
        }

        private void Step(){
            switch (_phase){
                case Phase.Move:
                    MoveToSpot();
                    break;
                case Phase.Wait:
                    WaitForWorld();
                    break;
                case Phase.Shoot:
                    Shoot();
                    break;
                case Phase.HudCapture:
                    // the screen capture was written at the end of the last frame
                    if (Time.frameCount <= _captureFrame) return;
                    if (_hud != null) _hud.Visible = false;
                    _view.Camera.fieldOfView = _oldFov;
                    _shot++;
                    _phase = Phase.Shoot;
                    break;
            }
        }

        private void MoveToSpot(){
            ShotSpot spot = _list.Spots[_spot];
            PlannedShot first = _list.Shots[_shot];
            _view.SetView(spot.At, first.Yaw, first.Pitch);
            SetTime(first.Time);
            StartWait();
            Status = $"spot {_spot + 1}/{_list.Spots.Count} {spot.Name}: waiting for the world";
        }

        private void StartWait(){
            _waitStart = Time.realtimeSinceStartup;
            _quiet = 0;
            _phase = Phase.Wait;
        }

        private void WaitForWorld(){
            float now = Time.realtimeSinceStartup;
            Vector3 eye = _view.Eye;
            bool built = _view.Released && _world.PipelineIdle &&
                         _world.IsChunkLoaded(new int3(Mathf.FloorToInt(eye.x), 0, Mathf.FloorToInt(eye.z)));
            if (built){
                if (_quiet++ == 0) _quietSince = now;
                if (_quiet >= QuietFrames && now - _quietSince >= QuietSeconds){
                    EndWait(false, now);
                    return;
                }
            }
            else{
                _quiet = 0;
            }

            if (now - _waitStart > SpotTimeoutSeconds) EndWait(true, now);
        }

        private void EndWait(bool timedOut, float now){
            _waitMs[_spot] += (now - _waitStart) * 1000f;
            _timedOut[_spot] |= timedOut;
            _phase = Phase.Shoot;
            Status = $"spot {_spot + 1}/{_list.Spots.Count} {_list.Spots[_spot].Name}: shooting";
        }

        private void Shoot(){
            if (_shot >= _list.Shots.Count){
                Finish("done");
                return;
            }

            PlannedShot shot = _list.Shots[_shot];
            if (shot.Spot != _spot){
                _spot = shot.Spot;
                _phase = Phase.Move;
                return;
            }

            // a changed time of day reaches the light a frame later
            if (SetTime(shot.Time)) return;

            _view.SetView(shot.Eye, shot.Yaw, shot.Pitch);
            Vector3 eye = _view.Eye;
            if (_rewaitShot != _shot &&
                !_world.IsChunkLoaded(new int3(Mathf.FloorToInt(eye.x), 0, Mathf.FloorToInt(eye.z)))){
                // the shot lies outside what the spot's wait built: wait again where it is, once; a wait that
                // gives up marks the spot timed out and the shot is taken as it is
                _rewaitShot = _shot;
                StartWait();
                return;
            }

            string path = Path.Combine(_out, shot.File);
            Stopwatch watch = Stopwatch.StartNew();
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (shot.Hud){
                    if (_hud != null){
                        _hud.CloseConsole();
                        _hud.Visible = true;
                    }

                    _view.Camera.fieldOfView = Fov(shot);
                    ScreenCapture.CaptureScreenshot(path);
                    _captureFrame = Time.frameCount;
                    _phase = Phase.HudCapture;
                    _taken++;
                    return;
                }

                Render(_view.Camera, _rt, _texture, Fov(shot));
                File.WriteAllBytes(path, _texture.EncodeToPNG());
                _taken++;
            }
            catch (Exception e){
                _errors[_shot] = e.Message;
            }
            finally{
                _renderMs[_shot] = (float)watch.Elapsed.TotalMilliseconds;
            }

            _shot++;
        }

        /// <summary>Sets the clock; true when that changed the time, so the shot waits a frame for the light.</summary>
        private bool SetTime(float hours){
            if (!_hasClock || Mathf.Abs(Mathf.DeltaAngle(_clock.TimeOfDay * 15f, hours * 15f)) < 1e-3f) return false;
            _clock.TimeOfDay = hours;
            return true;
        }

        private float Fov(PlannedShot shot){
            return shot.Fov > 0f ? shot.Fov : _oldFov;
        }

        /// <summary>Renders the camera into the texture and reads it back; the camera is left as it was.</summary>
        public static void Render(Camera camera, RenderTexture target, Texture2D into, float fov){
            RenderTexture oldTarget = camera.targetTexture;
            float oldFov = camera.fieldOfView;
            RenderTexture oldActive = RenderTexture.active;
            try{
                camera.fieldOfView = fov;
                camera.targetTexture = target;
                camera.aspect = (float)target.width / target.height;
                camera.Render();
                RenderTexture.active = target;
                into.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
                into.Apply(false);
            }
            finally{
                RenderTexture.active = oldActive;
                camera.targetTexture = oldTarget;
                camera.ResetAspect();
                camera.fieldOfView = oldFov;
            }
        }

        /// <summary>One picture of the camera's current view, written as a PNG (the console's <c>shot</c>).</summary>
        public static void Capture(Camera camera, int width, int height, string path){
            RenderTexture target = new(width, height, 24);
            Texture2D texture = new(width, height, TextureFormat.RGB24, false);
            try{
                Render(camera, target, texture, camera.fieldOfView);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally{
                Destroy(target);
                Destroy(texture);
            }
        }

        // ── The end ──────────────────────────────────────────────────────────

        private void Finish(string how){
            if (_phase == Phase.Done) return;
            _phase = Phase.Done;
            if (_running == this) _running = null; // the object goes only at the end of the frame
            _clockRun.Stop();
            Restore();

            int timedOut = 0, failed = 0;
            foreach (bool t in _timedOut)
                if (t) timedOut++;
            foreach (string e in _errors)
                if (e != null) failed++;

            string manifest = Path.Combine(_out, ManifestName);
            try{
                File.WriteAllText(manifest, Manifest(how));
            }
            catch (Exception e){
                how += $" (manifest not written: {e.Message})";
            }

            StringBuilder status = new();
            status.Append(how).Append(' ').Append(_taken).Append('/').Append(_list.Shots.Count).Append(" shots in ")
                .Append((_clockRun.ElapsedMilliseconds / 1000f).ToString("0.0", CultureInfo.InvariantCulture)).Append(" s");
            if (timedOut > 0) status.Append(", ").Append(timedOut).Append(" spot(s) timed out");
            if (failed > 0) status.Append(", ").Append(failed).Append(" shot(s) failed");
            status.Append(": ").Append(_out);
            Status = status.ToString();
            if (_console != null){
                if (how == "done" && timedOut == 0 && failed == 0) _console.Print("Shots " + Status);
                else _console.PrintError("Shots " + Status);
            }

            Destroy(gameObject);
        }

        private void Restore(){
            try{
                if (_hud != null) _hud.Visible = _oldHud;
                if (_hasClock){
                    _clock.TimeOfDay = _oldTime;
                    _clock.Frozen = _oldFrozen;
                }

                if (_view.Camera) _view.Camera.fieldOfView = _oldFov;
                // the mode first: a walking player moved back is held until the ground there is built again
                if (_oldMode != null && _oldMode != "none") _movement.TrySetMode(_oldMode);
                _view.SetView(_oldEye, _oldYaw, _oldPitch);
                // the eye of a crawling or sneaking player was lower over the feet than the one of the spectator is
                _player?.Teleport(_oldFeet);
            }
            catch (Exception e){
                Debug.LogException(e);
            }
        }

        private void OnDestroy(){
            if (_phase != Phase.Done && _list != null) Finish("stopped");
            if (_rt) Destroy(_rt);
            if (_texture) Destroy(_texture);
            if (_running == this) _running = null;
        }

        private string Manifest(string how){
            CultureInfo c = CultureInfo.InvariantCulture;
            StringBuilder j = new();
            j.Append("{\n");
            j.Append("  \"list\": ").Append(Quote(_list.Name)).Append(",\n");
            j.Append("  \"source\": ").Append(Quote(_source)).Append(",\n");
            j.Append("  \"status\": ").Append(Quote(how)).Append(",\n");
            j.Append("  \"seed\": ").Append(_worldSeed.HasValue ? _worldSeed.Value.ToString(c) : "null").Append(",\n");
            j.Append("  \"drawDistance\": ").Append(_world ? _world.DrawDistance.ToString(c) : "null").Append(",\n");
            j.Append("  \"width\": ").Append(_list.Width.ToString(c)).Append(", \"height\": ").Append(_list.Height.ToString(c))
                .Append(",\n");
            j.Append("  \"started\": ").Append(Quote(_started.ToString("yyyy-MM-dd HH:mm:ss", c))).Append(",\n");
            j.Append("  \"seconds\": ").Append((_clockRun.ElapsedMilliseconds / 1000f).ToString("0.0", c)).Append(",\n");
            j.Append("  \"taken\": ").Append(_taken.ToString(c)).Append(", \"planned\": ").Append(_list.Shots.Count.ToString(c))
                .Append(",\n");
            j.Append("  \"spots\": [\n");
            for (int s = 0; s < _list.Spots.Count; s++){
                ShotSpot spot = _list.Spots[s];
                j.Append("    {\"name\": ").Append(Quote(spot.Name)).Append(", \"at\": ").Append(Vec(spot.At))
                    .Append(", \"waitMs\": ").Append(_waitMs[s].ToString("0", c))
                    .Append(", \"timedOut\": ").Append(_timedOut[s] ? "true" : "false").Append(", \"shots\": [\n");
                bool first = true;
                for (int i = 0; i < _list.Shots.Count; i++){
                    PlannedShot shot = _list.Shots[i];
                    if (shot.Spot != s) continue;
                    if (!first) j.Append(",\n");
                    first = false;
                    bool taken = i < _shot || (i == _shot && _phase == Phase.HudCapture);
                    j.Append("      {\"name\": ").Append(Quote(shot.Name)).Append(", \"file\": ").Append(Quote(shot.File))
                        .Append(", \"eye\": ").Append(Vec(shot.Eye))
                        .Append(", \"yaw\": ").Append(shot.Yaw.ToString("0.##", c))
                        .Append(", \"pitch\": ").Append(shot.Pitch.ToString("0.##", c))
                        .Append(", \"fov\": ").Append(Fov(shot).ToString("0.##", c))
                        .Append(", \"time\": ").Append(shot.Time.ToString("0.##", c))
                        .Append(", \"hud\": ").Append(shot.Hud ? "true" : "false")
                        .Append(", \"taken\": ").Append(taken && _errors[i] == null ? "true" : "false")
                        .Append(", \"renderMs\": ").Append(_renderMs[i].ToString("0.0", c))
                        .Append(", \"error\": ").Append(_errors[i] == null ? "null" : Quote(_errors[i])).Append('}');
                }

                j.Append("\n    ]}").Append(s + 1 < _list.Spots.Count ? ",\n" : "\n");
            }

            j.Append("  ]\n}\n");
            return j.ToString();
        }

        private static string Vec(Vector3 v){
            CultureInfo c = CultureInfo.InvariantCulture;
            return $"[{v.x.ToString("0.##", c)}, {v.y.ToString("0.##", c)}, {v.z.ToString("0.##", c)}]";
        }

        private static string Quote(string text){
            if (text == null) return "null";
            StringBuilder q = new("\"");
            foreach (char ch in text)
                switch (ch){
                    case '"': q.Append("\\\""); break;
                    case '\\': q.Append("\\\\"); break;
                    case '\n': q.Append("\\n"); break;
                    case '\r': q.Append("\\r"); break;
                    case '\t': q.Append("\\t"); break;
                    default:
                        if (ch < ' ') q.Append("\\u").Append(((int)ch).ToString("x4"));
                        else q.Append(ch);
                        break;
                }

            return q.Append('"').ToString();
        }
    }
}
