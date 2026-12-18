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

        [Tooltip("The geothermal fields' pale ground, the springs' platforms, shells and lips, and the geyser cones; none switches the springs off.")]
        public VoxelAsset Sinter;

        [Tooltip("The bed under a spring's shallow rim and its first terrace.")]
        public VoxelAsset SpringFloor;

        [Tooltip("The inner mat ring round a spring and the middle terraces.")]
        public VoxelAsset MatYellow;

        [Tooltip("The outer mat ring round a spring and the last terrace.")]
        public VoxelAsset MatOrange;
    }
}
