using System;
using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Screens{
    /// <summary>
    ///     Brings the window to what the player chose, in the steps the system needs: leave exclusive full screen, move to
    ///     the monitor, set mode and size, put a window in its place. A change that can leave the player without a picture
    ///     has to be confirmed with <see cref="Keep" /> in time, else it goes back by itself. What the player does to the
    ///     window by hand (its size, another monitor, the system's own full screen) becomes the choice.
    ///     Call <see cref="Tick" /> every frame.
    /// </summary>
    public sealed class ScreenSwitcher{
        /// <summary>Seconds the player has to confirm a change.</summary>
        public const float TimeToKeep = 15f;

        private const double StepLimit = 3d; // a system that never answers does not stop the game
        private const double SizeLimit = 1d; // a window may come out smaller than asked for
        private const double LookEvery = 0.5d;

        private enum Step{
            None,
            Leaving,
            Moving,
            Setting,
            Placing
        }

        private readonly IGameScreen _screen;
        private readonly Action<ScreenChoice> _save;
        private readonly List<MonitorInfo> _monitors = new();
        private readonly List<Vector2Int> _supported = new();
        private readonly Dictionary<string, Vector2Int> _ownSizes = new();

        private Step _step;
        private double _now, _stepStart, _nextLook, _deadline;
        private int _target;
        private bool _placeWindow, _ask;
        private ScreenChoice _before;
        private Vector2Int _wantedSize, _seenSize;
        private (Vector2Int Position, Vector2Int Desktop) _seen;
        private string _placeMonitor;
        private Vector2Int _place;

        /// <param name="screen">The window to work on.</param>
        /// <param name="save">Keeps a choice for the next start; null to keep nothing.</param>
        public ScreenSwitcher(IGameScreen screen, Action<ScreenChoice> save){
            _screen = screen;
            _save = save;
            Look();
            Choice = new ScreenChoice{ Mode = screen.Mode };
            Rest();
        }

        /// <summary>What the menu shows may have changed: the choice, the monitors, or that something is asked.</summary>
        public event Action Changed;

        /// <summary>The window changed and is at rest again; the system may have let go of the mouse.</summary>
        public event Action Settled;

        /// <summary>What is on the screen now, or is on its way to it.</summary>
        public ScreenChoice Choice{ get; private set; }

        public IReadOnlyList<MonitorInfo> Monitors => _monitors;

        /// <summary>The index of the monitor the window is on.</summary>
        public int Current{ get; private set; }

        public bool HasExclusive => _screen.HasExclusive;

        /// <summary>A change is on its way.</summary>
        public bool Busy => _step != Step.None;

        /// <summary>
        ///     The menu shows the monitors, so they are read again and again. Else only when the window changed: asking the
        ///     system for them takes longer than the rest.
        /// </summary>
        public bool Shown{ get; set; }

        /// <summary>The change waits for <see cref="Keep" />.</summary>
        public bool Asking{ get; private set; }

        /// <summary>Whole seconds until the change goes back.</summary>
        public int SecondsLeft => Asking ? Mathf.Max((int)Math.Ceiling(_deadline - _now), 0) : 0;

        /// <summary>The sizes to offer for a monitor in full screen, the largest first.</summary>
        public List<Vector2Int> Sizes(int monitor){
            _screen.Sizes(monitor, monitor == Current, _supported);
            return ScreenRules.Offered(_supported, _monitors[monitor].Size);
        }

        /// <summary>The index of the monitor a choice means now.</summary>
        public int MonitorOf(ScreenChoice choice) => ScreenRules.Find(_monitors, choice.Monitor, Current);

        // ── Changes ──────────────────────────────────────────────────────────

        /// <summary>The saved choice when the game starts. It was confirmed when it was saved.</summary>
        public void Start(ScreenChoice saved, double now){
            _now = now;
            if (!HasExclusive) saved.Exclusive = false;
            Look();
            if (saved.OwnSize != Vector2Int.zero && _screen.Mode == WindowMode.Exclusive && _monitors[Current].Key == saved.Monitor){
                _ownSizes[saved.Monitor] = saved.OwnSize;
                Look();
            }

            Begin(saved);
        }

        /// <summary>The player's choice from the menu.</summary>
        public void Apply(ScreenChoice choice, double now){
            if (Busy || Asking || choice.Equals(Choice)) return;
            _now = now;
            _before = Choice;
            _before.Monitor = _monitors[Current].Key;
            _before.WindowSize = Choice.Windowed ? _screen.Size : Choice.WindowSize;
            RememberPlace();
            _ask = ScreenRules.Risky(Choice, choice, MonitorOf(choice) != Current);
            Begin(choice);
            if (!_ask) Save();
        }

        /// <summary>From full screen into the window and back, as F11 does.</summary>
        public void Toggle(double now){
            if (Busy || Asking) return;
            _now = now;
            Look();
            RememberPlace();
            ScreenChoice choice = Choice;
            if (choice.Windowed) choice = Watched(choice);
            choice.Windowed = !choice.Windowed;
            Begin(choice);
            Save();
        }

        /// <summary>The player sees the new picture: it stays.</summary>
        public void Keep(){
            if (!Asking) return;
            Asking = false;
            Save();
            Changed?.Invoke();
        }

        /// <summary>Back to what was there before the change that waits.</summary>
        public void GoBack(){
            if (!Asking) return;
            Asking = false;
            Begin(_before);
        }

        /// <summary>The game ends: a window resized or moved a moment ago is still noted.</summary>
        public void Close(){
            if (Busy || Asking || _screen.Mode != Choice.Mode) return;
            Look();
            ScreenChoice choice = Choice.Windowed ? Watched(Choice) : OnMonitor(Choice);
            if (choice.Equals(Choice)) return;
            Choice = choice;
            Save();
        }

        /// <summary>Goes on with a change, counts down, and looks what happened to the window from outside.</summary>
        public void Tick(double now){
            _now = now;
            if (Busy){
                if (StepOver()) Next();
                return;
            }

            if (Asking && now >= _deadline){
                GoBack();
                return;
            }

            if (now < _nextLook) return;
            _nextLook = now + LookEvery;
            LookFromOutside();
        }

        // ── The steps ────────────────────────────────────────────────────────

        private void Begin(ScreenChoice choice){
            Choice = choice;
            _target = MonitorOf(choice);
            _placeWindow = choice.Windowed && (_target != Current || _screen.Mode != WindowMode.Window);
            if (_target != Current && _screen.Mode == WindowMode.Exclusive){
                // Taking exclusive full screen along to another monitor would switch that one to the old size
                Take(Step.Leaving);
                SetScreen(WindowMode.Borderless, _monitors[Current].Size);
            }
            else MoveOrSet();

            Changed?.Invoke();
        }

        private void MoveOrSet(){
            if (_target == Current){
                SetGoal();
                return;
            }

            Take(Step.Moving);
            _screen.Move(_target, _monitors[_target].WorkArea.position);
        }

        private void SetGoal(){
            MonitorInfo monitor = _monitors[_target];
            Vector2Int size = Choice.Windowed
                ? ScreenRules.WindowSize(Choice.WindowSize, monitor)
                : ScreenRules.FullSize(Choice.Size, Sizes(_target), monitor.Size);
            Take(Step.Setting);
            if (_screen.Mode == Choice.Mode && _screen.Size == size) Next(); // nothing to do: no flicker at the start
            else SetScreen(Choice.Mode, size);
        }

        private void SetScreen(WindowMode mode, Vector2Int size){
            _wantedSize = size;
            _screen.Set(mode, size);
        }

        private void Take(Step step){
            _step = step;
            _stepStart = _now;
        }

        private bool StepOver(){
            double time = _now - _stepStart;
            if (time >= StepLimit) return true;
            if (_screen.Moving) return false;
            switch (_step){
                case Step.Moving:
                    Look();
                    return Current == _target;
                case Step.Placing: return true;
                default:
                    WindowMode mode = _step == Step.Leaving ? WindowMode.Borderless : Choice.Mode;
                    return _screen.Mode == mode && (_screen.Size == _wantedSize || time >= SizeLimit);
            }
        }

        private void Next(){
            switch (_step){
                case Step.Leaving:
                    Look();
                    MoveOrSet();
                    return;
                case Step.Moving:
                    Look();
                    _target = Current; // a system that does not move windows leaves it where it is
                    SetGoal();
                    return;
                case Step.Setting when _placeWindow && _screen.Mode == WindowMode.Window:
                    MonitorInfo monitor = _monitors[_target];
                    Vector2Int size = _screen.Size;
                    Vector2Int place = _placeMonitor == monitor.Key && ScreenRules.Reachable(_place, size, monitor)
                        ? _place
                        : ScreenRules.Middle(size, monitor);
                    Take(Step.Placing);
                    _screen.Move(_target, place);
                    return;
            }

            _step = Step.None;
            Look();
            Rest();
            _nextLook = _now + LookEvery;
            if (_ask){
                _ask = false;
                Asking = true;
                _deadline = _now + TimeToKeep;
            }

            Settled?.Invoke();
            Changed?.Invoke();
        }

        // ── What is there ────────────────────────────────────────────────────

        /// <summary>
        ///     Reads the monitors. In exclusive full screen the system reports the size a monitor was switched to, so the
        ///     size seen before counts for it.
        /// </summary>
        private void Look(){
            Current = _screen.Monitors(_monitors);
            bool switched = _screen.Mode == WindowMode.Exclusive;
            for (int i = 0; i < _monitors.Count; i++){
                MonitorInfo monitor = _monitors[i];
                if (!switched || i != Current) _ownSizes[monitor.Key] = monitor.Size;
                else if (_ownSizes.TryGetValue(monitor.Key, out Vector2Int own) && own != monitor.Size)
                    _monitors[i] = new MonitorInfo(monitor.Key, monitor.Name, own, new RectInt(Vector2Int.zero, own));
            }
        }

        private void RememberPlace(){
            if (_screen.Mode != WindowMode.Window) return;
            _place = _screen.Position;
            _placeMonitor = _monitors[Current].Key;
        }

        /// <summary>The choice with the window's size and monitor of now. A saved monitor that is gone stays saved.</summary>
        private ScreenChoice Watched(ScreenChoice choice){
            choice.WindowSize = Vector2Int.Max(_screen.Size, ScreenRules.SmallestWindow);
            return OnMonitor(choice);
        }

        private ScreenChoice OnMonitor(ScreenChoice choice){
            bool there = _monitors.Exists(monitor => monitor.Key == choice.Monitor);
            if (there) choice.Monitor = _monitors[Current].Key;
            return choice;
        }

        /// <summary>The window as it is now is known; what differs from it later came from outside.</summary>
        private void Rest(){
            _seenSize = _screen.Size;
            _seen = (_screen.Position, _screen.Desktop);
        }

        private void LookFromOutside(){
            (Vector2Int, Vector2Int) seen = (_screen.Position, _screen.Desktop);
            if (!Shown && seen == _seen && _screen.Mode == Choice.Mode && _screen.Size == _seenSize &&
                (!Choice.Windowed || Choice.WindowSize == Vector2Int.Max(_seenSize, ScreenRules.SmallestWindow))) return;
            _seen = seen;
            int count = _monitors.Count;
            string on = _monitors[Current].Key;
            Look();
            bool moved = _monitors[Current].Key != on;
            WindowMode mode = _screen.Mode;
            Vector2Int size = _screen.Size;
            ScreenChoice choice = Choice;
            if (mode != choice.Mode){
                choice.Mode = mode;
                choice = OnMonitor(choice);
                Settled?.Invoke();
            }
            else if (mode == WindowMode.Window){
                // While it is being dragged the size changes from look to look
                if (size == _seenSize) choice = Watched(choice);
            }
            else if (moved && !Asking){
                Begin(OnMonitor(choice)); // the picture has to fit the other monitor
                Save();
                return;
            }

            _seenSize = size;
            bool other = !choice.Equals(Choice);
            Choice = choice;
            if (other && !Asking) Save();
            if (other || moved || count != _monitors.Count) Changed?.Invoke();
        }

        private void Save(){
            ScreenChoice choice = Choice;
            choice.OwnSize = Vector2Int.zero;
            if (choice.Mode == WindowMode.Exclusive){
                if (string.IsNullOrEmpty(choice.Monitor)) choice.Monitor = _monitors[Current].Key;
                if (_ownSizes.TryGetValue(choice.Monitor, out Vector2Int own)) choice.OwnSize = own;
            }

            _save?.Invoke(choice);
        }
    }
}
