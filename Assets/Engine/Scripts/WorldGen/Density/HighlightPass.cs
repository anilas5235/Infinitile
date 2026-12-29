using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Geology;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The cave highlights (§10.19, W2-CAV-02: features carve), in steps of the cave passes. Each reads the chunk's feature
    ///     list and the world position alone, so both chunks at a seam write the same voxels; a chunk that lists no highlight
    ///     does nothing.
    ///     <list type="bullet">
    ///         <item><see cref="Biomes" />, after the cave biomes: the cells round a dome or a mossy lake take its cave biome.</item>
    ///         <item><see cref="Carve" />, after the dolines: its space, carved air before the rock skin keeps it from the sea and the rivers.</item>
    ///         <item>
    ///             <see cref="Hold" />, before the aquifer: its open voxels take the class <see cref="Held" />, which the aquifer
    ///             passes over, so its cells and walls never divide a hall.
    ///         </item>
    ///         <item>
    ///             <see cref="Fill" />, after the aquifer: they become air, or the lake's water or lava, and what other
    ///             carvers left beside and under a lake becomes rock: water keeps the caves' rock skin
    ///             (<see cref="WaterSkinPass.Width" />), and no lava of the aquifer touches a highlight.
    ///         </item>
    ///     </list>
    ///     The highlights' voxels are part of the raw carve (<see cref="DensityChunkBuffers.RawCarved" />), the rock round them a change after it.
    /// </summary>
    internal static unsafe class HighlightPass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Words = DensityChunkBuffers.CarveFlipWords;

        /// <summary><see cref="DensityChunkBuffers.Solid" /> class of a highlight's open voxel between <see cref="Hold" /> and <see cref="Fill" />; no other pass sees it.</summary>
        public const byte Held = 6;

        /// <summary>How thick the rock between a lava lake and another cave is.</summary>
        private const float LavaShell = 1.5f;

        /// <summary>How far a geode's origin lies from a highlight: its reach, and the lake's bed.</summary>
        private const float GeodeRoom = Jobs.Chunk.ChunkPasses.GeodeReach + 2f;

        internal static bool Is(ref DensityChunkBuffers b, in Feature f){
            return b.FeatureTypes[f.Type].Shape == (byte)FeatureShape.Highlight && f.ShapeRadius > 0;
        }

        /// <summary>The cave biome of the cells round the listed highlights, in the chunk and <paramref name="ring" /> cells round it.</summary>
        internal static void Biomes(int2 chunk, int ring, ref DensityChunkBuffers b){
            if (b.Highlights == 0) return;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (!Is(ref b, f)) continue;
                CaveBiome biome = HighlightShapes.Biome(f);
                if (biome == CaveBiome.Stone) continue;
                HighlightShapes.Space s = HighlightShapes.Space.Of(f);
                // The list reaches farther than the cave biome.
                const float middle = .5f * N;
                if (math.any(math.abs((float2)chunk + middle - s.Middle) > middle + CaveBiomes.Cell * ring + s.Half + HighlightShapes.BiomeMargin)) continue;
                int low = math.max(0, (int)(s.Foot - s.Depth - HighlightShapes.BiomeMargin) / CaveBiomes.Cell - 1);
                int high = math.min(CaveBiomes.CellsY - 1, (int)(s.Top + HighlightShapes.BiomeMargin) / CaveBiomes.Cell + 1);
                for (int x = -ring; x < CaveBiomes.CellsXZ + ring; x++)
                for (int z = -ring; z < CaveBiomes.CellsXZ + ring; z++)
                for (int y = low; y <= high; y++){
                    const int half = CaveBiomes.Cell / 2;
                    if (s.Dresses(new float3(chunk.x + CaveBiomes.Cell * x + half, CaveBiomes.Cell * y + half, chunk.y + CaveBiomes.Cell * z + half)))
                        b.CaveBiomes[CaveBiomes.PaddedIndex(x, y, z)] = (byte)biome;
                }
            }
        }

        /// <summary>Carves the listed highlights and marks their voxels (<see cref="DensityChunkBuffers.DressMasks" />, free until the dressing).</summary>
        internal static void Carve(int2 chunk, int lavaLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            b.HighlightVoxels = 0;
            if (b.Highlights == 0) return;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (!Is(ref b, f)) continue;
                HighlightShapes.Space s = HighlightShapes.Space.Of(f);
                s.Bounds(out int2 lo, out int2 hi);
                lo = math.max(0, lo - chunk);
                hi = math.min(N - 1, hi - chunk);
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.y; z <= hi.y; z++){
                    if (!s.At(chunk.x + x, chunk.y + z, out HighlightShapes.Column column)) continue;
                    int c = x * N + z, top = math.min(column.High, (int)(b.Heightmap[c] - HighlightShapes.ColumnRoof));
                    int cell = (z >> 2) * DensityLayout.CellColumns + (x >> 2);
                    byte* solid = b.Solid + c * H;
                    for (int y = math.max(CavePass.FloorY + 1, column.Low); y <= top; y++){
                        if (solid[y] == 0 || !s.Takes(column, y)) continue;
                        if (b.HighlightVoxels == 0) UnsafeUtility.MemClear(b.DressMasks, DensityLayout.Columns * Words * sizeof(ulong));
                        b.HighlightVoxels++;
                        b.DressMasks[c * Words + (y >> 6)] |= 1ul << (y & 63);
                        if (solid[y] != 1) continue;
                        b.CutCells[cell] = 1;
                        if (y <= lavaLevel) solid[y] = 3;
                        else{
                            solid[y] = 2;
                            b.CarvedBlocks[cell * DensityLayout.BlocksPerColumn + y / DensityLayout.BlockHeight] = 1;
                        }
                    }
                }
            }

            counters.Caves.HighlightVoxels += b.HighlightVoxels;
        }

        /// <summary>The highlights' voxels that the rock skin left open, out of the aquifer's hands.</summary>
        internal static void Hold(ref DensityChunkBuffers b){
            if (b.HighlightVoxels == 0) return;
            for (int c = 0; c < DensityLayout.Columns; c++)
            for (int w = 0; w < Words; w++)
                for (ulong bits = b.DressMasks[c * Words + w]; bits != 0; bits &= bits - 1){
                    byte* voxel = b.Solid + c * H + (w << 6) + math.tzcnt(bits);
                    // Lava at the caves' lava level stays, and so does the water of a sea cave.
                    if (*voxel == 2) *voxel = Held;
                }
        }

        /// <summary>The highlights' air and lakes, and the rock round them.</summary>
        internal static void Fill(in CaveConfig caves, uint seed, int2 chunk, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (b.Highlights == 0) return;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (!Is(ref b, f)) continue;
                HighlightShapes.Space s = HighlightShapes.Space.Of(f);
                bool water = f.Fluid == (byte)LocalFluidKind.Water, lake = s.Level >= 0, crystal = s.Kind == HighlightKind.CrystalCave;
                byte fluid = water ? CavePass.Flooded : (byte)3;
                s.Bounds(out int2 lo, out int2 hi);
                int pad = lake ? HighlightShapes.ShellReach : crystal ? 2 * (int)math.ceil(HighlightShapes.Skin) : 1;
                lo = math.max(0, lo - pad - chunk);
                hi = math.min(N - 1, hi + pad - chunk);
                float end = s.TubeY + s.Slope * s.TubeLength;
                int low = math.max(CavePass.FloorY + 1, (int)(math.min(s.Foot - (lake ? HighlightShapes.ShellReach + s.Depth : 0f), math.min(s.TubeY, end)) - 5f));
                int high = math.min(H - 1, (int)s.Highest + (crystal ? 2 * (int)math.ceil(HighlightShapes.Skin) : 2));
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.y; z <= hi.y; z++){
                    int c = x * N + z, wx = chunk.x + x, wz = chunk.y + z;
                    byte* solid = b.Solid + c * H;
                    bool any = s.At(wx, wz, out HighlightShapes.Column column);
                    for (int y = low; y <= high; y++){
                        byte old = solid[y];
                        if (old < 2 || old == CavePass.Flooded) continue;
                        if (old == Held){
                            if (any && s.Wet(column, y)) solid[y] = fluid;
                            continue;
                        }

                        if (Own(b, c, y)) continue;
                        bool rock = lake && s.NearLake(wx, y, wz, water ? WaterSkinPass.Width(new int3(wx, y, wz), seed, caves.WaterSkin) : LavaShell) ||
                                    any && s.Under(column, y) || crystal && s.InSkin(wx, y, wz) || old == 3 && y > caves.LavaLevel && Beside(s, wx, y, wz);
                        if (!rock) continue;
                        solid[y] = 1;
                        b.TrackCarve(x, y, z, old, 1);
                        counters.Caves.HighlightSealVoxels++;
                    }
                }
            }

            if (b.HighlightVoxels == 0) return;
            for (int c = 0; c < DensityLayout.Columns; c++)
            for (int w = 0; w < Words; w++)
                for (ulong bits = b.DressMasks[c * Words + w]; bits != 0; bits &= bits - 1){
                    byte* voxel = b.Solid + c * H + (w << 6) + math.tzcnt(bits);
                    if (*voxel == Held) *voxel = 2;
                }
        }

        private static bool Own(in DensityChunkBuffers b, int c, int y){
            return b.HighlightVoxels != 0 && (b.DressMasks[c * Words + (y >> 6)] >> (y & 63) & 1ul) != 0;
        }

        /// <summary>Whether a voxel next to (x, y, z) is the highlight's own; also one the rock skin closed again, so the answer needs no neighbour.</summary>
        private static bool Beside(in HighlightShapes.Space s, int x, int y, int z){
            if (s.At(x, z, out HighlightShapes.Column column) && (s.Takes(column, y - 1) || s.Takes(column, y + 1))) return true;
            return s.At(x - 1, z, out column) && s.Takes(column, y) || s.At(x + 1, z, out column) && s.Takes(column, y) ||
                   s.At(x, z - 1, out column) && s.Takes(column, y) || s.At(x, z + 1, out column) && s.Takes(column, y);
        }

        /// <summary>The flora's carved test (§11.4) for the highlights, as <see cref="DolineCarvePass.Queries" />.</summary>
        internal static void Queries(int2 chunk, int3* queries, short* tops, byte* carved, int count, ref DensityChunkBuffers b){
            if (b.Highlights == 0) return;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (!Is(ref b, f)) continue;
                for (int q = 0; q < count; q++)
                    if (carved[q] == 0 && HighlightShapes.Contains(f, chunk.x + queries[q].x, queries[q].y, chunk.y + queries[q].z, tops[q]))
                        carved[q] = 1;
            }
        }

        /// <summary>
        ///     Whether a geode with its origin at <paramref name="at" /> would reach a listed highlight, whose rooms and lake beds hold none.
        ///     A geode's origin lies near enough to the chunk that every highlight it could reach is listed.
        /// </summary>
        internal static bool Reaches(in DensityChunkBuffers b, int3 at){
            if (b.Highlights == 0) return false;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Highlight || f.ShapeRadius <= 0) continue;
                HighlightShapes.Space s = HighlightShapes.Space.Of(f);
                s.Bounds(out int2 lo, out int2 hi);
                if (math.all(at.xz >= lo - (int)GeodeRoom) && math.all(at.xz <= hi + (int)GeodeRoom) &&
                    at.y > s.Lowest - GeodeRoom && at.y < s.Highest + GeodeRoom) return true;
            }

            return false;
        }
    }
}
