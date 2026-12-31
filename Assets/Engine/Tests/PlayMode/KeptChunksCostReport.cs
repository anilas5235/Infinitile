using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.World.Saves;
using NUnit.Framework;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Debug = UnityEngine.Debug;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What it costs to keep the edited chunks (<see cref="KeptChunks" />), in the running world: on the main thread the hand-over
    ///     of a chunk that is unloaded, against the whole unload with and without it, and the look at the packed ones once a frame.
    ///     Prints median, p95 and the longest, and the size of a copy. What a worker needs for one chunk: the report in the
    ///     EditMode fixture <c>KeptChunksTests</c>.
    ///     A timing run: it needs one focused Editor, and its numbers are higher than a player's.
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class KeptChunksCostReport{
        private const int Rounds = 6; // the first is left out

        private static readonly int Keep = StageClock.Register("Voxel.Chunk.Keep"), Unload = StageClock.Register("Voxel.Chunk.Unload");
        private readonly List<string> _lines = new();

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator KeepingChunks_Cost(){
            yield return PlayModeFixtures.LoadGameScene();
            VoxelWorld world = VoxelWorld.Instance;
            Assert.IsTrue(DataImporter.Instance.VoxelRegistry.TryGetId("std:Stone", out ushort stone));
            int2 centre = world.Focus.Pos.xz;
            List<int2> chunks = new();
            for (int x = -3; x <= 3; x++)
            for (int z = -3; z <= 3; z++)
                chunks.Add(centre + new int2(x, z));
            Dictionary<string, List<double>> times = new();
            void Add(string what, double ms){
                if (!times.TryGetValue(what, out List<double> list)) times.Add(what, list = new List<double>());
                list.Add(ms * 1000);
            }

            double bytes = 0;
            try{
                StageClock.Start();
                foreach (bool kept in new[]{ false, true })
                    for (int round = 0; round < Rounds; round++){
                        yield return Quiet(world);
                        if (kept)
                            foreach (int2 chunk in chunks)
                                world.ChunkManager.SetVoxel(stone, new int3(chunk.x * ChunkWidth + 5, 400 + round, chunk.y * ChunkDepth + 5));
                        yield return Quiet(world);
                        foreach (int2 chunk in chunks){
                            float keep = StageClock.Milliseconds(Keep), unload = StageClock.Milliseconds(Unload);
                            Assert.IsTrue(world.ChunkManager.UnloadChunk(chunk));
                            if (round == 0) continue;
                            Add(kept ? "main: unload of a kept chunk, all" : "main: unload of a chunk that is not kept", StageClock.Milliseconds(Unload) - unload);
                            if (kept) Add("main: of it the hand-over to the packing", StageClock.Milliseconds(Keep) - keep);
                        }

                        if (!kept) continue;
                        long start = Stopwatch.GetTimestamp();
                        world.Kept.Update();
                        if (round > 0) Add("main: the look at 49 leaving chunks, once a frame", Ms(start));
                        double until = Time.realtimeSinceStartupAsDouble + 10;
                        while (world.Kept.IsPacking && Time.realtimeSinceStartupAsDouble < until) world.Kept.Update();
                        bytes = (double)world.Kept.Bytes / world.Kept.CopyCount;
                    }
            }
            finally{
                StageClock.Stop();
            }

            yield return Quiet(world);
            world.Regenerate(keepEdits: false);
            yield return Quiet(world);

            _lines.Add($"draw distance {world.DrawDistance}, Burst {BurstCompiler.Options.EnableBurstCompilation}, its safety checks {BurstCompiler.Options.EnableBurstSafetyChecks}");
            _lines.Add(FormattableString.Invariant($"a copy takes {bytes / 1024:F1} KB; {KeptChunks.ShippedMaxBytes >> 20} MB hold {KeptChunks.ShippedMaxBytes / bytes:F0}"));
            foreach ((string what, List<double> list) in times){
                list.Sort();
                _lines.Add(string.Format(CultureInfo.InvariantCulture, "{0}: median {1:F1} µs, p95 {2:F1} µs, longest {3:F1} µs ({4} samples)", what,
                    list[list.Count / 2], list[(int)(list.Count * 0.95)], list[^1], list.Count));
            }

            foreach (string line in _lines){
                Debug.Log("KeptChunksCostReport " + line);
                TestContext.WriteLine(line);
            }
        }

        private static double Ms(long start){
            return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }

        private static IEnumerator Quiet(VoxelWorld world){
            float deadline = Time.realtimeSinceStartup + 60f;
            for (int quiet = 0; quiet < 10; quiet = world.PipelineIdle ? quiet + 1 : 0){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the world does not come to rest");
                yield return null;
            }
        }
    }
}
