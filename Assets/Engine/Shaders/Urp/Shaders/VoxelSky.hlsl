#ifndef VOXEL_SKY_INCLUDED
#define VOXEL_SKY_INCLUDED

// The sky as VoxelSky.shader draws it, shared with the horizon fog so fully fogged terrain shows exactly the sky
// behind it: the gradient with the sun-side glow, the stars, the sun and the moon. Included by VoxelShaderCommon.hlsl
// after its sky globals (_VoxelHorizonColor, _VoxelZenithColor, _VoxelFogParams.w = gradient power,
// _VoxelSunDirection). VoxelWorldRenderer sets everything per frame from the sky material (SkyPalette); the colours
// are linear.

// rgb = glow colour, a = its strength now (strongest with the sun at the horizon)
float4 _VoxelSkyGlowColor;
// x = night amount (stars), y = star density (share of cells with a star), z = 1 with a sun, w = unused
float4 _VoxelSkyParams;
// x = sun half-size, y = moon half-size (tangent of the half angle), z = sun halo, w = moon halo strength
float4 _VoxelSkyBodies;
// World direction to the sky frame, the sun light's own frame: the sun at -z, the moon at +z, so the stars, the sun
// and the moon turn together and the squares keep their edges along the path.
float4x4 _VoxelSkyRotation;

// Star cells per cube face edge: a cell is about 0.7 degrees.
static const float STAR_CELLS = 160.0f;
// Sun and moon are 8 x 8 texel squares.
static const float BODY_TEXELS = 8.0f;

uint sky_hash(uint2 v)
{
    uint h = v.x * 374761393u + v.y * 668265263u;
    h = (h ^ (h >> 13)) * 1274126177u;
    return h ^ (h >> 16);
}

float sky_hash01(uint2 v)
{
    return (sky_hash(v) & 0xFFFFFFu) / 16777215.0f;
}

// The gradient from horizon to zenith with the glow on the sun's side, low in the sky. Below the horizon the sky keeps
// its horizon colour.
float3 sky_gradient(const float3 dir)
{
    const float t = pow(saturate(dir.y), _VoxelFogParams.w);
    float3 sky = lerp(_VoxelHorizonColor.rgb, _VoxelZenithColor.rgb, t);

    const float2 sun_h = _VoxelSunDirection.xz;
    const float az = dot(dir.xz, sun_h) * rsqrt(max(dot(dir.xz, dir.xz) * dot(sun_h, sun_h), 1e-8f));
    const float fan = pow(saturate(az * 0.5f + 0.5f), 4.0f);
    const float low = 1.0f - smoothstep(0.0f, 0.45f, dir.y);
    return lerp(sky, _VoxelSkyGlowColor.rgb, saturate(_VoxelSkyGlowColor.a * fan * low));
}

// Pixel stars on a cube around the sky frame: one star in some cells, a square of its own size and brightness.
float sky_stars(const float3 p, const float above)
{
    const float3 a = abs(p);
    uint face;
    float2 uv;
    if (a.x >= a.y && a.x >= a.z) { face = p.x > 0 ? 0u : 1u; uv = p.yz / a.x; }
    else if (a.y >= a.z) { face = p.y > 0 ? 2u : 3u; uv = p.xz / a.y; }
    else { face = p.z > 0 ? 4u : 5u; uv = p.xy / a.z; }

    const float2 g = (uv * 0.5f + 0.5f) * STAR_CELLS;
    const uint2 cell = (uint2)floor(g);
    const uint2 key = uint2(cell.x + face * 1024u, cell.y);
    if (sky_hash01(key) >= _VoxelSkyParams.y) return 0.0f;

    const float2 f = g - floor(g);
    const float size = 0.22f + 0.18f * sky_hash01(key + uint2(17u, 3u));
    const float2 centre = 0.25f + 0.5f * float2(sky_hash01(key + uint2(5u, 11u)), sky_hash01(key + uint2(29u, 7u)));
    const float2 d = abs(f - centre);
    const float on = max(d.x, d.y) < size * 0.5f ? 1.0f : 0.0f;
    return on * (0.55f + 0.45f * sky_hash01(key + uint2(41u, 13u))) * above;
}

