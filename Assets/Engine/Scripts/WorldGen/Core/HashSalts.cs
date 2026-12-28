namespace Engine.Scripts.WorldGen.Core{
    /// <summary>
    ///     Every random decision in world generation has its own salt, all declared here so a
    ///     collision between two decisions is visible at a glance. Values are arbitrary distinct 32-bit constants;
    ///     changing one changes every world, so treat them as part of the world format.
    /// </summary>
    public static class HashSalts{
        // --- Noise gradients, one per noise instance -------------------------------------------------------------
        public const uint TemperatureNoise = 0x1F3A9C01u;
        public const uint HumidityNoise = 0x2B7D5E02u;
        public const uint ContinentalNoise = 0x3C8E6F03u;
        public const uint ContinentalWarpX = 0x4D9F7A04u;
        public const uint ContinentalWarpY = 0x5EA08B05u;
        public const uint ErosionNoise = 0x6FB19C06u;
        public const uint WeirdnessNoise = 0x70C2AD07u;
        public const uint PeakNoise = 0x81D3BE08u;

        /// <summary>Noise on the effective temperature of the ice override.</summary>
        public const uint FreezeNoise = 0x3C8E6913u;

        /// <summary>Wobble of the snow line.</summary>
        public const uint SnowLineNoise = 0x5EA08B15u;

        /// <summary>Wobble of the tree line.</summary>
        public const uint TreeLineNoise = 0x7B3D5E26u;

        /// <summary>Base salt of the surface rules' floor disks; each disk name mixes its own hash into it.</summary>
        public const uint SurfaceDisk = 0x5A3C9E71u;

        /// <summary>The land side of the sand along the water.</summary>
        public const uint ShoreEdge = 0x2F6B81D3u;

        /// <summary>The small octave of <see cref="ShoreEdge" />.</summary>
        public const uint ShoreEdgeFine = 0x6A1D4E97u;

        /// <summary>Rise and fall of the strata bands.</summary>
        public const uint StrataNoise = 0x4D9F7A14u;

        /// <summary>Base salt of the flora density noises; noise i uses <see cref="FloraDensity" />.</summary>
        private const uint FloraDensityBase = 0x7FA3C519u;

        /// <summary>Salt of flora density noise <paramref name="i" /> (0…3).</summary>
        public static uint FloraDensity(int i){
            return FloraDensityBase + (uint)i;
        }

        /// <summary>Beach height noise of the shore band.</summary>
        public const uint BeachNoise = 0x8E1B4D2Du;

        /// <summary>Shared blend warp field, one salt per axis.</summary>
        public const uint BlendWarpX = 0x92E4CF09u;

        public const uint BlendWarpY = 0xA3F5D00Au;

        /// <summary>Base salt of detail octave 0; octave i uses <see cref="DetailOctave" />.</summary>
        private const uint DetailOctaveBase = 0xB406E10Bu;

        /// <summary>Salt of detail octave <paramref name="i" />. Distinct for every i.</summary>
        public static uint DetailOctave(int i){
            return Hash.Mix(DetailOctaveBase + (uint)i * 0x9E3779B9u);
        }

        /// <summary>
        ///     Salt of octave <paramref name="octave" /> inside an fBm instance with gradient salt
        ///     <paramref name="instanceSalt" />, so the octaves of one profile do not share lattice gradients.
        /// </summary>
        public static uint FbmOctave(uint instanceSalt, int octave){
            return Hash.Mix(instanceSalt ^ ((uint)octave + 1u) * 0x85EBCA77u);
        }

        // --- Per-instance sample offsets ---------------------------------------------------------------------------
        /// <summary>Salt for the x component of an fBm instance's sample offset; combined with the instance salt.</summary>
        public const uint OffsetX = 0xC517F20Cu;

        public const uint OffsetZ = 0xD628030Du;

        // --- Per-column random decisions --------------------------------------------------------------------------
        /// <summary>Surface source pick.</summary>
        public const uint SurfacePick = 0xE739140Eu;

        /// <summary>Broad octave of the border noise of the surface pick.</summary>
        public const uint MaterialBorder = 0x3C91A7D4u;

        /// <summary>Detail octave of the border noise of the surface pick.</summary>
        public const uint MaterialBorderDetail = 0x9E2F60B3u;

        /// <summary>Which biome's flora rules a column uses.</summary>
        public const uint FloraBiome = 0xF84A250Fu;

        /// <summary>Which species the column's flora roll selects.</summary>
        public const uint FloraSpecies = 0x095B3610u;

        /// <summary>Tree placement priority against neighbours.</summary>
        public const uint TreePriority = 0x1A6C4711u;

        /// <summary>Height of a stacked voxel species such as a cactus 1–3 high.</summary>
        public const uint FloraStackHeight = 0x2B7D5812u;

        /// <summary>Weighted variant pick of a tree species at its anchor column.</summary>
        public const uint TreeVariant = 0x3C8E6915u;

        /// <summary>Base salt of the shape rolls of a tree: roll i (a range or a direction) uses <see cref="TreeShape" />.</summary>
        private const uint TreeShapeBase = 0x4D9F7A16u;

        /// <summary>Salt of shape roll <paramref name="i" /> of a tree at its anchor column. Distinct for every i.</summary>
        public static uint TreeShape(int i){
            return TreeShapeBase + (uint)i;
        }

        // --- Per-voxel random decisions ---------------------------------------------------------------------------
        /// <summary>Hole, bump or hang of a crown voxel at its world position.</summary>
        public const uint Crown = 0x5EA08B17u;

        /// <summary>Main or alternative leaf voxel of a crown voxel at its world position.</summary>
        public const uint CrownLeafMix = 0x6FB19C18u;

        // --- Caves -----------------------------------------------------------------------------------------------
        /// <summary>Bedrock or not at y 1.</summary>
        public const uint BedrockLayer1 = 0xA1C3E519u;

        /// <summary>Bedrock or not at y 2.</summary>
        public const uint BedrockLayer2 = 0xB2D4F61Au;

        /// <summary>2D mask of the halls.</summary>
        public const uint CavernMask = 0xC3E5071Bu;

        /// <summary>2D mask of the surface openings.</summary>
        public const uint EntranceMask = 0xD4F6182Cu;

        /// <summary>2D mask of the lava floor.</summary>
        public const uint LavaMask = 0xE507293Du;

        /// <summary>3D noise of the halls.</summary>
        public const uint CavernNoise = 0xF6183A4Eu;

        /// <summary>3D noise of the stone pillars inside a hall.</summary>
        public const uint PillarNoise = 0x07294B5Fu;

        /// <summary>3D detail octave of the halls.</summary>
        public const uint CavernDetail = 0xB3C5D7E9u;

        /// <summary>Shift of the hall noise along x.</summary>
        public const uint CavernWarpX = 0xC4D6E8FAu;

        /// <summary>Shift of the hall noise along z.</summary>
        public const uint CavernWarpZ = 0xD5E7F90Bu;

        /// <summary>Number of worms of a start cell (one roll per possible worm).</summary>
        public const uint WormCount = 0x183A5C60u;

        /// <summary>Hash of one worm of a start cell, from which every roll of its path follows.</summary>
        public const uint Worm = 0x294B6D71u;

        /// <summary>Start position, direction, length and branch rolls of a worm.</summary>
        public const uint WormStart = 0x3A5C7E82u;

        /// <summary>Yaw and pitch jitter of one worm step.</summary>
        public const uint WormTurn = 0x4B6D8F93u;

        /// <summary>Radius at one radius knot of a worm.</summary>
        public const uint WormRadius = 0x5C7EA0A4u;

        /// <summary>Preference of a connector worm for one of the starts it may link to.</summary>
        public const uint WormTarget = 0xB2E40600u;

        /// <summary>3D noise of the lava pockets.</summary>
        public const uint LavaPocket = 0x6D8FB1B5u;

        /// <summary>Hash of one 16³ ore cell, from which its vein counts and veins follow.</summary>
        public const uint OreCell = 0x7EA0C2C6u;

        /// <summary>Number of veins of one ore rule in a cell.</summary>
        public const uint OreCount = 0x8FB1D3D7u;

        /// <summary>Hash, seed and size of one ore vein.</summary>
        public const uint OreVein = 0x90C2E4E8u;

        /// <summary>Direction of one step of an ore vein's walk.</summary>
        public const uint OreStep = 0xA1D3F5F9u;

        /// <summary>Per-voxel roll of the air-exposure discard of an ore vein (§10.6).</summary>
        public const uint OreDiscard = 0xB3E50719u;

        /// <summary>The keep roll of a vein voxel outside its ore's preferred hosts (AD-70).</summary>
        public const uint OrePrefer = 0x6A1D3C47u;

        /// <summary>Ore region noises (§10.6), mixed with the hash of the region row's name.</summary>
        public const uint OreRegion = 0x2F81C6E3u;

        /// <summary>The strata rules' noises: rule salt base, the shared edge noise and the fold noise.</summary>
        public const uint StrataRule = 0x2B7E5F91u, StrataEdge = 0x9C4A1D63u, StrataFold = 0x3F8B6E25u;

        /// <summary>The strata bodies' and ribbons' noise salt bases.</summary>
        public const uint StrataBody = 0x5E2C9A73u, StrataRibbon = 0x8D41B6E9u;

        /// <summary>The two waves of the deep slate's border between DeepSlateFull and DeepSlateTop, at + 1 and + 2 (§10.6).</summary>
        public const uint DeepSlate = 0xC4F6182Au;

        /// <summary>Per-voxel rolls of the large ore veins: solidness, richness (§10.6).</summary>
        public const uint OreRibbon = 0xD507293Bu;

        /// <summary>Geode cells: whether a cell holds a geode, its centre, size, crystal and crack (§10.6).</summary>
        public const uint Geode = 0xE6183A4Cu;

        /// <summary>Toggle noise of the large ore veins: region and type (§10.6).</summary>
        public const uint VeinToggle = 0xF7294B5Du;

        /// <summary>First ridge noise of the large ore veins.</summary>
        public const uint VeinRidgeA = 0x083A5C6Eu;

        /// <summary>Second ridge noise of the large ore veins.</summary>
        public const uint VeinRidgeB = 0x194B6D7Fu;

        /// <summary>Gap noise of the large ore veins.</summary>
        public const uint VeinGap = 0x2A5C7E80u;

        /// <summary>Shell noise of a geode (Minecraft's ±0.05 wobble).</summary>
        public const uint GeodeShell = 0x3B6D8F91u;

        // --- Geology ----------------------------------------------------------------------------------------------
        /// <summary>Feature cells (§10.11): mixed with each feature type's own salt, so the types never share candidates.</summary>
        public const uint FeatureCell = 0x4C7E9A1Bu;

        /// <summary>The rolls of a feature candidate from its cell hash: rarity, centre, priority, radius.</summary>
        public const uint FeatureRoll = 0x5D8FAB2Cu;

        // --- Canyons ----------------------------------------------------------------------------------------------
        /// <summary>Whether a chunk holds a canyon start, and the start's rolls (place, direction, length, width, depth).</summary>
        public const uint CanyonStart = 0x6E90BC3Du;

        /// <summary>The pushes on a canyon's yaw and pitch rates per step.</summary>
        public const uint CanyonSteer = 0x7FA1CD4Eu;

        /// <summary>The width divisors of a canyon's layers: when a layer rolls a new one, and its two rolls.</summary>
        public const uint CanyonWidth = 0x80B2DE5Fu;

        // --- Cave carver ------------------------------------------------------------------------------------------
        /// <summary>Whether a cell holds carver caves, and the seed of the generator that draws its caves and tunnels.</summary>
        public const uint CarverStart = 0xC4F61293u;

        /// <summary>The deep carver's start cells and their generators (DEC-574, Minecraft's <c>cave_extra_underground</c>).</summary>
        public const uint CarverDeepStart = 0xD5073A47u;

        // --- Water in carved space -------------------------------------------------------------------------------
        /// <summary>The rock skin's value noise (the width between carved space and water).</summary>
        public const uint WaterSkin = 0x91C3EF60u;

        /// <summary>Whether a region holds a sea cave, and the cave's rolls (place, direction, length, nodes).</summary>
        public const uint SeaCave = 0xA2D4F071u;

        /// <summary>Whether a cell's chord holds a surf cave, and the rolls of every shaped sea cave (place, direction, sizes).</summary>
        public const uint SurfCave = 0x5EACA7E1u;

        /// <summary>Whether a cell holds a blue hole or a grotto.</summary>
        public const uint SeaHole = 0xB10E401Eu;

        /// <summary>The floor pools' rolls: a candidate per pool cell, its place and size.</summary>
        public const uint FloorPool = 0xB3E50182u;

        /// <summary>The cave dressing's patch noise (its lattice values) and the speck roll of a dressed voxel (§10.19).</summary>
        public const uint CaveDressPatch = 0x6E2B94D3u;

        public const uint CaveDressSpeck = 0x3A91C5E7u;

        /// <summary>The fine noise that mixes the rocks beside the caves' lava (its lattice values).</summary>
        public const uint CaveLavaMix = 0x7C41E9A3u;

        /// <summary>The rock swaps' lens noises (one per row, the row index mixed in).</summary>
        public const uint CaveSwap = 0x58F0A2B9u;

        /// <summary>The rimstone terraces: a candidate per 16 × 16 cell, its place, direction and sizes.</summary>
        public const uint Rimstone = 0x2CD7E64Bu;

        /// <summary>The ponds of a chunk: whether it has any, then each spot's place, axes, turn and edge.</summary>
        public const uint Pond = 0xD5A7C3E1u;

        /// <summary>The petrified logs (P6d): the chunk's rolls, then 8 per log.</summary>
        public const uint PetrifiedLog = 0xA4D27B19u;

        /// <summary>A template plant's template from its set, by weight.</summary>
        public const uint TemplatePick = 0xC6E1A35Du;

        /// <summary>A template plant's orientation, one of 8 (quarter turns × mirror).</summary>
        public const uint TemplateOrientation = 0x9B3F72E4u;

        /// <summary>A template plant's trunk band growth.</summary>
        public const uint TemplateBand = 0xE2584DB7u;

        /// <summary>A template plant's sink into the ground.</summary>
        public const uint TemplateSink = 0x5DA9C10Fu;

        /// <summary>A hole in a template plant's outer leaves, per voxel.</summary>
        public const uint TemplateHole = 0x7F04E6A9u;

        /// <summary>An extra leaf next to (bump) or under (hang) a template plant's leaves, per voxel.</summary>
        public const uint TemplateExtra = 0x3AC8B952u;

        /// <summary>A template plant's leaf swapped for its set's alternative leaf, per voxel.</summary>
        public const uint TemplateAltLeaf = 0xD1B6F07Cu;

        /// <summary>A top plant on a free solid top of a template plant, per cell.</summary>
        public const uint TemplateTopPlant = 0x6E1F3A95u;

        /// <summary>Which of its set's top plants a free solid top gets.</summary>
        public const uint TemplateTopPick = 0xB84C27D3u;

        /// <summary>Whether a plant that thins out under the tree line still grows on its column (AD-180).</summary>
        public const uint FloraFade = 0x4B9E2D17u;

        /// <summary>Whether a plant on a volcano's flank still grows where the volcano thins the flora (DEC-534).</summary>
        public const uint FloraVolcano = 0x8E37C1A5u;

        /// <summary>Whether a warm sea island's tree is a palm (DEC-869).</summary>
        public const uint FloraPalm = 0x5A73E19Bu;

        /// <summary>The patch of a flora group cell (<see cref="FloraRule.GroupCell" />).</summary>
        public const uint FloraGroupCell = 0x36D9A54Fu;

        /// <summary>Where a volcano's foot rock begins on a column (<see cref="Geology.VolcanoBody" />).</summary>
        public const uint VolcanoBody = 0x3C9B5E17u;

        /// <summary>The nests inside a volcano's cone: the cell's chance, centre, radius and kind (salt + 0…6).</summary>
        public const uint VolcanoNest = 0xA4D2716Bu;

        /// <summary>
        ///     The colour springs (<see cref="Geology.ColourSprings" />): a spring's edge wobble, mat fingers, orange fray, rim
        ///     width and height and flank Travertine (salt + 0…5), the fringe's ground patches (+ 9, 10) and its plants
        ///     (+ 11, 12), a pool's edge wobble and fringe fray (+ 14, 15) and the dead trees (+ 16); + 6…8 and + 13 unused.
        /// </summary>
        public const uint ColourSpring = 0x6F1D93C5u;

        /// <summary>A sea island's bays and headlands, their small ones, its uneven slopes and its bare summit (<see cref="Geology.IslandCoast" />, salt + 0…3).</summary>
        public const uint IslandCoast = 0x91E6B35Fu;

        /// <summary>
        ///     The cave decor (<see cref="Caves.CaveDecor" />): speleothems and their outlines (salt + 0…2), plants (+ 3),
        ///     glow-worm colonies and threads (+ 4, 5), snow drifts (+ 6, 7), column fields (+ 8, 9), the stone caves' columns (+ 10), the
        ///     columns' sizes (+ 11).
        /// </summary>
        public const uint CaveDecor = 0x74C3A15Eu;

        /// <summary>
        ///     The volcanoes' surface dress (<see cref="Geology.VolcanoDress" />): a cinder cone's edge (salt + 0, 1) and its
        ///     basalt lanes (+ 2, their edges and bends + 14, 15), the lava's plain margin and banks (+ 3), the magma's reach, the glow's and the scoria's patches
        ///     (+ 4…6), the column cells (+ 7, 8), their heights, clumps and single rolls (+ 9…12), the flow's end in the sea (+ 13), the clots of the cooling lava (+ 16), the cones' red caps (+ 17),
        ///     the cooled flow's edge (+ 18), the crust round the magma chamber (+ 19…22), the mix of the cooling flow (+ 23), its hot edge (+ 24), and what lies on the lava tubes'
        ///     basalt (<see cref="Geology.TubeDress" />, + 25…27, 29).
        /// </summary>
        public const uint VolcanoDress = 0x2B8F47D9u;

        /// <summary>A deep-sea vent field's shape (<see cref="Geology.VentShapes" />): its crack's line and width (salt + 0), its outline (+ 1) and its bumps (+ 2).</summary>
        public const uint VentField = 0xC65A1E8Fu;

        /// <summary>
        ///     A vent field's rock (<see cref="Geology.VentDress" />): its frayed foot (salt + 0, 1), the magma veins and their
        ///     gaps (+ 2, 3), the glowing crust (+ 4), the pillow mounds (+ 5…7), the chimneys' rubble, heat, skin and worms (+ 8…11), the veins' bends (+ 12…14).
        /// </summary>
        public const uint VentDress = 0x74D3B02Bu;

        /// <summary>A doline (<see cref="Geology.DolineShapes" />): its outline (salt + 0), its shaft's axis (+ 1) and wall (+ 2), its ribs (+ 3, 4).</summary>
        public const uint Doline = 0x9D27E4B3u;

        /// <summary>A cave highlight's noises (<see cref="Geology.HighlightShapes" />), mixed with its record's hash.</summary>
        public const uint Highlight = 0xB3165DCFu;

        /// <summary>The roots of the trees over mossy caves (<see cref="Density.TreeRoots" />, salt + 0, 1).</summary>
        public const uint TreeRoots = 0x4F8A61D7u;

        /// <summary>The river stretches of the karst galleries (<see cref="Density.RiverStretchPass" />): the circles, and mixed with the seed the banks and sills.</summary>
        public const uint CaveRiver = 0xD8427B31u;
    }
}
