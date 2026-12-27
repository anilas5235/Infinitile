using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Render;
using Engine.Scripts.Settings;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The caustics on faces under water (<see cref="VoxelCaustics" />): the pattern tile, its shader constants
    ///     and the switch. Which points carry the caustics flag is in <see cref="PointBuildTests" />.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class CausticsTests{
        private const string ShaderCommonPath = "Assets/Engine/Shaders/Urp/Shaders/VoxelShaderCommon.hlsl";

        [TearDown]
        public void TearDown(){
            VoxelCaustics.Release();
        }

        /// <summary>
        ///     The tile is the same every time, holds values 0–1, wraps without a seam (the step across the tile's
        ///     edge is no larger than the steps inside it) and draws thin lines: a small share of it is bright.
        /// </summary>
        [Test]
        public void Pattern_IsAThinWebThatWraps(){
            float[] pattern = VoxelCaustics.Pattern();
            const int size = VoxelCaustics.Size;
            Assert.AreEqual(size * size, pattern.Length);
            CollectionAssert.AreEqual(pattern, VoxelCaustics.Pattern(), "deterministic");
            Assert.IsTrue(pattern.All(v => v >= 0f && v <= 1f), "values 0-1");

            float inner = 0f, seam = 0f;
            for (int i = 0; i < size; i++){
                for (int j = 1; j < size; j++){
                    inner = Mathf.Max(inner, Mathf.Abs(pattern[i * size + j] - pattern[i * size + j - 1]));
                    inner = Mathf.Max(inner, Mathf.Abs(pattern[j * size + i] - pattern[(j - 1) * size + i]));
                }

                seam = Mathf.Max(seam, Mathf.Abs(pattern[i * size] - pattern[i * size + size - 1]));
                seam = Mathf.Max(seam, Mathf.Abs(pattern[i] - pattern[(size - 1) * size + i]));
            }

            Assert.LessOrEqual(seam, inner + 1e-4f, "no seam where the tile wraps");

            float bright = pattern.Count(v => v > 0.5f) / (float)pattern.Length;
            Assert.That(bright, Is.InRange(0.05f, 0.3f), "share of bright texels");
            Assert.Greater(pattern.Max(), 0.95f, "the lines reach full brightness");
            Assert.Less(pattern.Count(v => v > 0f) / (float)pattern.Length, 0.8f, "dark space between the lines");
        }

        /// <summary>The texture holds the pattern and wraps, with mipmaps for the distance.</summary>
        [Test]
        public void CreatePattern_WrapsWithMipmaps(){
            Texture2D texture = VoxelCaustics.CreatePattern();
            try{
                Assert.AreEqual(VoxelCaustics.Size, texture.width);
                Assert.AreEqual(TextureWrapMode.Repeat, texture.wrapMode);
                Assert.Greater(texture.mipmapCount, 1);
                Assert.AreEqual(TextureFormat.R8, texture.format);
            }
            finally{
                Object.DestroyImmediate(texture);
            }
        }

        /// <summary>The shader's tile size matches the C# side.</summary>
        [Test]
        public void ShaderPeriod_MatchesTheTile(){
            string source = File.ReadAllText(ShaderCommonPath);
            Match period = Regex.Match(source, @"static const float CAUSTICS_PERIOD = ([0-9.]+)f;");
            Assert.IsTrue(period.Success, "CAUSTICS_PERIOD in VoxelShaderCommon.hlsl");
            Assert.AreEqual(VoxelCaustics.PeriodBlocks, float.Parse(period.Groups[1].Value, CultureInfo.InvariantCulture));
        }

        /// <summary>
        ///     The renderer setting switches the shader keyword: on with a strength, off when unticked or at strength
        ///     0. The fade reaches from the cut-off to full sky light.
        /// </summary>
        [Test]
        public void Apply_SwitchesTheKeyword(){
            RendererSettings settings = new();
            Assert.IsTrue(settings.caustics, "on by default");

            VoxelCaustics.Apply(settings);
            Assert.IsTrue(Shader.IsKeywordEnabled(VoxelCaustics.Keyword), "on");

            settings.causticsStrength = 0f;
            VoxelCaustics.Apply(settings);
            Assert.IsFalse(Shader.IsKeywordEnabled(VoxelCaustics.Keyword), "strength 0");

            settings.causticsStrength = 0.6f;
            settings.caustics = false;
            VoxelCaustics.Apply(settings);
            Assert.IsFalse(Shader.IsKeywordEnabled(VoxelCaustics.Keyword), "off");
            Assert.AreEqual(0f, VoxelCaustics.Params(settings).x, "no strength when off");

            settings.caustics = true;
            settings.causticsSkyCutoff = 5f;
            settings.causticsSkyFull = 11f;
            Vector4 p = VoxelCaustics.Params(settings);
            Assert.AreEqual(5f, p.z);
            Assert.AreEqual(1f, (11f - p.z) * p.w, 1e-6f, "full at sky 11");
            settings.causticsSkyFull = 3f;
            Assert.AreEqual(1f, VoxelCaustics.Params(settings).w, 1e-6f, "full stays above the cut-off");

            VoxelCaustics.Release();
            Assert.IsFalse(Shader.IsKeywordEnabled(VoxelCaustics.Keyword), "off after release");
        }
    }
}
