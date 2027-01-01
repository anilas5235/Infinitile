using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Engine.Scripts.World;
using Engine.Scripts.World.Saves;
using Engine.Scripts.WorldGen;
using Player;
using UnityEngine;

namespace Saves{
    /// <summary>
    ///     The saved world that is being played: its folder, what it knows of itself and of the player, and how both get onto
    ///     the disk. What was built is in <see cref="Blocks" />, which the engine reads and writes. No session means nothing is read or written: tests, measuring runs and Play mode in the Editor have none
    ///     unless they ask for one. Set <see cref="Current" /> before the game scene loads; <see cref="WorldSaver" /> does the rest.
    ///     A save that fails keeps everything here, and the next one writes it.
    /// </summary>
    public sealed class WorldSession{
        /// <summary>The first part of the name of a folder that is being deleted: half a world is none.</summary>
        internal const string Deleted = ".deleted-";

        private const int LookPauseMs = 50;

        internal const string WorldName = "world.json", PlayerName = "player.json", SettingsName = "worldgen.json", MarksName = "marks.txt", LockName = "session.lock";

        /// <summary>The world of a player who has made none.</summary>
        internal const string DefaultName = "World 1";

        /// <summary>The world to play or being played; null for one that nothing remembers.</summary>
        public static WorldSession Current{ get; set; }

        /// <summary>The version of the running game.</summary>
        internal static string Version => VersionForTests ?? (_version ??= Application.version);

        private static string _version; // Unity tells it to the main thread only; the list of worlds is read on another

        /// <summary>Tests only: another version than the running one; null again at the end.</summary>
        internal static string VersionForTests{ private get; set; }

        public string Folder{ get; }

        public string Name => World.name;
        public int Seed => World.seed;

        internal WorldFile World{ get; }

        /// <summary>The player as last saved or remembered; null in a world nobody has stood in.</summary>
        internal PlayerPose? Player{ get; private set; }

        /// <summary>The chunks on the disk, from <see cref="OpenBlocks" /> to <see cref="Release" />.</summary>
        internal SavedChunks Blocks{ get; private set; }

        private string _marks;          // the console's marks, null for none
        private bool _marksChanged;
        private string _settings;       // the generator's settings as text, while they are to be written
        private Task _writing;
        private FileStream _held;       // open as long as the world is played
        private readonly List<string> _damaged = new(); // files to be moved aside before they are written again

        private WorldSession(string folder, WorldFile world){
            Folder = folder;
            World = world;
        }

        // ── Make, open ───────────────────────────────────────────────────────

        /// <summary>A new world in a folder of its own under <paramref name="saves" />. Nothing is on the disk before the first save.</summary>
        internal static WorldSession Create(string saves, string name, int seed, string generator = WorldGenerators.Density, string seedText = null){
            string id, folder;
            do{
                id = Guid.NewGuid().ToString("D");
                folder = Path.Combine(saves, Slug(name) + "-" + id[..4]);
            } while (Directory.Exists(folder));

            return new WorldSession(folder, new WorldFile{
                format = WorldFile.Format,
                name = name,
                id = id,
                created = SaveJson.Time(DateTime.UtcNow),
                gameVersion = new WorldFile.Versions{ created = Version },
                seed = seed,
                seedText = seedText ?? "",
                generator = new WorldFile.GeneratorStamp{ name = generator }
            });
        }

