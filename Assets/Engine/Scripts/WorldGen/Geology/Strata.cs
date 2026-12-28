using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>A strata rule as the jobs read it (<see cref="StrataRule" />, §10.10).</summary>
    public struct StrataRuleDef{
        public ushort Voxel;
        public StrataReference Reference;
        public float Top, ThicknessMin, ThicknessMax, ThicknessFrequency;
        public int Period;
        public float LensFrequency, LensThreshold, Tilt, TiltFrequency, DepthMin, DepthMax;
        public int KeepTop;
        public bool Buried;
        public byte Provinces;
        public BiomeMask Biomes;
        public float BiomeMinWeight, BiomeEdge;
        public int ConditionStart, ConditionCount, HostStart, HostCount;
        public bool UseCut, CutAbove;
        public float CutOffset;
        public uint Salt;

        public readonly bool HasLens => LensFrequency > 0f;
        public readonly bool HasDepth => DepthMax > 0f;
    }

    /// <summary>A rock body as the jobs read it (<see cref="StrataBody" />, §10.10).</summary>
    public struct StrataBodyDef{
        /// <summary>The feature type index (<see cref="FeatureConfig.Types" />) whose features carry the body.</summary>
        public int FeatureType;

        public StrataBodyShape Shape;
        public ushort Voxel, Halo;
        public float Bottom, TopMin, TopMax, Drop, Wobble, WobbleFrequency, HaloMin, HaloMax, DatumBend, Taper, Drift, Lobe, ShapeFrequency;
        public int HostStart, HostCount;
        public uint Salt;

        /// <summary>The widest halo: the body's own wall lies this far inside the feature radius.</summary>
        public readonly float HaloReach => Halo != 0 ? HaloMax : 0f;

        /// <summary>How far from the feature centre the body reaches a column: the radius, plus the bend's fade.</summary>
        public readonly float Reach(int radius){
            return radius + (DatumBend > 0f ? StrataRules.BendFade : 0f);
        }
    }

    /// <summary>A thin vertical ribbon as the jobs read it (<see cref="StrataRibbon" />, §10.10).</summary>
    public struct StrataRibbonDef{
        public ushort Voxel;
        public float Frequency, WidthMin, WidthMax, WidthFrequency, PieceFrequency, PieceThreshold, Bottom, TopDepth;
        public byte Provinces;
        public BiomeMask Biomes;
        public float BiomeMinWeight, BiomeEdge;
        public int ConditionStart, ConditionCount, HostStart, HostCount;
        public uint Salt;

        public readonly bool HasPieces => PieceFrequency > 0f;
    }

    /// <summary>The rock layers of a world (§10.10). Owned by <see cref="Settings.WorldGenConfig" />.</summary>
    public struct StrataConfig : IDisposable{
        public int DatumStride;

        /// <summary>World y of <c>strata_datum_source</c> 0, added to the spline (<see cref="Settings.StrataSettings.DatumBase" />).</summary>
        public float DatumBase;

        public float FoldAmplitude, FoldFrequency;
        public BiomeMask FoldBiomes, NoSkinBiomes;
        public int SkinDepth;

        /// <summary>DEC-367: biomes whose surface keeps no ores, large veins or geodes, and the depth under the lowest neighbouring surface.</summary>
        public BiomeMask OreFreeBiomes;

        public int OreFreeDepth;
        [ReadOnly] public NativeArray<StrataRuleDef> Rules;
        [ReadOnly] public NativeArray<FeatureConditionDef> Conditions;
        [ReadOnly] public NativeArray<ushort> Hosts;

        /// <summary>The rock bodies: written before the rules.</summary>
        [ReadOnly] public NativeArray<StrataBodyDef> Bodies;

        /// <summary>The ribbons: written after the rules, through them.</summary>
        [ReadOnly] public NativeArray<StrataRibbonDef> Ribbons;

        /// <summary>The ponds and salt pans (P6c), cut after the ores.</summary>
        public PondDef Ponds;

        /// <summary>The pond floor voxel per biome id; 0: no ponds there.</summary>
        [ReadOnly] public NativeArray<ushort> PondFloors;

        /// <summary>The petrified logs (P6d) and the rock a buried log may replace.</summary>
        public LogDef Logs;

        [ReadOnly] public NativeArray<ushort> LogHosts;

        public readonly bool IsCreated => Rules.IsCreated;
        public readonly int Count => Rules.IsCreated ? Rules.Length : 0;
        public readonly int BodyCount => Bodies.IsCreated ? Bodies.Length : 0;
        public readonly int RibbonCount => Ribbons.IsCreated ? Ribbons.Length : 0;

        /// <summary>True when P6b has anything to write: rules, bodies or ribbons.</summary>
        public readonly bool Any => Count + BodyCount + RibbonCount > 0;

        /// <summary>True when every condition has its lattice slot (<see cref="Strata.Bind" />).</summary>
        public readonly bool IsBound{
            get{
                if (!Conditions.IsCreated) return false;
                for (int i = 0; i < Conditions.Length; i++)
                    if (Conditions[i].Slot < 0) return false;
                return true;
            }
        }

        public static StrataConfig Empty(Allocator allocator){
            return new StrataConfig{
                DatumStride = 64, DatumBase = 127f, Rules = new NativeArray<StrataRuleDef>(0, allocator), Conditions = new NativeArray<FeatureConditionDef>(0, allocator),
                Hosts = new NativeArray<ushort>(0, allocator), Bodies = new NativeArray<StrataBodyDef>(0, allocator),
                Ribbons = new NativeArray<StrataRibbonDef>(0, allocator), PondFloors = new NativeArray<ushort>(0, allocator),
                LogHosts = new NativeArray<ushort>(0, allocator)
            };
        }

        /// <summary>
        ///     The settings with voxel ids from <paramref name="voxelId" /> and biome ids from <paramref name="set" />; a rule
        ///     whose voxel has no id (tests without a registry) is left out. A body needs its feature type in
        ///     <paramref name="features" /> (the rows of <see cref="FeatureConfig.Create" />, same order); without them the
        ///     bodies are left out. The lying petrified logs take their axis variants from <paramref name="variantOf" /> (base
        ///     id, orientation → variant id); without it they stay upright. Throws with every error of
        ///     <see cref="StrataRules.Errors" />.
        /// </summary>
        public static StrataConfig Create(StrataSettings s, BiomeSet set, Func<VoxelAsset, ushort> voxelId, Allocator allocator,
            IReadOnlyList<FeatureType> features = null, Func<ushort, byte, ushort> variantOf = null){
            s ??= new StrataSettings();
            List<string> errors = new(StrataRules.Errors(s, Strata.SurfaceTops(set), features));
            if (errors.Count > 0) throw new InvalidOperationException("The strata settings have errors:\n" + string.Join("\n", errors));
            List<StrataRuleDef> rules = new();
            List<FeatureConditionDef> conditions = new();
            List<ushort> hosts = new();
            if (s.Rules != null)
                foreach (StrataRule r in s.Rules){
                    ushort voxel = Id(r.Voxel, voxelId);
                    if (voxel == 0) continue;
                    StrataRuleDef d = new(){
                        Voxel = voxel, Reference = r.Reference, Top = r.Top, ThicknessMin = r.ThicknessMin, ThicknessMax = r.ThicknessMax,
                        ThicknessFrequency = 1f / math.max(8f, r.ThicknessWavelength), Period = math.max(0, r.Period),
                        LensFrequency = r.LensWavelength > 0f ? 1f / math.max(8f, r.LensWavelength) : 0f, LensThreshold = r.LensThreshold,
                        Tilt = r.Tilt, TiltFrequency = 1f / math.max(16f, r.TiltWavelength), DepthMin = r.DepthMin, DepthMax = r.DepthMax,
                        KeepTop = math.max(0, r.KeepTop), Buried = r.Buried, Provinces = (byte)r.Provinces, Biomes = Mask(r.Biomes, set), BiomeMinWeight = r.BiomeMinWeight, BiomeEdge = r.BiomeEdge,
                        ConditionStart = conditions.Count, HostStart = hosts.Count, UseCut = r.UseCut, CutAbove = r.CutAbove, CutOffset = r.CutOffset,
                        Salt = Hash.Mix(HashSalts.StrataRule + (uint)r.Salt * 0x9E3779B9u)
                    };
                    if (r.Conditions != null)
                        foreach (FeatureCondition c in r.Conditions)
                            conditions.Add(new FeatureConditionDef{ Output = new FixedString32Bytes(c.Output), Slot = -1, Min = c.Min, Max = c.Max });
                    if (r.Hosts != null)
                        foreach (VoxelAsset h in r.Hosts){
                            ushort id = Id(h, voxelId);
                            if (id != 0) hosts.Add(id);
                        }

                    d.ConditionCount = conditions.Count - d.ConditionStart;
                    d.HostCount = hosts.Count - d.HostStart;
                    // A rule with explicit hosts that all lack ids would fall back to the rock class: leave it out instead.
                    if (r.Hosts is{ Count: > 0 } && d.HostCount == 0) continue;
                    rules.Add(d);
                }

            List<StrataBodyDef> bodies = new();
            if (s.Bodies != null && features != null)
                foreach (StrataBody r in s.Bodies){
                    ushort voxel = Id(r.Voxel, voxelId);
                    int type = -1;
                    for (int i = 0; i < features.Count; i++)
                        if (features[i] != null && features[i].Name == r.Feature){
                            type = i;
                            break;
                        }

                    if (voxel == 0 || type < 0) continue;
                    StrataBodyDef d = new(){
                        FeatureType = type, Shape = r.Shape, Voxel = voxel, Halo = Id(r.Halo, voxelId), Bottom = r.Bottom, TopMin = r.TopMin, TopMax = r.TopMax,
                        Drop = r.Drop, Wobble = r.Wobble, WobbleFrequency = 1f / math.max(16f, r.WobbleWavelength), HaloMin = r.HaloMin, HaloMax = r.HaloMax,
                        DatumBend = r.DatumBend, Taper = math.clamp(r.Taper, 0f, .9f), Drift = math.clamp(r.Drift, 0f, .4f), Lobe = math.clamp(r.Lobe, 0f, .5f),
                        ShapeFrequency = 2f * math.PI / math.max(16f, r.ShapeWavelength), HostStart = hosts.Count,
                        Salt = Hash.Mix(HashSalts.StrataBody + (uint)r.Salt * 0x9E3779B9u)
                    };
                    if (r.Hosts != null)
                        foreach (VoxelAsset h in r.Hosts){
                            ushort id = Id(h, voxelId);
                            if (id != 0) hosts.Add(id);
                        }

                    d.HostCount = hosts.Count - d.HostStart;
                    if (r.Hosts is{ Count: > 0 } && d.HostCount == 0) continue;
                    bodies.Add(d);
                }

            List<StrataRibbonDef> ribbons = new();
            if (s.Ribbons != null)
                foreach (StrataRibbon r in s.Ribbons){
                    ushort voxel = Id(r.Voxel, voxelId);
                    if (voxel == 0) continue;
                    StrataRibbonDef d = new(){
                        Voxel = voxel, Frequency = 1f / math.max(64f, r.Wavelength), WidthMin = r.WidthMin, WidthMax = r.WidthMax,
                        WidthFrequency = 1f / math.max(8f, r.WidthWavelength), PieceFrequency = r.PieceWavelength > 0f ? 1f / math.max(16f, r.PieceWavelength) : 0f,
                        PieceThreshold = r.PieceThreshold, Bottom = r.Bottom, TopDepth = r.TopDepth, Provinces = (byte)r.Provinces, Biomes = Mask(r.Biomes, set),
                        BiomeMinWeight = r.BiomeMinWeight, BiomeEdge = r.BiomeEdge, ConditionStart = conditions.Count, HostStart = hosts.Count,
                        Salt = Hash.Mix(HashSalts.StrataRibbon + (uint)r.Salt * 0x9E3779B9u)
                    };
                    if (r.Conditions != null)
                        foreach (FeatureCondition c in r.Conditions)
                            conditions.Add(new FeatureConditionDef{ Output = new FixedString32Bytes(c.Output), Slot = -1, Min = c.Min, Max = c.Max });
                    if (r.Hosts != null)
                        foreach (VoxelAsset h in r.Hosts){
                            ushort id = Id(h, voxelId);
                            if (id != 0) hosts.Add(id);
                        }

                    d.ConditionCount = conditions.Count - d.ConditionStart;
                    d.HostCount = hosts.Count - d.HostStart;
                    if (r.Hosts is{ Count: > 0 } && d.HostCount == 0) continue;
                    ribbons.Add(d);
                }

            return new StrataConfig{
                DatumStride = s.DatumStride, DatumBase = s.DatumBase, FoldAmplitude = s.FoldAmplitude, FoldFrequency = 1f / math.max(16f, s.FoldWavelength),
                FoldBiomes = Mask(s.FoldBiomes, set), NoSkinBiomes = Mask(s.NoSkinBiomes, set), SkinDepth = math.max(0, s.SkinDepth),
                OreFreeBiomes = Mask(s.OreFreeBiomes, set), OreFreeDepth = math.max(0, s.OreFreeDepth),
                Rules = new NativeArray<StrataRuleDef>(rules.ToArray(), allocator), Conditions = new NativeArray<FeatureConditionDef>(conditions.ToArray(), allocator),
                Hosts = new NativeArray<ushort>(hosts.ToArray(), allocator), Bodies = new NativeArray<StrataBodyDef>(bodies.ToArray(), allocator),
                Ribbons = new NativeArray<StrataRibbonDef>(ribbons.ToArray(), allocator), Ponds = PondDefOf(s.Ponds, set, voxelId, out NativeArray<ushort> pondFloors, allocator), PondFloors = pondFloors,
                Logs = LogDefOf(s.Logs, set, voxelId, variantOf, out NativeArray<ushort> logHosts, allocator), LogHosts = logHosts
            };
        }

        private static LogDef LogDefOf(PetrifiedLogSettings p, BiomeSet set, Func<VoxelAsset, ushort> voxelId, Func<ushort, byte, ushort> variantOf,
            out NativeArray<ushort> hosts, Allocator allocator){
            List<ushort> ids = new();
            if (p?.Hosts != null)
                foreach (VoxelAsset h in p.Hosts){
                    ushort id = Id(h, voxelId);
                    if (id != 0 && !ids.Contains(id)) ids.Add(id);
                }

            hosts = new NativeArray<ushort>(ids.ToArray(), allocator);
            if (p == null) return default;
            ushort voxel = Id(p.Voxel, voxelId);
            bool axis = voxel != 0 && variantOf != null && p.Voxel.facing == VoxelConfig.Data.Voxel.VoxelFacing.Axis;
            LogDef d = new(){
                VoxelY = voxel, Biomes = Mask(p.Biomes, set), Buried = math.max(0f, p.Buried), Surface = math.saturate(p.Surface),
                LengthMin = math.max(1, p.LengthMin), DepthMin = math.max(1, p.DepthMin), SurfaceLengthMin = math.max(1, p.SurfaceLengthMin),
                VoxelX = axis ? variantOf(voxel, VoxelConfig.Data.Voxel.VoxelOrientation.Make(VoxelConfig.Data.Voxel.VoxelOrientation.AxisX, false)) : voxel,
                VoxelZ = axis ? variantOf(voxel, VoxelConfig.Data.Voxel.VoxelOrientation.Make(VoxelConfig.Data.Voxel.VoxelOrientation.AxisZ, false)) : voxel
            };
            d.LengthMax = math.max(d.LengthMin, p.LengthMax);
            d.DepthMax = math.max(d.DepthMin, p.DepthMax);
            d.SurfaceLengthMax = math.max(d.SurfaceLengthMin, p.SurfaceLengthMax);
            if (d.VoxelX == 0) d.VoxelX = voxel;
            if (d.VoxelZ == 0) d.VoxelZ = voxel;
            return d;
        }

        private static PondDef PondDefOf(PondSettings p, BiomeSet set, Func<VoxelAsset, ushort> voxelId, out NativeArray<ushort> floors, Allocator allocator){
            floors = new NativeArray<ushort>(byte.MaxValue + 1, allocator);
            if (p == null) return default;
            PondDef d = new(){ Chance = math.saturate(p.Chance), Attempts = math.max(0, p.Attempts), RadiusMin = math.max(1, p.RadiusMin) };
            d.RadiusMax = math.max(d.RadiusMin, p.RadiusMax);
            if (p.Biomes != null)
                foreach (PondBiome pb in p.Biomes){
                    ushort floor = Id(pb.Floor, voxelId);
                    if (!pb.Biome || floor == 0) continue;
                    int id = set && set.Biomes != null ? set.Biomes.IndexOf(pb.Biome) : -1;
                    if (id < 0 || id > byte.MaxValue) throw new InvalidOperationException($"Ponds: {pb.Biome.name} is not in the BiomeSet");
                    floors[id] = floor;
                    d.Biomes.Add(id);
                    if (pb.Dry) d.Dry.Add(id);
                }

            return d;
        }

        private static ushort Id(VoxelAsset v, Func<VoxelAsset, ushort> voxelId){
            return v && voxelId != null ? voxelId(v) : (ushort)0;
        }

        private static BiomeMask Mask(List<Biome> biomes, BiomeSet set){
            BiomeMask m = default;
            if (biomes == null) return m;
            foreach (Biome b in biomes){
                if (!b) continue;
                int id = set && set.Biomes != null ? set.Biomes.IndexOf(b) : -1;
                if (id < 0 || id > byte.MaxValue) throw new InvalidOperationException($"Strata: {b.name} is not in the BiomeSet");
                m.Add(id);
            }

            return m;
        }

        public void Dispose(){
            if (Rules.IsCreated) Rules.Dispose();
            if (Conditions.IsCreated) Conditions.Dispose();
            if (Hosts.IsCreated) Hosts.Dispose();
            if (Bodies.IsCreated) Bodies.Dispose();
            if (Ribbons.IsCreated) Ribbons.Dispose();
            if (PondFloors.IsCreated) PondFloors.Dispose();
            if (LogHosts.IsCreated) LogHosts.Dispose();
        }
    }

    /// <summary>
    ///     The datum and the strata rules of WorldGen v2 (§10.10, AD-80, AD-82): one set of functions for the chunk
    ///     (P1g's datum, P6b's rewrite), the report and the preview.
    /// </summary>
    public static unsafe class Strata{
        /// <summary>The datum's control points a chunk needs: (32 / 16 + 4)² at the smallest stride.</summary>
        public const int MaxDatumPoints = 36;

        /// <summary>Noises per rule on the chunk's 9 × 9 lattice: thickness, lens, tilt, depth.</summary>
        public const int RuleNoises = 4, LatticeSide = DensityLayout.CornerColumns, LatticePoints = LatticeSide * LatticeSide;

        /// <summary>Salt offset of the per-band outline and tilt of a repeating rule with a lens.</summary>
        private const uint BandSalt = 7u;

        /// <summary>Bodies per chunk (a body of one feature): far more than the shipped spacings allow.</summary>
        public const int MaxBodyPairs = 8;

        /// <summary>Noises per body on the lattice (two wobbles, halo) and per ribbon (line, width, pieces).</summary>
        public const int BodyNoises = 3, RibbonNoises = 3;

        /// <summary>
        ///     A body's shape over height is sampled every <see cref="ShapeStep" /> blocks and interpolated: the axis offset
        ///     (x, z), the blend of the two wobbles and the lobes' turn (cos, sin).
        /// </summary>
        public const int ShapeStep = 4, ShapeValues = 5, ShapeSamples = Utils.VoxelConstants.ChunkHeight / ShapeStep + 2;

        /// <summary>
        ///     Floats of the strata noise scratch: the rules' noises, the edge and the fold noise, the bodies' and the ribbons'
        ///     noises, then the bodies' shape tables.
        /// </summary>
        public const int NoiseFloats = (StrataRules.MaxRules * RuleNoises + 2 + MaxBodyPairs * BodyNoises + StrataRules.MaxRibbons * RibbonNoises) * LatticePoints +
                                       MaxBodyPairs * ShapeSamples * ShapeValues;

        /// <summary>The steepness from which the surface rules call a column steep (their default <c>steep</c>, Rise ≥ 4).</summary>
        public const int GentleRise = 4;

        /// <summary>A buried rule looks this many blocks to the sides for lower ground, and keeps this much deeper where only preliminary_surface tells it.</summary>
        public const int BuriedReach = 8, BuriedSlack = 2;

        /// <summary>The lens noise span over which a lens thins from its full thickness to nothing at its edge.</summary>
        public const float LensTaper = .25f;

        /// <summary>The voxels the biomes put on top or under the top: no strata rule may host them (AD-86).</summary>
        public static HashSet<VoxelAsset> SurfaceTops(BiomeSet set){
            HashSet<VoxelAsset> tops = new();
            if (!set || set.Biomes == null) return tops;
            foreach (Biome b in set.Biomes){
                if (!b) continue;
                foreach (VoxelAsset v in new[]{ b.TopBlock, b.UnderwaterTopBlock, b.UnderBlock, b.SnowTopBlock, b.ForestFloorBlock, b.MeadowBlock, b.BeachBlock })
                    if (v && v != b.StoneBlock && v != b.RockBlock) tops.Add(v);
            }

            return tops;
        }

        /// <summary>Sets every condition's lattice slot from <paramref name="graph" />; the problems or null (as <see cref="FeatureList.Bind" />).</summary>
        public static string Bind(in StrataConfig strata, CompiledNoiseGraph graph){
            return strata.Conditions.IsCreated ? FeatureList.BindConditions(strata.Conditions, graph, "strata") : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int FloorDiv(int a, int b){
            return a >= 0 ? a / b : -((-a + b - 1) / b);
        }

        /// <summary>The control-grid index range [first, last] whose uniform cubic B-spline covers the columns [lo, hi].</summary>
        public static void ControlRange(int2 lo, int2 hi, int stride, out int2 first, out int2 last){
            first = new int2(FloorDiv(lo.x, stride), FloorDiv(lo.y, stride)) - 1;
            last = new int2(FloorDiv(hi.x, stride), FloorDiv(hi.y, stride)) + 2;
        }

        /// <summary>The uniform cubic B-spline basis at <paramref name="t" /> ∈ [0, 1).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float4 Basis(float t){
            float t2 = t * t, t3 = t2 * t, u = 1f - t;
            return new float4(u * u * u, 3f * t3 - 6f * t2 + 4f, -3f * t3 + 3f * t2 + 3f * t + 1f, t3) * (1f / 6f);
        }

        /// <summary>
        ///     The datum at world column <paramref name="p" /> from the control values <paramref name="values" /> ([gz][gx] of
        ///     the range starting at <paramref name="first" />, <paramref name="width" /> wide).
        /// </summary>
        public static float DatumAt(int2 p, int stride, int2 first, int width, float* values){
            int2 cell = new(FloorDiv(p.x, stride), FloorDiv(p.y, stride));
            float4 bx = Basis((p.x - cell.x * stride) / (float)stride), bz = Basis((p.y - cell.y * stride) / (float)stride);
            int2 g = cell - 1 - first;
            float sum = 0f;
            for (int j = 0; j < 4; j++){
                float* row = values + (g.y + j) * width + g.x;
                sum += bz[j] * (bx.x * row[0] + bx.y * row[1] + bx.z * row[2] + bx.w * row[3]);
            }

            return sum;
        }

        /// <summary>
        ///     P1g's datum (AD-80) into <c>b.Datum</c>: <c>strata_datum_source</c> through the point program at the control
        ///     points around the chunk, then the B-spline per column plus the datum base (world y). NaN without the geology outputs
        ///     or strata rules.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Datum<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, in WorldGenConfig worldGen, int2 origin,
            ref DensityChunkBuffers b) where TPrograms : struct, IGraphPrograms{
            int stride = worldGen.Strata.DatumStride;
            ControlRange(origin, origin + (DensityLayout.ChunkSize - 1), stride, out int2 first, out int2 last);
            int2 n = last - first + 1;
            if (!terrain.Geology.IsCreated || worldGen.Strata.Count == 0 || n.x * n.y > MaxDatumPoints){
                for (int c = 0; c < DensityLayout.Columns; c++) b.Datum[c] = float.NaN;
                return;
            }

            for (int gz = 0; gz < n.y; gz++)
            for (int gx = 0; gx < n.x; gx++)
                b.DatumPoints[gz * n.x + gx] = (first + new int2(gx, gz)) * stride;
            int slot = terrain.Geology.DatumSource;
            GraphWorkCounters counters = default;
            GraphPoints.Run(programs, code, terrain.Graph.LatticeProgram, worldGen.Seed, b.DatumPoints, n.x * n.y, &slot, 1, b.DatumValues, b.Registers,
                b.Scratch, ref counters);
            for (int x = 0; x < DensityLayout.ChunkSize; x++)
            for (int z = 0; z < DensityLayout.ChunkSize; z++)
                b.Datum[x * DensityLayout.ChunkSize + z] = worldGen.Strata.DatumBase + DatumAt(origin + new int2(x, z), stride, first, n.x, b.DatumValues);
        }

        /// <summary>The blend weight of the biomes <paramref name="mask" /> at chunk column <paramref name="c" />.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Weight(in BiomeMask mask, int4 ids, float4 w){
            float s = 0f;
            for (int k = 0; k < 4; k++)
                if (ids[k] != 255 && mask.Contains(ids[k]))
                    s += w[k];
            return s;
        }

        /// <summary>One 2D noise in [−1, 1] on the chunk's 9 × 9 world lattice (stride 4).</summary>
        private static void LatticeNoise(float* to, int2 origin, float frequency, uint seed, uint salt){
            for (int j = 0; j < LatticeSide; j++)
            for (int i = 0; i < LatticeSide; i++)
                to[j * LatticeSide + i] = SeededSimplex.Noise((float2)(origin + new int2(i, j) * GraphPoints.Stride) * frequency, seed, salt);
        }

        /// <summary>
        ///     The bilinear value of a 9 × 9 lattice noise at chunk column (<paramref name="x" />, <paramref name="z" />) and
        ///     its gradient per block (x, z) inside the lattice cell.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float3 AtGrad(float* n, int x, int z){
            int i = x >> 2, j = z >> 2;
            float fx = (x & 3) * .25f, fz = (z & 3) * .25f;
            float* p = n + j * LatticeSide + i;
            float a = p[0], b = p[1], c = p[LatticeSide], d = p[LatticeSide + 1];
            return new float3(math.lerp(math.lerp(a, b, fx), math.lerp(c, d, fx), fz), math.lerp(b - a, d - c, fz) * .25f, math.lerp(c - a, d - b, fx) * .25f);
        }

        /// <summary>The bilinear value of a 9 × 9 lattice noise at chunk column (<paramref name="x" />, <paramref name="z" />).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float At(float* n, int x, int z){
            int i = x >> 2, j = z >> 2;
            float fx = (x & 3) * .25f, fz = (z & 3) * .25f;
            float* p = n + j * LatticeSide + i;
            return math.lerp(math.lerp(p[0], p[1], fx), math.lerp(p[LatticeSide], p[LatticeSide + 1], fx), fz);
        }

        /// <summary>
        ///     P6b (§10.10, AD-70, AD-82): the strata rules over the host voxels of every column, between the deep slate and
        ///     the large veins. Per chunk the rules that cannot hold are dropped (blend biomes, provinces); per column each
        ///     rule gives a y interval (or a repeat), and the first rule that covers a voxel and accepts its host writes it.
        ///     Strata stay at y ≥ DeepSlateFull; the rock-only default host keeps the deep slate's border (AD-88). A
        ///     rule that writes the deep slate's host (the Badlands' Stone under the terracotta) is the basement: it reaches
        ///     down to the bottom and becomes deep slate below the same border, as PlaceDeepSlate would have given it.
        ///     The bodies of the chunk's features go first (§10.10), so the rules wrap around them and the datum bends
        ///     up near a salt dome; the ribbons go last and cut through every layer and body.
        ///     Needs P1g and the blend: the caller runs it only with a layout and the geology outputs.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b, int topY){
            StrataConfig s = cfg.Strata;
            if (!s.Any || !s.IsBound) return;
            const int n = DensityLayout.ChunkSize, h = Utils.VoxelConstants.ChunkHeight;
            // Per chunk: which biomes the blend touches and which provinces occur (AD-82's cull).
            BiomeMask present = default;
            int provinces = 0;
            for (int c = 0; c < DensityLayout.Columns; c++){
                int4 ids = b.BlendBiomes[c];
                float4 w = b.BlendWeights[c];
                for (int k = 0; k < 4; k++)
                    if (ids[k] != 255 && w[k] > 0f)
                        present.Add(ids[k]);
                provinces |= 1 << b.Province[c];
            }

            int* active = stackalloc int[StrataRules.MaxRules];
            int count = 0;
            for (int r = 0; r < s.Count; r++){
                StrataRuleDef d = s.Rules[r];
                if (d.Provinces != 0 && (d.Provinces & provinces) == 0) continue;
                if (!d.Biomes.IsEmpty && !d.Biomes.Overlaps(present)) continue;
                active[count++] = r;
            }

            // The bodies whose feature reaches the chunk (the list holds every feature within its type's margin, AD-67).
            int2* pairs = stackalloc int2[MaxBodyPairs];
            int pairCount = 0;
            for (int i = 0; i < s.BodyCount; i++){
                StrataBodyDef bd = s.Bodies[i];
                for (int f = 0; f < b.FeatureCount && pairCount < MaxBodyPairs; f++){
                    Feature ft = b.Features[f];
                    if (ft.Type != bd.FeatureType || ft.IsMember) continue;
                    float reach = bd.Reach(ft.Radius);
                    int2 nearest = math.clamp(ft.Centre, origin, origin + (n - 1));
                    if (math.lengthsq((float2)(nearest - ft.Centre)) < reach * reach) pairs[pairCount++] = new int2(i, f);
                }
            }

            int* ribbonActive = stackalloc int[StrataRules.MaxRibbons];
            int ribbonCount = 0;
            for (int r = 0; r < math.min(s.RibbonCount, StrataRules.MaxRibbons); r++){
                StrataRibbonDef d = s.Ribbons[r];
                if (d.Provinces != 0 && (d.Provinces & provinces) == 0) continue;
                if (!d.Biomes.IsEmpty && !d.Biomes.Overlaps(present)) continue;
                ribbonActive[ribbonCount++] = r;
            }

            if (count + pairCount + ribbonCount == 0) return;
            float* noise = b.StrataNoise;
            float* edge = noise + StrataRules.MaxRules * RuleNoises * LatticePoints, fold = edge + LatticePoints;
            float* bodyNoise = fold + LatticePoints, ribbonNoise = bodyNoise + MaxBodyPairs * BodyNoises * LatticePoints;
            LatticeNoise(edge, origin, 1f / 48f, cfg.Seed, HashSalts.StrataEdge);
            LatticeNoise(fold, origin, s.FoldFrequency, cfg.Seed, HashSalts.StrataFold);
            float* shapes = ribbonNoise + StrataRules.MaxRibbons * RibbonNoises * LatticePoints;
            for (int p = 0; p < pairCount; p++){
                StrataBodyDef bd = s.Bodies[pairs[p].x];
                float* bn = bodyNoise + p * BodyNoises * LatticePoints;
                LatticeNoise(bn, origin, bd.WobbleFrequency, cfg.Seed, bd.Salt);
                if (bd.Halo != 0) LatticeNoise(bn + LatticePoints, origin, bd.WobbleFrequency, cfg.Seed, bd.Salt + 1);
                LatticeNoise(bn + 2 * LatticePoints, origin, bd.WobbleFrequency, cfg.Seed, bd.Salt + 2);
                Feature ft = b.Features[pairs[p].y];
                ShapeTable(shapes + p * ShapeSamples * ShapeValues, bd, ft);
            }

            for (int k = 0; k < ribbonCount; k++){
                StrataRibbonDef d = s.Ribbons[ribbonActive[k]];
                float* rn = ribbonNoise + k * RibbonNoises * LatticePoints;
                LatticeNoise(rn, origin, d.Frequency, cfg.Seed, d.Salt);
                LatticeNoise(rn + LatticePoints, origin, d.WidthFrequency, cfg.Seed, d.Salt + 1);
                if (d.HasPieces) LatticeNoise(rn + 2 * LatticePoints, origin, d.PieceFrequency, cfg.Seed, d.Salt + 2);
            }
            for (int k = 0; k < count; k++){
                StrataRuleDef d = s.Rules[active[k]];
                float* rn = noise + k * RuleNoises * LatticePoints;
                LatticeNoise(rn, origin, d.ThicknessFrequency, cfg.Seed, d.Salt);
                if (d.HasLens) LatticeNoise(rn + LatticePoints, origin, d.LensFrequency, cfg.Seed, d.Salt + 1);
                if (d.Tilt > 0f) LatticeNoise(rn + 2 * LatticePoints, origin, d.TiltFrequency, cfg.Seed, d.Salt + 2);
                if (d.HasDepth) LatticeNoise(rn + 3 * LatticePoints, origin, 1f / 128f, cfg.Seed, d.Salt + 3);
            }

            NativeArray<byte> hostClass = cfg.Caves.HostClass;
            int floor = cfg.Caves.DeepSlateTop > 0 ? cfg.Caves.DeepSlateFull : 0;
            // The deep slate layer as the basement rules need it (host 0: none).
            ushort slateHost = cfg.Caves.DeepSlateVoxel != 0 ? cfg.Caves.DeepSlateHost : (ushort)0, slate = cfg.Caves.DeepSlateVoxel;
            bool anyBasement = false;
            for (int k = 0; k < count; k++) anyBasement |= slateHost != 0 && s.Rules[active[k]].Voxel == slateHost;
            int* slateHeights = stackalloc int[DensityLayout.Columns];
            if (anyBasement) DeepSlateBorder.Heights(slateHeights, origin, cfg.Caves.DeepSlateFull, cfg.Caves.DeepSlateTop, cfg.Seed);
            bool anyBuried = false;
            for (int k = 0; k < count; k++) anyBuried |= s.Rules[active[k]].Buried;
            int* lowGround = stackalloc int[DensityLayout.Columns];
            if (anyBuried) LowGround(lowGround, ref b, cfg.SurfaceRules.PreliminarySurfaceSlot);
            uint* written = stackalloc uint[(h + 31) / 32];
            for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++){
                int c = x * n + z;
                int top = b.Heightmap[c];
                if (top < 0) continue;
                int4 ids = b.BlendBiomes[c];
                float4 w = b.BlendWeights[c];
                // DEC-342: gentle bare rock keeps the biome rock skin; the Badlands show their bands.
                int yMax = math.min(top, topY);
                ushort topVoxel = voxels[x * n * h + z * h + top];
                bool bareRock = topVoxel < hostClass.Length && hostClass[topVoxel] == CaveConfig.RockHost;
                if (bareRock && s.SkinDepth > 0 && SurfacePass.Rise(ref b, x, z) < GentleRise && Weight(s.NoSkinBiomes, ids, w) < .5f) yMax = top - s.SkinDepth;
                if (yMax < 0) continue;
                float edgeNoise = At(edge, x, z);
                // The fault (AD-83): the layers jump up by the throw on the fault's up side.
                float datum = b.Datum[c] + b.FaultThrow[c] + s.FoldAmplitude * math.saturate(b.ProvinceWeights[c][(int)Province.Folded] + Weight(s.FoldBiomes, ids, w)) * At(fold, x, z);
                int column = x * n * h + z * h;
                for (int i = 0; i < (h + 31) / 32; i++) written[i] = 0;
                if (pairCount > 0)
                    datum += Bodies(voxels, column, s, b.Features, pairs, pairCount, bodyNoise, shapes, x, z, origin + new int2(x, z), top, yMax, hostClass, written);
                for (int k = 0; k < count; k++){
                    StrataRuleDef d = s.Rules[active[k]];
                    if (d.Provinces != 0 && ((d.Provinces >> b.Province[c]) & 1) == 0) continue;
                    if (!d.Biomes.IsEmpty && Weight(d.Biomes, ids, w) + d.BiomeEdge * edgeNoise < d.BiomeMinWeight) continue;
                    if (!Holds(d.ConditionStart, d.ConditionCount, s, b.Lattice, x, z)) continue;
                    float* rn = noise + k * RuleNoises * LatticePoints;
                    float lensFade = 1f, lens = 0f;
                    bool bandLens = d.HasLens && d.Period > 0;
                    if (d.HasLens){
                        lens = At(rn + LatticePoints, x, z);
                        if (!bandLens){
                            if (lens < d.LensThreshold) continue;
                            lensFade = math.saturate((lens - d.LensThreshold) / LensTaper);
                        }
                    }

                    float reference = d.Reference == StrataReference.Surface ? top : d.Reference == StrataReference.Datum ? datum : 0f;
                    float rTop = reference + d.Top + (d.Tilt > 0f ? d.Tilt * At(rn + 2 * LatticePoints, x, z) : 0f);
                    float thick = math.lerp(d.ThicknessMin, d.ThicknessMax, At(rn, x, z) * .5f + .5f) * lensFade;
                    bool basement = slateHost != 0 && d.Voxel == slateHost;
                    int slateTo = basement ? slateHeights[c] : -1;
                    int lo = basement ? 0 : floor, hi = math.min(yMax, (int)math.floor(rTop));
                    if (d.HasDepth) lo = math.max(lo, top - (int)math.lerp(d.DepthMin, d.DepthMax, At(rn + 3 * LatticePoints, x, z) * .5f + .5f));
                    // The unconformity: the old layers end at the cut, the young cover starts right above it.
                    if (d.UseCut){
                        int cut = (int)math.floor(datum + d.CutOffset);
                        if (d.CutAbove) lo = math.max(lo, cut + 1);
                        else hi = math.min(hi, cut);
                    }
                    if (d.KeepTop > 0) hi = math.min(hi, top - d.KeepTop);
                    if (d.Buried) hi = math.min(hi, lowGround[c]);
                    lo = math.max(lo, 0);
                    if (lo > hi) continue;
                    if (d.Period == 0){
                        Write(voxels, column, math.max(lo, (int)math.floor(rTop - thick) + 1), hi, d, s.Hosts, hostClass, written, slate, slateTo);
                        continue;
                    }

                    // Band k holds the depths [k · Period, k · Period + thick) under rTop: y in (rTop − k·P − thick, rTop − k·P].
                    // With a lens every band gets its own outline, thickness and tilt, so the bands do not stack as copies.
                    float slack = bandLens ? d.Tilt : 0f, thickNoise = At(rn, x, z), tiltNoise = d.Tilt > 0f ? At(rn + 2 * LatticePoints, x, z) : 0f;
                    for (int band = math.max(0, (int)math.floor((rTop - slack - hi) / d.Period)); ; band++){
                        float bandTop = rTop - band * d.Period, bandThick = thick;
                        if (bandTop + slack < lo) break;
                        if (bandLens){
                            math.sincos(Hash.Hash01(band, 0, cfg.Seed, d.Salt + BandSalt) * 2f * math.PI, out float sin, out float cos);
                            float bandLensValue = lens * cos + thickNoise * sin;
                            if (bandLensValue < d.LensThreshold) continue;
                            bandThick = math.lerp(d.ThicknessMin, d.ThicknessMax, (thickNoise * cos - lens * sin) * .5f + .5f) *
                                        math.saturate((bandLensValue - d.LensThreshold) / LensTaper);
                            bandTop += d.Tilt * tiltNoise * (Hash.Hash01(band, 1, cfg.Seed, d.Salt + BandSalt) * 2f - 1f);
                        }

                        Write(voxels, column, math.max(lo, (int)math.floor(bandTop - bandThick) + 1), math.min(hi, (int)math.floor(bandTop)), d, s.Hosts, hostClass,
                            written, slate, slateTo);
                    }
                }

                for (int k = 0; k < ribbonCount; k++){
                    StrataRibbonDef d = s.Ribbons[ribbonActive[k]];
                    if (d.Provinces != 0 && ((d.Provinces >> b.Province[c]) & 1) == 0) continue;
                    if (!d.Biomes.IsEmpty && Weight(d.Biomes, ids, w) + d.BiomeEdge * edgeNoise < d.BiomeMinWeight) continue;
                    if (!Holds(d.ConditionStart, d.ConditionCount, s, b.Lattice, x, z)) continue;
                    float* rn = ribbonNoise + k * RibbonNoises * LatticePoints;
                    // The distance to the noise's zero line is |n| / |∇n| (first order); the ribbon holds the columns within half its width.
                    float3 g = AtGrad(rn, x, z);
                    float width = math.lerp(d.WidthMin, d.WidthMax, At(rn + LatticePoints, x, z) * .5f + .5f);
                    if (math.abs(g.x) * 2f >= width * math.length(g.yz)) continue;
                    if (d.HasPieces && At(rn + 2 * LatticePoints, x, z) < d.PieceThreshold) continue;
                    int lo = math.max(0, (int)math.ceil(d.Bottom)), hi = math.min(yMax, (int)math.floor(top - d.TopDepth));
                    for (int y = lo; y <= hi; y++){
                        uint bit = 1u << (y & 31);
                        ushort v = voxels[column + y];
                        // Default hosts: the rock and deep rock, and whatever P6b wrote (layers, bodies): a ribbon cuts them all.
                        if (d.HostCount == 0 ? (written[y >> 5] & bit) == 0 && !Accepts(v, 0, 0, s.Hosts, hostClass) : !Accepts(v, d.HostStart, d.HostCount, s.Hosts, hostClass))
                            continue;
                        voxels[column + y] = d.Voxel;
                        written[y >> 5] |= bit;
                    }
                }
            }
        }

        /// <summary>
        ///     The lowest ground within <see cref="BuriedReach" /> blocks (a square) of every column, itself included: the
        ///     heightmap inside the chunk, beyond its sides preliminary_surface on the lattice, which the ground follows to a
        ///     few blocks (<see cref="BuriedSlack" />). A layer up to there shows on no slope.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LowGround(int* low, ref DensityChunkBuffers b, int surfaceSlot){
            const int n = DensityLayout.ChunkSize, r = BuriedReach, size = DensityLayout.LatticeSize, first = DensityLayout.Padding >> 2, last = first + (n >> 2);
            int* rows = stackalloc int[DensityLayout.Columns];
            for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++){
                int m = int.MaxValue;
                for (int k = math.max(0, z - r); k <= math.min(n - 1, z + r); k++) m = math.min(m, b.Heightmap[x * n + k]);
                rows[x * n + z] = m;
            }

            for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++){
                int m = int.MaxValue;
                for (int k = math.max(0, x - r); k <= math.min(n - 1, x + r); k++) m = math.min(m, rows[k * n + z]);
                if (surfaceSlot >= 0 && (x < r || z < r || x >= n - r || z >= n - r)){
                    float* surface = b.Lattice + surfaceSlot * size * size;
                    int i0 = first + ((x - r) >> 2), i1 = first + ((x + r + 3) >> 2), j0 = first + ((z - r) >> 2), j1 = first + ((z + r + 3) >> 2);
                    for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                        if (i < first || j < first || i > last || j > last)
                            m = math.min(m, (int)math.floor(surface[j * size + i]) - BuriedSlack);
                }

                low[x * n + z] = m;
            }
        }

        /// <summary>
        ///     A body's shape over height, one entry per <see cref="ShapeStep" /> blocks: the axis offset, which circles the
        ///     feature centre at up to Drift · radius, the blend between the two wobble noises and the lobes' turn (cos, sin).
        ///     The phases come from the feature, so every body differs.
        /// </summary>
        private static void ShapeTable(float* table, in StrataBodyDef d, in Feature f){
            uint hash = Hash.Mix(f.Hash ^ d.Salt ^ 0x5BD1E995u);
            const float turn = 2f * math.PI / 256f;
            float p1 = (hash & 0xFF) * turn, p2 = ((hash >> 8) & 0xFF) * turn, p3 = ((hash >> 16) & 0xFF) * turn, p4 = (hash >> 24) * turn;
            float drift = d.Drift * (f.Radius - d.HaloReach);
            for (int i = 0; i < ShapeSamples; i++){
                float a = i * ShapeStep * d.ShapeFrequency;
                float amount = drift * (.5f + .5f * math.sin(.6f * a + p2));
                math.sincos(a + p1, out float sa, out float ca);
                math.sincos(.5f * a + p4, out float sl, out float cl);
                float* e = table + i * ShapeValues;
                e[0] = amount * ca;
                e[1] = amount * sa;
                e[2] = .5f + .5f * math.sin(.8f * a + p3);
                e[3] = cl;
                e[4] = sl;
            }
        }

        /// <summary>
        ///     The bodies at one column (<see cref="StrataBody" />), in pair order; returns the datum bend. At each height
        ///     the body's axis sits at the shape table's offset from the feature centre, and the wall lies at
        ///     (radius − halo) · (1 − drift) · (1 − wobble · noise) · lobe, where the noise blends two wobble noises by height
        ///     and the lobe factor dips the wall between one to three bulges that turn with height. Axis offset plus wall stay
        ///     within radius − halo. A plug's top follows the column top at the feature's depth, a dome's top is a world y;
        ///     both sink by Drop · (d / wall)² towards the wall, and the taper narrows one end. The halo is the body grown by
        ///     its thickness, sideways and up (and down for a plug). Both keep under <paramref name="yMax" /> (the skin) and
        ///     mark what they write, so the rules that follow wrap around them.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Bodies(NativeArray<ushort> voxels, int column, in StrataConfig s, Feature* features, int2* pairs, int pairCount, float* bodyNoise,
            float* shapes, int x, int z, int2 world, int top, int yMax, in NativeArray<byte> hostClass, uint* written){
            float bend = 0f;
            for (int p = 0; p < pairCount; p++){
                StrataBodyDef d = s.Bodies[pairs[p].x];
                Feature f = features[pairs[p].y];
                float2 rel = world - f.Centre;
                float dist0 = math.length(rel);
                float* bn = bodyNoise + p * BodyNoises * LatticePoints;
                float radius = f.Radius - d.HaloReach, inner = radius * (1f - d.Drift);
                if (inner <= 0f) continue;
                float wobbleA = At(bn, x, z) * .5f + .5f, wobbleB = At(bn + 2 * LatticePoints, x, z) * .5f + .5f;
                if (d.DatumBend > 0f) bend = math.max(bend, d.DatumBend * (1f - math.smoothstep(inner * (1f - d.Wobble * wobbleA), f.Radius + StrataRules.BendFade, dist0)));
                float halo = d.Halo != 0 ? math.lerp(d.HaloMin, d.HaloMax, At(bn + LatticePoints, x, z) * .5f + .5f) : 0f;
                if (dist0 >= radius + halo) continue;
                float level = math.lerp(d.TopMin, d.TopMax, (Hash.Mix(f.Hash ^ d.Salt) & 0xFFFFFF) * (1f / 16777216f));
                bool plug = d.Shape == StrataBodyShape.Plug;
                uint lobes = 1u + Hash.Mix(f.Hash ^ d.Salt ^ 0x27D4EB2Fu) % 3u;
                float baseTop = plug ? top - level : level, bottom = plug ? d.Bottom : 0f, span = baseTop - bottom;
                int lo = math.max(0, plug ? (int)math.ceil(bottom - halo) : 0), hi = math.min(yMax, (int)math.floor(baseTop + halo));
                float* table = shapes + p * ShapeSamples * ShapeValues;
                for (int y = lo; y <= hi; y++){
                    uint bit = 1u << (y & 31);
                    if ((written[y >> 5] & bit) != 0) continue;
                    int i = y / ShapeStep;
                    float u = (y - i * ShapeStep) * (1f / ShapeStep);
                    float* e0 = table + i * ShapeValues, e1 = e0 + ShapeValues;
                    float2 at = rel - math.lerp(new float2(e0[0], e0[1]), new float2(e1[0], e1[1]), u);
                    float dist = math.length(at);
                    if (dist >= inner + halo) continue;
                    float lobe = 1f;
                    if (d.Lobe > 0f && dist > 0f){
                        float c = at.x / dist, sn = at.y / dist;
                        float ck = lobes == 1u ? c : lobes == 2u ? c * c - sn * sn : c * (4f * c * c - 3f),
                            sk = lobes == 1u ? sn : lobes == 2u ? 2f * c * sn : sn * (3f - 4f * sn * sn);
                        lobe = 1f - d.Lobe * (.5f + .5f * (ck * math.lerp(e0[3], e1[3], u) - sk * math.lerp(e0[4], e1[4], u)));
                    }

                    float wall = inner * (1f - d.Wobble * math.lerp(wobbleA, wobbleB, math.lerp(e0[2], e1[2], u))) * lobe;
                    if (wall <= 0f || dist >= wall + halo) continue;
                    ushort v = 0;
                    if (dist < wall){
                        float t = dist / wall, h = TaperHeight(t, d.Taper, plug);
                        float bodyLo = plug ? bottom + h * span : bottom, bodyHi = plug ? baseTop - d.Drop * t * t : math.min(baseTop - d.Drop * t * t, bottom + h * span);
                        if (y >= bodyLo && y <= bodyHi) v = d.Voxel;
                    }

                    if (v == 0 && halo > 0f){
                        float t = math.min(1f, dist / (wall + halo)), h = TaperHeight((dist - halo) / wall, d.Taper, plug);
                        float haloLo = plug ? bottom + h * span - halo : bottom, top2 = baseTop - d.Drop * t * t + halo;
                        float haloHi = plug ? top2 : math.min(top2, bottom + h * span + halo);
                        if (y >= haloLo && y <= haloHi) v = d.Halo;
                    }

                    if (v == 0 || !Accepts(voxels[column + y], d.HostStart, d.HostCount, s.Hosts, hostClass)) continue;
                    voxels[column + y] = v;
                    written[y >> 5] |= bit;
                }
            }

            return bend;
        }

        /// <summary>
        ///     The taper's height bound for a column at <paramref name="r" /> = distance / wall, as a share of the body's
        ///     height from its bottom. The wall at relative height h is wall · (1 − taper · (1 − h²)) for a plug (a narrow
        ///     stem under a wide head), and wall · (1 − taper · h²) for a dome (wider with depth). A plug holds the column from
        ///     the returned share up, a dome up to it. Without a taper a plug starts at 0 and a dome reaches 1.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float TaperHeight(float r, float taper, bool plug){
            if (taper <= 0f) return plug ? 0f : 1f;
            float q = (1f - r) / taper;
            return plug ? math.sqrt(math.max(0f, 1f - q)) : math.sqrt(math.clamp(q, 0f, 1f));
        }

        /// <summary>The explicit hosts [start, start + count), or with none the rock and the deep rock (bodies and ribbons cut the deep slate, AD-88).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Accepts(ushort v, int start, int count, in NativeArray<ushort> hosts, in NativeArray<byte> hostClass){
            if (v == 0) return false;
            if (count == 0){
                if (v >= hostClass.Length) return false;
                byte k = hostClass[v];
                return k == CaveConfig.RockHost || k == CaveConfig.DeepRockHost;
            }

            for (int i = start; i < start + count; i++)
                if (hosts[i] == v) return true;
            return false;
        }

        /// <summary>
        ///     DEC-367: the voxels near the surface of the ore-free biomes (the Badlands) as P6b left them, so the large
        ///     veins, geodes and ores that follow can be undone there (<see cref="RestoreOreFree" />). A column counts when
        ///     its blend weight of those biomes is at least ½; it keeps the voxels from <see cref="StrataConfig.OreFreeDepth" />
        ///     under the lowest top of itself and its in-chunk neighbours up to its own top, so a cliff face stays clean too.
        /// </summary>
        internal struct OreFreeSkin : IDisposable{
            /// <summary>[column]: the lowest kept y; the column keeps nothing when it is above <see cref="Hi" />.</summary>
            public NativeArray<short> Lo, Hi;

            /// <summary>[column]: where the column's voxels start in <see cref="Saved" />.</summary>
            public NativeArray<int> Start;

            public NativeArray<ushort> Saved;

            public readonly bool IsCreated => Saved.IsCreated;

            public void Dispose(){
                if (Lo.IsCreated) Lo.Dispose();
                if (Hi.IsCreated) Hi.Dispose();
                if (Start.IsCreated) Start.Dispose();
                if (Saved.IsCreated) Saved.Dispose();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static OreFreeSkin SaveOreFree(NativeArray<ushort> voxels, in WorldGenConfig cfg, ref DensityChunkBuffers b, int topY){
            StrataConfig s = cfg.Strata;
            OreFreeSkin k = default;
            if (s.OreFreeDepth <= 0 || s.OreFreeBiomes.IsEmpty) return k;
            const int n = DensityLayout.ChunkSize, h = Utils.VoxelConstants.ChunkHeight;
            int total = 0;
            for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++){
                int c = x * n + z, top = math.min(b.Heightmap[c], topY);
                if (top < 0 || Weight(s.OreFreeBiomes, b.BlendBiomes[c], b.BlendWeights[c]) < .5f) continue;
                int low = top;
                for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++){
                    int nx = x + dx, nz = z + dz;
                    if (nx < 0 || nz < 0 || nx >= n || nz >= n) continue;
                    int t = b.Heightmap[nx * n + nz];
                    if (t >= 0) low = math.min(low, t);
                }

                int lo = math.max(0, low - s.OreFreeDepth);
                if (!k.Lo.IsCreated){
                    k.Lo = new NativeArray<short>(n * n, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                    k.Hi = new NativeArray<short>(n * n, Allocator.Temp);
                    k.Start = new NativeArray<int>(n * n, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                    for (int i = 0; i < n * n; i++) k.Lo[i] = 1;
                }

                k.Lo[c] = (short)lo;
                k.Hi[c] = (short)top;
                k.Start[c] = total;
                total += top - lo + 1;
            }

            if (total == 0) return k;
            k.Saved = new NativeArray<ushort>(total, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int c = 0; c < n * n; c++){
                int lo = k.Lo[c], hi = k.Hi[c];
                if (lo > hi) continue;
                NativeArray<ushort>.Copy(voxels, c * h + lo, k.Saved, k.Start[c], hi - lo + 1);
            }

            return k;
        }

        /// <summary>DEC-367: writes back what <see cref="SaveOreFree" /> kept and frees it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void RestoreOreFree(NativeArray<ushort> voxels, ref OreFreeSkin k){
            if (k.IsCreated){
                const int n = DensityLayout.ChunkSize, h = Utils.VoxelConstants.ChunkHeight;
                for (int c = 0; c < n * n; c++){
                    int lo = k.Lo[c], hi = k.Hi[c];
                    if (lo > hi) continue;
                    NativeArray<ushort>.Copy(k.Saved, k.Start[c], voxels, c * h + lo, hi - lo + 1);
                }
            }

            k.Dispose();
            k = default;
        }

        /// <summary>
        ///     The rule's voxel over its hosts at y in [<paramref name="lo" />, <paramref name="hi" />] not yet written by an
        ///     earlier rule; a basement rule writes the deep slate up to <paramref name="slateTo" />, where PlaceDeepSlate would
        ///     have (the same border, AD-88), any other rule passes −1.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Write(NativeArray<ushort> voxels, int column, int lo, int hi, in StrataRuleDef d, in NativeArray<ushort> hosts,
            in NativeArray<byte> hostClass, uint* written, ushort slate, int slateTo){
            for (int y = lo; y <= hi; y++){
                if ((written[y >> 5] & (1u << (y & 31))) != 0) continue;
                if (!Hosts(voxels[column + y], d, hosts, hostClass)) continue;
                voxels[column + y] = y <= slateTo ? slate : d.Voxel;
                written[y >> 5] |= 1u << (y & 31);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Holds(int start, int count, in StrataConfig s, float* lattice, int x, int z){
            for (int c = start; c < start + count; c++){
                FeatureConditionDef cond = s.Conditions[c];
                float v = SurfacePass.Lattice(lattice, cond.Slot, x, z);
                if (!(v >= cond.Min && v <= cond.Max)) return false;
            }

            return true;
        }

        /// <summary>The rule's explicit hosts, or the rock class (never the deep rock, so the deep slate keeps its border).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Hosts(ushort v, in StrataRuleDef d, in NativeArray<ushort> hosts, in NativeArray<byte> hostClass){
            if (v == 0) return false;
            if (d.HostCount == 0) return v < hostClass.Length && hostClass[v] == CaveConfig.RockHost;
            for (int i = d.HostStart; i < d.HostStart + d.HostCount; i++)
                if (hosts[i] == v) return true;
            return false;
        }
    }
}
