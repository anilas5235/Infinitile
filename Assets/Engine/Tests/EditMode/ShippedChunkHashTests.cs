using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The shipped world pinned: the voxels of two fixture chunks per class, generated with the shipped settings
    ///     (graph, surface rules, caves, aquifers, rock skin, strata, ponds, logs and flora), and the shipped feature
    ///     rows' features with their centre in a 16 × 16 km square (the chunks' own lists are mostly empty). A
    ///     change that must not touch the shipped world keeps both hashes; one that does re-records them on purpose,
    ///     and raises <see cref="Engine.Scripts.WorldGen.WorldGenerators.DensityVersion" /> when the code or a voxel asset did it: saved worlds then know.
    /// </summary>
    [Category(TestAreas.ChunkHash)]
    public class ShippedChunkHashTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        /// <summary>
        ///     FNV-1a over every voxel of the chunks, in class order. Re-recorded when new voxel assets moved the later
        ///     fixture voxel ids (Sinter, then MatYellow, MatOrange and SpringFloor, then the spring slabs and stairs, then LogBleached, then LogPalm and LeavesPalm, then the karst Dripstone, Flowstone and four PointedDripstone pieces, then the mossy and ice cave voxels: MossCarpet, RootedDirt, HangingRoots, GlowWormThreads and the four Icicle and four PointedBasalt pieces, then MossBlock); the
        ///     world itself kept every voxel: with the new voxels' ids mapped out the hash was the old pin
        ///     (0x44725A31EF9644C7 before Sinter, 0x7C4D4A73E951524A with it, 0xB455191C462F14AE before the slabs and
        ///     stairs, 0xDA93432C8771611A before LogBleached, 0x266AE0152F96A5FE before the palm voxels, 0x596B21D27FED91E1 before the karst
        ///     voxels, 0xAEAF8C88B3B8B4B9 before the mossy and ice voxels), and likewise for the grove and volcano pins.
        ///     Then re-recorded with the cave systems, depth tiers, mouths and deep carver (DEC-909…923; old pin 0xF6D641FAD381B20B,
        ///     grove 0x633DEEBD077D5DCC, volcano 0x8E22645BEFE9CD39), then with a cave form per cave biome (DEC-928, AD-263;
        ///     old pin 0xA7C054266A40A9FD, grove 0x64061CF949F63EA5, volcano 0x2559817F0E7A7442), then for the MossBlock voxel's id
        ///     (with its id mapped out the hash was the old pin 0xC1980C9EACF33AFA, grove 0x451DD53067A2531D, volcano
        ///     0x10F290368354E10D), then for the ids of the volcanic cave voxels (with their four ids mapped out the hashes were
        ///     the old pins 0x2E4423B9E3942674, grove 0x74D602041963FD84, volcano 0x9CD5B1C745C7895E), then with the cave dressing:
        ///     the floor, ceiling and wall rows, the rock swaps, the mossy pools, the frozen ice pools and the rimstone terraces
        ///     (§10.19 "As built (C3)"; with the dressing off the hashes are the old pins 0x3E59F8C67335FD3F, grove
        ///     0xEF3FB5F676BB9E17, volcano 0x9023B816700294F4), then for the TubeWorm voxel's id (with its id mapped out the hashes
        ///     were the old pins 0xBDB613F87FB61D22, grove 0x507CB05D43C48145, volcano 0x5F8836572D74DD88), then for the
        ///     ScoriaDark voxel's id (with its id mapped out the hashes were the old pins 0xBCAE2DF75794DB06, grove
        ///     0xDA56E009CA3692B3, volcano 0x902E82808E0855E1, vents 0x5E95F63793CC9A2C), then with the cave decor, the magma and
        ///     glowing basalt beside lava and near vents, the Scoria lenses (§10.19 "As built (C4a)") and the ids of turned,
        ///     layered and in-liquid voxels as the game has them (old pins 0x62B9998F3DF33CC6, grove 0xD58F6C85E0CB1989, volcano
        ///     0x827698EDE794E23F, vents 0x0EE82C9A5171B01C; with the same settings, no rows near lava and the decor off, all
        ///     four hashes are those of the code before it), then for the ids of GypsumCrystal and GypsumCrystalCluster (with
        ///     both ids mapped out the hashes were the old pins 0x289DDCDBF0216DF0, grove 0x1F64F388C5D3F9F1, volcano
        ///     0xA09B3673D1FC0BC5, vents 0x371DCF493BB78B4C), then for the ids of the four geode crystal clusters (with their ids
        ///     mapped out the hashes were the old pins 0x466CB5611C86BC87, grove 0xA11A28F23DDEA8A4, volcano
        ///     0x492BDFD2C379394F, vents 0x4E1E153A42EB9007), then for the geodes that no longer end in a wall of crystal at a chunk's
        ///     border (only voxels in the border columns that held crystal, and the clusters beside them, moved; old pins 0xD3909B3AD2F70BAF, vents
        ///     0x4EE7D3F3C7133D63, sea caves 0x1D877070F92C4231, all others kept theirs), then for the ids of the eleven limestone ores (with their ids
        ///     mapped out every voxel pin of this fixture was the old one: 0x26347D71CD5585C5, grove 0x9A01403E2EEBB8BC, volcano
        ///     0x3D1577EADA79E714, vents 0x52843A43BB173869, highlights 0x86B5D1E9D10191C0, crystal caves 0xFCEAFE6804228624,
        ///     cave rivers 0x97D4A20D1CAA1820, sea caves 0xF78AD7DCE03B477F, lava tubes 0x8138A2CCB322B309),
        ///     then for the ids of ReedsTall and ReedsTallTop (with both ids mapped out every hash was the old pin:
        ///     0x33DB1C1F750189FE, grove 0x73A9998916AB1DCE, volcano 0x6F1A5FB249460ED0, vents 0x3617BC92EF26D06D,
        ///     highlights 0x43E5D79512EC003F, crystals 0x096EFCC24C09D15C, cave rivers 0xC7B08C53BC644576, sea caves
        ///     0xE8E05F2139FFFDDC, tubes 0x098CC2F72F9D1D70), then for the hanging roots in three pieces
        ///     (DEC-1107; with the base and the tip read as the one root of before and both ids mapped out every voxel pin was the old
        ///     one: 0x510404D872EA839A, grove 0xDB4208C2618CDBC8, volcano 0x8B12C2A38DFDBAA0, vents 0x2CCBE6E7A0A1CD09,
        ///     highlights 0x9EF6B5B73CE2ADC7, crystals 0x4B664C747641CEC8, cave rivers 0x585AE7AEE55B6F8A,
        ///     sea caves 0x5F5183D2612A890A, tubes 0x31C783653475B0D6), then for the ores in limestone and in its pale lenses
        ///     and dress, which take their limestone version (DEC-1051; with empty CaveConfig.LimeRock and LimeOre every voxel pin was the
        ///     old one: 0x3189C0F8D64A1E3C, grove 0x1B335FD4E96D7134, vents 0x454EE5619A6A1E25, highlights 0x492BA9E6993AC571,
        ///     crystals 0x8D99A01749ED5408, cave rivers 0xF6C766E8DC849AAD, sea caves 0x37FE4FE673960252; the volcanoes and the lava tubes kept theirs), then for the
        ///     tall reeds (DEC-1064…1067): the flora rules now ask for their ids, which moves later ones, and by name only reeds changed, in
        ///     the chunks (0, 0), (-8, 16) and the highlight (81, 77). With the biomes and surface rules of before every voxel pin was the
        ///     old one: 0xC2BE68228A930FED, grove 0x33C118852A490630, volcano 0x68FC3C461A0353DE, vents 0x159E9ACE6E479765,
        ///     highlights 0x3FB9A4CA7FFAE4F1, crystals 0x4B1E592DA3D23700, cave rivers 0xEEC5DB8C798F521C,
        ///     sea caves 0x76A68E930E2524FC, tubes 0xD71BD40E8E0C2FEC. No chunk here lies on a desert shore; DensityBankTests holds those.
        ///     Then for the wavy border of the deep slate (DEC-1169), which every chunk crosses: block by block against the rolled
        ///     border before it, over the chunks of all the voxel pins here, only the layers y 65 to 71 differ (95,881 blocks, 1.4 for a column). The
        ///     old pins: 0x96DB14F8EB6FF71A, grove 0xB6549BF3583C5370, volcano 0xC9E0441542841ACB, vents 0x69D2BCFF776ACA59,
        ///     highlights 0x66F5BBB79DF984A0, crystals 0x07D138512B8BF7E2, cave rivers 0x2D4C7E213327F9D2,
        ///     sea caves 0xB8BFCE3915E02E5A, tubes 0x3E52D45664FE3C83.
        ///     Then for the swamp's own climate at the river ends, the sea ice by the sea's limit and the peat, ground ice and ice caves that
        ///     stay inside the hill (DEC-1189…1191): with the biomes, rules and settings of before and an <see cref="Engine.Scripts.WorldGen.Caves.CaveBiomes.IceSlopeReach" /> of 0
        ///     every pin held. The old pins: 0x8CDF8669386120E5, volcano 0x6158AF2023433E99, highlights 0xF09084F0653CDE58,
        ///     crystals 0x96ED6EFB1EC68A9E, tubes 0x623FABA8C351180C; the others kept theirs.
        ///     Then for the holes in the crowns, which spare the leaves something rests on (DEC-1222), and the sand at the water, whose width
        ///     follows the size of the water (DEC-1223, DEC-1224); only the vents, under the sea, kept theirs. The old pins: 0xC67C744015C1BCC9,
        ///     grove 0x442C5004156F7F80, volcano 0x7F1FA68995E91835, highlights 0x27692D35C60395AA, crystals 0xD9C20AC16C8052B0,
        ///     cave rivers 0xAA2D42001EA1C641, sea caves 0xD57FF9992C2717BB, tubes 0xA4AA9D260C7FE1F5.
        ///     Then for the ids of the soils and the litter on red dirt: DirtDark, DirtRed, DirtGrey, their three grass blocks and LitterLeavesDirtRed
        ///     (with the seven left out of the fixture ids every voxel pin was the old one: 0xB485C7C22F6B7548, grove 0xF420B2EE9CA4CE30,
        ///     volcano 0x5C4A80FBD48E1F82, vents 0x093265D003A5F52C, highlights 0x21CAA20A4E602682,
        ///     crystals 0xD65D47272B28ED16, cave rivers 0xCE2610E4403506F5, sea caves 0x53A38B47F19E99A4,
        ///     tubes 0x24ED3FBF826A4A9E).
        ///     Then for the swamps at the water, their ground, plants and the larger share of land (DEC-1192, DEC-1193, DEC-1195, DEC-1197, DEC-1198):
        ///     with a swamp_weight of 0 in the graph and the Swamp, the Forest and the surface rules of before every pin held. The old pins:
        ///     highlights 0x3745FD0B9023AC32, crystals 0xF18E4E0B2DA461A9, cave rivers 0xA55A249AE37DE30E; the others kept theirs.
        ///     Then for the ids of the coarse dirt in the three soils and the moss on red dirt: DirtCoarseDark, DirtCoarseRed, DirtCoarseGrey and
        ///     MossDirtRed (with the four left out of the fixture ids every voxel pin was the old one: 0xD83D3DECC488ADFB, grove 0x1C9FE44F058A90A2,
        ///     volcano 0x2C0FEF5CFE2C93E3, vents 0xAF0F3331A19C59D0, highlights 0xC53C9F259E6E58D8,
        ///     crystals 0xC10DE957987CA445, cave rivers 0x5EEE17C4127875EA, sea caves 0x7AAB280A22187C92,
        ///     tubes 0x1AF3B831954DD6BE).
        ///     Then for the soils of the biomes (DEC-1253, DEC-1256, DEC-1257, DEC-1259): red earth in the Savanna and the Jungle with their coarse dirt,
        ///     leaf litter and moss, grey earth in the Taiga and the mountain meadows, dark earth in the meadows of the cloud forest. With the red and
        ///     grey blocks read as the brown ones and the cloud forest's meadow of before every pin held. The old pins:
        ///     0x5B6A428424513965, volcano 0x4E7FAFA7E249465B, highlights 0x40FA2B1E4DE01504, crystals 0xDC91629E921B8103, cave rivers 0xB139D010A815F4F4,
        ///     sea caves 0xE5B601279037EEE0, tubes 0xF88252A8BD95B604; the grove and the vents kept theirs.
        ///     Then for fewer mushrooms in Forest, BirchForest, AutumnForest and Taiga (DEC-1280): with their old densities every pin held, and block by
        ///     block only mushrooms differ. The old pins: 0x4B22CBAF97A7A3DE, volcano 0x45C969EB253D61EF, highlights 0x91B6C7AC0A4E9E1C,
        ///     crystals 0x082DF766A430786A, cave rivers 0x9F02B578347B695C, tubes 0x5E89B3AF534D77BC; the others kept theirs.
        ///     Then for the ids of the planks, slabs and stairs of nine woods (with the 25 new ones left out of the fixture ids every voxel pin was the old
        ///     one: 0x8CE77E921D15BE4F, grove 0xED134BB6E286D2AE, volcano 0x71041D198BE7AAFD, vents 0xB5AB3CE40686AADC, highlights 0x1F00BC6E89631683,
        ///     crystals 0x30F3CA6CCB9254A2, cave rivers 0x8FF84778622F0073, sea caves 0x6D38F0D21F1F5DC4, tubes 0x9E6063AAE128BE39).
        /// </summary>
        private const ulong ExpectedVoxels = 0xDD82CC6D212CF24BUL;

        /// <summary>
        ///     FNV-1a over the features with their centre in the square (type, centre, radius), sorted. Re-recorded with the
        ///     volcanoes' relatives: the plug and maar rows (DEC-823, DEC-824, DEC-831; the plug's radii 15…29), then with the
        ///     geothermal fields and their springs and geysers (DEC-837…842; the voxels of these chunks kept their pin), then
        ///     with the springs as craters on their own ground, their terrace runs and the geysers' sample rings (DEC-845…848;
        ///     the voxels again kept their pin), then with the fields' small pools and the springs' reach over their runoff
        ///     fans (DEC-856…859; old pin 0x28DA9D56E93A4EFD, the voxels kept their pin), then with the springs 33…50 and 18…29
        ///     across, flat pools with a frayed orange fringe, the parts clear of the fringe and no outlets (DEC-863, DEC-864:
        ///     other radii, reach and pool places; old pin 0xF9D62A4060765D50, the voxels kept their pin), then with the vent
        ///     fields' row (DEC-950; old pin 0xC0AD4CD083C28BF7, the voxels kept their pin), then with the dolines' row
        ///     (DEC-968; old pin 0xA215F165796EE539, all voxel pins kept theirs), then with the cave highlights' row (DEC-993; old
        ///     pin 0x2E89C0577BC83763, which the row at Rarity 0 still gives; all voxel pins kept theirs), then with the swamps at the water like
        ///     <see cref="ExpectedVoxels" />, whose lower ground and biome the rows meet (old pin 0xB98CDEF2B3A12A8A).
        /// </summary>
        private const ulong ExpectedLists = 0xFB9BCDEE2614C537UL;

        /// <summary>
        ///     FNV-1a over every voxel of the Cherry Grove chunks (<see cref="GroveChunks" />): no fixture chunk lies in
        ///     a child biome of the valleys, so these pin the grove's ground, petals and cherries. Re-recorded for the new
        ///     voxels' ids like <see cref="ExpectedVoxels" /> (old pins 0xB23607EA9A339BA1, 0x0FE9300FDDCE9F8E with Sinter,
        ///     0x185410A785DC120D before the spring slabs and stairs, 0x14E0C32C9BB348BA before LogBleached, 0xA3147932AF993FEA before the palm voxels,
        ///     0x2AD2C53E242A492E before the karst voxels, 0xEB1E1B5633A46524 before the mossy and ice voxels, 0x451DD53067A2531D before MossBlock,
        ///     0x74D602041963FD84 before the volcanic cave voxels), and with the cave dressing, for TubeWorm, for ScoriaDark and with
        ///     the cave decor for the gypsum crystals and for the geode clusters like <see cref="ExpectedVoxels" />.
        /// </summary>
        private const ulong ExpectedGroveVoxels = 0x9DE46DACABB5BF19UL;

        /// <summary>Chunks deep in a Cherry Grove of the shipped world (the first tour spot, AD-185).</summary>
        private static readonly int2[] GroveChunks ={ new(-55, 174) };

        /// <summary>
        ///     FNV-1a over every voxel of the eight volcano chunks of <see cref="DensityFixture.VolcanoChunks" /> (craters,
        ///     flanks, a skirt, a cinder cone): no fixture chunk lies on a volcano, so these pin the cone, its rock, the crater
        ///     lakes and the underground (chamber, pipe, plug, dykes) of the shipped world. Recorded with the volcano
        ///     underground, its review fixes and the chamber full of lava (DEC-569, DEC-813…822), then re-recorded for the
        ///     new voxels' ids like <see cref="ExpectedVoxels" /> (old pins 0x8D27D38ABE0FFBE4, 0xAC637AE5FFE06B13 with Sinter, 0xF29078C797FDA685 before the spring slabs and
        ///     stairs, 0x67FB8EEDA106500B before LogBleached, 0xC6712C94F2FED42B before the palm voxels,
        ///     0x468783BAE855C46F before the karst voxels, 0x6856CC6A0619B4F9 before the mossy and ice voxels, 0x10F290368354E10D before MossBlock,
        ///     0x9CD5B1C745C7895E before the volcanic cave voxels; no relative lies in these chunks), and with the cave dressing (the
        ///     volcanic rows near the vents), for TubeWorm, for ScoriaDark and with the cave decor like <see cref="ExpectedVoxels" />, then for the lava channel that
        ///     runs out of its lake and cools, the dark cinder cones and the crust round the chamber and the pipe (DEC-980, DEC-981,
        ///     DEC-983; old pin 0xC0F7E4FBD7587C41, the voxels of all other pins kept theirs), then for the gypsum crystals and the geode clusters.
        /// </summary>
        private const ulong ExpectedVolcanoVoxels = 0xBD8C167284BDA2D2UL;

        /// <summary>
        ///     FNV-1a over every voxel of the six vent chunks of <see cref="DensityFixture.VentChunks" /> (main chimneys, crack,
        ///     flank): no fixture chunk lies on a vent field, so these pin the swell, its rock, magma, chimneys and tube worms.
        ///     Re-recorded for ScoriaDark, with the cave decor, for the gypsum crystals and for the geode clusters like <see cref="ExpectedVoxels" /> (the volcanic caves under them),
        ///     then for the tube worm's id in water: the sea caves' plants ask for theirs first (without them in the settings the hash was the
        ///     old pin 0xD9490C55D59BEC67), and again where those plants ask for the form in water before the turned one: only the worm's id moved,
        ///     and for the geodes at the borders like <see cref="ExpectedVoxels" />.
        /// </summary>
        private const ulong ExpectedVentVoxels = 0x825533D60BF4A222UL;

        /// <summary>
        ///     FNV-1a over every voxel of the eight chunks of <see cref="DensityFixture.Highlights" />: no other fixture chunk
        ///     lies on a cave highlight, so these pin the halls, domes, lakes and ravines with what stands in them. Re-recorded for
        ///     the ids of the four geode crystal clusters, and for the crystal caves, the clusters and the rivers, for which one dome
        ///     gave way to another (without the new voxels, with their chances 0 and no share of crystal caves every pin of this fixture
        ///     held), and once more for a river beside chunk (81, 77), whose bank goes only as deep as its water,
        ///     then for the one leaf above a moss strand in chunk (81, 77) that is no hole any more (AD-106; old pin 0xBA1A6B7B47B4ED53).
        /// </summary>
        private const ulong ExpectedHighlightVoxels = 0xB565D9FBF4E34F6AUL;

        /// <summary>The same over the chunks of <see cref="DensityFixture.Crystals" /> and of <see cref="DensityFixture.CaveRivers" />.</summary>
        /// <remarks>Re-recorded where a river changed alone: chunk (27, 139) has none beside its crystal cave any more, and the banks go only as deep as the water. Then for the Jungle pond in chunk (21, -78), which has mud alone (DEC-1226).</remarks>
        private const ulong ExpectedCrystalVoxels = 0xDB1A39F2C8759ECDUL, ExpectedCaveRiverVoxels = 0x514DD0E62149CBC7UL;

        /// <summary>The same over the chunks of <see cref="DensityFixture.SeaCaves" />: no other fixture chunk lies on a surf cave, a blue hole or a grotto.</summary>
        /// <remarks>Re-recorded for the coral fans on three of the four walls, which had no id here before: 33 voxels turned from water to a fan, 80 kept their voxel under another id;
        /// then for the geodes at the borders like <see cref="ExpectedVoxels" />.</remarks>
        private const ulong ExpectedSeaCaveVoxels = 0x9FF3923D8C559317UL;

        /// <summary>The same over the chunks of <see cref="DensityFixture.Tubes" />: no other fixture chunk lies on a dressed lava tube.</summary>
        private const ulong ExpectedTubeVoxels = 0x032B58982A5C2660UL;

        private const ulong Offset = 14695981039346656037UL, Prime = 1099511628211UL;

        /// <summary>The shipped settings with the ids of turned, layered and in-liquid voxels, as the game builds them.</summary>
        private static WorldGenConfig Config(WorldGenSettings shipped, FixtureVoxelIds ids){
            return shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent, ids.VariantOf, ids.InLiquidOf, ids.LayersOf);
        }

        [Test]
        public void ShippedVolcanoChunks_KeepTheirHash(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            WorldGenConfig cfg = Config(shipped, new FixtureVoxelIds());
            cfg.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref cfg, graph);
            try{
                ulong voxels = Offset;
                StringBuilder sb = new();
                foreach ((int2 chunk, Feature _, string what) in DensityFixture.VolcanoChunks(graph, cfg)){
                    using DensityProbeResult p = DensityProbe.RunFlora(graph, cfg, chunk * DensityLayout.ChunkSize);
                    ulong own = Offset;
                    for (int i = 0; i < DensityLayout.Voxels; i++) own = (own ^ p.Voxels[i]) * Prime;
                    voxels = (voxels ^ own) * Prime;
                    sb.AppendLine($"{what} {chunk}: voxels 0x{own:X16}, chamber {p.Counters.Caves.ChamberVoxels}, pipe {p.Counters.Caves.PipeVoxels}, tubes {p.Counters.Caves.TubeVoxels}");
                }

                sb.Insert(0, $"volcano chunks: voxel hash 0x{voxels:X16}\n");
                TestContext.WriteLine(sb.ToString());
                Assert.AreEqual(ExpectedVolcanoVoxels, voxels, $"the shipped volcano voxels moved: 0x{voxels:X16}");
            }
            finally{
                cfg.Dispose();
            }
        }

        [Test]
        public void ShippedHighlightChunks_KeepTheirHash(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            WorldGenConfig cfg = Config(shipped, new FixtureVoxelIds());
            cfg.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref cfg, graph);
            try{
                ulong voxels = Offset;
                StringBuilder sb = new();
                foreach (int2 chunk in DensityFixture.Highlights){
                    using DensityProbeResult p = DensityProbe.RunFlora(graph, cfg, chunk * DensityLayout.ChunkSize);
                    ulong own = Offset;
                    for (int i = 0; i < DensityLayout.Voxels; i++) own = (own ^ p.Voxels[i]) * Prime;
                    voxels = (voxels ^ own) * Prime;
                    sb.AppendLine($"{chunk}: voxels 0x{own:X16}, {p.Counters.Caves.HighlightVoxels} of a highlight, {p.Counters.Caves.HighlightColumns} columns");
                    Assert.Greater(p.Counters.Caves.HighlightVoxels, 0, $"chunk {chunk} lies on a highlight");
                }

                sb.Insert(0, $"highlight chunks: voxel hash 0x{voxels:X16}\n");
                TestContext.WriteLine(sb.ToString());
                Assert.AreEqual(ExpectedHighlightVoxels, voxels, $"the shipped highlight voxels moved: 0x{voxels:X16}");
            }
            finally{
                cfg.Dispose();
            }
        }

        [TestCase("Crystal")]
        [TestCase("CaveRiver")]
        [TestCase("SeaCave")]
        [TestCase("Tube")]
        public void ShippedCaveRowChunks_KeepTheirHash(string row){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            WorldGenConfig cfg = Config(shipped, new FixtureVoxelIds());
            cfg.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref cfg, graph);
            try{
                ulong voxels = Offset;
                foreach (int2 chunk in row switch{ "Crystal" => DensityFixture.Crystals, "CaveRiver" => DensityFixture.CaveRivers, "Tube" => DensityFixture.Tubes, _ => DensityFixture.SeaCaves }){
                    using DensityProbeResult p = DensityProbe.RunFlora(graph, cfg, chunk * DensityLayout.ChunkSize);
                    ulong own = Offset;
                    for (int i = 0; i < DensityLayout.Voxels; i++) own = (own ^ p.Voxels[i]) * Prime;
                    voxels = (voxels ^ own) * Prime;
                    CaveWorkCounters c = p.Counters.Caves;
                    TestContext.WriteLine($"{chunk}: voxels 0x{own:X16}, {c.CrystalVoxels} crystal and lining, {c.CrystalClusters} clusters, {c.RiverColumns} river columns, {c.SeaRoomVoxels} of a sea cave, {c.TubeVoxels} of a lava tube");
                    Assert.Greater(row switch{ "Crystal" => c.CrystalVoxels, "CaveRiver" => c.RiverColumns, "Tube" => c.TubeVoxels, _ => c.SeaRoomVoxels }, 0, $"chunk {chunk}");
                }

                TestContext.WriteLine($"{row} chunks: voxel hash 0x{voxels:X16}");
                Assert.AreEqual(row switch{ "Crystal" => ExpectedCrystalVoxels, "CaveRiver" => ExpectedCaveRiverVoxels, "Tube" => ExpectedTubeVoxels, _ => ExpectedSeaCaveVoxels }, voxels, $"the shipped {row} voxels moved: 0x{voxels:X16}");
            }
            finally{
                cfg.Dispose();
            }
        }

        [Test]
        public void ShippedVentChunks_KeepTheirHash(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            WorldGenConfig cfg = Config(shipped, new FixtureVoxelIds());
            cfg.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref cfg, graph);
            try{
                ulong voxels = Offset;
                int chimneys = 0, worms = 0, magma = 0;
                StringBuilder sb = new();
                foreach ((int2 chunk, Feature _, string what) in DensityFixture.VentChunks(graph, cfg)){
                    using DensityProbeResult p = DensityProbe.RunFlora(graph, cfg, chunk * DensityLayout.ChunkSize);
                    ulong own = Offset;
                    for (int i = 0; i < DensityLayout.Voxels; i++){
                        ushort v = p.Voxels[i];
                        own = (own ^ v) * Prime;
                        if (v == cfg.VentDress.Chimney) chimneys++;
                        else if (v == cfg.VentDress.Worms) worms++;
                        else if (v == cfg.VentDress.Magma) magma++;
                    }

                    voxels = (voxels ^ own) * Prime;
                    sb.AppendLine($"{what} {chunk}: voxels 0x{own:X16}");
                }

                sb.Insert(0, $"vent chunks: voxel hash 0x{voxels:X16}, {chimneys} chimney, {worms} worm and {magma} magma voxels\n");
                TestContext.WriteLine(sb.ToString());
                Assert.IsTrue(chimneys > 0 && worms > 0 && magma > 0, "the chunks hold chimneys, worms and magma");
                Assert.AreEqual(ExpectedVentVoxels, voxels, $"the shipped vent voxels moved: 0x{voxels:X16}");
            }
            finally{
                cfg.Dispose();
            }
        }

        [Test]
        public void ShippedChunks_VoxelsAndFeatureListsKeepTheirHashes(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            WorldGenConfig cfg = Config(shipped, new FixtureVoxelIds());
            cfg.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref cfg, graph);
            try{
                ulong voxels = Offset, lists = Offset;
                int chunks = 0;
                // The list of a large rectangle, cut to the centres inside it, so a wider list margin keeps the hash.
                int2 lo = new(-8192, -8192), hi = new(8191, 8191);
                Feature[] all = FeatureList.Find(graph, cfg, lo, hi).Where(f => math.all(f.Centre >= lo) && math.all(f.Centre <= hi))
                    .OrderBy(f => f.Type).ThenBy(f => f.Centre.x).ThenBy(f => f.Centre.y).ToArray();
                foreach (Feature f in all)
                foreach (int v in new[]{ f.Type, f.Centre.x, f.Centre.y, f.Radius })
                    lists = (lists ^ (uint)v) * Prime;
                StringBuilder sb = new();
                foreach (DensityChunkClass c in DensityFixture.Classes)
                foreach (int2 chunk in DensityFixture.Chunks(c).Take(2)){
                    int2 origin = chunk * DensityLayout.ChunkSize;
                    using DensityProbeResult p = DensityProbe.RunFlora(graph, cfg, origin);
                    ulong own = Offset;
                    for (int i = 0; i < DensityLayout.Voxels; i++) own = (own ^ p.Voxels[i]) * Prime;
                    voxels = (voxels ^ own) * Prime;
                    sb.AppendLine($"{c} {chunk}: voxels 0x{own:X16}, {p.FeatureCount} listed features");
                    chunks++;
                }

                sb.Insert(0, $"shipped chunks: {chunks}, voxel hash 0x{voxels:X16}, list hash 0x{lists:X16} over {all.Length} features in the square\n");
                TestContext.WriteLine(sb.ToString());
                UnityEngine.Debug.Log(sb.ToString());
                Assert.AreEqual(ExpectedVoxels, voxels, $"the shipped voxels moved: 0x{voxels:X16}");
                Assert.AreEqual(ExpectedLists, lists, $"the shipped feature lists moved: 0x{lists:X16}");
            }
            finally{
                cfg.Dispose();
            }
        }

        [Test]
        public void ShippedGroveChunks_KeepTheirHash(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            using CompiledNoiseGraph graph = r.Graph;
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(shipped, ShippedSettingsPath);
            FixtureVoxelIds ids = new();
            WorldGenConfig cfg = Config(shipped, ids);
            cfg.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref cfg, graph);
            try{
                int petals = ids.ByName("std:PinkPetals"), leaves = ids.ByName("std:LeavesCherry");
                ulong voxels = Offset;
                StringBuilder sb = new();
                foreach (int2 chunk in GroveChunks){
                    using DensityProbeResult p = DensityProbe.RunFlora(graph, cfg, chunk * DensityLayout.ChunkSize);
                    ulong own = Offset;
                    int petalCount = 0, leafCount = 0;
                    for (int i = 0; i < DensityLayout.Voxels; i++){
                        own = (own ^ p.Voxels[i]) * Prime;
                        if (p.Voxels[i] == petals) petalCount++;
                        if (p.Voxels[i] == leaves) leafCount++;
                    }

                    voxels = (voxels ^ own) * Prime;
                    sb.AppendLine($"grove {chunk}: voxels 0x{own:X16}, {petalCount} petals, {leafCount} cherry leaves");
                    Assert.Greater(petalCount, 0, $"petals in the grove chunk {chunk}");
                    Assert.Greater(leafCount, 0, $"cherries in the grove chunk {chunk}");
                }

                sb.Insert(0, $"grove chunks: {GroveChunks.Length}, voxel hash 0x{voxels:X16}\n");
                TestContext.WriteLine(sb.ToString());
                Assert.AreEqual(ExpectedGroveVoxels, voxels, $"the shipped grove voxels moved: 0x{voxels:X16}");
            }
            finally{
                cfg.Dispose();
            }
        }
    }
}
