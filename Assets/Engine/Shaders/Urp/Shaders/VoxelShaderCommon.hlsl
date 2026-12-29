#ifndef VOXEL_SHADER_COMMON_INCLUDED
#define VOXEL_SHADER_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
#include "../VoxelCommon.hlsl"
#ifdef VOXEL_PLANTS
#include "VoxelWind.hlsl"
#endif

// ─────────────────────────────────────────────────────────────────────────────
// Vertex data
// ─────────────────────────────────────────────────────────────────────────────

struct VoxelVertexData
{
    float3 positionOS;
    float2 uv;
    // The corner's place on the block face along the quad's right (x) and up (y) axes, 0 to 1: the corner ambient
    // occlusion and light blend over it. The tile uv can be turned or mirrored (a model face's uv and rotation).
    float2 faceUv;
    uint4 packed;
    float3 normal; // the quad's normal, for the face shade
    #ifdef VOXEL_PLANTS
    bool farLeaf; // is_far_leaf
    #endif
};

// How far the surface of a liquid sits below the top of its top block (VoxelRenderConstants.LiquidSurfaceDrop).
static const float LIQUID_SURFACE_DROP = 0.1f;

// How far the side of a liquid step stands in front of its block, so that it covers the block below it, which lies in
// the same plane.
static const float LIQUID_STEP_OFFSET = 0.002f;

// ─────────────────────────────────────────────────────────────────────────────
// Vertex helpers
// ─────────────────────────────────────────────────────────────────────────────
StructuredBuffer<PointData> _PointData;
// Points are pulled through the per-camera visible page list instead of a per-point index buffer.
// Both buffers belong to the RenderBuffer being drawn; _VisiblePages is written by PageCulling.compute per frame.
StructuredBuffer<uint> _VisiblePages;
StructuredBuffer<uint> _CountsPerPage;

// vertexID is the value of the shared quad index buffer (GpuCuller.QuadIndices): VERTICES_PER_QUAD corners per point,
// drawn as the triangles 0-1-2 and 2-1-3, so the GPU reuses the two shared corners and runs this once per corner.
VoxelVertexData fetch_vertex_data(uint vertexID)
{
    // Slot = one point of one visible page; the indirect index count is
    // visiblePages * POINTS_PER_PAGE * INDICES_PER_QUAD
    uint slot = vertexID / VERTICES_PER_QUAD;
    uint page = _VisiblePages[slot / POINTS_PER_PAGE];
    uint inPage = slot % POINTS_PER_PAGE;
    uint cornerID = vertexID % VERTICES_PER_QUAD;

    VoxelVertexData v;
    if (inPage >= _CountsPerPage[page])
    {
        // Unused slot of a partly filled page: all four corners at the same position give zero-area triangles
        // that the rasteriser drops.
        v.positionOS = 0;
        v.uv = 0;
        v.faceUv = 0;
        v.packed = 0;
        v.normal = 0;
        #ifdef VOXEL_PLANTS
        v.farLeaf = false;
        #endif
        return v;
    }

    uint index = page * POINTS_PER_PAGE + inPage;

    // Fetch point data directly
    PointData p = _PointData[index];

    v.positionOS = p.position;
    v.packed = p.packed;

    uint quadIndex = get_quad_index(p.packed);
    QuadData quad = _Quad_buffer[quadIndex];
    v.normal = quad.normal;
    float3 corner;

    // Corner c is the quad's position0c; the index buffer makes the triangles 00-01-02 and 02-01-03 of it
    switch (cornerID)
    {
    case 0:
        corner = quad.position00;
        v.uv = quad.uv00;
        break;
    case 1:
        corner = quad.position01;
        v.uv = quad.uv01;
        break;
    case 2:
        corner = quad.position02;
        v.uv = quad.uv02;
        break;
    default:
        corner = quad.position03;
        v.uv = quad.uv03;
        break;
    }
    v.faceUv = saturate(float2(dot(corner - 0.5f, quad.right), dot(corner - 0.5f, quad.up)) + 0.5f);

    #ifdef VOXEL_PLANTS
    // The cut-out shader draws plants and leaves, never a liquid
    const bool leaf = get_cutout(p.packed);
    v.farLeaf = leaf && is_far_leaf(p.position, _WorldSpaceCameraPos);
    if (leaf) corner += leaf_sway(p.packed, p.position + corner, cornerID, _WorldSpaceCameraPos);
    else corner += plant_sway(p.packed, p.position, corner, _WorldSpaceCameraPos);
    #else
    // The top layer of a liquid: its top corners sit lower, so a full lake does not fill its top block
    if (get_liquid_top(p.packed) && corner.y > 0.5f) corner.y -= LIQUID_SURFACE_DROP;
    // A step down to a lower liquid: the side reaches that surface, or the block below would show between the two
    if (get_liquid_step(p.packed))
    {
        if (corner.y < 0.5f) corner.y -= LIQUID_SURFACE_DROP;
        corner += quad.normal * LIQUID_STEP_OFFSET;
    }
    #endif
    v.positionOS += corner;
    return v;
}


