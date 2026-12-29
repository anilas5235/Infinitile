using System;

namespace Engine.Scripts.WorldGen.Graph{
    /// <summary>
    ///     Operation of a graph node or of a program instruction. Operands A, B, C are node indices in a node list
    ///     and register indices in a program; P0…P3 hold the operation's constants.
    /// </summary>
    public enum GraphOp : byte{
        /// <summary>P0.</summary>
        Const,

        /// <summary>Block coordinate x (node lists only; register 0 in a program).</summary>
        X,

        /// <summary>Block coordinate y (node lists only; register 1 in a program).</summary>
        Y,

        /// <summary>Block coordinate z (node lists only; register 2 in a program).</summary>
        Z,

        /// <summary>Noise entry Aux at the coordinates shifted by A, B, C (−1: no shift on that axis).</summary>
        Noise,

        Add,
        Sub,
        Mul,
        Min,
        Max,

        /// <summary>A + P0.</summary>
        AddK,

        /// <summary>A − P0.</summary>
        SubK,

        /// <summary>P0 − A.</summary>
        KSub,

        /// <summary>A · P0.</summary>
        MulK,

        /// <summary>min(A, P0).</summary>
        MinK,

        /// <summary>max(A, P0).</summary>
        MaxK,

        Abs,
        Neg,
        Square,
        Cube,

        /// <summary>A / 2 where A &lt; 0.</summary>
        HalfNegative,

        /// <summary>A / 4 where A &lt; 0.</summary>
        QuarterNegative,

        /// <summary>v = clamp(A, −1, 1); 1.5 v − 0.5 v³.</summary>
        SoftClamp,

        /// <summary>clamp(A, P0, P1).</summary>
        Clamp,

        /// <summary>B + A · (C − B): A is t, B the value at t = 0, C the value at t = 1.</summary>
        Lerp,

        /// <summary>t = saturate((A − P0) · P1); t² (3 − 2t). P1 is 1 / (to − from) once prepared.</summary>
        Smoothstep,

        /// <summary>P0 ≤ A &lt; P1 ? B : C (both branches evaluated).</summary>
        RangeChoice,

        /// <summary>P2 + saturate((A − P0) · P1) · P3: y_gradient once prepared (P1 = 1 / (toY − fromY), P3 = toValue − fromValue).</summary>
        ClampedMap,

        /// <summary>Spline Aux over coordinate A.</summary>
        Spline,

        /// <summary>The interpolated marker with cell height Aux; identity in a direct evaluation.</summary>
        Marker,

        /// <summary>
        ///     Feature input channel Aux (<see cref="GraphInputs" />): register row <see cref="GraphLimits.InputRow0" /> + Aux,
        ///     filled by the caller before a lattice or column program runs; its neutral value where nobody fills it.
        /// </summary>
        Input
    }

    /// <summary>A node of a resolved graph. Node lists are in topological order: operands come before their users.</summary>
    public struct GraphNode{
        public GraphOp Op;
        public int A, B, C;
        public int Aux;
        public float P0, P1, P2, P3;

        public static GraphNode Make(GraphOp op, int a = -1, int b = -1, int c = -1){
            return new GraphNode{ Op = op, A = a, B = b, C = c, Aux = -1 };
        }
    }

    /// <summary>One instruction of a flat program; operands and Dst are registers.</summary>
    public struct GraphInstruction{
        public GraphOp Op;
        public short Dst, A, B, C;
        public int Aux;
        public float P0, P1, P2, P3;
    }

    /// <summary>How a noise entry combines its octaves.</summary>
    public enum NoiseMode : byte{
        /// <summary>Σ n · amp (simplex: one octave; fbm: amplitudes already divided by their sum).</summary>
        Sum = 0,

        /// <summary>Σ (1 − |n|) · amp.</summary>
        Ridged = 1
    }

    /// <summary>A noise as sampled by one node kind: its dimension, how octaves combine and its octave range.</summary>
    public struct NoiseEntry{
        public int Dimensions;
        public NoiseMode Mode;
        public int OctaveStart, OctaveCount;

        /// <summary>Index of the noise definition (for the noise-count limit and messages).</summary>
        public int Definition;
    }

