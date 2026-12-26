using System;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Mathematics;

namespace Engine.Scripts.World{
    /// <summary>
    ///     What the player targets in one voxel id, in blocks from the voxel's corner: the bounds of everything it draws
    ///     (<see cref="Min" />, <see cref="Max" />) and, for a model whose elements make a real shape (stairs, sea pickles),
    ///     one box per element (<see cref="VoxelTargetShapes" />). Plants, corals and snow layers are targeted at their own
    ///     shape; air and liquids are not targeted.
    /// </summary>
    public readonly struct VoxelTarget{
        public readonly float3 Min;
        public readonly float3 Max;

        /// <summary>How the box shifts with the column, like the drawn quads (small plants).</summary>
        public readonly VoxelRandomOffset Offset;

        /// <summary>The voxel blocks the player (it has collision).</summary>
        public readonly bool Collision;

        /// <summary>False for air, liquids and unknown ids: the ray passes through them.</summary>
        public readonly bool Targetable;

        /// <summary>First element box in <see cref="VoxelTargetShapes" />; unused when <see cref="BoxCount" /> is 0.</summary>
        public readonly int BoxStart;

        /// <summary>Element boxes of the pick shape; 0 when the shape is the one box <see cref="Min" /> … <see cref="Max" />.</summary>
        public readonly int BoxCount;

        public VoxelTarget(float3 min, float3 max, VoxelRandomOffset offset, bool collision) :
            this(min, max, offset, collision, 0, 0){
        }

        public VoxelTarget(float3 min, float3 max, VoxelRandomOffset offset, bool collision, int boxStart,
            int boxCount){
            Min = min;
            Max = max;
            Offset = offset;
            Collision = collision;
            Targetable = true;
            BoxStart = boxStart;
            BoxCount = boxCount;
        }
    }

    /// <summary>Where a <see cref="VoxelRaycast" /> hit a voxel.</summary>
    public struct VoxelHit{
        /// <summary>World cell of the hit voxel.</summary>
        public int3 Cell;

        /// <summary>The hit voxel id.</summary>
        public ushort Id;

        /// <summary>The point where the ray enters the voxel's box, in world space.</summary>
        public float3 Point;

        /// <summary>Outward normal of the box face the ray entered through (one axis, ±1).</summary>
        public int3 Normal;

        /// <summary>Distance from the ray origin to <see cref="Point" />.</summary>
        public float Distance;

        /// <summary>
        ///     The hit voxel's whole box (around all its pick boxes) in world space, cut like each pick box at its
        ///     cell's floor, or where its shape starts when all of it lies below that floor.
        /// </summary>
        public float3 BoxMin, BoxMax;

        /// <summary>
        ///     World position of the hit voxel's corner as its shape is drawn (the cell plus its random offset): its pick
        ///     boxes (<see cref="VoxelTargetShapes.GetBox" />) start here, cut at the height of <see cref="BoxMin" />.
        ///     The selection outline draws them.
        /// </summary>
        public float3 Origin;
    }

    /// <summary>
    ///     Finds the voxel the player looks at by walking the grid cells along the ray (a DDA) and testing the ray against
    ///     the pick boxes of the voxels whose shape can reach the ray's piece in each cell, so voxels without collision
    ///     (plants, corals, kelp), the upper half of a tall plant and a plant shifted into the next cell are targeted too.
    ///     The nearest box wins. A box the ray starts inside is not hit, so the player can look out of the grass they
    ///     stand in.
    /// </summary>
    public static class VoxelRaycast{
        /// <summary>
        ///     The first voxel whose pick shape the ray hits within <paramref name="maxDistance" />.
        /// </summary>
        /// <param name="origin">Ray start in world space.</param>
        /// <param name="direction">Ray direction; need not be normalised.</param>
        /// <param name="maxDistance">Reach, in blocks.</param>
        /// <param name="voxelAt">The voxel id of a world cell.</param>
        /// <param name="shapes">The pick shapes of the voxel ids (<c>VoxelRegistry.TargetShapes</c>).</param>
        /// <param name="hit">The hit, when there is one.</param>
        public static bool Cast(float3 origin, float3 direction, float maxDistance, Func<int3, ushort> voxelAt,
            VoxelTargetShapes shapes, out VoxelHit hit){
            hit = default;
            float length = math.length(direction);
            if (length < 1e-6f || maxDistance <= 0f || shapes == null) return false;
            float3 dir = direction / length;

            int3 cell = (int3)math.floor(origin);
            float3 inv = new(Inverse(dir.x), Inverse(dir.y), Inverse(dir.z));
            // An axis the inverse treats as parallel is never stepped along
            int3 step = math.select((int3)math.sign(dir), int3.zero, inv == float.MaxValue);
            // Ray distance to the next cell border along each axis, and between two borders
            float3 next = new(Border(origin.x, cell.x, step.x, inv.x), Border(origin.y, cell.y, step.y, inv.y),
                Border(origin.z, cell.z, step.z, inv.z));
            float3 delta = math.abs(inv);
            float3 reachMin = shapes.ReachMin, reachMax = shapes.ReachMax;

            bool found = false;
            float best = maxDistance;
            // Every hit point lies in a walked cell, so once a cell starts behind the best hit nothing nearer is left
            for (float entry = 0f; entry <= best;){
                float exit = math.min(math.cmin(next), best);
                float3 a = origin + dir * entry, b = origin + dir * exit;
                float3 segMin = math.min(a, b), segMax = math.max(a, b);
                // The voxels whose shape can reach this piece of the ray: v + reachMin < segMax and v + reachMax > segMin
                int3 lo = math.min((int3)math.floor(segMin - reachMax) + 1, cell);
                int3 hi = math.max((int3)math.ceil(segMax - reachMin) - 1, cell);
                for (int x = lo.x; x <= hi.x; x++)
                for (int y = lo.y; y <= hi.y; y++)
                for (int z = lo.z; z <= hi.z; z++){
                    int3 v = new(x, y, z);
                    if (TryHit(origin, dir, best, found, v, voxelAt(v), shapes, ref hit)){
                        found = true;
                        best = hit.Distance;
                    }
                }

                int axis = next.x < next.y ? next.x < next.z ? 0 : 2 : next.y < next.z ? 1 : 2;
                if (next[axis] == float.MaxValue) break;
                entry = next[axis];
                cell[axis] += step[axis];
                next[axis] += delta[axis];
            }

            return found;
        }

