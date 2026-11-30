using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;

namespace Engine.Editor.WorldGen{
    /// <summary>One feature type's rows of the world report for one seed (§13.5, V6g G2).</summary>
    public sealed class FeatureReportRow{
        public string Name;
        public int Count;

        /// <summary>Features per 100 km² of world (all of it, land and sea).</summary>
        public double Per100Km2;

        /// <summary>The median distance from a feature to the nearest other feature of its type, in blocks; NaN with fewer than two.</summary>
        public double MedianNearest;

        /// <summary>The radius range found.</summary>
        public int RadiusMin, RadiusMax;

        /// <summary>The feature nearest to the world origin (the tour spot), when there is one.</summary>
        public int2? NearestToOrigin;
    }

    /// <summary>
    ///     The feature rows of the world report (§13.5, V6g G2): per type, the features per 100 km² and the median
    ///     nearest-neighbour distance on a square world around the origin, from <see cref="FeatureList.Find" />, the
    ///     chunk's own rule.
    /// </summary>
    public static class FeatureReport{
        public static FeatureReportRow[] Run(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int extent = GeologyReport.DefaultExtent){
            int2 lo = new(-extent / 2), hi = lo + extent - 1;
            Feature[] all = FeatureList.Find(graph, worldGen, lo, hi);
            FeatureReportRow[] rows = new FeatureReportRow[worldGen.Features.Count];
            double km2 = (double)extent * extent / 1e6;
            for (int t = 0; t < rows.Length; t++){
                int type = t;
                // The list also holds centres within the type's margin outside the square; count only those inside.
                List<Feature> own = all.Where(f => f.Type == type && math.all(f.Centre >= lo) && math.all(f.Centre <= hi)).ToList();
                FeatureReportRow r = new(){
                    Name = worldGen.Features.Types[t].Name.ToString(), Count = own.Count, Per100Km2 = own.Count / km2 * 100,
                    RadiusMin = own.Count > 0 ? own.Min(f => f.Radius) : 0, RadiusMax = own.Count > 0 ? own.Max(f => f.Radius) : 0
                };
                List<double> nearest = new();
                foreach (Feature f in own){
                    long best = long.MaxValue;
                    foreach (Feature g in own){
                        if (g.Centre.Equals(f.Centre)) continue;
                        long dx = g.Centre.x - f.Centre.x, dz = g.Centre.y - f.Centre.y;
                        best = Math.Min(best, dx * dx + dz * dz);
                    }

                    if (best != long.MaxValue) nearest.Add(Math.Sqrt(best));
                }

                nearest.Sort();
                r.MedianNearest = nearest.Count == 0 ? double.NaN : nearest[nearest.Count / 2];
                if (own.Count > 0) r.NearestToOrigin = own.OrderBy(f => math.lengthsq((float2)f.Centre)).First().Centre;
                rows[t] = r;
            }

            return rows;
        }

        public static string Text(uint seed, int extent, IEnumerable<FeatureReportRow> rows){
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder s = new();
            s.AppendLine(string.Format(inv, "Features (V6g G2), seed {0}: {1}² blocks", seed, extent));
            foreach (FeatureReportRow r in rows)
                s.AppendLine(string.Format(inv, "  {0,-10} {1,5} features, {2,6:0.00} per 100 km², median nearest {3,6:0} blocks, radius {4}…{5}{6}", r.Name,
                    r.Count, r.Per100Km2, r.MedianNearest, r.RadiusMin, r.RadiusMax,
                    r.NearestToOrigin is{ } at ? string.Format(inv, ", nearest to the origin at ({0}, {1})", at.x, at.y) : ""));
            return s.ToString();
        }
    }
}