    /// <summary>One octave: frequencies across and along y, amplitude (already scaled) and the hash salt.</summary>
    public struct NoiseOctave{
        public float FrequencyXZ, FrequencyY, Amplitude;
        public uint Salt;
    }

    /// <summary>A spline: its point range and how its segments interpolate (a <see cref="SplineMode" /> value).</summary>
    public struct SplineInfo{
        public int PointStart, PointCount;
        public int Mode;
    }

    /// <summary>How a spline interpolates between its points.</summary>
    public static class SplineMode{
        /// <summary>Cubic Hermite with fixed derivatives: given ones, or Fritsch–Carlson ones from constant values.</summary>
        public const int Cubic = 0;

        /// <summary>Piecewise linear.</summary>
        public const int Linear = 1;

        /// <summary>
        ///     Monotone cubic Hermite with Fritsch–Carlson tangents from the values at each position (v1's
        ///     NestedSpline MonotoneCubic): values that are splines themselves give their tangents per lane.
        /// </summary>
        public const int Monotone = 2;

        /// <summary>
        ///     <see cref="Monotone" /> with constant values only: the compiler works the tangents out once and the points
        ///     hold them as derivatives. The same values bit for bit; like a monotone segment, one never leaves the hull of its two values.
        /// </summary>
        public const int MonotoneFixed = 3;
    }

    /// <summary>
    ///     One spline point. Value is a node (node lists) or a register (programs); a negative Value means the
    ///     constant <see cref="Constant" />. Span and InverseSpan describe the segment to the next point.
    /// </summary>
    public struct SplinePoint{
        public float Location, Derivative, Constant, Span, InverseSpan;
        public int Value;

        /// <summary>1 when the derivative was given in the graph, 0 when it is derived.</summary>
        public int HasDerivative;
    }

    /// <summary>Which data a program runs on.</summary>
    public enum GraphStage : byte{
        /// <summary>Stride-4 lattice points; y is 0.</summary>
        Lattice = 0,

        /// <summary>Every column of a region (outputs flagged per column); y is 0.</summary>
        Column = 1,

        /// <summary>The corners of one corner column (inputs of the markers with one cell height).</summary>
        Corner = 2,

        /// <summary>The voxels of one cell (4 × 8 × 4).</summary>
        Voxel = 3,

        /// <summary>A cut point program: the lattice program for a subset of the lattice outputs (AD-149); y is 0.</summary>
        Point = 4
    }

    /// <summary>Where an input register of a program is filled from.</summary>
    public enum GraphSlotSource : byte{
        /// <summary>A lattice value (exact in the corner program, bilinear per column in the voxel program).</summary>
        Lattice = 0,

        /// <summary>A marker's corner values, trilinear per voxel.</summary>
        Marker = 1
    }

    /// <summary>An input or output register of a program and the slot it maps to.</summary>
    public struct GraphSlot{
        public int Register;
        public GraphSlotSource Source;
        public int Slot;
    }

    /// <summary>A flat program inside <see cref="CompiledNoiseGraph" />'s instruction and slot tables.</summary>
    public struct GraphProgram{
        public GraphStage Stage;
        public int CellHeight;
        public int InstructionStart, InstructionCount;
        public int RegisterCount;
        public int InputStart, InputCount;
        public int OutputStart, OutputCount;
    }

    /// <summary>Interval [Min, Max] that every value of a node lies in.</summary>
    [Serializable]
    public struct GraphBounds{
        public float Min, Max;

        public GraphBounds(float min, float max){
            Min = min;
            Max = max;
        }

        public bool Contains(float v){
            return v >= Min && v <= Max;
        }

        public override string ToString(){
            return $"[{Min:0.####}, {Max:0.####}]";
        }
    }

    /// <summary>Severity of a validator message.</summary>
    public enum GraphMessageSeverity{
        Warning,
        Error
    }

    /// <summary>A validator message naming the file and, where there is one, the node.</summary>
    public readonly struct GraphMessage{
        public readonly GraphMessageSeverity Severity;
        public readonly string File;
        public readonly string Node;
        public readonly string Text;

        public GraphMessage(GraphMessageSeverity severity, string file, string node, string text){
            Severity = severity;
            File = file;
            Node = node;
            Text = text;
        }

        public override string ToString(){
            string where = string.IsNullOrEmpty(Node) ? File : $"{File}, node \"{Node}\"";
            return $"{Severity}: {where}: {Text}";
        }
    }

