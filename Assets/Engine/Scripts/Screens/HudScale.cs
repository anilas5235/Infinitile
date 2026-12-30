using UnityEngine;

namespace Engine.Scripts.Screens{
    /// <summary>
    ///     How large the HUD, the menus and their text are. The interface is laid out for 1920 x 1080 and grows with the
    ///     screen; the player's step multiplies that. A step above 1 grows only as far as the largest window, the
    ///     inventory, still fits.
    /// </summary>
    public static class HudScale{
        /// <summary>The steps the menu offers.</summary>
        public static readonly (string Label, float Scale)[] Steps ={ ("Small", 0.8f), ("Normal", 1f), ("Large", 1.25f) };

        public const int Normal = 1;

        /// <summary>What the interface is laid out for, half by width and half by height.</summary>
        private static readonly Vector2 Reference = new(1920f, 1080f);

        /// <summary>The room the inventory in its tight form and the hotbar below it need.</summary>
        private static readonly Vector2 Needed = new(1500f, 864f);

        /// <summary>The scale for a step on a screen of this size in pixels; exactly 1 for the normal step.</summary>
        public static float For(int step, Vector2 screen){
            float scale = Steps[Mathf.Clamp(step, 0, Steps.Length - 1)].Scale;
            if (scale <= 1f || screen.x <= 0f || screen.y <= 0f) return scale;
            float grown = Mathf.Sqrt(screen.x / Reference.x * (screen.y / Reference.y));
            float fits = Mathf.Min(screen.x / grown / Needed.x, screen.y / grown / Needed.y);
            return Mathf.Clamp(fits, 1f, scale);
        }
    }
}
