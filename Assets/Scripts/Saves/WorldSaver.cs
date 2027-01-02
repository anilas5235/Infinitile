using System;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.World;
using Player;
using UnityEngine;

namespace Saves{
    /// <summary>
    ///     Opens the saved world before the engine builds it, puts the player and the time of day back, and saves both and what was
    ///     built: every few minutes on other threads, when the player switches to another program, and when the game or the scene
    ///     ends. What was built goes first, as the file
    ///     that says the others are there is the last of the session's. A new world gets its dry start place first. Does
    ///     nothing without a <see cref="WorldSession" />. It wakes before everything else in the scene, as the world is built in
    ///     the first Awake calls.
    /// </summary>
    [DefaultExecutionOrder(-1001)]
    public sealed class WorldSaver : MonoBehaviour{
        /// <summary>Seconds between two saves while playing, and after one that failed.</summary>
        internal const float Interval = 300f, Retry = 60f;

        /// <summary>Seconds after a save at switching away in which doing it again saves nothing, unless that save failed.</summary>
        internal float AwayPause = 10f;

        private const float LongestFrame = 1f; // seconds of play time one frame counts at most

        [SerializeField] private VoxelWorld world;
        [SerializeField] private PlayerManager player;
        [SerializeField] private DayNightCycle dayNight;

        private WorldSession _session;  // null: nothing is saved
        private bool _ready;            // the world stood at the start, so there is something to save
        private bool _playerSeen;       // the player has been let go once: its pose is its own
        private bool _asked;            // this object told the engine which world to build
        private bool _quitAnyway;
        private string _broken;         // why this world could not be taken over, so nothing of the visit is kept
        private double _played;         // seconds not yet told to the session
        private float _next;
        private float _notBefore;       // after a save of the blocks that failed: a full disk is not tried every frame
        private bool _blocks;           // a save of the blocks runs
        private bool _filesNext;        // the session's files follow it
        private string _blocksProblem;
        private float _away = float.NegativeInfinity; // when switching away saved last, in real time
        private int _awayFrame = -1;                  // the frame of the last try
        private PlayerPose? _awayPose;

        /// <summary>The one of the running scene; null without a scene.</summary>
        public static WorldSaver Instance{ get; private set; }

        /// <summary>Why the last save did not work, of the player and the world or of what was built; null when both did or nothing is saved.</summary>
        public string Problem => _ready ? _session.Problem ?? _blocksProblem : _broken;

        /// <summary>The game was to end, but the world could not be saved: somebody has to say what now.</summary>
        public bool QuitRefused{ get; private set; }

        /// <summary>The way out asked for last led to the main menu, not out of the game.</summary>
        public bool ToMenu{ get; private set; }

        private void Awake(){
            Instance = this;
            WorldSession.Current ??= OpenDefault();
            _session = WorldSession.Current;
            if (_session != null && !_session.Hold()){
                Ask(WorldDescription.NotOpened(WorldSession.InUse(_session.Name)));
                WorldSession.Current = _session = null;
            }

            if (_session != null && OpenBlocks()) Ask(_session.Describe());
            Application.wantsToQuit += MayQuit;
        }

        private bool OpenBlocks(){
            try{
                _session.OpenBlocks();
                return true;
            }
            catch (Exception e){ // never without them: the generator would stand where something was built
                Debug.LogException(e);
                Ask(WorldDescription.NotOpened(e.Message));
                _session.Release();
                WorldSession.Current = _session = null;
                return false;
            }
        }

        private void Ask(WorldDescription description){
            VoxelWorld.RequestedWorld = description;
            _asked = true;
        }

        /// <summary>The world played last, or a first one, in a run that keeps worlds. One that cannot be opened stops the start with its sentence.</summary>
        private WorldSession OpenDefault(){
            try{
                string saves = SaveFolder.Find();
                if (saves == null) return null;
                WorldSession session = WorldSession.OpenLastOrCreate(saves, world.Settings.Seed, out bool created);
                // The marks were kept per seed before there were worlds, and there was only this one
                if (created && PlayerPrefs.HasKey(CommandMarks.KeyPrefix + session.Seed)) session.Marks = PlayerPrefs.GetString(CommandMarks.KeyPrefix + session.Seed);
                return session;
            }
            catch (Exception e){ // whatever it is: a visit that nothing remembers must not begin in silence
                Debug.LogException(e);
                Ask(WorldDescription.NotOpened(e.Message));
                return null;
            }
        }

        // Before the world's own Start, which takes the player's place as the one to load around
        private void Start(){
            if (_session == null || WorldFailure.Happened || !world.isActiveAndEnabled) return;
            try{
                TakeOver();
                _ready = true;
            }
            catch (Exception e){
                Debug.LogException(e);
                _broken = e.Message;
                return;
            }

            world.Ending += SaveBlocks;
            Remember();
            _session.SaveInBackground();
            _next = Time.unscaledTime + Interval;
        }

        private void TakeOver(){
            _session.Started(world.Description);
            if (_session.World.timeOfDay >= 0f) dayNight.TimeOfDay = _session.World.timeOfDay;
            if (_session.Player is{ } pose) player.Resume(pose);
            else{
                if (FindStart(out Vector3 feet, out float yaw) && !_session.World.HasSpawn) _session.SetSpawn(feet);
                if (_session.World.HasSpawn) player.StartAt(_session.World.SpawnFeet, yaw);
            }
        }

