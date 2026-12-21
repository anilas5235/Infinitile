using Engine.Scripts.WorldGen.Caves;
using UnityEngine;

namespace Engine.Editor.WorldGen{
    /// <summary>
    ///     The colours of cross-sections in cave-biome mode (WorldGen v2 §10.19, AD-120): the open cave in its biome's bright
    ///     colour, the rock dark with a hint of the biome its place has, so the patches show between the caves too.
    /// </summary>
    public static class CaveBiomeColors{
        public static readonly Color32[] Cave ={
            new(205, 205, 205, 255), // stone
            new(110, 200, 70, 255), // mossy
            new(245, 190, 70, 255), // karst
            new(90, 205, 250, 255), // ice
            new(240, 80, 50, 255) // volcanic
        };

        private static readonly Color32 Rock = new(58, 56, 60, 255);

        public static Color32 Air(CaveBiome biome){
            return Cave[(int)biome];
        }

        public static Color32 RockOf(CaveBiome biome){
            return biome == CaveBiome.Stone ? Rock : Color32.Lerp(Rock, Cave[(int)biome], 0.2f);
        }

        /// <summary>A voxel's colour in the cave-biome mode: open where it is <paramref name="carved" />, else rock.</summary>
        public static Color32 Of(CaveBiome biome, bool carved){
            return carved ? Air(biome) : RockOf(biome);
        }

        /// <summary>The legend of the mode.</summary>
        public const string Legend = "caves: grey stone, green mossy, amber karst, blue ice, red volcanic; the rock tinted where the biome is";
    }
}
