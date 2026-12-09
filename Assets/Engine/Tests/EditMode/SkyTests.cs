using Engine.Scripts.Render;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>The sky's key blend (SkyPalette), its shader switches and the cloud map (VoxelClouds).</summary>
    public class SkyTests{
        private static readonly Color Day = Color.white, Dusk = Color.red, Night = Color.blue;

        [Test]
        public void Blend_IsDayAtNoonDuskAtTheHorizonNightAtMidnight(){
            Assert.AreEqual(Day, SkyPalette.Blend(Day, Dusk, Night, 1f));
            Assert.AreEqual(Day, SkyPalette.Blend(Day, Dusk, Night, SkyPalette.DayRise));
            Assert.AreEqual(Dusk, SkyPalette.Blend(Day, Dusk, Night, 0f));
            Assert.AreEqual(Night, SkyPalette.Blend(Day, Dusk, Night, -SkyPalette.NightFall));
            Assert.AreEqual(Night, SkyPalette.Blend(Day, Dusk, Night, -1f));
        }

        [Test]
        public void Blend_HasNoJumpAtTheHorizon(){
            Color above = SkyPalette.Blend(Day, Dusk, Night, 1e-4f);
            Color below = SkyPalette.Blend(Day, Dusk, Night, -1e-4f);
            Assert.Less(Vector4.Distance(above, below), 1e-3f);
        }

        [Test]
        public void Glow_IsStrongestAtTheHorizonAndGoneAtNoonAndMidnight(){
            Assert.AreEqual(1f, SkyPalette.GlowAmount(SkyPalette.GlowCentre), 1e-6f);
            Assert.Greater(SkyPalette.GlowAmount(0.1f), 0.5f, "low sun");
            Assert.AreEqual(0f, SkyPalette.GlowAmount(1f), 1e-6f, "noon");
            Assert.AreEqual(0f, SkyPalette.GlowAmount(-1f), 1e-6f, "midnight");
        }

        [Test]
        public void Stars_FadeInAfterSunset(){
            Assert.AreEqual(0f, SkyPalette.NightAmount(0.3f), 1e-6f, "day");
            Assert.AreEqual(1f, SkyPalette.NightAmount(-0.5f), 1e-6f, "night");
            float dusk = SkyPalette.NightAmount(-0.05f);
            Assert.That(dusk, Is.GreaterThan(0f).And.LessThan(1f), "dusk");
        }

        [Test]
        public void Evaluate_ReadsTheSkyMaterialKeys(){
            var sky = new Material(Shader.Find("Engine/VoxelSky"));
            try{
                SkyState noon = SkyPalette.Evaluate(sky, 1f);
                Assert.AreEqual(sky.GetColor("_HorizonColor"), noon.Horizon);
                Assert.AreEqual(sky.GetColor("_ZenithColor"), noon.Zenith);
                Assert.AreEqual(sky.GetColor("_CloudDayColor"), noon.Cloud);
                Assert.AreEqual(0f, noon.Glow, 1e-6f);
                SkyState midnight = SkyPalette.Evaluate(sky, -1f);
                Assert.AreEqual(sky.GetColor("_NightZenithColor"), midnight.Zenith);
                Assert.AreEqual(1f, midnight.Night, 1e-6f);
                SkyState sunset = SkyPalette.Evaluate(sky, 0f);
                Assert.AreEqual(sky.GetColor("_DuskHorizonColor"), sunset.Horizon);
                Assert.Greater(sunset.Glow, 0.5f);
                Assert.Greater(SkyPalette.Bodies(sky).x, 0f, "sun size");
            }
            finally{
                Object.DestroyImmediate(sky);
            }
        }

        [Test]
        public void SkyParams_HideBodiesAndStarsWithoutASun(){
            Assert.AreEqual(new Vector4(0.7f, 0.05f, 1f, 0f), VoxelLightingGlobals.SkyParams(0.7f, 0.05f, true));
            Assert.AreEqual(Vector4.zero, VoxelLightingGlobals.SkyParams(0.7f, 0.05f, false));
        }

        [Test]
        public void CloudCells_AreDeterministicAndCoverAFewTenthsOfTheSky(){
            byte[] a = VoxelClouds.CreateCells(VoxelClouds.MapSize, VoxelClouds.DefaultSeed);
            byte[] b = VoxelClouds.CreateCells(VoxelClouds.MapSize, VoxelClouds.DefaultSeed);
            CollectionAssert.AreEqual(a, b);
            int cloud = 0;
            foreach (byte cell in a){
                Assert.IsTrue(cell == 0 || cell == 255, "cells are cloud or clear");
                if (cell != 0) cloud++;
            }

            float share = cloud / (float)a.Length;
            TestContext.WriteLine($"cloud share {share:P1}");
            Assert.That(share, Is.InRange(0.1f, 0.45f));
        }

        [Test]
        public void CloudCells_TileAcrossTheEdges(){
            // A map that tiles has as many cloud/clear changes across its seam as across an inner line.
            int size = VoxelClouds.MapSize;
            byte[] cells = VoxelClouds.CreateCells(size, VoxelClouds.DefaultSeed);
            int Changes(int x0, int x1){
                int n = 0;
                for (int y = 0; y < size; y++)
                    if (cells[y * size + x0] != cells[y * size + x1]) n++;
                return n;
            }

            int seam = Changes(size - 1, 0);
            int inner = 0;
            for (int x = 0; x < size - 1; x++) inner = Mathf.Max(inner, Changes(x, x + 1));
            Assert.LessOrEqual(seam, inner, "seam no rougher than the roughest inner line");
        }

        [Test]
        public void CloudCells_RejectASizeThatCannotWrap(){
            Assert.Throws<System.ArgumentException>(() => VoxelClouds.CreateCells(100, 1u));
        }

        [Test]
        public void CloudMap_IsAPointFilteredRepeatingR8Texture(){
            Texture2D map = VoxelClouds.CreateMap(64, 3u);
            try{
                Assert.AreEqual(TextureFormat.R8, map.format);
                Assert.AreEqual(FilterMode.Point, map.filterMode);
                Assert.AreEqual(TextureWrapMode.Repeat, map.wrapMode);
                Assert.AreEqual(1, map.mipmapCount);
            }
            finally{
                Object.DestroyImmediate(map);
            }
        }
    }
}
