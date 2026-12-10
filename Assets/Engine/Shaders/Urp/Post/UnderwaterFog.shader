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

            // Light shafts: columns of light along the light's direction, fixed in the world, seen at a few
            // distances along the view ray (spaced from SHAFT_NEAR to SHAFT_FAR, geometrically).
            static const int SHAFT_STEPS = 6;
            static const float SHAFT_NEAR = 2.0;
            static const float SHAFT_FAR = 40.0;
            // Columns per block across the light (one column is about 2 blocks wide).
            static const float SHAFT_SCALE = 0.45;

            float hash12(const float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            // Smooth 2D value noise, 0-1.
            float value_noise(const float2 p)
            {
                const float2 i = floor(p);
                const float2 f = frac(p);
                const float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(hash12(i), hash12(i + float2(1, 0)), u.x),
                            lerp(hash12(i + float2(0, 1)), hash12(i + float2(1, 1)), u.x), u.y);
            }

            // Light shafts under water: soft columns along the direction the sunlight takes under water (the sun's,
            // bent by the surface), fixed in the world and drifting slowly, so they pass by with parallax when the
            // camera moves. The view ray is sampled at SHAFT_STEPS distances; each sample reads the columns in the
            // plane across the light, weighted by the fog in front of it and darkened with its depth below the
            // surface. Samples behind the nearest face are hidden. 0-1.
            float light_shafts(const float3 dir, const float dist, const bool sky)
            {
                const float3 sun = _VoxelSunDirection.y > 0.0 ? _VoxelSunDirection.xyz : float3(0, 1, 0);
                const float2 bent = sun.xz / 1.333;
                const float3 light = float3(bent.x, sqrt(max(1.0 - dot(bent, bent), 0.0)), bent.y);
                const float3 t = normalize(cross(light, abs(light.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0)));
                const float3 b = cross(light, t);
                const float drift = _Time.y * 0.15;
                float sum = 0.0;
                float weight = 0.0;
                [unroll]
                for (int i = 0; i < SHAFT_STEPS; i++)
                {
                    const float s = SHAFT_NEAR * pow(SHAFT_FAR / SHAFT_NEAR, (i + 0.5) / SHAFT_STEPS);
                    const float w = exp(-s * _UnderwaterFogDensity);
                    weight += w;
                    if (sky || s < dist)
                    {
                        const float3 p = _WorldSpaceCameraPos + dir * s;
                        const float2 q = float2(dot(p, t), dot(p, b)) * SHAFT_SCALE;
                        const float n = value_noise(q + float2(drift, 0.0)) *
                                        value_noise(q * 2.3 + float2(17.0, -drift * 1.3));
                        const float lit = exp(-_UnderwaterFogSurface.y * max(_UnderwaterFogSurface.x - p.y, 0.0));
                        sum += w * lit * smoothstep(0.15, 0.55, n);
                    }
                }
                return sum / max(weight, 1e-4);
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                // --- Wobble: the far picture sways a little, as seen through moving water; near blocks (under 4
                // blocks, full from 16) stay still, so the block at the crosshair does not swim ---
                const float wobble = _UnderwaterExtras.x;
                if (wobble > 0.0)
                {
                    const float raw_near = SAMPLE_TEXTURE2D_X(_UnderwaterFogDepth, sampler_PointClamp, uv).r;
                    const float near_dist = length(ComputeWorldSpacePosition(uv, raw_near, UNITY_MATRIX_I_VP) -
                                                   _WorldSpaceCameraPos);
                    #if UNITY_REVERSED_Z
                    const bool near_sky = raw_near <= 0.0;
                    #else
                    const bool near_sky = raw_near >= 1.0;
                    #endif
                    const float far = near_sky ? 1.0 : saturate((near_dist - 4.0) / 12.0);
                    uv += wobble * far * float2(sin(uv.y * 23.0 + _Time.y * 1.7), sin(uv.x * 17.0 + _Time.y * 1.3));
                }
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

                // --- Light shafts: columns in the water in front, darker deeper down (in light_shafts), gone where
                // the camera has no sky light (caves, night) ---
                const float shafts = _UnderwaterExtras.z * _UnderwaterExtras.w;
                if (shafts > 0.0)
                    result += hue * light * shafts * 0.35 * light_shafts(to_point / max(dist, 1e-4), dist, sky);

                // --- Vignette ---
                const float2 c = input.texcoord - 0.5;
                result *= 1.0 - _UnderwaterExtras.y * smoothstep(0.25, 0.75, dot(c, c) * 2.0);
                return half4(result, scene.a);
            }
            ENDHLSL
        }
    }
}