        /// <summary>
        ///     The ray against the pick boxes of voxel <paramref name="id" /> in <paramref name="cell" />: a box entered
        ///     within <paramref name="best" /> (nearer than it once <paramref name="haveHit" />) replaces <paramref name="hit" />.
        /// </summary>
        private static bool TryHit(float3 origin, float3 dir, float best, bool haveHit, int3 cell, ushort id,
            VoxelTargetShapes shapes, ref VoxelHit hit){
            if (id == 0) return false;
            VoxelTarget target = shapes.TargetOf(id);
            if (!target.Targetable) return false;

            float3 corner = cell + PlantOffset(cell.x, cell.z, target.Offset);
            // A plant moved down by its offset and a stone with its foot in the ground are cut at their cell's floor, so
            // they never cover the top of the face below (the side of a cliff under leaning grass). Only a shape that
            // lies below the floor as a whole (a lily pad) is hit there
            float floor = cell.y + (target.Max.y <= 0f ? target.Min.y : 0f);
            int boxes = shapes.BoxCount(id);
            // A ray that starts inside one part of a voxel passes the whole voxel, as it passes a one-box voxel it
            // starts in, instead of hitting another part from inside
            if (boxes > 1)
                for (int i = 0; i < boxes; i++){
                    shapes.GetBox(id, i, out float3 min, out float3 max);
                    float3 lo = corner + min, hi = corner + max;
                    lo.y = math.max(lo.y, floor);
                    if (math.all(origin > lo) && math.all(origin < hi)) return false;
                }

            bool found = false;
            for (int i = 0; i < boxes; i++){
                shapes.GetBox(id, i, out float3 min, out float3 max);
                float3 lo = corner + min, hi = corner + max;
                lo.y = math.max(lo.y, floor);
                if (hi.y < lo.y || !Enter(origin, dir, lo, hi, out float distance, out int axis) ||
                    distance > best || (haveHit || found) && distance >= best) continue;

                int3 normal = int3.zero;
                normal[axis] = dir[axis] > 0f ? -1 : 1;
                hit = new VoxelHit{
                    Cell = cell, Id = id, Point = origin + dir * distance, Normal = normal, Distance = distance,
                    BoxMin = new float3(corner.x + target.Min.x, math.max(corner.y + target.Min.y, floor),
                        corner.z + target.Min.z),
                    BoxMax = corner + target.Max, Origin = corner
                };
                best = distance;
                found = true;
            }

            return found;
        }

        /// <summary>
        ///     Slab test: the distance at which the ray enters the box and the axis of the face it enters through; false
        ///     when it misses the box or starts inside it.
        /// </summary>
        internal static bool Enter(float3 origin, float3 dir, float3 min, float3 max, out float distance, out int axis){
            distance = 0f;
            axis = 0;
            float near = float.MinValue, far = float.MaxValue;
            for (int a = 0; a < 3; a++){
                if (math.abs(dir[a]) < 1e-9f){
                    if (origin[a] < min[a] || origin[a] > max[a]) return false;
                    continue;
                }

                float t1 = (min[a] - origin[a]) / dir[a], t2 = (max[a] - origin[a]) / dir[a];
                if (t1 > t2) (t1, t2) = (t2, t1);
                if (t1 > near){
                    near = t1;
                    axis = a;
                }

                far = math.min(far, t2);
                if (near > far) return false;
            }

            if (near < 0f) return false;
            distance = near;
            return true;
        }

        /// <summary>
        ///     The shift of a randomly offset voxel in column (<paramref name="x" />, <paramref name="z" />), as the point
        ///     builder draws it (<c>column_hash</c> and <c>plant_offset</c> in PointBuilder.compute).
        /// </summary>
        public static float3 PlantOffset(int x, int z, VoxelRandomOffset mode){
            if (mode == VoxelRandomOffset.None) return float3.zero;
            uint h = ColumnHash(x, z);
            float3 steps = new float3(h & 15u, (h >> 4) & 15u, (h >> 8) & 15u) / 15f;
            float2 side = (steps.xy * 2f - 1f) * VoxelRenderConstants.PlantOffsetMax;
            float down = mode == VoxelRandomOffset.SidewaysAndDown ? -steps.z * VoxelRenderConstants.PlantOffsetDownMax : 0f;
            return new float3(side.x, down, side.y);
        }

        /// <summary>The point builder's hash of a world column (<c>column_hash</c>).</summary>
        public static uint ColumnHash(int x, int z){
            unchecked{
                uint h = (uint)x * 0x8DA6B343u ^ (uint)z * 0xCB1AB31Fu;
                h ^= h >> 16;
                h *= 0x7FEB352Du;
                h ^= h >> 15;
                h *= 0x846CA68Bu;
                h ^= h >> 16;
                return h;
            }
        }

        private static float Inverse(float d){
            return math.abs(d) < 1e-9f ? float.MaxValue : 1f / d;
        }

        private static float Border(float origin, int cell, int step, float inv){
            if (step == 0) return float.MaxValue;
            float border = step > 0 ? cell + 1 : cell;
            return (border - origin) * inv;
        }
    }
}
