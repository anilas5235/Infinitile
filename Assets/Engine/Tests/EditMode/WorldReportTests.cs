using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using Color32 = UnityEngine.Color32;
using Debug = UnityEngine.Debug;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The world report (§13.4) and the sweep (§6.7) of WorldGen v2 on the five fixed seeds (DEC-10), with the shipped
    ///     graph and layout. Both print and write to <c>Temp/world-report/</c>; neither sets limits (the targets show
    ///     pass or fail, the owner picks on the sweep). Also the check that the report's column sampler gives the
    ///     chunk's biome, wet flag and top voxel on lattice columns.
    /// </summary>
    public class WorldReportTests{
        private static string Dir{
            get{
                string dir = Path.Combine(Directory.GetCurrentDirectory(), "Temp", "world-report");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static BiomeSet Set => AssetDatabase.LoadAssetAtPath<BiomeSet>(BiomeLayoutTests.BiomeSetPath);

        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)] // minutes: past NUnit's default of 180 s
        public void WorldReport_FiveSeeds(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            BiomeLayout layout = BiomeLayout.FromBiomeSet(Set);
            using BiomeLayoutDataScope data = new(layout);
            StringBuilder all = new();
            Stopwatch watch = Stopwatch.StartNew();
            foreach (uint seed in BiomeWorldReport.Seeds){
                WorldReportSeed r = BiomeWorldReport.Run(graph, layout, data.Data, seed);
                string text = BiomeWorldReport.Text(r, "shipped");
                Debug.Log(text);
                all.AppendLine(text);
            }

            all.AppendLine(System.FormattableString.Invariant($"({watch.Elapsed.TotalSeconds:0.0} s)"));
            File.WriteAllText(Path.Combine(Dir, "report.txt"), all.ToString());
        }

        /// <summary>
        ///     The snow measures (§8, phase V4) on the five seeds: the snow line at the median Mountain T, the snow share
        ///     of Mountain ground above y 200 per T band, snow per biome, hard snow edges, sea ice, tour spots, and the
        ///     T_snow calibration over the pooled Mountain T (DEC-175). Writes <c>snow.txt</c>.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void SnowReport_FiveSeeds(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            BiomeLayout layout = BiomeLayout.FromBiomeSet(Set);
            using BiomeLayoutDataScope data = new(layout);
            SurfaceRuleSet set = SurfaceRuleSet.Shipped();
            using SurfaceRuleCompileResult rules = SurfaceRuleCompiler.CompileShipped(layout, data.Data.Defs.ToArray(), graph, null, Allocator.Persistent);
            Assert.IsTrue(rules.Succeeded, rules.ErrorText());
            StringBuilder all = new();
            List<float> mountainT = new();
            Stopwatch watch = Stopwatch.StartNew();
            foreach (uint seed in BiomeWorldReport.Seeds){
                SnowReportSeed r = SnowReport.Run(graph, layout, data.Data, rules.Rules, set.Climate, seed);
                mountainT.AddRange(r.MountainT);
                string text = SnowReport.Text(r, rules.Rules);
                Debug.Log(text);
                all.AppendLine(text);
            }

            float median = SnowReport.Median(mountainT);
            float calibrated = SnowReport.CalibratedSnowTemperature(median, rules.Rules);
            all.AppendLine(System.FormattableString.Invariant(
                $"calibration (DEC-175): median Mountain T over the five seeds {median:0.0000} ({mountainT.Count} samples) → T_snow = T_med − {SnowReport.CalibrationSnowLine - rules.Rules.LapseFrom} L = {calibrated:0.0000} (rule file: {rules.Rules.SnowTemperature:0.0000}); ") +
                System.FormattableString.Invariant($"snow line at that median with the file's T_snow: y {rules.Rules.ColdThreshold(median, 0f, rules.Rules.SnowTemperature)}"));
            all.AppendLine(System.FormattableString.Invariant($"({watch.Elapsed.TotalSeconds:0.0} s)"));
            Debug.Log(all.ToString());
            File.WriteAllText(Path.Combine(Dir, "snow.txt"), all.ToString());
        }

        /// <summary>
        ///     The river measures (§9.2, phase V5) on the five seeds: spacing along lines, the width of the valleys slice and
        ///     of the water across the river (p10, median, p90, p99), the shares of the slice and of the river columns, dry and
        ///     open-water crossings, tour spots. Writes <c>rivers.txt</c>.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void RiverReport_FiveSeeds(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            BiomeLayout layout = BiomeLayout.FromBiomeSet(Set);
            using BiomeLayoutDataScope data = new(layout);
            StringBuilder all = new();
            List<RiverReportSeed> seeds = new();
            Stopwatch watch = Stopwatch.StartNew();
            foreach (uint seed in BiomeWorldReport.Seeds){
                RiverReportSeed r = RiverReport.Run(graph, data.Data, seed);
                seeds.Add(r);
                string text = RiverReport.Text(r);
                Debug.Log(text);
                all.AppendLine(text);
            }

            all.AppendLine(RiverReport.Pooled(seeds));
            all.AppendLine(System.FormattableString.Invariant($"({watch.Elapsed.TotalSeconds:0.0} s)"));
            Debug.Log(all.ToString());
            File.WriteAllText(Path.Combine(Dir, "rivers.txt"), all.ToString());
        }

        /// <summary>
        ///     The geology rows (§13.5, V6g G1) on the five seeds: province shares of the world, the land and per biome, the
        ///     fault region's share of the land, the fault-trace length per km² of region, tour spots. Writes
        ///     <c>geology.txt</c> and, for the first three seeds, the owner's overlay sheets <c>geology-&lt;seed&gt;-overview.png</c>
        ///     (24 km at stride 32) and <c>geology-&lt;seed&gt;-3km.png</c> (3 km around the nearest fault trace, stride 4): left
        ///     the biomes with province borders (white), the fault region (red hatching) and traces (black); right the provinces.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void GeologyReport_FiveSeeds(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            BiomeSet set = Set;
            BiomeLayout layout = BiomeLayout.FromBiomeSet(set);
            using BiomeLayoutDataScope data = new(layout);
            List<UnityEngine.Color32> colors = set.Biomes.Select(b => b ? (UnityEngine.Color32)b.RepresentativeColor : new UnityEngine.Color32(0, 0, 0, 255)).ToList();
            StringBuilder all = new();
            Stopwatch watch = Stopwatch.StartNew();
            for (int k = 0; k < BiomeWorldReport.Seeds.Length; k++){
                uint seed = BiomeWorldReport.Seeds[k];
                GeologyReportSeed r = GeologyReport.Run(graph, layout, data.Data, seed);
                string text = GeologyReport.Text(r);
                Debug.Log(text);
                all.AppendLine(text);
                if (k >= 3) continue;
                UnityEngine.Color32[] overview = GeologyReport.Sheet(graph, data.Data, colors, seed, int2.zero, GeologyReport.DefaultExtent,
                    GeologyReport.DefaultStride, out int w, out int h);
                GeologyReport.WritePng(overview, w, h, Path.Combine(Dir, $"geology-{seed}-overview.png"));
                int2 fault = r.Tour.Where(t => t.What.Contains("fault")).Select(t => new int2(t.X, t.Z)).DefaultIfEmpty(int2.zero).First();
                UnityEngine.Color32[] detail = GeologyReport.Sheet(graph, data.Data, colors, seed, fault, 3072, 4, out w, out h);
                GeologyReport.WritePng(detail, w, h, Path.Combine(Dir, $"geology-{seed}-3km.png"));
            }

            all.AppendLine(System.FormattableString.Invariant($"({watch.Elapsed.TotalSeconds:0.0} s)"));
            File.WriteAllText(Path.Combine(Dir, "geology.txt"), all.ToString());
        }

        /// <summary>The feature rows (§13.5, V6g G2): per type and seed, features per 100 km² and the median nearest distance; writes <c>features.txt</c>.</summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void FeatureReport_FiveSeeds(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            WorldGenSettings settings = UnityEditor.AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            StringBuilder all = new();
            Stopwatch watch = Stopwatch.StartNew();
            foreach (uint seed in BiomeWorldReport.Seeds){
                using WorldGenConfig config = settings.ToConfig(0, null, Unity.Collections.Allocator.TempJob);
                WorldGenConfig seeded = config;
                seeded.Seed = seed;
                string text = FeatureReport.Text(seed, GeologyReport.DefaultExtent, FeatureReport.Run(graph, seeded));
                Debug.Log(text);
                all.AppendLine(text);
            }

            all.AppendLine(System.FormattableString.Invariant($"({watch.Elapsed.TotalSeconds:0.0} s)"));
            File.WriteAllText(Path.Combine(Dir, "features.txt"), all.ToString());
        }

        /// <summary>The strata rows (§13.5, V6g G3) on the five seeds; writes <c>strata.txt</c>.</summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void StrataReport_FiveSeeds(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            BiomeLayout layout = BiomeLayout.FromBiomeSet(Set);
            StringBuilder all = new();
            Stopwatch watch = Stopwatch.StartNew();
            foreach (uint seed in BiomeWorldReport.Seeds){
                FixtureVoxelIds ids = new();
                WorldGenConfig config = settings.ToConfigWithVoxelIds((int)seed, ids.Id, Allocator.Persistent);
                try{
                    config.Seed = seed;
                    DensityFixture.UseShippedSurface(ref config, graph);
                    string text = StrataReport.Text(seed, StrataReport.DefaultExtent, StrataReport.DefaultStep, StrataReport.Run(graph, config, layout));
                    Debug.Log(text);
                    all.AppendLine(text);
                }
                finally{
                    config.Dispose();
                }
            }

            all.AppendLine(System.FormattableString.Invariant($"({watch.Elapsed.TotalSeconds:0.0} s)"));
            File.WriteAllText(Path.Combine(Dir, "strata.txt"), all.ToString());
        }

        /// <summary>
        ///     The G4 section sheet (V6g G4a, §10.10) on the fixture seed: vertical cuts along x through the nearest salt
        ///     dome and pluton and 512 blocks through the volcanic and the shield province nearest the origin, each with the
        ///     G4 bodies and ribbons (upper half) and without them (lower half), y 0…319 at 2 px per block. Writes
        ///     <c>g4-&lt;cut&gt;.png</c> and <c>g4-sections.txt</c> (positions and the colour key).
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public void StrataG4Sections(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            FixtureVoxelIds ids = new();
            WorldGenConfig config = settings.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            NativeArray<StrataBodyDef> noBodies = new(0, Allocator.Persistent);
            NativeArray<StrataRibbonDef> noRibbons = new(0, Allocator.Persistent);
            try{
                config.Seed = DensityFixture.Seed;
                ids = DensityFixture.UseShippedSurface(ref config, graph);
                WorldGenConfig without = config;
                without.Strata.Bodies = noBodies;
                without.Strata.Ribbons = noRibbons;
                StringBuilder text = new();
                List<(string name, int2 from, int length)> cuts = new();
                foreach (string feature in new[]{ "salt_dome", "pluton" }){
                    int type = -1;
                    for (int i = 0; i < config.Features.Count; i++)
                        if (config.Features.Types[i].Name == feature)
                            type = i;
                    Assert.IsTrue(FeatureList.FindNearest(graph, config, type, int2.zero, 20000, out Feature f), feature);
                    int half = f.Radius + 64;
                    cuts.Add((feature, new int2(f.Centre.x - half, f.Centre.y), 2 * half));
                    text.AppendLine($"{feature}: centre {f.Centre}, radius {f.Radius}; cut along x at z {f.Centre.y}, x {f.Centre.x - half}…{f.Centre.x + half - 1}");
                }

                foreach ((Province p, string name) in new[]{ (Province.Volcanic, "volcanic"), (Province.Shield, "shield") }){
                    Assert.IsTrue(BiomeLocator.FindProvince(graph, config.Layout, config.Seed, int2.zero, p, out int2 at, out _), name);
                    cuts.Add((name, new int2(at.x - 256, at.y), 512));
                    text.AppendLine($"{name} province nearest the origin at {at}; cut along x at z {at.y}, x {at.x - 256}…{at.x + 255}");
                }

                const int height = 320, scale = 2, gap = 6;
                foreach ((string name, int2 from, int length) in cuts){
                    int width = length * scale, rows = 2 * height * scale + gap;
                    Color32[] px = new Color32[width * rows];
                    for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 255);
                    Section(graph, config, ids, from, length, height, scale, px, width, height * scale + gap);
                    Section(graph, without, ids, from, length, height, scale, px, width, 0);
                    GeologyReport.WritePng(px, width, rows, Path.Combine(Dir, $"g4-{name}.png"));
                }

                foreach ((Province p, string name, string voxel) in new[]{ (Province.Volcanic, "volcanic", "std:Basalt"), (Province.Shield, "shield", "std:Quartz") }){
                    Assert.IsTrue(BiomeLocator.FindProvince(graph, config.Layout, config.Seed, int2.zero, p, out int2 at, out _), name);
                    Plan(graph, config, without, ids, (ushort)ids.ByName(voxel), at, name, text);
                }

                text.AppendLine("Sections: upper half with the G4 bodies and ribbons, lower half without. Colours:");
                foreach (KeyValuePair<string, Color32> k in SectionColours) text.AppendLine($"  {k.Key}: rgb({k.Value.r}, {k.Value.g}, {k.Value.b})");
                text.AppendLine("  sky (air above the top), cave (air below), other voxels: a muted colour from the name");
                Debug.Log(text.ToString());
                File.WriteAllText(Path.Combine(Dir, "g4-sections.txt"), text.ToString());
            }
            finally{
                config.Dispose();
                noBodies.Dispose();
                noRibbons.Dispose();
            }
        }

        private static readonly Dictionary<string, Color32> SectionColours = new(){
            ["std:RockSalt"] = new Color32(255, 170, 200, 255),
            ["std:Granite"] = new Color32(200, 90, 70, 255),
            ["std:Marble"] = new Color32(240, 240, 215, 255),
            ["std:Basalt"] = new Color32(25, 25, 30, 255),
            ["std:Quartz"] = new Color32(120, 255, 255, 255),
            ["std:Tuff"] = new Color32(215, 175, 90, 255),
            ["std:Andesite"] = new Color32(90, 120, 200, 255),
            ["std:Stone"] = new Color32(130, 130, 130, 255),
            ["std:DeepSlate"] = new Color32(75, 75, 85, 255),
            ["std:StoneGrey"] = new Color32(160, 160, 165, 255),
            ["std:Water"] = new Color32(40, 90, 220, 255),
            ["std:Lava"] = new Color32(255, 110, 0, 255)
        };

        private static Color32 SectionColour(string name){
            if (SectionColours.TryGetValue(name, out Color32 c)) return c;
            uint h = 2166136261u;
            foreach (char ch in name) h = (h ^ ch) * 16777619u;
            return new Color32((byte)(110 + h % 70), (byte)(100 + (h >> 8) % 70), (byte)(80 + (h >> 16) % 60), 255);
        }

        /// <summary>
        ///     A 512 × 512 plan around <paramref name="at" />: grey by height (blue under water), the ribbon's columns dark red
        ///     where it stays buried and bright where it reaches within 2 blocks of the top (seen on a slope or bare rock).
        ///     Writes <c>g4-plan-&lt;name&gt;.png</c> (north up) and lists up to eight exposed columns as shot spots.
        /// </summary>
        private static void Plan(CompiledNoiseGraph graph, in WorldGenConfig with, in WorldGenConfig without, FixtureVoxelIds ids, ushort voxel, int2 at,
            string name, StringBuilder text){
            const int size = DensityLayout.ChunkSize, h = DensityLayout.Height, side = 512;
            int2 o = (int2)math.floor((float2)(at - side / 2) / size) * size;
            Color32[] px = new Color32[side * side];
            List<int3> exposed = new();
            int ribbonColumns = 0;
            ushort water = (ushort)ids.ByName("std:Water");
            for (int cz = 0; cz < side; cz += size)
            for (int cx = 0; cx < side; cx += size){
                int2 origin = o + new int2(cx, cz);
                using DensityProbeResult a = DensityProbe.Run(graph, with, origin);
                using DensityProbeResult b = DensityProbe.Run(graph, without, origin);
                for (int lx = 0; lx < size; lx++)
                for (int lz = 0; lz < size; lz++){
                    int c = lx * size + lz, top = a.Heightmap[c], highest = -1;
                    for (int y = 0; y < h; y++){
                        int k = c * h + y;
                        if (a.Voxels[k] == voxel && b.Voxels[k] != voxel) highest = y;
                    }

                    bool wet = top + 1 < h && a.Voxels[c * h + top + 1] == water;
                    byte g = (byte)math.clamp(40 + (top - 60) * 1.2f, 30, 230);
                    Color32 col = wet ? new Color32(40, 70, (byte)math.clamp(g + 60, 90, 220), 255) : new Color32(g, g, g, 255);
                    if (highest >= 0){
                        ribbonColumns++;
                        bool seen = highest >= top - 2;
                        col = seen ? new Color32(255, 40, 40, 255) : new Color32(120, 20, 20, 255);
                        if (seen && !wet && exposed.Count < 8 && (exposed.Count == 0 || math.distance(exposed[^1].xz, origin + new int2(lx, lz)) > 48))
                            exposed.Add(new int3(origin.x + lx, top, origin.y + lz));
                    }

                    px[(cz + lz) * side + cx + lx] = col;
                }
            }

            GeologyReport.WritePng(px, side, side, Path.Combine(Dir, $"g4-plan-{name}.png"));
            text.AppendLine($"plan {name}: x {o.x}…{o.x + side - 1}, z {o.y}…{o.y + side - 1} (north up), {ribbonColumns} ribbon columns; exposed spots (x top z):");
            foreach (int3 e in exposed) text.AppendLine($"  {e.x} {e.y} {e.z}");
        }

        /// <summary>One cut along x at z = <paramref name="from" />.y into <paramref name="px" /> from row <paramref name="row0" />, chunk by chunk through the probe.</summary>
        private static void Section(CompiledNoiseGraph graph, in WorldGenConfig cfg, FixtureVoxelIds ids, int2 from, int length, int height, int scale, Color32[] px,
            int width, int row0){
            const int size = DensityLayout.ChunkSize, h = DensityLayout.Height;
            Color32 sky = new(150, 190, 235, 255), cave = new(10, 10, 10, 255);
            int oz = (int)math.floor(from.y / (float)size) * size, lz = from.y - oz;
            for (int ox = (int)math.floor(from.x / (float)size) * size; ox < from.x + length; ox += size){
                using DensityProbeResult r = DensityProbe.Run(graph, cfg, new int2(ox, oz));
                for (int lx = 0; lx < size; lx++){
                    int i = ox + lx - from.x;
                    if (i < 0 || i >= length) continue;
                    int c = lx * size + lz, top = r.Heightmap[c];
                    for (int y = 0; y < height && y < h; y++){
                        ushort v = r.Voxels[c * h + y];
                        Color32 col = v == 0 ? y <= top ? cave : sky : SectionColour(ids.Name(v));
                        for (int dy = 0; dy < scale; dy++)
                        for (int dx = 0; dx < scale; dx++)
                            px[(row0 + y * scale + dy) * width + i * scale + dx] = col;
                    }
                }
            }
        }

        /// <summary>
        ///     The datum sheet (V6g G3, AD-80) on seed 1337: a 1024-block section through the Badlands, Desert and Mountain
        ///     found nearest to the origin, with the datum for the strides 32 (red), 64 (blue) and 128 (green) over
        ///     <c>strata_datum_source</c> (black); writes <c>datum-&lt;biome&gt;.png</c>.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public void DatumSheet_ThreeStrides(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            BiomeLayout layout = BiomeLayout.FromBiomeSet(Set);
            const uint seed = 1337u;
            const int length = 1024, height = 384;
            FixtureVoxelIds ids = new();
            WorldGenConfig config = settings.ToConfigWithVoxelIds((int)seed, ids.Id, Allocator.Persistent);
            try{
                config.Seed = seed;
                DensityFixture.UseShippedSurface(ref config, graph);
                foreach (string name in new[]{ "Badlands", "Desert", "Mountain" }){
                    int id = layout.Biomes.FindIndex(b => b.Name == name);
                    Assert.IsTrue(BiomeLocator.FindBiome(graph, config.Layout, seed, int2.zero, (byte)id, out int2 at, out _, out _), name);
                    UnityEngine.Color32[] px = StrataReport.DatumSection(graph, config, at.x - length / 2, at.y, length, height, new[]{ 32, 64, 128 });
                    GeologyReport.WritePng(px, length, height, Path.Combine(Dir, $"datum-{name}.png"));
                    Debug.Log($"datum sheet {name}: section z {at.y}, x {at.x - length / 2}…{at.x + length / 2 - 1}");
                }
            }
            finally{
                config.Dispose();
            }
        }

        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)] // minutes: past NUnit's default of 180 s
        public void Sweep_FiveSeeds(){
            List<SweepRow> rows = new();
            Stopwatch watch = Stopwatch.StartNew();
            foreach (SweepCandidate c in BiomeSweep.Candidates()) rows.Add(BiomeSweep.Run(c, Set));
            string table = BiomeSweep.Table(rows) + System.FormattableString.Invariant($"\n({watch.Elapsed.TotalSeconds:0.0} s)");
            Debug.Log(table);
            File.WriteAllText(Path.Combine(Dir, "sweep.txt"), table);
            Assert.IsTrue(rows.All(r => r.Error == null), string.Join("\n", rows.Where(r => r.Error != null).Select(r => r.Candidate.Name + ": " + r.Error)));
        }

        /// <summary>
        ///     A few candidates of the sweep by their letter (first character of the name), for a quick look at
        ///     combinations; writes <c>sweep-finalists.txt</c>.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        [Timeout(3600000)]
        public void Sweep_Finalists([Values("AS")] string letters){
            List<SweepRow> rows = BiomeSweep.Candidates().Where(c => letters.IndexOf(c.Name[0]) >= 0).Select(c => BiomeSweep.Run(c, Set)).ToList();
            string table = BiomeSweep.Table(rows);
            Debug.Log(table);
            File.WriteAllText(Path.Combine(Dir, "sweep-finalists.txt"), table);
            Assert.IsTrue(rows.All(r => r.Error == null), string.Join("\n", rows.Where(r => r.Error != null).Select(r => r.Candidate.Name + ": " + r.Error)));
        }

        /// <summary>The sampler on lattice columns of probed chunks: biome, wet flag and top voxel as the chunk stores them.</summary>
        [Test]
        public void ColumnSampler_EqualsTheChunkOnLatticeColumns(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            GeneratorConfigScope scope = new(BiomeLayoutTests.Shipped());
            try{
                int checkedColumns = 0, wet = 0;
                foreach (int2 chunk in DensityFixture.Classes.SelectMany(c => DensityFixture.Chunks(c).Take(2))){
                    int2 origin = chunk * 32;
                    using DensityProbeResult probe = DensityProbe.Run(graph, scope.Config.WorldGen, origin,
                        DensityChunk.PassTerrain, false);
                    using DensityProbeResult biomes = DensityProbe.Run(graph, scope.Config.WorldGen, origin,
                        DensityChunk.PassBiomes, false);
                    List<float2> points = new();
                    List<int2> local = new();
                    for (int x = 0; x < 32; x += 4)
                    for (int z = 0; z < 32; z += 4){
                        points.Add(new float2(origin.x + x, origin.y + z));
                        local.Add(new int2(x, z));
                    }

                    using BiomeColumns c = BiomeColumnSampler.Sample(graph, scope.Config.WorldGen.Layout, scope.Config.WorldGen.Seed, points.ToArray(), true);
                    for (int i = 0; i < points.Count; i++){
                        int2 l = local[i];
                        Assert.AreEqual(biomes.PaddedHardAt(l.x, l.y), c.Biome[i], $"biome at {points[i]}");
                        Assert.AreEqual(biomes.PaddedWetAt(l.x, l.y) ? 1 : 0, c.Wet[i], $"wet flag at {points[i]}");
                        int top = probe.Heightmap[l.x * 32 + l.y];
                        Assert.AreEqual(top, c.Top[i], $"top voxel at {points[i]}");
                        checkedColumns++;
                        wet += c.Wet[i];
                    }
                }

                Assert.Greater(wet, 0);
                Assert.Less(wet, checkedColumns);
            }
            finally{
                scope.Dispose();
            }
        }

        /// <summary>
        ///     The locator on the shipped world: the found column has the biome (or is river water), no ring point nearer than
        ///     it has the biome, and the peak is at least as high as every column on a coarse grid around the start.
        /// </summary>
        [Test]
        public void Locator_FindsTheNearestBiomeRiverCaveMouthAndTheHighestPeak(){
            GraphCompileResult compile = ShippedNoiseGraph.Compile();
            Assert.IsTrue(compile.Succeeded, string.Join("\n", compile.Messages));
            using CompiledNoiseGraph graph = compile.Graph;
            BiomeLayout layout = BiomeLayout.FromBiomeSet(Set);
            using BiomeLayoutDataScope data = new(layout);
            const uint seed = 1337;
            int2 from = new(100, -50);
            foreach (string name in new[]{ "Desert", "Plains" }){
                byte biome = (byte)layout.Biomes.FindIndex(b => b.Name == name);
                Assert.IsTrue(BiomeLocator.FindBiome(graph, data.Data, seed, from, biome, out int2 at, out int top, out _), name);
                using BiomeColumns c = BiomeColumnSampler.Sample(graph, data.Data, seed, new[]{ (float2)at }, true);
                Assert.AreEqual(biome, c.Biome[0], $"{name} at {at}");
                Assert.AreEqual(c.Top[0], top);
                float distance = math.distance(at, from);
                List<float2> nearer = new();
                for (int z = -(int)distance; z <= distance; z += 32)
                for (int x = -(int)distance; x <= distance; x += 32)
                    if (x * x + z * z < (distance - 24) * (distance - 24))
                        nearer.Add(from + new float2(x, z));
                using BiomeColumns n = BiomeColumnSampler.Sample(graph, data.Data, seed, nearer.ToArray());
                for (int i = 0; i < nearer.Count; i++) Assert.AreNotEqual(biome, n.Biome[i], $"{name} at {nearer[i]} is nearer than {at}");
            }

            // locate river (§13.6): a wet column at the river bed's weight, and no point of the coarse grid clearly nearer is one
            Assert.IsTrue(BiomeLocator.FindRiver(graph, data.Data, seed, from, out int2 river, out int riverTop, out bool riverWet), "river");
            Assert.IsTrue(riverWet, $"river at {river} is wet");
            using (BiomeColumns r = BiomeColumnSampler.Sample(graph, data.Data, seed, new[]{ (float2)river }, true)){
                Assert.GreaterOrEqual(r.River[0], BiomeLocator.RiverMin, $"river weight at {river}");
                Assert.AreEqual(1, r.Wet[0], $"river at {river} is wet");
                Assert.AreEqual(r.Top[0], riverTop);
            }

            float riverDistance = math.distance(river, from);
            Assert.Less(riverDistance, 4000f, "rivers are common in the lowland");
            int2 origin = (int2)math.floor((float2)from / BiomeLocator.Step) * BiomeLocator.Step;
            List<float2> closer = new();
            int reach = (int)riverDistance / BiomeLocator.Step + 1;
            for (int z = -reach; z <= reach; z++)
            for (int x = -reach; x <= reach; x++){
                float2 p = origin + new float2(x, z) * BiomeLocator.Step;
                if (math.distance(p, from) < riverDistance - 24) closer.Add(p);
            }

            using (BiomeColumns n = BiomeColumnSampler.Sample(graph, data.Data, seed, closer.ToArray()))
                for (int i = 0; i < closer.Count; i++)
                    Assert.IsFalse(n.River[i] >= BiomeLocator.RiverMin && n.Wet[i] != 0, $"river at {closer[i]} is nearer than {river}");

            // locate cave (§13.6, V6a): a dry column fully inside the entrance mask, and no point of the coarse grid clearly nearer is one.
            // V6a2 step 2 replaced the 2D entrance mask by a 3D entrance noise (§10.13): without the cave_entrance output the
            // locator finds nothing (an open question for the owner).
            if (graph.Output(GraphOutputs.CaveEntrance) is not{ BoundOnly: false, LatticeValue: >= 0 }){
                Assert.IsFalse(BiomeLocator.FindCaveMouth(graph, data.Data, seed, from, out _, out _), "no cave mouth without the entrance mask");
                TestContext.WriteLine("locate cave: the graph has no cave_entrance output (V6a2 step 2), skipped");
            }
            else{
            Assert.IsTrue(BiomeLocator.FindCaveMouth(graph, data.Data, seed, from, out int2 cave, out int caveTop), "cave mouth");
            using (BiomeColumns r = BiomeColumnSampler.Sample(graph, data.Data, seed, new[]{ (float2)cave }, true)){
                Assert.GreaterOrEqual(r.CaveEntrance[0], BiomeLocator.CaveEntranceMin, $"entrance mask at {cave}");
                Assert.AreEqual(0, r.Wet[0], $"cave mouth at {cave} is dry");
                Assert.AreEqual(r.Top[0], caveTop);
            }

            float caveDistance = math.distance(cave, from);
            Assert.Less(caveDistance, 4000f, "the entrance mask covers about 3 % of the land");
            closer.Clear();
            reach = (int)caveDistance / BiomeLocator.Step + 1;
            for (int z = -reach; z <= reach; z++)
            for (int x = -reach; x <= reach; x++){
                float2 p = origin + new float2(x, z) * BiomeLocator.Step;
                if (math.distance(p, from) < caveDistance - 24) closer.Add(p);
            }

            using (BiomeColumns n = BiomeColumnSampler.Sample(graph, data.Data, seed, closer.ToArray()))
                for (int i = 0; i < closer.Count; i++)
                    Assert.IsFalse(n.CaveEntrance[i] >= BiomeLocator.CaveEntranceMin && n.Wet[i] == 0, $"cave mouth at {closer[i]} is nearer than {cave}");
            }

            Assert.IsTrue(BiomeLocator.FindPeak(graph, data.Data, seed, from, out int2 peak, out int peakTop));
            Assert.LessOrEqual(math.distance(peak, from), BiomeLocator.PeakRadius + 2 * BiomeLocator.Step);
            List<float2> grid = new();
            for (int z = -1024; z <= 1024; z += 64)
            for (int x = -1024; x <= 1024; x += 64)
                grid.Add(from + new float2(x, z));
            using BiomeColumns g = BiomeColumnSampler.Sample(graph, data.Data, seed, grid.ToArray(), true);
            for (int i = 0; i < grid.Count; i++) Assert.LessOrEqual(g.Top[i], peakTop, $"column {grid[i]} is above the peak {peak}");
        }

        private sealed class BiomeLayoutDataScope : System.IDisposable{
            public BiomeLayoutData Data;

            public BiomeLayoutDataScope(BiomeLayout layout){
                Data = BiomeLayoutData.Create(layout, null, Allocator.Persistent);
            }

            public void Dispose(){
                Data.Dispose();
            }
        }

        private sealed class GeneratorConfigScope : System.IDisposable{
            public GeneratorConfig Config;

            public GeneratorConfigScope(BiomeLayout layout){
                Config = TestFixtures.CreateGeneratorConfig(Allocator.Persistent);
                Config.WorldGen.Seed = DensityFixture.Seed;
                Config.WorldGen.DensityStoneVoxel = TestFixtures.Stone;
                DensityFixture.UseShippedSea(ref Config.WorldGen);
                Config.WorldGen.Layout.Dispose();
                Config.WorldGen.Layout = BiomeLayoutData.Create(layout, null, Allocator.Persistent);
            }

            public void Dispose(){
                TestFixtures.DisposeGeneratorConfig(ref Config);
            }
        }
    }
}
