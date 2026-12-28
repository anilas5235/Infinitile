using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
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
    ///     What moving the player costs the main thread per frame: one call of <c>WalkingController.Update</c> a frame at a fixed
    ///     280 frames a second, on land and in water, every way twice, there and back through the list. In the Editor the safety
    ///     checks of native arrays run as well, which a player does not have, so the numbers are an upper bound. Prints only; a
    ///     timing run, so it needs one focused Editor.
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class PlayerMoveCostReport{
        private const int Frames = 1500, Warmup = 150, Length = 8, Turn = 280, Deep = 5;
        private const float Step = 1f / 280f;
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>
        ///     What the player does. Every <see cref="Turn" /> frames it turns round, or is set back to the start if it falls or
        ///     climbs. "Lying" sprints under water, "climbing" gets out onto a bank.
        /// </summary>
        private static readonly string[] Ways = { "standing", "walking", "steps", "falling", "wading", "resting", "swimming", "lying", "climbing" };

        private VoxelWorld _world;
        private Transform _player;
        private MonoBehaviour _manager, _walking;
        private PlayerBodyView _body;
        private int3 _middle;

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator Update_OnLandAndInWater(){
            yield return PlayModeFixtures.LoadGameScene();
            _world = VoxelWorld.Instance;
            _player = PlayModeFixtures.GetPrivateField<Transform>(_world, "focus").root;
            _body = new PlayerBodyView(_player);
            _manager = (MonoBehaviour)_player.GetComponent("PlayerManager");
            _walking = (MonoBehaviour)_player.GetComponent("WalkingController");
            PlayerInput input = _player.GetComponent<PlayerInput>();
            input.DeactivateInput();
            yield return Released();
            Submit("mode walk");
            Vector3 start = _body.Feet;
            _middle = new int3((int)math.floor(start.x), 420, (int)math.floor(start.z));
            Action update = (Action)Delegate.CreateDelegate(typeof(Action), _walking, _walking.GetType().GetMethod("Update", Members)!);
            FieldInfo move = Key("_moveInput"), up = Key("_jumpInput"), sprint = Key("_sprintInput");
            Dictionary<string, List<double>> calls = Ways.ToDictionary(way => way, _ => new List<double>());
            Dictionary<string, int> asMeant = Ways.ToDictionary(way => way, _ => 0);
            int focused = 0;
            try{
                Time.captureDeltaTime = Step;
                foreach (string way in Ways.Concat(Ways.Reverse())){
                    Build(way);
                    Submit("look 90 0");
                    float3 at = _middle + new float3(0.5f, 0.02f, 0.5f);
                    Submit(string.Format(CultureInfo.InvariantCulture, "teleport {0} {1} {2}", at.x, at.y, at.z));
                    yield return Released();
                    _walking.enabled = false; // this test makes its calls
                    bool moves = way is "walking" or "steps" or "wading" or "swimming" or "lying" or "climbing";
                    move.SetValue(_walking, moves ? new Vector2(0f, 1f) : Vector2.zero);
                    up.SetValue(_walking, way is "resting" or "swimming" or "climbing");
                    sprint.SetValue(_walking, way == "lying");
                    for (int frame = -Warmup; frame < Frames; frame++){
                        yield return null;
                        if (frame % Turn == 0){
                            if (way == "falling") _body.MoveFeetTo((Vector3)at + 20f * Vector3.up);
                            else if (way == "climbing") _body.MoveFeetTo((Vector3)at + new Vector3(5f, 2f, 0f));
                            else if (moves) _player.rotation = Quaternion.Euler(0f, frame / Turn % 2 == 0 ? 90f : 270f, 0f);
                        }

                        long before = Stopwatch.GetTimestamp();
                        update();
                        long after = Stopwatch.GetTimestamp();
                        if (frame < 0) continue;
                        calls[way].Add((after - before) * 1000.0 / Stopwatch.Frequency);
                        if (Does(way)) asMeant[way]++;
                        if (Application.isFocused) focused++;
                    }

                    _walking.enabled = true;
                }
            }
            finally{
                Time.captureDeltaTime = 0f;
                move.SetValue(_walking, Vector2.zero);
                up.SetValue(_walking, false);
                sprint.SetValue(_walking, false);
                _walking.enabled = true;
                Build(null);
                Submit(string.Format(CultureInfo.InvariantCulture, "teleport {0:F3} {1:F3} {2:F3}", start.x, start.y, start.z));
                input.ActivateInput();
            }

            string text = $"One call a frame, {2 * Frames} frames a way, ms (mean / p50 / p99 / max), Editor in the foreground in {100 * focused / (2 * Frames * Ways.Length)} % of them\n" +
                          string.Join("\n", Ways.Select(way => $"{way,-9} {Text(calls[way])}   {100 * asMeant[way] / (2 * Frames)} % of the frames as meant"));
            TestContext.WriteLine(text);
            UnityEngine.Debug.Log(text);
        }

        /// <summary>Whether the player does what the way is named for, so that a row does not time something else.</summary>
        private bool Does(string way) => way switch{
            "falling" => !_body.Grounded,
            "resting" or "swimming" => _body.Swims && !_body.Lies,
            "lying" => _body.Lies,
            "climbing" => _body.Swims || _body.Feet.y > _middle.y + Deep - 0.01f,
            _ => _body.Grounded && !_body.Swims
        };

        private static string Text(List<double> times){
            List<double> sorted = times.OrderBy(t => t).ToList();
            return string.Format(CultureInfo.InvariantCulture, "{0:F4} / {1:F4} / {2:F4} / {3:F4}", sorted.Average(), sorted[sorted.Count / 2],
                sorted[sorted.Count * 99 / 100], sorted[^1]);
        }

        // A floor along x with walls beside it. With steps every second pair of blocks is a slab higher; water is as deep as
        // the walls are high, or one block to wade through; to climb out, the walls end at a bank just above the water
        private void Build(string way){
            string water = way is "wading" or "resting" or "swimming" or "lying" or "climbing" ? "Water" : null;
            string stone = way == null ? null : "Stone";
            for (int x = -Length; x <= Length; x++)
            for (int z = -1; z <= 1; z++)
            for (int y = -1; y < Deep; y++){
                bool wall = y < 0 || z != 0 || math.abs(x) == Length;
                string inside = y == 0 && way == "steps" && (x & 2) == 0 ? "StoneSlab" : y == 0 || way != "wading" ? water : null;
                _world.SetVoxel(Id(wall ? stone : inside), new Vector3Int(_middle.x + x, _middle.y + y, _middle.z + z));
            }
        }

        private static ushort Id(string name) => name == null ? (ushort)0 : DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);

        private FieldInfo Key(string name){
            FieldInfo field = _walking.GetType().GetField(name, Members);
            Assert.IsNotNull(field, $"WalkingController.{name}");
            return field;
        }

        private static void Submit(string line){
            Assert.IsTrue(CommandConsole.Active.Submit(line), $"{line}: {CommandConsole.Active.Lines[^1].Text}");
        }

        private IEnumerator Released(){
            PropertyInfo enabled = _manager.GetType().GetProperty("PlayerEnabled")!;
            float deadline = Time.realtimeSinceStartup + 60f;
            yield return null;
            while (!(bool)enabled.GetValue(_manager)){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the player was not released");
                yield return null;
            }
        }
    }
}
