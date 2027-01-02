using System.Collections.Generic;
using UnityEngine.UIElements;
using static UI.MenuFocus;

namespace UI{
    /// <summary>
    ///     The ways of the keyboard and the gamepad through the settings. On the left is one line that goes round: Back and the pages;
    ///     going to a page shows it. Right or Enter leads into the page, to where it was left. There up and down go row by row, left and
    ///     right change the value of a slider, and go through the keys or the choices of any other row. Left of the first of
    ///     them is the line of pages again, and the menu key leads there from everywhere. The first row of the Controls page is
    ///     the two buttons above it. A reset arrow is the first in its row, and no way up or down ends on it; beside a slider,
    ///     where left and right are taken, Enter leads to it.
    /// </summary>
    internal sealed partial class SettingsPages{
        private VisualElement _graphicsAt, _controlsAt; // where the pages were left, as long as the settings are open
        private int _keyColumn; // going down the keys stays in the column, also past rows without one

        private bool OnControls => _controlsPanel.style.display == DisplayStyle.Flex;
        private Button PageButton => OnControls ? _pageControls : _pageGraphics;

        /// <summary>Where the focus starts on what is open of the settings.</summary>
        internal VisualElement Home => _overviewOpen ? _overviewBack : PageButton;

        private void BindWays(){
            _menuSettings.RegisterCallback<NavigationMoveEvent>(Walk, TrickleDown.TrickleDown);
            _menuSettings.RegisterCallback<NavigationSubmitEvent>(Enter, TrickleDown.TrickleDown);
            _overviewPage.RegisterCallback<NavigationMoveEvent>(WalkLine, TrickleDown.TrickleDown);
        }

        private void UnbindWays(){
            _menuSettings.UnregisterCallback<NavigationMoveEvent>(Walk, TrickleDown.TrickleDown);
            _menuSettings.UnregisterCallback<NavigationSubmitEvent>(Enter, TrickleDown.TrickleDown);
            _overviewPage.UnregisterCallback<NavigationMoveEvent>(WalkLine, TrickleDown.TrickleDown);
        }

        private void ForgetWays(){
            _graphicsAt = _controlsAt = null;
            _keyColumn = 0;
        }

        private void Walk(NavigationMoveEvent evt){
            VisualElement at = _host.Focus.Current;
            List<VisualElement> pages = Stops(_settingsBack, _pageGraphics, _pageControls);
            if (!pages.Contains(at)){
                Go(evt, WalkPage(evt, at));
                return;
            }

            if (Sideways(evt) > 0 && at != _settingsBack) EnterPage();
            VisualElement to = Round(evt, pages, at, Vertical(evt));
            if (to != null && to != _settingsBack && to != PageButton) ShowPage(to);
            Go(evt, to);
        }

        private void Enter(NavigationSubmitEvent evt){
            if ((evt.target as VisualElement)?.GetFirstOfType<SliderInt>() is{ } slider){
                Go(evt, Rows().Find(row => row.Contains(slider))?.Find(IsReset));
                return;
            }

            if (evt.target != _pageGraphics && evt.target != _pageControls) return;
            ShowPage((VisualElement)evt.target);
            EnterPage();
            Go(evt, null);
        }

        private void ShowPage(VisualElement button){
            if (button == _pageControls) OpenControls();
            else OpenGraphics();
        }

        private void EnterPage(){
            List<List<VisualElement>> rows = Rows();
            VisualElement left = OnControls ? _controlsAt : _graphicsAt;
            int first = OnControls ? 1 : 0; // not on the buttons above the keys
            if (left == null || !rows.Exists(row => row.Contains(left))) left = rows.Count > first ? Landing(rows[first]) : null;
            _host.Focus.Want(left);
        }

        /// <summary>From inside the page back to the line of pages. False when the focus is not in a page.</summary>
        private bool LeavePage(){
            VisualElement at = _host.Focus.Current;
            if (at == null || !_menuSettings.Contains(at) || at == _settingsBack || at == _pageGraphics || at == _pageControls) return false;
            ToPages(at).Focus();
            return true;
        }

        private VisualElement ToPages(VisualElement from){
            if (OnControls) _controlsAt = from;
            else _graphicsAt = from;
            return PageButton;
        }

        private VisualElement WalkPage(NavigationMoveEvent evt, VisualElement at){
            List<List<VisualElement>> rows = Rows();
            int row = rows.FindIndex(r => r.Contains(at));
            if (row < 0) return PageButton;
            int down = Vertical(evt), side = Sideways(evt);
            if (down != 0){
                row += down;
                return row >= 0 && row < rows.Count ? Landing(rows[row]) : null;
            }

            if (at is SliderInt slider){
                slider.value += side;
                return null;
            }

            VisualElement to = Next(rows[row], at, side);
            if (to == null) return side < 0 ? ToPages(at) : null;
            if (IsKey(to)) _keyColumn = rows[row].FindAll(IsKey).IndexOf(to);
            return to;
        }

        /// <summary>Where a way up or down arrives: the key of the same column, the choice that is on, or the row's first control.</summary>
        private VisualElement Landing(List<VisualElement> row){
            List<VisualElement> controls = row.FindAll(stop => !IsReset(stop));
            if (controls.Count == 0) return row[0];
            if (IsKey(controls[0])) return controls[UnityEngine.Mathf.Min(_keyColumn, controls.Count - 1)];
            return controls.Find(stop => stop.ClassListContains("t--on")) ?? controls[0];
        }

        private static bool IsKey(VisualElement stop) => stop.ClassListContains("key");
        private static bool IsReset(VisualElement stop) => stop.ClassListContains("kr__reset");

        /// <summary>The rows of the open page that have something to go to, each from left to right.</summary>
        private List<List<VisualElement>> Rows(){
            List<List<VisualElement>> rows = new();
            if (OnControls) AddRow(Stops(_controlsOverview, _controlsReset));
            foreach (VisualElement row in (OnControls ? _controlsList : _graphicsList).Children()){
                List<VisualElement> stops = row.Query<VisualElement>().Where(e => e is Button or SliderInt).ToList().FindAll(CanHave);
                AddRow(stops);
            }

            return rows;

            void AddRow(List<VisualElement> stops){
                if (stops.Count > 0) rows.Add(stops);
            }
        }
    }
}
