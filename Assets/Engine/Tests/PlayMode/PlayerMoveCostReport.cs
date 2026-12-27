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
using UnityEngine.Profiling;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What moving the player costs the main thread per frame, the box beside the capsule: one call of
    ///     <c>WalkingController.Update</c> a frame at a fixed 280 frames a second, along the same way for both, in the order box,
    ///     capsule, capsule, box. The capsule also needs Unity's physics step, which is listed on its own and is only what a world
    ///     at rest costs. In the Editor the box runs with the safety checks of native arrays, which a player does not have, so its
    ///     numbers are an upper bound. Prints only; a timing run, so it needs one focused Editor.
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class PlayerMoveCostReport{
        private const int Frames = 1500, Warmup = 150, Length = 8, Turn = 280;
        private const float Step = 1f / 280f;
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly string[] Ways = { "standing", "walking", "steps", "falling" };

        private VoxelWorld _world;
        private MonoBehaviour _manager, _walking;
        private PlayerBodyView _body;
        private int3 _middle;

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator Update_BoxBesideCapsule(){
            yield return PlayModeFixtures.LoadGameScene();
            _world = VoxelWorld.Instance;
            Transform player = PlayModeFixtures.GetPrivateField<Transform>(_world, "focus").root;
            _body = new PlayerBodyView(player);
            _manager = (MonoBehaviour)player.GetComponent("PlayerManager");
            _walking = (MonoBehaviour)player.GetComponent("WalkingController");
            PlayerInput input = player.GetComponent<PlayerInput>();
            input.DeactivateInput();
            yield return Released();
            Vector3 start = _body.Feet;
            _middle = new int3((int)math.floor(start.x), 420, (int)math.floor(start.z));
            Action update = (Action)Delegate.CreateDelegate(typeof(Action), _walking, _walking.GetType().GetMethod("Update", Members)!);
            FieldInfo move = _walking.GetType().GetField("_moveInput", Members)!;
            Recorder physics = Recorder.Get("FixedUpdate.PhysicsFixedUpdate");
            physics.enabled = true;
            List<string> lines = new();
            try{
                Time.captureDeltaTime = Step;
                foreach (string way in Ways){
                    Build(way);
                    Dictionary<string, List<double>> calls = new(){ ["box"] = new List<double>(), ["capsule"] = new List<double>() };
                    double step = 0;
                    foreach (string kind in new[]{ "box", "capsule", "capsule", "box" }){
                        Submit("body " + kind);
                        Submit("look 90 0");
                        float3 at = _middle + new float3(0.5f, way == "falling" ? 80f : 0.02f, 0.5f);
                        Submit(string.Format(CultureInfo.InvariantCulture, "teleport {0} {1} {2}", at.x, at.y, at.z));
                        yield return Released();
                        if (way == "falling") _body.MoveTo((Vector3)at + Vector3.up);
                        _walking.enabled = false; // this test makes its calls
                        double ofStep = 0;
                        for (int frame = -Warmup; frame < Frames; frame++){
                            yield return null;
                            bool moves = way is "walking" or "steps";
                            move.SetValue(_walking, moves ? new Vector2(0f, frame / Turn % 2 == 0 ? 1f : -1f) : Vector2.zero);
                            if (way == "falling" && _body.Feet.y < _middle.y + 5f) _body.MoveTo((Vector3)at + Vector3.up);
                            long before = Stopwatch.GetTimestamp();
                            update();
                            long after = Stopwatch.GetTimestamp();
                            if (frame < 0) continue;
                            calls[kind].Add((after - before) * 1000.0 / Stopwatch.Frequency);
                            if (kind == "capsule" && physics.isValid) ofStep += physics.elapsedNanoseconds * 1e-6;
                        }

                        step += ofStep / (2 * Frames);
                        _walking.enabled = true;
                    }

                    lines.Add($"{way,-9} box {Text(calls["box"])}   capsule {Text(calls["capsule"])}   physics step {(physics.isValid ? step.ToString("F4", CultureInfo.InvariantCulture) + " ms a frame" : "not known")}");
                }
            }
            finally{
                Time.captureDeltaTime = 0f;
                physics.enabled = false;
                move.SetValue(_walking, Vector2.zero);
                _walking.enabled = true;
                Submit("body box");
                Fill(null, null);
                Submit(string.Format(CultureInfo.InvariantCulture, "teleport {0:F3} {1:F3} {2:F3}", start.x, start.y, start.z));
                input.ActivateInput();
            }

            string text = $"One call a frame, {2 * Frames} frames a body, ms (mean / p50 / p99 / max), Editor in the foreground: {Application.isFocused}\n" + string.Join("\n", lines);
            TestContext.WriteLine(text);
            UnityEngine.Debug.Log(text);
        }

        private static string Text(List<double> times){
            List<double> sorted = times.OrderBy(t => t).ToList();
            return string.Format(CultureInfo.InvariantCulture, "{0:F4} / {1:F4} / {2:F4} / {3:F4}", sorted.Average(), sorted[sorted.Count / 2],
                sorted[sorted.Count * 99 / 100], sorted[^1]);
        }

        // A floor along x with walls beside it; with steps every second pair of blocks is a slab higher
        private void Build(string way){
            Fill("Stone", way == "steps" ? "StoneSlab" : null);
        }

        private void Fill(string stone, string slab){
            ushort Id(string name) => name == null ? (ushort)0 : DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);
            for (int x = -Length; x <= Length; x++)
            for (int z = -1; z <= 1; z++){
                void Set(int y, string name) => _world.SetVoxel(Id(name), new Vector3Int(_middle.x + x, _middle.y + y, _middle.z + z));
                Set(-1, stone);
                Set(0, z != 0 || math.abs(x) == Length ? stone : (x & 2) == 0 ? slab : null);
                Set(1, z != 0 || math.abs(x) == Length ? stone : null);
            }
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
