using System;
using Engine.Scripts.Render;

namespace Engine.Scripts.Commands{
    /// <summary>borders [off|chunks|partitions]: shows or sets which borders are drawn as lines round the camera.</summary>
    public sealed class BordersCommand : ConsoleCommand{
        private static readonly string[] Modes = { "off", "chunks", "partitions" };

        public BordersCommand() : base("borders", "Shows the borders of chunks or partitions as lines.", null,
            new ChoiceParameter("mode", Modes, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            if (arguments.Has(0)) WorldBorders.Mode = (BorderMode)Array.IndexOf(Modes, arguments.Get<string>(0));
            return CommandResult.Ok($"Borders: {Modes[(int)WorldBorders.Mode]}.");
        }
    }
}
