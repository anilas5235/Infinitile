using Engine.Scripts.Render;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>The sky's key blend (SkyPalette), its shader switches and the cloud map (VoxelClouds).</summary>
    [Category(TestAreas.Engine)]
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
        public void CloudLevels_AreDeterministicAndCoverAFifthOfTheSky(){
            byte[] a = VoxelClouds.CreateLevels(VoxelClouds.MapSize, VoxelClouds.DefaultSeed);
            CollectionAssert.AreEqual(a, VoxelClouds.CreateLevels(VoxelClouds.MapSize, VoxelClouds.DefaultSeed));
            int cloud = 0, highest = 0;
            foreach (byte level in a){
                if (level != 0) cloud++;
                highest = Mathf.Max(highest, level);
            }

            float share = cloud / (float)a.Length;
            TestContext.WriteLine($"cloud share {share:P1}, highest {highest} steps");
            Assert.That(share, Is.InRange(0.15f, 0.3f));
            Assert.AreEqual(VoxelClouds.MaxLevel, highest, "the shader's layer is as high as the highest dome");
        }

        [Test]
        public void CloudLevels_AreSingleCloudsWithDomes(){
            int size = VoxelClouds.MapSize;
            byte[] levels = VoxelClouds.CreateLevels(size, VoxelClouds.DefaultSeed);
            var cloud = new bool[levels.Length];
            for (int i = 0; i < cloud.Length; i++) cloud[i] = levels[i] != 0;
            var pieces = VoxelClouds.Pieces(cloud, true, size);
            long rimSum = 0, innerSum = 0;
            int rim = 0, inner = 0;
            foreach (var piece in pieces){
                Assert.That(piece.Count, Is.InRange(VoxelClouds.SmallestCloud, VoxelClouds.LargestCloud));
                foreach (int i in piece){
                    int x = i % size, y = i / size, w = size - 1;
                    bool atRim = !cloud[y * size + ((x + 1) & w)] || !cloud[y * size + ((x - 1) & w)] ||
                                 !cloud[((y + 1) & w) * size + x] || !cloud[((y - 1) & w) * size + x];
                    if (atRim){ rimSum += levels[i]; rim++; }
                    else{ innerSum += levels[i]; inner++; }
                }
            }

            float rimMean = rimSum / (float)rim, innerMean = innerSum / (float)inner;
            TestContext.WriteLine($"{pieces.Count} clouds, {(rim + inner) / (float)pieces.Count:F0} cells each, " +
                                  $"rim {rimMean:F1} steps, inside {innerMean:F1}");
            Assert.Greater(innerMean, rimMean + 1f, "the middle stands over the rim");
        }

        [Test]
        public void ClearDistance_NamesTheNearestCloud(){
            int size = VoxelClouds.MapSize, w = size - 1;
            byte[] levels = VoxelClouds.CreateLevels(size, VoxelClouds.DefaultSeed);
            byte[] red = VoxelClouds.WithClearDistance(levels, size);
            long sum = 0;
            int clear = 0;
            for (int i = 0; i < red.Length; i++){
                if (levels[i] != 0){
                    Assert.AreEqual(levels[i], red[i], "a cloud keeps its steps");
                    continue;
                }

                int x = i % size, y = i / size, distance = red[i] - VoxelClouds.MaxLevel;
                Assert.Greater(distance, 0);
                sum += distance;
                clear++;
                bool reached = false;
                for (int dy = -distance; dy <= distance; dy++)
                for (int dx = -distance; dx <= distance; dx++){
                    if (levels[((y + dy) & w) * size + ((x + dx) & w)] == 0) continue;
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) < distance) Assert.Fail($"a cloud nearer than {distance} at {x}, {y}");
                    reached = true;
                }

                if (!reached) Assert.Fail($"no cloud {distance} away at {x}, {y}");
            }

            TestContext.WriteLine($"clear cells are {sum / (float)clear:F1} cells from a cloud");
            CollectionAssert.AreEqual(new byte[64 * 64], VoxelClouds.WithClearDistance(new byte[64 * 64], 64), "no cloud at all");
        }

        [Test]
        public void CloudVeil_IsAFewConnectedFields(){
            int size = VoxelClouds.MapSize;
            bool[] veil = VoxelClouds.CreateVeil(size, VoxelClouds.DefaultSeed);
            int cells = 0;
            foreach (var field in VoxelClouds.Pieces(veil, true, size)){
                Assert.GreaterOrEqual(field.Count, VoxelClouds.SmallestVeil);
                cells += field.Count;
            }

            foreach (var hole in VoxelClouds.Pieces(veil, false, size))
                Assert.GreaterOrEqual(hole.Count, VoxelClouds.SmallestVeilHole);
            float share = cells / (float)veil.Length;
            TestContext.WriteLine($"veil share {share:P1}");
            Assert.That(share, Is.InRange(0.1f, 0.35f));
        }

        [Test]
        public void CloudMap_TilesAcrossTheEdges(){
            // A map that tiles has as many cloud/clear changes across its seam as across an inner line.
            int size = VoxelClouds.MapSize;
            byte[] levels = VoxelClouds.CreateLevels(size, VoxelClouds.DefaultSeed);
            bool[] veil = VoxelClouds.CreateVeil(size, VoxelClouds.DefaultSeed);
            AssertTiles(i => levels[i] != 0, "clouds");
            AssertTiles(i => veil[i], "veil");

            void AssertTiles(System.Func<int, bool> cell, string layer){
                int Changes(int from, int to, bool columns){
                    int n = 0;
                    for (int k = 0; k < size; k++)
                        if (cell(columns ? k * size + from : from * size + k) !=
                            cell(columns ? k * size + to : to * size + k))
                            n++;
                    return n;
                }

                foreach (bool columns in new[]{ true, false }){
                    int inner = 0;
                    for (int k = 0; k < size - 1; k++) inner = Mathf.Max(inner, Changes(k, k + 1, columns));
                    Assert.LessOrEqual(Changes(size - 1, 0, columns), inner,
                        $"{layer}: seam no rougher than the roughest inner line");
                }
            }
        }

        [Test]
        public void CloudMap_RejectsASizeThatCannotWrap(){
            Assert.Throws<System.ArgumentException>(() => VoxelClouds.CreateLevels(100, 1u));
            Assert.Throws<System.ArgumentException>(() => VoxelClouds.CreateVeil(32, 1u));
        }

        [Test]
        public void CloudMap_IsAPointFilteredRepeatingTexture(){
            Texture2D map = VoxelClouds.CreateMap(64, 3u);
            try{
                Assert.AreEqual(TextureFormat.RG16, map.format);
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
