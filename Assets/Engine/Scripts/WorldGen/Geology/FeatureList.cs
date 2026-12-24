using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>A feature type as the jobs read it (<see cref="FeatureType" />, §10.11).</summary>
    public struct FeatureTypeDef{
        public FixedString32Bytes Name;
        public int CellSize, Spacing, RadiusMin, RadiusMax;
        public float Rarity;

        /// <summary>The cell hash salt: the row's salt mixed with <see cref="HashSalts.FeatureCell" />.</summary>
        public uint Salt;

        /// <summary>Bit p for <see cref="Province" /> p; 0: any province.</summary>
        public byte Provinces;

        /// <summary>Biome ids of the main-layout lookup; empty: any biome.</summary>
        public BiomeMask Biomes;

        /// <summary>The type's rows in <see cref="FeatureConfig.Conditions" />.</summary>
        public int ConditionStart, ConditionCount;

        /// <summary>The largest distance in blocks from the candidate to a fault trace inside the fault region; 0: no fault condition.</summary>
        public float NearFault;

        /// <summary>
        ///     The <see cref="FeatureShape" /> the row draws into the feature channels and the local fluid; 0 (none): a
        ///     list-only row. A row with a shape is a node row (AD-146).
        /// </summary>
        public byte Shape;

        /// <summary>
        ///     1: the candidates read their conditions before the spacing (AD-142), so a candidate that fails them never
        ///     blocks another; 0: spacing first.
        /// </summary>
        public byte ConditionsFirst;

        /// <summary>A node row's shape radius R range, hashed per feature.</summary>
        public int ShapeRadiusMin, ShapeRadiusMax;

        /// <summary>A node row's list radius: ⌈scale · R + add⌉, at most <see cref="RadiusMax" />.</summary>
        public float ListRadiusScale;

        public int ListRadiusAdd;

        /// <summary>A node row's variant and activity weights, cumulative and normalised (1 after the last used entry).</summary>
        public float4 VariantCdf, ActivityCdf;

        /// <summary>The <see cref="LocalFluidKind" /> a node row's shape holds, and its level where the shape gives none.</summary>
        public byte Fluid;

        public short FluidLevel;

        /// <summary>
        ///     A node row's distance from volcanoes (AD-225): a feature of its own is dropped where its centre lies closer to a
        ///     listed volcano than the volcano's shape radius plus this; 0: none.
        /// </summary>
        public int AvoidVolcano;

        /// <summary>
        ///     A vent row's distance from the islands of the hot-spot chains: a feature is dropped where its centre lies closer
        ///     than this to the centre of a listed island; 0: none.
        /// </summary>
        public int AvoidIslands;

        public readonly bool IsNode => Shape != (byte)FeatureShape.None;

        /// <summary>How far outside a rectangle a feature's centre may lie and still be in its list: the largest radius + 33 (the padded lattice, <see cref="FeatureList.Padding" />).</summary>
        public readonly int ListMargin => RadiusMax + FeatureList.Padding;

        /// <summary>How far the candidates are searched: <see cref="ListMargin" /> + the spacing (AD-67).</summary>
        public readonly int SearchMargin => ListMargin + Spacing;
    }

    /// <summary>A lattice output range at the candidate; <see cref="Slot" /> is −1 until <see cref="FeatureList.Bind" />.</summary>
    public struct FeatureConditionDef{
        public FixedString32Bytes Output;
        public int Slot;
        public float Min, Max;
    }

    /// <summary>
    ///     One placed feature: its type (index in <see cref="FeatureConfig.Types" />), lattice centre, list radius and
    ///     hash for later rolls; a node row's feature also its shape radius, base height, variant, activity and direction.
    /// </summary>
    public struct Feature : IEquatable<Feature>{
        public int Type;
        public int2 Centre;

        /// <summary>The list radius: how far the feature reaches (strata bodies, the list margin).</summary>
        public int Radius;

        public uint Hash;

        /// <summary>A node row's shape radius R (0 for a list-only row).</summary>
        public int ShapeRadius;

        /// <summary>A node row's <c>surface_unfeatured</c> at the centre (NaN without that output); 0 for a list-only row.</summary>
        public float BaseY;

        /// <summary>A node row's hashed variant and activity (indices into its weights).</summary>
        public byte Variant, Activity;

        /// <summary>The member index within its parent (0 for a feature of its own).</summary>
        public byte Member;

        /// <summary>The list index of the parent, −1 for a feature of its own.</summary>
        public short Parent;

        /// <summary>A node row's hashed unit direction (notch, flows, chains); 0 for a list-only row.</summary>
        public float2 Dir;

        /// <summary>
        ///     A volcano's shape in S (<see cref="VolcanoShapes" />): the crest height (a cinder cone: its height), the foot at
        ///     R, the crater radius and depth, and the notch depth.
        /// </summary>
        public float Top, Foot, Crater, Depth, Notch;

        /// <summary>An active volcano's flow length (<see cref="VolcanoShapes.FlowLength" />), solved once with its heights; 0 for every other feature.</summary>
        public float Flow;

        /// <summary>The level of the feature's own lake (−1 none; its fluid fills the open blocks below it) and its <see cref="LocalFluidKind" />.</summary>
        public short Level;

        public byte Fluid;

        /// <summary>True for a member (a cinder cone of a volcano), listed only with its parent.</summary>
        public readonly bool IsMember => Parent >= 0;

        public bool Equals(Feature o){
            return Type == o.Type && Centre.Equals(o.Centre) && Radius == o.Radius && Hash == o.Hash && ShapeRadius == o.ShapeRadius &&
                   math.asuint(BaseY) == math.asuint(o.BaseY) && Variant == o.Variant && Activity == o.Activity && Member == o.Member &&
                   IsMember == o.IsMember && math.all(math.asuint(Dir) == math.asuint(o.Dir)) && math.asuint(Top) == math.asuint(o.Top) &&
                   math.asuint(Foot) == math.asuint(o.Foot) && math.asuint(Crater) == math.asuint(o.Crater) && math.asuint(Depth) == math.asuint(o.Depth) &&
                   math.asuint(Notch) == math.asuint(o.Notch) && math.asuint(Flow) == math.asuint(o.Flow) && Level == o.Level && Fluid == o.Fluid;
        }

        public override bool Equals(object obj){
            return obj is Feature f && Equals(f);
        }

        public override int GetHashCode(){
            return (int)math.hash(new int4(Type, Centre, Radius)) ^ (int)Hash;
        }

        public override string ToString(){
            return $"type {Type} at ({Centre.x}, {Centre.y}) r {Radius}";
        }
    }

    /// <summary>The feature rows of a world (§10.11). Owned by <see cref="Settings.WorldGenConfig" />.</summary>
    public struct FeatureConfig : IDisposable{
        [ReadOnly] public NativeArray<FeatureTypeDef> Types;
        [ReadOnly] public NativeArray<FeatureConditionDef> Conditions;

        public readonly bool IsCreated => Types.IsCreated;
        public readonly int Count => Types.IsCreated ? Types.Length : 0;

        /// <summary>True when every condition has its lattice slot (<see cref="FeatureList.Bind" />).</summary>
        public readonly bool IsBound{
            get{
                if (!Conditions.IsCreated) return false;
                for (int i = 0; i < Conditions.Length; i++)
                    if (Conditions[i].Slot < 0) return false;
                return true;
            }
        }

        /// <summary>The index of the type named <paramref name="name" /> (case-insensitive), −1 when none.</summary>
        public readonly int TypeIndex(string name){
            for (int i = 0; i < Count; i++)
                if (string.Equals(Types[i].Name.ToString(), name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        public static FeatureConfig Empty(Allocator allocator){
            return new FeatureConfig{
                Types = new NativeArray<FeatureTypeDef>(0, allocator), Conditions = new NativeArray<FeatureConditionDef>(0, allocator)
            };
        }

        /// <summary>The rows of <paramref name="rows" /> with biome ids from <paramref name="set" />; throws with every error of <see cref="FeatureRules.Errors" />.</summary>
        public static FeatureConfig Create(IReadOnlyList<FeatureType> rows, BiomeSet set, Allocator allocator){
            rows ??= Array.Empty<FeatureType>();
            List<string> errors = new(FeatureRules.Errors(rows));
            List<FeatureConditionDef> conditions = new();
            FeatureTypeDef[] types = new FeatureTypeDef[errors.Count == 0 ? rows.Count : 0];
            for (int i = 0; i < types.Length; i++){
                FeatureType t = rows[i];
                FeatureTypeDef d = new(){
                    Name = new FixedString32Bytes(t.Name), CellSize = t.CellSize, Spacing = t.Spacing, RadiusMin = t.RadiusMin, RadiusMax = t.RadiusMax,
                    Rarity = t.Rarity, Salt = FeatureList.TypeSalt(t.Salt), Provinces = (byte)t.Provinces, ConditionStart = conditions.Count,
                    NearFault = t.NearFault, Shape = (byte)t.Shape, ConditionsFirst = (byte)(t.ConditionsFirst ? 1 : 0), ShapeRadiusMin = t.ShapeRadiusMin,
                    ShapeRadiusMax = t.ShapeRadiusMax, ListRadiusScale = t.ListRadiusScale, ListRadiusAdd = t.ListRadiusAdd,
                    VariantCdf = FeatureRules.Cdf(t.VariantWeights), ActivityCdf = FeatureRules.Cdf(t.ActivityWeights), Fluid = (byte)t.Fluid,
                    FluidLevel = (short)t.FluidLevel, AvoidVolcano = t.AvoidVolcano, AvoidIslands = t.AvoidIslands
                };
                if (t.Biomes != null)
                    foreach (VoxelConfig.Data.Generation.Biome b in t.Biomes){
                        if (!b) continue;
                        int id = set && set.Biomes != null ? set.Biomes.IndexOf(b) : -1;
                        if (id < 0 || id > byte.MaxValue) errors.Add($"Features[{i}].Biomes: {b.name} is not in the BiomeSet");
                        else d.Biomes.Add(id);
                    }

                if (t.Conditions != null)
                    foreach (FeatureCondition c in t.Conditions)
                        conditions.Add(new FeatureConditionDef{ Output = new FixedString32Bytes(c.Output), Slot = -1, Min = c.Min, Max = c.Max });
                d.ConditionCount = conditions.Count - d.ConditionStart;
                types[i] = d;
            }

            if (errors.Count > 0) throw new InvalidOperationException("The feature rows have errors:\n" + string.Join("\n", errors));
            return new FeatureConfig{
                Types = new NativeArray<FeatureTypeDef>(types, allocator), Conditions = new NativeArray<FeatureConditionDef>(conditions.ToArray(), allocator)
            };
        }

        public void Dispose(){
            if (Types.IsCreated) Types.Dispose();
            if (Conditions.IsCreated) Conditions.Dispose();
        }
    }

    /// <summary>A candidate cell of one type: its hashed centre and priority, raw when it passed its rarity roll.</summary>
    internal struct FeatureCell{
        public int2 Centre;
        public uint Priority;
        public int Raw;
    }

    /// <summary>The working memory of <see cref="FeatureList.Build{TPrograms}" />: a chunk's lives in its buffers, a tool's is sized for its rectangle.</summary>
    internal unsafe struct FeatureScratch{
        public FeatureCell* Cells;
        public int CellCapacity;

        /// <summary>The list, <see cref="ListCapacity" /> long, with a point and <see cref="FeatureList.MaxSlots" /> values per entry.</summary>
        public Feature* List;

        public int ListCapacity;
        public int2* Points;
        public float* Values;
    }

    /// <summary>
    ///     <c>BuildFeatureList(rect)</c> (WorldGen v2 §10.11, AD-67): every feature whose centre lies within its
    ///     type's radius + 33 (<see cref="Padding" />) of a rectangle. One function for the chunk (P1g, <see cref="Run{TPrograms}" />), the report,
    ///     the preview and <c>locate</c> (<see cref="Find" />), so all four see the same features:
    ///     <list type="number">
    ///         <item>per type, one candidate per cell at a hashed lattice column, raw when its rarity roll passes;</item>
    ///         <item>
    ///             a raw candidate is dropped when a raw candidate of the same type and higher priority lies closer than the
    ///             spacing (not transitive, so the order of the search never matters; hashes only);
    ///         </item>
    ///         <item>the survivors read their conditions through the point program (AD-61), so a condition equals the chunk's value.</item>
    ///     </list>
    /// </summary>
    public static unsafe class FeatureList{
        /// <summary>
        ///     The padded lattice's reach past the chunk: its points run from the chunk's first column − 32 to its last
        ///     column + 33 (origin − 32 … origin + 64, §2.2), so a feature whose centre lies its radius + 33 outside still
        ///     reaches a lattice point the chunk interpolates.
        /// </summary>
        public const int Padding = DensityLayout.Padding + 1;

        /// <summary>Limits of the rows (checked by <see cref="FeatureRules" />).</summary>
        public const int MaxTypes = 32, MaxConditions = 16, MinCellSize = 16, MaxReach = 4096;

        /// <summary>
        ///     The values per candidate: province a and b, the five climate parameters, the fault field and region, then
        ///     every condition's output.
        /// </summary>
        public const int FixedSlots = 9, MaxSlots = FixedSlots + MaxConditions;

        private const int SlotFaultField = 7, SlotFaultRegion = 8;

        /// <summary>A chunk's working memory: the candidate cells of one type, and the features of all types.</summary>
        public const int ChunkRawCells = 1024, ChunkCapacity = 128;

        /// <summary>A conditions-first row's candidates read their conditions in batches of at most this many.</summary>
        private const int ConditionBatch = 64;

        /// <summary>The most cells a chunk-sized rectangle (32 columns) at any position overlaps on one axis, squared, for a margin and cell size.</summary>
        public static int ChunkCells(int margin, int cellSize){
            int axis = (DensityLayout.ChunkSize - 1 + 2 * margin) / cellSize + 2;
            return axis * axis;
        }

        /// <summary>
        ///     The most features of one row a chunk lists: its cells, and with a spacing s no more than discs of diameter s
        ///     can pack (density at most π / √12) into the listed square grown by s / 2 on every side. A row's kept centres
        ///     lie at least s apart and a chunk lists those in a square of side L (the chunk grown by the margin), so where s
        ///     passes L · √2 the square holds one of them, and where s passes 1.0353 · L (√6 − √2, the widest three points
        ///     can spread in a square) at most two.
        /// </summary>
        public static int ChunkListed(int margin, int cellSize, int spacing){
            int cells = ChunkCells(margin, cellSize);
            if (spacing <= 0) return cells;
            double square = DensityLayout.ChunkSize - 1 + 2.0 * margin;
            if (spacing > square * Math.Sqrt(2.0)) return Math.Min(cells, 1);
            if (spacing > square * 1.0353) return Math.Min(cells, 2);
            double side = square + spacing;
            double packed = side * side * 0.9069 / (Math.PI * spacing * spacing / 4.0);
            return (int)Math.Min(cells, Math.Floor(packed));
        }

        internal static uint TypeSalt(int rowSalt){
            return Hash.Mix(HashSalts.FeatureCell + (uint)rowSalt * 0x9E3779B9u);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int FloorDiv(int a, int b){
            return a >= 0 ? a / b : -((-a + b - 1) / b);
        }

        internal static uint Roll(uint hash, int roll){
            return Hash.Hash32(roll, 0, hash, HashSalts.FeatureRoll);
        }

        /// <summary>The cells [first, last] of size <paramref name="cell" /> that columns within <paramref name="margin" /> of [lo, hi] fall in.</summary>
        public static void CellRange(int2 lo, int2 hi, int margin, int cell, out int2 first, out int2 last){
            first = new int2(FloorDiv(lo.x - margin, cell), FloorDiv(lo.y - margin, cell));
            last = new int2(FloorDiv(hi.x + margin, cell), FloorDiv(hi.y + margin, cell));
        }

        /// <summary>The candidate of cell (<paramref name="gx" />, <paramref name="gz" />): false when its rarity roll fails.</summary>
        public static bool Candidate(in FeatureTypeDef t, uint seed, int gx, int gz, out int2 centre, out uint hash, out uint priority){
            hash = Hash.Hash32(gx, gz, seed, t.Salt);
            priority = Roll(hash, 3);
            int steps = t.CellSize / GraphPoints.Stride;
            centre = new int2(gx * t.CellSize + (int)(Roll(hash, 1) % (uint)steps) * GraphPoints.Stride,
                gz * t.CellSize + (int)(Roll(hash, 2) % (uint)steps) * GraphPoints.Stride);
            return (Roll(hash, 0) & 0xFFFFFF) / 16777216f < t.Rarity;
        }

        /// <summary>The hashed radius of a feature in [RadiusMin, RadiusMax].</summary>
        public static int Radius(in FeatureTypeDef t, uint hash){
            return t.RadiusMin + (int)(Roll(hash, 4) % (uint)(t.RadiusMax - t.RadiusMin + 1));
        }

        /// <summary>A strict total order of the candidates of one type: priority, then cell z, then cell x.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Outranks(uint pa, int2 ca, uint pb, int2 cb){
            if (pa != pb) return pa > pb;
            if (ca.y != cb.y) return ca.y > cb.y;
            return ca.x > cb.x;
        }

        /// <summary>
        ///     The features of every type whose centre lies within that type's <see cref="FeatureTypeDef.ListMargin" /> of
        ///     the columns [<paramref name="lo" />, <paramref name="hi" />] (inclusive), into <c>s.List</c>; −1 when the
        ///     scratch is too small. <paramref name="reverse" /> walks the cells backwards and <paramref name="staged" /> false reads the conditions-first rows with the lattice program (tests: neither changes the list).
        ///     The registers and scratch floats are the caller's, as for <see cref="GraphPoints.Run{TPrograms}" />.
        /// </summary>
        internal static int Build<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in BiomeLayoutData layout, int2 lo, int2 hi, in FeatureScratch s, float* registers, float* scratchFloats, ref GraphWorkCounters counters,
            bool reverse = false, bool staged = true) where TPrograms : struct, IGraphPrograms{
            // Spacing-first rows: the spacing on the raw candidates, then the conditions on the survivors.
            int count = 0;
            for (int type = 0; type < features.Count; type++){
                if (features.Types[type].ConditionsFirst != 0) continue;
                count = Spaced(features.Types[type], type, seed, lo, hi, s, count, reverse);
                if (count < 0) return -1;
            }

            if (count > 0) count = Conditions(programs, code, terrain, seed, features, layout, s, count, registers, scratchFloats, ref counters, false);

            // Conditions-first rows (AD-142): the conditions on every raw candidate of the search area, then the spacing
            // among those that pass; their entries need no second read.
            for (int type = 0; type < features.Count; type++){
                if (features.Types[type].ConditionsFirst == 0) continue;
                count = ConditionsFirst(programs, code, terrain, seed, features, layout, type, lo, hi, s, count, registers, scratchFloats, ref counters, reverse,
                    staged);
                if (count < 0) return -1;
            }

            if (count > 0) count = NodeFields(programs, code, terrain, seed, features, s, count, registers, scratchFloats, ref counters);
            return count;
        }

        /// <summary>The raw candidates of type <paramref name="type" /> over the search area into <c>s.Cells</c>; false when they do not fit.</summary>
        private static bool RawCells(in FeatureTypeDef t, uint seed, int2 lo, int2 hi, in FeatureScratch s, out int2 first, out int2 n){
            CellRange(lo, hi, t.SearchMargin, t.CellSize, out first, out int2 last);
            n = last - first + 1;
            if ((long)n.x * n.y > s.CellCapacity) return false;
            for (int gz = 0; gz < n.y; gz++)
            for (int gx = 0; gx < n.x; gx++){
                FeatureCell* c = s.Cells + gz * n.x + gx;
                c->Raw = Candidate(t, seed, first.x + gx, first.y + gz, out c->Centre, out _, out c->Priority) ? 1 : 0;
            }

            return true;
        }

        /// <summary>
        ///     Appends the raw candidates of <c>s.Cells</c> (type <paramref name="type" />) that lie within the list margin
        ///     and that no raw candidate of higher priority lies closer to than the spacing; the new count, −1 when the list is full.
        /// </summary>
        private static int Spaced(in FeatureTypeDef t, int type, uint seed, int2 lo, int2 hi, in FeatureScratch s, int count, bool reverse, bool cellsReady = false,
            int2 readyFirst = default, int2 readyN = default){
            int2 first = readyFirst, n = readyN;
            if (!cellsReady && !RawCells(t, seed, lo, hi, s, out first, out n)) return -1;
            {
                CellRange(lo, hi, t.ListMargin, t.CellSize, out int2 listFirst, out int2 listLast);
                int2 listLo = lo - t.ListMargin, listHi = hi + t.ListMargin;
                int2 m = listLast - listFirst + 1;
                int reach = t.Spacing > 0 ? t.Spacing / t.CellSize + 1 : 0;
                long spacing2 = (long)t.Spacing * t.Spacing;
                for (int k = 0; k < m.x * m.y; k++){
                    int kk = reverse ? m.x * m.y - 1 - k : k;
                    int2 g = listFirst - first + new int2(kk % m.x, kk / m.x);
                    FeatureCell c = s.Cells[g.y * n.x + g.x];
                    if (c.Raw == 0 || math.any(c.Centre < listLo) || math.any(c.Centre > listHi)) continue;
                    bool dropped = false;
                    for (int dz = math.max(-reach, -g.y); dz <= math.min(reach, n.y - 1 - g.y) && !dropped; dz++)
                    for (int dx = math.max(-reach, -g.x); dx <= math.min(reach, n.x - 1 - g.x); dx++){
                        if (dx == 0 && dz == 0) continue;
                        FeatureCell o = s.Cells[(g.y + dz) * n.x + g.x + dx];
                        if (o.Raw == 0 || !Outranks(o.Priority, g + new int2(dx, dz), c.Priority, g)) continue;
                        long ex = o.Centre.x - c.Centre.x, ez = o.Centre.y - c.Centre.y;
                        if (ex * ex + ez * ez < spacing2){
                            dropped = true;
                            break;
                        }
                    }

                    if (dropped) continue;
                    if (count >= s.ListCapacity) return -1;
                    int2 cell = first + g;
                    uint hash = Hash.Hash32(cell.x, cell.y, seed, t.Salt);
                    s.List[count++] = new Feature{ Type = type, Centre = c.Centre, Radius = Radius(t, hash), Hash = hash, Parent = -1 };
                }
            }

            return count;
        }

        /// <summary>
        ///     A conditions-first row (AD-142): the spacing runs among the raw candidates that pass their conditions. The ones
        ///     inside the list margin read them first; most chunks have none there and stop. Of the others only those read
        ///     them that could drop a passing one, by their distance and priority, so the list is the one that reading every
        ///     candidate gives. The new count, −1 when the scratch is too small.
        /// </summary>
        private static int ConditionsFirst<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in BiomeLayoutData layout, int type, int2 lo, int2 hi, in FeatureScratch s, int count, float* registers, float* scratchFloats,
            ref GraphWorkCounters counters, bool reverse, bool staged) where TPrograms : struct, IGraphPrograms{
            FeatureTypeDef t = features.Types[type];
            if (!RawCells(t, seed, lo, hi, s, out int2 first, out int2 n)) return -1;
            int batch = math.min(ConditionBatch, s.ListCapacity - count);
            if (batch <= 0) return -1;
            int2 listLo = lo - t.ListMargin, listHi = hi + t.ListMargin;
            int cells = n.x * n.y, inside = 0;
            for (int i = 0; i < cells; i++){
                FeatureCell* c = s.Cells + i;
                if (c->Raw == 0 || math.any(c->Centre < listLo) || math.any(c->Centre > listHi)) continue;
                c->Raw = Asked;
                inside++;
            }

            if (inside == 0) return count;
            if (Ask(programs, code, terrain, seed, features, layout, type, first, n, s, count, batch, registers, scratchFloats, ref counters, staged) == 0) return count;
            // The rivals of those that passed.
            int reach = t.Spacing > 0 ? t.Spacing / t.CellSize + 1 : 0;
            long spacing2 = (long)t.Spacing * t.Spacing;
            for (int i = 0; i < cells; i++){
                FeatureCell c = s.Cells[i];
                if (c.Raw != Passed || math.any(c.Centre < listLo) || math.any(c.Centre > listHi)) continue;
                int2 g = new(i % n.x, i / n.x);
                for (int gz = math.max(0, g.y - reach); gz <= math.min(n.y - 1, g.y + reach); gz++)
                for (int gx = math.max(0, g.x - reach); gx <= math.min(n.x - 1, g.x + reach); gx++){
                    FeatureCell* o = s.Cells + gz * n.x + gx;
                    if (o->Raw != 1 || !Outranks(o->Priority, new int2(gx, gz), c.Priority, g)) continue;
                    long ex = o->Centre.x - c.Centre.x, ez = o->Centre.y - c.Centre.y;
                    if (ex * ex + ez * ez < spacing2) o->Raw = Asked;
                }
            }

            Ask(programs, code, terrain, seed, features, layout, type, first, n, s, count, batch, registers, scratchFloats, ref counters, staged);
            for (int i = 0; i < cells; i++) s.Cells[i].Raw = s.Cells[i].Raw == Passed ? 1 : 0;
            return Spaced(t, type, seed, lo, hi, s, count, reverse, true, first, n);
        }

        /// <summary>The states of a conditions-first candidate past raw (1): passed its conditions, and still to read them.</summary>
        private const int Passed = 2, Asked = 3;

        /// <summary>
        ///     Reads the conditions of the <see cref="Asked" /> candidates of <c>s.Cells</c>, in batches of <paramref name="batch" /> as
        ///     list entries after the first <paramref name="count" />: they become <see cref="Passed" /> or 0. How many passed.
        /// </summary>
        private static int Ask<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in BiomeLayoutData layout, int type, int2 first, int2 n, in FeatureScratch s, int count, int batch, float* registers, float* scratchFloats,
            ref GraphWorkCounters counters, bool staged) where TPrograms : struct, IGraphPrograms{
            int size = features.Types[type].CellSize, cells = n.x * n.y, passed = 0;
            FeatureScratch sub = s;
            sub.List = s.List + count;
            sub.ListCapacity = s.ListCapacity - count;
            for (int start = 0; start < cells;){
                int m = 0;
                for (; start < cells && m < batch; start++){
                    if (s.Cells[start].Raw != Asked) continue;
                    s.Cells[start].Raw = 0;
                    sub.List[m++] = new Feature{ Type = type, Centre = s.Cells[start].Centre, Parent = -1 };
                }

                if (m == 0) break;
                int kept = Conditions(programs, code, terrain, seed, features, layout, sub, m, registers, scratchFloats, ref counters, staged);
                // A kept candidate's cell is the one its centre lies in.
                for (int k = 0; k < kept; k++){
                    int2 g = new int2(FloorDiv(sub.List[k].Centre.x, size), FloorDiv(sub.List[k].Centre.y, size)) - first;
                    s.Cells[g.y * n.x + g.x].Raw = Passed;
                }

                passed += kept;
            }

            return passed;
        }

        /// <summary>Whether program <paramref name="program" /> writes lattice slot <paramref name="slot" /> (a cut point program may not).</summary>
        internal static bool Writes(in GraphCode code, int program, int slot){
            if (program < 0 || slot < 0) return false;
            GraphProgram p = code.Programs[program];
            for (int o = 0; o < p.OutputCount; o++)
                if (code.Slots[p.OutputStart + o].Slot == slot)
                    return true;
            return false;
        }

        /// <summary>
        ///     The point program that gives every value a type's conditions read: the placement program when it writes
        ///     them all (it computes only the placement outputs), else the lattice program.
        /// </summary>
        private static int ReadProgram(in GraphCode code, in DensityTerrainGraph terrain, in FeatureConfig features, in FeatureTypeDef t, int* slots){
            int placement = terrain.Graph.PlacementProgram;
            if (placement < 0) return terrain.Graph.LatticeProgram;
            bool all = true;
            if (t.Provinces != 0) all &= Writes(code, placement, slots[0]) && Writes(code, placement, slots[1]);
            if (!t.Biomes.IsEmpty)
                for (int p = 0; p < BiomeBox.Parameters; p++)
                    all &= Writes(code, placement, slots[2 + p]);
            if (t.NearFault > 0f) all &= Writes(code, placement, slots[SlotFaultField]) && Writes(code, placement, slots[SlotFaultRegion]);
            for (int c = t.ConditionStart; c < t.ConditionStart + t.ConditionCount; c++) all &= Writes(code, placement, slots[FixedSlots + c]);
            return all ? placement : terrain.Graph.LatticeProgram;
        }

        /// <summary>
        ///     Keeps the first <paramref name="count" /> list entries whose centre passes its type's conditions; returns how
        ///     many. <paramref name="staged" /> (entries of one type, the conditions-first rows): the province program
        ///     drops the entries outside the type's provinces first, then the cheapest program that gives the rest reads
        ///     them; every program gives the lattice program's values bit for bit, so staged and unstaged keep the same entries.
        /// </summary>
        private static int Conditions<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in BiomeLayoutData layout, in FeatureScratch s, int count, float* registers, float* scratchFloats, ref GraphWorkCounters counters, bool staged)
            where TPrograms : struct, IGraphPrograms{
            int slotCount = FixedSlots + features.Conditions.Length;
            int* slots = stackalloc int[MaxSlots];
            slots[0] = terrain.Geology.IsCreated ? terrain.Geology.ProvinceA : -1;
            slots[1] = terrain.Geology.IsCreated ? terrain.Geology.ProvinceB : -1;
            for (int p = 0; p < BiomeBox.Parameters; p++) slots[2 + p] = terrain.PlacementClimateSlot(p);
            slots[SlotFaultField] = terrain.Geology.IsCreated ? terrain.Geology.FaultField : -1;
            slots[SlotFaultRegion] = terrain.Geology.IsCreated ? terrain.Geology.FaultRegion : -1;
            for (int c = 0; c < features.Conditions.Length; c++) slots[FixedSlots + c] = features.Conditions[c].Slot;
            int program = terrain.Graph.LatticeProgram;
            if (staged){
                FeatureTypeDef t = features.Types[s.List[0].Type];
                int province = terrain.Graph.ProvinceProgram;
                if (t.Provinces != 0 && province >= 0){
                    for (int i = 0; i < count; i++) s.Points[i] = s.List[i].Centre;
                    GraphPoints.Run(programs, code, province, seed, s.Points, count, slots, 2, s.Values, registers, scratchFloats, ref counters);
                    int inside = 0;
                    for (int i = 0; i < count; i++){
                        float a = s.Values[2 * i], b = s.Values[2 * i + 1];
                        if (math.isnan(a) || math.isnan(b) || ((t.Provinces >> (int)GeologyLayer.ProvinceOf(a, b)) & 1) == 0) continue;
                        s.List[inside++] = s.List[i];
                    }

                    count = inside;
                    if (count == 0) return 0;
                }

                program = ReadProgram(code, terrain, features, t, slots);
            }

            for (int i = 0; i < count; i++) s.Points[i] = s.List[i].Centre;
            GraphPoints.Run(programs, code, program, seed, s.Points, count, slots, slotCount, s.Values, registers, scratchFloats, ref counters);

            float* climate = stackalloc float[BiomeBox.Parameters];
            // The candidates that still need the near-fault test keep their fault field; its gradient comes from the
            // lattice neighbours (+4, 0) and (0, +4), as P1g measures a column on a lattice point (GeologyPass).
            // The chunk's list fits the stack; the tools' larger lists (locate, the report) take Temp memory.
            float* fieldStack = stackalloc float[ChunkCapacity];
            byte* stateStack = stackalloc byte[ChunkCapacity];
            bool heap = count > ChunkCapacity;
            float* field = heap ? (float*)UnsafeUtility.Malloc(count * sizeof(float), 16, Allocator.Temp) : fieldStack;
            byte* state = heap ? (byte*)UnsafeUtility.Malloc(count, 16, Allocator.Temp) : stateStack;
            int pending = 0;
            for (int i = 0; i < count; i++){
                FeatureTypeDef t = features.Types[s.List[i].Type];
                float* v = s.Values + (long)i * slotCount;
                state[i] = 0;
                if (!Passes(t, features, layout, v, climate)) continue;
                if (t.NearFault <= 0f){
                    state[i] = 1;
                    continue;
                }

                if (math.isnan(v[SlotFaultField]) || !GeologyLayer.InFaultRegion(v[SlotFaultRegion])) continue;
                field[i] = v[SlotFaultField];
                state[i] = 2;
                pending++;
            }

            if (pending > 0) NearFault(programs, code, terrain, seed, features, s, count, field, state, registers, scratchFloats, ref counters);
            int kept = 0;
            for (int i = 0; i < count; i++)
                if (state[i] == 1)
                    s.List[kept++] = s.List[i];
            if (heap){
                UnsafeUtility.Free(field, Allocator.Temp);
                UnsafeUtility.Free(state, Allocator.Temp);
            }

            return kept;
        }

        /// <summary>The near-fault test of the entries in state 2: state 1 when the fault trace lies within the type's NearFault, else 0.</summary>
        private static void NearFault<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in FeatureScratch s, int count, float* field, byte* state, float* registers, float* scratchFloats, ref GraphWorkCounters counters)
            where TPrograms : struct, IGraphPrograms{
            int slot = terrain.Geology.FaultField;
            int batch = math.max(1, math.min(s.ListCapacity, ChunkCapacity) / 2);
            int* index = stackalloc int[ChunkCapacity];
            for (int start = 0; start < count;){
                int n = 0;
                for (; start < count && n < batch; start++){
                    if (state[start] != 2) continue;
                    int2 c = s.List[start].Centre;
                    s.Points[2 * n] = c + new int2(GraphPoints.Stride, 0);
                    s.Points[2 * n + 1] = c + new int2(0, GraphPoints.Stride);
                    index[n++] = start;
                }

                if (n == 0) break;
                GraphPoints.Run(programs, code, terrain.Graph.LatticeProgram, seed, s.Points, 2 * n, &slot, 1, s.Values, registers, scratchFloats, ref counters);
                for (int k = 0; k < n; k++){
                    int i = index[k];
                    float f = field[i];
                    float2 gradient = GeologyLayer.CellGradient(f, s.Values[2 * k], s.Values[2 * k + 1], 0f, 0f, 0f);
                    state[i] = GeologyLayer.FaultDistance(f, gradient) <= features.Types[s.List[i].Type].NearFault ? (byte)1 : (byte)0;
                }
            }
        }

        /// <summary>
        ///     A node row's own fields (AD-146): its hashed shape radius, variant, activity and direction, its list radius
        ///     from the shape radius, and its base height (<c>surface_unfeatured</c> at the centre, read with the feature
        ///     channels neutral: the unfeatured world, so no feature shapes another's base). A volcano then reads the
        ///     unfeatured ground on a ring at R for its foot, takes its heights and lake (<see cref="VolcanoShapes" />), and
        ///     appends its cinder cones as members (AD-133). The new count, −1 when the list is full.
        /// </summary>
        private static int NodeFields<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in FeatureScratch s, int count, float* registers, float* scratchFloats, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int nodes = 0, volcanoes = 0, avoiding = 0, vents = 0, dolines = 0, highlights = 0;
            for (int i = 0; i < count; i++){
                FeatureTypeDef t = features.Types[s.List[i].Type];
                if (t.AvoidVolcano > 0) avoiding++;
                if (!t.IsNode) continue;
                ref Feature f = ref s.List[i];
                f.ShapeRadius = t.ShapeRadiusMin + (int)(Roll(f.Hash, 5) % (uint)(t.ShapeRadiusMax - t.ShapeRadiusMin + 1));
                f.Radius = math.min(t.RadiusMax, (int)math.ceil(t.ListRadiusScale * f.ShapeRadius + t.ListRadiusAdd));
                f.Variant = Pick(t.VariantCdf, Roll(f.Hash, 6));
                f.Activity = Pick(t.ActivityCdf, Roll(f.Hash, 7));
                f.Dir = Direction(f.Hash);
                f.Level = -1;
                if (t.Shape == (byte)FeatureShape.Volcano){
                    VolcanoShapes.Radii(ref f, t);
                    volcanoes++;
                }
                else if (t.Shape == (byte)FeatureShape.Vent) vents++;
                else if (t.Shape == (byte)FeatureShape.Doline) dolines++;
                else if (t.Shape == (byte)FeatureShape.Highlight) highlights++;

                nodes++;
            }

            if (nodes == 0) return count;
            if (avoiding > 0 && volcanoes > 0){
                count = AvoidVolcanoes(features, s, count);
                nodes = 0;
                for (int i = 0; i < count; i++)
                    if (features.Types[s.List[i].Type].IsNode)
                        nodes++;
            }

            for (int i = 0, k = 0; i < count; i++)
                if (features.Types[s.List[i].Type].IsNode)
                    s.Points[k++] = s.List[i].Centre;
            int slot = terrain.SurfaceUnfeaturedSlot;
            int program = Writes(code, terrain.Graph.PlacementProgram, slot) ? terrain.Graph.PlacementProgram : terrain.Graph.LatticeProgram;
            GraphPoints.Run(programs, code, program, seed, s.Points, nodes, &slot, 1, s.Values, registers, scratchFloats, ref counters);
            for (int i = 0, k = 0; i < count; i++)
                if (features.Types[s.List[i].Type].IsNode)
                    s.List[i].BaseY = s.Values[k++];
            // The relatives' own heights and lakes (§10.18).
            for (int i = 0; i < count; i++){
                byte shape = features.Types[s.List[i].Type].Shape;
                if (shape == (byte)FeatureShape.Plug || shape == (byte)FeatureShape.Maar) RelativeShapes.Heights(ref s.List[i], (FeatureShape)shape);
            }

            count = Islands(programs, code, terrain, seed, features, s, count, registers, scratchFloats, ref counters);
            if (count < 0) return -1;
            if (vents > 0) count = Vents(programs, code, terrain, seed, features, s, count, registers, scratchFloats, ref counters);
            if (dolines > 0) count = Dolines(programs, code, terrain, seed, features, s, count, registers, scratchFloats, ref counters);
            if (highlights > 0) count = Highlights(programs, code, terrain, seed, features, s, count, registers, scratchFloats, ref counters);
            if (volcanoes == 0) return GeothermalParts(programs, code, terrain, seed, features, s, count, program, slot, registers, scratchFloats, ref counters);

            // The volcanoes' feet: the lowest unfeatured ground on a ring at R, in batches of whole rings.
            const int ring = VolcanoShapes.FootSamples;
            int perBatch = math.max(1, s.ListCapacity / ring);
            int* batch = stackalloc int[ChunkCapacity];
            for (int start = 0; start < count;){
                int m = 0;
                for (; start < count && m < math.min(perBatch, ChunkCapacity); start++){
                    if (features.Types[s.List[start].Type].Shape != (byte)FeatureShape.Volcano) continue;
                    Feature f = s.List[start];
                    for (int k = 0; k < ring; k++)
                        s.Points[m * ring + k] = f.Centre + (int2)math.round(VolcanoShapes.RingDirection(k) * f.ShapeRadius);
                    batch[m++] = start;
                }

                if (m == 0) break;
                GraphPoints.Run(programs, code, program, seed, s.Points, m * ring, &slot, 1, s.Values, registers, scratchFloats, ref counters);
                for (int j = 0; j < m; j++){
                    float low = float.NaN;
                    for (int k = 0; k < ring; k++){
                        float v = s.Values[j * ring + k];
                        if (!math.isnan(v)) low = math.isnan(low) ? v : math.min(low, v);
                    }

                    VolcanoShapes.Heights(ref s.List[batch[j]], low);
                }
            }

            // The cinder cones and the geothermal fields at the foot of dormant volcanoes, listed with their volcano only (AD-133, AD-233).
            int geothermal = -1;
            for (int t = 0; t < features.Count && geothermal < 0; t++)
                if (features.Types[t].Shape == (byte)FeatureShape.Geothermal)
                    geothermal = t;
            int listed = count;
            for (int i = 0; i < listed; i++){
                if (features.Types[s.List[i].Type].Shape != (byte)FeatureShape.Volcano) continue;
                int n = VolcanoShapes.CinderCount(s.List[i]);
                int fields = geothermal >= 0 ? RelativeShapes.VolcanoFieldCount(s.List[i]) : 0;
                if (count + n + fields > s.ListCapacity) return -1;
                for (int k = 0; k < n; k++) s.List[count++] = VolcanoShapes.Cinder(s.List[i], i, k, n);
                for (int k = 0; k < fields; k++) s.List[count++] = RelativeShapes.VolcanoField(s.List[i], i, geothermal, k);
            }

            return GeothermalParts(programs, code, terrain, seed, features, s, count, program, slot, registers, scratchFloats, ref counters);
        }

        /// <summary>
        ///     The sea volcanoes (§10.18): every hot-spot chain takes the line of the 8 directions (<see cref="IslandShapes.ChainDirection" />)
        ///     whose slots keep the most islands in open ocean (unlifted continentalness under <see cref="IslandShapes.MemberOcean" />,
        ///     the first on a tie, DEC-740), gives its kept islands their ages from the young end (AD-194) and appends them as
        ///     members, each only where its coast clearance ring lies in deep ocean (<see cref="IslandShapes.Clear" />, DEC-873; a
        ///     chain whose middle island fails it is dropped whole first); then every island reads the unlifted continentalness (its lift) and the unfeatured floor at its centre,
        ///     in batches, and takes its sizes. A chain's middle island lists its members, so its list radius covers them. The
        ///     new count, −1 when the list is full.
        /// </summary>
        private static int Islands<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in FeatureScratch s, int count, float* registers, float* scratchFloats, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int islands = 0;
            for (int i = 0; i < count; i++)
                if (IslandShapes.IsIsland(features.Types[s.List[i].Type].Shape))
                    islands++;
            if (islands == 0) return count;
            int placement = terrain.Graph.PlacementProgram;
            int* slots = stackalloc int[2];
            slots[0] = terrain.PlacementC;
            slots[1] = terrain.SurfaceUnfeaturedSlot;
            int cProgram = Writes(code, placement, slots[0]) ? placement : terrain.Graph.LatticeProgram;
            const int per = IslandShapes.ClearPoints;
            // A chain whose middle island has no deep ocean round it goes whole; the test reads only that island, so every
            // chunk that lists the chain drops it alike. A dropped middle island is marked by a negative radius, then removed.
            int dropped = 0;
            int* hot = stackalloc int[ChunkCapacity / per];
            for (int start = 0; start < count;){
                int b = 0, pts = 0;
                for (; start < count && pts + per <= ChunkCapacity; start++){
                    if (features.Types[s.List[start].Type].Shape != (byte)FeatureShape.Hotspot) continue;
                    hot[b++] = start;
                    for (int k = 0; k < per; k++) s.Points[pts++] = IslandShapes.ClearPoint(s.List[start].Centre, k);
                }

                if (b == 0) break;
                GraphPoints.Run(programs, code, cProgram, seed, s.Points, pts, slots, 1, s.Values, registers, scratchFloats, ref counters);
                for (int j = 0; j < b; j++)
                    if (!IslandShapes.Clear(s.Values + j * per)){
                        s.List[hot[j]].Radius = -1;
                        dropped++;
                    }
            }

            if (dropped > 0) count = Compact(s, count);

            int* keep = stackalloc int[IslandShapes.ChainMax];
            int listed = count;
            for (int i = 0; i < listed; i++){
                if (features.Types[s.List[i].Type].Shape != (byte)FeatureShape.Hotspot) continue;
                Feature p = s.List[i];
                int n = IslandShapes.ChainCount(p), m = IslandShapes.ParentSlot(n), others = n - 1, points = 0;
                float spacing = IslandShapes.ChainSpacing(p);
                for (int j = 0; j < IslandShapes.ChainDirections; j++){
                    float2 d = IslandShapes.ChainDirection(p, j);
                    for (int k = 0; k < n; k++)
                        if (k != m)
                            s.Points[points++] = IslandShapes.SlotCentre(p, d, k, n, spacing);
                }

                GraphPoints.Run(programs, code, cProgram, seed, s.Points, points, slots, 1, s.Values, registers, scratchFloats, ref counters);
                int best = -1, line = 0;
                for (int j = 0; j < IslandShapes.ChainDirections; j++){
                    int kept = 0;
                    for (int q = 0; q < others; q++)
                        if (s.Values[j * others + q] < IslandShapes.MemberOcean)
                            kept++;
                    if (kept <= best) continue;
                    best = kept;
                    line = j;
                }

                float2 dir = IslandShapes.ChainDirection(p, line);
                bool first = IslandShapes.YoungAtFirst(p);
                // The line's members in open ocean (NaN keeps none: the comparison is false), then their clearance rings.
                int ring = 0;
                for (int k = 0; k < n; k++){
                    keep[k] = k == m || s.Values[line * others + (k < m ? k : k - 1)] < IslandShapes.MemberOcean ? 1 : 0;
                    if (k == m || keep[k] == 0) continue;
                    int2 c = IslandShapes.SlotCentre(p, dir, k, n, spacing);
                    for (int r = 0; r < per; r++) s.Points[ring++] = IslandShapes.ClearPoint(c, r);
                }

                if (ring > 0) GraphPoints.Run(programs, code, cProgram, seed, s.Points, ring, slots, 1, s.Values, registers, scratchFloats, ref counters);
                int keptAll = 0, age = 0;
                for (int k = 0, at = 0; k < n; k++){
                    if (k != m && keep[k] != 0){
                        if (!IslandShapes.Clear(s.Values + at)) keep[k] = 0;
                        at += per;
                    }

                    keptAll += keep[k];
                }

                for (int q = 0; q < n; q++){
                    int k = first ? q : n - 1 - q;
                    if (keep[k] == 0) continue;
                    byte a = IslandShapes.Age(age, keptAll);
                    float share = IslandShapes.SizeShare(age++, keptAll);
                    if (k == m){
                        s.List[i].Variant = a;
                        s.List[i].Notch = share;
                        continue;
                    }

                    if (count >= s.ListCapacity) return -1;
                    s.List[count++] = IslandShapes.Member(p, i, k, a, share, IslandShapes.SlotCentre(p, dir, k, n, spacing));
                }
            }

            // Every island's lift and floor, in batches.
            int program = Writes(code, placement, slots[0]) && Writes(code, placement, slots[1]) ? placement : terrain.Graph.LatticeProgram;
            int room = math.min(s.ListCapacity, ChunkCapacity);
            int* batch = stackalloc int[ChunkCapacity];
            for (int start = 0; start < count;){
                int b = 0;
                for (; start < count && b < room; start++){
                    if (!IslandShapes.IsIsland(features.Types[s.List[start].Type].Shape)) continue;
                    s.Points[b] = s.List[start].Centre;
                    batch[b++] = start;
                }

                if (b == 0) break;
                GraphPoints.Run(programs, code, program, seed, s.Points, b, slots, 2, s.Values, registers, scratchFloats, ref counters);
                for (int j = 0; j < b; j++){
                    ref Feature f = ref s.List[batch[j]];
                    float cu = s.Values[2 * j];
                    f.BaseY = s.Values[2 * j + 1];
                    IslandShapes.Island(ref f, cu);
                }
            }

            // The middle island's list radius covers its chain.
            for (int i = listed; i < count; i++){
                Feature f = s.List[i];
                ref Feature p = ref s.List[f.Parent];
                float2 e = f.Centre - p.Centre;
                p.Radius = math.max(p.Radius, (int)math.ceil(math.sqrt(math.dot(e, e)) + f.Radius));
            }

            return count;
        }

        /// <summary>
        ///     Removes the entries marked by a negative radius, and their members; the list keeps its order. Two passes: every
        ///     entry's new index first, then the move, so a member's parent is remapped by the list as it was (a member of a
        ///     dropped parent, or listed before it, goes with it). The new count.
        /// </summary>
        private static int Compact(in FeatureScratch s, int count){
            short* index = stackalloc short[count];
            int kept = 0;
            for (int i = 0; i < count; i++){
                Feature f = s.List[i];
                bool gone = f.Radius < 0 || f.Parent >= 0 && (f.Parent >= i || index[f.Parent] < 0);
                index[i] = gone ? (short)-1 : (short)kept++;
            }

            for (int i = 0; i < count; i++){
                if (index[i] < 0) continue;
                Feature f = s.List[i];
                if (f.Parent >= 0) f.Parent = index[f.Parent];
                s.List[index[i]] = f;
            }

            return kept;
        }

        /// <summary>
        ///     The vent fields (§10.18), after the islands: each takes its heights (<see cref="VentShapes.Heights" />), then goes
        ///     where its clearance ring (<see cref="VentShapes.Clear" />) leaves the deep sea or meets the sea ice, or where a listed
        ///     island lies closer than the row's distance. A chain that close is in the list of every chunk that lists the
        ///     vent field (the rows' check), and no chain reads the vent fields, so the drop is the same in every chunk. The new count.
        /// </summary>
        private static int Vents<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in FeatureScratch s, int count, float* registers, float* scratchFloats, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int placement = terrain.Graph.PlacementProgram;
            int* slots = stackalloc int[2];
            slots[0] = terrain.PlacementC;
            slots[1] = terrain.PlacementClimateSlot(BiomeBox.Temperature);
            int program = Writes(code, placement, slots[0]) && Writes(code, placement, slots[1]) ? placement : terrain.Graph.LatticeProgram;
            int room = math.min(s.ListCapacity, ChunkCapacity);
            const int per = VentShapes.ClearPoints;
            int* batch = stackalloc int[ChunkCapacity / per];
            int dropped = 0;
            for (int start = 0; start < count;){
                int b = 0, points = 0;
                for (; start < count && points + per <= room; start++){
                    FeatureTypeDef t = features.Types[s.List[start].Type];
                    if (t.Shape != (byte)FeatureShape.Vent) continue;
                    ref Feature f = ref s.List[start];
                    VentShapes.Heights(ref f);
                    if (t.AvoidIslands > 0 && NearIsland(features, s, count, f.Centre, t.AvoidIslands)){
                        f.Radius = -1;
                        dropped++;
                        continue;
                    }

                    batch[b++] = start;
                    for (int k = 0; k < per; k++) s.Points[points++] = VentShapes.ClearPoint(f.Centre, k);
                }

                if (b == 0) break;
                GraphPoints.Run(programs, code, program, seed, s.Points, points, slots, 2, s.Values, registers, scratchFloats, ref counters);
                for (int j = 0; j < b; j++)
                    if (!VentShapes.Clear(s.Values + 2 * j * per)){
                        s.List[batch[j]].Radius = -1;
                        dropped++;
                    }
            }

            return dropped > 0 ? Compact(s, count) : count;
        }

        /// <summary>
        ///     The dolines (§10.19), after the vent fields: each moves to the deepest place over a karst gallery near it
        ///     (<see cref="DolineShapes.Move" />), reads the gallery's level there and the ground at its probes, takes its fields and
        ///     stays where it fits (<see cref="DolineShapes.Fit" />) and the galleries run at that level
        ///     (<see cref="DolineShapes.SystemMin" />). It reads its own record alone, so every chunk drops the same ones. The new count.
        /// </summary>
        private static int Dolines<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in FeatureScratch s, int count, float* registers, float* scratchFloats, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int placement = terrain.Graph.PlacementProgram;
            int* slots = stackalloc int[3];
            slots[0] = terrain.GallerySlots.y;
            slots[1] = terrain.SurfaceUnfeaturedSlot;
            slots[2] = terrain.GallerySlots.x;
            bool bound = slots[0] >= 0 && slots[1] >= 0 && slots[2] >= 0 && s.ListCapacity > DolineShapes.Probes;
            int program = Writes(code, placement, slots[0]) && Writes(code, placement, slots[1]) && Writes(code, placement, slots[2]) ? placement : terrain.Graph.LatticeProgram;
            Caves.CaveCarver.SystemGate system = Caves.CaveCarver.SystemGate.Of(terrain.Graph, terrain.CaveSystemEntry, seed);
            float* ground = stackalloc float[DolineShapes.Probes];
            int dropped = 0;
            for (int i = 0; i < count; i++){
                if (features.Types[s.List[i].Type].Shape != (byte)FeatureShape.Doline) continue;
                ref Feature f = ref s.List[i];
                bool fits = bound;
                if (fits){
                    for (int k = 0; k < DolineShapes.Moves; k++) s.Points[k] = DolineShapes.Move(f, k);
                    GraphPoints.Run(programs, code, program, seed, s.Points, DolineShapes.Moves, slots, 3, s.Values, registers, scratchFloats, ref counters);
                    int best = 0;
                    for (int k = 1; k < DolineShapes.Moves; k++)
                        if (s.Values[3 * k + 2] < s.Values[3 * best + 2])
                            best = k;
                    f.Centre = s.Points[best];
                    f.BaseY = s.Values[3 * best + 1];
                    float level = s.Values[3 * best];
                    fits = s.Values[3 * best + 2] <= DolineShapes.GalleryMax &&
                           (system.On == 0 || system.System(new float3(f.Centre.x, level, f.Centre.y)) >= DolineShapes.SystemMin);
                    if (fits){
                        for (int k = 0; k < DolineShapes.Probes; k++) s.Points[k] = DolineShapes.Probe(f, k);
                        GraphPoints.Run(programs, code, program, seed, s.Points, DolineShapes.Probes, slots, 2, s.Values, registers, scratchFloats, ref counters);
                        for (int k = 0; k < DolineShapes.Probes; k++) ground[k] = s.Values[2 * k + 1];
                        fits = DolineShapes.Fit(ref f, level, ground);
                        f.Centre = DolineShapes.Middle(f);
                    }
                }

                if (fits) continue;
                f.Radius = -1;
                dropped++;
            }

            return dropped > 0 ? Compact(s, count) : count;
        }

        /// <summary>
        ///     The cave highlights (§10.19), after the dolines: each takes the height of its centre from its hash, its kind from the
        ///     province and the cave biomes there (<see cref="HighlightShapes.Kind" />), its sizes, and its place under the ground at its
        ///     probes (<see cref="HighlightShapes.Fit" />); it stays where its middle lies in a cave system
        ///     (<see cref="HighlightShapes.SystemMin" />), toward whose heart its tube runs. It reads its own record alone, so
        ///     every chunk drops the same ones. The new count.
        /// </summary>
        private static int Highlights<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in FeatureScratch s, int count, float* registers, float* scratchFloats, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int values = 7;
            int* slots = stackalloc int[values];
            slots[0] = terrain.PreliminarySurface;
            slots[1] = terrain.Geology.IsCreated ? terrain.Geology.ProvinceA : -1;
            slots[2] = terrain.Geology.IsCreated ? terrain.Geology.ProvinceB : -1;
            slots[3] = terrain.CaveBiomes.Volcanic;
            slots[4] = terrain.CaveBiomes.Ice;
            slots[5] = terrain.CaveBiomes.Mossy;
            slots[6] = terrain.CaveBiomes.Karst;
            int ground = terrain.SurfaceUnfeaturedSlot;
            Caves.CaveCarver.SystemGate system = Caves.CaveCarver.SystemGate.Of(terrain.Graph, terrain.CaveSystemEntry, seed);
            bool bound = ground >= 0 && system.On != 0 && terrain.CaveBiomes.IsCreated && terrain.Geology.IsCreated;
            int program = Writes(code, terrain.Graph.PlacementProgram, ground) ? terrain.Graph.PlacementProgram : terrain.Graph.LatticeProgram;
            // The probes have their own memory: a tool's list may be shorter than they are.
            int2* points = stackalloc int2[HighlightShapes.Probes];
            float* read = stackalloc float[math.max(values, HighlightShapes.Probes)];
            int dropped = 0;
            for (int i = 0; i < count; i++){
                if (features.Types[s.List[i].Type].Shape != (byte)FeatureShape.Highlight) continue;
                ref Feature f = ref s.List[i];
                float y = HighlightShapes.Centre(f);
                bool fits = bound && y > 0f && system.System(new float3(f.Centre.x, y, f.Centre.y)) >= HighlightShapes.SystemMin;
                if (fits){
                    points[0] = f.Centre;
                    GraphPoints.Run(programs, code, terrain.Graph.LatticeProgram, seed, points, 1, slots, values, read, registers, scratchFloats, ref counters);
                    bool oldSea = GeologyLayer.ProvinceOf(read[1], read[2]) == Province.OldSea;
                    float4 weights = Caves.CaveBiomes.Weights(new float4(read[3], read[4], read[5], read[6]), read[0], y);
                    HighlightShapes.Sizes(ref f, HighlightShapes.Kind(f.Hash, oldSea, weights, y), y, weights.z >= .5f);
                    // The tube runs up the system noise itself: the system field is flat in the middle of a system.
                    const float step = 12f;
                    float3 at = new(f.Centre.x, y, f.Centre.y), dx = new(step, 0f, 0f), dz = new(0f, 0f, step);
                    float2 up = new(system.Noise(at + dx) - system.Noise(at - dx), system.Noise(at + dz) - system.Noise(at - dz));
                    float length = math.sqrt(math.dot(up, up));
                    if (length > 1e-3f) f.Dir = up / length;
                    for (int k = 0; k < HighlightShapes.Probes; k++) points[k] = HighlightShapes.Probe(f, k);
                    GraphPoints.Run(programs, code, program, seed, points, HighlightShapes.Probes, &ground, 1, read, registers, scratchFloats, ref counters);
                    fits = HighlightShapes.Fit(ref f, read) &&
                           system.System(new float3(f.Centre.x, .5f * (f.Foot + f.Top), f.Centre.y)) >= HighlightShapes.SystemMin;
                }

                if (fits) continue;
                f.Radius = -1;
                dropped++;
            }

            return dropped > 0 ? Compact(s, count) : count;
        }

        /// <summary>Whether the centre of a listed island of a hot-spot chain lies closer than <paramref name="distance" /> to <paramref name="at" />.</summary>
        private static bool NearIsland(in FeatureConfig features, in FeatureScratch s, int count, int2 at, long distance){
            for (int i = 0; i < count; i++){
                Feature f = s.List[i];
                if (!IslandShapes.IsIsland(features.Types[f.Type].Shape)) continue;
                long dx = f.Centre.x - at.x, dz = f.Centre.y - at.y;
                if (dx * dx + dz * dz < distance * distance) return true;
            }

            return false;
        }

        /// <summary>
        ///     The colour springs, geysers and pools of every geothermal field in the list, a volcano's included, listed after
        ///     all else with their field only (AD-234): placed from the field's hash (<see cref="ColourSprings.Parts" />),
        ///     then their base heights and ground samples (<c>surface_unfeatured</c>, the unfeatured world) in batches. The new
        ///     count, −1 when the list is full.
        /// </summary>
        private static int GeothermalParts<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in FeatureScratch s,
            int count, int program, int slot, float* registers, float* scratchFloats, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int listed = count;
            Feature* parts = stackalloc Feature[ColourSprings.PartsMax];
            for (int i = 0; i < listed; i++){
                Feature f = s.List[i];
                if (features.Types[f.Type].Shape != (byte)FeatureShape.Geothermal || ColourSprings.IsPart(f) || f.ShapeRadius <= 0) continue;
                int n = ColourSprings.Parts(f, i, parts);
                if (count + n > s.ListCapacity) return -1;
                for (int k = 0; k < n; k++) s.List[count++] = parts[k];
            }

            if (count == listed) return count;
            int room = math.min(s.ListCapacity, ChunkCapacity);
            int* batch = stackalloc int[ChunkCapacity];
            int* first = stackalloc int[ChunkCapacity];
            for (int start = listed; start < count;){
                int m = 0, points = 0;
                for (; start < count && m < ChunkCapacity; start++){
                    Feature p = s.List[start];
                    int need = 1 + ColourSprings.SampleCount(p);
                    if (points + need > room) break;
                    first[m] = points;
                    s.Points[points++] = p.Centre;
                    for (int k = 0; k < need - 1; k++) s.Points[points++] = ColourSprings.SamplePoint(p, k);
                    batch[m++] = start;
                }

                GraphPoints.Run(programs, code, program, seed, s.Points, points, &slot, 1, s.Values, registers, scratchFloats, ref counters);
                for (int j = 0; j < m; j++) ColourSprings.Finish(ref s.List[batch[j]], s.Values[first[j]], s.Values + first[j] + 1);
            }

            OffCones(features, s, listed, count);
            OnPlain(programs, code, terrain, seed, s, listed, count, registers, scratchFloats, ref counters);
            ConeTerraces(features, s, listed, count);
            return count;
        }

        /// <summary>
        ///     Drops every part of the list's [<paramref name="from" />, <paramref name="to" />) whose reach meets the cone of
        ///     the dormant volcano its field lies at (<see cref="ColourSprings.OffCone" />, DEC-864): the parts are measured on
        ///     the unfeatured ground, which leaves the cone out. Their slots are left to the cascades
        ///     (<see cref="ColourSprings.ConeSlot" />, <see cref="ConeTerraces" />).
        /// </summary>
        private static void OffCones(in FeatureConfig features, in FeatureScratch s, int from, int to){
            for (int i = from; i < to; i++){
                Feature p = s.List[i];
                if (p.ShapeRadius <= 0) continue;
                Feature field = s.List[p.Parent];
                if (!field.IsMember) continue;
                Feature volcano = s.List[field.Parent];
                if (features.Types[volcano.Type].Shape != (byte)FeatureShape.Volcano || ColourSprings.OffCone(p, volcano)) continue;
                s.List[i].ShapeRadius = 0;
                s.List[i].Level = ColourSprings.ConeSlot;
            }
        }

        /// <summary>
        ///     The terrace sheets of the volcano fields (DEC-865): in a field whose parts the cone dropped
        ///     (<see cref="OffCones" />), one sheet (<see cref="ColourSprings.Sheet" />) takes the first freed slot. The sheet
        ///     only marks the field: its levels come from each column's own ground in the pass (P6e). The list keeps its length.
        /// </summary>
        private static void ConeTerraces(in FeatureConfig features, in FeatureScratch s, int listed, int count){
            for (int fi = 0; fi < listed; fi++){
                Feature field = s.List[fi];
                if (features.Types[field.Type].Shape != (byte)FeatureShape.Geothermal || ColourSprings.IsPart(field) || !field.IsMember || field.ShapeRadius <= 0)
                    continue;
                Feature volcano = s.List[field.Parent];
                if (features.Types[volcano.Type].Shape != (byte)FeatureShape.Volcano) continue;
                for (int i = listed; i < count; i++){
                    Feature old = s.List[i];
                    if (old.Parent != fi || !ColourSprings.IsPart(old) || old.ShapeRadius > 0 || old.Level != ColourSprings.ConeSlot) continue;
                    Feature t = ColourSprings.Sheet(field, volcano);
                    t.Type = old.Type;
                    t.Member = old.Member;
                    t.Parent = old.Parent;
                    s.List[i] = t;
                    break;
                }
            }
        }

        /// <summary>
        ///     Drops every part of the list's [<paramref name="from" />, <paramref name="to" />) whose plain points do not all
        ///     lie on its field's plain (<see cref="ColourSprings.OnPlain" />, DEC-864): the tree-line wobble read at them
        ///     with the column program, in batches. Without the wobble output nothing is dropped.
        /// </summary>
        private static void OnPlain<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureScratch s, int from,
            int to, float* registers, float* scratchFloats, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int column = terrain.WobbleColumn, program = terrain.Graph.ColumnProgram;
            if (column < 0 || program < 0) return;
            GraphProgram code0 = code.Programs[program];
            int register = -1;
            for (int o = 0; o < code0.OutputCount; o++)
                if (code.Slots[code0.OutputStart + o].Slot == column)
                    register = code.Slots[code0.OutputStart + o].Register;
            if (register < 0) return;
            const int lanes = GraphLimits.MaxLanes, per = ColourSprings.PlainPoints;
            for (int i = from; i < to; i++){
                if (!ColourSprings.PlainChecked(s.List[i])) continue;
                Feature p = s.List[i];
                for (int i0 = 0; i0 < per; i0 += lanes){
                    int n = math.min(lanes, per - i0), padded = (n + 3) & ~3;
                    for (int k = 0; k < padded; k++){
                        int2 c = ColourSprings.PlainPoint(p, i0 + math.min(k, n - 1));
                        registers[k] = c.x;
                        registers[lanes + k] = 0f;
                        registers[2 * lanes + k] = c.y;
                    }

                    programs.Run(program, code, registers, scratchFloats, n, seed, ref counters);
                    for (int k = 0; k < n; k++) s.Values[i0 + k] = registers[register * lanes + k];
                    counters.ColumnPoints += n;
                }

                if (!ColourSprings.OnPlain(p, s.List[p.Parent], s.Values)) s.List[i].ShapeRadius = 0;
            }
        }

        /// <summary>
        ///     Drops every feature of its own whose row avoids volcanoes (AD-225) and whose centre lies closer to a listed
        ///     volcano than the volcano's shape radius plus the row's distance; the list keeps its order. A volcano that close
        ///     is in the list of every chunk that lists the feature (the rows' check), so the drop is the same in every chunk.
        ///     The new count.
        /// </summary>
        private static int AvoidVolcanoes(in FeatureConfig features, in FeatureScratch s, int count){
            int kept = 0;
            for (int i = 0; i < count; i++){
                Feature f = s.List[i];
                FeatureTypeDef t = features.Types[f.Type];
                int avoid = t.AvoidVolcano;
                bool drop = false;
                // A volcano never avoids volcanoes (the validator refuses it): the drop must not depend on the volcanoes' order.
                if (avoid > 0 && !f.IsMember && t.Shape != (byte)FeatureShape.Volcano)
                    for (int j = 0; j < count && !drop; j++){
                        Feature v = s.List[j];
                        if (v.IsMember || features.Types[v.Type].Shape != (byte)FeatureShape.Volcano) continue;
                        long dx = f.Centre.x - v.Centre.x, dz = f.Centre.y - v.Centre.y, reach = v.ShapeRadius + avoid;
                        drop = dx * dx + dz * dz < reach * reach;
                    }

                if (!drop) s.List[kept++] = f;
            }

            return kept;
        }

        /// <summary>The index of the cumulative weights <paramref name="cdf" /> a hash roll falls in.</summary>
        private static byte Pick(float4 cdf, uint roll){
            float u = (roll & 0xFFFFFF) / 16777216f;
            return u < cdf.x ? (byte)0 : u < cdf.y ? (byte)1 : u < cdf.z ? (byte)2 : (byte)3;
        }

        /// <summary>A hashed unit direction: hashed points in the square until one lies in the ring ¼…1, normalised (no trigonometry).</summary>
        internal static float2 Direction(uint hash){
            for (int roll = 8; roll < 40; roll += 2){
                float2 v = new float2((Roll(hash, roll) & 0xFFFF) / 32768f - 1f, (Roll(hash, roll + 1) & 0xFFFF) / 32768f - 1f);
                float l2 = math.dot(v, v);
                if (l2 >= 0.0625f && l2 <= 1f) return v / math.sqrt(l2);
            }

            return new float2(1f, 0f);
        }

        private static bool Passes(in FeatureTypeDef t, in FeatureConfig features, in BiomeLayoutData layout, float* v, float* climate){
            if (t.Provinces != 0){
                if (math.isnan(v[0]) || math.isnan(v[1])) return false;
                int p = (int)GeologyLayer.ProvinceOf(v[0], v[1]);
                if (((t.Provinces >> p) & 1) == 0) return false;
            }

            if (!t.Biomes.IsEmpty){
                if (!layout.HasBoxes) return false;
                for (int p = 0; p < BiomeBox.Parameters; p++) climate[p] = math.isnan(v[2 + p]) ? 0f : v[2 + p];
                byte id = layout.Main.BiomeAt(climate);
                if (id == 255 || !t.Biomes.Contains(id)) return false;
            }

            for (int c = t.ConditionStart; c < t.ConditionStart + t.ConditionCount; c++){
                float x = v[FixedSlots + c];
                FeatureConditionDef d = features.Conditions[c];
                if (!(x >= d.Min && x <= d.Max)) return false;
            }

            return true;
        }

        /// <summary>
        ///     The chunk's list (§10.11) into <c>b.Features</c>, before P1: its node features fill the feature channels of
        ///     P1's programs (<see cref="FeatureField" />, AD-148) and the local fluid (<see cref="LocalFluid" />); the
        ///     strata bodies read it too. It sets <c>b.FeatureTypes</c> and <c>b.FeatureNodes</c>. The point programs' work is
        ///     not counted in the chunk's counters.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Run<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, in WorldGenConfig worldGen, int2 origin,
            ref DensityChunkBuffers b) where TPrograms : struct, IGraphPrograms{
            b.FeatureCount = 0;
            b.FeatureNodes = 0;
            b.Highlights = 0;
            if (worldGen.Features.Count == 0 || !worldGen.Features.IsBound) return;
            GraphWorkCounters counters = default;
            FeatureScratch s = new(){
                Cells = b.FeatureCells, CellCapacity = ChunkRawCells, List = b.Features, ListCapacity = ChunkCapacity, Points = b.FeaturePoints,
                Values = b.FeatureValues
            };
            int n = Build(programs, code, terrain, worldGen.Seed, worldGen.Features, worldGen.Layout, origin,
                origin + (DensityLayout.ChunkSize - 1), s, b.Registers, b.Scratch, ref counters);
            // The validator bounds every chunk's list by ChunkCapacity (FeatureRules.WorstChunkList), so this never fires;
            // if it did, the chunk would list nothing while its neighbours list their features.
            if (n < 0) UnityEngine.Debug.LogError("The chunk's feature list overflowed its capacity; the chunk lists no features.");
            b.FeatureCount = math.max(n, 0);
            b.FeatureTypes = (FeatureTypeDef*)worldGen.Features.Types.GetUnsafeReadOnlyPtr();
            b.FeatureNodes = FeatureField.AnyShape(b.Features, b.FeatureCount, b.FeatureTypes) ? 1 : 0;
            b.Highlights = 0;
            for (int i = 0; i < b.FeatureCount; i++)
                if (b.FeatureTypes[b.Features[i].Type].Shape == (byte)FeatureShape.Highlight)
                    b.Highlights++;
        }

        /// <summary>
        ///     Sets every condition's lattice slot from <paramref name="graph" />; the problems (an output the graph lacks
        ///     or that is not a 2D lattice output, a feature output; a doline or highlight row on a graph without the outputs it reads) or null. Call it where the graph is compiled, before
        ///     the config enters a job.
        /// </summary>
        public static string Bind(in FeatureConfig features, CompiledNoiseGraph graph){
            string problems = features.Conditions.IsCreated ? BindConditions(features.Conditions, graph, "feature", true) : null;
            for (int i = 0; i < features.Count; i++){
                string[] needs = (FeatureShape)features.Types[i].Shape switch{
                    FeatureShape.Doline => new[]{ GraphOutputs.KarstGallery, GraphOutputs.KarstGalleryLevel, GraphOutputs.SurfaceUnfeatured },
                    FeatureShape.Highlight => new[]{ GraphOutputs.SurfaceUnfeatured, GraphOutputs.PreliminarySurface, GraphOutputs.ProvinceA, GraphOutputs.ProvinceB, GraphOutputs.CaveVolcanic, GraphOutputs.CaveIce, GraphOutputs.CaveMossy, GraphOutputs.CaveKarst },
                    _ => Array.Empty<string>()
                };
                foreach (string name in needs){
                    if (graph.Output(name) is{ LatticeValue: >= 0 }) continue;
                    string missing = $"feature row \"{features.Types[i].Name}\" needs the graph's output \"{name}\"";
                    problems = problems == null ? missing : problems + "\n" + missing;
                }

                if (features.Types[i].Shape != (byte)FeatureShape.Highlight) continue;
                foreach (string name in new[]{ Density.DensityTerrainGraph.CaveSystemNoise, GraphOutputs.CavePatch }){
                    if (Density.DensityTerrainGraph.NoiseEntryOf(graph.Tables, name) >= 0) continue;
                    string noise = $"feature row \"{features.Types[i].Name}\" needs the graph's noise \"{name}\"";
                    problems = problems == null ? noise : problems + "\n" + noise;
                }
            }

            return problems;
        }

        /// <summary>
        ///     Sets the lattice slot of every row of <paramref name="conditions" /> (feature or strata conditions); the
        ///     problems, each starting with <paramref name="what" />, or null. <paramref name="unfeatured" />: the conditions must read the unfeatured world (the feature list's own).
        /// </summary>
        public static string BindConditions(NativeArray<FeatureConditionDef> conditions, CompiledNoiseGraph graph, string what, bool unfeatured = false){
            List<string> errors = new();
            for (int c = 0; c < conditions.Length; c++){
                FeatureConditionDef d = conditions[c];
                string name = d.Output.ToString();
                if (FeatureRules.IsFeatureOutput(name)){
                    errors.Add($"{what} condition \"{name}\" reads a feature output: it cannot depend on the feature list");
                    continue;
                }

                GraphOutputInfo o = graph.Output(name);
                if (o is not{ BoundOnly: false, Is3D: false, LatticeValue: >= 0 }){
                    errors.Add($"{what} condition \"{name}\" is not a 2D lattice output of the noise graph");
                    continue;
                }

                // A feature condition reads the unfeatured world (AD-188): an output that no feature channel reaches,
                // or a placement output, which the list reads only through the point programs, where the channels are
                // neutral (AD-202, AD-203). Strata conditions read the chunk's lattice per column, features included
                // (AD-199).
                if (unfeatured && o.DependsOnInput && !o.Placement){
                    errors.Add($"{what} condition \"{name}\" depends on the feature channels: it cannot depend on the feature list " +
                               "(read an output without them, such as continentalness_unlifted or surface_unfeatured)");
                    continue;
                }

                // A chunk does not compute the lattice copy of a per-column output.
                if (!unfeatured && !o.InChunkLattice){
                    errors.Add($"{what} condition \"{name}\" reads a per-column output: a chunk has it only per column, not on the lattice");
                    continue;
                }

                // Write only a changed slot: the live config is bound when it is built, and locate binds it again
                // while chunk jobs read it, so a write there would race them (and trip the job safety system).
                if (d.Slot == o.LatticeValue) continue;
                d.Slot = o.LatticeValue;
                conditions[c] = d;
            }

            return errors.Count > 0 ? string.Join("\n", errors) : null;
        }

        /// <summary>
        ///     The managed <c>BuildFeatureList(rect)</c> for the tools, the report and <c>locate</c>: the features for the
        ///     columns [<paramref name="lo" />, <paramref name="hi" />] in the interpreter (bit-equal to the generated code),
        ///     with the same rule as the chunk. Binds <paramref name="worldGen" />'s conditions to <paramref name="graph" />.
        /// </summary>
        public static Feature[] Find(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 lo, int2 hi, bool reverse = false, bool staged = true){
            FeatureConfig f = worldGen.Features;
            if (f.Count == 0) return Array.Empty<Feature>();
            if (!DensityTerrainGraph.TryCreate(graph, out DensityTerrainGraph terrain, out string error)) throw new ArgumentException(error);
            string bind = Bind(f, graph);
            if (bind != null) throw new InvalidOperationException(bind);

            long cells = 1, list = 0;
            for (int i = 0; i < f.Count; i++){
                FeatureTypeDef t = f.Types[i];
                CellRange(lo, hi, t.SearchMargin, t.CellSize, out int2 a, out int2 b);
                cells = math.max(cells, (long)(b.x - a.x + 1) * (b.y - a.y + 1));
                CellRange(lo, hi, t.ListMargin, t.CellSize, out a, out b);
                // A volcano lists its cinder cones and fields after it, a field its springs and geysers (AD-133, AD-234).
                long fields = (long)(b.x - a.x + 1) * (b.y - a.y + 1);
                if (t.Spacing > 0){
                    // A square with the spacing as its diagonal holds one at most: far fewer than cells on a row of small cells.
                    int side = math.max(1, (int)(t.Spacing * .7071f));
                    int2 squares = (hi - lo + 2 * t.ListMargin) / side + 1;
                    fields = math.min(fields, (long)squares.x * squares.y);
                }

                list += fields * FeatureRules.Listed(t.Shape);
            }

            if (cells > int.MaxValue / 64 || list > int.MaxValue / (64 * MaxSlots)) throw new ArgumentException("The rectangle is too large for the feature search.");
            // A conditions-first row reads its candidates in batches past the list's end.
            list += ConditionBatch;
            NativeArray<FeatureCell> cellArray = new((int)cells, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            NativeArray<Feature> features = new((int)list, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            NativeArray<int2> points = new((int)list, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            NativeArray<float> values = new((int)list * MaxSlots, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            NativeArray<int> result = new(1, Allocator.TempJob);
            try{
                new FeatureListJob{
                    Terrain = terrain, WorldGen = worldGen, Lo = lo, Hi = hi, Reverse = reverse, Staged = staged, Cells = cellArray, Features = features, Points = points,
                    Values = values, Count = result
                }.Run();
                if (result[0] < 0) throw new InvalidOperationException("The feature search ran out of memory.");
                Feature[] found = new Feature[result[0]];
                NativeArray<Feature>.Copy(features, found, found.Length);
                return found;
            }
            finally{
                cellArray.Dispose();
                features.Dispose();
                points.Dispose();
                values.Dispose();
                result.Dispose();
            }
        }

        /// <summary>
        ///     Whether <paramref name="f" /> is a feature of type <paramref name="type" /> that a search wants: its members
        ///     (cinder cones) when <paramref name="members" />, else the features themselves, of variant
        ///     <paramref name="variant" /> and activity <paramref name="activity" /> where those are 0 or more; members and
        ///     features alike when <paramref name="anyMember" /> (the islands of a hot-spot chain by age).
        /// </summary>
        public static bool Matches(in Feature f, int type, int variant, bool members, int activity = -1, bool anyMember = false){
            if (f.Type != type || (!anyMember && f.IsMember != members)) return false;
            return (variant < 0 || f.Variant == variant) && (activity < 0 || f.Activity == activity);
        }

        /// <summary>
        ///     Up to <paramref name="count" /> centres of feature type <paramref name="type" /> within
        ///     <paramref name="radius" />, nearest first, into <paramref name="into" />; the search square doubles until the
        ///     last of them is inside it. False when there is none.
        /// </summary>
        public static bool FindNearest(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int type, int2 from, int radius, int count,
            List<Feature> into, int variant = -1, bool members = false, int activity = -1, bool anyMember = false){
            if (type < 0 || type >= worldGen.Features.Count || count < 1) return false;
            int ownMargin = worldGen.Features.Types[type].ListMargin;
            List<(long d, Feature feature)> found = new();
            for (int r = math.min(2048, radius); ; r = math.min(r * 2, radius)){
                found.Clear();
                foreach (Feature x in Find(graph, worldGen, from - math.max(0, r - ownMargin), from + math.max(0, r - ownMargin))){
                    if (!Matches(x, type, variant, members, activity, anyMember)) continue;
                    long dx = x.Centre.x - from.x, dz = x.Centre.y - from.y;
                    found.Add((dx * dx + dz * dz, x));
                }

                found.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d)
                    : a.feature.Centre.y != b.feature.Centre.y ? a.feature.Centre.y.CompareTo(b.feature.Centre.y)
                    : a.feature.Centre.x.CompareTo(b.feature.Centre.x));
                // the first count are the nearest once the last of them lies within r (all nearer ones are in the square)
                if ((found.Count >= count && found[count - 1].d <= (long)r * r) || r >= radius){
                    for (int i = 0; i < found.Count && i < count; i++) into.Add(found[i].feature);
                    return found.Count > 0;
                }
            }
        }

        /// <summary>
        ///     The feature of type <paramref name="type" /> nearest to <paramref name="from" /> within <paramref name="radius" />
        ///     (Chebyshev rings that double from 2 km), for <c>locate</c>; false when none is found.
        /// </summary>
        public static bool FindNearest(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int type, int2 from, int radius, out Feature nearest,
            int variant = -1, bool members = false, int activity = -1, bool anyMember = false){
            nearest = default;
            if (type < 0 || type >= worldGen.Features.Count) return false;
            FeatureConfig f = worldGen.Features;
            int ownMargin = f.Types[type].ListMargin;
            for (int r = math.min(2048, radius); ; r = math.min(r * 2, radius)){
                long best = long.MaxValue;
                // The list holds centres up to ListMargin outside the rectangle; shrink it so only centres within r count.
                foreach (Feature x in Find(graph, worldGen, from - math.max(0, r - ownMargin), from + math.max(0, r - ownMargin))){
                    if (!Matches(x, type, variant, members, activity, anyMember)) continue;
                    long dx = x.Centre.x - from.x, dz = x.Centre.y - from.y, d = dx * dx + dz * dz;
                    if (d < best || (d == best && (x.Centre.y < nearest.Centre.y || (x.Centre.y == nearest.Centre.y && x.Centre.x < nearest.Centre.x)))){
                        best = d;
                        nearest = x;
                    }
                }

                // A centre within r of the start is the nearest one when it is no farther than r (all closer ones are in the square).
                if (best <= (long)r * r) return true;
                if (r >= radius) return best != long.MaxValue;
            }
        }
    }

    /// <summary><see cref="FeatureList.Build{TPrograms}" /> as a job in the interpreter, for <see cref="FeatureList.Find" />.</summary>
    [BurstCompile(FloatMode = FloatMode.Strict, CompileSynchronously = true)]
    internal unsafe struct FeatureListJob : IJob{
        [ReadOnly] public DensityTerrainGraph Terrain;
        [ReadOnly] public WorldGenConfig WorldGen;
        public int2 Lo, Hi;
        public bool Reverse, Staged;
        public NativeArray<FeatureCell> Cells;
        public NativeArray<Feature> Features;
        public NativeArray<int2> Points;
        public NativeArray<float> Values;
        public NativeArray<int> Count;

        public void Execute(){
            GraphWorkCounters counters = default;
            float* registers = (float*)UnsafeUtility.Malloc(GraphInterpreter.RegisterFloats * sizeof(float), 64, Allocator.Temp);
            float* scratch = (float*)UnsafeUtility.Malloc(GraphInterpreter.ScratchFloats * sizeof(float), 64, Allocator.Temp);
            GraphInterpreter.ClearRegisters(registers);
            FeatureScratch s = new(){
                Cells = (FeatureCell*)Cells.GetUnsafePtr(), CellCapacity = Cells.Length, List = (Feature*)Features.GetUnsafePtr(), ListCapacity = Features.Length,
                Points = (int2*)Points.GetUnsafePtr(), Values = (float*)Values.GetUnsafePtr()
            };
            Count[0] = FeatureList.Build(new InterpretedPrograms(), GraphCode.Of(Terrain.Graph), Terrain, WorldGen.Seed, WorldGen.Features, WorldGen.Layout, Lo,
                Hi, s, registers, scratch, ref counters, Reverse, Staged);
            UnsafeUtility.Free(registers, Allocator.Temp);
            UnsafeUtility.Free(scratch, Allocator.Temp);
        }
    }
}