        /// <summary>A search that breaks costs the dry place, not the saving of the whole visit.</summary>
        private bool FindStart(out Vector3 feet, out float yaw){
            try{
                return world.TryFindStart(out feet, out yaw);
            }
            catch (Exception e){
                Debug.LogException(e);
                feet = default;
                yaw = 0f;
                return false;
            }
        }

        private void LateUpdate(){
            if (!_ready) return;
            _playerSeen |= player.PlayerEnabled;
            _played += Mathf.Min(Time.unscaledDeltaTime, LongestFrame);
            Remember();
            float now = Time.unscaledTime;
            if (_session.Poll() && _session.Problem != null) _next = Mathf.Min(_next, now + Retry);
            StepBlocks(now);
            if (_blocks || _session.Saving) return;
            if (_filesNext){
                _filesNext = false;
                _session.SaveInBackground();
            }
            else if (now >= _next){
                _next = now + Interval;
                _filesNext = true;
                _blocks = true;
                if (world) world.SaveEdits(true);
            }
            else if (world && world.EditsWait && now >= _notBefore){
                _blocks = true;
                world.SaveEdits(false);
            }
            else if (_session.WantsSave && _session.Problem == null) _session.SaveInBackground();
        }

        /// <summary>Carries a save of the blocks on, and takes its outcome.</summary>
        private void StepBlocks(float now){
            if (!_blocks) return;
            if (world) world.UpdateSaving();
            if (world && world.SavingEdits) return;
            _blocks = false;
            TakeBlocksProblem(now);
        }

        private void TakeBlocksProblem(float now){
            if (world) _blocksProblem = world.EditsProblem;
            if (_blocksProblem == null) return;
            _notBefore = now + Retry;
            _next = Mathf.Min(_next, now + Retry);
        }

        /// <summary>
        ///     Writes what was built and waits for it. Also when the world ends before this object does; it may count as gone for
        ///     Unity by then, but its chunks are there.
        /// </summary>
        private void SaveBlocks(){
            if (!_ready || _quitAnyway || ReferenceEquals(world, null)) return;
            world.SaveEditsNow();
            _blocksProblem = world.EditsProblem;
        }

        private bool SaveAll(){
            if (world){
                SaveBlocks();
                TakeBlocksProblem(Time.unscaledTime);
            }

            bool files = _session.Save();
            if (!files) _next = Mathf.Min(_next, Time.unscaledTime + Retry);
            return files && _blocksProblem == null;
        }

        private void OnApplicationFocus(bool has){
            if (!has) SwitchedAway();
        }

        private void OnApplicationPause(bool paused){
            if (paused) SwitchedAway();
        }

        /// <summary>
        ///     The player goes to another program, maybe for hours, and no frame runs until the game is in front again (DEC-1363). So
        ///     what was built is written here and now, with what a running save still has to do; the small files follow on their own
        ///     thread, which goes on without frames. Nothing when nothing has changed.
        /// </summary>
        private void SwitchedAway(){
            if (!_ready || _quitAnyway || Time.frameCount == _awayFrame) return; // the system tells it twice
            // In real time, as the other clock stands still while the game does
            if (Problem == null && Time.realtimeSinceStartup < _away + AwayPause) return;
            bool built = world && world.HasUnsavedEdits();
            if (!built && !_blocks && !_filesNext && !_session.WantsSave && Problem == null && Nullable.Equals(_awayPose, _session.Player)) return;
            _awayFrame = Time.frameCount;
            _awayPose = _session.Player;
            _next = Time.unscaledTime + Interval;
            if (built) SaveBlocks();
            _blocks = _filesNext = false;
            TakeBlocksProblem(Time.unscaledTime);
            _session.Finish(); // one that runs has the state of before
            _session.SaveInBackground();
            _away = Time.realtimeSinceStartup;
        }

        /// <summary>Keeps the state in the session every frame: when the scene ends, the player may be gone before this object.</summary>
        private void Remember(){
            if (_playerSeen && player) _session.Remember(player.Pose);
            _session.Remember(dayNight ? dayNight.TimeOfDay : _session.World.timeOfDay, _played);
            _played = 0;
        }

        /// <summary>
        ///     Saves before the game ends. False, and <see cref="QuitRefused" />, when that did not work and nobody has said
        ///     <see cref="QuitAnyway" />.
        /// </summary>
        public bool MayQuit() => MayGo(false);

        /// <summary>The same before the player goes to the main menu.</summary>
        public bool MayLeave() => MayGo(true);

        private bool MayGo(bool toMenu){
            ToMenu = toMenu;
            if (_quitAnyway || !_ready) return true;
            QuitRefused = !SaveAll();
            return !QuitRefused;
        }

        /// <summary>The player gives up what could not be saved.</summary>
        public void QuitAnyway(){
            _quitAnyway = true;
            QuitRefused = false;
        }

        /// <summary>The game goes on after <see cref="QuitRefused" />.</summary>
        public void KeepPlaying(){
            QuitRefused = false;
        }

        private void OnDestroy(){
            Application.wantsToQuit -= MayQuit;
            if (Instance == this) Instance = null;
            if (_asked) VoxelWorld.RequestedWorld = null;
            if (_session == null) return;
            // Also when Play mode ends or another scene loads, where nobody asked before
            if (!ReferenceEquals(world, null)) world.Ending -= SaveBlocks;
            if (_ready && !_quitAnyway) SaveAll();
            else _session.Finish();
            _session.Release();
            if (WorldSession.Current == _session) WorldSession.Current = null;
        }
    }
}
