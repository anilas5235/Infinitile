using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Screens{
    /// <summary>
    ///     A screen that only remembers what it is told. The Editor has no window of the game to switch, and tests must not
    ///     switch one; the menu works on this instead. Changes come after <see cref="Delay" /> looks at them, as real ones do.
    /// </summary>
    public sealed class PretendScreen : IGameScreen{
        public readonly List<MonitorInfo> Connected = new();
        public readonly List<Vector2Int> Supported = new();

        /// <summary>What was asked for, in order: "move 1 at 100,50", "Window 1280x720".</summary>
        public readonly List<string> Calls = new();

        /// <summary>The monitor the window is on.</summary>
        public int On;

        /// <summary>How many looks at the screen a change takes; below 0 it never comes.</summary>
        public int Delay;

        /// <summary>How many times it still answers exclusive full screen with borderless, as a system does without the focus.</summary>
        public int Refusals;

        private WindowMode _mode, _nextMode;
        private Vector2Int _size, _nextSize, _position, _nextPosition;
        private int _nextOn, _wait = -1;
        private bool _moves;

        public PretendScreen(params Vector2Int[] monitors){
            for (int i = 0; i < monitors.Length; i++)
                MonitorInfo.Add(Connected, $"Monitor {(char)('A' + i)}", monitors[i],
                    new RectInt(0, 0, monitors[i].x, monitors[i].y - 48));
            foreach (Vector2Int size in new Vector2Int[]{ new(1280, 720), new(1600, 900), new(1920, 1080), new(1920, 1200),
                         new(2560, 1440), new(3200, 1800), new(3840, 2160) }) Supported.Add(size);
            _size = monitors.Length > 0 ? monitors[0] : new Vector2Int(1920, 1080);
        }

        public bool HasExclusive{ get; set; } = true;
        public WindowMode Mode => _mode;
        public Vector2Int Size => _size;
        public Vector2Int Position => _position;
        public Vector2Int Desktop => Connected[On].Size;

        public bool Moving{
            get{
                Come();
                return _moves && _wait >= 0;
            }
        }

        public int Monitors(List<MonitorInfo> into){
            into.Clear();
            into.AddRange(Connected);
            return On;
        }

        public void Sizes(int monitor, bool current, List<Vector2Int> into){
            into.Clear();
            if (current) into.AddRange(Supported);
        }

        public void Move(int monitor, Vector2Int position){
            Calls.Add(_mode == WindowMode.Window ? $"move {monitor} at {position.x},{position.y}" : $"move {monitor}");
            _nextOn = monitor;
            _nextMode = _mode;
            _nextPosition = _mode == WindowMode.Window ? position : Vector2Int.zero;
            _nextSize = _mode == WindowMode.Window ? _size : Connected[monitor].Size;
            Later(true);
        }

        public void Set(WindowMode mode, Vector2Int size){
            Calls.Add($"{mode} {size.x}x{size.y}");
            _nextOn = On;
            _nextMode = mode;
            if (mode == WindowMode.Exclusive && Refusals > 0){
                Refusals--;
                _nextMode = WindowMode.Borderless;
            }

            _nextSize = size;
            _nextPosition = _position;
            Later(false);
        }

        /// <summary>What the player or the system does to the window without the game.</summary>
        public void Outside(WindowMode mode, Vector2Int size, int on){
            _mode = mode;
            _size = size;
            On = on;
        }

        /// <summary>Where the window lies, without a move of the game: dragged, minimised or left there by the last run.</summary>
        public void Put(Vector2Int position){
            _position = position;
        }

        private void Later(bool moves){
            _moves = moves;
            _wait = Delay < 0 ? int.MaxValue : Delay;
            if (_wait == 0) Come();
        }

        /// <summary>One look further; the change is there when it is due.</summary>
        public void Come(){
            if (_wait < 0 || _wait == int.MaxValue || _wait-- > 0) return;
            _mode = _nextMode;
            _size = _nextSize;
            _position = _nextPosition;
            if (_moves && _mode == WindowMode.Window && _size.x > Connected[_nextOn].Size.x) return; // most of it is still on the old monitor
            On = _nextOn;
        }
    }
}
