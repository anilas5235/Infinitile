using Engine.Scripts.Screens;
using Saves;
using UnityEngine.UIElements;
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     What the HUD says about a saved world that could not be written: a line at the top as long as that is so, and over the
    ///     menu a question when the game was to end: try again, or quit without the last minutes. The menu key closes
    ///     the question.
    /// </summary>
    public partial class HudController{
        private VisualElement _quitAsk;
        private Button _quitAgain, _quitAnyway;
        private Label _unsaved;

        private void BindSaving(){
            _unsaved = Root.Q<Label>("unsaved");
            _quitAsk = Root.Q("quit-ask");
            _quitAgain = PlainButton(Root.Q<Button>("quit-again"));
            _quitAnyway = PlainButton(Root.Q<Button>("quit-anyway"));
            AddGlyph(Root, "quit-again-icon", GlyphKind.Reset, ApplyInk);
            _quitAgain.clicked += QuitAgain;
            _quitAnyway.clicked += QuitAnyway;
            _quitAsk.RegisterCallback<NavigationMoveEvent>(StayInQuitQuestion, TrickleDown.TrickleDown);
            Show(_unsaved, false);
            Show(_quitAsk, false);
        }

        private void UnbindSaving(){
            if (_quitAsk == null) return;
            _quitAgain.clicked -= QuitAgain;
            _quitAnyway.clicked -= QuitAnyway;
            _quitAsk.UnregisterCallback<NavigationMoveEvent>(StayInQuitQuestion, TrickleDown.TrickleDown);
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
            Focusable focused = Root.focusController?.focusedElement;
            if (focused != _quitAgain && focused != _quitAnyway) _quitAgain.Focus();
        }

        private static void QuitAgain(){
            WorldSaver.Instance.KeepPlaying(); // asked anew when it fails again
            Quit();
        }

        private static void QuitAnyway(){
            WorldSaver.Instance.QuitAnyway();
            Quit();
        }

        private static void KeepPlaying(){
            WorldSaver.Instance.KeepPlaying();
        }

        /// <summary>The two buttons are all there is while the question stands.</summary>
        private void StayInQuitQuestion(NavigationMoveEvent evt){
            (_quitAsk.focusController?.focusedElement == _quitAgain ? _quitAnyway : _quitAgain).Focus();
            evt.StopImmediatePropagation();
            _quitAsk.focusController?.IgnoreEvent(evt);
        }
    }
}
