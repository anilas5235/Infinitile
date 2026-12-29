using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Rock without a way to the ground is air (<see cref="LooseRock" />): the search on made-up points, then real places of the
    ///     shipped world, where every chunk and its neighbours must agree on what is gone.
    /// </summary>
    [Category(TestAreas.Terrain)]
    public class LooseRockTests{
        private const int Size = DensityLayout.ChunkSize;
        private const int Height = DensityLayout.Height;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        /// <summary>Rock at the listed points, ground under layer 0.</summary>
        private struct MadeUp : IRockPoints{
            public HashSet<int3> Rock;

            public int Kind(int3 p) => p.y < 0 ? LooseSearch.Ground : Rock.Contains(p) ? LooseSearch.Rock : LooseSearch.Air;
        }

        private static IEnumerable<int3> Line(int3 from, int3 step, int count) => Enumerable.Range(0, count).Select(i => from + i * step);

        /// <summary>Every point of <paramref name="rock" /> gets the same answer, whichever is asked first.</summary>
        private static void AssertLoose(bool loose, params int3[] rock){
            MadeUp points = new(){ Rock = rock.ToHashSet() };
            // Long groups: a few starts are enough.
            for (int first = 0; first < rock.Length; first += math.max(1, rock.Length / 8)){
                using LooseSearch search = new(Allocator.Temp);
                for (int i = 0; i < rock.Length; i++){
                    int3 p = rock[(first + i) % rock.Length];
                    Assert.AreEqual(loose, search.IsLoose(ref points, p), $"point {p}, first asked {rock[first]}");
                }
            }
        }

        [Test]
        public void Search_PointsInTheAir_AreLoose(){
            AssertLoose(true, new int3(0, 5, 0));
            AssertLoose(true, new int3(0, 5, 0), new int3(1, 5, 0));
            AssertLoose(true, new int3(0, 5, 0), new int3(1, 6, 1));
            AssertLoose(true, new int3(-3, 1, 7));
        }

        [Test]
        public void Search_PointsWithAWayDown_Stand(){
            AssertLoose(false, new int3(0, 0, 0));
            AssertLoose(false, Line(int3.zero, new int3(0, 1, 0), 6).ToArray());
            // A leg that touches only across a cell, and an overhang whose only leg is far off and higher up than its tip.
            AssertLoose(false, new int3(0, 0, 0), new int3(1, 1, 1));
            AssertLoose(false, Line(int3.zero, new int3(0, 1, 0), 9).Concat(Line(new int3(1, 8, 0), new int3(1, 0, 0), 12)).Append(new int3(12, 7, 0)).Append(new int3(12, 6, 0)).ToArray());
            // An arch.
            AssertLoose(false, Line(int3.zero, new int3(0, 1, 0), 5).Concat(Line(new int3(8, 0, 0), new int3(0, 1, 0), 5)).Concat(Line(new int3(1, 5, 0), new int3(1, 0, 0), 7)).ToArray());
        }

        [Test]
        public void Search_AGroupOverTheBound_Stands(){
            AssertLoose(true, Line(new int3(0, 9, 0), new int3(1, 0, 0), LooseSearch.MaxPoints).ToArray());
            AssertLoose(false, Line(new int3(0, 9, 0), new int3(1, 0, 0), LooseSearch.MaxPoints + 1).ToArray());
        }

        [Test]
        public void Search_GroupsApart_AreJudgedApart(){
            MadeUp points = new(){ Rock = new HashSet<int3>{ new(0, 0, 0), new(0, 1, 0), new(0, 4, 0), new(4, 1, 0) } };
            using LooseSearch search = new(Allocator.Temp);
            Assert.IsFalse(search.IsLoose(ref points, new int3(0, 1, 0)));
            Assert.IsTrue(search.IsLoose(ref points, new int3(0, 4, 0)));
            Assert.IsTrue(search.IsLoose(ref points, new int3(4, 1, 0)));
            Assert.IsFalse(search.IsLoose(ref points, new int3(9, 9, 9)), "air is not a loose rock");
        }

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            FixtureVoxelIds ids = new();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent, inLiquidOf: ids.InLiquidOf);
            DensityFixture.UseShippedSurface(ref _worldGen, _graph);
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        /// <summary>Pieces on a chunk's edge and corner, inside a chunk, over water, a ledge whose foot is gone in the belt round a swamp, and a flying island wider than a chunk: gone, for every chunk that sees them.</summary>
        [TestCase(1337, 15552, 176, -15112, 1)]
        [TestCase(1337, 3748, 184, -1652, 1)]
        [TestCase(1337, -772, 152, 268, 1)]
        [TestCase(1337, -12768, 152, 728, 1)]
        [TestCase(4711, -1696, 160, -6500, 1)]
        [TestCase(90210, -4564, 144, -2648, 1)]
        [TestCase(90210, -1444, 144, 5828, 1)]
        [TestCase(4711, -327, 160, 3370, 1)]
        [TestCase(4711, -11048, 160, -10720, 1)]
        [TestCase(4711, -5372, 136, 13440, 2)]
        public void Piece_IsGone_ForEveryChunk(int seed, int x, int y, int z, int reach){
            using ProbeMap probes = Region(seed, x, z, reach, out int2 centre);
            Assert.AreEqual(0, probes[centre * Size].Solid[Voxel(x, y, z)], "the piece's own grid point");
            Assert.Greater(probes.Values.Sum(p => p.Counters.LoosePoints), 0, "a piece was there");
            if (reach > 1) Assert.Greater(probes.Values.Sum(p => p.Counters.LooseLattices), 0, "a search left the padded lattice of its chunk");
            AssertNothingHangs(probes, centre, reach);
            AssertRingsAgree(probes, centre, reach);
            AssertBiomeMapsAgree(probes);
        }

        /// <summary>A block that touches its hill only across a cell, a wide overhang and a natural bridge: no point near them is dropped, and they still hang over air.</summary>
        [TestCase(1337, -3228, 1852, 1)]
        [TestCase(4711, 7456, -14396, 100)]
        [TestCase(4711, -7206, -3995, 100)]
        public void RockWithAWayDown_Stays(int seed, int x, int z, int columns){
            using ProbeMap probes = Region(seed, x, z, 1, out _);
            Assert.AreEqual(0, probes.Values.Sum(p => p.Counters.LoosePoints), "points dropped");
            int over = 0;
            for (int cx = x - 24; cx <= x + 24; cx++)
            for (int cz = z - 24; cz <= z + 24; cz++)
                if (Gap(probes, cx, cz) >= 8) over++;
            Assert.GreaterOrEqual(over, columns, "columns with rock over 8 or more blocks of air");
        }

        /// <summary>The air under the top rock of world column (x, z), down to the next rock.</summary>
        private static int Gap(ProbeMap probes, int x, int z){
            DensityProbeResult p = probes[new int2((int)math.floor(x / (float)Size), (int)math.floor(z / (float)Size)) * Size];
            int column = Voxel(x, 0, z), y = Height - 1, gap = 0;
            while (y > 0 && p.Solid[column + y] == 0) y--;
            while (y > 0 && p.Solid[column + y] != 0) y--;
            while (y > 0 && p.Solid[column + y] == 0){
                y--;
                gap++;
            }

            return y > 0 ? gap : 0;
        }

        private ProbeMap Region(int seed, int x, int z, int reach, out int2 centre){
            int2 c = new((int)math.floor(x / (float)Size), (int)math.floor(z / (float)Size));
            centre = c;
            WorldGenConfig config = _worldGen;
            config.Seed = (uint)seed;
            // A pond is dug after the terrain and only in its own chunk; the ring reads the ground without it.
            config.Strata.Ponds.Chance = 0f;
            return Probes.Map(_graph, config, from dx in Enumerable.Range(-reach, 2 * reach + 1) from dz in Enumerable.Range(-reach, 2 * reach + 1) select (c + new int2(dx, dz)) * Size,
                flora: true);
        }

        private static int Voxel(int x, int y, int z) => (((x % Size + Size) % Size) * Size + (z % Size + Size) % Size) * Height + y;

        /// <summary>
        ///     No blocks of the uncut terrain without a way through block faces to the region's side or the rock under y 96. Up to 40 may be
        ///     left: a piece that touches its hill only across a cell stands.
        /// </summary>
        private static void AssertNothingHangs(ProbeMap probes, int2 centre, int reach){
            const int floor = 96;
            int side = (2 * reach + 1) * Size, layers = Height - floor;
            byte[] rock = new byte[side * side * layers];
            foreach (KeyValuePair<int2, DensityProbeResult> p in probes){
                byte[] solid = p.Value.Solid.ToArray();
                int2 at = p.Key - (centre - reach) * Size;
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = floor; y < Height; y++)
                    if (solid[(x * Size + z) * Height + y] != 0) rock[((x + at.x) * side + z + at.y) * layers + y - floor] = 1;
            }

            int[] steps ={ 1, -1, layers, -layers, side * layers, -side * layers };
            Stack<int> open = new();
            for (int i = 0; i < rock.Length; i++){
                int x = i / layers / side, z = i / layers % side;
                if (rock[i] == 0 || i % layers != 0 && x != 0 && z != 0 && x != side - 1 && z != side - 1) continue;
                rock[i] = 0;
                open.Push(i);
            }

            Spread(rock, steps, open);
            for (int i = 0; i < rock.Length; i++){
                if (rock[i] == 0) continue;
                rock[i] = 0;
                open.Push(i);
                int size = Spread(rock, steps, open);
                Assert.LessOrEqual(size, 40, $"blocks hang in the air at column {(centre - reach) * Size + new int2(i / layers / side, i / layers % side)}, y {i % layers + floor}");
            }
        }

        private static int Spread(byte[] rock, int[] steps, Stack<int> open){
            int size = 0;
            while (open.Count > 0){
                int i = open.Pop();
                size++;
                foreach (int s in steps){
                    int j = i + s;
                    if (j < 0 || j >= rock.Length || rock[j] == 0) continue;
                    rock[j] = 0;
                    open.Push(j);
                }
            }

            return size;
        }

        /// <summary>What a chunk computes for the ground around it equals what its neighbours have there.</summary>
        private static void AssertRingsAgree(ProbeMap probes, int2 centre, int reach){
            List<string> failures = new();
            long compared = 0;
            foreach (KeyValuePair<int2, DensityProbeResult> p in probes)
                for (int x = -FloraRing.Reach; x < Size + FloraRing.Reach; x++)
                for (int z = -FloraRing.Reach; z < Size + FloraRing.Reach; z++){
                    int2 d = new(x < 0 ? -1 : x >= Size ? 1 : 0, z < 0 ? -1 : z >= Size ? 1 : 0);
                    if (d.Equals(int2.zero) || !probes.TryGetValue(p.Key + d * Size, out DensityProbeResult owner)) continue;
                    int ring = (x + FloraRing.Reach) * FloraRing.Side + z + FloraRing.Reach, column = (x - d.x * Size) * Size + z - d.y * Size;
                    int here = p.Value.RingHeights[ring], there = owner.Heightmap[column];
                    int below = p.Value.RingRunBelow[ring], belowThere = 0;
                    while (belowThere < FloraRing.MaxRunBelow && there - belowThere - 1 >= 0 && owner.Solid[column * Height + there - belowThere - 1] != 0) belowThere++;
                    compared++;
                    if (here != there || below != belowThere)
                        failures.Add($"chunk {p.Key / Size}, column ({x}, {z}): top {here} with {below} below, the owner has {there} with {belowThere}");
                }

            Assert.Greater(compared, 0);
            Assert.IsEmpty(failures, $"{failures.Count} of {compared} columns differ:\n" + string.Join("\n", failures.Take(12)));
        }

        /// <summary>The biome and the wet flag a chunk gives the columns around it equal what their own chunks have.</summary>
        private static void AssertBiomeMapsAgree(ProbeMap probes){
            const int pad = DensityLayout.BiomePadding;
            List<string> failures = new();
            long compared = 0;
            foreach (KeyValuePair<int2, DensityProbeResult> p in probes)
                for (int x = -pad; x < Size + pad; x++)
                for (int z = -pad; z < Size + pad; z++){
                    int2 d = new(x < 0 ? -1 : x >= Size ? 1 : 0, z < 0 ? -1 : z >= Size ? 1 : 0), own = new int2(x, z) - d * Size;
                    if (d.Equals(int2.zero) || !probes.TryGetValue(p.Key + d * Size, out DensityProbeResult owner)) continue;
                    byte here = p.Value.PaddedHardAt(x, z), there = owner.PaddedHardAt(own.x, own.y);
                    bool wet = p.Value.PaddedWetAt(x, z), wetThere = owner.PaddedWetAt(own.x, own.y);
                    compared++;
                    if (here != there || wet != wetThere)
                        failures.Add($"chunk {p.Key / Size}, column ({x}, {z}): biome {here}, wet {wet}; the owner has {there}, {wetThere}");
                }

            Assert.Greater(compared, 0);
            Assert.IsEmpty(failures, $"{failures.Count} of {compared} columns differ:\n" + string.Join("\n", failures.Take(12)));
        }
    }
}