// ─────────────────────────────────────────────────────────────────────────────
// Texture lookup
// ─────────────────────────────────────────────────────────────────────────────

// Set by VoxelRegistry.SetTextureFilter: x = 1 for the sharp texel lookup, y = texels per tile side, z = 1 / y.
// Zero (never set) is the plain lookup.
float4 _VoxelTexFilter;

// Sharp texels: inside a texel the lookup stays on the texel's centre, and only the screen pixel that crosses a texel
// edge blends the two texels by how much of it each covers. The tile keeps its crisp texels, but their edges no longer
// step from pixel to pixel. The sampler must filter (bilinear or trilinear). When a texel is smaller than a pixel the
// blend covers the whole texel and the lookup is the plain filtered one, so mipmaps and the anisotropic filter take
// over in the distance.
float2 sharp_texel_uv(const float2 uv)
{
    const float2 texel = uv * _VoxelTexFilter.y;
    const float2 box = clamp(fwidth(texel), 1e-5f, 1.0f); // the pixel's footprint in texels
    const float2 t = texel - 0.5f * box;
    const float2 blend = saturate((frac(t) - (1.0f - box)) / box);
    return (floor(t) + 0.5f + blend) * _VoxelTexFilter.z;
}

// The lookup uv for a uv that may run past the tile (the water's world-space lookup): the arrays wrap (Repeat), so the
// lookup continues into the next copy of the tile.
float2 voxel_tex_uv_wrap(const float2 uv)
{
    return _VoxelTexFilter.x > 0.5f ? sharp_texel_uv(uv) : uv;
}

// The lookup uv for a block face (uv inside 0..1), kept inside the tile: half a texel from its edge, or half the
// pixel's footprint where that is larger (distance, so the filter footprint does not reach past the edge either).
// With the wrap a filtered lookup on a face's edge blended in up to half of the tile's opposite edge: a thin line on
// tiles whose edges differ (grass side, sandstone side). Point filtering never
// blended, but a uv of exactly 1 wrapped to the first texel.
float2 voxel_tex_uv(const float2 uv)
{
    const float2 t = voxel_tex_uv_wrap(uv);
    const float2 margin = 0.5f * clamp(fwidth(uv) * _VoxelTexFilter.y, 1.0f, 0.5f * _VoxelTexFilter.y) *
        _VoxelTexFilter.z;
    return _VoxelTexFilter.y > 0.0f ? clamp(t, margin, 1.0f - margin) : t;
}

// A voxel texture lookup on a block face: the sharp lookup when it is on, kept inside the tile; gradients of the raw uv
// keep the mip level and the anisotropic filter.
#define SAMPLE_VOXEL_TEX(tex, smp, uv, index)     SAMPLE_TEXTURE2D_ARRAY_GRAD(tex, smp, voxel_tex_uv(uv), index, ddx(uv), ddy(uv))

// ─────────────────────────────────────────────────────────────────────────────
// Frag helpers
// ─────────────────────────────────────────────────────────────────────────────

int compute_ao_corner(const int s1, const int s2, const int c)
{
    return s1 == 1 && s2 == 1 ? 0 : 3 - (s1 + s2 + c);
}

float scale_ao(const float4 curve, const int index, const float intensity, const float power)
{
    return pow(abs(curve[index] * intensity), power);
}

// The face colour with ambient occlusion: the eight neighbour bits (packed.z bits 0-7) give each corner its level,
// blended over the face by its face uv (VoxelVertexData.faceUv: up = y 1, right = x 1).
float4 calc_ao_color(const float4 ao_color, const float4 albedo, const float4 ao_curve, const int ao_data,
                     const float ao_intensity, const float ao_power, const float2 face_uv)
{
    // Bits: 0=up (UV.y=1), 1=up-right (UV=1,1), 2=right (UV.x=1), 3=down-right (UV=1,0),
    //       4=down (UV.y=0), 5=down-left (UV=0,0), 6=left (UV.x=0), 7=up-left (UV=0,1)
    int u = ao_data >> 0 & 1;
    int ur = ao_data >> 1 & 1;
    int r = ao_data >> 2 & 1;
    int dr = ao_data >> 3 & 1;
    int d = ao_data >> 4 & 1;
    int dl = ao_data >> 5 & 1;
    int l = ao_data >> 6 & 1;
    int ul = ao_data >> 7 & 1;

    float dlc = scale_ao(ao_curve, compute_ao_corner(l, d, dl), ao_intensity, ao_power);
    float ulc = scale_ao(ao_curve, compute_ao_corner(l, u, ul), ao_intensity, ao_power);
    float drc = scale_ao(ao_curve, compute_ao_corner(r, d, dr), ao_intensity, ao_power);
    float urc = scale_ao(ao_curve, compute_ao_corner(r, u, ur), ao_intensity, ao_power);

    float t = lerp(lerp(dlc, drc, face_uv.x), lerp(ulc, urc, face_uv.x), face_uv.y);
    return lerp(ao_color, albedo, t);
}

