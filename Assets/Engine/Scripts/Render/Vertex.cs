using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Mathematics;

namespace Engine.Scripts.Render{
    [BurstCompile]
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    /// <summary>One point of the point buffers, as <c>PointData</c> in VoxelCommon.hlsl (32 bytes).</summary>
    public struct Vertex{
        public float3 Position;
        private uint4 PackedData;
        private uint Ao; // the four corners' ambient occlusion, u8 each
    }
}
