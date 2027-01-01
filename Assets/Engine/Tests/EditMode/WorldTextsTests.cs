using System;
using NUnit.Framework;
using UI;

namespace Engine.Tests.EditMode{
    /// <summary>How the menu writes days, play times and blocks.</summary>
    [Category(TestAreas.UI)]
    public class WorldTextsTests{
        private static readonly DateTime Now = new(2027, 1, 1, 0, 30, 0);

        [TestCase(2027, 1, 1, 0, 5, "Today, 00:05")]
        [TestCase(2026, 12, 31, 23, 50, "Yesterday, 23:50")]
        [TestCase(2026, 12, 30, 23, 50, "30 Dec 2026")]
        [TestCase(2027, 1, 2, 9, 0, "2 Jan 2027")]
        public void TheDayItWasPlayed(int year, int month, int day, int hour, int minute, string text){
            Assert.AreEqual(text, WorldTexts.Played(new DateTime(year, month, day, hour, minute, 0), Now));
        }

        [TestCase(0, "Less than a minute")]
        [TestCase(-5, "Less than a minute")]
        [TestCase(59.9, "Less than a minute")]
        [TestCase(60, "1 min")]
        [TestCase(3600, "1 h")]
        [TestCase(43500, "12 h 5 min")]
        public void ThePlayTime(double seconds, string text){
            Assert.AreEqual(text, WorldTexts.Duration(seconds));
        }

        [TestCase("std:MarbleStairs", "Marble stairs")]
        [TestCase("Torch", "Torch")]
        [TestCase("mod:TNTBlock", "Tntblock")]
        [TestCase("std:", "")]
        public void ABlocksName(string full, string text){
            Assert.AreEqual(text, WorldTexts.Block(full));
        }
    }
}
