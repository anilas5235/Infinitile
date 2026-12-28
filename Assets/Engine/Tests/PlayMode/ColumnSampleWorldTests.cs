using System.Collections;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Core;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What F3 and the console's <c>where</c> name for a column: in a loaded chunk its own biome and its own ground, not the
    ///     noise graph's, which knows no island, no volcano and no edit.
    /// </summary>
    public class ColumnSampleWorldTests{
        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        [UnityTest]
        public IEnumerator Sample_ReadsTheLoadedChunk(){
            VoxelWorld world = VoxelWorld.Instance;
            int2 at = world.Focus.Pos.xz * Engine.Scripts.Utils.VoxelConstants.ChunkWidth + 5;
            float deadline = Time.realtimeSinceStartup + 60f;
            int biome;
            while (!world.TryGetColumnBiome(at.x, at.y, out biome) && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(world.TryGetColumnBiome(at.x, at.y, out biome), "the focus chunk is loaded");

            Assert.IsTrue(world.TrySampleColumn(at.x, at.y, out ColumnSample sample));
            Assert.AreEqual(biome, sample.HardBiome);
            int ground = sample.ColumnHeight;
            Assert.AreNotEqual(0, world.GetVoxel(new int3(at.x, ground, at.y)), "the ground is a block");

            int3 raised = new(at.x, ground + 40, at.y), log = raised + new int3(0, 1, 0);
            try{
                Set(world, raised, "Stone");
                Set(world, log, "LogOak");
                Assert.IsTrue(world.TrySampleColumn(at.x, at.y, out sample));
                Assert.AreEqual(raised.y, sample.ColumnHeight, "the new stone is the ground, the log on it is not");

                Stack(world, raised, "Water", "Water", "Ice", "SnowLayer");
                Assert.IsTrue(world.TrySampleColumn(at.x, at.y, out sample));
                Assert.AreEqual(raised.y, sample.ColumnHeight, "a frozen lake with snow on it: its bed");

                Stack(world, raised, "Ice", "Ice", "Ice", "SnowLayer");
                Assert.IsTrue(world.TrySampleColumn(at.x, at.y, out sample));
                Assert.AreEqual(raised.y + 3, sample.ColumnHeight, "a glacier with snow on it: its ice");
            }
            finally{
                Stack(world, raised, null, null, null, null);
                Set(world, raised, null);
            }

            Assert.IsTrue(world.TrySampleColumn(at.x, at.y, out sample));
            Assert.AreEqual(ground, sample.ColumnHeight, "and back");
        }

        /// <summary>The shipped noise graph has fitting generated code, and the goal run's result file says so (DEC-1240).</summary>
        [UnityTest]
        public IEnumerator Noise_ComesFromTheGeneratedCode(){
            yield return null;
            Assert.AreEqual("generated noise code", VoxelWorld.Instance.NoiseSource);
        }

        /// <summary>Sets the cells over <paramref name="foot" />, from the lowest up.</summary>
        private static void Stack(VoxelWorld world, int3 foot, params string[] voxels){
            for (int i = 0; i < voxels.Length; i++) Set(world, foot + new int3(0, i + 1, 0), voxels[i]);
        }

        private static void Set(VoxelWorld world, int3 cell, string voxel){
            ushort id = voxel == null ? (ushort)0 : DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + voxel);
            world.SetVoxel(id, new Vector3Int(cell.x, cell.y, cell.z));
        }
    }
}