// Globals driven by the DayNightCycle component (VoxelLightingGlobals sets defaults without one).
// Day/night only changes these; the propagated light levels stay as they are.
float _VoxelSkyBrightness;
float4 _VoxelSkyTint;
float _VoxelAmbient;
// Unit direction towards the sun, set by VoxelWorldRenderer from the URP main light (zero without one).
float4 _VoxelSunDirection;
// Strength of the face shade, 0 (every face alike) to 1 (RendererSettings.faceShadeStrength).
float _VoxelFaceShadeStrength;

// Corner levels ul, ur, dr, dl interpolated over the face (as the AO).
float interpolate_corners(const uint4 corners, float2 uv)
{
    float4 c = (float4)corners;
    return lerp(lerp(c.w, c.z, uv.x), lerp(c.x, c.y, uv.x), uv.y);
}

// Brightness of a light level 0-15: each level below 15 loses 15 %.
float light_curve(float level)
{
    return pow(0.85f, 15.0f - level);
}

float3 light_curve(float3 level)
{
    return pow(0.85f, 15.0f - level);
}

// Distances from which on parts of the picture get simpler (DetailLimits.cs), in blocks from the camera: y = liquids, z =
// caustics, 0 = none; x = 1 colours what lies beyond a limit. _VoxelDetailFade holds 1 / length of the change before each.
float4 _VoxelDetail;
float4 _VoxelDetailFade;

// 1 with all detail, 0 from the limit on
float detail_fade(const float3 positionWS, const float limit, const float per_block)
{
    return limit <= 0.0f ? 1.0f : saturate((limit - distance(positionWS, GetCameraPositionWS())) * per_block);
}

// Colours what lies beyond a limit; beyond: how far it is there, 0 to 1
float3 mark_detail(const float3 colour, const float3 mark, const float beyond)
{
    return _VoxelDetail.x == 0.0f ? colour : lerp(colour, mark * (0.25f + dot(colour, 0.4f)), 0.7f * beyond);
}

static const float3 MARK_LIQUID = float3(1.0f, 0.5f, 0.0f);
static const float3 MARK_CAUSTICS = float3(1.0f, 0.0f, 0.9f);

float3 mark_caustics(const float3 colour, const float3 positionWS, const float weight)
{
    if (_VoxelDetail.x == 0.0f || weight <= 0.0f) return colour;
    return mark_detail(colour, MARK_CAUSTICS, 1.0f - detail_fade(positionWS, _VoxelDetail.z, _VoxelDetailFade.z));
}

// ── Caustics ─────────────────────────────────────────────────────────────────────────────────────────────────────
// The light pattern the waves cast on faces under water (points with the caustics flag, PointBuilder.compute). Set
// by VoxelWorldRenderer from RendererSettings; the keyword VOXEL_CAUSTICS compiles it in.
// _VoxelCausticsTex: a tileable web of bright lines (VoxelCaustics.CreatePattern), CAUSTICS_PERIOD blocks per tile.
// _VoxelCausticsParams: x = strength (added sky light at full sky), y = side strength (a wall's share of the top's),
// z = sky level at or below which the pattern is gone, w = 1 / (full - z), full the sky level of its whole strength.
// _VoxelCausticsShape: x = brightness steps (0 = smooth), y = 1 / x, z = speed, w = texels per block the pattern snaps
// to (0 = none).
TEXTURE2D(_VoxelCausticsTex);
SAMPLER(sampler_VoxelCausticsTex);
float4 _VoxelCausticsParams;
float4 _VoxelCausticsShape;

// Blocks covered by one tile of the pattern texture (VoxelCaustics.PeriodBlocks).
static const float CAUSTICS_PERIOD = 8.0f;
// Mean of caustics_pattern over the tile and time, at two brightness steps
static const float CAUSTICS_MEAN = 0.081f;
// The slant of the light under water: the pattern is projected along it onto the horizontal plane, so it continues
// from a floor up the walls and lies across a sea plant's slanted quads.
static const float2 CAUSTICS_SLANT = float2(0.375f, 0.25f);

