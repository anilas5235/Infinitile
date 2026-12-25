using System;

namespace Engine.Scripts.VoxelConfig.Data.Voxel{
    /// <summary>Which side a plant (or another loose piece such as a crystal) holds on to; <see cref="VoxelPlant.support" />.</summary>
    public enum VoxelSupport : byte{
        /// <summary>Stands on its own, like every block; not for a plant.</summary>
        None,

        /// <summary>The block below: grass, flowers, kelp.</summary>
        Ground,

        /// <summary>The block above: hanging moss, roots.</summary>
        Ceiling,

        /// <summary>The block below, or for the upside-down variant the block above: dripstone, icicles.</summary>
        GroundOrCeiling,

        /// <summary>The block behind its back, opposite the front it was turned to: vines, crystals.</summary>
        Wall,

        /// <summary>The surface of the liquid below (<see cref="VoxelPlant.floatsOn" />): lily pads.</summary>
        Liquid
    }

    /// <summary>
    ///     What a full block is to the voxels that hold on to it (<see cref="VoxelPlant.holdsOn" />). Only a voxel with collision
    ///     that fills its whole cell is one of these; slabs, stairs, snow layers and plants hold nothing.
    /// </summary>
    [Flags]
    public enum VoxelHolder : byte{
        None = 0,

        /// <summary>Plant ground soil: grass, dirt, mud, moss.</summary>
        Soil = 1,

        /// <summary>Plant ground sand.</summary>
        Sand = 2,

        /// <summary>Plant ground rock: stone, gravel, clay, ice, snow blocks, coral blocks, ash.</summary>
        Rock = 4,

        /// <summary>Logs and planks.</summary>
        Wood = 8,

        /// <summary>Leaves.</summary>
        Leaves = 16,

        /// <summary>Made blocks: bricks, glass, cotton.</summary>
        Built = 32
    }
}
