using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Jobs.ColliderMeshing{
    /// <summary>
    ///     Burst-optimized greedy mesher for voxel chunks. Merges contiguous faces into maximal rectangles
    ///     to reduce vertex/index count. Produces collider quads.
    /// </summary>
    internal partial struct CMeshBuildJob{
        /// <summary>
        ///     Moves a face to the part of its cell it covers: a top face down to its height, a side face's lower edge up
        ///     to <see cref="CMask.Low" /> and its upper edge down to <see cref="CMask.High" />. Faces of full blocks stay.
        /// </summary>
        private static void FitToHeight(ref VQuad quad, CMask mask, AxisInfo axInfo){
            const float texel = 1f / FullHeight;
            if (axInfo.MainAxis == 1){
                if (mask.Normal < 0 || mask.High == FullHeight) return;
                float drop = (FullHeight - mask.High) * texel;
                quad.V1.y -= drop;
                quad.V2.y -= drop;
                quad.V3.y -= drop;
                quad.V4.y -= drop;
                return;
            }

            if (mask.Whole) return;
            float raise = mask.Low * texel, lower = (FullHeight - mask.High) * texel;
            if (axInfo.UAxis == 1){
                // V1, V3 on the lower edge, V2, V4 one block up
                quad.V1.y += raise;
                quad.V3.y += raise;
                quad.V2.y -= lower;
                quad.V4.y -= lower;
            }
            else{
                quad.V1.y += raise;
                quad.V2.y += raise;
                quad.V3.y -= lower;
                quad.V4.y -= lower;
            }
        }

        private void MeshCollision(ref PartitionJobData jobData){
            ColliderSliceMeshBuild(ref jobData);
        }

        private void ColliderSliceMeshBuild(ref PartitionJobData jobData){
            // Sweep along each principal axis (X, Y, Z)
            for (int mainAxis = 0; mainAxis < 3; mainAxis++){
                // Define orthogonal axes for the 2D slice (U and V plane)
                int uAxis = (mainAxis + 1) % 3;
                int vAxis = (mainAxis + 2) % 3;

                int mainAxisLimit = PartitionSize[mainAxis];

                AxisInfo axisInfo = new(){
                    MainAxis = mainAxis,
                    UAxis = uAxis,
                    VAxis = vAxis,
                    ULimit = PartitionSize[uAxis],
                    VLimit = PartitionSize[vAxis],
                    MainStride = MaskStride(mainAxis),
                    UStride = MaskStride(uAxis),
                    VStride = MaskStride(vAxis)
                };

                int3 pos = int3.zero;

                int3 directionMask = int3.zero;
                directionMask[mainAxis] = 1;

                BuildColliderSlice(ref jobData, pos, mainAxis, mainAxisLimit, directionMask, axisInfo);
            }
        }

        private void BuildColliderSlice(ref PartitionJobData jobData, int3 pos, int mainAxis, int mainAxisLimit,
            int3 directionMask, AxisInfo axisInfo){
            // Temporary mask buffer for the current slice (U x V)
            int uvGridSize = axisInfo.ULimit * axisInfo.VLimit;
            NativeArray<CMask> posColMask = new(uvGridSize, Allocator.Temp);
            NativeArray<CMask> negColMask = new(uvGridSize, Allocator.Temp);

            for (pos[mainAxis] = 0; pos[mainAxis] < mainAxisLimit;){
                bool info = BuildColliderMasks(ref jobData, pos[mainAxis], axisInfo, ref posColMask, ref negColMask);

                // Move to the actual slice index we just built the mask for
                ++pos[mainAxis];

                if (!info) continue;

                BuildColliderQuads(ref jobData, axisInfo, pos, posColMask);
                BuildColliderQuads(ref jobData, axisInfo, pos - directionMask, negColMask);
            }

            posColMask.Dispose();
            negColMask.Dispose();
        }

        /// <summary>
        ///     Builds collider quads for one slice using greedy merging.
        /// </summary>
        [BurstCompile(FloatMode = FloatMode.Fast, FloatPrecision = FloatPrecision.Low, CompileSynchronously = true)]
        private void BuildColliderQuads(ref PartitionJobData jobData, AxisInfo axInfo, int3 pos,
            NativeArray<CMask> colliderMask){
            int3 uDelta = int3.zero;
            int3 vDelta = int3.zero;

            // Greedy merge over the collider mask
            int maskIndex = 0;
            for (int v = 0; v < axInfo.VLimit; v++)
            for (int u = 0; u < axInfo.ULimit;){
                if (colliderMask[maskIndex].Normal != 0){
                    CMask current = colliderMask[maskIndex];
                    pos[axInfo.UAxis] = u;
                    pos[axInfo.VAxis] = v;

                    // A side face that covers only part of its cell does not merge upward: the next cell's part
                    // would leave a gap
                    bool partialSide = axInfo.MainAxis != 1 && !current.Whole;
                    int quadWidth = partialSide && axInfo.UAxis == 1
                        ? 1
                        : FindColQuadWidth(colliderMask, maskIndex, current, u, axInfo.ULimit);
                    int quadHeight = partialSide && axInfo.VAxis == 1
                        ? 1
                        : FindColQuadHeight(colliderMask, maskIndex, current, axInfo.ULimit, axInfo.VLimit,
                            quadWidth, v);

                    uDelta[axInfo.UAxis] = quadWidth;
                    vDelta[axInfo.VAxis] = quadHeight;

                    VQuad quadVerts = new(){
                        V1 = pos,
                        V2 = pos + uDelta,
                        V3 = pos + vDelta,
                        V4 = pos + uDelta + vDelta
                    };
                    FitToHeight(ref quadVerts, current, axInfo);

                    CreateColliderQuad(
                        ref jobData,
                        current,
                        in quadVerts
                    );

                    ClearColMaskRegion(colliderMask, maskIndex, quadWidth, quadHeight, axInfo.ULimit);
                    uDelta = int3.zero;
                    vDelta = int3.zero;

                    u += quadWidth;
                    maskIndex += quadWidth;
                }
                else{
                    u++;
                    maskIndex++;
                }
            }
        }
    }
}
