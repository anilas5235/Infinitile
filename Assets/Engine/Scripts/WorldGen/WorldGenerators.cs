namespace Engine.Scripts.WorldGen{
    /// <summary>
    ///     The world generators by name. A saved world keeps the name and the version of the generator that made it, so a name
    ///     never changes. <c>VoxelEngineProvider.ChunkDataScheduler</c> picks the generator by it.
    /// </summary>
    public static class WorldGenerators{
        /// <summary>The density generator of the WorldGen v2 spec.</summary>
        public const string Density = "density";

        /// <summary>
        ///     Version of the density generator's code. Raise it by one with every change of the code that makes other chunks from the
        ///     same seed and settings; changed settings, graphs, rules and templates show in
        ///     <see cref="Settings.WorldGenSettings.SettingsHash" />.
        /// </summary>
        public const int DensityVersion = 1;
    }
}
