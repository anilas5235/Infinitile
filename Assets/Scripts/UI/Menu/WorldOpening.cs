using System;
using System.Collections;
using Engine.Scripts.World;
using Player;
using Saves;
using UnityEngine;
using UnityEngine.UIElements;
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     The picture between the menu and the world: it shows the name of the world, opens it and loads the game scene behind
    ///     it, and goes when the player can move (DEC-1369). The start of a world holds one frame for seconds, so the picture is
    ///     on the screen before, and nothing on it moves. It lives on its own, as the menu is gone by the time the world stands.
    /// </summary>
    internal sealed class WorldOpening : MonoBehaviour{
        /// <summary>Seconds after the scene stands; a world that takes longer says so itself, and the menu key works again.</summary>
        internal const float Longest = 6f;

        private const float LongestFrame = 0.5f; // what one frame counts at most: the first ones are long
        private const int FramesToShow = 3;

        private static WorldOpening _running;

        private Func<WorldCheck> _take;
        private Action<WorldNotOpenedException> _refused;
        private Action<WorldCheck> _ask;

        /// <summary>A world is being opened: no key counts.</summary>
        internal static bool Covers => _running;

        /// <param name="menu">The menu's document: the picture is drawn like it, and over it.</param>
        /// <param name="take">Makes the world the next one; see <see cref="WorldOpener" />.</param>
        /// <param name="refused">The world cannot be played; the menu is there again.</param>
        /// <param name="ask">The player has to agree first; the menu is there again.</param>
        internal static void Begin(UIDocument menu, VisualTreeAsset page, Font font, string world, string what, Action<BlockIcon> block, Func<WorldCheck> take,
            Action<WorldNotOpenedException> refused, Action<WorldCheck> ask){
            if (_running) return;
            GameObject host = new("WorldOpening");
            host.SetActive(false); // the document looks at its settings when it wakes
            DontDestroyOnLoad(host);
            UIDocument document = host.AddComponent<UIDocument>();
            document.panelSettings = menu.panelSettings;
            document.visualTreeAsset = page;
            document.sortingOrder = menu.sortingOrder + 100f;
            WorldOpening opening = _running = host.AddComponent<WorldOpening>();
            opening._take = take;
            opening._refused = refused;
            opening._ask = ask;
            host.SetActive(true);
            VisualElement root = document.rootVisualElement;
            UseFont(root, font);
            ShowAsTyped(root);
            root.Q<Label>("opening-name").text = world;
            root.Q<Label>("opening-what").text = what;
            BlockIcon icon = new();
            icon.AddToClassList("opening__icon");
            block(icon);
            root.Q("opening-block").Add(icon);
        }

        private IEnumerator Start(){
            for (int i = 0; i < FramesToShow; i++) yield return null;
            WorldCheck check = null;
            WorldNotOpenedException why = null;
            try{
                check = _take();
            }
            catch (WorldNotOpenedException e){
                why = e;
            }
            catch (Exception e){ // whatever it is: the menu comes back
                Debug.LogException(e);
                why = new WorldNotOpenedException($"The world could not be opened: {e.Message}", e);
            }

            if (why != null || check != null){
                Close();
                if (why != null) _refused(why);
                else _ask(check);
                yield break;
            }

            AsyncOperation load = GameScene.Load();
            while (!load.isDone) yield return null;
            yield return null; // every Start of the scene has run
            PlayerManager player = FindFirstObjectByType<PlayerManager>();
            for (float waited = 0f; waited < Longest && !Over(player); waited += Mathf.Min(Time.unscaledDeltaTime, LongestFrame)) yield return null;
            Close();
        }

        private static bool Over(PlayerManager player){
            return !player || player.PlayerEnabled || player.GroundFailed || WorldFailure.Happened || (WorldSaver.Instance && WorldSaver.Instance.QuitRefused);
        }

        private void Close(){
            _running = null;
            Destroy(gameObject);
        }

        private void OnDestroy(){
            if (_running == this) _running = null;
        }
    }
}
