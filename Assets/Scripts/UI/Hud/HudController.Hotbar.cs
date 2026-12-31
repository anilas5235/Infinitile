using System.Collections.Generic;
using Engine.Scripts.Controls;
using Engine.Scripts.Inventory;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Inventory;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace UI{
    /// <summary>
    ///     The hotbar: the nine hotbar slots of the <see cref="PlayerInventory" />; 1–9, the wheel or the shoulder
    ///     buttons select one, the chosen slot is lifted and its block is the one placed.
    /// </summary>
    public partial class HudController{
        private readonly List<VisualElement> _slots = new();
        private VisualElement _hotbar;
        private int _pressedSlot = -1;
        private Label _voxelName;

        private void BuildHotbar(){
            _voxelName = Root.Q<Label>("voxel-name");
            _hotbar = Root.Q("hotbar");
            _hotbar.Clear();
            _slots.Clear();
            for (int i = 0; i < BlockInventory.HotbarSize; i++){
                VisualElement slot = CreateSlot($"{i + 1}");
                slot.pickingMode = PickingMode.Ignore; // pickable only while the inventory is open
                RegisterSlot(slot, new SlotTag(SlotArea.Hotbar, i));
                _hotbar.Add(slot);
                _slots.Add(slot);
            }

            RefreshSlotKeys();
            inventory.BlocksChanged += OnBlocksChanged;
            inventory.SelectionChanged += ShowSelected;
            OnBlocksChanged();
        }

        private void UnbindHotbar(){
            if (!inventory) return; // the player may go before the HUD
            inventory.BlocksChanged -= OnBlocksChanged;
            inventory.SelectionChanged -= ShowSelected;
        }

        private BlockInventory Blocks => inventory.Blocks;

        /// <summary>
        ///     Remembers the slot when its key goes down: a key that is pressed and let go of within one frame is no longer
        ///     the action's control when the frame asks.
        /// </summary>
        private void OnSlotKey(InputAction.CallbackContext context){
            _pressedSlot = KeyBindings.SlotOf(context.action, context.control);
        }

        /// <summary>The slot whose key went down in this frame, or -1.</summary>
        private int PressedSlot(){
            return Pressed(_hotbarSlot) ? _pressedSlot : -1;
        }

        /// <summary>The player's keys in the corners of the slots.</summary>
        private void RefreshSlotKeys(){
            int slot = 0;
            foreach (KeyRow keys in KeyBindings.Slots())
                if (slot < _slots.Count) _slots[slot++].Q<Label>(className: "hs__num").text = KeyNames.Of(keys[0]);
        }

        /// <summary>A block slot of the hotbar: the voxel's cube icon with its key in the corner.</summary>
        private static VisualElement CreateSlot(string keyText){
            VisualElement slot = new();
            slot.AddToClassList("hs");
            BlockIcon icon = new(){ name = "icon" };
            icon.AddToClassList("hs__icon");
            slot.Add(icon);
            if (keyText.Length == 0) return slot;
            Label key = new(keyText){ pickingMode = PickingMode.Ignore };
            key.AddToClassList("hs__num");
            slot.Add(key);
            return slot;
        }

        /// <summary>A cube with the voxel's top and side textures; plants and other non-cube voxels flat.</summary>
        private static void SetIcon(BlockIcon icon, Voxel voxel){
            if (voxel == null){
                icon.Set(null, null, true);
                return;
            }

            Texture2D side = voxel.GetDisplayTexture(QuadDrawCondition.Forward);
            bool flat = voxel.meshLayer == MeshLayer.Foliage;
            Texture2D top = flat ? null : voxel.GetDisplayTexture(QuadDrawCondition.Up);
            // a biome-tinted grass side: dirt untinted, the grass band through the side overlay (DEC-122)
            Texture2D overlay = flat || voxel.biomeTint == VoxelBiomeTint.None ? null : voxel.biomeTintMask;
            icon.Set(top ? top : side, side, flat, voxel.DisplayTint, voxel.DisplaySideTint, overlay);
        }

        /// <summary>The icon of an inventory entry; a stacked plant shows its tip.</summary>
        private static void SetIcon(BlockIcon icon, ushort id){
            VoxelRegistry registry = Registry();
            bool known = id != 0 && registry != null && registry.TryGet(id, out _);
            SetIcon(icon, known && registry.TryGet(registry.Plants?.PieceAt(id, 0, 1) ?? id, out Voxel voxel) ? voxel : null);
        }

        private void OnBlocksChanged(){
            for (int i = 0; i < _slots.Count; i++)
                SetIcon(_slots[i].Q<BlockIcon>("icon"), Blocks.Get(BlockInventory.Area.Hotbar, i).Id);
            ShowSelected();
        }

        /// <summary>Lifts the selected slot and names its block.</summary>
        private void ShowSelected(){
            for (int i = 0; i < _slots.Count; i++) _slots[i].EnableInClassList("hs--on", i == inventory.Selected);
            ShowVoxelName(inventory.SelectedId);
            if (_invOpen) RefreshInventory();
        }

        private void ShowVoxelName(ushort id){
            VoxelRegistry registry = Registry();
            _voxelName.text = id != 0 && registry != null && registry.TryGet(id, out Voxel voxel) ? voxel.name : "";
            _voxelName.style.display = string.IsNullOrEmpty(_voxelName.text) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private static VoxelRegistry Registry(){
            return DataImporter.Instance ? DataImporter.Instance.VoxelRegistry : null;
        }
    }
}
