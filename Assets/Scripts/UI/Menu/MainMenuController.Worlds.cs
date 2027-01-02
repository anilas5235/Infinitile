using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Engine.Scripts.Commands;
using Saves;
using UnityEngine;
using UnityEngine.UIElements;
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     The list of the saved worlds, the one played last on top, and beside it what the game knows of the picked one. A
    ///     world that cannot be played stays in the list with the reason. The list is read on another thread, again after every
    ///     change and when the window comes back to the front.
    /// </summary>
    public sealed partial class MainMenuController{
        private const int FirstRead = 200; // milliseconds the title waits for the list, so that it does not change before the eyes

        private readonly List<(WorldEntry World, Button Row)> _rows = new();
        private List<WorldEntry> _entries; // null until the first list is there
        private Task<List<WorldEntry>> _reading;
        private bool _readAgain;
        private string _picked;   // the folder of the picked world
        private (string Folder, string Why) _refusal; // what opening said last, for a world whose files look well
        private int _checkFrame = -1;  // when the terrain's age is looked up: once the page is drawn
        private bool _ages;
        private ScrollView _list;
        private VisualElement _pane, _block, _facts, _actions;
        private BlockIcon _blockIcon;
        private Label _worldName, _why, _nothing, _gone;
        private Button _play, _rename, _delete, _new, _worldsBack;

        /// <summary>The folder with the worlds; null where this run keeps none.</summary>
        private static string Folder => SaveFolder.Find();

        /// <summary>The list on the screen may be old: the files are being read.</summary>
        internal bool Reading => _reading != null;

        private void BindWorlds(){
            _list = _root.Q<ScrollView>("worlds-list");
            _pane = _root.Q("worlds-pane");
            _block = _root.Q("world-block");
            _worldName = _root.Q<Label>("world-name");
            _facts = _root.Q("world-facts");
            _why = _root.Q<Label>("world-why");
            _nothing = _root.Q<Label>("worlds-nothing");
            _gone = _root.Q<Label>("worlds-gone");
            _actions = _root.Q("world-actions");
            _play = _root.Q<Button>("world-play");
            _rename = _root.Q<Button>("world-rename");
            _delete = _root.Q<Button>("world-delete");
            _new = _root.Q<Button>("worlds-new");
            _worldsBack = _root.Q<Button>("worlds-back");
            _block.Clear();
            _blockIcon = new BlockIcon();
            _blockIcon.AddToClassList("pane__block");
            _block.Add(_blockIcon);
            AddGlyph(_root, "worlds-back-icon", GlyphKind.Back, Paper);
            AddGlyph(_root, "worlds-new-icon", GlyphKind.Plus, ApplyInk);
            AddGlyph(_root, "world-rename-icon", GlyphKind.Pen, Paper);
            AddGlyph(_root, "world-delete-icon", GlyphKind.Bin, ExitRed);
            _play.clicked += PlayPicked;
            _rename.clicked += AskRename;
            _delete.clicked += AskDelete;
            _new.clicked += AskNew;
            _worldsBack.clicked += OpenTitle;
            _worldsPage.RegisterCallback<NavigationMoveEvent>(WalkWorlds, TrickleDown.TrickleDown);
        }

        private void UnbindWorlds(){
            _reading = null; // it writes nothing, so it may run out
            _entries = null;
            _rows.Clear();
        }

        // ── Reading ──────────────────────────────────────────────────────────

        private void ReadWorldsFirst(){
            ReadWorlds();
            ((IAsyncResult)_reading).AsyncWaitHandle.WaitOne(FirstRead);
            TakeWorlds();
        }

        private void ReadWorlds(){
            if (_reading != null){
                _readAgain = true;
                return;
            }

            string saves = Folder;
            WorldList.Prepare();
            _reading = Task.Run(() => WorldList.Read(saves));
        }

        private void TakeWorlds(){
            if (_reading is not{ IsCompleted: true }){
                if (_checkFrame >= 0 && Time.frameCount >= _checkFrame) LookUpAges();
                return;
            }

            Task<List<WorldEntry>> read = _reading;
            _reading = null;
            if (_readAgain){ // what it read may be old already
                _readAgain = false;
                ReadWorlds();
                return;
            }

            if (read.IsFaulted) Debug.LogException(read.Exception!.GetBaseException());
            bool first = _entries == null;
            string on = _window != null && _asked.Folder != null ? _asked.Folder : _picked;
            WorldEntry before = _entries?.Find(world => world.Folder == on);
            _entries = read.IsFaulted ? _entries ?? new List<WorldEntry>() : read.Result;
            if (_page == Page.Title && first) OpenTitle();
            else if (_page == Page.Title) RefreshTitle();
            else RefreshList();
            if (before != null && !_entries.Exists(world => world.Folder == before.Folder)) SayGone(before);
        }

        /// <summary>
        ///     The world the player was on has left the list, as another program took it away. A window about it closes, and the
        ///     focus goes to the list and not to a button, where it would be one for another world.
        /// </summary>
        private void SayGone(WorldEntry gone){
            bool asked = _window != null && _asked.Folder == gone.Folder;
            if (asked) CloseWindow();
            if (asked && _page == Page.Title) OpenWorlds();
            if (_page != Page.Worlds) return;
            if (_window == null) _focus.Want(FirstOf(Page.Worlds));
            Say(_gone, $"\"{gone.Name}\" is no longer there");
        }

        /// <summary>Waits for a list that is being read, as it looks into the files that are to be changed now.</summary>
        private void FinishReading(){
            if (_reading != null) ((IAsyncResult)_reading).AsyncWaitHandle.WaitOne();
        }

        // ── The page ─────────────────────────────────────────────────────────

        private void OpenWorlds(){
            Go(Page.Worlds);
            ReadWorlds();
            RefreshList();
            _focus.Want(FirstOf(Page.Worlds));
            if (!_ages) _checkFrame = Time.frameCount + 2;
        }

        private WorldEntry Picked => _entries?.Find(world => world.Folder == _picked);

        private Button PickedRow(){
            foreach ((WorldEntry world, Button row) in _rows)
                if (world.Folder == _picked) return row;
            return null;
        }

        private void RefreshList(){
            bool onRow = _rows.Exists(r => r.Row == _focus.Current || r.Row == _focus.Wanted);
            _rows.Clear();
            _list.Clear();
            bool any = HasWorlds;
            Show(_nothing, _entries != null && !any);
            Show(_list, any);
            if (any){
                if (Picked == null) _picked = _entries[0].Folder;
                foreach (WorldEntry world in _entries){
                    Button row = Row(world);
                    _list.Add(row);
                    _rows.Add((world, row));
                }
            }

            RefreshPane();
            if (onRow) _focus.Want(FirstOf(Page.Worlds));
        }

        /// <summary>
        ///     Up and down go through the worlds, and above the first are New world and, left of it, Back. Right leads from a world
        ///     to what can be done with it, and there up and down go round all of that. Rename and Delete stand side by side, so
        ///     right and left go between them too; left of them and of Play is the same world again.
        /// </summary>
        private void WalkWorlds(NavigationMoveEvent evt){
            VisualElement at = _focus.Current, to;
            int down = MenuFocus.Vertical(evt), side = MenuFocus.Sideways(evt);
            List<VisualElement> head = MenuFocus.Stops(_worldsBack, _new), pane = MenuFocus.Stops(_play, _rename, _delete);
            if (pane.Contains(at)){
                to = MenuFocus.Next(MenuFocus.Stops(_rename, _delete), at, side) ?? (side < 0 ? PickedRow() : MenuFocus.Round(evt, pane, at, down));
            }
            else if (head.Contains(at)) to = down > 0 ? PickedRow() : MenuFocus.Next(head, at, side);
            else if (side > 0) to = pane.Count > 0 ? pane[0] : null;
            else to = MenuFocus.Next(_rows.ConvertAll<VisualElement>(r => r.Row), at, down) ?? (down < 0 ? _new : null);
            MenuFocus.Go(evt, to);
        }

        private Button Row(WorldEntry world){
            bool playable = world.State == WorldState.Ready;
            Button row = PlainButton(new Button());
            row.AddToClassList("world");
            row.EnableInClassList("world--bad", !playable);
            row.EnableInClassList("world--on", world.Folder == _picked);
            BlockIcon icon = new();
            icon.AddToClassList("world__block");
            WorldBlocks.Show(icon, world.Folder, playable);
            row.Add(icon);
            VisualElement texts = Box("world__texts", row);
            texts.Add(Text(world.Name, "world__name"));
            texts.Add(Text(Played(world), "world__when"));
            string state = WorldTexts.State(world);
            if (state != null){
                VisualElement chip = Box("state " + (world.State == WorldState.InUse ? "state--used" : "state--bad"), row);
                Box("state__icon", chip).Add(new HudGlyph(world.State == WorldState.InUse ? GlyphKind.Lock : GlyphKind.Warning, world.State == WorldState.InUse ? Accent : ExitRed));
                chip.Add(Text(state, "state__text"));
            }
            else if (_ages && WorldCheck.IsOlder(world, engine.WorldGen)) Box("state", row).Add(Text("Older terrain", "state__text"));

            row.RegisterCallback<FocusEvent>(_ => Pick(world.Folder));
            row.RegisterCallback<ClickEvent>(evt => {
                Pick(world.Folder);
                if (evt.clickCount == 2) PlayPicked();
            });
            row.RegisterCallback<NavigationSubmitEvent>(_ => {
                Pick(world.Folder);
                if (_play.enabledSelf) _focus.Want(_play); // and never to Delete
            });
            return row;
        }

        private static string Played(WorldEntry world) => WorldTexts.Played(world.LastPlayed.ToLocalTime(), DateTime.Now);

        private void Pick(string folder){
            if (_picked == folder) return;
            _picked = folder;
            Say(_gone, null);
            foreach ((WorldEntry world, Button row) in _rows) row.EnableInClassList("world--on", world.Folder == folder);

            RefreshPane();
        }

        /// <summary>What is known of the picked world, and what can be done with it.</summary>
        private void RefreshPane(){
            WorldEntry world = Picked;
            Show(_pane, world != null);
            if (world == null) return;
            bool playable = world.State == WorldState.Ready;
            WorldBlocks.Show(_blockIcon, world.Folder, playable);
            _worldName.text = world.Name;
            _facts.Clear();
            Fact("Last played", Played(world));
            if (world.Seed != null){
                Fact("Play time", WorldTexts.Duration(world.PlayedSeconds));
                Fact("Seed", world.Seed);
            }

            string why = world.Sentence ?? (_refusal.Folder == world.Folder ? _refusal.Why : null);
            _why.text = why ?? "";
            Show(_why, why != null);
            _play.SetEnabled(playable);
            _play.EnableInClassList("big--accent", playable);
            _play.EnableInClassList("big--off", !playable);
            AddGlyph(_root, "world-play-icon", GlyphKind.Play, playable ? Ink : OffGrey);
            _rename.visible = playable; // Delete stays where it is and as small as it is
            Show(_actions, world.State != WorldState.InUse);
        }

        private void Fact(string what, string value){
            VisualElement line = Box("fact", _facts);
            line.Add(Text(what, "fact__what"));
            line.Add(Text(value, "fact__value"));
        }

        /// <summary>Which worlds are of an older terrain. What the settings add up to takes a moment, so the page is drawn before.</summary>
        private void LookUpAges(){
            _checkFrame = -1;
            _ages = true;
            if (!HasWorlds) return;
            WorldCheck.IsOlder(_entries[0], engine.WorldGen);
            if (_page == Page.Worlds) RefreshList();
        }

        // ── Play ─────────────────────────────────────────────────────────────

        private void PlayPicked(){
            if (Picked is{ State: WorldState.Ready } world) Play(world);
        }

        private void Play(WorldEntry world, WorldCheck seen = null){
            FinishReading();
            _refusal = default;
            OpenWorld(world.Folder, world.Name, "Opening the world", () => WorldOpener.Take(world.Folder, world.Name, engine.WorldGen, seen));
        }

        /// <summary>Shows the opening picture and hands over to it. What comes back stands in the list.</summary>
        private void OpenWorld(string folder, string world, string what, Func<WorldCheck> take){
            _root.SetEnabled(false); // it goes on behind the picture, and no key counts there
            WorldOpening.Begin(_document, openingPage, displayFont, world, what, icon => WorldBlocks.Show(icon, folder, true), take, why => {
                _root.SetEnabled(true);
                _picked = folder;
                _refusal = (folder, why.Message);
                OpenWorlds();
            }, check => {
                _root.SetEnabled(true);
                _picked = folder;
                AskCheck(folder, check);
            });
        }

        /// <summary>Makes the world and opens it. A sentence when it could not be made, else null.</summary>
        private string MakeAndPlay(string name, string seed){
            string saves = Folder;
            if (saves == null){ // the Editor, as long as it is not told to keep worlds
                int number = WorldFolders.Seed(seed);
                OpenWorld(null, name.Trim().Length > 0 ? name.Trim() : "World 1", "Making the world", () => {
                    WorldOpener.TakeUnsaved(number);
                    return null;
                });
                return null;
            }

            try{
                FinishReading();
                WorldSession session = WorldFolders.Create(saves, name, seed, OldMarks);
                OpenWorld(session.Folder, session.Name, "Making the world", () => WorldOpener.Take(session, engine.WorldGen, null));
                return null;
            }
            catch (WorldNotOpenedException e){
                return e.Message;
            }
        }

        /// <summary>The console's marks were kept by the seed before there were worlds; a new one with that seed gets them.</summary>
        private static string OldMarks(int seed){
            string key = CommandMarks.KeyPrefix + seed;
            return PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;
        }
    }
}
