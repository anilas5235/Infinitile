using System.Collections;
using System.Globalization;
using System.Reflection;
using Engine.Scripts.Commands;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     From the real button to the voxel: what a click and a held button break and place in the game's world, high over
    ///     the ground. The buttons are those of <see cref="PlayerButtonRig" />, whose player has a block editor of its own
    ///     and looks through the game's camera. Every frame has a fixed length, so the counts are exact; the pace alone is
    ///     tested in HeldButtonTests.
    /// </summary>
    public class BreakPlacePaceTests{
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const int Row = 5;

        private PlayerButtonRig _rig;
        private MonoBehaviour _editor;
        private PlayerInput _gameInput;
        private VoxelWorld _world;
        private int3 _block;
        private Vector3 _start;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            MonoBehaviour game = null;
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (behaviour.GetType().Name == "VoxelEditor") game = behaviour;
            Assert.IsNotNull(game, "VoxelEditor in the scene");
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!game.isActiveAndEnabled && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(game.isActiveAndEnabled, "the player did not spawn");

            // A mouse moved over the Editor would turn the shared camera, a click would edit the row
            _gameInput = game.GetComponent<PlayerInput>();
            _gameInput.DeactivateInput();
            _world = VoxelWorld.Instance;
            _start = Camera.main!.transform.position;
            _block = new int3((int)math.floor(_start.x), 400, (int)math.floor(_start.z));
            Assert.IsTrue(CommandConsole.Active.Submit("mode spectator"));
            _rig = new PlayerButtonRig(rig => _editor = rig.AddGameComponent("Player.VoxelEditor"));
            Select("Stone");
            Clear();
            // In front of the row, looking along it
            Look(new float3(0.5f, 0.5f, -0.8f), new float3(0.5f, 0.5f, 0.5f));
            yield return null;
        }

        [TearDown]
        public void TearDown(){
            Time.captureDeltaTime = 0f;
            _rig?.Dispose();
            _rig = null;
            if (_gameInput) _gameInput.ActivateInput();
            if (!_world) return;
            Clear();
            CommandConsole.Active.Submit(string.Format(CultureInfo.InvariantCulture, "pose {0:F3} {1:F3} {2:F3}", _start.x, _start.y, _start.z));
            CommandConsole.Active.Submit("mode walk");
        }

        private static ushort Id(string name){
            return DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);
        }

        private void Set(int z, ushort id){
            _world.SetVoxel(id, new Vector3Int(_block.x, _block.y, _block.z + z));
        }

        private ushort At(int z){
            return _world.GetVoxel(_block + new int3(0, 0, z));
        }

        private void Clear(){
            for (int z = -1; z <= Row; z++) Set(z, 0);
        }

        private void FillRow(){
            for (int z = 0; z < Row; z++) Set(z, Id("Stone"));
        }

        private int Filled(){
            int filled = 0;
            for (int z = 0; z < Row; z++)
                if (At(z) != 0) filled++;
            return filled;
        }

        private void Select(string voxel){
            _editor.GetType().GetField("voxelId", Fields)!.SetValue(_editor, Id(voxel));
        }

        /// <summary>Puts the eye at a point and turns it to another, both seen from the first block of the row.</summary>
        private void Look(float3 eye, float3 at){
            float3 d = math.normalize(at - eye), from = _block + eye;
            string line = string.Format(CultureInfo.InvariantCulture, "pose {0:F3} {1:F3} {2:F3} {3:F3} {4:F3}", from.x, from.y, from.z,
                math.degrees(math.atan2(d.x, d.z)), -math.degrees(math.asin(d.y)));
            Assert.IsTrue(CommandConsole.Active.Submit(line), CommandConsole.Active.Lines[^1].Text);
        }

        /// <summary>Lets some game time pass in frames of one length. Ends after the last frame's updates.</summary>
        private static IEnumerator Frames(float seconds, int framesPerSecond){
            Time.captureDeltaTime = 1f / framesPerSecond;
            for (int i = 0; i < Mathf.RoundToInt(seconds * framesPerSecond); i++) yield return null;
        }

        [UnityTest]
        public IEnumerator Click_BreaksAndPlacesExactlyOne(){
            FillRow();
            yield return Frames(0.1f, 60);
            // Twice as long as most clicks
            _rig.Press(PlayerButtonTestState.Attack);
            yield return Frames(0.2f, 60);
            _rig.Release(PlayerButtonTestState.Attack);
            yield return Frames(0.5f, 60);
            Assert.AreEqual(Row - 1, Filled(), "a click breaks one block");
            Assert.AreEqual(0, At(0), "the one in front");

            // Between two frames: no frame sees the button down
            _rig.Press(PlayerButtonTestState.Attack);
            _rig.Release(PlayerButtonTestState.Attack);
            yield return Frames(0.5f, 60);
            Assert.AreEqual(Row - 2, Filled(), "a very short click breaks one block");

            _rig.Press(PlayerButtonTestState.Place);
            yield return Frames(0.15f, 60);
            _rig.Release(PlayerButtonTestState.Place);
            yield return Frames(0.5f, 60);
            Assert.AreEqual(Row - 1, Filled(), "a click places one block");

            _rig.Press(PlayerButtonTestState.Place);
            _rig.Release(PlayerButtonTestState.Place);
            yield return Frames(0.5f, 60);
            Assert.AreEqual(Row, Filled(), "a very short click places one block");
        }

        [UnityTest]
        public IEnumerator Held_BreaksAfter250MillisecondsThenEvery150_AtEveryFrameRate([Values(20, 60, 144)] int framesPerSecond){
            FillRow();
            yield return Frames(0.1f, framesPerSecond);
            _rig.Press(PlayerButtonTestState.Attack);
            yield return Frames(0.2f, framesPerSecond);
            Assert.AreEqual(Row - 1, Filled(), "after 0.2 s");
            yield return Frames(0.15f, framesPerSecond);
            Assert.AreEqual(Row - 2, Filled(), "after 0.35 s");
            yield return Frames(0.15f, framesPerSecond);
            Assert.AreEqual(Row - 3, Filled(), "after 0.5 s");
            yield return Frames(0.15f, framesPerSecond);
            Assert.AreEqual(Row - 4, Filled(), "after 0.65 s");
            _rig.Release(PlayerButtonTestState.Attack);
            yield return Frames(0.5f, framesPerSecond);
            Assert.AreEqual(Row - 4, Filled(), "after the release");

            // Almost a second, with a new block of another kind in front after every break: 0, 0.25, 0.4, 0.55, 0.7 and 0.85 s
            Set(0, Id("Stone"));
            yield return Frames(0.1f, framesPerSecond);
            int broken = 0;
            _rig.Press(PlayerButtonTestState.Attack);
            for (int i = 0; i < Mathf.RoundToInt(0.95f * framesPerSecond); i++){
                yield return null;
                if (At(0) != 0) continue;
                broken++;
                Set(0, Id(broken % 2 == 0 ? "Stone" : "Dirt"));
            }

            _rig.Release(PlayerButtonTestState.Attack);
            Assert.AreEqual(6, broken, "in almost a second");
        }

        [UnityTest]
        public IEnumerator Held_PlacesEvery200Milliseconds_AtEveryFrameRate([Values(20, 60, 144)] int framesPerSecond){
            Set(3, Id("Stone"));
            yield return Frames(0.1f, framesPerSecond);
            _rig.Press(PlayerButtonTestState.Place);
            yield return Frames(0.1f, framesPerSecond);
            Assert.AreEqual(2, Filled(), "after 0.1 s");
            yield return Frames(0.2f, framesPerSecond);
            Assert.AreEqual(3, Filled(), "after 0.3 s");
            _rig.Release(PlayerButtonTestState.Place);
            yield return Frames(0.5f, framesPerSecond);
            Assert.AreEqual(3, Filled(), "after the release");
        }

        [UnityTest]
        public IEnumerator HeldOnAPlant_LeavesTheBlockBehind_ANewPressTakesIt(){
            Set(1, Id("Dirt"));
            // Grass in front of a block, seen from the side: what stands behind the plant is no plant
            _world.SetVoxel(Id("Dirt"), new Vector3Int(_block.x, _block.y - 1, _block.z));
            Set(0, Id("GrassF"));
            yield return Frames(0.1f, 60);
            Look(new float3(0.5f, 0.3f, -1f), new float3(0.5f, 0.3f, 0.5f));
            yield return Frames(0.1f, 60);
            _rig.Press(PlayerButtonTestState.Attack);
            yield return Frames(1f, 60);
            int plant = At(0), behind = At(1);
            _rig.Release(PlayerButtonTestState.Attack);
            _rig.Press(PlayerButtonTestState.Attack);
            yield return Frames(0.1f, 60);
            _rig.Release(PlayerButtonTestState.Attack);
            int after = At(1);
            _world.SetVoxel(0, new Vector3Int(_block.x, _block.y - 1, _block.z));
            Assert.AreEqual(0, plant, "the plant is broken");
            Assert.AreEqual(Id("Dirt"), behind, "a held button that began on a plant took the block behind it");
            Assert.AreEqual(0, after, "a new press takes the block");
        }

        [UnityTest]
        public IEnumerator HeldOnABlock_TakesAPlantBehindIt(){
            _world.SetVoxel(Id("Dirt"), new Vector3Int(_block.x, _block.y - 1, _block.z + 1));
            Set(1, Id("GrassF"));
            Set(0, Id("Stone"));
            yield return Frames(0.1f, 60);
            Look(new float3(0.5f, 0.3f, -1f), new float3(0.5f, 0.3f, 0.5f));
            yield return Frames(0.1f, 60);
            _rig.Press(PlayerButtonTestState.Attack);
            yield return Frames(0.5f, 60);
            _rig.Release(PlayerButtonTestState.Attack);
            int block = At(0), plant = At(1);
            _world.SetVoxel(0, new Vector3Int(_block.x, _block.y - 1, _block.z + 1));
            Assert.AreEqual(0, block);
            Assert.AreEqual(0, plant, "the held button goes on with what stands behind the block");
        }

        [UnityTest]
        public IEnumerator SlotChangedWhileHeld_GoesOnWithTheNewBlock(){
            Set(3, Id("Stone"));
            yield return Frames(0.1f, 60);
            _rig.Press(PlayerButtonTestState.Place);
            yield return Frames(0.1f, 60);
            Select("Dirt");
            yield return Frames(0.2f, 60);
            _rig.Release(PlayerButtonTestState.Place);
            Assert.AreEqual(Id("Stone"), At(2));
            Assert.AreEqual(Id("Dirt"), At(1));
            Assert.AreEqual(0, At(0), "the change does not add a block of its own");
        }

        [UnityTest]
        public IEnumerator BreakWhilePlacing_EndsThePlacing(){
            Set(3, Id("Stone"));
            yield return Frames(0.1f, 60);
            _rig.Press(PlayerButtonTestState.Place);
            yield return Frames(0.1f, 60);
            Assert.AreEqual(2, Filled());
            _rig.Press(PlayerButtonTestState.Attack);
            yield return Frames(0.1f, 60);
            Assert.AreEqual(1, Filled(), "the break button takes the block just placed");
            _rig.Release(PlayerButtonTestState.Attack);
            yield return Frames(0.6f, 60);
            Assert.AreEqual(1, Filled(), "placing goes on without a new press");
            _rig.Release(PlayerButtonTestState.Place);

            // Both in one frame: only the break counts
            _rig.Press(PlayerButtonTestState.Place);
            _rig.Press(PlayerButtonTestState.Attack);
            yield return Frames(0.1f, 60);
            Assert.AreEqual(0, Filled(), "the place press still acts after the break");
            _rig.Release(PlayerButtonTestState.Attack);
            _rig.Release(PlayerButtonTestState.Place);
        }

        [UnityTest]
        public IEnumerator EditorOffWhileHeld_EndsThePress(){
            FillRow();
            yield return Frames(0.1f, 60);
            _rig.Press(PlayerButtonTestState.Attack);
            yield return Frames(0.1f, 60);
            _editor.enabled = false; // as the menu, the inventory and the console do
            yield return Frames(0.1f, 60);
            _editor.enabled = true;
            yield return Frames(0.6f, 60);
            Assert.AreEqual(Row - 1, Filled(), "the press from before goes on");
            _rig.Release(PlayerButtonTestState.Attack);

            _rig.Press(PlayerButtonTestState.Attack);
            _editor.enabled = false;
            _editor.enabled = true;
            yield return Frames(0.6f, 60);
            Assert.AreEqual(Row - 1, Filled(), "a press that had not acted yet acts after the menu");
            _rig.Release(PlayerButtonTestState.Attack);
        }
    }
}
