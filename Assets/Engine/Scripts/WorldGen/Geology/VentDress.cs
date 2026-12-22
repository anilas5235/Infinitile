using System;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>The voxels of the vent fields (<see cref="VentDress" />) as the job reads them; no rock: no dress; 0 elsewhere: that part is off.</summary>
    public struct VentDressConfig{
        public ushort Rock, Magma, Glow, Chimney, Worms;

        public readonly bool On => Rock != 0;

        /// <summary>
        ///     The dress of <paramref name="s" />, with the volcanoes' rock, magma and glowing crust; empty without the rock or
        ///     without <paramref name="voxelId" />. The worms take their in-liquid form from <paramref name="inLiquidOf" />.
        /// </summary>
        public static VentDressConfig Create(VolcanoBodySettings s, Func<VoxelAsset, ushort> voxelId, Func<ushort, ushort> inLiquidOf){
            if (s == null || voxelId == null || !s.Rock) return default;
            ushort Id(VoxelAsset v){
                return v ? voxelId(v) : (ushort)0;
            }

            ushort worms = Id(s.VentWorms);
            return new VentDressConfig{
                Rock = Id(s.Rock), Magma = Id(s.Magma), Glow = Id(s.Glow), Chimney = Id(s.VentChimney), Worms = worms != 0 && inLiquidOf != null ? inLiquidOf(worms) : worms
            };
        }
    }

    /// <summary>
    ///     The rock of the deep sea's vent fields (§10.18, <see cref="VentShapes" />), after the ores and the volcanoes' dress:
    ///     black basalt over the swell with a frayed foot, low pillow mounds, broken veins of magma and glowing crust on the
    ///     crack's floor, and chimneys of sulfide with rubble, hot spots and tube worms round their feet.
    ///     <para>
    ///         Rock, mounds, veins, rubble and worms read the world position, the feature and their own column, so chunks agree
    ///         at their borders. A chimney lies wholly in one chunk (<see cref="VentShapes.ChimneyAt" />), which measures its foot;
    ///         it is only ever made shorter, never left out, because the chunks beside it cannot know.
    ///     </para>
    /// </summary>
    public static unsafe class VentDress{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        /// <summary>The basalt ends about here (1: the swell's foot), pushed in and out by lobes and frays, and reaches so many blocks deeper than the swell is high.</summary>
        public const float CoverEnd = .84f, CoverLobe = .3f, CoverFray = .16f, CoverLobeSpan = 13f, CoverFraySpan = 4.5f;

        public const int CoverDepth = 5;

        /// <summary>
        ///     The crack's floor: its least share of the crack's half width where the walls leave less, the veins' half width in blocks at the crack's middle, how
        ///     far and in what span they bend, the gaps' noise, and how far the glowing crust reaches beside them.
        /// </summary>
        public const float FloorShare = .4f, VeinSpan = 8.5f, VeinWidth = .95f, VeinBend = 5f, VeinBendSpan = 4.7f, GapSpan = 9f, Gap = .36f, GlowWidth = 2.7f, GlowSpan = 3.1f, GlowOver = .45f;

        /// <summary>The pillow mounds: one jittered point per square of this side; their chance at the crack's edge and off it, the span of the noise that heaps them, their radius and height, and how far they keep from a chimney.</summary>
        public const float MoundCell = 7f, MoundEdge = .8f, MoundFar = .3f, MoundHeapSpan = 17f, MoundRadiusMin = 2.4f, MoundRadiusMax = 4.8f, MoundHeightMin = 1.2f, MoundHeightMax = 2.6f, MoundClear = 5.5f;

        /// <summary>Round a chimney's middle: how far the rubble, the hot spot and the worms reach past its foot's radius.</summary>
        public const float RubbleReach = 3.2f, HeatReach = 1.7f, WormFrom = .6f, WormReach = 4.2f, WormShare = .42f;

        /// <summary>How much wider a chimney's lowest blocks are, and the radius under which it steps to no side any more, so no thin top hangs over like a hook.</summary>
        public const float Flare = .8f, Thick = 1.15f;

        /// <summary>From this foot radius on a chimney is a wide one, whose tip of one column is at most so many blocks high.</summary>
        public const float Wide = 2f;

        public const int TipBlocks = 2;

        /// <summary>Writes the vent fields of the chunk's list; everything lies under the sea, so the first layer of air stays.</summary>
        public static void Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b){
            VentDressConfig dress = cfg.VentDress;
            if (b.FeatureNodes == 0 || !dress.On) return;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (f.ShapeRadius <= 0 || b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Vent) continue;
                int2 lo = math.max(f.Centre - f.Radius - origin, 0), hi = math.min(f.Centre + f.Radius - origin, N - 1);
                if (math.any(lo > hi)) continue;
                Field((ushort*)voxels.GetUnsafePtr(), dress, cfg.WaterVoxel, cfg.WaterLevel, origin, ref b, f, lo, hi);
            }
        }

        private static void Field(ushort* to, in VentDressConfig dress, ushort water, int sea, int2 origin, ref DensityChunkBuffers b, in Feature f, int2 lo, int2 hi){
            int count = VentShapes.ChimneyCount(f), top = sea - 1 - VentShapes.ChimneyClear;
            VentShapes.Chimney* chimneys = stackalloc VentShapes.Chimney[VentShapes.ChimneysMax];
            for (int i = 0; i < count; i++) chimneys[i] = VentShapes.ChimneyAt(f, i);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int c = x * N + z, surface = b.Heightmap[c], wx = origin.x + x, wz = origin.y + z;
                float dx = wx - f.Centre.x, dz = wz - f.Centre.y;
                if (surface < 1 || surface > top || dx * dx + dz * dz >= (float)f.ShapeRadius * f.ShapeRadius) continue;
                float d = VentShapes.Locate(f, dx, dz, out float along, out float off);
                if (d >= 1.1f) continue;
                float t = d + CoverLobe * (Value(wx, wz, CoverLobeSpan, f.Hash, 0u) - .5f) + CoverFray * (Value(wx, wz, CoverFraySpan, f.Hash, 1u) - .5f);
                if (t >= CoverEnd) continue;
                ushort* column = to + c * H;
                byte* solid = b.Solid + c * H;
                // The whole raised body and a little of the old floor, whatever lay there.
                Rock(column, solid, surface - CoverDepth - (int)math.ceil(math.max(0f, VentShapes.Height(f, dx, dz))), surface, dress.Rock);
                // An opening in the floor stays as it is.
                if (solid[surface] != 1) continue;
                float near = Nearest(chimneys, count, wx, wz, out int chimney);
                float half = VentShapes.CrackHalf(f, along), floor = Floor(half), a = math.abs(off);
                ushort skin = 0;
                if (near < WormReach + VentShapes.ChimneyMargin) skin = Foot(dress, f, chimneys[chimney], wx, wz, near);
                // On a step the hot spot is only glowing crust, so no magma runs down its side. A hot spot lies in its chimney's chunk.
                if (skin != 0 && skin == dress.Magma && Step(b.Heightmap, x, z)) skin = dress.Glow;
                if (skin == 0 && a < floor) skin = Vein(dress, f, wx, wz, a / floor);
                if (skin != 0) Rock(column, solid, surface, surface, skin);
                if (near > MoundClear && a >= floor){
                    int mound = Mound(f, wx, wz, half);
                    if (mound > 0) Raise(ref b, column, solid, c, surface, math.min(surface + mound, top), dress.Rock);
                }
            }

            if (dress.Chimney == 0) return;
            for (int i = 0; i < count; i++){
                int2 p = chimneys[i].At - origin;
                if (math.all(p >= 0) && math.all(p < N)) Build(to, dress.Chimney, ref b, f, chimneys[i], origin, top);
            }

            if (dress.Worms == 0 || water == 0) return;
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int wx = origin.x + x, wz = origin.y + z;
                float near = Nearest(chimneys, count, wx, wz, out int chimney), from = chimneys[chimney].Foot + WormFrom;
                if (near < from || near > from + WormReach) continue;
                // Tufts: clumps by a noise, thinner outward.
                float share = WormShare * (1.3f - (near - from) / WormReach) * 2f * Value(wx, wz, 3.3f, f.Hash, 11u);
                if (Hash.Hash01(wx, wz, f.Hash, HashSalts.VentDress + 11u) >= share) continue;
                int c = x * N + z, surface = b.Heightmap[c];
                if (surface < 1 || surface >= top || b.Solid[c * H + surface] != 1) continue;
                ushort* at = to + c * H + surface;
                if (at[1] == water && at[0] != dress.Magma && at[0] != dress.Glow) at[1] = dress.Worms;
            }
        }

        private static float Value(int x, int z, float span, uint seed, uint salt){
            return VolcanoDress.Value(x / span, z / span, seed, HashSalts.VentDress + salt);
        }

        /// <summary>How far the floor of a crack of half width <paramref name="half" /> reaches from its middle, inside its walls.</summary>
        private static float Floor(float half){
            return half <= 2f ? 0f : math.max(FloorShare * half, half - VentShapes.CrackWall - 1f);
        }

        /// <summary>The distance from column (<paramref name="x" />, <paramref name="z" />) to the nearest chimney's middle and that chimney.</summary>
        private static float Nearest(VentShapes.Chimney* chimneys, int count, int x, int z, out int index){
            float best = float.MaxValue;
            index = 0;
            for (int i = 0; i < count; i++){
                float d = math.distancesq(chimneys[i].At, new float2(x, z));
                if (d >= best) continue;
                best = d;
                index = i;
            }

            return math.sqrt(best);
        }

        /// <summary>Writes <paramref name="block" /> over the solid voxels from <paramref name="from" /> up to <paramref name="to" />.</summary>
        private static void Rock(ushort* column, byte* solid, int from, int to, ushort block){
            for (int y = math.max(1, from); y <= to; y++)
                if (solid[y] == 1) column[y] = block;
        }

        /// <summary>Builds column <paramref name="c" /> up to <paramref name="top" />, through the water.</summary>
        private static void Raise(ref DensityChunkBuffers b, ushort* column, byte* solid, int c, int surface, int top, ushort block){
            if (top <= surface) return;
            for (int y = surface + 1; y <= top; y++){
                column[y] = block;
                solid[y] = 1;
            }

            // The flora ring of the chunks beside this one knows the ground without it.
            if (b.AnyRaised == 0) UnsafeUtility.MemClear(b.Raised, DensityLayout.Columns);
            b.AnyRaised = 1;
            b.Raised[c] += (byte)(top - surface);
            b.Heightmap[c] = (short)top;
        }

        /// <summary>The top of the ground <paramref name="e" /> blocks from the middle of <paramref name="chimney" />: a hot spot at one side of its foot, rubble round it, or 0.</summary>
        private static ushort Foot(in VentDressConfig dress, in Feature f, in VentShapes.Chimney chimney, int x, int z, float e){
            float2 side = new float2(x, z) - chimney.At, hot = -chimney.Lean / math.max(1e-3f, math.length(chimney.Lean)) * (chimney.Foot + 1f);
            if (dress.Magma != 0 && e < VentShapes.ChimneyMargin - 1 && math.distance(side, hot) < HeatReach * (.5f + Value(x, z, 2.3f, f.Hash, 9u))) return dress.Magma;
            float share = 1f - (e - chimney.Foot) / RubbleReach;
            return dress.Chimney != 0 && share > 0f && Value(x, z, 2.1f, f.Hash, 8u) < .25f + .6f * share ? dress.Chimney : (ushort)0;
        }

        /// <summary>The crack's floor at <paramref name="u" /> shares of the way from its middle to its wall: a magma vein, the glowing crust beside one, or 0.</summary>
        private static ushort Vein(in VentDressConfig dress, in Feature f, int x, int z, float u){
            // Lines where a noise crosses its middle, by the noise's slope of an even width in blocks, broken where a second one
            // is low, thinner toward the walls.
            float n = VeinNoise(f, x, z);
            float2 slope = new(VeinNoise(f, x + 1, z) - VeinNoise(f, x - 1, z), VeinNoise(f, x, z + 1) - VeinNoise(f, x, z - 1));
            float line = math.abs(n - .5f) / math.max(1e-3f, .5f * math.length(slope)), gap = Value(x, z, GapSpan, f.Hash, 3u), wide = (1.25f - .6f * u) * (.55f + .9f * Value(x, z, VeinBendSpan, f.Hash, 12u));
            if (gap > Gap && line < VeinWidth * wide) return dress.Magma;
            return gap > Gap - .08f && line < GlowWidth * wide && Value(x, z, GlowSpan, f.Hash, 4u) > GlowOver ? dress.Glow : (ushort)0;
        }

        /// <summary>The veins' noise: turned off the block grid and bent by two finer noises, so no vein runs straight along it.</summary>
        private static float VeinNoise(in Feature f, int x, int z){
            float2 p = new float2(.8f * x - .6f * z, .6f * x + .8f * z) + VeinBend * (new float2(Value(x, z, VeinBendSpan, f.Hash, 13u), Value(x, z, VeinBendSpan, f.Hash, 14u)) - .5f);
            return VolcanoDress.Value(p.x / VeinSpan, p.y / VeinSpan, f.Hash, HashSalts.VentDress + 2u);
        }

        /// <summary>Whether the ground beside column (<paramref name="x" />, <paramref name="z" />) of the chunk lies lower on some side.</summary>
        private static bool Step(short* heights, int x, int z){
            int own = heights[x * N + z];
            return x > 0 && heights[(x - 1) * N + z] < own || x < N - 1 && heights[(x + 1) * N + z] < own || z > 0 && heights[x * N + z - 1] < own || z < N - 1 && heights[x * N + z + 1] < own;
        }

        /// <summary>How high a pillow mound stands at column (<paramref name="x" />, <paramref name="z" />), 0 for none; they crowd at the edges of a crack of half width <paramref name="half" /> there.</summary>
        private static int Mound(in Feature f, int x, int z, float half){
            int2 own = (int2)math.floor(new float2(x, z) / MoundCell);
            float best = 0f;
            for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++){
                int2 g = own + new int2(i, j);
                const uint salt = HashSalts.VentDress + 5u;
                float2 s = (g + new float2(.1f + .8f * Hash.Hash01(g.x, g.y, f.Hash, salt), .1f + .8f * Hash.Hash01(g.x, g.y, f.Hash, salt + 1u))) * MoundCell;
                float size = Hash.Hash01(g.y, g.x, f.Hash, salt + 2u), radius = math.lerp(MoundRadiusMin, MoundRadiusMax, size), e = math.distancesq(s, new float2(x, z) + .5f);
                if (e >= radius * radius) continue;
                // The mound's own place decides whether it stands, so a mound is whole.
                float2 d = s - f.Centre;
                float body = VentShapes.Locate(f, d.x, d.y, out _, out float off), edge = math.abs(math.abs(off) - half);
                float chance = body > .75f ? 0f : math.lerp(MoundEdge, MoundFar, math.saturate((edge - 3f) / 6f)) * (2.2f * Value(g.x * 7, g.y * 7, MoundHeapSpan, f.Hash, 8u));
                if (Hash.Hash01(g.x, g.y, f.Hash, salt + 2u) >= chance) continue;
                best = math.max(best, math.lerp(MoundHeightMin, MoundHeightMax, size) * (1f - e / (radius * radius)) + .3f);
            }

            return (int)best;
        }

        /// <summary>
        ///     Builds <paramref name="chimney" /> in the water: a crooked spire that narrows upward, each of its columns down to
        ///     its own ground; its top at most at <paramref name="most" />. The heightmap keeps the ground.
        /// </summary>
        private static void Build(ushort* to, ushort block, ref DensityChunkBuffers b, in Feature f, in VentShapes.Chimney chimney, int2 origin, int most){
            int2 p = chimney.At - origin;
            int foot = b.Heightmap[p.x * N + p.y], top = math.min(foot + (int)math.round(chimney.Height), most);
            if (foot < 1 || top <= foot) return;
            const int m = VentShapes.ChimneyMargin, w = 2 * m + 1;
            bool* below = stackalloc bool[w * w];
            bool* layer = stackalloc bool[w * w];
            int low = foot;
            for (int k = 0; k < w * w; k++){
                int2 q = p + new int2(k / w - m, k % w - m);
                below[k] = false;
                if (math.all(q >= 0) && math.all(q < N)) low = math.min(low, b.Heightmap[q.x * N + q.y]);
            }

            for (int y = math.max(1, low + 1); y <= top; y++){
                float u = math.saturate((y - foot) / (float)(top - foot));
                // The lower half bows to one side, the whole leans to another.
                float2 axis = chimney.Lean * u + chimney.Bow * (4f * u * (1f - u));
                float radius = math.lerp(chimney.Foot, chimney.Tip, u * (1.25f - .25f * u)) + (y <= foot + 1 ? Flare * (foot + 2 - math.max(y, foot)) / 2f : 0f);
                // Knobbly: ledges every few blocks.
                radius += .5f * (VolcanoDress.Value(y / 1.7f, chimney.At.x, f.Hash, HashSalts.VentDress + 10u) - .5f) * (1f - u);
                // Only the last blocks of a wide spire are a single column.
                if (chimney.Foot >= Wide && y <= top - TipBlocks) radius = math.max(radius, 1.02f);
                int count = 0, nearest = -1;
                float best = float.MaxValue;
                for (int k = 0; k < w * w; k++){
                    int kx = k / w, kz = k % w;
                    float e = math.distancesq(new float2(kx - m, kz - m), axis);
                    // Over its foot each block stands on one of the layer under it, or beside one where the spire is thick.
                    bool side = kx > 0 && below[k - w] || kx < w - 1 && below[k + w] || kz > 0 && below[k - 1] || kz < w - 1 && below[k + 1];
                    layer[k] = e <= radius * radius && (y <= foot + 1 || below[k] || radius > Thick && side);
                    if (layer[k]) count++;
                    if (!below[k] || e >= best) continue;
                    best = e;
                    nearest = k;
                }

                // A thin tip whose axis has moved on goes straight up.
                if (count == 0 && nearest >= 0) layer[nearest] = true;
                for (int k = 0; k < w * w; k++){
                    below[k] = layer[k];
                    int2 q = p + new int2(k / w - m, k % w - m);
                    if (!layer[k] || math.any(q < 0) || math.any(q >= N)) continue;
                    int at = (q.x * N + q.y) * H + y;
                    if (b.Solid[at] != 0 || y <= b.Heightmap[q.x * N + q.y]) continue;
                    to[at] = block;
                    b.Solid[at] = 1;
                }
            }
        }
    }
}
