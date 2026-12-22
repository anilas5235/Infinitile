using System;
using Engine.Scripts.Data;
using Engine.Scripts.Utils;
using Engine.Scripts.WorldGen.Caves;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     The cave layer of the <see cref="BiomeTintMap" /> (WorldGen v2 §10.19, AD-117): the cave biomes of the drawn
    ///     chunks' 8³ cells, one byte per cell on the same chunk slots, and the water colour of each cave biome. The shader
    ///     (cave_water_tint in VoxelShaderCommon.hlsl) blends the 8 cells round a water vertex over the column's water
    ///     colour; stone keeps that colour, so the water of plain caves does not change, and the cave colour fades out where sky
    ///     light reaches the water (as the biome fog fades in, <see cref="Post.VoxelPostProcessHandler.SkyExposure" />), so the
    ///     water of the surface keeps its colour beside a steep bank too.
    /// </summary>
    internal sealed class CaveWaterTint : IDisposable{
        /// <summary>The water colours by <see cref="CaveBiome" /> (sRGB); alpha = how much of the surface water's colour they replace.</summary>
        public static readonly Color[] Colors ={
            new(0f, 0f, 0f, 0f),
            new Color32(56, 150, 118, 215), // mossy: green, full of life
            new Color32(76, 190, 200, 215), // karst: clear turquoise over pale rock
            new Color32(160, 215, 220, 215), // ice: pale glacier melt water
            new Color32(120, 205, 200, 215) // volcanic: milky turquoise
        };

        private const int WordsPerChunk = CaveBiomes.Cells / sizeof(uint);

        private readonly GraphicsBuffer _cells;
        private readonly bool[] _filled;
        private NativeArray<byte> _bytes = new(CaveBiomes.Cells, Allocator.Persistent);

        /// <summary>Bytes of the cell buffer.</summary>
        public long GpuBytes => (long)_filled.Length * CaveBiomes.Cells;

        /// <param name="slots">Chunk slots of the tint map.</param>
        public CaveWaterTint(int slots){
            _filled = new bool[slots];
            _cells = new GraphicsBuffer(GraphicsBuffer.Target.Structured, slots * WordsPerChunk, sizeof(uint)){ name = "VoxelCaveBiomes" };
            using NativeArray<uint> zero = new(slots * WordsPerChunk, Allocator.Temp);
            _cells.SetData(zero);
        }

        /// <summary>Writes the cells of the chunk on <paramref name="slot" />; nothing to write where both it and the slot are all stone.</summary>
        public void Write(int slot, in ChunkVoxelData data){
            if (!data.HasCaveBiomes && !_filled[slot]) return;
            _filled[slot] = data.HasCaveBiomes;
            for (int i = 0; i < CaveBiomes.Cells; i++) _bytes[i] = data.HasCaveBiomes ? data.CaveBiomeCells[i] : (byte)0;
            _cells.SetData(_bytes.Reinterpret<uint>(sizeof(byte)), 0, slot * WordsPerChunk, WordsPerChunk);
        }

        public void SetGlobals(){
            Shader.SetGlobalBuffer(VoxelRenderConstants.VoxelCaveBiomesNameID, _cells);
            Vector4[] colors = new Vector4[Colors.Length];
            for (int i = 0; i < colors.Length; i++) colors[i] = QualitySettings.activeColorSpace == ColorSpace.Linear ? Colors[i].linear : Colors[i];
            Shader.SetGlobalVectorArray(VoxelRenderConstants.VoxelCaveWaterNameID, colors);
        }

        /// <summary>The cave biome of the cell that holds a world block; stone where the chunk is not loaded.</summary>
        public delegate CaveBiome CellBiome(int3 block);

        /// <summary>
        ///     The same blend on the CPU, for the fog of a camera under water: the cave water round <paramref name="p" />, rgb
        ///     linear and weighted, alpha the weight.
        /// </summary>
        public static Color Blend(float3 p, CellBiome biomeAt){
            float3 q = p / CaveBiomes.Cell - .5f;
            int3 cell = (int3)math.floor(q);
            float3 t = q - cell;
            Color sum = default;
            for (int i = 0; i < 8; i++){
                int3 d = new(i & 1, (i >> 1) & 1, i >> 2);
                float3 w = math.select(1f - t, t, d == 1);
                Color c = Colors[(int)biomeAt((cell + d) * CaveBiomes.Cell)].linear;
                float weight = w.x * w.y * w.z * c.a;
                sum += new Color(c.r * weight, c.g * weight, c.b * weight, weight);
            }

            return sum;
        }

        public void Dispose(){
            Shader.SetGlobalVector(VoxelRenderConstants.VoxelBiomeTintParamsNameID, Vector4.zero); // no reads of the released buffer
            _cells.Dispose();
            if (_bytes.IsCreated) _bytes.Dispose();
        }
    }
}
