using System.IO;
using Engine.Scripts.Utils;
using Saves;
using UnityEngine;

namespace UI{
    /// <summary>
    ///     The block that stands for a saved world in the menu, always the same for the same world. It is drawn from the tiles
    ///     themselves, as there are no voxels without a running world.
    /// </summary>
    internal static class WorldBlocks{
        private const string Tiles = "Artwork/KenneyDerived/", Kenney = "Artwork/kenney_voxel-pack/PNG/Tiles/";

        private static readonly (string Top, string Side)[] Looks ={
            (Kenney + "grass_top", Kenney + "dirt_grass"),
            (Tiles + "sand", Tiles + "sand"),
            (Tiles + "snow", Kenney + "dirt_snow"),
            (Tiles + "coral_pink", Tiles + "coral_pink"),
            (Tiles + "sandstone_red_top", Tiles + "sandstone_red"),
            (Tiles + "packed_ice", Tiles + "packed_ice"),
            (Tiles + "terracotta_orange", Tiles + "terracotta_orange"),
            (Tiles + "trunk_cherry_top", Tiles + "trunk_cherry_side"),
            (Tiles + "moss_top", Tiles + "moss_block_side"),
            (Tiles + "crystal_amethyst", Tiles + "crystal_amethyst")
        };

        private const string Stone = Tiles + "andesite";
        private static readonly Color Dark = new(0.7f, 0.7f, 0.75f);

        /// <summary>Shows the world's block; a world that cannot be played has a dark stone.</summary>
        internal static void Show(BlockIcon icon, string folder, bool playable){
            (string top, string side) = playable ? Looks[(int)((uint)WorldFolders.Seed(Path.GetFileName(folder ?? "") + "#") % (uint)Looks.Length)] : (Stone, Stone);
            icon.Set(Resources.Load<Texture2D>(top), Resources.Load<Texture2D>(side), false, playable ? null : Dark);
        }
    }
}
