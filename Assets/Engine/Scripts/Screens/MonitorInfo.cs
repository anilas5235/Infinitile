using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Screens{
    /// <summary>A monitor of the PC.</summary>
    public readonly struct MonitorInfo{
        /// <summary>What it is saved under: its name, with a number when an earlier one has the same name.</summary>
        public readonly string Key;

        /// <summary>The name the player reads, "" when the system has none.</summary>
        public readonly string Name;

        /// <summary>Its own size in pixels.</summary>
        public readonly Vector2Int Size;

        /// <summary>The part without the task bar, from the monitor's top left corner.</summary>
        public readonly RectInt WorkArea;

        public MonitorInfo(string key, string name, Vector2Int size, RectInt workArea){
            Key = key;
            Name = name;
            Size = size;
            WorkArea = workArea.width > 0 && workArea.height > 0 ? workArea : new RectInt(Vector2Int.zero, size);
        }

        /// <summary>Adds a monitor to a list in the order of the system, with a key of its own.</summary>
        public static void Add(List<MonitorInfo> to, string name, Vector2Int size, RectInt workArea){
            // Windows puts the cable behind the name: "DELL U2723QE(DisplayPort)"
            name = (name ?? "").Trim();
            int same = 1;
            foreach (MonitorInfo monitor in to)
                if (monitor.Key == name || monitor.Key.StartsWith(name + " #", System.StringComparison.Ordinal)) same++;
            int cable = name.LastIndexOf('(');
            to.Add(new MonitorInfo(same > 1 ? $"{name} #{same}" : name, (cable > 0 ? name[..cable] : name).Trim(), size, workArea));
        }
    }
}
