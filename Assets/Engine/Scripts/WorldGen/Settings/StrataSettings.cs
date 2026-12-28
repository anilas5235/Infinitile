using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using UnityEngine;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>Where a strata rule's top is measured from (§10.10).</summary>
    public enum StrataReference : byte{
        /// <summary>The column's top terrain voxel; the host check keeps the soil.</summary>
        Surface = 0,

        /// <summary>The smooth datum of P1g (AD-80) plus the fold term.</summary>
        Datum = 1,

        /// <summary>World y.</summary>
        Absolute = 2
    }

    /// <summary>
    ///     The rock layers of WorldGen v2 (§10.10): the datum and the strata rule list. P6b
    ///     (<see cref="Geology.Strata.Run" />) rewrites the host voxels of each column by the rules, first rule first.
    /// </summary>
    [Serializable]
    public class StrataSettings{
        // AD-80
        [Tooltip("Stride of the datum's control grid in blocks: a multiple of 4, 16…256. Larger is smoother.")]
        public int DatumStride = 64;

        [Tooltip("World y of strata_datum_source 0: the constant that preliminary_surface adds to terrain_offset (127, the sea).")]
        public float DatumBase = 127f;

        [Tooltip("Height of the fold term in blocks at full weight (folded province, fold biomes).")]
        [Min(0f)]
        public float FoldAmplitude = 12f;

        [Tooltip("Wavelength of the fold noise in blocks.")]
        [Min(16f)]
        public float FoldWavelength = 320f;

        [Tooltip("Biomes whose blend weight adds the fold term (Mountain).")]
        public List<Biome> FoldBiomes = new();

        // DEC-342
        [Tooltip("Biomes without the 2-voxel rock skin on gentle bare rock, where the strata are meant to show (Badlands).")]
        public List<Biome> NoSkinBiomes = new();

        [Tooltip("Voxels kept on gentle bare rock (the biome rock skin) over the strata.")]
        [Min(0)]
        public int SkinDepth = 2;

        // DEC-367
        [Tooltip("Biomes whose surface stays free of ores, large veins and geodes (Badlands).")]
        public List<Biome> OreFreeBiomes = new();

        [Tooltip("Blocks under the lowest surface of a column and its eight neighbours that stay free of ores, large veins and geodes in the ore-free biomes.")]
        [Min(0)]
        public int OreFreeDepth = 6;

        [Tooltip("The rules in list order: where two overlap, the first one wins.")]
        public List<StrataRule> Rules = new();

        [Tooltip("Rock bodies carried by feature types: written before the rules, so the layers wrap around them.")]
        public List<StrataBody> Bodies = new();

        [Tooltip("Thin vertical ribbons along one noise's zero line (dykes, veins): written after the rules, through the layers.")]
        public List<StrataRibbon> Ribbons = new();

        [Tooltip("Small shallow ponds cut into flat open ground, dry salt pans in the dry biomes (P6c).")]
        public PondSettings Ponds = new();

        [Tooltip("Petrified tree trunks lying in the rock and on the ground (P6d).")]
        public PetrifiedLogSettings Logs = new();
    }

    /// <summary>
    ///     Petrified logs (§10.10): trunks lying along x or z, one voxel thick, buried level in host rock at a rolled depth,
    ///     and now and then one on level ground.
    /// </summary>
    [Serializable]
    public class PetrifiedLogSettings{
        [Tooltip("The log voxel; lies along x or z when it has axis variants.")]
        public VoxelAsset Voxel;

        [Tooltip("The biomes with logs.")]
        public List<Biome> Biomes = new();

        [Tooltip("The rock a buried log may replace.")]
        public List<VoxelAsset> Hosts = new();

        [Tooltip("Buried logs per chunk; the fraction is rolled per chunk.")]
        [Min(0f)]
        public float Buried = .75f;

        [Tooltip("Length of a buried log in voxels.")]
        [Min(1)]
        public int LengthMin = 4;

        [Min(1)] public int LengthMax = 10;

        [Tooltip("Depth of a buried log under the top of its middle column.")]
        [Min(1)]
        public int DepthMin = 2;

        [Min(1)] public int DepthMax = 12;

        [Tooltip("Share of chunks with one log on level ground.")]
        [Range(0f, 1f)]
        public float Surface = .05f;

        [Tooltip("Length of a log on the ground in voxels.")]
        [Min(1)]
        public int SurfaceLengthMin = 3;

        [Min(1)] public int SurfaceLengthMax = 7;
    }

    /// <summary>
    ///     Ponds (§10.10): a shallow hollow cut into flat dry ground, filled with water over the biome's floor voxel, or a
    ///     dry pan in the dry biomes. A chunk rolls whether it has any; then each attempt is a spot that becomes a pond only
    ///     where the pond and its rim lie flat.
    /// </summary>
    [Serializable]
    public class PondSettings{
        [Tooltip("The biomes with ponds and their floors; a biome not listed has none.")]
        public List<PondBiome> Biomes = new();

        [Tooltip("Share of chunks that try to place a pond.")]
        [Range(0f, 1f)]
        public float Chance = .025f;

        [Tooltip("Spots a chunk tries; the first on flat ground becomes its only pond.")]
        [Min(0)]
        public int Attempts = 8;

        [Tooltip("Half axes of the pond's ellipse in voxels, rolled per pond; RadiusMax at most 13, so a pond fits in its chunk.")]
        [Min(1)]
        public int RadiusMin = 4;

        [Min(1)] public int RadiusMax = 13;
    }

    /// <summary>One biome's ponds: the floor voxel, and whether they are dry pans (no water).</summary>
    [Serializable]
    public class PondBiome{
        public Biome Biome;
        public VoxelAsset Floor;

        [Tooltip("A dry pan: the hollow stays open over the floor.")]
        public bool Dry;
    }

    /// <summary>The shape of a <see cref="StrataBody" />.</summary>
    public enum StrataBodyShape : byte{
        /// <summary>A column from a world-y bottom up to a depth under the column top (a salt dome).</summary>
        Plug = 0,

        /// <summary>A dome whose top lies at a world y over the centre and sinks towards the rim; it reaches down to y 0 (a pluton).</summary>
        Dome = 1
    }

    /// <summary>
    ///     A rock body of a feature type (§10.10 bodies): every feature of <see cref="Feature" /> gets the body
    ///     inside its radius (minus the halo), an optional halo around it and an optional upward bend of the datum. The
    ///     feature radius is the outer edge, halo included, and the bend fades within <see cref="StrataRules.BendFade" />
    ///     blocks outside it, so a body never reaches past the feature list's margin (AD-67).
    /// </summary>
    [Serializable]
    public class StrataBody{
        public string Name = "body";

        [Tooltip("The feature type (Features[].Name) whose features carry the body.")]
        public string Feature = "";

        public StrataBodyShape Shape = StrataBodyShape.Plug;
        public VoxelAsset Voxel;

        [Tooltip("Plug: world y of the bottom. Dome: unused (the dome reaches down to y 0).")]
        public float Bottom = 30f;

        [Tooltip("Plug: depth of the top under the column top. Dome: world y of the top over the centre. Per feature between min and max.")]
        public float TopMin = 10f;

        public float TopMax = 30f;

        [Tooltip("How far the top sinks from the centre to the wall, in blocks.")]
        [Min(0f)]
        public float Drop = 6f;

        [Tooltip("The wall moves inward by up to this share of the radius, by a noise that changes with height (a noisy wall).")]
        [Range(0f, .5f)]
        public float Wobble = .2f;

        [Min(16f)] public float WobbleWavelength = 32f;

        [Tooltip("The body's axis wanders sideways with height by up to this share of the radius; the wall shrinks by the same share, so the body stays inside the feature.")]
        [Range(0f, .4f)]
        public float Drift;

        [Tooltip("The wall dips inward by up to this share between one to three bulges (lobes) per body, which turn with height. 0: a round outline.")]
        [Range(0f, .5f)]
        public float Lobe;

        [Tooltip("The vertical wavelength of the drift, the lobes' turn and the wobble's change with height, in blocks.")]
        [Min(16f)]
        public float ShapeWavelength = 64f;

        [Tooltip("The share of the wall the body loses at its narrow end: a plug narrows towards its bottom (a stem under a wide head), a dome towards its top (wider with depth). 0: straight walls.")]
        [Range(0f, .9f)]
        public float Taper;

        [Tooltip("The halo voxel around the body (a marble rim); none: no halo.")]
        public VoxelAsset Halo;

        [Min(0f)] public float HaloMin = 3f;
        [Min(0f)] public float HaloMax = 8f;

        [Tooltip("The datum rises by this much over the body and falls back within BendFade blocks outside it (salt domes drag the layers up).")]
        [Min(0f)]
        public float DatumBend;

        // AD-88
        [Tooltip("Voxels the body and its halo may replace; empty: the rock and the deep-rock hosts (it cuts the deep slate).")]
        public List<VoxelAsset> Hosts = new();

        [Tooltip("Hash salt of the body's noises: distinct per body.")]
        public int Salt = 1;
    }

    /// <summary>
    ///     A thin vertical ribbon of rock (§10.10): the voxels within half the width of the zero line of one 2D
    ///     noise, a single ribbon like the rivers, never periodic bands. Dykes and quartz veins.
    /// </summary>
    [Serializable]
    public class StrataRibbon{
        public string Name = "ribbon";
        public VoxelAsset Voxel;

        [Tooltip("Wavelength of the noise whose zero line the ribbon follows, in blocks.")]
        [Min(64f)]
        public float Wavelength = 600f;

        [Tooltip("Width of the ribbon in blocks, between min and max by a slow noise.")]
        [Min(.5f)]
        public float WidthMin = 1f;

        [Min(.5f)] public float WidthMax = 3f;
        [Min(8f)] public float WidthWavelength = 96f;

        [Tooltip("0: unbroken. Otherwise the ribbon is cut into pieces where the piece noise lies below PieceThreshold.")]
        [Min(0f)]
        public float PieceWavelength;

        [Range(-1f, 1f)] public float PieceThreshold;

        [Tooltip("World y of the ribbon's bottom.")]
        [Min(0f)]
        public float Bottom;

        [Tooltip("The ribbon stops this many blocks under the column top (0: up to the rock under the skin).")]
        [Min(0f)]
        public float TopDepth;

        [Tooltip("Provinces of the ribbon; none: any.")]
        public ProvinceMask Provinces;

        [Tooltip("Biomes whose summed blend weight (plus the edge noise) must reach BiomeMinWeight; empty: any.")]
        public List<Biome> Biomes = new();

        [Range(0f, 1f)] public float BiomeMinWeight = .5f;
        [Range(0f, .5f)] public float BiomeEdge = .15f;

        [Tooltip("Ranges of lattice outputs at the column.")]
        public List<FeatureCondition> Conditions = new();

        [Tooltip("Voxels the ribbon may replace; empty: the rock and deep-rock hosts and every strata or body voxel.")]
        public List<VoxelAsset> Hosts = new();

        [Tooltip("Hash salt of the ribbon's noises: distinct per ribbon.")]
        public int Salt = 1;
    }

    /// <summary>
    ///     One rock layer (§10.10, AD-82): a voxel between a top and a thickness measured from a reference, written over
    ///     its hosts only. Lens, tilt and thickness come from 2D noises; the condition reads lattice outputs, the province
    ///     and blended biome weights with an edge noise, never the hard biome id.
    /// </summary>
    [Serializable]
    public class StrataRule{
        public string Name = "layer";
        public VoxelAsset Voxel;
        public StrataReference Reference = StrataReference.Datum;

        [Tooltip("Top of the layer relative to the reference, in blocks (negative: below).")]
        public float Top;

        [Min(0f)] public float ThicknessMin = 4f;
        [Min(0f)] public float ThicknessMax = 8f;

        [Tooltip("Wavelength of the thickness noise in blocks.")]
        [Min(8f)]
        public float ThicknessWavelength = 96f;

        [Tooltip("0: the layer once. Otherwise the layer repeats every Period blocks downwards (the Badlands bands).")]
        [Min(0)]
        public int Period;

        [Tooltip("0: no lens. Otherwise the layer pinches out where its lens noise lies below LensThreshold.")]
        [Min(0f)]
        public float LensWavelength;

        [Range(-1f, 1f)] public float LensThreshold;

        [Tooltip("Height of a slow noise added to the top, in blocks (tilted layers).")]
        [Min(0f)]
        public float Tilt;

        [Min(16f)] public float TiltWavelength = 400f;

        [Tooltip("The layer keeps within this depth under the column top (0: no limit); between min and max by noise.")]
        [Min(0f)]
        public float DepthMin;

        [Min(0f)] public float DepthMax;

        [Tooltip("The layer stays at least this many voxels under the column top, so the soil and the voxels just under it keep their look.")]
        [Min(0)]
        public int KeepTop;

        [Tooltip("The layer stays under the lowest ground within 8 blocks to the sides, so no cliff cuts it open.")]
        public bool Buried;

        [Tooltip("Provinces of the layer; none: any.")]
        public ProvinceMask Provinces;

        [Tooltip("Biomes whose summed blend weight (plus the edge noise) must reach BiomeMinWeight; empty: any.")]
        public List<Biome> Biomes = new();

        [Range(0f, 1f)] public float BiomeMinWeight = .5f;

        [Tooltip("Amplitude of the edge noise added to the biome weight, so the edges are ragged.")]
        [Range(0f, .5f)]
        public float BiomeEdge = .15f;

        [Tooltip("Ranges of lattice outputs at the column.")]
        public List<FeatureCondition> Conditions = new();

        [Tooltip("Voxels the layer may replace; empty: the rock hosts of the caves settings.")]
        public List<VoxelAsset> Hosts = new();

        [Tooltip("The unconformity cut: the layer only below datum + CutOffset (the old tilted layers), or only above it with CutAbove (the young cover).")]
        public bool UseCut;

        public float CutOffset;

        [Tooltip("With UseCut: the layer lies only above the cut instead of below it, so the young cover ends flat on the old layers.")]
        public bool CutAbove;

        [Tooltip("Hash salt of the rule's noises: distinct per rule.")]
        public int Salt = 1;
    }

    /// <summary>The checks of the strata settings (§10.10, AD-86): the builder refuses them, the asset warns.</summary>
    internal static class StrataRules{
        public const int MinStride = 16, MaxStride = 256, MaxRules = 32, MaxConditions = 16, MaxHosts = 64, MaxBodies = 8, MaxRibbons = 8;

        /// <summary>Blocks outside a body's feature radius over which its datum bend falls back.</summary>
        public const float BendFade = 24f;

        /// <summary>The widest ribbon in blocks.</summary>
        public const float MaxRibbonWidth = 8f;

        /// <summary>
        ///     Every problem, as "Strata.Field: problem". <paramref name="surfaceTops" /> are the voxels a surface rule or a
        ///     biome puts on top (soil, sand, snow, ice): no rule may host them (DEC-312). No rule, body or ribbon writes or
        ///     hosts a liquid or <paramref name="bedrock" />.
        /// </summary>
        public static IEnumerable<string> Errors(StrataSettings s, ICollection<VoxelAsset> surfaceTops, IReadOnlyList<FeatureType> features = null,
            VoxelAsset bedrock = null){
            if (s == null) yield break;
            if (s.DatumStride < MinStride || s.DatumStride > MaxStride || s.DatumStride % GraphPoints.Stride != 0)
                yield return $"Strata.DatumStride must be a multiple of {GraphPoints.Stride} in [{MinStride}, {MaxStride}], got {s.DatumStride}";
            if (s.SkinDepth > 16) yield return $"Strata.SkinDepth must be at most 16, got {s.SkinDepth}";
            if (s.OreFreeDepth > 32) yield return $"Strata.OreFreeDepth must be at most 32, got {s.OreFreeDepth}";
            int conditions = 0, hosts = 0;
            foreach (string e in BodyErrors(s.Bodies, surfaceTops, features, bedrock)) yield return e;
            foreach (string e in RibbonErrors(s.Ribbons, surfaceTops, bedrock)) yield return e;
            if (s.Bodies != null)
                foreach (StrataBody b in s.Bodies)
                    hosts += b?.Hosts?.Count ?? 0;
            if (s.Ribbons != null)
                foreach (StrataRibbon r in s.Ribbons){
                    conditions += r?.Conditions?.Count ?? 0;
                    hosts += r?.Hosts?.Count ?? 0;
                }

            if (s.Rules == null) yield break;
            if (s.Rules.Count > MaxRules) yield return $"Strata.Rules: at most {MaxRules} rules, got {s.Rules.Count}";
            HashSet<int> salts = new();
            for (int i = 0; i < s.Rules.Count; i++){
                StrataRule r = s.Rules[i];
                string at = $"Strata.Rules[{i}]";
                if (r == null){
                    yield return at + " is empty";
                    continue;
                }

                if (!r.Voxel) yield return at + ".Voxel is missing";
                else if (Unfit(r.Voxel, bedrock)) yield return $"{at}.Voxel {r.Voxel.name} is a liquid or the bedrock";
                if (!salts.Add(r.Salt)) yield return $"{at}.Salt {r.Salt} is used twice";
                if (!(r.ThicknessMin >= 0f && r.ThicknessMax >= r.ThicknessMin)) yield return $"{at} must have 0 ≤ ThicknessMin ≤ ThicknessMax";
                if (r.Period > 0 && r.ThicknessMax >= r.Period) yield return $"{at}.ThicknessMax must be below the Period {r.Period}";
                // The chunk drops a rule whose biomes are absent from it; a column with no weight must then fail the test too.
                if (r.Biomes is{ Count: > 0 } && !(r.BiomeMinWeight > r.BiomeEdge))
                    yield return $"{at}.BiomeMinWeight {r.BiomeMinWeight} must be above BiomeEdge {r.BiomeEdge} (the per-chunk cull assumes it)";
                if (!(r.DepthMin >= 0f && r.DepthMax >= r.DepthMin)) yield return $"{at} must have 0 ≤ DepthMin ≤ DepthMax";
                if (((int)r.Provinces & ~((1 << GeologyLayer.ProvinceCount) - 1)) != 0) yield return $"{at}.Provinces holds an unknown province";
                if (r.Conditions != null){
                    conditions += r.Conditions.Count;
                    for (int c = 0; c < r.Conditions.Count; c++){
                        FeatureCondition cond = r.Conditions[c];
                        if (cond == null || string.IsNullOrEmpty(cond.Output)) yield return $"{at}.Conditions[{c}].Output is empty";
                        else if (FeatureRules.IsFeatureOutput(cond.Output)) // AD-68
                            yield return $"{at}.Conditions[{c}].Output \"{cond.Output}\" is a feature output";
                        else if (!(cond.Min <= cond.Max)) yield return $"{at}.Conditions[{c}] must have Min ≤ Max";
                    }
                }

                if (r.Hosts != null){
                    hosts += r.Hosts.Count;
                    foreach (string e in HostErrors(at, r.Hosts, surfaceTops, bedrock)) yield return e;
                }
            }

            if (conditions > MaxConditions) yield return $"Strata.Rules: at most {MaxConditions} conditions in all, got {conditions}";
            if (hosts > MaxHosts) yield return $"Strata.Rules: at most {MaxHosts} explicit hosts in all, got {hosts}";
        }

        private static IEnumerable<string> HostErrors(string at, List<VoxelAsset> hosts, ICollection<VoxelAsset> surfaceTops, VoxelAsset bedrock){
            if (hosts == null) yield break;
            foreach (VoxelAsset h in hosts){
                if (!h) continue;
                if (surfaceTops != null && surfaceTops.Contains(h))
                    yield return $"{at}.Hosts holds {h.name}, a surface-top voxel: strata never replace soil, sand, snow or ice";
                if (Unfit(h, bedrock)) yield return $"{at}.Hosts holds {h.name}, a liquid or the bedrock";
            }
        }

        /// <summary>A liquid or the bedrock: no strata row writes or replaces it.</summary>
        private static bool Unfit(VoxelAsset v, VoxelAsset bedrock){
            return v && (v.category == Engine.Scripts.VoxelConfig.Data.Voxel.VoxelCategory.Liquids || (bedrock && v == bedrock));
        }

        private static IEnumerable<string> BodyErrors(List<StrataBody> bodies, ICollection<VoxelAsset> surfaceTops, IReadOnlyList<FeatureType> features,
            VoxelAsset bedrock){
            if (bodies == null) yield break;
            if (bodies.Count > MaxBodies) yield return $"Strata.Bodies: at most {MaxBodies} bodies, got {bodies.Count}";
            HashSet<int> salts = new();
            for (int i = 0; i < bodies.Count; i++){
                StrataBody b = bodies[i];
                string at = $"Strata.Bodies[{i}]";
                if (b == null){
                    yield return at + " is empty";
                    continue;
                }

                if (!b.Voxel) yield return at + ".Voxel is missing";
                else if (Unfit(b.Voxel, bedrock)) yield return $"{at}.Voxel {b.Voxel.name} is a liquid or the bedrock";
                if (!salts.Add(b.Salt)) yield return $"{at}.Salt {b.Salt} is used twice";
                if (string.IsNullOrEmpty(b.Feature)) yield return at + ".Feature is empty";
                else if (features != null){
                    FeatureType type = null;
                    foreach (FeatureType t in features)
                        if (t != null && t.Name == b.Feature){
                            type = t;
                            break;
                        }

                    if (type == null) yield return $"{at}.Feature \"{b.Feature}\" is no feature type";
                    // A chunk keeps at most MaxBodyPairs bodies; features this close could crowd one out at a chunk border.
                    else if (type.Spacing < 2f * (type.RadiusMax + BendFade) / 3f)
                        yield return $"{at}: the spacing {type.Spacing} of \"{b.Feature}\" must be at least 2 · (RadiusMax {type.RadiusMax} + {BendFade}) / 3, " +
                                     "or a chunk may meet more bodies than it keeps";
                    else if (b.Halo && !(b.HaloMax < type.RadiusMin))
                        yield return $"{at}.HaloMax {b.HaloMax} must be below the radius {type.RadiusMin} of \"{b.Feature}\" (the halo lies inside the feature radius)";
                }

                if (!(b.TopMax >= b.TopMin)) yield return $"{at} must have TopMin ≤ TopMax";
                if (b.Shape == StrataBodyShape.Plug && !(b.TopMin >= 0f)) yield return $"{at}: a plug's top depth must not be negative";
                if (!(b.HaloMin >= 0f && b.HaloMax >= b.HaloMin)) yield return $"{at} must have 0 ≤ HaloMin ≤ HaloMax";
                if (!(b.Wobble >= 0f && b.Wobble <= .5f)) yield return $"{at}.Wobble must be in [0, 0.5]";
                foreach (string e in HostErrors(at, b.Hosts, surfaceTops, bedrock)) yield return e;
            }
        }

        private static IEnumerable<string> RibbonErrors(List<StrataRibbon> ribbons, ICollection<VoxelAsset> surfaceTops, VoxelAsset bedrock){
            if (ribbons == null) yield break;
            if (ribbons.Count > MaxRibbons) yield return $"Strata.Ribbons: at most {MaxRibbons} ribbons, got {ribbons.Count}";
            HashSet<int> salts = new();
            for (int i = 0; i < ribbons.Count; i++){
                StrataRibbon r = ribbons[i];
                string at = $"Strata.Ribbons[{i}]";
                if (r == null){
                    yield return at + " is empty";
                    continue;
                }

                if (!r.Voxel) yield return at + ".Voxel is missing";
                else if (Unfit(r.Voxel, bedrock)) yield return $"{at}.Voxel {r.Voxel.name} is a liquid or the bedrock";
                if (!salts.Add(r.Salt)) yield return $"{at}.Salt {r.Salt} is used twice";
                if (!(r.WidthMin > 0f && r.WidthMax >= r.WidthMin && r.WidthMax <= MaxRibbonWidth))
                    yield return $"{at} must have 0 < WidthMin ≤ WidthMax ≤ {MaxRibbonWidth}";
                if (r.Biomes is{ Count: > 0 } && !(r.BiomeMinWeight > r.BiomeEdge))
                    yield return $"{at}.BiomeMinWeight {r.BiomeMinWeight} must be above BiomeEdge {r.BiomeEdge} (the per-chunk cull assumes it)";
                if (((int)r.Provinces & ~((1 << GeologyLayer.ProvinceCount) - 1)) != 0) yield return $"{at}.Provinces holds an unknown province";
                if (r.Conditions != null)
                    for (int c = 0; c < r.Conditions.Count; c++){
                        FeatureCondition cond = r.Conditions[c];
                        if (cond == null || string.IsNullOrEmpty(cond.Output)) yield return $"{at}.Conditions[{c}].Output is empty";
                        else if (FeatureRules.IsFeatureOutput(cond.Output)) // AD-68
                            yield return $"{at}.Conditions[{c}].Output \"{cond.Output}\" is a feature output";
                        else if (!(cond.Min <= cond.Max)) yield return $"{at}.Conditions[{c}] must have Min ≤ Max";
                    }

                foreach (string e in HostErrors(at, r.Hosts, surfaceTops, bedrock)) yield return e;
            }
        }
    }
}
