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
    ///     The rock skin of WorldGen v2 (§10.17) on the shipped graph and settings: every carved air voxel closer than its
    ///     skin width to terrain water goes back to terrain and no other voxel changes, against a brute-force reference that
    ///     reads the water from the chunk and its eight neighbour chunks' own terrain, so the ring outside the chunk is
    ///     exact on every seam.
    /// </summary>
    public class DensityWaterSkinTests{
        private const int Height = DensityLayout.Height;
        private const int Size = DensityLayout.ChunkSize;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            FixtureVoxelIds ids = new();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
            _worldGen.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _worldGen, _graph);
            Assert.IsTrue(_worldGen.Caves.Enabled, "the shipped settings carve caves");
            Assert.Greater(_worldGen.Caves.WaterSkin.y, 0f, "the shipped settings keep a rock skin");
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _worldGen.Dispose();
        }

        private static int Index(int x, int y, int z){
            return (x * Size + z) * Height + y;
        }

        /// <summary>
        ///     Ocean and coast chunks of the benchmark fixture, the Desert lake over a canyon, the Forest canyon near the sea
        ///     level and the Savanna canyon by a river, as block origins.
        /// </summary>
        private static IEnumerable<int2> TestChunks(){
            return new[]{ DensityChunkClass.Ocean, DensityChunkClass.Coast, DensityChunkClass.CoastalCliff }
                .SelectMany(c => DensityFixture.Chunks(c).Take(2)).Select(c => c * Size)
                .Concat(new[]{ new int2(1504, -768), new int2(1536, -768), new int2(192, 32), new int2(1376, 192) });
        }

        /// <summary>The shipped settings without the aquifer, with or without the skin.</summary>
        private WorldGenConfig Config(bool skin){
            WorldGenConfig w = _worldGen;
            w.Caves.Aquifers = false;
            if (!skin) w.Caves.WaterSkin = float2.zero;
            return w;
        }

        [Test]
        public void Skin_EqualsTheReference(){
            WorldGenConfig on = Config(true), off = Config(false);
            float2 skin = on.Caves.WaterSkin;
            int reach = (int)math.ceil(skin.y), water = math.clamp(on.WaterLevel, 0, Height), lavaLevel = on.Caves.LavaLevel;
            int side = Size + 2 * reach;
            // Offsets within the reach, nearest first, so the search stops at the first water voxel.
            List<int3> offsets = new();
            for (int dx = -reach; dx <= reach; dx++)
            for (int dy = -reach; dy <= reach; dy++)
            for (int dz = -reach; dz <= reach; dz++)
                if (dx * dx + dy * dy + dz * dz < reach * reach)
                    offsets.Add(new int3(dx, dy, dz));
            offsets.Sort((a, b) => math.lengthsq(a).CompareTo(math.lengthsq(b)));

            List<string> failures = new();
            long carvedNearWater = 0, reverted = 0, fromRing = 0, counted = 0;
            foreach (int2 origin in TestChunks()){
                using DensityProbeResult before = DensityProbe.Run(_graph, off, origin, DensityChunk.PassTerrain);
                using DensityProbeResult after = DensityProbe.Run(_graph, on, origin, DensityChunk.PassTerrain);
                counted += after.Counters.Caves.SkinVoxels;
                // Terrain water over the chunk and the reach around it, from each owner's own terrain class.
                bool[] wet = new bool[side * side * water];
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++){
                    int2 at = origin + new int2(dx, dz) * Size;
                    using DensityProbeResult owner = dx == 0 && dz == 0 ? null : DensityProbe.Run(_graph, off, at, DensityChunk.PassTerrain);
                    DensityProbeResult src = owner ?? before;
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++){
                        int gx = dx * Size + x + reach, gz = dz * Size + z + reach;
                        if (gx < 0 || gx >= side || gz < 0 || gz >= side) continue;
                        for (int y = 0; y < water; y++)
                            wet[(gx * side + gz) * water + y] = src.Solid[Index(x, y, z)] == 0;
                    }
                }

                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                for (int y = 0; y < Height; y++){
                    int i = Index(x, y, z);
                    byte expected = before.Solid[i];
                    if (expected == 2 && y > lavaLevel && y < water + reach){
                        int best = int.MaxValue;
                        int3 nearest = default;
                        foreach (int3 o in offsets){
                            int3 q = new int3(x, y, z) + o;
                            if (q.y < 0 || q.y >= water || !wet[((q.x + reach) * side + q.z + reach) * water + q.y]) continue;
                            best = (int)math.lengthsq(o);
                            nearest = q;
                            break;
                        }

                        if (best != int.MaxValue){
                            carvedNearWater++;
                            float w = WaterSkinPass.Width(new int3(origin.x + x, y, origin.y + z), on.Seed, skin);
                            if (best < w * w){
                                expected = 1;
                                reverted++;
                                if (nearest.x < 0 || nearest.x >= Size || nearest.z < 0 || nearest.z >= Size) fromRing++;
                            }
                        }
                    }

                    if (after.Solid[i] != expected && failures.Count < 50)
                        failures.Add($"chunk {origin} ({x}, {y}, {z}): class {after.Solid[i]}, the reference gives {expected} (before the skin {before.Solid[i]})");
                }
            }

            TestContext.WriteLine($"skin {skin.x}…{skin.y}: {carvedNearWater} carved voxels within the reach of water, {reverted} back to terrain " +
                                  $"({fromRing} by water outside their chunk), counter {counted}");
            Assert.IsEmpty(failures, string.Join("\n", failures.Take(12)));
            Assert.AreEqual(reverted, counted, "the counter counts the voxels the skin turned back");
            Assert.Greater(reverted, 0, "the chunks hold carved voxels near water");
            Assert.Greater(fromRing, 0, "some voxels are decided by water in a neighbour chunk");
        }

        /// <summary>The skin width stays within the setting's range and varies over it.</summary>
        [Test]
        public void Width_StaysInItsRangeAndVaries(){
            float2 skin = _worldGen.Caves.WaterSkin;
            float lo = float.MaxValue, hi = float.MinValue;
            for (int x = -64; x < 64; x += 3)
            for (int y = 40; y < 140; y += 3)
            for (int z = -64; z < 64; z += 3){
                float w = WaterSkinPass.Width(new int3(x, y, z), _worldGen.Seed, skin);
                lo = math.min(lo, w);
                hi = math.max(hi, w);
            }

            TestContext.WriteLine($"skin {skin.x}…{skin.y}: widths {lo:F2}…{hi:F2}");
            Assert.GreaterOrEqual(lo, skin.x);
            Assert.LessOrEqual(hi, skin.y);
            Assert.Greater(hi - lo, .6f * (skin.y - skin.x), "the width varies over most of its range");
        }

        /// <summary>The ring and the grid fit the largest skin the settings allow.</summary>
        [Test]
        public void Constants_FitTheReach(){
            Assert.GreaterOrEqual(WaterSkinPass.RingCells * DensityLayout.CellXZ, WaterSkinPass.MaxReach, "the ring covers the reach");
            Assert.LessOrEqual(WaterSkinPass.RingCells, DensityLayout.ChunkLatticeOffset, "the ring's corners stay on the padded lattice");
            Assert.LessOrEqual(_worldGen.Caves.WaterSkin.y, WaterSkinPass.MaxReach);
            Assert.AreEqual(8, WaterSkinPass.NoiseSpacing, "the noise uses a shift by 3");
        }
    }
}
