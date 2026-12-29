Shader "Hidden/Engine/TargetOutline"
{
    // The frame around the pick shape of the voxel the player targets (VoxelEditor). Each box edge is a quad that the
    // vertex shader widens on screen to _Width pixels (at 1080 lines, scaled with the screen height) and lengthens by
    // half a width at both ends, so the corners close. Drawn after the liquids, which would blend over it as it writes no
    // depth (the order: MeshAndRenderPipeline.md, "Drawing order"), depth tested, and pulled a little towards the camera so
    // the edges show on the block's own faces. Round a leaf block it moves with the block in the wind (TargetOutline.hlsl).
    Properties
    {
        _Color ("Color", Color) = (0, 0, 0, 0.7)
        _Width ("Width (pixels at 1080 lines)", Float) = 3
        _StillCorners ("Corners that stand still in the wind (bits)", Float) = 255
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+1" "RenderType" = "Transparent" }
        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "TargetOutline.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Width;
                float _StillCorners;
            CBUFFER_END

            // How far the lines move towards the camera, in blocks
            static const float TOWARDS_CAMERA = 0.01f;

            struct Attributes
            {
                float3 positionOS : POSITION;  // this end of the edge
                float3 otherOS : TEXCOORD0;    // the other end
                float side : TEXCOORD1;        // which side of the edge, -1 or +1
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            float4 ToClip(float3 positionOS)
            {
                float3 positionWS = TransformObjectToWorld(positionOS);
                positionWS += outline_sway(positionOS, (uint)_StillCorners, positionWS, _WorldSpaceCameraPos);
                positionWS += normalize(GetCameraPositionWS() - positionWS) * TOWARDS_CAMERA;
                return TransformWorldToHClip(positionWS);
            }

            Varyings vert(Attributes input)
            {
                Varyings output;
                float4 p = ToClip(input.positionOS);
                float4 q = ToClip(input.otherOS);
                // An end behind the near plane moves along the edge onto it, so the screen direction stays true
                const float near = _ProjectionParams.y;
                if (p.w < near && q.w >= near) p = lerp(p, q, (near - p.w) / (q.w - p.w));
                else if (q.w < near && p.w >= near) q = lerp(q, p, (near - q.w) / (p.w - q.w));

                float2 halfScreen = _ScreenParams.xy * 0.5;
                float2 ps = p.xy / max(p.w, 1e-5) * halfScreen;
                float2 qs = q.xy / max(q.w, 1e-5) * halfScreen;
                float2 along = qs - ps;
                along = dot(along, along) > 1e-8 ? normalize(along) : float2(1, 0);
                float2 across = float2(-along.y, along.x);
                float halfWidth = 0.5 * _Width * _ScreenParams.y / 1080.0;
                float2 offset = (across * input.side - along) * halfWidth;
                p.xy += offset / halfScreen * p.w;
                output.positionCS = p;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                return _Color;
            }
            ENDHLSL
        }
    }
}