// How much of the pattern a face takes by its direction: all on a floor, the side strength on a wall or a plant's
// slanted quad, none on a ceiling. 0 for a face that is not under water.
float caustics_weight(const uint4 packed, const float3 normal)
{
#if defined(VOXEL_CAUSTICS)
    if (!get_caustics(packed)) return 0.0f;
    return normal.y >= 0.0f ? lerp(_VoxelCausticsParams.y, 1.0f, normal.y) : _VoxelCausticsParams.y * (1.0f + normal.y);
#else
    return 0.0f;
#endif
}

// A point on the horizontal plane in one of the pattern's two layers, in texture tiles: the second is smaller, turned
// and drifts the other way, so the two never line up.
float2 caustics_layer_point(const float2 xz, const bool second)
{
    const float2 p = second ? float2(0.8f * xz.x - 0.6f * xz.y, 0.6f * xz.x + 0.8f * xz.y) * 1.27f : xz;
    return p * (1.0f / CAUSTICS_PERIOD);
}

float caustics_layer(const float2 xz, const float2 dx, const float2 dy, const float time, const bool second)
{
    const float2 drift = second ? float2(-0.23f, 0.29f) : float2(0.31f, 0.17f);
    const float2 uv = caustics_layer_point(xz + drift * time, second) + (second ? float2(0.29f, 0.086f) : 0.0f);
    return SAMPLE_TEXTURE2D_GRAD(_VoxelCausticsTex, sampler_VoxelCausticsTex, uv,
                                 caustics_layer_point(dx, second), caustics_layer_point(dy, second)).r;
}

// The pattern's brightness 0-1 at a world position on a face with the given normal; dx, dy are the screen gradients
// of the projected position (for the mip level). Two drifting layers of the web, of which the darker counts, make
// lines that break up and join again as the water moves; the brightness is cut into flat steps with crisp edges, like
// the flat shapes of the tiles. With texels per block set the position is first taken at the centre of its texel (half
// a texel inside the face), so every texel shows one brightness.
float caustics_pattern(const float3 positionWS, const float3 normal, const float2 dx, const float2 dy)
{
    const float texels = _VoxelCausticsShape.w;
    float3 p = positionWS;
    if (texels > 0.0f) p = (floor((positionWS - normal * (0.5f / texels)) * texels) + 0.5f) / texels;
    const float2 xz = p.xz - p.y * CAUSTICS_SLANT;
    const float time = _Time.y * _VoxelCausticsShape.z;
    const float c = min(caustics_layer(xz, dx, dy, time, false), caustics_layer(xz, dx, dy, time, true));
    const float steps = _VoxelCausticsShape.x;
    return steps > 0.0f ? saturate(floor(c * (steps + 1.0f) + 0.35f) * _VoxelCausticsShape.y) : c;
}

// The pattern's share of the sky light at a face: the pattern times the face's weight (caustics_weight) and the
// strength. Faces that are not under water (weight 0) skip the lookups; the gradients are taken before the branch.
float caustics_amount(const float3 positionWS, const float3 normal, const float weight)
{
    float amount = 0.0f;
#if defined(VOXEL_CAUSTICS)
    const float2 projected = positionWS.xz - positionWS.y * CAUSTICS_SLANT;
    const float2 dx = ddx(projected), dy = ddy(projected);
    [branch] if (weight > 0.0f)
    {
        // Beyond its limit a face keeps the pattern's mean, so it does not get darker
        const float fade = detail_fade(positionWS, _VoxelDetail.z, _VoxelDetailFade.z);
        float pattern = CAUSTICS_MEAN;
        [branch] if (fade > 0.0f) pattern = lerp(pattern, caustics_pattern(positionWS, normal, dx, dy), fade);
        amount = pattern * weight * _VoxelCausticsParams.x;
    }
#endif
    return amount;
}

// Light = max(skyCurve(sky) * brightness * tint * face shade, blockCurve(RGB)), never below the ambient. The face
// shade darkens only the sky light: a torch lights every side of a block alike. caustics (caustics_amount) adds to
// the sky light where it reaches: it follows the sky light down into the water (the light curve) and fades out
// towards the sky level _VoxelCausticsParams.z, so deep water and caves stay dark.
// face_uv: VoxelVertexData.faceUv, the corner light blends over it
float3 calc_voxel_light(const uint4 packed, float2 face_uv, const float shade, const float caustics)
{
    float sky = interpolate_corners(get_sky_light(packed), face_uv);
    float3 block = float3(
        interpolate_corners(get_red_light(packed), face_uv),
        interpolate_corners(get_green_light(packed), face_uv),
        interpolate_corners(get_blue_light(packed), face_uv));

    const float caustics_fade = saturate((sky - _VoxelCausticsParams.z) * _VoxelCausticsParams.w);
    float3 sky_light = light_curve(sky) * _VoxelSkyBrightness * _VoxelSkyTint.rgb * shade *
        (1.0f + caustics * caustics_fade);
    float3 light = max(sky_light, light_curve(block));
    return max(light, _VoxelAmbient);
}

