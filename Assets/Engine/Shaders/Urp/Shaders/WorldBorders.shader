Shader "Hidden/Engine/WorldBorders"
{
    // Lines along the borders of chunks and partitions (WorldBorders.cs). The vertex shader makes a quad of each line and
    // widens it on screen;
    // it gets fainter with the distance. Drawn after the liquids like the frame of the targeted voxel, depth tested, writes no depth.
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+1" "RenderType" = "Transparent" }
        Pass
        {
            Name "Borders"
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

            // Mirrors WorldBorders.Line
            struct Line
            {
                float4 from; // w = kind
                float4 to;
            };
            StructuredBuffer<Line> _BorderLines;
            float _BorderReach; // blocks from the camera to the furthest line, about

            // By WorldBorders.LineKind: colour, and width in pixels at 1080 lines
            static const float4 LOOK[5] = {
                float4(1.0f, 0.85f, 0.1f, 1.5f), // grid on the own chunk: yellow
                float4(0.2f, 0.45f, 1.0f, 4.0f), // corners of the own chunk: blue
                float4(1.0f, 0.2f, 0.15f, 2.5f), // corners of the chunks round it: red
                float4(0.95f, 0.95f, 0.95f, 2.5f), // partitions: white
                float4(0.1f, 1.0f, 0.9f, 3.5f) // the own partition: cyan
            };

            // The whole picture of a line drawn this much nearer, so it shows on the block faces it lies on. The scale leaves
            // every point where it is on screen.
            static const float NEARER = 0.998f;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                nointerpolation float3 colour : TEXCOORD0;
                float2 away : TEXCOORD1; // from the camera, x and z
            };

            float4 to_clip(const float3 positionWS)
            {
                return mul(UNITY_MATRIX_P, float4(TransformWorldToView(positionWS) * NEARER, 1.0f));
            }

            Varyings vert(const uint id : SV_VertexID)
            {
                const Line l = _BorderLines[id / 6u];
                const uint corner = id % 6u;
                const bool end = corner == 1u || corner == 3u || corner == 5u;
                const float side = corner == 0u || corner == 1u || corner == 3u ? -1.0f : 1.0f;
                const float4 look = LOOK[(uint)l.from.w];

                float4 p = to_clip(end ? l.to.xyz : l.from.xyz);
                float4 q = to_clip(end ? l.from.xyz : l.to.xyz);
                Varyings o;
                o.colour = look.rgb;
                float3 here = end ? l.to.xyz : l.from.xyz;
                const float3 there = end ? l.from.xyz : l.to.xyz;
                o.away = 0.0f;
                // An end behind the near plane moves along the line onto it, so the direction on screen stays true
                const float near = _ProjectionParams.y;
                if (p.w < near && q.w < near)
                {
                    o.positionCS = 0.0f;
                    return o;
                }
                if (p.w < near)
                {
                    const float part = (near - p.w) / (q.w - p.w);
                    p = lerp(p, q, part);
                    here = lerp(here, there, part);
                }
                else if (q.w < near) q = lerp(q, p, (near - q.w) / (p.w - q.w));

                const float2 half_screen = _ScreenParams.xy * 0.5f;
                float2 along = (q.xy / q.w - p.xy / p.w) * half_screen * (end ? -1.0f : 1.0f); // from the first end to the second
                const float size = length(along);
                along = size > 1e-4f ? along / size : float2(1.0f, 0.0f);
                const float half_width = max(look.a * _ScreenParams.y / 1080.0f, 1.0f) * 0.5f;
                p.xy += float2(-along.y, along.x) * side * half_width / half_screen * p.w;
                o.positionCS = p;
                o.away = here.xz - _WorldSpaceCameraPos.xz;
                return o;
            }

            half4 frag(const Varyings i) : SV_Target
            {
                return half4(i.colour, lerp(0.9f, 0.35f, saturate(length(i.away) / _BorderReach)));
            }
            ENDHLSL
        }
    }
}
