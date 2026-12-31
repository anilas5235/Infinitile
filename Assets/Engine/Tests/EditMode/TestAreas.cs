using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     What a fixture tests. Every fixture has exactly one area as a category, and Docs/Tools/select_tests.py picks a pull
    ///     request's tests by it; it reads the areas from here. <see cref="TestAreasTests" /> fails for a fixture without one.
    ///     How to add an area: the skill unity-tests.
    /// </summary>
    internal static class TestAreas{
        public const string Prefix = "Area";

        /// <summary>Chunk data, meshing, rendering, UI, console, voxels, scheduler, tools: everything without an area of its own.</summary>
        public const string Engine = Prefix + "Engine";

        public const string Light = Prefix + "Light";

        /// <summary>Movement and collision of the player, picking, buttons.</summary>
        public const string Player = Prefix + "Player";

        /// <summary>The edge cases of the player's body. Only a rule of the file map brings them, never every code change.</summary>
        public const string Body = Prefix + "Body";

        /// <summary>What the menus work with. Only a rule of the file map brings it, never every code change.</summary>
        public const string UI = Prefix + "UI";

        /// <summary>Plants in the wind. Only a rule of the file map brings it, never every code change.</summary>
        public const string Wind = Prefix + "Wind";

        /// <summary>What a saved world stands on: edits, unloading, the world's description. Only a rule of the file map brings it, never every code change.</summary>
        public const string Saves = Prefix + "Saves";

        /// <summary>What the player carries and how it is kept. Only a rule of the file map brings it, never every code change.</summary>
        public const string Inventory = Prefix + "Inventory";

        /// <summary>The way into the game scene and its timing. Only a rule of the file map brings it, never every code change.</summary>
        public const string WorldStart = Prefix + "WorldStart";

        /// <summary>The hashes of shipped chunks: the short proof that a change left the world alone.</summary>
        public const string ChunkHash = Prefix + "ChunkHash";

        // The world. The areas differ only in which slow tests a change brings along: a change to one runs the plain tests of all.

        /// <summary>The noise graph, the terrain density, the surface rules, the settings and what holds for the whole world.</summary>
        public const string Terrain = Prefix + "Terrain";

        public const string Biomes = Prefix + "Biomes";

        /// <summary>Sea, rivers, banks and lakes.</summary>
        public const string Water = Prefix + "Water";

        /// <summary>Caves, aquifers, cave rivers, sea caves, highlights and what grows in them.</summary>
        public const string Caves = Prefix + "Caves";

        /// <summary>Strata, ores, faults, volcanoes, islands, vents and springs.</summary>
        public const string Geology = Prefix + "Geology";

        /// <summary>Plants, trees and templates.</summary>
        public const string Flora = Prefix + "Flora";

        /// <summary>The areas a type's own and inherited category attributes name.</summary>
        public static string[] Of(Type fixture){
            return fixture.GetCustomAttributes(typeof(CategoryAttribute), true).Cast<CategoryAttribute>().Select(c => c.Name)
                .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).ToArray();
        }
    }

    /// <summary>
    ///     A test of 5 s or more (<see cref="TestTiers.Slow" />): explicit, in the category Slow and in Slow plus its fixture's
    ///     area (SlowCaves), so that a run can take the slow tests of one area alone.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class SlowTestAttribute : NUnitAttribute, IApplyToTest{
        public void ApplyToTest(Test test){
            if (test.RunState is RunState.NotRunnable or RunState.Ignored) return;
            test.RunState = RunState.Explicit;
            test.Properties.Set(PropertyNames.SkipReason, "Slow: runs in the daily run, and for a change to its area");
            // A method with cases is a suite, which knows its fixture only through the method.
            Type fixture = test.TypeInfo?.Type ?? test.Method?.TypeInfo.Type;
            foreach (string category in Categories(fixture)) test.Properties.Add(PropertyNames.Category, category);
        }

        public static IEnumerable<string> Categories(Type fixture){
            yield return TestTiers.Slow;
            if (fixture == null) yield break;
            foreach (string area in TestAreas.Of(fixture)) yield return TestTiers.Slow + area.Substring(TestAreas.Prefix.Length);
        }
    }
}
