using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The x-ray sheets of the cave shapes revisit (§10.19, DEC-571…574), seed 1337, shipped settings: vertical cuts
    ///     through the hall spots for every hall version (the layer weight and the threshold base that keeps the hall
    ///     volume), a plan and a cut of the karst galleries in the old sea and a plan of the deep carver, plus the carved
    ///     volume per 32-block band for every version. Writes Temp/cave-shapes/*.png and spots.txt. Prints values and sets
    ///     no limits.
    /// </summary>
    [Category(TestTiers.Report)]
    [Explicit(TestTiers.ReportReason)]
    [Category(TestAreas.Caves)]
    public class CaveShapeSheetTests{
        private const int H = DensityLayout.Height;
        private const int N = DensityLayout.ChunkSize;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";
        private const string Dir = "Temp/cave-shapes";

        /// <summary>The hall versions in the cuts: the shipped graph alone since DEC-923 picked its storeys.</summary>
        private static readonly (string name, float weight, float threshold)[] Versions ={ ("M", 2f, .385f) };

        private static readonly Color32 Sky = new(165, 200, 240, 255), Rock = new(150, 150, 150, 255), Deep = new(100, 100, 108, 255),
            Air = new(12, 12, 12, 255), Water = new(40, 90, 220, 255), Lava = new(255, 110, 20, 255), Gallery = new(255, 190, 40, 255),
            DeepCarver = new(60, 220, 90, 255), Line = new(255, 0, 255, 255), Sea = new(90, 150, 255, 255);

        private WorldGenConfig _config;
        private FixtureVoxelIds _ids;
        private readonly Dictionary<string, CompiledNoiseGraph> _graphs = new();

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graphs["M"] = r.Graph;
            _ids = new FixtureVoxelIds();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            _config = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
            _config.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _config, r.Graph);
            string json = ShippedNoiseGraph.LoadJson();
            _graphs["G"] = Compile(GalleriesOnly(json), "G");
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (CompiledNoiseGraph g in _graphs.Values) g.Dispose();
            _config.Dispose();
        }

        private static CompiledNoiseGraph Compile(string json, string name){
            GraphCompileResult r = GraphCompiler.Compile(json, $"cave-shapes-{name}.json");
            Assert.IsTrue(r.Succeeded, name + ": " + string.Join("\n", r.Messages));
            return r.Graph;
        }

        /// <summary>The shipped graph with the galleries as its only cave term (as in DensityCaveTests).</summary>
        private static string GalleriesOnly(string json){
            NoiseGraph g = NoiseGraphJson.Parse(json);
            foreach (string name in new[]{ "cave_entrances_island", "caverns", "tunnels" })
                g.Nodes[name] = new GraphNodeDefinition{ Name = name, Fields = new Dictionary<string, object>{ ["op"] = "const", ["value"] = 1.0 } };
            return NoiseGraphJson.Write(g);
        }

        /// <summary>Caves without the aquifer, canyons, carvers and skin, so every carved voxel is the cave pass's.</summary>
        private WorldGenConfig NoiseCavesOnly(){
            WorldGenConfig w = _config;
            w.Caves.Aquifers = false;
            w.Caves.Canyons = false;
            w.Caves.Carver = false;
            w.Caves.WaterSkin = float2.zero;
            w.Caves.FloorPools = false;
            w.Caves.SeaCaves = false;
            return w;
        }

        private WorldGenConfig WithoutDeepCarver(){
            WorldGenConfig w = _config;
            w.Caves.DeepCarverChance = 0f;
            return w;
        }

        private sealed class Probes : IDisposable{
            private readonly Dictionary<int2, DensityProbeResult> _cache = new();
            private readonly CompiledNoiseGraph _graph;
            private readonly WorldGenConfig _config;

            public Probes(CompiledNoiseGraph graph, in WorldGenConfig config){
                _graph = graph;
                _config = config;
            }

            public DensityProbeResult At(int2 column, out int index){
                int2 origin = (int2)math.floor((float2)column / N) * N;
                if (!_cache.TryGetValue(origin, out DensityProbeResult p)) _cache[origin] = p = DensityProbe.Run(_graph, _config, origin);
                int2 l = column - origin;
                index = (l.x * N + l.y) * H;
                return p;
            }

            public void Dispose(){
                foreach (DensityProbeResult p in _cache.Values) p.Dispose();
                _cache.Clear();
            }
        }

        private Color32 Colour(DensityProbeResult p, int i, int y){
            ushort v = p.Voxels[i + y];
            if (v == 0) return p.Solid[i + y] >= 2 || y <= p.Heightmap[i / H] ? Air : y < _config.WaterLevel ? Sea : Sky;
            if (v == _config.WaterVoxel) return Water;
            if (v == _config.Caves.LavaVoxel) return Lava;
            return v == _config.Caves.DeepSlateVoxel ? Deep : Rock;
        }

        /// <summary>
        ///     The cave structure (AD-260…262): the shipped graph below the one in Temp/cave-shapes/before.json, when a
        ///     script wrote one. Cuts along x, 1024 blocks, the system field S ≥ 0.3 tinting the rock; a plan of the same square
        ///     with the air per column. Writes structure-cut-*.png and structure-plan-*.png.
        /// </summary>
        [Test]
        [Timeout(3600000)]
        public void StructureSheet_Report(){
            Directory.CreateDirectory(Dir);
            Assert.IsTrue(DensityTerrainGraph.TryCreate(_graphs["M"], out DensityTerrainGraph terrain, out string error), error);
            CaveCarver.SystemGate gate = CaveCarver.SystemGate.Of(terrain.Graph, terrain.CaveSystemEntry, _config.Seed);
            const int length = 1024, rows = 256, gap = 6, step = 2, side = length / step;
            string beforePath = Path.Combine(Dir, "before.json");
            List<(string name, CompiledNoiseGraph graph, WorldGenConfig config)> sides = new();
            using CompiledNoiseGraph before = File.Exists(beforePath) ? Compile(File.ReadAllText(beforePath), "before") : null;
            if (before != null) sides.Add(("before", before, WithoutDeepCarver()));
            sides.Add(("after", _graphs["M"], _config));
            Color32 system = new(196, 170, 120, 255), systemDeep = new(140, 118, 80, 255);
            foreach (int z in new[]{ -400, 100, 1336 }){
                int x0 = z == 1336 ? -1075 : -512;
                Color32[] px = new Color32[length * (rows * sides.Count + gap * (sides.Count - 1))];
                for (int i = 0; i < px.Length; i++) px[i] = Line;
                for (int k = 0; k < sides.Count; k++){
                    using Probes probes = new(sides[k].graph, sides[k].config);
                    int row0 = (sides.Count - 1 - k) * (rows + gap);
                    for (int i = 0; i < length; i++){
                        DensityProbeResult p = probes.At(new int2(x0 + i, z), out int c);
                        for (int y = 0; y < rows; y++){
                            Color32 colour = Colour(p, c, y);
                            if (sides[k].name == "after" && y <= p.Heightmap[c / H] && p.Voxels[c + y] != 0 && p.Solid[c + y] == 1 &&
                                gate.System(new float3(x0 + i, y, z)) >= CaveCarver.SystemStart) colour = p.Voxels[c + y] == _config.Caves.DeepSlateVoxel ? systemDeep : system;
                            px[(row0 + y) * length + i] = colour;
                        }
                    }
                }

                GeologyReport.WritePng(px, length, px.Length / length, Path.Combine(Dir, $"structure-cut-z{z}.png"));
            }

            foreach ((string name, CompiledNoiseGraph graph, WorldGenConfig config) in sides){
                Color32[] plan = new Color32[side * side];
                for (int cx = 0; cx < length / N; cx++)
                for (int cz = 0; cz < length / N; cz++){
                    int2 origin = new int2(cx, cz) * N - length / 2;
                    using DensityProbeResult p = DensityProbe.Run(graph, config, origin, DensityChunk.PassTerrain);
                    for (int x = 0; x < N; x += step)
                    for (int z = 0; z < N; z += step){
                        int c = x * N + z, air = 0, inside = 0;
                        for (int y = 11; y < p.Heightmap[c]; y++)
                            if (p.Solid[c * H + y] >= 2) air++;
                        if (name == "after")
                            for (int y = 16; y <= 112; y += 16)
                                if (gate.System(new float3(origin.x + x, y, origin.y + z)) >= CaveCarver.SystemStart) inside++;
                        float dark = 1f - math.saturate(air / 60f);
                        float tint = inside / 7f;
                        plan[((cz * N + z) / step) * side + (cx * N + x) / step] = new Color32((byte)(225 * dark), (byte)(225 * dark * (1f - .22f * tint)), (byte)(225 * dark * (1f - .55f * tint)), 255);
                    }
                }

                GeologyReport.WritePng(plan, side, side, Path.Combine(Dir, $"structure-plan-{name}.png"));
            }
        }

        /// <summary>
        ///     The cave biomes and their forms (AD-110…113, AD-263): cuts along x in cave-biome colours, the shipped graph above
        ///     the one in Temp/cave-shapes/before.json when a script wrote one, through the spots in
        ///     Temp/cave-shapes/biome-cuts.txt ("name x0 z length" per line). Writes biome-&lt;name&gt;.png.
        /// </summary>
        [Test]
        [Timeout(3600000)]
        public void CaveBiomeSheet_Report(){
            Directory.CreateDirectory(Dir);
            string spots = Path.Combine(Dir, "biome-cuts.txt"), beforePath = Path.Combine(Dir, "before.json");
            string[] lines = File.Exists(spots) ? File.ReadAllLines(spots) : new[]{ "origin -512 100 1024" };
            using CompiledNoiseGraph before = File.Exists(beforePath) ? Compile(File.ReadAllText(beforePath), "before") : null;
            const int rows = 256, gap = 4;
            foreach (string line in lines.Where(l => l.Trim().Length > 0)){
                string[] f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int x0 = int.Parse(f[1]), z = int.Parse(f[2]), length = int.Parse(f[3]), parts = before != null ? 2 : 1;
                Color32[] px = new Color32[length * (parts * rows + (parts - 1) * gap)];
                for (int i = 0; i < px.Length; i++) px[i] = Line;
                // The biomes come from the shipped graph for both, so the pictures differ only in the form.
                byte[] carved = new byte[length * rows];
                short[] tops = new short[length];
                if (before != null)
                    using (Probes old = new(before, _config))
                        for (int i = 0; i < length; i++){
                            DensityProbeResult p = old.At(new int2(x0 + i, z), out int c);
                            tops[i] = p.Heightmap[c / H];
                            for (int y = 0; y < rows; y++) carved[i * rows + y] = p.Solid[c + y];
                        }

                using Probes now = new(_graphs["M"], _config);
                for (int i = 0; i < length; i++){
                    DensityProbeResult p = now.At(new int2(x0 + i, z), out int c);
                    for (int y = 0; y < rows; y++){
                        Color32 Colour(byte solid, int top){
                            if (solid == 0) return y <= top ? Air : y < _config.WaterLevel ? Sea : Sky;
                            return CaveBiomeColors.Of(p.CaveBiomeOf(CaveBiomes.CellOf(new int3(x0 + i, y, z), _config.Seed)), solid >= 2);
                        }

                        px[((parts - 1) * (rows + gap) + y) * length + i] = Colour(p.Solid[c + y], p.Heightmap[c / H]);
                        if (parts > 1) px[y * length + i] = Colour(carved[i * rows + y], tops[i]);
                    }
                }

                GeologyReport.WritePng(px, length, px.Length / length, Path.Combine(Dir, $"biome-{f[0]}.png"));
            }
        }

        /// <summary>
        ///     Camera places for the in-game shots of the cave biomes: in every chunk of Temp/cave-shapes/biome-spots.txt ("name
        ///     x z", the chunk's origin) the eye 3 over a cave floor of the chunk's commonest cave biome with the longest free view, and the
        ///     same over the biome's cave water where it has some. A name that begins with "stone" asks
        ///     for a plain cave, one that ends with "tunnel" looks along a narrow passage. Writes biome-spots.json, a shot list.
        /// </summary>
        [Test]
        [Timeout(3600000)]
        public void CaveBiomeSpots_Report(){
            string spots = Path.Combine(Dir, "biome-spots.txt");
            Assume.That(File.Exists(spots), "no spots written");
            List<string> shots = new();
            using Probes probes = new(_graphs["M"], _config);
            foreach (string line in File.ReadAllLines(spots).Where(l => l.Trim().Length > 0)){
                string[] f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int2 origin = new(int.Parse(f[1]), int.Parse(f[2]));
                DensityProbeResult own = probes.At(origin, out _);
                CaveBiome biome = f[0].StartsWith("stone") ? CaveBiome.Stone : own.CaveBiomeCells.Where(b => b != 0).GroupBy(b => b).OrderByDescending(g => g.Count()).Select(g => (CaveBiome)g.Key).FirstOrDefault();
                (float score, int3 eye, int yaw) land = default, water = default;
                for (int x = 1; x < N; x += 2)
                for (int z = 1; z < N; z += 2)
                for (int y = 6; y < math.min(own.Heightmap[x * N + z] - 6, H); y++){
                    int i = (x * N + z) * H + y;
                    ushort floor = own.Voxels[i - 1];
                    if (floor == 0 || floor == _config.Caves.LavaVoxel || own.Voxels[i] != 0 || own.Voxels[i + 1] != 0 || own.Voxels[i + 2] != 0 || own.Voxels[i + 3] != 0) continue;
                    int3 eye = new(origin.x + x, y + 2, origin.y + z);
                    if (own.CaveBiomeOf(CaveBiomes.CellOf(eye, _config.Seed)) != biome) continue;
                    bool wet = floor == _config.WaterVoxel;
                    if (!wet && biome != CaveBiome.Volcanic && y < 56) continue; // over the deep slate, which is too dark to read a shape
                    for (int yaw = 0; yaw < 360; yaw += 30){
                        float sum = 0f;
                        if (f[0].EndsWith("tunnel")){ // along a narrow passage
                            if (Free(probes, eye, yaw + 90, 8) + Free(probes, eye, yaw + 270, 8) > 8) continue;
                            sum = Free(probes, eye, yaw, 40) + Free(probes, eye, yaw + 10, 40) + Free(probes, eye, yaw - 10, 40);
                        }
                        else for (int side = -30; side <= 30; side += 15) sum += math.sqrt(Free(probes, eye, yaw + side, 70));
                        if (sum > (wet ? water : land).score){
                            if (wet) water = (sum, eye, yaw);
                            else land = (sum, eye, yaw);
                        }
                    }
                }

                string Middle(int v) => (v + .5f).ToString(System.Globalization.CultureInfo.InvariantCulture);
                foreach ((string kind, (float score, int3 eye, int yaw) s) in new[]{ ("", land), ("-water", water) }){
                    if (s.score <= 0f) continue;
                    string Shot(string name, int yaw, int pitch) => $"{{ \"name\": \"{name}\", \"pos\": [{Middle(s.eye.x)}, {Middle(s.eye.y)}, {Middle(s.eye.z)}], \"yaw\": {yaw % 360}, \"pitch\": {pitch} }}";
                    shots.Add($"    {{ \"name\": \"{f[0]}{kind}\", \"shots\": [ {Shot("view", s.yaw, kind == "" ? 2 : 22)}, {Shot("left", s.yaw + 300, 5)}, {Shot("right", s.yaw + 60, 5)} ] }}");
                }
            }

            File.WriteAllText(Path.Combine(Dir, "biome-spots.json"), "{\n  \"name\": \"cave-biomes\",\n  \"seed\": 1337,\n  \"width\": 1920, \"height\": 1080,\n" +
                "  \"defaults\": { \"time\": 12.5, \"fov\": 0, \"hud\": false },\n  \"spots\": [\n" + string.Join(",\n", shots) + "\n  ]\n}\n");
        }

        /// <summary>How far one sees from <paramref name="eye" /> level along a yaw before a voxel stands in the way.</summary>
        private static int Free(Probes probes, int3 eye, int yaw, int most){
            float2 dir = new(math.sin(math.radians(yaw)), math.cos(math.radians(yaw)));
            for (int d = 1; d < most; d++){
                DensityProbeResult p = probes.At(new int2((int)math.floor(eye.x + .5f + dir.x * d), (int)math.floor(eye.z + .5f + dir.y * d)), out int c);
                if (p.Voxels[c + eye.y] != 0) return d;
            }

            return most;
        }

        [Test]
        [Timeout(3600000)]
        public void CaveShapesSheet_Report(){
            Directory.CreateDirectory(Dir);
            StringBuilder text = new();
            CultureInfo inv = CultureInfo.InvariantCulture;
            Stopwatch watch = Stopwatch.StartNew();

            // Hall cuts along x through the hall chunks of DensityCaveTests, every version stacked (M on top).
            (string name, int z)[] cuts ={ ("hall-z-112", -112), ("hall-z-48", -48), ("hall-z16", 16) };
            const int x0 = -448, length = 512, rows = 200;
            foreach ((string cut, int z) in cuts){
                Color32[] px = new Color32[length * (rows + 4) * Versions.Length];
                for (int k = 0; k < Versions.Length; k++){
                    using Probes probes = new(_graphs[Versions[k].name], _config);
                    int row0 = (Versions.Length - 1 - k) * (rows + 4);
                    for (int i = 0; i < length; i++){
                        DensityProbeResult p = probes.At(new int2(x0 + i, z), out int c);
                        for (int y = 0; y < rows; y++) px[(row0 + y) * length + i] = Colour(p, c, y);
                        for (int y = rows; y < rows + 4 && k > 0; y++) px[(row0 + y) * length + i] = Line;
                    }
                }

                GeologyReport.WritePng(px, length, (rows + 4) * Versions.Length, Path.Combine(Dir, $"{cut}.png"));
                text.AppendLine($"{cut}.png: cut along x {x0}…{x0 + length - 1} at z {z}, y 0…{rows - 1}; rows top to bottom {string.Join(", ", Versions.Select(v => v.name))} ({watch.Elapsed.TotalSeconds:F0} s)");
            }

            // The hall spots for the in-game shots: the tallest air run under the cover per cut, version M.
            using (Probes probes = new(_graphs["M"], NoiseCavesOnly())){
                foreach ((string cut, int z) in cuts){
                    (int x, int y, int run) best = (0, 0, 0);
                    for (int i = 0; i < length; i++){
                        DensityProbeResult p = probes.At(new int2(x0 + i, z), out int c);
                        int top = p.Heightmap[c / H], run = 0;
                        for (int y = 24; y < math.min(top - 12, H); y++){
                            run = p.Solid[c + y] >= 2 ? run + 1 : 0;
                            if (run > best.run) best = (x0 + i, y - run + 1, run);
                        }
                    }

                    text.AppendLine($"  {cut}: tallest hall {best.run} high at {best.x} {best.y} {z} (eye at {best.x} {best.y + best.run / 2} {z})");
                }
            }

            // Hall volume per version: carved voxels of the cave pass per 32-block band on 64 chunks 160 blocks apart.
            text.AppendLine("Carved by the cave pass (no aquifer, canyons, carvers, skin) on 64 chunks, per 32-block band:");
            long[] masterBands = null;
            foreach ((string name, float weight, float threshold) in Versions){
                long[] bands = new long[H / 32];
                double t = watch.Elapsed.TotalSeconds;
                for (int gx = -4; gx < 4; gx++)
                for (int gz = -4; gz < 4; gz++){
                    using DensityProbeResult p = DensityProbe.Run(_graphs[name], NoiseCavesOnly(), new int2(gx, gz) * 160, DensityChunk.PassTerrain);
                    for (int i = 0; i < p.Solid.Length; i++)
                        if (p.Solid[i] >= 2)
                            bands[i % H / 32]++;
                }

                masterBands ??= bands;
                long all = bands.Sum(), master = masterBands.Sum();
                text.AppendLine($"  {name} (w {weight.ToString(inv)}, base {threshold.ToString(inv)}): {all} carved, {(100.0 * all / math.max(1, master) - 100).ToString("+0.0;-0.0", inv)} % against M " +
                                $"({watch.Elapsed.TotalSeconds - t:F0} s); bands " +
                                string.Join(" ", Enumerable.Range(0, 8).Select(b => $"{b * 32}:{bands[b]}")));
            }

            // Galleries: an old-sea square, plan (top-down: gallery voxels in y 26…114 amber, other carved air there dark) and a cut.
            int2 sea = OldSea(true);
            const int side = 256;
            int2 lo = sea - side / 2;
            using (Probes all = new(_graphs["M"], _config))
            using (Probes galleries = new(_graphs["G"], NoiseCavesOnly())){
                Color32[] plan = new Color32[side * side];
                int[] best = new int[side * side];
                for (int i = 0; i < side; i++)
                for (int j = 0; j < side; j++){
                    DensityProbeResult p = all.At(lo + new int2(i, j), out int c);
                    DensityProbeResult g = galleries.At(lo + new int2(i, j), out int cg);
                    Color32 px = Rock;
                    for (int y = 26; y <= 114; y++){
                        if (g.Solid[cg + y] >= 2){
                            px = Gallery;
                            best[j * side + i] = y;
                            break;
                        }

                        if (p.Solid[c + y] >= 2) px = Air;
                    }

                    plan[j * side + i] = px;
                }

                GeologyReport.WritePng(plan, side, side, Path.Combine(Dir, "galleries-plan.png"));
                // The cut along x through the row with the most gallery columns.
                int row = Enumerable.Range(0, side).OrderByDescending(j => Enumerable.Range(0, side).Count(i => best[j * side + i] > 0)).First();
                Color32[] cutPx = new Color32[side * rows];
                for (int i = 0; i < side; i++){
                    DensityProbeResult p = all.At(lo + new int2(i, row), out int c);
                    DensityProbeResult g = galleries.At(lo + new int2(i, row), out int cg);
                    for (int y = 0; y < rows; y++) cutPx[y * side + i] = g.Solid[cg + y] >= 2 && p.Voxels[c + y] == 0 ? Gallery : Colour(p, c, y);
                }

                GeologyReport.WritePng(cutPx, side, rows, Path.Combine(Dir, "galleries-cut.png"));
                string corridors = Corridors(all, galleries, lo, side, best);
                text.AppendLine($"galleries-plan.png: old sea {lo.x}…{lo.x + side - 1} × {lo.y}…{lo.y + side - 1} (x right, z up), amber = gallery in y 26…114, black = other caves there; " +
                                $"galleries-cut.png along x at z {lo.y + row}, y 0…{rows - 1}; {Enumerable.Range(0, side * side).Count(k => best[k] > 0)} gallery columns");
                text.Append(corridors);
            }

            // Deep carver: a square at the origin, top-down; green = carved by the deep carver alone, black = other caves.
            WorldGenConfig noCarvers = _config;
            noCarvers.Caves.Carver = false;
            using (Probes all = new(_graphs["M"], _config))
            using (Probes noDeep = new(_graphs["M"], WithoutDeepCarver()))
            using (Probes none = new(_graphs["M"], noCarvers)){
                Color32[] plan = new Color32[side * side];
                int deep = 0;
                long deepVoxels = 0, mainVoxels = 0, caveVoxels = 0;
                for (int i = 0; i < side; i++)
                for (int j = 0; j < side; j++){
                    int2 col = new int2(-side / 2 + i, -side / 2 + j);
                    DensityProbeResult p = all.At(col, out int c);
                    DensityProbeResult q = noDeep.At(col, out int cq);
                    DensityProbeResult o = none.At(col, out int co);
                    for (int y = 0; y < H; y++){
                        bool airP = p.Voxels[c + y] == 0 && p.Solid[c + y] >= 2, airQ = q.Voxels[cq + y] == 0 && q.Solid[cq + y] >= 2;
                        bool airO = o.Voxels[co + y] == 0 && o.Solid[co + y] >= 2;
                        if (airP && !airQ) deepVoxels++;
                        if (airQ && !airO) mainVoxels++;
                        if (airO) caveVoxels++;
                    }
                }

                (int x, int y, int z, int run, int yaw) spot = default;
                for (int i = 0; i < side; i++)
                for (int j = 0; j < side; j++){
                    int2 col = new int2(-side / 2 + i, -side / 2 + j);
                    DensityProbeResult p = all.At(col, out int c);
                    DensityProbeResult q = noDeep.At(col, out int cq);
                    Color32 px = Rock;
                    for (int y = 4; y < 120; y++){
                        if (p.Voxels[c + y] == 0 && q.Voxels[cq + y] != 0){
                            px = DeepCarver;
                            deep++;
                            // A spot on the floor of a long stretch: deep-carved air 2 over this voxel, along x or z.
                            if (y >= 1 && p.Voxels[c + y - 1] != 0 && p.Voxels[c + y + 2] == 0 && i > 12 && j > 12 && i < side - 12 && j < side - 12){
                                for (int axis = 0; axis < 2; axis++){
                                    int run = 0;
                                    for (int d = 1; d <= 12; d++){
                                        int2 n = col + (axis == 0 ? new int2(d, 0) : new int2(0, d));
                                        DensityProbeResult pn = all.At(n, out int cn);
                                        DensityProbeResult qn = noDeep.At(n, out int cqn);
                                        if (pn.Voxels[cn + y + 1] != 0 || qn.Voxels[cqn + y + 1] == 0) break;
                                        run++;
                                    }

                                    if (run > spot.run) spot = (col.x, y, col.y, run, axis == 0 ? 90 : 0);
                                }
                            }

                            break;
                        }

                        if (p.Solid[c + y] >= 2) px = Air;
                    }

                    plan[j * side + i] = px;
                }

                GeologyReport.WritePng(plan, side, side, Path.Combine(Dir, "deep-carver-plan.png"));
                text.AppendLine($"  air voxels in the square: noise caves {caveVoxels}, added by the main carver {mainVoxels}, added by the deep carver {deepVoxels}");
                text.AppendLine($"deep-carver-plan.png: {-side / 2}…{side / 2 - 1} both ways, y 4…119 top-down; {deep} columns carved by the deep carver" +
                                (spot.run > 0 ? $"; floor of a deep tunnel at {spot.x} {spot.y} {spot.z}, eye {spot.x} {spot.y + 2} {spot.z} yaw {spot.yaw} ({spot.run}+ blocks of deep tunnel ahead)" : ""));
            }

            text.AppendLine($"total {watch.Elapsed.TotalSeconds:F0} s");
            File.WriteAllText(Path.Combine(Dir, "spots.txt"), text.ToString());
            TestContext.WriteLine(text.ToString());
        }

        /// <summary>
        ///     The gallery variants a script wrote to Temp/cave-shapes/variants/*.json (one graph each): per variant a plan of
        ///     the old-sea square, two cross-sections through the gallery corridors of the shots and a long cut along one
        ///     corridor (amber = gallery air). Writes Temp/cave-shapes/variants/&lt;name&gt;-*.png.
        /// </summary>
        [Test]
        [Timeout(3600000)]
        public void GalleryVariantsSheet_Report(){
            string dir = Path.Combine(Dir, "variants");
            Assume.That(Directory.Exists(dir), "no variants written");
            int2 sea = OldSea(true);
            const int side = 256;
            int2 lo = sea - side / 2;
            StringBuilder text = new();
            foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f)){
                string name = Path.GetFileNameWithoutExtension(file), json = File.ReadAllText(file);
                using CompiledNoiseGraph graph = Compile(json, name);
                using CompiledNoiseGraph only = Compile(GalleriesOnly(json), name + "-only");
                using Probes all = new(graph, _config);
                using Probes galleries = new(only, NoiseCavesOnly());
                Color32[] plan = new Color32[side * side];
                float[] level = new float[side * side];
                int columns = 0;
                for (int i = 0; i < side; i++)
                for (int j = 0; j < side; j++){
                    DensityProbeResult p = all.At(lo + new int2(i, j), out int c);
                    DensityProbeResult g = galleries.At(lo + new int2(i, j), out int cg);
                    Color32 px = Rock;
                    int lowest = -1;
                    for (int y = 26; y <= 140; y++){
                        if (g.Solid[cg + y] >= 2){
                            if (lowest < 0) lowest = y;
                            continue;
                        }

                        if (lowest < 0 && p.Solid[c + y] >= 2) px = Air;
                    }

                    if (lowest >= 0){
                        px = Gallery;
                        columns++;
                    }

                    plan[j * side + i] = px;
                    level[j * side + i] = lowest;
                }

                // Floor slope: floor height change between gallery columns 24 apart along x or z, per block (24 so the rough wall adds little).
                List<float> slopes = new();
                for (int i = 0; i + 24 < side; i++)
                for (int j = 0; j + 24 < side; j++){
                    float a = level[j * side + i];
                    if (a < 0) continue;
                    float bx = level[j * side + i + 24], bz = level[(j + 24) * side + i];
                    if (bx >= 0) slopes.Add(math.abs(bx - a) / 24f);
                    if (bz >= 0) slopes.Add(math.abs(bz - a) / 24f);
                }

                slopes.Sort();
                string Pct(float q) => slopes.Count == 0 ? "-" : (100f * slopes[(int)(q * (slopes.Count - 1))]).ToString("F0", CultureInfo.InvariantCulture) + " %";

                GeologyReport.WritePng(plan, side, side, Path.Combine(dir, $"{name}-plan.png"));
                Cut(all, galleries, new int2(-1534, 2753), new int2(1, 0), 48, 40, 80, Path.Combine(dir, $"{name}-cross2.png"));
                Cut(all, galleries, new int2(-1645, 2797), new int2(0, 1), 48, 40, 80, Path.Combine(dir, $"{name}-cross1.png"));
                Cut(all, galleries, new int2(-1700, 2821), new int2(1, 0), 256, 30, 110, Path.Combine(dir, $"{name}-along1.png"));
                text.AppendLine($"{name}: {columns} gallery columns in the plan {lo.x}…{lo.x + side - 1} × {lo.y}…{lo.y + side - 1}; " +
                                $"floor slope over 24 blocks p50 {Pct(0.5f)}, p90 {Pct(0.9f)}, max {Pct(1f)} ({slopes.Count} pairs)");
            }

            File.WriteAllText(Path.Combine(dir, "variants.txt"), text.ToString());
            TestContext.WriteLine(text.ToString());
        }

        /// <summary>A vertical cut from <paramref name="start" /> along <paramref name="dir" />, y from <paramref name="y0" />; gallery air amber.</summary>
        private void Cut(Probes all, Probes galleries, int2 start, int2 dir, int length, int y0, int rows, string path){
            Color32[] px = new Color32[length * rows];
            for (int i = 0; i < length; i++){
                DensityProbeResult p = all.At(start + dir * i, out int c);
                DensityProbeResult g = galleries.At(start + dir * i, out int cg);
                for (int r = 0; r < rows; r++){
                    int y = y0 + r;
                    px[r * length + i] = g.Solid[cg + y] >= 2 && p.Voxels[c + y] == 0 ? Gallery : Colour(p, c, y);
                }
            }

            GeologyReport.WritePng(px, length, rows, path);
        }

        /// <summary>
        ///     Up to three places inside a gallery corridor for the in-game shots: a gallery column whose air run in the
        ///     world (from the gallery floor up) is 3…8 high, with the same gallery 6 blocks on along x or z, the eye 2 over the
        ///     floor and the view along the corridor.
        /// </summary>
        private static string Corridors(Probes all, Probes galleries, int2 lo, int side, int[] floor){
            StringBuilder s = new();
            int found = 0;
            for (int j = 16; j < side - 16 && found < 3; j += 7)
            for (int i = 16; i < side - 16 && found < 3; i += 3){
                int y = floor[j * side + i];
                if (y == 0 || Run(all, lo + new int2(i, j), y) is < 3 or > 8) continue;
                for (int axis = 0; axis < 2; axis++){
                    int2 step = axis == 0 ? new int2(6, 0) : new int2(0, 6);
                    int2 a = new int2(i, j) + step, b = new int2(i, j) - step;
                    int ya = floor[a.y * side + a.x], yb = floor[b.y * side + b.x];
                    if (ya == 0 || yb == 0 || math.abs(ya - y) > 2 || math.abs(yb - y) > 2) continue;
                    if (Run(all, lo + a, ya) is < 3 or > 8 || Run(all, lo + b, yb) is < 3 or > 8) continue;
                    s.AppendLine($"  inside a gallery corridor: eye {lo.x + i} {y + 2} {lo.y + j} yaw {(axis == 0 ? 90 : 0)} (floor y {y})");
                    found++;
                    j += 40;
                    break;
                }
            }

            return s.ToString();
        }

        /// <summary>The air run of the world column from <paramref name="y" /> up (0 when <paramref name="y" /> is not air).</summary>
        private static int Run(Probes all, int2 column, int y){
            DensityProbeResult p = all.At(column, out int c);
            int run = 0;
            while (y + run < H && p.Voxels[c + y + run] == 0) run++;
            return run;
        }

        /// <summary>
        ///     The nearest chunk, on a grid 256 blocks apart, whose corners all lie well inside the old sea (and, with
        ///     <paramref name="land" />, whose preliminary surface lies 8 or more over the sea on every corner).
        /// </summary>
        private int2 OldSea(bool land){
            const float border = .02f;
            for (int ring = 0; ring <= 24; ring++)
            for (int i = -ring; i <= ring; i++)
            for (int j = -ring; j <= ring; j++){
                if (math.max(math.abs(i), math.abs(j)) != ring) continue;
                int2 o = new int2(i, j) * 256;
                int2[] points = Enumerable.Range(0, 25).Select(k => o + new int2(k % 5, k / 5) * 32 - 64).ToArray();
                float[] v = GraphEvaluator.SamplePoints(_graphs["M"], _config.Seed, points, new[]{ "province_a", "province_b", GraphOutputs.PreliminarySurface }, out _);
                bool inside = true;
                for (int p = 0; p < points.Length && inside; p++)
                    inside = v[p * 3] > border && v[p * 3 + 1] < -border && (!land || v[p * 3 + 2] >= _config.WaterLevel + 8);
                if (inside) return o;
            }

            Assert.Fail($"no old-sea spot{(land ? " under land" : "")} within 6144 blocks");
            return default;
        }
    }
}
