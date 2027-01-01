using System;
using Engine.Scripts.Commands;
using Engine.Scripts.Inventory;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Player;
using UnityEngine;

namespace Inventory{
    /// <summary>
    ///     What the player carries: hotbar, backpack and the selected hotbar slot, whose block the player's
    ///     <see cref="VoxelEditor" /> places. It loads itself once the registry has its voxels and saves itself; the HUD only
    ///     shows it and passes on what the player does with it.
    /// </summary>
    public sealed class PlayerInventory : MonoBehaviour, ICommandInventory{
        [Tooltip("The hotbar of a new player (no saved inventory), slots 1–9 by full name (package:name).")]
        [SerializeField] internal string[] startHotbar = {
            "std:Grass", "std:Dirt", "std:Stone", "std:Sand", "std:LogOak", "std:PlanksOak", "std:Leaves", "std:Glass",
            "std:Water"
        };

        private bool _changed; // since the last save
        private VoxelEditor _editor;

        /// <summary>The slots. Change them freely: the inventory hears of it.</summary>
        public BlockInventory Blocks{ get; } = new();

        /// <summary>The selected hotbar slot, from 0.</summary>
        public int Selected{ get; private set; }

        /// <summary>The block of the selected slot; 0 when it is empty.</summary>
        public ushort SelectedId => Blocks.Get(BlockInventory.Area.Hotbar, Selected).Id;

        /// <summary>The saved blocks, or those of a new player, are in the slots.</summary>
        public bool Loaded{ get; private set; }

        internal IInventoryStorage Storage{ get; set; } = new InventoryStore();

        /// <summary>Raised after slots changed; the block of the selected one may be another now.</summary>
        public event Action BlocksChanged;

        /// <summary>Raised after a hotbar slot was selected.</summary>
        public event Action SelectionChanged;

        public PlayerInventory(){
            Blocks.Changed += OnBlocksChanged;
        }

        private void OnEnable(){
            _editor = GetComponent<VoxelEditor>();
            if (_editor) _editor.OnVoxelIdChanged += Pick;
            LoadOnce(Registry());
        }

        private void Update(){
            if (!Loaded) LoadOnce(Registry()); // the registry fills in the DataImporter's Awake
        }

        private void OnDisable(){
            if (_editor) _editor.OnVoxelIdChanged -= Pick;
            Save();
        }

        // quitting may dispose the registry before OnDisable runs; save while it is still there
        private void OnApplicationQuit(){
            Save();
        }

        /// <summary>
        ///     Loads the saved blocks; without a save the hotbar gets <see cref="startHotbar" /> and the backpack stays
        ///     empty. Does nothing while the registry has no voxels, or when the blocks are loaded already.
        /// </summary>
        internal void LoadOnce(VoxelRegistry registry){
            if (Loaded || registry == null || registry.BaseCount <= 1) return;
            if (!Blocks.TryLoadJson(Storage.Load(), name => InventoryStore.IdOf(registry, name))){
                for (int i = 0; i < BlockInventory.HotbarSize && i < startHotbar.Length; i++)
                    Blocks.Set(BlockInventory.Area.Hotbar, i, InventoryStore.IdOf(registry, startHotbar[i]));
            }

            Loaded = true;
            _changed = false;
            HandToEditor();
            BlocksChanged?.Invoke();
        }

        /// <summary>Saves the blocks when they changed since the last time.</summary>
        public void Save(){
            Save(Registry());
        }

        internal void Save(VoxelRegistry registry){
            // without a registry (it may be gone on quit) the blocks have no names: they stay unsaved
            if (!Loaded || !_changed || registry == null) return;
            Storage.Save(Blocks.ToJson(id => InventoryStore.NameOf(registry, id)));
            _changed = false;
        }

        public void Select(int slot){
            Selected = slot;
            HandToEditor();
            SelectionChanged?.Invoke();
        }

        /// <summary>Puts the block on the selected hotbar slot; air changes nothing.</summary>
        public void PutOnSelected(ushort id){
            if (id != 0) Blocks.Set(BlockInventory.Area.Hotbar, Selected, id);
        }

        /// <summary>Selects the hotbar slot that holds the block, or puts the block on the selected one.</summary>
        public void Pick(ushort id){
            if (Loaded && SelectedId != id) Take(id);
        }

        private void Take(ushort id){
            int slot = Blocks.IndexOf(BlockInventory.Area.Hotbar, id);
            if (slot >= 0) Select(slot);
            else PutOnSelected(id);
        }

        /// <summary>The console's give: the number of the slot (from 1) that holds the block now and is selected; -1 with an error.</summary>
        int ICommandInventory.Give(ushort id, out string error){
            error = id == 0 ? "Air cannot go into the hotbar." : Loaded ? null : "The hotbar is not ready yet.";
            if (error != null) return -1;
            Take(Registry()?.EntryOf(id) ?? id);
            return Selected + 1;
        }

        private void OnBlocksChanged(){
            if (!Loaded) return; // LoadOnce tells once, when all are in
            _changed = true;
            HandToEditor();
            BlocksChanged?.Invoke();
        }

        /// <summary>The voxel editor places the selected slot's block; an empty slot places nothing.</summary>
        private void HandToEditor(){
            if (!_editor) return;
            if (SelectedId != 0) _editor.SelectVoxel(SelectedId);
            else _editor.ClearSelection();
        }

        private static VoxelRegistry Registry(){
            return DataImporter.Instance ? DataImporter.Instance.VoxelRegistry : null;
        }
    }
}
