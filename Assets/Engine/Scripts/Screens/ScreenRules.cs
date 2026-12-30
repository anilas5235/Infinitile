using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Screens{
    /// <summary>Which monitor, which sizes and which window a choice means on the monitors that are there now.</summary>
    public static class ScreenRules{
        /// <summary>A window is never made smaller than this.</summary>
        public static readonly Vector2Int SmallestWindow = new(640, 360);

        private const int FewestLines = 720; // smaller pictures are not offered
        private const int FewestSizes = 3; // with fewer of the monitor's shape, the other shapes are offered too
        private const float SameShape = 0.02f;
        private const int Border = 16; // a maximised window lies this far over the edge at most
        private const int TitleBar = 64; // kept free over a window, so that it can be taken hold of; enough at 175 %

        /// <summary>The index of the saved monitor, or <paramref name="fallback" /> when it is gone or none is saved.</summary>
        public static int Find(IReadOnlyList<MonitorInfo> monitors, string key, int fallback){
            if (!string.IsNullOrEmpty(key))
                for (int i = 0; i < monitors.Count; i++)
                    if (monitors[i].Key == key) return i;
            return Mathf.Clamp(fallback, 0, Mathf.Max(monitors.Count - 1, 0));
        }

        /// <summary>
        ///     The sizes to offer, the largest first: the monitor's own and the smaller ones of its shape. When the monitor
        ///     has few of those, the other shapes as well. Only its own while <paramref name="supported" /> is empty.
        /// </summary>
        public static List<Vector2Int> Offered(IEnumerable<Vector2Int> supported, Vector2Int own){
            List<Vector2Int> all = new(){ own }, shaped = new(){ own };
            foreach (Vector2Int size in supported){
                if (size.y < FewestLines || size.x > own.x || size.y > own.y || all.Contains(size)) continue;
                all.Add(size);
                float shape = size.x / (float)size.y * own.y / own.x;
                if (Mathf.Abs(shape - 1f) <= SameShape) shaped.Add(size);
            }

            List<Vector2Int> offered = shaped.Count >= FewestSizes ? shaped : all;
            offered.Sort((a, b) => a.x != b.x ? b.x.CompareTo(a.x) : b.y.CompareTo(a.y));
            return offered;
        }

        /// <summary>The picture's size in full screen: the saved one when the monitor has it, else the monitor's own.</summary>
        public static Vector2Int FullSize(Vector2Int saved, IReadOnlyList<Vector2Int> offered, Vector2Int own){
            if (saved == Vector2Int.zero) return own;
            foreach (Vector2Int size in offered)
                if (size == saved) return saved;
            return own;
        }

        /// <summary>The window's size: the saved one, two thirds of the monitor without one, and never over the edges.</summary>
        public static Vector2Int WindowSize(Vector2Int saved, MonitorInfo monitor){
            if (saved == Vector2Int.zero) saved = new Vector2Int(monitor.Size.x * 2 / 3 / 2 * 2, monitor.Size.y * 2 / 3 / 2 * 2);
            Vector2Int most = Vector2Int.Max(monitor.WorkArea.size - new Vector2Int(0, TitleBar), SmallestWindow);
            return Vector2Int.Max(Vector2Int.Min(saved, most), SmallestWindow);
        }

        /// <summary>Where a window of this size lies in the middle of the free part of the monitor.</summary>
        public static Vector2Int Middle(Vector2Int size, MonitorInfo monitor){
            RectInt area = monitor.WorkArea;
            return new Vector2Int(area.x + Mathf.Max((area.width - size.x) / 2, 0), area.y + Mathf.Max((area.height - size.y) / 2, 0));
        }

        /// <summary>Whether enough of a window at this place is on the monitor to take hold of it.</summary>
        public static bool Reachable(Vector2Int position, Vector2Int size, MonitorInfo monitor){
            RectInt area = monitor.WorkArea;
            return position.y >= area.y - Border && position.y < area.yMax - TitleBar &&
                   position.x + size.x > area.x + TitleBar && position.x < area.xMax - TitleBar;
        }

        /// <summary>Whether anything of it is on the monitor; the system keeps a minimised window far away.</summary>
        public static bool Visible(Vector2Int position, Vector2Int size, MonitorInfo monitor){
            return new RectInt(Vector2Int.zero, monitor.Size).Overlaps(new RectInt(position, size));
        }

        /// <summary>
        ///     Whether a change can leave the player without a picture, so that it has to be confirmed: exclusive full
        ///     screen, a size that is not the monitor's own, or another monitor.
        /// </summary>
        public static bool Risky(ScreenChoice from, ScreenChoice to, bool otherMonitor){
            if (otherMonitor) return true;
            if (to.Windowed) return false;
            return to.Exclusive && (from.Windowed || !from.Exclusive || from.Size != to.Size) ||
                   to.Size != Vector2Int.zero && (from.Windowed || to.Size != from.Size);
        }
    }
}
