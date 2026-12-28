using System;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Unity.Collections;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render.Post{
    /// <summary>
    ///     Applies voxel-specific post-processing effects based on the voxel the target camera is currently inside:
    ///     the underwater fog of a liquid (no colour grading). A biome-tinted liquid takes the fog colour of the
    ///     biomes around the camera, as its surface takes their water colour. Inside a liquid it also sets the
    ///     globals of the view of its surface from below (Snell's window, the mirror, the window's glow) and lets the
    ///     eyes get used to the liquid after diving in. Out of liquids it sets the biomes' own air fog (AD-186): the fog of
    ///     the biomes around the camera, settling over a moment when the camera moves into or out of a foggy biome.
    /// </summary>
    public class VoxelPostProcessHandler : MonoBehaviour{
        /// <summary>
        ///     Camera whose position is used to sample the current voxel.
        /// </summary>
        public Camera target;

        /// <summary>
        ///     Last voxel ID that was used to drive post-processing.
        /// </summary>
        public ushort currentVoxelId;

        /// <summary>
        ///     How far up the surface of the liquid is searched for the depth darkening; deeper counts as this deep.
        /// </summary>
        private const int MaxSurfaceSearch = 64;

        /// <summary>Width in blocks of the square the biome fog colour is averaged over, as the shader's ~16-block border.</summary>
        internal const int FogColorBlend = 16;

        /// <summary>Spacing in blocks of the columns sampled inside <see cref="FogColorBlend" /> (4 × 4 samples).</summary>
        internal const int FogColorStep = 4;

        private bool _biomeFog;
        private Color _columnFogColor = Biome.DefaultWaterFogColor;
        private CaveWaterTint.CellBiome _cellBiome;
        private Vector2Int _fogColumn = new(int.MinValue, int.MinValue);
        private int _fogColorsVersion = -1;

        private VoxelRegistry _voxelRegistry;

        private static readonly int LiquidViewId = Shader.PropertyToID("_VoxelLiquidView");
        private static readonly int LiquidFogColorId = Shader.PropertyToID("_VoxelLiquidFogColor");
        private static readonly int LiquidWindowId = Shader.PropertyToID("_VoxelLiquidWindow");
        private static readonly int LiquidMirrorId = Shader.PropertyToID("_VoxelLiquidMirror");
        private static readonly int LiquidWavesId = Shader.PropertyToID("_VoxelLiquidWaves");
        private static readonly int BiomeFogId = Shader.PropertyToID("_VoxelBiomeFog");
        private static readonly int BiomeFogParamsId = Shader.PropertyToID("_VoxelBiomeFogParams");

        private static bool _airFogOn = true;
        private static float _airFogMax = 0.8f;
        private static float _airFogSkyVeil = 0.3f;
        private static bool _airFogIntoSky;
        private static float _airFogSeconds = 1.5f;

        /// <summary>The air fog of the biomes around the camera (linear colour, density), what <see cref="_airFog" /> moves towards.</summary>
        private Vector4 _airFogTarget;

        /// <summary>The air fog drawn now.</summary>
        private Vector4 _airFog;

        private Vector2Int _airFogColumn = new(int.MinValue, int.MinValue);
        private int _airFogVersion = -1;

        /// <summary>The densest air fog of any biome: the sky veil grows with the drawn density up to it.</summary>
        private static float _airFogFull;

        /// <summary>How much of the open sky reaches the camera, 0 (a cave) to 1, from the sky light at its voxel.</summary>
        private float _airFogExposure = 1f;

        /// <summary>Sky light at which the air fog starts (below it, as in a cave, there is none).</summary>
        internal const int AirFogSkyLightMin = 2;

        /// <summary>Sky light at which the air fog is full: a little shade under the crowns keeps all of it.</summary>
        internal const int AirFogSkyLightFull = 8;

        /// <summary>Blocks above the ground up to which the air fog is full (DEC-797).</summary>
        internal const int AirFogHeightFull = 30;

        /// <summary>Blocks above the ground from which there is no air fog: it lies on the land, not in the sky (DEC-797).</summary>
        internal const int AirFogHeightGone = 60;

        /// <summary>How much of the air fog the camera's height above the ground leaves, 0 to 1.</summary>
        private float _airFogHeight = 1f;

        // Method groups bound once: a new delegate per column change would allocate.
        private VoxelWorld _delegateWorld;
        private ColumnBiome _columnBiome;
        private Func<int, Vector4> _airFogOf;
        private Func<int, Color> _waterFogOf;

        /// <summary>
        ///     Cosine of the half-angle of Snell's window seen from inside water against its surface's normal: sin θ =
        ///     1 / 1.333, θ = 48.6°.
        /// </summary>
        internal const float SnellWindowCos = 0.661f;

        /// <summary>Half-width of the window's edge in cosine once it has faded into a glow (at least the near edge).</summary>
        internal const float WindowEdgeFaded = 0.12f;

        private static bool _surfaceMirror = true;
        private static bool _liquidWindow = true; // the camera's liquid shows a window and mirror (water, not lava)
        private static float _surfaceAlpha = 1f;
        private static float _mirrorOpacityFar = 1f;
        private static float _mirrorDistance = 24f;
        private static float _mirrorAngle = 1f;
        private static float _mirrorBrightness = 1f;
        private static float _windowFadeDepth = 24f;
        private static float _windowGlow = 1.6f;
        private static float _windowEdge = 0.12f;
        private static float _windowRipple = 0.08f;
        private static float _fogReach = 40f; // one fog length (1 / density) of the liquid the camera is in
        private static float _adjustSeconds;
        private static float _adjustDensity = 1f;

        /// <summary>
        ///     Draws the view from inside a liquid as before the under-water look (DEC-665): no window, mirror or glow,
        ///     no light loss, near veil, vignette or wobble, the surface's alpha as from above; the fog, its scene tint
        ///     and the eyes' adjustment stay. For the cost report, which compares the two; the settings are left as
        ///     they are.
        /// </summary>
        public static bool PlainLook;

        /// <summary>How used to the liquid the eyes are, 0 (just dived in) to 1.</summary>
        private float _adjust = 1f;

        /// <summary>The liquid's own fog density, before the eyes' adjustment.</summary>
        private float _baseDensity;

        /// <summary>
        ///     Takes the under-water settings, every frame (VoxelWorldRenderer, like the caustics): the surface look,
        ///     the window's fade, the extras of the fog pass and the eyes' adjustment.
        /// </summary>
        public static void ApplySettings(RendererSettings settings){
            if (PlainLook){
                _surfaceMirror = false;
                _surfaceAlpha = 1f;
                UnderwaterFogFeature.Vignette = UnderwaterFogFeature.Wobble = 0f;
                UnderwaterFogFeature.NearHaze = 0f;
                Shader.SetGlobalVector(LiquidWavesId, Vector4.zero);
                return;
            }

            Shader.SetGlobalVector(LiquidWavesId,
                new Vector4(settings.waterWaveShade, settings.waterWaveSpeed, settings.waterAntiTiling, 1f));

            _surfaceMirror = settings.underwaterSurfaceMirror;
            _surfaceAlpha = settings.underwaterSurfaceAlpha;
            _mirrorOpacityFar = settings.underwaterMirrorOpacityFar;
            _mirrorDistance = settings.underwaterMirrorDistance;
            _mirrorAngle = settings.underwaterMirrorAngle;
            _mirrorBrightness = settings.underwaterMirrorBrightness;
            _windowFadeDepth = settings.underwaterWindowFadeDepth;
            _windowGlow = settings.underwaterWindowGlow;
            _windowEdge = settings.underwaterWindowEdge;
            _windowRipple = settings.underwaterWindowRipple;
            _adjustSeconds = settings.underwaterAdjustSeconds;
            _adjustDensity = settings.underwaterAdjustDensity;
            UnderwaterFogFeature.Vignette = settings.underwaterVignette;
            UnderwaterFogFeature.Wobble = settings.underwaterWobble;
            UnderwaterFogFeature.NearHaze = Mathf.Max(settings.underwaterNearHaze, 0f);
        }

        /// <summary>Takes the biome air fog settings (AD-186), every frame (VoxelWorldRenderer).</summary>
        public static void ApplyAirFogSettings(RendererSettings settings){
            _airFogOn = settings.biomeFog;
            _airFogMax = Mathf.Clamp01(settings.biomeFogMax);
            _airFogSkyVeil = Mathf.Clamp01(settings.biomeFogSkyVeil);
            _airFogIntoSky = settings.biomeFogIntoSky;
            _airFogSeconds = Mathf.Max(settings.biomeFogSeconds, 0f);
        }

        private void FixedUpdate(){
            if (!target){
                Debug.LogWarning("VoxelPostProcessHandler: Target camera is not assigned.");
                return;
            }

            VoxelWorld world = VoxelWorld.Instance;
            if (!world || !world.isActiveAndEnabled) return; // none, or it could not be built (WorldFailure)

            Vector3 position = target.transform.position;
            Vector3Int camPos = Vector3Int.FloorToInt(position);

            // Base voxel: a turned variant shows its base's effects, an in-liquid variant its liquid's
            ushort voxelId = AsLiquid(_voxelRegistry, VoxelAt(world, camPos));

            // The top layer of a liquid is drawn LiquidSurfaceDrop lower: above its surface the camera is in the
            // voxel above
            if (position.y - camPos.y > 1f - LiquidSurfaceDrop){
                ushort above = AsLiquid(_voxelRegistry, VoxelAt(world, camPos + Vector3Int.up));
                if (IsLiquidTop(_voxelRegistry, voxelId, above)) voxelId = above;
            }
            if (voxelId != currentVoxelId){
                currentVoxelId = voxelId;
                UpdatePostProcessing(currentVoxelId);
            }

            BindWorld(world);
            bool lit = world.TryGetLight(camPos.Int3(), out ushort light);
            if (lit) _airFogExposure = SkyExposure(Engine.Scripts.Data.VoxelLight.GetSky(light));
            if (_biomeFog) UpdateBiomeFogColor(position, lit ? _airFogExposure : 1f);
            UpdateAirFogTarget(camPos.x, camPos.z);
            _airFogHeight = HeightFade(position.y - GroundTop(world, camPos));

            if (UnderwaterFogFeature.Enabled)
                UnderwaterFogFeature.SurfaceHeight = FindSurface(_voxelRegistry, camPos, voxelId);
        }

        private void Update(){
            if (!target) return;

            Vector4 aim = _airFogTarget;
            aim.w *= _airFogExposure * _airFogHeight;
            _airFog = SettleAirFog(_airFog, aim, Time.deltaTime, _airFogSeconds);
            SetAirFogGlobals(_airFog, _airFogOn && !UnderwaterFogFeature.Enabled);

            // The eyes get used to the liquid while in it and lose it again at the same pace out of it
            float step = _adjustSeconds > 0f ? Time.deltaTime / _adjustSeconds : 1f;
            _adjust = Mathf.Clamp01(_adjust + (UnderwaterFogFeature.Enabled ? step : -step));
            if (!UnderwaterFogFeature.Enabled){
                Shader.SetGlobalVector(LiquidViewId, Vector4.zero);
                Shader.SetGlobalVector(LiquidMirrorId, Vector4.zero);
                Shader.SetGlobalVector(LiquidWindowId, Vector4.zero);
                return;
            }

            UnderwaterFogFeature.FogDensity = _baseDensity * AdjustedDensityFactor(_adjust, _adjustDensity);
            SetLiquidGlobals(Mathf.Max(UnderwaterFogFeature.SurfaceHeight - target.transform.position.y, 0f));
        }

        /// <summary>
        ///     Sets the globals of the view from inside the liquid of <see cref="UnderwaterFogFeature" /> for a camera
        ///     <paramref name="depth" /> blocks below its surface: <c>_VoxelLiquidView</c>, <c>_VoxelLiquidWindow</c>,
        ///     <c>_VoxelLiquidMirror</c> and <c>_VoxelLiquidFogColor</c> (linear, a = the liquid's own light).
        /// </summary>
        internal static void SetLiquidGlobals(float depth){
            bool on = MirrorOn(_surfaceMirror, _liquidWindow, PlainLook);
            Shader.SetGlobalVector(LiquidViewId,
                on ? LiquidView(depth, UnderwaterFogFeature.DepthDarkening, _mirrorBrightness, _windowFadeDepth,
                    _windowEdge, _fogReach)
                    : Vector4.zero);
            Shader.SetGlobalVector(LiquidMirrorId,
                on ? new Vector4(Mathf.Clamp01(_mirrorOpacityFar), Mathf.Max(_mirrorDistance, 1e-3f),
                    Mathf.Clamp01(_mirrorAngle), 0f) : Vector4.zero);
            Shader.SetGlobalVector(LiquidWindowId, LiquidWindow(on, depth, _windowFadeDepth, _windowGlow,
                _windowRipple, PlainLook ? 1f : _surfaceAlpha));
            Vector4 fog = UnderwaterFogFeature.FogColorLinear;
            fog.w = UnderwaterFogFeature.SelfIllumination;
            Shader.SetGlobalVector(LiquidFogColorId, fog);
        }

        /// <summary>
        ///     True when the surface seen from inside the camera's liquid shows Snell's window and the mirror: the
        ///     settings' mirror is on, the liquid has a window (<see cref="VoxelPostProcessData.surfaceWindow" />;
        ///     water, not lava) and the plain look is off.
        /// </summary>
        internal static bool MirrorOn(bool settingsMirror, bool liquidWindow, bool plainLook){
            return settingsMirror && liquidWindow && !plainLook;
        }

        /// <summary>
        ///     The <c>_VoxelLiquidWindow</c> global for a camera <paramref name="depth" /> blocks below the surface: how
        ///     far the window has faded into its glow, the glow, the ripple of its edge, and the factor on the
        ///     surface's own alpha seen from below (<paramref name="surfaceAlpha" />, 1 = as from above), which stays
        ///     when the mirror is off.
        /// </summary>
        internal static Vector4 LiquidWindow(bool mirror, float depth, float fadeDepth, float glow, float ripple,
            float surfaceAlpha){
            surfaceAlpha = Mathf.Clamp(surfaceAlpha, 0.05f, 1.5f);
            if (!mirror) return new Vector4(0f, 0f, 0f, surfaceAlpha);
            return new Vector4(WindowFade(depth, fadeDepth), glow, ripple, surfaceAlpha);
        }

        /// <summary>
        ///     How many times as dense the fog is at <paramref name="adjust" /> (0 = just dived in, 1 = used to it):
        ///     <paramref name="startDensity" /> at first, easing to 1.
        /// </summary>
        internal static float AdjustedDensityFactor(float adjust, float startDensity){
            return Mathf.Lerp(startDensity, 1f, Mathf.SmoothStep(0f, 1f, adjust));
        }

        /// <summary>
        ///     How opaque the mirror is at a point of the surface <paramref name="distance" /> blocks from the eye, seen
        ///     at the cosine <paramref name="cos" /> between the view ray and the surface's outward normal, as
        ///     <c>liquid_mirror_opacity</c> in VoxelShaderCommon.hlsl: the surface's own opacity
        ///     (<paramref name="start" />) at the window's edge, so the window runs into the mirror without a jump,
        ///     growing towards <paramref name="far" /> exponentially with the distance (95 % of the way at
        ///     <paramref name="fullDistance" />) and with the angle past the edge (<see cref="SnellWindowCos" />; 0 at the
        ///     edge, <paramref name="angle" /> at grazing). Either can close it.
        /// </summary>
        internal static float MirrorOpacity(float start, float distance, float cos, float far, float fullDistance,
            float angle){
            float byDistance =
                1f - Mathf.Exp(-MirrorGrowthEFolds * Mathf.Max(distance, 0f) / Mathf.Max(fullDistance, 1e-3f));
            float byAngle = Mathf.Clamp01(angle) * Mathf.Clamp01(1f - cos / SnellWindowCos);
            return Mathf.Lerp(start, Mathf.Max(start, far), 1f - (1f - byDistance) * (1f - byAngle));
        }

        /// <summary>E-folds of the mirror's growth over its distance: 1 − e⁻³ = 95 % (MIRROR_GROWTH_E_FOLDS in HLSL).</summary>
        internal const float MirrorGrowthEFolds = 3f;

        /// <summary>How far the window has faded into its glow at <paramref name="depth" /> blocks below the surface, 0 to 1.</summary>
        internal static float WindowFade(float depth, float fadeDepth){
            return Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(depth / Mathf.Max(fadeDepth, 1e-3f)));
        }

        /// <summary>
        ///     The <c>_VoxelLiquidView</c> global for a camera <paramref name="depth" /> blocks below the surface: on,
        ///     the window's cosine, its edge (<paramref name="edgeNear" />, softer as it fades) and the mirror's
        ///     brightness. The mirror shows the deep liquid, so it is darkened like the fog one fog length
        ///     (<paramref name="reachDown" />) below the camera, as the fog pass darkens a ray looking down.
        /// </summary>
        internal static Vector4 LiquidView(float depth, float depthDarkening, float mirrorBrightness, float fadeDepth,
            float edgeNear, float reachDown){
            float edge = Mathf.Lerp(edgeNear, Mathf.Max(edgeNear, WindowEdgeFaded), WindowFade(depth, fadeDepth));
            float mirror = mirrorBrightness * Mathf.Exp(-depthDarkening * (depth + reachDown));
            return new Vector4(1f, SnellWindowCos, edge, mirror);
        }

        /// <summary>The voxel at a cell; air while its chunk is not loaded, as for a camera that has just jumped there.</summary>
        private static ushort VoxelAt(VoxelWorld world, Vector3Int cell){
            return world.TryGetVoxel(cell.Int3(), out ushort id) ? id : (ushort)0;
        }

        /// <summary>
        ///     Height of the liquid's surface above <paramref name="camPos" />: the bottom of the first voxel up the
        ///     column that is not <paramref name="liquid" /> (a base voxel id), less the drop of a liquid's top layer.
        /// </summary>
        private static float FindSurface(VoxelRegistry registry, Vector3Int camPos, ushort liquid){
            VoxelWorld world = VoxelWorld.Instance;
            int y = camPos.y + 1;
            int top = camPos.y + MaxSurfaceSearch;
            ushort above = liquid;
            while (y < top){
                above = AsLiquid(registry, VoxelAt(world, new Vector3Int(camPos.x, y, camPos.z)));
                if (above != liquid) break;
                y++;
            }

            return IsLiquidTop(registry, liquid, above) ? y - LiquidSurfaceDrop : y;
        }

        /// <summary>
        ///     The base voxel of <paramref name="voxelId" /> as the camera sees it: an in-liquid variant is the liquid it
        ///     stands in, a turned variant its base voxel.
        /// </summary>
        internal static ushort AsLiquid(VoxelRegistry registry, ushort voxelId){
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            if (defs.IsCreated && voxelId < defs.Length && defs[voxelId].InLiquid != 0)
                return registry.BaseOf(defs[voxelId].InLiquid);
            return registry.BaseOf(voxelId);
        }

        /// <summary>
        ///     True when <paramref name="voxelId" /> (a base id) is a liquid whose surface is drawn lower with
        ///     <paramref name="above" /> (a base id) on top of it: another voxel that is not a full solid block, so a
        ///     slab or another partial solid shape still lowers the surface. Same rule as PointBuilder.compute,
        ///     is_liquid_top.
        /// </summary>
        internal static bool IsLiquidTop(VoxelRegistry registry, ushort voxelId, ushort above){
            if (above == voxelId) return false;
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            if (!defs.IsCreated || voxelId >= defs.Length || !defs[voxelId].Liquid) return false;
            if (above >= defs.Length) return true;
            Voxel.VoxelDef top = defs[above];
            return top.MeshLayer != MeshLayer.Solid || !top.HidesNeighbourFaces;
        }

        /// <summary>
        ///     The colour of the water the camera is in: the biome's at the camera's column (<see cref="UpdateColumnFogColor" />),
        ///     in a cave the cave biome's over it (AD-117), faded out by the sky light at the camera like the water's own colour.
        /// </summary>
        private void UpdateBiomeFogColor(Vector3 position, float skyExposure){
            UpdateColumnFogColor(Mathf.FloorToInt(position.x), Mathf.FloorToInt(position.z));
            UnderwaterFogFeature.FogColor = WithCaveWater(_columnFogColor, UnderSky(CaveWaterTint.Blend(position, _cellBiome), skyExposure));
        }

        /// <summary>The cave water <paramref name="cave" /> faded out by <paramref name="skyExposure" /> (<see cref="SkyExposure" />).</summary>
        internal static Color UnderSky(Color cave, float skyExposure){
            return cave * (1f - Mathf.Clamp01(skyExposure));
        }

        /// <summary><paramref name="surface" /> (sRGB) with the cave water <paramref name="cave" /> (linear, weighted by its alpha) over it.</summary>
        internal static Color WithCaveWater(Color surface, Color cave){
            if (cave.a <= 0f) return surface;
            Color mixed = (surface.linear * (1f - cave.a) + cave).gamma;
            mixed.a = surface.a;
            return mixed;
        }

        /// <summary>The biome fog colour at the camera's column, again only when the column or the colours changed.</summary>
        private void UpdateColumnFogColor(int x, int z){
            VoxelWorld world = VoxelWorld.Instance;
            Vector2Int column = new(x, z);
            if (column == _fogColumn && world.BiomeColorsVersion == _fogColorsVersion) return;
            _columnFogColor = AverageBiomeColor(x, z, _columnBiome, _waterFogOf, _columnFogColor, out int count);
            if (count < FogColorSamples) return; // sampled again until every column around is loaded
            _fogColumn = column;
            _fogColorsVersion = world.BiomeColorsVersion;
        }

        /// <summary>Binds the biome lookups to <paramref name="world" /> once, so a column change allocates nothing.</summary>
        private void BindWorld(VoxelWorld world){
            if (world == _delegateWorld) return;
            _delegateWorld = world;
            _columnBiome = world.TryGetColumnBiome;
            _cellBiome = world.CaveBiomeAt;
            _airFogOf = world.BiomeAirFog;
            _waterFogOf = world.BiomeWaterFogColor;
        }

        /// <summary>The biome air fog at the camera's column, again only when the column or the biome colours changed.</summary>
        private void UpdateAirFogTarget(int x, int z){
            VoxelWorld world = VoxelWorld.Instance;
            Vector2Int column = new(x, z);
            if (column == _airFogColumn && world.BiomeColorsVersion == _airFogVersion) return;
            _airFogFull = world.MaxBiomeAirFogDensity;
            _airFogTarget = AverageBiomeFog(x, z, _columnBiome, _airFogOf, _airFogTarget, out int count);
            if (count < FogColorSamples) return; // sampled again until every column around is loaded
            _airFogColumn = column;
            _airFogVersion = world.BiomeColorsVersion;
        }

        /// <summary>Columns sampled around the camera for the biome fogs (4 × 4).</summary>
        internal const int FogColorSamples = FogColorBlend / FogColorStep * (FogColorBlend / FogColorStep);

        /// <summary>
        ///     How much air fog the camera gets from the sky light at its voxel: none at <see cref="AirFogSkyLightMin" />
        ///     or less (a cave), all from <see cref="AirFogSkyLightFull" /> up, linear between.
        /// </summary>
        internal static float SkyExposure(int skyLight){
            return Mathf.Clamp01((skyLight - AirFogSkyLightMin) / (float)(AirFogSkyLightFull - AirFogSkyLightMin));
        }

        /// <summary>
        ///     How much air fog the camera keeps at <paramref name="height" /> blocks above the ground: all up to
        ///     <see cref="AirFogHeightFull" />, none from <see cref="AirFogHeightGone" />, linear between.
        /// </summary>
        internal static float HeightFade(float height){
            return 1f - Mathf.Clamp01((height - AirFogHeightFull) / (AirFogHeightGone - AirFogHeightFull));
        }

        /// <summary>
        ///     The top of the first voxel that is not air at or below <paramref name="camPos" /> (ground, a crown, a
        ///     liquid's surface), looked for at most <see cref="AirFogHeightGone" /> blocks down; below that (or
        ///     over chunks that are not loaded) a point so low that <see cref="HeightFade" /> gives 0.
        /// </summary>
        private static float GroundTop(VoxelWorld world, Vector3Int camPos){
            if (!world.IsChunkLoaded(camPos.Int3())) return float.MinValue;
            for (int dy = 0; dy <= AirFogHeightGone; dy++)
                if (VoxelAt(world, new Vector3Int(camPos.x, camPos.y - dy, camPos.z)) != 0)
                    return camPos.y - dy + 1;
            return float.MinValue;
        }

        /// <summary>
        ///     Strength of the sky and cloud veil for a drawn density: the density against the densest biome fog
        ///     <paramref name="full" />, so the low sky mists over as the fog grows instead of at its first trace.
        /// </summary>
        internal static float SkyVeilStrength(float density, float full){
            if (density <= 0f) return 0f;
            return full > 0f ? Mathf.Clamp01(density / full) : 1f;
        }

        /// <summary>
        ///     The air fog of the biomes in the <see cref="FogColorBlend" /> square around (<paramref name="x" />,
        ///     <paramref name="z" />), sampled as <see cref="AverageBiomeColor" /> does: the mean density (a biome without fog
        ///     counts as 0, so the fog fades over the border) and the colour weighted by the density, so a biome without
        ///     fog does not tint it. xyz = linear colour, w = density; <paramref name="fallback" /> when no column is loaded.
        /// </summary>
        internal static Vector4 AverageBiomeFog(int x, int z, ColumnBiome biomeAt, Func<int, Vector4> fogOf, Vector4 fallback){
            return AverageBiomeFog(x, z, biomeAt, fogOf, fallback, out _);
        }

        /// <inheritdoc cref="AverageBiomeFog(int, int, ColumnBiome, Func{int, Vector4}, Vector4)" />
        /// <param name="count">How many of the <see cref="FogColorSamples" /> columns were loaded.</param>
        internal static Vector4 AverageBiomeFog(int x, int z, ColumnBiome biomeAt, Func<int, Vector4> fogOf, Vector4 fallback,
            out int count){
            Vector3 colour = Vector3.zero;
            float density = 0f;
            count = 0;
            int first = -FogColorBlend / 2 + FogColorStep / 2;
            for (int dx = first; dx < FogColorBlend / 2; dx += FogColorStep)
            for (int dz = first; dz < FogColorBlend / 2; dz += FogColorStep){
                if (!biomeAt(x + dx, z + dz, out int biome)) continue;
                Vector4 fog = fogOf(biome);
                colour += (Vector3)fog * fog.w;
                density += fog.w;
                count++;
            }

            if (count == 0) return fallback;
            if (density <= 0f) return new Vector4(fallback.x, fallback.y, fallback.z, 0f);
            colour /= density;
            return new Vector4(colour.x, colour.y, colour.z, density / count);
        }

        /// <summary>
        ///     Moves the drawn air fog <paramref name="current" /> towards <paramref name="target" /> over
        ///     <paramref name="deltaTime" />: 63 % of the way in <paramref name="seconds" /> (0 = at once). The colour of a fog
        ///     that was off jumps to the target's, so a fog only fades in, never through the old colour.
        /// </summary>
        internal static Vector4 SettleAirFog(Vector4 current, Vector4 target, float deltaTime, float seconds){
            if (current.w <= 0f) current = new Vector4(target.x, target.y, target.z, 0f);
            float k = seconds > 0f ? 1f - Mathf.Exp(-Mathf.Max(deltaTime, 0f) / seconds) : 1f;
            return Vector4.Lerp(current, target, k);
        }

        /// <summary>
        ///     Sets <c>_VoxelBiomeFog</c> (linear colour, density; density 0 when off or in a liquid) and
        ///     <c>_VoxelBiomeFogParams</c> (the most it hides, the sky veil, 1 when it fades into the sky colour, the veil's
        ///     strength from the density, <see cref="SkyVeilStrength" />).
        /// </summary>
        internal static void SetAirFogGlobals(Vector4 fog, bool on){
            if (!on || fog.w < 1e-5f) fog.w = 0f;
            Shader.SetGlobalVector(BiomeFogId, fog);
            Shader.SetGlobalVector(BiomeFogParamsId, new Vector4(_airFogMax, _airFogSkyVeil, _airFogIntoSky ? 1f : 0f,
                SkyVeilStrength(fog.w, _airFogFull)));
        }

        /// <summary>Looks up the biome of column (x, z); false when it is not loaded.</summary>
        internal delegate bool ColumnBiome(int x, int z, out int biome);

        /// <summary>
        ///     Mean of <paramref name="colorOf" /> over the <see cref="FogColorBlend" /> × <see cref="FogColorBlend" />
        ///     square around (<paramref name="x" />, <paramref name="z" />), sampled every <see cref="FogColorStep" />
        ///     blocks (at the centres of the step cells) and averaged in linear light; the columns that are not loaded
        ///     are left out, <paramref name="fallback" /> when none is.
        /// </summary>
        internal static Color AverageBiomeColor(int x, int z, ColumnBiome biomeAt, Func<int, Color> colorOf,
            Color fallback){
            return AverageBiomeColor(x, z, biomeAt, colorOf, fallback, out _);
        }

        /// <inheritdoc cref="AverageBiomeColor(int, int, ColumnBiome, Func{int, Color}, Color)" />
        /// <param name="count">How many of the <see cref="FogColorSamples" /> columns were loaded.</param>
        internal static Color AverageBiomeColor(int x, int z, ColumnBiome biomeAt, Func<int, Color> colorOf,
            Color fallback, out int count){
            Color sum = Color.clear;
            count = 0;
            int first = -FogColorBlend / 2 + FogColorStep / 2; // -6, -2, 2, 6
            for (int dx = first; dx < FogColorBlend / 2; dx += FogColorStep)
            for (int dz = first; dz < FogColorBlend / 2; dz += FogColorStep){
                if (!biomeAt(x + dx, z + dz, out int biome)) continue;
                sum += colorOf(biome).linear;
                count++;
            }

            if (count == 0) return fallback;
            Color mean = (sum / count).gamma;
            mean.a = 1f;
            return mean;
        }

        private void OnEnable(){
            _voxelRegistry = DataImporter.Instance.VoxelRegistry;
        }

        private void OnDisable(){
            // The fog state is static and would outlive Play mode.
            UnderwaterFogFeature.Enabled = false;
            Shader.SetGlobalVector(BiomeFogId, Vector4.zero);
            _airFog = _airFogTarget = Vector4.zero;
            _airFogExposure = 1f;
            _airFogHeight = 1f;
            _airFogColumn = new Vector2Int(int.MinValue, int.MinValue);
            Shader.SetGlobalVector(LiquidViewId, Vector4.zero);
            Shader.SetGlobalVector(LiquidWindowId, Vector4.zero);
            Shader.SetGlobalVector(LiquidMirrorId, Vector4.zero);
            currentVoxelId = 0;
            _adjust = 1f;
            _biomeFog = false;
        }

        /// <summary>
        ///     Updates post-processing state based on the voxel definition associated with the given ID.
        ///     Clears the previous fog and only applies it for transparent voxels with post-process fog.
        /// </summary>
        /// <param name="voxelId">Voxel ID at the camera position.</param>
        private void UpdatePostProcessing(ushort voxelId){
            UnderwaterFogFeature.Enabled = false;
            UnderwaterFogFeature.SelfIllumination = 0f;
            _biomeFog = false;
            _liquidWindow = true;

            if (!_voxelRegistry.TryGet(voxelId, out Voxel info)) return;

            if (info.meshLayer != MeshLayer.Transparent) return;
            if (!info.usePostProcess) return;

            UnderwaterFogFeature.Enabled = info.postProcess.enableFog;
            UnderwaterFogFeature.FogColor = info.postProcess.fogColor;
            _liquidWindow = info.postProcess.surfaceWindow;
            _biomeFog = info.postProcess.enableFog && info.liquidSurface is{ biomeTint: true } &&
                        info.category == VoxelCategory.Liquids;
            _fogColumn = new Vector2Int(int.MinValue, int.MinValue); // the biome colour is looked up afresh
            _baseDensity = info.postProcess.fogDensity;
            _fogReach = 1f / Mathf.Max(_baseDensity, 1e-4f);
            UnderwaterFogFeature.FogDensity = _baseDensity * AdjustedDensityFactor(_adjust, _adjustDensity);
            UnderwaterFogFeature.LightLoss =
                new Vector2(info.postProcess.lightLossBase, info.postProcess.lightLossStrength);
            UnderwaterFogFeature.DepthDarkening = info.postProcess.depthDarkening;
            UnderwaterFogFeature.SceneTint = info.postProcess.sceneTint;
            Vector3Int emission = info.lightEmission;
            UnderwaterFogFeature.SelfIllumination = Mathf.Max(emission.x, emission.y, emission.z) / 15f;
        }
    }
}
