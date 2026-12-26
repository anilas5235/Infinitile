using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Editor.WorldGen{
    /// <summary>One biome's strata rows of the world report for one seed (§13.5).</summary>
    public sealed class StrataReportRow{
        public string Biome;

        /// <summary>Land columns sampled (one block² each).</summary>
        public long Columns;

        /// <summary>Share of the columns whose top voxel is rock (the rock class or a strata voxel).</summary>
        public double ExposedRock;

        /// <summary>Share of the columns whose top voxel P6b changed (strata at the surface).</summary>
        public double ExposedStrata;

        /// <summary>Share of the host voxels between DeepSlateFull and the top that P6b changed (strata underground).</summary>
        public double UndergroundStrata;

        /// <summary>Changes of the top voxel between neighbouring bare-rock columns along x, per 100 blocks of bare rock (the outcrop rings).</summary>
        public double RingsPer100;

        /// <summary>Datum minus the top terrain voxel, p50 and p90, in blocks.</summary>
        public double DatumP50, DatumP90;

        /// <summary>Ore voxels per km² with and without P6b.</summary>
        public double OresPerKm2, OresPerKm2Without;
    }

    /// <summary>
    ///     The strata rows of the world report (§13.5): a grid of chunks probed with and without P6b, every column
    ///     filed under its hard biome. Gives the rock share exposed and underground, the outcrop rings, the datum against
    ///     the surface and the ores per km², the numbers the look tour and the ore guard (AD-70) read.
    /// </summary>
    public static class StrataReport{
        public const int DefaultExtent = 8192, DefaultStep = 256;
        private const int Size = DensityLayout.ChunkSize, Height = DensityLayout.Height;

        private sealed class Acc{
            public long Columns, Rock, Exposed, Hosts, Changed, RockRun, Rings, Ores, OresWithout;
            public readonly List<float> Datum = new();
        }

        /// <summary>
        ///     Probes one chunk every <paramref name="step" /> blocks on a square of <paramref name="extent" /> blocks around
        ///     the origin, twice (with and without P6b). <paramref name="worldGen" /> needs the strata and the voxel ids of the
        ///     shipped surface (<see cref="DensityFixture.UseShippedSurface" />).
        /// </summary>
        public static StrataReportRow[] Run(CompiledNoiseGraph graph, in WorldGenConfig worldGen, BiomeLayout layout, int extent = DefaultExtent, int step = DefaultStep){
            if (!worldGen.Strata.IsCreated || worldGen.Strata.Count == 0) throw new ArgumentException("the config has no strata rules");
            CaveConfig caves = worldGen.Caves;
            HashSet<ushort> ruleVoxels = new(), explicitHosts = new(), ores = new();
            for (int r = 0; r < worldGen.Strata.Count; r++) ruleVoxels.Add(worldGen.Strata.Rules[r].Voxel);
            for (int i = 0; i < worldGen.Strata.Hosts.Length; i++) explicitHosts.Add(worldGen.Strata.Hosts[i]);
            for (int r = 0; r < caves.Ores.Length; r++){
                if (caves.Ores[r].Ore != 0) ores.Add(caves.Ores[r].Ore);
                if (caves.Ores[r].DeepOre != 0) ores.Add(caves.Ores[r].DeepOre);
            }

            foreach (ushort lime in caves.LimeOre)
                if (lime != 0) ores.Add(lime);

            bool Rock(ushort v){
                return ruleVoxels.Contains(v) || (v < caves.HostClass.Length && caves.HostClass[v] == CaveConfig.RockHost);
            }

            WorldGenConfig without = worldGen;
            without.Strata = Engine.Scripts.WorldGen.Geology.StrataConfig.Empty(Allocator.Persistent);
            Acc[] acc = new Acc[layout.Biomes.Count];
            for (int i = 0; i < acc.Length; i++) acc[i] = new Acc();
            try{
                int lo = -extent / 2;
                for (int ox = lo; ox < lo + extent; ox += step)
                for (int oz = lo; oz < lo + extent; oz += step){
                    int2 origin = new(ox, oz);
                    using DensityProbeResult on = DensityProbe.Run(graph, worldGen, origin);
                    using DensityProbeResult off = DensityProbe.Run(graph, without, origin);
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++){
                        int c = x * Size + z, top = on.Heightmap[c];
                        byte biome = on.Biomes[c];
                        if (top < 0 || biome >= acc.Length) continue;
                        Acc a = acc[biome];
                        int column = c * Height;
                        ushort t = on.Voxels[column + top];
                        a.Columns++;
                        if (Rock(t)) a.Rock++;
                        if (t != off.Voxels[column + top]) a.Exposed++;
                        if (!float.IsNaN(on.Datum[c])) a.Datum.Add(on.Datum[c] - top);
                        for (int y = 0; y <= top; y++){
                            ushort before = off.Voxels[column + y], after = on.Voxels[column + y];
                            if (ores.Contains(after)) a.Ores++;
                            if (ores.Contains(before)) a.OresWithout++;
                            if (y < caves.DeepSlateFull) continue;
                            if (explicitHosts.Contains(before) || (before < caves.HostClass.Length && caves.HostClass[before] == CaveConfig.RockHost)){
                                a.Hosts++;
                                if (before != after) a.Changed++;
                            }
                        }

                        if (x == 0) continue;
                        int p = (x - 1) * Size + z, ptop = on.Heightmap[p];
                        if (ptop < 0 || on.Biomes[p] != biome) continue;
                        ushort pt = on.Voxels[p * Height + ptop];
                        if (!Rock(t) || !Rock(pt)) continue;
                        a.RockRun++;
                        if (t != pt) a.Rings++;
                    }
                }
            }
            finally{
                without.Strata.Dispose();
            }

            List<StrataReportRow> rows = new();
            for (int i = 0; i < acc.Length; i++){
                Acc a = acc[i];
                if (a.Columns == 0) continue;
                a.Datum.Sort();
                double km2 = a.Columns / 1e6;
                rows.Add(new StrataReportRow{
                    Biome = layout.Biomes[i].Name, Columns = a.Columns, ExposedRock = a.Rock / (double)a.Columns, ExposedStrata = a.Exposed / (double)a.Columns,
                    UndergroundStrata = a.Hosts == 0 ? 0 : a.Changed / (double)a.Hosts, RingsPer100 = a.RockRun == 0 ? 0 : a.Rings * 100.0 / a.RockRun,
                    DatumP50 = Percentile(a.Datum, .5), DatumP90 = Percentile(a.Datum, .9), OresPerKm2 = a.Ores / km2, OresPerKm2Without = a.OresWithout / km2
                });
            }

            return rows.ToArray();
        }

        /// <summary>The colours of the datum sheet's curves: the source, then one per stride.</summary>
        public static readonly Color32[] SheetColors ={ new(0, 0, 0, 255), new(220, 60, 40, 255), new(40, 120, 220, 255), new(30, 160, 60, 255) };

        /// <summary>
        ///     The datum sheet (the strata look, AD-80): a section along x at <paramref name="z" />, <paramref name="length" /> blocks
        ///     from <paramref name="x0" />, one pixel per block and y 0…<paramref name="height" />. The terrain (probed, grey)
        ///     and water (blue), <c>strata_datum_source</c> (black) and the datum for each stride (coloured).
        /// </summary>
        public static unsafe Color32[] DatumSection(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int x0, int z, int length, int height, int[] strides){
            Color32[] px = new Color32[length * height];
            Color32 sky = new(235, 240, 245, 255), ground = new(150, 140, 130, 255), water = new(90, 140, 210, 255);
            for (int i = 0; i < px.Length; i++) px[i] = sky;
            int cz = (int)math.floor(z / (float)Size) * Size, lz = z - cz;
            for (int ox = (int)math.floor(x0 / (float)Size) * Size; ox < x0 + length; ox += Size){
                using DensityProbeResult r = DensityProbe.Run(graph, worldGen, new int2(ox, cz));
                for (int lx = 0; lx < Size; lx++){
                    int x = ox + lx - x0;
                    if (x < 0 || x >= length) continue;
                    int top = r.Heightmap[lx * Size + lz];
                    for (int y = 0; y < height; y++){
                        bool solid = y <= top;
                        bool wet = !solid && y < worldGen.WaterLevel;
                        if (solid) px[y * length + x] = ground;
                        else if (wet) px[y * length + x] = water;
                    }
                }
            }

            int snapped0 = (int)math.floor(x0 / 4f) * 4, sz = (int)math.floor(z / 4f) * 4;
            int2[] raw = new int2[(length + 7) / 4 + 1];
            for (int i = 0; i < raw.Length; i++) raw[i] = new int2(snapped0 + i * 4, sz);
            float[] source = GraphEvaluator.SamplePoints(graph, worldGen.Seed, raw, new[]{ GraphOutputs.StrataDatumSource }, out _);
            for (int i = 0; i < raw.Length; i++) Dot(px, length, height, raw[i].x - x0, worldGen.Strata.DatumBase + source[i], SheetColors[0]);
            for (int s = 0; s < strides.Length; s++){
                int stride = strides[s];
                ControlRange(new int2(x0, z), new int2(x0 + length - 1, z), stride, out int2 first, out int2 last);
                int2 n = last - first + 1;
                int2[] points = new int2[n.x * n.y];
                for (int gz = 0; gz < n.y; gz++)
                for (int gx = 0; gx < n.x; gx++)
                    points[gz * n.x + gx] = (first + new int2(gx, gz)) * stride;
                float[] values = GraphEvaluator.SamplePoints(graph, worldGen.Seed, points, new[]{ GraphOutputs.StrataDatumSource }, out _);
                fixed (float* v = values)
                    for (int x = 0; x < length; x++)
                        Dot(px, length, height, x, worldGen.Strata.DatumBase + Engine.Scripts.WorldGen.Geology.Strata.DatumAt(new int2(x0 + x, z), stride, first, n.x, v),
                            SheetColors[1 + s % (SheetColors.Length - 1)]);
            }

            return px;
        }

        private static void ControlRange(int2 lo, int2 hi, int stride, out int2 first, out int2 last){
            Engine.Scripts.WorldGen.Geology.Strata.ControlRange(lo, hi, stride, out first, out last);
        }

        private static void Dot(Color32[] px, int width, int height, int x, float y, Color32 c){
            int yi = (int)math.round(y);
            if (x < 0 || x >= width) return;
            for (int d = -1; d <= 1; d++)
                if (yi + d >= 0 && yi + d < height)
                    px[(yi + d) * width + x] = c;
        }

        private static double Percentile(List<float> sorted, double q){
            return sorted.Count == 0 ? double.NaN : sorted[math.min(sorted.Count - 1, (int)(q * sorted.Count))];
        }

        public static string Text(uint seed, int extent, int step, IEnumerable<StrataReportRow> rows){
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder s = new();
            s.AppendLine(string.Format(inv, "Strata, seed {0}: one chunk every {1} blocks on {2}² blocks", seed, step, extent));
            s.AppendLine("  biome        columns  rock top  strata top  strata under  rings/100  datum-top p50/p90  ores/km² (without)");
            foreach (StrataReportRow r in rows.OrderByDescending(r => r.Columns))
                s.AppendLine(string.Format(inv, "  {0,-10} {1,9} {2,8:0.0 %} {3,10:0.0 %} {4,12:0.0 %} {5,10:0.0} {6,9:0} / {7,-6:0} {8,10:0} ({9:0}, {10:+0.0 %;-0.0 %})", r.Biome,
                    r.Columns, r.ExposedRock, r.ExposedStrata, r.UndergroundStrata, r.RingsPer100, r.DatumP50, r.DatumP90, r.OresPerKm2, r.OresPerKm2Without,
                    r.OresPerKm2Without > 0 ? r.OresPerKm2 / r.OresPerKm2Without - 1 : 0));
            return s.ToString();
        }
    }
}
