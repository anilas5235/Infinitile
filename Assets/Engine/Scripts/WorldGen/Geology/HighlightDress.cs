using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     P6h (§10.19): what stands in the cave highlights (<see cref="HighlightShapes" />): the great dripstone columns of a
    ///     dome, the lighter rock of the boulders in a dry giant hall, the glow-worms over a lake in mossy caves, and the crystals of a crystal cave (<see cref="CrystalDress" />). A column's place, radius and kind come from its site on a world grid, its foot and crown from each voxel column's own
    ///     floor and roof, so both chunks at a seam build the same one. Columns and glow-worms fill air only. Before the caves' own decor, which
    ///     hangs its small tips between them.
    /// </summary>
    internal static unsafe class HighlightDress{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>The columns' grid, and the farthest a column reaches from its middle, with foot and crown.</summary>
        internal const int Site = 9, Reach = 5;

        /// <summary>The share of the sites that carry a stalagmite under a stalactite instead of a column.</summary>
        private const float PairShare = .33f;

        /// <summary>How many times the usual clusters of small dripstones (<see cref="CaveDecor" />) a dome holds.</summary>
        internal const float DomeClusters = 2f;

        /// <summary>The most columns of a dome, per product of its half length and half width.</summary>
        private const float MostColumns = .0125f;

        /// <summary>How low the roof over a column may be.</summary>
        private const int LeastGap = 8;

        internal static void Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b, ref CaveWorkCounters counters){
            if (b.Highlights == 0) return;
            ushort block = Block(cfg, CaveBiome.Karst), worm = cfg.Caves.Decor.GlowWorm;
            ushort* vox = (ushort*)voxels.GetUnsafePtr();
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Highlight) continue;
                if (f.Variant == (byte)HighlightKind.CaveLake && f.Activity != 0 && worm != 0) GlowWorms(vox, cfg, worm, HighlightShapes.Space.Of(f), origin, ref counters);
                if (f.Variant == (byte)HighlightKind.GiantHall && f.Level < 0) Boulders(vox, cfg, HighlightShapes.Space.Of(f), origin);
                if (f.Variant == (byte)HighlightKind.CrystalCave) CrystalDress.Run(vox, cfg, HighlightShapes.Space.Of(f), origin, ref counters);
                if (f.Variant == (byte)HighlightKind.DripstoneDome && block != 0)
                    Columns(vox, cfg, block, HighlightShapes.Space.Of(f), origin, ref counters);
            }
        }

        /// <summary>The fallen boulders of a dry giant hall in the deep rock are of the lighter rock over it, so they stand out from the floor.</summary>
        private static void Boulders(ushort* vox, in WorldGenConfig cfg, in HighlightShapes.Space s, int2 origin){
            ushort deep = cfg.Caves.DeepSlateVoxel, light = cfg.Caves.DeepSlateHost;
            if (deep == 0 || light == 0) return;
            s.Bounds(out int2 lo, out int2 hi);
            lo = math.max(0, lo - origin);
            hi = math.min(N - 1, hi - origin);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                if (!s.At(origin.x + x, origin.y + z, out HighlightShapes.Column c) || c.Fallen <= 0f) continue;
                ushort* column = vox + (x * N + z) * H;
                for (int y = (int)math.ceil(c.Floor - c.Fallen); y < c.Floor; y++)
                    if (column[y] == deep)
                        column[y] = light;
            }
        }

        /// <summary>The listed highlight whose box lies within <paramref name="reach" /> of the chunk; highlights lie too far apart for a second one.</summary>
        internal static bool Near(ref DensityChunkBuffers b, int2 origin, int reach, out HighlightShapes.Space near){
            near = default;
            if (b.Highlights == 0) return false;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Highlight || f.ShapeRadius <= 0) continue;
                near = HighlightShapes.Space.Of(f);
                near.Bounds(out int2 lo, out int2 hi);
                if (math.all(lo <= origin + N - 1 + reach & hi >= origin - reach)) return true;
            }

            return false;
        }

        /// <summary>The full block of a cave biome's speleothems, 0 without one.</summary>
        private static ushort Block(in WorldGenConfig cfg, CaveBiome biome){
            NativeArray<CaveSpeleothemDef> rows = cfg.Caves.Decor.Speleothems;
            for (int i = 0; i < rows.Length; i++)
                if (rows[i].Biome == (byte)biome)
                    return rows[i].Block;
            return 0;
        }

        private static void Columns(ushort* vox, in WorldGenConfig cfg, ushort block, in HighlightShapes.Space s, int2 origin, ref CaveWorkCounters counters){
            s.Bounds(out int2 lo, out int2 hi);
            lo = math.max(lo, origin - Reach);
            hi = math.min(hi, origin + N - 1 + Reach);
            if (math.any(lo > hi)) return;
            float keep = Share(s);
            int2 first = (int2)math.floor((float2)lo / Site) - 1, last = (int2)math.floor((float2)hi / Site) + 1;
            for (int gx = first.x; gx <= last.x; gx++)
            for (int gz = first.y; gz <= last.y; gz++){
                if (!Stands(s, gx, gz, out uint h, out float2 at) || Hash.Hash01(gx, gz, s.Seed, 21u) >= keep) continue;
                float u = (h >> 16 & 0xFF) / 256f, core = math.lerp(1.1f, 2.4f, u * u);
                Column(vox, cfg, block, s, origin, at, core, (h >> 24) / 256f < PairShare, Hash.Mix(h ^ 0x9E3779B9u), ref counters);
            }
        }

        /// <summary>Whether a column can stand at a site of the grid: in a group, off the walls, and out of the way in.</summary>
        private static bool Stands(in HighlightShapes.Space s, int gx, int gz, out uint h, out float2 at){
            h = Hash.Hash32(gx, gz, s.Seed, 10u);
            at = new float2(gx, gz) * Site + 1.5f + 6f * new float2(h & 0xFF, h >> 8 & 0xFF) / 256f;
            float2 mouth = s.Middle + s.Dir * s.TubeFrom - at;
            return math.dot(mouth, mouth) >= 196f && InGroup(s, at) && s.At((int)at.x, (int)at.y, out HighlightShapes.Column middle) && middle.Room && middle.Q2 <= .72f;
        }

        /// <summary>The share of its columns a dome keeps: where its groups fill too much of the floor, the view across would be lost.</summary>
        private static float Share(in HighlightShapes.Space s){
            int2 first = (int2)math.floor((s.Middle - s.Half) / Site) - 1, last = (int2)math.floor((s.Middle + s.Half) / Site) + 1;
            int count = 0;
            for (int gx = first.x; gx <= last.x; gx++)
            for (int gz = first.y; gz <= last.y; gz++)
                if (Stands(s, gx, gz, out _, out _))
                    count++;
            return MostColumns * s.Half * s.Across / math.max(1, count);
        }

        /// <summary>
        ///     Whether a column's place belongs to one of the dome's groups: four to six, by its size, spread round the middle, with free
        ///     ground between them. A noise would leave one dome bare and fill the next.
        /// </summary>
        private static bool InGroup(in HighlightShapes.Space s, float2 at){
            uint turn = Hash.Hash32(0, 0, s.Seed, 11u);
            int groups = (int)math.clamp(s.Half / 7f, 4f, 6f);
            float edge = .75f + .5f * VolcanoDress.Value(at.x / 7f, at.y / 7f, s.Seed, 19u);
            for (int k = 0; k < groups; k++){
                uint h = Hash.Hash32(k, 1, s.Seed, 11u);
                float2 to = HighlightShapes.Turn16((int)(turn + (uint)(16 * k / groups) + (h & 1u) & 15u)) * math.lerp(.34f, .66f, (h >> 8 & 0xFF) / 256f);
                float2 middle = s.Middle + to.x * s.Half * s.Axis + to.y * s.Across * new float2(-s.Axis.y, s.Axis.x), d = at - middle;
                float radius = math.lerp(9f, 13f, (h >> 16 & 0xFF) / 256f) * edge;
                if (math.dot(d, d) < radius * radius) return true;
            }

            return false;
        }

        private static void Column(ushort* vox, in WorldGenConfig cfg, ushort block, in HighlightShapes.Space s, int2 origin, float2 at, float core, bool pair, uint roll,
            ref CaveWorkCounters counters){
            // A cone stands on a voxel's middle, so it ends in a single block.
            if (pair) at = math.floor(at);
            int2 lo = math.max(0, (int2)math.floor(at) - Reach - origin), hi = math.min(N - 1, (int2)math.floor(at) + Reach + 1 - origin);
            float flare = math.min(1.8f, Reach - .3f - core), hang = .34f + .14f * (roll & 0xFF) / 256f, stand = .22f + .16f * (roll >> 8 & 0xFF) / 256f;
            bool any = false;
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int wx = origin.x + x, wz = origin.y + z;
                float2 d2 = new float2(wx, wz) - at;
                float d = math.sqrt(math.dot(d2, d2)) + (pair ? .3f : .8f) * (Hash.Hash01(wx, wz, s.Seed, 12u) - .5f);
                if (d >= core + flare || !s.At(wx, wz, out HighlightShapes.Column c) || !c.Room) continue;
                ushort* column = vox + (x * N + z) * H;
                int low = math.max(CavePass.FloorY + 2, (int)math.ceil(c.Floor)), top = math.min(H - 2, c.High + 1);
                // The column's own floor and roof: what the dressing or a pool left of them.
                for (int k = 0; k < 3 && column[low] != 0; k++) low++;
                if (column[low] != 0 || !Rock(column[low - 1], cfg)) continue;
                int high = low;
                while (high < top && column[high] == 0) high++;
                int gap = high - low;
                if (gap < LeastGap || !Rock(column[high], cfg)) continue;
                for (int y = low; y < high; y++){
                    float up = y - low, down = high - 1 - y, width;
                    if (pair){
                        float below = 1f - up / (stand * gap), over = 1f - down / (hang * gap);
                        float left = math.max(below, over);
                        width = left > 0f ? .6f + (core + .7f) * left : 0f;
                    }
                    else{
                        float foot = math.max(0f, 1f - up / 5f), crown = math.max(0f, 1f - down / 7f);
                        width = core * (.82f + .18f * math.abs(2f * up / gap - 1f)) + flare * (foot * foot + crown * crown);
                    }

                    if (d >= width) continue;
                    column[y] = block;
                    any = true;
                }
            }

            if (any) counters.HighlightColumns++;
        }

        /// <summary>
        ///     Glow-worms in loose groups under the roof of a lake hall, denser than in other mossy caves (<see cref="CaveDecor" />): each
        ///     thread hangs from the first roof of its own column over the hall's floor or water.
        /// </summary>
        private static void GlowWorms(ushort* vox, in WorldGenConfig cfg, ushort worm, in HighlightShapes.Space s, int2 origin, ref CaveWorkCounters counters){
            s.Bounds(out int2 lo, out int2 hi);
            lo = math.max(0, lo - origin);
            hi = math.min(N - 1, hi - origin);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int wx = origin.x + x, wz = origin.y + z;
                float group = VolcanoDress.Value(wx / 8f, wz / 8f, s.Seed, 13u);
                if (group < .55f || Hash.Hash01(wx, wz, s.Seed, 14u) > .8f * (group - .45f) || !s.At(wx, wz, out HighlightShapes.Column c) || !c.Room) continue;
                ushort* column = vox + (x * N + z) * H;
                int y = c.Bed != int.MaxValue ? s.Level : (int)math.ceil(c.Floor) + 1, from = y, top = math.min(H - 2, c.High + 1);
                while (y < top && column[y] == 0) y++;
                ushort roof = column[y];
                if (y - from < 6 || roof >= cfg.Caves.Decor.Support.Length || (cfg.Caves.Decor.Support[roof] >> (int)CaveBiome.Mossy & 1) == 0) continue;
                column[y - 1] = worm;
                counters.GlowThreads++;
            }
        }

        private static bool Rock(ushort id, in WorldGenConfig cfg){
            return id < cfg.Caves.Decor.Support.Length && cfg.Caves.Decor.Support[id] != 0;
        }
    }
}
