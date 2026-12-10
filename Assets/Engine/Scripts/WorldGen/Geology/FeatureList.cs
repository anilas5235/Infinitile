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

        /// <summary>G5: the largest distance in blocks from the candidate to a fault trace inside the fault region; 0: no fault condition.</summary>
        public float NearFault;

        /// <summary>How far outside a rectangle a feature's centre may lie and still be in its list: the largest radius + 31 (the padded lattice, <see cref="FeatureList.Padding" />).</summary>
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

    /// <summary>One placed feature: its type (index in <see cref="FeatureConfig.Types" />), lattice centre, radius and hash for later rolls.</summary>
    public struct Feature : IEquatable<Feature>{
        public int Type;
        public int2 Centre;
        public int Radius;
        public uint Hash;

        public bool Equals(Feature o){
            return Type == o.Type && Centre.Equals(o.Centre) && Radius == o.Radius && Hash == o.Hash;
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
                    NearFault = t.NearFault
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
    ///     <c>BuildFeatureList(rect)</c> (WorldGen v2 §10.11, AD-67, V6g G2): every feature whose centre lies within its
    ///     type's radius + 31 (<see cref="Padding" />) of a rectangle. One function for the chunk (P1g, <see cref="Run{TPrograms}" />), the report,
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
        /// <summary>The padded lattice's reach past the chunk (chunk ± 31, §2.2): a feature this far out still shapes the chunk's lattice.</summary>
        public const int Padding = DensityLayout.Padding - 1;

        /// <summary>Limits of the rows (checked by <see cref="FeatureRules" />).</summary>
        public const int MaxTypes = 32, MaxConditions = 16, MinCellSize = 16, MaxReach = 4096;

        /// <summary>
        ///     The values per candidate: province a and b, the five climate parameters, the fault field and region (G5), then
        ///     every condition's output.
        /// </summary>
        public const int FixedSlots = 9, MaxSlots = FixedSlots + MaxConditions;

        private const int SlotFaultField = 7, SlotFaultRegion = 8;

        /// <summary>A chunk's working memory: the candidate cells of one type, and the features of all types.</summary>
        public const int ChunkRawCells = 1024, ChunkCapacity = 128;

        /// <summary>The most cells a chunk-sized rectangle (32 columns) at any position overlaps on one axis, squared, for a margin and cell size.</summary>
        public static int ChunkCells(int margin, int cellSize){
            int axis = (DensityLayout.ChunkSize - 1 + 2 * margin) / cellSize + 2;
            return axis * axis;
        }

        internal static uint TypeSalt(int rowSalt){
            return Hash.Mix(HashSalts.FeatureCell + (uint)rowSalt * 0x9E3779B9u);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int FloorDiv(int a, int b){
            return a >= 0 ? a / b : -((-a + b - 1) / b);
        }

        private static uint Roll(uint hash, int roll){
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
        ///     scratch is too small. <paramref name="reverse" /> walks the cells backwards (tests: the order never matters).
        ///     The registers and scratch floats are the caller's, as for <see cref="GraphPoints.Run{TPrograms}" />.
        /// </summary>
        internal static int Build<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in BiomeLayoutData layout, int2 lo, int2 hi, in FeatureScratch s, float* registers, float* scratchFloats, ref GraphWorkCounters counters,
            bool reverse = false) where TPrograms : struct, IGraphPrograms{
            int count = 0;
            for (int type = 0; type < features.Count; type++){
                FeatureTypeDef t = features.Types[type];
                CellRange(lo, hi, t.SearchMargin, t.CellSize, out int2 first, out int2 last);
                int2 n = last - first + 1;
                if ((long)n.x * n.y > s.CellCapacity) return -1;
                for (int gz = 0; gz < n.y; gz++)
                for (int gx = 0; gx < n.x; gx++){
                    FeatureCell* c = s.Cells + gz * n.x + gx;
                    c->Raw = Candidate(t, seed, first.x + gx, first.y + gz, out c->Centre, out _, out c->Priority) ? 1 : 0;
                }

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
                    s.List[count++] = new Feature{ Type = type, Centre = c.Centre, Radius = Radius(t, hash), Hash = hash };
                }
            }

            if (count == 0) return 0;
            return Conditions(programs, code, terrain, seed, features, layout, s, count, registers, scratchFloats, ref counters);
        }

        /// <summary>Keeps the first <paramref name="count" /> list entries whose centre passes its type's conditions; returns how many.</summary>
        private static int Conditions<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, uint seed, in FeatureConfig features,
            in BiomeLayoutData layout, in FeatureScratch s, int count, float* registers, float* scratchFloats, ref GraphWorkCounters counters)
            where TPrograms : struct, IGraphPrograms{
            int slotCount = FixedSlots + features.Conditions.Length;
            int* slots = stackalloc int[MaxSlots];
            slots[0] = terrain.Geology.IsCreated ? terrain.Geology.ProvinceA : -1;
            slots[1] = terrain.Geology.IsCreated ? terrain.Geology.ProvinceB : -1;
            for (int p = 0; p < BiomeBox.Parameters; p++) slots[2 + p] = terrain.ClimateSlot(p);
            slots[SlotFaultField] = terrain.Geology.IsCreated ? terrain.Geology.FaultField : -1;
            slots[SlotFaultRegion] = terrain.Geology.IsCreated ? terrain.Geology.FaultRegion : -1;
            for (int c = 0; c < features.Conditions.Length; c++) slots[FixedSlots + c] = features.Conditions[c].Slot;
            for (int i = 0; i < count; i++) s.Points[i] = s.List[i].Centre;
            GraphPoints.Run(programs, code, terrain.Graph.LatticeProgram, seed, s.Points, count, slots, slotCount, s.Values, registers, scratchFloats,
                ref counters);

            float* climate = stackalloc float[BiomeBox.Parameters];
            // G5: the candidates that still need the near-fault test keep their fault field; its gradient comes from the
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

        /// <summary>The near-fault test (G5) of the entries in state 2: state 1 when the fault trace lies within the type's NearFault, else 0.</summary>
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
        ///     The chunk's list (P1g, §10.11) into <c>b.Features</c>, after P1 (its registers are free again). Nothing reads it
        ///     before V6g G4, so the voxels do not change. The point program's work is not counted in the chunk's counters.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Run<TPrograms>(TPrograms programs, in GraphCode code, in DensityTerrainGraph terrain, in WorldGenConfig worldGen, int2 origin,
            ref DensityChunkBuffers b) where TPrograms : struct, IGraphPrograms{
            b.FeatureCount = 0;
            if (worldGen.Features.Count == 0 || !worldGen.Features.IsBound) return;
            GraphWorkCounters counters = default;
            FeatureScratch s = new(){
                Cells = b.FeatureCells, CellCapacity = ChunkRawCells, List = b.Features, ListCapacity = ChunkCapacity, Points = b.FeaturePoints,
                Values = b.FeatureValues
            };
            int n = Build(programs, code, terrain, worldGen.Seed, worldGen.Features, worldGen.Layout, origin,
                origin + (DensityLayout.ChunkSize - 1), s, b.Registers, b.Scratch, ref counters);
            b.FeatureCount = math.max(n, 0);
        }

        /// <summary>
        ///     Sets every condition's lattice slot from <paramref name="graph" />; the problems (an output the graph lacks
        ///     or that is not a 2D lattice output, a feature output) or null. Call it where the graph is compiled, before
        ///     the config enters a job.
        /// </summary>
        public static string Bind(in FeatureConfig features, CompiledNoiseGraph graph){
            return features.Conditions.IsCreated ? BindConditions(features.Conditions, graph, "feature") : null;
        }

        /// <summary>
        ///     Sets the lattice slot of every row of <paramref name="conditions" /> (feature or strata conditions); the
        ///     problems, each starting with <paramref name="what" />, or null.
        /// </summary>
        public static string BindConditions(NativeArray<FeatureConditionDef> conditions, CompiledNoiseGraph graph, string what){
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
        public static Feature[] Find(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 lo, int2 hi, bool reverse = false){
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
                list += (long)(b.x - a.x + 1) * (b.y - a.y + 1);
            }

            if (cells > int.MaxValue / 64 || list > int.MaxValue / (64 * MaxSlots)) throw new ArgumentException("The rectangle is too large for the feature search.");
            list = math.max(1, list);
            NativeArray<FeatureCell> cellArray = new((int)cells, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            NativeArray<Feature> features = new((int)list, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            NativeArray<int2> points = new((int)list, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            NativeArray<float> values = new((int)list * MaxSlots, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            NativeArray<int> result = new(1, Allocator.TempJob);
            try{
                new FeatureListJob{
                    Terrain = terrain, WorldGen = worldGen, Lo = lo, Hi = hi, Reverse = reverse, Cells = cellArray, Features = features, Points = points,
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
        ///     Up to <paramref name="count" /> centres of feature type <paramref name="type" /> within
        ///     <paramref name="radius" />, nearest first, into <paramref name="into" />; the search square doubles until the
        ///     last of them is inside it. False when there is none.
        /// </summary>
        public static bool FindNearest(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int type, int2 from, int radius, int count,
            List<Feature> into){
            if (type < 0 || type >= worldGen.Features.Count || count < 1) return false;
            int ownMargin = worldGen.Features.Types[type].ListMargin;
            List<(long d, Feature feature)> found = new();
            for (int r = math.min(2048, radius); ; r = math.min(r * 2, radius)){
                found.Clear();
                foreach (Feature x in Find(graph, worldGen, from - math.max(0, r - ownMargin), from + math.max(0, r - ownMargin))){
                    if (x.Type != type) continue;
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
        public static bool FindNearest(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int type, int2 from, int radius, out Feature nearest){
            nearest = default;
            if (type < 0 || type >= worldGen.Features.Count) return false;
            FeatureConfig f = worldGen.Features;
            int ownMargin = f.Types[type].ListMargin;
            for (int r = math.min(2048, radius); ; r = math.min(r * 2, radius)){
                long best = long.MaxValue;
                // The list holds centres up to ListMargin outside the rectangle; shrink it so only centres within r count.
                foreach (Feature x in Find(graph, worldGen, from - math.max(0, r - ownMargin), from + math.max(0, r - ownMargin))){
                    if (x.Type != type) continue;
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
        public DensityTerrainGraph Terrain;
        public WorldGenConfig WorldGen;
        public int2 Lo, Hi;
        public bool Reverse;
        public NativeArray<FeatureCell> Cells;
        public NativeArray<Feature> Features;
        public NativeArray<int2> Points;
        public NativeArray<float> Values;
        public NativeArray<int> Count;

        public void Execute(){
            GraphWorkCounters counters = default;
            float* registers = (float*)UnsafeUtility.Malloc(GraphInterpreter.RegisterFloats * sizeof(float), 64, Allocator.Temp);
            float* scratch = (float*)UnsafeUtility.Malloc(GraphInterpreter.ScratchFloats * sizeof(float), 64, Allocator.Temp);
            UnsafeUtility.MemClear(registers, GraphInterpreter.RegisterFloats * sizeof(float));
            FeatureScratch s = new(){
                Cells = (FeatureCell*)Cells.GetUnsafePtr(), CellCapacity = Cells.Length, List = (Feature*)Features.GetUnsafePtr(), ListCapacity = Features.Length,
                Points = (int2*)Points.GetUnsafePtr(), Values = (float*)Values.GetUnsafePtr()
            };
            Count[0] = FeatureList.Build(new InterpretedPrograms(), GraphCode.Of(Terrain.Graph), Terrain, WorldGen.Seed, WorldGen.Features, WorldGen.Layout, Lo,
                Hi, s, registers, scratch, ref counters, Reverse);
            UnsafeUtility.Free(registers, Allocator.Temp);
            UnsafeUtility.Free(scratch, Allocator.Temp);
        }
    }
}
