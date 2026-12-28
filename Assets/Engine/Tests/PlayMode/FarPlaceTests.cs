using System.Collections;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.Shots;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    /// <summary>The world far from its origin: it has no edge, so it has to be built and drawn there as anywhere else.</summary>
    public class FarPlaceTests{
        private const int Width = 320, Height = 180;

        [UnityTearDown]
        public IEnumerator TearDown(){
            yield return PlayModeFixtures.ReloadWorldWithDrawDistance(PlayModeFixtures.BaselineDrawDistance);
        }

        /// <summary>
        ///     Looks straight down from high above the ground, once near the origin and at two places far out, and takes the
        ///     picture with and without the blocks: with them most of it is different.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator BlocksAreDrawn_HoweverFarFromTheOrigin(){
            yield return PlayModeFixtures.LoadGameScene();
            ICommandView view = null;
            float deadline = Time.realtimeSinceStartup + 120f;
            while (view is not{ Released: true } && Time.realtimeSinceStartup < deadline){
                yield return null;
                view = CommandConsole.Active?.Context.Get<ICommandView>();
            }

            Assert.IsNotNull(view);
            Assert.IsTrue(CommandConsole.Active.Context.Get<ICommandMovement>().TrySetMode("spectator"));

            RenderTexture target = new(Width, Height, 24);
            Texture2D picture = new(Width, Height, TextureFormat.RGB24, false);
            try{
                foreach (Vector2Int place in new Vector2Int[]{ new(200, 200), new(60_000, 0), new(-150_000, 220_000) }){
                    Vector3 eye = new(place.x + 0.5f, 290f, place.y + 0.5f);
                    view.SetView(eye, 0f, 85f);
                    yield return WaitUntilBuilt(new int3(place.x, 0, place.y));
                    byte[] with = Picture(view.Camera, target, picture);
                    byte[] without;
                    int[] skipped = VoxelWorldRenderer.Instance.DiagnosticSkipMaterials;
                    try{
                        for (int layer = 0; layer < skipped.Length; layer++) skipped[layer] = ~0;
                        without = Picture(view.Camera, target, picture);
                    }
                    finally{
                        for (int layer = 0; layer < skipped.Length; layer++) skipped[layer] = 0;
                    }

                    int different = 0;
                    for (int p = 0; p < Width * Height; p++)
                        if (math.abs(with[3 * p] - without[3 * p]) + math.abs(with[3 * p + 1] - without[3 * p + 1]) +
                            math.abs(with[3 * p + 2] - without[3 * p + 2]) > 12)
                            different++;
                    TestContext.WriteLine($"{place}: blocks on {100f * different / (Width * Height):F0} % of the picture");
                    Assert.Greater(different, Width * Height / 2, $"blocks are drawn at {place}");
                }
            }
            finally{
                Object.Destroy(target);
                Object.Destroy(picture);
            }
        }

        private static byte[] Picture(Camera camera, RenderTexture target, Texture2D picture){
            ShotRunner.Render(camera, target, picture, camera.fieldOfView);
            return picture.GetRawTextureData();
        }

        private static IEnumerator WaitUntilBuilt(int3 column){
            float deadline = Time.realtimeSinceStartup + 120f;
            int quiet = 0;
            while (quiet < 20 && Time.realtimeSinceStartup < deadline){
                yield return null;
                quiet = VoxelWorld.Instance.PipelineIdle && VoxelWorld.Instance.IsChunkLoaded(column) ? quiet + 1 : 0;
            }

            Assert.AreEqual(20, quiet, $"the world is built at {column}");
        }
    }
}
