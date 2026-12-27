using System;
using System.Collections.Generic;
using System.Text;

namespace Engine.Scripts.Controls{
    /// <summary>
    ///     An action of the player with its keys: a first key and, where the action has room for one, a second key. Keys
    ///     are control paths ("&lt;Keyboard&gt;/w"); "" is no key. Changed only through its <see cref="KeyTable" />.
    /// </summary>
    public sealed class KeyRow{
        internal readonly string[] Defaults, Keys;

        internal KeyRow(string id, string[] defaults){
            Id = id;
            Defaults = defaults;
            Keys = (string[])defaults.Clone();
        }

        /// <summary>The action's name in the input actions ("Player/Sprint"), under which its keys are saved.</summary>
        public string Id{ get; }

        /// <summary>How many keys the action can have.</summary>
        public int Slots => Keys.Length;

        /// <summary>The key in a slot, "" for none.</summary>
        public string this[int slot] => Keys[slot];

        /// <summary>The player changed the action's keys.</summary>
        public bool Changed{
            get{
                for (int i = 0; i < Keys.Length; i++)
                    if (Keys[i] != Defaults[i]) return true;
                return false;
            }
        }

        public bool HasKey => Array.Exists(Keys, key => key.Length > 0);
    }

    /// <summary>
    ///     Which key does what, and the player's changes to it. A key belongs to one action only: an action that gets a
    ///     key of another one hands over the key it had there (the two swap). The changes are saved as text by the names
    ///     of the actions, so actions that were renamed, removed or added since then do no harm.
    /// </summary>
    public sealed class KeyTable{
        private const char Is = '=', And = '|', Next = '\n';

        private readonly List<KeyRow> _rows = new();

        public IReadOnlyList<KeyRow> Rows => _rows;

        /// <summary>The player changed any key.</summary>
        public bool Changed => _rows.Exists(row => row.Changed);

        /// <summary>Adds an action with its shipped keys, one per slot ("" for an empty slot).</summary>
        public KeyRow Add(string id, params string[] defaults){
            KeyRow row = new(id, defaults);
            _rows.Add(row);
            return row;
        }

        /// <summary>The action of a name; null when there is none.</summary>
        public KeyRow Find(string id){
            return _rows.Find(row => row.Id == id);
        }

        /// <summary>The action a key belongs to; null when the key is free.</summary>
        public KeyRow OwnerOf(string key){
            return key.Length == 0 ? null : _rows.Find(row => Array.IndexOf(row.Keys, key) >= 0);
        }

        /// <summary>
        ///     Gives <paramref name="row" /> a key. When another action has it, that one gets the key that was in the slot;
        ///     when the slot was empty it only loses the key. An action left without any key gets its shipped one back as
        ///     soon as that is free. When the key is in the action's own other slot, the two
        ///     slots swap.
        /// </summary>
        /// <returns>The other action whose keys changed, or null.</returns>
        public KeyRow Assign(KeyRow row, int slot, string key){
            string old = row.Keys[slot];
            if (key.Length == 0 || key == old) return null;
            KeyRow other = OwnerOf(key);
            if (other == row && old.Length == 0) return null;
            if (other != null) other.Keys[Array.IndexOf(other.Keys, key)] = old;
            row.Keys[slot] = key;
            _rows.ForEach(Settle);
            return other == row ? null : other;
        }

        /// <summary>Gives <paramref name="row" /> its shipped keys back; an action that has one of them gets a key for it.</summary>
        public void Reset(KeyRow row){
            Queue<string> given = new();
            foreach (string key in row.Keys)
                if (key.Length > 0 && Array.IndexOf(row.Defaults, key) < 0) given.Enqueue(key);

            foreach (string key in row.Defaults){
                KeyRow other = OwnerOf(key);
                if (other == null || other == row) continue;
                other.Keys[Array.IndexOf(other.Keys, key)] = given.Count > 0 ? given.Dequeue() : "";
            }

            row.Defaults.CopyTo(row.Keys, 0);
            _rows.ForEach(Settle);
        }

        /// <summary>Gives every action its shipped keys back.</summary>
        public void ResetAll(){
            foreach (KeyRow row in _rows) row.Defaults.CopyTo(row.Keys, 0);
        }

        /// <summary>
        ///     Closes the gap when an action lost its first key and still has the second. An action without any key gets a
        ///     shipped one back when it is free.
        /// </summary>
        private void Settle(KeyRow row){
            if (!row.HasKey){
                string free = Array.Find(row.Defaults, key => key.Length > 0 && OwnerOf(key) == null);
                if (free != null) row.Keys[0] = free;
            }
            else if (row.Keys[0].Length == 0){
                int second = Array.FindIndex(row.Keys, key => key.Length > 0);
                row.Keys[0] = row.Keys[second];
                row.Keys[second] = "";
            }
        }

        /// <summary>The changed actions as text, "" when nothing is changed.</summary>
        public string Save(){
            StringBuilder text = new();
            foreach (KeyRow row in _rows){
                if (!row.Changed) continue;
                if (text.Length > 0) text.Append(Next);
                text.Append(row.Id).Append(Is).Append(string.Join(And, row.Keys));
            }

            return text.ToString();
        }

        /// <summary>
        ///     Takes the changes of <see cref="Save" /> over the shipped keys. Lines of unknown actions and keys that are not
        ///     <paramref name="valid" /> are left out. When a saved key is by now the shipped key of an action the player did
        ///     not change, the player's choice counts and that action gets a key the other one gave up.
        /// </summary>
        public void Load(string text, Predicate<string> valid){
            ResetAll();
            HashSet<KeyRow> saved = new();
            HashSet<string> taken = new();
            foreach (string line in (text ?? "").Split(Next)){
                int split = line.IndexOf(Is);
                KeyRow row = split < 0 ? null : Find(line[..split]);
                if (row == null || !saved.Add(row)) continue;
                string[] keys = line[(split + 1)..].Split(And);
                for (int i = 0; i < row.Slots; i++){
                    string key = i < keys.Length ? keys[i] : "";
                    row.Keys[i] = key.Length > 0 && valid(key) && taken.Add(key) ? key : "";
                }
            }

            foreach (KeyRow row in _rows){
                if (saved.Contains(row)) continue;
                for (int i = 0; i < row.Slots; i++){
                    if (!taken.Contains(row.Keys[i])) continue;
                    string key = row.Keys[i];
                    row.Keys[i] = "";
                    KeyRow owner = OwnerOf(key);
                    row.Keys[i] = Array.Find(owner.Defaults, given => given.Length > 0 && OwnerOf(given) == null) ?? "";
                }
            }

            _rows.ForEach(Settle);
        }
    }

    /// <summary>A button the player either holds (sprint while it is down) or presses to switch on and off.</summary>
    public static class HoldOrSwitch{
        /// <summary>Whether the button's effect is on after it went down or up.</summary>
        /// <param name="on">Whether it was on before.</param>
        /// <param name="pressed">The button went down (true) or up (false).</param>
        /// <param name="switches">The player's choice: a press switches the effect; else it is on while the button is held.</param>
        public static bool After(bool on, bool pressed, bool switches){
            if (!switches) return pressed;
            return pressed ? !on : on;
        }
    }
}
