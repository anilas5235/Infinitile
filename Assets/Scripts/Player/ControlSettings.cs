using System;
using Engine.Scripts.Diagnostics;
using UnityEngine;

namespace Player{
    /// <summary>
    ///     How the player looks around and holds buttons: the look sensitivity, the inverted vertical look, and whether
    ///     sprinting and sneaking are held or switched. Kept in PlayerPrefs between runs; a measurement run or a test
    ///     (<see cref="AutomatedRun" />) plays with the shipped values and saves nothing.
    /// </summary>
    public static class ControlSettings{
        public const float MinSensitivity = 0.1f, MaxSensitivity = 2.5f, DefaultSensitivity = 1f;

        private const string SensitivityKey = "settings.lookSensitivity";
        private const string InvertKey = "settings.invertLook";
        private const string SwitchSprintKey = "settings.switchSprint";
        private const string SwitchSneakKey = "settings.switchSneak";

        private static float _sensitivity;
        private static bool _invert, _switchSprint, _switchSneak, _loaded;

        /// <summary>Sprinting or sneaking changed between held and switched: what is switched on goes off.</summary>
        public static event Action SwitchesChanged;

        /// <summary>Multiplies every turn of the view, of the mouse and of the stick.</summary>
        public static float Sensitivity{
            get{
                Load();
                return _sensitivity;
            }
            set{
                Load();
                _sensitivity = Mathf.Clamp(value, MinSensitivity, MaxSensitivity);
                if (!AutomatedRun.Active) PlayerPrefs.SetFloat(SensitivityKey, _sensitivity);
            }
        }

        /// <summary>Moving the mouse or the stick up looks down.</summary>
        public static bool InvertLook{
            get{
                Load();
                return _invert;
            }
            set{
                Load();
                _invert = value;
                SaveFlag(InvertKey, value);
            }
        }

        /// <summary>A press of the sprint button switches sprinting on or off; else the player sprints while it is held.</summary>
        public static bool SwitchSprint{
            get{
                Load();
                return _switchSprint;
            }
            set{
                Load();
                _switchSprint = value;
                SaveFlag(SwitchSprintKey, value);
                SwitchesChanged?.Invoke();
            }
        }

        /// <summary>A press of the sneak button switches sneaking on or off; else the player sneaks while it is held.</summary>
        public static bool SwitchSneak{
            get{
                Load();
                return _switchSneak;
            }
            set{
                Load();
                _switchSneak = value;
                SaveFlag(SwitchSneakKey, value);
                SwitchesChanged?.Invoke();
            }
        }

        /// <summary>A value differs from the shipped one.</summary>
        public static bool Changed => !Mathf.Approximately(Sensitivity, DefaultSensitivity) || InvertLook || SwitchSprint ||
                                      SwitchSneak;

        /// <summary>Writes the sensitivity to disk; a slider sets it many times while it is dragged.</summary>
        public static void SaveSensitivity(){
            if (!AutomatedRun.Active) PlayerPrefs.Save();
        }

        /// <summary>The shipped values again.</summary>
        public static void Reset(){
            Sensitivity = DefaultSensitivity;
            InvertLook = SwitchSprint = SwitchSneak = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ForgetLastSession(){
            _loaded = false;
            SwitchesChanged = null;
        }

        private static void Load(){
            if (_loaded) return;
            _loaded = true;
            bool saved = !AutomatedRun.Active;
            _sensitivity = saved ? Mathf.Clamp(PlayerPrefs.GetFloat(SensitivityKey, DefaultSensitivity), MinSensitivity, MaxSensitivity)
                : DefaultSensitivity;
            _invert = saved && PlayerPrefs.GetInt(InvertKey, 0) != 0;
            _switchSprint = saved && PlayerPrefs.GetInt(SwitchSprintKey, 0) != 0;
            _switchSneak = saved && PlayerPrefs.GetInt(SwitchSneakKey, 0) != 0;
        }

        private static void SaveFlag(string key, bool value){
            if (AutomatedRun.Active) return;
            PlayerPrefs.SetInt(key, value ? 1 : 0);
            PlayerPrefs.Save();
        }
    }
}
