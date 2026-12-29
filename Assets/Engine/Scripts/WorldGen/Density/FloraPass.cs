using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>The flora pass's own counts (P8).</summary>
    public struct FloraWorkCounters{
        /// <summary>Chunk columns rolled, and ring columns that passed the multi-block pre-filter and were rolled.</summary>
        public long Columns, RingColumns;

        /// <summary>Ring cell columns whose terrain heights were computed, and the corners the ring's corner program computed.</summary>
        public long RingCells, RingCorners;

        /// <summary>Blocks the carved test evaluated with the cave program, and the marker corners it computed.</summary>
        public long CaveBlocks, CaveCorners;

        /// <summary>Ring voxels whose raw carve the carved test answered.</summary>
        public long CarveQueries;

        /// <summary>Multi-block anchors within reach of the chunk, of them stamped (ground not carved), and single-block plants placed.</summary>
        public long Anchors, MultiBlockPlants, Plants;

        /// <summary>Trunk columns whose roots reach a mossy cave.</summary>
        public long RootedTrunks;

        public void Add(in FloraWorkCounters o){
            Columns += o.Columns;
            RingColumns += o.RingColumns;
            RingCells += o.RingCells;
            RingCorners += o.RingCorners;
            CaveBlocks += o.CaveBlocks;
            CaveCorners += o.CaveCorners;
            CarveQueries += o.CarveQueries;
            Anchors += o.Anchors;
            MultiBlockPlants += o.MultiBlockPlants;
            Plants += o.Plants;
            RootedTrunks += o.RootedTrunks;
        }

        public override string ToString(){
            return $"flora: columns {Columns}, ring columns {RingColumns}, ring cells {RingCells} ({RingCorners} corners), " +
                   $"carve queries {CarveQueries} (cave blocks {CaveBlocks}, corners {CaveCorners}), anchors {Anchors}, " +
                   $"multi-block {MultiBlockPlants}, plants {Plants}, rooted trunks {RootedTrunks}";
        }
    }

    /// <summary>
    ///     P8, the flora (§11.4): v1's flora rules and shapes on the v2 terrain. Every chunk decides the multi-block
    ///     candidates of its columns and of the ring around it (chunk ± <c>FloraPadding</c>) the same way, from the
    ///     uncut terrain (<see cref="FloraRing" />), the blend and the surface rules' top block, so the anchors and the
    ///     plants that cross a chunk border are the same on both sides. Single-block plants stay in their column and read
    ///     the chunk's final voxels. Runs after the ponds and petrified logs, before the bottom layer.
    ///     <list type="number">
    ///         <item>
    ///             Roll: the flora biome (a pick from the column's blend), the species, the same-biome, ground-biome and
    ///             water-height conditions.
    ///         </item>
    ///         <item>
    ///             Ground: the plant ground class of the block the rules give the top voxel (<see cref="VoxelPlantGround" />)
    ///             fits the rule, a rule that stops at the tree line ends there, and the rule's position conditions hold
    ///             (AD-180: thinning under the tree line, a band under it, a temperature range, the foot belt, a bank).
    ///         </item>
    ///         <item>
    ///             Spacing and fit: anchor priority, a template's contact columns within one block of its anchor's top
    ///             (level sets: at it), the plant's top below <see cref="GenerationTop" />. Multi-block plants are template
    ///             plants and stacks; the density config has no parametric trees or hand-made structures.
    ///         </item>
    ///         <item>
    ///             Stamp in world order; a multi-block plant whose ground the carvers carved is left out (the raw carve,
    ///             before the rock skin and the seal), and so is one whose ground the chunk's own pond took
    ///             (<see cref="PondTakes" />). A solid flora voxel replaces water, ice and a snow layer; a standing
    ///             trunk reaches down at most <see cref="TrunkReachDown" /> voxels of air or water in its own columns; the
    ///             top leaves of a snowy column take one snow layer.
    ///         </item>
    ///     </list>
    /// </summary>
    internal static unsafe class FloraPass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>The highest voxel a multi-block plant may reach.</summary>
        public const int GenerationTop = 383;

        /// <summary>Voxels of air or water a standing trunk reaches down under its base in its own columns.</summary>
        public const int TrunkReachDown = 3;

        /// <summary>Columns around a column whose heights its rules read: the rise, the step foot and the sand depth's drop rings.</summary>
        private const int RuleReach = SurfaceRules.MaxDepthBound + 1;

        private const int MaxGridSide = N + 2 * DensityLayout.FloraRing;
        private const int MaxCovers = 32;

        /// <summary>
        ///     The foot belt (AD-181): a column lies in it where the highest preliminary surface within
        ///     <see cref="FootBeltCells" /> lattice cells (a disc, about 12 blocks) lies at least <see cref="FootBeltRise" />
        ///     blocks above the column's own, and its continentalness is at least <see cref="FootBeltMinContinentalness" />
        ///     (the massif footprint).
        /// </summary>
        internal const int FootBeltCells = 3;

        internal const float FootBeltRise = 10f, FootBeltMinContinentalness = -0.11f;

        /// <summary>
        ///     A bank column (<see cref="FloraRuleDef.CheckBank" />, AD-182): a wet probe lies within <see cref="BankReach" />
        ///     blocks (the probes of the rules' near_water) and the top voxel lies less than <see cref="BankHeight" /> blocks
        ///     above the water surface (y = water level − 1), inland of the coast band: the column's continentalness is at least
        ///     <see cref="BankMinContinentalness" /> (DEC-785). The reach is the one of the mud banks in the surface rules, the
        ///     edge the one of their coast band (DEC-774).
        /// </summary>
        internal const int BankReach = 6, BankHeight = 3;

        internal const float BankMinContinentalness = -0.11f;

        /// <summary>
        ///     Wide water (<see cref="FloraRuleDef.CheckWideWater" />, the surface rules' wide_water): at least this many wet
        ///     probes within the reach, about a strip of water 12 blocks wide. The flora ring (16) plus the reach stays inside
        ///     the biome padding (32).
        /// </summary>
        internal const int WideWaterProbes = 20, WideWaterReach = 16;

        /// <summary>
        ///     The tall form (<see cref="FloraRuleDef.TallVoxel" />): its share of the plants right at the water, and the share
        ///     of the plants in water that reach two blocks above the surface instead of one (DEC-1066, DEC-1067).
        /// </summary>
        internal const float TallShoreShare = 1f / 3f, TallerShare = 0.25f;

        private const int SoilBit = 1 << (int)VoxelPlantGround.Soil, SandBit = 1 << (int)VoxelPlantGround.Sand, RockBit = 1 << (int)VoxelPlantGround.Rock;

        /// <summary>Chunk columns ± the padding: the rule each passes (-1 none), its spacing radius, anchor code and top terrain voxel.</summary>
        private struct Grid{
            public int Pad, Side;
            public int* Rule;
            public byte* Radius, Anchor;
            public short* Top;

            public readonly int Index(int x, int z){
                return (x + Pad) * Side + z + Pad;
            }
        }

        /// <summary>What the ring and the carved test need besides the chunk buffers.</summary>
        private struct Context<TPrograms> where TPrograms : struct, IGraphPrograms{
            public TPrograms Programs;
            public DensityTerrainGraph Terrain;
            public GraphCode Code;
            public uint Seed;
            public int2 Origin;

            /// <summary>The sea's level, clamped to the world; a column's own level is <see cref="Level{TPrograms}" />.</summary>
            public int WaterLevel;

            /// <summary>The foot field (<see cref="FootField" />) in the layout of one lattice slot, or null when no rule needs it.</summary>
            public float* Foot;

            public Rolls Rolls;
        }

        /// <summary>
        ///     What the species rolls of the chunk's and the ring's columns share: the density factors, four columns along z at a time and
        ///     only where a roll asks, and per biome what its rules can reach whatever the noises are.
        /// </summary>
        internal struct Rolls{
            private const int Side = MaxGridSide, Noises = 4;

            /// <summary>[noise][x + ring][z + ring]: the factors where <see cref="_done" /> ([noise][x + ring][(z + ring) / 4]) says so.</summary>
            private float* _factors;

            private byte* _done;
            private Bounds* _bounds;
            private float _widest;

            public struct Bounds{
                /// <summary>
                ///     A roll at or above these values picks no multi-block rule, or no rule at all, away from the shore, whatever the noises; the
                ///     last one no multi-block rule at the shore either.
                /// </summary>
                public float MultiBlock, All, ShoreMultiBlock;

                /// <summary>The noises (bits) the rules read, without and with the shore rules.</summary>
                public byte Noises, ShoreNoises;

                /// <summary>The probabilities may sum to more than 1, without and with the shore rules.</summary>
                [MarshalAs(UnmanagedType.U1)] public bool MayExceed, ShoreMayExceed;

                [MarshalAs(UnmanagedType.U1)] public bool Known;
            }

            public static Rolls Allocate(in WorldGenConfig cfg){
                Rolls r = new(){
                    _factors = (float*)UnsafeUtility.Malloc(Noises * Side * Side * sizeof(float), 16, Allocator.Persistent),
                    _done = (byte*)UnsafeUtility.Malloc(Noises * Side * Side / 4, 16, Allocator.Persistent),
                    _bounds = (Bounds*)UnsafeUtility.Malloc(math.max(1, cfg.BiomeCount) * sizeof(Bounds), 16, Allocator.Persistent),
                    _widest = -1f
                };
                UnsafeUtility.MemClear(r._done, Noises * Side * Side / 4);
                UnsafeUtility.MemClear(r._bounds, math.max(1, cfg.BiomeCount) * sizeof(Bounds));
                return r;
            }

            public void Dispose(){
                UnsafeUtility.Free(_factors, Allocator.Persistent);
                UnsafeUtility.Free(_done, Allocator.Persistent);
                UnsafeUtility.Free(_bounds, Allocator.Persistent);
            }

            /// <summary>
            ///     The bounds of biome <paramref name="biome" />. A rule's interval ends at the scaled running sum of the column
            ///     probabilities, and a probability p with influence k is at most p · (1 + k) for a noise factor in 0 … 2. Rounded up, so a
            ///     bound never cuts a real interval. A biome without density noise has fixed intervals and gets none.
            /// </summary>
            public ref readonly Bounds Of(int biome, in WorldGenConfig cfg){
                ref Bounds bounds = ref _bounds[biome];
                if (bounds.Known) return ref bounds;
                ref readonly Biome.BiomeDef def = ref UnsafeUtility.ArrayElementAsRef<Biome.BiomeDef>(cfg.Biomes.GetUnsafeReadOnlyPtr(), biome);
                bounds.Known = true;
                bounds.MultiBlock = bounds.All = bounds.ShoreMultiBlock = float.PositiveInfinity;
                if (def.floraDensity == 0) return ref bounds;
                float sum = 0f, multi = 0f;
                int end = def.floraRuleStart + def.floraRuleCount, shore = end - def.floraShoreRules;
                for (int r = def.floraRuleStart; r <= end; r++){
                    if (r == shore){
                        bounds.MultiBlock = Up(multi);
                        bounds.All = Up(sum);
                        bounds.MayExceed = !(Up(sum) <= 1f);
                        bounds.Noises = bounds.ShoreNoises;
                    }

                    if (r == end) break;
                    FloraRuleDef d = cfg.FloraRules[r];
                    if (d.Influence > 0f) bounds.ShoreNoises |= (byte)(1 << d.DensityNoise);
                    sum += math.abs(d.Probability) * (1f + math.abs(d.Influence));
                    if (d.MultiBlock != 0) multi = sum;
                }

                bounds.ShoreMultiBlock = Up(multi);
                bounds.ShoreMayExceed = !(Up(sum) <= 1f);
                return ref bounds;
            }

            private static float Up(float bound){
                return bound * 1.001f + 1e-5f;
            }

            /// <summary>
            ///     The largest <see cref="Bounds.ShoreMultiBlock" /> of the biomes in the padded map, which every blend takes its biomes from: a roll at or above it
            ///     picks no multi-block rule in any of them.
            /// </summary>
            public float Widest(in WorldGenConfig cfg, in DensityChunkBuffers b){
                if (_widest >= 0f) return _widest;
                _widest = 0f;
                int last = -1;
                for (int i = 0; i < DensityLayout.BiomeSpan * DensityLayout.BiomeSpan; i++){
                    // Biomes lie in runs along x.
                    if (b.Hard[i] == last) continue;
                    last = b.Hard[i];
                    if (last < cfg.BiomeCount && cfg.Biomes[last].floraRuleCount != 0) _widest = math.max(_widest, Of(last, cfg).ShoreMultiBlock);
                }

                return _widest;
            }

            /// <summary>
            ///     The rule of biome <paramref name="biome" /> that roll <paramref name="u" /> of chunk-relative column (x, z) picks
            ///     (<see cref="FloraPlacement.PickRule" />), or −1.
            /// </summary>
            public int Pick(int2 origin, int x, int z, float u, int biome, in WorldGenConfig cfg, bool shore){
                ref readonly Biome.BiomeDef def = ref UnsafeUtility.ArrayElementAsRef<Biome.BiomeDef>(cfg.Biomes.GetUnsafeReadOnlyPtr(), biome);
                if (def.floraRuleCount == 0) return -1;
                if (def.floraDensity == 0) return FloraPlacement.PickRule(origin.x + x, origin.y + z, u, def, cfg, shore);
                ref readonly Bounds bounds = ref Of(biome, cfg);
                if (!shore && u >= bounds.All) return -1;
                return FloraPlacement.DenseRule(origin.x + x, origin.y + z, u, def, cfg, Factors(origin, x, z, shore ? bounds.ShoreNoises : bounds.Noises, cfg),
                    shore ? bounds.ShoreMayExceed : bounds.MayExceed, shore);
            }

            /// <summary>The factors of the noises <paramref name="noises" /> (bits) at column (x, z), 1 for the others.</summary>
            private readonly float4 Factors(int2 origin, int x, int z, int noises, in WorldGenConfig cfg){
                float4 factor = 1f;
                for (int left = noises; left != 0; left &= left - 1){
                    int noise = math.tzcnt(left), row = (noise * Side + x + DensityLayout.FloraRing) * Side, column = z + DensityLayout.FloraRing, four = column & ~3;
                    byte* done = _done + (row + column) / 4;
                    if (*done == 0){
                        *done = 1;
                        *(float4*)(_factors + row + four) = FloraPlacement.DensityFactor4(origin.x + x, origin.y + four - DensityLayout.FloraRing, cfg.Seed, noise,
                            cfg.FloraDensityWavelength[noise], cfg.FloraDensityContrast[noise]);
                    }

                    factor[noise] = _factors[row + column];
                }

                return factor;
            }
        }

        /// <summary>
        ///     The water level of chunk-relative column (x, z) (the chunk or its ring): the sea's, or a local fluid's above
        ///     it (§10.18).
        /// </summary>
        private static int Level<TPrograms>(in Context<TPrograms> ctx, in DensityChunkBuffers b, int x, int z) where TPrograms : struct, IGraphPrograms{
            return LocalFluid.Covers(x, z) ? LocalFluid.Level(b, x, z, ctx.WaterLevel) : ctx.WaterLevel;
        }

        /// <summary>
        ///     The level <see cref="Roll" /> reads for column (x, z): the configured sea level (not clamped, as before), or a
        ///     local fluid's above it; <see cref="int.MinValue" /> where the column holds local lava, where nothing grows.
        /// </summary>
        private static int RollLevel(in WorldGenConfig cfg, in DensityChunkBuffers b, int x, int z){
            if (b.LocalAny == 0 || !LocalFluid.Covers(x, z)) return cfg.WaterLevel;
            return LocalFluid.IsLava(b, x, z, cfg.WaterLevel) ? int.MinValue : LocalFluid.Level(b, x, z, cfg.WaterLevel);
        }

        /// <summary>A multi-block anchor in world order, with the ring voxels under it the carved test answers.</summary>
        private struct Plant{
            public int X, Z, Rule, BaseY, QueryStart, QueryCount;
            public TemplatePick Pick;
            public bool Carved, Template;
        }

        /// <returns>The layer from which on the pass wrote nothing (0 when it wrote nothing).</returns>
        public static int Run<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in WorldGenConfig cfg, int2 origin,
            NativeArray<ushort> voxels, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (!cfg.HasFlora || !cfg.Layout.HasBoxes || !cfg.SurfaceRules.HasRules || cfg.BiomeCount != cfg.Layout.Defs.Length) return 0;
            // The ring of biome maps and lattice values holds FloraRing columns; a wider padding has no exact ring.
            int pad = cfg.FloraPadding;
            if (pad > DensityLayout.FloraRing) return 0;

            Context<TPrograms> ctx = new(){
                Programs = programs, Terrain = terrain, Code = code, Seed = cfg.Seed, Origin = origin, WaterLevel = math.clamp(cfg.WaterLevel, 0, H), Rolls = Rolls.Allocate(cfg)
            };
            float* foot = stackalloc float[DensityLayout.LatticeSize * DensityLayout.LatticeSize];
            if (cfg.FloraFootBelt){
                FootField(terrain, ref b, foot);
                ctx.Foot = foot;
            }

            FloraRing ring = FloraRing.Allocate(Allocator.Persistent);
            ring.Reset(terrain, code, ref b);

            int side = N + 2 * pad;
            Grid grid = new(){ Pad = pad, Side = side };
            int* rule = stackalloc int[MaxGridSide * MaxGridSide];
            byte* radius = stackalloc byte[MaxGridSide * MaxGridSide];
            byte* anchor = stackalloc byte[MaxGridSide * MaxGridSide];
            short* top = stackalloc short[MaxGridSide * MaxGridSide];
            grid.Rule = rule;
            grid.Radius = radius;
            grid.Anchor = anchor;
            grid.Top = top;
            for (int i = 0; i < side * side; i++){
                rule[i] = -1;
                top[i] = -1;
            }

            UnsafeUtility.MemClear(radius, side * side);
            UnsafeUtility.MemClear(anchor, side * side);

            DecideChunk(ref ctx, cfg, ref grid, ref ring, ref b, ref counters);
            if (pad > 0){
                DecideRing(ref ctx, cfg, ref grid, ref ring, ref b, ref counters);
                Anchors(ref ctx, cfg, ref grid, ref ring, ref b, ref counters);
            }

            int airFrom = Stamp(ref ctx, cfg, ref grid, ref ring, voxels, ref b, ref counters);
            ring.Dispose();
            ctx.Rolls.Dispose();
            return airFrom;
        }

        /// <summary>Ring columns around the chunk, and voxels from each top down, that <see cref="Probe{TPrograms}" /> asks the carved test about.</summary>
        internal const int ProbeReach = 8, ProbeDepth = 9;

        /// <summary>Side of the <see cref="Probe{TPrograms}" /> grid outputs (the chunk ± <see cref="DensityLayout.FloraRing" />).</summary>
        internal const int ProbeGridSide = MaxGridSide;

        /// <summary>
        ///     For the tests: the decisions <see cref="Run{TPrograms}" /> makes, after it ran on <paramref name="b" />. The grid
        ///     outputs ([(x + 16) · 64 + z + 16]) take each column's rule (-1 none; ring columns only multi-block ones, or
        ///     <see cref="Undecided" />), anchor
        ///     code and top terrain voxel; the ring outputs ([(x + 28) · 88 + z + 28]) the ring's heights and solid run below
        ///     the top; <paramref name="ownRaw" /> ([column · 9 + k]) the raw carve of the chunk's voxels top − k, and
        ///     <paramref name="ringCarved" /> ([((x + 8) · 48 + z + 8) · 9 + k]) the carved test's answer for ring voxels top − k
        ///     (255 where the voxel is no terrain).
        /// </summary>
        internal static void Probe<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in WorldGenConfig cfg, int2 origin,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters, int* rule, byte* anchor, short* top, short* ringHeights, byte* ringRunBelow,
            byte* ownRaw, byte* ringCarved) where TPrograms : struct, IGraphPrograms{
            const int side = MaxGridSide, probeSide = N + 2 * ProbeReach;
            for (int i = 0; i < side * side; i++){
                rule[i] = -1;
                anchor[i] = 0;
                top[i] = -1;
            }

            Context<TPrograms> ctx = new(){
                Programs = programs, Terrain = terrain, Code = code, Seed = cfg.Seed, Origin = origin, WaterLevel = math.clamp(cfg.WaterLevel, 0, H), Rolls = Rolls.Allocate(cfg)
            };
            float* foot = stackalloc float[DensityLayout.LatticeSize * DensityLayout.LatticeSize];
            if (cfg.FloraFootBelt){
                FootField(terrain, ref b, foot);
                ctx.Foot = foot;
            }

            FloraRing ring = FloraRing.Allocate(Allocator.Persistent);
            ring.Reset(terrain, code, ref b);
            int pad = cfg.FloraPadding;
            if (cfg.HasFlora && cfg.Layout.HasBoxes && cfg.SurfaceRules.HasRules && cfg.BiomeCount == cfg.Layout.Defs.Length && pad <= DensityLayout.FloraRing){
                int gridSide = N + 2 * pad;
                Grid grid = new(){ Pad = pad, Side = gridSide };
                int* gr = stackalloc int[MaxGridSide * MaxGridSide];
                byte* gradius = stackalloc byte[MaxGridSide * MaxGridSide];
                byte* ganchor = stackalloc byte[MaxGridSide * MaxGridSide];
                short* gtop = stackalloc short[MaxGridSide * MaxGridSide];
                grid.Rule = gr;
                grid.Radius = gradius;
                grid.Anchor = ganchor;
                grid.Top = gtop;
                for (int i = 0; i < gridSide * gridSide; i++){
                    gr[i] = -1;
                    gtop[i] = -1;
                }

                UnsafeUtility.MemClear(gradius, gridSide * gridSide);
                UnsafeUtility.MemClear(ganchor, gridSide * gridSide);
                DecideChunk(ref ctx, cfg, ref grid, ref ring, ref b, ref counters);
                if (pad > 0){
                    DecideRing(ref ctx, cfg, ref grid, ref ring, ref b, ref counters);
                    Anchors(ref ctx, cfg, ref grid, ref ring, ref b, ref counters);
                }

                for (int x = -pad; x < N + pad; x++)
                for (int z = -pad; z < N + pad; z++){
                    int g = grid.Index(x, z), o = (x + DensityLayout.FloraRing) * side + z + DensityLayout.FloraRing;
                    rule[o] = grid.Rule[g];
                    anchor[o] = grid.Anchor[g];
                    top[o] = grid.Top[g];
                }
            }

            ring.Ensure(programs, terrain, code, cfg.Seed, origin, -FloraRing.Reach, -FloraRing.Reach, N + FloraRing.Reach - 1, N + FloraRing.Reach - 1, ref b,
                ref counters);
            UnsafeUtility.MemCpy(ringHeights, ring.Heights, FloraRing.Side * FloraRing.Side * sizeof(short));
            UnsafeUtility.MemCpy(ringRunBelow, ring.RunBelow, FloraRing.Side * FloraRing.Side);

            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int c = x * N + z, t = b.Heightmap[c];
                for (int k = 0; k < ProbeDepth; k++){
                    int y = t - k;
                    ownRaw[c * ProbeDepth + k] = t < 0 || y < 0 ? (byte)255 : b.RawCarved(x, y, z) ? (byte)1 : (byte)0;
                }
            }

            UnsafeUtility.MemSet(ringCarved, 255, probeSide * probeSide * ProbeDepth);
            UnsafeList<int3> queries = new(1024, Allocator.Persistent);
            UnsafeList<short> tops = new(1024, Allocator.Persistent);
            UnsafeList<int> slots = new(1024, Allocator.Persistent);
            for (int x = -ProbeReach; x < N + ProbeReach; x++)
            for (int z = -ProbeReach; z < N + ProbeReach; z++){
                if ((uint)x < N && (uint)z < N) continue;
                int t = ring.Heights[FloraRing.Index(x, z)];
                for (int k = 0; k < ProbeDepth; k++){
                    int y = t - k;
                    if (t < 0 || y < 0 || !ring.Solid(programs, terrain, code, cfg.Seed, origin, x, y, z, ref b, ref counters)) continue;
                    queries.Add(new int3(x, y, z));
                    tops.Add((short)t);
                    slots.Add(((x + ProbeReach) * probeSide + z + ProbeReach) * ProbeDepth + k);
                }
            }

            byte* carved = (byte*)UnsafeUtility.Malloc(math.max(1, queries.Length), 16, Allocator.Persistent);
            FloraCarve.Answer(programs, terrain, code, cfg.Caves, cfg.Seed, origin, ctx.WaterLevel, queries.Ptr, tops.Ptr, carved, queries.Length, ref b,
                ref counters);
            for (int i = 0; i < queries.Length; i++) ringCarved[slots[i]] = carved[i];

            // Some of them again in threes that lie apart, as the flora asks: the carvers may leave out what no question of a call needs.
            const int few = 3, step = 131;
            int3* q = stackalloc int3[few];
            short* t3 = stackalloc short[few];
            for (int i = 0; i + (few - 1) * 7 < queries.Length; i += step){
                for (int j = 0; j < few; j++){
                    q[j] = queries[i + 7 * j];
                    t3[j] = tops[i + 7 * j];
                }

                FloraCarve.Answer(programs, terrain, code, cfg.Caves, cfg.Seed, origin, ctx.WaterLevel, q, t3, carved, few, ref b, ref counters);
                for (int j = 0; j < few; j++) ringCarved[slots[i + 7 * j]] = carved[j];
            }

            UnsafeUtility.Free(carved, Allocator.Persistent);
            queries.Dispose();
            tops.Dispose();
            slots.Dispose();
            ring.Dispose();
            ctx.Rolls.Dispose();
        }

        /// <summary>
        ///     Steps 1 and 2 for the chunk's columns, on the ring's heights: the ground before the volcanoes' dress raised its
        ///     column fields, as the neighbours' rings know it. Single-block rules pass on the roll, multi-block ones also on the ground.
        ///     A group rule passes only where its plant fits (<see cref="Fit{TPrograms}" />), here and in the ring: its patch has
        ///     one winner, and a winner that does not fit would leave the patch empty.
        /// </summary>
        private static void DecideChunk<TPrograms>(ref Context<TPrograms> ctx, in WorldGenConfig cfg, ref Grid grid, ref FloraRing ring, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            SurfacePass.HeightView own = ring.View(0, 0);
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int c = x * N + z, g = grid.Index(x, z);
                int top = ring.Heights[FloraRing.Index(x, z)];
                grid.Top[g] = (short)top;
                int r = Roll(ref ctx.Rolls, ctx.Origin, b.Surface[c], b.BlendBiomes[c], b.BlendWeights[c], top, RollLevel(cfg, b, x, z), cfg, ref b, x, z);
                if (r >= 0 && b.FeatureNodes != 0)
                    r = FeaturesRule(ctx.Origin, cfg, ref b, x, z, r, SurfacePass.TreeLineWobble(cfg.SurfaceRules, ref b, x, z), b.Surface[c]);
                if (r >= 0 && (cfg.FloraRules[r].MultiBlock | cfg.FloraRules[r].PositionChecks) != 0){
                    SurfacePass.ColumnInputs at = new(){
                        X = x, Z = z, Biome = b.Surface[c], Heights = own, Values = b.ColumnValues,
                        Stride = DensityLayout.Columns, Index = z * N + x, BlendIds = b.BlendBiomes[c], BlendWeights = b.BlendWeights[c]
                    };
                    bool allows = cfg.FloraRules[r].MultiBlock != 0
                        ? LineAllows(cfg.FloraRules[r], at, top, ctx.Origin, ctx.Foot, cfg, ref b) &&
                          SoilAllows(r, at, top, ring.RunBelow[FloraRing.Index(x, z)], ctx.Origin, cfg, ref b)
                        : PositionAllows(cfg.FloraRules[r], at, top, ctx.Origin, ctx.Foot, cfg, ref b);
                    if (!allows) r = -1;
                }

                grid.Rule[g] = r;
                if (r >= 0 && cfg.FloraRules[r].GroupCell > 0 && Fit(ref ctx, cfg, grid, ref ring, x, z, ref b, ref counters) == 0) grid.Rule[g] = -1;
            }

            counters.Flora.Columns += DensityLayout.Columns;
        }

        /// <summary>
        ///     Steps 1 and 2 for the ring columns, as the chunk that owns each column decides it: its column outputs, its
        ///     blend, its heights and rules clipped to the owning chunk. Every column within reach of the chunk is decided;
        ///     a column further out matters only to the spacing test of a candidate within reach that it outranks
        ///     (<see cref="IsAnchor" />), so only those are decided, and the others keep <see cref="Undecided" />.
        /// </summary>
        private static void DecideRing<TPrograms>(ref Context<TPrograms> ctx, in WorldGenConfig cfg, ref Grid grid, ref FloraRing ring, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int pad = grid.Pad, near = math.min(cfg.FloraReach, pad);
            int capacity = grid.Side * grid.Side - DensityLayout.Columns;
            int2* columns = (int2*)UnsafeUtility.Malloc(capacity * sizeof(int2), 16, Allocator.Persistent);
            int4* ids = (int4*)UnsafeUtility.Malloc(capacity * sizeof(int4), 16, Allocator.Persistent);
            float4* weights = (float4*)UnsafeUtility.Malloc(capacity * sizeof(float4), 16, Allocator.Persistent);
            bool distanceBlend = cfg.MaterialMethod == BlendMethod.DistanceBlend;

            // Within reach: every column.
            int count = 0;
            for (int x = -pad; x < N + pad; x++)
            for (int z = -pad; z < N + pad; z++){
                if ((uint)x < N && (uint)z < N) continue;
                if (x < -near || x >= N + near || z < -near || z >= N + near){
                    grid.Rule[grid.Index(x, z)] = Undecided;
                    continue;
                }

                if (MayBeCandidate(ref ctx.Rolls, ctx.Origin, cfg, ref b, x, z, distanceBlend, out ids[count], out weights[count])) columns[count++] = new int2(x, z);
            }

            DecideColumns(ref ctx, cfg, ref grid, ref ring, columns, ids, weights, count, ref b, ref counters);

            // Further out: the columns that outrank a candidate within reach whose spacing disc holds them.
            count = 0;
            int s = cfg.FloraSpacingMax;
            for (int x = -near; x < N + near; x++)
            for (int z = -near; z < N + near; z++){
                if (!FloraPlacement.IsMultiBlock(grid.Rule[grid.Index(x, z)], cfg)) continue;
                int2 self = ctx.Origin + new int2(x, z);
                uint priority = FloraPlacement.Priority(self.x, self.y, cfg);
                for (int dx = -s; dx <= s; dx++)
                for (int dz = -s; dz <= s; dz++){
                    int nx = x + dx, nz = z + dz;
                    if (nx < -pad || nx >= N + pad || nz < -pad || nz >= N + pad || !FloraPlacement.InSpacingDisc(dx, dz, s)) continue;
                    int n = grid.Index(nx, nz);
                    if (grid.Rule[n] != Undecided) continue;
                    int2 other = self + new int2(dx, dz);
                    if (!FloraPlacement.Outranks(other, FloraPlacement.Priority(other.x, other.y, cfg), self, priority)) continue;
                    grid.Rule[n] = -1;
                    if (MayBeCandidate(ref ctx.Rolls, ctx.Origin, cfg, ref b, nx, nz, distanceBlend, out ids[count], out weights[count])) columns[count++] = new int2(nx, nz);
                }
            }

            DecideColumns(ref ctx, cfg, ref grid, ref ring, columns, ids, weights, count, ref b, ref counters);
            UnsafeUtility.Free(columns, Allocator.Persistent);
            UnsafeUtility.Free(ids, Allocator.Persistent);
            UnsafeUtility.Free(weights, Allocator.Persistent);
        }

        /// <summary>The rule of a ring column whose decision no anchor needs (<see cref="DecideRing{TPrograms}" />).</summary>
        internal const int Undecided = -2;

        /// <summary>Steps 1 and 2 for <paramref name="count" /> ring columns that passed the pre-filter, with their blends.</summary>
        private static void DecideColumns<TPrograms>(ref Context<TPrograms> ctx, in WorldGenConfig cfg, ref Grid grid, ref FloraRing ring, int2* columns, int4* ids,
            float4* weights, int count, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (count == 0) return;
            counters.Flora.RingColumns += count;
            int outputs = math.max(1, ctx.Terrain.Graph.ColumnOutputCount);
            float* values = (float*)UnsafeUtility.Malloc(outputs * count * sizeof(float), 16, Allocator.Persistent);
            FloraRing.ColumnValues(ctx.Programs, ctx.Terrain, ctx.Code, ctx.Seed, ctx.Origin, columns, count, values, ref b, ref counters);
            int border = ctx.Terrain.BorderColumn;
            for (int i = 0; i < count; i++){
                int x = columns[i].x, z = columns[i].y;
                int g = grid.Index(x, z);
                byte surface = BiomePasses.SurfaceOf(ids[i], weights[i], border >= 0 ? values[border * count + i] : .5f);
                int top = HeightAt(ref ctx, ref ring, x, z, ref b, ref counters);
                grid.Top[g] = (short)top;
                int r = Roll(ref ctx.Rolls, ctx.Origin, surface, ids[i], weights[i], top, RollLevel(cfg, b, x, z), cfg, ref b, x, z);
                if (r < 0 || cfg.FloraRules[r].MultiBlock == 0) continue;
                if (b.FeatureNodes != 0 && (r = FeaturesRule(ctx.Origin, cfg, ref b, x, z, r,
                        SurfacePass.TreeLineWobbleAt(cfg.SurfaceRules, ref b, new SurfacePass.ColumnInputs{ X = x, Z = z, Values = values, Stride = count, Index = i }), surface)) < 0)
                    continue;

                SurfacePass.HeightView view = ring.View(x, z);
                SurfacePass.ColumnInputs at = new(){
                    X = x, Z = z, Biome = surface, Heights = view, Values = values, Stride = count, Index = i, BlendIds = ids[i], BlendWeights = weights[i]
                };
                // The position asks for no height but the top's; the ground reads the heights around it.
                if (!LineAllows(cfg.FloraRules[r], at, top, ctx.Origin, ctx.Foot, cfg, ref b)) continue;
                ring.Ensure(ctx.Programs, ctx.Terrain, ctx.Code, ctx.Seed, ctx.Origin, math.max(view.X0, x - RuleReach), math.max(view.Z0, z - RuleReach),
                    math.min(view.X1, x + RuleReach), math.min(view.Z1, z + RuleReach), ref b, ref counters);
                // Only a column at a beach whose shore lies on the far side reads water past the padded biome map, and only then is it computed.
                bool allows;
                b.Shore.Missing = 0;
                while (true){
                    allows = SoilAllows(r, at, top, ring.RunBelow[FloraRing.Index(x, z)], ctx.Origin, cfg, ref b);
                    if (b.Shore.Missing == 0) break;
                    ShorePass.Fill(ctx.Programs, ctx.Terrain, ctx.Code, ctx.Seed, ctx.Origin, cfg.WaterLevel, ref b, ref counters);
                }

                if (!allows) continue;
                grid.Rule[g] = r;
                if (cfg.FloraRules[r].GroupCell > 0 && Fit(ref ctx, cfg, grid, ref ring, x, z, ref b, ref counters) == 0) grid.Rule[g] = -1;
            }

            UnsafeUtility.Free(values, Allocator.Persistent);
        }

        /// <summary>Whether the chunk lists a geothermal field (its fringe's plants).</summary>
        private static bool ListsField(ref DensityChunkBuffers b){
            for (int i = 0; i < b.FeatureCount; i++)
                if (b.FeatureTypes[b.Features[i].Type].Shape == (byte)FeatureShape.Geothermal && !ColourSprings.IsPart(b.Features[i]))
                    return true;
            return false;
        }

        /// <summary>Whether world column (origin + (x, z)) lies on a volcano (<see cref="FeatureField.OnVolcano" />).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool OnVolcano(int2 origin, ref DensityChunkBuffers b, int x, int z){
            return FeatureField.OnVolcano(b.Features, b.FeatureCount, b.FeatureTypes, origin.x + x, origin.y + z);
        }

        /// <summary>
        ///     The rule the volcanoes and the geothermal fields leave the plant column (x, z) rolled <paramref name="rule" />:
        ///     the rule where a column hash lies under the share <see cref="FeatureField.FloraKeep" /> gives there (DEC-534)
        ///     and under the fields' fringe share (<see cref="ColourSprings.Fringe" />, DEC-847: no plant of the biome's own
        ///     inside the fringe's dead zone, the trees coming back over its outer zone; <paramref name="wobble" /> the
        ///     column's tree-line wobble); else, for a multi-block rule, the dead-tree rule where
        ///     <see cref="ColourSprings.DeadTree" /> stands one (DEC-858); else −1. A kept multi-block rule on a sea island in
        ///     a palm biome (<paramref name="biome" />, the column's surface biome) becomes the palm rule by the island's
        ///     share (<see cref="FeatureField.PalmShare" />, DEC-869); on one in a sparse biome only
        ///     <see cref="IslandShapes.SparseKeep" /> of the multi-block rules stay. It reads only the position, the wobble, the biome and
        ///     the chunk's feature list, which lists every volcano and field whose shape reaches the ring, so the ring decides
        ///     a column as its own chunk does. Only where the chunk lists a shape, and not inlined, so the roll stays as small
        ///     as before.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int FeaturesRule(int2 origin, in WorldGenConfig cfg, ref DensityChunkBuffers b, int x, int z, int rule, float wobble, byte biome){
            int wx = origin.x + x, wz = origin.y + z;
            bool multiBlock = cfg.FloraRules[rule].MultiBlock != 0;
            float keep = FeatureField.FloraKeep(b.Features, b.FeatureCount, b.FeatureTypes, wx, wz, cfg.VolcanoDress.Scoria != 0, cfg.VolcanoDress.Columns != 0,
                VolcanoDress.Warmth(cfg.SurfaceRules.TemperatureSlot, b, x, z), b.LavaFlows, b.LavaFlowCount, multiBlock);
            // A sea island in a sparse biome keeps few trees (the palm share is over 0 exactly on an island's land).
            if (multiBlock && biome < 32 && ((cfg.FloraSparseBiomes >> biome) & 1u) != 0 && FeatureField.PalmShare(b.Features, b.FeatureCount, b.FeatureTypes, wx, wz) > 0f)
                keep = math.min(keep, IslandShapes.SparseKeep);
            float o = ColourSprings.Fringe(b.Features, b.FeatureCount, b.FeatureTypes, wx, wz, wobble);
            if (o < 1f) keep = math.min(keep, multiBlock ? ColourSprings.FringeTrees(o) : o < ColourSprings.FringeDead ? 0f : 1f);
            if (keep >= 1f || Hash.Hash01(wx, wz, cfg.Seed, HashSalts.FloraVolcano) < keep){
                if (!multiBlock || cfg.FloraPalm == 0 || biome >= 32 || ((cfg.FloraPalmBiomes >> biome) & 1u) == 0) return rule;
                float palms = FeatureField.PalmShare(b.Features, b.FeatureCount, b.FeatureTypes, wx, wz);
                if (!(palms > 0f) || Hash.Hash01(wx, wz, cfg.Seed, HashSalts.FloraPalm) >= palms) return rule;
                return Hash.Hash01(wz, wx, cfg.Seed, HashSalts.FloraPalm) < IslandShapes.PalmDrop ? -1 : cfg.FloraPalm - 1;
            }

            int dead = cfg.FloraDeadTree - 1;
            return multiBlock && dead >= 0 && ColourSprings.DeadTree(b.Features, b.FeatureCount, b.FeatureTypes, wx, wz, cfg.Seed, o) ? dead : -1;
        }

        /// <summary>
        ///     Pre-filter of the ring columns: false only where <see cref="Roll" /> gives no multi-block rule. Where the blend
        ///     holds one biome, the flora biome and the surface biome are that biome; elsewhere the flora biome is the pick
        ///     from the blend, whose biomes and weights do not depend on the border threshold. That biome's own roll decides,
        ///     and a biome with density noise needs its noise only below the highest roll its multi-block rules can reach
        ///     (<see cref="Rolls.Of" />), a blend its kernel only below the highest one of all biomes around
        ///     (<see cref="Rolls.Widest" />). A rule that needs a bank or wide water is
        ///     dropped here where the column has none, unless the chunk lists a shape that may turn the rule into another
        ///     (<see cref="FeaturesRule" />). Gives the blend of a column that passes (P3's, for any border threshold).
        /// </summary>
        private static bool MayBeCandidate(ref Rolls rolls, int2 origin, in WorldGenConfig cfg, ref DensityChunkBuffers b, int x, int z, bool distanceBlend,
            out int4 ids, out float4 w){
            int wx = origin.x + x, wz = origin.y + z;
            float u = Hash.Hash01(wx, wz, cfg.Seed, HashSalts.FloraSpecies);
            int biome;
            if (BiomePasses.OneHotAt(ref b, x, z, distanceBlend, cfg.MaterialKernel, out byte own)){
                ids = new int4(own, 255, 255, 255);
                w = new float4(1f, 0f, 0f, 0f);
                if (own >= cfg.BiomeCount || cfg.Biomes[own].floraGround == 0) return false;
                biome = own;
            }
            else{
                if (u >= rolls.Widest(cfg, b)){
                    ids = default;
                    w = default;
                    return false;
                }

                BiomePasses.BlendAt(ref b, x, z, origin, distanceBlend, cfg.MaterialKernel, cfg.MaterialTaps, .5f, out ids, out w);
                biome = Pick(wx, wz, cfg.Seed, ids, w);
                if (biome < 0 || biome >= cfg.BiomeCount) return false;
            }

            ref readonly Biome.BiomeDef def = ref UnsafeUtility.ArrayElementAsRef<Biome.BiomeDef>(cfg.Biomes.GetUnsafeReadOnlyPtr(), biome);
            if (def.floraRuleCount == 0) return false;
            // Past the reach of the rules every column has, only a shore rule that may stand here is left; its probability is 0 elsewhere, and
            // the shore rules only narrow the intervals of the others.
            bool past = u >= rolls.Of(biome, cfg).MultiBlock;
            if (past && !ShoreMultiBlock(def, wx, wz, cfg)) return false;
            bool shore = def.floraShoreRules != 0 && AtShore(x, z, cfg, ref b);
            if (past && !shore) return false;

            int rule = rolls.Pick(origin, x, z, u, biome, cfg, shore);
            if (!FloraPlacement.IsMultiBlock(rule, cfg)) return false;
            byte checks = cfg.FloraRules[rule].PositionChecks;
            if (b.FeatureNodes != 0 || (checks & (FloraRuleDef.CheckBank | FloraRuleDef.CheckWideWater)) == 0) return true;
            if ((checks & FloraRuleDef.CheckBank) != 0 && !shore && !AtShore(x, z, cfg, ref b)) return false;
            return (checks & FloraRuleDef.CheckWideWater) == 0 || SurfacePass.WideWater(ref b, x, z, WideWaterReach, WideWaterProbes);
        }

        /// <summary>Whether a multi-block shore rule of the biome may stand in world column (wx, wz): one without a group, or in the patch of its group cell.</summary>
        private static bool ShoreMultiBlock(in Biome.BiomeDef def, int wx, int wz, in WorldGenConfig cfg){
            int end = def.floraRuleStart + def.floraRuleCount;
            for (int r = end - def.floraShoreRules; r < end; r++){
                FloraRuleDef d = cfg.FloraRules[r];
                if (d.MultiBlock != 0 && (d.GroupCell <= 0 || FloraPlacement.InGroupPatch(new int2(wx, wz), d.GroupCell, cfg.Seed))) return true;
            }

            return false;
        }

        /// <summary>Step 3: spacing radii, then the anchors within reach of the chunk and their fit (<see cref="Fit{TPrograms}" />).</summary>
        private static void Anchors<TPrograms>(ref Context<TPrograms> ctx, in WorldGenConfig cfg, ref Grid grid, ref FloraRing ring, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int pad = grid.Pad;
            for (int x = -pad; x < N + pad; x++)
            for (int z = -pad; z < N + pad; z++){
                int g = grid.Index(x, z);
                int r = grid.Rule[g];
                grid.Radius[g] = FloraPlacement.IsMultiBlock(r, cfg)
                    ? (byte)math.min(FloraPlacement.SpacingRadius(ctx.Origin.x + x, ctx.Origin.y + z, r, cfg), 255)
                    : (byte)0;
            }

            int reach = cfg.FloraReach;
            for (int x = -reach; x < N + reach; x++)
            for (int z = -reach; z < N + reach; z++){
                if (!IsAnchor(grid, x, z, ctx.Origin, cfg)) continue;
                grid.Anchor[grid.Index(x, z)] = Fit(ref ctx, cfg, grid, ref ring, x, z, ref b, ref counters);
                counters.Flora.Anchors++;
            }
        }

        /// <summary>Column (x, z) is a multi-block candidate and no candidate it conflicts with outranks it.</summary>
        private static bool IsAnchor(in Grid grid, int x, int z, int2 origin, in WorldGenConfig cfg){
            int g = grid.Index(x, z);
            if (!FloraPlacement.IsMultiBlock(grid.Rule[g], cfg)) return false;
            int own = grid.Radius[g];
            int r = cfg.FloraSpacingMax;
            int2 self = origin + new int2(x, z);
            uint priority = FloraPlacement.Priority(self.x, self.y, cfg);
            for (int dx = -r; dx <= r; dx++)
            for (int dz = -r; dz <= r; dz++){
                if (!FloraPlacement.InSpacingDisc(dx, dz, r)) continue;
                int n = grid.Index(x + dx, z + dz);
                if (!FloraPlacement.IsMultiBlock(grid.Rule[n], cfg)) continue;
                if (!FloraPlacement.Conflict(dx * dx + dz * dz, own, grid.Radius[n])) continue;
                int2 other = self + new int2(dx, dz);
                if (FloraPlacement.Outranks(other, FloraPlacement.Priority(other.x, other.y, cfg), self, priority)) return false;
            }

            return true;
        }

        /// <summary>
        ///     Anchor code: 0 when the plant would reach above <see cref="GenerationTop" /> or its template does not fit the
        ///     ground (<see cref="TemplateFits{TPrograms}" />), 1 otherwise. The heights are the uncut terrain's, the same in
        ///     every chunk.
        /// </summary>
        private static byte Fit<TPrograms>(ref Context<TPrograms> ctx, in WorldGenConfig cfg, in Grid grid, ref FloraRing ring, int x, int z,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int g = grid.Index(x, z);
            int r = grid.Rule[g], top = grid.Top[g];
            int wx = ctx.Origin.x + x, wz = ctx.Origin.y + z;
            FloraRuleDef d = cfg.FloraRules[r];
            if (d.TemplateSet < 0) return top + 1 + FloraPlacement.TopOffset(wx, wz, r, cfg) > GenerationTop ? (byte)0 : (byte)1;
            TemplateSetDef set = cfg.Templates.Sets[d.TemplateSet];
            int maxTop = MaxTop(d, top, Level(ctx, b, x, z));
            int offset = TemplateShape.TopOffset(TemplateShape.Pick(wx, wz, cfg.Seed, set, cfg.Templates, maxTop), cfg.Templates);
            if (top + 1 + offset > GenerationTop || offset > maxTop) return 0;
            return TemplateFits(ref ctx, cfg, ref ring, x, z, top, set, maxTop, (d.PositionChecks & FloraRuleDef.CheckWideWater) != 0, ref b, ref counters);
        }

        /// <summary>
        ///     The highest top offset a template plant of rule <paramref name="d" /> on top voxel <paramref name="top" /> may
        ///     have: under water, its highest voxel keeps at least one water voxel above it; elsewhere no limit.
        /// </summary>
        private static int MaxTop(in FloraRuleDef d, int top, int waterLevel){
            // Water fills y < waterLevel; the plant's base voxel is top + 1.
            return d.WaterGround != 0 ? waterLevel - 3 - top : int.MaxValue;
        }

        /// <summary>
        ///     Anchor code of a template plant: 1 when the uncut terrain under every contact column of its picked template
        ///     lies within one block of the anchor's top (level sets: at it), 0 otherwise. <paramref name="offWater" />: none of
        ///     them may touch the water (a shore rule's group of palms).
        /// </summary>
        private static byte TemplateFits<TPrograms>(ref Context<TPrograms> ctx, in WorldGenConfig cfg, ref FloraRing ring, int x, int z, int top,
            in TemplateSetDef set, int maxTop, bool offWater, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            TemplatePick pick = TemplateShape.Pick(ctx.Origin.x + x, ctx.Origin.y + z, cfg.Seed, set, cfg.Templates, maxTop);
            TemplateDef t = cfg.Templates.Templates[pick.Template];
            if (set.Water != 0) return FloatFits(ref ctx, cfg, ref ring, x, z, top, pick, t, ref b, ref counters);
            int min = top, max = top;
            for (int i = t.ContactStart; i < t.ContactStart + t.ContactCount; i++){
                int2 c = new int2(x, z) + TemplateShape.Orient(cfg.Templates.Columns[i], pick.Orientation);
                if (offWater && SurfacePass.AtWaterEdge(ref b, c.x, c.y, 1)) return 0;
                int h = HeightAt(ref ctx, ref ring, c.x, c.y, ref b, ref counters);
                if (h < 0) return 0;
                min = math.min(min, h);
                max = math.max(max, h);
            }

            return max - min <= (set.Level != 0 ? 0 : 1) ? (byte)1 : (byte)0;
        }

        /// <summary>
        ///     Anchor code of a floating template plant: 1 when the floor under the anchor and every column the plant fills lies at
        ///     least two voxels below the plant's lowest voxel, so water stays between them; 0 otherwise.
        /// </summary>
        private static byte FloatFits<TPrograms>(ref Context<TPrograms> ctx, in WorldGenConfig cfg, ref FloraRing ring, int x, int z, int top,
            in TemplatePick pick, in TemplateDef t, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int lowest = Level(ctx, b, x, z) - pick.Sink + t.Bottom;
            if (top > lowest - 2) return 0;
            for (int i = t.ContactStart; i < t.ContactStart + t.ContactCount; i++){
                int2 c = new int2(x, z) + TemplateShape.Orient(cfg.Templates.Columns[i], pick.Orientation);
                int h = HeightAt(ref ctx, ref ring, c.x, c.y, ref b, ref counters);
                if (h < 0 || h > lowest - 2) return 0;
            }

            return 1;
        }

        /// <summary>
        ///     Step 4: single-block plants on the chunk's columns, then every anchor within reach in world order, then the
        ///     snow layer on the top leaves of the snowy columns.
        /// </summary>
        private static int Stamp<TPrograms>(ref Context<TPrograms> ctx, in WorldGenConfig cfg, ref Grid grid, ref FloraRing ring, NativeArray<ushort> voxels,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            ushort* vox = (ushort*)voxels.GetUnsafePtr();
            SurfaceRules rules = cfg.SurfaceRules;

            // The snow layers the rules put on a top, every height of a layered one with its one-layer form, and
            // the one-layer form of every chunk column's (0 none): snowy top leaves carry one layer
            ushort* covers = stackalloc ushort[MaxCovers];
            ushort* coverOne = stackalloc ushort[MaxCovers];
            int coverCount = 0;
            for (int a = 0; a < rules.Actions.Length; a++){
                SurfaceAction action = rules.Actions[a];
                for (int layers = 1; layers <= math.max(1, (int)action.CoverLayerCount); layers++){
                    ushort cover = layers == 1 ? action.Cover : (ushort)(action.CoverTwoLayers + layers - 2);
                    if (cover == 0 || IsCover(cover, covers, coverCount)) continue;
                    if (coverCount >= MaxCovers) break;
                    coverOne[coverCount] = action.Cover;
                    covers[coverCount++] = cover;
                }
            }

            ushort* snow = stackalloc ushort[DensityLayout.Columns];
            short* stampTop = stackalloc short[DensityLayout.Columns];
            for (int c = 0; c < DensityLayout.Columns; c++){
                int t = b.Heightmap[c];
                ushort above = t >= 0 && t + 1 < H ? vox[c * H + t + 1] : (ushort)0;
                snow[c] = 0;
                if (above != 0)
                    for (int i = 0; i < coverCount; i++)
                        if (covers[i] == above) snow[c] = coverOne[i];
                stampTop[c] = -1;
            }

            // Single-block plants and water-plant stacks: their own column only, on the final ground voxel, never on a
            // snow layer. A plant on land with water above sits on the water; a water plant stands in it, and a stack
            // of one ends with a water voxel above it. The tall forms wait for the multi-block plants, so no leaf, log or
            // rock cuts one apart.
            ushort* tall = stackalloc ushort[DensityLayout.Columns];
            int tallCount = 0;
            bool fields = b.FeatureNodes != 0 && ListsField(ref b);
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int c = x * N + z;
                int r = grid.Rule[grid.Index(x, z)];
                if (snow[c] != 0) continue;
                int wx = ctx.Origin.x + x, wz = ctx.Origin.y + z;
                // A geothermal field's fringe (DEC-847): its own dead plants in its dead zone, dry grass for some spots further out.
                float o = fields ? ColourSprings.Fringe(b.Features, b.FeatureCount, b.FeatureTypes, wx, wz, SurfacePass.TreeLineWobble(rules, ref b, x, z)) : 2f;
                ushort own = o < 1f ? ColourSprings.FringePlant(cfg.VolcanoBody, wx, wz, cfg.Seed, o) : (ushort)0;
                if (own != 0){
                    int g = b.Heightmap[c];
                    if (g >= 0 && g + 1 < H && cfg.PlantGroundOf(vox[c * H + g]) == (byte)VoxelPlantGround.Soil && Level(ctx, b, x, z) <= g + 1 &&
                        Put(vox, x, g + 1, z, own, cfg.VoxelClassOf(own), cfg, covers, coverCount, stampTop))
                        counters.Flora.Plants++;
                    continue;
                }

                if (r < 0) continue;
                FloraRuleDef d = cfg.FloraRules[r];
                if (d.MultiBlock != 0) continue;
                int t = b.Heightmap[c];
                if (t < 0 || t + 1 >= H) continue;
                int level = Level(ctx, b, x, z);
                int need = Need(d, b.Surface[c], cfg);
                bool wades = d.TallWetVoxel != 0 && t + 1 < level;
                if (wades) need = WadingNeed(d, need);
                if ((need & (1 << cfg.PlantGroundOf(vox[c * H + t]))) == 0) continue;
                if (d.InWater == 0){
                    bool dry = o < 1f && ColourSprings.FringeDry(cfg.VolcanoBody, wx, wz, cfg.Seed, o);
                    ushort voxel = dry ? cfg.VolcanoBody.DryGrass : d.Voxel;
                    byte cls = dry ? cfg.VoxelClassOf(voxel) : d.VoxelClass;
                    if (wades || !dry && d.TallVoxel != 0 && Hash.Hash01(wx, wz, cfg.Seed, HashSalts.FloraStackHeight) < TallShoreShare &&
                        SurfacePass.AtWaterEdge(ref b, x, z, 1)){
                        tall[tallCount++] = (ushort)c;
                        continue;
                    }

                    if (Put(vox, x, math.max(t + 1, level), z, voxel, cls, cfg, covers, coverCount, stampTop)) counters.Flora.Plants++;
                    continue;
                }

                int height = d.MaxStackHeight > 1 ? FloraPlacement.InWaterStackHeight(ctx.Origin.x + x, ctx.Origin.y + z, cfg, d, level - 2 - t) : 1;
                // A plant drawn taller than its voxel needs water over its whole height, so its tip never sticks out.
                if (height == 1 && d.DrawnHeight > 1 && !WaterAbove(vox, c, t + 2, d.DrawnHeight - 1, cfg.WaterVoxel)) continue;
                int placed = 0;
                for (int k = 0; k < height; k++){
                    ushort voxel = k == height - 1 && d.TopVoxel != 0 ? d.TopVoxel : d.Voxel;
                    if (!Put(vox, x, t + 1 + k, z, voxel, d.VoxelClass, cfg, covers, coverCount, stampTop, true)) break;
                    placed++;
                }

                if (placed > 0) counters.Flora.Plants++;
            }

            if (grid.Pad > 0) StampAnchors(ref ctx, cfg, ref grid, ref ring, vox, covers, coverCount, stampTop, ref b, ref counters);
            for (int i = 0; i < tallCount; i++){
                int c = tall[i], x = c / N, z = c % N, t = b.Heightmap[c], level = Level(ctx, b, x, z);
                FloraRuleDef d = cfg.FloraRules[grid.Rule[grid.Index(x, z)]];
                bool wades = t + 1 < level;
                int need = Need(d, b.Surface[c], cfg);
                if (wades) need = WadingNeed(d, need);
                // A sunk rock may have taken the ground.
                if ((need & (1 << cfg.PlantGroundOf(vox[c * H + t]))) == 0) continue;
                int top = !wades ? t + 2 : level + (Hash.Hash01(ctx.Origin.x + x, ctx.Origin.y + z, cfg.Seed, HashSalts.FloraStackHeight) < TallerShare ? 1 : 0);
                // Under a leaf the plant in water stays one block lower.
                if (PutTall(vox, x, z, t + 1, level, top, d, cfg, covers, coverCount, stampTop) ||
                    wades && top > level && PutTall(vox, x, z, t + 1, level, level, d, cfg, covers, coverCount, stampTop) ||
                    !wades && Put(vox, x, t + 1, z, d.Voxel, d.VoxelClass, cfg, covers, coverCount, stampTop)) counters.Flora.Plants++;
            }

            // The top leaves of a snowy column take one snow layer.
            int airFrom = 0;
            for (int c = 0; c < DensityLayout.Columns; c++){
                int y = stampTop[c];
                airFrom = math.max(airFrom, y + 1);
                if (snow[c] == 0 || y <= b.Heightmap[c] || y + 1 >= H) continue;
                if (cfg.VoxelClassOf(vox[c * H + y]) != FloraVoxelClass.Leaves || vox[c * H + y + 1] != 0) continue;
                vox[c * H + y + 1] = snow[c];
                airFrom = math.max(airFrom, y + 2);
            }

            return airFrom;
        }

        /// <summary>
        ///     Writes the tall form of a plant from y <paramref name="from" /> to <paramref name="top" />: in-water parts below
        ///     <paramref name="level" />, the top part last. Nothing is written where a voxel of it does not lie in water below the
        ///     level or in air above it (ice, a leaf, a rock).
        /// </summary>
        private static bool PutTall(ushort* vox, int x, int z, int from, int level, int top, in FloraRuleDef d, in WorldGenConfig cfg, ushort* covers, int coverCount,
            short* stampTop){
            if (top >= H) return false;
            ushort* column = vox + (x * N + z) * H;
            for (int y = from; y <= top; y++)
                if (column[y] != (y < level ? cfg.WaterVoxel : 0)) return false;
            for (int y = from; y <= top; y++)
                Put(vox, x, y, z, y == top ? d.TallTopVoxel : y < level ? d.TallWetVoxel : d.TallVoxel, d.VoxelClass, cfg, covers, coverCount, stampTop, y < level);
            return true;
        }

        /// <summary>Whether the <paramref name="count" /> voxels of column <paramref name="c" /> from <paramref name="y" /> up are all water.</summary>
        private static bool WaterAbove(ushort* vox, int c, int y, int count, ushort water){
            for (int k = 0; k < count; k++)
                if (y + k >= H || vox[c * H + y + k] != water) return false;
            return true;
        }

        private static void StampAnchors<TPrograms>(ref Context<TPrograms> ctx, in WorldGenConfig cfg, ref Grid grid, ref FloraRing ring, ushort* vox,
            ushort* covers, int coverCount, short* stampTop, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            int reach = cfg.FloraReach;
            bool caves = cfg.Caves.Enabled;
            UnsafeList<Plant> plants = new(64, Allocator.Persistent);
            UnsafeList<int3> queries = new(64, Allocator.Persistent);
            UnsafeList<short> tops = new(64, Allocator.Persistent);

            // The anchors, their shapes and the voxels under them: the chunk's from the raw carve, the ring's queried at once.
            for (int x = -reach; x < N + reach; x++)
            for (int z = -reach; z < N + reach; z++){
                int g = grid.Index(x, z);
                if (grid.Anchor[g] == 0) continue;
                FloraRuleDef d = cfg.FloraRules[grid.Rule[g]];
                Plant p = new(){ X = x, Z = z, Rule = grid.Rule[g], BaseY = grid.Top[g] + 1, QueryStart = queries.Length };
                int y = p.BaseY - 1;
                if (d.TemplateSet >= 0){
                    TemplateSetDef set = cfg.Templates.Sets[d.TemplateSet];
                    p.Template = true;
                    p.Pick = TemplateShape.Pick(ctx.Origin.x + x, ctx.Origin.y + z, cfg.Seed, set, cfg.Templates, MaxTop(d, grid.Top[g], Level(ctx, b, x, z)));
                    TemplateDef t = cfg.Templates.Templates[p.Pick.Template];
                    if (set.Water != 0){
                        // A floating plant sits on the water surface; nothing under it is carved ground.
                        p.BaseY = Level(ctx, b, x, z) - p.Pick.Sink;
                        p.QueryCount = 0;
                        plants.Add(p);
                        continue;
                    }

                    int sink = p.Pick.Sink;
                    if (set.SinkToLowestGround != 0 && sink > 0){
                        int lowest = grid.Top[g];
                        for (int i = t.ContactStart; i < t.ContactStart + t.ContactCount; i++){
                            int2 c = new int2(x, z) + TemplateShape.Orient(cfg.Templates.Columns[i], p.Pick.Orientation);
                            int h = HeightAt(ref ctx, ref ring, c.x, c.y, ref b, ref counters);
                            if (h >= 0) lowest = math.min(lowest, h);
                        }

                        sink += grid.Top[g] - lowest;
                    }

                    p.BaseY -= sink;
                    y = p.BaseY - 1;
                    if (caves && y >= 0 && y < H)
                        for (int i = t.ContactStart; i < t.ContactStart + t.ContactCount && !p.Carved; i++){
                            int2 c = new int2(x, z) + TemplateShape.Orient(cfg.Templates.Columns[i], p.Pick.Orientation);
                            p.Carved = CarvedOrQueued(ref ctx, ref ring, c.x, y, c.y, ref queries, ref tops, ref b, ref counters);
                        }

                    p.QueryCount = queries.Length - p.QueryStart;
                    plants.Add(p);
                    continue;
                }

                // A stack stands on its own column.
                if (caves && y >= 0 && y < H) p.Carved = CarvedOrQueued(ref ctx, ref ring, x, y, z, ref queries, ref tops, ref b, ref counters);

                p.QueryCount = queries.Length - p.QueryStart;
                plants.Add(p);
            }

            byte* carved = (byte*)UnsafeUtility.Malloc(math.max(1, queries.Length), 16, Allocator.Persistent);
            FloraCarve.Answer(ctx.Programs, ctx.Terrain, ctx.Code, cfg.Caves, ctx.Seed, ctx.Origin, ctx.WaterLevel, queries.Ptr, tops.Ptr, carved, queries.Length,
                ref b, ref counters);

            NativeList<FloraVoxel> tree = new(256, Allocator.Persistent);
            bool roots = plants.Length > 0 && TreeRoots.Any(cfg, ref b);
            for (int i = 0; i < plants.Length; i++){
                Plant p = plants[i];
                bool skip = p.Carved;
                for (int q = p.QueryStart; q < p.QueryStart + p.QueryCount && !skip; q++) skip = carved[q] != 0;
                if (skip) continue;
                FloraRuleDef d = cfg.FloraRules[p.Rule];
                int x = p.X, z = p.Z, baseY = p.BaseY;
                int wx = ctx.Origin.x + x, wz = ctx.Origin.y + z;
                bool any = false;
                if (p.Template){
                    TemplateSetDef set = cfg.Templates.Sets[d.TemplateSet];
                    tree.Clear();
                    TemplateShape.Build(wx, wz, cfg.Seed, p.Pick, set, cfg.Templates, ref tree);
                    if (b.AnyPond != 0 && PondTakes(ref b, cfg, d, p, tree)) continue;
                    bool underWater = d.WaterGround != 0;
                    for (int k = 0; k < tree.Length; k++){
                        FloraVoxel fv = tree[k];
                        bool wet = fv.Class == FloraVoxelClass.InWater;
                        // Under water a reef's plants take the place of the single water plants stamped before it.
                        if (wet && underWater) FreePlantCell(vox, x + fv.Offset.x, baseY + fv.Offset.y, z + fv.Offset.z, cfg);
                        bool put = Put(vox, x + fv.Offset.x, baseY + fv.Offset.y, z + fv.Offset.z, fv.Voxel, wet ? FloraVoxelClass.Foliage : fv.Class, cfg, covers,
                            coverCount, stampTop, wet);
                        if (put && underWater) ClearCoveredPlants(vox, x, baseY, z, fv.Offset, tree, cfg);
                        any |= put;
                    }

                    TemplateDef t = cfg.Templates.Templates[p.Pick.Template];
                    for (int k = 0; k < t.TrunkCount; k++){
                        int2 c = new int2(x, z) + TemplateShape.Orient(cfg.Templates.Columns[t.TrunkStart + 2 * k], p.Pick.Orientation);
                        int palette = cfg.Templates.Columns[t.TrunkStart + 2 * k + 1].x;
                        ReachDown(vox, c.x, c.y, baseY - 1, cfg.Templates.PaletteIds[palette * TemplateShape.Orientations + p.Pick.Orientation], cfg, underWater);
                        if (roots && !underWater) TreeRoots.Grow(vox, cfg, ctx.Origin, c.x, c.y, baseY - 1, ref b, ref counters);
                    }
                }
                else{
                    // A stacked voxel (cactus) stays on its column; one that is not solid starts above the water.
                    if (b.AnyPond != 0 && PondDepth(ref b, x, z) > WadeDepth(d)) continue;
                    int height = FloraPlacement.StackHeight(wx, wz, cfg, d);
                    if (d.VoxelClass != FloraVoxelClass.Solid) baseY = math.max(baseY, Level(ctx, b, x, z));
                    for (int k = 0; k < height; k++) any |= Put(vox, x, baseY + k, z, d.Voxel, d.VoxelClass, cfg, covers, coverCount, stampTop);
                }

                if (any) counters.Flora.MultiBlockPlants++;
            }

            tree.Dispose();
            UnsafeUtility.Free(carved, Allocator.Persistent);
            plants.Dispose();
            queries.Dispose();
            tops.Dispose();
        }

        /// <summary>
        ///     Whether the chunk's pond or dry pan took the ground under template plant <paramref name="p" /> (AD-406): one of its trunk
        ///     columns, or its anchor column without a trunk, lies in it deeper than the plant's rule wades. A plant beside the pond that
        ///     only leans over it stays. Only this chunk knows its pond, so a plant that reaches into another chunk, with its voxels or the
        ///     roots of its trunk, stays too: that chunk draws its part whatever this one decides.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool PondTakes(ref DensityChunkBuffers b, in WorldGenConfig cfg, in FloraRuleDef d, in Plant p, in NativeList<FloraVoxel> tree){
            TemplateDef t = cfg.Templates.Templates[p.Pick.Template];
            int2 at = new(p.X, p.Z);
            int deepest = t.TrunkCount == 0 ? PondDepth(ref b, p.X, p.Z) : 0;
            for (int k = 0; k < t.TrunkCount; k++){
                int2 c = at + TemplateShape.Orient(cfg.Templates.Columns[t.TrunkStart + 2 * k], p.Pick.Orientation);
                deepest = math.max(deepest, PondDepth(ref b, c.x, c.y));
                if (math.any(c < TreeRoots.Reach) || math.any(c >= N - TreeRoots.Reach)) return false;
            }

            if (deepest <= WadeDepth(d)) return false;
            for (int k = 0; k < tree.Length; k++){
                int2 c = at + tree[k].Offset.xz;
                if (math.any(c < 0) || math.any(c >= N)) return false;
            }

            return true;
        }

        /// <summary>How deep the chunk's pond or dry pan is in column (x, z); 0 outside it or the chunk.</summary>
        private static int PondDepth(ref DensityChunkBuffers b, int x, int z){
            return (uint)x < N && (uint)z < N ? b.PondDepth[x * N + z] : 0;
        }

        /// <summary>How many blocks of water a plant's rule lets it stand in; of the plants on land only the Swamp's willows wade.</summary>
        private static int WadeDepth(in FloraRuleDef d){
            return math.max(0, -d.MinHeightAboveWater);
        }

        /// <summary>
        ///     The carved test for one voxel under a plant: true when the chunk's own raw carve took it; a solid ring voxel is
        ///     queued for <see cref="FloraCarve.Answer{TPrograms}" />.
        /// </summary>
        private static bool CarvedOrQueued<TPrograms>(ref Context<TPrograms> ctx, ref FloraRing ring, int x, int y, int z, ref UnsafeList<int3> queries,
            ref UnsafeList<short> tops, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if ((uint)x < N && (uint)z < N) return b.RawCarved(x, y, z);
            if (!FloraRing.Covers(x, z) || !ring.Solid(ctx.Programs, ctx.Terrain, ctx.Code, ctx.Seed, ctx.Origin, x, y, z, ref b, ref counters)) return false;
            queries.Add(new int3(x, y, z));
            tops.Add(ring.Heights[FloraRing.Index(x, z)]);
            return false;
        }

        /// <summary>
        ///     The flora rule column (x, z) of the chunk or its ring passes on the roll (step 1), or -1: the flora biome picked from its blend, the
        ///     species, then the same-biome, ground-biome and water-height conditions. <paramref name="top" /> is its top
        ///     terrain voxel (−1 none), <paramref name="waterLevel" /> its water level (<see cref="RollLevel" />).
        /// </summary>
        private static int Roll(ref Rolls rolls, int2 origin, int surface, int4 ids, float4 w, int top, int waterLevel, in WorldGenConfig cfg, ref DensityChunkBuffers b, int x, int z){
            int wx = origin.x + x, wz = origin.y + z;
            if (top < 0 || waterLevel == int.MinValue || surface >= cfg.BiomeCount) return -1;
            int biome = Pick(wx, wz, cfg.Seed, ids, w);
            if (biome < 0 || biome >= cfg.BiomeCount) return -1;
            float u = Hash.Hash01(wx, wz, cfg.Seed, HashSalts.FloraSpecies);
            bool shore = cfg.Biomes[biome].floraShoreRules != 0 && AtShore(x, z, cfg, ref b);
            int rule = rolls.Pick(origin, x, z, u, biome, cfg, shore);
            if (rule < 0) return -1;
            FloraRuleDef d = cfg.FloraRules[rule];
            if (d.RequiresSurfaceFromSameBiome != 0 && surface != biome) return -1;
            if (cfg.Biomes[surface].floraGround == 0) return -1;
            // Water fills y < WaterLevel: the top face of the top voxel lies top + 1 − WaterLevel above the surface.
            int aboveWater = top + 1 - waterLevel;
            return aboveWater >= d.MinHeightAboveWater && (d.WaterGround == 0 || aboveWater < 0) ? rule : -1;
        }

        /// <summary>
        ///     The flora biome: a dithered pick over the column's blend, the first biome in id order whose running weight exceeds
        ///     Hash01 (<see cref="HashSalts.FloraBiome" />) times Σ w.
        /// </summary>
        private static int Pick(int x, int z, uint seed, int4 ids, float4 w){
            float sum = 0f;
            for (int k = 0; k < 4; k++) sum += w[k];
            float threshold = Hash.Hash01(x, z, seed, HashSalts.FloraBiome) * sum;
            float cumulative = 0f;
            int last = -1;
            for (int k = 0; k < 4; k++){
                float wk = w[k];
                if (!(wk > 0f)) continue;
                cumulative += wk;
                last = ids[k];
                if (cumulative > threshold) return ids[k];
            }

            return last;
        }

        /// <summary>
        ///     Step 2 for a multi-block candidate, with <see cref="LineAllows" />: the block the rules give its top voxel has a plant ground
        ///     class the rule takes (<see cref="Need" />; a biome without rules keeps the generator's stone).
        /// </summary>
        private static bool SoilAllows(int rule, in SurfacePass.ColumnInputs at, int top, int runBelow, int2 origin, in WorldGenConfig cfg, ref DensityChunkBuffers b){
            FloraRuleDef d = cfg.FloraRules[rule];
            SurfaceAction action = SurfacePass.TopAction(cfg.SurfaceRules, cfg, ref b, at, origin, top, runBelow);
            ushort block = action.Kind == RuleActionKind.Keep ? cfg.DensityStoneVoxel : action.Block;
            return (Need(d, at.Biome, cfg) & (1 << cfg.PlantGroundOf(block))) != 0;
        }

        /// <summary>
        ///     Step 2 for a multi-block candidate: a rule that stops at the tree line stands below it, and the position conditions hold
        ///     (<see cref="PositionAllows" />). Of the heights it reads the column's own top alone.
        /// </summary>
        private static bool LineAllows(in FloraRuleDef d, in SurfacePass.ColumnInputs at, int top, int2 origin, float* foot, in WorldGenConfig cfg, ref DensityChunkBuffers b){
            if (d.PositionChecks != 0) return PositionAllows(d, at, top, origin, foot, cfg, ref b);
            return d.TreeLine == 0 || top < SurfacePass.TreeLineAt(cfg.SurfaceRules, ref b, at);
        }

        /// <summary>
        ///     The rule's tree line and position conditions (<see cref="FloraRuleDef.PositionChecks" />, AD-180) at a column
        ///     with top terrain voxel <paramref name="top" />: below the tree line if it stops there; within
        ///     <see cref="FloraRuleDef.TreeLineBand" /> blocks under it; thinned out over <see cref="FloraRuleDef.TreeLineFade" />
        ///     blocks under it (kept where a column hash lies below (line − top) / fade), the line no higher than the rule's
        ///     <see cref="FloraRuleDef.TreeLineCeiling" /> plus the tree-line wobble; the column temperature (the one the
        ///     tree line reads) in the rule's range; in the foot belt (<see cref="InFootBelt" />); on a bank (<see cref="OnBank" />), no further from the water's edge than <see cref="FloraRuleDef.MaxShoreDistance" />; at wide water (<see cref="SurfacePass.WideWater" />); in the patch of its group cell (<see cref="FloraPlacement.InGroupPatch" />). Each input is a pure function
        ///     of the position, so the ring decides a column as its own chunk does.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool PositionAllows(in FloraRuleDef d, in SurfacePass.ColumnInputs at, int top, int2 origin, float* foot, in WorldGenConfig cfg,
            ref DensityChunkBuffers b){
            SurfaceRules rules = cfg.SurfaceRules;
            if ((d.PositionChecks & FloraRuleDef.CheckGroupCell) != 0 && !FloraPlacement.InGroupPatch(origin + new int2(at.X, at.Z), d.GroupCell, cfg.Seed)) return false;
            if ((d.PositionChecks & FloraRuleDef.CheckTemperature) != 0){
                float t = rules.TemperatureSlot >= 0 ? SurfacePass.Lattice(b.Lattice, rules.TemperatureSlot, at.X, at.Z) : 0f;
                if (!(t >= d.TemperatureRange.x && t < d.TemperatureRange.y)) return false;
            }

            if ((d.PositionChecks & FloraRuleDef.CheckFootBelt) != 0 && (foot == null || !InFootBelt(foot, at.X, at.Z))) return false;
            if ((d.PositionChecks & FloraRuleDef.CheckBank) != 0 &&
                (!OnBank(at.X, at.Z, top, cfg, ref b) || d.MaxShoreDistance > 0 && !SurfacePass.AtWaterEdge(ref b, at.X, at.Z, d.MaxShoreDistance))) return false;
            if ((d.PositionChecks & FloraRuleDef.CheckWideWater) != 0 && !SurfacePass.WideWater(ref b, at.X, at.Z, WideWaterReach, WideWaterProbes)) return false;
            if (d.TreeLine == 0 && (d.PositionChecks & (FloraRuleDef.CheckFade | FloraRuleDef.CheckBand)) == 0) return true;

            int line = SurfacePass.TreeLineAt(rules, ref b, at);
            float ceiling = (d.PositionChecks & FloraRuleDef.CheckCeiling) != 0 ? d.TreeLineCeiling : float.PositiveInfinity;
            // A volcano holds the mountain trees' ceiling whatever biome it stands in (DEC-560).
            if (d.TreeLine != 0 && b.FeatureNodes != 0 && OnVolcano(origin, ref b, at.X, at.Z)) ceiling = math.min(ceiling, VolcanoShapes.TreeLineCeiling);
            if (ceiling < float.PositiveInfinity) line = math.min(line, (int)math.floor(ceiling + SurfacePass.TreeLineWobbleAt(rules, ref b, at)));
            int below = line - top;
            if (d.TreeLine != 0 && below <= 0) return false;
            if ((d.PositionChecks & FloraRuleDef.CheckBand) != 0 && (below <= 0 || below > d.TreeLineBand)) return false;
            return (d.PositionChecks & FloraRuleDef.CheckFade) == 0 ||
                   Hash.Hash01(origin.x + at.X, origin.y + at.Z, cfg.Seed, HashSalts.FloraFade) < math.saturate((float)below / d.TreeLineFade);
        }

        /// <summary>
        ///     The foot field (AD-181) into <paramref name="rise" />, in the layout of one lattice slot: at every lattice point a
        ///     ring column's cell can touch, how much higher the highest preliminary surface within <see cref="FootBeltCells" />
        ///     cells (a disc) lies than the point's own; 0 where the point's continentalness lies below
        ///     <see cref="FootBeltMinContinentalness" /> (outside the massifs). The lattice points are world-aligned and the same
        ///     in every chunk, so the field is too. Its own loop, after the lattice outputs.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void FootField(in DensityTerrainGraph terrain, ref DensityChunkBuffers b, float* rise){
            const int size = DensityLayout.LatticeSize, r = FootBeltCells;
            const int from = (DensityLayout.Padding - DensityLayout.FloraRing) / DensityLayout.CellXZ;
            const int to = (DensityLayout.Padding + N + DensityLayout.FloraRing) / DensityLayout.CellXZ;
            float* surface = b.Lattice + terrain.PreliminarySurface * size * size;
            int cSlot = terrain.ClimateA.z;
            float* continental = cSlot >= 0 ? b.Lattice + cSlot * size * size : null;
            for (int j = from; j <= to; j++)
            for (int i = from; i <= to; i++){
                int l = j * size + i;
                if (continental != null && !(continental[l] >= FootBeltMinContinentalness)){
                    rise[l] = 0f;
                    continue;
                }

                float own = surface[l], highest = own;
                for (int dj = -r; dj <= r; dj++)
                for (int di = -r; di <= r; di++)
                    if (di * di + dj * dj <= r * r)
                        highest = math.max(highest, surface[l + dj * size + di]);
                rise[l] = highest - own;
            }
        }

        /// <summary>
        ///     Whether chunk-relative column (x, z) of the chunk or its ring, with top terrain voxel <paramref name="top" />, is a
        ///     bank column (<see cref="BankReach" />, <see cref="BankHeight" />). The wet probes cover the padded biome map, which
        ///     reaches past the ring by more than <see cref="BankReach" />, so the ring decides as the owning chunk does; the
        ///     continentalness is a lattice output, the same in every chunk.
        /// </summary>
        internal static bool OnBank(int x, int z, int top, in WorldGenConfig cfg, ref DensityChunkBuffers b){
            return top - (cfg.WaterLevel - 1) < BankHeight && AtShore(x, z, cfg, ref b);
        }

        /// <summary><see cref="OnBank" /> without the height: the column lies within <see cref="BankReach" /> of water, inland of the coast band.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool AtShore(int x, int z, in WorldGenConfig cfg, ref DensityChunkBuffers b){
            if (!SurfacePass.NearWater(ref b, x, z, BankReach)) return false;
            int c = cfg.SurfaceRules.ContinentalnessSlot;
            return c < 0 || SurfacePass.Lattice(b.Lattice, c, x, z) >= BankMinContinentalness;
        }

        /// <summary>Whether chunk-relative column (x, z) of the chunk or its ring lies in the foot belt: the foot field, bilinear at the column, reaches <see cref="FootBeltRise" />.</summary>
        internal static bool InFootBelt(float* foot, int x, int z){
            return SurfacePass.Lattice(foot, 0, x, z) >= FootBeltRise;
        }

        /// <summary>
        ///     The ground classes <paramref name="need" /> for the tall form in water: it roots in a sandy bed as well as in soil
        ///     and mud. A rule with <see cref="FloraRuleDef.MaxShoreDistance" /> never roots in rock (gravel, clay).
        /// </summary>
        private static int WadingNeed(in FloraRuleDef d, int need){
            if (d.Soil != 0) return need;
            return d.MaxShoreDistance > 0 ? SoilBit | SandBit : need | SandBit;
        }

        /// <summary>
        ///     The plant ground classes a rule takes, as bits: soil where it needs soil, sand for beach plants, any solid
        ///     ground for structures (rocks) and plants on the water, otherwise soil, and sand too where the surface biome's
        ///     own top block is sand (desert plants).
        /// </summary>
        private static int Need(in FloraRuleDef d, int surface, in WorldGenConfig cfg){
            if (d.Soil != 0) return SoilBit;
            if (d.BeachGround != 0) return SandBit;
            if (d.AnyGround != 0 || d.WaterGround != 0) return SoilBit | SandBit | RockBit;
            if (surface < cfg.BiomeCount && cfg.PlantGroundOf(cfg.Biomes[surface].topBlock) == (byte)VoxelPlantGround.Sand) return SoilBit | SandBit;
            return SoilBit;
        }

        /// <summary>The top terrain voxel of chunk-relative column (x, z) inside the ring's reach, −1 for none or outside it.</summary>
        private static int HeightAt<TPrograms>(ref Context<TPrograms> ctx, ref FloraRing ring, int x, int z, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (!FloraRing.Covers(x, z)) return -1;
            ring.Ensure(ctx.Programs, ctx.Terrain, ctx.Code, ctx.Seed, ctx.Origin, x, z, x, z, ref b, ref counters);
            return ring.Heights[FloraRing.Index(x, z)];
        }

        /// <summary>
        ///     A standing trunk column whose base lies over air or water in the chunk reaches down by up to
        ///     <see cref="TrunkReachDown" /> trunk voxels there.
        /// </summary>
        private static void ReachDown(ushort* vox, int x, int z, int y, ushort trunk, in WorldGenConfig cfg, bool underWater = false){
            if (trunk == 0 || (uint)x >= N || (uint)z >= N) return;
            ushort* column = vox + (x * N + z) * H;
            int yy = y;
            for (int k = 0; k < TrunkReachDown && yy >= 0 && yy < H; k++, yy--){
                ushort current = column[yy];
                bool plant = underWater && current != 0 && current != cfg.WaterVoxel && cfg.VoxelClassOf(current) == FloraVoxelClass.Foliage;
                if (current != 0 && current != cfg.WaterVoxel && !plant) break;
                column[yy] = trunk;
            }

            // Under water the trunk stands on no water plant: the rest of a plant stack below it turns to water.
            for (; underWater && yy >= 0 && yy < H && column[yy] != cfg.WaterVoxel && cfg.VoxelClassOf(column[yy]) == FloraVoxelClass.Foliage; yy--)
                column[yy] = cfg.WaterVoxel;
        }

        /// <summary>
        ///     Writes a flora voxel at chunk-relative (x, y, z) if it lies in the chunk and outranks the voxel there. A solid
        ///     flora voxel also takes the place of water, ice and a snow layer; leaves and plants replace none of them. A
        ///     water plant (<paramref name="inWater" />, its in-water form) takes the place of water and of nothing else.
        /// </summary>
        private static bool Put(ushort* vox, int x, int y, int z, ushort voxel, byte cls, in WorldGenConfig cfg, ushort* covers, int coverCount, short* stampTop,
            bool inWater = false){
            if ((uint)x >= N || (uint)y >= H || (uint)z >= N) return false;
            int c = x * N + z;
            ushort current = vox[c * H + y];
            if (inWater){
                if (current != cfg.WaterVoxel) return false;
            }
            else if (cfg.VoxelClassOf(current) >= cls && !(cls == FloraVoxelClass.Solid && current != 0 && SolidReplaces(current, cfg, covers, coverCount)))
                return false;
            vox[c * H + y] = voxel;
            if (y > stampTop[c]) stampTop[c] = (short)y;
            return true;
        }

        /// <summary>
        ///     Under water, a template voxel written at <paramref name="offset" /> turns the water plants it covers back into
        ///     water: the plant below it (drawn up into its cell, or a stack it stands on) and a stack it cut (kelp) above it. Voxels of the
        ///     same plant stay.
        /// </summary>
        private static void ClearCoveredPlants(ushort* vox, int x, int baseY, int z, int3 offset, in NativeList<FloraVoxel> tree, in WorldGenConfig cfg){
            int px = x + offset.x, pz = z + offset.z;
            if ((uint)px >= N || (uint)pz >= N) return;
            int c = (px * N + pz) * H;
            int y = baseY + offset.y;
            for (int u = math.min(y, H) - 1, o = -1; u >= 0 && IsLoosePlant(vox[c + u], offset + new int3(0, o, 0), tree, cfg); u--, o--) vox[c + u] = cfg.WaterVoxel;
            for (int u = y + 1, o = 1; u < H && IsLoosePlant(vox[c + u], offset + new int3(0, o, 0), tree, cfg); u++, o++) vox[c + u] = cfg.WaterVoxel;
        }

        /// <summary>Whether <paramref name="id" /> is a plant voxel other than the one the template being stamped puts at <paramref name="offset" />.</summary>
        private static bool IsLoosePlant(ushort id, int3 offset, in NativeList<FloraVoxel> tree, in WorldGenConfig cfg){
            if (id == 0 || id == cfg.WaterVoxel || cfg.VoxelClassOf(id) != FloraVoxelClass.Foliage) return false;
            for (int k = 0; k < tree.Length; k++)
                if (tree[k].Offset.Equals(offset) && tree[k].Voxel == id) return false;
            return true;
        }

        /// <summary>Turns a plant voxel at chunk-relative (x, y, z) back into water.</summary>
        private static void FreePlantCell(ushort* vox, int x, int y, int z, in WorldGenConfig cfg){
            if ((uint)x >= N || (uint)y >= H || (uint)z >= N) return;
            int i = (x * N + z) * H + y;
            ushort current = vox[i];
            if (current != 0 && current != cfg.WaterVoxel && cfg.VoxelClassOf(current) == FloraVoxelClass.Foliage) vox[i] = cfg.WaterVoxel;
        }

        /// <summary>A solid plant voxel replaces water, sea ice, the snow on the sea ice and the rules' cover voxels.</summary>
        private static bool SolidReplaces(ushort current, in WorldGenConfig cfg, ushort* covers, int coverCount){
            return current == cfg.WaterVoxel || current == cfg.IceVoxel || IsLayer(current, cfg.SurfaceRules.IceSnowCover) ||
                   IsCover(current, covers, coverCount);
        }

        /// <summary>Whether <paramref name="id" /> is one of the heights of the layered cover of <paramref name="a" />.</summary>
        internal static bool IsLayer(ushort id, in SurfaceAction a){
            if (id == 0 || a.Cover == 0) return false;
            if (id == a.Cover) return true;
            return a.CoverLayerCount > 1 && id >= a.CoverTwoLayers && id < a.CoverTwoLayers + a.CoverLayerCount - 1;
        }

        private static bool IsCover(ushort id, ushort* covers, int count){
            if (id == 0) return false;
            for (int i = 0; i < count; i++)
                if (covers[i] == id) return true;
            return false;
        }
    }
}
