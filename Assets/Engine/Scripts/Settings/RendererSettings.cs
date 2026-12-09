using System;
using Engine.Scripts.VoxelConfig.Registry;
using UnityEngine;
using UnityEngine.Rendering;

namespace Engine.Scripts.Settings{
    /// <summary>
    ///     Renderer configuration options used to control chunk materials, compute shaders, and shadow casting.
    /// </summary>
    [Serializable]
    public class RendererSettings{
        /// <summary>
        ///     The material used to render solid chunk surfaces.
        /// </summary>
        [Header("Material Settings")]
        public Material solidMaterial;

        /// <summary>
        ///     The material used to render the blended blocks of the transparent layer (TransparentVoxel.shader): glass
        ///     in its VoxelGlass pass (VoxelGlassFeature) and liquids with URP's transparents.
        /// </summary>
        public Material transparentMaterial;

        /// <summary>
        ///     The material used to render foliage chunk surfaces (CutoutVoxel.shader, all points).
        /// </summary>
        public Material foliageMaterial;

        /// <summary>
        ///     The material used to render the cut-out blocks of the transparent layer, such as leaves
        ///     (CutoutVoxel.shader, _VoxelPass 3), with the opaque blocks.
        /// </summary>
        public Material cutoutMaterial;

        /// <summary>
        ///     The compute shader used to build point data from voxel partitions.
        /// </summary>
        [Header("ComputeShader Settings")]
        public ComputeShader pointBuilder;

        /// <summary>
        ///     The compute shader used to copy built points into render buffers.
        /// </summary>
        public ComputeShader copyPoints;

        /// <summary>
        ///     The compute shader that culls render pages per camera and writes the indirect draw args
        ///     (PageCulling.compute, kernels CullPages and WriteArgs).
        /// </summary>
        public ComputeShader pageCulling;

        /// <summary>
        ///     Skybox material (Engine/VoxelSky) set as the scene's skybox at startup. Its day, dusk and night keys are
        ///     blended by the sun's height (SkyPalette) for the sky and the horizon fog alike, so the fog meets the sky.
        ///     Empty keeps the scene's skybox.
        /// </summary>
        [Header("Sky and fog")]
        public Material skyMaterial;

        /// <summary>
        ///     Blocky cloud layer (Engine/VoxelClouds): height, thickness, cell size, drift and fade on the material,
        ///     colours on the sky material. Empty or <see cref="clouds" /> off draws no clouds.
        /// </summary>
        public Material cloudMaterial;

        /// <summary>Draws the cloud layer of <see cref="cloudMaterial" />.</summary>
        public bool clouds = true;

        /// <summary>
        ///     Horizon fog in the voxel shaders: an edge fade over the outer chunk ring of the drawn square, full at
        ///     its edge so the drawn chunks fade into the sky. Nearer terrain has no fog.
        /// </summary>
        public bool horizonFog = true;

        /// <summary>
        ///     How sharply the fog rises over the outer chunk ring, (exp(k t) − 1) / (exp(k) − 1); higher keeps the
        ///     ring clear for longer, near 0 is a straight ramp.
        /// </summary>
        [Min(0.01f)] public float fogSteepness = 3f;

        /// <summary>
        ///     How strongly the face shade darkens the sides of a block (the <c>_FaceShade</c> values of the voxel
        ///     materials and the shade by the sun's angle): 0 lights every face alike, 1 is the full shade. Read every
        ///     frame, so it can be tuned in Play mode.
        /// </summary>
        [Range(0f, 1f)] public float faceShadeStrength = DefaultFaceShadeStrength;

        /// <summary>The shipped <see cref="faceShadeStrength" /> (owner's pick, 2026-11-18).</summary>
        public const float DefaultFaceShadeStrength = 0.65f;

        /// <summary>
        ///     The light pattern of the surface waves on faces under water (Render.VoxelCaustics): floors, walls and
        ///     sea plants in shallow water. Off disables the shader keyword, so the shaders skip it. All caustics values
        ///     are read every frame, so they can be tuned in Play mode.
        /// </summary>
        [Header("Caustics")]
        public bool caustics = true;

        /// <summary>Extra sky light on the brightest lines of a floor at full sky light (1.2 = 120 % brighter).</summary>
        [Range(0f, 3f)] public float causticsStrength = 1.2f;

        /// <summary>A wall's or a sea plant's share of the floor's pattern; ceilings get none.</summary>
        [Range(0f, 1f)] public float causticsSideStrength = 0.4f;

        /// <summary>
        ///     Sky light level at or below which the pattern is gone; above it fades in up to
        ///     <see cref="causticsSkyFull" />, on top of the sky light's own fade, so deep water, trenches and caves stay
        ///     dark.
        /// </summary>
        [Range(0f, 14f)] public float causticsSkyCutoff = 9f;

        /// <summary>
        ///     Sky light level from which the pattern has its whole strength; below it fades out towards
        ///     <see cref="causticsSkyCutoff" />. The sky light's own fall-off still darkens it with depth.
        /// </summary>
        [Range(1f, 15f)] public float causticsSkyFull = 13f;

        /// <summary>Flat brightness steps of the lines (2 = half and full, like the tiles' flat shapes); 0 is smooth.</summary>
        [Range(0, 4)] public int causticsSteps = 2;

        /// <summary>How fast the pattern drifts (1 = about a third of a block per second).</summary>
        [Range(0f, 3f)] public float causticsSpeed = 1f;

        /// <summary>Texels per block the pattern snaps to, one brightness per texel (16 = chunky pixels); 0 is none.</summary>
        [Range(0, 64)] public int causticsTexelsPerBlock;

        /// <summary>
        ///     How the voxel shaders look up the voxel textures and the tint masks (VoxelRegistry.SetTextureFilter),
        ///     applied when the world loads. Sharp texels keep the crisp Kenney texels but blend their edges over one
        ///     screen pixel, and trilinear plus anisotropic filtering stops the shimmer on ground seen at a grazing
        ///     angle (owner's comparison, 2026-11-29).
        /// </summary>
        [Header("Textures")]
        public VoxelTextureFilter textureFilter = new(VoxelTextureFilterMode.SharpTexels, 16);

        /// <summary>
        ///     GPU frustum culling of render pages. Off draws every page that holds points, for debugging and
        ///     before/after comparison; the image must be identical.
        /// </summary>
        [Header("Culling")]
        public bool gpuCulling = true;

        /// <summary>
        ///     Whether chunk meshes cast shadows. With shadows on, every buffer is drawn a second time as shadow caster
        ///     with a list of pages whose bounds extruded along the main light reach the view.
        /// </summary>
        [HideInInspector] public ShadowCastingMode shadows = ShadowCastingMode.Off;
    }
}
