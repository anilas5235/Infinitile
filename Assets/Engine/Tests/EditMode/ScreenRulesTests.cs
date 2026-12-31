using System.Collections.Generic;
using Engine.Scripts.Screens;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     What a saved choice of the screen means on the monitors that are there, how large the HUD may get, and the
    ///     curve of the brightness.
    /// </summary>
    [Category(TestAreas.UI)]
    public class ScreenRulesTests{
        private static readonly Vector2Int Hd = new(1920, 1080), Uhd = new(3840, 2160);

        private static MonitorInfo Monitor(Vector2Int size, int taskBar = 48){
            return new MonitorInfo("A", "A", size, new RectInt(0, 0, size.x, size.y - taskBar));
        }

        // ── The saved text ───────────────────────────────────────────────────

        [Test]
        public void Choice_ComesBackFromItsText(){
            ScreenChoice[] choices ={
                default,
                new(){ Windowed = true, Exclusive = true, Monitor = "DELL; size=1x1 (HDMI) #2", WindowSize = new Vector2Int(1280, 720) },
                new(){ Exclusive = true, Monitor = "Größe=x", Size = Hd, OwnSize = Uhd }
            };
            foreach (ScreenChoice choice in choices) Assert.AreEqual(choice, ScreenChoice.Parse(choice.ToString()), choice.ToString());
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("mode")]
        [TestCase("mode=;size=x;window=-5x10;own=1e9x3;what=5")]
        [TestCase("size=99999999999x1;window=0x0;mode=window")]
        public void BrokenText_IsTheDefault(string text){
            ScreenChoice choice = ScreenChoice.Parse(text);
            Assert.AreEqual(WindowMode.Borderless, choice.Mode);
            Assert.AreEqual(default(ScreenChoice), choice);
        }

        [Test]
        public void Window_RemembersWhichFullScreenItCameFrom(){
            ScreenChoice choice = new(){ Mode = WindowMode.Exclusive };
            choice.Mode = WindowMode.Window;
            Assert.AreEqual(WindowMode.Window, choice.Mode);
            choice.Windowed = false;
            Assert.AreEqual(WindowMode.Exclusive, choice.Mode);
        }

        // ── Monitors ─────────────────────────────────────────────────────────

        [Test]
        public void Monitors_OfOneName_GetKeysOfTheirOwn(){
            List<MonitorInfo> monitors = new();
            foreach (string name in new[]{ "LG(HDMI)", "LG(HDMI)", "LG(HDMI)", "", null }) MonitorInfo.Add(monitors, name, Hd, default);
            CollectionAssert.AreEqual(new[]{ "LG(HDMI)", "LG(HDMI) #2", "LG(HDMI) #3", "", " #2" }, monitors.ConvertAll(m => m.Key));
            CollectionAssert.AreEqual(new[]{ "LG", "LG", "LG", "", "" }, monitors.ConvertAll(m => m.Name));
            Assert.AreEqual(new RectInt(0, 0, 1920, 1080), monitors[0].WorkArea, "without a work area the whole monitor is free");
        }

        [Test]
        public void SavedMonitor_IsFoundByName_AndAnUnknownOneIsWhereTheWindowIs(){
            List<MonitorInfo> monitors = new();
            MonitorInfo.Add(monitors, "A", Uhd, default);
            MonitorInfo.Add(monitors, "B", Hd, default);
            Assert.AreEqual(0, ScreenRules.Find(monitors, "A", 1));
            Assert.AreEqual(1, ScreenRules.Find(monitors, "gone", 1));
            Assert.AreEqual(1, ScreenRules.Find(monitors, null, 1));
            Assert.AreEqual(1, ScreenRules.Find(monitors, "", 7));
        }

        // ── Sizes ────────────────────────────────────────────────────────────

        [Test]
        public void OfferedSizes_HaveTheMonitorsShape_LargestFirst_EachOnce(){
            Vector2Int[] supported ={ new(640, 480), new(1280, 720), new(1280, 1024), new(1366, 768), Hd, Hd, new(1920, 1200), new(2560, 1440), Uhd, new(4096, 2160) };
            CollectionAssert.AreEqual(new Vector2Int[]{ Uhd, new(2560, 1440), Hd, new(1366, 768), new(1280, 720) },
                ScreenRules.Offered(supported, Uhd));
        }

        [Test]
        public void OfferedSizes_OfARareShape_HaveTheOtherShapesToo(){
            Vector2Int own = new(5120, 1440);
            CollectionAssert.AreEqual(new Vector2Int[]{ own, new(2560, 1440), Hd, new(1280, 1024) },
                ScreenRules.Offered(new Vector2Int[]{ new(1280, 1024), Hd, new(2560, 1440), own }, own));
            CollectionAssert.AreEqual(new[]{ own }, ScreenRules.Offered(new Vector2Int[0], own), "nothing known: its own size");
        }

        [Test]
        public void SavedSize_TheMonitorLacks_IsItsOwn(){
            Vector2Int[] offered ={ Hd, new(1280, 720) };
            Assert.AreEqual(new Vector2Int(1280, 720), ScreenRules.FullSize(new Vector2Int(1280, 720), offered, Hd));
            Assert.AreEqual(Hd, ScreenRules.FullSize(Uhd, offered, Hd));
            Assert.AreEqual(Hd, ScreenRules.FullSize(Vector2Int.zero, offered, Hd));
        }

        [Test]
        public void Window_FitsItsMonitor_AndLiesInTheMiddle(){
            Assert.AreEqual(new Vector2Int(1280, 720), ScreenRules.WindowSize(Vector2Int.zero, Monitor(Hd)));
            Vector2Int large = ScreenRules.WindowSize(new Vector2Int(3000, 2000), Monitor(Hd)); // dragged on a larger monitor
            Assert.AreEqual(1920, large.x);
            Assert.Less(large.y, 1032, "the title bar stays on the monitor");
            Assert.AreEqual(ScreenRules.SmallestWindow, ScreenRules.WindowSize(new Vector2Int(10, 10), Monitor(Hd)));

            MonitorInfo bar = new("A", "A", Hd, new RectInt(100, 50, 1820, 1030)); // a task bar at the left and one at the top
            Assert.AreEqual(new Vector2Int(100 + 270, 50 + 155), ScreenRules.Middle(new Vector2Int(1280, 720), bar));
        }

        [TestCase(100, 100, true)]
        [TestCase(-1000, 100, true)]
        [TestCase(-1260, 100, false)]
        [TestCase(1900, 100, false)]
        [TestCase(100, -40, false)]
        [TestCase(100, 1020, false)]
        public void Window_CanBeTakenHoldOf(int x, int y, bool can){
            Assert.AreEqual(can, ScreenRules.Reachable(new Vector2Int(x, y), new Vector2Int(1280, 720), Monitor(Hd)));
        }

        [Test]
        public void OnlyChangesThatMayLeaveNoPicture_Ask(){
            ScreenChoice borderless = default, window = new(){ Windowed = true }, exclusive = new(){ Exclusive = true };
            ScreenChoice small = new(){ Size = Hd }, smallExclusive = new(){ Exclusive = true, Size = Hd };
            Assert.IsFalse(ScreenRules.Risky(borderless, window, false));
            Assert.IsFalse(ScreenRules.Risky(exclusive, window, false));
            Assert.IsFalse(ScreenRules.Risky(window, borderless, false));
            Assert.IsFalse(ScreenRules.Risky(exclusive, borderless, false));
            Assert.IsFalse(ScreenRules.Risky(small, borderless, false), "back to the monitor's own size");
            Assert.IsTrue(ScreenRules.Risky(borderless, exclusive, false));
            Assert.IsTrue(ScreenRules.Risky(borderless, small, false));
            Assert.IsTrue(ScreenRules.Risky(exclusive, smallExclusive, false));
            Assert.IsTrue(ScreenRules.Risky(window, window, true), "another monitor, which may be off");
        }

        // ── The command line ─────────────────────────────────────────────────

        [Test]
        public void WindowOnTheCommandLine_Wins(){
            Assert.IsFalse(GameScreen.SaysWindow(new[]{ "Infinitile.exe" }));
            Assert.IsFalse(GameScreen.SaysWindow(new[]{ "-screen-width.exe", "-logFile", "x.log", "-force-d3d12" }));
            foreach (string argument in new[]{ "-screen-width", "-screen-height", "-screen-fullscreen", "-Screen-Quality", "-window-mode", "-monitor",
                         "-popupwindow", "-batchmode", "-goalrun", "-perftour", "-renderprobe" })
                Assert.IsTrue(GameScreen.SaysWindow(new[]{ "Infinitile.exe", "-logFile", "x.log", argument, "1" }), argument);
        }

        // ── HUD and brightness ───────────────────────────────────────────────

        [Test]
        public void HudScale_IsExactlyOneAtTheDefault_AndLeavesTheInventoryItsRoom(){
            Vector2[] screens ={ new(1280, 720), new(1024, 768), new(1280, 1024), new(1920, 1080), new(2560, 1080), new(3840, 2160), new(5120, 1440) };
            foreach (Vector2 screen in screens){
                Assert.AreEqual(1f, HudScale.For(HudScale.Normal, screen), $"{screen}");
                Assert.AreEqual(0.8f, HudScale.For(0, screen), $"{screen}");
                float large = HudScale.For(2, screen);
                Assert.That(large, Is.InRange(1f, 1.25f), $"{screen}");
                Vector2 room = screen / (Mathf.Sqrt(screen.x / 1920f * (screen.y / 1080f)) * large);
                Assert.IsTrue(large == 1f || room.x >= 1499f && room.y >= 863f, $"{screen}: {room} left");
            }

            Assert.AreEqual(1.25f, HudScale.For(2, new Vector2(1280, 720)), 0.001f);
            Assert.AreEqual(1.25f, HudScale.For(99, new Vector2(3840, 2160)), 0.001f, "a saved step that is gone");
            Assert.AreEqual(1.25f, HudScale.For(2, Vector2.zero), "no screen yet");
        }

        [Test]
        public void Brightness_RunsEvenlyRoundNoCurveAtAll(){
            Assert.AreEqual(0f, PictureBrightness.GammaOffset(PictureBrightness.Default));
            float last = float.MinValue;
            for (int percent = PictureBrightness.Min; percent <= PictureBrightness.Max; percent += PictureBrightness.Step){
                float offset = PictureBrightness.GammaOffset(percent);
                Assert.Greater(offset, last, $"{percent} %");
                Assert.Greater(offset, -1f, "a curve that exists");
                Assert.AreEqual(1f, (1f + offset) * (1f + PictureBrightness.GammaOffset(200 - percent)), 0.001f, "as far down as up");
                last = offset;
            }

            Assert.AreEqual(last, PictureBrightness.GammaOffset(1000));
        }
    }
}
