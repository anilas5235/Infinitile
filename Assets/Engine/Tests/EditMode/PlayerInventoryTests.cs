using System.Linq;
using Engine.Scripts.Commands;
using Engine.Scripts.VoxelConfig.Registry;
using Inventory;
using NUnit.Framework;
using UnityEngine;
using Area = Engine.Scripts.Inventory.BlockInventory.Area;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     What the player carries, without a scene: a save of the game before this class existed still loads, a new player
    ///     gets the start hotbar, only changed blocks are saved, and picking and giving choose the slot. The player's own
    ///     save is never touched: the inventory gets a storage of the test.
    /// </summary>
    [Category(TestAreas.Inventory)]
    public class PlayerInventoryTests{
        private const ushort Grass = 1, Dirt = 2, Stone = 3;

        /// <summary>A save as the released game 2.0.0 wrote it, shortened to three backpack slots.</summary>
        private const string ReleasedSave = "{\"mode\":0,\"hotbar\":[\"std:Stone\",\"\",\"std:Grass\",\"\",\"\",\"\",\"\",\"\",\"\"]," +
                                            "\"hotbarCounts\":[-1,0,-1,0,0,0,0,0,0],\"backpack\":[\"\",\"std:Dirt\",\"\"],\"backpackCounts\":[0,-1,0]}";

        private RegistryTestFixtures _fixtures;
        private VoxelRegistry _registry;
        private GameObject _player;
        private Shelf _shelf;

        private sealed class Shelf : IInventoryStorage{
            public string Text;
            public int Saves;

            public string Load() => Text;

            public void Save(string text){
                Text = text;
                Saves++;
            }
        }

        [SetUp]
        public void SetUp(){
            _fixtures = new RegistryTestFixtures();
            _registry = _fixtures.CreateStandardVoxelRegistry(out _, out _);
            _player = new GameObject("PlayerInventoryTests player");
            _shelf = new Shelf();
        }

        [TearDown]
        public void TearDown(){
            Object.DestroyImmediate(_player);
            _registry.Dispose();
            _fixtures.DestroyAll();
        }

        private PlayerInventory Loaded(string save = null){
            if (save != null) _shelf.Text = save;
            PlayerInventory inventory = _player.AddComponent<PlayerInventory>();
            inventory.Storage = _shelf;
            inventory.startHotbar = new[]{ "std:Grass", "std:Dirt", "std:NoSuchBlock" };
            inventory.LoadOnce(_registry);
            Assert.IsTrue(inventory.Loaded);
            return inventory;
        }

        private static ushort[] Hotbar(PlayerInventory inventory) => Enumerable.Range(0, 9).Select(i => inventory.Blocks.Get(Area.Hotbar, i).Id).ToArray();

        [Test]
        public void SaveOfTheReleasedGame_Loads(){
            Assert.AreEqual("inventory.v1", InventoryStore.Key, "the entry the released game wrote");
            PlayerInventory inventory = Loaded(ReleasedSave);
            CollectionAssert.AreEqual(new ushort[]{ Stone, 0, Grass, 0, 0, 0, 0, 0, 0 }, Hotbar(inventory));
            Assert.AreEqual(Dirt, inventory.Blocks.Get(Area.Backpack, 1).Id);
            Assert.AreEqual(1, inventory.Blocks.CountFilled(Area.Backpack));
            Assert.AreEqual(Stone, inventory.SelectedId, "the first slot is selected");
        }

        [Test]
        public void NewPlayer_GetsTheStartHotbar(){
            CollectionAssert.AreEqual(new ushort[]{ Grass, Dirt, 0, 0, 0, 0, 0, 0, 0 }, Hotbar(Loaded()));
        }

        [Test]
        public void OnlyChangedBlocks_AreSaved_AndComeBack(){
            PlayerInventory inventory = Loaded();
            inventory.Save(_registry);
            Assert.AreEqual(0, _shelf.Saves, "nothing changed");

            inventory.Blocks.Set(Area.Hotbar, 0, 0);
            inventory.Blocks.Set(Area.Hotbar, 8, Stone);
            inventory.Blocks.Set(Area.Backpack, 71, Dirt);
            inventory.Save(null);
            Assert.AreEqual(0, _shelf.Saves, "without the names of the blocks it waits");
            inventory.Save(_registry);
            inventory.Save(_registry);
            Assert.AreEqual(1, _shelf.Saves);

            Object.DestroyImmediate(inventory);
            PlayerInventory next = Loaded();
            CollectionAssert.AreEqual(new ushort[]{ 0, Dirt, 0, 0, 0, 0, 0, 0, Stone }, Hotbar(next));
            Assert.AreEqual(Dirt, next.Blocks.Get(Area.Backpack, 71).Id);
        }

        [Test]
        public void WithoutVoxels_ItWaits(){
            PlayerInventory inventory = _player.AddComponent<PlayerInventory>();
            inventory.Storage = _shelf;
            inventory.LoadOnce(null);
            Assert.IsFalse(inventory.Loaded);
            inventory.Blocks.Set(Area.Hotbar, 0, Stone);
            inventory.Save(_registry);
            Assert.AreEqual(0, _shelf.Saves, "blocks that were never loaded do not replace the save");
            Assert.AreEqual(-1, ((ICommandInventory)inventory).Give(Stone, out string error));
            Assert.IsNotNull(error);
        }

        [Test]
        public void PickAndGive_SelectTheSlotOfTheBlock_OrFillTheSelectedOne(){
            PlayerInventory inventory = Loaded();
            int selections = 0, changes = 0;
            inventory.SelectionChanged += () => selections++;
            inventory.BlocksChanged += () => changes++;

            inventory.Pick(Dirt);
            Assert.AreEqual((1, 1, 0), (inventory.Selected, selections, changes), "Dirt lies in the second slot");
            inventory.Pick(Dirt);
            Assert.AreEqual(1, selections, "it is selected already");
            inventory.Pick(Stone);
            CollectionAssert.AreEqual(new ushort[]{ Grass, Stone, 0, 0, 0, 0, 0, 0, 0 }, Hotbar(inventory));
            Assert.AreEqual((1, 1), (inventory.Selected, changes));
            inventory.PutOnSelected(0);
            Assert.AreEqual(Stone, inventory.SelectedId, "air changes nothing");

            Assert.AreEqual(1, ((ICommandInventory)inventory).Give(Grass, out string error), error);
            Assert.AreEqual(Grass, inventory.SelectedId);
            Assert.AreEqual(-1, ((ICommandInventory)inventory).Give(0, out error));
            Assert.IsNotNull(error);
        }
    }
}
