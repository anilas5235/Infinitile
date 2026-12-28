using System;
using System.Collections;
using System.Linq;
using Engine.Scripts.Render;
using Engine.Scripts.Shots;
using Engine.Scripts.Utils;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     Plants in the wind in the running game: the switch in the settings menu, the pictures it makes, and the clock,
    ///     which stands still with the game.
    /// </summary>
    [Category(PlayModeTestTiers.Wind)]
    public class PlantWindWorldTests : PlayerEdgeCaseRig{
        private const string Key = "settings.wind";

        /// <summary>
        ///     A bed of plants from above: with the wind switched on in the menu two pictures a moment apart differ, switched off
        ///     they are the same to the last pixel. The player's own choice is put back.
        /// </summary>
        [UnityTest]
        public IEnumerator Switch_StopsAndStartsThePlants(){
            int? saved = PlayerPrefs.HasKey(Key) ? PlayerPrefs.GetInt(Key) : null;
            UIDocument document = Object.FindObjectsByType<UIDocument>(FindObjectsSortMode.None).First(d => d.rootVisualElement?.Q("hud") != null);
            MonoBehaviour hud = (MonoBehaviour)document.GetComponent("HudController");
            Button Switch() => document.rootVisualElement.Q<Button>("menu-wind");
            using Pictures pictures = new();
            try{
                Assert.IsTrue(VoxelWind.On, "the wind blows until the player switches it off");
                yield return Room(12);
                Submit("time 12.5");
                Submit("time freeze");
                string[] plants = { "GrassF", "Flowers", "Fern", "GrassFTall" };
                for (int z = -11; z <= 11; z++)
                for (int x = -11; x <= 11; x++)
                    Put(new int3(x, 0, z), plants[(x + z + 22) % plants.Length]);
                Teleport(Middle + new float3(0.5f, 6f, 0.5f));
                Look(0f, 80f);
                yield return Built();

                hud.SendMessage("SetMenu", true);
                yield return null;
                Press(document.rootVisualElement.Q<Button>("menu-settings"));
                yield return null;
                Assert.IsTrue(Switch().ClassListContains("switch--on"), "the switch shows it");
                int moving = 0, still = 0;
                yield return pictures.Difference(Camera, d => moving = d);
                Assert.Greater(moving, 200, "pixels that change while the wind blows");

                Press(Switch());
                yield return null;
                Assert.IsFalse(VoxelWind.On);
                Assert.IsFalse(Switch().ClassListContains("switch--on"));
                Assert.AreEqual(0, PlayerPrefs.GetInt(Key, 1), "saved for the next start");
                yield return pictures.Difference(Camera, d => still = d);
                Assert.AreEqual(0, still, "switched off nothing moves");

                Press(Switch());
                yield return null;
                Assert.IsTrue(VoxelWind.On);
                Assert.IsTrue(Switch().ClassListContains("switch--on"));
                Assert.AreEqual(1, PlayerPrefs.GetInt(Key, 0));
                TestContext.WriteLine($"changed pixels: {moving} on, {still} off");
            }
            finally{
                hud.SendMessage("SetMenu", false);
                VoxelWind.On = true;
                if (saved is{ } value) PlayerPrefs.SetInt(Key, value);
                else PlayerPrefs.DeleteKey(Key);
                PlayerPrefs.Save();
            }

            AllRight();
        }

        [UnityTest]
        public IEnumerator StandingGame_HoldsThePlants(){
            Vector4 Phases() => Shader.GetGlobalVector(VoxelRenderConstants.VoxelWindPhaseNameID);
            Vector4 before = Phases();
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreNotEqual(before, Phases(), "the wind blows");
            Time.timeScale = 0f;
            yield return null;
            yield return null;
            before = Phases();
            for (int i = 0; i < 5; i++){
                yield return null;
                Assert.AreEqual(before, Phases(), "the game stands still");
            }

            Time.timeScale = 1f;
            yield return null;
            yield return null;
            Assert.AreNotEqual(before, Phases());
        }

        /// <summary>The plants' pages have room for the sway, the blocks' stay exact for their back-face test.</summary>
        [UnityTest]
        public IEnumerator OnlyThePlantsPages_GrowByTheSway(){
            yield return null;
            foreach ((string layer, float sway) in new[]{
                         ("_solidBufferManager", 0f), ("_transparentBufferManager", 0f), ("_foliageBufferManager", VoxelRenderConstants.PlantSwayMax)
                     }){
                RenderBufferManager manager = PlayModeFixtures.GetPrivateField<RenderBufferManager>(VoxelWorldRenderer.Instance, layer);
                Assert.AreEqual(sway, PlayModeFixtures.GetPrivateField<float>(manager, "_sway"), layer);
            }
        }

        /// <summary>Waits until the world has built what was set.</summary>
        private IEnumerator Built(){
            float deadline = Time.realtimeSinceStartup + 60f;
            for (int idle = 0; idle < 10;){
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("the bed was not built");
                yield return null;
                idle = World.PipelineIdle ? idle + 1 : 0;
            }
        }

        private static void Press(Button button){
            Assert.IsNotNull(button);
            using NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private sealed class Pictures : IDisposable{
            private readonly RenderTexture _target = new(480, 270, 24);
            private readonly Texture2D _picture = new(480, 270, TextureFormat.RGB24, false);

            public void Dispose(){
                Object.Destroy(_target);
                Object.Destroy(_picture);
            }

            private byte[] Draw(Camera camera){
                ShotRunner.Render(camera, _target, _picture, camera.fieldOfView);
                return _picture.GetRawTextureData();
            }

            /// <summary>The bytes that differ between two pictures half a second of game time apart.</summary>
            public IEnumerator Difference(Camera camera, Action<int> into){
                byte[] first = Draw(camera);
                for (int i = 0; i < 30; i++) yield return null;
                byte[] second = Draw(camera);
                into(first.Where((value, i) => value != second[i]).Count());
            }
        }
    }
}
