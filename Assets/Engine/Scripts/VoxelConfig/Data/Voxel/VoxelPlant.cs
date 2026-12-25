using UnityEngine;

namespace Engine.Scripts.VoxelConfig.Data.Voxel{
    /// <summary>
    ///     A plant, or another loose piece such as a crystal or a torch: the voxels it is made of and what holds it. When the
    ///     player or a console command takes its hold away it goes too, and it is only placed where something holds it. One
    ///     asset per inventory entry, listed in <see cref="VoxelDataPackage.plants" />; a voxel in no plant is a block that
    ///     stands on its own. The generator, the mesher and the renderer do not read it.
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
        ///     <see cref="VoxelPlantForm.Column" />: the most pieces outside a liquid, counted from the liquid's surface or on
        ///     land from the ground (tall reeds: 2); 0 for any number.
        /// </summary>
        [Tooltip("The most pieces above the water, or on land; 0 for any number")]
        [Min(0)] public int maxDry;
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
