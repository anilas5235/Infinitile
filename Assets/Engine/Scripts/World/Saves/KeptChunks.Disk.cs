using System;
using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Utils.Logger;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.World.Saves{
    // The saved world: what is read from the disk, what is written and when (AD-465). Without a store nothing here does anything.
    internal sealed unsafe partial class KeptChunks{
        /// <summary>Chunks asked for at the same time.</summary>
        internal const int MostWants = 32;

        /// <summary>Snapshots that are packed or deflated at the same time, while the game runs and while it waits for the save.</summary>
        private const int OnTheirWay = 16, OnTheirWayInAHurry = 64;

        /// <summary>From this much on the copies that only memory has are written at once.</summary>
        internal const long WriteAtOnceBytes = 64L << 20;

        private const float CopiesEvery = 30f; // seconds between two saves of chunks that left memory

        /// <summary>Seconds until a file somebody else has is tried again.</summary>
        internal float HeldFor = 2f;

        private SavedChunks _store; // null: nothing is saved
        private int _wants;
        private bool _arrived; // the data stage has to look again
        private bool _newer; // a chunk of a newer version of the game is there
        private readonly Dictionary<int2, float> _held = new(); // regions that cannot be read now, and when to try again

        private readonly List<Entry> _toSave = new(256);
        private int _next; // of them
        private int _given; // snapshots at the store
        private bool _everything; // the running save is one of all there is, not of the copies only
        private string _failed; // of the running save
        private bool _repairing; // the store makes damaged files whole, which belongs to the save
        private bool _once; // the disk lost a chunk that memory has: one more save
        private int _repeats;
        private float _copiesSaved = float.NegativeInfinity;
        private readonly Queue<Snapshot> _packing = new();
        private readonly Stack<Snapshot> _freeSnapshots = new();

        private readonly List<Snapshot> _done = new();
        private readonly List<ReadChunk> _read = new();
        private readonly List<(int2 chunk, bool older)> _found = new();
        private readonly List<VoxelKey> _unknownKeys = new();
        private readonly HashSet<VoxelKey> _shared = new(); // unknown voxels beyond the free ids, which lose their name in a save

        internal bool HasStore => _store != null;

        /// <summary>Why the chunks of the last save are not all on the disk; null when they are.</summary>
        internal string Problem{ get; private set; }

        /// <summary>When saved chunks turned out damaged last, in <see cref="Time.unscaledTime" />, and whether some are gone for good.</summary>
        internal float DamagedAt{ get; private set; } = float.NegativeInfinity;

        internal bool DamageLost{ get; private set; }

        /// <summary>
        ///     Names of voxels the saved world had at some time and this version does not have, known before any chunk is read. A
        ///     world may have lost them since, and one whose list is not complete yet may have more.
        /// </summary>
        internal string[] MissingVoxels{ get; private set; } = Array.Empty<string>();

        private void Use(SavedChunks store){
            if (store.IsDisposed) throw new InvalidOperationException("The saved chunks of this world are closed already.");
            _store = store;
            MissingVoxels = store.Voxels.Missing(_names);
            if (MissingVoxels.Length > 0) VoxelEngineLogger.Warn<KeptChunks>($"This version does not have {MissingVoxels.Length} voxels of the saved world: {string.Join(", ", MissingVoxels)}");
            List<int2> edited = new();
            foreach ((int2 chunk, bool wasEdited) in store.Known()){
                Entry entry = Keep(chunk);
                entry.Edited = wasEdited;
                entry.OnDisk = true;
                entry.Saved = entry.Version;
                if (wasEdited) edited.Add(chunk);
            }

            foreach (int2 chunk in edited) KeepRound(chunk); // one that was never loaded has no record
            if (store.OlderRegions + store.LostRegions > 0) SayDamaged(store.LostRegions > 0);
        }

        /// <summary>Another world begins under the same name: what the disk has stays as it is from here on.</summary>
        private void LetGo(){
            if (_store == null) return;
            while (_packing.Count > 0) _packing.Dequeue().Free();
            _toSave.Clear();
            _next = _given = _wants = _repeats = 0; // what the store still has goes with it
            Saving = _repairing = _once = false;
            _failed = null;
            _held.Clear();
            _store.Leave();
            _store = null;
            Problem = "The world was made anew with other settings, and that is not saved.";
        }

        private void SayDamaged(bool lost){
            DamageLost = lost || (DamageLost && Time.unscaledTime - DamagedAt < 10f); // the worse of two at the same time
            DamagedAt = Time.unscaledTime;
        }

        private bool IsLoaded(int2 chunk){
            return Loaded != null && Loaded.IsChunkLoaded(chunk);
        }

        // ── Read ─────────────────────────────────────────────────────────────

        private bool NeedsDisk(int2 chunk, out Entry entry){
            entry = null;
            return _store != null && _kept.TryGetValue(chunk, out entry) && entry.OnDisk && entry.Copy == null;
        }

        /// <summary>
        ///     Whether the data stage may take a chunk that is not loaded: it is generated or has a copy, or it can be asked for.
        ///     One that is on its way is none for the stage until <see cref="TakeArrival" />.
        /// </summary>
        internal bool MayLoad(int2 chunk){
            return !NeedsDisk(chunk, out Entry entry) || (!entry.Wanted && _wants < MostWants && !_held.ContainsKey(RegionFile.RegionOf(chunk)));
        }

        /// <summary>Whether the chunk has to come from the disk first; then it is asked for, when that is possible now.</summary>
        internal bool WaitsForDisk(int2 chunk){
            if (!NeedsDisk(chunk, out Entry entry)) return false;
            if (!MayLoad(chunk)) return true;
            entry.Wanted = true;
            _wants++;
            _store.Want(chunk, entry.Saved);
            return true;
        }

        /// <summary>Chunks are on their way from the disk, or a file has to be tried again: the world is not loaded yet.</summary>
        internal bool DiskWaits => _wants > 0 || _held.Count > 0 || _arrived;

        /// <summary>True once after something came from the disk: the data stage has to look for work again.</summary>
        internal bool TakeArrival(){
            bool arrived = _arrived;
            _arrived = false;
            return arrived;
        }

        /// <summary>True once after the disk had a chunk of a newer version of the game: this world cannot be played here.</summary>
        internal bool TakeNewer(){
            bool newer = _newer;
            _newer = false;
            return newer;
        }

        /// <summary>Takes what the store has ready: chunks that were read, and what became of those that were to be written.</summary>
        private void TakeFromDisk(){
            if (_store == null) return;
            string problem = _store.Take(_done, _read, _found, out _repairing);
            _failed ??= problem;
            // Each leaves its list first: after an error in one of them none is taken twice
            while (_done.Count > 0) TakeWritten(Last(_done));
            while (_found.Count > 0){
                (int2 chunk, bool older) = Last(_found);
                TakeDamage(chunk, older);
            }

            while (_read.Count > 0) TakeRead(Last(_read));
            if (_held.Count > 0) TryHeldAgain();
        }

        private static T Last<T>(List<T> list){
            T last = list[^1];
            list.RemoveAt(list.Count - 1);
            return last;
        }

        private void TakeRead(ReadChunk read){
            _wants--;
            _arrived = true;
            if (!_kept.TryGetValue(read.Chunk, out Entry entry)) return;
            entry.Wanted = false;
            // An answer that comes too late is about a chunk that is not on the disk like this any more
            bool still = entry.OnDisk && entry.Copy == null && entry.Saved == read.Version && !IsLoaded(read.Chunk);
            switch (read.State){
                case ReadState.NotNow:
                    _held[RegionFile.RegionOf(read.Chunk)] = Time.realtimeSinceStartup + HeldFor;
                    return;
                case ReadState.Newer:
                    if (!still) return;
                    entry.Wanted = true; // for good: nobody asks again, and nobody generates it
                    _newer = true;
                    return;
                case ReadState.Lost:
                    if (!still) return;
                    Forget(entry);
                    SayDamaged(true);
                    return;
            }

            if (!still){
                read.Packed.Free();
                return;
            }

            if (read.State == ReadState.Older){
                entry.Version++; // so that the file gets repaired
                SayDamaged(false);
            }

            entry.Stamp = read.Stamp;
            Copy copy = Make(entry);
            *copy.Packed = read.Packed;
            copy.Size = read.Packed.Length;
            Weigh(copy, 1);
            _unknownKeys.Clear();
            read.Packed.FindUnknown(_names, _unknownKeys);
            if (_unknownKeys.Count > 0) Learn(read.Chunk);
            if (_shared.Count > 0 && read.Packed.HasAny(_shared)) _store.KeepAside(RegionFile.RegionOf(read.Chunk));
        }

        /// <summary>Gives voxels this version does not have an id each. They keep their name, so the next save writes them as they were.</summary>
        private void Learn(int2 chunk){
            _oldNames.Add(_names); // jobs may still read it
            _names = _names.WithUnknown(_unknownKeys, _firstUnknown, ref _unknown, _shared);
            VoxelEngineLogger.Warn<KeptChunks>($"Chunk {chunk.x}, {chunk.y} has {_unknownKeys.Count} voxels this version does not have, {_unknownKeys[0].Name} for one; they look like another voxel and keep their name");
        }

        private void TryHeldAgain(){
            float now = Time.realtimeSinceStartup;
            bool due = false;
            foreach (float time in _held.Values) due |= now >= time;
            if (!due) return;
            List<int2> again = new();
            foreach ((int2 region, float time) in _held)
                if (now >= time) again.Add(region);
            foreach (int2 region in again) _held.Remove(region);
            _arrived = true;
        }

        /// <summary>A record nobody had asked for turned out damaged when its region was written.</summary>
        private void TakeDamage(int2 chunk, bool older){
            if (!_kept.TryGetValue(chunk, out Entry entry)) return;
            if (entry.Copy != null || IsLoaded(chunk)){ // memory has it, so nothing is lost: it is written again at once
                _once = true;
                entry.Saved = 0;
                entry.OnDisk = older;
                Sort(entry);
                return;
            }

            if (!older) Forget(entry);
            SayDamaged(!older);
        }

        // ── Write ────────────────────────────────────────────────────────────

        /// <summary>A save runs; <see cref="StepSave" /> carries it on.</summary>
        internal bool Saving{ get; private set; }

        /// <summary>Chunks the running save has not copied yet.</summary>
        internal int StillToCopy => _toSave.Count - _next;

        /// <summary>Chunks that left memory wait for too long, or take too much: it is time for a save of the copies.</summary>
        internal bool CopiesWait => _store != null && !Saving && Bytes > 0 && (Bytes >= WriteAtOnceBytes || Time.unscaledTime >= _copiesSaved + CopiesEvery);

        /// <summary>Whether a save has something to do, or one runs. Looks at every kept chunk: not for every frame.</summary>
        internal bool HasUnsaved(){
            if (_store == null) return false;
            if (Saving) return true;
            foreach (Entry entry in _kept.Values)
                if (IsToSave(entry)) return true;
            return false;
        }

        /// <summary>Whether the disk does not have the chunk as it is now, and it can be written. A ring chunk nobody has loaded yet has nothing to write.</summary>
        private bool IsToSave(Entry entry){
            return !entry.Clean && entry.Taken != entry.Version && (entry.Copy != null || IsLoaded(entry.Position));
        }

        private static readonly Comparison<Entry> ByRegion = (a, b) => {
            int2 one = RegionFile.RegionOf(a.Position), two = RegionFile.RegionOf(b.Position);
            return one.x != two.x ? one.x.CompareTo(two.x) : one.y.CompareTo(two.y);
        };

        /// <summary>
        ///     Begins a save of every chunk the disk does not have as it is, or only of those that left memory. Nothing while one runs.
        /// </summary>
        internal void StartSave(bool everything){
            if (_store == null || Saving) return;
            everything |= _once;
            _once = false;
            if (everything) _repairing |= _store.Repair();
            _toSave.Clear();
            _next = 0;
            _failed = null;
            _everything = everything;
            if (everything){
                foreach (Entry entry in _kept.Values)
                    if (IsToSave(entry)) _toSave.Add(entry);
            }
            else{
                foreach (Copy copy in _edited)
                    if (IsToSave(copy.Entry)) _toSave.Add(copy.Entry);
                foreach (Copy copy in _ring)
                    if (IsToSave(copy.Entry)) _toSave.Add(copy.Entry);
            }

            _toSave.Sort(ByRegion);
            Saving = true;
            EndSaveWhenOver();
        }

        /// <summary>
        ///     The next part of a save: takes one chunk, or as many as there is room for when the caller <paramref name="waits" />, and
        ///     hands on what is packed.
        /// </summary>
        internal void StepSave(bool waits = false){
            bool over = _store is{ IsOver: true }; // asked first: what came before the end is taken now
            TakeFromDisk();
            if (!Saving) return;
            if (over && _given > 0) GiveUpWaiting();
            while (_packing.Count > 0 && (waits || _packing.Peek().Packing.IsCompleted)) HandOn(_packing.Dequeue());
            int most = waits ? OnTheirWayInAHurry : OnTheirWay;
            for (int left = waits ? most : 1; left > 0 && _next < _toSave.Count && _packing.Count + _store.Waiting < most; left--)
                if (!TakeSnapshot(waits)) break;
            JobHandle.ScheduleBatchedJobs();
            EndSaveWhenOver();
        }

        private void EndSaveWhenOver(){
            if (!Saving || _next < _toSave.Count || _packing.Count > 0 || _given > 0 || _repairing) return;
            Saving = false;
            _toSave.Clear();
            _copiesSaved = Time.unscaledTime;
            if (_once && _failed == null){
                if (_repeats++ < 2){
                    StartSave(true);
                    return;
                }

                _failed = "the disk does not keep what is written";
            }

            _repeats = 0;
            if (_failed != null) Problem = _failed;
            else if (_everything) Problem = null; // a save of the copies says nothing about the rest
            _failed = null;
        }

        /// <summary>The thread of the files is gone with what it had: that is as unsaved as before.</summary>
        private void GiveUpWaiting(){
            _given = 0;
            foreach (Entry entry in _kept.Values) entry.Taken = 0;
            _failed ??= SavedChunks.Over;
        }

        /// <summary>
        ///     Writes everything and waits for it. Here the main thread does its own part of the save itself, so it never waits for
        ///     something that needs it. False when not everything is on the disk (<see cref="Problem" />); it stays in memory then.
        /// </summary>
        internal bool SaveNow(){
            if (_store == null) return Problem == null;
            _store.Hurry = true;
            try{
                FinishSave(); // one that runs already took some chunks as they were then
                StartSave(true);
                FinishSave();
            }
            finally{
                if (_store != null) _store.Hurry = false;
            }

            return Problem == null;
        }

        private void FinishSave(){
            while (Saving){
                StepSave(true);
                if (Saving && _packing.Count == 0) _store.WaitForNews(20);
            }
        }

        /// <summary>Copies the next chunk of the save. False when it is not packed yet, and is taken in the next frame.</summary>
        private bool TakeSnapshot(bool waits){
            Entry entry = _toSave[_next];
            if (entry.Copy is{ Pending: true } packing && !waits && !packing.Packing.IsCompleted) return false;
            Snapshot snapshot = _freeSnapshots.Count > 0 ? _freeSnapshots.Pop() : new Snapshot();
            _next++; // after what can fail: the last of a region ends it
            snapshot.Chunk = entry.Position;
            snapshot.EndsRegion = _next == _toSave.Count || !RegionFile.RegionOf(_toSave[_next].Position).Equals(RegionFile.RegionOf(entry.Position));
            snapshot.Empty = !IsToSave(entry); // given up or written meanwhile
            snapshot.Failed = false;
            if (!snapshot.Empty){
                Stamp(entry);
                snapshot.Version = entry.Taken = entry.Version;
                snapshot.Edited = entry.Edited;
                snapshot.Stamp = entry.Stamp;
                try{
                    Fill(snapshot, entry);
                }
                catch (Exception e){
                    VoxelEngineLogger.Error<KeptChunks>($"Chunk {entry.Position.x}, {entry.Position.y} could not be copied for the save: {e}");
                    snapshot.Failed = true;
                }
            }

            _packing.Enqueue(snapshot);
            return true;
        }

        private void Fill(Snapshot snapshot, Entry entry){
            Copy copy = entry.Copy;
            if (copy is{ Pending: true }) Packed(copy);
            if (copy != null && copy.Packed->Bytes != null){
                int length = copy.Packed->Length;
                byte* bytes = (byte*)UnsafeUtility.Malloc(length, 1, ChunkLists.Allocator);
                if (bytes == null) throw new OutOfMemoryException();
                UnsafeUtility.MemCpy(bytes, copy.Packed->Bytes, length);
                *snapshot.Packed = new PackedChunk{ Bytes = bytes, Length = length };
                return;
            }

            if (copy == null){
                if (!Loaded.TryGetChunk(entry.Position, out Chunk chunk)) throw new InvalidOperationException("it is not loaded");
                snapshot.Raw = chunk.VoxelData.CloneVoxels();
            }
            else snapshot.Raw = copy.Raw.CloneVoxels(); // its packing did not work; maybe it does now
            if (!FailsToPack) snapshot.Packing = new PackChunkJob{ Names = _names, Data = snapshot.Raw, Into = snapshot.Packed }.Schedule();
        }

        private void HandOn(Snapshot snapshot){
            snapshot.Packing.Complete();
            if (snapshot.Packed->Bytes != null) snapshot.Raw = default; // the job released it
            else if (!snapshot.Empty) snapshot.Failed = true;
            _given++;
            _store.Write(snapshot);
        }

        /// <summary>A snapshot is back: the disk has that version now, or the chunk is as unsaved as before.</summary>
        private void TakeWritten(Snapshot snapshot){
            _given--;
            if (snapshot.Failed) _failed ??= "not every chunk could be written"; // never "all saved" without a reason given
            if (!snapshot.Empty && _kept.TryGetValue(snapshot.Chunk, out Entry entry) && entry.Taken == snapshot.Version){
                entry.Taken = 0;
                if (!snapshot.Failed){
                    entry.Saved = snapshot.Version;
                    entry.OnDisk = true;
                    Sort(entry);
                }
            }

            snapshot.Clear();
            _freeSnapshots.Push(snapshot);
        }
    }
}