float3 calc_voxel_light(const uint4 packed, float2 face_uv, const float shade)
{
    return calc_voxel_light(packed, face_uv, shade, 0.0f);
}

// Horizon fog, set by VoxelWorldRenderer from the sky material: its horizon and zenith colours, and the
// edge fade x = start, y = 1 / (end - start) in horizontal blocks, z = 1 when on, w = the sky's gradient power.
float4 _VoxelHorizonColor;
float4 _VoxelZenithColor;
float4 _VoxelFogParams;
// Exponential rise of the edge fade: x = steepness k, y = 1 / (exp(k) - 1).
float4 _VoxelFogCurve;

#include "VoxelSky.hlsl"

// The biomes' own air fog (AD-186), set by VoxelPostProcessHandler from the biomes around the camera: rgb = its colour
// (linear, before the light), a = its density per block (0 = off; also while the camera is in a liquid).
float4 _VoxelBiomeFog;
// x = the most it hides (0-1), y = the sky's sine up to which it veils the sky (0 = not at all), z = 1 when it fades
// into the sky colour behind the terrain instead of its own colour (then the sky stays clear), w = the veil's strength
// (0-1): the drawn density against the densest biome fog, so the sky mists over as the fog grows.
float4 _VoxelBiomeFogParams;

// The biome fog's colour in the light of an open-sky voxel (as the liquid fog's), so it darkens at night.
float3 biome_fog_color()
{
    return _VoxelBiomeFog.rgb * max(_VoxelSkyBrightness * _VoxelSkyTint.rgb, _VoxelAmbient);
}

// How much of the sky in a direction the biome fog veils (0-1): its most at and under the horizon, fading out up to
// the sine _VoxelBiomeFogParams.y, times its strength _VoxelBiomeFogParams.w. 0 when the fog is off, fades into the sky
// or leaves the sky alone.
float biome_fog_sky_veil(const float3 dir)
{
    const bool veil = _VoxelBiomeFog.a > 0.0f && _VoxelBiomeFogParams.z < 0.5f && _VoxelBiomeFogParams.y > 0.0f;
    return veil
        ? _VoxelBiomeFogParams.x * _VoxelBiomeFogParams.w * (1.0f - saturate(dir.y / max(_VoxelBiomeFogParams.y, 1e-3f)))
        : 0.0f;
}

// The sky colour in a direction behind the biome fog, as VoxelSky.shader draws it.
float3 veiled_sky_color(const float3 dir)
{
    float3 sky = sky_color(dir);
    const float veil = biome_fog_sky_veil(dir);
    UNITY_BRANCH
    if (veil > 0.0f) sky = lerp(sky, biome_fog_color(), veil);
    return sky;
}

// Amount of biome fog over dist blocks from the camera, 0 to _VoxelBiomeFogParams.x.
float biome_fog_amount(const float dist)
{
    return _VoxelBiomeFogParams.x * (1.0f - exp(-_VoxelBiomeFog.a * dist));
}

// Sky light levels between which the biome fog fades in, at a surface as at the camera
// (VoxelPostProcessHandler.AirFogSkyLightMin / AirFogSkyLightFull): none at the lower or below (underground: caves,
// halls, deep overhangs), all from the upper up.
#define BIOME_FOG_SKY_MIN 2.0f
#define BIOME_FOG_SKY_FULL 8.0f

// The air in front of a surface underground that stays clear, in blocks: a cave wall beside the camera keeps its own
// colour, and a cave mouth further away lies behind the mist like the rock around it (DEC-1225).
#define BIOME_FOG_CLEAR 24.0f

// How open to the sky a surface with sky light level sky lies (0-15, its corners over the face), 0 to 1.
float biome_fog_exposure(const float sky)
{
    return saturate((sky - BIOME_FOG_SKY_MIN) / (BIOME_FOG_SKY_FULL - BIOME_FOG_SKY_MIN));
}

// The sky light level at a face, 0-15, interpolated over its corners like the light.
float face_sky_light(const uint4 packed, const float2 face_uv)
{
    return interpolate_corners(get_sky_light(packed), face_uv);
}

