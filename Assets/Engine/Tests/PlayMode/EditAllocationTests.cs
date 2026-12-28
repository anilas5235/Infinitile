using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using static Engine.Scripts.Utils.VoxelConstants;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Engine.Tests.PlayMode{
    /// <summary>Breaking and placing allocates no managed memory: one voxel, a torch, and a group over a chunk border.</summary>
    public class EditAllocationTests{
        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
        }

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator Edits_DoNotAllocate(){
            VoxelWorld world = VoxelWorld.Instance;
            yield return AllocationTests.WaitForFocusColumn(world, 45f, true);
            yield return AllocationTests.WaitForSteadyState(PlayModeFixtures.GetPrivateField<VoxelEngineScheduler>(world, "_scheduler"), 120f);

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
                    yield return null;
                }
            }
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
