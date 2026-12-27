using System;
using System.Collections;
using System.Reflection;
using Engine.Scripts.Commands;
using Engine.Scripts.World;
using Engine.Scripts.Utils;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     A movement mode switched to while the player is held (before the ground is first ready, or after a teleport
    ///     or a draw-distance change) applies once the player is released, and a spectator keeps the pose it was
    ///     given while held: no move to the spawn ground, no set-down, no fall. This is how the shot scripts set up a
    ///     shot. A player held higher over the ground than the world is drawn does not wait for that ground, and still
    ///     lands on it. The player's components live in the game assembly, so the test reaches them by name.
    /// </summary>
    public class PlayerHoldModeTests{
        private const float ReleaseTimeout = 120f;
        private const float PoseHeight = 40f;

        /// <summary>A height over the ground (partition 15 of 16) that no draw distance of these tests reaches down from.</summary>
        private const float High = 490f;

        private const float HighTimeout = 45f, Far = 640f;
        private const int SmallDraw = 4;

        private Transform _player;
        private PlayerBodyView _body;
        private MonoBehaviour _manager, _modes;
        private Type _modeType;
        private Vector3 _stood;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            _player = PlayModeFixtures.GetPrivateField<Transform>(VoxelWorld.Instance, "focus").root;
            _body = new PlayerBodyView(_player);
            _manager = (MonoBehaviour)_player.GetComponent("PlayerManager");
            _modes = (MonoBehaviour)_player.GetComponent("PlayerControllerManager");
            Assert.IsNotNull(_manager, "PlayerManager on the player");
            Assert.IsNotNull(_modes, "PlayerControllerManager on the player");
            _modeType = _modes.GetType().GetNestedType("MovementMode");
            Assert.IsNotNull(_modeType, "PlayerControllerManager.MovementMode");

            yield return WaitUntilReleased("the player was not ready at the start");
            _stood = _player.position;
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            if (!_manager) yield break;
            // back on the ground where the player stood, walking
            Switch("Walking");
            _body.MoveTo(_stood);
            Call(_manager, "HoldUntilGrounded");
            yield return WaitUntilReleased("the player was not set back down");
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator SpectatorWhileHeld_StaysSpectatorAtThePose_AfterRelease(){
            Call(_manager, "HoldUntilGrounded");
            Assert.IsFalse(PlayerEnabled, "held at once");

            Switch("Spectator");
            Assert.AreEqual("None", Mode, "the controllers stay off while held");
            Assert.AreEqual("Spectator", RequestedMode, "the mode waits for the release");

            Vector3 pose = Pose();
            yield return WaitUntilReleased("the player was not released");
            yield return AssertKeptThePose(pose);
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator SpectatorBeforeFirstReady_KeepsThePose_NotTheSpawnGround(){
            // as at the start of a play session: held until the ground is first ready, then moved to it
            FieldInfo ready = _manager.GetType().GetField("_readyForPlayer", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(ready, "PlayerManager._readyForPlayer");
            ready.SetValue(_manager, false);
            Call(_manager, "DisablePlayer");
            Assert.IsFalse(PlayerEnabled, "held until the ground is ready");

            // the console's mode command, while held
            ICommandMovement movement = ConsoleMovement();
            Assert.IsTrue(movement.TrySetMode("spectator"), "the console switches the mode of a held player");
            Assert.AreEqual("spectator", movement.Mode, "the console reports the mode the player is released in");

            Vector3 pose = Pose();
            yield return WaitUntilReleased("the player was not released at first ready");
            Assert.IsTrue(PlayModeFixtures.GetPrivateField<bool>(_manager, "_readyForPlayer"), "released by the first-ready path");
            yield return AssertKeptThePose(pose);
            Assert.AreEqual("spectator", movement.Mode);
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator WalkingAfterHold_StillResumesWalking(){
            Call(_manager, "HoldUntilGrounded");
            yield return WaitUntilReleased("the player was not released");
            Assert.AreEqual("Walking", Mode, "a hold without a switch resumes the mode from before");
            Assert.IsTrue(_body.Solid, "walking moves the body");
        }

        /// <summary>
        ///     A spectator who jumps to a place that is not loaded yet: what looks at the world every tick (the fog at the
        ///     camera, the block looked at) asks whether the chunk is there instead of reading into it.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator SpectatorWhereNothingIsLoaded_ReadsNoVoxelThere(){
            Switch("Spectator");
            int reports = 0, ticksBefore = 0;
            void Count(string message, string stackTrace, LogType type){
                if (type == LogType.Warning && message.Contains("not loaded")) reports++;
            }

            Application.logMessageReceived += Count;
            try{
                _player.position = _stood + new Vector3(6000f, PoseHeight, 0f);
                Vector3Int cell = Vector3Int.FloorToInt(_player.position);
                float until = Time.realtimeSinceStartup + 10f;
                while (!VoxelWorld.Instance.IsChunkLoaded(new int3(cell.x, cell.y, cell.z)) && Time.realtimeSinceStartup < until){
                    yield return new WaitForFixedUpdate();
                    ticksBefore++;
                }
            }
            finally{
                Application.logMessageReceived -= Count;
            }

            Assert.Greater(ticksBefore, 1, "the place was not loaded at first");
            Assert.AreEqual(0, reports, "voxels read in chunks that are not loaded");
        }

        /// <summary>
        ///     The ground far below is outside the draw distance, so nothing builds it: the voxels are enough to fall onto. Back
        ///     on the ground a change of the draw distance holds the player until the ground is built.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator DrawDistanceChange_HighOverTheGround_ReleasesAndThePlayerLands(){
            VoxelWorld world = VoxelWorld.Instance;
            int original = world.DrawDistance;
            Assert.Greater(original, SmallDraw);
            try{
                Switch("Flying");
                _body.MoveTo(new Vector3(_stood.x, High, _stood.z));
                Assert.IsTrue(world.ChangeDrawDistance(SmallDraw));
                Assert.IsFalse(PlayerEnabled, "held at once");
                yield return WaitUntilReleased("the player waits for ground that is never built", HighTimeout);
                Assert.AreEqual(High, _player.position.y, 0.05f, "released where it was");

                Switch("Walking");
                yield return FallsOntoUnbuiltGround(world);

                float stood = _body.Feet.y;
                Assert.IsTrue(world.ChangeDrawDistance(original));
                Assert.IsFalse(PlayerEnabled, "held on the ground");
                Assert.IsFalse(world.IsBuilt(Ground()), "the world is built anew");
                yield return WaitUntilReleased("the player was not released on the ground");
                Assert.IsTrue(world.IsBuilt(Ground()), "released once the ground is built");
                yield return StaysAt(stood);
            }
            finally{
                if (world && world.DrawDistance != original) world.ChangeDrawDistance(original);
                VoxelWorld.RequestedDrawDistance = 0;
            }
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator Teleport_HighOverNewGround_ReleasesAndThePlayerLands(){
            _body.MoveTo(new Vector3(_stood.x + Far, High, _stood.z));
            Call(_manager, "HoldUntilGrounded");
            yield return WaitUntilReleased("the player waits for ground that is never built", HighTimeout);
            yield return FallsOntoUnbuiltGround(VoxelWorld.Instance);
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator FirstReady_HighOverTheGround_SetsThePlayerOntoBuiltGround(){
            FieldInfo ready = _manager.GetType().GetField("_readyForPlayer", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(ready, "PlayerManager._readyForPlayer");
            _body.MoveTo(new Vector3(_stood.x, High, _stood.z + Far));
            ready.SetValue(_manager, false);
            Call(_manager, "DisablePlayer");
            yield return WaitUntilReleased("the player waits for ground that is never built", HighTimeout);
            Assert.Less(_player.position.y, High - 100f, "set down on the ground");
            Assert.IsTrue(VoxelWorld.Instance.IsBuilt(Ground()), "which is built");
            yield return StaysAt(_body.Feet.y);
        }

        /// <summary>The partition of the block under the feet.</summary>
        private int3 Ground(){
            Vector3 feet = _body.Feet;
            return VoxelConstants.WorldToPartitionPos(new int3((int)math.floor(feet.x), (int)math.ceil(feet.y) - 1,
                (int)math.floor(feet.z)));
        }

        /// <summary>Falls the whole way in one frame, so nothing below can be built meanwhile, and stays there.</summary>
        private IEnumerator FallsOntoUnbuiltGround(VoxelWorld world){
            Assert.IsFalse(_body.Grounded, "still in the air");
            _body.Walk(Vector2.zero, false, 10f);
            Assert.IsTrue(_body.Grounded, "landed");
            Assert.Greater(_body.Feet.y, 1f, "on ground, not at the bottom of the world");
            Assert.IsFalse(world.IsBuilt(Ground()), "faster than the ground is built");
            float landed = _body.Feet.y;
            float deadline = Time.realtimeSinceStartup + ReleaseTimeout;
            while (!world.IsBuilt(Ground())){
                Assert.AreEqual(landed, _body.Feet.y, 0.01f, "stands on it while it is built");
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the ground was not built once the player stood on it");
                yield return null;
            }

            yield return StaysAt(landed);
        }

        private IEnumerator StaysAt(float height){
            float until = Time.realtimeSinceStartup + 0.5f;
            while (Time.realtimeSinceStartup < until){
                Assert.AreEqual(height, _body.Feet.y, 0.01f, "stands still");
                yield return null;
            }

            Assert.IsTrue(_body.Grounded);
        }

        /// <summary>Moves the held player up into the air, as a shot script does.</summary>
        private Vector3 Pose(){
            Vector3 pose = _stood + Vector3.up * PoseHeight;
            _player.position = pose;
            _player.rotation = Quaternion.Euler(0f, 90f, 0f);
            return pose;
        }

        private IEnumerator AssertKeptThePose(Vector3 pose){
            Assert.AreEqual("Spectator", Mode, "spectator after the release");
            Assert.IsFalse(_body.Solid, "a spectator has no body");
            Assert.Less(Vector3.Distance(pose, _player.position), 1e-3f, "released at the pose");

            float until = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < until){
                Assert.Less(Vector3.Distance(pose, _player.position), 1e-3f, "stays at the pose, no fall");
                yield return null;
            }

            Assert.AreEqual("Spectator", Mode);
        }

        private ICommandMovement ConsoleMovement(){
            Type type = Type.GetType("Player.PlayerCommands, Assembly-CSharp");
            Assert.IsNotNull(type, "Player.PlayerCommands in the game assembly");
            // An explicit array: a UnityEngine.Object converts to bool and would pick CreateInstance(Type, bool).
            return (ICommandMovement)Activator.CreateInstance(type, new object[]{ _manager });
        }

        private bool PlayerEnabled => (bool)_manager.GetType().GetProperty("PlayerEnabled").GetValue(_manager);
        private string Mode => _modes.GetType().GetProperty("Mode").GetValue(_modes).ToString();
        private string RequestedMode => _modes.GetType().GetProperty("RequestedMode").GetValue(_modes).ToString();

        private void Switch(string mode){
            _modes.GetType().GetMethod("SwitchMovementMode")
                .Invoke(_modes, new[]{ Enum.Parse(_modeType, mode), (object)true });
        }

        private static void Call(MonoBehaviour target, string method){
            MethodInfo info = target.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.Instance);
            Assert.IsNotNull(info, $"{target.GetType().Name}.{method}");
            info.Invoke(target, null);
        }

        private IEnumerator WaitUntilReleased(string failure, float timeout = ReleaseTimeout){
            float deadline = Time.realtimeSinceStartup + timeout;
            while (!PlayerEnabled){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail(failure);
                yield return null;
            }
        }
    }
}