    /// <summary>Limits of a graph (the validator rejects graphs over them).</summary>
    public static class GraphLimits{
        public const int MaxInstructions = 768;
        public const int MaxRegisters = 96;
        public const int MaxNoises = 64;
        public const int MaxSplinePoints = 16;
        public const int MaxSplineDepth = 8;
        public const int MaxOctaves = 16;

        /// <summary>Deepest nesting of objects and arrays a graph file may have (inline nodes, spline points).</summary>
        public const int MaxJsonNesting = 64;

        /// <summary>
        ///     Lanes of the interpreter's registers: one 4 × 8 × 4 voxel cell. Corner programs run in slices of at most
        ///     this many layers (AD-44): a cell-4 marker over the 512-block world has 129.
        /// </summary>
        public const int MaxLanes = 128;

        /// <summary>Stride of the 2D lattice and horizontal size of a cell, in blocks.</summary>
        public const int LatticeStride = 4;

        /// <summary>Height of a voxel cell (the voxel program's lanes are 4 × CellBlockHeight × 4).</summary>
        public const int CellBlockHeight = 8;

        /// <summary>
        ///     The y range of the world: 0 to WorldHeight − 1, the build height (AD-38). A graph names its own
        ///     generation top with <see cref="GraphOutputs.TopSlideEnd" /> (AD-45).
        /// </summary>
        public const int WorldHeight = Utils.VoxelConstants.ChunkHeight;

        /// <summary>Bounds of the x and z inputs the interval rules assume.</summary>
        public const float CoordinateLimit = 16777216f;

        /// <summary>Relative margin every rounding bound is widened by (times max(1, |bound|)).</summary>
        public const float BoundsMargin = 1e-4f;

        /// <summary>
        ///     The first of the <see cref="GraphInputs.Count" /> input rows of the register file, after the program
        ///     registers: the feature channels (<see cref="GraphOp.Input" />) a caller fills per lane.
        /// </summary>
        public const int InputRow0 = MaxRegisters;
    }

    /// <summary>
    ///     The feature input channels (AD-148): values the feature list gives a column, read by the graph's
    ///     <c>feature</c> op. The caller fills them per lattice point or column with
    ///     <see cref="Engine.Scripts.WorldGen.Geology.FeatureField" />; where nobody does they hold their neutral value,
    ///     the world without features. Each channel has a static bound for the interval rules.
    /// </summary>
    public static class GraphInputs{
        public const int Cone = 0, Crater = 1, Add = 2, Weight = 3, Distance = 4, Activity = 5, Land = 6, Ribbon = 7, Lava = 8, Kind = 9, Field = 10;

        /// <summary>
        ///     Not a feature's: the slope of the unfeatured surface over 8 blocks at a lattice point,
        ///     (|s(x + 4) − s(x − 4)| + |s(z + 4) − s(z − 4)|) / 8 (AD-266). P1 fills it from the unfeatured surface its own
        ///     lattice program computes (<see cref="GraphOutputs.SurfaceUnfeatured" />); every other read sees 0.
        /// </summary>
        public const int Slope = 11;

        public const int Count = 12;

        /// <summary>The channel names the <c>feature</c> op's "channel" field takes, by channel.</summary>
        public static readonly string[] Names ={ "cone", "crater", "add", "weight", "distance", "activity", "land", "ribbon", "lava", "kind", "field", "surface_slope" };

        /// <summary>
        ///     The values of <see cref="Kind" /> (AD-226): which feature dresses a column. Inside a relative's shape radius the
        ///     relative, else a volcano within its list radius, else a sea volcano's island (§10.18), else none.
        /// </summary>
        public const float KindNone = 0f, KindVolcano = 1f, KindPlug = 2f, KindMaar = 3f, KindGeothermal = 4f, KindIsland = 5f;

        /// <summary>A cone height far under the world: smooth_max with it is the other operand.</summary>
        public const float NoCone = -1000f;

        /// <summary>A ribbon distance far outside every flow (in half-widths).</summary>
        public const float NoRibbon = 1000f;

