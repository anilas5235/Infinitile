using System;
using UnityEngine;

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
        public VoxelTextureFilterMode mode;

        /// <summary>Anisotropic level of the filtered modes; 0 is off (the quality level may force a minimum).</summary>
        [Range(0, 16)] public int anisoLevel;

        public VoxelTextureFilter(VoxelTextureFilterMode mode, int anisoLevel){
            this.mode = mode;
            this.anisoLevel = anisoLevel;
        }

        public override string ToString(){
            return mode == VoxelTextureFilterMode.Point ? "Point" : $"{mode}, aniso {anisoLevel}x";
        }
    }
}
