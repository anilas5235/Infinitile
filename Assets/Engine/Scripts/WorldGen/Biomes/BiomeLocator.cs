using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Biomes{
    /// <summary>One place a <see cref="BiomeLocator" /> search found: the column, its top terrain voxel and whether it is wet.</summary>
    public readonly struct LocatedColumn{
        public readonly int2 At;
        public readonly int Top;
        public readonly bool Wet;

        public LocatedColumn(int2 at, int top, bool wet){
            At = at;
            Top = top;
            Wet = wet;
        }
    }

    /// <summary>
    ///     Finds places from the 2D program and the biome lookup without generating chunks (§13.6, DEC-160): the nearest
    ///     column of a biome, the nearest river water, the nearest cave mouth, and the highest peak nearby. Searches square rings on a 16-block grid outwards, then
    ///     refines on the 4-block lattice, where <see cref="BiomeColumnSampler" /> gives the chunk's own values. Pass the
    ///     world's water level so the wetness test runs where the chunks run it (AD-40).
    /// </summary>
    public static class BiomeLocator{
        /// <summary>The coarse search grid, and how far the biome search goes.</summary>
        public const int Step = 16, MaxBiomeRadius = 20000;

        /// <summary>How far the peak search looks around the start.</summary>
        public const int PeakRadius = 2048;

        /// <summary>How far apart the places of a search for several lie at least (<c>locate &lt;target&gt; &lt;count&gt;</c>).</summary>
        public const int PlaceSeparation = 256;

        /// <summary>Rings sampled per round of the biome search.</summary>
        private const int RingsPerRound = 32;

        /// <summary>
        ///     The river weight a river column needs: the river bed rule's threshold (SurfaceRules.json
        ///     <c>river_bed</c>), so the found column has the river's bed and water.
        /// </summary>
        public const float RiverMin = 0.3f;

        /// <summary>The entrance mask a cave mouth column needs: fully inside, where the caverns' band reaches the surface (§10.2).</summary>
        public const float CaveEntranceMin = 1f;

        /// <summary>
        ///     The column of biome <paramref name="biome" /> nearest to <paramref name="from" /> (x, z) within
        ///     <see cref="MaxBiomeRadius" />, with its top terrain voxel; false when none is found.
        /// </summary>
        public static bool FindBiome(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, byte biome, out int2 at, out int top,
            out bool wet, int waterLevel = WorldGenSettings.DefaultWaterLevel, int count = 1, List<LocatedColumn> places = null){
            return FindNearest(graph, layout, seed, from, (c, i) => c.Biome[i] == biome, out at, out top, out wet, waterLevel, false, count, places);
        }

        /// <summary>
        ///     The nearest wet column with a river weight of at least <see cref="RiverMin" /> (§9.2) within
        ///     <see cref="MaxBiomeRadius" />; false when none is found or the graph has no river output.
        /// </summary>
        public static bool FindRiver(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, out int2 at, out int top, out bool wet,
            int waterLevel = WorldGenSettings.DefaultWaterLevel, int count = 1, List<LocatedColumn> places = null){
            if (graph.Output(GraphOutputs.River) is not{ BoundOnly: false, LatticeValue: >= 0 }){
                at = default;
                top = -1;
                wet = false;
                return false;
            }

            return FindNearest(graph, layout, seed, from, (c, i) => c.River[i] >= RiverMin && c.Wet[i] != 0, out at, out top, out wet, waterLevel, false,
                count, places);
        }

        /// <summary>
        ///     The nearest frozen river water within <see cref="MaxBiomeRadius" />: a <see cref="FindRiver" /> column that is
        ///     cold enough for river ice at the wetness layer (<see cref="SurfaceRules.RiverIceTemperature" />, DEC-207), the
        ///     same temperature test the chunks' <c>frozen_river</c> flag makes (AD-48). False when none is found, or the graph
        ///     has no river or temperature output, or the rules freeze no rivers.
        /// </summary>
        public static bool FindFrozenRiver(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, in SurfaceRules rules, out int2 at,
            out int top, out bool wet, int waterLevel = WorldGenSettings.DefaultWaterLevel, int count = 1, List<LocatedColumn> places = null){
            if (rules.RiverIce < 0 || graph.Output(GraphOutputs.River) is not{ BoundOnly: false, LatticeValue: >= 0 } ||
                graph.Output(GraphOutputs.Temperature) is not{ BoundOnly: false, LatticeValue: >= 0 }){
                at = default;
                top = -1;
                wet = false;
                return false;
            }

            SurfaceRules r = rules;
            int y = DensityLayout.WetnessY(waterLevel);
            // Climate parameter 0 is the temperature: the graph output the rules' temperature slot reads.
            return FindNearest(graph, layout, seed, from,
                (c, i) => c.River[i] >= RiverMin && c.Wet[i] != 0 && r.ColdAt(y, c.Climate[i], 0f, r.RiverIceTemperature), out at, out top, out wet,
                waterLevel, true, count, places);
        }

        /// <summary>
        ///     The nearest dry column inside the cave entrance mask (<see cref="CaveEntranceMin" />, §10.2, DEC-153) within
        ///     <see cref="MaxBiomeRadius" />: there the halls rise to the surface, so a large cave mouth opens on it or
        ///     close by; false when none is found or the graph has no cave_entrance output.
        /// </summary>
        public static bool FindCaveMouth(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, out int2 at, out int top,
            int waterLevel = WorldGenSettings.DefaultWaterLevel, int count = 1, List<LocatedColumn> places = null){
            if (graph.Output(GraphOutputs.CaveEntrance) is not{ BoundOnly: false, LatticeValue: >= 0 }){
                at = default;
                top = -1;
                return false;
            }

            return FindNearest(graph, layout, seed, from, (c, i) => c.CaveEntrance[i] >= CaveEntranceMin && c.Wet[i] == 0, out at, out top, out _, waterLevel,
                false, count, places);
        }

        /// <summary>
        ///     The nearest dry column of province <paramref name="province" /> (§10.10, AD-81) within <see cref="MaxBiomeRadius" />;
        ///     false when none is found or the graph has no geology outputs.
        /// </summary>
        public static bool FindProvince(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, Province province, out int2 at,
            out int top, int waterLevel = WorldGenSettings.DefaultWaterLevel, int count = 1, List<LocatedColumn> places = null){
            if (!GeologySlots.Of(graph).IsCreated){
                at = default;
                top = -1;
                return false;
            }

            byte p = (byte)province;
            return FindNearest(graph, layout, seed, from, (c, i) => c.Province[i] == p && c.Wet[i] == 0, out at, out top, out _, waterLevel, false, count,
                places);
        }

        /// <summary>
        ///     How close to the fault trace a <c>locate fault</c> column lies: |fault_field| below this, about 7 blocks at the
        ///     field's usual slope (the 16-block search grid crosses the trace within 8 blocks).
        /// </summary>
        public const float FaultBand = 0.03f;

        /// <summary>
        ///     The nearest dry column on a fault trace inside the fault region (§10.10, DEC-318) within
        ///     <see cref="MaxBiomeRadius" />; false when none is found or the graph has no geology outputs.
        /// </summary>
        public static bool FindFault(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, out int2 at, out int top,
            int waterLevel = WorldGenSettings.DefaultWaterLevel, int count = 1, List<LocatedColumn> places = null){
            if (!GeologySlots.Of(graph).IsCreated){
                at = default;
                top = -1;
                return false;
            }

            return FindNearest(graph, layout, seed, from,
                (c, i) => GeologyLayer.InFaultRegion(c.FaultRegion[i]) && math.abs(c.FaultField[i]) < FaultBand && c.Wet[i] == 0, out at, out top, out _,
                waterLevel, false, count, places);
        }

        /// <summary>
        ///     The column nearest to <paramref name="from" /> that <paramref name="match" /> accepts. With a
        ///     <paramref name="count" /> above 1, <paramref name="places" /> gets up to that many, nearest first and at
        ///     least <see cref="PlaceSeparation" /> apart (the first is the one returned); with 1, the nearest one.
        /// </summary>
        private static bool FindNearest(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, Func<BiomeColumns, int, bool> match,
            out int2 at, out int top, out bool wet, int waterLevel, bool climate, int count, List<LocatedColumn> places){
            if (count > 1 && places != null){
                int before = places.Count;
                bool any = FindSeveral(graph, layout, seed, from, match, waterLevel, climate, count, places);
                at = any ? places[before].At : default;
                top = any ? places[before].Top : -1;
                wet = any && places[before].Wet;
                return any;
            }

            bool found = FindNearest(graph, layout, seed, from, match, out at, out top, out wet, waterLevel, climate);
            if (found) places?.Add(new LocatedColumn(at, top, wet));
            return found;
        }

        /// <summary>The column nearest to <paramref name="from" /> that <paramref name="match" /> accepts.</summary>
        private static bool FindNearest(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, Func<BiomeColumns, int, bool> match,
            out int2 at, out int top, out bool wet, int waterLevel, bool climate = false){
            at = default;
            top = -1;
            wet = false;
            int2 origin = (int2)math.floor((float2)from / Step) * Step;
            float bestDistance = float.MaxValue;
            int2 best = default;
            bool found = false;
            int rings = MaxBiomeRadius / Step;
            for (int first = 0; first <= rings; first += RingsPerRound){
                // A ring at Chebyshev distance k·Step holds nothing nearer than k·Step: stop once that passes the best.
                if (found && first * Step > bestDistance + Step) break;
                List<float2> points = new();
                for (int k = first; k < first + RingsPerRound && k <= rings; k++) Ring(origin, k, points);
                using BiomeColumns c = BiomeColumnSampler.Sample(graph, layout, seed, points.ToArray(), climate: climate, waterLevel: waterLevel);
                for (int i = 0; i < points.Count; i++){
                    if (!match(c, i)) continue;
                    float d = math.distance(points[i], from);
                    if (d >= bestDistance) continue;
                    bestDistance = d;
                    best = (int2)points[i];
                    found = true;
                }
            }

            if (!found) return false;

            // Refine on the lattice around the coarse hit: the nearest lattice column of the biome.
            List<float2> fine = new();
            for (int dz = -Step; dz <= Step; dz += 4)
            for (int dx = -Step; dx <= Step; dx += 4)
                fine.Add(best + new int2(dx, dz));
            using BiomeColumns f = BiomeColumnSampler.Sample(graph, layout, seed, fine.ToArray(), climate: climate, waterLevel: waterLevel);
            float fineDistance = float.MaxValue;
            int pick = -1;
            for (int i = 0; i < fine.Count; i++){
                if (!match(f, i)) continue;
                float d = math.distance(fine[i], from);
                if (d < fineDistance){
                    fineDistance = d;
                    pick = i;
                }
            }

            at = pick >= 0 ? (int2)fine[pick] : best;
            Top(graph, layout, seed, at, out top, out wet, waterLevel);
            return true;
        }

        /// <summary>
        ///     Up to <paramref name="count" /> columns that <paramref name="match" /> accepts, nearest first, each at least
        ///     <see cref="PlaceSeparation" /> from the nearer ones: the rings are searched until the last pick is nearer
        ///     than the rings left, then each pick is refined on the lattice as for the nearest one.
        /// </summary>
        private static bool FindSeveral(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, Func<BiomeColumns, int, bool> match,
            int waterLevel, bool climate, int count, List<LocatedColumn> places){
            int2 origin = (int2)math.floor((float2)from / Step) * Step;
            List<(float distance, int order, int2 point)> hits = new();
            List<(float distance, int2 point)> picks = new();
            int rings = MaxBiomeRadius / Step;
            for (int first = 0; first <= rings; first += RingsPerRound){
                if (picks.Count >= count && first * Step > picks[^1].distance + Step) break;
                List<float2> points = new();
                for (int k = first; k < first + RingsPerRound && k <= rings; k++) Ring(origin, k, points);
                using BiomeColumns c = BiomeColumnSampler.Sample(graph, layout, seed, points.ToArray(), climate: climate, waterLevel: waterLevel);
                for (int i = 0; i < points.Count; i++)
                    if (match(c, i))
                        hits.Add((math.distance(points[i], from), hits.Count, (int2)points[i]));

                // nearest first (search order breaks ties), each far enough from the picks before it
                hits.Sort((a, b) => a.distance != b.distance ? a.distance.CompareTo(b.distance) : a.order.CompareTo(b.order));
                picks.Clear();
                foreach ((float distance, int _, int2 point) in hits){
                    if (picks.Count >= count) break;
                    if (FarFromAll(point, picks.Select(p => p.point))) picks.Add((distance, point));
                }
            }

            foreach ((float _, int2 best) in picks){
                List<float2> fine = new();
                for (int dz = -Step; dz <= Step; dz += 4)
                for (int dx = -Step; dx <= Step; dx += 4)
                    fine.Add(best + new int2(dx, dz));
                using BiomeColumns f = BiomeColumnSampler.Sample(graph, layout, seed, fine.ToArray(), climate: climate, waterLevel: waterLevel);
                float fineDistance = float.MaxValue;
                int pick = -1;
                for (int i = 0; i < fine.Count; i++){
                    if (!match(f, i)) continue;
                    float d = math.distance(fine[i], from);
                    if (d < fineDistance){
                        fineDistance = d;
                        pick = i;
                    }
                }

                int2 at = pick >= 0 ? (int2)fine[pick] : best;
                Top(graph, layout, seed, at, out int top, out bool wet, waterLevel);
                places.Add(new LocatedColumn(at, top, wet));
            }

            return picks.Count > 0;
        }

        /// <summary>At least <see cref="PlaceSeparation" /> from every one of <paramref name="others" />.</summary>
        private static bool FarFromAll(int2 point, IEnumerable<int2> others){
            foreach (int2 other in others)
                if (math.distancesq((float2)point, other) < (float)PlaceSeparation * PlaceSeparation)
                    return false;
            return true;
        }

        /// <summary>
        ///     The highest peaks within <see cref="PeakRadius" /> of <paramref name="from" />, highest first, at least
        ///     <see cref="PlaceSeparation" /> apart, into <paramref name="places" />: the highest preliminary surfaces that
        ///     far apart (a few more than asked) are refined on the lattice as for the highest one.
        /// </summary>
        public static bool FindPeaks(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, int count, List<LocatedColumn> places,
            int waterLevel = WorldGenSettings.DefaultWaterLevel){
            int2 origin = (int2)math.floor((float2)from / Step) * Step;
            List<float2> points = new();
            for (int dz = -PeakRadius; dz <= PeakRadius; dz += Step)
            for (int dx = -PeakRadius; dx <= PeakRadius; dx += Step)
                if (dx * dx + dz * dz <= PeakRadius * PeakRadius)
                    points.Add(origin + new int2(dx, dz));
            using BiomeColumns c = BiomeColumnSampler.Sample(graph, layout, seed, points.ToArray(), waterLevel: waterLevel);

            List<int2> candidates = new();
            foreach (int i in Enumerable.Range(0, points.Count).OrderByDescending(i => c.Surface[i])){
                if (candidates.Count >= count * 3) break;
                if (FarFromAll((int2)points[i], candidates)) candidates.Add((int2)points[i]);
            }

            List<LocatedColumn> peaks = new();
            foreach (int2 candidate in candidates){
                List<float2> fine = new();
                for (int dz = -Step; dz <= Step; dz += 4)
                for (int dx = -Step; dx <= Step; dx += 4)
                    fine.Add(candidate + new int2(dx, dz));
                using BiomeColumns f = BiomeColumnSampler.Sample(graph, layout, seed, fine.ToArray(), true, waterLevel: waterLevel);
                int pick = 0;
                for (int k = 1; k < fine.Count; k++)
                    if (f.Top[k] > f.Top[pick])
                        pick = k;
                peaks.Add(new LocatedColumn((int2)fine[pick], f.Top[pick], false));
            }

            int before = places.Count;
            foreach (LocatedColumn peak in peaks.OrderByDescending(p => p.Top)){
                if (places.Count - before >= count) break;
                if (FarFromAll(peak.At, places.Skip(before).Select(p => p.At))) places.Add(peak);
            }

            return places.Count > before;
        }

        /// <summary>The highest top terrain voxel within <see cref="PeakRadius" /> of <paramref name="from" />.</summary>
        public static bool FindPeak(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 from, out int2 at, out int top,
            int waterLevel = WorldGenSettings.DefaultWaterLevel){
            int2 origin = (int2)math.floor((float2)from / Step) * Step;
            List<float2> points = new();
            for (int dz = -PeakRadius; dz <= PeakRadius; dz += Step)
            for (int dx = -PeakRadius; dx <= PeakRadius; dx += Step)
                if (dx * dx + dz * dz <= PeakRadius * PeakRadius)
                    points.Add(origin + new int2(dx, dz));
            using BiomeColumns c = BiomeColumnSampler.Sample(graph, layout, seed, points.ToArray(), waterLevel: waterLevel);

            // The preliminary surface picks the candidates, the terrain program decides among them on the lattice.
            List<int> candidates = Enumerable.Range(0, points.Count).OrderByDescending(i => c.Surface[i]).Take(24).ToList();
            List<float2> fine = new();
            foreach (int i in candidates)
                for (int dz = -Step; dz <= Step; dz += 4)
                for (int dx = -Step; dx <= Step; dx += 4)
                    fine.Add(points[i] + new float2(dx, dz));
            using BiomeColumns f = BiomeColumnSampler.Sample(graph, layout, seed, fine.ToArray(), true, waterLevel: waterLevel);
            int pick = 0;
            for (int i = 1; i < fine.Count; i++)
                if (f.Top[i] > f.Top[pick])
                    pick = i;
            at = (int2)fine[pick];
            top = f.Top[pick];
            return fine.Count > 0;
        }

        /// <summary>The top terrain voxel and the wet flag of one column.</summary>
        public static void Top(CompiledNoiseGraph graph, in BiomeLayoutData layout, uint seed, int2 at, out int top, out bool wet,
            int waterLevel = WorldGenSettings.DefaultWaterLevel){
            using BiomeColumns c = BiomeColumnSampler.Sample(graph, layout, seed, new[]{ (float2)at }, true, waterLevel: waterLevel);
            top = c.Top[0];
            wet = c.Wet[0] != 0;
        }

        /// <summary>The grid points at Chebyshev distance k·<see cref="Step" /> around <paramref name="origin" />.</summary>
        private static void Ring(int2 origin, int k, List<float2> into){
            if (k == 0){
                into.Add(origin);
                return;
            }

            int r = k * Step;
            for (int i = -k; i < k; i++){
                int o = i * Step;
                into.Add(origin + new int2(o, -r));
                into.Add(origin + new int2(r, o));
                into.Add(origin + new int2(-o, r));
                into.Add(origin + new int2(-r, -o));
            }
        }
    }
}
