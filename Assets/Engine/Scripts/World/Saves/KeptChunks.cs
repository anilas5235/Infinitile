using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Registry;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.World.Saves{
    /// <summary>
    ///     The chunks that are not left to the generator (GameSpec §3.3): every edited one and those up to <see cref="Ring" /> chunks
    ///     round it. When one of them leaves memory, its data comes here and is packed on a worker thread; when it is loaded
    ///     again, it is made from that copy instead of being generated. In a saved world they are on the disk as well
    ///     (<see cref="SavedChunks" />), and one the disk has as it is needs no copy: it is read when it is loaded again. A kept chunk
    ///     is in memory, has a copy here or is on the disk; one that was not loaded yet when it became kept has nothing until it
    ///     was generated and leaves. The set lives as long as the world, through <see cref="VoxelWorld.Regenerate" /> and another
    ///     draw distance.
    /// </summary>
    internal sealed unsafe partial class KeptChunks : IDisposable{
        /// <summary>How many chunks round an edited one are kept with it.</summary>
        internal const int Ring = 2;

        /// <summary>
        ///     What the copies that are not on the disk may take together. Beyond it copies go, those that left memory longest ago first: first the ones round
        ///     the edits, which the generator makes again as they were, and only then edited ones, whose edits are lost
        ///     (<see cref="EditsLost" />). At about 62 KB a chunk these are some 4,300 chunks, a square of 2,100 blocks. In a saved
        ///     world they are written long before (<see cref="WriteAtOnceBytes" />), so it only counts while the disk does not work.
        /// </summary>
        internal const long ShippedMaxBytes = 256L << 20;

        internal long MaxBytes = ShippedMaxBytes;

        /// <summary>What the copies may take that the disk has as well: chunks that were read or written, and may be wanted in a moment.</summary>
        internal long MaxCleanBytes = 16L << 20;

        /// <summary>
        ///     The world was built again and is still loading round the player: all chunks that were loaded are copies now, and most go
        ///     back into memory at once. Until then the copies may take twice as much, so that no edit is given up for a moment.
        /// </summary>
        internal bool WaitsForLoading;

        /// <summary>Tests only: no copy gets packed, as if there was no memory for it.</summary>
        internal bool FailsToPack;

        /// <summary>Tests only: a chunk that leaves is not taken over, as if there was no memory for the copy.</summary>
        internal bool FailsToKeep;

        /// <summary>What is known of a kept chunk.</summary>
        private sealed class Entry{
            internal int2 Position;
            internal bool Edited; // false: in the ring round an edited one

            /// <summary>Counts every edit, and everything else that makes what is here differ from the disk.</summary>
            internal uint Version = 1;

            internal uint Saved; // the version on the disk; 0: none, or one that has to be written again
            internal uint Taken; // the version on its way to the disk; 0: none
            internal bool OnDisk; // there is a record, maybe an old one
            internal bool Wanted; // asked for, and no answer yet
            internal ChunkStamp Stamp; // what generated it
            internal Copy Copy;

            internal bool Clean => OnDisk && Saved == Version;
        }

        private sealed class Copy{
            internal Entry Entry;
            internal PackedChunk* Packed; // the job fills it; the object keeps it when it is used again
            internal ChunkVoxelData Raw; // until it is packed, and for good when that fails
            internal long Size;
            internal JobHandle Packing;
            internal bool Pending; // in _pending
            internal bool Reading; // a chunk is being made from it
            internal bool Clean; // the disk has the same; in which of the lists it is and where it counts
            internal readonly LinkedListNode<Copy> Node;

            internal Copy(){
                Node = new LinkedListNode<Copy>(this);
            }
        }

        private readonly Dictionary<int2, Entry> _kept = new(256);
        private readonly LinkedList<Copy> _ring = new(), _edited = new(), _clean = new(); // the copies, the longest here first
        private readonly List<Copy> _pending = new(64); // whose packing nobody has looked at yet
        private readonly Stack<Copy> _unused = new();

        private ChunkNames _names;
        private readonly List<ChunkNames> _oldNames = new(); // jobs may still read them
        private string[] _biomes = Array.Empty<string>();
        private readonly int _firstUnknown;
        private int _unknown; // voxels this version does not have
        private ChunkStamp _stamp;
        private bool _saidPacking;
        private long _reading; // of Bytes, the copies a chunk is being made from

        internal KeptChunks(VoxelRegistry registry, SavedChunks store = null){
            _names = new ChunkNames(registry, _biomes);
            _firstUnknown = registry.FirstUnknown;
            if (store != null) Use(store);
        }

        /// <summary>The loaded chunks; null while there is no chunk store.</summary>
        internal ChunkManager Loaded{ private get; set; }

        /// <summary>Chunks that are kept, loaded or not.</summary>
        internal int Count => _kept.Count;

        internal int CopyCount => _ring.Count + _edited.Count + _clean.Count;

        /// <summary>What the packed copies take that are nowhere else. One that is still being packed counts from the moment it is done.</summary>
        internal long Bytes{ get; private set; }

        /// <summary>What the copies take that the disk has as well.</summary>
        internal long CleanBytes{ get; private set; }

        /// <summary>Whether a chunk that left is not packed yet.</summary>
        internal bool IsPacking => _pending.Count > 0;

        /// <summary>How many edited chunks were given up because of <see cref="MaxBytes" />.</summary>
        internal int EditsLost{ get; private set; }

        /// <summary>The names for the job that makes chunks from the copies; read them when it starts.</summary>
        internal ChunkNames Names => _names;

        internal bool IsKept(int2 chunk){
            return _kept.ContainsKey(chunk);
        }

        internal bool IsEdited(int2 chunk){
            return _kept.TryGetValue(chunk, out Entry entry) && entry.Edited;
        }

        /// <summary>What generates the chunks from now on; call it when those of before are out of memory.</summary>
        internal void SetStamp(ChunkStamp stamp){
            _stamp = stamp;
        }

        /// <summary>
        ///     The biomes of the generation config in use, by index: the copies name them. Call it while no chunk is being made from a
        ///     copy.
        /// </summary>
        internal void SetBiomes(string[] biomes){
            if (_biomes.SequenceEqual(biomes)) return;
            CompletePacking(); // with the names of before
            _names.SetBiomes(biomes);
            _biomes = (string[])biomes.Clone();
        }

        /// <summary>A chunk was edited (<see cref="ChunkManager.ChunkEdited" />); a long console fill calls this many times per frame.</summary>
        internal void Edited(int2 chunk){
            Entry entry = Keep(chunk);
            entry.Version++; // every time: a save may have taken the chunk a moment ago
            if (entry.Edited) return;
            entry.Edited = true;
            KeepRound(chunk);
        }

        private void KeepRound(int2 chunk){
            for (int x = -Ring; x <= Ring; x++)
            for (int z = -Ring; z <= Ring; z++)
                Keep(chunk + new int2(x, z));
        }

        private Entry Keep(int2 chunk){
            if (_kept.TryGetValue(chunk, out Entry entry)) return entry;
            entry = new Entry{ Position = chunk };
            _kept.Add(chunk, entry);
            return entry;
        }

        // ── Out of memory ────────────────────────────────────────────────────

        /// <summary>
        ///     A loaded chunk leaves memory. The data of a kept one is taken over, so there is nothing to copy and the caller finds
        ///     the chunk without its voxels; then a worker thread packs it. One that the disk has as it is just goes. Never throws.
        /// </summary>
        internal void Leaving(Chunk chunk){
            if (!_kept.TryGetValue(chunk.Position, out Entry entry) || entry.Clean) return;
            using StageMarker.Scope _ = VoxelProfilerMarkers.ChunkKeep.Auto();
            Copy copy = null;
            try{
                if (entry.Copy != null) Release(entry.Copy); // cannot be: it was loaded
                Stamp(entry);
                copy = Make(entry);
                if (FailsToKeep) throw new OutOfMemoryException("this error belongs to the test");
                _pending.Add(copy);
                copy.Pending = true;
                copy.Raw = chunk.VoxelData;
                chunk.VoxelData = default; // from here on the edits are safe, whatever fails
                if (!FailsToPack) copy.Packing = new PackChunkJob{ Names = _names, Data = copy.Raw, Into = copy.Packed }.Schedule();
            }
            catch (Exception e){
                // With the data taken over the copy works as it is, only bigger; Update finds it unpacked
                VoxelEngineLogger.Error<KeptChunks>(copy is{ Raw: { Data: { Length: > 0 } } }
                    ? $"Chunk {chunk.Position.x}, {chunk.Position.y} could not be packed; its edits are kept: {e}"
                    : $"Chunk {chunk.Position.x}, {chunk.Position.y} could not be kept: {e}");
                if (copy is{ Raw: { Data: { Length: > 0 } } }) return;
                if (entry.Edited){
                    EditsLost++;
                    LostAt = Time.unscaledTime;
                }

                GoBack(entry);
                if (entry.Copy != null) Release(entry.Copy); // without data it would hide what the disk has
            }
        }

        private void Stamp(Entry entry){
            if (!entry.Stamp.IsSet) entry.Stamp = _stamp;
        }

        /// <summary>A copy without data for a chunk that has none, in its list.</summary>
        private Copy Make(Entry entry){
            Copy copy = _unused.Count > 0 ? _unused.Pop() : New();
            copy.Entry = entry;
            copy.Clean = entry.Clean;
            entry.Copy = copy;
            ListOf(copy).AddLast(copy.Node);
            return copy;
        }

        private LinkedList<Copy> ListOf(Copy copy){
            return copy.Clean ? _clean : copy.Entry.Edited ? _edited : _ring;
        }

        private static Copy New(){
            Copy copy = new(){ Packed = (PackedChunk*)UnsafeUtility.Malloc(sizeof(PackedChunk), UnsafeUtility.AlignOf<PackedChunk>(), ChunkLists.Allocator) };
            *copy.Packed = default;
            return copy;
        }

        /// <summary>Puts the size of a copy into the sum it belongs to, or takes it out (<paramref name="sign" /> −1).</summary>
        private void Weigh(Copy copy, int sign){
            if (copy.Clean) CleanBytes += sign * copy.Size;
            else{
                Bytes += sign * copy.Size;
                if (copy.Reading) _reading += sign * copy.Size;
            }
        }

        /// <summary>The version or what the disk has changed: the copy goes into the list it belongs to now.</summary>
        private void Sort(Entry entry){
            if (entry.Copy is not{ } copy || copy.Clean == entry.Clean) return;
            Weigh(copy, -1);
            copy.Node.List?.Remove(copy.Node);
            copy.Clean = entry.Clean;
            ListOf(copy).AddLast(copy.Node);
            Weigh(copy, 1);
        }

        /// <summary>
        ///     Once a frame: starts the packing, takes what is packed and what the disk gave, and keeps the copies under
        ///     <see cref="MaxBytes" />.
        /// </summary>
        internal void Update(){
            TakeFromDisk();
            if (_pending.Count > 0) TakePacked();
            while (CleanBytes > MaxCleanBytes && GiveUpOldest(_clean)){ }

            long most = WaitsForLoading ? 2 * MaxBytes : MaxBytes;
            // Copies in use are free in a moment: no edit is given up for them
            while (Bytes - _reading > most && GiveUpOldest(_ring)){ }

            while (Bytes - _reading > most && GiveUpOldest(_edited)){ }
        }

        private void TakePacked(){
            JobHandle.ScheduleBatchedJobs(); // else they may wait for somebody who completes a job
            int left = 0;
            for (int i = 0; i < _pending.Count; i++){
                Copy copy = _pending[i];
                if (!copy.Pending) continue; // released meanwhile
                if (copy.Packing.IsCompleted) Packed(copy);
                else _pending[left++] = copy;
            }

            _pending.RemoveRange(left, _pending.Count - left);
        }

        /// <summary>The job of a copy is over: its data is packed and gone, or stays the copy.</summary>
        private void Packed(Copy copy){
            copy.Packing.Complete();
            copy.Packing = default;
            copy.Pending = false;
            if (copy.Packed->Bytes != null){
                copy.Raw = default; // the job released it
                copy.Size = copy.Packed->Length;
            }
            else{
                copy.Size = (long)copy.Raw.Data.Capacity * UnsafeUtility.SizeOf<Utils.Collections.UnsafeIntervalList<ushort>.Node>();
                if (!_saidPacking)
                    VoxelEngineLogger.Error<KeptChunks>($"Chunk {copy.Entry.Position.x}, {copy.Entry.Position.y} could not be packed; it is kept, but takes more memory (said once)");
                _saidPacking = true;
            }

            Weigh(copy, 1);
        }

        private bool GiveUpOldest(LinkedList<Copy> copies){
            LinkedListNode<Copy> node = copies.First;
            // One on its way to the disk is free in a moment, and its late answer must not meet another chunk
            while (node != null && (node.Value.Reading || node.Value.Pending || node.Value.Entry.Taken != 0)) node = node.Next;
            if (node == null) return false;
            Copy copy = node.Value;
            Entry entry = copy.Entry;
            if (!copy.Clean){
                if (entry.Edited){
                    if (EditsLost++ == 0)
                        VoxelEngineLogger.Error<KeptChunks>(
                            $"The changed chunks take more than {MaxBytes >> 20} MB: the edits in chunk {entry.Position.x}, {entry.Position.y} are lost, and more may follow (said once)");
                    LostAt = Time.unscaledTime;
                }

                GoBack(entry);
            }

            Release(copy);
            return true;
        }

        /// <summary>What memory had of the chunk is lost: what the last save had is there again, or the generator makes it.</summary>
        private static void GoBack(Entry entry){
            if (entry.OnDisk) entry.Saved = entry.Version;
            else Forget(entry);
        }

        /// <summary>Nothing of the chunk is left: the generator makes it. What is round it stays kept, and it is as one of these.</summary>
        private static void Forget(Entry entry){
            entry.Edited = entry.OnDisk = false;
            entry.Saved = 0;
            entry.Stamp = default;
            entry.Version++;
        }

        /// <summary>When edits were lost last, in <see cref="Time.unscaledTime" />.</summary>
        internal float LostAt{ get; set; } = float.NegativeInfinity;

        // ── Back into memory ─────────────────────────────────────────────────

        internal bool HasCopy(int2 chunk){
            return _kept.TryGetValue(chunk, out Entry entry) && entry.Copy != null;
        }

        /// <summary>
        ///     What the job that makes the chunk reads, after <paramref name="ready" />. The copy stays until the chunk is
        ///     <see cref="WasLoaded" />, or until <see cref="EndRead" />, when it is not.
        /// </summary>
        internal KeptChunkSource BeginRead(int2 chunk, out JobHandle ready){
            Copy copy = _kept[chunk].Copy;
            if (!copy.Reading){
                Weigh(copy, -1);
                copy.Reading = true;
                Weigh(copy, 1);
            }

            ready = copy.Packing;
            return new KeptChunkSource{ Packed = copy.Packed, Raw = copy.Raw };
        }

        /// <summary>The chunk is in memory again: its copy goes, as an edit would make it wrong.</summary>
        internal void WasLoaded(int2 chunk){
            if (_kept.TryGetValue(chunk, out Entry entry) && entry.Copy != null) Release(entry.Copy);
        }

        /// <summary>The chunk was not made after all; the job that read the copy is over.</summary>
        internal void EndRead(int2 chunk){
            if (_kept.TryGetValue(chunk, out Entry entry) && entry.Copy != null) StopReading(entry.Copy);
        }

        private void StopReading(Copy copy){
            if (!copy.Reading) return;
            Weigh(copy, -1);
            copy.Reading = false;
            Weigh(copy, 1);
        }

        // ── The end ──────────────────────────────────────────────────────────

        private void Release(Copy copy){
            if (copy.Pending) Packed(copy);
            StopReading(copy);
            Weigh(copy, -1);
            copy.Size = 0;
            copy.Packed->Free();
            copy.Raw.Dispose();
            copy.Raw = default;
            copy.Node.List?.Remove(copy.Node);
            copy.Entry.Copy = null;
            copy.Entry = null;
            _unused.Push(copy);
        }

        private void CompletePacking(){
            foreach (Copy copy in _pending)
                if (copy.Pending)
                    Packed(copy);
            _pending.Clear();
            foreach (Snapshot snapshot in _packing) snapshot.Packing.Complete();
        }

        /// <summary>
        ///     Forgets every edit: another world begins. A saved world keeps on the disk what it has, but nothing more is written
        ///     there. No chunk may be in the making.
        /// </summary>
        internal void Clear(){
            LetGo();
            CompletePacking();
            foreach (Entry entry in _kept.Values)
                if (entry.Copy != null)
                    Release(entry.Copy);
            _kept.Clear();
        }

        public void Dispose(){
            Clear();
            while (_unused.Count > 0) UnsafeUtility.Free(_unused.Pop().Packed, ChunkLists.Allocator);
            while (_freeSnapshots.Count > 0) _freeSnapshots.Pop().Free();
            foreach (ChunkNames names in _oldNames) names.Dispose();
            _oldNames.Clear();
            _names.Dispose();
        }
    }
}
