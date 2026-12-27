using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Engine.Editor.Performance;
using Engine.Scripts.Commands;
using Engine.Scripts.Data;
using Engine.Scripts.Settings;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using Unity.PerformanceTesting;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.Performance{
    /// <summary>
    ///     The largest <c>fill</c> the console takes, cut into the ground of a forest: the column writes, and the search for
    ///     the plants that lose their hold with it. The game spreads both over frames (<see cref="VoxelEditTask" />); the
    ///     row times all of it, so it says how long a player waits.
    /// </summary>
    [TestFixture, Explicit(PerfTiers.DetailReason), Category(PerfTiers.Detail)]
    internal class PlantEditBenchmark{
        private const int WarmupCount = 2, MeasurementCount = 10, Side = 128, Height = CellBox.MaxCells / (Side * Side), RunsAtOnce = 256;

        [Test, Performance]
        public void Fill_ForestGround_Ms(){
            using PerfWorld world = PerfWorld.Load();
            PerfSample sample = new PerfSampler(world).Sample(PerfSamples.Rows.First(r => r.Name == "Biome.Forest"));
            int2 first = new(sample.chunks[0].x, sample.chunks[0].z);
            int chunksAcross = Side / ChunkWidth;
            VoxelEngineSettings settings = ScriptableObject.CreateInstance<VoxelEngineSettings>();
            ChunkManager manager = null;
            try{
                settings.Chunk = new ChunkSettings{ DrawDistance = chunksAcross };
                settings.Scheduler = new SchedulerSettings();
                settings.Renderer = new RendererSettings();
                manager = new ChunkManager(settings);
                using (NativeParallelHashMap<int2, ChunkVoxelData> chunks = world.Generate(Enumerable.Range(0, chunksAcross * chunksAcross).Select(i => first + new int2(i % chunksAcross, i / chunksAcross)), true))
                    manager.AddChunks(chunks); // the manager owns the chunk data from here on

                int3 low = new(first.x * ChunkWidth, sample.place.y - Height / 2, first.y * ChunkDepth);
                List<(int3, int, ushort)> cut = new(), back = new();
                for (int x = 0; x < Side; x++)
                for (int z = 0; z < Side; z++)
                    cut.Add((low + new int3(x, 0, z), Height, 0));
                PlantEdit plants = new(world.Registry, manager.TryGetVoxel, manager.ReadColumn);
                List<VoxelRun> before = new();
                List<VoxelWrite> lost = new();
                List<(int3 bottom, int height, ushort id)> column = new();
                SampleGroup write = new("fill, columns written ms", SampleUnit.Millisecond), follow = new("fill, plants followed ms", SampleUnit.Millisecond);
                for (int i = 0; i < WarmupCount + MeasurementCount; i++){
                    back.Clear();
                    before.Clear();
                    lost.Clear();
                    Stopwatch watch = Stopwatch.StartNew();
                    manager.WriteColumns(cut, back, out int missed);
                    double written = watch.Elapsed.TotalMilliseconds;
                    foreach ((int3 b, int height, ushort id) in back) before.Add(new VoxelRun(new Vector3Int(b.x, b.y, b.z), height, id));
                    watch.Restart();
                    for (int done = 0; done < before.Count;){
                        plants.Clear();
                        done += math.max(1, VoxelWorldCommands.PlanAfter(plants, before, done, RunsAtOnce, null, lost, column));
                    }

                    double followed = watch.Elapsed.TotalMilliseconds;
                    Assert.AreEqual(0, missed, "every column of the box is loaded");
                    Assert.IsNotEmpty(lost, "the box takes the hold from some plants");
                    manager.WriteColumns(back, new List<(int3, int, ushort)>(), out _);
                    if (i < WarmupCount) continue;
                    Measure.Custom(write, written);
                    Measure.Custom(follow, followed);
                }

                TestContext.WriteLine($"{Side} × {Height} × {Side} cells at {low}, {before.Count} runs, {lost.Count} plant cells broken");
            }
            finally{
                manager?.Dispose();
                Object.DestroyImmediate(settings);
            }
        }
    }
}