        /// <summary>
        ///     The value of channel <paramref name="channel" /> outside every feature (AD-197): no cone, distance 1 (the
        ///     shape's edge), no ribbon and no lava channel, 0 for the rest.
        /// </summary>
        public static float Neutral(int channel){
            return channel switch{
                Cone => NoCone,
                Distance => 1f,
                Ribbon => NoRibbon,
                Lava => NoRibbon,
                _ => 0f
            };
        }

        /// <summary>Every value channel <paramref name="channel" /> can take.</summary>
        public static GraphBounds Bounds(int channel){
            return channel switch{
                Cone => new GraphBounds(NoCone, 330f),
                Crater => new GraphBounds(0f, 1f),
                Add => new GraphBounds(-64f, 64f),
                Weight => new GraphBounds(0f, 1f),
                Distance => new GraphBounds(0f, 1f),
                Activity => new GraphBounds(0f, 3f),
                Land => new GraphBounds(0f, 1f),
                Ribbon => new GraphBounds(0f, NoRibbon),
                Lava => new GraphBounds(0f, NoRibbon),
                Kind => new GraphBounds(0f, KindIsland),
                Field => new GraphBounds(0f, 1f),
                // The surface lies in −64…350, so neither difference passes 414.
                Slope => new GraphBounds(0f, 104f),
                _ => new GraphBounds(0f, 0f)
            };
        }

        /// <summary>
        ///     True for a channel only the features fill, so it holds its <see cref="Neutral" /> value in a chunk without a
        ///     feature's shape. A channel not listed here counts as filled everywhere: the surface rules keep testing it.
        /// </summary>
        public static bool IsFeature(int channel){
            return channel switch{
                Cone or Crater or Add or Weight or Distance or Activity or Land or Ribbon or Lava or Kind or Field => true,
                _ => false
            };
        }

        /// <summary>The channel named <paramref name="name" />, −1 when none.</summary>
        public static int Of(string name){
            return Array.IndexOf(Names, name);
        }
    }

    /// <summary>The named outputs the generator reads; climate outputs and PV are clamped to [−1, 1].</summary>
    public static class GraphOutputs{
        public const string Temperature = "temperature";
        public const string Humidity = "humidity";
        public const string Continentalness = "continentalness";
        public const string Erosion = "erosion";
        public const string Weirdness = "weirdness";
        public const string PeaksValleys = "pv";

        /// <summary>Outputs every graph must have, clamped to [−1, 1].</summary>
        public static readonly string[] Climate ={ Temperature, Humidity, Continentalness, Erosion, Weirdness, PeaksValleys };

        public static bool IsClimate(string name){
            return Array.IndexOf(Climate, name) >= 0;
        }

        /// <summary>The terrain density (§5.1): an interpolated marker, terrain where above 0.</summary>
        public const string TerrainDensity = "terrain_density";

        /// <summary>S + J · P, 2D: the smooth surface the 3D noise moves the real surface around.</summary>
        public const string PreliminarySurface = "preliminary_surface";

        /// <summary>K, 2D and above 0: the density's slope per block is K / 64.</summary>
        public const string Factor = "factor";

        /// <summary>The 3D noise term N3, bound-only: its bound is A, the most it adds to the density.</summary>
        public const string TerrainNoise = "terrain_noise";

        /// <summary>The y where the top slide starts, a bound-only constant: below it the slide leaves the density as it is.</summary>
        public const string TopSlideStart = "top_slide_start";

        /// <summary>
        ///     The graph's generation top (AD-45): the y where its top slide ends, a bound-only constant between
        ///     <see cref="TopSlideStart" /> and the world top. preliminary_surface must stay at or below it, so the
        ///     solid-below shortcut never puts rock above the top (§5.7).
        /// </summary>
        public const string TopSlideEnd = "top_slide_end";

        /// <summary>Outputs that come together when a graph has terrain.</summary>
        public static readonly string[] Terrain ={ TerrainDensity, PreliminarySurface, Factor, TerrainNoise, TopSlideStart, TopSlideEnd };

        /// <summary>
        ///     The threshold of DistanceBlend's surface pick in 0…1 (§12, DEC-87), a per-column output: the patchy, wavy
        ///     material border. Without it the threshold is 0.5.
        /// </summary>
        public const string BlendBorder = "blend_border";

