using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Engine.Scripts.Data;
using Engine.Scripts.Render;
using Engine.Scripts.Render.Post;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelConstants;
using static Engine.Scripts.Utils.VoxelRenderConstants;
using Object = UnityEngine.Object;
using RenderBuffer = Engine.Scripts.Render.RenderBuffer;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     GPU round trip of the partition build (<see cref="PointBuilderHandler" />: decompress kernels and
    ///     BuildPoints) over a 3 × 3 chunk neighbourhood of the Standard package's voxels. The points of each layer are
    ///     sorted (the kernel appends them in thread order) and hashed against values recorded with the kernels that
    ///     decompressed the whole chunks.
    /// </summary>
    [Category(TestTiers.Smoke)]
    [Category(TestAreas.Engine)]
    public class PointBuildTests{
        /// <summary>Base voxels (air included) of the package when the values below were recorded.</summary>
        private const int RecordedBaseCount = 63;

        private GameObject _host;
        private DataImporter _importer;

        [OneTimeSetUp]
        public void SetUp(){
            _host = new GameObject("PointBuildTests");
            _host.SetActive(false); // Awake must not run: the test loads the voxels itself
            _importer = _host.AddComponent<DataImporter>();

            VoxelDataPackage[] packages = Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages");
            Assert.IsNotEmpty(packages, "no VoxelDataPackage in Resources/VoxelDataPackages");
            Texture2D texError = Resources.Load<Texture2D>("Artwork/TexError");
            Texture2D texErrorT = Resources.Load<Texture2D>("Artwork/TexErrorT");
            _importer.VoxelRegistry.Initialize(texError, texErrorT, texErrorT);
            foreach (VoxelDataPackage package in packages)
            foreach (Voxel voxel in package.voxel.Where(v => v))
                _importer.VoxelRegistry.Register(package.packagePrefix, voxel);
            _importer.VoxelRegistry.FinalizeRegistry();
        }

        [OneTimeTearDown]
        public void TearDown(){
            _importer.VoxelRegistry.Dispose();
            Object.DestroyImmediate(_host);
        }

        [TestCase(0, 2953, 0, 0, 1102910112564121940UL)] // cave pockets on the world bottom
        // Partition 3 re-recorded: DEC-203 removed seven of the first 63 base voxels, so others fill the set
        // Partition 3 re-recorded: its plants carry the random offset now (same point counts)
        // Partition 3 re-recorded: faces under its water carry the caustics flag (same point counts)
        // Partition 3 re-recorded: snow layer occlusion (no AO from layers and slabs, culling by floor
        // height hides 3 solid faces, inset tops lit from their own cell)
        // Partition 3 re-recorded: inset tops take their AO from the voxels at their own level, counting those that rise half
        // a block above them (same point counts)
        // Partition 3 re-recorded: a liquid's side above a lower liquid surface carries the step flag (same point counts; with
        // the flag masked out the hash was the old one)
        // Partition 3 re-recorded: plants shift by up to 1/6 of a block instead of 1/4, and the reeds shift too (same point
        // counts; with 1/4 and steady reeds the hash was the old one)
        // Partition 3 re-recorded: the loose stones are a model of 23 quads instead of two crossed planes (26 stones in the
        // set, so 26 * 21 foliage points more; their two tiles shift the texture ids after them), and so are the mushrooms
        // (27 of 14 quads, 16 of 30: 772 points more, three tiles)
        // Partition 3 re-recorded: the needle litter lies on grey soil, a bottom texture of its own that shifts the texture ids
        // after it (same point counts)
        // Partition 3 re-recorded: a slab's top shows its tile as a block does, and the two planks have tiles of their own (same point counts; with the
        // old top and the old tiles the old hash came back)
        [TestCase(3, 12167, 1254, 1716, 4027801934972135390UL)] // surface, water and every voxel type (Water alpha 0.6, DEC-119; texture ids: sandstone tops, new gravel/sand/terracotta tiles)
        [TestCase(7, 5737, 0, 0, 16801187266041425973UL)] // floating blocks under the 256-high world's top
        [TestCase(PartitionsPerChunk - 1, 6115, 0, 0, 3237186216782477692UL)] // floating blocks under the world top (y 506 … 511)
        public void BuildPoints_MatchesRecordedPoints(int partitionY, int solid, int transparent, int foliage,
            ulong hash){
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Assets/Engine/Shaders/Urp/ComputeShaders/PointBuilder.compute");
            Assert.IsNotNull(shader, "PointBuilder.compute not found");
            Assert.AreEqual(Marshal.SizeOf<Vertex>(), Marshal.SizeOf<RawPoint>());

            VoxelRegistry registry = _importer.VoxelRegistry;
            ChunkIntervalStore store = new(64, 32, shader);
            PointBuilderHandler handler = new(shader, registry.VoxelRenderDefBuffer, registry.QuadTexPairBuffer,
                registry.QuadBuffer);
            try{
                int[] counts = BuildRecordedPartition(registry, store, handler, partitionY);

                for (int layer = 0; layer < RenderLayerCount; layer++)
                    Assert.Less(counts[layer], MaxPointsPerPartition, $"layer {layer} overflowed");
                // The cut-out points (leaves) land in their own render layer, every other transparent point does not
                Assert.IsFalse(Read(handler.TransparentPointsOut, counts[1]).Any(p => p.Cutout), "cut-out point in the transparent layer");
                Assert.IsTrue(Read(handler.CutoutPointsOut, counts[RenderLayerCutout]).All(p => p.Cutout), "plain point in the cut-out layer");
                // The recorded values count the cut-out points (leaves) with the transparent layer, their mesh layer
                int[] meshCounts = { counts[0], counts[1] + counts[RenderLayerCutout], counts[2] };
                ulong actual = 14695981039346656037UL;
                for (int layer = 0; layer < 3; layer++){
                    actual = Fnv(actual, meshCounts[layer]);
                    foreach (uint word in MeshLayerPoints(handler, counts, layer).SelectMany(p => p.Words()))
                        actual = Fnv(actual, (int)word);
                }

                // One string, so a failure shows every recorded value at once
                Assert.AreEqual($"{solid} {transparent} {foliage} {hash}",
                    $"{meshCounts[0]} {meshCounts[1]} {meshCounts[2]} {actual}",
                    "solid, transparent, foliage points and hash");
            }
            finally{
                handler.Dispose();
                store.Dispose();
            }
        }

        /// <summary>
        ///     The copy into the render buffers groups the solid points by face direction: every page holds exactly the
        ///     directions its mask says (most hold one; a page where a direction's run ends holds two or more), and
        ///     every layer's render pages hold the same points as the build output, only in another order. The leaves' pages
        ///     say in the same way which of their two groups they hold; the other layers' pages carry no mask.
        /// </summary>
        [TestCase(0)] // cave pockets on the world bottom
        [TestCase(3)] // surface, water and every voxel type
        public void CopyPoints_GroupsSolidPagesByFaceDirection_AndKeepsEveryPoint(int partitionY){
            ComputeShader builder = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Assets/Engine/Shaders/Urp/ComputeShaders/PointBuilder.compute");
            ComputeShader copy = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Assets/Engine/Shaders/Urp/ComputeShaders/CopyPoints.compute");
            Assert.IsNotNull(builder, "PointBuilder.compute not found");
            Assert.IsNotNull(copy, "CopyPoints.compute not found");

            VoxelRegistry registry = _importer.VoxelRegistry;
            ChunkIntervalStore store = new(64, 32, builder);
            PointBuilderHandler handler = new(builder, registry.VoxelRenderDefBuffer, registry.QuadTexPairBuffer,
                registry.QuadBuffer);
            Material material = new(Shader.Find("Hidden/InternalErrorShader")){ name = "PointBuildTests" };
            RenderBufferManager[] layers = new RenderBufferManager[RenderLayerCount];
            for (int l = 0; l < RenderLayerCount; l++) layers[l] = new RenderBufferManager(material);
            CopyPointsHandler copier = new(copy, layers[0], layers[1], layers[2], layers[3]);
            try{
                int[] counts = BuildRecordedPartition(registry, store, handler, partitionY);
                ReadOnlySpan<int> faces = handler.SolidFaceCounts;
                Assert.AreEqual(FaceDirectionCount, faces.Length, "the face counts must add up to the solid points");
                int faceSum = 0;
                foreach (int count in faces) faceSum += count;
                Assert.AreEqual(counts[0], faceSum);
                Assert.Greater(counts[0], PointsPerPage * 4, "enough solid points for several pages");

                copier.CopyJob(handler, new int3(RecordedMainChunk.x, partitionY, RecordedMainChunk.y), counts);

                int singlePages = 0, mixedPages = 0;
                for (int l = 0; l < RenderLayerCount; l++){
                    List<RawPoint> copied = new();
                    foreach (RenderBuffer buffer in layers[l].Buffers)
                        for (int page = 0; page < PagesPerBuffer; page++){
                            int pagePoints = (int)buffer.Pages.CountsPerPage[page];
                            if (pagePoints == 0) continue;
                            RawPoint[] points = new RawPoint[pagePoints];
                            buffer.PointBuffer.GetData(points, 0, page * PointsPerPage, pagePoints);
                            copied.AddRange(points);

                            uint mask = buffer.Pages.BoundsPerPage[page].FaceMask;
                            uint held = 0u;
                            if (l != RenderLayerSolid){
                                if (l == RenderLayerCutout)
                                    foreach (RawPoint p in points) held |= 1u << (p.LeafInner ? PointGroupLeafInner : PointGroupLeaf);
                                Assert.AreEqual(held, mask, $"layer {l} page {page}");
                                continue;
                            }

                            foreach (RawPoint p in points) held |= 1u << FaceDirections.Of(registry.QuadArray[p.D & 0xFFFF]);
                            Assert.AreEqual(mask, held, $"solid page {page}: mask 0x{mask:X2}, points 0x{held:X2}");
                            if (math.countbits(held) == 1) singlePages++;
                            else mixedPages++;
                        }

                    RawPoint[] built = Read(OutputOf(handler, l), counts[l]);
                    RawPoint[] sortedCopy = copied.ToArray();
                    Array.Sort(built);
                    Array.Sort(sortedCopy);
                    CollectionAssert.AreEqual(built, sortedCopy, $"layer {l}: the render pages must hold the built points");
                }

                // A direction's run ends inside at most one page, so at most six pages mix directions
                Assert.LessOrEqual(mixedPages, FaceDirectionCount - 1, "mixed solid pages");
                TestContext.WriteLine($"solid pages: {singlePages} with one direction, {mixedPages} mixed; " +
                                      $"faces {string.Join(" ", handler.SolidFaceCounts.ToArray())}");
            }
            finally{
                copier.Dispose();
                foreach (RenderBufferManager layer in layers) layer.Dispose();
                Object.DestroyImmediate(material);
                handler.Dispose();
                store.Dispose();
            }
        }

        /// <summary>The benchmark's repeats run the same build: as many points and the same ones as one build.</summary>
        [Test]
        public void RepeatBuild_LeavesTheSamePoints(){
            VoxelRegistry registry = _importer.VoxelRegistry;
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Engine/Shaders/Urp/ComputeShaders/PointBuilder.compute");
            using ChunkIntervalStore store = new(64, 32, shader);
            using PointBuilderHandler handler = new(shader, registry.VoxelRenderDefBuffer, registry.QuadTexPairBuffer, registry.QuadBuffer);
            int[] counts = BuildRecordedPartition(registry, store, handler, 3).ToArray();
            ulong Points(){
                ulong sum = 0; // the threads write in any order
                foreach (RawPoint p in Read(handler.SolidPointsOut, counts[0])) sum += math.hash(new uint4x2(p.A, p.B, p.C, p.D, p.E, p.F, p.G, 0u));
                return sum;
            }

            Assert.Greater(counts[0], 0);
            ulong once = Points();
            handler.RepeatBuild(3);
            Assert.AreEqual(once, Points());
            int[] counter = new int[1];
            using GraphicsBuffer count = new(GraphicsBuffer.Target.Raw, 1, sizeof(int));
            GraphicsBuffer.CopyCount(handler.SolidPointsOut, count, 0);
            count.GetData(counter);
            Assert.AreEqual(counts[0], counter[0]);
        }

        /// <summary>
        ///     The face rules of the see-through blocks: one face between two cut-out leaf blocks (of any species), none
        ///     towards an opaque block or the same see-through block, both towards a different see-through block (water
        ///     against leaves or glass). Leaf points carry the cut-out flag, the top layer of a liquid the liquid-top flag
        ///     (unless a full opaque block lies on it).
        /// </summary>
        [Test]
        public void BuildPoints_SeeThroughFaceRules(){
            NativeArray<Voxel.VoxelDef> defs = _importer.VoxelRegistry.GetVoxelGenData().VoxelRenderDefs;
            ushort[] leaves = Ids(defs, d => d.AlphaCutout);
            ushort[] liquids = Ids(defs, d => d.Liquid && d.MeshLayer == MeshLayer.Transparent);
            ushort[] glass = Ids(defs, d => d.MeshLayer == MeshLayer.Transparent && !d.AlphaCutout && !d.Liquid);
            ushort[] stone = Ids(defs, d => d.MeshLayer == MeshLayer.Solid && d.HidesNeighbourFaces &&
                                            !d.AlwaysRenderAllFaces);
            Assert.GreaterOrEqual(leaves.Length, 2, "two leaf species");
            Assert.IsNotEmpty(liquids);
            Assert.IsNotEmpty(glass);
            Assert.IsNotEmpty(stone);
            ushort leaf = leaves[0], otherLeaf = leaves[1], water = liquids[0], pane = glass[0], solid = stone[0];

            // One cube block draws six faces
            Assert.AreEqual(6, BuildBlocks((0, 0, 0, leaf)).Length);

            // Leaves: one face per shared side, along every axis and between species
            Assert.AreEqual(11, BuildBlocks((0, 0, 0, leaf), (1, 0, 0, leaf)).Length, "leaves along x");
            Assert.AreEqual(11, BuildBlocks((0, 0, 0, leaf), (0, 1, 0, leaf)).Length, "leaves along y");
            Assert.AreEqual(11, BuildBlocks((0, 0, 0, leaf), (0, 0, 1, leaf)).Length, "leaves along z");
            Assert.AreEqual(11, BuildBlocks((0, 0, 0, leaf), (1, 0, 0, otherLeaf)).Length, "two species");
            RawPoint[] crown = BuildBlocks((0, 0, 0, leaf), (1, 0, 0, leaf), (0, 0, 1, leaf), (1, 0, 1, leaf));
            Assert.AreEqual(4 * 6 - 4, crown.Length, "2 × 2 leaves");
            Assert.IsTrue(crown.All(p => p.Cutout), "leaf points are cut out");

            // An opaque block hides the leaf face; its own face stays (in the solid layer)
            Assert.AreEqual(5, BuildBlocks((0, 0, 0, leaf), (1, 0, 0, solid)).Length, "leaf against stone");

            // The same plain see-through block culls, a different one keeps both faces
            Assert.AreEqual(10, BuildBlocks((0, 0, 0, pane), (1, 0, 0, pane)).Length, "glass against glass");
            Assert.AreEqual(12, BuildBlocks((0, 0, 0, water), (1, 0, 0, pane)).Length, "water against glass");
            RawPoint[] pond = BuildBlocks((0, 0, 0, water), (1, 0, 0, leaf));
            Assert.AreEqual(12, pond.Length, "water against leaves");
            Assert.AreEqual(6, pond.Count(p => p.Cutout), "only the leaf points are cut out");

            // Liquid top: the top layer only, also under leaves, not under a full opaque block
            RawPoint[] column = BuildBlocks((0, 0, 0, water), (0, 1, 0, water));
            Assert.AreEqual(10, column.Length, "water on water");
            float top = column.Max(p => p.Y);
            Assert.IsTrue(column.All(p => p.LiquidTop == (p.Y == top)), "only the upper water block is the top");
            Assert.IsTrue(BuildBlocks((0, 0, 0, water), (0, 1, 0, leaf)).Where(p => !p.Cutout).All(p => p.LiquidTop),
                "water under leaves");
            RawPoint[] covered = BuildBlocks((0, 0, 0, water), (0, 1, 0, solid));
            Assert.AreEqual(5, covered.Length, "water under stone");
            Assert.IsFalse(covered.Any(p => p.LiquidTop), "water under stone");
        }

        /// <summary>
        ///     A liquid's surface lies a little below its block's top, so at a step the upper liquid's side reaches down to the
        ///     lower surface (packed.x bit 30); else the block between them shows as a line. Only the side over the lower
        ///     liquid's surface does, with liquid or rock under the upper block, for a step of one block or more.
        /// </summary>
        [Test]
        public void BuildPoints_LiquidSteps_ReachTheLowerSurface(){
            NativeArray<Voxel.VoxelDef> defs = _importer.VoxelRegistry.GetVoxelGenData().VoxelRenderDefs;
            ushort solid = Ids(defs, d => d.MeshLayer == MeshLayer.Solid && d.HidesNeighbourFaces)[0];
            foreach (ushort liquid in Ids(defs, d => d.Liquid && d.MeshLayer == MeshLayer.Transparent)){
                foreach (ushort under in new[]{ solid, liquid }){
                    RawPoint[] step = BuildBlocks((0, 0, 0, under), (0, 1, 0, liquid), (1, 0, 0, liquid));
                    Assert.AreEqual(1, step.Count(p => p.LiquidStep), $"liquid {liquid} on {under}");
                    Assert.AreEqual(step.Max(p => p.Y), step.Single(p => p.LiquidStep).Y, $"liquid {liquid} on {under}: the upper block's side");
                }

                Assert.AreEqual(1, BuildBlocks((0, 0, 0, liquid), (0, 1, 0, liquid), (0, 2, 0, liquid), (1, 0, 0, liquid)).Count(p => p.LiquidStep),
                    "a step of two blocks: the lower side only");
                Assert.IsFalse(BuildBlocks((0, 0, 0, liquid), (1, 0, 0, liquid)).Any(p => p.LiquidStep), "a level surface");
                Assert.IsFalse(BuildBlocks((0, 0, 0, solid), (0, 1, 0, liquid), (1, 0, 0, solid)).Any(p => p.LiquidStep), "over rock");
            }
        }

        /// <summary>
        ///     Each see-through point lands in the render layer that draws it: a leaf's points in the cut-out layer, all
        ///     with the cut-out flag; water's and glass's in the transparent layer, none with it; nothing in the solid
        ///     and foliage layers.
        /// </summary>
        [Test]
        public void BuildPoints_RoutesCutoutPointsToTheirOwnLayer(){
            NativeArray<Voxel.VoxelDef> defs = _importer.VoxelRegistry.GetVoxelGenData().VoxelRenderDefs;
            ushort leaf = Ids(defs, d => d.AlphaCutout)[0];
            ushort water = Ids(defs, d => d.Liquid && d.MeshLayer == MeshLayer.Transparent)[0];
            ushort pane = Ids(defs, d => d.MeshLayer == MeshLayer.Transparent && !d.AlphaCutout && !d.Liquid)[0];

            // Apart, so no face is shared: 6 points each
            RawPoint[][] layers = BuildRenderLayers(_importer.VoxelRegistry, Array.Empty<(int, int, int, ushort)>(),
                (0, 0, 0, leaf), (3, 0, 0, water), (6, 0, 0, pane));

            Assert.AreEqual(6, layers[RenderLayerCutout].Length, "leaf points in the cut-out layer");
            Assert.IsTrue(layers[RenderLayerCutout].All(p => p.Cutout), "cut-out layer points carry the flag");
            Assert.AreEqual(12, layers[(int)MeshLayer.Transparent].Length, "water and glass points in the transparent layer");
            Assert.IsFalse(layers[(int)MeshLayer.Transparent].Any(p => p.Cutout), "no cut-out point in the transparent layer");
            Assert.IsEmpty(layers[(int)MeshLayer.Solid], "solid layer");
            Assert.IsEmpty(layers[(int)MeshLayer.Foliage], "foliage layer");
        }

        /// <summary>
        ///     The camera's liquid-top test (<see cref="VoxelPostProcessHandler.IsLiquidTop" />, which lowers the
        ///     underwater fog's surface) agrees with the drawn surface (PointBuilder.compute, is_liquid_top): water under
        ///     a slab or another partial solid shape is a liquid top, water under a full solid block is not.
        /// </summary>
        [Test]
        public void LiquidTop_CameraMatchesDrawnSurface(){
            VoxelRegistry registry = _importer.VoxelRegistry;
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs.GetSubArray(0, registry.BaseCount);
            ushort water = Ids(defs, d => d.Liquid && d.MeshLayer == MeshLayer.Transparent)[0];
            ushort[] partial = Ids(defs, d => d.MeshLayer == MeshLayer.Solid && !d.HidesNeighbourFaces);
            ushort[] full = Ids(defs, d => d.MeshLayer == MeshLayer.Solid && d.HidesNeighbourFaces);
            ushort[] seeThrough = Ids(defs, d => d.MeshLayer == MeshLayer.Transparent && !d.Liquid);
            Assert.IsNotEmpty(partial, "a partial solid shape (slab)");
            Assert.IsNotEmpty(full);
            Assert.IsNotEmpty(seeThrough);

            Assert.IsTrue(VoxelPostProcessHandler.IsLiquidTop(registry, water, 0), "water under air");
            Assert.IsFalse(VoxelPostProcessHandler.IsLiquidTop(registry, water, water), "water under water");
            Assert.IsFalse(VoxelPostProcessHandler.IsLiquidTop(registry, full[0], 0), "stone is no liquid");

            foreach (ushort above in new[]{ (ushort)0, partial[0], full[0], seeThrough[0] }){
                bool drawn = BuildBlocks((0, 0, 0, water), (0, 1, 0, above)).Any(p => p.LiquidTop);
                Assert.AreEqual(drawn, VoxelPostProcessHandler.IsLiquidTop(registry, water, above),
                    $"water under voxel {above} ({defs[above].MeshLayer})");
            }

            foreach (ushort above in partial)
                Assert.IsTrue(VoxelPostProcessHandler.IsLiquidTop(registry, water, above),
                    $"water under the partial solid voxel {above}");
            foreach (ushort above in full)
                Assert.IsFalse(VoxelPostProcessHandler.IsLiquidTop(registry, water, above),
                    $"water under the full solid voxel {above}");
        }

        /// <summary>
        ///     An in-liquid variant is drawn inside the liquid it stands in: its cell draws exactly the liquid's faces
        ///     (none towards the liquid, the surface when it is the top cell) and its own quads in the foliage layer at
        ///     full height; the dry form draws the plant alone. The variant's light passes like the liquid's, the camera
        ///     sees the liquid, placing picks the in-liquid form, breaking leaves the liquid, and the generator writes
        ///     a water plant in its in-liquid form.
        /// </summary>
        [Test]
        public void InLiquidVariants_CountAsTheirLiquid(){
            VoxelRegistry registry = _importer.VoxelRegistry;
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            ushort[] plants = Ids(defs, d => d.InLiquid != 0);
            Assert.IsNotEmpty(plants, "an in-liquid variant");
            ushort plant = plants[0], water = defs[plant].InLiquid, dry = registry.DryOf(plant);
            ushort stone = Ids(defs, d => d.MeshLayer == MeshLayer.Solid && d.HidesNeighbourFaces &&
                                          !d.AlwaysRenderAllFaces)[0];
            Assert.IsTrue(defs[water].Liquid, "the plant stands in a liquid");
            Assert.AreNotEqual(plant, dry, "the dry form is its own id");
            Assert.AreEqual(0, defs[dry].InLiquid, "the dry form stands in nothing");
            Assert.Greater(defs[plant].Always.y, 0u, "the plant has always-drawn quads");
            const int foliage = (int)MeshLayer.Foliage, solid = (int)MeshLayer.Solid;

            // Faces: the plant inside water, on top of water and alone draws what water draws there
            (int, int, int, ushort)[][] scenes = {
                new[]{ (0, 0, 0, water), (0, 1, 0, plant), (0, 2, 0, water), (1, 1, 0, water) },
                new[]{ (0, 0, 0, water), (0, 1, 0, plant) },
                new[]{ (0, 0, 0, plant) },
                new[]{ (0, 0, 0, plant), (0, 1, 0, plant), (1, 0, 0, plant) }
            };
            foreach ((int, int, int, ushort)[] scene in scenes){
                (int, int, int, ushort)[] flooded = scene.Select(b => (b.Item1, b.Item2, b.Item3, water)).ToArray();
                string name = string.Join(" ", scene.Select(b => b.Item4 == plant ? "P" : "W"));
                CollectionAssert.AreEqual(BuildBlocks(flooded).OrderBy(p => p).ToArray(),
                    BuildBlocks(scene).OrderBy(p => p).ToArray(), $"liquid points of {name}");
                RawPoint[] leaves = BuildBlocks(foliage, scene);
                Assert.AreEqual(scene.Count(b => b.Item4 == plant) * (int)defs[plant].Always.y, leaves.Length,
                    $"plant quads of {name}");
                Assert.IsFalse(leaves.Any(p => p.LiquidTop), $"the plant quads keep their height in {name}");
            }

            // The dry form draws the plant alone
            Assert.IsEmpty(BuildBlocks((0, 0, 0, dry)), "no liquid around the dry form");
            Assert.AreEqual((int)defs[dry].Always.y, BuildBlocks(foliage, (0, 0, 0, dry)).Length, "dry plant quads");

            // A neighbour sees the plant as water: stone keeps its face, water hides its face towards the plant
            Assert.AreEqual(BuildBlocks(solid, (0, 0, 0, stone), (1, 0, 0, water)).Length,
                BuildBlocks(solid, (0, 0, 0, stone), (1, 0, 0, plant)).Length, "stone next to the plant");

            // Light and camera
            Assert.AreEqual(defs[water].LightAttenuation, defs[plant].LightAttenuation, "light passes like water");
            Assert.AreEqual(registry.BaseOf(water), VoxelPostProcessHandler.AsLiquid(registry, plant), "camera");
            Assert.IsFalse(VoxelPostProcessHandler.IsLiquidTop(registry, registry.BaseOf(water),
                VoxelPostProcessHandler.AsLiquid(registry, plant)), "water under a plant is no surface");

            // Placing, breaking, generating
            Assert.AreEqual(plant, VoxelPlacement.InCell(registry, dry, water), "plant into water");
            Assert.AreEqual(plant, VoxelPlacement.InCell(registry, dry, plants[^1]), "plant into a plant in water");
            Assert.AreEqual(0, VoxelPlacement.InCell(registry, dry, 0), "a water plant never into air");
            Assert.AreEqual(0, VoxelPlacement.InCell(registry, dry, stone), "a water plant never into stone");
            Assert.AreEqual(stone, VoxelPlacement.InCell(registry, stone, water), "stone replaces water");
            Assert.AreEqual(stone, VoxelPlacement.InCell(registry, stone, 0), "stone into air");
            Assert.AreEqual(water, VoxelPlacement.AfterBreak(registry, plant), "breaking leaves the water");
            Assert.AreEqual(0, VoxelPlacement.AfterBreak(registry, stone), "breaking stone leaves air");
            Assert.AreEqual(plant, registry.PlacedForm(dry), "the generator writes the in-liquid form");
            Assert.AreEqual(stone, registry.PlacedForm(stone), "other voxels stay as they are");
        }

        /// <summary>
        ///     The caustics flag: a face whose front voxel is water (or a sea plant standing in it) and the quads of a
        ///     sea plant carry it; faces towards air, faces under lava (it glows and stops light), the water's own faces
        ///     and a dry plant do not. The flag leaves the texture index intact.
        /// </summary>
        [Test]
        public void BuildPoints_CausticsUnderWater(){
            VoxelRegistry registry = _importer.VoxelRegistry;
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            ushort water = registry.GetIdOrThrow("std:Water");
            ushort lava = registry.GetIdOrThrow("std:Lava");
            ushort stone = Ids(defs, d => d.MeshLayer == MeshLayer.Solid && d.HidesNeighbourFaces &&
                                          !d.AlwaysRenderAllFaces)[0];
            ushort plant = Ids(defs, d => d.InLiquid != 0)[0];
            ushort dry = registry.DryOf(plant);
            const int solid = (int)MeshLayer.Solid, foliage = (int)MeshLayer.Foliage;

            RawPoint[] alone = BuildBlocks(solid, (0, 0, 0, stone));
            Assert.AreEqual(6, alone.Length);
            Assert.IsFalse(alone.Any(p => p.Caustics), "stone in air");

            RawPoint[] floor = BuildBlocks(solid, (0, 0, 0, stone), (0, 1, 0, water));
            Assert.AreEqual(1, floor.Count(p => p.Caustics), "the top face under water");
            Assert.IsTrue(floor.Where(p => p.Caustics).All(p => p.Y == floor.Max(q => q.Y)), "only the top face");
            Assert.AreEqual(1, BuildBlocks(solid, (0, 0, 0, stone), (1, 0, 0, water)).Count(p => p.Caustics), "wall");
            Assert.AreEqual(1, BuildBlocks(solid, (0, 0, 0, stone), (0, 1, 0, plant)).Count(p => p.Caustics),
                "under a sea plant (it stands in water)");
            Assert.IsFalse(BuildBlocks(solid, (0, 0, 0, stone), (0, 1, 0, lava)).Any(p => p.Caustics), "under lava");

            Assert.IsFalse(BuildBlocks((0, 0, 0, water), (0, 1, 0, water), (1, 0, 0, stone)).Any(p => p.Caustics),
                "the water's own faces");

            RawPoint[] wet = BuildBlocks(foliage, (0, 0, 0, plant));
            Assert.IsNotEmpty(wet);
            Assert.IsTrue(wet.All(p => p.Caustics), "a sea plant's quads");
            Assert.IsFalse(BuildBlocks(foliage, (0, 0, 0, dry)).Any(p => p.Caustics), "a dry plant's quads");

            // The flag leaves the quad and texture index as they were: the top face in air has the same word
            RawPoint top = floor.Single(p => p.Caustics);
            Assert.IsTrue(alone.Any(p => p.D == (top.D & 0x7FFFFFFFu)), "quad and texture index kept");
        }

        /// <summary>
        ///     The voxels with in-liquid variants: the seagrass stages, kelp, the living coral plants (standing, fan and
        ///     wall fan), the sea pickles, tube sponge and tube worm, all in water and only there, and the slabs of the geothermal spring pools (Travertine,
        ///     MatYellow, MatOrange, SpringFloor) and the two parts of the tall reeds, in water or dry; dead coral and every other voxel have none. Every
        ///     dry id of them (base and turned) has one in-liquid variant, appended after all turned variants, with
        ///     the dry id's base and orientation, and the two forms map to each other. It draws the dry quads and is
        ///     targeted like the dry form; only the lower part of the tall reeds has a model of its own for the water.
        /// </summary>
        [Test]
        public void InLiquidVariants_AreTheSeaPlantsTheSpringSlabsAndTheTallReeds(){
            VoxelRegistry registry = _importer.VoxelRegistry;
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            Regex seaPlant = new("^std:(Seagrass|Kelp|CoralBranch|CoralFan|CoralWallFan|SeaPickle|TubeSponge|TubeWorm)(?!Dead)");
            Regex wetOrDry = new("^std:((Travertine|MatYellow|MatOrange|SpringFloor)Slab|ReedsTall|ReedsTallTop)$");
            ushort water = registry.GetIdOrThrow("std:Water");
            List<string> flagged = new(), expected = new();
            int variants = 0;
            for (ushort id = 1; id < registry.BaseCount; id++){
                Assert.IsTrue(registry.TryGetName(id, out FixedString32Bytes name));
                Assert.IsTrue(registry.TryGet(id, out Voxel so));
                bool either = wetOrDry.IsMatch(name.ToString());
                if (seaPlant.IsMatch(name.ToString()) || either) expected.Add(name.ToString());
                if (!so.inLiquid) continue;
                flagged.Add(name.ToString());
                Assert.AreEqual(!either, so.onlyInLiquid, either ? $"{name} stands in water or dry" : $"{name} lives only in water");
                variants += VoxelOrientation.Count(so.facing, so.topBottom);
            }

            CollectionAssert.AreEquivalent(expected, flagged);
            Assert.AreEqual(27, flagged.Count, "4 seagrass, 2 kelp, 9 living coral plants, 4 sea pickles, 1 tube sponge, 1 tube worm, 4 spring slabs, 2 tall reeds");

            ushort[] inLiquid = Ids(defs, d => d.InLiquid != 0);
            Assert.AreEqual(variants, inLiquid.Length, "one in-liquid variant per dry id");
            // The in-liquid variants are one block of ids after the turned ones; only the height variants follow them, then the ids
            // kept free for voxels of saved worlds.
            int firstInLiquid = inLiquid.Min(), endInLiquid = firstInLiquid + inLiquid.Length;
            Assert.AreEqual(endInLiquid - 1, inLiquid.Max(), "the in-liquid variants are consecutive ids");
            Assert.AreEqual(registry.FirstUnknown + VoxelRegistry.UnknownIds, defs.Length);
            for (ushort id = (ushort)endInLiquid; id < registry.FirstUnknown; id++)
                Assert.Greater(registry.LayersOf(id), 1, $"id {id} after the in-liquid variants is a height variant");
            for (ushort id = 1; id < defs.Length; id++){
                ushort dry = registry.DryOf(id);
                if (id < firstInLiquid || id >= endInLiquid){
                    Assert.AreEqual(id, dry, $"dry id {id}");
                    Assert.AreEqual(0, defs[id].InLiquid, $"dry id {id}");
                    ushort wet = registry.InLiquidOf(id);
                    if (wet != 0) Assert.AreEqual(id, registry.DryOf(wet), $"dry id {id} and its in-liquid form");
                    continue;
                }

                Assert.AreEqual(water, defs[id].InLiquid, $"in-liquid id {id} stands in water");
                Assert.Less(dry, firstInLiquid, $"in-liquid id {id}");
                Assert.AreEqual(id, registry.InLiquidOf(dry), $"in-liquid id {id}");
                Assert.AreEqual(id, registry.InLiquidOf(id), $"in-liquid id {id} is its own in-liquid form");
                Assert.AreEqual(registry.BaseOf(dry), registry.BaseOf(id), $"in-liquid id {id}");
                Assert.AreEqual(registry.OrientationOf(dry), registry.OrientationOf(id), $"in-liquid id {id}");
                Assert.IsTrue(registry.TryGet(id, out Voxel wetSo));
                Assert.AreEqual(wetSo.name == "ReedsTall", (bool)wetSo.inLiquidModel, $"{wetSo.name}: a model of its own for the water");
                if (wetSo.inLiquidModel) Assert.AreNotEqual(defs[dry].Always, defs[id].Always, $"in-liquid id {id} draws quads of its own");
                else{
                    // Everything but the id, the liquid and the light is the dry form's
                    Voxel.VoxelDef like = defs[id];
                    like.Id = defs[dry].Id;
                    like.InLiquid = defs[dry].InLiquid;
                    like.LightAttenuation = defs[dry].LightAttenuation;
                    like.SkyFallRate = defs[dry].SkyFallRate;
                    Assert.AreEqual(defs[dry], like, $"in-liquid id {id} draws like the dry form");
                    VoxelTarget wetTarget = registry.TargetOf(id), dryTarget = registry.TargetOf(dry);
                    Assert.AreEqual((dryTarget.Min, dryTarget.Max, dryTarget.BoxCount), (wetTarget.Min, wetTarget.Max, wetTarget.BoxCount), $"in-liquid id {id} is targeted like the dry form");
                }

                Assert.GreaterOrEqual(defs[id].LightAttenuation, defs[water].LightAttenuation, $"in-liquid id {id}");
            }

            TestContext.WriteLine($"voxel ids: {defs.Length} ({registry.BaseCount} bases, {inLiquid.Length} in-liquid " +
                                  $"variants); headroom {ushort.MaxValue + 1 - defs.Length} ids");
        }

        /// <summary>
        ///     A plant that goes on above its liquid: the block of its stem that breaks the surface has the light of the dry
        ///     part above and no caustics, so no band shows between the surface and the block's top. The blocks below it, and a
        ///     plant that ends in its liquid, stay lit under water.
        /// </summary>
        [Test]
        public void BuildPoints_PlantsThatBreakTheSurface_TakeTheLightAbove(){
            VoxelRegistry registry = _importer.VoxelRegistry;
            ushort stem = registry.InLiquidOf(registry.GetIdOrThrow("std:ReedsTall")), top = registry.GetIdOrThrow("std:ReedsTallTop");
            (int, int, int, ushort)[] light ={ (0, 0, 0, 0xB000), (0, 1, 0, 0xD000) };

            RawPoint[] reed = BuildBlocks(registry, (int)MeshLayer.Foliage, light, (0, 0, 0, stem), (0, 1, 0, stem), (0, 2, 0, top));
            float bed = reed.Min(p => p.Y);
            Assert.AreEqual(3, reed.Select(p => p.Y).Distinct().Count(), "three parts");
            foreach (RawPoint p in reed){
                bool under = p.Y == bed;
                Assert.AreEqual(under, p.Caustics, $"caustics {p.Y - bed} above the bed");
                Assert.AreEqual(under ? 0xBBBBu : 0xFFFFu, p.E & 0xFFFF, $"sky light {p.Y - bed} above the bed");
            }

            foreach (RawPoint p in BuildBlocks(registry, (int)MeshLayer.Foliage, light, (0, 0, 0, stem), (0, 1, 0, stem))){
                Assert.IsTrue(p.Caustics, "a plant that ends in its liquid");
                Assert.AreEqual(p.Y == bed ? 0xBBBBu : 0xDDDDu, p.E & 0xFFFF, "its own light");
            }
        }

        /// <summary>
        ///     Two voxels that only share the quarter turn per column are not one plant: a living branch coral in the top cell of
        ///     the water keeps its own light and its caustics below a column's tip or a plant that lies on the water.
        /// </summary>
        [TestCase("PointedDripstoneTip")]
        [TestCase("PointedBasaltTip")]
        [TestCase("IcicleTip")]
        [TestCase("LilyPad")]
        public void BuildPoints_ACoralUnderAnotherTurnedVoxel_KeepsItsWaterLight(string above){
            VoxelRegistry registry = _importer.VoxelRegistry;
            ushort coral = registry.InLiquidOf(registry.GetIdOrThrow("std:CoralBranchPink")), over = registry.GetIdOrThrow("std:" + above);
            Voxel.VoxelDef[] defs = registry.GetVoxelGenData().VoxelRenderDefs.ToArray();
            foreach (ushort id in new[]{ coral, over }){
                Assert.IsTrue(defs[id].RandomRotation, $"{id} turns per column");
                Assert.AreEqual(VoxelRandomOffset.None, defs[id].RandomOffset, $"{id} has no offset");
            }

            RawPoint[] points = BuildBlocks(registry, (int)MeshLayer.Foliage, new (int, int, int, ushort)[]{ (0, 0, 0, 0xB000), (0, 1, 0, 0xD000) },
                (0, 0, 0, coral), (0, 1, 0, over));
            float bed = points.Min(p => p.Y);
            Assert.AreEqual(60, points.Count(p => p.Y == bed), "the coral");
            Assert.Greater(points.Count(p => p.Y > bed), 0, above);
            foreach (RawPoint p in points){
                Assert.AreEqual(p.Y == bed, p.Caustics, $"caustics {p.Y - bed} above the bed");
                Assert.AreEqual(p.Y == bed ? 0xBBBBu : 0xDDDDu, p.E & 0xFFFF, $"sky light {p.Y - bed} above the bed");
            }
        }

        /// <summary>
        ///     The GPU render definition of every id carries its base voxel (PointBuilder.compute compares base voxels,
        ///     so turned variants of one see-through block or liquid count as the same block).
        /// </summary>
        [Test]
        public void GpuVoxelDefs_CarryTheBaseVoxel(){
            VoxelRegistry registry = _importer.VoxelRegistry;
            GraphicsBuffer buffer = registry.VoxelRenderDefBuffer;
            Assert.AreEqual(120, buffer.stride, "GPUVoxelDef stride");
            const int words = 30, baseIdWord = 25;
            uint[] data = new uint[buffer.count * words];
            buffer.GetData(data);
            Assert.Greater(buffer.count, registry.BaseCount, "the package has turned variants");
            for (int id = 0; id < buffer.count; id++)
                Assert.AreEqual((uint)registry.BaseOf((ushort)id), data[id * words + baseIdWord], $"voxel {id}");
        }

        /// <summary>
        ///     The always-drawn quads of a random-offset plant shift sideways by up to <see cref="PlantOffsetMax" />
        ///     along x and z, and with <see cref="VoxelRandomOffset.SidewaysAndDown" /> down by up to
        ///     <see cref="PlantOffsetDownMax" />: the same for every block of one column, different between columns. A
        ///     voxel without an offset stays on the block grid.
        /// </summary>
        [TestCase(VoxelRandomOffset.Sideways)]
        [TestCase(VoxelRandomOffset.SidewaysAndDown)]
        public void BuildPoints_RandomOffsetShiftsPlants(VoxelRandomOffset mode){
            NativeArray<Voxel.VoxelDef> defs = _importer.VoxelRegistry.GetVoxelGenData().VoxelRenderDefs;
            ushort[] plants = Ids(defs, d => d.RandomOffset == mode);
            ushort[] steady = Ids(defs, d => d.RandomOffset == VoxelRandomOffset.None &&
                                             d.MeshLayer == MeshLayer.Foliage && d.Always.y > 0);
            Assert.IsNotEmpty(plants, $"a voxel with the offset {mode}");
            Assert.IsNotEmpty(steady, "an always-drawn foliage voxel without one");
            ushort plant = plants[0];
            Assert.Greater(defs[plant].Always.y, 0u, "the plant has always-drawn quads");
            bool down = mode == VoxelRandomOffset.SidewaysAndDown;

            // An 8 × 8 field, and a second plant block on top of column (0, 0)
            List<(int, int, int, ushort)> field = new(){ (0, 1, 0, plant) };
            for (int x = 0; x < 8; x++)
            for (int z = 0; z < 8; z++)
                field.Add((x, 0, z, plant));
            RawPoint[] points = BuildBlocks((int)defs[plant].MeshLayer, field.ToArray());
            Assert.AreEqual(65 * (int)defs[plant].Always.y, points.Length, "always-drawn quads of every plant block");

            HashSet<int2> shifts = new();
            HashSet<int> drops = new();
            foreach (IGrouping<int2, RawPoint> column in points.GroupBy(p => new int2(Round(p.X), Round(p.Z)))){
                RawPoint first = column.First();
                float dx = first.X - column.Key.x, dz = first.Z - column.Key.y;
                // The block's own y is the next integer at or above the point's y (the drop is under one block)
                float dy = first.Y - math.ceil(first.Y);
                Assert.LessOrEqual(math.abs(dx), PlantOffsetMax + 1e-4f, $"x shift of column {column.Key}");
                Assert.LessOrEqual(math.abs(dz), PlantOffsetMax + 1e-4f, $"z shift of column {column.Key}");
                Assert.IsTrue(column.All(p => p.X == first.X && p.Z == first.Z), $"one shift in column {column.Key}");
                Assert.IsTrue(column.All(p => math.abs(p.Y - math.ceil(p.Y) - dy) < 1e-4f),
                    $"one drop in column {column.Key}");
                if (down) Assert.LessOrEqual(-dy, PlantOffsetDownMax + 1e-4f, $"drop of column {column.Key}");
                else Assert.AreEqual(0f, dy, $"no drop in column {column.Key}");
                shifts.Add(new int2(Round(dx * 1000f), Round(dz * 1000f)));
                drops.Add(Round(dy * 1000f));
            }

            Assert.AreEqual(64, points.Select(p => new int2(Round(p.X), Round(p.Z))).Distinct().Count(), "64 columns");
            Assert.Greater(shifts.Count, 32, "the columns' shifts differ");
            if (down) Assert.Greater(drops.Count, 8, "the columns' drops differ");

            ushort other = steady[0];
            RawPoint[] still = BuildBlocks((int)defs[other].MeshLayer, (0, 0, 0, other), (3, 0, 5, other));
            Assert.IsNotEmpty(still);
            Assert.IsTrue(still.All(p => p.X == math.round(p.X) && p.Y == math.round(p.Y) && p.Z == math.round(p.Z)),
                "a voxel without an offset stays on the grid");
        }

        /// <summary>
        ///     A model's per-quad flags reach the points: the glowing, light-emitting quad glows, has its block light
        ///     raised and skips ambient occlusion; the plain quad of the same voxel next to a stone gets neither glow nor
        ///     light, but its occlusion.
        /// </summary>
        [Test]
        public void BuildPoints_QuadFlagsSetGlowLightAndAo(){
            RegistryTestFixtures fixtures = new();
            try{
                VoxelDataPackage package = fixtures.CreatePackage(RegistryTestFixtures.Prefix);
                Texture2D tex = fixtures.CreateTexture("Tex", new Color32(10, 20, 30, 255));
                Voxel lamp = fixtures.CreateVoxel("Lamp", package, fixtures.CreateModel("Lamp",
                    "{\"elements\": [{\"from\": [6,0,6], \"to\": [10,6,10], \"faces\": {" +
                    "\"up\": {\"glow\": 200, \"light_emission\": 9, \"ao\": false}, \"south\": {}}}]}"),
                    tex, MeshLayer.Foliage, false);
                Voxel stone = fixtures.CreateVoxel("Stone", package,
                    fixtures.CreateCubeModel("Cube", "up", "down", "south", "north", "west", "east"), tex);
                using VoxelRegistry registry = fixtures.CreateVoxelRegistry(lamp, stone);
                ushort lampId = registry.GetIdOrThrow("std:Lamp"), stoneId = registry.GetIdOrThrow("std:Stone");

                // The stone sits above the cell in front of the south face, where both quads look for occlusion
                RawPoint[] points = BuildBlocks(registry, (int)MeshLayer.Foliage, (0, 0, 0, lampId), (0, 1, 1, stoneId));
                Assert.AreEqual(2, points.Length);
                RawPoint top = points.Single(p => registry.QuadArray[p.D & 0xFFFF].normal.y > 0.5f);
                RawPoint side = points.Single(p => registry.QuadArray[p.D & 0xFFFF].normal.z > 0.5f);

                Assert.AreEqual(200u, top.F >> 24, "the quad's glow");
                Assert.AreEqual(0u, side.F >> 24, "a plain quad of a voxel without glow");
                Assert.AreEqual(0x9999u, top.E >> 16, "red corners raised to the quad's light");
                Assert.AreEqual(0x99999999u, top.G, "green and blue corners raised");
                Assert.AreEqual(0u, side.E >> 16, "no block light on the plain quad");
                Assert.AreEqual(0u, top.F & 0xFF, "no ambient occlusion on the flagged quad");
                Assert.AreNotEqual(0u, side.F & 0xFF, "the plain quad is occluded by the stone");
            }
            finally{
                fixtures.DestroyAll();
            }
        }

        /// <summary>
        ///     A random-rotation voxel draws one of its four quarter-turned quad sets, picked per column: the same for
        ///     every block of a column, different between columns.
        /// </summary>
        [Test]
        public void BuildPoints_RandomRotationTurnsPerColumn(){
            RegistryTestFixtures fixtures = new();
            try{
                VoxelDataPackage package = fixtures.CreatePackage(RegistryTestFixtures.Prefix);
                Texture2D tex = fixtures.CreateTexture("Tex", new Color32(10, 20, 30, 255));
                Voxel pickle = fixtures.CreateVoxel("Pickle", package, fixtures.CreateModel("Pickle",
                    "{\"random_rotation\": true, \"elements\": [{\"from\": [2,0,3], \"to\": [6,6,7], " +
                    "\"faces\": {\"up\": {}}}]}"), tex, MeshLayer.Foliage, false);
                using VoxelRegistry registry = fixtures.CreateVoxelRegistry(pickle);
                ushort id = registry.GetIdOrThrow("std:Pickle");
                Voxel.VoxelDef def = registry.GetVoxelGenData().GetRenderDef(id);
                Assert.AreEqual(1u, def.Always.y);
                HashSet<uint> turns = new();
                for (int k = 0; k < 4; k++) turns.Add(registry.QuadTexPairs[(int)def.Always.x + k] & 0xFFFF);
                Assert.AreEqual(4, turns.Count, "four distinct turned quads");

                List<(int, int, int, ushort)> field = new(){ (0, 1, 0, id) };
                for (int x = 0; x < 8; x++)
                for (int z = 0; z < 8; z++)
                    field.Add((x, 0, z, id));
                RawPoint[] points = BuildBlocks(registry, (int)MeshLayer.Foliage, field.ToArray());
                Assert.AreEqual(65, points.Length);

                HashSet<uint> seen = new();
                foreach (IGrouping<int2, RawPoint> column in points.GroupBy(p => new int2(Round(p.X), Round(p.Z)))){
                    uint quad = column.First().D & 0xFFFF;
                    Assert.IsTrue(turns.Contains(quad), $"column {column.Key} draws one of the turned sets");
                    Assert.IsTrue(column.All(p => (p.D & 0xFFFF) == quad), $"one turn in column {column.Key}");
                    Assert.IsTrue(column.All(p => p.X == math.round(p.X) && p.Z == math.round(p.Z)), "no offset");
                    seen.Add(quad);
                }

                Assert.AreEqual(4, seen.Count, "64 columns show all four turns");
            }
            finally{
                fixtures.DestroyAll();
            }
        }

        /// <summary>
        ///     Faces among full blocks keep the classic occlusion: random clusters of stone, every face's eight neighbour
        ///     bits (packed.z bits 0-7) set exactly for the filled cells around the cell in front.
        /// </summary>
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void BuildPoints_FullBlocks_KeepTheClassicOcclusion(int seed){
            VoxelRegistry registry = _importer.VoxelRegistry;
            ushort stone = registry.GetIdOrThrow("std:Stone");
            System.Random random = new(seed);
            HashSet<int3> filled = new();
            for (int x = 0; x < 6; x++)
            for (int y = 0; y < 6; y++)
            for (int z = 0; z < 6; z++)
                if (random.NextDouble() < 0.5)
                    filled.Add(new int3(x, y, z));
            RawPoint[] points = BuildBlocks(registry, (int)MeshLayer.Solid,
                filled.Select(c => (c.x, c.y, c.z, stone)).ToArray());
            Assert.Greater(points.Length, 100);

            // Points sit at their cell; the lowest filled cell on each axis has an outward face there
            int3 shift = new((int)points.Min(p => p.X), (int)points.Min(p => p.Y), (int)points.Min(p => p.Z));
            shift -= new int3(filled.Min(c => c.x), filled.Min(c => c.y), filled.Min(c => c.z));
            int S(int3 c) => filled.Contains(c) ? 1 : 0;

            int occluded = 0;
            foreach (RawPoint p in points){
                QuadDef quad = registry.QuadArray[p.D & 0xFFFF];
                int3 front = new int3((int)p.X, (int)p.Y, (int)p.Z) - shift + (int3)quad.normal;
                int3 up = (int3)quad.up, right = (int3)quad.right;
                uint expected = (uint)(S(front + up) | S(front + up + right) << 1 | S(front + right) << 2 |
                                       S(front + right - up) << 3 | S(front - up) << 4 | S(front - up - right) << 5 |
                                       S(front - right) << 6 | S(front + up - right) << 7);
                Assert.AreEqual(expected.ToString("X2"), (p.F & 0xFF).ToString("X2"), $"face at {p.X} {p.Y} {p.Z} normal {quad.normal}");
                if (expected != 0u) occluded++;
            }
            Assert.Greater(occluded, 10, "the clusters occlude some corners");
        }

        /// <summary>
        ///     The snow layer fixes: a snow layer casts no ambient occlusion on the ground beside it (a full stone
        ///     does); its inset top takes its occlusion from the blocks at its own level and its smooth light from the cells
        ///     around its own (a torch-lit cell beside it lights the near corners only); between layers and on the ground
        ///     under them the hidden faces are not built.
        /// </summary>
        [Test]
        public void BuildPoints_SnowLayers_OcclusionLightAndHiddenFaces(){
            VoxelRegistry registry = _importer.VoxelRegistry;
            ushort snow = registry.GetIdOrThrow("std:SnowLayer"), stone = registry.GetIdOrThrow("std:Stone");
            ushort snow3 = registry.WithLayers(snow, 3);
            Assert.AreNotEqual(0, snow3);
            const int solid = (int)MeshLayer.Solid;
            bool Up(RawPoint p) => registry.QuadArray[p.D & 0xFFFF].normal.y > 0.5f;
            bool West(RawPoint p) => registry.QuadArray[p.D & 0xFFFF].normal.x < -0.5f;

            // B1: the ground's top beside a snow layer stays unoccluded; a stone there occludes it
            RawPoint ground = BuildBlocks(registry, solid, (0, 0, 0, stone), (1, 0, 0, stone), (1, 1, 0, snow))
                .Where(Up).OrderBy(p => p.Y).First();
            Assert.AreEqual(0u, ground.F & 0xFF, "a snow layer casts no ambient occlusion");
            ground = BuildBlocks(registry, solid, (0, 0, 0, stone), (1, 0, 0, stone), (1, 1, 0, stone)).Where(Up).OrderBy(p => p.Y).First();
            Assert.AreNotEqual(0u, ground.F & 0xFF, "a stone does");

            // B3: a neighbour at the layer's level occludes its top if it rises at least half a block above it; a block one
            // level higher does not (the neighbour's own top lies at the same y or higher, east of the layer's)
            uint TopMask(int layers, int x, int y, ushort beside) =>
                BuildBlocks(registry, solid, (0, -1, 0, stone), (0, 0, 0, registry.WithLayers(snow, layers)), (x, y, 0, beside))
                    .Where(Up).OrderBy(p => p.Y).ThenBy(p => p.X).First().F & 0xFF;
            Assert.AreNotEqual(0u, TopMask(1, 1, 0, stone), "a wall beside one layer (14 texels above)");
            Assert.AreNotEqual(0u, TopMask(4, 1, 0, stone), "a wall beside four layers (8 texels above)");
            Assert.AreEqual(0u, TopMask(5, 1, 0, stone), "a wall beside five layers (6 texels above)");
            Assert.AreEqual(0u, TopMask(7, 1, 0, stone), "a wall beside seven layers (2 texels above)");
            Assert.AreNotEqual(0u, TopMask(1, 1, 0, registry.WithLayers(snow, 7)), "seven layers beside one (12 texels above)");
            Assert.AreNotEqual(0u, TopMask(1, 1, 0, registry.WithLayers(snow, 5)), "five layers beside one (8 texels above)");
            Assert.AreEqual(0u, TopMask(1, 1, 0, registry.WithLayers(snow, 4)), "four layers beside one (6 texels above)");
            Assert.AreEqual(0u, TopMask(7, 1, 0, snow), "a lower layer does not occlude a higher one");
            Assert.AreEqual(0u, TopMask(1, 1, 1, stone), "a block one level up does not");

            // B2: smooth light around the layer's own cell: a red-lit air cell to the west lights the west corners only
            RawPoint top = BuildBlocks(registry, solid, new[]{ (-1, 0, 0, (ushort)0xFF00) }, (0, -1, 0, stone), (0, 0, 0, snow)).Where(Up).Single();
            uint red = top.E >> 16;
            uint[] corners = { red & 0xF, red >> 4 & 0xF, red >> 8 & 0xF, red >> 12 & 0xF };
            Assert.IsTrue(corners.Any(c => c > 0) && corners.Any(c => c == 0), $"red corners {red:X4}: lit on one side only");

            // B4: two stones under a three-layer and a one-layer snow: 4 faces per stone (no top under the layers), the
            // three-layer's top and four sides (its east side stands over the lower neighbour), the one-layer's top and three
            // sides (none towards the higher neighbour)
            RawPoint[] points = BuildBlocks(registry, solid, (0, -1, 0, stone), (1, -1, 0, stone), (0, 0, 0, snow3), (1, 0, 0, snow));
            Assert.AreEqual(4 + 4 + 5 + 4, points.Length, "hidden faces between the layers and under them");
            float layerY = points.Where(Up).Min(p => p.Y);
            Assert.IsTrue(points.Where(Up).All(p => p.Y == layerY), "no stone top under a layer");
            float eastX = points.Max(p => p.X);
            Assert.IsFalse(points.Any(p => West(p) && p.X == eastX), "the one-layer has no face towards the three-layer");
        }

        /// <summary>
        ///     A wall (a full block, or an upright slab) behind slabs that lie on the ground: at the wall's foot every cell of the corner
        ///     is opaque and holds no light. The corner takes the light over the slab, or the wall fades into black above it; the same in the
        ///     middle of a partition, behind its side border and under its top one.
        /// </summary>
        [Test]
        public void BuildPoints_WallBehindSlabs_IsLitDownToTheSlab([Values("std:Stone", "std:PlanksOakSlab")] string wall, [Values(0, 1, 2)] int place){
            int x = place == 1 ? -11 : 0, y = place == 2 ? 20 : 0;
            Assert.AreEqual(0xFFFFu, FootLight(wall, x, y, 0x0F00, 0));
        }

        /// <summary>A dark room with slabs on its floor stays dark at the foot of its walls, whatever light is behind the slabs' cells.</summary>
        [Test]
        public void BuildPoints_WallBehindSlabs_TakesNoLightFromBehindThem([Values("std:Stone", "std:PlanksOakSlab")] string wall){
            Assert.AreEqual(0u, FootLight(wall, 0, 0, 0, 0x0F00));
        }

        /// <summary>
        ///     Slabs stand upright against a wall in a corner of a room: the floor beside them and the other wall take the light of the
        ///     room, on the side the slabs leave open, and none through the wall they stand at.
        /// </summary>
        [Test]
        public void BuildPoints_BesideUprightSlabs_TheLightComesFromTheirOpenSide([Values(0x0F00, 0)] int room){
            VoxelRegistry registry = _importer.VoxelRegistry;
            ushort slab = registry.VariantOf(registry.GetIdOrThrow("std:PlanksOakSlab"), VoxelOrientation.SlabPosX), stone = registry.GetIdOrThrow("std:Stone");
            List<(int, int, int, ushort)> blocks = new(), lights = new();
            for (int z = -1; z <= 2; z++)
            for (int y = 0; y <= 3; y++){
                // Floor, wall with slabs at it, the other wall at z = -1, and full light behind and under all of it
                lights.Add((-2, y, z, 0x0F00));
                lights.Add((0, -1, z, 0x0F00));
                blocks.Add((-1, y, z, stone));
                blocks.Add((0, y, z, y == 0 || z == -1 ? stone : slab));
                lights.Add((1, y, z, (ushort)room));
            }

            lights = lights.Distinct().ToList();
            RawPoint[] points = BuildBlocks(registry, (int)MeshLayer.Solid, lights.ToArray(), blocks.ToArray());
            float wallX = points.Min(p => p.X) + 1f, backZ = points.Min(p => p.Z), floorY = points.Min(p => p.Y);
            uint expected = room == 0 ? 0u : 0xFFFFu;
            RawPoint floor = points.Single(p => p.X == wallX && p.Y == floorY && p.Z == backZ + 2f && registry.QuadArray[p.D & 0xFFFF].normal.y > 0.5f);
            RawPoint back = points.Single(p => p.X == wallX && p.Y == floorY + 1f && p.Z == backZ && registry.QuadArray[p.D & 0xFFFF].normal.z > 0.5f);
            Assert.AreEqual((expected, expected), (floor.E >> 16, back.E >> 16), "floor and back wall");
        }

        /// <summary>
        ///     The red corner light of a wall's west face behind a row of slabs on stone; <paramref name="over" />: the light in the cells
        ///     over the slabs, <paramref name="behind" />: in those west of them.
        /// </summary>
        private uint FootLight(string wallName, int x, int y, ushort over, ushort behind){
            VoxelRegistry registry = _importer.VoxelRegistry;
            ushort slab = registry.GetIdOrThrow("std:PlanksOakSlab"), stone = registry.GetIdOrThrow("std:Stone"), wall = registry.GetIdOrThrow(wallName);
            List<(int, int, int, ushort)> blocks = new(), lights = new();
            for (int z = -1; z <= 1; z++){
                blocks.Add((x, y, z, stone));
                blocks.Add((x, y + 1, z, slab));
                lights.Add((x, y + 2, z, over));
                lights.Add((x - 1, y + 1, z, behind));
            }

            blocks.Add((x + 1, y + 1, 0, wall == slab ? registry.VariantOf(slab, VoxelOrientation.SlabNegX) : wall));
            RawPoint[] points = BuildBlocks(registry, (int)MeshLayer.Solid, lights.ToArray(), blocks.ToArray());
            float wallX = points.Max(p => p.X);
            return points.Single(p => p.X == wallX && registry.QuadArray[p.D & 0xFFFF].normal.x < -0.5f).E >> 16;
        }

        /// <summary>
        ///     The voxels whose quads take different ways through <c>add_quads</c>, crowded among stone and water in cells
        ///     of random light: tilted quads (loose stones, crystal clusters), axis-parallel inner quads (tube worm, sponge),
        ///     self-lit ones without occlusion (gypsum), inset tops (slabs, stairs, snow layers), an inset underside (upper slabs),
        ///     lava, and plants, dry and in water.
        /// </summary>
        private static ushort[] PathSample(VoxelRegistry registry){
            List<ushort> ids = new();
            foreach (string name in new[]{ "Rock", "RockMossy", "AmethystCluster", "CelestineCluster", "CitrineCluster", "QuartzCluster",
                         "GypsumCrystalCluster", "TubeWorm", "TubeSponge", "SeaPickle4", "Torch", "StoneSlab", "TravertineSlab", "TravertineStairs",
                         "SnowLayer", "Lava", "GrassF", "FlowersRed", "Seagrass", "ReedsTall", "ReedsTallTop" }){
                ushort id = registry.GetIdOrThrow("std:" + name);
                ids.Add(id);
                if (registry.InLiquidOf(id) != 0) ids.Add(registry.InLiquidOf(id));
            }

            foreach (string slab in new[]{ "std:StoneSlab", "std:TravertineSlab" }){
                ushort upper = registry.VariantOf(registry.GetIdOrThrow(slab), VoxelOrientation.Make(0, true));
                Assert.AreNotEqual(registry.GetIdOrThrow(slab), upper, "an upper slab");
                ids.Add(upper);
            }

            for (int layers = 2; layers < 8; layers++) ids.Add(registry.WithLayers(registry.GetIdOrThrow("std:SnowLayer"), layers));
            Assert.IsFalse(ids.Contains(0), "every voxel of the sample exists");
            return ids.ToArray();
        }

        /// <summary>
        ///     The points of <see cref="PathSample" /> are the ones recorded before the inner quads skipped the smooth light
        ///     and those without a neighbour step the ambient occlusion (DEC-1123): position, light, occlusion, caustics, glow and every other
        ///     point flag. The hash takes a quad by its corners and UVs, not by its index, and leaves the texture id out, so
        ///     voxels added to the package do not change it. Re-recorded when a slab's top turned its tile to lie as a block's does (with the old
        ///     top both were the old ones), and when a face corner behind opaque slabs took the light on their open side (DEC-1382).
        /// </summary>
        [TestCase(1, 5894307387447352259UL)]
        [TestCase(2, 7177516715657000099UL)]
        public void BuildPoints_ModelsAmongBlocks_MatchRecordedPoints(int seed, ulong hash){
            VoxelRegistry registry = _importer.VoxelRegistry;
            RawPoint[] points = BuildCrowd(registry, PathSample(registry), seed);
            Assert.AreEqual(hash, ShapeHash(registry, points), $"{points.Length} points");
        }

        /// <summary>
        ///     The same over every voxel id of the package, printed only: run it on two versions of the point builder to compare
        ///     them. The first hash is the one of the recorded test, the second takes the points word by word (quad and texture
        ///     index too).
        /// </summary>
        [Test]
        [Explicit(TestTiers.ReportReason)]
        [Category(TestTiers.Report)]
        public void BuildPoints_EveryVoxel_Report(){
            VoxelRegistry registry = _importer.VoxelRegistry;
            ushort[] all = Ids(registry.GetVoxelGenData().VoxelRenderDefs, d => d.MeshLayer != MeshLayer.Air);
            ulong shapes = 0UL, words = 0UL;
            long count = 0;
            HashSet<uint> quads = new();
            for (int seed = 0; seed < 12; seed++){
                RawPoint[] points = BuildCrowd(registry, all, seed);
                count += points.Length;
                shapes = shapes * 31UL + ShapeHash(registry, points);
                foreach (RawPoint p in points){
                    quads.Add(p.D & 0xFFFF);
                    words += p.Words().Aggregate(14695981039346656037UL, (h, word) => Fnv(h, (int)word));
                }
            }

            TestContext.WriteLine($"POINTS of {all.Length} voxel ids: {count} points, {quads.Count} of {registry.QuadArray.Length} quads, " +
                                  $"shape hash {shapes}, word hash {words}");
        }

        /// <summary>
        ///     The points of all layers of 16 × 16 × 16 cells: a third voxels of <paramref name="sample" />, the rest stone,
        ///     water and air, every cell with its own light.
        /// </summary>
        private static RawPoint[] BuildCrowd(VoxelRegistry registry, ushort[] sample, int seed){
            ushort stone = registry.GetIdOrThrow("std:Stone"), water = registry.GetIdOrThrow("std:Water");
            List<(int, int, int, ushort)> blocks = new(), lights = new();
            for (int x = 0; x < 16; x++)
            for (int y = 0; y < 16; y++)
            for (int z = 0; z < 16; z++){
                uint h = Hash(x + seed * 64, y, z), kind = h % 12;
                ushort id = kind < 4 ? sample[Hash(z, x + seed * 64, y) % (uint)sample.Length] : kind < 7 ? stone : kind < 9 ? water : (ushort)0;
                blocks.Add((x, y, z, id));
                lights.Add((x, y, z, (ushort)Hash(y, z + seed * 64, x)));
            }

            RawPoint[][] layers = BuildRenderLayers(registry, lights.ToArray(), blocks.ToArray());
            foreach (RawPoint[] layer in layers) Assert.Less(layer.Length, MaxPointsPerPartition, "a layer overflowed");
            return layers.SelectMany(l => l).ToArray();
        }

        /// <summary>A hash of <paramref name="points" /> that does not depend on their order, nor on quad and texture ids.</summary>
        private static ulong ShapeHash(VoxelRegistry registry, RawPoint[] points){
            ulong sum = 0UL;
            foreach (RawPoint p in points){
                QuadDef q = registry.QuadArray[p.D & 0xFFFF];
                ulong hash = 14695981039346656037UL;
                foreach (float3 c in new[]{ q.position00, q.position01, q.position02, q.position03 })
                    for (int i = 0; i < 3; i++)
                        hash = Fnv(hash, Round(c[i] * 4096f));
                foreach (float2 uv in new[]{ q.uv00, q.uv01, q.uv02, q.uv03 }) hash = Fnv(Fnv(hash, Round(uv.x * 4096f)), Round(uv.y * 4096f));
                foreach (uint word in new[]{ p.A, p.B, p.C, p.D >> 30, p.E, p.F, p.G }) hash = Fnv(hash, (int)word);
                sum += hash;
            }

            return sum;
        }

        private static int Round(float value){
            return (int)math.round(value);
        }

        /// <summary>
        ///     The transparent points of partition 3 of an air world holding only <paramref name="blocks" />, given
        ///     relative to a position inside the main chunk.
        /// </summary>
        private RawPoint[] BuildBlocks(params (int x, int y, int z, ushort id)[] blocks){
            return BuildBlocks((int)MeshLayer.Transparent, blocks);
        }

        /// <summary>
        ///     The points of mesh layer <paramref name="layer" /> (0 solid, 1 transparent, 2 foliage) of partition 3 of
        ///     an air world holding only <paramref name="blocks" />, given relative to a position inside the main chunk.
        /// </summary>
        private RawPoint[] BuildBlocks(int layer, params (int x, int y, int z, ushort id)[] blocks){
            return BuildBlocks(_importer.VoxelRegistry, layer, blocks);
        }

        /// <summary>The main chunk of the recorded world; not at the origin, so world and chunk coordinates differ.</summary>
        private static readonly int2 RecordedMainChunk = new(3, -2);

        /// <summary>
        ///     Builds partition <paramref name="partitionY" /> of the recorded 3 × 3 chunk world around
        ///     <see cref="RecordedMainChunk" /> and returns the point counts per render layer.
        /// </summary>
        private static int[] BuildRecordedPartition(VoxelRegistry registry, ChunkIntervalStore store,
            PointBuilderHandler handler, int partitionY){
            // The base voxels the values were recorded with (air included), so voxels appended to the package later
            // and turned variants leave the recorded world unchanged
            Assert.GreaterOrEqual(registry.BaseCount, RecordedBaseCount);
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs.GetSubArray(0, RecordedBaseCount);
            ushort[] solids = Ids(defs, d => d.MeshLayer == MeshLayer.Solid);
            ushort[] liquids = Ids(defs, d => d.MeshLayer == MeshLayer.Transparent);
            ushort[] all = Ids(defs, d => d.MeshLayer != MeshLayer.Air);
            Assert.GreaterOrEqual(solids.Length, 3);
            Assert.IsNotEmpty(liquids);

            Dictionary<int2, IntervalRange> voxelLists = new(), lightLists = new();
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++){
                int2 chunk = RecordedMainChunk + new int2(dx, dz);
                IntervalRange voxels = default, light = default;
                Upload(store, ref voxels, ChunkValues(chunk, (x, y, z) => Voxel(x, y, z, solids, liquids, all)));
                Upload(store, ref light, ChunkValues(chunk, Light));
                voxelLists[chunk] = voxels;
                lightLists[chunk] = light;
            }

            PartitionBuildRequest request = new(new int3(RecordedMainChunk.x, partitionY, RecordedMainChunk.y));
            request.CollectLists(voxelLists, lightLists);
            Assert.IsTrue(request.IsValid);

            handler.BuildPoints(request, store);
            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(handler.TryCompleteBuild(out int[] counts));
            return counts;
        }

        /// <summary>As <see cref="BuildBlocks(int, ValueTuple{int, int, int, ushort}[])" />, with the voxels of
        /// <paramref name="registry" />.</summary>
        private static RawPoint[] BuildBlocks(VoxelRegistry registry, int layer,
            params (int x, int y, int z, ushort id)[] blocks){
            return BuildBlocks(registry, layer, Array.Empty<(int, int, int, ushort)>(), blocks);
        }

        /// <summary>
        ///     As <see cref="BuildBlocks(VoxelRegistry, int, ValueTuple{int, int, int, ushort}[])" />, with the light
        ///     (sky|R|G|B) of the given cells set; every other cell has full sky light.
        /// </summary>
        private static RawPoint[] BuildBlocks(VoxelRegistry registry, int layer, (int x, int y, int z, ushort light)[] lights,
            params (int x, int y, int z, ushort id)[] blocks){
            RawPoint[][] layers = BuildRenderLayers(registry, lights, blocks);
            RawPoint[] points = layer == (int)MeshLayer.Transparent
                ? layers[layer].Concat(layers[RenderLayerCutout]).ToArray()
                : layers[layer];
            Array.Sort(points);
            return points;
        }

        /// <summary>
        ///     The sorted points of every render layer (0 solid, 1 transparent, 2 foliage, 3 cut-out) of partition 3 of
        ///     an air world holding only <paramref name="blocks" /> (also in the chunks beside it), with the light of the given cells set.
        /// </summary>
        private static RawPoint[][] BuildRenderLayers(VoxelRegistry registry, (int x, int y, int z, ushort light)[] lights,
            params (int x, int y, int z, ushort id)[] blocks){
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Assets/Engine/Shaders/Urp/ComputeShaders/PointBuilder.compute");
            Assert.IsNotNull(shader, "PointBuilder.compute not found");

            const int partitionY = 3;
            int3 origin = new(10, partitionY * PartitionHeight + 10, 10);
            ushort[] air = new ushort[VoxelsPerChunk];
            ushort[] light = Enumerable.Repeat((ushort)0xF000, VoxelsPerChunk).ToArray();
            Dictionary<int2, ushort[]> blocksOf = new(), lightOf = new();
            void Set(Dictionary<int2, ushort[]> chunks, ushort[] empty, int x, int y, int z, ushort value){
                int2 at = new(origin.x + x, origin.z + z), chunk = (int2)math.floor((float2)at / new float2(ChunkWidth, ChunkDepth));
                at -= chunk * new int2(ChunkWidth, ChunkDepth);
                if (!chunks.TryGetValue(chunk, out ushort[] values)) chunks[chunk] = values = (ushort[])empty.Clone();
                values[(at.x * ChunkDepth + at.y) * ChunkHeight + origin.y + y] = value;
            }

            foreach ((int x, int y, int z, ushort id) in blocks) Set(blocksOf, air, x, y, z, id);
            foreach ((int x, int y, int z, ushort value) in lights) Set(lightOf, light, x, y, z, value);

            ChunkIntervalStore store = new(64, 32, shader);
            PointBuilderHandler handler = new(shader, registry.VoxelRenderDefBuffer, registry.QuadTexPairBuffer,
                registry.QuadBuffer);
            Dictionary<int2, IntervalRange> voxelLists = new(), lightLists = new();
            try{
                int2 mainChunk = new(3, -2);
                for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++){
                    int2 chunk = mainChunk + new int2(dx, dz);
                    IntervalRange voxels = default, lightRange = default;
                    Upload(store, ref voxels, blocksOf.GetValueOrDefault(new int2(dx, dz), air));
                    Upload(store, ref lightRange, lightOf.GetValueOrDefault(new int2(dx, dz), light));
                    voxelLists[chunk] = voxels;
                    lightLists[chunk] = lightRange;
                }

                PartitionBuildRequest request = new(new int3(mainChunk.x, partitionY, mainChunk.y));
                request.CollectLists(voxelLists, lightLists);
                Assert.IsTrue(request.IsValid);

                handler.BuildPoints(request, store);
                AsyncGPUReadback.WaitAllRequests();
                Assert.IsTrue(handler.TryCompleteBuild(out int[] counts));

                RawPoint[][] layers = new RawPoint[RenderLayerCount][];
                for (int l = 0; l < RenderLayerCount; l++){
                    layers[l] = Read(OutputOf(handler, l), counts[l]);
                    Array.Sort(layers[l]);
                }

                return layers;
            }
            finally{
                handler.Dispose();
                store.Dispose();
            }
        }

        #region world

        private static uint Hash(int x, int y, int z){
            uint h = (uint)x * 0x8DA6B343u ^ (uint)y * 0xD8163841u ^ (uint)z * 0xCB1AB31Fu;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            return h;
        }

        /// <summary>
        ///     Surface near y = 100 with water up to 104 and scattered blocks of every voxel type above it, cave
        ///     pockets at the world bottom and floating blocks at its top (so the y = 0 and the top border matter). The
        ///     floating blocks of y 250 … 255 stay from the 256-high world, so partition 7 keeps its recorded points.
        /// </summary>
        private static ushort Voxel(int x, int y, int z, ushort[] solids, ushort[] liquids, ushort[] all){
            int height = 96 + (int)(Hash(x, 0, z) % 12);
            uint h = Hash(x, y, z);
            if (y < 3) return h % 7 == 0 ? (ushort)0 : solids[0];
            if (y >= 250 && y < 256 || y >= ChunkHeight - 6) return h % 5 == 0 ? solids[2] : (ushort)0;
            if (y >= 256) return 0;
            if (y < height - 3) return solids[0];
            if (y < height) return solids[1];
            if (y == height) return solids[2];
            if (y <= height + 20 && h % 23 == 0) return all[h / 23 % (uint)all.Length];
            if (y <= 104) return liquids[0];
            return 0;
        }

        /// <summary>
        ///     Light in runs of 4 voxels along y: every channel varies, so the smooth light sees each one. From y 256 up
        ///     to the floating blocks it is full sky, what the shader read above the 256-high world (partition 7 keeps
        ///     its recorded points).
        /// </summary>
        private static ushort Light(int x, int y, int z){
            if (y >= 256 && y < ChunkHeight - 8) return VoxelLight.FullSky;
            return (ushort)Hash(x, y >> 2, z);
        }

        private static ushort[] ChunkValues(int2 chunk, Func<int, int, int, ushort> value){
            ushort[] values = new ushort[VoxelsPerChunk];
            int i = 0;
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++)
            for (int y = 0; y < ChunkHeight; y++)
                values[i++] = value(chunk.x * ChunkWidth + x, y, chunk.y * ChunkDepth + z);
            return values;
        }

        private static ushort[] Ids(NativeArray<Voxel.VoxelDef> defs, Func<Voxel.VoxelDef, bool> filter){
            List<ushort> ids = new();
            for (int i = 1; i < defs.Length; i++)
                if (filter(defs[i]))
                    ids.Add((ushort)i);
            return ids.ToArray();
        }

        #endregion

        private static void Upload(ChunkIntervalStore store, ref IntervalRange range, ushort[] values){
            UnsafeIntervalList<ushort> list = new(64, Allocator.Temp);
            int start = 0;
            for (int v = 1; v <= values.Length; v++){
                if (v < values.Length && values[v] == values[start]) continue;
                list.AddInterval(values[start], v - start);
                start = v;
            }

            store.Upload(ref range, list);
            list.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawPoint : IComparable<RawPoint>{
            public uint A, B, C, D, E, F, G;

            /// <summary>The point's world x (PointData.position.x).</summary>
            public float X => math.asfloat(A);

            /// <summary>The voxel's y in the partition (PointData.position.y).</summary>
            public float Y => math.asfloat(B);

            /// <summary>The point's world z (PointData.position.z).</summary>
            public float Z => math.asfloat(C);

            /// <summary>packed.x bit 31 (VoxelCommon.hlsl): the face lies under water.</summary>
            public bool Caustics => D >> 31 != 0;

            /// <summary>packed.x bit 30 (VoxelCommon.hlsl): a liquid's side that reaches down to a lower liquid's surface.</summary>
            public bool LiquidStep => (D >> 30 & 1u) != 0;

            /// <summary>packed.x bit 30 of a cut-out point (VoxelCommon.hlsl): the face lies between two leaf blocks of its partition.</summary>
            public bool LeafInner => Cutout && (D >> 30 & 1u) != 0;

            /// <summary>packed.z bit 14 (VoxelCommon.hlsl).</summary>
            public bool Cutout => (F >> 14 & 1u) != 0;

            /// <summary>packed.z bit 15 (VoxelCommon.hlsl).</summary>
            public bool LiquidTop => (F >> 15 & 1u) != 0;

            public int CompareTo(RawPoint other){
                int c = A.CompareTo(other.A);
                if (c == 0) c = B.CompareTo(other.B);
                if (c == 0) c = C.CompareTo(other.C);
                if (c == 0) c = D.CompareTo(other.D);
                if (c == 0) c = E.CompareTo(other.E);
                if (c == 0) c = F.CompareTo(other.F);
                if (c == 0) c = G.CompareTo(other.G);
                return c;
            }

            public IEnumerable<uint> Words(){
                yield return A;
                yield return B;
                yield return C;
                yield return D;
                yield return E;
                yield return F;
                yield return G;
            }
        }

        /// <summary>
        ///     The sorted points of mesh layer <paramref name="layer" /> (0 solid, 1 transparent, 2 foliage) of the last
        ///     build: the transparent layer's are its blended output and its cut-out output (leaves) together.
        /// </summary>
        private static RawPoint[] MeshLayerPoints(PointBuilderHandler handler, int[] counts, int layer){
            List<RawPoint> points = new(Read(OutputOf(handler, layer), counts[layer]));
            if (layer == (int)MeshLayer.Transparent)
                points.AddRange(Read(handler.CutoutPointsOut, counts[RenderLayerCutout]));
            RawPoint[] sorted = points.ToArray();
            Array.Sort(sorted);
            return sorted;
        }

        private static GraphicsBuffer OutputOf(PointBuilderHandler handler, int layer){
            return layer switch{
                0 => handler.SolidPointsOut,
                1 => handler.TransparentPointsOut,
                2 => handler.FoliagePointsOut,
                _ => handler.CutoutPointsOut
            };
        }

        /// <summary>The first <paramref name="count" /> points of an output buffer, in build order.</summary>
        private static RawPoint[] Read(GraphicsBuffer buffer, int count){
            RawPoint[] points = new RawPoint[count];
            if (count > 0) buffer.GetData(points, 0, 0, count);
            return points;
        }

        private static ulong Fnv(ulong hash, int value){
            for (int b = 0; b < 4; b++){
                hash ^= (byte)(value >> (8 * b));
                hash *= 1099511628211UL;
            }

            return hash;
        }
    }
}