        /// <summary>
        ///     Reads a world's folder and changes nothing in it. Throws a <see cref="WorldNotOpenedException" /> when it cannot be
        ///     played. A damaged player file only costs the place: the player starts where the world began.
        /// </summary>
        internal static WorldSession Open(string folder){
            return Opening(folder, named => {
                ReadResult read = SafeFile.Read(Path.Combine(folder, WorldName), WorldFile.Parse, out WorldFile world, out bool damaged);
                if (world == null)
                    throw new WorldNotOpenedException(read == ReadResult.Missing
                        ? $"There is no world in the folder {named}."
                        : $"The world in the folder {named} is damaged and cannot be read."){ Reason = read == ReadResult.Missing ? WorldState.Unreadable : WorldState.Damaged };
                if (world.generator.name != WorldGenerators.Density)
                    throw new WorldNotOpenedException($"The world in the folder {named} needs the generator \"{world.generator.name}\", which this version of the game does not have."){ WayOut = "Play it with the version that made it", Reason = WorldState.OtherGenerator };
                string saved = world.gameVersion.lastSaved;
                if (SaveJson.IsNewer(saved, Version))
                    throw new WorldNotOpenedException($"The world in the folder {named} was last saved by version {saved} of the game, and this is the older version {Version}."){ WayOut = $"Play it with version {saved} or a newer one", Reason = WorldState.Newer, NeedsVersion = saved };
                WorldSession session = new(folder, world);
                if (damaged) session._damaged.Add(Path.Combine(folder, WorldName));
                string playerPath = Path.Combine(folder, PlayerName), marks = Path.Combine(folder, MarksName);
                ReadResult player = SafeFile.Read(playerPath, PlayerFile.Parse, out PlayerFile file, out damaged);
                if (damaged) session._damaged.Add(playerPath);
                if (file != null) session.Player = file.Pose;
                else if (player == ReadResult.Damaged) Debug.LogWarning($"The player of the world \"{world.name}\" could not be read; it starts anew.");
                SafeFile.Read(marks, ParseMarks, out session._marks, out damaged);
                if (damaged) session._damaged.Add(marks);
                return session;
            });
        }

        /// <summary>
        ///     Reads which chunks are on the disk. Only for the world that is played, once it is held (<see cref="Hold" />), and before
        ///     the engine builds it: a chunk nobody knows of would be generated over what was built there. Throws a
        ///     <see cref="WorldNotOpenedException" /> when they cannot be read.
        /// </summary>
        internal void OpenBlocks(){
            Blocks ??= Opening(Folder, _ => SavedChunks.Open(Folder));
        }

        /// <summary>Turns the errors of reading a world's files into a sentence for the player.</summary>
        private static T Opening<T>(string folder, Func<string, T> read){
            string named = $"\"{Path.GetFileName(folder)}\"";
            try{
                return read(named);
            }
            catch (NewerFormatException e){
                throw new WorldNotOpenedException($"The world in the folder {named} was saved by a newer version of the game.", e){ WayOut = "Play it with that version", Reason = WorldState.Newer };
            }
            catch (IOException e) when (SafeFile.IsHeld(e)){
                throw new WorldNotOpenedException($"The world in the folder {named} is held by another program.", e){ WayOut = "Close that program and start the game again" };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){
                throw new WorldNotOpenedException($"The world in the folder {named} could not be read: {e.Message}", e);
            }
        }

        /// <summary>
        ///     The world played last of those under <paramref name="saves" />; without any, a new <see cref="DefaultName" /> with
        ///     <paramref name="seed" />. Throws when a world that cannot be read may be the one played last (DEC-1346), or when there
        ///     is no other: another world in its place would look as if it were lost. An older one is passed over. The world is held
        ///     (<see cref="Hold" />) before it is read for good; throws too when another game has it.
        /// </summary>
        internal static WorldSession OpenLastOrCreate(string saves, int seed, out bool created){
            created = false;
            WorldSession last = null;
            DateTime played = default, written = default; // of the readable one played last, of the newest unreadable one
            WorldNotOpenedException refused = null;
            foreach (string folder in Folders(saves))
                try{
                    WorldSession session = Open(folder);
                    DateTime time = SaveJson.Time(session.World.lastPlayed);
                    if (last != null && time <= played) continue;
                    last = session;
                    played = time;
                }
                catch (WorldNotOpenedException e){
                    Debug.LogWarning(e.Message);
                    DateTime time = LastWritten(folder);
                    if (refused != null && time <= written) continue;
                    refused = e;
                    written = time;
                }

            if (refused != null && (last == null || written >= played)) throw WithWayOut(refused, saves);
            if (last != null){
                WorldSession session = OpenHeld(last.Folder, last.Name);
                try{
                    session.OpenBlocks();
                    return session;
                }
                catch (WorldNotOpenedException e){
                    session.Release();
                    throw WithWayOut(e, saves);
                }
            }

            created = true;
            return Create(saves, DefaultName, seed);
        }

