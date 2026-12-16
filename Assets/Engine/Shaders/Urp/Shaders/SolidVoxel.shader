Shader "Custom/VoxelShader"
{
    Properties
    {
        _AOColor ("AO Color", Color) = (0, 0, 0, 1)
        _AOCurve("AOCurve", Vector) = (0.75, 0.825, 0.9, 1)
        _AOIntensity("AOIntensity", Range(0, 1)) = 1
        _AOPower("AOPower", Range(1, 10)) = 1
        _FaceShade("Face shade (top, bottom, x sides, z sides)", Vector) = (1, 0.62, 0.8, 0.88)
        [NoScaleOffset] _Textures ("Textures", 2DArray) = "" {}
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "UniversalMaterialType" = "Unlit"
            "Queue" = "Geometry"
        }

        // ─────────────────────────────────────────────────────────────
        // Shared data types used by every pass
        // ─────────────────────────────────────────────────────────────
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "VoxelShaderCommon.hlsl"

        // ── Material properties ───────────────────────────────────
        // Declared once for every pass: the SRP Batcher needs the same UnityPerMaterial layout in all of them.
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
            float2 uv : TEXCOORD0; // xy = tile UV
            uint4 packed : TEXCOORD1; // PointData.packed, layout in VoxelCommon.hlsl
            float2 faceUv : TEXCOORD7; // corner AO and light blend (VoxelVertexData.faceUv)
            float3 positionWS : TEXCOORD2; // horizon fog
            float shade : TEXCOORD3; // face shade
            float3 tint : TEXCOORD4; // biome tint factor, 1 = none (texture_tint)
            nointerpolation uint tintMask : TEXCOORD5; // mask slice, TINT_NO_MASK = the whole face
            float4 caustics : TEXCOORD6; // xyz = face normal, w = caustics weight (caustics_weight)
        };

        // ── Vertex shader with expansion ─────────────────────────────
        Varyings vert(uint vertexID : SV_VertexID)
        {
            VoxelVertexData v = fetch_vertex_data(vertexID);

            Varyings o;
            o.positionCS = TransformObjectToHClip(v.positionOS);
            o.uv = v.uv;
            o.faceUv = v.faceUv;
            o.packed = v.packed;
            o.positionWS = TransformObjectToWorld(v.positionOS);
            o.shade = face_shade(_FaceShade, v.normal);
            o.tint = 1.0f;
            o.tintMask = TINT_NO_MASK;
            o.caustics = float4(v.normal, caustics_weight(v.packed, v.normal));
            return o;
        }

        // The forward pass's vertex shader: also the biome tint of the face's texture (DEC-122); the depth pass
        // leaves it out.
        // Diagnostics (RenderProbe): VOXEL_PROBE_NO_TINT leaves the tint out, to size its cost; VOXEL_PROBE_SLIM_EXPORT
        // exports only the position and the packed point (wrong look), to tell attribute export from the rest.
        #if defined(VOXEL_PROBE_SLIM_EXPORT)
        struct SlimVaryings
        {
            float4 positionCS : SV_POSITION;
            uint4 packed : TEXCOORD1;
        };

        SlimVaryings vert_tinted(uint vertexID : SV_VertexID)
        {
            VoxelVertexData v = fetch_vertex_data(vertexID);
            SlimVaryings o;
            o.positionCS = TransformObjectToHClip(v.positionOS);
            o.packed = v.packed;
            return o;
        }
        #else
        Varyings vert_tinted(uint vertexID : SV_VertexID)
        {
            Varyings o = vert(vertexID);
            #if !defined(VOXEL_PROBE_NO_TINT)
            texture_tint(get_tex_index(o.packed), o.positionWS, o.tint, o.tintMask);
            #endif
            return o;
        }
        #endif
        ENDHLSL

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

            Cull Back
            ZTest LEqual
            ZWrite On
            Blend One Zero

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex   vert_tinted
            #pragma fragment frag
            // Caustics on faces under water (RendererSettings.caustics)
            #pragma multi_compile _ VOXEL_CAUSTICS
            // Diagnostics only (RenderProbe), off in the game
            #pragma multi_compile _ VOXEL_PROBE_SLIM_EXPORT VOXEL_PROBE_NO_TINT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D_ARRAY(_Textures);
            SAMPLER(sampler_Textures);

            struct FragExtraData
            {
                uint texture_index;
                uint ao;
            };

            FragExtraData unpack_frag_extra_data(uint4 packed)
            {
                FragExtraData data;
                data.texture_index = get_tex_index(packed);
                data.ao = get_ao(packed);
                return data;
            }

            #if defined(VOXEL_PROBE_SLIM_EXPORT)
            // The slim variant's fragment shader: one texture lookup at a screen-space uv and the corner light, so the
            // pixel work stays near the shipped one while nothing else is exported
            half4 frag(SlimVaryings IN) : SV_Target
            {
                const float2 uv = frac(IN.positionCS.xy * (1.0f / 16.0f));
                const float4 albedo = SAMPLE_VOXEL_TEX(_Textures, sampler_Textures, uv, get_tex_index(IN.packed));
                return half4(albedo.rgb * calc_voxel_light(IN.packed, float2(0.5f, 0.5f), 1.0f), 1);
            }
            #else
            // ── Fragment shader ───────────────────────────────────────
            half4 frag(Varyings IN) : SV_Target
            {
                // --- Texture array sample ---
                FragExtraData extra = unpack_frag_extra_data(IN.packed);
                float2 uv = IN.uv;
                float4 albedo = SAMPLE_VOXEL_TEX(_Textures, sampler_Textures, uv, extra.texture_index);
                albedo.rgb = apply_texture_tint(albedo.rgb, IN.tint, IN.tintMask, uv);

                // --- Ambient occlusion ---
                float4 ao_color = calc_ao_color(_AOColor, albedo, _AOCurve, extra.ao, _AOIntensity, _AOPower, IN.faceUv);

                // --- Light ---
                const float caustics = caustics_amount(IN.positionWS, IN.caustics.xyz, IN.caustics.w);
                float3 light = calc_voxel_light(IN.packed, IN.faceUv, IN.shade, caustics);

                // --- Final colour ---
                return half4(apply_horizon_fog(ao_color.rgb * light, IN.positionWS, face_sky_light(IN.packed, IN.faceUv)), 1);
            }
            #endif
            ENDHLSL
        }

        // ═════════════════════════════════════════════════════════════
        // Pass – Depth Only
        // ═════════════════════════════════════════════════════════════
        Pass
        {
            Name "DepthOnly"
            Tags
            {
                "LightMode" = "DepthOnly"
            }

            Cull Back
            ZTest LEqual
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex   vert
            #pragma fragment frag_depth

            half frag_depth(Varyings IN) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }
}