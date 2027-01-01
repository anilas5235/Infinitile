using System.Text;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World.Saves;
using Unity.Collections;
using UnityEngine;

namespace Inventory{
    /// <summary>
    ///     Keeps the player's inventory (hotbar and backpack) in PlayerPrefs between runs, by block name, so a save survives
    ///     new voxels and changed ids; a block that no longer exists leaves its slot empty. A measurement run or a test
    ///     (<see cref="AutomatedRun" />) neither loads nor saves it.
    /// </summary>
    public sealed class InventoryStore : IInventoryStorage{
        internal const string Key = "inventory.v1";

        public string Load(){
            return AutomatedRun.Active || !PlayerPrefs.HasKey(Key) ? null : PlayerPrefs.GetString(Key);
        }

        public void Save(string text){
            if (AutomatedRun.Active) return;
            PlayerPrefs.SetString(Key, text);
            PlayerPrefs.Save();
        }

        /// <summary>
        ///     The voxel the inventory shows for a full name ("std:Grass"): its base, for a piece of a stacked plant the
        ///     plant; 0 when there is no such voxel. A name from before a rename finds the voxel too.
        /// </summary>
        public static ushort IdOf(VoxelRegistry registry, string fullName){
            if (string.IsNullOrEmpty(fullName) ||
                Encoding.UTF8.GetByteCount(fullName) > FixedString32Bytes.UTF8MaxLengthInBytes) return 0;
            FixedString32Bytes name = new(fullName);
            return registry.TryGetId(name, out ushort id) || registry.TryGetId(VoxelRenames.Today(name), out id) ? registry.EntryOf(id) : (ushort)0;
        }

        /// <summary>The full name of a voxel id; "" when unknown.</summary>
        public static string NameOf(VoxelRegistry registry, ushort id){
            return registry.TryGetName(id, out FixedString32Bytes name) ? name.ToString() : "";
        }
    }
}
