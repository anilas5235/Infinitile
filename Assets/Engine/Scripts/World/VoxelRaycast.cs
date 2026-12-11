using System;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Mathematics;

namespace Engine.Scripts.World{
    /// <summary>
    ///     The box the player targets in one voxel id, in blocks from the voxel's corner: the bounds of everything it
    ///     draws. Plants, corals and snow layers are targeted at their own shape; air and liquids are not targeted.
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

        public VoxelTarget(float3 min, float3 max, VoxelRandomOffset offset, bool collision){
            Min = min;
            Max = max;
            Offset = offset;
            Collision = collision;
            Targetable = true;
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

        /// <summary>The hit voxel's box in world space (the selection outline).</summary>
        public float3 BoxMin, BoxMax;
    }

    /// <summary>
    ///     Finds the voxel the player looks at by walking the grid cells along the ray (a DDA) and testing the ray against
    ///     each voxel's target box, so voxels without collision (plants, corals, kelp) are targeted too. A box the ray
    ///     starts inside is not hit, so the player can look out of the grass they stand in.
    /// </summary>
    public static class VoxelRaycast{
        /// <summary>
        ///     The first voxel whose target box the ray hits within <paramref name="maxDistance" />.
        /// </summary>
        /// <param name="origin">Ray start in world space.</param>
        /// <param name="direction">Ray direction; need not be normalised.</param>
        /// <param name="maxDistance">Reach, in blocks.</param>
        /// <param name="voxelAt">The voxel id of a world cell.</param>
        /// <param name="targetOf">The target box of a voxel id (<c>VoxelRegistry.TargetOf</c>).</param>
        /// <param name="hit">The hit, when there is one.</param>
        public static bool Cast(float3 origin, float3 direction, float maxDistance, Func<int3, ushort> voxelAt,
            Func<ushort, VoxelTarget> targetOf, out VoxelHit hit){
            hit = default;
            float length = math.length(direction);
            if (length < 1e-6f || maxDistance <= 0f) return false;
            float3 dir = direction / length;

            int3 cell = (int3)math.floor(origin);
            float3 inv = new(Inverse(dir.x), Inverse(dir.y), Inverse(dir.z));
            // An axis the inverse treats as parallel is never stepped along
            int3 step = math.select((int3)math.sign(dir), int3.zero, inv == float.MaxValue);
            // Ray distance to the next cell border along each axis, and between two borders
            float3 next = new(Border(origin.x, cell.x, step.x, inv.x), Border(origin.y, cell.y, step.y, inv.y),
                Border(origin.z, cell.z, step.z, inv.z));
            float3 delta = math.abs(inv);
            // A shifted plant may reach into the next cell, so the walk looks one cell past the reach
            float limit = maxDistance + 1f;

            for (float travelled = 0f; travelled <= limit;){
                if (TryHit(origin, dir, maxDistance, cell, voxelAt(cell), targetOf, ref hit)) return true;

                int axis = next.x < next.y ? next.x < next.z ? 0 : 2 : next.y < next.z ? 1 : 2;
                travelled = next[axis];
                cell[axis] += step[axis];
                next[axis] += delta[axis];
            }

            return false;
        }

        private static bool TryHit(float3 origin, float3 dir, float maxDistance, int3 cell, ushort id,
            Func<ushort, VoxelTarget> targetOf, ref VoxelHit hit){
            if (id == 0) return false;
            VoxelTarget target = targetOf(id);
            if (!target.Targetable) return false;

            float3 shift = PlantOffset(cell.x, cell.z, target.Offset);
            float3 min = cell + target.Min + shift, max = cell + target.Max + shift;
            if (!Enter(origin, dir, min, max, out float distance, out int axis) || distance > maxDistance) return false;

            int3 normal = int3.zero;
            normal[axis] = dir[axis] > 0f ? -1 : 1;
            hit = new VoxelHit{
                Cell = cell, Id = id, Point = origin + dir * distance, Normal = normal, Distance = distance,
                BoxMin = min, BoxMax = max
            };
            return true;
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
