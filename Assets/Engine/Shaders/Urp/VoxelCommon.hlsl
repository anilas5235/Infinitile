#ifndef VOXEL_COMMON_INCLUDED
#define VOXEL_COMMON_INCLUDED

#include "VoxelGpuConstants.hlsl"

// ─────────────────────────────────────────────────────────────────────────────
// Structs
// ─────────────────────────────────────────────────────────────────────────────

struct PointData
{
    float3 position; // Voxel position in partition local space
    // x: quadIndex(u16) | texIndex(u14) | liquidStep(u1) | caustics(u1)
    // y: sky (4 corners × u4) | red (4 corners × u4)
    // z: ao(u8) | volumeFog(u6, slot, 0 = none) | cutout(u1) | liquidTop(u1) | surfaceAlpha(unorm8) | glow(u8)
    // w: green (4 corners × u4) | blue (4 corners × u4)
    // A point of a plant that sways is no liquid and has no fog. It carries its wind there (set_plant_wind): in place of
    // volumeFog the pieces to its hold (u3) and to its free end (u3), in place of liquidTop and liquidStep its kind (u2).
    // A cut-out point (leaves) carries there which corners of its quad stand still in the wind (u4, set_still_corners),
    // and in place of liquidStep whether it lies between two leaf blocks of its partition (get_leaf_inner).
    // Corner order inside each 16-bit channel: up-left, up-right, down-right, down-left (UV space).
    uint4 packed;
};

// ─────────────────────────────────────────────────────────────────────────────
// Quad buffer
// ─────────────────────────────────────────────────────────────────────────────

struct QuadData
{
    float3 position00; // vertex offset from voxel origin
    float3 position01;
    float3 position02;
    float3 position03;
    float3 normal;
    float3 up;
    float3 right;
    float2 uv00;
    float2 uv01;
    float2 uv02;
    float2 uv03;
    uint flags; // glow (QUAD_GLOW_MASK), least block light (4 bits at QUAD_EMISSION_SHIFT), QUAD_FLAG_NO_AO
};

StructuredBuffer<QuadData> _Quad_buffer;

// The face direction a quad's points are grouped by in the solid render pages (FaceDirections.Of on the C# side): the
// axis direction of its normal when all four corners lie on one plane of that axis, else FACE_DIRECTION_OTHER. The
// normal follows the winding of the triangle 00-01-02, so such a quad faces away from every point behind its plane.
uint face_direction(in QuadData quad)
{
    uint direction = FACE_DIRECTION_OTHER;
    if (quad.position00.x == quad.position01.x && quad.position00.x == quad.position02.x &&
        quad.position00.x == quad.position03.x && quad.normal.x != 0.0f)
        direction = quad.normal.x > 0.0f ? 0u : 1u;
    else if (quad.position00.y == quad.position01.y && quad.position00.y == quad.position02.y &&
        quad.position00.y == quad.position03.y && quad.normal.y != 0.0f)
        direction = quad.normal.y > 0.0f ? 2u : 3u;
    else if (quad.position00.z == quad.position01.z && quad.position00.z == quad.position02.z &&
        quad.position00.z == quad.position03.z && quad.normal.z != 0.0f)
        direction = quad.normal.z > 0.0f ? 4u : 5u;
    return direction;
}

// ─────────────────────────────────────────────────────────────────────────────
// Packed data accessors
// ─────────────────────────────────────────────────────────────────────────────

uint get_quad_index(in uint4 packed)
{
    return packed.x & 0xFFFF;
}

void set_quad_index(inout uint4 packed, uint quad_index)
{
    packed.x = (packed.x & 0xFFFF0000) | (quad_index & 0xFFFF);
}

// A texture array holds at most 2048 layers, so 14 bits are plenty; bit 30 is the liquid step, bit 31 the caustics flag.
uint get_tex_index(in uint4 packed)
{
    return packed.x >> 16 & 0x3FFF;
}

void set_tex_index(inout uint4 packed, uint tex_index)
{
    packed.x = (packed.x & 0xC000FFFF) | ((tex_index & 0x3FFF) << 16);
}

// A liquid's side face above a lower liquid surface (a step in a lava flow): it reaches LIQUID_SURFACE_DROP further
// down, to that surface.
bool get_liquid_step(in uint4 packed)
{
    return (packed.x >> 30 & 1) != 0;
}

void set_liquid_step(inout uint4 packed, in bool liquid_step)
{
    packed.x = (packed.x & 0xBFFFFFFF) | ((liquid_step ? 1u : 0u) << 30); // bit 30
}

// The face lies under a liquid that lets the sky's light through (water): the voxel shaders draw the light pattern
// of the waves on it.
bool get_caustics(in uint4 packed)
{
    return (packed.x >> 31) != 0;
}

void set_caustics(inout uint4 packed, in bool caustics)
{
    packed.x = (packed.x & 0x7FFFFFFF) | ((caustics ? 1u : 0u) << 31); // bit 31
}

// Per-corner light, four 4-bit corners per channel (ul, ur, dr, dl). Voxel light is sky|R|G|B with sky in
// bits 12-15 and B in bits 0-3 (VoxelLight on the C# side).
uint4 unpack_corners(uint bits)
{
    return uint4(bits & 0xF, bits >> 4 & 0xF, bits >> 8 & 0xF, bits >> 12 & 0xF);
}

