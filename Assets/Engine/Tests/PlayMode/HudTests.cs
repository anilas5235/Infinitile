using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Commands;
using Engine.Scripts.Inventory;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Inventory;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The UI Toolkit HUD of the game scene runs without errors, its F3 panels start hidden and F3 shows them, its
    ///     world panel shows the biome of the column under the camera, its GPU memory panel the engine's buffers, and
    ///     the Esc menu opens, goes to its settings page (the video settings lit as shipped, and their tiles switch the
    ///     textures and the camera's anti-aliasing) and back, and closes; the inventory opens with its backpack and
    ///     block list, filters and closes. The tests read the HUD by its element names.
    /// </summary>
    public class HudTests{
        /// <summary>
        ///     Warnings and errors logged while the test runs. Plain log lines do not count: the world may still
        ///     build behind the HUD and reports the growth of its render buffers.
        /// </summary>
        private readonly List<string> _problems = new();

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            _problems.Clear();
            Application.logMessageReceived += CollectProblem;
        }

        [TearDown]
        public void TearDown(){
            Application.logMessageReceived -= CollectProblem;
            // the game scene stays loaded between tests: hide the panels again, as they start
            FindHud(out UIDocument document);
            if (document) document.gameObject.SendMessage("SetDebugPanels", false);
        }

        private void CollectProblem(string condition, string stackTrace, LogType type){
            if (type != LogType.Log) _problems.Add($"[{type}] {condition}");
        }

        [Category(PlayModeTestTiers.Window)]
        [Explicit(PlayModeTestTiers.WindowReason)]
        [UnityTest]
        public IEnumerator Hud_ShowsTheBiomeUnderThePlayer_WithoutErrors(){
            for (int i = 0; i < 60; i++) yield return null;

            VisualElement hud = FindHud();
            Assert.IsNotNull(hud, "no UIDocument with a \"hud\" element in the scene");
            Assert.AreEqual(9, hud.Q("hotbar").childCount, "hotbar slots");
            StringAssert.Contains("FPS", hud.Q<Label>("fps").text);

            // the panels start hidden and do not read the culling counts back; F3 shows them
            Assert.AreEqual(DisplayStyle.None, hud.Q("debug-left").resolvedStyle.display, "left panels hidden at start");
            Assert.AreEqual(DisplayStyle.None, hud.Q("debug-right").resolvedStyle.display, "right panels hidden at start");
            Assert.IsFalse(VoxelWorldRenderer.Instance.CollectCullingStats, "no culling readback while hidden");
            yield return ShowPanels(hud);
            Assert.IsTrue(VoxelWorldRenderer.Instance.CollectCullingStats, "culling readback while shown");

            // the panels refresh every 0.1 s; wait for one refresh with the camera at rest
            yield return new WaitForSecondsRealtime(0.25f);
            Vector3 pos = Camera.main.transform.position;
            Assert.IsTrue(VoxelWorld.Instance.TrySampleColumn(Mathf.FloorToInt(pos.x), Mathf.FloorToInt(pos.z),
                out ColumnInfo column));
            string biome = VoxelWorld.Instance.BiomeName(column.SurfaceBiome);
            Assert.IsNotNull(biome);
            StringAssert.StartsWith(biome, hud.Q<Label>("biome").text);
            bool looking = hud.Q("look-body").resolvedStyle.display == DisplayStyle.Flex;
            bool empty = hud.Q("look-empty").resolvedStyle.display == DisplayStyle.Flex;
            Assert.AreNotEqual(looking, empty, "the looked-at panel shows a block or \"no block in reach\"");

            Assert.IsEmpty(_problems, "warnings or errors while the HUD ran");
        }

        [Category(PlayModeTestTiers.Window)]
        [Explicit(PlayModeTestTiers.WindowReason)]
        [UnityTest]
        public IEnumerator GpuPanel_ShowsTheEngineBuffers_AndTheMenuOpensAndCloses(){
            for (int i = 0; i < 30; i++) yield return null;
            VisualElement hud = FindHud(out UIDocument document);
            Assert.IsNotNull(hud, "no UIDocument with a \"hud\" element in the scene");

            // shown, so the menu below has panels to hide
            yield return ShowPanels(hud);
            yield return new WaitForSecondsRealtime(0.25f); // one refresh of the panels
            StringAssert.EndsWith(" ms", hud.Q<Label>("frame-ms").text);
            StringAssert.StartsWith("avg ", hud.Q<Label>("frame-average").text, "the frame time is marked as an average");
            StringAssert.EndsWith(" MB", hud.Q<Label>("gpu-total").text);
            StringAssert.EndsWith(" MB", hud.Q<Label>("gpu-store").text);
            StringAssert.Contains(" % used · peak ", hud.Q<Label>("gpu-usage").text);
            StringAssert.Contains(" · ", hud.Q<Label>("gpu-render").text);
            StringAssert.Contains(" × ", hud.Q<Label>("gpu-slots").text, "the renderer has build slots");
            // the Editor has Unity's counter, so the row is shown
            Assert.AreEqual(DisplayStyle.Flex, hud.Q("vram-row").resolvedStyle.display, "VRAM row");
            StringAssert.EndsWith(" MB", hud.Q<Label>("vram").text);

            VisualElement menu = hud.Q("menu");
            Assert.IsNotNull(menu, "menu element");
            Assert.AreEqual(DisplayStyle.None, menu.resolvedStyle.display, "the menu starts closed");

            // The HUD lives in the game assembly: open the menu by message, as the Esc key does.
            document.gameObject.SendMessage("SetMenu", true);
            yield return null;
            try{
                Assert.AreEqual(DisplayStyle.Flex, menu.resolvedStyle.display, "the menu opens");
                Assert.AreEqual(CursorLockMode.None, UnityEngine.Cursor.lockState, "the cursor is free while the menu is open");
                Assert.AreEqual(DisplayStyle.None, hud.Q("hotbar-area").resolvedStyle.display, "hotbar hidden");
                Assert.AreEqual(DisplayStyle.None, hud.Q("debug-left").resolvedStyle.display, "panels hidden");
                Assert.AreEqual(DisplayStyle.Flex, hud.Q("menu-main").resolvedStyle.display, "the main page opens");
                Assert.IsNotNull(hud.Q<Button>("menu-continue"));
                Assert.IsNotNull(hud.Q<Button>("menu-leave"));
                menu.Query<Label>().ForEach(label => StringAssert.DoesNotContain("Esc", label.text, "no key text"));

                Button settings = hud.Q<Button>("menu-settings");
                using (NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled()){
                    submit.target = settings;
                    settings.SendEvent(submit);
                }

                yield return null;
                Assert.AreEqual(DisplayStyle.Flex, hud.Q("menu-settings-page").resolvedStyle.display, "settings page");
                Assert.AreEqual(DisplayStyle.None, hud.Q("menu-main").resolvedStyle.display, "main page hidden");
                string drawn = $"{VoxelWorld.Instance.DrawDistance}";
                List<string> distances = new(){ "4", "6", "8", "10", "12", "16" };
                CollectionAssert.AreEqual(distances.ConvertAll(d => d == drawn ? d + " NOW" : d), Listed(document, "menu-draw-distance"),
                    "the current draw distance has a badge");
                Assert.AreEqual(drawn, hud.Q("menu-draw-distance").Q<Button>().text, "the current draw distance is picked");
                Assert.IsFalse(hud.Q<Button>("menu-apply").enabledSelf, "the button waits for another distance");
                Assert.AreEqual(DisplayStyle.None, hud.Q("menu-draw-line").resolvedStyle.display, "and is out of the way until then");
                StringAssert.StartsWith("GPU interval store ", hud.Q<Label>("menu-store-estimate").text);
                CollectionAssert.AreEqual(new[]{ "60", "90", "120", "300", "Uncapped" }, Listed(document, "menu-frame-rate"));
                Assert.IsNotNull(hud.Q<Button>("menu-vsync"));

                // Video: the shipped texture mode (sharp texels) and the camera's SMAA are lit; no anisotropic row
                VisualElement textureRow = hud.Q("menu-texture-filter");
                VisualElement aaRow = hud.Q("menu-anti-aliasing");
                CollectionAssert.AreEqual(new[]{ "Sharp", "Pixel" }, Texts(textureRow));
                CollectionAssert.AreEqual(new[]{ "Off", "FXAA", "SMAA" }, Texts(aaRow));
                CollectionAssert.AreEqual(new[]{ "Sharp" }, LitTexts(textureRow), "texture mode");
                CollectionAssert.AreEqual(new[]{ "SMAA" }, LitTexts(aaRow), "anti-aliasing");
                Assert.IsNull(hud.Q("menu-aniso"), "the anisotropic level is the settings asset's, not a menu row");
                yield return PressVideoTiles(textureRow, aaRow);
                yield return SettingsCardFitsNarrowScreens(hud.Q("menu-settings-page"), menu);

                // the menu key goes back to the line of pages first, then to the main page
                document.gameObject.SendMessage("MenuBack");
                document.gameObject.SendMessage("MenuBack");
                yield return null;
                Assert.AreEqual(DisplayStyle.Flex, hud.Q("menu-main").resolvedStyle.display, "back on the main page");
                Assert.AreEqual(DisplayStyle.Flex, menu.resolvedStyle.display, "the menu is still open");
            }
            finally{
                document.gameObject.SendMessage("SetMenu", false);
            }

            yield return null;
            Assert.AreEqual(DisplayStyle.None, menu.resolvedStyle.display, "the menu closes");
            Assert.IsEmpty(_problems, "warnings or errors while the HUD ran");
        }

        [Category(PlayModeTestTiers.Window)]
        [Explicit(PlayModeTestTiers.WindowReason)]
        [UnityTest]
        public IEnumerator Inventory_OpensWithBackpackAndAllBlocks_FiltersAndCloses(){
            for (int i = 0; i < 30; i++) yield return null;
            VisualElement hud = FindHud(out UIDocument document);
            Assert.IsNotNull(hud, "no UIDocument with a \"hud\" element in the scene");

            VisualElement inventory = hud.Q("inventory");
            Assert.IsNotNull(inventory, "inventory element");
            Assert.AreEqual(DisplayStyle.None, inventory.resolvedStyle.display, "the inventory starts closed");

            // The HUD lives in the game assembly: open the inventory by message, as the inventory key does.
            document.gameObject.SendMessage("SetInventory", true);
            yield return null;
            try{
                Assert.AreEqual(DisplayStyle.Flex, inventory.resolvedStyle.display, "the inventory opens");
                Assert.AreEqual(CursorLockMode.None, UnityEngine.Cursor.lockState, "the cursor is free");
                Assert.AreEqual(DisplayStyle.None, hud.Q("crosshair").resolvedStyle.display, "crosshair hidden");
                Assert.AreEqual(DisplayStyle.Flex, hud.Q("hotbar-area").resolvedStyle.display, "the hotbar stays");
                Assert.IsTrue(hud.Q("hotbar").ClassListContains("hotbar--open"), "hotbar slots are drop targets");

                Assert.AreEqual(72, hud.Q("inv-backpack-grid").childCount, "backpack slots");
                VisualElement tabs = hud.Q("inv-tabs");
                Assert.AreEqual(4, tabs.childCount, "tabs: backpack, all blocks, saved hotbars, found nearby");
                Assert.AreEqual(2, tabs.Query(className: "badge").ToList().Count, "two tabs come later");

                ScrollView all = hud.Q<ScrollView>("inv-all-grid");
                int total = all.contentContainer.childCount;
                Assert.Greater(total, 50, "the blocks");
                VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
                int entries = 0, pieces = 0;
                for (ushort id = 1; id < registry.BaseCount; id++)
                    if (registry.EntryOf(id) == id) entries++;
                    else pieces++;
                Assert.Greater(pieces, 0, "the stacked plants have pieces");
                Assert.AreEqual(entries, total, "one entry per block, and one for all pieces of a stacked plant");
                Assert.AreEqual($"{total} blocks", hud.Q<Label>("inv-search-count").text);
                inventory.Query<Label>().ForEach(label => {
                    StringAssert.DoesNotContain("Esc", label.text, "no key text");
                    StringAssert.DoesNotContain("Drag", label.text, "no how-to text");
                });
                // every button text sits in the middle of its button (Unity's button class is removed, hud-btn centres)
                inventory.Query<Button>().ForEach(button => {
                    Assert.IsTrue(button.ClassListContains("hud-btn"), button.name + " is a HUD button");
                    Assert.AreEqual(TextAnchor.MiddleCenter, button.resolvedStyle.unityTextAlign, button.name + " text centred");
                });

                // the Liquids chip narrows the list; Enter (PutFirstMatch) puts its first block on the hotbar
                document.gameObject.SendMessage("SetTab", 1);
                document.gameObject.SendMessage("SetCategory", (int)VoxelCategory.Liquids);
                yield return null;
                int shown = 0;
                foreach (VisualElement slot in all.contentContainer.Children())
                    if (slot.resolvedStyle.display == DisplayStyle.Flex)
                        shown++;
                Assert.Greater(shown, 0, "liquids shown");
                Assert.Less(shown, total, "the chip filters");
                Assert.AreEqual($"{shown} blocks", hud.Q<Label>("inv-search-count").text);

                // the Light chip shows the voxels of category Light only (the torch, plants and crystals that glow); lava glows but stays a liquid
                document.gameObject.SendMessage("SetCategory", (int)VoxelCategory.Light);
                yield return null;
                int lightVoxels = 0;
                for (ushort id = 1; id < registry.BaseCount; id++)
                    if (registry.EntryOf(id) == id && registry.TryGet(id, out Voxel voxel) && voxel.category == VoxelCategory.Light)
                        lightVoxels++;
                int lightShown = 0;
                foreach (VisualElement slot in all.contentContainer.Children())
                    if (slot.resolvedStyle.display == DisplayStyle.Flex)
                        lightShown++;
                Assert.Greater(lightVoxels, 1, "the torch and other Light blocks");
                Assert.AreEqual(lightVoxels, lightShown, "the Light chip shows every voxel of its category and no other");
                Assert.AreEqual($"{lightVoxels} blocks", hud.Q<Label>("inv-search-count").text, "Light chip");

                document.gameObject.SendMessage("SetCategory", (int)VoxelCategory.Liquids);
                yield return null;
                document.gameObject.SendMessage("PutFirstMatch");
                yield return null;
                string placed = hud.Q<Label>("voxel-name").text;
                Assert.IsNotEmpty(placed, "the selected slot holds the block");
                Assert.AreEqual(hud.Q<Label>("inv-aside-name").text, placed, "the side panel shows it");

                // the side panel: Package, Id, Layer, Collision and Light rows, no button, no backpack or hotbar rows
                Assert.IsNull(hud.Q("inv-put"), "no Put on hotbar button");
                Assert.IsNull(hud.Q("inv-aside-backpack"), "no In backpack row");
                Assert.IsNull(hud.Q("inv-aside-hotbar"), "no On hotbar row");
                string fullId = hud.Q<Label>("inv-aside-id").text;
                Assert.IsTrue(registry.TryGetId(fullId, out ushort placedId), "the Id row is the registry's string id");
                Assert.IsTrue(registry.TryGet(placedId, out Voxel placedVoxel));
                Assert.AreEqual(placed, placedVoxel.name, "the Id row names the shown block");
                Assert.AreEqual(placedVoxel.package.name, hud.Q<Label>("inv-aside-package").text, "Package row");
                Assert.AreEqual(placedVoxel.meshLayer.ToString(), hud.Q<Label>("inv-aside-layer").text, "Layer row");
                Assert.AreEqual(placedVoxel.collision ? "solid" : "none", hud.Q<Label>("inv-aside-collision").text,
                    "Collision row");
                Assert.IsNotEmpty(hud.Q<Label>("inv-aside-light").text, "Light row");
            }
            finally{
                document.gameObject.SendMessage("SetInventory", false);
            }

            yield return null;
            Assert.AreEqual(DisplayStyle.None, inventory.resolvedStyle.display, "the inventory closes");
            Assert.AreEqual(DisplayStyle.Flex, hud.Q("crosshair").resolvedStyle.display, "crosshair back");
            Assert.IsEmpty(_problems, "warnings or errors while the HUD ran");
        }

        /// <summary>
        ///     An empty selected hotbar slot places nothing (review M1): the voxel editor had kept the last block. A
        ///     stone target is built in front of the camera; with the slot empty, holding place leaves the cell before
        ///     it empty, and with stone in the slot the same press places stone there. The cells are restored.
        /// </summary>
        private static Vector3Int Cell(VoxelHit hit){
            return new Vector3Int(hit.Cell.x, hit.Cell.y, hit.Cell.z);
        }

        [UnityTest]
        public IEnumerator EmptyHotbarSlot_PlacesNothing(){
            VisualElement hudRoot = FindHud(out UIDocument document);
            Assert.IsNotNull(hudRoot, "no UIDocument with a \"hud\" element in the scene");
            PlayerInventory inventory = Object.FindFirstObjectByType<PlayerInventory>();
            Assert.IsNotNull(inventory, "PlayerInventory in the scene");
            MonoBehaviour editor = null;
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (behaviour.GetType().Name == "VoxelEditor")
                    editor = behaviour;
            Assert.IsNotNull(editor, "VoxelEditor in the scene");

            // the player (and its editor) turns on once the ground under the spawn is built, then falls onto it
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!editor.isActiveAndEnabled && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(editor.isActiveAndEnabled, "the player did not spawn");
            Camera camera = Camera.main;
            Vector3 last = camera.transform.position;
            int still = 0;
            deadline = Time.realtimeSinceStartup + 10f; // the spawn is under water, where the player may drift
            while (still < 30 && Time.realtimeSinceStartup < deadline){
                yield return null;
                still = (camera.transform.position - last).sqrMagnitude < 1e-6f ? still + 1 : 0;
                last = camera.transform.position;
            }

            BlockInventory blocks = inventory.Blocks;
            int selected = inventory.Selected;
            HeldButton place = (HeldButton)Private(editor, "_place");
            System.Reflection.FieldInfo voxelId = editor.GetType().GetField("voxelId");
            System.Reflection.MethodInfo lookAt = editor.GetType().GetMethod("TryGetLookedAt");
            VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
            Assert.IsTrue(registry.TryGetId("std:Stone", out ushort stone));
            VoxelWorld world = VoxelWorld.Instance;

            // a stone 3.5 m ahead, and nothing the editor targets on the ray before it (water and air stay, so the
            // player does not move); every changed cell is put back. The editor casts from the camera each frame.
            Vector3 eye = camera.transform.position, forward = camera.transform.forward;
            Vector3Int target = Vector3Int.FloorToInt(eye + forward * 3.5f);
            Dictionary<Vector3Int, ushort> saved = new(){ { target, VoxelAt(world, target) } };
            for (float t = 0.8f; t <= 3.5f; t += 0.05f){
                Vector3Int cell = Vector3Int.FloorToInt(eye + forward * t);
                ushort id = VoxelAt(world, cell);
                if (!saved.ContainsKey(cell) && registry.TargetOf(id).Targetable) saved[cell] = id;
            }

            ushort slotBefore = blocks.Get(BlockInventory.Area.Hotbar, selected).Id;
            try{
                foreach (Vector3Int cell in saved.Keys) world.SetVoxel(cell == target ? stone : (ushort)0, cell);
                object[] args = { null };
                deadline = Time.realtimeSinceStartup + 30f;
                while (Time.realtimeSinceStartup < deadline){
                    yield return new WaitForFixedUpdate();
                    if ((bool)lookAt.Invoke(editor, args) && Cell((VoxelHit)args[0]) == target) break;
                }

                Assert.AreEqual(target, Cell((VoxelHit)args[0]), $"the editor looks at the stone (forward {forward})");
                VoxelHit hit = (VoxelHit)args[0];
                Vector3Int cellBefore = Cell(hit) + new Vector3Int(hit.Normal.x, hit.Normal.y, hit.Normal.z);
                ushort original = VoxelAt(world, cellBefore);
                if (!saved.ContainsKey(cellBefore)) saved[cellBefore] = original;

                blocks.Set(BlockInventory.Area.Hotbar, selected, 0);
                Assert.AreEqual(0, (ushort)voxelId.GetValue(editor), "an empty slot selects nothing");
                place.Press();
                for (int i = 0; i < 5; i++) yield return null;
                place.Release();
                Assert.AreEqual(original, VoxelAt(world, cellBefore), "an empty slot placed a block");

                blocks.Set(BlockInventory.Area.Hotbar, selected, stone);
                Assert.AreEqual(stone, (ushort)voxelId.GetValue(editor), "a filled slot selects its block");
                place.Press();
                yield return null;
                place.Release();
                Assert.AreEqual(stone, registry.BaseOf(VoxelAt(world, cellBefore)),
                    "the same press with stone in the slot places stone");
            }
            finally{
                place.Cancel();
                blocks.Set(BlockInventory.Area.Hotbar, selected, slotBefore);
                foreach (KeyValuePair<Vector3Int, ushort> cell in saved) world.SetVoxel(cell.Value, cell.Key);
            }

            Assert.IsEmpty(_problems, "warnings or errors while placing");
        }

        /// <summary>
        ///     The command console opens with the cursor free and the crosshair hidden, shows the commands that fit the
        ///     typed word, completes with Tab and shows the usage; teleport lifts the player by 5 and closes the
        ///     console; setvoxel puts stone into a cell; an error keeps the console open with a red line; closed, the
        ///     newest lines stay. The player and the cell are put back.
        /// </summary>
        [UnityTest]
        public IEnumerator Console_CompletesTeleportsAndSetsAVoxel(){
            VisualElement hud = FindHud(out UIDocument document);
            Assert.IsNotNull(hud, "no UIDocument with a \"hud\" element in the scene");
            MonoBehaviour editor = null, player = null;
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None)){
                if (behaviour.GetType().Name == "VoxelEditor") editor = behaviour;
                if (behaviour.GetType().Name == "PlayerManager") player = behaviour;
            }

            Assert.IsNotNull(editor, "VoxelEditor in the scene");
            Assert.IsNotNull(player, "PlayerManager in the scene");
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!editor.isActiveAndEnabled && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(editor.isActiveAndEnabled, "the player did not spawn");

            VisualElement bar = hud.Q("con-bar"), hint = hud.Q("con-hint");
            TextField field = hud.Q<TextField>("con-field");
            Assert.IsNotNull(field, "console line");
            Assert.AreEqual(DisplayStyle.None, bar.resolvedStyle.display, "the console starts closed");

            VoxelWorld world = VoxelWorld.Instance;
            Assert.IsTrue(DataImporter.Instance.VoxelRegistry.TryGetId("std:Stone", out ushort stone));
            Vector3Int cell = Vector3Int.FloorToInt(player.transform.position) + new Vector3Int(2, 4, 0);
            ushort original = VoxelAt(world, cell);
            Vector3 start = player.transform.position;
            bool moved = false;
            try{
                document.gameObject.SendMessage("SetConsole", true);
                yield return null;
                yield return null; // the line takes the focus a frame later
                Assert.AreEqual(DisplayStyle.Flex, bar.resolvedStyle.display, "the console opens");
                Assert.AreEqual(CursorLockMode.None, UnityEngine.Cursor.lockState, "the cursor is free");
                Assert.AreEqual(DisplayStyle.None, hud.Q("crosshair").resolvedStyle.display, "crosshair hidden");
                Assert.IsFalse(editor.enabled, "no block editing while typing");

                // an empty line has no hint; typing shows the rest of the name in grey and the usage under the line;
                // Tab puts it in, then <x> is marked and "~ ~ ~" is the grey text
                Label ghost = hud.Q<Label>("con-ghost-rest");
                Assert.AreEqual(Visibility.Hidden, hint.resolvedStyle.visibility, "no hint on an empty line");
                field.value = "tele";
                yield return null;
                Assert.AreEqual(Visibility.Visible, hint.resolvedStyle.visibility, "hint shown");
                Assert.AreEqual("port", ghost.text, "the rest of the name in grey");
                CollectionAssert.AreEqual(new[]{ "teleport", "<x>", "<y>", "<z>" }, LabelTexts(hud.Q("con-usage")));
                StringAssert.Contains("Moves the player to x y z.", hud.Q<Label>("con-about").text);
                document.gameObject.SendMessage("ConsoleTab");
                yield return null;
                Assert.AreEqual("teleport ", field.value);
                CollectionAssert.AreEqual(new[]{ "teleport", "<x>", "<y>", "<z>" }, LabelTexts(hud.Q("con-usage")));
                Assert.IsTrue(hud.Q("con-usage")[1].ClassListContains("con__word--on"), "<x> is being typed");
                Assert.AreEqual("~ ~ ~", ghost.text);
                field.value = "tleport";
                yield return null;
                Assert.AreEqual("Unknown command 'tleport'.", hud.Q<Label>("con-about").text);
                Assert.AreEqual(DisplayStyle.None, ghost.parent.resolvedStyle.display, "no grey text");

                // "~" is where the player is now; the spawn is under water, where it may still drift
                Vector3 before = player.transform.position;
                document.gameObject.SendMessage("SubmitConsole", "tp ~ ~5 ~");
                moved = true;
                Vector3 lifted = player.transform.position - before;
                Assert.AreEqual(5f, lifted.y, 1e-3f, "teleport lifts the player by 5");
                Assert.AreEqual(0f, new Vector2(lifted.x, lifted.z).magnitude, 1e-3f, "x and z stay");
                yield return null;
                Assert.AreEqual(DisplayStyle.None, bar.resolvedStyle.display, "a command that ran closes the console");
                StringAssert.StartsWith("Teleported to ", LastShownLine(hud).text, "the output stays");

                document.gameObject.SendMessage("SetConsole", true);
                document.gameObject.SendMessage("SubmitConsole", "tp ~ ~-5 ~");
                moved = false;
                document.gameObject.SendMessage("SetConsole", true);
                document.gameObject.SendMessage("SubmitConsole", $"setvoxel {cell.x} {cell.y} {cell.z} std:Stone");
                Assert.AreEqual(stone, VoxelAt(world, cell), "setvoxel puts stone");
                StringAssert.StartsWith("Set std:Stone at ", LastShownLine(hud).text);

                document.gameObject.SendMessage("SetConsole", true);
                field.value = "setvoxel 0 999 0 std:Stone"; // Enter runs what the line holds
                document.gameObject.SendMessage("SubmitConsole", field.value);
                yield return null;
                Assert.AreEqual(DisplayStyle.Flex, bar.resolvedStyle.display, "an error keeps the console open");
                Assert.AreEqual("setvoxel 0 999 0 std:Stone", field.value, "the line stays to be fixed");
                Label error = LastShownLine(hud);
                Assert.AreEqual("y 999 is outside the world (0 to 511).", error.text);
                Assert.IsTrue(error.ClassListContains("con__line--error"), "the error line is marked");

                // a failed chain keeps only what did not run; an empty last part has no hint
                field.value = "where; setvoxel 0 999 0 std:Stone";
                document.gameObject.SendMessage("SubmitConsole", field.value);
                yield return null;
                Assert.AreEqual("setvoxel 0 999 0 std:Stone", field.value, "where ran and is not run again");
                Assert.AreEqual("(2/2) y 999 is outside the world (0 to 511).", LastShownLine(hud).text);
                field.value = "where; ";
                yield return null;
                Assert.AreEqual(Visibility.Hidden, hint.resolvedStyle.visibility, "no hint after '; '");
                Assert.AreEqual(DisplayStyle.None, ghost.parent.resolvedStyle.display, "no grey text after '; '");
                field.value = "setvoxel 0 999 0 std:Stone";
                document.gameObject.SendMessage("SubmitConsole", field.value);
            }
            finally{
                document.gameObject.SendMessage("SetConsole", false);
                if (moved) player.transform.position = start;
                world.SetVoxel(original, cell);
            }

            yield return null;
            Assert.AreEqual(DisplayStyle.None, bar.resolvedStyle.display, "the console closes");
            Assert.AreEqual(DisplayStyle.None, hint.resolvedStyle.display, "hint hidden");
            Assert.AreEqual(DisplayStyle.Flex, hud.Q("crosshair").resolvedStyle.display, "crosshair back");
            Assert.AreEqual("y 999 is outside the world (0 to 511).", LastShownLine(hud).text,
                "the newest lines stay a while after closing");

            // help prints more lines than fit; the open console scrolls back through them and down again
            VisualElement track = hud.Q("con-track");
            document.gameObject.SendMessage("SetConsole", true);
            try{
                document.gameObject.SendMessage("SubmitConsole", "help");
                document.gameObject.SendMessage("SetConsole", true);
                string newest = LastShownLine(hud).text;
                Assert.AreEqual(DisplayStyle.Flex, track.style.display.value, "the track shows there is more");
                document.gameObject.SendMessage("ScrollConsole", 3);
                Assert.AreNotEqual(newest, LastShownLine(hud).text, "scrolled up to older lines");
                document.gameObject.SendMessage("ScrollConsole", -1000);
                Assert.AreEqual(newest, LastShownLine(hud).text, "back down at the newest line");
            }
            finally{
                document.gameObject.SendMessage("SetConsole", false);
            }

            Assert.AreEqual(DisplayStyle.None, track.style.display.value, "no track while closed");
            Assert.IsEmpty(_problems, "warnings or errors while the console ran");
        }

        /// <summary>
        ///     A console fill of 125 blocks (more than <see cref="ChunkManager.BulkEditLightThreshold" />) goes the bulk
        ///     path: every cell gets the voxel, the chunk is lit again, and undo puts every cell back; nothing logs a
        ///     warning or an error. The cells are put back in any case.
        /// </summary>
        [UnityTest]
        public IEnumerator Console_FillAndUndo_RelightTheChunk(){
            VisualElement hud = FindHud(out UIDocument document);
            Assert.IsNotNull(hud, "no UIDocument with a \"hud\" element in the scene");
            MonoBehaviour editor = null, player = null;
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None)){
                if (behaviour.GetType().Name == "VoxelEditor") editor = behaviour;
                if (behaviour.GetType().Name == "PlayerManager") player = behaviour;
            }

            Assert.IsNotNull(editor, "VoxelEditor in the scene");
            Assert.IsNotNull(player, "PlayerManager in the scene");
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!editor.isActiveAndEnabled && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(editor.isActiveAndEnabled, "the player did not spawn");

            VoxelWorld world = VoxelWorld.Instance;
            Assert.IsTrue(DataImporter.Instance.VoxelRegistry.TryGetId("std:Stone", out ushort stone));
            Vector3Int min = Vector3Int.FloorToInt(player.transform.position) + new Vector3Int(2, 4, 2), max = min + new Vector3Int(4, 4, 4);
            List<(int3 position, ushort id)> originals = new();
            for (int y = min.y; y <= max.y; y++)
            for (int z = min.z; z <= max.z; z++)
            for (int x = min.x; x <= max.x; x++)
                originals.Add((new int3(x, y, z), world.GetVoxel(new int3(x, y, z))));
            Assert.Greater(originals.Count, ChunkManager.BulkEditLightThreshold, "a bulk edit");
            int3 probe = new(min.x, max.y + 1, min.z);
            bool restored = false;
            try{
                document.gameObject.SendMessage("SetConsole", true);
                document.gameObject.SendMessage("SubmitConsole", $"fill {min.x} {min.y} {min.z} {max.x} {max.y} {max.z} std:Stone");
                foreach ((int3 position, ushort _) in originals) Assert.AreEqual(stone, world.GetVoxel(position), $"stone at {position}");
                StringAssert.StartsWith("Filled ", LastShownLine(hud).text);

                deadline = Time.realtimeSinceStartup + 20f;
                while (!world.TryGetLight(probe, out _) && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsTrue(world.TryGetLight(probe, out _), "the chunk is lit again after the fill");

                document.gameObject.SendMessage("SetConsole", true);
                document.gameObject.SendMessage("SubmitConsole", "undo");
                restored = true;
                foreach ((int3 position, ushort id) in originals) Assert.AreEqual(id, world.GetVoxel(position), $"undo puts back {position}");
                StringAssert.StartsWith("Undid fill ", LastShownLine(hud).text);

                deadline = Time.realtimeSinceStartup + 20f;
                while (!world.TryGetLight(probe, out _) && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsTrue(world.TryGetLight(probe, out _), "the chunk is lit again after the undo");
            }
            finally{
                document.gameObject.SendMessage("SetConsole", false);
                if (!restored) world.SetVoxels(originals);
            }

            yield return null;
            Assert.IsEmpty(_problems, "warnings or errors while the fill ran");
        }

        /// <summary>
        ///     "fill chunk x z std:air" two chunks east of the player empties the whole chunk column over several frames,
        ///     the chunk is lit again, and undo (over several frames too) puts every cell back; nothing logs a warning or
        ///     an error. The cells are put back in any case.
        /// </summary>
        [UnityTest]
        public IEnumerator Console_FillChunk_RunsOverFrames_UndoPutsItBack(){
            VisualElement hud = FindHud(out UIDocument document);
            Assert.IsNotNull(hud, "no UIDocument with a \"hud\" element in the scene");
            MonoBehaviour editor = null, player = null;
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None)){
                if (behaviour.GetType().Name == "VoxelEditor") editor = behaviour;
                if (behaviour.GetType().Name == "PlayerManager") player = behaviour;
            }

            Assert.IsNotNull(editor, "VoxelEditor in the scene");
            Assert.IsNotNull(player, "PlayerManager in the scene");
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!editor.isActiveAndEnabled && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(editor.isActiveAndEnabled, "the player did not spawn");

            VoxelWorld world = VoxelWorld.Instance;
            Vector3Int feet = Vector3Int.FloorToInt(player.transform.position);
            int2 chunk = VoxelUtils.GetChunkCoords(feet) + new int2(2, 0);
            int3 origin = new(chunk.x * VoxelConstants.ChunkWidth, 0, chunk.y * VoxelConstants.ChunkDepth);
            Assert.IsTrue(world.IsChunkLoaded(origin), "the chunk two east of the player is loaded");
            List<(int3 position, ushort id)> originals = new();
            for (int x = 0; x < VoxelConstants.ChunkWidth; x++)
            for (int z = 0; z < VoxelConstants.ChunkDepth; z++)
            for (int y = 0; y < VoxelConstants.ChunkHeight; y++){
                int3 cell = origin + new int3(x, y, z);
                ushort id = world.GetVoxel(cell);
                if (id != 0) originals.Add((cell, id));
            }

            Assert.Greater(originals.Count, VoxelEditTask.ImmediateCells, "the undo runs over several frames too");
            int3 probe = origin + new int3(16, 200, 16);
            bool restored = false;
            try{
                document.gameObject.SendMessage("SetConsole", true);
                System.Diagnostics.Stopwatch submit = System.Diagnostics.Stopwatch.StartNew();
                document.gameObject.SendMessage("SubmitConsole", $"fill chunk {origin.x + 5} {origin.z + 5} std:air");
                double submitMs = submit.Elapsed.TotalMilliseconds;
                StringAssert.StartsWith("Filling 524288 blocks", LastShownLine(hud).text);
                int frames = 0;
                float started = Time.realtimeSinceStartup, slowest = 0f;
                yield return null; // the frame of the submit (and of the reads above) is timed on its own
                deadline = Time.realtimeSinceStartup + 60f;
                while (!LastShownLine(hud).text.StartsWith("Filled ") && Time.realtimeSinceStartup < deadline){
                    frames++;
                    yield return null;
                    slowest = Mathf.Max(slowest, Time.unscaledDeltaTime);
                }

                Assert.AreEqual($"Filled {originals.Count} blocks with std:air (chunk {chunk.x} {chunk.y}, {origin.x} 0 {origin.z} to " +
                                $"{origin.x + 31} 511 {origin.z + 31}).", LastShownLine(hud).text);
                TestContext.WriteLine($"fill chunk: submit {submitMs:F1} ms, then {frames} frames, {Time.realtimeSinceStartup - started:F2} s, slowest frame {slowest * 1000f:F1} ms");
                foreach ((int3 position, ushort _) in originals) Assert.AreEqual(0, world.GetVoxel(position), $"air at {position}");

                deadline = Time.realtimeSinceStartup + 20f;
                while (!world.TryGetLight(probe, out _) && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsTrue(world.TryGetLight(probe, out _), "the chunk is lit again after the fill");

                document.gameObject.SendMessage("SetConsole", true);
                submit.Restart();
                document.gameObject.SendMessage("SubmitConsole", "undo");
                submitMs = submit.Elapsed.TotalMilliseconds;
                restored = true;
                StringAssert.StartsWith("Undoing fill ", LastShownLine(hud).text);
                frames = 0;
                started = Time.realtimeSinceStartup;
                slowest = 0f;
                yield return null;
                deadline = Time.realtimeSinceStartup + 60f;
                while (!LastShownLine(hud).text.StartsWith("Undid fill ") && Time.realtimeSinceStartup < deadline){
                    frames++;
                    yield return null;
                    slowest = Mathf.Max(slowest, Time.unscaledDeltaTime);
                }

                TestContext.WriteLine($"undo: submit {submitMs:F1} ms, then {frames} frames, {Time.realtimeSinceStartup - started:F2} s, slowest frame {slowest * 1000f:F1} ms");
                StringAssert.StartsWith($"Undid fill ({originals.Count} blocks", LastShownLine(hud).text);
                foreach ((int3 position, ushort id) in originals) Assert.AreEqual(id, world.GetVoxel(position), $"undo puts back {position}");

                deadline = Time.realtimeSinceStartup + 20f;
                while (!world.TryGetLight(probe, out _) && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsTrue(world.TryGetLight(probe, out _), "the chunk is lit again after the undo");
            }
            finally{
                document.gameObject.SendMessage("SetConsole", false);
                if (!restored) world.SetVoxels(originals);
            }

            yield return null;
            Assert.IsEmpty(_problems, "warnings or errors while the fill ran");
        }

        private static List<string> LabelTexts(VisualElement parent){
            List<string> texts = new();
            foreach (VisualElement child in parent.Children())
                if (child is Label label)
                    texts.Add(label.text);
            return texts;
        }

        /// <summary>The lowest output line of the console that is shown.</summary>
        private static Label LastShownLine(VisualElement hud){
            Label last = null;
            foreach (VisualElement child in hud.Q("con-log").Children())
                if (child is Label label && child.style.display == DisplayStyle.Flex) // set at once, resolved a frame later
                    last = label;
            Assert.IsNotNull(last, "a console line is shown");
            return last;
        }

        private static ushort VoxelAt(VoxelWorld world, Vector3Int cell){
            return world.GetVoxel(new int3(cell.x, cell.y, cell.z));
        }

        private const System.Reflection.BindingFlags Instance =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

        private static object Private(Component component, string field){
            System.Reflection.FieldInfo info = component.GetType().GetField(field, Instance);
            Assert.IsNotNull(info, $"{component.GetType().Name}.{field}");
            return info.GetValue(component);
        }

        private static List<string> Texts(VisualElement tiles){
            List<string> texts = new();
            foreach (VisualElement tile in tiles.Children()) texts.Add(((Button)tile).text);
            return texts;
        }

        /// <summary>
        ///     The settings card stays on screen on 4:3 and 5:4 windows. The HUD scales with the screen at a 1920x1080
        ///     reference with match 0.5, so a window of aspect a is sqrt(a * 1920 * 1080) logical pixels wide (4:3
        ///     about 1663); the menu is sized to that. The card ends on screen, every tile ends inside the card, and
        ///     the video rows keep one line.
        /// </summary>
        private static IEnumerator SettingsCardFitsNarrowScreens(VisualElement card, VisualElement menu){
            try{
                foreach (float aspect in new[]{ 4f / 3f, 5f / 4f }){
                    float width = Mathf.Sqrt(aspect * 1920f * 1080f);
                    menu.style.width = width;
                    menu.style.height = width / aspect;
                    yield return null;
                    string at = $"at aspect {aspect:0.00} ({width:0} px)";
                    Assert.AreEqual(width, menu.layout.width, 0.5f, "the menu took the narrow width");
                    Assert.LessOrEqual(card.worldBound.xMax, menu.worldBound.xMax + 0.5f, $"the card ends on screen {at}");
                    float inner = card.worldBound.xMax - card.resolvedStyle.borderRightWidth -
                                  card.resolvedStyle.paddingRight;
                    card.Query<Button>(className: "t").ForEach(tile =>
                        Assert.LessOrEqual(tile.worldBound.xMax, inner + 0.5f, $"tile '{tile.text}' inside the card {at}"));
                    foreach (string name in new[]{ "menu-texture-filter", "menu-anti-aliasing" })
                    foreach (VisualElement tile in card.Q(name).Children())
                        Assert.AreEqual(0f, tile.layout.y, 0.5f, $"{name} keeps one line {at}");
                }
            }
            finally{
                menu.style.width = StyleKeyword.Null;
                menu.style.height = StyleKeyword.Null;
            }
        }

        /// <summary>
        ///     Presses the video tiles as the player does: Pixel and Sharp switch the voxel textures (the anisotropic
        ///     level stays the asset's), FXAA and SMAA the camera's anti-aliasing. Ends on the shipped Sharp and SMAA
        ///     with MSAA off. The tiles save to PlayerPrefs, so the player's saved values are put back afterwards.
        /// </summary>
        private static IEnumerator PressVideoTiles(VisualElement textureRow, VisualElement aaRow){
            string[] keys = { "settings.textureFilter", "settings.antiAliasing" };
            int?[] saved = new int?[keys.Length];
            for (int i = 0; i < keys.Length; i++)
                saved[i] = PlayerPrefs.HasKey(keys[i]) ? PlayerPrefs.GetInt(keys[i]) : null;
            VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
            VoxelTextureFilter shipped = VoxelWorld.Instance.Settings.Renderer.textureFilter;
            Camera cam = Camera.main;
            Assert.IsNotNull(cam, "the main camera");
            UniversalAdditionalCameraData data = cam.GetComponent<UniversalAdditionalCameraData>();
            Assert.IsNotNull(data, "the main camera's URP data");
            try{
                Press(TileOf(textureRow, "Pixel"));
                yield return null;
                Assert.AreEqual(VoxelTextureFilterMode.Point, registry.TextureFilter.mode, "Pixel");
                CollectionAssert.AreEqual(new[]{ "Pixel" }, LitTexts(textureRow));
                Press(TileOf(textureRow, "Sharp"));
                yield return null;
                Assert.AreEqual(shipped, registry.TextureFilter, "Sharp with the asset's anisotropic level");

                Press(TileOf(aaRow, "FXAA"));
                yield return null;
                Assert.AreEqual(AntialiasingMode.FastApproximateAntialiasing, data.antialiasing, "FXAA");
                CollectionAssert.AreEqual(new[]{ "FXAA" }, LitTexts(aaRow));
                Press(TileOf(aaRow, "SMAA"));
                yield return null;
                Assert.AreEqual(AntialiasingMode.SubpixelMorphologicalAntiAliasing, data.antialiasing, "SMAA");
                Assert.AreEqual(AntialiasingQuality.High, data.antialiasingQuality);
                CollectionAssert.AreEqual(new[]{ "SMAA" }, LitTexts(aaRow));
                Assert.IsFalse(cam.allowMSAA, "no MSAA on the camera");
                Assert.IsTrue(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset &&
                              asset.msaaSampleCount == 1, "the render pipeline asset keeps MSAA off");
            }
            finally{
                for (int i = 0; i < keys.Length; i++)
                    if (saved[i] is{ } value) PlayerPrefs.SetInt(keys[i], value);
                    else PlayerPrefs.DeleteKey(keys[i]);
                PlayerPrefs.Save();
                DataImporter.RequestedTextureFilterMode = null;
                registry.SetTextureFilter(shipped);
            }
        }

        private static Button TileOf(VisualElement tiles, string text){
            foreach (VisualElement tile in tiles.Children())
                if (tile is Button button && button.text == text)
                    return button;
            Assert.Fail($"no tile '{text}'");
            return null;
        }

        /// <summary>Presses a button as the submit key or the gamepad does.</summary>
        private static void Press(Button button){
            using NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        /// <summary>Opens a field of the settings, reads its list with the badges, and closes it with the menu key.</summary>
        private static List<string> Listed(UIDocument document, string row){
            VisualElement hud = document.rootVisualElement.Q("hud");
            Press(hud.Q(row).Q<Button>());
            List<string> texts = new();
            foreach (VisualElement entry in hud.Q<ScrollView>("choice-list").Children()){
                string text = ((Button)entry).text;
                entry.Query<Label>(className: "badge").ForEach(badge => text += " " + badge.text);
                texts.Add(text);
            }

            document.gameObject.SendMessage("MenuBack");
            return texts;
        }

        /// <summary>The texts of the picked tiles of a row (class t--on).</summary>
        private static List<string> LitTexts(VisualElement tiles){
            List<string> texts = new();
            foreach (VisualElement tile in tiles.Children())
                if (tile.ClassListContains("t--on"))
                    texts.Add(((Button)tile).text);
            return texts;
        }

        /// <summary>Shows the F3 panels (hidden at start) by message, as the panels key does, and checks them.</summary>
        private static IEnumerator ShowPanels(VisualElement hud){
            FindHud(out UIDocument document);
            document.gameObject.SendMessage("SetDebugPanels", true);
            yield return null;
            Assert.AreEqual(DisplayStyle.Flex, hud.Q("debug-left").resolvedStyle.display, "left panels shown");
            Assert.AreEqual(DisplayStyle.Flex, hud.Q("debug-right").resolvedStyle.display, "right panels shown");
        }

        private static VisualElement FindHud(){
            return FindHud(out _);
        }

        private static VisualElement FindHud(out UIDocument hudDocument){
            foreach (UIDocument document in Object.FindObjectsByType<UIDocument>(FindObjectsSortMode.None)){
                VisualElement hud = document.rootVisualElement?.Q("hud");
                if (hud == null) continue;
                hudDocument = document;
                return hud;
            }

            hudDocument = null;
            return null;
        }
    }
}
