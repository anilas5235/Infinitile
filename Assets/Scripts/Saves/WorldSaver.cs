using System;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.World;
using Player;
using UnityEngine;

namespace Saves{
    /// <summary>
    ///     Opens the saved world before the engine builds it, puts the player and the time of day back, and saves both: every
    ///     few minutes on another thread, and when the game or the scene ends. A new world gets its dry start place first. Does
    ///     nothing without a <see cref="WorldSession" />. It wakes before everything else in the scene, as the world is built in
    ///     the first Awake calls.
    /// </summary>
    [DefaultExecutionOrder(-1001)]
    public sealed class WorldSaver : MonoBehaviour{
        /// <summary>Seconds between two saves while playing, and after one that failed.</summary>
        internal const float Interval = 300f, Retry = 60f;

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

        /// <summary>The one of the running scene; null without a scene.</summary>
        public static WorldSaver Instance{ get; private set; }

        /// <summary>Why the last save did not work; null when it did or nothing is saved.</summary>
        public string Problem => _ready ? _session.Problem : _broken;

        /// <summary>The game was to end, but the world could not be saved: somebody has to say what now.</summary>
        public bool QuitRefused{ get; private set; }

        private void Awake(){
            Instance = this;
            WorldSession.Current ??= OpenDefault();
            _session = WorldSession.Current;
            if (_session != null && !_session.Hold()){
                Ask(WorldDescription.NotOpened(WorldSession.InUse(_session.Name)));
                WorldSession.Current = _session = null;
            }

            if (_session != null) Ask(_session.Describe());
            Application.wantsToQuit += MayQuit;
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
            if (_session.Poll() && _session.Problem != null) _next = Mathf.Min(_next, Time.unscaledTime + Retry);
            bool due = Time.unscaledTime >= _next || (_session.WantsSave && _session.Problem == null);
            if (!due || _session.Saving) return;
            _next = Time.unscaledTime + Interval;
            _session.SaveInBackground();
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
        public bool MayQuit(){
            if (_quitAnyway || !_ready) return true;
            bool saved = _session.Save();
            if (!saved) _next = Mathf.Min(_next, Time.unscaledTime + Retry);
            QuitRefused = !saved && !WorldFailure.Happened; // without a world the HUD has only its page, and nobody could answer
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
            if (_ready && !_quitAnyway) _session.Save();
            else _session.Finish();
            _session.Release();
            if (WorldSession.Current == _session) WorldSession.Current = null;
        }
    }
}
