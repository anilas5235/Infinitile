using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.World;
using Unity.Mathematics;

namespace Engine.Editor.Performance{
    /// <summary>What a chunk must hold: the sum of some <see cref="PerfFacts" /> and the least it may be.</summary>
    public readonly struct PerfNeed{
        public readonly string[] Facts;
        public readonly long Least;

        /// <param name="facts">Names of facts, separated by <c>|</c>.</param>
        /// <param name="least">The least their sum may be.</param>
        public PerfNeed(string facts, long least){
            Facts = facts.Split('|');
            Least = least;
        }

        public long In(PerfFacts chunk) => Facts.Sum(f => chunk[f]);
        public bool Met(PerfFacts chunk) => In(chunk) >= Least;
        public override string ToString() => $"{string.Join(" + ", Facts)} ≥ {Least}";
    }

    /// <summary>How the chunks of a row are found.</summary>
    public enum PerfArea{
        /// <summary>A fixed list: the six chunk classes.</summary>
        Fixed,

        /// <summary>Anywhere on the map.</summary>
        Anywhere,

        /// <summary>Where the map shows the biome <see cref="PerfRow.Target" />, mostly inside it.</summary>
        Biome,

        /// <summary>Where the map shows water of the biome <see cref="PerfRow.Target" />.</summary>
        BiomeWater,

        /// <summary>Round the places that <see cref="WorldLocator" /> finds for <see cref="PerfRow.Target" />.</summary>
        Place,

        /// <summary>Along the open lava of the volcanoes or islands (<see cref="PerfRow.Target" />).</summary>
        Lava
    }

    /// <summary>One place of the world the suite times: its chunks and what they must hold.</summary>
    public sealed class PerfRow{
        public string Name;
        public PerfArea Area;

        /// <summary>A target of <see cref="WorldLocator" />, or a biome name.</summary>
        public string Target;

        /// <summary>How many chunks round a place are looked at.</summary>
        public int Reach;

        public int Chunks = 8;

        /// <summary>What every chunk of the row holds.</summary>
        public PerfNeed[] Needs = Array.Empty<PerfNeed>();

        /// <summary>Whether the place lies under the ground or the water: a camera belongs into it, not above it.</summary>
        public bool Underground;

        /// <summary>For a place under the water: whether its floor is open to the sea, as a reef is, and not a cave under the sea floor.</summary>
        public bool OnSeaFloor;

        /// <summary>
        ///     The voxels that show the row's content to a player standing under the ground, separated by <c>|</c>, a <c>*</c> at the end for
        ///     every name with this start; null: the voxels of <see cref="Needs" />.
        /// </summary>
        public string Look;

        /// <summary>Whether the player can see the place at all; false gives it no stop on the player's tour.</summary>
        public bool Visible = true;

        public IReadOnlyList<int2> Fixed;

        public override string ToString() => Name;
    }

    /// <summary>Content that has no row of its own because the chunks of another row hold it.</summary>
    public sealed class PerfCarried{
        public string Name, Host;

        /// <summary>What the chunks of the row <see cref="Host" /> hold together.</summary>
        public PerfNeed Need;

        /// <summary>The names of <see cref="PerfSamples.Required" /> it stands for besides the facts of <see cref="Need" />.</summary>
        public string[] Covers = Array.Empty<string>();

        public override string ToString() => Name;
    }

    /// <summary>
    ///     Every kind of content the shipped world generates, each as a row the performance suite times, as content another
    ///     row carries, or left out with a reason. New content needs an entry here: <c>PerfSamplesTests</c> compares
    ///     <see cref="Required" /> with it.
    /// </summary>
    public static class PerfSamples{
        private static readonly PerfRow[] AllRows = MakeRows().ToArray();

        public static IReadOnlyList<PerfRow> Rows => AllRows;

