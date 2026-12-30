using System.Collections.Generic;
using Engine.Scripts.Screens;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The way of the window from one choice to the next, on a screen that only pretends: monitor A has 3840 x 2160,
    ///     monitor B 1920 x 1080.
    /// </summary>
    [Category(TestAreas.UI)]
    public class ScreenSwitcherTests{
        private static readonly Vector2Int Hd = new(1920, 1080), Uhd = new(3840, 2160), Small = new(1280, 720);

        private PretendScreen _screen;
        private ScreenSwitcher _switcher;
        private List<ScreenChoice> _saved;
        private double _now;
        private int _settled;

        [SetUp]
        public void SetUp(){
            Make(new PretendScreen(Uhd, Hd));
        }

        private void Make(PretendScreen screen){
            _screen = screen;
            _saved = new List<ScreenChoice>();
            _switcher = new ScreenSwitcher(screen, _saved.Add);
            _settled = 0;
            _now = 10d;
            _switcher.Settled += () => _settled++;
        }

        /// <summary>The next start of the game, on the same PC.</summary>
        private void Restart(ScreenChoice saved){
            _screen.Calls.Clear();
            Make(_screen);
            _switcher.Start(saved, _now);
            Run();
        }

        private void Run(double seconds = 0.3d){
            for (double end = _now + seconds; _now < end;){
                _now += 0.1d;
                _switcher.Tick(_now);
            }
        }

        private void Apply(System.Func<ScreenChoice, ScreenChoice> change){
            _switcher.Apply(change(_switcher.Choice), _now);
            Run();
        }

        private void Applied(WindowMode mode) => Apply(choice => {
            choice.Mode = mode;
            return choice;
        });

        private void Applied(Vector2Int size) => Apply(choice => {
            choice.Size = size;
            return choice;
        });

        private void ToMonitor(string monitor) => Apply(choice => {
            choice.Monitor = monitor;
            return choice;
        });

        // ── The start ────────────────────────────────────────────────────────

        [Test]
        public void FirstStart_WithTheRightWindow_TouchesNothing(){
            _switcher.Start(default, _now);
            Run(2d);
            Assert.IsEmpty(_screen.Calls);
            Assert.IsEmpty(_saved);
            Assert.AreEqual(WindowMode.Borderless, _switcher.Choice.Mode);
        }

        /// <summary>What a measuring run leaves behind: Unity opens the game in its window.</summary>
        [Test]
        public void Start_InAForeignWindow_GoesBackToFullScreen(){
            _screen.Outside(WindowMode.Window, Hd, 0);
            _switcher.Start(default, _now);
            Run();
            CollectionAssert.AreEqual(new[]{ "Borderless 3840x2160" }, _screen.Calls);
        }

        [Test]
        public void Start_OnTheSavedMonitor_MovesFirst(){
            _switcher.Start(ScreenChoice.Parse("mode=Window;window=1280x720;monitor=Monitor B"), _now);
            Run();
            CollectionAssert.AreEqual(new[]{ "move 1", "Window 1280x720", "move 1 at 320,156" }, _screen.Calls);
            Assert.AreEqual(1, _switcher.Current);
            Assert.IsFalse(_switcher.Asking, "it was confirmed when it was saved");
        }

        [Test]
        public void Start_WithoutTheSavedMonitor_PlaysOnTheOther_AndFindsItAgainLater(){
            ScreenChoice saved = new(){ Monitor = "Monitor B", Exclusive = true, Size = Small };
            MonitorInfo gone = _screen.Connected[1];
            _screen.Connected.RemoveAt(1);
            Make(_screen);
            _switcher.Start(saved, _now);
            Run(3d);
            Assert.AreEqual(0, _switcher.Current);
            Assert.AreEqual(WindowMode.Exclusive, _screen.Mode);
            Assert.AreEqual("Monitor B", _switcher.Choice.Monitor, "still saved");

            _screen.Outside(WindowMode.Borderless, Uhd, 0);
            _screen.Connected.Add(gone);
            Restart(_switcher.Choice);
            Assert.AreEqual(1, _switcher.Current);
        }

        [Test]
        public void Start_WithASizeTheMonitorLacks_IsNative(){
            _screen.Outside(WindowMode.Window, Hd, 1);
            Make(_screen);
            _switcher.Start(new ScreenChoice{ Size = new Vector2Int(2560, 1440) }, _now);
            Run();
            CollectionAssert.AreEqual(new[]{ "Borderless 1920x1080" }, _screen.Calls);
        }

        /// <summary>In exclusive full screen the system says the monitor were as large as it was switched to.</summary>
        [Test]
        public void Start_InExclusive_KnowsTheMonitorsOwnSize(){
            Applied(WindowMode.Exclusive);
            _switcher.Keep();
            Applied(Hd);
            _switcher.Keep();
            ScreenChoice saved = ScreenChoice.Parse(_saved[^1].ToString());
            Assert.AreEqual(Uhd, saved.OwnSize);
            _screen.Connected[0] = new MonitorInfo("Monitor A", "Monitor A", Hd, default);
            Restart(saved);
            Assert.IsEmpty(_screen.Calls, "the window is right already");
            CollectionAssert.Contains(_switcher.Sizes(0), Uhd);
            Assert.AreEqual(Uhd, _switcher.Monitors[0].Size);
        }

        [Test]
        public void SystemWithoutExclusive_StartsBorderless(){
            _screen.HasExclusive = false;
            _switcher.Start(new ScreenChoice{ Exclusive = true }, _now);
            Run();
            Assert.AreEqual(WindowMode.Borderless, _switcher.Choice.Mode);
            Assert.IsEmpty(_screen.Calls);
        }

        /// <summary>The last run left it where nobody can take hold of it; mode, size and monitor are right.</summary>
        [Test]
        public void Start_WithTheWindowOutOfReach_PutsItInTheMiddle(){
            _screen.Outside(WindowMode.Window, Small, 0);
            _screen.Put(new Vector2Int(100, -500));
            Restart(ScreenChoice.Parse("mode=Window;window=1280x720;monitor=Monitor A"));
            CollectionAssert.AreEqual(new[]{ "move 0 at 1280,696" }, _screen.Calls);
            _screen.Put(new Vector2Int(-8, -8)); // maximised: the edges lie outside
            Restart(ScreenChoice.Parse("mode=Window;window=1280x720;monitor=Monitor A"));
            Assert.IsEmpty(_screen.Calls);
        }

        /// <summary>The start is asked for before the splash screen, and the first frame comes seconds later.</summary>
        [Test]
        public void SplashScreen_TakesNothingOffTheTimeOfAMove(){
            _screen.Delay = 6;
            _switcher.Start(ScreenChoice.Parse("mode=Borderless;monitor=Monitor B"), _now);
            _now += 8d;
            Run(3d);
            Assert.AreEqual(1, _screen.On);
            CollectionAssert.AreEqual(new[]{ "move 1" }, _screen.Calls, "it was not cut off");
        }

        /// <summary>A click on another window during the splash screen: the system gives borderless instead.</summary>
        [Test]
        public void Start_ThatLosesExclusive_TriesOnceMore(){
            _screen.Refusals = 1;
            Restart(new ScreenChoice{ Exclusive = true, Monitor = "Monitor A" });
            Run(6d);
            Assert.AreEqual(WindowMode.Exclusive, _screen.Mode);
            Assert.AreEqual(WindowMode.Exclusive, _switcher.Choice.Mode);
            CollectionAssert.AreEqual(new[]{ "Exclusive 3840x2160", "Exclusive 3840x2160" }, _screen.Calls);
        }

        // ── Keep it? ─────────────────────────────────────────────────────────

        [Test]
        public void SafeChange_IsSavedAtOnce(){
            Applied(WindowMode.Window);
            Assert.IsFalse(_switcher.Asking);
            Assert.AreEqual(new Vector2Int(2560, 1440), _screen.Size, "two thirds of the monitor");
            Assert.AreEqual(new Vector2Int(640, 336), _screen.Position, "in the middle");
            Assert.AreEqual(WindowMode.Window, _saved[^1].Mode);
            Assert.AreEqual(1, _settled);
        }

        [Test]
        public void RiskyChange_WaitsForTheAnswer_AndGoesBackByItself(){
            Applied(WindowMode.Exclusive);
            Assert.IsTrue(_switcher.Asking);
            Assert.IsEmpty(_saved, "a picture nobody has seen is not saved");
            Assert.AreEqual(15, _switcher.SecondsLeft);
            Run(10d);
            Assert.AreEqual(5, _switcher.SecondsLeft);
            Run(6d);
            Assert.IsFalse(_switcher.Asking);
            Assert.AreEqual(0, _switcher.SecondsLeft);
            Assert.AreEqual(WindowMode.Borderless, _screen.Mode);
            Assert.AreEqual(WindowMode.Borderless, _switcher.Choice.Mode);
            Assert.IsEmpty(_saved);
            Run(20d);
            Assert.IsFalse(_switcher.Asking, "going back asks nothing");
        }

        [Test]
        public void Keep_Saves(){
            Applied(Hd);
            Assert.IsTrue(_switcher.Asking);
            _switcher.Keep();
            Run(20d);
            Assert.AreEqual(Hd, _screen.Size);
            Assert.AreEqual(Hd, _saved[^1].Size);
        }

        /// <summary>The time only runs once the picture is there.</summary>
        [Test]
        public void SlowSystem_TakesNothingOffTheTime(){
            _screen.Delay = 15;
            Applied(WindowMode.Exclusive);
            Assert.IsTrue(_switcher.Busy);
            Assert.IsFalse(_switcher.Asking);
            Run(1.5d);
            Assert.IsTrue(_switcher.Asking);
            Assert.GreaterOrEqual(_switcher.SecondsLeft, 14);
        }

        [Test]
        public void SystemThatNeverAnswers_StopsNothing(){
            _screen.Delay = -1;
            Applied(WindowMode.Window);
            Run(4d);
            Assert.IsFalse(_switcher.Busy);
            _screen.Delay = 0;
            _switcher.Toggle(_now);
            Run();
            Assert.IsFalse(_switcher.Busy);
        }

        [Test]
        public void NoAnswerOnAnotherMonitor_GoesBackToTheOldOne(){
            ToMonitor("Monitor B");
            Assert.IsTrue(_switcher.Asking);
            Assert.AreEqual(Hd, _screen.Size);
            Run(16d);
            Assert.AreEqual(0, _screen.On);
            Assert.AreEqual(Uhd, _screen.Size);
            Assert.AreEqual("Monitor A", _switcher.Choice.Monitor);
        }

        [Test]
        public void SecondChange_WaitsForTheFirst(){
            Applied(WindowMode.Exclusive);
            _screen.Calls.Clear();
            Applied(Hd);
            _switcher.Toggle(_now);
            Run();
            Assert.IsEmpty(_screen.Calls);
            Assert.IsTrue(_switcher.Asking);
        }

        // ── Monitors ─────────────────────────────────────────────────────────

        [Test]
        public void ExclusiveToAnotherMonitor_LeavesTheFirstOneClean(){
            Applied(WindowMode.Exclusive);
            _switcher.Keep();
            _screen.Calls.Clear();
            ToMonitor("Monitor B");
            CollectionAssert.AreEqual(new[]{ "Borderless 3840x2160", "move 1", "Exclusive 1920x1080" }, _screen.Calls);
        }

        /// <summary>While most of a window is on the old monitor, the system still counts it there.</summary>
        [Test]
        public void LargeWindowToASmallerMonitor_ShrinksFirst([Values] bool intoFullScreen){
            Applied(WindowMode.Window);
            _screen.Outside(WindowMode.Window, new Vector2Int(3800, 1900), 0);
            Run(2d);
            _screen.Calls.Clear();
            double before = _now;
            _switcher.Apply(new ScreenChoice{ Windowed = !intoFullScreen, Monitor = "Monitor B", WindowSize = _switcher.Choice.WindowSize }, _now);
            while (_switcher.Busy && _now < before + 10d) Run(0.1d);
            Assert.Less(_now - before, 2d, "nothing had to be given up");
            Assert.AreEqual(1, _screen.On);
            StringAssert.StartsWith("Window ", _screen.Calls[0]);
            StringAssert.StartsWith("move 1 ", _screen.Calls[1]);
            Assert.IsTrue(_switcher.Asking);
            _switcher.GoBack();
            Run(1d);
            Assert.AreEqual(0, _screen.On);
            Assert.AreEqual(new Vector2Int(3800, 1900), _screen.Size, "the old window is back");
        }

        [Test]
        public void OtherMonitor_OffersItsOwnSizeUntilTheGameIsThere(){
            CollectionAssert.AreEqual(new[]{ Hd }, _switcher.Sizes(1));
            ToMonitor("Monitor B");
            _switcher.Keep();
            CollectionAssert.AreEqual(new Vector2Int[]{ Hd, new(1600, 900), Small }, _switcher.Sizes(1));
        }

        // ── F11 ──────────────────────────────────────────────────────────────

        [Test]
        public void Toggle_FindsTheWindowAndTheFullScreenAgain(){
            Applied(WindowMode.Exclusive);
            _switcher.Keep();
            Applied(Hd);
            _switcher.Keep();
            _switcher.Toggle(_now);
            Run();
            Assert.AreEqual(WindowMode.Window, _screen.Mode);
            _screen.Outside(WindowMode.Window, new Vector2Int(1500, 800), 0); // dragged, and switched at once
            _screen.Move(0, new Vector2Int(33, 44));

            _switcher.Toggle(_now);
            Run();
            Assert.AreEqual(WindowMode.Exclusive, _screen.Mode);
            Assert.AreEqual(Hd, _screen.Size);
            Assert.IsFalse(_switcher.Asking, "this picture was confirmed before");
            _switcher.Toggle(_now);
            Run();
            Assert.AreEqual(new Vector2Int(1500, 800), _screen.Size);
            Assert.AreEqual(new Vector2Int(33, 44), _screen.Position);
            Assert.AreEqual(new Vector2Int(1500, 800), _saved[^1].WindowSize);
        }

        // ── By hand ──────────────────────────────────────────────────────────

        [Test]
        public void DraggedWindow_IsSavedOnceItRests(){
            Applied(WindowMode.Window);
            int saved = _saved.Count;
            for (int i = 0; i < 20; i++){
                _screen.Outside(WindowMode.Window, new Vector2Int(1000 + i, 700), 0);
                Run(0.4d);
            }

            Assert.LessOrEqual(_saved.Count, saved + 1, "not at every step");
            Run(2d);
            Assert.AreEqual(new Vector2Int(1019, 700), _saved[^1].WindowSize);
            int rested = _saved.Count;
            Run(5d);
            Assert.AreEqual(rested, _saved.Count);
        }

        [Test]
        public void WindowDraggedToTheOtherMonitor_StaysThereInFullScreen(){
            Applied(WindowMode.Window);
            _screen.Outside(WindowMode.Window, Small, 1);
            Run(2d);
            Assert.AreEqual("Monitor B", _saved[^1].Monitor);
            _switcher.Toggle(_now);
            Run();
            Assert.AreEqual(1, _screen.On);
            Assert.AreEqual(Hd, _screen.Size);
        }

        /// <summary>Without a monitor of its own the choice stays free: the player has not moved anything.</summary>
        [Test]
        public void MonitorIsOnlyNoted_WhenTheWindowLeftOne(){
            Applied(WindowMode.Window);
            _screen.Outside(WindowMode.Window, Small, 0);
            Run(2d);
            Assert.IsTrue(string.IsNullOrEmpty(_saved[^1].Monitor), "it is still where it opened");

            _screen.Connected.RemoveAt(0); // unplugged: the system moves the window
            _screen.Outside(WindowMode.Window, new Vector2Int(1300, 720), 0);
            Run(2d);
            Assert.IsTrue(string.IsNullOrEmpty(_saved[^1].Monitor), "nobody chose the other one");
        }

        /// <summary>Windows moves the full screen picture along when a monitor is unplugged.</summary>
        [Test]
        public void FullScreenOnAnotherMonitor_FitsIt(){
            _switcher.Start(new ScreenChoice{ Monitor = "Monitor A" }, _now);
            Run();
            _screen.Outside(WindowMode.Borderless, Uhd, 1);
            Run(2d);
            CollectionAssert.AreEqual(new[]{ "Borderless 1920x1080" }, _screen.Calls);
            Assert.AreEqual("Monitor B", _switcher.Choice.Monitor);
        }

        /// <summary>Full screen can end when another window takes the focus. The player did not choose that.</summary>
        [Test]
        public void ModeChangedByTheSystem_IsShownInTheMenu_AndNotSaved(){
            Applied(WindowMode.Exclusive);
            _switcher.Keep();
            int changed = 0, saved = _saved.Count;
            _switcher.Changed += () => changed++;
            _switcher.Focus(false);
            _screen.Outside(WindowMode.Borderless, Uhd, 0);
            Run(3d);
            Assert.AreEqual(WindowMode.Borderless, _switcher.Choice.Mode, "the menu shows what is there");
            Assert.Greater(changed, 0);
            _switcher.Close();
            Assert.AreEqual(saved, _saved.Count, "the choice stays saved");
        }

        [Test]
        public void ModeChangedByTheSystem_IsTriedOnceMore_WhenThePlayerIsBack(){
            Applied(WindowMode.Exclusive);
            _switcher.Keep();
            _switcher.Focus(false);
            _screen.Outside(WindowMode.Borderless, Uhd, 0);
            _screen.Refusals = 100;
            _screen.Calls.Clear();
            Run(1d);
            Assert.IsEmpty(_screen.Calls, "not while the player is away");
            for (int i = 0; i < 8; i++){ // each try costs the focus and brings it back
                _switcher.Focus(true);
                Run(1d);
            }

            Assert.AreEqual(1, _screen.Calls.Count, "no fight with the system");
            Assert.AreEqual(WindowMode.Borderless, _switcher.Choice.Mode);
            Assert.AreEqual(WindowMode.Exclusive, _saved[^1].Mode);

            _screen.Refusals = 0;
            Run(10d);
            _switcher.Focus(true);
            Run(1d);
            Assert.AreEqual(WindowMode.Exclusive, _screen.Mode, "the next time the player comes back");
            Assert.AreEqual(WindowMode.Exclusive, _switcher.Choice.Mode);
            Assert.IsFalse(_switcher.Asking);
        }

        /// <summary>What the player does while the system's mode is there is a choice again.</summary>
        [Test]
        public void ModeChangedByTheSystem_EndsWithThePlayersNextChoice(){
            Applied(WindowMode.Exclusive);
            _switcher.Keep();
            _switcher.Focus(false);
            _screen.Outside(WindowMode.Borderless, Uhd, 0);
            Run(1d);
            _switcher.Toggle(_now);
            Run();
            Assert.AreEqual(WindowMode.Window, _screen.Mode);
            _switcher.Toggle(_now);
            Run();
            Assert.AreEqual(WindowMode.Exclusive, _screen.Mode, "the key finds the full screen the player chose");

            _screen.Outside(WindowMode.Borderless, Uhd, 0);
            Run(1d);
            Applied(WindowMode.Window);
            Assert.AreEqual(WindowMode.Window, _saved[^1].Mode);
            _switcher.Focus(true);
            Run(12d);
            Assert.AreEqual(WindowMode.Window, _screen.Mode);
        }

        [Test]
        public void ModeTakenWhileItIsAsked_GoesBack(){
            Applied(WindowMode.Exclusive);
            Assert.IsTrue(_switcher.Asking);
            _screen.Outside(WindowMode.Borderless, Uhd, 0);
            Run(1d);
            Assert.IsFalse(_switcher.Asking);
            Assert.AreEqual(WindowMode.Borderless, _switcher.Choice.Mode);
            _switcher.Close();
            Assert.IsEmpty(_saved);
        }

        [Test]
        public void Monitors_AreReadAgain_WhileTheMenuShowsThem(){
            _screen.Connected.RemoveAt(1);
            Run(2d);
            Assert.AreEqual(2, _switcher.Monitors.Count, "nobody looks");
            _switcher.Shown = true;
            Run(1d);
            Assert.AreEqual(1, _switcher.Monitors.Count);
        }

        [Test]
        public void Close_NotesTheWindowAsItIs_AndNothingUnconfirmed(){
            Applied(WindowMode.Window);
            _screen.Outside(WindowMode.Window, new Vector2Int(900, 600), 0);
            _switcher.Close();
            Assert.AreEqual(new Vector2Int(900, 600), _saved[^1].WindowSize);

            int saved = _saved.Count;
            _screen.Outside(WindowMode.Window, new Vector2Int(160, 28), 0);
            _screen.Put(new Vector2Int(-32000, -32000));
            _switcher.Close();
            Assert.AreEqual(saved, _saved.Count, "a minimised window tells nothing");

            Make(new PretendScreen(Uhd));
            Applied(Hd);
            _switcher.Close();
            Assert.IsEmpty(_saved);
        }
    }
}
