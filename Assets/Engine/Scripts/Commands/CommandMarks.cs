using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     The named places of <c>mark</c>, per world seed: names are case-ignored, the place is the player's feet.
    ///     Kept in the console's <see cref="ICommandStorage" /> under <see cref="KeyPrefix" /> and the seed.
    /// </summary>
    public sealed class CommandMarks{
        /// <summary>The storage key of a seed's marks is this and the seed.</summary>
        public const string KeyPrefix = "console.marks.";

        private readonly SortedDictionary<string, (string name, Vector3 feet)> _marks = new(StringComparer.OrdinalIgnoreCase);
        private int? _loadedSeed;
        private ICommandStorage _storage;

        /// <summary>Where the marks are kept; may be null (then they last as long as the console).</summary>
        public ICommandStorage Storage{
            get => _storage;
            set{
                _storage = value;
                _loadedSeed = null;
            }
        }

        /// <summary>The mark names of the seed's world, sorted.</summary>
        public IReadOnlyList<string> Names(int seed){
            Load(seed);
            List<string> names = new(_marks.Count);
            foreach ((string name, Vector3 _) in _marks.Values) names.Add(name);
            return names;
        }

        public bool TryGet(int seed, string name, out Vector3 feet){
            Load(seed);
            bool found = _marks.TryGetValue(name ?? "", out (string, Vector3) mark);
            feet = mark.Item2;
            return found;
        }

        /// <summary>Adds the mark or moves it; true when it is new.</summary>
        public bool Set(int seed, string name, Vector3 feet){
            if (!IsValidName(name)) throw new ArgumentException($"'{name}' is not a valid mark name.", nameof(name));
            Load(seed);
            bool added = !_marks.ContainsKey(name);
            _marks[name] = (name, feet);
            Save(seed);
            return added;
        }

        public bool Remove(int seed, string name){
            Load(seed);
            if (name == null || !_marks.Remove(name)) return false;
            Save(seed);
            return true;
        }

        /// <summary>Letters, digits, "-" and "_".</summary>
        public static bool IsValidName(string name){
            if (string.IsNullOrEmpty(name)) return false;
            foreach (char c in name)
                if (!char.IsLetterOrDigit(c) && c is not ('-' or '_'))
                    return false;
            return true;
        }

        private void Load(int seed){
            if (_loadedSeed == seed) return;
            // marks of another seed stay in the storage; without one they are dropped with the world change
            _marks.Clear();
            _loadedSeed = seed;
            string saved = _storage?.Load(KeyPrefix + seed);
            if (saved == null) return;
            foreach (string line in saved.Split('\n')){
                string[] parts = line.Split(' ');
                if (parts.Length != 4 || !IsValidName(parts[0])) continue;
                if (TryFloat(parts[1], out float x) && TryFloat(parts[2], out float y) && TryFloat(parts[3], out float z))
                    _marks[parts[0]] = (parts[0], new Vector3(x, y, z));
            }
        }

        private void Save(int seed){
            if (_storage == null) return;
            StringBuilder text = new();
            foreach ((string name, Vector3 feet) in _marks.Values){
                if (text.Length > 0) text.Append('\n');
                text.Append(name).Append(' ').Append(Format(feet.x)).Append(' ').Append(Format(feet.y)).Append(' ')
                    .Append(Format(feet.z));
            }

            _storage.Save(KeyPrefix + seed, text.ToString());
        }

        private static string Format(float value){
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static bool TryFloat(string text, out float value){
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