// Texel (0..7) of a pixel body around the sky frame axis `side` (-1 sun, +1 moon), or -1 outside it.
float2 sky_body_texel(const float3 p, const float side, const float half_size)
{
    const float z = p.z * side;
    if (z <= 0.0f) return -1.0f;
    const float2 uv = p.xy / (z * half_size);
    if (max(abs(uv.x), abs(uv.y)) >= 1.0f) return -1.0f;
    return floor((uv * 0.5f + 0.5f) * BODY_TEXELS);
}

// Soft round halo around a direction: exp(-(angle / width)^2), with angle^2 about 2 (1 - cos).
float sky_halo(const float3 dir, const float3 centre, const float width)
{
    const float a2 = 2.0f * saturate(1.0f - dot(dir, centre));
    return exp(-a2 / (width * width));
}

float3 srgb_to_linear_sky(const float3 c)
{
    #if defined(UNITY_COLORSPACE_GAMMA)
    return c;
    #else
    return pow(abs(c), 2.2f);
    #endif
}

// The whole sky in a direction (no clouds): gradient and glow, stars, halos, sun and moon.
float3 sky_color(const float3 dir)
{
    float3 sky = sky_gradient(dir);
    if (_VoxelSkyParams.z < 0.5f) return sky; // no sun light: no bodies, no stars

    const float above = saturate(dir.y * 50.0f);
    const float3 p = mul((float3x3)_VoxelSkyRotation, dir);

    // --- stars, fading in at dusk and near the horizon ---
    if (_VoxelSkyParams.x > 0.0f)
    {
        const float star = sky_stars(p, saturate(dir.y * 8.0f)) * _VoxelSkyParams.x;
        sky = lerp(sky, srgb_to_linear_sky(float3(0.92f, 0.94f, 1.0f)), star);
    }

    // --- halos ---
    const float3 sun_dir = _VoxelSunDirection.xyz;
    const float sun_up = saturate((sun_dir.y + 0.08f) * 8.0f);
    const float moon_up = saturate((-sun_dir.y + 0.08f) * 8.0f);
    sky += srgb_to_linear_sky(float3(1.0f, 0.85f, 0.55f)) *
        (_VoxelSkyBodies.z * sun_up * sky_halo(dir, sun_dir, _VoxelSkyBodies.x * 3.5f) * saturate(dir.y * 50.0f + 1.0f));
    sky += srgb_to_linear_sky(float3(0.6f, 0.7f, 0.9f)) *
        (_VoxelSkyBodies.w * moon_up * sky_halo(dir, -sun_dir, _VoxelSkyBodies.y * 3.0f) * above);

    // --- sun: a full yellow core inside an orange rim, warmer while the glow is strong ---
    const float2 st = sky_body_texel(p, -1.0f, _VoxelSkyBodies.x);
    if (st.x >= 0.0f)
    {
        const bool rim = st.x == 0.0f || st.y == 0.0f || st.x == BODY_TEXELS - 1.0f || st.y == BODY_TEXELS - 1.0f;
        float3 sun = rim ? float3(1.0f, 0.72f, 0.26f) : float3(1.0f, 0.90f, 0.50f);
        sun = lerp(sun, float3(1.0f, 0.62f, 0.24f), _VoxelSkyGlowColor.a * (rim ? 0.6f : 0.35f));
        sky = lerp(sky, srgb_to_linear_sky(sun), above);
    }

    // --- moon: pale grey-blue with a darker rim and a few crater texels ---
    const float2 mt = sky_body_texel(p, 1.0f, _VoxelSkyBodies.y);
    if (mt.x >= 0.0f)
    {
        const bool rim = mt.x == 0.0f || mt.y == 0.0f || mt.x == BODY_TEXELS - 1.0f || mt.y == BODY_TEXELS - 1.0f;
        const uint id = (uint)(mt.y * BODY_TEXELS + mt.x);
        // craters at (2,2) (5,2) (5,3) (2,5) (3,5) (4,4)
        const bool crater = id == 18u || id == 21u || id == 29u || id == 42u || id == 43u || id == 36u;
        const float3 moon = rim ? float3(0.74f, 0.78f, 0.88f) : crater ? float3(0.62f, 0.66f, 0.76f) : float3(0.86f, 0.89f, 0.96f);
        sky = lerp(sky, srgb_to_linear_sky(moon), above);
    }
    return sky;
}

#endif
