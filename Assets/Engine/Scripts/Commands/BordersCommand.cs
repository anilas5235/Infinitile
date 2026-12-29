using System;
using System.Collections.Generic;
using Engine.Scripts.Render;
using Engine.Scripts.World;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     borders [off|chunks|partitions] [rings]: shows or sets which borders are drawn as lines, and how many chunks or
    ///     partitions round the camera's.
    /// </summary>
    public sealed class BordersCommand : ConsoleCommand{
        private static readonly string[] Modes = { "off", "chunks", "partitions" };

        private static readonly CommandParameter Mode = new ChoiceParameter("mode", Modes, true);
        private static readonly CommandParameter[] Off = { Mode };
        private static readonly CommandParameter[] On = { Mode, new NumberParameter("rings", 0, VoxelWorld.MaxDrawDistance, true, true) };

        public BordersCommand() : base("borders", "Shows the borders of chunks or partitions as lines.", null, On){ }

        public override IReadOnlyList<CommandParameter> ParametersFor(IReadOnlyList<string> words){
            return words.Count > 0 && string.Equals(words[0], Modes[0], StringComparison.OrdinalIgnoreCase) ? Off : On;
        }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            if (arguments.Has(0)){
                BorderMode mode = (BorderMode)Array.IndexOf(Modes, arguments.Get<string>(0));
                int rings = arguments.Has(1) ? arguments.Get<int>(1)
                    : mode == BorderMode.Chunks ? WorldBorders.DefaultChunks : WorldBorders.DefaultPartitions;
                WorldBorders.Show(mode, Math.Min(rings, context.Get<ICommandWorldControl>()?.DrawDistance ?? VoxelWorld.MaxDrawDistance));
            }

            string text = $"Borders: {Modes[(int)WorldBorders.Mode]}";
            return CommandResult.Ok(WorldBorders.Mode == BorderMode.Off ? text + "." : $"{text}, {WorldBorders.Rings} round the camera.");
        }
    }
}
