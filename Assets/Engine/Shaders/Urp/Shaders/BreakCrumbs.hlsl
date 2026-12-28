#ifndef BREAK_CRUMBS_INCLUDED
#define BREAK_CRUMBS_INCLUDED

// Crumbs the ring buffer holds (BreakCrumbs.Capacity).
#define CRUMB_CAPACITY 1024u

// One crumb, written by BreakCrumbs.cs when a block breaks (BreakCrumbs.Crumb).
struct Crumb
{
    float3 position;
    float floorY; // height of the ground it comes to lie on
    float3 velocity;
    float start; // when it left position with velocity
    uint light; // sky|R|G|B, 4 bits each
    uint turns; // bit 0: turns over twice, bit 1: the other way round
    float size;
    float birth;
    float life;
    float land; // seconds after start when it comes down; 0 in a liquid
    float spin; // seconds after start when it stops turning over
    float yaw;
    uint pair; // quad (low 16 bits) and texture its colour comes from
    float inLiquid;
};

#endif
