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
    ///     again, it is made from that copy instead of being generated. A kept chunk is in memory or has a copy here, never both; one
    ///     that was not loaded yet when it became kept has neither, and gets its copy once it was generated and leaves. The set
    ///     lives as long as the world, through <see cref="VoxelWorld.Regenerate" /> and another draw distance.
    /// </summary>
    internal sealed unsafe class KeptChunks : IDisposable{
        /// <summary>How many chunks round an edited one are kept with it.</summary>
        internal const int Ring = 2;

        /// <summary>
        ///     What the copies may take together. Beyond it copies go, those that left memory longest ago first: first the ones round
        ///     the edits, which the generator makes again as they were, and only then edited ones, whose edits are lost
        ///     (<see cref="EditsLost" />). At about 62 KB a chunk these are some 4,300 chunks, a square of 2,100 blocks.
        /// </summary>
        internal const long ShippedMaxBytes = 256L << 20;

        internal long MaxBytes = ShippedMaxBytes;

        /// <summary>
        ///     The world was built again and is still loading round the player: all chunks that were loaded are copies now, and most go
        ///     back into memory at once. Until then the copies may take twice as much, so that no edit is given up for a moment.
        /// </summary>
        internal bool WaitsForLoading;

        /// <summary>Tests only: no copy gets packed, as if there was no memory for it.</summary>
        internal bool FailsToPack;

        private sealed class Copy{
            internal int2 Position;
            internal PackedChunk* Packed; // the job fills it; the object keeps it when it is used again
            internal ChunkVoxelData Raw; // until it is packed, and for good when that fails
            internal long Size;
            internal JobHandle Packing;
            internal bool Pending; // in _pending
            internal bool Reading; // a chunk is being made from it
            internal bool Edited; // in which of the two lists it is
            internal readonly LinkedListNode<Copy> Node;

            internal Copy(){
                Node = new LinkedListNode<Copy>(this);
            }
        }

        private readonly Dictionary<int2, bool> _kept = new(256); // true: edited, false: in the ring round one
        private readonly Dictionary<int2, Copy> _copies = new(64);
        private readonly LinkedList<Copy> _ring = new(), _edited = new(); // the copies, the longest here first
        private readonly List<Copy> _pending = new(64); // whose packing nobody has looked at yet
        private readonly Stack<Copy> _unused = new();

        private ChunkNames _names;
        private string[] _biomes = Array.Empty<string>();
        private bool _saidPacking;
        private long _reading; // of Bytes, the copies a chunk is being made from

        internal KeptChunks(VoxelRegistry registry){
            _names = new ChunkNames(registry, _biomes);
        }

        /// <summary>Chunks that are kept, loaded or not.</summary>
        internal int Count => _kept.Count;

        internal int CopyCount => _copies.Count;

        /// <summary>What the packed copies take. One that is still being packed counts from the moment it is done.</summary>
        internal long Bytes{ get; private set; }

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
            return _kept.TryGetValue(chunk, out bool edited) && edited;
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
            if (_kept.TryGetValue(chunk, out bool edited) && edited) return;
            _kept[chunk] = true;
            for (int x = -Ring; x <= Ring; x++)
            for (int z = -Ring; z <= Ring; z++)
                _kept.TryAdd(chunk + new int2(x, z), false);
        }

        // ── Out of memory ────────────────────────────────────────────────────

        /// <summary>
        ///     A loaded chunk leaves memory. The data of a kept one is taken over, so there is nothing to copy and the caller finds
        ///     the chunk without its voxels; then a worker thread packs it. Never throws.
        /// </summary>
        internal void Leaving(Chunk chunk){
            if (!_kept.TryGetValue(chunk.Position, out bool edited)) return;
            using StageMarker.Scope _ = VoxelProfilerMarkers.ChunkKeep.Auto();
            Copy copy = null;
            try{
                if (_copies.TryGetValue(chunk.Position, out Copy old)) Release(old); // cannot be: it was loaded
                copy = _unused.Count > 0 ? _unused.Pop() : New();
                _copies.Add(chunk.Position, copy);
                copy.Position = chunk.Position;
                copy.Edited = edited;
                (edited ? _edited : _ring).AddLast(copy.Node);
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
            }
        }

        private static Copy New(){
            Copy copy = new(){ Packed = (PackedChunk*)UnsafeUtility.Malloc(sizeof(PackedChunk), UnsafeUtility.AlignOf<PackedChunk>(), ChunkLists.Allocator) };
            *copy.Packed = default;
            return copy;
        }

        /// <summary>Once a frame: starts the packing, takes what is packed, and keeps the copies under <see cref="MaxBytes" />.</summary>
        internal void Update(){
            if (_pending.Count > 0) TakePacked();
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
                    VoxelEngineLogger.Error<KeptChunks>($"Chunk {copy.Position.x}, {copy.Position.y} could not be packed; it is kept, but takes more memory (said once)");
                _saidPacking = true;
            }

            Bytes += copy.Size;
            if (copy.Reading) _reading += copy.Size;
        }

        private bool GiveUpOldest(LinkedList<Copy> copies){
            LinkedListNode<Copy> node = copies.First;
            while (node != null && (node.Value.Reading || node.Value.Pending)) node = node.Next;
            if (node == null) return false;
            Copy copy = node.Value;
            if (copy.Edited){
                _kept[copy.Position] = false; // the generator makes it; what is round it stays kept
                if (EditsLost++ == 0)
                    VoxelEngineLogger.Error<KeptChunks>(
                        $"The changed chunks take more than {MaxBytes >> 20} MB: the edits in chunk {copy.Position.x}, {copy.Position.y} are lost, and more may follow (said once)");
                LostAt = Time.unscaledTime;
            }

            Release(copy);
            return true;
        }

        /// <summary>When edits were lost last, in <see cref="Time.unscaledTime" />.</summary>
        internal float LostAt{ get; set; } = float.NegativeInfinity;

        // ── Back into memory ─────────────────────────────────────────────────

        internal bool HasCopy(int2 chunk){
            return _copies.ContainsKey(chunk);
        }

        /// <summary>
        ///     What the job that makes the chunk reads, after <paramref name="ready" />. The copy stays until the chunk is
        ///     <see cref="Loaded" />, or until <see cref="EndRead" />, when it is not.
        /// </summary>
        internal KeptChunkSource BeginRead(int2 chunk, out JobHandle ready){
            Copy copy = _copies[chunk];
            if (!copy.Reading) _reading += copy.Size;
            copy.Reading = true;
            ready = copy.Packing;
            return new KeptChunkSource{ Packed = copy.Packed, Raw = copy.Raw };
        }

        /// <summary>The chunk is in memory again: its copy goes, as an edit would make it wrong.</summary>
        internal void Loaded(int2 chunk){
            if (_copies.TryGetValue(chunk, out Copy copy)) Release(copy);
        }

        /// <summary>The chunk was not made after all; the job that read the copy is over.</summary>
        internal void EndRead(int2 chunk){
            if (_copies.TryGetValue(chunk, out Copy copy)) StopReading(copy);
        }

        private void StopReading(Copy copy){
            if (copy.Reading) _reading -= copy.Size;
            copy.Reading = false;
        }

        // ── The end ──────────────────────────────────────────────────────────

        private void Release(Copy copy){
            if (copy.Pending) Packed(copy);
            StopReading(copy);
            Bytes -= copy.Size;
            copy.Size = 0;
            copy.Packed->Free();
            copy.Raw.Dispose();
            copy.Raw = default;
            copy.Node.List?.Remove(copy.Node);
            _copies.Remove(copy.Position);
            _unused.Push(copy);
        }

        private void CompletePacking(){
            foreach (Copy copy in _pending)
                if (copy.Pending)
                    Packed(copy);
            _pending.Clear();
        }

        /// <summary>Forgets every edit: another world begins. No chunk may be in the making.</summary>
        internal void Clear(){
            CompletePacking();
            foreach (Copy copy in _copies.Values.ToArray()) Release(copy);
            _kept.Clear();
        }

        public void Dispose(){
            Clear();
            while (_unused.Count > 0) UnsafeUtility.Free(_unused.Pop().Packed, ChunkLists.Allocator);
            _names.Dispose();
        }
    }
}
