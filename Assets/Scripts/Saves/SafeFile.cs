using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace Saves{
    /// <summary>What reading a file gave (<see cref="SafeFile.Read{T}" />).</summary>
    internal enum ReadResult{
        /// <summary>There is no such file, and no copy of an earlier one.</summary>
        Missing,

        Read,

        /// <summary>The file was damaged or gone; the copy of the version before it was read.</summary>
        FromBackup,

        /// <summary>Neither the file nor a copy can be read; both stay where they are.</summary>
        Damaged
    }

    /// <summary>A file of a newer version of the game: it is whole, but nothing here knows how to read it.</summary>
    internal sealed class NewerFormatException : Exception{
        public NewerFormatException(string message) : base(message){ }
    }

    /// <summary>
    ///     Writes small text files so that a crash, a power cut or a full disk never leaves half a file (DEC-1343): the new text
    ///     goes into a file beside it, is flushed to the disk, and then takes the file's place in one step; the old version stays
    ///     as a copy. Uses nothing of Unity's scene, so a background thread may write.
    /// </summary>
    internal static class SafeFile{
        /// <summary>Behind the name: the file being written, and the version before the current one.</summary>
        public const string Temporary = ".tmp", Backup = ".bak";

        /// <summary>Behind the name of a file that could not be read, before the time it was moved aside.</summary>
        public const string Corrupt = ".corrupt-";

        private const int Tries = 4, PauseMs = 40; // a virus scanner or a backup program may hold the file for a moment

        /// <summary>Writes the file, and makes its folder when it is missing. Throws when it did not work; the old file is whole then.</summary>
        public static void Write(string path, string text){
            for (int left = Tries;; left--)
                try{
                    WriteOnce(path, text);
                    return;
                }
                catch (Exception e) when (left > 1 && e is IOException or UnauthorizedAccessException){
                    Thread.Sleep(PauseMs);
                }
        }

        private static void WriteOnce(string path, string text){
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + Temporary;
            byte[] bytes = new UTF8Encoding(false).GetBytes(text);
            using (FileStream file = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None)){
                file.Write(bytes, 0, bytes.Length);
                file.Flush(true); // to the disk, not only to the system's cache
            }

            if (File.Exists(path)) File.Replace(temporary, path, path + Backup, true);
            else File.Move(temporary, path);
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

        /// <summary>Keeps a damaged file under another name.</summary>
        public static void MoveAside(string path){
            try{
                File.Move(path, path + Corrupt + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException){
                Debug.LogWarning($"{Path.GetFileName(path)} could not be moved aside: {e.Message}");
            }
        }
    }
}
