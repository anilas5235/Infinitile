using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The cut after the surface rules (§10.16) on the shipped graph and settings: the rules fill the uncut terrain, so
    ///     every voxel the caves leave keeps the block the caves-off fill gives it (cut walls keep their grass, dirt and sand,
    ///     covered cave floors get nothing); carved voxels open to air, water or lava; the exposed floor of a column takes
    ///     a floor block of the land surface; and no dry-ground block lies under water at the Savanna spot of the
    ///     owner's look.
    /// </summary>
    public class DensityCutTests{
        private const int Height = DensityLayout.Height;
        private const int Size = DensityLayout.ChunkSize;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private FixtureVoxelIds _ids;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _ids = new FixtureVoxelIds();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _worldGen, _graph);
            Assert.IsTrue(_worldGen.Caves.Enabled, "the shipped settings carve caves");
            Assert.IsTrue(_worldGen.SurfaceRules.HasRules, "the shipped settings have surface rules");
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        /// <summary>The Savanna spot with grass under cave water before the cut moved (tp 1396 116 211), as a chunk origin.</summary>
        private static readonly int2 SavannaSpot = new(1376, 192);

        /// <summary>
        ///     Two chunks per class of the benchmark fixture, the hall chunks of the cave tests, the Desert lake over a
        ///     canyon and the Savanna spot, as block origins.
        /// </summary>
        private static IEnumerable<int2> TestChunks(){
            return DensityFixture.Classes.SelectMany(c => DensityFixture.Chunks(c).Take(2)).Select(c => c * Size)
                .Concat(new[]{ new int2(-128, -128), new int2(-160, -64), new int2(-320, 0), new int2(1504, -768), new int2(1536, -768), SavannaSpot });
        }

        private WorldGenConfig WithoutCaves(){
            WorldGenConfig w = _worldGen;
            w.Caves.Enabled = false;
            return w;
        }

        private static int Index(int x, int y, int z){
            return (x * Size + z) * Height + y;
        }

        /// <summary>The column's exposed floor: its top terrain voxel when carved air or water lies on it, else −1.</summary>
        private static int ExposedFloor(DensityProbeResult p, int x, int z){
            int y = Height - 1;
            while (y >= 0 && p.Solid[Index(x, y, z)] != 1) y--;
            if (y < 0 || y + 1 >= Height) return -1;
            byte above = p.Solid[Index(x, y + 1, z)];
            return above == 2 || above == 4 ? y : -1;
        }

        /// <summary>
        ///     The cut changes only carved voxels, the exposed floor and the open voxel over a carved top: every other voxel
        ///     equals the caves-off fill, so cut walls keep the pre-cut surface (grass, dirt, sand on their faces) and
        ///     covered cave floors get no floor block. Carved voxels are air, water or lava.
        /// </summary>
        [Test]
        public void Cut_KeepsThePreCutSurface(){
            WorldGenConfig off = WithoutCaves();
            int water = math.clamp(_worldGen.WaterLevel, 0, Height);
            ushort stone = _worldGen.DensityStoneVoxel, waterId = _worldGen.WaterVoxel, lava = _worldGen.Caves.LavaVoxel;
            long carved = 0, walls = 0, coveredFloors = 0;
            List<string> failures = new();
            foreach (int2 origin in TestChunks()){
                using DensityProbeResult on = DensityProbe.Run(_graph, _worldGen, origin, DensityChunk.PassSurface);
                using DensityProbeResult plain = DensityProbe.Run(_graph, off, origin, DensityChunk.PassSurface);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int floor = ExposedFloor(on, x, z);
                    for (int y = 0; y < Height; y++){
                        int i = Index(x, y, z);
                        byte s = on.Solid[i];
                        ushort got = on.Voxels[i], before = plain.Voxels[i];
                        string where = $"({origin.x + x}, {y}, {origin.y + z})";
                        if (s >= 2){
                            carved++;
                            // The exposed floor's cover (a snow layer) lies in the carved air on it.
                            if (y == floor + 1 && s == 2) continue;
                            ushort expected = s == 3 ? lava : s == 4 ? waterId : (ushort)0;
                            if (got != expected) failures.Add($"{where}: carved class {s} is {_ids.Name(got)}, not {_ids.Name(expected)}");
                            continue;
                        }

                        if (y == floor) continue;
                        // The open voxel over a carved top: the cover of the uncut top is gone with it.
                        if (s == 0 && y > 0 && on.Solid[i - 1] >= 2){
                            if (y >= water && got != 0) failures.Add($"{where}: {_ids.Name(got)} over a carved top");
                            continue;
                        }

                        // The open voxel over the exposed floor may take the floor's cover.
                        if (s == 0 && y == floor + 1) continue;
                        if (got != before){
                            failures.Add($"{where}: {_ids.Name(got)}, the caves-off fill gives {_ids.Name(before)} (class {s})");
                            continue;
                        }

                        if (s != 1 || y + 1 >= Height) continue;
                        bool cutAbove = on.Solid[i + 1] >= 2;
                        if (cutAbove) coveredFloors++;
                        bool cutBeside = x > 0 && on.Solid[Index(x - 1, y, z)] >= 2 || x < Size - 1 && on.Solid[Index(x + 1, y, z)] >= 2 ||
                                         z > 0 && on.Solid[Index(x, y, z - 1)] >= 2 || z < Size - 1 && on.Solid[Index(x, y, z + 1)] >= 2;
                        if (cutBeside && got != stone) walls++;
                    }
                }
            }

            Assert.IsEmpty(failures, $"{failures.Count} voxels differ:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(carved, 0, "the chunks hold caves");
            Assert.Greater(walls, 0, "cut walls keep surface blocks on their faces");
            Assert.Greater(coveredFloors, 0, "covered cave floors keep the uncut fill");
        }

        /// <summary>
        ///     An exposed floor takes a floor block of the land surface: where the cut changed it, the block is one the
        ///     caves-off fill gives a dry top (open to the sky) or, under water, a sea or lake floor. Dry exposed floors in
        ///     the surface band that change exist.
        /// </summary>
        [Test]
        public void Cut_ExposedFloorsTakeASurfaceBlock(){
            WorldGenConfig off = WithoutCaves();
            int water = math.clamp(_worldGen.WaterLevel, 0, Height);
            HashSet<ushort> dryTops = new(), wetTops = new();
            List<(int2 at, int y, bool dry, ushort got, ushort before)> floors = new();
            long applied = 0;
            foreach (int2 origin in TestChunks()){
                using DensityProbeResult on = DensityProbe.Run(_graph, _worldGen, origin, DensityChunk.PassSurface);
                using DensityProbeResult plain = DensityProbe.Run(_graph, off, origin, DensityChunk.PassSurface);
                applied += on.Counters.Surface.ExposedFloors;
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int top = plain.Heightmap[x * Size + z];
                    if (top >= 0) (top + 1 >= water ? dryTops : wetTops).Add(plain.Voxels[Index(x, top, z)]);
                    int floor = ExposedFloor(on, x, z);
                    if (floor < 0) continue;
                    int i = Index(x, floor, z);
                    floors.Add((origin + new int2(x, z), floor, on.Solid[i + 1] == 2, on.Voxels[i], plain.Voxels[i]));
                }
            }

            List<string> failures = new();
            int changedDry = 0, changedWet = 0;
            foreach ((int2 at, int y, bool dry, ushort got, ushort before) in floors){
                if (got == before) continue;
                if (dry) changedDry++;
                else changedWet++;
                if (!(dry ? dryTops : wetTops).Contains(got))
                    failures.Add($"({at.x}, {y}, {at.y}) {(dry ? "dry" : "under water")}: {_ids.Name(before)} became {_ids.Name(got)}, which no {(dry ? "dry top" : "water floor")} has");
            }

            TestContext.WriteLine($"{floors.Count} exposed floors, {applied} took the rules' block, changed {changedDry} dry and {changedWet} under water");
            Assert.IsEmpty(failures, string.Join("\n", failures.Take(12)));
            Assert.Greater(changedDry, 0, $"dry exposed floors take the top ({floors.Count} exposed floors, {applied} applied)");
            Assert.GreaterOrEqual(applied, changedDry + changedWet);
        }

        /// <summary>
        ///     At the Savanna spot of the owner's look and around it, no grass (a biome's top or meadow block named
        ///     Grass) lies right under water, on the final voxels: flooded cave floors under a roof keep the uncut fill, and
        ///     exposed ones take a water floor.
        /// </summary>
        [Test]
        public void Cut_NoGrassUnderWater_AtTheSavannaSpot(){
            ushort waterId = _worldGen.WaterVoxel;
            HashSet<ushort> grass = new();
            foreach (Engine.Scripts.VoxelConfig.Data.Generation.Biome.BiomeDef d in _worldGen.Layout.Defs)
            foreach (ushort id in new[]{ d.topBlock, d.meadowBlock })
                if (id != 0 && _ids.Name(id).Contains("Grass"))
                    grass.Add(id);
            Assert.Greater(grass.Count, 0, "some biome has a grass top");

            List<string> failures = new();
            long floodedFloors = 0;
            int2[] chunks = Enumerable.Range(-1, 3).SelectMany(dz => Enumerable.Range(-1, 3).Select(dx => SavannaSpot + new int2(dx, dz) * Size)).ToArray();
            foreach (int2 origin in chunks){
                using DensityProbeResult on = DensityProbe.Run(_graph, _worldGen, origin);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 0; y + 1 < Height; y++){
                    int i = Index(x, y, z);
                    if (on.Voxels[i + 1] != waterId || on.Voxels[i] == waterId || on.Voxels[i] == 0) continue;
                    if (on.Solid[i + 1] == 4) floodedFloors++;
                    if (grass.Contains(on.Voxels[i]))
                        failures.Add($"({origin.x + x}, {y}, {origin.y + z}): {_ids.Name(on.Voxels[i])} under water (class {on.Solid[i + 1]} above)");
                }
            }

            TestContext.WriteLine($"grass: {string.Join(", ", grass.Select(id => _ids.Name(id)))}; {floodedFloors} floors under cave water");
            Assert.IsEmpty(failures, $"{failures.Count} grass blocks under water:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(floodedFloors, 0, "the spot holds floors under cave water");
        }
    }
}
