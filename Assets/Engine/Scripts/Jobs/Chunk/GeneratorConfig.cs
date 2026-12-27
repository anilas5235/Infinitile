using System;
using Engine.Scripts.Data;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;

namespace Engine.Scripts.Jobs.Chunk{
    /// <summary>
    ///     Holds the voxel IDs and the world-generation parameters used by chunk generation jobs to create
    ///     terrain and vegetation. The seed and the water level live in <see cref="WorldGen" />.
    /// </summary>
    public struct GeneratorConfig : IDisposable{
        /// <summary>
        ///     A view of <c>VoxelRegistry.VoxelMap</c>. The registry owns and disposes it; the config never does.
        /// </summary>
        [NativeDisableParallelForRestriction] public NativeHashMap<FixedString32Bytes, Voxel.VoxelDef> Voxels;

        /// <summary>
        ///     World-generation parameters. Built by <c>WorldGenSettings.ToConfig</c>
        ///     for this config (see <c>VoxelEngineProvider.ChunkDataScheduler</c>) and released by
        ///     <see cref="Dispose" />, which the <c>ChunkScheduler</c> calls when it is disposed. Must be created
        ///     whenever the config is handed to a job, because the job safety system rejects unconstructed nested
        ///     containers.
        /// </summary>
        public WorldGenConfig WorldGen;

        /// <summary>
        ///     What each voxel means for the view (<c>VoxelRegistry.ViewTable</c>, which owns it). Without it the chunks get
        ///     no links and hide nothing.
        /// </summary>
        internal VoxelViewTable View;

        /// <summary>Releases the world-gen config. <see cref="Voxels" /> and <see cref="View" /> belong to their registry.</summary>
        public void Dispose(){
            WorldGen.Dispose();
        }
    }
}
