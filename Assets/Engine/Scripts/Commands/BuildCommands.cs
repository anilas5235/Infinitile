using System.Collections.Generic;
using Engine.Scripts.Utils;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     The voxel edits of commands that <c>undo</c> takes back, newest last: each step keeps, as column runs, the
    ///     voxels the cells held before. At most <see cref="MaxSteps" /> steps and <see cref="MaxRuns" /> runs in all
    ///     are kept (the newest step always). They outlive a world that is built again with its edits
    ///     (<see cref="CommandConsole.ForgetEdits" /> clears them when the edits go).
    /// </summary>
    public sealed class VoxelUndo{
        /// <summary>Steps kept; older ones are dropped.</summary>
        public const int MaxSteps = 16;

        /// <summary>Runs kept over all steps (four whole chunks of single cells); older steps are dropped.</summary>
        public const int MaxRuns = 4 * CellBox.MaxCells;

        private readonly List<(string label, IReadOnlyList<VoxelRun> before)> _steps = new();
        private long _runs;

        public int Count => _steps.Count;

        /// <summary>
        ///     Keeps a step: what the edited cells held before; an empty one is not kept. The list is kept as it is, so
        ///     the caller must not change it afterwards.
        /// </summary>
        public void Record(string label, IReadOnlyList<VoxelRun> before){
            if (before == null || before.Count == 0) return;
            _steps.Add((label, before));
            _runs += before.Count;
            while (_steps.Count > 1 && (_steps.Count > MaxSteps || _runs > MaxRuns)){
                _runs -= _steps[0].before.Count;
                _steps.RemoveAt(0);
            }
        }

        /// <summary>Takes the newest step off.</summary>
        public bool TryTake(out string label, out IReadOnlyList<VoxelRun> before){
            label = null;
            before = null;
            if (_steps.Count == 0) return false;
            (label, before) = _steps[^1];
            _steps.RemoveAt(_steps.Count - 1);
            _runs -= before.Count;
            return true;
        }

        public void Clear(){
            _steps.Clear();
            _runs = 0;
        }
    }

    /// <summary>A box of voxel cells between two corners, as the box commands take it.</summary>
    internal readonly struct CellBox{
        /// <summary>
        ///     The most cells a box command changes in one call: a whole chunk. An edit of more than
        ///     <see cref="VoxelEditTask.ImmediateCells" /> cells runs over several frames.
        /// </summary>
        public const int MaxCells = VoxelConstants.ChunkWidth * VoxelConstants.ChunkDepth * VoxelConstants.ChunkHeight;

        public readonly Vector3Int Min, Max;

        public CellBox(Vector3Int a, Vector3Int b){
            Min = Vector3Int.Min(a, b);
            Max = Vector3Int.Max(a, b);
        }

        public Vector3Int Size => Max - Min + Vector3Int.one;

        public long Cells => (long)Size.x * Size.y * Size.z;

        public bool Contains(Vector3Int cell){
            return cell.x >= Min.x && cell.y >= Min.y && cell.z >= Min.z && cell.x <= Max.x && cell.y <= Max.y && cell.z <= Max.z;
        }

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

        /// <summary>Columns of the box.</summary>
        public long Columns => (long)Size.x * Size.z;

        /// <summary>
        ///     The bottom cell of every column, z then x falling: inside a chunk the stored voxel order backwards, so
        ///     edits that go cell by cell join each cell to the run above it instead of splitting runs.
        /// </summary>
        public IEnumerable<Vector3Int> ColumnsInOrder(){
            for (int x = Max.x; x >= Min.x; x--)
            for (int z = Max.z; z >= Min.z; z--)
                yield return new Vector3Int(x, Min.y, z);
        }
    }

    /// <summary>Shared steps of the commands that edit voxels and can be undone.</summary>
    internal static class VoxelEdits{
        /// <summary>
        ///     Whether a cell still holds what a command wrote: the voxel, or the piece of its plant the column's length asks
        ///     for since.
        /// </summary>
        public static bool SamePlant(ICommandWorld world, ushort held, ushort written){
            return held == written || (world is ICommandPlants plants && plants.SamePlant(held, written));
        }

        /// <summary>Null when no edit is running; else why a new one has to wait.</summary>
        public static string Busy(CommandContext context){
            VoxelEditTask running = context.Console?.RunningEdit;
            return running == null ? null : $"The {running.Label} is still running ({running.Percent} %); wait until it is done.";
        }

        /// <summary>
        ///     Runs an edit: at once when it is small or there is no console to run it, else over the next frames, with a
        ///     line that says so (<paramref name="doing" />, e.g. "Filling 524288 blocks").
        /// </summary>
        public static CommandResult Run(CommandContext context, VoxelEditTask task, string doing){
            if (task.TryRunAtOnce()) return CommandResult.Ok(task.Result);
            if (context.Console == null){
                task.Step(double.PositiveInfinity);
                return CommandResult.Ok(task.Result);
            }

            context.Console.StartEdit(task);
            return CommandResult.Ok($"{doing} over the next frames …");
        }

        /// <summary>" 3 blocks not loaded, left as they are." when writes were skipped; else empty.</summary>
        public static string NotLoaded(VoxelEditTask task){
            return task.Missed > 0 ? $" {Blocks(task.Missed)} not loaded, left as they are." : "";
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
    ///     base, a radius (the pyramid's half width) and a height, upwards, or downwards when it is negative; chunk the
    ///     whole chunk column (every height) under the player, or the one holding block x z. "hollow" keeps only the
    ///     cells that touch the outside: a shell one block thick, closed at the ends (not for chunk).
    /// </summary>
    public sealed class FillCommand : ConsoleCommand{
        public const string Box = "box", Sphere = "sphere", Dome = "dome", Cylinder = "cylinder", Cone = "cone",
            Pyramid = "pyramid", Chunk = "chunk", Hollow = "hollow";

        /// <summary>The largest radius and height of a shape.</summary>
        public const int MaxRadius = 64, MaxHeight = 256;

        public static readonly string[] Shapes = { Box, Sphere, Dome, Cylinder, Cone, Pyramid, Chunk };

        private static readonly CommandParameter ShapeWord = new ChoiceParameter("shape", Shapes);

        private readonly CommandParameter[] _corners, _box, _round, _tall, _chunk, _chunkAt;

        public FillCommand() : base("fill",
            "Fills a box, sphere, dome, cylinder, cone, pyramid or whole chunk with a voxel; hollow leaves a shell.",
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
            _chunk = new[]{ ShapeWord, new VoxelParameter("voxel") };
            _chunkAt = new[]{ ShapeWord, _round[1], _round[3], _chunk[1] };
        }

        public override string Usage => "fill <shape> ... <voxel> [hollow]";

        public override IReadOnlyList<string> Forms => new[]{
            UsageOf(Name, _corners), UsageOf(Name, _box).Replace("<shape>", "box"), UsageOf(Name, _round).Replace("<shape>", "sphere|dome"),
            UsageOf(Name, _tall).Replace("<shape>", "cylinder|cone|pyramid"), "fill chunk [<x> <z>] <voxel>"
        };

        /// <summary>Before the shape is known (only the shape word), the usage of every form in one.</summary>
        public override string UsageFor(IReadOnlyList<CommandParameter> parameters){
            return parameters.Count == 1 ? Usage : base.UsageFor(parameters);
        }

        public override IReadOnlyList<CommandParameter> ParametersFor(IReadOnlyList<string> words){
            if (words.Count == 0) return new[]{ ShapeWord };
            string first = words[0];
            if (IsCoordinate(first)) return _corners;
            if (Is(first, Box)) return _box;
            if (Is(first, Sphere) || Is(first, Dome)) return _round;
            if (Is(first, Cylinder) || Is(first, Cone) || Is(first, Pyramid)) return _tall;
            if (Is(first, Chunk)) return words.Count > 1 && IsCoordinate(words[1]) ? _chunkAt : _chunk;
            return new[]{ ShapeWord };
        }

        /// <summary>A word that starts like a coordinate (a number or "~"), not like a voxel name.</summary>
        private static bool IsCoordinate(string word){
            return word.Length > 0 && (char.IsDigit(word[0]) || word[0] is '~' or '-' or '+');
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
            else if (shape == Chunk){
                Vector3Int cell = Vector3Int.FloorToInt(context.Origin);
                if (arguments.Get<object>(at) is not ushort){
                    cell = new Vector3Int(arguments.Get<int>(at), 0, arguments.Get<int>(at + 1));
                    at += 2;
                }

                body = VoxelShape.ChunkAt(cell, world.Height);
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
            string what = hollow ? $"{Hollow} {shape}" : shape;
            // a solid box is counted at once; other shapes column by column, each column one span of cells
            bool solidBox = shape is Box or Chunk && !hollow;
            string problem = VoxelEdits.Busy(context) ?? (solidBox ? body.Bounds.Check(world)
                : body.Bounds.Columns > CellBox.MaxCells ? $"The {what} has more than {CellBox.MaxCells} blocks; at most {CellBox.MaxCells} at once."
                : body.Bounds.CheckWorld(world, shape));
            if (problem != null) return CommandResult.Fail(problem);
            long count = solidBox ? body.Bounds.Cells : body.Count(hollow);
            if (count > CellBox.MaxCells) return CommandResult.Fail($"The {what} has {count} blocks; at most {CellBox.MaxCells} at once.");

            string name = VoxelEdits.Name(world, id), text = body.Describe(hollow);
            VoxelEditTask task = new(context, "fill", body.Runs(hollow, id), count, body.Bounds.Columns, true,
                t => $"Filled {VoxelEdits.Blocks(t.Set)} with {name} ({text}).{VoxelEdits.NotLoaded(t)}",
                (cell, held) => VoxelEdits.SamePlant(world, held, id) && body.Bounds.Contains(cell));
            return VoxelEdits.Run(context, task, $"Filling {VoxelEdits.Blocks((int)count)} with {name} ({text})");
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
    ///     The cells of every column form one span through the shape's anchor height (each shape is convex up and
    ///     down), so a column is found with a few looks and written as one run.
    /// </summary>
    internal sealed class VoxelShape{
        public readonly CellBox Bounds;

        /// <summary>Y of a cell that every column of the shape that is not empty holds.</summary>
        private readonly int _anchor;

        /// <summary>Which cells of the bounds are inside; null when all are.</summary>
        private readonly System.Func<Vector3Int, bool> _inside;

        private readonly string _text;

        private VoxelShape(CellBox bounds, int anchor, System.Func<Vector3Int, bool> inside, string text){
            Bounds = bounds;
            _anchor = anchor;
            _inside = inside;
            _text = text;
        }

        public static VoxelShape Box(CellBox box){
            return new VoxelShape(box, box.Min.y, null, box.ToString());
        }

        /// <summary>The whole chunk column holding <paramref name="cell" />, from y 0 to <paramref name="height" /> - 1.</summary>
        public static VoxelShape ChunkAt(Vector3Int cell, int height){
            int2 chunk = VoxelUtils.GetChunkCoords(cell);
            Vector3Int min = new(chunk.x * VoxelConstants.ChunkWidth, 0, chunk.y * VoxelConstants.ChunkDepth);
            CellBox box = new(min, min + new Vector3Int(VoxelConstants.ChunkWidth - 1, height - 1, VoxelConstants.ChunkDepth - 1));
            return new VoxelShape(box, 0, null, $"chunk {chunk.x} {chunk.y}, {box}");
        }

        public static VoxelShape Sphere(Vector3Int c, int r){
            return new VoxelShape(new CellBox(c - Vector3Int.one * r, c + Vector3Int.one * r), c.y,
                p => (p - c).sqrMagnitude <= r * r + r, $"sphere at {c.x} {c.y} {c.z}, radius {r}");
        }

        public static VoxelShape Dome(Vector3Int c, int r){
            return new VoxelShape(new CellBox(c - new Vector3Int(r, 0, r), c + Vector3Int.one * r), c.y,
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

        /// <summary>
        ///     A shape of |h| layers from the base centre c, up or down; inside(dx, dz, layer) per layer, never wider
        ///     than the layer below it.
        /// </summary>
        private static VoxelShape Upright(Vector3Int c, int r, int h, System.Func<int, int, int, bool> inside, string name){
            int top = c.y + (h > 0 ? h - 1 : h + 1);
            CellBox bounds = new(new Vector3Int(c.x - r, c.y, c.z - r), new Vector3Int(c.x + r, top, c.z + r));
            return new VoxelShape(bounds, c.y, p => inside(p.x - c.x, p.z - c.z, System.Math.Abs(p.y - c.y)),
                $"{name} at {c.x} {c.y} {c.z}, radius {r}, height {h}");
        }

        public bool Contains(Vector3Int p){
            return p.x >= Bounds.Min.x && p.y >= Bounds.Min.y && p.z >= Bounds.Min.z &&
                   p.x <= Bounds.Max.x && p.y <= Bounds.Max.y && p.z <= Bounds.Max.z && (_inside == null || _inside(p));
        }

        /// <summary>The cells of column x z that are inside, <paramref name="lo" /> to <paramref name="hi" />; false when none are.</summary>
        public bool Span(int x, int z, out int lo, out int hi){
            lo = Bounds.Min.y;
            hi = Bounds.Max.y;
            if (x < Bounds.Min.x || x > Bounds.Max.x || z < Bounds.Min.z || z > Bounds.Max.z) return false;
            if (_inside == null) return true;
            if (!_inside(new Vector3Int(x, _anchor, z))) return false;
            int a = _anchor, b = Bounds.Max.y;
            while (a < b){
                int m = (a + b + 1) >> 1;
                if (_inside(new Vector3Int(x, m, z))) a = m;
                else b = m - 1;
            }

            hi = a;
            a = Bounds.Min.y;
            b = _anchor;
            while (a < b){
                int m = (a + b) >> 1;
                if (_inside(new Vector3Int(x, m, z))) b = m;
                else a = m + 1;
            }

            lo = b;
            return true;
        }

        /// <summary>
        ///     The runs of column x z, at most two, the upper first: its span, or when hollow the cells of it with a face
        ///     on a cell outside (the span less the cells whose four side neighbours and the cells above and below are
        ///     inside). Returns how many.
        /// </summary>
        public int ColumnRuns(int x, int z, bool hollow, out int lo1, out int hi1, out int lo2, out int hi2){
            lo2 = hi2 = 0;
            if (!Span(x, z, out lo1, out hi1)) return 0;
            if (!hollow || hi1 - lo1 < 2) return 1;
            int a = lo1 + 1, b = hi1 - 1;
            Narrow(x - 1, z, ref a, ref b);
            Narrow(x + 1, z, ref a, ref b);
            Narrow(x, z - 1, ref a, ref b);
            Narrow(x, z + 1, ref a, ref b);
            if (a > b) return 1;
            lo2 = lo1;
            hi2 = a - 1;
            lo1 = b + 1;
            return 2;
        }

        /// <summary>Narrows a..b to the cells the column x z holds too.</summary>
        private void Narrow(int x, int z, ref int a, ref int b){
            if (a > b) return;
            if (!Span(x, z, out int lo, out int hi)){
                b = a - 1;
                return;
            }

            a = System.Math.Max(a, lo);
            b = System.Math.Min(b, hi);
        }

        /// <summary>The cells inside; hollow: only those with a face on a cell outside.</summary>
        public long Count(bool hollow){
            long count = 0;
            for (int x = Bounds.Min.x; x <= Bounds.Max.x; x++)
            for (int z = Bounds.Min.z; z <= Bounds.Max.z; z++){
                int runs = ColumnRuns(x, z, hollow, out int lo1, out int hi1, out int lo2, out int hi2);
                if (runs > 0) count += hi1 - lo1 + 1;
                if (runs > 1) count += hi2 - lo2 + 1;
            }

            return count;
        }

        /// <summary>
        ///     The runs of <paramref name="id" /> that fill the cells of <see cref="Count" />, column by column in the order
        ///     of <see cref="CellBox.ColumnsInOrder" />, with a null after every column.
        /// </summary>
        public IEnumerable<VoxelRun?> Runs(bool hollow, ushort id){
            for (int x = Bounds.Max.x; x >= Bounds.Min.x; x--)
            for (int z = Bounds.Max.z; z >= Bounds.Min.z; z--){
                int runs = ColumnRuns(x, z, hollow, out int lo1, out int hi1, out int lo2, out int hi2);
                if (runs > 0) yield return new VoxelRun(new Vector3Int(x, lo1, z), hi1 - lo1 + 1, id);
                if (runs > 1) yield return new VoxelRun(new Vector3Int(x, lo2, z), hi2 - lo2 + 1, id);
                yield return null;
            }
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
            string problem = VoxelEdits.Busy(context) ?? box.Check(world);
            if (problem != null) return CommandResult.Fail(problem);
            ushort from = arguments.Get<ushort>(6), to = arguments.Get<ushort>(7);
            string fromName = VoxelEdits.Name(world, from), toName = VoxelEdits.Name(world, to);
            VoxelEditTask task = new(context, "replace", Steps(world, box, from, to), box.Cells, box.Columns, true,
                t => $"Replaced {VoxelEdits.Blocks(t.Set)} of {fromName} with {toName} ({box}).{VoxelEdits.NotLoaded(t)}",
                (cell, held) => VoxelEdits.SamePlant(world, held, to) && box.Contains(cell));
            return VoxelEdits.Run(context, task, $"Replacing {fromName} with {toName} in {VoxelEdits.Blocks((int)box.Cells)} ({box})");
        }

        /// <summary>Per column, read when its turn comes, a run of <paramref name="to" /> for every run of <paramref name="from" />.</summary>
        private static IEnumerable<VoxelRun?> Steps(ICommandWorld world, CellBox box, ushort from, ushort to){
            List<VoxelRun> column = new();
            foreach (Vector3Int bottom in box.ColumnsInOrder()){
                column.Clear();
                if (world.ReadColumn(bottom, box.Size.y, column))
                    for (int i = column.Count - 1; i >= 0; i--)
                        if (column[i].Id == from)
                            yield return new VoxelRun(column[i].Bottom, column[i].Height, to);
                yield return null;
            }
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
            string problem = VoxelEdits.Busy(context) ?? source.Check(world);
            if (problem != null) return CommandResult.Fail(problem);
            Vector3Int offset = CellBox.Corner(arguments, 6) - source.Min;
            CellBox target = new(source.Min + offset, source.Max + offset);
            problem = target.Check(world);
            if (problem != null) return CommandResult.Fail(problem);

            string to = $"{target.Min.x} {target.Min.y} {target.Min.z}";
            VoxelEditTask task = new(context, "clone", Steps(world, source, offset), source.Cells, 2 * source.Columns, true,
                t => $"Cloned {source} to {to} ({VoxelEdits.Blocks(t.Set)} changed).{VoxelEdits.NotLoaded(t)}",
                (cell, _) => target.Contains(cell));
            return VoxelEdits.Run(context, task, $"Cloning {VoxelEdits.Blocks((int)source.Cells)} ({source}) to {to}");
        }

        /// <summary>
        ///     The source read column by column, then its runs written at the target, a column at a time: the whole
        ///     source is read first, so an overlapping target does not copy cells it already changed.
        /// </summary>
        private static IEnumerable<VoxelRun?> Steps(ICommandWorld world, CellBox source, Vector3Int offset){
            List<VoxelRun> runs = new(), column = new();
            foreach (Vector3Int bottom in source.ColumnsInOrder()){
                column.Clear();
                if (world.ReadColumn(bottom, source.Size.y, column))
                    for (int i = column.Count - 1; i >= 0; i--)
                        runs.Add(new VoxelRun(column[i].Bottom + offset, column[i].Height, column[i].Id));
                yield return null;
            }

            for (int i = 0; i < runs.Count; i++){
                yield return runs[i];
                bool last = i + 1 == runs.Count || runs[i + 1].Bottom.x != runs[i].Bottom.x || runs[i + 1].Bottom.z != runs[i].Bottom.z;
                if (last) yield return null;
            }
        }
    }

    /// <summary>
    ///     undo: takes back the newest voxel edit of setvoxel, fill, replace or clone. What of it is not loaded stays the newest
    ///     step, as edits stay when the player walks away: undo again near them takes them back.
    /// </summary>
    public sealed class UndoCommand : ConsoleCommand{
        public UndoCommand() : base("undo", "Takes back the last setvoxel, fill, replace or clone.", null){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandWorld world = context.World;
            if (world == null) return CommandResult.Fail("There is no world.");
            string busy = VoxelEdits.Busy(context);
            if (busy != null) return CommandResult.Fail(busy);
            VoxelUndo undo = context.Console?.Undo;
            if (undo == null || !undo.TryTake(out string label, out IReadOnlyList<VoxelRun> before))
                return CommandResult.Fail("Nothing to undo.");
            long cells = 0;
            foreach (VoxelRun run in before) cells += run.Height;
            StepBack back = new(world, before);
            VoxelEditTask task = new(context, "undo", back.Runs(), cells, before.Count, false, t => {
                // the rest hold their old voxel already, e.g. a block mined by hand since
                int same = t.Writes - t.Set;
                string text = $"Undid {label} ({VoxelEdits.Blocks(t.Set)}";
                if (same > 0) text += $"; {same} already as before";
                if (back.LeftCells > 0) return $"{text}). Not loaded: {VoxelEdits.Blocks(back.LeftCells)}; undo again near them takes them back.";
                return text + (undo.Count == 0 ? "; nothing more to undo)." : $"; {undo.Count} more).");
            }, ended: () => undo.Record(label, back.Left()));
            return VoxelEdits.Run(context, task, $"Undoing {label} ({VoxelEdits.Blocks((int)cells)})");
        }

        /// <summary>A step on its way back, and what is left of it: runs that were not loaded, or not reached when it was stopped.</summary>
        private sealed class StepBack{
            private readonly ICommandWorld _world;
            private readonly IReadOnlyList<VoxelRun> _before;
            private readonly List<VoxelRun> _missed = new(); // in the order they were tried: the newest first
            private readonly HashSet<int2> _missedChunks = new();
            private int _next;

            internal StepBack(ICommandWorld world, IReadOnlyList<VoxelRun> before){
                _world = world;
                _before = before;
                _next = before.Count - 1;
            }

            /// <summary>Blocks that were not loaded.</summary>
            internal int LeftCells{ get; private set; }

            /// <summary>
            ///     The runs in the reverse order of the edit, each a step of its own for the progress. A chunk that was missed once
            ///     is left out to the end: a cell can be in the step twice, and its oldest voxel has to be written last.
            /// </summary>
            internal IEnumerable<VoxelRun?> Runs(){
                while (_next >= 0){
                    VoxelRun run = _before[_next--];
                    int2 chunk = VoxelUtils.GetChunkCoords(run.Bottom);
                    if (_missedChunks.Contains(chunk) || !_world.IsLoaded(run.Bottom)){
                        _missedChunks.Add(chunk);
                        _missed.Add(run);
                        LeftCells += run.Height;
                    }
                    else yield return run;

                    yield return null;
                }
            }

            /// <summary>What was not taken back, in the order of the edit.</summary>
            internal IReadOnlyList<VoxelRun> Left(){
                List<VoxelRun> left = new(_next + 1 + _missed.Count);
                for (int i = 0; i <= _next; i++) left.Add(_before[i]);
                for (int i = _missed.Count - 1; i >= 0; i--) left.Add(_missed[i]);
                return left;
            }
        }
    }
}
