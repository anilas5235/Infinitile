using UnityEngine;

namespace Engine.Scripts.VoxelConfig.Data.Voxel{
    /// <summary>
    ///     A plant, or another loose piece such as a crystal or a torch: the voxels it is made of and what holds it. When the
    ///     player or a console command takes its hold away it goes too, and it is only placed where something holds it. One
    ///     asset per inventory entry, listed in <see cref="VoxelDataPackage.plants" />; a voxel in no plant is a block that
    ///     stands on its own. The generator does not read it; the renderer takes from it which plants sway in the wind.
    /// </summary>
    [CreateAssetMenu(fileName = "Plant", menuName = "Infinitile/Voxel/Plant")]
    public class VoxelPlant : ScriptableObject{
        /// <summary>
        ///     The voxel in the inventory: the only one, the smallest size (<see cref="VoxelPlantForm.Sizes" />) or the
        ///     repeating middle of a column (<see cref="VoxelPlantForm.Column" />).
        /// </summary>
        [Tooltip("The voxel in the inventory: the only one, the smallest size, or the repeating middle of a column")]
        public Voxel voxel;

        /// <summary>The side all its voxels hold on to.</summary>
        [Tooltip("Which side it holds on to; without that block it breaks off and cannot be placed")]
        public VoxelSupport support = VoxelSupport.Ground;

        /// <summary>The full blocks that hold it; not read for <see cref="VoxelSupport.Liquid" />.</summary>
        [Tooltip("The full blocks that hold it")]
        public VoxelHolder holdsOn;

        /// <summary>The liquid it floats on, for <see cref="VoxelSupport.Liquid" /> (lily pads: Water).</summary>
        [Tooltip("The liquid it floats on")]
        public Voxel floatsOn;

        /// <summary>How it grows when the player clicks on it with the same plant.</summary>
        [Tooltip("How a click with the same plant makes it grow")]
        public VoxelPlantForm form;

        /// <summary>
        ///     <see cref="VoxelPlantForm.Sizes" />: the sizes after <see cref="voxel" />, smaller ones first. All need the
        ///     same facing, top/bottom toggle and liquid as <see cref="voxel" />.
        /// </summary>
        [Tooltip("The larger sizes, smaller ones first")]
        public Voxel[] larger;

        /// <summary>
        ///     <see cref="VoxelPlantForm.Column" />: the piece at the free end. The game picks the piece for each cell from
        ///     the column's length (<see cref="Registry.VoxelPlantTable.PieceAt" />). All pieces need the same facing,
        ///     top/bottom toggle and liquid as <see cref="voxel" />.
        /// </summary>
        [Tooltip("The piece at the free end")]
        public Voxel tip;

        /// <summary><see cref="VoxelPlantForm.Column" />: the piece right behind the tip, from a length of two; empty for none.</summary>
        [Tooltip("The piece right behind the tip (from length 2); empty for none")]
        public Voxel neck;

        /// <summary>
        ///     <see cref="VoxelPlantForm.Column" />: the piece at the holding end, once tip and neck have their cells (a length
        ///     of three with a neck, two without); empty for none.
        /// </summary>
        [Tooltip("The piece at the holding end, once tip and neck are there; empty for none")]
        public Voxel root;

        /// <summary>
        ///     Whether the wind sways it, or the swell where it lives under water. How far follows from its height alone, the
        ///     same for every plant (<see cref="Render.VoxelWind" />). Needs <see cref="VoxelSupport.Ground" /> or
        ///     <see cref="VoxelSupport.Ceiling" />. For flat plants of crossed planes; solid shapes stand still.
        /// </summary>
        [Tooltip("Sways in the wind, or in the swell under water; how far follows from its height")]
        public VoxelPlantSway sway;

        /// <summary>
        ///     <see cref="VoxelPlantForm.Column" />: the most pieces outside a liquid, counted from the liquid's surface or on
        ///     land from the ground (tall reeds: 2); 0 for any number.
        /// </summary>
        [Tooltip("The most pieces above the water, or on land; 0 for any number")]
        [Min(0)] public int maxDry;
    }

    /// <summary>How much of the wind a plant takes (<see cref="VoxelPlant.sway" />).</summary>
    public enum VoxelPlantSway : byte{
        /// <summary>It stands still: stones, crystals, mushrooms, corals, hanging roots, everything flat on a wall or the ground.</summary>
        None = 0,

        /// <summary>It bends as its height says.</summary>
        Yes = 1,

        /// <summary>Stiff wood (a dead bush): it bends like the lower half of a plant twice as high.</summary>
        Stiff = 2
    }

    /// <summary>How a plant grows by clicks (<see cref="VoxelPlant.form" />).</summary>
    public enum VoxelPlantForm : byte{
        /// <summary>One voxel that does not grow: flowers, crystals, torches.</summary>
        Single = 0,

        /// <summary>One cell, a size larger with each click: seagrass, sea pickles, wheat, grass.</summary>
        Sizes = 1,

        /// <summary>A column that gets its pieces from its length: kelp, dripstone, hanging moss.</summary>
        Column = 2,

        /// <summary>The same voxel hanging under itself, held by the one right above as well: vines, hanging roots.</summary>
        Strand = 3,

        /// <summary>
        ///     Connected voxels held as one, as long as any of them stands on its ground: a cactus with its arms. Needs
        ///     <see cref="VoxelSupport.Ground" />.
        /// </summary>
        Connected = 4
    }
}
