using Engine.Scripts.Commands;
using Engine.Scripts.Diagnostics;
using UnityEngine;

namespace UI{
    /// <summary>
    ///     Keeps the console's history and marks in PlayerPrefs between runs. A measurement run or a test
    ///     (<see cref="AutomatedRun" />) neither loads nor saves them.
    /// </summary>
    public sealed class ConsoleStore : ICommandStorage{
        public string Load(string key){
            return AutomatedRun.Active || !PlayerPrefs.HasKey(key) ? null : PlayerPrefs.GetString(key);
        }

        public void Save(string key, string value){
            if (AutomatedRun.Active) return;
            PlayerPrefs.SetString(key, value ?? "");
            PlayerPrefs.Save();
        }
    }
}
