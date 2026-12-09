Shader "Hidden/Engine/UnderwaterFog"
{
    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
        }

        ZWrite Off
        ZTest Always
        Cull Off
        Blend Off

        Pass
        {
            Name "UnderwaterFog"

            HLSLPROGRAM
            #pragma vertex   Vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Random.hlsl"

            TEXTURE2D_X_FLOAT(_UnderwaterFogDepth);
            float4 _UnderwaterFogColor;
            float _UnderwaterFogDensity;
            float _UnderwaterFogEmission;
            float4 _UnderwaterFogSurface; // x = height of the liquid's surface, y = depth darkening per block, z = scene tint
            float4 _UnderwaterAbsorb; // rgb = light lost per block of path through the liquid, w = strength of the shift
            float4 _UnderwaterExtras; // x = wobble (uv), y = vignette, z = light shafts, w = sky light at the camera (0-1)

            // Voxel lighting globals (VoxelShaderCommon.hlsl)
            float _VoxelSkyBrightness;
            float4 _VoxelSkyTint;
            float _VoxelAmbient;
            float4 _VoxelSunDirection;

            float hash12(const float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            // Smooth value noise, 0-1.
            float value_noise(const float2 p)
            {
                const float2 i = floor(p);
                const float2 f = frac(p);
                const float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(hash12(i), hash12(i + float2(1, 0)), u.x),
                            lerp(hash12(i + float2(0, 1)), hash12(i + float2(1, 1)), u.x), u.y);
            }

            static const int SHAFT_STEPS = 8;
            // How far along the view ray the shafts are gathered, in blocks.
            static const float SHAFT_REACH = 32.0;

            // Light shafts: points along the view ray are traced up to the surface along the sun's light (bent by
            // the water) and lit where they come through a bright streak of a slowly drifting noise; the light fades
            // with the depth below the surface. A per-pixel offset of the steps hides their layers.
            float light_shafts(const float3 origin, const float3 dir, const float max_t, const float surface,
                               const float2 pixel)
            {
                const float3 sun = _VoxelSunDirection.y > 0.0 ? _VoxelSunDirection.xyz : float3(0, 1, 0);
                const float2 slant = sun.xz / 1.333 / max(sqrt(1.0 - dot(sun.xz, sun.xz) / 1.777), 0.3);
                const float2 drift = _Time.y * float2(0.05, 0.03);
                const float step_t = max_t / SHAFT_STEPS;
                const float jitter = InterleavedGradientNoise(pixel, 0);
                float sum = 0.0;
                [unroll]
                for (int i = 0; i < SHAFT_STEPS; i++)
                {
                    const float3 p = origin + dir * (step_t * (i + jitter));
                    const float below = surface - p.y;
                    if (below <= 0.0) continue;
                    const float n = value_noise((p.xz + slant * below) * 0.45 + drift);
                    const float streak = saturate((n - 0.6) * 2.5);
                    sum += streak * streak * exp(-below * 0.06);
                }
                return sum / SHAFT_STEPS;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                // --- Wobble: the picture sways a little, as seen through moving water ---
                const float wobble = _UnderwaterExtras.x;
                if (wobble > 0.0)
                    uv += wobble * float2(sin(uv.y * 23.0 + _Time.y * 1.7), sin(uv.x * 17.0 + _Time.y * 1.3));
                const half4 scene = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);

                // --- Distance from the camera to the nearest surface; the sky is infinitely far ---
                const float raw_depth = SAMPLE_TEXTURE2D_X(_UnderwaterFogDepth, sampler_PointClamp, uv).r;
                #if UNITY_REVERSED_Z
                const float depth = raw_depth;
                const bool sky = depth <= 0.0;
                #else
                const float depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, raw_depth);
                const bool sky = depth >= 1.0;
                #endif
                const float3 positionWS = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
                const float3 to_point = positionWS - _WorldSpaceCameraPos;
                const float dist = length(to_point);
                const float d = dist * _UnderwaterFogDensity;

                // --- Depth darkening: the fog is as dark as the liquid where it has mostly built up, at the hit
                // or one fog length (1 / density) down the ray, whichever is nearer ---
                const float reach = min(sky ? 1e6 : dist, 1.0 / max(_UnderwaterFogDensity, 1e-4));
                const float y = _WorldSpaceCameraPos.y + to_point.y / max(dist, 1e-4) * reach;
                const float darken = exp(-_UnderwaterFogSurface.y * max(_UnderwaterFogSurface.x - y, 0.0));

                // --- Fog colour lit like an open-sky voxel, never below the ambient or the liquid's own light ---
                const float3 light = max(_VoxelSkyBrightness * _VoxelSkyTint.rgb, max(_VoxelAmbient, _UnderwaterFogEmission));
                const float3 fog_color = _UnderwaterFogColor.rgb * light * darken;

                // --- Exp² fog ---
                const float fog = sky ? 1.0 : 1.0 - exp(-d * d);
                // --- Scene tint: what is seen through the liquid takes on the fog's hue (its colour at full
                // brightness) and the depth darkening, so near blocks look blue too, not only the far ones ---
                const float3 hue = _UnderwaterFogColor.rgb /
                                   max(max(_UnderwaterFogColor.r, _UnderwaterFogColor.g), max(_UnderwaterFogColor.b, 1e-3));
                const float tint = _UnderwaterFogSurface.z;
                float3 seen = scene.rgb * lerp(1.0, hue, tint) * lerp(1.0, darken, tint);

                // --- Colour shift: along the light's path through the liquid (from the surface down to the point,
                // then to the eye) red is lost first, then green; only the hue shifts, the light keeps the brightness ---
                if (_UnderwaterAbsorb.w > 0.0)
                {
                    const float point_y = sky ? y : positionWS.y;
                    const float path = (sky ? reach : dist) + max(_UnderwaterFogSurface.x - point_y, 0.0);
                    const float3 t = exp(-_UnderwaterAbsorb.rgb * path);
                    seen *= lerp(1.0, t / max(max(t.r, t.g), max(t.b, 1e-4)), _UnderwaterAbsorb.w);
                }

                float3 result = lerp(seen, fog_color, fog);

                // --- Light shafts from the surface, fading with depth and gone where the camera has no sky light ---
                const float shafts = _UnderwaterExtras.z * _UnderwaterExtras.w;
                if (shafts > 0.0)
                    result += hue * light * shafts * light_shafts(_WorldSpaceCameraPos, to_point / max(dist, 1e-4),
                                                                  min(sky ? SHAFT_REACH : dist, SHAFT_REACH),
                                                                  _UnderwaterFogSurface.x, input.positionCS.xy);

                // --- Vignette ---
                const float2 c = input.texcoord - 0.5;
                result *= 1.0 - _UnderwaterExtras.y * smoothstep(0.25, 0.75, dot(c, c) * 2.0);
                return half4(result, scene.a);
            }
            ENDHLSL
        }
    }
}