// The sky colour in the view direction, as VoxelSky.shader draws it (gradient, glow, stars, sun and moon, the biome
// fog's veil), so fully fogged terrain disappears into the sky behind it. The clouds see the fog through
// VoxelClouds.shader.
float3 horizon_fog_color(const float3 viewDirWS)
{
    return veiled_sky_color(viewDirWS);
}

// Amount of horizon fog at a world position, 0 to 1. Only the horizontal distance counts, measured as a square like
// the drawn chunks (the larger of |x| and |z|), so height and the view's pitch never add fog. The fade rises
// exponentially from 0 at its start to 1 at the edge of the drawn chunks.
float horizon_fog_amount(const float3 positionWS)
{
    const float2 d = abs(positionWS.xz - _WorldSpaceCameraPos.xz);
    const float t = saturate((max(d.x, d.y) - _VoxelFogParams.x) * _VoxelFogParams.y);
    return (exp(_VoxelFogCurve.x * t) - 1.0f) * _VoxelFogCurve.y * _VoxelFogParams.z;
}

// Blends color into the biome fog (AD-186): over the whole way to a surface under the open sky, without the first
// BIOME_FOG_CLEAR blocks to one without sky light (sky, 0-15; biome_fog_exposure), and linear between; then into the
// horizon fog. The sky colour is only worked out where there is fog.
float3 apply_horizon_fog(const float3 color, const float3 positionWS, const float sky)
{
    const float3 to = positionWS - _WorldSpaceCameraPos;
    float3 result = color;
    UNITY_BRANCH
    if (_VoxelBiomeFog.a > 0.0f)
    {
        const float3 mist = _VoxelBiomeFogParams.z > 0.5f ? veiled_sky_color(normalize(to)) : biome_fog_color();
        const float dist = length(to);
        const float clear_air = min(dist, BIOME_FOG_CLEAR) * (1.0f - biome_fog_exposure(sky));
        result = lerp(result, mist, biome_fog_amount(dist - clear_air));
    }

    const float fog = horizon_fog_amount(positionWS);
    UNITY_BRANCH
    if (fog > 0.0f) result = lerp(result, horizon_fog_color(normalize(to)), fog);
    return result;
}

// apply_horizon_fog for a surface in the open air (full sky light).
float3 apply_horizon_fog(const float3 color, const float3 positionWS)
{
    return apply_horizon_fog(color, positionWS, 15.0f);
}

// The camera inside a liquid (VoxelPostProcessHandler.SetLiquidGlobals; all 0 = off, the value of an unset global).
// Seen from inside, a liquid's boundary shows what lies beyond only inside Snell's window, the cone of 48.6° around
// its outward normal for water; outside it, it mirrors the deep liquid (total internal reflection).
// _VoxelLiquidView: x = 1 while the camera is in a liquid and the look is on, y = cosine of the window's half-angle,
// z = half-width of the window's edge in cosine, w = brightness of the mirror (times the fog's depth darkening at the
// camera).
float4 _VoxelLiquidView;
// rgb = the fog colour of the liquid the camera is in (linear, before the light), a = its own light (0-1).
float4 _VoxelLiquidFogColor;
// x = how far the window has faded into a glow by the camera's depth (0-1), y = brightness of the glow, z = how far the
// surface's wave pattern bends the window's edge (in cosine), w = the factor on the surface's own alpha seen from below
// (0.05-1.5, 1 = as from above, also without the mirror; 0 = the camera is not in a liquid).
float4 _VoxelLiquidWindow;
// The mirror around the window, starting at the surface's own opacity at the window's edge: x = how opaque it grows,
// y = the distance in blocks from the eye at which it has grown 95 % of the way, z = how far it also grows with the
// angle past the window's edge (0-1), w spare.
float4 _VoxelLiquidMirror;
// e-folds of the mirror's growth over _VoxelLiquidMirror.y: 1 - e^-3 = 95 % (VoxelPostProcessHandler.MirrorGrowthEFolds)
#define MIRROR_GROWTH_E_FOLDS 3.0f

// How opaque the mirror is at a point of the boundary dist blocks from the eye, seen at the cosine cos_out between the
// view ray and the boundary's outward normal (VoxelPostProcessHandler.MirrorOpacity): the surface's own opacity
// (start) at the window's edge, so the window runs into the mirror without a jump, growing towards _VoxelLiquidMirror.x
// exponentially with the distance, as light is lost along a path through water, and with the angle past the edge (0 at
// the edge, 1 at grazing); either can close it.
float liquid_mirror_opacity(const float start, const float dist, const float cos_out)
{
    const float by_distance = 1.0f - exp(-MIRROR_GROWTH_E_FOLDS * dist / max(_VoxelLiquidMirror.y, 1e-3f));
    const float by_angle = _VoxelLiquidMirror.z * saturate(1.0f - cos_out / max(_VoxelLiquidView.y, 1e-3f));
    return lerp(start, max(start, _VoxelLiquidMirror.x), 1.0f - (1.0f - by_distance) * (1.0f - by_angle));
}

