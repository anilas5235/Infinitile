using System;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Collections;

namespace Engine.Scripts.WorldGen.Flora{
    /// <summary>The per-id table of <see cref="Settings.WorldGenConfig.PlantGround" />, from the voxel assets.</summary>
    public static class PlantGroundTable{
        /// <summary>
        ///     The plant ground of ids 0 … <paramref name="count" /> − 1 (<see cref="Voxel.PlantGround" />); an id without a
        ///     voxel is none.
        /// </summary>
        public static NativeArray<byte> Create(int count, Func<int, Voxel> voxelOf, Allocator allocator){
            NativeArray<byte> table = new(Math.Max(1, count), allocator);
            for (int id = 1; id < count; id++){
                Voxel v = voxelOf(id);
                table[id] = (byte)(v ? v.PlantGround : VoxelPlantGround.None);
            }

            return table;
        }
    }
}
