using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The sea caves: those in the sea's floor (§10.17, <see cref="SeaCavePath" />) and the shaped rooms (§10.19,
    ///     <see cref="SeaCaveSites" />: surf caves, blue holes, grottos). Every step works from the records alone, and a record
    ///     is a pure function of the position, so both sides of a seam agree.
    ///     <list type="bullet">
    ///         <item>
    ///             <see cref="Prepare{TPrograms}" />, before the rock skin: the records with a part in the chunk or
    ///             <see cref="SeaCaveSites.Margin" /> round it, and the surf caves' ways inland as ordinary carved air, which
    ///             the skin keeps from all water like any cave.
    ///         </item>
    ///         <item><see cref="MarkWater" />: the caves' water for the skin, so every carver's air stays away from it.</item>
    ///         <item>
    ///             <see cref="Carve" />, after the skin: the caves themselves, water (<see cref="CavePass.Flooded" />) under the
    ///             sea's level and air from it up, then the seal: other carved space beside them becomes rock. All caves are one
    ///             volume there, so two that meet grow together.
    ///         </item>
    ///     </list>
    ///     No sea cave opens ground inside a feature's shape (<see cref="FeatureField.InsideShape" />).
    /// </summary>
    internal static unsafe class SeaCavePass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>Segments a chunk keeps: up to four regions' caves.</summary>
        public const int MaxSegments = 4 * (SeaCavePath.MaxNodes - 1);

        /// <summary>A chunk and its margin see two regions a side: a longer cave does not compile, as this would be negative.</summary>
        internal const uint RegionSpare = SeaCavePath.Region - 2 * (SeaCavePath.MaxExtent + SeaCaveSites.Margin) - N;

        /// <summary>How thick the seal's rock is (its square), and the columns round a voxel it looks at.</summary>
        private const float SealSquare = 6.25f;

        private const int SealReach = 2, SealSide = N + 2 * SealReach, Words = DensityChunkBuffers.CarveFlipWords;

        internal static void Prepare<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CaveConfig caves, uint seed,
            int2 chunk, int waterLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            b.SeaCaveSegmentCount = b.SeaRoomCount = 0;
            if (!caves.SeaCaves) return;
            if (caves.SeaCaveChance > 0f) FloorCaves(programs, terrain, code, caves, seed, chunk, waterLevel, ref b, ref counters);
            if (caves.SurfCaveChance > 0f || caves.SeaHoleChance > 0f) Rooms(programs, terrain, code, caves, seed, chunk, waterLevel, ref b, ref counters);
        }

        private static void FloorCaves<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CaveConfig caves, uint seed,
            int2 chunk, int waterLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int reach = SeaCaveSites.Margin, margin = SeaCavePath.MaxExtent + reach;
            int2 lo = SeaCavePath.RegionOf(chunk - margin), hi = SeaCavePath.RegionOf(chunk + N - 1 + margin);
            int2* points = stackalloc int2[SeaCavePath.CoastPoints];
            float* surfaces = stackalloc float[SeaCavePath.MaxNodes], round = stackalloc float[SeaCavePath.CoastPoints];
            int slot = terrain.PreliminarySurface;
            int program = GraphPoints.WritesSlot(code, terrain.Graph.PlacementProgram, slot) ? terrain.Graph.PlacementProgram : terrain.Graph.LatticeProgram;
            for (int rz = lo.y; rz <= hi.y; rz++)
            for (int rx = lo.x; rx <= hi.x; rx++){
                if (!SeaCavePath.Candidate(new int2(rx, rz), seed, caves, out SeaCavePath.Cave cave)) continue;
                int4 f = SeaCavePath.Footprint(cave);
                if (f.z < chunk.x - reach || f.x >= chunk.x + N + reach || f.w < chunk.y - reach || f.y >= chunk.y + N + reach) continue;
                counters.Caves.SeaCaveCandidates++;
                for (int i = 0; i < cave.Count; i++) points[i] = cave.Column(i);
                GraphPoints.Run(programs, code, program, seed, points, cave.Count, &slot, 1, surfaces, b.Registers, b.Scratch, ref counters.Graph);
                if (!SeaCavePath.Valid(cave, surfaces, waterLevel, caves)) continue;
                bool coast = false;
                for (int ring = 0; ring < SeaCavePath.CoastRings && !coast && SeaCavePath.AsksRing(cave, ring); ring++){
                    for (int i = 0; i < SeaCavePath.CoastPoints; i++) points[i] = SeaCavePath.CoastColumn(cave, ring, i);
                    GraphPoints.Run(programs, code, program, seed, points, SeaCavePath.CoastPoints, &slot, 1, round, b.Registers, b.Scratch, ref counters.Graph);
                    coast = SeaCavePath.AnyLand(round, waterLevel);
                }

                if (!coast) continue;
                if (b.SeaCaveSegmentCount + cave.Count - 1 > MaxSegments){
                    counters.Caves.SeaCaveOverflow++;
                    continue;
                }

                b.SeaCaveSegmentCount += SeaCavePath.Segments(cave, surfaces, b.SeaCaveSegments + b.SeaCaveSegmentCount);
                counters.Caves.SeaCaves++;
            }
        }

        private static void Rooms<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in CaveConfig caves, uint seed,
            int2 chunk, int waterLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (!SeaCaveSites.Reader<TPrograms>.TryCreate(programs, terrain, code, seed, b.Registers, b.Scratch, out SeaCaveSites.Reader<TPrograms> reader)) return;
            SeaCaveSites.Neighbours near = new(){ Features = b.Features, Types = b.FeatureTypes, Count = b.FeatureCount };
            SeaCaveSite* sites = stackalloc SeaCaveSite[SeaCaveSites.Capacity];
            b.SeaRoomCount = SeaCaveSites.Collect(ref reader, terrain, SeaCaveRules.Of(caves, seed, waterLevel), near, chunk - SeaCaveSites.Margin, chunk + N - 1 + SeaCaveSites.Margin,
                sites, SeaCaveSites.Capacity);
            counters.Graph.Add(reader.Counters);
            counters.Caves.SeaCaveOverflow += reader.Work.Overflow;
            counters.Caves.SeaRooms += b.SeaRoomCount;
            for (int i = 0; i < b.SeaRoomCount; i++){
                SeaCaveShapes.Space s = b.SeaRooms[i] = SeaCaveShapes.Space.Of(sites[i]);
                if (s.Link) Link(s, chunk, caves.LavaLevel, ref b, ref counters);
            }
        }

        /// <summary>Carves a surf cave's way inland as cave air.</summary>
        private static void Link(in SeaCaveShapes.Space s, int2 chunk, int lavaLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            Box(s, chunk, 0, out int2 lo, out int2 hi);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                if (!s.At(chunk.x + x, chunk.y + z, out SeaCaveShapes.Column column) || !column.Link || Taken(b, chunk.x + x, chunk.y + z)) continue;
                int c = x * N + z, top = b.Heightmap[c], cell = (z >> 2) * DensityLayout.CellColumns + (x >> 2);
                byte* solid = b.Solid + c * H;
                for (int y = math.max(math.max(CavePass.FloorY, lavaLevel) + 1, column.Low); y <= math.min(column.High, top); y++){
                    if (solid[y] != 1 || !s.TakesLink(column, y, top)) continue;
                    solid[y] = 2;
                    b.CutCells[cell] = 1;
                    b.CarvedBlocks[cell * DensityLayout.BlocksPerColumn + y / DensityLayout.BlockHeight] = 1;
                    counters.Caves.SeaLinkVoxels++;
                }
            }
        }

        /// <summary>Whether a sea cave's box lies within <paramref name="reach" /> columns of the chunk: only then does it hold water for the skin.</summary>
        internal static bool Near(in DensityChunkBuffers b, int2 chunk, int reach){
            for (int s = 0; s < b.SeaCaveSegmentCount; s++){
                SeaCavePath.Segment seg = b.SeaCaveSegments[s];
                if (math.all(seg.Lo.xz < chunk + N + reach) && math.all(seg.Hi.xz >= chunk - reach)) return true;
            }

            for (int i = 0; i < b.SeaRoomCount; i++){
                if (!b.SeaRooms[i].Room) continue;
                Box(b.SeaRooms[i], chunk, reach, out int2 lo, out int2 hi);
                if (math.all(lo <= hi)) return true;
            }

            return false;
        }

        /// <summary>
        ///     Marks the sea caves' volume below <paramref name="wTop" /> in the skin's water grid (rows from
        ///     <paramref name="gLo" />, columns within <paramref name="reach" /> of the chunk); whether any voxel is.
        /// </summary>
        internal static bool MarkWater(ref DensityChunkBuffers b, int2 chunk, int reach, int gLo, int wTop, byte* grid, int gridSide, int gridRows,
            int gridMargin){
            bool any = false;
            for (int s = 0; s < b.SeaCaveSegmentCount; s++){
                SeaCavePath.Segment seg = b.SeaCaveSegments[s];
                int3 lo = math.max(seg.Lo, new int3(chunk.x - reach, gLo, chunk.y - reach));
                int3 hi = math.min(seg.Hi, new int3(chunk.x + N + reach - 1, wTop, chunk.y + N + reach - 1));
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++){
                    if (Taken(b, x, z)) continue;
                    byte* cell = grid + ((x - chunk.x + gridMargin) * gridSide + z - chunk.y + gridMargin) * gridRows;
                    for (int y = lo.y; y <= hi.y; y++){
                        if (!seg.Contains(new int3(x, y, z))) continue;
                        cell[y - gLo] = 1;
                        any = true;
                    }
                }
            }

            for (int i = 0; i < b.SeaRoomCount; i++){
                SeaCaveShapes.Space s = b.SeaRooms[i];
                if (!s.Room) continue;
                Box(s, chunk, reach, out int2 lo, out int2 hi);
                int last = math.min(wTop, s.Sea - 1);
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.y; z <= hi.y; z++){
                    if (!s.At(chunk.x + x, chunk.y + z, out SeaCaveShapes.Column column) || !column.Room || Taken(b, chunk.x + x, chunk.y + z)) continue;
                    byte* cell = grid + ((x + gridMargin) * gridSide + z + gridMargin) * gridRows;
                    for (int y = math.max(gLo, column.Low); y <= math.min(last, column.High); y++){
                        if (!s.TakesRoom(column, y)) continue;
                        cell[y - gLo] = 1;
                        any = true;
                    }
                }
            }

            return any;
        }

        /// <summary>Opens the sea caves (after the skin, before the aquifer) and seals them from the other caves.</summary>
        internal static void Carve(int2 chunk, int waterLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (b.SeaCaveSegmentCount + b.SeaRoomCount == 0) return;
            for (int s = 0; s < b.SeaCaveSegmentCount; s++){
                SeaCavePath.Segment seg = b.SeaCaveSegments[s];
                int3 lo = math.max(seg.Lo, new int3(chunk.x, CavePass.FloorY + 1, chunk.y));
                int3 hi = math.min(seg.Hi, new int3(chunk.x + N - 1, waterLevel - 1, chunk.y + N - 1));
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++){
                    int c = (x - chunk.x) * N + z - chunk.y;
                    if (b.Heightmap[c] >= waterLevel - 1 || Taken(b, x, z)) continue;
                    byte* column = b.Solid + c * H;
                    bool any = false;
                    for (int y = lo.y; y <= hi.y; y++){
                        if (column[y] != 1 || !seg.Contains(new int3(x, y, z))) continue;
                        column[y] = CavePass.Flooded;
                        // The sea caves are part of the raw carve: a voxel the skin refilled is carved again.
                        b.ClearCarveFlip(x - chunk.x, y, z - chunk.y);
                        counters.Caves.SeaCaveVoxels++;
                        any = true;
                    }

                    if (any) b.CutCells[((z - chunk.y) >> 2) * DensityLayout.CellColumns + ((x - chunk.x) >> 2)] = 1;
                }
            }

            for (int i = 0; i < b.SeaRoomCount; i++)
                if (b.SeaRooms[i].Room)
                    Open(b.SeaRooms[i], chunk, ref b, ref counters);
            Seal(chunk, waterLevel, ref b, ref counters);
        }

        private static void Open(in SeaCaveShapes.Space s, int2 chunk, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            Box(s, chunk, 0, out int2 lo, out int2 hi);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int c = x * N + z, top = b.Heightmap[c], cell = (z >> 2) * DensityLayout.CellColumns + (x >> 2);
                if (!s.Under(top) || !s.At(chunk.x + x, chunk.y + z, out SeaCaveShapes.Column column) || !column.Room || Taken(b, chunk.x + x, chunk.y + z)) continue;
                byte* solid = b.Solid + c * H;
                for (int y = math.max(CavePass.FloorY + 1, column.Low); y <= math.min(column.High + SeaCaveShapes.ThinRoof, top); y++){
                    byte now = y < s.Sea ? CavePass.Flooded : (byte)2;
                    if (solid[y] == 0 || solid[y] == now || !s.Opens(column, y, top)) continue;
                    solid[y] = now;
                    b.ClearCarveFlip(x, y, z);
                    b.CutCells[cell] = 1;
                    // The aquifer closes water over the sea's level that lies beside the air.
                    if (now == 2) b.CarvedBlocks[cell * DensityLayout.BlocksPerColumn + y / DensityLayout.BlockHeight] = 1;
                    counters.Caves.SeaRoomVoxels++;
                }
            }
        }

        /// <summary>
        ///     Turns other carved space within the seal's rock of the caves into rock: always beside their water, and beside their
        ///     air unless it is a way inland.
        /// </summary>
        private static void Seal(int2 chunk, int sea, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            // The caves' own voxels as bits over the chunk and the columns round it; the skin's grid is free again.
            ulong* own = (ulong*)b.SkinWater;
            UnsafeUtility.MemClear(own, SealSide * SealSide * Words * sizeof(ulong));
            int2 first = SealSide, last = -1;
            for (int s = 0; s < b.SeaCaveSegmentCount; s++){
                SeaCavePath.Segment seg = b.SeaCaveSegments[s];
                int3 lo = math.max(seg.Lo, new int3(chunk.x - SealReach, 0, chunk.y - SealReach));
                int3 hi = math.min(seg.Hi, new int3(chunk.x + N + SealReach - 1, sea - 1, chunk.y + N + SealReach - 1));
                if (math.any(lo.xz > hi.xz)) continue;
                first = math.min(first, lo.xz - chunk + SealReach);
                last = math.max(last, hi.xz - chunk + SealReach);
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++){
                    if (Taken(b, x, z)) continue;
                    ulong* bits = own + ((x - chunk.x + SealReach) * SealSide + z - chunk.y + SealReach) * Words;
                    for (int y = lo.y; y <= hi.y; y++)
                        if (seg.Contains(new int3(x, y, z)))
                            bits[y >> 6] |= 1ul << (y & 63);
                }
            }

            for (int i = 0; i < b.SeaRoomCount; i++){
                SeaCaveShapes.Space s = b.SeaRooms[i];
                if (!s.Room) continue;
                Box(s, chunk, SealReach, out int2 lo, out int2 hi);
                if (math.any(lo > hi)) continue;
                first = math.min(first, lo + SealReach);
                last = math.max(last, hi + SealReach);
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.y; z <= hi.y; z++){
                    if (!s.At(chunk.x + x, chunk.y + z, out SeaCaveShapes.Column column) || !column.Room || Taken(b, chunk.x + x, chunk.y + z)) continue;
                    ulong* bits = own + ((x + SealReach) * SealSide + z + SealReach) * Words;
                    int end = math.min(column.High, SealTop);
                    for (int y = math.max(0, column.Low); y <= end; y++)
                        if (s.TakesRoom(column, y))
                            bits[y >> 6] |= 1ul << (y & 63);
                }
            }

            first = math.max(first - 2 * SealReach, 0);
            last = math.min(last, N - 1);
            ulong* water = stackalloc ulong[Words], air = stackalloc ulong[Words], under = stackalloc ulong[Words];
            for (int w = 0; w < Words; w++) under[w] = Below(sea - 64 * w);
            for (int x = first.x; x <= last.x; x++)
            for (int z = first.y; z <= last.y; z++){
                int c = x * N + z;
                ulong any = 0;
                for (int w = 0; w < Words; w++) water[w] = air[w] = 0;
                for (int dx = -SealReach; dx <= SealReach; dx++)
                for (int dz = -SealReach; dz <= SealReach; dz++){
                    int across = dx * dx + dz * dz;
                    if (across > SealSquare) continue;
                    int up = across + 4 <= SealSquare ? 2 : across + 1 <= SealSquare ? 1 : 0;
                    ulong* bits = own + ((x + dx + SealReach) * SealSide + z + dz + SealReach) * Words;
                    for (int w = 0; w < Words; w++){
                        ulong wet = Grown(bits, under, ~0ul, 0ul, w, up), dry = Grown(bits, under, 0ul, ~0ul, w, up);
                        water[w] |= wet;
                        air[w] |= dry;
                        any |= wet | dry;
                    }
                }

                if (any == 0) continue;
                byte* solid = b.Solid + c * H;
                ulong* mine = own + ((x + SealReach) * SealSide + z + SealReach) * Words;
                for (int w = 0; w < Words; w++)
                    for (ulong bits = water[w] | air[w]; bits != 0; bits &= bits - 1){
                        int bit = math.tzcnt(bits), y = (w << 6) + bit;
                        byte old = solid[y];
                        if (old < 2 || old == CavePass.Flooded || y <= CavePass.FloorY || y > SealTop) continue;
                        int top = b.Heightmap[c];
                        if (y >= sea && ((mine[w] >> bit & 1ul) != 0 || y > top - SeaCaveShapes.ThinRoof && InRoof(b, chunk.x + x, y, chunk.y + z, top))) continue;
                        if ((water[w] >> bit & 1ul) == 0 && InLink(b, chunk.x + x, y, chunk.y + z, top)) continue;
                        solid[y] = 1;
                        b.TrackCarve(x, y, z, old, 1);
                        counters.Caves.SeaCaveSealVoxels++;
                    }
            }
        }

        /// <summary>The highest voxel the seal looks at: the sky over an inlet needs none.</summary>
        private const int SealTop = 64 * 5 - 1;

        /// <summary>The bits of the first <paramref name="count" /> voxels of a word.</summary>
        private static ulong Below(int count){
            return count <= 0 ? 0ul : count >= 64 ? ~0ul : (1ul << count) - 1;
        }

        /// <summary>Word <paramref name="w" /> of a column's water (or air) bits, grown <paramref name="up" /> voxels up and down.</summary>
        private static ulong Grown(ulong* bits, ulong* under, ulong wet, ulong dry, int w, int up){
            ulong here = bits[w] & (under[w] & wet | ~under[w] & dry);
            if (up == 0) return here;
            ulong low = w > 0 ? bits[w - 1] & (under[w - 1] & wet | ~under[w - 1] & dry) : 0ul;
            ulong high = w + 1 < Words ? bits[w + 1] & (under[w + 1] & wet | ~under[w + 1] & dry) : 0ul;
            ulong grown = here | here << 1 | low >> 63 | here >> 1 | high << 63;
            return up == 1 ? grown : grown | here << 2 | low >> 62 | here >> 2 | high << 62;
        }

        /// <summary>Whether a surf cave opened the voxel as the rest of a thin roof (<see cref="SeaCaveShapes.Space.Opens" />), which the bits do not hold.</summary>
        private static bool InRoof(in DensityChunkBuffers b, int x, int y, int z, int top){
            for (int i = 0; i < b.SeaRoomCount; i++)
                if (b.SeaRooms[i].Room && b.SeaRooms[i].At(x, z, out SeaCaveShapes.Column column) && b.SeaRooms[i].Opens(column, y, top))
                    return true;
            return false;
        }

        private static bool InLink(in DensityChunkBuffers b, int x, int y, int z, int top){
            for (int i = 0; i < b.SeaRoomCount; i++)
                if (b.SeaRooms[i].Link && b.SeaRooms[i].At(x, z, out SeaCaveShapes.Column column) && b.SeaRooms[i].TakesLink(column, y, top))
                    return true;
            return false;
        }

        /// <summary>The flora's carved test (§11.4) for the sea caves: the records reach as far round the chunk as any query.</summary>
        internal static void Queries(int2 chunk, int waterLevel, int3* queries, short* tops, byte* carved, int count, ref DensityChunkBuffers b){
            if (b.SeaCaveSegmentCount + b.SeaRoomCount == 0) return;
            for (int i = 0; i < count; i++){
                int3 q = queries[i];
                if (carved[i] != 0 || q.y <= CavePass.FloorY) continue;
                int3 w = new(chunk.x + q.x, q.y, chunk.y + q.z);
                bool any = false;
                if (q.y < waterLevel && tops[i] < waterLevel - 1)
                    for (int s = 0; s < b.SeaCaveSegmentCount && !any; s++) any = b.SeaCaveSegments[s].Contains(w);
                for (int s = 0; s < b.SeaRoomCount && !any; s++) any = SeaCaveShapes.Contains(b.SeaRooms[s], w.x, w.y, w.z, tops[i]);
                if (any && !Taken(b, w.x, w.z)) carved[i] = 1;
            }
        }

        /// <summary>Whether voxel (x, y, z) of the world is ground of a surf cave: no pool, terrace or decor there.</summary>
        internal static bool OwnFloor(in DensityChunkBuffers b, int x, int y, int z){
            for (int i = 0; i < b.SeaRoomCount; i++)
                if (b.SeaRooms[i].Kind == SeaCaveKind.Surf && b.SeaRooms[i].OwnFloor(x, y, z))
                    return true;
            return false;
        }

        /// <summary>Whether the sea in an inlet lies open to the sky at column <paramref name="c" />, whose ground ended over it.</summary>
        internal static bool Inlet(in DensityChunkBuffers b, int c, int surface){
            byte* solid = b.Solid + c * H;
            if (b.SeaRoomCount == 0 || solid[surface] != CavePass.Flooded) return false;
            for (int y = surface + 1; y <= b.Heightmap[c]; y++)
                if (solid[y] == 1)
                    return false;
            return true;
        }

        /// <summary>Whether another feature shapes the ground of world column (x, z): no sea cave there.</summary>
        internal static bool Taken(in DensityChunkBuffers b, int x, int z){
            return b.FeatureNodes != 0 && FeatureField.InsideShape(b.Features, b.FeatureCount, b.FeatureTypes, x, z);
        }

        /// <summary>The columns of a cave's box in the chunk and <paramref name="ring" /> columns round it, from the chunk's first.</summary>
        internal static void Box(in SeaCaveShapes.Space s, int2 chunk, int ring, out int2 lo, out int2 hi){
            s.Bounds(out lo, out hi);
            lo = math.max(-ring, lo - chunk);
            hi = math.min(N - 1 + ring, hi - chunk);
        }
    }
}
