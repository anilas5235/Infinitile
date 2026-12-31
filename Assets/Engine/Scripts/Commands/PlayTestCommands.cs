using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Engine.Scripts.Utils;
using Engine.Scripts.World;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     where: the player's feet, block and chunk, and what the generator put in that column: biome, top terrain
    ///     voxel, province, climate, and the seed.
    /// </summary>
    public sealed class WhereCommand : ConsoleCommand{
        private static readonly string[] ClimateNames = { "T", "F", "C", "E", "W" };

        public WhereCommand() : base("where", "Shows your position, chunk, biome, climate, province and the seed.", null){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            if (context.Player == null) return CommandResult.Fail("There is no player.");
            Vector3 feet = context.Player.Position;
            Vector3Int block = Vector3Int.FloorToInt(feet + new Vector3(0f, 1e-3f, 0f));
            int chunkX = Mathf.FloorToInt((float)block.x / VoxelConstants.ChunkWidth);
            int chunkZ = Mathf.FloorToInt((float)block.z / VoxelConstants.ChunkDepth);
            StringBuilder text = new();
            text.Append($"Feet {TeleportCommand.Format(feet)} · block {block.x} {block.y} {block.z} · chunk {chunkX} {chunkZ}");

            ICommandWorldInfo info = context.Get<ICommandWorldInfo>();
            if (info == null || !info.TryGetColumn(block.x, block.z, out CommandColumnInfo column)) return CommandResult.Ok(text.ToString());

            text.Append("\nBiome ").Append(column.Biome ?? "?");
            if (column.Top >= 0) text.Append(" · ground top ").Append(column.Top);
            if (column.Province != null) text.Append(" · province ").Append(column.Province);
            text.Append('\n');
            if (column.Climate != null){
                text.Append("Climate");
                for (int i = 0; i < column.Climate.Length && i < ClimateNames.Length; i++)
                    text.Append(' ').Append(ClimateNames[i]).Append(' ')
                        .Append(column.Climate[i].ToString("0.00", CultureInfo.InvariantCulture));
                text.Append(" · ");
            }

            text.Append("seed ").Append(info.Seed);
            return CommandResult.Ok(text.ToString());
        }
    }

    /// <summary>mark &lt;name&gt;: saves the player's feet under a name, per world seed; <c>goto</c> name returns there.</summary>
    public sealed class MarkCommand : ConsoleCommand{
        public MarkCommand() : base("mark", "Saves the spot you stand on under a name; goto <name> returns there.", null,
            new NameParameter("name", SuggestMarks)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            if (context.Player == null) return CommandResult.Fail("There is no player.");
            if (context.Console == null) return CommandResult.Fail("There is no console to keep marks.");
            string name = arguments.Get<string>(0);
            if (context.World is ICommandLocator locator && LocateTargetParameter.TryFind(locator, name, out string target))
                return CommandResult.Fail($"'{target}' is a locate target; pick another name.");
            Vector3 feet = context.Player.Position;
            bool added = context.Console.Marks.Set(SeedOf(context), name, feet);
            return CommandResult.Ok(added
                ? $"Marked {name} at {TeleportCommand.Format(feet)}."
                : $"Moved mark {name} to {TeleportCommand.Format(feet)}.");
        }

        /// <summary>The seed marks are kept under: the world's, 0 without one.</summary>
        internal static int SeedOf(CommandContext context){
            return context?.Get<ICommandWorldInfo>()?.Seed ?? 0;
        }

        internal static void SuggestMarks(string prefix, CommandContext context, List<string> into){
            CommandMarks marks = context?.Console?.Marks;
            if (marks == null) return;
            foreach (string name in marks.Names(SeedOf(context)))
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    into.Add(name);
        }
    }

    /// <summary>unmark &lt;name&gt;: deletes a mark.</summary>
    public sealed class UnmarkCommand : ConsoleCommand{
        public UnmarkCommand() : base("unmark", "Deletes a mark.", null, new NameParameter("name", MarkCommand.SuggestMarks)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            string name = arguments.Get<string>(0);
            CommandMarks marks = context.Console?.Marks;
            return marks != null && marks.Remove(MarkCommand.SeedOf(context), name)
                ? CommandResult.Ok($"Deleted mark {name}.")
                : CommandResult.Fail($"There is no mark '{name}'.");
        }
    }

    /// <summary>marks: lists the marks of this world with their distance.</summary>
    public sealed class MarksCommand : ConsoleCommand{
        public MarksCommand() : base("marks", "Lists the marks of this world.", null){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            CommandMarks marks = context.Console?.Marks;
            int seed = MarkCommand.SeedOf(context);
            IReadOnlyList<string> names = marks?.Names(seed) ?? Array.Empty<string>();
            if (names.Count == 0) return CommandResult.Ok("No marks in this world.");
            StringBuilder text = new();
            Vector3 from = context.Origin;
            foreach (string name in names){
                marks.TryGet(seed, name, out Vector3 feet);
                if (text.Length > 0) text.Append('\n');
                text.Append($"{name} at {TeleportCommand.Format(feet)} ({LocateCommand.Distance(from, feet):0} blocks away)");
            }

            return CommandResult.Ok(text.ToString());
        }
    }

    /// <summary>back: returns to where the player was before the last teleport of a command (twice: there again).</summary>
    public sealed class BackCommand : ConsoleCommand{
        public BackCommand() : base("back", "Returns to where you were before the last teleport.", null){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            if (context.Player == null) return CommandResult.Fail("There is no player to teleport.");
            if (context.Console?.BackPosition is not{ } back) return CommandResult.Fail("No teleport to go back from.");
            context.Teleport(back);
            return CommandResult.Ok($"Back at {TeleportCommand.Format(back)}.");
        }
    }

    /// <summary>regen: builds every chunk again; the edited ones and those round them come back as they were. The undo steps are gone.</summary>
    public sealed class RegenCommand : ConsoleCommand{
        public RegenCommand() : base("regen", "Builds the world again from the generator; what you changed stays.", null){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandWorldControl control = context.Get<ICommandWorldControl>();
            if (control == null || !control.Regenerate()) return CommandResult.Fail("This world cannot be built again.");
            WorldRebuilt(context);
            return CommandResult.Ok("Building the world again from the generator.");
        }

        /// <summary>
        ///     After a rebuild: a running edit and the undo steps point at cells that are not loaded, and a walking player is held until the
        ///     ground is back (a teleport on the spot does that).
        /// </summary>
        internal static void WorldRebuilt(CommandContext context){
            context.Console?.StopEdit();
            context.Console?.Undo.Clear();
            context.Player?.Teleport(context.Player.Position);
        }
    }

    /// <summary>draw [chunks]: shows the draw distance, or builds the world again at another one (for this run).</summary>
    public sealed class DrawCommand : ConsoleCommand{
        public DrawCommand() : base("draw", "Shows or sets the draw distance in chunks (for this run).", null,
            new NumberParameter("chunks", VoxelWorld.MinDrawDistance, VoxelWorld.MaxDrawDistance, true, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandWorldControl control = context.Get<ICommandWorldControl>();
            if (control == null) return CommandResult.Fail("This world has no draw distance.");
            string range = $"{control.MinDrawDistance} to {control.MaxDrawDistance}";
            if (!arguments.Has(0)) return CommandResult.Ok($"Draw distance {control.DrawDistance} chunks ({range}).");
            int chunks = arguments.Get<int>(0);
            if (chunks < control.MinDrawDistance || chunks > control.MaxDrawDistance)
                return CommandResult.Fail($"<chunks> must be {range}, not {chunks}.");
            if (chunks == control.DrawDistance) return CommandResult.Ok($"Draw distance is {chunks} chunks already.");
            if (!control.CanDrawAt(chunks)) return CommandResult.Fail($"The graphics card cannot hold draw distance {chunks}.");
            bool changed = control.SetDrawDistance(chunks);
            context.Console?.StopEdit(); // a change that failed has built the world again too, at the old distance
            context.Console?.Undo.Clear(); // the player holds itself until the ground is back
            if (!changed) return CommandResult.Fail($"Draw distance {chunks} did not work. It is {control.DrawDistance} again.");
            return CommandResult.Ok($"Draw distance {chunks} chunks.");
        }
    }
}
