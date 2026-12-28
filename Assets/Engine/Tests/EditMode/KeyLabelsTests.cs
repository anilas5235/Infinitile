using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Controls;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Key names on other keyboards. The layouts are written down here as the files of Windows have them, the font is the
    ///     one the game writes with.
    /// </summary>
    [Category(TestAreas.UI)]
    public class KeyLabelsTests{
        // The typing keys of an English keyboard and what they type
        private const string Letters = "qwertyuiopasdfghjklzxcvbnm", Digits = "1234567890";

        private static readonly string[] SignKeys ={
            "backquote", "minus", "equals", "leftBracket", "rightBracket", "semicolon", "quote", "backslash", "comma",
            "period", "slash"
        };

        private const string Signs = "`-=[];'\\,./";

        private static readonly IEnumerable<string> TypingKeys =
            Letters.Select(c => c.ToString()).Concat(Digits.Select(c => c.ToString())).Concat(SignKeys);

        private Font _font;

        [SetUp]
        public void SetUp(){
            _font = AssetDatabase.LoadAssetAtPath<Font>("Assets/Art/Fonts/LilitaOne-Regular.ttf");
            Assert.IsNotNull(_font, "the game's font");
        }

        /// <summary>
        ///     A keyboard whose keys type these characters, in the order of the keys above; an extra key is OEM1. A key with a
        ///     word has "?" there. Two keys never have the same name, whatever the layout.
        /// </summary>
        private KeyLabels Keyboard(string letters, string digits, string signs, string extra, params (string Key, string Word)[] words){
            Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase){ { "f1", "F1" }, { "OEM2", "OEM2" } };
            if (extra != null) names["OEM1"] = extra;
            foreach ((string key, char typed) in TypingKeys.Zip(letters + digits + signs, (key, typed) => (key, typed)))
                names[key] = typed.ToString();
            foreach ((string key, string word) in words) names[key] = word;
            KeyLabels keys = new(key => names.GetValueOrDefault(key), c => KeyLabels.FontHas(_font, c));
            CollectionAssert.AllItemsAreUnique(TypingKeys.Select(keys.Name));
            return keys;
        }

        [Test]
        public void French_HasItsLetters_TheDigits_AndTheKeyBesideShift(){
            KeyLabels keys = Keyboard("azertyuiopqsdfghjklwxcvbn,", "&é\"'(-è_çà", "²)=^$mù*;:!", "<");
            Assert.AreEqual("A Z Q W M", string.Join(" ", new[]{ "q", "w", "a", "z", "semicolon" }.Select(keys.Name)));
            Assert.AreEqual(",", keys.Name("m"));
            foreach (char digit in Digits) Assert.AreEqual(digit.ToString(), keys.Name(digit.ToString()), "the digit row");
            Assert.AreEqual('&', keys.Character("1"), "what the key types is still known");
            Assert.AreEqual('É', keys.Character("2"));
            Assert.AreEqual("OEM1", keys.IsoKey());
            Assert.AreEqual("<", keys.Name("OEM1"));
            Assert.AreEqual("F1", keys.Name("f1"));
        }

        [Test]
        public void Russian_HasEnglishNames_AndEachOnlyOnce(){
            KeyLabels keys = Keyboard("йцукенгшщзфывапролдячсмить", Digits, "ё-=хъжэ\\бю.", "\\");
            string[] names = TypingKeys.Select(keys.Name).ToArray();
            CollectionAssert.AreEqual((Letters.ToUpperInvariant() + Digits + Signs).Select(c => c.ToString()), names);
            Assert.AreEqual('Й', keys.Character("q"), "what the key types is still known");
            Assert.AreEqual("F1", keys.Name("f1"));
        }

        [Test]
        public void Turkish_KeepsWhatTheFontHas(){
            KeyLabels keys = Keyboard("qwertyuıopasdfghjklzxcvbnm", Digits, "\"*-ğüşi,öç.", "<");
            Assert.AreEqual("Ü Ö Ç", string.Join(" ", new[]{ "rightBracket", "comma", "period" }.Select(keys.Name)));
            Assert.AreEqual(";", keys.Name("semicolon"), "the font has no Ş");
            Assert.AreEqual("[", keys.Name("leftBracket"), "the font has no Ğ");
            Assert.AreEqual("I", keys.Name("i"), "the i without a dot");
            Assert.AreEqual("'", keys.Name("quote"), "the i with a dot would be an I as well");
        }

        [Test]
        public void LettersTheFontLacks_AreEnglish_WhateverSignIsOnQ(){
            KeyLabels greek = Keyboard(";ςερτυθιοπασδφγηξκλζχψωβνμ", Digits, "`-=[]?'\\,./", "<", ("semicolon", "TONOS"));
            KeyLabels hebrew = Keyboard("/'קראטוןםפשדגכעיחלךזסבהנמצ", Digits, ";-=][ף,\\תץ.", "\\");
            foreach (KeyLabels keys in new[]{ greek, hebrew })
                CollectionAssert.AreEqual((Letters.ToUpperInvariant() + Digits + Signs).Select(c => c.ToString()), TypingKeys.Select(keys.Name));
        }

        /// <summary>An English name taken for one key can be what the next key types: "'", then "-", then "/".</summary>
        [Test]
        public void SameNames_GiveWayUntilEachIsThereOnce(){
            KeyLabels slovenian = Keyboard("qwertzuiopasdfghjklyxcvbnm", Digits, "?'+šđčćž,.-", "<", ("backquote", "CEDILLA"));
            Assert.AreEqual("Z Y ' - /", string.Join(" ", new[]{ "y", "z", "quote", "minus", "slash" }.Select(slovenian.Name)));
            KeyLabels hungarian = Keyboard("qwertzuiopasdfghjklyxcvbnm", "123456789ö", "0üóőúéáű,.-", "í");
            Assert.AreEqual("0 `", hungarian.Name("0") + " " + hungarian.Name("backquote"), "it types a 0 beside the 1");
        }

        [Test]
        public void WordsOfWindows_BecomeTheirSign(){
            KeyLabels spanish = Keyboard(Letters, Digits, "º'¡?+ñ?ç,.-", "<", ("leftBracket", "GRAVE"), ("quote", "AGUDO"));
            Assert.AreEqual("` ´ Ñ", string.Join(" ", new[]{ "leftBracket", "quote", "semicolon" }.Select(spanish.Name)));
            KeyLabels swedish = Keyboard(Letters, Digits, "§+?å?öä',.-", "<", ("equals", "AKUT"), ("rightBracket", "OMLJUD"));
            Assert.AreEqual("´ ¨ Å", string.Join(" ", new[]{ "equals", "rightBracket", "leftBracket" }.Select(swedish.Name)));
            KeyLabels portuguese = Keyboard(Letters, Digits, "'-=?[ç?],.;", "\\", ("leftBracket", "AGUDO"), ("quote", "TIL"));
            Assert.AreEqual("´ ~ Ç", string.Join(" ", new[]{ "leftBracket", "quote", "semicolon" }.Select(portuguese.Name)));

            KeyLabels words = new(key => key switch{
                "backquote" => "Accent circonflexe", "minus" => "CIRCUNFLEXO", "equals" => "DIERERIS", "quote" => "ACUTE/CEDILLA",
                "slash" => "SINGLE LOW-9 QUOTATION MARK", "f1" => "F1", _ => key
            }, _ => true);
            Assert.AreEqual('^', words.Character("backquote"));
            Assert.AreEqual('^', words.Character("minus"));
            Assert.AreEqual("¨ ' / F1", string.Join(" ", new[]{ "equals", "quote", "slash", "f1" }.Select(words.Name)), "an unknown word does not fit on a key");
        }

        [Test]
        public void Names_AreAskedForAgain_AfterARefresh(){
            string y = "y";
            KeyLabels keys = new(key => key == "y" ? y : key.Length == 1 ? key : null, _ => true);
            Assert.AreEqual("Y", keys.Name("y"));
            y = "ü";
            keys.Refresh();
            Assert.AreEqual("Ü", keys.Name("y"));
        }

        [Test]
        public void American_HasNoKeyBesideShift(){
            KeyLabels keys = Keyboard(Letters, Digits, Signs, "\\");
            Assert.IsNull(keys.IsoKey(), "so the picture has the long Shift and the wide Enter");
            CollectionAssert.AreEqual((Letters.ToUpperInvariant() + Digits + Signs).Select(c => c.ToString()),
                TypingKeys.Select(keys.Name));
        }

        [Test]
        public void UnknownLayout_HasEnglishNames_AndAccentsTheirSign(){
            KeyLabels none = new(_ => null, _ => true);
            Assert.AreEqual("Q 1 [", string.Join(" ", new[]{ "q", "1", "leftBracket" }.Select(none.Name)));
            Assert.AreEqual('Q', none.Character("q"));
            Assert.AreEqual('\0', none.Character("f1"));
            Assert.IsNull(none.IsoKey());

            KeyLabels german = new(key => key == "backquote" ? "Zirkumflex" : key == "equals" ? "Akut" : "Q", _ => true);
            Assert.AreEqual("^", german.Name("backquote"));
            Assert.AreEqual("´", german.Name("equals"));
        }

        [Test]
        public void GameFont_HasWesternLetters_AndNoCyrillic(){
            foreach (char c in "AZÄÖÜßÉÈÀÇÙÑŁ²§µ<>^´`¨#") Assert.IsTrue(KeyLabels.FontHas(_font, c), $"'{c}'");
            foreach (char c in "ЙФЯşĞΩ") Assert.IsFalse(KeyLabels.FontHas(_font, c), $"'{c}'");
            TestContext.WriteLine("Font.HasCharacter: " + string.Join(" ", "AЙФΩĞ語".Select(c => $"{c}={_font.HasCharacter(c)}")));
        }
    }
}
