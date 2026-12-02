using System;
using System.Collections.Generic;
using System.Text;
using Engine.Scripts.WorldGen.Biomes;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     locate &lt;target&gt; [count]: prints the coordinates of the nearest column of a biome, of (frozen) river water or of a cave
    ///     mouth, or of the highest peak nearby, computed from the world generator without generating chunks. With a count, up
    ///     to that many places, nearest first, at least <see cref="Separation" /> blocks apart. The
    ///     coordinates go to <c>teleport</c>.
    /// </summary>
    public sealed class LocateCommand : ConsoleCommand{
        /// <summary>The most places one call lists.</summary>
        public const int MaxCount = 10;

        /// <summary>How far apart the listed places of an area target (a biome, a river, …) lie at least, in blocks.</summary>
        public const int Separation = BiomeLocator.PlaceSeparation;

        public LocateCommand() : base("locate", "Finds the nearest biome, river, frozen river or cave mouth, or the highest peak nearby; a count lists more.",
            null, new LocateTargetParameter("target"), new NumberParameter("count", 1, MaxCount, true, true)){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            if (context.World is not ICommandLocator locator)
                return CommandResult.Fail("This world cannot locate places.");
            string target = arguments.Get<string>(0);
            Vector3 from = context.Origin;
            int count = arguments.Has(1) ? arguments.Get<int>(1) : 1;
            if (count == 1){
                if (!locator.Locate(target, from, out Vector3Int at, out string error)) return CommandResult.Fail(error);
                return CommandResult.Ok($"{target} at {at.x} {at.y} {at.z} ({Distance(from, at):0} blocks away).");
            }

            List<Vector3Int> places = new();
            if (!locator.Locate(target, from, count, places, out string manyError) || places.Count == 0)
                return CommandResult.Fail(manyError ?? $"No {target} found.");
            StringBuilder text = new();
            text.Append(places.Count == 1 ? $"1 {target} place:" : $"{places.Count} {target} places, nearest first:");
            for (int i = 0; i < places.Count; i++){
                Vector3Int at = places[i];
                text.Append('\n').Append(i + 1).Append(". ").Append($"{at.x} {at.y} {at.z} ({Distance(from, at):0} blocks away)");
            }

            return CommandResult.Ok(text.ToString());
        }

        /// <summary>Distance across the ground (x and z).</summary>
        internal static float Distance(Vector3 from, Vector3 to){
            return Mathf.Sqrt((to.x - from.x) * (to.x - from.x) + (to.z - from.z) * (to.z - from.z));
        }
    }

    /// <summary>
    ///     goto &lt;target&gt;: finds the place the way <see cref="LocateCommand" /> does and teleports the player there, feet in
    ///     the middle of the found block; a mark's name goes to the mark (<see cref="MarkCommand" />).
    /// </summary>
    public sealed class GotoCommand : ConsoleCommand{
        public GotoCommand() : base("goto", "Teleports to a mark, or to the nearest biome, river, frozen river or cave mouth, or the highest peak nearby.", null,
            new PlaceParameter("target")){ }

        public override CommandResult Execute(CommandContext context, CommandArguments arguments){
            if (context.Player == null) return CommandResult.Fail("There is no player to teleport.");
            Place place = arguments.Get<Place>(0);
            Vector3 from = context.Origin;
            if (place.IsMark){
                context.Teleport(place.Feet);
                return CommandResult.Ok($"Teleported to mark {place.Name} at {TeleportCommand.Format(place.Feet)} ({LocateCommand.Distance(from, place.Feet):0} blocks).");
            }

            if (context.World is not ICommandLocator locator) return CommandResult.Fail("This world cannot locate places.");
            if (!locator.Locate(place.Name, from, out Vector3Int at, out string error)) return CommandResult.Fail(error);
            Vector3 feet = new(at.x + .5f, Mathf.Min(at.y, TeleportCommand.MaxY), at.z + .5f);
            context.Teleport(feet);
            return CommandResult.Ok($"Teleported to {place.Name} at {at.x} {at.y} {at.z} ({LocateCommand.Distance(from, feet):0} blocks).");
        }
    }

    /// <summary>A target of <see cref="LocateCommand" /> (case ignored); the value is the target as the world names it.</summary>
    public sealed class LocateTargetParameter : CommandParameter{
        public LocateTargetParameter(string name) : base(name){ }

        public override bool TryParse(string word, CommandContext context, out object value, out string error){
            value = null;
            if (context?.World is not ICommandLocator locator){
                error = "This world cannot locate places.";
                return false;
            }

            if (TryFind(locator, word, out string target)){
                value = target;
                error = null;
                return true;
            }

            error = $"Unknown target '{word}'. Known: {string.Join(", ", locator.LocateTargets)}.";
            return false;
        }

        public override void Suggest(string prefix, CommandContext context, List<string> into){
            if (context?.World is not ICommandLocator locator) return;
            foreach (string target in locator.LocateTargets)
                if (target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    into.Add(target);
        }

        /// <summary>The target as the locator names it, case ignored.</summary>
        internal static bool TryFind(ICommandLocator locator, string word, out string target){
            foreach (string known in locator.LocateTargets)
                if (string.Equals(known, word, StringComparison.OrdinalIgnoreCase)){
                    target = known;
                    return true;
                }

            target = null;
            return false;
        }
    }

    /// <summary>Where <see cref="GotoCommand" /> goes: a locate target, or a mark with its feet position.</summary>
    public readonly struct Place{
        public readonly string Name;
        public readonly bool IsMark;
        public readonly Vector3 Feet;

        public Place(string name, bool isMark, Vector3 feet){
            Name = name;
            IsMark = isMark;
            Feet = feet;
        }
    }

    /// <summary>A locate target or, after them, a mark (case ignored); the value is a <see cref="Place" />.</summary>
    public sealed class PlaceParameter : CommandParameter{
        public PlaceParameter(string name) : base(name){ }

        public override bool TryParse(string word, CommandContext context, out object value, out string error){
            value = null;
            ICommandLocator locator = context?.World as ICommandLocator;
            if (locator != null && LocateTargetParameter.TryFind(locator, word, out string target)){
                value = new Place(target, false, default);
                error = null;
                return true;
            }

            CommandMarks marks = context?.Console?.Marks;
            int seed = MarkCommand.SeedOf(context);
            if (marks != null && marks.TryGet(seed, word, out Vector3 feet)){
                value = new Place(MarkName(marks, seed, word), true, feet);
                error = null;
                return true;
            }

            List<string> known = new();
            if (locator != null) known.AddRange(locator.LocateTargets);
            if (marks != null) known.AddRange(marks.Names(seed));
            if (locator == null && known.Count == 0){
                error = "This world cannot locate places, and there are no marks.";
                return false;
            }

            error = $"Unknown target or mark '{word}'. Known: {string.Join(", ", known)}.";
            return false;
        }

        public override void Suggest(string prefix, CommandContext context, List<string> into){
            if (context?.World is ICommandLocator locator)
                foreach (string target in locator.LocateTargets)
                    if (target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        into.Add(target);
            MarkCommand.SuggestMarks(prefix, context, into);
        }

        private static string MarkName(CommandMarks marks, int seed, string word){
            foreach (string name in marks.Names(seed))
                if (string.Equals(name, word, StringComparison.OrdinalIgnoreCase))
                    return name;
            return word;
        }
    }
}
