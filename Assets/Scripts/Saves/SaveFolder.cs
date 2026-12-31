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

        /// <summary>The folder with the worlds of this run; null when nothing is to be read or written.</summary>
        internal static string Find(){
            string named = Named(Environment.GetCommandLineArgs());
            if (named != null) return Path.GetFullPath(named);
            if (AutomatedRun.Active) return null;
#if UNITY_EDITOR
            return InEditor ? EditorPath : null;
#else
            return Path.Combine(Application.persistentDataPath, "saves");
#endif
        }

        internal static string Named(string[] arguments){
            int at = Array.IndexOf(arguments, Option);
            return at >= 0 && at + 1 < arguments.Length && arguments[at + 1].Length > 0 ? arguments[at + 1] : null;
        }

#if UNITY_EDITOR
        private const string Menu = "Infinitile/Save Worlds in Play Mode", Key = "Infinitile.SaveWorldsInPlayMode";

        private static bool InEditor => UnityEditor.EditorPrefs.GetBool(Key, false);

        internal static string EditorPath => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "UserSettings", "Saves"));

        [UnityEditor.MenuItem(Menu)]
        private static void Switch(){
            UnityEditor.EditorPrefs.SetBool(Key, !InEditor);
        }

        [UnityEditor.MenuItem(Menu, true)]
        private static bool Tick(){
            UnityEditor.Menu.SetChecked(Menu, InEditor);
            return !Application.isPlaying;
        }
#endif
    }
}
