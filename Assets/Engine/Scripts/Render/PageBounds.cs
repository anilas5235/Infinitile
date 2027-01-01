using System.Runtime.InteropServices;
using Engine.Scripts.Utils;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     World-space AABB of one render page, taken from the partition that owns the page, and the face directions
    ///     of its quads. Mirrors the <c>PageBounds</c> struct in <c>PageCulling.compute</c> (two float3 and a uint,
    ///     28 bytes); the GPU copy lives next to <c>_CountsPerPage</c> in every <see cref="RenderBuffer" />.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct PageBounds{
        public readonly float3 Min;
        public readonly float3 Max;

        /// <summary>
        ///     Bit d: the page holds quads of face direction d (<see cref="FaceDirections" />) or, above those, leaves of point
        ///     group d (<see cref="VoxelRenderConstants.PointGroupLeaf" />); 0 = not known, the culling never skips the page for
        ///     what it holds.
        /// </summary>
        public readonly uint FaceMask;

        /// <summary>The page holds faces between two leaf blocks of its partition and nothing else.</summary>
        internal bool HoldsOnlyInnerLeaves => FaceMask == 1u << VoxelRenderConstants.PointGroupLeafInner;

        public PageBounds(float3 min, float3 max, uint faceMask = 0u){
            Min = min;
            Max = max;
            FaceMask = faceMask;
        }

        /// <summary>The same box with <paramref name="faceMask" /> as its face directions.</summary>
        public PageBounds WithFaceMask(uint faceMask){
            return new PageBounds(Min, Max, faceMask);
        }

        /// <summary>
        ///     Bounds of every point a partition can produce: the points are built in world space from the partition
        ///     origin, a quad corner reaches at most one voxel past the partition's last voxel, and a plant with a
        ///     random offset reaches up to <see cref="VoxelRenderConstants.PlantOffsetMax" /> further along x and z and
        ///     up to <see cref="VoxelRenderConstants.PlantOffsetDownMax" /> lower. There is no
        ///     padding above the top: only a plant drawn two blocks high (tall grass, the lower part of the tall reeds) in the
        ///     partition's top layer reaches past it, and its tip can vanish at the edge of the screen. The back-face test (DEC-810) compares the camera with these planes, so it is
        ///     exact only while every axis quad stays inside its voxel's cell grown by this padding
        ///     (<c>FaceDirectionTests</c>).
        /// </summary>
        /// <param name="partitionPos">The partition.</param>
        /// <param name="sway">
        ///     How much further its corners move along x and z: <see cref="VoxelRenderConstants.PlantSwayMax" /> for the plants
        ///     in the wind, 0 for the other layers.
        /// </param>
        public static PageBounds FromPartition(int3 partitionPos, float sway = 0f){
            float3 min = PartitionToWorldPos(partitionPos);
            float side = VoxelRenderConstants.PlantOffsetMax + sway;
            return new PageBounds(min - new float3(side, VoxelRenderConstants.PlantOffsetDownMax, side),
                min + (float3)PartitionSize + new float3(side, 0f, side));
        }

        /// <summary>
        ///     The box swept along <paramref name="extrusion" /> (main light direction times shadow distance).
        ///     Everything inside it can cast a shadow onto the original box, so a page whose extruded bounds touch the
        ///     frustum may shadow visible geometry. A zero extrusion returns the bounds unchanged.
        /// </summary>
        public PageBounds Extrude(float3 extrusion){
            return new PageBounds(math.min(Min, Min + extrusion), math.max(Max, Max + extrusion), FaceMask);
        }

        public override string ToString(){
            return FaceMask == 0u ? $"[{Min} .. {Max}]" : $"[{Min} .. {Max}] faces 0x{FaceMask:X2}";
        }
    }
}
