using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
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
    ///     for their y range (§7.6). Both give the same block (W2-SRF tests compare them on every voxel). The rules see
    ///     the uncut terrain: carved voxels count as terrain, and the cut after the fill opens them (§10.16).
    /// </summary>
    public static unsafe class SurfacePass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Per-column scratch: the lazily computed column tests, values and outputs.</summary>
        private struct Column{
            public int X, Z, WorldX, WorldZ, Biome;
            public uint Seed;
            public float Temperature, Preliminary, DeltaDown;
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
            int waterLevel = math.clamp(worldGen.WaterLevel, 0, H);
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

                // Above the column's top solid voxel, its snow layer and the water only air: cleared at once (DEC-232)
                int airFrom = AirFrom(b, c, waterLevel);
                UnsafeUtility.MemClear(column + airFrom, (H - airFrom) * sizeof(ushort));

                if (!rules.HasRulesFor(biome)){
                    for (int y = 0; y < airFrom; y++) column[y] = solid[y] == 1 ? keep : Open(solid[y], y, waterLevel, water, lava);
                    counters.FallbackColumns++;
                    continue;
                }

                counters.Columns++;
                BiomeRules br = rules.Biomes[biome];
                Column col = new(){
                    X = x, Z = z, WorldX = origin.x + x, WorldZ = origin.y + z, Biome = biome, Seed = worldGen.Seed,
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
                        column[yy] = Open(0, yy, waterLevel, water, lava);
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

                if (b.CutCells[(z >> 2) * DensityLayout.CellColumns + (x >> 2)] != 0) Cut(rules, worldGen, br, ref col, ref b, solid, column, airFrom, waterLevel, water, lava, ref counters);

                // Ice (§8.2): the water surface of a column open to the sky, where it is cold enough.
                int surface = waterLevel - 1;
                if (rules.Ice != 0 && ice != 0 && surface >= 0 && b.Heightmap[c] < surface && worldGen.Layout.Defs[biome].neverSnows == 0){
                    float wobble = rules.IceWobble >= 0 ? Output(rules, ref col, ref b, rules.IceWobble) : 0f;
                    if (rules.ColdAt(surface, col.Temperature, wobble, rules.IceTemperature) ||
                        RiverIceCold(rules, ref col, ref b, surface) && NearDry(ref b, x, z, rules.RiverIceReach)){
                        column[surface] = ice;
                        counters.IceVoxels++;
                        // Snow on the ice, thicker the colder the column: half a layer, then a full one (H2).
                        ushort snow = IceSnow(rules, ref col, ref b, surface, wobble);
                        if (snow != 0 && waterLevel < H) column[waterLevel] = snow;
                    }
                }
            }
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
            ushort* column, int airFrom, int waterLevel, ushort water, ushort lava, ref SurfaceWorkCounters counters){
            int floor = -1;
            for (int y = airFrom - 1; y >= 0; y--){
                byte s = solid[y];
                if (s < 2){
                    if (s == 1 && floor < 0) floor = y;
                    continue;
                }

                column[y] = Open(s, y, waterLevel, water, lava);
                // Above the water level an open voxel holds air or the cover of the run top below it.
                if (y + 1 < H && y + 1 >= waterLevel && solid[y + 1] == 0) column[y + 1] = 0;
                counters.CutVoxels++;
            }

            if (floor < 0 || floor + 1 >= H) return;
            byte above = solid[floor + 1];
            if (above != 2 && above != CavePass.Flooded) return;
            if (Rise(ref b, col.X, col.Z) >= ExposedSteep) return;
            if (floor < (int)math.floor(col.Preliminary - (col.DeltaDown + math.max(0, br.RAbove)))) return;

            // The water on the floor: flooded voxels and open water up to the first air.
            int depth = 0;
            for (int y = floor + 1; y < H && (solid[y] == CavePass.Flooded || solid[y] == 0 && y < waterLevel); y++) depth++;
            int below = 0;
            while (below <= br.RBelow && floor - below - 1 >= 0 && solid[floor - below - 1] == 1) below++;
            Voxel v = new(){ Y = floor, RunTop = floor, DepthAbove = 0, DepthBelow = below, WaterDepth = depth, Sky = true };
            SurfaceAction a = rules.Actions[Walk(rules, worldGen, br.Root, ref col, ref b, v, waterLevel, ref counters)];
            if (a.Kind != RuleActionKind.Block) return;
            column[floor] = a.Block;
            if (a.Cover != 0 && column[floor + 1] == 0) column[floor + 1] = a.Cover;
            counters.ExposedFloors++;
        }

        /// <summary>
        ///     The block of a voxel that is not terrain (<see cref="DensityChunkBuffers.Solid" /> 0, 2, 3 or 4): open voxels
        ///     are water below the water level and air above, carved ones air or lava, flooded ones (the aquifer) water.
        /// </summary>
        public static ushort Open(byte solid, int y, int waterLevel, ushort water, ushort lava){
            return solid switch{
                0 => y < waterLevel ? water : (ushort)0,
                3 => lava,
                CavePass.Flooded => water,
                _ => 0
            };
        }

        /// <summary>
        ///     The snow layer on the sea ice of a column: the full layer where it is colder than the ice limit by
        ///     <see cref="SurfaceRules.IceSnowFull" />, else the half layer from <see cref="SurfaceRules.IceSnowHalf" /> on, else
        ///     none. The snow wobble moves both, so the snow does not follow the floe edges in rings.
        /// </summary>
        private static ushort IceSnow(in SurfaceRules rules, ref Column col, ref DensityChunkBuffers b, int surface, float iceWobble){
            if (rules.IceSnowHalfBlock == 0 && rules.IceSnowFullBlock == 0) return 0;
            float snowWobble = rules.SnowWobble >= 0 ? Output(rules, ref col, ref b, rules.SnowWobble) : 0f;
            return IceSnowLevel(rules, surface, col.Temperature, iceWobble + snowWobble) switch{
                2 => rules.IceSnowFullBlock,
                1 => rules.IceSnowHalfBlock,
                _ => (ushort)0
            };
        }

        /// <summary>The snow on the sea ice: 0 none, 1 the half layer, 2 the full layer (<paramref name="wobble" />: the ice plus the snow wobble).</summary>
        private static int IceSnowLevel(in SurfaceRules rules, int surface, float temperature, float wobble){
            if (rules.IceSnowFullBlock != 0 && rules.ColdAt(surface, temperature, wobble, rules.IceTemperature - rules.IceSnowFull)) return 2;
            if (rules.IceSnowHalfBlock != 0 && rules.ColdAt(surface, temperature, wobble, rules.IceTemperature - rules.IceSnowHalf)) return 1;
            return 0;
        }

        /// <summary>
        ///     The first layer of column <paramref name="c" /> from which on the fill writes only air: above the top
        ///     solid voxel (<see cref="DensityChunkBuffers.Heightmap" />), the snow layer on it, the water and the snow on its ice (DEC-232).
        /// </summary>
        internal static int AirFrom(in DensityChunkBuffers b, int c, int waterLevel){
            return math.min(H, math.max(b.Heightmap[c] + 2, waterLevel + 1));
        }

        /// <summary>
        ///     Frozen rivers (§8.3, DEC-207): a column in a river's band freezes where T is below the river limit, without
        ///     wobble. The band is the river output at the column or at a wet probe within the river ice reach (AD-48): the
        ///     valley water is wider than the valleys slice since H2, so its edges and its banks lie outside the slice.
        /// </summary>
        private static bool RiverIceCold(in SurfaceRules rules, ref Column col, ref DensityChunkBuffers b, int surface){
            return rules.RiverIce >= 0 && rules.ColdAt(surface, col.Temperature, 0f, rules.RiverIceTemperature) &&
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

        /// <summary>The voxels of one solid run: full graph near its top and bottom, the interior plan between.</summary>
        private static void Fill(in SurfaceRules rules, in WorldGenConfig worldGen, in BiomeRules br, ref Column col, ref DensityChunkBuffers b, Voxel v,
            int top, int bottom, ushort* column, ushort keep, int waterLevel, ref SurfaceWorkCounters counters){
            int fullTop = rules.FullEvaluation ? bottom : math.max(bottom, top - br.RAbove);
            int fullBottom = rules.FullEvaluation ? bottom - 1 : math.min(fullTop - 1, bottom + br.RBelow);
            for (int y = top; y >= fullTop; y--){
                SurfaceAction a = rules.Actions[Full(rules, worldGen, br.Root, ref col, ref b, v, y, top, bottom, waterLevel, ref counters)];
                column[y] = Emit(a, keep);
                // The top's cover (a snow layer) goes on the open voxel above it when that is air.
                if (y == top && a.Cover != 0 && top + 1 < H && column[top + 1] == 0) column[top + 1] = a.Cover;
            }

            for (int y = bottom; y <= fullBottom; y++)
                column[y] = Emit(rules.Actions[Full(rules, worldGen, br.Root, ref col, ref b, v, y, top, bottom, waterLevel, ref counters)], keep);

            int lo = fullBottom + 1, hi = fullTop - 1;
            if (lo > hi) return;
            counters.InteriorVoxels += hi - lo + 1;
            if (col.RangeCount < 0) PlanRanges(rules, br, ref col, ref b);
            v.DepthAbove = int.MaxValue / 2;
            v.DepthBelow = int.MaxValue / 2;
            for (int r = 0; r < col.RangeCount; r++){
                int from = math.max(lo, col.RangeLow[r]), until = math.min(hi, col.RangeLow[r + 1] - 1);
                if (from > until) continue;
                if (col.RangeAction[r] < 0){
                    v.Y = from;
                    col.RangeAction[r] = Walk(rules, worldGen, br.Interior, ref col, ref b, v, waterLevel, ref counters);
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
                    value = Rise(ref b, col.X, col.Z) >= d.A;
                    break;
                case ColumnFlagKind.NearWater:
                    value = NearWater(ref b, col.X, col.Z, (int)d.A);
                    break;
                case ColumnFlagKind.StepFoot:
                    value = StepUp(ref b, col.X, col.Z) >= d.A;
                    break;
                case ColumnFlagKind.FrozenRiver:
                    value = RiverIceCold(rules, ref col, ref b, DensityLayout.WetnessY(worldGen.WaterLevel));
                    break;
                case ColumnFlagKind.Noise: {
                    float o = d.Output >= 0 ? Output(rules, ref col, ref b, d.Output) : 0f;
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
                    value = (int)math.floor(d.A + o);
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
                    value = SandDepth(ref b, col.X, col.Z, col.WorldX, col.WorldZ, col.Biome, col.Seed, (int)d.A, (int)d.B, d.C, (int)d.D) - 1;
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
                ? b.ColumnValues[o.Column * DensityLayout.Columns + col.Z * N + col.X]
                : Lattice(b.Lattice, o.Lattice, col.X, col.Z);
            col.Outputs[i] = value;
            col.OutputKnown[i] = 1;
            return value;
        }

        /// <summary>
        ///     The climate of chunk column (x, z) as the rules see it, for tests and reports: T, the snow line (the lowest
        ///     y where the snow test holds, the chunk height for none), the tree line (y at and above it is above the tree
        ///     line), the heightmap's rise and whether the water surface (y <paramref name="waterLevel" /> − 1) is cold
        ///     enough to freeze, and the snow on that ice (<paramref name="iceSnow" />: 0 none, 1 half, 2 full layer).
        /// </summary>
        internal static void ColumnClimate(in SurfaceRules rules, ref DensityChunkBuffers b, int x, int z, int waterLevel, out float temperature,
            out int snowLine, out int treeLine, out int rise, out bool iceCold, out int iceSnow){
            int surface = DensityLayout.WetnessY(waterLevel);
            temperature = rules.TemperatureSlot >= 0 ? Lattice(b.Lattice, rules.TemperatureSlot, x, z) : 0f;
            float snow = WobbleAt(rules, ref b, rules.SnowWobble, x, z);
            float tree = WobbleAt(rules, ref b, rules.TreeLineWobble, x, z);
            float ice = WobbleAt(rules, ref b, rules.IceWobble, x, z);
            snowLine = rules.ColdThreshold(temperature, snow, rules.SnowTemperature);
            treeLine = rules.TreeLine(temperature, tree);
            rise = Rise(ref b, x, z);
            iceCold = rules.ColdAt(surface, temperature, ice, rules.IceTemperature) ||
                      rules.RiverIce >= 0 && rules.ColdAt(surface, temperature, 0f, rules.RiverIceTemperature) &&
                      (WobbleAt(rules, ref b, rules.RiverIce, x, z) >= rules.RiverIceMin || RiverNear(rules, ref b, x, z, rules.RiverIceReach)) &&
                      NearDry(ref b, x, z, rules.RiverIceReach);
            iceSnow = iceCold ? IceSnowLevel(rules, surface, temperature, ice + snow) : 0;
        }

        /// <summary>
        ///     The <c>frozen_river</c> flag of chunk column (x, z) as the bank rule sees it, for tests and reports: cold
        ///     enough for river ice at the wetness layer and in a frozen river's band (AD-48).
        /// </summary>
        internal static bool FrozenRiverAt(in SurfaceRules rules, ref DensityChunkBuffers b, int x, int z, int waterLevel){
            if (rules.RiverIce < 0) return false;
            float temperature = rules.TemperatureSlot >= 0 ? Lattice(b.Lattice, rules.TemperatureSlot, x, z) : 0f;
            return rules.ColdAt(DensityLayout.WetnessY(waterLevel), temperature, 0f, rules.RiverIceTemperature) &&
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
            short* h = b.Heightmap;
            int self = h[x * N + z];
            if (self < 0) return 0;
            return math.max(Across(h, x, z, RiseReach, 0), Across(h, x, z, 0, RiseReach));
        }

        /// <summary>
        ///     How much higher the highest direct neighbour column (x ± 1, z ± 1) lies, 0 when none is higher. Only columns
        ///     inside the chunk count, so a step across the chunk border is not seen (DEC-205). A column without terrain has 0.
        /// </summary>
        internal static int StepUp(ref DensityChunkBuffers b, int x, int z){
            short* h = b.Heightmap;
            int self = h[x * N + z];
            if (self < 0) return 0;
            int top = self;
            if (x > 0) top = math.max(top, h[(x - 1) * N + z]);
            if (x < N - 1) top = math.max(top, h[(x + 1) * N + z]);
            if (z > 0) top = math.max(top, h[x * N + z - 1]);
            if (z < N - 1) top = math.max(top, h[x * N + z + 1]);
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
            short* h = b.Heightmap;
            int c = x * N + z, self = h[c];
            if (self < 0 || max <= min) return min;
            int4 ids = b.BlendBiomes[c];
            float4 w = b.BlendWeights[c];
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

        private static bool Lower(short* h, int x, int z, int floor){
            if ((uint)x >= N || (uint)z >= N) return false;
            int t = h[x * N + z];
            return t >= 0 && t <= floor;
        }

        /// <summary>Half the footprint of <see cref="Rise" />, in columns.</summary>
        private const int RiseReach = 2;

        private static int Across(short* h, int x, int z, int dx, int dz){
            int x0 = math.max(0, x - dx), z0 = math.max(0, z - dz), x1 = math.min(N - 1, x + dx), z1 = math.min(N - 1, z + dz);
            int a = h[x0 * N + z0], c = h[x1 * N + z1];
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
