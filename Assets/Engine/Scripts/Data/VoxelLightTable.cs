using System;
using Unity.Collections;

namespace Engine.Scripts.Data{
    /// <summary>
    ///     Light properties per voxel id for the light jobs: attenuation (the light lost per step into the voxel, at least 1; 0 = clear, which lets sky light fall through whole; 0–15,
    ///     15 = opaque) and emission (block light packed like <see cref="VoxelLight" />, sky 0). Built by the
    ///     voxel registry; tests and benchmarks build their own.
    /// </summary>
    public struct VoxelLightTable : IDisposable{
        [ReadOnly] public NativeArray<byte> Attenuation;
        [ReadOnly] public NativeArray<ushort> Emission;

        /// <summary>
        ///     Sky fall rate per attenuation value, one nibble each (attenuation a in bits 4a…4a+3; 0 or 1 = none). Sky light
        ///     falling straight down into a voxel with rate r &gt; 1 loses its attenuation only at every r-th height, so it
        ///     fades r times slower downward while every other step keeps the full loss. Voxels that share an attenuation
        ///     share its rate.
        /// </summary>
        public ulong SkyFallRates;

        public VoxelLightTable(int voxelCount, Allocator allocator){
            Attenuation = new NativeArray<byte>(voxelCount, allocator);
            Emission = new NativeArray<ushort>(voxelCount, allocator);
            SkyFallRates = 0;
        }

        public bool IsCreated => Attenuation.IsCreated;

        public int Count => Attenuation.Length;

        public void Set(int voxelId, byte attenuation, ushort emission){
            Attenuation[voxelId] = attenuation;
            Emission[voxelId] = emission;
        }

        /// <summary>Sets the sky fall rate (0–15) of one attenuation value (1–14).</summary>
        public void SetSkyFallRate(int attenuation, int rate){
            int shift = 4 * attenuation;
            SkyFallRates = (SkyFallRates & ~(0xFUL << shift)) | ((ulong)(rate & 0xF) << shift);
        }

        /// <summary>The sky fall rate of one attenuation value in <paramref name="rates" />.</summary>
        public static int SkyFallRate(ulong rates, int attenuation){
            return (int)((rates >> (4 * attenuation)) & 0xFUL);
        }

        public void Dispose(){
            if (Attenuation.IsCreated) Attenuation.Dispose();
            if (Emission.IsCreated) Emission.Dispose();
        }
    }
}
