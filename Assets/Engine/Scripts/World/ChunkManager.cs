using System;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World.Saves;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.Extensions.VectorConstants;
using static Engine.Scripts.Utils.VoxelConstants;
using static Engine.Scripts.Utils.VoxelRenderConstants;
using static Engine.Scripts.Utils.VoxelUtils;

namespace Engine.Scripts.World{
    /// <summary>
    ///     Manages chunk data in memory. Maintains a limited pool of loaded chunks prioritized by focus position.
    ///     Tracks the remesh flags and provides voxel access.
    /// </summary>
    public class ChunkManager{
        private readonly int _chunkStoreSize;
        private readonly Dictionary<int2, Chunk> _chunks;
        private readonly PartitionSet _reMeshPartitions;

        /// <summary>Chunks a voxel was asked of or set in while they were not loaded; each is reported once.</summary>
        private readonly HashSet<int2> _reportedMissing = new();

        private readonly EvictionQueue _unloadingQueue;
        private readonly Stack<Chunk> _chunkObjectPool; // unloaded chunk objects are reused
        internal Action<Chunk> OnChunkChange;

        internal Action OnRemeshRequested;

        /// <summary>
        ///     Raised after <see cref="UnloadChunk" /> removed a loaded chunk, so the world can tell listeners
        ///     (renderer buffers, pool) that the chunk is gone regardless of who triggered the unload.
        /// </summary>
        internal Action<int2> OnChunkUnloaded;

        /// <summary>
        ///     Raised before a chunk whose voxel data the running light job reads (see
        ///     <see cref="GetLightJobChunks" />) is edited or disposed. The light scheduler completes and applies it.
        /// </summary>
        internal Action LightJobReading;

        /// <summary>
        ///     For the light: raised after voxels of one chunk changed, with the chunk's position and each voxel's world position
        ///     and previous id. The list is reused: read it at once. Big edits do not raise it, they leave the light to the light
        ///     job; <see cref="ChunkEdited" /> knows every edit.
        /// </summary>
        internal Action<int2, List<(int3 position, ushort old)>> VoxelsEdited;

        /// <summary>
        ///     Raised once per call and chunk when an edit of any kind changed voxels of the chunk: after the last write into it, but
        ///     before anything that can fail, like its upload. Other chunks of the same edit may still be written after it, and a
        ///     long console fill makes many calls per frame, so only note the chunk's position here. Do not edit voxels in it.
        /// </summary>
        internal Action<Chunk> ChunkEdited;

        /// <summary>
        ///     Raised for every loaded chunk that leaves memory, whoever takes it out, while its data is still there and no job
        ///     writes it: the last moment to copy it. Do not write to the chunk or load and unload others here. An error of a
        ///     listener goes to the log and the chunk leaves all the same, as one that is unloaded only halfway would stop the
        ///     loading for good.
        /// </summary>
        internal Action<Chunk> ChunkLeaving;

        /// <summary>
        ///     Takes over the data of the kept chunks that are unloaded, after <see cref="ChunkLeaving" />; null: none is kept.
        /// </summary>
        internal KeptChunks Kept{ private get; set; }

        private readonly List<(int3 position, ushort old)> _edits = new();

        /// <summary>Raised when a lit chunk lost its light and must be lit again.</summary>
        internal Action OnLightInvalidated;

        /// <summary>
        ///     Raised when the links of a chunk's partitions, or whether they count, may have changed
        ///     (<see cref="ViewLinksOf(int3)" />); those of the four chunks beside it hang on it too.
        /// </summary>
        internal Action<int2> ViewLinksChanged;

        /// <summary>
        ///     Which voxels are pieces of a stacked plant that sways (<see cref="VoxelPlantTable.SwayStackOf" />); null: none.
        /// </summary>
        internal VoxelPlantTable Plants{ private get; set; }

        /// <summary>
        ///     Whether a voxel id is a leaf block, for the edits that change how the leaves around them move in the wind.
        /// </summary>
        internal Predicate<ushort> IsLeaves{ private get; set; }

        private NativeParallelHashMap<int2, ChunkVoxelData> _lightJobMap;
        private int _version; // grows with every write to any chunk (ChunkViewLinks)

        /// <summary>
        ///     Creates a new manager with capacities from <paramref name="settings" />.
        /// </summary>
        internal ChunkManager(VoxelEngineSettings settings){
            _chunkStoreSize = (settings.Chunk.LoadDistance + 2).SquareSize();

            // Sized for every loaded chunk; re-lit chunks flag partitions up to the load ring
            int reMeshCapacity = _chunkStoreSize * PartitionsPerChunk;
            _reMeshPartitions = new PartitionSet(reMeshCapacity, _chunkStoreSize);

            _chunks = new Dictionary<int2, Chunk>(_chunkStoreSize);
            _unloadingQueue = new EvictionQueue(_chunkStoreSize + 1, true); // sized up front, never grows

            // Every chunk object the store can hold exists from the start, so loading a chunk never
            // allocates a managed object, not even before the store is full for the first time.
            _chunkObjectPool = new Stack<Chunk>(_chunkStoreSize);
            for (int i = 0; i < _chunkStoreSize; i++) _chunkObjectPool.Push(new Chunk());

            _lightJobMap = new NativeParallelHashMap<int2, ChunkVoxelData>(
                math.max(1, settings.Scheduler.lightBatchSize) * 9,
                Allocator.Domain
            );
        }

        /// <summary>
        ///     Whether a chunk is flagged for remeshing.
        /// </summary>
        internal bool ShouldReMesh(int3 position){
            return _reMeshPartitions.Contains(position);
        }

