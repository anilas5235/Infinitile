using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Caves;
using NUnit.Framework;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The kernels and voxel shaders take their compile-time constants from VoxelGpuConstants.hlsl; the C# side
    ///     sizes buffers and dispatches with <see cref="VoxelRenderConstants" />. A value changed on one side only
    ///     builds and runs, but drops points or reads the wrong voxels.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class GpuConstantsTests{
        private const string IncludePath = "Assets/Engine/Shaders/Urp/VoxelGpuConstants.hlsl";

        private static readonly Dictionary<string, int> Expected = new(){
            ["POINTS_PER_PAGE"] = PointsPerPage,
            ["VERTICES_PER_QUAD"] = VerticesPerQuad,
            ["INDICES_PER_QUAD"] = IndicesPerQuad,
            ["PARTITION_SIZE"] = VoxelConstants.PartitionWidth,
            ["PARTITIONS_PER_CHUNK"] = VoxelConstants.PartitionsPerChunk,
            ["CHUNK_INDEX_SHIFT_X"] = ChunkIndexShiftX,
            ["CHUNK_INDEX_SHIFT_Z"] = ChunkIndexShiftZ,
            ["COMP_PAGE_SHIFT"] = CompPageShift,
            ["COMP_PAGE_MASK"] = CompPageMask,
            ["MESH_LAYER_SOLID"] = MeshLayerSolid,
            ["MESH_LAYER_TRANSPARENT"] = MeshLayerTransparent,
            ["VOLUME_FOG_SLOT_MASK"] = VolumeFogSlotMask,
            ["PREP_CHUNKS"] = PrepChunks,
            ["BOX_SIZE"] = PrepBoxSize,
            ["PREP_BOX_THREADS"] = PrepBoxThreads,
            ["BUILD_POINTS_THREADS"] = BuildPointsThreads,
            ["COPY_INTERVALS_THREADS"] = CopyIntervalsThreads,
            ["COPY_POINTS_THREADS"] = CopyPointsThreads,
            ["CULL_THREADS"] = CullThreads,
            ["RANDOM_ROTATION_BIT"] = RandomRotationBit,
            ["WIND_NONE"] = WindNone,
            ["WIND_STANDING"] = WindStanding,
            ["WIND_IN_WATER"] = WindInWater,
            ["WIND_HANGING"] = WindHanging,
            ["WIND_EXTRA_SHIFT"] = WindExtraShift,
            ["WIND_STACK_SHIFT"] = WindStackShift,
            ["WIND_PIECES_MAX"] = WindPiecesMax,
            ["QUAD_GLOW_MASK"] = QuadGlowMask,
            ["QUAD_EMISSION_SHIFT"] = QuadEmissionShift,
            ["QUAD_FLAG_NO_AO"] = QuadFlagNoAo,
            ["QUAD_FLAG_INSET"] = QuadFlagInset,
            ["RENDER_LAYER_COUNT"] = RenderLayerCount,
            ["FACE_DIRECTION_COUNT"] = FaceDirectionCount,
            ["FACE_DIRECTION_OTHER"] = FaceDirectionOther,
            ["CAVE_CELL_SIZE"] = CaveBiomes.Cell,
            ["CAVE_CELLS_XZ"] = CaveBiomes.CellsXZ,
            ["CAVE_CELLS_XZ_SHIFT"] = math.tzcnt(CaveBiomes.CellsXZ),
            ["CAVE_CELLS_Y"] = CaveBiomes.CellsY,
            ["CAVE_CHUNK_WORDS"] = CaveBiomes.Cells / 4,
            ["CAVE_BIOME_COUNT"] = CaveBiomes.Count
        };

        private static Dictionary<string, int> ParseDefines(){
            Dictionary<string, int> defines = new();
            Regex define = new(@"^\s*#define\s+(\w+)\s+(\d+)u?\b");
            foreach (string line in File.ReadAllLines(IncludePath)){
                Match m = define.Match(line);
                if (m.Success) defines.Add(m.Groups[1].Value, int.Parse(m.Groups[2].Value));
            }

            return defines;
        }

        [Test]
        public void HlslDefines_MatchTheCSharpConstants(){
            Dictionary<string, int> defines = ParseDefines();
            CollectionAssert.AreEquivalent(Expected.Keys, defines.Keys,
                "every value define in the include needs its C# counterpart here, and the other way round");
            foreach ((string name, int value) in Expected) Assert.AreEqual(value, defines[name], name);
        }

        [Test]
        public void LiquidSurfaceDrop_MatchesTheShader(){
            // The vertex shader lowers a liquid's top; the camera's under-water check (VoxelPostProcessHandler) must
            // use the same surface
            Match m = Regex.Match(File.ReadAllText("Assets/Engine/Shaders/Urp/Shaders/VoxelShaderCommon.hlsl"),
                @"static const float LIQUID_SURFACE_DROP = ([\d.]+)f;");
            Assert.IsTrue(m.Success, "LIQUID_SURFACE_DROP not found");
            Assert.AreEqual(LiquidSurfaceDrop, float.Parse(m.Groups[1].Value,
                System.Globalization.CultureInfo.InvariantCulture), 1e-6f);
            m = Regex.Match(File.ReadAllText("Assets/Engine/Shaders/Urp/Shaders/VoxelShaderCommon.hlsl"),
                @"static const float LIQUID_STEP_OFFSET = ([\d.]+)f;");
            Assert.IsTrue(m.Success, "LIQUID_STEP_OFFSET not found");
            Assert.AreEqual(LiquidStepOffset, float.Parse(m.Groups[1].Value,
                System.Globalization.CultureInfo.InvariantCulture), 1e-6f);
        }

        [Test]
        public void PlantOffsets_MatchTheShader(){
            // The point builder shifts random-offset plants by up to these; the page bounds grow by the C# values
            string shader = File.ReadAllText("Assets/Engine/Shaders/Urp/ComputeShaders/PointBuilder.compute");
            foreach ((string name, float value) in new[]{
                         ("PLANT_OFFSET_MAX", PlantOffsetMax), ("PLANT_OFFSET_DOWN_MAX", PlantOffsetDownMax)
                     }){
                Match m = Regex.Match(shader, $@"static const float {name} = ([\d.]+)f;");
                Assert.IsTrue(m.Success, $"{name} not found");
                Assert.AreEqual(value, float.Parse(m.Groups[1].Value,
                    System.Globalization.CultureInfo.InvariantCulture), 1e-6f, name);
            }

            Match mode = Regex.Match(shader, @"#define RANDOM_OFFSET_SIDEWAYS_AND_DOWN (\d+)u");
            Assert.IsTrue(mode.Success, "RANDOM_OFFSET_SIDEWAYS_AND_DOWN not found");
            Assert.AreEqual((int)VoxelRandomOffset.SidewaysAndDown, int.Parse(mode.Groups[1].Value));
        }

        [Test]
        public void ChunkIndexShifts_MatchTheChunkLayout(){
            Assert.AreEqual(ChunkHeight, 1 << ChunkIndexShiftZ);
            Assert.AreEqual(ChunkDepth * ChunkHeight, 1 << ChunkIndexShiftX);

            foreach (int3 pos in new[]{ new int3(ChunkWidth - 1, 77, 5), new int3(ChunkWidth - 1, ChunkHeight - 1, ChunkDepth - 1), new int3(3, 300, 17) }){
                int shifted = (pos.x << ChunkIndexShiftX) + (pos.z << ChunkIndexShiftZ) + pos.y;
                Assert.AreEqual(ChunkSize.Flatten(pos), shifted, $"the kernels index like Chunk.GetIndex at {pos}");
            }
        }

        /// <summary>Chunks 512 high, x · 32 · 512 + z · 512 + y (the HLSL values are checked against these above).</summary>
        [Test]
        public void ChunkIndexShifts_Are14And9(){
            Assert.AreEqual(512, ChunkHeight);
            Assert.AreEqual(14, ChunkIndexShiftX);
            Assert.AreEqual(9, ChunkIndexShiftZ);
        }

        [Test]
        public void DispatchSizes_CoverTheirWork(){
            Assert.AreEqual(IntervalPages.PageSize - 1, CompPageMask);
            // BuildPoints runs one thread per partition voxel and dispatches whole groups
            Assert.AreEqual(0, PartitionWidth % BuildPointsThreads);
            Assert.AreEqual(0, PartitionHeight % BuildPointsThreads);
            Assert.AreEqual(0, PartitionDepth % BuildPointsThreads);
            // CopyPoints runs one group per page, one thread per point
            Assert.AreEqual(PointsPerPage, CopyPointsThreads);
        }
    }
}
