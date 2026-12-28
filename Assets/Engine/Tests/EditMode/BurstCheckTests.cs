using Engine.Editor.Performance;
using NUnit.Framework;

namespace Engine.Tests.EditMode{
    /// <summary>Burst errors stay silent in the Editor and switch Burst off for every job; this fails when that has happened.</summary>
    [Category(TestAreas.Engine)]
    public class BurstCheckTests{
        [Test]
        public void Jobs_RunAsBurstCode(){
            Assert.IsTrue(BurstCheck.JobsRunCompiled(), "jobs run managed: look for 'Burst error' in the Editor log, or Burst is switched off (Jobs > Burst)");
        }
    }
}
