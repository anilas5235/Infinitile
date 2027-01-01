using Engine.Scripts.World;
using Player;
using UnityEngine;
using UnityEngine.UIElements;

namespace UI{
    /// <summary>
    ///     What the HUD says when the world is not there: a page over everything when it could not be built
    ///     (<see cref="WorldFailure" />), with Quit, and a line when the player is held longer than usual.
    /// </summary>
    public partial class HudController{
        private const float LongHold = 4f; // seconds; a usual start and a usual teleport are over by then

        private VisualElement _failedPage;
        private Button _failedQuit;
        private Label _waiting;

        private void BindStatus(){
            _failedPage = Root.Q("failed");
            _failedQuit = PlainButton(Root.Q<Button>("failed-quit"));
            _failedQuit.clicked += Quit;
            AddGlyph("failed-quit-icon", GlyphKind.Exit, ExitRed);
            _waiting = Root.Q<Label>("waiting");
            BindSaving();
            Show(_failedPage, false);
            Show(_waiting, false);
        }

        private void UnbindStatus(){
            if (_failedQuit != null) _failedQuit.clicked -= Quit;
            UnbindSaving();
        }

        /// <summary>Shows the page when there is no world. True then: nothing else of the HUD works without one.</summary>
        private bool ShowFailure(){
            if (!WorldFailure.Happened) return false;
            if (_failedPage.style.display == DisplayStyle.Flex) return true;
            if (_menuOpen) SetMenu(false);
            if (_consoleOpen) SetConsole(false);
            if (_invOpen) SetInventory(false);
            Root.Q<Label>("failed-reason").text = WorldFailure.Reason;
            Show(_waiting, false);
            Show(_unsaved, false);
            Show(_failedPage, true);
            SetCursorFree(true);
            _failedQuit.Focus();
            return true;
        }

        /// <summary>The line for a long hold: still loading, or that the place will not load.</summary>
        private void RefreshWaiting(){
            bool held = PlayerHeld();
            bool failed = _playerManager && _playerManager.GroundFailed;
            bool show = !_menuOpen && !_invOpen && (failed || (held && _playerManager.HeldFor > LongHold));
            if (show) _waiting.text = failed ? "This place could not be loaded" : "Loading the world";
            Show(_waiting, show);
        }
    }
}
