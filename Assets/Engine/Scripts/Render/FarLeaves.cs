using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     Beyond <see cref="DetailLimits.Leaves" /> leaf blocks (every cut-out block) are drawn more simply: closed instead of
    ///     with holes, without the faces between leaf blocks, and still in the wind. The shader decides per partition
    ///     (is_far_leaf in VoxelWind.hlsl); nothing is built anew. Independent of the wind switch.
    /// </summary>
    public static class FarLeaves{
        /// <summary>How bright a closed hole is against the leaf round it.</summary>
        private const float HoleBrightness = 0.9f;

        /// <summary>
        ///     Whether far leaves are closed and lose the faces between them. Off, for comparisons: they only stand still.
        /// </summary>
        public static bool Closed{ get; set; } = true;

        /// <summary>Sets the shader global for this frame (_VoxelFarLeaves in VoxelWind.hlsl).</summary>
        public static void Apply(){
            Shader.SetGlobalVector(VoxelFarLeavesNameID, new Vector4(Closed ? HoleBrightness : 0f, 0f, 0f, 0f));
        }
    }
}
