using System;
using System.Collections.Generic;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.World{
    /// <summary>
    ///     Works out everything one edit changes: the voxel itself, the plants that lose their hold and break off, and the
    ///     pieces of the stacked plants it touches. It reads the world through the reader it is given and writes nothing:
    ///     the caller hands <see cref="Writes" /> to the world. Used by the player's breaking and placing and by the
    ///     console; the generator does not use it. What is still floating without having lost anything (an old edit) stays
    ///     until an edit next to it takes its hold away. A cell that is not loaded counts as a hold.
    /// </summary>
    public sealed class PlantEdit{
        /// <summary>The voxel in a cell; false when it is not loaded or outside the world.</summary>
        public delegate bool CellReader(int3 cell, out ushort id);

        /// <summary>Appends the runs of a column from a cell upwards; false when it is not loaded (see <c>VoxelWorld.ReadColumn</c>).</summary>
        public delegate bool ColumnReader(int3 bottom, int height, List<(int3 bottom, int height, ushort id)> into);

        private static readonly int3[] Sides = {
            new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1)
        };

        private static readonly int3[] Around = {
            new(0, 1, 0), new(0, -1, 0), new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1)
        };

        /// <summary>The most voxels of one connected group (a cactus) looked at for its hold.</summary>
        public const int MaxGroup = 256;

        private readonly Queue<(int3 cell, ushort old)> _changed = new();
        private readonly List<int3> _group = new();
        private readonly HashSet<int3> _inGroup = new();
        private readonly List<(int3 bottom, int height, ushort id)> _column = new();
        private readonly Dictionary<int3, ushort> _planned = new();
        private readonly List<int3> _order = new(), _touched = new();
        private readonly VoxelPlantTable _plants;
        private readonly CellReader _read;
        private readonly ColumnReader _readColumn;
        private readonly VoxelRegistry _registry;
        private readonly HashSet<int3> _refitted = new();
        private readonly Func<int3, ushort> _solidAt;
        private readonly List<(int3 position, ushort id)> _writes = new();

        public PlantEdit(VoxelRegistry registry, CellReader read, ColumnReader readColumn = null){
            _registry = registry;
            _plants = registry.Plants;
            _read = read;
            _readColumn = readColumn;
            _solidAt = cell => Read(cell, out ushort id) && _registry.TargetOf(id).Collision ? id : (ushort)0;
        }

        /// <summary>Cells a bulk edit wrote on purpose (cell, voxel): they stay even without a hold. Null for none.</summary>
        public Func<int3, ushort, bool> Keep{ get; set; }

        /// <summary>
        ///     The changes in the order they were made, one per cell, without cells that end up as they were. Valid until the
        ///     next <see cref="Clear" />.
        /// </summary>
        public IReadOnlyList<(int3 position, ushort id)> Writes{
            get{
                _writes.Clear();
                foreach (int3 cell in _order)
                    if (_read(cell, out ushort current) && current != _planned[cell])
                        _writes.Add((cell, _planned[cell]));
                return _writes;
            }
        }

        /// <summary>Forgets the changes, for the next edit.</summary>
        public void Clear(){
            _changed.Clear();
            _planned.Clear();
            _order.Clear();
            _touched.Clear();
            _refitted.Clear();
            _writes.Clear();
        }

        // ── Edits ────────────────────────────────────────────────────────────

        /// <summary>Breaks the voxel in a cell: what the break leaves there, and everything that held on to it.</summary>
        public void Break(int3 cell){
            if (!Read(cell, out ushort id)) return;
            Write(cell, VoxelPlacement.AfterBreak(_registry, id));
            Settle();
        }

        /// <summary>
        ///     Places a voxel for a click, as <see cref="VoxelPlacement" /> turns it. A plant goes only where something holds
        ///     it: of the ways it can be turned the one for the click comes first, then the others. A click with a stacked
        ///     plant (or a vine) on a plant of its kind adds a piece at the free end instead; one with a plant of several
        ///     sizes turns it into the next larger one.
        /// </summary>
        /// <param name="voxel">The voxel to place, a base id or any piece or size of a plant.</param>
        /// <param name="clicked">The clicked voxel.</param>
        /// <param name="clickedCell">Its cell.</param>
        /// <param name="normal">Normal of the clicked face.</param>
        /// <param name="point">The clicked point in world space.</param>
        /// <param name="look">The player's view direction.</param>
        /// <param name="mayGrow">False: a click on a plant of its kind does nothing (a held button after its first piece).</param>
        /// <param name="placed">The cell the voxel goes into.</param>
        /// <returns>False, planning nothing, when it cannot go there.</returns>
        public bool Place(ushort voxel, ushort clicked, int3 clickedCell, int3 normal, float3 point, float3 look,
            bool mayGrow, out int3 placed){
            placed = clickedCell;
            ushort entry = _plants.EntryOf(voxel);
            if (_plants.EntryOf(clicked) == entry){
                if (Grows(entry)) return mayGrow && Grow(clicked, ref placed);
                if (_plants.HasSizes(entry)) return mayGrow && NextSize(clicked, clickedCell);
                if (_plants.HoldsTogether(entry) && !mayGrow) return false;
            }

            // A held button sets slab beside slab and never closes the ones it has just set
            if (!mayGrow && VoxelPlacement.Closes(_registry, entry, clicked, normal)) return false;
            ushort id = VoxelPlacement.Resolve(_registry, entry, normal, point, look, clicked);
            placed = VoxelPlacement.PlaceCell(_registry, id, clicked, clickedCell, normal);
            if (!Read(placed, out ushort current) || !VoxelPlacement.CanReplace(_registry, id, current)) return false;
            // The same for a half beside the clicked block, which also keeps its closed side
            if (!placed.Equals(clickedCell) && VoxelPlacement.Doubles(_registry, id, current) &&
                (!mayGrow || !VoxelPlacement.ClosesFromBeside(_registry, current, normal))) return false;
            if (_plants.SupportOf(id) != VoxelSupport.None && !Hold(entry, placed, id, normal, look, out id)) return false;
            return Put(placed, id, current);
        }

        /// <summary>
        ///     The cell on the liquid surface the player looks at, for a voxel that floats: the open cell above the liquid
        ///     where the view meets its drawn surface, up to <paramref name="reach" />; false when a voxel with collision is in
        ///     the way. The view passes plants, and over a lily pad to the water behind it.
        /// </summary>
        public bool TryFindSurface(ushort voxel, float3 eye, float3 look, float reach, out int3 cell){
            const float step = 0.02f;
            cell = default;
            ushort liquid = _plants.FloatsOn(voxel);
            if (liquid == 0) return false;
            if (VoxelRaycast.Cast(eye, look, reach, _solidAt, _registry.TargetShapes, out VoxelHit wall)) reach = wall.Distance;
            float3 dir = math.normalizesafe(look);
            int3 last = new(int.MinValue);
            bool top = false, open = false;
            for (float t = 0f; t <= reach; t += step){
                float3 point = eye + dir * t;
                int3 at = (int3)math.floor(point);
                if (!at.Equals(last)){
                    last = at;
                    if (!Read(at, out ushort id)) return false;
                    if (VoxelPlacement.LiquidIn(_registry, id) != liquid){
                        top = false;
                        continue;
                    }

                    cell = at + new int3(0, 1, 0);
                    // Seen from inside the liquid there is no surface to put it on
                    if (t == 0f || !Read(cell, out ushort above) || VoxelPlacement.LiquidIn(_registry, above) != 0) return false;
                    top = true;
                    open = IsOpen(above);
                }

                // The surface is drawn a little below the top of its cell: until there the view may still leave a cell
                // that holds a pad for the open water next to it
                if (top && point.y <= cell.y - VoxelRenderConstants.LiquidSurfaceDrop) return open;
            }

            return false;
        }

        /// <summary>
        ///     Places a voxel into a cell without a click (a console command): a plant is turned so that something holds it.
        ///     A voxel that is no plant is written as it is.
        /// </summary>
        /// <returns>False, planning nothing, when nothing holds it there or it needs its liquid.</returns>
        public bool PlaceAt(ushort voxel, int3 cell){
            if (!Read(cell, out ushort current)) return false;
            if (_plants.SupportOf(voxel) == VoxelSupport.None){
                Write(cell, voxel);
                Settle();
                return true;
            }

            return Hold(_plants.IsStacked(voxel) ? _plants.EntryOf(voxel) : voxel, cell, voxel, int3.zero, float3.zero, out ushort id) && Put(cell, id, current);
        }

        /// <summary>
        ///     Plans what follows from a part of a bulk edit that is already written: the runs of
        ///     <paramref name="before" /> (cells of the edit with the voxel they held) from <paramref name="first" /> on that
        ///     lie on top of each other in one column. Needs the column reader.
        /// </summary>
        /// <returns>The number of runs taken, at least 1.</returns>
        public int Follow(IReadOnlyList<(int3 bottom, int height, ushort id)> before, int first){
            (int3 bottom, int height, ushort _) = before[first];
            int low = bottom.y, high = bottom.y + height - 1, end = first;
            bool held = false;
            for (; end < before.Count; end++){
                (int3 b, int h, ushort id) = before[end];
                int top = b.y + h - 1;
                if (end > first){
                    if (b.x != bottom.x || b.z != bottom.z || (b.y != high + 1 && top != low - 1)) break;
                    low = math.min(low, b.y);
                    high = math.max(high, top);
                }

                held |= _plants.HolderOf(id) != VoxelHolder.None;
                if (_plants.SupportOf(id) == VoxelSupport.None) continue;
                for (int y = b.y; y <= top; y++) _changed.Enqueue((new int3(b.x, y, b.z), id));
            }

            int3 foot = new(bottom.x, low, bottom.z);
            Check(foot - new int3(0, 1, 0), foot, 0);
            Check(new int3(bottom.x, high + 1, bottom.z), new int3(bottom.x, high, bottom.z), 0);
            // Only blocks hold something at their sides
            if (held)
                foreach (int3 side in Sides)
                    foreach ((int3 b, int h) in PlantRuns(foot + side, high - low + 1, false))
                        for (int y = 0; y < h; y++)
                            Check(b + new int3(0, y, 0), b - side + new int3(0, y, 0), 0);
            // The written stacked plants get their pieces
            foreach ((int3 b, int _) in PlantRuns(foot, high - low + 1, true)) _touched.Add(b);
            Settle();
            return end - first;
        }

        /// <summary>The runs of plants (or only of stacked ones) in a column.</summary>
        private List<(int3 bottom, int height)> PlantRuns(int3 bottom, int height, bool stacked){
            List<(int3 bottom, int height)> runs = new();
            _column.Clear();
            if (!_readColumn(bottom, height, _column)) return runs;
            foreach ((int3 b, int h, ushort id) in _column)
                if (stacked ? _plants.IsStacked(id) : _plants.SupportOf(id) != VoxelSupport.None)
                    runs.Add((b, h));
            return runs;
        }

        // ── Placing ──────────────────────────────────────────────────────────

        /// <summary>A click on it with the same voxel adds one at its free end.</summary>
        private bool Grows(ushort id){
            return _plants.IsStacked(id) || _plants.HangsOnItself(id);
        }

        /// <summary>Adds a piece at the free end of the plant in <paramref name="cell" />, into air or its liquid.</summary>
        private bool Grow(ushort clicked, ref int3 cell){
            int3 step = Stem(clicked);
            while (Read(cell + step, out ushort next) && Continues(clicked, next)) cell += step;
            cell += step;
            if (!Read(cell, out ushort current) || !IsOpen(current)) return false;
            ushort id = _plants.IsStacked(clicked) ? Piece(clicked, 0, 1) : clicked;
            return Put(cell, _registry.DryOf(id), current);
        }

        /// <summary>Turns the plant in <paramref name="cell" /> into its next larger size, where that fits.</summary>
        private bool NextSize(ushort clicked, int3 cell){
            ushort next = _plants.NextSize(clicked);
            if (next == 0) return false;
            next = _registry.VariantOf(next, _registry.OrientationOf(clicked));
            // A size taller than its cell needs the one above: free, and in the water for a plant in it
            if (_registry.TargetOf(next).Max.y > 1f + 1e-3f &&
                (!Read(cell + new int3(0, 1, 0), out ushort above) || !IsOpen(above) ||
                 VoxelPlacement.LiquidIn(_registry, above) != VoxelPlacement.LiquidIn(_registry, clicked))) return false;
            return Put(cell, next, clicked);
        }

        /// <summary>The way a stacked plant or a vine grows, away from its hold.</summary>
        private int3 Stem(ushort id){
            return _plants.IsStacked(id) ? -_plants.ToHolder(id) : new int3(0, -1, 0);
        }

        private bool Continues(ushort id, ushort next){
            return _plants.IsStacked(id) ? _plants.SameStack(id, next) : _registry.DryOf(id) == _registry.DryOf(next);
        }

        /// <summary>
        ///     The way to turn a plant so that something holds it in <paramref name="cell" />: <paramref name="first" /> when
        ///     it is held, for a wall the clicked face before that, then the other ways, those that face the player first.
        /// </summary>
        private bool Hold(ushort entry, int3 cell, ushort first, int3 normal, float3 look, out ushort held){
            ushort baseId = _plants.IsStacked(entry) ? _plants.PieceAt(entry, 0, 1) : _registry.BaseOf(entry);
            held = 0;
            if (!_registry.TryGet(baseId, out Voxel voxel)) return false;
            byte turn = _registry.OrientationOf(first);
            bool wall = _plants.SupportOf(first) == VoxelSupport.Wall;
            float best = float.MinValue;
            int count = VoxelOrientation.Count(voxel.facing, voxel.topBottom);
            for (int i = 0; i < count; i++){
                byte orientation = VoxelOrientation.AtIndex(voxel.facing, voxel.topBottom, i);
                // A wall plant keeps the half that was clicked; it is the same plant on the same wall
                if (wall && (orientation & VoxelOrientation.UpsideDown) != (turn & VoxelOrientation.UpsideDown)) continue;
                ushort id = _registry.VariantOf(baseId, orientation);
                float score = Score(id, orientation == turn, wall, normal, look);
                if (score <= best || !IsHeld(id, cell)) continue;
                best = score;
                held = id;
            }

            return held != 0;
        }

        private float Score(ushort id, bool first, bool wall, int3 normal, float3 look){
            int3 front = -_plants.ToHolder(id);
            if (wall && math.any(normal != 0) && front.Equals(normal)) return 4f;
            return (first ? 2f : 0f) + (wall ? -math.dot(look, front) : 0f);
        }

        /// <summary>Writes the voxel in the form the cell's content asks for and follows it up.</summary>
        private bool Put(int3 cell, ushort id, ushort current){
            ushort liquid = VoxelPlacement.LiquidIn(_registry, current);
            id = VoxelPlacement.InCell(_registry, id, current);
            if (id == 0) return false;
            // A plant that does not stand in the liquid would leave a hole in it
            if (liquid != 0 && _plants.SupportOf(id) != VoxelSupport.None && VoxelPlacement.LiquidIn(_registry, id) != liquid) return false;
            if (liquid == 0 && IsTooTall(cell, id)) return false;
            Write(cell, id);
            Settle();
            return true;
        }

        /// <summary>Whether a piece in a cell without a liquid would be one too many of them (<see cref="VoxelPlant.maxDry" />).</summary>
        private bool IsTooTall(int3 cell, ushort id){
            int max = _plants.MaxDry(id), dry = 1;
            if (max == 0) return false;
            int3 back = _plants.ToHolder(id);
            for (int3 at = cell + back; dry <= max && Read(at, out ushort next) && _plants.SameStack(id, next); at += back){
                if (VoxelPlacement.LiquidIn(_registry, next) != 0) break;
                dry++;
            }

            return dry > max;
        }

        /// <summary>Air or a liquid.</summary>
        private bool IsOpen(ushort id){
            NativeArray<Voxel.VoxelDef> defs = _registry.GetVoxelGenData().VoxelRenderDefs;
            return id < defs.Length && (defs[id].IsAir || defs[id].Liquid);
        }

        // ── What follows ─────────────────────────────────────────────────────

        private bool Read(int3 cell, out ushort id){
            return _planned.TryGetValue(cell, out id) || _read(cell, out id);
        }

        private void Write(int3 cell, ushort id){
            if (!Read(cell, out ushort old) || old == id) return;
            Plan(cell, id);
            _changed.Enqueue((cell, old));
        }

        private void Plan(int3 cell, ushort id){
            if (!_planned.ContainsKey(cell)) _order.Add(cell);
            _planned[cell] = id;
        }

        /// <summary>Follows every change up until nothing breaks off any more, then gives the stacked plants their pieces.</summary>
        private void Settle(){
            while (_changed.Count > 0){
                (int3 cell, ushort old) = _changed.Dequeue();
                if (!Read(cell, out ushort now)) continue;
                if (_plants.IsStacked(old) && !_plants.SameStack(old, now)){
                    // Behind the break nothing holds any more, whatever stands in the gap now
                    int3 grow = Stem(old);
                    if (Read(cell + grow, out ushort far) && _plants.SameStack(old, far)) BreakOff(cell + grow, far);
                    _touched.Add(cell - grow);
                }

                if (_plants.IsStacked(now)) _touched.Add(cell);
                Check(cell + new int3(0, 1, 0), cell, old);
                Check(cell - new int3(0, 1, 0), cell, old);
                foreach (int3 side in Sides) Check(cell + side, cell, old);
            }

            _refitted.Clear();
            foreach (int3 cell in _touched) Refit(cell);
            _touched.Clear();
        }

        /// <summary>
        ///     Breaks the plant in a cell off when the change beside it took its hold. A change of any other cell leaves it
        ///     alone: the generator sets plants where the player cannot (reeds on shallow water, a cactus on the grass at a
        ///     desert's border), and those stay until their own hold goes.
        /// </summary>
        /// <param name="cell">The plant's cell.</param>
        /// <param name="changed">The changed cell next to it.</param>
        /// <param name="old">What was in there; 0 when it was no plant.</param>
        private void Check(int3 cell, int3 changed, ushort old){
            if (!Read(cell, out ushort id) || _plants.SupportOf(id) == VoxelSupport.None) return;
            int3 hold = cell + _plants.ToHolder(id);
            bool held = true;
            _group.Clear();
            if (hold.Equals(changed)) held = IsHeld(id, cell);
            else if (old != 0 && _registry.DryOf(old) == _registry.DryOf(id)){
                // It may have been held by the one that went, unless a block holds it, also where only the generator sets it
                if (_plants.HoldsTogether(id)) held = GroupIsHeld(id, cell, false);
                else if (_plants.HangsOnItself(id) && changed.Equals(cell + new int3(0, 1, 0)))
                    held = IsHeld(id, cell) || !Read(hold, out ushort holder) || _plants.HolderOf(holder) != VoxelHolder.None;
            }

            if (held) return;
            // Nothing holds any of the group that was looked at, so it breaks off as a whole: looking again for each cell that
            // goes would cost the square of its size. A kept cell can stop the break halfway, so there it goes cell by cell.
            if (Keep == null && _group.Count > 1)
                foreach (int3 member in _group) BreakOff(member, id);
            else BreakOff(cell, id);
        }

        private void BreakOff(int3 cell, ushort id){
            if (Keep == null || !Keep(cell, id)) Write(cell, VoxelPlacement.AfterBreak(_registry, id));
        }

        /// <summary>Whether something holds the plant <paramref name="id" /> in <paramref name="cell" /> as the player may place it.</summary>
        public bool IsHeld(ushort id, int3 cell){
            if (!Read(cell + _plants.ToHolder(id), out ushort holder)) return true;
            if (_plants.SupportOf(id) == VoxelSupport.Liquid){
                ushort liquid = _plants.FloatsOn(id);
                return liquid != 0 && VoxelPlacement.LiquidIn(_registry, holder) == liquid;
            }

            if ((_plants.HoldsOn(id) & _plants.HolderOf(holder)) != 0 || _plants.SameStack(id, holder)) return true;
            if (_plants.HoldsTogether(id)) return GroupIsHeld(id, cell, true);
            return _plants.HangsOnItself(id) &&
                   (!Read(cell + new int3(0, 1, 0), out ushort above) || _registry.DryOf(above) == _registry.DryOf(id));
        }

        /// <summary>
        ///     Whether any of the voxels <paramref name="id" /> connected to <paramref name="cell" /> stands on one of its
        ///     grounds or on soil, where the generator sets some at a biome's border; a group larger than
        ///     <see cref="MaxGroup" /> counts as held. With <paramref name="ownGround" /> soil under the cell itself is not
        ///     enough.
        /// </summary>
        private bool GroupIsHeld(ushort id, int3 cell, bool ownGround){
            VoxelHolder own = _plants.HoldsOn(id), any = own | VoxelHolder.Soil;
            _group.Clear();
            _inGroup.Clear();
            _group.Add(cell);
            _inGroup.Add(cell);
            for (int i = 0; i < _group.Count; i++){
                if (i >= MaxGroup) return true;
                if (!Read(_group[i] + _plants.ToHolder(id), out ushort ground)) return true;
                if (((i == 0 && ownGround ? own : any) & _plants.HolderOf(ground)) != VoxelHolder.None) return true;
                foreach (int3 step in Around){
                    int3 next = _group[i] + step;
                    if (!Read(next, out ushort voxel)) return true;
                    if (voxel == id && _inGroup.Add(next)) _group.Add(next);
                }
            }

            return false;
        }

        /// <summary>Gives the pieces of the stacked plant through <paramref name="cell" /> their place by its length.</summary>
        private void Refit(int3 cell){
            if (!Read(cell, out ushort id) || !_plants.IsStacked(id) || _refitted.Contains(cell)) return;
            int3 grow = Stem(id), root = cell;
            while (Read(root - grow, out ushort below) && _plants.SameStack(id, below)) root -= grow;
            int length = 1;
            while (Read(root + grow * length, out ushort next) && _plants.SameStack(id, next)) length++;
            for (int i = 0; i < length; i++){
                int3 at = root + grow * i;
                _refitted.Add(at);
                if (!Read(at, out ushort current)) continue;
                ushort piece = Piece(current, i, length);
                if (piece != current) Plan(at, piece);
            }
        }

        /// <summary>The piece for a place in a stacked plant, turned like <paramref name="id" /> and in its liquid or dry.</summary>
        private ushort Piece(ushort id, int index, int length){
            ushort piece = _registry.VariantOf(_plants.PieceAt(id, index, length), _registry.OrientationOf(id));
            if (_registry.DryOf(id) == id) return piece;
            ushort inLiquid = _registry.InLiquidOf(piece);
            return inLiquid != 0 ? inLiquid : piece;
        }
    }
}
