using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>The console command detail: it shows, sets and resets the distances from which on things are drawn more simply.</summary>
    [Category(TestAreas.Engine)]
    public class DetailCommandTests{
        private CommandConsole _console;

        [SetUp]
        public void SetUp(){
            AllShipped();
            _console = new CommandConsole(CommandRegistry.CreateWithBuiltins());
        }

        [TearDown]
        public void TearDown() => AllShipped();

        private static void AllShipped(){
            DetailLimits.Reset();
            DetailLimits.Marked = false;
            FarLeaves.Closed = true;
        }

        private string Say(string line){
            _console.Submit(line);
            return _console.Lines[^1].Text;
        }

        [Test]
        public void Alone_ShowsWhatIsShipped(){
            Assert.AreEqual("leaves 64  plants 128  water 64  caustics 128  smoke 192  mark off  closed on", Say("detail"));
        }

        [Test]
        public void ALimit_IsSetForOnePartOrSeveral(){
            Assert.AreEqual("leaves 96", Say("detail leaves 96"));
            Assert.AreEqual(96f, DetailLimits.Leaves);
            Assert.AreEqual("leaves 160  plants 160", Say("detail both 160"));
            Assert.AreEqual(160f, DetailLimits.Plants);
            Assert.AreEqual("leaves 32  plants 32  water 32  caustics 32  smoke 32", Say("detail all 32"));
            Assert.AreEqual("caustics none", Say("detail caustics none"));
            Assert.AreEqual("water 32", Say("detail water"));
        }

        [Test]
        public void MarkAndClosed_AreSwitched_AndResetPutsAllBack(){
            Assert.AreEqual("mark on  closed on", Say("detail mark on"));
            Assert.IsTrue(DetailLimits.Marked);
            Assert.IsTrue(Shader.IsKeywordEnabled(DetailLimits.MarkKeyword));
            Assert.AreEqual("mark on  closed off", Say("detail closed"), "without on or off it turns over");
            Assert.IsFalse(FarLeaves.Closed);
            Say("detail all 32");
            Assert.AreEqual("leaves 64  plants 128  water 64  caustics 128  smoke 192  mark off  closed on", Say("detail reset"));
        }

        [TestCase("detail leaves 0")]
        [TestCase("detail leaves far")]
        [TestCase("detail leaves 80")]
        [TestCase("detail trees 64")]
        [TestCase("detail mark maybe")]
        [TestCase("detail reset 3")]
        public void WrongWords_ChangeNothing(string line){
            Assert.IsFalse(_console.Submit(line));
            Assert.AreEqual(DetailLimits.Shipped(Detail.Leaves), DetailLimits.Leaves);
            Assert.IsFalse(DetailLimits.Marked);
        }

        [Test]
        public void ShippedLimits_AreWholePartitions(){
            foreach (Detail part in new[]{ Detail.Leaves, Detail.Plants, Detail.Liquids, Detail.Caustics, Detail.Smoke })
                Assert.AreEqual(0f, DetailLimits.Shipped(part) % DetailLimits.Step, part.ToString());
            Assert.AreEqual(VoxelConstants.PartitionWidth, DetailLimits.Step);
            Assert.IsFalse(Shader.IsKeywordEnabled(DetailLimits.MarkKeyword), "nothing left the marks on");
        }
    }
}
