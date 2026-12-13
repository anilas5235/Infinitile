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
            float4 _UnderwaterLightLoss; // rgb = light lost per block of path through the liquid, w = 1 when on
            float4 _UnderwaterExtras; // x = wobble (uv), y = vignette, z spare, w = near haze (0-1)

            // Voxel lighting globals (VoxelShaderCommon.hlsl)
            float _VoxelSkyBrightness;
            float4 _VoxelSkyTint;
            float _VoxelAmbient;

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
                // Near haze: a veil of the fog's colour that builds up over the first blocks (95 % at 6) and then
                // stays, so near blocks read as under water while the far fog keeps its own curve
                const float fog = sky ? 1.0 : 1.0 - (1.0 - _UnderwaterExtras.w * (1.0 - exp(-0.5 * dist))) * exp(-d * d);
                // --- Scene tint: what is seen through the liquid takes on the fog's hue (its colour at full
                // brightness) and the depth darkening, so near blocks look blue too, not only the far ones ---
                const float3 hue = _UnderwaterFogColor.rgb /
                                   max(max(_UnderwaterFogColor.r, _UnderwaterFogColor.g), max(_UnderwaterFogColor.b, 1e-3));
                const float tint = _UnderwaterFogSurface.z;
                float3 seen = scene.rgb * lerp(1.0, hue, tint) * lerp(1.0, darken, tint);

                // --- Light loss: along the light's path through the liquid (from the surface down to the point,
                // then to the eye) each channel loses light per block, so the shallows keep their colours and the
                // deeps go dark; in water red goes first, then green ---
                if (_UnderwaterLightLoss.w > 0.0)
                {
                    const float point_y = sky ? y : positionWS.y;
                    const float path = (sky ? reach : dist) + max(_UnderwaterFogSurface.x - point_y, 0.0);
                    seen *= exp(-_UnderwaterLightLoss.rgb * path);
                }

                float3 result = lerp(seen, fog_color, fog);

                // --- Vignette ---
                const float2 c = input.texcoord - 0.5;
                result *= 1.0 - _UnderwaterExtras.y * smoothstep(0.25, 0.75, dot(c, c) * 2.0);
                return half4(result, scene.a);
            }
            ENDHLSL
        }
    }
}
