Shader "Engine/VoxelSky"
{
    // The colours and sizes are keys: VoxelWorldRenderer blends them by the sun's height every frame (SkyPalette) and
    // hands the result to this shader and to the horizon fog as globals, so the fog always meets the sky.
    Properties
    {
        [Header(Day)]
        _HorizonColor ("Day horizon", Color) = (0.66, 0.80, 0.94, 1)
        _ZenithColor ("Day zenith", Color) = (0.25, 0.48, 0.86, 1)
        [Header(Dusk and dawn)]
        _DuskHorizonColor ("Dusk horizon", Color) = (0.80, 0.66, 0.66, 1)
        _DuskZenithColor ("Dusk zenith", Color) = (0.24, 0.30, 0.56, 1)
        _GlowColor ("Glow on the sun's side", Color) = (1, 0.56, 0.26, 1)
        _GlowStrength ("Glow strength", Range(0, 1)) = 0.85
        [Header(Night)]
        _NightHorizonColor ("Night horizon", Color) = (0.10, 0.13, 0.24, 1)
        _NightZenithColor ("Night zenith", Color) = (0.02, 0.035, 0.09, 1)
        _StarDensity ("Star density (share of cells)", Range(0, 0.2)) = 0.045
        [Header(Gradient)]
        _GradientPower ("Gradient power", Range(0.1, 4)) = 0.6
        [Header(Sun and moon)]
        _SunSize ("Sun half-size (tangent)", Range(0.01, 0.2)) = 0.065
        _MoonSize ("Moon half-size (tangent)", Range(0.01, 0.2)) = 0.05
        _SunHalo ("Sun halo", Range(0, 1)) = 0.3
        _MoonHalo ("Moon halo", Range(0, 1)) = 0.12
        [Header(Clouds)]
        _CloudDayColor ("Cloud day", Color) = (1, 1, 1, 1)
        _CloudDuskColor ("Cloud dusk", Color) = (1, 0.78, 0.68, 1)
        _CloudNightColor ("Cloud night", Color) = (0.16, 0.19, 0.30, 1)
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Background"
            "Queue" = "Background"
            "PreviewType" = "Skybox"
        }

        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma target 4.5 // VoxelShaderCommon.hlsl declares the voxel buffers
            #pragma vertex   vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "VoxelShaderCommon.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 direction : TEXCOORD0;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.direction = v.positionOS.xyz;
                return o;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                return half4(veiled_sky_color(normalize(IN.direction)), 1);
            }
            ENDHLSL
        }
    }
}
