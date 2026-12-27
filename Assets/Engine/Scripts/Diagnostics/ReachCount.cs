using System;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.World;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using FrustumPlanes = Engine.Scripts.Render.FrustumPlanes;
using RenderBuffer = Engine.Scripts.Render.RenderBuffer;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Diagnostics{
    /// <summary>
    ///     Which sides of a partition are joined by air, for every partition of one chunk: bit 6 · a + b of a partition's
    ///     links is set when a way leads from side a to side b through cells that do not block the view. The sides are
    ///     numbered as the face directions (+x, −x, +y, −y, +z, −z), so side ^ 1 is the opposite one.
    /// </summary>
    [BurstCompile]
    internal struct PartitionLinksJob : IJob{
        internal const int Sides = 6;

        /// <summary>The links of a partition without a blocking voxel.</summary>
        internal const ulong Open = (1UL << (Sides * Sides)) - 1;

        /// <summary>The chunk's voxels, y first, then z, then x.</summary>
        [ReadOnly] internal NativeArray<ushort> Voxels;

        /// <summary>1 per voxel id that no view passes (<see cref="VoxelViewTable.BlocksView" />).</summary>
        [ReadOnly] internal NativeArray<byte> Blocking;

        /// <summary>One entry per partition of the chunk, bottom first.</summary>
        [WriteOnly] internal NativeArray<ulong> Links;

        /// <summary>A cell of the chunk whose way out is asked for (x, y, z), or x &lt; 0.</summary>
        internal int3 From;

        /// <summary>The sides of its partition the cell <see cref="From" /> reaches, one bit each; the cell's own block does not count.</summary>
        internal NativeReference<int> FromSides;

        /// <summary>Scratch, one entry per voxel of a partition: 1 = blocked or visited.</summary>
        internal NativeArray<byte> Closed;

        internal NativeArray<int> Stack;

        public void Execute(){
            if (From.x >= 0) FromSides.Value = 0;
            for (int p = 0; p < PartitionsPerChunk; p++){
                bool any = false;
                for (int x = 0; x < PartitionWidth; x++)
                for (int z = 0; z < PartitionDepth; z++){
                    int column = (x * ChunkDepth + z) * ChunkHeight + p * PartitionHeight;
                    int cell = Cell(x, 0, z);
                    for (int y = 0; y < PartitionHeight; y++){
                        byte closed = Blocking[Voxels[column + y]];
                        Closed[cell + y] = closed;
                        any |= closed != 0;
                    }
                }

                bool from = From.x >= 0 && From.y / PartitionHeight == p;
                if (!any){
                    Links[p] = Open;
                    if (from) FromSides.Value = (1 << Sides) - 1;
                    continue;
                }

                if (from) FromSides.Value = Fill(Cell(From.x, From.y % PartitionHeight, From.z));

                // Only ways from side to side count, so the fills start at the border
                ulong links = 0;
                for (int a = 0; a < PartitionWidth; a++)
                for (int b = 0; b < PartitionWidth; b++){
                    const int last = PartitionWidth - 1;
                    links |= LinksFrom(Cell(last, a, b)) | LinksFrom(Cell(0, a, b)) | LinksFrom(Cell(a, last, b)) |
                             LinksFrom(Cell(a, 0, b)) | LinksFrom(Cell(a, b, last)) | LinksFrom(Cell(a, b, 0));
                }

                // the fill of the camera's cell closed its cells: its sides are joined too
                if (from) links |= LinksOf(FromSides.Value);
                Links[p] = links;
            }
        }

        private static int Cell(int x, int y, int z){
            return (x * PartitionDepth + z) * PartitionHeight + y;
        }

        private ulong LinksFrom(int cell){
            return Closed[cell] != 0 ? 0UL : LinksOf(Fill(cell));
        }

        private static ulong LinksOf(int sides){
            ulong links = 0;
            for (int a = 0; a < Sides; a++)
                if ((sides >> a & 1) != 0)
                    links |= (ulong)sides << (a * Sides);
            return links;
        }

        /// <summary>Closes every cell that is joined with <paramref name="start" /> and returns the sides they touch.</summary>
        private int Fill(int start){
            int sides = 0, top = 0;
            Stack[top++] = start;
            Closed[start] = 1;
            while (top > 0){
                int cell = Stack[--top];
                int y = cell % PartitionHeight, z = cell / PartitionHeight % PartitionDepth;
                int x = cell / (PartitionHeight * PartitionDepth);
                if (x == PartitionWidth - 1) sides |= 1;
                else Push(cell + PartitionHeight * PartitionDepth, ref top);
                if (x == 0) sides |= 2;
                else Push(cell - PartitionHeight * PartitionDepth, ref top);
                if (y == PartitionHeight - 1) sides |= 4;
                else Push(cell + 1, ref top);
                if (y == 0) sides |= 8;
                else Push(cell - 1, ref top);
                if (z == PartitionDepth - 1) sides |= 16;
                else Push(cell + PartitionHeight, ref top);
                if (z == 0) sides |= 32;
                else Push(cell - PartitionHeight, ref top);
            }

            return sides;
        }

        private void Push(int cell, ref int top){
            if (Closed[cell] != 0) return;
            Closed[cell] = 1;
            Stack[top++] = cell;
        }
    }

    /// <summary>
    ///     The walk from the camera through the partitions of a box of chunks. A partition is reached when a way through
    ///     joined sides leads to it; one behind an open side counts even when its own border is solid, because a face
    ///     belongs to the partition of its voxel. A model that reaches out of its partition (the tips of tall plants) is
    ///     not looked at. Nothing walks around outside the box: a straight view that leaves it does not come back.
    /// </summary>
    internal sealed class PartitionWalk{
        private const int Sides = PartitionLinksJob.Sides;
        private readonly int3 _size;
        private readonly ulong[] _links;
        private readonly byte[] _entered;
        private readonly Queue<int> _queue = new(); // partition * 6 + the side it was entered through

        /// <param name="size">Partitions along x, y and z.</param>
        /// <param name="links">Per partition the links of <see cref="PartitionLinksJob" />, see <see cref="Index" />.</param>
        internal PartitionWalk(int3 size, ulong[] links){
            _size = size;
            _links = links;
            _entered = new byte[links.Length];
        }

        internal int Index(int3 p){
            return (p.x * _size.z + p.z) * _size.y + p.y;
        }

        /// <summary>The sides of a partition with these links that some cell of it reaches, one bit each.</summary>
        internal static int SidesFromAnyCell(ulong links){
            int sides = 0;
            for (int a = 0; a < Sides; a++) sides |= (int)(links >> (a * Sides + a) & 1) << a;
            return sides;
        }

        /// <summary>
        ///     Marks in <paramref name="reached" /> every partition a view from <paramref name="start" /> can come to.
        /// </summary>
        /// <param name="start">
        ///     The camera's partition. Above the box (y = size.y) the top sides are the entries, for a straight walk only
        ///     those of the columns that lie in the octant's direction.
        /// </param>
        /// <param name="startSides">The sides of its partition the camera's cell reaches.</param>
        /// <param name="straight">
        ///     True: a way never turns back along an axis, as a straight view cannot; one walk per octant of directions.
        /// </param>
        /// <param name="inside">Partitions a view may pass, for example those in the frustum; null = all.</param>
        /// <param name="reached">One entry per partition, only ever set to true.</param>
        internal void Run(int3 start, int startSides, bool straight, Func<int3, bool> inside, bool[] reached){
            for (int octant = 0; octant < (straight ? 8 : 1); octant++){
                int allowed = straight
                    ? 1 << (octant & 1) | 4 << (octant >> 1 & 1) | 16 << (octant >> 2 & 1)
                    : (1 << Sides) - 1;
                Array.Clear(_entered, 0, _entered.Length);
                _queue.Clear();
                if (start.y >= _size.y){
                    if ((allowed & 8) == 0) continue;
                    bool4 back = new(!straight || (allowed & 1) == 0, !straight || (allowed & 2) == 0,
                        !straight || (allowed & 16) == 0, !straight || (allowed & 32) == 0);
                    int fromX = back.x ? 0 : math.max(start.x, 0), toX = back.y ? _size.x - 1 : math.min(start.x, _size.x - 1);
                    int fromZ = back.z ? 0 : math.max(start.z, 0), toZ = back.w ? _size.z - 1 : math.min(start.z, _size.z - 1);
                    for (int x = fromX; x <= toX; x++)
                    for (int z = fromZ; z <= toZ; z++)
                        Enter(new int3(x, _size.y - 1, z), 2, inside, reached);
                }
                else{
                    reached[Index(start)] = true;
                    Leave(start, startSides & allowed, inside, reached);
                }

                while (_queue.Count > 0){
                    int state = _queue.Dequeue();
                    int index = state / Sides, side = state % Sides;
                    int exits = (int)(_links[index] >> (side * Sides)) & allowed & ~(1 << side) & ((1 << Sides) - 1);
                    int y = index % _size.y, z = index / _size.y % _size.z, x = index / (_size.y * _size.z);
                    Leave(new int3(x, y, z), exits, inside, reached);
                }
            }
        }

        private void Leave(int3 p, int sides, Func<int3, bool> inside, bool[] reached){
            for (int side = 0; side < Sides; side++){
                if ((sides >> side & 1) == 0) continue;
                int3 next = p;
                next[side >> 1] += (side & 1) == 0 ? 1 : -1;
                if (math.any(next < 0) || math.any(next >= _size)) continue;
                Enter(next, side ^ 1, inside, reached);
            }
        }

        private void Enter(int3 p, int side, Func<int3, bool> inside, bool[] reached){
            if (inside != null && !inside(p)) return;
            int index = Index(p);
            reached[index] = true;
            if ((_entered[index] >> side & 1) != 0) return;
            _entered[index] |= (byte)(1 << side);
            _queue.Enqueue(index * Sides + side);
        }
    }

    /// <summary>
    ///     Counts how full the render pages are and how many of the points the culling lets through no view from the
    ///     camera can come to (AD-386): with the plain walk through the partitions, and with walks that only follow
    ///     straight views: from the camera's cell inside the frustum, from any cell of its partition inside a wider
    ///     frustum (<see cref="TurnMargin" />), and from any cell in all directions. A count for a standing world, not a
    ///     measurement: it stops the main thread for a while.
    /// </summary>
    internal static class ReachCount{
        /// <summary>
        ///     Degrees the wider frustum shows more above and below, and at most as much sideways. It stands at the camera, so
        ///     in the game that walk would have to run again after a turn by the margin and after a longer move.
        /// </summary>
        internal const float TurnMargin = 15f;

        /// <summary>Pages and points of one render layer.</summary>
        internal struct Layer{
            internal long Pages, Points;
            internal long ViewPages, ViewPoints;
            internal long PlainPages, PlainPoints;
            internal long StraightPages, StraightPoints;
            internal long WidePages, WidePoints;
            internal long PartitionPages, PartitionPoints;

            /// <summary>Points per room for points in the allocated pages.</summary>
            internal readonly float Fill => Pages > 0 ? Points / (float)(Pages * VoxelRenderConstants.PointsPerPage) : 0f;
        }

        internal sealed class Result{
            internal readonly Layer[] Layers = new Layer[VoxelRenderConstants.RenderLayerCount];
            internal int Partitions, InView, PlainReached, StraightReached, WideReached, PartitionReached;

            /// <summary>The camera is inside a blocking voxel or below the world: nothing may be left out.</summary>
            internal bool NoView;

            private PartitionWalk _walk;
            private int3 _origin, _size;
            private bool[] _plain, _straight, _wide, _partition;

            internal void Keep(PartitionWalk walk, int3 origin, int3 size, bool[] plain, bool[] straight,
                bool[] wide, bool[] partition){
                _walk = walk;
                _origin = origin;
                _size = size;
                _plain = plain;
                _straight = straight;
                _wide = wide;
                _partition = partition;
            }

            /// <summary>Whether a walk reached the partition; one outside the counted box counts as reached.</summary>
            /// <remarks>
            ///     plain: any way; straight: straight views in the frustum; wide: in the wider frustum from any cell of the camera's
            ///     partition; partition: from any cell in all directions.
            /// </remarks>
            internal (bool plain, bool straight, bool wide, bool partition) Reached(int3 partition){
                int3 p = partition - _origin;
                if (math.any(p < 0) || math.any(p >= _size)) return (true, true, true, true);
                int i = _walk.Index(p);
                return (_plain[i], _straight[i], _wide[i], _partition[i]);
            }
        }

        internal static Result Count(VoxelWorld world, VoxelWorldRenderer renderer, Camera camera){
            float3 eye = camera.transform.position;
            int3 eyeCell = (int3)math.floor(eye);
            int2 centre = WorldToChunkPos(eyeCell);
            int radius = world.Settings.Chunk.LoadDistance;
            int3 size = new(2 * radius + 1, PartitionsPerChunk, 2 * radius + 1);
            int2 corner = centre - radius;
            ulong[] links = new ulong[size.x * size.y * size.z];
            Array.Fill(links, PartitionLinksJob.Open); // a chunk that is not loaded hides nothing
            PartitionWalk walk = new(size, links);

            NativeArray<Voxel.VoxelDef> defs = DataImporter.Instance.VoxelRegistry.GetVoxelGenData().VoxelRenderDefs;
            NativeArray<byte> blocking = new(ushort.MaxValue + 1, Allocator.Persistent);
            for (int i = 0; i < defs.Length; i++) blocking[i] = (byte)(VoxelViewTable.BlocksView(defs[i]) ? 1 : 0);
            NativeArray<ushort> voxels = new(VoxelsPerChunk, Allocator.Persistent);
            NativeArray<ulong> chunkLinks = new(PartitionsPerChunk, Allocator.Persistent);
            NativeArray<byte> closed = new(PartitionWidth * PartitionHeight * PartitionDepth, Allocator.Persistent);
            NativeArray<int> stack = new(closed.Length, Allocator.Persistent);
            NativeReference<int> fromSides = new((1 << PartitionLinksJob.Sides) - 1, Allocator.Persistent);
            Result result = new(){ NoView = eyeCell.y < 0 };
            try{
                for (int x = 0; x < size.x; x++)
                for (int z = 0; z < size.z; z++){
                    int2 pos = corner + new int2(x, z);
                    if (!world.ChunkManager.TryGetChunk(pos, out Chunk chunk)) continue;
                    UnsafeIntervalList<ushort> list = chunk.VoxelData.GetData();
                    int at = 0;
                    foreach (UnsafeIntervalList<ushort>.Node node in list.Internal)
                        for (; at < node.Count; at++) voxels[at] = node.Value;
                    int3 from = new(-1);
                    if (pos.Equals(centre) && eyeCell.y >= 0 && eyeCell.y < ChunkHeight){
                        from = new int3(eyeCell.x - pos.x * ChunkWidth, eyeCell.y, eyeCell.z - pos.y * ChunkDepth);
                        result.NoView = blocking[voxels[(from.x * ChunkDepth + from.z) * ChunkHeight + from.y]] != 0;
                    }

                    new PartitionLinksJob{
                        Voxels = voxels, Blocking = blocking, Links = chunkLinks, From = from, FromSides = fromSides,
                        Closed = closed, Stack = stack
                    }.Run();
                    for (int y = 0; y < size.y; y++) links[walk.Index(new int3(x, y, z))] = chunkLinks[y];
                }

                bool[] plain = new bool[links.Length], straight = new bool[links.Length];
                bool[] wide = new bool[links.Length], partition = new bool[links.Length];
                FrustumPlanes planes = FrustumPlanes.FromCamera(camera, new Plane[FrustumPlanes.Count]);
                int3 origin = new(corner.x, 0, corner.y);
                bool InFrustum(int3 p){
                    return FrustumCulling.IsVisible(PageBounds.FromPartition(origin + p), planes);
                }

                if (result.NoView){
                    Array.Fill(plain, true);
                    Array.Fill(straight, true);
                    Array.Fill(wide, true);
                    Array.Fill(partition, true);
                }
                else{
                    int3 start = new(radius, math.clamp((int)math.floor(eye.y / PartitionHeight), 0, size.y), radius);
                    walk.Run(start, fromSides.Value, false, null, plain);
                    walk.Run(start, fromSides.Value, true, InFrustum, straight);
                    int anySides = start.y < size.y ? PartitionWalk.SidesFromAnyCell(links[walk.Index(start)]) : 0;
                    walk.Run(start, anySides, true, null, partition);
                    float fov = camera.fieldOfView;
                    FrustumPlanes widePlanes;
                    try{
                        camera.fieldOfView = math.min(fov + 2f * TurnMargin, 170f);
                        widePlanes = FrustumPlanes.FromCamera(camera, new Plane[FrustumPlanes.Count]);
                    }
                    finally{
                        camera.fieldOfView = fov;
                    }

                    walk.Run(start, anySides, true, p => FrustumCulling.IsVisible(PageBounds.FromPartition(origin + p), widePlanes), wide);
                }

                result.Keep(walk, origin, size, plain, straight, wide, partition);
                result.Partitions = links.Length;
                for (int x = 0; x < size.x; x++)
                for (int z = 0; z < size.z; z++)
                for (int y = 0; y < size.y; y++){
                    int i = walk.Index(new int3(x, y, z));
                    if (InFrustum(new int3(x, y, z))) result.InView++;
                    if (plain[i]) result.PlainReached++;
                    if (straight[i]) result.StraightReached++;
                    if (wide[i]) result.WideReached++;
                    if (partition[i]) result.PartitionReached++;
                }

                for (int l = 0; l < result.Layers.Length; l++)
                    CountPages(renderer.LayerBuffers(l), eye, planes, result, ref result.Layers[l]);
            }
            finally{
                blocking.Dispose();
                voxels.Dispose();
                chunkLinks.Dispose();
                closed.Dispose();
                stack.Dispose();
                fromSides.Dispose();
            }

            return result;
        }

        private static void CountPages(IReadOnlyList<RenderBuffer> buffers, float3 eye, in FrustumPlanes planes,
            Result result, ref Layer layer){
            foreach (RenderBuffer buffer in buffers){
                NativeArray<uint> counts = buffer.Pages.CountsPerPage;
                NativeArray<PageBounds> bounds = buffer.Pages.BoundsPerPage;
                for (int page = 0; page < counts.Length; page++){
                    uint points = counts[page];
                    if (points == 0) continue;
                    layer.Pages++;
                    layer.Points += points;
                    PageBounds box = bounds[page];
                    if (!FrustumCulling.IsVisible(box, planes) || FrustumCulling.FacesAway(box, eye)) continue;
                    layer.ViewPages++;
                    layer.ViewPoints += points;
                    int3 p = (int3)math.floor((box.Min + box.Max) * 0.5f / (float3)PartitionSize);
                    (bool plain, bool straight, bool wide, bool partition) = result.Reached(p);
                    if (plain){
                        layer.PlainPages++;
                        layer.PlainPoints += points;
                    }

                    if (straight){
                        layer.StraightPages++;
                        layer.StraightPoints += points;
                    }

                    if (wide){
                        layer.WidePages++;
                        layer.WidePoints += points;
                    }

                    if (partition){
                        layer.PartitionPages++;
                        layer.PartitionPoints += points;
                    }
                }
            }
        }
    }
}
