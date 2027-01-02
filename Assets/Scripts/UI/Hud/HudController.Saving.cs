using Engine.Scripts.Screens;
using Saves;
using UnityEngine.UIElements;
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     What the HUD says about a saved world that could not be written: a line at the top as long as that is so, and over the
    ///     menu a question when the player wanted out of it, to the main menu or out of the game: try again, or go without the
    ///     last minutes. The menu key closes the question.
    /// </summary>
    public partial class HudController{
        private VisualElement _quitAsk;
        private Button _quitAgain, _quitAnyway;
        private Label _unsaved, _quitAnywayText;

        private void BindSaving(){
            _unsaved = Root.Q<Label>("unsaved");
            _quitAsk = Root.Q("quit-ask");
            _quitAgain = PlainButton(Root.Q<Button>("quit-again"));
            _quitAnyway = PlainButton(Root.Q<Button>("quit-anyway"));
            _quitAnywayText = Root.Q<Label>("quit-anyway-text");
            AddGlyph(Root, "quit-again-icon", GlyphKind.Reset, ApplyInk);
            _quitAgain.clicked += QuitAgain;
            _quitAnyway.clicked += QuitAnyway;
            _quitAsk.RegisterCallback<NavigationMoveEvent>(MenuFocus.WalkQuestion, TrickleDown.TrickleDown);
            Show(_unsaved, false);
            Show(_quitAsk, false);
        }

        private void UnbindSaving(){
            if (_quitAsk == null) return;
            _quitAgain.clicked -= QuitAgain;
            _quitAnyway.clicked -= QuitAnyway;
            _quitAsk.UnregisterCallback<NavigationMoveEvent>(MenuFocus.WalkQuestion, TrickleDown.TrickleDown);
        }

        private bool QuitAsked => _quitAsk.style.display == DisplayStyle.Flex;

        private void UpdateSaving(){
            WorldSaver saver = WorldSaver.Instance;
            bool ask = saver && saver.QuitRefused && !GameScreen.Switcher.Asking;
            Show(_unsaved, saver && saver.Problem != null && !ask);
            if (ask != QuitAsked){
                if (ask){
                    // The window's own close button works from anywhere, also with the HUD hidden for pictures
                    Visible = true;
                    if (_consoleOpen) SetConsole(false);
                    if (!_menuOpen) SetMenu(true);
                }

                Show(_quitAsk, ask);
            }

            if (!ask) return;
            _quitAnywayText.text = AnywayText;
            Focusable focused = Root.focusController?.focusedElement;
            if (focused != _quitAgain && focused != _quitAnyway) _quitAgain.Focus();
        }

        /// <summary>Asked for every frame: the window's own close button may come while the question about the menu stands.</summary>
        private static string AnywayText => WorldSaver.Instance && WorldSaver.Instance.ToMenu ? "Leave anyway" : "Quit anyway";

        /// <summary>Saves and goes to the main menu (DEC-1365); when it cannot be saved, the question comes instead.</summary>
        private void LeaveToMenu(){
            if (inventory) inventory.Save();
            if (!WorldSaver.Instance || WorldSaver.Instance.MayLeave()) MenuScene.Load();
        }

        private void QuitAgain(){
            WorldSaver.Instance.KeepPlaying(); // asked anew when it fails again
            if (WorldSaver.Instance.ToMenu) LeaveToMenu();
            else Quit();
        }

        private void QuitAnyway(){
            WorldSaver.Instance.QuitAnyway();
            if (WorldSaver.Instance.ToMenu) MenuScene.Load();
            else Quit();
        }
    }
}
