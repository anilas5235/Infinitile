using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Engine.Scripts.Shots;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     pose x y z [yaw] [pitch]: puts the player's eye (the camera) at x y z, looking with the yaw and pitch ("~"
    ///     is relative to the eye; left out, yaw and pitch stay). <c>back</c> returns to the spot before.
    /// </summary>
    public sealed class PoseCommand : ConsoleCommand{
        public PoseCommand() : base("pose", "Puts your eye at x y z, looking with yaw and pitch.", null,
            new CoordinateParameter("x", 0, CoordinateKind.Position, EyeOf),
            new CoordinateParameter("y", 1, CoordinateKind.Position, EyeOf),
            new CoordinateParameter("z", 2, CoordinateKind.Position, EyeOf),
            new NumberParameter("yaw", -3600f, 3600f, false, true),
            new NumberParameter("pitch", -90f, 90f, false, true)){ }

        internal static Vector3? EyeOf(CommandContext context){
            return context?.Get<ICommandView>()?.Eye;
        }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandView view = context.Get<ICommandView>();
            if (view == null) return CommandResult.Fail("There is no player view.");
            Vector3 eye = new(arguments.Get<float>(0), arguments.Get<float>(1), arguments.Get<float>(2));
            if (eye.y is < 0f or > TeleportCommand.MaxY)
                return CommandResult.Fail(
                    $"y {CoordinateParameter.Format(eye.y)} is outside 0 to {CoordinateParameter.Format(TeleportCommand.MaxY)}.");
            float yaw = arguments.Has(3) ? Number(arguments, 3) : view.Yaw;
            float pitch = arguments.Has(4) ? Number(arguments, 4) : view.Pitch;
            if (context.Console != null && context.Player != null) context.Console.BackPosition = context.Player.Position;
            view.SetView(eye, yaw, pitch);
            return CommandResult.Ok($"Eye at {TeleportCommand.Format(view.Eye)}, {LookCommand.Format(view)}.");
        }

        /// <summary>A number argument, which is boxed as an int when whole.</summary>
        internal static float Number(CommandArguments arguments, int index){
            return Convert.ToSingle(arguments.Get<object>(index), CultureInfo.InvariantCulture);
        }
    }

    /// <summary>look yaw [pitch]: turns the view; yaw 0 looks to +z (north), 90 to +x (east); a positive pitch looks down.</summary>
    public sealed class LookCommand : ConsoleCommand{
        public LookCommand() : base("look", "Turns your view to yaw and pitch, or shows them.", null,
            new NumberParameter("yaw", -3600f, 3600f, false, true),
            new NumberParameter("pitch", -90f, 90f, false, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandView view = context.Get<ICommandView>();
            if (view == null) return CommandResult.Fail("There is no player view.");
            if (!arguments.Has(0)) return CommandResult.Ok($"Looking {Format(view)}.");
            float yaw = PoseCommand.Number(arguments, 0);
            float pitch = arguments.Has(1) ? PoseCommand.Number(arguments, 1) : view.Pitch;
            view.SetView(view.Eye, yaw, pitch);
            return CommandResult.Ok($"Looking {Format(view)}.");
        }

        internal static string Format(ICommandView view){
            return $"yaw {CoordinateParameter.Format(Mathf.Repeat(view.Yaw, 360f))} pitch {CoordinateParameter.Format(view.Pitch)}";
        }
    }

    /// <summary>hud [on|off]: shows or hides the HUD; hidden, the console still opens with its key.</summary>
    public sealed class HudCommand : ConsoleCommand{
        public const string On = "on", Off = "off";

        public HudCommand() : base("hud", "Shows or hides the HUD.", null, new ChoiceParameter("on|off", new[]{ On, Off }, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandHud hud = context.Get<ICommandHud>();
            if (hud == null) return CommandResult.Fail("There is no HUD.");
            if (arguments.Has(0)) hud.Visible = arguments.Get<string>(0) == On;
            return CommandResult.Ok(hud.Visible ? "HUD on." : "HUD off.");
        }
    }

    /// <summary>shot [name]: one picture of your view (no HUD), 1920 × 1080, into the default shot folder.</summary>
    public sealed class ShotCommand : ConsoleCommand{
        public ShotCommand() : base("shot", "Takes a picture of your view.", null, new NameParameter("name", null, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            ICommandView view = context.Get<ICommandView>();
            if (view == null || !view.Camera) return CommandResult.Fail("There is no player camera.");
            string name = arguments.Has(0) ? arguments.Get<string>(0) : DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string path = Path.Combine(ShotRunner.DefaultRoot, "single", name + ".png");
            try{
                ShotRunner.Capture(view.Camera, ShotList.DefaultWidth, ShotList.DefaultHeight, path);
            }
            catch (Exception e){
                return CommandResult.Fail($"The picture was not written: {e.Message}");
            }

            return CommandResult.Ok($"Saved {path}.");
        }
    }

    /// <summary>
    ///     shots &lt;list&gt; [folder]: runs a shot list (a path, or a name in Docs/Tools/shots) with
    ///     <see cref="ShotRunner" />; shots stop ends a run, shots status tells how far it is.
    /// </summary>
    public sealed class ShotsCommand : ConsoleCommand{
        public const string Stop = "stop", Status = "status";

        public ShotsCommand() : base("shots", "Runs a shot list, or stops a run or shows how far it is.", null,
            new WordParameter("list|stop|status", SuggestLists), new WordParameter("folder", null, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            string what = arguments.Get<string>(0);
            if (string.Equals(what, Stop, StringComparison.OrdinalIgnoreCase))
                return ShotRunner.Stop() ? CommandResult.Ok("Stopping the shot run.") : CommandResult.Fail("No shot run is going.");
            if (string.Equals(what, Status, StringComparison.OrdinalIgnoreCase))
                return CommandResult.Ok($"Shots: {ShotRunner.Status}.");
            string folder = arguments.Has(1) ? arguments.Get<string>(1) : null;
            return ShotRunner.Start(context, what, folder, out string message)
                ? CommandResult.Ok(message)
                : CommandResult.Fail(message);
        }

        private static void SuggestLists(string prefix, CommandContext context, List<string> into){
            foreach (string word in new[]{ Stop, Status })
                if (word.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    into.Add(word);
            string folder = ShotRunner.ListFolder;
            if (!Directory.Exists(folder)) return;
            foreach (string file in Directory.GetFiles(folder, "*.json")){
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) into.Add(name);
            }
        }
    }

    /// <summary>Any one word, e.g. a file path without spaces; the value is the word.</summary>
    public sealed class WordParameter : CommandParameter{
        private readonly Action<string, CommandContext, List<string>> _suggest;

        public WordParameter(string name, Action<string, CommandContext, List<string>> suggest = null, bool optional = false)
            : base(name, optional){
            _suggest = suggest;
        }

        public override bool TryParse(string word, CommandContext context, out object value, out string error){
            value = word;
            error = null;
            return true;
        }

        public override void Suggest(string prefix, CommandContext context, List<string> into){
            _suggest?.Invoke(prefix, context, into);
        }
    }
}
