using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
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

        [Tooltip("The cinder cones' red caps; none: the cones keep the volcano's rock.")]
        public VoxelAsset Scoria;

        [Tooltip("The cinder cones' flanks, and patches on the lava channels' banks; none: the red scoria there too.")]
        public VoxelAsset DarkScoria;

        [Tooltip("The rims of the lava lakes, lava flows, magma chambers and vent pipes, right at the lava; none: no magma.")]
        public VoxelAsset Magma;

        [Tooltip("The cooled crust a little off the lava and on the young flows, in patches; none: no glowing crust.")]
        public VoxelAsset Glow;

        [Tooltip("The volcanic plugs, and the cliffs and steps on the rocky headlands of the warm sea islands; none: plain rock and no cliffs.")]
        public VoxelAsset Columns;

        [Tooltip("The chimneys of the deep sea's vent fields and the rubble round them; none: vent fields without chimneys.")]
        public VoxelAsset VentChimney;

        [Tooltip("The plant-like tufts at the feet of the vent fields' chimneys, in the water; none: no tufts.")]
        public VoxelAsset VentWorms;

        [Tooltip("The geothermal fields' pale ground, the springs' shells and bowls, the outer flanks, and the geyser cones; none switches the springs off.")]
        public VoxelAsset Sinter;

        [Tooltip("The bed under the shallows of a spring, its notch and the small pools.")]
        public VoxelAsset SpringFloor;

        [Tooltip("The inner mat ring round a spring and a pool, at its water, and the runoff near the outlet.")]
        public VoxelAsset MatYellow;

        [Tooltip("The outer mat ring round a spring, its crown.")]
        public VoxelAsset MatOrange;

        [Tooltip("A spring's crater rim, near flank and outlet lip; none: Sinter.")]
        public VoxelAsset Travertine;

        [Tooltip("The bare ground of a field's dead fringe; none: no fringe ground.")]
        public VoxelAsset DirtCoarse;

        [Tooltip("The dead fringe's plants: dead grass and dead bushes in its middle, dry grass further out; none: no such plant.")]
        public VoxelAsset DeadGrass, DeadBush, DryGrass;

        [Tooltip("Half blocks of the spring blocks: the crater rim's half steps, the orange mat's top, the yellow mat's and the shallows' in-water forms in the water floors' half-deep rings; none: whole blocks.")]
        public VoxelAsset TravertineSlab, MatYellowSlab, MatOrangeSlab, SpringFloorSlab;

        [Tooltip("Template set of the dead trees standing at the edge of the geothermal plains and in their dead fringe, where the fields drop a tree; none: no dead trees.")]
        public TextAsset DeadTrees;

        [Tooltip("Template set of the palms on the sea islands whose land lies in a palm biome: toward the coast most of the trees there are palms; none: no palms.")]
        public TextAsset PalmTrees;

        [Tooltip("The biomes in which a sea island's trees become palms (the warm seas' island biome).")]
        public List<Biome> PalmBiomes = new();

        [Tooltip("The biomes in which a sea island keeps only a few of its trees (the cold seas' island biome).")]
        public List<Biome> SparseBiomes = new();
    }
}
