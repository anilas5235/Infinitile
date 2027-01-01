using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     The six camera frustum planes as (normal, distance) with normals pointing inward, in the order
    ///     <see cref="GeometryUtility.CalculateFrustumPlanes(Camera, Plane[])" /> produces them. Holds no managed
    ///     memory so it can be stored per camera, copied and used from Burst; <see cref="FrustumCulling" /> is the
    ///     C# reference of the GPU test.
    /// </summary>
    public struct FrustumPlanes{
        public const int Count = 6;

        /// <summary>The index of the near plane.</summary>
        internal const int Near = 4;

        public float4 P0, P1, P2, P3, P4, P5;

        public float4 this[int i]{
            get => i switch{
                0 => P0, 1 => P1, 2 => P2, 3 => P3, 4 => P4, 5 => P5,
                _ => throw new System.ArgumentOutOfRangeException(nameof(i))
            };
            set{
                switch (i){
                    case 0: P0 = value; break;
                    case 1: P1 = value; break;
                    case 2: P2 = value; break;
                    case 3: P3 = value; break;
                    case 4: P4 = value; break;
                    case 5: P5 = value; break;
                    default: throw new System.ArgumentOutOfRangeException(nameof(i));
                }
            }
        }

        /// <summary>
        ///     Reads the planes of <paramref name="cam" /> without allocating; <paramref name="scratch" /> must hold six
        ///     entries and is reused by the caller.
        /// </summary>
        public static FrustumPlanes FromCamera(Camera cam, Plane[] scratch){
            GeometryUtility.CalculateFrustumPlanes(cam, scratch);
            FrustumPlanes planes = default;
            for (int i = 0; i < Count; i++){
                Plane p = scratch[i];
                planes[i] = new float4(p.normal.x, p.normal.y, p.normal.z, p.distance);
            }

            return planes;
        }

        /// <summary>Writes the planes into the array that is uploaded with <c>ComputeShader.SetVectorArray</c>.</summary>
        public void CopyTo(Vector4[] destination){
            for (int i = 0; i < Count; i++) destination[i] = this[i];
        }
    }

    /// <summary>
    ///     C# reference of the AABB-frustum test, the facing test and the far-leaves test that <c>PageCulling.compute</c> runs per page;
    ///     the tests compare the GPU visible set against it.
    /// </summary>
    public static class FrustumCulling{
        /// <summary>
        ///     A face direction counts as facing away only when the viewpoint lies this far behind the page's AABB
        ///     (blocks; <c>BACK_FACE_MARGIN</c> in <c>PageCulling.compute</c>), so rounding never hides a face the GPU
        ///     would still draw edge-on.
        /// </summary>
        public const float BackFaceMargin = 0.0625f;

        /// <summary>
        ///     The squared limit of the far leaves is this much larger than in the vertex shader (<c>FOLDED_LEAVES_MARGIN</c> in
        ///     <c>PageCulling.compute</c>), so rounding never leaves out a page whose faces are still drawn.
        /// </summary>
        public const float FoldedLeavesMargin = 1.0001f;

        /// <summary>
        ///     True when every face direction in the page's <see cref="PageBounds.FaceMask" /> faces away from
        ///     <paramref name="viewpoint" />: each such quad lies on an axis plane inside the AABB, so a viewpoint
        ///     beyond the AABB on the quads' back side sees all of them from behind. A page with an unknown mask (0), with
        ///     quads of no axis direction or with leaves never faces away.
        /// </summary>
        public static bool FacesAway(in PageBounds bounds, float3 viewpoint){
            uint mask = bounds.FaceMask;
            if (mask == 0u || mask >> Utils.VoxelRenderConstants.FaceDirectionOther != 0u) return false;
            float3 behindMin = bounds.Min - BackFaceMargin - viewpoint;
            float3 behindMax = viewpoint - bounds.Max - BackFaceMargin;
            bool away = true;
            if ((mask & 1u) != 0u) away &= behindMin.x > 0f;
            if ((mask & 2u) != 0u) away &= behindMax.x > 0f;
            if ((mask & 4u) != 0u) away &= behindMin.y > 0f;
            if ((mask & 8u) != 0u) away &= behindMax.y > 0f;
            if ((mask & 16u) != 0u) away &= behindMin.z > 0f;
            if ((mask & 32u) != 0u) away &= behindMax.z > 0f;
            return away;
        }

        /// <summary>
        ///     True when the page holds nothing but faces between leaf blocks and its whole partition lies farther than
        ///     <paramref name="limit" /> from <paramref name="camera" />, where the vertex shader folds them all
        ///     (<see cref="FarLeaves" />). A limit of 0 folds nothing.
        /// </summary>
        public static bool LeavesFolded(in PageBounds bounds, float3 camera, float limit){
            if (!bounds.HoldsOnlyInnerLeaves || limit <= 0f) return false;
            const float size = Utils.VoxelConstants.PartitionWidth;
            float3 low = math.floor((bounds.Min + bounds.Max) * 0.5f / size) * size;
            return math.distancesq(camera, math.clamp(camera, low, low + size)) > limit * limit * FoldedLeavesMargin;
        }

        /// <summary>
        ///     Positive-vertex test: for each plane take the box corner furthest along the inward normal; if even that
        ///     corner is behind the plane (dot(n, p) + d &lt; 0) the box is completely outside. Boxes that merely
        ///     straddle an edge of the frustum pass (conservative), which is what a culling test needs.
        /// </summary>
        public static bool IsVisible(in float3 min, in float3 max, in FrustumPlanes planes){
            return IsInside(min, max, planes.P0) && IsInside(min, max, planes.P1) && IsInside(min, max, planes.P2) &&
                   IsInside(min, max, planes.P3) && IsInside(min, max, planes.P4) && IsInside(min, max, planes.P5);
        }

        /// <inheritdoc cref="IsVisible(in float3, in float3, in FrustumPlanes)" />
        public static bool IsVisible(in PageBounds bounds, in FrustumPlanes planes){
            return IsVisible(bounds.Min, bounds.Max, planes);
        }

        /// <summary>
        ///     Shadow variant: tests the bounds extruded along the light direction by the shadow distance.
        /// </summary>
        public static bool IsVisibleExtruded(in PageBounds bounds, float3 extrusion, in FrustumPlanes planes){
            return IsVisible(bounds.Extrude(extrusion), planes);
        }

        private static bool IsInside(in float3 min, in float3 max, in float4 plane){
            float3 n = plane.xyz;
            float3 positive = math.select(min, max, n > 0f);
            return math.dot(n, positive) + plane.w >= 0f;
        }
    }
}
