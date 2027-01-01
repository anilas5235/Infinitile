using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Commands;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.World.Saves;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What was built in the running world is there again after everything that takes it out of memory: walking away, another
    ///     draw distance, <see cref="VoxelWorld.Regenerate" /> and light that got lost (<see cref="KeptChunks" />).
    /// </summary>
    [Category(PlayModeTestTiers.Saves)]
    public class KeptChunksWorldTests{
        private const float Timeout = 120f;
        private const int Small = 2;

        private VoxelWorld _world;
        private Transform _player;
        private Vector3 _start;
        private int _assetSeed;
        private readonly List<Behaviour> _paused = new();

        private KeptChunks Kept => _world.Kept;
        private static VoxelRegistry Registry => DataImporter.Instance.VoxelRegistry;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene(drawDistance: Small);
            _world = VoxelWorld.Instance;
            _assetSeed = _world.Settings.Seed;
            _player = _world.FocusTransform.root;
            _start = _player.position;
            // The test moves the player: its own scripts would hold it, drop it or set it down
            foreach (MonoBehaviour behaviour in _player.GetComponentsInChildren<MonoBehaviour>()){
                if (!behaviour.enabled) continue;
                behaviour.enabled = false;
                _paused.Add(behaviour);
            }

            if (Kept.Count > 0) _world.Regenerate(keepEdits: false);
            yield return Built();
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            _world.Settings.Seed = _assetSeed;
            _player.position = _start;
            if (_world.DrawDistance != Small){
                Kept.Clear(); // everything is built, so nothing reads the copies
                _world.ChangeDrawDistance(Small);
            }

            VoxelWorld.RequestedDrawDistance = 0;
            if (Kept.Count > 0 || _world.Description.Seed != _assetSeed) _world.Regenerate(keepEdits: false); // the next test finds the generator's world
            yield return Built();
            foreach (Behaviour behaviour in _paused) behaviour.enabled = true;
            _paused.Clear();
        }

        /// <summary>
        ///     Every voxel there is (turned, layered, in a liquid), a hole in the ground and a big console fill, all over a chunk
        ///     border: the same voxels, light, grass and water colours in the edited chunks, those round them and the rest.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator WhatWasBuilt_IsThereAgain(){
            int2 centre = _world.Focus.Pos.xz;
            Dictionary<int2, Snapshot> generated = Snapshots();
            yield return Build(centre);
            int2[] edited ={ centre, centre + new int2(1, 0) };
            foreach (int2 chunk in edited) Assert.IsTrue(Kept.IsEdited(chunk));
            Dictionary<int2, Snapshot> built = Snapshots();
            foreach (int2 chunk in edited) Assert.AreNotEqual(generated[chunk].Voxels, built[chunk].Voxels);

            _player.position += new Vector3(40 * ChunkWidth, 0f, 0f);
            yield return Built();
            foreach (int2 chunk in edited) Assert.IsTrue(Kept.HasCopy(chunk), "far away");
            foreach (int2 chunk in built.Keys.Where(Kept.IsKept))
                Assert.AreNotEqual(_world.ChunkManager.IsChunkLoaded(chunk), Kept.HasCopy(chunk), $"{chunk} is loaded or has a copy");
            TestContext.WriteLine($"{Kept.CopyCount} copies, {Kept.Bytes / Kept.CopyCount} bytes each");
            _player.position = _start;
            yield return Built();
            AssertSame(built, Snapshots(), "after walking away");
            foreach (int2 chunk in built.Keys) Assert.IsFalse(Kept.HasCopy(chunk), $"{chunk} is loaded, so an edit would make its copy wrong");

            Assert.IsTrue(_world.ChangeDrawDistance(Small + 1));
            yield return Built();
            AssertSame(built, Snapshots(), "at another draw distance");

            // It can be changed again, like any other place
            int3 cell = new(centre.x * ChunkWidth + 3, ChunkHeight - 2, centre.y * ChunkDepth + 3);
            Assert.IsTrue(_world.ChunkManager.SetVoxel(Id("Stone"), cell));
            yield return Built();
            built = Snapshots();
            _world.Regenerate();
            Assert.IsTrue(Kept.WaitsForLoading, "all loaded chunks are copies for a moment");
            yield return Built();
            Assert.IsFalse(Kept.WaitsForLoading);
            AssertSame(built, Snapshots(), "after Regenerate");
            Assert.AreEqual(Id("Stone"), _world.GetVoxel(cell));
            Assert.AreEqual(0, Kept.EditsLost);
        }

        /// <summary>
        ///     Undo far from a fill leaves its step for later, and a fill that was stopped half-way by a rebuild has one: near them
        ///     undo brings the generator's ground back, with its light.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator Undo_ReachesAFill_AfterWalkingAway_AndAfterARebuild(){
            int2 centre = _world.Focus.Pos.xz;
            int x = (centre.x + 1) * ChunkWidth, z = centre.y * ChunkDepth;
            Dictionary<int2, Snapshot> generated = Snapshots();
            CommandConsole console = CommandConsole.Active;
            console.ForgetEdits();
            Assert.IsTrue(console.Submit($"fill {x - 10} 40 {z + 4} {x + 9} 200 {z + 23} std:air"));
            yield return WaitFor(() => console.RunningEdit == null, "the fill did not end");
            _player.position += new Vector3(40 * ChunkWidth, 0f, 0f);
            yield return Built();
            Assert.IsTrue(console.Submit("undo"));
            yield return WaitFor(() => console.RunningEdit == null, "the undo did not end");
            StringAssert.StartsWith("Undid fill (0 blocks). Not loaded: ", console.Lines[^1].Text);
            Assert.AreEqual(1, console.Undo.Count);
            _player.position = _start;
            yield return Built();
            Assert.AreNotEqual(generated[centre].Voxels, Snapshots()[centre].Voxels, "still filled");
            Assert.IsTrue(console.Submit("undo"));
            yield return WaitFor(() => console.RunningEdit == null, "the undo did not end");
            Assert.AreEqual(0, console.Undo.Count);
            yield return Built();
            AssertSame(generated, Snapshots(), "after coming back and undo");

            Assert.IsTrue(console.Submit($"fill chunk {centre.x * ChunkWidth} {z} std:air"));
            console.Tick(0); // the first columns only
            Assert.IsNotNull(console.RunningEdit);
            Assert.IsTrue(console.Submit("regen"));
            Assert.AreEqual(1, console.Undo.Count);
            yield return Built();
            Assert.AreNotEqual(generated[centre].Voxels, Snapshots()[centre].Voxels, "half filled");
            Assert.IsTrue(console.Submit("undo"));
            yield return WaitFor(() => console.RunningEdit == null, "the undo did not end");
            yield return Built();
            AssertSame(generated, Snapshots(), "after a stopped fill and undo");
        }

        /// <summary>What was built stays when the settings change, and the world far from it is the new one.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator WithOtherSettings_TheEditsStay_WithAnotherSeedTheyGo(){
            int2 centre = _world.Focus.Pos.xz, far = centre + new int2(-Small - 1, 0);
            Dictionary<int2, Snapshot> generated = Snapshots();
            yield return Build(centre);
            Assert.IsFalse(Kept.IsKept(far));
            Dictionary<int2, Snapshot> built = Snapshots();
            VoxelUndo undo = CommandConsole.Active.Undo;
            int steps = undo.Count;
            Assert.GreaterOrEqual(steps, 3);

            WorldGenSettings variant = Object.Instantiate(_world.Settings.WorldGen);
            variant.Caves.Enabled = !variant.Caves.Enabled;
            try{
                _world.Regenerate(variant);
            }
            finally{
                Object.Destroy(variant);
            }

            yield return Built();
            Dictionary<int2, Snapshot> now = Snapshots();
            foreach (int2 chunk in built.Keys.Where(Kept.IsKept)) built[chunk].AssertVoxels(now[chunk], chunk, "with other settings");
            Assert.AreNotEqual(generated[far].Voxels, now[far].Voxels, "far from the edits the settings count");
            Assert.AreEqual(steps, undo.Count);

            _world.Regenerate(keepEdits: false);
            Assert.AreEqual((0, 0, 0), (Kept.Count, Kept.CopyCount, undo.Count));
            yield return Built();
            AssertSame(generated, Snapshots(), "without the edits");

            yield return Build(centre);
            _world.Settings.Seed = _assetSeed + 1; // a world of the asset reads it anew, for a new draw distance too
            Assert.IsTrue(_world.ChangeDrawDistance(Small + 1));
            Assert.AreEqual((0, 0, 0), (Kept.Count, Kept.CopyCount, undo.Count), "they would stand in another world");
            Kept.Edited(centre);
            _world.Settings.Seed = _assetSeed;
            _world.Regenerate();
            Assert.AreEqual(0, Kept.Count, "the same with Regenerate");
            yield return Built();
        }

        /// <summary>
        ///     Light that cannot be handed on sends its chunk out of memory, and each new try is made from its copy. When it was given
        ///     up it is there again, with its edits, once the player has been away.
        /// </summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AChunkWhoseLightIsLost_KeepsItsEdits(){
            int2 centre = _world.Focus.Pos.xz;
            yield return Build(centre);
            Dictionary<int2, Snapshot> built = Snapshots();
            int left = ChunkScheduler.MaxTries;
            void Fail(Chunk chunk){
                if (chunk.Position.Equals(centre) && left-- > 0) throw new InvalidOperationException("no memory (this error belongs to the test)");
            }

            _world.ChunkLightChanged += Fail;
            try{
                LogAssert.Expect(LogType.Error, new Regex($"Chunk {centre.x}, {centre.y} failed, it is tried again"));
                LogAssert.Expect(LogType.Error, new Regex($"Chunk {centre.x}, {centre.y} is left out after {ChunkScheduler.MaxTries} tries"));
                Assert.IsTrue(_world.ChunkManager.UnloadChunk(centre));
                yield return Built();
            }
            finally{
                _world.ChunkLightChanged -= Fail;
            }

            Assert.IsTrue(_world.Scheduler.DataJobs.GaveUp(centre));
            Assert.IsTrue(Kept.HasCopy(centre));
            _player.position += new Vector3(40 * ChunkWidth, 0f, 0f);
            yield return Built();
            _player.position = _start;
            yield return Built();
            AssertSame(built, Snapshots(), "after it was given up");
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private IEnumerator Build(int2 chunk){
            // Every voxel there is, side by side in the air, half of them in the chunk beside
            VoxelRegistry registry = Registry;
            List<(int3, ushort)> writes = new();
            int3 corner = new((chunk.x + 1) * ChunkWidth - 12, 330, chunk.y * ChunkDepth + 2);
            int n = 0;
            foreach (KeyValuePair<ushort, FixedString32Bytes> entry in registry.GetAllEntries()){
                writes.Add((corner + new int3(n % 24, n / (24 * 28), n / 24 % 28), entry.Key));
                n++;
            }

            _world.SetVoxels(writes);
            foreach ((int3 position, ushort id) in writes) Assert.AreEqual(id, _world.GetVoxel(position));
            VoxelVariantTable variants = registry.GetVariantTable();
            Assert.IsTrue(writes.Any(w => variants.OrientationOf(w.Item2) > 0), "turned");
            Assert.IsTrue(writes.Any(w => variants.LayersOf(w.Item2) > 1), "layers of snow");
            Assert.IsTrue(writes.Any(w => variants.DryOf(w.Item2) != w.Item2), "in water");

            // A hole through the ground and a big block, by the console over several frames; both over the border
            int x = (chunk.x + 1) * ChunkWidth, z = chunk.y * ChunkDepth;
            CommandConsole console = CommandConsole.Active;
            foreach (string fill in new[]{
                         $"fill {x - 6} 40 {z + 4} {x + 5} 200 {z + 15} std:air",
                         $"fill {x - 20} 360 {z} {x + 19} 400 {z + 31} std:Stone",
                         $"fill {x - 3} 401 {z + 3} {x + 2} 401 {z + 9} std:Torch"
                     }){
                Assert.IsTrue(console.Submit(fill), fill);
                yield return WaitFor(() => console.RunningEdit == null, $"'{fill}' did not end");
            }

            yield return Built();
        }

        private ushort Id(string name){
            Assert.IsTrue(Registry.TryGetId("std:" + name, out ushort id), name);
            return id;
        }

        /// <summary>A chunk as the player sees it: its voxels, its light and the biomes that give grass and water their colours.</summary>
        private sealed class Snapshot{
            internal readonly (ushort, int)[] Voxels, Light;
            private readonly byte[] _biomes, _surface, _caves;
            private readonly ulong[] _links;
            private readonly uint _occupied;

            internal Snapshot(Chunk chunk){
                Voxels = Runs(chunk.VoxelData.Data);
                Light = chunk.LightReady ? Runs(chunk.LightData.Data) : null;
                _biomes = Of(chunk.VoxelData.Biomes);
                _surface = Of(chunk.VoxelData.SurfaceBiomes);
                _caves = Of(chunk.VoxelData.CaveBiomeCells);
                _links = Of(chunk.VoxelData.Links);
                _occupied = chunk.VoxelData.OccupiedPartitions;
            }

            private static (ushort, int)[] Runs(in UnsafeIntervalList<ushort> list){
                (ushort, int)[] runs = new (ushort, int)[list.CompressedLength];
                for (int i = 0; i < runs.Length; i++) runs[i] = (list.NodeAt(i).Value, list.NodeAt(i).Count);
                return runs;
            }

            private static T[] Of<T>(UnsafeList<T> list) where T : unmanaged{
                T[] copy = new T[list.Length];
                for (int i = 0; i < copy.Length; i++) copy[i] = list[i];
                return copy;
            }

            internal void AssertVoxels(Snapshot now, int2 chunk, string when){
                AssertRuns(Voxels, now.Voxels, $"voxels of {chunk} {when}");
                Assert.IsTrue(_biomes.Length > 0 && _biomes.SequenceEqual(now._biomes), $"biomes of {chunk} {when}");
                Assert.IsTrue(_surface.Length > 0 && _surface.SequenceEqual(now._surface), $"surface biomes of {chunk} {when}");
                Assert.IsTrue(_caves.SequenceEqual(now._caves), $"cave biomes of {chunk} {when}");
                Assert.IsTrue(now._links.Length == PartitionsPerChunk, $"links of {chunk} {when}");
                // An edit never clears the bit of a partition it emptied
                Assert.AreEqual(0, now._occupied & ~_occupied, $"partitions of {chunk} {when}");
            }

            internal void AssertSame(Snapshot now, int2 chunk, string when){
                AssertVoxels(now, chunk, when);
                if (Light != null && now.Light != null) AssertRuns(Light, now.Light, $"light of {chunk} {when}");
            }

            private static void AssertRuns((ushort, int)[] was, (ushort, int)[] now, string what){
                for (int i = 0; i < math.min(was.Length, now.Length); i++)
                    if (was[i] != now[i])
                        Assert.Fail($"{what}: run {i} was {was[i]}, is {now[i]}");
                Assert.AreEqual(was.Length, now.Length, what);
            }
        }

        private Dictionary<int2, Snapshot> Snapshots(){
            Dictionary<int2, Snapshot> all = new();
            int2 centre = _world.Focus.Pos.xz;
            for (int x = -Small - 1; x <= Small + 1; x++)
            for (int z = -Small - 1; z <= Small + 1; z++)
                if (_world.ChunkManager.TryGetChunk(centre + new int2(x, z), out Chunk chunk))
                    all.Add(chunk.Position, new Snapshot(chunk));
            return all;
        }

        private static void AssertSame(Dictionary<int2, Snapshot> was, Dictionary<int2, Snapshot> now, string when){
            int lit = 0;
            foreach ((int2 chunk, Snapshot before) in was){
                Assert.IsTrue(now.TryGetValue(chunk, out Snapshot after), $"{chunk} is loaded {when}");
                before.AssertSame(after, chunk, when);
                if (before.Light != null && after.Light != null) lit++;
            }

            Assert.GreaterOrEqual(lit, 9, "the light was compared too");
        }

        private IEnumerator Built(){
            int quiet = 0;
            yield return WaitFor(() => (quiet = _world.PipelineIdle && !Kept.IsPacking ? quiet + 1 : 0) > 5, "the world was not built");
        }

        private static IEnumerator WaitFor(Func<bool> done, string message){
            float deadline = Time.realtimeSinceStartup + Timeout;
            while (!done()){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail(message);
                yield return null;
            }
        }
    }
}
