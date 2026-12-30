using System;
using System.Collections.Generic;
using Engine.Scripts.Diagnostics;
using UnityEngine;

namespace Engine.Scripts.Screens{
    /// <summary>
    ///     The game's own window. The player's saved choice is asked for before the splash screen and wins over the window
    ///     Unity remembers from the last run of any kind. A start with a window on its command line, a measurement run
    ///     or a test (<see cref="AutomatedRun" />) keeps the window it has: nothing is read or saved then. In the
    ///     Editor the choices only go to a <see cref="PretendScreen" />.
    /// </summary>
    public static class GameScreen{
        private const string SaveKey = "settings.screen";

        /// <summary>Arguments of Unity's player that say how its window has to be, and those of the measurement runs.</summary>
        private static readonly string[] WindowArguments = { "-screen-", "-window-mode", "-monitor", "-popupwindow", "-parenthwnd",
            "-batchmode", GoalRunner.Flag, PerfTour.Flag, RenderProbe.Flag };

        private static ScreenSwitcher s_switcher;

        /// <summary>See <see cref="ScreenSwitcher.Changed" />.</summary>
        public static event Action Changed;

        /// <summary>See <see cref="ScreenSwitcher.Settled" />.</summary>
        public static event Action Settled;

        /// <summary>The window and what is chosen for it.</summary>
        public static ScreenSwitcher Switcher{
            get{
                if (s_switcher == null) Use(new ScreenSwitcher(OwnScreen(), null));
                return s_switcher;
            }
        }

        private static double Now => Time.realtimeSinceStartupAsDouble;

        public static void Apply(ScreenChoice choice) => Switcher.Apply(choice, Now);
        public static void Toggle() => Switcher.Toggle(Now);

        /// <summary>Works on another window from now on; a test brings its own.</summary>
        public static void Use(ScreenSwitcher switcher){
            if (s_switcher != null){
                s_switcher.Changed -= OnChanged;
                s_switcher.Settled -= OnSettled;
            }

            s_switcher = switcher;
            if (switcher == null) return;
            switcher.Changed += OnChanged;
            switcher.Settled += OnSettled;
        }

        /// <summary>The command line says how the window has to be, or that nobody plays.</summary>
        public static bool SaysWindow(IReadOnlyList<string> arguments){
            for (int i = 1; i < arguments.Count; i++) // the first is the game's own path
                foreach (string known in WindowArguments)
                    if (arguments[i].StartsWith(known, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void OnChanged() => Changed?.Invoke();
        private static void OnSettled() => Settled?.Invoke();

        private static IGameScreen OwnScreen(){
            if (!Application.isEditor) return new SystemScreen();
            Resolution own = Screen.currentResolution;
            return new PretendScreen(new Vector2Int(Mathf.Max(own.width, 1280), Mathf.Max(own.height, 720)));
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ForgetLastSession(){
            Use(null);
            Changed = null;
            Settled = null;
        }

        /// <summary>
        ///     As early as Unity lets the game touch its window. Mode and size are asked for here; what takes more steps
        ///     (another monitor, the place of a window) goes on after the splash screen, with the first <see cref="Ticker" />.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
        private static void ApplySaved(){
            if (Application.isEditor || AutomatedRun.Active || SaysWindow(Environment.GetCommandLineArgs())) return;
            Use(new ScreenSwitcher(OwnScreen(), Save));
            s_switcher.Start(ScreenChoice.Parse(PlayerPrefs.GetString(SaveKey, "")), Now);
        }

        private static void Save(ScreenChoice choice){
            PlayerPrefs.SetString(SaveKey, choice.ToString());
            PlayerPrefs.Save();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void StartTicking(){
            GameObject host = new("GameScreen"){ hideFlags = HideFlags.HideInHierarchy };
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<Ticker>();
        }

        private sealed class Ticker : MonoBehaviour{
            private void Update(){
                s_switcher?.Tick(Now);
            }

            private void OnApplicationFocus(bool has){
                s_switcher?.Focus(has);
            }

            private void OnApplicationQuit(){
                s_switcher?.Close();
            }
        }
    }
}
