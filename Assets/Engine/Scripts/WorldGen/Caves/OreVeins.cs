using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Noise;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     One ore vein: a random walk of <see cref="Size" /> voxels from <see cref="Seed" />, every roll from
    ///     <see cref="Hash" />. <see cref="OreVeins.Begin" /> starts it, <see cref="OreVeins.Voxel" /> walks it.
    /// </summary>
    public struct OreVein{
        public int3 Seed;
        public int Size;
        public uint Hash;
    }

    /// <summary>
    ///     Ore veins in the rock: the world is cut into cubic cells of <see cref="CellSize" />, and every cell holds
    ///     a hashed number of vein seeds per ore rule (mean <c>VeinsPerCell</c>). A vein is a random walk of a hashed
    ///     length that steps one block along a hashed axis each time, so it stays a small blob around its seed (like
    ///     the ore blobs of Minecraft's generator, after the depth-picked ores of Infinitile v0.3.0,
    ///     ChunkGenerationCavesOres.PlaceOres). Rules apply in list order and each replaces only its host voxel, within
    ///     its y range. No per-voxel noise: a vein is a handful of hashes.
    /// </summary>
    public static class OreVeins{
        /// <summary>Edge in blocks of the cubic cells that hold the vein seeds.</summary>
        public const int CellSize = 16;

        private const int RollSeedX = 0;
        private const int RollSeedY = 1;
        private const int RollSeedZ = 2;
        private const int RollSize = 3;

        /// <summary>Number of veins of <paramref name="rule" /> in cell <paramref name="cell" />: the whole part of VeinsPerCell, plus one with its fraction.</summary>
        public static int Count(int3 cell, int rule, in OreRuleDef def, in WorldGenConfig cfg){
            return Count(CellHash(cell, cfg), rule, def);
        }

        /// <summary><see cref="Count(int3, int, in OreRuleDef, in WorldGenConfig)" /> from the cell's <see cref="CellHash" />, computed once for every rule.</summary>
        public static int Count(uint cellHash, int rule, in OreRuleDef def){
            return CountFrom(CountPrefix(rule), cellHash, def);
        }

        /// <summary>What <see cref="Count(uint, int, in OreRuleDef)" />'s roll hashes of the rule, before the cell: the same for every cell.</summary>
        public static uint CountPrefix(int rule){
            return Hash.Prefix(rule, 0, HashSalts.OreCount);
        }

        /// <summary><see cref="Count(uint, int, in OreRuleDef)" /> from the rule's <see cref="CountPrefix" />.</summary>
        public static int CountFrom(uint prefix, uint cellHash, in OreRuleDef def){
            float whole = math.floor(def.VeinsPerCell);
            float roll = Hash.To01(Hash.Mix(prefix ^ cellHash));
            return (int)whole + (roll < def.VeinsPerCell - whole ? 1 : 0);
        }

        /// <summary>The hash of an ore cell that <see cref="Count(uint, int, in OreRuleDef)" /> and <see cref="Begin(uint, int3, int, int, in OreRuleDef)" /> roll from.</summary>
        public static uint CellHash(int3 cell, in WorldGenConfig cfg){
            return Hash.Hash32(cell.x, cell.y, cell.z, cfg.Seed, HashSalts.OreCell);
        }

        /// <summary>Vein <paramref name="index" /> of <paramref name="rule" /> in cell <paramref name="cell" />.</summary>
        public static OreVein Begin(int3 cell, int rule, int index, in OreRuleDef def, in WorldGenConfig cfg){
            return Begin(CellHash(cell, cfg), cell, rule, index, def);
        }

        /// <summary><see cref="Begin(int3, int, int, in OreRuleDef, in WorldGenConfig)" /> from the cell's <see cref="CellHash" />.</summary>
        public static OreVein Begin(uint cellHash, int3 cell, int rule, int index, in OreRuleDef def){
            uint hash = Hash.Hash32(rule, index, cellHash, HashSalts.OreVein);
            // The four rolls at once.
            uint4 rolls = SimplexLanes.Hash32(new int4(RollSeedX, RollSeedY, RollSeedZ, RollSize), 0, hash, HashSalts.OreVein);
            int3 offset = (int3)(rolls.xyz % CellSize);
            int span = def.VeinSize.y - def.VeinSize.x + 1;
            return new OreVein{
                Seed = cell * CellSize + offset,
                Size = def.VeinSize.x + (int)(rolls.w % (uint)span),
                Hash = hash
            };
        }

        private static uint Roll(uint hash, int roll){
            return Hash.Hash32(roll, 0, hash, HashSalts.OreVein);
        }

        /// <summary>
        ///     Voxel <paramref name="step" /> of a vein given voxel <paramref name="step" /> − 1 at <paramref name="previous" />:
        ///     one block along a hashed axis and sign. Step 0 is the seed.
        /// </summary>
        public static int3 Next(in OreVein vein, int step, int3 previous){
            uint roll = Hash.Hash32(step, 0, vein.Hash, HashSalts.OreStep) % 6u;
            int sign = (roll & 1u) == 0 ? 1 : -1;
            int axis = (int)(roll >> 1);
            return previous + math.select(int3.zero, new int3(sign), new bool3(axis == 0, axis == 1, axis == 2));
        }

        /// <summary>Cell that holds voxel coordinate <paramref name="v" /> (floor division).</summary>
        /// <summary>Samples (spheres) of a blob vein: a quarter of its size, at least one.</summary>
        public static int BlobSamples(int size){
            return math.max(1, size / 4);
        }

        /// <summary>The most a blob vein of <paramref name="size" /> reaches from its seed on any axis.</summary>
        public static int BlobReach(int size){
            return (int)math.ceil(size / 8f + size / 16f + .5f) + 2;
        }

        /// <summary>
        ///     Minecraft's ore blob (OreFeature): the segment's two ends, size / 8 to either side of the seed at a hashed
        ///     angle, each lifted by −2…0 blocks.
        /// </summary>
        public static void BlobSegment(in OreVein vein, out float3 a, out float3 b){
            float angle = Roll01(vein.Hash, 10) * math.PI;
            float half = vein.Size / 8f;
            float2 d = new(math.sin(angle) * half, math.cos(angle) * half);
            float3 s = vein.Seed;
            a = new float3(s.x + d.x, s.y + math.floor(Roll01(vein.Hash, 11) * 3f) - 2f, s.z + d.y);
            b = new float3(s.x - d.x, s.y + math.floor(Roll01(vein.Hash, 12) * 3f) - 2f, s.z - d.y);
        }

        /// <summary>Radius of sample <paramref name="i" /> of a blob vein: widest in the middle, ((sin πt + 1) · r · size / 16 + 1) / 2.</summary>
        public static float BlobRadius(in OreVein vein, int i, int samples){
            return SphereRadius(vein, i, math.sin(math.PI * ((i + .5f) / samples)));
        }

        /// <summary>Radius of sample <paramref name="i" /> with <paramref name="sine" /> = sin πt at t along the segment: ((sin πt + 1) · U(0, size / 16) + 1) / 2.</summary>
        public static float SphereRadius(in OreVein vein, int i, float sine){
            float spread = Roll01(Hash.Hash32(i, 1, vein.Hash, HashSalts.OreStep), 0) * vein.Size / 16f;
            return ((sine + 1f) * spread + 1f) * .5f;
        }

        /// <summary>The vein's roll against <see cref="TriangleShare" /> (its own hash, so it never moves the vein).</summary>
        public static float KeepRoll(in OreVein vein){
            return Roll01(vein.Hash, 13);
        }

        /// <summary>
        ///     The triangle distribution's share at <paramref name="y" />: 1 in the middle of [MinY, MaxY], falling linearly
        ///     to 0 at both ends, so <c>VeinsPerCell</c> is the peak.
        /// </summary>
        public static float TriangleShare(int y, in OreRuleDef def){
            float mid = (def.MinY + def.MaxY + 1) * .5f, half = (def.MaxY - def.MinY + 1) * .5f;
            return 1f - math.abs(y + .5f - mid) / half;
        }

        /// <summary>
        ///     The ore region's scale of <paramref name="def" /> over cell column <paramref name="cellXZ" />:
        ///     1 + Strength · clamp(noise / Spread, −1, 1) of the region noise at the column's centre, so 1 − Strength … 1 + Strength
        ///     with the world mean 1; 1 without a region. One value per 16 × 16 cell column, so every chunk that sees a cell
        ///     agrees on its veins.
        /// </summary>
        public static float RegionFactor(int2 cellXZ, in OreRuleDef def, uint seed){
            if (!def.HasRegion) return 1f;
            float2 centre = (float2)(cellXZ * CellSize) + CellSize * .5f;
            float n = SeededSimplex.Noise(centre * def.RegionInvWavelength, seed, def.RegionSalt);
            return 1f + def.RegionStrength * math.clamp(n * def.RegionInvSpread, -1f, 1f);
        }

        /// <summary>
        ///     The share of the cells' veins the region keeps over cell column <paramref name="cellXZ" />: <see cref="RegionFactor" />
        ///     / (1 + Strength), since the cells hold the richest land's count (<see cref="OreRuleDef.VeinsPerCell" />); 1 without a region.
        /// </summary>
        public static float RegionShare(int2 cellXZ, in OreRuleDef def, uint seed){
            return def.HasRegion ? RegionFactor(cellXZ, def, seed) / (1f + def.RegionStrength) : 1f;
        }

        /// <summary>
        ///     The voxel rule <paramref name="def" /> leaves where its vein passes <paramref name="v" />: the ore (the deep ore
        ///     in deep rock for host mode Rock) when <paramref name="v" /> is one of its hosts, 0 otherwise.
        /// </summary>
        public static ushort OreFor(ushort v, in OreRuleDef def, in NativeArray<byte> hostClass){
            if (def.Hosts == OreHosts.Host) return v == def.Host ? def.Ore : (ushort)0;
            byte kind = v < hostClass.Length ? hostClass[v] : (byte)0;
            if (kind == 0) return 0;
            return kind == CaveConfig.DeepRockHost && def.Hosts == OreHosts.Rock && def.DeepOre != 0 ? def.DeepOre : def.Ore;
        }

        /// <summary>
        ///     Whether an ore over a host of class <paramref name="kind" /> at <paramref name="y" /> takes its deep variant: below
        ///     the full deep slate whatever the host, and below the deep-slate top in deep rock, so deep rock near the surface
        ///     (tuff) keeps the plain ore. Without a deep slate layer, by the host class alone.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Deep(byte kind, int y, in CaveConfig caves){
            if (caves.DeepSlateTop <= 0) return kind == CaveConfig.DeepRockHost;
            return y < caves.DeepSlateFull || (kind == CaveConfig.DeepRockHost && y < caves.DeepSlateTop);
        }

        /// <summary>
        ///     The voxel rule <paramref name="def" /> leaves where its vein passes <paramref name="v" /> at height
        ///     <paramref name="y" />: as <see cref="OreFor(ushort, in OreRuleDef, in NativeArray{byte})" />, with the deep ore
        ///     chosen by <see cref="Deep" />.
        /// </summary>
        public static ushort OreAt(ushort v, int y, in OreRuleDef def, in CaveConfig caves){
            if (def.Hosts == OreHosts.Host) return v == def.Host ? def.Ore : (ushort)0;
            byte kind = v < caves.HostClass.Length ? caves.HostClass[v] : (byte)0;
            if (kind == 0) return 0;
            return def.Hosts == OreHosts.Rock && def.DeepOre != 0 && Deep(kind, y, caves) ? def.DeepOre : def.Ore;
        }

        /// <summary><see cref="OreAt(ushort, int, in OreRuleDef, in CaveConfig)" /> on the host classes' memory (<paramref name="length" /> entries).</summary>
        public static unsafe ushort OreAt(ushort v, int y, in OreRuleDef def, in CaveConfig caves, byte* hostClass, int length){
            if (def.Hosts == OreHosts.Host) return v == def.Host ? def.Ore : (ushort)0;
            byte kind = v < length ? hostClass[v] : (byte)0;
            if (kind == 0) return 0;
            return def.Hosts == OreHosts.Rock && def.DeepOre != 0 && Deep(kind, y, caves) ? def.DeepOre : def.Ore;
        }

        /// <summary>
        ///     The limestone version of <paramref name="ore" /> where it replaces <paramref name="v" />, a pale rock of the table
        ///     <paramref name="limeRock" />, at every height; <paramref name="ore" /> itself in any other rock and for an ore without one.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static unsafe ushort InLime(ushort ore, ushort v, byte* limeRock, int limeRocks, ushort* limeOre, int limeOres){
            if (v >= limeRocks || limeRock[v] == 0 || ore >= limeOres || limeOre[ore] == 0) return ore;
            return limeOre[ore];
        }

        /// <summary>
        ///     The ore rule <paramref name="def" /> leaves in a pale lens (<see cref="CaveConfig.LimeLens" />), which is no host otherwise:
        ///     the limestone version of its ore; 0 for a rock deposit, a rule with a host of its own and an ore without one.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static unsafe ushort InLens(in OreRuleDef def, ushort* limeOre, int limeOres){
            return def.Hosts == OreHosts.Rock && def.Ore < limeOres ? limeOre[def.Ore] : (ushort)0;
        }

        /// <summary>
        ///     The rule leaves its own ores as they are: a voxel it turned into ore turns into the same ore (or nothing) when
        ///     a later sphere or vein of the rule passes it again. Then the rule's result does not depend on how often or in
        ///     which order its spheres pass a voxel.
        /// </summary>
        public static bool KeepsItsOres(in OreRuleDef def, in NativeArray<byte> hostClass){
            ushort again = OreFor(def.Ore, def, hostClass);
            if (again != 0 && again != def.Ore) return false;
            if (def.Hosts != OreHosts.Rock || def.DeepOre == 0) return true;
            again = OreFor(def.DeepOre, def, hostClass);
            return again == 0 || again == def.DeepOre;
        }

        private static float Roll01(uint hash, int roll){
            return (Roll(hash, roll) & 0xFFFFFF) / 16777216f;
        }

        public static int3 Cell(int3 v){
            int3 q = v / CellSize;
            return q - math.select(int3.zero, new int3(1), (v % CellSize != 0) & (v < 0));
        }

        /// <summary>Largest distance (per axis) of a vein voxel from its seed over all rules: the longest walk − 1.</summary>
        public static int Padding(in CaveConfig c){
            int padding = 0;
            for (int r = 0; r < c.Ores.Length; r++) padding = math.max(padding, c.Ores[r].VeinSize.y - 1);
            return padding;
        }

        /// <summary>Some vein of rule <paramref name="rule" /> passes through voxel <paramref name="p" />. Slow; the pure reference.</summary>
        public static bool Covers(int3 p, int rule, in WorldGenConfig cfg){
            OreRuleDef def = cfg.Caves.Ores[rule];
            int reach = def.VeinSize.y - 1;
            int3 first = Cell(p - reach), last = Cell(p + reach);
            for (int cx = first.x; cx <= last.x; cx++)
            for (int cy = first.y; cy <= last.y; cy++)
            for (int cz = first.z; cz <= last.z; cz++){
                int3 cell = new(cx, cy, cz);
                int count = Count(cell, rule, def, cfg);
                for (int k = 0; k < count; k++){
                    OreVein vein = Begin(cell, rule, k, def, cfg);
                    int3 v = vein.Seed;
                    for (int s = 0; s < vein.Size; s++){
                        if (s > 0) v = Next(vein, s, v);
                        if (math.all(v == p)) return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        ///     The voxel the ore rules leave at <paramref name="p" /> over the terrain voxel <paramref name="fill" />:
        ///     each rule in order replaces its host where one of its veins passes, within its y range. Slow; the pure
        ///     reference of the chunk pass.
        /// </summary>
        public static ushort Apply(int3 p, ushort fill, in WorldGenConfig cfg){
            ref readonly CaveConfig c = ref cfg.Caves;
            if (!c.Enabled) return fill;
            ushort v = fill;
            for (int r = 0; r < c.Ores.Length; r++){
                OreRuleDef def = c.Ores[r];
                if (v != def.Host || p.y < def.MinY || p.y > def.MaxY || p.y <= CaveColumns.Floor) continue;
                if (Covers(p, r, cfg)) v = def.Ore;
            }

            return v;
        }
    }
}
