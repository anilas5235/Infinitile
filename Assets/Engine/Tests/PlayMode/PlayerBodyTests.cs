using System;
using System.Collections;
using System.Globalization;
using System.Reflection;
using Engine.Scripts.Commands;
using Engine.Scripts.Shots;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The player's body in the running game: it moves on the voxel data without Unity's physics, an edit counts in the
    ///     same frame, a teleport sets it into free room, voxels do not go into it, and the eye catches up with a step. It
    ///     stands on a platform of its own high over the ground.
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
        private PlayerButtonRig _rig;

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
            _rig?.Dispose();
            _rig = null;
            Time.captureDeltaTime = 0f;
            SwitchSneak(false);
            SwitchSprint(false);
            if (!_world) yield break;
            if (_walking) _walking.enabled = true;
            LetKeysGo();
            Clear();
            Submit("mode walk");
            Submit(string.Format(CultureInfo.InvariantCulture, "teleport {0:F3} {1:F3} {2:F3}", _start.x, _start.y, _start.z));
            yield return Released();
            _input.ActivateInput();
        }

        // A test that fails in the middle leaves them held, and the scene stays for the next one
        private void LetKeysGo(){
            if (!_walking) return;
            foreach (string key in new[]{ "_jumpInput", "_sprintInput", "_sneakInput" }) Key(key).SetValue(_walking, false);
            Key("_moveInput").SetValue(_walking, Vector2.zero);
        }

        private FieldInfo Key(string name){
            FieldInfo field = _walking.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"WalkingController.{name}");
            return field;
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
            Assert.AreEqual(SimulationMode.Script, Physics.simulationMode, "no physics steps");
            Assert.IsNull(Object.FindFirstObjectByType<Collider>(), "a collider in the scene");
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
        public IEnumerator Sneaking_LowerSlowerAndHeldAtEdges(){
            const float sneakEye = 1.4f;
            _walking.enabled = false;
            // A gap 1.5 high towards +x, an edge towards -x
            Set(1, 0, 0, "StoneSlab");
            Set(1, 2, 0, "Stone");
            for (int x = -Half; x < 0; x++)
            for (int z = -Half; z <= Half; z++)
                Set(x, -1, z, null);
            yield return null;
            _body.Walk(new Vector2(6f, 0f), false, 0.5f);
            Assert.Less(Feet.x, 0.71f, "too high for the gap");

            Assert.IsTrue(_body.Sneak(true));
            Assert.AreEqual(Eye, _camera.transform.position.y - _body.Feet.y, 1e-3f, "the eye does not jump");
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(sneakEye, _camera.transform.position.y - _body.Feet.y, 1e-3f, "the eye while sneaking");
            _body.Walk(new Vector2(2f, 0f), false, 0.4f, true);
            Near(new float3(1.5f, 0.5f, 0.5f), Feet, "in the gap");
            Assert.IsTrue(_body.Sneak(false), "no room to stand up");
            Assert.IsTrue(_body.Sneaking);
            yield return new WaitForSeconds(0.3f);
            Assert.AreEqual(sneakEye, _camera.transform.position.y - _body.Feet.y, 1e-3f, "the eye stays low");
            Submit("mode fly");
            yield return null;
            yield return null;
            Assert.IsTrue(_body.Sneaking, "flying it stays low as well");
            Near(new float3(1.5f, 0.5f, 0.5f), Feet, "still in the gap");
            Submit("mode walk");
            _walking.enabled = false;

            _body.Walk(new Vector2(-2f, 0f), false, 0.5f, true);
            Assert.IsFalse(_body.Sneak(false), "up again in the open");
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(Eye, _camera.transform.position.y - _body.Feet.y, 1e-3f, "the eye standing");

            _body.Sneak(true);
            _body.Walk(new Vector2(-2f, 0f), false, 1f, true);
            Near(new float3(-0.28f, 0f, 0.5f), Feet, "at the edge");
            Set(-1, -1, 0, "Stone"); // a block put on in front carries at once
            _body.Walk(new Vector2(-2f, 0f), false, 1f, true);
            Near(new float3(-1.28f, 0f, 0.5f), Feet, "at the end of the bridge");
            _body.Sneak(false);
            _body.Walk(new Vector2(-2f, 0f), false, 0.1f);
            Assert.IsFalse(_body.Grounded, "without the key it goes over the edge");

            // The controller asks for it by itself while the key is held
            Teleport(new float3(0.5f, 0f, -3.5f));
            yield return Released();
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo key = _walking.GetType().GetField("_sneakInput", fields), sprint = _walking.GetType().GetField("_sprintInput", fields), move = _walking.GetType().GetField("_moveInput", fields);
            try{
                Submit("look 0 0"); // to +z
                yield return Released();
                key!.SetValue(_walking, true);
                sprint!.SetValue(_walking, true);
                move!.SetValue(_walking, new Vector2(0f, 1f));
                yield return null;
                float from = Feet.z, since = Time.time;
                yield return new WaitForSeconds(1f);
                Assert.AreEqual(2f, (Feet.z - from) / (Time.time - since), 0.02f, "blocks a second, with the sprint key as well");

                move.SetValue(_walking, Vector2.zero);
                Teleport(new float3(0.5f, 0f, 0.5f));
                Submit("look 270 0"); // to -x
                yield return Released();
                move.SetValue(_walking, new Vector2(0f, 1f));
                yield return new WaitForSeconds(1.5f);
                Assert.IsTrue(_body.Sneaking);
                Near(new float3(-1.28f, 0f, 0.5f), Feet, "the player at the end of the bridge");
            }
            finally{
                key!.SetValue(_walking, false);
                sprint!.SetValue(_walking, false);
                move!.SetValue(_walking, Vector2.zero);
            }

            yield return null;
            yield return null;
            Assert.IsFalse(_body.Sneaking, "it stands up when the key is let go");

            _body.Sneak(true);
            Submit("mode spectator");
            yield return null;
            yield return null;
            Assert.IsFalse(_body.Sneaking, "a spectator stands");
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(Eye, _camera.transform.position.y - _body.Feet.y, 1e-3f, "with the eye at its place");
        }

        /// <summary>
        ///     The player with its keys in the shipped water: up to the surface, down lying along the view, past kelp, and out
        ///     onto a bank. The eye goes on without a jump when the body lies down and gets up.
        /// </summary>
        [UnityTest]
        public IEnumerator Swimming_RisesDivesAndClimbsOut(){
            const float surface = 2.9f;
            for (int y = 0; y < 3; y++) Fill(y, "Water");
            for (int x = -Half; x <= Half; x++)
            for (int y = 0; y < 3; y++)
                Set(x, y, Half, "Stone");
            _world.SetVoxel(DataImporter.Instance.VoxelRegistry.InLiquidOf(Id("Kelp")), new Vector3Int(_middle.x, _middle.y, _middle.z));
            FieldInfo up = Key("_jumpInput"), sprint = Key("_sprintInput"), move = Key("_moveInput");

            // Lets frames pass until something holds; the eye may move no faster than the body, or than it catches up. What it
            // catches up is done at the end of a frame, so the length of the one before counts as well
            IEnumerator Until(Func<bool> done, float seconds, string what){
                const float fastest = 15f;
                float end = Time.time + seconds, eye = _camera.transform.position.y, before = Time.deltaTime;
                while (!done()){
                    Assert.Less(Time.time, end, $"{what}; feet at {Feet}");
                    yield return null;
                    float now = _camera.transform.position.y;
                    Assert.Less(Mathf.Abs(now - eye), fastest * (Time.deltaTime + before) + 0.15f, $"{what}: the eye jumps from {eye} to {now}, feet at {Feet}, frames {before} and {Time.deltaTime}");
                    (eye, before) = (now, Time.deltaTime);
                }
            }

            Submit("look 0 45"); // to +z, down
            Teleport(new float3(0.5f, 0f, 0.5f));
            yield return Released();
            yield return Until(() => _body.Swims, 1f, "it swims, in the kelp too");
            up.SetValue(_walking, true);
            yield return Until(() => math.abs(Feet.y - (surface - 1.4f)) < 0.02f, 3f, "it rises to the surface");
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(surface - 1.4f, Feet.y, 0.03f, "and stays there");
            Assert.Greater(_camera.transform.position.y - _middle.y, surface + 0.2f, "with the eye above it");

            up.SetValue(_walking, false);
            yield return Until(() => _camera.transform.position.y - _middle.y < surface - 0.1f, 3f, "without a key it sinks");
            Teleport(new float3(0.5f, 0f, -2.5f));
            yield return Released();
            sprint.SetValue(_walking, true);
            move.SetValue(_walking, new Vector2(0f, 1f));
            yield return Until(() => _body.Lies, 1f, "it lies down to sprint under water");
            yield return new WaitForSeconds(0.3f);
            Assert.IsTrue(_body.Lies);
            sprint.SetValue(_walking, false);
            move.SetValue(_walking, Vector2.zero);
            yield return Until(() => !_body.Lies, 1f, "it gets up without the keys");
            float upright = Time.time + 0.4f;
            yield return Until(() => Time.time > upright, 1f, "the eye follows");
            move.SetValue(_walking, new Vector2(0f, 1f));

            up.SetValue(_walking, true);
            yield return Until(() => _body.Grounded && Feet.y > 2.99f, 5f, "it climbs out");
            Assert.AreEqual(3f, Feet.y, 2e-3f, "onto the bank");
            Assert.IsFalse(_body.Swims || _body.Sneaking);
        }

        /// <summary>
        ///     Lying down and getting up again with the keys: the feet stay where they are, the eye glides to its place in a
        ///     quarter of a second, and under a ceiling the player lies on until it has sunk far enough.
        /// </summary>
        [UnityTest]
        public IEnumerator LyingDown_TheFeetStay_AndTheEyeGlides(){
            const float lyingEye = 0.4f, fastest = 8f;
            for (int y = 0; y < 4; y++) Fill(y, "Water");
            FieldInfo up = Key("_jumpInput"), sprint = Key("_sprintInput"), move = Key("_moveInput");
            float OverFeet() => _camera.transform.position.y - _body.Feet.y;

            // Follows the eye to its place: always towards it, never faster than the glide. The camera of a frame is seen in
            // the next one, so the length of the one before counts
            IEnumerator Glides(float to, string what){
                float eye = OverFeet(), way = math.sign(to - eye), before = Time.deltaTime, since = Time.time;
                while (math.abs(OverFeet() - to) > 1e-3f){
                    Assert.Less(Time.time - since, 0.25f + before + Time.deltaTime + 1e-3f, $"{what}: there in a quarter of a second");
                    yield return null;
                    float now = OverFeet();
                    Assert.GreaterOrEqual(way * (now - eye), -1e-3f, $"{what}: from {eye} to {now}, the wrong way");
                    Assert.Less(way * (now - eye), fastest * before + 5e-3f, $"{what}: from {eye} to {now} in {before} s");
                    (eye, before) = (now, Time.deltaTime);
                }
            }

            Submit("look 0 0"); // to +z
            Teleport(new float3(0.5f, 1.5f, -3.5f));
            yield return Released();
            sprint.SetValue(_walking, true);
            move.SetValue(_walking, new Vector2(0f, 1f));
            float feet = Feet.y;
            yield return Until(() => _body.Lies, 1f, "it lies down");
            Assert.AreEqual(feet, Feet.y, 0.6f * (Time.deltaTime + 0.05f), "on the same feet");
            yield return Glides(lyingEye, "down");
            sprint.SetValue(_walking, false);
            move.SetValue(_walking, Vector2.zero);
            feet = Feet.y;
            yield return Until(() => !_body.Lies, 1f, "it gets up");
            Assert.AreEqual(feet, Feet.y, 0.6f * (Time.deltaTime + 0.05f), "on the same feet again");
            yield return Glides(Eye, "up");

            // Stone two blocks over the ground: right under it there is no room to get up, on the ground there is
            Fill(2, "Stone");
            Teleport(new float3(0.5f, 0f, -3.5f));
            yield return Released();
            up.SetValue(_walking, true);
            sprint.SetValue(_walking, true);
            move.SetValue(_walking, new Vector2(0f, 1f));
            Submit("look 0 -60");
            yield return Until(() => _body.Lies && Feet.y > 1.3f, 2f, "it lies under the ceiling");
            sprint.SetValue(_walking, false);
            move.SetValue(_walking, Vector2.zero);
            float until = Time.time + 0.5f;
            while (Time.time < until){
                yield return null;
                Assert.IsTrue(_body.Lies && Feet.y > 1.3f, $"it lies on without the key and is not pushed down, feet at {Feet}");
            }

            up.SetValue(_walking, false);
            while (_body.Lies){
                yield return null;
                Assert.Less(Time.time - until, 4f, "it sinks and gets up");
            }

            Assert.That(Feet.y, Is.InRange(0.3f, 0.51f), "as soon as there is room to sneak");
        }

        private IEnumerator Until(Func<bool> done, float seconds, string what){
            float end = Time.time + seconds;
            while (!done()){
                Assert.Less(Time.time, end, $"{what}; feet at {Feet}");
                yield return null;
            }
        }

        private static void SwitchSneak(bool switches) => Switch("SwitchSneak", switches);

        private static void SwitchSprint(bool switches) => Switch("SwitchSprint", switches);

        private static void Switch(string setting, bool switches){
            Type settings = Type.GetType("Player.ControlSettings, Assembly-CSharp");
            Assert.IsNotNull(settings, "ControlSettings in the game assembly");
            settings.GetProperty(setting)!.SetValue(null, switches);
        }

        /// <summary>Hands the sneak and the sprint button of the test's own device to the scene's player.</summary>
        private sealed class Buttons : MonoBehaviour{
            public MonoBehaviour Walking;

            public void OnCrouch(InputValue value) => Walking.GetType().GetMethod("OnCrouch")!.Invoke(Walking, new object[]{ value });

            public void OnSprint(InputValue value) => Walking.GetType().GetMethod("OnSprint")!.Invoke(Walking, new object[]{ value });
        }

        /// <summary>
        ///     The sprint button begins swimming lying down, and holding forward goes on with it. Where a press switches
        ///     sprinting, a second one ends it. On land running ends with the button.
        /// </summary>
        [UnityTest]
        public IEnumerator SwimmingAhead_LastsAsLongAsForwardIsHeld(){
            _rig = new PlayerButtonRig(rig => rig.Input.gameObject.AddComponent<Buttons>().Walking = _walking);
            Time.captureDeltaTime = 1f / 60f; // in a long frame it would be at the wall
            FieldInfo sprints = Key("_sprintInput"), move = Key("_moveInput");
            Vector2 forward = new(0f, 1f);
            for (int y = 0; y < 4; y++) Fill(y, "Water");
            for (int x = -Half; x <= Half; x++)
            for (int y = 0; y < 4; y++)
                Set(x, y, Half, "Stone");
            Submit("look 0 0"); // to +z

            IEnumerator Begin(float y){
                move.SetValue(_walking, Vector2.zero);
                Teleport(new float3(0.5f, y, -3.5f));
                yield return Released();
                move.SetValue(_walking, forward);
            }

            yield return Begin(1.5f);
            _rig.Press(PlayerButtonTestState.Sprint);
            yield return Until(() => _body.Lies, 1f, "sprint and forward");
            yield return new WaitForSeconds(0.3f);
            _rig.Release(PlayerButtonTestState.Sprint);
            yield return null;
            Assert.IsFalse((bool)sprints.GetValue(_walking), "the button is up");
            float from = Feet.z, since = Time.time;
            yield return new WaitForSeconds(0.35f);
            Assert.IsTrue(_body.Lies, "it lies on");
            Assert.Greater((Feet.z - from) / (Time.time - since), 5f, "as fast as before");
            move.SetValue(_walking, Vector2.zero);
            yield return Until(() => !_body.Lies, 1f, "it gets up without forward");
            move.SetValue(_walking, forward);
            yield return new WaitForSeconds(0.3f);
            Assert.IsFalse(_body.Lies, "forward alone does not begin it");

            SwitchSprint(true);
            yield return Begin(1.5f);
            _rig.Press(PlayerButtonTestState.Sprint);
            _rig.Release(PlayerButtonTestState.Sprint);
            yield return Until(() => _body.Lies, 1f, "a press switches it on");
            yield return new WaitForSeconds(0.2f);
            Assert.IsTrue(_body.Lies);
            _rig.Press(PlayerButtonTestState.Sprint);
            _rig.Release(PlayerButtonTestState.Sprint);
            yield return Until(() => !_body.Lies, 0.5f, "the second press ends it, forward held");

            SwitchSprint(false);
            for (int y = 0; y < 4; y++) Fill(y, null);
            yield return Begin(0f);
            _rig.Press(PlayerButtonTestState.Sprint);
            yield return new WaitForSeconds(0.2f);
            _rig.Release(PlayerButtonTestState.Sprint);
            yield return null;
            (from, since) = (Feet.z, Time.time);
            yield return new WaitForSeconds(0.3f);
            Assert.AreEqual(6f, (Feet.z - from) / (Time.time - since), 0.1f, "on land it walks without the button");
            Assert.IsFalse(_body.Sneaking);
        }

        /// <summary>
        ///     Where a press switches sneaking, the player does not go on sneaking in water, and the button goes down there only
        ///     while it is held.
        /// </summary>
        [UnityTest]
        public IEnumerator SwitchedSneaking_EndsInWater_WhereTheButtonIsHeld(){
            SwitchSneak(true);
            FieldInfo sneaks = Key("_sneakInput"), up = Key("_jumpInput");
            _rig = new PlayerButtonRig(rig => rig.Input.gameObject.AddComponent<Buttons>().Walking = _walking);
            _rig.Press(PlayerButtonTestState.Crouch);
            _rig.Release(PlayerButtonTestState.Crouch);
            yield return Until(() => _body.Sneaking, 1f, "a press switches sneaking on");

            for (int y = 0; y < 3; y++) Fill(y, "Water");
            yield return Until(() => _body.Swims && !_body.Sneaking, 1f, "it stands up in the water");
            Assert.IsFalse((bool)sneaks.GetValue(_walking), "and sneaking is off");

            up.SetValue(_walking, true);
            yield return Until(() => Feet.y > 1.45f, 3f, "it rises");
            up.SetValue(_walking, false);
            float from = Feet.y, since = Time.time;
            yield return Until(() => Time.time > since + 0.6f, 1f, "it sinks");
            Assert.Greater(Feet.y, from - 0.5f, "slowly, without the button");
            _rig.Press(PlayerButtonTestState.Crouch);
            yield return Until(() => Feet.y < 0.1f, 0.8f, "it goes down while the button is held");
            _rig.Release(PlayerButtonTestState.Crouch);
            Assert.IsFalse((bool)sneaks.GetValue(_walking), "the button switches nothing in water");

            for (int y = 0; y < 3; y++) Fill(y, null);
            yield return Until(() => _body.Grounded && !_body.Swims, 1f, "it stands on dry ground");
            Assert.IsFalse(_body.Sneaking);
        }

        /// <summary>The first start: over deep water at the surface, over shallow water on the ground.</summary>
        [UnityTest]
        public IEnumerator FirstStart_OverWater_AtTheSurface(){
            FieldInfo ready = _manager.GetType().GetField("_readyForPlayer", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(ready, "PlayerManager._readyForPlayer");

            IEnumerator Start(){
                _body.MoveFeetTo((Vector3)(_middle + new float3(0.5f, 10f, 0.5f)));
                ready.SetValue(_manager, false);
                _manager.GetType().GetMethod("DisablePlayer")!.Invoke(_manager, null);
                yield return Released();
            }

            Fill(0, "Water");
            yield return Start();
            Assert.AreEqual(0f, Feet.y, 2e-3f, "in water 1 deep it stands on the ground");
            for (int y = 1; y < 3; y++) Fill(y, "Water");
            Key("_jumpInput").SetValue(_walking, true); // it keeps it up there, also through a long frame; from the ground that takes half a second
            yield return Start();
            Assert.AreEqual(1.5f, Feet.y, 0.1f, "in water 3 deep its head is above the surface");
            yield return Until(() => _body.Swims, 1f, "and it swims");
        }

        /// <summary>The shipped ice and lily pad: from below they stop the player, from above they carry it, and it gets out onto them.</summary>
        [UnityTest]
        public IEnumerator IceAndLilyPads_StopAndCarry(){
            const float under = 3f - 1.8f, pad = 3f + 1f / 16f;
            FieldInfo up = Key("_jumpInput"), move = Key("_moveInput");
            for (int y = 0; y < 3; y++) Fill(y, "Water");
            Fill(3, "Ice");
            Set(0, 3, 2, "Water"); // a hole
            Submit("look 0 0"); // to +z
            Teleport(new float3(0.5f, 0f, -1.5f));
            yield return Released();
            up.SetValue(_walking, true);
            yield return Until(() => Feet.y > under - 0.02f, 3f, "it rises to the ice");
            yield return new WaitForSeconds(0.3f);
            Assert.AreEqual(under, Feet.y, 0.02f, "and stays under it");
            move.SetValue(_walking, new Vector2(0f, 1f));
            yield return Until(() => _body.Grounded && Feet.y > 3.99f, 5f, "it gets out of the hole onto the ice");
            Assert.AreEqual(4f, Feet.y, 2e-3f);
            LetKeysGo();

            Fill(3, null);
            Set(0, 3, 0, "LilyPad");
            Teleport(new float3(0.5f, pad, 0.5f));
            yield return Released();
            yield return new WaitForSeconds(0.3f);
            Near(new float3(0.5f, pad, 0.5f), Feet, "on the lily pad");
            Assert.IsTrue(_body.Grounded && !_body.Swims);
            Teleport(new float3(0.5f, 0f, 0.5f));
            yield return Released();
            up.SetValue(_walking, true);
            yield return new WaitForSeconds(1.5f);
            Assert.AreEqual(under, Feet.y, 0.02f, "under the lily pad");
            Teleport(new float3(0.5f, 0f, -1.5f));
            yield return Released();
            yield return Until(() => Feet.y > 1.45f, 3f, "it rises beside the lily pad");
            move.SetValue(_walking, new Vector2(0f, 1f));
            yield return Until(() => _body.Grounded && Feet.y > 3f, 5f, "it gets out onto the lily pad");
            Assert.AreEqual(pad, Feet.y, 2e-3f);
        }

        /// <summary>
        ///     A crawling and a sneaking player who becomes a spectator and walks or flies again, and one whose view a shot run
        ///     puts back, is where it was, as low as it was: not above the rock.
        /// </summary>
        [UnityTest]
        public IEnumerator LowRoom_AfterSpectatorAndShots([Values("Lying", "Sneaking")] string stance, [Values("walk", "fly")] string mode){
            bool lies = stance == "Lying";
            if (!lies) Fill(0, "StoneSlab");
            for (int y = lies ? 1 : 2; y <= 3; y++) Fill(y, "Stone");
            float3 at = new(0.5f, lies ? 0f : 0.5f, 0.5f);

            void Low(string when){
                Near(at, Feet, when);
                Assert.IsTrue(_body.Sneaking && _body.Lies == lies, when + ": as low as before");
            }

            Teleport(at);
            yield return Released();
            Low("set into the room");
            Submit("mode " + mode);
            yield return null;
            yield return null;
            Low("in the mode");
            Submit("mode spectator");
            yield return null;
            yield return null;
            Assert.IsFalse(_body.Sneaking, "a spectator stands");
            Submit("mode " + mode);
            yield return null;
            yield return null;
            Low("after the spectator");

            float eye = _camera.transform.position.y - _middle.y;
            yield return Until(() => {
                float now = _camera.transform.position.y - _middle.y;
                bool rests = now == eye;
                eye = now;
                return rests && now < at.y + (lies ? 0.41f : 1.41f);
            }, 2f, "the eye comes down");
            CommandContext context = CommandConsole.Active.Context;
            string folder = System.IO.Path.Combine(Application.temporaryCachePath, "PlayerBodyTests-shots");
            Assert.IsTrue(ShotList.TryParse($@"{{ ""name"": ""low"", ""width"": 64, ""height"": 36, ""spots"": [ {{ ""name"": ""up"", ""shots"": [
                {{ ""name"": ""one"", ""pos"": [{_middle.x}, {_middle.y + 20}, {_middle.z}], ""yaw"": 0, ""pitch"": 10 }} ] }} ] }}", out ShotList list, out string error), error);
            Assert.IsTrue(ShotRunner.Start(context, list, folder, "test", out string message), message);
            yield return null;
            yield return null;
            ShotRunner.Stop();
            if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true);
            yield return null;
            yield return Released();
            yield return null;
            Low("after the shots");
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
    }
}
