using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The awkward moments of the player's body that need the running world: real edits around it, chunks that come and go,
    ///     a world built anew under it. What the mover alone decides is in the EditMode fixture <c>BodyEdgeCaseTests</c>. Many
    ///     bodies share one world where they can, each in a lane of its own; a failure names the lane. The long ones run in the
    ///     daily run.
    /// </summary>
    [Category(PlayModeTestTiers.Body)]
    public class PlayerEdgeCaseTests : PlayerEdgeCaseRig{
        private static readonly string[] Pieces = { "Stone", "StoneSlab", "SinterStairs", "SnowLayer", "Water", "QuartzCluster", "MossCarpet", "Glass" };

        // ── Many bodies at once ──────────────────────────────────────────────

        /// <summary>
        ///     81 bodies in one room, all edited in the same frame: the ground breaks or becomes something else, something appears in
        ///     the feet or the head, walls close in, a cube fills up around the body. The first ones stand on the corners and
        ///     borders of chunks.
        /// </summary>
        [UnityTest, Timeout(120000)]
        public IEnumerator Edits_AroundManyBodies(){
            const int apart = 8, side = 4;
            yield return Case("room", Room(side * apart + apart / 2));
            List<int3> places = new();
            for (int x = -side; x <= side; x++)
            for (int z = -side; z <= side; z++)
                places.Add(new int3(x * apart, 0, z * apart));
            // Chunks are 32 wide: those on a corner of four first, then those on a border
            places = places.OrderBy(p => (p.x % 32 == 0 ? 0 : 1) + (p.z % 32 == 0 ? 0 : 1)).ToList();

            List<(Double body, Action edit, Func<float3, string> end)> lanes = new();
            foreach (float2 stand in new[]{ new float2(0f, 0f), new float2(0.5f, 0.5f), new float2(0.3f, 0.7f) }){
                void Lane(string name, Action<int3> edit, Func<float3, string> end){
                    int3 at = places[lanes.Count];
                    lanes.Add((AddBody($"{name} at {stand.x} {stand.y}", at, new float3(stand.x, 0f, stand.y)), () => edit(at), end));
                }

                Func<float3, string> stays = feet => math.distance(feet, new float3(stand.x, 0f, stand.y)) < 2.6f ? null : "far away";
                Lane("the ground breaks", at => Fill(at + new int3(-1, -1, -1), at + new int3(1, -1, 1), null), feet => math.abs(feet.y + 3f) < 0.01f ? null : "not on the lower floor");
                foreach (string piece in Pieces){
                    Lane($"the ground becomes {piece}", at => Fill(at + new int3(-1, -1, -1), at + new int3(1, -1, 1), piece), feet => feet.y is > -3.01f and < 0.01f ? null : "at the wrong height");
                    Lane($"{piece} in the feet", at => Put(at, piece), stays);
                    Lane($"{piece} in the head", at => Put(at + new int3(0, 1, 0), piece), stays);
                }

                Lane("walls close in", at => {
                    foreach ((int3 from, int3 to) in new[]{ (new int3(-2, 0, -2), new int3(2, 2, -2)), (new int3(-2, 0, 2), new int3(2, 2, 2)), (new int3(-2, 0, -2), new int3(-2, 2, 2)), (new int3(2, 0, -2), new int3(2, 2, 2)) })
                        Fill(at + from, at + to, "Stone");
                }, feet => math.cmax(math.abs(feet.xz)) < 2f ? null : "outside the walls");
                Lane("a cube fills up", at => Fill(at + new int3(-3, 0, -3), at + new int3(3, 6, 3), "Stone"), feet => math.abs(feet.y - 7f) < 0.01f ? null : "not on top of it");
            }

            for (int i = 0; i < 3; i++){
                foreach ((Double body, _, _) in lanes) body.Walk(0f, 0f, false, Frame);
                yield return null;
            }

            foreach ((Double body, _, _) in lanes)
                if (!body.Body.Grounded || math.abs(body.Feet.y) > 0.01f) Fault(body.Name, $"does not stand at the start, {body.Feet}");
            foreach ((_, Action edit, _) in lanes) edit();
            // Two seconds, a few steps of every body in each frame; the ones between walls run and jump against them
            for (int step = 0; step < 120; step++){
                foreach ((Double body, _, _) in lanes){
                    bool runs = body.Name.StartsWith("walls", StringComparison.Ordinal);
                    body.Walk(step * 3f, runs ? 9f : 0f, runs, Frame);
                }

                if (step % 4 == 3) yield return null;
            }

            foreach ((Double body, _, Func<float3, string> end) in lanes){
                string wrong = body.Fault ?? (body.Name.StartsWith("walls", StringComparison.Ordinal) || body.Body.Grounded ? end(body.Feet) : "does not stand at the end");
                if (wrong != null) Fault(body.Name, $"{wrong}, feet {body.Feet}");
            }

            AllRight();
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator BlocksChange_AroundRunningBodies(){
            yield return BlocksChange(400, 1);
        }

        [UnityTest, Timeout(900000)]
        [Category(PlayModeTestTiers.Slow), Explicit(PlayModeTestTiers.SlowReason)]
        public IEnumerator BlocksChange_AroundRunningBodies_Long(){
            yield return BlocksChange(10000, 101);
        }

        /// <summary>Nine bodies run and jump, and in every step a block appears or vanishes in or beside each, as an edit of the player.</summary>
        private IEnumerator BlocksChange(int steps, uint firstSeed){
            const int apart = 24;
            yield return Case("room", Room(36));
            List<(Double body, uint seed)> lanes = new();
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++){
                uint seed = firstSeed + (uint)lanes.Count;
                lanes.Add((AddBody($"seed {seed}", new int3(x, 0, z) * apart, new float3(0.5f, 0f, 0.5f)), seed));
            }

            Random[] random = lanes.Select(l => new Random(l.seed * 7919)).ToArray();
            (float yaw, float speed, bool jump)[] keys = new (float, float, bool)[lanes.Count];
            for (int step = 0; step < steps; step++){
                for (int i = 0; i < lanes.Count; i++){
                    Double body = lanes[i].body;
                    if (body.Fault != null) continue;
                    if (step % 30 == 0) keys[i] = (random[i].NextFloat(360f), random[i].NextBool() ? 9f : 6f, random[i].NextBool());
                    int3 cell = (int3)math.floor(body.Feet) + random[i].NextInt3(new int3(-1, -1, -1), new int3(2, 3, 2));
                    string piece = random[i].NextBool() ? null : Pieces[random[i].NextInt(Pieces.Length)];
                    if (math.cmax(math.abs(cell.xz)) < 12 && cell.y is > -4 and < 14) Put(body.At + cell, piece);
                    body.Walk(keys[i].yaw, keys[i].speed, keys[i].jump, Frame);
                    if (math.cmax(math.abs(body.Feet.xz)) > 10f || body.Feet.y > 11f) body.Place(new float3(0.5f, 8f, 0.5f));
                }

                if (step % 4 == 3) yield return null;
            }

            foreach ((Double body, _) in lanes)
                if (body.Fault != null) Fault(body.Name, body.Fault);
            AllRight();
        }

        // ── The real player ──────────────────────────────────────────────────

        [UnityTest, Timeout(120000)]
        public IEnumerator RealPlayer_InTheRoom(){
            yield return Case("room", Room(12));
            yield return Case("walking, flying and spectating into rock", InsideRock());
            yield return Case("placing against oneself", PlacingAround());
            yield return Case("the camera in a hole 1 wide", CameraInAHole());
            yield return Case("time scale 0", TimeScaleZero());
            AllRight();
        }

        private IEnumerator InsideRock(){
            Fill(new int3(-4, 0, -4), new int3(4, 8, 4), "Stone");
            foreach ((string from, string to) in new[]{ ("spectator", "walk"), ("spectator", "fly"), ("fly", "walk") }){
                Submit("mode " + from);
                if (from == "spectator") Teleport(Middle + new float3(0.4f, 3.3f, 0.6f));
                yield return Released();
                Submit("mode " + to);
                yield return Until(() => math.abs(Feet.y - 9f) < 0.02f, 1f, $"from {from} to {to} it comes out on top of the rock");
            }

            Fill(new int3(-4, 0, -4), new int3(4, 8, 4), null);
        }

        private bool TryPlace(){
            return (bool)Editor.GetType().GetMethod("TryPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Editor, null);
        }

        private IEnumerator PlacingAround(){
            foreach (string piece in new[]{ "Stone", "StoneSlab", "SnowLayer", "QuartzCluster" }){
                Fill(new int3(-4, 0, -4), new int3(4, 4, 4), null);
                yield return Enter(new float3(0.5f, 0f, 0.5f));
                Set(Editor, "voxelId", Id(piece));
                int placed = 0;
                for (int pitch = -75; pitch <= 75; pitch += 50)
                for (int yaw = 0; yaw < 360; yaw += 90){
                    Look(yaw, pitch);
                    float before = Feet.y;
                    if (TryPlace()) placed++;
                    yield return Next();
                    // A layer under the feet lifts the player by one layer, nothing else moves it
                    Expect(Feet.y < before + 0.151f && math.cmax(math.abs(Feet.xz - 0.5f)) < 0.01f, "player", $"{piece} does not move the player");
                }

                Expect(placed > 0, "player", $"some {piece} is placed");
            }

            Fill(new int3(-4, 0, -4), new int3(4, 4, 4), null);
        }

        private IEnumerator CameraInAHole(){
            Fill(new int3(-3, 0, -3), new int3(3, 4, 3), "Stone");
            Fill(new int3(0, 0, 0), new int3(0, 1, 0), null);
            yield return Enter(new float3(0.5f, 0f, 0.5f));
            for (float yaw = 0f; yaw < 360f; yaw += 45f){
                Look(yaw);
                Steer(0f, 1f, true);
                yield return Seconds(0.25f);
                foreach (float pitch in new[]{ -85f, -45f, 0f, 45f, 85f }){
                    Look(yaw, pitch);
                    foreach (float aspect in new[]{ 16f / 9f, 21f / 9f, 32f / 9f }){
                        float near = Camera.nearClipPlane, half = near * math.tan(math.radians(Camera.fieldOfView * 0.5f));
                        for (int c = 0; c < 4; c++){
                            Vector3 corner = Camera.transform.TransformPoint(new Vector3((c & 1) == 0 ? -half * aspect : half * aspect, (c & 2) == 0 ? -half : half, near));
                            Expect(World.GetVoxel((int3)math.floor((float3)corner)) == 0, "player", $"the near plane is out of the rock at aspect {aspect:0.00}, yaw {yaw}, pitch {pitch}");
                        }
                    }
                }
            }

            Steer(0f, 0f);
            Fill(new int3(-3, 0, -3), new int3(3, 4, 3), null);
        }

        private IEnumerator TimeScaleZero(){
            yield return Enter(new float3(-5f, 0f, 0.5f));
            Look(90f);
            Steer(0f, 1f, true, true);
            yield return Seconds(0.3f);
            Time.captureDeltaTime = 0f;
            Time.timeScale = 0f;
            float3 before = Body.Feet;
            for (int i = 0; i < 10; i++) yield return Next();
            Expect(math.distance(before, Body.Feet) < 1e-4f, "player", "it stands still in the air");
            Put((int3)math.floor(Feet), "Stone");
            Time.timeScale = 1f;
            Time.captureDeltaTime = Frame;
            yield return Next();
            yield return Seconds(0.2f);
        }

        // ── The world changes ────────────────────────────────────────────────

        [UnityTest, Timeout(180000)]
        public IEnumerator RealPlayer_InAWorldThatIsNotThereYet(){
            foreach (float3 at in new[]{ new float3(-2512f, 300f, -960f), new float3(-5000.7f, 0f, 5000.3f), new float3(100000.5f, 180f, -100000.5f) })
                yield return Case($"teleport to {at}", Go(at));
            yield return Case("set below the world", BelowTheWorld());
            yield return Case("flying 2000 blocks/s", Outrun(true, 1000f, 200));
            yield return Case("walking 1500 blocks/s", Outrun(false, 1000f, 200));
            AllRight();
        }

        [UnityTest, Timeout(180000)]
        public IEnumerator RealPlayer_WhileTheWorldIsBuiltAnew(){
            yield return Case("another seed while falling", Reseed("falling", 1));
            yield return Case("another draw distance while flying", Redraw("flying", 4));
            AllRight();
        }

        [UnityTest, Timeout(1200000)]
        [Category(PlayModeTestTiers.Slow), Explicit(PlayModeTestTiers.SlowReason)]
        public IEnumerator RealPlayer_InEveryKindOfPlace(){
            foreach (string target in new[]{ "river", "cave", "Jungle", "Ocean", "peak", "Swamp", "Desert", "sea_cave", "active_volcano" })
                yield return Case($"goto {target}", Goto(target));
            foreach (string how in new[]{ "walking", "falling", "flying", "in water" }){
                yield return Case($"other seeds while {how}", Reseed(how, 1, 77));
                yield return Case($"other draw distances while {how}", Redraw(how, 3, 8));
            }

            yield return Case("the chunk under the player emptied", WholeChunk(0));
            yield return Case("the chunk round the player filled", WholeChunk(Id("Stone")));
            yield return Case("flying 2000 blocks/s, long", Outrun(true, 1000f, 3000));
            yield return Case("walking 1500 blocks/s, long", Outrun(false, 1000f, 3000));
            AllRight();
        }

        [UnityTest, Timeout(300000)]
        [Category(PlayModeTestTiers.Slow), Explicit(PlayModeTestTiers.SlowReason)]
        public IEnumerator RealPlayer_AfterTheSceneIsLoadedAgain(){
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(4);
            FindPlayer();
            yield return Released(60f);
            yield return Case("walking after the first load", Wander(3f));
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(PlayModeFixtures.BaselineDrawDistance);
            FindPlayer();
            yield return Released(60f);
            yield return Case("walking after the second load", Wander(3f));
            AllRight();
        }

        private IEnumerator Go(float3 at){
            Submit("mode walk");
            Look(135f);
            Teleport(at);
            yield return Released();
            yield return Until(() => Body.Grounded, 10f, "it lands");
            yield return Wander(1f);
        }

        private IEnumerator Goto(string target){
            Submit("mode walk");
            Submit("goto " + target);
            Watch.Placed(Body.Feet);
            yield return Released(45f);
            yield return Wander(4f);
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
            Body.MoveTo(new Vector3(Body.Feet.x, -20f, Body.Feet.z));
            yield return null; // set there by hand: the frame after it must have put it right
            yield return Until(() => Body.Feet.y > -0.01f, 1f, "it comes back into the world");
        }

        /// <summary>The top of the highest voxel of a column that stops a body.</summary>
        private float GroundAt(float3 at){
            for (int y = VoxelConstants.ChunkHeight - 1; y > 0; y--)
                if (World.TryGetVoxel(new int3((int)math.floor(at.x), y, (int)math.floor(at.z)), out ushort id) && Stops(id))
                    return y + 1;
            return 0f;
        }

        private static bool Stops(ushort id){
            return Engine.Scripts.VoxelConfig.DataImporter.Instance.VoxelRegistry.CollisionShapes.RangeOf(id).y > 0;
        }

        /// <summary>Faster than chunks can be loaded: the player stops at their border, and goes on once they are there.</summary>
        private IEnumerator Outrun(bool flying, float speed, int frames){
            Submit("mode walk");
            Teleport(new float3(2000.5f, 200f, 2000.5f));
            yield return Released(45f);
            MonoBehaviour controller = Controller(flying);
            float before = Get<float>(controller, "moveSpeed");
            if (flying) Submit("mode fly");
            Set(controller, "moveSpeed", speed);
            Look(90f);
            float start = Body.Feet.x;
            try{
                for (int i = 0; i < frames; i++) yield return Ahead();
            }
            finally{
                Set(controller, "moveSpeed", before);
            }

            float stopped = Body.Feet.x, deadline = Time.realtimeSinceStartup + 20f;
            Expect(stopped > start + 100f, "player", "it gets away from the start");
            while (Body.Feet.x < stopped + 3f && Time.realtimeSinceStartup < deadline) yield return Ahead();
            Expect(Body.Feet.x >= stopped + 3f, "player", "it goes on once the chunks are there");
        }

        /// <summary>A frame towards +x; over a cliff, which is no fault, the player is lifted.</summary>
        private IEnumerator Ahead(){
            float x = Body.Feet.x;
            Steer(0f, 1f, true, true);
            yield return Next();
            float3 feet = Body.Feet, next = feet + new float3(0.8f, 0f, 0f);
            if (math.abs(feet.x - x) > 1e-3f || !World.IsChunkLoaded((int3)math.floor(feet + new float3(0.4f, 0f, 0f)))) yield break;
            Body.MoveFeetTo(new Vector3(feet.x, math.max(math.max(GroundAt(feet), GroundAt(next)), feet.y) + 1f, feet.z));
            Watch.Placed(Body.Feet);
        }

        private IEnumerator Prepare(string how){
            Submit("mode walk");
            if (how == "in water"){
                Submit("goto Ocean");
                Watch.Placed(Body.Feet);
            }
            else Teleport(new float3(-1500.5f, 200f, 800.5f));

            yield return Released(45f);
            if (how is "falling" or "flying"){
                Submit("mode fly");
                Teleport((float3)Body.Feet + new float3(0f, 100f, 0f));
                if (how == "falling") Submit("mode walk");
            }

            Look(60f);
            Steer(0f, 1f, how == "flying", true);
            yield return Seconds(0.3f);
        }

        private IEnumerator Redraw(string how, params int[] distances){
            yield return Prepare(how);
            int original = World.DrawDistance;
            foreach (int distance in distances.Append(original)){
                float3 before = Body.Feet;
                if (!World.ChangeDrawDistance(distance)) throw new InvalidOperationException("the draw distance does not change");
                Expect(!PlayerEnabled, "player", "it is held at once");
                yield return Released();
                Expect(math.distance(before, Body.Feet) < 1.5f, "player", $"at distance {distance} it goes on where it was, {before}");
                yield return Seconds(0.5f);
            }
        }

        /// <summary>Without a hold, which the game itself always sets: the body must wait by itself while every chunk is gone.</summary>
        private IEnumerator Reseed(string how, params int[] seeds){
            yield return Prepare(how);
            int original = World.Settings.Seed;
            try{
                foreach (int more in seeds.Append(0)){
                    World.Settings.Seed = original + more;
                    World.Regenerate();
                    int moved = 0;
                    float deadline = Time.realtimeSinceStartup + HeldLimit;
                    while (moved < 30){
                        if (Time.realtimeSinceStartup > deadline) throw new TimeoutException($"it does not move again after seed {original + more}");
                        float3 last = Body.Feet;
                        Steer(0f, 1f, true, true);
                        yield return Next();
                        if (math.distance(last, Body.Feet) > 1e-4f) moved++;
                    }
                }
            }
            finally{
                World.Settings.Seed = original;
            }
        }

        private IEnumerator WholeChunk(ushort id){
            yield return Go(new float3(3000.5f, 250f, 3000.5f));
            int3 corner = new(((int3)math.floor(Body.Feet)).xz / 32 * 32, 0);
            corner = new int3(corner.x, 0, corner.y);
            List<(int3, int, ushort)> runs = new();
            for (int x = 0; x < VoxelConstants.ChunkWidth; x++)
            for (int z = 0; z < VoxelConstants.ChunkDepth; z++)
                runs.Add((corner + new int3(x, 0, z), VoxelConstants.ChunkHeight, id));
            World.WriteColumns(runs, new List<(int3, int, ushort)>(), out _);
            World.RefreshVoxels(corner, corner + new int3(VoxelConstants.ChunkWidth, VoxelConstants.ChunkHeight, VoxelConstants.ChunkDepth) - 1);
            float ground = id == 0 ? 0f : VoxelConstants.ChunkHeight;
            yield return Until(() => Body.Grounded && math.abs(Body.Feet.y - ground) < 0.01f, 12f, $"it stands at {ground}");
            World.Regenerate(keepEdits: false);
        }

        // ── A long flight ────────────────────────────────────────────────────

        /// <summary>Ten minutes of flight, 24,000 blocks: afterwards every piece of the world is there as in one built anew.</summary>
        [UnityTest, Timeout(1800000)]
        [Category(PlayModeTestTiers.Slow), Explicit(PlayModeTestTiers.SlowReason)]
        public IEnumerator LongFlight_LeavesNothingOut(){
            Submit("mode fly");
            Teleport(new float3(-3000.5f, 260f, 1200.5f));
            yield return Case("start", Idle());
            Random random = new(3);
            for (int leg = 0; leg < 60; leg++){
                Look(leg * 6f + random.NextFloat(-20f, 20f));
                for (int i = 0; i < 600; i++){
                    float height = Body.Feet.y;
                    Steer(0f, 1f, height < 230f, true, height > 290f);
                    yield return Next();
                }
            }

            Steer(0f, 0f);
            yield return Next();
            yield return Case("after the flight", Idle());
            Dictionary<(int, int3), int> flown = Points();
            World.Regenerate();
            yield return null;
            yield return Case("built anew", Idle());
            Dictionary<(int, int3), int> fresh = Points();
            foreach ((int, int3) piece in fresh.Keys.Union(flown.Keys)){
                bool was = flown.TryGetValue(piece, out int a), now = fresh.TryGetValue(piece, out int b);
                if (!was || !now || a != b) Fault("flight", $"layer {piece.Item1}, partition {piece.Item2}: {(was ? a : 0)} points, built anew {(now ? b : 0)}");
            }

            Assert.Greater(fresh.Count, 500, "pieces to compare");
            AllRight();
        }

        /// <summary>The managed and the engine's memory in MB.</summary>
        private static float2 Memory(){
            return new float2(GC.GetTotalMemory(true) / 1048576f, UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / 1048576f);
        }

        /// <summary>
        ///     Eight times to a new place and back: the memory at the same place does not grow. The log is off meanwhile, because
        ///     the Editor keeps every line of it.
        /// </summary>
        [UnityTest, Timeout(600000)]
        [Category(PlayModeTestTiers.Slow), Explicit(PlayModeTestTiers.SlowReason)]
        public IEnumerator ManyTeleports_KeepNoMemory(){
            LogType before = Debug.unityLogger.filterLogType;
            Debug.unityLogger.filterLogType = LogType.Error;
            try{
                Submit("mode fly");
                float3 home = new(-3000.5f, 260f, 1200.5f);
                float2 first = default;
                for (int round = 0; round < 8; round++){
                    Teleport(home + new float3(3000f * (round + 1), 0f, 0f));
                    yield return Case("away", Idle());
                    Teleport(home);
                    yield return Case("back", Idle());
                    float2 now = Memory();
                    if (round == 0) first = now;
                    TestContext.WriteLine($"round {round}: managed {now.x:0} MB, engine {now.y:0} MB");
                    if (round < 7) continue;
                    if (now.x > first.x + 5f) Fault("memory", $"managed from {first.x:0} to {now.x:0} MB");
                    if (now.y > first.y + 40f) Fault("memory", $"engine from {first.y:0} to {now.y:0} MB");
                }
            }
            finally{
                Debug.unityLogger.filterLogType = before;
            }

            AllRight();
        }

        /// <summary>The points of every partition in the draw distance, by layer.</summary>
        private Dictionary<(int, int3), int> Points(){
            Dictionary<(int, int3), int> points = new();
            RenderBufferManager[] layers = PlayModeFixtures.GetPrivateField<RenderBufferManager[]>(VoxelWorldRenderer.Instance, "_layers");
            for (int l = 0; l < layers.Length; l++)
                foreach (KeyValuePair<int3, AllocInfo> pair in PlayModeFixtures.GetPrivateField<Dictionary<int3, AllocInfo>>(layers[l], "_partitionAllocations"))
                    if (World.Settings.Chunk.InDrawWindow(pair.Key, World.Focus.Pos))
                        points[(l, pair.Key)] = pair.Value.PointCount;
            return points;
        }

        private IEnumerator Idle(){
            float deadline = Time.realtimeSinceStartup + 120f;
            for (int quiet = 0; quiet < 20; quiet = World.PipelineIdle && VoxelWorldRenderer.Instance.InFlightBuildCount == 0 ? quiet + 1 : 0){
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("the world was not built within 120 s");
                yield return null;
            }
        }
    }
}
