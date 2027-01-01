#ifndef VOXEL_DETAIL_INCLUDED
#define VOXEL_DETAIL_INCLUDED

#include "../VoxelGpuConstants.hlsl"

// From how many blocks from the camera on parts of the picture stand still or get simpler, set in one place
// (DetailLimits.cs): x = leaves, y = plants, z = liquids, w = caustics; 0 (never set) = no limit. _VoxelDetailFade holds
// 1 / length over which each goes over, always before its limit, so nothing jumps there.
float4 _VoxelDetail;
float4 _VoxelDetailFade;

// 1 with all detail, 0 from the limit on
float detail_fade(const float3 position, const float3 camera, const float limit, const float per_block)
{
    return limit <= 0.0f ? 1.0f : saturate((limit - distance(position, camera)) * per_block);
}

// Whether the whole partition round a place lies farther from the camera than a limit, given squared. The one test for the
// leaves: where it holds, the vertex shader folds the faces between leaf blocks (is_far_leaf) and the page culling leaves
// out the pages that hold nothing else (folded_leaves in PageCulling.compute). Two tests that differ would tear holes.
bool is_partition_beyond(const float3 inside, const float3 camera, const float limit_sq)
{
    const float3 low = floor(inside / (float)PARTITION_SIZE) * (float)PARTITION_SIZE;
    const float3 way = clamp(camera, low, low + (float)PARTITION_SIZE) - camera;
    return dot(way, way) > limit_sq;
}

// Colours what lies beyond a limit (console command detail mark on); beyond: how far it is there, 0 to 1. Only under
// VOXEL_DETAIL_MARK: without it the shaders have nothing of this.
#if defined(VOXEL_DETAIL_MARK)
static const float3 MARK_LEAVES = float3(1.0f, 0.1f, 0.05f); // closed; those that only lose their wind:
static const float3 MARK_LEAVES_FADE = float3(1.0f, 0.9f, 0.0f);
static const float3 MARK_PLANTS = float3(0.1f, 0.3f, 1.0f);
static const float3 MARK_LIQUIDS = float3(1.0f, 0.5f, 0.0f);
static const float3 MARK_CAUSTICS = float3(1.0f, 0.0f, 0.9f);

float3 mark_detail(const float3 colour, const float3 mark, const float beyond)
{
    return lerp(colour, mark * (0.25f + dot(colour, 0.4f)), 0.7f * beyond);
}
#endif

#endif
