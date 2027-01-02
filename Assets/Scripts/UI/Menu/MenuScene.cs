using UnityEngine.SceneManagement;

namespace UI{
    /// <summary>The scene the game starts with: the title and the saved worlds, without a world of its own (AD-473).</summary>
    public static class MenuScene{
        public const string Name = "MainMenu";

        /// <summary>Leaves the running world. Everything of the old scene is gone with the next frame.</summary>
        public static void Load(){
            SceneManager.LoadScene(Name, LoadSceneMode.Single);
        }
    }
}
