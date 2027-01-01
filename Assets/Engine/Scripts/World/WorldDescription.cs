using Engine.Scripts.World.Saves;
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

        /// <summary>What was built in this world before, on the disk; null for a world that is not saved. Who opened it disposes it.</summary>
        public SavedChunks Saved{ get; set; }

        /// <summary>Why the world that was asked for cannot be built, for the player; null for one that can.</summary>
        public readonly string Refusal;

        public WorldDescription(int seed, string generator = WorldGenerators.Density, WorldGenSettings settings = null){
            Seed = seed;
            Generator = generator;
            Settings = settings;
        }

        private WorldDescription(string refusal){
            Generator = WorldGenerators.Density;
            Refusal = refusal;
        }

        /// <summary>
        ///     Stands for a world that could not be opened: the start fails with this sentence (<see cref="WorldFailure" />), where
        ///     another world in its place would look as if the player's own were lost.
        /// </summary>
        public static WorldDescription NotOpened(string why){
            return new WorldDescription(why);
        }
    }
}
