using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Engine.Scripts.World.Saves;
using UnityEngine;

namespace Saves{
    /// <summary>Whether a saved world can be played, and if not, why.</summary>
    public enum WorldState{
        Ready,

        /// <summary>Another running game plays it.</summary>
        InUse,

        /// <summary>A newer version of the game saved it.</summary>
        Newer,

        Damaged,

        /// <summary>It needs a generator this version does not have.</summary>
        OtherGenerator,

        /// <summary>Its files are not there for this game now: missing rights, a program that holds them, a drive that is gone.</summary>
        Unreadable
    }

    /// <summary>One saved world as the list shows it. It is what its files said when they were read, nothing that stays open.</summary>
    public sealed class WorldEntry{
        public string Folder{ get; internal set; }
        public string Name{ get; internal set; }
        public WorldState State{ get; internal set; }

        /// <summary>In UTC; the time of its files when the world itself does not tell.</summary>
        public DateTime LastPlayed{ get; internal set; }

        public double PlayedSeconds{ get; internal set; }

        /// <summary>The seed as the player may type it again; null when it is not known.</summary>
        public string Seed{ get; internal set; }

        /// <summary>The version that saved it, for <see cref="WorldState.Newer" />; null when it is not known.</summary>
        public string NeedsVersion{ get; internal set; }

        /// <summary>The generator that made its land the last time; null when it is not known.</summary>
        internal WorldFile.GeneratorStamp? Generator{ get; set; }

        /// <summary>The state as a sentence for the player; null for a world that can be played.</summary>
        public string Sentence => State switch{
            WorldState.Ready => null,
            WorldState.InUse => "This world is already open in another window of the game.",
            WorldState.Newer => NeedsVersion == null
                ? "This world was saved by a newer version of the game."
                : $"This world needs version {NeedsVersion} of the game or a newer one. You have {WorldSession.Version}.",
            WorldState.Damaged => "The files of this world are damaged and cannot be read.",
            WorldState.OtherGenerator => "This world was made by a version of the game that builds its land in another way.",
            _ => "The files of this world cannot be read now."
        };
    }

    /// <summary>
    ///     The saved worlds of this player, the one played last first. Reading the list changes nothing on the disk, and a world
    ///     that cannot be read never keeps the others from being listed (AD-471).
    /// </summary>
    public static class WorldList{
        // What only came out when a world was opened, with the time its files had then
        private static readonly Dictionary<string, (DateTime Written, WorldNotOpenedException Why)> Refused = new();

        /// <summary>
        ///     Reads every world under <paramref name="saves" />. Waits for files that are held for a moment, so it runs on a thread
        ///     of its own; <see cref="Prepare" /> is called on the main thread before.
        /// </summary>
        internal static List<WorldEntry> Read(string saves){
            List<WorldEntry> all = new();
            if (saves == null) return all;
            foreach (string folder in WorldSession.Folders(saves)) all.Add(ReadOne(folder));
            all.Sort((a, b) => a.LastPlayed != b.LastPlayed ? b.LastPlayed.CompareTo(a.LastPlayed) : string.CompareOrdinal(a.Folder, b.Folder));
            return all;
        }

        /// <summary>What only the main thread may ask Unity for.</summary>
        internal static void Prepare(){
            _ = WorldSession.Version;
        }

        internal static WorldEntry ReadOne(string folder){
            DateTime written = WorldSession.LastWritten(folder);
            WorldEntry entry = new(){ Folder = folder, Name = Path.GetFileName(folder), LastPlayed = written };
            try{
                WorldFile world = WorldSession.Open(folder).World;
                entry.Name = world.name;
                DateTime played = SaveJson.Time(world.lastPlayed);
                if (played > DateTime.MinValue) entry.LastPlayed = played;
                entry.PlayedSeconds = world.playTimeSeconds;
                entry.Seed = string.IsNullOrEmpty(world.seedText) ? world.seed.ToString() : world.seedText;
                entry.Generator = world.generator;
                if (WorldSession.IsPlayed(folder)) entry.State = WorldState.InUse;
                else if (Earlier(folder, written) is{ } why) Take(entry, why);
            }
            catch (WorldNotOpenedException e){
                Take(entry, e);
                Peek(entry);
            }
            catch (Exception e){ // whatever it is, the other worlds are listed
                Debug.LogWarning($"The world in \"{entry.Name}\" could not be listed: {e}");
                entry.State = WorldState.Unreadable;
            }

            return entry;
        }

        private static void Take(WorldEntry entry, WorldNotOpenedException why){
            entry.State = why.Reason;
            entry.NeedsVersion = why.NeedsVersion;
        }

        /// <summary>
        ///     A world was opened and could not be played for something the list does not look at, like its blocks. The list says
        ///     so until the files change, where asking again would give the same.
        /// </summary>
        internal static void Remember(string folder, WorldNotOpenedException why){
            if (why.Reason is not (WorldState.Newer or WorldState.Damaged)) return; // the others can be over at any moment
            lock (Refused) Refused[folder] = (WorldSession.LastWritten(folder), why);
        }

        private static WorldNotOpenedException Earlier(string folder, DateTime written){
            lock (Refused) return Refused.TryGetValue(folder, out (DateTime Written, WorldNotOpenedException Why) refused) && refused.Written == written ? refused.Why : null;
        }

