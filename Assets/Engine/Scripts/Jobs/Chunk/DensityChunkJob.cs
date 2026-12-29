using Engine.Scripts.Data;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

// The interpreter's instances; generated code registers its own (NoiseGraphCodeGenerator).
[assembly: RegisterGenericJobType(typeof(DensityChunkJob<InterpretedPrograms>))]
[assembly: RegisterGenericJobType(typeof(DensityProbeJob<InterpretedPrograms>))]

namespace Engine.Scripts.Jobs.Chunk{
    /// <summary>
    ///     The chunk job of the density generator (WorldGen v2 §2): P1 and P4's terrain
    ///     from the noise graph (<see cref="DensityPasses" />), the biomes and the blend (<see cref="BiomePasses" />),
    ///     then the fluids, ice and surface rules (<see cref="SurfacePass" />); the bottom layer last. The chunk keeps its hard
    ///     biome per column (§6.8).
    /// </summary>
    [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Strict)]
    internal struct DensityChunkJob<TPrograms> : ISlicedParallelFor where TPrograms : struct, IGraphPrograms{
        [ReadOnly] public NativeList<int2> Jobs;
        [WriteOnly] public NativeParallelHashMap<int2, ChunkVoxelData>.ParallelWriter Results;
        [ReadOnly] public GeneratorConfig Config;
        public DensityTerrainGraph Terrain;

        public int Offset{ get; set; }

        public void Execute(int index){
            int2 position = Jobs[Offset + index];
            NativeArray<ushort> voxels = new(VoxelsPerChunk, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            DensityWorkCounters counters = default;
            // Hard biomes, then the surface-source biomes (the tint follows the material border, DEC-194).
            // … and the cave biomes of the 8³ cells (§10.19).
            NativeArray<byte> biomes = new(2 * DensityLayout.Columns + CaveBiomes.Cells, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            int airFrom = DensityChunk.Generate(default(TPrograms), Terrain, Config.WorldGen, position * ChunkWidth, voxels, biomes, ref counters);
            ChunkPasses.WriteToChunkData(voxels, out ChunkVoxelData data, airFrom);
            if (Config.WorldGen.Layout.HasBoxes){
                data.CreateBiomes();
                data.CreateSurfaceBiomes();
                for (int i = 0; i < DensityLayout.Columns; i++){
                    data.Biomes[i] = biomes[i];
                    data.SurfaceBiomes[i] = biomes[DensityLayout.Columns + i];
                }

                data.SetCaveBiomes(biomes.GetSubArray(2 * DensityLayout.Columns, CaveBiomes.Cells));
            }

            data.CreateLinks(Config.View);
            Results.TryAdd(position, data);
            voxels.Dispose();
            biomes.Dispose();
        }
    }

    /// <summary>
    ///     One chunk of the density generator with everything the tests and benchmarks look at: the terrain flags, the
    ///     heightmap, the voxel ids and the work counters. <see cref="Passes" /> stops early for timing a single pass.
    /// </summary>
    [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Strict)]
    internal struct DensityProbeJob<TPrograms> : IJob where TPrograms : struct, IGraphPrograms{
        public DensityTerrainGraph Terrain;
        [ReadOnly] public WorldGenConfig WorldGen;

        /// <summary>First column of the chunk (multiples of 32 in the engine; any multiple of 4 works).</summary>
        public int2 Origin;

        /// <summary>The last pass to run: <see cref="DensityChunk.PassP1" /> … <see cref="DensityChunk.PassFill" />.</summary>
        public int Passes;

        /// <summary>Times the passes run (for timing); the outputs hold the last run.</summary>
        public int Repeat;

        /// <summary>[x][z][y], 1 for terrain.</summary>
        [WriteOnly] public NativeArray<byte> Solid;

        /// <summary>[x · 32 + z]: top terrain voxel, −1 for none.</summary>
        [WriteOnly] public NativeArray<short> Heightmap;

        /// <summary>[x][z][y] voxel ids of the placeholder fill.</summary>
        public NativeArray<ushort> Voxels;

        /// <summary>[x · 32 + z]: the hard biome (§6.8), 0 without a layout.</summary>
        public NativeArray<byte> Biomes;

        /// <summary>[x · 32 + z]: the surface-source biome (§12).</summary>
        public NativeArray<byte> Surface;

        /// <summary>[z][x] over the padded biome map (96², from the chunk − 32): the hard biome and the wet flag.</summary>
        public NativeArray<byte> PaddedHard, PaddedWet;

        /// <summary>[parameter][z][x] over the biome lattice (25², from the chunk − 32, step 4): T, F, C, E, W as P2 read them.</summary>
        public NativeArray<float> BiomeClimate;

        /// <summary>[x · 32 + z]: the blend's 4 largest weights, their biomes (255 unused) and the weights.</summary>
        public NativeArray<int4> BlendBiomes;

        public NativeArray<float4> BlendWeights;

        /// <summary>[z · 32 + x]: the blend's border threshold per column; NaN where the border did not run.</summary>
        public NativeArray<float> Border;

        /// <summary>
        ///     [x · 32 + z], with surface rules and <see cref="DensityChunk.PassFill" />: the column's T, snow line, tree
        ///     line, heightmap rise, ice flag (0 no ice, else 1 + the snow layers on it) and snow depth on the top as the rules see them
        ///     (<see cref="SurfacePass.ColumnClimate" />), and the bank rule's <c>frozen_river</c> flag (<see cref="SurfacePass.FrozenRiverAt" />).
        /// </summary>
        public NativeArray<float> ColumnTemperature;

        public NativeArray<short> SnowLine, TreeLine;
        public NativeArray<byte> Rise, IceCold, FrozenRiver, SnowDepth;

        /// <summary>[x · 32 + z], with surface rules: the tree-line wobble (<see cref="SurfacePass.TreeLineWobble" />).</summary>
        public NativeArray<float> TreeLineWobble;

        /// <summary>[value][lz][lx] over the padded lattice: P1's values.</summary>
        public NativeArray<float> Lattice;

        /// <summary>[x · 32 + z]: P1g's province, fault-region flag, border weights, fault side and distance (with the geology outputs).</summary>
        public NativeArray<byte> Province, FaultRegion;

        public NativeArray<float4> ProvinceWeights;
        public NativeArray<sbyte> FaultSide;
        public NativeArray<float> FaultDistance;

        /// <summary>[x · 32 + z]: P1g's datum jump on the fault's up side; 0 elsewhere.</summary>
        public NativeArray<float> FaultThrow;

        /// <summary>[x · 32 + z]: P1g's strata datum (AD-80); NaN without the geology outputs or strata rules.</summary>
        public NativeArray<float> Datum;

        /// <summary>P1g's feature list (<see cref="FeatureList.ChunkCapacity" /> long) and its length.</summary>
        public NativeArray<Feature> Features;

        public NativeArray<int> FeatureCounts;

        /// <summary>When set, the flora pass's decisions and ring after the run (<see cref="FloraPass.Probe{TPrograms}" />), and what <see cref="SeamProbe.All{TPrograms}" /> says.</summary>
        public bool ProbeFlora;

        public NativeArray<int> FloraRule;
        public NativeArray<byte> FloraAnchor, RingRunBelow, OwnRaw, RingCarved, Seam, ShoreWet;
        public NativeArray<short> FloraTop, RingHeights;

        /// <summary>The cave biomes of the chunk's cells and the ring around it (<see cref="CaveBiomes.PaddedIndex" />), with <see cref="DensityChunk.PassTerrain" />.</summary>
        public NativeArray<byte> CaveBiomeCells;

        /// <summary>The blocks' states (<see cref="DensityChunkBuffers.BlockState" />), with <see cref="DensityChunk.PassTerrain" />.</summary>
        public NativeArray<byte> BlockState;

        /// <summary>[0]: the air layer the run returned.</summary>
        public NativeArray<int> AirFrom;

        public NativeArray<DensityWorkCounters> Counters;

        public unsafe void Execute(){
            DensityWorkCounters counters = default;
            DensityChunkBuffers b = DensityChunkBuffers.Allocate(Terrain.Graph, Allocator.Temp);
            b.CaveBiomeRing = CaveBiomeCells.IsCreated ? 1 : 0;
            for (int r = 0; r < math.max(1, Repeat); r++){
                counters = default;
                AirFrom[0] = DensityChunk.Run(default(TPrograms), Terrain, WorldGen, Origin, Passes, Voxels, Biomes, ref b, ref counters);
            }

            const int latticePoints = DensityLayout.LatticeSize * DensityLayout.LatticeSize;
            UnsafeUtility.MemCpy(Lattice.GetUnsafePtr(), b.Lattice, math.min(Lattice.Length, Terrain.Graph.LatticeValueCount * latticePoints) * sizeof(float));
            if (Terrain.Geology.IsCreated){
                UnsafeUtility.MemCpy(Province.GetUnsafePtr(), b.Province, DensityLayout.Columns);
                UnsafeUtility.MemCpy(FaultRegion.GetUnsafePtr(), b.FaultRegion, DensityLayout.Columns);
                UnsafeUtility.MemCpy(ProvinceWeights.GetUnsafePtr(), b.ProvinceWeights, DensityLayout.Columns * sizeof(float4));
                UnsafeUtility.MemCpy(FaultSide.GetUnsafePtr(), b.FaultSide, DensityLayout.Columns);
                UnsafeUtility.MemCpy(FaultDistance.GetUnsafePtr(), b.FaultDistance, DensityLayout.Columns * sizeof(float));
                if (FaultThrow.IsCreated) UnsafeUtility.MemCpy(FaultThrow.GetUnsafePtr(), b.FaultThrow, DensityLayout.Columns * sizeof(float));
            }

            if (Datum.IsCreated){
                bool datum = Terrain.Geology.IsCreated && WorldGen.Strata.Count > 0;
                for (int c = 0; c < DensityLayout.Columns; c++) Datum[c] = datum ? b.Datum[c] : float.NaN;
            }

            if (Features.IsCreated){
                UnsafeUtility.MemCpy(Features.GetUnsafePtr(), b.Features, b.FeatureCount * sizeof(Feature));
                FeatureCounts[0] = b.FeatureCount;
            }

            if (Passes >= DensityChunk.PassTerrain){
                if (CaveBiomeCells.IsCreated) UnsafeUtility.MemCpy(CaveBiomeCells.GetUnsafePtr(), b.CaveBiomes, CaveBiomes.PaddedCells);
                if (BlockState.IsCreated) UnsafeUtility.MemCpy(BlockState.GetUnsafePtr(), b.BlockState, BlockState.Length);
                UnsafeUtility.MemCpy(Solid.GetUnsafePtr(), b.Solid, DensityLayout.Voxels);
                UnsafeUtility.MemCpy(Heightmap.GetUnsafePtr(), b.Heightmap, DensityLayout.Columns * sizeof(short));
            }

            if (Passes >= DensityChunk.PassBiomes && WorldGen.Layout.HasBoxes){
                const int padded = DensityLayout.BiomeSpan * DensityLayout.BiomeSpan;
                UnsafeUtility.MemCpy(PaddedHard.GetUnsafePtr(), b.Hard, padded);
                UnsafeUtility.MemCpy(PaddedWet.GetUnsafePtr(), b.Wet, padded);
                const int lattice = DensityLayout.BiomeLattice, size = DensityLayout.LatticeSize, offset = DensityLayout.BiomeLatticeOffset;
                for (int p = 0; p < 5; p++){
                    int slot = Terrain.ClimateSlot(p);
                    for (int z = 0; z < lattice; z++)
                    for (int x = 0; x < lattice; x++)
                        BiomeClimate[(p * lattice + z) * lattice + x] = slot < 0 ? 0f : b.Lattice[slot * size * size + (z + offset) * size + x + offset];
                }
            }

            if (Passes >= DensityChunk.PassBlend && WorldGen.Layout.HasBoxes){
                UnsafeUtility.MemCpy(Surface.GetUnsafePtr(), b.Surface, DensityLayout.Columns);
                UnsafeUtility.MemCpy(BlendBiomes.GetUnsafePtr(), b.BlendBiomes, DensityLayout.Columns * sizeof(int4));
                UnsafeUtility.MemCpy(BlendWeights.GetUnsafePtr(), b.BlendWeights, DensityLayout.Columns * sizeof(float4));
                bool border = counters.Biomes.BorderColumns > 0;
                for (int c = 0; c < DensityLayout.Columns; c++) Border[c] = border ? b.Border[c] : float.NaN;
            }

            if (Passes >= DensityChunk.PassSurface && WorldGen.Layout.HasBoxes && WorldGen.SurfaceRules.HasRules)
                for (int x = 0; x < DensityLayout.ChunkSize; x++)
                for (int z = 0; z < DensityLayout.ChunkSize; z++){
                    int c = x * DensityLayout.ChunkSize + z;
                    Biome.BiomeDef surfaceDef = WorldGen.Layout.Defs[b.Surface[c]];
                    float iceLimit = SurfacePass.IceLimit(WorldGen.SurfaceRules, surfaceDef, ref b, x, z, out float iceWobble);
                    // The ice at the column's water level, a local lake's included (§10.18); lava never freezes.
                    int level = LocalFluid.Level(b, x, z, WorldGen.WaterLevel);
                    SurfacePass.ColumnClimate(WorldGen.SurfaceRules, ref b, x, z, level, iceLimit, iceWobble, out float t, out int snow,
                        out int tree, out int rise, out bool ice, out int iceSnow, out int snowDepth);
                    if (LocalFluid.IsLava(b, x, z, WorldGen.WaterLevel)) ice = false;
                    ColumnTemperature[c] = t;
                    SnowLine[c] = (short)snow;
                    TreeLine[c] = (short)tree;
                    TreeLineWobble[c] = SurfacePass.TreeLineWobble(WorldGen.SurfaceRules, ref b, x, z);
                    Rise[c] = (byte)math.min(255, rise);
                    IceCold[c] = ice ? (byte)math.min(255, 1 + iceSnow) : (byte)0;
                    SnowDepth[c] = (byte)math.min(255, snowDepth);
                    // Rivers follow the sea's level, as the surface pass's frozen_river flag does.
                    FrozenRiver[c] = SurfacePass.FrozenRiverAt(WorldGen.SurfaceRules, ref b, x, z, WorldGen.WaterLevel) ? (byte)1 : (byte)0;
                }

            if (ProbeFlora && Passes >= DensityChunk.PassFill){
                DensityWorkCounters probe = default;
                FloraPass.Probe(default(TPrograms), Terrain, GraphCode.Of(Terrain.Graph), WorldGen, Origin, ref b, ref probe, (int*)FloraRule.GetUnsafePtr(),
                    (byte*)FloraAnchor.GetUnsafePtr(), (short*)FloraTop.GetUnsafePtr(), (short*)RingHeights.GetUnsafePtr(), (byte*)RingRunBelow.GetUnsafePtr(),
                    (byte*)OwnRaw.GetUnsafePtr(), (byte*)RingCarved.GetUnsafePtr());
                SeamProbe.All(default(TPrograms), Terrain, GraphCode.Of(Terrain.Graph), WorldGen, Origin, (byte*)Seam.GetUnsafePtr(), ref b, ref probe);
                ShorePass.Make(ref b);
                b.Shore.Missing = ~b.Shore.Known;
                ShorePass.Fill(default(TPrograms), Terrain, GraphCode.Of(Terrain.Graph), WorldGen.Seed, Origin, WorldGen.WaterLevel, ref b, ref probe);
                b.Shore.CopyTo((byte*)ShoreWet.GetUnsafePtr());
            }

            b.Dispose();
            Counters[0] = counters;
        }
    }

    /// <summary>The density generator's chunk as the jobs run it.</summary>
    internal static unsafe class DensityChunk{
        /// <summary>
        ///     Last pass to run: P1; P4's terrain; the biomes (P2); the blend (P3); the surface fill with the cut (P5, no
        ///     deep slate, strata, ores or bottom layer); the whole fill.
        /// </summary>
        public const int PassP1 = 1, PassTerrain = 2, PassBiomes = 3, PassBlend = 4, PassSurface = 5, PassFill = 6;

        /// <summary>
        ///     All passes for the chunk whose first column is <paramref name="origin" />, into <paramref name="voxels" />
        ///     and the hard biomes into <paramref name="biomes" /> ([x · 32 + z]).
        /// </summary>
        /// <returns>The layer from which on every voxel of the chunk is air (see <see cref="Run" />).</returns>
        public static int Generate<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in WorldGenConfig worldGen, int2 origin,
            NativeArray<ushort> voxels, NativeArray<byte> biomes, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            DensityChunkBuffers buffers = DensityChunkBuffers.Allocate(terrain.Graph, Allocator.Temp);
            int airFrom = Run(programs, terrain, worldGen, origin, PassFill, voxels, biomes, ref buffers, ref counters);
            buffers.Dispose();
            return airFrom;
        }

        /// <summary>
        ///     The passes up to <paramref name="passes" />, on buffers the caller allocated. The terrain runs before the
        ///     biomes (they only share P1's lattice), so the terrain rows of the benchmark keep their meaning. Without a
        ///     layout (v1 settings, tests of the terrain alone) the biome passes are skipped and the fill is the plain density fill.
        /// </summary>
        /// <returns>
        ///     After the fill, the layer from which on every voxel of the chunk is air: the highest
        ///     <see cref="SurfacePass.AirFrom" /> of its columns (DEC-232), raised over the flora. The chunk height when the fill did not run.
        /// </returns>
        public static int Run<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in WorldGenConfig worldGen, int2 origin, int passes,
            NativeArray<ushort> voxels, NativeArray<byte> biomes, ref DensityChunkBuffers b, ref DensityWorkCounters counters)
            where TPrograms : struct, IGraphPrograms{
            GraphCode code = GraphCode.Of(terrain.Graph);
            b.Loose.Start(worldGen, b.Allocator);
            // The feature list (§10.11) first: its point programs read the unfeatured world, and its node features
            // shape P1's lattice through the feature channels (AD-148) and hold the local fluid (AD-189). The
            // strata bodies of P6b read it too.
            b.TubeSegmentCount = b.LavaFlowCount = 0;
            FeatureList.Run(programs, code, terrain, worldGen, origin, ref b);
            LocalFluid.Build(b.FeatureTypes, origin, ref b);
            DensityPasses.Columns(programs, terrain, code, worldGen.Seed, origin - DensityLayout.Padding, DensityLayout.LatticeSize, ref b, ref counters.Graph);
            // P1g (§10.11): the geology facts per column from P1's lattice, then the strata datum (AD-80).
            GeologyPass.Run(terrain.Geology, ref b);
            Strata.Datum(programs, code, terrain, worldGen, origin, ref b);
            if (passes < PassTerrain) return ChunkHeight;
            DensityPasses.Terrain(programs, terrain, code, worldGen.Seed, origin, ref b, ref counters);
            // The caves decide every carved voxel here (Solid 2, 3, 4, or 1 where sealed); the surface pass fills the
            // uncut terrain and cuts them after its rules (§10.16).
            UnsafeUtility.MemClear(b.CutCells, DensityLayout.CellColumns * DensityLayout.CellColumns);
            b.CarveFlipAny = 0;
            b.PoolCount = b.RimVoxelCount = 0;
            // The dressing reads the cells round the chunk too: a voxel's lookup moves by up to 4 blocks.
            if (worldGen.Caves.Enabled)
                CaveBiomes.Fill(terrain, worldGen.Seed, origin, b.Lattice, worldGen.Caves.Dressing ? 1 : b.CaveBiomeRing, b.CaveBiomes, ref counters.Caves);
            else UnsafeUtility.MemClear(b.CaveBiomes, CaveBiomes.PaddedCells);
            if (worldGen.Caves.Enabled){
                HighlightPass.Biomes(origin, worldGen.Caves.Dressing ? 1 : b.CaveBiomeRing, ref b);
                CavePass.Run(programs, terrain, code, worldGen.Seed, origin, worldGen.Caves.LavaLevel, ref b, ref counters);
                CanyonPass.Run(programs, terrain, code, worldGen.Caves, worldGen.Seed, origin, math.clamp(worldGen.WaterLevel, 0, ChunkHeight), ref b, ref counters);
                CaveCarverPass.Run(terrain, worldGen.Caves, worldGen.Seed, origin, math.clamp(worldGen.WaterLevel, 0, ChunkHeight), ref b, ref counters);
                // §10.18: the volcanoes' lava tubes, carved air before the skin keeps it from water.
                VolcanoCarvePass.Tubes(programs, terrain, code, worldGen.Seed, origin, math.clamp(worldGen.WaterLevel, 0, ChunkHeight), worldGen.Caves.LavaLevel,
                    ref b, ref counters);
                // §10.19: the dolines' shafts, carved air too.
                DolineCarvePass.Run(origin, ref b, ref counters);
                // §10.19: the cave highlights' halls and clefts.
                HighlightPass.Carve(origin, worldGen.Caves.LavaLevel, ref b, ref counters);
                // §10.17: the sea caves' volume, rock between every carver's space and water (after all carvers), then the
                // sea caves flood.
                int sea = math.clamp(worldGen.WaterLevel, 0, ChunkHeight);
                SeaCavePass.Prepare(programs, terrain, code, worldGen.Caves, worldGen.Seed, origin, sea, ref b, ref counters);
                WaterSkinPass.Run(programs, terrain, code, worldGen.Caves, worldGen.Seed, origin, sea, ref b, ref counters);
                SeaCavePass.Carve(origin, sea, ref b, ref counters);
                HighlightPass.Hold(ref b);
                // P4c/P4d (§10.8): the aquifer state of the carved air and the seal.
                AquiferPass.Run(programs, terrain, code, worldGen.Caves, worldGen.Seed, origin, math.clamp(worldGen.WaterLevel, 0, ChunkHeight), ref b, ref counters);
                // §10.19: the highlights' lakes, sealed from the other caves.
                HighlightPass.Fill(worldGen.Caves, worldGen.Seed, origin, ref b, ref counters);
                // §10.19: the river stretches of the karst galleries.
                RiverStretchPass.Run(terrain, worldGen.Caves, worldGen.Seed, origin, ref b, ref counters);
                // §10.17: pools of water in flat cave and canyon floors, after the seal.
                FloorPoolPass.Run(worldGen.Caves, worldGen.Seed, origin, ref b, ref counters);
                // §10.19: the rimstone terraces of karst caves, a pool kind of their own.
                RimstonePass.Run(worldGen.Caves, worldGen.Seed, origin, ref b, ref counters);
                // §10.18: the magma chambers and active vent pipes with their own seal, after the aquifer and the pools.
                VolcanoCarvePass.Deep(origin, ref b, ref counters);
            }

            // §10.18: where rising land ends the arms of the lava flows, for the dress and the flora.
            VolcanoCarvePass.Flows(programs, terrain, code, worldGen.Seed, origin, ref b, ref counters);
            bool layout = worldGen.Layout.HasBoxes;
            if (passes < PassBiomes) return ChunkHeight;
            if (layout) BiomePasses.Biomes(programs, terrain, code, worldGen.Seed, origin, worldGen.Layout, worldGen.WaterLevel, ref b, ref counters);
            if (passes < PassBlend) return ChunkHeight;
            if (layout){
                DensityPasses.ColumnOutputs(programs, terrain, code, worldGen.Seed, origin, ref b, ref counters.Graph);
                BiomePasses.Blend(programs, terrain, code, worldGen.Seed, origin, worldGen.MaterialMethod == BlendMethod.DistanceBlend, worldGen.MaterialKernel,
                    worldGen.MaterialTaps, ref b, ref counters);
            }

            if (passes < PassSurface) return ChunkHeight;
            if (layout && worldGen.SurfaceRules.HasRules) SurfacePass.Run(worldGen.SurfaceRules, worldGen, origin, ref b, voxels, ref counters.Surface);
            else Fill(b, voxels, worldGen);
            int waterLevel = math.clamp(worldGen.WaterLevel, 0, ChunkHeight);
            int airFrom = 0;
            for (int c = 0; c < DensityLayout.Columns; c++) airFrom = math.max(airFrom, SurfacePass.AirFrom(b, c, waterLevel));
            if (passes < PassFill){
                if (biomes.IsCreated) WriteBiomes(b, biomes, layout);
                return airFrom;
            }

            // P6 (§10.4, §10.6): the obsidian, the deep slate layer, then ores and rock deposits; each replaces its hosts only, after the fill,
            // so carved voxels stay open. Nothing above the chunk's highest non-air layer. The ores and deep rock need
            // caves on; the strata (P6b) do not, so a caves-off world or fixture keeps its bands.
            bool p6 = worldGen.Caves.Enabled;
            int3 at = new(origin.x, 0, origin.y);
            if (p6){
                ChunkPasses.PlaceObsidian(voxels, worldGen);
                ChunkPasses.PlaceDeepSlate(voxels, at, worldGen, airFrom - 1);
            }

            // P6b (§10.10): the strata over the rock hosts, before the veins and ores that cut them.
            Strata.OreFreeSkin oreFree = default;
            if (layout && terrain.Geology.IsCreated) Strata.Run(voxels, worldGen, origin, ref b, airFrom - 1);
            // §10.19: the cave biomes' rock swaps, strata-like lenses before the veins and ores that cut them.
            if (p6) CaveDressing.Swap(voxels, worldGen, origin, ref b, airFrom - 1, ref counters.Caves);
            if (layout && terrain.Geology.IsCreated && p6) oreFree = Strata.SaveOreFree(voxels, worldGen, ref b, airFrom - 1);

            if (p6){
                ChunkPasses.PlaceLargeVeins(voxels, at, worldGen, airFrom - 1, layout ? b.BlendBiomes : null, layout ? b.BlendWeights : null,
                    layout && terrain.Geology.IsCreated ? b.ProvinceWeights : null, layout && terrain.Geology.IsCreated ? b.FaultDistance : null);
                ChunkPasses.PlaceGeodes(programs, voxels, at, worldGen, airFrom - 1, terrain, code, b.Lattice, (DensityChunkBuffers*)UnsafeUtility.AddressOf(ref b), ref counters);
                ChunkPasses.PlaceOres(voxels, at, worldGen, airFrom - 1, layout ? b.Hard : null);
                // DEC-367: the surface of the ore-free biomes (the Badlands) keeps no ores, large veins or geodes.
                Strata.RestoreOreFree(voxels, ref oreFree);
            }

            // P6f (§10.19): the cave dressing, the rows of every cave biome over the rock next to carved air; before the cone
            // rock, which takes the dressing back inside a volcano's body, pipe, plug and dykes.
            if (p6) CaveDressing.Run(voxels, worldGen, origin, ref b, airFrom - 1, ref counters.Caves);

            // P6v (§10.18): the volcanoes' cone rock over the foreign rock the passes above left in the cone, and its nests.
            if (layout) VolcanoBody.Run(voxels, worldGen, origin, ref b, airFrom - 1);

            // P6v (§10.18): the volcanoes' surface dress on the cone rock; its column fields raise the islands' coasts.
            if (layout) airFrom = VolcanoDress.Run(voxels, worldGen, origin, ref b, airFrom);

            // P6v (§10.19, DEC-584): what lies on the lava tubes' basalt.
            if (layout && p6) TubeDress.Run(voxels, worldGen, origin, ref b, airFrom - 1);

            // P6v (§10.18): the deep sea's vent fields, their basalt, magma and chimneys on the sea floor.
            if (layout) VentDress.Run(voxels, worldGen, origin, ref b);

            // P6v (§10.19): the limestone of the dolines.
            if (layout && p6) DolineDress.Run(voxels, worldGen, origin, ref b);

            // P6h (§10.19): the domes' dripstone columns and the glow-worms over the mossy lakes.
            if (p6 && worldGen.Caves.Enabled && worldGen.Caves.Dressing) HighlightDress.Run(voxels, worldGen, origin, ref b, ref counters.Caves);

            // P6e (§10.18, AD-239): the geothermal fields' colour springs, geysers and pools, each column from the part records alone, and the
            // volcano fields' terraces from the uncut ground too (DEC-865).
            if (layout) airFrom = ColourSprings.Run(programs, terrain, code, voxels, worldGen, origin, ref b, ref counters, airFrom);

            // P6c (§10.10): the ponds and salt pans, cut last so no later pass fills or covers them.
            if (layout) Ponds.Run(voxels, worldGen, origin, ref b);

            // P6d (§10.10): the petrified logs, after the ores and the ore-free skin, so nothing undoes them.
            if (layout) PetrifiedLogs.Run(voxels, worldGen, origin, ref b);

            // P8 (§11.4): the flora, last, on the final ground; the ring around the chunk decides as its owners do.
            if (layout) airFrom = math.max(airFrom, FloraPass.Run(programs, terrain, code, worldGen, origin, voxels, ref b, ref counters));

            // P8s (§10.19): the beaches of the surf caves and the life of the blue holes and grottos, over what the caves' dressing left there.
            if (p6) SeaCaveDress.Run(voxels, worldGen, origin, ref b, ref counters.Caves);

            // P8c (§10.19): what stands and hangs in the caves, on the finished ground and never over water, lava or a plant.
            if (p6) CaveDecor.Run(voxels, worldGen, terrain, origin, ref b, airFrom - 1, ref counters.Caves);

            ChunkPasses.ApplyBottomLayer(voxels, new int3(origin.x, 0, origin.y), worldGen);
            if (biomes.IsCreated) WriteBiomes(b, biomes, layout);
            return airFrom;
        }

        /// <summary>
        ///     The hard biome of every chunk column ([x · 32 + z]); 255 (none) is stored as 0, without a layout all 0. When
        ///     <paramref name="biomes" /> holds twice the columns, the second half takes the surface-source biomes (§12), and
        ///     what follows the cave biomes of the chunk's cells (§10.19).
        /// </summary>
        private static void WriteBiomes(in DensityChunkBuffers b, NativeArray<byte> biomes, bool layout){
            const int n = DensityLayout.ChunkSize;
            bool surface = biomes.Length >= 2 * DensityLayout.Columns;
            if (biomes.Length >= 2 * DensityLayout.Columns + CaveBiomes.Cells)
                for (int x = 0; x < CaveBiomes.CellsXZ; x++)
                for (int z = 0; z < CaveBiomes.CellsXZ; z++)
                for (int y = 0; y < CaveBiomes.CellsY; y++)
                    biomes[2 * DensityLayout.Columns + CaveBiomes.Index(x, y, z)] = b.CaveBiomes[CaveBiomes.PaddedIndex(x, y, z)];
            for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++){
                byte id = layout ? b.Hard[(z + DensityLayout.BiomePadding) * DensityLayout.BiomeSpan + x + DensityLayout.BiomePadding] : (byte)0;
                biomes[x * n + z] = id == 255 ? (byte)0 : id;
                if (!surface) continue;
                byte s = layout ? b.Surface[x * n + z] : (byte)0;
                biomes[DensityLayout.Columns + x * n + z] = s == 255 ? biomes[x * n + z] : s;
            }
        }

        /// <summary>
        ///     The fill without a layout or surface rules: terrain is <see cref="WorldGenConfig.DensityStoneVoxel" />, an open voxel below
        ///     the column's water level (the sea's or a local fluid's, §10.18) is its fluid, the rest air. Same [x][z][y] layout as the voxel buffer.
        /// </summary>
        private static void Fill(in DensityChunkBuffers b, NativeArray<ushort> voxels, in WorldGenConfig worldGen){
            ushort stone = worldGen.DensityStoneVoxel, water = worldGen.WaterVoxel, lava = worldGen.Caves.LavaVoxel;
            int sea = math.clamp(worldGen.WaterLevel, 0, ChunkHeight);
            ushort* to = (ushort*)voxels.GetUnsafePtr();
            for (int c = 0; c < DensityLayout.Columns; c++){
                byte* from = b.Solid + c * ChunkHeight;
                ushort* column = to + c * ChunkHeight;
                int waterLevel = LocalFluid.ColumnLevel(b, c, sea);
                ushort fluid = LocalFluid.IsLava(b, c / DensityLayout.ChunkSize, c % DensityLayout.ChunkSize, sea) ? lava : water;
                for (int y = 0; y < ChunkHeight; y++) column[y] = from[y] == 1 ? stone : SurfacePass.Open(from[y], y, waterLevel, water, lava, fluid);
            }
        }
    }
}
