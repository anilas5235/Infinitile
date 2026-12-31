using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Jobs.Light;
using Engine.Scripts.Jobs.Meshing;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils.Provider;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen;
using Engine.Scripts.WorldGen.Settings;

namespace Engine.Scripts.Utils{
    /// <summary>
    ///     Factory/provider for core voxel engine subsystems (manager, schedulers, pool).
    ///     Supplies configured instances based on <see cref="VoxelEngineSettings" />.
    /// </summary>
    public class VoxelEngineProvider : Provider<VoxelEngineProvider>{
        /// <summary>
        ///     Global engine configuration (seed, world generation, chunk, renderer, scheduler settings).
        /// </summary>
        public VoxelEngineSettings Settings{ get; set; }

        /// <summary>
        ///     Allocates a new <see cref="ChunkManager" /> responsible for chunk data in memory.
        /// </summary>
        internal ChunkManager ChunkManager(){
            return new ChunkManager(Settings);
        }

        /// <summary>
        ///     Allocates a new <see cref="ChunkPool" /> that keeps track of the active chunks and partitions.
        /// </summary>
        internal ChunkPool ChunkPool(){
            return new ChunkPool(Settings);
        }

        /// <summary>
        ///     Creates the top-level <see cref="VoxelEngineScheduler" /> coordinating all sub-schedulers.
        /// </summary>
        internal VoxelEngineScheduler VoxelEngineScheduler(
            PartitionBuilder partitionBuilder,
            ChunkScheduler chunkScheduler,
            ChunkManager chunkManager,
            ChunkPool chunkPool,
            LightScheduler lightScheduler
        ){
            return new VoxelEngineScheduler(Settings, partitionBuilder, chunkScheduler, chunkManager, chunkPool,
                lightScheduler);
        }

        /// <summary>
        ///     Creates the <see cref="LightScheduler" /> for light jobs and incremental light edits.
        /// </summary>
        internal LightScheduler LightScheduler(ChunkManager chunkManager, VoxelRegistry voxelRegistry, VoxelWorld world){
            return new LightScheduler(Settings, chunkManager, voxelRegistry, world);
        }

        /// <summary>
        ///     Creates the data scheduler of the world <paramref name="description" /> describes. The one place that picks the
        ///     generator by its name. The settings' values are copied into the config, so the caller may destroy them afterwards.
        /// </summary>
        internal ChunkScheduler ChunkDataScheduler(
            ChunkManager chunkManager,
            GeneratorConfig generatorConfig,
            VoxelWorld world,
            WorldDescription description
        ){
            if (description.Generator != WorldGenerators.Density)
                throw new System.InvalidOperationException(
                    $"This world was made by the generator \"{description.Generator}\", which this version does not have.");

            WorldGenSettings worldGen = description.Settings;
            if (!worldGen)
                throw new System.InvalidOperationException(
                    $"{Settings.name}: a WorldGenSettings asset must be assigned (VoxelEngineSettings.WorldGen).");

            GeneratorConfig cfg = generatorConfig;
            // Burst mirror of the world-generation settings, owned by the config.
            cfg.WorldGen = worldGen.ToConfig(description.Seed, DataImporter.Instance.VoxelRegistry);
            return new ChunkScheduler(Settings, chunkManager, cfg, world, worldGen);
        }

        /// <summary>
        ///     Creates the <see cref="PartitionBuilder" /> of the mesh stage.
        /// </summary>
        internal PartitionBuilder PartitionBuilder(ChunkManager chunkManager, ChunkPool chunkPool, VoxelWorld world){
            return new PartitionBuilder(Settings, chunkManager, chunkPool, world);
        }
    }
}
