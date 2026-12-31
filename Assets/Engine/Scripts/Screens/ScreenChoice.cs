using System;
using System.Globalization;
using UnityEngine;

namespace Engine.Scripts.Screens{
    /// <summary>How the game lies on the screen.</summary>
    public enum WindowMode{
        /// <summary>A window without a border over the whole monitor.</summary>
        Borderless,

        /// <summary>The game has the monitor for itself. Windows only.</summary>
        Exclusive,

        /// <summary>A window with a border whose size the player can change.</summary>
        Window
    }

    /// <summary>
    ///     What the player chose for the screen, kept as one text. The full screen mode and its size stay known while the
    ///     game is in a window, and the size of the window while it is in full screen, so that switching finds both again.
    ///     The default is borderless in the monitor's own size on the monitor the window is on.
    /// </summary>
    public struct ScreenChoice : IEquatable<ScreenChoice>{
        private const char Next = ';', Is = '=', By = 'x';

        /// <summary>In a window; else in full screen.</summary>
        public bool Windowed;

        /// <summary>Full screen means <see cref="WindowMode.Exclusive" />, not <see cref="WindowMode.Borderless" />.</summary>
        public bool Exclusive;

        /// <summary>The <see cref="MonitorInfo.Key" /> of the monitor; null or "" for the one the window is on.</summary>
        public string Monitor;

        /// <summary>The size of the picture in full screen; zero for the monitor's own.</summary>
        public Vector2Int Size;

        /// <summary>The size of the window; zero until there was one.</summary>
        public Vector2Int WindowSize;

        /// <summary>
        ///     The monitor's own size, noted for exclusive full screen: there the system reports the size it was switched to.
        /// </summary>
        public Vector2Int OwnSize;

        public WindowMode Mode{
            readonly get => Windowed ? WindowMode.Window : Exclusive ? WindowMode.Exclusive : WindowMode.Borderless;
            set{
                Windowed = value == WindowMode.Window;
                if (!Windowed) Exclusive = value == WindowMode.Exclusive;
            }
        }

        public readonly bool Equals(ScreenChoice other){
            return Windowed == other.Windowed && Exclusive == other.Exclusive && (Monitor ?? "") == (other.Monitor ?? "") &&
                   Size == other.Size && WindowSize == other.WindowSize && OwnSize == other.OwnSize;
        }

        public override readonly bool Equals(object obj) => obj is ScreenChoice other && Equals(other);
        public override readonly int GetHashCode() => HashCode.Combine(Windowed, Exclusive, Monitor ?? "", Size, WindowSize, OwnSize);

        /// <summary>As one line. The monitor comes last, because its name may hold any sign.</summary>
        public override readonly string ToString(){
            string mode = Mode.ToString(), full = (Exclusive ? WindowMode.Exclusive : WindowMode.Borderless).ToString();
            return $"mode={mode};full={full};size={Text(Size)};window={Text(WindowSize)};own={Text(OwnSize)};monitor={Monitor}";

            static string Text(Vector2Int size) => FormattableString.Invariant($"{size.x}x{size.y}");
        }

        /// <summary>Reads <see cref="ToString" />. What is missing or makes no sense stays at the default.</summary>
        public static ScreenChoice Parse(string text){
            ScreenChoice choice = default;
            string rest = text ?? "";
            while (rest.Length > 0){
                int split = rest.IndexOf(Is);
                if (split < 0) break;
                string name = rest[..split];
                rest = rest[(split + 1)..];
                if (name == "monitor"){
                    choice.Monitor = rest;
                    break;
                }

                int end = rest.IndexOf(Next);
                string value = end < 0 ? rest : rest[..end];
                rest = end < 0 ? "" : rest[(end + 1)..];
                switch (name){
                    case "mode":
                        choice.Windowed = value == nameof(WindowMode.Window);
                        break;
                    case "full":
                        choice.Exclusive = value == nameof(WindowMode.Exclusive);
                        break;
                    case "size":
                        choice.Size = SizeOf(value);
                        break;
                    case "window":
                        choice.WindowSize = SizeOf(value);
                        break;
                    case "own":
                        choice.OwnSize = SizeOf(value);
                        break;
                }
            }

            return choice;
        }

        private static Vector2Int SizeOf(string text){
            int by = text.IndexOf(By);
            return by > 0 && int.TryParse(text[..by], NumberStyles.None, CultureInfo.InvariantCulture, out int width) &&
                   int.TryParse(text[(by + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int height) &&
                   width > 0 && height > 0
                ? new Vector2Int(width, height)
                : Vector2Int.zero;
        }
    }
}