        private static IEnumerable<PerfRow> MakeRows(){
            foreach (DensityChunkClass c in DensityFixture.Classes) yield return new PerfRow{ Name = "Class." + c, Area = PerfArea.Fixed, Fixed = DensityFixture.Chunks(c), Visible = false };
            yield return new PerfRow{ Name = "Typical", Area = PerfArea.Anywhere, Chunks = 24, Visible = false };

            foreach (string biome in new[]{
                         "Plains", "Desert", "Mountain", "Forest", "Ocean", "Taiga", "Savanna", "Badlands", "Jungle", "Swamp", "FrozenOcean", "DeepFrozenOcean", "ColdOcean", "DeepColdOcean", "DeepOcean",
                         "LukewarmOcean", "DeepLukewarmOcean", "WarmOcean", "DeepWarmOcean", "CoralReef", "BirchForest", "AutumnForest", "CloudForest", "CherryGrove"
                     })
                yield return new PerfRow{ Name = "Biome." + biome, Area = PerfArea.Biome, Target = biome };

            yield return Place("Volcanic", "extinct_volcano", 8, false, ("volcano:extinct_volcano", 1));
            yield return Place("Volcanic", "dormant_volcano", 8, false, ("volcano:dormant_volcano", 1));
            yield return Place("Volcanic", "active_volcano", 8, false, ("volcano:active_volcano", 1));
            yield return Place("Volcanic", "volcano_pipe", 2, true, "active_volcano", false, ("Caves.PipeVoxels|Caves.ChamberVoxels", 200));
            yield return Look(Place("Volcanic", "lava_tube", 14, true, "active_volcano", true, ("Caves.TubeVoxels", 200)), "ScoriaDark");
            yield return new PerfRow{ Name = "Volcanic.lava_channel", Area = PerfArea.Lava, Target = "active_volcano", Needs = Needs(("lava.open", 10)) };
            yield return new PerfRow{ Name = "Volcanic.island_lava_flow", Chunks = 5, Area = PerfArea.Lava, Target = "shield_island", Needs = Needs(("lava.open", 10)) };
            yield return Place("Volcanic", "cinder_cone", 2, false, ("ScoriaDark", 100));
            yield return Place("Volcanic", "plug", 2, false, ("BasaltColumnar", 100));
            yield return Place("Volcanic", "maar", 4, false, ("feature:maar", 1));
            yield return Place("Volcanic", "geothermal", 2, false, ("Springs.Parts", 1), ("SpringFloor|SpringFloorSlab|MatYellow|MatOrange|Sinter|Travertine", 20));
            yield return Place("Volcanic", "cone_terraces", 14, false, "dormant_volcano", true, ("TravertineSlab|SpringFloorSlab", 10));
            yield return Place("Volcanic", "shield_island", 8, false, ("island:shield_island", 1));
            yield return Look(Place("Volcanic", "forested_island", 8, false, ("island:forested_island", 1)), "LeavesPalm|LogPalm");
            yield return SeaFloor(Place("Volcanic", "guyot", 6, true, ("island:guyot", 1)));
            yield return SeaFloor(Place("Volcanic", "vent", 3, true, ("Sulfide|TubeWorm", 1)));

            yield return Place("Cave", "cave", 1, true, ("Caves.CarvedVoxels", 500));
            yield return Place("Cave", "cave_mossy", 3, true, ("MossBlock", 50));
            yield return Place("Cave", "cave_karst", 3, true, ("Dripstone|Flowstone|PointedDripstone|PointedDripstoneBase|PointedDripstoneFrustum|PointedDripstoneTip", 50));
            yield return Place("Cave", "cave_ice", 3, true, ("Icicle|IcicleBase|IcicleFrustum|IcicleTip", 5));
            yield return Place("Cave", "cave_volcanic", 3, true, ("PointedBasalt|PointedBasaltBase|PointedBasaltFrustum|PointedBasaltTip|Caves.FieldColumns|Caves.AshVoxels", 5));
            foreach (string kind in new[]{ "giant_hall", "dripstone_dome", "cave_lake", "ravine" }) yield return Place("Cave", kind, 3, true, ("Caves.HighlightVoxels", 500), ("highlight:" + kind, 1));
            yield return Look(Place("Cave", "crystal_cave", 3, true, ("Caves.CrystalVoxels|Caves.CrystalClusters", 20)), "GypsumCrystal*");
            yield return Place("Cave", "cave_river", 4, true, ("Caves.RiverColumns", 50));
            yield return new PerfRow{
                Name = "Cave.geode", Area = PerfArea.Anywhere, Needs = Needs(("AmethystCluster|CitrineCluster|CelestineCluster|QuartzCluster", 5)), Underground = true, Visible = false
            };
            yield return Look(Place("Cave", "rooted_trees", 6, true, "cave_mossy", true, ("Flora.RootedTrunks", 1)), "HangingRoots*|Roots*");
            yield return Place("Cave", "sea_cave", 3, true, ("Caves.SeaCaveVoxels", 200));
            foreach (string kind in new[]{ "surf_cave", "sea_grotto" }) yield return Place("Cave", kind, 2, true, ("Caves.SeaRoomVoxels", 200));
            yield return SeaFloor(Place("Cave", "blue_hole", 2, true, ("Caves.SeaRoomVoxels", 200)));

            yield return Place("Land", "river", 1, false, ("river.points", 5));
            yield return Place("Land", "frozen_river", 2, false, ("river.frozen", 50));
            yield return Place("Land", "canyon", 4, false, ("Caves.CanyonVoxels", 1000));
            yield return Place("Land", "fault", 2, false, "fault", false, ("fault.columns", 50));
            yield return Place("Land", "doline", 1, false, ("Caves.DolineVoxels", 20));
            yield return Place("Land", "salt_dome", 6, true, "salt_dome", false, ("RockSalt", 1000));
            yield return Place("Land", "pluton", 6, true, "pluton", false, ("feature:pluton", 1), ("Granite", 5000));
            yield return new PerfRow{ Name = "Land.desert_shore", Area = PerfArea.BiomeWater, Target = "Desert", Needs = Needs(("ReedsTall", 3)) };
            yield return new PerfRow{ Name = "Land.close_reef", Area = PerfArea.Biome, Target = "CoralReef", Needs = Needs(("coral.high", 30)), Underground = true, OnSeaFloor = true, Look = "Coral*" };
        }

