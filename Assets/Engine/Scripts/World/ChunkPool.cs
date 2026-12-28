using System;
using System.Collections.Generic;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Unity.Mathematics;
using static Engine.Scripts.Jobs.Core.PriorityUtil;
using static Engine.Scripts.Utils.VoxelConstants;
using static Unity.Mathematics.math;

namespace Engine.Scripts.World{
    /// <summary>
    ///     Which chunks and partitions are active, i.e. have their geometry in the renderer or need none. Holds a fixed
    ///     number of both, sized from the draw distance, and evicts the farthest from the focus first
    ///     (<see cref="EvictionQueue" />). Bookkeeping only: nothing in the scene belongs to a chunk.
    /// </summary>
    internal class ChunkPool{
        // Per active chunk one bit per partition: bit p is set while partition p is active
        private readonly Dictionary<int2, uint> _activePartitions;
        private readonly int _chunkPoolSize;
        private readonly EvictionQueue _chunkQueue;
        private readonly int _partitionPoolSize;
        private readonly EvictionQueue _partitionQueue;
        private readonly int _reach;
        internal Action<int2> OnChunkEvicted;
        internal Action<int3> OnPartitionEvicted;
        private bool _emitEvictionEvents = true;

        private Focus _focus;

        /// <summary>
        ///     Constructs a pool sized from the draw distance.
        /// </summary>
        internal ChunkPool(VoxelEngineSettings settings){
            _reach = settings.Chunk.LoadDistance;
            _chunkPoolSize = (settings.Chunk.ActiveDrawDistance + 2).SquareSize();
            _activePartitions = new Dictionary<int2, uint>(_chunkPoolSize);
            _partitionPoolSize = settings.Chunk.ActiveDrawDistance.SquareSize() * PartitionsPerChunk;

            // The queues hold at most one entry over the pool size before a reclaim
            _chunkQueue = new EvictionQueue(_chunkPoolSize + 1, true);
            _partitionQueue = new EvictionQueue(_partitionPoolSize + 1, false);
        }

        /// <summary>Whether a partition is active: its geometry was requested, or it needs none.</summary>
        internal bool IsPartitionActive(int3 pos){
            return (uint)pos.y < PartitionsPerChunk && (ActivePartitionMask(pos.xz) & (1u << pos.y)) != 0;
        }

        /// <summary>
        ///     Updates focus and queue priorities.
        /// </summary>
        internal void FocusUpdate(Focus focus){
            FocusUpdateChunks(focus);
            FocusUpdatePartitions(focus);
        }

        /// <summary>
        ///     The first half of <see cref="FocusUpdate" />: sets the focus and reprioritises the chunk queue. The
        ///     scheduler runs the two halves as separate items of the frame's budget.
        /// </summary>
        internal void FocusUpdateChunks(Focus focus){
            bool jumped = cmax(abs(focus.Pos.xz - _focus.Pos.xz)) > MaxFlightChunks;
            _focus = focus;
            _chunkQueue.UpdateFocus(focus);
            LeftBehind = (LeftBehind || jumped) && FarthestIsOutOfReach();
        }

        /// <summary>
        ///     Chunks the focus moves at most between two focus checks in a flight, three times the fastest one. A
        ///     longer way is a jump. With a check every 0.5 s a flight of more than about 260 to 320 blocks per second
        ///     counts as one too, by where in a chunk it starts.
        /// </summary>
        internal const int MaxFlightChunks = 4;

        /// <summary>
        ///     True after a jump while chunks beyond the load distance are active. The pool holds more than the draw
        ///     window, so without <see cref="EvictLeftBehind" /> a part of the old place would stay drawn for good. A
        ///     flight leaves its chunks to the pool: they lie next to the window and are there when the player turns.
        /// </summary>
        internal bool LeftBehind{ get; private set; }

        /// <summary>
        ///     Evicts the farthest chunk while <see cref="LeftBehind" /> (DEC-1220). Chunks inside the load distance stay:
        ///     the new place would generate them again.
        /// </summary>
        internal void EvictLeftBehind(){
            if (!LeftBehind) return;
            ReclaimChunk(_chunkQueue.DequeueColumn());
            LeftBehind = FarthestIsOutOfReach();
        }

