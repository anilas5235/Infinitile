using System;
using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>What <see cref="LooseSearch" /> asks about a grid point (x, layer, z).</summary>
    internal interface IRockPoints{
        /// <summary><see cref="LooseSearch.Air" />, <see cref="LooseSearch.Rock" /> or <see cref="LooseSearch.Ground" />.</summary>
        int Kind(int3 point);
    }

    /// <summary>
    ///     Finds the groups of rock points without a way to the ground. Points in a common cell (26 neighbours) are joined. The
    ///     answer for a point depends on the points alone, never on where a search starts: a group within the bound is always
    ///     followed to its end, and a larger one stands. Answers are kept.
    /// </summary>
    internal unsafe struct LooseSearch : IDisposable{
        public const int Air = 0, Rock = 1, Ground = 2;

        /// <summary>A larger group stays (the largest found on 205 km² has 185 points).</summary>
        public const int MaxPoints = 250;

        private const byte Standing = 1, Loose = 2, Asked = 3;

        private UnsafeHashMap<int3, byte> _known;
        private UnsafeList<int3> _group, _open;

        public LooseSearch(Allocator allocator){
            _known = new UnsafeHashMap<int3, byte>(256, allocator);
            _group = new UnsafeList<int3>(64, allocator);
            _open = new UnsafeList<int3>(64, allocator);
        }

        public void Dispose(){
            _known.Dispose();
            _group.Dispose();
            _open.Dispose();
        }

        public void Clear(){
            _known.Clear();
        }

        /// <summary>Whether rock point <paramref name="start" /> belongs to a group without a way to the ground.</summary>
        public bool IsLoose<TPoints>(ref TPoints points, int3 start) where TPoints : struct, IRockPoints{
            if (_known.TryGetValue(start, out byte known)) return known == Loose;
            if (points.Kind(start) != Rock) return false;
            _group.Clear();
            _open.Clear();
            Take(start);
            bool stands = false;
            while (_open.Length > 0 && !stands){
                // The lowest point first: the ground is below.
                int lowest = 0;
                for (int i = 1; i < _open.Length; i++)
                    if (_open[i].y < _open[lowest].y) lowest = i;
                int3 p = _open[lowest];
                _open.RemoveAtSwapBack(lowest);
                for (int k = 0; k < 27; k++){
                    int3 q = p + new int3(k % 3 - 1, k / 9 - 1, k / 3 % 3 - 1);
                    int kind = points.Kind(q);
                    if (kind == Air) continue;
                    if (kind == Rock && _known.TryGetValue(q, out byte state)){
                        if (state != Standing) continue;
                        stands = true;
                    }
                    else stands = kind == Ground || _group.Length == MaxPoints;

                    if (stands) break;
                    Take(q);
                }
            }

            for (int i = 0; i < _group.Length; i++) _known[_group[i]] = stands ? Standing : Loose;
            return !stands;
        }

        private void Take(int3 p){
            _known[p] = Asked;
            _group.Add(p);
            _open.Add(p);
        }
    }

    /// <summary>
    ///     Takes rock out of the terrain that hangs in the air: the value of every grid point of a group without a way to the
    ///     ground (<see cref="LooseSearch" />) becomes 0. Ground is a layer under its column's own range, which is rock
    ///     without being computed. A chunk answers for a point alone and follows the group past its edge itself, so
    ///     neighbours agree: up to <see cref="Near" /> grid columns out from the chunk's own padded lattice, farther out from
    ///     the lattice of the chunk that owns the point, made here again with that chunk's feature list.
    ///     <para>
    ///         The cave, water skin and aquifer passes need not ask: no cell a loose group touches has a standing rock point, so
    ///         all of it is air afterwards and nothing there is left to carve, seal or keep.
    ///     </para>
    ///     Allocated with the first point in doubt, or when the trees round a chunk at a beach need points of another chunk's lattice (<see cref="Patch{TPrograms}" />); few chunks need either.
    /// </summary>
    internal unsafe struct LooseRock{
        /// <summary>Grid columns round the chunk where its own lattice is exact: its outermost points lack the slope channel and features may be missing there.</summary>
        private const int Near = DensityLayout.ChunkLatticeOffset - 1;

        private const int Cells = DensityLayout.CellColumns;
        private const int Layers = DensityLayout.MaxLayers;
        private const int Lanes = GraphLimits.MaxLanes;

        /// <summary>P1 of another chunk, <see cref="Chunk" /> chunks away.</summary>
        private struct Tile{
            public int2 Chunk;
            public float* Lattice, DeltaUp, DeltaDown;
        }

        private void* _worldGen;
        private Allocator _allocator;
        private byte _made;
        private LooseSearch _search;

        /// <summary>The corner columns asked for: their index, own range, and values per layer as the corner program gives them.</summary>
        private UnsafeHashMap<int2, int> _columns;

        private UnsafeList<int2> _ranges;
        private UnsafeList<float> _values;
        private UnsafeList<Tile> _tiles;

        /// <summary>Room for the points of <see cref="Patch{TPrograms}" />, made with the first ones, and the chunk whose feature list it holds.</summary>
        private DensityChunkBuffers* _patch;

        private int2 _patchOwner;

        /// <summary>Forgets the chunk before; <paramref name="worldGen" /> must outlive the passes of this one.</summary>
        public void Start(in WorldGenConfig worldGen, Allocator allocator){
            _worldGen = UnsafeUtilityExtensions.AddressOf(in worldGen);
            _allocator = allocator;
            _patchOwner = int.MaxValue;
            if (_made == 0) return;
            _search.Clear();
            _columns.Clear();
            _ranges.Clear();
            _values.Clear();
            FreeTiles();
        }

        public void Dispose(){
            if (_patch != null){
                _patch->FreeLatticeScratch();
                UnsafeUtility.Free(_patch->Lattice, _allocator);
                UnsafeUtility.Free(_patch->DeltaUp, _allocator);
                UnsafeUtility.Free(_patch->DeltaDown, _allocator);
                UnsafeUtility.Free(_patch, _allocator);
                _patch = null;
            }

            if (_made == 0) return;
            FreeTiles();
            _search.Dispose();
            _columns.Dispose();
            _ranges.Dispose();
            _values.Dispose();
            _tiles.Dispose();
            _made = 0;
        }

        private void FreeTiles(){
            for (int i = 0; i < _tiles.Length; i++){
                UnsafeUtility.Free(_tiles[i].Lattice, _allocator);
                UnsafeUtility.Free(_tiles[i].DeltaUp, _allocator);
                UnsafeUtility.Free(_tiles[i].DeltaDown, _allocator);
            }

            _tiles.Clear();
        }

        /// <summary>
        ///     Sets the loose points to 0 in layers <paramref name="lo" /> … <paramref name="hi" /> of chunk-relative corner column
        ///     (cx, cz), whose values <paramref name="layers" /> holds by layer. <paramref name="rockBelow" />: layer lo − 1 is
        ///     standing rock. Only a rock point over air can be the foot of a loose group's run, so a column without one costs a scan.
        /// </summary>
        public static void Drop<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int cx, int cz, int lo, int hi,
            bool rockBelow, float* layers, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            bool stands = rockBelow;
            for (int j = lo; j <= hi; j++){
                if (!(layers[j] > 0f)) stands = false;
                else if (!stands){
                    stands = !IsLoose(programs, terrain, code, seed, chunk, new int3(cx, j, cz), ref b, ref counters);
                    if (stands) continue;
                    layers[j] = 0f;
                    counters.LoosePoints++;
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsLoose<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int3 point,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            ref LooseRock own = ref b.Loose;
            own.Make();
            Points<TPrograms> points = new(){
                Programs = programs, Terrain = terrain, Code = code, Seed = seed, Chunk = chunk, B = (DensityChunkBuffers*)UnsafeUtility.AddressOf(ref b),
                Counters = (DensityWorkCounters*)UnsafeUtility.AddressOf(ref counters)
            };
            counters.LooseSearches++;
            return own._search.IsLoose(ref points, point);
        }

        private void Make(){
            if (_made != 0) return;
            _search = new LooseSearch(_allocator);
            _columns = new UnsafeHashMap<int2, int>(64, _allocator);
            _ranges = new UnsafeList<int2>(64, _allocator);
            _values = new UnsafeList<float>(64 * Layers, _allocator);
            _tiles = new UnsafeList<Tile>(4, _allocator);
            _made = 1;
        }

        /// <summary>
        ///     P1 of the chunk <paramref name="owner" /> chunks away, as that chunk runs it, on <paramref name="size" />² lattice
        ///     points from chunk column <paramref name="first" />: the lattice, Δup and Δdown, valid until the next call. The outermost
        ///     points lack the slope channel.
        /// </summary>
        public static void Patch<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int2 owner, int2 first, int size,
            ref DensityChunkBuffers b, out float* lattice, out float* up, out float* down) where TPrograms : struct, IGraphPrograms{
            ref LooseRock own = ref b.Loose;
            if (own._patch == null){
                own._patch = (DensityChunkBuffers*)UnsafeUtility.Malloc(sizeof(DensityChunkBuffers), 64, own._allocator);
                *own._patch = DensityChunkBuffers.AllocateLattice(terrain.Graph, own._allocator);
            }

            // The features of the owner's list raise and lower its points, so the list is the owner's too.
            if (math.any(own._patchOwner != owner)){
                FeatureList.Run(programs, code, terrain, UnsafeUtility.AsRef<WorldGenConfig>(own._worldGen), chunk + owner * DensityLayout.ChunkSize, ref *own._patch);
                own._patchOwner = owner;
            }

            GraphWorkCounters graph = default;
            DensityPasses.Columns(programs, terrain, code, seed, chunk + first, size, ref *own._patch, ref graph);
            lattice = own._patch->Lattice;
            up = own._patch->DeltaUp;
            down = own._patch->DeltaDown;
        }

        /// <summary>The terrain's grid points as the terrain pass of the chunk that owns them has them, before anything is dropped.</summary>
        private struct Points<TPrograms> : IRockPoints where TPrograms : struct, IGraphPrograms{
            public TPrograms Programs;
            public DensityTerrainGraph Terrain;
            public GraphCode Code;
            public uint Seed;
            public int2 Chunk;
            public DensityChunkBuffers* B;
            public DensityWorkCounters* Counters;

            public int Kind(int3 p){
                int i = Column(p.xz);
                int2 range = B->Loose._ranges[i];
                if (p.y < range.x || p.y < 0) return LooseSearch.Ground;
                return p.y <= range.y && B->Loose._values[i * Layers + p.y] > 0f ? LooseSearch.Rock : LooseSearch.Air;
            }

            private int Column(int2 c){
                ref LooseRock own = ref B->Loose;
                if (own._columns.TryGetValue(c, out int i)) return i;
                i = own._ranges.Length;
                own._columns.Add(c, i);
                own._values.Resize((i + 1) * Layers);
                float* to = own._values.Ptr + i * Layers;
                int topBlock = math.min(DensityLayout.BlocksPerColumn - 1, (int)math.floor(Terrain.SlideEnd / DensityLayout.BlockHeight));
                int top = (topBlock + 1) * (DensityLayout.BlockHeight / Terrain.CellHeight);
                int2 range;
                if (math.all(c >= 0) && math.all(c <= Cells)){
                    // The chunk's own columns, computed by its terrain pass. A dropped point is known by now, and with it every
                    // column round it, so the values copied here are the program's.
                    int at = c.y * DensityLayout.CornerColumns + c.x;
                    range = new int2(B->OwnLow[at], math.min(B->OwnHigh[at], top));
                    float* from = B->Corners + at * Layers;
                    for (int j = range.x; j <= range.y; j++) to[j] = from[j];
                }
                else{
                    float* lattice = B->Lattice, up = B->DeltaUp, down = B->DeltaDown;
                    int2 local = c;
                    if (math.any(c < -Near) || math.any(c > Cells + Near)){
                        int2 owner = new(DensityPasses.FloorDiv(c.x, Cells), DensityPasses.FloorDiv(c.y, Cells));
                        Tile tile = Lattice(owner);
                        lattice = tile.Lattice;
                        up = tile.DeltaUp;
                        down = tile.DeltaDown;
                        local = c - owner * Cells;
                    }

                    int l = (DensityLayout.ChunkLatticeOffset + local.y) * DensityLayout.LatticeSize + DensityLayout.ChunkLatticeOffset + local.x;
                    range = DensityPasses.OwnRange(Terrain, lattice, up, down, l);
                    range.y = math.min(range.y, top);
                    Run(c, range, lattice, l, to);
                }

                own._ranges.Add(range);
                return i;
            }

            /// <summary>The corner program on the layers of <paramref name="range" />, with the terrain pass's inputs.</summary>
            private void Run(int2 c, int2 range, float* lattice, int l, float* to){
                GraphProgram program = Code.Programs[Terrain.CornerProgram];
                int marker = -1;
                for (int o = 0; o < program.OutputCount; o++){
                    GraphSlot s = Code.Slots[program.OutputStart + o];
                    if (s.Slot == Terrain.Marker) marker = s.Register;
                }

                float* registers = B->Registers;
                // Counted apart: the graph's own counters stay the work of the passes.
                GraphWorkCounters graph = default;
                for (int from = range.x; from <= range.y; from += Lanes){
                    int n = math.min(range.y - from + 1, Lanes);
                    int padded = (n + 3) & ~3;
                    for (int i = 0; i < padded; i++){
                        registers[i] = Chunk.x + 4 * c.x;
                        registers[Lanes + i] = (from + math.min(i, n - 1)) * Terrain.CellHeight;
                        registers[2 * Lanes + i] = Chunk.y + 4 * c.y;
                    }

                    for (int i = 0; i < program.InputCount; i++){
                        GraphSlot s = Code.Slots[program.InputStart + i];
                        float v = lattice[s.Slot * DensityLayout.LatticeSize * DensityLayout.LatticeSize + l];
                        float* row = registers + s.Register * Lanes;
                        for (int k = 0; k < padded; k++) row[k] = v;
                    }

                    Programs.Run(Terrain.CornerProgram, Code, registers, B->Scratch, n, Seed, ref graph);
                    float* result = registers + marker * Lanes;
                    for (int i = 0; i < n; i++) to[from + i] = result[i];
                    Counters->LooseCorners += n;
                }
            }

            /// <summary>P1 of the chunk <paramref name="owner" /> chunks away, as that chunk runs it.</summary>
            public Tile Lattice(int2 owner){
                ref LooseRock own = ref B->Loose;
                for (int i = 0; i < own._tiles.Length; i++)
                    if (math.all(own._tiles[i].Chunk == owner)) return own._tiles[i];
                int2 origin = Chunk + owner * DensityLayout.ChunkSize;
                GraphWorkCounters graph = default;
                DensityChunkBuffers other = DensityChunkBuffers.AllocateLattice(Terrain.Graph, own._allocator);
                FeatureList.Run(Programs, Code, Terrain, UnsafeUtility.AsRef<WorldGenConfig>(own._worldGen), origin, ref other);
                DensityPasses.Columns(Programs, Terrain, Code, Seed, origin - DensityLayout.Padding, DensityLayout.LatticeSize, ref other, ref graph);
                Tile tile = new(){ Chunk = owner, Lattice = other.Lattice, DeltaUp = other.DeltaUp, DeltaDown = other.DeltaDown };
                other.FreeLatticeScratch();
                own._tiles.Add(tile);
                Counters->LooseLattices++;
                return tile;
            }
        }
    }
}
