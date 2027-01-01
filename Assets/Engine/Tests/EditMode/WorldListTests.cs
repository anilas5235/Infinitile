using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.World.Saves;
using NUnit.Framework;
using Saves;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The list of saved worlds, and making, renaming and deleting one, in a folder of the test's own. Looking changes nothing,
    ///     one bad world never hides the others, and nothing but the world that was meant is ever touched.
    /// </summary>
    [Category(TestAreas.Saves)]
    public class WorldListTests{
        private static readonly DateTime Noon = new(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);

        private string _saves;

        [SetUp]
        public void MakeFolder(){
            _saves = Path.Combine(Path.GetTempPath(), "infinitile-tests-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void RemoveFolder(){
            LogAssert.ignoreFailingMessages = false;
            WorldSession.VersionForTests = null;
            if (Directory.Exists(_saves)) Directory.Delete(_saves, true);
        }

        private WorldSession Saved(string name, DateTime? time = null, int seed = 5){
            WorldSession session = WorldSession.Create(_saves, name, seed);
            session.Remember(12f, 90);
            Assert.IsTrue(session.Save(), session.Problem);
            if (time is{ } played) Change(session, "\"lastPlayed\": \"[^\"]*\"", $"\"lastPlayed\": \"{SaveJson.Time(played)}\"", played);
            return session;
        }

        private static string FileOf(WorldSession session){
            return Path.Combine(session.Folder, WorldSession.WorldName);
        }

        private static void Change(WorldSession session, string pattern, string with, DateTime? time = null){
            File.WriteAllText(FileOf(session), Regex.Replace(File.ReadAllText(FileOf(session)), pattern, with));
            if (time is{ } written)
                foreach (string file in Directory.GetFiles(session.Folder)) File.SetLastWriteTimeUtc(file, written);
        }

        private WorldEntry Entry(WorldSession session){
            return WorldList.Read(_saves).Single(entry => entry.Folder == session.Folder);
        }

        // ── The list ─────────────────────────────────────────────────────────

        [Test]
        public void WithoutAFolder_TheListIsEmpty(){
            Assert.IsEmpty(WorldList.Read(null));
            Assert.IsEmpty(WorldList.Read(_saves));
            Assert.IsFalse(Directory.Exists(_saves), "looking makes no folder");
        }

        [Test]
        public void AWorldThatCanBePlayed_TellsWhatItIs(){
            WorldSession saved = Saved("My Island", Noon, -77);
            WorldEntry entry = Entry(saved);
            Assert.AreEqual("My Island", entry.Name);
            Assert.AreEqual(WorldState.Ready, entry.State);
            Assert.IsNull(entry.Sentence);
            Assert.AreEqual(Noon, entry.LastPlayed);
            Assert.AreEqual(90, entry.PlayedSeconds);
            Assert.AreEqual("-77", entry.Seed);
        }

        [Test]
        public void TheWorldPlayedLastIsFirst_AlsoAmongBrokenOnes(){
            Saved("Old", Noon);
            Saved("New", Noon.AddHours(2));
            WorldSession broken = Saved("Broken");
            Change(broken, "(?s).*", "{", Noon.AddHours(1));
            LogAssert.Expect(LogType.Warning, new Regex("world.json is damaged"));
            CollectionAssert.AreEqual(new[]{ "New", Path.GetFileName(broken.Folder), "Old" }, WorldList.Read(_saves).Select(entry => entry.Name));
        }

        [Test]
        public void AWorldOfANewerFormat_StillTellsNameTimeAndVersion(){
            WorldSession.VersionForTests = "3.4.0";
            WorldSession saved = Saved("From tomorrow", Noon);
            WorldSession.VersionForTests = "2.1.0";
            Change(saved, "\"format\": 1", "\"format\": 2", Noon.AddDays(3));
            WorldEntry entry = Entry(saved);
            Assert.AreEqual(WorldState.Newer, entry.State);
            Assert.AreEqual("From tomorrow", entry.Name);
            Assert.AreEqual(Noon, entry.LastPlayed, "its own time, not that of its files");
            Assert.AreEqual("This world was saved by version 3.4.0 of the game. This is the older version 2.1.0.", entry.Sentence);
        }

        [Test]
        public void AWorldSavedByANewerGame_NamesItsVersion(){
            WorldSession.VersionForTests = "2.10.0";
            WorldSession saved = Saved("Later");
            WorldSession.VersionForTests = "2.9.0";
            WorldEntry entry = Entry(saved);
            Assert.AreEqual(WorldState.Newer, entry.State);
            Assert.AreEqual("2.10.0", entry.NeedsVersion);
            Assert.AreEqual("Later", entry.Name);
        }

        [TestCase("")]
        [TestCase("\0\0\0\0")]
        [TestCase("{ \"format\": 2 ")]
        [TestCase("[]")]
        public void RubbishInTheFile_IsADamagedWorld_NamedAfterItsFolder(string rubbish){
            WorldSession saved = Saved("Gone", Noon);
            File.WriteAllText(FileOf(saved), rubbish);
            File.SetLastWriteTimeUtc(FileOf(saved), Noon.AddDays(1));
            LogAssert.ignoreFailingMessages = true;
            WorldEntry entry = Entry(saved);
            Assert.AreEqual(WorldState.Damaged, entry.State);
            Assert.AreEqual(Path.GetFileName(saved.Folder), entry.Name);
            Assert.AreEqual(Noon.AddDays(1), entry.LastPlayed);
            Assert.IsNull(entry.Seed);
        }

        [Test]
        public void ADamagedFileWithAGoodCopy_IsPlayable(){
            WorldSession saved = Saved("Twice");
            Assert.IsTrue(saved.Save());
            File.WriteAllText(FileOf(saved), "{");
            LogAssert.Expect(LogType.Warning, new Regex("world.json is damaged"));
            Assert.AreEqual(WorldState.Ready, Entry(saved).State);
        }

        [Test]
        public void AWorldOfAnotherGenerator_SaysSo(){
            WorldSession session = WorldSession.Create(_saves, "x", 1, "of tomorrow");
            Assert.IsTrue(session.Save());
            Assert.AreEqual(WorldState.OtherGenerator, Entry(session).State);
        }

        [Test]
        public void AFileAnotherProgramHas_IsNotDamaged_AndTheOthersAreListed(){
            WorldSession held = Saved("Held"), good = Saved("Good");
            using (new FileStream(FileOf(held), FileMode.Open, FileAccess.Read, FileShare.None)){
                Assert.AreEqual(WorldState.Unreadable, Entry(held).State);
                Assert.AreEqual(WorldState.Ready, Entry(good).State);
            }

            Assert.AreEqual(WorldState.Ready, Entry(held).State);
        }

        [Test]
        public void AWorldBeingPlayed_IsInUse_UntilItIsLetGo(){
            WorldSession session = Saved("Played");
            Assert.IsTrue(session.Hold());
            Assert.AreEqual(WorldState.InUse, Entry(session).State);
            session.Release();
            Assert.AreEqual(WorldState.Ready, Entry(session).State);
        }

        [Test]
        public void FoldersThatAreNoWorlds_AreNotListed(){
            WorldSession saved = Saved("A");
            Directory.CreateDirectory(Path.Combine(_saves, "empty"));
            Directory.CreateDirectory(Path.Combine(_saves, "notes"));
            File.WriteAllText(Path.Combine(_saves, "notes", "text.txt"), "x");
            string away = Path.Combine(_saves, WorldSession.Deleted + "b-1234");
            Directory.CreateDirectory(away);
            File.Copy(FileOf(saved), Path.Combine(away, WorldSession.WorldName));
            Assert.AreEqual(saved.Folder, WorldList.Read(_saves).Single().Folder);

            Directory.Delete(saved.Folder, true);
            WorldSession opened = WorldSession.OpenLastOrCreate(_saves, 1, out bool created);
            opened.Release();
            Assert.IsTrue(created, "the start does not take half a deleted world either");
        }

        [Test]
        public void Looking_ChangesNothingOnTheDisk(){
            WorldSession good = Saved("Good", Noon), broken = Saved("Broken", Noon), played = Saved("Played", Noon);
            Change(broken, "(?s).*", "{", Noon);
            Assert.IsTrue(good.Hold());
            good.Release(); // leaves the lock's file, as after every visit
            Assert.IsTrue(played.Hold());
            try{
                LogAssert.ignoreFailingMessages = true;
                string before = State();
                WorldList.Read(_saves);
                WorldList.Read(_saves);
                Assert.AreEqual(before, State());
            }
            finally{
                played.Release();
            }

            string State(){
                return string.Join("\n", Directory.GetFileSystemEntries(_saves, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal)
                    .Select(path => $"{path} {File.GetLastWriteTimeUtc(path).Ticks} {(File.Exists(path) ? new FileInfo(path).Length : 0)}"));
            }
        }

        [Test]
        public void ARefusalFromOpening_IsKept_UntilTheFilesChange(){
            WorldSession saved = Saved("Blocks of tomorrow", Noon);
            WorldList.Remember(saved.Folder, new WorldNotOpenedException("x"){ Reason = WorldState.InUse });
            Assert.AreEqual(WorldState.Ready, Entry(saved).State, "that can be over at any moment");
            WorldList.Remember(saved.Folder, new WorldNotOpenedException("x"){ Reason = WorldState.Newer });
            Assert.AreEqual(WorldState.Newer, Entry(saved).State);
            File.SetLastWriteTimeUtc(FileOf(saved), Noon.AddHours(1));
            Assert.AreEqual(WorldState.Ready, Entry(saved).State);
        }

        // ── Make ─────────────────────────────────────────────────────────────

        [TestCase("0", 0)]
        [TestCase(" 42 ", 42)]
        [TestCase("-77", -77)]
        [TestCase("+5", 5)]
        [TestCase("2147483647", int.MaxValue)]
        [TestCase("-2147483648", int.MinValue)]
        [TestCase("a", -468965076)]
        [TestCase("foobar", -1080231576)]
        public void ASeedIsTheNumber_OrTheSameHashOnEveryMachine(string text, int seed){
            Assert.AreEqual(seed, WorldFolders.Seed(text));
        }

        [Test]
        public void ASeedThatIsNoSmallNumber_IsStillItsOwn(){
            string[] texts ={ "2147483648", "99999999999999999999", "4 2", "1.5", "Insel", "insel", "Ünsel", "🌍" };
            Assert.AreEqual(texts.Length, texts.Select(WorldFolders.Seed).Distinct().Count());
            foreach (string text in texts) Assert.AreEqual(WorldFolders.Seed(text), WorldFolders.Seed(text + " "));
        }

        [Test]
        public void WithoutASeed_EveryWorldHasAnother(){
            Assert.Greater(Enumerable.Range(0, 20).Select(_ => WorldFolders.Seed(" ")).Distinct().Count(), 15);
        }

        [TestCase("Insel", "Insel")]
        [TestCase("  River house ", "River house")]
        [TestCase("", "World 1")]
        [TestCase("   ", "World 1")]
        [TestCase("…!?", "…!?")]
        [TestCase("Öde Ümläute", "Öde Ümläute")]
        [TestCase("0123456789012345678901234567890123456789", "01234567890123456789012345678901")]
        [TestCase("0123456789012345678901234567890🌍", "0123456789012345678901234567890")]
        public void ANewWorldIsOnTheDiskAtOnce_WithItsName(string typed, string name){
            WorldSession made = WorldFolders.Create(_saves, typed, "Insel", seed => $"home 1 2 {seed % 1000}");
            Assert.IsTrue(made.Held);
            Assert.AreEqual(WorldState.InUse, Entry(made).State);
            made.Release();
            WorldEntry entry = Entry(made);
            Assert.AreEqual(name, entry.Name);
            Assert.AreEqual("Insel", entry.Seed, "the seed as typed");
            WorldSession read = WorldSession.Open(made.Folder);
            Assert.AreEqual(WorldFolders.Seed("Insel"), read.Seed);
            Assert.AreEqual($"home 1 2 {read.Seed % 1000}", read.Marks);
        }

        [Test]
        public void TheFirstFreeNameIsTaken_AndOneNameMayBeThereTwice(){
            Saved("World 1");
            Saved("world 3");
            WorldSession second = WorldFolders.Create(_saves, "", "");
            second.Release();
            Assert.AreEqual("World 2", second.Name);
            Assert.AreEqual("World 4", WorldFolders.FreeName(_saves));
            WorldSession same = WorldFolders.Create(_saves, "World 1", "");
            same.Release();
            Assert.AreEqual(4, WorldList.Read(_saves).Count);
        }

        [Test]
        public void WhereNothingCanBeWritten_NoWorldIsMade(){
            Directory.CreateDirectory(_saves);
            string file = Path.Combine(_saves, "a file");
            File.WriteAllText(file, "x");
            LogAssert.ignoreFailingMessages = true;
            string said = Assert.Throws<WorldNotOpenedException>(() => WorldFolders.Create(file, "A", "")).Message;
            StringAssert.StartsWith("The world could not be made: ", said);
            Assert.AreEqual(1, Directory.GetFileSystemEntries(_saves).Length);
        }

        // ── Rename ───────────────────────────────────────────────────────────

        [Test]
        public void AnotherName_ChangesNothingElse(){
            WorldSession saved = Saved("Before", Noon, 9);
            string text = File.ReadAllText(FileOf(saved));
            WorldFolders.Rename(saved.Folder, "  After ");
            WorldEntry entry = Entry(saved);
            Assert.AreEqual("After", entry.Name);
            Assert.AreEqual(Noon, entry.LastPlayed);
            Assert.AreEqual(WorldState.Ready, entry.State, "it is let go");
            Assert.AreEqual(text.Replace("\"Before\"", "\"After\""), File.ReadAllText(FileOf(saved)));
        }

        /// <summary>A plain write would make the damaged file the copy, and the good one would be gone.</summary>
        [Test]
        public void RenamingADamagedWorld_KeepsTheGoodCopy(){
            WorldSession saved = Saved("Before");
            Assert.IsTrue(saved.Save());
            File.WriteAllText(FileOf(saved), "{");
            LogAssert.Expect(LogType.Warning, new Regex("world.json is damaged"));
            WorldFolders.Rename(saved.Folder, "After");
            Assert.AreEqual("After", WorldSession.Open(saved.Folder).Name);
            Assert.AreEqual("Before", WorldFile.Parse(File.ReadAllText(FileOf(saved) + SafeFile.Backup)).name);
            Assert.AreEqual("{", File.ReadAllText(Directory.GetFiles(saved.Folder, WorldSession.WorldName + SafeFile.Corrupt + "*").Single()));
        }

        [Test]
        public void AWorldInUseOrWithoutAName_IsNotRenamed(){
            WorldSession saved = Saved("Before");
            Assert.Throws<WorldNotOpenedException>(() => WorldFolders.Rename(saved.Folder, " "));
            Assert.IsTrue(saved.Hold());
            StringAssert.Contains("already open", Assert.Throws<WorldNotOpenedException>(() => WorldFolders.Rename(saved.Folder, "After")).Message);
            saved.Release();
            Assert.AreEqual("Before", Entry(saved).Name);
            string gone = Path.Combine(_saves, "gone");
            Assert.Throws<WorldNotOpenedException>(() => WorldFolders.Rename(gone, "After"));
            Assert.IsFalse(Directory.Exists(gone), "asking for a folder does not make it");
        }

        // ── Delete ───────────────────────────────────────────────────────────

        [Test]
        public void ADeletedWorldIsGone_AndNoOther(){
            WorldSession bad = Saved("Bad"), good = Saved("Good");
            Directory.CreateDirectory(Path.Combine(bad.Folder, "region"));
            File.WriteAllText(Path.Combine(bad.Folder, "region", "r.0.0.region"), "x");
            string left = Path.Combine(_saves, WorldSession.Deleted + "earlier-1");
            Directory.CreateDirectory(left);
            WorldFolders.Delete(_saves, bad.Folder);
            CollectionAssert.AreEqual(new[]{ good.Folder }, Directory.GetDirectories(_saves), "what an earlier one left goes too");
        }

        [Test]
        public void AWorldInUse_IsNotDeleted(){
            WorldSession saved = Saved("A");
            Assert.IsTrue(saved.Hold());
            StringAssert.Contains("\"A\" is already open", Assert.Throws<WorldNotOpenedException>(() => WorldFolders.Delete(_saves, saved.Folder)).Message);
            saved.Release();
            Assert.AreEqual(WorldState.Ready, Entry(saved).State);
        }

#if UNITY_EDITOR_WIN
        /// <summary>Windows does not move a folder in which a file is open; the world stays whole then.</summary>
        [Test]
        public void AWorldWithAnOpenFile_StaysWhole(){
            WorldSession saved = Saved("A");
            using (new FileStream(FileOf(saved), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                StringAssert.StartsWith("The world could not be deleted", Assert.Throws<WorldNotOpenedException>(() => WorldFolders.Delete(_saves, saved.Folder)).Message);
            Assert.AreEqual(WorldState.Ready, Entry(saved).State);
            Assert.AreEqual(1, Directory.GetDirectories(_saves).Length);
        }
#endif

        [Test]
        public void OnlyAWorldOfTheList_IsDeleted(){
            WorldSession saved = Saved("A");
            string inside = Path.Combine(saved.Folder, "region");
            Directory.CreateDirectory(inside);
            string beside = _saves + "-beside";
            Directory.CreateDirectory(beside);
            try{
                foreach (string path in new[]{ _saves, inside, beside, Path.Combine(_saves, ".."), Path.Combine(_saves, "gone"), Path.Combine(saved.Folder, "..", "..", Path.GetFileName(beside)) })
                    Assert.Throws<WorldNotOpenedException>(() => WorldFolders.Delete(_saves, path), path);
                Assert.IsTrue(Directory.Exists(inside) && Directory.Exists(beside));
            }
            finally{
                Directory.Delete(beside);
            }
        }

        // ── Before it is opened ──────────────────────────────────────────────

        [TestCase(2, "sha1:a", false)]
        [TestCase(1, "sha1:a", true)]
        [TestCase(3, "sha1:a", true)]
        [TestCase(2, "sha1:b", true)]
        [TestCase(0, null, false)]
        [TestCase(0, "", false)]
        public void AnotherGeneratorOrOtherSettings_AreAChange_AWorldNeverPlayedIsNot(int version, string hash, bool changed){
            Assert.AreEqual(changed, WorldCheck.Changed(new WorldFile.GeneratorStamp{ generatorVersion = version, settingsHash = hash }, 2, "sha1:a"));
        }

        [Test]
        public void BlocksThisVersionDoesNotHave_AreNamed(){
            WorldSession saved = Saved("A");
            File.WriteAllText(Path.Combine(saved.Folder, WorldVoxels.FileName),
                "{\"format\":1,\"voxels\":[{\"name\":\"std:Stone\"},{\"name\":\"std:air\"},{\"name\":\"std:Unheard\",\"orientation\":1},{\"name\":\"std:Unheard\"},{\"name\":\"mod:Lamp\"}]}");
            Assert.IsTrue(saved.Hold());
            try{
                saved.OpenBlocks();
                CollectionAssert.AreEqual(new[]{ "mod:Lamp", "std:Unheard" }, saved.Blocks.FindMissingVoxels());
            }
            finally{
                saved.Release();
            }
        }

        /// <summary>A name from before counts as the voxel it is called today, but only while that one is there.</summary>
        [Test]
        public void ARenamedBlock_IsNotMissing(){
            WorldSession saved = Saved("A");
            File.WriteAllText(Path.Combine(saved.Folder, WorldVoxels.FileName), "{\"format\":1,\"voxels\":[{\"name\":\"std:OldStone\"},{\"name\":\"std:OldLamp\"}]}");
            VoxelRenames.ForTests = VoxelRenames.Parse("{\"renames\":[{\"from\":\"std:OldStone\",\"to\":\"std:Stone\"},{\"from\":\"std:OldLamp\",\"to\":\"std:Nothing\"}]}");
            Assert.IsTrue(saved.Hold());
            try{
                saved.OpenBlocks();
                CollectionAssert.AreEqual(new[]{ "std:OldLamp" }, saved.Blocks.FindMissingVoxels());
            }
            finally{
                saved.Release();
                VoxelRenames.ForTests = null;
            }
        }

        // ── Many ─────────────────────────────────────────────────────────────

        /// <summary>The list is read on another thread, so nothing in it may ask Unity for what only the main thread gets.</summary>
        [Test]
        public void TheListIsReadOnAnotherThread(){
            for (int i = 0; i < 50; i++) Saved($"World {i}", Noon.AddMinutes(i));
            WorldList.Prepare();
            Stopwatch watch = Stopwatch.StartNew();
            List<WorldEntry> read = System.Threading.Tasks.Task.Run(() => WorldList.Read(_saves)).GetAwaiter().GetResult();
            TestContext.WriteLine($"50 worlds in {watch.ElapsedMilliseconds} ms");
            Assert.AreEqual(50, read.Count(entry => entry.State == WorldState.Ready));
            Assert.AreEqual("World 49", read[0].Name);
        }
    }
}
