using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Scripts.Controls;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The player's keys: changing one, swapping with the action that has it, resetting, and saved keys after the
    ///     actions changed. Also that the shipped input actions keep what the Controls page builds on.
    /// </summary>
    [Category(TestAreas.UI)]
    public class KeyTableTests{
        private const string W = "<Keyboard>/w", Up = "<Keyboard>/upArrow", Space = "<Keyboard>/space",
            E = "<Keyboard>/e", T = "<Keyboard>/t", V = "<Keyboard>/v";

        private KeyTable _table;
        private KeyRow _forward, _jump, _inventory, _console;

        [SetUp]
        public void SetUp(){
            _table = Game(out _forward, out _jump, out _inventory, out _console);
        }

        private static KeyTable Game(out KeyRow forward, out KeyRow jump, out KeyRow inventory, out KeyRow console){
            KeyTable table = new();
            forward = table.Add("Player/Move/up", W, Up);
            jump = table.Add("Player/Jump", Space, "");
            inventory = table.Add("Hud/Inventory", E, "");
            console = table.Add("Hud/Console", T, "");
            return table;
        }

        private static void Keys(KeyRow row, params string[] keys){
            CollectionAssert.AreEqual(keys, Enumerable.Range(0, row.Slots).Select(i => row[i]), row.Id);
        }

        [Test]
        public void FreeKey_ReplacesTheOldOne_OrFillsTheSecondSlot(){
            Assert.IsNull(_table.Assign(_jump, 0, V));
            Keys(_jump, V, "");
            Assert.IsNull(_table.Assign(_inventory, 1, "<Mouse>/backButton"));
            Keys(_inventory, E, "<Mouse>/backButton");
            Assert.IsNull(_table.OwnerOf(Space), "the old key is free");
        }

        [Test]
        public void KeyOfAnotherAction_SwapsTheTwo_AcrossTheSlots(){
            Assert.AreSame(_console, _table.Assign(_inventory, 0, T));
            Keys(_inventory, T, "");
            Keys(_console, E, "");

            Assert.AreSame(_forward, _table.Assign(_jump, 0, Up), "the second key of the other action");
            Keys(_jump, Up, "");
            Keys(_forward, W, Space);
        }

        [Test]
        public void KeyForAnEmptySlot_IsTakenFromTheOther(){
            Assert.AreSame(_forward, _table.Assign(_jump, 1, W));
            Keys(_jump, Space, W);
            Keys(_forward, Up, "");

            Assert.AreSame(_inventory, _table.Assign(_jump, 0, E));
            Assert.AreSame(_inventory, _table.Assign(_forward, 1, Space), "its only key, and nothing to give for it");
            Keys(_forward, Up, Space);
            Assert.IsFalse(_inventory.HasKey, "E is taken too");

            _table.Assign(_jump, 0, V);
            _table.Assign(_console, 1, V);
            Keys(_jump, W, "");
            _table.Assign(_console, 0, W);
            Keys(_jump, T, "");
        }

        [Test]
        public void ActionThatLosesItsOnlyKey_GetsAFreeShippedOneBack(){
            _table.Assign(_jump, 0, V);
            _table.Assign(_inventory, 1, V);
            Keys(_jump, Space, "");
        }

        [Test]
        public void SameKeyTwice_OnOneAction(){
            _table.Assign(_forward, 0, Up);
            Keys(_forward, Up, W);
            _table.Assign(_jump, 1, Space);
            Keys(_jump, Space, "");
            Assert.IsFalse(_jump.Changed);
        }

        [Test]
        public void Reset_GivesTheKeysBack_AndTheOtherItsOwn(){
            _table.Assign(_inventory, 0, T);
            _table.Reset(_inventory);
            Assert.IsFalse(_table.Changed, "both have their keys again");

            _table.Assign(_jump, 0, Up);
            _table.Assign(_jump, 1, V);
            _table.Reset(_forward);
            Keys(_forward, W, Up);
            Keys(_jump, Space, V);

            _table.Assign(_console, 0, W);
            _table.ResetAll();
            Assert.IsFalse(_table.Changed);
        }

        [Test]
        public void AnyChanges_LeaveEveryKeyWithOneAction_AndSurviveSaving(){
            string[] keys = { W, Up, Space, E, T, V, "<Mouse>/leftButton" };
            System.Random random = new(5);
            for (int i = 0; i < 2000; i++){
                KeyRow row = _table.Rows[random.Next(4)];
                if (random.Next(8) == 0) _table.Reset(row);
                else _table.Assign(row, random.Next(2), keys[random.Next(keys.Length)]);

                List<string> used = _table.Rows.SelectMany(r => new[]{ r[0], r[1] }).Where(key => key.Length > 0).ToList();
                CollectionAssert.AllItemsAreUnique(used, $"step {i}");
                Assert.IsTrue(_table.Rows.All(r => r[0].Length > 0 || !r.HasKey), $"step {i}: no gap before a second key");

                KeyTable loaded = Game(out _, out _, out _, out _);
                loaded.Load(_table.Save(), _ => true);
                for (int r = 0; r < 4; r++) Keys(loaded.Rows[r], _table.Rows[r][0], _table.Rows[r][1]);
            }
        }

        [Test]
        public void SavedKeys_AfterActionsWereRenamedRemovedOrAdded(){
            _table.Assign(_inventory, 0, T); // the console got E
            _table.Assign(_jump, 0, V);
            string saved = _table.Save();

            KeyTable next = new();
            KeyRow jump = next.Add("Player/Jump", Space, "");
            KeyRow inventory = next.Add("Hud/Inventory", E, "");
            KeyRow chat = next.Add("Hud/Chat", T, ""); // was the console
            KeyRow map = next.Add("Hud/Map", V, "");
            next.Load(saved, _ => true);
            Keys(jump, V, "");
            Keys(inventory, T, "");
            Keys(chat, E, "");
            Keys(map, Space, "");

            KeyTable less = new();
            inventory = less.Add("Hud/Inventory", E); // the second key is gone as well
            less.Load(saved, _ => true);
            Keys(inventory, T);
        }

        [Test]
        public void SavedKeys_ThatAreNoGood_AreLeftOut(){
            _table.Assign(_console, 0, V);
            string saved = string.Join("\n", "nonsense", "=", "Player/Jump", "Hud/Inventory=<Gamepad>/start|" + V,
                "Hud/Console=<Gamepad>/start", "Hud/Inventory=" + W, "Player/Jump=" + V + "|" + V + "|" + V);
            _table.Load(saved, key => key.StartsWith("<Keyboard>/", StringComparison.Ordinal));
            Keys(_inventory, V, "");
            Keys(_console, T, "");
            Keys(_jump, Space, "");
            Keys(_forward, W, Up);

            _table.Load(null, _ => true);
            Assert.IsFalse(_table.Changed);
        }

        [Test]
        public void HoldOrSwitch_HoldsOrSwitches(){
            Assert.IsTrue(HoldOrSwitch.After(false, true, false));
            Assert.IsFalse(HoldOrSwitch.After(true, false, false));
            bool on = false;
            bool[] expected = { true, true, false, false };
            for (int i = 0; i < 4; i++) Assert.AreEqual(expected[i], on = HoldOrSwitch.After(on, i % 2 == 0, true), $"step {i}");
        }

        /// <summary>
        ///     The shipped actions: a second key can only be set where the action has a second keyboard binding (an empty one
        ///     is enough), start flying follows jump, and no key does two things.
        /// </summary>
        [Test]
        public void ShippedActions_HaveRoomForASecondKey_AndNoKeyTwice(){
            Asset asset = JsonUtility.FromJson<Asset>(
                File.ReadAllText(Path.Combine(Application.dataPath, "InputSystem_Actions.inputactions")));
            List<string> used = new();
            foreach (Map map in asset.maps.Where(map => map.name is "Player" or "Hud")){
                foreach (IGrouping<string, Binding> action in map.bindings.GroupBy(b => $"{map.name}/{b.action}/{b.name}")){
                    List<Binding> keys = action.Where(b => !b.isComposite && b.groups.Contains("Keyboard&Mouse")).ToList();
                    if (keys.Count == 0 || keys.Exists(b => b.path.Contains("/escape") || b.path.Contains("/delta") ||
                                                            b.path.Contains("/scroll"))) continue;
                    Assert.Greater(keys.Count, 1, $"{action.Key} needs a second, empty binding of the group Keyboard&Mouse");
                    if (action.Key is not ("Player/DoubleJump/" or "Hud/Confirm/"))
                        used.AddRange(keys.Select(b => b.path).Where(path => path.Length > 0));
                }

                if (map.name == "Player") CollectionAssert.AreEqual(Paths(map, "Jump"), Paths(map, "DoubleJump"));
            }

            Assert.Greater(used.Count, 20);
            CollectionAssert.AllItemsAreUnique(used);
        }

        private static IEnumerable<string> Paths(Map map, string action){
            return map.bindings.Where(b => b.action == action && b.groups.Contains("Keyboard&Mouse")).Select(b => b.path);
        }

        [Serializable]
        private class Asset{
            public Map[] maps;
        }

        [Serializable]
        private class Map{
            public string name;
            public Binding[] bindings;
        }

        [Serializable]
        private class Binding{
            public string name, action, path, groups;
            public bool isComposite;
        }
    }
}
