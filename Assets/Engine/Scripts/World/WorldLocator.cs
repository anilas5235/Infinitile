using System;
using System.Collections.Generic;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.World{
    /// <summary>
    ///     Finds places of the density generator's world by name without a running world: what the <c>locate</c>
    ///     command and the performance suite share.
    /// </summary>
    public static class WorldLocator{
        internal const string NoGenerator = "Only the density generator can locate places.";

        /// <summary>The target of <see cref="TryLocate" /> that finds the highest peak nearby.</summary>
        public const string PeakTarget = "peak";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest river water (§9.2).</summary>
        public const string RiverTarget = "river";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest frozen river water (DEC-207, DEC-373).</summary>
        public const string FrozenRiverTarget = "frozen_river";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest cave mouth on land (§10.13).</summary>
        public const string CaveTarget = "cave";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest canyon (the middle of its path, §10.9).</summary>
        public const string CanyonTarget = "canyon";

        /// <summary>The <see cref="TryLocate" /> target of the river stretches in karst galleries.</summary>
        public const string CaveRiverTarget = "cave_river";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest sea cave's entrance (§10.17).</summary>
        public const string SeaCaveTarget = "sea_cave";

        /// <summary>The target of <see cref="TryLocate" /> that finds the nearest fault trace in the fault region.</summary>
        public const string FaultTarget = "fault";

        /// <summary>The volcanoes' member target (§10.18): the cinder cones round a volcano.</summary>
        public const string CinderConeTarget = "cinder_cone";

        /// <summary>The volcanoes by activity (§10.18), in the order of <see cref="VolcanoShapes.Extinct" />, dormant and active.</summary>
        public static readonly string[] VolcanoActivityTargets ={ "extinct_volcano", "dormant_volcano", "active_volcano" };

        /// <summary>
        ///     The islands of the hot-spot chains by age (§10.18), in the order of <see cref="IslandShapes.Shield" />,
        ///     forested and guyot.
        /// </summary>
        public static readonly string[] IslandAgeTargets ={ "shield_island", "forested_island", "guyot" };

        /// <summary>The first feature row that draws volcanoes, −1 when none.</summary>
        private static int VolcanoType(in FeatureConfig features) => ShapeType(features, FeatureShape.Volcano);

        /// <summary>The first feature row of shape <paramref name="shape" />, −1 when none.</summary>
        private static int ShapeType(in FeatureConfig features, FeatureShape shape){
            for (int i = 0; i < features.Count; i++)
                if (features.Types[i].Shape == (byte)shape)
                    return i;
            return -1;
        }

        /// <summary>
        ///     What <see cref="TryLocate" /> finds: the biome names of the layout, the provinces and <see cref="FaultTarget" />
        ///     when the graph has the geology outputs (§10.11), the feature types (their centres), <see cref="RiverTarget" />, <see cref="FrozenRiverTarget" /> (when
        ///     rivers freeze) when the graph has a river output, <see cref="CaveTarget" />, the cave biomes (<see cref="CaveBiomes.Names" />, a place inside such a cave) and
        ///     <see cref="SeaCaveTarget" /> when the world has caves, and <see cref="PeakTarget" />; empty
        ///     unless the density generator runs.
        /// </summary>
        public static IReadOnlyList<string> Targets(CompiledNoiseGraph graph, in WorldGenConfig cfg, IReadOnlyList<string> biomeNames){
            if (graph == null || !cfg.Layout.HasBoxes) return Array.Empty<string>();
            List<string> targets = new();
            foreach (string name in biomeNames)
                if (!string.IsNullOrEmpty(name))
                    targets.Add(name);
            if (graph.Output(GraphOutputs.River) is{ BoundOnly: false, LatticeValue: >= 0 }){
                targets.Add(RiverTarget);
                if (cfg.SurfaceRules.RiverIce >= 0) targets.Add(FrozenRiverTarget);
            }
            if (cfg.Caves.Enabled){
                targets.Add(CaveTarget);
                if (graph.Output(GraphOutputs.CavePatch) != null) targets.AddRange(CaveBiomes.Names[1..]);
                targets.Add(SeaCaveTarget);
                if (cfg.Caves is{ SeaCaves: true } and ({ SurfCaveChance: > 0f } or{ SeaHoleChance: > 0f })) targets.AddRange(SeaCaveFinder.Names);
            }
            if (cfg.Caves.Canyons) targets.Add(CanyonTarget);
            if (cfg.Caves is{ Enabled: true, RiverChance: > 0f } && graph.Output(GraphOutputs.KarstGallery) != null) targets.Add(CaveRiverTarget);

            if (GeologySlots.Of(graph).IsCreated){
                targets.AddRange(GeologyNames.Provinces);
                targets.Add(FaultTarget);
            }

            FeatureConfig features = cfg.Features;
            for (int i = 0; i < features.Count; i++) targets.Add(features.Types[i].Name.ToString());
            if (VolcanoType(features) >= 0){
                targets.Add(CinderConeTarget);
                targets.AddRange(VolcanoActivityTargets);
            }
            if (ShapeType(features, FeatureShape.Hotspot) >= 0) targets.AddRange(IslandAgeTargets);
            if (ShapeType(features, FeatureShape.Highlight) >= 0) targets.AddRange(HighlightShapes.Names);

            targets.Add(PeakTarget);
            return targets;
        }

        /// <summary>
        ///     Up to <paramref name="count" /> places of <paramref name="target" /> round <paramref name="from" /> into <paramref name="into" />: nearest first and at least
        ///     <see cref="BiomeLocator.PlaceSeparation" /> apart for areas (biomes, rivers, cave mouths, provinces, faults);
        ///     the nearest feature centres; the highest peaks that far apart.
        /// </summary>
        public static bool TryLocate(CompiledNoiseGraph graph, in WorldGenConfig cfg, IReadOnlyList<string> biomeNames, string target, Vector3 from, int count, List<Vector3Int> into,
            out string error){
            count = Math.Max(1, count);
            if (graph == null || !cfg.Layout.HasBoxes){
                error = NoGenerator;
                return false;
            }

            int2 start = new(Mathf.FloorToInt(from.x), Mathf.FloorToInt(from.z));
            List<LocatedColumn> places = new(count);
            int feature = cfg.Features.TypeIndex(target);
            int activity = -1, age = -1;
            bool members = false;
            if (feature < 0 && string.Equals(target, CinderConeTarget, StringComparison.OrdinalIgnoreCase)){
                feature = VolcanoType(cfg.Features);
                members = true;
            }
            else if (feature < 0 && (activity = Array.FindIndex(VolcanoActivityTargets, t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase))) >= 0)
                feature = VolcanoType(cfg.Features);
            else if (feature < 0 && (age = Array.FindIndex(IslandAgeTargets, t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase))) >= 0)
                feature = ShapeType(cfg.Features, FeatureShape.Hotspot);
            else if (feature < 0 && (age = Array.FindIndex(HighlightShapes.Names, t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase))) >= 0)
                feature = ShapeType(cfg.Features, FeatureShape.Highlight);

            if (string.Equals(target, PeakTarget, StringComparison.OrdinalIgnoreCase)){
                if (count == 1){
                    if (BiomeLocator.FindPeak(graph, cfg.Layout, cfg.Seed, start, out int2 peak, out int peakTop, cfg.WaterLevel))
                        places.Add(new LocatedColumn(peak, peakTop, false));
                }
                else{
                    BiomeLocator.FindPeaks(graph, cfg.Layout, cfg.Seed, start, count, places, cfg.WaterLevel);
                }

                if (places.Count == 0){
                    error = "No peak found.";
                    return false;
                }
            }
            else if (string.Equals(target, RiverTarget, StringComparison.OrdinalIgnoreCase)){
                if (!BiomeLocator.FindRiver(graph, cfg.Layout, cfg.Seed, start, out _, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No river within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }
            else if (string.Equals(target, FrozenRiverTarget, StringComparison.OrdinalIgnoreCase)){
                if (!BiomeLocator.FindFrozenRiver(graph, cfg.Layout, cfg.Seed, start, cfg.SurfaceRules, out _, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No frozen river within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }
            else if (string.Equals(target, CaveTarget, StringComparison.OrdinalIgnoreCase)){
                if (!CaveLocator.Find(graph, cfg, start, false, count, places)){
                    error = cfg.Caves.Enabled ? $"No cave mouth within {CaveLocator.RadiusFor(count)} blocks." : "This world has no caves.";
                    return false;
                }
            }
            else if (Array.FindIndex(CaveBiomes.Names, n => string.Equals(n, target, StringComparison.OrdinalIgnoreCase)) is > 0 and var caveBiome){
                if (!CaveLocator.FindBiome(graph, cfg, start, (CaveBiome)caveBiome, count, places)){
                    error = cfg.Caves.Enabled ? $"No {CaveBiomes.Names[caveBiome]} within {CaveLocator.MaxBiomeRadius} blocks." : "This world has no caves.";
                    return false;
                }
            }
            else if (string.Equals(target, SeaCaveTarget, StringComparison.OrdinalIgnoreCase)){
                if (!SeaCavePath.Find(graph, cfg, start, count, places)){
                    error = cfg.Caves.Enabled && cfg.Caves.SeaCaves ? $"No sea cave within {SeaCavePath.MaxFindRadius} blocks." : "This world has no sea caves.";
                    return false;
                }
            }
            else if (Array.FindIndex(SeaCaveFinder.Names, n => string.Equals(n, target, StringComparison.OrdinalIgnoreCase)) is >= 0 and var seaCave){
                if (!SeaCaveFinder.Locate(graph, cfg, SeaCaveRules.Of(cfg.Caves, cfg.Seed, cfg.WaterLevel), (SeaCaveKind)seaCave, start, count, places)){
                    error = cfg.Caves.Enabled && cfg.Caves.SeaCaves ? $"No {SeaCaveFinder.Names[seaCave].Replace('_', ' ')} within {SeaCaveFinder.MaxRadius} blocks." : "This world has no sea caves.";
                    return false;
                }
            }
            else if (string.Equals(target, CaveRiverTarget, StringComparison.OrdinalIgnoreCase)){
                if (!RiverStretchLocator.Find(graph, cfg, start, count, places)){
                    error = cfg.Caves.Enabled ? $"No cave river within {RiverStretchLocator.MaxRadius} blocks." : "This world has no caves.";
                    return false;
                }
            }
            else if (string.Equals(target, CanyonTarget, StringComparison.OrdinalIgnoreCase)){
                if (!CanyonLocator.Find(graph, cfg, start, count, places)){
                    error = cfg.Caves.Canyons ? $"No canyon within {CanyonLocator.MaxRadius} blocks." : "Canyons are off.";
                    return false;
                }
            }
            else if (string.Equals(target, FaultTarget, StringComparison.OrdinalIgnoreCase)){
                if (!BiomeLocator.FindFault(graph, cfg.Layout, cfg.Seed, start, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No fault on land within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }
            else if (feature >= 0){
                List<Feature> found = new(count);
                if (count == 1){
                    if (FeatureList.FindNearest(graph, cfg, feature, start, BiomeLocator.MaxBiomeRadius, out Feature nearest, age, members, activity, age >= 0))
                        found.Add(nearest);
                }
                else{
                    FeatureList.FindNearest(graph, cfg, feature, start, BiomeLocator.MaxBiomeRadius, count, found, age, members, activity, age >= 0);
                }

                if (found.Count == 0){
                    string what = members || activity >= 0 || age >= 0 ? target.ToLowerInvariant().Replace('_', ' ') : cfg.Features.Types[feature].Name.ToString();
                    error = $"No {what} within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }

                foreach (Feature f in found){
                    byte shape = cfg.Features.Types[f.Type].Shape;
                    // A cave highlight lies deep under the ground: arrive inside it, on its floor.
                    if (shape == (byte)FeatureShape.Highlight){
                        int3 stand = HighlightShapes.Stand(f);
                        places.Add(new LocatedColumn(stand.xz, stand.y - 1, false));
                        continue;
                    }

                    // A doline's centre is its shaft: arrive on the ground beside the bowl.
                    int2 at = shape == (byte)FeatureShape.Doline ? f.Centre + new int2(f.ShapeRadius + 2, 0) : f.Centre;
                    BiomeLocator.Top(graph, cfg.Layout, cfg.Seed, at, out int top, out bool wet, cfg.WaterLevel);
                    // A volcano's centre is its crater: arrive over the crest, not inside the unfeatured ground's cone.
                    if (shape == (byte)FeatureShape.Volcano)
                        top = Math.Max(top, (int)Math.Ceiling(f.IsMember ? top + f.Top : f.Top) + 1);
                    // A plug's centre is its tower: arrive on top of it.
                    else if (shape == (byte)FeatureShape.Plug && !float.IsNaN(f.Top))
                        top = Math.Max(top, (int)Math.Ceiling(f.Top) + 1);
                    // An island's centre is its summit: arrive above it (above the water over a guyot).
                    else if (IslandShapes.IsIsland(shape) && !float.IsNaN(f.Top))
                        top = Math.Max(top, (int)Math.Ceiling(f.Top) + 1);
                    // A vent field lies on the deep sea's floor: arrive in the water over its back, not on the waves.
                    else if (shape == (byte)FeatureShape.Vent){
                        top = Math.Max(top, (int)Math.Ceiling(f.Top) + 6);
                        wet = false;
                    }

                    places.Add(new LocatedColumn(at, top, wet));
                }
            }
            else if (GeologyNames.TryParseProvince(target, out Province province) && GeologySlots.Of(graph).IsCreated){
                if (!BiomeLocator.FindProvince(graph, cfg.Layout, cfg.Seed, start, province, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No {GeologyNames.Provinces[(int)province]} land within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }
            else{
                int biome = IndexOf(biomeNames, target);
                if (biome < 0 || biome > byte.MaxValue){
                    error = $"Unknown biome '{target}'.";
                    return false;
                }

                if (!BiomeLocator.FindBiome(graph, cfg.Layout, cfg.Seed, start, (byte)biome, out _, out _, out _, cfg.WaterLevel, count, places)){
                    error = $"No {biomeNames[biome]} within {BiomeLocator.MaxBiomeRadius} blocks.";
                    return false;
                }
            }

            foreach (LocatedColumn place in places){
                int y = place.Top + 1;
                if (place.Wet) y = Math.Max(y, cfg.WaterLevel + 1);
                into.Add(new Vector3Int(place.At.x, Math.Clamp(y, 0, ChunkHeight - 1), place.At.y));
            }

            error = null;
            return true;
        }

        private static int IndexOf(IReadOnlyList<string> names, string name){
            for (int i = 0; i < names.Count; i++)
                if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }
    }
}
