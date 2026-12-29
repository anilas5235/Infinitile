using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Flora;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>The template plants (§11.5): the file format, the validator, the flattening and the Burst shape.</summary>
    [Category(TestAreas.Flora)]
    public class PlantTemplateTests{
        /// <summary>A small oak: a trunk 5 high, a crown of 5 × 5, a lying branch along x, a trunk band of layers 1–2.</summary>
        internal const string OakJson = @"{
  ""formatVersion"": 1, ""kind"": ""template"", ""name"": ""TestOak_A"",
  ""size"": [5, 7, 5], ""anchor"": [2, 2], ""ground"": 0, ""band"": [1, 2], ""trunk"": [[0, 0]],
  ""palette"": [""std:LogOak"", ""std:Leaves"", ""std:LogOak#x""],
  ""layers"": [
    [""....."", ""....."", ""..0.."", ""....."", "".....""],
    [""....."", ""....."", ""..0.."", ""....."", "".....""],
    [""....."", ""....."", ""..0.."", ""....."", "".....""],
    [""11111"", ""11111"", ""11021"", ""11111"", ""11111""],
    [""11111"", ""11111"", ""11011"", ""11111"", ""11111""],
    [""....."", "".111."", "".111."", "".111."", "".....""],
    [""....."", ""....."", ""..1.."", ""....."", "".....""]
  ]
}";

        internal const string OakSetJson = @"{
  ""formatVersion"": 1, ""kind"": ""set"", ""name"": ""TestOak"",
  ""templates"": [{""file"": ""TestOak_A"", ""weight"": 1}],
  ""holeChance"": 0.2, ""bumpChance"": 0.1, ""hangChance"": 0.05,
  ""band"": [-1, 2], ""ground"": ""near"", ""spacing"": 3
}";

        private static PlantTemplate Oak(){
            List<string> errors = new();
            PlantTemplate t = PlantTemplate.Parse(OakJson, "TestOak_A", errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            return t;
        }

        private static PlantTemplateSet OakSet(){
            List<string> errors = new();
            PlantTemplateSet s = PlantTemplateSet.Parse(OakSetJson, "TestOak.set", errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            return s;
        }

        // ── format ───────────────────────────────────────────────────────────

        [Test]
        public void Template_RoundTripsThroughJson(){
            PlantTemplate a = Oak();
            string json = a.ToJson();
            List<string> errors = new();
            PlantTemplate b = PlantTemplate.Parse(json, "again", errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            Assert.AreEqual((a.Name, a.SizeX, a.SizeY, a.SizeZ, a.AnchorX, a.AnchorZ, a.Ground, a.BandFrom, a.BandTo),
                (b.Name, b.SizeX, b.SizeY, b.SizeZ, b.AnchorX, b.AnchorZ, b.Ground, b.BandFrom, b.BandTo));
            CollectionAssert.AreEqual(a.Palette, b.Palette);
            CollectionAssert.AreEqual(a.Cells, b.Cells);
            CollectionAssert.AreEqual(a.Trunk, b.Trunk);
            Assert.AreEqual(json, b.ToJson(), "writing is stable");
            Assert.AreEqual(5, Enumerable.Range(0, a.SizeY).Count(y => a.CellAt(2, y, 2) == 1), "the trunk column holds 5 logs");
        }

        [Test]
        public void Set_RoundTripsThroughJson(){
            PlantTemplateSet a = OakSet();
            List<string> errors = new();
            PlantTemplateSet b = PlantTemplateSet.Parse(a.ToJson(), "again", errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            Assert.AreEqual(a.ToJson(), b.ToJson());
            Assert.AreEqual((-1, 2, 3, false), (b.BandMin, b.BandMax, b.Spacing, b.Level));
            Assert.AreEqual(1, b.Templates.Count);
        }

        [Test]
        public void Set_WaterGround_RoundTripsAndBuildsTheLowestLayer(){
            List<string> errors = new();
            PlantTemplateSet s = PlantTemplateSet.Parse(OakSetJson.Replace("\"near\"", "\"water\""), "TestFloat.set", errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            Assert.IsTrue(s.Water);
            Assert.IsFalse(s.Level);
            PlantTemplateSet again = PlantTemplateSet.Parse(s.ToJson(), "again", errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            Assert.IsTrue(again.Water, "\"water\" is written back");

            PlantTemplate oak = PlantTemplate.Parse(OakJson.Replace("\"ground\": 0", "\"ground\": 3"), "TestOak_A", errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            PlantTemplateConfig cfg = Flatten(s, new Ids(), out TemplateSetDef def, oak);
            Assert.AreEqual(1, def.Water);
            Assert.AreEqual(-3, cfg.Templates[0].Bottom, "three layers lie below the ground layer");
            cfg.Dispose();
        }

        [Test]
        public void Parse_ReportsBadFiles(){
            List<string> errors = new();
            Assert.IsNull(PlantTemplate.Parse(OakJson.Replace("\"..0..\", \".....\", \".....\"]", "\"..0.\", \".....\", \".....\"]"), "short", errors));
            Assert.IsNotEmpty(errors, "a short row");
            errors.Clear();
            Assert.IsNull(PlantTemplate.Parse(OakJson.Replace("\"11021\"", "\"11091\""), "index", errors));
            StringAssert.Contains("not a palette index", string.Join("\n", errors));
            errors.Clear();
            Assert.IsNull(PlantTemplate.Parse(OakJson.Replace("\"formatVersion\": 1", "\"formatVersion\": 2"), "version", errors));
            Assert.IsNotEmpty(errors, "a newer format");
            errors.Clear();
            Assert.IsNull(PlantTemplateSet.Parse(OakSetJson.Replace("\"near\"", "\"steep\""), "ground", errors));
            Assert.IsNotEmpty(errors, "an unknown ground rule");
        }

        // ── orientations ─────────────────────────────────────────────────────

        [Test]
        public void Orient_GivesEightOrientationsAndUndoes(){
            int2 p = new(1, 2);
            HashSet<int2> seen = new();
            for (int o = 0; o < TemplateShape.Orientations; o++){
                int2 q = TemplateShape.Orient(p, o);
                seen.Add(q);
                Assert.AreEqual(p, TemplateShape.Orient(q, PlantTemplatePalette.Inverse(o)), $"orientation {o} undone");
                Assert.AreEqual(math.max(math.abs(p.x), math.abs(p.y)), math.max(math.abs(q.x), math.abs(q.y)), "the reach stays");
            }

            Assert.AreEqual(8, seen.Count);
            Assert.AreEqual(new int2(1, 0), TemplateShape.Orient(new int2(0, 1), 1), "a quarter turn takes +z to +x");
            Assert.AreEqual(new int2(-1, 0), TemplateShape.Orient(new int2(1, 0), 4), "the mirror flips x");
        }

        [Test]
        public void Turn_FollowsTheOffsets(){
            int2[] front ={ new(0, 1), new(1, 0), new(0, -1), new(-1, 0) };
            for (int o = 0; o < TemplateShape.Orientations; o++){
                for (int f = 0; f < 4; f++){
                    byte turned = PlantTemplatePalette.Turn(VoxelFacing.Horizontal, VoxelOrientation.Make(f, false), o);
                    Assert.AreEqual(TemplateShape.Orient(front[f], o), front[turned & VoxelOrientation.FacingMask], $"front {f}, orientation {o}");
                    byte back = PlantTemplatePalette.Turn(VoxelFacing.Horizontal, turned, PlantTemplatePalette.Inverse(o));
                    Assert.AreEqual(f, back & VoxelOrientation.FacingMask, "the turn is undone");
                }

                byte x = PlantTemplatePalette.Turn(VoxelFacing.Axis, VoxelOrientation.AxisX, o);
                Assert.AreEqual((o & 1) != 0 ? VoxelOrientation.AxisZ : VoxelOrientation.AxisX, x, $"a lying log, orientation {o}");
                Assert.AreEqual(VoxelOrientation.AxisY, PlantTemplatePalette.Turn(VoxelFacing.Axis, VoxelOrientation.AxisY, o), "an upright log stays");
                Assert.AreEqual(VoxelOrientation.FrontPosY, PlantTemplatePalette.Turn(VoxelFacing.Full, VoxelOrientation.FrontPosY, o), "up stays");
            }

            Assert.IsTrue(PlantTemplatePalette.TryOrientation(VoxelFacing.Axis, "x", out byte axis) && axis == VoxelOrientation.AxisX);
            Assert.IsTrue(PlantTemplatePalette.TryOrientation(VoxelFacing.Horizontal, "-z", out byte front2) && front2 == VoxelOrientation.FrontNegZ);
            Assert.IsFalse(PlantTemplatePalette.TryOrientation(VoxelFacing.None, "x", out _), "a voxel without orientations cannot turn");
            Assert.IsFalse(PlantTemplatePalette.TryOrientation(VoxelFacing.Horizontal, "+y", out _), "a horizontal voxel cannot face up");
        }

        // ── validator ────────────────────────────────────────────────────────

        private static Voxel Fake(string name, VoxelFacing facing){
            Voxel v = ScriptableObject.CreateInstance<Voxel>();
            v.name = name;
            v.facing = facing;
            return v;
        }

        [Test]
        public void Validator_AcceptsTheOakAndRefusesBadSets(){
            Voxel log = Fake("LogOak", VoxelFacing.Axis), leaves = Fake("Leaves", VoxelFacing.None);
            Voxel Resolve(string n) => n == "std:LogOak" ? log : n == "std:Leaves" ? leaves : null;
            List<string> errors = new();
            PlantTemplateValidator.Validate(OakSet(), new[]{ Oak() }, Resolve, errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));

            PlantTemplate wide = PlantTemplate.Create("Wide", 10, 1, 1, 0, 0, 0);
            wide.Palette.Add("std:Leaves");
            wide.Cells[wide.Index(9, 0, 0)] = 1;
            PlantTemplate high = PlantTemplate.Create("High", 1, 40, 1, 0, 0, 0);
            high.Palette.Add("std:LogOak");
            high.BandFrom = 1;
            high.BandTo = 2;
            PlantTemplate unknown = PlantTemplate.Create("Unknown", 1, 1, 1, 0, 0, 0);
            unknown.Palette.Add("std:NoSuchVoxel");
            PlantTemplate turned = PlantTemplate.Create("Turned", 1, 1, 1, 0, 0, 0);
            turned.Palette.Add("std:Leaves#x");
            PlantTemplateSet set = OakSet();
            set.Spacing = 6;
            errors.Clear();
            PlantTemplateValidator.Validate(set, new[]{ wide, high, unknown, turned }, Resolve, errors);
            string all = string.Join("\n", errors);
            StringAssert.Contains("spacing 6", all);
            StringAssert.Contains("Wide: a voxel lies 9 blocks", all);
            StringAssert.Contains("High: 42 layers high", all);
            StringAssert.Contains("std:NoSuchVoxel", all);
            StringAssert.Contains("cannot be turned or mirrored", all);
        }

        // ── flattening and the Burst shape ───────────────────────────────────

        /// <summary>Local ids: every voxel by first use from 1; a turned variant is 1000 + 16 · id + orientation.</summary>
        private sealed class Ids{
            private readonly Dictionary<Voxel, ushort> _ids = new();
            public ushort Id(Voxel v) => _ids.TryGetValue(v, out ushort id) ? id : _ids[v] = (ushort)(_ids.Count + 1);
            public static ushort VariantOf(ushort id, byte o) => (ushort)(1000 + 16 * id + o);
        }

        private static PlantTemplateConfig Flatten(PlantTemplateSet set, Ids ids, out TemplateSetDef def, params PlantTemplate[] templates){
            PlantTemplateBuilder builder = new(ids.Id, Ids.VariantOf, new Dictionary<ushort, byte>());
            int index = builder.Add(set, templates);
            def = builder.Sets[index];
            return builder.ToConfig(Allocator.Temp);
        }

        private static List<FloraVoxel> Build(int wx, int wz, TemplatePick pick, in TemplateSetDef set, in PlantTemplateConfig cfg){
            NativeList<FloraVoxel> list = new(256, Allocator.Temp);
            TemplateShape.Build(wx, wz, 7u, pick, set, cfg, ref list);
            List<FloraVoxel> r = new();
            foreach (FloraVoxel v in list) r.Add(v);
            list.Dispose();
            return r;
        }

        [Test]
        public void Builder_ReachIncludesBumpsWithinTheExtent(){
            Ids ids = new();
            PlantTemplateSet set = OakSet();
            PlantTemplateConfig cfg = Flatten(set, ids, out TemplateSetDef def, Oak());
            Assert.AreEqual(3, def.Reach, "the crown reaches 2, its bumps 3");
            Assert.AreEqual(1, cfg.Templates[0].TrunkCount);
            Assert.AreEqual(1, cfg.Templates[0].ContactCount, "the trunk is the only ground contact");
            Assert.AreEqual(7, cfg.Templates[0].Top, "the top leaf lies at 6, the bump cell above it at 7");
            cfg.Dispose();

            set.BumpChance = 0f;
            cfg = Flatten(set, ids, out def, Oak());
            Assert.AreEqual(2, def.Reach, "without bumps the crown's reach");
            cfg.Dispose();

            PlantTemplate wide = PlantTemplate.Create("Wide", 17, 1, 1, 8, 0, 0);
            wide.Palette.Add("std:Leaves");
            wide.Cells[wide.Index(16, 0, 0)] = 1;
            set.BumpChance = 1f;
            cfg = Flatten(set, ids, out def, wide);
            Assert.AreEqual(PlantTemplate.MaxExtent, def.Reach, "bumps beyond the extent are left out");
            cfg.Dispose();
        }

        [Test]
        public void Build_IsDeterministicAndTurnsWithTheOrientation(){
            Ids ids = new();
            PlantTemplateSet set = OakSet();
            PlantTemplateConfig cfg = Flatten(set, ids, out TemplateSetDef def, Oak());
            TemplatePick pick = TemplateShape.Pick(120, -45, 7u, def, cfg);
            CollectionAssert.AreEqual(Build(120, -45, pick, def, cfg), Build(120, -45, pick, def, cfg), "the same anchor builds the same plant");
            Assert.AreEqual(pick, TemplateShape.Pick(120, -45, 7u, def, cfg));

            TemplateSetDef plain = def;
            plain.Hole = plain.Bump = plain.Hang = 0f;
            ushort log = ids.Id(PlantTemplateLibrary.Voxel("std:LogOak"));
            List<FloraVoxel> upright = Build(0, 0, new TemplatePick{ Orientation = 0 }, plain, cfg);
            Assert.AreEqual(Oak().Cells.Count(c => c != 0), upright.Count, "no noise: every voxel once");
            HashSet<int3> seen = new();
            for (int o = 0; o < TemplateShape.Orientations; o++){
                List<FloraVoxel> turned = Build(0, 0, new TemplatePick{ Orientation = o }, plain, cfg);
                Dictionary<int3, ushort> at = turned.ToDictionary(v => v.Offset, v => v.Voxel);
                foreach (FloraVoxel v in upright){
                    int2 xz = TemplateShape.Orient(v.Offset.xz, o);
                    Assert.IsTrue(at.TryGetValue(new int3(xz.x, v.Offset.y, xz.y), out ushort id), $"orientation {o}: voxel {v.Offset} moved");
                    if (v.Voxel == Ids.VariantOf(log, VoxelOrientation.AxisX))
                        Assert.AreEqual(Ids.VariantOf(log, (o & 1) != 0 ? VoxelOrientation.AxisZ : VoxelOrientation.AxisX), id, "the branch log turns");
                    else Assert.AreEqual(v.Voxel, id);
                }

                seen.Add(turned.First(v => v.Voxel != log && v.Offset.y == 3 && math.abs(v.Offset.x) + math.abs(v.Offset.z) == 1 &&
                                         v.Voxel >= 1000).Offset);
            }

            Assert.AreEqual(4, seen.Count, "the branch points four ways");
            cfg.Dispose();
        }

        [Test]
        public void Build_NoiseFollowsItsChances(){
            Ids ids = new();
            PlantTemplateConfig cfg = Flatten(OakSet(), ids, out TemplateSetDef def, Oak());
            ushort leaves = ids.Id(PlantTemplateLibrary.Voxel("std:Leaves"));
            TemplateSetDef holes = def;
            holes.Hole = 1f;
            holes.Bump = holes.Hang = 0f;
            int leafCount = Oak().Cells.Count(c => c == 2);
            int outer = 0;
            for (int i = 0; i < cfg.Templates[0].VoxelCount; i++) outer += cfg.Voxels[i].Outer;
            Assert.Greater(outer, 0);
            Assert.Less(outer, leafCount, "the crown has inner leaves");
            Assert.AreEqual(leafCount - outer, Build(0, 0, default, holes, cfg).Count(v => v.Voxel == leaves), "every outer leaf is a hole");

            TemplateSetDef extra = def;
            extra.Hole = 0f;
            extra.Bump = extra.Hang = 1f;
            Assert.AreEqual(leafCount + cfg.Templates[0].NoiseCount, Build(0, 0, default, extra, cfg).Count(v => v.Voxel == leaves),
                "every bump and hang cell gets a leaf");

            // Over many anchors the holes come near their chance.
            int kept = 0, total = 0;
            for (int a = 0; a < 200; a++){
                kept += Build(a * 31, a * 17, default, new TemplateSetDef{ Hole = def.Hole }, cfg).Count(v => v.Voxel == leaves);
                total += leafCount;
            }

            float holeShare = 1f - (float)kept / total;
            Assert.AreEqual(def.Hole * outer / leafCount, holeShare, .03f, "holes come with their chance among the outer leaves");
            cfg.Dispose();
        }

        [Test]
        public void Build_TrunkBandGrowsAndShrinks(){
            Ids ids = new();
            PlantTemplateConfig cfg = Flatten(OakSet(), ids, out TemplateSetDef def, Oak());
            ushort log = ids.Id(PlantTemplateLibrary.Voxel("std:LogOak"));
            TemplateSetDef plain = def;
            plain.Hole = plain.Bump = plain.Hang = 0f;
            foreach ((int band, int logs, int top) in new[]{ (0, 5, 6), (2, 7, 8), (-1, 4, 5) }){
                List<FloraVoxel> v = Build(0, 0, new TemplatePick{ Band = band }, plain, cfg);
                Assert.AreEqual(logs, v.Count(x => x.Voxel == log && x.Offset.x == 0 && x.Offset.z == 0), $"band {band}: logs in the trunk");
                Assert.AreEqual(top, v.Max(x => x.Offset.y), $"band {band}: the top");
                Assert.AreEqual(v.Count, v.Select(x => x.Offset).Distinct().Count(), $"band {band}: no cell twice");
                Assert.AreEqual(top + 1, TemplateShape.TopOffset(new TemplatePick{ Band = band }, cfg), $"band {band}: the top offset holds the bump above");
            }

            for (int a = 0; a < 64; a++){
                TemplatePick pick = TemplateShape.Pick(a * 13, a * 7, 7u, def, cfg);
                Assert.That(pick.Band, Is.InRange(-1, 2), "the band stays in the set's range");
                Assert.That(pick.Orientation, Is.InRange(0, 7));
            }

            cfg.Dispose();
        }

        /// <summary>A coral column <paramref name="blocks" /> blocks high with a coral plant on top.</summary>
        private static PlantTemplate CoralColumn(string name, int blocks){
            PlantTemplate t = PlantTemplate.Create(name, 1, blocks + 1, 1, 0, 0, 0);
            t.Palette.Add("std:CoralBlockPink");
            t.Palette.Add("std:CoralBranchPink");
            for (int y = 0; y < blocks; y++) t.Cells[t.Index(0, y, 0)] = 1;
            t.Cells[t.Index(0, blocks, 0)] = 2;
            return t;
        }

        /// <summary>
        ///     A plant too high for its limit is rolled again among the set's templates that fit, with the same draw; with
        ///     none fitting the first roll stays. Without a limit the roll is unchanged.
        /// </summary>
        [Test]
        public void Pick_RollsALowerTemplateWhenTheFirstIsTooHigh(){
            Ids ids = new();
            PlantTemplateSet set = new(){ Name = "Reef", HoleChance = 0f, BumpChance = 0f, HangChance = 0f, Spacing = 1 };
            set.Templates.Add(("Tall", 3f));
            set.Templates.Add(("Mid", 1f));
            set.Templates.Add(("Low", 1f));
            PlantTemplateConfig cfg = Flatten(set, ids, out TemplateSetDef def, CoralColumn("Tall", 6), CoralColumn("Mid", 3), CoralColumn("Low", 1));
            int tall = def.TemplateStart, mid = tall + 1, low = tall + 2;
            Assert.AreEqual(6, cfg.Templates[tall].Top);
            int[] counts = new int[3], limited = new int[3];
            for (int a = 0; a < 400; a++){
                TemplatePick free = TemplateShape.Pick(a * 13, a * 7, 7u, def, cfg);
                Assert.AreEqual(free, TemplateShape.Pick(a * 13, a * 7, 7u, def, cfg, int.MaxValue), "no limit: the plain roll");
                counts[free.Template - tall]++;

                TemplatePick under = TemplateShape.Pick(a * 13, a * 7, 7u, def, cfg, 3);
                Assert.LessOrEqual(TemplateShape.TopOffset(under, cfg), 3, "the limit holds");
                Assert.AreEqual(free.Orientation, under.Orientation, "the orientation stays");
                if (free.Template != tall) Assert.AreEqual(free.Template, under.Template, "a plant that fits keeps its template");
                limited[under.Template - tall]++;

                Assert.AreEqual(low, TemplateShape.Pick(a * 13, a * 7, 7u, def, cfg, 1).Template, "only the low one fits under 1");
                Assert.AreEqual(free.Template, TemplateShape.Pick(a * 13, a * 7, 7u, def, cfg, 0).Template, "none fits: the first roll stays");
            }

            Assert.Greater(counts[0], counts[1], "the tall one weighs most");
            Assert.AreEqual(0, limited[0]);
            Assert.Greater(limited[1], counts[1], "the re-roll shares the tall one's draws out");
            Assert.Greater(limited[2], counts[2]);
            cfg.Dispose();
        }

        /// <summary>
        ///     A set's top plants stand only on the free tops of its solid voxels, picked among its plants, in their in-water
        ///     form, with the set's chance; they do not raise the plant's top. The list round-trips, at most four plants.
        /// </summary>
        [Test]
        public void Build_TopPlantsStandOnFreeSolidTops(){
            Ids ids = new();
            PlantTemplateSet set = new(){ Name = "Reef", HoleChance = 0f, BumpChance = 0f, HangChance = 0f, Spacing = 1, TopPlantChance = 1f };
            set.TopPlants.Add("std:SeaPickle1");
            set.TopPlants.Add("std:SeaPickle2");
            set.Templates.Add(("Ledge", 1f));
            // A block column two high with a branch on top, and a block beside its foot whose top is free.
            PlantTemplate t = PlantTemplate.Create("Ledge", 2, 3, 1, 0, 0, 0);
            t.Palette.Add("std:CoralBlockPink");
            t.Palette.Add("std:CoralBranchPink");
            t.Cells[t.Index(0, 0, 0)] = 1;
            t.Cells[t.Index(0, 1, 0)] = 1;
            t.Cells[t.Index(0, 2, 0)] = 2;
            t.Cells[t.Index(1, 0, 0)] = 1;
            PlantTemplateConfig cfg = Flatten(set, ids, out TemplateSetDef def, t);
            Assert.AreEqual(2, cfg.Templates[def.TemplateStart].Top, "top plants do not raise the plant's top");
            ushort one = ids.Id(PlantTemplateLibrary.Voxel("std:SeaPickle1")), two = ids.Id(PlantTemplateLibrary.Voxel("std:SeaPickle2"));
            TemplatePick pick = new(){ Template = def.TemplateStart };
            HashSet<ushort> seen = new();
            for (int a = 0; a < 64; a++){
                FloraVoxel top = Build(a * 7, a * 3, pick, def, cfg).Single(v => v.Voxel == one || v.Voxel == two);
                Assert.AreEqual(new int3(1, 1, 0), top.Offset, "only the free block top gets one");
                Assert.AreEqual(FloraVoxelClass.InWater, top.Class, "a water-only plant is written into water");
                seen.Add(top.Voxel);
            }

            Assert.AreEqual(2, seen.Count, "both plants are picked");
            TemplateSetDef rare = def;
            rare.TopPlantChance = 0.05f;
            int hits = 0;
            for (int a = 0; a < 2000; a++) hits += Build(a * 31, a * 17, pick, rare, cfg).Count(v => v.Voxel == one || v.Voxel == two);
            Assert.AreEqual(0.05f, hits / 2000f, 0.015f, "a free top gets a plant with the set's chance");
            cfg.Dispose();

            List<string> errors = new();
            set.Name = "Tops";
            PlantTemplateSet again = PlantTemplateSet.Parse(set.ToJson(), "again", errors);
            Assert.IsEmpty(errors);
            CollectionAssert.AreEqual(set.TopPlants, again.TopPlants);
            Assert.AreEqual(set.TopPlantChance, again.TopPlantChance);
            Assert.AreEqual(set.ToJson(), again.ToJson());
            Assert.IsFalse(OakSet().ToJson().Contains("topPlants"), "a set without top plants writes no list");
            for (int i = 3; i <= PlantTemplateValidator.MaxTopPlants; i++) set.TopPlants.Add("std:SeaPickle" + i);
            set.TopPlants.Add("std:SeaPickle1");
            PlantTemplateValidator.Validate(set, new[]{ t }, PlantTemplateLibrary.Voxel, errors);
            Assert.IsTrue(errors.Any(e => e.Contains("topPlants")), "five top plants are refused");
        }

        /// <summary>A voxel that lives only in water is marked for the in-water write; a coral block stays solid.</summary>
        [Test]
        public void Builder_MarksWaterOnlyVoxelsForTheInWaterWrite(){
            Ids ids = new();
            PlantTemplateSet set = new(){ Name = "Reef", HoleChance = 0f, BumpChance = 0f, HangChance = 0f, Spacing = 1 };
            set.Templates.Add(("Low", 1f));
            Dictionary<ushort, byte> classes = new();
            PlantTemplateBuilder builder = new(ids.Id, Ids.VariantOf, classes);
            TemplateSetDef def = builder.Sets[builder.Add(set, new[]{ CoralColumn("Low", 2) })];
            PlantTemplateConfig cfg = builder.ToConfig(Allocator.Temp);
            List<FloraVoxel> v = Build(0, 0, new TemplatePick{ Template = def.TemplateStart }, def, cfg);
            ushort block = ids.Id(PlantTemplateLibrary.Voxel("std:CoralBlockPink")), branch = ids.Id(PlantTemplateLibrary.Voxel("std:CoralBranchPink"));
            Assert.IsTrue(v.Where(x => x.Voxel == block).All(x => x.Class == FloraVoxelClass.Solid));
            Assert.AreEqual(FloraVoxelClass.InWater, v.Single(x => x.Voxel == branch).Class);
            Assert.AreEqual(FloraVoxelClass.Foliage, classes[branch], "the voxel id keeps its own class");
            cfg.Dispose();
        }

        /// <summary>A rule's palette swaps replace the voxel and keep its orientation; a target that cannot take it is refused.</summary>
        [Test]
        public void Builder_SwapsPaletteVoxelsPerRule(){
            PlantTemplateLibrary.Extra["TestOak_A"] = OakJson;
            TextAsset file = new(OakSetJson){ name = "TestOak.set" };
            try{
                Ids ids = new();
                PlantTemplateBuilder builder = new(ids.Id, Ids.VariantOf, new Dictionary<ushort, byte>());
                List<string> errors = new();
                int plain = builder.Add(file, errors);
                (string, string)[] autumn = { ("std:Leaves", "std:LeavesOrange"), ("std:LogOak", "std:LogBirch") };
                int swapped = builder.Add(file, errors, autumn);
                Assert.IsEmpty(errors, string.Join("\n", errors));
                Assert.AreEqual(plain, builder.Add(file, errors), "the plain set is added once");
                Assert.AreEqual(swapped, builder.Add(file, errors, autumn), "the swapped set is added once");
                Assert.AreNotEqual(plain, swapped);

                PlantTemplateConfig cfg = builder.ToConfig(Allocator.Temp);
                TemplateSetDef a = builder.Sets[plain], b = builder.Sets[swapped];
                a.Hole = a.Bump = a.Hang = b.Hole = b.Bump = b.Hang = 0f;
                List<FloraVoxel> green = Build(0, 0, new TemplatePick{ Template = a.TemplateStart }, a, cfg);
                List<FloraVoxel> orange = Build(0, 0, new TemplatePick{ Template = b.TemplateStart }, b, cfg);
                ushort leaves = ids.Id(PlantTemplateLibrary.Voxel("std:Leaves")), orangeLeaves = ids.Id(PlantTemplateLibrary.Voxel("std:LeavesOrange"));
                ushort birch = ids.Id(PlantTemplateLibrary.Voxel("std:LogBirch"));
                Assert.AreEqual(green.Count(v => v.Voxel == leaves), orange.Count(v => v.Voxel == orangeLeaves), "every leaf swapped");
                Assert.IsFalse(orange.Any(v => v.Voxel == leaves));
                Assert.AreEqual(5, orange.Count(v => v.Voxel == birch), "the upright trunk swapped");
                Assert.AreEqual(1, orange.Count(v => v.Voxel > 1000 && (v.Voxel - 1000) / 16 == birch), "the lying branch keeps its axis");
                cfg.Dispose();

                errors.Clear();
                Assert.AreEqual(-1, builder.Add(file, errors, new[]{ ("std:LogOak", "std:Leaves") }));
                StringAssert.Contains("cannot take", string.Join("\n", errors));
            }
            finally{
                PlantTemplateLibrary.Extra.Remove("TestOak_A");
                Object.DestroyImmediate(file);
            }
        }

        /// <summary>Every set file of the packages loads and passes the validator.</summary>
        [Test]
        public void PackageTemplateSets_Validate(){
            PlantTemplateLibrary.Clear();
            List<TextAsset> sets = PlantTemplateLibrary.SetFiles();
            Assert.IsNotEmpty(sets, "the standard package has template sets");
            foreach (TextAsset file in sets){
                List<PlantTemplate> templates = new();
                List<string> errors = new();
                PlantTemplateSet set = PlantTemplateLibrary.Set(file, templates, errors);
                if (set != null) PlantTemplateValidator.Validate(set, templates, PlantTemplateLibrary.Voxel, errors);
                Assert.IsEmpty(errors, $"{file.name}:\n" + string.Join("\n", errors));
            }
        }

        /// <summary>The top piece of every hanging moss strand keeps the block it hangs from, even when every outer leaf is a hole.</summary>
        [Test]
        public void PackageTemplates_HangingMossKeepsItsHold(){
            PlantTemplateLibrary.Clear();
            Ids ids = new();
            HashSet<ushort> moss = new[]{ "Base", "", "Tip" }.Select(p => ids.Id(PlantTemplateLibrary.Voxel("std:HangingMoss" + p))).ToHashSet();
            List<string> loose = new();
            int strands = 0;
            foreach (TextAsset file in PlantTemplateLibrary.SetFiles()){
                List<PlantTemplate> templates = new();
                List<string> errors = new();
                PlantTemplateSet set = PlantTemplateLibrary.Set(file, templates, errors);
                Assert.IsEmpty(errors, $"{file.name}:\n" + string.Join("\n", errors));
                PlantTemplateConfig cfg = Flatten(set, ids, out TemplateSetDef def, templates.ToArray());
                def.Hole = 1f;
                def.Bump = def.Hang = 0f;
                for (int i = 0; i < templates.Count; i++)
                for (int band = 0; band <= (templates[i].HasBand ? math.max(def.BandMax, 0) : 0); band++){
                    Dictionary<int3, ushort> at = new();
                    foreach (FloraVoxel v in Build(0, 0, new TemplatePick{ Template = i, Band = band }, def, cfg)) at[v.Offset] = v.Voxel;
                    foreach ((int3 cell, ushort id) in at){
                        if (!moss.Contains(id)) continue;
                        bool held = at.TryGetValue(cell + new int3(0, 1, 0), out ushort above);
                        if (held && moss.Contains(above)) continue;
                        strands++;
                        if (!held) loose.Add($"{templates[i].Name}, band {band}: {cell}");
                    }
                }

                cfg.Dispose();
            }

            Assert.Greater(strands, 0, "the willows and the cloud trees carry hanging moss");
            Assert.IsEmpty(loose, $"{loose.Count} of {strands} strands hang from nothing:\n" + string.Join("\n", loose.Take(12)));
        }

        /// <summary>
        ///     Even when every leaf that may become a hole is one, no part of a crown is loose, corners included, no leaf has
        ///     lost the only block it touches, and every log that has a leaf on top in the template still has one.
        /// </summary>
        [Test]
        public void PackageTemplates_HolesLeaveNothingLoose(){
            PlantTemplateLibrary.Clear();
            Ids ids = new();
            List<string> loose = new(), tips = new(), bare = new();
            int crowns = 0, holes = 0;
            foreach (TextAsset file in PlantTemplateLibrary.SetFiles()){
                List<PlantTemplate> templates = new();
                List<string> errors = new();
                PlantTemplateSet set = PlantTemplateLibrary.Set(file, templates, errors);
                Assert.IsEmpty(errors, $"{file.name}:\n" + string.Join("\n", errors));
                if (set.HoleChance <= 0f) continue;
                PlantTemplateConfig cfg = Flatten(set, ids, out TemplateSetDef full, templates.ToArray());
                full.Hole = full.Bump = full.Hang = full.AltLeafChance = 0f;
                TemplateSetDef holed = full;
                holed.Hole = 1f;
                if (set.BumpChance > 0f) holed.Bump = 1f; // no leaf is added to a hole either
                if (set.HangChance > 0f) holed.Hang = 1f;
                for (int i = 0; i < templates.Count; i++)
                for (int band = templates[i].HasBand ? math.min(full.BandMin, 0) : 0; band <= (templates[i].HasBand ? math.max(full.BandMax, 0) : 0); band++){
                    TemplatePick pick = new(){ Template = i, Band = band };
                    Dictionary<int3, byte> before = Classes(pick, full, cfg), after = Classes(pick, holed, cfg);
                    crowns++;
                    holes += before.Keys.Count(c => !after.ContainsKey(c));
                    string at = $"{templates[i].Name}, band {band}: ";
                    foreach (int3 cell in LooseLeaves(after)) loose.Add(at + cell);
                    foreach ((int3 cell, byte cls) in after){
                        int3 up = cell + new int3(0, 1, 0);
                        if (cls == FloraVoxelClass.Solid && before.TryGetValue(up, out byte top) && top == FloraVoxelClass.Leaves && !after.ContainsKey(up))
                            bare.Add(at + cell);
                        if (cls == FloraVoxelClass.Leaves && Touching(before, cell) == 1 && Touching(after, cell) == 0) tips.Add(at + cell);
                    }
                }

                cfg.Dispose();
            }

            Assert.Greater(crowns, 20);
            Assert.Greater(holes, crowns * 20, "the crowns stay airy");
            Assert.IsEmpty(bare, $"{bare.Count} logs lost the leaf on top:\n" + string.Join("\n", bare.Take(12)));
            Assert.IsEmpty(tips, $"{tips.Count} tips lost their block:\n" + string.Join("\n", tips.Take(12)));
            Assert.IsEmpty(loose, $"{loose.Count} loose leaves:\n" + string.Join("\n", loose.Take(12)));
        }

        private static Dictionary<int3, byte> Classes(TemplatePick pick, TemplateSetDef def, PlantTemplateConfig cfg){
            Dictionary<int3, byte> at = new();
            foreach (FloraVoxel v in Build(0, 0, pick, def, cfg)) at[v.Offset] = v.Class;
            return at;
        }

        private static int Touching(Dictionary<int3, byte> at, int3 cell){
            int n = 0;
            for (int axis = 0; axis < 3; axis++)
            for (int side = -1; side <= 1; side += 2){
                int3 d = default;
                d[axis] = side;
                if (at.TryGetValue(cell + d, out byte cls) && cls is FloraVoxelClass.Solid or FloraVoxelClass.Leaves) n++;
            }

            return n;
        }

        /// <summary>The leaves without a way over leaves to a log; in a bush without one, to its lowest leaves.</summary>
        private static List<int3> LooseLeaves(Dictionary<int3, byte> at){
            int3[] leaves = at.Where(v => v.Value == FloraVoxelClass.Leaves).Select(v => v.Key).ToArray();
            Queue<int3> open = new(at.Where(v => v.Value == FloraVoxelClass.Solid).Select(v => v.Key));
            if (open.Count == 0 && leaves.Length > 0) open = new Queue<int3>(leaves.Where(l => l.y == leaves.Min(o => o.y)));
            HashSet<int3> held = new(open);
            while (open.Count > 0){
                int3 cell = open.Dequeue();
                for (int i = 0; i < 27; i++){
                    int3 n = cell + new int3(i % 3 - 1, i / 9 - 1, i / 3 % 3 - 1);
                    if (at.TryGetValue(n, out byte cls) && cls == FloraVoxelClass.Leaves && held.Add(n)) open.Enqueue(n);
                }
            }

            return leaves.Where(l => !held.Contains(l)).ToList();
        }

        /// <summary>Every template file name occurs once per package; a second file of the same name would hide the first.</summary>
        [Test]
        public void PackageTemplateNames_AreUnique(){
            foreach (VoxelDataPackage package in Resources.LoadAll<VoxelDataPackage>(PlantTemplateLibrary.PackagesFolder)){
                TextAsset[] files = Resources.LoadAll<TextAsset>($"{PlantTemplateLibrary.PackagesFolder}/{package.name}/{PlantTemplateLibrary.TemplatesFolder}");
                string[] twice = files.GroupBy(f => f.name).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
                Assert.IsEmpty(twice, $"{package.name}: template names used twice");
            }
        }

        /// <summary>
        ///     The logs of every package template with a crown hide their end grain: a lying log has wood or leaves at both
        ///     ends, and an upright log from two below the crown base up has something on top. Fallen logs (no leaves) show
        ///     their ends.
        /// </summary>
        [Test]
        public void PackageTemplates_LogEndsDoNotFaceAir(){
            PlantTemplateLibrary.Clear();
            List<string> failures = new();
            int checkedTemplates = 0;
            foreach (string name in PlantTemplateLibrary.TemplateNames()){
                if (PlantTemplateLibrary.Extra.ContainsKey(name)) continue;
                List<string> errors = new();
                PlantTemplate t = PlantTemplateLibrary.Template(name, errors);
                Assert.IsNotNull(t, $"{name}: " + string.Join("\n", errors));
                int crownBase = int.MaxValue;
                for (int y = 0; y < t.SizeY; y++)
                for (int z = 0; z < t.SizeZ; z++)
                for (int x = 0; x < t.SizeX; x++){
                    int c = t.CellAt(x, y, z);
                    if (c > 0 && t.Palette[c - 1].Contains("Leaves")) crownBase = math.min(crownBase, y);
                }

                if (crownBase == int.MaxValue) continue;
                checkedTemplates++;
                for (int y = 0; y < t.SizeY; y++)
                for (int z = 0; z < t.SizeZ; z++)
                for (int x = 0; x < t.SizeX; x++){
                    int c = t.CellAt(x, y, z);
                    if (c == 0 || !t.Palette[c - 1].Contains("Log")) continue;
                    string voxel = t.Palette[c - 1];
                    int3 p = new(x, y, z);
                    int3[] ends = voxel.EndsWith("#x") ? new[]{ new int3(1, 0, 0), new int3(-1, 0, 0) }
                        : voxel.EndsWith("#z") ? new[]{ new int3(0, 0, 1), new int3(0, 0, -1) }
                        : y >= crownBase - 2 ? new[]{ new int3(0, 1, 0) } : new int3[0];
                    foreach (int3 e in ends)
                        if (t.CellAt(p.x + e.x, p.y + e.y, p.z + e.z) == 0)
                            failures.Add($"{name}: {voxel} at {p} has air at {p + e}");
                }
            }

            Assert.Greater(checkedTemplates, 0, "the packages have crowned templates");
            Assert.IsEmpty(failures, $"{failures.Count} log ends face air:\n" + string.Join("\n", failures.Take(20)));
        }

        /// <summary>
        ///     Every package template has a straight trunk: in the bare stem (the layers under the lowest leaf) no two upright
        ///     logs touch only at a corner, which reads as two thin trunks glued together, and every stem's lowest log layer is 1 × 1 or
        ///     2 × 2 unless some of its columns end there (a flare). Upright logs are logs without an #x or #z
        ///     suffix. Corner contacts inside the crown are allowed.
        /// </summary>
        [Test]
        public void PackageTemplates_TrunksAreStraight(){
            PlantTemplateLibrary.Clear();
            List<string> failures = new();
            int checkedTemplates = 0;
            foreach (string name in PlantTemplateLibrary.TemplateNames()){
                if (PlantTemplateLibrary.Extra.ContainsKey(name)) continue;
                List<string> errors = new();
                PlantTemplate t = PlantTemplateLibrary.Template(name, errors);
                Assert.IsNotNull(t, $"{name}: " + string.Join("\n", errors));
                int stemTop = t.SizeY;
                var logs = new HashSet<int2>[t.SizeY];
                for (int y = 0; y < t.SizeY; y++){
                    logs[y] = new HashSet<int2>();
                    for (int z = 0; z < t.SizeZ; z++)
                    for (int x = 0; x < t.SizeX; x++){
                        int c = t.CellAt(x, y, z);
                        if (c == 0) continue;
                        string voxel = t.Palette[c - 1];
                        if (voxel.Contains("Leaves")) stemTop = math.min(stemTop, y);
                        if (voxel.Contains("Log") && !voxel.EndsWith("#x") && !voxel.EndsWith("#z")) logs[y].Add(new int2(x, z));
                    }
                }

                int base0 = System.Array.FindIndex(logs, l => l.Count > 0);
                if (base0 < 0) continue;
                checkedTemplates++;
                for (int y = base0; y < stemTop; y++)
                    foreach (int2 p in logs[y])
                    foreach (int dz in new[]{ 1, -1 })
                        if (logs[y].Contains(new int2(p.x + 1, p.y + dz)) && !logs[y].Contains(new int2(p.x + 1, p.y))
                            && !logs[y].Contains(new int2(p.x, p.y + dz)))
                            failures.Add($"{name}: upright logs at {p} and {new int2(p.x + 1, p.y + dz)} in layer {y} touch only at a corner");

                HashSet<int2> rest = new(logs[base0]);
                while (rest.Count > 0){
                    // A group of plants has one foot per stem: the columns joined side by side.
                    HashSet<int2> foot = new();
                    Queue<int2> open = new(new[]{ rest.First() });
                    while (open.Count > 0){
                        int2 p = open.Dequeue();
                        if (!rest.Remove(p)) continue;
                        foot.Add(p);
                        foreach (int2 n in new[]{ new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1) }) open.Enqueue(p + n);
                    }

                    int width = foot.Max(p => p.x) - foot.Min(p => p.x) + 1, depth = foot.Max(p => p.y) - foot.Min(p => p.y) + 1;
                    bool proper = foot.Count == 1 || (foot.Count == 4 && width == 2 && depth == 2);
                    if (!proper && base0 < stemTop && base0 + 1 < t.SizeY && foot.All(logs[base0 + 1].Contains))
                        failures.Add($"{name}: the trunk is {foot.Count} columns ({width} × {depth}), not 1 × 1 or 2 × 2");
                }
            }

            Assert.Greater(checkedTemplates, 0, "the packages have templates with logs");
            Assert.IsEmpty(failures, $"{failures.Count} trunk faults:\n" + string.Join("\n", failures.Take(20)));
        }

        /// <summary>
        ///     The iceberg sets float: every berg stands out of the water and sits in it, and every voxel joins the water-line
        ///     layer through faces, so nothing floats loose. The plain set's bergs sink at most 20 layers, so they fit the
        ///     Frozen Ocean, whose floor lies about 25 below the surface (the floor must lie 2 below the keel).
        /// </summary>
        [TestCase("Iceberg", 20)]
        [TestCase("IcebergDeep", PlantTemplate.MaxHeight - 1)]
        public void PackageIcebergSets_FloatAndHoldTogether(string setName, int maxSunk){
            PlantTemplateLibrary.Clear();
            TextAsset file = PlantTemplateLibrary.SetFiles().FirstOrDefault(f => f.name == setName + PlantTemplateLibrary.SetSuffix);
            Assert.IsNotNull(file, $"{setName}.set.json is in the package");
            List<PlantTemplate> templates = new();
            List<string> errors = new();
            PlantTemplateSet set = PlantTemplateLibrary.Set(file, templates, errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            Assert.IsTrue(set.Water, $"{setName} is placed on the water");
            Assert.IsNotEmpty(templates);
            int3[] faces = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };
            foreach (PlantTemplate t in templates){
                Assert.That(t.Ground, Is.InRange(1, maxSunk), $"{t.Name}: layers under water");
                Assert.Less(t.Ground, t.SizeY, $"{t.Name}: layers above water");
                HashSet<int3> joined = new();
                Queue<int3> open = new();
                int solid = 0;
                for (int y = 0; y < t.SizeY; y++)
                for (int z = 0; z < t.SizeZ; z++)
                for (int x = 0; x < t.SizeX; x++){
                    if (t.CellAt(x, y, z) == 0) continue;
                    solid++;
                    if (y != t.Ground) continue;
                    joined.Add(new int3(x, y, z));
                    open.Enqueue(new int3(x, y, z));
                }

                Assert.IsNotEmpty(joined, $"{t.Name}: a voxel at the water line");
                while (open.Count > 0){
                    int3 p = open.Dequeue();
                    foreach (int3 f in faces){
                        int3 q = p + f;
                        if (t.InGrid(q.x, q.y, q.z) && t.CellAt(q.x, q.y, q.z) != 0 && joined.Add(q)) open.Enqueue(q);
                    }
                }

                Assert.AreEqual(solid, joined.Count, $"{t.Name}: voxels not joined to the water line");
            }
        }

        /// <summary>
        ///     The dead-tree set holds bare snags: bleached logs only, no leaves, one 1 × 1 upright pole on the anchor
        ///     column from the ground layer up, 4 to 9 high over the set's band, and branch stubs one log long beside the
        ///     pole (a longer stub near the top reads as a gallows). Lying logs in the ground layer (a snapped top) may lie
        ///     apart from the pole; the set stands on level ground and never sinks, so they cannot float over a step.
        /// </summary>
        [Test]
        public void PackageDeadTreeSet_IsBareSnags(){
            PlantTemplateLibrary.Clear();
            TextAsset file = PlantTemplateLibrary.SetFiles().FirstOrDefault(f => f.name == "DeadTree" + PlantTemplateLibrary.SetSuffix);
            Assert.IsNotNull(file, "DeadTree.set.json is in the package");
            List<PlantTemplate> templates = new();
            List<string> errors = new();
            PlantTemplateSet set = PlantTemplateLibrary.Set(file, templates, errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            Assert.IsTrue(set.Level, "snags stand on level ground");
            Assert.AreEqual(0, set.SinkMax, "snags do not sink");
            Assert.IsNotEmpty(templates);
            foreach (PlantTemplate t in templates){
                Assert.AreEqual(0, t.Ground, $"{t.Name}: no sunk layers");
                foreach (string voxel in t.Palette)
                    Assert.IsTrue(voxel == "std:LogBleached" || voxel.StartsWith("std:LogBleached#"), $"{t.Name}: {voxel} is not a bleached log");
                int height = 0;
                while (height < t.SizeY && t.Palette.Count > 0 && t.CellAt(t.AnchorX, height, t.AnchorZ) != 0
                       && !t.Palette[t.CellAt(t.AnchorX, height, t.AnchorZ) - 1].Contains("#"))
                    height++;
                Assert.That(height + set.BandMin, Is.GreaterThanOrEqualTo(4), $"{t.Name}: pole of {height} too short");
                Assert.That(height + set.BandMax, Is.LessThanOrEqualTo(9), $"{t.Name}: pole of {height} too tall");
                for (int y = 0; y < t.SizeY; y++)
                for (int z = 0; z < t.SizeZ; z++)
                for (int x = 0; x < t.SizeX; x++){
                    int c = t.CellAt(x, y, z);
                    if (c == 0 || (x == t.AnchorX && z == t.AnchorZ && y < height)) continue;
                    string voxel = t.Palette[c - 1];
                    Assert.IsTrue(voxel.EndsWith("#x") || voxel.EndsWith("#z"), $"{t.Name}: upright log at ({x}, {y}, {z}) off the pole");
                    if (y == 0) continue;
                    int dx = x - t.AnchorX, dz = z - t.AnchorZ;
                    bool besidePole = y < height && math.abs(dx) + math.abs(dz) == 1 && (voxel.EndsWith("#x") ? dz == 0 : dx == 0);
                    Assert.IsTrue(besidePole, $"{t.Name}: stub log at ({x}, {y}, {z}) is not one log beside the pole");
                }
            }
        }

        /// <summary>
        ///     The palm set holds coconut palms (DEC-878): one upright log voxel and one leaf voxel, a 1 × 1 foot on the
        ///     anchor column, a trunk of 6 to 13 log layers over the set's band with at most two logs a layer, side by side
        ///     where it steps one column (a lean), and fronds one leaf wide, so the set has no leaf noise (DEC-879): a hole
        ///     would cut a frond and leave its tip floating. Every voxel joins the foot through faces.
        /// </summary>
        [Test]
        public void PackagePalmSet_IsLeaningPalms(){
            PlantTemplateLibrary.Clear();
            TextAsset file = PlantTemplateLibrary.SetFiles().FirstOrDefault(f => f.name == "Palm" + PlantTemplateLibrary.SetSuffix);
            Assert.IsNotNull(file, "Palm.set.json is in the package");
            List<PlantTemplate> templates = new();
            List<string> errors = new();
            PlantTemplateSet set = PlantTemplateLibrary.Set(file, templates, errors);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            Assert.AreEqual(0f, set.HoleChance + set.BumpChance + set.HangChance + set.AltLeafChance, "no leaf noise on one-wide fronds");
            Assert.AreEqual(0, set.SinkMax, "palms do not sink");
            Assert.IsNotEmpty(templates);
            int3[] faces = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };
            foreach (PlantTemplate t in templates){
                Assert.AreEqual(0, t.Ground, $"{t.Name}: no sunk layers");
                Assert.AreEqual(1, t.Palette.Count(v => v.Contains("Log")), $"{t.Name}: one log voxel");
                Assert.AreEqual(1, t.Palette.Count(v => v.Contains("Leaves")), $"{t.Name}: one leaf voxel");
                Assert.IsTrue(t.Palette.All(v => !v.Contains("#")), $"{t.Name}: upright logs only, no branches");
                int top = -1, voxels = 0;
                for (int y = 0; y < t.SizeY; y++){
                    List<int2> logs = new();
                    for (int z = 0; z < t.SizeZ; z++)
                    for (int x = 0; x < t.SizeX; x++){
                        int c = t.CellAt(x, y, z);
                        if (c == 0) continue;
                        voxels++;
                        if (!t.Palette[c - 1].Contains("Log")) continue;
                        logs.Add(new int2(x, z));
                        top = y;
                    }

                    if (y == 0) CollectionAssert.AreEqual(new[]{ new int2(t.AnchorX, t.AnchorZ) }, logs, $"{t.Name}: a 1 × 1 foot on the anchor");
                    Assert.LessOrEqual(logs.Count, 2, $"{t.Name}: layer {y} holds {logs.Count} logs");
                    if (logs.Count == 2) Assert.AreEqual(1, math.csum(math.abs(logs[0] - logs[1])), $"{t.Name}: the logs of the step in layer {y} lie side by side");
                }

                Assert.That(top + 1 + set.BandMin, Is.GreaterThanOrEqualTo(6), $"{t.Name}: trunk of {top + 1} too short");
                Assert.That(top + 1 + set.BandMax, Is.LessThanOrEqualTo(13), $"{t.Name}: trunk of {top + 1} too tall");

                HashSet<int3> joined = new(){ new int3(t.AnchorX, 0, t.AnchorZ) };
                Queue<int3> open = new(joined);
                while (open.Count > 0){
                    int3 p = open.Dequeue();
                    foreach (int3 f in faces){
                        int3 q = p + f;
                        if (t.CellAt(q.x, q.y, q.z) != 0 && joined.Add(q)) open.Enqueue(q);
                    }
                }

                Assert.AreEqual(voxels, joined.Count, $"{t.Name}: voxels not joined to the foot through faces");
            }
        }

        // ── candidates ───────────────────────────────────────────────────────

        [Test]
        public void TrimBareBranches_KeepsLeaningTrunksAndLeafyBranches(){
            Dictionary<int3, FloraVoxel> v = new();
            void Put(int x, int y, int z, byte cls) => v[new int3(x, y, z)] = new FloraVoxel{ Offset = new int3(x, y, z), Voxel = 1, Class = cls };
            for (int y = 0; y < 6; y++) Put(y / 2, y, 0, FloraVoxelClass.Solid); // a leaning trunk
            Put(3, 6, 0, FloraVoxelClass.Leaves);
            Put(3, 3, 0, FloraVoxelClass.Solid); // a bare stub of two logs
            Put(4, 3, 0, FloraVoxelClass.Solid);
            TemplateCandidates.TrimBareBranches(v, new HashSet<int2>{ int2.zero });
            Assert.IsFalse(v.ContainsKey(new int3(4, 3, 0)), "the stub's end goes");
            Assert.IsFalse(v.ContainsKey(new int3(3, 3, 0)), "then the rest of the stub");
            Assert.AreEqual(7, v.Count, "the leaning trunk and its leaf stay");

            v.Clear();
            for (int y = 0; y < 6; y++) Put(0, y, 0, FloraVoxelClass.Solid); // a trunk poking out of its crown
            for (int y = 3; y <= 4; y++)
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                if (x != 0 || z != 0)
                    Put(x, y, z, FloraVoxelClass.Leaves);
            TemplateCandidates.TrimBareBranches(v, new HashSet<int2>{ int2.zero });
            Assert.IsFalse(v.ContainsKey(new int3(0, 5, 0)), "the bare tip goes");
            Assert.IsTrue(v.ContainsKey(new int3(0, 4, 0)), "the trunk inside the crown stays");
        }
    }
}
