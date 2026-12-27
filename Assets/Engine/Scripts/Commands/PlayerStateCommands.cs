using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     time [hour | freeze | run]: shows the time of day, sets it (12, 6.5 or 6:30), or stops and restarts the
    ///     day-night clock.
    /// </summary>
    public sealed class TimeCommand : ConsoleCommand{
        public const string Freeze = "freeze", Run = "run";

        public TimeCommand() : base("time", "Shows or sets the time of day (e.g. 12 or 6:30), or freezes and runs the clock.", null,
            new TimeParameter("hour|freeze|run")){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandClock clock = context.Get<ICommandClock>();
            if (clock == null) return CommandResult.Fail("There is no day-night clock.");
            if (!arguments.Has(0))
                return CommandResult.Ok($"Time {Format(clock.TimeOfDay)} ({(clock.Frozen ? "frozen" : "running")}).");
            object value = arguments.Get<object>(0);
            switch (value){
                case Freeze:
                    clock.Frozen = true;
                    return CommandResult.Ok($"Time frozen at {Format(clock.TimeOfDay)}.");
                case Run:
                    clock.Frozen = false;
                    return CommandResult.Ok($"Time runs from {Format(clock.TimeOfDay)}.");
                default:
                    clock.TimeOfDay = (float)value;
                    return CommandResult.Ok($"Time set to {Format(clock.TimeOfDay)}{(clock.Frozen ? " (frozen)" : "")}.");
            }
        }

        /// <summary>Hours as h:mm.</summary>
        public static string Format(float hours){
            int minutes = Mathf.FloorToInt(Mathf.Repeat(hours, 24f) * 60f + 1e-3f) % (24 * 60);
            return $"{minutes / 60}:{minutes % 60:00}";
        }
    }

    /// <summary>
    ///     An hour of the day (0 to 24, decimal or h:mm; the value is a <see cref="float" />), or "freeze" or "run"
    ///     (the value is the word). Optional.
    /// </summary>
    public sealed class TimeParameter : CommandParameter{
        private static readonly string[] Words = { TimeCommand.Freeze, TimeCommand.Run };

        public TimeParameter(string name) : base(name, true){ }

        public override bool TryParse(string word, CommandContext context, out object value, out string error){
            value = null;
            error = null;
            foreach (string w in Words)
                if (string.Equals(w, word, System.StringComparison.OrdinalIgnoreCase)){
                    value = w;
                    return true;
                }

            if (TryHours(word, out float hours)){
                value = hours;
                return true;
            }

            error = $"The time must be an hour from 0 to 24 (e.g. 12 or 6:30), freeze or run, not '{word}'.";
            return false;
        }

        public override void Suggest(string prefix, CommandContext context, List<string> into){
            foreach (string w in Words)
                if (w.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
                    into.Add(w);
        }

        private static bool TryHours(string word, out float hours){
            hours = 0f;
            int colon = word.IndexOf(':');
            if (colon >= 0){
                if (!int.TryParse(word[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int h) ||
                    !int.TryParse(word[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int m) ||
                    word.Length - colon - 1 != 2 || m >= 60)
                    return false;
                hours = h + m / 60f;
            }
            else if (!float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out hours) || float.IsNaN(hours)){
                return false;
            }

            return hours is >= 0f and <= 24f;
        }
    }

    /// <summary>mode [walk | fly | spectator]: shows or switches the movement mode.</summary>
    public sealed class ModeCommand : ConsoleCommand{
        public ModeCommand() : base("mode", "Shows or switches the movement mode: walk, fly or spectator.", null,
            new ChoiceParameter("mode", c => c?.Get<ICommandMovement>()?.Modes, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandMovement movement = context.Get<ICommandMovement>();
            if (movement == null) return CommandResult.Fail("There is no player to move.");
            if (!arguments.Has(0)) return CommandResult.Ok($"Mode {movement.Mode}.");
            string mode = arguments.Get<string>(0);
            return movement.TrySetMode(mode) ? CommandResult.Ok($"Mode {movement.Mode}.") : CommandResult.Fail($"Could not switch to {mode}.");
        }
    }

    /// <summary>body [box|capsule]: shows or switches how the player moves through blocks.</summary>
    public sealed class BodyCommand : ConsoleCommand{
        public BodyCommand() : base("body", "Shows or switches the player's body: box (voxel data) or capsule (Unity physics).", null,
            new ChoiceParameter("body", c => c?.Get<ICommandBody>()?.Bodies, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandBody player = context.Get<ICommandBody>();
            if (player == null) return CommandResult.Fail("There is no player to move.");
            if (!arguments.Has(0)) return CommandResult.Ok($"Body {player.Body}.");
            string body = arguments.Get<string>(0);
            return player.TrySetBody(body) ? CommandResult.Ok($"Body {player.Body}.") : CommandResult.Fail($"Could not switch to {body}.");
        }
    }

    /// <summary>speed [blocks per second]: sets the fly and the spectator speed; alone, back to the start speeds.</summary>
    public sealed class SpeedCommand : ConsoleCommand{
        public const float Max = 500f;

        public SpeedCommand() : base("speed", "Sets the fly and spectator speed in blocks per second; alone, resets it.", null,
            new NumberParameter("blocks", 1f, Max, false, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandMovement movement = context.Get<ICommandMovement>();
            if (movement == null) return CommandResult.Fail("There is no player to move.");
            if (arguments.Has(0)) movement.SetSpeed(arguments.Get<float>(0));
            else movement.ResetSpeed();
            string fly = CoordinateParameter.Format(movement.FlySpeed), spectator = CoordinateParameter.Format(movement.SpectatorSpeed);
            return CommandResult.Ok(arguments.Has(0)
                ? $"Fly and spectator speed {fly} blocks/s."
                : $"Speed reset: fly {fly}, spectator {spectator} blocks/s.");
        }
    }

    /// <summary>give &lt;voxel&gt;: puts a voxel into the hotbar (the slot that has it, else the selected one).</summary>
    public sealed class GiveCommand : ConsoleCommand{
        public GiveCommand() : base("give", "Puts a voxel into the selected hotbar slot.", null, new VoxelParameter("voxel")){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandInventory inventory = context.Get<ICommandInventory>();
            if (inventory == null) return CommandResult.Fail("There is no inventory.");
            ushort id = arguments.Get<ushort>(0);
            int slot = inventory.Give(id, out string error);
            if (slot < 0) return CommandResult.Fail(error ?? "Could not give the voxel.");
            return CommandResult.Ok($"{VoxelEdits.Name(context.World, id)} in hotbar slot {slot}.");
        }
    }
}
