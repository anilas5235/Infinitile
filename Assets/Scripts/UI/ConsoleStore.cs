using Engine.Scripts.Commands;
using Engine.Scripts.Diagnostics;
using Saves;
using UnityEngine;

namespace UI{
    /// <summary>
    ///     Keeps the console's history and marks between runs: the marks in the folder of the saved world that is played, and
    ///     the history, which is the same for all worlds, in PlayerPrefs. Without a saved world the marks go there as well, by
    ///     the world's seed. A measurement run or a test (<see cref="AutomatedRun" />) uses no PlayerPrefs.
    /// </summary>
    public sealed class ConsoleStore : ICommandStorage{
        private static bool InWorld(string key){
            return WorldSession.Current != null && key.StartsWith(CommandMarks.KeyPrefix, System.StringComparison.Ordinal);
        }

        public string Load(string key){
            if (InWorld(key)) return WorldSession.Current.Marks;
            return AutomatedRun.Active || !PlayerPrefs.HasKey(key) ? null : PlayerPrefs.GetString(key);
        }

        public void Save(string key, string value){
            if (InWorld(key)){
                WorldSession.Current.Marks = value; // goes to the disk with the next save, which this asks for
                return;
            }

            if (AutomatedRun.Active) return;
            PlayerPrefs.SetString(key, value ?? "");
            PlayerPrefs.Save();
        }
    }
}
