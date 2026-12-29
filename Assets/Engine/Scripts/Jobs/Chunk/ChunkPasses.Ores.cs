using System;
using System.Runtime.CompilerServices;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Jobs.Chunk{
    internal static partial class ChunkPasses{
        /// <summary>
        ///     The ore rules up to <paramref name="topY" /> (the chunk's highest non-air layer), rule by rule in list order.
        ///     <paramref name="hard" /> is the padded hard biome map ([z][x], <see cref="Engine.Scripts.WorldGen.Density.DensityLayout.BiomeSpan" />²)
        ///     for the rules with a biome filter, checked at the vein's seed column; null lets every vein pass. A walk
        ///     (v1) replaces only within the rule's y range; a blob or cluster (v2) starts only there and may reach a few
        ///     blocks past it, like Minecraft's ore feature.
        /// </summary>
        internal static unsafe void PlaceOres(NativeArray<ushort> vox, int3 origin, in WorldGenConfig cfg, int topY, byte* hard){
            ref readonly CaveConfig c = ref cfg.Caves;
            int bottom = CaveColumns.Floor + 1;
            OreScratch scratch = default;
            uint biomes = hard != null ? BiomesOf(hard) : 0;
            for (int r = 0; r < c.Ores.Length; r++){
                OreRuleDef def = c.Ores[r];
                if (hard != null && def.FiltersBiomes && (def.BiomeMask & biomes) == 0) continue;
                if (def.Shape != OreShape.Walk){
                    // Blobs see the chunk only up to its highest host voxel: nothing above it is a host, so the voxels are the same.
                    if (!scratch.Masks.IsCreated) scratch = OreScratch.Create(vox, c, topY, bottom);
                    int top = scratch.HostTop;
                    int reach = OreVeins.BlobReach(def.VeinSize.y);
                    if (def.MinY - reach > top || def.MaxY + reach < bottom) continue;
                    if (def.Hosts == OreHosts.Host && !HasVoxel((ushort*)vox.GetUnsafeReadOnlyPtr(), def.Host, math.max(bottom, def.MinY - reach), math.min(top, def.MaxY + reach))) continue;
                    PlaceBlobs(vox, origin, cfg, def, new int3(origin.x, bottom, origin.z),
                        new int3(origin.x + ChunkWidth - 1, top, origin.z + ChunkDepth - 1), hard, ref scratch);
                    continue;
                }

                int3 lo = new(origin.x, math.max(def.MinY, bottom), origin.z);
                int3 hi = new(origin.x + ChunkWidth - 1, math.min(def.MaxY, topY), origin.z + ChunkDepth - 1);
                if (lo.y > hi.y) continue;
                int walk = def.VeinSize.y - 1;
                int3 first = OreVeins.Cell(lo - walk), last = OreVeins.Cell(hi + walk);
                for (int cx = first.x; cx <= last.x; cx++)
                for (int cy = first.y; cy <= last.y; cy++)
                for (int cz = first.z; cz <= last.z; cz++){
                    int3 cell = new(cx, cy, cz);
                    int count = OreVeins.Count(cell, def, cfg);
                    for (int k = 0; k < count; k++){
                        OreVein vein = OreVeins.Begin(cell, k, def, cfg);
                        int extent = vein.Size - 1;
                        if (math.any(vein.Seed + extent < lo) || math.any(vein.Seed - extent > hi)) continue;
                        if (!Keeps(vein, def, origin, hard, OreVeins.RegionShare(cell.xz, def, cfg.Seed))) continue;
                        int3 v = vein.Seed;
                        for (int s = 0; s < vein.Size; s++){
                            if (s > 0) v = OreVeins.Next(vein, s, v);
                            if (math.any(v < lo) || math.any(v > hi)) continue;
                            int3 l = v - origin;
                            Replace(vox, l, ChunkSize.Flatten(l.x, l.y, l.z), v, def, cfg);
                        }
                    }
                }
            }

            scratch.Dispose();
        }

        /// <summary>
        ///     The biomes (bit per index below 32) of the padded hard biome map, which <see cref="Keeps" /> reads at a vein's seed: a rule
        ///     that lists none of them places nothing.
        /// </summary>
        private static unsafe uint BiomesOf(byte* hard){
            const int span = Engine.Scripts.WorldGen.Density.DensityLayout.BiomeSpan;
            uint biomes = 0;
            int last = -1;
            for (int i = 0; i < span * span; i++){
                // Biomes lie in runs along x.
                if (hard[i] == last) continue;
                last = hard[i];
                if (last < 32) biomes |= 1u << last;
            }

            return biomes;
        }

        /// <summary>
        ///     What the blob rules of a chunk share: the highest host voxel of every column and of the chunk, and one y mask
        ///     per column for the union of a vein's spheres. An ore rule writes only where a host is, so the host tops stay
        ///     an upper bound through the whole ore list.
        /// </summary>
        private unsafe struct OreScratch : IDisposable{
            /// <summary>[x · ChunkDepth + z]: the column's highest voxel that is a host of some rule; below the floor where none is.</summary>
            public NativeArray<short> ColumnTop;

            /// <summary>[x · ChunkDepth + z]: the layers of the vein being placed (bit b: the vein's mask base + b).</summary>
            public NativeArray<uint> Masks;

            /// <summary>The mask columns that hold a bit, in the order they got their first one.</summary>
            public NativeArray<short> Touched;

            /// <summary>[t]: sin(πt) at the samples of the veins of <see cref="SineSamples" /> samples, <see cref="SineCluster" /> or not.</summary>
            public NativeArray<float> Sines;

            public int SineSamples;
            public bool SineCluster;

            /// <summary>The chunk's highest host voxel; below the floor when the chunk has none.</summary>
            public int HostTop;

            /// <summary>The tables <see cref="CaveConfig.LimeRock" /> and <see cref="CaveConfig.LimeOre" />.</summary>
            public byte* LimeRock;

            public ushort* LimeOre;
            public int LimeRocks, LimeOres;

            public static OreScratch Create(NativeArray<ushort> vox, in CaveConfig c, int topY, int bottom){
                int classes = c.HostClass.IsCreated ? c.HostClass.Length : 0, limes = c.LimeRock.IsCreated ? c.LimeRock.Length : 0, length = math.max(classes, limes);
                for (int r = 0; r < c.Ores.Length; r++)
                    if (c.Ores[r].Hosts == OreHosts.Host)
                        length = math.max(length, c.Ores[r].Host + 1);
                NativeArray<byte> host = new(math.max(length, 1), Allocator.Temp);
                for (int v = 0; v < classes; v++) host[v] = c.HostClass[v] != 0 ? (byte)1 : (byte)0;
                for (int v = 0; v < limes; v++)
                    if (c.LimeRock[v] != 0)
                        host[v] = 1;
                for (int r = 0; r < c.Ores.Length; r++)
                    if (c.Ores[r].Hosts == OreHosts.Host)
                        host[c.Ores[r].Host] = 1;

                OreScratch s = new(){
                    ColumnTop = new NativeArray<short>(ChunkWidth * ChunkDepth, Allocator.Temp, NativeArrayOptions.UninitializedMemory),
                    Masks = new NativeArray<uint>(ChunkWidth * ChunkDepth, Allocator.Temp),
                    Touched = new NativeArray<short>(ChunkWidth * ChunkDepth, Allocator.Temp, NativeArrayOptions.UninitializedMemory),
                    HostTop = bottom - 1,
                    LimeRock = limes > 0 ? (byte*)c.LimeRock.GetUnsafeReadOnlyPtr() : null, LimeRocks = limes,
                    LimeOre = c.LimeOre.IsCreated ? (ushort*)c.LimeOre.GetUnsafeReadOnlyPtr() : null, LimeOres = c.LimeOre.IsCreated ? c.LimeOre.Length : 0
                };
                ushort* v0 = (ushort*)vox.GetUnsafeReadOnlyPtr();
                byte* h = (byte*)host.GetUnsafeReadOnlyPtr();
                int top = math.min(topY, ChunkHeight - 1);
                for (int x = 0; x < ChunkWidth; x++)
                for (int z = 0; z < ChunkDepth; z++){
                    ushort* column = v0 + ChunkSize.Flatten(x, 0, z);
                    int y = top;
                    for (; y >= bottom; y--){
                        ushort v = column[y];
                        if (v < length && h[v] != 0) break;
                    }

                    y = math.max(y, bottom - 1);
                    s.ColumnTop[x * ChunkDepth + z] = (short)y;
                    s.HostTop = math.max(s.HostTop, y);
                }

                host.Dispose();
                return s;
            }

            /// <summary>
            ///     sin(πt) at every sample of a vein with <paramref name="samples" /> of them. Kept while the count and the shape stay the same,
            ///     as over a rule whose veins have one size.
            /// </summary>
            public float* SineTable(int samples, bool cluster){
                if (!Sines.IsCreated || Sines.Length < samples){
                    if (Sines.IsCreated) Sines.Dispose();
                    Sines = new NativeArray<float>(math.max(samples, 64), Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                    SineSamples = 0;
                }

                float* sines = (float*)Sines.GetUnsafePtr();
                if (SineSamples == samples && SineCluster == cluster) return sines;
                FillSines(sines, samples, cluster);
                SineSamples = samples;
                SineCluster = cluster;
                return sines;
            }

            public void Dispose(){
                if (ColumnTop.IsCreated) ColumnTop.Dispose();
                if (Masks.IsCreated) Masks.Dispose();
                if (Touched.IsCreated) Touched.Dispose();
                if (Sines.IsCreated) Sines.Dispose();
            }
        }

        /// <summary>Whether some voxel of the chunk in layers <paramref name="from" /> … <paramref name="to" /> is <paramref name="voxel" />.</summary>
        internal static unsafe bool HasVoxel(ushort* vox, ushort voxel, int from, int to){
            ulong four = voxel * 0x0001000100010001ul;
            for (int column = 0; column < ChunkWidth * ChunkDepth; column++){
                ushort* at = vox + column * ChunkHeight;
                int y = from;
                // Four voxels to a word: a lane that holds the voxel is zero after the xor, and only then a top bit can be left.
                ulong found = 0;
                for (; y + 4 <= to + 1; y += 4){
                    ulong w = *(ulong*)(at + y) ^ four;
                    found |= (w - 0x0001000100010001ul) & ~w & 0x8000800080008000ul;
                }

                for (; y <= to; y++) found |= at[y] == voxel ? 1ul : 0ul;
                if (found != 0) return true;
            }

            return false;
        }

        /// <summary>sin(πt) at the <paramref name="samples" /> samples of a vein.</summary>
        internal static unsafe void FillSines(float* sines, int samples, bool cluster){
            for (int s = 0; s < samples; s++) sines[s] = Sine(math.PI * SampleAt(s, samples, cluster));
        }

        /// <summary>One sine per call, never several in lanes: the two round differently, and a voxel on a sphere's edge would flip.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float Sine(float angle){
            return math.sin(angle);
        }

        /// <summary>Where sample <paramref name="s" /> of a blob or cluster vein lies along its segment, 0 … 1.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SampleAt(int s, int samples, bool cluster){
            return cluster ? (float)s / samples : (s + .5f) / samples;
        }

        /// <summary>
        ///     Rule <paramref name="def" />'s blob or cluster veins inside [lo, hi] that start in its y range: every host
        ///     voxel within a sample's sphere (the block corner for <see cref="OreShape.Blob" />, the block centre for
        ///     <see cref="OreShape.Cluster" />, as Minecraft's OreFeature). A rule that keeps its own ores
        ///     (<see cref="OreVeins.KeepsItsOres" />) places a vein as the union of its spheres, one y mask per column, so a
        ///     voxel is replaced once however many spheres hold it; the voxels placed are the same.
        /// </summary>
        private static unsafe void PlaceBlobs(NativeArray<ushort> vox, int3 origin, in WorldGenConfig cfg, in OreRuleDef def, int3 lo, int3 hi,
            byte* hard, ref OreScratch scratch){
            int reach = OreVeins.BlobReach(def.VeinSize.y);
            int3 first = OreVeins.Cell(new int3(lo.x - reach, math.max(lo.y - reach, def.MinY), lo.z - reach));
            int3 last = OreVeins.Cell(new int3(hi.x + reach, math.min(hi.y + reach, def.MaxY), hi.z + reach));
            bool cluster = def.Shape == OreShape.Cluster;
            float offset = cluster ? .5f : 0f;
            bool union = OreVeins.KeepsItsOres(def, cfg.Caves.HostClass);
            short* columnTop = (short*)scratch.ColumnTop.GetUnsafeReadOnlyPtr();
            uint* masks = (uint*)scratch.Masks.GetUnsafePtr();
            short* touched = (short*)scratch.Touched.GetUnsafePtr();
            uint countPrefix = OreVeins.CountPrefix(def);
            ushort* v0 = (ushort*)vox.GetUnsafePtr();
            byte* hostClass = cfg.Caves.HostClass.IsCreated ? (byte*)cfg.Caves.HostClass.GetUnsafeReadOnlyPtr() : null;
            int hostLength = cfg.Caves.HostClass.IsCreated ? cfg.Caves.HostClass.Length : 0;
            // The ore region's share per cell column, once per column rather than per cell (MaxRegionColumns covers a chunk
            // and the widest blob reach; a wider span rolls per cell).
            int spanX = last.x - first.x + 1, spanZ = last.z - first.z + 1;
            bool cached = def.HasRegion && spanX * spanZ <= MaxRegionColumns;
            float* regionShare = stackalloc float[MaxRegionColumns];
            if (cached)
                for (int cx = first.x; cx <= last.x; cx++)
                for (int cz = first.z; cz <= last.z; cz++)
                    regionShare[(cx - first.x) * spanZ + cz - first.z] = OreVeins.RegionShare(new int2(cx, cz), def, cfg.Seed);
            for (int cx = first.x; cx <= last.x; cx++)
            for (int cy = first.y; cy <= last.y; cy++)
            for (int cz = first.z; cz <= last.z; cz++){
                int3 cell = new(cx, cy, cz);
                uint cellHash = OreVeins.CellHash(cell, cfg);
                int count = OreVeins.CountFrom(countPrefix, cellHash, def);
                if (count == 0) continue;
                float share = !def.HasRegion ? 1f : cached ? regionShare[(cx - first.x) * spanZ + cz - first.z] : OreVeins.RegionShare(cell.xz, def, cfg.Seed);
                for (int k = 0; k < count; k++){
                    OreVein vein = OreVeins.Begin(cellHash, cell, k, def);
                    if (vein.Seed.y < def.MinY || vein.Seed.y > def.MaxY) continue;
                    int extent = OreVeins.BlobReach(vein.Size);
                    if (math.any(vein.Seed + extent < lo) || math.any(vein.Seed - extent > hi)) continue;
                    if (!Keeps(vein, def, origin, hard, share)) continue;
                    OreVeins.BlobSegment(vein, out float3 a, out float3 b);
                    int samples = cluster ? vein.Size : OreVeins.BlobSamples(vein.Size);
                    // No sphere is wider than this (SphereRadius: ((sin + 1) · U(0, size / 16) + 1) / 2), so a sphere whose
                    // centre lies farther outside [lo, hi] places nothing and is skipped before its radius is rolled.
                    float widest = vein.Size / 16f + 1f;
                    // The columns and the 32 layers the vein's masks cover; a voxel outside them is replaced at once.
                    int2 maskLo = math.max(lo.xz, vein.Seed.xz - extent), maskHi = math.min(hi.xz, vein.Seed.xz + extent);
                    int maskBase = vein.Seed.y - extent, columns = 0;
                    float* sines = scratch.SineTable(samples, cluster);
                    for (int s = 0; s < samples; s++){
                        float t = SampleAt(s, samples, cluster);
                        // The cluster tests the block centre: a centre shifted down by half a block against the corner.
                        float3 centre = math.lerp(a, b, t) - offset;
                        if (math.any(centre - widest > hi) || math.any(centre + widest < lo)) continue;
                        float radius = OreVeins.SphereRadius(vein, s, sines[s]);
                        float r2 = radius * radius;
                        int3 from = math.max(lo, (int3)math.ceil(centre - radius)), to = math.min(hi, (int3)math.floor(centre + radius));
                        for (int x = from.x; x <= to.x; x++)
                        for (int z = from.z; z <= to.z; z++){
                            float dxz = (x - centre.x) * (x - centre.x) + (z - centre.z) * (z - centre.z);
                            if (dxz > r2) continue;
                            int lx = x - origin.x, lz = z - origin.z;
                            int column = ChunkSize.Flatten(lx, 0, lz);
                            // Above the column's highest host nothing is replaced.
                            int yTo = math.min(to.y, columnTop[lx * ChunkDepth + lz]);
                            if (from.y > yTo) continue;
                            if (!union){
                                for (int y = from.y; y <= yTo; y++){
                                    float dy = y - centre.y;
                                    if (dxz + dy * dy > r2) continue;
                                    Replace(v0, hostClass, hostLength, scratch, new int3(lx, y - origin.y, lz), column + (y - origin.y), new int3(x, y, z), def, cfg);
                                }

                                continue;
                            }

                            if (!SphereSpan(dxz, r2, centre.y, from.y, yTo, out int y0, out int y1)) continue;
                            if (x < maskLo.x || x > maskHi.x || z < maskLo.y || z > maskHi.y || y0 < maskBase || y1 > maskBase + 31){
                                for (int y = y0; y <= y1; y++)
                                    Replace(v0, hostClass, hostLength, scratch, new int3(lx, y - origin.y, lz), column + (y - origin.y), new int3(x, y, z), def, cfg);
                                continue;
                            }

                            int bits = y1 - y0 + 1, at = lx * ChunkDepth + lz;
                            if (masks[at] == 0) touched[columns++] = (short)at;
                            masks[at] |= (bits >= 32 ? ~0u : (1u << bits) - 1u) << (y0 - maskBase);
                        }
                    }

                    // In any order: a voxel is replaced once, and a replacement asks its neighbours only whether they are air (id 0). It never
                    // changes that answer, as neither a host nor an ore has id 0; with such a host the order would count.
                    for (int c = 0; c < columns; c++){
                        int lx = touched[c] / ChunkDepth, lz = touched[c] % ChunkDepth, x = origin.x + lx, z = origin.z + lz;
                        uint m = masks[touched[c]];
                        masks[touched[c]] = 0;
                        int column = ChunkSize.Flatten(lx, 0, lz);
                        while (m != 0){
                            int y = maskBase + math.tzcnt(m);
                            m &= m - 1;
                            Replace(v0, hostClass, hostLength, scratch, new int3(lx, y - origin.y, lz), column + (y - origin.y), new int3(x, y, z), def, cfg);
                        }
                    }
                }
            }
        }

        /// <summary>
        ///     The layers <paramref name="y0" /> … <paramref name="y1" /> of [<paramref name="from" />, <paramref name="to" />]
        ///     that the voxel by voxel test keeps in a sphere's column (<c>dxz + dy · dy &gt; r2</c> leaves a voxel out). In
        ///     floats the test still holds on one run of layers around the centre, so the run is grown from its nearest layer;
        ///     false when the test holds nowhere.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool SphereSpan(float dxz, float r2, float cy, int from, int to, out int y0, out int y1){
            int yc = math.clamp((int)math.round(cy), from, to);
            y0 = y1 = yc;
            if (!InSphere(dxz, r2, cy, yc)) return false;
            float h = math.sqrt(math.max(0f, r2 - dxz));
            y0 = math.clamp((int)math.ceil(cy - h), from, yc);
            while (y0 > from && InSphere(dxz, r2, cy, y0 - 1)) y0--;
            while (!InSphere(dxz, r2, cy, y0)) y0++;
            y1 = math.clamp((int)math.floor(cy + h), yc, to);
            while (y1 < to && InSphere(dxz, r2, cy, y1 + 1)) y1++;
            while (!InSphere(dxz, r2, cy, y1)) y1--;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool InSphere(float dxz, float r2, float cy, int y){
            float dy = y - cy;
            return !(dxz + dy * dy > r2);
        }

        /// <summary>Cell columns whose region shares <see cref="PlaceBlobs" /> keeps at once (a chunk plus the widest blob reach is 6 × 6).</summary>
        private const int MaxRegionColumns = 64;

        /// <summary>
        ///     Whether a vein of <paramref name="def" /> forms: one roll of the vein's hash against the triangle distribution's share
        ///     of its seed's y times the ore region's share of its cell column (<paramref name="regionShare" />), then the biome
        ///     filter with the hard biome at its seed column.
        /// </summary>
        private static unsafe bool Keeps(in OreVein vein, in OreRuleDef def, int3 origin, byte* hard, float regionShare){
            float share = def.Distribution == OreDistribution.Triangle ? OreVeins.TriangleShare(vein.Seed.y, def) * regionShare : regionShare;
            if (share < 1f && !(OreVeins.KeepRoll(vein) < share)) return false;
            if (!def.FiltersBiomes || hard == null) return true;
            const int span = Engine.Scripts.WorldGen.Density.DensityLayout.BiomeSpan, pad = Engine.Scripts.WorldGen.Density.DensityLayout.BiomePadding;
            int bx = math.clamp(vein.Seed.x - origin.x + pad, 0, span - 1), bz = math.clamp(vein.Seed.z - origin.z + pad, 0, span - 1);
            byte biome = hard[bz * span + bx];
            return biome < 32 && (def.BiomeMask & (1u << biome)) != 0;
        }

        /// <summary>
        ///     The voxel at local <paramref name="l" /> (index <paramref name="i" />, world <paramref name="p" />) becomes the
        ///     rule's ore when it is one of the rule's hosts, unless it lies next to air and the air-exposure roll drops it.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Replace(NativeArray<ushort> vox, int3 l, int i, int3 p, in OreRuleDef def, in WorldGenConfig cfg){
            ushort ore = OreVeins.OreAt(vox[i], p.y, def, cfg.Caves);
            if (ore == 0) return;
            if (!def.KeepsOn(vox[i], p, cfg.Seed)) return;
            if (def.AirExposureDiscard > 0f && NextToAir(vox, l, i)
                && (def.AirExposureDiscard >= 1f || Hash.Hash01(p.x, p.y, p.z, cfg.Seed + (uint)def.Salt * 0x9E3779B9u, HashSalts.OreDiscard) < def.AirExposureDiscard))
                return;
            vox[i] = ore;
        }

        /// <summary>One of the six neighbours inside the chunk is air (water and lava are not; outside the chunk counts as rock).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool NextToAir(NativeArray<ushort> vox, int3 l, int i){
            int sx = ChunkSize.Flatten(1, 0, 0), sz = ChunkSize.Flatten(0, 0, 1), sy = ChunkSize.Flatten(0, 1, 0);
            return (l.y > 0 && vox[i - sy] == 0) || (l.y < ChunkHeight - 1 && vox[i + sy] == 0)
                   || (l.x > 0 && vox[i - sx] == 0) || (l.x < ChunkWidth - 1 && vox[i + sx] == 0)
                   || (l.z > 0 && vox[i - sz] == 0) || (l.z < ChunkDepth - 1 && vox[i + sz] == 0);
        }

        /// <summary>
        ///     <see cref="Replace(NativeArray{ushort}, int3, int, int3, in OreRuleDef, in WorldGenConfig)" /> on the memory of the voxels
        ///     and the host classes, with the limestone versions: in pale rock the ore takes its own at every height, and
        ///     the pale lenses, no hosts otherwise, take the ores that have one.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe void Replace(ushort* vox, byte* hostClass, int hostLength, in OreScratch lime, int3 l, int i, int3 p, in OreRuleDef def, in WorldGenConfig cfg){
            ushort v = vox[i];
            ushort ore = OreVeins.OreAt(v, p.y, def, cfg.Caves, hostClass, hostLength);
            if (ore != 0) ore = OreVeins.InLime(ore, v, lime.LimeRock, lime.LimeRocks, lime.LimeOre, lime.LimeOres);
            else{
                if (v >= lime.LimeRocks || lime.LimeRock[v] != CaveConfig.LimeLens) return;
                ore = OreVeins.InLens(def, lime.LimeOre, lime.LimeOres);
                // A geode's calcite shell is no lens.
                if (ore == 0 || (v == cfg.Caves.GeodeMiddle && MayBeGeode(cfg.Caves, p, cfg.Seed))) return;
            }

            if (!def.KeepsOn(v, p, cfg.Seed)) return;
            if (def.AirExposureDiscard > 0f && NextToAir(vox, l, i)
                && (def.AirExposureDiscard >= 1f || Hash.Hash01(p.x, p.y, p.z, cfg.Seed + (uint)def.Salt * 0x9E3779B9u, HashSalts.OreDiscard) < def.AirExposureDiscard))
                return;
            vox[i] = ore;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe bool NextToAir(ushort* vox, int3 l, int i){
            int sx = ChunkSize.Flatten(1, 0, 0), sz = ChunkSize.Flatten(0, 0, 1), sy = ChunkSize.Flatten(0, 1, 0);
            return (l.y > 0 && vox[i - sy] == 0) || (l.y < ChunkHeight - 1 && vox[i + sy] == 0)
                   || (l.x > 0 && vox[i - sx] == 0) || (l.x < ChunkWidth - 1 && vox[i + sx] == 0)
                   || (l.z > 0 && vox[i - sz] == 0) || (l.z < ChunkDepth - 1 && vox[i + sz] == 0);
        }

        /// <summary>
        ///     The deep rock layer (§10.6): the host (stone) becomes deep slate at y ≤ DeepSlateFull, and between there and
        ///     DeepSlateTop up to the column's height of the border (<see cref="DeepSlateBorder" />). Runs after the fill,
        ///     before the ores, so the ores take their deep variants there.
        /// </summary>
        internal static unsafe void PlaceDeepSlate(NativeArray<ushort> voxels, int3 origin, in WorldGenConfig cfg, int topY){
            ref readonly CaveConfig c = ref cfg.Caves;
            if (c.DeepSlateVoxel == 0 || c.DeepSlateHost == 0) return;
            int top = math.min(c.DeepSlateTop - 1, topY);
            if (top < 0) return;
            ushort host = c.DeepSlateHost, slate = c.DeepSlateVoxel;
            int* heights = stackalloc int[ChunkWidth * ChunkDepth];
            DeepSlateBorder.Heights(heights, origin.xz, c.DeepSlateFull, c.DeepSlateTop, cfg.Seed);
            ushort* vox = (ushort*)voxels.GetUnsafePtr();
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++){
                ushort* column = vox + ChunkSize.Flatten(x, 0, z);
                int last = math.min(top, heights[x * ChunkDepth + z]);
                for (int y = 0; y <= last; y++) column[y] = column[y] == host ? slate : column[y];
            }
        }
    }
}