        /// <summary>The chunk <see cref="EvictLeftBehind" /> takes next; only valid while <see cref="LeftBehind" />.</summary>
        internal int2 NextLeftBehind => _chunkQueue.FirstColumn;

        private bool FarthestIsOutOfReach(){
            return _chunkQueue.Count > 0 && cmax(abs(_chunkQueue.FirstColumn - _focus.Pos.xz)) > _reach;
        }

        /// <summary>The second half of <see cref="FocusUpdate" />: reprioritises the partition queue.</summary>
        internal void FocusUpdatePartitions(Focus focus){
            _focus = focus;
            _partitionQueue.UpdateFocus(focus);
        }

        private float PriorityCalc(int3 position){
            return EvictionPriority(ref position, ref _focus);
        }

        /// <summary>
        ///     Returns whether a chunk is active (rendered).
        /// </summary>
        internal bool IsChunkActive(int2 pos){
            return _activePartitions.ContainsKey(pos);
        }

        internal float GetPartitionPrioThreshold(){
            return _partitionQueue.Count < _partitionPoolSize
                ? float.MinValue
                : PriorityCalc(_partitionQueue.First);
        }

        /// <summary>
        ///     Makes a partition active, and its chunk with it. A full pool gives up its farthest chunk or partition for
        ///     it, with the eviction events; that can be the claimed partition itself.
        /// </summary>
        internal void ClaimPartition(int3 position){
            if (IsPartitionActive(position))
                throw new InvalidOperationException($"Partition ({position}) already active");

            using StageMarker.Scope _ = VoxelProfilerMarkers.PoolClaimPartition.Auto();
            if (!IsChunkActive(position.xz)){
                if (_chunkQueue.Count >= _chunkPoolSize) ReclaimChunk(_chunkQueue.DequeueColumn());
                _activePartitions.Add(position.xz, 0);
                _chunkQueue.Enqueue(position.xz);
            }

            _activePartitions[position.xz] |= 1u << position.y;
            _partitionQueue.Enqueue(position);
            if (_partitionQueue.Count > _partitionPoolSize) ReclaimPartition(_partitionQueue.Dequeue());
        }

        /// <summary>
        ///     Reclaims an active chunk with its partitions, e.g. after the chunk manager unloaded its data: the
        ///     partitions would otherwise stay active and never be meshed again once the chunk is reloaded.
        /// </summary>
        /// <returns>True if the chunk was active.</returns>
        internal bool TryReclaimChunk(int2 position){
            if (!IsChunkActive(position)) return false;
            _chunkQueue.TryRemove(position);
            ReclaimChunk(position);
            return true;
        }

        private void ReclaimChunk(int2 reclaim){
            using StageMarker.Scope _ = VoxelProfilerMarkers.PoolReclaimChunk.Auto();
            _activePartitions.Remove(reclaim);
            for (int pId = 0; pId < PartitionsPerChunk; pId++) ReclaimPartition(new int3(reclaim.x, pId, reclaim.y));
            if (_emitEvictionEvents) OnChunkEvicted?.Invoke(reclaim);
        }

        private void ReclaimPartition(int3 position){
            _partitionQueue.TryRemove(position);
            // A reclaimed chunk is out of the map already
            if (_activePartitions.TryGetValue(position.xz, out uint active))
                _activePartitions[position.xz] = active & ~(1u << position.y);
            if (_emitEvictionEvents) OnPartitionEvicted?.Invoke(position);
        }

        /// <summary>
        ///     Bit p: partition p of the column is active (<see cref="IsPartitionActive" />); 0 when the chunk is
        ///     not claimed. One lookup for the whole column (DEC-232).
        /// </summary>
        internal uint ActivePartitionMask(int2 column){
            return _activePartitions.TryGetValue(column, out uint active) ? active : 0;
        }

        /// <summary>
        ///     Reclaims every active chunk with its partitions and raises the eviction events, so a regenerated
        ///     world starts from an empty pool and listeners (renderer, chunk manager) drop their state.
        /// </summary>
        internal void ReclaimAll(){
            int2[] active = new int2[_activePartitions.Count];
            _activePartitions.Keys.CopyTo(active, 0);
            foreach (int2 position in active) TryReclaimChunk(position);
        }

        internal void Dispose(){
            _emitEvictionEvents = false;
            OnChunkEvicted = null;
            OnPartitionEvicted = null;
        }
    }
}
