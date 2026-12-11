using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.WorldGen.Flora;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>How the template commands turn palette entries into voxel ids and back.</summary>
    public interface ITemplateVoxels{
        /// <summary>The id of palette entry <paramref name="entry" /> in a template turned to orientation <paramref name="o" />.</summary>
        bool TryId(string entry, int o, out ushort id);

        /// <summary>The palette entry of <paramref name="id" /> in a template turned to <paramref name="o" />, undone; trunk: a log (axis voxel).</summary>
        bool TryEntry(ushort id, int o, out string entry, out bool trunk);

        /// <summary>Voxels a saved template never holds: air, water and snow layers.</summary>
        bool Skip(ushort id);

        /// <summary>The water voxel (0 when the package has none).</summary>
        ushort Water{ get; }

        /// <summary>
        ///     The id to write for <paramref name="id" /> into a cell that holds <paramref name="cell" />: its in-water
        ///     variant when the cell holds water (or a voxel standing in water) and it has one, else the id itself; 0 for a
        ///     voxel that exists only in water, written outside it.
        /// </summary>
        ushort InCell(ushort id, ushort cell);
    }

    /// <summary>The voxel registry's view for the template commands.</summary>
    public sealed class RegistryTemplateVoxels : ITemplateVoxels{
        private readonly VoxelRegistry _registry;
        private readonly VoxelNameIndex _names;

        public RegistryTemplateVoxels(VoxelRegistry registry, VoxelNameIndex names){
            _registry = registry;
            _names = names;
        }

        public bool TryId(string entry, int o, out ushort id){
            id = 0;
            if (!PlantTemplatePalette.TrySplit(entry, out string fullName, out string suffix) || !_names.TryGet(fullName, out ushort baseId, out _)) return false;
            if (!_registry.TryGet(baseId, out Voxel so) || !PlantTemplatePalette.TryOrientation(so.facing, suffix, out byte orientation)) return false;
            byte turned = PlantTemplatePalette.Turn(so.facing, orientation, o);
            id = turned == 0 ? baseId : _registry.VariantOf(baseId, turned);
            return true;
        }

        public bool TryEntry(ushort id, int o, out string entry, out bool trunk){
            entry = null;
            trunk = false;
            ushort baseId = _registry.BaseOf(id);
            if (!_names.TryGetName(baseId, out string fullName) || !_registry.TryGet(baseId, out Voxel so)) return false;
            byte turned = PlantTemplatePalette.Turn(so.facing, _registry.OrientationOf(id), PlantTemplatePalette.Inverse(o));
            entry = fullName + VoxelOrientation.Suffix(so.facing, turned);
            trunk = so.facing == VoxelFacing.Axis;
            return true;
        }

        public bool Skip(ushort id){
            if (id == 0) return true;
            if (!_names.TryGetName(_registry.BaseOf(id), out string name)) return false;
            string shortName = name.Substring(name.IndexOf(':') + 1);
            return shortName == "Water" || shortName.StartsWith("SnowLayer", StringComparison.Ordinal);
        }

        public ushort Water => _names.TryGet("std:Water", out ushort id, out _) ? id : (ushort)0;

        public ushort InCell(ushort id, ushort cell){
            bool wet = cell != 0 && (cell == Water || _registry.DryOf(cell) != cell);
            ushort inWater = _registry.InLiquidOf(id);
            if (wet) return inWater != 0 ? inWater : id;
            return inWater != 0 && _registry.TryGet(id, out Voxel so) && so.onlyInLiquid ? (ushort)0 : id;
        }
    }

    /// <summary>Placing a plain template into the world and reading one back (the template commands' logic).</summary>
    public static class TemplateWorld{
        /// <summary>
        ///     The writes of template <paramref name="t" /> turned to <paramref name="o" />, its anchor's base voxel (ground
        ///     layer) at <paramref name="at" />: plain, without the outer-leaf noise and with the band unchanged. Air cells
        ///     are not written. Entries that do not resolve go to <paramref name="missing" />.
        /// </summary>
        public static List<VoxelWrite> Writes(PlantTemplate t, Vector3Int at, int o, ITemplateVoxels voxels, HashSet<string> missing){
            ushort[] ids = new ushort[t.Palette.Count];
            for (int i = 0; i < ids.Length; i++)
                if (!voxels.TryId(t.Palette[i], o, out ids[i]))
                    missing.Add(t.Palette[i]);
            List<VoxelWrite> writes = new();
            for (int y = 0; y < t.SizeY; y++)
            for (int z = 0; z < t.SizeZ; z++)
            for (int x = 0; x < t.SizeX; x++){
                int c = t.CellAt(x, y, z);
                if (c == 0 || ids[c - 1] == 0) continue;
                int2 xz = TemplateShape.Orient(new int2(x - t.AnchorX, z - t.AnchorZ), o);
                writes.Add(new VoxelWrite(new Vector3Int(at.x + xz.x, at.y + y - t.Ground, at.z + xz.y), ids[c - 1]));
            }

            return writes;
        }

        /// <summary>
        ///     A template read from the world around anchor base voxel <paramref name="at" /> (columns ± <paramref name="radius" />,
        ///     <paramref name="depth" /> layers below to <paramref name="height" /> layers from it), with orientation
        ///     <paramref name="o" /> undone. From the base layer up every voxel but air, water and snow layers is kept; below
        ///     it only the voxels that differ from the platform (the most common voxel of the layer under the base). Logs
        ///     (axis voxels) in the base layer are the trunk. Null with a reason when nothing is left.
        /// </summary>
        public static PlantTemplate Capture(string name, Func<Vector3Int, ushort> read, Vector3Int at, int o, int radius, int height, int depth,
            ITemplateVoxels voxels, out string error){
            error = null;
            Dictionary<ushort, int> counts = new();
            ushort platform = 0;
            int best = 0;
            for (int dx = -radius; dx <= radius; dx++)
            for (int dz = -radius; dz <= radius; dz++){
                ushort id = read(new Vector3Int(at.x + dx, at.y - 1, at.z + dz));
                if (id == 0) continue;
                counts.TryGetValue(id, out int n);
                counts[id] = ++n;
                if (n > best){
                    best = n;
                    platform = id;
                }
            }

            int inverse = PlantTemplatePalette.Inverse(o);
            List<(int3 offset, string entry, bool trunk)> cells = new();
            int3 min = new(int.MaxValue), max = new(int.MinValue);
            for (int dx = -radius; dx <= radius; dx++)
            for (int dz = -radius; dz <= radius; dz++)
            for (int dy = -depth; dy < height; dy++){
                ushort id = read(new Vector3Int(at.x + dx, at.y + dy, at.z + dz));
                if (voxels.Skip(id) || (dy < 0 && id == platform)) continue;
                if (!voxels.TryEntry(id, o, out string entry, out bool log)){
                    error = $"Voxel #{id} at {at.x + dx} {at.y + dy} {at.z + dz} has no name.";
                    return null;
                }

                int2 xz = TemplateShape.Orient(new int2(dx, dz), inverse);
                int3 offset = new(xz.x, dy, xz.y);
                cells.Add((offset, entry, log && dy == 0));
                min = math.min(min, offset);
                max = math.max(max, offset);
            }

            if (cells.Count == 0){
                error = "The box holds nothing but air, water, snow and the platform.";
                return null;
            }

            // The anchor column always lies in the grid.
            min.xz = math.min(min.xz, int2.zero);
            max.xz = math.max(max.xz, int2.zero);
            min.y = math.min(min.y, 0);
            max.y = math.max(max.y, 0);
            int3 size = max - min + 1;
            PlantTemplate t = PlantTemplate.Create(name, size.x, size.y, size.z, -min.x, -min.z, -min.y);
            HashSet<(int, int)> trunk = new();
            foreach ((int3 offset, string entry, bool isTrunk) in cells){
                int3 g = offset - min;
                t.Cells[t.Index(g.x, g.y, g.z)] = (byte)(t.PaletteIndex(entry) + 1);
                if (isTrunk) trunk.Add((offset.x, offset.z));
            }

            if (t.Palette.Count > PlantTemplate.Digits.Length){
                error = $"The box holds {t.Palette.Count} different voxels; a template takes at most {PlantTemplate.Digits.Length}.";
                return null;
            }

            List<(int, int)> sorted = new(trunk);
            sorted.Sort();
            foreach ((int x, int z) in sorted) t.Trunk.Add((x, z));
            return t;
        }

        /// <summary>The number of columns the writes touch.</summary>
        public static int Columns(List<VoxelWrite> writes){
            HashSet<(int, int)> columns = new();
            foreach (VoxelWrite w in writes) columns.Add((w.Position.x, w.Position.z));
            return columns.Count;
        }

        /// <summary>The writes (one per cell) as column runs, a step per column, for a <see cref="VoxelEditTask" />.</summary>
        public static IEnumerable<VoxelRun?> Steps(List<VoxelWrite> writes){
            writes.Sort((a, b) => a.Position.x != b.Position.x ? b.Position.x.CompareTo(a.Position.x)
                : a.Position.z != b.Position.z ? b.Position.z.CompareTo(a.Position.z) : a.Position.y.CompareTo(b.Position.y));
            int i = 0;
            while (i < writes.Count){
                Vector3Int start = writes[i].Position;
                int h = 1;
                while (i + h < writes.Count && writes[i + h].Position.x == start.x && writes[i + h].Position.z == start.z &&
                       writes[i + h].Position.y == start.y + h && writes[i + h].Id == writes[i].Id) h++;
                yield return new VoxelRun(start, h, writes[i].Id);
                bool columnEnds = i + h >= writes.Count || writes[i + h].Position.x != start.x || writes[i + h].Position.z != start.z;
                i += h;
                if (columnEnds) yield return null;
            }
        }
    }

    /// <summary>
    ///     template place|garden|save: lays a template plant into the world as authored (no outer-leaf noise, the band
    ///     unchanged), lays out every template of a name prefix on cleared platforms, or saves the plant around an
    ///     anchor back to a template file (Editor only), with the orientation it was placed in undone.
    /// </summary>
    public sealed class TemplateCommand : ConsoleCommand{
        public const string Place = "place", Garden = "garden", Save = "save";

        /// <summary>Distance between the plants of a garden, in blocks.</summary>
        public const int GardenPitch = 2 * PlantTemplate.MaxExtent + 4;

        /// <summary>Layers a garden clears above its platforms; the lowest ones are water when a water depth is given.</summary>
        public const int GardenHeight = PlantTemplate.MaxHeight;

        private static readonly CommandParameter ActionWord = new ChoiceParameter("action", new[]{ Place, Garden, Save });

        private readonly CommandParameter[] _place, _garden, _save;

        public TemplateCommand() : base("template", "Places a template plant as authored, lays out a garden of templates, or saves a plant as a template.",
            null, ActionWord){
            CommandParameter x = new CoordinateParameter("x", 0, CoordinateKind.Block),
                y = new CoordinateParameter("y", 1, CoordinateKind.Block),
                z = new CoordinateParameter("z", 2, CoordinateKind.Block);
            CommandParameter known = new ChoiceParameter("template", _ => PlantTemplateLibrary.TemplateNames());
            _place = new[]{ ActionWord, known, x, y, z, new NumberParameter("orientation", 0, 7, true, true) };
            _garden = new[]{ ActionWord, new NameParameter("prefix", SuggestNames), x, y, z, new NumberParameter("water", 0, GardenHeight, true, true) };
            _save = new[]{
                ActionWord, new NameParameter("template", SuggestNames), x, y, z, new NumberParameter("orientation", 0, 7, true, true),
                new NumberParameter("height", 1, PlantTemplate.MaxHeight, true, true), new NumberParameter("depth", 0, 8, true, true)
            };
        }

        public override string Usage => "template <action> ...";

        public override IReadOnlyList<string> Forms => new[]{ UsageOf(Name, _place), UsageOf(Name, _garden), UsageOf(Name, _save) };

        public override string UsageFor(IReadOnlyList<CommandParameter> parameters){
            return parameters.Count == 1 ? Usage : base.UsageFor(parameters);
        }

        public override IReadOnlyList<CommandParameter> ParametersFor(IReadOnlyList<string> words){
            if (words.Count == 0) return new[]{ ActionWord };
            if (Is(words[0], Place)) return _place;
            if (Is(words[0], Garden)) return _garden;
            if (Is(words[0], Save)) return _save;
            return new[]{ ActionWord };
        }

        private static bool Is(string word, string action){
            return string.Equals(word, action, StringComparison.OrdinalIgnoreCase);
        }

        private static void SuggestNames(string prefix, CommandContext context, List<string> into){
            foreach (string name in PlantTemplateLibrary.TemplateNames())
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    into.Add(name);
        }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandWorld world = context.World;
            if (world == null) return CommandResult.Fail("There is no world.");
            VoxelRegistry registry = DataImporter.Instance ? DataImporter.Instance.VoxelRegistry : null;
            if (registry == null) return CommandResult.Fail("There is no voxel registry.");
            string busy = VoxelEdits.Busy(context);
            if (busy != null) return CommandResult.Fail(busy);
            ITemplateVoxels voxels = new RegistryTemplateVoxels(registry, world.Voxels);
            string action = arguments.Get<string>(0);
            string name = arguments.Get<string>(1);
            Vector3Int at = new(arguments.Get<int>(2), arguments.Get<int>(3), arguments.Get<int>(4));
            if (Is(action, Place)) return PlaceOne(context, world, voxels, name, at, arguments.Has(5) ? arguments.Get<int>(5) : 0);
            if (Is(action, Garden)) return PlaceGarden(context, world, voxels, name, at, arguments.Has(5) ? arguments.Get<int>(5) : 0);
            int o = arguments.Has(5) ? arguments.Get<int>(5) : 0;
            int height = arguments.Has(6) ? arguments.Get<int>(6) : 32;
            int depth = arguments.Has(7) ? arguments.Get<int>(7) : 4;
            return SaveOne(world, voxels, name, at, o, height, depth);
        }

        private static CommandResult PlaceOne(CommandContext context, ICommandWorld world, ITemplateVoxels voxels, string name, Vector3Int at, int o){
            List<string> errors = new();
            PlantTemplate t = PlantTemplateLibrary.Template(name, errors);
            if (t == null) return CommandResult.Fail(string.Join("\n", errors));
            HashSet<string> missing = new();
            List<VoxelWrite> writes = TemplateWorld.Writes(t, at, o, voxels, missing);
            // A voxel placed into water stands in it; one that exists only in water is left out elsewhere.
            for (int i = writes.Count - 1; i >= 0; i--){
                ushort id = voxels.InCell(writes[i].Id, world.TryGetVoxel(writes[i].Position, out ushort cell) ? cell : (ushort)0);
                if (id == 0) writes.RemoveAt(i);
                else writes[i] = new VoxelWrite(writes[i].Position, id);
            }

            string problem = Bounds(writes).CheckWorld(world, "template");
            if (problem != null) return CommandResult.Fail(problem);
            string unknown = missing.Count > 0 ? $" Unknown voxels left out: {string.Join(", ", missing)}." : "";
            VoxelEditTask task = new(context, "template", TemplateWorld.Steps(writes), writes.Count, TemplateWorld.Columns(writes), true,
                r => $"Placed {name} in orientation {o} at {at.x} {at.y} {at.z} ({VoxelEdits.Blocks(r.Set)}).{unknown}{VoxelEdits.NotLoaded(r)}");
            return VoxelEdits.Run(context, task, $"Placing {name}");
        }

        private static CommandResult PlaceGarden(CommandContext context, ICommandWorld world, ITemplateVoxels voxels, string prefix, Vector3Int at, int water){
            List<string> names = PlantTemplateLibrary.TemplateNames().FindAll(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (names.Count == 0) return CommandResult.Fail($"No template starts with '{prefix}'.");
            world.TryGetVoxel(at + Vector3Int.down, out ushort platform);
            List<VoxelWrite> writes = new();
            Dictionary<Vector3Int, int> index = new();
            List<string> errors = new();
            HashSet<string> missing = new();
            const int r = PlantTemplate.MaxExtent;
            ushort pool = water > 0 ? voxels.Water : (ushort)0;
            if (water > 0 && pool == 0) return CommandResult.Fail("The package has no std:Water.");
            for (int i = 0; i < names.Count; i++){
                Vector3Int spot = at + new Vector3Int(i * GardenPitch, 0, 0);
                for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++){
                    if (platform != 0) Add(new VoxelWrite(spot + new Vector3Int(dx, -1, dz), platform));
                    for (int dy = 0; dy < GardenHeight; dy++) Add(new VoxelWrite(spot + new Vector3Int(dx, dy, dz), dy < water ? pool : (ushort)0));
                }

                PlantTemplate t = PlantTemplateLibrary.Template(names[i], errors);
                if (t == null) continue;
                // A plant's voxels take the place of the cleared water or air.
                foreach (VoxelWrite w in TemplateWorld.Writes(t, spot, 0, voxels, missing)){
                    ushort id = voxels.InCell(w.Id, w.Position.y - at.y < water ? pool : (ushort)0);
                    if (id != 0) Add(new VoxelWrite(w.Position, id));
                }
            }

            string problem = Bounds(writes).CheckWorld(world, "garden");
            if (problem != null) return CommandResult.Fail(problem);
            string notes = (errors.Count > 0 ? " " + string.Join(" ", errors) : "") +
                           (missing.Count > 0 ? $" Unknown voxels left out: {string.Join(", ", missing)}." : "");
            VoxelEditTask task = new(context, "garden", TemplateWorld.Steps(writes), writes.Count, TemplateWorld.Columns(writes), true,
                res => $"Laid out {names.Count} templates from {at.x} {at.y} {at.z} along +x, {GardenPitch} blocks apart{(water > 0 ? $", in water {water} deep" : "")}: {string.Join(", ", names)}.{notes}{VoxelEdits.NotLoaded(res)}");
            return VoxelEdits.Run(context, task, $"Laying out {names.Count} templates");

            void Add(VoxelWrite w){
                if (index.TryGetValue(w.Position, out int k)) writes[k] = w;
                else{
                    index[w.Position] = writes.Count;
                    writes.Add(w);
                }
            }
        }

        private static CommandResult SaveOne(ICommandWorld world, ITemplateVoxels voxels, string name, Vector3Int at, int o, int height, int depth){
#if UNITY_EDITOR
            if (height + depth > PlantTemplate.MaxHeight) return CommandResult.Fail($"height + depth is {height + depth}; at most {PlantTemplate.MaxHeight}.");
            const int r = PlantTemplate.MaxExtent;
            CellBox box = new(at + new Vector3Int(-r, -depth - 1, -r), at + new Vector3Int(r, height - 1, r));
            string problem = box.CheckWorld(world, "box");
            if (problem != null) return CommandResult.Fail(problem);
            PlantTemplate t = TemplateWorld.Capture(name, p => world.TryGetVoxel(p, out ushort id) ? id : (ushort)0, at, o, r, height, depth, voxels,
                out string error);
            if (t == null) return CommandResult.Fail(error);
            // A template saved again keeps its trunk band.
            List<string> ignored = new();
            PlantTemplate old = PlantTemplateLibrary.TemplateJson(name) != null ? PlantTemplateLibrary.Template(name, ignored) : null;
            if (old is{ HasBand: true } && old.BandTo <= t.SizeY - 1 - t.Ground){
                t.BandFrom = old.BandFrom;
                t.BandTo = old.BandTo;
            }

            string path = PlantTemplateFiles.Write(name, t.ToJson());
            return CommandResult.Ok($"Saved {name} ({t.SizeX}×{t.SizeY}×{t.SizeZ}, {t.Palette.Count} voxels) to {path}.");
#else
            return CommandResult.Fail("template save works in the Editor only.");
#endif
        }

        private static CellBox Bounds(List<VoxelWrite> writes){
            Vector3Int min = writes.Count > 0 ? writes[0].Position : Vector3Int.zero, max = min;
            foreach (VoxelWrite w in writes){
                min = Vector3Int.Min(min, w.Position);
                max = Vector3Int.Max(max, w.Position);
            }

            return new CellBox(min, max);
        }
    }
}
