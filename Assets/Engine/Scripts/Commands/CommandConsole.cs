using System;
using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>The kind of a console line, for its colour.</summary>
    public enum ConsoleLineKind : byte{
        /// <summary>A line the player entered, shown back.</summary>
        Input,

        /// <summary>Output of a command.</summary>
        Info,

        /// <summary>Bad input or a failed command.</summary>
        Error
    }

    /// <summary>One line of console output and when it was written (the console's clock).</summary>
    public readonly struct ConsoleLine{
        public readonly ConsoleLineKind Kind;
        public readonly string Text;
        public readonly float Time;

        public ConsoleLine(ConsoleLineKind kind, string text, float time){
            Kind = kind;
            Text = text;
            Time = time;
        }
    }

    /// <summary>
    ///     The command console without its UI: runs entered lines through a <see cref="CommandRegistry" /> (several
    ///     commands on one line are separated by ";"), keeps the output and the history of entered lines (saved in
    ///     <see cref="Storage" />), and completes the line with Tab (repeated Tabs step through the items). It also
    ///     holds what commands keep between calls: the place before the last teleport, the undo steps and the marks.
    /// </summary>
    public sealed class CommandConsole{
        /// <summary>Lines of output kept; older ones are dropped.</summary>
        public const int MaxLines = 200;

        /// <summary>Entered lines kept for the history.</summary>
        public const int MaxHistory = 50;

        /// <summary>Separates the commands of one line.</summary>
        public const char ChainSeparator = ';';

        /// <summary>The <see cref="Storage" /> key of the history.</summary>
        public const string HistoryKey = "console.history";

        private readonly Func<float> _clock;
        private readonly List<string> _history = new();
        private readonly List<ConsoleLine> _lines = new();
        private readonly Dictionary<Type, object> _services = new();
        private ICommandStorage _storage;

        private Completion _cycle;
        private int _cycleIndex = -1;
        private string _cycleText;
        private string _draft = "";
        private int _historyIndex;

        /// <summary>"(2/3) " before the errors of a part of a ";" chain; empty otherwise.</summary>
        private string _errorPrefix = "";

        private bool _suggestFailed;

        /// <param name="registry">The commands.</param>
        /// <param name="clock">Time stamp of new lines, in seconds; 0 when null.</param>
        public CommandConsole(CommandRegistry registry, Func<float> clock = null){
            Registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _clock = clock;
        }

        public CommandRegistry Registry{ get; }

        /// <summary>The world commands act on; may be null.</summary>
        public ICommandWorld World{ get; set; }

        /// <summary>The player commands act on; may be null.</summary>
        public ICommandPlayer Player{ get; set; }

        /// <summary>
        ///     Where the history and the marks are kept between runs; may be null. Setting it loads the saved
        ///     history in place of the current one.
        /// </summary>
        public ICommandStorage Storage{
            get => _storage;
            set{
                _storage = value;
                LoadHistory();
                Marks.Storage = value;
            }
        }

        /// <summary>The player's feet before the last teleport of a command, for <c>back</c>; null before one.</summary>
        public Vector3? BackPosition{ get; set; }

        /// <summary>The voxel edits of commands that <c>undo</c> takes back.</summary>
        public VoxelUndo Undo{ get; } = new();

        /// <summary>A voxel edit that runs over several frames (<see cref="Tick" />); null when none runs.</summary>
        public VoxelEditTask RunningEdit{ get; private set; }

        /// <summary>The named places of <c>mark</c>.</summary>
        public CommandMarks Marks{ get; } = new();

        /// <summary>
        ///     After a failed <see cref="Execute" /> or <see cref="Submit" />: the part of the line that failed and the
        ///     parts after it, for the line to be fixed without running again what already ran. Null after a success.
        /// </summary>
        public string Unrun{ get; private set; }

        /// <summary>The output, oldest first.</summary>
        public IReadOnlyList<ConsoleLine> Lines => _lines;

        /// <summary>The entered lines, oldest first.</summary>
        public IReadOnlyList<string> History => _history;

        /// <summary>The item of the last Tab completion, -1 when the line was changed since.</summary>
        public int CompletionIndex => _cycleIndex;

        /// <summary>Raised when lines are added or cleared.</summary>
        public event Action LinesChanged;

        public CommandContext Context => new(Registry, this, World, Player);

        /// <summary>The game's console while the HUD has one; null otherwise. Shell scripts reach the commands through it.</summary>
        public static CommandConsole Active{ get; set; }

        /// <summary>Hands commands a service, e.g. the clock or the inventory; null removes it.</summary>
        public void SetService<T>(T service) where T : class{
            if (service == null) _services.Remove(typeof(T));
            else _services[typeof(T)] = service;
        }

        /// <summary>The service set with <see cref="SetService{T}" />; null when there is none.</summary>
        public T GetService<T>() where T : class{
            return _services.TryGetValue(typeof(T), out object service) ? (T)service : null;
        }

        // ── Output ───────────────────────────────────────────────────────────

        public void Print(string text){
            Add(ConsoleLineKind.Info, text);
        }

        public void PrintError(string text){
            Add(ConsoleLineKind.Error, text);
        }

        public void Clear(){
            _lines.Clear();
            LinesChanged?.Invoke();
        }

        private void Add(ConsoleLineKind kind, string text){
            if (text == null) return;
            foreach (string part in text.Split('\n')){
                _lines.Add(new ConsoleLine(kind, part, _clock?.Invoke() ?? 0f));
                if (_lines.Count > MaxLines) _lines.RemoveAt(0);
            }

            LinesChanged?.Invoke();
        }

        // ── Edits over several frames ────────────────────────────────────────

        /// <summary>Hands the console an edit to run on with <see cref="Tick" />; one at a time.</summary>
        internal void StartEdit(VoxelEditTask task){
            if (RunningEdit != null) throw new InvalidOperationException("A voxel edit is running already.");
            RunningEdit = task;
        }

        /// <summary>
        ///     Runs the running edit on for about <paramref name="budgetMs" /> milliseconds; call it once per frame.
        ///     When the edit is done its line is printed. True while an edit is still running.
        /// </summary>
        public bool Tick(double budgetMs = VoxelEditTask.FrameBudgetMs){
            VoxelEditTask task = RunningEdit;
            if (task == null) return false;
            try{
                if (!task.Step(budgetMs)) return true;
            }
            catch (Exception e){
                RunningEdit = null;
                PrintError($"{task.Label} failed: {e.Message}");
                Debug.LogException(e);
                return false;
            }

            RunningEdit = null;
            if (!task.FollowsPlants) Print(task.Result); // else it was printed when the command ran
            return false;
        }

        /// <summary>
        ///     Finishes an edit that only follows its plants any more (<see cref="VoxelEditTask.FollowsPlants" />), so the
        ///     next command works on its result; other running edits go on.
        /// </summary>
        internal void FinishPlants(){
            if (RunningEdit is{ FollowsPlants: true }) Tick(double.PositiveInfinity);
        }

        /// <summary>
        ///     Ends the running edit where it is, when the world was built again and its edits stayed: undo takes back what it
        ///     changed, and the older undo steps stay too.
        /// </summary>
        public void StopEdit(){
            VoxelEditTask task = RunningEdit;
            if (task == null) return;
            RunningEdit = null;
            string text = task.Stop();
            if (!task.FollowsPlants) Print(text); // else its result is printed already
        }

        /// <summary>Drops the running edit and the undo steps: the world lost its edits, so they belong to nothing any more.</summary>
        public void ForgetEdits(){
            RunningEdit = null;
            Undo.Clear();
        }

        // ── Running ──────────────────────────────────────────────────────────

        /// <summary>
        ///     Runs an entered line: it goes to the history and is shown back, then the command runs and its result is
        ///     printed. True when the command ran and succeeded; an empty line does nothing and returns true.
        /// </summary>
        public bool Submit(string text){
            ResetCompletion();
            string trimmed = text?.Trim() ?? "";
            _historyIndex = _history.Count;
            Unrun = null;
            if (trimmed.Length == 0 || trimmed == "/") return true;

            if (_history.Count == 0 || _history[^1] != trimmed){
                _history.Add(trimmed);
                if (_history.Count > MaxHistory) _history.RemoveAt(0);
                SaveHistory();
            }

            _historyIndex = _history.Count;
            _draft = "";
            Add(ConsoleLineKind.Input, trimmed);
            return Execute(trimmed);
        }

        /// <summary>
        ///     Runs a line without the history or the echo; errors are printed. Commands separated by ";" run in
        ///     order until one fails; its errors start with which part it is ("(2/3) "), and <see cref="Unrun" /> holds
        ///     it and the parts after it.
        /// </summary>
        public bool Execute(string text){
            Unrun = null;
            if (text == null || text.IndexOf(ChainSeparator) < 0){
                if (ExecuteOne(text)) return true;
                Unrun = text?.Trim();
                return false;
            }

            string[] parts = text.Split(ChainSeparator);
            for (int i = 0; i < parts.Length; i++){
                _errorPrefix = $"({i + 1}/{parts.Length}) ";
                bool ok;
                try{
                    ok = ExecuteOne(parts[i]);
                }
                finally{
                    _errorPrefix = "";
                }

                if (ok) continue;
                List<string> rest = new();
                for (int j = i; j < parts.Length; j++)
                    if (parts[j].Trim().Length > 0)
                        rest.Add(parts[j].Trim());
                Unrun = string.Join(ChainSeparator + " ", rest);
                return false;
            }

            return true;
        }

        private void Fail(string error){
            PrintError(_errorPrefix + error);
        }

        /// <summary>Runs one command (no ";").</summary>
        private bool ExecuteOne(string text){
            CommandLine line = CommandLine.Parse(text);
            IReadOnlyList<CommandToken> tokens = line.Tokens;
            if (tokens.Count == 0) return true;

            if (!Registry.TryGet(line.CommandName, out ConsoleCommand command)){
                Fail($"Unknown command '{line.CommandName}'. Type help for the list of commands.");
                return false;
            }

            CommandResult result;
            try{
                CommandContext context = Context;
                int given = tokens.Count - 1;
                string[] words = new string[given];
                for (int i = 0; i < given; i++) words[i] = tokens[i + 1].Text;
                IReadOnlyList<CommandParameter> parameters = command.ParametersFor(words);

                // a wrong word says more than a wrong count, so the words are parsed first
                object[] values = new object[Math.Min(given, parameters.Count)];
                for (int i = 0; i < values.Length; i++){
                    if (parameters[i].TryParse(words[i], context, out values[i], out string error)) continue;
                    Fail(error);
                    return false;
                }

                if (given < ConsoleCommand.RequiredOf(parameters)){
                    Fail($"Missing {parameters[given].Signature}. Usage: {command.UsageFor(parameters)}");
                    return false;
                }

                if (given > parameters.Count){
                    Fail($"Too many arguments. Usage: {command.UsageFor(parameters)}");
                    return false;
                }

                FinishPlants();
                result = command.Execute(context, new CommandArguments(values));
            }
            catch (Exception e){
                Fail($"{command.Name} failed: {e.Message}");
                Debug.LogException(e);
                return false;
            }

            if (result.Success) Print(result.Message);
            else Fail(result.Message ?? $"{command.Name} failed.");
            return result.Success;
        }

        // ── Completion ───────────────────────────────────────────────────────

        /// <summary>What completion offers for the line, for the list shown while typing.</summary>
        public Completion Suggest(string text){
            try{
                return CommandCompleter.Complete(text, Context);
            }
            catch (Exception e){
                // completion runs on every key: a broken parameter is reported once and completes nothing
                if (!_suggestFailed) Debug.LogException(e);
                _suggestFailed = true;
                return new Completion(text ?? "", (text ?? "").Length, new List<string>(), null, -1);
            }
        }

        /// <summary>
        ///     The line after Tab: the word being typed replaced by the first item. Tab again, on the line it gave,
        ///     replaces it by the next item, round. A single item gets a space after it, so the next word can start.
        ///     The line is unchanged when nothing fits.
        /// </summary>
        public string Tab(string text){
            text ??= "";
            if (_cycle != null && text == _cycleText && _cycle.Items.Count > 1){
                _cycleIndex = (_cycleIndex + 1) % _cycle.Items.Count;
            }
            else{
                Completion completion = Suggest(text);
                if (completion.Items.Count == 0){
                    ResetCompletion();
                    return text;
                }

                _cycle = completion;
                _cycleIndex = 0;
            }

            _cycleText = _cycle.Apply(_cycleIndex, _cycle.Items.Count == 1);
            return _cycleText;
        }

        /// <summary>The completion the last Tab stepped through, while the line is still what it gave.</summary>
        public Completion ActiveCompletion(string text){
            return _cycle != null && text == _cycleText ? _cycle : null;
        }

        /// <summary>Forgets the Tab steps: the next Tab completes the line anew.</summary>
        public void ResetCompletion(){
            _cycle = null;
            _cycleText = null;
            _cycleIndex = -1;
        }

        // ── History ──────────────────────────────────────────────────────────

        private void LoadHistory(){
            string saved = _storage?.Load(HistoryKey);
            if (saved == null) return;
            _history.Clear();
            foreach (string entry in saved.Split('\n'))
                if (entry.Trim().Length > 0)
                    _history.Add(entry.Trim());
            if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
            _historyIndex = _history.Count;
            _draft = "";
        }

        private void SaveHistory(){
            _storage?.Save(HistoryKey, string.Join("\n", _history));
        }

        /// <summary>
        ///     The entered line before the one shown (Up); the first step keeps <paramref name="current" /> as the
        ///     draft that <see cref="HistoryNext" /> comes back to. Stays on the oldest line.
        /// </summary>
        public string HistoryPrevious(string current){
            if (_history.Count == 0) return current;
            if (_historyIndex >= _history.Count){
                _historyIndex = _history.Count;
                _draft = current ?? "";
            }

            if (_historyIndex > 0) _historyIndex--;
            ResetCompletion();
            return _history[_historyIndex];
        }

        /// <summary>The entered line after the one shown (Down); past the newest, the draft.</summary>
        public string HistoryNext(string current){
            if (_historyIndex >= _history.Count) return current;
            _historyIndex++;
            ResetCompletion();
            return _historyIndex >= _history.Count ? _draft : _history[_historyIndex];
        }
    }
}
