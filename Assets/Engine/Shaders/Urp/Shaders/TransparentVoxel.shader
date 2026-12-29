Shader "Custom/TransparentVoxel"
{
    Properties
    {
        _AOColor ("AO Color", Color) = (0, 0, 0, 1)
        _AOCurve("AOCurve", Vector, 4) = (0.75, 0.825, 0.9, 1)
        _AOIntensity("AOIntensity", Range(0, 1)) = 1
        _AOPower("AOPower", Range(1, 10)) = 1
        _FaceShade("Face shade (top, bottom, x sides, z sides)", Vector) = (1, 0.62, 0.8, 0.88)
        [NoScaleOffset] _Textures ("Textures", 2DArray) = "" {}
    }

    // The blended blocks of the transparent layer, from its buffer (the cut-out leaves have a render layer of their own,
    // drawn by CutoutVoxel):
    // - VoxelGlass: glass and other plain see-through blocks, drawn by VoxelGlassFeature after the skybox, before
    //   the transparents, so a liquid surface in front blends over them. No depth write, so a liquid surface
    //   behind the glass is still drawn.
    // - VoxelLiquidDepth: the liquids' depth only, drawn by VoxelGlassFeature before the transparents, so the
    //   liquid surface below draws only its nearest face per pixel. The culling appends the visible pages in a
    //   different order every frame; without this pass two liquid faces behind each other (a lake's underside
    //   and its surface above) were blended once or twice by that order and flickered per partition. A small
    //   depth bias (Offset) lets the forward pass, compiled separately, pass for that nearest face in every pixel.
    // - Universal Forward: the voxels with a volume slot (liquids): a tinted, alpha-blended surface with a
    //   world-space pattern scrolling in two directions, coloured by the biome's water colour (world tint map),
    //   with URP's transparents. Marks its pixels in the stencil (LIQUID_STENCIL).
    // - VoxelGlassOver: the glass again, drawn by VoxelGlassFeature after the transparents, only on liquid pixels
    //   and only where the glass lies in front of the liquid surface, so the liquid does not cover it.
    // A pass's other quads collapse to a point and are not rasterised.
    // A liquid's depth is pulled LIQUID_DEPTH_PULL towards the camera along the view ray (its place on screen stays
    // the same, so no seams open at the block edges): a liquid face and the leaf face in the same plane (both drawn:
    // two different see-through voxels keep both faces) split along different diagonals and z-fought per triangle;
    // now the liquid face wins.

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "UniversalMaterialType" = "Unlit"
            "Queue" = "Transparent"
        }

        // ─────────────────────────────────────────────────────────────
        // Shared data types used by every pass
        // ─────────────────────────────────────────────────────────────
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "VoxelShaderCommon.hlsl"
        #include "../VoxelCommon.hlsl"

        // ── Material properties ───────────────────────────────────
        CBUFFER_START(UnityPerMaterial)
            float4 _AOColor;
            float _AOIntensity;
            float _AOPower;
            float4 _AOCurve;
            float4 _FaceShade;
        CBUFFER_END

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            uint4 packed : TEXCOORD1;
            float2 faceUv : TEXCOORD6; // corner AO and light blend (VoxelVertexData.faceUv)
            float3 positionWS : TEXCOORD2; // horizon fog
            float4 positionSS : TEXCOORD3;
            float2 shade : TEXCOORD4; // face shade seen from the front, from the back
            nointerpolation float3 normal : TEXCOORD5; // the quad's normal, for the liquid's world-space pattern
            float3 waterColor : TEXCOORD7; // the biome's water colour (biome_water_color) under the cave biomes' (cave_water_tint)
        };

        // ── Vertex shader with expansion ─────────────────────────────
        // How far a liquid vertex moves towards the camera along its view ray, in blocks: only its depth changes,
        // so it wins against a face in its own plane (leaves); at most half the distance to the camera
        static const float LIQUID_DEPTH_PULL = 1.0f / 128.0f;

        // volume_pass: draw the voxels with a volume slot (liquids), else the plain blended ones (glass); water_color: also
        // read the water's colour (the colour passes only, not the depth pass)
        Varyings vert_filtered(const uint vertexID, const bool volume_pass, const bool water_color)
        {
            VoxelVertexData v = fetch_vertex_data(vertexID);

            Varyings o = (Varyings)0;

            // The cut-out points are in a buffer of their own; the get_cutout test only guards against a stray one.
            if (get_cutout(v.packed) || (get_volume_fog(v.packed) != 0) != volume_pass) return o;
            o.positionWS = TransformObjectToWorld(v.positionOS);
            float3 drawn_ws = o.positionWS;
            if (volume_pass)
            {
                const float3 to_camera = GetCameraPositionWS() - drawn_ws;
                const float distance = length(to_camera);
                drawn_ws += to_camera * (min(LIQUID_DEPTH_PULL, 0.5f * distance) / max(distance, 1e-5f));
            }

            o.positionCS = TransformWorldToHClip(drawn_ws);
            o.uv = v.uv;
            o.faceUv = v.faceUv;
            o.packed = v.packed;
            o.positionSS = ComputeScreenPos(o.positionCS);
            o.shade = float2(face_shade(_FaceShade, v.normal), face_shade(_FaceShade, -v.normal));
            o.normal = v.normal;
            // the cave colour fades out where sky light reaches the water, as the biome fog fades in: open water beside a
            // steep bank keeps the surface's colour
            if (water_color)
            {
                const float4 cave = cave_water_tint(o.positionWS) * (1.0f - biome_fog_exposure(face_sky_light(v.packed, v.faceUv)));
                o.waterColor = biome_water_color(o.positionWS) * (1.0f - cave.a) + cave.rgb;
            }
            return o;
        }

        Varyings vert_glass(uint vertexID : SV_VertexID)
        {
            return vert_filtered(vertexID, false, false);
        }

        Varyings vert_volume(uint vertexID : SV_VertexID)
        {
            return vert_filtered(vertexID, true, true);
        }

        Varyings vert_volume_depth(uint vertexID : SV_VertexID)
        {
            return vert_filtered(vertexID, true, false);
        }

        TEXTURE2D_ARRAY(_Textures);
        SAMPLER(sampler_Textures);

        // The surface colour (texture, AO, light, glow and face shade) and its alpha; front: the side of the quad
        // the camera sees (SV_IsFrontFace), so a face seen from inside the block is shaded like the opposite face.
        float4 surface_color(const Varyings IN, const bool front)
        {
            const float4 albedo = SAMPLE_VOXEL_TEX(_Textures, sampler_Textures, IN.uv, get_tex_index(IN.packed));
            const float4 ao_color = calc_ao_color(_AOColor, albedo, _AOCurve, get_ao(IN.packed), _AOIntensity,
                                                  _AOPower, IN.faceUv);
            const float3 light = calc_voxel_light(IN.packed, IN.faceUv, front ? IN.shade.x : IN.shade.y);
            const float glow = calc_glow(get_glow(IN.packed));
            return float4(ao_color.rgb * light * glow, albedo.w * get_surface_alpha(IN.packed));
        }

        half4 frag_glass(Varyings IN, const bool front : SV_IsFrontFace) : SV_Target
        {
            const float4 color = surface_color(IN, front);
            clip(color.a - 0.001f);
            return half4(apply_horizon_fog(color.rgb, IN.positionWS, face_sky_light(IN.packed, IN.faceUv)), color.a);
        }
        ENDHLSL

        // ═════════════════════════════════════════════════════════════
        // Pass – Glass (VoxelGlassFeature, after the skybox)
        // ═════════════════════════════════════════════════════════════
        Pass
        {
            Name "Voxel Glass"
            Tags
            {
                "LightMode" = "VoxelGlass"
            }

            Cull Off
            ZTest LEqual
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex   vert_glass
            #pragma fragment frag_glass
            ENDHLSL
        }

        // ═════════════════════════════════════════════════════════════
        // Pass – Glass over liquids (VoxelGlassFeature, after the transparents)
        // ═════════════════════════════════════════════════════════════
        Pass
        {
            Name "Voxel Glass Over Liquids"
            Tags
            {
                "LightMode" = "VoxelGlassOver"
            }

            Cull Off
            ZTest LEqual // the liquid wrote its depth: glass behind its surface stays under it
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            Stencil
            {
                Ref 64 // LIQUID_STENCIL
                ReadMask 64
                Comp Equal
            }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex   vert_glass
            #pragma fragment frag_glass
            ENDHLSL
        }

        // ═════════════════════════════════════════════════════════════
        // Pass – Liquid depth (VoxelGlassFeature, before the transparents)
        // ═════════════════════════════════════════════════════════════
        // Every liquid face counts as covering its whole quad (no alpha test): the liquids' textures have no holes.
        Pass
        {
            Name "Voxel Liquid Depth"
            Tags
            {
                "LightMode" = "VoxelLiquidDepth"
            }

            Cull Off
            ZTest LEqual
            ZWrite On
            ColorMask 0
            Offset 1, 1 // a little farther: the forward pass's own depth for the nearest face must pass LEqual

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex   vert_volume_depth
            #pragma fragment frag_depth

            half4 frag_depth(Varyings IN) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        // ═════════════════════════════════════════════════════════════
        // Pass – Forward / Unlit
        // ═════════════════════════════════════════════════════════════
        Pass
        {
            Name "Universal Forward"
            Tags
            {
                "LightMode" = "UniversalForward"
            }

            Cull Off
            ZTest LEqual // after VoxelLiquidDepth only the nearest liquid face passes
            ZWrite On // the same depth again; keeps the liquid depth for the fog when the pre-pass is missing
            Blend SrcAlpha OneMinusSrcAlpha
            Stencil
            {
                Ref 64 // LIQUID_STENCIL: the pixels a liquid surface covers, for the VoxelGlassOver pass
                WriteMask 64
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex   vert_volume
            #pragma fragment frag
            // Colours what lies beyond a distance limit (DetailLimits.Marked)
            #pragma multi_compile_fragment _ VOXEL_DETAIL_MARK

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            // Surface look of the liquids, by slot (VoxelRegistry.VolumeFogDef); slot 0 = none.
            struct VolumeFog
            {
                float3 tint;
                float biomeTint;
                float depthFade;
                float depthAlpha;
                float flowSpeed;
                float patternStrength;
                float sight; // the liquid's fog length (1 / its underwater fog density), 0 = none
            };

            StructuredBuffer<VolumeFog> _VoxelVolumeFog;

            // The water surface's own motion (VoxelPostProcessHandler.ApplySettings from RendererSettings, all 0 =
            // off): x = how strongly the waves shade the surface, y = their speed, z = how much the pattern's tiling
            // is broken up (a turned second sample, a slow large-scale contrast, a calmer pattern far away), w = 1
            // for the look from above (Fresnel and sight; 0 = the plain surface of DEC-119).
            float4 _VoxelLiquidWaves;

            // Smooth value noise in [0, 1] over a unit grid
            float hash21(float2 p)
            {
                p = frac(p * float2(123.34f, 456.21f));
                p += dot(p, p + 45.32f);
                return frac(p.x * p.y);
            }

            float value_noise(const float2 p)
            {
                const float2 i = floor(p);
                const float2 f = frac(p);
                const float2 u = f * f * (3.0f - 2.0f * f);
                return lerp(lerp(hash21(i), hash21(i + float2(1.0f, 0.0f)), u.x),
                            lerp(hash21(i + float2(0.0f, 1.0f)), hash21(i + 1.0f), u.x), u.y);
            }

            // Gentle waves on a liquid's top: four long, slow sine swells in different directions (wavelengths 17,
            // 11, 7 and 5 blocks, steepness 0.075, deep-water speed slowed to 35 %). Returns the slope of the summed
            // height in x and z; the surface itself stays flat (no vertex motion, DEC-119).
            float2 wave_slope(const float2 p, const float t)
            {
                const float2 dir[4] = { float2(0.80f, 0.60f), float2(-0.35f, 0.94f), float2(0.96f, -0.28f),
                                        float2(0.20f, -0.98f) };
                const float wavelength[4] = { 17.0f, 11.0f, 7.0f, 5.0f };
                float2 slope = 0.0f;
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    const float k = 6.2831853f / wavelength[i];
                    const float omega = sqrt(9.81f * k) * 0.35f;
                    slope += 0.075f * dir[i] * cos(k * dot(dir[i], p) - omega * t); // a × k = 0.075
                }
                return slope;
            }

            // Whether a face is a top or bottom face (else a side).
            bool is_horizontal(const float3 normal)
            {
                const float3 n = abs(normal);
                return n.y >= n.x && n.y >= n.z;
            }

            // World-space texture coordinates of a face by its normal: top/bottom by x/z, the sides by their
            // horizontal axis and y (v up), so the pattern runs on across blocks.
            float2 world_uv(const float3 positionWS, const float3 normal)
            {
                if (is_horizontal(normal)) return positionWS.xz;
                return abs(normal.x) >= abs(normal.z) ? positionWS.zy : positionWS.xy;
            }

            // The liquid's texture pattern: two samples in world space scrolling in two directions (on the sides
            // both run down), averaged. dx, dy: gradients of the unscrolled coordinates uv, so the mip level stays steady and it
            // can run inside a branch.
            float4 liquid_pattern(const float2 uv, const float2 dx, const float2 dy, const float3 normal, const uint tex, const float speed)
            {
                const float t = _Time.y * speed;
                const bool top = is_horizontal(normal);
                const float2 flow_a = top ? float2(0.8f, 0.35f) : float2(0.0f, 1.0f);
                const float2 flow_b = top ? float2(-0.45f, -0.9f) : float2(0.15f, 0.6f);
                const float4 a = SAMPLE_TEXTURE2D_ARRAY_GRAD(_Textures, sampler_Textures, voxel_tex_uv_wrap(uv + flow_a * t, abs(dx) + abs(dy)), tex, dx, dy);
                // On a top, the second sample turns by 37° and scales by 0.77 when the tiling is broken up, so the
                // two patterns no longer line up on the block grid (axis-aligned, they beat every 4 blocks)
                const float turn = top ? _VoxelLiquidWaves.z : 0.0f;
                const float2x2 r = float2x2(1.0f - 0.2014f * turn, -0.6018f * turn,
                                            0.6018f * turn, 1.0f - 0.2014f * turn); // cos/sin 37° at turn 1
                const float scale_b = lerp(0.75f, 0.77f, turn);
                const float2 dx_b = mul(r, dx) * scale_b;
                const float2 dy_b = mul(r, dy) * scale_b;
                const float2 uv_b = mul(r, uv) * scale_b + flow_b * t + 0.37f;
                const float4 b = SAMPLE_TEXTURE2D_ARRAY_GRAD(_Textures, sampler_Textures,
                                                            voxel_tex_uv_wrap(uv_b, abs(dx_b) + abs(dy_b)), tex, dx_b, dy_b);
                return 0.5f * (a + b);
            }

            // ── Fragment shader ───────────────────────────────────────
            half4 frag(Varyings IN, const bool front : SV_IsFrontFace) : SV_Target
            {
                const uint tex = get_tex_index(IN.packed);
                const VolumeFog liquid = _VoxelVolumeFog[get_volume_fog(IN.packed)];

                // --- Pattern: the scrolling world-space texture around its mean colour. It and the waves go over into a plain
                // surface before the liquids' limit ---
                const float detail = detail_fade(IN.positionWS, GetCameraPositionWS(), _VoxelDetail.z, _VoxelDetailFade.z);
                const float2 uv = world_uv(IN.positionWS, IN.normal);
                const float2 dx = ddx(uv);
                const float2 dy = ddy(uv);
                const float4 mean = SAMPLE_TEXTURE2D_ARRAY_LOD(_Textures, sampler_Textures, float2(0.5f, 0.5f),
                                                               tex, 16); // the last mip: the texture's mean
                float4 pattern = mean;
                [branch] if (detail > 0.0f)
                    pattern = lerp(mean, liquid_pattern(uv, dx, dy, IN.normal, tex, liquid.flowSpeed), detail);
                const bool water_top = liquid.biomeTint > 0.5f && IN.normal.y > 0.5f;
                float3 albedo;
                if (liquid.biomeTint > 0.5f)
                {
                    // the biome colour carries the pattern's light and dark as a luminance ratio; on a top the
                    // pattern's contrast varies slowly over about 23 blocks and calms with the distance, before it ends at the liquids' limit,
                    // so the repeating tile no longer reads as a grid
                    float strength = liquid.patternStrength;
                    if (water_top && _VoxelLiquidWaves.z > 0.0f && detail > 0.0f)
                    {
                        const float patch = value_noise(IN.positionWS.xz / 23.0f + _Time.y * 0.02f);
                        const float far = saturate(length(IN.positionWS - GetCameraPositionWS()) / 80.0f);
                        strength *= lerp(1.0f, (0.35f + 1.1f * patch) * lerp(1.0f, 0.4f, far), _VoxelLiquidWaves.z);
                    }
                    const float k = Luminance(pattern.rgb) / max(Luminance(mean.rgb), 1e-3f);
                    albedo = IN.waterColor * (1.0f + (k - 1.0f) * strength);
                }
                else
                    albedo = mean.rgb + (pattern.rgb - mean.rgb) * liquid.patternStrength;
                albedo *= liquid.tint;

                // --- AO, light, glow, face shade (as the other voxels, by the face uv) ---
                const float4 ao_color = calc_ao_color(_AOColor, float4(albedo, 1.0f), _AOCurve, get_ao(IN.packed),
                                                      _AOIntensity, _AOPower, IN.faceUv);
                const float3 light = calc_voxel_light(IN.packed, IN.faceUv, front ? IN.shade.x : IN.shade.y);
                float3 color = ao_color.rgb * light * calc_glow(get_glow(IN.packed));
                float alpha = pattern.a * get_surface_alpha(IN.packed);

                // --- Waves: on a water top the swells' slope tilts the normal, which shades the surface against the
                // sky and the sun (light flanks facing the light, dark ones away) and feeds the Fresnel term below ---
                float3 surface_normal = IN.normal;
                [branch] if (water_top && _VoxelLiquidWaves.x > 0.0f && detail > 0.0f)
                {
                    const float2 slope = wave_slope(IN.positionWS.xz, _Time.y * _VoxelLiquidWaves.y) * detail;
                    surface_normal = normalize(float3(-slope.x, 1.0f, -slope.y));
                    const float3 sun = _VoxelSunDirection.y > 0.0f ? _VoxelSunDirection.xyz : float3(0.6f, 0.8f, 0.0f);
                    color *= 1.0f + _VoxelLiquidWaves.x * 2.0f * (dot(surface_normal, sun) - sun.y);
                }

                // --- Seen from inside the liquid: the surface's own alpha times _VoxelLiquidWindow.w (1 = as from
                // above), so it reads as water. Outside Snell's window it mirrors the deep liquid (total internal
                // reflection), as dark as the fog: past the window's soft edge the colour turns to the mirror's while
                // the opacity runs on from the surface's and grows with the distance to that point and the angle; the window can fade into a glow with depth. Without the mirror only the alpha applies ---
                if (!front && _VoxelLiquidView.x > 0.0f)
                {
                    const float3 to_point = IN.positionWS - GetCameraPositionWS();
                    const float3 view = normalize(to_point);
                    // The wave pattern, -1 to 1 around its mean, bends the window's edge and shades the mirror
                    const float wave = clamp(Luminance(pattern.rgb) / max(Luminance(mean.rgb), 1e-3f) - 1.0f, -1.0f, 1.0f);
                    const float k = 1.0f + wave * liquid.patternStrength * 0.5f;
                    alpha = saturate(alpha * _VoxelLiquidWindow.w);
                    const float fade = _VoxelLiquidWindow.x;
                    color = lerp(color, liquid_glow_color() * k, fade);
                    alpha = lerp(alpha, 1.0f, fade);
                    const float mirror = liquid_mirror_amount(dot(view, IN.normal) + wave * _VoxelLiquidWindow.z);
                    color = lerp(color, liquid_mirror_color() * k, mirror);
                    alpha = lerp(alpha, liquid_mirror_opacity(alpha, length(to_point), dot(view, IN.normal)), mirror);
                }
                else if (!front && _VoxelLiquidWindow.w > 0.0f)
                    alpha = saturate(alpha * _VoxelLiquidWindow.w);

                // --- Seen from outside: how much of what lies behind the surface shows ---
                const bool from_above = _VoxelLiquidWaves.w > 0.5f;
                if (front)
                {
                    const float3 to_camera = GetCameraPositionWS() - IN.positionWS;
                    // Fresnel (Schlick, water's F0 0.02): towards grazing angles the surface reflects almost all
                    // light; without reflections (DEC-119) it turns opaque in its own colour
                    const float c = saturate(dot(normalize(to_camera), surface_normal));
                    if (from_above) alpha = lerp(alpha, 1.0f, 0.02f + 0.98f * pow(1.0f - c, 5.0f));
                    const bool sight = from_above && liquid.sight > 0.0f;
                    if (liquid.depthFade > 0.0f || sight)
                    {
                        const float2 screen_uv = IN.positionSS.xy / IN.positionSS.w;
                        const float behind = max(LinearEyeDepth(SampleSceneDepth(screen_uv), _ZBufferParams) -
                                                 IN.positionSS.w, 0.0f);
                        // Depth tint: the alpha rises with the scene depth behind the surface
                        if (liquid.depthFade > 0.0f)
                            alpha = lerp(alpha, max(alpha, liquid.depthAlpha), saturate(behind / liquid.depthFade));
                        // Sight: the view ray crosses this much liquid to what lies behind, which fades as it would
                        // under water (exp² over the liquid's fog length), so from above one sees no further into
                        // the liquid than from inside it (far kelp at a grazing angle)
                        if (sight)
                        {
                            const float path = behind * length(to_camera) / max(IN.positionSS.w, 1e-3f);
                            const float r = path / liquid.sight;
                            alpha = 1.0f - (1.0f - alpha) * exp(-r * r);
                        }
                    }
                }

                clip(alpha - 0.001f);
                #if defined(VOXEL_DETAIL_MARK)
                color = mark_detail(color, MARK_LIQUIDS, 1.0f - detail);
                #endif
                return half4(apply_horizon_fog(color, IN.positionWS, face_sky_light(IN.packed, IN.faceUv)), alpha);
            }
            ENDHLSL
        }
    }
}
