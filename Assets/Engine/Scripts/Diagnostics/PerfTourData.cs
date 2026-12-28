using System;
using UnityEngine;

namespace Engine.Scripts.Diagnostics{
    // The field names are the names in the JSON files.

    /// <summary>A flight of the tour: from a column in a direction (yaw 0 to +z, 90 to +x), and the share of its way over its biome; 0: no flight.</summary>
    [Serializable]
    public struct PerfTourFlight{
        public float x, y, z, yaw, share;
    }

    /// <summary>One place of the chunk list of a suite run, as far as the player needs it.</summary>
    [Serializable]
    internal sealed class PerfTourPlace{
        public string row;
        public Vector3 eye;
        public bool visible;
        public PerfTourFlight flight;
    }

    /// <summary>The chunk list of a suite run (its <c>samples.json</c>), read as the places of the tour.</summary>
    [Serializable]
    internal sealed class PerfTourList{
        public int seed;
        public PerfTourPlace[] samples = Array.Empty<PerfTourPlace>();

        /// <summary>The places that can be seen; throws when the text is no such list or an eye is missing.</summary>
        internal static PerfTourList Parse(string json){
            PerfTourList list = JsonUtility.FromJson<PerfTourList>(json);
            if (list?.samples == null || list.samples.Length == 0) throw new FormatException("not a chunk list of the suite");
            list.samples = Array.FindAll(list.samples, s => s.visible);
            foreach (PerfTourPlace place in list.samples)
                if (string.IsNullOrEmpty(place.row) || place.eye.y <= 0f) throw new FormatException($"the list gives no eye for '{place.row}': it is older than the tour");
                else if (place.flight.share > 0f && place.flight.y <= 0f) throw new FormatException($"the list gives no height for the flight of '{place.row}'");
            return list;
        }
    }

    /// <summary>What the frames of one part of a stop took: a turn, a look from above or a flight.</summary>
    [Serializable]
    internal sealed class PerfTourPart{
        public string kind;
        public int frames;
        public float p50, p95, p99, max;

        /// <summary>Frames over 8.33 and over 16.67 ms, frames in which the main-thread budget stopped a stage, garbage collections, and frames without the window focus.</summary>
        public int over_goal, over_stutter, cut, gc, unfocused;

        /// <summary>A turn: the direction with the slowest frames, and their mean.</summary>
        public float worst_yaw, worst_ms;

        /// <summary>
        ///     A flight: the smallest share of the world within <see cref="GoalRunRig.NearRadius" /> chunks of the player that was
        ///     built, and the mean over the whole view. Frames get faster when the world falls behind, so p95 means little without it.
        /// </summary>
        public float near_low, window_avg;
    }

    /// <summary>Everything measured at one place.</summary>
    [Serializable]
    internal sealed class PerfTourStop{
        public string row;
        public string problem = "";

        /// <summary>Seconds from the jump until the world round the place was built, its slowest frame, and the frames cut meanwhile.</summary>
        public float load_seconds, load_max;

        public int load_cut;

        /// <summary>Pages of the interval store in use, points on the GPU over all layers, and its render buffers.</summary>
        public int store_pages, buffers;

        public long points;
        public float flight_share;
        public PerfTourPart[] parts = Array.Empty<PerfTourPart>();
        public string shot = "";
    }

    /// <summary>The result file of a tour, <c>tour.json</c>.</summary>
    [Serializable]
    internal sealed class PerfTourResult{
        public string date, build, window, problem = "";
        public int draw, workers, seed;

        /// <summary>The game left out the partitions its view cannot come to (AD-402).</summary>
        public bool cull_unreachable;

        /// <summary>Errors, exceptions and asserts the game logged, from its start on.</summary>
        public int errors;

        public string first_error = "";
        public bool finished;

        /// <summary>The parts were cut short to try the tour: its numbers do not count.</summary>
        public bool shortened;

        public PerfTourStop[] stops = Array.Empty<PerfTourStop>();
    }
}
