using Engine.Scripts.World;
using Player;
using Saves;
using UnityEngine;
using UnityEngine.UIElements;
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     What the HUD says when the world is not there: a page over everything when it could not be built
    ///     (<see cref="WorldFailure" />), with the way to the main menu, and a line when the player is held longer than usual
    ///     or when edits were lost or saved blocks turned out damaged.
    /// </summary>
    public partial class HudController{
        private const float LongHold = 4f; // seconds; a usual start and a usual teleport are over by then
        internal float ShowLost = 10f; // seconds a line about lost or damaged blocks can be seen

        private VisualElement _failedPage;
        private Button _failedLeave, _failedAnyway;
        private Label _waiting, _failedAnywayText;
        private Notice _lost = Notice.None, _damaged = Notice.None;
        private float _lastWaiting;
        private bool _failedUnsaved; // the page says that the last save failed

        /// <summary>A line that is shown for some seconds after something happened.</summary>
        private struct Notice{
            internal static readonly Notice None = new(){ At = float.NegativeInfinity };
            internal float At, Left;
        }

        private void BindStatus(){
            _failedPage = Root.Q("failed");
            _failedLeave = PlainButton(Root.Q<Button>("failed-leave"));
            _failedLeave.clicked += LeaveToMenu;
            _failedAnyway = PlainButton(Root.Q<Button>("failed-anyway"));
            _failedAnyway.clicked += QuitAnyway;
            AddGlyph(Root, "failed-leave-icon", GlyphKind.Exit, ExitRed);
            _failedAnywayText = Root.Q<Label>("failed-anyway-text");
            _waiting = Root.Q<Label>("waiting");
            BindSaving();
            Show(_failedPage, false);
            Show(_waiting, false);
        }

        private void UnbindStatus(){
            if (_failedLeave != null) _failedLeave.clicked -= LeaveToMenu;
            if (_failedAnyway != null) _failedAnyway.clicked -= QuitAnyway;
            UnbindSaving();
        }

        /// <summary>Shows the page when there is no world. True then: nothing else of the HUD works without one.</summary>
        private bool ShowFailure(){
            if (!WorldFailure.Happened) return false;
            bool unsaved = WorldSaver.Instance && WorldSaver.Instance.QuitRefused; // the world failed while it was played
            _failedAnywayText.text = AnywayText;
            if (_failedPage.style.display == DisplayStyle.Flex && unsaved == _failedUnsaved) return true;
            _failedUnsaved = unsaved;
            if (_menuOpen) SetMenu(false);
            if (_consoleOpen) SetConsole(false);
            if (_invOpen) SetInventory(false);
            Root.Q<Label>("failed-reason").text = unsaved ? WorldFailure.Reason + "\nThe world could not be saved" : WorldFailure.Reason;
            Show(_failedAnyway, unsaved);
            Show(_waiting, false);
            Show(_unsaved, false);
            Show(_failedPage, true);
            SetCursorFree(true);
            _failedLeave.Focus();
            return true;
        }

        /// <summary>
        ///     The line for a long hold: still loading, or that the place will not load. Else, for some seconds, that edits were
        ///     lost because too much of the world was changed, or that saved blocks were damaged.
        /// </summary>
        private void RefreshWaiting(){
            bool held = PlayerHeld();
            bool failed = _playerManager && _playerManager.GroundFailed;
            bool waits = failed || (held && _playerManager.HeldFor > LongHold);
            bool seen = !_menuOpen && !_invOpen && !_hudHidden;
            VoxelWorld world = VoxelWorld.Instance;
            float passed = seen && !waits ? Mathf.Min(Time.unscaledTime - _lastWaiting, 0.5f) : 0f; // a frame that hangs shows nothing
            _lastWaiting = Time.unscaledTime;
            bool lost = Shows(ref _lost, world ? world.EditsLostAt : float.NegativeInfinity, passed);
            bool damaged = Shows(ref _damaged, world ? world.SavedDamageAt : float.NegativeInfinity, lost ? 0f : passed);
            bool show = !_menuOpen && !_invOpen && (waits || lost || damaged);
            if (show)
                _waiting.text = failed ? "This place could not be loaded" :
                    waits ? "Loading the world" :
                    lost ? "Too much was changed: the oldest edits are lost" :
                    world.SavedDamageLost ? "Some saved blocks were damaged and are lost" : "Some saved blocks were damaged: an older state is shown";
            Show(_waiting, show);
        }

        /// <summary>
        ///     Whether something happened at <paramref name="at" /> and its line was not on the screen for <see cref="ShowLost" />
        ///     seconds since. Only the time in which it could be seen counts (<paramref name="passed" />), so a menu that is open
        ///     meanwhile does not hide it for good.
        /// </summary>
        private bool Shows(ref Notice notice, float at, float passed){
            if (at != notice.At) notice.Left = float.IsNegativeInfinity(at) ? 0f : ShowLost;
            else if (notice.Left > 0f) notice.Left -= passed;
            notice.At = at;
            return notice.Left > 0f;
        }
    }
}
