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

        [Tooltip("The hot springs' bed and rim and the terraces of the geothermal fields; none switches the stamps off.")]
        public VoxelAsset Travertine;

        [Tooltip("The geyser cones of the geothermal fields; none: Travertine.")]
        public VoxelAsset Sinter;
    }
}
