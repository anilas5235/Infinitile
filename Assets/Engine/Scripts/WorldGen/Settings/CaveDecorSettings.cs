using System;
using System.Collections.Generic;
using Engine.Scripts.WorldGen.Caves;
using UnityEngine;
using Voxel = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     The speleothems of one cave biome (§10.19, DEC-579): columns where a floor and a ceiling lie close, pairs of
    ///     cones under higher ceilings, and clusters of pointed tips.
    /// </summary>
    [Serializable]
    public class CaveSpeleothemRow{
        public CaveBiome Biome;

        [Tooltip("The block of columns and cones; empty: the rock under them.")]
        public Voxel Block;

        [Tooltip("The pointed pieces from the rock to the tip; without a tip the biome has no clusters.")]
        public Voxel PieceBase;

        public Voxel PieceMiddle;
        public Voxel PieceFrustum;
        public Voxel PieceTip;

        [Tooltip("Chance of a column or a pair of cones per 4 × 4 columns and cave storey, before it has to fit.")]
        [Range(0f, 1f)]
        public float ColumnChance = .2f;

        [Tooltip("Chance of a cluster of tips on the ceiling per 4 × 4 columns and cave storey; half of it on the floor.")]
        [Range(0f, 1f)]
        public float ClusterChance = .3f;

        [Tooltip("Largest radius of a column at its ends.")]
        [Range(0, 5)]
        public int MaxRadius = 5;
    }

    /// <summary>Where a cave plant grows.</summary>
    public enum CavePlantPlace : byte{
        Floor = 0,
        Ceiling = 1,
        Wall = 2
    }

    /// <summary>
    ///     One plant of the caves (§10.19, DEC-580): in its cave biome, or near a cave mouth in humid land, in the air at its
    ///     place where the dressing's patch noise lies in its range, with its chance per voxel. The rows of one place share a
    ///     voxel's roll, so their chances add up.
    /// </summary>
    [Serializable]
    public class CavePlantRow{
        [Tooltip("The cave biome; unused for a plant near the mouths.")]
        public CaveBiome Biome;

        [Tooltip("Only under a roof within 6 blocks of the open sky in humid land, in every cave biome.")]
        public bool NearMouth;

        public CavePlantPlace Place;
        public Voxel Voxel;

        [Tooltip("The dressing's patch noise (about −1…1) must lie in [PatchMin, PatchMax].")]
        [Range(-1f, 1f)]
        public float PatchMin = -1f;

        [Range(-1f, 1f)]
        public float PatchMax = 1f;

        [Range(0f, 1f)]
        public float Chance = .1f;
    }

    /// <summary>
    ///     What stands and hangs in the caves (§10.19, P8c, density generator only): speleothems, plants, glow-worms, snow
    ///     drifts at the mouths of ice caves, columnar basalt fields and ash in the hollows of volcanic floors; and what shows
    ///     the caves from above: the roots of trees over mossy caves and the dolines' limestone.
    /// </summary>
    [Serializable]
    public class CaveDecorSettings{
        [Tooltip("Place the cave decor; it also needs the dressing.")]
        public bool Enabled = true;

        public List<CaveSpeleothemRow> Speleothems = new();

        [Tooltip("Share of the chunks that may hold one column in a cave without a biome.")]
        [Range(0f, 1f)]
        public float StoneColumnChance = .1f;

        public List<CavePlantRow> Plants = new();

        [Tooltip("The glow-worms' threads, in loose colonies on the ceilings of mossy caves.")]
        public Voxel GlowWorm;

        [Tooltip("Share of the cells of 12 × 12 columns that may hold a glow-worm colony; of neighbouring ones only one does.")]
        [Range(0f, 1f)]
        public float GlowColonyChance = .6f;

        [Tooltip("Threads of a colony before each has to find a high ceiling or one over water.")]
        public Vector2Int GlowThreads = new(4, 12);

        [Tooltip("The layered voxel of the snow drifts near the mouths of ice caves.")]
        public Voxel DriftLayer;

        [Tooltip("The full block inside a drift.")]
        public Voxel DriftBlock;

        [Tooltip("Chance of a drift per 8 × 8 columns and storey near a mouth.")]
        [Range(0f, 1f)]
        public float DriftChance = .5f;

        [Tooltip("The voxel of the column fields on the floors of volcanic caves.")]
        public Voxel ColumnBlock;

        [Tooltip("The dressing's patch noise above which a volcanic floor is a column field.")]
        [Range(-1f, 1f)]
        public float ColumnPatchMin = .35f;

        [Tooltip("The voxel in the hollows of volcanic floors.")]
        public Voxel AshBlock;

        [Tooltip("The dressing's patch noise above which a hollow holds ash.")]
        [Range(-1f, 1f)]
        public float AshPatchMin = -.25f;

        [Tooltip("The soil the roots of a tree over a mossy cave turn the ground into, down to the cave's ceiling.")]
        public Voxel RootSoil;

        [Tooltip("The roots of such a tree under the cave's ceiling: the piece between the first and the last one.")]
        public Voxel Roots;

        [Tooltip("The first piece of roots longer than one voxel, at the ceiling; empty: as between.")]
        public Voxel RootsBase;

        [Tooltip("The last piece of the roots, the only one of roots one voxel long; empty: as between.")]
        public Voxel RootsTip;

        [Tooltip("The rock of the dolines' ribs, rims and shafts.")]
        public Voxel DolineRock;

        [Tooltip("The pale rock on the walls, the floor and the roof of a crystal cave.")]
        public Voxel CrystalLining;

        [Tooltip("The voxel of a crystal cave's beams and of the patches in its lining.")]
        public Voxel Crystal;

        [Tooltip("The clusters on its lining and beams.")]
        public Voxel CrystalCluster;

        [Tooltip("The ground and the life of the surf caves, blue holes and grottos.")]
        public SeaCaveDressSettings SeaCaves = new();
    }

    /// <summary>The voxels of the shaped sea caves (<see cref="SeaCaveDress" />); an empty field leaves its part out.</summary>
    [Serializable]
    public class SeaCaveDressSettings{
        [Tooltip("The beach of the surf caves; the sand also lies in the halls under the sea.")]
        public Voxel Gravel, Sand;

        [Tooltip("The coral rock on the rims and upper ledges of the blue holes and on the grottos' mounds, one voxel per colour (at most 4).")]
        public List<Voxel> CoralBlocks = new();

        [Tooltip("The corals that stand on it, in the same order.")]
        public List<Voxel> CoralBranches = new(), CoralFans = new();

        [Tooltip("The corals on the walls beside it, in the same order.")]
        public List<Voxel> CoralWallFans = new();

        public Voxel Sponge, TubeSponge;

        [Tooltip("The seagrass in the light under a grotto's opening, low to high (at most 4).")]
        public List<Voxel> Seagrass = new();

        [Tooltip("The sea pickles in the dark of the halls, few to many (at most 4).")]
        public List<Voxel> Pickles = new();

        /// <summary>The most voxels one of the lists can hold; the job reads no more.</summary>
        internal const int MaxVoxels = 4;

        internal IEnumerable<(string name, List<Voxel> voxels)> Lists(){
            yield return (nameof(CoralBlocks), CoralBlocks);
            yield return (nameof(CoralBranches), CoralBranches);
            yield return (nameof(CoralFans), CoralFans);
            yield return (nameof(CoralWallFans), CoralWallFans);
            yield return (nameof(Seagrass), Seagrass);
            yield return (nameof(Pickles), Pickles);
        }
    }
}
