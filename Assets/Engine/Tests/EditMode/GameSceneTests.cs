using System.IO;
using System.Linq;
using Engine.Scripts.World;
using NUnit.Framework;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>The scene the game and its measuring runs load by name is in every build, wherever it stands in the list.</summary>
    [Category(TestAreas.WorldStart)]
    public class GameSceneTests{
        [Test]
        public void GameScene_IsInTheBuild_Once(){
            Assert.AreEqual(1, EditorBuildSettings.scenes.Count(s => s.enabled && Path.GetFileNameWithoutExtension(s.path) == GameScene.Name));
        }
    }
}
