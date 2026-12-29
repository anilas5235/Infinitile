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
        ///     Gives the crumbs of a broken block their colours (BreakCrumbs.compute). Without it or
        ///     <see cref="crumbShader" /> blocks break without crumbs.
        /// </summary>
        public ComputeShader crumbColours;

        /// <summary>Draws the crumbs of broken blocks (Hidden/Engine/BreakCrumbs, <see cref="Render.BreakCrumbs" />).</summary>
        public Shader crumbShader;

        /// <summary>
        ///     Draws the smoke over the deep sea's chimneys (Hidden/Engine/ChimneySmoke, <see cref="Render.ChimneySmoke" />); without
        ///     it they do not smoke.
        /// </summary>
        public Shader smokeShader;

        /// <summary>
        ///     Draws the borders of chunks and partitions (Hidden/Engine/WorldBorders, <see cref="Render.WorldBorders" />) when the
        ///     console asks for them; without it none show.
        /// </summary>
        public Shader borderShader;

        /// <summary>
        ///     Skybox material (Engine/VoxelSky) set as the scene's skybox at startup. Its day, dusk and night keys are
        ///     blended by the sun's height (SkyPalette) for the sky and the horizon fog alike, so the fog meets the sky.
        ///     Empty keeps the scene's skybox.
        /// </summary>
        [Header("Sky and fog")]
        public Material skyMaterial;

        /// <summary>
        ///     Blocky clouds and the veil over them (Engine/VoxelClouds): heights, cell sizes, drift and fade on the material,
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
        ///     The biomes' own air fog (<c>Biome.FogDensity</c>, AD-186): a mist around the camera that thickens with the
        ///     distance, for the biomes around the camera, blended over their border and off in liquids. Read every
        ///     frame, so all its values can be tuned in Play mode.
        /// </summary>
        public bool biomeFog = true;

        /// <summary>The most the biome fog hides of far terrain (0–1); the rest still shows through.</summary>
        [Range(0f, 1f)] public float biomeFogMax = 0.8f;

        /// <summary>
        ///     How high the biome fog veils the sky: the sine of the elevation up to which it fades out (0.3 ≈ 17°); the
        ///     sky above stays clear. 0 leaves the sky as it is.
        /// </summary>
        [Range(0f, 1f)] public float biomeFogSkyVeil = 0.3f;

        /// <summary>
        ///     Fades the terrain into the sky colour behind it instead of the fog's own colour, so the horizon fog only
        ///     comes nearer; the sky and the clouds stay as they are.
        /// </summary>
        public bool biomeFogIntoSky;

        /// <summary>Seconds the biome fog takes to settle (to 63 %) after the camera moves into or out of a foggy biome.</summary>
        [Range(0f, 10f)] public float biomeFogSeconds = 1.5f;

        /// <summary>
        ///     How strongly the face shade darkens the sides of a block (the <c>_FaceShade</c> values of the voxel
        ///     materials and the shade by the sun's angle): 0 lights every face alike, 1 is the full shade. Read every
        ///     frame, so it can be tuned in Play mode.
        /// </summary>
        [Range(0f, 1f)] public float faceShadeStrength = DefaultFaceShadeStrength;

        /// <summary>The shipped <see cref="faceShadeStrength" /> (owner's pick).</summary>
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
        ///     The view from inside a liquid (VoxelPostProcessHandler, UnderwaterFogFeature): the surface seen from below
        ///     shows the sky only through Snell's window and mirrors the deep liquid around it, and the window fades into
        ///     a glow with depth. Read every frame, so it can be tuned in Play mode. The fog itself is the liquid's
        ///     (Voxel.postProcess).
        /// </summary>
        [Header("Under water")]
        public bool underwaterSurfaceMirror = true;

        /// <summary>
        ///     How much of its own alpha the surface has seen from below, as a factor (1 = as opaque as from above, so
        ///     water looks equally transparent from both sides). Lower lets more of the world above show through
        ///     Snell's window, higher less; the surface's tint and pattern stay, so it reads as water, not glass.
        ///     Without the mirror it applies in every direction.
        /// </summary>
        [Range(0.05f, 1.5f)] public float underwaterSurfaceAlpha = 1f;

        /// <summary>
        ///     How opaque the mirror around Snell's window grows (1 = it hides the world beyond, as real water). At the
        ///     window's edge it starts at the surface's own opacity, so the window runs into it without a jump, and grows
        ///     towards this with the distance to the point of the surface (<see cref="underwaterMirrorDistance" />) and
        ///     the angle past the edge (<see cref="underwaterMirrorAngle" />); close by and just past the edge the shore
        ///     and sky show through it, nearer Minecraft, which has no mirror.
        /// </summary>
        [Range(0f, 1f)] public float underwaterMirrorOpacityFar = 1f;

        /// <summary>Distance in blocks from the eye to a point of the surface at which the mirror has grown 95 % of the way.</summary>
        [Range(1f, 256f)] public float underwaterMirrorDistance = 24f;

        /// <summary>
        ///     How strongly the mirror also grows with the angle past the window's edge, 0 to 1: none at the edge, this
        ///     much of the way to <see cref="underwaterMirrorOpacityFar" /> at grazing angles. Distance and angle combine,
        ///     so either can close the mirror.
        /// </summary>
        [Range(0f, 1f)] public float underwaterMirrorAngle = 1f;

        /// <summary>
        ///     Brightness of the mirror around the window against the deep liquid it shows (the fog colour one fog length
        ///     below the camera, darkened like the fog).
        /// </summary>
        [Range(0f, 2f)] public float underwaterMirrorBrightness = 1f;

        /// <summary>Depth in blocks at which the window has faded fully into its glow (it starts fading at once).</summary>
        [Range(1f, 64f)] public float underwaterWindowFadeDepth = 24f;

        /// <summary>Brightness of the window's glow (the fog colour drawn 15 % of the way to the sky's light).</summary>
        [Range(0f, 3f)] public float underwaterWindowGlow = 1.6f;

        /// <summary>Half-width of the window's edge in cosine near the surface (0.02 = a hard ring).</summary>
        [Range(0.005f, 0.3f)] public float underwaterWindowEdge = 0.12f;

        /// <summary>How far the surface's wave pattern bends the window's edge, in cosine (0 = a clean circle).</summary>
        [Range(0f, 0.3f)] public float underwaterWindowRipple = 0.08f;

        /// <summary>Darkening of the screen's corners under water (0 = off).</summary>
        [Range(0f, 1f)] public float underwaterVignette = 0.25f;

        /// <summary>Sway of the picture under water in screen uv, only for points beyond 4 blocks, full from 16 (0 = off).</summary>
        [Range(0f, 0.01f)] public float underwaterWobble = 0.0006f;

        /// <summary>
        ///     A veil of the fog's colour over near blocks under water, 0 to 1: it builds up over the first blocks (95 %
        ///     at 6) and then stays, on top of the liquid's exp² fog, which is nearly clear close by, so the shallows
        ///     read as under water while the far fog keeps its curve. 0 = off.
        /// </summary>
        [Range(0f, 0.6f)] public float underwaterNearHaze = 0.15f;

        /// <summary>
        ///     Seconds the eyes take to get used to the liquid after diving in: the fog starts
        ///     <see cref="underwaterAdjustDensity" /> times as dense and thins to the liquid's own; out of the liquid it
        ///     comes back at the same pace, so a short breath at the surface keeps most of it. 0 = off.
        /// </summary>
        [Range(0f, 30f)] public float underwaterAdjustSeconds = 5f;

        /// <summary>How many times as dense the fog is right after diving in.</summary>
        [Range(1f, 5f)] public float underwaterAdjustDensity = 2.5f;

        /// <summary>
        ///     How strongly gentle waves shade a water top against the sky and the sun (0 = a flat surface). The waves
        ///     are four long, slow swells in the fragment shader; the surface's geometry stays flat (DEC-119).
        /// </summary>
        [Header("Water surface")]
        [Range(0f, 1f)] public float waterWaveShade = 0.5f;

        /// <summary>Speed of the waves (1 = deep-water swell speed slowed to 35 %).</summary>
        [Range(0f, 3f)] public float waterWaveSpeed = 1f;

        /// <summary>
        ///     How much the water pattern's tiling is broken up: a turned second sample, a slow large-scale contrast
        ///     and a calmer pattern far away (0 = the plain repeating tile).
        /// </summary>
        [Range(0f, 1f)] public float waterAntiTiling = 1f;

        /// <summary>
        ///     How the voxel shaders look up the voxel textures and the tint masks (VoxelRegistry.SetTextureFilter),
        ///     applied when the world loads. Sharp texels keep the crisp Kenney texels but blend their edges over one
        ///     screen pixel, and trilinear plus anisotropic filtering stops the shimmer on ground seen at a grazing
        ///     angle (owner's comparison).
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
        ///     Leaves out the partitions no view from the game camera can come to: a walk through the open cells finds them
        ///     (AD-402, DEC-1187). Needs <see cref="gpuCulling" />; the image must be identical.
        /// </summary>
        public bool cullUnreachable = true;

        /// <summary>
        ///     Whether chunk meshes cast shadows. With shadows on, every buffer is drawn a second time as shadow caster
        ///     with a list of pages whose bounds extruded along the main light reach the view.
        /// </summary>
        [HideInInspector] public ShadowCastingMode shadows = ShadowCastingMode.Off;
    }
}
