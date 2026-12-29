using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The terrain outputs of a compiled noise graph as the density passes read them (§5.1): the lattice slots of
    ///     preliminary_surface and factor, the terrain marker with its cell height and corner program, A (the bound
    ///     of the 3D noise term) and the y where the top slide starts. With a cave_density output also the cave terms
    ///     of the voxel program (§10, <see cref="CavePass" />).
    /// </summary>
    public struct DensityTerrainGraph{
        public GraphData Graph;

        /// <summary>Lattice slots of preliminary_surface and factor.</summary>
        public int PreliminarySurface, Factor;

        /// <summary>Lattice slot of the river weight (<see cref="GraphOutputs.River" />), −1 without it.</summary>
        public int River;

        /// <summary>Lattice slot of the swamp weight (<see cref="GraphOutputs.SwampWeight" />), −1 without it.</summary>
        public int Swamp;

        /// <summary>Marker slot of terrain_density and its cell height (4 or 8).</summary>
        public int Marker, CellHeight;

        /// <summary>The corner program that computes the terrain marker (alone when the graph has more markers of its height, AD-56).</summary>
        public int CornerProgram;

        /// <summary>A: the most the 3D noise term adds to or takes from the density.</summary>
        public float NoiseBound;

        /// <summary>Below this y the top slide leaves the density unchanged.</summary>
        public float SlideStart;

        /// <summary>The generation top (top_slide_end, AD-45): above it every voxel is air.</summary>
        public float SlideEnd;

        /// <summary>
        ///     Lattice slots of the five climate parameters the biome boxes bound (T, F, C, E, W in
        ///     <see cref="Engine.Scripts.WorldGen.Biomes.BiomeBox" /> order), −1 for a parameter the graph lacks (it reads 0).
        /// </summary>
        public int4 ClimateA;

        public int ClimateW;

        /// <summary>
        ///     The continentalness the feature placement reads (<see cref="GraphOutputs.ContinentalnessUnlifted" />, AD-188):
        ///     the value before any feature lifts it, so a feature's own land never decides where features go; the biome
        ///     continentalness slot when the graph has no unlifted one.
        /// </summary>
        public int PlacementC;

        /// <summary>The lattice slot of <see cref="GraphOutputs.SurfaceUnfeatured" /> (a node feature's base height), −1 without it.</summary>
        public int SurfaceUnfeaturedSlot;

        /// <summary>The lattice slots of <see cref="GraphOutputs.KarstGallery" /> and <see cref="GraphOutputs.KarstGalleryLevel" /> (where a doline stands and its shaft ends), −1 without them.</summary>
        public int2 GallerySlots;

        /// <summary>The column output of the blend's border noise (§12, <see cref="GraphOutputs.BlendBorder" />), −1 without it.</summary>
        public int BorderColumn;

        /// <summary>The column output of the tree line's wobble (<see cref="GraphOutputs.TreeLineWobble" />), −1 without it.</summary>
        public int WobbleColumn;

        /// <summary>The voxel program's register that holds cave_density, −1 when the graph has no caves.</summary>
        public int CaveRegister;

        /// <summary>
        ///     The cave terms: the operands of cave_density's outermost min (one term when it is no min), by the
        ///     voxel-program instruction that computes each (relative to the program's start, ascending) and the
        ///     markers each reads (bit m for marker m).
        /// </summary>
        public FixedList64Bytes<int> TermInstructions;

        public FixedList64Bytes<uint> TermMarkers;

        /// <summary>Markers any cave term reads.</summary>
        public uint CaveMarkers;

        /// <summary>
        ///     The density cover's guard (<see cref="GraphOutputs.CaveCover" />, AD-64): the voxel-program instruction that
        ///     computes the guard smoothstep's input s (relative to the program's start), −1 without a cover; where
        ///     (s − <see cref="CoverGuardFrom" />) · <see cref="CoverGuardScale" /> ≥ 1 the guard is 1, so the cover is 1
        ///     and cave_density does not depend on the terrain marker.
        /// </summary>
        public int CoverGuard;

        public float CoverGuardFrom, CoverGuardScale;

        /// <summary>
        ///     The cover's lerp term (index into the terms, −1 without one): lerp(near, far, cover) with near another term and
        ///     the cover in 0…1, so the lerp lies between near and far. Where far (instruction <see cref="CoverFar" />) is
        ///     surely above 0 the lerp carves only where near carves, so the block needs no terrain corners for it.
        /// </summary>
        public int CoverTerm, CoverFar;

        /// <summary>The cover's own instruction (the max), −1 without a cover.</summary>
        public int CoverInstruction;

        /// <summary>The geology outputs' lattice slots (§10.11, P1g); <see cref="GeologySlots.None" /> when the graph lacks them.</summary>
        public GeologySlots Geology;

        /// <summary>The aquifer outputs' lattice slots (§10.8); <see cref="AquiferSlots.None" /> when the graph lacks them.</summary>
        public AquiferSlots Aquifer;

        /// <summary>
        ///     1 when the lattice program reads <see cref="GraphInputs.Slope" />: P1 then fills the channel from the
        ///     unfeatured surface of its own lattice (AD-266), and the cave carver keeps its voxels near
        ///     the top of flat columns.
        /// </summary>
        public int SlopeInput;

        /// <summary>
        ///     The noise entry of the cave system field (<see cref="CaveSystemNoise" />, AD-260), −1 without it: the cave
        ///     carver starts only where the system field is high enough at the start.
        /// </summary>
        public int CaveSystemEntry;

        /// <summary>The noise that names the cave systems (AD-260).</summary>
        public const string CaveSystemNoise = "cave_system";

        /// <summary>The cave biomes' lattice slots (§10.19); <see cref="CaveBiomeSlots.None" /> when the graph lacks them.</summary>
        public CaveBiomeSlots CaveBiomes;

        public readonly bool HasCaves => CaveRegister >= 0;

        /// <summary>Lattice slot of climate parameter <paramref name="p" /> (0…4), −1 when the graph lacks it.</summary>
        public readonly int ClimateSlot(int p){
            return p < 4 ? ClimateA[p] : ClimateW;
        }

        /// <summary>Lattice slot of climate parameter <paramref name="p" /> as the feature placement reads it (C unlifted).</summary>
        public readonly int PlacementClimateSlot(int p){
            return p == 2 ? PlacementC : ClimateSlot(p);
        }

        /// <summary>Corner layers per corner column: y 0 to the world height in steps of the cell height.</summary>
        public int Layers => GraphLimits.WorldHeight / CellHeight + 1;

        /// <summary>Most cave terms the passes track.</summary>
        public const int MaxTerms = 15;

        /// <summary>The outputs the passes read from the chunk's lattice.</summary>
        private static readonly string[] LatticeOutputs = GraphOutputs.Climate.Concat(GraphOutputs.Geology).Concat(GraphOutputs.Aquifer).Concat(new[]{
            GraphOutputs.PreliminarySurface, GraphOutputs.Factor, GraphOutputs.River, GraphOutputs.SwampWeight, GraphOutputs.ContinentalnessUnlifted, GraphOutputs.SurfaceUnfeatured,
            GraphOutputs.FaultThrow
        }).Concat(GraphOutputs.CaveBiomes).ToArray();

        /// <summary>
        ///     The terrain of <paramref name="graph" />, or false with the reason when the graph has no terrain outputs
        ///     (the compiler has checked them when it has).
        /// </summary>
        public static bool TryCreate(CompiledNoiseGraph graph, out DensityTerrainGraph terrain, out string error){
            terrain = default;
            GraphOutputInfo density = graph.Output(GraphOutputs.TerrainDensity);
            GraphOutputInfo surface = graph.Output(GraphOutputs.PreliminarySurface);
            GraphOutputInfo factor = graph.Output(GraphOutputs.Factor);
            GraphOutputInfo noise = graph.Output(GraphOutputs.TerrainNoise);
            GraphOutputInfo slide = graph.Output(GraphOutputs.TopSlideStart);
            GraphOutputInfo end = graph.Output(GraphOutputs.TopSlideEnd);
            if (density == null || surface == null || factor == null || noise == null || slide == null || end == null){
                error = $"The graph has no terrain: it needs the outputs {string.Join(", ", GraphOutputs.Terrain)}.";
                return false;
            }

            if (surface.LatticeValue < 0 || factor.LatticeValue < 0 || density.Marker < 0){
                error = $"The graph's {GraphOutputs.PreliminarySurface} and {GraphOutputs.Factor} must be lattice values and {GraphOutputs.TerrainDensity} a marker.";
                return false;
            }

            GraphData d = graph.Data;
            int cellHeight = d.MarkerCellHeights[density.Marker];
            terrain = new DensityTerrainGraph{
                Graph = d,
                PreliminarySurface = surface.LatticeValue,
                Factor = factor.LatticeValue,
                River = graph.Output(GraphOutputs.River) is{ BoundOnly: false, LatticeValue: >= 0 } river ? river.LatticeValue : -1,
                Swamp = graph.Output(GraphOutputs.SwampWeight) is{ BoundOnly: false, LatticeValue: >= 0 } swamp ? swamp.LatticeValue : -1,
                Marker = density.Marker,
                CellHeight = cellHeight,
                CornerProgram = d.MarkerPrograms.IsCreated && d.MarkerPrograms.Length > density.Marker
                    ? d.MarkerPrograms[density.Marker]
                    : cellHeight == 4 ? d.CornerProgram4 : d.CornerProgram8,
                NoiseBound = math.max(math.abs(noise.Bounds.Min), math.abs(noise.Bounds.Max)),
                SlideStart = slide.Bounds.Min,
                SlideEnd = end.Bounds.Max,
                ClimateA = new int4(Slot(graph, GraphOutputs.Temperature), Slot(graph, GraphOutputs.Humidity), Slot(graph, GraphOutputs.Continentalness),
                    Slot(graph, GraphOutputs.Erosion)),
                ClimateW = Slot(graph, GraphOutputs.Weirdness),
                PlacementC = Slot(graph, GraphOutputs.ContinentalnessUnlifted) is >= 0 and var unlifted ? unlifted : Slot(graph, GraphOutputs.Continentalness),
                SurfaceUnfeaturedSlot = Slot(graph, GraphOutputs.SurfaceUnfeatured),
                GallerySlots = new int2(Slot(graph, GraphOutputs.KarstGallery), Slot(graph, GraphOutputs.KarstGalleryLevel)),
                BorderColumn = graph.Output(GraphOutputs.BlendBorder) is{ PerColumn: true, ColumnOutput: >= 0 } border ? border.ColumnOutput : -1,
                WobbleColumn = graph.Output(GraphOutputs.TreeLineWobble) is{ PerColumn: true, ColumnOutput: >= 0 } wobble ? wobble.ColumnOutput : -1,
                CaveRegister = -1,
                CoverGuard = -1,
                CoverTerm = -1,
                CoverFar = -1,
                CoverInstruction = -1,
                Geology = GeologySlots.Of(graph),
                Aquifer = AquiferSlots.Of(graph),
                SlopeInput = GraphPoints.ReadsInput(d, d.LatticeProgram, GraphInputs.Slope) ? 1 : 0,
                CaveSystemEntry = NoiseEntryOf(d, CaveSystemNoise),
                CaveBiomes = CaveBiomeSlots.Of(graph, NoiseEntryOf(d, GraphOutputs.CavePatch))
            };
            if (terrain.SlopeInput != 0 && terrain.SurfaceUnfeaturedSlot < 0){
                error = $"The graph reads the \"{GraphInputs.Names[GraphInputs.Slope]}\" channel but has no {GraphOutputs.SurfaceUnfeatured} output to take it from.";
                return false;
            }

            // The passes read these slots from the chunk's lattice, which leaves out a value only a per-column output has.
            foreach (GraphOutputInfo o in graph.Outputs)
                if (o.LatticeValue >= 0 && !o.InChunkLattice && Array.IndexOf(LatticeOutputs, o.Name) >= 0){
                    error = $"The output \"{o.Name}\" is read on the lattice: it cannot be a per-column output.";
                    return false;
                }

            return Caves(graph, ref terrain, out error);
        }

        /// <summary>The 3D noise entry of the graph's noise <paramref name="name" /> (found by its first octave's salt), −1 without it.</summary>
        internal static int NoiseEntryOf(in GraphData d, string name){
            uint salt = Engine.Scripts.WorldGen.Core.HashSalts.FbmOctave(GraphResolver.NoiseSalt(name), 0);
            for (int e = 0; e < d.Entries.Length; e++){
                NoiseEntry entry = d.Entries[e];
                if (entry.Dimensions == 3 && entry.Mode == NoiseMode.Sum && entry.OctaveCount > 0 && d.Octaves[entry.OctaveStart].Salt == salt) return e;
            }

            return -1;
        }

        /// <summary>
        ///     The cave terms of cave_density (when the graph has it): walks the voxel program, follows each register's
        ///     defining instruction and the markers it reads, and splits the output at its outermost min.
        /// </summary>
        private static bool Caves(CompiledNoiseGraph graph, ref DensityTerrainGraph terrain, out string error){
            error = null;
            GraphOutputInfo cave = graph.Output(GraphOutputs.CaveDensity);
            if (cave == null) return true;
            GraphData d = graph.Data;
            if (!cave.Is3D || cave.BoundOnly || cave.VoxelOutput < 0 || d.VoxelProgram < 0){
                error = $"Output \"{GraphOutputs.CaveDensity}\" must be a 3D output.";
                return false;
            }

            if (d.MarkerCount > 31){
                error = $"The graph has {d.MarkerCount} markers; caves support at most 31.";
                return false;
            }

            GraphProgram program = d.Programs[d.VoxelProgram];
            int register = -1;
            for (int o = 0; o < program.OutputCount; o++){
                GraphSlot s = d.Slots[program.OutputStart + o];
                if (s.Slot == cave.VoxelOutput) register = s.Register;
            }

            int[] def = new int[GraphLimits.MaxRegisters];
            uint[] mask = new uint[GraphLimits.MaxRegisters];
            for (int r = 0; r < def.Length; r++) def[r] = -1;
            for (int i = 0; i < program.InputCount; i++){
                GraphSlot s = d.Slots[program.InputStart + i];
                if (s.Source == GraphSlotSource.Marker) mask[s.Register] = 1u << s.Slot;
            }

            int count = program.InstructionCount;
            uint[] instructionMask = new uint[count];
            int[] defA = new int[count], defB = new int[count], argA = new int[count], argB = new int[count], argC = new int[count];
            uint[] inputMask = (uint[])mask.Clone();
            for (int i = 0; i < count; i++){
                GraphInstruction ins = d.Instructions[program.InstructionStart + i];
                uint m = 0;
                defA[i] = defB[i] = -1;
                foreach (int r in Operands(d, ins)) m |= mask[r];
                argA[i] = ins.A >= 0 && ins.Op is not GraphOp.Const ? def[ins.A] : -1;
                argB[i] = ins.Op is GraphOp.Min or GraphOp.Max or GraphOp.Lerp ? def[ins.B] : -1;
                argC[i] = ins.Op is GraphOp.Lerp ? def[ins.C] : -1;
                if (ins.Op is GraphOp.Min){
                    defA[i] = def[ins.A];
                    defB[i] = def[ins.B];
                }

                instructionMask[i] = m;
                def[ins.Dst] = i;
                mask[ins.Dst] = m;
            }

            List<int> terms = new();
            if (register >= 0 && def[register] >= 0) Split(def[register], defA, defB, terms);
            uint all = register >= 0 ? mask[register] : 0u;
            if (terms.Count == 0 || terms.Count > MaxTerms){
                // Too many terms: one term, the whole output, watched at the end. An input passed through (a marker or a
                // lattice value) has no instruction and keeps no term: the cave pass then takes every block (CavePass).
                terms.Clear();
                if (register >= 0 && def[register] >= 0) terms.Add(def[register]);
            }

            terms.Sort();
            for (int t = terms.Count - 1; t > 0; t--)
                if (terms[t] == terms[t - 1])
                    terms.RemoveAt(t);
            if ((all & (1u << terrain.Marker)) != 0 && !ProveCover(graph, d, program, ref terrain, register, inputMask, instructionMask, argA, argB, out error))
                return false;
            // The cover's lerp term: lerp(near, far, cover) with near another term or a min of terms (the cover is in 0…1,
            // AD-64). A min carves only where one of its operands carves, so near's terms then name the markers it needs.
            List<int> near = new();
            if (terrain.CoverGuard >= 0)
                for (int k = 0; k < terms.Count; k++){
                    int l = terms[k];
                    if (d.Instructions[program.InstructionStart + l].Op != GraphOp.Lerp || argA[l] != terrain.CoverInstruction || argC[l] < 0 ||
                        argB[l] < 0 || (instructionMask[argC[l]] & (1u << terrain.Marker)) != 0)
                        continue;
                    near.Clear();
                    Split(argB[l], defA, defB, near);
                    if (!near.TrueForAll(terms.Contains)) continue;
                    terrain.CoverTerm = k;
                    terrain.CoverFar = argC[l];
                    break;
                }

            terrain.CaveRegister = register;
            terrain.CaveMarkers = all;
            terrain.TermInstructions = default;
            terrain.TermMarkers = default;
            foreach (int t in terms){
                terrain.TermInstructions.Add(t);
                terrain.TermMarkers.Add(instructionMask[t]);
            }

            return true;
        }

        /// <summary>
        ///     The proof of AD-64 for a cave_density that reads the terrain marker: it does so only through the
        ///     <see cref="GraphOutputs.CaveCover" /> output, and that is max(depth, guard) of two smoothsteps (both ≤ 1)
        ///     with a rising guard that does not read the terrain marker. Where the guard is 1 the cover is 1 whatever the
        ///     terrain density, so the cave pass can leave the terrain marker out (<see cref="CoverGuard" />).
        /// </summary>
        private static bool ProveCover(CompiledNoiseGraph graph, GraphData d, in GraphProgram program, ref DensityTerrainGraph terrain, int caveRegister,
            uint[] inputMask, uint[] instructionMask, int[] argA, int[] argB, out string error){
            error = null;
            uint terrainBit = 1u << terrain.Marker;
            GraphOutputInfo cover = graph.Output(GraphOutputs.CaveCover);
            if (cover == null || !cover.Is3D || cover.BoundOnly || cover.VoxelOutput < 0){
                error = $"Output \"{GraphOutputs.CaveDensity}\" reads the terrain marker (\"{GraphOutputs.TerrainDensity}\"); it may do so only through a 3D " +
                        $"\"{GraphOutputs.CaveCover}\" output.";
                return false;
            }

            int coverRegister = -1;
            for (int o = 0; o < program.OutputCount; o++){
                GraphSlot s = d.Slots[program.OutputStart + o];
                if (s.Slot == cover.VoxelOutput) coverRegister = s.Register;
            }

            // The cover's defining instruction: the last one that writes its register (an output register is never reused).
            int c = -1;
            for (int i = 0; i < program.InstructionCount; i++)
                if (d.Instructions[program.InstructionStart + i].Dst == coverRegister)
                    c = i;
            string shape = $"Output \"{GraphOutputs.CaveCover}\" must be max(depth, guard) of two smoothsteps, the guard rising and not reading the terrain " +
                           "marker.";
            if (c < 0 || d.Instructions[program.InstructionStart + c].Op != GraphOp.Max || argA[c] < 0 || argB[c] < 0){
                error = shape;
                return false;
            }

            int guard = (instructionMask[argB[c]] & terrainBit) == 0 ? argB[c] : argA[c], depth = guard == argB[c] ? argA[c] : argB[c];
            GraphInstruction g = d.Instructions[program.InstructionStart + guard];
            if ((instructionMask[guard] & terrainBit) != 0 || g.Op != GraphOp.Smoothstep || !(g.P1 > 0f) || argA[guard] < 0 ||
                d.Instructions[program.InstructionStart + depth].Op != GraphOp.Smoothstep){
                error = shape;
                return false;
            }

            // The terrain marker reaches cave_density only through the cover: cut it there and walk the program again.
            uint[] mask = (uint[])inputMask.Clone();
            for (int i = 0; i < program.InstructionCount; i++){
                GraphInstruction ins = d.Instructions[program.InstructionStart + i];
                uint m = 0;
                foreach (int r in Operands(d, ins)) m |= mask[r];
                mask[ins.Dst] = i == c ? m & ~terrainBit : m;
            }

            if ((mask[caveRegister] & terrainBit) != 0){
                error = $"Output \"{GraphOutputs.CaveDensity}\" reads the terrain marker (\"{GraphOutputs.TerrainDensity}\") outside \"{GraphOutputs.CaveCover}\".";
                return false;
            }

            terrain.CoverGuard = argA[guard];
            terrain.CoverInstruction = c;
            terrain.CoverGuardFrom = g.P0;
            terrain.CoverGuardScale = g.P1;
            return true;
        }

        private static void Split(int i, int[] defA, int[] defB, List<int> terms){
            // A min whose operands both come from instructions splits into their terms; anything else is one term.
            if (defA[i] >= 0 && defB[i] >= 0){
                Split(defA[i], defA, defB, terms);
                Split(defB[i], defA, defB, terms);
                return;
            }

            terms.Add(i);
        }

        /// <summary>The registers an instruction reads.</summary>
        internal static IEnumerable<int> Operands(GraphData d, GraphInstruction ins){
            switch (ins.Op){
                case GraphOp.Const:
                case GraphOp.Input:
                    yield break;
                case GraphOp.Noise:
                    if (ins.A >= 0) yield return ins.A;
                    if (ins.B >= 0) yield return ins.B;
                    if (ins.C >= 0) yield return ins.C;
                    // The coordinates: x, y and z rows (no marker).
                    yield break;
                case GraphOp.Spline:
                    yield return ins.A;
                    for (int k = 0; k < ins.B; k++){
                        int v = d.Points[ins.Aux + k].Value;
                        if (v >= 0) yield return v;
                    }

                    yield break;
                case GraphOp.Add:
                case GraphOp.Sub:
                case GraphOp.Mul:
                case GraphOp.Min:
                case GraphOp.Max:
                    yield return ins.A;
                    yield return ins.B;
                    yield break;
                case GraphOp.Lerp:
                case GraphOp.RangeChoice:
                    yield return ins.A;
                    yield return ins.B;
                    yield return ins.C;
                    yield break;
                default:
                    yield return ins.A;
                    yield break;
            }
        }

        private static int Slot(CompiledNoiseGraph graph, string name){
            GraphOutputInfo o = graph.Output(name);
            return o is{ BoundOnly: false, LatticeValue: >= 0 } ? o.LatticeValue : -1;
        }
    }

    /// <summary>Work of the density passes, summed over chunks (§2.4): the graph's own counters and the cell counts.</summary>
    public struct DensityWorkCounters{
        public GraphWorkCounters Graph;

        /// <summary>The biome passes' own counts (P2, P3).</summary>
        public BiomeWorkCounters Biomes;

        /// <summary>The surface pass's own counts (P5).</summary>
        public SurfaceWorkCounters Surface;

        /// <summary>The cave pass's own counts (P4's caves).</summary>
        public CaveWorkCounters Caves;

        /// <summary>The flora pass's own counts (P8, §11.4).</summary>
        public FloraWorkCounters Flora;

        /// <summary>The colour springs' own counts (P6e, §10.18).</summary>
        public Geology.ColourSpringWorkCounters Springs;

        public long Chunks;

        /// <summary>Corner columns the corner program ran on, and the corners it computed.</summary>
        public long CornerColumns, Corners;

        /// <summary>
        ///     Voxel blocks (4 × 8 × 4) filled from the corner-column ranges alone, filled because their computed corners
        ///     agree in sign, and interpolated per voxel.
        /// </summary>
        public long BlocksByRange, BlocksBySign, BlocksMixed;

        /// <summary>Voxels interpolated in mixed blocks.</summary>
        public long InterpolatedVoxels;

        /// <summary>Terrain voxels.</summary>
        public long SolidVoxels;

        /// <summary>
        ///     The search for rock without a way to the ground (<see cref="LooseRock" />): rock points in doubt, corners computed for
        ///     it outside the chunk, lattices of other chunks, and grid points dropped. In no other count.
        /// </summary>
        public long LooseSearches, LooseCorners, LooseLattices, LoosePoints;

        public void Add(in DensityWorkCounters o){
            Graph.Add(o.Graph);
            Biomes.Add(o.Biomes);
            Surface.Add(o.Surface);
            Caves.Add(o.Caves);
            Flora.Add(o.Flora);
            Springs.Add(o.Springs);
            Chunks += o.Chunks;
            CornerColumns += o.CornerColumns;
            Corners += o.Corners;
            BlocksByRange += o.BlocksByRange;
            BlocksBySign += o.BlocksBySign;
            BlocksMixed += o.BlocksMixed;
            InterpolatedVoxels += o.InterpolatedVoxels;
            SolidVoxels += o.SolidVoxels;
            LooseSearches += o.LooseSearches;
            LooseCorners += o.LooseCorners;
            LooseLattices += o.LooseLattices;
            LoosePoints += o.LoosePoints;
        }

        public override string ToString(){
            return $"{Chunks} chunks: corner columns {CornerColumns}, corners {Corners}, blocks by range {BlocksByRange} / by sign {BlocksBySign} / mixed {BlocksMixed}, " +
                   $"interpolated {InterpolatedVoxels}, solid {SolidVoxels}; " +
                   $"{(LooseSearches > 0 ? $"loose rock: searches {LooseSearches}, corners {LooseCorners}, lattices {LooseLattices}, points dropped {LoosePoints}; " : "")}{(Caves.Blocks > 0 ? Caves + "; " : "")}{(Biomes.Columns > 0 ? Biomes + "; " : "")}" +
                   $"{(Surface.Columns > 0 ? Surface + "; " : "")}{(Flora.Columns > 0 ? Flora + "; " : "")}{(Springs.Parts > 0 ? Springs + "; " : "")}graph: {Graph}";
        }
    }
}
