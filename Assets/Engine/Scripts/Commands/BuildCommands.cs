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
            return CheckWorld(world, "box");
        }

        /// <summary>Null when the box lies inside the world and is loaded; else why not (<paramref name="what" /> names it).</summary>
        public string CheckWorld(ICommandWorld world, string what){
            if (Min.y < 0 || Max.y >= world.Height) return $"The {what} reaches outside the world (y 0 to {world.Height - 1}).";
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

    /// <summary>
    ///     fill [shape] ... voxel [hollow]: puts a voxel into every cell of a shape (at most
    ///     <see cref="CellBox.MaxCells" />). The box takes two corners (the word "box" may be left out); sphere and
    ///     dome a centre and a radius (the dome stands on its centre); cylinder, cone and pyramid the centre of their
    ///     base, a radius (the pyramid's half width) and a height, upwards, or downwards when it is negative. "hollow"
    ///     keeps only the cells that touch the outside: a shell one block thick, closed at the ends.
    /// </summary>
    public sealed class FillCommand : ConsoleCommand{
        public const string Box = "box", Sphere = "sphere", Dome = "dome", Cylinder = "cylinder", Cone = "cone",
            Pyramid = "pyramid", Hollow = "hollow";

        /// <summary>The largest radius and height of a shape.</summary>
        public const int MaxRadius = 64, MaxHeight = 256;

        /// <summary>The largest bounding box of a shape that is counted cell by cell (a full cylinder of the largest size).</summary>
        private const long MaxBounds = (2L * MaxRadius + 1) * (2L * MaxRadius + 1) * MaxHeight;

        public static readonly string[] Shapes = { Box, Sphere, Dome, Cylinder, Cone, Pyramid };

        private static readonly CommandParameter ShapeWord = new ChoiceParameter("shape", Shapes);

        private readonly CommandParameter[] _corners, _box, _round, _tall;

        public FillCommand() : base("fill", "Fills a box, sphere, dome, cylinder, cone or pyramid with a voxel; hollow leaves a shell.",
            null, BoxParameters(new VoxelParameter("voxel"), HollowWord())){
            _corners = new List<CommandParameter>(Parameters).ToArray();
            _box = Prepend(ShapeWord, _corners);
            _round = new[]{
                ShapeWord, new CoordinateParameter("x", 0, CoordinateKind.Block), new CoordinateParameter("y", 1, CoordinateKind.Block),
                new CoordinateParameter("z", 2, CoordinateKind.Block), new NumberParameter("radius", 1, MaxRadius, true),
                new VoxelParameter("voxel"), HollowWord()
            };
            _tall = new[]{
                _round[0], _round[1], _round[2], _round[3], _round[4], new NumberParameter("height", -MaxHeight, MaxHeight, true),
                _round[5], _round[6]
            };
        }

        public override string Usage => "fill <shape> ... <voxel> [hollow]";

        public override IReadOnlyList<string> Forms => new[]{
            UsageOf(Name, _corners), UsageOf(Name, _box).Replace("<shape>", "box"), UsageOf(Name, _round).Replace("<shape>", "sphere|dome"),
            UsageOf(Name, _tall).Replace("<shape>", "cylinder|cone|pyramid")
        };

        /// <summary>Before the shape is known (only the shape word), the usage of every form in one.</summary>
        public override string UsageFor(IReadOnlyList<CommandParameter> parameters){
            return parameters.Count == 1 ? Usage : base.UsageFor(parameters);
        }

        public override IReadOnlyList<CommandParameter> ParametersFor(IReadOnlyList<string> words){
            if (words.Count == 0) return new[]{ ShapeWord };
            string first = words[0];
            if (first.Length > 0 && (char.IsDigit(first[0]) || first[0] is '~' or '-' or '+')) return _corners;
            if (Is(first, Box)) return _box;
            if (Is(first, Sphere) || Is(first, Dome)) return _round;
            if (Is(first, Cylinder) || Is(first, Cone) || Is(first, Pyramid)) return _tall;
            return new[]{ ShapeWord };
        }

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
            bool named = arguments.Get<object>(0) is string;
            string shape = named ? arguments.Get<string>(0) : Box;
            int at = named ? 1 : 0;

            VoxelShape body;
            if (shape == Box){
                CellBox box = CellBox.From(arguments, at);
                body = VoxelShape.Box(box);
                at += 6;
            }
            else{
                Vector3Int centre = CellBox.Corner(arguments, at);
                int radius = arguments.Get<int>(at + 3);
                at += 4;
                int height = 0;
                if (shape is Cylinder or Cone or Pyramid){
                    height = arguments.Get<int>(at);
                    at++;
                    if (height == 0) return CommandResult.Fail("<height> must not be 0.");
                }

                body = shape switch{
                    Sphere => VoxelShape.Sphere(centre, radius),
                    Dome => VoxelShape.Dome(centre, radius),
                    Cylinder => VoxelShape.Cylinder(centre, radius, height),
                    Cone => VoxelShape.Cone(centre, radius, height),
                    _ => VoxelShape.Pyramid(centre, radius, height)
                };
            }

            ushort id = arguments.Get<ushort>(at);
            bool hollow = arguments.Has(at + 1);
            // a solid box is counted at once; other shapes are counted cell by cell inside a bounded box
            string problem = shape == Box && !hollow ? body.Bounds.Check(world)
                : body.Bounds.Cells > MaxBounds ? $"The {shape} is too big; at most {CellBox.MaxCells} blocks at once."
                : body.Bounds.CheckWorld(world, shape);
            if (problem != null) return CommandResult.Fail(problem);
            List<Vector3Int> cells = body.Cells(hollow, CellBox.MaxCells + 1);
            if (cells.Count > CellBox.MaxCells)
                return CommandResult.Fail($"The {(hollow ? Hollow + " " : "")}{shape} has more than {CellBox.MaxCells} blocks; at most {CellBox.MaxCells} at once.");

            List<VoxelWrite> writes = new(cells.Count);
            foreach (Vector3Int cell in cells) writes.Add(new VoxelWrite(cell, id));
            int set = VoxelEdits.Apply(context, "fill", writes);
            return CommandResult.Ok($"Filled {VoxelEdits.Blocks(set)} with {VoxelEdits.Name(world, id)} ({body.Describe(hollow)}).");
        }

        private static CommandParameter HollowWord(){
            return new ChoiceParameter(Hollow, new[]{ Hollow }, true);
        }

        private static bool Is(string word, string shape){
            return string.Equals(word, shape, System.StringComparison.OrdinalIgnoreCase);
        }

        private static CommandParameter[] Prepend(CommandParameter first, CommandParameter[] rest){
            CommandParameter[] all = new CommandParameter[rest.Length + 1];
            all[0] = first;
            rest.CopyTo(all, 1);
            return all;
        }
    }

    /// <summary>
    ///     A shape of voxel cells for <c>fill</c>: its bounding box and which cells of it are inside. Round shapes
    ///     take the cells whose centre lies within the radius plus half a block, so a radius of r spans 2r + 1 cells.
    /// </summary>
    internal sealed class VoxelShape{
        public readonly CellBox Bounds;
        private readonly System.Func<Vector3Int, bool> _inside;
        private readonly string _text;

        private VoxelShape(CellBox bounds, System.Func<Vector3Int, bool> inside, string text){
            Bounds = bounds;
            _inside = inside;
            _text = text;
        }

        public static VoxelShape Box(CellBox box){
            return new VoxelShape(box, _ => true, box.ToString());
        }

        public static VoxelShape Sphere(Vector3Int c, int r){
            return new VoxelShape(new CellBox(c - Vector3Int.one * r, c + Vector3Int.one * r),
                p => (p - c).sqrMagnitude <= r * r + r, $"sphere at {c.x} {c.y} {c.z}, radius {r}");
        }

        public static VoxelShape Dome(Vector3Int c, int r){
            return new VoxelShape(new CellBox(c - new Vector3Int(r, 0, r), c + Vector3Int.one * r),
                p => (p - c).sqrMagnitude <= r * r + r, $"dome at {c.x} {c.y} {c.z}, radius {r}");
        }

        public static VoxelShape Cylinder(Vector3Int c, int r, int h){
            return Upright(c, r, h, (dx, dz, _) => dx * dx + dz * dz <= r * r + r, "cylinder");
        }

        /// <summary>A round cone: the radius shrinks evenly from r at the base to about r / |h| at the top layer.</summary>
        public static VoxelShape Cone(Vector3Int c, int r, int h){
            int layers = System.Math.Abs(h);
            return Upright(c, r, h, (dx, dz, t) => {
                float rr = (float)r * (layers - t) / layers;
                return dx * dx + dz * dz <= rr * rr + rr;
            }, "cone");
        }

        /// <summary>A square pyramid: the half width shrinks evenly from r at the base, in whole steps.</summary>
        public static VoxelShape Pyramid(Vector3Int c, int r, int h){
            int layers = System.Math.Abs(h);
            return Upright(c, r, h, (dx, dz, t) => System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dz)) * layers <= r * (layers - t),
                "pyramid");
        }

        /// <summary>A shape of |h| layers from the base centre c, up or down; inside(dx, dz, layer) per layer.</summary>
        private static VoxelShape Upright(Vector3Int c, int r, int h, System.Func<int, int, int, bool> inside, string name){
            int top = c.y + (h > 0 ? h - 1 : h + 1);
            CellBox bounds = new(new Vector3Int(c.x - r, c.y, c.z - r), new Vector3Int(c.x + r, top, c.z + r));
            return new VoxelShape(bounds, p => inside(p.x - c.x, p.z - c.z, System.Math.Abs(p.y - c.y)),
                $"{name} at {c.x} {c.y} {c.z}, radius {r}, height {h}");
        }

        public bool Contains(Vector3Int p){
            return p.x >= Bounds.Min.x && p.y >= Bounds.Min.y && p.z >= Bounds.Min.z &&
                   p.x <= Bounds.Max.x && p.y <= Bounds.Max.y && p.z <= Bounds.Max.z && _inside(p);
        }

        /// <summary>
        ///     The cells inside, x fastest, then z, then y; hollow: only those with a face on a cell outside. Stops after
        ///     <paramref name="limit" /> cells.
        /// </summary>
        public List<Vector3Int> Cells(bool hollow, int limit){
            List<Vector3Int> cells = new();
            foreach (Vector3Int p in Bounds.CellsInOrder()){
                if (!Contains(p)) continue;
                if (hollow && Contains(p + Vector3Int.left) && Contains(p + Vector3Int.right) && Contains(p + Vector3Int.down) &&
                    Contains(p + Vector3Int.up) && Contains(p + Vector3Int.forward) && Contains(p + Vector3Int.back))
                    continue;
                cells.Add(p);
                if (cells.Count >= limit) break;
            }

            return cells;
        }

        public string Describe(bool hollow){
            return hollow ? $"hollow, {_text}" : _text;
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
            int missed = 0;
            foreach (VoxelWrite write in before)
                if (!world.IsLoaded(write.Position))
                    missed++;
            int set = world.SetVoxels(before);
            // the rest hold their old voxel already, e.g. a block mined by hand since, or a chunk built anew
            int same = before.Length - missed - set;
            string text = $"Undid {label} ({VoxelEdits.Blocks(set)}";
            if (missed > 0) text += $"; {missed} not loaded, left as they are";
            if (same > 0) text += $"; {same} already as before";
            text += undo.Count == 0 ? "; nothing more to undo)." : $"; {undo.Count} more).";
            return CommandResult.Ok(text);
        }
    }
}
