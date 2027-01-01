using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Data;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.World.Saves;
using Engine.Scripts.WorldGen.Caves;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using static Engine.Scripts.Utils.VoxelConstants;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;
using Random = Unity.Mathematics.Random;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The edited chunks and those round them come back as they were (<see cref="KeptChunks" />), with the shipped voxels:
    ///     what is packed, who is kept, and what happens when it takes too much memory. The way through the running world is in
    ///     the PlayMode tests.
    /// </summary>
    [Category(TestAreas.Saves)]
    public unsafe class KeptChunksTests{
        internal static readonly string[] Biomes ={ "Ocean", "Desert", "Taiga", "Swamp" };
        private static readonly int2 Here = new(3, -4), Far = new(40, 40);

        private GameObject _host, _otherHost;
        private VoxelRegistry _registry, _other; // the second has the same voxels under other ids
        private VoxelEngineSettings _settings;
        private ChunkManager _manager;
        private KeptChunks _kept;
        private ChunkVoxelData _all; // every voxel there is, with biomes and cave biomes

        [OneTimeSetUp]
        public void LoadVoxels(){
            _registry = Registry(false, out _host);
            _other = Registry(true, out _otherHost);
            _all = EveryVoxel(_registry, 1);
        }

        [OneTimeTearDown]
        public void UnloadVoxels(){
            _all.Dispose();
            _registry?.Dispose();
            _other?.Dispose();
            Object.DestroyImmediate(_host);
            Object.DestroyImmediate(_otherHost);
        }

        [SetUp]
        public void SetUp(){
            _settings = TestFixtures.CreateSettings(2);
            _manager = new ChunkManager(_settings);
            _kept = new KeptChunks(_registry);
            _kept.SetBiomes(Biomes);
            _manager.Kept = _kept;
            _manager.ChunkEdited += chunk => _kept.Edited(chunk.Position);
        }

        [TearDown]
        public void TearDown(){
            _manager.Dispose();
            _kept.Dispose();
            Object.DestroyImmediate(_settings);
        }

        // ── The packed form ──────────────────────────────────────────────────

        [Test]
        public void EveryVoxel_ComesBack_WithItsBiomes(){
            Assert.IsTrue(PackedChunk.TryPack(_all, _kept.Names, out PackedChunk packed));
            Assert.IsTrue(packed.TryUnpack(_kept.Names, out ChunkVoxelData back));
            AssertSame(_all, back);
            TestContext.WriteLine($"{_all.Data.CompressedLength} runs in {packed.Length} bytes");
            Assert.Less(packed.Length, _all.Data.CompressedLength * 4 + 20000, "two or three bytes a run and the names");
            packed.Free();
            back.Dispose();
        }

        /// <summary>Voxels get other ids when one is added to a package: the copy names them, with how they are turned, layered and wet.</summary>
        [Test]
        public void EveryVoxel_ComesBack_WhenTheIdsMoved(){
            using ChunkNames others = new(_other, Biomes);
            Assert.IsTrue(PackedChunk.TryPack(_all, _kept.Names, out PackedChunk packed));
            Assert.IsTrue(packed.TryUnpack(others, out ChunkVoxelData back));
            Assert.AreEqual(_all.Data.CompressedLength, back.Data.CompressedLength);
            int moved = 0;
            for (int n = 0; n < back.Data.CompressedLength; n++){
                ushort was = _all.Data.NodeAt(n).Value, now = back.Data.NodeAt(n).Value;
                Assert.AreEqual(_all.Data.NodeAt(n).Count, back.Data.NodeAt(n).Count);
                Assert.AreEqual(Says(_registry, was), Says(_other, now));
                if (was != now) moved++;
            }

            Assert.Greater(moved, 1000, "the test wants other ids");
            packed.Free();
            back.Dispose();
        }

        [Test]
        public void ABiomeThatIsGone_IsNone_AndOthersKeepTheirName(){
            using ChunkNames others = new(_registry, new[]{ "Swamp", "Meadow", "Ocean", "Desert" }); // no Taiga
            Assert.IsTrue(PackedChunk.TryPack(_all, _kept.Names, out PackedChunk packed));
            Assert.IsTrue(packed.TryUnpack(others, out ChunkVoxelData back));
            int[] now ={ 2, 3, ChunkNames.NoBiome, 0 };
            for (int i = 0; i < ChunkWidth * ChunkDepth; i++){
                Assert.AreEqual(now[_all.Biomes[i]], back.Biomes[i]);
                Assert.AreEqual(now[_all.SurfaceBiomes[i]], back.SurfaceBiomes[i]);
            }

            packed.Free();
            back.Dispose();
        }

        [Test]
        public void AVoxelThatIsGone_IsRefused(){
            RegistryTestFixtures fixtures = new();
            VoxelRegistry few = fixtures.CreateStandardVoxelRegistry(out VoxelDataPackage _, out Voxel[] _);
            using ChunkNames others = new(few, Biomes);
            Assert.IsTrue(PackedChunk.TryPack(_all, _kept.Names, out PackedChunk packed));
            Assert.IsFalse(packed.TryUnpack(others, out ChunkVoxelData back));
            Assert.IsFalse(back.Data.Length > 0);
            Assert.IsFalse(PackedChunk.TryPack(_all, others, out PackedChunk _), "ids without a name");
            packed.Free();
            few.Dispose();
            fixtures.DestroyAll();
        }

        /// <summary>Bytes that end early or were changed give no chunk or a whole one, and read nothing beyond their end.</summary>
        [Test]
        public void BrokenBytes_GiveNothingOrAWholeChunk(){
            Assert.IsTrue(PackedChunk.TryPack(_all, _kept.Names, out PackedChunk packed));
            Random random = new(77);
            for (int i = 0; i < 60; i++){
                PackedChunk cut = new(){ Bytes = packed.Bytes, Length = i < 20 ? i : random.NextInt(packed.Length) };
                Assert.IsFalse(cut.TryUnpack(_kept.Names, out ChunkVoxelData _), $"{cut.Length} of {packed.Length} bytes");
            }

            for (int i = 0; i < 60; i++){
                int at = random.NextInt(i < 30 ? 400 : packed.Length);
                byte was = packed.Bytes[at];
                packed.Bytes[at] ^= (byte)random.NextInt(1, 256);
                if (packed.TryUnpack(_kept.Names, out ChunkVoxelData back)){
                    Assert.AreEqual(VoxelsPerChunk, back.Data.Length);
                    back.Dispose();
                }

                packed.Bytes[at] = was;
            }

            packed.Free();
        }

        /// <summary>Something in the bytes that this version does not know: neither a chunk nor damage, else it would be written back without it.</summary>
        [Test]
        public void APartOfANewerVersion_IsNoticed([Values] bool withBit){
            Assert.IsTrue(PackedChunk.TryPack(_all, _kept.Names, out PackedChunk packed));
            Assert.IsTrue(packed.IsWhole(out bool newer));
            Assert.IsFalse(newer);
            PackedChunk more = Newer(packed, withBit);
            Assert.IsFalse(more.IsWhole(out newer));
            Assert.IsTrue(newer);
            Assert.IsFalse(more.TryUnpack(_kept.Names, out ChunkVoxelData _));
            PackedChunk cut = new(){ Bytes = packed.Bytes, Length = packed.Length - 1 };
            Assert.IsFalse(cut.IsWhole(out newer));
            Assert.IsFalse(newer, "that is damage");
            more.Free();
            packed.Free();
        }

        /// <summary>The chunk with three more bytes behind it, and with a bit that announces them.</summary>
        internal static PackedChunk Newer(in PackedChunk packed, bool withBit){
            PackedChunk more = new(){ Length = packed.Length + 3, Bytes = (byte*)UnsafeUtility.Malloc(packed.Length + 3, 1, ChunkLists.Allocator) };
            UnsafeUtility.MemCpy(more.Bytes, packed.Bytes, packed.Length);
            UnsafeUtility.MemSet(more.Bytes + packed.Length, 1, 3);
            if (withBit) more.Bytes[PartsAt(packed)] |= 8;
            return more;
        }

        /// <summary>Where the byte is that says which parts follow: the lengths of the three parts are known from their own counts.</summary>
        private static int PartsAt(in PackedChunk packed){
            int at = 0;
            int Number(byte* bytes){
                int number = 0;
                for (int shift = 0;; shift += 7){
                    byte next = bytes[at++];
                    number |= (next & 0x7F) << shift;
                    if ((next & 0x80) == 0) return number;
                }
            }

            for (int names = Number(packed.Bytes); names > 0; names--) at += packed.Bytes[at] + 4;
            for (int runs = Number(packed.Bytes); runs > 0; runs--){
                Number(packed.Bytes);
                Number(packed.Bytes);
            }

            return at;
        }

        internal static string Says(VoxelRegistry registry, ushort id){
            VoxelVariantTable variants = registry.GetVariantTable();
            Assert.IsTrue(registry.TryGetName(variants.BaseOf(id), out FixedString32Bytes name));
            return $"{name}, turned {variants.OrientationOf(id)}, layers {variants.LayersOf(id)}, in liquid {variants.DryOf(id) != id}";
        }

        // ── Who is kept ──────────────────────────────────────────────────────

        [Test]
        public void AnEdit_KeepsItsChunk_AndTwoRoundIt(){
            Add(Here);
            Assert.AreEqual(0, _kept.Count);
            Edit(Here);
            for (int x = -4; x <= 4; x++)
            for (int z = -4; z <= 4; z++){
                int2 chunk = Here + new int2(x, z);
                Assert.AreEqual(math.cmax(math.abs(new int2(x, z))) <= KeptChunks.Ring, _kept.IsKept(chunk), $"{x}, {z}");
                Assert.AreEqual(x == 0 && z == 0, _kept.IsEdited(chunk), $"{x}, {z}");
            }

            Add(Here + new int2(1, 0));
            Edit(Here + new int2(1, 0));
            Assert.IsTrue(_kept.IsEdited(Here) && _kept.IsEdited(Here + new int2(1, 0)));
            Assert.AreEqual(30, _kept.Count);
        }

        [Test]
        public void AKeptChunk_IsInMemoryOrHasACopy_NeverBoth(){
            Add(Here);
            Add(Far);
            Edit(Here);
            ChunkVoxelData was = CopyOf(Here);
            _manager.UnloadChunk(Here);
            _manager.UnloadChunk(Far);
            Assert.IsTrue(_kept.HasCopy(Here));
            Assert.IsFalse(_kept.HasCopy(Far), "nothing was changed near it");
            Pack();
            Assert.Greater(_kept.Bytes, 0);

            Load(Here);
            AssertSame(was, Data(Here), true);
            Assert.AreEqual((0, 0L), (_kept.CopyCount, _kept.Bytes));

            // and again, with another edit
            Assert.IsTrue(_manager.SetVoxel(Id("std:Dirt"), At(Here, 9)));
            _manager.UnloadChunk(Here);
            Pack();
            Load(Here);
            Assert.AreEqual(Id("std:Dirt"), _manager.GetVoxel(At(Here, 9)));
            Assert.AreEqual(Id("std:Torch"), _manager.GetVoxel(At(Here, 5)));
            was.Dispose();
        }

        /// <summary>An edit at the edge of the loaded world: the chunk behind it is kept from the time it was generated.</summary>
        [Test]
        public void ARingChunkThatIsNotLoaded_IsKeptOnceItWas(){
            Add(Here);
            Edit(Here);
            int2 later = Here + new int2(2, 1);
            Assert.IsTrue(_kept.IsKept(later));
            Assert.IsFalse(_kept.HasCopy(later), "so the generator makes it");
            Add(later);
            ChunkVoxelData was = CopyOf(later);
            _manager.UnloadChunk(later);
            Assert.IsTrue(_kept.HasCopy(later));
            Load(later);
            AssertSame(was, Data(later), true);
            was.Dispose();
        }

        /// <summary>To and fro over the edge of the loaded world: the chunk is asked for before anybody looked at its packing.</summary>
        [Test]
        public void AChunkThatIsStillBeingPacked_ComesBack(){
            Add(Here);
            Edit(Here);
            ChunkVoxelData was = CopyOf(Here);
            for (int i = 0; i < 20; i++){
                _manager.UnloadChunk(Here);
                Load(Here);
            }

            AssertSame(was, Data(Here), true);
            _kept.Update();
            Assert.AreEqual((0, 0L), (_kept.CopyCount, _kept.Bytes));
            was.Dispose();
        }

        [Test]
        public void WhenPackingFails_TheEditsAreKeptAllTheSame(){
            Add(Here);
            Edit(Here);
            ChunkVoxelData was = CopyOf(Here);
            _kept.FailsToPack = true;
            LogAssert.Expect(LogType.Error, new Regex("could not be packed; it is kept"));
            for (int i = 0; i < 2; i++){
                _manager.UnloadChunk(Here);
                Pack();
                Assert.Greater(_kept.Bytes, 0);
                Load(Here);
                AssertSame(was, Data(Here), true);
                Assert.AreEqual((0, 0L), (_kept.CopyCount, _kept.Bytes));
            }

            was.Dispose();
        }

        /// <summary>No memory even for taking a chunk over: it is lost and said, and no empty copy stays in its place.</summary>
        [Test]
        public void AChunkThatCannotBeKept_IsSaid_AndLeavesNoEmptyCopy(){
            Add(Here);
            Edit(Here);
            _kept.FailsToKeep = true;
            LogAssert.Expect(LogType.Error, new Regex("could not be kept"));
            _manager.UnloadChunk(Here);
            Pack();
            Assert.Greater(_kept.LostAt, float.NegativeInfinity);
            Assert.IsFalse(_kept.HasCopy(Here));
            Assert.IsFalse(_kept.IsEdited(Here), "the generator makes it");
            Assert.AreEqual((0, 0L), (_kept.CopyCount, _kept.Bytes));
            _kept.FailsToKeep = false;
            Add(Here);
            Edit(Here);
            ChunkVoxelData was = CopyOf(Here);
            _manager.UnloadChunk(Here);
            Pack();
            Load(Here);
            AssertSame(was, Data(Here), true);
            was.Dispose();
        }

        /// <summary>Other settings can have other biomes in another order, while the copies stay.</summary>
        [Test]
        public void OtherBiomes_FindTheirPlaceInTheCopies(){
            Add(Here);
            Edit(Here);
            _manager.UnloadChunk(Here); // its packing may still run with the names of before
            _kept.SetBiomes(new[]{ "Taiga", "Swamp", "Desert", "Ocean" });
            Load(Here);
            int[] now ={ 3, 2, 0, 1 };
            ChunkVoxelData back = Data(Here);
            for (int i = 0; i < ChunkWidth * ChunkDepth; i++) Assert.AreEqual(now[_all.Biomes[i]], back.Biomes[i]);
        }

        [Test]
        public void Clear_ForgetsEverything(){
            Add(Here);
            Edit(Here);
            _manager.UnloadChunk(Here);
            _kept.Clear();
            Assert.AreEqual((0, 0, 0L), (_kept.Count, _kept.CopyCount, _kept.Bytes));
            Add(Here);
            _manager.UnloadChunk(Here);
            Assert.IsFalse(_kept.HasCopy(Here));
        }

        // ── The limit ────────────────────────────────────────────────────────

        [Test]
        public void BeyondTheLimit_TheRingGoesFirst_ThenTheOldestEdits(){
            int2[] edited ={ new(0, 0), new(20, 0), new(40, 0) };
            foreach (int2 chunk in edited){
                Add(chunk);
                Add(chunk + new int2(1, 0));
                Edit(chunk);
                _manager.UnloadChunk(chunk);
                _manager.UnloadChunk(chunk + new int2(1, 0));
            }

            Pack();
            Assert.AreEqual(6, _kept.CopyCount);
            long one = _kept.Bytes / 6;

            _kept.MaxBytes = one * 4 + one / 2;
            _kept.Update();
            Assert.IsTrue(edited.All(_kept.HasCopy), "no edit is lost while there is a chunk the generator can make");
            Assert.IsFalse(_kept.HasCopy(new int2(1, 0)));
            Assert.IsFalse(_kept.HasCopy(new int2(21, 0)));
            Assert.IsTrue(_kept.HasCopy(new int2(41, 0)), "the oldest first");
            Assert.AreEqual(0, _kept.EditsLost);
            Assert.IsTrue(_kept.IsKept(new int2(1, 0)), "it gets a copy again");

            _kept.MaxBytes = one + one / 2;
            LogAssert.Expect(LogType.Error, new Regex("the edits in chunk 0, 0 are lost")); // said once
            _kept.Update();
            Assert.AreEqual(2, _kept.EditsLost);
            Assert.IsFalse(_kept.IsEdited(edited[0]) || _kept.HasCopy(edited[0]), "the generator makes it");
            Assert.IsTrue(_kept.HasCopy(edited[2]));
            Assert.LessOrEqual(_kept.Bytes, _kept.MaxBytes);
        }

        /// <summary>While the world loads again after it was rebuilt the copies may take twice as much, but no more.</summary>
        [Test]
        public void TheLimit_IsTwiceAsMuch_UntilTheWorldIsLoadedAgain(){
            int2[] edited ={ new(0, 0), new(20, 0), new(40, 0) };
            foreach (int2 chunk in edited){
                Add(chunk);
                Edit(chunk);
                _manager.UnloadChunk(chunk);
            }

            Pack();
            long one = _kept.Bytes / 3;
            _kept.MaxBytes = one + one / 4;
            _kept.WaitsForLoading = true;
            LogAssert.Expect(LogType.Error, new Regex("are lost"));
            _kept.Update();
            Assert.AreEqual(1, _kept.EditsLost, "two fit into twice as much");
            _kept.WaitsForLoading = false;
            _kept.Update();
            Assert.AreEqual(2, _kept.EditsLost);
        }

        /// <summary>A copy that a chunk is being made from stays, whatever the limit says.</summary>
        [Test]
        public void TheLimit_LeavesACopyInUse(){
            Add(Here);
            Edit(Here);
            _manager.UnloadChunk(Here);
            _kept.MaxBytes = 0;
            _kept.BeginRead(Here, out JobHandle ready);
            ready.Complete();
            Pack();
            Assert.IsTrue(_kept.HasCopy(Here));
            _kept.EndRead(Here);
            LogAssert.Expect(LogType.Error, new Regex("are lost"));
            _kept.Update();
            Assert.IsFalse(_kept.HasCopy(Here));
        }

        /// <summary>What is being read is free in a moment, so no edit is given up for it.</summary>
        [Test]
        public void TheLimit_DoesNotCountACopyInUse(){
            int2 other = new(20, 0);
            foreach (int2 chunk in new[]{ Here, other }){
                Add(chunk);
                Edit(chunk);
                _manager.UnloadChunk(chunk);
            }

            _kept.BeginRead(other, out JobHandle ready); // before anybody counted it
            ready.Complete();
            Pack();
            _kept.MaxBytes = _kept.Bytes * 3 / 4;
            _kept.Update();
            Assert.IsTrue(_kept.HasCopy(Here));
            _kept.WasLoaded(other);
            _kept.Update();
            Assert.IsTrue(_kept.HasCopy(Here));
            _kept.MaxBytes = _kept.Bytes - 1; // nothing is read any more
            LogAssert.Expect(LogType.Error, new Regex("are lost"));
            _kept.Update();
            Assert.IsFalse(_kept.HasCopy(Here));
        }

        [Test]
        public void ABiomeNameThatIsTooLong_IsForgotten_AndNothingBreaks(){
            Add(Here);
            Edit(Here);
            _manager.UnloadChunk(Here);
            LogAssert.Expect(LogType.Error, new Regex("kept chunks forget this biome"));
            _kept.SetBiomes(new[]{ new string('x', 62), "Desert" });
            Load(Here);
            Assert.AreEqual(ChunkWidth * ChunkDepth, Data(Here).Biomes.Length);
        }

        // ── Cost ─────────────────────────────────────────────────────────────

        /// <summary>
        ///     Three tries for each step: in the first run after a compile a stray allocation of the Editor can fall into one. An
        ///     allocation of the code is in all three.
        /// </summary>
        [Test]
        public void KeepingAChunk_AllocatesNoManagedMemory(){
            Add(Here);
            Edit(Here);
            const int warm = 2, tries = 3;
            Dictionary<string, int> allocated = new();
            NUnit.Framework.Constraints.IResolveConstraint none = Is.Not.AllocatingGCMemory();
            NUnit.Framework.Constraints.IConstraint clean = none.Resolve();
            for (int round = 0; round < warm + tries; round++){
                Add(Far);
                TestDelegate other = () => _manager.UnloadChunk(Far), leave = () => _manager.UnloadChunk(Here), update = () => _kept.Update();
                foreach ((string name, TestDelegate step) in new[]{ ("a chunk that is not kept", other), ("leave", leave), ("update", update) })
                    if (round < warm) step();
                    else if (!clean.ApplyTo(step).IsSuccess) allocated[name] = allocated.GetValueOrDefault(name) + 1;
                Load(Here);
            }

            foreach ((string name, int count) in allocated) Assert.Less(count, tries, name);
        }

        /// <summary>
        ///     What a worker needs to pack a chunk and to make it again, for one like the generator's: about 22,500 runs of 57 voxels. A
        ///     timing run, on request.
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void Report_TheTwoJobs(){
            const int rounds = 220, warm = 20;
            Random random = new(5);
            ushort[] ids = _registry.GetAllEntries().Select(e => e.Key).Take(57).ToArray();
            List<double> pack = new(), unpack = new();
            using NativeArray<KeptChunkSource> sources = new(1, Allocator.TempJob);
            using NativeArray<ChunkVoxelData> results = new(1, Allocator.TempJob);
            ref KeptChunkSource source = ref UnsafeUtility.ArrayElementAsRef<KeptChunkSource>(sources.GetUnsafePtr(), 0);
            PackedChunk packed = default;
            source.Packed = &packed;
            int runs = 0;
            for (int round = 0; round < rounds; round++){
                ChunkVoxelData data = new(22600);
                for (int n = 0; data.Data.Length < VoxelsPerChunk; n++)
                    data.AddVoxels(ids[(n + random.NextInt(1, 3)) % 57], math.min(random.NextInt(1, 35), VoxelsPerChunk - data.Data.Length));
                data.CreateBiomes();
                data.CreateSurfaceBiomes();
                runs = data.Data.CompressedLength;
                System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                new PackChunkJob{ Names = _kept.Names, Data = data, Into = &packed }.Run();
                double packing = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                new UnpackChunksJob{ Sources = sources, Names = _kept.Names, View = _registry.ViewTable, Results = results }.Run(1);
                double unpacking = watch.Elapsed.TotalMilliseconds;
                results[0].Dispose();
                if (round >= warm){
                    pack.Add(packing);
                    unpack.Add(unpacking);
                }

                if (round < rounds - 1) packed.Free();
            }

            pack.Sort();
            unpack.Sort();
            TestContext.WriteLine($"{runs} runs, {packed.Length} bytes; pack {pack[pack.Count / 2]:F3} ms (p95 {pack[pack.Count * 95 / 100]:F3}), " +
                                  $"make again {unpack[unpack.Count / 2]:F3} ms (p95 {unpack[unpack.Count * 95 / 100]:F3})");
            packed.Free();
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        /// <param name="without">Names of voxels that this version of the game does not have.</param>
        internal static VoxelRegistry Registry(bool backwards, out GameObject host, params string[] without){
            host = new GameObject("KeptChunksTests");
            host.SetActive(false); // Awake must not run: the test loads the voxels itself
            VoxelRegistry registry = host.AddComponent<DataImporter>().VoxelRegistry;
            Texture2D texError = Resources.Load<Texture2D>("Artwork/TexError");
            Texture2D texErrorT = Resources.Load<Texture2D>("Artwork/TexErrorT");
            registry.Initialize(texError, texErrorT, texErrorT);
            List<(string, Voxel)> voxels = new();
            foreach (VoxelDataPackage package in Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages"))
            foreach (Voxel voxel in package.voxel.Where(v => v && !without.Contains(v.name)))
                voxels.Add((package.packagePrefix, voxel));
            if (backwards) voxels.Reverse();
            foreach ((string prefix, Voxel voxel) in voxels) registry.Register(prefix, voxel);
            registry.FinalizeRegistry();
            return registry;
        }

        /// <summary>Every voxel twice in short runs, long runs of a few and every biome.</summary>
        internal static ChunkVoxelData EveryVoxel(VoxelRegistry registry, uint seed){
            Random random = new(seed);
            ushort[] ids = registry.GetAllEntries().Select(e => e.Key).ToArray();
            ChunkVoxelData data = new(4096);
            for (int round = 0; round < 2; round++)
                foreach (ushort id in ids)
                    data.AddVoxels(id, random.NextInt(1, 40));
            Assert.Less(data.Data.Length, VoxelsPerChunk, "the voxels fit twice into the chunk");
            ushort last = ids[^1];
            while (data.Data.Length < VoxelsPerChunk){
                ushort id = ids[random.NextInt(20)];
                if (id == last) continue;
                data.AddVoxels(last = id, math.min(random.NextInt(1, 3000), VoxelsPerChunk - data.Data.Length));
            }

            data.CreateBiomes();
            data.CreateSurfaceBiomes();
            for (int i = 0; i < data.Biomes.Length; i++){
                data.Biomes[i] = (byte)random.NextInt(Biomes.Length);
                data.SurfaceBiomes[i] = (byte)random.NextInt(Biomes.Length);
            }

            using NativeArray<byte> cells = new(CaveBiomes.Cells, Allocator.Temp);
            for (int i = 0; i < cells.Length; i++) UnsafeUtility.WriteArrayElement(cells.GetUnsafePtr(), i, (byte)random.NextInt(CaveBiomes.Names.Length));
            data.SetCaveBiomes(cells);
            data.CreateLinks(registry.ViewTable);
            return data;
        }

        internal static ChunkVoxelData Copy(in ChunkVoxelData from){
            ChunkVoxelData copy = new(from.Data.CompressedLength + 16);
            int start = 0;
            for (int n = 0; n < from.Data.CompressedLength; n++){
                copy.AddVoxels(from.Data.NodeAt(n).Value, from.Data.NodeAt(n).Count - start);
                start = from.Data.NodeAt(n).Count;
            }

            copy.CreateBiomes();
            copy.CreateSurfaceBiomes();
            copy.Biomes.CopyFrom(from.Biomes);
            copy.SurfaceBiomes.CopyFrom(from.SurfaceBiomes);
            copy.CaveBiomeCells = new UnsafeList<byte>(CaveBiomes.Cells, ChunkLists.Allocator);
            copy.CaveBiomeCells.CopyFrom(from.CaveBiomeCells);
            return copy;
        }

        private void Add(int2 chunk){
            ChunkVoxelData data = Copy(_all);
            data.CreateLinks(_registry.ViewTable);
            Assert.IsTrue(_manager.AddChunk(chunk, data, out _));
        }

        private void Edit(int2 chunk){
            Assert.IsTrue(_manager.SetVoxel(Id("std:Torch"), At(chunk, 5)));
        }

        private static int3 At(int2 chunk, int y){
            return new int3(chunk.x * ChunkWidth + 4, y, chunk.y * ChunkDepth + 7);
        }

        private ushort Id(string name){
            Assert.IsTrue(_registry.TryGetId(name, out ushort id), name);
            return id;
        }

        private Chunk Loaded(int2 chunk){
            Assert.IsTrue(_manager.TryGetChunk(chunk, out Chunk loaded));
            return loaded;
        }

        private ChunkVoxelData Data(int2 chunk) => Loaded(chunk).VoxelData;

        /// <summary>As it is now, with its links worked out anew.</summary>
        private ChunkVoxelData CopyOf(int2 chunk){
            ChunkVoxelData copy = Copy(Data(chunk));
            copy.CreateLinks(_registry.ViewTable);
            return copy;
        }

        /// <summary>As the chunk scheduler does it.</summary>
        private void Load(int2 chunk){
            Assert.IsTrue(_kept.HasCopy(chunk), $"{chunk} has a copy");
            using NativeArray<KeptChunkSource> sources = new(1, Allocator.TempJob);
            using NativeArray<ChunkVoxelData> results = new(1, Allocator.TempJob);
            KeptChunkSource source = _kept.BeginRead(chunk, out JobHandle ready);
            UnsafeUtility.WriteArrayElement(sources.GetUnsafePtr(), 0, source);
            new UnpackChunksJob{ Sources = sources, Names = _kept.Names, View = _registry.ViewTable, Results = results }.Schedule(1, 1, ready).Complete();
            Assert.IsTrue(_manager.AddChunk(chunk, results[0], out _));
            _kept.WasLoaded(chunk);
        }

        /// <summary>Waits for the packing and lets the limit work.</summary>
        private void Pack(){
            double until = Time.realtimeSinceStartupAsDouble + 10;
            do{
                _kept.Update();
            } while (_kept.IsPacking && Time.realtimeSinceStartupAsDouble < until);

            Assert.IsFalse(_kept.IsPacking);
        }

        internal static void AssertSame(in ChunkVoxelData a, in ChunkVoxelData b, bool links = false){
            Assert.AreEqual(a.Data.CompressedLength, b.Data.CompressedLength, "runs");
            for (int n = 0; n < a.Data.CompressedLength; n++){
                UnsafeIntervalList<ushort>.Node x = a.Data.NodeAt(n), y = b.Data.NodeAt(n);
                if (x.Value != y.Value || x.Count != y.Count) Assert.Fail($"run {n}: {x.Value} to {x.Count}, {y.Value} to {y.Count}");
            }

            Assert.AreEqual(a.OccupiedPartitions, b.OccupiedPartitions, "partitions");
            AssertSame(a.Biomes, b.Biomes, "biomes");
            AssertSame(a.SurfaceBiomes, b.SurfaceBiomes, "surface biomes");
            AssertSame(a.CaveBiomeCells, b.CaveBiomeCells, "cave biomes");
            if (!links) return;
            Assert.AreEqual(PartitionsPerChunk, b.Links.Length, "links");
            for (int p = 0; p < PartitionsPerChunk; p++) Assert.AreEqual(a.Links[p], b.Links[p], "links");
        }

        private static void AssertSame(in UnsafeList<byte> a, in UnsafeList<byte> b, string what){
            Assert.AreEqual(a.Length, b.Length, what);
            Assert.AreEqual(0, UnsafeUtility.MemCmp(a.Ptr, b.Ptr, a.Length), what);
        }
    }
}