        /// <summary>
        ///     The tree line's wobble, a per-column output the surface rules read; the geothermal plain's edge wobbles by it
        ///     (§10.18, DEC-864). Optional.
        /// </summary>
        public const string TreeLineWobble = "tree_line_wobble";

        /// <summary>
        ///     The river weight (§9.2): 1 on a river's centre line, 0 outside the valleys slice. Read by the river(min)
        ///     rule condition and by <c>locate river</c>; optional.
        /// </summary>
        public const string River = "river";

        /// <summary>
        ///     The swamp weight (§7.4): 1 where the ground is lowered to a swamp's level, 0 outside the swamps. The canyons and
        ///     the cave carver open no ground there; optional.
        /// </summary>
        public const string SwampWeight = "swamp_weight";

        /// <summary>
        ///     The cave density (§10.1), optional: a 3D output, carved where it is at or below 0 inside terrain. Its
        ///     terms (the operands of its outermost min) are skipped block by block from their intervals (§5.4); it
        ///     reads the terrain marker only through <see cref="CaveCover" />.
        /// </summary>
        public const string CaveDensity = "cave_density";

        /// <summary>
        ///     The density cover of the caves (§10.13, AD-64), optional, 3D in 0…1: max(depth, guard), two smoothsteps of
        ///     which only depth reads the terrain marker and guard rises to 1 where the terrain density is surely deep
        ///     rock. Where guard is surely 1 the cave pass computes no terrain density for a block. cave_density may read
        ///     the terrain marker only through it.
        /// </summary>
        public const string CaveCover = "cave_cover";

        /// <summary>
        ///     The geology layer (§10.11), optional lattice outputs: the two slow province noises whose signs give the
        ///     province class (AD-81), the fault field (its zero line is the fault trace) and the fault-region gate in 0…1
        ///     (inside at 0.5 and above, DEC-318), the rock age, and the strata datum's source (it names
        ///     <c>terrain_offset</c>, AD-80). Read by P1g (<see cref="Engine.Scripts.WorldGen.Geology.GeologyLayer" />).
        /// </summary>
        public const string ProvinceA = "province_a";

        public const string ProvinceB = "province_b";
        public const string FaultField = "fault_field";
        public const string FaultRegion = "fault_region";
        public const string RockAge = "rock_age";
        public const string StrataDatumSource = "strata_datum_source";

        /// <summary>
        ///     The fault throw (§10.10), an optional lattice output: how far the datum jumps up on the fault's up
        ///     side, in blocks (8…24 inside the fault region, 0 outside it). P1g gives it to the up-side columns only, so the
        ///     layers break sharply at the trace (AD-83).
        /// </summary>
        public const string FaultThrow = "fault_throw";

        /// <summary>The fault scarp (§10.10), an optional lattice output for the tools: the term P1 adds to terrain_offset, 0…10 blocks.</summary>
        public const string FaultScarp = "fault_scarp";

        /// <summary>
        ///     The continentalness without the feature list's island lift (AD-139): what the feature placement reads, so a
        ///     feature never depends on the list. Optional; without it the placement reads <see cref="Continentalness" />.
        /// </summary>
        public const string ContinentalnessUnlifted = "continentalness_unlifted";

        /// <summary>
        ///     The surface without the feature terms, read by the placement with the feature rows neutral (a feature's
        ///     BaseY and its height conditions). Optional.
        /// </summary>
        public const string SurfaceUnfeatured = "surface_unfeatured";

        /// <summary>The geology layer's outputs; a graph has all of them or none is read.</summary>
        public static readonly string[] Geology ={ ProvinceA, ProvinceB, FaultField, FaultRegion, RockAge, StrataDatumSource };

        /// <summary>
        ///     The aquifer noises (§10.8), optional 2D lattice outputs read at the aquifer cells' centres: the
        ///     floodedness (a deep cell floods above the threshold), the spread of the fluid level (−1…1 → −10, −5, 0, 5 or 10 blocks),
        ///     the lava noise (a deep flooded cell holds lava where its magnitude passes the threshold) and the barrier noise
        ///     (walls 1…2 thick between cells of different states). Read by <see cref="Engine.Scripts.WorldGen.Density.AquiferPass" />.
        /// </summary>
        public const string AquiferFloodedness = "aquifer_floodedness";

