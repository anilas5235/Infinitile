using Engine.Scripts.World;
using Player;
using UnityEngine;
using UnityEngine.UIElements;

namespace UI{
    /// <summary>
    ///     What the HUD says when the world is not there: a page over everything when it could not be built
    ///     (<see cref="WorldFailure" />), with Quit, and a line when the player is held longer than usual
    ///     or when edits were lost.
    /// </summary>
    public partial class HudController{
        private const float LongHold = 4f; // seconds; a usual start and a usual teleport are over by then
        internal float ShowLost = 10f; // seconds the line about lost edits can be seen

        private VisualElement _failedPage;
        private Button _failedQuit;
        private Label _waiting;
        private float _lostAt = float.NegativeInfinity, _lostLeft, _lastWaiting;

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

        /// <summary>
        ///     The line for a long hold: still loading, or that the place will not load. Else, for some seconds, that edits were
        ///     lost because too much of the world was changed.
        /// </summary>
        private void RefreshWaiting(){
            bool held = PlayerHeld();
            bool failed = _playerManager && _playerManager.GroundFailed;
            bool waits = failed || (held && _playerManager.HeldFor > LongHold);
            bool seen = !_menuOpen && !_invOpen && !_hudHidden;
            bool lost = LostEdits(seen && !waits);
            bool show = !_menuOpen && !_invOpen && (waits || lost);
            if (show) _waiting.text = failed ? "This place could not be loaded" : waits ? "Loading the world" : "Too much was changed: the oldest edits are lost";
            Show(_waiting, show);
        }

        /// <summary>
        ///     Whether edits were lost and the line was not on the screen for <see cref="ShowLost" /> seconds since. Only the time in
        ///     which it can be <paramref name="seen" /> counts, so a menu that is open meanwhile does not hide it for good.
        /// </summary>
        private bool LostEdits(bool seen){
            float at = VoxelWorld.Instance ? VoxelWorld.Instance.EditsLostAt : float.NegativeInfinity;
            float passed = Mathf.Min(Time.unscaledTime - _lastWaiting, 0.5f); // a frame that hangs shows nothing
            _lastWaiting = Time.unscaledTime;
            if (at != _lostAt) _lostLeft = float.IsNegativeInfinity(at) ? 0f : ShowLost;
            else if (seen && _lostLeft > 0f) _lostLeft -= passed;
            _lostAt = at;
            return _lostLeft > 0f;
        }
    }
}
