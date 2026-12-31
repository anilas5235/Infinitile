using Engine.Scripts.WorldGen;
using Engine.Scripts.WorldGen.Settings;

namespace Engine.Scripts.World{
    /// <summary>
    ///     What a world is generated from. Every build of the generation config reads it, so nothing else decides about the seed,
    ///     the generator or its settings (<see cref="VoxelWorld.Description" />).
    /// </summary>
    public sealed class WorldDescription{
        public readonly int Seed;

        /// <summary>Which generator makes the world, a name of <see cref="WorldGenerators" />.</summary>
        public readonly string Generator;

        /// <summary>
        ///     The generator's settings; null in a request: those of the engine settings. It is the asset itself, not a copy: who
        ///     keeps its hash takes it when the world starts, as somebody may change the asset in the Editor while the world runs.
        /// </summary>
        public readonly WorldGenSettings Settings;

        public WorldDescription(int seed, string generator = WorldGenerators.Density, WorldGenSettings settings = null){
            Seed = seed;
            Generator = generator;
            Settings = settings;
        }
    }
}
