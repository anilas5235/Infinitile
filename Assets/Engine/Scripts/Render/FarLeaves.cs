using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     Beyond <see cref="DetailLimits.Leaves" /> leaf blocks (every cut-out block) are drawn more simply: closed instead of
    ///     with holes, without the faces between leaf blocks, and still in the wind. The shader decides per partition
    ///     (is_far_leaf in VoxelWind.hlsl); nothing is built anew. Render pages that hold nothing but faces between leaf blocks
    ///     are not drawn there at all (<see cref="GpuCuller" />). Independent of the wind switch.
    /// </summary>
    public static class FarLeaves{
        /// <summary>How bright a closed hole is against the leaf round it.</summary>
        private const float HoleBrightness = 0.9f;

        /// <summary>
        ///     Whether far leaves are closed and lose the faces between them. Off, for comparisons: they only stand still.
        /// </summary>
        public static bool Closed{ get; set; } = true;

        /// <summary>
        ///     The distance beyond which the shaders fold the faces between leaf blocks, as <see cref="Apply" /> set it; 0 = nowhere.
        ///     The page culling must use this one, not the limit of the moment: where the two differ, near leaves have holes.
        /// </summary>
        internal static float FoldedBeyond => DiagnosticDrawFolded ? 0f : _applied;

        private static float _applied;

        /// <summary>Render probe and tests only: draws the pages of folded faces too. The image must not change.</summary>
        internal static bool DiagnosticDrawFolded;

        /// <summary>Sets the shader global for this frame (_VoxelFarLeaves in VoxelWind.hlsl), together with <see cref="DetailLimits.Apply" />.</summary>
        public static void Apply(){
            _applied = Closed ? DetailLimits.Leaves : 0f;
            Shader.SetGlobalVector(VoxelFarLeavesNameID, new Vector4(Closed ? HoleBrightness : 0f, 0f, 0f, 0f));
        }
    }
}
