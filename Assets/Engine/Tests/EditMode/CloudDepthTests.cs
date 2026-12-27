using Engine.Scripts.Render;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The depth the cloud pass writes: a transparent surface behind a cloud is hidden, one in front of it is drawn,
    ///     also with the camera inside the cloud; the veil hides nothing; and neither the jumps over clear sky nor
    ///     ending the walk at the terrain change a picture. Renders the shipped pass with a magenta quad in the
    ///     transparent queue straight ahead and reads the middle pixel.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class CloudDepthTests{
        private const int Size = 32;

        // the clouds of the test's material: underside at 300, 4 blocks a step; the veil at 400
        private const float Bottom = 300f;
        private const float Step = 4f;
        private const float VeilHeight = 400f;

        private GameObject _root;
        private Camera _camera;
        private Transform _quad;
        private Material _quadMaterial, _cloudMaterial;
        private VoxelClouds _clouds;
        private RenderTexture _target;
        private Texture2D _pixels, _map;
        private Vector4 _oldColor;

        [SetUp]
        public void SetUp(){
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("needs a graphics device");
            Assert.IsNotNull(UniversalRenderPipeline.asset, "URP is the active pipeline");

            _root = new GameObject("CloudDepthTests"){ hideFlags = HideFlags.HideAndDontSave };
            _camera = _root.AddComponent<Camera>();
            _camera.enabled = false;
            _camera.nearClipPlane = 0.3f;
            _camera.farClipPlane = 1500f;
            _camera.cullingMask = 1; // the clouds and the quad are on layer 0
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.green;
            _target = new RenderTexture(Size, Size, 24);
            _camera.targetTexture = _target;
            _pixels = new Texture2D(Size, Size, TextureFormat.RGBA32, false);

            _quadMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit")){
                renderQueue = (int)RenderQueue.Transparent
            };
            _quadMaterial.SetColor("_BaseColor", Color.magenta);
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.hideFlags = HideFlags.HideAndDontSave;
            _quad = quad.transform;
            _quad.SetParent(_root.transform, false);
            quad.GetComponent<MeshRenderer>().sharedMaterial = _quadMaterial;

            _cloudMaterial = new Material(Shader.Find("Engine/VoxelClouds"));
            _cloudMaterial.SetFloat("_Height", Bottom);
            _cloudMaterial.SetFloat("_Step", Step);
            _cloudMaterial.SetFloat("_VeilHeight", VeilHeight);
            _oldColor = Shader.GetGlobalVector("_VoxelCloudColor");
            Shader.SetGlobalVector("_VoxelCloudColor", Vector4.one);
            _clouds = new VoxelClouds(_cloudMaterial);
        }

        [TearDown]
        public void TearDown(){
            _clouds?.Dispose();
            _clouds = null;
            Shader.SetGlobalVector("_VoxelCloudColor", _oldColor);
            if (_camera != null) _camera.targetTexture = null;
            foreach (Object o in new Object[]{ _root, _target, _pixels, _map, _quadMaterial, _cloudMaterial })
                if (o != null) Object.DestroyImmediate(o);
        }

        /// <summary>A map with the same steps (0 = clear) and veil in every cell.</summary>
        private void FillClouds(int steps, bool veil = false){
            if (_map != null) Object.DestroyImmediate(_map);
            _map = new Texture2D(4, 4, TextureFormat.RG16, false, true);
            var texels = new byte[32];
            for (int i = 0; i < 16; i++){
                texels[2 * i] = (byte)steps;
                texels[2 * i + 1] = veil ? (byte)255 : (byte)0;
            }

            _map.SetPixelData(texels, 0);
            _map.Apply(false);
            Shader.SetGlobalTexture("_VoxelCloudMap", _map);
        }

        private void PlaceQuad(float distance){
            _quad.localPosition = new Vector3(0f, 0f, distance);
            _quad.localScale = new Vector3(distance, distance, 1f);
        }

        /// <summary>True when the middle pixel shows the quad.</summary>
        private bool SeesQuad(Vector3 eye, float yaw, float pitch){
            Color c = MiddlePixel(eye, yaw, pitch);
            return c.r - c.g > 0.3f && c.b - c.g > 0.3f;
        }

        private Color MiddlePixel(Vector3 eye, float yaw, float pitch){
            _root.transform.SetPositionAndRotation(eye, Quaternion.Euler(pitch, yaw, 0f));
            _clouds.Draw(_camera);
            _camera.Render();
            RenderTexture old = RenderTexture.active;
            RenderTexture.active = _target;
            _pixels.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            RenderTexture.active = old;
            return _pixels.GetPixel(Size / 2, Size / 2);
        }

        [Test]
        public void InsideACloud_NoTransparentBehindShinesThrough(){
            PlaceQuad(100f);
            var inside = new Vector3(3574.6f, Bottom + 0.5f * Step, -2200.5f);
            FillClouds(0);
            Assert.IsTrue(SeesQuad(inside, 180f, 30f), "the quad shows without clouds");

            // whether the rounding tips to the wrong side changes with every pose, so many poses
            FillClouds(1);
            var random = new System.Random(7);
            float Range(float a, float b) => a + (b - a) * (float)random.NextDouble();
            const int poses = 60;
            int through = 0;
            for (int i = 0; i < poses; i++){
                Vector3 eye = inside + new Vector3(Range(-50f, 50f), Range(-1.9f, 1.9f), Range(-50f, 50f));
                if (SeesQuad(eye, Range(0f, 360f), Range(-80f, 80f))) through++;
            }

            Assert.AreEqual(0, through, $"of {poses} poses inside the cloud show the surface behind it");
        }

        [TestCase(200f, -60f, 50f, true, TestName = "FromBelow_ASurfaceInFrontIsDrawn")]
        [TestCase(200f, -60f, 300f, false, TestName = "FromBelow_ASurfaceBehindIsHidden")]
        [TestCase(400f, 60f, 50f, true, TestName = "FromAbove_ASurfaceInFrontIsDrawn")]
        [TestCase(400f, 60f, 300f, false, TestName = "FromAbove_ASurfaceBehindIsHidden")]
        public void OutsideTheLayer_TheCloudSortsByItsDepth(float y, float pitch, float distance, bool seen){
            PlaceQuad(distance);
            FillClouds(1);
            Assert.AreEqual(seen, SeesQuad(new Vector3(3574.6f, y, -2200.5f), 35f, pitch));
        }

        [TestCase(1)]
        [TestCase(3)]
        [TestCase(VoxelClouds.MaxLevel)]
        public void ACloudIsAsHighAsItsSteps_OnAFlatUnderside(int steps){
            FillClouds(steps);
            // straight down onto the top, straight up onto the underside, the surface just before and just behind it
            const float distance = 20f;
            var over = new Vector3(3574.6f, Bottom + steps * Step + distance, -2200.5f);
            var under = new Vector3(3574.6f, Bottom - distance, -2200.5f);
            PlaceQuad(distance - 1f);
            Assert.IsTrue(SeesQuad(over, 0f, 90f), "before the top");
            Assert.IsTrue(SeesQuad(under, 0f, -90f), "before the underside");
            PlaceQuad(distance + 1f);
            Assert.IsFalse(SeesQuad(over, 0f, 90f), "behind the top");
            Assert.IsFalse(SeesQuad(under, 0f, -90f), "behind the underside");
        }

        [Test]
        public void JumpingOverClearSky_ChangesNoPicture(){
            _quad.gameObject.SetActive(false);
            _cloudMaterial.SetFloat("_Speed", 0f);
            _cloudMaterial.SetFloat("_VeilSpeed", 0f);
            int size = VoxelClouds.MapSize;
            byte[] levels = VoxelClouds.CreateLevels(size, VoxelClouds.DefaultSeed);
            var veil = new bool[levels.Length];
            Texture2D cellByCell = VoxelClouds.CreateMap(levels, veil, size);
            Texture2D jumping = VoxelClouds.CreateMap(VoxelClouds.WithClearDistance(levels, size), veil, size);
            const int edge = 256;
            var target = new RenderTexture(edge, edge, 24);
            var pixels = new Texture2D(edge, edge, TextureFormat.RGBA32, false);
            _camera.targetTexture = target;
            try{
                var random = new System.Random(11);
                float Range(float a, float b) => a + (b - a) * (float)random.NextDouble();
                int different = 0, cloudy = 0, total = 0;
                for (int pose = 0; pose < 24; pose++){
                    // a third each from below, at the height of the clouds and from above, on both sides of the origin
                    float y = pose % 3 == 0 ? 200f : pose % 3 == 1 ? Range(Bottom, Bottom + 28f) : 380f;
                    float pitch = pose % 3 == 0 ? Range(-60f, -5f) : pose % 3 == 1 ? Range(-20f, 20f) : Range(5f, 60f);
                    _root.transform.SetPositionAndRotation(new Vector3(Range(-4000f, 4000f), y, Range(-4000f, 4000f)),
                        Quaternion.Euler(pitch, pose < 4 ? pose * 90f : Range(0f, 360f), 0f));
                    // every other pose with the clouds drifted some cells away. The drift follows the clock, so it is a
                    // little further in each picture; a pixel that changes by that alone does not count.
                    bool drifts = pose % 2 == 1;
                    _cloudMaterial.SetFloat("_Speed", drifts ? 40f / Time.realtimeSinceStartup : 0f);
                    Color32[] expected = Picture(cellByCell), actual = Picture(jumping);
                    Color32[] later = drifts ? Picture(cellByCell) : expected;
                    for (int i = 0; i < expected.Length; i++){
                        if (Mathf.Abs(expected[i].r - later[i].r) > 0) continue;
                        total++;
                        if (expected[i].r > 20) cloudy++;
                        if (Mathf.Abs(expected[i].r - actual[i].r) > 1 || Mathf.Abs(expected[i].g - actual[i].g) > 1 ||
                            Mathf.Abs(expected[i].b - actual[i].b) > 1)
                            different++;
                    }
                }

                TestContext.WriteLine($"{different} of {total} pixels differ, {cloudy / (float)total:P0} show a cloud");
                Assert.Greater(total, 24 * edge * edge * 0.99f, "the drift hardly moves between two pictures");
                Assert.Greater(cloudy, total / 20, "the poses see clouds");
                Assert.LessOrEqual(different, total / 50000, "only rounding at the edge of a cell");
            }
            finally{
                _camera.targetTexture = _target;
                foreach (Object o in new Object[]{ target, pixels, cellByCell, jumping }) Object.DestroyImmediate(o);
            }

            Color32[] Picture(Texture2D map){
                Shader.SetGlobalTexture("_VoxelCloudMap", map);
                _clouds.Draw(_camera);
                _camera.Render();
                RenderTexture old = RenderTexture.active;
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, edge, edge), 0, 0);
                RenderTexture.active = old;
                return pixels.GetPixels32();
            }
        }

        [Test]
        public void EndingTheWalkAtTheTerrain_ChangesNoPicture(){
            // Terrain without horizon fog ends the walk through the clouds; the least bit of fog lets it go on to the
            // end and changes a pixel by far less than one step of its colour. So the two pictures must be the same.
            _cloudMaterial.SetFloat("_Speed", 0f);
            _cloudMaterial.SetFloat("_VeilSpeed", 0f);
            Texture2D map = VoxelClouds.CreateMap(VoxelClouds.MapSize, VoxelClouds.DefaultSeed);
            Shader.SetGlobalTexture("_VoxelCloudMap", map);
            var clear = new Texture2D(4, 4, TextureFormat.RG16, false, true);
            clear.SetPixelData(new byte[32], 0);
            clear.Apply(false);
            PlaceQuad(250f);
            _quad.localScale = new Vector3(60f, 60f, 1f);
            var terrain = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            terrain.SetColor("_BaseColor", Color.blue);
            var boxes = new Transform[40];
            for (int i = 0; i < boxes.Length; i++){
                GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                box.hideFlags = HideFlags.HideAndDontSave;
                box.GetComponent<MeshRenderer>().sharedMaterial = terrain;
                boxes[i] = box.transform;
            }

            const int edge = 256;
            var target = new RenderTexture(edge, edge, 24);
            var pixels = new Texture2D(edge, edge, TextureFormat.RGBA32, false);
            Vector4 oldFog = Shader.GetGlobalVector("_VoxelFogParams"), oldCurve = Shader.GetGlobalVector("_VoxelFogCurve");
            _camera.targetTexture = target;
            try{
                var random = new System.Random(5);
                float Range(float a, float b) => a + (b - a) * (float)random.NextDouble();
                int different = 0, before = 0, blue = 0, total = 0;
                for (int pose = 0; pose < 24; pose++){
                    // from below, inside the layer and from above, among boxes that stand before, in and behind the clouds
                    float y = pose % 3 == 0 ? 200f : pose % 3 == 1 ? Range(Bottom, Bottom + 28f) : 380f;
                    float pitch = pose % 3 == 0 ? Range(-60f, -5f) : pose % 3 == 1 ? Range(-20f, 20f) : Range(5f, 60f);
                    var eye = new Vector3(Range(-4000f, 4000f), y, Range(-4000f, 4000f));
                    _root.transform.SetPositionAndRotation(eye, Quaternion.Euler(pitch, Range(0f, 360f), 0f));
                    foreach (Transform box in boxes){
                        float distance = Range(20f, 900f);
                        box.position = eye + _root.transform.rotation *
                            new Vector3(Range(-0.6f, 0.6f) * distance, Range(-0.6f, 0.6f) * distance, distance);
                        box.localScale = Vector3.one * (0.12f * distance);
                    }

                    Color32[] cut = Picture(false), whole = Picture(true);
                    Shader.SetGlobalTexture("_VoxelCloudMap", clear);
                    Color32[] bare = Picture(false);
                    Shader.SetGlobalTexture("_VoxelCloudMap", map);
                    for (int i = 0; i < cut.Length; i++){
                        total++;
                        if (bare[i].b > 200 && bare[i].r < 20){
                            if (whole[i].r > 20) before++;
                            else blue++;
                        }

                        if (Mathf.Abs(cut[i].r - whole[i].r) > 1 || Mathf.Abs(cut[i].g - whole[i].g) > 1 ||
                            Mathf.Abs(cut[i].b - whole[i].b) > 1)
                            different++;
                    }
                }

                TestContext.WriteLine($"{different} of {total} pixels differ, {before / (float)total:P1} show a cloud " +
                                      $"in front of a box, {blue / (float)total:P1} a bare box");
                Assert.Greater(before, total / 50, "the poses see clouds in front of boxes, where a walk cut too short shows");
                Assert.Greater(blue, total / 20, "and boxes no cloud covers");
                Assert.AreEqual(0, different);
            }
            finally{
                _camera.targetTexture = _target;
                Shader.SetGlobalVector("_VoxelFogParams", oldFog);
                Shader.SetGlobalVector("_VoxelFogCurve", oldCurve);
                foreach (Transform box in boxes) Object.DestroyImmediate(box.gameObject);
                foreach (Object o in new Object[]{ target, pixels, map, clear, terrain }) Object.DestroyImmediate(o);
            }

            Color32[] Picture(bool wholeWalk){
                // an amount of about 1e-5 at every distance, or none
                Shader.SetGlobalVector("_VoxelFogParams", new Vector4(-1000f, 1e-8f, wholeWalk ? 1f : 0f, 1f));
                Shader.SetGlobalVector("_VoxelFogCurve", VoxelLightingGlobals.FogCurve(1f));
                _clouds.Draw(_camera);
                _camera.Render();
                RenderTexture old = RenderTexture.active;
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, edge, edge), 0, 0);
                RenderTexture.active = old;
                return pixels.GetPixels32();
            }
        }

        [Test]
        public void BehindFoggedTerrain_ACloudStillShows(){
            // horizon fog lets what lies behind the terrain through, so there the walk goes on past it
            _quadMaterial.renderQueue = (int)RenderQueue.Geometry;
            _quadMaterial.SetColor("_BaseColor", Color.blue);
            PlaceQuad(50f);
            FillClouds(1);
            var ground = new Vector3(3574.6f, 200f, -2200.5f); // the cloud stands about 100 blocks up, behind the quad
            Vector4 oldFog = Shader.GetGlobalVector("_VoxelFogParams"), oldCurve = Shader.GetGlobalVector("_VoxelFogCurve");
            try{
                Color bare = Fogged(0f), half = Fogged(0.5f), full = Fogged(1f);
                Assert.Less(bare.r, 0.05f, "without fog the terrain hides the cloud");
                Assert.Greater(bare.b, 0.9f, "and shows itself");
                Assert.Greater(half.r, bare.r + 0.1f, "half fogged it lets some of the cloud through");
                Assert.Greater(full.r, half.r + 0.1f, "and fogged out all of it");
            }
            finally{
                Shader.SetGlobalVector("_VoxelFogParams", oldFog);
                Shader.SetGlobalVector("_VoxelFogCurve", oldCurve);
            }

            Color Fogged(float strength){
                Shader.SetGlobalVector("_VoxelFogParams", new Vector4(-1000f, 1f, strength, 1f));
                Shader.SetGlobalVector("_VoxelFogCurve", VoxelLightingGlobals.FogCurve(1f));
                return MiddlePixel(ground, 0f, -80f);
            }
        }

        [Test]
        public void HigherStepsAreLighter_AndTheUndersideHasOneShade(){
            _quad.gameObject.SetActive(false);
            _cloudMaterial.SetFloat("_Alpha", 1f);
            _cloudMaterial.SetFloat("_Light", 1f);
            var over = new Vector3(3574.6f, Bottom + 100f, -2200.5f);
            var under = new Vector3(3574.6f, Bottom - 100f, -2200.5f);
            FillClouds(1);
            float lowTop = MiddlePixel(over, 0f, 90f).g, lowBottom = MiddlePixel(under, 0f, -90f).g;
            FillClouds(VoxelClouds.MaxLevel);
            float highTop = MiddlePixel(over, 0f, 90f).g, highBottom = MiddlePixel(under, 0f, -90f).g;
            Assert.Greater(highTop, lowTop + 0.03f, "the top of the highest step");
            Assert.Greater(lowTop, lowBottom + 0.03f, "the underside is darker than every top");
            Assert.AreEqual(lowBottom, highBottom, 0.005f, "no pattern of the cells on the underside");
        }

        [Test]
        public void ACloudIsThinnerFromInside(){
            _quad.gameObject.SetActive(false);
            _cloudMaterial.SetFloat("_Alpha", 1f);
            _cloudMaterial.SetFloat("_InsideAlpha", 0.5f);
            _cloudMaterial.SetColor("_ShadeTint", Color.white);
            FillClouds(1);
            Color outside = MiddlePixel(new Vector3(3574.6f, 200f, -2200.5f), 0f, -80f);
            Color inside = MiddlePixel(new Vector3(3574.6f, Bottom + 0.5f * Step, -2200.5f), 0f, -80f);
            Assert.Less(outside.g - outside.r, 0.02f, "nothing of the green sky from outside");
            Assert.Greater(inside.g - inside.r, 0.1f, "some of it from inside");
        }

        [Test]
        public void InsideACloud_TheShadeFollowsTheHeightAndNotTheCell(){
            _quad.gameObject.SetActive(false);
            _cloudMaterial.SetFloat("_Speed", 0f);
            Color Inside(int steps, float height){
                FillClouds(steps);
                return MiddlePixel(new Vector3(3574.6f, Bottom + height, -2200.5f), 0f, 0f);
            }

            float low = Inside(2, 0.5f * Step).r;
            Assert.AreEqual(low, Inside(VoxelClouds.MaxLevel, 0.5f * Step).r, 0.005f, "from a low cell into a high one");
            Assert.Greater(Inside(VoxelClouds.MaxLevel, (VoxelClouds.MaxLevel - 0.5f) * Step).r, low + 0.03f,
                "lighter towards the top");
        }

        [Test]
        public void TheVeil_IsSeenThroughButNotThroughACloud(){
            var ground = new Vector3(3574.6f, 200f, -2200.5f);
            _quad.gameObject.SetActive(false);
            FillClouds(0);
            Color sky = MiddlePixel(ground, 0f, -80f);
            FillClouds(0, true);
            Color veil = MiddlePixel(ground, 0f, -80f);
            Assert.Greater(veil.r, sky.r + 0.05f, "the veil shows on the sky");
            Assert.Less(veil.r, 0.7f, "and is thin");
            FillClouds(1);
            Color cloud = MiddlePixel(ground, 0f, -80f);
            FillClouds(1, true);
            Color both = MiddlePixel(ground, 0f, -80f);
            Assert.AreEqual(cloud.r, both.r, 0.01f, "a cloud hides the veil behind it");

            _quad.gameObject.SetActive(true);
            FillClouds(0, true);
            PlaceQuad(300f); // above the veil
            Assert.IsTrue(SeesQuad(ground, 0f, -80f), "the veil hides no surface behind it");
        }
    }
}
