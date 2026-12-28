using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>The cave biomes (WorldGen v2 §10.19), as the store holds them.</summary>
    public enum CaveBiome : byte{
        Stone = 0,
        Mossy = 1,
        Karst = 2,
        Ice = 3,
        Volcanic = 4
    }

    /// <summary>
    ///     The lattice slots of the graph's cave-biome column weights (AD-263: the climate and province side of the form
    ///     weights) and the noise that breaks the biomes into patches; <see cref="None" /> when the graph lacks one of them.
    /// </summary>
    public struct CaveBiomeSlots{
        public int Volcanic, Ice, Mossy, Karst;

        /// <summary>The noise entry of the patch noise (<see cref="GraphOutputs.CavePatch" />).</summary>
        public int PatchEntry;

        public readonly bool IsCreated => PatchEntry >= 0;

        public static CaveBiomeSlots None => new(){ Volcanic = -1, Ice = -1, Mossy = -1, Karst = -1, PatchEntry = -1 };

        /// <summary>The slots of <paramref name="graph" />; the patch noise's entry is <paramref name="patchEntry" />.</summary>
        public static CaveBiomeSlots Of(CompiledNoiseGraph graph, int patchEntry){
            int[] s = new int[GraphOutputs.CaveBiomes.Length];
            for (int k = 0; k < s.Length; k++){
                if (graph.Output(GraphOutputs.CaveBiomes[k]) is not{ BoundOnly: false, Is3D: false, LatticeValue: >= 0 } o) return None;
                s[k] = o.LatticeValue;
            }

            return patchEntry < 0 ? None : new CaveBiomeSlots{ Volcanic = s[0], Ice = s[1], Mossy = s[2], Karst = s[3], PatchEntry = patchEntry };
        }
    }

    /// <summary>
    ///     The cave biome of a place (§10.19, AD-110…113): one pure function of world position, shared by the chunk, the
    ///     report, locate and the tools. A cell of 8 × 8 × 8 blocks has the biome of its centre: the column weights from P1's
    ///     lattice, each inside its depth interval and from what the earlier ones left (volcanic, ice, mossy, karst: the order
    ///     and the intervals of the form weights in the graph), of which the largest is a candidate, and a 3D patch noise that
    ///     has to pass a threshold falling with that weight, so a biome thins out where its weight fades and never fills its
    ///     whole region. Everything else is stone. A voxel reads the cell at its position moved by <see cref="Jitter" />, so
    ///     the 8³ grid does not show.
    /// </summary>
    public static unsafe class CaveBiomes{
        /// <summary>Blocks along the side of a cell.</summary>
        public const int Cell = 8;

        /// <summary>Cells of a chunk along x and z, up to the generation top, and together.</summary>
        public const int CellsXZ = DensityLayout.ChunkSize / Cell, CellsY = 48, Cells = CellsXZ * CellsXZ * CellsY;

        /// <summary>Cells of the chunk and one cell around it, which <see cref="Jitter" /> can reach.</summary>
        public const int PaddedXZ = CellsXZ + 2, PaddedCells = PaddedXZ * PaddedXZ * CellsY;

        /// <summary>Biomes with stone.</summary>
        public const int Count = 5;

        /// <summary>The names <c>locate</c> and the report use, by biome.</summary>
        public static readonly string[] Names ={ "cave_stone", "cave_mossy", "cave_karst", "cave_ice", "cave_volcanic" };

        /// <summary>
        ///     The depth intervals in blocks under preliminary_surface (AD-113, AD-263): no biome in the top 0.1 · 128, the ice
        ///     caves from 0.05 to 0.5, the mossy ones from 0.2 to 0.9; the volcanic ones up to y 50. The middles of the
        ///     fades of the form weights in the graph.
        /// </summary>
        public const float MinDepth = 12.8f, IceMin = 6.4f, IceMax = 64f, MossyMin = 25.6f, MossyMax = 115.2f;

        public const float VolcanicTop = 50f;

        /// <summary>How far to the sides the ground has to cover an ice cell, in lattice points of 4 blocks (<see cref="IceTop" />).</summary>
        public const int IceSlopeReach = 3;

        /// <summary>What the patch noise has to pass where a biome's weight is 1; 1 (no patch) where it is 0.</summary>
        public const float MossyPatch = -0.5f, KarstPatch = -0.5f, IcePatch = -0.25f, VolcanicPatch = 0.4f;

        /// <summary>
        ///     How far the patch noise moves the inner depth limits: without it a biome ends in a level line of a hundred blocks
        ///     under flat ground. Less than the distance from the ice and mossy limits to the top 0.1 · 128.
        /// </summary>
        public const float LimitSway = 10f;

        /// <summary>The farthest a voxel's lookup moves along each axis.</summary>
        public const int JitterReach = AquiferPass.WarpAmplitude;

        private const uint JitterSalt = 0x7C41D9A3u;

        /// <summary>The index of cell (<paramref name="x" />, <paramref name="y" />, <paramref name="z" />) of a chunk in its store.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Index(int x, int y, int z){
            return (x * CellsXZ + z) * CellsY + y;
        }

        /// <summary>The index of a chunk's cell (−1 … <see cref="CellsXZ" /> along x and z) in the padded store.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int PaddedIndex(int x, int y, int z){
            return ((x + 1) * PaddedXZ + z + 1) * CellsY + y;
        }

        /// <summary>
        ///     What is left of the column weights (volcanic, ice, mossy, karst) at height <paramref name="y" /> with
        ///     preliminary_surface at <paramref name="surface" />: each inside its interval, from what the earlier ones left.
        ///     <paramref name="sway" /> moves the inner limits by blocks, never the ones toward the surface (AD-113).
        /// </summary>
        public static float4 Weights(float4 column, float surface, float y, float sway = 0f){
            float d = surface - y;
            float volcanic = d >= MinDepth && y <= VolcanicTop + sway ? column.x : 0f;
            float rest = 1f - volcanic;
            float ice = d >= IceMin && d <= IceMax + sway ? rest * column.y : 0f;
            float mossy = d >= MossyMin + sway && d <= MossyMax + sway ? rest * column.z : 0f;
            float karst = d >= MinDepth ? math.max(0f, rest - ice - mossy) * column.w : 0f;
            return new float4(volcanic, ice, mossy, karst);
        }

        /// <summary>The largest weight and its biome; stone with weight 0 where all are 0.</summary>
        private static CaveBiome Candidate(float4 weights, out float weight){
            CaveBiome biome = CaveBiome.Stone;
            weight = 0f;
            if (weights.x > weight) (biome, weight) = (CaveBiome.Volcanic, weights.x);
            if (weights.y > weight) (biome, weight) = (CaveBiome.Ice, weights.y);
            if (weights.z > weight) (biome, weight) = (CaveBiome.Mossy, weights.z);
            if (weights.w > weight) (biome, weight) = (CaveBiome.Karst, weights.w);
            return biome;
        }

        private static float PatchMin(CaveBiome biome){
            return biome switch{
                CaveBiome.Mossy => MossyPatch,
                CaveBiome.Karst => KarstPatch,
                CaveBiome.Ice => IcePatch,
                _ => VolcanicPatch
            };
        }

        /// <summary>The biome at a place with column weights <paramref name="column" />, where the patch noise is <paramref name="patch" />.</summary>
        public static CaveBiome At(float4 column, float surface, float y, float patch){
            CaveBiome biome = Candidate(Weights(column, surface, y, patch * LimitSway), out float weight);
            return biome != CaveBiome.Stone && patch > math.lerp(1f, PatchMin(biome), weight) ? biome : CaveBiome.Stone;
        }

        /// <summary>
        ///     The highest cell centre with ice in the column of lattice point <paramref name="l" />: <see cref="IceMin" />
        ///     under the lowest preliminary_surface within <see cref="IceSlopeReach" /> lattice points, so the ice caves keep
        ///     inside the mountain and never show at a cliff. The lattice holds these points for every cell of the ring; past
        ///     its edge the reach shrinks.
        /// </summary>
        private static float IceTop(float* surface, int l){
            const int size = DensityLayout.LatticeSize;
            int i = l % size, j = l / size;
            float low = surface[l];
            for (int b = math.max(0, j - IceSlopeReach); b <= math.min(size - 1, j + IceSlopeReach); b++)
            for (int a = math.max(0, i - IceSlopeReach); a <= math.min(size - 1, i + IceSlopeReach); a++)
                low = math.min(low, surface[b * size + a]);
            return low - IceMin;
        }

        /// <summary>The cell a voxel at world position <paramref name="p" /> reads (AD-112), in world cells.</summary>
        public static int3 CellOf(int3 p, uint seed){
            return CellOf(p, JitterBox(p, seed));
        }

        /// <summary>The same with the <see cref="JitterBox" /> of the voxel's 4 × 8 × 4 block, for a walk block by block.</summary>
        public static int3 CellOf(int3 p, in AquiferPass.WarpBox jitter){
            int3 q = p + Jitter(p, jitter);
            return new int3(q.x >> 3, math.clamp(q.y >> 3, 0, CellsY - 1), q.z >> 3);
        }

        /// <summary>
        ///     What moves the lookups of the 4 × 8 × 4 block that holds <paramref name="p" />: a value noise with a point on
        ///     every corner of the 8³ cells, 2 to <see cref="JitterReach" /> blocks strong on each axis there. The aquifer's own
        ///     warp has every second plane of cell faces halfway between its points, where it nearly cancels out, so those
        ///     faces would stay flat for a hundred blocks.
        /// </summary>
        public static AquiferPass.WarpBox JitterBox(int3 p, uint seed){
            int3 o = p & new int3(~3, ~7, ~3);
            seed ^= JitterSalt;
            AquiferPass.WarpBox box = default;
            Side(o, seed, out box.C000, out box.C010, out box.C001, out box.C011);
            Side(o + new int3(4, 0, 0), seed, out box.C100, out box.C110, out box.C101, out box.C111);
            return box;
        }

        /// <summary>The four corners of a block on the plane of its lowest voxel <paramref name="o" />'s x: names as (y, z).</summary>
        private static void Side(int3 o, uint seed, out int3 y0Z0, out int3 y1Z0, out int3 y0Z1, out int3 y1Z1){
            int3 up = new(0, 8, 0), on = new(0, 0, 4);
            y0Z0 = JitterCorner(o, seed);
            y1Z0 = JitterCorner(o + up, seed);
            y0Z1 = JitterCorner(o + on, seed);
            y1Z1 = JitterCorner(o + up + on, seed);
        }

        /// <summary>The jitter at a block's corner in 1 / WarpUnit blocks: at a cell's corner its own value, halfway between two the mean.</summary>
        private static int3 JitterCorner(int3 p, uint seed){
            int3 g = p >> 3;
            bool halfX = (p.x & 4) != 0, halfZ = (p.z & 4) != 0;
            int3 v = JitterPoint(g, seed);
            if (halfX) v += JitterPoint(g + new int3(1, 0, 0), seed);
            if (halfZ) v += JitterPoint(g + new int3(0, 0, 1), seed);
            if (halfX && halfZ) v += JitterPoint(g + new int3(1, 0, 1), seed);
            return v >> ((halfX ? 1 : 0) + (halfZ ? 1 : 0));
        }

        /// <summary>The jitter at a cell's corner: per axis a random sign and 2 to 4 blocks.</summary>
        private static int3 JitterPoint(int3 g, uint seed){
            uint h = math.hash(new int4(g, (int)seed));
            // The sum alone turns the top bits in step with the coordinates: neighbours would take opposite signs.
            h ^= h >> 15;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            int3 size = new((int)(h & 127u), (int)((h >> 7) & 127u), (int)((h >> 14) & 127u));
            int3 sign = new int3((int)((h >> 24) & 1u), (int)((h >> 25) & 1u), (int)((h >> 26) & 1u)) * 2 - 1;
            return sign * (128 + size) * (JitterReach * AquiferPass.WarpUnit / 256);
        }

        /// <summary>How far the lookup of a voxel moves, at most <see cref="JitterReach" /> blocks per axis.</summary>
        public static int3 Jitter(int3 p, in AquiferPass.WarpBox box){
            return (box.At(p.x & 3, p.y & 7, p.z & 3) + AquiferPass.WarpUnit / 2) >> 6;
        }

        /// <summary>
        ///     The cave biome of world cell <paramref name="cell" /> from the padded lattice of the chunk at <paramref name="origin" />,
        ///     as <see cref="Fill" /> computes it: a pure function of the cell for every cell whose centre column the lattice holds
        ///     (up to four cells beyond the chunk on each side); stone beyond that. Only the ice at a slope reads the
        ///     lattice around the cell too (<see cref="IceTop" />) and is certain up to two cells beyond the chunk.
        /// </summary>
        public static CaveBiome CellBiome(in DensityTerrainGraph terrain, uint seed, int2 origin, float* lattice, int3 cell){
            CaveBiomeSlots s = terrain.CaveBiomes;
            if (!s.IsCreated || lattice == null) return CaveBiome.Stone;
            const int size = DensityLayout.LatticeSize, plane = size * size, step = Cell / GraphLimits.LatticeStride;
            const int first = DensityLayout.Padding / GraphLimits.LatticeStride + step / 2;
            int x = cell.x - (origin.x >> 3), z = cell.z - (origin.y >> 3);
            int lx = first + step * x, lz = first + step * z;
            if (lx < 0 || lz < 0 || lx >= size || lz >= size) return CaveBiome.Stone;
            int l = lz * size + lx;
            float4 column = new(lattice[s.Volcanic * plane + l], lattice[s.Ice * plane + l], lattice[s.Mossy * plane + l], lattice[s.Karst * plane + l]);
            if (!math.any(column > 0f)) return CaveBiome.Stone;
            float surface = lattice[terrain.PreliminarySurface * plane + l];
            int top = math.min(CellsY - 1, (int)math.floor((surface - IceMin - Cell / 2) / Cell));
            if (cell.y > top) return CaveBiome.Stone;
            NoiseEntry entry = terrain.Graph.Entries[s.PatchEntry];
            NoiseOctave* octaves = (NoiseOctave*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(terrain.Graph.Octaves);
            float2 at = (float2)(cell.xz * Cell) + Cell / 2;
            float centre = Cell * cell.y + Cell / 2;
            float patch = GraphKernels.NoiseReference(entry, octaves, at.x, new float4(centre), at.y, seed).x;
            CaveBiome biome = At(column, surface, centre, patch);
            return biome == CaveBiome.Ice && centre > IceTop(lattice + terrain.PreliminarySurface * plane, l) ? CaveBiome.Stone : biome;
        }

        /// <summary>
        ///     The cells of the chunk at <paramref name="origin" /> from P1's padded lattice, with <paramref name="ring" /> 1 also
        ///     the cells around it, into the padded store <paramref name="cells" /> (<see cref="PaddedIndex" />). A cell's
        ///     centre column (8k + 4) is a lattice point, so neighbours compute the same cells.
        /// </summary>
        public static void Fill(in DensityTerrainGraph terrain, uint seed, int2 origin, float* lattice, int ring, byte* cells, ref CaveWorkCounters counters){
            UnsafeUtility.MemClear(cells, PaddedCells);
            CaveBiomeSlots s = terrain.CaveBiomes;
            if (!s.IsCreated) return;
            const int size = DensityLayout.LatticeSize, plane = size * size, step = Cell / GraphLimits.LatticeStride;
            const int first = DensityLayout.Padding / GraphLimits.LatticeStride + step / 2;
            NoiseEntry entry = terrain.Graph.Entries[s.PatchEntry];
            NoiseOctave* octaves = (NoiseOctave*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(terrain.Graph.Octaves);
            for (int x = -ring; x < CellsXZ + ring; x++)
            for (int z = -ring; z < CellsXZ + ring; z++){
                int l = (first + step * z) * size + first + step * x;
                float4 column = new(lattice[s.Volcanic * plane + l], lattice[s.Ice * plane + l], lattice[s.Mossy * plane + l], lattice[s.Karst * plane + l]);
                if (!math.any(column > 0f)) continue;
                float surface = lattice[terrain.PreliminarySurface * plane + l];
                int top = math.min(CellsY - 1, (int)math.floor((surface - IceMin - Cell / 2) / Cell));
                float iceTop = column.y > 0f ? IceTop(lattice + terrain.PreliminarySurface * plane, l) : float.MaxValue;
                float2 at = origin + Cell * new float2(x, z) + Cell / 2;
                for (int y = 0; y <= top; y += 4){
                    float4 centre = Cell * (y + new float4(0f, 1f, 2f, 3f)) + Cell / 2;
                    bool any = false;
                    for (int i = 0; i < 4; i++) // the two ends of the sway cover every limit between them
                        any |= math.any(Weights(column, surface, centre[i], LimitSway) > 0f) || math.any(Weights(column, surface, centre[i], -LimitSway) > 0f);
                    if (!any) continue;
                    float4 patch = GraphKernels.NoiseReference(entry, octaves, at.x, centre, at.y, seed);
                    counters.BiomePatches += 4;
                    for (int i = 0; i < 4 && y + i <= top; i++){
                        CaveBiome biome = At(column, surface, centre[i], patch[i]);
                        if (biome == CaveBiome.Stone || biome == CaveBiome.Ice && centre[i] > iceTop) continue;
                        cells[PaddedIndex(x, y + i, z)] = (byte)biome;
                        if (x >= 0 && z >= 0 && x < CellsXZ && z < CellsXZ) counters.BiomeCells++;
                    }
                }
            }
        }
    }
}
