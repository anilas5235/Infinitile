using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Saves;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The game is ended by force the moment the player has switched to another program: what was built up to then is on the
    ///     disk. One process builds, is told that it lost the focus and ends itself within the same call, so nothing can save
    ///     later; another one opens the world. <c>Docs/Tools/save_kill_check.py</c> starts both, as no test can outlive its own
    ///     end.
    /// </summary>
    [Explicit("Ends its own process; Docs/Tools/save_kill_check.py starts it")]
    [Category(PlayModeTestTiers.Report)]
    public class SaveKillCheck{
        private const int Small = 2;
        private const float Timeout = 120f;
        private const string WorldsVariable = "INFINITILE_KILL_WORLDS", WhenVariable = "INFINITILE_KILL_WHEN";

        private static VoxelWorld World => VoxelWorld.Instance;
        private static string Worlds => Environment.GetEnvironmentVariable(WorldsVariable);

        [UnitySetUp]
        public IEnumerator SetUp(){
            if (string.IsNullOrEmpty(Worlds)) Assert.Ignore("Docs/Tools/save_kill_check.py starts it");
            yield return PlayModeFixtures.LoadGameScene(drawDistance: Small);
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator BuildSwitchAwayAndDie(){
            string when = Environment.GetEnvironmentVariable(WhenVariable);
            WorldSession session = WorldSession.Create(Worlds, when, 4242);
            yield return Load(session);
            int2 centre = World.Focus.Pos.xz;
            List<(int3, ushort)> built = Blocks(centre, 300);
            if (when == "while-saving"){
                World.SetVoxels(built);
                World.SaveEdits(true);
                Assert.IsTrue(World.SavingEdits, "a save runs");
                built = built.Concat(Blocks(centre, 320)).ToList();
            }

            File.WriteAllLines(Path.Combine(Worlds, when + ".txt"), built.Select(b => $"{b.Item1.x} {b.Item1.y} {b.Item1.z} {b.Item2}").Prepend(session.Folder));
            World.SetVoxels(built);
            if (when == "frame-before") yield return null;
            WorldSaver.Instance.SendMessage("OnApplicationFocus", false);
            Process.GetCurrentProcess().Kill();
        }

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator WhatWasBuiltIsThere(){
            string[] files = Directory.GetFiles(Worlds, "*.txt");
            Assert.IsNotEmpty(files);
            foreach (string file in files){
                string when = Path.GetFileNameWithoutExtension(file);
                string[] lines = File.ReadAllLines(file);
                yield return Load(WorldSession.Open(lines[0]));
                int lost = 0;
                foreach (string line in lines.Skip(1)){
                    int[] n = line.Split(' ').Select(int.Parse).ToArray();
                    if (World.GetVoxel(new int3(n[0], n[1], n[2])) != n[3]) lost++;
                }

                TestContext.WriteLine($"{when}: {lines.Length - 1} blocks, {lost} lost");
                Assert.AreEqual(0, lost, when);
            }

            WorldSaver.Instance.QuitAnyway();
            yield return GameScene.Load();
            WorldSession.Current = null;
        }

        /// <summary>A floor in the air over two chunks.</summary>
        private static List<(int3, ushort)> Blocks(int2 chunk, int height){
            Assert.IsTrue(DataImporter.Instance.VoxelRegistry.TryGetId("std:Granite", out ushort id));
            List<(int3, ushort)> blocks = new();
            for (int x = 20; x < 44; x++)
            for (int z = 4; z < 20; z++) blocks.Add((new int3(chunk.x * ChunkWidth + x, height + x % 3, chunk.y * ChunkDepth + z), id));
            return blocks;
        }

        private static IEnumerator Load(WorldSession session){
            yield return WaitFor(() => WorldFailure.Happened || PlayModeFixtures.SchedulerSleeping(), "the world before was not built");
            AsyncOperation load = GameScene.Load();
            WorldSession.Current = session;
            while (!load.isDone) yield return null;
            yield return null;
            Assert.IsFalse(WorldFailure.Happened, WorldFailure.Reason);
            int quiet = 0;
            yield return WaitFor(() => (quiet = World.PipelineIdle && !World.Kept.IsPacking ? quiet + 1 : 0) > 5, "the world was not built");
        }

        private static IEnumerator WaitFor(Func<bool> done, string message){
            float deadline = Time.realtimeSinceStartup + Timeout;
            while (!done()){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail(message);
                yield return null;
            }
        }
    }
}
