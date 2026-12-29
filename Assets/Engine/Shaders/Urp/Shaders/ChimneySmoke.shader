// The smoke over the deep sea's chimneys (ChimneySmoke.cs): flat puffs out of coarse squares in three plain tones, placed
// by the time alone. Cut out, not blended, and in the depth buffer, so the underwater fog covers them like the blocks.
Shader "Hidden/Engine/ChimneySmoke"
{
    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "TransparentCutout"
            "Queue" = "AlphaTest"
        }

        Pass
        {
            Name "Universal Forward"
            Tags
            {
                "LightMode" = "UniversalForward"
            }

            Cull Off
            ZTest LEqual
            ZWrite On
            Blend One Zero

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "VoxelShaderCommon.hlsl"

            // ChimneySmoke.PuffsPerPlume
            #define PUFFS 36u

            // Side of a square, in blocks
            #define SQUARE (1.0f / 6.0f)

            // Blocks per second a puff rises, and seconds until a new plume is there
            #define RISE_SPEED 0.95f
            #define GROW_SECONDS 3.0f

            // How far above the mouth its glow reaches, in blocks
            #define GLOW_HEIGHT 1.8f

            // Share of its brightness a puff keeps when seen from straight above
            #define FROM_ABOVE 0.4f

            // Where the water carries the smoke
            #define DRIFT float2(0.8f, 0.6f)

            // A puff's outline: how far out its squares reach at most, in its radius
            #define OUTLINE 1.06f

            // ChimneySmoke.Plume
            struct Plume
            {
                float3 mouth;
                float height;
                float radius;
                float start;
                float seed;
                float unused;
            };

            StructuredBuffer<Plume> _Plumes;
            float _SmokeNow, _SmokeFarthest;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 squares : TEXCOORD0; // on the puff, in squares from its middle
                float3 positionWS : TEXCOORD1;
                nointerpolation float2 puff : TEXCOORD2; // radius in squares, a number of its own
                nointerpolation float mouth : TEXCOORD3;
                nointerpolation float3 colour : TEXCOORD4;
            };

            float hash11(const float x)
            {
                return frac(sin(x * 127.1f + 11.7f) * 43758.5453f);
            }

            Varyings vert(const uint vertexID : SV_VertexID, const uint instanceID : SV_InstanceID)
            {
                static const float2 CORNERS[6] = {
                    float2(-1.0f, -1.0f), float2(-1.0f, 1.0f), float2(1.0f, -1.0f),
                    float2(1.0f, -1.0f), float2(-1.0f, 1.0f), float2(1.0f, 1.0f)
                };
                Varyings o = (Varyings)0; // a puff that is gone: every corner in one point
                const Plume plume = _Plumes[instanceID / PUFFS];
                const float k = instanceID % PUFFS;
                const float cycle = _SmokeNow * RISE_SPEED / plume.height + k / PUFFS + plume.seed;
                const float age = frac(cycle);
                const float own = hash11(fmod(floor(cycle), 1000.0f) * 3.7f + k * 17.3f + plume.seed * 91.0f);
                const float r2 = hash11(own * 57.0f + 3.1f), r3 = hash11(own * 23.0f + 7.7f);

                const float rise = 1.0f - pow(1.0f - age, 1.05f);
                float3 at = plume.mouth;
                at.y += rise * plume.height - 0.45f + (own - 0.5f) * 0.5f * smoothstep(0.0f, 0.1f, age);
                const float sway = sin(_SmokeNow * 0.45f + age * 5.0f + plume.seed * TWO_PI);
                const float surge = cos(_SmokeNow * 0.31f + age * 7.0f + plume.seed * 9.0f);
                at.xz += DRIFT * (rise * rise * plume.height * 0.30f + surge * rise * 0.5f) + float2(-DRIFT.y, DRIFT.x) * sway * rise * 1.4f;
                at.xz += (float2(r2, r3) - 0.5f) * 2.0f * lerp(0.12f, 1.0f, rise) * plume.radius;

                float radius = 1.15f * plume.radius * lerp(0.46f, 1.25f, pow(rise, 0.7f)) * lerp(lerp(0.85f, 0.7f, rise), lerp(1.0f, 1.2f, rise), r3);
                radius *= 1.0f - smoothstep(0.5f, 1.0f, age);
                radius *= saturate((_SmokeNow - plume.start) / GROW_SECONDS);
                radius *= 1.0f - smoothstep(0.75f, 1.0f, distance(plume.mouth, _WorldSpaceCameraPos) / _SmokeFarthest);
                const float inSquares = radius / SQUARE;
                if (inSquares < 1.5f) return o;

                // A puff faces the place of the eye, not the way it looks: turning the head turns no puff. It stands upright and
                // leans only as far as it is seen from more than 45 degrees above or below. Seen from straight there all lie
                // flat, turned alike, or each would spin as the eye passes over it.
                const float3 to = _WorldSpaceCameraPos - at;
                const float beside = max(length(to.xz), 1e-3f), side = to.y < 0.0f ? -1.0f : 1.0f;
                const float flat_share = smoothstep(0.7f, 0.95f, abs(to.y) / length(float2(beside, to.y)));
                const float2 facing = to.xz / beside, turned = lerp(facing, DRIFT, flat_share);
                const float3 leaning = normalize(float3(to.x, side * max(abs(to.y) - beside, 0.0f), to.z));
                const float3 normal = normalize(lerp(leaning, float3(0.0f, side, 0.0f), flat_share));
                float3 right = float3(turned.y, 0.0f, -turned.x);
                right = normalize(right - normal * dot(right, normal));
                const float3 up = cross(normal, right);
                const float reach = ceil(OUTLINE * inSquares);
                o.squares = CORNERS[vertexID] * reach;
                o.positionWS = at + (right * o.squares.x + up * o.squares.y) * SQUARE;
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.puff = float2(inSquares, own);
                o.mouth = plume.mouth.y;
                // Nearly black, a grey of its own per puff, a little paler as it thins out. The light is that of the open sky,
                // as over the chimneys.
                const float3 light = max(_VoxelSkyBrightness * _VoxelSkyTint.rgb, _VoxelAmbient);
                o.colour = float3(0.7f, 0.9f, 1.0f) * lerp(0.0015f, 0.006f, own) * lerp(1.0f, 1.4f, age) * light;
                // From above the dark ground lies behind it, not the bright water, and it would look like a pale cloud
                if (side > 0.0f) o.colour *= lerp(1.0f, FROM_ABOVE, flat_share);
                return o;
            }

            half4 frag(const Varyings i) : SV_Target
            {
                // Nothing under the mouth, or it would show through the chimney's sides
                clip(i.positionWS.y - i.mouth);
                // The squares keep their size and place on the puff: as it grows one after the other joins, and none jumps
                const float2 square = floor(i.squares) + 0.5f, p = square / i.puff.x;
                const float own = i.puff.y;
                const float outline = 0.88f + 0.07f * sin(atan2(p.y, p.x) * 3.0f + own * 40.0f) + 0.22f * (hash11(dot(square, float2(3.0f, 41.0f)) + own * 17.0f) - 0.5f);
                clip(outline - length(p));
                const float lit = dot(p, float2(-0.45f, 0.8f)) + 0.12f * (hash11(dot(square, float2(1.0f, 57.0f)) + own * 31.0f) - 0.5f);
                float3 colour = i.colour * (lit > 0.3f ? 4.0f : lit > -0.25f ? 1.7f : 0.6f);
                // The mouth lights the smoke from below, square by square and whatever puff it is, or whole puffs would glow
                const float above = i.positionWS.y + (square.y - i.squares.y) * SQUARE - i.mouth;
                const float glow = saturate(1.0f - above / GLOW_HEIGHT + 0.2f * (hash11(dot(square, float2(7.0f, 29.0f)) + own * 5.0f) - 0.5f));
                colour += float3(0.045f, 0.012f, 0.002f) * glow * glow;
                return half4(apply_horizon_fog(colour, i.positionWS, 0.0f), 1.0f);
            }
            ENDHLSL
        }
    }
}
