using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Geology;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     Floor pools, after the aquifer: water dug into cave and canyon floors and filled flush with the floor, so it
    ///     rests on rock and only its surface is open.
    ///     <list type="bullet">
    ///         <item>
    ///             Candidates: each world cell of <see cref="Cell" />² columns holds a small one with
    ///             <see cref="CaveConfig.FloorPoolChance" /> (3–7 wide, 1–2 deep), its centre placed so the pool and its rim
    ///             stay inside the cell; each chunk holds a large one with <see cref="CaveConfig.FloorPoolLargeChance" />
    ///             (8–14 wide, 2–3 deep) that tries <see cref="LargeTries" /> centres in the chunk. The large one goes
    ///             first; a small one cannot overlap its water.
    ///         </item>
    ///         <item>
    ///             Surface: the highest floor of the centre column (terrain under carved air) where the pool fits, with its
    ///             deepest water at or above <see cref="CaveConfig.FloorPoolMinY" />.
    ///         </item>
    ///         <item>
    ///             Fit: the water follows the floor within a jagged disc. A disc column whose floor rises above the
    ///             surface stays terrain; every other one has carved air above the surface, only terrain or carved air in
    ///             its water (where the floor dips, the water fills the air) and terrain under it. At least half the disc
    ///             holds water. Every rim column and raised disc column is terrain from the surface down to the bed under
    ///             the deepest water.
    ///         </item>
    ///     </list>
    ///     A candidate's square lies wholly inside every chunk that holds it, so the pools need no neighbour and match
    ///     across seams.
    ///     <para>
    ///         With the cave dressing (§10.19, DEC-581) a pool takes the cave biome of its surface voxel: a mossy one is
    ///         shallower (1 deep, a large one 2) and each cell holds a second small candidate with
    ///         <see cref="CaveConfig.MossyPoolChance" /> that is kept only in a mossy cave, so mossy caves hold about twice the
    ///         pools. Every pool is recorded (<see cref="Pool" />) for the dressing's rows per biome.
    ///     </para>
    /// </summary>
    internal static unsafe class FloorPoolPass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Side of a candidate's cell, in columns.</summary>
        public const int Cell = 16;

        /// <summary>Width and depth ranges of small and large pools, in blocks (inclusive).</summary>
        public const int SmallWidthMin = 3, SmallWidthMax = 7, SmallDepthMin = 1, SmallDepthMax = 2;

        public const int LargeWidthMin = 8, LargeWidthMax = 14, LargeDepthMin = 2, LargeDepthMax = 3;

        /// <summary>The radius of a 4-wide pool with the cave dressing: 3 × 3 columns, each corner with about every second one.</summary>
        public const float UnevenRadius = 1.6f;

        /// <summary>The largest reach of a pool from its centre column: its radius and the rim.</summary>
        public const int MaxReach = 8;

        /// <summary>Positions a large candidate tries in its chunk before it gives up.</summary>
        public const int LargeTries = 8;

        /// <summary>Pools a chunk records: one large, and two small per 16 × 16 cell.</summary>
        public const int MaxPools = 16;

        /// <summary>A pool dug in the chunk: its centre column and surface y (chunk-local), its shape and its cave biome.</summary>
        public struct Pool{
            public int X, Y, Z;
            public float Radius;
            public int Reach, Depth;
            public uint Id;
            public byte Biome;

            /// <summary>The pool's depth at column offset (dx, dz) from its centre: 0 outside its disc.</summary>
            public readonly int DepthAt(int dx, int dz, uint seed){
                return FloorPoolPass.DepthAt(dx, dz, Radius, Depth, Id, seed);
            }

            /// <summary>Whether column offset (dx, dz) is the pool's rim.</summary>
            public readonly bool IsRim(int dx, int dz, uint seed){
                return DepthAt(dx, dz, seed) == 0 && Near(dx, dz, Radius, Depth, Id, seed);
            }
        }

        internal static void Run(in CaveConfig caves, uint seed, int2 chunk, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (!caves.FloorPools) return;
            // A large candidate per chunk first (it needs a wide basin, so it tries several positions), then a small one
            // per 16 × 16 cell; a small pool cannot overlap the large one, whose water is no longer terrain or air.
            if (Hash.Hash01(chunk.x >> 5, chunk.y >> 5, seed, HashSalts.FloorPool ^ 0x3C6EF372u) < caves.FloorPoolLargeChance){
                uint id = Hash.Hash32(chunk.x >> 5, chunk.y >> 5, seed, HashSalts.FloorPool ^ 0xA54FF53Au);
                Candidate(caves, seed, chunk, int2.zero, N, id, true, LargeTries, false, ref b, ref counters);
            }

            for (int cz = 0; cz < N / Cell; cz++)
            for (int cx = 0; cx < N / Cell; cx++){
                int2 cell = (chunk >> 4) + new int2(cx, cz);
                if (Hash.Hash01(cell.x, cell.y, seed, HashSalts.FloorPool) < caves.FloorPoolChance){
                    uint id = Hash.Hash32(cell.x, cell.y, seed, HashSalts.FloorPool ^ 0x9E3779B9u);
                    Candidate(caves, seed, chunk, new int2(cx, cz) * Cell, Cell, id, false, 1, false, ref b, ref counters);
                }

                // DEC-581: a second small candidate that only a mossy cave keeps.
                if (caves.Dressing && Hash.Hash01(cell.x, cell.y, seed, HashSalts.FloorPool ^ 0x5BD1E995u) < caves.MossyPoolChance){
                    uint id = Hash.Hash32(cell.x, cell.y, seed, HashSalts.FloorPool ^ 0x1B873593u);
                    Candidate(caves, seed, chunk, new int2(cx, cz) * Cell, Cell, id, false, 1, true, ref b, ref counters);
                }
            }
        }

        /// <summary>
        ///     One candidate in the square of <paramref name="side" /> columns at <paramref name="at" /> (chunk-local): its
        ///     size, then up to <paramref name="tries" /> centre columns with the pool and its rim inside the square; at each,
        ///     the highest floor that fits.
        /// </summary>
        private static void Candidate(in CaveConfig caves, uint seed, int2 chunk, int2 at, int side, uint id, bool large, int tries, bool mossyOnly,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            int2 widths = large ? new int2(LargeWidthMin, LargeWidthMax) : new int2(SmallWidthMin, SmallWidthMax);
            int2 depths = large ? new int2(LargeDepthMin, LargeDepthMax) : new int2(SmallDepthMin, SmallDepthMax);
            int width = widths.x + (int)(Roll(id, 1, seed) * (widths.y - widths.x + 1));
            int rolled = depths.x + (int)(Roll(id, 2, seed) * (depths.y - depths.x + 1));
            float radius = .5f * width;
            int reach = (int)math.ceil(radius) + 1;
            // DEC-946: the jagged disc of a 4-wide pool is always the full 3 × 3 square; with a little less radius it loses corners.
            if (caves.Dressing && width == 4) radius = UnevenRadius;
            int span = side - 2 * reach;
            counters.Caves.PoolCandidates++;
            // The deepest water voxel (y − depth + 1) at or above the lowest y, the bed above the floor.
            // A deep ravine has its own water, a crystal cave none, and a surf cave's back stays a beach.
            bool near = HighlightDress.Near(ref b, chunk, 0, out HighlightShapes.Space highlight);
            int lowest = math.max(caves.FloorPoolMinY + rolled - 1, CavePass.FloorY + rolled + 1);
            for (int t = 0; t < tries; t++){
                int px = at.x + reach + (int)(Roll(id, 3 + 2 * t, seed) * span), pz = at.y + reach + (int)(Roll(id, 4 + 2 * t, seed) * span);
                byte* centre = b.Solid + (px * N + pz) * H;
                for (int y = H - 2; y >= lowest; y--){
                    if (centre[y] != 1 || centre[y + 1] != 2) continue;
                    if (near && highlight.OwnFloor(chunk.x + px, y, chunk.y + pz) || SeaCavePass.OwnFloor(b, chunk.x + px, y, chunk.y + pz)) continue;
                    int depth = rolled;
                    CaveBiome biome = CaveBiome.Stone;
                    if (caves.Dressing){
                        biome = CaveDressing.BiomeAt(chunk, new int3(px, y, pz), seed, ref b);
                        if (mossyOnly && biome != CaveBiome.Mossy) continue;
                        if (biome == CaveBiome.Mossy) depth = math.min(depth, large ? 2 : 1);
                    }

                    if (!Fits(px, pz, y, radius, reach, depth, id, seed, ref b)) continue;
                    Dig(chunk, px, pz, y, radius, reach, depth, id, seed, ref b, ref counters);
                    counters.Caves.Pools++;
                    counters.Caves.CountPool(biome);
                    if (large) counters.Caves.LargePools++;
                    if (b.PoolCount < MaxPools)
                        b.Pools[b.PoolCount++] = new Pool{ X = px, Y = y, Z = pz, Radius = radius, Reach = reach, Depth = depth, Id = id, Biome = (byte)biome };
                    return;
                }
            }
        }

        /// <summary>The pool's depth at column offset (dx, dz) from the centre: 0 outside its jagged disc.</summary>
        internal static int DepthAt(int dx, int dz, float radius, int depth, uint id, uint seed){
            float d2 = dx * dx + dz * dz;
            // The rim wanders inwards by up to a quarter of the radius, per column.
            float r = radius * (.75f + .25f * Hash.Hash01((int)id + dx, dz, seed, HashSalts.FloorPool ^ 0x27D4EB2Fu));
            if (d2 > r * r) return 0;
            return math.max(1, (int)math.round(depth * (1f - d2 / (radius * radius + 1f))));
        }

        private static bool Fits(int px, int pz, int y, float radius, int reach, int depth, uint id, uint seed, ref DensityChunkBuffers b){
            int wet = 0, disc = 0;
            for (int dx = -reach; dx <= reach; dx++)
            for (int dz = -reach; dz <= reach; dz++){
                int k = DepthAt(dx, dz, radius, depth, id, seed);
                bool rim = k == 0 && Near(dx, dz, radius, depth, id, seed);
                if (k == 0 && !rim) continue;
                byte* column = b.Solid + ((px + dx) * N + pz + dz) * H;
                if (k > 0) disc++;
                // A disc column whose floor rises above the surface stays terrain and holds the water like the rim.
                if (k == 0 || column[y + 1] == 1){
                    // The rim holds the water: terrain from the surface down to the deepest bed.
                    for (int yy = y - depth; yy <= y; yy++)
                        if (column[yy] != 1)
                            return false;
                    continue;
                }

                // A disc column: open above the surface, terrain or carved air in the water, a terrain bed under it.
                if (column[y + 1] != 2 || column[y - k] != 1) return false;
                for (int yy = y - k + 1; yy <= y; yy++)
                    if (column[yy] != 1 && column[yy] != 2)
                        return false;
                wet++;
            }

            // The water follows the floor, but at least half the disc holds it, so the pool keeps its size class.
            return wet > 0 && 2 * wet >= disc;
        }

        /// <summary>Whether column offset (dx, dz) lies outside the disc beside one of its columns: the rim.</summary>
        internal static bool Near(int dx, int dz, float radius, int depth, uint id, uint seed){
            for (int ex = -1; ex <= 1; ex++)
            for (int ez = -1; ez <= 1; ez++)
                if ((ex != 0 || ez != 0) && DepthAt(dx + ex, dz + ez, radius, depth, id, seed) > 0)
                    return true;
            return false;
        }

        private static void Dig(int2 chunk, int px, int pz, int y, float radius, int reach, int depth, uint id, uint seed, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters){
            for (int dx = -reach; dx <= reach; dx++)
            for (int dz = -reach; dz <= reach; dz++){
                int k = DepthAt(dx, dz, radius, depth, id, seed);
                if (k == 0) continue;
                int x = px + dx, z = pz + dz;
                byte* column = b.Solid + (x * N + z) * H;
                if (column[y + 1] == 1) continue;
                for (int yy = y - k + 1; yy <= y; yy++){
                    b.TrackCarve(x, yy, z, column[yy], CavePass.Flooded);
                    column[yy] = CavePass.Flooded;
                }

                counters.Caves.PoolVoxels += k;
                b.CutCells[(z >> 2) * DensityLayout.CellColumns + (x >> 2)] = 1;
            }
        }

        private static float Roll(uint id, int i, uint seed){
            return Hash.Hash01((int)id, i, seed, HashSalts.FloorPool);
        }
    }
}
