using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using System.Text.RegularExpressions;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The voxel model baker: the shipped models give the quads the hand-made shapes had, parse errors name the
    ///     model, cullface picks the draw condition, inner faces drop, UV rects and rotations land on the right corners,
    ///     element rotation turns and rescales, the per-quad flags encode, and random rotation adds the turned sets.
    /// </summary>
    [Category(TestTiers.Smoke)]
    [Category(TestAreas.Engine)]
    public class VoxelModelTests{
        private const string ModelPath = "VoxelDataPackages/Standard/Models/";
        private const float Tolerance = 1e-4f;
        private RegistryTestFixtures _fixtures;
        private readonly List<IDisposable> _disposables = new();

        [SetUp]
        public void SetUp(){
            _fixtures = new RegistryTestFixtures();
        }

        [TearDown]
        public void TearDown(){
            foreach (IDisposable disposable in _disposables) disposable.Dispose();
            _disposables.Clear();
            _fixtures.DestroyAll();
        }

        private static List<BakedQuad> Bake(string json, List<string> warnings = null){
            return VoxelModel.Parse(json, "Test").Bake(warnings);
        }

        /// <summary>
        ///     The flags of a quad whose model asks for none: no ambient occlusion where normal, up and right all cut to zero
        ///     (AD-379), else nothing.
        /// </summary>
        private static uint BakerFlags(in QuadDef q){
            bool steps = math.any((int3)q.normal != 0) || math.any((int3)q.up != 0) || math.any((int3)q.right != 0);
            return steps ? 0u : QuadFlags.NoAo;
        }

        private static float3[] Corners(QuadDef q){
            return new[]{ q.position00, q.position01, q.position02, q.position03 };
        }

        private static float2[] Uvs(QuadDef q){
            return new[]{ q.uv00, q.uv01, q.uv02, q.uv03 };
        }

        /// <summary>The UV at the corner of <paramref name="q" /> at <paramref name="texels" /> (in texels).</summary>
        private static float2 UvAt(QuadDef q, float3 texels){
            float3[] corners = Corners(q);
            for (int i = 0; i < 4; i++)
                if (math.all(math.abs(corners[i] - texels / 16f) < Tolerance))
                    return Uvs(q)[i] * 16f;
            Assert.Fail($"no corner at {texels}");
            return default;
        }

        #region The shipped models

        private readonly struct OldQuad{
            public readonly QuadDrawCondition Condition;
            public readonly QuadDef Quad;

            public OldQuad(QuadDrawCondition condition, QuadDef quad){
                Condition = condition;
                Quad = quad;
            }
        }

        private static float3 P(float x, float y, float z) => new(x, y, z);
        private static float2 U(float x, float y) => new(x, y);

        private static OldQuad Old(QuadDrawCondition condition, float3 p0, float3 p1, float3 p2, float3 p3, float2 u0,
            float2 u1, float2 u2, float2 u3){
            return new OldQuad(condition, QuadDef.FromCorners(p0, p1, p2, p3, u0, u1, u2, u3));
        }

        /// <summary>The quads of the hand-made shape assets the models replace, as they were.</summary>
        private static readonly Dictionary<string, OldQuad[]> OldShapes = new(){
            ["CrossTall"] = new[]{
                Old(QuadDrawCondition.Always, P(0f, 0f, 0f), P(0f, 2f, 0f), P(1f, 0f, 1f), P(1f, 2f, 1f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f)),
                Old(QuadDrawCondition.Always, P(1f, 0f, 0f), P(1f, 2f, 0f), P(0f, 0f, 1f), P(0f, 2f, 1f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f))
            },
            ["Cross"] = new[]{
                Old(QuadDrawCondition.Always, P(0f, 0f, 0f), P(0f, 1f, 0f), P(1f, 0f, 1f), P(1f, 1f, 1f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f)),
                Old(QuadDrawCondition.Always, P(1f, 0f, 0f), P(1f, 1f, 0f), P(0f, 0f, 1f), P(0f, 1f, 1f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f))
            },
            ["Cube"] = new[]{
                Old(QuadDrawCondition.Right, P(1f, 0f, 0f), P(1f, 1f, 0f), P(1f, 0f, 1f), P(1f, 1f, 1f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f)),
                Old(QuadDrawCondition.Left, P(0f, 0f, 0f), P(0f, 0f, 1f), P(0f, 1f, 0f), P(0f, 1f, 1f), U(1f, 0f), U(0f, 0f), U(1f, 1f), U(0f, 1f)),
                Old(QuadDrawCondition.Up, P(0f, 1f, 0f), P(0f, 1f, 1f), P(1f, 1f, 0f), P(1f, 1f, 1f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f)),
                Old(QuadDrawCondition.Down, P(0f, 0f, 0f), P(1f, 0f, 0f), P(0f, 0f, 1f), P(1f, 0f, 1f), U(1f, 0f), U(0f, 0f), U(1f, 1f), U(0f, 1f)),
                Old(QuadDrawCondition.Forward, P(0f, 0f, 1f), P(1f, 0f, 1f), P(0f, 1f, 1f), P(1f, 1f, 1f), U(1f, 0f), U(0f, 0f), U(1f, 1f), U(0f, 1f)),
                Old(QuadDrawCondition.Backward, P(0f, 0f, 0f), P(0f, 1f, 0f), P(1f, 0f, 0f), P(1f, 1f, 0f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f))
            },
            ["Fan"] = new[]{
                Old(QuadDrawCondition.Always, P(0.5f, 0.02f, 0f), P(1.42388f, 0.38268f, 0f), P(0.5f, 0.02f, 1f), P(1.42388f, 0.38268f, 1f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f)),
                Old(QuadDrawCondition.Always, P(0.5f, 0.02f, 1f), P(-0.42388f, 0.38268f, 1f), P(0.5f, 0.02f, 0f), P(-0.42388f, 0.38268f, 0f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f)),
                Old(QuadDrawCondition.Always, P(1f, 0.02f, 0.5f), P(1f, 0.38268f, 1.42388f), P(0f, 0.02f, 0.5f), P(0f, 0.38268f, 1.42388f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f)),
                Old(QuadDrawCondition.Always, P(0f, 0.02f, 0.5f), P(0f, 0.38268f, -0.42388f), P(1f, 0.02f, 0.5f), P(1f, 0.38268f, -0.42388f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f))
            },
            ["Flat"] = new[]{
                Old(QuadDrawCondition.Always, P(0f, 0f, 0.0625f), P(1f, 0f, 0.0625f), P(0f, 1f, 0.0625f), P(1f, 1f, 0.0625f), U(1f, 0f), U(0f, 0f), U(1f, 1f), U(0f, 1f))
            },
            ["Layer"] = new[]{
                Old(QuadDrawCondition.Right, P(1f, 0f, 0f), P(1f, 0.125f, 0f), P(1f, 0f, 1f), P(1f, 0.125f, 1f), U(0f, 0f), U(0f, 0.125f), U(1f, 0f), U(1f, 0.125f)),
                Old(QuadDrawCondition.Left, P(0f, 0f, 0f), P(0f, 0f, 1f), P(0f, 0.125f, 0f), P(0f, 0.125f, 1f), U(1f, 0f), U(0f, 0f), U(1f, 0.125f), U(0f, 0.125f)),
                Old(QuadDrawCondition.Always, P(0f, 0.125f, 0f), P(0f, 0.125f, 1f), P(1f, 0.125f, 0f), P(1f, 0.125f, 1f), U(0f, 0f), U(1f, 0f), U(0f, 1f), U(1f, 1f)),
                Old(QuadDrawCondition.Down, P(0f, 0f, 0f), P(1f, 0f, 0f), P(0f, 0f, 1f), P(1f, 0f, 1f), U(1f, 0f), U(0f, 0f), U(1f, 1f), U(0f, 1f)),
                Old(QuadDrawCondition.Forward, P(0f, 0f, 1f), P(1f, 0f, 1f), P(0f, 0.125f, 1f), P(1f, 0.125f, 1f), U(1f, 0f), U(0f, 0f), U(1f, 0.125f), U(0f, 0.125f)),
                Old(QuadDrawCondition.Backward, P(0f, 0f, 0f), P(0f, 0.125f, 0f), P(1f, 0f, 0f), P(1f, 0.125f, 0f), U(0f, 0f), U(0f, 0.125f), U(1f, 0f), U(1f, 0.125f))
            },
            ["Half"] = new[]{
                Old(QuadDrawCondition.Right, P(1f, 0f, 0f), P(1f, 0.5f, 0f), P(1f, 0f, 1f), P(1f, 0.5f, 1f), U(0f, 0f), U(0f, 0.5f), U(1f, 0f), U(1f, 0.5f)),
                Old(QuadDrawCondition.Left, P(0f, 0f, 0f), P(0f, 0f, 1f), P(0f, 0.5f, 0f), P(0f, 0.5f, 1f), U(1f, 0f), U(0f, 0f), U(1f, 0.5f), U(0f, 0.5f)),
                // Not as the old shape had it: its top showed the tile turned, so boards ran across those of the block beside it
                Old(QuadDrawCondition.Always, P(0f, 0.5f, 0f), P(0f, 0.5f, 1f), P(1f, 0.5f, 0f), P(1f, 0.5f, 1f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f)),
                Old(QuadDrawCondition.Down, P(0f, 0f, 0f), P(1f, 0f, 0f), P(0f, 0f, 1f), P(1f, 0f, 1f), U(1f, 0f), U(0f, 0f), U(1f, 1f), U(0f, 1f)),
                Old(QuadDrawCondition.Forward, P(0f, 0f, 1f), P(1f, 0f, 1f), P(0f, 0.5f, 1f), P(1f, 0.5f, 1f), U(1f, 0f), U(0f, 0f), U(1f, 0.5f), U(0f, 0.5f)),
                Old(QuadDrawCondition.Backward, P(0f, 0f, 0f), P(0f, 0.5f, 0f), P(1f, 0f, 0f), P(1f, 0.5f, 0f), U(0f, 0f), U(0f, 0.5f), U(1f, 0f), U(1f, 0.5f))
            },
            ["Torch"] = new[]{
                Old(QuadDrawCondition.Always, P(0.4375f, 0f, 0.5625f), P(0.5625f, 0f, 0.5625f), P(0.4375f, 0.625f, 0.5625f), P(0.5625f, 0.625f, 0.5625f), U(0.5625f, 0f), U(0.4375f, 0f), U(0.5625f, 0.625f), U(0.4375f, 0.625f)),
                Old(QuadDrawCondition.Always, P(0.4375f, 0f, 0.4375f), P(0.4375f, 0.625f, 0.4375f), P(0.5625f, 0f, 0.4375f), P(0.5625f, 0.625f, 0.4375f), U(0.4375f, 0f), U(0.4375f, 0.625f), U(0.5625f, 0f), U(0.5625f, 0.625f)),
                Old(QuadDrawCondition.Always, P(0.4375f, 0f, 0.4375f), P(0.4375f, 0f, 0.5625f), P(0.4375f, 0.625f, 0.4375f), P(0.4375f, 0.625f, 0.5625f), U(0.5625f, 0f), U(0.4375f, 0f), U(0.5625f, 0.625f), U(0.4375f, 0.625f)),
                Old(QuadDrawCondition.Always, P(0.5625f, 0f, 0.4375f), P(0.5625f, 0.625f, 0.4375f), P(0.5625f, 0f, 0.5625f), P(0.5625f, 0.625f, 0.5625f), U(0.4375f, 0f), U(0.4375f, 0.625f), U(0.5625f, 0f), U(0.5625f, 0.625f)),
                Old(QuadDrawCondition.Always, P(0.4375f, 0.625f, 0.4375f), P(0.4375f, 0.625f, 0.5625f), P(0.5625f, 0.625f, 0.4375f), P(0.5625f, 0.625f, 0.5625f), U(0.4375f, 0.5f), U(0.4375f, 0.625f), U(0.5625f, 0.5f), U(0.5625f, 0.625f))
            },
            ["WallFan"] = new[]{
                Old(QuadDrawCondition.Always, P(0f, 0.5f, 0.0625f), P(0f, 0.88833f, 1f), P(1f, 0.5f, 0.0625f), P(1f, 0.88833f, 1f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f)),
                Old(QuadDrawCondition.Always, P(0f, 0.5f, 0.0625f), P(0f, 0.42f, 0.5f), P(1f, 0.5f, 0.0625f), P(1f, 0.42f, 0.5f), U(0f, 0f), U(0f, 1f), U(1f, 0f), U(1f, 1f))
            }
        };

        /// <summary>Same corners with the same UVs (in any order, as the triangle diagonal may differ) and normal.</summary>
        private static bool SameQuad(QuadDef a, QuadDef b, float tolerance){
            if (math.any(math.abs(a.normal - b.normal) > tolerance)) return false;
            float3[] pa = Corners(a), pb = Corners(b);
            float2[] ua = Uvs(a), ub = Uvs(b);
            for (int i = 0; i < 4; i++){
                bool found = false;
                for (int j = 0; j < 4 && !found; j++)
                    found = math.all(math.abs(pa[i] - pb[j]) < tolerance) && math.all(math.abs(ua[i] - ub[j]) < tolerance);
                if (!found) return false;
            }

            return true;
        }

        [Test]
        public void ShippedModels_BakeToTheQuadsOfTheShapesTheyReplace(
            [Values("Cube", "Half", "Layer", "Torch", "Flat", "Cross", "CrossTall", "Fan", "WallFan")] string name){
            TextAsset model = Resources.Load<TextAsset>(ModelPath + name);
            Assert.IsNotNull(model, name);
            List<string> warnings = new();
            List<BakedQuad> baked = VoxelModel.Parse(model.text, name).Bake(warnings);
            Assert.IsEmpty(warnings, string.Join("\n", warnings));

            OldQuad[] old = OldShapes[name];
            Assert.AreEqual(old.Length, baked.Count, "one quad per old quad");
            List<BakedQuad> left = new(baked);
            foreach (OldQuad o in old){
                int match = left.FindIndex(b => b.Condition == o.Condition && SameQuad(b.Quad, o.Quad, 2e-5f));
                Assert.GreaterOrEqual(match, 0, $"{name}: no baked quad like the old {o.Condition} quad at {o.Quad.position00}");
                // The always-drawn top of a slab or a layer lies across the block inside it
                uint inset = name is "Half" or "Layer" && o.Condition == QuadDrawCondition.Always ? QuadFlags.Inset : 0u;
                Assert.AreEqual(inset, left[match].Quad.flags, "a plain face has no flags, an inset top only the inset bit");
                left.RemoveAt(match);
            }
        }

        /// <summary>
        ///     The cutout shader draws a face from both sides, so a plane with a face on each side lies on itself and
        ///     flickers.
        /// </summary>
        [Test]
        public void ShippedModels_HaveNoTwoFacesOnOneFlatElement(){
            foreach (TextAsset asset in Resources.LoadAll<TextAsset>(ModelPath.TrimEnd('/'))){
                if (!asset.text.Contains("\"elements\"")) continue;
                foreach (ModelElement element in VoxelModel.Parse(asset.text, asset.name).Elements)
                    if (math.any(element.From == element.To))
                        Assert.AreEqual(1, element.Faces.Count(f => f.HasValue), $"{asset.name}: a flat element");
            }
        }

        /// <summary>
        ///     The box models written by Docs/Tools/box_shapes.py (x0, z0, width, height, cap; in texels) bake to the
        ///     quads its shape assets had: per box four sides that show the box's rectangle of the tile unmirrored from
        ///     outside, and a top that shows the rectangle's top row (or the square above it for a cap).
        /// </summary>
        [TestCase("SeaPickle1", new[]{ 7, 6, 3, 6, 0 })]
        [TestCase("SeaPickle2", new[]{ 4, 8, 3, 6, 0, 9, 4, 3, 4, 0 })]
        [TestCase("SeaPickle3", new[]{ 2, 8, 3, 5, 0, 6, 3, 3, 7, 0, 11, 9, 3, 4, 0 })]
        [TestCase("SeaPickle4", new[]{ 1, 3, 3, 6, 0, 5, 10, 3, 4, 0, 9, 4, 3, 7, 0, 12, 11, 3, 5, 0 })]
        [TestCase("TubeSponge", new[]{ 2, 3, 4, 10, 1, 7, 9, 3, 6, 1, 11, 4, 3, 8, 1 })]
        public void BoxModels_BakeToTheQuadsOfTheBoxShapes(string name, int[] boxes){
            TextAsset model = Resources.Load<TextAsset>(ModelPath + name);
            Assert.IsNotNull(model, name);
            List<string> warnings = new();
            List<BakedQuad> baked = VoxelModel.Parse(model.text, name).Bake(warnings);
            Assert.IsEmpty(warnings, string.Join("\n", warnings));

            List<QuadDef> old = new();
            const float s = 1f / 16f;
            for (int i = 0; i < boxes.Length; i += 5){
                float x0 = boxes[i] * s, z0 = boxes[i + 1] * s, x1 = x0 + boxes[i + 2] * s, z1 = z0 + boxes[i + 2] * s;
                float h = boxes[i + 3] * s, u0 = x0, u1 = x1;
                float tv0 = boxes[i + 4] != 0 ? h : h - s, tv1 = boxes[i + 4] != 0 ? h + boxes[i + 2] * s : h;
                old.Add(QuadDef.FromCorners(new float3(x0, 0, z1), new float3(x1, 0, z1), new float3(x0, h, z1),
                    new float3(x1, h, z1), new float2(u1, 0), new float2(u0, 0), new float2(u1, h), new float2(u0, h)));
                old.Add(QuadDef.FromCorners(new float3(x0, 0, z0), new float3(x0, h, z0), new float3(x1, 0, z0),
                    new float3(x1, h, z0), new float2(u0, 0), new float2(u0, h), new float2(u1, 0), new float2(u1, h)));
                old.Add(QuadDef.FromCorners(new float3(x0, 0, z0), new float3(x0, 0, z1), new float3(x0, h, z0),
                    new float3(x0, h, z1), new float2(u1, 0), new float2(u0, 0), new float2(u1, h), new float2(u0, h)));
                old.Add(QuadDef.FromCorners(new float3(x1, 0, z0), new float3(x1, h, z0), new float3(x1, 0, z1),
                    new float3(x1, h, z1), new float2(u0, 0), new float2(u0, h), new float2(u1, 0), new float2(u1, h)));
                old.Add(QuadDef.FromCorners(new float3(x0, h, z0), new float3(x0, h, z1), new float3(x1, h, z0),
                    new float3(x1, h, z1), new float2(u0, tv0), new float2(u0, tv1), new float2(u1, tv0),
                    new float2(u1, tv1)));
            }

            Assert.AreEqual(old.Count, baked.Count, "five quads per box");
            List<BakedQuad> left = new(baked);
            foreach (QuadDef o in old){
                int match = left.FindIndex(b => b.Condition == QuadDrawCondition.Always && SameQuad(b.Quad, o, 1e-6f));
                Assert.GreaterOrEqual(match, 0, $"{name}: no baked quad like the box quad at {o.position00}");
                Assert.AreEqual(0u, left[match].Quad.flags, "a plain face has no flags");
                left.RemoveAt(match);
            }
        }

        /// <summary>
        ///     The tube worms: eight leaning worms, each a tube and a slimmer plume that starts where the tube ends (ten
        ///     quads), turned by a quarter turn per column, and all of it at most a texel outside the block.
        /// </summary>
        [Test]
        public void TubeWorm_BakesToEightLeaningTubesWithTheirPlumes(){
            TextAsset asset = Resources.Load<TextAsset>(ModelPath + "TubeWorm");
            Assert.IsNotNull(asset);
            List<string> warnings = new();
            VoxelModel model = VoxelModel.Parse(asset.text, "TubeWorm");
            List<BakedQuad> baked = model.Bake(warnings);
            Assert.IsEmpty(warnings, string.Join("\n", warnings));
            Assert.IsTrue(model.RandomRotation, "a group of tufts does not repeat");
            Assert.AreEqual(8 * 2 * 5, baked.Count, "five quads per box");
            const float texel = 1f / 16f;
            foreach (BakedQuad b in baked){
                Assert.AreEqual(QuadDrawCondition.Always, b.Condition);
                foreach (float3 p in new[]{ b.Quad.position00, b.Quad.position01, b.Quad.position02, b.Quad.position03 })
                    Assert.IsTrue(math.all(p >= -texel) && math.all(p <= 1f + texel), $"corner {p} near the block");
            }
        }

        /// <summary>
        ///     The gypsum crystal cluster: seven slanted crystals out of the back wall (the authored front is +Z), five
        ///     self-lit quads each and none on the wall side. Every side shows its tile rectangle from the crystal's foot
        ///     (low v) to its end, and all of it stays within a texel of the block.
        /// </summary>
        [Test]
        public void GypsumCrystalCluster_BakesToSevenCrystalsOutOfTheBackWall(){
            List<BakedQuad> baked = BakeShipped("GypsumCrystalCluster");
            Assert.AreEqual(7 * 5, baked.Count, "five quads per crystal");
            const float texel = 1f / 16f;
            int sides = 0;
            foreach (BakedQuad b in baked){
                Assert.AreEqual(QuadDrawCondition.Always, b.Condition);
                Assert.AreEqual(15, QuadFlags.LightEmission(b.Quad.flags), "self-lit");
                float3[] p ={ b.Quad.position00, b.Quad.position01, b.Quad.position02, b.Quad.position03 };
                float[] v ={ b.Quad.uv00.y, b.Quad.uv01.y, b.Quad.uv02.y, b.Quad.uv03.y };
                AssertInBlock(p);
                float mid = (v.Min() + v.Max()) / 2f;
                if (v.Max() - v.Min() < 2f * texel) continue; // an end face shows one texel row
                sides++;
                float foot = Enumerable.Range(0, 4).Where(i => v[i] < mid).Average(i => p[i].z), end = Enumerable.Range(0, 4).Where(i => v[i] > mid).Average(i => p[i].z);
                Assert.AreEqual(2, p.Count(q => q.z == 0f), "the side ends on the wall, without a gap");
                Assert.Greater(end, foot + 2f * texel, "the tile runs from the wall to the crystal's end");
            }

            Assert.AreEqual(7 * 4, sides);
        }

        /// <summary>
        ///     The clusters of the geode crystals: pointed crystals out of the back wall, each with four shaft sides and four
        ///     slopes that meet in one point (the middle of each slope's upper edge, the only part the tile leaves opaque
        ///     there), not self-lit. Every corner stays inside the block, and the shafts end on the wall.
        /// </summary>
        [TestCase("AmethystCluster", 6)]
        [TestCase("QuartzCluster", 5)]
        [TestCase("CitrineCluster", 4)]
        [TestCase("CelestineCluster", 4)]
        public void GeodeCrystalCluster_BakesToPointedCrystals(string name, int crystals){
            List<BakedQuad> baked = BakeShipped(name);
            Assert.AreEqual(crystals * 8, baked.Count, "four sides and four slopes per crystal");
            for (int c = 0; c < crystals; c++){
                List<float3> tips = new();
                for (int i = 0; i < 8; i++){
                    QuadDef q = baked[c * 8 + i].Quad;
                    Assert.AreEqual(QuadDrawCondition.Always, baked[c * 8 + i].Condition);
                    Assert.AreEqual(0, QuadFlags.LightEmission(q.flags));
                    float3[] p ={ q.position00, q.position01, q.position02, q.position03 };
                    AssertInBlock(p);
                    float[] v ={ q.uv00.y, q.uv01.y, q.uv02.y, q.uv03.y };
                    float top = v.Max();
                    float3[] end = Enumerable.Range(0, 4).Where(k => top - v[k] < Tolerance).Select(k => p[k]).ToArray();
                    Assert.AreEqual(2, end.Length, "the tile runs along the crystal");
                    if (i >= 4) tips.Add((end[0] + end[1]) / 2f);
                    else Assert.AreEqual(2, p.Count(e => e.z == 0f), "the shaft ends on the wall, without a gap");
                }

                foreach (float3 tip in tips){
                    Assert.Less(math.distance(tip, tips[0]), 1e-3f, "the four slopes meet");
                    Assert.IsTrue(math.all(tip >= 0f) && math.all(tip <= 1f), $"tip {tip} in the block");
                }
            }
        }

        /// <summary>
        ///     The models of Docs/Tools/solid_shapes.py: tapering boxes, each with its quads in a row (a mushroom's stem has
        ///     four sides, its cap sides, underside and top; a shelf of the bracket fungus two boxes with two pairs of sides
        ///     each and a front). Every face looks away from its box, shows the slot "body" and lies in the block. The
        ///     mushrooms stand on the floor and turn per column; the shelves start on the wall behind them, without a gap.
        /// </summary>
        [TestCase("MushroomRed", true, new[]{ 4, 10 })]
        [TestCase("MushroomBrown", true, new[]{ 4, 10 })]
        [TestCase("MushroomTan", true, new[]{ 4, 6, 4, 6, 4, 6 })]
        [TestCase("BracketFungus", false, new[]{ 9, 9, 9 })]
        public void SolidModels_BakeToTaperingBoxes(string name, bool standing, int[] perBox){
            List<BakedQuad> baked = BakeShipped(name);
            Assert.AreEqual(standing, VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + name).text, name).RandomRotation);
            Assert.AreEqual(perBox.Sum(), baked.Count);
            int first = 0;
            for (int box = 0; box < perBox.Length; box++){
                QuadDef[] quads = baked.Skip(first).Take(perBox[box]).Select(b => b.Quad).ToArray();
                float3[][] corners = quads.Select(q => new[]{ q.position00, q.position01, q.position02, q.position03 }).ToArray();
                float3 middle = corners.SelectMany(p => p).Aggregate((a, b) => a + b) / (4 * quads.Length);
                for (int i = 0; i < quads.Length; i++){
                    BakedQuad b = baked[first + i];
                    Assert.AreEqual(QuadDrawCondition.Always, b.Condition);
                    Assert.AreEqual("body", b.Texture);
                    Assert.AreEqual(BakerFlags(b.Quad), b.Quad.flags, "only the no-AO bit, and only where the baker sets it");
                    AssertInBlock(corners[i]);
                    Assert.Greater(math.dot(b.Quad.normal, corners[i].Aggregate((p, q) => p + q) / 4f - middle), 0f, $"box {box}, face {i} looks outwards");
                }

                if (!standing){
                    foreach (float3[] side in corners.Take(4)) Assert.AreEqual(2, side.Count(p => math.abs(p.z) < 1e-5f), "the shelf starts on the wall");
                    Assert.Greater(quads.Max(q => q.normal.z), 0.99f, "the front of the shelf");
                }
                else if (box % 2 == 0) Assert.AreEqual(8, corners.Sum(c => c.Count(p => p.y == 0f)), "the stem stands on the floor");
                else{
                    int under = Array.FindIndex(quads, q => q.normal.y < -0.99f);
                    Assert.GreaterOrEqual(under, 0, "the underside of the cap");
                    Assert.Greater(quads.Max(q => q.normal.y), 0.99f, "the top of the cap");
                    float stemTop = baked.Skip(first - 4).Take(4).Max(q => q.Quad.position01.y > q.Quad.position02.y ? q.Quad.position01.y : q.Quad.position02.y);
                    Assert.Greater(stemTop, corners[under][0].y, "the stem ends inside the cap");
                }

                first += perBox[box];
            }
        }

        /// <summary>
        ///     The standing corals of Docs/Tools/solid_shapes.py: every branch and every twig on it has four
        ///     sides and an end face. The feet of the branches reach a little into the floor, everything else lies in the block, so no
        ///     quarter turn takes a twig into a neighbour.
        /// </summary>
        [TestCase("CoralBranchPink", 4, 8)]
        [TestCase("CoralBranchYellow", 4, 9)]
        [TestCase("CoralBranchBlue", 4, 8)]
        public void StandingCorals_BakeToForkedBranches(string name, int branches, int twigs){
            const float intoTheFloor = 1.25f / 16f;
            List<BakedQuad> baked = BakeShipped(name);
            Assert.IsTrue(VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + name).text, name).RandomRotation);
            Assert.AreEqual((branches + twigs) * 5, baked.Count);
            foreach (BakedQuad b in baked){
                Assert.AreEqual(QuadDrawCondition.Always, b.Condition);
                Assert.AreEqual("body", b.Texture);
                Assert.AreEqual(BakerFlags(b.Quad), b.Quad.flags, "only the no-AO bit, and only where the baker sets it");
                foreach (float3 p in new[]{ b.Quad.position00, b.Quad.position01, b.Quad.position02, b.Quad.position03 }){
                    Assert.IsTrue(math.all(p.xz >= 0f) && math.all(p.xz <= 1f), $"{p} in the column");
                    Assert.IsTrue(p.y >= -intoTheFloor && p.y <= 1f, $"{p} between the floor and the top");
                }
            }

            Assert.AreEqual(branches + twigs, baked.Count(b => b.Quad.normal.y > 0.35f && IsSquare(b.Quad)), "one end face each");
        }

        /// <summary>
        ///     The coral fans of Docs/Tools/solid_shapes.py: closed boxes that stay in their block. Only the feet of the
        ///     standing ones reach into the floor, and those of the wall ones end on the wall they grow out of.
        /// </summary>
        [TestCase("CoralFanPink", 45, 0)]
        [TestCase("CoralFanYellow", 45, 0)]
        [TestCase("CoralFanBlue", 35, 0)]
        [TestCase("CoralWallFanPink", 45, 3)]
        [TestCase("CoralWallFanYellow", 40, 8)]
        [TestCase("CoralWallFanBlue", 44, 4)]
        public void CoralFans_BakeToSolidsInTheirBlock(string name, int quads, int onTheWall){
            const float intoTheFloor = 1.5f / 16f, tolerance = 1e-4f;
            bool wall = name.Contains("Wall");
            List<BakedQuad> baked = BakeShipped(name);
            VoxelModel model = VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + name).text, name);
            Assert.AreEqual(!wall, model.RandomRotation);
            Assert.AreEqual(quads, baked.Count);
            int feet = 0;
            foreach (BakedQuad b in baked){
                Assert.AreEqual(QuadDrawCondition.Always, b.Condition);
                Assert.AreEqual("body", b.Texture);
                Assert.AreEqual(BakerFlags(b.Quad), b.Quad.flags, "only the no-AO bit, and only where the baker sets it");
                int onWall = 0;
                foreach (float3 p in Corners(b.Quad)){
                    Assert.IsTrue(math.all(p.xz >= -tolerance) && math.all(p.xz <= 1f + tolerance), $"{p} in the column");
                    Assert.IsTrue(p.y >= (wall ? 0f : -intoTheFloor) && p.y <= 1f, $"{p} between the floor and the top");
                    if (math.abs(p.z) < tolerance) onWall++;
                }

                // A side of a part that grows out of the wall has its whole lower edge there; a corner alone would leave a gap
                if (wall) Assert.IsTrue(onWall is 0 or 2, $"{onWall} corners of a side on the wall");
                if (onWall == 2) feet++;
            }

            // Four sides of every arm, panel or leaf; only the twigs of the forked one grow out of an arm instead
            if (wall) Assert.AreEqual(4 * onTheWall, feet, "sides that start on the wall");
        }

        /// <summary>
        ///     The pieces of the pointed rock columns of Docs/Tools/solid_shapes.py: rings of leaning sides, open at both
        ///     ends, that fill the height of the block so the next piece continues them. All turn alike in a column.
        /// </summary>
        [TestCase("PointedDripstone", 8, 8, 8, 8)]
        [TestCase("PointedBasalt", 8, 8, 8, 8)]
        [TestCase("Icicle", 10, 10, 10, 6)]
        public void RockColumns_BakeToPiecesOfOneHeight(string name, int foot, int middle, int neck, int tip){
            const float tolerance = 1e-4f;
            foreach ((string piece, int quads) in new[]{ ("Base", foot), ("", middle), ("Frustum", neck), ("Tip", tip) }){
                List<BakedQuad> baked = BakeShipped(name + piece);
                Assert.IsTrue(VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + name + piece).text, name).RandomRotation);
                Assert.AreEqual(quads, baked.Count, piece);
                float low = 1f, high = 0f;
                foreach (BakedQuad b in baked){
                    Assert.AreEqual(QuadDrawCondition.Always, b.Condition);
                    Assert.AreEqual("body", b.Texture);
                    foreach (float3 p in new[]{ b.Quad.position00, b.Quad.position01, b.Quad.position02, b.Quad.position03 }){
                        Assert.IsTrue(math.all(p >= -tolerance) && math.all(p <= 1f + tolerance), $"{piece}: {p} in the block");
                        low = math.min(low, p.y);
                        high = math.max(high, p.y);
                    }
                }

                Assert.AreEqual(0f, low, tolerance, piece);
                Assert.AreEqual(1f, high, tolerance, piece);
            }
        }

        /// <summary>
        ///     Two pieces of a column that can stand on each other share their outline: the edges at the foot of the upper
        ///     one are those at the head of the lower one, so no slit shows between them. The icicle's neck has only six of
        ///     its ten sides at its head, because the second cone ends inside it.
        /// </summary>
        [Test]
        public void RockColumns_PiecesMeetInOneOutline(
            [Values("PointedDripstone", "PointedBasalt", "Icicle")] string name,
            [Values("Base>", "Base>Frustum", ">", ">Frustum", "Frustum>Tip")] string pair){
            string[] pieces = pair.Split('>');
            List<(float3 a, float3 b)> head = Edges(BakeShipped(name + pieces[0]), 1f), foot = Edges(BakeShipped(name + pieces[1]), 0f);
            int sides = name == "Icicle" ? pieces[0] == "Frustum" ? 6 : 10 : 4;
            Assert.AreEqual(sides, head.Count, "sides that end at the top of the lower piece");
            Assert.AreEqual(sides, foot.Count, "sides that start at the bottom of the upper piece");
            foreach ((float3 a, float3 b) in foot)
                Assert.AreEqual(1, head.Count(e => Same(e.a, a) && Same(e.b, b) || Same(e.a, b) && Same(e.b, a)), $"the edge {a} to {b}");
            return;

            static bool Same(float3 p, float3 q) => math.distance(p.xz, q.xz) < 1e-3f;

            // The edges of the sides that lie at a height of the block
            static List<(float3, float3)> Edges(List<BakedQuad> quads, float height) => quads
                .Select(q => Corners(q.Quad).Where(p => math.abs(p.y - height) < 1e-4f).ToArray())
                .Where(e => e.Length == 2).Select(e => (e[0], e[1])).ToList();
        }

        private static bool IsSquare(QuadDef q) =>
            math.abs(math.distance(q.position00, q.position01) - math.distance(q.position00, q.position02)) < 1e-3f;

        /// <summary>
        ///     The voxels of these models draw a tile of their own and keep the flat sprite as their inventory icon.
        /// </summary>
        [TestCase("MushroomRed", "mushroom_red")]
        [TestCase("MushroomBrown", "mushroom_brown")]
        [TestCase("MushroomTan", "mushroom_tan")]
        [TestCase("BracketFungus", "bracket_fungus")]
        [TestCase("CoralBranchPink", "coral_branch_pink")]
        [TestCase("CoralBranchYellow", "coral_branch_yellow")]
        [TestCase("CoralBranchBlue", "coral_branch_blue")]
        [TestCase("CoralBranchDeadPink", "coral_branch_dead_pink")]
        [TestCase("CoralBranchDeadYellow", "coral_branch_dead_yellow")]
        [TestCase("CoralBranchDeadBlue", "coral_branch_dead_blue")]
        [TestCase("CoralFanPink", "coral_fan_pink")]
        [TestCase("CoralFanYellow", "coral_fan_yellow")]
        [TestCase("CoralFanBlue", "coral_fan_blue")]
        [TestCase("CoralFanDeadPink", "coral_fan_dead_pink")]
        [TestCase("CoralFanDeadYellow", "coral_fan_dead_yellow")]
        [TestCase("CoralFanDeadBlue", "coral_fan_dead_blue")]
        [TestCase("CoralWallFanPink", "coral_fan_pink", "coral_wall_fan_pink_body")]
        [TestCase("CoralWallFanYellow", "coral_fan_yellow", "coral_wall_fan_yellow_body")]
        [TestCase("CoralWallFanBlue", "coral_fan_blue", "coral_wall_fan_blue_body")]
        [TestCase("CoralWallFanDeadPink", "coral_fan_dead_pink", "coral_wall_fan_dead_pink_body")]
        [TestCase("CoralWallFanDeadYellow", "coral_fan_dead_yellow", "coral_wall_fan_dead_yellow_body")]
        [TestCase("CoralWallFanDeadBlue", "coral_fan_dead_blue", "coral_wall_fan_dead_blue_body")]
        [TestCase("PointedDripstoneBase", "pointed_dripstone_base")]
        [TestCase("PointedDripstone", "pointed_dripstone")]
        [TestCase("PointedDripstoneFrustum", "pointed_dripstone_frustum")]
        [TestCase("PointedDripstoneTip", "pointed_dripstone_tip")]
        [TestCase("PointedBasaltBase", "pointed_basalt_base")]
        [TestCase("PointedBasalt", "pointed_basalt")]
        [TestCase("PointedBasaltFrustum", "pointed_basalt_frustum")]
        [TestCase("PointedBasaltTip", "pointed_basalt_tip")]
        [TestCase("IcicleBase", "icicle_base")]
        [TestCase("Icicle", "icicle")]
        [TestCase("IcicleFrustum", "icicle_frustum")]
        [TestCase("IcicleTip", "icicle_tip")]
        public void SolidModelVoxels_UseTheModelAndKeepTheirIcon(string name, string icon, string body = null){
            Voxel voxel = Resources.Load<Voxel>("VoxelDataPackages/Standard/Foliage/" + name);
            Assert.IsNotNull(voxel);
            Assert.AreEqual(name.Replace("Dead", ""), voxel.model.name, "a dead coral has the shape of the living one");
            Assert.AreEqual(icon, voxel.GetDisplayTexture(QuadDrawCondition.Forward).name);
            Assert.AreEqual(body ?? icon + "_body", voxel.TextureFor("body", QuadDrawCondition.Up).name);
            Assert.AreEqual(MeshLayer.Foliage, voxel.meshLayer);
            Assert.IsFalse(voxel.collision);
        }

        /// <summary>
        ///     A box with a <c>top</c>: its sides lean to that rectangle, and a side shows the part of its UV rectangle
        ///     inside its own leaning edges (nothing is squeezed into the narrow end).
        /// </summary>
        [Test]
        public void Top_NarrowsTheBoxAndKeepsTheTileInPlace(){
            const string json = "{\"elements\": [{\"from\": [0, 0, 0], \"to\": [16, 8, 16], \"top\": [4, 2, 12, 14], \"faces\": " +
                                "{\"up\": {}, \"north\": {\"uv\": [0, 0, 16, 8]}}}]}";
            VoxelModel model = VoxelModel.Parse(json, "test");
            List<BakedQuad> baked = model.Bake();
            Assert.AreEqual(2, baked.Count);
            float3[] up = Corners(baked[0].Quad), north = Corners(baked[1].Quad);
            Assert.AreEqual(new float3(4f, 8f, 2f) / 16f, up.Aggregate(math.min));
            Assert.AreEqual(new float3(12f, 8f, 14f) / 16f, up.Aggregate(math.max));
            Assert.AreEqual(new float3(0f, 0f, 0f), north[0]);
            Assert.AreEqual(new float3(4f, 8f, 2f) / 16f, north[1]);
            Assert.AreEqual(new float3(16f, 0f, 0f) / 16f, north[2]);
            Assert.AreEqual(new float3(12f, 8f, 2f) / 16f, north[3]);
            Assert.AreEqual(new float2(4f, 8f) / 16f, baked[1].Quad.uv01);
            Assert.AreEqual(new float2(12f, 8f) / 16f, baked[1].Quad.uv03);
            Assert.IsFalse(model.IsAxisAlignedBox(0));
            Assert.AreEqual(0, model.FloorHeight);
            Assert.AreEqual(1f, Corners(model.Stretched(2).Bake()[0].Quad)[0].y);
        }

        /// <summary>
        ///     <c>top</c> changes nothing but the upper corners: every shipped model bakes to the same quads, bit for bit,
        ///     when its boxes name their own upright top.
        /// </summary>
        [Test]
        public void Top_OfAnUprightBox_BakesTheSameQuads(){
            int boxes = 0;
            foreach (TextAsset asset in Resources.LoadAll<TextAsset>(ModelPath.TrimEnd('/'))){
                if (!asset.text.Contains("\"elements\"")) continue;
                VoxelModel model = VoxelModel.Parse(asset.text, asset.name);
                // unturned boxes lying against each other hide faces by their plain form (FloorHeight, covered faces)
                List<ModelElement> named = model.Elements.Select(e => {
                    if (e.Top.HasValue || !e.IsTurned || math.any(e.From >= e.To)) return e;
                    boxes++;
                    return new ModelElement(e.From, e.To, e.Rotations, e.Faces, new float4(e.From.xz, e.To.xz));
                }).ToList();
                VoxelModel twin = new(model.Name, named, model.AmbientOcclusion, model.RandomRotation, model.CutAtWall);
                QuadDef[] expected = model.Bake().Select(b => b.Quad).ToArray(), actual = twin.Bake().Select(b => b.Quad).ToArray();
                CollectionAssert.AreEqual(expected, actual, asset.name);
            }

            Assert.Greater(boxes, 0);
        }

        /// <summary>A <c>top</c> that is the box's own footprint is no top: the box stays a plain box.</summary>
        [Test]
        public void Top_EqualToTheFootprint_CountsAsNone(){
            const string box = "\"from\": [0, 0, 0], \"to\": [16, 8, 16], \"faces\": {\"up\": {}, \"down\": {}, \"south\": {}, \"north\": {}, \"west\": {}, \"east\": {}}";
            VoxelModel plain = VoxelModel.Parse("{\"elements\": [{" + box + "}]}", "test");
            VoxelModel named = VoxelModel.Parse("{\"elements\": [{\"top\": [0, 0, 16, 16], " + box + "}]}", "test");
            Assert.IsFalse(named.Elements[0].Top.HasValue);
            Assert.AreEqual(8, plain.FloorHeight);
            Assert.AreEqual(8, named.FloorHeight);
            Assert.IsTrue(named.IsAxisAlignedBox(0));
        }

        /// <summary>A box that ends in a line or a point: its up face has no area and is left out, the sides stay.</summary>
        [TestCase("[8, 0, 8, 16]")]
        [TestCase("[8, 8, 8, 8]")]
        public void Top_OfZeroWidth_LeavesOutTheUpFace(string top){
            List<string> warnings = new();
            List<BakedQuad> quads = Bake("{\"elements\": [{\"from\": [0, 0, 0], \"to\": [16, 8, 16], \"top\": " + top + ", \"faces\": " +
                                         "{\"up\": {}, \"south\": {}, \"north\": {}, \"west\": {}, \"east\": {}}}]}", warnings);
            Assert.AreEqual(4, quads.Count);
            Assert.AreEqual(1, warnings.Count);
            StringAssert.Contains("zero area", warnings[0]);
            foreach (BakedQuad q in quads)
                Assert.Greater(math.dot(q.Quad.normal, (float3)VoxelOrientation.Direction(q.Face)), 0.1f, $"{q.Face} looks outwards");
        }

        /// <summary>A box wider at its top: the UV rectangle spans the side at its widest, here the upper edge.</summary>
        [Test]
        public void Top_WiderThanTheBottom_SpreadsTheBox(){
            VoxelModel model = VoxelModel.Parse("{\"elements\": [{\"from\": [4, 0, 4], \"to\": [12, 8, 12], \"top\": [0, 0, 16, 16], " +
                                                "\"faces\": {\"north\": {\"uv\": [0, 0, 16, 8]}}}]}", "test");
            QuadDef north = model.Bake().Single().Quad;
            Assert.AreEqual(new float3(4f, 0f, 4f) / 16f, north.position00);
            Assert.AreEqual(new float3(0f, 8f, 0f) / 16f, north.position01);
            Assert.AreEqual(4f / 16f, north.uv00.x, Tolerance);
            Assert.AreEqual(0f, north.uv01.x, Tolerance);
            Assert.AreEqual(1f, north.uv03.x, Tolerance);
            Assert.Less(north.normal.y, -0.1f, "it leans over");
            Assert.IsTrue(model.TryGetElementBounds(0, out float3 min, out float3 max));
            Assert.AreEqual(float3.zero, min);
            Assert.AreEqual(new float3(1f, 0.5f, 1f), max);
        }

        /// <summary>A leaning side that starts behind the wall ends on it, its UV with it.</summary>
        [Test]
        public void Top_WithCutAtWall_EndsOnTheWall(){
            List<string> warnings = new();
            QuadDef east = Bake("{\"cut_at_wall\": true, \"elements\": [{\"from\": [4, 4, -4], \"to\": [12, 12, 4], \"top\": [6, -2, 10, 2], " +
                                "\"faces\": {\"east\": {}}}]}", warnings).Single().Quad;
            Assert.IsEmpty(warnings);
            Assert.IsTrue(math.all(math.abs(east.position00 - new float3(12f, 4f, 0f) / 16f) < Tolerance));
            Assert.IsTrue(math.all(math.abs(east.position01 - new float3(10f, 12f, 0f) / 16f) < Tolerance));
            Assert.IsTrue(math.all(math.abs(east.uv00 - new float2(0f, 4f) / 16f) < Tolerance));
            Assert.IsTrue(math.all(math.abs(east.uv01 - new float2(0f, 12f) / 16f) < Tolerance));
        }

        /// <summary>A leaning side does not lie on the block's side, so no neighbour may hide it; the flat top still can.</summary>
        [Test]
        public void Top_CullfaceOnALeaningSide_WarnsAndDrawsAlways(){
            List<string> warnings = new();
            List<BakedQuad> quads = Bake("{\"elements\": [{\"from\": [0, 0, 0], \"to\": [16, 16, 16], \"top\": [4, 4, 12, 12], " +
                                         "\"faces\": {\"up\": {\"cullface\": \"up\"}, \"north\": {\"cullface\": \"north\"}}}]}", warnings);
            Assert.AreEqual(QuadDrawCondition.Up, quads.Single(q => q.Face == QuadDrawCondition.Up).Condition);
            Assert.AreEqual(QuadDrawCondition.Always, quads.Single(q => q.Face == QuadDrawCondition.Backward).Condition);
            Assert.AreEqual(1, warnings.Count);
            StringAssert.Contains("cullface", warnings[0]);
        }

        [TestCase("[4, 2, 12]", "[16, 8, 16]")]
        [TestCase("[12, 2, 4, 14]", "[16, 8, 16]")]
        [TestCase("[4, 2, 40, 14]", "[16, 8, 16]")]
        [TestCase("[4, 2, 12, 14]", "[16, 8, 0]")]
        public void Top_RejectsBadValues(string top, string to){
            Assert.Throws<FormatException>(() => VoxelModel.Parse(
                $"{{\"elements\": [{{\"from\": [0, 0, 0], \"to\": {to}, \"top\": {top}, \"faces\": {{}}}}]}}", "test"));
        }

        /// <summary>
        ///     The loose stones: two with bevelled edges (nine quads) and a small one (five), all on the slot "stones" and
        ///     turned by a quarter turn per column. Each stone is closed: its sides and top meet in shared edges. Its
        ///     feet lie under the floor, no deeper than the page bounds reach, so a tipped stone shows no gap.
        /// </summary>
        [Test]
        public void LooseStones_BakeToThreeClosedStonesOnTheFloor(){
            List<BakedQuad> baked = BakeShipped("LooseStones");
            Assert.IsTrue(VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + "LooseStones").text, "LooseStones").RandomRotation);
            int[] perStone = { 9, 9, 5 };
            Assert.AreEqual(perStone.Sum(), baked.Count);
            foreach (BakedQuad b in baked){
                Assert.AreEqual(QuadDrawCondition.Always, b.Condition);
                Assert.AreEqual("stones", b.Texture);
                Assert.AreEqual(QuadFlags.NoAo, b.Quad.flags, "normal, up and right cut to 0: no neighbour to look at");
                foreach (float3 p in Corners(b.Quad)){
                    Assert.IsTrue(p.x >= 0f && p.x <= 1f && p.z >= 0f && p.z <= 1f && p.y <= 0.5f, $"corner {p} in the block");
                    Assert.GreaterOrEqual(p.y, -VoxelRenderConstants.PlantOffsetDownMax, "inside the page bounds");
                }
            }

            int first = 0;
            foreach (int count in perStone){
                QuadDef[] stone = baked.Skip(first).Take(count).Select(b => b.Quad).ToArray();
                first += count;
                float3 middle = stone.SelectMany(Corners).Aggregate((a, b) => a + b) / (4 * count);
                foreach (QuadDef q in stone) Assert.Greater(math.dot(q.normal, q.position00 - middle), 0f, "every face looks outwards");
                Assert.AreEqual(1, stone.Count(q => q.normal.y > 0.9f), "one top");

                // closed: every edge above the foot belongs to two quads, down to the same corners
                Dictionary<(float3, float3), int> edges = new();
                foreach (QuadDef q in stone){
                    float3[] c = Corners(q);
                    foreach ((int i, int j) in new[]{ (0, 1), (1, 3), (3, 2), (2, 0) }){
                        float3 v = math.round(c[i] * 1e4f), w = math.round(c[j] * 1e4f);
                        (float3, float3) key = v.x < w.x || (v.x == w.x && v.z < w.z) ? (v, w) : (w, v);
                        edges[key] = edges.GetValueOrDefault(key) + 1;
                    }
                }

                Assert.AreEqual(4, edges.Values.Count(n => n == 1), "only the four edges of the foot are open");
                Assert.AreEqual((count * 4 - 4) / 2, edges.Values.Count(n => n == 2), "every other edge is shared by two quads");

                float[] feet = stone.Where(q => q.normal.y < 0.9f).Take(4).SelectMany(q => Corners(q)).Select(p => p.y).OrderBy(y => y).Take(8).ToArray();
                Assert.LessOrEqual(feet[^1], 0.05f / 16f, "no foot in the air (by more than a twentieth of a texel)");
            }
        }

        /// <summary>
        ///     Both loose stones draw the 3D model with a tile of their own, and keep the flat sprite as their icon.
        /// </summary>
        [TestCase("Rock", "rock", "rock_stones")]
        [TestCase("RockMossy", "rock_moss", "rock_moss_stones")]
        public void LooseStoneVoxels_UseTheModelAndKeepTheirIcon(string name, string icon, string tile){
            Voxel voxel = Resources.Load<Voxel>("VoxelDataPackages/Standard/Foliage/" + name);
            Assert.IsNotNull(voxel);
            Assert.AreEqual("LooseStones", voxel.model.name);
            Assert.AreEqual(icon, voxel.GetDisplayTexture(QuadDrawCondition.Forward).name);
            Assert.AreEqual(tile, voxel.TextureFor("stones", QuadDrawCondition.Up).name);
            Assert.AreEqual(MeshLayer.Foliage, voxel.meshLayer);
            Assert.IsFalse(voxel.collision);
        }

        /// <summary>
        ///     The shaded self-lit cube of GypsumCrystal: six culled full faces, the underside dimmer than the sides and
        ///     the top. The light such a voxel gives must stay below what its dimmest face has of its own, or the light in
        ///     front of the face evens them out and tints them.
        /// </summary>
        [Test]
        public void CubeGlowingShaded_KeepsItsFormInItsOwnLight(){
            Dictionary<QuadDrawCondition, int> light = BakeShipped("CubeGlowingShaded").ToDictionary(b => b.Condition, b => QuadFlags.LightEmission(b.Quad.flags));
            Assert.AreEqual(6, light.Count);
            Assert.AreEqual(15, light[QuadDrawCondition.Up]);
            Assert.AreEqual(15, light[QuadDrawCondition.Left]);
            Assert.AreEqual(15, light[QuadDrawCondition.Right]);
            Assert.AreEqual(14, light[QuadDrawCondition.Forward]);
            Assert.AreEqual(14, light[QuadDrawCondition.Backward]);
            Assert.AreEqual(13, light[QuadDrawCondition.Down]);
            Voxel crystal = Resources.Load<Voxel>("VoxelDataPackages/Standard/Solid/GypsumCrystal");
            Assert.IsNotNull(crystal);
            Vector3Int own = crystal.lightEmission;
            Assert.LessOrEqual(math.max(own.x, math.max(own.y, own.z)), light.Values.Min(), "the light it gives");
        }

        /// <summary>
        ///     A plane leaning out of the wall with <c>cut_at_wall</c>: the corners behind the wall move along the plane's sides
        ///     onto it and take the UV of that place with them; the corners in front stay.
        /// </summary>
        [Test]
        public void CutAtWall_EndsAQuadOnTheWallWithItsUv(){
            const string plane = "\"elements\": [{\"from\": [4, 8, -4], \"to\": [12, 8, 12], \"rotation\": {\"origin\": [8, 8, 0], \"axis\": \"x\", \"angle\": 30}, \"faces\": {\"up\": {\"uv\": [0, 0, 8, 16]}}}]";
            List<string> warnings = new();
            QuadDef whole = Bake("{" + plane + "}", warnings).Single().Quad, cut = Bake("{\"cut_at_wall\": true, " + plane + "}", warnings).Single().Quad;
            Assert.IsEmpty(warnings);
            Assert.Less(whole.position00.z, 0f, "written behind the wall");
            Assert.AreEqual(0f, cut.position00.z);
            Assert.AreEqual(0f, cut.position02.z);
            Assert.AreEqual(0.5f, cut.position00.y, Tolerance, "the turn's origin lies on the wall");
            Assert.AreEqual(4f / 16f, cut.uv00.y, Tolerance, "a quarter of the plane is gone, of its tile too");
            Assert.AreEqual(4f / 16f, cut.uv02.y, Tolerance);
            Assert.Less(math.distance(whole.position01, cut.position01) + math.distance(whole.position03, cut.position03) + math.distance(whole.uv01, cut.uv01), Tolerance);
            Assert.Less(math.distance(whole.normal, cut.normal), Tolerance);

            const string corner = "\"elements\": [{\"from\": [4, 8, -1], \"to\": [12, 8, 12], \"rotation\": {\"origin\": [8, 8, 0], \"axis\": \"y\", \"angle\": 45}, \"faces\": {\"up\": {}}}]";
            Assert.IsEmpty(Bake("{\"cut_at_wall\": true, " + corner + "}", warnings), "one corner behind the wall would leave five");
            Assert.AreEqual(1, warnings.Count);
        }

        private static void AssertInBlock(IEnumerable<float3> corners){
            foreach (float3 q in corners) Assert.IsTrue(math.all(q >= -1e-5f) && math.all(q <= 1f + 1e-5f), $"corner {q} in the block");
        }

        private static List<BakedQuad> BakeShipped(string name){
            TextAsset asset = Resources.Load<TextAsset>(ModelPath + name);
            Assert.IsNotNull(asset, name);
            List<string> warnings = new();
            List<BakedQuad> baked = VoxelModel.Parse(asset.text, name).Bake(warnings);
            Assert.IsEmpty(warnings, string.Join("\n", warnings));
            return baked;
        }

        #endregion

        #region Parse

        [TestCase("{\"elements\": [], \"parent\": \"x\"}", "unknown key 'parent'")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"top\": {}}}]}", "unknown key 'top'")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16], \"faces\": {}}]}", "'to' needs 3 numbers")]
        [TestCase("{\"elements\": [{\"from\": [8,0,0], \"to\": [4,16,16], \"faces\": {}}]}", "'from' must not exceed 'to'")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,40,16], \"faces\": {}}]}", "-16 … 32")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"rotation\": {\"origin\": [8,8,8], \"axis\": \"y\", \"angle\": 90}, \"faces\": {}}]}", "between -90 and 90")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"rotation\": {\"origin\": [8,8,8], \"axis\": \"w\", \"angle\": 45}, \"faces\": {}}]}", "x, y or z")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"rotation\": [{\"origin\": [8,8,8], \"axis\": \"x\", \"angle\": 20}, {\"origin\": [8,8,8], \"axis\": \"w\", \"angle\": 45}], \"faces\": {}}]}", "rotation 1: 'axis' must be x, y or z")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"up\": {\"rotation\": 45}}}]}", "0, 90, 180 or 270")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"up\": {\"cullface\": \"top\"}}}]}", "unknown face 'top'")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"up\": {\"texture\": \"top\"}}}]}", "\"#side\"")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"up\": {\"uv\": [0,0,16]}}}]}", "4 numbers")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"up\": {\"glow\": 300}}}]}", "0 … 255")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"up\": {\"light_emission\": 16}}}]}", "0 … 15")]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"up\": {\"ao\": 1}}}]}", "true or false")]
        [TestCase("[1, 2]", "not a JSON object")]
        public void Parse_RejectsABadModelNamingIt(string json, string message){
            FormatException e = Assert.Throws<FormatException>(() => VoxelModel.Parse(json, "Broken"));
            StringAssert.Contains("Voxel model 'Broken'", e.Message);
            StringAssert.Contains(message, e.Message);
        }

        [Test]
        public void Parse_ReadsTheModelOptions(){
            VoxelModel model = VoxelModel.Parse(
                "{\"comment\": \"x\", \"ambientocclusion\": false, \"random_rotation\": true, \"elements\": []}", "M");
            Assert.IsFalse(model.AmbientOcclusion);
            Assert.IsTrue(model.RandomRotation);
            Assert.IsEmpty(model.Bake());

            VoxelModel plain = VoxelModel.Parse("{\"elements\": []}", "M");
            Assert.IsTrue(plain.AmbientOcclusion, "faces take ambient occlusion by default");
            Assert.IsFalse(plain.RandomRotation);
        }

        #endregion

        #region Bake

        [Test]
        public void Cullface_PicksTheDrawCondition_NoneMeansAlways(){
            List<BakedQuad> quads = Bake("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {" +
                                         "\"up\": {\"cullface\": \"up\"}, \"down\": {\"cullface\": \"down\"}, " +
                                         "\"south\": {\"cullface\": \"south\"}, \"north\": {\"cullface\": \"north\"}, " +
                                         "\"west\": {\"cullface\": \"west\"}, \"east\": {}}}]}");
            Assert.AreEqual(6, quads.Count);
            QuadDrawCondition[] expected ={
                QuadDrawCondition.Up, QuadDrawCondition.Down, QuadDrawCondition.Forward, QuadDrawCondition.Backward,
                QuadDrawCondition.Left, QuadDrawCondition.Always
            };
            for (int i = 0; i < 6; i++){
                Assert.AreEqual(expected[i], quads[i].Condition, VoxelModel.FaceNames[i]);
                Assert.AreEqual(VoxelModel.FaceCondition(VoxelModel.FaceNames[i]), quads[i].Face, "the box side");
                Assert.IsTrue(math.all(math.abs(quads[i].Quad.normal -
                                                (float3)VoxelOrientation.Direction(quads[i].Face)) < Tolerance),
                    $"{VoxelModel.FaceNames[i]} points out of the box: {quads[i].Quad.normal}");
            }
        }

        [Test]
        public void Cullface_NotMatchingTheTurnedFace_WarnsAndDrawsAlways(){
            List<string> warnings = new();
            List<BakedQuad> quads = Bake("{\"elements\": [{\"from\": [0,0,8], \"to\": [16,16,8], " +
                                         "\"rotation\": {\"origin\": [8,8,8], \"axis\": \"y\", \"angle\": 45}, " +
                                         "\"faces\": {\"north\": {\"cullface\": \"north\"}}}]}", warnings);
            Assert.AreEqual(1, quads.Count);
            Assert.AreEqual(QuadDrawCondition.Always, quads[0].Condition);
            Assert.AreEqual(1, warnings.Count);
            StringAssert.Contains("cullface", warnings[0]);
        }

        [Test]
        public void ZeroAreaFace_IsLeftOutWithAWarning(){
            List<string> warnings = new();
            List<BakedQuad> quads = Bake("{\"elements\": [{\"from\": [0,0,8], \"to\": [16,16,8], " +
                                         "\"faces\": {\"up\": {}, \"north\": {}}}]}", warnings);
            Assert.AreEqual(1, quads.Count, "the plane's top is a line");
            Assert.AreEqual(QuadDrawCondition.Backward, quads[0].Face);
            Assert.AreEqual(1, warnings.Count);
            StringAssert.Contains("zero area", warnings[0]);
        }

        [Test]
        public void InnerFaces_FlushAgainstABoxThatCoversThem_AreDropped(){
            const string all = "\"faces\": {\"up\": {}, \"down\": {}, \"south\": {}, \"north\": {}, \"west\": {}, \"east\": {}}";
            // Two stacked half blocks: the faces between them go, the outside stays
            List<BakedQuad> stacked = Bake("{\"elements\": [" +
                                           $"{{\"from\": [0,0,0], \"to\": [16,8,16], {all}}}, " +
                                           $"{{\"from\": [0,8,0], \"to\": [16,16,16], {all}}}]}}");
            Assert.AreEqual(10, stacked.Count);
            Assert.IsFalse(stacked.Exists(q => q.Face == QuadDrawCondition.Up && q.Quad.position00.y < 0.75f));
            Assert.IsFalse(stacked.Exists(q => q.Face == QuadDrawCondition.Down && q.Quad.position00.y > 0.25f));

            // A smaller box on top: its bottom is covered, the big box's top is not
            List<BakedQuad> post = Bake("{\"elements\": [" +
                                        $"{{\"from\": [0,0,0], \"to\": [16,8,16], {all}}}, " +
                                        $"{{\"from\": [4,8,4], \"to\": [12,16,12], {all}}}]}}");
            Assert.AreEqual(11, post.Count);
            Assert.IsTrue(post.Exists(q => q.Face == QuadDrawCondition.Up && math.abs(q.Quad.position00.y - 0.5f) < Tolerance));
            Assert.IsFalse(post.Exists(q => q.Face == QuadDrawCondition.Down && q.Quad.position00.y > 0.25f));

            // A turned box never covers or is covered
            List<BakedQuad> turned = Bake("{\"elements\": [" +
                                          $"{{\"from\": [0,0,0], \"to\": [16,8,16], {all}}}, " +
                                          "{\"from\": [0,8,0], \"to\": [16,16,16], \"rotation\": {\"origin\": [8,8,8], " +
                                          $"\"axis\": \"y\", \"angle\": 22.5}}, {all}}}]}}");
            Assert.AreEqual(12, turned.Count);
        }

        [Test]
        public void Uv_RectRotationAndFlip_LandOnTheRightCorners(){
            static QuadDef Up(string face){
                return Bake("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"up\": " + face + "}}]}")[0].Quad;
            }

            // up: (x, z) is the tile's (u, v); a rect maps the face's corners to the rect's corners
            QuadDef rect = Up("{\"uv\": [4, 4, 8, 12]}");
            Assert.AreEqual(new float2(4, 4), UvAt(rect, new float3(0, 16, 0)));
            Assert.AreEqual(new float2(8, 12), UvAt(rect, new float3(16, 16, 16)));
            Assert.AreEqual(new float2(8, 4), UvAt(rect, new float3(16, 16, 0)));

            // rotation 90 turns the tile clockwise on the face: (s, t) → (1 − t, s)
            QuadDef turned = Up("{\"uv\": [4, 4, 8, 12], \"rotation\": 90}");
            Assert.AreEqual(new float2(8, 4), UvAt(turned, new float3(0, 16, 0)));
            Assert.AreEqual(new float2(4, 12), UvAt(turned, new float3(16, 16, 16)));
            QuadDef half = Up("{\"rotation\": 180}");
            Assert.AreEqual(new float2(16, 16), UvAt(half, new float3(0, 16, 0)));

            // a reversed rect mirrors the tile
            QuadDef flipped = Up("{\"uv\": [16, 0, 0, 16]}");
            Assert.AreEqual(new float2(16, 0), UvAt(flipped, new float3(0, 16, 0)));
            Assert.AreEqual(new float2(0, 16), UvAt(flipped, new float3(16, 16, 16)));
        }

        [Test]
        public void Uv_WithoutARect_ShowsThePartOfTheTileAtTheBoxsPlace(){
            List<BakedQuad> quads = Bake("{\"elements\": [{\"from\": [2,0,0], \"to\": [10,8,16], " +
                                         "\"faces\": {\"south\": {}, \"north\": {}, \"up\": {}}}]}");
            QuadDef south = quads.Find(q => q.Face == QuadDrawCondition.Forward).Quad;
            QuadDef north = quads.Find(q => q.Face == QuadDrawCondition.Backward).Quad;
            QuadDef up = quads.Find(q => q.Face == QuadDrawCondition.Up).Quad;
            // seen from outside, the tile's left edge is at the viewer's left: south runs from x = 16 down
            Assert.AreEqual(new float2(14, 0), UvAt(south, new float3(2, 0, 16)));
            Assert.AreEqual(new float2(6, 8), UvAt(south, new float3(10, 8, 16)));
            Assert.AreEqual(new float2(2, 0), UvAt(north, new float3(2, 0, 0)));
            Assert.AreEqual(new float2(10, 8), UvAt(north, new float3(10, 8, 0)));
            Assert.AreEqual(new float2(2, 0), UvAt(up, new float3(2, 8, 0)));
        }

        [Test]
        public void ElementRotation_TurnsAboutTheOrigin_RescaleStretchesTheOtherAxes(){
            const string plane = "{\"elements\": [{\"from\": [0,0,8], \"to\": [16,16,8], \"rotation\": " +
                                 "{\"origin\": [8,8,8], \"axis\": \"y\", \"angle\": 45{0}}, \"faces\": {\"north\": {}}}]}";
            QuadDef turned = Bake(plane.Replace("{0}", ""))[0].Quad;
            float d = 8f * math.cos(math.radians(45f));
            // the north face's first corner is the box's (from.x, from.y, from.z)
            Assert.IsTrue(math.all(math.abs(turned.position00 - new float3(8f - d, 0f, 8f + d) / 16f) < Tolerance),
                $"{turned.position00}");

            QuadDef rescaled = Bake(plane.Replace("{0}", ", \"rescale\": true"))[0].Quad;
            Assert.IsTrue(math.all(math.abs(rescaled.position00 - new float3(0f, 0f, 1f)) < Tolerance),
                $"rescaled to the block diagonal: {rescaled.position00}");
            Assert.AreEqual(0f, rescaled.position01.y - 1f, Tolerance, "the rotation axis is not stretched");
        }

        [Test]
        public void ElementRotation_List_TurnsInTheOrderWritten(){
            const string x = "{\"origin\": [0,0,0], \"axis\": \"x\", \"angle\": 30}", z = "{\"origin\": [8,0,0], \"axis\": \"z\", \"angle\": 60}";
            const string box = "{\"elements\": [{\"from\": [4,0,0], \"to\": [12,8,8], \"rotation\": ROT, \"faces\": {\"up\": {}}}]}";
            float3 p = new(4f, 8f, 0f); // the up face's first corner
            float3 Turn(float3 q, float3 origin, float3 axis, float degrees) => math.mul(quaternion.AxisAngle(axis, math.radians(degrees)), q - origin) + origin;
            float3 xz = Turn(Turn(p, float3.zero, new float3(1, 0, 0), 30f), new float3(8, 0, 0), new float3(0, 0, 1), 60f) / 16f;
            float3 zx = Turn(Turn(p, new float3(8, 0, 0), new float3(0, 0, 1), 60f), float3.zero, new float3(1, 0, 0), 30f) / 16f;
            Assert.Less(math.distance(xz, Bake(box.Replace("ROT", $"[{x}, {z}]"))[0].Quad.position00), Tolerance);
            Assert.Less(math.distance(zx, Bake(box.Replace("ROT", $"[{z}, {x}]"))[0].Quad.position00), Tolerance);
            Assert.AreEqual(Bake(box.Replace("ROT", x))[0].Quad.position00, Bake(box.Replace("ROT", $"[{x}]"))[0].Quad.position00, "a list of one");
        }

        #endregion

        #region Flags

        [Test]
        public void QuadFlags_EncodeGlowEmissionAndAo(){
            Assert.AreEqual(0u, QuadFlags.Make(0, 0, true), "a plain face is all zero, like a quad without flags");
            uint flags = QuadFlags.Make(200, 12, false);
            Assert.AreEqual(200, QuadFlags.Glow(flags));
            Assert.AreEqual(12, QuadFlags.LightEmission(flags));
            Assert.IsFalse(QuadFlags.AmbientOcclusion(flags));
            Assert.AreEqual(200u | (12u << QuadFlags.EmissionShift) | QuadFlags.NoAo, flags);
            Assert.AreEqual(0u, QuadFlags.GlowMask & (15u << QuadFlags.EmissionShift), "glow and emission do not overlap");
            Assert.AreEqual(0u, QuadFlags.NoAo & ((15u << QuadFlags.EmissionShift) | QuadFlags.GlowMask));
        }

        [Test]
        public void FaceFlags_ComeFromTheFaceAndTheModelDefault(){
            List<BakedQuad> quads = Bake("{\"ambientocclusion\": false, \"elements\": [{\"from\": [6,0,6], \"to\": [10,6,10], " +
                                         "\"faces\": {\"up\": {\"glow\": 220, \"light_emission\": 9}, \"south\": {\"ao\": true}, \"north\": {}}}]}");
            QuadDef up = quads.Find(q => q.Face == QuadDrawCondition.Up).Quad;
            QuadDef south = quads.Find(q => q.Face == QuadDrawCondition.Forward).Quad;
            QuadDef north = quads.Find(q => q.Face == QuadDrawCondition.Backward).Quad;
            Assert.AreEqual(220, QuadFlags.Glow(up.flags));
            Assert.AreEqual(9, QuadFlags.LightEmission(up.flags));
            Assert.IsFalse(QuadFlags.AmbientOcclusion(up.flags), "the model's default");
            Assert.IsTrue(QuadFlags.AmbientOcclusion(south.flags), "the face's own ao");
            Assert.AreEqual(QuadFlags.NoAo, north.flags);
        }

        /// <summary>
        ///     The baker switches ambient occlusion off for a quad whose normal, up and right all cut to zero, because its eight
        ///     lookups would all hit its own voxel; every other quad keeps what its model says. Which quads these are follows
        ///     from the float values: an axis that rounding leaves just under 1 cuts to zero as well.
        /// </summary>
        [Test]
        public void AmbientOcclusion_IsOffForQuadsWithoutANeighbourStep(){
            const string box = "{\"elements\": [{\"from\": [4,4,4], \"to\": [12,12,12], \"rotation\": [ROT], \"faces\": {\"up\": {}, \"south\": {}, \"west\": {}}}]}";
            const string x = "{\"origin\": [8,8,8], \"axis\": \"x\", \"angle\": 30}", y = "{\"origin\": [8,8,8], \"axis\": \"y\", \"angle\": 40}",
                z = "{\"origin\": [8,8,8], \"axis\": \"z\", \"angle\": 20}";
            Assert.IsTrue(Bake(box.Replace("ROT", $"{x}, {y}, {z}")).TrueForAll(b => !QuadFlags.AmbientOcclusion(b.Quad.flags)), "tilted on every axis");
            Assert.IsTrue(Bake(box.Replace("ROT", y)).TrueForAll(b => QuadFlags.AmbientOcclusion(b.Quad.flags)), "turned about the vertical axis");
            Assert.IsTrue(Bake(box.Replace("ROT", "")).TrueForAll(b => QuadFlags.AmbientOcclusion(b.Quad.flags)), "unturned");

            int off = 0, on = 0;
            foreach (TextAsset asset in Resources.LoadAll<TextAsset>(ModelPath.TrimEnd('/'))){
                if (asset.text.Contains("\"ao\"") || asset.text.Contains("\"ambientocclusion\"")) continue; // the model switches some off itself
                foreach (BakedQuad b in VoxelModel.Parse(asset.text, asset.name).Bake()){
                    QuadDef q = b.Quad;
                    bool steps = math.any((int3)q.normal != 0) || math.any((int3)q.up != 0) || math.any((int3)q.right != 0);
                    Assert.AreEqual(steps, QuadFlags.AmbientOcclusion(q.flags), $"{asset.name} {b.Face}: normal {q.normal}, up {q.up}, right {q.right}");
                    if (steps) on++;
                    else off++;
                }
            }

            Assert.Greater(off, 100, "the stones and crystals");
            Assert.Greater(on, 100, "cubes, crosses and other upright shapes");
        }

        #endregion

        /// <summary>
        ///     A horizontal face across the whole block at a height inside it (a snow layer's or a slab's top, a turned
        ///     plane) is inset; faces on the block's boundary, upright faces and small parts are not.
        /// </summary>
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,2,16], \"faces\": {\"up\": {}}}]}", true)]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,8,16], \"faces\": {\"down\": {}}}]}", false)]
        [TestCase("{\"elements\": [{\"from\": [0,8,0], \"to\": [16,16,16], \"faces\": {\"down\": {}}}]}", true)]
        [TestCase("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"up\": {}}}]}", false)]
        [TestCase("{\"elements\": [{\"from\": [7,0,7], \"to\": [9,10,9], \"faces\": {\"up\": {}}}]}", false)]
        [TestCase("{\"elements\": [{\"from\": [0,0,1], \"to\": [16,16,1], \"faces\": {\"south\": {}}}]}", false)]
        public void InsetFlag_MarksHorizontalFacesAcrossTheBlockInsideIt(string json, bool inset){
            List<BakedQuad> quads = Bake(json);
            Assert.AreEqual(1, quads.Count);
            Assert.AreEqual(inset, QuadFlags.IsInset(quads[0].Quad.flags));
            Assert.AreEqual(QuadFlags.Inset, QuadFlags.Make(0, 0, true) | QuadFlags.Inset, "the inset bit is its own");
            Assert.AreEqual(0u, QuadFlags.Inset & (QuadFlags.NoAo | QuadFlags.GlowMask | (15u << QuadFlags.EmissionShift)));
        }

        /// <summary>
        ///     One unturned box on the floor across the block with all faces has a floor height (a layer 2,
        ///     a slab 8, a cube 16); other models none. A model stretched n times stands n times as high, its side's tile
        ///     part following the height.
        /// </summary>
        [Test]
        public void FloorHeight_AndStretched_FollowTheBox(){
            Assert.AreEqual(2, VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + "Layer").text, "Layer").FloorHeight);
            Assert.AreEqual(8, VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + "Half").text, "Half").FloorHeight);
            Assert.AreEqual(16, VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + "Cube").text, "Cube").FloorHeight);
            foreach (string name in new[]{ "Torch", "Cross", "Flat", "SeaPickle1" })
                Assert.AreEqual(0, VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + name).text, name).FloorHeight, name);
            Assert.AreEqual(0, VoxelModel.Parse("{\"elements\": [{\"from\": [0,0,0], \"to\": [16,4,16], \"faces\": {\"up\": {}}}]}", "open").FloorHeight,
                "a box with a missing face");

            VoxelModel layer = VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + "Layer").text, "Layer");
            for (int n = 1; n <= 8; n++){
                VoxelModel stretched = layer.Stretched(n);
                Assert.AreEqual(2 * n, stretched.FloorHeight, $"{n} layers");
                List<BakedQuad> quads = stretched.Bake();
                QuadDef top = quads.Single(q => q.Face == QuadDrawCondition.Up).Quad;
                Assert.AreEqual(n / 8f, top.position00.y, 1e-6f, $"{n} layers: the top");
                Assert.AreEqual(n < 8, QuadFlags.IsInset(top.flags), $"{n} layers: inset until the top reaches the block's");
                QuadDef side = quads.Single(q => q.Face == QuadDrawCondition.Forward).Quad;
                float vMax = math.max(math.max(side.uv00.y, side.uv01.y), math.max(side.uv02.y, side.uv03.y));
                Assert.AreEqual(n / 8f, vMax, 1e-6f, $"{n} layers: the side shows the tile up to its height");
            }
        }

        /// <summary>
        ///     The stairs model: a lower half and an upper quarter at the back (−z), 11 quads. Only the step's top (inset,
        ///     across the block under the upper quarter, as a slab's top) and the riser are drawn always; every face on the
        ///     block's boundary is culled by its side, the upper quarter's floor is dropped, and the sides show the part
        ///     of the tile at their height. Not a floor box, so it hides no neighbour face by height.
        /// </summary>
        [Test]
        public void StairsModel_IsALowerHalfAndAnUpperBackQuarter(){
            VoxelModel stairs = VoxelModel.Parse(Resources.Load<TextAsset>(ModelPath + "Stairs").text, "Stairs");
            List<string> warnings = new();
            List<BakedQuad> quads = stairs.Bake(warnings);
            Assert.IsEmpty(warnings, string.Join("\n", warnings));
            Assert.AreEqual(11, quads.Count, "6 faces of the lower half, 5 of the upper quarter");
            Assert.AreEqual(0, stairs.FloorHeight);
            Assert.AreEqual(1f, stairs.Top, 1e-6f);

            List<BakedQuad> always = quads.Where(q => q.Condition == QuadDrawCondition.Always).ToList();
            Assert.AreEqual(2, always.Count, "the step's top and the riser");
            QuadDef step = always.Single(q => q.Face == QuadDrawCondition.Up).Quad;
            Assert.AreEqual(0.5f, step.position00.y, 1e-6f);
            Assert.IsTrue(QuadFlags.IsInset(step.flags), "the step's top is inset like a slab's");
            QuadDef riser = always.Single(q => q.Face == QuadDrawCondition.Forward).Quad;
            Assert.AreEqual(0.5f, riser.position00.z, 1e-6f, "the riser stands in the middle of the block");
            Assert.AreEqual(0.5f, math.min(math.min(riser.position00.y, riser.position01.y), math.min(riser.position02.y, riser.position03.y)), 1e-6f);
            Assert.AreEqual(0u, riser.flags);

            foreach (BakedQuad q in quads.Where(q => q.Condition != QuadDrawCondition.Always))
                Assert.AreEqual(q.Face, q.Condition, "a face on the boundary is culled by its own side");
            Assert.AreEqual(1, quads.Count(q => q.Face == QuadDrawCondition.Down), "the upper quarter's floor is dropped");
            Assert.AreEqual(2, quads.Count(q => q.Condition == QuadDrawCondition.Up || q.Condition == QuadDrawCondition.Forward),
                "the upper quarter's top and the step's front");
            Assert.AreEqual(2, quads.Count(q => q.Condition == QuadDrawCondition.Backward), "the back, lower and upper");
            Assert.AreEqual(2, quads.Count(q => q.Condition == QuadDrawCondition.Left));
            Assert.AreEqual(2, quads.Count(q => q.Condition == QuadDrawCondition.Right));

            // The upper quarter's side shows the tile's upper half, the lower half's side its lower half
            foreach (BakedQuad q in quads.Where(q => q.Condition == QuadDrawCondition.Left)){
                float yMin = math.min(math.min(q.Quad.position00.y, q.Quad.position01.y), math.min(q.Quad.position02.y, q.Quad.position03.y));
                float vMin = math.min(math.min(q.Quad.uv00.y, q.Quad.uv01.y), math.min(q.Quad.uv02.y, q.Quad.uv03.y));
                Assert.AreEqual(yMin, vMin, 1e-6f, "the side's tile part follows its height");
            }
        }

        #region Registry

        [Test]
        public void Registry_RandomRotation_AppendsTheThreeQuarterTurnsOfTheAlwaysQuads(){
            VoxelDataPackage package = _fixtures.CreatePackage(RegistryTestFixtures.Prefix);
            Texture2D tex = _fixtures.CreateTexture("Tex", new Color32(10, 20, 30, 255));
            TextAsset model = _fixtures.CreateModel("Pickle", "{\"random_rotation\": true, \"elements\": [" +
                                                              "{\"from\": [2,0,3], \"to\": [6,6,7], \"faces\": {\"up\": {\"glow\": 200}, \"south\": {}}}, " +
                                                              "{\"from\": [0,0,0], \"to\": [16,16,16], \"faces\": {\"down\": {\"cullface\": \"down\"}}}]}");
            Voxel pickle = _fixtures.CreateVoxel("Pickle", package, model, tex, MeshLayer.Foliage, false);
            Voxel plain = _fixtures.CreateVoxel("Plain", package, _fixtures.CreateQuadModel(), tex);
            VoxelRegistry registry = _fixtures.CreateVoxelRegistry(pickle, plain);
            _disposables.Add(registry);

            Voxel.VoxelDef def = registry.GetVoxelGenData().GetRenderDef(registry.GetIdOrThrow("std:Pickle"));
            Assert.IsTrue(def.RandomRotation);
            Assert.AreEqual(2u, def.Always.y, "the range counts one set");
            Assert.AreEqual(1u, def.Down.y);
            Assert.IsFalse(registry.GetVoxelGenData().GetRenderDef(registry.GetIdOrThrow("std:Plain")).RandomRotation);

            int3x3 quarter = new(0, 0, 1, 0, 1, 0, -1, 0, 0);
            int3x3 turn = int3x3.identity;
            for (int k = 0; k < 4; k++){
                for (int i = 0; i < 2; i++){
                    QuadDef first = registry.QuadArray[registry.QuadTexPairs[(int)def.Always.x + i] & 0xFFFF];
                    uint pair = registry.QuadTexPairs[(int)(def.Always.x + k * def.Always.y) + i];
                    QuadDef expected = QuadRegistry.Rotate(first, turn);
                    Assert.IsTrue(SameQuad(expected, registry.QuadArray[pair & 0xFFFF], 1e-5f), $"turn {k} quad {i}");
                    Assert.AreEqual(first.flags, registry.QuadArray[pair & 0xFFFF].flags, "the flags turn along");
                }

                turn = math.mul(quarter, turn);
            }

            Assert.AreEqual(def.Always.x + 4 * def.Always.y, def.Down.x, "the cull ranges follow the four sets");
        }

        [Test]
        public void Registry_NamedTextureSlots_PickTheTexture_AnEmptySlotWarns(){
            VoxelDataPackage package = _fixtures.CreatePackage(RegistryTestFixtures.Prefix);
            Texture2D all = _fixtures.CreateTexture("All", new Color32(10, 20, 30, 255));
            Texture2D tip = _fixtures.CreateTexture("Tip", new Color32(200, 220, 90, 255));
            TextAsset model = _fixtures.CreateModel("Slots", "{\"elements\": [{\"from\": [0,0,0], \"to\": [16,16,16], " +
                                                             "\"faces\": {\"up\": {\"texture\": \"#tip\"}, \"south\": {}, \"north\": {\"texture\": \"#missing\"}}}]}");
            Voxel voxel = _fixtures.CreateVoxel("Slots", package, model, all);
            voxel.textureSlots = new[]{ new VoxelTextureSlot{ name = "tip", texture = tip } };

            LogAssert.Expect(LogType.Warning, new Regex("Slots.*'#missing'"));
            VoxelRegistry registry = _fixtures.CreateVoxelRegistry(voxel);
            _disposables.Add(registry);

            Voxel.VoxelDef def = registry.GetVoxelGenData().GetRenderDef(registry.GetIdOrThrow("std:Slots"));
            Assert.AreEqual(2u, def.Always.y, "the face with an empty slot is not drawn");
            Assert.IsTrue(registry.TryGetTextureIndex(tip, MeshLayer.Solid, out ushort tipId));
            Assert.IsTrue(registry.TryGetTextureIndex(all, MeshLayer.Solid, out ushort allId));
            Assert.AreEqual(tipId, (ushort)(registry.QuadTexPairs[(int)def.Always.x] >> 16), "up: the named slot");
            Assert.AreEqual(allId, (ushort)(registry.QuadTexPairs[(int)def.Always.x + 1] >> 16), "south: by mode");
        }

        /// <summary>
        ///     A model for the liquid replaces the quads of every in-liquid variant, turned like its dry form, and leaves the
        ///     dry form alone; the pick box follows each model and ends at the block's top where the model asks for it.
        /// </summary>
        [Test]
        public void Registry_InLiquidModel_IsDrawnInsideTheLiquidOnly(){
            VoxelDataPackage package = _fixtures.CreatePackage(RegistryTestFixtures.Prefix);
            Texture2D tex = _fixtures.CreateTexture("Tex", new Color32(10, 20, 30, 255));
            Texture2D stems = _fixtures.CreateTexture("Stems", new Color32(200, 220, 90, 255));
            Voxel water = _fixtures.CreateVoxel("Water", package, _fixtures.CreateQuadModel(), tex, MeshLayer.Transparent, false);
            water.category = VoxelCategory.Liquids;
            Voxel plant = _fixtures.CreateVoxel("Plant", package, _fixtures.CreateModel("Leaves", "{\"pick_in_block\": true, \"elements\": [" +
                "{\"from\": [0,0,4], \"to\": [16,32,4], \"faces\": {\"north\": {}, \"south\": {}}}]}"), tex, MeshLayer.Foliage, false);
            plant.facing = VoxelFacing.Horizontal;
            plant.inLiquid = water;
            plant.inLiquidModel = _fixtures.CreateModel("Stems", "{\"elements\": [{\"from\": [0,0,2], \"to\": [16,8,2], \"faces\": {\"south\": {\"texture\": \"#stems\"}}}]}");
            plant.textureSlots = new[]{ new VoxelTextureSlot{ name = "stems", texture = stems } };
            VoxelRegistry registry = _fixtures.CreateVoxelRegistry(water, plant);
            _disposables.Add(registry);

            Assert.IsTrue(registry.TryGetTextureIndex(stems, MeshLayer.Foliage, out ushort stemsId));
            ushort plantId = registry.GetIdOrThrow("std:Plant");
            int count = 0;
            foreach (byte orientation in Enumerable.Range(0, VoxelOrientation.Count(plant.facing, false)).Select(i => VoxelOrientation.AtIndex(plant.facing, false, i))){
                ushort dry = registry.VariantOf(plantId, orientation), wet = registry.InLiquidOf(dry);
                Voxel.VoxelDef dryDef = registry.GetVoxelGenData().GetRenderDef(dry), wetDef = registry.GetVoxelGenData().GetRenderDef(wet);
                Assert.AreEqual(2u, dryDef.Always.y, $"dry, orientation {orientation}");
                Assert.AreEqual(1u, wetDef.Always.y, $"in water, orientation {orientation}");
                uint pair = registry.QuadTexPairs[(int)wetDef.Always.x];
                Assert.AreEqual(stemsId, (ushort)(pair >> 16), "the slot the liquid's model names");
                int3x3 rotation = VoxelOrientation.Rotation(plant.facing, orientation);
                Assert.Less(math.distance(math.mul((float3x3)rotation, new float3(0, 0, 1)), registry.QuadArray[pair & 0xFFFF].normal), 1e-4f, "turned like the dry form");
                Assert.AreEqual(1f, registry.TargetOf(dry).Max.y, 1e-4f, "two blocks drawn, one targeted");
                Assert.AreEqual(0.5f, registry.TargetOf(wet).Max.y, 1e-4f, "the box of its own model");
                count++;
            }

            Assert.AreEqual(4, count, "four facings");
        }

        [Test]
        public void Registry_VoxelWithoutAModel_LogsAndDrawsNothing(){
            VoxelDataPackage package = _fixtures.CreatePackage(RegistryTestFixtures.Prefix);
            Texture2D tex = _fixtures.CreateTexture("Tex", new Color32(10, 20, 30, 255));
            Voxel none = _fixtures.CreateVoxel("NoModel", package, null, tex);
            Voxel broken = _fixtures.CreateVoxel("Broken", package, _fixtures.CreateModel("BrokenModel", "{\"elements\": 3}"), tex);

            LogAssert.Expect(LogType.Error, new Regex("NoModel.*no model"));
            LogAssert.Expect(LogType.Error, new Regex("BrokenModel.*'elements' must be a list"));
            VoxelRegistry registry = _fixtures.CreateVoxelRegistry(none, broken);
            _disposables.Add(registry);

            foreach (string name in new[]{ "std:NoModel", "std:Broken" }){
                Voxel.VoxelDef def = registry.GetVoxelGenData().GetRenderDef(registry.GetIdOrThrow(name));
                Assert.AreEqual(0u, def.Always.y + def.Up.y + def.Down.y + def.Front.y + def.Back.y + def.Left.y + def.Right.y, name);
                Assert.IsFalse(def.HidesNeighbourFaces, name);
            }
        }

        /// <summary>A broken model for the liquid costs only the in-liquid form; one without a liquid is reported and not used.</summary>
        [Test]
        public void Registry_BrokenOrUnusedInLiquidModel_IsReportedAndLeavesTheDryFormAlone(){
            VoxelDataPackage package = _fixtures.CreatePackage(RegistryTestFixtures.Prefix);
            Texture2D tex = _fixtures.CreateTexture("Tex", new Color32(10, 20, 30, 255));
            Voxel water = _fixtures.CreateVoxel("Water", package, _fixtures.CreateQuadModel(), tex, MeshLayer.Transparent, false);
            water.category = VoxelCategory.Liquids;
            Voxel broken = _fixtures.CreateVoxel("Broken", package, _fixtures.CreateQuadModel(), tex, MeshLayer.Foliage, false);
            broken.inLiquid = water;
            broken.inLiquidModel = _fixtures.CreateModel("BrokenModel", "{\"elements\": 3}");
            Voxel dryOnly = _fixtures.CreateVoxel("DryOnly", package, _fixtures.CreateQuadModel(), tex, MeshLayer.Foliage, false);
            dryOnly.inLiquidModel = _fixtures.CreateQuadModel("Unused");

            LogAssert.Expect(LogType.Warning, new Regex("DryOnly.*names none; the model is not used"));
            LogAssert.Expect(LogType.Error, new Regex("BrokenModel.*'Broken'.*its in-liquid form is not drawn"));
            VoxelRegistry registry = _fixtures.CreateVoxelRegistry(water, broken, dryOnly);
            _disposables.Add(registry);

            ushort dry = registry.GetIdOrThrow("std:Broken");
            Assert.AreEqual(1u, registry.GetVoxelGenData().GetRenderDef(dry).Always.y, "the dry form");
            Assert.AreEqual(0u, registry.GetVoxelGenData().GetRenderDef(registry.InLiquidOf(dry)).Always.y, "the in-liquid form");
            Assert.AreEqual(1u, registry.GetVoxelGenData().GetRenderDef(registry.GetIdOrThrow("std:DryOnly")).Always.y, "a voxel without a liquid");
        }

        #endregion
    }
}
