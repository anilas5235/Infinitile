using System;
using System.Collections.Generic;
using Saves;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     The small windows over the menu: a new world, another name, deleting, and what the player should know before a world
    ///     is opened. One at a time; the focus stays inside, and the menu key closes it. One that could not do its work stays
    ///     and says why.
    /// </summary>
    public sealed partial class MainMenuController{
        private const int LongestSeed = 64, MissingShown = 8;

        private VisualElement _window; // the open one
        private VisualElement _newWindow, _renameWindow, _deleteWindow, _checkWindow;
        private TextField _newName, _newSeed, _renameName;
        private Label _newProblem, _renameProblem, _deleteProblem, _deleteTitle, _deleteText, _checkTitle, _checkMissing, _checkChanged, _checkPlayText;
        private VisualElement _checkList;
        private Button _deleteCancel, _checkPlay;
        private VisualElement _before; // had the focus before the window came
        private TextField _typeHere;   // takes the focus and its text is marked, once it is drawn
        private (string Folder, WorldCheck Check) _asked; // the world the window is about; the list may have another one picked by now
        private bool _enterCounts;     // the Enter that opened the window was let go of
        private bool _done;            // the window's button was pressed: a second press does nothing

        private bool Typing => _window != null && (_window == _newWindow || _window == _renameWindow);

        private void BindWindows(){
            _newWindow = Window("ask-new");
            _newName = Field("new-name", WorldFolders.LongestName, MakeNew);
            _newSeed = Field("new-seed", LongestSeed, MakeNew);
            _newSeed.textEdition.placeholder = "Random";
            _newSeed.textEdition.hidePlaceholderOnFocus = false;
            _newProblem = _root.Q<Label>("new-problem");
            On("new-cancel", CloseWindow);
            On("new-create", MakeNew);
            AddGlyph(_root, "new-create-icon", GlyphKind.Check, ApplyInk);

            _renameWindow = Window("ask-rename");
            _renameName = Field("rename-name", WorldFolders.LongestName, Rename);
            _renameProblem = _root.Q<Label>("rename-problem");
            On("rename-cancel", CloseWindow);
            On("rename-do", Rename);
            AddGlyph(_root, "rename-do-icon", GlyphKind.Check, ApplyInk);

            _deleteWindow = Window("ask-delete");
            _deleteTitle = _root.Q<Label>("delete-title");
            _deleteText = _root.Q<Label>("delete-text");
            _deleteProblem = _root.Q<Label>("delete-problem");
            _deleteCancel = On("delete-cancel", CloseWindow);
            On("delete-do", Delete);
            AddGlyph(_root, "delete-do-icon", GlyphKind.Bin, Paper);

            _checkWindow = Window("ask-check");
            _checkTitle = _root.Q<Label>("check-title");
            _checkMissing = _root.Q<Label>("check-missing");
            _checkList = _root.Q("check-list");
            _checkChanged = _root.Q<Label>("check-changed");
            _checkPlayText = _root.Q<Label>("check-play-text");
            On("check-back", CloseWindow);
            _checkPlay = On("check-play", PlayAnyway);
            AddGlyph(_root, "check-icon", GlyphKind.Warning, Accent);
            AddGlyph(_root, "check-play-icon", GlyphKind.Play, Ink);
        }

        private VisualElement Window(string name){
            VisualElement window = _root.Q(name);
            window.RegisterCallback<NavigationMoveEvent>(WalkWindow, TrickleDown.TrickleDown);
            Show(window, false);
            return window;
        }

        private Button On(string name, Action clicked){
            Button button = _root.Q<Button>(name);
            button.clicked += clicked;
            return button;
        }

        /// <summary>A line to type in; Enter does what the window's button does, but not the one that opened the window and is still held.</summary>
        private TextField Field(string name, int longest, Action enter){
            TextField field = _root.Q<TextField>(name);
            field.maxLength = longest;
            field.RegisterCallback<KeyDownEvent>(evt => {
                bool key = evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter;
                if (!key && evt.character is not ('\n' or '\r')) return;
                evt.StopImmediatePropagation();
                field.focusController?.IgnoreEvent(evt);
                if (key && !evt.altKey && _enterCounts) enter(); // with Alt it switches full screen
            }, TrickleDown.TrickleDown);
            return field;
        }

        /// <param name="about">The world it is about, and what was found out of it; none for a new one.</param>
        private void OpenWindow(VisualElement window, TextField type, Button focus = null, (string Folder, WorldCheck Check) about = default){
            CloseWindow();
            _before = _focus.Current;
            _window = window;
            _done = false;
            _enterCounts = false;
            _asked = about;
            Say(_gone, null);
            _typeHere = type;
            _focus.Want(focus);
            Show(window, true);
            if (type != null) type.schedule.Execute(TypeHere);
        }

        private void TypeHere(){
            if (_typeHere == null) return;
            _typeHere.Focus();
            _typeHere.SelectAll();
            _typeHere = null;
        }

        private void CloseWindow(){
            if (_window == null) return;
            Show(_window, false);
            _window = null;
            _typeHere = null;
            _focus.Want(_before is Button{ panel: not null } button ? button : FirstOf(_page));
        }

        /// <summary>The ways through the window go round, with all four keys; in a line of text left and right move the caret.</summary>
        private void WalkWindow(NavigationMoveEvent evt){
            if (_window == null) return;
            FocusController focus = _root.focusController;
            List<VisualElement> stops = _window.Query<VisualElement>().Where(e => e is Button or TextField).ToList().FindAll(MenuFocus.CanHave);
            VisualElement focused = focus?.focusedElement as VisualElement;
            int at = stops.FindIndex(e => e == focused || (focused != null && e.Contains(focused)));
            int down = MenuFocus.Vertical(evt), side = MenuFocus.Sideways(evt);
            bool writes = at >= 0 && stops[at] is TextField && (side != 0 || LetterHeld);
            MenuFocus.Go(evt, writes || stops.Count == 0 ? null : at < 0 ? stops[0] : MenuFocus.Round(evt, stops, stops[at], down + side));
        }

        /// <summary>Unity takes W, A, S and D for arrows as well; in a line of text they are letters.</summary>
        private static bool LetterHeld => Keyboard.current is{ } keys && (keys.wKey.isPressed || keys.aKey.isPressed || keys.sKey.isPressed || keys.dKey.isPressed);

        private static bool EnterHeld => Keyboard.current is{ } keys && (keys.enterKey.isPressed || keys.numpadEnterKey.isPressed);

        private static void Say(Label problem, string why){
            problem.text = why ?? "";
            Show(problem, why != null);
        }

        // ── A new world ──────────────────────────────────────────────────────

        private void AskNew(){
            List<string> taken = new();
            if (_entries != null)
                foreach (WorldEntry world in _entries) taken.Add(world.Name);
            _newName.SetValueWithoutNotify(WorldFolders.FreeName(taken));
            _newSeed.SetValueWithoutNotify("");
            Say(_newProblem, null);
            OpenWindow(_newWindow, _newName);
        }

        private void MakeNew(){
            if (_done || _window != _newWindow) return;
            _done = true;
            string why = MakeAndPlay(_newName.value, _newSeed.value);
            Say(_newProblem, why);
            _done = why == null;
            if (_done) CloseWindow();
        }

        // ── Another name ─────────────────────────────────────────────────────

        private void AskRename(){
            if (Picked is not{ } world) return;
            _renameName.SetValueWithoutNotify(world.Name);
            Say(_renameProblem, null);
            OpenWindow(_renameWindow, _renameName, about: (world.Folder, null));
        }

        private void Rename(){
            if (_window != _renameWindow) return;
            Change(_renameProblem, world => WorldFolders.Rename(world.Folder, _renameName.value));
        }

        // ── Delete ───────────────────────────────────────────────────────────

        private void AskDelete(){
            if (Picked is not{ } world) return;
            _deleteTitle.text = $"Delete \"{world.Name}\"?";
            _deleteText.text = world.State switch{
                WorldState.Damaged => "This world is damaged. Once deleted it is gone for good, also for a later version of the game that might repair it.",
                WorldState.Ready => $"You played it for {Played(world.PlayedSeconds)}. Everything you built in it will be gone for good.",
                _ => "Everything you built in it will be gone for good."
            };
            Say(_deleteProblem, null);
            OpenWindow(_deleteWindow, null, _deleteCancel, (world.Folder, null)); // nobody deletes a world by pressing Enter twice
        }

        private static string Played(double seconds){
            string time = WorldTexts.Duration(seconds);
            return char.ToLowerInvariant(time[0]) + time[1..];
        }

        private void Delete(){
            if (_window != _deleteWindow) return;
            int at = _entries.FindIndex(world => world.Folder == _asked.Folder);
            if (!Change(_deleteProblem, world => WorldFolders.Delete(Folder, world.Folder))) return;
            _entries.RemoveAt(at);
            _picked = _entries.Count > 0 ? _entries[Mathf.Min(at, _entries.Count - 1)].Folder : null;
            RefreshList();
            _focus.Want(FirstOf(Page.Worlds));
        }

        /// <summary>Changes the world of the window and reads the list again. False when it did not work: the window says why.</summary>
        private bool Change(Label problem, Action<WorldEntry> change){
            if (_entries?.Find(entry => entry.Folder == _asked.Folder) is not{ } world) return false;
            try{
                FinishReading();
                change(world);
            }
            catch (WorldNotOpenedException e){
                Say(problem, e.Message);
                ReadWorlds(); // it may be gone
                return false;
            }

            CloseWindow();
            ReadWorlds();
            return true;
        }

        // ── Before a world is opened ─────────────────────────────────────────

        /// <summary>Blocks are missing (DEC-1352), or new land will look different (DEC-1353), or both.</summary>
        private void AskCheck(string folder, WorldCheck check){
            int missing = check.MissingVoxels.Count;
            _checkTitle.text = missing switch{
                0 => "The terrain has changed",
                1 => "1 kind of block is missing",
                _ => $"{missing} kinds of block are missing"
            };
            _checkMissing.text = missing == 1
                ? "This version of the game does not have it. Pink blocks stand in its place, and turn back once the game has it again."
                : "This version of the game does not have them. Pink blocks stand in their place, and turn back once the game has them again.";
            Show(_checkMissing, missing > 0);
            Show(_checkList, missing > 0);
            _checkList.Clear();
            for (int i = 0; i < missing && (i < MissingShown || missing == MissingShown + 1); i++) _checkList.Add(Text(WorldTexts.Block(check.MissingVoxels[i]), "ask__entry"));
            if (missing > MissingShown + 1) _checkList.Add(Text($"and {missing - MissingShown} more", "ask__entry"));
            _checkChanged.text = (missing > 0 ? "The terrain has changed too: this" : "This") +
                                 " version of the game makes land in a new way. What you built stays, with the land around it. Where old and new land meet you may see a hard edge.";
            Show(_checkChanged, check.GeneratorChanged);
            _checkPlayText.text = missing > 0 ? "Play anyway" : "Play";
            OpenWindow(_checkWindow, null, _checkPlay, (folder, check));
        }

        private void PlayAnyway(){
            if (_done || _window != _checkWindow) return;
            _done = true;
            (string folder, WorldCheck check) = _asked;
            CloseWindow();
            if (_entries?.Find(world => world.Folder == folder) is{ } entry) Play(entry, check);
        }
    }
}
