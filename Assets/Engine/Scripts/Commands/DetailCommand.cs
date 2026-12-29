using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Engine.Scripts.Render;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     detail: shows from how many blocks on things stand still or are drawn more simply. <c>detail leaves 96</c>,
    ///     <c>detail both 64</c>, <c>detail water none</c> set a limit, <c>detail mark on</c> colours what lies beyond,
    ///     <c>detail closed off</c> keeps the holes and inner faces of far leaves, <c>detail reset</c> is as shipped. Limits go in
    ///     steps of <see cref="DetailLimits.Step" /> blocks.
    /// </summary>
    public sealed class DetailCommand : ConsoleCommand{
        private const string Mark = "mark", Closed = "closed", Reset = "reset";

        private static readonly (string Name, Detail Parts)[] Parts = {
            ("leaves", Detail.Leaves), ("plants", Detail.Plants), ("both", Detail.Leaves | Detail.Plants),
            ("water", Detail.Liquids), ("caustics", Detail.Caustics), ("smoke", Detail.Smoke), ("all", Detail.All)
        };

        private static readonly string[] Words = MakeWords();
        private static readonly CommandParameter What = new ChoiceParameter("what", Words, true);
        private static readonly CommandParameter[] Show = { What };
        private static readonly CommandParameter[] Limit = { What, new BlocksParameter() };
        private static readonly CommandParameter[] Switch = { What, new ChoiceParameter("on|off", new[]{ "on", "off" }, true) };

        public DetailCommand() : base("detail", "Shows or sets how far away things still move and have all detail.", null, Limit){ }

        public override IReadOnlyList<CommandParameter> ParametersFor(IReadOnlyList<string> words){
            if (words.Count == 0) return Limit;
            if (Is(words[0], Mark) || Is(words[0], Closed)) return Switch;
            return Is(words[0], Reset) ? Show : Limit;
        }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            if (!arguments.Has(0)) return CommandResult.Ok(State(Detail.All) + SwitchState());
            string what = arguments.Get<string>(0);
            if (Is(what, Reset)){
                DetailLimits.Reset();
                DetailLimits.Marked = false;
                FarLeaves.Closed = true;
                return CommandResult.Ok(State(Detail.All) + SwitchState());
            }

            if (Is(what, Mark) || Is(what, Closed)){
                bool mark = Is(what, Mark), on = arguments.Has(1) ? Is(arguments.Get<string>(1), "on") : !(mark ? DetailLimits.Marked : FarLeaves.Closed);
                if (mark) DetailLimits.Marked = on;
                else FarLeaves.Closed = on;
                return CommandResult.Ok(SwitchState());
            }

            Detail parts = Array.Find(Parts, p => p.Name == what).Parts;
            if (arguments.Has(1)) DetailLimits.Set(parts, arguments.Get<float>(1));
            return CommandResult.Ok(State(parts).TrimEnd());
        }

        private static string State(Detail parts){
            StringBuilder text = new();
            foreach ((string name, Detail part) in Parts){
                if ((part & (part - 1)) != 0 || (parts & part) == 0) continue; // the groups
                float blocks = DetailLimits.Get(part);
                text.Append(name).Append(' ')
                    .Append(blocks >= DetailLimits.None ? BlocksParameter.NoLimit : blocks.ToString("0.#", CultureInfo.InvariantCulture)).Append("  ");
            }

            return text.ToString();
        }

        private static string SwitchState(){
            return $"mark {(DetailLimits.Marked ? "on" : "off")}  closed {(FarLeaves.Closed ? "on" : "off")}";
        }

        private static bool Is(string word, string other) => string.Equals(word, other, StringComparison.OrdinalIgnoreCase);

        private static string[] MakeWords(){
            List<string> words = new();
            foreach ((string name, _) in Parts) words.Add(name);
            words.Add(Mark);
            words.Add(Closed);
            words.Add(Reset);
            return words.ToArray();
        }

        /// <summary>A distance in blocks, or none.</summary>
        private sealed class BlocksParameter : CommandParameter{
            public const string NoLimit = "none";
            private const int Most = 4096;
            private static readonly string[] Offered = { "32", "64", "96", "128", "160", "192", NoLimit };

            public BlocksParameter() : base("blocks", true){ }

            public override bool TryParse(string word, CommandContext context, out object value, out string error){
                value = null;
                error = null;
                if (Is(word, NoLimit)) value = DetailLimits.None;
                else if (int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out int blocks) && blocks is >= DetailLimits.Step and <= Most && blocks % DetailLimits.Step == 0)
                    value = (float)blocks;
                else error = $"<{Name}> must be a multiple of {DetailLimits.Step} up to {Most} or {NoLimit}, not '{word}'.";
                return error == null;
            }

            public override void Suggest(string prefix, CommandContext context, List<string> into){
                foreach (string offer in Offered)
                    if (offer.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) into.Add(offer);
            }
        }
    }
}
