using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Engine.Scripts.Data;
using Engine.Scripts.Utils.Logger;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace Engine.Scripts.World.Saves{
    /// <summary>One chunk on its way to the disk. It belongs to the main thread, then to the thread of the files, then to the main thread again.</summary>
    internal sealed unsafe class Snapshot{
        internal int2 Chunk;
        internal uint Version; // what the disk has once this is written
        internal bool Edited;
        internal ChunkStamp Stamp;

        /// <summary>Nothing to write: it only stands for the end of its region.</summary>
        internal bool Empty;

        /// <summary>The last one of its region in this save: the file is written now.</summary>
        internal bool EndsRegion;

        /// <summary>It did not get onto the disk.</summary>
        internal bool Failed;

        internal readonly PackedChunk* Packed;
        internal ChunkVoxelData Raw; // until it is packed
        internal JobHandle Packing;

        internal readonly MemoryStream Deflated = new();
        internal int Unpacked;
        internal uint Crc;

        internal Snapshot(){
            Packed = (PackedChunk*)UnsafeUtility.Malloc(sizeof(PackedChunk), UnsafeUtility.AlignOf<PackedChunk>(), ChunkLists.Allocator);
            *Packed = default;
        }

        /// <summary>Releases what it holds of a chunk; the packing is over.</summary>
        internal void Clear(){
            Packed->Free();
            Raw.Dispose();
            Raw = default;
            Packing = default;
        }

        /// <summary>The end of the object itself.</summary>
        internal void Free(){
            Packing.Complete();
            if (Packed->Bytes != null) Raw = default; // the job released it
            Clear();
            UnsafeUtility.Free(Packed, ChunkLists.Allocator);
        }
    }

    internal enum ReadState{
        Good,

        /// <summary>The file was damaged there; this is the chunk as the save before had it.</summary>
        Older,

        /// <summary>Damaged, and there is no older one.</summary>
        Lost,

        /// <summary>The file cannot be read now, but it may be later: another program has it, or its drive is gone.</summary>
        NotNow,

        /// <summary>Whole, but of a newer version of the game: it is not shown and never written over.</summary>
        Newer
    }

    /// <summary>A chunk from the disk, or why there is none. Who takes it frees the bytes.</summary>
    internal struct ReadChunk{
        internal int2 Chunk;
        internal uint Version; // the one that was asked for
        internal ReadState State;
        internal PackedChunk Packed;
        internal ChunkStamp Stamp;
    }

    /// <summary>
    ///     The edited chunks of one saved world on the disk, in region files (<see cref="RegionFile" />), and the one thread that
    ///     reads and writes them (AD-464). Only the tables are in memory: they are read when the world is opened, so from the
    ///     first frame on it is known which chunks are not to be generated. Who opens it disposes it, after the last save.
    ///     <see cref="KeptChunks" /> decides what is written and when.
    /// </summary>
    public sealed unsafe class SavedChunks : IDisposable{
        /// <summary>The folder with the region files inside a world's folder.</summary>
        public const string FolderName = "region";

        private sealed class Region{
            internal int2 Position;
            internal RegionFile.Record[] Table = new RegionFile.Record[RegionFile.Chunks];
            internal string Path; // the file the table is from: the region's own or its copy; null: no chunk is on the disk
            internal bool Damaged; // something in its own file cannot be read, so that file is kept and never becomes the copy
            internal bool Unsure; // a write broke off: read the table again before anything else
        }

        private readonly string _folder;
        private readonly Dictionary<int2, Region> _regions = new(); // after Open only the thread touches it
        private readonly List<Snapshot> _writing = new(2 * RegionFile.Chunks); // the thread's: those of the region it is at
        private readonly Snapshot[] _fresh = new Snapshot[RegionFile.Chunks];
        private byte[] _bytes = new byte[1 << 16];
        private readonly MemoryStream _file = new();

        // Between the threads, under _gate
        private readonly object _gate = new();
        private readonly Queue<ReadChunk> _wanted = new();
        private readonly Queue<Snapshot> _given = new();
        private readonly List<Snapshot> _done = new();
        private readonly List<ReadChunk> _read = new();
        private readonly List<(int2 chunk, bool older)> _found = new(); // records that turned out damaged while a region was written
        private readonly HashSet<int2> _keepAside = new();
        private string _problem;
        private int _deflating;
        private bool _hurry, _repair, _repairing, _stop, _left;
        private readonly Thread _thread;

        /// <summary>Tests only: runs on the thread before a region is written, and may throw as a full disk does.</summary>
        internal Action<int2> BeforeWrite;

        /// <summary>Tests only: runs on the thread before each of its tasks, outside of everything that expects an error.</summary>
        internal Action BeforeTask;

        /// <summary>Tests only: runs on the thread before a record of a file is read, and before one is inflated; may throw as those do.</summary>
        internal Action<string> BeforeRead;

        internal Action BeforeInflate;

        /// <summary>Tests only: runs on the thread before the new file of a region is put together.</summary>
        internal Action BeforeCompose;

        /// <summary>At the start: regions whose copy of the save before is in use, and regions of which nothing is left.</summary>
        internal int OlderRegions{ get; private set; }

        internal int LostRegions{ get; private set; }

        internal bool IsDisposed => _stop;

        /// <summary>The voxels this world ever had on the disk; after the start the thread's.</summary>
        internal WorldVoxels Voxels{ get; }

        /// <summary>
        ///     Full names of the voxels this world had and this version of the game does not have, in order, to ask the player before
        ///     the world is built. Only before the engine has it. <see cref="VoxelWorld.MissingVoxels" /> knows more once it runs.
        /// </summary>
        public string[] FindMissingVoxels(){
            return Voxels.MissingFromPackages();
        }

        private SavedChunks(string worldFolder){
            _folder = Path.Combine(worldFolder, FolderName);
            Voxels = new WorldVoxels(worldFolder);
            _thread = new Thread(Run){ Name = "Saved chunks", IsBackground = true };
        }

        // ── Open ─────────────────────────────────────────────────────────────

        /// <summary>
        ///     Reads which chunks a world's folder holds and changes nothing in it. Throws a <see cref="NewerFormatException" />, and an
        ///     <see cref="IOException" /> or <see cref="UnauthorizedAccessException" /> for a file that cannot be read now. A damaged
        ///     file does not stop the world: its copy holds, or the generator makes that place.
        /// </summary>
        public static SavedChunks Open(string worldFolder){
            SavedChunks saved = new(worldFolder);
            if (Directory.Exists(saved._folder))
                foreach (string path in Directory.GetFiles(saved._folder)){
                    string name = Path.GetFileName(path);
                    // A file that is gone beside its copy is damaged, not empty
                    if (name.EndsWith(SafeFile.Backup, StringComparison.Ordinal)) name = name[..^SafeFile.Backup.Length];
                    if (!RegionFile.TryRegionOf(name, out int2 position) || saved._regions.ContainsKey(position)) continue;
                    Region region = new(){ Position = position };
                    saved.Load(region);
                    saved._regions.Add(position, region);
                    if (region.Path == null) saved.LostRegions++;
                    else if (region.Path != saved.PathOf(position)) saved.OlderRegions++;
                }

            saved._thread.Start();
            return saved;
        }

        /// <summary>The chunks on the disk, and whether each was edited; before the first read or save.</summary>
        internal IEnumerable<(int2 chunk, bool edited)> Known(){
            foreach (Region region in _regions.Values)
                for (int i = 0; i < RegionFile.Chunks; i++)
                    if (region.Table[i].Exists)
                        yield return (RegionFile.ChunkAt(region.Position, i), region.Table[i].Edited);
        }

        private string PathOf(int2 region){
            return Path.Combine(_folder, RegionFile.NameOf(region));
        }

        /// <summary>Finds the file that holds for a region, its own or the copy, and reads the table.</summary>
        private void Load(Region region){
            string own = PathOf(region.Position), copy = own + SafeFile.Backup;
            bool there = File.Exists(own);
            if (!there && region.Path != null && !File.Exists(copy)){
                // It was there: with its drive gone it is whole, else somebody deleted it, and each chunk is found missing
                if (!Directory.Exists(_folder)) throw new DirectoryNotFoundException($"{_folder} is gone.");
                region.Damaged = true;
                region.Unsure = false;
                return;
            }

            RegionFile.Record[] table = there ? ReadTable(own, region.Position) : null;
            string path = own;
            if (table == null && File.Exists(copy)) table = ReadTable(path = copy, region.Position);
            region.Damaged = (there || File.Exists(copy)) && (table == null || (there && path == copy));
            region.Path = table == null ? null : path;
            region.Table = table ?? new RegionFile.Record[RegionFile.Chunks];
            region.Unsure = false;
        }

        /// <summary>The table of a file; null when it is damaged. Throws when the file may be read later, and for a newer format.</summary>
        private RegionFile.Record[] ReadTable(string path, int2 region){
            for (_again = Again;; _again--)
                try{
                    using FileStream file = OpenFile(path);
                    byte[] head = new byte[RegionFile.HeadBytes];
                    return RegionFile.ReadHead(head, Fill(file, head, head.Length), region);
                }
                catch (Exception e) when (e is FormatException || IsDamage(e)){
                    if (_again > 0){
                        Thread.Sleep(PauseMs);
                        continue;
                    }

                    VoxelEngineLogger.Warn<SavedChunks>($"{Path.GetFileName(path)} is damaged: {e.Message}");
                    return null;
                }
        }

        // ── Files ────────────────────────────────────────────────────────────

        private const int Tries = 4, Again = 2;

        /// <summary>Between two tries; tests with many damaged files do not wait.</summary>
        internal static int PauseMs = 40;

        private int _again; // how often something that looks damaged is read once more: one bad moment of a drive is no damage

        private static FileStream OpenFile(string path){
            for (int left = Tries;; left--)
                try{
                    return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                }
                catch (Exception e) when (left > 1 && e is (IOException or UnauthorizedAccessException) and not FileNotFoundException){
                    Thread.Sleep(PauseMs);
                }
        }

        /// <summary>
        ///     Whether an error says that the content is bad. A file that somebody else has, that may not be read, or whose drive
        ///     does not answer or is gone, is whole.
        /// </summary>
        private bool IsDamage(Exception e){
            return e is InvalidDataException || (e is IOException && !SafeFile.IsHeld(e) && !SafeFile.IsAway(e) && Directory.Exists(_folder));
        }

        private static int Fill(Stream from, byte[] into, int length){
            int filled = 0;
            while (filled < length){
                int read = from.Read(into, filled, length - filled);
                if (read == 0) break;
                filled += read;
            }

            return filled;
        }

        /// <summary>
        ///     Reads a record into <see cref="_bytes" />. False when it is damaged; throws when the file may be read later.
        /// </summary>
        private bool ReadRecord(ref FileStream file, string path, in RegionFile.Record record){
            while (!TryReadRecord(ref file, path, record)){
                file?.Dispose(); // also after the last try: the next record gets a fresh one
                file = null;
                if (_again-- <= 0) return false;
                Thread.Sleep(PauseMs);
            }

            return true;
        }

        private bool TryReadRecord(ref FileStream file, string path, in RegionFile.Record record){
            try{
                BeforeRead?.Invoke(path);
                file ??= OpenFile(path);
                if (!record.Exists || record.Offset < RegionFile.HeadBytes || (long)record.Offset + record.Length > file.Length) return false;
                if (_bytes.Length < record.Length) _bytes = new byte[math.max((int)record.Length, _bytes.Length * 2)];
                file.Position = record.Offset;
                return Fill(file, _bytes, (int)record.Length) == record.Length && Crc32.Of(_bytes, 0, (int)record.Length) == record.Crc;
            }
            catch (Exception e) when (IsDamage(e)){
                VoxelEngineLogger.Warn<SavedChunks>($"{Path.GetFileName(path)} cannot be read at {record.Offset}: {e.Message}");
                return false;
            }
        }

        /// <summary>
        ///     The record in <see cref="_bytes" /> as a chunk; false when it is none. Throws a <see cref="NewerFormatException" /> when
        ///     it holds more than this version knows.
        /// </summary>
        private bool TryInflate(in RegionFile.Record record, out PackedChunk packed, out ChunkStamp stamp){
            packed = default;
            stamp = default;
            if (record.Unpacked <= ChunkStamp.Bytes || record.Unpacked > RegionFile.MostUnpacked) return false;
            bool whole = false;
            try{
                BeforeInflate?.Invoke();
                using DeflateStream inflate = new(new MemoryStream(_bytes, 0, (int)record.Length, false), CompressionMode.Decompress);
                byte[] head = new byte[ChunkStamp.Bytes];
                if (Fill(inflate, head, head.Length) < head.Length) return false;
                stamp = new ChunkStamp{ Generator = (ushort)RegionFile.Get16(head, 0), Settings = RegionFile.Get64(head, 2) };
                packed.Length = (int)record.Unpacked - ChunkStamp.Bytes;
                packed.Bytes = (byte*)UnsafeUtility.Malloc(packed.Length, 1, ChunkLists.Allocator);
                if (packed.Bytes == null) throw new OutOfMemoryException();
                int filled = 0;
                while (filled < packed.Length){
                    int read = inflate.Read(new Span<byte>(packed.Bytes + filled, packed.Length - filled));
                    if (read == 0) break;
                    filled += read;
                }

                bool newer = false;
                whole = filled == packed.Length && inflate.ReadByte() < 0 && packed.IsWhole(out newer);
                if (newer) throw new NewerFormatException(RegionFile.Newer);
                return whole;
            }
            catch (Exception e) when (e is InvalidDataException or IOException){
                // Mono has the second for bytes that are not deflated, and for too little memory, which says nothing about them
                if (e.Message.Contains("memory", StringComparison.OrdinalIgnoreCase)) throw new OutOfMemoryException(e.Message);
                return false;
            }
            finally{
                if (!whole) packed.Free();
            }
        }

        // ── The main thread's side ───────────────────────────────────────────

        /// <summary>Asks for a chunk; the answer comes with <see cref="Take" />.</summary>
        internal void Want(int2 chunk, uint version){
            lock (_gate){
                if (IsOver){
                    _read.Add(new ReadChunk{ Chunk = chunk, Version = version, State = ReadState.NotNow });
                    return;
                }

                _wanted.Enqueue(new ReadChunk{ Chunk = chunk, Version = version });
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>
        ///     Gives a packed chunk away to be written. Those of one region come one after the other, and the last one
        ///     <see cref="Snapshot.EndsRegion" />. It comes back with <see cref="Take" />, written or not.
        /// </summary>
        internal void Write(Snapshot snapshot){
            lock (_gate){
                if (IsOver){
                    snapshot.Failed = true;
                    _problem ??= Over;
                    _done.Add(snapshot);
                    return;
                }

                _given.Enqueue(snapshot);
                Monitor.PulseAll(_gate);
            }
        }

        internal const string Over = "the files of the world are closed already";

        /// <summary>The thread takes nothing any more: it was ended, or an error ended it.</summary>
        internal bool IsOver => _stop || !_thread.IsAlive;

        /// <summary>Given snapshots that are not deflated yet.</summary>
        internal int Waiting{
            get{
                lock (_gate) return _given.Count + _deflating;
            }
        }

        /// <summary>Somebody waits: all processors deflate.</summary>
        internal bool Hurry{
            set{
                lock (_gate) _hurry = value;
            }
        }

        /// <summary>The file of this region is copied before it is written the next time, as a part of it cannot be kept.</summary>
        internal void KeepAside(int2 region){
            lock (_gate) _keepAside.Add(region);
        }

        /// <summary>
        ///     Makes whole what was damaged at the start, once: a region whose copy holds is written from it, and the files of one of
        ///     which nothing is left are moved aside. Opening a world must not do it, as it changes nothing.
        /// </summary>
        /// <returns>Whether there is something to do.</returns>
        internal bool Repair(){
            if (OlderRegions + LostRegions == 0) return false;
            OlderRegions = LostRegions = 0;
            lock (_gate){
                _repair = _repairing = true;
                Monitor.PulseAll(_gate);
            }

            return true;
        }

        /// <summary>Adds what is ready to the lists; the text says why something was not written, null when all was.</summary>
        /// <param name="repairing">Whether the repair goes on; what it finds is not in the lists yet.</param>
        internal string Take(List<Snapshot> done, List<ReadChunk> read, List<(int2 chunk, bool older)> found, out bool repairing){
            lock (_gate){
                repairing = _repairing && !IsOver;
                done.AddRange(_done);
                read.AddRange(_read);
                found.AddRange(_found);
                _done.Clear();
                _read.Clear();
                _found.Clear();
                string problem = _problem;
                _problem = null;
                return problem;
            }
        }

        /// <summary>Sleeps until something is ready or the thread can take more, or the time is over.</summary>
        internal void WaitForNews(int milliseconds){
            lock (_gate)
                if (_done.Count == 0) Monitor.Wait(_gate, milliseconds);
        }

        /// <summary>Writes what was given before, and ends the thread. Nothing is written after it.</summary>
        public void Dispose(){
            lock (_gate){
                if (_stop) return;
                _stop = true;
                Monitor.PulseAll(_gate);
            }

            _thread.Join();
            if (Directory.Exists(Path.GetDirectoryName(_folder))) Voxels.Write(true);
            lock (_gate){
                foreach (Snapshot snapshot in _writing) snapshot.Failed = true; // the end of its region never came
                _done.AddRange(_writing);
                _writing.Clear();
                if (_left) FreeResults(); // else whoever waits for them still takes them
            }
        }

        /// <summary>Nobody takes results any more; what was given is written all the same.</summary>
        internal void Leave(){
            lock (_gate){
                _left = true;
                if (!_thread.IsAlive) FreeResults();
            }
        }

        private void FreeResults(){
            foreach (Snapshot snapshot in _done) snapshot.Free();
            foreach (ReadChunk read in _read) read.Packed.Free();
            _done.Clear();
            _read.Clear();
        }

        // ── The thread ───────────────────────────────────────────────────────

        private readonly List<Snapshot> _batch = new(1024);
        private int _batchAt; // those before it are in _writing or done
        private bool _answering;
        private ReadChunk _asked;

        private void Run(){
            while (true)
                try{
                    if (!DoTask()) return;
                }
                catch (Exception e){
                    GiveBack(e.Message); // first, as the log needs memory too
                    VoxelEngineLogger.Error<SavedChunks>($"The thread of the saved chunks goes on after an error: {e}");
                }
        }

        /// <summary>An error nobody expected: what the thread had goes back undone, so that nobody waits for it.</summary>
        private void GiveBack(string problem){
            lock (_gate){
                for (; _batchAt < _batch.Count; _batchAt++) _writing.Add(_batch[_batchAt]);
                foreach (Snapshot snapshot in _writing) snapshot.Failed = true;
                _done.AddRange(_writing);
                if (_batch.Count > 0) _problem ??= problem;
                _writing.Clear();
                _batch.Clear();
                _deflating = 0;
                if (!_repair) _repairing = false;
                if (_answering){
                    _asked.Packed.Free();
                    _asked.Packed = default;
                    _asked.State = ReadState.NotNow;
                    _read.Add(_asked);
                    _answering = false;
                }

                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>The next thing to do; false when the end has come and nothing is left.</summary>
        private bool DoTask(){
            bool repairs = false;
            _batch.Clear();
            _batchAt = 0;
            lock (_gate){
                while (!_stop && !_repair && _wanted.Count == 0 && _given.Count == 0) Monitor.Wait(_gate);
                while (_stop && _wanted.Count > 0){
                    ReadChunk open = _wanted.Dequeue();
                    open.State = ReadState.NotNow;
                    _read.Add(open);
                }

                _answering = _wanted.Count > 0; // before the next file: the world waits for it
                if (_answering) _asked = _wanted.Dequeue();
                else if (_repair){
                    repairs = true;
                    _repair = false;
                }
                else{
                    if (_given.Count == 0) return false;
                    do _batch.Add(_given.Dequeue());
                    while (_hurry && _given.Count > 0);
                    _deflating = _batch.Count;
                }
            }

            BeforeTask?.Invoke();
            if (_answering) Answer();
            else if (repairs) RepairRegions();
            else Write(_batch);
            return true;
        }

        private void Answer(){
            bool all = false; // the file is to blame, so the other chunks that wait for it need no try of their own
            try{
                Read(ref _asked);
                if (_asked.Packed.Bytes != null) Voxels.Add(_asked.Packed);
            }
            catch (NewerFormatException){
                _asked.State = ReadState.Newer;
            }
            catch (Exception e){ // never "lost" for an error that says nothing about the file
                VoxelEngineLogger.Warn<SavedChunks>($"Chunk {_asked.Chunk.x}, {_asked.Chunk.y} cannot be read now, it is tried again: {e.Message}");
                _asked.State = ReadState.NotNow;
                all = e is IOException or UnauthorizedAccessException;
            }

            lock (_gate){
                _read.Add(_asked);
                int2 region = RegionFile.RegionOf(_asked.Chunk);
                for (int left = all ? _wanted.Count : 0; left > 0; left--){
                    ReadChunk other = _wanted.Dequeue();
                    if (RegionFile.RegionOf(other.Chunk).Equals(region)){
                        other.State = ReadState.NotNow;
                        _read.Add(other);
                    }
                    else _wanted.Enqueue(other);
                }

                _answering = false;
                _asked = default;
                Monitor.PulseAll(_gate);
            }
        }

        private void Read(ref ReadChunk wanted){
            Region region = _regions[RegionFile.RegionOf(wanted.Chunk)];
            if (region.Unsure) Load(region);
            _again = Again;
            int index = RegionFile.IndexOf(wanted.Chunk);
            FileStream file = null;
            try{
                wanted.State = ReadState.Good;
                if (region.Path != null && ReadRecord(ref file, region.Path, region.Table[index]) && TryInflate(region.Table[index], out wanted.Packed, out wanted.Stamp)) return;
            }
            finally{
                file?.Dispose();
            }

            region.Damaged = true;
            wanted.State = ReadState.Older;
            if (TryCopyOf(region, out string path, out RegionFile.Record[] table)){
                file = null;
                try{
                    if (ReadRecord(ref file, path, table[index]) && TryInflate(table[index], out wanted.Packed, out wanted.Stamp)) return;
                }
                finally{
                    file?.Dispose();
                }
            }

            if (!Directory.Exists(_folder)) throw new DirectoryNotFoundException($"{_folder} is gone.");
            region.Table[index] = default; // not taken along into the next file; the damaged one is kept
            wanted.State = ReadState.Lost;
        }

        /// <summary>The copy of the save before, when it is there, whole and not in use already.</summary>
        private bool TryCopyOf(Region region, out string path, out RegionFile.Record[] table){
            path = PathOf(region.Position) + SafeFile.Backup;
            table = region.Path != path && File.Exists(path) ? ReadTable(path, region.Position) : null;
            return table != null;
        }

        private void Write(List<Snapshot> batch){
            if (batch.Count == 1) Deflate(batch[0]);
            else Parallel.ForEach(batch, Deflate);
            lock (_gate){
                _deflating = 0;
                Monitor.PulseAll(_gate);
            }

            while (_batchAt < batch.Count){
                Snapshot snapshot = batch[_batchAt];
                // The end of a region did not come: never mix two, each has its own places
                if (_writing.Count > 0 && !RegionFile.RegionOf(_writing[0].Chunk).Equals(RegionFile.RegionOf(snapshot.Chunk))) WriteRegion();
                _writing.Add(snapshot);
                _batchAt++;
                if (snapshot.EndsRegion) WriteRegion();
            }
        }

        private static void Deflate(Snapshot snapshot){
            if (snapshot.Empty || snapshot.Failed) return;
            try{
                byte[] head = new byte[ChunkStamp.Bytes];
                RegionFile.Put16(head, 0, snapshot.Stamp.Generator);
                RegionFile.Put64(head, 2, snapshot.Stamp.Settings);
                snapshot.Deflated.SetLength(0);
                using (DeflateStream deflate = new(snapshot.Deflated, CompressionLevel.Optimal, true)){
                    deflate.Write(head, 0, head.Length);
                    deflate.Write(new ReadOnlySpan<byte>(snapshot.Packed->Bytes, snapshot.Packed->Length));
                }

                snapshot.Unpacked = head.Length + snapshot.Packed->Length;
                snapshot.Crc = Crc32.Of(snapshot.Deflated.GetBuffer(), 0, (int)snapshot.Deflated.Length);
            }
            catch (Exception e){
                VoxelEngineLogger.Error<SavedChunks>($"Chunk {snapshot.Chunk.x}, {snapshot.Chunk.y} could not be deflated: {e}");
                snapshot.Failed = true;
            }
        }

        private void RepairRegions(){
            foreach (Region region in _regions.Values){
                if (region.Path == PathOf(region.Position) || !region.Damaged && region.Path == null) continue;
                try{
                    _bad.Clear();
                    if (region.Path != null) WriteRegion(region.Position);
                    else{
                        string own = PathOf(region.Position), copy = own + SafeFile.Backup;
                        if (File.Exists(own)) SafeFile.MoveAside(own);
                        if (File.Exists(copy)) SafeFile.MoveAside(copy);
                        region.Damaged = false;
                    }

                    lock (_gate) _found.AddRange(_bad);
                }
                catch (Exception e){ // it is as it was, and the next start tries again
                    region.Unsure = true;
                    VoxelEngineLogger.Warn<SavedChunks>($"{RegionFile.NameOf(region.Position)} could not be repaired: {e.Message}");
                }
            }

            lock (_gate){
                _repairing = false;
                Monitor.PulseAll(_gate);
            }
        }

        private readonly List<(int2 chunk, bool older)> _bad = new();

        /// <summary>Writes the file of the region the collected snapshots are in, with its other chunks as they are.</summary>
        private void WriteRegion(){
            int2 position = RegionFile.RegionOf(_writing[0].Chunk);
            string problem = null;
            _bad.Clear();
            bool any = false;
            foreach (Snapshot snapshot in _writing)
                if (snapshot.Failed) problem = "there was not enough memory";
                else any |= !snapshot.Empty;
            if (any)
                try{
                    WriteRegion(position);
                }
                catch (Exception e){
                    problem = e.Message;
                    _bad.Clear(); // found again the next time
                    if (_regions.TryGetValue(position, out Region region)) region.Unsure = true; // the old file holds, or the new one
                    foreach (Snapshot snapshot in _writing) snapshot.Failed = true;
                    VoxelEngineLogger.Error<SavedChunks>($"{RegionFile.NameOf(position)} could not be written: {e}");
                }

            lock (_gate){
                _done.AddRange(_writing);
                _writing.Clear(); // at once: each goes back once, whatever happens next
                _problem ??= problem;
                _found.AddRange(_bad);
                Monitor.PulseAll(_gate);
            }
        }

        private void WriteRegion(int2 position){
            BeforeWrite?.Invoke(position);
            string world = Path.GetDirectoryName(_folder);
            if (!Directory.Exists(world)) throw new DirectoryNotFoundException($"{world} is gone."); // never begin a second one in its place
            if (!_regions.TryGetValue(position, out Region region)){
                region = new Region{ Position = position };
                Load(region); // a file that came after the start is not written over unseen
                _regions.Add(position, region);
            }
            else if (region.Unsure) Load(region);
            else if (region.Path != null && !Directory.Exists(_folder)) throw new DirectoryNotFoundException($"{_folder} is gone.");

            foreach (Snapshot snapshot in _writing)
                if (!snapshot.Empty && !snapshot.Failed) Voxels.Add(*snapshot.Packed);
            Voxels.Write();
            BeforeCompose?.Invoke();
            RegionFile.Record[] table = Compose(region);
            string own = PathOf(position), copy = own + SafeFile.Backup;
            bool asked;
            lock (_gate) asked = _keepAside.Contains(position);
            bool aside = region.Damaged || asked;
            // Without the file itself the copy is the damaged one, and the save after this would be its end
            if (aside && !File.Exists(own) && File.Exists(copy) && (region.Path == null || _bad.Count > 0)) SafeFile.CopyAside(copy);
            int length = (int)_file.Length;
            SafeFile.Write(own, _file.GetBuffer(), length, aside, written => Check(written, length));
            if (asked)
                lock (_gate) _keepAside.Remove(position); // one that was asked for meanwhile stays for the next time
            region.Table = table;
            region.Path = own;
            region.Damaged = false;
        }

        /// <summary>Puts the new file together in <see cref="_file" />. A chunk that stays is checked; a bad one is taken from the copy, or left out.</summary>
        private RegionFile.Record[] Compose(Region region){
            Array.Clear(_fresh, 0, _fresh.Length);
            foreach (Snapshot snapshot in _writing)
                if (!snapshot.Empty && !snapshot.Failed) _fresh[RegionFile.IndexOf(snapshot.Chunk)] = snapshot;
            RegionFile.Record[] table = new RegionFile.Record[RegionFile.Chunks], older = null;
            string copy = null;
            _again = Again; // for all of them together: a file full of damage must not hold up the end of the game
            FileStream own = null, before = null;
            _file.SetLength(RegionFile.HeadBytes);
            _file.Position = RegionFile.HeadBytes;
            try{
                for (int i = 0; i < table.Length; i++){
                    RegionFile.Record record = region.Table[i];
                    if (_fresh[i] is{ } fresh){
                        record = new RegionFile.Record{
                            Length = (uint)fresh.Deflated.Length, Unpacked = (uint)fresh.Unpacked, Crc = fresh.Crc, Kind = fresh.Edited ? RegionFile.KindEdited : RegionFile.KindRing
                        };
                        table[i] = Append(record, fresh.Deflated.GetBuffer());
                        continue;
                    }

                    if (!record.Exists) continue;
                    if (!ReadRecord(ref own, region.Path, record)){
                        region.Damaged = true;
                        if (older == null && !TryCopyOf(region, out copy, out older)) older = new RegionFile.Record[RegionFile.Chunks];
                        record = older[i];
                        bool found = record.Exists && ReadRecord(ref before, copy, record);
                        _bad.Add((RegionFile.ChunkAt(region.Position, i), found));
                        if (!found) continue;
                    }

                    table[i] = Append(record, _bytes);
                }
            }
            finally{
                own?.Dispose();
                before?.Dispose();
            }

            RegionFile.WriteHead(_file.GetBuffer(), region.Position, table);
            return table;
        }

        private RegionFile.Record Append(RegionFile.Record record, byte[] bytes){
            record.Offset = (uint)_file.Position;
            _file.Write(bytes, 0, (int)record.Length);
            return record;
        }

        /// <summary>Reads the head back: a file that did not get there is noticed while the one before is still in its place.</summary>
        private void Check(string path, int length){
            using FileStream file = OpenFile(path);
            byte[] head = new byte[RegionFile.HeadBytes], written = _file.GetBuffer();
            bool same = file.Length == length && Fill(file, head, head.Length) == head.Length;
            for (int i = 0; i < head.Length && same; i++) same = head[i] == written[i];
            if (!same) throw new IOException($"{Path.GetFileName(path)} is not what was written.");
        }
    }
}