        /// <summary>
        ///     Name, time and version out of a world's file that as a whole cannot be used here: of a newer format, or damaged at
        ///     another place. What is not found stays as it is.
        /// </summary>
        private static void Peek(WorldEntry entry){
            foreach (string end in new[]{ "", SafeFile.Backup })
                try{
                    string path = Path.Combine(entry.Folder, WorldSession.WorldName + end);
                    if (!File.Exists(path)) continue;
                    WorldPeek peek = JsonUtility.FromJson<WorldPeek>(File.ReadAllText(path, Encoding.UTF8));
                    if (string.IsNullOrEmpty(peek?.name)) continue;
                    entry.Name = peek.name;
                    DateTime played = SaveJson.Time(peek.lastPlayed);
                    if (played > DateTime.MinValue) entry.LastPlayed = played;
                    if (entry.State == WorldState.Newer && !string.IsNullOrEmpty(peek.gameVersion.lastSaved)) entry.NeedsVersion ??= peek.gameVersion.lastSaved;
                    return;
                }
                catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException){ }
        }

        /// <summary>The fields every version of <c>world.json</c> has and will have.</summary>
        [Serializable]
        private sealed class WorldPeek{
            public string name, lastPlayed;
            public WorldFile.Versions gameVersion;
        }
    }

    /// <summary>
    ///     Makes, renames and deletes worlds for the menu. Every method throws a <see cref="WorldNotOpenedException" /> with a
    ///     sentence for the player when it did not work; nothing has changed then.
    /// </summary>
    public static class WorldFolders{
        /// <summary>The most signs a name may have.</summary>
        public const int LongestName = 32;

        /// <summary>
        ///     A new world with its first save on the disk, so that missing rights or a full disk show here and not after the
        ///     start. It is held for this game.
        /// </summary>
        /// <param name="seedText">As typed; see <see cref="Seed" />.</param>
        /// <param name="marks">The console's marks it starts with, null for none.</param>
        internal static WorldSession Create(string saves, string name, string seedText, Func<int, string> marks = null){
            seedText = (seedText ?? "").Trim();
            name = (name ?? "").Trim();
            WorldSession session = WorldSession.Create(saves, name.Length == 0 ? FreeName(saves) : Cut(name), Seed(seedText), seedText: seedText);
            if (marks?.Invoke(session.Seed) is{ } text) session.Marks = text;
            if (session.Hold() && session.Held && session.Save()) return session;
            string why = session.Problem ?? WorldSession.CannotWrite(session.Folder);
            bool there = Directory.Exists(session.Folder);
            session.Release();
            if (there) Remove(session.Folder); // the folder is this method's own
            throw new WorldNotOpenedException($"The world could not be made: {why}");
        }

        /// <summary>The first of "World 1", "World 2" … that no world has.</summary>
        internal static string FreeName(string saves){
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase);
            foreach (WorldEntry entry in WorldList.Read(saves)) taken.Add(entry.Name);
            return FreeName(taken);
        }

        internal static string FreeName(ICollection<string> taken){
            for (int i = 1;; i++)
                if (!taken.Contains($"World {i}")) return $"World {i}";
        }

        private static string Cut(string name){
            if (name.Length <= LongestName) return name;
            int length = char.IsHighSurrogate(name[LongestName - 1]) ? LongestName - 1 : LongestName; // never half a sign
            return name[..length].TrimEnd();
        }

        /// <summary>
        ///     The seed for what the player typed: nothing gives a random one, a whole number is taken as it is, and any other text
        ///     is turned into a number that is the same on every machine (FNV-1a over its UTF-8 bytes), also a number that is
        ///     too long for a seed.
        /// </summary>
        internal static int Seed(string text){
            text = (text ?? "").Trim();
            if (text.Length == 0) return Guid.NewGuid().GetHashCode();
            if (Regex.IsMatch(text, "^[+-]?[0-9]+$") && int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int number)) return number;
            uint hash = 2166136261;
            foreach (byte b in Encoding.UTF8.GetBytes(text)) hash = unchecked((hash ^ b) * 16777619);
            return unchecked((int)hash);
        }

        /// <summary>Another name in the world's file, and nothing else: not its folder, nor when it was played.</summary>
        internal static void Rename(string folder, string name){
            name = Cut((name ?? "").Trim());
            if (name.Length == 0) throw new WorldNotOpenedException("A world needs a name.");
            WorldSession session = WorldSession.OpenHeld(folder, Path.GetFileName(folder), true);
            try{
                session.Rename(name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){
                throw new WorldNotOpenedException($"The world could not be renamed: {e.Message}", e);
            }
            finally{
                session.Release();
            }
        }

        /// <summary>
        ///     Deletes a world for good. Its folder gets another name first, which works only while nothing in it is open; so a
        ///     delete that breaks off leaves no half world in the list. What is left then goes with the next one.
        /// </summary>
        internal static void Delete(string saves, string folder){
            if (!IsOwn(saves, folder)) throw new WorldNotOpenedException("This folder is not one of the worlds.");
            if (WorldSession.IsPlayed(folder)) throw new WorldNotOpenedException(WorldSession.InUse(WorldList.ReadOne(folder).Name)){ Reason = WorldState.InUse };
            string away = Path.Combine(saves, WorldSession.Deleted + Path.GetFileName(folder) + "-" + Guid.NewGuid().ToString("N")[..8]);
            try{
                Directory.Move(folder, away);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){
                throw new WorldNotOpenedException($"The world could not be deleted: {e.Message}", e);
            }

            foreach (string left in Directory.GetDirectories(saves, WorldSession.Deleted + "*")) Remove(left);
        }

        /// <summary>A folder of the list itself: not one inside a world or anywhere else, and no link to another place.</summary>
        private static bool IsOwn(string saves, string folder){
            string path = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string parent = Path.GetFullPath(saves).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.Equals(Path.GetDirectoryName(path), parent, StringComparison.Ordinal) || !Directory.Exists(path)) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }

        private static void Remove(string folder){
            try{
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
                Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){
                Debug.LogWarning($"The folder \"{Path.GetFileName(folder)}\" could not be removed now: {e.Message}");
            }
        }
    }
}
