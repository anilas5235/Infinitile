using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.Render;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;
using FrustumPlanes = Engine.Scripts.Render.FrustumPlanes;
using Object = UnityEngine.Object;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The walk of the view through the partitions (AD-402) against a plain search that goes from partition to partition,
    ///     and the links it keeps while chunks change and the camera moves against those read anew.
    /// </summary>
    [Category(TestAreas.Engine)]
    public unsafe class ViewWalkTests{
        private const int Width = 7, Sides = PartitionLinks.Sides;
        private const ushort Rock = TestFixtures.Stone;
        private static readonly int3 Size = new(Width, PartitionsPerChunk, Width);
        private GameObject _object;
        private Camera _camera;
        private readonly Plane[] _scratch = new Plane[FrustumPlanes.Count];

        [SetUp]
        public void SetUp(){
            _object = new GameObject("view walk"){ hideFlags = HideFlags.HideAndDontSave };
            _camera = _object.AddComponent<Camera>();
            _camera.enabled = false;
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 1000f;
            _camera.aspect = 16f / 9f;
        }

        [TearDown]
        public void TearDown(){
            Object.DestroyImmediate(_object);
        }

        private FrustumPlanes Look(float3 eye, quaternion rotation, float fov){
            _camera.fieldOfView = fov;
            _camera.transform.SetPositionAndRotation(eye, rotation);
            return FrustumPlanes.FromCamera(_camera, _scratch);
        }

        private static ulong LinksOf(int sides){
            ulong links = 0;
            for (int a = 0; a < Sides; a++)
                if ((sides >> a & 1) != 0) links |= (ulong)sides << (a * Sides);
            return links;
        }

        /// <summary>Air, rock, a few groups of joined sides with things that reach out, and now and then one not known.</summary>
        private static ulong RandomLinks(ref Random random, float unknown){
            float kind = random.NextFloat();
            if (kind < unknown) return PartitionLinks.Unknown;
            ulong reach = random.NextFloat() < 0.3f ? (ulong)random.NextInt(1 << Sides) << PartitionLinks.ReachShift : 0;
            if (kind < 0.35f) return PartitionLinks.Open | reach;
            if (kind < 0.55f) return 0;
            return LinksOf(random.NextInt(1 << Sides)) | LinksOf(random.NextInt(1 << Sides)) | reach;
        }

        private static bool InBox(int3 p) => math.all(p >= 0) && math.all(p < Size);

        /// <summary>The plain search: from partition to partition, for each octant and every side entered.</summary>
        private static HashSet<int3> Search(Func<int3, ulong> links, Func<int3, bool> inside, int startY, int startSides){
            HashSet<int3> reached = new();
            int3 start = new(Width / 2, startY, Width / 2);
            for (int octant = 0; octant < 8; octant++){
                int[] way ={ octant & 1, 2 + (octant >> 1 & 1), 4 + (octant >> 2 & 1) };
                HashSet<(int3 at, int from, bool wild)> seen = new();
                Queue<(int3 at, int from, bool wild)> open = new();

                void Enter(int3 p, int side, bool wild){
                    if (!InBox(p) || !inside(p)) return;
                    wild |= links(p) >> PartitionLinks.WildShift != 0;
                    reached.Add(p);
                    if (seen.Add((p, side, wild))) open.Enqueue((p, side, wild));
                }

                void Leave(int3 p, int sides, bool wild){
                    foreach (int side in way){
                        if (!wild && (sides >> side & 1) == 0) continue;
                        int3 next = p;
                        next[side / 2] += side % 2 == 0 ? 1 : -1;
                        Enter(next, side ^ 1, wild);
                    }
                }

                if (startY >= PartitionsPerChunk){
                    if (way[1] == 2) continue;
                    for (int x = start.x; x is >= 0 and < Width; x += way[0] == 0 ? 1 : -1)
                    for (int z = start.z; z is >= 0 and < Width; z += way[2] == 4 ? 1 : -1)
                        Enter(new int3(x, PartitionsPerChunk - 1, z), 2, false);
                }
                else{
                    reached.Add(start);
                    Leave(start, startSides, links(start) >> PartitionLinks.WildShift != 0);
                }

                while (open.Count > 0){
                    (int3 at, int from, bool wild) = open.Dequeue();
                    Leave(at, (int)(links(at) >> (from * Sides)) & 63, wild);
                }
            }

            return reached;
        }

        private static bool IsDrawn(HashSet<int3> reached, int3 p, ulong links){
            if (reached.Contains(p)) return true;
            int sides = (int)(links >> PartitionLinks.ReachShift) & 63;
            for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            for (int z = -1; z <= 1; z++){
                int need = (x > 0 ? 1 : x < 0 ? 2 : 0) | (y > 0 ? 4 : y < 0 ? 8 : 0) | (z > 0 ? 16 : z < 0 ? 32 : 0);
                if (need == 0 || (sides & need) != need) continue;
                int3 beside = p + new int3(x, y, z);
                if (beside.y == PartitionsPerChunk) return true; // the air above the world
                bool column = beside.x is >= 0 and < Width && beside.z is >= 0 and < Width;
                if (!column && beside.y >= 0 || reached.Contains(beside)) return true;
            }

            return false;
        }

        [Test]
        public void TheWalk_FindsWhatThePlainSearchFinds([Values(0f, 0.04f)] float unknown){
            Random random = new(20261227);
            const int columns = Width * Width;
            using NativeArray<ushort> rows = new(columns * ViewWalkKernel.RowsPerColumn, Allocator.Persistent);
            using NativeArray<ushort> insideRows = new(columns, Allocator.Persistent), walked = new(columns, Allocator.Persistent);
            using NativeArray<uint> drawn = new(columns, Allocator.Persistent);
            using NativeArray<ulong> column = new(PartitionsPerChunk, Allocator.Persistent);
            ushort* rowsPtr = (ushort*)Ptr(rows);
            int left = 0, reachedOut = 0;
            for (int round = 0; round < 150; round++){
                int2 origin = random.NextInt2(-40, 40);
                ulong[,,] links = new ulong[Width, PartitionsPerChunk, Width];
                for (int x = 0; x < Width; x++)
                for (int z = 0; z < Width; z++){
                    ulong* of = (ulong*)Ptr(column);
                    for (int y = 0; y < PartitionsPerChunk; y++) of[y] = links[x, y, z] = RandomLinks(ref random, unknown);
                    ViewWalkKernel.SetRows(of, rowsPtr + ViewWalkKernel.Slot(origin + new int2(x, z), Width) * ViewWalkKernel.RowsPerColumn);
                }

                float3 eye = new float3(origin.x + Width / 2, 0, origin.y + Width / 2) * PartitionWidth + random.NextFloat3(new float3(32, 600, 32));
                FrustumPlanes planes = Look(eye, random.NextQuaternionRotation(), random.NextFloat(20f, 100f));
                int startY = math.min((int)eye.y / PartitionHeight, PartitionsPerChunk), sides = random.NextInt(64);
                int count = ViewWalkKernel.Run(new ViewWalkInput{
                    Width = Width, Origin = origin, StartY = startY, StartSides = sides, Planes = planes, Rows = rowsPtr,
                    Inside = (ushort*)Ptr(insideRows), Walked = (ushort*)Ptr(walked), Drawn = (uint*)Ptr(drawn)
                });

                // the frustum: nothing it touches is missing, and nothing far from it is in
                FrustumPlanes noNear = planes;
                noNear[FrustumPlanes.Near] = new float4(0, 0, 0, 1);
                bool Inside(int3 p) => (insideRows[p.x * Width + p.z] >> p.y & 1) != 0;
                HashSet<int3> reached = Search(p => links[p.x, p.y, p.z], Inside, startY, sides);
                int expected = 0;
                for (int x = 0; x < Width; x++)
                for (int z = 0; z < Width; z++)
                for (int y = 0; y < PartitionsPerChunk; y++){
                    int3 p = new(x, y, z);
                    float3 low = new float3(origin.x + x, y, origin.y + z) * PartitionWidth;
                    if (FrustumCulling.IsVisible(low, low + 32f, noNear)) Assert.IsTrue(Inside(p), $"round {round}: {p} is in the frustum");
                    if (!FrustumCulling.IsVisible(low - 1f, low + 33f, noNear)) Assert.IsFalse(Inside(p), $"round {round}: {p} is not in the frustum");
                    bool draw = IsDrawn(reached, p, links[x, y, z]);
                    Assert.AreEqual(draw, (drawn[x * Width + z] >> y & 1) != 0, $"round {round}: {p}, start {startY}, reached {reached.Contains(p)}");
                    if (draw) expected++;
                    if (draw && !reached.Contains(p)) reachedOut++;
                    if (Inside(p) && !draw) left++;
                }

                Assert.AreEqual(expected, count);
            }

            Assert.Greater(left, 1000, "partitions in the frustum left out");
            Assert.Greater(reachedOut, 100, "partitions drawn only for what reaches out of them");
        }

        private static void* Ptr<T>(NativeArray<T> array) where T : struct{
            return Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(array);
        }

        /// <summary>
        ///     Straight views through a world of voxels, cell by cell: every partition one passes has to be drawn, and the one
        ///     with the voxel it ends at. Knows nothing of sides, links and octants.
        /// </summary>
        [Test]
        public void EveryPartitionAViewPasses_IsDrawn(){
            const int width = 5, columns = width * width, cells = width * ChunkWidth, height = 160;
            using VoxelViewTable table = new(8, Allocator.Persistent);
            table.Set(Rock, VoxelViewTable.Blocks);
            using NativeArray<ushort> rows = new(columns * ViewWalkKernel.RowsPerColumn, Allocator.Persistent);
            using NativeArray<ushort> insideRows = new(columns, Allocator.Persistent), walked = new(columns, Allocator.Persistent);
            using NativeArray<uint> drawn = new(columns, Allocator.Persistent);
            Random random = new(4711);
            bool[] rock = CarvedRock(ref random, cells, height);
            bool IsRock(int3 c) => c.y < height && rock[(c.x * cells + c.z) * height + c.y];
            int2 origin = new(-9, 4);
            ushort* rowsPtr = (ushort*)Ptr(rows);
            int far = 0, leftOut = 0, inRock = 0;
            ChunkVoxelData middle = default;
            try{
                for (int x = 0; x < width; x++)
                for (int z = 0; z < width; z++){
                    ChunkVoxelData data = new(16 * ChunkWidth * ChunkDepth);
                    for (int cx = x * ChunkWidth; cx < (x + 1) * ChunkWidth; cx++)
                    for (int cz = z * ChunkDepth; cz < (z + 1) * ChunkDepth; cz++){
                        for (int y = 0; y < height;){
                            int from = y;
                            bool solid = IsRock(new int3(cx, y, cz));
                            while (y < height && IsRock(new int3(cx, y, cz)) == solid) y++;
                            data.AddVoxels(solid ? Rock : (ushort)0, y - from);
                        }

                        data.AddVoxels(0, ChunkHeight - height);
                    }

                    data.CreateLinks(table);
                    ViewWalkKernel.SetRows(data.Links.Ptr, rowsPtr + ViewWalkKernel.Slot(origin + new int2(x, z), width) * ViewWalkKernel.RowsPerColumn);
                    if (x == width / 2 && z == width / 2) middle = data;
                    else data.Dispose();
                }

                float3 corner = new float3(origin.x, 0, origin.y) * ChunkWidth;
                for (int round = 0; round < 60; round++){
                    int3 cell; // in the middle column, now and then over the hills or over the world
                    do cell = new int3(width / 2 * ChunkWidth + random.NextInt(ChunkWidth), round % 8 == 0 ? random.NextInt(height, 600) : random.NextInt(height), width / 2 * ChunkDepth + random.NextInt(ChunkDepth));
                    while (IsRock(cell));
                    float3 eye = cell + random.NextFloat3(0.05f, 0.95f);
                    quaternion rotation = random.NextQuaternionRotation();
                    float fov = random.NextFloat(30f, 100f);
                    int startSides = cell.y >= ChunkHeight ? 63 : PartitionLinks.SidesFrom(middle.Data, table, cell.x % ChunkWidth, cell.y, cell.z % ChunkDepth);
                    ViewWalkKernel.Run(new ViewWalkInput{
                        Width = width, Origin = origin, StartY = math.min(cell.y / PartitionHeight, PartitionsPerChunk), StartSides = startSides,
                        Planes = Look(corner + eye, rotation, fov), Rows = rowsPtr, Inside = (ushort*)Ptr(insideRows), Walked = (ushort*)Ptr(walked),
                        Drawn = (uint*)Ptr(drawn)
                    });
                    for (int column = 0; column < columns; column++) leftOut += math.countbits(insideRows[column] & ~drawn[column]);

                    float2 edge = math.tan(math.radians(fov) / 2f) * new float2(_camera.aspect, 1f);
                    for (int view = 0; view < 300; view++){
                        float3 way = math.rotate(rotation, new float3(random.NextFloat2(-edge, edge), 1f));
                        int3 at = cell, step = (int3)math.sign(way), last = -1;
                        float3 each = math.abs(1f / way), next = math.select(at + 1 - eye, eye - at, way < 0f) * each;
                        for (int passed = 0;;){
                            if (at.y < ChunkHeight){
                                int3 partition = at / PartitionWidth;
                                if (!partition.Equals(last)){
                                    last = partition;
                                    if (++passed == 4) far++;
                                    Assert.IsTrue((drawn[partition.x * width + partition.z] >> partition.y & 1) != 0,
                                        $"round {round}: a view from {eye} along {way} passes {at} in {partition}, which is not drawn");
                                }

                                if (IsRock(at)){
                                    inRock++;
                                    break;
                                }
                            }

                            int axis = next.x < next.y ? next.x < next.z ? 0 : 2 : next.y < next.z ? 1 : 2;
                            at[axis] += step[axis];
                            next[axis] += each[axis];
                            if (math.any(at.xz < 0) || math.any(at.xz >= cells) || at.y < 0 || at.y >= ChunkHeight && step.y >= 0) break;
                        }
                    }
                }
            }
            finally{
                middle.Dispose();
            }

            Assert.Greater(far, 500, "views through four partitions or more");
            Assert.Greater(inRock, 5000, "views that end at rock");
            Assert.Greater(leftOut, 500, "partitions in the frustum left out");
        }

        /// <summary>Hills of rock with winding tunnels, some of them walled up again, and single blocks taken out.</summary>
        private static bool[] CarvedRock(ref Random random, int cells, int height){
            bool[] rock = new bool[cells * cells * height];
            for (int x = 0; x < cells; x++)
            for (int z = 0; z < cells; z++){
                int top = 125 + (int)(25f * math.sin(x * 0.05f) * math.cos(z * 0.07f));
                for (int y = 0; y < top; y++) rock[(x * cells + z) * height + y] = random.NextInt(50) != 0;
            }

            for (int tunnel = 0; tunnel < 45; tunnel++){
                float3 at = random.NextFloat3(new float3(cells, 130, cells)), way = random.NextFloat3Direction();
                for (int i = 0; i < 50; i++){
                    int radius = random.NextInt(2, 5);
                    bool wall = random.NextInt(25) == 0;
                    for (int x = -radius; x <= radius; x++)
                    for (int y = -radius; y <= radius; y++)
                    for (int z = -radius; z <= radius; z++){
                        int3 c = (int3)math.floor(at) + new int3(x, y, z);
                        if (x * x + y * y + z * z > radius * radius || math.any(c < 0) || math.any(c >= new int3(cells, height, cells))) continue;
                        rock[(c.x * cells + c.z) * height + c.y] = wall;
                    }

                    way = math.normalize(way + 0.4f * random.NextFloat3Direction());
                    at += 2f * way;
                }
            }

            return rock;
        }

        [Test]
        public void TheSidesOfACell_AreThoseItsAirTouches(){
            using VoxelViewTable table = new(8, Allocator.Persistent);
            table.Set(Rock, VoxelViewTable.Blocks);
            Random random = new(5);
            HashSet<int> found = new();
            for (int round = 0; round < 4; round++){
                bool[] rock = new bool[VoxelsPerChunk];
                float share = 0.6f + 0.05f * round; // about where the air falls apart into pockets
                for (int i = 0; i < rock.Length; i++) rock[i] = random.NextFloat() < share;
                bool IsRock(int3 c) => rock[(c.x * ChunkDepth + c.z) * ChunkHeight + c.y];
                ChunkVoxelData data = new(4096);
                for (int i = 0; i < rock.Length; i++) data.AddVoxels(rock[i] ? Rock : (ushort)0, 1);
                try{
                    for (int probe = 0; probe < 40; probe++){
                        int3 cell = random.NextInt3(new int3(ChunkWidth, ChunkHeight, ChunkDepth));
                        int sides = 0;
                        if (!IsRock(cell)){
                            int bottom = cell.y / PartitionHeight * PartitionHeight;
                            HashSet<int3> seen = new(){ cell };
                            Queue<int3> open = new(seen);
                            while (open.Count > 0){
                                int3 at = open.Dequeue();
                                for (int side = 0; side < Sides; side++){
                                    int3 next = at;
                                    next[side / 2] += side % 2 == 0 ? 1 : -1;
                                    if (next.y < bottom || next.y >= bottom + PartitionHeight || math.any(next.xz < 0) || math.any(next.xz >= ChunkWidth)) sides |= 1 << side;
                                    else if (!IsRock(next) && seen.Add(next)) open.Enqueue(next);
                                }
                            }
                        }

                        Assert.AreEqual(sides, PartitionLinks.SidesFrom(data.Data, table, cell.x, cell.y, cell.z), $"round {round}, {cell}");
                        found.Add(sides);
                    }
                }
                finally{
                    data.Dispose();
                }
            }

            Assert.Greater(found.Count, 5, "different answers");
        }

        /// <summary>
        ///     Chunks come and go, blocks are broken and placed, meshes are drawn and released, the camera moves: after each
        ///     step the walk that kept its links finds what one that reads them all finds.
        /// </summary>
        [Test]
        public void TheKeptLinks_AreThoseOfTheWorld(){
            using VoxelViewTable table = new(8, Allocator.Persistent);
            table.Set(Rock, VoxelViewTable.Blocks);
            VoxelEngineSettings settings = TestFixtures.CreateSettings(3);
            ChunkManager manager = new(settings);
            manager.OnChunkChange += c => manager.VoxelsUploaded(c.Position);
            using ViewWalk kept = new(2);
            Random random = new(77);
            uint[] a = new uint[25], b = new uint[25];
            int leftOut = 0, walks = 0;
            try{
                for (int x = -3; x <= 3; x++)
                for (int z = -3; z <= 3; z++) Add(new int2(x, z));
                DrawAll();
                float3 eye = new(16f, 120f, 16f);
                for (int step = 0; step < 400; step++){
                    int2 chunk = random.NextInt2(-3, 4);
                    int3 partition = new(chunk.x, random.NextInt(0, 5), chunk.y);
                    switch (random.NextInt(9)){
                        case 0 or 1:
                            if (manager.IsChunkLoaded(chunk))
                                manager.SetVoxel(random.NextBool() ? Rock : (ushort)0, new int3(chunk.x, 0, chunk.y) * 32 + random.NextInt3(new int3(32, 130, 32)), random.NextBool());
                            break;
                        case 2 or 3:
                            manager.PartitionDrawn(partition, manager.BuildVersion(chunk), table);
                            break;
                        case 4:
                            manager.PartitionReleased(partition);
                            break;
                        case 5:
                            if (!manager.UnloadChunk(chunk)) Add(chunk);
                            break;
                        case 6:
                            if (random.NextInt(3) == 0) DrawAll();
                            break;
                        case 7:
                            eye = random.NextFloat3(new float3(-60f, 101f, -60f), new float3(60f, 560f, 60f));
                            break;
                        case 8:
                            if (manager.IsChunkLoaded(chunk))
                                manager.WriteColumns(new[]{ (new int3(chunk.x * 32 + random.NextInt(32), random.NextInt(60), chunk.y * 32 + random.NextInt(32)), 40, (ushort)0) },
                                    new List<(int3, int, ushort)>(), out _);
                            break;
                    }

                    FrustumPlanes planes = Look(eye, quaternion.LookRotation(math.normalize(new float3(random.NextFloat(-1, 1), -0.5f, random.NextFloat(-1, 1))), math.up()), 60f);
                    ReachedPartitions now = kept.Update(_camera, planes, manager, table);
                    using ViewWalk fresh = new(2);
                    ReachedPartitions expected = fresh.Update(_camera, planes, manager, table);
                    Assert.AreEqual(expected.Bits != null, now.Bits != null, $"step {step}");
                    if (now.Bits == null) continue;
                    Assert.AreEqual(expected.Origin, now.Origin);
                    now.Bits.GetData(a);
                    expected.Bits.GetData(b);
                    CollectionAssert.AreEqual(b, a, $"step {step}");
                    walks++;
                    if (kept.Reached < 25 * PartitionsPerChunk / 2) leftOut++;

                    int before = kept.Walks;
                    kept.Update(_camera, planes, manager, table);
                    Assert.AreEqual(before, kept.Walks, "nothing changed, no walk");
                }
            }
            finally{
                manager.Dispose();
                Object.DestroyImmediate(settings);
            }

            Assert.Greater(walks, 200);
            Assert.Greater(leftOut, 100);

            void Add(int2 position){
                ChunkVoxelData data = new(2 * ChunkWidth * ChunkDepth);
                for (int column = 0; column < ChunkWidth * ChunkDepth; column++){
                    data.AddVoxels(Rock, 100);
                    data.AddVoxels(0, ChunkHeight - 100);
                }

                data.CreateLinks(table);
                Assert.IsTrue(manager.AddChunk(position, data, out _));
                manager.VoxelsUploaded(position);
            }

            void DrawAll(){
                for (int x = -3; x <= 3; x++)
                for (int z = -3; z <= 3; z++){
                    manager.VoxelsUploaded(new int2(x, z));
                    for (int y = 0; y < PartitionsPerChunk; y++) manager.PartitionDrawn(new int3(x, y, z), manager.BuildVersion(new int2(x, z)), table);
                }
            }
        }

        /// <summary>In rock, with the near plane in rock and below the world nothing may be left out.</summary>
        [Test]
        public void WithTheEyeOrTheNearPlaneInRock_EverythingIsDrawn(){
            using VoxelViewTable table = new(8, Allocator.Persistent);
            table.Set(Rock, VoxelViewTable.Blocks);
            VoxelEngineSettings settings = TestFixtures.CreateSettings(1);
            ChunkManager manager = new(settings);
            using ViewWalk walk = new(1);
            try{
                ChunkVoxelData data = new(2 * ChunkWidth * ChunkDepth);
                for (int column = 0; column < ChunkWidth * ChunkDepth; column++){
                    data.AddVoxels(Rock, 100);
                    data.AddVoxels(0, ChunkHeight - 100);
                }

                data.CreateLinks(table);
                manager.AddChunk(int2.zero, data, out _);
                bool LeavesOut(float3 eye, float pitch) =>
                    walk.Update(_camera, Look(eye, quaternion.Euler(math.radians(pitch), 0f, 0f), 60f), manager, table).Bits != null;
                Assert.IsTrue(LeavesOut(new float3(5.5f, 100.5f, 5.5f), 90f));
                Assert.IsFalse(LeavesOut(new float3(5.5f, 99.5f, 5.5f), 0f), "in rock");
                Assert.IsFalse(LeavesOut(new float3(5.5f, 100.02f, 5.5f), 90f), "the near plane is in the floor");
                Assert.IsTrue(LeavesOut(new float3(5.5f, 100.02f, 5.5f), -60f), "it looks up");
                Assert.IsFalse(LeavesOut(new float3(5.5f, -3f, 5.5f), 0f), "below the world");
                Assert.IsTrue(LeavesOut(new float3(5.5f, 900f, 5.5f), 60f), "above the world");
                Assert.IsFalse(LeavesOut(new float3(float.NaN, 0f, 0f), 0f));
            }
            finally{
                manager.Dispose();
                Object.DestroyImmediate(settings);
            }
        }
    }
}
