using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Engine.Scripts.World{
    /// <summary>
    ///     The scene with the world in it. It is loaded by its name: neither the first scene of the build nor the active
    ///     one has to be it, as soon as the game starts in a menu.
    /// </summary>
    public static class GameScene{
        public const string Name = "SampleScene";

        /// <summary>Loads the scene in place of all others, also when it is loaded already.</summary>
        public static AsyncOperation Load(){
            return SceneManager.LoadSceneAsync(Name, LoadSceneMode.Single);
        }

        /// <summary>Loads the scene when another one is running, and ends once every Start in it has run.</summary>
        public static IEnumerator EnsureLoaded(){
            if (SceneManager.GetSceneByName(Name).isLoaded) yield break;
            AsyncOperation load = Load();
            while (!load.isDone) yield return null;
            yield return null;
        }
    }
}