        /// <summary>Whether a partition of the chunk column is flagged for remeshing (one lookup, DEC-232).</summary>
        internal bool ColumnHasReMesh(int2 column){
            return _reMeshPartitions.AnyInColumn(column);
        }

        /// <summary>
        ///     Raises <see cref="ChunkLeaving" /> for every loaded chunk, for the last time: the world ends, and what a listener
        ///     needs may be gone before the chunks are.
        /// </summary>
        internal void LeaveAll(){
            if (ChunkLeaving == null) return;
            foreach ((int2 _, Chunk chunk) in _chunks) RaiseLeaving(chunk);
            ChunkLeaving = null;
        }

        private void RaiseLeaving(Chunk chunk){
            try{
                ChunkLeaving?.Invoke(chunk);
            }
            catch (Exception e){
                VoxelEngineLogger.Error<ChunkManager>($"Chunk {chunk.Position.x}, {chunk.Position.y} leaves, but not everybody could look at it: {e}");
            }
        }

        /// <summary>
        ///     Disposes native resources and all chunk data. No job may read a chunk any more.
        /// </summary>
        internal void Dispose(){
            LeaveAll();
            _lightJobMap.Dispose();
            foreach ((int2 _, Chunk chunk) in _chunks) chunk.Dispose();
        }

        /// <summary>
        ///     Updates focus (player) and priorities in eviction queue.
        /// </summary>
        internal void FocusUpdate(PriorityUtil.Focus focus){
            _unloadingQueue.UpdateFocus(focus); // evict by plain distance
        }

        /// <summary>
        ///     Adds newly generated chunks, evicts the farthest one first while the store is full (all in one call;
        ///     the data stage adds and evicts chunk by chunk, see <see cref="AddChunk" />). The manager owns every
        ///     voxel list of the batch afterwards: a list goes to its chunk, and the list of a position that is
        ///     already loaded is released here (with an error log; the loaded chunk keeps its data). The caller
        ///     only clears its map.
        /// </summary>
        internal void AddChunks(NativeParallelHashMap<int2, ChunkVoxelData> chunks){
            foreach (KeyValue<int2, ChunkVoxelData> pair in chunks){
                if (!_chunks.ContainsKey(pair.Key) && StoreFull) EvictNext();
                AddChunk(pair.Key, pair.Value, out _);
            }
        }

        /// <summary>True when the store holds as many chunks as it may: adding one evicts one first.</summary>
        internal bool StoreFull => _unloadingQueue.Count >= _chunkStoreSize;

        /// <summary>
        ///     Completes the jobs that read the chunk the store evicts next (see <see cref="CompleteReadersOf" />),
        ///     so that <see cref="EvictNext" /> does not have to wait for them. The data stage makes this an item of
        ///     its own; <see cref="UnloadChunk" /> still completes every reader itself.
        /// </summary>
        internal void CompleteReadersOfNextEviction(){
            if (_unloadingQueue.Count > 0) CompleteReadersOf(_unloadingQueue.FirstColumn);
        }

        /// <summary>The chunk <see cref="EvictNext" /> unloads; false when the store is empty.</summary>
        internal bool TryGetNextEviction(out int2 position){
            position = _unloadingQueue.Count > 0 ? _unloadingQueue.FirstColumn : default;
            return _unloadingQueue.Count > 0;
        }

        /// <summary>Whether the light job reads the voxel data of the chunk (see <see cref="GetLightJobChunks" />).</summary>
        internal bool IsReadByLightJob(int2 position){
            return _lightJobMap.ContainsKey(position);
        }

        /// <summary>Unloads the loaded chunk farthest from the focus (eviction); nothing when the store is empty.</summary>
        internal void EvictNext(){
            if (_unloadingQueue.Count > 0) UnloadChunk(_unloadingQueue.DequeueColumn());
        }

        /// <summary>
        ///     Adds one generated chunk; it does not evict (see <see cref="StoreFull" /> and <see cref="EvictNext" />).
        ///     The manager owns <paramref name="data" /> afterwards: it goes to the chunk, or, when the position is
        ///     already loaded, it is released here (with an error log; the loaded chunk keeps its data).
        /// </summary>
        /// <returns>True when the chunk was added.</returns>
        internal bool AddChunk(int2 position, ChunkVoxelData data, out Chunk chunk){
            if (_chunks.ContainsKey(position)){
                // Not an exception: thrown in the middle of a batch it would leave the lists added so far with two
                // owners (their chunk and the caller's map), and both dispose them.
                data.Dispose();
                VoxelEngineLogger.Error<ChunkManager>($"Chunk {position} already exists; the new data was dropped");
                chunk = null;
                return false;
            }

            if (_chunkObjectPool.Count > 0){
                chunk = _chunkObjectPool.Pop();
                chunk.Reinit(position);
            }
            else chunk = new Chunk(position);

            chunk.VoxelData = data;
            chunk.ViewLinks.Load(++_version, data.Links.IsCreated, data.OccupiedPartitions);
            _chunks.Add(position, chunk);
            _unloadingQueue.Enqueue(position);
            ViewLinksChanged?.Invoke(position);
            return true;
        }