        /// <summary>Content the chunks of a row hold. The sampler looks for a chunk with it when the row's first chunks have none.</summary>
        public static readonly PerfCarried[] Carried ={
            Set("Oak", "Biome.Forest"), Set("Bush", "Biome.Forest"), Set("FallenLog", "Biome.Forest"), Set("Birch", "Biome.BirchForest"), Set("Spruce", "Biome.Taiga"), Set("BoulderMossy", "Biome.Taiga"),
            Set("Pine", "Biome.Mountain"), Set("Boulder", "Biome.Savanna"), Set("Acacia", "Biome.Savanna"), Set("Cherry", "Biome.CherryGrove"), Set("JungleTree", "Biome.Jungle"), Set("CloudTree", "Biome.CloudForest"),
            Set("Willow", "Biome.Swamp"), Set("Cactus", "Biome.Desert"), Set("SeaBoulder", "Biome.ColdOcean"), Set("CoralReef", "Biome.CoralReef"), Set("Iceberg", "Biome.FrozenOcean"),
            Set("IcebergDeep", "Biome.DeepFrozenOcean"), Set("PalmShore", "Land.desert_shore"), Set("Palm", "Volcanic.forested_island"), Set("DeadTree", "Volcanic.geothermal"),
            Carry("leaf litter", "Biome.AutumnForest", "LitterLeaves", 1), Carry("loose stones", "Biome.Mountain", "Rock", 1), Carry("snow layers", "Biome.Mountain", "SnowLayer", 20),
            Carry("lily pads", "Biome.Swamp", "LilyPad", 1), Carry("sea ice", "Biome.FrozenOcean", "Surface.IceVoxels", 100), Carry("petrified logs", "Biome.Badlands", "PetrifiedWood", 1),
            Carry("vines", "Biome.CloudForest", "Vines", 1), Carry("sponges", "Biome.WarmOcean", "Sponge", 1), Carry("kelp", "Biome.Ocean", "Kelp", 1),
            Carry("province shield", "Typical", "province:shield", 1, "target:shield"), Carry("province old sea", "Typical", "province:old_sea", 1, "target:old_sea"),
            Carry("province folded", "Typical", "province:folded", 1, "target:folded"), Carry("province volcanic", "Typical", "province:volcanic", 1, "target:volcanic"),
            Carry("cave tunnels", "Typical", "Caves.CarvedVoxels", 1), Carry("carver caves", "Typical", "Caves.CarverVoxels", 1), Carry("deep carver caves", "Typical", "Caves.DeepCarverVoxels", 1),
            Carry("lava in aquifers", "Typical", "Caves.AquiferLavaVoxels", 1), Carry("lava at the bottom", "Typical", "Caves.LavaVoxels", 1),
            Carry("floor pools", "Typical", "Caves.PoolVoxels", 1), Carry("rock near lava", "Typical", "Caves.DressNearLava", 1), Carry("coal and iron ore", "Typical", "StoneCoalOre|StoneIronBrownOre|DeepSlateCoalOre|DeepSlateIronOre", 20),
            Carry("rimstone terraces", "Cave.cave_karst", "Caves.RimVoxels", 1), Carry("ground and ice of the pools", "Cave.cave_ice", "Caves.PoolDressVoxels", 1), Carry("other rock in the cave walls", "Cave.cave_karst", "Caves.SwapVoxels", 1),
            Carry("glow-worms", "Cave.cave_mossy", "GlowWormThreads", 1, "Caves.GlowThreads"), Carry("snow drifts", "Cave.cave_ice", "Caves.SnowDrifts", 1),
            Carry("ice cave pools", "Cave.cave_ice", "Caves.PoolsIce", 1), Carry("basalt column fields", "Cave.cave_volcanic", "Caves.FieldColumns", 1), Carry("ash", "Cave.cave_volcanic", "Caves.AshVoxels", 1),
            Carry("hot sinter pools", "Cave.cave_volcanic", "Caves.SinterTerraces", 1), Carry("magma chambers", "Volcanic.volcano_pipe", "Caves.ChamberVoxels", 1), Carry("volcano pipes", "Volcanic.volcano_pipe", "Caves.PipeVoxels", 1),
            Carry("gypsum blocks", "Cave.crystal_cave", "Caves.CrystalVoxels", 1), Carry("gypsum clusters", "Cave.crystal_cave", "Caves.CrystalClusters", 1),
            Carry("columns of the domes", "Cave.dripstone_dome", "Caves.HighlightColumns", 1), Carry("ways inland from surf caves", "Cave.surf_cave", "Caves.SeaLinkVoxels", 1),
            Carry("rivers of the galleries", "Cave.cave_river", "Caves.RiverVoxels", 1), Carry("black sand", "Volcanic.shield_island", "BlackSand", 1),
            Carry("column headlands", "Volcanic.forested_island", "BasaltColumnar", 50), Carry("geysers", "Volcanic.geothermal", "spring:geyser", 1), Carry("halls with a lake of lava", "Cave.giant_hall", "highlight:lava", 1),
            Carry("large floor pools", "Typical", "Caves.LargePools", 1), Carry("pools of the stone caves", "Typical", "Caves.PoolsStone", 1), Carry("pools of the mossy caves", "Cave.cave_mossy", "Caves.PoolsMossy", 1),
            Carry("pools of the karst caves", "Cave.cave_karst", "Caves.PoolsKarst", 1), Carry("pools of the volcanic caves", "Cave.cave_volcanic", "Caves.PoolsVolcanic", 1),
            Carry("water of the rimstone terraces", "Cave.cave_karst", "Caves.TerraceWater", 1, "Caves.Terraces"), Carry("ores in limestone", "Cave.cave_karst", "Caves.DressLimeOres", 1),
            Carry("dripstone columns", "Cave.cave_karst", "Caves.SpeleoColumns", 1), Carry("dripstone pairs", "Cave.cave_karst", "Caves.SpeleoPairs", 1), Carry("dripstone clusters", "Cave.cave_karst", "Caves.SpeleoClusters", 1),
            Carry("cave plants", "Cave.cave_mossy", "Caves.CavePlants", 1), Carry("ground of the sea caves", "Cave.sea_cave", "Caves.SeaCaveGround", 1), Carry("plants of the sea caves", "Cave.sea_grotto", "Caves.SeaCavePlants", 1)
        };

