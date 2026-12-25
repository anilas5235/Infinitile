using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Engine.Scripts.Commands;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The game's own block editor with every plant and loose piece of the inventory, high over the ground: the camera
    ///     looks at a block that holds it, a press of the place button puts exactly one there, the crosshair then finds it,
    ///     and a click of the break button takes it and only it. What may stand where is tested without the game in
    ///     PlaceablePlantTests.
    /// </summary>
    public class PlantPlacingTests{
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private MonoBehaviour _editor;
        private VoxelRegistry _registry;
        private VoxelWorld _world;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        private object Get(string field){
            return _editor.GetType().GetField(field, Fields)!.GetValue(_editor);
        }

        private void Put(string field, object value){
            FieldInfo info = _editor.GetType().GetField(field, Fields);
            Assert.IsNotNull(info, "VoxelEditor." + field);
            info.SetValue(_editor, value);
        }

        private ushort Id(string name){
            return _registry.GetIdOrThrow("std:" + name);
        }

        private string NameAt(int3 cell){
            return _registry.TryGet(_world.GetVoxel(cell), out Voxel voxel) ? voxel.name : "";
        }

        private void Set(int3 cell, ushort id){
            _world.SetVoxel(id, new Vector3Int(cell.x, cell.y, cell.z));
        }

        /// <summary>Puts the eye at a point and turns it to another through the console's pose command.</summary>
        private static void Look(float3 eye, float3 at){
            float3 d = math.normalize(at - eye);
            float yaw = math.degrees(math.atan2(d.x, d.z)), pitch = -math.degrees(math.asin(d.y));
            string line = string.Format(CultureInfo.InvariantCulture, "pose {0:F3} {1:F3} {2:F3} {3:F3} {4:F3}", eye.x, eye.y, eye.z, yaw, pitch);
            Assert.IsTrue(CommandConsole.Active.Submit(line), CommandConsole.Active.Lines[^1].Text);
        }

        private bool LooksAt(int3 cell){
            object[] hit = { null };
            return (bool)_editor.GetType().GetMethod("TryGetLookedAt")!.Invoke(_editor, hit) && ((VoxelHit)hit[0]).Cell.Equals(cell);
        }

        private IEnumerator Press(string button, int steps){
            Put("_placedInPress", false);
            Put("_brokeInPress", false);
            Put(button, true);
            for (int i = 0; i < steps; i++) yield return new WaitForFixedUpdate();
            Put(button, false);
        }

        private static string BlockFor(VoxelHolder on){
            return (on & VoxelHolder.Soil) != 0 ? "Dirt" : (on & VoxelHolder.Sand) != 0 ? "Sand" : (on & VoxelHolder.Rock) != 0 ? "Stone" : "LogOak";
        }

        [UnityTest]
        public IEnumerator EveryPlant_IsPlacedPickedAndBrokenByHand(){
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (behaviour.GetType().Name == "VoxelEditor") _editor = behaviour;
            Assert.IsNotNull(_editor, "VoxelEditor in the scene");
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!_editor.isActiveAndEnabled && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(_editor.isActiveAndEnabled, "the player did not spawn");
            _world = VoxelWorld.Instance;
            _registry = DataImporter.Instance.VoxelRegistry;

            CommandConsole console = CommandConsole.Active;
            Vector3 start = Camera.main!.transform.position;
            // In the open air above every tree and peak
            int3 block = new((int)math.floor(start.x), 400, (int)math.floor(start.z));
            ushort water = Id("Water"), selected = (ushort)Get("voxelId");
            List<string> wrong = new();
            int tested = 0;
            try{
                Assert.IsTrue(console.Submit("mode spectator"));
                yield return new WaitForFixedUpdate();
                for (ushort id = 1; id < _registry.BaseCount; id++){
                    VoxelPlantTable plants = _registry.Plants;
                    VoxelSupport support = plants.SupportOf(id);
                    if (_registry.EntryOf(id) != id || support == VoxelSupport.None) continue;
                    _registry.TryGet(id, out Voxel plant);
                    tested++;
                    bool liquid = support == VoxelSupport.Liquid;
                    int3 face = support switch{ VoxelSupport.Ceiling => new int3(0, -1, 0), VoxelSupport.Wall => new int3(0, 0, -1), _ => new int3(0, 1, 0) };
                    int3 cell = block + face;
                    ushort holder = liquid ? water : Id(BlockFor(plants.HoldsOn(id))), empty = plant.onlyInLiquid ? water : (ushort)0;
                    Set(block, holder);
                    Set(cell, empty);
                    Put("voxelId", id);

                    // From in front of the face, a little from the side
                    float3 middle = (float3)block + 0.5f + (float3)face * 0.5f, eye = middle + (float3)face * 1.7f + new float3(0.4f, 0.3f, -0.9f);
                    Look(eye, middle);
                    yield return new WaitForFixedUpdate();
                    yield return null;
                    if (!liquid && !LooksAt(block)) wrong.Add($"{plant.name}: the crosshair misses the {NameAt(block)} it is placed on");
                    yield return Press("place", 5);
                    if (_registry.EntryOf(_world.GetVoxel(cell)) != id){
                        wrong.Add($"{plant.name}: not placed on {NameAt(block)}, there is '{NameAt(cell)}'");
                    }
                    else{
                        if (_world.GetVoxel(cell + face) != 0) wrong.Add($"{plant.name}: one press placed two");
                        VoxelTarget target = _registry.TargetOf(_world.GetVoxel(cell));
                        Look(eye, cell + VoxelRaycast.PlantOffset(cell.x, cell.z, target.Offset) + (target.Min + target.Max) * 0.5f);
                        yield return new WaitForFixedUpdate();
                        yield return null;
                        if (!LooksAt(cell)) wrong.Add($"{plant.name}: the crosshair does not find it");
                        yield return Press("destruct", 5);
                        if (_world.GetVoxel(cell) != empty) wrong.Add($"{plant.name}: a click leaves '{NameAt(cell)}'");
                        if (_world.GetVoxel(block) != holder) wrong.Add($"{plant.name}: a click took the block behind it too");
                    }

                    Set(cell, 0);
                    Set(block, 0);
                }

                // A held button adds one piece to a column, the next press the next one
                Set(block, Id("Stone"));
                Put("voxelId", Id("PointedDripstone"));
                float3 top = (float3)block + new float3(0.5f, 1f, 0.5f);
                Look(top + new float3(0.4f, 1.7f, -0.9f), top);
                yield return new WaitForFixedUpdate();
                yield return null;
                for (int pieces = 1; pieces <= 2; pieces++){
                    yield return Press("place", 30);
                    int found = 0;
                    while (_world.GetVoxel(block + new int3(0, found + 1, 0)) != 0) found++;
                    if (found != pieces) wrong.Add($"{pieces} held presses give {found} pieces of dripstone");
                }

                for (int y = 0; y <= 3; y++) Set(block + new int3(0, y, 0), 0);

                // A click takes the first of a row, a held button goes on after its pause
                for (int z = 0; z < 4; z++) Set(block + new int3(0, 0, z), Id("Stone"));
                Look((float3)block + new float3(0.5f, 0.5f, -1f), (float3)block + 0.5f);
                yield return new WaitForFixedUpdate();
                yield return null;
                yield return Press("destruct", 5);
                if (NameAt(block) == "Stone" || NameAt(block + new int3(0, 0, 1)) != "Stone") wrong.Add("a click does not break exactly one block");
                yield return Press("destruct", 30);
                if (NameAt(block + new int3(0, 0, 2)) == "Stone") wrong.Add("a held button does not go on");
                for (int z = 0; z < 4; z++) Set(block + new int3(0, 0, z), 0);
            }
            finally{
                Put("place", false);
                Put("destruct", false);
                Put("voxelId", selected);
                for (int y = -3; y <= 3; y++) Set(block + new int3(0, y, 0), 0);
                console.Submit(string.Format(CultureInfo.InvariantCulture, "pose {0:F3} {1:F3} {2:F3}", start.x, start.y, start.z));
                console.Submit("mode walk");
            }

            Assert.Greater(tested, 50, "the plants of the inventory");
            Assert.IsEmpty(wrong, $"{wrong.Count} wrong of {tested} plants:\n" + string.Join("\n", wrong));
        }
    }
}