// How much of a liquid boundary seen from inside is a mirror, 0 to 1, from the cosine between the view ray and the
// boundary's outward normal.
float liquid_mirror_amount(const float cos_out)
{
    return _VoxelLiquidView.x * (1.0f - smoothstep(_VoxelLiquidView.y - _VoxelLiquidView.z,
                                                   _VoxelLiquidView.y + _VoxelLiquidView.z, cos_out));
}

// The fog's light: an open-sky voxel's, never below the ambient or the liquid's own light (as UnderwaterFog.shader).
float3 liquid_fog_light()
{
    return max(_VoxelSkyBrightness * _VoxelSkyTint.rgb, max(_VoxelAmbient, _VoxelLiquidFogColor.a));
}

// The deep liquid as the mirror shows it: the fog colour, lit like the underwater fog looking down.
float3 liquid_mirror_color()
{
    return _VoxelLiquidFogColor.rgb * liquid_fog_light() * _VoxelLiquidView.w;
}

// The window seen from deep down: the light coming through it, a glow brighter than the mirror. It is drawn 15 % of
// the way to the sky's light, so it can get brighter where the fog colour's blue is already full, but stays blue.
float3 liquid_glow_color()
{
    return lerp(_VoxelLiquidFogColor.rgb * liquid_fog_light(), _VoxelSkyBrightness * _VoxelSkyTint.rgb, 0.15f) *
        _VoxelLiquidWindow.y;
}

// Sun height (the y of the direction towards it) at which the face shade has turned fully to the sun.
static const float SUN_SHADE_RISE = 0.2f;

// Face shade: the brightness of a face by its direction, so the sides of a block read apart. shade = (top, bottom,
// ±x sides, ±z sides). With the sun below the horizon (or no sun) the fixed values, a slanted quad (a plant's cross
// plane) blending between them by its normal. While the sun is up, by the face's angle to the sun: the bottom
// value facing away from it, the top value facing it (half Lambert), so the sunny side of a block is the brightest
// and the shade moves with the day. The turn takes the sun's rise to SUN_SHADE_RISE. _VoxelFaceShadeStrength pulls
// the result towards 1.
float face_shade(const float4 shade, const float3 normal)
{
    const float3 n = abs(normal);
    const float sides = dot(n.xz, shade.zw) / max(n.x + n.z, 1e-4f);
    const float by_direction = lerp(sides, normal.y >= 0.0f ? shade.x : shade.y, n.y);
    const float by_sun = lerp(shade.y, shade.x, 0.5f * dot(normal, _VoxelSunDirection.xyz) + 0.5f);
    const float shade_value = lerp(by_direction, by_sun, smoothstep(0.0f, SUN_SHADE_RISE, _VoxelSunDirection.y));
    return lerp(1.0f, shade_value, _VoxelFaceShadeStrength);
}

float calc_glow(const float glow_data)
{
    return 1.0f + glow_data / 8.0f;
}

// ── Biome tint (DEC-119, DEC-122) ─────────────────────────────────────────────────────────────────────────────────
// The biome colours around the player by world x/z (BiomeTintMap): slice 0 the water colour, 1 the grass colour,
// 2 the plant colour, 3 the leaf litter colour (DEC-206); one texel per 4 x 4 block columns, repeating; _VoxelBiomeTintParams.x = 1 / map size in blocks.
TEXTURE2D_ARRAY(_VoxelBiomeTint);
SAMPLER(sampler_linear_repeat);
float4 _VoxelBiomeTintParams;

#define BIOME_TINT_WATER 0u

// Linear-light mean of the tinted pixels of every grey tint tile (Docs/Tools/make_tint_tiles.py, Voxel.BiomeTintGreyMean),
// so a tile multiplied by colour / TINT_GREY_MEAN shows the biome colour as its mean.
#define TINT_GREY_MEAN 0.70f
#define TINT_NO_MASK 0xFFFFu

