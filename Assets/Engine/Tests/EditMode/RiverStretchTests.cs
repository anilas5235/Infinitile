using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>The river stretches of the karst galleries (§10.19): seldom, closed on every side also across the chunks, with dry banks.</summary>
    public sealed class RiverStretchTests{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height, Half = 4096;

        private CompiledNoiseGraph _graph;
        private readonly Dictionary<uint, WorldGenConfig> _configs = new();

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(DensityFixture.WorldGenSettingsPath);
            foreach (uint seed in BiomeWorldReport.Seeds){
                FixtureVoxelIds ids = new();
                WorldGenConfig cfg = shipped.ToConfigWithVoxelIds((int)seed, ids.Id, Allocator.Persistent, ids.VariantOf, ids.InLiquidOf, ids.LayersOf);
                cfg.Seed = seed;
                DensityFixture.UseShippedSurface(ref cfg, _graph);
                _configs[seed] = cfg;
            }
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (WorldGenConfig cfg in _configs.Values) cfg.Dispose();
            _configs.Clear();
            _graph?.Dispose();
        }

        private static IEnumerable<(float2 centre, float radius)> Circles(in WorldGenConfig cfg){
            List<(float2, float)> all = new();
            int k = Half / RiverStretchPass.Region;
            for (int x = -k; x < k; x++)
            for (int z = -k; z < k; z++)
                if (RiverStretchPass.Circle(new int2(x, z), cfg.Seed, cfg.Caves.RiverChance, out float2 centre, out float radius))
                    all.Add((centre, radius));
            return all;
        }

        /// <summary>The first <paramref name="each" /> circles of every seed that hold a river.</summary>
        private IEnumerable<(uint seed, float2 centre, float radius, LocatedColumn place, int columns)> Rivers(int each){
            foreach (uint seed in BiomeWorldReport.Seeds){
                int found = 0;
                foreach ((float2 centre, float radius) in Circles(_configs[seed]).OrderBy(c => math.lengthsq(c.centre))){
                    if (found == each) break;
                    if (!RiverStretchLocator.InCircle(_graph, _configs[seed], centre, radius, out LocatedColumn place, out int columns)) continue;
                    found++;
                    yield return (seed, centre, radius, place, columns);
                }
            }
        }

        [Test]
        public void Rivers_AreSeldom(){
            StringBuilder s = new();
            int rivers = 0;
            double km2 = 0;
            foreach (uint seed in BiomeWorldReport.Seeds.Take(2)){
                int own = 0;
                foreach ((float2 centre, float radius) in Circles(_configs[seed])){
                    if (!RiverStretchLocator.InCircle(_graph, _configs[seed], centre, radius, out LocatedColumn place, out int columns)) continue;
                    own++;
                    if (own <= 12) s.AppendLine($"  seed {seed}: circle {(int2)centre} radius {radius:0}: {columns} columns, best at ({place.At.x}, {place.Top}, {place.At.y})");
                }

                int side = 2 * (Half / RiverStretchPass.Region) * RiverStretchPass.Region;
                s.AppendLine($"seed {seed}: {own} rivers");
                rivers += own;
                km2 += side * (double)side / 1e6;
            }

            TestContext.WriteLine($"{rivers} rivers on {km2:0} km²: {rivers / km2:0.00} per km²\n{s}");
            Assert.That(rivers / km2, Is.InRange(.05, 1.0));
        }

        /// <summary>
        ///     Against the same chunks without rivers: the river's water has rock or water under it and on its four sides, in every
        ///     chunk and across their edges, open air over it, and never lava beside it; what was opened over it touches no older fluid.
        /// </summary>
        [Test]
        public void Rivers_AreClosed_AcrossTheChunks(){
            List<string> bad = new();
            foreach ((uint seed, float2 centre, float radius, LocatedColumn place, int columns) in Rivers(1)){
                WorldGenConfig cfg = _configs[seed], bare = cfg;
                bare.Caves.RiverChance = 0f;
                int2 lo = (int2)math.floor((centre - radius) / N) - 1, hi = (int2)math.floor((centre + radius) / N) + 1;
                Dictionary<int2, (byte[] with, byte[] without)> chunks = new();
                long dams = 0;
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.y; z <= hi.y; z++){
                    using DensityProbeResult a = DensityProbe.Run(_graph, cfg, new int2(x, z) * N, DensityChunk.PassTerrain);
                    if (a.Counters.Caves.RiverChunks == 0 && math.any(new int2(x, z) == lo | new int2(x, z) == hi)) Assert.AreEqual(0, a.Counters.Caves.RiverColumns);
                    using DensityProbeResult b = DensityProbe.Run(_graph, bare, new int2(x, z) * N, DensityChunk.PassTerrain);
                    dams += a.Counters.Caves.RiverDamVoxels;
                    chunks[new int2(x, z)] = (a.Solid.ToArray(), b.Solid.ToArray());
                }

                byte At(int3 p, bool river){
                    int2 c = (int2)math.floor((float2)p.xz / N);
                    if (!chunks.TryGetValue(c, out (byte[] with, byte[] without) chunk)) return 1;
                    int2 l = p.xz - c * N;
                    return (river ? chunk.with : chunk.without)[(l.x * N + l.y) * H + p.y];
                }

                int water = 0, leaks = 0, under = 0, lava = 0, capped = 0, opened = 0, filled = 0, banks = 0, steps = 0, edge = 0;
                string where = "";
                HashSet<int> levels = new();
                int3[] sides ={ new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1) };
                foreach (int2 c in chunks.Keys)
                    for (int x = 0; x < N; x++)
                    for (int z = 0; z < N; z++)
                    for (int y = 60; y < 140; y++){
                        int3 p = new(c.x * N + x, y, c.y * N + z);
                        byte now = At(p, true), old = At(p, false);
                        if (now == old) continue;
                        if (now == 1) filled++;
                        if (now == 2){
                            opened++;
                            if (sides.Any(d => At(p + d, true) is 3 or 4) || At(p + new int3(0, 1, 0), true) is 3 or 4){
                                leaks++;
                                if (leaks < 4) where += $"{p} opened beside a fluid; ";
                            }
                        }

                        if (now != CavePass.Flooded) continue;
                        water++;
                        if (At(p - new int3(0, 1, 0), true) is 2 or 3) under++;
                        foreach (int3 d in sides){
                            byte side = At(p + d, true);
                            if (side == 2){
                                leaks++;
                                bool seam = math.any((int2)math.floor((float2)(p + d).xz / N) != c);
                                if (seam) edge++;
                                if (leaks < 4) where += $"{p} open toward {d}{(seam ? " in the next chunk" : "")}; ";
                            }

                            if (side == 3) lava++;
                        }

                        byte over = At(p + new int3(0, 1, 0), true);
                        if (over == CavePass.Flooded) continue;
                        if (over != 2) capped++;
                        levels.Add(y);
                        if (sides.Any(d => At(p + d, true) == 1 && At(p + d + new int3(0, 1, 0), true) == 2 && At(p + d + new int3(0, 2, 0), true) == 2)) banks++;
                    }

                string text = $"seed {seed}, circle {(int2)centre} radius {radius:0}: {columns} columns, {water} water, {opened} opened, {filled} filled, {banks} with a dry bank beside, levels {levels.DefaultIfEmpty().Min()}…{levels.DefaultIfEmpty().Max()}; " +
                              $"{leaks} leaks ({edge} at seams), {under} over a hole, {lava} beside lava, {capped} under rock, {dams} of dams; best at ({place.At.x}, {place.Top}, {place.At.y}) {where}";
                TestContext.WriteLine(text);
                Assert.Greater(water, 0, text);
                // Where the level steps, a dam does.
                if (levels.Count > 1) Assert.Greater(dams, 0, text);
                if (leaks + under + lava + capped > 0) bad.Add(text);
            }

            CollectionAssert.IsEmpty(bad, string.Join("\n", bad));
        }
    }
}
