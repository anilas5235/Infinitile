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

        /// <summary>What the patch noise has to pass where a biome's weight is 1; 1 (no patch) where it is 0.</summary>
        public const float MossyPatch = -0.32f, KarstPatch = -0.35f, IcePatch = -0.25f, VolcanicPatch = 0.4f;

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
        /// </summary>
        public static float4 Weights(float4 column, float surface, float y){
            float d = surface - y;
            float volcanic = d >= MinDepth && y <= VolcanicTop ? column.x : 0f;
            float rest = 1f - volcanic;
            float ice = d >= IceMin && d <= IceMax ? rest * column.y : 0f;
            float mossy = d >= MossyMin && d <= MossyMax ? rest * column.z : 0f;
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
            CaveBiome biome = Candidate(Weights(column, surface, y), out float weight);
            return biome != CaveBiome.Stone && patch > math.lerp(1f, PatchMin(biome), weight) ? biome : CaveBiome.Stone;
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
        ///     What moves the lookups of the 4 × 8 × 4 block that holds <paramref name="p" />: the integer value noise the
        ///     aquifer's walls bend by (<see cref="AquiferPass.WarpBox" />), with its own seed.
        /// </summary>
        public static AquiferPass.WarpBox JitterBox(int3 p, uint seed){
            return AquiferPass.WarpBox.Of(p & new int3(~3, ~7, ~3), seed ^ JitterSalt);
        }

        /// <summary>How far the lookup of a voxel moves, at most <see cref="JitterReach" /> blocks per axis.</summary>
        public static int3 Jitter(int3 p, in AquiferPass.WarpBox box){
            return (box.At(p.x & 3, p.y & 7, p.z & 3) + AquiferPass.WarpUnit / 2) >> 6;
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
                float2 at = origin + Cell * new float2(x, z) + Cell / 2;
                for (int y = 0; y <= top; y += 4){
                    float4 centre = Cell * (y + new float4(0f, 1f, 2f, 3f)) + Cell / 2;
                    bool any = false;
                    for (int i = 0; i < 4; i++) any |= Candidate(Weights(column, surface, centre[i]), out _) != CaveBiome.Stone;
                    if (!any) continue;
                    float4 patch = GraphKernels.NoiseReference(entry, octaves, at.x, centre, at.y, seed);
                    counters.BiomePatches += 4;
                    for (int i = 0; i < 4 && y + i <= top; i++){
                        CaveBiome biome = At(column, surface, centre[i], patch[i]);
                        if (biome == CaveBiome.Stone) continue;
                        cells[PaddedIndex(x, y + i, z)] = (byte)biome;
                        if (x >= 0 && z >= 0 && x < CellsXZ && z < CellsXZ) counters.BiomeCells++;
                    }
                }
            }
        }
    }
}
