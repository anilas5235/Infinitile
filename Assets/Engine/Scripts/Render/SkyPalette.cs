using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>The sky's colours at one sun height, blended from the keys of the sky material.</summary>
    public readonly struct SkyState{
        public readonly Color Horizon;
        public readonly Color Zenith;
        public readonly Color GlowColor;
        public readonly float Glow;
        public readonly float Night;
        public readonly Color Cloud;

        public SkyState(Color horizon, Color zenith, Color glowColor, float glow, float night, Color cloud){
            Horizon = horizon;
            Zenith = zenith;
            GlowColor = glowColor;
            Glow = glow;
            Night = night;
            Cloud = cloud;
        }

        /// <summary>A plain white sky without glow or stars, for a missing sky material.</summary>
        public static SkyState White => new(Color.white, Color.white, Color.white, 0f, 0f, Color.white);
    }

    /// <summary>
    ///     Blends the sky material's day, dusk and night keys (VoxelSky.shader) by the sun's height, the y of the unit
    ///     direction towards it: day once the sun is <see cref="DayRise" /> high, dusk with the sun at the horizon,
    ///     night once it is <see cref="NightFall" /> below. The glow on the sun's side is strongest with the sun just
    ///     under the horizon and gone by <see cref="GlowWidth" /> away; the stars fade in from
    ///     <see cref="StarsStart" /> to <see cref="StarsFull" />. Colours stay as the material holds them (sRGB);
    ///     <see cref="VoxelLightingGlobals.SetSky" /> converts them.
    /// </summary>
    public static class SkyPalette{
        public const float DayRise = 0.35f;
        public const float NightFall = 0.22f;
        public const float GlowCentre = -0.03f;
        public const float GlowWidth = 0.45f;
        public const float StarsStart = 0.05f;
        public const float StarsFull = -0.2f;

        /// <summary>The day, dusk or night key, or a blend of two, for the sun height <paramref name="sunY" />.</summary>
        public static Color Blend(Color day, Color dusk, Color night, float sunY){
            return sunY >= 0f
                ? Color.Lerp(dusk, day, math.smoothstep(0f, DayRise, sunY))
                : Color.Lerp(dusk, night, math.smoothstep(0f, NightFall, -sunY));
        }

        /// <summary>Strength of the glow on the sun's side, 0 to 1.</summary>
        public static float GlowAmount(float sunY){
            return 1f - math.smoothstep(0f, GlowWidth, math.abs(sunY - GlowCentre));
        }

        /// <summary>How much of the stars shows, 0 by day to 1 at night.</summary>
        public static float NightAmount(float sunY){
            return math.smoothstep(StarsStart, StarsFull, sunY);
        }

        /// <summary>The sky of <paramref name="sky" /> (an Engine/VoxelSky material) at the sun height.</summary>
        public static SkyState Evaluate(Material sky, float sunY){
            Color horizon = Blend(sky.GetColor(SkyHorizonColorNameID), sky.GetColor(SkyDuskHorizonColorNameID),
                sky.GetColor(SkyNightHorizonColorNameID), sunY);
            Color zenith = Blend(sky.GetColor(SkyZenithColorNameID), sky.GetColor(SkyDuskZenithColorNameID),
                sky.GetColor(SkyNightZenithColorNameID), sunY);
            Color cloud = Blend(sky.GetColor(SkyCloudDayColorNameID), sky.GetColor(SkyCloudDuskColorNameID),
                sky.GetColor(SkyCloudNightColorNameID), sunY);
            float glow = GlowAmount(sunY) * sky.GetFloat(SkyGlowStrengthNameID);
            return new SkyState(horizon, zenith, sky.GetColor(SkyGlowColorNameID), glow, NightAmount(sunY), cloud);
        }

        /// <summary>Sizes and halos of the sun and the moon: x, y half-sizes, z, w halo strengths.</summary>
        public static Vector4 Bodies(Material sky){
            return new Vector4(sky.GetFloat(SkySunSizeNameID), sky.GetFloat(SkyMoonSizeNameID),
                sky.GetFloat(SkySunHaloNameID), sky.GetFloat(SkyMoonHaloNameID));
        }
    }
}
