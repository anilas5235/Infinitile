using System;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>One chunk of the density generator with its terrain flags, heightmap, voxels and work counters.</summary>
    internal sealed class DensityProbeResult : IDisposable{
        public int2 Origin;

        /// <summary>[x][z][y] (y contiguous), 1 for terrain.</summary>
        public NativeArray<byte> Solid;

        /// <summary>[x · 32 + z]: the top terrain voxel, −1 for none.</summary>
        public NativeArray<short> Heightmap;

        /// <summary>[x][z][y] voxel ids of the placeholder fill (only with <see cref="DensityChunk.PassFill" />).</summary>
        public NativeArray<ushort> Voxels;

        /// <summary>[x · 32 + z]: the hard biome (with <see cref="DensityChunk.PassFill" /> and a layout).</summary>
        public NativeArray<byte> Biomes;

        /// <summary>[x · 32 + z]: the surface-source biome (from <see cref="DensityChunk.PassBlend" />).</summary>
        public NativeArray<byte> Surface;

        /// <summary>[z][x] over the padded biome map (96², chunk − 32): hard biomes and wet flags (from <see cref="DensityChunk.PassBiomes" />).</summary>
        public NativeArray<byte> PaddedHard, PaddedWet;

        /// <summary>[parameter][z][x] over the biome lattice (25², chunk − 32, step 4): the climate P2 read (from <see cref="DensityChunk.PassBiomes" />).</summary>
        public NativeArray<float> BiomeClimate;

        /// <summary>Parameter <paramref name="p" /> (T, F, C, E, W) at biome lattice point (<paramref name="i" />, <paramref name="j" />), i and j in 0 … 16.</summary>
        public float ClimateAt(int p, int i, int j){
            return BiomeClimate[(p * DensityLayout.BiomeLattice + j) * DensityLayout.BiomeLattice + i];
        }

        /// <summary>[x · 32 + z]: the blend's 4 largest weights (from <see cref="DensityChunk.PassBlend" />).</summary>
        public NativeArray<int4> BlendBiomes;

        public NativeArray<float4> BlendWeights;

        /// <summary>[z · 32 + x]: the blend's border threshold (from <see cref="DensityChunk.PassBlend" />); NaN where the border did not run.</summary>
        public NativeArray<float> Border;

        /// <summary>[x · 32 + z], with surface rules (from <see cref="DensityChunk.PassFill" />): T, snow line, tree line, rise, ice flag (0 no ice, else 1 + the snow layers on it before the cover's limit), the bank rule's frozen_river flag (0 / 1), and the snow depth on the column's top (<see cref="SurfaceRules.SnowLayers" />, before an action's add and limit; 0 where it is not cold).</summary>
        public NativeArray<float> ColumnTemperature;

        public NativeArray<short> SnowLine, TreeLine;
        public NativeArray<byte> Rise, IceCold, FrozenRiver, SnowDepth;

        /// <summary>[x · 32 + z], with surface rules (from <see cref="DensityChunk.PassFill" />): the tree-line wobble the rules add to the tree line and to a <c>y_above</c> with that wobble.</summary>
        public NativeArray<float> TreeLineWobble;

        /// <summary>[value][lz][lx] over the padded lattice (25², chunk − 32, step 4): every lattice value P1 computed.</summary>
        public NativeArray<float> Lattice;

        /// <summary>Lattice value <paramref name="value" /> at padded lattice point (<paramref name="i" />, <paramref name="j" />), column chunk − 32 + 4 · (i, j).</summary>
        public float LatticeAt(int value, int i, int j){
            return Lattice[(value * DensityLayout.LatticeSize + j) * DensityLayout.LatticeSize + i];
        }

        /// <summary>[x · 32 + z], P1g (§10.11): the province, its border weights, the fault side, distance and region flag, and the datum's jump.</summary>
        public NativeArray<byte> Province, FaultRegion;

        public NativeArray<float4> ProvinceWeights;
        public NativeArray<sbyte> FaultSide;
        public NativeArray<float> FaultDistance, FaultThrow;

        /// <summary>[x · 32 + z]: P1g's strata datum (AD-80); NaN without the geology outputs or strata rules.</summary>
        public NativeArray<float> Datum;

        /// <summary>P1g's feature list (§10.11): the first <see cref="FeatureCount" /> entries.</summary>
        public NativeArray<Engine.Scripts.WorldGen.Geology.Feature> Features;

        public NativeArray<int> FeatureCounts;

        public int FeatureCount => FeatureCounts.IsCreated ? FeatureCounts[0] : 0;

        /// <summary>
        ///     With <see cref="DensityProbe.RunFlora" />: the flora decisions and the ring around the chunk as the flora pass
        ///     sees them (<see cref="FloraPass.Probe{TPrograms}" /> gives the layouts).
        /// </summary>
        public NativeArray<int> FloraRule;

        public NativeArray<byte> FloraAnchor, RingRunBelow, OwnRaw, RingCarved;
        public NativeArray<short> FloraTop, RingHeights;

        /// <summary>With <see cref="DensityProbe.RunFlora" />: the states of the columns beside the chunk (<see cref="SeamProbe.All{TPrograms}" />).</summary>
        public NativeArray<byte> Seam;

        /// <summary>
        ///     With <see cref="DensityProbe.RunFlora" />: the wet columns a beach can read, all of them computed, [z][x] over <see cref="ShoreMap.Side" />
        ///     from <see cref="ShoreMap.Margin" /> before the chunk: 0 dry, 1 wet.
        /// </summary>
        public NativeArray<byte> ShoreWet;

        /// <summary>The cave biomes of the chunk's cells and the ring around it (from <see cref="DensityChunk.PassTerrain" />).</summary>
        public NativeArray<byte> CaveBiomeCells;

        /// <summary>The blocks' states (<see cref="DensityChunkBuffers.BlockState" />, from <see cref="DensityChunk.PassTerrain" />).</summary>
        public NativeArray<byte> BlockState;

        /// <summary>The cave biome of world cell <paramref name="cell" /> (blocks / 8), which lies in the chunk or one cell beside it.</summary>
        public CaveBiome CaveBiomeOf(int3 cell){
            return (CaveBiome)CaveBiomeCells[CaveBiomes.PaddedIndex(cell.x - (Origin.x >> 3), cell.y, cell.z - (Origin.y >> 3))];
        }

        /// <summary>[0]: what the chunk job takes as the air layer (<see cref="DensityChunk.Run{TPrograms}" />'s result).</summary>
        public NativeArray<int> AirFromStore;

        public int AirFrom => AirFromStore[0];

        public DensityWorkCounters Counters;

        /// <summary>The hard biome of padded column (<paramref name="x" />, <paramref name="z" />) relative to the chunk origin (−32 … 63).</summary>
        public byte PaddedHardAt(int x, int z){
            return PaddedHard[(z + DensityLayout.BiomePadding) * DensityLayout.BiomeSpan + x + DensityLayout.BiomePadding];
        }

        public bool PaddedWetAt(int x, int z){
            return PaddedWet[(z + DensityLayout.BiomePadding) * DensityLayout.BiomeSpan + x + DensityLayout.BiomePadding] != 0;
        }

        public bool IsSolid(int x, int y, int z){
            return Solid[(x * DensityLayout.ChunkSize + z) * DensityLayout.Height + y] != 0;
        }

        public void Dispose(){
            if (Solid.IsCreated) Solid.Dispose();
            if (Heightmap.IsCreated) Heightmap.Dispose();
            if (Voxels.IsCreated) Voxels.Dispose();
            if (Biomes.IsCreated) Biomes.Dispose();
            if (Surface.IsCreated) Surface.Dispose();
            if (PaddedHard.IsCreated) PaddedHard.Dispose();
            if (PaddedWet.IsCreated) PaddedWet.Dispose();
            if (BiomeClimate.IsCreated) BiomeClimate.Dispose();
            if (BlendBiomes.IsCreated) BlendBiomes.Dispose();
            if (BlendWeights.IsCreated) BlendWeights.Dispose();
            if (Border.IsCreated) Border.Dispose();
            if (ColumnTemperature.IsCreated) ColumnTemperature.Dispose();
            if (SnowLine.IsCreated) SnowLine.Dispose();
            if (TreeLine.IsCreated) TreeLine.Dispose();
            if (TreeLineWobble.IsCreated) TreeLineWobble.Dispose();
            if (Rise.IsCreated) Rise.Dispose();
            if (IceCold.IsCreated) IceCold.Dispose();
            if (FrozenRiver.IsCreated) FrozenRiver.Dispose();
            if (SnowDepth.IsCreated) SnowDepth.Dispose();
            if (Lattice.IsCreated) Lattice.Dispose();
            if (Province.IsCreated) Province.Dispose();
            if (FaultRegion.IsCreated) FaultRegion.Dispose();
            if (ProvinceWeights.IsCreated) ProvinceWeights.Dispose();
            if (FaultSide.IsCreated) FaultSide.Dispose();
            if (FaultDistance.IsCreated) FaultDistance.Dispose();
            if (FaultThrow.IsCreated) FaultThrow.Dispose();
            if (Datum.IsCreated) Datum.Dispose();
            if (Features.IsCreated) Features.Dispose();
            if (FeatureCounts.IsCreated) FeatureCounts.Dispose();
            if (FloraRule.IsCreated) FloraRule.Dispose();
            if (FloraAnchor.IsCreated) FloraAnchor.Dispose();
            if (FloraTop.IsCreated) FloraTop.Dispose();
            if (RingHeights.IsCreated) RingHeights.Dispose();
            if (RingRunBelow.IsCreated) RingRunBelow.Dispose();
            if (OwnRaw.IsCreated) OwnRaw.Dispose();
            if (RingCarved.IsCreated) RingCarved.Dispose();
            if (Seam.IsCreated) Seam.Dispose();
            if (ShoreWet.IsCreated) ShoreWet.Dispose();
            if (AirFromStore.IsCreated) AirFromStore.Dispose();
            if (CaveBiomeCells.IsCreated) CaveBiomeCells.Dispose();
            if (BlockState.IsCreated) BlockState.Dispose();
        }
    }

    /// <summary>
    ///     Runs the density generator on single chunks, synchronously, for the tests, the benchmarks and the preview:
    ///     the same passes as <see cref="DensityChunkJob{TPrograms}" />.
    /// </summary>
    internal static class DensityProbe{
        /// <summary>
        ///     The chunk whose first column is <paramref name="origin" /> (a multiple of 4), with the generated code where
        ///     it fits <paramref name="graph" /> (unless <paramref name="interpreterOnly" />), else in the interpreter.
        /// </summary>
        public static DensityProbeResult Run(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 origin, int passes = DensityChunk.PassFill,
            bool interpreterOnly = false){
            return !interpreterOnly && GraphEvaluator.HasGeneratedCode(graph)
                ? Run<ShippedNoiseGraphCode>(graph, worldGen, origin, passes)
                : Run<InterpretedPrograms>(graph, worldGen, origin, passes);
        }

        /// <summary>The whole chunk with the flora pass's decisions and ring (<see cref="DensityProbeResult.FloraRule" /> and the rest).</summary>
        public static DensityProbeResult RunFlora(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 origin){
            return GraphEvaluator.HasGeneratedCode(graph)
                ? Run<ShippedNoiseGraphCode>(graph, worldGen, origin, DensityChunk.PassFill, true)
                : Run<InterpretedPrograms>(graph, worldGen, origin, DensityChunk.PassFill, true);
        }

        /// <summary>The chunk with the programs <typeparamref name="TPrograms" />, which must fit <paramref name="graph" />.</summary>
        public static DensityProbeResult Run<TPrograms>(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 origin, int passes = DensityChunk.PassFill,
            bool flora = false) where TPrograms : struct, IGraphPrograms{
            DensityProbeJob<TPrograms> job = Create<TPrograms>(graph, worldGen, origin, passes, out DensityProbeResult result);
            job.ProbeFlora = flora;
            NativeArray<DensityWorkCounters> counters = job.Counters;
            try{
                job.Run();
                result.Counters = counters[0];
            }
            catch{
                result.Dispose();
                throw;
            }
            finally{
                counters.Dispose();
            }

            return result;
        }

        /// <summary>
        ///     A probe job with its output buffers (owned by <paramref name="result" />) and a counter store of one the
        ///     caller disposes (<see cref="DensityProbeJob{TPrograms}.Counters" />).
        /// </summary>
        public static DensityProbeJob<TPrograms> Create<TPrograms>(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 origin, int passes,
            out DensityProbeResult result) where TPrograms : struct, IGraphPrograms{
            if (origin.x % 4 != 0 || origin.y % 4 != 0) throw new ArgumentException("A chunk origin must be a multiple of 4.");
            // The interpreter (code hash 0) runs any graph.
            if (default(TPrograms).CodeHash != 0 && !GraphEvaluator.Fits<TPrograms>(graph))
                throw new ArgumentException($"{typeof(TPrograms).Name} was generated from another graph; regenerate it.");
            if (!DensityTerrainGraph.TryCreate(graph, out DensityTerrainGraph terrain, out string error)) throw new ArgumentException(error);
            string featureError = Engine.Scripts.WorldGen.Geology.FeatureList.Bind(worldGen.Features, graph);
            if (featureError != null) throw new ArgumentException(featureError);
            string strataError = Engine.Scripts.WorldGen.Geology.Strata.Bind(worldGen.Strata, graph);
            if (strataError != null) throw new ArgumentException(strataError);
            result = new DensityProbeResult{
                Origin = origin,
                Solid = new NativeArray<byte>(DensityLayout.Voxels, Allocator.TempJob),
                Heightmap = new NativeArray<short>(DensityLayout.Columns, Allocator.TempJob),
                Voxels = new NativeArray<ushort>(DensityLayout.Voxels, Allocator.TempJob),
                Biomes = new NativeArray<byte>(DensityLayout.Columns, Allocator.TempJob),
                Surface = new NativeArray<byte>(DensityLayout.Columns, Allocator.TempJob),
                PaddedHard = new NativeArray<byte>(DensityLayout.BiomeSpan * DensityLayout.BiomeSpan, Allocator.TempJob),
                PaddedWet = new NativeArray<byte>(DensityLayout.BiomeSpan * DensityLayout.BiomeSpan, Allocator.TempJob),
                BiomeClimate = new NativeArray<float>(5 * DensityLayout.BiomeLattice * DensityLayout.BiomeLattice, Allocator.TempJob),
                BlendBiomes = new NativeArray<int4>(DensityLayout.Columns, Allocator.TempJob),
                BlendWeights = new NativeArray<float4>(DensityLayout.Columns, Allocator.TempJob),
                Border = new NativeArray<float>(DensityLayout.Columns, Allocator.TempJob),
                ColumnTemperature = new NativeArray<float>(DensityLayout.Columns, Allocator.TempJob),
                SnowLine = new NativeArray<short>(DensityLayout.Columns, Allocator.TempJob),
                TreeLine = new NativeArray<short>(DensityLayout.Columns, Allocator.TempJob),
                TreeLineWobble = new NativeArray<float>(DensityLayout.Columns, Allocator.TempJob),
                Rise = new NativeArray<byte>(DensityLayout.Columns, Allocator.TempJob),
                IceCold = new NativeArray<byte>(DensityLayout.Columns, Allocator.TempJob),
                FrozenRiver = new NativeArray<byte>(DensityLayout.Columns, Allocator.TempJob),
                SnowDepth = new NativeArray<byte>(DensityLayout.Columns, Allocator.TempJob),
                Lattice = new NativeArray<float>(math.max(1, graph.Tables.LatticeValueCount) * DensityLayout.LatticeSize * DensityLayout.LatticeSize,
                    Allocator.TempJob),
                Province = new NativeArray<byte>(DensityLayout.Columns, Allocator.TempJob),
                FaultRegion = new NativeArray<byte>(DensityLayout.Columns, Allocator.TempJob),
                ProvinceWeights = new NativeArray<float4>(DensityLayout.Columns, Allocator.TempJob),
                FaultSide = new NativeArray<sbyte>(DensityLayout.Columns, Allocator.TempJob),
                FaultDistance = new NativeArray<float>(DensityLayout.Columns, Allocator.TempJob),
                FaultThrow = new NativeArray<float>(DensityLayout.Columns, Allocator.TempJob),
                Datum = new NativeArray<float>(DensityLayout.Columns, Allocator.TempJob),
                Features = new NativeArray<Engine.Scripts.WorldGen.Geology.Feature>(Engine.Scripts.WorldGen.Geology.FeatureList.ChunkCapacity, Allocator.TempJob),
                FeatureCounts = new NativeArray<int>(1, Allocator.TempJob),
                AirFromStore = new NativeArray<int>(1, Allocator.TempJob),
                CaveBiomeCells = new NativeArray<byte>(CaveBiomes.PaddedCells, Allocator.TempJob),
                BlockState = new NativeArray<byte>(DensityLayout.CellColumns * DensityLayout.CellColumns * DensityLayout.BlocksPerColumn, Allocator.TempJob),
                FloraRule = new NativeArray<int>(FloraPass.ProbeGridSide * FloraPass.ProbeGridSide, Allocator.TempJob),
                FloraAnchor = new NativeArray<byte>(FloraPass.ProbeGridSide * FloraPass.ProbeGridSide, Allocator.TempJob),
                FloraTop = new NativeArray<short>(FloraPass.ProbeGridSide * FloraPass.ProbeGridSide, Allocator.TempJob),
                RingHeights = new NativeArray<short>(FloraRing.Side * FloraRing.Side, Allocator.TempJob),
                RingRunBelow = new NativeArray<byte>(FloraRing.Side * FloraRing.Side, Allocator.TempJob),
                OwnRaw = new NativeArray<byte>(DensityLayout.Columns * FloraPass.ProbeDepth, Allocator.TempJob),
                RingCarved = new NativeArray<byte>((DensityLayout.ChunkSize + 2 * FloraPass.ProbeReach) * (DensityLayout.ChunkSize + 2 * FloraPass.ProbeReach) *
                                                   FloraPass.ProbeDepth, Allocator.TempJob),
                Seam = new NativeArray<byte>(4 * DensityLayout.ChunkSize * SeamProbe.ProbeHeight, Allocator.TempJob),
                ShoreWet = new NativeArray<byte>(ShoreMap.Side * ShoreMap.Side, Allocator.TempJob)
            };
            return new DensityProbeJob<TPrograms>{
                Terrain = terrain,
                WorldGen = worldGen,
                Origin = origin,
                Passes = passes,
                Repeat = 1,
                Solid = result.Solid,
                Heightmap = result.Heightmap,
                Voxels = result.Voxels,
                Biomes = result.Biomes,
                Surface = result.Surface,
                PaddedHard = result.PaddedHard,
                PaddedWet = result.PaddedWet,
                BiomeClimate = result.BiomeClimate,
                BlendBiomes = result.BlendBiomes,
                BlendWeights = result.BlendWeights,
                Border = result.Border,
                ColumnTemperature = result.ColumnTemperature,
                SnowLine = result.SnowLine,
                TreeLine = result.TreeLine,
                TreeLineWobble = result.TreeLineWobble,
                Rise = result.Rise,
                IceCold = result.IceCold,
                FrozenRiver = result.FrozenRiver,
                SnowDepth = result.SnowDepth,
                Lattice = result.Lattice,
                Province = result.Province,
                FaultRegion = result.FaultRegion,
                ProvinceWeights = result.ProvinceWeights,
                FaultSide = result.FaultSide,
                FaultDistance = result.FaultDistance,
                FaultThrow = result.FaultThrow,
                Datum = result.Datum,
                Features = result.Features,
                FeatureCounts = result.FeatureCounts,
                AirFrom = result.AirFromStore,
                CaveBiomeCells = result.CaveBiomeCells,
                BlockState = result.BlockState,
                FloraRule = result.FloraRule,
                FloraAnchor = result.FloraAnchor,
                FloraTop = result.FloraTop,
                RingHeights = result.RingHeights,
                RingRunBelow = result.RingRunBelow,
                OwnRaw = result.OwnRaw,
                RingCarved = result.RingCarved,
                Seam = result.Seam,
                ShoreWet = result.ShoreWet,
                Counters = new NativeArray<DensityWorkCounters>(1, Allocator.TempJob)
            };
        }
    }
}
