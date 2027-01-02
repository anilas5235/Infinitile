using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Tests.Shared;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     What stops the player in every shipped voxel id (<see cref="VoxelRegistry.CollisionShapes" />): the kinds by hand,
    ///     no box larger than what is drawn, and a player set anywhere into a geode of the shipped world can move.
    /// </summary>
    [Category(TestAreas.Player)]
    public class CollisionShapeTests{
        private static readonly string[] Columns = { "PointedDripstone", "PointedBasalt", "Icicle" };
        private static readonly string[] Pieces = { "", "Base", "Frustum", "Tip" };

        private static readonly string[] Clusters = {
            "AmethystCluster", "QuartzCluster", "GypsumCrystalCluster", "CitrineCluster", "CelestineCluster"
        };

        private VoxelRegistry _registry;

        [OneTimeSetUp]
        public void SetUp(){
            Texture2D error = Resources.Load<Texture2D>("Artwork/TexErrorT");
            _registry = new VoxelRegistry();
            _registry.Initialize(Resources.Load<Texture2D>("Artwork/TexError"), error, error);
            foreach (VoxelDataPackage package in Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages"))
            foreach (Voxel voxel in package.voxel.Where(v => v))
                _registry.Register(package.packagePrefix, voxel);
            _registry.FinalizeRegistry();
        }

        [OneTimeTearDown]
        public void TearDown(){
            _registry?.Dispose();
        }

        private ushort Id(string name){
            return _registry.GetIdOrThrow("std:" + name);
        }

        private CollisionBox[] Boxes(ushort id){
            CollisionShapes shapes = _registry.CollisionShapes;
            int2 range = shapes.RangeOf(id);
            return Enumerable.Range(range.x, range.y).Select(i => shapes.Box(i)).ToArray();
        }

        private static string Text(IEnumerable<CollisionBox> boxes){
            return string.Join(" + ", boxes.Select(b => $"{b.Min * 16f}…{b.Max * 16f}").OrderBy(t => t));
        }

        private static CollisionBox Of(float x0, float y0, float z0, float x1, float y1, float z1){
            return new CollisionBox(new float3(x0, y0, z0) / 16f, new float3(x1, y1, z1) / 16f);
        }

        private static float Volume(CollisionBox box){
            float3 size = box.Max - box.Min;
            return size.x * size.y * size.z;
        }

        private void AreBoxes(string name, ushort id, params CollisionBox[] expected){
            CollisionBox[] actual = Boxes(id);
            string text = $"{name} ({id}): expected {Text(expected)}, was {Text(actual)}";
            Assert.AreEqual(expected.Length, actual.Length, text);
            foreach (CollisionBox box in expected)
                Assert.IsTrue(actual.Any(a => math.all(math.abs(a.Min - box.Min) < 1e-4f) && math.all(math.abs(a.Max - box.Max) < 1e-4f)), text);
        }

        /// <summary>
        ///     A body runs and jumps past every shipped form that is not a whole block: on the ground, at its head and
        ///     overhead. Every form is a lane of one small world, all bodies move in the same frames.
        /// </summary>
        [Test]
        [Category(TestTiers.Smoke)]
        public void EveryForm_IsPassedWithoutEnteringIt([Values(60, 10)] int framesPerSecond){
            const int apart = 8, form = 3;
            CollisionShapes shapes = _registry.CollisionShapes;
            using BodyWorld world = new();
            List<(ushort id, int y, int z, float3 feet, BodyWalk walk, BodyWatch watch)> lanes = new();
            for (int id = 0; id < shapes.Count; id++){
                int2 range = shapes.RangeOf((ushort)id);
                if (range.y == 0 || math.all(range == shapes.SolidRange)) continue;
                for (int y = 0; y < 3; y++){
                    int z = lanes.Count * apart;
                    world[form, BodyWorld.Floor + y, z] = (ushort)id;
                    lanes.Add(((ushort)id, y, z, new float3(0.5f, BodyWorld.Floor, z + 0.5f), default, new BodyWatch(shapes, BodyWorld.Player, 1f)));
                }
            }

            List<string> wrong = new();
            float time = 1f / framesPerSecond;
            for (int i = 0; i < lanes.Count; i++){
                (ushort id, int y, int z, float3 feet, BodyWalk walk, BodyWatch watch) = lanes[i];
                string fault = null;
                for (float at = 0f; at < 3f && fault == null; at += time){
                    BodyMoveResult move = walk.Walk(ref world.World, shapes, feet, new float2(6f, 0f), at > 1f, 1.25f, -25f, time, BodyWorld.Player);
                    feet = move.Feet;
                    fault = watch.See(ref world.World, feet, move.Waiting, time);
                }

                // At the head a form may stop the body; on the ground it is jumped over, overhead there is room below
                if (fault == null && y != 1 && feet.x < form + 1.3f) fault = $"stops the way at x {feet.x - form:F3}";
                if (fault == null) continue;
                _registry.TryGet(id, out Voxel voxel);
                wrong.Add($"{(voxel ? voxel.name : "id")}#{id}, {(y == 0 ? "on the ground" : y == 1 ? "at the head" : "overhead")}: {fault}");
            }

            TestContext.WriteLine($"{lanes.Count} lanes");
            Assert.Greater(lanes.Count, 300, "forms that are not whole blocks");
            Assert.IsEmpty(wrong, $"{wrong.Count} of {lanes.Count} lanes:\n{string.Join("\n", wrong.Take(20))}");
        }

        [Test]
        [Category(TestTiers.Smoke)]
        public void EveryId_HasTheShapeOfItsKind(){
            NativeArray<Voxel.VoxelDef> defs = _registry.GetVoxelGenData().VoxelRenderDefs;
            int none = 0, full = 0, floor = 0, others = 0;
            for (int i = 0; i < _registry.CollisionShapes.Count; i++){
                ushort id = (ushort)i;
                Voxel.VoxelDef def = defs[i];
                _registry.TryGet(id, out Voxel voxel);
                CollisionBox[] boxes = Boxes(id);
                foreach (CollisionBox box in boxes)
                    Assert.IsTrue(math.all(box.Min >= 0f) && math.all(box.Max <= 1f) && math.all(box.Min < box.Max), $"id {i}: {Text(boxes)}");
                if (voxel && voxel.HasBodyBox){
                    Assert.IsFalse(def.Collision, $"{voxel.name}: a box of its own is for voxels the generator sees without collision");
                    Assert.AreEqual(1, boxes.Length, voxel.name);
                    others++;
                }
                else if (!def.Collision){
                    Assert.IsEmpty(boxes, $"id {i} has no collision");
                    none++;
                }
                else if (def.FloorHeight is > 0 and < 16){
                    AreBoxes(voxel.name, id, Of(0, 0, 0, 16, def.FloorHeight, 16));
                    floor++;
                }
                else if (boxes.Length == 1 && math.all(boxes[0].Min == 0f) && math.all(boxes[0].Max == 1f)) full++;
                else{
                    Assert.IsTrue(voxel.name.Contains("Slab") || voxel.name.Contains("Stair"), $"{voxel.name} ({i}) is no whole block: {Text(boxes)}");
                    others++;
                }
            }

            TestContext.WriteLine($"{none} ids stop nobody, {full} are whole blocks, {floor} stand on the floor, {others} have other boxes");
            Assert.Greater(full, 100);
            Assert.Greater(floor, 8);
        }

        /// <summary>A body swims in every liquid and in what stands in one, and in nothing else.</summary>
        [Test]
        [Category(TestTiers.Smoke)]
        public void EveryId_IsTheLiquidItIsIn(){
            CollisionShapes shapes = _registry.CollisionShapes;
            ushort water = Id("Water"), lava = Id("Lava");
            Assert.AreEqual(1f, shapes.LiquidOf(water), "water");
            Assert.AreEqual(0.5f, shapes.LiquidOf(lava), "lava is thicker");
            Assert.AreEqual(0f, shapes.LiquidOf(0), "air");
            Assert.AreEqual(0f, shapes.LiquidOf(Id("Stone")), "stone");
            Assert.AreEqual(0f, shapes.LiquidOf(Id("Ice")), "ice");
            Assert.AreEqual(0f, shapes.LiquidOf(ushort.MaxValue), "an unknown id");
            NativeArray<Voxel.VoxelDef> defs = _registry.GetVoxelGenData().VoxelRenderDefs;
            int standing = 0;
            for (int i = 0; i < shapes.Count; i++){
                ushort id = (ushort)i, of = defs[i].InLiquid;
                _registry.TryGet(id, out Voxel voxel);
                if (of != 0) standing++;
                float expected = of != 0 ? shapes.LiquidOf(of) : voxel && voxel.category == VoxelCategory.Liquids ? voxel.swimSpeed : 0f;
                Assert.AreEqual(expected, shapes.LiquidOf(id), $"{(voxel ? voxel.name : "id")} ({i})");
            }

            Assert.Greater(standing, 20, "plants and slabs in water");
        }

        [Test]
        [Category(TestTiers.Smoke)]
        public void Slabs_EveryHalf(){
            int slabs = 0;
            for (ushort id = 1; id < _registry.BaseCount; id++){
                if (!_registry.TryGet(id, out Voxel voxel) || !voxel.topBottom || voxel.HasBodyBox || !voxel.collision || voxel.facing != VoxelFacing.Slab) continue;
                slabs++;
                AreBoxes(voxel.name, id, Of(0, 0, 0, 16, 8, 16));
                AreBoxes(voxel.name + " above", _registry.VariantOf(id, VoxelOrientation.UpsideDown), Of(0, 8, 0, 16, 16, 16));
                AreBoxes(voxel.name + " open to +x", _registry.VariantOf(id, VoxelOrientation.SlabPosX), Of(0, 0, 0, 8, 16, 16));
                AreBoxes(voxel.name + " open to -x", _registry.VariantOf(id, VoxelOrientation.SlabNegX), Of(8, 0, 0, 16, 16, 16));
                AreBoxes(voxel.name + " open to +z", _registry.VariantOf(id, VoxelOrientation.SlabPosZ), Of(0, 0, 0, 16, 16, 8));
                AreBoxes(voxel.name + " open to -z", _registry.VariantOf(id, VoxelOrientation.SlabNegZ), Of(0, 0, 8, 16, 16, 16));
            }

            Assert.Greater(slabs, 0);
        }

        /// <summary>Stairs in every turn: a half block and a quarter on the side the drawn stair has it.</summary>
        [Test]
        [Category(TestTiers.Smoke)]
        public void Stairs_AreTheirTwoParts_InEveryTurn(){
            int stairs = 0;
            for (int i = 1; i < _registry.CollisionShapes.Count; i++){
                if (!_registry.TryGet((ushort)i, out Voxel voxel) || !voxel.name.Contains("Stair")) continue;
                stairs++;
                VoxelTargetShapes drawn = _registry.TargetShapes;
                Assert.AreEqual(2, drawn.BoxCount((ushort)i), voxel.name);
                CollisionBox[] parts = new CollisionBox[2];
                for (int b = 0; b < 2; b++){
                    drawn.GetBox((ushort)i, b, out float3 min, out float3 max);
                    parts[b] = new CollisionBox(min, max);
                }

                AreBoxes($"{voxel.name} {i}", (ushort)i, parts);
                Assert.AreEqual(0.75f, parts.Sum(Volume), 1e-4f, "three quarters of a block");
            }

            Assert.GreaterOrEqual(stairs, 8, "every turn");
        }

        /// <summary>The box of a cluster sits on the face it grows from, whichever that is.</summary>
        [Test]
        [Category(TestTiers.Smoke)]
        public void Clusters_SitOnTheirFloorWallOrCeiling(){
            foreach (string name in Clusters){
                ushort dry = Id(name);
                Assert.IsTrue(_registry.TryGet(dry, out Voxel voxel));
                HashSet<int3> faces = new();
                for (byte o = 0; o < VoxelOrientation.Slots; o++){
                    ushort id = _registry.VariantOf(dry, o);
                    if (o > 0 && id == dry) continue;
                    CollisionBox box = Boxes(id).Single();
                    VoxelTarget drawn = _registry.TargetOf(id);
                    Assert.IsTrue(math.all(box.Min >= drawn.Min - 1e-3f) && math.all(box.Max <= drawn.Max + 1e-3f), $"{name} {o}: {Text(new[]{ box })} is not in what is drawn");
                    int3 face = (int3)(box.Max == 1f) - (int3)(box.Min == 0f);
                    Assert.AreEqual(1, math.csum(math.abs(face)), $"{name} {o} sits on one face");
                    faces.Add(face);
                    float3 size = box.Max - box.Min;
                    Assert.AreEqual(voxel.bodyTo.z / 16f, math.cmin(size), 1e-4f, $"{name} {o}: how far it stands out");
                    Assert.LessOrEqual(math.cmin(size), 0.5f, $"{name}: on the floor one steps over it");
                }

                Assert.AreEqual(6, faces.Count, $"{name}: floor, ceiling and four walls");
            }
        }

        [Test]
        [Category(TestTiers.Smoke)]
        public void Columns_AreOneSmoothPost(){
            foreach (string column in Columns){
                CollisionBox middle = Boxes(Id(column)).Single();
                Assert.AreEqual(0f, middle.Min.y);
                Assert.AreEqual(1f, middle.Max.y, "stacked pieces leave no gap");
                foreach (string piece in Pieces){
                    ushort id = Id(column + piece);
                    CollisionBox up = Boxes(id).Single(), down = Boxes(_registry.VariantOf(id, VoxelOrientation.UpsideDown)).Single();
                    Assert.AreEqual(0f, up.Min.y, $"{column}{piece} stands on what is below");
                    Assert.AreEqual(1f, down.Max.y, $"{column}{piece} hangs from what is above");
                    Assert.IsTrue(math.all(up.Min.xz >= middle.Min.xz) && math.all(up.Max.xz <= middle.Max.xz), $"{column}{piece} is no wider than the column");
                    Assert.IsTrue(math.all(math.abs(up.Min.xz + up.Max.xz - 1f) < 1e-4f), $"{column}{piece}: in the middle, for every turn it is drawn in");
                    VoxelTarget drawn = _registry.TargetOf(id);
                    Assert.IsTrue(math.all(up.Min >= drawn.Min) && math.all(up.Max <= drawn.Max), $"{column}{piece} is not larger than what is drawn");
                }
            }
        }

        [Test]
        [Category(TestTiers.Smoke)]
        public void LooseStonesCoralsAndPlants_StopNobody(){
            foreach (string name in new[]{ "Rock", "RockMossy", "CoralBranchBlue", "CoralFanPink", "TubeSponge", "SeaPickle4", "MushroomRed", "GrassF", "Reeds", "Torch", "Kelp", "Water", "Lava" })
                Assert.IsEmpty(Boxes(Id(name)), name);
        }

        // ── In a geode ───────────────────────────────────────────────────────

        private struct Voxels : IVoxelSource{
            public ushort[] Ids;
            public int3 Origin, Size;

            public bool TryGetVoxel(int3 position, out ushort id){
                int3 p = position - Origin;
                bool inside = math.all(p >= 0) && math.all(p < Size);
                id = inside ? Ids[(p.x * Size.z + p.z) * Size.y + p.y] : (ushort)0;
                return inside;
            }
        }

        /// <summary>
        ///     Two geodes of the shipped world (seed 1337). From every block of their hollows the player is set down as after
        ///     a teleport: it ends in free room. No crystal holds it there: from every such place it can walk or jump away,
        ///     or could not without the crystals either (a narrow crack in the rock).
        /// </summary>
        [TestCase(0, 18, "std:CitrineCluster")]
        [TestCase(11, 49, "std:CelestineCluster")]
        public void InAGeode_NobodyGetsStuck(int chunkX, int chunkZ, string cluster){
            Voxels world = Generate(new int2(chunkX, chunkZ), out HashSet<int3> hollow, out HashSet<ushort> clusters, cluster);
            Voxels bare = world;
            bare.Ids = world.Ids.Select(id => clusters.Contains(id) ? (ushort)0 : id).ToArray();
            CollisionShapes shapes = _registry.CollisionShapes;
            BodyBox body = BodyWorld.Player;
            HashSet<int3> places = new();
            int stuck = 0, cracks = 0, outside = 0;
            string first = "";
            foreach (int3 cell in hollow){
                Assert.IsTrue(VoxelBoxMover.TryFindGround(ref world, shapes, cell + new float3(0.5f, 0f, 0.5f), body, out float3 ground), $"no ground from {cell}");
                Assert.IsTrue(VoxelBoxMover.IsFree(ref world, shapes, ground, body), $"no free room from {cell}");
                if (!places.Add((int3)math.round(ground * 16f))) continue;
                if (!hollow.Contains((int3)math.floor(ground + new float3(0f, 0.01f, 0f)))) outside++;
                if (CanLeave(ref world, ground)) continue;
                if (!CanLeave(ref bare, ground)){
                    cracks++;
                    continue;
                }

                stuck++;
                if (stuck <= 5) first += $" {ground}";
            }

            TestContext.WriteLine($"{hollow.Count} blocks of hollow, {places.Count} places to stand, {outside} of them outside the hollow, {cracks} in cracks of the rock, {stuck} held by crystals:{first}");
            Assert.Greater(places.Count, 20);
            // Otherwise a mover that gets nobody away would pass, or one that sets everybody somewhere else
            Assert.Less(cracks, places.Count / 10, "places in cracks of the rock");
            Assert.Less(outside, places.Count / 3, "places outside the hollow");
            Assert.AreEqual(0, stuck, $"places the crystals hold one in:{first}");
        }

        // Whether a player gets a block away in one of eight directions, jumping, within a second
        private bool CanLeave(ref Voxels world, float3 start){
            for (int d = 0; d < 8; d++){
                math.sincos(d * math.PI / 4f, out float z, out float x);
                BodyWalk walk = new(){ Grounded = true };
                float3 feet = start;
                for (int frame = 0; frame < 60; frame++){
                    feet = walk.Walk(ref world, _registry.CollisionShapes, feet, new float2(x, z) * 6f, true, 1.25f, -25f, 1f / 60f, BodyWorld.Player).Feet;
                    if (math.distance(feet.xz, start.xz) >= 1f) return true;
                }
            }

            return false;
        }

        // The registry's id for a name of the generator tests' own id table: std:Name, then #layers or ~liquid, then @orientation
        private ushort RealId(string name){
            string[] turned = name.Split('@');
            string[] wet = turned[0].Split('~');
            ushort id = _registry.GetIdOrThrow(wet[0]);
            if (turned.Length > 1){
                ushort variant = _registry.VariantOf(id, byte.Parse(turned[1]));
                Assert.AreNotEqual(id, variant, name);
                id = variant;
            }

            if (wet.Length < 2) return id;
            id = _registry.InLiquidOf(id);
            Assert.AreNotEqual(0, id, name);
            return id;
        }

        /// <summary>
        ///     Three by three chunks with real ids, and the open voxels around the clusters of <paramref name="cluster" />
        ///     (the hollow): what is reached from a cluster through air and clusters, up to 16 blocks from it.
        /// </summary>
        private Voxels Generate(int2 middle, out HashSet<int3> hollow, out HashSet<ushort> clusters, string cluster){
            const int n = DensityLayout.ChunkSize, h = DensityLayout.Height;
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            FixtureVoxelIds ids = new();
            WorldGenConfig config = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath)
                .ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent, ids.VariantOf, ids.InLiquidOf, ids.LayersOf);
            config.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref config, graph);
            Voxels world = new(){ Origin = new int3((middle.x - 1) * n, 0, (middle.y - 1) * n), Size = new int3(3 * n, h, 3 * n) };
            world.Ids = new ushort[9 * n * n * h];
            Dictionary<ushort, ushort> real = new(){ [0] = 0 };
            clusters = new HashSet<ushort>();
            List<int3> found = new();
            try{
                for (int cx = 0; cx < 3; cx++)
                for (int cz = 0; cz < 3; cz++){
                    using DensityProbeResult chunk = DensityProbe.Run(graph, config, world.Origin.xz + new int2(cx, cz) * n);
                    for (int x = 0; x < n; x++)
                    for (int z = 0; z < n; z++)
                    for (int y = 0; y < h; y++){
                        ushort id = chunk.Voxels[(x * n + z) * h + y];
                        if (!real.TryGetValue(id, out ushort mapped)){
                            string name = ids.Name(id);
                            mapped = RealId(name);
                            real.Add(id, mapped);
                            if (name.StartsWith(cluster, StringComparison.Ordinal)) clusters.Add(mapped);
                        }

                        world.Ids[((cx * n + x) * 3 * n + cz * n + z) * h + y] = mapped;
                        if (clusters.Contains(mapped)) found.Add(new int3(cx * n + x, y, cz * n + z) + world.Origin);
                    }
                }
            }
            finally{
                config.Dispose();
            }

            Assert.IsNotEmpty(found, "a geode");
            Assert.Greater(clusters.Count, 3, "clusters on floor, walls and ceiling");
            foreach (ushort id in clusters) Assert.AreEqual(1, Boxes(id).Length, "every cluster stops the player");
            int3 seed = found.OrderBy(c => math.csum(math.abs(c.xz - (world.Origin.xz + 3 * n / 2)))).First();
            hollow = new HashSet<int3>{ seed };
            Queue<int3> open = new(hollow);
            while (open.Count > 0){
                int3 at = open.Dequeue();
                for (int f = 0; f < 6; f++){
                    int3 next = at;
                    next[f >> 1] += (f & 1) * 2 - 1;
                    if (math.cmax(math.abs(next - seed)) > 16 || !world.TryGetVoxel(next, out ushort id)) continue;
                    if (id != 0 && !clusters.Contains(id)) continue;
                    if (hollow.Add(next)) open.Enqueue(next);
                }
            }

            return world;
        }
    }
}
