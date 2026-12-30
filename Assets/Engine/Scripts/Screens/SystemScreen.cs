using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Screens{
    /// <summary>The real window, over Unity's <see cref="Screen" />. For the built game only.</summary>
    public sealed class SystemScreen : IGameScreen{
        private readonly List<DisplayInfo> _displays = new();
        private AsyncOperation _move;
        private int _on;

        // Other systems fall back to borderless without saying so, and the menu would show the wrong mode
        public bool HasExclusive => Application.platform == RuntimePlatform.WindowsPlayer;

        public WindowMode Mode => Screen.fullScreenMode switch{
            FullScreenMode.ExclusiveFullScreen => HasExclusive ? WindowMode.Exclusive : WindowMode.Borderless,
            FullScreenMode.FullScreenWindow => WindowMode.Borderless,
            _ => WindowMode.Window
        };

        public Vector2Int Size => new(Screen.width, Screen.height);
        public Vector2Int Position => Screen.mainWindowPosition;

        public Vector2Int Desktop{
            get{
                Resolution now = Screen.currentResolution;
                return new Vector2Int(now.width, now.height);
            }
        }

        public bool Moving => _move is{ isDone: false };

        public int Monitors(List<MonitorInfo> into){
            into.Clear();
            Screen.GetDisplayLayout(_displays);
            foreach (DisplayInfo display in _displays)
                MonitorInfo.Add(into, display.name, new Vector2Int(display.width, display.height), display.workArea);
            if (into.Count > 0){
                int on = _displays.IndexOf(Screen.mainWindowDisplayInfo);
                if (on >= 0) _on = on; // while something changes the two may not fit together
                return Mathf.Min(_on, into.Count - 1);
            }

            // A system that names no monitors still has the one the game is on
            Resolution own = Screen.currentResolution;
            MonitorInfo.Add(into, "", new Vector2Int(own.width, own.height), default);
            return 0;
        }

        public void Sizes(int monitor, bool current, List<Vector2Int> into){
            into.Clear();
            if (!current) return; // Unity tells them for the window's monitor only
            foreach (Resolution size in Screen.resolutions) into.Add(new Vector2Int(size.width, size.height));
        }

        public void Move(int monitor, Vector2Int position){
            if (monitor >= _displays.Count) return;
            DisplayInfo display = _displays[monitor];
            _move = Screen.MoveMainWindowTo(in display, position);
        }

        public void Set(WindowMode mode, Vector2Int size){
            FullScreenMode full = mode switch{
                WindowMode.Exclusive => FullScreenMode.ExclusiveFullScreen,
                WindowMode.Borderless => FullScreenMode.FullScreenWindow,
                _ => FullScreenMode.Windowed
            };
            if (mode != WindowMode.Exclusive){
                Screen.SetResolution(size.x, size.y, full);
                return;
            }

            // Only here the refresh rate counts: the highest the monitor has for this size
            RefreshRate rate = default;
            foreach (Resolution known in Screen.resolutions)
                if (known.width == size.x && known.height == size.y && known.refreshRateRatio.value > rate.value) rate = known.refreshRateRatio;
            if (rate.value > 0d) Screen.SetResolution(size.x, size.y, full, rate);
            else Screen.SetResolution(size.x, size.y, full);
        }
    }
}