        private static WorldNotOpenedException WithWayOut(WorldNotOpenedException refused, string saves){
            return new WorldNotOpenedException($"{refused.Message} {refused.WayOut}, or move that folder out of \"{Path.GetFullPath(saves)}\" to play another world.", refused);
        }

        /// <summary>
        ///     When a world that cannot be read was played last, as far as its files tell: every save writes the player and then
        ///     the world's own file. Files whose time cannot be asked for count as new.
        /// </summary>
        internal static DateTime LastWritten(string folder){
            DateTime last = DateTime.MinValue;
            try{
                foreach (string name in new[]{ WorldName, WorldName + SafeFile.Backup, PlayerName }){
                    DateTime time = File.GetLastWriteTimeUtc(Path.Combine(folder, name)); // a file that is not there gives the year 1601
                    if (time > last) last = time;
                }

                return last;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){
                return DateTime.MaxValue;
            }
        }

        /// <summary>Another game may have saved the world since it was picked, so it is read once nobody else can write it.</summary>
        /// <param name="mustHold">A folder in which no lock file can be made is refused; else the first save says so.</param>
        internal static WorldSession OpenHeld(string folder, string name, bool mustHold = false){
            // Taking the lock makes the folder, and one that is gone must not come back empty
            if (!Directory.Exists(folder)) throw new WorldNotOpenedException($"There is no world in the folder \"{Path.GetFileName(folder)}\".");
            if (!TryTake(folder, out FileStream held)) throw new WorldNotOpenedException(InUse(name)){ Reason = WorldState.InUse };
            if (mustHold && held == null) throw new WorldNotOpenedException(CannotWrite(folder)){ Reason = WorldState.Unreadable };
            try{
                WorldSession session = Open(folder);
                session._held = held;
                return session;
            }
            catch{
                held?.Dispose();
                throw;
            }
        }

        internal static string InUse(string name){
            return $"The world \"{name}\" is already open in another window of the game.";
        }

        internal static string CannotWrite(string folder){
            return $"Nothing can be written into \"{Path.GetDirectoryName(folder)}\".";
        }

        /// <summary>
        ///     Whether a running game plays the world in this folder, without changing or making a file. Another game that asks for
        ///     it at this moment tries twice (<see cref="TryTake" />).
        /// </summary>
        internal static bool IsPlayed(string folder){
            string path = Path.Combine(folder, LockName);
            if (!File.Exists(path)) return false;
            try{
                using FileStream file = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                file.Lock(0, 1);
                file.Unlock(0, 1);
                return false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException){
                return SafeFile.IsHeld(e);
            }
        }

        /// <summary>The folders that hold a world, by name.</summary>
        internal static IEnumerable<string> Folders(string saves){
            if (!Directory.Exists(saves)) yield break;
            string[] folders = Directory.GetDirectories(saves);
            Array.Sort(folders, StringComparer.Ordinal);
            foreach (string folder in folders)
                if (!Path.GetFileName(folder).StartsWith(Deleted, StringComparison.Ordinal) &&
                    (File.Exists(Path.Combine(folder, WorldName)) || File.Exists(Path.Combine(folder, WorldName + SafeFile.Backup)))) yield return folder;
        }

        /// <summary>The name as part of a folder's name: small letters and digits, a dash for anything between.</summary>
        internal static string Slug(string name){
            const int longest = 32;
            StringBuilder slug = new();
            foreach (char c in name.ToLowerInvariant()){
                if (c is >= 'a' and <= 'z' or >= '0' and <= '9') slug.Append(c);
                else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
                if (slug.Length == longest) break;
            }

            string text = slug.ToString().Trim('-');
            return text.Length > 0 ? text : "world";
        }

        /// <summary>The marks stay text, but not every text is one: a line is a name and three numbers.</summary>
        private static string ParseMarks(string text){
            foreach (string line in text.Split('\n'))
                if (line.Trim().Length > 0 && (line.Contains('\0') || line.Split(' ').Length != 4)) throw new FormatException("a line is no mark");
            return text;
        }