uint pack_corners(in uint4 corners)
{
    return (corners.x & 0xF) | ((corners.y & 0xF) << 4) | ((corners.z & 0xF) << 8) | ((corners.w & 0xF) << 12);
}

uint4 get_sky_light(in uint4 packed)
{
    return unpack_corners(packed.y & 0xFFFF);
}

uint4 get_red_light(in uint4 packed)
{
    return unpack_corners(packed.y >> 16);
}

uint4 get_green_light(in uint4 packed)
{
    return unpack_corners(packed.w & 0xFFFF);
}

uint4 get_blue_light(in uint4 packed)
{
    return unpack_corners(packed.w >> 16);
}

// Sets all four channels from the corners' voxel light values (sky|R|G|B each, corners ul, ur, dr, dl).
void set_corner_light(inout uint4 packed, in uint4 corner_light)
{
    uint4 sky = corner_light >> 12 & 0xF;
    uint4 red = corner_light >> 8 & 0xF;
    uint4 green = corner_light >> 4 & 0xF;
    uint4 blue = corner_light & 0xF;
    packed.y = pack_corners(sky) | (pack_corners(red) << 16);
    packed.w = pack_corners(green) | (pack_corners(blue) << 16);
}

uint get_ao(in uint4 packed)
{
    return packed.z & 0xFF;
}

void set_ao(inout uint4 packed, uint ao)
{
    packed.z = (packed.z & 0xFFFFFF00) | (ao & 0xFF);
}

// Slot of the voxel's volume fog in _VoxelVolumeFog; 0 = none.
uint get_volume_fog(in uint4 packed)
{
    return packed.z >> 8 & VOLUME_FOG_SLOT_MASK;
}

void set_volume_fog(inout uint4 packed, in uint slot)
{
    packed.z = (packed.z & ~(VOLUME_FOG_SLOT_MASK << 8)) | ((slot & VOLUME_FOG_SLOT_MASK) << 8); // bits 8-13
}

// Foliage layer: how a plant sways (WIND_STANDING...), WIND_NONE for one that does not.
uint get_plant_wind_kind(in uint4 packed)
{
    return (packed.z >> 15 & 1u) | (packed.x >> 30 & 1u) << 1;
}

// Foliage layer: whole blocks between a plant's cell and its hold (x) and its free end (y), at most WIND_PIECES_MAX.
uint2 get_plant_pieces(in uint4 packed)
{
    return uint2(packed.z >> 8 & 7u, packed.z >> 11 & 7u);
}

void set_plant_wind(inout uint4 packed, in uint kind, in uint2 pieces)
{
    packed.x = (packed.x & 0xBFFFFFFF) | (kind >> 1 & 1u) << 30;
    packed.z = (packed.z & 0xFFFF40FF) | (pieces.x & 7u) << 8 | (pieces.y & 7u) << 11 | (kind & 1u) << 15;
}

// Alpha cut-out (leaves): the pixel is either drawn or not, in the cut-out pass with the opaque blocks.
bool get_cutout(in uint4 packed)
{
    return (packed.z >> 14 & 1) != 0;
}

void set_cutout(inout uint4 packed, in bool cutout)
{
    packed.z = (packed.z & ~(1u << 14)) | ((cutout ? 1u : 0u) << 14); // bit 14
}

// Cut-out points (leaves): whether corner position0c of the quad stands still in the wind.
bool is_still_corner(in uint4 packed, uint c)
{
    return (packed.z >> (8u + c) & 1u) != 0u;
}

// Cut-out points (leaves): a face between two leaf blocks of one partition. Far away it is left out (is_far_leaf).
bool get_leaf_inner(in uint4 packed)
{
    return (packed.x >> 30 & 1u) != 0u;
}

void set_leaf_inner(inout uint4 packed, in bool inner)
{
    packed.x = (packed.x & 0xBFFFFFFF) | (inner ? 1u : 0u) << 30;
}

// The group a cut-out point is sorted into in its render pages.
uint leaf_group(in uint4 packed)
{
    return get_leaf_inner(packed) ? POINT_GROUP_LEAF_INNER : POINT_GROUP_LEAF;
}

// corners: bit c for the quad's position0c
void set_still_corners(inout uint4 packed, in uint corners)
{
    packed.z = (packed.z & 0xFFFFF0FF) | (corners & 0xFu) << 8; // bits 8-11
}

// The top layer of a liquid: its top corners sit LIQUID_SURFACE_DROP below the block's top.
bool get_liquid_top(in uint4 packed)
{
    return (packed.z >> 15 & 1) != 0;
}

void set_liquid_top(inout uint4 packed, in bool liquid_top)
{
    packed.z = (packed.z & ~(1u << 15)) | ((liquid_top ? 1u : 0u) << 15); // bit 15
}

// Scale of the texture alpha, 0-1.
float get_surface_alpha(in uint4 packed)
{
    return (float)(packed.z >> 16 & 0xFF) / 255.0f;
}

void set_surface_alpha(inout uint4 packed, in uint surface_alpha)
{
    packed.z = (packed.z & 0xFF00FFFF) | ((surface_alpha & 0xFF) << 16); // bits 16-23
}

float get_glow(uint4 packed)
{
    return (float)(packed.z >> 24 & 0xFF);
}

void set_glow(inout uint4 packed, in float glow)
{
    packed.z = (packed.z & 0x00FFFFFF) | (((uint)glow & 0xFF) << 24);
}

#endif
