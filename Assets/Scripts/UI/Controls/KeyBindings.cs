using System;
using System.Collections.Generic;
using System.Text;
using Engine.Scripts.Controls;
using Engine.Scripts.Diagnostics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace UI{
    /// <summary>What an action of the player is about; the Controls page has a section and the overview a colour for each.</summary>
    public enum KeyGroup{
        Move,
        Blocks,
        Hotbar,
        Windows,
        Debug,
        More
    }

    /// <summary>One action on the Controls page.</summary>
    public sealed class KeyEntry{
        internal int Order;
        internal InputAction Action;
        internal int[] Bindings;

        /// <summary>The action's keys.</summary>
        public KeyRow Row{ get; internal set; }

        public string Label{ get; internal set; }
        public KeyGroup Group{ get; internal set; }

        /// <summary>The gamepad's button for it, "" without one.</summary>
        public string Pad{ get; internal set; }
    }

    /// <summary>
    ///     The keys of the game's input actions (maps Player and Hud of InputSystem_Actions) and the player's changes to
    ///     them, kept in PlayerPrefs. The list of actions comes from the asset: a new action with a keyboard binding is on
    ///     the Controls page without any code, named after itself; <see cref="Known" /> gives it a better name and place.
    ///     The changes are binding overrides, so whoever reads an action needs not know about them. A measurement run or a
    ///     test (<see cref="AutomatedRun" />) plays with the shipped keys and saves nothing.
    /// </summary>
    public static class KeyBindings{
        private static string _savedKey = "settings.keys";
        private const string KeyboardMouse = "Keyboard&Mouse", GamepadGroup = "Gamepad";

        /// <summary>The order, names and groups of the actions the game has.</summary>
        private static readonly (string Id, KeyGroup Group, string Label)[] Known ={
            ("Player/Move/up", KeyGroup.Move, "Forward"),
            ("Player/Move/left", KeyGroup.Move, "Left"),
            ("Player/Move/down", KeyGroup.Move, "Back"),
            ("Player/Move/right", KeyGroup.Move, "Right"),
            (JumpId, KeyGroup.Move, "Jump, fly up"),
            ("Player/Crouch", KeyGroup.Move, "Sneak, fly down"),
            ("Player/Sprint", KeyGroup.Move, "Sprint"),
            ("Player/CycleMode", KeyGroup.Move, "Move mode"),
            ("Player/Attack", KeyGroup.Blocks, "Break"),
            ("Player/PlaceVoxel", KeyGroup.Blocks, "Place"),
            ("Player/SelectVoxel", KeyGroup.Blocks, "Pick block"),
            (SlotId + "1", KeyGroup.Hotbar, "Slot 1"),
            (SlotId + "2", KeyGroup.Hotbar, "Slot 2"),
            (SlotId + "3", KeyGroup.Hotbar, "Slot 3"),
            (SlotId + "4", KeyGroup.Hotbar, "Slot 4"),
            (SlotId + "5", KeyGroup.Hotbar, "Slot 5"),
            (SlotId + "6", KeyGroup.Hotbar, "Slot 6"),
            (SlotId + "7", KeyGroup.Hotbar, "Slot 7"),
            (SlotId + "8", KeyGroup.Hotbar, "Slot 8"),
            (SlotId + "9", KeyGroup.Hotbar, "Slot 9"),
            ("Hud/Inventory", KeyGroup.Windows, "Inventory"),
            ("Hud/Console", KeyGroup.Windows, "Console"),
            ("Hud/TogglePanels", KeyGroup.Debug, "Debug panels")
        };

        private const string JumpId = "Player/Jump", DoubleJumpId = "Player/DoubleJump", ConfirmId = "Hud/Confirm",
            SlotId = "Hud/HotbarSlot/";

        private static readonly List<KeyEntry> EntryList = new();
        private static KeyTable _table;

        /// <summary>The actions in the order of the page.</summary>
        public static IReadOnlyList<KeyEntry> Entries{
            get{
                Ensure();
                return EntryList;
            }
        }

        /// <summary>Which key does what.</summary>
        public static KeyTable Table{
            get{
                Ensure();
                return _table;
            }
        }

        /// <summary>The jump action; pressing its key twice starts flying.</summary>
        public static KeyEntry Jump{
            get{
                Ensure();
                return EntryList.Find(entry => entry.Row.Id == JumpId);
            }
        }

        /// <summary>The keys of the nine hotbar slots.</summary>
        public static IEnumerable<KeyRow> Slots(){
            foreach (KeyEntry entry in Entries)
                if (entry.Row.Id.StartsWith(SlotId, StringComparison.Ordinal)) yield return entry.Row;
        }

        /// <summary>The hotbar slot whose key went down, counted from 0, or -1. Its bindings have the slot's number as their name.</summary>
        public static int PressedSlot(InputAction slots){
            if (slots == null || !slots.WasPressedThisFrame()) return -1;
            int index = slots.GetBindingIndexForControl(slots.activeControl);
            return index >= 0 && int.TryParse(slots.bindings[index].name, out int number) ? number - 1 : -1;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ForgetLastSession(){
            _table = null;
            EntryList.Clear();
        }

        /// <summary>
        ///     Reads the actions, takes the player's saved keys and applies them, once per session. Without saved keys it
        ///     clears what an earlier session in the Editor left on the actions.
        /// </summary>
        public static void Ensure(){
            if (_table != null) return;
            _table = new KeyTable();
            EntryList.Clear();
            if (!InputSystem.actions) return;
            foreach (string map in new[]{ "Player", "Hud" })
                if (InputSystem.actions.FindActionMap(map) is{ } found)
                    foreach (InputAction action in found.actions) AddAction(action);
            EntryList.Sort((a, b) => a.Order.CompareTo(b.Order));
            if (!AutomatedRun.Active) _table.Load(PlayerPrefs.GetString(_savedKey, ""), KeyNames.CanBind);
            Apply();
        }

        /// <summary>
        ///     One entry per action, or per part of it by the names of the bindings: the directions of a composite, the
        ///     hotbar slots. The jump key does start flying as well, and Confirm belongs to the inventory's Enter: neither
        ///     is an action of its own on the page.
        /// </summary>
        private static void AddAction(InputAction action){
            string id = $"{action.actionMap.name}/{action.name}";
            if (id is DoubleJumpId or ConfirmId) return;
            string pad = "";
            List<string> parts = new();
            Dictionary<string, List<int>> keys = new();
            for (int i = 0; i < action.bindings.Count; i++){
                InputBinding binding = action.bindings[i];
                if (binding.isComposite) continue;
                if (Has(binding, GamepadGroup) && pad.Length == 0) pad = KeyNames.OfPad(binding.path);
                if (!Has(binding, KeyboardMouse) || binding.path.Length > 0 && !IsKey(binding.path)) continue;
                string part = binding.name ?? "";
                if (!keys.ContainsKey(part)){
                    keys.Add(part, new List<int>());
                    parts.Add(part);
                }

                keys[part].Add(i);
            }

            foreach (string part in parts){
                List<int> bindings = keys[part];
                string partId = part.Length > 0 ? $"{id}/{part}" : id;
                if (bindings.Count <= 2) Add(partId, action, pad, bindings.ToArray());
                else
                    for (int n = 0; n < bindings.Count; n++) Add($"{partId}/{n + 1}", action, pad, bindings[n]);
            }
        }

        private static void Add(string id, InputAction action, string pad, params int[] bindings){
            int known = Array.FindIndex(Known, entry => entry.Id == id);
            EntryList.Add(new KeyEntry{
                Order = known >= 0 ? known : Known.Length + EntryList.Count, // known ones first, the others as the asset has them
                Row = _table.Add(id, Array.ConvertAll(bindings, i => action.bindings[i].path)),
                Label = known >= 0 ? Known[known].Label : Spelled(id[(id.IndexOf('/') + 1)..]),
                Group = known >= 0 ? Known[known].Group : KeyGroup.More,
                Pad = pad,
                Action = action,
                Bindings = bindings
            });
        }

        private static bool Has(InputBinding binding, string group){
            return binding.groups != null && Array.IndexOf(binding.groups.Split(';'), group) >= 0;
        }

        /// <summary>A key or a mouse button, not the mouse's movement or its wheel, and not Esc.</summary>
        private static bool IsKey(string path){
            return path.StartsWith("<Keyboard>/", StringComparison.Ordinal)
                ? path != KeyNames.Key("escape")
                : KeyNames.IsMouse(path) && KeyNames.CanBind(path);
        }

        /// <summary>"OpenQuestLog" as "Open quest log".</summary>
        private static string Spelled(string name){
            StringBuilder text = new();
            foreach (char c in name.Replace('/', ' ')){
                bool word = char.IsUpper(c) && text.Length > 0 && text[^1] != ' ';
                if (word) text.Append(' ');
                text.Append(text.Length > 0 ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c));
            }

            return text.ToString();
        }

        /// <summary>Puts the table's keys on the actions and saves the player's changes.</summary>
        public static void Commit(){
            Apply();
            if (AutomatedRun.Active) return;
            string text = _table.Save();
            if (text.Length > 0) PlayerPrefs.SetString(_savedKey, text);
            else PlayerPrefs.DeleteKey(_savedKey);
            PlayerPrefs.Save();
        }

        private static void Apply(){
            foreach (KeyEntry entry in EntryList){
                for (int slot = 0; slot < entry.Bindings.Length; slot++) SetKey(entry.Action, entry.Bindings[slot], entry.Row[slot]);
                if (entry.Row.Id == JumpId) ApplyToDoubleJump(entry.Row);
            }
        }

        private static void ApplyToDoubleJump(KeyRow jump){
            InputAction action = InputSystem.actions.FindAction(DoubleJumpId);
            if (action == null) return;
            int slot = 0;
            for (int i = 0; i < action.bindings.Count && slot < jump.Slots; i++)
                if (Has(action.bindings[i], KeyboardMouse)) SetKey(action, i, jump[slot++]);
        }

        /// <summary>An override only where the key is not the shipped one; "" switches the binding off.</summary>
        private static void SetKey(InputAction action, int index, string key){
            InputBinding binding = action.bindings[index];
            string wanted = key == binding.path ? null : key;
            if (binding.overridePath != wanted) action.ApplyBindingOverride(index, new InputBinding{ overridePath = wanted });
        }
    }
}
