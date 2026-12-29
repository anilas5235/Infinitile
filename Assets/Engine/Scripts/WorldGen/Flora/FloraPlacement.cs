using System.Runtime.CompilerServices;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Flora{
    /// <summary>
    ///     The rolls and rules of the flora decision, pure functions of (x, z, seed, config); <c>FloraPass</c> puts them together
    ///     with the conditions of the ground.
    ///     <list type="number">
    ///         <item>
    ///             Species: the rule whose cumulative interval holds Hash01(<see cref="HashSalts.FloraSpecies" />); none →
    ///             no plant. A rule with a density noise has the probability p · lerp(1, m, k) at the column, with the
    ///             noise factor m (<see cref="DensityFactor(int,int,int,in WorldGenConfig)" />); when these sum above 1 they are scaled to a sum of 1.
    ///         </item>
    ///         <item>
    ///             Multi-block species: every candidate has a spacing radius (<see cref="SpacingRadius" />). A column is an anchor
    ///             if no candidate at distance ≤ max(r_a, r_b) has a higher <see cref="HashSalts.TreePriority" /> hash; otherwise
    ///             it carries no plant.
    ///         </item>
    ///     </list>
    /// </summary>
    public static class FloraPlacement{
        /// <summary>
        ///     The species roll: the rule of <paramref name="def" /> whose interval holds
        ///     <paramref name="u" /> (Hash01 with <see cref="HashSalts.FloraSpecies" />), or -1. Away from the
        ///     <paramref name="shore" /> the biome's shore rules (<c>BiomeDef.floraShoreRules</c>) stay out of the roll.
        /// </summary>
        public static int PickRule(int x, int z, float u, in Biome.BiomeDef def, in WorldGenConfig cfg, bool shore = true){
            if (def.floraRuleCount == 0) return -1;
            if (def.floraDensity != 0) return DenseRule(x, z, u, def, cfg, shore);
            int end = def.floraRuleStart + def.floraRuleCount;
            for (int r = def.floraRuleStart; r < end; r++){
                FloraRuleDef candidate = cfg.FloraRules[r];
                if (u >= candidate.CumulativeStart && u < candidate.CumulativeEnd) return r;
            }

            return -1;
        }

        /// <summary>
        ///     The rule of a biome with density noise whose interval holds <paramref name="u" />, or -1: the intervals
        ///     follow from the column's probabilities p' = p · lerp(1, m, k), scaled to a sum of 1 when they exceed it.
        ///     Each density noise is evaluated at most once. A separate method, so the even roll stays small.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int DenseRule(int x, int z, float u, in Biome.BiomeDef def, in WorldGenConfig cfg, bool shore = true){
            float4 factor = 1f;
            int evaluated = 0;
            return DenseRule(x, z, u, def, cfg, ref factor, ref evaluated, shore);
        }

        /// <summary>
        ///     <see cref="DenseRule(int,int,float,in Biome.BiomeDef,in WorldGenConfig,bool)" /> with the noise factors
        ///     evaluated so far (bit i of <paramref name="evaluated" />: noise i is in <paramref name="factor" />), so
        ///     several biomes share them. Not inlined, so the roll and the pre-filter run the same code and get the
        ///     same floats.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int DenseRule(int x, int z, float u, in Biome.BiomeDef def, in WorldGenConfig cfg,
            ref float4 factor, ref int evaluated, bool shore = true){
            int start = def.floraRuleStart, end = def.floraRuleStart + def.floraRuleCount - (shore ? 0 : def.floraShoreRules);
            for (int r = start; r < end; r++){
                FloraRuleDef d = cfg.FloraRules[r];
                if (!(d.Influence > 0f) || (evaluated & (1 << d.DensityNoise)) != 0) continue;
                factor[d.DensityNoise] = DensityFactor(x, z, d.DensityNoise, cfg);
                evaluated |= 1 << d.DensityNoise;
            }

            return DenseRule(x, z, u, def, cfg, factor, true, shore);
        }

        /// <summary>
        ///     <see cref="DenseRule(int,int,float,in Biome.BiomeDef,in WorldGenConfig,bool)" /> with the factors of all noises the rules
        ///     read. Without <paramref name="mayExceed" /> the probabilities cannot sum to more than 1, whatever the factors, and
        ///     their sum is not taken.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static int DenseRule(int x, int z, float u, in Biome.BiomeDef def, in WorldGenConfig cfg, float4 factor, bool mayExceed, bool shore){
            int start = def.floraRuleStart, end = def.floraRuleStart + def.floraRuleCount - (shore ? 0 : def.floraShoreRules);
            float total = 0f;
            for (int r = start; r < end && mayExceed; r++) total += ColumnProbability(cfg.FloraRules[r], factor, x, z, cfg.Seed);
            float scale = total > 1f ? 1f / total : 1f;
            float cumulative = 0f;
            for (int r = start; r < end; r++){
                cumulative += ColumnProbability(cfg.FloraRules[r], factor, x, z, cfg.Seed);
                if (u < cumulative * scale) return r;
            }

            return -1;
        }

        /// <summary>
        ///     Group cells (<see cref="FloraRuleDef.GroupCell" />): side of the patch of a cell the plants stand in, and the
        ///     least gap between the patches of two cells. The patch is a square without its corners, so no two of its columns
        ///     lie further apart than the largest template spacing (5) and it holds one group.
        /// </summary>
        internal const int GroupPatch = 5, GroupGap = 11, GroupSlope = 3;

        /// <summary>
        ///     World column <paramref name="p" /> lies in the patch of a group cell of <paramref name="cell" /> blocks:
        ///     <see cref="GroupPatch" /> columns wide, at least <see cref="GroupGap" /> columns from the next one's. The cells lie
        ///     in rows that rise by <see cref="GroupSlope" /> sixteenths, each shifted along x by a hash of its own, so neither a
        ///     grid nor a band without patches shows along a straight bank. Rows stand 3 further apart than the cells of one,
        ///     which is what the slope takes away between two patches.
        /// </summary>
        internal static bool InGroupPatch(int2 p, int cell, uint seed){
            cell = math.max(cell, GroupPatch + GroupGap);
            int rows = cell + GroupSlope;
            // The patch's own height comes from its first column, at most one below this column's.
            int row = (int)math.floor((float)(p.y - (p.x * GroupSlope >> 4) + 1) / rows);
            int shift = (int)(Hash.Hash32(row, cell, seed, HashSalts.FloraGroupCell) % (uint)cell);
            int along = (int)math.floor((float)(p.x + shift) / cell);
            uint h = Hash.Hash32(along, row, seed, HashSalts.FloraGroupCell), room = (uint)(cell - GroupPatch - GroupGap + 1);
            int x = along * cell - shift + (int)((h & 0xFFFF) % room);
            int2 o = p - new int2(x, row * rows + (x * GroupSlope >> 4) + (int)((h >> 16) % room));
            if (!math.all(o >= 0 & o < GroupPatch)) return false;
            return !math.all(o == 0 | o == GroupPatch - 1);
        }

        /// <summary>The rule's probability in column (x, z): 0 outside the patch of its group cell and below its density minimum.</summary>
        private static float ColumnProbability(in FloraRuleDef d, float4 factor, int x, int z, uint seed){
            if (d.GroupCell > 0 && !InGroupPatch(new int2(x, z), d.GroupCell, seed)) return 0f;
            if (!(d.Influence > 0f)) return d.Probability;
            float m = factor[d.DensityNoise];
            return m < d.DensityMin ? 0f : d.Probability * math.lerp(1f, m, d.Influence);
        }

        /// <summary>
        ///     Factor m of density noise <paramref name="noise" /> at the column: clamp(1 + c · D, 0, 2) for the simplex
        ///     noise D in −1…1 and the noise's contrast c. Symmetric around 1, so its mean is 1 and the long-run density
        ///     of a rule stays its probability.
        /// </summary>
        public static float DensityFactor(int x, int z, int noise, in WorldGenConfig cfg){
            return DensityFactor(x, z, cfg.Seed, noise, cfg.FloraDensityWavelength[noise], cfg.FloraDensityContrast[noise]);
        }

        /// <summary><see cref="DensityFactor(int,int,int,in WorldGenConfig)" /> from the noise's settings alone.</summary>
        public static float DensityFactor(int x, int z, uint seed, int noise, float wavelength, float contrast){
            float d = SeededSimplex.Noise(new float2(x, z) / wavelength, seed, HashSalts.FloraDensity(noise));
            return math.clamp(1f + contrast * d, 0f, 2f);
        }

        /// <summary><see cref="DensityFactor(int,int,uint,int,float,float)" /> at the four columns (x, z) … (x, z + 3), the same bits.</summary>
        internal static float4 DensityFactor4(int x, int z, uint seed, int noise, float wavelength, float contrast){
            float4 d = SimplexLanes.Noise2((float4)(float)x / wavelength, (float4)(z + new int4(0, 1, 2, 3)) / wavelength, seed, HashSalts.FloraDensity(noise));
            return math.clamp(1f + contrast * d, 0f, 2f);
        }

        /// <summary>True when the rule <paramref name="rule" /> exists and is a multi-block species.</summary>
        public static bool IsMultiBlock(int rule, in WorldGenConfig cfg){
            return rule >= 0 && cfg.FloraRules[rule].MultiBlock != 0;
        }

        /// <summary>Anchor priority of a column.</summary>
        public static uint Priority(int x, int z, in WorldGenConfig cfg){
            return Hash.Hash32(x, z, cfg.Seed, HashSalts.TreePriority);
        }

        /// <summary>
        ///     Strict total order of candidates: higher priority wins; equal hashes go to the lower (x, z). So of two
        ///     conflicting candidates exactly one outranks the other and at most one becomes an anchor.
        /// </summary>
        public static bool Outranks(int2 a, uint priorityA, int2 b, uint priorityB){
            if (priorityA != priorityB) return priorityA > priorityB;
            return a.x < b.x || a.x == b.x && a.y < b.y;
        }

        /// <summary>True for the offsets of the r_tree disc around a column (dx² + dz² ≤ r², the column excluded).</summary>
        public static bool InSpacingDisc(int dx, int dz, int radius){
            return (dx != 0 || dz != 0) && dx * dx + dz * dz <= radius * radius;
        }

        /// <summary>Two candidates with spacing radii ra and rb at squared distance d² conflict when d ≤ max(ra, rb).</summary>
        public static bool Conflict(int distanceSq, int radiusA, int radiusB){
            int r = math.max(radiusA, radiusB);
            return distanceSq <= r * r;
        }

        /// <summary>The tree variant (index into <c>cfg.TreeVariants</c>) of a candidate of rule <paramref name="rule" />, -1 for other species.</summary>
        public static int Variant(int x, int z, int rule, in WorldGenConfig cfg){
            int tree = cfg.FloraRules[rule].Tree;
            return tree < 0 ? -1 : TreeShape.PickVariant(x, z, cfg, tree);
        }

        /// <summary>Spacing radius of a multi-block candidate: its template set's, its tree variant's, or r_tree for structures and stacks.</summary>
        public static int SpacingRadius(int x, int z, int rule, in WorldGenConfig cfg){
            int set = cfg.FloraRules[rule].TemplateSet;
            if (set >= 0) return cfg.Templates.Sets[set].Spacing;
            int variant = Variant(x, z, rule, cfg);
            return variant < 0 ? cfg.TreeSpacingRadius : cfg.TreeVariants[variant].SpacingRadius;
        }

        /// <summary>
        ///     The highest voxel of the multi-block plant of rule <paramref name="rule" /> anchored at (x, z), above the
        ///     block over the anchor's top block: a tree's <see cref="TreeShape.TopOffset" />, a structure's highest
        ///     voxel, a stack's rolled height − 1.
        /// </summary>
        public static int TopOffset(int x, int z, int rule, in WorldGenConfig cfg){
            FloraRuleDef d = cfg.FloraRules[rule];
            int top;
            if (d.TemplateSet >= 0)
                top = TemplateShape.TopOffset(TemplateShape.Pick(x, z, cfg.Seed, cfg.Templates.Sets[d.TemplateSet], cfg.Templates), cfg.Templates);
            else if (d.Tree >= 0){
                int variant = TreeShape.PickVariant(x, z, cfg, d.Tree);
                TreeVariantDef v = cfg.TreeVariants[variant];
                top = TreeShape.TopOffset(x, z, TreeShape.Roll(x, z, cfg.Seed, variant, v), v, cfg.Seed);
            }
            else if (d.Structure >= 0){
                FloraStructureDef structure = cfg.FloraStructures[d.Structure];
                top = 0;
                for (int i = structure.Start; i < structure.Start + structure.Count; i++)
                    top = math.max(top, cfg.FloraVoxels[i].Offset.y);
            }
            else top = StackHeight(x, z, cfg, d) - 1;

            return top;
        }

        /// <summary>Height of a stacked voxel species at its anchor, in [MinStackHeight, MaxStackHeight].</summary>
        public static int StackHeight(int x, int z, in WorldGenConfig cfg, in FloraRuleDef d){
            int span = math.max(d.MaxStackHeight - d.MinStackHeight, 0) + 1;
            return d.MinStackHeight + (int)(Hash.Hash32(x, z, cfg.Seed, HashSalts.FloraStackHeight) % (uint)span);
        }

        /// <summary>
        ///     Height of a water-plant stack at column (x, z) with <paramref name="room" /> voxels of water it may fill: half
        ///     to all of the room, so the tops vary instead of meeting under the surface, within the rule's stack range and
        ///     never above the room.
        /// </summary>
        public static int InWaterStackHeight(int x, int z, in WorldGenConfig cfg, in FloraRuleDef d, int room){
            if (room < 1) return room;
            float share = 0.5f + 0.5f * Hash.Hash01(x, z, cfg.Seed, HashSalts.FloraStackHeight);
            int height = (int)math.ceil(room * share);
            return math.min(math.clamp(height, d.MinStackHeight, math.max(d.MinStackHeight, d.MaxStackHeight)), room);
        }
    }
}
