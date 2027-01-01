using System;
using System.Globalization;
using System.Text;
using Saves;

namespace UI{
    /// <summary>How the menu writes what it knows of a saved world.</summary>
    internal static class WorldTexts{
        /// <summary>A day near by has a name, any other its date. Both times are of the player's own clock.</summary>
        internal static string Played(DateTime played, DateTime now){
            string time = played.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (played.Date == now.Date) return $"Today, {time}";
            return played.Date == now.Date.AddDays(-1) ? $"Yesterday, {time}" : played.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        }

        internal static string Duration(double seconds){
            long minutes = (long)Math.Floor(Math.Max(seconds, 0d) / 60d), hours = minutes / 60;
            if (minutes == 0) return "Less than a minute";
            if (hours == 0) return $"{minutes} min";
            return minutes % 60 == 0 ? $"{hours} h" : $"{hours} h {minutes % 60} min";
        }

        /// <summary>The state in a word or two, for the row; null for a world that can be played.</summary>
        internal static string State(WorldEntry world){
            return world.State switch{
                WorldState.Ready => null,
                WorldState.InUse => "Already open",
                WorldState.Newer => world.NeedsVersion == null ? "Newer version" : $"Needs version {world.NeedsVersion}",
                WorldState.Damaged => "Damaged",
                WorldState.OtherGenerator => "Not supported",
                _ => "Cannot be read"
            };
        }

        /// <summary>A block's full name as words: "std:MarbleStairs" is "Marble stairs".</summary>
        internal static string Block(string fullName){
            string name = fullName[(fullName.LastIndexOf(':') + 1)..];
            StringBuilder words = new();
            for (int i = 0; i < name.Length; i++){
                bool starts = i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]);
                if (starts) words.Append(' ');
                words.Append(i > 0 ? char.ToLowerInvariant(name[i]) : name[i]);
            }

            return words.ToString();
        }
    }
}
