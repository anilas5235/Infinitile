using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Editor.Performance;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The Standard package loads through the same registry calls DataImporter.Awake makes, every voxel gets a
    ///     unique ID, every biome resolves and CreateConfig() yields usable arrays.
    /// </summary>
    [Category(TestTiers.Smoke)]
    [Category(TestAreas.Engine)]
    public class DataImporterTests{
        private GameObject _host;
        private DataImporter _importer;
        private bool _registriesLive;
        private VoxelDataPackage[] _packages;

        [SetUp]
        public void SetUp(){
            _host = new GameObject("DataImporterTests");
            _host.SetActive(false); // Awake must not run: the test drives the registries itself
            _importer = _host.AddComponent<DataImporter>();
            _packages = Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages");
            Assert.IsNotEmpty(_packages, "no VoxelDataPackage in Resources/VoxelDataPackages");
        }

        [TearDown]
        public void TearDown(){
            if (_registriesLive) DisposeRegistries();
            Object.DestroyImmediate(_host);
        }

        private void DisposeRegistries(){
            _registriesLive = false;
            _importer.VoxelRegistry.Dispose();
            _importer.BiomeRegistry.Dispose();
        }

        /// <summary>Mirrors DataImporter.Awake without the scene dependencies (world, materials).</summary>
        private void LoadPackages(){
            Texture2D texError = Resources.Load<Texture2D>("Artwork/TexError");
            Texture2D texErrorT = Resources.Load<Texture2D>("Artwork/TexErrorT");
            Assert.IsNotNull(texError);
            Assert.IsNotNull(texErrorT);

            _importer.VoxelRegistry.Initialize(texError, texErrorT, texErrorT);
            foreach (VoxelDataPackage package in _packages)
            foreach (Voxel voxel in package.voxel.Where(v => v))
                _importer.VoxelRegistry.Register(package.packagePrefix, voxel);

            _importer.BiomeRegistry.Initialize();
            foreach (VoxelDataPackage package in _packages)
            foreach (Biome biome in package.biomes.Where(b => b))
                _importer.BiomeRegistry.Register(package.packagePrefix, biome);

            _importer.VoxelRegistry.FinalizeRegistry();
            _importer.BiomeRegistry.FinalizeRegistry(_importer.VoxelRegistry);
            _registriesLive = true;
        }

        /// <summary>
        ///     The dark, the red and the grey soil are the dirt and the grass in other colours: only their pictures differ, so
        ///     plants, digging, light, tint and the inventory treat them alike.
        /// </summary>
        [TestCase("DirtDark", "Dirt", "all")]
        [TestCase("DirtRed", "Dirt", "all")]
        [TestCase("DirtGrey", "Dirt", "all")]
        [TestCase("DirtCoarseDark", "DirtCoarse", "all")]
        [TestCase("DirtCoarseRed", "DirtCoarse", "all")]
        [TestCase("DirtCoarseGrey", "DirtCoarse", "all")]
        [TestCase("GrassDirtDark", "Grass", "bottom side")]
        [TestCase("GrassDirtRed", "Grass", "bottom side")]
        [TestCase("GrassDirtGrey", "Grass", "bottom side")]
        [TestCase("LitterLeavesDirtRed", "LitterLeaves", "bottom side")]
        [TestCase("MossDirtRed", "Moss", "bottom side")]
        public void Soils_DifferFromTheDirtOnlyInTheirPictures(string soil, string like, string pictures){
            Voxel Shipped(string name) => _packages.SelectMany(package => package.voxel).Single(v => v && v.name == name);
            SerializedObject a = new(Shipped(soil)), b = new(Shipped(like));
            List<string> differ = new();
            SerializedProperty p = a.GetIterator();
            for (bool enter = true; p.Next(enter); enter = false)
                if (!SerializedProperty.DataEquals(p, b.FindProperty(p.propertyPath)))
                    differ.Add(p.propertyPath);
            CollectionAssert.AreEquivalent((pictures + " m_Name").Split(' '), differ);
            foreach (string picture in pictures.Split(' '))
                Assert.IsNotNull(a.FindProperty(picture).objectReferenceValue, picture);
        }

        /// <summary>However the packages are found, the ids are the same: the game's own first, then by prefix (AD-468).</summary>
        [Test]
        public void PackagesInAnyOrder_GiveTheSameIds(){
            List<Object> made = new();
            VoxelDataPackage Package(string prefix, string asset){
                VoxelDataPackage package = ScriptableObject.CreateInstance<VoxelDataPackage>();
                package.name = asset;
                package.packagePrefix = prefix;
                package.voxel = new List<Voxel>();
                package.biomes = new List<Biome>();
                package.plants = new List<VoxelPlant>();
                made.Add(package);
                foreach (string name in new[]{ "Zinc", "Amber" }){
                    Voxel voxel = Object.Instantiate(_packages[0].voxel.First(v => v && v.name == "Stone"));
                    voxel.name = name;
                    voxel.package = package;
                    package.voxel.Add(voxel);
                    made.Add(voxel);
                }

                Biome biome = Object.Instantiate(_packages[0].biomes.First(b => b));
                biome.name = "Moor";
                package.biomes.Add(biome);
                made.Add(biome);
                return package;
            }

            (string[] voxels, string[] biomes, int bases) Load(IEnumerable<VoxelDataPackage> found){
                GameObject host = new("Packages");
                host.SetActive(false);
                DataImporter importer = host.AddComponent<DataImporter>();
                try{
                    importer.Load(found);
                    List<string> biomes = new();
                    for (ushort id = 0; importer.BiomeRegistry.TryGetName(id, out FixedString32Bytes name); id++) biomes.Add(name.ToString());
                    importer.VoxelRegistry.FinalizeRegistry(); // the turned and in-liquid forms too
                    return (importer.VoxelRegistry.GetAllEntries().OrderBy(e => e.Key).Select(e => $"{e.Key} {e.Value}").ToArray(), biomes.ToArray(), importer.VoxelRegistry.BaseCount);
                }
                finally{
                    importer.VoxelRegistry.Dispose();
                    importer.BiomeRegistry.Dispose();
                    Object.DestroyImmediate(host);
                }
            }

            try{
                (string[] voxels, string[] biomes, int bases) alone = Load(_packages);
                VoxelDataPackage[] all = _packages.Concat(new[]{ Package("abc", "Last"), Package("Zoo", "First"), Package("stone", "Middle") }).ToArray();
                (string[] voxels, string[] biomes, int bases) one = Load(all), two = Load(Enumerable.Reverse(all)), three = Load(all.Skip(2).Concat(all.Take(2)));
                CollectionAssert.AreEqual(one.voxels, two.voxels);
                CollectionAssert.AreEqual(one.voxels, three.voxels);
                CollectionAssert.AreEqual(one.biomes, two.biomes);
                CollectionAssert.AreEqual(one.biomes, three.biomes);
                CollectionAssert.AreEqual(alone.voxels.Take(alone.bases), one.voxels.Take(alone.bases), "the game's own keep their ids");
                CollectionAssert.AreEqual(alone.biomes, one.biomes.Take(alone.biomes.Length));
                CollectionAssert.AreEqual(new[]{ "Zoo:Zinc", "Zoo:Amber", "abc:Zinc", "abc:Amber", "stone:Zinc", "stone:Amber" },
                    one.voxels.Take(one.bases).Skip(alone.bases).Select(line => line.Split(' ')[1]), "by prefix, and inside a package as its list has them");

                // Two with one prefix: said, and the same one stays in both orders
                VoxelDataPackage other = Package("abc", "Another");
                foreach (VoxelDataPackage[] found in new[]{ new[]{ all[^3], other }, new[]{ other, all[^3] } }){
                    LogAssert.Expect(LogType.Error, new Regex("'Another' and 'Last' have the same prefix 'abc'"));
                    Assert.AreSame(other, VoxelPackages.InOrder(found).Single().package);
                }
            }
            finally{
                foreach (Object o in made) Object.DestroyImmediate(o);
            }
        }

        [Test]
        public void StandardPackage_RegistersEveryVoxelWithUniqueIds(){
            LoadPackages();
            List<KeyValuePair<ushort, FixedString32Bytes>> entries = _importer.VoxelRegistry.GetAllEntries();
            CollectionAssert.AllItemsAreUnique(entries.Select(e => e.Key).ToList(), "IDs");
            CollectionAssert.AllItemsAreUnique(entries.Select(e => e.Value.ToString()).ToList(), "names");
            Assert.AreEqual(0, _importer.VoxelRegistry.GetIdOrThrow("std:air"));

            int voxelCount = 0;
            foreach (VoxelDataPackage package in _packages)
            foreach (Voxel voxel in package.voxel.Where(v => v)){
                voxelCount++;
                Assert.IsTrue(_importer.VoxelRegistry.TryGetId(voxel.GetFullName(), out ushort id),
                    $"{voxel.GetFullName()} not registered");
                Assert.IsTrue(_importer.VoxelRegistry.TryGet(id, out Voxel so));
                Assert.AreSame(voxel, so);
                Assert.IsTrue(_importer.VoxelRegistry.VoxelMap.ContainsKey(voxel.GetFullName()));
            }

            Assert.AreEqual(voxelCount + 1, _importer.VoxelRegistry.BaseCount, "air + every package voxel");
            Assert.AreEqual(_importer.VoxelRegistry.BaseCount, _importer.VoxelRegistry.VoxelMap.Count, "base voxels");
            Assert.AreEqual(entries.Count + VoxelRegistry.UnknownIds, _importer.VoxelRegistry.GetVoxelGenData().VoxelRenderDefs.Length,
                "base voxels, their turned variants and the ids kept free for saved worlds");
        }

        [Test]
        public void StandardPackage_EveryBiomeResolvesItsBlocks(){
            LoadPackages();
            int biomeCount = 0;
            foreach (VoxelDataPackage package in _packages)
            foreach (Biome biome in package.biomes.Where(b => b)){
                biomeCount++;
                Assert.IsNotNull(biome.TopBlock, $"{biome.name}: TopBlock");
                Assert.IsNotNull(biome.UnderBlock, $"{biome.name}: UnderBlock");
                Assert.IsNotNull(biome.StoneBlock, $"{biome.name}: StoneBlock");
                Assert.IsTrue(_importer.VoxelRegistry.TryGetId(biome.TopBlock.GetFullName(), out ushort top));
                Assert.IsTrue(_importer.VoxelRegistry.TryGetId(biome.UnderBlock.GetFullName(), out ushort under));
                Assert.IsTrue(_importer.VoxelRegistry.TryGetId(biome.StoneBlock.GetFullName(), out ushort stone));

                string fullName = package.packagePrefix + ":" + biome.name;
                ushort biomeId = _importer.BiomeRegistry.GetIdOrThrow(fullName);
                Biome.BiomeDef def = _importer.BiomeRegistry.BiomeArray[biomeId];
                Assert.AreEqual(top, def.topBlock, $"{fullName}: top");
                Assert.AreEqual(under, def.underBlock, $"{fullName}: under");
                Assert.AreEqual(stone, def.stoneBlock, $"{fullName}: stone");

                // Under water the biome's underwater block replaces the top block; an empty field uses the under block.
                Voxel wet = biome.UnderwaterTopBlock ? biome.UnderwaterTopBlock : biome.UnderBlock;
                Assert.IsTrue(_importer.VoxelRegistry.TryGetId(wet.GetFullName(), out ushort wetId), $"{fullName}: underwater");
                Assert.AreEqual(wetId, def.underwaterTopBlock, $"{fullName}: underwater");
                Assert.AreNotEqual("std:Grass", wet.GetFullName(), $"{fullName}: no grass under water");
                if (fullName == "std:Ocean") Assert.AreEqual("std:Sand", wet.GetFullName(), "Ocean floors stay sand");
            }

            Assert.Greater(biomeCount, 0);
            Assert.AreEqual(biomeCount, _importer.BiomeRegistry.BiomeArray.Length);
        }

        [Test]
        public void CreateConfig_ArraysAreCreated(){
            LoadPackages();
            GeneratorConfig config = _importer.CreateConfig();
            Assert.IsTrue(config.Voxels.IsCreated);
            Assert.IsTrue(config.Voxels.ContainsKey("std:air"));
            Assert.IsTrue(config.Voxels.ContainsKey("std:Water"), "FillTerrain needs std:Water");
            Assert.IsTrue(config.Voxels.ContainsKey("std:Ice"), "FillTerrain needs std:Ice");
        }

        [Test]
        public void CreateConfig_DisposingConfigAndRegistries_DoesNotThrow(){
            // GeneratorConfig.Dispose frees only the world-gen config; the voxel map belongs to the registry,
            // which disposes it in OnDestroy. Ownership must be clear: disposing both in runtime order must not throw.
            LoadPackages();
            WorldGenSettings worldGen = ScriptableObject.CreateInstance<WorldGenSettings>();
            GeneratorConfig config;
            try{
                config = _importer.CreateConfig();
                config.WorldGen = worldGen.ToConfig(TestFixtures.Seed, _importer.VoxelRegistry);
            }
            finally{
                Object.DestroyImmediate(worldGen);
            }

            Exception configError = null;
            Exception registryError = null;
            try{
                config.Dispose();
            }
            catch (Exception e){
                configError = e;
            }

            try{
                DisposeRegistries();
            }
            catch (Exception e){
                registryError = e;
            }

            Assert.IsNull(configError, $"GeneratorConfig.Dispose threw: {configError}");
            Assert.IsNull(registryError, $"registry Dispose threw after config.Dispose: {registryError}");
        }

        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private WorldGenConfig ShippedConfig(out WorldGenSettings settings){
            settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            return settings.ToConfig(TestFixtures.Seed, _importer.VoxelRegistry);
        }

        [Test]
        public void ShippedWorldGenSettings_FloraTablesResolveThroughTheRegistry(){
            // Trees, bushes, boulders and logs grow from template sets, so the reach and spacing come from the sets, and
            // every other rule names a voxel with a registry id or leaves its share of the roll empty.
            LoadPackages();
            WorldGenConfig cfg = ShippedConfig(out WorldGenSettings settings);
            try{
                Assert.IsTrue(cfg.HasFlora);
                Assert.AreEqual(3, settings.TreeSpacingRadius);
                Assert.IsTrue(cfg.Templates.HasSets);
                Assert.GreaterOrEqual(cfg.Templates.Sets.Length, 11, "one set per tree, bush, boulder and log kind");
                int reach = 0, spacing = 0;
                for (int s = 0; s < cfg.Templates.Sets.Length; s++){
                    reach = math.max(reach, cfg.Templates.Sets[s].Reach);
                    spacing = math.max(spacing, cfg.Templates.Sets[s].Spacing);
                }

                Assert.AreEqual(reach, cfg.FloraReach, "the widest set");
                Assert.AreEqual(spacing, cfg.FloraSpacingMax, "the largest set spacing");
                Assert.AreEqual(reach + spacing, cfg.FloraPadding, "reach + largest spacing");
                Assert.LessOrEqual(cfg.FloraPadding, Engine.Scripts.WorldGen.Density.DensityLayout.FloraRing, "the padding fits the density ring");
                int templated = 0, empty = 0;
                for (int i = 0; i < cfg.FloraRules.Length; i++){
                    FloraRuleDef d = cfg.FloraRules[i];
                    if (d.TemplateSet >= 0){
                        templated++;
                        Assert.AreEqual(1, d.MultiBlock, $"rule {i}: a template rule is multi-block");
                    }
                    else if (d.MinHeightAboveWater == int.MaxValue){
                        empty++;
                        Assert.AreEqual((0, 0), ((int)d.Voxel, (int)d.MultiBlock), $"rule {i}: nothing grows for an empty rule");
                    }
                    else Assert.AreNotEqual(0, d.Voxel, $"rule {i}: voxel id");
                }

                Assert.Greater(templated, 0, "template rules");
                Assert.AreEqual(4, empty, "the shares behind the mushrooms of Forest, BirchForest, AutumnForest and Taiga (DEC-1280)");
                for (int i = 0; i < cfg.Templates.PaletteIds.Length; i++)
                    Assert.AreNotEqual(0, cfg.Templates.PaletteIds[i], $"template palette entry {i}: registry id");

                Assert.AreEqual(FloraVoxelClass.Foliage, cfg.VoxelClassOf(Id("std:GrassF")));
                Assert.AreEqual(FloraVoxelClass.Leaves, cfg.VoxelClassOf(Id("std:Leaves")));
                Assert.AreEqual(FloraVoxelClass.Solid, cfg.VoxelClassOf(Id("std:LogOak")));
                Assert.AreEqual(FloraVoxelClass.Solid, cfg.VoxelClassOf(Id("std:Cactus")));
                Assert.AreEqual(FloraVoxelClass.Leaves, cfg.VoxelClassOf(Id("std:LeavesSpruce")));
                Assert.AreEqual(FloraVoxelClass.Solid, cfg.VoxelClassOf(Id("std:LogSpruce")));
                Assert.AreEqual(FloraVoxelClass.Foliage, cfg.VoxelClassOf(Id("std:DeadBush")));
                // Trunks, leaves and plants of the Jungle, Savanna and Swamp trees.
                Assert.AreEqual(FloraVoxelClass.Solid, cfg.VoxelClassOf(Id("std:LogJungle")));
                Assert.AreEqual(FloraVoxelClass.Solid, cfg.VoxelClassOf(Id("std:LogAcacia")));
                Assert.AreEqual(FloraVoxelClass.Leaves, cfg.VoxelClassOf(Id("std:LeavesJungle")));
                Assert.AreEqual(FloraVoxelClass.Leaves, cfg.VoxelClassOf(Id("std:LeavesAcacia")));
                Assert.AreEqual(FloraVoxelClass.Leaves, cfg.VoxelClassOf(Id("std:LeavesSwamp")));
                Assert.AreEqual(FloraVoxelClass.Leaves, cfg.VoxelClassOf(Id("std:LeavesBirch")));
                Assert.AreEqual(FloraVoxelClass.Foliage, cfg.VoxelClassOf(Id("std:Reeds")));
                Assert.AreEqual(FloraVoxelClass.Foliage, cfg.VoxelClassOf(Id("std:Fern")));
                Assert.AreEqual(FloraVoxelClass.Foliage, cfg.VoxelClassOf(Id("std:GrassFTall")));
                // The Swamp's own bush leaves and grass plant.
                Assert.AreEqual(FloraVoxelClass.Leaves, cfg.VoxelClassOf(Id("std:LeavesBushSwamp")));
                Assert.AreEqual(FloraVoxelClass.Foliage, cfg.VoxelClassOf(Id("std:GrassFSwamp")));
                Assert.AreEqual(FloraVoxelClass.Solid, cfg.VoxelClassOf(Id("std:StoneGrey")), "boulders never replace terrain");
                Assert.AreEqual(FloraVoxelClass.Solid, cfg.VoxelClassOf(Id("std:Water")), "leaves and plants never replace water (only solid flora voxels do)");
            }
            finally{
                cfg.Dispose();
            }
        }

        private ushort Id(string fullName){
            Assert.IsTrue(_importer.VoxelRegistry.TryGetId(fullName, out ushort id), fullName);
            return id;
        }

        /// <summary>The name of the template set a rule places, empty without one.</summary>
        private static string SetOf(FloraRule rule) => rule.TemplateSet ? PerfWorld.SetName(rule.TemplateSet) : "";

        /// <summary>The sets that are no trees, bushes or logs: stones, cacti, reefs and ice.</summary>
        private static readonly HashSet<string> NoTrees = new(){ "Boulder", "BoulderMossy", "Erratic", "SeaBoulder", "Cactus", "CoralReef", "Iceberg", "IcebergDeep" };

        private static bool IsTree(FloraRule rule) => rule.TemplateSet && !NoTrees.Contains(SetOf(rule));

        [Test]
        public void ShippedWorldGenSettings_TreesStopAtTheTreeLineAndNeedSoil(){
            // Every tree, bush and fallen log rule of the shipped biomes ends at the tree line and needs soil;
            // boulders, cacti and single-block plants carry neither flag. The Desert's shores differ (DEC-1069…1071): palms stand on sand, and most plants there only on the damp soil.
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            int trees = 0, others = 0, palms = 0, dampPlants = 0;
            foreach (Biome biome in settings.Biomes.Biomes)
            foreach (FloraRule rule in biome.FloraRules){
                bool tree = IsTree(rule);
                string species = SetOf(rule);
                if (biome.name == "Desert" && rule.RequiresBankGround){
                    Assert.IsFalse(rule.StopsAtTreeLine, "Desert shores: StopsAtTreeLine");
                    Assert.IsFalse(tree && rule.RequiresSoil, "Desert shores: the palms stand on sand");
                    if (tree) palms++;
                    else if (rule.RequiresSoil) dampPlants++;
                    continue;
                }

                Assert.AreEqual(tree, rule.StopsAtTreeLine, $"{biome.name}: {species} StopsAtTreeLine");
                Assert.AreEqual(tree, rule.RequiresSoil, $"{biome.name}: {species} RequiresSoil");
                if (tree) trees++;
                else others++;
            }

            Assert.AreEqual(82, trees, "tree rules of the shipped biomes (the Cherry Grove grows cherries, in its foot belt and on its banks too, DEC-722; the cloud forest grows cloud trees, jungle-leaved bushes and fallen jungle logs, and cloud trees in its foot belt, DEC-725; the Birch Forest copies the Forest's 14, the Autumn Forest the 14 plus a larch and two belt rules with autumn leaves, AD-184, DEC-724; the fallen logs of the Forest and the Plains have an oak and a birch rule each; the Forest also grows autumn oaks, golden birches and spruces, the Taiga larches, the Mountain spruces, pines and krummholz; the foot belt adds 13 tree rules: Mountain spruce and larch, Taiga spruce and larch, Forest oak, birch, spruce and larch, Plains oak, birch and bush, Savanna acacia, Jungle tree, AD-181; the banks of the Plains and the Forest add a willow and a birch rule each, DEC-714)");
            Assert.Greater(others, 20);
            Assert.AreEqual(1, palms, "the Desert's palm groups");
            Assert.AreEqual(6, dampPlants, "plants on the damp soil of the Desert's shores");
        }

        [Test]
        public void ShippedWorldGenSettings_TaigaTreesAreSpruces(){
            // The only standing tree of the Taiga is the Spruce (no Birch, whose lime crowns stood out there), some of
            // them with larch crowns through a leaf swap; its other template sets are the fallen log, the mossy boulder
            // and the erratic (the big boulder shapes with a granite swap, DEC-719).
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            Biome taiga = settings.Biomes.Biomes.Find(b => b.name == "Taiga");
            Assert.IsNotNull(taiga, "Taiga");
            List<string> sets = taiga.FloraRules.Where(r => r.TemplateSet).Select(SetOf).Distinct().ToList();
            CollectionAssert.AreEquivalent(new[]{ "Spruce", "FallenLog", "BoulderMossy", "Erratic" }, sets);
        }

        [Test]
        public void ShippedWorldGenSettings_CherryGroveGrowsCherriesOnPetalPatches(){
            // DEC-722: the Cherry Grove's trees are cherries only (no oak, birch or bush of the Plains), on open ground, in
            // its foot belt and on its banks; the Cherry set grows nowhere else. Its floor has pink petals in patches (a
            // density noise with a minimum), and no other biome has petals.
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            Biome grove = settings.Biomes.Biomes.Find(b => b && b.name == "CherryGrove");
            Assert.IsNotNull(grove, "CherryGrove");
            FloraRule[] trees = grove.FloraRules.Where(r => r.StopsAtTreeLine).ToArray();
            Assert.AreEqual(3, trees.Length, "cherries on open ground, in the foot belt and on the banks");
            foreach (FloraRule r in trees)
                Assert.AreEqual("Cherry.set", r.TemplateSet ? r.TemplateSet.name : "", "the Cherry Grove's trees are cherries");
            Assert.AreEqual(1, trees.Count(r => r.OnlyInFootBelt), "one belt cherry");
            Assert.AreEqual(1, trees.Count(r => r.RequiresBankGround), "one bank cherry");

            FloraRule petals = grove.FloraRules.SingleOrDefault(r => r.SpeciesVoxel && r.SpeciesVoxel.name == "PinkPetals");
            Assert.IsNotNull(petals, "the Cherry Grove has a petal rule");
            Assert.Greater(petals.DensityInfluence, 0f, "petals follow a density noise");
            Assert.GreaterOrEqual(petals.DensityMin, 1f, "petals lie in patches, not everywhere (their share: BiomeChildrenTests)");
            foreach (Biome biome in settings.Biomes.Biomes.Where(b => b && b != grove))
            foreach (FloraRule r in biome.FloraRules){
                Assert.IsFalse(r.TemplateSet && r.TemplateSet.name == "Cherry.set", $"{biome.name} grows no cherries");
                Assert.IsFalse(r.SpeciesVoxel && r.SpeciesVoxel.name == "PinkPetals", $"{biome.name} has no petals");
            }
        }

        [Test]
        public void ShippedWorldGenSettings_FallenLogsAreOfTheBiomesTrees(){
            // A biome's fallen logs are made of the trunk of a tree that stands in the same biome: Spruce logs in the
            // Taiga, Jungle logs in the Jungle, Oak logs in the Swamp (Willow), Oak and Birch logs in Forest and
            // Plains. A bush is no tree here.
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            Dictionary<string, string[]> expected = new(){
                ["Forest"] = new[]{ "LogBirch", "LogOak" }, ["BirchForest"] = new[]{ "LogBirch", "LogOak" }, ["AutumnForest"] = new[]{ "LogBirch", "LogOak" }, ["Plains"] = new[]{ "LogBirch", "LogOak" },
                ["Taiga"] = new[]{ "LogSpruce" }, ["Jungle"] = new[]{ "LogJungle" }, ["CloudForest"] = new[]{ "LogJungle" }, ["Swamp"] = new[]{ "LogOak" }
            };
            int withLogs = 0;
            foreach (Biome biome in settings.Biomes.Biomes){
                HashSet<string> standing = new(), lying = new();
                foreach (FloraRule rule in biome.FloraRules){
                    if (!IsTree(rule) || SetOf(rule) == "Bush") continue;
                    (SetOf(rule) == "FallenLog" ? lying : standing).UnionWith(Logs(rule));
                }

                foreach (string log in lying)
                    Assert.IsTrue(standing.Contains(log),
                        $"{biome.name}: fallen {log}, but its trees have {string.Join(", ", standing.OrderBy(s => s))}");
                if (lying.Count == 0){
                    Assert.IsFalse(expected.ContainsKey(biome.name), $"{biome.name}: no fallen log");
                    continue;
                }

                withLogs++;
                Assert.IsTrue(expected.TryGetValue(biome.name, out string[] logs), $"{biome.name}: unexpected fallen logs");
                CollectionAssert.AreEqual(logs, lying.OrderBy(s => s).ToArray(), biome.name);
            }

            Assert.AreEqual(expected.Count, withLogs, "biomes with fallen logs");
        }

        /// <summary>The names of the log voxels in the templates of the rule's set, after the rule's swaps.</summary>
        private static IEnumerable<string> Logs(FloraRule rule){
            HashSet<string> logs = new();
            foreach (PlantTemplate t in Templates(rule.TemplateSet, out _))
            foreach (string entry in t.Palette){
                PlantTemplatePalette.TrySplit(entry, out string voxel, out string _);
                foreach (TemplateSwap swap in rule.TemplateSwaps ?? Array.Empty<TemplateSwap>())
                    if (PlantTemplatePalette.FullName(swap.From) == voxel){
                        voxel = PlantTemplatePalette.FullName(swap.To);
                        break;
                    }

                string name = voxel[(voxel.IndexOf(':') + 1)..];
                if (name.StartsWith("Log")) logs.Add(name);
            }

            return logs;
        }

        private static List<PlantTemplate> Templates(TextAsset file, out PlantTemplateSet set){
            List<PlantTemplate> templates = new();
            List<string> errors = new();
            set = PlantTemplateLibrary.Set(file, templates, errors);
            Assert.IsNotNull(set, $"{file.name}: " + string.Join("\n", errors));
            return templates;
        }

        [Test]
        public void ShippedWorldGenSettings_BouldersSitInTheGround(){
            // No boulder of the shipped biomes lies on the ground with its lowest layer, and none is sunk out of sight.
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            Dictionary<string, TextAsset> boulders = new();
            foreach (Biome biome in settings.Biomes.Biomes)
            foreach (FloraRule rule in biome.FloraRules)
                if (SetOf(rule) is "Erratic" || SetOf(rule).Contains("Boulder")) boulders[SetOf(rule)] = rule.TemplateSet;
            CollectionAssert.AreEquivalent(new[]{ "Boulder", "BoulderMossy", "Erratic", "SeaBoulder" }, boulders.Keys);
            foreach ((string name, TextAsset file) in boulders)
            foreach (PlantTemplate t in Templates(file, out PlantTemplateSet set)){
                Assert.GreaterOrEqual(t.Ground + set.SinkMin, 1, $"{name} {t.Name}: at least one layer in the ground");
                Assert.Less(t.Ground + set.SinkMax, t.SizeY, $"{name} {t.Name}: at least one layer above the ground");
            }
        }
    }
}
