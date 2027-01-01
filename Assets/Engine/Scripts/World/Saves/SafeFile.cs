using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace Engine.Scripts.World.Saves{
    /// <summary>What reading a file gave (<see cref="SafeFile.Read{T}" />).</summary>
    public enum ReadResult{
        /// <summary>There is no such file, and no copy of an earlier one.</summary>
        Missing,

        Read,

        /// <summary>The file was damaged or gone; the copy of the version before it was read.</summary>
        FromBackup,

        /// <summary>Neither the file nor a copy can be read; both stay where they are.</summary>
        Damaged
    }

    /// <summary>A file of a newer version of the game: it is whole, but nothing here knows how to read it.</summary>
    public sealed class NewerFormatException : Exception{
        public NewerFormatException(string message) : base(message){ }
    }

    /// <summary>
    ///     Writes files so that a crash, a power cut or a full disk never leaves half a file (DEC-1343): the new content
    ///     goes into a file beside it, is flushed to the disk, and then takes the file's place; the old version stays
    ///     as a copy. Taking the place is two renames for the system, so after a power cut only the copy may be there: a file that
    ///     is missing beside its copy is damaged, not empty. Uses nothing of Unity's scene, so a background thread may write.
    /// </summary>
    public static class SafeFile{
        /// <summary>Behind the name: the file being written, and the version before the current one.</summary>
        public const string Temporary = ".tmp", Backup = ".bak";

        /// <summary>Behind the name of a file that could not be read, before the time it was moved aside.</summary>
        public const string Corrupt = ".corrupt-";

        private const int Tries = 4, PauseMs = 40; // a virus scanner or a backup program may hold the file for a moment

        /// <summary>Writes the file, and makes its folder when it is missing. Throws when it did not work; the old file is whole then.</summary>
        public static void Write(string path, string text){
            byte[] bytes = new UTF8Encoding(false).GetBytes(text);
            Write(path, bytes, bytes.Length);
        }

        /// <param name="aside">
        ///     The old version is damaged: it is kept under the name <see cref="MoveAside" /> gives, and does not become the copy, as the
        ///     copy there is may be a good one. Nothing of it is read, so this works with a bad place on the disk too.
        /// </param>
        /// <param name="check">Looks at the new file under its first name, before it takes the place, and throws when it is not whole.</param>
        public static void Write(string path, byte[] bytes, int length, bool aside = false, Action<string> check = null){
            for (int left = Tries;; left--)
                try{
                    WriteOnce(path, bytes, length, aside ? AsideOf(path) : null, check);
                    return;
                }
                catch (Exception e) when (left > 1 && e is IOException or UnauthorizedAccessException){
                    Thread.Sleep(PauseMs);
                }
        }

        private static void WriteOnce(string path, byte[] bytes, int length, string aside, Action<string> check){
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + Temporary;
            try{
                using (FileStream file = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None)){
                    file.Write(bytes, 0, length);
                    file.Flush(true); // to the disk, not only to the system's cache
                }

                check?.Invoke(temporary);
                if (File.Exists(path)) Replace(temporary, path, aside ?? path + Backup);
                else File.Move(temporary, path);
            }
            catch{
                if (aside != null && !File.Exists(path)) MoveBack(aside, path); // else an older copy would count as the last save
                // On a full disk every byte counts; but without the file itself the new one is all there is beside the copy
                if (File.Exists(path)) Delete(temporary);
                throw;
            }
        }

        /// <summary>Tests only: the system's replace, which puts a file in the place of another and that one under a third name.</summary>
        internal static Action<string, string, string> Replace = ReplaceFile;

        internal static void ReplaceFile(string from, string path, string old){
            File.Replace(from, path, old, true);
        }

        private static void MoveBack(string aside, string path){
            try{
                if (File.Exists(aside)) File.Move(aside, path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){ }
        }

        private static void Delete(string path){
            try{
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){ }
        }

        /// <summary>Whether another program has the file; then it is whole, and a later try can work.</summary>
        public static bool IsHeld(Exception e){
            const int sharing = 32, locked = 33; // the system's numbers for "somebody else has it"
            return e is IOException && (e.HResult & 0xFFFF) is sharing or locked;
        }

        /// <summary>Whether the drive or the share did not answer; that says nothing about what is on it.</summary>
        internal static bool IsAway(Exception e){
            // The system's numbers: not ready, device gone, share gone, no answer in time, no such device, volume changed, not connected
            return e is IOException && (e.HResult & 0xFFFF) is 21 or 55 or 64 or 121 or 433 or 1006 or 1167;
        }

        /// <summary>
        ///     Reads a file with <paramref name="parse" />, which throws for a text it cannot use. For a damaged file its copy is
        ///     read. Nothing on the disk changes; whoever writes the file next calls <see cref="MoveAside" /> first, so that the
        ///     damaged one does not become the copy. A <see cref="NewerFormatException" /> goes on to
        ///     the caller, and the file stays as it is.
        /// </summary>
        public static ReadResult Read<T>(string path, Func<string, T> parse, out T value) where T : class{
            return Read(path, parse, out value, out _);
        }

        /// <param name="damaged">The file itself is there and cannot be used, whether or not a copy could.</param>
        public static ReadResult Read<T>(string path, Func<string, T> parse, out T value, out bool damaged) where T : class{
            value = null;
            damaged = false;
            bool there = File.Exists(path), copy = File.Exists(path + Backup);
            if (!there && !copy) return ReadResult.Missing;
            if (there && TryParse(path, parse, out value)) return ReadResult.Read;
            damaged = there;
            return copy && TryParse(path + Backup, parse, out value) ? ReadResult.FromBackup : ReadResult.Damaged;
        }

        private static bool TryParse<T>(string path, Func<string, T> parse, out T value) where T : class{
            try{
                value = parse(ReadText(path));
                return value != null;
            }
            catch (Exception e) when (e is not (NewerFormatException or IOException or UnauthorizedAccessException)){
                Debug.LogWarning($"{Path.GetFileName(path)} is damaged: {e.Message}");
                value = null;
                return false;
            }
        }

        private static string ReadText(string path){
            for (int left = Tries;; left--)
                try{
                    return File.ReadAllText(path, Encoding.UTF8);
                }
                catch (Exception e) when (left > 1 && e is IOException or UnauthorizedAccessException){
                    Thread.Sleep(PauseMs);
                }
        }

        private static string AsideOf(string path){
            return path + Corrupt + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        }

        /// <summary>
        ///     Keeps a copy of a file under another name, where the file itself is still needed. When that does not work nothing of the
        ///     copy is left, and only the log tells.
        /// </summary>
        public static void CopyAside(string path){
            string aside = AsideOf(path);
            try{
                File.Copy(path, aside);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){
                Delete(aside);
                Debug.LogWarning($"{Path.GetFileName(path)} could not be copied aside: {e.Message}");
            }
        }

        /// <summary>Keeps a damaged file under another name.</summary>
        public static void MoveAside(string path){
            try{
                File.Move(path, AsideOf(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){
                Debug.LogWarning($"{Path.GetFileName(path)} could not be moved aside: {e.Message}");
            }
        }
    }
}