        /// <summary>Content the suite does not time, with the reason.</summary>
        public static readonly (string Name, string Reason)[] LeftOut ={
            ("target:peak", "the highest place of a mountain is a view, not content"),
            ("target:volcano", "timed by its activities: extinct, dormant and active volcano"),
            ("target:hotspot", "timed by its ages: shield island, forested island and guyot"),
            ("target:highlight", "timed by its kinds"),
            ("set:Erratic", "about one boulder in 40 chunks, built like SeaBoulder"),
            ("Caves.FloodedVoxels", "the generator has this counter but never counts; the pools and rivers of the caves have their own"),
            ("dykes", "plain basalt in the rock of a volcano, no more than one test per voxel there"),
            ("skylights of the lava tubes", "a hole of a few columns in the roof, cut by the pass the row lava_tube times"),
            ("strata", "rules every column runs; the biomes and the four provinces hold their rocks"),
            ("ponds and dry pans", "at most one small pond in 40 chunks"),
            ("large ore veins", "2 % of a vein is raw ore, the rest is rock; a vein is one test per voxel in every chunk"),
            ("fossils and bog oak", "single voxels of the ore pass, which every chunk runs")
        };

        /// <summary>
        ///     Counters of the cave passes that show no content of their own: work done, tries, wholes whose parts are counted too, and
        ///     voxels turned into rock or air to protect something. Every other one needs an entry.
        /// </summary>
        public static readonly string[] WorkCounters = new[]{
            "Blocks", "BlocksAfterBounds", "BlocksEvaluated", "Corners", "TerrainCorners", "AquiferBlocks", "AquiferMaskBlocks", "AquiferUniformBlocks", "AquiferVoxelBlocks", "HaloBlocks", "HaloCorners",
            "AquiferQuietBlocks", "BarrierVoxels", "DriedVoxels", "LavaSealedVoxels", "SealedVoxels", "CanyonStarts", "CarverCaves", "DeepCarverCaves", "CanyonWaterTests", "CanyonShortened", "CanyonDropped",
            "CanyonProbes", "SkinChunks", "SkinCorners", "SkinVoxels", "SeaCaveCandidates", "SeaCaves", "SeaRooms", "SeaCaveSealVoxels", "SeaCaveOverflow", "PoolCandidates", "Pools", "VolcanoTubes", "TubePoints",
            "TubeSegments", "TubeOverflow", "VolcanoDeep", "VolcanoSealVoxels", "HighlightSealVoxels", "RiverChunks", "RiverSealVoxels", "RiverDamVoxels", "RiverHighlightColumns", "SeamQueries", "BiomePatches",
            "BiomeCells", "RimstoneCandidates", "TerraceBasins", "DressCandidates", "DressFloor", "DressCeiling", "DressWall", "SpeleoPieces", "DecorCandidates"
        }.Select(n => "Caves." + n).ToArray();

