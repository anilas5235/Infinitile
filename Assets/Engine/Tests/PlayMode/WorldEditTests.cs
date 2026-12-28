using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Jobs.Light;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Core;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using static Engine.Scripts.Utils.VoxelConstants;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Engine.Tests.PlayMode{
    /// <summary>Edits in the running world, with its real light scheduler: their light, what they mesh again, and no managed memory.</summary>
    public class WorldEditTests{
        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        private static IEnumerator WaitUntilQuiet(VoxelWorld world){
            yield return AllocationTests.WaitForFocusColumn(world, 45f, true);
            yield return AllocationTests.WaitForSteadyState(PlayModeFixtures.GetPrivateField<VoxelEngineScheduler>(world, "_scheduler"), 120f);
        }

        /// <summary>
        ///     Breaking and placing allocates no managed memory: one voxel, a torch, a group over a chunk border, and a cactus that
        ///     loses its foot, with what follows worked out by <see cref="PlantEdit" />.
        /// </summary>
        [UnityTest]
        [Timeout(180000)]
        public IEnumerator Edits_DoNotAllocate(){
            VoxelWorld world = VoxelWorld.Instance;
            yield return WaitUntilQuiet(world);

            int3 cell = new(world.Focus.Pos.x * ChunkWidth, 300, world.Focus.Pos.z * ChunkDepth + 9);
            ushort stone = Id("Stone"), torch = Id("Torch");
            List<(int3, ushort)>[] edits ={
                Column(cell, 1, stone), Column(cell, 1, 0), Column(cell, 1, torch), Column(cell, 1, 0),
                Border(cell, stone), Border(cell, 0)
            };
            // The first round grows the reused lists and compiles the jobs
            for (int round = 0; round < 3; round++){
                foreach (List<(int3, ushort)> edit in edits){
                    int set = 0;
                    TestDelegate run = () => set = world.SetVoxels(edit);
                    if (round < 2) run();
                    else Assert.That(run, Is.Not.AllocatingGCMemory());
                    Assert.AreEqual(edit.Count, set, "every voxel changed");
                    AssertLit(world, cell);
                    yield return null;
                }
            }

            PlantEdit plants = world.CreatePlantEdit();
            List<(int3, ushort)> cactus = Column(cell, 24, Id("Cactus"));
            for (int round = 0; round < 3; round++){
                world.SetVoxels(cactus);
                int set = 0;
                TestDelegate fall = () => {
                    plants.Clear();
                    plants.Break(cell);
                    set = world.SetVoxels(plants.Writes);
                };
                if (round < 2) fall();
                else Assert.That(fall, Is.Not.AllocatingGCMemory());
                Assert.AreEqual(cactus.Count, set, "the whole cactus falls");
                AssertLit(world, cell);
                yield return null;
            }
        }

        /// <summary>The 3 x 3 chunks around the edit are lit, so the edit was lit at once and not left to the light job.</summary>
        private static void AssertLit(VoxelWorld world, int3 cell){
            int2 center = new(VoxelUtils.FloorDivide(cell.x, ChunkWidth), VoxelUtils.FloorDivide(cell.z, ChunkDepth));
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                Assert.IsTrue(world.ChunkManager.TryGetChunk(center + new int2(x, z), out Chunk chunk) && chunk.LightReady, "lit by the light edit");
        }

        /// <summary>
        ///     A group in the ground around the corner of four chunks: the light of all chunks it can reach equals a full relight, and
        ///     every partition whose light changed waits to be meshed again.
        /// </summary>
        [UnityTest]
        [Timeout(180000)]
        public IEnumerator GroupOverAChunkCorner_EqualsAFullRelight(){
            VoxelWorld world = VoxelWorld.Instance;
            yield return WaitUntilQuiet(world);
            int2 focus = world.Focus.Pos.xz;
            Assert.IsTrue(world.TrySampleColumn(focus.x * ChunkWidth, focus.y * ChunkDepth, out ColumnSample sample));
            ushort[] mix ={ 0, 0, Id("Stone"), Id("Torch"), Id("Leaves") };
            System.Random random = new(5);
            List<(int3 position, ushort id)> group = new(), before = new();
            for (int x = -2; x < 2; x++)
            for (int z = -2; z < 2; z++)
            for (int y = -1; y <= 2; y++){
                int3 cell = new(focus.x * ChunkWidth + x, sample.ColumnHeight + y, focus.y * ChunkDepth + z);
                group.Add((cell, mix[random.Next(mix.Length)]));
                before.Add((cell, world.GetVoxel(cell)));
            }

            int2[] reached = Enumerable.Range(0, 16).Select(i => focus + new int2(i / 4 - 2, i % 4 - 2)).ToArray();
            try{
                foreach (List<(int3, ushort)> edit in new[]{ group, before }){
                    ushort[][] old = reached.Select(c => LightOf(world, c)).ToArray();
                    Assert.Greater(world.SetVoxels(edit), 10);
                    ushort[][] full = Relight(world, reached);
                    int changed = 0;
                    for (int c = 0; c < reached.Length; c++){
                        ushort[] now = LightOf(world, reached[c]);
                        Assert.IsTrue(full[c].AsSpan().SequenceEqual(now), $"the light of chunk {reached[c]}");
                        for (int p = 0; p < PartitionsPerChunk; p++){
                            int3 partition = new(reached[c].x, p, reached[c].y);
                            if (!world.ChunkManager.PartitionHasVoxels(partition) || !Differs(old[c], now, p)) continue;
                            changed++;
                            Assert.IsTrue(world.ChunkManager.ShouldReMesh(partition), $"partition {partition} is meshed again");
                        }
                    }

                    Assert.Greater(changed, 3, "the light changed on both sides of the borders");
                    yield return WaitUntilQuiet(world);
                }
            }
            finally{
                world.SetVoxels(before);
            }
        }

        private static bool Differs(ushort[] a, ushort[] b, int partition){
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++){
                int start = ChunkSize.Flatten(new int3(x, partition * PartitionHeight, z));
                if (!a.AsSpan(start, PartitionHeight).SequenceEqual(b.AsSpan(start, PartitionHeight))) return true;
            }

            return false;
        }

        private static ushort[] LightOf(VoxelWorld world, int2 position){
            Assert.IsTrue(world.ChunkManager.TryGetChunk(position, out Chunk chunk) && chunk.LightReady, $"chunk {position} is lit");
            return Decompress(chunk.LightData);
        }

        private static ushort[] Decompress(in ChunkLightData light){
            ushort[] all = new ushort[VoxelsPerChunk];
            int start = 0;
            for (int n = 0; n < light.Data.CompressedLength; n++){
                int end = light.Data.NodeAt(n).Count;
                all.AsSpan(start, end - start).Fill(light.Data.NodeAt(n).Value);
                start = end;
            }

            return all;
        }

        /// <summary>The light of the chunks as the light job makes it from their voxels, from nothing.</summary>
        private static ushort[][] Relight(VoxelWorld world, int2[] chunks){
            NativeParallelHashMap<int2, ChunkVoxelData> voxels = new(9 * chunks.Length, Allocator.TempJob);
            NativeParallelHashMap<int2, ChunkLightData> results = new(chunks.Length, Allocator.TempJob);
            NativeList<int2> jobs = new(Allocator.TempJob);
            foreach (int2 c in chunks){
                jobs.Add(c);
                for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++){
                    Assert.IsTrue(world.ChunkManager.TryGetChunk(c + new int2(x, z), out Chunk chunk));
                    voxels.TryAdd(chunk.Position, chunk.VoxelData);
                }
            }

            new LightJob{
                Jobs = jobs, Chunks = voxels.AsReadOnly(), Table = DataImporter.Instance.VoxelRegistry.GetLightTable(), Results = results.AsParallelWriter()
            }.Schedule(jobs.Length, 1).Complete();
            ushort[][] light = chunks.Select(c => Decompress(results[c])).ToArray();
            foreach (int2 c in chunks) results[c].Dispose();
            voxels.Dispose();
            results.Dispose();
            jobs.Dispose();
            return light;
        }

        private static ushort Id(string name){
            return DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);
        }

        private static List<(int3, ushort)> Column(int3 foot, int height, ushort id){
            return Enumerable.Range(0, height).Select(y => (foot + new int3(0, y, 0), id)).ToList();
        }

        /// <summary>A column of 12 on each side of the chunk's border at x.</summary>
        private static List<(int3, ushort)> Border(int3 foot, ushort id){
            return Column(foot, 12, id).Concat(Column(foot - new int3(1, 0, 0), 12, id)).ToList();
        }
    }
}
