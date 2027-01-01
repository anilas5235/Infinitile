using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.World.Saves;
using Engine.Scripts.WorldGen;
using NUnit.Framework;
using Unity.Mathematics;
using Player;
using Saves;
using UnityEngine;
using UnityEngine.TestTools;
using Mode = Player.PlayerControllerManager.MovementMode;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The files of a saved world, in a folder of the test's own: what is written comes back, a write that breaks off or a
    ///     damaged file costs nothing, and nothing is written over what this version cannot read.
    /// </summary>
    [Category(TestAreas.Saves)]
    public class WorldSessionTests{
        private string _saves;

        [SetUp]
        public void MakeFolder(){
            _saves = Path.Combine(Path.GetTempPath(), "infinitile-tests-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void RemoveFolder(){
            WorldSession.VersionForTests = null;
            if (Directory.Exists(_saves)) Directory.Delete(_saves, true);
        }

        private static readonly PlayerPose Pose = new(){ Feet = new Vector3(-40.25f, 141.5f, 8000.125f), Yaw = 132f, Pitch = -12.5f, Mode = Mode.Flying };

        private WorldSession Saved(string name = "My Island!", int seed = -77){
            WorldSession session = WorldSession.Create(_saves, name, seed);
            session.SetSpawn(new Vector3(-10.5f, 140f, 424.5f));
            session.Remember(Pose);
            session.Remember(14.25f, 90.5);
            session.Marks = "home 1 2 3";
            Assert.IsTrue(session.Save(), session.Problem);
            return session;
        }

        // ── There and back ───────────────────────────────────────────────────

        [Test]
        public void ASavedWorldComesBackAsItWas(){
            WorldSession saved = Saved();
            StringAssert.IsMatch("^my-island-[0-9a-f]{4}$", Path.GetFileName(saved.Folder));
            WorldSession read = WorldSession.Open(saved.Folder);
            Assert.AreEqual("My Island!", read.Name);
            Assert.AreEqual(-77, read.Seed);
            Assert.AreEqual(saved.World.id, read.World.id);
            Assert.AreEqual(saved.World.created, read.World.created);
            Assert.AreEqual(14.25f, read.World.timeOfDay);
            Assert.AreEqual(90.5, read.World.playTimeSeconds);
            Assert.AreEqual(Application.version, read.World.gameVersion.created);
            Assert.AreEqual(Application.version, read.World.gameVersion.lastSaved);
            Assert.AreEqual(WorldGenerators.Density, read.World.generator.name);
            Assert.AreEqual(new Vector3(-10.5f, 140f, 424.5f), read.World.SpawnFeet);
            Assert.AreEqual("home 1 2 3", read.Marks);
            Assert.AreEqual(Pose.Feet, read.Player?.Feet);
            Assert.AreEqual(Pose.Yaw, read.Player?.Yaw);
            Assert.AreEqual(Pose.Pitch, read.Player?.Pitch);
            Assert.AreEqual(Pose.Mode, read.Player?.Mode);
            Assert.IsEmpty(Directory.GetFiles(saved.Folder, "*" + SafeFile.Temporary), "nothing half written is left");
        }

        /// <summary>The place is the chunk and the rest in it, so a place far out loses nothing in the text.</summary>
        [Test]
        public void ThePlaceIsTheChunkAndTheRestInIt(){
            PlayerFile file = PlayerFile.From(Pose);
            CollectionAssert.AreEqual(new[]{ -2, 250 }, file.chunk);
            CollectionAssert.AreEqual(new[]{ 23.75f, 141.5f, 0.125f }, file.position);
        }

        [Test]
        public void TheLastPlayedWorldIsOpened_AndTheFirstOneIsWorld1(){
            WorldSession first = WorldSession.OpenLastOrCreate(_saves, 1337, out bool created);
            Assert.IsTrue(created);
            Assert.AreEqual(WorldSession.DefaultName, first.Name);
            Assert.AreEqual(1337, first.Seed);
            Assert.IsFalse(Directory.Exists(_saves), "nothing is on the disk before the first save");
            Assert.IsTrue(first.Save());
            WorldSession second = Saved();
            string path = Path.Combine(first.Folder, WorldSession.WorldName);
            File.WriteAllText(path, Regex.Replace(File.ReadAllText(path), "\"lastPlayed\": \"[^\"]*\"", "\"lastPlayed\": \"2999-01-01T00:00:00Z\""));
            WorldSession last = WorldSession.OpenLastOrCreate(_saves, 5, out created);
            last.Release();
            Assert.AreEqual(first.Folder, last.Folder);
            Assert.IsFalse(created);
            Assert.AreNotEqual(first.Folder, second.Folder);
        }

        [TestCase("My Island!", "my-island")]
        [TestCase("  ..  ", "world")]
        [TestCase("..\\..\\x", "x")]
        [TestCase("CON", "con")]
        [TestCase("Ümläut 3", "ml-ut-3")]
        public void AFolderNameHasOnlyPlainLetters(string name, string slug){
            Assert.AreEqual(slug, WorldSession.Slug(name));
        }

        // ── What goes wrong ──────────────────────────────────────────────────

        /// <summary>A save that broke off in the middle leaves its half file beside the whole one.</summary>
        [Test]
        public void AWriteThatBreaksOff_LeavesTheOldFile(){
            WorldSession saved = Saved();
            File.WriteAllText(Path.Combine(saved.Folder, WorldSession.WorldName + SafeFile.Temporary), "{ \"format\": 1, \"na");
            Assert.AreEqual(saved.World.id, WorldSession.Open(saved.Folder).World.id);
            Assert.IsTrue(saved.Save(), "and the next save goes over it");
        }

        [TestCase("{ \"format\": 1, \"name\": \"My")]
        [TestCase("")]
        [TestCase("\0\0\0\0")]
        [TestCase("{}")]
        [TestCase("[]")]
        [TestCase("{ \"format\": 1, \"name\": \"seed\", \"id\": \"x\", \"generator\": { \"name\": \"density\" } }", Description = "no seed")]
        public void ADamagedFile_IsReadFromItsCopy_AndPutAside(string damage){
            WorldSession saved = Saved();
            Assert.IsTrue(saved.Save()); // the first one is the copy now
            string path = Path.Combine(saved.Folder, WorldSession.WorldName);
            File.WriteAllText(path, damage);
            LogAssert.Expect(LogType.Warning, new Regex("world.json is damaged"));
            WorldSession read = WorldSession.Open(saved.Folder);
            Assert.AreEqual(saved.World.id, read.World.id);
            Assert.AreEqual(damage, File.ReadAllText(path), "reading changes nothing");
            Assert.IsTrue(read.Save());
            string[] aside = Directory.GetFiles(saved.Folder, WorldSession.WorldName + SafeFile.Corrupt + "*");
            Assert.AreEqual(1, aside.Length, "the damaged file is kept");
            Assert.AreEqual(damage, File.ReadAllText(aside[0]));
            Assert.AreEqual(saved.World.id, WorldFile.Parse(File.ReadAllText(path + SafeFile.Backup)).id, "the good copy is not lost to the damaged file");
        }

        [Test]
        public void AWorldThatCannotBeRead_IsRefused_AndNoOtherIsMadeInItsPlace(){
            WorldSession saved = Saved();
            string path = Path.Combine(saved.Folder, WorldSession.WorldName);
            File.WriteAllText(path, "{");
            LogAssert.Expect(LogType.Warning, new Regex("world.json is damaged"));
            LogAssert.Expect(LogType.Warning, new Regex("is damaged and cannot be read"));
            WorldNotOpenedException refused = Assert.Throws<WorldNotOpenedException>(() => WorldSession.OpenLastOrCreate(_saves, 1, out _));
            StringAssert.Contains(Path.GetFileName(saved.Folder), refused.Message);
            LogAssert.Expect(LogType.Warning, new Regex("world.json is damaged"));
            LogAssert.Expect(LogType.Warning, new Regex("is damaged and cannot be read"));
            Assert.Throws<WorldNotOpenedException>(() => WorldSession.OpenLastOrCreate(_saves, 1, out _), "the next start says the same");
            Assert.AreEqual("{", File.ReadAllText(path));
            Assert.AreEqual(1, Directory.GetDirectories(_saves).Length);
        }

        public enum Unreadable{ Damaged, Newer, Held }

        private static readonly DateTime Noon = new(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);

        /// <summary>A world as it would lie there had it been played last at that time.</summary>
        private WorldSession SavedAt(string name, DateTime time, string text = null){
            WorldSession session = Saved(name);
            string path = Path.Combine(session.Folder, WorldSession.WorldName);
            File.WriteAllText(path, text ?? Regex.Replace(File.ReadAllText(path), "\"lastPlayed\": \"[^\"]*\"", $"\"lastPlayed\": \"{SaveJson.Time(time)}\""));
            foreach (string file in Directory.GetFiles(session.Folder)) File.SetLastWriteTimeUtc(file, time);
            return session;
        }

        /// <summary>
        ///     A world that cannot be read stops the start when it may be the one played last, and only then: an old broken folder
        ///     does not. The time of its files stands for the time it cannot tell.
        /// </summary>
        [Test]
        public void AnUnreadableWorld_StopsTheStart_OnlyWhenItMayBeTheLastOne([Values] Unreadable kind, [Values(-1, 0, 1)] int minutesNewer){
            WorldSession good = SavedAt("Good", Noon);
            WorldSession bad = SavedAt("Bad", Noon.AddMinutes(minutesNewer), kind switch{
                Unreadable.Damaged => "{",
                Unreadable.Newer => "{ \"format\": 2 }",
                _ => null
            });
            string path = Path.Combine(bad.Folder, WorldSession.WorldName), before = File.ReadAllText(path);
            FileStream other = kind == Unreadable.Held ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None) : null;
            try{
                if (minutesNewer < 0){
                    WorldSession opened = WorldSession.OpenLastOrCreate(_saves, 1, out bool created);
                    opened.Release();
                    Assert.AreEqual(good.Folder, opened.Folder);
                    Assert.IsFalse(created);
                }
                else{
                    string said = Assert.Throws<WorldNotOpenedException>(() => WorldSession.OpenLastOrCreate(_saves, 1, out _)).Message;
                    StringAssert.Contains($"\"{Path.GetFileName(bad.Folder)}\"", said);
                    StringAssert.Contains($"move that folder out of \"{_saves}\"", said);
                    StringAssert.Contains(kind switch{
                        Unreadable.Damaged => "is damaged and cannot be read. Start the game again",
                        Unreadable.Newer => "was saved by a newer version of the game. Play it with that version",
                        _ => "is held by another program. Close that program"
                    }, said);
                    Assert.IsTrue(good.Hold(), "the other world was not taken");
                    good.Release();
                }
            }
            finally{
                other?.Dispose();
            }

            Assert.AreEqual(before, File.ReadAllText(path));
            Assert.AreEqual(Noon.AddMinutes(minutesNewer), File.GetLastWriteTimeUtc(path), "its files stay as they are");
        }

        /// <summary>Following the sentence works: each folder moved away leads on, to the next one or to the world that can be read.</summary>
        [Test]
        public void OfTwoUnreadableWorldsTheNewerIsNamed_AndMovedAwayTheyLeadOn(){
            WorldSession good = SavedAt("Good", Noon);
            foreach (WorldSession bad in new[]{ SavedAt("A", Noon.AddHours(2), "{"), SavedAt("B", Noon.AddHours(1), "{") }){
                StringAssert.Contains(Path.GetFileName(bad.Folder), Assert.Throws<WorldNotOpenedException>(() => WorldSession.OpenLastOrCreate(_saves, 1, out _)).Message);
                Directory.Delete(bad.Folder, true); // stands for moving it out
            }

            WorldSession opened = WorldSession.OpenLastOrCreate(_saves, 1, out _);
            opened.Release();
            Assert.AreEqual(good.Folder, opened.Folder);
        }

        [TestCase(WorldSession.WorldName)]
        [TestCase(WorldSession.PlayerName)]
        public void AFileOfANewerGame_IsRefused_AndStaysAsItIs(string file){
            WorldSession saved = Saved();
            Assert.IsTrue(saved.Save());
            string path = Path.Combine(saved.Folder, file), text = File.ReadAllText(path).Replace("\"format\": 1", "\"format\": 2");
            File.WriteAllText(path, text);
            WorldNotOpenedException refused = Assert.Throws<WorldNotOpenedException>(() => WorldSession.Open(saved.Folder));
            StringAssert.Contains("newer version", refused.Message);
            Assert.AreEqual(text, File.ReadAllText(path));
        }

        [TestCase("2.10.0", "2.9.4", true)]
        [TestCase("2.9.4", "2.10.0", false)]
        [TestCase("2.1.0", "2.1.0", false)]
        [TestCase("2.1", "2.1.0", false)]
        [TestCase("2.1.0.1", "2.1", true)]
        [TestCase("v3.0.0", "2.99.99", true)]
        [TestCase("2.2.0-rc1", "2.1.0", true)]
        [TestCase("2.1.0-rc1", "2.1.0", false)]
        [TestCase("dev", "2.1.0", false)]
        [TestCase("9.0.0", "dev", false)]
        [TestCase("", "2.1.0", false)]
        [TestCase(null, "2.1.0", false)]
        [TestCase("99999999999.0", "2.1.0", false)]
        [TestCase("3..1", "2.1.0", false)]
        public void AVersionIsComparedNumberByNumber(string version, string than, bool newer){
            Assert.AreEqual(newer, SaveJson.IsNewer(version, than));
        }

        /// <summary>The formats are the same, but the newer game may have saved what this one does not know.</summary>
        [Test]
        public void AWorldLastSavedByANewerGame_IsRefused_AndStaysAsItIs(){
            WorldSession.VersionForTests = "2.10.0";
            WorldSession saved = Saved();
            string path = Path.Combine(saved.Folder, WorldSession.WorldName), text = File.ReadAllText(path);
            WorldSession.VersionForTests = "2.9.0";
            string said = Assert.Throws<WorldNotOpenedException>(() => WorldSession.OpenLastOrCreate(_saves, 1, out _)).Message;
            StringAssert.Contains("was last saved by version 2.10.0 of the game, and this is the older version 2.9.0. Play it with version 2.10.0 or a newer one, or move", said);
            Assert.AreEqual(text, File.ReadAllText(path));
            foreach (string version in new[]{ "2.10.0", "2.10.1", "3.0.0", "dev" }){
                WorldSession.VersionForTests = version;
                WorldSession opened = WorldSession.OpenLastOrCreate(_saves, 1, out bool created);
                opened.Release();
                Assert.IsFalse(created);
                Assert.AreEqual(saved.Folder, opened.Folder, version);
            }
        }

        [Test]
        public void AWorldOfAnUnknownGenerator_IsRefused(){
            WorldSession session = WorldSession.Create(_saves, "x", 1, "of tomorrow");
            Assert.IsTrue(session.Save());
            string said = Assert.Throws<WorldNotOpenedException>(() => WorldSession.OpenLastOrCreate(_saves, 1, out _)).Message;
            StringAssert.Contains("of tomorrow", said);
            StringAssert.Contains($"\"{Path.GetFileName(session.Folder)}\"", said);
        }

        [TestCase("{ \"format\": 1, \"chunk\": [1], \"position\": [1,2,3] }")]
        [TestCase("{ \"format\": 1, \"chunk\": [1,2], \"position\": [1,NaN,3] }")]
        [TestCase("nonsense")]
        public void ADamagedPlayer_CostsOnlyThePlace(string damage){
            WorldSession saved = Saved();
            File.WriteAllText(Path.Combine(saved.Folder, WorldSession.PlayerName), damage);
            LogAssert.ignoreFailingMessages = true;
            WorldSession read = WorldSession.Open(saved.Folder);
            LogAssert.ignoreFailingMessages = false;
            Assert.IsNull(read.Player);
            Assert.IsTrue(read.World.HasSpawn);
            read.Remember(Pose);
            Assert.IsTrue(read.Save());
            Assert.AreEqual(1, Directory.GetFiles(saved.Folder, WorldSession.PlayerName + SafeFile.Corrupt + "*").Length, "the damaged file is kept");
            Assert.AreEqual(Pose.Feet, WorldSession.Open(saved.Folder).Player?.Feet);
        }

        [TestCase("\0\0\0")]
        [TestCase("home 1 2 3\nca")]
        public void DamagedMarks_AreReadFromTheirCopy(string damage){
            WorldSession saved = Saved();
            saved.Marks = "home 1 2 3\ncave 4 5 6";
            Assert.IsTrue(saved.Save());
            File.WriteAllText(Path.Combine(saved.Folder, WorldSession.MarksName), damage);
            LogAssert.Expect(LogType.Warning, new Regex("marks.txt is damaged"));
            Assert.AreEqual("home 1 2 3", WorldSession.Open(saved.Folder).Marks);
        }

        /// <summary>
        ///     One program stands in for two here, so this shows that the lock is asked for and given back; that it also holds
        ///     between two programs is up to the system and was tried by hand on Windows only.
        /// </summary>
        [Test]
        public void TwoRunningGamesCannotPlayOneWorld(){
            WorldSession first = Saved(), second = WorldSession.Open(first.Folder);
            Assert.IsTrue(first.Hold());
            Assert.IsTrue(first.Hold(), "held already");
            Assert.IsTrue(first.Save(), first.Problem);
            Assert.IsFalse(second.Hold());
            StringAssert.Contains("already open", Assert.Throws<WorldNotOpenedException>(() => WorldSession.OpenLastOrCreate(_saves, 1, out _)).Message);
            first.Release();
            Assert.IsTrue(second.Hold());
            second.Release();
            WorldSession third = WorldSession.OpenLastOrCreate(_saves, 1, out _);
            Assert.IsFalse(second.Hold(), "the world picked at the start is held");
            third.Release();

            WorldSession unsaved = WorldSession.Create(_saves, "x", 1);
            Assert.IsTrue(unsaved.Hold());
            unsaved.Release();
            Assert.IsFalse(Directory.Exists(unsaved.Folder), "no empty folder is left");
        }

        [TestCase("Swimming")]
        [TestCase("None")]
        [TestCase("7")]
        [TestCase("")]
        public void AnUnknownWayToMove_IsWalking(string mode){
            PlayerFile file = PlayerFile.From(Pose);
            file.mode = mode;
            Assert.AreEqual(Mode.Walking, PlayerFile.Parse(file.ToJson()).Pose.Mode);
        }

        /// <summary>A save that fails says so, keeps everything, and the next one writes it.</summary>
        [Test]
        public void AFailedSave_LosesNothing([Values(false, true)] bool background){
            WorldSession session = WorldSession.Create(_saves, "x", 1);
            session.Marks = "home 1 2 3";
            session.Remember(Pose);
            Directory.CreateDirectory(_saves);
            File.WriteAllText(session.Folder, "a file stands where the folder should be");
            LogAssert.Expect(LogType.Error, new Regex("could not be saved"));
            if (background){
                session.SaveInBackground();
                session.Finish();
            }
            else Assert.IsFalse(session.Save());
            Assert.IsNotNull(session.Problem);
            Assert.IsTrue(session.WantsSave);
            File.Delete(session.Folder);
            Assert.IsTrue(session.Save());
            Assert.IsNull(session.Problem);
            WorldSession read = WorldSession.Open(session.Folder);
            Assert.AreEqual("home 1 2 3", read.Marks);
            Assert.AreEqual(Pose.Feet, read.Player?.Feet);
        }

        /// <summary>Another drive has the letter now: the files of the world are not begun anew there.</summary>
        [Test]
        public void AFolderThatIsGone_IsNotMadeAgain(){
            string folder = Path.Combine(_saves, "gone");
            List<(string, string)> files = new(){ (Path.Combine(folder, WorldSession.WorldName), "{}") };
            Assert.Throws<DirectoryNotFoundException>(() => WorldSession.Write(files, true));
            Assert.IsFalse(Directory.Exists(folder));
            WorldSession.Write(files, false);
            Assert.IsTrue(Directory.Exists(folder));
        }

        /// <summary>A new file that is not whole never takes the place, whether or not the one before is damaged.</summary>
        [Test]
        public void ANewFileThatIsNotWhole_LeavesTheOldOne([Values] bool aside){
            Directory.CreateDirectory(_saves);
            string path = Path.Combine(_saves, "file");
            SafeFile.Write(path, "first");
            SafeFile.Write(path, "second");
            byte[] third ={ 51 };
            Assert.Throws<IOException>(() => SafeFile.Write(path, third, 1, aside, _ => throw new IOException("this error belongs to the test")));
            Assert.AreEqual(("second", "first"), (File.ReadAllText(path), File.ReadAllText(path + SafeFile.Backup)));
            Assert.AreEqual(2, Directory.GetFiles(_saves).Length, "nothing else is left");
            SafeFile.Write(path, third, 1, aside);
            Assert.AreEqual(("3", aside ? "first" : "second"), (File.ReadAllText(path), File.ReadAllText(path + SafeFile.Backup)));
        }

        /// <summary>
        ///     The system's replace is two renames and can break off between them. The damaged file has its other name then, and without
        ///     it in its place an older copy would count as the last save.
        /// </summary>
        [TestCase(1)]
        [TestCase(100)]
        public void AReplaceThatBreaksInItsMiddle_PutsTheOldFileBack(int breaks){
            Directory.CreateDirectory(_saves);
            string path = Path.Combine(_saves, "file");
            SafeFile.Write(path, "first");
            SafeFile.Write(path, "second");
            byte[] third ={ 51 };
            int broken = 0;
            SafeFile.Replace = (from, to, old) => {
                if (broken >= breaks){
                    SafeFile.ReplaceFile(from, to, old);
                    return;
                }

                broken++;
                File.Move(to, old);
                throw new IOException("this error belongs to the test");
            };
            try{
                if (breaks > 4){
                    Assert.Throws<IOException>(() => SafeFile.Write(path, third, 1, true));
                    Assert.AreEqual("second", File.ReadAllText(path));
                    Assert.AreEqual(2, Directory.GetFiles(_saves).Length, "nothing else is left");
                }
                else{
                    SafeFile.Write(path, third, 1, true);
                    Assert.AreEqual("3", File.ReadAllText(path));
                    Assert.AreEqual("second", File.ReadAllText(Directory.GetFiles(_saves, "*" + SafeFile.Corrupt + "*").Single()));
                }

                Assert.AreEqual("first", File.ReadAllText(path + SafeFile.Backup));
                Assert.AreEqual(math.min(breaks, 4), broken);
            }
            finally{
                SafeFile.Replace = SafeFile.ReplaceFile;
            }
        }

        /// <summary>The world's own file is written last: it is the sign that the others are whole.</summary>
        [Test]
        public void WhenThePlayerCannotBeWritten_TheWorldFileIsNotEither(){
            WorldSession saved = Saved();
            string world = Path.Combine(saved.Folder, WorldSession.WorldName), before = File.ReadAllText(world);
            Directory.CreateDirectory(Path.Combine(saved.Folder, WorldSession.PlayerName + SafeFile.Temporary));
            saved.Remember(20f, 1000);
            LogAssert.Expect(LogType.Error, new Regex("could not be saved"));
            Assert.IsFalse(saved.Save());
            Assert.AreEqual(before, File.ReadAllText(world));
        }

        // ── Whether at all ───────────────────────────────────────────────────

        [TestCase(null, false, "own", ExpectedResult = "own", Description = "a person plays")]
        [TestCase(null, true, "own", ExpectedResult = null, Description = "a measuring run of the player build")]
        [TestCase(null, false, null, ExpectedResult = null, Description = "the Editor without the tick")]
        [TestCase(null, true, null, ExpectedResult = null)]
        [TestCase("X:/mine", true, "own", ExpectedResult = "X:/mine")]
        [TestCase("X:/mine", false, null, ExpectedResult = "X:/mine")]
        public string WhichFolderARunUses(string named, bool automated, string own){
            return SaveFolder.Pick(named, automated, own)?.Replace('\\', '/');
        }

        /// <summary>The same with the real switches: the tick of the menu and the mark of a measuring run.</summary>
        [Test]
        public void AMeasuringRunHasNoSaves_UnlessItsCommandLineNamesAFolder(){
            bool active = AutomatedRun.Active, tick = SaveFolder.InEditor;
            try{
                SaveFolder.InEditor = true;
                AutomatedRun.Active = true;
                Assert.IsNull(SaveFolder.Find());
                AutomatedRun.Active = false;
                Assert.AreEqual(SaveFolder.EditorPath, SaveFolder.Find());
                SaveFolder.InEditor = false;
                Assert.IsNull(SaveFolder.Find());
            }
            finally{
                AutomatedRun.Active = active;
                SaveFolder.InEditor = tick;
            }

            Assert.AreEqual("X:/mine", SaveFolder.Named(new[]{ "game", SaveFolder.Option, "X:/mine" }));
            Assert.IsNull(SaveFolder.Named(new[]{ "game", SaveFolder.Option }));
            Assert.IsNull(SaveFolder.Named(new[]{ "game" }));
        }

        [Test]
        public void TheEditorsWorldsLieInTheProject_NotAmongThePlayers(){
            string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            StringAssert.StartsWith(project, SaveFolder.EditorPath);
            Assert.IsFalse(SaveFolder.EditorPath.StartsWith(Path.GetFullPath(Application.persistentDataPath)));
        }
    }
}