        // ── While it is played ───────────────────────────────────────────────

        /// <summary>Whether this game has the world; false too where no lock file could be made.</summary>
        internal bool Held => _held != null;

        /// <summary>
        ///     Keeps the world for this game until <see cref="Release" />, so that two running games never write over each other.
        ///     False when another one has it. The system lets go of it when the game crashes. A folder that cannot be written does
        ///     not stop the game here; the first save says so.
        /// </summary>
        internal bool Hold(){
            return _held != null || TryTake(Folder, out _held);
        }

        /// <summary>
        ///     Opens the lock file for this game alone. On Windows the open file does it; elsewhere that only counts inside one
        ///     program, so the file's first byte is locked as well. The file stays afterwards: deleting it could take it from a
        ///     game that has just opened it.
        /// </summary>
        /// <returns>False when another game has it; true without <paramref name="held" /> when the file cannot be made.</returns>
        private static bool TryTake(string folder, out FileStream held){
            if (TryTakeOnce(folder, out held)) return true;
            Thread.Sleep(LookPauseMs); // another game's list may have looked at the lock just now
            return TryTakeOnce(folder, out held);
        }

        private static bool TryTakeOnce(string folder, out FileStream held){
            held = null;
            FileStream file = null;
            try{
                Directory.CreateDirectory(folder);
                file = new FileStream(Path.Combine(folder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                file.Lock(0, 1);
                held = file;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException){
                file?.Dispose();
                return !SafeFile.IsHeld(e);
            }
        }

        /// <summary>Lets go of the files; the last save is over.</summary>
        internal void Release(){
            Blocks?.Dispose();
            Blocks = null;
            if (_held == null) return;
            _held.Dispose();
            _held = null;
            // A world that never got its first save leaves no empty folder; one with anything else in it is not touched
            string path = Path.Combine(Folder, LockName);
            string[] left = Directory.Exists(Folder) ? Directory.GetFileSystemEntries(Folder) : Array.Empty<string>();
            if (left.Length != 1 || Path.GetFileName(left[0]) != LockName) return;
            try{
                File.Delete(path);
                Directory.Delete(Folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){
                Debug.LogWarning($"The empty folder of the world \"{Name}\" stays: {e.Message}");
            }
        }

        /// <summary>What the engine builds the world from.</summary>
        internal WorldDescription Describe(){
            return new WorldDescription(World.seed, World.generator.name){ Saved = Blocks };
        }

        /// <summary>The world stands: stamps it with the generator that made it, which is the current one.</summary>
        internal void Started(WorldDescription running){
            string hash = running.Settings.SettingsHash();
            if (hash != World.generator.settingsHash || !File.Exists(Path.Combine(Folder, SettingsName))) _settings = running.Settings.ToCanonicalJson(World.seed);
            World.generator.generatorVersion = WorldGenerators.DensityVersion;
            World.generator.settingsHash = hash;
        }

        internal void SetSpawn(Vector3 feet){
            World.spawn = new[]{ Mathf.FloorToInt(feet.x), Mathf.RoundToInt(feet.y), Mathf.FloorToInt(feet.z) };
        }

        internal void Remember(in PlayerPose pose){
            Player = pose;
        }

        internal void Remember(float timeOfDay, double playedSeconds){
            World.timeOfDay = timeOfDay;
            World.playTimeSeconds += playedSeconds;
        }

        /// <summary>The console's marks as the console writes them; null for none.</summary>
        internal string Marks{
            get => _marks;
            set{
                _marks = value ?? "";
                _marksChanged = true;
            }
        }

        /// <summary>Something waits that should not have to until the next save by the clock.</summary>
        internal bool WantsSave => _marksChanged;

        // ── Save ─────────────────────────────────────────────────────────────

        /// <summary>Why the last save did not work; null when it did.</summary>
        public string Problem{ get; private set; }

        /// <summary>A save runs on another thread.</summary>
        internal bool Saving => _writing is{ IsCompleted: false };

        /// <summary>Writes everything now and waits for it. False when it did not work (<see cref="Problem" />); nothing is lost here then.</summary>
        internal bool Save(){
            Finish();
            List<(string path, string text)> files = Snapshot();
            try{
                Write(files, _held != null);
                Problem = null;
            }
            catch (Exception e){
                Failed(e);
            }

            return Problem == null;
        }

        /// <summary>Gives the world another name on the disk and writes nothing else. Throws when it did not work.</summary>
        internal void Rename(string name){
            Finish();
            string path = Path.Combine(Folder, WorldName), before = World.name;
            World.name = name;
            try{
                byte[] bytes = new UTF8Encoding(false).GetBytes(World.ToJson());
                SafeFile.Write(path, bytes, bytes.Length, _damaged.Contains(path));
                _damaged.Remove(path);
            }
            catch{
                World.name = before;
                throw;
            }
        }

        /// <summary>Writes everything on another thread; <see cref="Finish" /> or the next <see cref="Poll" /> takes the outcome.</summary>
        internal void SaveInBackground(){
            if (Saving) return;
            Finish();
            List<(string path, string text)> files = Snapshot();
            bool there = _held != null;
            _writing = Task.Run(() => Write(files, there));
        }

        /// <summary>Takes the outcome of a save that has ended. True when one has.</summary>
        internal bool Poll(){
            if (_writing is not{ IsCompleted: true }) return false;
            Finish();
            return true;
        }

        /// <summary>Waits for a save that still runs.</summary>
        internal void Finish(){
            if (_writing == null) return;
            try{
                _writing.GetAwaiter().GetResult();
                Problem = null;
            }
            catch (Exception e){
                Failed(e);
            }

            _writing = null;
        }

        private void Failed(Exception e){
            Problem = e.Message;
            // What was only to be written once is due again
            _marksChanged = _marks != null;
            if (_settingsWritten != null) _settings ??= _settingsWritten;
            Debug.LogError($"The world \"{Name}\" could not be saved: {e}");
        }

        private string _settingsWritten; // what the running save holds of the settings

        /// <summary>The files of a save in the order they are written: the world's own last, as it says that the others are there.</summary>
        private List<(string path, string text)> Snapshot(){
            foreach (string path in _damaged) SafeFile.MoveAside(path);
            _damaged.Clear();
            World.format = WorldFile.Format;
            World.lastPlayed = SaveJson.Time(DateTime.UtcNow);
            World.gameVersion.lastSaved = Version;
            List<(string, string)> files = new();
            if (_settings != null) files.Add((Path.Combine(Folder, SettingsName), _settings));
            _settingsWritten = _settings;
            _settings = null;
            if (Player is{ } player) files.Add((Path.Combine(Folder, PlayerName), PlayerFile.From(player).ToJson()));
            if (_marksChanged) files.Add((Path.Combine(Folder, MarksName), _marks));
            _marksChanged = false;
            files.Add((Path.Combine(Folder, WorldName), World.ToJson()));
            return files;
        }

        /// <param name="there">The folder was there when the world was opened: with its drive gone, no second world is begun in its place.</param>
        internal static void Write(List<(string path, string text)> files, bool there){
            string folder = Path.GetDirectoryName(files[0].path);
            if (there && !Directory.Exists(folder)) throw new DirectoryNotFoundException($"{folder} is gone.");
            foreach ((string path, string text) in files) SafeFile.Write(path, text);
        }
    }

    /// <summary>A saved world that cannot be played, with a sentence for the player.</summary>
    public sealed class WorldNotOpenedException : Exception{
        public WorldNotOpenedException(string message, Exception inner = null) : base(message, inner){ }

        /// <summary>The same as a state, for the list of worlds.</summary>
        internal WorldState Reason{ get; set; } = WorldState.Unreadable;

        /// <summary>The version of the game that last saved it, where that is why; null when nobody knows.</summary>
        internal string NeedsVersion{ get; set; }

        /// <summary>What the player can do to play this world after all, without the full stop.</summary>
        internal string WayOut{ get; set; } = "Start the game again to try once more";
    }
}
