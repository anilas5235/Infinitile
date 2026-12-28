using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace Engine.Scripts.Controls{
    /// <summary>
    ///     What to write on the keys that type something. Letters and signs have the name the player's keyboard layout gives
    ///     them, the digit row is always 1 to 0 (a French keyboard types "&amp;" there), and what the font cannot draw has its
    ///     English name. Keys are control names: "q" is the key where Q is on an English keyboard.
    /// </summary>
    public sealed class KeyLabels{
        private static readonly Dictionary<string, string> EnglishSigns = new(StringComparer.OrdinalIgnoreCase){
            { "backquote", "`" }, { "minus", "-" }, { "equals", "=" }, { "leftBracket", "[" }, { "rightBracket", "]" },
            { "semicolon", ";" }, { "quote", "'" }, { "backslash", "\\" }, { "comma", "," }, { "period", "." }, { "slash", "/" }
        };

        /// <summary>Keys that type nothing by themselves on some layouts; Windows calls them by a word.</summary>
        private static readonly (string Word, string Sign)[] Accents ={
            ("zirkumflex", "^"), ("circumflex", "^"), ("circonflexe", "^"), ("akut", "´"), ("acute", "´"), ("aigu", "´"),
            ("gravis", "`"), ("grave", "`"), ("tilde", "~"), ("trema", "¨"), ("tréma", "¨"), ("diaeresis", "¨"),
            ("umlaut", "¨")
        };

        private readonly Func<char, bool> _canDraw;
        private readonly Func<string, string> _layoutName;

        /// <param name="layoutName">The name the player's layout gives a key; null when it is not known.</param>
        /// <param name="canDraw">The font that shows the names has the character.</param>
        public KeyLabels(Func<string, string> layoutName, Func<char, bool> canDraw){
            _layoutName = layoutName;
            _canDraw = canDraw;
        }

        /// <summary>
        ///     The name to show. A layout whose letters the font does not have (Russian) has English names on all these keys:
        ///     with only some, two keys could have the same one.
        /// </summary>
        public string Name(string key){
            if (IsDigit(key)) return key;
            string english = English(key);
            if (english != null && Drawn("q") == null) return english;
            return Drawn(key) ?? english ?? key.ToUpperInvariant();
        }

        /// <summary>The character the key really types without Shift, in upper case; '\0' when it types none.</summary>
        public char Character(string key){
            string name = OnLayout(key) ?? English(key);
            return name is{ Length: 1 } ? char.ToUpperInvariant(name[0]) : '\0';
        }

        /// <summary>
        ///     The extra key an ISO keyboard has beside the left Shift ("&lt;" on a German one); null when the layout has none.
        ///     An English (US) layout gives it the name of the backslash key, which is then the one that is really there.
        /// </summary>
        public string IsoKey(){
            for (int i = 1; i <= 5; i++){
                string key = "OEM" + i, name = OnLayout(key);
                if (name == null || name.StartsWith("OEM", StringComparison.OrdinalIgnoreCase)) continue;
                if (name != OnLayout("backslash")) return key;
            }

            return null;
        }

        /// <summary>
        ///     The font itself has the character. Asked of the font file, not of <see cref="Font.HasCharacter" />, which may
        ///     count the fonts of the system as well.
        /// </summary>
        public static bool FontHas(Font font, char character){
            return FontEngine.LoadFontFace(font) == FontEngineError.Success &&
                   FontEngine.TryGetGlyphIndex(character, out uint glyph) && glyph != 0;
        }

        private static bool IsDigit(string key){
            return key.Length == 1 && key[0] is >= '0' and <= '9';
        }

        /// <summary>The key's name on an English keyboard; null for a key that types nothing there or is not on it.</summary>
        private static string English(string key){
            if (EnglishSigns.TryGetValue(key, out string sign)) return sign;
            return key.Length == 1 ? key.ToUpperInvariant() : null;
        }

        private string OnLayout(string key){
            string name = _layoutName(key);
            if (string.IsNullOrWhiteSpace(name)) return null;
            foreach ((string word, string sign) in Accents)
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return sign;
            return name.Length == 1 ? name.ToUpperInvariant() : name;
        }

        /// <summary>The layout's name when the font has all of it, else null.</summary>
        private string Drawn(string key){
            string name = OnLayout(key);
            if (name == null) return null;
            foreach (char character in name)
                if (character != ' ' && !_canDraw(character)) return null;
            return name;
        }
    }
}
