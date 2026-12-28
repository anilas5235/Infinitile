using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Debug = UnityEngine.Debug;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What breaking and placing costs on the main thread, in the running world: one stone at the surface, at a chunk's
    ///     corner, high in the air and deep in a cave, a torch, a plant column that falls, and groups of 64 and 65 blocks (the
    ///     last goes to the light job). Per edit: the whole call; of it the light edit without its uploads, the uploads of the
    ///     voxel and light lists, and the rest; then what the frames until the world is quiet again spend on the light job's
    ///     hand-over and on the mesh. Prints median, p95 and the longest. A timing run: it needs one focused Editor, and its
    ///     numbers are higher than a player's.
    /// </summary>
    [Category(PlayModeTestTiers.Report)]
    [Explicit(PlayModeTestTiers.ReportReason)]
    public class EditCostReport{
        private const int Warmup = 3;
        private const int Repeats = 20;

        /// <summary>One edit's times in milliseconds.</summary>
        private struct Cost{
            internal float Total, Light, Upload, LightJob, Mesh, LongestFrame;
            internal int Uploads, Frames;
        }

        private VoxelWorld _world;
        private VoxelRegistry _registry;
        private float _uploadInLight;
        private readonly List<string> _lines = new();

        private static readonly int Upload = StageClock.Register("Voxel.GpuUpload.ChunkData"), LightEdit = StageClock.Register("Voxel.Light.Edit"),
            SchedulerLight = StageClock.Register("Voxel.Scheduler.Light"), SchedulerMesh = StageClock.Register("Voxel.Scheduler.Mesh"),
            BuildDispatch = StageClock.Register("Voxel.PointBuild.Dispatch"), BuildComplete = StageClock.Register("Voxel.PointBuild.Complete"),
            Rebuild = StageClock.Register("Voxel.Render.RebuildBuffers");

        private ushort Id(string name){
            return _registry.GetIdOrThrow("std:" + name);
        }

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator BreakAndPlace_MainThreadCost(){
            yield return PlayModeFixtures.LoadGameScene();
            _world = VoxelWorld.Instance;
            _registry = DataImporter.Instance.VoxelRegistry;
            yield return Quiet(60f);
            Assert.IsTrue(_world.PipelineIdle, "the world is built");

            // LightScheduler's handler came first, so this one sees the uploads the light edit made
            void AfterLight(int2 chunk, List<(int3 position, ushort old)> edits) => _uploadInLight += StageClock.Milliseconds(Upload) - _uploadsBefore;
            _world.ChunkManager.VoxelsEdited += AfterLight;
            _world.ChunkManager.OnChunkChange += AfterVoxelUpload;
            try{
                int2 chunk = _world.Focus.Pos.xz * new int2(ChunkWidth, ChunkDepth);
                int3 middle = Surface(chunk + new int2(15, 17)), corner = Surface(chunk);
                Assert.IsTrue(FindCave(chunk, out int3 cave), "a cave under the focus");
                _lines.Add($"surface {middle}, corner {corner}, cave {cave}, draw distance {_world.DrawDistance}, " +
                           $"Burst {BurstCompiler.Options.EnableBurstCompilation}, its safety checks {BurstCompiler.Options.EnableBurstSafetyChecks}");

                int3 up = new(0, 1, 0);
                yield return Case("surface stone, middle of a chunk", One(middle + up, "Stone"));
                yield return Case("surface stone, corner of a chunk", One(corner + up, "Stone"));
                yield return Case("stone 60 over the ground", One(middle + 60 * up, "Stone"));
                yield return Case("cave stone", One(cave, "Stone"));
                yield return Case("torch at the surface", One(middle + up, "Torch"));
                yield return Case("torch in the cave", One(cave, "Torch"));
                yield return Case("cactus of 24, broken at its foot", Column(middle + up, "Cactus", 24), true);
                yield return Case("64 blocks at the surface", Box(middle + up, new int3(8, 1, 8), 64));
                yield return Case("65 blocks at the surface (light job)", Box(middle + up, new int3(9, 1, 8), 65));
            }
            finally{
                StageClock.Stop();
                _world.ChunkManager.VoxelsEdited -= AfterLight;
                _world.ChunkManager.OnChunkChange -= AfterVoxelUpload;
            }

            foreach (string line in _lines){
                Debug.Log("EditCostReport " + line);
                TestContext.WriteLine(line);
            }
        }

        private float _uploadsBefore;

        /// <summary>The uploads so far, before the next voxel's light edit adds its own.</summary>
        private void AfterVoxelUpload(Engine.Scripts.Data.Chunk _){
            _uploadsBefore = StageClock.Milliseconds(Upload);
        }

        #region Cases

        private static List<(int3 position, ushort id)> List(IEnumerable<(int3, ushort)> writes){
            return writes.ToList();
        }

        private List<(int3 position, ushort id)> One(int3 cell, string voxel){
            return List(new[]{ (cell, Id(voxel)) });
        }

        private List<(int3 position, ushort id)> Column(int3 foot, string voxel, int height){
            return List(Enumerable.Range(0, height).Select(y => (foot + new int3(0, y, 0), Id(voxel))));
        }

        private List<(int3 position, ushort id)> Box(int3 low, int3 size, int count){
            ushort stone = Id("Stone");
            return List(Enumerable.Range(0, size.x * size.y * size.z).Take(count)
                .Select(i => (low + new int3(i % size.x, i / (size.x * size.z), i / size.x % size.z), stone)));
        }

        /// <summary>
        ///     Places the voxels and breaks them again, <see cref="Repeats" /> times after a warm-up, each edit from a quiet world.
        ///     <paramref name="falls" />: one break at the foot takes the whole column, found by the player's own rules.
        /// </summary>
        private IEnumerator Case(string name, List<(int3 position, ushort id)> placed, bool falls = false){
            List<(int3 position, ushort id)> before = placed.Select(w => (w.position, _world.GetVoxel(w.position))).ToList();
            List<Cost> place = new(), take = new();
            PlantEdit plants = new(_registry, _world.ChunkManager.TryGetVoxel, _world.ChunkManager.ReadColumn);
            for (int i = 0; i < Warmup + Repeats; i++){
                yield return Edit(() => placed, place);
                yield return Edit(() => {
                    if (!falls) return before;
                    plants.Clear();
                    plants.Break(placed[0].position);
                    return plants.Writes;
                }, take);
                foreach ((int3 position, ushort id) in before) Assert.AreEqual(id, _world.GetVoxel(position), $"{name}: {position} is as it was");
            }

            _lines.Add($"{name}: place | {Text(place)}");
            _lines.Add($"{name}: break | {Text(take)}");
        }

        /// <summary>One edit from a quiet world, then the frames until it is quiet again.</summary>
        private IEnumerator Edit(Func<IReadOnlyList<(int3 position, ushort id)>> writes, List<Cost> into){
            StageClock.Start();
            _uploadInLight = _uploadsBefore = 0f;
            long start = Stopwatch.GetTimestamp();
            int set = _world.SetVoxels(writes());
            float total = (Stopwatch.GetTimestamp() - start) * (1000f / Stopwatch.Frequency);
            Assert.Greater(set, 0, "the edit changes the world");
            Cost cost = new(){
                Total = total, Upload = StageClock.Milliseconds(Upload), Light = StageClock.Milliseconds(LightEdit) - _uploadInLight, Uploads = StageClock.Calls(Upload)
            };

            StageClock.Clear();
            int quiet = 0;
            for (int frame = 0; quiet < 8; frame++){
                Assert.Less(frame, 2000, "the world gets quiet again");
                yield return null;
                float mesh = StageClock.Milliseconds(SchedulerMesh) + StageClock.Milliseconds(BuildDispatch) + StageClock.Milliseconds(BuildComplete) +
                             StageClock.Milliseconds(Rebuild);
                float light = StageClock.Milliseconds(SchedulerLight);
                bool busy = !_world.PipelineIdle || StageClock.Count(StageCount.BuildsStarted) + StageClock.Count(StageCount.BuildsFinished) > 0;
                cost.Mesh += mesh;
                cost.LightJob += light;
                cost.LongestFrame = math.max(cost.LongestFrame, mesh + light);
                StageClock.Clear();
                quiet = busy ? 0 : quiet + 1;
                if (busy) cost.Frames = frame + 1;
            }

            StageClock.Stop();
            into.Add(cost);
        }

        private static string Text(List<Cost> costs){
            List<Cost> measured = costs.Skip(Warmup).ToList();
            string Of(string name, Func<Cost, float> value){
                float[] sorted = measured.Select(value).OrderBy(v => v).ToArray();
                return string.Format(CultureInfo.InvariantCulture, "{0} {1:0.000} / {2:0.000} / {3:0.000}", name, sorted[sorted.Length / 2],
                    sorted[(int)math.ceil(sorted.Length * .95f) - 1], sorted[^1]);
            }

            return string.Join(" | ", Of("call", c => c.Total), Of("light", c => c.Light), Of("upload", c => c.Upload), Of("rest", c => c.Total - c.Light - c.Upload),
                $"uploads {measured.Max(c => c.Uploads)}", Of("then light job", c => c.LightJob), Of("mesh", c => c.Mesh), Of("longest frame of both", c => c.LongestFrame),
                $"frames {measured.Max(c => c.Frames)}") + " (ms: median / p95 / max)";
        }

        #endregion

        #region Places

        private IEnumerator Quiet(float seconds){
            float deadline = Time.realtimeSinceStartup + seconds;
            int quiet = 0;
            while (quiet < 30 && Time.realtimeSinceStartup < deadline){
                quiet = _world.PipelineIdle ? quiet + 1 : 0;
                yield return null;
            }
        }

        /// <summary>The highest block of a column.</summary>
        private int3 Surface(int2 column){
            for (int y = ChunkHeight - 80; y > 0; y--)
                if (_world.GetVoxel(new int3(column.x, y, column.y)) != 0)
                    return new int3(column.x, y, column.y);
            Assert.Fail($"no ground at {column}");
            return default;
        }

        /// <summary>The nearest deep cell of air on a floor with a ceiling not far above, in the chunks round the focus.</summary>
        private bool FindCave(int2 chunk, out int3 cell){
            for (int ring = 0; ring <= 3; ring++)
            for (int cx = -ring; cx <= ring; cx++)
            for (int cz = -ring; cz <= ring; cz++){
                if (math.max(math.abs(cx), math.abs(cz)) != ring) continue;
                for (int x = 3; x < ChunkWidth; x += 5)
                for (int z = 3; z < ChunkDepth; z += 5){
                    int2 column = chunk + new int2(cx * ChunkWidth + x, cz * ChunkDepth + z);
                    for (int y = 12; y < 60; y++){
                        cell = new int3(column.x, y, column.y);
                        if (_world.GetVoxel(cell) != 0 || _world.GetVoxel(cell + new int3(0, 1, 0)) != 0) continue;
                        if (!_registry.TryGet(_world.GetVoxel(cell - new int3(0, 1, 0)), out Voxel floor) || !floor.collision) continue;
                        return true;
                    }
                }
            }

            cell = default;
            return false;
        }

        #endregion
    }
}
