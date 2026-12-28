using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     From how far on leaf blocks (every cut-out block) are drawn more simply: they stand still in the wind, which moves
    ///     them so little that one hardly sees it there.
    /// </summary>
    public static class FarLeaves{
        /// <summary>The shipped <see cref="From" />: two chunks.</summary>
        public const float DefaultFrom = 64f;

        /// <summary>The share of <see cref="From" /> over which the wind fades out before it, so nothing jumps.</summary>
        internal const float FadeShare = 0.25f;

        /// <summary>Blocks from the camera from which on leaves are far away.</summary>
        public static float From{ get; set; } = DefaultFrom;

        /// <summary>Sets the shader global for this frame (_VoxelFarLeaves in VoxelWind.hlsl).</summary>
        public static void Apply(){
            float from = math.max(From, 1f);
            Shader.SetGlobalVector(VoxelFarLeavesNameID, new Vector4(from, 1f / (FadeShare * from), 0f, 0f));
        }
    }
}
