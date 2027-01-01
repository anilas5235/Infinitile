using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.Shots;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The smoke over the deep sea's chimneys in the running game, on chimneys built in a pool high over the ground: that
    ///     it follows edits, stays in its limits, and that nothing is drawn or allocated without need. Which blocks smoke in
    ///     a vent field is an EditMode test; how it looks is judged from pictures.
    /// </summary>
    public class ChimneySmokeTests{
        private const int Pool = 11, Deep = 20;

        private VoxelWorld _world;
        private int3 _stage;
        private Vector3 _start;
        private Camera _camera;

        private static ChimneySmoke Smoke => VoxelWorldRenderer.Instance.Smoke;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            ICommandView view = null;
            float deadline = Time.realtimeSinceStartup + 60f;
            while (Time.realtimeSinceStartup < deadline){
                view = CommandConsole.Active?.Context.Get<ICommandView>();
                if (view is{ Released: true }) break;
                yield return null;
            }

            Assert.IsTrue(view is{ Released: true }, "the player did not spawn");
            Assert.IsNotNull(Smoke, "the settings hold the smoke's shader");
            _world = VoxelWorld.Instance;
            _camera = view.Camera;
            _start = _camera.transform.position;
            // The middle of a chunk, so a chimney and all of the pool lie in it
            int2 chunk = VoxelConstants.WorldToChunkPos(new int3(math.floor(_start)));
            _stage = new int3(chunk.x * VoxelConstants.ChunkWidth + 16, 400, chunk.y * VoxelConstants.ChunkDepth + 16);
            Assert.IsTrue(CommandConsole.Active.Submit("mode spectator"));
            deadline = Time.realtimeSinceStartup + 60f;
            while (!_world.TryGetLight(_stage, out _) && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(CommandConsole.Active.Submit(string.Format(CultureInfo.InvariantCulture, "pose {0} {1} {2} 0 0", _stage.x, _stage.y + 6, _stage.z - 14)));
            Fill("Water");
            yield return Searched();
            Assert.AreEqual(0, Smoke.Plumes, "a pool alone does not smoke");
        }

        [TearDown]
        public void TearDown(){
            Time.timeScale = 1f;
            if (!_world) return;
            Fill(null);
            CommandConsole.Active.Submit(string.Format(CultureInfo.InvariantCulture, "pose {0:F3} {1:F3} {2:F3}", _start.x, _start.y, _start.z));
            CommandConsole.Active.Submit("mode walk");
        }

        private static ushort Id(string name){
            return name == null ? (ushort)0 : DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);
        }

        private void Fill(string name){
            List<(int3, ushort)> writes = new();
            for (int x = -Pool; x <= Pool; x++)
            for (int z = -Pool; z <= Pool; z++)
            for (int y = 0; y < Deep; y++)
                writes.Add((_stage + new int3(x, y, z), Id(name)));
            _world.SetVoxels(writes);
        }

        private void Set(int x, int y, int z, string name){
            _world.SetVoxel(Id(name), new Vector3Int(_stage.x + x, _stage.y + y, _stage.z + z));
        }

        private void Chimney(int x, int z, int height){
            for (int y = 0; y < height; y++) Set(x, y, z, "Sulfide");
        }

        /// <summary>The chunks that changed have been searched, also while the world around still loads.</summary>
        private static IEnumerator Searched(){
            float deadline = Time.realtimeSinceStartup + 60f;
            do yield return null;
            while (Smoke.Waiting > 0 && Time.realtimeSinceStartup < deadline);
            Assert.AreEqual(0, Smoke.Waiting, "the search does not come to its end");
            yield return null;
        }

        [UnityTest]
        public IEnumerator Smoke_FollowsTheTip_AndGoesWithTheChimney(){
            Chimney(0, 0, 5);
            yield return Searched();
            Assert.AreEqual(1, Smoke.Plumes);
            ChimneySmoke.Plume first = Smoke.At(0);
            Assert.AreEqual(_stage + new float3(.5f, 5f, .5f), first.Mouth, "on the top block");
            Assert.LessOrEqual(first.Mouth.y + first.Height, _stage.y + Deep - 1f, "it ends under the water's surface");
            int draws = Smoke.Draws;
            Smoke.Draw(_camera);
            Assert.AreEqual(draws + 1, Smoke.Draws);

            Set(0, 4, 0, "Water");
            yield return Searched();
            Assert.AreEqual(1, Smoke.Plumes, "it smokes on without its tip");
            Assert.AreEqual(_stage + new float3(.5f, 4f, .5f), Smoke.At(0).Mouth, "from the block below");
            Assert.AreEqual(first.Start, Smoke.At(0).Start, "and does not start again");

            Set(0, 3, 0, "Water");
            Set(0, 2, 0, "Water");
            yield return Searched();
            Assert.AreEqual(0, Smoke.Plumes, "a stump does not smoke");
            draws = Smoke.Draws;
            Smoke.Draw(_camera);
            Assert.AreEqual(draws, Smoke.Draws, "nothing to draw");
        }

        [UnityTest]
        public IEnumerator Smoke_NeedsRoomInTheWater(){
            Chimney(0, 0, Deep - 3);
            Chimney(6, 0, Deep);
            yield return Searched();
            Assert.AreEqual(0, Smoke.Plumes, "too close to the surface, and out of it");
        }

        [UnityTest]
        public IEnumerator Limits_TheNearestOnes_AndNoneFar(){
            int built = 0;
            for (int x = -10; x <= 10; x += 5)
            for (int z = -10; z <= 5; z += 5){
                if (built++ < 14) Chimney(x, z, 4);
            }

            yield return Searched();
            Assert.AreEqual(ChimneySmoke.MostPlumes, Smoke.Plumes);
            float3 eye = _stage + new float3(-10f, 4f, -10f);
            Smoke.Update(eye);
            float last = 0f;
            for (int i = 0; i < Smoke.Plumes; i++){
                float distance = math.distance(eye, Smoke.At(i).Mouth);
                Assert.GreaterOrEqual(distance, last, "nearest first");
                last = distance;
            }

            Assert.Less(math.distance(eye, Smoke.At(0).Mouth), 1.5f, "the one beside the eye");
            Smoke.Update(eye + new float3(0f, 0f, -DetailLimits.Smoke - 1f));
            Assert.AreEqual(0, Smoke.Plumes, "none from far");
        }

        [UnityTest]
        public IEnumerator Frame_AllocatesNothing(){
            Chimney(0, 0, 5);
            Chimney(8, 0, 5);
            yield return Searched();
            Assert.AreEqual(2, Smoke.Plumes);
            float3 eye = _camera.transform.position;
            Smoke.Draw(_camera);
            Assert.That(() => {
                Smoke.Update(eye);
                Smoke.Draw(_camera);
            }, Is.Not.AllocatingGCMemory(), "a frame");
            int2 chunk = VoxelConstants.WorldToChunkPos(_stage);
            Smoke.Look(chunk);
            Smoke.Update(eye);
            Assert.That(() => {
                Smoke.Look(chunk);
                Smoke.Update(eye);
            }, Is.Not.AllocatingGCMemory(), "a chunk searched again");
            Assert.AreEqual(2, Smoke.Plumes);
        }

        [UnityTest]
        public IEnumerator Smoke_IsInThePicture_AndStandsStillWithTheTime(){
            Chimney(0, 0, 5);
            yield return Searched();
            for (float until = Time.time + 6f; Time.time < until;) yield return null; // grown
            Time.timeScale = 0f;
            yield return null;
            RenderTexture target = RenderTexture.GetTemporary(320, 180, 24);
            Texture2D picture = new(320, 180, TextureFormat.RGB24, false);
            try{
                Color32[] with = Shot(), again = Shot();
                Assert.Less(Different(with, again), 10, "nothing moves while the time stands still");
                VoxelWorldRenderer.Instance.DrawSmoke = false;
                Color32[] without = Shot();
                Assert.Greater(Different(with, without), 200, "the smoke is to be seen");
            }
            finally{
                VoxelWorldRenderer.Instance.DrawSmoke = true;
                Object.DestroyImmediate(picture);
                RenderTexture.ReleaseTemporary(target);
            }

            Color32[] Shot(){
                ShotRunner.Render(_camera, target, picture, 30f); // the plume fills most of the picture's height
                return picture.GetPixels32();
            }

            static int Different(Color32[] a, Color32[] b){
                int count = 0;
                for (int i = 0; i < a.Length; i++)
                    if (math.abs(a[i].r - b[i].r) + math.abs(a[i].g - b[i].g) + math.abs(a[i].b - b[i].b) > 12) count++;
                return count;
            }
        }

        [UnityTest, Timeout(300000)]
        [Explicit(PlayModeTestTiers.SlowReason), Category(PlayModeTestTiers.Slow)]
        public IEnumerator Smoke_DoesNotOutliveItsWorld(){
            Chimney(0, 0, 5);
            yield return Searched();
            Assert.AreEqual(1, Smoke.Plumes);
            _world.Regenerate(keepEdits: false);
            for (float until = Time.realtimeSinceStartup + 60f; !_world.TryGetLight(_stage, out _) && Time.realtimeSinceStartup < until;) yield return null;
            yield return Searched();
            Assert.AreEqual(0, Smoke.Plumes);
        }
    }
}
