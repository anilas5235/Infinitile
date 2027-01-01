using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Render;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelRenderConstants;
using Object = UnityEngine.Object;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Back-face culling per page: the face direction of a quad (<see cref="FaceDirections" />), the per-page masks
    ///     the allocator derives from the direction counts, the C# reference of the facing test and the shipped quads,
    ///     whose winding must agree with the direction the pages are culled by.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class FaceDirectionTests{
        /// <summary>Rounding a turned voxel's corners may leave them this far outside the page bounds.</summary>
        private const float CellTolerance = 1e-4f;

        /// <summary>The corners of one voxel's cell grown by the padding of <see cref="PageBounds.FromPartition" />.</summary>
        private static readonly float3 CellMin = new(-PlantOffsetMax, -PlantOffsetDownMax, -PlantOffsetMax);

        private static readonly float3 CellMax = new(1f + PlantOffsetMax, 1f, 1f + PlantOffsetMax);

        private static QuadDef Quad(float3 p00, float3 p01, float3 p02, float3 p03){
            return QuadDef.FromCorners(p00, p01, p02, p03, float2.zero, new float2(0f, 1f), new float2(1f, 0f),
                new float2(1f, 1f));
        }

        #region FaceDirections.Of

        [Test]
        public void Of_AxisPlaneQuads_TakeTheirNormalsDirection(){
            // A face on x = 1 wound towards +x, and the same corners wound the other way
            QuadDef east = Quad(new float3(1, 0, 0), new float3(1, 1, 0), new float3(1, 0, 1), new float3(1, 1, 1));
            QuadDef west = Quad(new float3(1, 0, 0), new float3(1, 0, 1), new float3(1, 1, 0), new float3(1, 1, 1));
            Assert.AreEqual(0, FaceDirections.Of(east));
            Assert.AreEqual(1, FaceDirections.Of(west), "the winding decides the direction");

            QuadDef top = Quad(new float3(0, 0.5f, 0), new float3(0, 0.5f, 1), new float3(1, 0.5f, 0),
                new float3(1, 0.5f, 1));
            Assert.AreEqual(2, FaceDirections.Of(top), "an inset top is a +y face");
            QuadDef side = Quad(new float3(0, 0, 0.25f), new float3(0, 1, 0.25f), new float3(1, 0, 0.25f),
                new float3(1, 1, 0.25f));
            Assert.AreEqual(5, FaceDirections.Of(side), "an inset side is a -z face");
        }

        [Test]
        public void Of_QuadsOffTheAxisPlanes_AreOther(){
            // A diagonal plant quad, and a face whose last corner leaves the plane by a hair
            QuadDef cross = Quad(new float3(0, 0, 0), new float3(0, 1, 0), new float3(1, 0, 1), new float3(1, 1, 1));
            Assert.AreEqual(FaceDirectionOther, FaceDirections.Of(cross));
            QuadDef bent = Quad(new float3(1, 0, 0), new float3(1, 1, 0), new float3(1, 0, 1),
                new float3(1.001f, 1, 1));
            Assert.AreEqual(FaceDirectionOther, FaceDirections.Of(bent));
        }

        [Test, Category(TestTiers.Smoke)]
        public void ShippedQuads_OnAnAxisPlane_AreWoundTowardsTheirDirection(){
            // The culling skips a page when the camera lies behind the plane of every direction it holds. That is
            // exact only if Cull Back drops those quads too: both triangles (00-01-02 and 02-01-03, the index buffer's
            // order) must face the direction the quad is grouped by. Turned voxels included. The planes are compared
            // with the page bounds, so the corners must also stay inside the cell grown by the bounds' padding (a lily
            // pad lies a texel below its cell).
            GameObject host = new("FaceDirectionTests");
            host.SetActive(false);
            try{
                DataImporter importer = host.AddComponent<DataImporter>();
                VoxelDataPackage[] packages = Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages");
                Assert.IsNotEmpty(packages, "no VoxelDataPackage in Resources/VoxelDataPackages");
                Texture2D texError = Resources.Load<Texture2D>("Artwork/TexError");
                Texture2D texErrorT = Resources.Load<Texture2D>("Artwork/TexErrorT");
                importer.VoxelRegistry.Initialize(texError, texErrorT, texErrorT);
                foreach (VoxelDataPackage package in packages)
                foreach (Voxel voxel in package.voxel.Where(v => v))
                    importer.VoxelRegistry.Register(package.packagePrefix, voxel);
                importer.VoxelRegistry.FinalizeRegistry();

                QuadDef[] quads = importer.VoxelRegistry.QuadArray;
                int axis = 0, other = 0;
                for (int i = 0; i < quads.Length; i++){
                    QuadDef q = quads[i];
                    int direction = FaceDirections.Of(q);
                    if (direction == FaceDirectionOther){
                        other++;
                        continue;
                    }

                    foreach (float3 corner in new[]{ q.position00, q.position01, q.position02, q.position03 })
                        Assert.IsTrue(math.all(corner >= CellMin - CellTolerance & corner <= CellMax + CellTolerance),
                            $"quad {i}: corner {corner} of a direction-{direction} quad lies outside the page bounds");
                    float3 towards = float3.zero;
                    towards[direction >> 1] = (direction & 1) == 0 ? 1f : -1f;
                    float3 crossFirst = math.cross(q.position01 - q.position00, q.position02 - q.position00);
                    float3 crossSecond = math.cross(q.position01 - q.position02, q.position03 - q.position02);
                    if (math.all(crossFirst == 0f) && math.all(crossSecond == 0f)) continue; // no area, never drawn
                    axis++;
                    float first = math.dot(crossFirst, towards);
                    float second = math.dot(crossSecond, towards);
                    Assert.Greater(first, 0f, $"quad {i}: triangle 00-01-02 is not wound towards direction {direction}");
                    Assert.Greater(second, 0f, $"quad {i}: triangle 02-01-03 is not wound towards direction {direction}");
                }

                Assert.Greater(axis, 100, "the shipped package has many axis faces");
                TestContext.WriteLine($"{axis} axis quads, {other} other quads");
            }
            finally{
                host.GetComponent<DataImporter>()?.VoxelRegistry.Dispose();
                Object.DestroyImmediate(host);
            }
        }

        #endregion

        #region page masks

        [Test]
        public void PageMask_HoldsTheDirectionsWhoseRunsOverlapThePage(){
            // +x 300 points (pages 0 and 1), +y 212 (rest of page 1), -z 1 (page 2), other 300 (pages 2 and 3)
            int[] counts = { 300, 0, 212, 0, 0, 1, 300 };
            Assert.AreEqual(0b0000001u, FaceDirections.PageMask(counts, 0));
            Assert.AreEqual(0b0000101u, FaceDirections.PageMask(counts, 1));
            Assert.AreEqual(0b1100000u, FaceDirections.PageMask(counts, 2));
            Assert.AreEqual(0b1000000u, FaceDirections.PageMask(counts, 3));
            Assert.AreEqual(0u, FaceDirections.PageMask(counts, 4), "past the points");
        }

        /// <summary>Leaves: the page where the first group ends holds both, and only those behind it nothing but inner faces.</summary>
        [Test]
        public void PageAllocator_KnowsThePagesWithNothingButInnerLeaves(){
            using PageAllocator pages = new(Allocator.Persistent);
            PageBounds bounds = PageBounds.FromPartition(new int3(1, 2, 3));
            int[] counts = new int[PointGroupCount];
            counts[PointGroupLeaf] = 257;
            counts[PointGroupLeafInner] = 600;
            Assert.IsTrue(pages.TryAllocPages(857, 4, 0, bounds, out AllocInfo info, counts));
            uint open = 1u << PointGroupLeaf, inner = 1u << PointGroupLeafInner;
            uint[] expected ={ open, open | inner, inner, inner };
            for (int i = 0; i < expected.Length; i++) Assert.AreEqual(expected[i], pages.GetPageBounds(info.GetPage(i).PageIndex).FaceMask, $"page {i}");
            Assert.AreEqual(2, pages.InnerLeafPages);

            counts[PointGroupLeaf] = 256; // the first group ends with its page
            counts[PointGroupLeafInner] = 1;
            Assert.IsTrue(pages.TryAllocPages(257, 2, 0, bounds, out AllocInfo even, counts));
            Assert.AreEqual(open, pages.GetPageBounds(even.GetPage(0).PageIndex).FaceMask);
            Assert.AreEqual(inner, pages.GetPageBounds(even.GetPage(1).PageIndex).FaceMask);
            Assert.AreEqual(3, pages.InnerLeafPages);

            pages.Release(info);
            pages.Release(info); // twice is once
            Assert.AreEqual(1, pages.InnerLeafPages);
            pages.Release(even);
            Assert.AreEqual(0, pages.InnerLeafPages);
            info.Recycle();
            even.Recycle();
        }

        [Test]
        public void PageAllocator_StoresTheFaceMaskPerPage_AndClearsItOnRelease(){
            using PageAllocator pages = new(Allocator.Persistent);
            PageBounds bounds = PageBounds.FromPartition(new int3(1, 2, 3));
            int[] counts = { 0, 256, 0, 0, 10, 0, 0 };
            Assert.IsTrue(pages.TryAllocPages(266, 2, 0, bounds, out AllocInfo info, counts));
            Assert.AreEqual(0b10u, pages.GetPageBounds(info.GetPage(0).PageIndex).FaceMask);
            Assert.AreEqual(0b10000u, pages.GetPageBounds(info.GetPage(1).PageIndex).FaceMask);
            Assert.AreEqual(bounds.Min, pages.GetPageBounds(info.GetPage(1).PageIndex).Min);

            Assert.IsTrue(pages.TryAllocPages(10, 1, 0, bounds, out AllocInfo plain));
            Assert.AreEqual(0u, pages.GetPageBounds(plain.GetPage(0).PageIndex).FaceMask,
                "without counts a page has no mask");

            pages.Release(info);
            Assert.AreEqual(0u, pages.GetPageBounds(info.GetPage(0).PageIndex).FaceMask);
            info.Recycle();
            plain.Recycle();
        }

        [Test]
        public void ToGroupCounts_AcceptsOnlyCountsThatAddUpToTheLayersPoints(){
            NativeArray<uint> readBack = new(RenderLayerCount + PointGroupCount, Allocator.Persistent);
            try{
                readBack[0] = 30;
                readBack[RenderLayerCount + 0] = 10;
                readBack[RenderLayerCount + 3] = 15;
                readBack[RenderLayerCount + FaceDirectionOther] = 5;
                int[] faces = new int[FaceDirectionCount];
                Assert.IsTrue(PointBuilderHandler.ToGroupCounts(readBack, 0, 30, faces));
                CollectionAssert.AreEqual(new[]{ 10, 0, 0, 15, 0, 0, 5 }, faces);
                LogAssert.Expect(LogType.Warning, new Regex("add up to 30, not 31"));
                Assert.IsFalse(PointBuilderHandler.ToGroupCounts(readBack, 0, 31, faces), "a mismatch keeps the build order");

                // The leaves' groups lie behind, and neither layer counts the other's
                readBack[RenderLayerCount + PointGroupLeaf] = 7;
                readBack[RenderLayerCount + PointGroupLeafInner] = 4;
                int[] leaves = new int[PointGroupCount];
                Assert.IsTrue(PointBuilderHandler.ToGroupCounts(readBack, 0, 30, faces));
                Assert.IsTrue(PointBuilderHandler.ToGroupCounts(readBack, PointGroupLeaf, 11, leaves));
                CollectionAssert.AreEqual(new[]{ 0, 0, 0, 0, 0, 0, 0, 7, 4 }, leaves);
                LogAssert.Expect(LogType.Warning, new Regex("add up to 11, not 10"));
                Assert.IsFalse(PointBuilderHandler.ToGroupCounts(readBack, PointGroupLeaf, 10, leaves));
            }
            finally{
                readBack.Dispose();
            }
        }

        #endregion

        #region facing reference

        [Test]
        public void FacesAway_NeedsTheViewpointBehindEveryDirectionOfThePage(){
            PageBounds box = new(new float3(0f), new float3(32f), 0b000001u); // +x quads only
            Assert.IsTrue(FrustumCulling.FacesAway(box, new float3(-1f, 16f, 16f)), "left of the box sees +x from behind");
            Assert.IsFalse(FrustumCulling.FacesAway(box, new float3(-0.01f, 16f, 16f)), "inside the margin");
            Assert.IsFalse(FrustumCulling.FacesAway(box, new float3(16f, 16f, 16f)), "inside the box");
            Assert.IsFalse(FrustumCulling.FacesAway(box, new float3(40f, 16f, 16f)), "right of the box");

            PageBounds two = box.WithFaceMask(0b001001u); // +x and -y
            Assert.IsTrue(FrustumCulling.FacesAway(two, new float3(-1f, 40f, 0f)));
            Assert.IsFalse(FrustumCulling.FacesAway(two, new float3(-1f, 16f, 0f)), "-y quads seen from below the top");

            PageBounds down = box.WithFaceMask(0b001000u);
            Assert.IsTrue(FrustumCulling.FacesAway(down, new float3(16f, 33f, 16f)), "cave ceilings from above");
            Assert.IsFalse(FrustumCulling.FacesAway(box.WithFaceMask(0u), new float3(-100f)), "no mask");
            Assert.IsFalse(FrustumCulling.FacesAway(box.WithFaceMask(0b1000001u), new float3(-100f)),
                "a page with other quads is always drawn");
            Assert.IsFalse(FrustumCulling.FacesAway(box.WithFaceMask(1u << PointGroupLeaf), new float3(-100f)), "leaves");
            Assert.IsFalse(FrustumCulling.FacesAway(box.WithFaceMask(1u << PointGroupLeafInner), new float3(-100f)), "inner leaves");
        }

        [Test]
        public void LeavesFolded_NeedsTheWholePartitionBeyondTheLimit(){
            PageBounds page = PageBounds.FromPartition(new int3(2, 3, -1)).WithFaceMask(1u << PointGroupLeafInner); // x 64 to 96
            float3 beside = new(64f, 100f, -16f);
            Assert.IsFalse(FrustumCulling.LeavesFolded(page, beside - new float3(64f, 0f, 0f), 64f), "at the limit");
            Assert.IsTrue(FrustumCulling.LeavesFolded(page, beside - new float3(64.1f, 0f, 0f), 64f), "beyond it");
            Assert.IsFalse(FrustumCulling.LeavesFolded(page, beside - new float3(64.1f, 0f, 0f), 96f), "another limit");
            Assert.IsFalse(FrustumCulling.LeavesFolded(page, beside - new float3(1000f, 0f, 0f), 0f), "nothing is folded");
            Assert.IsFalse(FrustumCulling.LeavesFolded(page, new float3(80f, 100f, -16f), 1f), "inside the partition");
            foreach (uint mask in new[]{ 0u, 1u << PointGroupLeaf, 1u << PointGroupLeaf | 1u << PointGroupLeafInner, 1u })
                Assert.IsFalse(FrustumCulling.LeavesFolded(page.WithFaceMask(mask), beside - new float3(1000f, 0f, 0f), 64f), $"mask {mask:X}");
        }

        [Test]
        public void Margins_MatchTheKernel(){
            string kernel = File.ReadAllText("Assets/Engine/Shaders/Urp/ComputeShaders/PageCulling.compute");
            foreach ((string name, float value) in new[]{ ("BACK_FACE_MARGIN", FrustumCulling.BackFaceMargin), ("FOLDED_LEAVES_MARGIN", FrustumCulling.FoldedLeavesMargin) }){
                Match m = Regex.Match(kernel, $@"static const float {name} = ([\d.]+)f;");
                Assert.IsTrue(m.Success, $"{name} not found");
                Assert.AreEqual(value, float.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 1e-7f, name);
            }
        }

        #endregion
    }
}
