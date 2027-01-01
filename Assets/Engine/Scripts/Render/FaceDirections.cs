using System;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     The face directions the solid points are grouped by in their render pages, so the culling can skip a page
    ///     whose quads all face away from the camera. Mirrors <c>face_direction</c> in <c>VoxelCommon.hlsl</c>:
    ///     0 +x, 1 -x, 2 +y, 3 -y, 4 +z, 5 -z for a quad whose four corners lie on one plane of that axis,
    ///     <c>FaceDirectionOther</c> for any other quad. A page's mask has bit d set when it
    ///     holds quads of direction d; 0 means not known (pages of the other layers) and never skips the page.
    /// </summary>
    internal static class FaceDirections{
        /// <summary>The face direction of <paramref name="quad" />, as the point builder and the copy see it.</summary>
        internal static int Of(in QuadDef quad){
            if (quad.position00.x == quad.position01.x && quad.position00.x == quad.position02.x &&
                quad.position00.x == quad.position03.x && quad.normal.x != 0f)
                return quad.normal.x > 0f ? 0 : 1;
            if (quad.position00.y == quad.position01.y && quad.position00.y == quad.position02.y &&
                quad.position00.y == quad.position03.y && quad.normal.y != 0f)
                return quad.normal.y > 0f ? 2 : 3;
            if (quad.position00.z == quad.position01.z && quad.position00.z == quad.position02.z &&
                quad.position00.z == quad.position03.z && quad.normal.z != 0f)
                return quad.normal.z > 0f ? 4 : 5;
            return FaceDirectionOther;
        }

        /// <summary>
        ///     The mask of page <paramref name="page" /> of a partition whose points are grouped by face direction (or,
        ///     the leaves, by the two point groups behind those), in that order with <paramref name="counts" /> points each:
        ///     the groups whose run of points overlaps the page's <c>PointsPerPage</c> slots.
        /// </summary>
        internal static uint PageMask(ReadOnlySpan<int> counts, int page){
            int pageStart = page * PointsPerPage;
            int pageEnd = pageStart + PointsPerPage;
            uint mask = 0u;
            int start = 0;
            for (int d = 0; d < counts.Length; d++){
                int end = start + counts[d];
                if (counts[d] > 0 && start < pageEnd && end > pageStart) mask |= 1u << d;
                start = end;
            }

            return mask;
        }
    }
}
