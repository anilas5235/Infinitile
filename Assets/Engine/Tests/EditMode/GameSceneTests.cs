using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.World;
using NUnit.Framework;
using UI;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>The game starts in the menu, and the scene with the world, which is loaded by its name, is in every build.</summary>
    [Category(TestAreas.WorldStart)]
    public class GameSceneTests{
        [Test]
        public void GameScene_IsInTheBuild_Once(){
            Assert.AreEqual(1, EditorBuildSettings.scenes.Count(s => s.enabled && Path.GetFileNameWithoutExtension(s.path) == GameScene.Name));
        }

        [Test]
        public void TheMenu_IsTheFirstScene(){
            Assert.AreEqual(MenuScene.Name, Path.GetFileNameWithoutExtension(EditorBuildSettings.scenes.First(s => s.enabled).path));
        }

        /// <summary>The settings show as "shipped" what the camera of the running scene has.</summary>
        [Test]
        public void BothCameras_HaveTheSameAntiAliasing(){
            string[] scenes ={ MenuScene.Name, GameScene.Name };
            string[] modes = scenes.Select(name => {
                string text = File.ReadAllText(EditorBuildSettings.scenes.First(s => Path.GetFileNameWithoutExtension(s.path) == name).path);
                MatchCollection found = Regex.Matches(text, @"m_Antialiasing(Quality)?: \d+");
                Assert.AreEqual(2, found.Count, name);
                return string.Join(", ", found.Select(m => m.Value));
            }).ToArray();
            Assert.AreEqual(modes[1], modes[0]);
        }
    }
}
