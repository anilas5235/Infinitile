using System.IO;
using Engine.Scripts.Commands;
using Engine.Scripts.Shots;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Shot lists (DEC-899): reading the JSON, the defaults and how inner values win, orbits around a target, the
    ///     file names, and the errors that name the place in the list. Also the shipped lists in Docs/Tools/shots,
    ///     which must all read.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class ShotListTests{
        private static ShotList Parse(string json){
            Assert.IsTrue(ShotList.TryParse(json, out ShotList list, out string error), error);
            return list;
        }

        private static string Error(string json){
            Assert.IsFalse(ShotList.TryParse(json, out _, out string error), "the list should not read");
            return error;
        }

        [Test]
        public void SingleShots_ReadWithDefaults(){
            ShotList list = Parse(@"{ ""name"": ""tour"", ""seed"": 1337,
                ""spots"": [ { ""name"": ""a"", ""shots"": [ { ""name"": ""wide"", ""pos"": [1, 2, 3], ""yaw"": 90, ""pitch"": 10 },
                                                          { ""pos"": [4, 5, 6] } ] } ] }");
            Assert.AreEqual("tour", list.Name);
            Assert.AreEqual(1337, list.Seed);
            Assert.AreEqual(ShotList.DefaultWidth, list.Width);
            Assert.AreEqual(ShotList.DefaultHeight, list.Height);
            Assert.AreEqual(2, list.Shots.Count);

            PlannedShot wide = list.Shots[0];
            Assert.AreEqual("wide", wide.Name);
            Assert.AreEqual("a/wide.png", wide.File);
            Assert.AreEqual(new Vector3(1, 2, 3), wide.Eye);
            Assert.AreEqual(90f, wide.Yaw);
            Assert.AreEqual(10f, wide.Pitch);
            Assert.AreEqual(ShotList.DefaultTime, wide.Time, "noon unless the list says otherwise");
            Assert.AreEqual(ShotList.DefaultFov, wide.Fov, "the camera's own field of view");
            Assert.IsFalse(wide.Hud);

            Assert.AreEqual("s02", list.Shots[1].Name, "an unnamed shot is numbered");
            Assert.AreEqual(new Vector3(1, 2, 3), list.Spots[0].At, "the spot waits at its first shot");
        }

        [Test]
        public void InnerValuesWin_ListSpotShot(){
            ShotList list = Parse(@"{ ""width"": 960, ""height"": 540, ""defaults"": { ""time"": 8, ""fov"": 60 },
                ""spots"": [ { ""name"": ""a"", ""at"": [0, 200, 0], ""defaults"": { ""time"": 18 },
                               ""shots"": [ { ""pos"": [0, 0, 0] }, { ""pos"": [0, 0, 0], ""time"": 6, ""hud"": true, ""fov"": 90 } ] },
                             { ""name"": ""b"", ""shots"": [ { ""pos"": [9, 9, 9] } ] } ] }");
            Assert.AreEqual(960, list.Width);
            Assert.AreEqual(540, list.Height);
            Assert.AreEqual(new Vector3(0, 200, 0), list.Spots[0].At);
            Assert.AreEqual(18f, list.Shots[0].Time, "the spot's default over the list's");
            Assert.AreEqual(60f, list.Shots[0].Fov);
            Assert.AreEqual(6f, list.Shots[1].Time, "the shot's own over the spot's");
            Assert.AreEqual(90f, list.Shots[1].Fov);
            Assert.IsTrue(list.Shots[1].Hud);
            Assert.AreEqual(8f, list.Shots[2].Time, "the next spot starts from the list's defaults");
            Assert.AreEqual(1, list.Shots[2].Spot);
        }

        [Test]
        public void Orbit_LooksAtTheTarget_FromTheDistance(){
            Vector3 target = new(100, 80, -40);
            ShotList list = Parse(@"{ ""spots"": [ { ""name"": ""o"", ""orbit"": { ""target"": [100, 80, -40], ""distance"": 50,
                ""yaws"": 8, ""pitches"": [12, 45] } } ] }");
            Assert.AreEqual(16, list.Shots.Count, "8 yaws × 2 pitches");
            Assert.AreEqual("orbit_y000_p12", list.Shots[0].Name);
            Assert.AreEqual("orbit_y045_p12", list.Shots[1].Name);
            Assert.AreEqual("orbit_y000_p45", list.Shots[8].Name);
            foreach (PlannedShot shot in list.Shots){
                Assert.AreEqual(50f, Vector3.Distance(shot.Eye, target), 1e-3f, shot.Name);
                Vector3 forward = Quaternion.Euler(shot.Pitch, shot.Yaw, 0f) * Vector3.forward;
                Assert.Less(Vector3.Distance(shot.Eye + forward * 50f, target), 1e-3f, $"{shot.Name} looks at the target");
            }

            // yaw 0 looks to +z, so the eye stands south of the target; a positive pitch looks down, so it is above
            Assert.Less(list.Shots[0].Eye.z, target.z);
            Assert.Greater(list.Shots[0].Eye.y, target.y);
            Assert.AreEqual(list.Shots[0].Eye, list.Spots[0].At, "the spot waits at its first orbit shot");
        }

        [Test]
        public void SingleShotsAndOrbit_InOneSpot(){
            ShotList list = Parse(@"{ ""spots"": [ { ""name"": ""a"", ""shots"": [ { ""pos"": [0, 100, 0] } ],
                ""orbit"": { ""target"": [0, 90, 0], ""distance"": 10, ""yaws"": 4, ""pitch"": 30 } } ] }");
            Assert.AreEqual(5, list.Shots.Count, "the single shot, then the orbit");
            Assert.AreEqual("s01", list.Shots[0].Name);
            Assert.AreEqual(30f, list.Shots[4].Pitch);
        }

        [TestCase("not json", "not valid JSON")]
        [TestCase("[]", "must be a JSON object")]
        [TestCase("{}", "needs \"spots\"")]
        [TestCase(@"{ ""spots"": [ { ""name"": ""a"" } ] }", "spots[0]: the spot has no shots")]
        [TestCase(@"{ ""spots"": [ { ""shots"": [ { ""pos"": [1, 2] } ] } ] }", "spots[0].shots[0]: \"pos\" needs 3 numbers")]
        [TestCase(@"{ ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3], ""pitch"": 89 } ] } ] }", "spots[0].shots[0]: \"pitch\" must be -80 to 80")]
        [TestCase(@"{ ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3], ""name"": ""a b"" } ] } ] }", "may only have letters")]
        [TestCase(@"{ ""spots"": [ { ""name"": ""x"", ""shots"": [ { ""pos"": [1, 2, 3] } ] }, { ""name"": ""X"", ""shots"": [ { ""pos"": [1, 2, 3] } ] } ] }", "used twice")]
        [TestCase(@"{ ""spots"": [ { ""shots"": [ { ""name"": ""a"", ""pos"": [1, 2, 3] }, { ""name"": ""a"", ""pos"": [1, 2, 3] } ] } ] }", "used twice in the spot")]
        [TestCase(@"{ ""spots"": [ { ""orbit"": { ""target"": [1, 2, 3] } } ] }", "spots[0].orbit: needs \"distance\"")]
        [TestCase(@"{ ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3], ""hud"": 1 } ] } ] }", "\"hud\" must be true or false")]
        [TestCase(@"{ ""width"": 4, ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3] } ] } ] }", "\"width\" must be 16 to 8192")]
        [TestCase(@"{ ""seed"": 1.5, ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3] } ] } ] }", "\"seed\" must be a whole number")]
        [TestCase(@"{ ""seed"": 3000000000, ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3] } ] } ] }", "\"seed\" must be a whole number")]
        [TestCase(@"{ ""spots"": [ { ""shots"": [ { ""pos"": [1e9, 2, 3] } ] } ] }", "spots[0].shots[0]: \"pos\" must lie within")]
        [TestCase(@"{ ""spots"": [ { ""orbit"": { ""target"": [1, 2, -2e6], ""distance"": 10 } } ] }", "spots[0].orbit: \"target\" must lie within")]
        [TestCase(@"{ ""spots"": [ { ""name"": ""overview"", ""shots"": [ { ""pos"": [1, 2, 3] } ] } ] }", "taken by the sheets")]
        [TestCase(@"{ ""spots"": [ { ""name"": ""Con"", ""shots"": [ { ""pos"": [1, 2, 3] } ] } ] }", "may only have letters")]
        [TestCase(@"{ ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3], ""name"": ""com1"" } ] } ] }", "may only have letters")]
        public void BadLists_SayWhere(string json, string expected){
            StringAssert.Contains(expected, Error(json));
        }

        [Test]
        public void Seed_AboveFloatPrecision_ReadsExactly(){
            ShotList list = Parse(@"{ ""seed"": 16777217, ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3] } ] } ] }");
            Assert.AreEqual(16777217, list.Seed);
            Assert.AreEqual(-2147483648, Parse(@"{ ""seed"": -2147483648, ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3] } ] } ] }").Seed);
        }

        [TestCase("CON")]
        [TestCase("nul")]
        [TestCase("Lpt9")]
        public void DeviceNames_AreNoFileNames(string name){
            Assert.IsFalse(ShotList.IsFileName(name));
        }

        [TestCase("console")]
        [TestCase("com")]
        [TestCase("com10")]
        public void NamesLikeDevices_AreFileNames(string name){
            Assert.IsTrue(ShotList.IsFileName(name));
        }

        [Test]
        public void ShippedLists_AllRead(){
            string folder = ShotRunner.ListFolder;
            Assert.IsTrue(Directory.Exists(folder), folder);
            string[] files = Directory.GetFiles(folder, "*.json");
            Assert.IsNotEmpty(files, "Docs/Tools/shots holds at least one list");
            foreach (string file in files)
                Assert.IsTrue(ShotList.TryParse(File.ReadAllText(file), out _, out string error), $"{Path.GetFileName(file)}: {error}");
        }

        [Test]
        public void FindList_ByPathOrName(){
            string[] files = Directory.GetFiles(ShotRunner.ListFolder, "*.json");
            string name = Path.GetFileNameWithoutExtension(files[0]);
            Assert.AreEqual(Path.GetFullPath(files[0]), Path.GetFullPath(ShotRunner.FindList(name)));
            Assert.AreEqual(Path.GetFullPath(files[0]), Path.GetFullPath(ShotRunner.FindList(files[0])));
            Assert.IsNull(ShotRunner.FindList("no-such-list"));
        }

        [Test]
        public void Start_WithoutAPlayerView_DoesNotStart(){
            ShotList list = Parse(@"{ ""spots"": [ { ""shots"": [ { ""pos"": [1, 2, 3] } ] } ] }");
            CommandConsole console = new(CommandRegistry.CreateWithBuiltins());
            Assert.IsFalse(ShotRunner.Start(console.Context, list, null, "test", out string message));
            StringAssert.Contains("no player camera", message);
            Assert.IsFalse(ShotRunner.IsRunning);
        }
    }
}
