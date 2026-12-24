using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Geology;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The rimstone terraces of karst caves (§10.19, DEC-581) and the hot sinter pools of volcanic caves, a pool kind of its
    ///     own after the floor pools (they cannot dig into its dams): a chain of flat basins that steps down a sloping cave floor.
    ///     <list type="bullet">
    ///         <item>
    ///             Candidates: each world cell of <see cref="Cell" />² columns holds one with
    ///             <see cref="Caves.CaveConfig.RimstoneChance" />; it picks a direction along x or z and a start column, takes
    ///             the highest floor of that column (terrain under carved air) whose cave biome is karst (or volcanic, with a
    ///             <see cref="Caves.CaveConfig.SinterVoxel" />), and goes on only where the floor falls along its direction. Every
    ///             basin of the chain lies in that biome.
    ///         </item>
    ///         <item>
    ///             A basin is <see cref="WidthMin" />…<see cref="WidthMax" /> columns across and <see cref="LengthMin" />…
    ///             <see cref="LengthMax" /> along, less the ends of its rows: each row gives up to two columns to the rock at
    ///             either end, never the same in all rows, so no basin is a rectangle (DEC-946). Its water lies in the layer of
    ///             its lowest floor, one voxel deep: the rock over the water in its higher columns is cut away, so the basin
    ///             is sunk flat into the slope. Its rim (the
    ///             columns beside it) holds rock or a built rim at the water's level; only the downhill dam (and at most
    ///             <see cref="MaxSideBuilt" /> other rim voxels) is built, on rock right under the water's level and flush
    ///             with it. The next basin starts past the dam, at least one block lower.
    ///         </item>
    ///         <item>
    ///             Every water voxel is closed below and on its four sides by rock, rim or water, and the rock cut away over it
    ///             held no older water, lava or open sky beside it (DEC-949), checked basin by basin; a
    ///             basin that fails is undone and ends the chain. A karst chain of fewer than two basins is not kept; a hot pool
    ///             may stand alone.
    ///         </item>
    ///     </list>
    ///     A candidate lies wholly inside its cell, so the terraces need no neighbour and match across seams. The rims and the
    ///     basins' beds are recorded (<see cref="DensityChunkBuffers.RimVoxels" />, a sinter chain's with <see cref="SinterBit" />);
    ///     the dressing writes the rim voxel there. <see cref="RimGap" /> of the rock beside the water is left out, so the rim
    ///     breaks off here and there.
    /// </summary>
    internal static unsafe class RimstonePass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Side of a candidate's cell, in columns.</summary>
        public const int Cell = 16;

        /// <summary>A basin's size across (its rows are up to two columns shorter at either end) and along the chain, and the most basins of a chain.</summary>
        public const int WidthMin = 4, WidthMax = 6, LengthMin = 2, LengthMax = 3, MaxBasins = 5;

        /// <summary>
        ///     The most a basin's floor may rise over its lowest column, the most voxels a rim column builds, and the most rim
        ///     voxels a basin builds off its downhill dam: no basin stands as a tub on flat floor.
        /// </summary>
        public const int MaxCut = 3, MaxBuilt = 2, MaxSideBuilt = 2;

        /// <summary>The share of the natural rock beside a basin or a mossy pool that takes no rim voxel.</summary>
        public const float RimGap = .3f;

        /// <summary>Rim voxels a chunk records at most.</summary>
        public const int MaxRimVoxels = 2048;

        /// <summary>Layers of the working copy: from <see cref="Below" /> under the start floor up.</summary>
        private const int Layers = 32, Below = 24;

        /// <summary>Classes of the working copy beside <see cref="DensityChunkBuffers.Solid" />'s: a built rim voxel.</summary>
        private const byte Rim = 5;

        /// <summary>Set on a recorded voxel of a sinter chain (a volcanic cave's hot pools); the rest is the voxel's index.</summary>
        public const int SinterBit = 1 << 30;

        internal static void Run(in CaveConfig caves, uint seed, int2 chunk, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (!caves.Dressing || caves.RimstoneChance <= 0f || caves.RimstoneVoxel == 0 || !AnyKind(b.CaveBiomes, caves.SinterVoxel != 0)) return;
            for (int cz = 0; cz < N / Cell; cz++)
            for (int cx = 0; cx < N / Cell; cx++){
                int2 cell = (chunk >> 4) + new int2(cx, cz);
                if (Hash.Hash01(cell.x, cell.y, seed, HashSalts.Rimstone) >= caves.RimstoneChance) continue;
                uint id = Hash.Hash32(cell.x, cell.y, seed, HashSalts.Rimstone ^ 0x9E3779B9u);
                counters.Caves.RimstoneCandidates++;
                Candidate(caves, seed, chunk, new int2(cx, cz) * Cell, id, ref b, ref counters);
            }
        }

        private static bool AnyKind(byte* cells, bool sinter){
            for (int i = 0; i < CaveBiomes.PaddedCells; i++)
                if (Kind(cells[i], sinter))
                    return true;
            return false;
        }

        /// <summary>Whether cave biome <paramref name="biome" /> grows a chain: karst, and volcanic with a sinter voxel.</summary>
        private static bool Kind(byte biome, bool sinter){
            return biome == (byte)CaveBiome.Karst || sinter && biome == (byte)CaveBiome.Volcanic;
        }

        private static float Roll(uint id, int i, uint seed){
            return Hash.Hash01((int)id, i, seed, HashSalts.Rimstone);
        }

        /// <summary>The working copy of the cell's columns over <see cref="Layers" /> layers from <c>Low</c>.</summary>
        private struct Box{
            public byte* S;
            public int Low;

            /// <summary>The cave highlight that may reach into the cell (<see cref="Near" />): a ravine's ground takes no basin.</summary>
            public HighlightShapes.Space Highlight;

            public bool Near;

            public readonly byte this[int x, int z, int y]{
                get => y < Low || y >= Low + Layers ? (byte)0 : S[(x * Cell + z) * Layers + y - Low];
                set{
                    if (y >= Low && y < Low + Layers) S[(x * Cell + z) * Layers + y - Low] = value;
                }
            }

            public readonly bool Inside(int y){
                return y >= Low && y < Low + Layers;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Solid(byte s){
            return s == 1 || s == Rim;
        }

        /// <summary>The highest floor of column (x, z) of the box from <paramref name="from" /> down to <paramref name="to" />; int.MinValue for none.</summary>
        private static int Floor(in Box box, int x, int z, int from, int to){
            for (int y = from; y >= to; y--)
                if (box[x, z, y] == 1 && box[x, z, y + 1] == 2)
                    return y;
            return int.MinValue;
        }

        private static void Candidate(in CaveConfig caves, uint seed, int2 chunk, int2 at, uint id, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            int axis = Roll(id, 1, seed) < .5f ? 0 : 1;
            int width = WidthMin + (int)(Roll(id, 2, seed) * (WidthMax - WidthMin + 1));
            // Start across so the basin and its rim lie inside the cell; along, one column in from the edge it starts at.
            int across = 1 + (int)(Roll(id, 3, seed) * (Cell - 2 - width + 1));
            int startHigh = Roll(id, 4, seed) < .5f ? 0 : 1;
            int mid = across + width / 2;

            // The start floor: the highest karst (or volcanic) floor of the start column; the chain keeps its biome.
            int sx = axis == 0 ? (startHigh == 0 ? 1 : Cell - 2) : mid, sz = axis == 0 ? mid : (startHigh == 0 ? 1 : Cell - 2);
            byte* column = b.Solid + ((at.x + sx) * N + at.y + sz) * H;
            int f0 = int.MinValue;
            CaveBiome kind = CaveBiome.Stone;
            // Karst floors as high as the floor pools; the volcanic caves lie deep, so a hot pool may start just over the lava.
            int karstLowest = math.max(caves.FloorPoolMinY, CavePass.FloorY + Below + 2), hotLowest = math.max(caves.LavaLevel + 2, CavePass.FloorY + 2);
            int lowest = caves.SinterVoxel != 0 ? math.min(karstLowest, hotLowest) : karstLowest;
            for (int y = H - 3; y >= lowest; y--){
                if (column[y] != 1 || column[y + 1] != 2) continue;
                CaveBiome here = CaveDressing.BiomeAt(chunk, new int3(at.x + sx, y + 1, at.y + sz), seed, ref b);
                if (!Kind((byte)here, caves.SinterVoxel != 0) || y < (here == CaveBiome.Karst ? karstLowest : hotLowest)) continue;
                kind = here;
                f0 = y;
                break;
            }

            if (f0 == int.MinValue || f0 - Below + Layers > H) return;
            int sign = startHigh == 0 ? 1 : -1;

            byte* s = stackalloc byte[Cell * Cell * Layers];
            byte* backup = stackalloc byte[Cell * Cell * Layers];
            Box box = new(){ S = s, Low = math.max(0, f0 - Below) };
            box.Near = HighlightDress.Near(ref b, chunk, 0, out box.Highlight);
            for (int x = 0; x < Cell; x++)
            for (int z = 0; z < Cell; z++){
                byte* from = b.Solid + ((at.x + x) * N + at.y + z) * H + box.Low;
                UnsafeUtility.MemCpy(s + (x * Cell + z) * Layers, from, Layers);
            }

            int basins = 0, water = 0;
            int* first = stackalloc int[LengthMax], last = stackalloc int[LengthMax];
            int along = startHigh == 0 ? 1 : Cell - 2; // the first row of the next basin
            int level = f0 + 2; // the water level of the basin before (the first one may lie up to one over the start floor)
            for (int i = 0; i < MaxBasins; i++){
                int length = LengthMin + (int)(Roll(id, 10 + i, seed) * (LengthMax - LengthMin + 1));
                // The basin's rows along [a0, a1] and its rim one past each end; all inside the cell.
                int a0 = sign > 0 ? along : along - length + 1, a1 = a0 + length - 1;
                if (a0 < 1 || a1 > Cell - 2) break;
                UnsafeUtility.MemCpy(backup, s, Cell * Cell * Layers);
                Outline(id, i, seed, across, width, length, first, last);
                int got = Basin(seed, chunk, at, ref box, ref b, kind, axis, first, last, across + width / 2, a0, a1, sign > 0 ? a1 + 1 : a0 - 1, level - 1, out int wl);
                if (got <= 0){
                    UnsafeUtility.MemCpy(s, backup, Cell * Cell * Layers);
                    break;
                }

                basins++;
                water += got;
                level = wl;
                along = sign > 0 ? a1 + 2 : a0 - 2;
            }

            if (basins < (kind == CaveBiome.Volcanic ? 1 : 2)) return;
            Commit(at, id, seed, ref box, ref b, kind == CaveBiome.Volcanic ? SinterBit : 0);
            counters.Caves.Terraces++;
            if (kind == CaveBiome.Volcanic) counters.Caves.SinterTerraces++;
            counters.Caves.TerraceBasins += basins;
            counters.Caves.TerraceWater += water;
        }

        /// <summary>
        ///     The outline of basin <paramref name="basin" />: per row its first and last water column across. A row is shorter by
        ///     up to two columns at either end but at least two long and always over the middle column, so the rows hang
        ///     together; rows that all came out alike get one end moved.
        /// </summary>
        private static void Outline(uint id, int basin, uint seed, int across, int width, int length, int* first, int* last){
            int most = width > 4 ? 2 : 1, mid = across + width / 2;
            bool alike = true;
            for (int a = 0; a < length; a++){
                int roll = 20 + 2 * (basin * LengthMax + a);
                first[a] = across + (int)(Roll(id, roll, seed) * (most + 1));
                last[a] = math.max(across + width - 1 - (int)(Roll(id, roll + 1, seed) * (most + 1)), math.max(mid, first[a] + 1));
                alike &= first[a] == first[0] && last[a] == last[0];
            }

            if (!alike) return;
            if (first[0] > across) first[0]--;
            else first[0]++;
        }

        /// <summary>
        ///     One basin over rows [<paramref name="a0" />, <paramref name="a1" />] along the axis and the columns
        ///     <paramref name="first" />…<paramref name="last" /> of each row, its water at most at <paramref name="most" />: the water voxels it
        ///     placed, or 0 when it does not fit (the box may be half changed then). <paramref name="level" /> is its water level.
        ///     The water lies in the floor's lowest layer, and the rim row <paramref name="dam" /> (downhill) is the only one built up.
        /// </summary>
        private static int Basin(uint seed, int2 chunk, int2 at, ref Box box, ref DensityChunkBuffers b, CaveBiome kind, int axis, int* first, int* last,
            int mid, int a0, int a1, int dam, int most, out int level){
            level = 0;
            int* floors = stackalloc int[WidthMax * LengthMax];
            int fMin = int.MaxValue, fMax = int.MinValue;
            for (int a = a0; a <= a1; a++)
            for (int c = first[a - a0]; c <= last[a - a0]; c++){
                int x = axis == 0 ? a : c, z = axis == 0 ? c : a;
                int f = Floor(box, x, z, most + 2, most - 6);
                if (f == int.MinValue || !box.Inside(f - 2) || !box.Inside(f + 4)) return 0;
                if (box.Near && box.Highlight.OwnFloor(chunk.x + at.x + x, f, chunk.y + at.y + z) || SeaCavePass.OwnFloor(b, chunk.x + at.x + x, f, chunk.y + at.y + z)) return 0;
                floors[(a - a0) * WidthMax + c - first[a - a0]] = f;
                fMin = math.min(fMin, f);
                fMax = math.max(fMax, f);
            }

            if (fMax - fMin > MaxCut) return 0;
            int wl = fMin;
            if (wl > most) return 0;
            {
                int mx = axis == 0 ? (a0 + a1) / 2 : mid, mz = axis == 0 ? mid : (a0 + a1) / 2;
                if (CaveDressing.BiomeAt(chunk, new int3(at.x + mx, wl, at.y + mz), seed, ref b) != kind) return 0;
            }

            // The basin: flat water at wl over solid rock, carved air over it.
            int placed = 0;
            for (int a = a0; a <= a1; a++)
            for (int c = first[a - a0]; c <= last[a - a0]; c++){
                int x = axis == 0 ? a : c, z = axis == 0 ? c : a;
                int f = floors[(a - a0) * WidthMax + c - first[a - a0]];
                for (int y = wl + 1; y <= f; y++){
                    if (box[x, z, y] != 1 || !HoldsNothing(box, x, z, y)) return 0;
                    box[x, z, y] = 2;
                }

                byte w = box[x, z, wl];
                if (w != 1 && w != 2) return 0;
                if (!Solid(box[x, z, wl - 1]) || box[x, z, wl + 1] != 2) return 0;
                box[x, z, wl] = CavePass.Flooded;
                placed++;
            }

            // The rim, the columns beside the water: rock or a built rim at the water's level, standing on rock.
            int sides = 0, uphill = dam > a1 ? -1 : 1;
            for (int a = a0 - 1; a <= a1 + 1; a++)
            for (int c = mid - WidthMax; c <= mid + WidthMax; c++){
                if (Wet(first, last, a0, a1, a, c)) continue;
                bool downhill = Wet(first, last, a0, a1, a + uphill, c);
                if (!downhill && !Wet(first, last, a0, a1, a - uphill, c) && !Wet(first, last, a0, a1, a, c - 1) && !Wet(first, last, a0, a1, a, c + 1)) continue;
                int x = axis == 0 ? a : c, z = axis == 0 ? c : a;
                if (x < 0 || z < 0 || x >= Cell || z >= Cell) return 0;
                int built = 0;
                // The rim only holds the water's level, so no lip or post stands on the floor beside the basin.
                byte r = box[x, z, wl];
                if (!Solid(r)){
                    if (r != 2) return 0;
                    // Only the downhill dam is built up; the rest of the rim is the floor or the wall around the basin.
                    if (!downhill && ++sides > MaxSideBuilt) return 0;
                    box[x, z, wl] = Rim;
                    built++;
                }

                // A rim built at the water's level stands on rock, filling the carved air under it.
                if (box[x, z, wl] == Rim && built > 0)
                    for (int under = wl - 1; !Solid(box[x, z, under]); under--){
                        if (box[x, z, under] != 2 || ++built > MaxBuilt) return 0;
                        box[x, z, under] = Rim;
                    }
            }

            // Every water voxel closed below and on its four sides.
            for (int a = a0; a <= a1; a++)
            for (int c = first[a - a0]; c <= last[a - a0]; c++){
                int x = axis == 0 ? a : c, z = axis == 0 ? c : a;
                if (!Held(box, x, z, wl)) return 0;
            }

            level = wl;
            return placed;
        }

        /// <summary>Whether row <paramref name="a" />, column <paramref name="c" /> lies in the basin's water.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Wet(int* first, int* last, int a0, int a1, int a, int c){
            return a >= a0 && a <= a1 && c >= first[a - a0] && c <= last[a - a0];
        }

        private static bool Held(in Box box, int x, int z, int y){
            if (!Closed(box[x, z, y - 1])) return false;
            if (x == 0 || z == 0 || x == Cell - 1 || z == Cell - 1) return false;
            return Closed(box[x - 1, z, y]) && Closed(box[x + 1, z, y]) && Closed(box[x, z - 1, y]) && Closed(box[x, z + 1, y]);
        }

        /// <summary>
        ///     Whether the rock at (x, z, y) may go: rock, a rim or carved air on its four sides, so no pool, aquifer or lava
        ///     beside it runs out and no cave opens to the sky. The voxel over a cut is the cave's own air already.
        /// </summary>
        private static bool HoldsNothing(in Box box, int x, int z, int y){
            return Dry(box[x - 1, z, y]) && Dry(box[x + 1, z, y]) && Dry(box[x, z - 1, y]) && Dry(box[x, z + 1, y]);
        }

        private static bool Dry(byte s){
            return Solid(s) || s == 2;
        }

        private static bool Closed(byte s){
            return s == 1 || s == Rim || s == CavePass.Flooded;
        }

        /// <summary>
        ///     Writes the box back: built rims become terrain, cut rock carved air, the basins water; the carve flips are
        ///     tracked. First records the built rims, the beds under the new water and the lips: rock beside the new water
        ///     at its level, with carved air above, less <see cref="RimGap" /> of them.
        /// </summary>
        private static void Commit(int2 at, uint id, uint seed, ref Box box, ref DensityChunkBuffers b, int bit){
            for (int x = 0; x < Cell; x++)
            for (int z = 0; z < Cell; z++){
                byte* column = b.Solid + ((at.x + x) * N + at.y + z) * H;
                for (int y = box.Low + 1; y < box.Low + Layers - 1; y++){
                    byte now = box[x, z, y];
                    if (now == Rim) Record(ref b, at.x + x, at.y + z, y, bit);
                    if (now != CavePass.Flooded || column[y] == CavePass.Flooded) continue;
                    if (Solid(box[x, z, y - 1])) Record(ref b, at.x + x, at.y + z, y - 1, bit);
                    for (int d = 0; d < 4; d++){
                        int nx = x + (d == 0 ? -1 : d == 1 ? 1 : 0), nz = z + (d == 2 ? -1 : d == 3 ? 1 : 0);
                        if (nx < 0 || nz < 0 || nx >= Cell || nz >= Cell) continue;
                        if (box[nx, nz, y] == 1 && box[nx, nz, y + 1] == 2 &&
                            Hash.Hash01((int)id + nx, nz, seed, HashSalts.Rimstone ^ 0x85EBCA6Bu) >= RimGap) Record(ref b, at.x + nx, at.y + nz, y, bit);
                    }
                }
            }

            for (int x = 0; x < Cell; x++)
            for (int z = 0; z < Cell; z++){
                int lx = at.x + x, lz = at.y + z;
                byte* column = b.Solid + (lx * N + lz) * H;
                bool changed = false;
                for (int y = box.Low; y < box.Low + Layers; y++){
                    byte now = box[x, z, y], write = now == Rim ? (byte)1 : now, old = column[y];
                    if (write == old) continue;
                    b.TrackCarve(lx, y, lz, old, write);
                    column[y] = write;
                    changed = true;
                }

                if (changed) b.CutCells[(lz >> 2) * DensityLayout.CellColumns + (lx >> 2)] = 1;
            }
        }

        private static void Record(ref DensityChunkBuffers b, int x, int z, int y, int bit){
            if (b.RimVoxelCount < MaxRimVoxels) b.RimVoxels[b.RimVoxelCount++] = (x * N + z) * H + y | bit;
        }
    }
}
