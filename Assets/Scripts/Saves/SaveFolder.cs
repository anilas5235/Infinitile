using System;
using System.IO;
using Engine.Scripts.Diagnostics;
using UnityEngine;

namespace Saves{
    /// <summary>
    ///     Where this run of the game keeps its worlds, if at all (DEC-1342). A player build uses the folder of the user; the
    ///     Editor has one of its own in the project, so it never writes into the worlds somebody plays in, and uses it only when
    ///     the menu Infinitile > Save Worlds in Play Mode is on. <c>-saves &lt;folder&gt;</c> on the command line names another
    ///     one, for a run that must not touch either. A measuring run and a test have none without it.
    /// </summary>
    internal static class SaveFolder{
        /// <summary>The start option.</summary>
        internal const string Option = "-saves";

        /// <summary>A folder in place of every other, for a test of the menu.</summary>
        internal static string ForTests{ private get; set; }

        /// <summary>The folder with the worlds of this run; null when nothing is to be read or written.</summary>
        internal static string Find(){
            return ForTests ?? Pick(Named(Environment.GetCommandLineArgs()), AutomatedRun.Active, Own);
        }

        /// <param name="named">The folder of the command line, null for none.</param>
        /// <param name="automated">A measuring run or a test.</param>
        /// <param name="own">The folder a person's worlds are in here, null when none are kept.</param>
        internal static string Pick(string named, bool automated, string own){
            if (named != null) return Path.GetFullPath(named);
            return automated ? null : own;
        }

#if UNITY_EDITOR
        private static string Own => InEditor ? EditorPath : null;
#else
        private static string Own => Path.Combine(Application.persistentDataPath, "saves");
#endif

        internal static string Named(string[] arguments){
            int at = Array.IndexOf(arguments, Option);
            return at >= 0 && at + 1 < arguments.Length && arguments[at + 1].Length > 0 ? arguments[at + 1] : null;
        }

#if UNITY_EDITOR
        private const string Menu = "Infinitile/Save Worlds in Play Mode", Key = "Infinitile.SaveWorldsInPlayMode";

        /// <summary>The tick of the menu, kept with this project's user settings: every checkout has its own.</summary>
        internal static bool InEditor{
            get => UnityEditor.EditorUserSettings.GetConfigValue(Key) == "1";
            set => UnityEditor.EditorUserSettings.SetConfigValue(Key, value ? "1" : null);
        }

        internal static string EditorPath => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "UserSettings", "Saves"));

        [UnityEditor.MenuItem(Menu)]
        private static void Switch(){
            InEditor = !InEditor;
        }

        [UnityEditor.MenuItem(Menu, true)]
        private static bool Tick(){
            UnityEditor.Menu.SetChecked(Menu, InEditor);
            return !Application.isPlaying;
        }
#endif
    }
}
