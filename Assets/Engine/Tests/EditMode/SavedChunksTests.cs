using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Engine.Scripts.Data;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.World.Saves;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     What was built is on the disk and comes back, with real files in a folder of the test's own: edits at every moment of a
    ///     save, damaged and missing files, a disk that is full, and voxels this version does not have
    ///     (<see cref="SavedChunks" />, <see cref="KeptChunks" />). A "visit" is one time the world is open.
    /// </summary>
    [Category(TestAreas.Saves)]
    public unsafe class SavedChunksTests{
        private static readonly int2 Here = new(3, -4), Near = new(4, -3), Beyond = new(40, 40); // the last is in another region
        private static readonly ChunkStamp Made = new(){ Generator = 1, Settings = 0xABCDEF0123456789 };
        private const string Gone = "Scoria";

        private string _folder;
        private GameObject _host, _fewHost;
        private VoxelRegistry _registry, _few; // the second is a version of the game without some voxels
        private VoxelEngineSettings _settings;
        private ChunkVoxelData _ground;

        private ChunkManager _manager;
        private KeptChunks _kept;
        private SavedChunks _store;
        private VoxelRegistry _now;

        [OneTimeSetUp]
        public void LoadVoxels(){
            _registry = KeptChunksTests.Registry(false, out _host);
            _few = KeptChunksTests.Registry(false, out _fewHost, Gone, "SnowLayer");
            _settings = TestFixtures.CreateSettings(2);
        }

        [OneTimeTearDown]
        public void UnloadVoxels(){
            _registry?.Dispose();
            _few?.Dispose();
            Object.DestroyImmediate(_host);
            Object.DestroyImmediate(_fewHost);
            Object.DestroyImmediate(_settings);
        }

        [SetUp]
        public void SetUp(){
            _folder = Path.Combine(Path.GetTempPath(), "infinitile-tests-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown(){
            End();
            VoxelRenames.ForTests = null;
            SavedChunks.PauseMs = 40;
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        // ── There and back ───────────────────────────────────────────────────

        [Test]
        public void WhatWasBuilt_IsThereAtTheNextVisit(){
            Visit();
            ChunkVoxelData all = KeptChunksTests.EveryVoxel(_registry, 5);
            Assert.IsTrue(_manager.AddChunk(Here, KeptChunksTests.Copy(all), out _));
            Generate(Near);
            Generate(Here + new int2(5, 0));
            Put(Here, 9, "std:Torch");
            ChunkVoxelData was = KeptChunksTests.Copy(Data(Here)), ring = KeptChunksTests.Copy(Data(Near));
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Assert.AreEqual(1, Regions().Length, "one region file, no half one and no copy yet");

            Visit();
            Assert.IsTrue(_kept.IsEdited(Here));
            Assert.IsFalse(_kept.IsEdited(Near));
            Assert.IsTrue(_kept.IsKept(Here + new int2(-2, 2)), "a chunk round an edit that was never loaded is kept as well");
            Assert.IsFalse(_kept.IsKept(Here + new int2(5, 0)), "what nobody touched is the generator's");
            Assert.IsTrue(Come(Here), "from the disk");
            Assert.IsTrue(Come(Near), "from the disk");
            KeptChunksTests.AssertSame(was, Data(Here));
            KeptChunksTests.AssertSame(ring, Data(Near));
            Assert.IsFalse(Come(Here + new int2(-2, 2)), "generated");
            Assert.AreEqual(float.NegativeInfinity, _kept.DamagedAt);
            all.Dispose();
            was.Dispose();
            ring.Dispose();
        }

        /// <summary>Only what changed is written, and a chunk the disk has needs no copy when it leaves.</summary>
        [Test]
        public void ASave_WritesWhatChanged_AndNothingElse(){
            Visit();
            Generate(Here);
            Generate(Beyond);
            Put(Here, 5, "std:Torch");
            Put(Beyond, 5, "std:Torch");
            Assert.IsTrue(_kept.SaveNow());
            string[] files = Regions();
            Assert.AreEqual(2, files.Length);
            byte[][] before = files.Select(File.ReadAllBytes).ToArray();
            List<int2> written = new();
            _store.BeforeWrite = region => written.Add(region);
            Assert.IsTrue(_kept.SaveNow());
            Assert.IsEmpty(written, "nothing changed");

            Put(Beyond, 6, "std:Dirt");
            Assert.IsTrue(_kept.SaveNow());
            CollectionAssert.AreEqual(new[]{ RegionFile.RegionOf(Beyond) }, written);
            for (int i = 0; i < 2; i++) Assert.AreEqual(files[i].EndsWith(RegionFile.NameOf(new int2(2, 2))), !before[i].SequenceEqual(File.ReadAllBytes(files[i])), files[i]);

            _manager.UnloadChunk(Here);
            Assert.IsFalse(_kept.HasCopy(Here), "the disk has it as it is");
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("std:Torch", Name(Here, 5));
            Put(Here, 7, "std:Dirt");
            _manager.UnloadChunk(Here);
            Assert.IsTrue(_kept.HasCopy(Here), "the disk does not have the last edit");
        }

        [Test]
        public void TheStamp_StaysWithTheChunk(){
            Visit();
            Generate(Here);
            Put(Here, 5, "std:Torch");
            Assert.IsTrue(_kept.SaveNow());
            Visit();
            _kept.SetStamp(new ChunkStamp{ Generator = 9, Settings = 9 }); // a later version of the generator
            Assert.IsTrue(Come(Here));
            Put(Here, 6, "std:Dirt");
            Generate(Near);
            Assert.IsTrue(_kept.SaveNow());
            End();
            using SavedChunks store = SavedChunks.Open(_folder);
            Assert.AreEqual(Made, Ask(store, Here).Stamp);
            Assert.AreEqual(9, Ask(store, Near).Stamp.Generator);
        }

        /// <summary>A file of format 1, as it was written when the format was new: this and every later version reads it.</summary>
        [Test]
        public void AFileOfFormat1_IsRead(){
            const string path = "Assets/Engine/Tests/EditMode/Data/region-format-1.bytes";
            if (!File.Exists(path)){
                Visit();
                Assert.IsTrue(_manager.AddChunk(Here, Ground(1), out _));
                Put(Here, 5, "std:Torch");
                Put(Here, 6, "std:Dirt");
                Assert.IsTrue(_kept.SaveNow());
                Directory.CreateDirectory("Logs");
                File.Copy(Regions()[0], "Logs/region-format-1.bytes", true);
                Assert.Fail($"{path} is missing; Logs has one to check in");
            }

            Directory.CreateDirectory(Path.Combine(_folder, SavedChunks.FolderName));
            File.Copy(path, FileOf(Here));
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("std:Torch", Name(Here, 5));
            Assert.AreEqual("std:Dirt", Name(Here, 6));
            Assert.AreEqual("std:Granite", Name(Here, 0));
            Assert.AreEqual(float.NegativeInfinity, _kept.DamagedAt);
        }

        // ── An edit at every moment of a save ────────────────────────────────

        [Test]
        public void AnEditDuringASave_IsInTheNextOne([Values] bool chunkLeaves){
            for (int steps = 0; steps < 7; steps++){
                Visit();
                Generate(Here);
                Generate(Near);
                Put(Here, 5, "std:Torch");
                Put(Near, 5, "std:Torch");
                _kept.StartSave(true);
                for (int i = 0; i < steps; i++){
                    _kept.StepSave();
                    if (i > 2) Thread.Sleep(5);
                }

                Put(Here, 6, "std:Dirt");
                Put(Near, 6, "std:Dirt");
                if (chunkLeaves){
                    _manager.UnloadChunk(Here);
                    _manager.UnloadChunk(Near);
                    _kept.Update();
                }

                Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
                Visit();
                foreach (int2 chunk in new[]{ Here, Near }){
                    Assert.IsTrue(Come(chunk));
                    Assert.AreEqual(("std:Torch", "std:Dirt"), (Name(chunk, 5), Name(chunk, 6)), $"{chunk} after {steps} steps");
                }

                End();
                Directory.Delete(_folder, true);
            }
        }

        /// <summary>A save over many frames takes at most one chunk in each, and quitting in its middle writes the rest at once.</summary>
        [Test]
        public void ASaveTakesOneChunkAFrame_AndQuittingInItsMiddleLosesNothing(){
            Visit();
            List<int2> chunks = new();
            for (int i = 0; i < 110; i++) chunks.Add(new int2(i % 10 * 3, i / 10 * 3)); // over four regions
            foreach (int2 chunk in chunks){
                Generate(chunk);
                Put(chunk, 5, "std:Torch");
            }

            _kept.StartSave(true);
            for (int i = 0; i < 20; i++){
                int before = _kept.StillToCopy;
                _kept.StepSave();
                Assert.LessOrEqual(before - _kept.StillToCopy, 1, "copied in one frame");
            }

            Assert.IsTrue(_kept.Saving, "20 frames, 110 chunks");
            Assert.Less(_kept.StillToCopy, 110, "it goes on");
            foreach (int2 chunk in chunks) Put(chunk, 6, "std:Dirt");
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Assert.IsFalse(_kept.Saving);
            Assert.AreEqual(4, Regions().Length);
            Visit();
            foreach (int2 chunk in chunks){
                Assert.IsTrue(Come(chunk));
                Assert.AreEqual(("std:Torch", "std:Dirt"), (Name(chunk, 5), Name(chunk, 6)));
            }
        }

        /// <summary>Chunks that left memory are written on their own, and what is loaded waits for the next whole save.</summary>
        [Test]
        public void CopiesAreWritten_WithoutTheLoadedChunks(){
            Visit();
            Generate(Here);
            Generate(Beyond);
            Put(Here, 5, "std:Torch");
            Put(Beyond, 5, "std:Torch");
            Assert.IsFalse(_kept.CopiesWait);
            _manager.UnloadChunk(Here);
            Settle();
            Assert.IsTrue(_kept.CopiesWait);
            _kept.StartSave(false);
            Settle();
            Assert.IsFalse(_kept.CopiesWait);
            Assert.AreEqual((0L, 1), (_kept.Bytes, _kept.CopyCount), "the copy stays for a while, but it counts no more");
            Assert.Greater(_kept.CleanBytes, 0);
            Assert.AreEqual(1, Regions().Length);
            _kept.MaxCleanBytes = 0;
            _kept.Update();
            Assert.AreEqual((0L, 0), (_kept.CleanBytes, _kept.CopyCount));
            _kept.MaxCleanBytes = 1 << 20;
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("std:Torch", Name(Here, 5));
        }

        // ── A disk that does not work ────────────────────────────────────────

        [Test]
        public void AFullDisk_LosesNothing_AndSaysSoUntilAllIsWritten(){
            Visit();
            Generate(Here);
            Generate(Beyond);
            Put(Here, 5, "std:Torch");
            Put(Beyond, 5, "std:Torch");
            Assert.IsTrue(_kept.SaveNow());
            Put(Here, 6, "std:Dirt");
            Put(Beyond, 6, "std:Dirt");
            _store.BeforeWrite = region => {
                if (region.Equals(RegionFile.RegionOf(Here))) throw new IOException("There is not enough space on the disk.");
            };
            for (int i = 0; i < 3; i++){
                LogAssert.Expect(LogType.Error, new Regex("could not be written"));
                Assert.IsFalse(_kept.SaveNow());
                StringAssert.Contains("not enough space", _kept.Problem);
            }

            _manager.UnloadChunk(Here);
            _manager.UnloadChunk(Beyond);
            Assert.IsTrue(_kept.HasCopy(Here), "only memory has the last edit");
            Assert.IsFalse(_kept.HasCopy(Beyond), "the other region was written");
            _store.BeforeWrite = null;
            _kept.StartSave(false);
            Settle();
            Assert.IsNotNull(_kept.Problem, "a save of the copies does not say that all is well");
            Assert.IsTrue(_kept.SaveNow());
            Assert.IsNull(_kept.Problem);
            Visit();
            foreach (int2 chunk in new[]{ Here, Beyond }){
                Assert.IsTrue(Come(chunk));
                Assert.AreEqual(("std:Torch", "std:Dirt"), (Name(chunk, 5), Name(chunk, 6)));
            }
        }

        /// <summary>Beyond the limit an edit falls back to what the disk has, and only without that to the generator.</summary>
        [Test]
        public void TheLimit_FallsBackToTheDisk(){
            Visit();
            Generate(Here);
            Put(Here, 5, "std:Torch");
            Assert.IsTrue(_kept.SaveNow());
            Put(Here, 6, "std:Dirt");
            _manager.UnloadChunk(Here);
            LogAssert.Expect(LogType.Error, new Regex("are lost"));
            _kept.MaxBytes = 0;
            Settle();
            Assert.AreEqual(1, _kept.EditsLost);
            Assert.IsFalse(_kept.HasCopy(Here));
            Assert.IsTrue(Come(Here), "from the disk");
            Assert.AreEqual("std:Torch", Name(Here, 5));
            Assert.AreNotEqual("std:Dirt", Name(Here, 6));
        }

        /// <summary>The thread may be at any point of its work: what was given to it is written before it ends.</summary>
        [Test]
        public void TheEndOfTheStore_WritesWhatItWasGiven_AndLaterSavesFail(){
            Visit();
            Generate(Here);
            Put(Here, 5, "std:Torch");
            _kept.StartSave(true);
            Settle(() => _kept.Saving && _store.Waiting == 0 && Regions().Length == 0);
            _store.Dispose();
            Assert.AreEqual(1, Regions().Length);
            Put(Here, 6, "std:Dirt");
            Assert.IsFalse(_kept.SaveNow(), "it says so and does not hang");
            Assert.IsNotNull(_kept.Problem);
        }

        // ── Files that are damaged, missing or not to be read now ────────────

        [Test]
        public void ACopyBesideAMissingFile_Counts(){
            TwoSaves();
            string file = FileOf(Here);
            File.Delete(file); // between the two renames of a save
            Visit();
            Assert.Greater(_kept.DamagedAt, float.NegativeInfinity);
            Assert.IsFalse(_kept.DamageLost);
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("first", State(Here));
            Put(Beyond, "std:Dirt"); // somewhere else
            Assert.IsTrue(_kept.SaveNow());
            Assert.IsTrue(File.Exists(file), "the save made it whole again");
            Visit();
            Assert.AreEqual(float.NegativeInfinity, _kept.DamagedAt, "once is enough");
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("first", State(Here));
        }

        /// <summary>Cut short or with a wrong byte anywhere, a file gives its chunks, the older ones of its copy, or says that they are lost.</summary>
        [Test]
        public void ADamagedFile_IsNeverTakenForAnEmptyOne([Values] bool copyThere){
            TwoSaves();
            string file = FileOf(Here), copy = file + SafeFile.Backup;
            byte[] whole = File.ReadAllBytes(file), older = File.ReadAllBytes(copy);
            Random random = new(99);
            int good = 0, old = 0, lost = 0;
            SavedChunks.PauseMs = 0;
            LogAssert.ignoreFailingMessages = true;
            for (int i = 0; i < 60; i++){
                byte[] bytes = (byte[])whole.Clone();
                if (i < 25) Array.Resize(ref bytes, i < 5 ? i : random.NextInt(whole.Length));
                else bytes[i < 35 ? i - 25 : i < 45 ? random.NextInt(RegionFile.HeadBytes) : random.NextInt(whole.Length)] ^= (byte)(1 << random.NextInt(8));
                File.WriteAllBytes(file, bytes);
                if (copyThere) File.WriteAllBytes(copy, older);
                else File.Delete(copy);
                Visit();
                bool came = Come(Here);
                string state = came ? State(Here) : "none";
                bool said = _kept.DamagedAt > float.NegativeInfinity;
                string at = $"case {i}: {state}";
                if (state == "second") good++;
                else if (state == "first"){
                    Assert.IsTrue(copyThere && said && !_kept.DamageLost, at);
                    old++;
                }
                else{
                    Assert.IsTrue(!copyThere && said && _kept.DamageLost, at);
                    Assert.IsFalse(_kept.IsEdited(Here), at);
                    lost++;
                }

                End();
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(file), "looking changes nothing");
            }

            LogAssert.ignoreFailingMessages = false;
            TestContext.WriteLine($"{good} whole, {old} older, {lost} lost");
            Assert.Greater(good, 0);
            Assert.Greater(copyThere ? old : lost, 20);
        }

        [Test]
        public void ADamagedFile_IsKeptOnce_AndNeverBecomesTheCopy(){
            TwoSaves();
            string file = FileOf(Here), copy = file + SafeFile.Backup;
            byte[] older = File.ReadAllBytes(copy), broken = File.ReadAllBytes(file);
            broken[30] ^= 4;
            File.WriteAllBytes(file, broken);
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("first", State(Here));
            Put(Here, 8, "std:Dirt");
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            string[] aside = Directory.GetFiles(Path.GetDirectoryName(file)!, "*" + SafeFile.Corrupt + "*");
            Assert.AreEqual(1, aside.Length);
            CollectionAssert.AreEqual(broken, File.ReadAllBytes(aside[0]));
            CollectionAssert.AreEqual(older, File.ReadAllBytes(copy), "the good copy stays");
            Put(Here, 9, "std:Dirt");
            Assert.IsTrue(_kept.SaveNow());
            Assert.AreEqual(1, Directory.GetFiles(Path.GetDirectoryName(file)!, "*" + SafeFile.Corrupt + "*").Length);
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.AreEqual(("std:Dirt", "std:Dirt"), (Name(Here, 8), Name(Here, 9)));
        }

        /// <summary>A record goes bad while the game runs: memory has the chunk, so the next save writes it from there, not from the old copy.</summary>
        [Test]
        public void ABadRecord_WhoseChunkIsInMemory_IsWrittenFromThere(){
            TwoSaves();
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.IsTrue(Come(Near));
            Assert.AreEqual("second", State(Here));
            BreakRecord(Here);
            Put(Near, 8, "std:Dirt");
            Assert.IsTrue(_kept.SaveNow(), "one save finds it and writes it");
            Assert.AreEqual(float.NegativeInfinity, _kept.DamagedAt, "nothing is lost, so nothing is said");
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("second", State(Here));
        }

        /// <summary>The same with the chunk far away: the copy has an older state, and the others of the region keep theirs.</summary>
        [Test]
        public void ABadRecord_OfAChunkFarAway_ComesFromTheCopy(){
            TwoSaves();
            Visit();
            Assert.IsTrue(Come(Near));
            BreakRecord(Here);
            Put(Near, 8, "std:Dirt");
            Assert.IsTrue(_kept.SaveNow());
            Assert.Greater(_kept.DamagedAt, float.NegativeInfinity);
            Assert.IsFalse(_kept.DamageLost);
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("first", State(Here));
            Assert.AreEqual("second", State(Near));
        }

        [Test]
        public void AHeldFile_IsWaitedFor_AndNeverGenerated(){
            TwoSaves();
            Visit();
            _kept.HeldFor = 0.3f;
            using (new FileStream(FileOf(Here), FileMode.Open, FileAccess.Read, FileShare.None)){
                Assert.IsTrue(_kept.WaitsForDisk(Here));
                Settle(() => !_kept.TakeArrival(), false);
                Assert.IsTrue(_kept.DiskWaits, "the world is not loaded");
                Assert.IsFalse(_kept.MayLoad(Here));
                Assert.IsTrue(_kept.WaitsForDisk(Here), "nobody generates it");
                Assert.IsTrue(_kept.MayLoad(Beyond), "the rest goes on");
            }

            Settle(() => !_kept.MayLoad(Here), false); // tried again after a while
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("second", State(Here));
            Assert.AreEqual(float.NegativeInfinity, _kept.DamagedAt);
        }

        /// <summary>Many chunks wait for one file that somebody has: one try answers them all, so nothing else waits for long.</summary>
        [Test]
        public void AHeldFile_IsTriedOnce_ForAllThatWaitForIt(){
            Visit();
            List<int2> chunks = new();
            for (int i = 0; i < 20; i++) chunks.Add(new int2(i % 5, i / 5));
            foreach (int2 chunk in chunks.Append(Beyond)) Put(chunk, "std:Torch");
            Assert.IsTrue(_kept.SaveNow());
            Visit();
            _kept.HeldFor = 0.05f;
            int tries = 0;
            using ManualResetEventSlim allAsked = new();
            _store.BeforeRead = path => {
                allAsked.Wait(5000);
                if (path != FileOf(Here + new int2(0, 4)) || Interlocked.Increment(ref tries) > 1) return;
                throw new IOException("somebody has it (this error belongs to the test)", unchecked((int)0x80070020));
            };
            foreach (int2 chunk in chunks) Assert.IsTrue(_kept.WaitsForDisk(chunk));
            Assert.IsTrue(_kept.WaitsForDisk(Beyond));
            allAsked.Set();
            Settle(() => !_kept.HasCopy(Beyond), false);
            Assert.AreEqual(1, Volatile.Read(ref tries), "one for 20 chunks");
            foreach (int2 chunk in chunks) Assert.IsFalse(_kept.HasCopy(chunk));
            foreach (int2 chunk in chunks){
                Settle(() => !_kept.HasCopy(chunk) && !_kept.MayLoad(chunk), false);
                Assert.IsTrue(Come(chunk));
                Assert.AreEqual("std:Torch", Name(chunk, 5));
            }

            Assert.AreEqual(float.NegativeInfinity, _kept.DamagedAt);
        }

        /// <summary>A drive that does not answer says nothing about the file: it is tried again. A bad place on the disk is damage.</summary>
        [TestCase(433, "second", Description = "the device is gone")]
        [TestCase(21, "second", Description = "the device is not ready")]
        [TestCase(1167, "second", Description = "the device is not connected")]
        [TestCase(23, "first", Description = "a bad place on the disk")]
        public void AnErrorWhileReading_IsDamageOnlyWhenTheFileIsToBlame(int number, string state){
            TwoSaves();
            Visit();
            SavedChunks.PauseMs = 1;
            _kept.HeldFor = 0.05f;
            bool damage = state == "first";
            string file = FileOf(Here);
            int errors = damage ? int.MaxValue : 2;
            _store.BeforeRead = path => {
                if (path == file && Interlocked.Decrement(ref errors) >= 0) throw new IOException("this error belongs to the test", unchecked((int)0x80070000) | number);
            };
            Assert.IsTrue(Come(Here));
            Assert.AreEqual(state, State(Here));
            Assert.AreEqual(damage, _kept.DamagedAt > float.NegativeInfinity);
        }

        /// <summary>The drive goes away while a file is put together: that save fails, and the file is not taken for a damaged one.</summary>
        [Test]
        public void ADriveThatDoesNotAnswerDuringASave_IsNoDamage(){
            TwoSaves();
            byte[] before = File.ReadAllBytes(FileOf(Here));
            Visit();
            Assert.IsTrue(Come(Near));
            Put(Near, 8, "std:Dirt");
            _store.BeforeRead = _ => throw new IOException("this error belongs to the test", unchecked((int)0x80070000) | 433);
            LogAssert.Expect(LogType.Error, new Regex("could not be written"));
            Assert.IsFalse(_kept.SaveNow());
            CollectionAssert.AreEqual(before, File.ReadAllBytes(FileOf(Here)));
            _store.BeforeRead = null;
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Assert.IsEmpty(Aside());
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("second", State(Here));
        }

        /// <summary>Too little memory while a chunk is unpacked says nothing about the file.</summary>
        [Test]
        public void TooLittleMemoryWhileReading_IsNoDamage([Values] bool asMonoSaysIt){
            TwoSaves();
            Visit();
            _kept.HeldFor = 0.05f;
            int errors = 2;
            _store.BeforeInflate = () => {
                if (Interlocked.Decrement(ref errors) < 0) return;
                throw asMonoSaysIt ? new IOException("Not enough memory") : new OutOfMemoryException();
            };
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("second", State(Here));
            Assert.AreEqual(float.NegativeInfinity, _kept.DamagedAt);
            Assert.IsTrue(_kept.SaveNow());
            Assert.IsEmpty(Aside());
        }

        /// <summary>A chunk that could not be taken over when it left: what the last save had is there again.</summary>
        [Test]
        public void AChunkThatCannotBeKept_FallsBackToTheDisk(){
            TwoSaves();
            Visit();
            Assert.IsTrue(Come(Here));
            Put(Here, 6, "std:Torch");
            _kept.FailsToKeep = true;
            LogAssert.Expect(LogType.Error, new Regex("could not be kept"));
            _manager.UnloadChunk(Here);
            _kept.FailsToKeep = false;
            Assert.Greater(_kept.LostAt, float.NegativeInfinity);
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("second", State(Here));
        }

        /// <summary>The bytes are as they were written, but they are no chunk: the copy counts, and nobody asks for ever.</summary>
        [Test]
        public void ARecordThatCannotBeUnpacked_ComesFromTheCopy(){
            TwoSaves();
            string file = FileOf(Here);
            byte[] bytes = File.ReadAllBytes(file);
            RegionFile.Record[] table = RegionFile.ReadHead(bytes, bytes.Length, RegionFile.RegionOf(Here));
            ref RegionFile.Record record = ref table[RegionFile.IndexOf(Here)];
            for (int i = 0; i < record.Length; i++) bytes[record.Offset + i] = 0xFF;
            record.Crc = Crc32.Of(bytes, (int)record.Offset, (int)record.Length);
            RegionFile.WriteHead(bytes, RegionFile.RegionOf(Here), table);
            File.WriteAllBytes(file, bytes);
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("first", State(Here));
            Assert.Greater(_kept.DamagedAt, float.NegativeInfinity);
            Assert.IsTrue(Come(Near));
            Assert.AreEqual("second", State(Near));
        }

        /// <summary>The drive with the worlds goes while a save runs: what is on it is not lost, and is there again when the drive is.</summary>
        [Test]
        public void ADriveThatGoesAway_LosesNothing(){
            TwoSaves();
            Visit();
            _kept.HeldFor = 0.05f;
            Assert.IsTrue(Come(Near));
            Put(Near, 8, "std:Dirt");
            Generate(Beyond); // in a region that has no file yet
            Put(Beyond, 8, "std:Dirt");
            string away = _folder + "-away";
            Directory.Move(_folder, away);
            try{
                for (int i = 0; i < 2; i++) LogAssert.Expect(LogType.Error, new Regex("could not be written"));
                Assert.IsFalse(_kept.SaveNow());
                Assert.IsFalse(Directory.Exists(_folder), "no second world is begun");
                Assert.IsTrue(_kept.WaitsForDisk(Here));
                Settle(() => !_kept.TakeArrival(), false);
                Assert.IsTrue(_kept.WaitsForDisk(Here), "it is not generated");
                Assert.IsTrue(_kept.IsEdited(Here));
            }
            finally{
                Directory.Move(away, _folder);
            }

            Assert.IsTrue(Come(Here));
            Assert.AreEqual("second", State(Here));
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Assert.AreEqual(float.NegativeInfinity, _kept.DamagedAt);
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.IsTrue(Come(Near));
            Assert.AreEqual(("second", "std:Dirt"), (State(Here), Name(Near, 8)));
        }

        /// <summary>An error nobody expected on the thread: nobody waits for ever, and the next try works.</summary>
        [Test]
        public void AnUnexpectedErrorOnTheThread_IsAFailedSave_AndAReadIsTriedAgain(){
            TwoSaves();
            Visit();
            _kept.HeldFor = 0.05f;
            int errors = 1;
            _store.BeforeTask = () => {
                if (Interlocked.Decrement(ref errors) >= 0) throw new InvalidOperationException("this error belongs to the test");
            };
            LogAssert.Expect(LogType.Error, new Regex("goes on after an error"));
            Assert.IsTrue(Come(Here), "asked for again");
            Assert.AreEqual("second", State(Here));
            Put(Here, 8, "std:Dirt");
            errors = 1;
            LogAssert.Expect(LogType.Error, new Regex("goes on after an error"));
            Assert.IsFalse(_kept.SaveNow());
            Assert.IsNotNull(_kept.Problem);
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("std:Dirt", Name(Here, 8));
        }

        /// <summary>The error comes while half a region waits for the rest: the save does not say that all is saved.</summary>
        [Test]
        public void AnErrorInTheMiddleOfARegion_IsAFailedSave(){
            TwoSaves();
            Visit();
            _kept.HeldFor = 0.05f;
            Assert.IsTrue(Come(Here));
            Put(Here, 8, "std:Dirt");
            Generate(Near + new int2(1, 0));
            Put(Near + new int2(1, 0), 8, "std:Dirt");
            int tasks = 0, errors = 0;
            _store.BeforeTask = () => {
                Interlocked.Increment(ref tasks);
                if (Interlocked.Decrement(ref errors) >= 0) throw new InvalidOperationException("this error belongs to the test");
            };
            _kept.StartSave(true);
            for (int i = 0; i < 500 && Volatile.Read(ref tasks) == 0; i++){
                _kept.StepSave();
                Thread.Sleep(2);
            }

            Assert.IsTrue(_kept.Saving, "the rest of the region is still to come");
            Volatile.Write(ref errors, 1);
            LogAssert.Expect(LogType.Error, new Regex("goes on after an error"));
            Assert.IsTrue(_kept.WaitsForDisk(Near));
            for (int i = 0; i < 500 && Volatile.Read(ref errors) > 0; i++) Thread.Sleep(2);
            for (int i = 0; i < 500 && _kept.Saving; i++){
                _kept.StepSave();
                Thread.Sleep(2);
            }

            Assert.IsFalse(_kept.Saving);
            Assert.IsNotNull(_kept.Problem);
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("std:Dirt", Name(Here, 8));
        }

        /// <summary>Another world begins while chunks are being copied for a save: their memory goes once, and the files stay as they are.</summary>
        [Test]
        public void AWorldThatIsDroppedDuringASave_LeavesItsFiles([Values] bool packed){
            TwoSaves();
            byte[] before = File.ReadAllBytes(FileOf(Here));
            Visit();
            Assert.IsTrue(Come(Here));
            Assert.IsTrue(Come(Near));
            Put(Here, 8, "std:Dirt");
            Put(Near, 8, "std:Dirt");
            _kept.StartSave(true);
            _kept.StepSave();
            JobHandle.ScheduleBatchedJobs();
            if (packed) Thread.Sleep(100);
            _kept.Clear();
            Assert.IsFalse(_kept.Saving);
            _kept.StepSave();
            Assert.IsFalse(_kept.SaveNow());
            StringAssert.Contains("not saved", _kept.Problem);
            End();
            CollectionAssert.AreEqual(before, File.ReadAllBytes(FileOf(Here)));
        }

        [Test]
        public void AFileThatCannotBeRead_StopsTheWorld_AndStays(){
            TwoSaves();
            string file = FileOf(Here);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.IsTrue(SafeFile.IsHeld(Assert.Throws<IOException>(() => SavedChunks.Open(_folder))));
            byte[] newer = File.ReadAllBytes(file);
            RegionFile.Put16(newer, 4, 2);
            RegionFile.Put32(newer, 6, Crc32.Of(newer, 0, 6));
            File.WriteAllBytes(file, newer);
            Assert.Throws<NewerFormatException>(() => SavedChunks.Open(_folder));
            CollectionAssert.AreEqual(newer, File.ReadAllBytes(file));
        }

        /// <summary>A record with a part this version does not know, in a file of the format it knows: it is not shown, not generated, and stays as it is.</summary>
        [Test]
        public void ARecordOfANewerVersion_StopsTheWorld_AndStays(){
            TwoSaves();
            PackedChunk packed;
            using (ChunkNames names = new(_registry, KeptChunksTests.Biomes)){
                ChunkVoxelData ground = Ground(5);
                Assert.IsTrue(PackedChunk.TryPack(ground, names, out packed));
                ground.Dispose();
            }

            PackedChunk newer = KeptChunksTests.Newer(packed, true);
            packed.Free();
            byte[] raw = new byte[ChunkStamp.Bytes + newer.Length];
            RegionFile.Put16(raw, 0, 1);
            for (int i = 0; i < newer.Length; i++) raw[ChunkStamp.Bytes + i] = newer.Bytes[i];
            newer.Free();
            byte[] record = PutRecord(Here, raw);
            Visit();
            Assert.IsTrue(_kept.WaitsForDisk(Here));
            Settle(() => !_kept.TakeArrival());
            Assert.IsTrue(_kept.TakeNewer());
            Assert.IsFalse(_kept.TakeNewer(), "said once");
            Assert.IsTrue(_kept.WaitsForDisk(Here), "nobody generates it");
            Assert.IsFalse(_kept.MayLoad(Here));
            Assert.AreEqual(float.NegativeInfinity, _kept.DamagedAt);
            Assert.IsTrue(Come(Near));
            Put(Near, 8, "std:Dirt");
            Assert.IsTrue(_kept.SaveNow(), "the rest of the region is saved");
            End();
            byte[] bytes = File.ReadAllBytes(FileOf(Here));
            RegionFile.Record after = RegionFile.ReadHead(bytes, bytes.Length, RegionFile.RegionOf(Here))[RegionFile.IndexOf(Here)];
            CollectionAssert.AreEqual(record, bytes.Skip((int)after.Offset).Take((int)after.Length));
        }

        /// <summary>The chunk was edited, left and came back while its old state was still on the way: the answer is dropped.</summary>
        [Test]
        public void AnAnswerThatComesTooLate_ChangesNothing(){
            TwoSaves();
            Visit();
            Assert.IsTrue(_kept.WaitsForDisk(Here));
            Assert.IsFalse(_kept.MayLoad(Here), "asked for once");
            Generate(Here); // cannot happen, but must not harm
            Put(Here, 10, "std:Dirt");
            Settle(() => !_kept.TakeArrival());
            Assert.IsFalse(_kept.HasCopy(Here));
            _manager.UnloadChunk(Here);
            Settle();
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("std:Dirt", Name(Here, 10));
        }

        // ── Voxels this version does not have ────────────────────────────────

        [Test]
        public void VoxelsThisVersionDoesNotHave_KeepTheirName(){
            Visit();
            ChunkVoxelData all = KeptChunksTests.EveryVoxel(_registry, 5);
            Assert.IsTrue(_manager.AddChunk(Here, KeptChunksTests.Copy(all), out _));
            Put(Here, 5, "std:Torch");
            ChunkVoxelData was = KeptChunksTests.Copy(Data(Here));
            Assert.IsTrue(_kept.SaveNow());

            Visit(_few);
            Assert.IsTrue(Come(Here), "the chunk is there all the same");
            ushort[] stand = Ids(Data(Here)).Where(id => id >= _few.FirstUnknown).ToArray();
            Assert.Greater(stand.Length, 2, "one id for each of them");
            VoxelVariantTable variants = _few.GetVariantTable();
            Assert.IsTrue(_few.TryGetId("std:CottonRed", out ushort look));
            foreach (ushort id in stand){
                Assert.AreEqual(look, variants.BaseOf(id));
                AssertErrorCube(_few.GetVoxelGenData().VoxelRenderDefs[id]);
            }

            Put(Here, 6, "std:Torch");
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);

            Visit();
            Assert.IsTrue(Come(Here));
            Put(Here, 6, KeptChunksTests.Says(_registry, was.GetVoxel(new int3(4, 6, 7))));
            KeptChunksTests.AssertSame(was, Data(Here));
            all.Dispose();
            was.Dispose();
        }

        /// <summary>A full solid block, each side one whole face with the error texture, which comes first in the solid array.</summary>
        private void AssertErrorCube(Voxel.VoxelDef def){
            Assert.AreEqual((MeshLayer.Solid, true, true, 16), (def.MeshLayer, def.Collision, def.HidesNeighbourFaces, (int)def.FloorHeight));
            Assert.AreEqual(VoxelLightLimits.MaxLevel, def.LightAttenuation);
            Assert.IsTrue(_few.TryGetTextureIndex(Resources.Load<Texture2D>("Artwork/TexError"), MeshLayer.Solid, out ushort error));
            Assert.AreEqual(0, def.Always.y);
            foreach (uint2 side in new[]{ def.Right, def.Left, def.Up, def.Down, def.Front, def.Back }){
                Assert.AreEqual(1, side.y);
                Assert.AreEqual(error, _few.QuadTexPairs[(int)side.x] >> 16);
            }
        }

        // ── The list of all voxels of a world ────────────────────────────────

        private string ListPath => Path.Combine(_folder, WorldVoxels.FileName);

        private void SaveWith(params string[] voxels){
            Visit();
            Generate(Here);
            for (int i = 0; i < voxels.Length; i++) Put(Here, 5 + i, voxels[i]);
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
        }

        [Test]
        public void WhatIsMissing_IsKnownBeforeAnyChunkIsRead(){
            SaveWith("std:" + Gone, "std:Torch");
            Assert.IsEmpty(_kept.MissingVoxels);
            Visit(_few);
            CollectionAssert.AreEqual(new[]{ "std:" + Gone }, _kept.MissingVoxels);

            // The list only grows: the last one in the world is replaced, and the voxel is still named
            Assert.IsTrue(Come(Here));
            Put(Here, 5, "std:Basalt");
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            StringAssert.Contains("std:Basalt", File.ReadAllText(ListPath), "it was written anew");
            Visit(_few);
            CollectionAssert.AreEqual(new[]{ "std:" + Gone }, _kept.MissingVoxels);
            Visit();
            Assert.IsEmpty(_kept.MissingVoxels);

            VoxelRenames.ForTests = VoxelRenames.Parse("{ \"renames\": [ { \"from\": \"std:" + Gone + "\", \"to\": \"std:Basalt\" } ] }");
            Visit(_few);
            Assert.IsEmpty(_kept.MissingVoxels, "renamed is not missing");
        }

        /// <summary>It is on the disk before the region file with a new name is, and a save without a new one leaves it alone.</summary>
        [Test]
        public void TheList_ComesBeforeTheChunks(){
            Visit();
            Generate(Here);
            Put(Here, 5, "std:Torch");
            bool listFirst = false;
            string region = FileOf(Here);
            _store.BeforeCompose = () => listFirst = File.ReadAllText(ListPath).Contains("std:Torch") && !File.Exists(region);
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Assert.IsTrue(listFirst);
            File.SetLastWriteTimeUtc(ListPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Put(Here, 6, "std:Torch");
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Assert.AreEqual(2020, File.GetLastWriteTimeUtc(ListPath).Year, "nothing new");
        }

        public enum ListFault{ Gone, Cut, NoJson, Empty, NoVoxels }

        /// <summary>Nothing depends on the list: the world opens without it, and it is made again from what is read and written.</summary>
        [Test]
        public void AListThatIsGoneOrDamaged_IsMadeAgain([Values] ListFault fault){
            SaveWith("std:" + Gone, "std:Torch");
            End();
            string was = File.ReadAllText(ListPath);
            if (fault == ListFault.Gone) File.Delete(ListPath);
            else File.WriteAllText(ListPath, fault switch{ ListFault.Cut => was[..(was.Length / 2)], ListFault.NoJson => "\0\0\0", ListFault.Empty => "", _ => "{ \"format\": 1 }" });
            File.Delete(ListPath + SafeFile.Backup);
            Visit(_few);
            Assert.IsEmpty(_kept.MissingVoxels);
            Assert.IsTrue(Come(Here), "the chunk has its own names");
            Assert.AreEqual(1, Ids(Data(Here)).Count(id => id >= _few.FirstUnknown));
            Put(Here, 8, "std:Dirt");
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            Assert.AreEqual(fault == ListFault.Gone ? 0 : 1, Directory.GetFiles(_folder, "*" + SafeFile.Corrupt + "*").Length, "a damaged one is kept");
            Visit(_few);
            CollectionAssert.AreEqual(new[]{ "std:" + Gone }, _kept.MissingVoxels);
        }

        /// <summary>A list nobody can write or read now costs no edit, and no name that is in it is lost.</summary>
        [Test]
        public void AListSomebodyElseHas_StopsNoSave([Values] bool fromTheStart){
            SaveWith("std:" + Gone);
            End();
            FileStream held = null;
            try{
                if (fromTheStart) held = new FileStream(ListPath, FileMode.Open, FileAccess.Read, FileShare.None);
                Visit();
                held ??= new FileStream(ListPath, FileMode.Open, FileAccess.Read, FileShare.None);
                Generate(Near);
                Put(Near, 5, "std:Torch");
                Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
                Assert.IsNull(_kept.Problem);
            }
            finally{
                held?.Dispose();
            }

            End(); // the last chance to write it
            string list = File.ReadAllText(ListPath);
            StringAssert.Contains("std:Torch", list);
            StringAssert.Contains("std:" + Gone, list);
        }

        [Test]
        public void AListOfANewerVersion_StaysAsItIs(){
            SaveWith("std:" + Gone);
            End();
            string newer = File.ReadAllText(ListPath).Replace("\"format\":1", "\"format\":2");
            File.WriteAllText(ListPath, newer);
            Visit();
            Generate(Near);
            Put(Near, 5, "std:Torch");
            Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
            End();
            Assert.AreEqual(newer, File.ReadAllText(ListPath));
            StringAssert.Contains("\"format\":2", newer);
        }

        [Test]
        public void MoreUnknownVoxelsThanIds_ShareTheLast(){
            using ChunkNames names = new(_registry, KeptChunksTests.Biomes);
            List<VoxelKey> keys = new();
            for (int i = 0; i < VoxelRegistry.UnknownIds + 5; i++) keys.Add(new VoxelKey{ Name = $"old:Voxel{i}", Orientation = (byte)(i % 3) });
            int used = 0;
            List<VoxelKey> shared = new();
            using ChunkNames first = names.WithUnknown(keys.Take(10).ToList(), _registry.FirstUnknown, ref used, shared);
            Assert.IsEmpty(shared);
            Assert.AreEqual(10, used);
            using ChunkNames second = first.WithUnknown(keys, _registry.FirstUnknown, ref used, shared);
            CollectionAssert.AreEquivalent(keys.Skip(VoxelRegistry.UnknownIds), shared);
            Assert.AreEqual(VoxelRegistry.UnknownIds, used);
            for (int i = 0; i < keys.Count; i++) Assert.AreEqual(_registry.FirstUnknown + math.min(i, VoxelRegistry.UnknownIds - 1), second.Ids[keys[i]]);
            Assert.AreEqual(keys[3].Name, second.Voxels[_registry.FirstUnknown + 3].Name);
            Assert.AreEqual(keys[VoxelRegistry.UnknownIds - 1].Name, second.Voxels[_registry.FirstUnknown + VoxelRegistry.UnknownIds - 1].Name);
        }

        /// <summary>More unknown voxels than free ids: some lose their name in the next save, so the file that has it is kept, once.</summary>
        [Test]
        public void AFileWithTooManyUnknownVoxels_IsKept(){
            Visit();
            ChunkVoxelData all = KeptChunksTests.EveryVoxel(_registry, 5);
            Assert.IsTrue(_manager.AddChunk(Here, all, out _));
            Put(Here, 5, "std:Torch");
            Put(Near, "std:Torch");
            Assert.IsTrue(_kept.SaveNow());
            byte[] before = File.ReadAllBytes(FileOf(Here));
            string[] known ={ "Torch", "Dirt", "Stone", "Granite", "Sand", "CottonRed" };
            string[] others = Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages").SelectMany(p => p.voxel).Where(v => v && !known.Contains(v.name)).Select(v => v.name).ToArray();
            VoxelRegistry least = KeptChunksTests.Registry(false, out GameObject host, others);
            try{
                Visit(least);
                Assert.IsTrue(Come(Here));
                Assert.AreEqual(VoxelRegistry.UnknownIds, Ids(Data(Here)).Count(id => id >= least.FirstUnknown), "the test wants all of them used");
                Assert.IsTrue(Come(Near));
                Put(Near, 8, "std:Dirt");
                Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
                CollectionAssert.AreEqual(before, File.ReadAllBytes(Aside().Single()));
                Put(Near, 9, "std:Dirt");
                Assert.IsTrue(_kept.SaveNow(), _kept.Problem);
                Assert.AreEqual(1, Aside().Length, "once for what was read");
            }
            finally{
                End();
                least.Dispose();
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void ARenamedVoxel_IsFoundUnderItsOldName(){
            Visit();
            Generate(Here);
            Put(Here, 5, "std:" + Gone);
            Assert.IsTrue(_kept.SaveNow());
            VoxelRenames.ForTests = VoxelRenames.Parse("{ \"renames\": [ { \"from\": \"std:" + Gone + "\", \"to\": \"std:Basalt\" } ] }");
            Visit(_few);
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("std:Basalt", Name(Here, 5));
        }

        /// <summary>Renamed twice: the oldest name finds the voxel as well, and a name that came back is no circle.</summary>
        [Test]
        public void AVoxelRenamedTwice_IsFoundUnderItsFirstName(){
            static string Line(string from, string to) => $"{{ \"from\": \"std:{from}\", \"to\": \"std:{to}\" }}";
            static string To(string name, params string[] lines){
                foreach ((FixedString32Bytes from, FixedString32Bytes to) in VoxelRenames.Parse($"{{ \"renames\": [ {string.Join(",", lines)} ] }}"))
                    if (from == "std:" + name) return to.ToString();
                return null;
            }

            Assert.AreEqual("std:C", To("A", Line("A", "B"), Line("X", "Y"), Line("B", "C")));
            Assert.AreEqual("std:C", To("B", Line("A", "B"), Line("X", "Y"), Line("B", "C")));
            Assert.AreEqual("std:D", To("A", Line("A", "B"), Line("B", "C"), Line("C", "D")));
            Assert.AreEqual("std:B", To("A", Line("B", "C"), Line("A", "B")), "the B of today is another voxel than the one before");
            Assert.AreEqual("std:A", To("B", Line("A", "B"), Line("B", "A")), "renamed back");
            Assert.AreEqual("std:A", To("A", Line("A", "B"), Line("B", "A")));

            Visit();
            Generate(Here);
            Put(Here, 5, "std:" + Gone);
            Assert.IsTrue(_kept.SaveNow());
            VoxelRenames.ForTests = VoxelRenames.Parse($"{{ \"renames\": [ {Line(Gone, "Between")}, {Line("Between", "Basalt")} ] }}");
            Visit(_few);
            Assert.IsTrue(Come(Here));
            Assert.AreEqual("std:Basalt", Name(Here, 5));
        }

        /// <summary>Each line of the game's own list leads to a voxel there is: one in the wrong place or with a wrong name would not.</summary>
        [Test]
        public void TheRenamesOfTheGame_LeadToVoxels(){
            foreach ((FixedString32Bytes from, FixedString32Bytes to) in VoxelRenames.All)
                Assert.IsTrue(_registry.TryGetId(to.ToString(), out ushort _), $"{from} to {to}");
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        /// <summary>Ends the visit that runs, without a save, and opens the world again.</summary>
        private void Visit(VoxelRegistry registry = null){
            End();
            _now = registry ?? _registry;
            Directory.CreateDirectory(_folder); // the world's own, which the session makes
            _store = SavedChunks.Open(_folder);
            _manager = new ChunkManager(_settings);
            _kept = new KeptChunks(_now, _store){ Loaded = _manager };
            _kept.SetBiomes(KeptChunksTests.Biomes);
            _kept.SetStamp(Made);
            _manager.Kept = _kept;
            KeptChunks kept = _kept;
            _manager.ChunkEdited += chunk => kept.Edited(chunk.Position);
        }

        private void End(){
            _manager?.Dispose();
            _kept?.Dispose();
            _store?.Dispose();
            _manager = null;
            _kept = null;
            _store = null;
        }

        /// <summary>One region with <see cref="Here" /> and <see cref="Near" />, saved twice: the copy has the first state, the file the second.</summary>
        private void TwoSaves(){
            Visit();
            foreach (int2 chunk in new[]{ Here, Near }){
                Generate(chunk);
                Put(chunk, 5, "std:Torch");
            }

            Assert.IsTrue(_kept.SaveNow());
            foreach (int2 chunk in new[]{ Here, Near }) Put(chunk, 6, "std:Dirt");
            Assert.IsTrue(_kept.SaveNow());
            End();
        }

        private string State(int2 chunk){
            return (Name(chunk, 5), Name(chunk, 6)) switch{ ("std:Torch", "std:Dirt") => "second", ("std:Torch", _) => "first", _ => "generated" };
        }

        private ChunkVoxelData Ground(uint seed){
            Random random = new(seed);
            ushort[] ids ={ Id("std:Stone"), 0, Id("std:Granite"), Id("std:Sand") };
            ChunkVoxelData data = new(256);
            for (int n = 0; data.Data.Length < VoxelsPerChunk; n++) data.AddVoxels(ids[n % ids.Length], math.min(random.NextInt(1000, 9000), VoxelsPerChunk - data.Data.Length));
            data.CreateBiomes();
            data.CreateSurfaceBiomes();
            return data;
        }

        private void Generate(int2 chunk){
            Assert.IsTrue(_manager.AddChunk(chunk, Ground(math.hash(chunk) | 1), out _));
            _kept.WasLoaded(chunk);
        }

        private void Put(int2 chunk, int y, string name){
            ushort id = name.Contains(',') ? _now.GetAllEntries().First(e => KeptChunksTests.Says(_now, e.Key) == name).Key : Id(name);
            Assert.IsTrue(_manager.SetVoxel(id, new int3(chunk.x * ChunkWidth + 4, y, chunk.y * ChunkDepth + 7)));
        }

        private void Put(int2 chunk, string name){
            Generate(chunk);
            Put(chunk, 5, name);
        }

        private string Name(int2 chunk, int y){
            Assert.IsTrue(_now.TryGetName(_manager.GetVoxel(new int3(chunk.x * ChunkWidth + 4, y, chunk.y * ChunkDepth + 7)), out FixedString32Bytes name));
            return name.ToString();
        }

        private ushort Id(string name){
            Assert.IsTrue(_now.TryGetId(name, out ushort id), name);
            return id;
        }

        private ChunkVoxelData Data(int2 chunk){
            Assert.IsTrue(_manager.TryGetChunk(chunk, out Chunk loaded));
            return loaded.VoxelData;
        }

        private static HashSet<ushort> Ids(ChunkVoxelData data){
            HashSet<ushort> ids = new();
            for (int n = 0; n < data.Data.CompressedLength; n++) ids.Add(data.Data.NodeAt(n).Value);
            return ids;
        }

        private string FileOf(int2 chunk){
            return Path.Combine(_folder, SavedChunks.FolderName, RegionFile.NameOf(RegionFile.RegionOf(chunk)));
        }

        private string[] Regions(){
            string folder = Path.Combine(_folder, SavedChunks.FolderName);
            return Directory.Exists(folder) ? Directory.GetFiles(folder).Where(f => f.EndsWith(RegionFile.Extension)).OrderBy(f => f).ToArray() : Array.Empty<string>();
        }

        /// <summary>The files of the region of <see cref="Here" /> that were kept under another name.</summary>
        private string[] Aside(){
            return Directory.GetFiles(Path.GetDirectoryName(FileOf(Here))!, "*" + SafeFile.Corrupt + "*");
        }

        private void BreakRecord(int2 chunk){
            string file = FileOf(chunk);
            byte[] bytes = File.ReadAllBytes(file);
            RegionFile.Record record = RegionFile.ReadHead(bytes, bytes.Length, RegionFile.RegionOf(chunk))[RegionFile.IndexOf(chunk)];
            bytes[record.Offset + record.Length / 2] ^= 16;
            File.WriteAllBytes(file, bytes);
        }

        /// <summary>Puts other content into the file in the place of a chunk's, with right checksums; gives the bytes of the record.</summary>
        private byte[] PutRecord(int2 chunk, byte[] raw){
            MemoryStream deflated = new();
            using (DeflateStream deflate = new(deflated, CompressionMode.Compress, true)) deflate.Write(raw, 0, raw.Length);
            byte[] record = deflated.ToArray(), file = File.ReadAllBytes(FileOf(chunk));
            RegionFile.Record[] table = RegionFile.ReadHead(file, file.Length, RegionFile.RegionOf(chunk));
            ref RegionFile.Record place = ref table[RegionFile.IndexOf(chunk)];
            place = new RegionFile.Record{ Offset = (uint)file.Length, Length = (uint)record.Length, Unpacked = (uint)raw.Length, Crc = Crc32.Of(record, 0, record.Length), Kind = place.Kind };
            byte[] longer = file.Concat(record).ToArray();
            RegionFile.WriteHead(longer, RegionFile.RegionOf(chunk), table);
            File.WriteAllBytes(FileOf(chunk), longer);
            return record;
        }

        /// <summary>As the data stage does it: from the disk or its copy. False when the generator has to make the chunk.</summary>
        private bool Come(int2 chunk){
            if (_kept.WaitsForDisk(chunk)) Settle(() => !_kept.HasCopy(chunk) && _kept.WaitsForDisk(chunk));
            if (!_kept.HasCopy(chunk)) return false;
            using NativeArray<KeptChunkSource> sources = new(1, Allocator.TempJob);
            using NativeArray<ChunkVoxelData> results = new(1, Allocator.TempJob);
            KeptChunkSource source = _kept.BeginRead(chunk, out JobHandle ready);
            UnsafeUtility.WriteArrayElement(sources.GetUnsafePtr(), 0, source);
            new UnpackChunksJob{ Sources = sources, Names = _kept.Names, View = _now.ViewTable, Results = results }.Schedule(1, 1, ready).Complete();
            Assert.IsTrue(_manager.AddChunk(chunk, results[0], out _));
            _kept.WasLoaded(chunk);
            return true;
        }

        private static ReadChunk Ask(SavedChunks store, int2 chunk){
            store.Want(chunk, 1);
            List<ReadChunk> read = new();
            double until = Time.realtimeSinceStartupAsDouble + 10;
            while (read.Count == 0 && Time.realtimeSinceStartupAsDouble < until) store.Take(new List<Snapshot>(), read, new List<(int2, bool)>(), out _);
            Assert.AreEqual(1, read.Count);
            Assert.AreEqual(ReadState.Good, read[0].State);
            read[0].Packed.Free();
            return read[0];
        }

        /// <summary>Frames go by while <paramref name="busy" />, else until nothing is packed or saved.</summary>
        private void Settle(Func<bool> busy = null, bool saves = true){
            busy ??= () => _kept.IsPacking || _kept.Saving;
            double until = Time.realtimeSinceStartupAsDouble + 10;
            bool still;
            do{
                if (saves) _kept.StepSave();
                _kept.Update();
                Thread.Sleep(1);
            } while ((still = busy()) && Time.realtimeSinceStartupAsDouble < until); // asked once a frame: an arrival is taken by it

            Assert.IsFalse(still, "it did not end");
        }
    }
}
