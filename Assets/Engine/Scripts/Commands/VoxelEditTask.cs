using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     The voxel edit of a command (fill, replace, clone, undo), given as steps: a write, or null for a step that
    ///     writes nothing (a cell that was only read), so that reading counts as work too. An edit of at most
    ///     <see cref="ImmediateSteps" /> steps runs at once with <see cref="ICommandWorld.SetVoxels" />. A bigger one
    ///     is handed to the console (<see cref="CommandConsole.Tick" />) and written over several frames, about
    ///     <see cref="FrameBudgetMs" /> each, with <see cref="ICommandWorld.WriteVoxels" />: nothing is remeshed or
    ///     lit again on the way, and the box it changed is refreshed once at the end.
    /// </summary>
    public sealed class VoxelEditTask{
        /// <summary>Steps an edit may have and still run at once.</summary>
        public const int ImmediateSteps = 32768;

        /// <summary>Time a running edit takes per frame.</summary>
        public const double FrameBudgetMs = 1.0;

        /// <summary>Steps between two looks at the clock.</summary>
        private const int Batch = 512;

        private readonly List<VoxelWrite> _batch = new(Batch);
        private readonly List<VoxelWrite> _before = new();
        private readonly List<VoxelWrite> _changed = new(Batch);
        private readonly CommandContext _context;
        private readonly Func<VoxelEditTask, string> _result;
        private readonly IEnumerator<VoxelWrite?> _steps;
        private readonly bool _undoable;
        private bool _any;
        private Vector3Int _min, _max;

        /// <summary>Writes read by <see cref="TryRunAtOnce" /> that are still to be written; null when none are left.</summary>
        private List<VoxelWrite> _pending;

        private int _pendingAt;

        /// <param name="context">The world it writes to and the console that keeps the undo step.</param>
        /// <param name="label">What undo calls it, e.g. "fill".</param>
        /// <param name="steps">The writes in order; null for a step without one.</param>
        /// <param name="total">The number of steps, for the progress.</param>
        /// <param name="undoable">Keeps what the cells held as an undo step (not for undo itself).</param>
        /// <param name="result">The line printed when it is done.</param>
        public VoxelEditTask(CommandContext context, string label, IEnumerable<VoxelWrite?> steps, long total, bool undoable,
            Func<VoxelEditTask, string> result){
            _context = context;
            Label = label;
            _steps = steps.GetEnumerator();
            Total = total;
            _undoable = undoable;
            _result = result;
        }

        public string Label{ get; }

        /// <summary>Steps it has (an estimate for the progress).</summary>
        public long Total{ get; }

        /// <summary>Steps taken so far.</summary>
        public long Steps{ get; private set; }

        /// <summary>Writes it had so far, whether they changed a cell or not.</summary>
        public int Writes{ get; private set; }

        /// <summary>Cells whose voxel changed.</summary>
        public int Set{ get; private set; }

        /// <summary>Writes skipped because their chunk was not loaded (e.g. it was unloaded while the edit ran).</summary>
        public int Missed{ get; private set; }

        /// <summary>True once every step is written; <see cref="Result" /> says what it did.</summary>
        public bool Done{ get; private set; }

        /// <summary>True when it runs over several frames.</summary>
        public bool Staged{ get; private set; }

        /// <summary>How far it is, 0 to 99 while it runs.</summary>
        public int Percent => Total <= 0 ? 0 : (int)Math.Min(99, Steps * 100 / Total);

        /// <summary>The line for the console, once it is done.</summary>
        public string Result => _result(this);

        /// <summary>
        ///     Runs the edit at once when it has at most <see cref="ImmediateSteps" /> steps and returns true. Otherwise
        ///     it returns false having written nothing, and <see cref="Step" /> writes the steps read so far and the rest.
        /// </summary>
        public bool TryRunAtOnce(){
            List<VoxelWrite> writes = new();
            bool more = true;
            while (Steps < ImmediateSteps && (more = _steps.MoveNext())){
                Steps++;
                if (_steps.Current is{ } write) writes.Add(write);
            }

            if (more && _steps.MoveNext()){
                Steps++;
                if (_steps.Current is{ } write) writes.Add(write);
                // the writes read so far are written by the next steps, not in this frame
                Staged = true;
                _pending = writes;
                return false;
            }

            RunAtOnce(writes);
            Done = true;
            return true;
        }

        /// <summary>
        ///     Writes steps for about <paramref name="budgetMs" /> milliseconds (at least one batch); true when the edit
        ///     is done.
        /// </summary>
        public bool Step(double budgetMs){
            if (Done) return true;
            long start = Stopwatch.GetTimestamp();
            double ticks = budgetMs * Stopwatch.Frequency / 1000.0;
            long end = ticks >= long.MaxValue - start ? long.MaxValue : start + (long)ticks;
            do{
                bool more = Read();
                Flush();
                if (more) continue;
                Finish();
                return true;
            } while (Stopwatch.GetTimestamp() < end);

            return false;
        }

        /// <summary>Takes up to a batch of steps; false when there are no more.</summary>
        private bool Read(){
            if (_pending != null){
                int count = Math.Min(Batch, _pending.Count - _pendingAt);
                for (int i = 0; i < count; i++) _batch.Add(_pending[_pendingAt + i]);
                _pendingAt += count;
                if (_pendingAt == _pending.Count) _pending = null;
                return true;
            }

            for (int i = 0; i < Batch; i++){
                if (!_steps.MoveNext()) return false;
                Steps++;
                if (_steps.Current is{ } write) _batch.Add(write);
            }

            return true;
        }

        /// <summary>The edit as the commands always ran it: one <see cref="ICommandWorld.SetVoxels" />.</summary>
        private void RunAtOnce(List<VoxelWrite> writes){
            ICommandWorld world = _context.World;
            Writes = writes.Count;
            if (!_undoable){
                foreach (VoxelWrite write in writes)
                    if (!world.IsLoaded(write.Position))
                        Missed++;
                Set = world.SetVoxels(writes);
                return;
            }

            Collect(writes);
            if (_changed.Count == 0) return;
            Set = world.SetVoxels(_changed);
            _context.Console?.Undo.Record(Label, _before);
        }

        /// <summary>Writes the batch, without remeshing or light.</summary>
        private void Flush(){
            if (_batch.Count == 0) return;
            Writes += _batch.Count;
            Collect(_batch);
            _batch.Clear();
            if (_changed.Count == 0) return;
            Set += _context.World.WriteVoxels(_changed);
            foreach (VoxelWrite write in _changed){
                _min = _any ? Vector3Int.Min(_min, write.Position) : write.Position;
                _max = _any ? Vector3Int.Max(_max, write.Position) : write.Position;
                _any = true;
            }
        }

        /// <summary>The writes that change their cell into <see cref="_changed" />, and what they held into the undo step.</summary>
        private void Collect(List<VoxelWrite> writes){
            ICommandWorld world = _context.World;
            _changed.Clear();
            foreach (VoxelWrite write in writes){
                if (!world.TryGetVoxel(write.Position, out ushort old)){
                    Missed++;
                    continue;
                }

                if (old == write.Id) continue;
                _changed.Add(write);
                if (_undoable) _before.Add(new VoxelWrite(write.Position, old));
            }
        }

        private void Finish(){
            Done = true;
            if (_any) _context.World.RefreshVoxels(_min, _max);
            if (_undoable) _context.Console?.Undo.Record(Label, _before);
        }
    }
}
