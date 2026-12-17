using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>Work of the geothermal stamps (P6e), summed over chunks.</summary>
    public struct GeothermalWorkCounters{
        /// <summary>Fields that reach a chunk's columns, the stamp attempts in them, and the stamps placed by kind.</summary>
        public long Fields, Attempts, Pools, Terraces, Geysers, Crusts;

        /// <summary>Voxels the stamps wrote.</summary>
        public long Voxels;

        public void Add(in GeothermalWorkCounters o){
            Fields += o.Fields;
            Attempts += o.Attempts;
            Pools += o.Pools;
            Terraces += o.Terraces;
            Geysers += o.Geysers;
            Crusts += o.Crusts;
            Voxels += o.Voxels;
        }

        public override string ToString(){
            return $"geothermal: fields {Fields}, attempts {Attempts}, pools {Pools}, terraces {Terraces}, geysers {Geysers}, crusts {Crusts}, voxels {Voxels}";
        }
    }

    /// <summary>
    ///     P6e (§10.18, AD-137, AD-231): the small things of the geothermal fields, each wholly inside one chunk, so the chunk
    ///     decides it alone, like the ponds. Per listed field about one attempt per <see cref="ColumnsPerAttempt" /> of its
    ///     columns in the chunk, each a hashed spot and kind: a hot-spring pool (water over a Travertine bed, a Travertine rim
    ///     cut to its level), a run of terraces down the steepest of the four axis directions (small pools stepping down one
    ///     block at a time, each held by a Travertine lip), a geyser cone (a stepped Sinter mound with a vent hole) or a sulfur
    ///     crust. A stamp needs dry solid ground with <see cref="Under" /> solid voxels under every top it touches and no
    ///     other stamp there. Its water comes after the surface pass, so it never freezes (DEC-830).
    /// </summary>
    public static unsafe class GeothermalStamps{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        /// <summary>One attempt per this many of a field's columns in the chunk.</summary>
        public const int ColumnsPerAttempt = 64;

        /// <summary>The kinds' shares: pool, terrace and geyser cone; the rest are sulfur crusts.</summary>
        public const float PoolShare = .5f, TerraceShare = .2f, GeyserShare = .15f;

        /// <summary>Solid voxels every top under a stamp stands on.</summary>
        public const int Under = 3;

        /// <summary>A pool's half axes (3…8 wide); its tops (pool and rim) lie within <see cref="PoolStep" /> of each other.</summary>
        public const float PoolRadiusMin = 1.5f, PoolRadiusMax = 4f;

        public const int PoolStep = 1;

        /// <summary>A pool this large on both axes is two deep inside <see cref="PoolDeepCore" /> of its normalised squared radius.</summary>
        public const float PoolDeepFrom = 2.5f, PoolDeepCore = .35f;

        /// <summary>
        ///     The terraces: 2…5 steps <see cref="TerraceSpacing" /> apart along an axis, each three wide with a lip two out; the
        ///     ground falls at least <see cref="TerraceDropMin" /> over the run, and a lip or floor is built up at most
        ///     <see cref="TerraceBuild" /> over the ground.
        /// </summary>
        public const int TerraceStepsMin = 2, TerraceStepsMax = 5, TerraceSpacing = 4, TerraceDropMin = 2, TerraceBuild = 3;

        /// <summary>A geyser cone: 2…4 high, base radius 2…3, on ground whose tops lie within one of each other.</summary>
        public const int GeyserHeightMin = 2, GeyserHeightMax = 4;

        public const float GeyserRadiusMin = 2f, GeyserRadiusMax = 3f;

        /// <summary>A sulfur crust's radius.</summary>
        public const float CrustRadiusMin = 1f, CrustRadiusMax = 2f;

        private struct Context{
            public ushort* Voxels;
            public byte* Solid;
            public int* Top;
            public byte* Used;
            public ushort Water, Travertine, Sinter, Sulfur;
            public int High;
            public long Written;
        }

        /// <summary>Stamps the chunk's fields; returns the highest y it wrote a voxel at + 1, or <paramref name="airFrom" /> when higher.</summary>
        public static int Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b, ref GeothermalWorkCounters counters, int airFrom){
            VolcanoBodyConfig body = cfg.VolcanoBody;
            if (b.FeatureNodes == 0 || body.Travertine == 0 || cfg.WaterVoxel == 0) return airFrom;
            int* top = stackalloc int[N * N];
            byte* used = stackalloc byte[N * N];
            bool any = false;
            Context x = default;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (f.ShapeRadius <= 0 || b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Geothermal) continue;
                int columns = Columns(f, origin);
                if (columns == 0) continue;
                if (!any){
                    for (int c = 0; c < N * N; c++) top[c] = -2;
                    UnsafeUtility.MemClear(used, N * N);
                    x = new Context{
                        Voxels = (ushort*)voxels.GetUnsafePtr(), Solid = b.Solid, Top = top, Used = used, Water = cfg.WaterVoxel, Travertine = body.Travertine,
                        Sinter = body.Sinter != 0 ? body.Sinter : body.Travertine, Sulfur = body.Sulfur != 0 ? body.Sulfur : body.Travertine, High = airFrom
                    };
                    any = true;
                }

                counters.Fields++;
                int attempts = math.max(1, (columns + ColumnsPerAttempt / 2) / ColumnsPerAttempt);
                uint seed = cfg.Seed ^ f.Hash;
                for (int k = 0; k < attempts; k++){
                    counters.Attempts++;
                    uint salt = HashSalts.GeothermalStamp;
                    float kindRoll = Hash.Hash01(origin.x, k, origin.y, seed, salt);
                    float u = Hash.Hash01(origin.x, k, origin.y, seed, salt + 1u), v = Hash.Hash01(origin.x, k, origin.y, seed, salt + 2u);
                    float s1 = Hash.Hash01(origin.x, k, origin.y, seed, salt + 3u), s2 = Hash.Hash01(origin.x, k, origin.y, seed, salt + 4u);
                    float s3 = Hash.Hash01(origin.x, k, origin.y, seed, salt + 5u);
                    if (kindRoll < PoolShare){
                        float a = math.lerp(PoolRadiusMin, PoolRadiusMax, s1), r2 = math.lerp(PoolRadiusMin, PoolRadiusMax, s2);
                        int reach = (int)math.ceil(math.max(a, r2)) + 1;
                        if (!Spot(f, origin, reach, u, v, out int cx, out int cz)) continue;
                        if (Pool(ref x, ref b, cx, cz, a, r2, reach)) counters.Pools++;
                    }
                    else if (kindRoll < PoolShare + TerraceShare){
                        int steps = math.min(TerraceStepsMax, TerraceStepsMin + (int)(s1 * (TerraceStepsMax - TerraceStepsMin + 1)));
                        if (!Spot(f, origin, 2, u, v, out int cx, out int cz)) continue;
                        if (Terrace(ref x, ref b, cx, cz, steps)) counters.Terraces++;
                    }
                    else if (kindRoll < PoolShare + TerraceShare + GeyserShare){
                        int height = math.min(GeyserHeightMax, GeyserHeightMin + (int)(s1 * (GeyserHeightMax - GeyserHeightMin + 1)));
                        float radius = math.lerp(GeyserRadiusMin, GeyserRadiusMax, s2);
                        int reach = (int)math.ceil(radius) + 1;
                        if (!Spot(f, origin, reach, u, v, out int cx, out int cz)) continue;
                        if (Geyser(ref x, ref b, cx, cz, radius, height)) counters.Geysers++;
                    }
                    else{
                        float radius = math.lerp(CrustRadiusMin, CrustRadiusMax, s3);
                        int reach = (int)math.ceil(radius);
                        if (!Spot(f, origin, reach, u, v, out int cx, out int cz)) continue;
                        if (Crust(ref x, ref b, cx, cz, radius)) counters.Crusts++;
                    }
                }
            }

            counters.Voxels += x.Written;
            return any ? x.High : airFrom;
        }

        /// <summary>The chunk's columns inside field <paramref name="f" />'s shape radius.</summary>
        private static int Columns(in Feature f, int2 origin){
            int radius = f.ShapeRadius;
            if (f.Centre.x + radius < origin.x || f.Centre.x - radius >= origin.x + N || f.Centre.y + radius < origin.y || f.Centre.y - radius >= origin.y + N)
                return 0;
            int n = 0;
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                float dx = origin.x + x - f.Centre.x, dz = origin.y + z - f.Centre.y;
                if (dx * dx + dz * dz < (float)radius * radius) n++;
            }

            return n;
        }

        /// <summary>A stamp's centre from two rolls, <paramref name="reach" /> inside the chunk's edges and inside the field; false when it does not fit.</summary>
        private static bool Spot(in Feature f, int2 origin, int reach, float u, float v, out int cx, out int cz){
            cx = cz = 0;
            if (2 * reach >= N) return false;
            cx = reach + (int)(u * (N - 2 * reach));
            cz = reach + (int)(v * (N - 2 * reach));
            float dx = origin.x + cx - f.Centre.x, dz = origin.y + cz - f.Centre.y;
            return dx * dx + dz * dz < (float)f.ShapeRadius * f.ShapeRadius;
        }

        /// <summary>
        ///     The column's dry open top: its highest non-air voxel when that is terrain with <see cref="Under" /> terrain voxels
        ///     under it (not water, lava, ice, a snow layer or carved); −1 otherwise, and on a column a stamp already took.
        /// </summary>
        private static int Top(ref Context x, ref DensityChunkBuffers b, int px, int pz){
            if (px < 0 || px >= N || pz < 0 || pz >= N) return -1;
            int c = px * N + pz;
            if (x.Used[c] != 0) return -1;
            if (x.Top[c] != -2) return x.Top[c];
            int found = -1;
            int column = c * H;
            int y = math.min(H - 1, x.High - 1);
            while (y > 0 && x.Voxels[column + y] == 0) y--;
            if (y > Under){
                bool ok = true;
                for (int d = 0; d <= Under && ok; d++) ok = x.Solid[column + y - d] == 1;
                if (ok) found = y;
            }

            x.Top[c] = found;
            return found;
        }

        private static void Set(ref Context x, int px, int y, int pz, ushort voxel, bool solid){
            int i = (px * N + pz) * H + y;
            x.Voxels[i] = voxel;
            x.Solid[i] = solid ? (byte)1 : (byte)0;
            x.Written++;
            if (voxel != 0) x.High = math.max(x.High, y + 1);
        }

        /// <summary>Column (px, pz) made to end at <paramref name="y" /> with <paramref name="voxel" />: filled up from its top or cut down to it.</summary>
        private static void Column(ref Context x, int px, int pz, int ground, int y, ushort voxel){
            for (int k = ground + 1; k < y; k++) Set(ref x, px, k, pz, x.Travertine, true);
            Set(ref x, px, y, pz, voxel, voxel != x.Water);
            for (int k = y + 1; k <= ground; k++) Set(ref x, px, k, pz, 0, false);
        }

        private static void Take(ref Context x, int px, int pz){
            x.Used[px * N + pz] = 1;
        }

        /// <summary>
        ///     A hot-spring pool: an ellipse of half axes <paramref name="a" /> and <paramref name="r2" /> and its one-voxel rim,
        ///     all tops within <see cref="PoolStep" />; the level is the lowest top, the rim is cut to it and turned to Travertine,
        ///     the water lies over a Travertine bed, two deep in a large pool's middle.
        /// </summary>
        private static bool Pool(ref Context x, ref DensityChunkBuffers b, int cx, int cz, float a, float r2, int reach){
            int h = int.MaxValue, hMax = -1;
            for (int px = cx - reach; px <= cx + reach; px++)
            for (int pz = cz - reach; pz <= cz + reach; pz++){
                if (Inside(px - cx, pz - cz, a + 1f, r2 + 1f) > 1f) continue;
                int t = Top(ref x, ref b, px, pz);
                if (t < 0) return false;
                h = math.min(h, t);
                hMax = math.max(hMax, t);
                if (hMax - h > PoolStep) return false;
            }

            bool deep = math.min(a, r2) >= PoolDeepFrom;
            for (int px = cx - reach; px <= cx + reach; px++)
            for (int pz = cz - reach; pz <= cz + reach; pz++){
                if (Inside(px - cx, pz - cz, a + 1f, r2 + 1f) > 1f) continue;
                int t = x.Top[px * N + pz];
                float d = Inside(px - cx, pz - cz, a, r2);
                if (d > 1f) Column(ref x, px, pz, t, h, x.Travertine);
                else{
                    int depth = deep && d < PoolDeepCore ? 2 : 1;
                    Column(ref x, px, pz, t, h - depth, x.Travertine);
                    for (int y = h - depth + 1; y <= h; y++) Set(ref x, px, y, pz, x.Water, false);
                }

                Take(ref x, px, pz);
            }

            return true;
        }

        /// <summary>The squared, normalised distance of (dx, dz) in the axis-aligned ellipse with half axes a and b.</summary>
        private static float Inside(float dx, float dz, float a, float b){
            float u = dx / a, v = dz / b;
            return u * u + v * v;
        }

        /// <summary>
        ///     A run of <paramref name="steps" /> terraces from (cx, cz) down the axis direction whose ground falls most over the
        ///     run: step k is a 3 × 3 pool at the uphill top − k, its 5 × 5 lip at the same height; a lip shared by two steps
        ///     keeps the higher one, so every pool is held. The ground under each column lies at most <see cref="TerraceBuild" />
        ///     under what is built there and at most one above a pool.
        /// </summary>
        private static bool Terrace(ref Context x, ref DensityChunkBuffers b, int cx, int cz, int steps){
            int h0 = Top(ref x, ref b, cx, cz);
            if (h0 < 0) return false;
            int length = TerraceSpacing * (steps - 1);
            int2 dir = default;
            int drop = -1;
            for (int k = 0; k < 4; k++){
                int2 d = k == 0 ? new int2(1, 0) : k == 1 ? new int2(-1, 0) : k == 2 ? new int2(0, 1) : new int2(0, -1);
                int2 end = new int2(cx, cz) + d * length;
                int t = Top(ref x, ref b, end.x, end.y);
                if (t < 0 || h0 - t <= drop) continue;
                drop = h0 - t;
                dir = d;
            }

            if (drop < TerraceDropMin) return false;
            int2 side = new int2(dir.y, dir.x);
            // The wanted top per column: a pool's level (water, its bed one under) or a lip's height.
            const int span = TerraceSpacing * (TerraceStepsMax - 1) + 5;
            int* want = stackalloc int[span * 5];
            bool* wet = stackalloc bool[span * 5];
            for (int i = 0; i < span * 5; i++){
                want[i] = -1;
                wet[i] = false;
            }

            int along = length + 5;
            for (int k = 0; k < steps; k++){
                int level = h0 - k;
                for (int s = -2; s <= 2; s++)
                for (int a = -2; a <= 2; a++){
                    int i = (TerraceSpacing * k + a + 2) * 5 + s + 2;
                    bool pool = math.abs(s) <= 1 && math.abs(a) <= 1;
                    if (pool){
                        want[i] = level;
                        wet[i] = true;
                    }
                    else if (!wet[i] || want[i] < level) want[i] = math.max(want[i], level);
                }
            }

            // A lip next to a lower pool keeps its own height; a pool's water may only meet a lip at least as high or water at its level.
            for (int t = 0; t < along; t++)
            for (int s = -2; s <= 2; s++){
                int i = t * 5 + s + 2;
                if (want[i] < 0) continue;
                int2 p = new int2(cx, cz) + dir * (t - 2) + side * s;
                int g = Top(ref x, ref b, p.x, p.y);
                if (g < 0) return false;
                int built = wet[i] ? want[i] - 1 : want[i];
                if (built - g > TerraceBuild || g - want[i] > 1) return false;
            }

            for (int t = 0; t < along; t++)
            for (int s = -2; s <= 2; s++){
                int i = t * 5 + s + 2;
                if (want[i] < 0) continue;
                int2 p = new int2(cx, cz) + dir * (t - 2) + side * s;
                int g = x.Top[p.x * N + p.y];
                if (wet[i]){
                    Column(ref x, p.x, p.y, g, want[i] - 1, x.Travertine);
                    Set(ref x, p.x, want[i], p.y, x.Water, false);
                }
                else Column(ref x, p.x, p.y, g, want[i], x.Travertine);
                Take(ref x, p.x, p.y);
            }

            return true;
        }

        /// <summary>
        ///     A geyser cone: on ground whose tops lie within one of each other, cut to the lowest, a mound of Sinter
        ///     <paramref name="height" /> high whose layers narrow from <paramref name="radius" />, with a one-wide vent hole
        ///     from its top down to the ground.
        /// </summary>
        private static bool Geyser(ref Context x, ref DensityChunkBuffers b, int cx, int cz, float radius, int height){
            int reach = (int)math.ceil(radius) + 1;
            int h = int.MaxValue, hMax = -1;
            for (int px = cx - reach; px <= cx + reach; px++)
            for (int pz = cz - reach; pz <= cz + reach; pz++){
                float dx = px - cx, dz = pz - cz;
                if (dx * dx + dz * dz > (radius + 1f) * (radius + 1f)) continue;
                int t = Top(ref x, ref b, px, pz);
                if (t < 0) return false;
                h = math.min(h, t);
                hMax = math.max(hMax, t);
                if (hMax - h > 1) return false;
            }

            if (h + height >= H - 1) return false;
            for (int px = cx - reach; px <= cx + reach; px++)
            for (int pz = cz - reach; pz <= cz + reach; pz++){
                float dx = px - cx, dz = pz - cz, d2 = dx * dx + dz * dz;
                if (d2 > (radius + 1f) * (radius + 1f)) continue;
                int g = x.Top[px * N + pz];
                int up = 0;
                for (int j = 1; j <= height; j++){
                    float rj = radius * (1f - (j - 1f) / height);
                    if (d2 <= rj * rj + .25f) up = j;
                }

                // The ground under the mound turns to Sinter too, so the cone stands on its own crust; the vent stays open down to it.
                Column(ref x, px, pz, g, h, up > 0 ? x.Sinter : x.Voxels[(px * N + pz) * H + g]);
                if (px != cx || pz != cz)
                    for (int y = h + 1; y <= h + up; y++)
                        Set(ref x, px, y, pz, x.Sinter, true);

                Take(ref x, px, pz);
            }

            return true;
        }

        /// <summary>A sulfur crust: the top voxels of a disk turned to Sulfur.</summary>
        private static bool Crust(ref Context x, ref DensityChunkBuffers b, int cx, int cz, float radius){
            int reach = (int)math.ceil(radius);
            bool any = false;
            for (int px = cx - reach; px <= cx + reach; px++)
            for (int pz = cz - reach; pz <= cz + reach; pz++){
                float dx = px - cx, dz = pz - cz;
                if (dx * dx + dz * dz > radius * radius + .25f) continue;
                int t = Top(ref x, ref b, px, pz);
                if (t < 0) continue;
                Set(ref x, px, t, pz, x.Sulfur, true);
                Take(ref x, px, pz);
                any = true;
            }

            return any;
        }
    }
}
