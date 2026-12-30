using System;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Screens;
using UnityEngine;

namespace UI{
    /// <summary>
    ///     How the player sees the game: the field of view, the brightness of the picture and the size of the HUD, the
    ///     menus and their text. Kept in PlayerPrefs between runs; a measurement run or a test (<see cref="AutomatedRun" />)
    ///     starts with the shipped values and saves nothing. The window itself is in <see cref="GameScreen" />.
    /// </summary>
    public static class ViewSettings{
        /// <summary>Degrees from the lower to the upper edge of the picture; the default is the camera's in the scene.</summary>
        public const int MinFieldOfView = 60, MaxFieldOfView = 100, DefaultFieldOfView = 60;

        private const string FieldOfViewKey = "settings.fieldOfView", BrightnessKey = "settings.brightness", HudSizeKey = "settings.hudSize";

        private static int _fieldOfView, _hudSize;
        private static bool _loaded;

        /// <summary>Another size of the HUD was picked.</summary>
        public static event Action HudSizeChanged;

        public static int FieldOfView{
            get{
                Load();
                return _fieldOfView;
            }
            set{
                Load();
                _fieldOfView = Mathf.Clamp(value, MinFieldOfView, MaxFieldOfView);
                Keep(FieldOfViewKey, _fieldOfView);
                Camera camera = Camera.main;
                if (camera) camera.fieldOfView = _fieldOfView;
            }
        }

        /// <summary>In percent, see <see cref="PictureBrightness" />.</summary>
        public static int Brightness{
            get => PictureBrightness.Percent;
            set{
                PictureBrightness.Set(value);
                Keep(BrightnessKey, PictureBrightness.Percent);
            }
        }

        /// <summary>One of <see cref="HudScale.Steps" />.</summary>
        public static int HudSize{
            get{
                Load();
                return _hudSize;
            }
            set{
                Load();
                _hudSize = Mathf.Clamp(value, 0, HudScale.Steps.Length - 1);
                Keep(HudSizeKey, _hudSize);
                HudSizeChanged?.Invoke();
            }
        }

        /// <summary>The saved view at start. At the shipped values nothing is touched.</summary>
        public static void ApplyAtStart(){
            if (AutomatedRun.Active) return;
            Load();
            Camera camera = Camera.main;
            if (_fieldOfView != DefaultFieldOfView && camera) camera.fieldOfView = _fieldOfView;
            PictureBrightness.Set(PlayerPrefs.GetInt(BrightnessKey, PictureBrightness.Default));
        }

        /// <summary>Writes the values to disk; a slider sets one many times while it is dragged.</summary>
        public static void Save(){
            if (!AutomatedRun.Active) PlayerPrefs.Save();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ForgetLastSession(){
            _loaded = false;
            HudSizeChanged = null;
        }

        private static void Load(){
            if (_loaded) return;
            _loaded = true;
            bool saved = !AutomatedRun.Active;
            _fieldOfView = saved
                ? Mathf.Clamp(PlayerPrefs.GetInt(FieldOfViewKey, DefaultFieldOfView), MinFieldOfView, MaxFieldOfView)
                : DefaultFieldOfView;
            _hudSize = saved ? Mathf.Clamp(PlayerPrefs.GetInt(HudSizeKey, HudScale.Normal), 0, HudScale.Steps.Length - 1) : HudScale.Normal;
        }

        private static void Keep(string key, int value){
            if (!AutomatedRun.Active) PlayerPrefs.SetInt(key, value);
        }
    }
}