        /// <summary>
        ///     What the shipped settings place, by name: the locate targets (<c>target:</c>), the template sets (<c>set:</c>) and the
        ///     counters of the cave passes but for <see cref="WorkCounters" />. Each needs an entry. It does not see a plant without a
        ///     template set, nor a new counter of the springs, the surface or the flora: those have to be entered by hand.
        /// </summary>
        public static IEnumerable<string> Required(PerfWorld world){
            foreach (string target in WorldLocator.Targets(world.Graph, world.Config.WorldGen, world.BiomeNames)) yield return "target:" + target;
            foreach (string set in PerfWorld.ShippedSets(world.Settings)) yield return "set:" + set;
            foreach (string counter in PerfFacts.CaveCounters.Except(WorkCounters)) yield return counter;
        }

        /// <summary>
        ///     The names of <see cref="Required" /> that have an entry. A need for one of several names ("A|B") is no entry for any
        ///     of them: the chunks may hold the other one alone.
        /// </summary>
        public static HashSet<string> Covered(){
            HashSet<string> names = new(LeftOut.Select(l => l.Name));
            foreach (PerfRow row in Rows){
                if (row.Target != null) names.Add("target:" + row.Target);
                names.UnionWith(row.Needs.Where(n => n.Facts.Length == 1).SelectMany(n => n.Facts));
            }

            foreach (PerfCarried carried in Carried){
                if (carried.Need.Facts.Length == 1) names.UnionWith(carried.Need.Facts);
                names.UnionWith(carried.Covers);
            }

            return names;
        }

        public static IEnumerable<PerfCarried> CarriedBy(PerfRow row) => Carried.Where(c => c.Host == row.Name);

        private static PerfRow Place(string group, string target, int reach, bool underground, params (string, long)[] needs) => Place(group, target, reach, underground, target, true, needs);

        private static PerfRow Place(string group, string name, int reach, bool underground, string target, bool visible, params (string, long)[] needs){
            return new PerfRow{ Name = group + "." + name, Area = PerfArea.Place, Target = target, Reach = reach, Needs = Needs(needs), Underground = underground, Visible = visible };
        }

        private static PerfRow SeaFloor(PerfRow row){
            row.OnSeaFloor = true;
            return row;
        }

        private static PerfRow Look(PerfRow row, string voxels){
            row.Look = voxels;
            return row;
        }

        private static PerfNeed[] Needs(params (string Facts, long Least)[] needs) => needs.Select(n => new PerfNeed(n.Facts, n.Least)).ToArray();
        private static PerfCarried Set(string set, string host) => Carry("template set " + set, host, "set:" + set, 1);
        private static PerfCarried Carry(string name, string host, string facts, long least, params string[] covers) => new(){ Name = name, Host = host, Need = new PerfNeed(facts, least), Covers = covers };
    }
}
