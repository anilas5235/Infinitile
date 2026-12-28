using System.Collections;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The movement modes of the real player with real key presses: jumping, lava, flying, the spectator, and a change of
    ///     mode while keys are held. After every frame <see cref="Shared.BodyWatch" /> looks whether the body is in a block.
    /// </summary>
    [Category(PlayModeTestTiers.Body)]
    public class PlayerModeKeysTests : PlayerEdgeCaseRig{
        private static readonly float3 Up = new(0f, 1f, 0f), Ahead = new(0f, 0f, 1f);

        private PlayerKeyboard _input;
        private Component _modes;

        private Keyboard K => _input.Keys;
        private string Mode => _modes.GetType().GetProperty("Mode")!.GetValue(_modes).ToString();

        [UnitySetUp]
        public IEnumerator SetUpKeys(){
            _modes = Controller(false).GetComponent("PlayerControllerManager");
            _input = new PlayerKeyboard();
            yield return Room(12);
            Submit("look 0 0"); // ahead is +z
        }

        [UnityTearDown]
        public IEnumerator TearDownKeys(){
            _input.Hold();
            yield return null; // the player hears that they are up
            _input.Dispose();
        }

        // ── Walking ──────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Jump_UpOneBlock_NotUpOneAndAHalf(){
            Fill(new int3(-2, 0, 2), new int3(2, 0, 11), "Stone");
            yield return Enter(new float3(0.5f, 0f, 0.5f));
            yield return Hold(K.wKey);
            yield return Seconds(0.5f);
            Expect(Feet.y < 0.01f && Feet.z < 1.71f, "a block ahead", "without the jump key it stays below");
            yield return Hold(K.wKey, K.spaceKey);
            yield return Until(() => Body.Grounded && math.abs(Feet.y - 1f) < 0.01f, 1f, "it jumps onto a block");

            Fill(new int3(-2, 1, 2), new int3(2, 1, 11), "StoneSlab");
            yield return Hold();
            yield return Enter(new float3(0.5f, 0f, 0.5f));
            yield return Hold(K.wKey, K.spaceKey);
            float highest = 0f;
            for (float t = 0f; t < 1.5f; t += Time.deltaTime){
                yield return Next();
                highest = math.max(highest, Feet.y);
            }

            Expect(highest is > 1.2f and < 1.3f && Feet.z < 1.71f, "one and a half ahead", $"it stays below, {highest:F2} high");
            AllRight();
        }

        [UnityTest]
        public IEnumerator JumpHeldOutOfTheWater_IsNoHopOnTheBank(){
            Pool("Water");
            yield return Enter(new float3(0.5f, 0f, 0.5f));
            yield return ClimbsOut("water");
            yield return Hold(K.spaceKey);
            for (int i = 0; i < 40; i++){
                yield return Next();
                Expect(math.abs(Feet.y - 3f) < 0.01f, "on the bank", "it does not hop while the key is still down");
            }

            yield return Hold();
            yield return Hold(K.spaceKey);
            yield return Until(() => Feet.y > 4f, 1f, "a new press jumps");
            AllRight();
        }

        [UnityTest]
        public IEnumerator StickNotQuiteStill_DoesNotTurnTheSwimmerOver(){
            Pool("Water");
            Submit("look 90 0");
            yield return Enter(new float3(0.5f, 0f, -9.5f));
            for (int i = 0; i < 40; i++){
                Steer(-1f, i % 2 == 0 ? 0.1f : -0.1f, sprint: true);
                yield return Next();
                Expect(!Body.Sneaking, "stick to the side", "it stays upright");
            }

            Steer(0f, 0.8f, sprint: true);
            yield return Until(() => Body.Lies, 0.2f, "it lies down once the stick points forward");
            for (int i = 0; i < 40; i++){
                Steer(0.8f, i % 2 == 0 ? 0.3f : 0.6f);
                yield return Next();
                Expect(Body.Lies, "stick half forward", "it lies on");
            }

            Steer(1f, 0.1f);
            yield return Until(() => !Body.Lies, 0.5f, "it gets up when the stick points to the side");
            AllRight();
        }

        /// <summary>The player is held for a moment, as after a change of the draw distance, while it lies at the surface.</summary>
        [UnityTest]
        public IEnumerator HeldWhileLyingAtTheSurface_DoesNotLeapOut(){
            Pool("Water");
            Submit("look 0 -50");
            yield return Enter(new float3(0.5f, 0f, -10.5f));
            yield return Hold(K.wKey, K.leftShiftKey);
            yield return Until(() => Body.Lies && Feet.y > 2.55f, 1.5f, "it lies at the surface");
            Controller(false).SendMessage("HoldUntilGrounded");
            Expect(!PlayerEnabled, "held", "at once");
            yield return Released();
            for (int i = 0; i < 40; i++){
                float eye = Camera.transform.position.y - Middle.y;
                Expect(Feet.y < 2.65f && eye < 3.4f, "released", $"it stays in the water, its eye just above, not at {eye:F2}");
                yield return Next();
            }

            Expect(Body.Swims, "released", "it swims");
            AllRight();
        }

        [UnityTest]
        public IEnumerator FlyingOutOfTheWater_AndBackIntoIt(){
            Pool("Water");
            Fill(new int3(-2, 3, -12), new int3(2, 3, 11), "Stone"); // a lid, so it is still in the water after the taps
            yield return Enter(new float3(0.5f, 0f, -5.5f));
            yield return DoubleTap("Flying");
            yield return DoubleTap("Walking");
            yield return Next();
            Expect(Body.Swims, "flying ended in the water", "it swims");
            Fill(new int3(-2, 3, -12), new int3(2, 3, 11), null);
            yield return Hold(K.spaceKey);
            yield return Until(() => Feet.y > 1.45f, 2f, "it rises to the surface");
            yield return DoubleTap("Flying");
            yield return Goes(Up, Get<float>(Controller(true), "moveSpeed"), 8, "up out of the water", K.spaceKey);
            yield return StandsStill("over the water");
            Expect(Feet.y > 3f && !Body.Swims, "flying", "it is out of the water");
            yield return DoubleTap("Walking");
            yield return Until(() => Mode == "Walking" && Body.Swims, 2f, "it falls back in and swims");
            yield return Seconds(1f);
            Expect(Body.Swims && !Body.Sneaking && Feet.y < 1.6f, "back in the water", "upright, and under the surface without a key");
            AllRight();
        }

        // ── Lava ─────────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Lava_HalfAsFast_Upright_AndOutAtALevelBank(){
            float swims = Get<float>(Controller(false), "swimSpeed"), rises = Get<float>(Controller(false), "diveSpeed");
            foreach ((string liquid, float part) in new[]{ ("Water", 1f), ("Lava", 0.5f) }){
                Pool(liquid);
                yield return Enter(new float3(0.5f, 0f, -10.5f));
                yield return Hold(K.wKey);
                yield return Seconds(0.8f);
                yield return Goes(Ahead, swims * part, 12, "ahead in " + liquid, K.wKey);
                yield return Hold();
                yield return Enter(new float3(0.5f, 0f, -10.5f));
                yield return Hold(K.spaceKey);
                yield return Seconds(0.25f);
                float from = Feet.y;
                yield return Next();
                Expect((Feet.y - from) / Frame / (rises * part) is > 0.7f and < 1.01f, liquid, "it rises as fast as it does there");
                yield return Hold();
            }

            Submit("look 0 45");
            yield return Enter(new float3(0.5f, 0f, -10.5f));
            yield return Hold(K.wKey, K.leftShiftKey);
            for (int i = 0; i < 60; i++){
                yield return Next();
                Expect(!Body.Sneaking, "lava", "it stays upright, sprinting under the surface as well");
            }

            Submit("look 0 0");
            yield return ClimbsOut("lava");
            yield return Hold();
            Fill(new int3(-2, 3, 3), new int3(2, 3, 11), "Stone");
            yield return Enter(new float3(0.5f, 0f, 1.5f));
            yield return Hold(K.wKey, K.spaceKey);
            yield return Seconds(3f);
            Expect(Feet.y < 2f && Feet.z < 3f, "lava", "a bank one block higher is too high");
            AllRight();
        }

        // ── Flying ───────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Flying_WithEveryKey(){
            float speed = Get<float>(Controller(true), "moveSpeed");
            Fill(new int3(-4, 0, 9), new int3(4, 13, 9), "Stone");
            yield return Enter(new float3(0.5f, 0f, -10.5f));
            yield return DoubleTap("Flying");
            yield return StandsStill("after the double tap, in the air");
            yield return Goes(Up, speed, 12, "up", K.spaceKey);
            yield return StandsStill("after going up");
            yield return Goes(Ahead, speed, 6, "ahead", K.wKey);
            yield return Goes(Ahead, 2f * speed, 6, "ahead with sprint", K.wKey, K.leftShiftKey);
            yield return StandsStill("after flying ahead");
            yield return Goes(Up, -speed, 4, "down", K.leftCtrlKey);
            yield return StandsStill("after going down");
            Expect(Mode == "Flying", "down", "it still flies above the ground");

            yield return Hold(K.wKey, K.leftShiftKey);
            yield return Until(() => Feet.z > 8.6f, 1f, "it reaches the wall");
            yield return Seconds(0.2f);
            Expect(math.abs(Feet.z - 8.7f) < 0.01f, "the wall", "it stops there");
            yield return Hold(K.leftCtrlKey);
            yield return Until(() => Mode == "Walking" && Body.Grounded, 1f, "going down onto the ground it walks");
            Expect(math.abs(Feet.y) < 0.01f, "down", "on the ground");
            yield return Hold();

            foreach (string mode in new[]{ "Flying", "Spectator", "Walking" }){
                yield return Tap(K.gKey);
                Expect(Mode == mode, "G", $"{mode} is next, not {Mode}");
            }

            AllRight();
        }

        [UnityTest]
        public IEnumerator DoubleTap_EndsFlying_HoldingAndSlowTapsDoNot(){
            Fill(new int3(-2, 8, -8), new int3(2, 8, -3), "Stone"); // the clock runs slower than the game: it would be far up
            yield return Enter(new float3(0.5f, 0f, -5.5f));
            yield return DoubleTap("Flying");
            yield return Hold(K.spaceKey);
            const float pause = 0.45f;
            yield return Real(pause);
            for (int tap = 0; tap < 3; tap++){
                yield return Hold();
                yield return Real(pause);
                Expect(Mode == "Flying", tap == 0 ? "held" : "tapped slowly", "it flies on");
                yield return Hold(K.spaceKey);
            }

            yield return Hold();
            Expect(Mode == "Flying" && Feet.y > 1f, "tapped slowly", "it flies on");
            yield return Real(pause);
            yield return Hold(K.leftCtrlKey);
            yield return Until(() => Feet.y < 4f, 2f, "it goes down a little");
            yield return StandsStill("in the air");
            yield return DoubleTap("Walking");
            yield return Until(() => Body.Grounded, 2f, "it falls");
            for (int i = 0; i < 20; i++){
                yield return Next();
                Expect(math.abs(Feet.y) < 0.01f && Mode == "Walking", "landed", "it stands there and does not jump");
            }

            yield return Tap(K.gKey);
            yield return Tap(K.gKey);
            for (int tap = 0; tap < 4; tap++) yield return Tap(K.spaceKey);
            Expect(Mode == "Spectator", "spectator", "tapping jump changes nothing");
            AllRight();
        }

        [UnityTest]
        public IEnumerator DoubleTap_InALowGap_ItStaysLow(){
            Fill(new int3(-2, 0, -11), new int3(2, 3, 3), "Stone");
            Fill(new int3(0, 0, -10), new int3(0, 0, 3), null);
            yield return Enter(new float3(0.5f, 0f, -5.5f));
            yield return DoubleTap("Flying");
            Expect(Body.Lies, "flying in the gap", "it stays low");
            yield return DoubleTap("Walking");
            for (int i = 0; i < 20; i++){
                yield return Next();
                Expect(Body.Lies, "walking in the gap", "it stays low");
            }

            Expect(math.abs(Feet.y) < 0.01f, "walking in the gap", "it is down from the ceiling of the gap");

            AllRight();
        }

        // ── Spectator ────────────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Spectator_ThroughAWall_AndBackInAFreePlace(){
            float speed = Get<float>(Controller(true), "spectatorSpeed");
            Fill(new int3(-4, 0, -3), new int3(4, 6, 5), "Stone");
            yield return Enter(new float3(0.5f, 0f, -10.5f));
            yield return Tap(K.gKey);
            yield return Tap(K.gKey);
            Expect(Mode == "Spectator" && !Body.Solid, "G", "a spectator without a body");
            yield return Goes(Ahead, speed, 6, "ahead", K.wKey);
            yield return StandsStill("without a key");
            yield return Goes(Ahead, 2f * speed, 3, "through the wall with sprint", K.wKey, K.leftShiftKey);
            yield return Hold();
            Expect(Feet.z is > -2f and < 4f, "the wall", "it is in the middle of it");

            yield return Tap(K.gKey); // from here on the watch looks at the body again
            Expect(Mode == "Walking" && Body.Solid, "G", "it walks");
            yield return Until(() => Body.Grounded, 2f, "it stands on something");
            Expect(math.cmax(math.abs(Feet)) < 12f, "the wall", "it is still near");
            AllRight();
        }

        // ── A change of mode with keys held ──────────────────────────────────

        [UnityTest]
        public IEnumerator ModeChange_WithKeysHeld_NoKeyStaysDown(){
            float walks = Get<float>(Controller(false), "moveSpeed"), flies = Get<float>(Controller(true), "moveSpeed");
            yield return Enter(new float3(0.5f, 0f, -11.5f));
            yield return Goes(Ahead, 1.5f * walks, 6, "sprinting", K.wKey, K.leftShiftKey);
            yield return DoubleTap("Flying", K.wKey, K.leftShiftKey);
            yield return Goes(Ahead, 2f * flies, 2, "flying on with the same keys", K.wKey, K.leftShiftKey);
            yield return Goes(Ahead, flies, 3, "flying without sprint", K.wKey);
            yield return StandsStill("without a key");
            // Let go of in flight: it is up for walking too
            yield return Tap(K.gKey);
            yield return Tap(K.gKey);
            yield return Until(() => Mode == "Walking" && Body.Grounded, 2f, "it walks again");
            yield return StandsStill("walking, without a key");
            Submit("look 180 0");
            yield return Goes(-Ahead, walks, 12, "walking", K.wKey);

            // The jump key goes on as the way up, and is up for both afterwards
            yield return Hold(K.spaceKey);
            yield return Hold(K.spaceKey, K.gKey);
            Expect(Mode == "Flying", "G", "it flies");
            yield return Goes(Up, flies, 4, "up with the jump key held", K.spaceKey);
            yield return StandsStill("flying, without the jump key");
            yield return Tap(K.gKey);
            yield return Tap(K.gKey);
            yield return Until(() => Mode == "Walking" && Body.Grounded, 2f, "it lands");
            for (int i = 0; i < 20; i++){
                yield return Next();
                Expect(math.abs(Feet.y) < 0.01f, "landed", "it does not jump by itself");
            }

            AllRight();
        }

        [UnityTest]
        public IEnumerator ModeChange_LyingInALowHole_NoStanceStays(){
            float walks = Get<float>(Controller(false), "moveSpeed");
            // A tunnel one block high and wide, full of water, and open ground behind it
            Fill(new int3(-2, 0, -11), new int3(2, 3, 3), "Stone");
            Fill(new int3(0, 0, -10), new int3(0, 0, 3), "Water");
            yield return Enter(new float3(0.5f, 0f, -9.5f));
            Expect(Body.Lies, "the hole", "it lies in there");
            yield return Hold(K.wKey, K.leftShiftKey);
            yield return Seconds(0.2f);
            Expect(Body.Lies && Body.Swims, "the hole", "it swims lying");
            yield return Hold(K.wKey, K.leftShiftKey, K.gKey);
            Expect(Mode == "Flying" && Body.Lies, "flying in the hole", "it stays low");
            yield return StandsStill("flying in the hole");
            yield return Tap(K.gKey);
            Expect(Mode == "Spectator" && !Body.Sneaking, "spectator in the hole", "it stands");
            yield return Tap(K.gKey);
            Expect(Mode == "Walking" && Body.Lies && Feet.z < 3f, "back in the hole", "it lies again");
            yield return Hold(K.wKey);
            yield return Until(() => !Body.Sneaking && Feet.z > 4f, 6f, "outside it stands up");
            yield return Goes(Ahead, walks, 12, "and walks, neither sprinting nor slow", K.wKey);
            AllRight();
        }

        // ── The place ────────────────────────────────────────────────────────

        /// <summary>A liquid 3 deep from z = -11 to 3 between stone, and a bank as high as its cells behind it.</summary>
        private void Pool(string liquid){
            Fill(new int3(-2, 0, -12), new int3(2, 2, 11), "Stone");
            Fill(new int3(-1, 0, -11), new int3(1, 2, 2), liquid);
        }

        private IEnumerator ClimbsOut(string of){
            yield return Hold(K.wKey, K.spaceKey);
            yield return Until(() => Body.Grounded && Feet.y > 2.99f, 12f, $"it climbs out of the {of}");
            Expect(math.abs(Feet.y - 3f) < 0.01f && !Body.Swims, of, "it stands on the bank");
        }

        // ── The keys ─────────────────────────────────────────────────────────

        /// <summary>These keys are down and no others.</summary>
        private IEnumerator Hold(params KeyControl[] keys){
            _input.Hold(keys);
            yield return Next();
            yield return Next();
        }

        private IEnumerator Tap(KeyControl key){
            yield return Hold(key);
            yield return Hold();
        }

        /// <summary>
        ///     Presses the jump key twice, which starts flying or ends it. A tap counts by the clock, not by the game's time:
        ///     after frames that were too long for one the player tries again.
        /// </summary>
        private IEnumerator DoubleTap(string mode, params KeyControl[] held){
            KeyControl[] with = held.Append(K.spaceKey).ToArray();
            yield return Hold(held);
            for (int tap = 0; tap < 6 && Mode != mode; tap++){
                _input.Hold(with);
                yield return Next();
                _input.Hold(held);
                yield return Next();
            }

            Expect(Mode == mode, "double tap", $"{mode} is on, not {Mode}");
        }

        /// <summary>Frames for this many seconds by the clock.</summary>
        private IEnumerator Real(float seconds){
            for (float end = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < end;) yield return Next();
        }

        /// <summary>Holds these keys, and goes on holding them; so fast it goes in this direction.</summary>
        private IEnumerator Goes(float3 way, float speed, int frames, string what, params KeyControl[] keys){
            yield return Hold(keys);
            float3 from = Feet;
            for (int i = 0; i < frames; i++) yield return Next();
            float was = math.dot(Feet - from, way) / (frames * Frame);
            Expect(math.abs(was - speed) < 0.02f * math.abs(speed), what, $"{speed:F2} blocks a second, not {was:F2}");
        }

        private IEnumerator StandsStill(string when){
            yield return Hold();
            float3 from = Feet;
            for (int i = 0; i < 10; i++) yield return Next();
            Expect(math.distance(from, Feet) < 1e-3f, when, $"it stands still, not {Feet - from} further");
        }
    }
}
