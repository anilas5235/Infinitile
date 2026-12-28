using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Light;
using Engine.Scripts.Utils.Extensions;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;
using static Engine.Tests.EditMode.LightTestWorld;

namespace Engine.Tests.EditMode{
    /// <summary>Incremental light updates after edits.</summary>
    public partial class LightPropagationTests{
        /// <summary>500 random edits with incremental updates equal a full recomputation.</summary>
        [SlowTest]
        [Test]
        public void RandomEdits_Incremental_EqualsFullRecompute(){
            using LightTestWorld world = new(2, RandomTerrain(7));
            List<int2> lit = new();
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                lit.Add(new int2(x, z));
            NativeParallelHashMap<int2, ChunkLightData> lights = world.LightChunks(lit);

            System.Random random = new(11);
            for (int i = 1; i <= 500; i++){
                int3 p = new(random.Next(0, ChunkWidth), random.Next(95, 160), random.Next(0, ChunkDepth));
                ushort id = EditPalette[random.Next(0, EditPalette.Length)];
                world.EditAndRelight(p, id, lights).Dispose();

                if (i % 50 != 0) continue;
                NativeParallelHashMap<int2, ChunkLightData> full = world.LightChunks(lit);
                foreach (int2 c in lit) AssertEqual(full[c], lights[c], $"after {i} edits, chunk {c}");
                foreach (int2 c in lit) full[c].Dispose();
                full.Dispose();
            }

            foreach (int2 c in lit) lights[c].Dispose();
            lights.Dispose();
        }

        /// <summary>
        ///     Groups of a chunk's voxels edited at once, as a falling plant is: columns, boxes and scattered cells, some cells twice, at
        ///     the chunk's corners too, equal a full recomputation, and every partition that shows a changed light is flagged.
        /// </summary>
        [Test]
        public void GroupEdits_EqualFullRecompute([Values(3, 4)] int seed){
            using LightTestWorld world = new(2, RandomTerrain(seed));
            List<int2> lit = Lit();
            NativeParallelHashMap<int2, ChunkLightData> lights = world.LightChunks(lit);
            System.Random random = new(seed);
            for (int i = 1; i <= 24; i++){
                int3 corner = new(random.Next(0, 4) * 9, random.Next(95, 150), random.Next(0, 4) * 9);
                int3 size = (i % 3) switch{ 0 => new int3(1, 24, 1), 1 => new int3(5, 2, 5), _ => new int3(32, 20, 32) };
                List<(int3, ushort)> edits = new();
                ushort id = EditPalette[random.Next(0, EditPalette.Length)];
                for (int n = 0; n < 40; n++){
                    int3 cell = i % 3 == 2 ? new int3(random.Next(0, 32), corner.y + random.Next(0, 20), random.Next(0, 32)) :
                        corner + new int3(n / size.y % size.x, n % size.y, n / size.y / size.x % size.z);
                    edits.Add((math.min(cell, new int3(31, 511, 31)), i % 3 == 2 ? EditPalette[random.Next(0, EditPalette.Length)] : id));
                }

                ushort[][] before = i % 4 == 0 ? lit.Select(c => Decompress(lights[c])).ToArray() : null;
                using NativeArray<byte> flags = world.EditAndRelight(edits, lights);
                if (before != null) CollectionAssert.AreEqual(Flags(lit, before, lights), flags.ToArray(), $"the flags of group {i}");
                if (i % 4 == 0) AssertFull(world, lit, lights, $"after {i} groups");
            }

            Release(lit, lights);
        }

        /// <summary>
        ///     Edits at the top of the highest occupied partition, above it, and in the world's top layer: the layers the edit fills
        ///     (DEC-232) grow with the voxels it places.
        /// </summary>
        [Test]
        public void EditsAtTheLimit_EqualFullRecompute(){
            const int top = 4 * PartitionHeight - 1;
            using LightTestWorld world = new(2, p => p.y <= 100 || p is{ x: 40, z: 5 } && p.y <= top ? Stone : Air);
            List<int2> lit = Lit();
            NativeParallelHashMap<int2, ChunkLightData> lights = world.LightChunks(lit);
            (int3, ushort)[] steps ={
                (new int3(31, top, 5), BlueCrystal), (new int3(31, top, 5), Air), (new int3(30, top + 1, 5), RedLamp), (new int3(30, top + 1, 5), Air),
                (new int3(0, ChunkHeight - 1, 31), Leaves), (new int3(0, ChunkHeight - 2, 31), Lava), (new int3(0, ChunkHeight - 1, 31), Air),
                (new int3(0, ChunkHeight - 2, 31), Air), (new int3(12, 0, 12), RedLamp), (new int3(12, 101, 12), Lava)
            };
            foreach ((int3 cell, ushort id) in steps){
                world.EditAndRelight(cell, id, lights).Dispose();
                AssertFull(world, lit, lights, $"{id} at {cell}");
            }

            Release(lit, lights);
        }

