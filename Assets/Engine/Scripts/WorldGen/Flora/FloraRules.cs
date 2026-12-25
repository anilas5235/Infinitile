using System;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.WorldGen.Flora{
    /// <summary>One palette swap of a <see cref="FloraRule.TemplateSet" />: every <see cref="From" /> voxel of the set becomes <see cref="To" />.</summary>
    [Serializable]
    public struct TemplateSwap{
        public VoxelConfig.Data.Voxel.Voxel From;
        public VoxelConfig.Data.Voxel.Voxel To;
    }

    /// <summary>
    ///     One flora rule of a biome: a species (single voxel, a stack of one voxel, a hand-made multi-block
    ///     structure or a parametric tree), its probability per column and placement conditions. The Burst mirror is
    ///     <see cref="FloraRuleDef" />; <see cref="FloraPlacement" /> evaluates it.
    /// </summary>
    [Serializable]
    public class FloraRule{
        [Tooltip("Single-voxel species (grass, flowers, mushrooms, rocks, cactus). Set exactly one of the three species fields.")]
        public VoxelConfig.Data.Voxel.Voxel SpeciesVoxel;

        [Tooltip("Hand-made multi-block species. Set exactly one of the three species fields.")]
        public VoxelStructure SpeciesStructure;

        [Tooltip("Parametric tree species with variants. Set exactly one of the three species fields.")]
        public TreeSpecies SpeciesTree;

        [Tooltip("Optional template set (a <name>.set.json file under Resources/VoxelDataPackages/<package>/Templates). The density generator places its templates instead of the species above; the v1 generator keeps the species.")]
        public TextAsset TemplateSet;

        [Tooltip("Voxels of the template set this rule replaces (for example oak leaves with autumn leaves), so one set serves several looks. Orientation suffixes carry over.")]
        public TemplateSwap[] TemplateSwaps;

        [Tooltip("Probability per column that this species is rolled, in [0,1]. The rules of one biome are cumulative.")]
        [Range(0f, 1f)]
        public float Probability = 0.05f;

        [Tooltip("When true, the plant is suppressed if the column's surface source biome differs from its flora source biome.")]
        public bool RequiresSurfaceFromSameBiome;

        [Tooltip("When true, the plant grows only on beach columns; rules without it never grow there.")]
        public bool RequiresBeachGround;

        [Tooltip("Minimum height of the top block's upper face above the water surface, in blocks (default 1). Negative: the plant may stand in water that many blocks deep (-2 = up to two blocks of water above its ground); a single-block plant then sits on the water surface, a trunk or stone replaces the water.")]
        public int MinHeightAboveWater = 1;

        [Tooltip("When true, the plant grows only on columns under water (as deep as a negative MinHeightAboveWater allows); rules without it grow on land and, with a negative minimum, in water.")]
        public bool RequiresWaterGround;

        [Tooltip("When true, the plant grows only below the tree line (WorldGenSettings tree line). For trees and bushes; grass and rocks continue higher.")]
        public bool StopsAtTreeLine;

        [Tooltip("When true, the plant never grows on a snow-covered column or on bare stone (ground of a biome whose top block is its stone block).")]
        public bool RequiresSoil;

        [Tooltip("Density generator: the plant thins out over this many blocks under the column's tree line, from its full probability down to none at the line (0 = no thinning).")]
        [Min(0)]
        public int TreeLineFade;

        [Tooltip("Density generator: the plant grows only within this many blocks under the column's tree line (0 = at any height), e.g. low bushes right below the line.")]
        [Min(0)]
        public int TreeLineBand;

        [Tooltip("Density generator: a height the line of the fade and the band never lies above, moved by the tree-line wobble as the surface rules move it (0 = the tree line alone). Mountain meadows end at 200, so its trees thin out and its krummholz grows under the meadow edge.")]
        [Min(0)]
        public int TreeLineCeiling;

        [Tooltip("Density generator: the plant grows only where the column's temperature (the one the tree line reads) lies in [x, y). Both 0 = any temperature.")]
        public Vector2 TemperatureRange;

        [Tooltip("Density generator: the plant grows only in the foot belt, in front of a steep rise of the massifs. A belt rule beside a rule of the same species makes that species denser there.")]
        public bool OnlyInFootBelt;

        [Tooltip("Density generator: the plant grows only on banks: within a few blocks of water and at most 2 blocks above its surface (with a negative MinHeightAboveWater also in the shallows). Reeds, tall grass and trees along rivers and lakes.")]
        public bool RequiresBankGround;

        [Tooltip("Density generator: the plant grows only near lakes and wide rivers, not near narrow ones. Use it together with bank ground.")]
        public bool OnlyAtWideWater;

        [Tooltip("Density generator, together with bank ground: the plant grows at most this many blocks from the line between land and water, on either side of it (0 = no limit). For single reeds in the shallows that do not run out into a flat lake. Values above 8 count as 8.")]
        [Range(0, MaxShoreDistanceLimit)]
        public int MaxShoreDistance;

        /// <summary>The largest <see cref="MaxShoreDistance" />; every column within it is read.</summary>
        public const int MaxShoreDistanceLimit = 8;

        [Tooltip("Density generator: keeps the plants of this rule apart, for plants that come as whole groups. The world is cut into cells of this many blocks, and the plant grows only in one patch per cell, 5 blocks wide and at least 11 blocks from the next patch. 0 = everywhere. Values below 16 count as 16; larger = rarer.")]
        [Min(0)]
        public int GroupCell;

        [Tooltip("Density noise whose groves and clearings this rule follows (WorldGenSettings flora density).")]
        public FloraDensity DensityNoise;

        [Tooltip("How strongly the density noise modulates the probability: 0 = evenly spread, 1 = from none in clearings to twice the probability in groves. The long-run density stays the probability.")]
        [Range(0f, 1f)]
        public float DensityInfluence;

        [Tooltip("With a density influence above 0: the plant grows only where the density noise factor (0 in clearings, 1 on average, 2 in groves) reaches this value, so siblings with rising minimums fill the cores of the patches.")]
        [Range(0f, 2f)]
        public float DensityMin;

        [Tooltip("SpeciesVoxel only: the voxel is stacked this many blocks high at least (e.g. a cactus 1–3 high).")]
        [Min(1)]
        public int MinStackHeight = 1;

        [Tooltip("SpeciesVoxel only: the voxel is stacked at most this many blocks high. Above 1 the species is multi-block (anchor spacing applies), except for a plant that lives only in water.")]
        [Min(1)]
        public int MaxStackHeight = 1;

        [Tooltip("SpeciesVoxel stacks only: the voxel on top of the stack (kelp's top); empty: the species voxel all the way up.")]
        public VoxelConfig.Data.Voxel.Voxel StackTopVoxel;

        [Tooltip("Density generator, SpeciesVoxel only: the lower part of the plant's tall form (tall reeds). In water the tall form stands on the floor and reaches 1 or 2 blocks above the surface; right at the water about a third of the plants are 2 blocks tall. Empty: the plant has no tall form.")]
        public VoxelConfig.Data.Voxel.Voxel TallVoxel;

        [Tooltip("The top part of the tall form.")]
        public VoxelConfig.Data.Voxel.Voxel TallTopVoxel;

        /// <summary>
        ///     The species lives only in water (<c>Voxel.onlyInLiquid</c>): it stands on the floor under the water, as its
        ///     in-water form, and a stack ends at least one water voxel below the surface.
        /// </summary>
        public bool InWater => SpeciesVoxel != null && SpeciesVoxel.onlyInLiquid;

        /// <summary>True when the rule names exactly one species (a tree needs at least one variant).</summary>
        public bool IsValid => (SpeciesVoxel != null ? 1 : 0) + (SpeciesStructure != null ? 1 : 0) + (SpeciesTree != null ? 1 : 0) == 1 &&
                               (SpeciesTree == null || SpeciesTree.Variants is{ Count: > 0 });

        /// <summary>Trees, structures and stacks higher than one block take part in the anchor spacing.</summary>
        public bool IsMultiBlock => SpeciesStructure != null || SpeciesTree != null || math.max(MinStackHeight, MaxStackHeight) > 1 && !InWater;
    }

    /// <summary>
    ///     The low-frequency density noises of the flora (<c>WorldGenSettings</c>): each rule follows one of them, so
    ///     plants cluster into groves and patches instead of being spread like white noise.
    /// </summary>
    public enum FloraDensity{
        Trees,
        Undergrowth,
        Flowers,
        GroundDetails
    }

    /// <summary>
    ///     Burst mirror of a <see cref="FloraRule" />, stored flattened in <c>WorldGenConfig.FloraRules</c> and
    ///     addressed per biome by <c>BiomeDef.floraRuleStart/floraRuleCount</c>. The species roll picks the rule with
    ///     <see cref="CumulativeStart" /> ≤ u &lt; <see cref="CumulativeEnd" />; both bounds are computed once
    ///     by the config builder, so the roll and the multi-block pre-filter compare against the same floats. In a
    ///     biome with density noise (<c>BiomeDef.floraDensity</c>) the intervals are computed per column from
    ///     <see cref="Probability" /> instead (<see cref="FloraPlacement.RollRule" />), and the pre-filter computes the
    ///     same intervals.
    /// </summary>
    public struct FloraRuleDef{
        /// <summary>Species id (1-based index into the config's species table; 0 = none).</summary>
        public ushort Species;

        public float CumulativeStart;
        public float CumulativeEnd;

        /// <summary>Probability per column p ≥ 0 before the density noise.</summary>
        public float Probability;

        /// <summary>Index of the density noise (<see cref="FloraDensity" />).</summary>
        public byte DensityNoise;

        /// <summary>Influence k of the density noise in [0, 1]; 0 when the noise is off.</summary>
        public float Influence;

        /// <summary>With <see cref="Influence" /> above 0: the lowest density noise factor the rule grows at.</summary>
        public float DensityMin;

        /// <summary>1 when the plant needs surface source = flora source.</summary>
        public byte RequiresSurfaceFromSameBiome;

        /// <summary>1 when the plant grows only on beach columns; 0 when it never does.</summary>
        public byte BeachGround;

        /// <summary>1 for trees, structures and stacks above one block: anchor spacing applies.</summary>
        public byte MultiBlock;

        /// <summary>Smallest height of the top face above the water surface; negative = that many blocks of water above the ground.</summary>
        public int MinHeightAboveWater;

        /// <summary>1 when the plant grows only on columns under water.</summary>
        public byte WaterGround;

        /// <summary>1 when the plant grows only below the tree line.</summary>
        public byte TreeLine;

        /// <summary>1 when the plant grows neither on snow-covered columns nor on bare stone.</summary>
        public byte Soil;

        /// <summary>
        ///     The ground conditions the roll tests with one call: <see cref="CheckBeach" /> (<see cref="BeachGround" />),
        ///     <see cref="CheckTreeLine" /> (<see cref="TreeLine" />) and <see cref="CheckSoil" /> (<see cref="Soil" />).
        /// </summary>
        public byte GroundChecks;

        public const byte CheckBeach = 1, CheckTreeLine = 2, CheckSoil = 4;

        /// <summary>Blocks under the tree line over which the plant thins out to none (density generator); 0 none.</summary>
        public int TreeLineFade;

        /// <summary>The plant grows only within this many blocks under the tree line (density generator); 0 at any height.</summary>
        public int TreeLineBand;

        /// <summary>The line of the tree-line checks never lies above this y plus the tree-line wobble (density generator); 0 the tree line alone.</summary>
        public int TreeLineCeiling;

        /// <summary>The column temperature range [x, y) the plant grows in (density generator); used where <see cref="PositionChecks" /> has <see cref="CheckTemperature" />.</summary>
        public float2 TemperatureRange;

        /// <summary>
        ///     The density generator's position conditions, one bit each: <see cref="CheckFade" /> (<see cref="TreeLineFade" />),
        ///     <see cref="CheckBand" /> (<see cref="TreeLineBand" />), <see cref="CheckTemperature" />,
        ///     <see cref="CheckFootBelt" />, <see cref="CheckCeiling" /> (<see cref="TreeLineCeiling" />) <see cref="CheckBank" />, <see cref="CheckWideWater" /> and <see cref="CheckGroupCell" /> (<see cref="GroupCell" />). All are pure functions of the position, so every chunk decides a column alike.
        /// </summary>
        public byte PositionChecks;

        public const byte CheckFade = 1, CheckBand = 2, CheckTemperature = 4, CheckFootBelt = 8, CheckCeiling = 16, CheckBank = 32, CheckWideWater = 64, CheckGroupCell = 128;

        /// <summary>The plant grows only in one patch per cell of this many blocks (density generator); 0 everywhere.</summary>
        public int GroupCell;

        /// <summary>With <see cref="CheckBank" />: the plant grows at most this many blocks from the water's edge (density generator); 0 no limit.</summary>
        public int MaxShoreDistance;

        /// <summary>Index into <c>WorldGenConfig.FloraStructures</c>, or -1.</summary>
        public int Structure;

        /// <summary>Index into <c>WorldGenConfig.TreeSpecies</c>, or -1.</summary>
        public int Tree;

        /// <summary>Index into <c>WorldGenConfig.Templates.Sets</c>, or -1; the plant is a template plant and Tree and Structure are -1.</summary>
        public int TemplateSet;

        /// <summary>1 when the plant takes any solid ground (structures such as rocks, also as templates).</summary>
        public byte AnyGround;

        /// <summary>Voxel id of a voxel species; 0 for structures and trees (and without a registry).</summary>
        public ushort Voxel;

        /// <summary>Replace class of <see cref="Voxel" /> (<see cref="FloraVoxelClass" />).</summary>
        public byte VoxelClass;

        public int MinStackHeight;
        public int MaxStackHeight;

        /// <summary>Voxel id on top of a stack (0: <see cref="Voxel" /> all the way up).</summary>
        public ushort TopVoxel;

        /// <summary>
        ///     The tall form of a single-block plant: the lower part, its in-water form and the top (<see cref="FloraRule.TallVoxel" />);
        ///     all 0 for a plant without one.
        /// </summary>
        public ushort TallVoxel, TallWetVoxel, TallTopVoxel;

        /// <summary>1 when the species lives only in water: placed on the floor under the water, never above it.</summary>
        public byte InWater;

        /// <summary>Voxels the species' shape is drawn over, from its own voxel up (2 for a two-block-tall plant); at least 1.</summary>
        public byte DrawnHeight;
    }

    /// <summary>A structure species: a range of <c>WorldGenConfig.FloraVoxels</c> relative to its anchor.</summary>
    public struct FloraStructureDef{
        public int Start;
        public int Count;

        /// <summary>Largest |x| or |z| of any voxel offset: how far the structure reaches from its anchor column.</summary>
        public int Reach;
    }

    /// <summary>
    ///     One voxel of a flattened structure. <see cref="Offset" /> is relative to the first voxel above the anchor's
    ///     top block (the anchor's surface y + 1).
    /// </summary>
    public struct FloraVoxel{
        public int3 Offset;
        public ushort Voxel;

        /// <summary>Replace class (<see cref="FloraVoxelClass" />).</summary>
        public byte Class;
    }

    /// <summary>
    ///     Which voxels flora may overwrite: a flora voxel replaces an existing voxel only if the existing
    ///     voxel's class is lower. Air &lt; foliage (grass, flowers) &lt; leaves (transparent with collision) &lt; everything
    ///     else (terrain, water, logs, cactus). So leaves never cut into terrain, logs push leaves aside, and nothing
    ///     floods water. Overlapping trees are stamped in world order (x, then z), which makes the result the same in
    ///     every chunk that contains the voxel.
    /// </summary>
    public static class FloraVoxelClass{
        public const byte Air = 0;
        public const byte Foliage = 1;
        public const byte Leaves = 2;
        public const byte Solid = 3;

        /// <summary>
        ///     A template voxel that exists only in water: written in its in-water form, into water and nothing else. Only
        ///     template voxels carry it; a voxel id's own class stays <see cref="Foliage" />.
        /// </summary>
        public const byte InWater = 4;

        /// <summary>Class of a voxel from its mesh layer and collision flag.</summary>
        public static byte Of(VoxelConfig.Data.Mesh.MeshLayer layer, bool collision){
            return layer switch{
                VoxelConfig.Data.Mesh.MeshLayer.Air => Air,
                VoxelConfig.Data.Mesh.MeshLayer.Foliage => Foliage,
                VoxelConfig.Data.Mesh.MeshLayer.Transparent when collision => Leaves,
                _ => Solid
            };
        }
    }
}
