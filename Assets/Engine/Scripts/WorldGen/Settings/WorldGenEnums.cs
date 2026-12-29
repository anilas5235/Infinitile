namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>How the blocks of two biomes meet. The numbers stand in the settings asset.</summary>
    public enum BlendMethod : byte{
        /// <summary>A hard border.</summary>
        None = 0,

        /// <summary>A spatial kernel over the biome map mixes the blocks of the biomes around a column.</summary>
        DistanceBlend = 1
    }
}
