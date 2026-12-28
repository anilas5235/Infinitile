namespace Engine.Scripts.World{
    /// <summary>What <see cref="VoxelWorld.TrySampleColumn" /> says about one column of the world.</summary>
    public struct ColumnInfo{
        /// <summary>Index of the column's own biome, for <see cref="VoxelWorld.BiomeName" />; -1 when there is none.</summary>
        public int Biome;

        /// <summary>Index of the biome whose blocks lie on the ground. Near a border it can be the neighbour's.</summary>
        public int SurfaceBiome;

        /// <summary>Y of the highest block of earth or rock.</summary>
        public int Ground;

        /// <summary>The climate value in [−1, 1], as the noise graph has it.</summary>
        public float Temperature, Humidity, Continentalness, Erosion, Weirdness;

        /// <summary>The geological province, as <c>locate</c> names it; null when the graph has no geology.</summary>
        public string Province;
    }
}
