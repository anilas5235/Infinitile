using Engine.Scripts.WorldGen.Graph;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>Work of the cave pass, summed over chunks.</summary>
    public struct CaveWorkCounters{
        /// <summary>Terrain blocks (4 × 8 × 4) the first interval run tested, those it kept, and those the second kept (evaluated per voxel).</summary>
        public long Blocks, BlocksAfterBounds, BlocksEvaluated;

        /// <summary>Corners of the cave markers computed, and those of them that are terrain-marker corners the terrain pass had not computed (the density cover, AD-64).</summary>
        public long Corners, TerrainCorners;

        /// <summary>Terrain voxels carved to air, and to lava.</summary>
        public long CarvedVoxels, LavaVoxels;

        /// <summary>
        ///     The aquifer (<see cref="AquiferPass" />): carved blocks it visited; blocks whose substance it computed, of
        ///     them uniform and per voxel; halo blocks classified and their corners; carved blocks that stay air as a whole
        ///     (no voxel decided one by one).
        /// </summary>
        public long AquiferBlocks, AquiferMaskBlocks, AquiferUniformBlocks, AquiferVoxelBlocks, HaloBlocks, HaloCorners, AquiferQuietBlocks;

        /// <summary>
        ///     Carved voxels the aquifer made water and lava, barrier rock, kept dry beside terrain air, lava
        ///     made rock beside water, and the seal's rock.
        /// </summary>
        public long FloodedVoxels, AquiferLavaVoxels, BarrierVoxels, DriedVoxels, LavaSealedVoxels, SealedVoxels;

        /// <summary>The canyon pass (<see cref="CanyonPass" />): starts replayed (their path reaches the chunk), and terrain voxels they carved.</summary>
        public long CanyonStarts, CanyonVoxels;

        /// <summary>The cave carver pass (<see cref="CaveCarverPass" />): caves replayed (their start lies within reach), and terrain voxels they carved.</summary>
        public long CarverCaves, CarverVoxels;

        /// <summary>The deep carver (DEC-574, the same pass): caves replayed and terrain voxels they carved.</summary>
        public long DeepCarverCaves, DeepCarverVoxels;

        /// <summary>
        ///     Starts whose path reaches the chunk and that ran the water test, of them shortened and dropped by water,
        ///     and the probes they read.
        /// </summary>
        public long CanyonWaterTests, CanyonShortened, CanyonDropped, CanyonProbes;

        /// <summary>The rock skin (<see cref="WaterSkinPass" />): chunks it ran on, ring corners it computed, carved voxels it turned back into terrain.</summary>
        public long SkinChunks, SkinCorners, SkinVoxels;

        /// <summary>The sea caves (<see cref="SeaCavePass" />): candidates tested, caves that reach the chunk, terrain voxels they flooded.</summary>
        public long SeaCaveCandidates, SeaCaves, SeaCaveVoxels;

        /// <summary>
        ///     The shaped sea caves: rooms listed for the chunk, voxels they and the ways inland opened, voxels of other caves the
        ///     seal of all sea caves turned to rock, and caves past the lists' end (never).
        /// </summary>
        public long SeaRooms, SeaRoomVoxels, SeaLinkVoxels, SeaCaveSealVoxels, SeaCaveOverflow;

        /// <summary>The voxels the sea caves' dress wrote (<see cref="Caves.SeaCaveDress" />): ground, and plants on it.</summary>
        public long SeaCaveGround, SeaCavePlants;

        /// <summary>The floor pools (<see cref="FloorPoolPass" />): candidates tested, pools dug (large ones among them), water voxels.</summary>
        public long PoolCandidates, Pools, LargePools, PoolVoxels;

        /// <summary>
        ///     The volcanoes' carves (<see cref="VolcanoCarvePass" />): lava tubes replayed and the node M they read, tube
        ///     pieces kept and those dropped for want of room, tube voxels carved; volcanoes whose chamber or pipe reach the
        ///     chunk, their chamber and pipe voxels, and the voxels their seal turned to rock.
        /// </summary>
        public long VolcanoTubes, TubePoints, TubeSegments, TubeOverflow, TubeVoxels, VolcanoDeep, ChamberVoxels, PipeVoxels, VolcanoSealVoxels;

        /// <summary>Voxels of the dolines' shafts (<see cref="DolineCarvePass" />).</summary>
        public long DolineVoxels;

        /// <summary>The cave highlights (<see cref="HighlightPass" />): their voxels, and those of other carvers that became rock beside them.</summary>
        public long HighlightVoxels, HighlightSealVoxels;

        /// <summary>The dripstone columns of the domes, per chunk that holds a part of one (<see cref="Geology.HighlightDress" />).</summary>
        public long HighlightColumns;

        /// <summary>The river stretches: chunks with one, water columns and voxels, and the rock put beside and under them.</summary>
        public long RiverChunks, RiverColumns, RiverVoxels, RiverSealVoxels, RiverDamVoxels, RiverHighlightColumns;

        /// <summary>The crystal voxels and clusters of the crystal caves.</summary>
        public long CrystalVoxels, CrystalClusters;

        /// <summary>Voxels of the next chunks asked for at the border (<see cref="SeamProbe" />).</summary>
        public long SeamQueries;

        /// <summary>The cave biomes (<see cref="Engine.Scripts.WorldGen.Caves.CaveBiomes" />): patch noise samples, and the chunk's cells that are not stone.</summary>
        public long BiomePatches, BiomeCells;

        /// <summary>The floor pools by the cave biome of their surface (<see cref="FloorPoolPass" />, DEC-581).</summary>
        public long PoolsStone, PoolsMossy, PoolsKarst, PoolsIce, PoolsVolcanic;

        /// <summary>
        ///     The rimstone terraces (<see cref="RimstonePass" />): candidates tested, chains built (of them the hot sinter
        ///     pools of volcanic caves), their basins and water voxels; the rim voxels the dressing wrote.
        /// </summary>
        public long RimstoneCandidates, Terraces, SinterTerraces, TerraceBasins, TerraceWater, RimVoxels;

        /// <summary>
        ///     The cave dressing (<see cref="Engine.Scripts.WorldGen.Caves.CaveDressing" />): rock hosts next to carved air it
        ///     tested, voxels its floor, ceiling and wall rows wrote, the pools' clay and ice voxels, and the rock swaps' voxels.
        /// </summary>
        public long DressCandidates, DressFloor, DressCeiling, DressWall, DressNearLava, DressLimeOres, PoolDressVoxels, SwapVoxels;

        /// <summary>
        ///     The cave decor (<see cref="Engine.Scripts.WorldGen.Caves.CaveDecor" />): columns, pairs of cones, clusters and
        ///     their pointed pieces; plants, glow-worm threads, snow drifts, column field and ash voxels; the face voxels rolled for a plant.
        /// </summary>
        public long SpeleoColumns, SpeleoPairs, SpeleoClusters, SpeleoPieces, CavePlants, GlowThreads, SnowDrifts, FieldColumns, AshVoxels, DecorCandidates;

        /// <summary>Counts a floor pool of <paramref name="biome" />.</summary>
        public void CountPool(Engine.Scripts.WorldGen.Caves.CaveBiome biome){
            switch (biome){
                case Engine.Scripts.WorldGen.Caves.CaveBiome.Mossy:
                    PoolsMossy++;
                    break;
                case Engine.Scripts.WorldGen.Caves.CaveBiome.Karst:
                    PoolsKarst++;
                    break;
                case Engine.Scripts.WorldGen.Caves.CaveBiome.Ice:
                    PoolsIce++;
                    break;
                case Engine.Scripts.WorldGen.Caves.CaveBiome.Volcanic:
                    PoolsVolcanic++;
                    break;
                default:
                    PoolsStone++;
                    break;
            }
        }

        public void Add(in CaveWorkCounters o){
            BiomePatches += o.BiomePatches;
            BiomeCells += o.BiomeCells;
            PoolsStone += o.PoolsStone;
            PoolsMossy += o.PoolsMossy;
            PoolsKarst += o.PoolsKarst;
            PoolsIce += o.PoolsIce;
            PoolsVolcanic += o.PoolsVolcanic;
            RimstoneCandidates += o.RimstoneCandidates;
            Terraces += o.Terraces;
            SinterTerraces += o.SinterTerraces;
            TerraceBasins += o.TerraceBasins;
            TerraceWater += o.TerraceWater;
            RimVoxels += o.RimVoxels;
            DressCandidates += o.DressCandidates;
            DressLimeOres += o.DressLimeOres;
            DressFloor += o.DressFloor;
            DressCeiling += o.DressCeiling;
            DressWall += o.DressWall;
            DressNearLava += o.DressNearLava;
            PoolDressVoxels += o.PoolDressVoxels;
            SwapVoxels += o.SwapVoxels;
            SpeleoColumns += o.SpeleoColumns;
            SpeleoPairs += o.SpeleoPairs;
            SpeleoClusters += o.SpeleoClusters;
            SpeleoPieces += o.SpeleoPieces;
            CavePlants += o.CavePlants;
            GlowThreads += o.GlowThreads;
            SnowDrifts += o.SnowDrifts;
            FieldColumns += o.FieldColumns;
            AshVoxels += o.AshVoxels;
            DecorCandidates += o.DecorCandidates;
            Blocks += o.Blocks;
            BlocksAfterBounds += o.BlocksAfterBounds;
            BlocksEvaluated += o.BlocksEvaluated;
            Corners += o.Corners;
            TerrainCorners += o.TerrainCorners;
            CarvedVoxels += o.CarvedVoxels;
            LavaVoxels += o.LavaVoxels;
            AquiferBlocks += o.AquiferBlocks;
            AquiferMaskBlocks += o.AquiferMaskBlocks;
            AquiferUniformBlocks += o.AquiferUniformBlocks;
            AquiferVoxelBlocks += o.AquiferVoxelBlocks;
            HaloBlocks += o.HaloBlocks;
            HaloCorners += o.HaloCorners;
            AquiferQuietBlocks += o.AquiferQuietBlocks;
            FloodedVoxels += o.FloodedVoxels;
            AquiferLavaVoxels += o.AquiferLavaVoxels;
            BarrierVoxels += o.BarrierVoxels;
            DriedVoxels += o.DriedVoxels;
            LavaSealedVoxels += o.LavaSealedVoxels;
            SealedVoxels += o.SealedVoxels;
            CanyonStarts += o.CanyonStarts;
            CanyonVoxels += o.CanyonVoxels;
            CarverCaves += o.CarverCaves;
            CarverVoxels += o.CarverVoxels;
            DeepCarverCaves += o.DeepCarverCaves;
            DeepCarverVoxels += o.DeepCarverVoxels;
            CanyonWaterTests += o.CanyonWaterTests;
            CanyonShortened += o.CanyonShortened;
            CanyonDropped += o.CanyonDropped;
            CanyonProbes += o.CanyonProbes;
            SkinChunks += o.SkinChunks;
            SkinCorners += o.SkinCorners;
            SkinVoxels += o.SkinVoxels;
            SeaCaveCandidates += o.SeaCaveCandidates;
            SeaCaves += o.SeaCaves;
            SeaCaveVoxels += o.SeaCaveVoxels;
            SeaRooms += o.SeaRooms;
            SeaRoomVoxels += o.SeaRoomVoxels;
            SeaLinkVoxels += o.SeaLinkVoxels;
            SeaCaveSealVoxels += o.SeaCaveSealVoxels;
            SeaCaveOverflow += o.SeaCaveOverflow;
            SeaCaveGround += o.SeaCaveGround;
            SeaCavePlants += o.SeaCavePlants;
            PoolCandidates += o.PoolCandidates;
            Pools += o.Pools;
            LargePools += o.LargePools;
            PoolVoxels += o.PoolVoxels;
            VolcanoTubes += o.VolcanoTubes;
            TubePoints += o.TubePoints;
            TubeSegments += o.TubeSegments;
            TubeOverflow += o.TubeOverflow;
            TubeVoxels += o.TubeVoxels;
            DolineVoxels += o.DolineVoxels;
            HighlightVoxels += o.HighlightVoxels;
            HighlightSealVoxels += o.HighlightSealVoxels;
            HighlightColumns += o.HighlightColumns;
            RiverChunks += o.RiverChunks;
            RiverColumns += o.RiverColumns;
            RiverVoxels += o.RiverVoxels;
            RiverSealVoxels += o.RiverSealVoxels;
            RiverDamVoxels += o.RiverDamVoxels;
            RiverHighlightColumns += o.RiverHighlightColumns;
            CrystalVoxels += o.CrystalVoxels;
            CrystalClusters += o.CrystalClusters;
            SeamQueries += o.SeamQueries;
            VolcanoDeep += o.VolcanoDeep;
            ChamberVoxels += o.ChamberVoxels;
            PipeVoxels += o.PipeVoxels;
            VolcanoSealVoxels += o.VolcanoSealVoxels;
        }

        public override string ToString(){
            return $"caves: blocks {Blocks} → {BlocksAfterBounds} → {BlocksEvaluated} evaluated, corners {Corners} (terrain {TerrainCorners}), carved {CarvedVoxels} (lava {LavaVoxels}); " +
                   $"aquifer: blocks {AquiferBlocks} (quiet {AquiferQuietBlocks}), substance blocks {AquiferMaskBlocks} (uniform {AquiferUniformBlocks}, " +
                   $"per voxel {AquiferVoxelBlocks}), halo {HaloBlocks} blocks {HaloCorners} corners; water {FloodedVoxels}, lava {AquiferLavaVoxels}, " +
                   $"barrier {BarrierVoxels}, dried {DriedVoxels}, lava sealed {LavaSealedVoxels}, sealed {SealedVoxels}; canyons {CanyonStarts} carved {CanyonVoxels} " +
                   $"(water tests {CanyonWaterTests}, shortened {CanyonShortened}, dropped {CanyonDropped}, probes {CanyonProbes}); " +
                   $"skin: chunks {SkinChunks}, ring corners {SkinCorners}, voxels {SkinVoxels}; " +
                   $"sea caves: candidates {SeaCaveCandidates}, caves {SeaCaves}, voxels {SeaCaveVoxels}, rooms {SeaRooms}, voxels {SeaRoomVoxels}, links {SeaLinkVoxels}, sealed {SeaCaveSealVoxels}, dress {SeaCaveGround}, plants {SeaCavePlants}; " +
                   $"floor pools: candidates {PoolCandidates}, pools {Pools} (large {LargePools}), voxels {PoolVoxels}; carver caves {CarverCaves} carved {CarverVoxels}, deep {DeepCarverCaves} carved {DeepCarverVoxels}; " +
                   $"volcano tubes {VolcanoTubes} (points {TubePoints}, pieces {TubeSegments}, overflow {TubeOverflow}) carved {TubeVoxels}, " +
                   $"chambers and pipes {VolcanoDeep}: chamber {ChamberVoxels}, pipe {PipeVoxels}, sealed {VolcanoSealVoxels}; doline shafts {DolineVoxels}; highlights {HighlightVoxels}, sealed {HighlightSealVoxels}, columns {HighlightColumns}; " +
                   $"pools by biome {PoolsStone}/{PoolsMossy}/{PoolsKarst}/{PoolsIce}/{PoolsVolcanic}; rimstone: candidates {RimstoneCandidates}, " +
                   $"terraces {Terraces} (sinter {SinterTerraces}), basins {TerraceBasins}, water {TerraceWater}, rims {RimVoxels}; dressing: candidates {DressCandidates}, " +
                   $"floor {DressFloor}, ceiling {DressCeiling}, wall {DressWall} (near lava {DressNearLava}), limestone ores {DressLimeOres}, pools {PoolDressVoxels}, swaps {SwapVoxels}";
        }
    }

    /// <summary>
    ///     P4's caves (§10): carves cave_density ≤ 0 out of the terrain the terrain pass classified, as
    ///     <see cref="DensityChunkBuffers.Solid" /> 2 (air) and 3 (lava at y ≤ the lava level), never at y ≤ 2 and never
    ///     water; the aquifer (<see cref="AquiferPass" />) then decides the carved air above the lava level. Work is skipped block by block: a first interval run of the voxel program per cell
    ///     column (markers at their global bounds) drops the blocks no cave term can carve and names the markers each
    ///     remaining block needs; only those markers' corners are computed, in the blocks' layers; a second interval
    ///     run with the corner ranges drops more; the voxel program runs on the rest. A marker a block does not need
    ///     feeds every term that reads it a value above 0 whatever it is, so its midpoint stands in for it and the
    ///     carving is exactly the full-lattice one (§5.4). cave_density may read the terrain marker through the
    ///     density cover (<see cref="GraphOutputs.CaveCover" />, AD-64): where the cover's guard is surely 1 the cover
    ///     is 1 whatever the terrain density, so those blocks need no terrain corners; the others reuse the terrain
    ///     pass's corners and compute only the layers below its window.
    /// </summary>
    public static unsafe class CavePass{
        private const int Lanes = GraphLimits.MaxLanes;
        private const int Blocks = DensityLayout.BlocksPerColumn;

        /// <summary>BlockNeeds bit of a block some cave term may carve.</summary>
        private const uint Candidate = 1u << 31;

        /// <summary>Caves never carve at or below this y (the bedrock layers, §10.1).</summary>
        public const int FloorY = 2;

        /// <summary><see cref="DensityChunkBuffers.Solid" /> class of a carved voxel the aquifer flooded: water (<see cref="AquiferPass" />).</summary>
        public const byte Flooded = 4;

        internal static void Run<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int lavaLevel,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (!terrain.HasCaves) return;
            UnsafeUtility.MemClear(b.CarvedBlocks, DensityLayout.CellColumns * DensityLayout.CellColumns * Blocks);
            const int cells = DensityLayout.CellColumns;
            const int corners = DensityLayout.CornerColumns;
            GraphData graph = terrain.Graph;
            GraphProgram program = code.Programs[graph.VoxelProgram];
            int markers = graph.MarkerCount;
            int topBlock = math.min(Blocks - 1, (int)math.floor(terrain.SlideEnd / DensityLayout.BlockHeight));
            int terms = terrain.TermInstructions.Length;
            // The watched instructions, ascending and each once: the terms, the cover guard's input and the cover lerp's far
            // operand (rows termRow, guardRow, farRow).
            int* watch = stackalloc int[DensityTerrainGraph.MaxTerms + 2];
            int* termRow = stackalloc int[DensityTerrainGraph.MaxTerms];
            uint* termMarkers = stackalloc uint[DensityTerrainGraph.MaxTerms];
            int watched = 0;
            for (int t = 0; t < terms; t++){
                termRow[t] = Watch(watch, ref watched, terrain.TermInstructions[t]);
                termMarkers[t] = terrain.TermMarkers[t];
            }

            int guardRow = terrain.CoverGuard >= 0 ? Watch(watch, ref watched, terrain.CoverGuard) : -1;
            int farRow = terrain.CoverTerm >= 0 ? Watch(watch, ref watched, terrain.CoverFar) : -1;
            for (int t = 0; t < terms; t++) termRow[t] = Row(watch, watched, terrain.TermInstructions[t]);
            if (guardRow >= 0) guardRow = Row(watch, watched, terrain.CoverGuard);
            if (farRow >= 0) farRow = Row(watch, watched, terrain.CoverFar);
            uint terrainBit = 1u << terrain.Marker;

            // Pass 1: per cell column, the terrain blocks some term may carve and the markers they need.
            uint any = 0;
            int candidates = 0;
            for (int cell = 0; cell < cells * cells; cell++){
                uint* needs = b.BlockNeeds + cell * Blocks;
                byte* state = b.BlockState + cell * Blocks;
                UnsafeUtility.MemClear(needs, Blocks * sizeof(uint));
                int n = 0;
                for (int k = 0; k <= topBlock; k++)
                    if (state[k] != 0)
                        b.CaveLanes[n++] = k;
                if (n == 0) continue;
                counters.Caves.Blocks += n;
                if (terms == 0){
                    // The output is an input passed through (a marker or a lattice value): no instruction to watch, so
                    // every block is a candidate that needs all the output's markers; pass 2 bounds the output itself.
                    for (int i = 0; i < n; i++) needs[b.CaveLanes[i]] = terrain.CaveMarkers | Candidate;
                    any |= terrain.CaveMarkers;
                    candidates += n;
                    continue;
                }

                FillIntervals(terrain, code, program, chunk, cell, n, ref b, 0u);
                GraphIntervals.Run(program, code.Instructions, code.Entries, code.Octaves, code.Points, b.IntervalLo, b.IntervalHi, n, watch, watched, b.Watched);
                for (int i = 0; i < n; i++){
                    uint mask = 0;
                    bool carve = false;
                    for (int t = 0; t < terms; t++)
                        if (b.Watched[termRow[t] * Lanes + i] <= 0f){
                            // The cover lerp lies between its near term and far: with far above 0 it carves only where
                            // near carves, so its terrain corners are not needed (the near term's markers still are).
                            uint m = termMarkers[t];
                            if (t == terrain.CoverTerm && b.Watched[farRow * Lanes + i] > 0f) m &= ~terrainBit;
                            mask |= m;
                            carve = true;
                        }

                    if (!carve) continue;
                    // Under the guard the cover is 1 whatever the terrain density (AD-64): the block needs no terrain corners.
                    // The low bound lies below every value of the block and the guard's map rises, so the test is exact.
                    if (guardRow >= 0 && (b.Watched[guardRow * Lanes + i] - terrain.CoverGuardFrom) * terrain.CoverGuardScale >= 1f) mask &= ~terrainBit;
                    needs[b.CaveLanes[i]] = mask | Candidate;
                    any |= mask;
                    candidates++;
                }
            }

            counters.Caves.BlocksAfterBounds += candidates;
            if (candidates == 0) return;

            // The needed corner layers per marker and corner column: the union over the adjacent cells' blocks.
            for (int m = 0; m < markers; m++){
                if ((any & (1u << m)) == 0) continue;
                int perBlock = DensityLayout.BlockHeight / graph.MarkerCellHeights[m];
                int* low = b.MarkerNeedLow + m * corners * corners, high = b.MarkerNeedHigh + m * corners * corners;
                for (int c = 0; c < corners * corners; c++){
                    low[c] = int.MaxValue;
                    high[c] = -1;
                }

                for (int bz = 0; bz < cells; bz++)
                for (int bx = 0; bx < cells; bx++){
                    uint* needs = b.BlockNeeds + (bz * cells + bx) * Blocks;
                    int first = -1, last = -1;
                    for (int k = 0; k <= topBlock; k++)
                        if ((needs[k] & (1u << m)) != 0){
                            if (first < 0) first = k;
                            last = k;
                        }

                    if (first < 0) continue;
                    int lo = first * perBlock, hi = (last + 1) * perBlock;
                    int c00 = bz * corners + bx;
                    Need(low, high, c00, lo, hi);
                    Need(low, high, c00 + 1, lo, hi);
                    Need(low, high, c00 + corners, lo, hi);
                    Need(low, high, c00 + corners + 1, lo, hi);
                }

                RunMarker(programs, terrain, code, seed, chunk, m, ref b, ref counters);
            }

            // Pass 2 and the voxels, per cell column. The 16 values of each lattice input over a cell column, by input.
            float4* flat = stackalloc float4[GraphLimits.MaxRegisters * 4];
            for (int cell = 0; cell < cells * cells; cell++){
                uint* needs = b.BlockNeeds + cell * Blocks;
                int n = 0;
                for (int k = 0; k <= topBlock; k++)
                    if ((needs[k] & Candidate) != 0)
                        b.CaveLanes[n++] = k;
                if (n == 0) continue;
                FillIntervals(terrain, code, program, chunk, cell, n, ref b, any);
                GraphIntervals.Run(program, code.Instructions, code.Entries, code.Octaves, code.Points, b.IntervalLo, b.IntervalHi, n, null, 0, null);
                float* output = b.IntervalLo + terrain.CaveRegister * Lanes;
                int kept = 0;
                for (int i = 0; i < n; i++)
                    if (output[i] <= 0f)
                        b.CaveLanes[kept++] = b.CaveLanes[i];
                if (kept == 0) continue;
                Voxels(programs, terrain, code, program, seed, chunk, cell, kept, lavaLevel, flat, ref b, ref counters);
            }
        }

        /// <summary>Inserts instruction <paramref name="ins" /> into the ascending watch list (once); returns its row at that moment.</summary>
        private static int Watch(int* watch, ref int count, int ins){
            int at = 0;
            while (at < count && watch[at] < ins) at++;
            if (at < count && watch[at] == ins) return at;
            for (int k = count; k > at; k--) watch[k] = watch[k - 1];
            watch[at] = ins;
            count++;
            return at;
        }

        private static int Row(int* watch, int count, int ins){
            for (int k = 0; k < count; k++)
                if (watch[k] == ins)
                    return k;
            return -1;
        }

        private static void Need(int* low, int* high, int c, int lo, int hi){
            low[c] = math.min(low[c], lo);
            high[c] = math.max(high[c], hi);
        }

        /// <summary>
        ///     The input intervals of the voxel program for the blocks in <see cref="DensityChunkBuffers.CaveLanes" />
        ///     (lane i = block CaveLanes[i]) of one cell column: x, y, z of the block, the hull of each lattice value's four
        ///     corners (the bilinear values lie inside), each marker in <paramref name="corner" /> the hull of its block's
        ///     corners (the trilinear values lie inside) where the block needs it, else its global bound.
        /// </summary>
        private static void FillIntervals(in DensityTerrainGraph terrain, in GraphCode code, in GraphProgram program, int2 chunk, int cell, int n,
            ref DensityChunkBuffers b, uint corner){
            const int cells = DensityLayout.CellColumns;
            const int corners = DensityLayout.CornerColumns;
            const int size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.ChunkLatticeOffset;
            const int stride = DensityLayout.MaxLayers;
            int bx = cell % cells, bz = cell / cells;
            int padded = (n + 3) & ~3;
            float* lo = b.IntervalLo, hi = b.IntervalHi;
            float x0 = chunk.x + 4 * bx, z0 = chunk.y + 4 * bz;
            uint* needs = b.BlockNeeds + cell * Blocks;
            for (int i = 0; i < padded; i++){
                int k = b.CaveLanes[math.min(i, n - 1)];
                lo[i] = x0;
                hi[i] = x0 + 3f;
                lo[Lanes + i] = k * DensityLayout.BlockHeight;
                hi[Lanes + i] = k * DensityLayout.BlockHeight + DensityLayout.BlockHeight - 1;
                lo[2 * Lanes + i] = z0;
                hi[2 * Lanes + i] = z0 + 3f;
            }

            int l00 = (offset + bz) * size + offset + bx;
            for (int s = 0; s < program.InputCount; s++){
                GraphSlot slot = code.Slots[program.InputStart + s];
                float* rl = lo + slot.Register * Lanes, rh = hi + slot.Register * Lanes;
                if (slot.Source == GraphSlotSource.Lattice){
                    float* v = b.Lattice + slot.Slot * size * size + l00;
                    float vl = math.min(math.min(v[0], v[1]), math.min(v[size], v[size + 1]));
                    float vh = math.max(math.max(v[0], v[1]), math.max(v[size], v[size + 1]));
                    for (int i = 0; i < padded; i++){
                        rl[i] = vl;
                        rh[i] = vh;
                    }

                    continue;
                }

                int m = slot.Slot;
                GraphBounds bound = terrain.Graph.MarkerBounds[m];
                if ((corner & (1u << m)) == 0){
                    for (int i = 0; i < padded; i++){
                        rl[i] = bound.Min;
                        rh[i] = bound.Max;
                    }

                    continue;
                }

                int perBlock = DensityLayout.BlockHeight / terrain.Graph.MarkerCellHeights[m];
                float* c00 = b.MarkerCorners + (m * corners * corners + bz * corners + bx) * stride;
                float* c10 = c00 + stride, c01 = c00 + corners * stride, c11 = c01 + stride;
                for (int i = 0; i < padded; i++){
                    int k = b.CaveLanes[math.min(i, n - 1)];
                    if ((needs[k] & (1u << m)) == 0){
                        rl[i] = bound.Min;
                        rh[i] = bound.Max;
                        continue;
                    }

                    float4 l = float.PositiveInfinity, h = float.NegativeInfinity;
                    for (int j = k * perBlock; j <= (k + 1) * perBlock; j++){
                        float4 c = new(c00[j], c10[j], c01[j], c11[j]);
                        l = math.min(l, c);
                        h = math.max(h, c);
                    }

                    rl[i] = math.cmin(l);
                    rh[i] = math.cmax(h);
                }
            }
        }

        /// <summary>Marker <paramref name="m" />'s corner program on its needed layers of every corner column (slices of at most 128 layers).</summary>
        private static void RunMarker<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int m,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int corners = DensityLayout.CornerColumns;
            int index = terrain.Graph.MarkerPrograms[m];
            GraphProgram program = code.Programs[index];
            int h = terrain.Graph.MarkerCellHeights[m];
            int register = -1;
            for (int o = 0; o < program.OutputCount; o++){
                GraphSlot s = code.Slots[program.OutputStart + o];
                if (s.Slot == m) register = s.Register;
            }

            bool own = m == terrain.Marker;
            long before = counters.Caves.Corners;
            for (int cz = 0; cz < corners; cz++)
            for (int cx = 0; cx < corners; cx++){
                int c = cz * corners + cx;
                int low = b.MarkerNeedLow[m * corners * corners + c], high = b.MarkerNeedHigh[m * corners * corners + c];
                if (high < low) continue;
                float* to = b.MarkerCorners + (m * corners * corners + c) * DensityLayout.MaxLayers;
                if (own){
                    // The terrain marker: the layers the terrain pass computed are copied (the same program on the same
                    // inputs); only those below or above them are computed here.
                    int tl = math.max(low, b.NeedLow[c]), th = math.min(high, b.NeedHigh[c]);
                    if (tl <= th){
                        float* from = b.Corners + c * DensityLayout.MaxLayers;
                        for (int j = tl; j <= th; j++) to[j] = from[j];
                        MarkerSpan(programs, code, seed, chunk, index, register, h, cx, cz, low, tl - 1, to, ref b, ref counters);
                        MarkerSpan(programs, code, seed, chunk, index, register, h, cx, cz, th + 1, high, to, ref b, ref counters);
                        continue;
                    }
                }

                MarkerSpan(programs, code, seed, chunk, index, register, h, cx, cz, low, high, to, ref b, ref counters);
            }

            if (own) counters.Caves.TerrainCorners += counters.Caves.Corners - before;
        }

        /// <summary>Layers <paramref name="low" /> … <paramref name="high" /> of one corner column with a marker's corner program, into <paramref name="to" />.</summary>
        private static void MarkerSpan<TPrograms>(TPrograms programs, in GraphCode code, uint seed, int2 chunk, int index, int register, int h, int cx, int cz,
            int low, int high, float* to, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (high < low) return;
            const int size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.ChunkLatticeOffset;
            GraphProgram program = code.Programs[index];
            float* registers = b.Registers;
            float wx = chunk.x + 4 * cx, wz = chunk.y + 4 * cz;
            int l = (offset + cz) * size + offset + cx;
            for (int lo = low; lo <= high; lo += Lanes){
                int n = math.min(high - lo + 1, Lanes);
                int padded = (n + 3) & ~3;
                for (int i = 0; i < padded; i++){
                    registers[i] = wx;
                    registers[Lanes + i] = (lo + math.min(i, n - 1)) * h;
                    registers[2 * Lanes + i] = wz;
                }

                for (int i = 0; i < program.InputCount; i++){
                    GraphSlot s = code.Slots[program.InputStart + i];
                    float v = b.Lattice[s.Slot * size * size + l];
                    float* row = registers + s.Register * Lanes;
                    for (int k = 0; k < padded; k++) row[k] = v;
                }

                programs.Run(index, code, registers, b.Scratch, n, seed, ref counters.Graph);
                float* from = registers + register * Lanes;
                for (int i = 0; i < n; i++) to[lo + i] = from[i];
                counters.Graph.Corners += n;
                counters.Caves.Corners += n;
            }
        }

        /// <summary>The voxel program on the kept blocks of one cell column, then the carving (§9.1).</summary>
        private static void Voxels<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in GraphProgram program, uint seed,
            int2 chunk, int cell, int n, int lavaLevel, float4* flat, ref DensityChunkBuffers b, ref DensityWorkCounters counters)
            where TPrograms : struct, IGraphPrograms{
            const int cells = DensityLayout.CellColumns;
            const int corners = DensityLayout.CornerColumns;
            const int size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.ChunkLatticeOffset;
            const int stride = DensityLayout.MaxLayers;
            const int height = DensityLayout.Height;
            int bx = cell % cells, bz = cell / cells;
            float* registers = b.Registers;
            uint* needs = b.BlockNeeds + cell * Blocks;
            int l00 = (offset + bz) * size + offset + bx;
            for (int lane = 0; lane < Lanes; lane++){
                registers[lane] = chunk.x + bx * 4 + (lane & 3);
                registers[2 * Lanes + lane] = chunk.y + bz * 4 + ((lane >> 2) & 3);
            }

            // A lattice value does not change with y: the same bilinear values as the reference (GraphRegionJob), once per
            // cell column. The program writes over its input rows, so every block gets its own copy.
            for (int s = 0; s < program.InputCount; s++){
                GraphSlot slot = code.Slots[program.InputStart + s];
                if (slot.Source != GraphSlotSource.Lattice) continue;
                float* v = b.Lattice + slot.Slot * size * size + l00;
                GraphInterpolation.Bilinear(v[0], v[1], v[size], v[size + 1], (float*)(flat + s * 4));
            }

            byte* carved = b.CarvedBlocks + cell * Blocks;
            for (int i = 0; i < n; i++){
                int k = b.CaveLanes[i];
                int baseY = k * DensityLayout.BlockHeight;
                for (int lane = 0; lane < Lanes; lane++) registers[Lanes + lane] = baseY + (lane >> 4);
                for (int s = 0; s < program.InputCount; s++){
                    GraphSlot slot = code.Slots[program.InputStart + s];
                    float* row = registers + slot.Register * Lanes;
                    if (slot.Source == GraphSlotSource.Lattice){
                        // Lane = ly · 16 + lz · 4 + lx.
                        float4* c = flat + s * 4;
                        for (int q = 0; q < Lanes / 4; q++) ((float4*)row)[q] = c[q & 3];
                        continue;
                    }

                    int m = slot.Slot;
                    if ((needs[k] & (1u << m)) == 0){
                        GraphBounds bound = terrain.Graph.MarkerBounds[m];
                        float mid = 0.5f * (bound.Min + bound.Max);
                        for (int q = 0; q < Lanes / 4; q++) ((float4*)row)[q] = mid;
                        continue;
                    }

                    float* c00 = b.MarkerCorners + (m * corners * corners + bz * corners + bx) * stride;
                    float* c10 = c00 + stride, c01 = c00 + corners * stride, c11 = c01 + stride;
                    if (terrain.Graph.MarkerCellHeights[m] == 4) GraphInterpolation.Trilinear(c00, c10, c01, c11, 4, baseY, row);
                    else GraphInterpolation.Trilinear(c00, c10, c01, c11, 8, baseY, row);
                    counters.Graph.InterpolatedValues += Lanes;
                }

                programs.Run(terrain.Graph.VoxelProgram, code, registers, b.Scratch, Lanes, seed, ref counters.Graph);
                counters.Graph.Voxels += Lanes;
                counters.Graph.Cells++;
                counters.Caves.BlocksEvaluated++;

                float* cave = registers + terrain.CaveRegister * Lanes;
                bool any = false;
                for (int ly = math.max(0, FloorY + 1 - baseY); ly < DensityLayout.BlockHeight; ly++){
                    // The layer's 16 columns as bits (vz · 4 + vx). Only a value over 0 leaves the rock.
                    float4* c = (float4*)cave + ly * 4;
                    uint open = (uint)(math.bitmask(!(c[0] > 0f)) | math.bitmask(!(c[1] > 0f)) << 4 | math.bitmask(!(c[2] > 0f)) << 8 | math.bitmask(!(c[3] > 0f)) << 12);
                    if (open == 0) continue;
                    int y = baseY + ly;
                    bool lava = y <= lavaLevel;
                    for (; open != 0; open &= open - 1){
                        int at = math.tzcnt(open);
                        byte* voxel = b.Solid + ((bx * 4 + (at & 3)) * DensityLayout.ChunkSize + bz * 4 + (at >> 2)) * height + y;
                        if (*voxel != 1) continue;
                        *voxel = lava ? (byte)3 : (byte)2;
                        b.CutCells[cell] = 1;
                        if (lava) counters.Caves.LavaVoxels++;
                        else{
                            counters.Caves.CarvedVoxels++;
                            any = true;
                        }
                    }
                }

                if (any) carved[k] = 1;
            }
        }
    }
}