        public const string AquiferSpread = "aquifer_spread";
        public const string AquiferLava = "aquifer_lava";
        public const string AquiferBarrier = "aquifer_barrier";

        /// <summary>The aquifer outputs; a graph has all of them or the aquifers are off.</summary>
        public static readonly string[] Aquifer ={ AquiferFloodedness, AquiferSpread, AquiferLava, AquiferBarrier };

        /// <summary>
        ///     The cave biomes' column weights (§10.19, AD-263), optional lattice outputs in 0…1 from the climate and the
        ///     provinces: volcanic, ice, mossy, karst. The form weights in the graph and the placement
        ///     (<see cref="Engine.Scripts.WorldGen.Caves.CaveBiomes" />) both start from them.
        /// </summary>
        public const string CaveVolcanic = "cave_volcanic";

        public const string CaveIce = "cave_ice";
        public const string CaveMossy = "cave_mossy";
        public const string CaveKarst = "cave_karst";

        /// <summary>The cave-biome weights in the order each takes from what the earlier ones left; a graph has all of them or no cave biomes.</summary>
        public static readonly string[] CaveBiomes ={ CaveVolcanic, CaveIce, CaveMossy, CaveKarst };

        /// <summary>The 3D noise that breaks the cave biomes into patches: a bound-only output of a noise of the same name.</summary>
        public const string CavePatch = "cave_patch";

        /// <summary>
        ///     The karst galleries as the dolines read them (§10.19), optional placement outputs: how far the column lies
        ///     outside a gallery's plan (0 or less over one, in the galleries' own density units; more where the old-sea province
        ///     runs out and the galleries close), and the height a gallery there lies at. Whether one runs there also asks the cave
        ///     system field.
        /// </summary>
        public const string KarstGallery = "karst_gallery";

        public const string KarstGalleryLevel = "karst_gallery_level";

        /// <summary>
        ///     How far preliminary_surface's bound may pass the graph's generation top (<see cref="TopSlideEnd" />):
        ///     half a block for the interval rules' margins (their sum over a chain of additions reaches a few
        ///     hundredths at this size).
        /// </summary>
        public const float PreliminarySurfaceMargin = 0.5f;
    }

    /// <summary>Work done by an evaluation, summed over runs: lanes per program, noise samples, instructions.</summary>
    public struct GraphWorkCounters{
        /// <summary>Lanes of lattice program runs (lattice points).</summary>
        public long LatticePoints;

        /// <summary>Lanes of column program runs.</summary>
        public long ColumnPoints;

        /// <summary>Lanes of corner program runs (corners).</summary>
        public long Corners;

        /// <summary>Lanes of voxel program runs (voxels).</summary>
        public long Voxels;

        /// <summary>Voxel cells run.</summary>
        public long Cells;

        /// <summary>Single-octave noise samples, 2D and 3D.</summary>
        public long NoiseSamples2D, NoiseSamples3D;

        /// <summary>Instructions dispatched and instruction × lanes.</summary>
        public long Instructions, InstructionLanes;

        /// <summary>Marker values interpolated per voxel.</summary>
        public long InterpolatedValues;

        public void Add(in GraphWorkCounters o){
            LatticePoints += o.LatticePoints;
            ColumnPoints += o.ColumnPoints;
            Corners += o.Corners;
            Voxels += o.Voxels;
            Cells += o.Cells;
            NoiseSamples2D += o.NoiseSamples2D;
            NoiseSamples3D += o.NoiseSamples3D;
            Instructions += o.Instructions;
            InstructionLanes += o.InstructionLanes;
            InterpolatedValues += o.InterpolatedValues;
        }

        public override string ToString(){
            return $"lattice {LatticePoints}, columns {ColumnPoints}, corners {Corners}, voxels {Voxels} in {Cells} cells, " +
                   $"noise 2D {NoiseSamples2D} / 3D {NoiseSamples3D}, instructions {Instructions} ({InstructionLanes} lane ops), " +
                   $"interpolated {InterpolatedValues}";
        }
    }
}
