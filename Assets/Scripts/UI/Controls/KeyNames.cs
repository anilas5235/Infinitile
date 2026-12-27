using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace UI{
    /// <summary>
    ///     Keys and buttons as the player reads them. Letters and signs have the name of the player's keyboard layout (the
    ///     key right of T is Z on a German keyboard), every other key a short English one: Windows would name those in its
    ///     own language.
    /// </summary>
    public static class KeyNames{
        private const string KeyboardPrefix = "<Keyboard>/", MousePrefix = "<Mouse>/";

        public const string LeftButton = MousePrefix + "leftButton", RightButton = MousePrefix + "rightButton",
            MiddleButton = MousePrefix + "middleButton", BackButton = MousePrefix + "backButton",
            ForwardButton = MousePrefix + "forwardButton";

        private static readonly Dictionary<string, string> Named = new(StringComparer.OrdinalIgnoreCase){
            { LeftButton, "Left" }, { RightButton, "Right" }, { MiddleButton, "Middle" }, { BackButton, "Mouse 4" },
            { ForwardButton, "Mouse 5" },
            { Key("escape"), "Esc" }, { Key("space"), "Space" }, { Key("enter"), "Enter" }, { Key("tab"), "Tab" },
            { Key("backspace"), "Backspace" }, { Key("capsLock"), "Caps" }, { Key("leftShift"), "L Shift" },
            { Key("rightShift"), "R Shift" }, { Key("leftCtrl"), "L Ctrl" }, { Key("rightCtrl"), "R Ctrl" },
            { Key("leftAlt"), "L Alt" }, { Key("rightAlt"), "R Alt" }, { Key("leftMeta"), "L Win" },
            { Key("rightMeta"), "R Win" }, { Key("contextMenu"), "Menu" }, { Key("insert"), "Ins" },
            { Key("delete"), "Del" }, { Key("home"), "Home" }, { Key("end"), "End" }, { Key("pageUp"), "PgUp" },
            { Key("pageDown"), "PgDn" }, { Key("upArrow"), "Up" }, { Key("downArrow"), "Down" },
            { Key("leftArrow"), "Left" }, { Key("rightArrow"), "Right" }, { Key("numLock"), "Num Lock" },
            { Key("scrollLock"), "Scroll Lock" }, { Key("printScreen"), "Print" }, { Key("pause"), "Pause" },
            { Key("numpadEnter"), "Num Enter" }, { Key("numpadDivide"), "Num /" }, { Key("numpadMultiply"), "Num *" },
            { Key("numpadPlus"), "Num +" }, { Key("numpadMinus"), "Num -" }, { Key("numpadPeriod"), "Num ." },
            { Key("numpadEquals"), "Num =" }
        };

        /// <summary>Keys that type nothing by themselves on some layouts; Windows calls them by a word.</summary>
        private static readonly (string Word, string Sign)[] Accents ={
            ("zirkumflex", "^"), ("circumflex", "^"), ("circonflexe", "^"), ("akut", "´"), ("acute", "´"), ("aigu", "´"),
            ("gravis", "`"), ("grave", "`"), ("tilde", "~"), ("trema", "¨"), ("tréma", "¨"), ("diaeresis", "¨"),
            ("umlaut", "¨")
        };

        /// <summary>The font that shows the names; a layout name it cannot draw gives way to the English one.</summary>
        public static Font Font{ get; set; }

        /// <summary>The path of a keyboard key by its control name ("w": the key where W is on an English keyboard).</summary>
        public static string Key(string name){
            return KeyboardPrefix + name;
        }

        /// <summary>
        ///     The path is one the player can give an action: a key other than Esc, or a mouse button. Without a keyboard
        ///     there is nothing to ask, and saved keys are believed.
        /// </summary>
        public static bool CanBind(string path){
            if (IsMouse(path)) return Named.ContainsKey(path);
            if (Keyboard.current == null) return path.StartsWith(KeyboardPrefix, StringComparison.OrdinalIgnoreCase);
            return ControlOf(path) is{ } key && CanBind(key);
        }

        /// <summary>Not Esc, which cancels, and none of the keys Windows acts on.</summary>
        public static bool CanBind(KeyControl key){
            return key.keyCode is not (UnityEngine.InputSystem.Key.Escape or UnityEngine.InputSystem.Key.LeftMeta or
                UnityEngine.InputSystem.Key.RightMeta or UnityEngine.InputSystem.Key.PrintScreen or
                UnityEngine.InputSystem.Key.None) && !key.synthetic;
        }

        public static bool IsMouse(string path){
            return path.StartsWith(MousePrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The short name of a key or button, "" for no path.</summary>
        public static string Of(string path){
            if (string.IsNullOrEmpty(path)) return "";
            if (Named.TryGetValue(path, out string name)) return name;
            name = path[(path.IndexOf('/') + 1)..];
            if (name.StartsWith("numpad", StringComparison.OrdinalIgnoreCase)) return "Num " + name[6..];
            string layout = ControlOf(path)?.displayName;
            return LayoutName(layout) ?? name.ToUpperInvariant();
        }

        private static string LayoutName(string name){
            if (string.IsNullOrWhiteSpace(name)) return null;
            foreach ((string word, string sign) in Accents)
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return sign;
            foreach (char character in name)
                if (character != ' ' && Font && !Font.HasCharacter(character)) return null;
            return name.Length == 1 ? name.ToUpperInvariant() : name;
        }

        /// <summary>The character a key types without Shift, in upper case; '\0' when it types none.</summary>
        public static char Character(string path){
            if (string.IsNullOrEmpty(path) || IsMouse(path)) return '\0';
            if (path == Key("space")) return ' ';
            string name = Of(path);
            if (name.StartsWith("Num ", StringComparison.Ordinal) && name.Length == 5) name = name[4..];
            return name.Length == 1 ? name[0] : '\0';
        }

        /// <summary>The key of a path on the keyboard in use; null when there is none.</summary>
        private static KeyControl ControlOf(string path){
            if (Keyboard.current == null || !path.StartsWith(KeyboardPrefix, StringComparison.OrdinalIgnoreCase)) return null;
            return Keyboard.current.TryGetChildControl<KeyControl>(path[KeyboardPrefix.Length..]);
        }

        /// <summary>
        ///     The extra key an ISO keyboard has beside the left Shift ("&lt;" on a German one); null when the layout has none.
        ///     An English (US) layout gives it the name of the backslash key, which is then the one that is really there.
        /// </summary>
        public static string IsoKey(){
            for (int i = 1; i <= 5; i++){
                string path = Key("OEM" + i), name = ControlOf(path)?.displayName;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("OEM", StringComparison.OrdinalIgnoreCase)) continue;
                if (name != ControlOf(Key("backslash"))?.displayName) return path;
            }

            return null;
        }

        /// <summary>A gamepad button as it stands on the pad (Xbox names).</summary>
        public static string OfPad(string path){
            string name = path[(path.IndexOf('/') + 1)..];
            return name switch{
                "leftStick" => "LS",
                "rightStick" => "RS",
                "leftStickPress" => "LS click",
                "rightStickPress" => "RS click",
                "buttonSouth" => "A",
                "buttonEast" => "B",
                "buttonWest" => "X",
                "buttonNorth" => "Y",
                "leftShoulder" => "LB",
                "rightShoulder" => "RB",
                "leftTrigger" => "LT",
                "rightTrigger" => "RT",
                "start" => "Start",
                "select" => "Select",
                _ => name
            };
        }
    }
}
