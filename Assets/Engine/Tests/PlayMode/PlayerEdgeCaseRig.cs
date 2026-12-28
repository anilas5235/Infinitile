using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Engine.Scripts.Commands;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using Engine.Tests.Shared;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The running game for the edge cases of the player's body: the real player moved by its own controllers, further
    ///     bodies of the same kind beside it, a place high over the ground to build in, and <see cref="BodyWatch" /> after every
    ///     frame. Game time runs at 60 frames a second as fast as the PC allows; every wait has a limit in real time.
    /// </summary>
    public abstract class PlayerEdgeCaseRig{
        protected const float Frame = 1f / 60f, HeldLimit = 20f;
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>The corner of four chunks and of two layers of partitions, high over the ground.</summary>
        protected static readonly int3 Middle = new(64, 416, 64);

        private readonly List<string> _faults = new();
        private readonly List<string> _errors = new();
        private readonly List<GameObject> _bodies = new();
        private MonoBehaviour _manager, _walking, _flying;
        private PlayerInput _input;
        private Transform _player;
        private float3 _home;
        private float _seen;
        private (int3 from, int3 to)? _built;

        private protected VoxelWorld World{ get; private set; }
        private protected PlayerBodyView Body{ get; private set; }
        private protected MonoBehaviour Editor{ get; private set; }
        protected Camera Camera{ get; private set; }
        private protected BodyWatch Watch{ get; private set; }

        [UnitySetUp]
        public IEnumerator SetUp(){
            _faults.Clear();
            _errors.Clear();
            yield return PlayModeFixtures.LoadGameScene();
            FindPlayer();
            Application.logMessageReceived += OnLog;
            Time.captureDeltaTime = Frame;
            yield return Released(60f);
            _home = Body.Feet;
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            Application.logMessageReceived -= OnLog;
            Time.captureDeltaTime = 0f;
            Time.timeScale = 1f;
            if (!_player) yield break;
            Steer(0f, 0f);
            foreach (GameObject body in _bodies) Object.Destroy(body);
            _bodies.Clear();
            if (_built is{ } box) Box(box.from, box.to, 0);
            _built = null;
            VoxelWorld.RequestedDrawDistance = 0;
            Submit("mode walk");
            Teleport(_home);
            _input.ActivateInput();
            // The tests after this one find the player free, where it started
            float deadline = Time.realtimeSinceStartup + 30f;
            while (!PlayerEnabled && Time.realtimeSinceStartup < deadline) yield return null;
        }

        /// <summary>The player and the world of the scene that is loaded now.</summary>
        protected void FindPlayer(){
            World = VoxelWorld.Instance;
            _player = PlayModeFixtures.GetPrivateField<Transform>(World, "focus").root;
            Body = new PlayerBodyView(_player);
            _manager = (MonoBehaviour)_player.GetComponent("PlayerManager");
            Editor = (MonoBehaviour)_player.GetComponent("VoxelEditor");
            _walking = (MonoBehaviour)_player.GetComponent("WalkingController");
            _flying = (MonoBehaviour)_player.GetComponentInChildren(TypeOf("FlyController"), true);
            Camera = _player.GetComponentInChildren<Camera>();
            _input = _player.GetComponent<PlayerInput>();
            _input.DeactivateInput(); // nobody at the keyboard takes part
            Watch = NewWatch();
            Watch.Placed(Body.Feet);
            _seen = Time.realtimeSinceStartup;
        }

        private Type TypeOf(string name) => _manager.GetType().Assembly.GetType("Player." + name);

        private void OnLog(string text, string stack, LogType type){
            if (type is LogType.Error or LogType.Exception or LogType.Assert && _errors.Count < 5) _errors.Add("log: " + text.Split('\n')[0]);
        }

        // ── Results ──────────────────────────────────────────────────────────

        private protected void Fault(string lane, string what){
            if (_faults.Count < 30) _faults.Add($"{lane}: {what}");
        }

        private protected void Expect(bool holds, string lane, string what){
            if (!holds) Fault(lane, $"not true: {what} (player at {Body.Feet:F3})");
        }

        /// <summary>Runs one case of several in a test and prints how long it took; an exception names the case.</summary>
        protected IEnumerator Case(string name, IEnumerator routine){
            float start = Time.realtimeSinceStartup;
            int faults = _faults.Count, frames = Watch.Frames;
            Stack<IEnumerator> stack = new();
            stack.Push(routine);
            while (stack.Count > 0 && _faults.Count == faults){
                object current = null;
                bool more;
                try{
                    more = stack.Peek().MoveNext();
                    if (more) current = stack.Peek().Current;
                }
                catch (Exception e){
                    Fault(name, $"{e.GetType().Name}: {e.Message.Split('\n')[0]}");
                    break;
                }

                if (!more) stack.Pop();
                else if (current is IEnumerator inner) stack.Push(inner);
                else yield return current;
            }

            Steer(0f, 0f);
            for (int i = faults; i < _faults.Count; i++)
                if (!_faults[i].StartsWith(name, StringComparison.Ordinal)) _faults[i] = $"{name}: {_faults[i]}";
            TestContext.WriteLine(FormattableString.Invariant($"{name}: {Time.realtimeSinceStartup - start:0.0} s, {Watch.Frames - frames} frames"));
        }

        /// <summary>Fails with everything that was wrong.</summary>
        protected void AllRight(){
            _faults.AddRange(_errors);
            Assert.IsEmpty(_faults, string.Join("\n", _faults));
        }

        // ── Time ─────────────────────────────────────────────────────────────

        private static CollisionShapes Shapes => DataImporter.Instance.VoxelRegistry.CollisionShapes;

        private static string NameOf(ushort id){
            VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
            return registry.TryGet(id, out Voxel voxel) ? $"{voxel.name}#{registry.OrientationOf(id)}" : "voxel " + id;
        }

        private protected static BodyWatch NewWatch() => new(Shapes, new BodyBox(0.3f, 1.8f, 0.55f), HeldLimit, NameOf);

        protected bool PlayerEnabled => (bool)_manager.GetType().GetProperty("PlayerEnabled")!.GetValue(_manager);

        /// <summary>One frame, and a look at the real player after it.</summary>
        protected IEnumerator Next(){
            yield return null;
            float now = Time.realtimeSinceStartup;
            WorldVoxelSource voxels = new(World);
            // A spectator goes through blocks
            bool held = !PlayerEnabled;
            if (held || Body.Solid){
                Watch.Resized(Body.Box);
                if (Watch.See(ref voxels, Body.Feet, held, now - _seen) is{ } fault) Fault("player", fault);
            }
            else Watch.Placed(Body.Feet);

            _seen = now;
        }

        /// <summary>Frames until something is true, for at most this many seconds of game time.</summary>
        protected IEnumerator Until(Func<bool> done, float seconds, string what){
            for (float t = 0f; t < seconds; t += Time.deltaTime){
                if (done()) yield break;
                yield return Next();
            }

            if (!done()) Expect(false, "player", what);
        }

        protected IEnumerator Seconds(float seconds){
            for (float t = 0f; t < seconds; t += Time.deltaTime) yield return Next();
        }

        /// <summary>Waits until the player is free, at most <paramref name="limit" /> seconds of real time.</summary>
        protected IEnumerator Released(float limit = HeldLimit){
            float deadline = Time.realtimeSinceStartup + limit;
            _seen = Time.realtimeSinceStartup;
            while (!PlayerEnabled){
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException($"the player was not free after {limit:0} s, feet {Body.Feet}");
                yield return null;
            }

            _seen = Time.realtimeSinceStartup;
            yield return Next();
        }

        // ── The real player ──────────────────────────────────────────────────

        private protected static T Get<T>(object target, string field) => (T)FieldOf(target, field).GetValue(target);
        private protected static void Set(object target, string field, object value) => FieldOf(target, field).SetValue(target, value);

        private static FieldInfo FieldOf(object target, string field){
            FieldInfo info = target.GetType().GetField(field, Members);
            Assert.IsNotNull(info, $"{target.GetType().Name}.{field}");
            return info;
        }

        /// <summary>What the keys would do: x right, y forward, stored as the input callbacks store it.</summary>
        protected void Steer(float x, float y, bool jump = false, bool sprint = false, bool crouch = false){
            foreach (MonoBehaviour controller in new[]{ _walking, _flying }){
                Set(controller, "_moveInput", new Vector2(x, y));
                Set(controller, "_jumpInput", jump);
                Set(controller, "_sprintInput", sprint);
            }

            Set(_flying, "_crouchInput", crouch);
        }

        private protected MonoBehaviour Controller(bool flying) => flying ? _flying : _walking;

        protected static void Submit(string line){
            if (!CommandConsole.Active.Submit(line)) throw new InvalidOperationException($"{line}: {CommandConsole.Active.Lines[^1].Text}");
        }

        protected void Look(float yaw, float pitch = 0f){
            _player.rotation = Quaternion.Euler(0f, yaw, 0f);
            Camera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
        }

        protected void Teleport(float3 at){
            Submit(string.Format(CultureInfo.InvariantCulture, "teleport {0:F4} {1:F4} {2:F4}", at.x, at.y, at.z));
            Watch.Placed(Body.Feet); // set there; a flying player is not held and may be where nothing is loaded yet
        }

        /// <summary>The player's feet, from <see cref="Middle" />.</summary>
        protected float3 Feet => (float3)Body.Feet - Middle;

        // ── Building ─────────────────────────────────────────────────────────

        protected static ushort Id(string name){
            return name == null ? (ushort)0 : DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);
        }

        /// <summary>Sets one cell the way a player's edit does.</summary>
        protected void Put(int3 at, string name){
            World.SetVoxel(Id(name), new Vector3Int(Middle.x + at.x, Middle.y + at.y, Middle.z + at.z));
        }

        /// <summary>Fills a box of cells in one edit, both corners included.</summary>
        protected void Fill(int3 from, int3 to, string name){
            List<(int3, ushort)> writes = new();
            ushort id = Id(name);
            for (int y = from.y; y <= to.y; y++)
            for (int z = from.z; z <= to.z; z++)
            for (int x = from.x; x <= to.x; x++)
                writes.Add((Middle + new int3(x, y, z), id));
            World.SetVoxels(writes);
        }

        private void Box(int3 from, int3 to, ushort id){
            List<(int3, int, ushort)> runs = new();
            for (int z = from.z; z <= to.z; z++)
            for (int x = from.x; x <= to.x; x++)
                runs.Add((Middle + new int3(x, from.y, z), to.y - from.y + 1, id));
            World.WriteColumns(runs, new List<(int3, int, ushort)>(), out _);
            World.RefreshVoxels(Middle + from, Middle + to);
        }

        /// <summary>Empty room of this half size over a floor whose top is at 0 and a second one whose top is at -3; the player flies over it.</summary>
        protected IEnumerator Room(int half){
            Steer(0f, 0f);
            Submit("mode spectator");
            Teleport(Middle + new float3(0.5f, 20f, 0.5f));
            float deadline = Time.realtimeSinceStartup + 30f;
            while (new[]{ new int3(-half, 0, -half), new int3(-half, 0, half), new int3(half, 0, -half), new int3(half, 0, half) }.Any(c => !World.IsChunkLoaded(Middle + c))){
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("the room's chunks were not loaded");
                yield return null;
            }

            (int3 from, int3 to) = (new int3(-half, -5, -half), new int3(half, 14, half));
            _built = (from, to);
            Box(from, to, 0);
            Box(new int3(-half, -1, -half), new int3(half, -1, half), Id("Stone"));
            Box(new int3(-half, -4, -half), new int3(half, -4, half), Id("Stone"));
        }

        /// <summary>The real player walks at a place in the room.</summary>
        protected IEnumerator Enter(float3 at, string mode = "walk"){
            Submit("mode walk");
            Teleport(Middle + at);
            yield return Released();
            yield return Until(() => Body.Grounded, 1f, "it stands in the room");
            if (mode != "walk") Submit("mode " + mode);
        }

        // ── More bodies ──────────────────────────────────────────────────────

        /// <summary>A body of the player's own class without camera, controllers and hold.</summary>
        private protected sealed class Double{
            public readonly string Name;
            public readonly int3 At; // the lane's middle, from the room's
            public readonly PlayerBodyView Body;
            private readonly BodyWatch _watch;
            public string Fault;

            public Double(GameObject body, string name, int3 at, float3 feet){
                Name = name;
                At = at;
                Body = new PlayerBodyView(body.transform);
                _watch = NewWatch();
                Place(feet);
            }

            /// <summary>The feet, from the lane's middle.</summary>
            public float3 Feet => (float3)Body.Feet - Middle - At;

            public void Place(float3 feet){
                Body.MoveFeetTo(Middle + At + feet);
                _watch.Placed(Middle + At + feet);
            }

            public void Walk(float yaw, float speed, bool jump, float time){
                math.sincos(math.radians(yaw), out float x, out float z);
                Body.Sneak(false); // set down where it is low, it gets up as soon as there is room, as the player does
                _watch.Resized(Body.Box);
                float2 way = speed > 0f ? new float2(x, z) : float2.zero;
                SwimSpeeds swims = new(){ Upright = 3f, Lying = 5.5f, Vertical = 3f, Sinking = 0.5f };
                Body.WalkOrSwim(way * speed, jump, time, swims.For(false, default, way, jump, false));
                WorldVoxelSource voxels = new(VoxelWorld.Instance);
                Fault ??= _watch.See(ref voxels, Body.Feet, false, time);
            }
        }

        private protected Double AddBody(string name, int3 at, float3 feet){
            GameObject body = new("lane " + name);
            _bodies.Add(body);
            Component component = body.AddComponent(TypeOf("PlayerBody"));
            component.GetType().GetProperty("Solid")!.SetValue(component, true);
            return new Double(body, name, at, feet);
        }
    }
}
