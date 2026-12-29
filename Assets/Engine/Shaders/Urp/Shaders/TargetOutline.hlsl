#ifndef TARGET_OUTLINE_INCLUDED
#define TARGET_OUTLINE_INCLUDED

#include "VoxelWind.hlsl"

// Sideways shift of a corner of the frame round the targeted voxel: that of the leaf block's own corner there (leaf_sway), so
// the frame stays on its block in the wind. box: the corner in the frame's box, 0 or 1 on each axis; still: a bit per
// corner that stands still, at x + 2y + 4z (ChunkManager.StillCorners), all of them for a voxel that is no leaf block;
// placed: where the frame's corner rests, a hair beside the block's.
float3 outline_sway(const float3 box, const uint still, const float3 placed, const float3 camera)
{
    const uint3 side = (uint3)round(box);
    uint4 packed = 0u;
    set_still_corners(packed, still >> (side.x + 2u * side.y + 4u * side.z) & 1u);
    return leaf_sway(packed, round(placed), 0u, camera);
}

#endif
