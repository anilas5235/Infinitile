using System;
using System.Collections;
using System.Globalization;
using System.IO;
using Engine.Scripts.Commands;
using Engine.Scripts.Shots;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Core;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The shot runner in the game scene (DEC-897…899): a list with a near spot (single shots and an orbit) and a
    ///     far one is run through the game console's services; every picture is written at the list's size, the far
    ///     spot waits for the world, the manifest lists every shot, and mode, clock, HUD and view are put back. A list
    ///     for another seed does not start, and <c>shots stop</c> ends a run with a manifest.
    /// </summary>
    public class ShotRunnerTests{
        private const float RunTimeout = 240f;
        private const int Width = 320, Height = 180;
        private const float Far = 640f;

        private CommandContext _context;
        private string _folder;
        private Vector3 _start;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            float deadline = Time.realtimeSinceStartup + 120f;
            while (CommandConsole.Active == null || View == null || !View.Released){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the game console and a released player did not come up");
                yield return null;
            }

            _context = CommandConsole.Active.Context;
            _start = _context.Player.Position;
            _folder = Path.Combine(Application.temporaryCachePath, "ShotRunnerTests-" + Guid.NewGuid().ToString("N"));
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            ShotRunner.Stop();
            yield return null;
            if (_context != null && (_context.Player.Position - _start).sqrMagnitude > 1f){
                _context.Player.Teleport(_start);
                yield return Released();
            }

            if (_folder != null && Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        private static ICommandView View => CommandConsole.Active?.Context.Get<ICommandView>();

        private string ListJson(Vector3 eye, int? seed = null){
            CultureInfo c = CultureInfo.InvariantCulture;
            string V(Vector3 v) => $"[{v.x.ToString(c)}, {v.y.ToString(c)}, {v.z.ToString(c)}]";
            Vector3 near = eye + Vector3.up * 20f, far = eye + new Vector3(Far, 40f, 0f);
            return $@"{{ ""name"": ""runner-test"", {(seed.HasValue ? $@"""seed"": {seed.Value}, " : "")}""width"": {Width}, ""height"": {Height},
                ""defaults"": {{ ""time"": 9 }},
                ""spots"": [
                  {{ ""name"": ""near"", ""shots"": [ {{ ""name"": ""down"", ""pos"": {V(near)}, ""yaw"": 0, ""pitch"": 40 }},
                                                    {{ ""name"": ""dusk"", ""pos"": {V(near)}, ""yaw"": 90, ""pitch"": 10, ""time"": 19 }} ],
                     ""orbit"": {{ ""target"": {V(eye)}, ""distance"": 25, ""yaws"": 4, ""pitch"": 20 }} }},
                  {{ ""name"": ""far"", ""shots"": [ {{ ""name"": ""wide"", ""pos"": {V(far)}, ""yaw"": 180, ""pitch"": 15 }} ] }}
                ] }}";
        }

        private static ShotList Parse(string json){
            Assert.IsTrue(ShotList.TryParse(json, out ShotList list, out string error), error);
            return list;
        }

        /// <summary>
        ///     Waits until the eye has not moved for half a second (10 s at most).
        /// </summary>
        private static IEnumerator WaitUntilStill(ICommandView view){
            float deadline = Time.realtimeSinceStartup + 10f, stillSince = Time.realtimeSinceStartup;
            Vector3 last = view.Eye;
            while (Time.realtimeSinceStartup - stillSince < 0.5f){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the player did not come to rest: " + view.Eye);
                yield return null;
                if (Vector3.Distance(last, view.Eye) <= 1e-3f) continue;
                stillSince = Time.realtimeSinceStartup;
                last = view.Eye;
            }
        }

        /// <summary>
        ///     Puts the player onto the nearest ground above the sea: over deep water it would sink slowly and not stand still
        ///     for a while, wherever the world's start lies.
        /// </summary>
        private IEnumerator ToDryGround(){
            const int above = 132, step = 16, rings = 64;
            int2 from = (int2)math.floor(((float3)_context.Player.Position).xz);
            for (int ring = 0; ring <= rings; ring++)
            for (int side = 0; side < math.max(1, 8 * ring); side++){
                int2 way = ring == 0 ? int2.zero : (side / (2 * ring)) switch{
                    0 => new int2(-ring + side, -ring),
                    1 => new int2(ring, -ring + side - 2 * ring),
                    2 => new int2(ring - (side - 4 * ring), ring),
                    _ => new int2(-ring, ring - (side - 6 * ring))
                };
                int2 at = from + way * step;
                if (!VoxelWorld.Instance.TrySampleColumn(at.x, at.y, out ColumnSample sample) || sample.ColumnHeight < above) continue;
                _context.Player.Teleport(new Vector3(at.x + 0.5f, sample.ColumnHeight + 2f, at.y + 0.5f));
                yield return Released();
                yield break;
            }

            Assert.Fail("no ground above the sea near the start");
        }

        private static IEnumerator Released(){
            float deadline = Time.realtimeSinceStartup + 120f;
            yield return null;
            while (!View.Released){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the player was not released");
                yield return null;
            }
        }

        private static IEnumerator WaitForTheRun(){
            float deadline = Time.realtimeSinceStartup + RunTimeout;
            while (ShotRunner.IsRunning){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the run did not end: " + ShotRunner.Status);
                yield return null;
            }
        }

        /// <summary>Width and height from a PNG's header.</summary>
        private static (int, int) PngSize(string path){
            byte[] head = new byte[24];
            using (FileStream file = File.OpenRead(path)) Assert.AreEqual(24, file.Read(head, 0, 24));
            int Big(int at) => (head[at] << 24) | (head[at + 1] << 16) | (head[at + 2] << 8) | head[at + 3];
            return (Big(16), Big(20));
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator Run_WritesEveryShot_WaitsForTheFarSpot_AndPutsEverythingBack(){
            ICommandView view = View;
            ICommandMovement movement = _context.Get<ICommandMovement>();
            ICommandClock clock = _context.Get<ICommandClock>();
            ICommandHud hud = _context.Get<ICommandHud>();
            Assert.IsNotNull(movement, "movement");
            Assert.IsNotNull(clock, "clock");
            Assert.IsNotNull(hud, "hud");

            yield return ToDryGround();
            yield return WaitUntilStill(view);
            Vector3 eye = view.Eye;
            float yaw = view.Yaw, pitch = view.Pitch, time = clock.TimeOfDay;
            bool frozen = clock.Frozen, hudOn = hud.Visible;
            string mode = movement.Mode;

            ShotList list = Parse(ListJson(eye));
            Assert.AreEqual(7, list.Shots.Count);
            Assert.IsTrue(ShotRunner.Start(_context, list, _folder, "test", out string message), message);
            Assert.IsTrue(ShotRunner.IsRunning);
            yield return null;
            Assert.AreEqual("spectator", movement.Mode, "the run shoots in spectator mode");
            Assert.IsTrue(clock.Frozen, "the clock stands still");
            Assert.IsFalse(hud.Visible, "the HUD is hidden");

            yield return WaitForTheRun();
            StringAssert.StartsWith("done 7/7", ShotRunner.Status);

            foreach (PlannedShot shot in list.Shots){
                string path = Path.Combine(_folder, shot.File);
                Assert.IsTrue(File.Exists(path), shot.File);
                Assert.AreEqual((Width, Height), PngSize(path), shot.File);
            }

            string manifest = File.ReadAllText(Path.Combine(_folder, ShotRunner.ManifestName));
            StringAssert.Contains("\"status\": \"done\"", manifest);
            StringAssert.Contains("\"taken\": 7, \"planned\": 7", manifest);
            StringAssert.DoesNotContain("\"timedOut\": true", manifest);
            StringAssert.Contains("\"file\": \"far/wide.png\"", manifest);
            StringAssert.Contains("\"time\": 19", manifest);
            StringAssert.Contains($"\"seed\": {_context.Get<ICommandWorldInfo>().Seed},", manifest, "the world's seed, also when the list names none");

            Assert.AreEqual(mode, movement.Mode, "mode put back");
            Assert.AreEqual(frozen, clock.Frozen, "clock put back");
            Assert.AreEqual(time, clock.TimeOfDay, 1e-3f);
            Assert.AreEqual(hudOn, hud.Visible, "HUD put back");
            Assert.Less(Vector3.Distance(eye, view.Eye), 0.1f, "view put back");
            Assert.AreEqual(Mathf.Repeat(yaw, 360f), Mathf.Repeat(view.Yaw, 360f), 0.01f);
            Assert.AreEqual(pitch, view.Pitch, 0.01f);

            // the ground at the start was dropped while the runner was at the far spot: the walking player is held
            // until it is built again and then stands on it, it does not fall
            float deadline = Time.realtimeSinceStartup + 120f;
            while (!view.Released){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the player was not released at the start again");
                Assert.Less(Vector3.Distance(eye, view.Eye), 0.1f, "held at the start, no fall");
                yield return null;
            }

            // a fall through missing ground drops ~20 blocks in 2 s
            float until = Time.realtimeSinceStartup + 2f;
            while (Time.realtimeSinceStartup < until){
                Assert.Less(Vector3.Distance(eye, view.Eye), 0.1f, "stands on the ground after the run");
                yield return null;
            }

            Assert.AreEqual(mode, movement.Mode, "still walking");
        }

        [UnityTest]
        public IEnumerator Run_ForAnotherSeed_DoesNotStart(){
            ICommandWorldInfo info = _context.Get<ICommandWorldInfo>();
            Assert.IsNotNull(info, "the world tells its seed");
            ShotList list = Parse(ListJson(View.Eye, info.Seed + 1));
            Assert.IsFalse(ShotRunner.Start(_context, list, _folder, "test", out string message));
            StringAssert.Contains($"this world has seed {info.Seed}", message);
            Assert.IsFalse(ShotRunner.IsRunning);
            Assert.IsFalse(Directory.Exists(_folder), "nothing written");
            yield return null;
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator Stop_EndsTheRun_WithAManifest(){
            ICommandMovement movement = _context.Get<ICommandMovement>();
            string mode = movement.Mode;
            ShotList list = Parse(ListJson(View.Eye));
            Assert.IsTrue(ShotRunner.Start(_context, list, _folder, "test", out string message), message);
            yield return null;
            yield return null;
            Assert.IsTrue(CommandConsole.Active.Submit("shots stop"), "the console stops the run");
            Assert.IsFalse(ShotRunner.IsRunning);
            StringAssert.StartsWith("stopped", ShotRunner.Status);
            StringAssert.Contains("\"status\": \"stopped\"", File.ReadAllText(Path.Combine(_folder, ShotRunner.ManifestName)));
            Assert.AreEqual(mode, movement.Mode, "mode put back");
            yield return WaitForTheRun();
        }
    }
}
