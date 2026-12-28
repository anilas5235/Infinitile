using System;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Graph;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>Sizes of the density passes for one chunk of 32 × <see cref="GraphLimits.WorldHeight" /> × 32 (32 × 512 × 32).</summary>
    public static class DensityLayout{
        public const int ChunkSize = 32;
        public const int Height = GraphLimits.WorldHeight;

        /// <summary>Horizontal cell size and lattice stride.</summary>
        public const int CellXZ = GraphLimits.LatticeStride;

        /// <summary>Height of a voxel block (the unit of the uniform test): one cell of height 8, two of height 4.</summary>
        public const int BlockHeight = GraphLimits.CellBlockHeight;

        public const int BlocksPerColumn = Height / BlockHeight;

        /// <summary>Corner columns along x and z of a chunk.</summary>
        public const int CornerColumns = ChunkSize / CellXZ + 1;

        /// <summary>Cell columns along x and z of a chunk.</summary>
        public const int CellColumns = ChunkSize / CellXZ;

        /// <summary>Most corner layers of a corner column (cell height 4).</summary>
        public const int MaxLayers = Height / 4 + 1;

        /// <summary>Blocks the lattice reaches before the chunk on x and z: the padded lattice covers chunk ± 31 (§2.2).</summary>
        public const int Padding = 32;

        /// <summary>Lattice points along x and z of the padded lattice: 25.</summary>
        public const int LatticeSize = (ChunkSize + 2 * Padding) / CellXZ + 1;

        /// <summary>Lattice index of the chunk's first corner column.</summary>
        public const int ChunkLatticeOffset = Padding / CellXZ;

        public const int Voxels = ChunkSize * Height * ChunkSize;
        public const int Columns = ChunkSize * ChunkSize;

        /// <summary>
        ///     Columns the biome passes reach before the chunk on x and z (P2, §6): the whole padded lattice, so the flora
        ///     ring's columns (chunk ± <see cref="FloraRing" />) read the hard biome of every tap of their blend kernel.
        /// </summary>
        public const int BiomePadding = Padding;

        /// <summary>Columns of the flora ring around the chunk whose blend and ground the flora decisions read (§11.4).</summary>
        public const int FloraRing = 16;

        /// <summary>
        ///     The blend kernel's largest radius plus one (R = 16, §12): a ring column's kernel stays inside the padded biome
        ///     map, so the scheduler refuses wider kernels.
        /// </summary>
        public const int BlendPadding = BiomePadding - FloraRing;

        /// <summary>Columns along x and z of the padded biome map: 96.</summary>
        public const int BiomeSpan = ChunkSize + 2 * BiomePadding;

        /// <summary>Lattice points along x and z of the padded biome map: 25.</summary>
        public const int BiomeLattice = BiomeSpan / CellXZ + 1;

        /// <summary>Lattice index of the biome map's first corner column.</summary>
        public const int BiomeLatticeOffset = (Padding - BiomePadding) / CellXZ;

        /// <summary>Cells along x and z of the padded biome map: 24.</summary>
        public const int BiomeCells = BiomeSpan / CellXZ;

        /// <summary>
        ///     The y of the wetness test and of the ice test (AD-08, AD-40): the top water layer, one under the water
        ///     level (water fills y &lt; <paramref name="waterLevel" />).
        /// </summary>
        public static int WetnessY(int waterLevel){
            return waterLevel - 1;
        }
    }

    /// <summary>
    ///     Scratch of the density passes for one chunk, allocated once per chunk (§2) and reused by every
    ///     pass. <see cref="Solid" /> is [x][z][y] (y contiguous, as the chunk's voxel buffer): 0 open (water or air),
    ///     1 terrain, and after the cave pass 2 carved air, 3 carved lava, after the aquifer 4 flooded (water,
    ///     <see cref="AquiferPass" />); non-zero is
    ///     where the terrain density is above 0.
    /// </summary>
    public unsafe struct DensityChunkBuffers : IDisposable{
        public float* Registers, Scratch;

        /// <summary>
        ///     [value][lz][lx] on the padded lattice, NaN in a value the chunk's program leaves out
        ///     (<see cref="GraphOutputInfo.InChunkLattice" />); the last plane is the unfeatured surface of a chunk with a feature
        ///     (<see cref="GraphData.NeutralSurface" />).
        /// </summary>
        public float* Lattice;

        /// <summary>Δup and Δdown per lattice point.</summary>
        public float* DeltaUp, DeltaDown;

        /// <summary>
        ///     [lz][lx] on the padded lattice: the unfeatured surface's slope over 8 blocks (<see cref="GraphInputs.Slope" />,
        ///     AD-266), 0 when the graph does not read it.
        /// </summary>
        public float* SurfaceSlope;

        /// <summary>[corner column (z · 9 + x)][layer] of the terrain marker.</summary>
        public float* Corners;

        /// <summary>Own corner-layer range per corner column (outside: the sign of the bounds), and the computed range.</summary>
        public int* OwnLow, OwnHigh, NeedLow, NeedHigh;

        /// <summary>First and last block of each cell column that the ranges leave open.</summary>
        public int* FirstOpen, LastOpen;

        public byte* Solid;

        /// <summary>Top terrain voxel per column (x · 32 + z), −1 when the column has none (§5.6).</summary>
        public short* Heightmap;

        /// <summary>128 interpolated values of one block.</summary>
        public float* Block;

        /// <summary>[z][x] over the padded biome map (96²): the hard biome (after the dry-column rule) and the wet flag.</summary>
        public byte* Hard, Wet;

        /// <summary>The padded wet flags in cells of 2 × 2 columns: a row of bits per cell row, which have a wet column (<see cref="SurfacePass.WetRows" />).</summary>
        public ulong* WetRows;

        /// <summary>[z][x] over the same cells: how many of the four columns are wet.</summary>
        public byte* WetCells;

        /// <summary>1 when P3 found one biome on the whole padded map (and built no edge tables).</summary>
        public int BlendOneBiome;

        /// <summary>[lz][lx] over the biome lattice (25²): 0 surely dry, 1 surely wet, 2 undecided; 3 when its layers are computed.</summary>
        public byte* PointState;

        /// <summary>[lz][lx][2]: the terrain marker at the two corner layers around the wetness y.</summary>
        public float* WetLayers;

        /// <summary>Per chunk column (x · 32 + z): the surface-source biome (§12, AD-25).</summary>
        public byte* Surface;

        /// <summary>Per chunk column: the 4 largest blend weights' biomes (255 unused, by id) and weights (Σ 1).</summary>
        public int4* BlendBiomes;

        public float4* BlendWeights;

        /// <summary>The blend's per-biome sums (256) and the ids it touched.</summary>
        public float* BlendSums;

        public byte* Touched;

        /// <summary>Summed-area tables of the biome map's x and z edges, 65², for the uniform-window test.</summary>
        public int* EdgesX, EdgesZ;

        /// <summary>Per chunk column (z · 32 + x): the border threshold of the surface pick.</summary>
        public float* Border;

        /// <summary>[column output][z · 32 + x]: the graph's per-column outputs on the chunk's columns (<see cref="DensityPasses.ColumnOutputs{TPrograms}" />).</summary>
        public float* ColumnValues;

        /// <summary>[cell column][block]: 0 all air, 1 all terrain, 2 mixed, after the terrain's classification. A block of 1 holds no terrain air or water up to the aquifer pass.</summary>
        public byte* BlockState;

        /// <summary>[marker][corner column][layer]: the corners of the markers the cave terms read (<see cref="CavePass" />).</summary>
        public float* MarkerCorners;

        /// <summary>[marker][corner column]: the layer range the cave pass computes.</summary>
        public int* MarkerNeedLow, MarkerNeedHigh;

        /// <summary>[cell column][block]: the markers whose cave terms may reach 0 in the block (from the global bounds).</summary>
        public uint* BlockNeeds;

        /// <summary>Lows and highs of the interval interpreter, and the watched lows (<see cref="DensityTerrainGraph.MaxTerms" /> term rows, the cover guard and the cover lerp's far operand).</summary>
        public float* IntervalLo, IntervalHi, Watched;

        /// <summary>The blocks of one interval run (lane → block).</summary>
        public int* CaveLanes;

        /// <summary>[cell column][block]: 1 where the cave pass carved air (<see cref="CavePass" />), the aquifer's work list.</summary>
        public byte* CarvedBlocks;

        /// <summary>
        ///     [cell column]: 1 where any pass carved a voxel (air, lava, later water or seal rock), so the surface pass's
        ///     cut (<see cref="SurfacePass" />) visits only those columns. Cleared by <see cref="DensityChunk" /> before the caves.
        /// </summary>
        public byte* CutCells;

        /// <summary>
        ///     [column (x · 32 + z)][y / 64]: a bit per voxel where its carve state (<see cref="Solid" /> 2, 3 or 4) differs from
        ///     the raw carve of the carvers (the cave density, the cave carver, the canyons, the sea caves), because the rock
        ///     skin or the seal refilled it or a floor pool dug into rock. The flora's carved test reads the raw carve
        ///     (<see cref="RawCarved" />). Valid only while <see cref="CarveFlipAny" /> is set; cleared on the first flip.
        /// </summary>
        public ulong* CarveFlip;

        public int CarveFlipAny;

        /// <summary>Words of <see cref="CarveFlip" /> per column.</summary>
        public const int CarveFlipWords = DensityLayout.Height / 64;

        /// <summary>Records that voxel (x, y, z) of the chunk changes from <paramref name="old" /> to <paramref name="now" />.</summary>
        public void TrackCarve(int x, int y, int z, byte old, byte now){
            if (old >= 2 == now >= 2) return;
            if (CarveFlipAny == 0){
                UnsafeUtility.MemClear(CarveFlip, DensityLayout.Columns * CarveFlipWords * sizeof(ulong));
                CarveFlipAny = 1;
            }

            CarveFlip[(x * DensityLayout.ChunkSize + z) * CarveFlipWords + (y >> 6)] ^= 1ul << (y & 63);
        }

        /// <summary>Records that voxel (x, y, z) of the chunk has the carve state of the raw carve again.</summary>
        public void ClearCarveFlip(int x, int y, int z){
            if (CarveFlipAny != 0) CarveFlip[(x * DensityLayout.ChunkSize + z) * CarveFlipWords + (y >> 6)] &= ~(1ul << (y & 63));
        }

        /// <summary>Whether the carvers carved voxel (x, y, z) of the chunk, before the skin, the seal and the pools.</summary>
        public readonly bool RawCarved(int x, int y, int z){
            bool carved = Solid[(x * DensityLayout.ChunkSize + z) * DensityLayout.Height + y] >= 2;
            if (CarveFlipAny == 0) return carved;
            return carved != ((CarveFlip[(x * DensityLayout.ChunkSize + z) * CarveFlipWords + (y >> 6)] >> (y & 63) & 1ul) != 0);
        }

        /// <summary>
        ///     The aquifer (<see cref="AquiferPass" />): its cell table (centre and kind, level, barrier noise), the substance
        ///     masks of the blocks around the chunk with their done flags, and the halo's open blocks, done flags, terrain
        ///     masks and corners.
        /// </summary>
        public int4* AquiferCells;

        public int* AquiferLevels;

        /// <summary>Per block column of the aquifer region: the lowest y of the dry band under the surface.</summary>
        public int* AquiferCaps;

        public float* AquiferBarrierNoise;
        public ulong* AquiferMasks;
        public byte* AquiferBlockDone;
        public int* HaloFirst, HaloLast;
        public byte* HaloDone;
        public ulong* HaloMasks;
        public float* HaloCorners;

        /// <summary>
        ///     The rock skin (<see cref="WaterSkinPass" />): the own and needed layers and the corners of the ring's corner
        ///     columns, the open blocks of the ring's cell columns, the water grid of one slab and its distances along z.
        /// </summary>
        public int* SkinOwnLow, SkinOwnHigh, SkinNeedLow, SkinNeedHigh, SkinFirst, SkinLast;

        public float* SkinCorners;
        public byte* SkinWater, SkinDist;

        /// <summary>The sea caves (<see cref="SeaCavePass" />) with a part in the chunk or <see cref="SeaCaveSites.Margin" /> round it: those in the sea's floor, and the shaped rooms.</summary>
        public SeaCavePath.Segment* SeaCaveSegments;

        public SeaCaveShapes.Space* SeaRooms;

        public int SeaCaveSegmentCount, SeaRoomCount;

        /// <summary>
        ///     The lava tubes' pieces (<see cref="VolcanoCarvePass.Tubes{TPrograms}" />, <see cref="LavaTubes" />) that reach the
        ///     chunk or the flora ring round it; the cave dressing reads them (DEC-818).
        /// </summary>
        public LavaTubes.Segment* TubeSegments;

        public int TubeSegmentCount;

        /// <summary>The lava flows of the active volcanoes that reach the chunk or the flora ring round it, with their ends (<see cref="VolcanoCarvePass.Flows{TPrograms}" />).</summary>
        internal Engine.Scripts.WorldGen.Geology.VolcanoShapes.LavaFlow* LavaFlows;

        internal int LavaFlowCount;

        /// <summary>
        ///     P1g per chunk column (x · 32 + z, <see cref="Engine.Scripts.WorldGen.Geology.GeologyPass" />): the province, its
        ///     border weights (by province), the fault side (1 or −1), the distance to the fault trace in blocks and the
        ///     fault-region flag, and the datum's jump on the up side (0 elsewhere). Unset without the geology outputs.
        /// </summary>
        public byte* Province;

        public float4* ProvinceWeights;
        public sbyte* FaultSide;
        public float* FaultDistance;
        public byte* FaultRegion;
        public float* FaultThrow;

        /// <summary>
        ///     P1g's feature list (§10.11, <see cref="Engine.Scripts.WorldGen.Geology.FeatureList" />): <see cref="FeatureCount" />
        ///     features, with the search's working memory (the cells of one type, a point and the values per entry).
        /// </summary>
        public Engine.Scripts.WorldGen.Geology.Feature* Features;

        public int FeatureCount;
        internal Engine.Scripts.WorldGen.Geology.FeatureCell* FeatureCells;
        public int2* FeaturePoints;
        public float* FeatureValues;

        /// <summary>
        ///     The feature rows <see cref="Features" /> index (set by <see cref="Engine.Scripts.WorldGen.Geology.FeatureList.Run{TPrograms}" />),
        ///     and 1 when a listed feature draws a shape (AD-146): only then do the programs fill the feature channels
        ///     (<see cref="Engine.Scripts.WorldGen.Geology.FeatureField" />); without one they stay neutral.
        /// </summary>
        public Engine.Scripts.WorldGen.Geology.FeatureTypeDef* FeatureTypes;

        public int FeatureNodes;

        /// <summary>
        ///     The listed cave highlights, and how many of the chunk's voxels are theirs (<see cref="HighlightPass" />), marked in
        ///     <see cref="DressMasks" /> until the cave dressing.
        /// </summary>
        public int Highlights, HighlightVoxels;

        /// <summary>
        ///     The local fluid per column of chunk ± <see cref="Engine.Scripts.WorldGen.Geology.LocalFluid.Ring" />
        ///     (<see cref="Engine.Scripts.WorldGen.Geology.LocalFluid" />): its level (−1 none; the fluid fills the open
        ///     blocks below it) and kind. Valid only when <see cref="LocalAny" /> is 1; without a local fluid every
        ///     reader takes the sea level, as before.
        /// </summary>
        public short* LocalLevel;

        public byte* LocalKind;
        public byte LocalAny;

        /// <summary>
        ///     P1g's datum per column (x · 32 + z, AD-80, <see cref="Engine.Scripts.WorldGen.Geology.Strata.Datum{TPrograms}" />),
        ///     with its control points and their values; P6b's noises (<see cref="Engine.Scripts.WorldGen.Geology.Strata.NoiseFloats" />).
        ///     NaN without the geology outputs or strata rules.
        /// </summary>
        public float* Datum;

        public int2* DatumPoints;
        public float* DatumValues;
        public float* StrataNoise;

        /// <summary>
        ///     The cave biomes of the chunk's 8³ cells and the cells around it (§10.19,
        ///     <see cref="Engine.Scripts.WorldGen.Caves.CaveBiomes.PaddedIndex" />); the ring is filled only with <see cref="CaveBiomeRing" /> 1.
        /// </summary>
        public byte* CaveBiomes;

        public int CaveBiomeRing;

        /// <summary>
        ///     The cave dressing (<see cref="Engine.Scripts.WorldGen.Caves.CaveDressing" />): per column (x · 32 + z) a bit per
        ///     voxel of the raw carve (<see cref="RawCarved" />), <see cref="CarveFlipWords" /> words each. The cave decor then
        ///     holds the finished air under the ground in them.
        /// </summary>
        public ulong* DressMasks;

        /// <summary>The floor pools dug in the chunk (<see cref="FloorPoolPass" />), for the dressing's rows per cave biome.</summary>
        internal FloorPoolPass.Pool* Pools;

        public int PoolCount;

        /// <summary>
        ///     Voxels (column · height + y) the rimstone terraces (<see cref="RimstonePass" />) made rim: the dressing writes the
        ///     rim voxel over them.
        /// </summary>
        public int* RimVoxels;

        public int RimVoxelCount;

        /// <summary>
        ///     How many blocks the volcanoes' dress raised each column (<see cref="Engine.Scripts.WorldGen.Geology.VolcanoDress" />);
        ///     valid only with <see cref="AnyRaised" /> 1.
        /// </summary>
        public byte* Raised;

        public byte AnyRaised;

        /// <summary>
        ///     The chunk's pond or dry pan (<see cref="Engine.Scripts.WorldGen.Geology.Ponds" />): how many blocks deep it is per column,
        ///     0 outside it; valid only with <see cref="AnyPond" /> 1.
        /// </summary>
        public byte* PondDepth;

        public byte AnyPond;

        /// <summary>The rock that hangs in the air (<see cref="LooseRock" />).</summary>
        internal LooseRock Loose;

        private Allocator _allocator;

        internal readonly Allocator Allocator => _allocator;

        /// <summary>Only what the feature list and P1 (<see cref="DensityPasses.Columns{TPrograms}" />) use, for the lattice of another chunk.</summary>
        internal static DensityChunkBuffers AllocateLattice(in GraphData graph, Allocator allocator){
            const int points = DensityLayout.LatticeSize * DensityLayout.LatticeSize;
            DensityChunkBuffers b = new(){
                _allocator = allocator,
                Registers = Floats(GraphInterpreter.RegisterFloats, allocator),
                Scratch = Floats(GraphInterpreter.ScratchFloats, allocator),
                Lattice = Floats((graph.LatticeValueCount + 1) * points, allocator),
                DeltaUp = Floats(points, allocator),
                DeltaDown = Floats(points, allocator),
                SurfaceSlope = Floats(points, allocator),
                Features = (Engine.Scripts.WorldGen.Geology.Feature*)UnsafeUtility.Malloc(
                    Engine.Scripts.WorldGen.Geology.FeatureList.ChunkCapacity * sizeof(Engine.Scripts.WorldGen.Geology.Feature), 64, allocator),
                FeatureCells = (Engine.Scripts.WorldGen.Geology.FeatureCell*)UnsafeUtility.Malloc(
                    Engine.Scripts.WorldGen.Geology.FeatureList.ChunkRawCells * sizeof(Engine.Scripts.WorldGen.Geology.FeatureCell), 64, allocator),
                FeaturePoints = (int2*)UnsafeUtility.Malloc(Engine.Scripts.WorldGen.Geology.FeatureList.ChunkCapacity * sizeof(int2), 64, allocator),
                FeatureValues = Floats(Engine.Scripts.WorldGen.Geology.FeatureList.ChunkCapacity * Engine.Scripts.WorldGen.Geology.FeatureList.MaxSlots, allocator)
            };
            GraphInterpreter.ClearRegisters(b.Registers);
            return b;
        }

        /// <summary>Frees what <see cref="AllocateLattice" /> made except the lattice, Δup and Δdown, which the caller keeps.</summary>
        internal void FreeLatticeScratch(){
            UnsafeUtility.Free(Registers, _allocator);
            UnsafeUtility.Free(Scratch, _allocator);
            UnsafeUtility.Free(SurfaceSlope, _allocator);
            UnsafeUtility.Free(Features, _allocator);
            UnsafeUtility.Free(FeatureCells, _allocator);
            UnsafeUtility.Free(FeaturePoints, _allocator);
            UnsafeUtility.Free(FeatureValues, _allocator);
        }

        public static DensityChunkBuffers Allocate(in GraphData graph, Allocator allocator){
            return Allocate(graph.LatticeValueCount, graph.ColumnOutputCount, graph.MarkerCount, allocator);
        }

        public static DensityChunkBuffers Allocate(int latticeValues, int columnOutputs, int markers, Allocator allocator){
            const int points = DensityLayout.LatticeSize * DensityLayout.LatticeSize;
            const int cornerColumns = DensityLayout.CornerColumns * DensityLayout.CornerColumns;
            const int cellColumns = DensityLayout.CellColumns * DensityLayout.CellColumns;
            DensityChunkBuffers b = new(){
                _allocator = allocator,
                Registers = Floats(GraphInterpreter.RegisterFloats, allocator),
                Scratch = Floats(GraphInterpreter.ScratchFloats, allocator),
                Lattice = Floats((latticeValues + 1) * points, allocator),
                DeltaUp = Floats(points, allocator),
                DeltaDown = Floats(points, allocator),
                SurfaceSlope = Floats(points, allocator),
                Corners = Floats(cornerColumns * DensityLayout.MaxLayers, allocator),
                OwnLow = Ints(cornerColumns, allocator),
                OwnHigh = Ints(cornerColumns, allocator),
                NeedLow = Ints(cornerColumns, allocator),
                NeedHigh = Ints(cornerColumns, allocator),
                FirstOpen = Ints(cellColumns, allocator),
                LastOpen = Ints(cellColumns, allocator),
                Solid = (byte*)UnsafeUtility.Malloc(DensityLayout.Voxels, 64, allocator),
                Heightmap = (short*)UnsafeUtility.Malloc(DensityLayout.Columns * sizeof(short), 64, allocator),
                Block = Floats(GraphLimits.MaxLanes, allocator),
                Hard = (byte*)UnsafeUtility.Malloc(DensityLayout.BiomeSpan * DensityLayout.BiomeSpan, 64, allocator),
                Wet = (byte*)UnsafeUtility.Malloc(DensityLayout.BiomeSpan * DensityLayout.BiomeSpan, 64, allocator),
                WetRows = (ulong*)UnsafeUtility.Malloc(SurfacePass.WetRowCount * sizeof(ulong), 64, allocator),
                WetCells = (byte*)UnsafeUtility.Malloc(SurfacePass.WetRowCount * SurfacePass.WetRowCount, 64, allocator),
                PointState = (byte*)UnsafeUtility.Malloc(DensityLayout.BiomeLattice * DensityLayout.BiomeLattice, 64, allocator),
                WetLayers = Floats(DensityLayout.BiomeLattice * DensityLayout.BiomeLattice * 2, allocator),
                Surface = (byte*)UnsafeUtility.Malloc(DensityLayout.Columns, 64, allocator),
                BlendBiomes = (int4*)UnsafeUtility.Malloc(DensityLayout.Columns * sizeof(int4), 64, allocator),
                BlendWeights = (float4*)UnsafeUtility.Malloc(DensityLayout.Columns * sizeof(float4), 64, allocator),
                BlendSums = Floats(256, allocator),
                Touched = (byte*)UnsafeUtility.Malloc(256, 64, allocator),
                EdgesX = Ints((DensityLayout.BiomeSpan + 1) * (DensityLayout.BiomeSpan + 1), allocator),
                EdgesZ = Ints((DensityLayout.BiomeSpan + 1) * (DensityLayout.BiomeSpan + 1), allocator),
                Border = Floats(DensityLayout.Columns, allocator),
                ColumnValues = Floats(math.max(1, columnOutputs) * DensityLayout.Columns, allocator),
                BlockState = (byte*)UnsafeUtility.Malloc(cellColumns * DensityLayout.BlocksPerColumn, 64, allocator),
                MarkerCorners = Floats(math.max(1, markers) * cornerColumns * DensityLayout.MaxLayers, allocator),
                MarkerNeedLow = Ints(math.max(1, markers) * cornerColumns, allocator),
                MarkerNeedHigh = Ints(math.max(1, markers) * cornerColumns, allocator),
                BlockNeeds = (uint*)UnsafeUtility.Malloc(cellColumns * DensityLayout.BlocksPerColumn * sizeof(uint), 64, allocator),
                IntervalLo = Floats(GraphInterpreter.RegisterFloats, allocator),
                IntervalHi = Floats(GraphInterpreter.RegisterFloats, allocator),
                Watched = Floats((DensityTerrainGraph.MaxTerms + 2) * GraphLimits.MaxLanes, allocator),
                CaveLanes = Ints(GraphLimits.MaxLanes, allocator),
                CarvedBlocks = (byte*)UnsafeUtility.Malloc(cellColumns * DensityLayout.BlocksPerColumn, 64, allocator),
                CutCells = (byte*)UnsafeUtility.Malloc(cellColumns, 64, allocator),
                CarveFlip = (ulong*)UnsafeUtility.Malloc(DensityLayout.Columns * CarveFlipWords * sizeof(ulong), 64, allocator),
                AquiferCells = (int4*)UnsafeUtility.Malloc(AquiferPass.TableCells * sizeof(int4), 64, allocator),
                AquiferLevels = Ints(AquiferPass.TableCells, allocator),
                AquiferCaps = Ints(AquiferPass.RegionXZ * AquiferPass.RegionXZ, allocator),
                AquiferBarrierNoise = Floats(AquiferPass.TableCells, allocator),
                AquiferMasks = (ulong*)UnsafeUtility.Malloc(AquiferPass.RegionBlocks * AquiferPass.MaskWords * sizeof(ulong), 64, allocator),
                AquiferBlockDone = (byte*)UnsafeUtility.Malloc(AquiferPass.RegionBlocks, 64, allocator),
                HaloFirst = Ints(AquiferPass.HaloColumns, allocator),
                HaloLast = Ints(AquiferPass.HaloColumns, allocator),
                HaloDone = (byte*)UnsafeUtility.Malloc(AquiferPass.HaloBlocks, 64, allocator),
                HaloMasks = (ulong*)UnsafeUtility.Malloc(AquiferPass.HaloBlocks * 2 * sizeof(ulong), 64, allocator),
                HaloCorners = Floats(4 * DensityLayout.MaxLayers, allocator),
                SkinOwnLow = Ints(WaterSkinPass.RingCornerSide * WaterSkinPass.RingCornerSide, allocator),
                SkinOwnHigh = Ints(WaterSkinPass.RingCornerSide * WaterSkinPass.RingCornerSide, allocator),
                SkinNeedLow = Ints(WaterSkinPass.RingCornerSide * WaterSkinPass.RingCornerSide, allocator),
                SkinNeedHigh = Ints(WaterSkinPass.RingCornerSide * WaterSkinPass.RingCornerSide, allocator),
                SkinFirst = Ints(WaterSkinPass.RingCellSide * WaterSkinPass.RingCellSide, allocator),
                SkinLast = Ints(WaterSkinPass.RingCellSide * WaterSkinPass.RingCellSide, allocator),
                SkinCorners = Floats(WaterSkinPass.RingCornerSide * WaterSkinPass.RingCornerSide * DensityLayout.MaxLayers, allocator),
                SkinWater = (byte*)UnsafeUtility.Malloc(WaterSkinPass.GridSide * WaterSkinPass.GridSide * WaterSkinPass.GridRows, 64, allocator),
                SkinDist = (byte*)UnsafeUtility.Malloc(WaterSkinPass.GridSide * DensityLayout.ChunkSize * WaterSkinPass.GridRows, 64, allocator),
                SeaCaveSegments = (SeaCavePath.Segment*)UnsafeUtility.Malloc(SeaCavePass.MaxSegments * sizeof(SeaCavePath.Segment), 64, allocator),
                SeaRooms = (SeaCaveShapes.Space*)UnsafeUtility.Malloc(SeaCaveSites.Capacity * sizeof(SeaCaveShapes.Space), 64, allocator),
                TubeSegments = (LavaTubes.Segment*)UnsafeUtility.Malloc(VolcanoCarvePass.MaxSegments * sizeof(LavaTubes.Segment), 64, allocator),
                LavaFlows = (Engine.Scripts.WorldGen.Geology.VolcanoShapes.LavaFlow*)UnsafeUtility.Malloc(VolcanoCarvePass.MaxFlows * sizeof(Engine.Scripts.WorldGen.Geology.VolcanoShapes.LavaFlow), 64, allocator),
                Province = (byte*)UnsafeUtility.Malloc(DensityLayout.Columns, 64, allocator),
                Raised = (byte*)UnsafeUtility.Malloc(DensityLayout.Columns, 64, allocator),
                PondDepth = (byte*)UnsafeUtility.Malloc(DensityLayout.Columns, 64, allocator),
                ProvinceWeights = (float4*)UnsafeUtility.Malloc(DensityLayout.Columns * sizeof(float4), 64, allocator),
                FaultSide = (sbyte*)UnsafeUtility.Malloc(DensityLayout.Columns, 64, allocator),
                FaultDistance = Floats(DensityLayout.Columns, allocator),
                FaultRegion = (byte*)UnsafeUtility.Malloc(DensityLayout.Columns, 64, allocator),
                FaultThrow = Floats(DensityLayout.Columns, allocator),
                Features = (Engine.Scripts.WorldGen.Geology.Feature*)UnsafeUtility.Malloc(
                    Engine.Scripts.WorldGen.Geology.FeatureList.ChunkCapacity * sizeof(Engine.Scripts.WorldGen.Geology.Feature), 64, allocator),
                FeatureCells = (Engine.Scripts.WorldGen.Geology.FeatureCell*)UnsafeUtility.Malloc(
                    Engine.Scripts.WorldGen.Geology.FeatureList.ChunkRawCells * sizeof(Engine.Scripts.WorldGen.Geology.FeatureCell), 64, allocator),
                FeaturePoints = (int2*)UnsafeUtility.Malloc(Engine.Scripts.WorldGen.Geology.FeatureList.ChunkCapacity * sizeof(int2), 64, allocator),
                FeatureValues = Floats(Engine.Scripts.WorldGen.Geology.FeatureList.ChunkCapacity * Engine.Scripts.WorldGen.Geology.FeatureList.MaxSlots, allocator),
                LocalLevel = (short*)UnsafeUtility.Malloc(Engine.Scripts.WorldGen.Geology.LocalFluid.Columns * sizeof(short), 64, allocator),
                LocalKind = (byte*)UnsafeUtility.Malloc(Engine.Scripts.WorldGen.Geology.LocalFluid.Columns, 64, allocator),
                Datum = Floats(DensityLayout.Columns, allocator),
                DatumPoints = (int2*)UnsafeUtility.Malloc(Engine.Scripts.WorldGen.Geology.Strata.MaxDatumPoints * sizeof(int2), 64, allocator),
                DatumValues = Floats(Engine.Scripts.WorldGen.Geology.Strata.MaxDatumPoints, allocator),
                StrataNoise = Floats(Engine.Scripts.WorldGen.Geology.Strata.NoiseFloats, allocator),
                CaveBiomes = (byte*)UnsafeUtility.Malloc(Engine.Scripts.WorldGen.Caves.CaveBiomes.PaddedCells, 64, allocator),
                DressMasks = (ulong*)UnsafeUtility.Malloc(DensityLayout.Columns * CarveFlipWords * sizeof(ulong), 64, allocator),
                Pools = (FloorPoolPass.Pool*)UnsafeUtility.Malloc(FloorPoolPass.MaxPools * sizeof(FloorPoolPass.Pool), 64, allocator),
                RimVoxels = Ints(RimstonePass.MaxRimVoxels, allocator)
            };
            UnsafeUtility.MemClear(b.IntervalLo, GraphInterpreter.RegisterFloats * sizeof(float));
            UnsafeUtility.MemClear(b.IntervalHi, GraphInterpreter.RegisterFloats * sizeof(float));
            UnsafeUtility.MemClear(b.BlendSums, 256 * sizeof(float));
            // Lanes past a program's count are read (padded to four) but never used; clear them once.
            GraphInterpreter.ClearRegisters(b.Registers);
            return b;
        }

        private static float* Floats(int count, Allocator allocator){
            return (float*)UnsafeUtility.Malloc(count * sizeof(float), 64, allocator);
        }

        private static int* Ints(int count, Allocator allocator){
            return (int*)UnsafeUtility.Malloc(count * sizeof(int), 64, allocator);
        }

        public void Dispose(){
            Loose.Dispose();
            UnsafeUtility.Free(Registers, _allocator);
            UnsafeUtility.Free(Scratch, _allocator);
            UnsafeUtility.Free(Lattice, _allocator);
            UnsafeUtility.Free(DeltaUp, _allocator);
            UnsafeUtility.Free(DeltaDown, _allocator);
            UnsafeUtility.Free(SurfaceSlope, _allocator);
            UnsafeUtility.Free(Corners, _allocator);
            UnsafeUtility.Free(OwnLow, _allocator);
            UnsafeUtility.Free(OwnHigh, _allocator);
            UnsafeUtility.Free(NeedLow, _allocator);
            UnsafeUtility.Free(NeedHigh, _allocator);
            UnsafeUtility.Free(FirstOpen, _allocator);
            UnsafeUtility.Free(LastOpen, _allocator);
            UnsafeUtility.Free(Solid, _allocator);
            UnsafeUtility.Free(Heightmap, _allocator);
            UnsafeUtility.Free(Block, _allocator);
            UnsafeUtility.Free(Hard, _allocator);
            UnsafeUtility.Free(Wet, _allocator);
            UnsafeUtility.Free(WetRows, _allocator);
            UnsafeUtility.Free(WetCells, _allocator);
            UnsafeUtility.Free(PointState, _allocator);
            UnsafeUtility.Free(WetLayers, _allocator);
            UnsafeUtility.Free(Surface, _allocator);
            UnsafeUtility.Free(BlendBiomes, _allocator);
            UnsafeUtility.Free(BlendWeights, _allocator);
            UnsafeUtility.Free(BlendSums, _allocator);
            UnsafeUtility.Free(Touched, _allocator);
            UnsafeUtility.Free(EdgesX, _allocator);
            UnsafeUtility.Free(EdgesZ, _allocator);
            UnsafeUtility.Free(Border, _allocator);
            UnsafeUtility.Free(ColumnValues, _allocator);
            UnsafeUtility.Free(BlockState, _allocator);
            UnsafeUtility.Free(MarkerCorners, _allocator);
            UnsafeUtility.Free(MarkerNeedLow, _allocator);
            UnsafeUtility.Free(MarkerNeedHigh, _allocator);
            UnsafeUtility.Free(BlockNeeds, _allocator);
            UnsafeUtility.Free(IntervalLo, _allocator);
            UnsafeUtility.Free(IntervalHi, _allocator);
            UnsafeUtility.Free(Watched, _allocator);
            UnsafeUtility.Free(CaveLanes, _allocator);
            UnsafeUtility.Free(CarvedBlocks, _allocator);
            UnsafeUtility.Free(CutCells, _allocator);
            UnsafeUtility.Free(DressMasks, _allocator);
            UnsafeUtility.Free(Pools, _allocator);
            UnsafeUtility.Free(RimVoxels, _allocator);
            UnsafeUtility.Free(CarveFlip, _allocator);
            UnsafeUtility.Free(AquiferCells, _allocator);
            UnsafeUtility.Free(AquiferLevels, _allocator);
            UnsafeUtility.Free(AquiferCaps, _allocator);
            UnsafeUtility.Free(AquiferBarrierNoise, _allocator);
            UnsafeUtility.Free(AquiferMasks, _allocator);
            UnsafeUtility.Free(AquiferBlockDone, _allocator);
            UnsafeUtility.Free(HaloFirst, _allocator);
            UnsafeUtility.Free(HaloLast, _allocator);
            UnsafeUtility.Free(HaloDone, _allocator);
            UnsafeUtility.Free(HaloMasks, _allocator);
            UnsafeUtility.Free(HaloCorners, _allocator);
            UnsafeUtility.Free(SkinOwnLow, _allocator);
            UnsafeUtility.Free(SkinOwnHigh, _allocator);
            UnsafeUtility.Free(SkinNeedLow, _allocator);
            UnsafeUtility.Free(SkinNeedHigh, _allocator);
            UnsafeUtility.Free(SkinFirst, _allocator);
            UnsafeUtility.Free(SkinLast, _allocator);
            UnsafeUtility.Free(SkinCorners, _allocator);
            UnsafeUtility.Free(SkinWater, _allocator);
            UnsafeUtility.Free(SkinDist, _allocator);
            UnsafeUtility.Free(SeaCaveSegments, _allocator);
            UnsafeUtility.Free(SeaRooms, _allocator);
            UnsafeUtility.Free(TubeSegments, _allocator);
            UnsafeUtility.Free(LavaFlows, _allocator);
            UnsafeUtility.Free(Province, _allocator);
            UnsafeUtility.Free(Raised, _allocator);
            UnsafeUtility.Free(PondDepth, _allocator);
            UnsafeUtility.Free(ProvinceWeights, _allocator);
            UnsafeUtility.Free(FaultSide, _allocator);
            UnsafeUtility.Free(FaultDistance, _allocator);
            UnsafeUtility.Free(FaultRegion, _allocator);
            UnsafeUtility.Free(FaultThrow, _allocator);
            UnsafeUtility.Free(Features, _allocator);
            UnsafeUtility.Free(FeatureCells, _allocator);
            UnsafeUtility.Free(FeaturePoints, _allocator);
            UnsafeUtility.Free(FeatureValues, _allocator);
            UnsafeUtility.Free(LocalLevel, _allocator);
            UnsafeUtility.Free(LocalKind, _allocator);
            UnsafeUtility.Free(Datum, _allocator);
            UnsafeUtility.Free(DatumPoints, _allocator);
            UnsafeUtility.Free(DatumValues, _allocator);
            UnsafeUtility.Free(StrataNoise, _allocator);
            UnsafeUtility.Free(CaveBiomes, _allocator);
        }
    }

    /// <summary>
    ///     The density passes of one chunk (§2.2): P1 runs the graph's 2D program on the padded lattice and derives
    ///     Δup and Δdown per lattice point; P4 evaluates the terrain marker's corners within each corner column's
    ///     range and classifies the voxels block by block. Each pass is a function of world coordinates and its own
    ///     loop (§2.2). Burst only (FloatMode.Strict): the classification must match the full-lattice
    ///     interpolation bit for bit (§5.4).
    /// </summary>
    public static unsafe class DensityPasses{
        private const int Lanes = GraphLimits.MaxLanes;

        /// <summary>
        ///     P1 on a square tile of <paramref name="size" />² lattice points from <paramref name="origin" /> (a
        ///     multiple of 4): the chunk's lattice program, then Δup = 64 · A / K and Δdown = min(32, Δup) per point (§5.1).
        /// </summary>
        internal static void Columns<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 origin, int size,
            ref DensityChunkBuffers b, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            GraphData graph = terrain.Graph;
            int lattice = b.FeatureNodes != 0 && graph.FeaturedProgram >= 0 ? graph.FeaturedProgram : graph.ChunkProgram;
            GraphProgram program = code.Programs[lattice];
            float* registers = b.Registers;
            bool slope = terrain.SlopeInput != 0;
            for (int z = 0; z < size; z++)
            for (int x0 = 0; x0 < size; x0 += Lanes){
                int n = math.min(Lanes, size - x0);
                int padded = (n + 3) & ~3;
                for (int i = 0; i < padded; i++){
                    registers[i] = origin.x + 4 * (x0 + math.min(i, n - 1));
                    registers[Lanes + i] = 0f;
                    registers[2 * Lanes + i] = origin.y + 4 * z;
                }

                if (b.FeatureNodes != 0) Engine.Scripts.WorldGen.Geology.FeatureField.FillRows(b.Features, b.FeatureCount, b.FeatureTypes, registers, padded, false);
                programs.Run(lattice, code, registers, b.Scratch, n, seed, ref counters);
                for (int o = 0; o < program.OutputCount; o++){
                    GraphSlot s = code.Slots[program.OutputStart + o];
                    float* row = registers + s.Register * Lanes;
                    float* to = b.Lattice + (s.Slot * size + z) * size + x0;
                    for (int i = 0; i < n; i++) to[i] = row[i];
                }

                counters.LatticePoints += n;
            }

            if (lattice != graph.LatticeProgram)
                for (int v = 0; v < graph.LatticeValueCount; v++)
                    if (!GraphPoints.WritesSlot(code, lattice, v))
                        UnsafeUtility.MemSet(b.Lattice + v * size * size, 0xFF, size * size * sizeof(float));

            // The point programs after P1 read the unfeatured world.
            if (b.FeatureNodes != 0) GraphInterpreter.NeutralInputs(registers);
            if (slope) SurfaceSlope(programs, terrain, code, seed, origin, size, ref b, ref counters);
            float* factor = b.Lattice + terrain.Factor * size * size;
            float scale = 64f * terrain.NoiseBound;
            for (int i = 0; i < size * size; i++){
                float up = scale / factor[i];
                b.DeltaUp[i] = up;
                b.DeltaDown[i] = math.min(32f, up);
            }
        }

        /// <summary>
        ///     The slope channel of P1 (<see cref="GraphInputs.Slope" />, AD-266) on a square tile of <paramref name="size" />²
        ///     lattice points from <paramref name="origin" />, after the lattice program:
        ///     (|s(x + 4) − s(x − 4)| + |s(z + 4) − s(z − 4)|) / 8 of the unfeatured surface into
        ///     <see cref="DensityChunkBuffers.SurfaceSlope" />, then the lattice values that depend on it. Without a feature near,
        ///     the lattice's own surface is the unfeatured one bit for bit; with one, the lattice program wrote the unfeatured one
        ///     beside it (<see cref="GraphData.FeaturedProgram" />). The tile's outermost points keep slope 0, which no pass reads
        ///     (the flora ring ends one cell inside, <see cref="FloraRing.Reach" />).
        /// </summary>
        private static void SurfaceSlope<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 origin, int size,
            ref DensityChunkBuffers b, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            float* registers = b.Registers;
            float* slope = b.SurfaceSlope;
            bool neutral = b.FeatureNodes != 0 && terrain.Graph.FeaturedProgram >= 0;
            float* surface = b.Lattice + (neutral ? terrain.Graph.NeutralSurface : terrain.SurfaceUnfeaturedSlot) * size * size;
            UnsafeUtility.MemClear(slope, size * size * sizeof(float));
            for (int z = 1; z < size - 1; z++)
            for (int x = 1; x < size - 1; x++){
                int c = z * size + x;
                slope[c] = (math.abs(surface[c + 1] - surface[c - 1]) + math.abs(surface[c + size] - surface[c - size])) * 0.125f;
            }

            GraphProgram program = code.Programs[terrain.Graph.SlopeProgram];
            float* row = registers + (GraphLimits.InputRow0 + GraphInputs.Slope) * Lanes;
            for (int p0 = 0; p0 < size * size; p0 += Lanes){
                int n = math.min(Lanes, size * size - p0);
                int padded = (n + 3) & ~3;
                for (int i = 0; i < padded; i++){
                    int p = p0 + math.min(i, n - 1);
                    registers[i] = origin.x + 4 * (p % size);
                    registers[Lanes + i] = 0f;
                    registers[2 * Lanes + i] = origin.y + 4 * (p / size);
                    row[i] = slope[p];
                }

                programs.Run(terrain.Graph.SlopeProgram, code, registers, b.Scratch, n, seed, ref counters);
                for (int o = 0; o < program.OutputCount; o++){
                    GraphSlot s = code.Slots[program.OutputStart + o];
                    float* from = registers + s.Register * Lanes;
                    float* to = b.Lattice + s.Slot * size * size + p0;
                    for (int i = 0; i < n; i++) to[i] = from[i];
                }
            }

            GraphInterpreter.NeutralInputs(registers);
        }

        /// <summary>
        ///     The graph's column program on the chunk's 1024 columns, four rows of 32 per run, into
        ///     <see cref="DensityChunkBuffers.ColumnValues" /> (every per-column output: the blend's border, the surface
        ///     rules' wobbles and shapes).
        /// </summary>
        internal static void ColumnOutputs<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk,
            ref DensityChunkBuffers b, ref GraphWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int n = DensityLayout.ChunkSize;
            GraphData graph = terrain.Graph;
            if (graph.ColumnOutputCount == 0) return;
            GraphProgram program = code.Programs[graph.ColumnProgram];
            float* registers = b.Registers;
            const int rows = Lanes / n;
            for (int z0 = 0; z0 < n; z0 += rows){
                for (int i = 0; i < Lanes; i++){
                    registers[i] = chunk.x + i % n;
                    registers[Lanes + i] = 0f;
                    registers[2 * Lanes + i] = chunk.y + z0 + i / n;
                }

                if (b.FeatureNodes != 0) Engine.Scripts.WorldGen.Geology.FeatureField.FillRows(b.Features, b.FeatureCount, b.FeatureTypes, registers, Lanes, true, b.LavaFlows, b.LavaFlowCount);
                programs.Run(graph.ColumnProgram, code, registers, b.Scratch, Lanes, seed, ref counters);
                for (int o = 0; o < program.OutputCount; o++){
                    GraphSlot s = code.Slots[program.OutputStart + o];
                    float* from = registers + s.Register * Lanes;
                    float* to = b.ColumnValues + s.Slot * DensityLayout.Columns + z0 * n;
                    for (int i = 0; i < Lanes; i++) to[i] = from[i];
                }

                counters.ColumnPoints += Lanes;
            }

            if (b.FeatureNodes != 0) GraphInterpreter.NeutralInputs(registers);
        }

        /// <summary>
        ///     P4's terrain part for the chunk at <paramref name="chunk" /> (its first column), from the padded lattice of
        ///     <see cref="Columns{TPrograms}" />: corner-column ranges, the blocks they leave open, the corner program on
        ///     each corner column's open span, then per block the uniform test or the trilinear interpolation; writes
        ///     <see cref="DensityChunkBuffers.Solid" /> and the heightmap.
        /// </summary>
        internal static void Terrain<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int corners = DensityLayout.CornerColumns;
            const int cells = DensityLayout.CellColumns;
            const int size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.ChunkLatticeOffset;
            int perBlock = DensityLayout.BlockHeight / terrain.CellHeight;
            // The generation top (top_slide_end, AD-45): blocks that start above it stay air by range, so the world above
            // it costs no corners (with the top at 255 the open blocks are exactly those of the 256-high world).
            int topBlock = math.min(DensityLayout.BlocksPerColumn - 1, (int)math.floor(terrain.SlideEnd / DensityLayout.BlockHeight));

            // Own ranges (§5.4): corners are computed from preliminary_surface − Δdown to preliminary_surface + Δup and
            // one layer beyond; below the corner is solid, above it is air. In the top slide the density can turn
            // negative over solid rock (flat ground near the slide's end has a small Δdown), so a range that reaches the slide
            // starts at the slide at the latest.
            for (int cz = 0; cz < corners; cz++)
            for (int cx = 0; cx < corners; cx++){
                int c = cz * corners + cx;
                int2 own = OwnRange(terrain, ref b, (offset + cz) * size + offset + cx);
                b.OwnLow[c] = own.x;
                b.OwnHigh[c] = own.y;
                b.NeedLow[c] = terrain.Layers;
                b.NeedHigh[c] = -1;
            }

            // Open blocks per cell column: a block is filled from the ranges when its corner layers all lie below every
            // own range (solid) or all above (air). Every corner of an open block is computed.
            for (int bz = 0; bz < cells; bz++)
            for (int bx = 0; bx < cells; bx++){
                int c00 = bz * corners + bx, c10 = c00 + 1, c01 = c00 + corners, c11 = c01 + 1;
                int minLow = math.min(math.min(b.OwnLow[c00], b.OwnLow[c10]), math.min(b.OwnLow[c01], b.OwnLow[c11]));
                int maxHigh = math.max(math.max(b.OwnHigh[c00], b.OwnHigh[c10]), math.max(b.OwnHigh[c01], b.OwnHigh[c11]));
                // Block k spans layers k · perBlock to (k + 1) · perBlock: open when its top layer reaches minLow and its
                // bottom layer is at most maxHigh.
                int first = math.max(0, CeilDiv(minLow - perBlock, perBlock));
                int last = math.min(topBlock, FloorDiv(maxHigh, perBlock));
                int cell = bz * cells + bx;
                b.FirstOpen[cell] = first;
                b.LastOpen[cell] = last;
                if (first > last) continue;
                int lo = first * perBlock, hi = (last + 1) * perBlock;
                Need(ref b, c00, lo, hi);
                Need(ref b, c10, lo, hi);
                Need(ref b, c01, lo, hi);
                Need(ref b, c11, lo, hi);
            }

            RunCorners(programs, terrain, code, seed, chunk, ref b, ref counters);
            // Rock without a way to the ground goes before anything reads the corners. The lowest needed layer lies under the
            // column's own range (or is the world's lowest).
            for (int cz = 0; cz < corners; cz++)
            for (int cx = 0; cx < corners; cx++){
                int c = cz * corners + cx;
                LooseRock.Drop(programs, terrain, code, seed, chunk, cx, cz, b.NeedLow[c], b.NeedHigh[c], true, b.Corners + c * DensityLayout.MaxLayers, ref b, ref counters);
            }

            Classify(terrain, ref b, ref counters);
        }

        /// <summary>
        ///     The own corner-layer range (§5.4) of the corner column at lattice index <paramref name="l" />: (low, high). Shared
        ///     with the aquifer's halo (<see cref="AquiferPass" />), so a neighbour chunk's ranges come out bit for bit.
        /// </summary>
        internal static int2 OwnRange(in DensityTerrainGraph terrain, ref DensityChunkBuffers b, int l){
            return OwnRange(terrain, b.Lattice, b.DeltaUp, b.DeltaDown, l);
        }

        /// <summary>The same from any padded lattice with its Δup and Δdown.</summary>
        internal static int2 OwnRange(in DensityTerrainGraph terrain, float* lattice, float* deltaUp, float* deltaDown, int l){
            const int size = DensityLayout.LatticeSize;
            int h = terrain.CellHeight;
            int layers = terrain.Layers;
            float p = lattice[terrain.PreliminarySurface * size * size + l];
            float low = p - deltaDown[l], high = p + deltaUp[l];
            if (high >= terrain.SlideStart) low = math.min(low, terrain.SlideStart);
            return new int2((int)math.clamp(math.ceil(low / h) - 1f, 0f, layers), (int)math.clamp(math.floor(high / h) + 1f, -1f, layers - 1));
        }

        private static void Need(ref DensityChunkBuffers b, int c, int lo, int hi){
            b.NeedLow[c] = math.min(b.NeedLow[c], lo);
            b.NeedHigh[c] = math.max(b.NeedHigh[c], hi);
        }

        /// <summary>
        ///     The corner program on the needed layers of each corner column, lanes = layers from the lowest, in slices of
        ///     at most <see cref="GraphLimits.MaxLanes" /> layers (AD-44).
        /// </summary>
        private static void RunCorners<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int corners = DensityLayout.CornerColumns;
            GraphProgram program = code.Programs[terrain.CornerProgram];
            int markerRegister = -1;
            for (int o = 0; o < program.OutputCount; o++){
                GraphSlot s = code.Slots[program.OutputStart + o];
                if (s.Slot == terrain.Marker) markerRegister = s.Register;
            }

            for (int cz = 0; cz < corners; cz++)
            for (int cx = 0; cx < corners; cx++){
                int c = cz * corners + cx;
                int need = b.NeedHigh[c];
                if (need < b.NeedLow[c]) continue;
                for (int lo = b.NeedLow[c]; lo <= need; lo += Lanes)
                    RunCornerSlice(programs, terrain, code, seed, chunk, ref b, ref counters, cx, cz, lo, math.min(need - lo + 1, Lanes), markerRegister);
                counters.CornerColumns++;
            }
        }

        /// <summary>The corner program on <paramref name="n" /> (at most Lanes) layers of one corner column from layer <paramref name="lo" />.</summary>
        private static void RunCornerSlice<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters, int cx, int cz, int lo, int n, int markerRegister) where TPrograms : struct, IGraphPrograms{
            const int corners = DensityLayout.CornerColumns;
            const int size = DensityLayout.LatticeSize;
            const int offset = DensityLayout.ChunkLatticeOffset;
            GraphProgram program = code.Programs[terrain.CornerProgram];
            float* registers = b.Registers;
            int h = terrain.CellHeight;
            int c = cz * corners + cx;
            int padded = (n + 3) & ~3;
            float wx = chunk.x + 4 * cx, wz = chunk.y + 4 * cz;
            int l = (offset + cz) * size + offset + cx;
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

            programs.Run(terrain.CornerProgram, code, registers, b.Scratch, n, seed, ref counters.Graph);
            float* from = registers + markerRegister * Lanes;
            float* to = b.Corners + c * DensityLayout.MaxLayers + lo;
            for (int i = 0; i < n; i++) to[i] = from[i];
            counters.Graph.Corners += n;
            counters.Corners += n;
        }

        /// <summary>
        ///     Classifies every block: below the open blocks solid, above them air, an open block uniform when all its
        ///     corners agree in sign (trilinear interpolation is a convex combination, so the test is exact) and
        ///     otherwise interpolated per voxel. Then the heightmap: the top terrain voxel of each column.
        /// </summary>
        private static void Classify(in DensityTerrainGraph terrain, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            const int corners = DensityLayout.CornerColumns;
            const int cells = DensityLayout.CellColumns;
            const int height = DensityLayout.Height;
            const int stride = DensityLayout.MaxLayers;
            int h = terrain.CellHeight;
            int perBlock = DensityLayout.BlockHeight / h;
            long solid = 0;

            for (int bz = 0; bz < cells; bz++)
            for (int bx = 0; bx < cells; bx++){
                int cell = bz * cells + bx;
                int first = b.FirstOpen[cell], last = b.LastOpen[cell];
                // With no open block, `first` still separates the solid blocks below from the air above.
                int solidTop = math.clamp(first, 0, DensityLayout.BlocksPerColumn) * DensityLayout.BlockHeight;
                int open = math.max(0, last - first + 1);
                int openTop = open > 0 ? (last + 1) * DensityLayout.BlockHeight : solidTop;
                for (int vz = 0; vz < 4; vz++)
                for (int vx = 0; vx < 4; vx++){
                    byte* column = b.Solid + ((bx * 4 + vx) * DensityLayout.ChunkSize + bz * 4 + vz) * height;
                    UnsafeUtility.MemSet(column, 1, solidTop);
                    UnsafeUtility.MemClear(column + openTop, height - openTop);
                }

                solid += 16L * solidTop;
                counters.BlocksByRange += DensityLayout.BlocksPerColumn - open;
                byte* state = b.BlockState + cell * DensityLayout.BlocksPerColumn;
                int solidBlocks = math.clamp(first, 0, DensityLayout.BlocksPerColumn);
                UnsafeUtility.MemSet(state, 1, solidBlocks);
                UnsafeUtility.MemClear(state + solidBlocks, DensityLayout.BlocksPerColumn - solidBlocks);

                float* c00 = b.Corners + (bz * corners + bx) * stride;
                float* c10 = c00 + stride;
                float* c01 = c00 + corners * stride;
                float* c11 = c01 + stride;
                for (int k = first; k <= last; k++){
                    int baseY = k * DensityLayout.BlockHeight;
                    int j0 = k * perBlock, j1 = j0 + perBlock;
                    bool anySolid = false, anyAir = false;
                    for (int j = j0; j <= j1; j++){
                        bool4 above = new float4(c00[j], c10[j], c01[j], c11[j]) > 0f;
                        anySolid |= math.any(above);
                        anyAir |= !math.all(above);
                    }

                    if (!anyAir || !anySolid){
                        byte v = anyAir ? (byte)0 : (byte)1;
                        for (int vz = 0; vz < 4; vz++)
                        for (int vx = 0; vx < 4; vx++)
                            UnsafeUtility.MemSet(b.Solid + ((bx * 4 + vx) * DensityLayout.ChunkSize + bz * 4 + vz) * height + baseY, v,
                                DensityLayout.BlockHeight);
                        if (v != 0) solid += 16 * DensityLayout.BlockHeight;
                        state[k] = v;
                        counters.BlocksBySign++;
                        continue;
                    }

                    // A constant cell height lets Burst turn the division by it into a shift.
                    if (h == 4) GraphInterpolation.Trilinear(c00, c10, c01, c11, 4, baseY, b.Block);
                    else GraphInterpolation.Trilinear(c00, c10, c01, c11, 8, baseY, b.Block);
                    for (int vz = 0; vz < 4; vz++)
                    for (int vx = 0; vx < 4; vx++){
                        byte* column = b.Solid + ((bx * 4 + vx) * DensityLayout.ChunkSize + bz * 4 + vz) * height + baseY;
                        for (int ly = 0; ly < DensityLayout.BlockHeight; ly++){
                            byte v = b.Block[ly * 16 + vz * 4 + vx] > 0f ? (byte)1 : (byte)0;
                            column[ly] = v;
                            solid += v;
                        }
                    }

                    state[k] = 2;
                    counters.BlocksMixed++;
                    counters.InterpolatedVoxels += GraphLimits.MaxLanes;
                    counters.Graph.InterpolatedValues += GraphLimits.MaxLanes;
                }

                // Heightmap: the top terrain voxel, searched down from the top of the open blocks.
                for (int vz = 0; vz < 4; vz++)
                for (int vx = 0; vx < 4; vx++){
                    int x = bx * 4 + vx, z = bz * 4 + vz;
                    byte* column = b.Solid + (x * DensityLayout.ChunkSize + z) * height;
                    int y = openTop - 1;
                    while (y >= 0 && column[y] == 0) y--;
                    b.Heightmap[x * DensityLayout.ChunkSize + z] = (short)y;
                }
            }

            counters.SolidVoxels += solid;
            counters.Chunks++;
        }

        internal static int FloorDiv(int a, int b){
            int q = a / b;
            return q * b > a ? q - 1 : q;
        }

        internal static int CeilDiv(int a, int b){
            return -FloorDiv(-a, b);
        }
    }
}
