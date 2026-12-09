using Engine.Scripts.Settings;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     The light pattern that surface waves cast on faces under water (caustics), drawn by the solid and cut-out
    ///     voxel shaders on points with the caustics flag (PointBuilder.compute). The pattern is a tileable web of
    ///     bright lines, the edges of a Voronoi diagram; the shader drifts two copies of it over each other and keeps the
    ///     darker, so the lines break up and join as the water moves. It adds to the sky light at the face, so it fades
    ///     with depth and is gone in dark water and caves.
    /// </summary>
    public static class VoxelCaustics{
        /// <summary>Texels per side of the pattern texture.</summary>
        public const int Size = 256;

        /// <summary>Blocks covered by one tile of the pattern (CAUSTICS_PERIOD in VoxelShaderCommon.hlsl).</summary>
        public const float PeriodBlocks = 8f;

        /// <summary>Voronoi cells per side of the tile: one cell spans PeriodBlocks / Cells blocks.</summary>
        public const int Cells = 6;

        /// <summary>Width in texels over which a line fades from full to nothing, measured across the cell edge.</summary>
        public const float LineWidth = 14f;

        /// <summary>The shader keyword that compiles the caustics into the voxel shaders.</summary>
        public const string Keyword = "VOXEL_CAUSTICS";

        private const uint Seed = 0x5EA5EA1u;

        private static Texture2D _texture;

        /// <summary>
        ///     The pattern, <see cref="Size" /> × <see cref="Size" /> values 0–1 row by row: 1 on a cell edge, falling
        ///     to 0 at <see cref="LineWidth" /> (squared, so the lines have a bright core). The tile wraps in x and y.
        /// </summary>
        public static float[] Pattern(){
            // One jittered point per cell, kept away from the cell's border so no cell gets too small
            Unity.Mathematics.Random random = new(Seed);
            float cellSize = (float)Size / Cells;
            float2[] points = new float2[Cells * Cells];
            for (int cy = 0; cy < Cells; cy++)
            for (int cx = 0; cx < Cells; cx++)
                points[cy * Cells + cx] = (new float2(cx, cy) + 0.15f + 0.7f * random.NextFloat2()) * cellSize;

            float[] values = new float[Size * Size];
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++){
                float2 p = new(x + 0.5f, y + 0.5f);
                float first = float.MaxValue, second = float.MaxValue;
                foreach (float2 point in points){
                    // Nearest copy of the point on the wrapping tile
                    float2 d = math.abs(p - point);
                    d = math.min(d, Size - d);
                    float distance = math.length(d);
                    if (distance < first){
                        second = first;
                        first = distance;
                    }
                    else if (distance < second){
                        second = distance;
                    }
                }

                float line = math.saturate(1f - (second - first) / LineWidth);
                values[y * Size + x] = line * line;
            }

            return values;
        }

        /// <summary>The pattern as a single-channel texture that wraps, with mipmaps for the distance.</summary>
        public static Texture2D CreatePattern(){
            float[] values = Pattern();
            byte[] bytes = new byte[values.Length];
            for (int i = 0; i < values.Length; i++) bytes[i] = (byte)math.round(values[i] * 255f);

            Texture2D texture = new(Size, Size, TextureFormat.R8, true, true){
                name = "VoxelCausticsPattern",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.SetPixelData(bytes, 0);
            texture.Apply(true, true);
            return texture;
        }

        /// <summary>
        ///     Sets the shader keyword and globals from the renderer settings: off disables the keyword, so the shaders
        ///     skip the caustics entirely. The pattern texture is made on first use. <paramref name="draw" /> false switches
        ///     them off for this frame without touching the settings.
        /// </summary>
        public static void Apply(RendererSettings settings, bool draw = true){
            bool on = draw && settings.caustics && settings.causticsStrength > 0f;
            if (on && !_texture) _texture = CreatePattern();
            if (on) Shader.EnableKeyword(Keyword);
            else Shader.DisableKeyword(Keyword);
            if (_texture) Shader.SetGlobalTexture(VoxelCausticsTexNameID, _texture);
            Shader.SetGlobalVector(VoxelCausticsParamsNameID, Params(settings));
            Shader.SetGlobalVector(VoxelCausticsShapeNameID, Shape(settings));
        }

        /// <summary>
        ///     Shader form of the strength and fade: x = strength, y = side strength, z = sky level at or below which the
        ///     pattern is gone, w = 1 / (full − z), full the sky level from which it has its whole strength. Off gives a
        ///     strength of 0.
        /// </summary>
        public static Vector4 Params(RendererSettings settings){
            float cutoff = Mathf.Clamp(settings.causticsSkyCutoff, 0f, 14f);
            float strength = settings.caustics ? Mathf.Max(settings.causticsStrength, 0f) : 0f;
            float full = Mathf.Clamp(settings.causticsSkyFull, cutoff + 1f, 15f);
            return new Vector4(strength, Mathf.Clamp01(settings.causticsSideStrength), cutoff, 1f / (full - cutoff));
        }

        /// <summary>
        ///     Shader form of the look: x = brightness steps (0 smooth), y = 1 / x, z = drift speed, w = texels per
        ///     block the pattern snaps to (0 = none).
        /// </summary>
        public static Vector4 Shape(RendererSettings settings){
            int steps = Mathf.Max(settings.causticsSteps, 0);
            return new Vector4(steps, steps > 0 ? 1f / steps : 0f, Mathf.Max(settings.causticsSpeed, 0f),
                Mathf.Max(settings.causticsTexelsPerBlock, 0));
        }

        /// <summary>
        ///     Switches the caustics off and destroys the pattern texture (the renderer is destroyed); the next
        ///     <see cref="Apply" /> makes it again.
        /// </summary>
        public static void Release(){
            Shader.DisableKeyword(Keyword);
            if (_texture && Application.isPlaying) Object.Destroy(_texture);
            else if (_texture) Object.DestroyImmediate(_texture);
            _texture = null;
        }
    }
}
