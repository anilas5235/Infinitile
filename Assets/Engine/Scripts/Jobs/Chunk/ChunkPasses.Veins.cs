using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Jobs.Chunk{
    internal static partial class ChunkPasses{
        /// <summary>Lattice cell of the large-vein noises in blocks: Minecraft's noise cell, 4 × 8 × 4.</summary>
        private const int VeinCellXZ = 4, VeinCellY = 8;

        /// <summary>
        ///     Large ore veins (§10.6, Minecraft's OreVeinifier): where the toggle noise lies far from zero (|t| at least
        ///     the threshold, faded in over VeinEdgeFade blocks at both ends of the type's y range), the positive side
        ///     makes the first vein type and the negative side the second. Inside, a voxel of rock (a host class) is
        ///     filled with a chance of VeinSolidness where both ridge noises are near zero (the ribbons): ore with the
        ///     richness share where the gap noise allows it, the filler rock otherwise. The toggle and ridge noises are
        ///     sampled on a 4 × 8 × 4 lattice and interpolated, like Minecraft; a cell is skipped when no side's toggle
        ///     corners reach the threshold within that side's type range (the interpolation never exceeds its corners; for
        ///     the third type after the smallest presence drop of the cell's columns), so the output is the same as
        ///     without the skip. An ore voxel becomes the type's raw
        ///     block with VeinRawChance. A third type takes one side's toggle in its own y range; with biomes or provinces,
        ///     its toggle drops by 1 − presence, where presence is the column's blend weight of its biomes or its
        ///     provinces' border weight (the larger), so its regions shrink smoothly towards their edge; near a fault
        ///     (<paramref name="faultDistance" />) its FaultReach makes it fully present. Without the column maps
        ///     (<paramref name="blendBiomes" /> null) it lies everywhere. Runs after the strata, before the geodes and ores.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static unsafe void PlaceLargeVeins(NativeArray<ushort> voxels, int3 origin, in WorldGenConfig cfg, int topY, int4* blendBiomes = null,
            float4* blendWeights = null, float4* provinceWeights = null, float* faultDistance = null){
            ref readonly CaveConfig c = ref cfg.Caves;
            if (!c.LargeVeins || !c.HostClass.IsCreated) return;
            LargeVeinDef pos = c.VeinPositive, neg = c.VeinNegative, third = c.VeinThird;
            bool thirdSide = c.VeinThirdPositive;
            float* presence = stackalloc float[ChunkWidth * ChunkDepth];
            bool thirdHere = third.Active && Presence(third, presence, blendBiomes, blendWeights, provinceWeights, faultDistance);
            int yMin = int.MaxValue, yMax = int.MinValue;
            if (pos.Active){ yMin = math.min(yMin, pos.MinY); yMax = math.max(yMax, pos.MaxY); }
            if (neg.Active){ yMin = math.min(yMin, neg.MinY); yMax = math.max(yMax, neg.MaxY); }
            if (thirdHere){ yMin = math.min(yMin, third.MinY); yMax = math.max(yMax, third.MaxY); }
            yMin = math.max(yMin, CaveColumns.Floor + 1);
            yMax = math.min(yMax, math.min(topY, ChunkHeight - 1));
            if (yMax < yMin) return;

            int y0 = yMin / VeinCellY * VeinCellY;
            int cellsY = (yMax - y0) / VeinCellY + 1, cellsXZ = ChunkWidth / VeinCellXZ;
            int nxz = cellsXZ + 1, ny = cellsY + 1;
            int corners = nxz * nxz * ny;
            NativeArray<float> toggle = new(corners, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            NativeArray<float> ridgeA = new(corners, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            NativeArray<float> ridgeB = new(corners, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            NativeArray<byte> open = new(cellsXZ * cellsXZ * cellsY, Allocator.Temp);
            byte* cells = (byte*)open.GetUnsafePtr();
            NativeArray<int> listed = new(SimplexLanes.Padded(corners), Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            NativeArray<byte> marks = new(corners, Allocator.Temp);
            VeinLattice lattice = new(){ Origin = new int3(origin.x, y0, origin.z), Nxz = nxz, Ny = ny, Seed = cfg.Seed };
            int* list = (int*)listed.GetUnsafePtr();
            for (int i = 0, n = 0; i < nxz; i++)
            for (int j = 0; j < nxz; j++)
            for (int k = 0; k < ny; k++)
                list[n++] = VeinLattice.Pack(i, j, k);
            lattice.Sample(list, corners, c.VeinToggleFrequency, HashSalts.VeinToggle, (float*)toggle.GetUnsafePtr());

            // The largest presence per cell column: a cell whose toggle stays below the threshold once the smallest drop is
            // taken off places no third-type voxel.
            float* cellPresence = stackalloc float[cellsXZ * cellsXZ];
            for (int cx = 0; cx < cellsXZ; cx++)
            for (int cz = 0; cz < cellsXZ; cz++){
                float p = 0f;
                if (thirdHere)
                    for (int lx = 0; lx < VeinCellXZ; lx++)
                    for (int lz = 0; lz < VeinCellXZ; lz++)
                        p = math.max(p, presence[(cx * VeinCellXZ + lx) * ChunkDepth + cz * VeinCellXZ + lz]);
                cellPresence[cx * cellsXZ + cz] = p;
            }

            int sy = ChunkSize.Flatten(0, 1, 0);
            ushort* vox = (ushort*)voxels.GetUnsafePtr();
            byte* hostClass = (byte*)c.HostClass.GetUnsafeReadOnlyPtr();
            int hostLength = c.HostClass.Length;
            byte* limeRock = c.LimeRock.IsCreated ? (byte*)c.LimeRock.GetUnsafeReadOnlyPtr() : null;
            ushort* limeOre = c.LimeOre.IsCreated ? (ushort*)c.LimeOre.GetUnsafeReadOnlyPtr() : null;
            int limeRocks = limeRock != null ? c.LimeRock.Length : 0, limeOres = limeOre != null ? c.LimeOre.Length : 0;
            int dx = nxz * ny, dz = ny;
            // The cells that may place, by their toggle corners.
            for (int cx = 0; cx < cellsXZ; cx++)
            for (int cz = 0; cz < cellsXZ; cz++)
            for (int cy = 0; cy < cellsY; cy++){
                int c000 = (cx * nxz + cz) * ny + cy;
                float high = 0f, low = 0f;
                for (int corner = 0; corner < 8; corner++){
                    float t = toggle[c000 + ((corner & 1) != 0 ? dx : 0) + ((corner & 2) != 0 ? dz : 0) + ((corner & 4) != 0 ? 1 : 0)];
                    high = math.max(high, t);
                    low = math.max(low, -t);
                }

                int cellLo = math.max(y0 + cy * VeinCellY, yMin), cellHi = math.min(y0 + cy * VeinCellY + VeinCellY - 1, yMax);
                float cellP = cellPresence[cx * cellsXZ + cz];
                if (!CellMayPlace(high, pos, thirdHere && thirdSide, third, cellP, cellLo, cellHi, c.VeinToggleThreshold) &&
                    !CellMayPlace(low, neg, thirdHere && !thirdSide, third, cellP, cellLo, cellHi, c.VeinToggleThreshold)) continue;
                cells[(cx * cellsXZ + cz) * cellsY + cy] = 1;
            }

            // Their ridge corners, each noise only where the one before leaves the cell open.
            byte* marked = (byte*)marks.GetUnsafePtr();
            float* ridgesA = (float*)ridgeA.GetUnsafePtr(), ridgesB = (float*)ridgeB.GetUnsafePtr();
            lattice.SampleCells(cells, marked, 1, list, c.VeinRidgeFrequency, HashSalts.VeinRidgeA, ridgesA);
            lattice.CloseCells(cells, ridgesA, c.VeinRidgeWidth + VeinColumnMargin);
            lattice.SampleCells(cells, marked, 2, list, c.VeinRidgeFrequency, HashSalts.VeinRidgeB, ridgesB);
            lattice.CloseCells(cells, ridgesB, c.VeinRidgeWidth + VeinColumnMargin);

            for (int cx = 0; cx < cellsXZ; cx++)
            for (int cz = 0; cz < cellsXZ; cz++)
            for (int cy = 0; cy < cellsY; cy++){
                if (cells[(cx * cellsXZ + cz) * cellsY + cy] == 0) continue;
                int c000 = (cx * nxz + cz) * ny + cy;
                int cellY = y0 + cy * VeinCellY;
                int yFrom = math.max(cellY, yMin), yTo = math.min(cellY + VeinCellY - 1, yMax);
                // The trilinear interpolation in two steps: x and z once per column (the column's values at the cell's
                // bottom and top corners), y per voxel; the same operations in the same order, so the same values.
                float t000 = toggle[c000], t100 = toggle[c000 + dx], t001 = toggle[c000 + 1], t101 = toggle[c000 + dx + 1];
                float t010 = toggle[c000 + dz], t110 = toggle[c000 + dx + dz], t011 = toggle[c000 + dz + 1], t111 = toggle[c000 + dx + dz + 1];
                float a000 = ridgeA[c000], a100 = ridgeA[c000 + dx], a001 = ridgeA[c000 + 1], a101 = ridgeA[c000 + dx + 1];
                float a010 = ridgeA[c000 + dz], a110 = ridgeA[c000 + dx + dz], a011 = ridgeA[c000 + dz + 1], a111 = ridgeA[c000 + dx + dz + 1];
                float b000 = ridgeB[c000], b100 = ridgeB[c000 + dx], b001 = ridgeB[c000 + 1], b101 = ridgeB[c000 + dx + 1];
                float b010 = ridgeB[c000 + dz], b110 = ridgeB[c000 + dx + dz], b011 = ridgeB[c000 + dz + 1], b111 = ridgeB[c000 + dx + dz + 1];
                for (int lx = 0; lx < VeinCellXZ; lx++)
                for (int lz = 0; lz < VeinCellXZ; lz++){
                    int x = cx * VeinCellXZ + lx, z = cz * VeinCellXZ + lz;
                    float fx = lx / (float)VeinCellXZ, fz = lz / (float)VeinCellXZ;
                    float tLow = math.lerp(math.lerp(t000, t100, fx), math.lerp(t010, t110, fx), fz);
                    float tHigh = math.lerp(math.lerp(t001, t101, fx), math.lerp(t011, t111, fx), fz);
                    // The toggle between the column's two layers never exceeds them (the fade only lowers it): a column
                    // below the threshold by a margin places nothing.
                    if (c.VeinEdgeFade > 0 && math.max(math.abs(tLow), math.abs(tHigh)) + VeinColumnMargin < c.VeinToggleThreshold) continue;
                    float aLow = math.lerp(math.lerp(a000, a100, fx), math.lerp(a010, a110, fx), fz);
                    float aHigh = math.lerp(math.lerp(a001, a101, fx), math.lerp(a011, a111, fx), fz);
                    float bLow = math.lerp(math.lerp(b000, b100, fx), math.lerp(b010, b110, fx), fz);
                    float bHigh = math.lerp(math.lerp(b001, b101, fx), math.lerp(b011, b111, fx), fz);
                    int column = ChunkSize.Flatten(x, 0, z);
                    float thirdDrop = thirdHere ? 1f - presence[x * ChunkDepth + z] : 1f;
                    for (int y = yFrom; y <= yTo; y++){
                        int i = column + y * sy;
                        ushort v = vox[i];
                        byte kind = v < hostLength ? hostClass[v] : (byte)0;
                        // In a pale lens the vein leaves only its ore: its filler would be a host, which a geode takes and a lens is not.
                        // Before the geodes all calcite is a lens.
                        if (kind == 0 && (v >= limeRocks || limeRock[v] != CaveConfig.LimeLens)) continue;
                        float fy = (y - cellY) / (float)VeinCellY;
                        float t = math.lerp(tLow, tHigh, fy);
                        bool positive = t > 0f;
                        LargeVeinDef type = positive ? pos : neg;
                        float at = math.abs(t);
                        if (thirdHere && positive == thirdSide && y >= third.MinY && y <= third.MaxY){
                            type = third;
                            at -= thirdDrop;
                        }

                        if (!type.Active || y < type.MinY || y > type.MaxY) continue;
                        float fade = math.saturate(math.min(type.MaxY - y, y - type.MinY) / (float)c.VeinEdgeFade) * .2f - .2f;
                        if (at + fade < c.VeinToggleThreshold) continue;
                        // The ridges leave far fewer voxels than the solidness, and cost less than its hash.
                        float ridge = math.max(math.abs(math.lerp(aLow, aHigh, fy)), math.abs(math.lerp(bLow, bHigh, fy)));
                        if (ridge >= c.VeinRidgeWidth) continue;
                        int wx = origin.x + x, wz = origin.z + z;
                        if (Hash.Hash01(wx, y, wz, cfg.Seed, HashSalts.OreRibbon) >= c.VeinSolidness) continue;
                        float richness = math.lerp(type.Richness.x, type.Richness.y, math.saturate((at - c.VeinToggleThreshold) / .2f));
                        bool ore = Hash.Hash01(wx, y, wz, cfg.Seed ^ 0x9E3779B9u, HashSalts.OreRibbon) < richness
                                   && SeededSimplex.Noise(new float3(wx, y, wz) * c.VeinGapFrequency, cfg.Seed, HashSalts.VeinGap) > c.VeinGapThreshold;
                        ushort put = !ore ? kind != 0 ? type.Filler : (ushort)0
                            : type.Raw != 0 && Hash.Hash01(wx, y, wz, cfg.Seed ^ 0x85EBCA6Bu, HashSalts.OreRibbon) < c.VeinRawChance ? type.Raw
                            : OreVeins.InLime(type.DeepOre != 0 && OreVeins.Deep(kind, y, c) ? type.DeepOre : type.Ore, v, limeRock, limeRocks, limeOre, limeOres);
                        if (put != 0) vox[i] = put;
                    }
                }
            }

            toggle.Dispose();
            ridgeA.Dispose();
            ridgeB.Dispose();
            open.Dispose();
            listed.Dispose();
            marks.Dispose();
        }

        /// <summary>
        ///     The corners of the large-vein cells, [x][z][y], and their noises: lists of corners four at a time
        ///     (<see cref="SimplexLanes" />, the bits of the noise at one point).
        /// </summary>
        private unsafe struct VeinLattice{
            public int3 Origin;
            public int Nxz, Ny;
            public uint Seed;

            /// <summary>Corner (i, j, k) along x, z and y in one int, as the lists hold them.</summary>
            public static int Pack(int i, int j, int k){
                return i << 20 | j << 10 | k;
            }

            private int Index(int i, int j, int k){
                return (i * Nxz + j) * Ny + k;
            }

            /// <summary>The noise at the <paramref name="count" /> corners of <paramref name="list" /> into <paramref name="to" />; the list has room up to a multiple of four.</summary>
            public void Sample(int* list, int count, float frequency, uint salt, float* to){
                for (int n = count; n < SimplexLanes.Padded(count); n++) list[n] = list[count - 1];
                for (int n = 0; n < count; n += 4){
                    int4 corner = *(int4*)(list + n), i = corner >> 20, j = (corner >> 10) & 1023, k = corner & 1023;
                    float4 x = Origin.x + i * VeinCellXZ, y = Origin.y + k * VeinCellY, z = Origin.z + j * VeinCellXZ;
                    float4 v = SimplexLanes.Noise3(x * frequency, y * frequency, z * frequency, Seed, salt);
                    int4 at = (i * Nxz + j) * Ny + k;
                    for (int l = 0; l < 4; l++) to[at[l]] = v[l];
                }
            }

            /// <summary>The noise at the corners of the open cells ([x][z][y]); <paramref name="bit" /> marks the corners done.</summary>
            public void SampleCells(byte* cells, byte* marks, byte bit, int* list, float frequency, uint salt, float* to){
                int count = 0, cell = 0;
                for (int cx = 0; cx < Nxz - 1; cx++)
                for (int cz = 0; cz < Nxz - 1; cz++)
                for (int cy = 0; cy < Ny - 1; cy++){
                    if (cells[cell++] == 0) continue;
                    for (int corner = 0; corner < 8; corner++){
                        int i = cx + (corner & 1), j = cz + ((corner >> 1) & 1), k = cy + (corner >> 2);
                        byte* mark = marks + Index(i, j, k);
                        if ((*mark & bit) != 0) continue;
                        *mark |= bit;
                        list[count++] = Pack(i, j, k);
                    }
                }

                if (count > 0) Sample(list, count, frequency, salt, to);
            }

            /// <summary>
            ///     Closes the open cells whose corners all lie at or past <paramref name="limit" /> on one side of zero: the
            ///     interpolation never comes closer to zero than they do, but for its rounding.
            /// </summary>
            public void CloseCells(byte* cells, float* ridge, float limit){
                int cell = 0;
                for (int cx = 0; cx < Nxz - 1; cx++)
                for (int cz = 0; cz < Nxz - 1; cz++)
                for (int cy = 0; cy < Ny - 1; cy++, cell++){
                    if (cells[cell] == 0) continue;
                    float* a = ridge + Index(cx, cz, cy), b = a + Ny, c = a + Nxz * Ny, d = c + Ny;
                    float4 low = new(a[0], b[0], c[0], d[0]), high = new(a[1], b[1], c[1], d[1]);
                    if (math.cmin(math.min(low, high)) >= limit || math.cmax(math.max(low, high)) <= -limit) cells[cell] = 0;
                }
            }
        }

        /// <summary>
        ///     The third vein's presence per column ([x · 32 + z], the column maps' order): 1 without a filter or without the
        ///     column maps, otherwise the largest of its biomes' blend weight, its provinces' border weight and its fault
        ///     preference. False when no column of the chunk has any, so the chunk skips the third vein's y range.
        /// </summary>
        internal static unsafe bool Presence(in LargeVeinDef type, float* presence, int4* blendBiomes, float4* blendWeights, float4* provinceWeights,
            float* faultDistance){
            const int columns = ChunkWidth * ChunkDepth;
            if (!type.Filtered || blendBiomes == null){
                for (int i = 0; i < columns; i++) presence[i] = 1f;
                return true;
            }

            bool any = false;
            for (int i = 0; i < columns; i++){
                float p = 0f;
                if (type.BiomeMask != 0){
                    int4 ids = blendBiomes[i];
                    float4 w = blendWeights[i];
                    for (int k = 0; k < 4; k++)
                        if (ids[k] >= 0 && ids[k] < 32 && (type.BiomeMask & (1u << ids[k])) != 0)
                            p += w[k];
                }

                if (type.Provinces != 0 && provinceWeights != null){
                    float4 w = provinceWeights[i];
                    float q = 0f;
                    for (int k = 0; k < 4; k++)
                        if ((type.Provinces & (1u << k)) != 0)
                            q += w[k];
                    p = math.max(p, q);
                }

                if (type.FaultReach > 0f && faultDistance != null) p = math.max(p, Engine.Scripts.WorldGen.Geology.GeologyLayer.FaultPreference(faultDistance[i], type.FaultReach));
                presence[i] = math.saturate(p);
                any |= p > 0f;
            }

            return any;
        }

        /// <summary>
        ///     Whether a lattice cell may place a voxel on one toggle side: the side's largest corner toggle
        ///     (<paramref name="side" />, the interpolation never exceeds its corners) reaches the threshold within the y range
        ///     of the side's own type, or, where the third type takes this side, within the third type's y range after the
        ///     smallest drop of the cell's columns (1 − <paramref name="cellPresence" />).
        /// </summary>
        private static bool CellMayPlace(float side, in LargeVeinDef type, bool third, in LargeVeinDef thirdType, float cellPresence, int lo, int hi,
            float threshold){
            if (side < threshold) return false;
            if (type.Active && lo <= type.MaxY && hi >= type.MinY) return true;
            return third && lo <= thirdType.MaxY && hi >= thirdType.MinY && side - (1f - cellPresence) + VeinColumnMargin >= threshold;
        }

        /// <summary>
        ///     How far below the threshold the toggle of a large-vein column must stay to be skipped whole, and how far past
        ///     the ribbon's width the ridge corners of a cell: far more than the rounding of the interpolation, far less than the noises' steps.
        /// </summary>
        private const float VeinColumnMargin = 1e-4f;

        /// <summary>Blocks a geode reaches from its origin on any axis (Minecraft's generation box, −16…16).</summary>
        internal const int GeodeReach = 16;

        /// <summary>
        ///     Geodes (§10.6, Minecraft's GeodeFeature): a cell of GeodeCellSize² columns holds one with GeodeChance, its
        ///     origin hashed in the cell and in [GeodeMinY, GeodeMaxY], its layers by <see cref="Geode" />. A geode replaces only
        ///     rock (a host class); a hollow voxel next to water or lava stays crystal, so no fluid wall opens (lava fills carved
        ///     voxels up to y 10, DEC-288, and the geodes reach down there). What lies beside a hollow voxel in the chunk's edge
        ///     columns comes from <see cref="SeamProbe" />, so the hollow runs on over the border and only a fluid there closes it.
        ///     Runs after the large veins, before the deposits
        ///     and ores. With the chunk's padded lattice (<paramref name="lattice" />), a geode whose origin lies in a volcanic
        ///     cave cell (<see cref="CaveBiomes.CellBiome" />, a pure function of the origin) is kept
        ///     <see cref="CaveConfig.VolcanicGeodeFactor" /> times as often while the cave dressing is on. With the chunk's <paramref name="buffers" />, none reaches a cave highlight;
        ///     without them the voxels over the border are not known, and a hollow voxel at the edge stays crystal where a fluid may lie there.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static unsafe void PlaceGeodes<TPrograms>(TPrograms programs, NativeArray<ushort> vox, int3 origin, in WorldGenConfig cfg, int topY, in DensityTerrainGraph terrain,
            in GraphCode code, float* lattice, DensityChunkBuffers* buffers, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            ref readonly CaveConfig c = ref cfg.Caves;
            if (!c.Geodes || !c.HostClass.IsCreated) return;
            int size = c.GeodeCellSize;
            int2 lo = origin.xz, hi = origin.xz + new int2(ChunkWidth - 1, ChunkDepth - 1);
            int2 first = FloorDiv(lo - GeodeReach - size + 1, size), last = FloorDiv(hi + GeodeReach, size);
            for (int gx = first.x; gx <= last.x; gx++)
            for (int gz = first.y; gz <= last.y; gz++)
                PlaceGeode(programs, vox, origin, cfg, topY, new int2(gx, gz), terrain, code, lattice, buffers, ref counters);
        }

        /// <summary>The geodes of the voxels alone, without what the chunk's other passes know.</summary>
        internal static unsafe void PlaceGeodes(NativeArray<ushort> vox, int3 origin, in WorldGenConfig cfg, int topY){
            DensityWorkCounters counters = default;
            PlaceGeodes(default(InterpretedPrograms), vox, origin, cfg, topY, default, default, null, null, ref counters);
        }

        /// <summary>How far below the outer shell a geode column's bound must stay to be skipped: far more than the rounding of the sums.</summary>
        private const float GeodeColumnMargin = 1e-3f;

        private static int2 FloorDiv(int2 a, int b){
            return (int2)math.floor(a / (float2)b);
        }

        private static uint GeodeRoll(uint hash, int roll){
            return Hash.Hash32(roll, 0, hash, HashSalts.Geode);
        }

        /// <summary>
        ///     The shape of a geode, a pure function of the position: three or four distribution points 4…6 blocks
        ///     from the origin, each with a point offset of 1…2, give u = Σ 1 / √(d² + offset) plus a ±0.05 shell noise
        ///     per point; from the outside in, u passes the outer shell (basalt), the middle shell (calcite), the crystal
        ///     shell and the hollow. Most geodes are cracked: three crack points on one side open the shells where their
        ///     own sum is high.
        /// </summary>
        private struct Geode{
            public const byte None = 0, OuterShell = 1, MiddleShell = 2, Crystal = 3, Hollow = 4;

            private float3 _p0, _p1, _p2, _p3, _k0, _k1, _k2;
            private float4 _offset;
            private float _fill, _inner, _middle, _outer, _crackSize, _wobbleMax;
            private int _points;
            private bool _cracked;
            private uint _seed;

            public static Geode Of(int3 at, uint h, float crackChance, uint seed){
                int points = 3 + (int)(GeodeRoll(h, 4) % 2u);
                float d = points / 6f;
                Geode g = new(){
                    _points = points, _seed = seed, _wobbleMax = points * .05f,
                    _fill = math.rsqrt(1.7f), _inner = math.rsqrt(2.2f + d), _middle = math.rsqrt(3.2f + d), _outer = math.rsqrt(4.2f + d),
                    _crackSize = math.rsqrt(2f + (GeodeRoll(h, 5) & 0xFFFFFF) / 16777216f * .5f + (points > 3 ? d : 0f)),
                    _cracked = (GeodeRoll(h, 6) & 0xFFFFFF) / 16777216f < crackChance
                };
                for (int k = 0; k < points; k++){
                    uint r = GeodeRoll(h, 8 + k);
                    float3 point = at + new float3(4 + (int)(r % 3u), 4 + (int)(r / 3u % 3u), 4 + (int)(r / 9u % 3u));
                    g._offset[k] = 1 + (int)(r / 27u % 2u);
                    switch (k){
                        case 0: g._p0 = point; break;
                        case 1: g._p1 = point; break;
                        case 2: g._p2 = point; break;
                        default: g._p3 = point; break;
                    }
                }

                // Minecraft's crack: three points on one side of the geode, 2n + 1 blocks out.
                int side = (int)(GeodeRoll(h, 12) % 4u), reach = points * 2 + 1;
                float3 crackAxis = side switch{ 0 => new float3(reach, 0, 0), 1 => new float3(0, 0, reach), 2 => new float3(reach, 0, reach), _ => float3.zero };
                g._k0 = at + crackAxis + new float3(0, 7, 0);
                g._k1 = at + crackAxis + new float3(0, 5, 0);
                g._k2 = at + crackAxis + new float3(0, 1, 0);
                return g;
            }

            /// <summary>
            ///     Whether column <paramref name="q" /> may hold a voxel of the geode. Every voxel of the column lies at least as far
            ///     from each point as the column does, so its u is at most the column's: a column whose u stays below the outer shell
            ///     by a margin places nothing.
            /// </summary>
            public readonly bool Reaches(float2 q){
                float most = math.rsqrt(math.distancesq(q, _p0.xz) + _offset.x) + math.rsqrt(math.distancesq(q, _p1.xz) + _offset.y) +
                             math.rsqrt(math.distancesq(q, _p2.xz) + _offset.z) + (_points > 3 ? math.rsqrt(math.distancesq(q, _p3.xz) + _offset.w) : 0f);
                return !(most + _wobbleMax + GeodeColumnMargin < _outer);
            }

            /// <summary>The layer the voxel at world position <paramref name="p" /> lies in.</summary>
            public readonly byte Layer(float3 p){
                float u = math.rsqrt(math.distancesq(p, _p0) + _offset.x) + math.rsqrt(math.distancesq(p, _p1) + _offset.y) +
                          math.rsqrt(math.distancesq(p, _p2) + _offset.z) + (_points > 3 ? math.rsqrt(math.distancesq(p, _p3) + _offset.w) : 0f);
                if (u + _wobbleMax < _outer) return None;
                float wobble = SeededSimplex.Noise(p * (1f / 16f), _seed, HashSalts.GeodeShell) * .05f;
                u += _points * wobble;
                if (u < _outer) return None;
                if (u >= _fill) return Hollow;
                if (_cracked){
                    float crack = math.rsqrt(math.distancesq(p, _k0) + 2f) + math.rsqrt(math.distancesq(p, _k1) + 2f) +
                                  math.rsqrt(math.distancesq(p, _k2) + 2f) + 3f * wobble;
                    if (crack >= _crackSize) return Hollow;
                }

                return u >= _inner ? Crystal : u >= _middle ? MiddleShell : OuterShell;
            }
        }

        /// <summary>The origin of the geode of cell <paramref name="cell" />, its hash and the roll its chance is held against.</summary>
        private static int3 GeodeOrigin(in CaveConfig c, int2 cell, uint seed, out uint h, out float roll){
            h = Hash.Hash32(cell.x, cell.y, seed, HashSalts.Geode);
            roll = (GeodeRoll(h, 0) & 0xFFFFFF) / 16777216f;
            int span = math.max(c.GeodeMaxY - c.GeodeMinY + 1, 1);
            return new int3(cell.x * c.GeodeCellSize + (int)(GeodeRoll(h, 1) % (uint)c.GeodeCellSize), c.GeodeMinY + (int)(GeodeRoll(h, 2) % (uint)span),
                cell.y * c.GeodeCellSize + (int)(GeodeRoll(h, 3) % (uint)c.GeodeCellSize));
        }

        /// <summary>
        ///     Whether a geode may reach world voxel <paramref name="p" />: one of the cells around it rolls a geode whose box holds
        ///     it. It may be one that a highlight or its cave biome keeps away, so some calcite that is no geode's counts too.
        /// </summary>
        internal static bool MayBeGeode(in CaveConfig c, int3 p, uint seed){
            if (!c.Geodes) return false;
            float chance = c.Dressing ? c.GeodeChance * math.max(1f, c.VolcanicGeodeFactor) : c.GeodeChance;
            int2 first = FloorDiv(p.xz - GeodeReach - c.GeodeCellSize + 1, c.GeodeCellSize), last = FloorDiv(p.xz + GeodeReach, c.GeodeCellSize);
            for (int gx = first.x; gx <= last.x; gx++)
            for (int gz = first.y; gz <= last.y; gz++){
                int3 at = GeodeOrigin(c, new int2(gx, gz), seed, out uint _, out float roll);
                if (roll < chance && math.all(math.abs(p - at) <= GeodeReach)) return true;
            }

            return false;
        }

        private static int GeodeKind(in CaveConfig c, uint h){
            return (int)(GeodeRoll(h, 7) % (uint)math.max(c.GeodeCrystalCount, 1));
        }

        private static unsafe void PlaceGeode<TPrograms>(TPrograms programs, NativeArray<ushort> vox, int3 origin, in WorldGenConfig cfg, int topY, int2 cell,
            in DensityTerrainGraph terrain, in GraphCode code, float* lattice, DensityChunkBuffers* buffers, ref DensityWorkCounters counters)
            where TPrograms : struct, IGraphPrograms{
            ref readonly CaveConfig c = ref cfg.Caves;
            int3 at = GeodeOrigin(c, cell, cfg.Seed, out uint h, out float roll);
            bool extra = roll >= c.GeodeChance;
            if (extra && (!c.Dressing || lattice == null || roll >= c.GeodeChance * c.VolcanicGeodeFactor)) return;
            // A geode past the usual chance stands only in a volcanic cave cell (the cell its origin reads).
            if (extra && CaveBiomes.CellBiome(terrain, cfg.Seed, origin.xz, lattice, CaveBiomes.CellOf(at, cfg.Seed)) != CaveBiome.Volcanic) return;
            if (buffers != null && HighlightPass.Reaches(*buffers, at)) return;
            int3 boxLo = math.max(at - GeodeReach, new int3(origin.x, CaveColumns.Floor + 1, origin.z));
            int3 boxHi = math.min(at + GeodeReach, new int3(origin.x + ChunkWidth - 1, math.min(topY, ChunkHeight - 1), origin.z + ChunkDepth - 1));
            if (math.any(boxHi < boxLo)) return;

            Geode geode = Geode.Of(at, h, c.GeodeCrackChance, cfg.Seed);
            int kind = GeodeKind(c, h);
            GeodeClusters clusters = new(){
                Kind = kind, Crystal = c.GeodeCrystals[kind], Seed = GeodeRoll(h, 13),
                On = c.GeodeClusterChance > 0f && c.Clusters.IsCreated && c.Clusters[kind * ClusterForms.Count] != 0
            };
            bool any = false;
            const int span3 = 2 * GeodeReach + 1, words = (span3 * span3 * span3 + 63) / 64;
            ulong* hollows = stackalloc ulong[clusters.On ? words : 1];
            if (clusters.On) UnsafeUtility.MemClear(hollows, words * sizeof(ulong));
            UnsafeList<int3> edges = default;
            int sy = ChunkSize.Flatten(0, 1, 0);
            for (int wx = boxLo.x; wx <= boxHi.x; wx++)
            for (int wz = boxLo.z; wz <= boxHi.z; wz++){
                if (!geode.Reaches(new float2(wx, wz))) continue;
                int column = ChunkSize.Flatten(wx - origin.x, 0, wz - origin.z);
                for (int y = boxLo.y; y <= boxHi.y; y++){
                    int i = column + y * sy;
                    ushort v = vox[i];
                    if (v >= c.HostClass.Length || c.HostClass[v] == 0) continue;
                    byte layer = geode.Layer(new float3(wx, y, wz));
                    if (layer == Geode.None) continue;
                    if (layer != Geode.Hollow){
                        vox[i] = layer == Geode.Crystal ? clusters.Crystal : layer == Geode.MiddleShell ? c.GeodeMiddle : c.GeodeOuter;
                        continue;
                    }

                    int3 l = new(wx - origin.x, y, wz - origin.z);
                    if (NextTo(vox, l, i, cfg.WaterVoxel) || NextTo(vox, l, i, c.LavaVoxel)){
                        vox[i] = clusters.Crystal;
                        continue;
                    }

                    if (l.x == 0 || l.x == ChunkWidth - 1 || l.z == 0 || l.z == ChunkDepth - 1){
                        if (buffers == null){
                            // The fluid next door is not known (the lava floor, or the neighbour's aquifer lava).
                            vox[i] = c.Aquifers || c.LavaVoxel != 0 && y <= c.LavaLevel ? clusters.Crystal : (ushort)0;
                            continue;
                        }

                        vox[i] = 0;
                        if (!edges.IsCreated) edges = new UnsafeList<int3>(256, Allocator.Temp);
                        edges.Add(l);
                        continue;
                    }

                    vox[i] = 0;
                    if (!clusters.On) continue;
                    int3 o = new int3(wx, y, wz) - at + GeodeReach;
                    int bit = (o.x * span3 + o.z) * span3 + o.y;
                    hollows[bit >> 6] |= 1ul << (bit & 63);
                    any = true;
                }
            }

            if (edges.IsCreated){
                GeodeEdges(programs, vox, origin, cfg, cell, geode, clusters, edges, terrain, code, ref *buffers, ref counters);
                edges.Dispose();
            }

            if (!any) return;
            for (int w = 0; w < words; w++)
                for (ulong bits = hollows[w]; bits != 0; bits &= bits - 1){
                    int bit = (w << 6) + math.tzcnt(bits);
                    clusters.Put(vox, origin, c, new int3(bit / (span3 * span3), bit % span3, bit / span3 % span3) + at - GeodeReach - origin, 0);
                }
        }

        /// <summary>
        ///     The hollow voxels of a geode in the chunk's edge columns (<paramref name="edges" />, chunk-relative): crystal where a
        ///     fluid lies over the border; the others stay open and hold their clusters like the rest of the hollow, also on the
        ///     crystal of the next chunk.
        /// </summary>
        private static unsafe void GeodeEdges<TPrograms>(TPrograms programs, NativeArray<ushort> vox, int3 origin, in WorldGenConfig cfg, int2 cell, in Geode geode, in GeodeClusters clusters,
            UnsafeList<int3> edges, in DensityTerrainGraph terrain, in GraphCode code, ref DensityChunkBuffers b, ref DensityWorkCounters counters)
            where TPrograms : struct, IGraphPrograms{
            // A corner column has two neighbours outside.
            UnsafeList<int3> outside = new(2 * edges.Length, Allocator.Temp);
            for (int e = 0; e < edges.Length; e++)
            for (int side = 0; side < 4; side++)
                if (Outside(edges[e], side, out int3 q))
                    outside.Add(q);
            UnsafeList<byte> states = new(outside.Length, Allocator.Temp);
            states.Resize(outside.Length);
            SeamProbe.Answer(programs, terrain, code, cfg, origin.xz, outside.Ptr, states.Ptr, outside.Length, ref b, ref counters);

            // Every closed voxel is crystal before a cluster looks for one.
            UnsafeList<int> faces = new(edges.Length, Allocator.Temp);
            for (int e = 0, n = 0; e < edges.Length; e++){
                bool wet = false;
                int on = 0;
                for (int side = 0; side < 4; side++){
                    if (!Outside(edges[e], side, out int3 q)) continue;
                    byte state = states[n++];
                    wet |= state == SeamProbe.Fluid;
                    if (clusters.On && state == SeamProbe.Rock && geode.Layer(origin + q) == Geode.Crystal && KeepsCrystal(cfg, cell, clusters.Kind, origin + q)) on |= 1 << side;
                }

                if (wet) vox[ChunkSize.Flatten(edges[e].x, edges[e].y, edges[e].z)] = clusters.Crystal;
                faces.Add(wet ? -1 : on);
            }

            if (clusters.On)
                for (int e = 0; e < edges.Length; e++)
                    if (faces[e] >= 0)
                        clusters.Put(vox, origin, cfg.Caves, edges[e], faces[e]);
            faces.Dispose();
            states.Dispose();
            outside.Dispose();
        }

        /// <summary>
        ///     Whether the crystal the geode of <paramref name="cell" /> has at world voxel <paramref name="p" /> stands there, or a crystal of
        ///     its <paramref name="kind" />: a geode of an earlier cell that reaches the voxel was there first, and may have hollowed it. Such a
        ///     geode counts by its shape and the highest chance alone, so in doubt there is no crystal.
        /// </summary>
        private static bool KeepsCrystal(in WorldGenConfig cfg, int2 cell, int kind, int3 p){
            ref readonly CaveConfig c = ref cfg.Caves;
            int size = c.GeodeCellSize;
            float chance = c.GeodeChance * (c.Dressing ? math.max(c.VolcanicGeodeFactor, 1f) : 1f);
            int2 first = FloorDiv(p.xz - GeodeReach, size), last = FloorDiv(p.xz + GeodeReach, size);
            // The order of the cells in PlaceGeodes.
            for (int gx = first.x; gx <= math.min(last.x, cell.x); gx++)
            for (int gz = first.y; gz <= last.y; gz++){
                if (gx == cell.x && gz >= cell.y) return true;
                int3 at = GeodeOrigin(c, new int2(gx, gz), cfg.Seed, out uint h, out float roll);
                if (roll >= chance || math.any(math.abs(p - at) > GeodeReach)) continue;
                byte layer = Geode.Of(at, h, c.GeodeCrackChance, cfg.Seed).Layer(p);
                // The outer shell is rock again to the next geode, where its voxel is a host.
                if (layer == Geode.None || layer == Geode.OuterShell && c.GeodeOuter < c.HostClass.Length && c.HostClass[c.GeodeOuter] != 0) continue;
                return layer == Geode.Crystal && GeodeKind(c, h) == kind;
            }

            return true;
        }

        /// <summary>The voxel beside <paramref name="l" /> on <paramref name="side" /> (−z, −x, +z, +x, the faces' order of <see cref="ClusterForms.Pick" />); false inside the chunk.</summary>
        private static bool Outside(int3 l, int side, out int3 q){
            q = l + side switch{ 0 => new int3(0, 0, -1), 1 => new int3(-1, 0, 0), 2 => new int3(0, 0, 1), _ => new int3(1, 0, 0) };
            return q.x < 0 || q.x >= ChunkWidth || q.z < 0 || q.z >= ChunkDepth;
        }

        /// <summary>The clusters in a geode: in a share of the voxels it hollowed out itself that touch its crystal lining.</summary>
        private struct GeodeClusters{
            public int Kind;
            public ushort Crystal;
            public uint Seed;
            [MarshalAs(UnmanagedType.U1)] public bool On;

            /// <summary>
            ///     Rolls the cluster of the hollow voxel at chunk-relative <paramref name="l" />; <paramref name="faces" /> has the bits of
            ///     its sides with crystal over the chunk's border.
            /// </summary>
            public readonly void Put(NativeArray<ushort> vox, int3 origin, in CaveConfig c, int3 l, int faces){
                int3 p = origin + l;
                uint roll = Hash.Hash32(p.x, p.y, p.z, Seed, HashSalts.Geode);
                if ((roll & 0xFFFF) >= 65536f * c.GeodeClusterChance || l.y + 1 >= ChunkHeight) return;
                int sx = ChunkSize.Flatten(1, 0, 0), sz = ChunkSize.Flatten(0, 0, 1), sy = ChunkSize.Flatten(0, 1, 0);
                int i = ChunkSize.Flatten(l.x, l.y, l.z);
                if (l.z > 0 && vox[i - sz] == Crystal) faces |= 1;
                if (l.x > 0 && vox[i - sx] == Crystal) faces |= 2;
                if (l.z < ChunkDepth - 1 && vox[i + sz] == Crystal) faces |= 4;
                if (l.x < ChunkWidth - 1 && vox[i + sx] == Crystal) faces |= 8;
                if (vox[i - sy] == Crystal) faces |= 16;
                if (vox[i + sy] == Crystal) faces |= 32;
                if (faces == 0) return;
                vox[i] = c.Clusters[Kind * ClusterForms.Count + ClusterForms.Pick(faces, roll >> 16)];
            }
        }

        /// <summary>
        ///     Obsidian where lava meets water (§10.4): every water voxel with lava on one of its six
        ///     sides inside the chunk becomes <see cref="CaveConfig.ObsidianVoxel" />; the lava stays. Lava lies at y up to
        ///     the lava level, and the aquifer decides only carved air above it, so water meets the lava floor only from
        ///     above (a flooded cave over the lava floor), inside one column and so inside the chunk. Aquifer lava
        ///     next to water becomes rock in the aquifer pass, so it never reaches this method.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void PlaceObsidian(NativeArray<ushort> vox, in WorldGenConfig cfg){
            ref readonly CaveConfig c = ref cfg.Caves;
            ushort lava = c.LavaVoxel, water = cfg.WaterVoxel;
            if (c.ObsidianVoxel == 0 || lava == 0 || water == 0) return;
            int top = math.min(c.LavaLevel + 1, ChunkHeight - 1);
            int sy = ChunkSize.Flatten(0, 1, 0);
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++){
                int column = ChunkSize.Flatten(x, 0, z);
                for (int y = 0; y <= top; y++){
                    int i = column + y * sy;
                    if (vox[i] == water && NextTo(vox, new int3(x, y, z), i, lava)) vox[i] = c.ObsidianVoxel;
                }
            }
        }

        /// <summary>One of the six neighbours inside the chunk is <paramref name="id" />.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool NextTo(NativeArray<ushort> vox, int3 l, int i, ushort id){
            if (id == 0) return false;
            int sx = ChunkSize.Flatten(1, 0, 0), sz = ChunkSize.Flatten(0, 0, 1), sy = ChunkSize.Flatten(0, 1, 0);
            return (l.y > 0 && vox[i - sy] == id) || (l.y < ChunkHeight - 1 && vox[i + sy] == id)
                   || (l.x > 0 && vox[i - sx] == id) || (l.x < ChunkWidth - 1 && vox[i + sx] == id)
                   || (l.z > 0 && vox[i - sz] == id) || (l.z < ChunkDepth - 1 && vox[i + sz] == id);
        }
    }
}
