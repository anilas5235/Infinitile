using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     From how far on leaf blocks (every cut-out block) are drawn more simply: closed instead of with holes, without the
    ///     faces between leaf blocks, and still in the wind. The shader decides per partition (is_far_leaf in VoxelWind.hlsl);
    ///     nothing is built anew. Independent of the wind switch.
    /// </summary>
    public static class FarLeaves{
        /// <summary>The shipped <see cref="From" />: two chunks.</summary>
        public const float DefaultFrom = 64f;

        /// <summary>The share of <see cref="From" /> over which the wind fades out before it, so nothing jumps.</summary>
        internal const float FadeShare = 0.25f;

        /// <summary>How bright a closed hole is against the leaf round it.</summary>
        private const float HoleBrightness = 0.9f;

        /// <summary>Blocks from the camera to the nearest corner of a partition from which on its leaves are far away.</summary>
        public static float From{ get; set; } = DefaultFrom;

        /// <summary>
        ///     Whether far leaves are closed and lose the faces between them. Off, for comparisons: they only stand still.
        /// </summary>
        public static bool Closed{ get; set; } = true;

        /// <summary>Sets the shader global for this frame (_VoxelFarLeaves in VoxelWind.hlsl).</summary>
        public static void Apply(){
            float from = math.max(From, 1f);
            Shader.SetGlobalVector(VoxelFarLeavesNameID, new Vector4(from, 1f / (FadeShare * from), Closed ? HoleBrightness : 0f, 0f));
        }
    }
}
