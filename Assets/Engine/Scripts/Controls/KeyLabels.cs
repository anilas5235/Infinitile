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

        /// <summary>
        ///     Keys that type nothing by themselves on some layouts. Windows calls them by a word, in the language of the
        ///     layout and as its files spell it; a part of the word is enough. The first one is the key ' of US-International.
        /// </summary>
        private static readonly (string Word, string Sign)[] Accents ={
            ("acute/cedilla", "'"),
            ("acute", "´"), ("aigu", "´"), ("akut", "´"), ("akuut", "´"), ("agudo", "´"), ("čárka", "´"),
            ("grav", "`"), ("ircumfl", "^"), ("ircunfl", "^"), ("irconfl", "^"), ("irkumfl", "^"), ("til", "~"), ("tylda", "~"),
            ("trema", "¨"), ("treema", "¨"), ("tréma", "¨"), ("umlaut", "¨"), ("omljud", "¨"), ("tødler", "¨"),
            ("diaeresis", "¨"), ("diereris", "¨")
        };

        private readonly Func<char, bool> _canDraw;
        private readonly Func<string, string> _layoutName;
        private Dictionary<string, string> _names;

        /// <param name="layoutName">The name the player's layout gives a key; null when it is not known.</param>
        /// <param name="canDraw">The font that shows the names has the character.</param>
        public KeyLabels(Func<string, string> layoutName, Func<char, bool> canDraw){
            _layoutName = layoutName;
            _canDraw = canDraw;
        }

        /// <summary>The layout or the font is another one: the names are asked for again.</summary>
        public void Refresh(){
            _names = null;
        }

        /// <summary>The name to show.</summary>
        public string Name(string key){
            if (IsDigit(key)) return key;
            _names ??= Names();
            return _names.TryGetValue(key, out string name) ? name : Drawn(key) ?? key.ToUpperInvariant();
        }

        /// <summary>
        ///     The names of the letters and signs, each only once. A layout whose letters the font does not have (Russian,
        ///     Greek) has English names on all of them. Else a key has its English name when the font cannot draw its own, or
        ///     when another key has the same one: the Turkish i without and with a dot are both "I".
        /// </summary>
        private Dictionary<string, string> Names(){
            Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
            bool letters = Drawn("a") != null;
            foreach (string key in TypingKeys) names[key] = letters && Drawn(key) is{ } drawn ? drawn : English(key);

            // An English name can be the one another key has from the layout, so again until nothing changes
            for (bool changed = true; changed;){
                changed = false;
                Dictionary<string, int> uses = new();
                foreach (string name in names.Values) uses[name] = uses.GetValueOrDefault(name) + 1;
                foreach (string key in TypingKeys){
                    string name = names[key], english = English(key);
                    if (name == english || uses[name] == 1 && !IsDigit(name)) continue;
                    names[key] = english;
                    changed = true;
                }
            }

            return names;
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

        private static readonly string[] TypingKeys = AllTypingKeys();

        private static string[] AllTypingKeys(){
            List<string> keys = new(EnglishSigns.Keys);
            for (char letter = 'a'; letter <= 'z'; letter++) keys.Add(letter.ToString());
            return keys.ToArray();
        }

        private static bool IsDigit(string key){
            return key.Length == 1 && key[0] is >= '0' and <= '9';
        }

        /// <summary>The key's name on an English keyboard; null for a key that types nothing there or is not on it.</summary>
        private static string English(string key){
            if (EnglishSigns.TryGetValue(key, out string sign)) return sign;
            return key.Length == 1 ? key.ToUpperInvariant() : null;
        }

        /// <summary>The key's name on the player's layout, a letter in upper case; null when Windows has none or an unknown word.</summary>
        private string OnLayout(string key){
            string name = _layoutName(key);
            if (string.IsNullOrWhiteSpace(name)) return null;
            if (name == "ı") return "I";
            foreach ((string word, string sign) in Accents)
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return sign;
            if (name.Length == 1) return name.ToUpperInvariant();
            return English(key) == null ? name : null;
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
