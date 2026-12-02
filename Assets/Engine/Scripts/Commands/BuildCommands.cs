using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     The voxel edits of commands that <c>undo</c> takes back, newest last: each step keeps the voxels the cells
    ///     held before. At most <see cref="MaxSteps" /> are kept; a world built again clears them.
    /// </summary>
    public sealed class VoxelUndo{
        /// <summary>Steps kept; older ones are dropped.</summary>
        public const int MaxSteps = 16;

        private readonly List<(string label, VoxelWrite[] before)> _steps = new();

        public int Count => _steps.Count;

        /// <summary>Keeps a step: what the edited cells held before; an empty one is not kept.</summary>
        public void Record(string label, IReadOnlyList<VoxelWrite> before){
            if (before == null || before.Count == 0) return;
            VoxelWrite[] copy = new VoxelWrite[before.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = before[i];
            _steps.Add((label, copy));
            if (_steps.Count > MaxSteps) _steps.RemoveAt(0);
        }

        /// <summary>Takes the newest step off.</summary>
        public bool TryTake(out string label, out VoxelWrite[] before){
            label = null;
            before = null;
            if (_steps.Count == 0) return false;
            (label, before) = _steps[^1];
            _steps.RemoveAt(_steps.Count - 1);
            return true;
        }

        public void Clear(){
            _steps.Clear();
        }
    }

    /// <summary>A box of voxel cells between two corners, as the box commands take it.</summary>
    internal readonly struct CellBox{
        /// <summary>The most cells a box command changes at once.</summary>
        public const int MaxCells = 32768;

        public readonly Vector3Int Min, Max;

        public CellBox(Vector3Int a, Vector3Int b){
            Min = Vector3Int.Min(a, b);
            Max = Vector3Int.Max(a, b);
        }

        public Vector3Int Size => Max - Min + Vector3Int.one;

        public long Cells => (long)Size.x * Size.y * Size.z;

        public override string ToString(){
            return $"{Min.x} {Min.y} {Min.z} to {Max.x} {Max.y} {Max.z}";
        }

        /// <summary>The corners from arguments <paramref name="first" /> to <paramref name="first" /> + 5.</summary>
        public static CellBox From(CommandArguments arguments, int first){
            return new CellBox(Corner(arguments, first), Corner(arguments, first + 3));
        }

        public static Vector3Int Corner(CommandArguments arguments, int first){
            return new Vector3Int(arguments.Get<int>(first), arguments.Get<int>(first + 1), arguments.Get<int>(first + 2));
        }

        /// <summary>Null when the box fits the cell limit, lies inside the world and is loaded; else why not.</summary>
        public string Check(ICommandWorld world){
            if (Cells > MaxCells) return $"The box has {Cells} blocks; at most {MaxCells} at once.";
            if (Min.y < 0 || Max.y >= world.Height) return $"The box reaches outside the world (y 0 to {world.Height - 1}).";
            for (int x = Min.x; x <= Max.x; x++)
            for (int z = Min.z; z <= Max.z; z++)
                if (!world.IsLoaded(new Vector3Int(x, Min.y, z)))
                    return $"The chunk at {x} {Min.y} {z} is not loaded.";
            return null;
        }

        /// <summary>Every cell, x fastest, then z, then y.</summary>
        public IEnumerable<Vector3Int> CellsInOrder(){
            for (int y = Min.y; y <= Max.y; y++)
            for (int z = Min.z; z <= Max.z; z++)
            for (int x = Min.x; x <= Max.x; x++)
                yield return new Vector3Int(x, y, z);
        }
    }

    /// <summary>Shared steps of the commands that edit voxels and can be undone.</summary>
    internal static class VoxelEdits{
        /// <summary>
        ///     Writes the cells whose voxel changes, keeps what they held for <c>undo</c>, and returns how many were
        ///     set.
        /// </summary>
        public static int Apply(CommandContext context, string label, List<VoxelWrite> writes){
            ICommandWorld world = context.World;
            List<VoxelWrite> changed = new(writes.Count);
            List<VoxelWrite> before = new(writes.Count);
            foreach (VoxelWrite write in writes){
                if (!world.TryGetVoxel(write.Position, out ushort old) || old == write.Id) continue;
                changed.Add(write);
                before.Add(new VoxelWrite(write.Position, old));
            }

            if (changed.Count == 0) return 0;
            int set = world.SetVoxels(changed);
            context.Console?.Undo.Record(label, before);
            return set;
        }

        /// <summary>"1 block", "5 blocks".</summary>
        public static string Blocks(int count){
            return count == 1 ? "1 block" : $"{count} blocks";
        }

        public static string Name(ICommandWorld world, ushort id){
            return world.Voxels.TryGetName(id, out string name) ? name : $"#{id}";
        }
    }

    /// <summary>fill x1 y1 z1 x2 y2 z2 voxel: puts a voxel into every cell of a box (at most <see cref="CellBox.MaxCells" />).</summary>
    public sealed class FillCommand : ConsoleCommand{
        public FillCommand() : base("fill", "Fills the box between two corners with a voxel.", null,
            BoxParameters(new VoxelParameter("voxel"))){ }

        internal static CommandParameter[] BoxParameters(params CommandParameter[] more){
            List<CommandParameter> list = new(){
                new CoordinateParameter("x1", 0, CoordinateKind.Block),
                new CoordinateParameter("y1", 1, CoordinateKind.Block),
                new CoordinateParameter("z1", 2, CoordinateKind.Block),
                new CoordinateParameter("x2", 0, CoordinateKind.Block),
                new CoordinateParameter("y2", 1, CoordinateKind.Block),
                new CoordinateParameter("z2", 2, CoordinateKind.Block)
            };
            list.AddRange(more);
            return list.ToArray();
        }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandWorld world = context.World;
            if (world == null) return CommandResult.Fail("There is no world.");
            CellBox box = CellBox.From(arguments, 0);
            string problem = box.Check(world);
            if (problem != null) return CommandResult.Fail(problem);
            ushort id = arguments.Get<ushort>(6);
            List<VoxelWrite> writes = new((int)box.Cells);
            foreach (Vector3Int cell in box.CellsInOrder()) writes.Add(new VoxelWrite(cell, id));
            int set = VoxelEdits.Apply(context, "fill", writes);
            return CommandResult.Ok($"Filled {VoxelEdits.Blocks(set)} with {VoxelEdits.Name(world, id)} ({box}).");
        }
    }

    /// <summary>replace x1 y1 z1 x2 y2 z2 from to: swaps one voxel for another inside a box.</summary>
    public sealed class ReplaceCommand : ConsoleCommand{
        public ReplaceCommand() : base("replace", "Swaps one voxel for another inside the box between two corners.", null,
            FillCommand.BoxParameters(new VoxelParameter("from"), new VoxelParameter("to"))){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandWorld world = context.World;
            if (world == null) return CommandResult.Fail("There is no world.");
            CellBox box = CellBox.From(arguments, 0);
            string problem = box.Check(world);
            if (problem != null) return CommandResult.Fail(problem);
            ushort from = arguments.Get<ushort>(6), to = arguments.Get<ushort>(7);
            List<VoxelWrite> writes = new();
            foreach (Vector3Int cell in box.CellsInOrder())
                if (world.TryGetVoxel(cell, out ushort id) && id == from)
                    writes.Add(new VoxelWrite(cell, to));
            int set = VoxelEdits.Apply(context, "replace", writes);
            return CommandResult.Ok(
                $"Replaced {VoxelEdits.Blocks(set)} of {VoxelEdits.Name(world, from)} with {VoxelEdits.Name(world, to)} ({box}).");
        }
    }

    /// <summary>
    ///     clone x1 y1 z1 x2 y2 z2 x y z: copies the voxels of a box so that its lowest corner lands on x y z; the
    ///     boxes may overlap.
    /// </summary>
    public sealed class CloneCommand : ConsoleCommand{
        public CloneCommand() : base("clone", "Copies the box between two corners to x y z (its lowest corner).", null,
            FillCommand.BoxParameters(
                new CoordinateParameter("x", 0, CoordinateKind.Block),
                new CoordinateParameter("y", 1, CoordinateKind.Block),
                new CoordinateParameter("z", 2, CoordinateKind.Block))){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandWorld world = context.World;
            if (world == null) return CommandResult.Fail("There is no world.");
            CellBox source = CellBox.From(arguments, 0);
            string problem = source.Check(world);
            if (problem != null) return CommandResult.Fail(problem);
            Vector3Int offset = CellBox.Corner(arguments, 6) - source.Min;
            CellBox target = new(source.Min + offset, source.Max + offset);
            problem = target.Check(world);
            if (problem != null) return CommandResult.Fail(problem);

            // read the whole source first, so an overlapping target does not copy cells it already changed
            List<VoxelWrite> writes = new((int)source.Cells);
            foreach (Vector3Int cell in source.CellsInOrder())
                if (world.TryGetVoxel(cell, out ushort id))
                    writes.Add(new VoxelWrite(cell + offset, id));
            int set = VoxelEdits.Apply(context, "clone", writes);
            return CommandResult.Ok($"Cloned {source} to {target.Min.x} {target.Min.y} {target.Min.z} ({VoxelEdits.Blocks(set)} changed).");
        }
    }

    /// <summary>undo: takes back the newest voxel edit of setvoxel, fill, replace or clone.</summary>
    public sealed class UndoCommand : ConsoleCommand{
        public UndoCommand() : base("undo", "Takes back the last setvoxel, fill, replace or clone.", null){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandWorld world = context.World;
            if (world == null) return CommandResult.Fail("There is no world.");
            VoxelUndo undo = context.Console?.Undo;
            if (undo == null || !undo.TryTake(out string label, out VoxelWrite[] before))
                return CommandResult.Fail("Nothing to undo.");
            int set = world.SetVoxels(before);
            int missed = before.Length - set;
            string rest = undo.Count == 0 ? "nothing more to undo" : $"{undo.Count} more";
            return missed == 0
                ? CommandResult.Ok($"Undid {label} ({VoxelEdits.Blocks(set)}; {rest}).")
                : CommandResult.Ok($"Undid {label} ({VoxelEdits.Blocks(set)}; {missed} not loaded, left as they are; {rest}).");
        }
    }
}