        /// <summary>
        ///     Unloads a chunk's data and raises <see cref="OnChunkUnloaded" />.
        /// </summary>
        /// <returns>True if the chunk was loaded and has been removed.</returns>
        internal bool UnloadChunk(int2 position){
            _unloadingQueue.TryRemove(position);
            if (!_chunks.TryGetValue(position, out Chunk chunk)) return false;

            using StageMarker.Scope _ = VoxelProfilerMarkers.ChunkUnload.Auto();
            CompleteReadersOf(position);
            RaiseLeaving(chunk);
            Kept?.Leaving(chunk);
            chunk.Dispose();
            _chunks.Remove(position);
            _chunkObjectPool.Push(chunk);

            for (int pId = 0; pId < PartitionsPerChunk; pId++){
                int3 partitionPos = new(position.x, pId, position.y);
                _reMeshPartitions.Remove(partitionPos);
            }

            // A lit neighbour's light may hold edits of this chunk, which may come back without them (DEC-1350), and so may its faces.
            _version++;
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++){
                if (x == 0 && z == 0) continue;
                int2 neighbour = position + new int2(x, z);
                InvalidateLight(neighbour);
                if ((x == 0 || z == 0) && _chunks.TryGetValue(neighbour, out Chunk next))
                    for (int y = 0; y < PartitionsPerChunk; y++) next.ViewLinks.WriteNextTo(y, _version);
            }

            ViewLinksChanged?.Invoke(position);
            OnChunkUnloaded?.Invoke(position);
            return true;
        }

        /// <summary>
        ///     Unloads every loaded chunk (each raises <see cref="OnChunkUnloaded" />), e.g. before the world is
        ///     regenerated with another configuration.
        /// </summary>
        internal void UnloadAll(){
            int2[] loaded = new int2[_chunks.Count];
            _chunks.Keys.CopyTo(loaded, 0);
            foreach (int2 position in loaded) UnloadChunk(position);
        }

        /// <summary>
        ///     Completes the light job when it still reads <paramref name="chunkPos" />, before the chunk's data is
        ///     written or disposed.
        /// </summary>
        internal void CompleteReadersOf(int2 chunkPos){
            if (_lightJobMap.ContainsKey(chunkPos)) LightJobReading?.Invoke();
        }

        /// <summary>
        ///     Voxel data of the 3 × 3 neighbourhoods of the chunks to light, for <c>LightJob</c>.
        /// </summary>
        internal NativeParallelHashMap<int2, ChunkVoxelData>.ReadOnly GetLightJobChunks(HashSet<int2> positions){
            _lightJobMap.Clear();
            int needed = positions.Count * 9;
            if (_lightJobMap.Capacity < needed) _lightJobMap.Capacity = needed;
            foreach (int2 position in positions)
                for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++){
                    int2 pos = position + new int2(x, z);
                    if (!_chunks.TryGetValue(pos, out Chunk chunk))
                        throw new InvalidOperationException($"Chunk {pos} has not been generated");
                    _lightJobMap.TryAdd(pos, chunk.VoxelData);
                }

