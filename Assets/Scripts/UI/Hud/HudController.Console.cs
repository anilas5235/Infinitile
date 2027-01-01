using System;
using System.Collections.Generic;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.World;
using Player;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     The command console (Console key, T; typing "/" opens it with the "/" in the line): an input line that shows
    ///     the completion inline, as grey text after what is typed, a one-line hint under it (the usage of the command
    ///     being typed, the parameter being typed marked, and what the command does), and the output above it. Tab, or
    ///     Right at the end of the line, puts the grey text in (Tab again: the next item), Up and Down step through the
    ///     entered lines, the mouse wheel and Page Up and Page Down scroll the output, Enter runs the line and closes the
    ///     console unless the command failed, Menu (Esc) closes it. Keys typed into the line never
    ///     trigger game actions. Closed, the newest output lines stay for a few seconds and fade out. The commands come
    ///     from <see cref="CommandRegistry.Default" />.
    /// </summary>
    public partial class HudController{
        /// <summary>Output lines shown above the input line.</summary>
        private const int ConsoleShownLines = 10;

        /// <summary>Output lines one step of the mouse wheel scrolls.</summary>
        private const int ConsoleWheelLines = 3;

        /// <summary>Seconds a closed console keeps a new line fully shown, and when it is gone.</summary>
        private const float ConsoleFadeStart = 7f, ConsoleFadeEnd = 8f;

        private readonly List<Label> _conLines = new();
        private VisualElement _con, _conBar, _conGhost, _conHint, _conLog, _conThumb, _conTrack, _conUsage;
        private Label _conAbout, _conCount, _conGhostRest, _conGhostTyped;
        private CommandConsole _console;
        private VoxelWorld _consoleWorld;
        private InputAction _consoleAction;
        private bool _consoleOpen, _conFading, _slashTyped;
        private TextField _conField;
        private int _conFocusFrame = -1;

        /// <summary>Output lines the open console is scrolled up from the newest.</summary>
        private int _conScroll;

        /// <summary>Wheel movement not yet scrolled, in notches.</summary>
        private float _conWheel;

        private TextElement _conText;
        private EventCallback<GeometryChangedEvent> _conGhostLayout;
        private bool _conHintFailed;
        private Keyboard _conKeyboard;

        // ── Build ────────────────────────────────────────────────────────────

        private void BindConsole(){
            _con = Root.Q("console");
            if (_con == null) return;
            _conLog = Root.Q("con-log");
            _conHint = Root.Q("con-hint");
            _conUsage = Root.Q("con-usage");
            _conAbout = Root.Q<Label>("con-about");
            _conCount = Root.Q<Label>("con-count");
            _conBar = Root.Q("con-bar");
            _conField = Root.Q<TextField>("con-field");
            _conField.textSelection.selectAllOnFocus = false;
            _conField.textSelection.selectAllOnMouseUp = false;
            BuildConsoleGhost();

            _console ??= new CommandConsole(CommandRegistry.Default, () => Time.unscaledTime){
                World = new VoxelWorldCommands(), Storage = new ConsoleStore()
            };
            _console.SetService<ICommandInventory>(inventory);
            _console.SetService<ICommandHud>(this);
            _console.LinesChanged += OnConsoleLinesChanged;
            EnsureConsoleServices();
            CommandConsole.Active = _console;
            _consoleWorld = VoxelWorld.Instance;
            if (_consoleWorld){
                _consoleWorld.DrawDistanceChanged += OnWorldRebuilt;
                _consoleWorld.EditsDropped += _console.ForgetEdits;
            }

            _conLog.Clear();
            _conLines.Clear();
            for (int i = 0; i < ConsoleShownLines; i++){
                Label line = new(){ pickingMode = PickingMode.Ignore, enableRichText = false };
                line.AddToClassList("con__line");
                _conLog.Add(line);
                _conLines.Add(line);
            }

            // where the shown lines are among all lines, beside the log while there are more than fit
            _conTrack = new VisualElement{ name = "con-track", pickingMode = PickingMode.Ignore };
            _conTrack.AddToClassList("con__track");
            _conThumb = new VisualElement{ name = "con-thumb", pickingMode = PickingMode.Ignore };
            _conThumb.AddToClassList("con__thumb");
            _conTrack.Add(_conThumb);
            _conLog.Add(_conTrack);

            _conField.RegisterValueChangedCallback(OnConsoleChanged);
            _conField.RegisterCallback<KeyDownEvent>(OnConsoleKeyDown, TrickleDown.TrickleDown);
            _conField.RegisterCallback<NavigationMoveEvent>(OnConsoleNavigate, TrickleDown.TrickleDown);
            _conField.RegisterCallback<FocusOutEvent>(OnConsoleFocusOut);
            _conKeyboard = Keyboard.current;
            if (_conKeyboard != null) _conKeyboard.onTextInput += OnConsoleTextInput;

            _consoleOpen = false;
            Show(_conBar, false);
            Show(_conHint, false);
            RefreshConsoleLog();
        }

        /// <summary>
        ///     The inline completion: a row over the field's text, in its input box (so it has the text's font), of an
        ///     invisible copy of the typed text and the rest of the item in grey.
        /// </summary>
        private void BuildConsoleGhost(){
            // beside the text element in the input box, not in it: a text element with children is sized by them, not
            // by its text, and the text is cut away
            VisualElement input = _conField.Q(className: TextField.inputUssClassName);
            TextElement text = _conText = input.Q<TextElement>();
            input.Q("con-ghost")?.RemoveFromHierarchy();
            _conGhost = new VisualElement{ name = "con-ghost", pickingMode = PickingMode.Ignore };
            _conGhost.AddToClassList("con__ghost");
            _conGhostTyped = new Label{ name = "con-ghost-typed", pickingMode = PickingMode.Ignore, enableRichText = false };
            _conGhostTyped.AddToClassList("con__ghost-typed");
            _conGhostRest = new Label{ name = "con-ghost-rest", pickingMode = PickingMode.Ignore, enableRichText = false };
            _conGhostRest.AddToClassList("con__ghost-rest");
            _conGhost.Add(_conGhostTyped);
            _conGhost.Add(_conGhostRest);
            input.Add(_conGhost);
            // over the text, which is drawn inside the element's border and padding
            _conGhostLayout = _ => {
                IResolvedStyle s = text.resolvedStyle;
                _conGhost.style.left = text.layout.x + s.borderLeftWidth + s.paddingLeft;
                _conGhost.style.top = text.layout.y + s.borderTopWidth + s.paddingTop;
            };
            text.RegisterCallback(_conGhostLayout);
            Show(_conGhost, false);
        }

        private void UnbindConsole(){
            if (_con == null) return;
            if (_consoleOpen) SetConsole(false);
            if (CommandConsole.Active == _console) CommandConsole.Active = null;
            if (_consoleWorld){
                _consoleWorld.DrawDistanceChanged -= OnWorldRebuilt;
                _consoleWorld.EditsDropped -= _console.ForgetEdits;
            }

            _consoleWorld = null;
            _console.LinesChanged -= OnConsoleLinesChanged;
            _conField.UnregisterValueChangedCallback(OnConsoleChanged);
            _conField.UnregisterCallback<KeyDownEvent>(OnConsoleKeyDown, TrickleDown.TrickleDown);
            _conField.UnregisterCallback<NavigationMoveEvent>(OnConsoleNavigate, TrickleDown.TrickleDown);
            _conField.UnregisterCallback<FocusOutEvent>(OnConsoleFocusOut);
            if (_conGhostLayout != null) _conText?.UnregisterCallback(_conGhostLayout);
            _conGhostLayout = null;
            if (_conKeyboard != null) _conKeyboard.onTextInput -= OnConsoleTextInput;
            _conKeyboard = null;
        }

        /// <summary>The cells of a running edit are not loaded any more, whoever changed the draw distance.</summary>
        private void OnWorldRebuilt(int drawDistance){
            _console.StopEdit();
        }

        // ── Open, close ──────────────────────────────────────────────────────

        /// <summary>Opens the console with "/" in the line when "/" was typed, else on the Console key.</summary>
        private bool ConsoleOpenPressed(out string text){
            text = _slashTyped ? "/" : "";
            return _slashTyped || Pressed(_consoleAction);
        }

        /// <summary>
        ///     A "/" typed while the console is closed opens it (any keyboard layout; HandleInput decides), unless the player
        ///     gave the key that types it another action.
        /// </summary>
        private void OnConsoleTextInput(char character){
            if (character != '/' || _consoleOpen) return;
            foreach (KeyEntry entry in KeyBindings.Entries)
                for (int slot = 0; slot < entry.Row.Slots; slot++)
                    if (KeyNames.Character(entry.Row[slot]) == '/' && entry.Row.Id != "Hud/Console") return;
            _slashTyped = true;
        }

        /// <summary>Opens the console with an empty line, or closes it (also by message, for tests).</summary>
        /// <summary>The player and the clock for the commands, once they are in the scene.</summary>
        private void EnsureConsoleServices(){
            if (_console.Player == null){
                PlayerManager player = FindFirstObjectByType<PlayerManager>();
                if (player) _console.Player = new PlayerCommands(player);
            }

            if (_console.GetService<ICommandClock>() == null){
                DayNightCycle cycle = FindFirstObjectByType<DayNightCycle>();
                if (cycle) _console.SetService<ICommandClock>(new DayNightClock(cycle));
            }
        }

        private void SetConsole(bool open){
            ShowConsole(open, "");
        }

        /// <summary>Opens or closes the console; while it is open the cursor is free and the player's input is off.</summary>
        private void ShowConsole(bool open, string text){
            if (_con == null || open == _consoleOpen) return;
            _consoleOpen = open;
            _conScroll = 0;
            _conWheel = 0f;
            SetPlayerInput(!open);
            Show(_conBar, open);
            if (open){
                EnsureConsoleServices();
                _console.ResetCompletion();
                _conField.SetValueWithoutNotify(text ?? "");
                // a frame later, so the key that opened the console is not typed into the line
                _conFocusFrame = Time.frameCount + 1;
            }
            else{
                _closedFrame = Time.frameCount;
                _conFocusFrame = -1;
                _conField.Blur();
                _conField.SetValueWithoutNotify("");
            }

            RefreshSuggestions();
            RefreshConsoleLog();
            UpdateLayers();
        }

        /// <summary>The focus a frame after opening, the fading lines of the closed console, and the wheel of the open one.</summary>
        private void UpdateConsole(){
            if (_con == null) return;
            if (_consoleOpen && _conFocusFrame >= 0 && Time.frameCount >= _conFocusFrame){
                _conFocusFrame = -1;
                _conField.Focus();
                CaretToEnd();
            }

            if (!_consoleOpen && _conFading) RefreshConsoleLog();
            if (_consoleOpen && Mouse.current != null){
                // one step per notch: touchpads and smooth wheels send small steps over many frames
                float notch = InputSystem.settings.scrollDeltaBehavior ==
                              InputSettings.ScrollDeltaBehavior.UniformAcrossAllPlatforms ? 1f : 120f;
                _conWheel += Mouse.current.scroll.ReadValue().y / notch;
                int notches = (int)_conWheel;
                if (notches != 0){
                    _conWheel -= notches;
                    ScrollConsole(notches * ConsoleWheelLines);
                }
            }
        }

        /// <summary>Scrolls the open console's output up (positive) or down by a number of lines (also by message, for tests).</summary>
        private void ScrollConsole(int lines){
            if (!_consoleOpen) return;
            _conScroll += lines;
            RefreshConsoleLog();
        }

        /// <summary>A click beside the line takes the focus away; it comes back a frame later.</summary>
        private void OnConsoleFocusOut(FocusOutEvent _){
            if (_consoleOpen && _conFocusFrame < 0) _conFocusFrame = Time.frameCount + 1;
        }

        // ── Keys ─────────────────────────────────────────────────────────────

        /// <summary>
        ///     Tab, Enter, Up and Down belong to the console, not to the text field or the focus. Each comes as a key
        ///     event and, for Tab and Enter, again as a character event; both are stopped.
        /// </summary>
        private void OnConsoleKeyDown(KeyDownEvent evt){
            if (!_consoleOpen) return;
            switch (evt.keyCode){
                case KeyCode.Tab:
                    SetConsoleText(_console.Tab(_conField.value));
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    if (!evt.altKey) SubmitConsole(_conField.value); // with Alt it switches full screen
                    break;
                case KeyCode.UpArrow:
                    SetConsoleText(_console.HistoryPrevious(_conField.value));
                    break;
                case KeyCode.DownArrow:
                    SetConsoleText(_console.HistoryNext(_conField.value));
                    break;
                case KeyCode.PageUp:
                    ScrollConsole(ConsoleShownLines - 1);
                    break;
                case KeyCode.PageDown:
                    ScrollConsole(1 - ConsoleShownLines);
                    break;
                case KeyCode.RightArrow:
                    // at the end of the line Right takes the grey text, elsewhere it moves the caret
                    if (_conGhostRest.text.Length == 0 || _conField.cursorIndex < _conField.value.Length) return;
                    SetConsoleText(_console.Tab(_conField.value));
                    break;
                default:
                    if (evt.character is not ('\t' or '\n' or '\r')) return;
                    break;
            }

            evt.StopImmediatePropagation();
        }

        /// <summary>Tab must not move the focus out of the line.</summary>
        private void OnConsoleNavigate(NavigationMoveEvent evt){
            if (_consoleOpen) evt.StopImmediatePropagation();
        }

        /// <summary>
        ///     Runs a line as Enter does: the console closes unless the command failed; then what did not run stays in
        ///     the line to be fixed (of a ";" chain the failed part and the parts after it, so the parts that ran do not
        ///     run again).
        /// </summary>
        private void SubmitConsole(string text){
            if (!_consoleOpen) return;
            _conScroll = 0;
            if (_console.Submit(text)){
                SetConsole(false);
                return;
            }

            string unrun = _console.Unrun;
            if (unrun != null && unrun != (text ?? "").Trim()) SetConsoleText(unrun);
            else RefreshSuggestions();
        }

        /// <summary>The Tab key, by message (tests).</summary>
        private void ConsoleTab(){
            if (_consoleOpen) SetConsoleText(_console.Tab(_conField.value));
        }

        private void OnConsoleChanged(ChangeEvent<string> evt){
            // the grey text's labels are inside the field, and their text changes bubble up to it
            if (evt.target != _conField) return;
            _console.ResetCompletion();
            RefreshSuggestions();
        }

        /// <summary>Puts text into the line without forgetting the Tab steps, caret at the end.</summary>
        private void SetConsoleText(string text){
            _conField.SetValueWithoutNotify(text ?? "");
            CaretToEnd();
            RefreshSuggestions();
        }

        private void CaretToEnd(){
            int end = _conField.value.Length;
            _conField.SelectRange(end, end);
            // the field may place the caret again while it takes the focus
            _conField.schedule.Execute(() => _conField.SelectRange(_conField.value.Length, _conField.value.Length));
        }

        // ── Inline completion and hint ───────────────────────────────────────

        /// <summary>
        ///     The grey text after the line (the rest of the item Tab puts in; none while Tab steps through items) and
        ///     the hint under it: the usage of the command being typed (or of the name Tab would complete), the parameter
        ///     being typed marked, what the command does, and which item Tab put in. The hint is hidden on an empty line.
        /// </summary>
        private void RefreshSuggestions(){
            if (_conHint == null) return;
            _conUsage.Clear();
            if (!_consoleOpen){
                Show(_conHint, false);
                Show(_conGhost, false);
                return;
            }

            string text = _conField.value;
            Show(_conHint, true);
            // the last command of a ";" chain
            CommandLine line = CommandLine.ParseLast(text, out _);
            if (text.Trim() == "/" || line.Tokens.Count == 0){
                SetGhost(text, "");
                _conHint.style.visibility = Visibility.Hidden;
                return;
            }

            try{
                RefreshHint(text, line);
            }
            catch (Exception e){
                // a broken parameter must not break typing: no hint, reported once
                SetGhost(text, "");
                _conHint.style.visibility = Visibility.Hidden;
                if (!_conHintFailed) Debug.LogException(e);
                _conHintFailed = true;
            }
        }

        private void RefreshHint(string text, CommandLine line){
            Completion active = _console.ActiveCompletion(text);
            // a single item was put in with a space after it: go on with what comes next
            if (active != null && active.Items.Count <= 1) active = null;
            Completion completion = active ?? _console.Suggest(text);
            IReadOnlyList<string> items = completion.Items;
            int on = active != null ? _console.CompletionIndex : -1;

            string ghost = "";
            if (active == null && items.Count > 0){
                string typed = text[completion.ReplaceStart..];
                if (items[0].Length > typed.Length && items[0].StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                    ghost = items[0][typed.Length..];
            }

            SetGhost(text, ghost);

            int marked = -1;
            if (_console.Registry.TryGet(line.CommandName, out ConsoleCommand command))
                marked = completion.Command == command ? completion.ParameterIndex : -1;
            else if (completion.Command != null || items.Count == 0 ||
                     !_console.Registry.TryGet(items[Math.Max(on, 0)], out command))
                command = null;

            _conHint.style.visibility = Visibility.Visible;
            _conAbout.EnableInClassList("con__about--error", command == null);
            if (command == null){
                _conAbout.text = $"Unknown command '{line.CommandName}'.";
                _conCount.text = "";
                Show(_conCount, false);
                return;
            }

            // the form of the words typed so far (fill's shape)
            IReadOnlyList<CommandParameter> parameters =
                command.ParametersFor(CommandCompleter.WordsUpTo(line.Tokens, line.Tokens.Count, ""));
            string[] usage = command.UsageFor(parameters).Split(' ');
            AddUsageWord(usage[0], "con__word--name");
            for (int i = 1; i < usage.Length; i++)
                AddUsageWord(usage[i], i - 1 == marked ? "con__word--on" : null);
            _conAbout.text = command.Description.Length > 0 ? "\u00b7  " + command.Description : "";
            _conCount.text = items.Count > 1 ? $"{Math.Max(on, 0) + 1}/{items.Count}" : "";
            Show(_conCount, items.Count > 1);
        }

        private void SetGhost(string typed, string rest){
            _conGhostTyped.text = typed;
            _conGhostRest.text = rest;
            Show(_conGhost, rest.Length > 0);
        }

        private void AddUsageWord(string word, string modifier){
            Label label = new(word){ pickingMode = PickingMode.Ignore, enableRichText = false };
            label.AddToClassList("con__word");
            if (modifier != null) label.AddToClassList(modifier);
            _conUsage.Add(label);
        }

        // ── Output ───────────────────────────────────────────────────────────

        private void OnConsoleLinesChanged(){
            RefreshConsoleLog();
        }

        /// <summary>
        ///     The newest lines, oldest on top. Open: all of them, or older ones while scrolled up, with the track
        ///     beside them. Closed: the lines younger than <see cref="ConsoleFadeEnd" /> seconds, fading out after
        ///     <see cref="ConsoleFadeStart" />.
        /// </summary>
        private void RefreshConsoleLog(){
            if (_conLog == null) return;
            IReadOnlyList<ConsoleLine> lines = _console.Lines;
            if (!_consoleOpen) _conScroll = 0;
            _conScroll = Mathf.Clamp(_conScroll, 0, Mathf.Max(0, lines.Count - ConsoleShownLines));
            int first = Mathf.Max(0, lines.Count - ConsoleShownLines - _conScroll);
            bool track = _consoleOpen && lines.Count > ConsoleShownLines;
            Show(_conTrack, track);
            if (track){
                _conThumb.style.top = Length.Percent(100f * first / lines.Count);
                _conThumb.style.height = Length.Percent(100f * ConsoleShownLines / lines.Count);
            }

            float now = Time.unscaledTime;
            _conFading = false;
            for (int i = 0; i < _conLines.Count; i++){
                Label label = _conLines[i];
                int index = first + i;
                if (index >= lines.Count){
                    Show(label, false);
                    continue;
                }

                ConsoleLine line = lines[index];
                float opacity = 1f;
                if (!_consoleOpen){
                    float age = now - line.Time;
                    opacity = 1f - Mathf.Clamp01((age - ConsoleFadeStart) / (ConsoleFadeEnd - ConsoleFadeStart));
                    if (opacity > 0f) _conFading = true;
                }

                Show(label, opacity > 0f);
                if (opacity <= 0f) continue;
                if (label.text != line.Text) label.text = line.Text;
                label.style.opacity = opacity;
                label.EnableInClassList("con__line--input", line.Kind == ConsoleLineKind.Input);
                label.EnableInClassList("con__line--error", line.Kind == ConsoleLineKind.Error);
            }
        }
    }
}
