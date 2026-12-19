using System;
using UnityEngine;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     The rock of the land volcanoes' cones (§10.18, DEC-558, DEC-559): what the cone is built of above its base, and the
    ///     small volcanic nests inside it. <see cref="Geology.VolcanoBody" /> writes them after the ores.
    /// </summary>
    [Serializable]
    public class VolcanoBodySettings{
        [Tooltip("The cone's rock above its base; none switches the cone rock and the nests off.")]
        public VoxelAsset Rock;

        [Tooltip("The rock of the cone's foot (the outer flank); none: the cone's rock throughout.")]
        public VoxelAsset FootRock;

        [Tooltip("Glassy nests near the vent.")]
        public VoxelAsset Obsidian;

        [Tooltip("Nests high on an active or dormant cone, near its crater.")]
        public VoxelAsset Sulfur;

        [Tooltip("Nests anywhere in the cone.")]
        public VoxelAsset Ash;

        [Tooltip("The geothermal fields' pale ground, the springs' shells and bowls, the outer flanks, and the geyser cones; none switches the springs off.")]
        public VoxelAsset Sinter;

        [Tooltip("The bed under a spring's shallows, its notch and the terrace pools' shallow ring.")]
        public VoxelAsset SpringFloor;

        [Tooltip("The inner mat ring round a spring, at its water, and the terrace pools' edges.")]
        public VoxelAsset MatYellow;

        [Tooltip("The outer mat ring round a spring, its crown.")]
        public VoxelAsset MatOrange;

        [Tooltip("A spring's crater rim and near flank, and the terraces' rims and deep floors; none: Sinter.")]
        public VoxelAsset Travertine;

        [Tooltip("The bare ground of a field's dead fringe; none: no fringe ground.")]
        public VoxelAsset DirtCoarse;

        [Tooltip("The dead fringe's plants: dead grass and dead bushes in its middle, dry grass further out; none: no such plant.")]
        public VoxelAsset DeadGrass, DeadBush, DryGrass;

        [Tooltip("Half blocks of the spring blocks: lower slabs on the terraces' rims, the rim's and the flanks' half steps and the orange mat's inner edge, their in-water forms in the pools' half-deep rings; none: whole blocks.")]
        public VoxelAsset TravertineSlab, SinterSlab, MatYellowSlab, MatOrangeSlab, SpringFloorSlab;

        [Tooltip("Stairs on the crater's flanks, their low step facing down the flank; none: the flanks keep whole blocks and slabs.")]
        public VoxelAsset TravertineStairs, SinterStairs;
    }
}
