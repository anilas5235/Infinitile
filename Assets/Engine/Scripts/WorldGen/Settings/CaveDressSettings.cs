using System;
using Engine.Scripts.WorldGen.Caves;
using UnityEngine;
using Voxel = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>Which faces of the rock a cave dressing row covers (§10.19, Minecraft's material conditions).</summary>
    public enum CaveDressFace : byte{
        /// <summary>Rock with carved air above, up to the row's depth into the rock.</summary>
        Floor = 0,

        /// <summary>Rock with carved air below, up to the row's depth into the rock.</summary>
        Ceiling = 1,

        /// <summary>Rock with carved air beside it inside the chunk (depth 1).</summary>
        Wall = 2,

        /// <summary>A wall voxel at most two blocks above the floor of the carved air beside it.</summary>
        LowWall = 3
    }

    /// <summary>
    ///     One row of the cave dressing (P6f, §10.19, DEC-577): in its cave biome, a rock host on its face and within its
    ///     depth becomes its voxel where the patch noise lies in its range and the voxel's own roll passes its chance. The
    ///     first row that holds wins; floor rows come before ceiling rows and those before wall rows.
    /// </summary>
    [Serializable]
    public class CaveDressRow{
        public CaveBiome Biome;
        public CaveDressFace Face;

        [Tooltip("Blocks into the rock the row reaches (1…3); walls only 1.")]
        [Range(1, 3)]
        public int Depth = 1;

        public Voxel Voxel;

        [Tooltip("The patch noise (about −1…1) must lie in [PatchMin, PatchMax].")]
        [Range(-1f, 1f)]
        public float PatchMin = -1f;

        [Range(-1f, 1f)]
        public float PatchMax = 1f;

        [Tooltip("Share of the voxels in the patch that take the voxel (specks below 1).")]
        [Range(0f, 1f)]
        public float Chance = 1f;

        [Tooltip("Only near an active or dormant volcano's vent (CaveSettings.VentReach).")]
        public bool NearVent;

        [Tooltip("Only within this many blocks of an open lava surface inside the chunk, a few blocks over it at most (0: anywhere), such as margins of magma and glowing basalt.")]
        [Range(0, CaveDressing.MaxLavaReach)]
        public int NearLava;

        [Tooltip("Only farther than this many blocks from that lava; the patch then has a smooth edge.")]
        [Range(0, CaveDressing.MaxLavaReach - 1)]
        public int FromLava;
    }

    /// <summary>
    ///     One rock swap row (P6b, §10.19, DEC-578): in its cave biome, a rock host inside a lens of a flattened value noise
    ///     (above <see cref="Threshold" />) becomes its voxel. Thick lenses and blobs, never periodic bands; the first row
    ///     whose lens holds wins.
    /// </summary>
    [Serializable]
    public class CaveSwapRow{
        public CaveBiome Biome;
        public Voxel Voxel;

        [Tooltip("Horizontal size of the lens noise's cells in blocks.")]
        [Min(4)]
        public int Wavelength = 24;

        [Tooltip("Vertical size of the lens noise's cells in blocks: smaller than Wavelength gives flat lenses.")]
        [Min(2)]
        public int Height = 8;

        [Tooltip("Lens noise (about −1…1) above which the voxel is swapped.")]
        [Range(-1f, 1f)]
        public float Threshold = .4f;

        [Tooltip("Only near an active or dormant volcano's vent (CaveSettings.VentReach).")]
        public bool NearVent;

        [Tooltip("Rows of a higher priority come before the rows above them in the list.")]
        public int Priority;

        // DEC-1236
        [Tooltip("The number that alone picks where the lenses lie. Every row has its own: give a new one a number no row has, then no other row moves. " +
                 "-1: the row's place in the list.")]
        [Min(-1)]
        public int Salt = -1;
    }
}
