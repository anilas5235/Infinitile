using System;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.WorldGen.Caves;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.World.Saves{
    /// <summary>
    ///     The voxels and biomes of one chunk by name, in as few bytes as the runs allow (GameSpec §3.4). Its light, its links and
    ///     the partitions that hold voxels follow from the voxels and are not in it. Little endian; a number with a * takes 1 byte
    ///     up to 127, else more (7 bits a byte, the lowest first):
    ///     <code>
    /// voxel names*: { u8 length, name | u8 orientation | u8 layers | u8 in liquid }
    /// runs*:        { voxel name* | length* }                       in the order of the chunk's list
    /// u8 parts:     1 = biomes, 2 = surface biomes, 4 = cave biomes; each that is there:
    ///               u8 count | { u8 length, name } | u8 per column or cell: the place of its name
    ///     </code>
    ///     The list goes up a column, then to the next z, then to the next x. Another part, another order or another size of the chunk
    ///     needs a new <see cref="RegionFile.Format" />: who does not know a part would write the chunk back without it.
    /// </summary>
    internal unsafe struct PackedChunk{
        private const byte HasBiomes = 1, HasSurface = 2, HasCaves = 4, AllParts = HasBiomes | HasSurface | HasCaves;

        internal byte* Bytes; // null: not packed (yet)
        internal int Length;

        internal void Free(){
            if (Bytes != null) UnsafeUtility.Free(Bytes, ChunkLists.Allocator);
            Bytes = null;
            Length = 0;
        }

        // ── Pack ─────────────────────────────────────────────────────────────

        /// <summary>Packs a chunk; false, and nothing kept, when it holds an id without a name or there is no memory.</summary>
        internal static bool TryPack(in ChunkVoxelData data, in ChunkNames names, out PackedChunk packed){
            packed = default;
            int runs = data.Data.CompressedLength;
            if (data.Data.Length != VoxelsPerChunk) return false;

            // The place of each voxel in the chunk's own list of names, by id; −1: not met yet
            NativeArray<int> places = new(names.Voxels.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            UnsafeUtility.MemSet(places.GetUnsafePtr(), 0xFF, places.Length * sizeof(int));
            UnsafeList<byte> head = new(4096, Allocator.Temp), body = new(runs * 3 + 4096, Allocator.Temp);
            int count = 0, start = 0;
            for (int n = 0; n < runs; n++){
                UnsafeIntervalList<ushort>.Node run = data.Data.NodeAt(n);
                if (run.Value >= names.Voxels.Length) return false;
                int place = places[run.Value];
                if (place < 0){
                    VoxelKey key = names.Voxels[run.Value];
                    if (key.Name.IsEmpty) return false;
                    places[run.Value] = place = count++;
                    PutText(ref head, key.Name.GetUnsafePtr(), key.Name.Length);
                    head.Add(key.Orientation);
                    head.Add(key.Layers);
                    head.Add(key.InLiquid);
                }

                PutNumber(ref body, place);
                PutNumber(ref body, run.Count - start);
                start = run.Count;
            }

            int parts = (data.HasBiomes ? HasBiomes : 0) | (data.HasSurfaceBiomes ? HasSurface : 0) | (data.HasCaveBiomes ? HasCaves : 0);
            body.Add((byte)parts);
            if (data.HasBiomes) PutPlaces(ref body, data.Biomes, names.Biomes);
            if (data.HasSurfaceBiomes) PutPlaces(ref body, data.SurfaceBiomes, names.Biomes);
            if (data.HasCaveBiomes) PutPlaces(ref body, data.CaveBiomeCells, names.CaveBiomeNames);

            UnsafeList<byte> counts = new(16, Allocator.Temp), runCount = new(16, Allocator.Temp);
            PutNumber(ref counts, count);
            PutNumber(ref runCount, runs);
            int length = counts.Length + head.Length + runCount.Length + body.Length;
            byte* bytes = (byte*)UnsafeUtility.Malloc(length, 1, ChunkLists.Allocator);
            if (bytes == null) return false;
            packed = new PackedChunk{ Bytes = bytes, Length = length };
            Append(ref bytes, counts);
            Append(ref bytes, head);
            Append(ref bytes, runCount);
            Append(ref bytes, body);
            return true;
        }

        private static void Append(ref byte* at, in UnsafeList<byte> part){
            UnsafeUtility.MemCpy(at, part.Ptr, part.Length);
            at += part.Length;
        }

        private static void PutNumber(ref UnsafeList<byte> into, int number){
            uint rest = (uint)number;
            for (; rest > 0x7F; rest >>= 7) into.Add((byte)(rest | 0x80));
            into.Add((byte)rest);
        }

        private static void PutText(ref UnsafeList<byte> into, byte* text, int length){
            into.Add((byte)length);
            into.AddRange(text, length);
        }

        /// <summary>The names <paramref name="cells" /> use, and for every cell the place of its name. No biome has the empty name.</summary>
        private static void PutPlaces(ref UnsafeList<byte> into, in UnsafeList<byte> cells, in NativeArray<FixedString64Bytes> names){
            int* places = stackalloc int[256];
            for (int i = 0; i < 256; i++) places[i] = -1;
            int at = into.Length, count = 0;
            into.Add(0); // the count, known at the end
            for (int i = 0; i < cells.Length; i++){
                byte cell = cells[i];
                if (places[cell] >= 0) continue;
                places[cell] = count++;
                FixedString64Bytes name = cell < names.Length ? names[cell] : default;
                PutText(ref into, name.GetUnsafePtr(), name.Length);
            }

            into[at] = (byte)count; // 256 names would be 0, but a world has at most 32 biomes
            for (int i = 0; i < cells.Length; i++) into.Add((byte)places[cells[i]]);
        }

        // ── Unpack ───────────────────────────────────────────────────────────

        /// <summary>
        ///     Makes the chunk again, without its links. False, and nothing allocated, when the bytes are not a whole chunk or name a
        ///     voxel this world does not have. A biome it does not have becomes none.
        /// </summary>
        internal readonly bool TryUnpack(in ChunkNames names, out ChunkVoxelData data){
            data = default;
            if (Bytes == null) return false;
            Reader reader = new(Bytes, Length);
            int count = reader.Number();
            if (!reader.Fine || count <= 0 || count > Length) return false;
            NativeArray<ushort> ids = new(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < count; i++){
                if (!TakeKey(ref reader, out VoxelKey key) || !names.Ids.TryGetValue(key, out ushort id)) return false;
                ids[i] = id;
            }

            int runs = reader.Number();
            if (!reader.Fine || runs <= 0 || runs > Length) return false;
            ChunkVoxelData made = new(runs + ChunkPasses.EditSlack);
            for (int n = 0; n < runs; n++){
                int place = reader.Number(), length = reader.Number();
                if (reader.Fine && (uint)place < (uint)count && length > 0 && length <= VoxelsPerChunk - made.Data.Length){
                    made.AddVoxels(ids[place], length);
                    continue;
                }

                made.Dispose();
                return false;
            }

            int parts = reader.Byte();
            bool fine = reader.Fine && made.Data.Length == VoxelsPerChunk && (parts & ~AllParts) == 0;
            if (fine && (parts & HasBiomes) != 0) fine = TakePlaces(ref reader, names.Biomes, ChunkWidth * ChunkDepth, out made.Biomes);
            if (fine && (parts & HasSurface) != 0) fine = TakePlaces(ref reader, names.Biomes, ChunkWidth * ChunkDepth, out made.SurfaceBiomes);
            if (fine && (parts & HasCaves) != 0) fine = TakePlaces(ref reader, names.CaveBiomeNames, CaveBiomes.Cells, out made.CaveBiomeCells);
            if (!fine || !reader.AtEnd){
                made.Dispose();
                return false;
            }

            data = made;
            return true;
        }

        // ── Look inside without the names of this world ──────────────────────

        /// <summary>Whether the bytes are a whole chunk, whatever its voxels are called; the thread of the save files asks.</summary>
        /// <param name="newer">They are one with something in it that this version does not know.</param>
        internal readonly bool IsWhole(out bool newer){
            newer = false;
            if (Bytes == null) return false;
            Reader reader = new(Bytes, Length);
            int count = reader.Number();
            if (!reader.Fine || count <= 0 || count > Length) return false;
            for (int i = 0; i < count; i++)
                if (!TakeKey(ref reader, out VoxelKey _)) return false;
            int runs = reader.Number(), voxels = 0;
            if (!reader.Fine || runs <= 0 || runs > Length) return false;
            for (int n = 0; n < runs; n++){
                int place = reader.Number(), length = reader.Number();
                if (!reader.Fine || (uint)place >= (uint)count || length <= 0 || length > VoxelsPerChunk - voxels) return false;
                voxels += length;
            }

            int parts = reader.Byte();
            if (!reader.Fine || voxels != VoxelsPerChunk) return false;
            newer = (parts & ~AllParts) != 0;
            if (newer) return false;
            if ((parts & HasBiomes) != 0 && !SkipPlaces(ref reader, ChunkWidth * ChunkDepth)) return false;
            if ((parts & HasSurface) != 0 && !SkipPlaces(ref reader, ChunkWidth * ChunkDepth)) return false;
            if ((parts & HasCaves) != 0 && !SkipPlaces(ref reader, CaveBiomes.Cells)) return false;
            newer = !reader.AtEnd;
            return !newer;
        }

        private static bool SkipPlaces(ref Reader reader, int cells){
            int count = reader.Byte();
            for (int i = 0; i < count; i++){
                int length = reader.Byte();
                if (length > FixedString64Bytes.UTF8MaxLengthInBytes || !reader.Has(length)) return false;
                reader.Take(length);
            }

            if (!reader.Has(cells)) return false;
            byte* places = reader.Take(cells);
            for (int i = 0; i < cells; i++)
                if (places[i] >= count) return false;
            return true;
        }

        /// <summary>Adds the voxels of a whole chunk that <paramref name="names" /> does not have to <paramref name="into" />.</summary>
        internal readonly void FindUnknown(in ChunkNames names, List<VoxelKey> into){
            Reader reader = new(Bytes, Length);
            int count = reader.Number();
            for (int i = 0; i < count; i++)
                if (TakeKey(ref reader, out VoxelKey key) && !names.Ids.ContainsKey(key)) into.Add(key);
        }

        /// <summary>Adds all voxels of a whole chunk to <paramref name="into" />; whether one of them is new there.</summary>
        internal readonly bool AddKeys(HashSet<VoxelKey> into){
            Reader reader = new(Bytes, Length);
            int count = reader.Number();
            bool any = false;
            for (int i = 0; i < count; i++)
                if (TakeKey(ref reader, out VoxelKey key)) any |= into.Add(key);
            return any;
        }

        /// <summary>Whether a whole chunk has one of these voxels.</summary>
        internal readonly bool HasAny(HashSet<VoxelKey> keys){
            Reader reader = new(Bytes, Length);
            int count = reader.Number();
            for (int i = 0; i < count; i++)
                if (TakeKey(ref reader, out VoxelKey key) && keys.Contains(key)) return true;
            return false;
        }

        private static bool TakeKey(ref Reader reader, out VoxelKey key){
            key = default;
            int length = reader.Byte();
            if (length == 0 || length > FixedString32Bytes.UTF8MaxLengthInBytes || !reader.Has(length)) return false;
            key.Name.Append(reader.Take(length), length);
            key.Orientation = reader.Byte();
            key.Layers = reader.Byte();
            key.InLiquid = reader.Byte();
            return reader.Fine;
        }

        private static bool TakePlaces(ref Reader reader, in NativeArray<FixedString64Bytes> names, int cells, out UnsafeList<byte> into){
            into = default;
            int count = reader.Byte();
            byte* indices = stackalloc byte[256];
            for (int i = 0; i < count; i++){
                int length = reader.Byte();
                if (length > FixedString64Bytes.UTF8MaxLengthInBytes || !reader.Has(length)) return false;
                FixedString64Bytes name = default;
                name.Append(reader.Take(length), length);
                indices[i] = ChunkNames.NoBiome;
                for (int k = 0; k < names.Length && length > 0; k++)
                    if (names[k].Equals(name)) indices[i] = (byte)k;
            }

            if (!reader.Has(cells)) return false;
            byte* places = reader.Take(cells);
            for (int i = 0; i < cells; i++)
                if (places[i] >= count) return false;
            into = new UnsafeList<byte>(cells, ChunkLists.Allocator);
            into.Resize(cells);
            for (int i = 0; i < cells; i++) into[i] = indices[places[i]];
            return true;
        }

        /// <summary>Reads the bytes from the front and never past their end; <see cref="Fine" /> is false once it would have.</summary>
        private struct Reader{
            private readonly byte* _bytes;
            private readonly int _length;
            private int _at;

            internal bool Fine{ get; private set; }

            internal readonly bool AtEnd => _at == _length;

            internal Reader(byte* bytes, int length){
                _bytes = bytes;
                _length = length;
                _at = 0;
                Fine = true;
            }

            internal bool Has(int count){
                Fine &= count <= _length - _at;
                return Fine;
            }

            /// <summary>The next bytes; ask <see cref="Has" /> before.</summary>
            internal byte* Take(int count){
                _at += count;
                return _bytes + _at - count;
            }

            internal byte Byte(){
                return Has(1) ? *Take(1) : (byte)0;
            }

            internal int Number(){
                uint number = 0;
                for (int shift = 0; shift < 32; shift += 7){
                    byte next = Byte();
                    number |= (uint)(next & 0x7F) << shift;
                    if ((next & 0x80) == 0) return (int)number;
                }

                Fine = false;
                return 0;
            }
        }
    }
}
