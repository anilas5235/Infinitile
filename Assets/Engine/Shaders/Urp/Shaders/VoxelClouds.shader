Shader "Engine/VoxelClouds"
{
    // Blocky clouds in two layers. The heap clouds stand on `_Height` with a flat underside and rise in steps of
    // `_Step` blocks, each square cell `_CellSize` blocks wide with its own number of steps. The veil is a thin sheet at
    // `_VeilHeight`. Both come from a tiling cloud map (VoxelClouds.CreateMap, one texel per cell). A full-screen pass
    // right after the skybox (VoxelGlassFeature, LightMode VoxelClouds) marches each pixel's ray through the heap clouds
    // cell by cell (2D DDA), jumping over clear sky as far as the map says, shades the face it hits like a voxel face, lower
    // steps and the corners between two steps darker, and looks the veil up where the ray meets its
    // height. Where a heap cloud is at least half opaque and in front of the terrain it writes its depth, so every
    // transparent drawn later (water, glass) sorts against it: one behind the cloud is hidden, one in front blends over
    // it. Terrain in front hides a cloud only as far as the terrain is not fogged, so fully fogged terrain shows the
    // clouds behind it like the sky. The colour comes from the sky material (_VoxelCloudColor, SkyPalette); the clouds
    // fade out between _FadeStart and _FadeEnd blocks away, the veil between _VeilFadeStart and _VeilFadeEnd.
    Properties
    {
        _Height ("Underside height (y)", Float) = 300
        _Step ("Height of one step (blocks)", Range(1, 16)) = 6
        _CellSize ("Cell size (blocks)", Range(2, 32)) = 12
        _Speed ("Drift (blocks per second, +x)", Range(0, 8)) = 0.6
        _Alpha ("Opacity", Range(0, 1)) = 0.95
        _InsideAlpha ("Opacity with the camera inside a cloud", Range(0, 1)) = 0.8
        _FadeStart ("Fade start (horizontal blocks)", Float) = 600
        _FadeEnd ("Fade end (horizontal blocks)", Float) = 1200
        _Light ("Brightness of the heap clouds", Range(0.5, 2)) = 1.12
        _FaceShade ("Face shade: top, underside, x sides, z sides", Vector) = (1, 0.47, 0.87, 0.71)
        _FootShade ("Shade of the sides at the underside", Range(0, 1)) = 0.92
        _LowShade ("Shade of the lowest step", Range(0, 1)) = 0.77
        _CornerShade ("Darkening in the corners between two steps", Range(0, 1)) = 0.4
        _ShadeTint ("Tint of the shaded parts", Color) = (0.88, 0.95, 1.08, 1)
        _VeilHeight ("Veil: height (y)", Float) = 460
        _VeilCellSize ("Veil: cell size (blocks)", Range(2, 64)) = 16
        _VeilSpeed ("Veil: drift (blocks per second, +x)", Range(0, 8)) = 0.3
        _VeilAlpha ("Veil: opacity, 0 = no veil", Range(0, 1)) = 0.17
        _VeilFadeStart ("Veil: fade start (horizontal blocks)", Float) = 900
        _VeilFadeEnd ("Veil: fade end (horizontal blocks)", Float) = 2200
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
                float _Step;
                float _CellSize;
                float _Speed;
                float _Alpha;
                float _InsideAlpha;
                float _FadeStart;
                float _FadeEnd;
                float _Light;
                float4 _FaceShade;
                float _FootShade;
                float _LowShade;
                float _CornerShade;
                float4 _ShadeTint;
                float _VeilHeight;
                float _VeilCellSize;
                float _VeilSpeed;
                float _VeilAlpha;
                float _VeilFadeStart;
                float _VeilFadeEnd;
            CBUFFER_END

            // One texel per cell, a power-of-two square (VoxelClouds.CreateMap, a global): red = steps of the heap cloud,
            // 0 = clear, above MAX_LEVEL = clear and MAX_LEVEL less than it cells to the nearest cloud; green > 0.5 = veil
            TEXTURE2D(_VoxelCloudMap);

            // linear cloud colour of the time of day (SkyPalette)
            float4 _VoxelCloudColor;

            // Cells walked at most per pixel: the longest way up to the fade end, along the diagonal of the cells and at
            // the height of the clouds, sqrt(2) * _FadeEnd / _CellSize + 2. A material with smaller cells or a farther fade
            // end needs more. Most rays leave the layer or hit after a few, and clear sky is jumped over.
            static const int MAX_CELLS = 144;

            // Steps of the highest cloud (VoxelClouds.MaxLevel)
            static const int MAX_LEVEL = 7;

            // Shade of the veil, between the top and the sides of a heap cloud
            static const float VEIL_SHADE = 0.95f;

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

            // What wraps a cell onto the map; the map repeats
            int2 cloud_wrap()
            {
                uint w, h;
                _VoxelCloudMap.GetDimensions(w, h);
                return int2(w - 1, h - 1);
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

            // First heap cloud on a ray: its distance, 0 = the camera is inside, < 0 = none, and the cell and face it hits
            struct CloudHit
            {
                float t;
                int2 cell;
                int2 from; // step from the cell before into this one, 0 = the first cell of the walk
                int steps;
                bool top;
            };

            // Steps of the heap cloud over a cell, 0 = clear
            int cloud_steps(int2 cell, int2 wrap)
            {
                const int steps = (int)(LOAD_TEXTURE2D(_VoxelCloudMap, uint2(cell & wrap)).r * 255.0f + 0.5f);
                return steps > MAX_LEVEL ? 0 : steps;
            }

            // Shade of the point a ray hits: the face's, darker on lower steps and in the corners between two steps. The
            // underside has one shade, so no pattern of the cells shows on it.
            float cloud_shade(CloudHit hit, float3 origin, float3 dir, int2 wrap)
            {
                const float y = origin.y + dir.y * hit.t - _Height;
                const float rise = lerp(_LowShade, 1.0f, (hit.steps - 1.0f) / (MAX_LEVEL - 1.0f));
                if (hit.top)
                {
                    // the higher cells next to this point, over the nearest sides and the corner between them
                    const float2 p = (origin.xz + dir.xz * hit.t - float2(_Time.y * _Speed, 0.0f)) / _CellSize - hit.cell;
                    const int2 side = int2(p.x < 0.5f ? -1 : 1, p.y < 0.5f ? -1 : 1);
                    const float2 close = saturate(1.0f - 2.0f * min(p, 1.0f - p)); // 1 at the side, 0 in the middle
                    const float x_wall = cloud_steps(hit.cell + int2(side.x, 0), wrap) > hit.steps ? close.x : 0.0f;
                    const float z_wall = cloud_steps(hit.cell + int2(0, side.y), wrap) > hit.steps ? close.y : 0.0f;
                    const float post = cloud_steps(hit.cell + side, wrap) > hit.steps ? close.x * close.y : 0.0f;
                    const float corner = max(1.0f - (1.0f - x_wall) * (1.0f - z_wall), post);
                    return _FaceShade.x * rise * (1.0f - _CornerShade * corner * corner);
                }
                if (any(hit.from != 0))
                {
                    // the step below that this side stands on
                    const int below = cloud_steps(hit.cell - hit.from, wrap);
                    const float corner = below > 0 ? saturate(1.0f - (y / _Step - below)) : 0.0f;
                    return (hit.from.x != 0 ? _FaceShade.z : _FaceShade.w) * rise *
                        lerp(_FootShade, 1.0f, saturate(y / (hit.steps * _Step))) *
                        (1.0f - _CornerShade * corner * corner);
                }
                // the underside, or the camera inside: from the shade of the underside to that of the top of the highest
                // cloud, whatever the steps of this cell, so the picture does not jump where the camera changes the cell
                return lerp(_FaceShade.y, _FaceShade.x, saturate(y / (MAX_LEVEL * _Step)));
            }

            // The ray's span inside the layer of the heap clouds, up to the fade end; false = it misses the layer
            bool layer_span(float3 origin, float3 dir, float h, out float t_enter, out float t_exit)
            {
                const float layer = _Step * MAX_LEVEL;
                t_enter = 0.0f;
                t_exit = 1e7f;
                if (abs(dir.y) < 1e-5f)
                {
                    if (origin.y < _Height || origin.y > _Height + layer) t_exit = -1.0f;
                }
                else
                {
                    const float ta = (_Height - origin.y) / dir.y;
                    const float tb = (_Height + layer - origin.y) / dir.y;
                    t_enter = max(min(ta, tb), 0.0f);
                    t_exit = max(ta, tb);
                }
                t_exit = min(t_exit, _FadeEnd / h);
                return t_exit > t_enter;
            }

            // Walks the ray's span inside the layer (layer_span), a hit at t_exit included
            CloudHit heap_cloud(float3 origin, float3 dir, float t_enter, float t_exit, int2 wrap)
            {
                CloudHit hit;
                hit.t = -1.0f;
                hit.cell = 0;
                hit.from = 0;
                hit.steps = 0;
                hit.top = false;

                // --- walk the cells (2D DDA in cell units, the map drifting along +x) ---
                const float2 p = (origin.xz + dir.xz * t_enter - float2(_Time.y * _Speed, 0.0f)) / _CellSize;
                int2 cell = (int2)floor(p);
                const int2 step_dir = int2(dir.x >= 0.0f ? 1 : -1, dir.z >= 0.0f ? 1 : -1);
                const float2 t_delta = _CellSize / max(abs(dir.xz), 1e-6f);
                float2 t_max = t_enter + abs(float2(cell + max(step_dir, 0)) - p) * t_delta;
                float t = t_enter;
                [loop]
                for (int i = 0; i < MAX_CELLS; i++)
                {
                    float t_next = min(t_max.x, t_max.y);
                    const int steps = (int)(LOAD_TEXTURE2D(_VoxelCloudMap, uint2(cell & wrap)).r * 255.0f + 0.5f);
                    if (steps > MAX_LEVEL)
                    {
                        // clear, and so is the square of cells around it up to the nearest cloud: on to the last cells of
                        // that square, and out of it below
                        const int ring = steps - MAX_LEVEL - 1;
                        const float2 t_out = t_max + ring * t_delta;
                        t_next = min(t_out.x, t_out.y);
                        const int2 crossed = t_out.x < t_out.y
                            ? int2(ring, clamp((int)ceil((t_next - t_max.y) / t_delta.y), 0, ring))
                            : int2(clamp((int)ceil((t_next - t_max.x) / t_delta.x), 0, ring), ring);
                        t_max += crossed * t_delta;
                        cell += crossed * step_dir;
                    }
                    else if (steps > 0)
                    {
                        const float top = steps * _Step;
                        const float y = origin.y + dir.y * t - _Height;
                        if (y < top)
                        {
                            hit.t = t;
                            hit.cell = cell;
                            hit.steps = steps;
                            return hit;
                        }
                        // over the cloud: down onto its top before the ray leaves the cell
                        const float t_top = dir.y < 0.0f ? (_Height + top - origin.y) / dir.y : 1e8f;
                        if (t_top <= min(t_next, t_exit))
                        {
                            hit.t = max(t_top, t);
                            hit.cell = cell;
                            hit.steps = steps;
                            hit.top = true;
                            return hit;
                        }
                    }
                    t = t_next;
                    if (t > t_exit) return hit;
                    if (t_max.x < t_max.y) { t_max.x += t_delta.x; cell.x += step_dir.x; hit.from = int2(step_dir.x, 0); }
                    else { t_max.y += t_delta.y; cell.y += step_dir.y; hit.from = int2(0, step_dir.y); }
                }
                return hit;
            }

            // Distance to the veil on a ray, < 0 = none
            float veil(float3 origin, float3 dir, float h, int2 wrap)
            {
                const float t = abs(dir.y) < 1e-5f ? -1.0f : (_VeilHeight - origin.y) / dir.y;
                if (_VeilAlpha <= 0.0f || t <= 0.0f || t * h >= _VeilFadeEnd) return -1.0f;
                const float2 p = origin.xz + dir.xz * t - float2(_Time.y * _VeilSpeed, 0.0f);
                const int2 cell = (int2)floor(p / _VeilCellSize);
                return LOAD_TEXTURE2D(_VoxelCloudMap, uint2(cell & wrap)).g > 0.5f ? t : -1.0f;
            }

            half4 frag(Varyings IN, out float depth : SV_Depth) : SV_Target
            {
                const float2 uv = GetNormalizedScreenSpaceUV(IN.positionCS);
                const float3 origin = _WorldSpaceCameraPos;
                const float3 far_point = ComputeWorldSpacePosition(uv, UNITY_RAW_FAR_CLIP_VALUE, UNITY_MATRIX_I_VP);
                const float3 dir = normalize(far_point - origin);
                const float h = max(length(dir.xz), 1e-5f); // horizontal distance per unit of t

                const int2 wrap = cloud_wrap();
                const float veil_t = veil(origin, dir, h, wrap);
                float t_enter, t_exit;
                const bool in_layer = layer_span(origin, dir, h, t_enter, t_exit);
                if (!in_layer && veil_t < 0.0f) discard;

                // --- the terrain on this pixel ---
                float scene_t = 1e8f, scene_fog = 1.0f;
                const float buffer_depth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                const float raw = buffer_depth;
                #else
                const float raw = lerp(UNITY_NEAR_CLIP_VALUE, 1.0f, buffer_depth);
                #endif
                if (raw != UNITY_RAW_FAR_CLIP_VALUE)
                {
                    const float3 scene = ComputeWorldSpacePosition(uv, raw, UNITY_MATRIX_I_VP);
                    scene_t = dot(scene - origin, dir);
                    scene_fog = horizon_fog_amount(scene);
                }

                // --- the clouds: terrain without fog hides every cloud behind it, so the walk ends there ---
                const float t_end = scene_fog <= 0.0f ? min(t_exit, scene_t) : t_exit;
                CloudHit cloud = (CloudHit)0;
                cloud.t = -1.0f;
                UNITY_BRANCH
                if (in_layer && t_enter <= t_end) cloud = heap_cloud(origin, dir, t_enter, t_end, wrap);
                if (cloud.t < 0.0f && veil_t < 0.0f) discard;

                // --- opacity: fades with the horizontal distance; terrain in front hides it as far as it is not fogged ---
                float cloud_shown = 0.0f, veil_alpha = 0.0f;
                if (cloud.t >= 0.0f)
                    cloud_shown = (1.0f - smoothstep(_FadeStart, _FadeEnd, cloud.t * h)) * (scene_t < cloud.t ? scene_fog : 1.0f);
                if (veil_t >= 0.0f)
                    veil_alpha = _VeilAlpha * (1.0f - smoothstep(_VeilFadeStart, _VeilFadeEnd, veil_t * h)) *
                        (scene_t < veil_t ? scene_fog : 1.0f);
                float cloud_alpha = (cloud.t > 0.0f ? _Alpha : _InsideAlpha) * cloud_shown;

                // --- depth: the heap cloud's where it is opaque enough and in front, else the terrain's unchanged ---
                depth = buffer_depth;
                if (cloud_alpha >= DEPTH_ALPHA && cloud.t <= scene_t) depth = cloud_depth(dir * cloud.t);

                // --- blend: a veil in front lies over the cloud, one behind does not shine through it ---
                if (cloud.t < 0.0f || veil_t < cloud.t) cloud_alpha *= 1.0f - veil_alpha;
                else veil_alpha *= 1.0f - cloud_shown;
                const float alpha = cloud_alpha + veil_alpha;
                if (alpha <= 0.0f) discard;
                float3 color = _VoxelCloudColor.rgb * VEIL_SHADE;
                if (cloud.t >= 0.0f)
                {
                    const float shade = cloud_shade(cloud, origin, dir, wrap);
                    const float3 cloud_color = _VoxelCloudColor.rgb * _Light * shade * lerp(_ShadeTint.rgb, 1.0f, shade);
                    color = lerp(color, cloud_color, cloud_alpha / alpha);
                }

                // the biome fog veils the clouds as it veils the sky behind them (AD-186)
                return half4(lerp(color, biome_fog_color(), biome_fog_sky_veil(dir)), alpha);
            }
            ENDHLSL
        }
    }
}
