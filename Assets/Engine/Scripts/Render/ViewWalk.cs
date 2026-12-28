using System;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Utils;
using Engine.Scripts.World;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     The partitions a camera's view can come to, for the page culling: a bit per partition of a square of chunk columns.
    ///     The default says nothing, and everything is drawn.
    /// </summary>
    internal readonly struct ReachedPartitions{
        /// <summary>One uint per column, x · <see cref="Width" /> + z from <see cref="Origin" />, a bit per partition.</summary>
        internal readonly GraphicsBuffer Bits;

        /// <summary>The chunk position of the square's lowest corner.</summary>
        internal readonly int2 Origin;

        internal readonly int Width;

        internal ReachedPartitions(GraphicsBuffer bits, int2 origin, int width){
            Bits = bits;
            Origin = origin;
            Width = width;
        }
    }

    /// <summary>
    ///     Finds the partitions the game camera's view can come to through cells that do not block it (AD-402), so that the
    ///     others are not drawn. The picture must stay the same to the pixel, so everything not known counts as reached. It
    ///     holds the links of the chunks around the camera (<see cref="ChunkManager.ViewLinksOf(int2, ulong*)" />), takes over
    ///     those that changed before each walk, and walks again when the view or a link changed.
    /// </summary>
    internal sealed unsafe class ViewWalk : IDisposable{
        /// <summary>More cells than this along an axis between the eye and the corners of the near plane: no walk.</summary>
        private const int MaxNearCells = 8;

        private static readonly int2[] Around ={ new(0, 0), new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };

        private readonly int _width;
        private readonly GraphicsBuffer _bits;
        private readonly Vector3[] _nearCorners = new Vector3[4];
        private readonly List<int2> _changedList; // chunks whose rows are old; one that left the window stays until it is read
        private NativeArray<ushort> _rows, _inside, _walked;
        private NativeArray<uint> _drawn;
        private NativeArray<byte> _changed; // by slot: the slot's chunk is in the list

        private ChunkManager _manager;
        private int2 _centre;
        private bool _placed; // the window has a place

        // What the last walk was made for
        private bool _walkedOnce, _usable;
        private FrustumPlanes _planes;
        private float3 _eye;
        private int3 _startCell;
        private int _startSides = -1; // −1: not known

        /// <param name="radius">Chunks to each side of the camera's; what lies farther away is always drawn.</param>
        internal ViewWalk(int radius){
            _width = 2 * radius + 1;
            int columns = _width * _width;
            _rows = new NativeArray<ushort>(columns * ViewWalkKernel.RowsPerColumn, Allocator.Persistent);
            _inside = new NativeArray<ushort>(columns, Allocator.Persistent);
            _walked = new NativeArray<ushort>(columns, Allocator.Persistent);
            _drawn = new NativeArray<uint>(columns, Allocator.Persistent);
            _changed = new NativeArray<byte>(columns, Allocator.Persistent);
            _changedList = new List<int2>(2 * columns);
            _bits = new GraphicsBuffer(GraphicsBuffer.Target.Structured, columns, sizeof(uint));
        }

        /// <summary>Partitions the last walk found; 0 when everything is drawn.</summary>
        internal int Reached{ get; private set; }

        /// <summary>What the last walk left to draw, as in <see cref="ReachedPartitions" /> (measurements).</summary>
        internal NativeArray<uint>.ReadOnly Drawn => _drawn.AsReadOnly();

        /// <summary>Walks made so far (tests).</summary>
        internal int Walks{ get; private set; }

        internal long GpuBytes => Render.GpuBytes.Of(_bits);

        public void Dispose(){
            Attach(null);
            _bits.Dispose();
            _rows.Dispose();
            _inside.Dispose();
            _walked.Dispose();
            _drawn.Dispose();
            _changed.Dispose();
        }

        /// <summary>
        ///     The partitions to draw for <paramref name="cam" /> now; the default where nothing may be left out: the eye or the
        ///     near plane is in rock or below the world.
        /// </summary>
        internal ReachedPartitions Update(Camera cam, in FrustumPlanes planes, ChunkManager manager, in VoxelViewTable table){
            using StageMarker.Scope _ = VoxelProfilerMarkers.RenderWalk.Auto();
            float3 eye = cam.transform.position;
            if (manager != _manager) Attach(manager);
            if (!math.all(math.abs(eye) < 1e8f)) return default; // no cell to start from
            int3 cell = (int3)math.floor(eye);
            Place(WorldToChunkPos(cell));
            bool changed = ReadChanged();
            if (changed || !_walkedOnce || !eye.Equals(_eye) || !Same(planes, _planes)){
                _walkedOnce = true;
                _eye = eye;
                _planes = planes;
                _usable = eye.y >= 0f && !NearPlaneInRock(cam, eye, table);
                if (_usable) Walk(cell, table);
                else Reached = 0;
            }

            return _usable ? new ReachedPartitions(_bits, _centre - _width / 2, _width) : default;
        }

        private void Attach(ChunkManager manager){
            if (_manager != null) _manager.ViewLinksChanged -= MarkChanged;
            _manager = manager;
            if (manager != null) manager.ViewLinksChanged += MarkChanged;
            _placed = _walkedOnce = false;
        }

        /// <summary>The links of a chunk may have changed; those beside it count only while it is up to date.</summary>
        private void MarkChanged(int2 chunk){
            if (!_placed) return;
            foreach (int2 way in Around){
                int2 pos = chunk + way;
                if (!InWindow(pos)) continue;
                int slot = ViewWalkKernel.Slot(pos, _width);
                if (_changed[slot] != 0) continue;
                _changed[slot] = 1;
                _changedList.Add(pos);
            }
        }

        private bool InWindow(int2 chunk){
            return math.all(math.abs(chunk - _centre) <= _width / 2);
        }

        /// <summary>Moves the window to the camera's chunk; the chunks that come in are read anew.</summary>
        private void Place(int2 centre){
            if (_placed && centre.Equals(_centre)) return;
            int2 old = _centre;
            _centre = centre;
            _walkedOnce = false;
            int radius = _width / 2;
            for (int x = -radius; x <= radius; x++)
            for (int z = -radius; z <= radius; z++){
                int2 pos = centre + new int2(x, z);
                if (_placed && math.all(math.abs(pos - old) <= radius)) continue;
                _changed[ViewWalkKernel.Slot(pos, _width)] = 1;
                _changedList.Add(pos);
            }

            _placed = true;
        }

        private bool ReadChanged(){
            if (_changedList.Count == 0) return false;
            ulong* links = stackalloc ulong[PartitionsPerChunk];
            ushort* rows = (ushort*)_rows.GetUnsafePtr();
            foreach (int2 pos in _changedList){
                if (!InWindow(pos)) continue; // its slot belongs to another chunk, which is in the list too
                int slot = ViewWalkKernel.Slot(pos, _width);
                if (_changed[slot] == 0) continue;
                _changed[slot] = 0;
                _manager.ViewLinksOf(pos, links);
                ViewWalkKernel.SetRows(links, rows + slot * ViewWalkKernel.RowsPerColumn);
                if (pos.Equals(_centre)) _startSides = -1;
            }

            _changedList.Clear();
            return true;
        }

        private static bool Same(in FrustumPlanes a, in FrustumPlanes b){
            return a.P0.Equals(b.P0) && a.P1.Equals(b.P1) && a.P2.Equals(b.P2) && a.P3.Equals(b.P3) && a.P4.Equals(b.P4) && a.P5.Equals(b.P5);
        }

        /// <summary>
        ///     Whether a cell between the eye and the near plane blocks the view. Its near faces are cut away then, and one
        ///     sees through the rock.
        /// </summary>
        private bool NearPlaneInRock(Camera cam, float3 eye, in VoxelViewTable table){
            cam.CalculateFrustumCorners(new Rect(0f, 0f, 1f, 1f), cam.nearClipPlane, Camera.MonoOrStereoscopicEye.Mono, _nearCorners);
            float3 min = eye, max = eye;
            quaternion rotation = cam.transform.rotation;
            foreach (Vector3 corner in _nearCorners){
                float3 at = eye + math.rotate(rotation, corner);
                min = math.min(min, at);
                max = math.max(max, at);
            }

            const float rounding = 0.01f;
            int3 low = (int3)math.floor(min - rounding), high = (int3)math.floor(max + rounding);
            if (low.y < 0 || math.any(high - low >= MaxNearCells)) return true;
            for (int x = low.x; x <= high.x; x++)
            for (int z = low.z; z <= high.z; z++)
            for (int y = low.y; y <= high.y; y++)
                if (_manager.TryGetVoxel(new int3(x, y, z), out ushort id) && (table[id] & VoxelViewTable.Blocks) != 0)
                    return true;
            return false;
        }

        private void Walk(int3 cell, in VoxelViewTable table){
            if (_startSides < 0 || !cell.Equals(_startCell)){
                _startCell = cell;
                _startSides = StartSides(cell, table);
            }

            Reached = ViewWalkKernel.Run(new ViewWalkInput{
                Width = _width, Origin = _centre - _width / 2,
                StartY = math.min(cell.y / PartitionHeight, PartitionsPerChunk), StartSides = _startSides, Planes = _planes,
                Rows = (ushort*)_rows.GetUnsafePtr(), Inside = (ushort*)_inside.GetUnsafePtr(),
                Walked = (ushort*)_walked.GetUnsafePtr(), Drawn = (uint*)_drawn.GetUnsafePtr()
            });
            _bits.SetData(_drawn);
            Walks++;
        }

        /// <summary>The sides of its partition the camera's cell reaches.</summary>
        private int StartSides(int3 cell, in VoxelViewTable table){
            const int all = (1 << PartitionLinks.Sides) - 1;
            if (cell.y >= ChunkHeight || !_manager.TryGetChunk(_centre, out Chunk chunk)) return all;
            ulong links = _manager.ViewLinksOf(new int3(_centre.x, cell.y / PartitionHeight, _centre.y));
            if ((links & PartitionLinks.Open) == PartitionLinks.Open) return all;
            return PartitionLinks.SidesFrom(chunk.VoxelData.Data, table, cell.x - _centre.x * ChunkWidth, cell.y, cell.z - _centre.y * ChunkDepth);
        }
    }
}