            return _lightJobMap.AsReadOnly();
        }

        /// <summary>
        ///     Hands the result of a light job to its chunk. A chunk that was lit before (and lost its light,
        ///     see <see cref="InvalidateLight" />) flags its partitions and its neighbours' for remeshing, because
        ///     faces sample the light across chunk borders. Returns false (and releases the light) if the chunk is
        ///     no longer loaded or already lit.
        /// </summary>
        internal bool ApplyLight(int2 position, ChunkLightData light, out Chunk chunk){
            if (!_chunks.TryGetValue(position, out chunk) || chunk.LightReady){
                light.Dispose();
                return false;
            }

            chunk.LightData.Dispose();
            chunk.LightData = light;
            chunk.LightReady = true;

            if (chunk.WasLit){
                chunk.WasLit = false;
                for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                for (int y = 0; y < PartitionsPerChunk; y++)
                    FlagReMesh(new int3(position.x + x, y, position.y + z));
            }

            return true;
        }

        /// <summary>
        ///     Marks a lit chunk as unlit so the light job lights it again (its meshes stay until then).
        /// </summary>
        internal void InvalidateLight(int2 position){
            if (!_chunks.TryGetValue(position, out Chunk chunk) || !chunk.LightReady) return;
            chunk.LightReady = false;
            chunk.WasLit = true;
            OnLightInvalidated?.Invoke();
        }

        /// <summary>
        ///     Flags a partition of a loaded chunk for remeshing (light around it changed).
        /// </summary>
        internal void FlagReMesh(int3 partition){
            // A partition without a voxel has no face that could take the new light
            if (!PartitionHasVoxels(partition) || !_reMeshPartitions.Add(partition)) return;
            OnRemeshRequested?.Invoke();
        }

        /// <summary>
        ///     True when the partition's chunk is loaded and the partition may hold a voxel that is not air (see
        ///     <see cref="ChunkVoxelData.OccupiedPartitions" />). A partition without one has no geometry,
        ///     whatever its neighbours hold, because every face belongs to the voxel it is a face of.
        /// </summary>
        internal bool PartitionHasVoxels(int3 partition){
            return _chunks.TryGetValue(partition.xz, out Chunk chunk) && chunk.VoxelData.PartitionHasVoxels(partition.y);
        }

        /// <summary>
        ///     Called when the geometry of a partition is requested: the remesh flag is consumed here, so an edit
        ///     afterwards flags the partition again and it is built once more.
        /// </summary>
        internal void ReMeshStarted(int3 position){
            _reMeshPartitions.Remove(position);
        }

        /// <summary>
        ///     Flags the partition of the block for remeshing, and each face neighbour across a partition border the
        ///     block touches, if that neighbour holds voxels (<see cref="ReMeshNeighbour" />). The pieces of a swaying plant
        ///     above and below know their place in it, so theirs is flagged too (<see cref="ReMeshPlant" />), and so are leaves
        ///     that touch the block only at an edge or a corner (<see cref="ReMeshLeaves" />).
        /// </summary>
        /// <param name="blockPosition">World block position that changed.</param>
        /// <param name="wasAir">Whether it is known to have held air: the partitions beside it can only lose faces.</param>
        /// <param name="isAir">Whether it holds air now: the partitions beside it can only get faces.</param>
        private void ReMeshPartitions(int3 blockPosition, bool wasAir, bool isAir){
            int3 pCoords = GetPartitionCoords(blockPosition);
            _reMeshPartitions.Add(pCoords);
            _version++;
            if (_chunks.TryGetValue(pCoords.xz, out Chunk chunk)){
                chunk.ViewLinks.Write(pCoords.y, _version);
                ReMeshPlant(chunk, blockPosition, -1);
                ReMeshPlant(chunk, blockPosition, 1);
            }

            ViewLinksChanged?.Invoke(pCoords.xz);
            int3 localPos = GetPartitionLocalVoxelCoords(pCoords, blockPosition);
            switch (localPos.x % PartitionWidth){
                case MinPartitionPosXYZ:
                    ReMeshTogether(pCoords, 1, wasAir, isAir);
                    break;
                case MaxXPartitionPos:
                    ReMeshTogether(pCoords, 0, wasAir, isAir);
                    break;
            }

            switch (localPos.z % PartitionDepth){
                case MinPartitionPosXYZ:
                    ReMeshTogether(pCoords, 5, wasAir, isAir);
                    break;
                case MaxZPartitionPos:
                    ReMeshTogether(pCoords, 4, wasAir, isAir);
                    break;
            }

            switch (localPos.y % PartitionHeight){
                case MinPartitionPosXYZ:
                    ReMeshTogether(pCoords, 3, wasAir, isAir);
                    break;
                case MaxYPartitionPos:
                    ReMeshTogether(pCoords, 2, wasAir, isAir);
                    break;
            }

            ReMeshLeaves(blockPosition, pCoords);
            OnRemeshRequested?.Invoke();
        }

        /// <summary>
        ///     Flags the partition below (<paramref name="step" /> −1) or above (1) an edited block when a swaying stacked plant
        ///     goes on from the block into it, at most <see cref="WindPiecesMax" /> blocks away: how far a piece sways follows
        ///     from the pieces around it, so without this the plant would open at the partition border. The two are drawn from the
        ///     same frame on (<see cref="ReMeshTogether" />), but in no order: no face is missing whichever comes first.
        /// </summary>
        private void ReMeshPlant(Chunk chunk, int3 blockPosition, int step){
            int inPartition = blockPosition.y % PartitionHeight;
            int toBorder = step < 0 ? inPartition : PartitionHeight - 1 - inPartition; // blocks between it and the border
            if (Plants == null || toBorder >= WindPiecesMax) return;
            int3 local = GetLocalVoxelCoords(blockPosition);
            int stack = 0;
            for (int i = 0; i <= toBorder; i++){
                local.y += step;
                if (local.y < 0 || local.y >= ChunkHeight) return;
                int next = Plants.SwayStackOf(chunk.VoxelData.GetVoxel(local));
                if (next == 0 || (i > 0 && next != stack)) return;
                stack = next;
            }

            ReMeshTogether(GetPartitionCoords(blockPosition), step > 0 ? 2 : 3, true, true);
        }

        /// <summary>
        ///     Flags the partitions that touch an edited block only at an edge or a corner, if they have leaves there: a corner of
        ///     a leaf block stands still or moves in the wind by what lies in the eight cells round it. They are not drawn from
        ///     the same frame on: until they follow, the leaves there are open by at most
        ///     <see cref="VoxelRenderConstants.LeafSwayMax" />.
        /// </summary>
        private void ReMeshLeaves(int3 blockPosition, int3 edited){
            int3 local = blockPosition - edited * PartitionSize;
            int3 over = math.select(math.select(int3.zero, -1, local == 0), 1, local == PartitionSize - 1);
            if (IsLeaves == null || math.csum(math.abs(over)) < 2) return;
            for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            for (int z = -1; z <= 1; z++){
                int3 beside = blockPosition + new int3(x, y, z), partition = GetPartitionCoords(beside);
                if (math.csum(math.abs(partition - edited)) < 2) continue; // flagged as a face neighbour
                if (!_reMeshPartitions.Contains(partition) && TryGetVoxel(beside, out ushort id) && IsLeaves(id)) _reMeshPartitions.Add(partition);
            }
        }

        /// <summary>
        ///     Flags a partition that borders an edited block. One without a voxel is left alone: the edit changes
        ///     none of its faces, because it has none.
        /// </summary>
        /// <returns>True when it was flagged.</returns>
        private bool ReMeshNeighbour(int3 partition){
            if (!_chunks.TryGetValue(partition.xz, out Chunk chunk) || !chunk.VoxelData.PartitionHasVoxels(partition.y)) return false;
            _reMeshPartitions.Add(partition);
            chunk.ViewLinks.WriteNextTo(partition.y, _version);
            ViewLinksChanged?.Invoke(partition.xz);
            return true;
        }

        /// <summary>
        ///     Flags the partition over <paramref name="side" /> of the edited one, and notes that the two change together: with
        ///     only one of the new meshes drawn, the face between them can be missing (DEC-1249). A broken block may not be gone
        ///     before the face behind it is there; a placed one has to be there before the face behind it goes.
        /// </summary>
        private void ReMeshTogether(int3 edited, int side, bool wasAir, bool isAir){
            int3 beside = edited + SwapDirections[side];
            if (!ReMeshNeighbour(beside) || !_chunks.TryGetValue(edited.xz, out Chunk chunk)) return;
            Chunk next = _chunks[beside.xz];
            byte there = (byte)(1 << side), back = (byte)(1 << (side ^ 1));
            chunk.SwapSides[edited.y] |= there;
            next.SwapSides[beside.y] |= back;
            if (!wasAir) chunk.SwapAfter[edited.y] |= there;
            if (!isAir) next.SwapAfter[beside.y] |= back;
        }

        /// <summary>The way to the partition over each side, in the order of <c>FaceDirections</c>; the opposite of side s is s ^ 1.</summary>
        internal static readonly int3[] SwapDirections ={ Int3Right, Int3Left, Int3Up, Int3Down, Int3Forward, Int3Backward };

        /// <summary>
        ///     The sides of a partition, a bit each in the order of <see cref="SwapDirections" />, over which an edit changed it and
        ///     the partition there since they were last built: their new meshes have to be drawn from the same frame on.
        /// </summary>
        internal int SwapSides(int3 partition){
            return _chunks.TryGetValue(partition.xz, out Chunk chunk) ? chunk.SwapSides[partition.y] : 0;
        }

        /// <summary>Those of the <see cref="SwapSides" /> over which the partition there may not be drawn later than this one.</summary>
        internal int SwapAfter(int3 partition){
            return _chunks.TryGetValue(partition.xz, out Chunk chunk) ? chunk.SwapAfter[partition.y] : 0;
        }

        /// <summary>
        ///     The renderer starts the build of a partition from the voxels as they are now, together with those it changes with.
        ///     A remesh flag from an edit it has seen is consumed, so the partition is not built twice.
        /// </summary>
        internal void BuildStarted(int3 partition){
            _reMeshPartitions.Remove(partition);
            ForgetSwap(partition);
        }

        /// <summary>No partition waits for this one any more: it is being built, or it cannot be.</summary>
        internal void ForgetSwap(int3 partition){
            if (!_chunks.TryGetValue(partition.xz, out Chunk chunk)) return;
            for (int sides = chunk.SwapSides[partition.y]; sides != 0; sides &= sides - 1){
                int side = math.tzcnt(sides);
                int3 beside = partition + SwapDirections[side];
                if (!_chunks.TryGetValue(beside.xz, out Chunk next)) continue;
                next.SwapSides[beside.y] &= (byte)~(1 << (side ^ 1));
                next.SwapAfter[beside.y] &= (byte)~(1 << (side ^ 1));
            }

            chunk.SwapSides[partition.y] = 0;
            chunk.SwapAfter[partition.y] = 0;
        }

        /// <summary>The renderer has the chunk's voxels as they are now.</summary>
        internal void VoxelsUploaded(int2 chunkPos){
            if (_chunks.TryGetValue(chunkPos, out Chunk chunk)) chunk.ViewLinks.Upload();
        }

        /// <summary>
        ///     The version a build of a partition of the chunk sees that starts now: every write so far, or −1 while a write to
        ///     the chunk or its neighbours has not reached the renderer (a big fill uploads at its end).
        /// </summary>
        internal int BuildVersion(int2 chunkPos){
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                if (!_chunks.TryGetValue(chunkPos + new int2(x, z), out Chunk chunk) || chunk.ViewLinks.Uploaded < chunk.ViewLinks.Written)
                    return -1;
            return _version;
        }

        /// <summary>
        ///     The mesh of a partition was replaced by one from <see cref="BuildVersion" /> <paramref name="version" />. After
        ///     an edit this is the moment its new links may count, so they are made here, from the same voxels.
        /// </summary>
        internal void PartitionDrawn(int3 partition, int version, in VoxelViewTable table){
            if (!_chunks.TryGetValue(partition.xz, out Chunk chunk)) return;
            ViewLinksChanged?.Invoke(partition.xz);
            if (!chunk.ViewLinks.Draw(partition.y, version)) return;
            uint stale = chunk.ViewLinks.Stale();
            UnsafeList<ulong> links = chunk.VoxelData.Links; // the same memory
            PartitionLinks.OfPartitions(chunk.VoxelData.Data, table, stale, ref links);
            for (; stale != 0; stale &= stale - 1) chunk.ViewLinks.Link(math.tzcnt(stale));
        }

        /// <summary>The mesh of a partition was released.</summary>
        internal void PartitionReleased(int3 partition){
            if (!_chunks.TryGetValue(partition.xz, out Chunk chunk)) return;
            chunk.ViewLinks.Release(partition.y);
            ViewLinksChanged?.Invoke(partition.xz);
        }

        /// <summary>
        ///     The joined sides of a partition as a view may use them now (<see cref="PartitionLinks" />); everything is open
        ///     where they are not known, or where the drawn mesh of the partition or of one beside it is older.
        /// </summary>
        internal unsafe ulong ViewLinksOf(int3 partition){
            ulong* links = stackalloc ulong[PartitionsPerChunk];
            ViewLinksOf(partition.xz, links);
            return links[partition.y];
        }

        /// <summary>The same for every partition of a chunk, bottom first.</summary>
        internal unsafe void ViewLinksOf(int2 position, ulong* links){
            _chunks.TryGetValue(position, out Chunk chunk);
            _chunks.TryGetValue(position + new int2(1, 0), out Chunk right);
            _chunks.TryGetValue(position + new int2(-1, 0), out Chunk left);
            _chunks.TryGetValue(position + new int2(0, 1), out Chunk front);
            _chunks.TryGetValue(position + new int2(0, -1), out Chunk back);
            bool all = right != null && left != null && front != null && back != null;
            for (int y = 0; y < PartitionsPerChunk; y++){
                ChunkViewLinks own = chunk?.ViewLinks;
                if (own != null && own.Empty(y)){
                    links[y] = PartitionLinks.Open;
                    continue;
                }

                links[y] = PartitionLinks.Unknown;
                if (own == null || !all || !own.Count(y)) continue;
                int changed = own.Changed(y);
                if ((y == 0 || own.Settled(y - 1, changed)) && (y == PartitionsPerChunk - 1 || own.Settled(y + 1, changed)) &&
                    right.ViewLinks.Settled(y, changed) && left.ViewLinks.Settled(y, changed) &&
                    front.ViewLinks.Settled(y, changed) && back.ViewLinks.Settled(y, changed))
                    links[y] = chunk.VoxelData.Links[y];
            }
        }

        #region API

        /// <summary>
        ///     Reads a voxel at world position. Returns 0 if chunk or Y out of range. For a place that is known to be
        ///     loaded: a chunk that is not is reported as a mistake of the caller, who asks <see cref="TryGetVoxel" /> otherwise.
        /// </summary>
        internal ushort GetVoxel(int3 position){
            int2 chunkPos = GetChunkCoords(position);
            int3 blockPos = GetLocalVoxelCoords(position);
            if (blockPos.y < 0 || blockPos.y >= ChunkSize.y) return 0;
            if (_chunks.TryGetValue(chunkPos, out Chunk chunk)) return chunk.VoxelData.GetVoxel(blockPos);
            ReportMissing(chunkPos);
            return 0;
        }

        private void ReportMissing(int2 chunkPos){
            if (_reportedMissing.Add(chunkPos))
                VoxelEngineLogger.Warn<ChunkManager>($"A voxel was read or set in chunk {chunkPos}, which is not loaded (reported once per chunk)");
        }

        /// <summary>
        ///     Sets a voxel at world position. Optionally triggers remesh for affected neighbor chunks.
        /// </summary>
        /// <param name="voxelId">Voxel ID/type.</param>
        /// <param name="position">World position.</param>
        /// <param name="remesh">Whether to flag for remeshing.</param>
        /// <returns>True if voxel actually changed.</returns>
        internal bool SetVoxel(ushort voxelId, int3 position, bool remesh = true){
            int2 chunkPos = GetChunkCoords(position);
            int3 blockPos = GetLocalVoxelCoords(position);
            // Reject Y outside the chunk; the flat index would otherwise wrap into a neighbouring column
            if (blockPos.y < 0 || blockPos.y >= ChunkHeight) return false;
            if (!_chunks.TryGetValue(chunkPos, out Chunk chunk)){
                ReportMissing(chunkPos);
                return false;
            }

            // A partition that is already flagged for remeshing accepts edits too: every job that reads the chunk
            // is completed before the write, and the partition is simply meshed once more.
            CompleteReadersOf(chunkPos);
            ushort oldVoxel = chunk.VoxelData.GetVoxel(blockPos);
            bool result = chunk.VoxelData.SetVoxel(blockPos, voxelId);
            if (result) ChunkEdited?.Invoke(chunk);
            if (result) RaiseEdited(chunkPos, position, oldVoxel); // light follows every edit
            if (remesh && result){
                ReMeshPartitions(position, oldVoxel == 0, voxelId == 0);
                OnChunkChange?.Invoke(chunk);
            }
            else if (result) OpenLinks(chunk, blockPos, 1);

            return result;
        }

        private void RaiseEdited(int2 chunkPos, int3 position, ushort oldVoxel){
            _edits.Clear();
            _edits.Add((position, oldVoxel));
            VoxelsEdited?.Invoke(chunkPos, _edits);
        }

        /// <summary>Edits up to this many voxels light their surroundings at once, on the main thread; more leave it to the light job.</summary>
        internal const int BulkEditLightThreshold = 64;

        /// <summary>
        ///     The voxel at a world position; false when its chunk is not loaded or Y is outside the chunk (no
        ///     warning, unlike <see cref="GetVoxel" />).
        /// </summary>
        internal bool TryGetVoxel(int3 position, out ushort voxelId){
            voxelId = 0;
            int3 blockPos = GetLocalVoxelCoords(position);
            if (blockPos.y < 0 || blockPos.y >= ChunkHeight) return false;
            if (!_chunks.TryGetValue(GetChunkCoords(position), out Chunk chunk)) return false;
            voxelId = chunk.VoxelData.GetVoxel(blockPos);
            return true;
        }

        /// <summary>
        ///     Which corners of the leaf block at <paramref name="cell" /> stand still in the wind, a bit each at x + 2y + 4z: those
        ///     with anything but air and leaves in one of the eight cells round them, as the point builder finds them
        ///     (still_corners in PointBuilder.compute). All eight for any other voxel.
        /// </summary>
        internal uint StillCorners(int3 cell){
            if (IsLeaves == null || !TryGetVoxel(cell, out ushort own) || !IsLeaves(own)) return 0xFFu;
            uint still = 0u;
            for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            for (int z = -1; z <= 1; z++){
                int3 beside = new(x, y, z);
                if (!TryGetVoxel(cell + beside, out ushort id) || id == 0 || IsLeaves(id)) continue;
                for (int c = 0; c < 8; c++)
                    if (math.all(beside == 0 | beside == 2 * new int3(c & 1, c >> 1 & 1, c >> 2) - 1)) still |= 1u << c;
            }

            return still;
        }

        /// <summary>
        ///     Sets many voxels, e.g. a falling plant or a console fill. Up to <see cref="BulkEditLightThreshold" /> are written
        ///     chunk by chunk, with one incremental light edit and one upload per edited chunk; a bigger edit writes the voxels, flags their
        ///     partitions for remeshing and invalidates the light of the edited chunks and their neighbours, so the
        ///     light job lights them again once instead of one light edit per voxel. Cells in chunks that are not
        ///     loaded, or with Y outside the chunk, are skipped.
        /// </summary>
        /// <returns>The number of voxels set.</returns>
        internal int SetVoxels(IReadOnlyList<(int3 position, ushort id)> writes){
            int set = 0;
            if (writes.Count <= BulkEditLightThreshold){
                _groupChunks.Clear();
                for (int i = 0; i < writes.Count; i++){ // no foreach: it allocates on the interface
                    int2 chunkPos = GetChunkCoords(writes[i].position);
                    if (!_groupChunks.Contains(chunkPos)) _groupChunks.Add(chunkPos);
                }

                foreach (int2 chunkPos in _groupChunks) set += SetGroup(chunkPos, writes);
                return set;
            }

            HashSet<int2> edited = new();
            _changedChunks.Clear();
            Chunk last = null;
            foreach ((int3 position, ushort id) in writes){
                int3 blockPos = GetLocalVoxelCoords(position);
                if (blockPos.y < 0 || blockPos.y >= ChunkHeight) continue;
                int2 chunkPos = GetChunkCoords(position);
                if (!_chunks.TryGetValue(chunkPos, out Chunk chunk)) continue;
                // the readers of a chunk are completed before its first write
                if (edited.Add(chunkPos)) CompleteReadersOf(chunkPos);
                if (!chunk.VoxelData.SetVoxel(blockPos, id)) continue;
                ReMeshPartitions(position, false, id == 0); // what was there is not looked up for so many
                if (chunk != last) _changedChunks.Add(last = chunk);
                set++;
            }

            RaiseChunksEdited();
            foreach (int2 chunkPos in edited){
                if (_chunks.TryGetValue(chunkPos, out Chunk chunk)) OnChunkChange?.Invoke(chunk);
                // light crosses chunk borders: the neighbours are lit again too
                for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                    InvalidateLight(chunkPos + new int2(x, z));
            }

            return set;
        }

        private readonly List<int2> _groupChunks = new(); // of the current SetVoxels call; reused
        private readonly HashSet<Chunk> _changedChunks = new(); // chunks the current bulk edit has changed; reused

        private void RaiseChunksEdited(){
            foreach (Chunk chunk in _changedChunks) ChunkEdited?.Invoke(chunk);
            _changedChunks.Clear();
        }

        /// <summary>
        ///     Sets the voxels of <paramref name="writes" /> that lie in one chunk. The light of the chunk is exact again before the
        ///     next chunk of the group is written.
        /// </summary>
        private int SetGroup(int2 chunkPos, IReadOnlyList<(int3 position, ushort id)> writes){
            if (!_chunks.TryGetValue(chunkPos, out Chunk chunk)) return 0;
            CompleteReadersOf(chunkPos);
            _edits.Clear();
            for (int i = 0; i < writes.Count; i++){
                (int3 position, ushort id) = writes[i];
                int3 blockPos = GetLocalVoxelCoords(position);
                if (blockPos.y < 0 || blockPos.y >= ChunkHeight || math.any(GetChunkCoords(position) != chunkPos)) continue;
                ushort old = chunk.VoxelData.GetVoxel(blockPos);
                if (chunk.VoxelData.SetVoxel(blockPos, id)) _edits.Add((position, old));
            }

            if (_edits.Count == 0) return 0;
            ChunkEdited?.Invoke(chunk);
            VoxelsEdited?.Invoke(chunkPos, _edits);
            foreach ((int3 position, ushort old) in _edits)
                ReMeshPartitions(position, old == 0, chunk.VoxelData.GetVoxel(GetLocalVoxelCoords(position)) == 0);
            OnChunkChange?.Invoke(chunk);
            return _edits.Count;
        }

        /// <summary>Chunks written by the current <see cref="WriteColumns" /> call; reused.</summary>
        private readonly HashSet<int2> _written = new();

        /// <summary>
        ///     Reads <paramref name="height" /> cells of one column from <paramref name="bottom" /> upwards as runs of
        ///     one voxel each (bottom cell, height, voxel), lowest first. False when the chunk is not loaded or the
        ///     range leaves the chunk's height.
        /// </summary>
        internal bool ReadColumn(int3 bottom, int height, List<(int3 bottom, int height, ushort id)> into){
            int3 local = GetLocalVoxelCoords(bottom);
            if (height <= 0 || local.y < 0 || local.y + height > ChunkHeight) return false;
            if (!_chunks.TryGetValue(GetChunkCoords(bottom), out Chunk chunk)) return false;
            for (int done = 0; done < height;){
                int run = chunk.VoxelData.RunUp(local + new int3(0, done, 0), height - done, out ushort id);
                into.Add((bottom + new int3(0, done, 0), run, id));
                done += run;
            }

            return true;
        }

        /// <summary>
        ///     Writes column runs of an edit that runs over several frames (a big console fill): each run (bottom cell,
        ///     height, voxel) is set as one range of the chunk's run list, after the readers of its chunk are completed.
        ///     Nothing is flagged for remeshing and no light is touched, so the many calls of one edit do not mesh or
        ///     light the same chunks again and again; <see cref="RefreshVoxels" /> does both once at the end. The parts
        ///     of the runs that held another voxel go to <paramref name="changed" /> with the voxel they held. Runs in
        ///     chunks that are not loaded, or outside the chunk's height, are skipped and counted in
        ///     <paramref name="missed" />.
        /// </summary>
        /// <returns>The number of voxels that changed.</returns>
        internal int WriteColumns(IReadOnlyList<(int3 bottom, int height, ushort id)> runs,
            List<(int3 bottom, int height, ushort id)> changed, out int missed){
            int set = 0;
            missed = 0;
            _written.Clear();
            _changedChunks.Clear();
            foreach ((int3 bottom, int height, ushort id) in runs){
                if (height <= 0) continue;
                int3 local = GetLocalVoxelCoords(bottom);
                int2 chunkPos = GetChunkCoords(bottom);
                if (local.y < 0 || local.y + height > ChunkHeight || !_chunks.TryGetValue(chunkPos, out Chunk chunk)){
                    missed += height;
                    continue;
                }

                if (_written.Add(chunkPos)) CompleteReadersOf(chunkPos);
                bool any = false;
                for (int done = 0; done < height;){
                    int run = chunk.VoxelData.RunUp(local + new int3(0, done, 0), height - done, out ushort old);
                    if (old != id){
                        changed.Add((bottom + new int3(0, done, 0), run, old));
                        set += run;
                        any = true;
                    }

                    done += run;
                }

                if (!any) continue;
                chunk.VoxelData.SetColumn(local, height, id);
                OpenLinks(chunk, local, height);
                _changedChunks.Add(chunk);
            }

            RaiseChunksEdited();
            return set;
        }

        /// <summary>
        ///     A column run of the chunk was written: its partitions and the ones it touches are open for the view until
        ///     they are drawn again (<see cref="ChunkViewLinks" />).
        /// </summary>
        private void OpenLinks(Chunk chunk, int3 local, int height){
            _version++;
            int low = local.y / PartitionHeight, high = (local.y + height - 1) / PartitionHeight;
            ViewLinksChanged?.Invoke(chunk.Position);
            for (int y = low; y <= high; y++) chunk.ViewLinks.Write(y, _version);
            if (low > 0 && local.y % PartitionHeight == 0) chunk.ViewLinks.WriteNextTo(low - 1, _version);
            if (high < PartitionsPerChunk - 1 && (local.y + height) % PartitionHeight == 0) chunk.ViewLinks.WriteNextTo(high + 1, _version);
            if (local.x == 0) OpenBeside(new int2(-1, 0));
            if (local.x == ChunkWidth - 1) OpenBeside(new int2(1, 0));
            if (local.z == 0) OpenBeside(new int2(0, -1));
            if (local.z == ChunkDepth - 1) OpenBeside(new int2(0, 1));
            return;

            void OpenBeside(int2 side){
                if (!_chunks.TryGetValue(chunk.Position + side, out Chunk next)) return;
                for (int y = low; y <= high; y++) next.ViewLinks.WriteNextTo(y, _version);
                ViewLinksChanged?.Invoke(next.Position);
            }
        }

        /// <summary>
        ///     After <see cref="WriteColumns" />: flags the partitions of the box and those that touch it for remeshing
        ///     (those with voxels; above and below also those a swaying plant can reach from it, see <see cref="ReMeshPlant" />), and invalidates the light of its chunks and their neighbours, as
        ///     <see cref="SetVoxels" /> does for a bulk edit.
        /// </summary>
        internal void RefreshVoxels(int3 min, int3 max){
            int3 margin = new(1, WindPiecesMax, 1);
            int3 low = GetPartitionCoords(min - margin), high = GetPartitionCoords(max + margin);
            low.y = math.max(low.y, 0);
            high.y = math.min(high.y, PartitionsPerChunk - 1);
            _version++;
            for (int x = low.x; x <= high.x; x++)
            for (int z = low.z; z <= high.z; z++)
            for (int y = low.y; y <= high.y; y++)
                ReMeshNeighbour(new int3(x, y, z));
            OnRemeshRequested?.Invoke();

            int2 first = GetChunkCoords(min), last = GetChunkCoords(max);
            for (int x = first.x; x <= last.x; x++)
            for (int z = first.y; z <= last.y; z++)
                if (_chunks.TryGetValue(new int2(x, z), out Chunk chunk))
                    OnChunkChange?.Invoke(chunk);
            for (int x = first.x - 1; x <= last.x + 1; x++)
            for (int z = first.y - 1; z <= last.y + 1; z++)
                InvalidateLight(new int2(x, z));
        }

        /// <summary>
        ///     Reads the light (sky and block channels, see <see cref="VoxelLight" />) at a world position. False when
        ///     the chunk is not loaded or not lit yet, or Y is outside the chunk.
        /// </summary>
        internal bool TryGetLight(int3 position, out ushort light){
            light = 0;
            int3 blockPos = GetLocalVoxelCoords(position);
            if (blockPos.y < 0 || blockPos.y >= ChunkHeight) return false;
            if (!_chunks.TryGetValue(GetChunkCoords(position), out Chunk chunk) || !chunk.LightReady) return false;
            light = chunk.LightData.GetLight(blockPos);
            return true;
        }

        /// <summary>
        ///     Number of currently loaded chunks.
        /// </summary>
        public int ChunkCount(){
            return _chunks.Count;
        }

        /// <summary>
        ///     Checks if a chunk is loaded.
        /// </summary>
        public bool IsChunkLoaded(int2 position){
            return _chunks.ContainsKey(position);
        }

        /// <summary>
        ///     Attempts to get a chunk by its position.
        /// </summary>
        internal bool TryGetChunk(int2 position, out Chunk chunk){
            return _chunks.TryGetValue(position, out chunk);
        }

        #endregion
    }
}