// The biome colour of tint map slice `layer` at a world position: four bilinear taps two blocks apart diagonally, so
// the colour blends over about 16 blocks between biomes.
float3 biome_tint_color(const float3 positionWS, const uint layer)
{
    const float d = 2.0f * _VoxelBiomeTintParams.x;
    const float2 uv = positionWS.xz * _VoxelBiomeTintParams.x;
    float3 sum = SAMPLE_TEXTURE2D_ARRAY_LOD(_VoxelBiomeTint, sampler_linear_repeat, uv + float2(-d, -d), layer, 0).rgb;
    sum += SAMPLE_TEXTURE2D_ARRAY_LOD(_VoxelBiomeTint, sampler_linear_repeat, uv + float2(d, -d), layer, 0).rgb;
    sum += SAMPLE_TEXTURE2D_ARRAY_LOD(_VoxelBiomeTint, sampler_linear_repeat, uv + float2(-d, d), layer, 0).rgb;
    sum += SAMPLE_TEXTURE2D_ARRAY_LOD(_VoxelBiomeTint, sampler_linear_repeat, uv + float2(d, d), layer, 0).rgb;
    return sum * 0.25f;
}

// The cave layer of the map (CaveWaterTint): one byte per cave biome cell, a chunk per slot, y contiguous;
// _VoxelBiomeTintParams.z = map size in chunks, 0 without the layer. _VoxelCaveWater: the water colour of each cave
// biome, a = how much of the surface water's colour it replaces.
StructuredBuffer<uint> _VoxelCaveBiomes;
float4 _VoxelCaveWater[CAVE_BIOME_COUNT];

float4 cave_cell_water(const int3 cell)
{
    if (cell.y < 0 || cell.y >= CAVE_CELLS_Y) return 0.0f;
    const int size = (int)_VoxelBiomeTintParams.z;
    const int2 chunk = cell.xz >> CAVE_CELLS_XZ_SHIFT;
    const int2 slot = ((chunk % size) + size) % size;
    const int2 local = cell.xz & (CAVE_CELLS_XZ - 1);
    const uint i = (uint)((local.x * CAVE_CELLS_XZ + local.y) * CAVE_CELLS_Y + cell.y);
    const uint word = _VoxelCaveBiomes[(uint)(slot.x + slot.y * size) * CAVE_CHUNK_WORDS + (i >> 2)];
    const float4 water = _VoxelCaveWater[min((word >> ((i & 3u) * 8u)) & 0xFFu, CAVE_BIOME_COUNT - 1u)];
    return float4(water.rgb * water.a, water.a);
}

// The cave water round a world position, blended over the 8 cells whose centres surround it: rgb weighted, a = the
// weight; colour the water with surface * (1 - a) + rgb.
float4 cave_water_tint(const float3 positionWS)
{
    if (_VoxelBiomeTintParams.z < 1.0f) return 0.0f;
    const float3 q = positionWS / (float)CAVE_CELL_SIZE - 0.5f;
    const int3 cell = (int3)floor(q);
    const float3 t = q - floor(q);
    float4 sum = 0.0f;
    for (int i = 0; i < 8; i++)
    {
        const int3 d = int3(i & 1, (i >> 1) & 1, i >> 2);
        const float3 w = lerp(1.0f - t, t, (float3)d);
        sum += cave_cell_water(cell + d) * (w.x * w.y * w.z);
    }
    return sum;
}

// Biome tint word per texture index of the material's texture array (VoxelRegistry): bits 0-1 the tint map slice
// (0 = not tinted), bit 2 set when tinted through a mask, bits 16-31 the mask's slice in _VoxelTintMasks.
StructuredBuffer<uint> _VoxelTexTint;

// The tinted parts of the side faces (grass band over dirt): alpha 1 = tinted. Filtered like the voxel textures
// (VoxelRegistry.SetTextureFilter).
TEXTURE2D_ARRAY(_VoxelTintMasks);
SAMPLER(sampler_VoxelTintMasks);

// The factor a texture's colour is multiplied by at a vertex (biome colour / TINT_GREY_MEAN; 1 when the texture is
// not tinted) and its mask slice (TINT_NO_MASK = the whole face).
void texture_tint(const uint texIndex, const float3 positionWS, out float3 factor, out uint mask)
{
    const uint word = _VoxelTexTint[texIndex];
    const uint layer = word & 3u;
    factor = layer != 0u ? biome_tint_color(positionWS, layer) * (1.0f / TINT_GREY_MEAN) : 1.0f;
    mask = (word & 4u) != 0u ? word >> 16 : TINT_NO_MASK;
}

// The albedo with the biome tint: multiplied by factor where the mask says so (everywhere without a mask).
float3 apply_texture_tint(const float3 albedo, const float3 factor, const uint mask, const float2 uv)
{
    const float2 dx = ddx(uv), dy = ddy(uv); // outside the branch: the mask can change inside a pixel quad
    float m = 1.0f;
    [branch] if (mask != TINT_NO_MASK)
        m = SAMPLE_TEXTURE2D_ARRAY_GRAD(_VoxelTintMasks, sampler_VoxelTintMasks, voxel_tex_uv(uv), mask, dx, dy).a;
    return albedo * lerp(1.0f, factor, m);
}

#endif
