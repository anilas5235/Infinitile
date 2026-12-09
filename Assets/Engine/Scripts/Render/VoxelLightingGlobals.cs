using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     The shader globals of the voxel lighting. The <see cref="DayNightCycle" /> drives them every frame;
    ///     without one the renderer sets the defaults (full daylight), so a scene without the component is lit.
    /// </summary>
    public static class VoxelLightingGlobals{
        public const float DefaultSkyBrightness = 1f;
        public const float DefaultAmbient = 0.04f;

        public static void Set(float skyBrightness, Color skyTint, float ambient){
            Shader.SetGlobalFloat(VoxelSkyBrightnessNameID, skyBrightness);
            Shader.SetGlobalColor(VoxelSkyTintNameID, skyTint);
            Shader.SetGlobalFloat(VoxelAmbientNameID, ambient);
        }

        public static void SetDefaults(){
            Set(DefaultSkyBrightness, Color.white, DefaultAmbient);
        }

        /// <summary>
        ///     Horizon fog of the voxel shaders: none up to <paramref name="start" />, rising exponentially with
        ///     <paramref name="steepness" /> to full at <paramref name="end" /> (the larger of the x and z blocks from
        ///     the camera, a square like the drawn chunks), in the sky's colour in the view direction
        ///     (<see cref="SetSky" />, VoxelSky.hlsl), whose gradient bends with <paramref name="gradientPower" />. The
        ///     power is set when the fog is off too, since the sky reads it.
        /// </summary>
        public static void SetHorizonFog(bool enabled, float gradientPower, float start, float end, float steepness){
            Shader.SetGlobalVector(VoxelFogParamsNameID, FogParams(enabled, start, end, gradientPower));
            Shader.SetGlobalVector(VoxelFogCurveNameID, FogCurve(steepness));
        }

        /// <summary>
        ///     The sky of VoxelSky.hlsl (sky, horizon fog) and the cloud colour: the blended colours of
        ///     <paramref name="state" />, the sun and moon sizes and halos (<see cref="SkyPalette.Bodies" />), the share
        ///     of star cells, and the rotation from world directions to the sun light's frame that carries the sun,
        ///     the moon and the stars. Without a sun there are no bodies or stars. The colours are the sky material's
        ///     (sRGB); the material converts its own colours to linear, a global colour is passed on as it is, so they
        ///     are converted here or the sky is paler than its keys.
        /// </summary>
        public static void SetSky(in SkyState state, Vector4 bodies, float starDensity, bool hasSun,
            Matrix4x4 skyRotation){
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Shader.SetGlobalColor(VoxelHorizonColorNameID, linear ? state.Horizon.linear : state.Horizon);
            Shader.SetGlobalColor(VoxelZenithColorNameID, linear ? state.Zenith.linear : state.Zenith);
            Color glow = linear ? state.GlowColor.linear : state.GlowColor;
            glow.a = state.Glow;
            Shader.SetGlobalColor(VoxelSkyGlowColorNameID, glow);
            Shader.SetGlobalColor(VoxelCloudColorNameID, linear ? state.Cloud.linear : state.Cloud);
            Shader.SetGlobalVector(VoxelSkyParamsNameID, SkyParams(state.Night, starDensity, hasSun));
            Shader.SetGlobalVector(VoxelSkyBodiesNameID, bodies);
            Shader.SetGlobalMatrix(VoxelSkyRotationNameID, skyRotation);
        }

        /// <summary>Shader form of the sky's switches: x = night amount, y = star density, z = 1 with a sun.</summary>
        public static Vector4 SkyParams(float night, float starDensity, bool hasSun){
            return hasSun ? new Vector4(night, starDensity, 1f, 0f) : Vector4.zero;
        }

        /// <summary>
        ///     Shader form of the fog: x = start, y = 1 / (end − start), z = 1 when on, w = the sky's gradient power.
        /// </summary>
        public static Vector4 FogParams(bool enabled, float start, float end, float gradientPower){
            return new Vector4(start, 1f / Mathf.Max(end - start, 1e-3f), enabled ? 1f : 0f, gradientPower);
        }

        /// <summary>
        ///     Shader form of the fog's rise (exp(k t) − 1) / (exp(k) − 1) over t = 0..1: x = k, y = 1 / (exp(k) − 1).
        ///     The steepness is kept above 0, where the curve becomes a straight line.
        /// </summary>
        public static Vector4 FogCurve(float steepness){
            float k = Mathf.Max(steepness, 1e-3f);
            return new Vector4(k, 1f / (Mathf.Exp(k) - 1f), 0f, 0f);
        }

        /// <summary>
        ///     Strength of the voxel shaders' face shade: 0 lights every face alike, 1 is the full shade
        ///     (<see cref="Settings.RendererSettings.faceShadeStrength" />).
        /// </summary>
        public static void SetFaceShadeStrength(float strength){
            Shader.SetGlobalFloat(VoxelFaceShadeStrengthNameID, Mathf.Clamp01(strength));
        }

        /// <summary>Unit direction towards the sun for the sky (glow, sun, moon) and the face shade.</summary>
        public static void SetSunDirection(Vector3 towardsSun){
            Shader.SetGlobalVector(VoxelSunDirectionNameID, towardsSun);
        }
    }
}
