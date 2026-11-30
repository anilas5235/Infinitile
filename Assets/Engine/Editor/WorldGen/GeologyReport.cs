using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Editor.WorldGen{
    /// <summary>The geology rows of one seed (§10.14, §13.5, V6g G1).</summary>
    public sealed class GeologyReportSeed{
        public uint Seed;
        public string[] Names;
        public int Extent, Stride;

        /// <summary>Per province: share of all columns, share of the dry columns.</summary>
        public readonly double[] ProvinceShare = new double[GeologyLayer.ProvinceCount], ProvinceLandShare = new double[GeologyLayer.ProvinceCount];

        /// <summary>[biome][province]: the share of the biome's columns in each province.</summary>
        public double[,] BiomeProvince;

        /// <summary>Columns per biome (to skip rare biomes in the text).</summary>
        public long[] BiomeColumns;

        /// <summary>The fault region's share of the dry columns (test bound 8…12 %, DEC-318) and of all columns.</summary>
        public double FaultRegionLandShare, FaultRegionShare;

        /// <summary>Fault-trace length inside the fault region, in km per km² of region (Cauchy–Crofton from the grid's sign changes).</summary>
        public double TraceKmPerKm2;

        /// <summary>Samples where a biome border and a province border meet within one sample: how often the provinces follow the biomes.</summary>
        public double ProvinceBorderOnBiomeBorder;

        public readonly List<TourSpot> Tour = new();
    }

    /// <summary>
    ///     The geology rows of the world report (§13.5, V6g): from <see cref="BiomeColumnSampler" /> on the 4-block lattice, so
    ///     every sample's province, fault values, biome and wet flag equal the chunk's. Province shares of the world and per
    ///     biome, the fault region's share of the land, the fault-trace length per km² inside it, tour spots per province and
    ///     on a fault. <see cref="Sheet" /> paints the owner's overlay sheet.
    /// </summary>
    public static class GeologyReport{
        /// <summary>Default map: 24576² blocks at stride 32 (the provinces are about 3000 across, so 8 km holds too few).</summary>
        public const int DefaultExtent = 24576, DefaultStride = 32;

        public static GeologyReportSeed Run(CompiledNoiseGraph graph, BiomeLayout layout, in BiomeLayoutData data, uint seed, int extent = DefaultExtent,
            int stride = DefaultStride, int waterLevel = WorldGenSettings.DefaultWaterLevel){
            if (!GeologySlots.Of(graph).IsCreated) throw new ArgumentException("The graph has no geology outputs.");
            int nb = layout.Biomes.Count;
            GeologyReportSeed r = new(){
                Seed = seed,
                Names = layout.Palette(),
                Extent = extent,
                Stride = stride,
                BiomeProvince = new double[nb, GeologyLayer.ProvinceCount],
                BiomeColumns = new long[nb]
            };
            int side = extent / stride;
            float2[] points = new float2[side * side];
            int origin = -extent / 2;
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
                points[z * side + x] = new float2(origin + x * stride, origin + z * stride);
            using BiomeColumns c = BiomeColumnSampler.Sample(graph, data, seed, points, waterLevel: waterLevel);

            long[] province = new long[GeologyLayer.ProvinceCount], landProvince = new long[GeologyLayer.ProvinceCount];
            long[,] biomeProvince = new long[nb, GeologyLayer.ProvinceCount];
            long dry = 0, region = 0, dryRegion = 0, crossings = 0, provinceEdges = 0, provinceEdgesOnBiome = 0;
            int n = side * side;
            for (int i = 0; i < n; i++){
                int p = c.Province[i];
                bool isDry = c.Wet[i] == 0;
                bool inside = GeologyLayer.InFaultRegion(c.FaultRegion[i]);
                province[p]++;
                if (isDry){
                    dry++;
                    landProvince[p]++;
                    if (inside) dryRegion++;
                }

                if (inside) region++;
                byte b = c.Biome[i];
                if (b < nb){
                    r.BiomeColumns[b]++;
                    biomeProvince[b, p]++;
                }

                int x = i % side, z = i / side;
                if (x + 1 < side) Edge(c, i, i + 1, ref crossings, ref provinceEdges, ref provinceEdgesOnBiome);
                if (z + 1 < side) Edge(c, i, i + side, ref crossings, ref provinceEdges, ref provinceEdgesOnBiome);
            }

            for (int p = 0; p < GeologyLayer.ProvinceCount; p++){
                r.ProvinceShare[p] = (double)province[p] / n;
                r.ProvinceLandShare[p] = dry > 0 ? (double)landProvince[p] / dry : 0;
            }

            for (int b = 0; b < nb; b++)
            for (int p = 0; p < GeologyLayer.ProvinceCount; p++)
                r.BiomeProvince[b, p] = r.BiomeColumns[b] > 0 ? (double)biomeProvince[b, p] / r.BiomeColumns[b] : 0;
            r.FaultRegionLandShare = dry > 0 ? (double)dryRegion / dry : 0;
            r.FaultRegionShare = (double)region / n;
            // Cauchy–Crofton: a curve of length L crosses a square grid of spacing d about 4 L / (π d) times.
            double length = crossings * math.PI * stride / 4.0, area = (double)region * stride * stride;
            r.TraceKmPerKm2 = area > 0 ? length / 1000.0 / (area / 1e6) : 0;
            r.ProvinceBorderOnBiomeBorder = provinceEdges > 0 ? (double)provinceEdgesOnBiome / provinceEdges : 0;

            for (int p = 0; p < GeologyLayer.ProvinceCount; p++)
                if (BiomeLocator.FindProvince(graph, data, seed, int2.zero, (Province)p, out int2 at, out int top, waterLevel))
                    r.Tour.Add(new TourSpot{ What = $"nearest {GeologyNames.Provinces[p]} land", X = at.x, Z = at.y, Y = top + 1 });
            if (BiomeLocator.FindFault(graph, data, seed, int2.zero, out int2 fault, out int faultTop, waterLevel))
                r.Tour.Add(new TourSpot{ What = "nearest fault trace on land", X = fault.x, Z = fault.y, Y = faultTop + 1 });
            return r;
        }

        private static void Edge(BiomeColumns c, int i, int j, ref long crossings, ref long provinceEdges, ref long onBiome){
            if (GeologyLayer.InFaultRegion(c.FaultRegion[i]) && GeologyLayer.InFaultRegion(c.FaultRegion[j]) &&
                GeologyLayer.FaultSide(c.FaultField[i]) != GeologyLayer.FaultSide(c.FaultField[j]))
                crossings++;
            if (c.Province[i] == c.Province[j]) return;
            provinceEdges++;
            if (c.Biome[i] != c.Biome[j]) onBiome++;
        }

        public static string Text(GeologyReportSeed r){
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder s = new();
            s.AppendLine(string.Format(inv, "Geology (V6g G1), seed {0}: {1}² blocks at stride {2}", r.Seed, r.Extent, r.Stride));
            s.Append("  province share of the world / of the land:");
            for (int p = 0; p < GeologyLayer.ProvinceCount; p++)
                s.Append(string.Format(inv, " {0} {1:P1} / {2:P1};", GeologyNames.Provinces[p], r.ProvinceShare[p], r.ProvinceLandShare[p]));
            s.AppendLine();
            s.AppendLine(string.Format(inv, "  fault region: {0:P1} of the land (test bound 8…12 %), {1:P1} of the world; trace {2:0.00} km per km² of region",
                r.FaultRegionLandShare, r.FaultRegionShare, r.TraceKmPerKm2));
            s.AppendLine(string.Format(inv, "  province borders that are also biome borders: {0:P1} (low = provinces cross the biomes)",
                r.ProvinceBorderOnBiomeBorder));
            s.AppendLine("  province share per biome (biomes with at least 0.5 % of the map):");
            long total = 0;
            foreach (long n in r.BiomeColumns) total += n;
            for (int b = 0; b < r.BiomeColumns.Length; b++){
                if (total == 0 || r.BiomeColumns[b] < total / 200) continue;
                s.Append(string.Format(inv, "    {0,-14}", r.Names[b]));
                for (int p = 0; p < GeologyLayer.ProvinceCount; p++) s.Append(string.Format(inv, " {0} {1,6:P1}", GeologyNames.Provinces[p], r.BiomeProvince[b, p]));
                s.AppendLine();
            }

            foreach (TourSpot spot in r.Tour) s.AppendLine("  tour: " + spot);
            return s.ToString();
        }

        /// <summary>Colours of the provinces in the sheet, by <see cref="Province" /> value (shield, old sea, folded, volcanic).</summary>
        public static readonly Color32[] ProvinceColors ={ new(214, 170, 90, 255), new(80, 150, 210, 255), new(120, 190, 110, 255), new(200, 80, 80, 255) };

        /// <summary>Colours of the feature types in the preview overlay, by row (repeating): magenta, dark orange, teal, purple.</summary>
        public static readonly Color32[] FeatureColors ={ new(220, 40, 200, 255), new(200, 90, 0, 255), new(0, 140, 140, 255), new(110, 40, 170, 255) };

        /// <summary>
        ///     The owner's overlay sheet for one seed (V6g G1 look check): two panels side by side over
        ///     <paramref name="extent" />² blocks around <paramref name="center" /> at <paramref name="stride" />. Left: the hard
        ///     biomes with the province borders (white, 2 px), the fault region hatched red and the fault traces inside it in
        ///     black. Right: the provinces in <see cref="ProvinceColors" /> with the biome borders in thin dark lines and the
        ///     same fault traces. Row 0 is the smallest z (Texture2D's bottom row).
        /// </summary>
        public static Color32[] Sheet(CompiledNoiseGraph graph, in BiomeLayoutData data, IReadOnlyList<Color32> biomeColors, uint seed, int2 center, int extent,
            int stride, out int width, out int height, int waterLevel = WorldGenSettings.DefaultWaterLevel){
            int side = extent / stride;
            width = 2 * side;
            height = side;
            float2[] points = new float2[side * side];
            int2 origin = GraphPoints.Snap(center - extent / 2);
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
                points[z * side + x] = origin + new float2(x * stride, z * stride);
            using BiomeColumns c = BiomeColumnSampler.Sample(graph, data, seed, points, waterLevel: waterLevel);
            Color32[] pixels = new Color32[width * height];
            Color32 white = new(255, 255, 255, 255), black = new(0, 0, 0, 255), dark = new(40, 40, 40, 255), red = new(220, 30, 30, 255);
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++){
                int i = z * side + x;
                byte b = c.Biome[i];
                Color32 biome = b < biomeColors.Count ? biomeColors[b] : black;
                bool inside = GeologyLayer.InFaultRegion(c.FaultRegion[i]);
                bool trace = inside && Changes(c, side, x, z, k => GeologyLayer.FaultSide(c.FaultField[k]), 1);
                bool provinceBorder = Changes(c, side, x, z, k => c.Province[k], 1);
                bool biomeBorder = Changes(c, side, x, z, k => c.Biome[k], 0);

                Color32 left = biome;
                if (inside && ((x + z) & 7) < 2) left = Color32.Lerp(left, red, 0.6f);
                if (provinceBorder) left = white;
                if (trace) left = black;
                pixels[z * width + x] = left;

                Color32 right = ProvinceColors[c.Province[i] & 3];
                if (c.Wet[i] != 0) right = Color32.Lerp(right, new Color32(20, 30, 60, 255), 0.35f);
                if (biomeBorder) right = dark;
                if (trace) right = black;
                pixels[z * width + side + x] = right;
            }

            return pixels;
        }

        /// <summary>True when the value at (x, z) differs from a neighbour within <paramref name="reach" /> samples (0: right and up only).</summary>
        private static bool Changes(BiomeColumns c, int side, int x, int z, Func<int, int> value, int reach){
            int v = value(z * side + x);
            int lo = -reach, hi = math.max(1, reach);
            for (int dz = lo; dz <= hi; dz++)
            for (int dx = lo; dx <= hi; dx++){
                if ((dx == 0 && dz == 0) || (reach == 0 && dx != 0 && dz != 0)) continue;
                int nx = x + dx, nz = z + dz;
                if (nx < 0 || nz < 0 || nx >= side || nz >= side) continue;
                if (value(nz * side + nx) != v) return true;
            }

            return false;
        }

        /// <summary>The sheet as a PNG file.</summary>
        public static void WritePng(Color32[] pixels, int width, int height, string path){
            Texture2D texture = new(width, height, TextureFormat.RGBA32, false){ hideFlags = HideFlags.HideAndDontSave };
            try{
                texture.SetPixels32(pixels);
                texture.Apply(false);
                System.IO.File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally{
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }
    }
}
