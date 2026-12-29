using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using NUnit.Framework;

namespace Engine.Tests.EditMode{
    /// <summary>The console command detail: it shows, sets and resets the distances from which on things are drawn more simply.</summary>
    [Category(TestAreas.Engine)]
    public class DetailCommandTests{
        private CommandConsole _console;

        [SetUp]
        public void SetUp(){
            DetailLimits.Reset();
            _console = new CommandConsole(CommandRegistry.CreateWithBuiltins());
        }

        [TearDown]
        public void TearDown() => DetailLimits.Reset();

        private string Say(string line){
            _console.Submit(line);
            return _console.Lines[^1].Text;
        }

        [Test]
        public void Alone_ShowsWhatIsShipped(){
            Assert.AreEqual("leaves 64  plants 80  water none  caustics none  smoke 192  mark off  closed on", Say("detail"));
        }

        [Test]
        public void ALimit_IsSetForOnePartOrSeveral(){
            Assert.AreEqual("leaves 96", Say("detail leaves 96"));
            Assert.AreEqual(96f, FarLeaves.From);
            Assert.AreEqual("leaves 72  plants 72", Say("detail both 72"));
            Assert.AreEqual(72f, VoxelWind.PlantsFrom);
            Assert.AreEqual("leaves 48  plants 48  water 48  caustics 48  smoke 48", Say("detail all 48"));
            Assert.AreEqual("caustics none", Say("detail caustics none"));
            Assert.AreEqual("smoke 192", Say("detail smoke none"), "the smoke's own limit stays");
            Assert.AreEqual("water 48", Say("detail water"));
        }

        [Test]
        public void MarkAndClosed_AreSwitched_AndResetPutsAllBack(){
            Assert.AreEqual("mark on  closed on", Say("detail mark on"));
            Assert.IsTrue(DetailLimits.Marked);
            Assert.AreEqual("mark on  closed off", Say("detail closed"), "without on or off it turns over");
            Assert.IsFalse(FarLeaves.Closed);
            Say("detail all 30");
            Assert.AreEqual("leaves 64  plants 80  water none  caustics none  smoke 192  mark off  closed on", Say("detail reset"));
        }

        [TestCase("detail leaves 0")]
        [TestCase("detail leaves far")]
        [TestCase("detail trees 64")]
        [TestCase("detail mark maybe")]
        [TestCase("detail reset 3")]
        public void WrongWords_ChangeNothing(string line){
            Assert.IsFalse(_console.Submit(line));
            Assert.AreEqual(FarLeaves.DefaultFrom, FarLeaves.From);
            Assert.IsFalse(DetailLimits.Marked);
        }
    }
}
