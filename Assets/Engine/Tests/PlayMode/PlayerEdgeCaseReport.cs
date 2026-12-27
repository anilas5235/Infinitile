using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Engine.Scripts.Commands;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     Plays the awkward moments of the running game with the real player: edits around the body, every shape, speed and
    ///     long frames, chunks that are not loaded, water, a long flight. The player's own controllers move it, and after every
    ///     frame a check of its own (not the mover's) compares the body with the voxels: never in something solid, never
    ///     below the world, never held for long. Each group writes a table to Temp/edge-cases and fails with its faults.
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class PlayerEdgeCaseReport{
        private const float HalfWidth = 0.3f, Height = 1.8f, Deep = 0.0125f, HeldLimit = 20f, Frame = 1f / 60f;
        private const int Half = 12, Up = 12, Down = 6;
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // The corner of four chunks and of two layers of partitions, high over the ground
        private static readonly int3 Middle = new(64, 416, 64);

        private readonly List<string> _rows = new();
        private readonly List<string> _faults = new();
        private readonly List<string> _problems = new();
        private readonly List<string> _log = new();
        private string _note = "";

        private VoxelWorld _world;
        private Transform _player;
        private PlayerBodyView _body;
        private MonoBehaviour _manager, _editor, _walking, _flying;
        private PlayerInput _input;
        private Camera _camera;
        private float _heldSince = -1f, _longestHold;
        private float3 _last;
        private int _frames, _mouseLogs;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            Application.logMessageReceived += OnLog;
            Find();
            Time.captureDeltaTime = Frame;
            yield return Run(Released(120f));
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            Application.logMessageReceived -= OnLog;
            LogAssert.ignoreFailingMessages = true;
            Time.captureDeltaTime = 0f;
            Time.timeScale = 1f;
            if (!_player) yield break;
            Steer(0f, 0f);
            _world.Regenerate();
            Submit("mode walk");
            Submit("teleport 0.5 200 0.5");
            _input.ActivateInput();
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(PlayModeFixtures.BaselineDrawDistance);
        }

        private void Find(){
            _world = VoxelWorld.Instance;
            _player = PlayModeFixtures.GetPrivateField<Transform>(_world, "focus").root;
            _body = new PlayerBodyView(_player);
            _manager = (MonoBehaviour)_player.GetComponent("PlayerManager");
            _editor = (MonoBehaviour)_player.GetComponent("VoxelEditor");
            _walking = (MonoBehaviour)_player.GetComponent("WalkingController");
            _flying = (MonoBehaviour)_player.GetComponentInChildren(_walking.GetType().Assembly.GetType("Player.FlyController"), true);
            _camera = _player.GetComponentInChildren<Camera>();
            _input = _player.GetComponent<PlayerInput>();
            _input.DeactivateInput();
        }

        private void OnLog(string text, string stack, LogType type){
            // Unity's own mouse events, about a million blocks out where a position has steps larger than the near plane
            if (text.StartsWith("Screen position out of view frustum", StringComparison.Ordinal)){
                _mouseLogs++;
                return;
            }

            if (type is LogType.Error or LogType.Exception or LogType.Assert && _log.Count < 5) _log.Add(text.Split('\n')[0]);
        }

        // ── Running cases ────────────────────────────────────────────────────

        /// <summary>Runs a routine with the ones it yields; an exception ends it and counts as a problem.</summary>
        private IEnumerator Run(IEnumerator routine){
            Stack<IEnumerator> stack = new();
            stack.Push(routine);
            while (stack.Count > 0){
                object current = null;
                bool more;
                try{
                    more = stack.Peek().MoveNext();
                    if (more) current = stack.Peek().Current;
                }
                catch (Exception e){
                    _problems.Add($"{e.GetType().Name}: {e.Message.Split('\n')[0]}");
                    yield break;
                }

                if (!more) stack.Pop();
                else if (current is IEnumerator inner) stack.Push(inner);
                else yield return current;
            }
        }

        private IEnumerator Case(string group, string name, IEnumerator routine){
            LogAssert.ignoreFailingMessages = true; // a new phase of the test starts with it off
            _problems.Clear();
            _log.Clear();
            _mouseLogs = 0;
            _note = "";
            _longestHold = 0f;
            _heldSince = -1f;
            _frames = 0;
            float start = Time.realtimeSinceStartup;
            yield return Run(routine);
            Steer(0f, 0f);
            Time.captureDeltaTime = Frame;
            Time.timeScale = 1f;
            foreach (string line in _log) _problems.Add("log: " + line);
            if (_mouseLogs > 0) _note += $", {_mouseLogs} times Unity's log line of the mouse outside the camera";
            string result = _problems.Count == 0 ? "ok" : "FAULT " + string.Join("; ", _problems.GetRange(0, math.min(4, _problems.Count)));
            string row = string.Format(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3} | {4} frames, {5:0.0} s, held at most {6:0.0} s |",
                group, name, result.Replace('|', '/'), _note, _frames, Time.realtimeSinceStartup - start, _longestHold);
            _rows.Add(row);
            Debug.Log("[edge] " + row);
            if (_problems.Count > 0) _faults.Add($"{group} {name}: {result}");
        }

        private void Finish(string file){
            string folder = Path.Combine(Application.dataPath, "..", "Temp", "edge-cases");
            Directory.CreateDirectory(folder);
            StringBuilder text = new("| Group | Case | Result | Note | Size |\n|---|---|---|---|---|\n");
            foreach (string row in _rows) text.Append(row).Append('\n');
            File.WriteAllText(Path.Combine(folder, file + ".md"), text.ToString());
            Assert.IsEmpty(_faults, string.Join("\n", _faults));
        }

        private void Expect(bool holds, string what){
            if (!holds) _problems.Add($"{what} (feet {Feet.x:F3} {Feet.y:F3} {Feet.z:F3} from the middle)");
        }

        // ── The check after every frame ──────────────────────────────────────

        private static CollisionShapes Shapes => DataImporter.Instance.VoxelRegistry.CollisionShapes;

        /// <summary>The deepest overlap of the body with a box of the world around it, over the smallest axis.</summary>
        private float Depth(float3 feet, out string what, bool intoUnloaded = true){
            what = "";
            float3 min = feet - new float3(HalfWidth, 0f, HalfWidth), max = feet + new float3(HalfWidth, Height, HalfWidth);
            int3 from = (int3)math.floor(min), to = (int3)math.floor(max);
            float deepest = 0f;
            for (int x = from.x; x <= to.x; x++)
            for (int y = from.y; y <= to.y; y++)
            for (int z = from.z; z <= to.z; z++){
                int3 cell = new(x, y, z);
                if (y >= VoxelConstants.ChunkHeight) continue;
                bool known = _world.TryGetVoxel(cell, out ushort id);
                if (!known && y >= 0 && !intoUnloaded) continue;
                int2 range = y < 0 || !known ? Shapes.SolidRange : Shapes.RangeOf(id);
                for (int b = range.x; b < range.x + range.y; b++){
                    CollisionBox box = Shapes.Box(b);
                    float depth = math.cmin(math.min(max, cell + box.Max) - math.max(min, cell + box.Min));
                    if (depth <= deepest) continue;
                    deepest = depth;
                    what = y < 0 ? "the bottom of the world" : known ? NameOf(id) + " at " + cell : "a chunk that is not loaded";
                }
            }

            return deepest;
        }

        private static string NameOf(ushort id){
            VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
            return registry.TryGet(id, out Engine.Scripts.VoxelConfig.Data.Voxel.Voxel so) ? $"{so.name}#{registry.OrientationOf(id)}" : "#" + id;
        }

        private bool PlayerEnabled => (bool)_manager.GetType().GetProperty("PlayerEnabled")!.GetValue(_manager);

        private void Check(){
            _frames++;
            if (!PlayerEnabled){
                if (_heldSince < 0f) _heldSince = Time.realtimeSinceStartup;
                _longestHold = math.max(_longestHold, Time.realtimeSinceStartup - _heldSince);
                return;
            }

            _heldSince = -1f;
            if (!_body.Solid || _problems.Count > 3) return;
            float3 feet = _body.Feet;
            float allowed = math.max(Deep, math.cmax(math.abs(feet)) * 2.5e-7f);
            // A chunk that goes away around a body that stands still is no fault; one it moves into is
            bool moved = math.distance(feet, _last) > 1e-4f;
            _last = feet;
            float depth = Depth(feet, out string what, moved);
            if (depth > allowed) _problems.Add($"frame {_frames}: {depth:F3} deep in {what}, feet {feet.x:F3} {feet.y:F3} {feet.z:F3}");
            if (feet.y < -allowed) _problems.Add($"frame {_frames}: below the world, feet y {feet.y:F3}");
        }

        private IEnumerator Frames(int count){
            for (int i = 0; i < count; i++){
                yield return null;
                Check();
            }
        }

        /// <summary>Frames of game time, whatever a frame's length is.</summary>
        private IEnumerator Seconds(float seconds){
            for (float t = 0f; t < seconds; t += Time.deltaTime){
                yield return null;
                Check();
            }
        }

        private IEnumerator Released(float limit = HeldLimit){
            float deadline = Time.realtimeSinceStartup + limit;
            while (!PlayerEnabled){
                if (Time.realtimeSinceStartup > deadline){
                    _problems.Add($"held for more than {limit:0} s, feet {_body.Feet}");
                    yield break;
                }

                yield return null;
                Check();
            }

            yield return null;
            Check();
        }

        // ── The player ───────────────────────────────────────────────────────

        private void SetField(object target, string field, object value){
            FieldInfo info = target.GetType().GetField(field, Members);
            Assert.IsNotNull(info, field);
            info.SetValue(target, value);
        }

        private T GetField<T>(object target, string field) => (T)target.GetType().GetField(field, Members)!.GetValue(target);

        /// <summary>What the keys would do: x right, y forward, as the input callbacks store it.</summary>
        private void Steer(float x, float y, bool jump = false, bool sprint = false, bool crouch = false){
            foreach (MonoBehaviour controller in new[]{ _walking, _flying }){
                if (!controller) continue;
                SetField(controller, "_moveInput", new Vector2(x, y));
                SetField(controller, "_jumpInput", jump);
                SetField(controller, "_sprintInput", sprint);
            }

            if (_flying) SetField(_flying, "_crouchInput", crouch);
        }

        private static void Submit(string line){
            if (!CommandConsole.Active.Submit(line)) throw new InvalidOperationException($"{line}: {CommandConsole.Active.Lines[^1].Text}");
        }

        private void Look(float yaw, float pitch = 0f){
            _player.rotation = Quaternion.Euler(0f, yaw, 0f);
            _camera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            object look = _player.GetComponentInChildren(_walking.GetType().Assembly.GetType("Player.LookController"), true);
            look?.GetType().GetMethod("SetPitch", Members)?.Invoke(look, new object[]{ pitch });
        }

        private float3 Feet => (float3)_body.Feet - Middle;

        private void TeleportWorld(float3 at){
            Submit(string.Format(CultureInfo.InvariantCulture, "teleport {0:F4} {1:F4} {2:F4}", at.x, at.y, at.z));
            _last = _body.Feet; // set there, not moved: a flying player is not held and waits where it is
        }

        private IEnumerator Teleport(float x, float y, float z){
            TeleportWorld(Middle + new float3(x, y, z));
            yield return Released();
        }

        // ── The place to play in ─────────────────────────────────────────────

        private static ushort Id(string name){
            return name == null ? (ushort)0 : DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);
        }

        private void Set(int x, int y, int z, string name) => Set(x, y, z, Id(name));

        private void Set(int x, int y, int z, ushort id){
            _world.SetVoxel(id, new Vector3Int(Middle.x + x, Middle.y + y, Middle.z + z));
        }

        private void Fill(int3 from, int3 to, string name){
            List<(int3, ushort)> writes = new();
            ushort id = Id(name);
            for (int y = from.y; y <= to.y; y++)
            for (int z = from.z; z <= to.z; z++)
            for (int x = from.x; x <= to.x; x++)
                writes.Add((Middle + new int3(x, y, z), id));
            _world.SetVoxels(writes);
        }

        /// <summary>An empty room over a floor whose top is at 0, a second floor whose top is at -3, the player on the first.</summary>
        private IEnumerator Room(float x = 0.5f, float z = 0.5f, string mode = "walk"){
            Time.captureDeltaTime = Frame;
            Steer(0f, 0f);
            Submit("mode walk");
            if (math.distance(((float3)_body.Feet).xz, ((float3)Middle).xz) > 40f){
                Submit("mode fly");
                TeleportWorld(Middle + new float3(0.5f, Up + 5f, 0.5f));
            }

            float deadline = Time.realtimeSinceStartup + 60f;
            while (!_world.IsChunkLoaded(Middle + new int3(Half, 0, Half)) || !_world.IsChunkLoaded(Middle - new int3(Half, 0, Half))){
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("the room's chunks were not loaded");
                yield return null;
            }

            Fill(new int3(-Half, -Down, -Half), new int3(Half, Up, Half), null);
            Fill(new int3(-Half, -1, -Half), new int3(Half, -1, Half), "Stone");
            Fill(new int3(-Half, -4, -Half), new int3(Half, -4, Half), "Stone");
            Submit("mode walk");
            Look(90f);
            yield return Teleport(x, 0f, z);
            yield return Frames(2);
            Expect(_body.Grounded && math.abs(Feet.y) < 0.01f, "stands in the room at the start");
            if (mode != "walk") Submit("mode " + mode);
        }

        // ── 1 Edits ──────────────────────────────────────────────────────────

        private static readonly string[] Pieces = { "Stone", "StoneSlab", "SinterStairs", "SnowLayer", "Water", "QuartzCluster", "MossCarpet", "Glass" };

        [UnityTest, Timeout(1200000)]
        public IEnumerator G1_Edits(){
            foreach (float2 at in new[]{ new float2(0.5f, 0.5f), new float2(0f, 0f), new float2(0.3f, 0.7f) }){
                string place = $"at {at.x:0.0} {at.y:0.0}";
                yield return Case("1 edits", "break the ground under the feet, " + place, BreakGround(at));
                foreach (string piece in Pieces){
                    yield return Case("1 edits", $"ground becomes {piece}, {place}", GroundBecomes(at, piece));
                    for (int y = 0; y <= 1; y++)
                        yield return Case("1 edits", $"{piece} into the {(y == 0 ? "feet" : "head")}, {place}", PlaceInto(at, piece, y));
                }

                yield return Case("1 edits", "blocks on every side at once, " + place, WallIn(at));
                yield return Case("1 edits", "a filled cube of 7 around the player, " + place, Bury(at, 3, 6));
                yield return Case("1 edits", "a cube of 23 around the player, " + place, Bury(at, 11, 11));
                yield return Case("1 edits", "blocks change every frame while walking, " + place, EditWhileWalking(at));
            }

            yield return Case("1 edits", "the whole chunk column emptied under the player", EmptyColumn());
            yield return Case("1 edits", "the whole chunk column filled around the player", FillColumn());
            Finish("1-edits");
        }

        private IEnumerator BreakGround(float2 at){
            yield return Room(at.x, at.y);
            Fill(new int3(-1, -1, -1), new int3(1, -1, 1), null);
            yield return Seconds(1f);
            Expect(_body.Grounded && math.abs(Feet.y + 3f) < 0.01f, "falls onto the lower floor");
        }

        private IEnumerator GroundBecomes(float2 at, string piece){
            yield return Room(at.x, at.y);
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                Set(x, -1, z, piece);
            yield return Seconds(1f);
            Expect(_body.Grounded && Feet.y is > -3.01f and < 0.01f, "stands afterwards");
            _note = $"feet at {Feet.y:0.000}";
        }

        private IEnumerator PlaceInto(float2 at, string piece, int y){
            yield return Room(at.x, at.y);
            float3 before = Feet;
            Set(0, y, 0, piece);
            yield return Seconds(0.5f);
            Expect(_body.Grounded, "stands afterwards");
            Expect(math.distance(before, Feet) < 2.6f, "stays near");
            _note = $"moved by {Feet.x - before.x:0.00} {Feet.y - before.y:0.00} {Feet.z - before.z:0.00}";
        }

        private IEnumerator WallIn(float2 at){
            yield return Room(at.x, at.y);
            for (int x = -2; x <= 2; x++)
            for (int z = -2; z <= 2; z++)
                if (math.max(math.abs(x), math.abs(z)) == 2)
                    for (int y = 0; y <= 2; y++)
                        Set(x, y, z, "Stone");
            foreach (float yaw in new[]{ 0f, 45f, 90f, 200f, 270f }){
                Look(yaw);
                Steer(0f, 1f, true, true);
                yield return Seconds(1f);
            }

            Expect(math.cmax(math.abs(Feet.xz)) < 2f, "stays between the walls");
        }

        private IEnumerator Bury(float2 at, int radius, int top){
            yield return Room(at.x, at.y);
            Fill(new int3(-radius, 0, -radius), new int3(radius, top, radius), "Stone");
            yield return Seconds(1f);
            Expect(_body.Grounded, "stands afterwards");
            _note = $"feet at {Feet.x:0.00} {Feet.y:0.00} {Feet.z:0.00}, cube up to {top + 1}";
        }

        private IEnumerator EditWhileWalking(float2 at){
            yield return Room(at.x, at.y);
            Random random = new(7);
            for (int i = 0; i < 600; i++){
                if (i % 30 == 0){
                    Look(random.NextFloat(360f));
                    Steer(0f, 1f, random.NextBool(), random.NextBool());
                }

                int3 cell = (int3)math.floor(Feet) + random.NextInt3(new int3(-1, -1, -1), new int3(2, 3, 2));
                if (math.cmax(math.abs(cell.xz)) < Half) Set(cell.x, cell.y, cell.z, random.NextBool() ? null : Pieces[random.NextInt(Pieces.Length)]);
                yield return Frames(1);
                if (math.cmax(math.abs(Feet.xz)) > Half - 2) yield return Teleport(0.5f, 6f, 0.5f);
            }
        }

        private void Column(ushort id){
            List<(int3, int, ushort)> runs = new();
            for (int x = 0; x < VoxelConstants.ChunkWidth; x++)
            for (int z = 0; z < VoxelConstants.ChunkDepth; z++)
                runs.Add((new int3(Middle.x + x, 0, Middle.z + z), VoxelConstants.ChunkHeight, id));
            int3 min = new(Middle.x, 0, Middle.z);
            _world.WriteColumns(runs, new List<(int3, int, ushort)>(), out _);
            _world.RefreshVoxels(min, min + new int3(VoxelConstants.ChunkWidth - 1, VoxelConstants.ChunkHeight - 1, VoxelConstants.ChunkDepth - 1));
        }

        private IEnumerator EmptyColumn(){
            yield return Room(8.5f, 8.5f);
            Column(0);
            yield return Seconds(8f);
            Expect(_body.Grounded && math.abs(_body.Feet.y) < 0.01f, "lands on the bottom of the world");
            Look(90f);
            Steer(0f, 1f, true, true);
            yield return Seconds(6f);
            _note = $"walks on to {_body.Feet}";
        }

        private IEnumerator FillColumn(){
            yield return Room(8.5f, 8.5f);
            Column(Id("Stone"));
            yield return Seconds(1f);
            Expect(_body.Grounded && math.abs(_body.Feet.y - VoxelConstants.ChunkHeight) < 0.01f, "stands on top of it");
            Steer(0f, 1f, true, true);
            yield return Seconds(2f);
            _note = $"feet at {_body.Feet}";
            _world.Regenerate();
        }

        // ── The check itself ─────────────────────────────────────────────────

        /// <summary>A body really in a block, a slab, a chunk that is not loaded or below the world is found, one beside them is not.</summary>
        [UnityTest, Timeout(300000)]
        public IEnumerator G0_TheCheckFindsFaults(){
            yield return Run(Room());
            Set(3, 0, 0, "Stone");
            Set(5, 0, 0, "StoneSlab");
            float3 at = Middle;
            Assert.AreEqual(0f, Depth(at + new float3(0.5f, 0f, 0.5f), out _), 1e-4f, "on the ground");
            Assert.AreEqual(0f, Depth(at + new float3(2.7f, 0f, 0.5f), out _), 1e-4f, "beside the block");
            Assert.AreEqual(0.1f, Depth(at + new float3(2.8f, 0f, 0.5f), out _), 1e-3f, "0.1 in the block");
            Assert.AreEqual(0f, Depth(at + new float3(5.5f, 0.5f, 0.5f), out _), 1e-4f, "on the slab");
            Assert.AreEqual(0.2f, Depth(at + new float3(5.5f, 0.3f, 0.5f), out _), 1e-3f, "0.2 in the slab");
            Assert.Greater(Depth(new float3(90000.5f, 200f, 0.5f), out _), 0.5f, "in a chunk that is not loaded");
            Assert.Greater(Depth(new float3(0.5f, -5f, 0.5f), out _), 0.5f, "below the world");
        }

        // ── 2 Shapes ─────────────────────────────────────────────────────────

        private static readonly string[] Shaped = {
            "StoneSlab", "SinterStairs", "SinterSlab", "TravertineStairs", "SpringFloorSlab", "SnowLayer", "MossCarpet", "LilyPad", "Cactus",
            "LeavesBirch", "QuartzCluster", "GypsumCrystalCluster", "AmethystCluster", "MushroomBrown", "MushroomRed", "BracketFungus", "Icicle",
            "IcicleBase", "IcicleFrustum", "IcicleTip", "PointedDripstone", "PointedDripstoneBase", "PointedDripstoneFrustum", "PointedDripstoneTip",
            "PointedBasalt", "PointedBasaltBase", "CoralBranchPink", "CoralFanPink", "CoralWallFanPink", "CoralBranchDeadPink", "SeaPickle4", "TubeSponge",
            "TubeWorm", "Rock", "RockMossy", "Torch", "Reeds", "Oven", "Workbench", "Glass"
        };

        /// <summary>Every form of the shaped voxels, each once.</summary>
        private static List<ushort> Forms(){
            VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
            List<ushort> forms = new();
            HashSet<ushort> seen = new();
            foreach (string name in Shaped){
                if (!registry.TryGetId("std:" + name, out ushort id)) continue;
                for (int o = 0; o < 64; o++){
                    ushort form = registry.VariantOf(id, (byte)o);
                    if (seen.Add(form)) forms.Add(form);
                }

                for (int layers = 1; layers <= 8; layers++){
                    ushort form = registry.WithLayers(id, layers);
                    if (form != 0 && seen.Add(form)) forms.Add(form);
                }
            }

            return forms;
        }

        [UnityTest, Timeout(3600000)]
        public IEnumerator G2_Shapes(){
            List<ushort> forms = Forms();
            foreach ((string name, float z, int y) in new[]{ ("on the ground", 0.5f, 0), ("on the ground, over its edge", 0.05f, 0), ("at the head", 0.5f, 1), ("overhead", 0.5f, 2) })
                yield return Case("2 shapes", $"run and jump past {forms.Count} forms {name}", Track(forms, z, y));

            foreach (string piece in new[]{ null, "StoneSlab", "SnowLayer", "MossCarpet", "SinterStairs" }){
                yield return Case("2 shapes", $"doorway 2 high with {piece ?? "nothing"} in it", Doorway(piece, 2, piece == null || piece is "SnowLayer" or "MossCarpet"));
                yield return Case("2 shapes", $"doorway 3 high with {piece ?? "nothing"} in it", Doorway(piece, 3, true));
            }

            yield return Case("2 shapes", "gap 1 high", Doorway(null, 1, false));
            yield return Case("2 shapes", "diagonal gap between two blocks", Diagonal());
            yield return Case("2 shapes", "ladder of single blocks", Ladder());
            yield return Case("2 shapes", "passage 1 wide with corners, sprinting", Corners());
            yield return Case("2 shapes", "stairs up and down, sprinting", StairFlight());
            foreach (string piece in new[]{ "Icicle", "PointedDripstone", "HangingRoots" })
                yield return Case("2 shapes", $"jump under hanging {piece}", UnderHanging(piece));
            foreach (int seed in new[]{ 1, 2, 3, 4, 5, 6 })
                yield return Case("2 shapes", $"random forms and keys, seed {seed}", RandomField(forms, (uint)seed, Frame));
            Finish("2-shapes");
        }

        private IEnumerator Track(List<ushort> forms, float z, int y){
            const int perRow = 2 * Half / 2 - 1;
            int blocked = 0;
            for (int first = 0; first < forms.Count; first += perRow){
                yield return Room(-Half + 0.5f, z);
                for (int i = 0; i < perRow && first + i < forms.Count; i++) Set(-Half + 2 + 2 * i, y, 0, forms[first + i]);
                float reached = Feet.x;
                int still = 0;
                for (int frame = 0; frame < 900 && Feet.x < Half - 2; frame++){
                    Steer(0f, 1f, still > 6, frame % 200 > 100);
                    yield return Frames(1);
                    if (Feet.x > reached + 0.01f){
                        reached = Feet.x;
                        still = 0;
                    }
                    else if (++still > 90){
                        // Neither a step nor a jump leads past it: go on behind it
                        blocked++;
                        still = 0;
                        reached = math.floor(Feet.x + HalfWidth) + 1.5f;
                        yield return Teleport(reached, 0f, z);
                    }

                    if (_problems.Count > 0){
                        _note = $"forms from {NameOf(forms[first])}";
                        yield break;
                    }
                }
            }

            _note = $"{blocked} forms stop the way";
        }

        private IEnumerator Doorway(string piece, int height, bool passes){
            foreach (float z in new[]{ 0.5f, 0.32f, 0.68f }){
                yield return Room(-3f, z);
                for (int y = 0; y < 5; y++)
                for (int w = -4; w <= 4; w++)
                    if (w != 0 || y >= height)
                        Set(0, y, w, "Stone");
                if (piece != null) Set(0, 0, 0, piece);
                Steer(0f, 1f, height == 3);
                yield return Seconds(1.5f);
                Expect(Feet.x > 1f == passes, passes ? "gets through" : "does not get through");
            }
        }

        private IEnumerator Diagonal(){
            yield return Room(-1f, -1f);
            for (int y = 0; y < 3; y++){
                Set(0, y, -1, "Stone");
                Set(-1, y, 0, "Stone");
                for (int i = 1; i < 6; i++){
                    Set(i, y, -1 - i, "Stone");
                    Set(-1 - i, y, i, "Stone");
                    Set(i, y, -i, "Stone");
                    Set(-i, y, i, "Stone");
                }
            }

            yield return Teleport(-0.6f, 0f, -0.6f);
            foreach (float yaw in new[]{ 45f, 40f, 50f, 45f }){
                Look(yaw);
                Steer(0f, 1f, true, true);
                yield return Seconds(1.5f);
            }

            Expect(Feet.x + Feet.z < 0.5f, "does not slip through the corner");
        }

        private IEnumerator Ladder(){
            yield return Room(-2f, 0.5f);
            for (int i = 0; i < 5; i++) Set(1 + 2 * i, i, 0, "Stone");
            for (int i = 0; i < 5; i++) Set(2 + 2 * i, i, 0, "Stone");
            Steer(0f, 1f, true);
            float highest = 0f;
            for (int i = 0; i < 300; i++){
                yield return Frames(1);
                highest = math.max(highest, Feet.y);
            }

            Expect(highest > 5f, "climbs the blocks");
            _note = $"up to {highest:0.0}";
        }

        private IEnumerator Corners(){
            yield return Room(-5.5f, 0.5f);
            Fill(new int3(-6, 0, -6), new int3(6, 3, 6), "Stone");
            Fill(new int3(-6, 0, 0), new int3(0, 1, 0), null);
            Fill(new int3(0, 0, 0), new int3(0, 1, 5), null);
            Fill(new int3(0, 0, 5), new int3(5, 1, 5), null);
            yield return Teleport(-5.5f, 0f, 0.5f);
            foreach (float yaw in new[]{ 90f, 0f, 90f }){
                Look(yaw + 20f);
                Steer(0f, 1f, true, true);
                yield return Seconds(1.6f);
            }

            Expect(Feet.x > 4f && Feet.z > 4f, "comes round both corners");
        }

        private IEnumerator StairFlight(){
            yield return Room(-Half + 1f, 0.5f);
            VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
            ushort stairs = Id("SinterStairs");
            // The turn that rises towards +x: high at the far side
            ushort rises = 0, falls = 0;
            for (int o = 0; o < 24; o++){
                ushort form = registry.VariantOf(stairs, (byte)o);
                float near = Top(form, 0.1f), far = Top(form, 0.9f);
                if (Bottom(form) > 0.01f) continue;
                if (near is > 0.4f and < 0.6f && far > 0.9f) rises = form;
                if (far is > 0.4f and < 0.6f && near > 0.9f) falls = form;
            }

            Expect(rises != 0 && falls != 0, "stairs in both directions");
            for (int i = 0; i < 5; i++)
            for (int z = -1; z <= 1; z++){
                Set(-8 + i, i, z, rises);
                Set(1 - i, i, z, falls);
                for (int y = 0; y < i; y++){
                    Set(-8 + i, y, z, "Stone");
                    Set(1 - i, y, z, "Stone");
                }
            }

            for (int z = -1; z <= 1; z++)
            for (int y = 0; y < 5; y++)
                Set(-3, y, z, "Stone");
            float highest = 0f;
            Steer(0f, 1f, false, true);
            for (int i = 0; i < 180; i++){
                yield return Frames(1);
                highest = math.max(highest, Feet.y);
            }

            Expect(highest > 4.9f, $"walks up without a jump, was up to {highest:0.00}");
            Expect(Feet.x > 2f && Feet.y < 0.01f, "and down on the other side");
        }

        private static float Top(ushort id, float x){
            float top = 0f;
            int2 range = Shapes.RangeOf(id);
            for (int b = range.x; b < range.x + range.y; b++){
                CollisionBox box = Shapes.Box(b);
                if (box.Min.x <= x && box.Max.x >= x && box.Min.z <= 0.1f && box.Max.z >= 0.9f) top = math.max(top, box.Max.y);
            }

            return top;
        }

        private static float Bottom(ushort id){
            float bottom = 1f;
            int2 range = Shapes.RangeOf(id);
            for (int b = range.x; b < range.x + range.y; b++) bottom = math.min(bottom, Shapes.Box(b).Min.y);
            return bottom;
        }

        private IEnumerator UnderHanging(string piece){
            yield return Room(-3f, 0.5f);
            VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
            for (int x = -2; x <= 6; x++){
                Set(x, 3, 0, "Stone");
                Set(x, 2, 0, registry.VariantOf(Id(piece), (byte)(4 + (x & 3))));
            }

            Steer(0f, 1f, true);
            yield return Seconds(4f);
            Steer(0f, 1f);
            yield return Seconds(1f);
            _note = $"feet at {Feet.x:0.0}";
        }

        private IEnumerator RandomField(List<ushort> forms, uint seed, float frame){
            yield return Room();
            Random random = new(seed * 7919);
            for (int x = -Half + 1; x < Half; x++)
            for (int z = -Half + 1; z < Half; z++)
            for (int y = 0; y < 4; y++)
                if (math.max(math.abs(x), math.abs(z)) > 1 && random.NextFloat() < 0.25f)
                    Set(x, y, z, random.NextInt(3) == 0 ? Id("Stone") : forms[random.NextInt(forms.Count)]);
            for (int i = 0; i < 1500; i++){
                Time.captureDeltaTime = random.NextInt(40) == 0 && frame > Frame ? 0.5f : frame;
                if (i % 25 == 0){
                    Look(random.NextFloat(360f));
                    Steer(random.NextFloat(-1f, 1f), 1f, random.NextInt(3) > 0, random.NextBool());
                }

                yield return Frames(1);
                if (math.cmax(math.abs(Feet.xz)) > Half - 1.5f || Feet.y < -3.5f) yield return Teleport(0.5f, 6f, 0.5f);
                if (_problems.Count > 0) yield break;
            }
        }

        // ── 3 Speed ──────────────────────────────────────────────────────────

        [UnityTest, Timeout(1800000)]
        public IEnumerator G3_Speed(){
            List<ushort> forms = Forms();
            foreach (float frame in new[]{ 1f / 240f, Frame, 0.1f, 0.5f }){
                string rate = $"{1f / frame:0} fps";
                yield return Case("3 speed", $"fall from 1000 onto the floor, {rate}", Fall(null, 0f, frame));
                yield return Case("3 speed", $"fall from 1000 onto one snow layer in the air, {rate}", Fall("SnowLayer", 4.125f, frame));
                yield return Case("3 speed", $"sprint against a wall, {rate}", RunAgainst(frame));
                yield return Case("3 speed", $"walk along a wall and jump, {rate}", AlongWall(frame));
                yield return Case("3 speed", $"jump under a ceiling 2 high, {rate}", LowCeiling(frame));
                yield return Case("3 speed", $"fly sprinting into a wall, a slab floor and a corner, {rate}", FlyInto(frame));
                yield return Case("3 speed", $"walk up a slab and a snow layer, {rate}", StepUp(frame));
            }

            yield return Case("3 speed", "random forms at 10 fps with frames of 0.5 s", RandomField(forms, 11, 0.1f));
            yield return Case("3 speed", "random forms at 30 fps with frames of 0.5 s", RandomField(forms, 12, 1f / 30f));
            foreach (string mode in new[]{ "fly", "spectator" })
                yield return Case("3 speed", $"from {mode} to walking inside rock", InsideRock(mode));
            yield return Case("3 speed", "from spectator to flying inside rock", InsideRock("spectator", "fly"));
            Finish("3-speed");
        }

        private IEnumerator Fall(string onto, float expected, float frame){
            yield return Room();
            if (onto != null) Set(0, 4, 0, onto);
            Submit("mode spectator");
            TeleportWorld(new float3(Middle.x + 0.5f, 1000f, Middle.z + 0.5f));
            yield return Released();
            Time.captureDeltaTime = frame;
            Submit("mode walk");
            for (float t = 0f; t < 12f && !(_body.Grounded && Feet.y < 100f); t += frame) yield return Frames(1);
            Expect(math.abs(Feet.y - expected) < 0.01f, $"lands at {expected}");
        }

        private IEnumerator RunAgainst(float frame){
            yield return Room(-5.5f, 0.5f);
            Fill(new int3(2, 0, -5), new int3(2, 4, 5), "Stone");
            Time.captureDeltaTime = frame;
            Steer(0f, 1f, false, true);
            yield return Seconds(3f);
            Expect(math.abs(Feet.x - 1.7f) < 0.012f && Feet.y < 0.01f, "stands at the wall");
        }

        private IEnumerator AlongWall(float frame){
            yield return Room(-9f, 1.31f);
            Fill(new int3(-10, 0, 0), new int3(10, 4, 0), "Stone");
            Time.captureDeltaTime = frame;
            Look(100f);
            Steer(0f, 1f, true, true);
            yield return Seconds(1.6f);
            Expect(Feet.x > -1f, "slides along the wall");
        }

        private IEnumerator LowCeiling(float frame){
            yield return Room(-5f, 0.5f);
            Fill(new int3(-6, 2, -2), new int3(8, 2, 2), "Stone");
            Time.captureDeltaTime = frame;
            Steer(0f, 1f, true, false);
            yield return Seconds(2f);
            Expect(Feet.x > 4f, "goes on under the ceiling");
        }

        private IEnumerator FlyInto(float frame){
            yield return Room(-5.5f, 0.5f, "fly");
            Fill(new int3(4, 0, -6), new int3(4, 8, 6), "Stone");
            Fill(new int3(-6, 0, 5), new int3(4, 8, 5), "Stone");
            Time.captureDeltaTime = frame;
            Look(90f);
            Steer(0f, 1f, false, true);
            yield return Seconds(2f);
            Expect(math.abs(Feet.x - 3.7f) < 0.012f, "stops at the wall");
            Look(45f);
            yield return Seconds(2f);
            Expect(math.abs(Feet.x - 3.7f) < 0.012f && math.abs(Feet.z - 4.7f) < 0.012f, "stops in the corner");
            Steer(0f, 0f, true, true);
            yield return Seconds(0.3f);
            Steer(0f, 0f, false, true, true);
            yield return Seconds(4f);
            Expect(math.abs(Feet.y) < 0.012f, "comes down onto the floor");
        }

        private IEnumerator StepUp(float frame){
            yield return Room(-4f, 0.5f);
            Set(0, 0, 0, "SnowLayer");
            Set(1, 0, 0, "StoneSlab");
            Set(2, 0, 0, "Stone");
            Time.captureDeltaTime = frame;
            Steer(0f, 1f);
            for (float t = 0f; t < 3f && Feet.x < 2.4f; t += frame) yield return Frames(1);
            Expect(Feet.x >= 2.4f, "walks over the layer, the slab and the block");
        }

        private IEnumerator InsideRock(string from, string to = "walk"){
            yield return Room(0.5f, 0.5f, from);
            Fill(new int3(-4, 0, -4), new int3(4, 8, 4), "Stone");
            if (from == "spectator"){
                TeleportWorld(Middle + new float3(0.4f, 3.3f, 0.6f));
                yield return Released();
            }

            Submit("mode " + to);
            yield return Seconds(1f);
            Expect(Depth(_body.Feet, out _) < Deep, "is set free");
            _note = $"feet at {Feet.x:0.00} {Feet.y:0.00} {Feet.z:0.00}, rock up to 9";
        }

        // ── 4 World ──────────────────────────────────────────────────────────

        [UnityTest, Timeout(3600000)]
        public IEnumerator G4_World(){
            foreach (float3 at in new[]{
                         new float3(3000.5f, 200f, -4000.5f), new float3(-2512f, 300f, -960f), new float3(-32f, 511.5f, -64f), new float3(1600.2f, 700f, 1600.9f),
                         new float3(-5000.7f, 0f, 5000.3f), new float3(7000.5f, 40f, 7000.5f), new float3(100000.5f, 180f, -100000.5f), new float3(-900000.5f, 180f, 900000.5f)
                     })
                yield return Case("4 world", $"teleport to {at.x} {at.y} {at.z}, walk", Go(at));
            yield return Case("4 world", "set below the world without the console", BelowTheWorld());
            yield return Case("4 world", "teleport back to the middle of the world", Go(new float3(0.5f, 250f, 0.5f)));
            foreach (string target in new[]{ "river", "cave", "Jungle", "Ocean", "peak", "Swamp", "Desert", "sea_cave", "active_volcano" })
                yield return Case("4 world", $"goto {target}, walk and jump", Goto(target));
            foreach (float speed in new[]{ 100f, 1000f }){
                yield return Case("4 world", $"fly {2 * speed} blocks/s near the ground into chunks that are not loaded", Outrun("fly", speed));
                yield return Case("4 world", $"walk {1.5f * speed} blocks/s into chunks that are not loaded", Outrun("walk", speed));
            }

            foreach (string how in new[]{ "walking", "falling", "flying", "in water" })
                yield return Case("4 world", $"draw distance 6 to 3 to 8 to 6 while {how}", Redraw(how));
            foreach (string how in new[]{ "walking", "falling", "flying", "in water" })
                yield return Case("4 world", $"another seed while {how}, without a hold", Reseed(how));
            yield return Case("4 world", "regen from the console while walking", Regen());
            yield return Case("4 world", "leave and load the world again", Reload());
            Finish("4-world");
        }

        private IEnumerator Go(float3 at){
            Submit("mode walk");
            Look(135f);
            TeleportWorld(at);
            yield return Released();
            yield return Wander(6f);
            _note = $"ends at {_body.Feet}";
        }

        private IEnumerator Wander(float seconds){
            Random random = new(5);
            for (float t = 0f; t < seconds; t += 0.5f){
                Look(random.NextFloat(360f));
                Steer(0f, 1f, random.NextBool(), true);
                yield return Seconds(0.5f);
            }

            Steer(0f, 0f);
        }

        private IEnumerator BelowTheWorld(){
            Submit("mode walk");
            _body.MoveTo(new Vector3(_body.Feet.x, -20f, _body.Feet.z));
            yield return Seconds(1f);
            Expect(_body.Feet.y > -0.01f, "comes back into the world");
            _note = $"ends at {_body.Feet}";
        }

        private IEnumerator Goto(string target){
            Submit("mode walk");
            Submit("goto " + target);
            yield return Released(45f);
            float3 start = _body.Feet;
            yield return Wander(5f);
            _note = $"from {start} to {_body.Feet}";
        }

        private float GroundAt(float3 at){
            for (int y = VoxelConstants.ChunkHeight - 1; y > 0; y--)
                if (_world.TryGetVoxel(new int3((int)math.floor(at.x), y, (int)math.floor(at.z)), out ushort id) && Shapes.RangeOf(id).y > 0)
                    return y + 1;
            return 0f;
        }

        private bool NextIsLoaded() => _world.IsChunkLoaded((int3)math.floor((float3)_body.Feet + new float3(HalfWidth + 0.1f, 0f, 0f)));

        /// <summary>Over the ground of the next column: a cliff is no fault.</summary>
        private void LiftOverTheGround(){
            float3 feet = _body.Feet;
            float ground = math.max(GroundAt(feet), GroundAt(feet + new float3(HalfWidth + 0.5f, 0f, 0f)));
            _body.MoveTo(new Vector3(feet.x, math.max(ground, feet.y) + 1f, feet.z));
        }

        private IEnumerator Outrun(string mode, float speed){
            Submit("mode walk");
            TeleportWorld(new float3(2000.5f, 200f, 2000.5f));
            yield return Released(45f);
            MonoBehaviour controller = mode == "fly" ? _flying : _walking;
            float before = GetField<float>(controller, "moveSpeed");
            Submit("mode " + mode);
            SetField(controller, "moveSpeed", speed);
            try{
                Look(90f);
                float start = _body.Feet.x;
                int waited = 0, lifted = 0;
                for (int i = 0; i < 900; i++){
                    float x = _body.Feet.x;
                    Steer(0f, 1f, mode == "walk" || i % 60 < 20, true);
                    yield return Frames(1);
                    if (math.abs(_body.Feet.x - x) > 1e-3f) continue;
                    if (NextIsLoaded()){
                        LiftOverTheGround();
                        lifted++;
                    }
                    else waited++;
                }

                SetField(controller, "moveSpeed", before);
                float stopped = _body.Feet.x;
                float deadline = Time.realtimeSinceStartup + 30f;
                while (_body.Feet.x < stopped + 3f && Time.realtimeSinceStartup < deadline){
                    float x = _body.Feet.x;
                    Steer(0f, 1f, true, true);
                    yield return Frames(1);
                    if (math.abs(_body.Feet.x - x) < 1e-3f && NextIsLoaded()) LiftOverTheGround();
                }

                _note = $"{stopped - start:0} blocks, stopped by a chunk that is not loaded in {waited} frames, lifted over a cliff {lifted} times";
                Expect(_body.Feet.x >= stopped + 3f, "goes on once the chunks are there");
            }
            finally{
                SetField(controller, "moveSpeed", before);
            }
        }

        private IEnumerator Prepare(string how){
            Submit("mode walk");
            if (how == "in water") Submit("goto Ocean");
            else TeleportWorld(new float3(-1500.5f, 200f, 800.5f));
            yield return Released(45f);
            if (how is "falling" or "flying"){
                Submit("mode fly");
                TeleportWorld((float3)_body.Feet + new float3(0f, 100f, 0f));
                yield return Released();
                if (how == "falling") Submit("mode walk");
            }

            Look(60f);
            Steer(0f, 1f, how == "flying", true);
            yield return Seconds(0.5f);
        }

        private IEnumerator Redraw(string how){
            yield return Prepare(how);
            int original = _world.DrawDistance;
            foreach (int distance in new[]{ 3, 8, original }){
                float3 before = _body.Feet;
                if (!_world.ChangeDrawDistance(distance)) throw new InvalidOperationException("no change");
                Expect(!PlayerEnabled, "held at once");
                yield return Released(45f);
                Expect(math.distance(before, _body.Feet) < 1.5f, $"goes on where it was ({distance}), was at {before}");
                yield return Seconds(1f);
            }

            Steer(0f, 0f);
            VoxelWorld.RequestedDrawDistance = 0;
            _note = $"ends at {_body.Feet}";
        }

        private IEnumerator Reseed(string how){
            yield return Prepare(how);
            int seed = _world.Settings.Seed;
            try{
                foreach (int other in new[]{ seed + 1, seed + 77, seed }){
                    _world.Settings.Seed = other;
                    _world.Regenerate();
                    int stood = 0;
                    float deadline = Time.realtimeSinceStartup + 45f;
                    float3 last = _body.Feet;
                    while (stood < 30){
                        if (Time.realtimeSinceStartup > deadline){
                            _problems.Add($"does not move again after seed {other}");
                            break;
                        }

                        yield return Frames(1);
                        if (math.distance(last, _body.Feet) > 1e-4f) stood++;
                        last = _body.Feet;
                        Steer(0f, 1f, true, true);
                    }

                    yield return Seconds(1f);
                }
            }
            finally{
                _world.Settings.Seed = seed;
            }

            _note = $"ends at {_body.Feet}, ground {GroundAt(_body.Feet)}";
        }

        private IEnumerator Regen(){
            yield return Prepare("walking");
            Submit("regen");
            yield return Released(45f);
            yield return Wander(3f);
        }

        private IEnumerator Reload(){
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(4);
            Find();
            yield return Released(60f);
            _note = $"starts at {_body.Feet}, ground {GroundAt(_body.Feet)}";
            yield return Wander(5f);
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(PlayModeFixtures.BaselineDrawDistance);
            Find();
            yield return Released(60f);
            yield return Wander(3f);
        }

        // ── 5 Water, 6 what physics did ──────────────────────────────────────

        [UnityTest, Timeout(1200000)]
        public IEnumerator G5_WaterAndTheRest(){
            foreach (int depth in new[]{ 1, 2, 3 }) yield return Case("5 water", $"into a pool {depth} deep and out", Pool(depth));
            yield return Case("5 water", "through a pool under a ceiling", PoolUnderCeiling());
            yield return Case("5 water", "through a waterfall 1 thick", Waterfall());
            yield return Case("6 rest", "the frame and picking hit what is in front", Picking());
            yield return Case("6 rest", "placing against oneself", PlacingAround());
            yield return Case("6 rest", "the camera's near plane stays out of walls and ceilings", CameraInWalls());
            yield return Case("6 rest", "time scale 0 in a walk, a fall and a teleport", TimeScaleZero());
            yield return Case("6 rest", "nothing of Unity's physics is left in the scene", NoPhysics());
            Finish("5-water-6-rest");
        }

        private IEnumerator Pool(int depth){
            yield return Room(-6f, 0.5f);
            Fill(new int3(-3, -1, -3), new int3(3, -1, 3), "Water");
            if (depth > 1) Fill(new int3(-3, -depth, -3), new int3(3, -2, 3), "Water");
            if (depth < 3) Fill(new int3(-3, -depth - 1, -3), new int3(3, -depth - 1, 3), "Stone");
            Steer(0f, 1f);
            yield return Seconds(2f);
            Expect(math.abs(Feet.y + depth) < 0.01f, "stands on the pool's ground");
            Steer(0f, 1f, true);
            yield return Seconds(3f);
            _note = Feet.x > 4f ? "gets out with a jump" : "cannot get out with a jump";
        }

        private IEnumerator PoolUnderCeiling(){
            yield return Room(-6f, 0.5f);
            Fill(new int3(-3, -3, -1), new int3(3, -1, 1), "Water");
            Fill(new int3(-1, -1, -1), new int3(1, -1, 1), "Stone");
            Steer(0f, 1f);
            yield return Seconds(1f);
            Steer(0f, 1f, true);
            yield return Seconds(3f);
            Expect(Feet.x > 2f, "comes through below");
        }

        private IEnumerator Waterfall(){
            yield return Room(-4f, 0.5f);
            Fill(new int3(0, 0, -4), new int3(0, 8, 4), "Water");
            Steer(0f, 1f);
            yield return Seconds(1.5f);
            Expect(Feet.x > 2f, "walks through");
        }

        private bool TryLook(out VoxelHit hit){
            object[] arguments = { null };
            bool seen = (bool)_editor.GetType().GetMethod("TryGetLookedAt", Members)!.Invoke(_editor, arguments);
            hit = seen ? (VoxelHit)arguments[0] : default;
            return seen;
        }

        private bool Do(string method) => (bool)_editor.GetType().GetMethod(method, Members)!.Invoke(_editor, null);

        private IEnumerator Picking(){
            yield return Room(0.5f, 0.5f);
            foreach (string piece in new[]{ "Stone", "StoneSlab", "SinterStairs", "Fern", "QuartzCluster", "Torch" }){
                Set(2, 1, 0, piece);
                Look(90f, 5f);
                yield return Frames(2);
                if (TryLook(out VoxelHit hit)) Expect(math.all(hit.Cell == Middle + new int3(2, 1, 0)), $"{piece} is seen, was {hit.Cell - Middle}");
                else if (piece == "Stone") Expect(false, "the block is seen");
                Set(2, 1, 0, null);
            }

            Set(2, 1, 0, "Stone");
            yield return Frames(1);
            Expect(Do("TryBreak"), "breaks the block");
            Expect(_world.GetVoxel(Middle + new int3(2, 1, 0)) == 0, "it is gone");
        }

        private IEnumerator PlacingAround(){
            foreach (string piece in Pieces){
                yield return Room(0.5f, 0.5f);
                for (int pitch = -75; pitch <= 75; pitch += 25)
                for (int yaw = 0; yaw < 360; yaw += 45){
                    Look(yaw, pitch);
                    SetField(_editor, "voxelId", Id(piece));
                    float before = Feet.y;
                    Do("TryPlace");
                    yield return Frames(1);
                    // A layer or a carpet under the feet lifts the player by one layer at a time, nothing else moves it
                    if (Feet.y > before + 0.151f || math.cmax(math.abs(Feet.xz - 0.5f)) > 0.01f)
                        Expect(false, $"{piece} moves the player, was at {before:F3}");
                }

                if (Feet.y > 0.001f) _note += $"{piece} lifts to {Feet.y:0.000} ";
            }
        }

        private IEnumerator CameraInWalls(){
            yield return Room(0.5f, 0.5f);
            Fill(new int3(-3, 0, -3), new int3(3, 4, 3), "Stone");
            Fill(new int3(0, 0, 0), new int3(0, 1, 0), null);
            yield return Teleport(0.5f, 0f, 0.5f);
            foreach (float yaw in new[]{ 0f, 45f, 90f, 135f, 180f, 225f, 270f, 315f }){
                Look(yaw);
                Steer(0f, 1f, true);
                yield return Seconds(0.4f);
                foreach (float pitch in new[]{ -85f, -45f, 0f, 45f, 85f }){
                    Look(yaw, pitch);
                    yield return null;
                    Vector3[] corners = new Vector3[4];
                    foreach (float aspect in new[]{ 16f / 9f, 21f / 9f, 32f / 9f }){
                        float half = _camera.nearClipPlane * math.tan(math.radians(_camera.fieldOfView * 0.5f));
                        for (int c = 0; c < 4; c++)
                            corners[c] = _camera.transform.TransformPoint(new Vector3((c & 1) == 0 ? -half * aspect : half * aspect, (c & 2) == 0 ? -half : half, _camera.nearClipPlane));
                        foreach (Vector3 corner in corners){
                            int3 cell = (int3)math.floor((float3)corner);
                            if (_world.TryGetVoxel(cell, out ushort id) && Shapes.RangeOf(id).y > 0 && _problems.Count < 3)
                                _problems.Add($"aspect {aspect:0.00}, yaw {yaw}, pitch {pitch}: a corner of the near plane is in {NameOf(id)}");
                        }
                    }
                }
            }
        }

        private IEnumerator TimeScaleZero(){
            yield return Room(-5f, 0.5f);
            Steer(0f, 1f, true, true);
            yield return Seconds(0.3f);
            Time.captureDeltaTime = 0f;
            Time.timeScale = 0f;
            float3 before = _body.Feet;
            for (int i = 0; i < 30; i++) yield return Frames(1);
            Expect(math.distance(before, _body.Feet) < 1e-4f, "stands still in the air");
            Set((int)math.floor(Feet.x), (int)math.floor(Feet.y), 0, "Stone");
            for (int i = 0; i < 5; i++) yield return null;
            Time.timeScale = 1f;
            yield return Frames(3);
            TeleportWorld(Middle + new float3(3.5f, 0f, 3.5f));
            Time.timeScale = 0f;
            for (int i = 0; i < 60; i++) yield return null;
            _note = PlayerEnabled ? "a teleport ends at time scale 0" : "a teleport waits until time runs again";
            Time.timeScale = 1f;
            yield return Released();
        }

        private IEnumerator NoPhysics(){
            yield return null;
            Expect(Object.FindFirstObjectByType<Collider>() == null, "no collider");
            Expect(Object.FindFirstObjectByType<Rigidbody>() == null, "no rigidbody");
            Expect(Physics.simulationMode == SimulationMode.Script, "no steps");
        }

        // ── 7 A long flight ──────────────────────────────────────────────────

        [UnityTest, Timeout(3600000)]
        public IEnumerator G7_LongFlight(){
            yield return Case("7 flight", "10 minutes of game time at 40 blocks/s, then compare with a fresh world", LongFlight());
            Finish("7-flight");
        }

        private Dictionary<(int, int3), int> Points(){
            Dictionary<(int, int3), int> points = new();
            RenderBufferManager[] layers = PlayModeFixtures.GetPrivateField<RenderBufferManager[]>(VoxelWorldRenderer.Instance, "_layers");
            int3 focus = _world.Focus.Pos;
            for (int l = 0; l < layers.Length; l++)
                foreach (KeyValuePair<int3, AllocInfo> pair in PlayModeFixtures.GetPrivateField<Dictionary<int3, AllocInfo>>(layers[l], "_partitionAllocations"))
                    if (_world.Settings.Chunk.DrawDistance >= math.cmax(math.abs(pair.Key - focus)))
                        points[(l, pair.Key)] = pair.Value.PointCount;
            return points;
        }

        private IEnumerator Idle(float limit = 120f){
            float deadline = Time.realtimeSinceStartup + limit;
            int quiet = 0;
            while (quiet < 20){
                quiet = _world.PipelineIdle && VoxelWorldRenderer.Instance.InFlightBuildCount == 0 ? quiet + 1 : 0;
                if (Time.realtimeSinceStartup > deadline){
                    _problems.Add($"the world was not built within {limit:0} s");
                    yield break;
                }

                yield return null;
            }
        }

        private static string Memory(){
            GC.Collect();
            return string.Format(CultureInfo.InvariantCulture, "{0:0} + {1:0} MB", GC.GetTotalMemory(true) / 1048576.0,
                UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / 1048576.0);
        }

        private IEnumerator LongFlight(){
            Submit("mode fly");
            TeleportWorld(new float3(-3000.5f, 260f, 1200.5f));
            yield return Released(45f);
            yield return Idle();
            StringBuilder memory = new(Memory());
            Random random = new(3);
            for (int leg = 0; leg < 60; leg++){
                Look(leg * 6f + random.NextFloat(-20f, 20f));
                for (int i = 0; i < 600; i++){
                    float over = _body.Feet.y - 230f;
                    Steer(0f, 1f, over < 0f || _body.Feet.y < 200f, true, over > 60f);
                    yield return Frames(1);
                }

                if (leg % 10 == 9) memory.Append(" / ").Append(Memory());
            }

            Steer(0f, 0f);
            yield return null;
            yield return Idle();
            Dictionary<(int, int3), int> flown = Points();
            _world.Regenerate();
            yield return null;
            yield return Idle();
            Dictionary<(int, int3), int> fresh = Points();
            int missing = 0, other = 0, extra = 0;
            string first = "";
            foreach (KeyValuePair<(int, int3), int> pair in fresh)
                if (!flown.TryGetValue(pair.Key, out int count)){
                    missing++;
                    if (first == "") first = $"layer {pair.Key.Item1} at {pair.Key.Item2}, {pair.Value} points";
                }
                else if (count != pair.Value) other++;
            foreach ((int, int3) key in flown.Keys)
                if (!fresh.ContainsKey(key)) extra++;
            Expect(missing + other + extra == 0, $"{missing} pieces missing, {other} with another number of points, {extra} too many; first {first}");
            _note = $"{fresh.Count} pieces compared; memory at the start and every 100 s: {memory}";
        }
    }
}
