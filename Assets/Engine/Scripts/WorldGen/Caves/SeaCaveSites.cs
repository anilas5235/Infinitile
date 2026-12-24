using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>The sea caves that are shaped rooms (§10.19); the caves in the open sea's floor are <see cref="SeaCavePath" />.</summary>
    public enum SeaCaveKind : byte{
        /// <summary>A cave the surf cut into a steep coast: an inlet, a half flooded tunnel and a dry back.</summary>
        Surf = 0,

        /// <summary>A deep round shaft in the floor of a shallow sea, with a hall at its bottom.</summary>
        BlueHole = 1,

        /// <summary>A flooded hall under the floor of a shallow sea, with one opening.</summary>
        Grotto = 2
    }

    /// <summary>What the search for sea caves needs to know of the world: its seed, its sea and how often each kind comes.</summary>
    public struct SeaCaveRules{
        public uint Seed;

        /// <summary>The sea's level: its top water voxel is the one below.</summary>
        public int WaterLevel;

        /// <summary>The chances that a steep coast on a cell's chord holds a surf cave, that a surf cave has a way inland, and that a fitting cell of the sea holds a hole or a grotto.</summary>
        public float SurfChance, LinkChance, HoleChance;

        /// <summary>The rules of a world's settings; no chance where its sea caves are off.</summary>
        public static SeaCaveRules Of(in CaveConfig caves, uint seed, int waterLevel){
            bool on = caves.Enabled && caves.SeaCaves;
            return new SeaCaveRules{
                Seed = seed, WaterLevel = waterLevel, SurfChance = on ? caves.SurfCaveChance : 0f, LinkChance = caves.SurfCaveLinkChance, HoleChance = on ? caves.SeaHoleChance : 0f
            };
        }
    }

    /// <summary>One placed sea cave, everything its shape (<see cref="SeaCaveShapes" />) follows from.</summary>
    public struct SeaCaveSite{
        public SeaCaveKind Kind;

        /// <summary>1 where the cave itself stands; a surf cave's way inland stays where a highlight takes the room's place.</summary>
        public byte Room;

        /// <summary>1 where a surf cave has a way inland from its dry back.</summary>
        public byte Link;

        public uint Id;

        /// <summary>A surf cave's place on the shore, the middle of the others.</summary>
        public float2 At;

        /// <summary>The direction inland (a surf cave), a hashed one for the others.</summary>
        public float2 Dir;

        public int WaterLevel;

        /// <summary>The unfeatured surface: 12, 16, 24 and 32 blocks inland of a surf cave; at the middle and the lowest round it for the others.</summary>
        public float4 Ground;
    }

    /// <summary>What the search did, for the tests and the work counters.</summary>
    public struct SeaCaveWork{
        /// <summary>Cells whose cave could reach the box, chords that cross the shore, crossings near enough, fitting sites.</summary>
        public long Cells, Crossings, Near, Sites;

        /// <summary>Program calls and the points in them.</summary>
        public long Calls, Points;

        /// <summary>Sites given up for a volcano, rooms given up for a highlight, sites given up in a large cave, sites past the array's end (never).</summary>
        public long Volcano, Highlight, Hollow, Overflow;

        /// <summary>The points of rooms found in a cave of the graph.</summary>
        public long Open;

        public void Add(in SeaCaveWork o){
            Cells += o.Cells;
            Crossings += o.Crossings;
            Near += o.Near;
            Sites += o.Sites;
            Calls += o.Calls;
            Points += o.Points;
            Volcano += o.Volcano;
            Highlight += o.Highlight;
            Hollow += o.Hollow;
            Overflow += o.Overflow;
            Open += o.Open;
        }
    }

    /// <summary>
    ///     Where the shaped sea caves lie (§10.19), as a pure function of the seed and the unfeatured surface
    ///     (<see cref="GraphOutputs.SurfaceUnfeatured" />): every chunk that asks for a rectangle finds the same records.
    ///     <para>
    ///         A surf cave: every cell of <see cref="Cell" />² lays a chord of a cell's length at a hashed place and direction
    ///         and reads the surface at four points of it. The first crossing of the sea level is narrowed by quarters; a steep
    ///         coast at an open sea there is a site. Chords cross a line as often as it is long, so the caves lie evenly along
    ///         the steep coasts.
    ///     </para>
    ///     <para>
    ///         A blue hole or a grotto: one hashed point per cell of <see cref="HoleCell" />², where the sea is shallow, wide,
    ///         even and never freezes.
    ///     </para>
    ///     A site in a volcano or in a large cave is given up, and a room where a cave highlight lies. Every comparison is
    ///     written so that a surface that is no number gives no site.
    /// </summary>
    public static unsafe class SeaCaveSites{
        /// <summary>The cells of the surf caves and of the holes and grottos, in blocks.</summary>
        public const int Cell = 256, HoleCell = 512;

        /// <summary>How far outside a chunk its records are looked for: the flora asks for ground this far away.</summary>
        public const int Margin = 16;

        /// <summary>The most surf caves and the most holes and grottos a chunk can see: the cells within reach.</summary>
        public const int MaxSurf = 9, MaxHoles = 4, Capacity = MaxSurf + MaxHoles;

        /// <summary>How far outside its cell a surf cave can reach: half a chord and the cave.</summary>
        private const int SurfCellReach = Cell / 2 + SeaCaveShapes.SurfReach;

        /// <summary>A chunk with its margin sees three cells a side: a longer cave does not compile, as this would be negative.</summary>
        internal const uint SurfSpare = Cell - Margin - SurfCellReach;

        /// <summary>The points read along a chord: one program call of four lanes.</summary>
        private const int Steps = 4;

        /// <summary>The surface over the sea level 12, 16, 24 and 32 blocks inland of a surf cave, at least.</summary>
        private static float4 Rise => new(11f, 12f, 12.5f, 11.5f);

        /// <summary>The sea before a surf cave: this deep 8 blocks out, and this deep up to 48 blocks out and to both sides.</summary>
        private const float DeepNear = 4f, DeepFar = 2f;

        /// <summary>How deep the floor lies under the sea level at a hole or a grotto: at least, at most, at least round it, and how much deeper it may be there.</summary>
        private const float HoleShallow = 6f, HoleDeep = 17f, HoleRound = 5f, HoleSlope = 8f;

        /// <summary>The ring the floor round a hole or a grotto is read on.</summary>
        private const float HoleRing = 28f;

        /// <summary>The coldest temperature of a hole or a grotto, over the seas that freeze.</summary>
        private const float HoleMild = -.2f;

        /// <summary>The points of a room asked for other caves, and how many of them may lie in one.</summary>
        internal const int HollowPoints = 12;

        private const int HollowMost = 3;

        /// <summary>The lowest sea level the shapes have room under, and how much room they need over it.</summary>
        private const int LowestSea = 118, OverSea = 48;

        private const int RollAlong = 1, RollAcross = 2, RollTurn = 3, RollLink = 4, RollKind = 5;

        /// <summary>The graph's point program and the lattice values a site is judged by.</summary>
        internal struct Reader<TPrograms> where TPrograms : struct, IGraphPrograms{
            public TPrograms Programs;
            public GraphCode Code;
            public int Program;
            public uint Seed;
            public int Surface, Temperature, ProvinceA, ProvinceB;
            public float* Registers;
            public float* Scratch;
            public GraphWorkCounters Counters;
            public SeaCaveWork Work;

            /// <summary>The reader of <paramref name="terrain" />'s graph; false when it has no unfeatured surface. The registers' input rows must hold the neutral values.</summary>
            public static bool TryCreate(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, float* registers, float* scratch, out Reader<TPrograms> reader){
                int surface = terrain.SurfaceUnfeaturedSlot;
                reader = new Reader<TPrograms>{
                    Programs = programs, Code = code, Seed = seed, Surface = surface, Temperature = terrain.ClimateSlot(0),
                    ProvinceA = terrain.Geology.ProvinceA, ProvinceB = terrain.Geology.ProvinceB, Registers = registers, Scratch = scratch,
                    Program = GraphPoints.WritesSlot(code, terrain.Graph.PlacementProgram, surface) ? terrain.Graph.PlacementProgram : terrain.Graph.LatticeProgram
                };
                return surface >= 0;
            }

            /// <summary>The unfeatured surface at <paramref name="count" /> snapped points.</summary>
            public void Ground(int2* points, int count, float* values){
                int slot = Surface;
                Read(points, count, &slot, 1, values);
            }

            public void Read(int2* points, int count, int* slots, int slotCount, float* values){
                Work.Calls++;
                Work.Points += count;
                GraphPoints.Run(Programs, Code, Program, Seed, points, count, slots, slotCount, values, Registers, Scratch, ref Counters);
            }
        }

        /// <summary>The features a site gives way to: the list of the chunk, or of the rectangle searched.</summary>
        internal struct Neighbours{
            public Feature* Features;
            public FeatureTypeDef* Types;
            public int Count;
        }

        /// <summary>
        ///     The sea caves with a part inside the columns <paramref name="lo" /> … <paramref name="hi" /> (inclusive) into
        ///     <paramref name="to" />, in the order of their cells; returns how many.
        /// </summary>
        internal static int Collect<TPrograms>(ref Reader<TPrograms> reader, in DensityTerrainGraph terrain, in SeaCaveRules rules, in Neighbours near, int2 lo, int2 hi,
            SeaCaveSite* to, int capacity) where TPrograms : struct, IGraphPrograms{
            int count = 0;
            if (rules.WaterLevel < LowestSea || rules.WaterLevel > DensityLayout.Height - OverSea) return 0;
            if (rules.SurfChance > 0f){
                int2 first = FloorDiv(lo - SurfCellReach, Cell), last = FloorDiv(hi + SurfCellReach, Cell);
                for (int z = first.y; z <= last.y; z++)
                for (int x = first.x; x <= last.x; x++)
                    if (Surf(ref reader, terrain, rules, near, new int2(x, z), lo, hi, out SeaCaveSite site)) Add(ref reader, site, to, capacity, ref count);
            }

            if (rules.HoleChance > 0f){
                int2 first = FloorDiv(lo - SeaCaveShapes.HoleReach, HoleCell), last = FloorDiv(hi + SeaCaveShapes.HoleReach, HoleCell);
                for (int z = first.y; z <= last.y; z++)
                for (int x = first.x; x <= last.x; x++)
                    if (Hole(ref reader, rules, near, new int2(x, z), lo, hi, out SeaCaveSite site)) Add(ref reader, site, to, capacity, ref count);
            }

            return count;
        }

        private static void Add<TPrograms>(ref Reader<TPrograms> reader, in SeaCaveSite site, SeaCaveSite* to, int capacity, ref int count) where TPrograms : struct, IGraphPrograms{
            if (count >= capacity){
                reader.Work.Overflow++;
                return;
            }

            to[count++] = site;
        }

        // ---- Surf caves ---------------------------------------------------------------------------------------------------

        /// <summary>The surf cave of cell <paramref name="cell" />, if it has one with a part in the box.</summary>
        private static bool Surf<TPrograms>(ref Reader<TPrograms> reader, in DensityTerrainGraph terrain, in SeaCaveRules rules, in Neighbours near, int2 cell, int2 lo, int2 hi,
            out SeaCaveSite site) where TPrograms : struct, IGraphPrograms{
            site = default;
            if (!(Hash.Hash01(cell.x, cell.y, rules.Seed, HashSalts.SurfCave) < rules.SurfChance)) return false;
            uint id = Hash.Hash32(cell.x, cell.y, rules.Seed, HashSalts.SurfCave ^ 0x9E3779B9u);
            float2 middle = Cell * (cell + new float2(U(id, RollAlong), U(id, RollAcross))), half = .5f * Cell * Direction(U(id, RollTurn));
            // Most caves have no way inland, and the record says so before the ground is read.
            bool link = U(id, RollLink) < rules.LinkChance;
            float reach = link ? SeaCaveShapes.SurfReach : SeaCaveShapes.RoomReach;
            if (!Touches(middle - half, middle + half, reach, lo, hi)) return false;
            reader.Work.Cells++;
            float sea = rules.WaterLevel;
            int2* points = stackalloc int2[12];
            float* values = stackalloc float[12];
            for (int k = 0; k < Steps; k++) points[k] = GraphPoints.Snap(middle + (2f * k / (Steps - 1) - 1f) * half);
            reader.Ground(points, Steps, values);
            for (int k = 0; k < Steps; k++)
                if (!math.isfinite(values[k])) return false;
            int at = 0;
            while (at < Steps - 1 && values[at] < sea == values[at + 1] < sea) at++;
            if (at == Steps - 1) return false;
            reader.Work.Crossings++;
            float2 wet = middle + (2f * at / (Steps - 1) - 1f) * half, dry = middle + (2f * (at + 1) / (Steps - 1) - 1f) * half;
            if (!(values[at] < sea)) (wet, dry) = (dry, wet);
            if (!Touches(wet, dry, reach, lo, hi)) return false;
            reader.Work.Near++;
            for (int round = 0; round < 2; round++){
                for (int k = 0; k < 3; k++) points[k] = GraphPoints.Snap(math.lerp(wet, dry, .25f * (k + 1)));
                reader.Ground(points, 3, values);
                // From the sea: the first quarter that ends on land.
                int quarter = values[0] >= sea ? 0 : values[1] >= sea ? 1 : values[2] >= sea ? 2 : 3;
                float2 from = math.lerp(wet, dry, .25f * quarter);
                dry = math.lerp(wet, dry, .25f * (quarter + 1));
                wet = from;
            }

            int2 shore = GraphPoints.Snap(.5f * (wet + dry));
            points[0] = shore + new int2(8, 0);
            points[1] = shore - new int2(8, 0);
            points[2] = shore + new int2(0, 8);
            points[3] = shore - new int2(0, 8);
            reader.Ground(points, 4, values);
            float2 up = new(values[0] - values[1], values[2] - values[3]);
            float steep = math.lengthsq(up);
            if (!(steep > 1e-4f) || !math.isfinite(steep)) return false;
            site.Id = id;
            site.Kind = SeaCaveKind.Surf;
            site.WaterLevel = rules.WaterLevel;
            site.At = shore;
            site.Dir = up / math.sqrt(steep);
            if (!Touches(site.At, site.At, reach, lo, hi)) return false;
            float2 side = new(-site.Dir.y, site.Dir.x);
            float4 inland = new(12f, 16f, 24f, 32f);
            for (int k = 0; k < 4; k++) points[k] = GraphPoints.Snap(site.At + inland[k] * site.Dir);
            float4 outward = new(8f, 16f, 32f, 48f);
            for (int k = 0; k < 4; k++) points[4 + k] = GraphPoints.Snap(site.At - outward[k] * site.Dir);
            points[8] = GraphPoints.Snap(site.At - 39.3f * site.Dir - 27.5f * side);
            points[9] = GraphPoints.Snap(site.At - 39.3f * site.Dir + 27.5f * side);
            reader.Ground(points, 10, values);
            site.Ground = new float4(values[0], values[1], values[2], values[3]);
            if (!math.all(site.Ground >= sea + Rise) || !math.all(math.isfinite(site.Ground)) || !(values[4] <= sea - DeepNear)) return false;
            for (int k = 5; k < 10; k++)
                if (!(values[k] <= sea - DeepFar)) return false;
            site.Room = 1;
            site.Link = 1;
            SeaCaveShapes.Space space = SeaCaveShapes.Space.Of(site);
            if (!link || space.Dry < SeaCaveShapes.LinkDry){
                site.Link = 0;
                space = SeaCaveShapes.Space.Of(site);
            }

            space.Bounds(out int2 low, out int2 high);
            if (math.any(low > hi) || math.any(high < lo)) return false;
            if (!Keeps(ref reader.Work, ref site, space, near)) return false;
            if (Hollow(ref reader, terrain, space) > HollowMost){
                reader.Work.Hollow++;
                return false;
            }

            reader.Work.Sites++;
            return true;
        }

        /// <summary>
        ///     How many of <see cref="HollowPoints" /> points of the room lie in the caves of the graph: the cave density at
        ///     the corners of the graph's lattice, where every interpolated input is its corner's own value.
        /// </summary>
        private static int Hollow<TPrograms>(ref Reader<TPrograms> reader, in DensityTerrainGraph terrain, in SeaCaveShapes.Space space) where TPrograms : struct, IGraphPrograms{
            if (!terrain.HasCaves) return 0;
            const int lanes = GraphLimits.MaxLanes, n = HollowPoints;
            GraphCode code = reader.Code;
            GraphData graph = terrain.Graph;
            float* registers = reader.Registers;
            float2* at = stackalloc float2[n];
            for (int i = 0; i < n; i++) at[i] = HollowPoint(space, i).xz;
            int y = HollowPoint(space, 0).y;
            GraphProgram lattice = code.Programs[graph.LatticeProgram];
            float* values = stackalloc float[graph.LatticeValueCount * n];
            float* corners = stackalloc float[math.max(1, graph.MarkerCount) * n];
            // Caves open more easily under steep ground (AD-266): the lattice program reads the slope at its points.
            float* slope = stackalloc float[n];
            Slope(ref reader, at, slope);
            Position(registers, at, 0);
            float* row = registers + (GraphLimits.InputRow0 + GraphInputs.Slope) * lanes;
            for (int i = 0; i < n; i++) row[i] = slope[i];
            reader.Programs.Run(graph.LatticeProgram, code, registers, reader.Scratch, n, reader.Seed, ref reader.Counters);
            GraphInterpreter.NeutralInputs(registers);
            for (int o = 0; o < lattice.OutputCount; o++){
                GraphSlot s = code.Slots[lattice.OutputStart + o];
                if (s.Slot < 0 || s.Slot >= graph.LatticeValueCount) continue;
                for (int i = 0; i < n; i++) values[s.Slot * n + i] = registers[s.Register * lanes + i];
            }

            for (int m = 0; m < graph.MarkerCount; m++){
                GraphBounds bound = graph.MarkerBounds[m];
                for (int i = 0; i < n; i++) corners[m * n + i] = .5f * (bound.Min + bound.Max);
                if ((terrain.CaveMarkers & (1u << m)) == 0) continue;
                GraphProgram program = code.Programs[graph.MarkerPrograms[m]];
                Position(registers, at, y);
                Inputs(code, program, registers, values, corners);
                reader.Programs.Run(graph.MarkerPrograms[m], code, registers, reader.Scratch, n, reader.Seed, ref reader.Counters);
                for (int o = 0; o < program.OutputCount; o++){
                    GraphSlot s = code.Slots[program.OutputStart + o];
                    if (s.Slot != m) continue;
                    for (int i = 0; i < n; i++) corners[m * n + i] = registers[s.Register * lanes + i];
                }
            }

            Position(registers, at, y);
            Inputs(code, code.Programs[graph.VoxelProgram], registers, values, corners);
            reader.Programs.Run(graph.VoxelProgram, code, registers, reader.Scratch, n, reader.Seed, ref reader.Counters);
            int open = 0;
            for (int i = 0; i < n; i++)
                if (registers[terrain.CaveRegister * lanes + i] <= 0f) open++;
            reader.Work.Open += open;
            return open;
        }

        /// <summary>Point <paramref name="i" /> of the room asked for other caves: three across at four depths, on the corner layer next over the sea (every marker's cells are 4 or 8 high).</summary>
        internal static int3 HollowPoint(in SeaCaveShapes.Space space, int i){
            float2 side = new(-space.Dir.y, space.Dir.x);
            int2 at = GraphPoints.Snap(space.Place + space.Deep * (.25f + .25f * (i / 3)) * space.Dir + 6f * (i % 3 - 1) * side);
            return new int3(at.x, (space.Sea + 4) / DensityLayout.BlockHeight * DensityLayout.BlockHeight, at.y);
        }

        /// <summary>The slope channel at the points, as <see cref="GraphPoints.SurfaceSlope{TPrograms}" /> has it on a lattice.</summary>
        private static void Slope<TPrograms>(ref Reader<TPrograms> reader, float2* at, float* slope) where TPrograms : struct, IGraphPrograms{
            const int n = HollowPoints;
            int2* round = stackalloc int2[4 * n];
            float* surface = stackalloc float[4 * n];
            for (int i = 0; i < n; i++){
                int2 p = (int2)at[i];
                round[4 * i] = p + new int2(GraphPoints.Stride, 0);
                round[4 * i + 1] = p - new int2(GraphPoints.Stride, 0);
                round[4 * i + 2] = p + new int2(0, GraphPoints.Stride);
                round[4 * i + 3] = p - new int2(0, GraphPoints.Stride);
            }

            reader.Ground(round, 4 * n, surface);
            for (int i = 0; i < n; i++) slope[i] = (math.abs(surface[4 * i] - surface[4 * i + 1]) + math.abs(surface[4 * i + 2] - surface[4 * i + 3])) * .125f;
        }

        private static void Position(float* registers, float2* at, int y){
            const int lanes = GraphLimits.MaxLanes;
            for (int i = 0; i < HollowPoints; i++){
                registers[i] = at[i].x;
                registers[lanes + i] = y;
                registers[2 * lanes + i] = at[i].y;
            }
        }

        private static void Inputs(in GraphCode code, in GraphProgram program, float* registers, float* values, float* corners){
            for (int s = 0; s < program.InputCount; s++){
                GraphSlot slot = code.Slots[program.InputStart + s];
                float* from = slot.Source == GraphSlotSource.Lattice ? values : corners;
                for (int i = 0; i < HollowPoints; i++) registers[slot.Register * GraphLimits.MaxLanes + i] = from[slot.Slot * HollowPoints + i];
            }
        }

        // ---- Holes and grottos ----------------------------------------------------------------------------------------------

        /// <summary>The blue hole or grotto of cell <paramref name="cell" />, if it has one with a part in the box.</summary>
        private static bool Hole<TPrograms>(ref Reader<TPrograms> reader, in SeaCaveRules rules, in Neighbours near, int2 cell, int2 lo, int2 hi, out SeaCaveSite site)
            where TPrograms : struct, IGraphPrograms{
            site = default;
            if (!(Hash.Hash01(cell.x, cell.y, rules.Seed, HashSalts.SeaHole) < rules.HoleChance)) return false;
            uint id = Hash.Hash32(cell.x, cell.y, rules.Seed, HashSalts.SeaHole ^ 0x9E3779B9u);
            int2 middle = GraphPoints.Snap(HoleCell * (cell + new float2(U(id, RollAlong), U(id, RollAcross))));
            if (!Touches(middle, middle, SeaCaveShapes.HoleReach, lo, hi)) return false;
            reader.Work.Cells++;
            float sea = rules.WaterLevel;
            int* slots = stackalloc int[4];
            slots[0] = reader.Surface;
            slots[1] = reader.Temperature;
            slots[2] = reader.ProvinceA;
            slots[3] = reader.ProvinceB;
            int2* points = stackalloc int2[8];
            float* values = stackalloc float[8];
            points[0] = middle;
            reader.Read(points, 1, slots, 4, values);
            float floor = values[0];
            if (!(floor <= sea - HoleShallow) || !(floor >= sea - HoleDeep) || !(values[1] > HoleMild)) return false;
            // The rock of an old sea is limestone, and blue holes are its drowned shafts.
            bool oldSea = GeologyLayer.ProvinceOf(values[2], values[3]) == Province.OldSea;
            reader.Work.Near++;
            for (int k = 0; k < 8; k++) points[k] = GraphPoints.Snap(middle + HoleRing * Direction(k / 8f));
            reader.Ground(points, 8, values);
            float lowest = floor;
            for (int k = 0; k < 8; k++){
                if (!(values[k] <= sea - HoleRound) || !(values[k] >= floor - HoleSlope)) return false;
                lowest = math.min(lowest, values[k]);
            }

            site = new SeaCaveSite{
                Kind = U(id, RollKind) < (oldSea ? .75f : .4f) ? SeaCaveKind.BlueHole : SeaCaveKind.Grotto, Id = id, Room = 1, At = middle, Dir = Direction(U(id, RollTurn)),
                WaterLevel = rules.WaterLevel, Ground = new float4(floor, lowest, 0f, 0f)
            };
            SeaCaveShapes.Space space = SeaCaveShapes.Space.Of(site);
            space.Bounds(out int2 low, out int2 high);
            if (math.any(low > hi) || math.any(high < lo)) return false;
            if (!Keeps(ref reader.Work, ref site, space, near) || site.Room == 0) return false;
            reader.Work.Sites++;
            return true;
        }

        // ---- Neighbours -----------------------------------------------------------------------------------------------------

        /// <summary>
        ///     Whether the site stands beside the features of the list: none inside a volcano's shape radius; a room gives way to a cave
        ///     highlight, and a way inland, which such a list may not reach over, stays. Other features have no say here: their
        ///     lists reach less far than a cave is long, so each column of a cave asks for them itself.
        /// </summary>
        private static bool Keeps(ref SeaCaveWork work, ref SeaCaveSite site, in SeaCaveShapes.Space space, in Neighbours near){
            for (int i = 0; i < near.Count; i++){
                Feature f = near.Features[i];
                if (f.IsMember || f.ShapeRadius <= 0) continue;
                byte shape = near.Types[f.Type].Shape;
                if (shape == (byte)FeatureShape.Volcano){
                    if (space.Distance(f.Centre, true) >= f.ShapeRadius) continue;
                    work.Volcano++;
                    return false;
                }

                if (shape != (byte)FeatureShape.Highlight || site.Room == 0 || space.Distance(f.Centre, false) >= f.ShapeRadius + SeaCaveShapes.HighlightGap) continue;
                work.Highlight++;
                site.Room = 0;
            }

            return site.Room != 0 || site.Link != 0;
        }

        // ---- Helpers --------------------------------------------------------------------------------------------------------

        /// <summary>Roll <paramref name="roll" /> of a site, in [0, 1).</summary>
        internal static float U(uint id, int roll){
            return (Hash.Hash32(roll, 1, id, HashSalts.SurfCave) & 0xFFFFFF) / 16777216f;
        }

        /// <summary>A unit vector for <paramref name="turn" /> in [0, 1), a turn being 1: square roots only, so that every platform has the same bits.</summary>
        internal static float2 Direction(float turn){
            float sixteenth = 16f * turn, k = math.floor(sixteenth);
            float2 d = math.lerp(HighlightShapes.Turn16((int)k), HighlightShapes.Turn16((int)k + 1), sixteenth - k);
            return d / math.sqrt(math.dot(d, d));
        }

        private static bool Touches(float2 a, float2 b, float reach, int2 lo, int2 hi){
            return math.all(math.min(a, b) - reach <= hi) && math.all(math.max(a, b) + reach >= lo);
        }

        private static int2 FloorDiv(int2 a, int b){
            return new int2(DensityPasses.FloorDiv(a.x, b), DensityPasses.FloorDiv(a.y, b));
        }
    }
}
