using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Engine.Scripts.Data;
using Engine.Scripts.Render;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelConstants;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Plants in the wind (<see cref="VoxelWind" />): which voxels sway, how far, that the pieces of a plant stay together
    ///     (the shader's own functions, run by PlantWindProbe.compute), what the point builder counts, and that an edit
    ///     rebuilds every partition whose plants it changes.
    /// </summary>
    [Category(TestAreas.Wind)]
    public class PlantWindTests : PlantEditFixture{
        private static readonly PlantWindKind[] Kinds = { PlantWindKind.Standing, PlantWindKind.InWater, PlantWindKind.Hanging };

        // ── Which voxels sway ────────────────────────────────────────────────

        /// <summary>A new plant sways when its asset says so; this list is what the shipped assets say.</summary>
        [Test]
        public void SwayingVoxels_AreTheFlatPlants(){
            Dictionary<PlantWindKind, List<string>> found = Kinds.ToDictionary(k => k, _ => new List<string>());
            for (ushort id = 1; id < _registry.BaseCount; id++){
                PlantWindKind kind = _registry.Plants.WindKindOf(id);
                if (kind != PlantWindKind.None && _registry.TryGet(id, out Voxel voxel)) found[kind].Add(voxel.name);
            }

            CollectionAssert.AreEquivalent(new[]{
                "DeadBush", "Fern", "Flowers", "FlowersBlue", "FlowersRed", "FlowersYellow", "GrassF", "GrassFDead", "GrassFDry", "GrassFSwamp",
                "GrassFTall", "Reeds", "ReedsTall", "ReedsTallTop", "WheatStage1", "WheatStage2", "WheatStage3", "WheatStage4"
            }, found[PlantWindKind.Standing], "standing in the wind");
            CollectionAssert.AreEquivalent(new[]{ "Kelp", "KelpTop", "Seagrass", "SeagrassMedium", "SeagrassSmall", "SeagrassTall" },
                found[PlantWindKind.InWater], "in the swell");
            CollectionAssert.AreEquivalent(new[]{ "HangingMoss", "HangingMossBase", "HangingMossTip" },
                found[PlantWindKind.Hanging], "hanging in the wind");
        }

        /// <summary>
        ///     Every id of a swaying plant, its variants in water included: it is drawn by the shader that sways, nothing walks
        ///     into it, it holds on to the side it does not move at, and the view knows that it leans out of its cell.
        /// </summary>
        [Test]
        public void SwayingVoxels_FitTheRenderer(){
            NativeArray<Voxel.VoxelDef> defs = _registry.GetVoxelGenData().VoxelRenderDefs;
            const int sides = 0b110011; // the bits of +x, -x, +z and -z
            for (int i = 1; i < defs.Length; i++){
                ushort id = (ushort)i;
                PlantWindKind kind = _registry.Plants.WindKindOf(id);
                Assert.AreEqual((uint)kind, _registry.WindWord(id, defs[i]) & 3u, $"voxel {i}");
                if (kind == PlantWindKind.None) continue;
                Assert.AreEqual(_registry.Plants.WindKindOf(_registry.BaseOf(id)), kind);
                Assert.AreEqual(MeshLayer.Foliage, (MeshLayer)defs[i].MeshLayer, $"voxel {i}");
                Assert.IsFalse(defs[i].Collision, $"voxel {i}");
                Assert.AreEqual(new int3(0, kind == PlantWindKind.Hanging ? 1 : -1, 0), _registry.Plants.ToHolder(id), $"voxel {i}");
                Assert.AreEqual(sides, _registry.ViewTable[id] & sides, $"voxel {i} reaches out of its cell on all four sides");
            }
        }

        [TestCase("Flowers", 0)]
        [TestCase("GrassF", 0)]
        [TestCase("GrassFTall", 1)] // drawn two blocks high
        [TestCase("SeagrassTall", 1)]
        [TestCase("DeadBush", 1)] // stiff: the lower half of a plant twice as high
        public void OneVoxelPlants_KnowTheirHeight(string name, int extra){
            uint word = _registry.WindWord(Id(name), _registry.GetVoxelGenData().VoxelRenderDefs[Id(name)]);
            Assert.AreEqual(extra, (int)(word >> WindExtraShift));
        }

        // ── How far ──────────────────────────────────────────────────────────

        /// <summary>The rule in numbers: the way of the free end by the plant's height.</summary>
        [TestCase(PlantWindKind.Standing, 0.25f, 0.217f, 0.192f, 0.156f, 0.122f)]
        [TestCase(PlantWindKind.InWater, 0.2f, 0.187f, 0.175f, 0.156f, 0.134f)]
        [TestCase(PlantWindKind.Hanging, 0.14f, 0.14f, 0.14f, 0.14f, 0.122f)]
        public void FreeEnd_GoesLessTheHigherThePlant(PlantWindKind kind, float one, float two, float three, float five, float eight){
            foreach ((int height, float way) in new[]{ (1, one), (2, two), (3, three), (5, five) })
                Assert.AreEqual(way, VoxelWind.Reach(kind, height, 0f), 0.001f, $"{height} blocks");
            // The hold stops at 7, so the top piece of a longer plant still knows that it is higher
            Assert.AreEqual(eight, VoxelWind.Reach(kind, 7f, 1f) / Shape(kind, 7f / 8f), 0.001f, "8 blocks");
            Assert.AreEqual(0f, VoxelWind.Reach(kind, 0f, 3f), "the hold stands still");
            Assert.AreEqual(VoxelWind.Reach(kind, 7f, 7f), VoxelWind.Reach(kind, 20f, 20f), "both distances stop at 7");
        }

        private static float Shape(PlantWindKind kind, float s){
            return kind == PlantWindKind.Standing ? s * math.sqrt(s) : math.sqrt(s);
        }

        /// <summary>
        ///     The shader's functions: the same way as <see cref="VoxelWind.Reach" />, neighbouring pieces of a plant agree at
        ///     their joint, the hold stands still, for plants of 1 to 24 pieces at many places and times.
        /// </summary>
        [Test]
        public void Pieces_StayTogether(){
            List<Place> places = new();
            List<(int first, string what)> joints = new();
            List<(int at, string what)> holds = new();
            foreach (PlantWindKind kind in Kinds)
            for (int length = 1; length <= 24; length++)
            for (int piece = 0; piece < length; piece++){
                bool hangs = kind == PlantWindKind.Hanging;
                float3 cell = new(length * 13 + (int)kind * 5, hangs ? 60 - piece : 60 + piece, length * 29);
                string what = $"{kind}, {length} pieces, piece {piece}";
                float near = hangs ? 1f : 0f, away = 1f - near; // height of the end at the hold and of the other
                if (piece == 0) holds.Add((places.Count, what));
                places.Add(new Place(cell, new float3(0.2f, near, 0.8f), kind, piece, length - 1 - piece));
                if (piece < length - 1) joints.Add((places.Count, what));
                places.Add(new Place(cell, new float3(0.2f, away, 0.8f), kind, piece, length - 1 - piece));
            }

            float most = 0f;
            for (int i = 0; i < 20; i++){
                float4[] sways = Probe(places, i * 3.7, new float3(200f, 60f, 300f), 0f);
                for (int p = 0; p < places.Count; p++){
                    Place at = places[p];
                    bool hangs = at.Kind == (uint)PlantWindKind.Hanging;
                    float up = hangs ? 1f - at.Corner.y : at.Corner.y;
                    Assert.AreEqual(VoxelWind.Reach((PlantWindKind)at.Kind, at.Pieces.x + up, at.Pieces.y + 1f - up), sways[p].w, 1e-5f, "shader and C#");
                }

                foreach ((int at, string what) in holds) Assert.AreEqual(0f, math.length(sways[at].xyz), $"{what}: the hold");
                foreach ((int first, string what) in joints){
                    Assert.Less(math.distance(sways[first].xyz, sways[first + 1].xyz), 1e-5f, $"{what}: the joint to the next");
                    most = math.max(most, math.length(sways[first].xyz));
                }
            }

            Assert.Greater(most, 0.1f, "the joints were tested while the plants leaned");
        }

        /// <summary>No corner leaves the room the page bounds and the view leave for it, and the wind does move the plants.</summary>
        [Test]
        public void Corners_StayInsideThePageBounds(){
            Unity.Mathematics.Random random = new(7);
            List<Place> places = new();
            for (int i = 0; i < 20000; i++){
                int hold = i % 3 == 0 ? random.NextInt(8) : 0, end = random.NextInt(i % 5 == 0 ? 8 : 2);
                places.Add(new Place(random.NextFloat3(-4000f, 4000f), new float3(0f, random.NextFloat(1f + math.min(end, 1)), 0f),
                    Kinds[i % 3], hold, end));
            }

            float3 most = 0f;
            for (int i = 0; i < 40; i++)
                foreach (float4 sway in Probe(places, 1000.0 + i * 0.83, 0f, 1e6f))
                    most = math.max(most, math.abs(sway.xyz));
            TestContext.WriteLine($"largest shift {most}");
            Assert.LessOrEqual(math.max(most.x, most.z), PlantSwayMax);
            Assert.Greater(most.x, 0.2f);
            Assert.AreEqual(0f, most.y, "sideways only");
            Assert.GreaterOrEqual(ViewWalkKernel.FrustumMargin, PlantOffsetMax + PlantSwayMax, "the walk through the view");
            PageBounds still = PageBounds.FromPartition(new int3(1, 2, 3)), swaying = PageBounds.FromPartition(new int3(1, 2, 3), PlantSwayMax);
            Assert.AreEqual(new float3(PlantSwayMax, 0f, PlantSwayMax), math.round((swaying.Max - still.Max) * 1000f) / 1000f);
            Assert.AreEqual(new float3(PlantSwayMax, 0f, PlantSwayMax), math.round((still.Min - swaying.Min) * 1000f) / 1000f);
        }

        /// <summary>Switched off and far away nothing moves at all; in the dark only the swell under water.</summary>
        [Test]
        public void SwitchedOff_AndFarAway_NothingMoves(){
            List<Place> places = new(), dark = new();
            for (int i = 0; i < 300; i++){
                Place place = new(new float3(i, 60f, i * 3), new float3(0f, Kinds[i % 3] == PlantWindKind.Hanging ? 0f : 1f, 0f), Kinds[i % 3], 0, 0);
                places.Add(place);
                dark.Add(new Place(place.Position, place.Corner, Kinds[i % 3], 0, 0, 3));
            }

            bool on = VoxelWind.On;
            try{
                VoxelWind.On = false;
                Assert.IsTrue(Probe(places, 5.0, 0f, 1e6f).All(s => s.xyz.Equals(float3.zero)), "off");
                VoxelWind.On = true;
                Assert.IsTrue(Probe(places, 5.0, 0f, 1e6f).All(s => !s.xyz.Equals(float3.zero)), "on");
            }
            finally{
                VoxelWind.On = on;
            }

            float3 far = new(0f, 60f + DetailLimits.Plants + 1f, 0f);
            Assert.IsTrue(Probe(places, 5.0, far, 0f).All(s => s.xyz.Equals(float3.zero)), "far away");
            float4[] inDark = Probe(dark, 5.0, 0f, 1e6f);
            for (int i = 0; i < dark.Count; i++)
                Assert.AreEqual(Kinds[i % 3] == PlantWindKind.InWater, !inDark[i].xyz.Equals(float3.zero), $"in the dark, {Kinds[i % 3]}");
        }

        /// <summary>The clock: phases stay in range, run on smoothly after days of play and depend on the time alone.</summary>
        [Test]
        public void Phases_RunSmoothlyForDays(){
            const double frame = 1.0 / 120.0;
            foreach (double time in new[]{ 0.0, 3.0, 86400.0 * 3.0 }){
                float4 before = VoxelWind.AirPhases(time);
                Assert.AreEqual(before, VoxelWind.AirPhases(time));
                for (int i = 1; i <= 2000; i++){
                    float4 air = VoxelWind.AirPhases(time + i * frame), water = VoxelWind.WaterPhases(time + i * frame);
                    Assert.IsTrue(math.all(air >= 0f & air <= 2f * math.PI) && math.all(water >= 0f & water <= 2f * math.PI));
                    float4 step = math.abs(air - before);
                    step = math.min(step, 2f * math.PI - step);
                    Assert.IsTrue(math.all(step > 0.003f & step < 0.018f), $"step {step} at {time + i * frame} s");
                    before = air;
                }
            }
        }

        // ── What the point builder counts ────────────────────────────────────

        /// <summary>
        ///     The pieces of plants that cross a partition border, read from the points: each knows how many follow to its hold
        ///     and to its free end, also beyond the box the point builder prepares, 7 at most.
        /// </summary>
        [TestCase("ReedsTall", "ReedsTallTop", 1, 3, PlantWindKind.Standing)]
        [TestCase("ReedsTall", "ReedsTallTop", 12, 5, PlantWindKind.Standing)]
        [TestCase("Kelp~Water", "KelpTop~Water", 20, 9, PlantWindKind.InWater)]
        [TestCase("HangingMoss", "HangingMossTip", 5, 2, PlantWindKind.Hanging)]
        [TestCase("HangingMoss", "HangingMossTip", 16, 8, PlantWindKind.Hanging)]
        public void Pieces_AreCountedAcrossThePartitionBorder(string middle, string tip, int length, int below, PlantWindKind kind){
            const int border = 2 * PartitionHeight;
            int3 lowest = new(5, border - below, 9);
            bool hangs = kind == PlantWindKind.Hanging;
            for (int i = 0; i < length; i++){
                int fromHold = hangs ? length - 1 - i : i;
                Set(lowest + new int3(0, i, 0), fromHold == length - 1 ? tip : middle);
            }

            // One of another plant right at each end does not count
            string other = hangs ? "ReedsTall" : "HangingMoss";
            Set(lowest + Down, other);
            Set(lowest + new int3(0, length, 0), other);

            Dictionary<int, (PlantWindKind kind, int hold, int end)> read = new();
            foreach (int partition in new[]{ 1, 2 })
            foreach (Point p in Points(partition))
                if (p.CellY >= lowest.y && p.CellY < lowest.y + length){
                    if (read.TryGetValue(p.CellY, out var seen)) Assert.AreEqual(seen, p.Wind, "all quads of a piece agree");
                    read[p.CellY] = p.Wind;
                }

            Assert.AreEqual(length, read.Count, "every piece is drawn");
            for (int i = 0; i < length; i++){
                int fromHold = hangs ? length - 1 - i : i;
                Assert.AreEqual((kind, math.min(fromHold, 7), math.min(length - 1 - fromHold, 7)), read[lowest.y + i], $"piece {fromHold} of {length}");
            }
        }

        /// <summary>
        ///     Every swaying voxel, its variants in water included, through both shaders: the point builder marks each of its
        ///     quads, and the vertex stage moves its free end by what the points say. Under the open sky all of them move, in a
        ///     cave only those under water.
        /// </summary>
        [TestCase(15)]
        [TestCase(0)]
        public void EverySwayingVoxel_MovesInItsLight(int sky){
            Dictionary<int3, ushort> planted = new();
            for (int i = 1; i < _registry.GetVoxelGenData().VoxelRenderDefs.Length; i++){
                if (_registry.Plants.WindKindOf((ushort)i) == PlantWindKind.None) continue;
                int3 cell = new(1 + planted.Count % 15 * 2, PartitionHeight + 5, 1 + planted.Count / 15 * 2);
                planted[cell] = (ushort)i;
                _manager.SetVoxel((ushort)i, cell);
            }

            Assert.Less(planted.Keys.Max(c => c.z), ChunkWidth, "all of them fit into the chunk");
            ILookup<int3, Point> points = Points(1, (ushort)(sky << 12)).ToLookup(p => p.Cell);
            List<Place> places = new();
            List<int3> cells = new();
            foreach ((int3 cell, ushort id) in planted){
                PlantWindKind kind = _registry.Plants.WindKindOf(id);
                Assert.IsNotEmpty(points[cell], $"{NameOf(id)} is drawn");
                foreach (Point p in points[cell]){
                    Assert.AreEqual(kind, p.Wind.Item1, $"{NameOf(id)}: the mark on each quad");
                    Assert.AreEqual((uint)sky, p.Sky, $"{NameOf(id)}: its light");
                    cells.Add(cell);
                    places.Add(new Place(cell, new float3(0.5f, kind == PlantWindKind.Hanging ? 0f : 1f, 0.5f), p.Wind.Item1, p.Wind.Item2, p.Wind.Item3, p.Sky));
                }
            }

            float[] most = new float[places.Count];
            for (int t = 0; t < 20; t++){
                float4[] sways = Probe(places, t * 1.3, 0f, 1e6f);
                for (int i = 0; i < most.Length; i++) most[i] = math.max(most[i], math.length(sways[i].xyz));
            }

            for (int i = 0; i < most.Length; i++){
                string name = NameOf(planted[cells[i]]);
                if (sky == 0 && places[i].Kind != (uint)PlantWindKind.InWater) Assert.AreEqual(0f, most[i], $"{name} stands still in a cave");
                else Assert.Greater(most[i], 0.05f, $"{name} moves");
            }

            TestContext.WriteLine($"{planted.Count} voxels, {places.Count} quads: " + string.Join(", ", planted.Values.Select(NameOf)));
        }

        /// <summary>Roots are wood: no point of a hanging strand carries the wind, also under the open sky.</summary>
        [Test]
        public void HangingRoots_StandStill(){
            const int top = PartitionHeight + 9;
            Set(new int3(5, top, 9), "HangingRootsBase");
            Set(new int3(5, top - 1, 9), "HangingRoots");
            Set(new int3(5, top - 2, 9), "HangingRootsTip");
            Point[] points = Points(1);
            CollectionAssert.AreEquivalent(new[]{ top - 2, top - 1, top }, points.Select(p => p.Cell.y).Distinct(), "all three pieces are drawn");
            foreach (Point p in points) Assert.AreEqual((PlantWindKind.None, 0, 0), p.Wind, $"at {p.Cell}");
        }

        [Test]
        public void OneVoxelPlants_CountNoNeighbours(){
            Set(new int3(4, Ground + 1, 4), "GrassFTall");
            Set(new int3(6, Ground + 1, 4), "Flowers");
            Set(new int3(6, Ground + 2, 4), "Flowers");
            Set(new int3(8, Ground + 1, 4), "MushroomRed");
            Point[] points = Points(1);
            Assert.IsNotEmpty(points);
            foreach (Point p in points)
                Assert.AreEqual(p.CellX switch{
                    4 => (PlantWindKind.Standing, 0, 1),
                    6 => (PlantWindKind.Standing, 0, 0),
                    _ => (PlantWindKind.None, 0, 0)
                }, p.Wind, $"at x {p.CellX}");
        }

        // ── Edits ────────────────────────────────────────────────────────────

        /// <summary>
        ///     Breaks and sets every cell of a plant across a partition border: whenever the points of a partition come out
        ///     different, the edit has flagged it. Else a stem opens at the border until something else rebuilds it.
        /// </summary>
        [TestCase("ReedsTall", false)]
        [TestCase("HangingMoss", true)]
        public void Edits_RebuildEveryPartitionTheyChange(string piece, bool hangs){
            const int border = 2 * PartitionHeight, from = border - 11, to = border + 11;
            int3 At(int y) => new(5, y, 9);
            for (int y = from; y <= to; y++) Set(At(y), piece);
            int fromAfar = 0, tooFar = 0;
            for (int y = from; y <= to; y++)
            foreach (string now in new[]{ null, piece }){
                ulong[] before = { Hash(1), Hash(2) };
                Unflag();
                Set(At(y), now);
                foreach (int partition in new[]{ 1, 2 }){
                    bool changed = Hash(partition) != before[partition - 1], flagged = _manager.ShouldReMesh(new int3(0, partition, 0));
                    Assert.IsTrue(flagged || !changed, $"{piece} at {y}: partition {partition} is drawn differently and must be rebuilt");
                    bool own = y / PartitionHeight == partition;
                    int away = partition == 1 ? y - border + 1 : border - y; // to the partition's nearest cell
                    if (!own && changed && away > 1) fromAfar++;
                    if (!own && flagged && away > WindPiecesMax) tooFar++;
                }
            }

            Assert.Greater(fromAfar, 0, "edits that do not touch the border reach across it");
            Assert.AreEqual(0, tooFar, "edits out of reach leave the other partition alone");
        }

        /// <summary>
        ///     An edit two blocks away from the border changes how the pieces on both sides sway, so both partitions are drawn from the
        ///     same frame on, or the joint would jump. No face is at stake, so neither has to come first.
        /// </summary>
        [TestCase("ReedsTall")]
        [TestCase("HangingMoss")]
        public void Edits_ChangeBothPartitionsInOneFrame(string piece){
            const int border = 2 * PartitionHeight, up = 1 << 2, down = 1 << 3; // sides in the order of ChunkManager.SwapDirections
            int3 below = new(0, 1, 0), above = new(0, 2, 0);
            int3 At(int y) => new(5, y, 9);
            for (int y = border - 6; y < border + 6; y++) Set(At(y), piece);
            foreach (int y in new[]{ border - 3, border + 2 })
            foreach (string now in new[]{ null, piece }){
                Edit(y, now);
                Assert.AreEqual((up, down), (_manager.SwapSides(below), _manager.SwapSides(above)), $"{piece} at {y}: both change together");
                Assert.AreEqual((0, 0), (_manager.SwapAfter(below), _manager.SwapAfter(above)), $"{piece} at {y}: in no order");
            }

            Edit(border - 1, null);
            Assert.AreEqual((up, down), (_manager.SwapSides(below), _manager.SwapSides(above)));
            Assert.AreEqual((up, 0), (_manager.SwapAfter(below), _manager.SwapAfter(above)), "a block at the border keeps its order");

            for (int y = border - 6; y < border + 6; y++) Set(At(y), "Stone");
            Edit(border - 3, null);
            Assert.AreEqual((0, 0), (_manager.SwapSides(below), _manager.SwapSides(above)), "no plant, no partner");
            return;

            void Edit(int y, string name){
                _manager.BuildStarted(below);
                _manager.BuildStarted(above);
                Set(At(y), name);
            }
        }

        /// <summary>A plant of one voxel or a block near the border costs no further rebuild, nor does a gap in the stem.</summary>
        [Test]
        public void Edits_AwayFromAStem_RebuildOnlyTheirOwn(){
            const int border = 2 * PartitionHeight;
            int3 At(int y) => new(5, y, 9);
            foreach (string piece in new[]{ "Stone", "Flowers", "PointedDripstone" }){
                for (int y = border - 5; y < border + 5; y++) Set(At(y), piece);
                Unflag();
                Set(At(border - 3), "Dirt");
                Assert.IsTrue(_manager.ShouldReMesh(new int3(0, 1, 0)));
                Assert.IsFalse(_manager.ShouldReMesh(new int3(0, 2, 0)), piece);
            }

            for (int y = border - 5; y < border + 5; y++) Set(At(y), y == border - 2 ? null : "ReedsTall");
            Unflag();
            Set(At(border - 4), null);
            Assert.IsFalse(_manager.ShouldReMesh(new int3(0, 2, 0)), "the stem has a gap in between");
        }

        /// <summary>A big fill (written as columns, flagged once at its end) reaches as far.</summary>
        [Test]
        public void BigFills_RebuildThePiecesAboveAndBelow(){
            const int border = 2 * PartitionHeight;
            for (int y = border - 6; y < border + 12; y++) Set(new int3(5, y, 9), "ReedsTall");
            ulong before = Hash(2);
            Unflag();
            int3 low = new(5, border - 6, 9), high = new(5, border - 5, 9);
            _manager.WriteColumns(new[]{ (low, 2, (ushort)0) }, new List<(int3, int, ushort)>(), out int _);
            _manager.RefreshVoxels(low, high);
            Assert.AreNotEqual(before, Hash(2));
            Assert.IsTrue(_manager.ShouldReMesh(new int3(0, 2, 0)));
            Assert.IsFalse(_manager.ShouldReMesh(new int3(0, 3, 0)));
        }

        private void Unflag(){
            for (int x = -1; x <= 2; x++)
            for (int z = -1; z <= 2; z++)
            for (int y = 0; y < PartitionsPerChunk; y++)
                _manager.ReMeshStarted(new int3(x, y, z));
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct Place{
            public float3 Position, Corner;
            public uint Kind;
            public uint2 Pieces;
            public uint Sky;

            public Place(float3 position, float3 corner, PlantWindKind kind, int hold, int end, uint sky = 15){
                Position = position;
                Corner = corner;
                Kind = (uint)kind;
                Pieces = new uint2((uint)math.min(hold, 7), (uint)math.min(end, 7));
                Sky = sky;
            }
        }

        /// <summary>
        ///     The shift of each place (xyz) and its reach (w) by the shader at a time. A <paramref name="follow" /> above 0
        ///     moves all places beside the camera, by dividing the fade away.
        /// </summary>
        private static float4[] Probe(List<Place> places, double time, float3 camera, float follow){
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Engine/Tests/EditMode/PlantWindProbe.compute");
            Assert.IsNotNull(shader, "PlantWindProbe.compute");
            using GraphicsBuffer input = new(GraphicsBuffer.Target.Structured, places.Count, Marshal.SizeOf<Place>());
            using GraphicsBuffer output = new(GraphicsBuffer.Target.Structured, places.Count, 16);
            input.SetData(places);
            VoxelWind.Apply(time);
            DetailLimits.Apply();
            foreach (int id in new[]{ VoxelWindNameID, VoxelDetailFadeNameID, VoxelWindRuleNameID, VoxelWindPhaseNameID, VoxelWindWaterPhaseNameID }) shader.SetVector(id, Shader.GetGlobalVector(id));
            Vector4 limits = Shader.GetGlobalVector(VoxelDetailNameID);
            if (follow > 0f) limits.y = follow; // no place is far away
            shader.SetVector(VoxelDetailNameID, limits);
            shader.SetVector("_Camera", new float4(camera, 0f));
            shader.SetInt("_PlaceCount", places.Count);
            shader.SetBuffer(0, "_Places", input);
            shader.SetBuffer(0, "_Sways", output);
            shader.Dispatch(0, (places.Count + 63) / 64, 1, 1);
            float4[] sways = new float4[places.Count];
            output.GetData(sways);
            return sways;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point{
            private readonly float3 _position;
            private readonly uint4 _packed;

            public int CellY => (int)_position.y;
            public int CellX => (int)math.round(_position.x); // shifted by at most 1/6

            public int3 Cell => (int3)math.round(_position); // shifted sideways and down by less than half a block
            public uint Sky => _packed.y & 0xF;

            public (PlantWindKind, int, int) Wind => ((PlantWindKind)(_packed.z >> 15 & 1u | (_packed.x >> 30 & 1u) << 1),
                (int)(_packed.z >> 8 & 7u), (int)(_packed.z >> 11 & 7u));

            public ulong Hash => math.hash(math.asuint(_position)) | (ulong)math.hash(_packed) << 32;
        }

        private string NameOf(ushort id){
            return (_registry.TryGet(id, out Voxel voxel) ? voxel.name : $"voxel {id}") + (_registry.DryOf(id) != id ? "~" : "");
        }

        private ulong Hash(int partition){
            return Points(partition).Aggregate(0UL, (sum, p) => sum + p.Hash); // the threads write in any order
        }

        /// <summary>The plants' points of a partition of chunk (0, 0), built from the voxels the chunk manager holds, all in one light (full sky light).</summary>
        private Point[] Points(int partition, ushort lit = 0xF000){
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Engine/Shaders/Urp/ComputeShaders/PointBuilder.compute");
            using ChunkIntervalStore store = new(64, 32, shader);
            using PointBuilderHandler handler = new(shader, _registry.VoxelRenderDefBuffer, _registry.QuadTexPairBuffer, _registry.QuadBuffer);
            IntervalRange air = default, light = default, main = default;
            UploadWhole(store, ref air, 0);
            UploadWhole(store, ref light, lit);
            Assert.IsTrue(_manager.TryGetChunk(int2.zero, out Chunk chunk));
            store.Upload(ref main, chunk.VoxelData.Data);
            Dictionary<int2, IntervalRange> voxels = new(), lights = new();
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++){
                voxels[new int2(x, z)] = x == 0 && z == 0 ? main : air;
                lights[new int2(x, z)] = light;
            }

            PartitionBuildRequest request = new(new int3(0, partition, 0));
            request.CollectLists(voxels, lights);
            Assert.IsTrue(request.IsValid);
            handler.BuildPoints(request, store);
            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(handler.TryCompleteBuild(out int[] counts));
            Point[] points = new Point[counts[(int)MeshLayer.Foliage]];
            if (points.Length > 0) handler.FoliagePointsOut.GetData(points, 0, 0, points.Length);
            return points;
        }

        private static void UploadWhole(ChunkIntervalStore store, ref IntervalRange range, ushort value){
            UnsafeIntervalList<ushort> list = new(4, Allocator.Temp);
            list.AddInterval(value, VoxelsPerChunk);
            store.Upload(ref range, list);
            list.Dispose();
        }
    }
}
