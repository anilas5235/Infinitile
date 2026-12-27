using System.Collections;
using System.Globalization;
using System.Reflection;
using Engine.Scripts.Commands;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The player's body in the running game: it moves on the voxel data without Unity's physics, an edit counts in the
    ///     same frame, a teleport sets it into free room, voxels do not go into it, the eye catches up with a step, and the
    ///     console switches to the CharacterController and back. It stands on a platform of its own high over the ground.
    /// </summary>
    public class PlayerBodyTests{
        private const float Timeout = 60f, Eye = 1.7f;
        private const int Half = 4;

        private VoxelWorld _world;
        private Transform _player;
        private PlayerBodyView _body;
        private MonoBehaviour _manager, _editor, _walking;
        private PlayerInput _input;
        private Camera _camera;
        private Vector3 _start;
        private int3 _middle;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            _world = VoxelWorld.Instance;
            _player = PlayModeFixtures.GetPrivateField<Transform>(_world, "focus").root;
            _body = new PlayerBodyView(_player);
            _manager = (MonoBehaviour)_player.GetComponent("PlayerManager");
            _editor = (MonoBehaviour)_player.GetComponent("VoxelEditor");
            _walking = (MonoBehaviour)_player.GetComponent("WalkingController");
            _camera = _player.GetComponentInChildren<Camera>();
            _input = _player.GetComponent<PlayerInput>();
            _input.DeactivateInput();
            yield return Released();
            Submit("body box");
            Submit("mode walk");
            _start = _body.Feet;
            _middle = new int3((int)math.floor(_start.x), 420, (int)math.floor(_start.z));
            Clear();
            Fill(-1, "Stone");
            Teleport(new float3(0.5f, 0f, 0.5f));
            yield return Released();
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            if (!_world) yield break;
            if (_walking) _walking.enabled = true;
            Submit("body box");
            Clear();
            Submit("mode walk");
            Submit(string.Format(CultureInfo.InvariantCulture, "teleport {0:F3} {1:F3} {2:F3}", _start.x, _start.y, _start.z));
            yield return Released();
            _input.ActivateInput();
        }

        private static ushort Id(string name){
            return name == null ? (ushort)0 : DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);
        }

        private void Set(int x, int y, int z, string name){
            _world.SetVoxel(Id(name), new Vector3Int(_middle.x + x, _middle.y + y, _middle.z + z));
        }

        private void Fill(int y, string name){
            for (int x = -Half; x <= Half; x++)
            for (int z = -Half; z <= Half; z++)
                Set(x, y, z, name);
        }

        private void Clear(){
            for (int y = -1; y <= 3; y++) Fill(y, null);
        }

        private static void Submit(string line){
            Assert.IsTrue(CommandConsole.Active.Submit(line), $"{line}: {CommandConsole.Active.Lines[^1].Text}");
        }

        /// <summary>The feet, seen from the platform's middle block.</summary>
        private void Teleport(float3 feet){
            float3 at = _middle + feet;
            Submit(string.Format(CultureInfo.InvariantCulture, "teleport {0:F4} {1:F4} {2:F4}", at.x, at.y, at.z));
        }

        private float3 Feet => (float3)_body.Feet - _middle;

        private bool PlayerEnabled => (bool)_manager.GetType().GetProperty("PlayerEnabled")!.GetValue(_manager);

        private IEnumerator Released(){
            float deadline = Time.realtimeSinceStartup + Timeout;
            while (!PlayerEnabled){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the player was not released");
                yield return null;
            }

            yield return null;
        }

        private static void Near(float3 expected, float3 actual, string what){
            Assert.Less(math.cmax(math.abs(expected - actual)), 2e-3f, $"{what}: expected {expected}, was {actual}");
        }

        [UnityTest]
        public IEnumerator Stands_WithoutUnitysPhysics(){
            Assert.AreEqual("Box", _body.Kind);
            Assert.AreEqual(SimulationMode.Script, Physics.simulationMode, "no physics steps");
            Assert.IsFalse(_player.GetComponent<CharacterController>().enabled);
            yield return new WaitForSeconds(0.3f);
            Assert.IsTrue(_body.Grounded);
            Near(new float3(0.5f, 0f, 0.5f), Feet, "on the platform");
            Assert.AreEqual(_middle.y + Eye, _camera.transform.position.y, 1e-3f, "the eye");
        }

        [UnityTest]
        public IEnumerator Edits_CountInTheSameFrame(){
            _walking.enabled = false; // the test walks, so nothing depends on the frames' length
            yield return null;
            Set(1, 0, 0, "Stone");
            _body.Walk(new Vector2(6f, 0f), false, 0.5f);
            Near(new float3(0.7f, 0f, 0.5f), Feet, "in front of the new block");
            Set(1, 0, 0, null);
            _body.Walk(new Vector2(6f, 0f), false, 0.1f);
            Near(new float3(1.3f, 0f, 0.5f), Feet, "through where it was");
            Set(1, -1, 0, null);
            _body.Walk(Vector2.zero, false, 0.1f);
            Assert.IsFalse(_body.Grounded, "falls through the new hole");
            Assert.Less(Feet.y, -0.1f);
        }

        [UnityTest]
        public IEnumerator Step_TheEyeCatchesUp(){
            _walking.enabled = false;
            Set(1, 0, 0, "StoneSlab");
            yield return null;
            _body.Walk(new Vector2(6f, 0f), false, 0.1f);
            Assert.AreEqual(0.5f, Feet.y, 1e-3f, "on the slab at once");
            yield return null;
            if (Time.deltaTime < 0.1f) // after a long frame it is there already
                Assert.Less(_camera.transform.position.y - _body.Feet.y, Eye - 1e-3f, "the eye is still below its place");
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(Eye, _camera.transform.position.y - _body.Feet.y, 1e-3f, "and then at it");

            _body.Walk(new Vector2(6f, 0f), false, 0.01f);
            _body.Walk(new Vector2(-6f, 0f), false, 0.12f);
            Assert.AreEqual(0f, Feet.y, 1e-3f, "down again");
            Submit(string.Format(CultureInfo.InvariantCulture, "pose {0:F3} {1:F3} {2:F3}", _middle.x + 0.5f, _middle.y + 3f, _middle.z + 0.5f));
            Assert.AreEqual(_middle.y + 3f, _camera.transform.position.y, 2e-3f, "a pose is exact right after a step");
            yield return Released();
        }

        [UnityTest]
        public IEnumerator Teleport_EndsInFreeRoom(){
            // A block in a corner of the platform's middle: the middle of the box is beside it, its edge in it
            Set(1, 0, 0, "Stone");
            Set(1, 1, 0, "Stone");
            Set(1, 2, 0, "Stone");
            Teleport(new float3(0.95f, 0f, 0.5f));
            yield return Released();
            Near(new float3(0.7f, 0f, 0.5f), Feet, "beside the wall, not on top of it");

            // Between a lower and an upper slab
            Set(0, 0, 0, "StoneSlab");
            _world.SetVoxel(DataImporter.Instance.VoxelRegistry.VariantOf(Id("StoneSlab"), 8), new Vector3Int(_middle.x, _middle.y + 2, _middle.z));
            Teleport(new float3(0.5f, 0f, 0.5f));
            yield return Released();
            Near(new float3(0.5f, 0.5f, 0.5f), Feet, "on the lower slab, under the upper one");

            // On a cluster of crystals
            Set(0, 2, 0, null);
            Set(0, 0, 0, null);
            _world.SetVoxel(DataImporter.Instance.VoxelRegistry.VariantOf(Id("QuartzCluster"), 4), new Vector3Int(_middle.x, _middle.y, _middle.z));
            Teleport(new float3(0.5f, 0f, 0.5f));
            yield return Released();
            Near(new float3(0.5f, 0.5f, 0.5f), Feet, "on the crystals");
        }

        [UnityTest]
        public IEnumerator Placing_IsRefusedInThePlayer(){
            Submit("look 0 80");
            yield return Released();
            _walking.enabled = false; // the release turned it on again
            // Straight down at the block under the feet
            _camera.transform.localEulerAngles = new Vector3(90f, 0f, 0f);
            yield return null;
            Assert.IsFalse(Place("Stone"), "a block at the feet");
            Assert.IsFalse(Place("StoneSlab"), "a slab at the feet");
            Assert.IsFalse(Place("QuartzCluster"), "crystals at the feet");
            Assert.IsFalse(Place("PointedDripstone"), "a column at the feet");
            Assert.AreEqual(0, _world.GetVoxel(_middle));
            Assert.IsTrue(Place("SnowLayer"), "a layer lifts the player");
            _body.Walk(Vector2.zero, false, 0.02f);
            Near(new float3(0.5f, 0.125f, 0.5f), Feet, "onto the layer");
            Set(0, 0, 0, null);

            _body.Walk(Vector2.zero, false, 0.02f);
            _body.Walk(Vector2.zero, true, 0.3f); // near the top of a jump
            Assert.Greater(Feet.y, 1f);
            Assert.IsTrue(Place("Stone"), "under the feet in a jump");
            _body.Walk(Vector2.zero, false, 0.6f);
            Near(new float3(0.5f, 1f, 0.5f), Feet, "on the new block");
        }

        private bool Place(string name){
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            _editor.GetType().GetField("voxelId", fields)!.SetValue(_editor, Id(name));
            return (bool)_editor.GetType().GetMethod("TryPlace", fields)!.Invoke(_editor, null);
        }

        [UnityTest]
        public IEnumerator Switching_ToTheCapsuleAndBack(){
            Submit("body capsule");
            Assert.AreEqual(SimulationMode.FixedUpdate, Physics.simulationMode, "the capsule needs the physics");
            yield return Released();
            Assert.AreEqual("Capsule", _body.Kind);
            // The controller says it is grounded only in some of the frames in which it stands
            int grounded = 0, frames = 0;
            float until = Time.time + 1f;
            while (Time.time < until){
                yield return null;
                frames++;
                if (_body.Grounded) grounded++;
            }

            TestContext.WriteLine($"feet at {Feet}, grounded in {grounded} of {frames} frames");
            Assert.Greater(grounded, 0, $"stands on the platform, whose collider was built while no step ran; feet at {Feet}");
            Assert.AreEqual(0.1f, Feet.y, 0.06f, "floats over it by its skin");
            Assert.AreEqual(_middle.y + Eye, _camera.transform.position.y, 0.06f, "the same height of the eye");

            Submit("body box");
            yield return Released();
            yield return new WaitForSeconds(0.3f);
            Assert.AreEqual(SimulationMode.Script, Physics.simulationMode);
            Assert.IsTrue(_body.Grounded);
            Near(new float3(0.5f, 0f, 0.5f), new float3(0.5f, Feet.y, 0.5f), "on the platform again");
        }
    }
}
