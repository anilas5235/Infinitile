using Unity.Mathematics;

namespace Engine.Scripts.World.Collision{
    /// <summary>The voxels a body moves through; a struct, so the mover also runs in Burst jobs.</summary>
    public interface IVoxelSource{
        /// <summary>The voxel of a cell with a Y inside the world; false when it is not loaded, which stops a body.</summary>
        bool TryGetVoxel(int3 position, out ushort id);
    }

    /// <summary>The voxels of the running world, for the main thread.</summary>
    public readonly struct WorldVoxelSource : IVoxelSource{
        private readonly VoxelWorld _world;

        public WorldVoxelSource(VoxelWorld world){
            _world = world;
        }

        public bool TryGetVoxel(int3 position, out ushort id){
            return _world.TryGetVoxel(position, out id);
        }
    }
}
