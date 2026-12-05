namespace Engine.Scripts.VoxelConfig.Data.Voxel{
    /// <summary>
    ///     What a voxel is to the plants on top of it (WorldGen v2 §11.4): trees and most plants need soil, desert
    ///     plants sand, rocks and boulders any solid ground. <see cref="Auto" /> takes rock for a solid voxel with
    ///     collision and none for every other one, so only soil and sand need a value on the asset.
    /// </summary>
    public enum VoxelPlantGround : byte{
        /// <summary>Rock for a solid voxel with collision, none otherwise.</summary>
        Auto,

        /// <summary>Nothing grows on it (water, leaves, plants, snow layers).</summary>
        None,

        /// <summary>Soil: grass, dirt, podzol, moss, mud.</summary>
        Soil,

        /// <summary>Loose sand: sand and red sand.</summary>
        Sand,

        /// <summary>Solid ground without soil: stone, gravel, clay, snow blocks.</summary>
        Rock
    }
}
