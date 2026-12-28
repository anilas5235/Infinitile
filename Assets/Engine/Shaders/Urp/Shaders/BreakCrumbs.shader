// The crumbs of broken blocks (BreakCrumbs.cs): plain cubes, placed by the time alone. Opaque and in the depth buffer, so
// the underwater fog covers them like the blocks.
Shader "Hidden/Engine/BreakCrumbs"
{
    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "Universal Forward"
            Tags
            {
                "LightMode" = "UniversalForward"
            }

            Cull Back
            ZTest LEqual
            ZWrite On
            Blend One Zero

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "VoxelShaderCommon.hlsl"
            #include "BreakCrumbs.hlsl"

            // BreakCrumbs.Gravity and YawTurn
            #define CRUMB_GRAVITY 15.0f
            #define CRUMB_YAW 1.2f

            // In a liquid: how fast the throw dies down, and how fast a crumb sinks then
            #define LIQUID_DRAG 3.0f
            #define LIQUID_SINK 0.9f

            // How long it shrinks at the end of its life (BreakCrumbs.Shrink)
            #define SHRINK_SECONDS 0.33f

            StructuredBuffer<Crumb> _Crumbs;
            StructuredBuffer<float4> _CrumbColours; // rgb, and the least block light it shines with
            float _CrumbNow;
            int _CrumbFirst;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 colour : TEXCOORD0;
            };

            // Corner of a cube of side 1 round the origin for vertex 0 to 35, with its face's normal.
            float3 cube_corner(const uint vertexID, out float3 normal)
            {
                static const float2 CORNERS[6] = {
                    float2(-0.5f, -0.5f), float2(-0.5f, 0.5f), float2(0.5f, -0.5f),
                    float2(0.5f, -0.5f), float2(-0.5f, 0.5f), float2(0.5f, 0.5f)
                };
                const uint face = vertexID / 6;
                const float side = (face & 1) != 0 ? -1.0f : 1.0f;
                float2 q = CORNERS[vertexID % 6];
                q.x *= side;
                switch (face >> 1)
                {
                case 0:
                    normal = float3(side, 0.0f, 0.0f);
                    return float3(0.5f * side, q.y, q.x);
                case 1:
                    normal = float3(0.0f, side, 0.0f);
                    return float3(q.x, 0.5f * side, q.y);
                default:
                    normal = float3(0.0f, 0.0f, side);
                    return float3(-q.x, q.y, 0.5f * side);
                }
            }

            // Turns over about its own axis, then about the vertical.
            float3 turned(const float3 v, const float2 over, const float2 yaw)
            {
                const float3 r = float3(v.x, v.y * over.y - v.z * over.x, v.y * over.x + v.z * over.y);
                return float3(r.x * yaw.y + r.z * yaw.x, r.y, -r.x * yaw.x + r.z * yaw.y);
            }

            Varyings vert(const uint vertexID : SV_VertexID, const uint instanceID : SV_InstanceID)
            {
                Varyings o = (Varyings)0; // a crumb that is gone: every corner in one point
                const uint slot = ((uint)_CrumbFirst + instanceID) % CRUMB_CAPACITY;
                const Crumb c = _Crumbs[slot];
                const float age = _CrumbNow - c.birth;
                if (age >= c.life) return o;

                const float size = c.size * (1.0f - smoothstep(c.life - SHRINK_SECONDS, c.life, age));
                const float t = max(_CrumbNow - c.start, 0.0f);
                float3 p = c.position;
                float over; // how far it has turned over, 0 to 1
                if (c.inLiquid > 0.5f)
                {
                    const float way = (1.0f - exp(-LIQUID_DRAG * t)) / LIQUID_DRAG;
                    p += c.velocity * way * 1.1f;
                    p.y -= LIQUID_SINK * (t - way);
                    over = 1.0f - exp(-0.5f * LIQUID_DRAG * t);
                }
                else
                {
                    const float flown = min(t, c.land);
                    p += c.velocity * flown;
                    p.y -= 0.5f * CRUMB_GRAVITY * flown * flown;
                    over = saturate(t / max(c.spin, 1e-3f));
                }
                // It shrinks towards its lower side, so it stays on the ground
                p.y = max(p.y - 0.5f * (c.size - size), c.floorY + 0.5f * size + 0.002f);

                // By whole quarter turns, so it lies flat in the end
                const float overAngle = over * HALF_PI * ((c.turns & 1u) != 0u ? 2.0f : 1.0f) * ((c.turns & 2u) != 0u ? 1.0f : -1.0f);
                const float yawAngle = c.yaw + over * CRUMB_YAW;
                const float2 overTurn = float2(sin(overAngle), cos(overAngle)), yawTurn = float2(sin(yawAngle), cos(yawAngle));
                float3 normal;
                const float3 corner = cube_corner(vertexID, normal);
                normal = turned(normal, overTurn, yawTurn);
                const float3 positionWS = p + turned(corner, overTurn, yawTurn) * size;
                o.positionCS = TransformWorldToHClip(positionWS);

                // The block's light at the break in all four corners; the day's brightness goes on over it. The shade lies on
                // torch light too, or the sides of a small cube would not read apart at night.
                uint4 packed = 0;
                const uint own = (uint)_CrumbColours[slot].a; // what shines by itself (magma) still does
                set_corner_light(packed, c.light & 0xF000u | max(c.light & 0xF00u, own << 8) | max(c.light & 0xF0u, own << 4) | max(c.light & 0xFu, own));
                const float shade = dot(normal * normal, float3(0.8f, normal.y > 0.0f ? 1.0f : 0.62f, 0.88f));
                const float3 colour = _CrumbColours[slot].rgb * calc_voxel_light(packed, 0.5f, 1.0f) * shade;
                o.colour = apply_horizon_fog(colour, positionWS, face_sky_light(packed, 0.5f));
                return o;
            }

            half4 frag(const Varyings i) : SV_Target
            {
                return half4(i.colour, 1.0f);
            }
            ENDHLSL
        }
    }
}
