using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     What lies on the rock of the lava tubes (§10.19, DEC-584, DEC-818), after the cone rock gave them their basalt rim:
    ///     patches of dark scoria on the floor, red in the middle of the largest, glowing cracks along the floor under an active
    ///     volcano with a few sulfur crusts beside them near its crater, and short basalt tips under the higher ceilings. The
    ///     floor under a skylight stays bare, so snow can lie there. Only basalt beside a tube's own air turns, so ores and the rock of a mountain spur stay.
    ///     <para>
    ///         Everything reads the world position, the tubes' pieces and its own column, so chunks agree at their borders.
    ///     </para>
    /// </summary>
    public static unsafe class TubeDress{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        /// <summary>The floor's patches: their size, how far each block frays them, and the noise over which dark and red scoria lies.</summary>
        public const float PatchSpan = 6f, Fray = .22f, ScoriaOver = .56f, RedOver = .8f;

        /// <summary>The cracks: the noise's size and the half width of its middle line at the crater and at the foot.</summary>
        public const float CrackSpan = 9f, CrackNear = .07f, CrackFar = .025f;

        /// <summary>The share of a crack's blocks that are magma, the others glowing crust.</summary>
        public const float CrackMagma = .3f;

        /// <summary>The sulfur: out to this share of the volcano's radius, beside a crack up to this many of its half widths, on this share of the blocks there.</summary>
        public const float SulfurReach = .6f, SulfurWide = 1.8f, SulfurShare = .3f;

        /// <summary>The chance of a tip per ceiling block, and the air under the ceiling a tip of one and of two pieces needs.</summary>
        public const float TipChance = .07f;

        public const int TipRoom = 4, LongTipRoom = 5;

        public static void Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b, int top){
            VolcanoBodyConfig body = cfg.VolcanoBody;
            if (b.TubeSegmentCount == 0 || !body.On || !cfg.Caves.Dressing) return;
            ushort* to = (ushort*)voxels.GetUnsafePtr();
            VoxelIds4 tips = default;
            if (cfg.Caves.Decor.Enabled)
                foreach (CaveSpeleothemDef row in cfg.Caves.Decor.Speleothems)
                    if (row.Biome == (byte)CaveBiome.Volcanic)
                        tips = row.Down;
            int upTo = math.min(top, H - 2);
            for (int s = 0; s < b.TubeSegmentCount; s++){
                LavaTubes.Segment seg = b.TubeSegments[s];
                if (seg.Kind != LavaTubes.Tube) continue;
                Feature owner = b.Features[seg.Owner];
                seg.Bounds(H, out int3 lo, out int3 hi);
                int x0 = math.max(0, lo.x - 1 - origin.x), x1 = math.min(N - 1, hi.x + 1 - origin.x);
                int z0 = math.max(0, lo.z - 1 - origin.y), z1 = math.min(N - 1, hi.z + 1 - origin.y);
                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++){
                    int c = x * N + z, surface = b.Heightmap[c], wx = origin.x + x, wz = origin.y + z;
                    ushort* column = to + c * H;
                    byte* solid = b.Solid + c * H;
                    for (int y = math.max(2, lo.y - 1); y <= math.min(math.min(upTo, surface - 1), hi.y + 1); y++){
                        // A block another piece has dressed is no basalt any more.
                        if (column[y] != body.Rock || solid[y] != 1 || !seg.Contains(wx, y, wz, surface, 1f)) continue;
                        if (Air(ref b, wx, y, wz, surface)) continue;
                        Block(cfg, body, owner, tips, ref b, column, solid, wx, y, wz, surface);
                    }
                }
            }
        }

        private static bool Air(ref DensityChunkBuffers b, int x, int y, int z, int top){
            return LavaTubes.Contains(b.TubeSegments, b.TubeSegmentCount, x, y, z, top);
        }

        private static bool UnderSkylight(ref DensityChunkBuffers b, int x, int z){
            for (int i = 0; i < b.TubeSegmentCount; i++){
                LavaTubes.Segment s = b.TubeSegments[i];
                if (s.Kind == LavaTubes.Skylight && math.distancesq(new float2(x, z) + .5f, s.A.xz) < s.HalfWidth * s.HalfWidth) return true;
            }

            return false;
        }

        private static void Block(in WorldGenConfig cfg, in VolcanoBodyConfig body, in Feature owner, in VoxelIds4 tips, ref DensityChunkBuffers b, ushort* column, byte* solid,
            int x, int y, int z, int top){
            uint salt = HashSalts.VolcanoDress;
            bool floor = solid[y + 1] == 2 && Air(ref b, x, y + 1, z, top), ceiling = solid[y - 1] == 2 && Air(ref b, x, y - 1, z, top);
            float far = math.distance(new float2(x, z), owner.Centre) / owner.ShapeRadius;
            float roll = Hash.Hash01(x + 57 * y, z - 31 * y, cfg.Seed, salt + 25u);
            ushort block = 0;
            if (floor && !UnderSkylight(ref b, x, z)){
                float patch = VolcanoDress.Value(x / PatchSpan, z / PatchSpan, cfg.Seed, salt + 26u);
                block = patch > RedOver ? cfg.VolcanoDress.Scoria : patch + Fray * (roll - .5f) > ScoriaOver ? cfg.VolcanoDress.DarkScoria : (ushort)0;
                if (owner.Activity == VolcanoShapes.Active){
                    float crack = math.abs(VolcanoDress.Value(x / CrackSpan, z / CrackSpan, cfg.Seed, salt + 27u) - .5f), half = math.lerp(CrackNear, CrackFar, math.saturate(far));
                    if (crack < half) block = roll < CrackMagma ? cfg.VolcanoDress.Magma : cfg.VolcanoDress.Glow;
                    else if (far < SulfurReach && crack < SulfurWide * half && roll < SulfurShare) block = body.Sulfur;
                }
            }

            if (block != 0) column[y] = block;
            if (!ceiling || tips.W == 0 || Hash.Hash01(x, z, cfg.Seed, salt + 29u) >= TipChance) return;
            int room = 0;
            while (room < LongTipRoom && y - 1 - room > 0 && column[y - 1 - room] == 0 && solid[y - 1 - room] == 2) room++;
            if (room < TipRoom) return;
            bool two = room >= LongTipRoom && tips.Z != 0;
            column[y - 1] = two ? tips.Z : tips.W;
            if (two) column[y - 2] = tips.W;
        }
    }
}
