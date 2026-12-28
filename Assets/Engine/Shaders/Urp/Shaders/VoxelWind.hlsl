#ifndef VOXEL_WIND_INCLUDED
#define VOXEL_WIND_INCLUDED

#include "../VoxelCommon.hlsl"

// The sway of a plant's corner. It depends on the plant's column, the corner's place in the plant and the time alone, so
// all quads and pieces of one plant agree at the corners they share, in every pass. One exception: in air the sky light of
// the piece's own cell counts too, so where it falls by a level from one piece to the next (under a crown, at the edge of
// a cave) their joint is off by up to 0.017 blocks. Sideways only: no gap to the ground, no change at the water line.
// Values and phases come from VoxelWind.cs.

float4 _VoxelWind; // x = 1 on, 0 off; y = most a hanging plant's end goes; z = distance without movement; w = 1 / fade length
float4 _VoxelWindRule; // way of the free end of a plant one block high and its fall per further block, in air (xy) and water (zw)
float4 _VoxelWindPhase; // of the four waves in air, 0 to 2 pi
float4 _VoxelWindWaterPhase; // xy: of the two waves under water

static const float2 WIND_DIRECTION = float2(0.857f, 0.515f);

// Push of the wind on a column at p (world x, z). A long gust runs with the wind, stronger and weaker over the land; a
// small swing along and across keeps a plant from standing still between two gusts. At most 1.02 long.
float2 wind_air(const float2 p)
{
    const float2 side = float2(-WIND_DIRECTION.y, WIND_DIRECTION.x);
    const float along = dot(p, WIND_DIRECTION), across = dot(p, side);
    const float gust = 0.5f + 0.5f * sin(along * 0.27f + across * 0.06f - _VoxelWindPhase.x);
    const float land = 0.65f + 0.35f * sin(along * 0.07f - across * 0.13f - _VoxelWindPhase.y);
    const float swing = sin(along * 0.62f + across * 0.33f - _VoxelWindPhase.z);
    const float cross_swing = sin(across * 0.55f + along * 0.2f - _VoxelWindPhase.w);
    const float lean = gust * gust * land;
    return WIND_DIRECTION * (0.85f * lean + 0.15f * swing * (0.4f + 0.6f * lean)) + side * (0.14f * cross_swing);
}

// The swell under water, at a height as well, so long kelp waves along its stem. At most 1.2 in x and 0.85 in z.
float2 wind_water(const float2 p, const float y)
{
    const float a = sin(dot(p, float2(0.31f, 0.17f)) + 0.35f * y - _VoxelWindWaterPhase.x);
    const float b = sin(dot(p, float2(-0.19f, 0.41f)) + 0.5f * y - _VoxelWindWaterPhase.y);
    return float2(0.85f, 0.4f) * a + float2(-0.35f, 0.45f) * b;
}

// How far a place of a plant goes at a push of 1, in blocks, from its distance to the hold and to the free end
// (VoxelWind.Reach explains the rule).
float wind_reach(const uint kind, float to_hold, float to_end)
{
    to_hold = min(to_hold, (float)WIND_PIECES_MAX);
    const float height = max(to_hold + clamp(to_end, 0.0f, (float)WIND_PIECES_MAX), 1.0f);
    const float s = saturate(to_hold / height);
    const float2 rule = kind == WIND_IN_WATER ? _VoxelWindRule.zw : _VoxelWindRule.xy;
    float way = rule.x / (1.0f + rule.y * (min(height, 8.0f) - 1.0f));
    if (kind == WIND_HANGING) way = min(way, _VoxelWind.y);
    // A standing plant is stiff at its foot; one under water or hanging bends from close to its hold
    return way * (kind == WIND_STANDING ? s * sqrt(s) : sqrt(s));
}

// Sideways shift of a corner. position: the point's (the same x and z for all pieces of a plant); corner: from there.
float3 plant_sway(const uint4 packed, const float3 position, const float3 corner, const float3 camera)
{
    const uint kind = get_plant_wind_kind(packed);
    if (kind == WIND_NONE || _VoxelWind.x == 0.0f) return 0.0f;
    const float3 rest = position + corner;
    const float fade = saturate((_VoxelWind.z - distance(rest, camera)) * _VoxelWind.w);
    if (fade == 0.0f) return 0.0f;

    const uint2 pieces = get_plant_pieces(packed);
    const bool hangs = kind == WIND_HANGING;
    const float reach = wind_reach(kind, (float)pieces.x + (hangs ? 1.0f - corner.y : corner.y),
                                   (float)pieces.y + (hangs ? corner.y : 1.0f - corner.y));
    float2 push;
    if (kind == WIND_IN_WATER) push = wind_water(position.xz, rest.y);
    else
    {
        // Under the open sky only: half the wind at sky light 7, none in caves. All corners of a piece have the light of its
        // cell; the pieces of a stacked plant may differ by a level (see the top)
        const float sky = (float)(packed.y & 0xF);
        push = wind_air(position.xz) * saturate((sky - 3.0f) / 8.0f);
    }
    push *= reach * fade;
    return float3(push.x, 0.0f, push.y);
}

#endif
