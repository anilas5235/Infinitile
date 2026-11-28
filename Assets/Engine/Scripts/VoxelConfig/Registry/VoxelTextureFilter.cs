using System;

namespace Engine.Scripts.VoxelConfig.Registry{
    /// <summary>How the voxel shaders look up the voxel textures (<see cref="VoxelRegistry.SetTextureFilter" />).</summary>
    public enum VoxelTextureFilterMode{
        /// <summary>Point sampling with point mip selection: crisp texels, stepped edges, shimmer at a distance.</summary>
        Point,

        /// <summary>Trilinear (and anisotropic) filtering: smooth in the distance, soft texels up close.</summary>
        Trilinear,

        /// <summary>
        ///     Trilinear (and anisotropic) filtering with the sharp texel lookup: crisp texels whose edges blend over one
        ///     screen pixel up close, filtered like <see cref="Trilinear" /> in the distance.
        /// </summary>
        SharpTexels
    }

    /// <summary>The voxel texture lookup: its mode and the anisotropic level of the filtered modes (0–16).</summary>
    [Serializable]
    public struct VoxelTextureFilter{
        public VoxelTextureFilterMode Mode;
        public int AnisoLevel;

        public VoxelTextureFilter(VoxelTextureFilterMode mode, int anisoLevel){
            Mode = mode;
            AnisoLevel = anisoLevel;
        }

        public override string ToString(){
            return Mode == VoxelTextureFilterMode.Point ? "Point" : $"{Mode}, aniso {AnisoLevel}x";
        }
    }
}
