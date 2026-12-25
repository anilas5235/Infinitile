Shader "Engine/VoxelClouds"
{
    // Blocky clouds: a layer of square cells `_CellSize` blocks wide and `_Thickness` blocks thick at `_Height`, the
    // cells from a tiling cloud map (VoxelClouds.CreateMap, one texel per cell). A full-screen pass right after the
    // skybox (VoxelGlassFeature, LightMode VoxelClouds) marches each pixel's ray through the layer cell by cell (2D
    // DDA) and shades the face it hits like a voxel face. Where a cloud is at least half opaque and in front of the
    // terrain it writes its depth, so every transparent drawn later (water, glass) sorts against it: one behind the
    // cloud is hidden, one in front blends over it. Terrain in front hides a cloud only as far as the terrain is not fogged, so fully fogged
    // terrain shows the clouds behind it like the sky. The colour comes from the sky material
    // (_VoxelCloudColor, SkyPalette); the clouds fade out between _FadeStart and _FadeEnd blocks away.
    Properties
    {
        _Height ("Bottom height (y)", Float) = 300
        _Thickness ("Thickness (blocks)", Range(1, 16)) = 4
        _CellSize ("Cell size (blocks)", Range(2, 32)) = 12
        _Speed ("Drift (blocks per second, +x)", Range(0, 8)) = 0.6
        _Alpha ("Opacity", Range(0, 1)) = 0.8
        _FadeStart ("Fade start (horizontal blocks)", Float) = 600
        _FadeEnd ("Fade end (horizontal blocks)", Float) = 1200
        _FaceShade ("Face shade: top, bottom, x sides, z sides", Vector) = (1, 0.72, 0.9, 0.82)
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "VoxelClouds"
            Tags { "LightMode" = "VoxelClouds" }

            Cull Off
            ZWrite On
            ZTest Always
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex   vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "VoxelShaderCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Height;
                float _Thickness;
                float _CellSize;
                float _Speed;
                float _Alpha;
                float _FadeStart;
                float _FadeEnd;
                float4 _FaceShade;
            CBUFFER_END

            // one texel per cell, > 0.5 = cloud, a power-of-two square (VoxelClouds.CreateMap, a global)
            TEXTURE2D(_VoxelCloudMap);

            // linear cloud colour of the time of day (SkyPalette)
            float4 _VoxelCloudColor;

            // Cells walked at most per pixel. A ray crosses the 4-block layer in a few cells unless the camera is near
            // its height, and those long grazing rays are faded out anyway.
            static const int MAX_CELLS = 64;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            // one triangle over the whole screen; the fragment finds its ray from its pixel
            Varyings vert(uint vertexID : SV_VertexID)
            {
                Varyings o;
                const float2 xy = float2((vertexID << 1) & 2, vertexID & 2);
                o.positionCS = float4(xy * 2.0f - 1.0f, UNITY_NEAR_CLIP_VALUE, 1.0f);
                return o;
            }

            bool cloud_cell(int2 cell)
            {
                uint w, h;
                _VoxelCloudMap.GetDimensions(w, h);
                return LOAD_TEXTURE2D(_VoxelCloudMap, uint2(cell & int2(w - 1, h - 1))).r > 0.5f;
            }

            // Opacity from which a cloud writes its depth
            static const float DEPTH_ALPHA = 0.5f;

            // Depth buffer value of the point `offset` away from the camera, at the nearest the near plane. A camera
            // inside a cloud hits it at offset 0, where clip w is zero but for rounding and z / w can come out as the
            // far plane: every transparent under the ground would then draw over the cloud. The offset instead of the
            // world position keeps the rounding of large coordinates out.
            float cloud_depth(float3 offset)
            {
                float3 view = mul((float3x3)UNITY_MATRIX_V, offset);
                view.z = min(view.z, -_ProjectionParams.y);
                const float4 clip = mul(UNITY_MATRIX_P, float4(view, 1.0f));
                #if UNITY_REVERSED_Z
                return clip.z / clip.w;
                #else
                return clip.z / clip.w * 0.5f + 0.5f;
                #endif
            }

            half4 frag(Varyings IN, out float depth : SV_Depth) : SV_Target
            {
                const float2 uv = GetNormalizedScreenSpaceUV(IN.positionCS);
                const float3 origin = _WorldSpaceCameraPos;
                const float3 far_point = ComputeWorldSpacePosition(uv, UNITY_RAW_FAR_CLIP_VALUE, UNITY_MATRIX_I_VP);
                const float3 dir = normalize(far_point - origin);

                // --- the ray's span inside the layer ---
                const float y0 = _Height, y1 = _Height + _Thickness;
                float t_enter, t_exit;
                if (abs(dir.y) < 1e-5f)
                {
                    if (origin.y < y0 || origin.y > y1) discard;
                    t_enter = 0.0f;
                    t_exit = 1e7f;
                }
                else
                {
                    const float ta = (y0 - origin.y) / dir.y;
                    const float tb = (y1 - origin.y) / dir.y;
                    t_enter = max(min(ta, tb), 0.0f);
                    t_exit = max(ta, tb);
                }
                // horizontal distance per unit of t
                const float h = max(length(dir.xz), 1e-5f);
                t_exit = min(t_exit, _FadeEnd / h);
                if (t_exit <= t_enter) discard;

                // --- walk the cells (2D DDA in cell units, the map drifting along +x) ---
                const float2 drift = float2(_Time.y * _Speed, 0.0f);
                const float2 p = (origin.xz + dir.xz * t_enter - drift) / _CellSize;
                int2 cell = (int2)floor(p);
                const float2 rd = dir.xz;
                const int2 step_dir = int2(rd.x >= 0.0f ? 1 : -1, rd.y >= 0.0f ? 1 : -1);
                const float2 inv = 1.0f / max(abs(rd), 1e-6f);
                const float2 t_delta = _CellSize * inv;
                const float2 next_edge = float2(cell + max(step_dir, 0)) - p;
                float2 t_max = t_enter + abs(next_edge) * _CellSize * inv;

                float t = t_enter;
                int axis = -1; // -1 entered through the top or bottom (or the camera is inside the cell)
                bool hit = false;
                [loop]
                for (int i = 0; i < MAX_CELLS; i++)
                {
                    if (cloud_cell(cell)) { hit = true; break; }
                    if (t_max.x < t_max.y) { t = t_max.x; t_max.x += t_delta.x; cell.x += step_dir.x; axis = 0; }
                    else { t = t_max.y; t_max.y += t_delta.y; cell.y += step_dir.y; axis = 1; }
                    if (t > t_exit) break;
                }
                if (!hit) discard;

                // --- terrain in front hides the cloud as far as it is not fogged ---
                float visible = 1.0f;
                bool in_front = true;
                const float buffer_depth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                const float raw = buffer_depth;
                #else
                const float raw = lerp(UNITY_NEAR_CLIP_VALUE, 1.0f, buffer_depth);
                #endif
                if (raw != UNITY_RAW_FAR_CLIP_VALUE)
                {
                    const float3 scene = ComputeWorldSpacePosition(uv, raw, UNITY_MATRIX_I_VP);
                    if (dot(scene - origin, dir) < t)
                    {
                        visible = horizon_fog_amount(scene);
                        in_front = false;
                    }
                }

                // --- shade the face like a voxel face, fade with the horizontal distance ---
                float shade;
                if (axis < 0) shade = origin.y < y0 + 0.5f * _Thickness ? _FaceShade.y : _FaceShade.x;
                else shade = axis == 0 ? _FaceShade.z : _FaceShade.w;
                const float fade = 1.0f - smoothstep(_FadeStart, _FadeEnd, t * h);
                const float alpha = _Alpha * fade * visible;
                if (alpha <= 0.0f) discard;

                // --- depth: the cloud's where it is opaque enough and in front, else the terrain's unchanged ---
                depth = buffer_depth;
                if (in_front && alpha >= DEPTH_ALPHA) depth = cloud_depth(dir * t);
                // the biome fog veils the clouds as it veils the sky behind them (AD-186)
                return half4(lerp(_VoxelCloudColor.rgb * shade, biome_fog_color(), biome_fog_sky_veil(dir)), alpha);
            }
            ENDHLSL
        }
    }
}
