using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     The voxel edit of a command (fill, replace, clone, undo), given as steps: a run of one voxel in a column to
    ///     write, or null where the command is done with a column (it may have read it and written nothing), which
    ///     counts the progress. An edit of at most <see cref="ImmediateCells" /> cells runs at once, cell by cell, with
    ///     <see cref="ICommandWorld.SetVoxels" />. A bigger one is handed to the console (<see cref="CommandConsole.Tick" />)
    ///     without taking a step first, and written over the next frames, about <see cref="FrameBudgetMs" /> each, in
    ///     whole runs with <see cref="ICommandWorld.WriteColumns" />: nothing is remeshed or lit again on the way, and the
    ///     box it changed is refreshed once at the end.
    /// </summary>
    public sealed class VoxelEditTask{
        /// <summary>Cells an edit may have and still run at once.</summary>
        public const int ImmediateCells = 32768;

        /// <summary>Time a running edit takes per frame.</summary>
        public const double FrameBudgetMs = 1.0;

        /// <summary>Steps between two looks at the clock.</summary>
        private const int Batch = 32;

        private readonly List<VoxelRun> _batch = new(Batch);
        private readonly List<VoxelRun> _before = new();
        private readonly long _cells;
        private readonly List<VoxelRun> _changed = new();
        private readonly CommandContext _context;
        private readonly Func<VoxelEditTask, string> _result;
        private readonly IEnumerator<VoxelRun?> _steps;
        private readonly bool _undoable;
        private bool _any;
        private Vector3Int _min, _max;

        /// <param name="context">The world it writes to and the console that keeps the undo step.</param>
        /// <param name="label">What undo calls it, e.g. "fill".</param>
        /// <param name="steps">The runs to write in order; null where a column is done.</param>
        /// <param name="cells">The most cells the runs hold; decides whether it runs at once.</param>
        /// <param name="columns">The number of nulls in the steps, for the progress.</param>
        /// <param name="undoable">Keeps what the cells held as an undo step (not for undo itself).</param>
        /// <param name="result">The line printed when it is done.</param>
        public VoxelEditTask(CommandContext context, string label, IEnumerable<VoxelRun?> steps, long cells, long columns,
            bool undoable, Func<VoxelEditTask, string> result){
            _context = context;
            Label = label;
            _steps = steps.GetEnumerator();
            _cells = cells;
            Total = columns;
            _undoable = undoable;
            _result = result;
        }

        public string Label{ get; }

        /// <summary>Columns it has (an estimate for the progress).</summary>
        public long Total{ get; }

        /// <summary>Columns done so far.</summary>
        public long Steps{ get; private set; }

        /// <summary>Cells it wrote so far, whether that changed them or not.</summary>
        public int Writes{ get; private set; }

        /// <summary>Cells whose voxel changed.</summary>
        public int Set{ get; private set; }

        /// <summary>Cells skipped because their chunk was not loaded (e.g. it was unloaded while the edit ran).</summary>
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
        ///     Runs the edit at once when it has at most <see cref="ImmediateCells" /> cells and returns true. Otherwise
        ///     it returns false having done nothing, and <see cref="Step" /> runs it.
        /// </summary>
        public bool TryRunAtOnce(){
            if (_cells > ImmediateCells){
                Staged = true;
                return false;
            }

            RunAtOnce();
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
            for (int i = 0; i < Batch; i++){
                if (!_steps.MoveNext()) return false;
                if (_steps.Current is{ } run) _batch.Add(run);
                else Steps++;
            }

            return true;
        }

        /// <summary>
        ///     The edit as the commands always ran it: one <see cref="ICommandWorld.SetVoxels" /> of the cells, each run
        ///     from the top down (inside a chunk that joins each cell to the run above it instead of splitting runs).
        /// </summary>
        private void RunAtOnce(){
            List<VoxelWrite> writes = new();
            while (_steps.MoveNext()){
                if (_steps.Current is not{ } run){
                    Steps++;
                    continue;
                }

                for (int y = run.Top; y >= run.Bottom.y; y--)
                    writes.Add(new VoxelWrite(new Vector3Int(run.Bottom.x, y, run.Bottom.z), run.Id));
            }

            ICommandWorld world = _context.World;
            Writes = writes.Count;
            if (!_undoable){
                foreach (VoxelWrite write in writes)
                    if (!world.IsLoaded(write.Position))
                        Missed++;
                Set = world.SetVoxels(writes);
                return;
            }

            List<VoxelWrite> changed = new(writes.Count);
            foreach (VoxelWrite write in writes){
                if (!world.TryGetVoxel(write.Position, out ushort old)){
                    Missed++;
                    continue;
                }

                if (old == write.Id) continue;
                changed.Add(write);
                VoxelRuns.Add(_before, write.Position, old);
            }

            if (changed.Count == 0) return;
            Set = world.SetVoxels(changed);
            _context.Console?.Undo.Record(Label, _before);
        }

        /// <summary>Writes the batch, without remeshing or light; what it changed goes into the undo step.</summary>
        private void Flush(){
            if (_batch.Count == 0) return;
            foreach (VoxelRun run in _batch) Writes += run.Height;
            List<VoxelRun> changed = _undoable ? _before : _changed;
            int from = changed.Count;
            Set += _context.World.WriteColumns(_batch, changed, out int missed);
            Missed += missed;
            _batch.Clear();
            for (int i = from; i < changed.Count; i++){
                VoxelRun run = changed[i];
                Vector3Int top = new(run.Bottom.x, run.Top, run.Bottom.z);
                _min = _any ? Vector3Int.Min(_min, run.Bottom) : run.Bottom;
                _max = _any ? Vector3Int.Max(_max, top) : top;
                _any = true;
            }

            _changed.Clear();
        }

        private void Finish(){
            Done = true;
            if (_any) _context.World.RefreshVoxels(_min, _max);
            if (_undoable) _context.Console?.Undo.Record(Label, _before);
        }
    }
}
