using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>Work of the surface pass (P5), summed over chunks.</summary>
    public struct SurfaceWorkCounters{
        /// <summary>Columns the rules ran on, and columns that kept the fallback fill (no rules for their biome).</summary>
        public long Columns, FallbackColumns;

        /// <summary>Solid voxels decided by the full graph, and by the interior plan.</summary>
        public long FullVoxels, InteriorVoxels;

        /// <summary>Decision nodes visited by the full graph and the interior plan.</summary>
        public long Nodes;

        /// <summary>Interior ranges decided (one graph walk each).</summary>
        public long InteriorRanges;

        /// <summary>Water surface voxels that froze.</summary>
        public long IceVoxels;

        /// <summary>Carved voxels the cut opened after the rules, and exposed floors that took the rules' floor block.</summary>
        public long CutVoxels, ExposedFloors;

        public void Add(in SurfaceWorkCounters o){
            Columns += o.Columns;
            FallbackColumns += o.FallbackColumns;
            FullVoxels += o.FullVoxels;
            InteriorVoxels += o.InteriorVoxels;
            Nodes += o.Nodes;
            InteriorRanges += o.InteriorRanges;
            IceVoxels += o.IceVoxels;
            CutVoxels += o.CutVoxels;
            ExposedFloors += o.ExposedFloors;
        }

        public override string ToString(){
            return $"surface: columns {Columns} (fallback {FallbackColumns}), voxels full {FullVoxels} / interior {InteriorVoxels}, nodes {Nodes}, " +
                   $"interior ranges {InteriorRanges}, ice {IceVoxels}, cut {CutVoxels}, exposed floors {ExposedFloors}";
        }
    }

    /// <summary>
    ///     P5 (WorldGen v2 §7, §8): the fluids, the ice and the surface rules of every column, from the terrain flags
    ///     and the surface-source biome (AD-25). Open voxels below the water level are water; the water surface
    ///     (y = water level − 1) of a column open to the sky freezes where T + ice wobble &lt; T_ice and the surface
    ///     biome does not refuse snow. Each solid run is walked from its top: voxels within the biome's stone depth
    ///     bounds of the run's top or bottom walk the full decision graph, the rest take the interior plan's action
    ///     for their y range (§7.6). Both give the same block (the surface-rule tests compare them on every voxel).
    ///     The rules see the uncut terrain: carved voxels count as terrain, and the cut after the fill opens them
    ///     (§10.16).
    /// </summary>
    public static unsafe class SurfacePass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>
        ///     The heights the rules read around a column: the top terrain voxel of chunk-relative column (x, z) at
        ///     <see cref="At" />, and the owning chunk's columns <see cref="X0" /> … <see cref="X1" />, <see cref="Z0" /> …
        ///     <see cref="Z1" />, outside which the rise, the step foot and the sand depth see nothing.
        /// </summary>
        internal struct HeightView{
            public short* Heights;
            public int Stride, Origin;
            public int X0, Z0, X1, Z1;

            public readonly int At(int x, int z){
                return Heights[(x - Origin) * Stride + z - Origin];
            }

            /// <summary>The chunk's own heightmap ([x · 32 + z]) clipped to the chunk.</summary>
            public static HeightView Chunk(short* heightmap){
                return new HeightView{ Heights = heightmap, Stride = N, Origin = 0, X0 = 0, Z0 = 0, X1 = N - 1, Z1 = N - 1 };
            }
        }

        /// <summary>
        ///     What the rules read of one column besides the lattice and the wet map: its chunk-relative position, its heights,
        ///     its per-column outputs (<paramref name="values" />[output · <paramref name="stride" /> + <paramref name="index" />]),
        ///     its blend and its surface-source biome.
        /// </summary>
        internal struct ColumnInputs{
            public int X, Z, Biome;
            public HeightView Heights;
            public float* Values;
            public int Stride, Index;
            public int4 BlendIds;
            public float4 BlendWeights;
        }

        /// <summary>Per-column scratch: the lazily computed column tests, values and outputs.</summary>
        private struct Column{
            public int X, Z, WorldX, WorldZ, Biome;
            public uint Seed;
            public float Temperature, Preliminary, DeltaDown;
            public HeightView Heights;
            public float* Values;
            public int ValueStride, ValueIndex;
            public int4 BlendIds;
            public float4 BlendWeights;
            public byte* FlagState; // 0 unknown, 1 false, 2 true
            public int* Ints;
            public byte* IntKnown;
            public float* Outputs;
            public byte* OutputKnown;
            public int* RangeAction; // per interior range: −1 unknown, else the action
            public int* RangeLow;
            public int RangeCount;
        }

        /// <summary>One voxel's run context for the leaf tests.</summary>
        private struct Voxel{
            public int Y, DepthAbove, DepthBelow, WaterDepth, RunTop;
            public bool Sky;
        }

        public static void Run(in SurfaceRules rules, in WorldGenConfig worldGen, int2 origin, ref DensityChunkBuffers b, NativeArray<ushort> voxels,
            ref SurfaceWorkCounters counters){
            ushort water = worldGen.WaterVoxel, ice = worldGen.IceVoxel, keep = worldGen.DensityStoneVoxel, lava = worldGen.Caves.LavaVoxel;
            int sea = math.clamp(worldGen.WaterLevel, 0, H);
            ushort* to = (ushort*)voxels.GetUnsafePtr();

            byte* flagState = stackalloc byte[SurfaceRules.MaxColumnFlags];
            int* ints = stackalloc int[SurfaceRules.MaxColumnInts];
            byte* intKnown = stackalloc byte[SurfaceRules.MaxColumnInts];
            float* outputs = stackalloc float[SurfaceRules.MaxOutputs];
            byte* outputKnown = stackalloc byte[SurfaceRules.MaxOutputs];
            int* rangeAction = stackalloc int[SurfaceRules.MaxInteriorThresholds + 1];
            int* rangeLow = stackalloc int[SurfaceRules.MaxInteriorThresholds + 2];

            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int c = x * N + z;
                byte* solid = b.Solid + c * H;
                ushort* column = to + c * H;
                int biome = b.Surface[c];
                // The column's water level: the sea's, or a local fluid's above it (§10.18), which may be lava.
                int waterLevel = LocalFluid.ColumnLevel(b, c, sea);
                bool localLava = LocalFluid.IsLava(b, x, z, sea);
                ushort fluid = localLava ? lava : water;

                // Above the column's top solid voxel, its snow layer and the water only air: cleared at once (DEC-232)
                int airFrom = AirFrom(b, c, sea);
                UnsafeUtility.MemClear(column + airFrom, (H - airFrom) * sizeof(ushort));

                if (!rules.HasRulesFor(biome)){
                    for (int y = 0; y < airFrom; y++) column[y] = solid[y] == 1 ? keep : Open(solid[y], y, waterLevel, water, lava, fluid);
                    counters.FallbackColumns++;
                    continue;
                }

                counters.Columns++;
                BiomeRules br = rules.Biomes[biome];
                Column col = new(){
                    X = x, Z = z, WorldX = origin.x + x, WorldZ = origin.y + z, Biome = biome, Seed = worldGen.Seed,
                    Heights = HeightView.Chunk(b.Heightmap), Values = b.ColumnValues, ValueStride = DensityLayout.Columns, ValueIndex = z * N + x,
                    BlendIds = b.BlendBiomes[c], BlendWeights = b.BlendWeights[c],
                    FlagState = flagState, Ints = ints, IntKnown = intKnown, Outputs = outputs, OutputKnown = outputKnown,
                    RangeAction = rangeAction, RangeLow = rangeLow, RangeCount = -1
                };
                UnsafeUtility.MemClear(flagState, SurfaceRules.MaxColumnFlags);
                UnsafeUtility.MemClear(intKnown, SurfaceRules.MaxColumnInts);
                UnsafeUtility.MemClear(outputKnown, SurfaceRules.MaxOutputs);
                col.Temperature = rules.TemperatureSlot >= 0 ? Lattice(b.Lattice, rules.TemperatureSlot, x, z) : 0f;
                col.Preliminary = Lattice(b.Lattice, rules.PreliminarySurfaceSlot, x, z);
                col.DeltaDown = Lattice(b.DeltaDown, 0, x, z);

                // Runs from the top on the uncut terrain: carved voxels (2, 3, 4) count as terrain, so the runs, their depths,
                // floors, sky and water depth are those of the ground before the caves; the cut follows the fill.
                // Open voxels are water below the water level, air above.
                int nextSolidAbove = H;
                bool sky = true;
                int yy = airFrom - 1;
                while (yy >= 0){
                    if (solid[yy] == 0){
                        column[yy] = Open(0, yy, waterLevel, water, lava, fluid);
                        yy--;
                        continue;
                    }

                    int top = yy;
                    while (yy >= 0 && solid[yy] != 0) yy--;
                    int bottom = yy + 1;
                    int waterDepth = math.max(0, math.min(waterLevel, nextSolidAbove) - (top + 1));
                    Voxel v = new(){ RunTop = top, Sky = sky, WaterDepth = waterDepth };
                    Fill(rules, worldGen, br, ref col, ref b, v, top, bottom, column, keep, waterLevel, ref counters);
                    sky = false;
                    nextSolidAbove = bottom;
                }

                if (b.CutCells[(z >> 2) * DensityLayout.CellColumns + (x >> 2)] != 0) Cut(rules, worldGen, br, ref col, ref b, solid, column, airFrom, waterLevel, water, lava, fluid, ref counters);

                // Ice (§8.3): the water surface of a column open to the sky, where it is cold enough; lava never freezes. The inlet of a
                // surf cave is such a column too.
                int surface = waterLevel - 1;
                if (rules.Ice != 0 && ice != 0 && !localLava && surface >= 0 && (b.Heightmap[c] < surface || SeaCavePass.Inlet(b, c, surface)) && worldGen.Layout.Defs[biome].neverSnows == 0){
                    float limit = IceLimit(rules, worldGen.Layout.Defs[biome], ref b, x, z, out float wobble);
                    wobble = rules.IceWobble >= 0 ? Output(rules, ref col, ref b, rules.IceWobble) * wobble : 0f;
                    if (rules.ColdAt(surface, col.Temperature, wobble, limit) ||
                        RiverIceCold(rules, ref col, ref b, surface) && NearDry(ref b, x, z, rules.RiverIceReach)){
                        column[surface] = ice;
                        counters.IceVoxels++;
                        // Snow on the ice, thicker the colder the column; none under the roof of a surf cave.
                        ushort snow = IceSnow(rules, ref col, ref b, surface, wobble, limit);
                        if (snow != 0 && waterLevel < H && b.Heightmap[c] < surface) column[waterLevel] = snow;
                    }
                }
            }
        }

        /// <summary>
        ///     The action the rules give the top terrain voxel <paramref name="top" /> of one column (the uncut terrain, open
        ///     to the sky), as <see cref="Run" /> walks it for the column's own chunk: <paramref name="runBelow" /> solid voxels
        ///     lie under it in its run (more than <see cref="SurfaceRules.MaxDepthBound" /> + 1 need not be counted). The flora
        ///     reads the block and its cover for the chunk's columns and for columns of the ring around it (§11.4); a
        ///     biome without rules gives <see cref="RuleActionKind.Keep" />.
        /// </summary>
        internal static SurfaceAction TopAction(in SurfaceRules rules, in WorldGenConfig worldGen, ref DensityChunkBuffers b, in ColumnInputs at, int2 origin,
            int top, int runBelow){
            if (!rules.HasRulesFor(at.Biome)) return new SurfaceAction{ Kind = RuleActionKind.Keep };
            byte* flagState = stackalloc byte[SurfaceRules.MaxColumnFlags];
            int* ints = stackalloc int[SurfaceRules.MaxColumnInts];
            byte* intKnown = stackalloc byte[SurfaceRules.MaxColumnInts];
            float* outputs = stackalloc float[SurfaceRules.MaxOutputs];
            byte* outputKnown = stackalloc byte[SurfaceRules.MaxOutputs];
            UnsafeUtility.MemClear(flagState, SurfaceRules.MaxColumnFlags);
            UnsafeUtility.MemClear(intKnown, SurfaceRules.MaxColumnInts);
            UnsafeUtility.MemClear(outputKnown, SurfaceRules.MaxOutputs);
            Column col = new(){
                X = at.X, Z = at.Z, WorldX = origin.x + at.X, WorldZ = origin.y + at.Z, Biome = at.Biome, Seed = worldGen.Seed,
                Heights = at.Heights, Values = at.Values, ValueStride = at.Stride, ValueIndex = at.Index, BlendIds = at.BlendIds, BlendWeights = at.BlendWeights,
                FlagState = flagState, Ints = ints, IntKnown = intKnown, Outputs = outputs, OutputKnown = outputKnown, RangeCount = -1
            };
            col.Temperature = rules.TemperatureSlot >= 0 ? Lattice(b.Lattice, rules.TemperatureSlot, at.X, at.Z) : 0f;
            col.Preliminary = Lattice(b.Lattice, rules.PreliminarySurfaceSlot, at.X, at.Z);
            col.DeltaDown = Lattice(b.DeltaDown, 0, at.X, at.Z);
            int sea = math.clamp(worldGen.WaterLevel, 0, H);
            int waterLevel = LocalFluid.Covers(at.X, at.Z) ? LocalFluid.Level(b, at.X, at.Z, sea) : sea;
            Voxel v = new(){
                Y = top, RunTop = top, DepthAbove = 0, DepthBelow = runBelow, WaterDepth = math.max(0, waterLevel - (top + 1)), Sky = true
            };
            SurfaceWorkCounters counters = default;
            return rules.Actions[Walk(rules, worldGen, Root(rules, rules.Biomes[at.Biome], b.FeatureNodes, v.Sky, v.WaterDepth), ref col, ref b, v, waterLevel, ref counters)];
        }

        /// <summary>
        ///     The tree line of a column as the rules' <c>tree_line</c> sees it (y at and above it lies above the line), from
        ///     the lattice T and the tree-line wobble of <paramref name="at" />.
        /// </summary>
        internal static int TreeLineAt(in SurfaceRules rules, ref DensityChunkBuffers b, in ColumnInputs at){
            float t = rules.TemperatureSlot >= 0 ? Lattice(b.Lattice, rules.TemperatureSlot, at.X, at.Z) : 0f;
            return rules.TreeLine(t, TreeLineWobbleAt(rules, ref b, at));
        }

        /// <summary>The tree-line wobble of chunk column (x, z) (0 without one), for tests and reports.</summary>
        internal static float TreeLineWobble(in SurfaceRules rules, ref DensityChunkBuffers b, int x, int z){
            return WobbleAt(rules, ref b, rules.TreeLineWobble, x, z);
        }

        /// <summary>The tree-line wobble of <paramref name="at" /> (0 without one), the value a rule's <c>y_above</c> with that wobble adds.</summary>
        internal static float TreeLineWobbleAt(in SurfaceRules rules, ref DensityChunkBuffers b, in ColumnInputs at){
            if (rules.TreeLineWobble < 0) return 0f;
            RuleOutput o = rules.Outputs[rules.TreeLineWobble];
            return o.Column >= 0 ? at.Values[o.Column * at.Stride + at.Index] : Lattice(b.Lattice, o.Lattice, at.X, at.Z);
        }

        /// <summary>A floor this steep (<see cref="Rise" />) keeps what the cut revealed: the rules' <c>steep(3)</c>.</summary>
        public const int ExposedSteep = 3;

        /// <summary>
        ///     The cut, after the rules filled the uncut column: carved voxels become air, lava or water (<see cref="Open" />),
        ///     and a cover the rules put on a carved top goes with it. Then the exposed floor: the column's top terrain voxel,
        ///     when carved air or water lies on it, open to the sky, not steep and in the surface band
        ///     (<c>above_preliminary_surface</c> with Δdown), takes what the rules give a floor there (one voxel): a dry
        ///     one the biome's top, one under water the underwater floor. Covered cave floors keep what the fill gave them.
        /// </summary>
        private static void Cut(in SurfaceRules rules, in WorldGenConfig worldGen, in BiomeRules br, ref Column col, ref DensityChunkBuffers b, byte* solid,
            ushort* column, int airFrom, int waterLevel, ushort water, ushort lava, ushort fluid, ref SurfaceWorkCounters counters){
            int floor = -1;
            for (int y = airFrom - 1; y >= 0; y--){
                byte s = solid[y];
                if (s < 2){
                    if (s == 1 && floor < 0) floor = y;
                    continue;
                }

                column[y] = Open(s, y, waterLevel, water, lava, fluid);
                // Above the water level an open voxel holds air or the cover of the run top below it.
                if (y + 1 < H && y + 1 >= waterLevel && solid[y + 1] == 0) column[y + 1] = 0;
                counters.CutVoxels++;
            }

            if (floor < 0 || floor + 1 >= H) return;
            byte above = solid[floor + 1];
            if (above != 2 && above != CavePass.Flooded) return;
            if (Rise(col.Heights, col.X, col.Z) >= ExposedSteep) return;
            if (floor < (int)math.floor(col.Preliminary - (col.DeltaDown + math.max(0, br.RAbove)))) return;

            // The water on the floor: flooded voxels and open water up to the first air.
            int depth = 0;
            for (int y = floor + 1; y < H && (solid[y] == CavePass.Flooded || solid[y] == 0 && y < waterLevel); y++) depth++;
            int below = 0;
            while (below <= br.RBelow && floor - below - 1 >= 0 && solid[floor - below - 1] == 1) below++;
            Voxel v = new(){ Y = floor, RunTop = floor, DepthAbove = 0, DepthBelow = below, WaterDepth = depth, Sky = true };
            SurfaceAction a = rules.Actions[Walk(rules, worldGen, Root(rules, br, b.FeatureNodes, v.Sky, v.WaterDepth), ref col, ref b, v, waterLevel, ref counters)];
            if (a.Kind != RuleActionKind.Block) return;
            column[floor] = a.Block;
            if (a.Cover != 0 && column[floor + 1] == 0) column[floor + 1] = CoverFor(rules, a, ref col, ref b, floor);
            counters.ExposedFloors++;
        }

        /// <summary>
        ///     The block of a voxel that is not terrain (<see cref="DensityChunkBuffers.Solid" /> 0, 2, 3 or 4): open voxels
        ///     are water below the water level and air above, carved ones air or lava, flooded ones (the aquifer) water.
        /// </summary>
        public static ushort Open(byte solid, int y, int waterLevel, ushort water, ushort lava){
            return Open(solid, y, waterLevel, water, lava, water);
        }

        /// <summary>
        ///     <see cref="Open(byte, int, int, ushort, ushort)" /> for a column whose water level holds
        ///     <paramref name="fluid" />: the sea's water, or a local fluid (§10.18) that may be lava. Flooded voxels stay water.
        /// </summary>
        public static ushort Open(byte solid, int y, int waterLevel, ushort water, ushort lava, ushort fluid){
            return solid switch{
                0 => y < waterLevel ? fluid : (ushort)0,
                3 => lava,
                CavePass.Flooded => water,
                _ => 0
            };
        }

        /// <summary>
        ///     The snow layer on the sea ice of a column: from <see cref="SurfaceRules.IceSnow" /> colder than the
        ///     ice limit on, one more layer every <see cref="SurfaceRules.SnowLayerStep" /> colder, so the colder ice carries
        ///     the thicker snow; none where it is warmer. The snow wobble moves it, so the snow does not follow the floe
        ///     edges in rings.
        /// </summary>
        private static ushort IceSnow(in SurfaceRules rules, ref Column col, ref DensityChunkBuffers b, int surface, float iceWobble, float limit){
            if (rules.IceSnowCover.Cover == 0) return 0;
            float snowWobble = rules.SnowWobble >= 0 ? Output(rules, ref col, ref b, rules.SnowWobble) : 0f;
            int layers = IceSnowLayers(rules, surface, col.Temperature, iceWobble + snowWobble, limit);
            return layers > 0 ? rules.IceSnowCover.CoverWith(layers) : (ushort)0;
        }

        /// <summary>
        ///     The snow layers on the sea ice before the cover's limit, 0 for none (<paramref name="wobble" />: the ice plus the
        ///     snow wobble; <paramref name="limit" />: the column's sea-ice temperature).
        /// </summary>
        private static int IceSnowLayers(in SurfaceRules rules, int surface, float temperature, float wobble, float limit){
            return rules.IceSnowCover.Cover != 0 ? rules.SnowLayers(surface, temperature, wobble, limit - rules.IceSnow) : 0;
        }

        /// <summary>
        ///     The cover of action <paramref name="a" /> on the top <paramref name="top" />: a layered one (a snow layer) as deep
        ///     as the column's snow there (<see cref="SurfaceRules.SnowLayers" /> with the snow wobble), shifted and capped by
        ///     the action; any other as it is.
        /// </summary>
        private static ushort CoverFor(in SurfaceRules rules, in SurfaceAction a, ref Column col, ref DensityChunkBuffers b, int top){
            if (a.CoverLayerCount <= 1) return a.Cover;
            float wobble = rules.SnowWobble >= 0 ? Output(rules, ref col, ref b, rules.SnowWobble) : 0f;
            return a.CoverWith(rules.SnowLayers(top, col.Temperature, wobble, rules.SnowTemperature));
        }

        /// <summary>
        ///     The temperature below which the water of chunk column (x, z) freezes and the factor on the ice wobble there: the
        ///     surface biome's own where it has one, else the sea's near the sea and the rules' limit inland, with a smooth
        ///     change along the continentalness between them (<see cref="SurfaceRules.SeaIce" />).
        /// </summary>
        internal static float IceLimit(in SurfaceRules rules, in Biome.BiomeDef def, ref DensityChunkBuffers b, int x, int z, out float wobble){
            wobble = def.SeaIceWobble;
            if (def.ownSeaIce != 0) return def.seaIceTemperature;
            if (rules.SeaIce == 0) return rules.IceTemperature;
            float inland = math.saturate(math.unlerp(rules.SeaIceCoast, rules.SeaIceInland, Lattice(b.Lattice, rules.ContinentalnessSlot, x, z)));
            wobble = math.lerp(rules.SeaIceWobble, 1f, inland);
            return math.lerp(rules.SeaIceTemperature, rules.IceTemperature, inland);
        }

        /// <summary>
        ///     The first layer of column <paramref name="c" /> from which on the fill writes only air: above the top
        ///     solid voxel (<see cref="DensityChunkBuffers.Heightmap" />), the snow layer on it, the water and the snow on its ice (DEC-232).
        ///     <paramref name="sea" /> is the sea's level; a local fluid's level above it counts (§10.18).
        /// </summary>
        internal static int AirFrom(in DensityChunkBuffers b, int c, int sea){
            return math.min(H, math.max(b.Heightmap[c] + 2, LocalFluid.ColumnLevel(b, c, sea) + 1));
        }

        /// <summary>
        ///     Frozen rivers (§8.3, DEC-207): a column in a river's band freezes where T plus the river ice wobble (DEC-780)
        ///     is below the river limit. The band is the river output at the column or at a wet probe within the river ice reach (AD-48): the
        ///     valley water is wider than the valleys slice, so its edges and its banks lie outside the slice.
        /// </summary>
        private static bool RiverIceCold(in SurfaceRules rules, ref Column col, ref DensityChunkBuffers b, int surface){
            float wobble = rules.RiverIceWobble >= 0 ? Output(rules, ref col, ref b, rules.RiverIceWobble) : 0f;
            return rules.RiverIce >= 0 && rules.ColdAt(surface, col.Temperature, wobble, rules.RiverIceTemperature) &&
                   (Output(rules, ref col, ref b, rules.RiverIce) >= rules.RiverIceMin || RiverNear(rules, ref b, col.X, col.Z, rules.RiverIceReach));
        }

        /// <summary>
        ///     A wet probe within <paramref name="r" /> blocks (the probes of <see cref="NearWater" />) whose river output,
        ///     read on the lattice, reaches the river ice minimum (AD-48).
        /// </summary>
        internal static bool RiverNear(in SurfaceRules rules, ref DensityChunkBuffers b, int x, int z, int r){
            int slot = rules.RiverIce >= 0 ? rules.Outputs[rules.RiverIce].Lattice : -1;
            if (slot < 0) return false;
            const int span = DensityLayout.BiomeSpan, pad = DensityLayout.BiomePadding, size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.BiomeLatticeOffset;
            float* l = b.Lattice + slot * size * size;
            int px = x + pad, pz = z + pad;
            int x0 = math.max(0, px - r), x1 = math.min(span - 1, px + r), z0 = math.max(0, pz - r), z1 = math.min(span - 1, pz + r);
            for (int qz = (z0 + 3) & ~3; qz <= z1; qz += 4)
            for (int qx = (x0 + 3) & ~3; qx <= x1; qx += 4){
                int dx = qx - px, dz = qz - pz;
                if (dx * dx + dz * dz > r * r || b.Wet[qz * span + qx] == 0) continue;
                if (l[((qz >> 2) + offset) * size + (qx >> 2) + offset] >= rules.RiverIceMin) return true;
            }

            return false;
        }

        /// <summary>
        ///     The full graph's root for a run: the plain root of its sky and water where the chunk has no feature's shape
        ///     (<paramref name="featureNodes" /> 0, AD-345), else the root with every test. All give the same action.
        /// </summary>
        internal static int Root(in SurfaceRules rules, in BiomeRules br, int featureNodes, bool sky, int waterDepth){
            if (featureNodes != 0 || rules.FullEvaluation) return br.Root;
            if (!sky) return br.PlainCovered;
            return waterDepth > 0 ? br.PlainWet : br.PlainDry;
        }

        /// <summary>The interior graph's root: the plain one where the chunk has no feature's shape.</summary>
        internal static int InteriorRoot(in BiomeRules br, int featureNodes){
            return featureNodes != 0 ? br.Interior : br.PlainInterior;
        }

        /// <summary>The voxels of one solid run: full graph near its top and bottom, the interior plan between.</summary>
        private static void Fill(in SurfaceRules rules, in WorldGenConfig worldGen, in BiomeRules br, ref Column col, ref DensityChunkBuffers b, Voxel v,
            int top, int bottom, ushort* column, ushort keep, int waterLevel, ref SurfaceWorkCounters counters){
            int fullTop = rules.FullEvaluation ? bottom : math.max(bottom, top - br.RAbove);
            int fullBottom = rules.FullEvaluation ? bottom - 1 : math.min(fullTop - 1, bottom + br.RBelow);
            int root = Root(rules, br, b.FeatureNodes, v.Sky, v.WaterDepth);
            for (int y = top; y >= fullTop; y--){
                SurfaceAction a = rules.Actions[Full(rules, worldGen, root, ref col, ref b, v, y, top, bottom, waterLevel, ref counters)];
                column[y] = Emit(a, keep);
                // The top's cover (a snow layer) goes on the open voxel above it when that is air.
                if (y == top && a.Cover != 0 && top + 1 < H && column[top + 1] == 0) column[top + 1] = CoverFor(rules, a, ref col, ref b, top);
            }

            for (int y = bottom; y <= fullBottom; y++)
                column[y] = Emit(rules.Actions[Full(rules, worldGen, root, ref col, ref b, v, y, top, bottom, waterLevel, ref counters)], keep);

            int lo = fullBottom + 1, hi = fullTop - 1;
            if (lo > hi) return;
            counters.InteriorVoxels += hi - lo + 1;
            if (col.RangeCount < 0) PlanRanges(rules, br, ref col, ref b);
            v.DepthAbove = int.MaxValue / 2;
            v.DepthBelow = int.MaxValue / 2;
            int interior = InteriorRoot(br, b.FeatureNodes);
            for (int r = 0; r < col.RangeCount; r++){
                int from = math.max(lo, col.RangeLow[r]), until = math.min(hi, col.RangeLow[r + 1] - 1);
                if (from > until) continue;
                if (col.RangeAction[r] < 0){
                    v.Y = from;
                    col.RangeAction[r] = Walk(rules, worldGen, interior, ref col, ref b, v, waterLevel, ref counters);
                    counters.InteriorRanges++;
                }

                ushort id = Emit(rules.Actions[col.RangeAction[r]], keep);
                for (int y = from; y <= until; y++) column[y] = id;
            }
        }

        /// <summary>The column's interior ranges: sorted y thresholds of the interior graph, actions decided lazily.</summary>
        private static void PlanRanges(in SurfaceRules rules, in BiomeRules br, ref Column col, ref DensityChunkBuffers b){
            int count = br.ThresholdCount;
            int* t = stackalloc int[SurfaceRules.MaxInteriorThresholds];
            for (int i = 0; i < count; i++){
                int value = Int(rules, ref col, ref b, rules.Thresholds[br.ThresholdStart + i]);
                int k = i - 1;
                while (k >= 0 && t[k] > value){
                    t[k + 1] = t[k];
                    k--;
                }

                t[k + 1] = value;
            }

            col.RangeLow[0] = int.MinValue / 2;
            for (int i = 0; i < count; i++) col.RangeLow[i + 1] = t[i];
            col.RangeLow[count + 1] = int.MaxValue / 2;
            col.RangeCount = count + 1;
            for (int i = 0; i <= count; i++) col.RangeAction[i] = -1;
        }

        /// <summary>The action of voxel <paramref name="y" /> of the run from the full graph.</summary>
        private static int Full(in SurfaceRules rules, in WorldGenConfig worldGen, int root, ref Column col, ref DensityChunkBuffers b, Voxel v, int y, int top,
            int bottom, int waterLevel, ref SurfaceWorkCounters counters){
            v.Y = y;
            v.DepthAbove = top - y;
            v.DepthBelow = y - bottom;
            counters.FullVoxels++;
            return Walk(rules, worldGen, root, ref col, ref b, v, waterLevel, ref counters);
        }

        private static ushort Emit(in SurfaceAction a, ushort keep){
            return a.Kind == RuleActionKind.Block ? a.Block : keep;
        }

        /// <summary>Walks the graph from <paramref name="node" /> to its action.</summary>
        private static int Walk(in SurfaceRules rules, in WorldGenConfig worldGen, int node, ref Column col, ref DensityChunkBuffers b, in Voxel v, int waterLevel,
            ref SurfaceWorkCounters counters){
            while (node >= 0){
                RuleNode d = rules.Nodes[node];
                counters.Nodes++;
                bool pass;
                switch (d.Kind){
                    case RuleNodeKind.Flag:
                        pass = Flag(rules, worldGen, ref col, ref b, d.A);
                        break;
                    case RuleNodeKind.YAtLeast:
                        pass = v.Y >= Int(rules, ref col, ref b, d.A);
                        break;
                    case RuleNodeKind.DepthAbove:
                        pass = v.DepthAbove <= Int(rules, ref col, ref b, d.A);
                        break;
                    case RuleNodeKind.DepthBelow:
                        pass = v.DepthBelow <= Int(rules, ref col, ref b, d.A);
                        break;
                    case RuleNodeKind.WaterDepth:
                        pass = v.WaterDepth >= d.A && v.WaterDepth <= d.B;
                        break;
                    case RuleNodeKind.SkyOpen:
                        pass = v.Sky;
                        break;
                    default: { // TopAboveWater
                        int above = v.RunTop - (waterLevel - 1);
                        pass = above >= d.A && above < Int(rules, ref col, ref b, d.B);
                        break;
                    }
                }

                node = pass ? d.OnTrue : d.OnFalse;
            }

            return -node - 1;
        }

        private static bool Flag(in SurfaceRules rules, in WorldGenConfig worldGen, ref Column col, ref DensityChunkBuffers b, int i){
            byte state = col.FlagState[i];
            if (state != 0) return state == 2;
            ColumnFlagDef d = rules.Flags[i];
            bool value;
            switch (d.Kind){
                case ColumnFlagKind.Steep:
                    value = Rise(col.Heights, col.X, col.Z) >= d.A;
                    break;
                case ColumnFlagKind.NearWater:
                    value = NearWater(ref b, col.X, col.Z, (int)d.A);
                    break;
                case ColumnFlagKind.WaterEdge:
                    value = AtWaterEdge(ref b, col.X, col.Z, (int)d.A);
                    break;
                case ColumnFlagKind.WideWater:
                    value = WideWater(ref b, col.X, col.Z, FloraPass.WideWaterReach, (int)d.A);
                    break;
                case ColumnFlagKind.Shore: {
                    float c = float.IsPositiveInfinity(d.C) ? 0f : Lattice(b.Lattice, rules.ContinentalnessSlot, col.X, col.Z);
                    value = c < d.C + ShoreEndWobble;
                    float distance = value ? ShoreDistance(b.WetRows, b.WetCells, col.X, col.Z) : ShoreReach;
                    value = distance < math.min(ShoreReach, d.B + d.D) && Shore(ref b, rules.PreliminarySurfaceSlot, worldGen.WaterLevel, col.X, col.Z, distance,
                        d.A, d.B, d.C, c, d.D, d.D != 0f ? ShoreNoise(new float2(col.WorldX, col.WorldZ), worldGen.Seed) : 0f);
                    break;
                }
                case ColumnFlagKind.StepFoot:
                    value = StepUp(col.Heights, col.X, col.Z) >= d.A;
                    break;
                case ColumnFlagKind.FrozenRiver:
                    value = RiverIceCold(rules, ref col, ref b, DensityLayout.WetnessY(worldGen.WaterLevel));
                    break;
                case ColumnFlagKind.Disk:
                    value = SurfaceDisks.Inside(col.WorldX, col.WorldZ, worldGen.Seed, (uint)d.Output, (int)d.A, (int)d.B, (int)d.C, d.D);
                    break;
                case ColumnFlagKind.Noise: {
                    float o = d.Output >= 0 ? Output(rules, ref col, ref b, d.Output) : 0f;
                    value = o >= d.A && o < d.B;
                    break;
                }
                case ColumnFlagKind.NoiseWobble: {
                    float o = d.Output >= 0 ? Output(rules, ref col, ref b, d.Output) : 0f;
                    int wobble = (int)d.D;
                    if (wobble >= 0) o += d.C * Output(rules, ref col, ref b, wobble);
                    value = o >= d.A && o < d.B;
                    break;
                }
                default: { // Density
                    int noise = math.clamp(d.Output, 0, 3);
                    float f = FloraPlacement.DensityFactor(col.WorldX, col.WorldZ, worldGen.Seed, noise, worldGen.FloraDensityWavelength[noise],
                        worldGen.FloraDensityContrast[noise]);
                    value = f >= d.A && f < d.B;
                    break;
                }
            }

            col.FlagState[i] = value ? (byte)2 : (byte)1;
            return value;
        }

        private static int Int(in SurfaceRules rules, ref Column col, ref DensityChunkBuffers b, int i){
            if (col.IntKnown[i] != 0) return col.Ints[i];
            ColumnIntDef d = rules.Ints[i];
            float o = d.Output >= 0 ? Output(rules, ref col, ref b, d.Output) : 0f;
            int value;
            switch (d.Kind){
                case ColumnIntKind.Const:
                    value = (int)d.A;
                    break;
                case ColumnIntKind.DepthNoise:
                    value = (int)d.A + (int)math.floor(o);
                    break;
                case ColumnIntKind.YAbove:
                    value = (int)math.floor(d.A + (d.B != 0f ? d.B : 1f) * o);
                    break;
                case ColumnIntKind.AbovePreliminary:
                    value = (int)math.floor(col.Preliminary - (d.B != 0f ? col.DeltaDown + d.A : d.A));
                    break;
                case ColumnIntKind.Cold:
                    value = rules.ColdThreshold(col.Temperature, o, d.A);
                    break;
                case ColumnIntKind.TreeLine:
                    value = rules.TreeLine(col.Temperature, o);
                    break;
                case ColumnIntKind.SandDepth:
                    value = SandDepth(col.Heights, col.BlendIds, col.BlendWeights, col.X, col.Z, col.WorldX, col.WorldZ, col.Biome, col.Seed, (int)d.A, (int)d.B, d.C,
                        (int)d.D) - 1;
                    break;
                default: // BeachBound
                    value = (int)math.round(d.A * o);
                    break;
            }

            col.Ints[i] = value;
            col.IntKnown[i] = 1;
            return value;
        }

        private static float Output(in SurfaceRules rules, ref Column col, ref DensityChunkBuffers b, int i){
            if (col.OutputKnown[i] != 0) return col.Outputs[i];
            RuleOutput o = rules.Outputs[i];
            float value = o.Column >= 0
                ? col.Values[o.Column * col.ValueStride + col.ValueIndex]
                : Lattice(b.Lattice, o.Lattice, col.X, col.Z);
            col.Outputs[i] = value;
            col.OutputKnown[i] = 1;
            return value;
        }

        /// <summary>
        ///     The climate of chunk column (x, z) as the rules see it, for tests and reports: T, the snow line (the lowest
        ///     y where the snow test holds, the chunk height for none), the tree line (y at and above it is above the tree
        ///     line), the heightmap's rise and whether the water surface (y <paramref name="waterLevel" /> − 1) is cold
        ///     enough to freeze below <paramref name="iceLimit" /> (<see cref="IceLimit" />, the ice wobble scaled by
        ///     <paramref name="iceWobble" />), the snow on that ice (<paramref name="iceSnow" />: its layers before the cover's
        ///     limit, 0 none) and the snow depth on the column's top terrain voxel (<paramref name="snowDepth" />:
        ///     <see cref="SurfaceRules.SnowLayers" /> before an action's add and limit, 0 where it is not cold or the column has no top).
        /// </summary>
        internal static void ColumnClimate(in SurfaceRules rules, ref DensityChunkBuffers b, int x, int z, int waterLevel, float iceLimit, float iceWobble,
            out float temperature, out int snowLine, out int treeLine, out int rise, out bool iceCold, out int iceSnow, out int snowDepth){
            int surface = DensityLayout.WetnessY(waterLevel);
            temperature = rules.TemperatureSlot >= 0 ? Lattice(b.Lattice, rules.TemperatureSlot, x, z) : 0f;
            float snow = WobbleAt(rules, ref b, rules.SnowWobble, x, z);
            float tree = WobbleAt(rules, ref b, rules.TreeLineWobble, x, z);
            float ice = WobbleAt(rules, ref b, rules.IceWobble, x, z) * iceWobble;
            snowLine = rules.ColdThreshold(temperature, snow, rules.SnowTemperature);
            treeLine = rules.TreeLine(temperature, tree);
            rise = Rise(ref b, x, z);
            iceCold = rules.ColdAt(surface, temperature, ice, iceLimit) ||
                      rules.RiverIce >= 0 && rules.ColdAt(surface, temperature, WobbleAt(rules, ref b, rules.RiverIceWobble, x, z), rules.RiverIceTemperature) &&
                      (WobbleAt(rules, ref b, rules.RiverIce, x, z) >= rules.RiverIceMin || RiverNear(rules, ref b, x, z, rules.RiverIceReach)) &&
                      NearDry(ref b, x, z, rules.RiverIceReach);
            iceSnow = iceCold ? IceSnowLayers(rules, surface, temperature, ice + snow, iceLimit) : 0;
            int top = b.Heightmap[x * DensityLayout.ChunkSize + z];
            snowDepth = top >= 0 ? rules.SnowLayers(top, temperature, snow, rules.SnowTemperature) : 0;
        }

        /// <summary>
        ///     The <c>frozen_river</c> flag of chunk column (x, z) as the bank rule sees it, for tests and reports: cold
        ///     enough for river ice at the wetness layer and in a frozen river's band (AD-48).
        /// </summary>
        internal static bool FrozenRiverAt(in SurfaceRules rules, ref DensityChunkBuffers b, int x, int z, int waterLevel){
            if (rules.RiverIce < 0) return false;
            float temperature = rules.TemperatureSlot >= 0 ? Lattice(b.Lattice, rules.TemperatureSlot, x, z) : 0f;
            return rules.ColdAt(DensityLayout.WetnessY(waterLevel), temperature, WobbleAt(rules, ref b, rules.RiverIceWobble, x, z), rules.RiverIceTemperature) &&
                   (WobbleAt(rules, ref b, rules.RiverIce, x, z) >= rules.RiverIceMin || RiverNear(rules, ref b, x, z, rules.RiverIceReach));
        }

        private static float WobbleAt(in SurfaceRules rules, ref DensityChunkBuffers b, int output, int x, int z){
            if (output < 0) return 0f;
            RuleOutput o = rules.Outputs[output];
            return o.Column >= 0 ? b.ColumnValues[o.Column * DensityLayout.Columns + z * N + x] : Lattice(b.Lattice, o.Lattice, x, z);
        }

        /// <summary>A lattice value at chunk column (x, z), bilinear from its cell's corners (<see cref="GraphInterpolation.Bilinear" />'s formula).</summary>
        internal static float Lattice(float* lattice, int slot, int x, int z){
            const int size = DensityLayout.LatticeSize;
            int px = x + DensityLayout.Padding, pz = z + DensityLayout.Padding;
            int i = px >> 2, j = pz >> 2;
            float tx = (px & 3) * 0.25f, tz = (pz & 3) * 0.25f;
            float* l = lattice + slot * size * size;
            float v00 = l[j * size + i], v10 = l[j * size + i + 1], v01 = l[(j + 1) * size + i], v11 = l[(j + 1) * size + i + 1];
            return GraphInterpolation.Lerp(GraphInterpolation.Lerp(v00, v10, tx), GraphInterpolation.Lerp(v01, v11, tx), tz);
        }

        /// <summary>
        ///     The heightmap's rise across the column, per two columns: the larger of |h(x + 2) − h(x − 2)| / 2 and
        ///     |h(z + 2) − h(z − 2)| / 2, rounded; at the chunk edge the footprint shrinks and the difference is scaled to two
        ///     columns. The four-column footprint lets neighbouring columns agree, so steep faces do not flip between rules from
        ///     column to column (DEC-181). A column without terrain is never steep.
        /// </summary>
        internal static int Rise(ref DensityChunkBuffers b, int x, int z){
            return Rise(HeightView.Chunk(b.Heightmap), x, z);
        }

        /// <summary><see cref="Rise(ref DensityChunkBuffers,int,int)" /> on any heights, with the footprint clipped to the view's owning chunk.</summary>
        internal static int Rise(in HeightView h, int x, int z){
            int self = h.At(x, z);
            if (self < 0) return 0;
            return math.max(Across(h, x, z, RiseReach, 0), Across(h, x, z, 0, RiseReach));
        }

        /// <summary>
        ///     How much higher the highest direct neighbour column (x ± 1, z ± 1) lies, 0 when none is higher. Only columns
        ///     inside the chunk count, so a step across the chunk border is not seen (DEC-205). A column without terrain has 0.
        /// </summary>
        internal static int StepUp(ref DensityChunkBuffers b, int x, int z){
            return StepUp(HeightView.Chunk(b.Heightmap), x, z);
        }

        /// <summary><see cref="StepUp(ref DensityChunkBuffers,int,int)" /> on any heights; only the view's owning chunk counts.</summary>
        internal static int StepUp(in HeightView h, int x, int z){
            int self = h.At(x, z);
            if (self < 0) return 0;
            int top = self;
            if (x > h.X0) top = math.max(top, h.At(x - 1, z));
            if (x < h.X1) top = math.max(top, h.At(x + 1, z));
            if (z > h.Z0) top = math.max(top, h.At(x, z - 1));
            if (z < h.Z1) top = math.max(top, h.At(x, z + 1));
            return top - self;
        }

        /// <summary>
        ///     The loose layer depth of chunk column (x, z) (DEC-368, <see cref="SandDepthCondition" />): <paramref name="min" />
        ///     … <paramref name="max" /> along a two-octave simplex noise of <paramref name="wavelength" /> blocks, scaled down to
        ///     <paramref name="min" /> as the weight of <paramref name="biome" /> in the column's blend falls from .85 to .5, and
        ///     at most <paramref name="min" /> − 1 + the distance (rings, inside the chunk) to the nearest column at least
        ///     <paramref name="drop" /> lower. A column without terrain has <paramref name="min" />.
        /// </summary>
        internal static int SandDepth(ref DensityChunkBuffers b, int x, int z, int worldX, int worldZ, int biome, uint seed, int min, int max, float wavelength, int drop){
            int c = x * N + z;
            return SandDepth(HeightView.Chunk(b.Heightmap), b.BlendBiomes[c], b.BlendWeights[c], x, z, worldX, worldZ, biome, seed, min, max, wavelength, drop);
        }

        /// <summary>
        ///     <see cref="SandDepth(ref DensityChunkBuffers,int,int,int,int,int,uint,int,int,float,int)" /> on any heights and
        ///     blend; the drop rings see only the view's owning chunk.
        /// </summary>
        internal static int SandDepth(in HeightView h, int4 ids, float4 w, int x, int z, int worldX, int worldZ, int biome, uint seed, int min, int max,
            float wavelength, int drop){
            int self = h.At(x, z);
            if (self < 0 || max <= min) return min;
            float weight = math.csum(math.select(float4.zero, w, ids == biome));
            uint2 salt = math.hash(new uint3(seed, 0x5A4DD3u, 368u)) * new uint2(1u, 0x9E3779B9u);
            float2 p = new float2(worldX, worldZ) / wavelength + (float2)(salt & 0xFFFFu) * (1f / 64f);
            float n = (noise.snoise(p) + .5f * noise.snoise(p * 2f + 17.3f)) / 1.5f;
            float t = math.saturate(.5f + .75f * n) * math.saturate((weight - .5f) / .35f);
            int depth = min + (int)math.round((max - min) * t);

            // The nearest drop: ring r around the column, out to the ring that could still cap the depth
            int floor = self - drop;
            for (int r = 1; r <= depth - min; r++){
                int x0 = x - r, x1 = x + r, z0 = z - r, z1 = z + r;
                for (int i = -r; i <= r; i++)
                    if (Lower(h, x0, z + i, floor) || Lower(h, x1, z + i, floor) || Lower(h, x + i, z0, floor) || Lower(h, x + i, z1, floor))
                        return min - 1 + r;
            }

            return depth;
        }

        private static bool Lower(in HeightView h, int x, int z, int floor){
            if (x < h.X0 || x > h.X1 || z < h.Z0 || z > h.Z1) return false;
            int t = h.At(x, z);
            return t >= 0 && t <= floor;
        }

        /// <summary>Half the footprint of <see cref="Rise" />, in columns.</summary>
        private const int RiseReach = 2;

        private static int Across(in HeightView h, int x, int z, int dx, int dz){
            int x0 = math.max(h.X0, x - dx), z0 = math.max(h.Z0, z - dz), x1 = math.min(h.X1, x + dx), z1 = math.min(h.Z1, z + dz);
            int a = h.At(x0, z0), c = h.At(x1, z1);
            if (a < 0 || c < 0) return 0;
            int span = (x1 - x0) + (z1 - z0);
            int rise = math.abs(c - a);
            return (rise * 4 + span) / (2 * span);
        }

        /// <summary>
        ///     A wet probe within <paramref name="r" /> blocks (Euclidean): probes are the columns at multiples of 4 of the
        ///     padded biome map, wet when terrain lies below the top water layer (P2's wet flag, v1's probes).
        /// </summary>
        internal static bool NearWater(ref DensityChunkBuffers b, int x, int z, int r){
            const int span = DensityLayout.BiomeSpan, pad = DensityLayout.BiomePadding;
            int px = x + pad, pz = z + pad;
            int x0 = math.max(0, px - r), x1 = math.min(span - 1, px + r), z0 = math.max(0, pz - r), z1 = math.min(span - 1, pz + r);
            for (int qz = (z0 + 3) & ~3; qz <= z1; qz += 4)
            for (int qx = (x0 + 3) & ~3; qx <= x1; qx += 4){
                int dx = qx - px, dz = qz - pz;
                if (dx * dx + dz * dz > r * r) continue;
                if (b.Wet[qz * span + qx] != 0) return true;
            }

            return false;
        }

        /// <summary>
        ///     At least <paramref name="count" /> wet probes within <paramref name="r" /> blocks (the probes of
        ///     <see cref="NearWater" />): how much of the surroundings is water, so a lake or a wide river differs from a narrow one.
        /// </summary>
        internal static bool WideWater(ref DensityChunkBuffers b, int x, int z, int r, int count){
            const int span = DensityLayout.BiomeSpan, pad = DensityLayout.BiomePadding;
            int px = x + pad, pz = z + pad;
            int x0 = math.max(0, px - r), x1 = math.min(span - 1, px + r), z0 = math.max(0, pz - r), z1 = math.min(span - 1, pz + r);
            for (int qz = (z0 + 3) & ~3; qz <= z1; qz += 4)
            for (int qx = (x0 + 3) & ~3; qx <= x1; qx += 4){
                int dx = qx - px, dz = qz - pz;
                if (dx * dx + dz * dz > r * r || b.Wet[qz * span + qx] == 0) continue;
                if (--count <= 0) return true;
            }

            return false;
        }

        /// <summary>
        ///     Whether chunk column (x, z), <paramref name="distance" /> (<see cref="ShoreDistance" />) from the water, lies in the
        ///     strip of beach sand along it (DEC-1224): the distance is below <see cref="ShoreWidth" />.
        /// </summary>
        private static bool Shore(ref DensityChunkBuffers b, int surfaceSlot, int waterLevel, int x, int z, float distance, float rim, float width, float inland,
            float continentalness, float by, float noise){
            if (distance >= ShoreWidth(2f, continentalness, rim, width, inland, by, noise)) return false;
            if (distance < ShoreWidth(0f, continentalness, rim, width, inland, by, noise)) return true;
            float low = ShoreLowGround(b.WetRows, b.WetCells, b.Lattice + surfaceSlot * DensityLayout.LatticeSize * DensityLayout.LatticeSize, waterLevel, x, z);
            return distance < ShoreWidth(low, continentalness, rim, width, inland, by, noise);
        }

        /// <summary>
        ///     The width of the strip of sand, as a <see cref="ShoreDistance" />: <paramref name="rim" /> in raised ground, up to
        ///     <paramref name="width" /> where the smooth ground reaches the water (<paramref name="low" />, full from 1), narrowing
        ///     to the rim over <see cref="ShoreFade" /> below continentalness <paramref name="inland" /> and 0 beyond it.
        ///     <paramref name="noise" /> (−1 to 1) times <paramref name="by" /> blocks makes a full beach narrower and wider and a
        ///     rim <see cref="ShoreRimWobble" /> of that. It moves the end of the band the other way, so neither edge runs straight and
        ///     no piece of sand beyond the end gets both. It also takes from the low ground, because between two waters that goes
        ///     from all to nothing within three blocks, along a line as straight as their shores.
        /// </summary>
        internal static float ShoreWidth(float low, float continentalness, float rim, float width, float inland, float by, float noise){
            float inside = inland - continentalness + ShoreEndWobble * noise;
            if (inside <= 0f) return 0f;
            float full = math.saturate(low - ShoreLowWobble * math.max(noise, 0f)) * math.saturate(inside / ShoreFade);
            return math.lerp(rim, width, full) - by * noise * math.lerp(ShoreRimWobble, 1f, full);
        }

        /// <summary>
        ///     How far the water is, in blocks, from the wet columns within <see cref="ShoreReach" />, read as cells of 2 × 2
        ///     columns: each weighs (1 − r² / 16²)² times its wet columns, and the sum is read as the distance from a long
        ///     straight shore with the same sum. Water at the reach weighs nothing, so the distance runs smoothly. A pond weighs
        ///     little and so seems further away than it is.
        /// </summary>
        internal static float ShoreDistance(ulong* wetRows, byte* wetCells, int x, int z){
            ShoreWindow(x, z, out int px, out int pz, out int2 rows, out ulong columns);
            int all = 0;
            for (int j = rows.x; j <= rows.y; j++)
            for (ulong wet = wetRows[j] & columns; wet != 0; wet &= wet - 1){
                int i = math.tzcnt(wet);
                all += ShoreWeight(i, j, px, pz) * wetCells[j * WetRowCount + i];
            }

            return all > 0 ? ShoreReach * (1f - math.sqrt(math.sqrt(all * (1f / StraightShore)))) : ShoreReach;
        }

        /// <summary>
        ///     How far the smooth ground reaches the water of <see cref="ShoreDistance" />, 0 to 2: the share of the weight where
        ///     preliminary_surface (<paramref name="surface" />, a padded lattice plane) comes down to the water (0 a block above
        ///     the water level, 1 at it), and half of the weight counts as 1.
        /// </summary>
        internal static float ShoreLowGround(ulong* wetRows, byte* wetCells, float* surface, int waterLevel, int x, int z){
            const int size = DensityLayout.LatticeSize;
            ShoreWindow(x, z, out int px, out int pz, out int2 rows, out ulong columns);
            float all = 0f, reached = 0f;
            for (int j = rows.x; j <= rows.y; j++)
            for (ulong wet = wetRows[j] & columns; wet != 0; wet &= wet - 1){
                // The middle of a cell lies an eighth or five eighths of the way between two lattice corners.
                int i = math.tzcnt(wet);
                float* corner = surface + (j >> 1) * size + (i >> 1);
                float fx = 0.125f + 0.5f * (i & 1), fz = 0.125f + 0.5f * (j & 1);
                float ground = math.lerp(math.lerp(corner[0], corner[1], fx), math.lerp(corner[size], corner[size + 1], fx), fz);
                float weight = ShoreWeight(i, j, px, pz) * wetCells[j * WetRowCount + i];
                all += weight;
                reached += weight * math.saturate(waterLevel + 1f - ground);
            }

            return all > 0f ? 2f * reached / all : 0f;
        }

        /// <summary>
        ///     The padded wet flags (<paramref name="wet" />) as cells of 2 × 2 columns: how many of the four are wet
        ///     (<paramref name="wetCells" />, [z][x]), and one row of bits per cell row that says which have any: a column that asks
        ///     for its <see cref="ShoreDistance" /> then visits only the wet ones near it.
        /// </summary>
        internal static void WetRows(byte* wet, ulong* wetRows, byte* wetCells){
            for (int j = 0; j < WetRowCount; j++){
                byte* row = wet + 2 * j * DensityLayout.BiomeSpan;
                byte* next = row + DensityLayout.BiomeSpan;
                ulong bits = 0;
                for (int i = 0; i < WetRowCount; i++){
                    int count = math.min(1, (int)row[2 * i]) + math.min(1, (int)row[2 * i + 1]) + math.min(1, (int)next[2 * i]) + math.min(1, (int)next[2 * i + 1]);
                    wetCells[j * WetRowCount + i] = (byte)count;
                    bits |= (count != 0 ? 1ul : 0ul) << i;
                }

                wetRows[j] = bits;
            }
        }

        /// <summary>The rows of <see cref="WetRows" />, and the cells of each.</summary>
        internal const int WetRowCount = DensityLayout.BiomeSpan / 2;

        /// <summary>
        ///     The padded place of chunk column (x, z), and the part of the <see cref="WetRows" /> within
        ///     <see cref="ShoreReach" /> of it: the rows from and to, and the bits of the cells.
        /// </summary>
        private static void ShoreWindow(int x, int z, out int px, out int pz, out int2 rows, out ulong columns){
            px = x + DensityLayout.BiomePadding;
            pz = z + DensityLayout.BiomePadding;
            int from = math.max(0, px - ShoreReach >> 1), to = math.min(WetRowCount - 1, px + ShoreReach >> 1);
            rows = new int2(math.max(0, pz - ShoreReach >> 1), math.min(WetRowCount - 1, pz + ShoreReach >> 1));
            columns = (1ul << to - from + 1) - 1 << from;
        }

        /// <summary>
        ///     (32² − (2r)²)² for the distance r from padded column (px, pz) to the middle of cell (i, j): a whole number, so a
        ///     sum does not depend on the order. All cells of the window together stay below 2³¹.
        /// </summary>
        private static int ShoreWeight(int i, int j, int px, int pz){
            int dx = 4 * i + 1 - 2 * px, dz = 4 * j + 1 - 2 * pz;
            int near = math.max(0, 4 * ShoreReach * ShoreReach - dx * dx - dz * dz);
            return near * near;
        }

        /// <summary>
        ///     The reach of <see cref="ShoreDistance" />, as far as <see cref="NearWater" /> looks: the padding holds it for
        ///     every column of the flora ring, so no chunk border shows.
        /// </summary>
        internal const int ShoreReach = 16;

        /// <summary>The weight at a long straight shore: half of π · 16² / 3 columns, times 32⁴.</summary>
        private const float StraightShore = math.PI * ShoreReach * ShoreReach / 6f * (16f * ShoreReach * ShoreReach * ShoreReach * ShoreReach);

        /// <summary>The continentalness over which a wide strip narrows to its rim, so a beach does not end in a straight cut.</summary>
        internal const float ShoreFade = 0.01f;

        /// <summary>How far the noise moves the end of the band, in continentalness.</summary>
        internal const float ShoreEndWobble = 0.012f;

        /// <summary>The part of the wobble a narrow rim gets.</summary>
        internal const float ShoreRimWobble = 0.25f;

        /// <summary>How much the noise takes from the low ground, which moves the line between a wide beach and a rim.</summary>
        internal const float ShoreLowWobble = 0.5f;

        /// <summary>
        ///     The noise that moves the edges of the sand, −1 to ½, about 11 blocks long. The fine octave stays small: at full
        ///     strength it cuts single blocks off the edge. The half that narrows the strip is bent flat, or its peaks would leave
        ///     holes in the sand.
        /// </summary>
        private static float ShoreNoise(float2 p, uint seed){
            float n = (SeededSimplex.Noise(p / 11f, seed, HashSalts.ShoreEdge) + 0.2f * SeededSimplex.Noise(p / 6f, seed, HashSalts.ShoreEdgeFine)) / 1.2f;
            return n > 0f ? n / (1f + n) : n;
        }

        /// <summary>
        ///     Whether a column of the other kind (wet for a dry column, dry for a wet one) lies within <paramref name="r" />
        ///     columns, diagonals of the first ring included. Reads every column of the padded wet flags, so a chunk border
        ///     does not show; <paramref name="r" /> stays below the padding.
        /// </summary>
        internal static bool AtWaterEdge(ref DensityChunkBuffers b, int x, int z, int r){
            const int span = DensityLayout.BiomeSpan, pad = DensityLayout.BiomePadding;
            int px = x + pad, pz = z + pad;
            byte self = b.Wet[pz * span + px];
            int x0 = math.max(0, px - r), x1 = math.min(span - 1, px + r), z0 = math.max(0, pz - r), z1 = math.min(span - 1, pz + r);
            for (int qz = z0; qz <= z1; qz++)
            for (int qx = x0; qx <= x1; qx++){
                int dx = qx - px, dz = qz - pz;
                if (dx * dx + dz * dz <= r * r + 1 && b.Wet[qz * span + qx] != self) return true;
            }

            return false;
        }

        /// <summary>
        ///     A dry probe within <paramref name="r" /> blocks (the probes of <see cref="NearWater" />): land nearby. River
        ///     ice needs it, so a frozen river's ice ends near the coast instead of running out over the open sea (AD-47).
        /// </summary>
        internal static bool NearDry(ref DensityChunkBuffers b, int x, int z, int r){
            const int span = DensityLayout.BiomeSpan, pad = DensityLayout.BiomePadding;
            int px = x + pad, pz = z + pad;
            int x0 = math.max(0, px - r), x1 = math.min(span - 1, px + r), z0 = math.max(0, pz - r), z1 = math.min(span - 1, pz + r);
            for (int qz = (z0 + 3) & ~3; qz <= z1; qz += 4)
            for (int qx = (x0 + 3) & ~3; qx <= x1; qx += 4){
                int dx = qx - px, dz = qz - pz;
                if (dx * dx + dz * dz > r * r) continue;
                if (b.Wet[qz * span + qx] == 0) return true;
            }

            return false;
        }
    }
}