        /// <summary>The flags of the 3 × 3 chunks: every partition with a voxel that changed its light or touches one that did.</summary>
        private static byte[] Flags(List<int2> lit, ushort[][] before, NativeParallelHashMap<int2, ChunkLightData> lights){
            byte[] flags = new byte[LightEditJob.ChunkCount * PartitionsPerChunk];
            for (int k = 0; k < lit.Count; k++){
                ushort[] after = Decompress(lights[lit[k]]);
                for (int x = 0; x < ChunkWidth; x++)
                for (int z = 0; z < ChunkDepth; z++)
                for (int y = 0; y < ChunkHeight; y++){
                    int i = ChunkSize.Flatten(new int3(x, y, z));
                    if (before[k][i] == after[i]) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++){
                        int3 at = new(lit[k].x * ChunkWidth + x + dx, y + dy, lit[k].y * ChunkDepth + z + dz);
                        int2 chunk = LightTestWorld.ChunkOf(at);
                        if (at.y is >= 0 and < ChunkHeight && math.all(math.abs(chunk) <= 1)) flags[LightEditJob.ChunkIndex(chunk) * PartitionsPerChunk + at.y / PartitionHeight] = 1;
                    }
                }
            }

            return flags;
        }

        private static ushort[] Decompress(in ChunkLightData light){
            ushort[] all = new ushort[VoxelsPerChunk];
            int start = 0;
            for (int n = 0; n < light.Data.CompressedLength; n++){
                int end = light.Data.NodeAt(n).Count;
                Array.Fill(all, light.Data.NodeAt(n).Value, start, end - start);
                start = end;
            }

            return all;
        }

        private static List<int2> Lit(){
            List<int2> lit = new();
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                lit.Add(new int2(x, z));
            return lit;
        }

        private static void AssertFull(LightTestWorld world, List<int2> lit, NativeParallelHashMap<int2, ChunkLightData> lights, string label){
            NativeParallelHashMap<int2, ChunkLightData> full = world.LightChunks(lit);
            foreach (int2 c in lit) AssertEqual(full[c], lights[c], $"{label}, chunk {c}");
            Release(lit, full);
        }

        private static void Release(List<int2> lit, NativeParallelHashMap<int2, ChunkLightData> lights){
            foreach (int2 c in lit) lights[c].Dispose();
            lights.Dispose();
        }

        [Test]
        public void Edit_PlacingBlockOverSkyColumn_DarkensColumnAndFlagsPartitions(){
            using LightTestWorld world = new(2, p => p.y <= 100 ? Stone : Air);
            List<int2> lit = new();
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                lit.Add(new int2(x, z));
            NativeParallelHashMap<int2, ChunkLightData> lights = world.LightChunks(lit);

            // A 3 × 3 roof at y 200 over (16, 16): the column under the centre gets side light only.
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
                world.EditAndRelight(new int3(16 + dx, 200, 16 + dz), Stone, lights).Dispose();

            Assert.AreEqual(13, VoxelLight.GetSky(LightAt(lights[Origin], new int3(16, 150, 16))));
            NativeArray<byte> changed = world.EditAndRelight(new int3(16, 200, 16), Air, lights);
            Assert.AreEqual(15, VoxelLight.GetSky(LightAt(lights[Origin], new int3(16, 150, 16))));
            int center = LightEditJob.ChunkIndex(int2.zero) * PartitionsPerChunk;
            Assert.AreEqual(1, changed[center + 150 / PartitionHeight], "the column's partition is flagged");
            Assert.AreEqual(0, changed[center + 1], "partition 1 (y 32-63) is under the ground and unchanged");
            changed.Dispose();

            foreach (int2 c in lit) lights[c].Dispose();
            lights.Dispose();
        }
    }
}
