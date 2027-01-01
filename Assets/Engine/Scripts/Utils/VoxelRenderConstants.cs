using Engine.Scripts.VoxelConfig.Data.Mesh;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Utils{
    /// <summary>
    ///     Constants for GPU-based voxel rendering pipeline.
    /// </summary>
    public static class VoxelRenderConstants{
        public const int MaxPointsPerPartition = PartitionWidth * PartitionHeight * PartitionDepth * 3;
        public const int RenderBufferSize = PointsPerPage * PagesPerBuffer;
        public const int PointsPerPage = 256;
        public const int PagesPerBuffer = 1024;

        /// <summary>
        ///     Corner vertices of a point's quad (VERTICES_PER_QUAD in VoxelGpuConstants.hlsl). The voxel layers draw
        ///     indexed through one shared index buffer, so the vertex shader runs once per corner.
        /// </summary>
        public const int VerticesPerQuad = 4;

        /// <summary>Indices of a point's quad, two triangles (INDICES_PER_QUAD in VoxelGpuConstants.hlsl).</summary>
        public const int IndicesPerQuad = 6;

        /// <summary>
        ///     How far the surface of a liquid sits below the top of its top block, in blocks (LIQUID_SURFACE_DROP in
        ///     VoxelShaderCommon.hlsl), so a full lake does not fill its top block.
        /// </summary>
        public const float LiquidSurfaceDrop = 0.1f;

        /// <summary>
        ///     How far the side of a liquid step stands in front of its block, in blocks (LIQUID_STEP_OFFSET in
        ///     VoxelShaderCommon.hlsl). It also hangs <see cref="LiquidSurfaceDrop" /> below its block.
        /// </summary>
        public const float LiquidStepOffset = 0.002f;

        /// <summary>
        ///     Largest sideways shift, in blocks along x and along z, of a voxel with a
        ///     <see cref="VoxelConfig.Data.Voxel.Voxel.randomOffset" /> (PLANT_OFFSET_MAX in PointBuilder.compute). The
        ///     page bounds grow by it, so a shifted plant on a partition's edge is not culled.
        /// </summary>
        public const float PlantOffsetMax = 1f / 6f;

        /// <summary>
        ///     Largest downward shift, in blocks, of a voxel with
        ///     <see cref="VoxelConfig.Data.Voxel.VoxelRandomOffset.SidewaysAndDown" /> (PLANT_OFFSET_DOWN_MAX in
        ///     PointBuilder.compute); the page bounds reach this much lower.
        /// </summary>
        public const float PlantOffsetDownMax = 0.2f;

        /// <summary>
        ///     Largest shift by the wind, in blocks along x and along z, of a corner of a plant that sways
        ///     (<see cref="Render.VoxelWind" />; the shader's waves stay below it, <c>PlantWindTests</c>). The page bounds of the
        ///     plants grow by it.
        /// </summary>
        public const float PlantSwayMax = 0.26f;

        /// <summary>
        ///     Largest shift by the wind, in blocks along x and along z, of a corner of a leaf block
        ///     (<see cref="Render.VoxelWind" />, <c>LeafWindTests</c>). Every page box has more room than that at its sides
        ///     (<see cref="PlantOffsetMax" />), so nothing grows by it.
        /// </summary>
        public const float LeafSwayMax = 0.035f;

        #region Mirrored in Shaders/Urp/VoxelGpuConstants.hlsl (GpuConstantsTests compares them)

        /// <summary>
        ///     Flat chunk index x * ChunkDepth * ChunkHeight + z * ChunkHeight + y, as shifts (32 × 512 × 32: 14 and 9,
        ///     the largest index 524,287).
        /// </summary>
        internal const int ChunkIndexShiftX = 14;

        /// <inheritdoc cref="ChunkIndexShiftX" />
        internal const int ChunkIndexShiftZ = 9;

        // Compile-time check: the shifts must match the chunk size (a constant 256 does not convert to byte).
        private const byte AssertShiftsMatchChunkSize =
            1 << ChunkIndexShiftZ == ChunkHeight && 1 << ChunkIndexShiftX == ChunkDepth * ChunkHeight ? 0 : 256;

        /// <summary>Elements per interval store page as a shift (<see cref="Render.IntervalPages.PageSize" />).</summary>
        internal const int CompPageShift = 9;

        internal const int CompPageMask = (1 << CompPageShift) - 1;

        internal const int MeshLayerSolid = (int)MeshLayer.Solid;

        internal const int MeshLayerTransparent = (int)MeshLayer.Transparent;

        /// <summary>
        ///     The render layers of a partition's points: the three mesh layers (solid 0, transparent 1, foliage 2) and
        ///     the transparent layer's cut-out points (leaves) in a layer of their own, 3, so the blended passes of the
        ///     transparent material never walk them.
        /// </summary>
        internal const int RenderLayerCount = 4;

        /// <summary>The render layer of the solid points (see <see cref="RenderLayerCount" />).</summary>
        internal const int RenderLayerSolid = 0;

        /// <summary>The render layer of the cut-out points (see <see cref="RenderLayerCount" />).</summary>
        internal const int RenderLayerCutout = 3;

        /// <summary>
        ///     Face directions the solid points are grouped by in their render pages: +x, -x, +y, -y, +z, -z on an
        ///     axis plane, and <see cref="FaceDirectionOther" /> (see <see cref="Render.FaceDirections" />).
        /// </summary>
        internal const int FaceDirectionCount = 7;

        /// <summary>The face direction of a quad that does not lie on an axis plane.</summary>
        internal const int FaceDirectionOther = 6;

        /// <summary>
        ///     The groups the points of a partition are sorted by in their render pages: the solid points by face direction (0 to
        ///     <see cref="FaceDirectionOther" />), the cut-out points (leaves) in this one and <see cref="PointGroupLeafInner" />.
        /// </summary>
        internal const int PointGroupLeaf = FaceDirectionCount;

        /// <summary>The faces between two leaf blocks of one partition, which far leaves are drawn without.</summary>
        internal const int PointGroupLeafInner = 8;

        /// <summary>All point groups (see <see cref="PointGroupLeaf" />).</summary>
        internal const int PointGroupCount = 9;

        /// <summary>
        ///     Volume fog slots fit in 6 bits of a point; the two bits above them flag alpha cut-out and the top
        ///     layer of a liquid (VoxelCommon.hlsl). The registry hands out slots 1 to this value.
        /// </summary>
        internal const int VolumeFogSlotMask = 63;

        /// <summary>Chunks of a partition build: the partition's chunk and its eight neighbours.</summary>
        internal const int PrepChunks = 9;

        /// <summary>
        ///     Voxels per axis of the box BuildPrepBox decompresses: the partition plus a 1-voxel border, all that
        ///     BuildPoints reads. Partitions are cubes.
        /// </summary>
        internal const int PrepBoxSize = PartitionWidth + 2;

        /// <summary>Threads per group of BuildPrepBox, one box column per thread.</summary>
        internal const int PrepBoxThreads = 64;

        /// <summary>Threads per group and axis of BuildPoints; a partition is dispatched as a cube of groups.</summary>
        internal const int BuildPointsThreads = 4;

        internal const int CopyIntervalsThreads = 64;

        /// <summary>Threads per group of CopyPoints: one group per page and mesh layer, one thread per point.</summary>
        internal const int CopyPointsThreads = PointsPerPage;

        internal const int CullThreads = 128;

        /// <summary>
        ///     Bit of the GPU voxel definition's random-offset word: the always-drawn quads turn by a quarter turn picked
        ///     per column (bits 0-1 hold the <see cref="VoxelConfig.Data.Voxel.VoxelRandomOffset" />).
        /// </summary>
        internal const int RandomRotationBit = 4;

        /// <summary>
        ///     How a plant moves in the wind (<see cref="Render.PlantWindKind" />): the lowest two bits of the GPU voxel
        ///     definition's wind word, and two bits of a plant's points.
        /// </summary>
        internal const int WindNone = 0, WindStanding = 1, WindInWater = 2, WindHanging = 3;

        /// <summary>
        ///     First bit of the blocks between a plant's cell and its free end that the definition alone knows (3 bits): a plant
        ///     of one voxel drawn two blocks high has one.
        /// </summary>
        internal const int WindExtraShift = 2;

        /// <summary>First bit of the number that the pieces of a stacked plant share; 0 = a plant of one voxel.</summary>
        internal const int WindStackShift = 5;

        /// <summary>
        ///     Pieces of a stacked plant counted to its hold and to its free end, at most (3 bits each in a point). An edit
        ///     changes the points of the pieces up to this far away.
        /// </summary>
        internal const int WindPiecesMax = 7;

        /// <summary>Glow bits of a quad's flags word (<see cref="QuadFlags.GlowMask" />).</summary>
        internal const int QuadGlowMask = (int)QuadFlags.GlowMask;

        /// <summary>First bit of a quad's least block light (<see cref="QuadFlags.EmissionShift" />).</summary>
        internal const int QuadEmissionShift = QuadFlags.EmissionShift;

        /// <summary>A quad's no-ambient-occlusion bit (<see cref="QuadFlags.NoAo" />).</summary>
        internal const int QuadFlagNoAo = (int)QuadFlags.NoAo;

        /// <summary>A quad's inset bit (<see cref="QuadFlags.Inset" />).</summary>
        internal const int QuadFlagInset = (int)QuadFlags.Inset;

        #endregion

        public static readonly int TexturesNameID = Shader.PropertyToID("_Textures");
        public static readonly int QuadBufferNameID = Shader.PropertyToID("_Quad_buffer");

        public static readonly int VoxelRenderDefNameID = Shader.PropertyToID("_VoxelRenderDefs");
        public static readonly int VoxelRenderDefCountNameID = Shader.PropertyToID("_VoxelRenderDefsCount");

        public static readonly int VoxelQuadTexPairNameID = Shader.PropertyToID("_VoxelQuadTexPairs");
        public static readonly int VoxelQuadTexPairCountNameID = Shader.PropertyToID("_VoxelQuadTexPairsCount");

        public static readonly int PreparedBoxNameID = Shader.PropertyToID("_PreparedBox");
        public static readonly int PreparedBoxOutNameID = Shader.PropertyToID("_PreparedBoxOut");
        public static readonly int BoxOriginYNameID = Shader.PropertyToID("_BoxOriginY");

        public static readonly int MetadataNameID = Shader.PropertyToID("_Metadata");

        public static readonly int CompChunkNameID = Shader.PropertyToID("_CompChunk");
        public static readonly int CompPagesNameID = Shader.PropertyToID("_CompPages");
        public static readonly int CopySourceNameID = Shader.PropertyToID("_CopySource");
        public static readonly int CopyTargetNameID = Shader.PropertyToID("_CopyTarget");
        public static readonly int CopyCountNameID = Shader.PropertyToID("_CopyCount");
        public static readonly int CopyStrideNameID = Shader.PropertyToID("_CopyStride");

        public static readonly int SolidPointsOutNameID = Shader.PropertyToID("_SolidPointsOut");
        public static readonly int TransparentPointsOutNameID = Shader.PropertyToID("_TransparentPointsOut");
        public static readonly int FoliagePointsOutNameID = Shader.PropertyToID("_FoliagePointsOut");
        public static readonly int CutoutPointsOutNameID = Shader.PropertyToID("_CutoutPointsOut");
        public static readonly int PartitionIndexNameID = Shader.PropertyToID("_PartitionIndex");
        public static readonly int PointCapacityNameID = Shader.PropertyToID("_PointCapacity");

        // Lighting globals of the voxel shaders
        public static readonly int VoxelSkyBrightnessNameID = Shader.PropertyToID("_VoxelSkyBrightness");
        public static readonly int VoxelSkyTintNameID = Shader.PropertyToID("_VoxelSkyTint");
        public static readonly int VoxelAmbientNameID = Shader.PropertyToID("_VoxelAmbient");

        // Sky and horizon fog globals (VoxelSky.shader, VoxelShaderCommon.hlsl)
        public static readonly int VoxelHorizonColorNameID = Shader.PropertyToID("_VoxelHorizonColor");
        public static readonly int VoxelZenithColorNameID = Shader.PropertyToID("_VoxelZenithColor");
        public static readonly int VoxelFogParamsNameID = Shader.PropertyToID("_VoxelFogParams");
        public static readonly int VoxelFogCurveNameID = Shader.PropertyToID("_VoxelFogCurve");
        public static readonly int VoxelSunDirectionNameID = Shader.PropertyToID("_VoxelSunDirection");
        public static readonly int VoxelFaceShadeStrengthNameID = Shader.PropertyToID("_VoxelFaceShadeStrength");

        // Wind (VoxelWind, VoxelWind.hlsl)
        public static readonly int VoxelWindNameID = Shader.PropertyToID("_VoxelWind");
        public static readonly int VoxelWindRuleNameID = Shader.PropertyToID("_VoxelWindRule");
        public static readonly int VoxelWindPhaseNameID = Shader.PropertyToID("_VoxelWindPhase");
        public static readonly int VoxelWindWaterPhaseNameID = Shader.PropertyToID("_VoxelWindWaterPhase");

        /// <summary>Global Vectors: from where on parts of the picture get simpler (Render.DetailLimits, VoxelDetail.hlsl).</summary>
        public static readonly int VoxelDetailNameID = Shader.PropertyToID("_VoxelDetail");

        public static readonly int VoxelDetailFadeNameID = Shader.PropertyToID("_VoxelDetailFade");

        /// <summary>Global Vector: how leaves far away are drawn (Render.FarLeaves, VoxelWind.hlsl).</summary>
        public static readonly int VoxelFarLeavesNameID = Shader.PropertyToID("_VoxelFarLeaves");

        // Caustics on faces under water (VoxelCaustics, VoxelShaderCommon.hlsl)
        public static readonly int VoxelCausticsTexNameID = Shader.PropertyToID("_VoxelCausticsTex");
        public static readonly int VoxelCausticsParamsNameID = Shader.PropertyToID("_VoxelCausticsParams");
        public static readonly int VoxelCausticsShapeNameID = Shader.PropertyToID("_VoxelCausticsShape");

        // Surface look of the liquids by volume slot (VoxelRegistry, TransparentVoxel.shader)
        public static readonly int VoxelVolumeFogNameID = Shader.PropertyToID("_VoxelVolumeFog");

        // Biome water, grass and plant colours around the player (BiomeTintMap, VoxelShaderCommon.hlsl, DEC-122);
        // params x = 1 / map size in blocks, y = map size in blocks, z = map size in chunks (0 = no cave layer)
        public static readonly int VoxelBiomeTintNameID = Shader.PropertyToID("_VoxelBiomeTint");
        public static readonly int VoxelBiomeTintParamsNameID = Shader.PropertyToID("_VoxelBiomeTintParams");

        // The map's cave layer (CaveWaterTint): the cave biome of every 8³ cell by chunk slot, and each one's water colour
        public static readonly int VoxelCaveBiomesNameID = Shader.PropertyToID("_VoxelCaveBiomes");
        public static readonly int VoxelCaveWaterNameID = Shader.PropertyToID("_VoxelCaveWater");

        // Biome tint word per texture index of a layer's array (VoxelRegistry, set per material) and the side masks
        public static readonly int VoxelTexTintNameID = Shader.PropertyToID("_VoxelTexTint");
        public static readonly int VoxelTintMasksNameID = Shader.PropertyToID("_VoxelTintMasks");

        // Texture lookup of the voxel shaders (VoxelRegistry.SetTextureFilter): x = 1 sharp texels, y = texels per tile
        public static readonly int VoxelTexFilterNameID = Shader.PropertyToID("_VoxelTexFilter");

        // Sky material properties the horizon fog copies, so fogged terrain matches the sky behind it
        public static readonly int SkyHorizonColorNameID = Shader.PropertyToID("_HorizonColor");
        public static readonly int SkyZenithColorNameID = Shader.PropertyToID("_ZenithColor");
        public static readonly int SkyGradientPowerNameID = Shader.PropertyToID("_GradientPower");

        // Further keys of the sky material (VoxelSky.shader) that SkyPalette blends by the sun's height
        public static readonly int SkyDuskHorizonColorNameID = Shader.PropertyToID("_DuskHorizonColor");
        public static readonly int SkyDuskZenithColorNameID = Shader.PropertyToID("_DuskZenithColor");
        public static readonly int SkyNightHorizonColorNameID = Shader.PropertyToID("_NightHorizonColor");
        public static readonly int SkyNightZenithColorNameID = Shader.PropertyToID("_NightZenithColor");
        public static readonly int SkyGlowColorNameID = Shader.PropertyToID("_GlowColor");
        public static readonly int SkyGlowStrengthNameID = Shader.PropertyToID("_GlowStrength");
        public static readonly int SkyStarDensityNameID = Shader.PropertyToID("_StarDensity");
        public static readonly int SkySunSizeNameID = Shader.PropertyToID("_SunSize");
        public static readonly int SkyMoonSizeNameID = Shader.PropertyToID("_MoonSize");
        public static readonly int SkySunHaloNameID = Shader.PropertyToID("_SunHalo");
        public static readonly int SkyMoonHaloNameID = Shader.PropertyToID("_MoonHalo");
        public static readonly int SkyCloudDayColorNameID = Shader.PropertyToID("_CloudDayColor");
        public static readonly int SkyCloudDuskColorNameID = Shader.PropertyToID("_CloudDuskColor");
        public static readonly int SkyCloudNightColorNameID = Shader.PropertyToID("_CloudNightColor");

        // Sky globals of VoxelSky.hlsl and VoxelClouds.shader, set per frame from the blended keys
        public static readonly int VoxelSkyGlowColorNameID = Shader.PropertyToID("_VoxelSkyGlowColor");
        public static readonly int VoxelSkyParamsNameID = Shader.PropertyToID("_VoxelSkyParams");
        public static readonly int VoxelSkyBodiesNameID = Shader.PropertyToID("_VoxelSkyBodies");
        public static readonly int VoxelSkyRotationNameID = Shader.PropertyToID("_VoxelSkyRotation");
        public static readonly int VoxelCloudColorNameID = Shader.PropertyToID("_VoxelCloudColor");
        public static readonly int VoxelCloudMapNameID = Shader.PropertyToID("_VoxelCloudMap");

        public static readonly int SolidPointsInNameID = Shader.PropertyToID("_SolidPointsIn");
        public static readonly int SolidPointsCopyOutNameID = Shader.PropertyToID("_SolidPointsCopyOut");
        public static readonly int SolidPagesNameID = Shader.PropertyToID("_SolidPages");

        public static readonly int TransparentPointsInNameID = Shader.PropertyToID("_TransparentPointsIn");
        public static readonly int TransparentPointsCopyOutNameID = Shader.PropertyToID("_TransparentPointsCopyOut");
        public static readonly int TransparentPagesNameID = Shader.PropertyToID("_TransparentPages");

        public static readonly int FoliagePointsInNameID = Shader.PropertyToID("_FoliagePointsIn");
        public static readonly int FoliagePointsCopyOutNameID = Shader.PropertyToID("_FoliagePointsCopyOut");
        public static readonly int FoliagePagesNameID = Shader.PropertyToID("_FoliagePages");
        public static readonly int CutoutPointsInNameID = Shader.PropertyToID("_CutoutPointsIn");
        public static readonly int CutoutPointsCopyOutNameID = Shader.PropertyToID("_CutoutPointsCopyOut");
        public static readonly int CutoutPagesNameID = Shader.PropertyToID("_CutoutPages");
        public static readonly int PointGroupCountsOutNameID = Shader.PropertyToID("_PointGroupCountsOut");
        public static readonly int PointGroupCursorsNameID = Shader.PropertyToID("_PointGroupCursors");
        public static readonly int SortSolidByFaceNameID = Shader.PropertyToID("_SortSolidByFace");
        public static readonly int SortLeavesInnerLastNameID = Shader.PropertyToID("_SortLeavesInnerLast");

        public static readonly int PageCountsNameID = Shader.PropertyToID("_PageCounts");
        public static readonly int CountsPerPageNameID = Shader.PropertyToID("_CountsPerPage");

        public static readonly int PointDataNameID = Shader.PropertyToID("_PointData");
        public static readonly int ArgsBufferNameID = Shader.PropertyToID("_ArgsBuffer");
        public static readonly int PointsPerPageNameID = Shader.PropertyToID("_PointsPerPage");
        public static readonly int PagesPerBufferNameID = Shader.PropertyToID("_PagesPerBuffer");

        // GPU culling (PageCulling.compute and the vertex pulling in VoxelShaderCommon.hlsl)
        public static readonly int PageBoundsNameID = Shader.PropertyToID("_PageBounds");
        public static readonly int VisiblePagesNameID = Shader.PropertyToID("_VisiblePages");
        public static readonly int FrustumPlanesNameID = Shader.PropertyToID("_FrustumPlanes");
        public static readonly int ShadowExtrusionNameID = Shader.PropertyToID("_ShadowExtrusion");
        public static readonly int CullingEnabledNameID = Shader.PropertyToID("_CullingEnabled");
        public static readonly int CameraPositionNameID = Shader.PropertyToID("_CameraPosition");
        public static readonly int MaxDistanceSqNameID = Shader.PropertyToID("_MaxDistanceSq");
        public static readonly int CullBackFacesNameID = Shader.PropertyToID("_CullBackFaces");
        public static readonly int FacingViewpointNameID = Shader.PropertyToID("_FacingViewpoint");
        public static readonly int FoldedLeavesSqNameID = Shader.PropertyToID("_FoldedLeavesSq");
        public static readonly int ReachedPartitionsNameID = Shader.PropertyToID("_ReachedPartitions");
        public static readonly int ReachedWindowNameID = Shader.PropertyToID("_ReachedWindow");
    }
}
