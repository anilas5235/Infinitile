using System.Collections;
using System.Linq;
using Engine.Scripts.Inventory;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Inventory;
using NUnit.Framework;
using Player;
using UI;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Engine.Tests.PlayMode{
    /// <summary>The game scene joins the player's inventory, the voxel editor and the HUD: each hears of the others' changes.</summary>
    [Category(PlayModeTestTiers.Inventory)]
    public class PlayerInventorySceneTests{
        [UnityTest]
        public IEnumerator Inventory_IsWhatTheHudShows_AndTheEditorPlaces(){
            yield return PlayModeFixtures.LoadGameScene();
            PlayerInventory inventory = Object.FindObjectsByType<PlayerInventory>(FindObjectsInactive.Include, FindObjectsSortMode.None).Single();
            VoxelEditor editor = inventory.GetComponent<VoxelEditor>();
            Assert.IsNotNull(editor, "both on the player");
            HudController hud = Object.FindFirstObjectByType<HudController>();
            Assert.AreSame(inventory, PlayModeFixtures.GetPrivateField<PlayerInventory>(hud, "inventory"), "the HUD of the scene knows it");
            VisualElement hotbar = hud.GetComponent<UIDocument>().rootVisualElement.Q("hotbar");
            VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
            Assert.IsTrue(inventory.Loaded);
            Assert.AreEqual(BlockInventory.HotbarSize, inventory.startHotbar.Length);
            foreach (string block in inventory.startHotbar) Assert.AreNotEqual(0, InventoryStore.IdOf(registry, block), $"{block} of the start hotbar");

            int slotBefore = inventory.Selected;
            ushort before = inventory.Blocks.Get(BlockInventory.Area.Hotbar, 4).Id;
            try{
                inventory.Select(4);
                Assert.AreEqual(4, Lifted(hotbar));
                ushort sand = InventoryStore.IdOf(registry, "std:Sand"), clay = InventoryStore.IdOf(registry, "std:Clay");
                inventory.Blocks.Set(BlockInventory.Area.Hotbar, 4, sand);
                Assert.AreEqual(sand, editor.voxelId, "the editor places the new block of the selected slot");

                // A block the player picks in the world goes the other way.
                ushort other = inventory.Blocks.IndexOf(BlockInventory.Area.Hotbar, clay) < 0 ? clay : (ushort)0;
                Assert.AreNotEqual(0, other, "a block that is not on the hotbar");
                editor.SelectVoxel(other);
                Assert.AreEqual(other, inventory.SelectedId, "a picked block goes to the selected slot");
                Assert.AreEqual(4, inventory.Selected);
            }
            finally{
                inventory.Blocks.Set(BlockInventory.Area.Hotbar, 4, before);
                inventory.Select(slotBefore);
            }

            Assert.AreEqual(slotBefore, Lifted(hotbar));
        }

        private static int Lifted(VisualElement hotbar){
            return hotbar.Children().ToList().FindIndex(s => s.ClassListContains("hs--on"));
        }
    }
}
