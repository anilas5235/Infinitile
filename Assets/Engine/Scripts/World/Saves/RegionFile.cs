using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Engine.Scripts.Utils;
using Unity.Mathematics;

namespace Engine.Scripts.World.Saves{
    /// <summary>What made a chunk: the version of the generator and the start of its settings' hash. It stays with the chunk for good.</summary>
    internal struct ChunkStamp{
        internal const int Bytes = 10;

        internal ushort Generator; // 0: not known yet
        internal ulong Settings;

        internal bool IsSet => Generator != 0;

        /// <param name="version">The generator's version.</param>
        /// <param name="settingsHash">As <c>WorldGenSettings.SettingsHash</c> gives it, <c>sha1:</c> and hex digits.</param>
        internal static ChunkStamp Of(int version, string settingsHash){
            int start = settingsHash.IndexOf(':') + 1;
            return new ChunkStamp{
                Generator = (ushort)version, Settings = ulong.Parse(settingsHash.Substring(start, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
            };
        }
    }

    /// <summary>
    ///     The form of a region file, <see cref="Side" /> x <see cref="Side" /> chunks (GameSpec §3.4). Little endian:
    ///     <code>
    /// "IVRG" | u16 format | u32 crc of these 6 bytes                         the same in every later format
    /// u8 side | u8 compression (1 deflate) | u16 chunk height | i32 x | i32 z
    /// 256 x { u32 offset | u32 length | u32 length unpacked | u32 crc | u8 kind }   kind 0 none, 1 edited, 2 round an edited one
    /// u32 crc of everything after the first 10 bytes
    /// the records, deflated each: u16 generator version | u64 settings hash | <see cref="PackedChunk" />
    ///     </code>
    ///     The checksum over the table is there because a damaged table would look like one without chunks, and the next save would
    ///     write over them; the one over the format because a single wrong bit would look like a newer version.
    /// </summary>
    internal static class RegionFile{
        internal const string Extension = ".ivr";

        /// <summary>
        ///     Counts up with every change of what a file or a record holds, also when something is only added: a game that does not
        ///     know the number leaves the file alone, and one that does not notice would write it back without the new part.
        /// </summary>
        internal const ushort Format = 1;

        /// <summary>For the player, about a file or a record of a later format.</summary>
        internal const string Newer = "These blocks were saved by a newer version of the game.";

        internal const int Side = 16, Chunks = Side * Side;

        private const int FixedBytes = 10, EntryBytes = 17, TableStart = FixedBytes + 12;

        /// <summary>The bytes before the first record.</summary>
        internal const int HeadBytes = TableStart + Chunks * EntryBytes + 4;

        /// <summary>No chunk takes more than this: a run for every voxel with the longest numbers.</summary>
        internal const int MostUnpacked = 8 << 20;

        /// <summary>Where the record of a chunk is.</summary>
        internal struct Record{
            internal uint Offset, Length, Unpacked, Crc;
            internal byte Kind;

            internal bool Exists => Kind != 0;
            internal bool Edited => Kind == KindEdited;
        }

        internal const byte KindEdited = 1, KindRing = 2;

        // ── Places ───────────────────────────────────────────────────────────

        internal static int2 RegionOf(int2 chunk){
            return chunk >> 4;
        }

        internal static int IndexOf(int2 chunk){
            return (chunk.x & Side - 1) + (chunk.y & Side - 1) * Side;
        }

        internal static int2 ChunkAt(int2 region, int index){
            return region * Side + new int2(index % Side, index / Side);
        }

        internal static string NameOf(int2 region){
            return string.Format(CultureInfo.InvariantCulture, "r.{0}.{1}{2}", region.x, region.y, Extension);
        }

        private static readonly Regex Name = new("^r\\.(-?[0-9]{1,9})\\.(-?[0-9]{1,9})\\.ivr$", RegexOptions.CultureInvariant);

        internal static bool TryRegionOf(string fileName, out int2 region){
            region = default;
            Match match = Name.Match(fileName);
            if (!match.Success) return false;
            region = new int2(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
            return NameOf(region) == fileName;
        }

        // ── The head ─────────────────────────────────────────────────────────

        internal static void WriteHead(byte[] into, int2 region, Record[] table){
            into[0] = (byte)'I';
            into[1] = (byte)'V';
            into[2] = (byte)'R';
            into[3] = (byte)'G';
            Put16(into, 4, Format);
            Put32(into, 6, Crc32.Of(into, 0, 6));
            into[FixedBytes] = Side;
            into[FixedBytes + 1] = 1;
            Put16(into, FixedBytes + 2, VoxelConstants.ChunkHeight);
            Put32(into, FixedBytes + 4, (uint)region.x);
            Put32(into, FixedBytes + 8, (uint)region.y);
            int at = TableStart;
            foreach (Record record in table){
                Put32(into, at, record.Offset);
                Put32(into, at + 4, record.Length);
                Put32(into, at + 8, record.Unpacked);
                Put32(into, at + 12, record.Crc);
                into[at + 16] = record.Kind;
                at += EntryBytes;
            }

            Put32(into, at, Crc32.Of(into, FixedBytes, at - FixedBytes));
        }

        /// <summary>
        ///     Reads the table. Throws a <see cref="FormatException" /> for bytes that are no whole head of this region, and a
        ///     <see cref="NewerFormatException" /> for a later format.
        /// </summary>
        internal static Record[] ReadHead(byte[] bytes, int length, int2 region){
            if (length < FixedBytes || bytes[0] != 'I' || bytes[1] != 'V' || bytes[2] != 'R' || bytes[3] != 'G' || Get32(bytes, 6) != Crc32.Of(bytes, 0, 6))
                throw new FormatException("the file does not begin like a region");
            int format = Get16(bytes, 4);
            if (format > Format) throw new NewerFormatException(Newer);
            if (format != Format || length < HeadBytes || Get32(bytes, HeadBytes - 4) != Crc32.Of(bytes, FixedBytes, HeadBytes - 4 - FixedBytes))
                throw new FormatException("the table is damaged");
            if (bytes[FixedBytes] != Side || bytes[FixedBytes + 1] != 1) throw new FormatException("the region has another form");
            if (Get16(bytes, FixedBytes + 2) != VoxelConstants.ChunkHeight) throw new FormatException("the chunks have another height");
            if ((int)Get32(bytes, FixedBytes + 4) != region.x || (int)Get32(bytes, FixedBytes + 8) != region.y) throw new FormatException("the region belongs somewhere else");
            Record[] table = new Record[Chunks];
            for (int i = 0; i < Chunks; i++){
                int at = TableStart + i * EntryBytes;
                table[i] = new Record{
                    Offset = Get32(bytes, at), Length = Get32(bytes, at + 4), Unpacked = Get32(bytes, at + 8), Crc = Get32(bytes, at + 12), Kind = bytes[at + 16]
                };
            }

            return table;
        }

        // ── Numbers ──────────────────────────────────────────────────────────

        internal static void Put16(byte[] into, int at, int number){
            into[at] = (byte)number;
            into[at + 1] = (byte)(number >> 8);
        }

        internal static void Put32(byte[] into, int at, uint number){
            for (int i = 0; i < 4; i++) into[at + i] = (byte)(number >> 8 * i);
        }

        internal static void Put64(byte[] into, int at, ulong number){
            for (int i = 0; i < 8; i++) into[at + i] = (byte)(number >> 8 * i);
        }

        internal static int Get16(byte[] from, int at){
            return from[at] | from[at + 1] << 8;
        }

        internal static uint Get32(byte[] from, int at){
            return from[at] | (uint)from[at + 1] << 8 | (uint)from[at + 2] << 16 | (uint)from[at + 3] << 24;
        }

        internal static ulong Get64(byte[] from, int at){
            return Get32(from, at) | (ulong)Get32(from, at + 4) << 32;
        }
    }
}
