using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Blending;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Engine.Scripts.WorldGen.Surface;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Editor.WorldGen{
    /// <summary>Chunk classes of the benchmark fixture (§17.5).</summary>
    public enum DensityChunkClass{
        Ocean,
        Coast,
        Lowland,
        Massif,
        TallMassif,
        CoastalCliff
    }

    /// <summary>
    ///     The benchmark fixture of WorldGen v2 (DEC-147, §17.5): a frozen copy of the noise graph under Tests/ that does
    ///     not move with tuning, a seed, and a fixed list of chunks per class. The work-counter tests, the voxel
    ///     hash and <c>BiomePassBenchmark</c> read it; the timing rows of the game's job use
    ///     the chunk lists with the shipped graph (DEC-1140). The chunk lists come from <see cref="Classify" /> (DensityFixtureTests'
    ///     explicit finder) and are not recomputed.
    /// </summary>
    public static class DensityFixture{
        public const string GraphPath = "Assets/Engine/Tests/Fixtures/DensityFixture/NoiseGraph.json";
        public const uint Seed = 1337u;

        /// <summary>The shipped biome set and the shipped DistanceBlend width (WorldGenSettings.MaterialBlendWidth).</summary>
        public const string BiomeSetPath = "Assets/EngineSettings/BiomeSet_Default.asset";

        /// <summary>The shipped world settings: the fixture takes their feature rows (§10.11).</summary>
        public const string WorldGenSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        public const float BlendWidth = 32f;

        /// <summary>The water level of the hand-built test world (<see cref="UseTestWorld" />), three blocks under the shipped sea.</summary>
        public const int TestWaterLevel = 124;

        /// <summary>
        ///     Makes <paramref name="settings" />, created in code, the plain world the hand-built tests and benchmarks stand on:
        ///     the density generator with its base caves alone. The passes that are on by default are off here, because they
        ///     would change the pinned test chunks; a test adds what it checks.
        /// </summary>
        public static void UseTestWorld(WorldGenSettings settings){
            settings.Generator = WorldGenerator.Density;
            settings.WaterLevel = TestWaterLevel;
            CaveSettings caves = settings.Caves;
            caves.Aquifers = caves.Canyons = caves.Carver = caves.SeaCaves = caves.FloorPools = caves.Dressing = caves.LargeVeins = caves.Geodes = false;
            settings.Strata.FoldAmplitude = 0f;
            settings.Strata.SkinDepth = settings.Strata.OreFreeDepth = 0;
        }

        /// <summary>Gives <paramref name="cfg" /> the shipped sea level instead of the test world's (<see cref="TestWaterLevel" />).</summary>
        public static void UseShippedSea(ref WorldGenConfig cfg){
            cfg.WaterLevel = WorldGenSettings.DefaultWaterLevel;
        }

        /// <summary>
        ///     Gives <paramref name="cfg" /> the shipped biome layout and the DistanceBlend material kernel, so the biome
        ///     and blend passes (P2, P3) run as in the game; disposes what it replaces.
        /// </summary>
        public static void UseShippedBiomes(ref WorldGenConfig cfg, Allocator allocator = Allocator.Persistent){
            UseShippedSea(ref cfg);
            if (cfg.Layout.IsCreated) cfg.Layout.Dispose();
            cfg.Layout = BiomeLayoutData.Create(BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(BiomeSetPath)), null, allocator);
            if (cfg.MaterialTaps.IsCreated) cfg.MaterialTaps.Dispose();
            cfg.MaterialMethod = BlendMethod.DistanceBlend;
            cfg.MaterialKernel = KernelSet.Build(BlendWidth, allocator, out cfg.MaterialTaps);
        }

        /// <summary>
        ///     Gives <paramref name="cfg" /> the shipped biome layout with real voxel ids (<see cref="FixtureVoxelIds" />),
        ///     the DistanceBlend kernel and the shipped surface rules compiled against <paramref name="graph" />, so the
        ///     fill runs as in the game (WorldGen v2 §7). Water, ice and the generator's stone take their ids too.
        /// </summary>
        public static FixtureVoxelIds UseShippedSurface(ref WorldGenConfig cfg, CompiledNoiseGraph graph, Allocator allocator = Allocator.Persistent){
            FixtureVoxelIds ids = new();
            BiomeLayout layout = BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(BiomeSetPath));
            UseShippedBiomes(ref cfg, allocator);
            cfg.Layout.Dispose();
            cfg.Layout = BiomeLayoutData.Create(layout, ids.Id, allocator);
            cfg.WaterVoxel = (ushort)ids.ByName("std:Water");
            cfg.IceVoxel = (ushort)ids.ByName("std:Ice");
            cfg.DensityStoneVoxel = (ushort)ids.ByName("std:Stone");
            if (cfg.SurfaceRules.IsCreated) cfg.SurfaceRules.Dispose();
            using SurfaceRuleCompileResult rules = SurfaceRuleCompiler.CompileShipped(layout, cfg.Layout.Defs.ToArray(), graph, ids.ByName, allocator);
            if (!rules.Succeeded) throw new InvalidOperationException("The shipped surface rules do not compile:\n" + rules.ErrorText());
            cfg.SurfaceRules = rules.TakeRules();
            if (cfg.PlantGround.IsCreated) cfg.PlantGround.Dispose();
            cfg.PlantGround = Engine.Scripts.WorldGen.Flora.PlantGroundTable.Create(ids.Count, ids.VoxelOf, allocator);
            UseShippedFeatures(ref cfg, graph, allocator);
            UseShippedStrata(ref cfg, graph, ids, allocator);
            return ids;
        }

        /// <summary>The shipped feature rows (§10.11) with the shipped BiomeSet's ids, bound to <paramref name="graph" />.</summary>
        public static void UseShippedFeatures(ref WorldGenConfig cfg, CompiledNoiseGraph graph, Allocator allocator = Allocator.Persistent){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(WorldGenSettingsPath);
            if (!shipped) throw new InvalidOperationException("The shipped WorldGenSettings asset is missing.");
            cfg.Features.Dispose();
            cfg.Features = Engine.Scripts.WorldGen.Geology.FeatureConfig.Create(shipped.Features, AssetDatabase.LoadAssetAtPath<BiomeSet>(BiomeSetPath), allocator);
            string error = Engine.Scripts.WorldGen.Geology.FeatureList.Bind(cfg.Features, graph);
            if (error != null) throw new InvalidOperationException(error);
        }

        /// <summary>The shipped strata rules (§10.10) with the fixture's voxel ids and the shipped BiomeSet, bound to <paramref name="graph" />.</summary>
        public static void UseShippedStrata(ref WorldGenConfig cfg, CompiledNoiseGraph graph, FixtureVoxelIds ids, Allocator allocator = Allocator.Persistent){
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(WorldGenSettingsPath);
            if (!shipped) throw new InvalidOperationException("The shipped WorldGenSettings asset is missing.");
            cfg.Strata.Dispose();
            cfg.Strata = Engine.Scripts.WorldGen.Geology.StrataConfig.Create(shipped.Strata, AssetDatabase.LoadAssetAtPath<BiomeSet>(BiomeSetPath), ids.Id, allocator, shipped.Features);
            string error = Engine.Scripts.WorldGen.Geology.Strata.Bind(cfg.Strata, graph);
            if (error != null) throw new InvalidOperationException(error);
        }

        public static readonly DensityChunkClass[] Classes = (DensityChunkClass[])Enum.GetValues(typeof(DensityChunkClass));

        // Chunk coordinates (in chunks), eight per class, from the finder on the fixture graph with Seed (radius 512, step 8,
        // water level 127), made on the frozen fixture graph (DEC-227).
        private static readonly int2[] Ocean ={ new int2(0, -16), new int2(-16, 0), new int2(-8, -16), new int2(8, -16), new int2(-16, -8), new int2(-16, -16), new int2(0, -24), new int2(-24, 0) };
        private static readonly int2[] Coast ={ new int2(0, 0), new int2(-8, 0), new int2(8, 0), new int2(8, 8), new int2(0, 16), new int2(16, 8), new int2(16, 16), new int2(24, 0) };
        private static readonly int2[] Lowland ={ new int2(0, -8), new int2(-8, 16), new int2(8, 16), new int2(16, -16), new int2(-16, 16), new int2(24, -16), new int2(-24, 16), new int2(24, 16) };
        private static readonly int2[] Massif ={ new int2(-16, 32), new int2(-16, 48), new int2(-40, 48), new int2(56, 56), new int2(72, -48), new int2(72, 56), new int2(80, -48), new int2(80, 48) };
        private static readonly int2[] TallMassif ={ new int2(-120, -40), new int2(200, 144), new int2(48, 248), new int2(208, 144), new int2(216, 296), new int2(-352, 216), new int2(168, 400), new int2(-56, -432) };
        private static readonly int2[] CoastalCliff ={ new int2(-24, 48), new int2(-16, -104), new int2(-112, 0), new int2(-112, 24), new int2(-96, -80), new int2(-40, 120), new int2(48, 120), new int2(24, -128) };

        /// <summary>
        ///     The flora rows' extra class (AD-99): chunks with trees in Forest, Jungle and Taiga on the shipped world with
        ///     Seed, checked for their crowns in the game (AD-207). Outside the six-class mean.
        /// </summary>
        public static readonly int2[] Forest ={ new int2(9, -12), new int2(24, -17), new int2(-35, 26) };

        /// <summary>
        ///     The cloud-forest class of the flora rows (AD-207): chunks inside the cloud forest with its trees, on the shipped
        ///     world with Seed, checked for their crowns in the game. Outside the six-class mean.
        /// </summary>
        public static readonly int2[] CloudForest ={ new int2(27, -14), new int2(35, -23), new int2(94, 115) };

        /// <summary>
        ///     The surface hints' chunks (§10.19) on the shipped world with Seed, eight each (the light rows time no
        ///     more): the shafts of the dolines nearest the origin, and chunks with rooted trees over a mossy cave. Fixed, so a
        ///     world without the hints times the same chunks. Outside the six-class mean.
        /// </summary>
        public static readonly int2[] Dolines ={ new int2(-92, -37), new int2(-97, -17), new int2(-99, -30), new int2(26, -106), new int2(25, -139), new int2(13, 133), new int2(129, 46), new int2(9, 139) };

        /// <inheritdoc cref="Dolines" />
        public static readonly int2[] RootedTrees ={ new int2(53, -112), new int2(53, -107), new int2(53, -110), new int2(52, -111), new int2(52, -110), new int2(55, -110), new int2(54, -112), new int2(54, -108) };

        /// <summary>
        ///     Chunks in the middle of the cave highlights (§10.19), beside the six classes: two giant halls (lava, dry), two
        ///     dripstone domes, two lakes (the second in a mossy cave) and two ravines of seed 1337. Fixed, so a world without the
        ///     highlights times the same chunks. Outside the six-class mean.
        /// </summary>
        public static readonly int2[] Highlights ={ new int2(-18, -7), new int2(-28, 48), new int2(5, -1), new int2(75, 36), new int2(-33, 16), new int2(81, 77), new int2(-27, 6), new int2(57, 21) };

        /// <summary>The chunks in the middle of the eight crystal caves nearest the origin (§10.19), as <see cref="Highlights" />.</summary>
        public static readonly int2[] Crystals ={ new int2(7, 78), new int2(129, 18), new int2(-135, -35), new int2(27, 139), new int2(143, 9), new int2(-151, -7), new int2(149, 59), new int2(184, 65) };

        /// <summary>Chunks with much water of the river stretches in karst galleries (§10.19), as <see cref="Highlights" />.</summary>
        public static readonly int2[] CaveRivers ={ new int2(-7, -115), new int2(20, -78), new int2(29, 112), new int2(-6, -117), new int2(30, 113), new int2(-113, -18), new int2(21, -78), new int2(28, 111) };

        /// <summary>Chunks in the middle of four surf caves (the second has a way inland), two blue holes and two grottos (§10.19), as <see cref="Highlights" />.</summary>
        public static readonly int2[] SeaCaves ={ new int2(22, -18), new int2(35, -5), new int2(30, 54), new int2(22, 61), new int2(26, -32), new int2(0, -44), new int2(29, -33), new int2(39, -45) };

        /// <summary>Chunks on the lava tubes of an active (three), a dormant (three) and an extinct volcano (two), as <see cref="Highlights" />.</summary>
        public static readonly int2[] Tubes ={ new int2(-198, -14), new int2(-198, -15), new int2(-199, -15), new int2(129, -60), new int2(132, -61), new int2(131, -61), new int2(-295, -205), new int2(-292, -206) };

        /// <summary>Chunks with the most crystal clusters in geodes near the origin (§10.5), as <see cref="Highlights" />.</summary>
        public static readonly int2[] Geodes ={ new int2(-10, -5), new int2(-12, 5), new int2(-1, -8), new int2(-1, -14), new int2(-3, 4), new int2(-2, 3), new int2(13, 4), new int2(-12, -14) };

        /// <summary>
        ///     The volcano chunks beside the six classes (DEC-541), in chunk coordinates, with their volcano: picked from the
        ///     shipped feature list of <paramref name="cfg" /> at fixed shares of each cone, so they stay on the cones when the
        ///     shapes change. The active, dormant and extinct volcano nearest the origin; the active one's crater, upper flank
        ///     and skirt past R, the dormant one's crater, mid and lower flank, the extinct one's crater, and the dormant one's
        ///     nearest cinder cone. The flanks lie across the volcano's direction (off its notch) inside 0.7 R, where every
        ///     outline still reaches (DEC-565).
        /// </summary>
        public static (int2 Chunk, Feature Volcano, string What)[] VolcanoChunks(CompiledNoiseGraph graph, in WorldGenConfig cfg){
            int type = cfg.Features.TypeIndex("volcano");
            if (type < 0) throw new InvalidOperationException("no volcano row in the settings");
            Feature[] all = FeatureList.Find(graph, cfg, new int2(-16384, -16384), new int2(16383, 16383));
            Feature Nearest(byte activity){
                return all.Where(f => f.Type == type && !f.IsMember && f.Activity == activity).OrderBy(f => math.lengthsq((float2)f.Centre)).First();
            }

            Feature active = Nearest(VolcanoShapes.Active), dormant = Nearest(VolcanoShapes.Dormant), extinct = Nearest(VolcanoShapes.Extinct);
            Feature cinder = all.Where(f => f.Type == type && f.IsMember).OrderBy(f => math.lengthsq((float2)(f.Centre - dormant.Centre))).First();
            int2 Chunk(int2 column) => (int2)math.floor((float2)column / DensityLayout.ChunkSize);

            int2 Flank(in Feature f, float u, float side){
                float rin = f.Crater + VolcanoShapes.Band;
                float2 across = new float2(-f.Dir.y, f.Dir.x) * side;
                return Chunk(f.Centre + (int2)math.round(across * (rin + u * (.7f * f.ShapeRadius - rin))));
            }

            int2 Skirt(in Feature f){
                float2 across = new float2(f.Dir.y, -f.Dir.x);
                return Chunk(f.Centre + (int2)math.round(across * (f.ShapeRadius + .3f * (f.Radius - f.ShapeRadius))));
            }

            return new[]{
                (Chunk(active.Centre), active, "active crater"), (Flank(active, .25f, 1f), active, "active upper flank"),
                (Skirt(active), active, "active skirt past R"), (Chunk(dormant.Centre), dormant, "dormant crater"),
                (Flank(dormant, .5f, 1f), dormant, "dormant mid flank"), (Flank(dormant, .9f, -1f), dormant, "dormant lower flank"),
                (Chunk(extinct.Centre), extinct, "extinct crater"), (Chunk(cinder.Centre), dormant, "cinder cone")
            };
        }

        /// <summary>
        ///     The island chunks beside the six classes (DEC-541), in chunk coordinates, with their island: picked from the
        ///     shipped feature list of <paramref name="cfg" /> at fixed shares of each shape, so they stay on the islands when
        ///     the shapes change. The shield, forested island and guyot nearest the origin (an age the 32 km square lacks is
        ///     left out): the shield's summit and its coast, the forested island's summit and its coast, the guyot's top.
        /// </summary>
        public static (int2 Chunk, Feature Island, string What)[] IslandChunks(CompiledNoiseGraph graph, in WorldGenConfig cfg){
            int hotspot = cfg.Features.TypeIndex("hotspot");
            if (hotspot < 0) throw new InvalidOperationException("no hotspot row in the settings");
            Feature[] all = FeatureList.Find(graph, cfg, new int2(-16384, -16384), new int2(16383, 16383));
            int2 Chunk(int2 column) => (int2)math.floor((float2)column / DensityLayout.ChunkSize);
            int2 Out(in Feature f, float distance) => Chunk(f.Centre + (int2)math.round(new float2(-f.Dir.y, f.Dir.x) * distance));
            List<(int2, Feature, string)> chunks = new();
            foreach (byte age in new[]{ IslandShapes.Shield, IslandShapes.Forested, IslandShapes.Guyot }){
                Feature[] found = all.Where(f => f.Type == hotspot && f.Variant == age && f.ShapeRadius > 0).OrderBy(f => math.lengthsq((float2)f.Centre)).Take(1).ToArray();
                if (found.Length == 0) continue;
                Feature island = found[0];
                string name = age == IslandShapes.Shield ? "shield" : age == IslandShapes.Forested ? "forested island" : "guyot";
                chunks.Add((Chunk(island.Centre), island, age == IslandShapes.Guyot ? "guyot top" : $"{name} summit"));
                if (age != IslandShapes.Guyot) chunks.Add((Out(island, .9f * island.ShapeRadius), island, $"{name} coast"));
            }

            if (chunks.Count == 0) throw new InvalidOperationException("no island in the 32 km square");
            return chunks.ToArray();
        }

        /// <summary>
        ///     Six chunks of the two vent fields nearest the origin (§10.18), in chunk coordinates, from the shipped feature list
        ///     of <paramref name="cfg" />: of each the chunk of its main chimney, one along the crack and one on the flank.
        /// </summary>
        public static (int2 Chunk, Feature Field, string What)[] VentChunks(CompiledNoiseGraph graph, in WorldGenConfig cfg){
            int vent = cfg.Features.TypeIndex("vent");
            if (vent < 0) throw new InvalidOperationException("no vent row in the settings");
            Feature[] fields = FeatureList.Find(graph, cfg, new int2(-16384, -16384), new int2(16383, 16383)).Where(f => f.Type == vent && f.ShapeRadius > 0)
                .OrderBy(f => math.lengthsq((float2)f.Centre)).Take(2).ToArray();
            if (fields.Length == 0) throw new InvalidOperationException("no vent field in the 32 km square");
            int2 Chunk(float2 column) => (int2)math.floor(column / DensityLayout.ChunkSize);
            return fields.SelectMany(f => {
                VentShapes.Chimney main = VentShapes.Chimneys(f).OrderByDescending(m => m.Height).First();
                return new[]{ (Chunk(main.At), f, "main chimney"), (Chunk(f.Centre + f.Dir * (.5f * f.ShapeRadius)), f, "crack"), (Chunk(f.Centre + new float2(-f.Dir.y, f.Dir.x) * (.35f * f.ShapeRadius)), f, "flank") };
            }).ToArray();
        }

        /// <summary>The chunks of <paramref name="c" />, in chunk coordinates.</summary>
        public static IReadOnlyList<int2> Chunks(DensityChunkClass c){
            return c switch{
                DensityChunkClass.Ocean => Ocean,
                DensityChunkClass.Coast => Coast,
                DensityChunkClass.Lowland => Lowland,
                DensityChunkClass.Massif => Massif,
                DensityChunkClass.TallMassif => TallMassif,
                DensityChunkClass.CoastalCliff => CoastalCliff,
                _ => throw new ArgumentOutOfRangeException(nameof(c))
            };
        }

        public static IEnumerable<(DensityChunkClass Class, int2 Chunk)> AllChunks(){
            return Classes.SelectMany(c => Chunks(c).Select(p => (c, p)));
        }

        /// <summary>Compiles the fixture graph; a missing file is an error.</summary>
        public static GraphCompileResult Compile(){
            if (File.Exists(GraphPath)) return GraphCompiler.Compile(File.ReadAllText(GraphPath), GraphPath);
            GraphCompileResult missing = new();
            missing.Messages.Add(new GraphMessage(GraphMessageSeverity.Error, GraphPath, null, "The fixture graph is missing."));
            return missing;
        }

        /// <summary>
        ///     The class of a chunk from the preliminary surface at its corner columns (lowest, highest), or null when it
        ///     fits none: ocean lies wholly 12 blocks or more under the water; a coast crosses the water level, and is a
        ///     coastal cliff when it also rises <see cref="CliffRise" /> blocks above it; a lowland stays between 2 and 26
        ///     blocks above it; a massif reaches y 190, a tall massif <see cref="TallMassifTop" /> (DEC-227).
        /// </summary>
        public static DensityChunkClass? Classify(float lowest, float highest, int waterLevel){
            if (highest < waterLevel - 12) return DensityChunkClass.Ocean;
            if (lowest < waterLevel - 2 && highest > waterLevel + 2) return highest >= waterLevel + CliffRise ? DensityChunkClass.CoastalCliff : DensityChunkClass.Coast;
            if (lowest >= waterLevel + 2 && highest < waterLevel + 26) return DensityChunkClass.Lowland;
            if (highest >= TallMassifTop) return DensityChunkClass.TallMassif;
            if (highest >= 190f) return DensityChunkClass.Massif;
            return null;
        }

        /// <summary>The height above the water at which a coast chunk counts as a coastal cliff (DEC-227).</summary>
        public const int CliffRise = 40;

        /// <summary>The preliminary surface a tall-massif chunk reaches (DEC-227).</summary>
        public const float TallMassifTop = 270f;

        /// <summary>
        ///     Finds <paramref name="perClass" /> chunks of each class on <paramref name="graph" />: chunks on a grid of
        ///     <paramref name="step" /> chunks out to <paramref name="radius" />, nearest to the origin first, classified
        ///     from the preliminary surface at their 9 × 9 corner columns. For the explicit finder test.
        /// </summary>
        public static Dictionary<DensityChunkClass, List<int2>> Find(CompiledNoiseGraph graph, uint seed, int waterLevel, int perClass, int radius, int step){
            if (!DensityTerrainGraph.TryCreate(graph, out DensityTerrainGraph terrain, out string error)) throw new ArgumentException(error);
            List<int2> candidates = new();
            for (int z = -radius; z <= radius; z += step)
            for (int x = -radius; x <= radius; x += step)
                candidates.Add(new int2(x, z));
            candidates = candidates.OrderBy(c => math.lengthsq(c)).ThenBy(c => c.y).ThenBy(c => c.x).ToList();

            const int corners = DensityLayout.CornerColumns;
            float2[] points = new float2[candidates.Count * corners * corners];
            for (int i = 0; i < candidates.Count; i++)
            for (int k = 0; k < corners * corners; k++)
                points[i * corners * corners + k] = new float2(candidates[i].x * 32 + 4 * (k % corners), candidates[i].y * 32 + 4 * (k / corners));
            float[] values = GraphEvaluator.SampleLattice(graph, seed, points, out _);

            Dictionary<DensityChunkClass, List<int2>> found = Classes.ToDictionary(c => c, _ => new List<int2>());
            for (int i = 0; i < candidates.Count; i++){
                float lowest = float.MaxValue, highest = float.MinValue;
                for (int k = 0; k < corners * corners; k++){
                    float v = values[terrain.PreliminarySurface * points.Length + i * corners * corners + k];
                    lowest = math.min(lowest, v);
                    highest = math.max(highest, v);
                }

                DensityChunkClass? c = Classify(lowest, highest, waterLevel);
                if (c.HasValue && found[c.Value].Count < perClass) found[c.Value].Add(candidates[i]);
            }

            return found;
        }
    }

    /// <summary>
    ///     Voxel ids for tests and benchmarks without the importer: every Voxel asset of the project gets an id from 1
    ///     on, in asset-path order, and is found by its full name ("std:Stone"). Air is 0.
    /// </summary>
    public sealed class FixtureVoxelIds{
        private readonly Dictionary<Voxel, ushort> _ids = new();
        private readonly Dictionary<string, ushort> _byName = new();
        private readonly List<Voxel> _voxels = new(){ null };

        private readonly Dictionary<Voxel, string> _fullNames = new();

        // The name of every height variant id (after all voxel assets), as the registry names them
        private readonly Dictionary<int, string> _layerNames = new();

        public FixtureVoxelIds(){
            // Full names from the data packages (a voxel's package field is only set when its package validates).
            foreach (string path in AssetDatabase.FindAssets("t:VoxelDataPackage").Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p, StringComparer.Ordinal)){
                VoxelDataPackage package = AssetDatabase.LoadAssetAtPath<VoxelDataPackage>(path);
                if (!package || package.voxel == null) continue;
                foreach (Voxel v in package.voxel)
                    if (v)
                        _fullNames.TryAdd(v, package.packagePrefix + ":" + v.name);
            }

            foreach (string path in AssetDatabase.FindAssets("t:Voxel").Select(AssetDatabase.GUIDToAssetPath).Distinct().OrderBy(p => p, StringComparer.Ordinal)){
                Voxel v = AssetDatabase.LoadAssetAtPath<Voxel>(path);
                if (!v || _ids.ContainsKey(v)) continue;
                ushort id = (ushort)_voxels.Count;
                _voxels.Add(v);
                _ids.Add(v, id);
                _byName.TryAdd(FullName(v), id);
            }

            // The height variants of the layered voxels follow, consecutive per voxel, like the registry's
            int assets = _voxels.Count;
            for (int i = 1; i < assets; i++){
                Voxel v = _voxels[i];
                for (int layers = 2; layers <= Math.Min(v.layers, Voxel.MaxLayers); layers++){
                    ushort id = (ushort)_voxels.Count;
                    _voxels.Add(v);
                    string name = FullName(v) + "#" + layers;
                    _layerNames.Add(id, name);
                    _byName.TryAdd(name, id);
                }
            }
        }

        // In-liquid variants, made on first ask after every other id, named as the registry names them
        private readonly Dictionary<ushort, ushort> _wet = new();
        private readonly Dictionary<int, string> _variantNames = new();

        public int Count => _voxels.Count;

        /// <summary>The id of <paramref name="id" />'s voxel standing in its liquid (<see cref="Voxel.inLiquid" />), 0 when it has none.</summary>
        public ushort InLiquidOf(ushort id){
            Voxel v = VoxelOf(id);
            if (!v || !v.inLiquid || _layerNames.ContainsKey(id) || _variantNames.ContainsKey(id)) return 0;
            if (_wet.TryGetValue(id, out ushort wet)) return wet;
            wet = Append(v, Name(id) + "~" + v.inLiquid.name);
            _wet.Add(id, wet);
            return wet;
        }

        // Turned variants, made on first ask like the in-liquid ones
        private readonly Dictionary<(ushort id, byte orientation), ushort> _turned = new();

        /// <summary>The id of <paramref name="id" />'s voxel in <paramref name="orientation" />; the id itself for one its voxel does not have.</summary>
        public ushort VariantOf(ushort id, byte orientation){
            Voxel v = VoxelOf(id);
            if (!v || orientation == 0 || VoxelOrientation.Index(v.facing, v.topBottom, orientation) <= 0) return id;
            if (_turned.TryGetValue((id, orientation), out ushort turned)) return turned;
            turned = Append(v, Name(id) + "@" + orientation);
            _turned.Add((id, orientation), turned);
            return turned;
        }

        /// <summary>The id of <paramref name="id" />'s layered voxel with <paramref name="layers" /> layers, 0 without it.</summary>
        public ushort LayersOf(ushort id, int layers){
            return layers == 1 ? id : (ushort)Math.Max(0, ByName(Name(id) + "#" + layers));
        }

        private ushort Append(Voxel v, string name){
            ushort id = (ushort)_voxels.Count;
            _voxels.Add(v);
            _variantNames.Add(id, name);
            _byName.TryAdd(name, id);
            return id;
        }

        public ushort Id(Voxel v){
            return v && _ids.TryGetValue(v, out ushort id) ? id : (ushort)0;
        }

        /// <summary>The voxel of an id, null for air and unknown ids.</summary>
        public Voxel VoxelOf(int id){
            return id > 0 && id < _voxels.Count ? _voxels[id] : null;
        }

        /// <summary>The id of a full name, −1 when no voxel has it.</summary>
        public int ByName(string name){
            return name != null && _byName.TryGetValue(name, out ushort id) ? id : -1;
        }

        /// <summary>The full name of an id ("air" for 0).</summary>
        public string Name(int id){
            if (id <= 0 || id >= _voxels.Count) return "air";
            if (_variantNames.TryGetValue(id, out string variant)) return variant;
            return _layerNames.TryGetValue(id, out string layer) ? layer : FullName(_voxels[id]);
        }

        private string FullName(Voxel v){
            return _fullNames.TryGetValue(v, out string name) ? name : v.package ? v.package.packagePrefix + ":" + v.name : v.name;
        }
    }
}
