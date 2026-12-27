using System;
using System.IO;
using System.Linq;
using Engine.Scripts.Diagnostics;
using UnityEngine;

namespace Engine.Editor.Performance{
    // The field names are the names in the JSON file.
    [Serializable]
    public struct PerfChunk{
        public int x, z;
    }

    [Serializable]
    public struct PerfCount{
        public string name;
        public long count;
    }

    /// <summary>The chunks the suite took for one row, and what they hold.</summary>
    [Serializable]
    public sealed class PerfSample{
        public string row;
        public PerfChunk[] chunks;

        /// <summary>The <see cref="PerfFacts" /> of all chunks together.</summary>
        public PerfCount[] content;

        /// <summary>The chunks come from a pinned list; false when the suite searched them.</summary>
        public bool pinned;

        /// <summary>What a pinned list's chunks no longer hold; empty for chunks the sampler found.</summary>
        public string[] lost;

        /// <summary>The place the finder gave, or the ground in the middle of the first chunk.</summary>
        public Vector3Int place;

        /// <summary>The player's eye at the row's place, and the flight over a biome (<see cref="PerfPlaces" />); only for a row the player can see.</summary>
        public Vector3 eye;

        public PerfTourFlight flight;
        public bool underground, visible;

        public long Count(string fact) => content.FirstOrDefault(c => c.name == fact).count;
    }

    /// <summary>
    ///     The chunks of a suite run as a file. Two versions of the generator are only comparable on the same chunks, so a run can
    ///     take those of an earlier one (<see cref="PinnedPath" />); the player's tour visits the same places.
    /// </summary>
    [Serializable]
    public sealed class PerfSampleFile{
        /// <summary>The list a timing run writes, with its rows only, and the list it takes its chunks from when it is there.</summary>
        public const string WrittenPath = Folder + "samples.json", PinnedPath = Folder + "pinned.json";

        /// <summary>The list of the test that finds every row's chunks without timing them.</summary>
        public const string FoundPath = Folder + "found.json";

        /// <summary>Not in Temp: Unity empties that when it starts and when it closes.</summary>
        private const string Folder = "Logs/perf-suite/";

        public uint seed = PerfWorld.Seed;

        /// <summary>The names of all rows of the suite: a list with fewer samples is not of a whole run.</summary>
        public string[] all = Array.Empty<string>();

        public PerfSample[] samples = Array.Empty<PerfSample>();

        public PerfSample Of(string row) => samples.FirstOrDefault(s => s.row == row);

        /// <summary>Puts <paramref name="sample" /> in, in place of an older one of its row.</summary>
        public void Set(PerfSample sample){
            samples = samples.Where(s => s.row != sample.row).Append(sample).ToArray();
        }

        public static PerfSampleFile Parse(string json){
            PerfSampleFile file = JsonUtility.FromJson<PerfSampleFile>(json);
            if (file?.samples == null || file.samples.Any(s => string.IsNullOrEmpty(s.row) || s.chunks == null || s.chunks.Length == 0)) throw new FormatException("not a sample list");
            if (file.seed != PerfWorld.Seed) throw new FormatException($"the sample list is for seed {file.seed}, the suite runs on {PerfWorld.Seed}");
            return file;
        }

        /// <summary>The list at <paramref name="path" />, null when there is none.</summary>
        public static PerfSampleFile Read(string path) => File.Exists(path) ? Parse(File.ReadAllText(path)) : null;

        public string ToJson() => JsonUtility.ToJson(this, true);

        public void Write(string path){
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, ToJson());
        }
    }
}
