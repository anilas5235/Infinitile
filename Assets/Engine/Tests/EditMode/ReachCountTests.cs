using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Diagnostics;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.EditMode{
    /// <summary>The count of what the camera cannot reach (AD-386): the joined sides of a partition and the walk through them.</summary>
    [Category(TestAreas.Engine)]
    public class ReachCountTests{
        private const int PlusX = 0, MinusX = 1, PlusY = 2, MinusY = 3, PlusZ = 4, MinusZ = 5;
        private const ushort Rock = 1;

        private static (ulong[] links, int fromSides) Links(Func<int, int, int, bool> rock, int3? from = null){
            NativeArray<ushort> voxels = new(VoxelsPerChunk, Allocator.Persistent);
            NativeArray<byte> blocking = new(ushort.MaxValue + 1, Allocator.Persistent);
            NativeArray<ulong> links = new(PartitionsPerChunk, Allocator.Persistent);
            NativeArray<byte> closed = new(PartitionWidth * PartitionHeight * PartitionDepth, Allocator.Persistent);
            NativeArray<int> stack = new(closed.Length, Allocator.Persistent);
            NativeReference<int> sides = new(Allocator.Persistent);
            try{
                blocking[Rock] = 1;
                int i = 0;
                for (int x = 0; x < ChunkWidth; x++)
                for (int z = 0; z < ChunkDepth; z++)
                for (int y = 0; y < ChunkHeight; y++)
                    voxels[i++] = rock(x, y, z) ? Rock : (ushort)0;
                new PartitionLinksJob{
                    Voxels = voxels, Blocking = blocking, Links = links, From = from ?? new int3(-1), FromSides = sides,
                    Closed = closed, Stack = stack
                }.Run();
                return (links.ToArray(), sides.Value);
            }
            finally{
                voxels.Dispose();
                blocking.Dispose();
                links.Dispose();
                closed.Dispose();
                stack.Dispose();
                sides.Dispose();
            }
        }

        private static bool Joined(ulong links, int a, int b) => (links >> (a * 6 + b) & 1) != 0;

        private static ulong Link(params (int a, int b)[] pairs){
            ulong links = 0;
            foreach ((int a, int b) in pairs) links |= 1UL << (a * 6 + b) | 1UL << (b * 6 + a);
            return links;
        }

        [Test]
        public void EmptyAndFullPartitions(){
            (ulong[] links, _) = Links((_, y, _) => y < PartitionHeight);
            Assert.AreEqual(0UL, links[0], "rock joins nothing");
            Assert.AreEqual(PartitionLinksJob.Open, links[1], "air joins everything");
        }

        [Test]
        public void ATunnel_JoinsItsTwoEndsOnly(){
            (ulong[] links, _) = Links((x, y, z) => y < PartitionHeight && !(y == 10 && z == 20));
            for (int a = 0; a < 6; a++)
            for (int b = 0; b < 6; b++)
                Assert.AreEqual(a < 2 && b < 2, Joined(links[0], a, b), $"{a} to {b}");
        }

        [Test]
        public void ABend_JoinsAroundTheCorner_AndASealedHollowJoinsNothing(){
            // from +x to the middle, then up; a hollow in the corner far from it
            (ulong[] links, _) = Links((x, y, z) => y < PartitionHeight && !(z == 16 && (x >= 16 && y == 16 || x == 16 && y >= 16)) &&
                                                   !(x is > 2 and < 6 && y is > 2 and < 6 && z is > 2 and < 6));
            Assert.IsTrue(Joined(links[0], PlusX, PlusY));
            Assert.IsTrue(Joined(links[0], PlusY, PlusX));
            Assert.IsFalse(Joined(links[0], PlusX, MinusX));
            Assert.IsFalse(Joined(links[0], MinusY, PlusZ));
        }

        [Test]
        public void CellsThatTouchAtAnEdgeOnly_AreNotJoined(){
            (ulong[] links, _) = Links((x, y, z) => y < PartitionHeight && !(y == 5 && z == 5 && x < 16) && !(y == 6 && z == 5 && x >= 16));
            Assert.IsFalse(Joined(links[0], PlusX, MinusX));
        }

        [Test]
        public void TheCamerasCell_KnowsTheSidesItReaches(){
            bool Tunnels(int x, int y, int z) => y < PartitionHeight && !(y == 10 && z == 20) && !(y == 25 && x == 3);
            (ulong[] links, int sides) = Links(Tunnels, new int3(12, 10, 20));
            Assert.AreEqual(1 << PlusX | 1 << MinusX, sides);
            Assert.IsTrue(Joined(links[0], PlusX, MinusX), "the camera's own fill counts for the links");
            Assert.IsTrue(Joined(links[0], PlusZ, MinusZ), "the other tunnel");
            Assert.IsFalse(Joined(links[0], PlusX, PlusZ));
        }

        /// <summary>A row of partitions along x; only the links given are open.</summary>
        private static bool[] Walk(int3 size, Action<Func<int3, int>, ulong[]> build, int3 start, int startSides, bool straight,
            Func<int3, bool> inside = null){
            ulong[] links = new ulong[size.x * size.y * size.z];
            PartitionWalk walk = new(size, links);
            build(walk.Index, links);
            bool[] reached = new bool[links.Length];
            walk.Run(start, startSides, straight, inside, reached);
            return reached;
        }

        [Test]
        public void AWall_StopsTheWalk_AndItsOwnPartitionStillCounts([Values] bool straight){
            bool[] reached = Walk(new int3(4, 1, 1), (at, links) => {
                links[at(new int3(0, 0, 0))] = PartitionLinksJob.Open;
                links[at(new int3(1, 0, 0))] = Link((PlusX, MinusX));
                links[at(new int3(2, 0, 0))] = 0; // rock behind an open side: its face there is drawn
                links[at(new int3(3, 0, 0))] = PartitionLinksJob.Open;
            }, new int3(0, 0, 0), 63, straight);
            CollectionAssert.AreEqual(new[]{ true, true, true, false }, reached);
        }

        /// <summary>A way out, sideways and back: the plain walk takes it, a straight view cannot.</summary>
        [Test]
        public void TheStraightWalk_NeverTurnsBack(){
            void Build(Func<int3, int> at, ulong[] links){
                links[at(new int3(0, 0, 0))] = Link((PlusX, PlusX));
                links[at(new int3(1, 0, 0))] = Link((MinusX, PlusZ));
                links[at(new int3(1, 0, 1))] = Link((MinusZ, MinusX));
                links[at(new int3(0, 0, 1))] = PartitionLinksJob.Open;
            }

            bool[] plain = Walk(new int3(2, 1, 2), Build, int3.zero, 1 << PlusX, false);
            bool[] straight = Walk(new int3(2, 1, 2), Build, int3.zero, 1 << PlusX, true);
            Assert.IsTrue(plain.All(r => r));
            Assert.AreEqual(3, straight.Count(r => r), "all but the one behind the turn back");
            Assert.IsFalse(straight[1], "(0, 0, 1)");
        }

        [Test]
        public void TheStraightWalk_StaysInsideTheGivenBox(){
            bool[] reached = Walk(new int3(5, 1, 1), (_, links) => Array.Fill(links, PartitionLinksJob.Open), new int3(2, 0, 0), 63, true, p => p.x >= 2);
            CollectionAssert.AreEqual(new[]{ false, false, true, true, true }, reached);
        }

        [Test]
        public void AboveTheWorld_TheWalkEntersFromTheTop([Values] bool straight){
            bool[] reached = Walk(new int3(1, 3, 2), (at, links) => {
                links[at(new int3(0, 2, 0))] = Link((PlusY, MinusY));
                links[at(new int3(0, 1, 0))] = 0;
                links[at(new int3(0, 2, 1))] = 0;
            }, new int3(0, 3, 0), 63, straight);
            CollectionAssert.AreEqual(new[]{ false, true, true, false, false, true }, reached);
        }

        /// <summary>
        ///     The walks must reach every partition a straight ray gets to through open cells; checked on random rock with
        ///     many rays from one eye.
        /// </summary>
        [Test]
        public void EveryPartitionARaySees_IsReached(){
            Unity.Mathematics.Random random = new(20261226);
            bool[] rock = new bool[VoxelsPerChunk];
            // walls between the partitions with a few holes, and thin rock inside
            for (int x = 0, i = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++)
            for (int y = 0; y < ChunkHeight; y++, i++)
                rock[i] = random.NextFloat() < (y % PartitionHeight == 0 ? 0.93f : 0.06f);
            bool Rock(int x, int y, int z) => rock[(x * ChunkDepth + z) * ChunkHeight + y];
            int3 eyeCell = new(16, 8 * PartitionHeight + 16, 16);
            rock[(eyeCell.x * ChunkDepth + eyeCell.z) * ChunkHeight + eyeCell.y] = false;
            (ulong[] links, int sides) = Links(Rock, eyeCell);
            PartitionWalk walk = new(new int3(1, PartitionsPerChunk, 1), links);
            bool[] plain = new bool[links.Length], straight = new bool[links.Length];
            int3 start = new(0, eyeCell.y / PartitionHeight, 0);
            walk.Run(start, sides, false, null, plain);
            walk.Run(start, sides, true, null, straight);

            HashSet<int> seen = new();
            float3 eye = (float3)eyeCell + 0.5f;
            for (int r = 0; r < 20000; r++){
                float3 dir = random.NextFloat3Direction();
                int3 cell = eyeCell, step = (int3)math.sign(dir);
                float3 delta = 1f / math.max(math.abs(dir), 1e-6f), next = 0.5f * delta;
                while (true){
                    seen.Add(cell.y / PartitionHeight); // also the partition of the rock the ray ends on
                    if (Rock(cell.x, cell.y, cell.z)) break;
                    int axis = next.x < next.y ? next.x < next.z ? 0 : 2 : next.y < next.z ? 1 : 2;
                    next[axis] += delta[axis];
                    cell[axis] += step[axis];
                    if (cell.x is < 0 or >= ChunkWidth || cell.z is < 0 or >= ChunkDepth || cell.y is < 0 or >= ChunkHeight) break;
                }
            }

            Assert.Greater(seen.Count, 2, "rays that leave their partition");
            foreach (int p in seen){
                Assert.IsTrue(plain[p], $"plain walk misses partition {p}");
                Assert.IsTrue(straight[p], $"straight walk misses partition {p}");
            }

            for (int p = 0; p < plain.Length; p++) Assert.IsTrue(plain[p] || !straight[p], "the straight walk reaches no more than the plain one");
        }

        [Test]
        public void Poses_AreRead(){
            List<ProbePose> poses = new();
            Assert.IsTrue(ProbePose.TryParse("1.5,200,-3; 4,5,6,90,-20", poses, out string problem), problem);
            Assert.AreEqual(2, poses.Count);
            Assert.AreEqual(new Vector3(1.5f, 200f, -3f), poses[0].Eye);
            Assert.AreEqual(90f, poses[1].Yaw);
            Assert.AreEqual(-20f, poses[1].Pitch);
            Assert.AreEqual(12.5f, poses[1].TimeOfDay);
            foreach (string bad in new[]{ "", "1,2", "1,2,3,4,5,6", "a,2,3", "NaN,1,1", "1e9,1,1" })
                Assert.IsFalse(ProbePose.TryParse(bad, new List<ProbePose>(), out problem), bad);
            Assert.IsNotNull(problem);
        }

        [Test]
        public void PosesOfAShotList_AreRead(){
            List<ProbePose> poses = new();
            Assert.IsTrue(ProbePose.TryReadList("Docs/Tools/shots/tour-3-spots.json", poses, out int? seed, out string problem), problem);
            Assert.IsNotEmpty(poses);
            Assert.IsFalse(ProbePose.TryReadList("Docs/Tools/shots/none.json", poses, out seed, out problem));
            StringAssert.Contains("none.json", problem);
        }

        [Test]
        public void AShotListWithItsOwnFieldOfView_IsRefused(){
            string path = System.IO.Path.Combine(Application.temporaryCachePath, "probe-pose-fov.json");
            foreach ((string fov, bool read) in new[]{ ("", true), (", \"fov\": 30", false) }){
                System.IO.File.WriteAllText(path, "{ \"name\": \"a\", \"spots\": [ { \"name\": \"s\", \"shots\": [ " +
                                                  "{ \"name\": \"near\", \"pos\": [1, 200, 3], \"yaw\": 0, \"pitch\": 0" + fov + " } ] } ] }");
                List<ProbePose> poses = new();
                Assert.AreEqual(read, ProbePose.TryReadList(path, poses, out _, out string problem), problem);
                Assert.AreEqual(read ? 1 : 0, poses.Count);
                if (!read) StringAssert.Contains("field of view", problem);
            }

            System.IO.File.Delete(path);
        }
    }
}
