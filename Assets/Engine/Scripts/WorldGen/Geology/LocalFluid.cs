using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Density;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>The fluid of a local level: water or lava.</summary>
    public enum LocalFluidKind : byte{
        None = 0,
        Water = 1,
        Lava = 2
    }

    /// <summary>
    ///     The local fluid (§10.18, AD-189): per voxel column of the chunk and its ring, a fluid level above the sea
    ///     that the chunk's features hold (crater lakes, lava lakes, maars), as a pure function of the feature records, so
    ///     every chunk that lists a lake gives its columns the same level. A level L fills the column's terrain air at
    ///     y &lt; L with its fluid, as the sea fills y &lt; the water level; the passes read the column's water level as
    ///     max(sea, L) (<see cref="Level" />). Built right after the feature list, before P1.
    /// </summary>
    public static unsafe class LocalFluid{
        private const int N = DensityLayout.ChunkSize;

        /// <summary>
        ///     Columns of the ring around the chunk: the flora ring, which also covers the rock skin's reach; the map is
        ///     the chunk ± 16, 64 × 64 columns.
        /// </summary>
        public const int Ring = DensityLayout.FloraRing;

        /// <summary>Columns per side of the chunk and its ring.</summary>
        public const int Side = N + 2 * Ring;

        public const int Columns = Side * Side;

        /// <summary>The map index of chunk-relative column (x, z), x and z in −<see cref="Ring" /> … 31 + <see cref="Ring" />.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Index(int x, int z){
            return (x + Ring) * Side + z + Ring;
        }

        /// <summary>Whether chunk-relative column (x, z) lies on the map.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Covers(int x, int z){
            return x >= -Ring && x < N + Ring && z >= -Ring && z < N + Ring;
        }

        /// <summary>
        ///     The levels and kinds of the chunk's map from its feature list (<c>b.Features</c>). Sets
        ///     <see cref="DensityChunkBuffers.LocalAny" /> when any column holds a level; otherwise the map is not written
        ///     and every reader takes the sea.
        /// </summary>
        public static void Build(FeatureTypeDef* types, int2 origin, ref DensityChunkBuffers b){
            b.LocalAny = 0;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                FeatureTypeDef t = types[f.Type];
                FeatureShape shape = (FeatureShape)t.Shape;
                byte kind;
                short level;
                float radius;
                switch (shape){
                    case FeatureShape.Disc:
                        kind = t.Fluid;
                        level = t.FluidLevel;
                        radius = f.ShapeRadius;
                        break;
                    case FeatureShape.Volcano:
                        // A volcano's own lake (a crater lake of water or lava); its cinder cones hold none.
                        if (f.IsMember) continue;
                        kind = f.Fluid;
                        level = f.Level;
                        radius = VolcanoShapes.LakeRadius(f);
                        break;
                    case FeatureShape.Maar:
                        // A maar's lake below the old ground (AD-228).
                        kind = f.Fluid;
                        level = f.Level;
                        radius = RelativeShapes.LakeRadius(f);
                        break;
                    case FeatureShape.Hotspot:
                        // An active shield island's lava lake in its summit pit (§10.18).
                        kind = f.Fluid;
                        level = f.Level;
                        radius = IslandShapes.LakeRadius(f);
                        break;
                    default:
                        continue;
                }

                if (kind == (byte)LocalFluidKind.None || f.ShapeRadius <= 0 || level < 1) continue;
                if (b.LocalAny == 0){
                    for (int c = 0; c < Columns; c++) b.LocalLevel[c] = -1;
                    UnsafeUtility.MemClear(b.LocalKind, Columns);
                    b.LocalAny = 1;
                }

                Disc(f.Centre, radius, kind, level, origin, ref b);
            }
        }

        /// <summary>
        ///     A flat lake at <paramref name="level" /> over the columns closer than <paramref name="radius" /> to
        ///     <paramref name="centre" />: the same edge as <see cref="FeatureField.Fill" /> (d² &lt; r²).
        /// </summary>
        private static void Disc(int2 centre, float radius, byte kind, short level, int2 origin, ref DensityChunkBuffers b){
            float r2 = radius * radius;
            int reach = (int)math.ceil(radius);
            int2 lo = math.max(centre - reach - origin, -Ring), hi = math.min(centre + reach - origin, N + Ring - 1);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                float dx = origin.x + x - centre.x, dz = origin.y + z - centre.y;
                if (dx * dx + dz * dz >= r2) continue;
                int c = Index(x, z);
                // The higher level wins where two lakes meet; at equal levels lava wins.
                if (level < b.LocalLevel[c] || level == b.LocalLevel[c] && kind <= b.LocalKind[c]) continue;
                b.LocalLevel[c] = level;
                b.LocalKind[c] = kind;
            }
        }

        /// <summary>
        ///     The water level of chunk-relative column (x, z) (on the map): the sea's <paramref name="sea" /> or the local
        ///     level above it. Fluid fills its terrain air at y below it.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Level(in DensityChunkBuffers b, int x, int z, int sea){
            return b.LocalAny == 0 ? sea : math.max(sea, (int)b.LocalLevel[Index(x, z)]);
        }

        /// <summary><see cref="Level" /> of chunk column c (x · 32 + z).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int ColumnLevel(in DensityChunkBuffers b, int c, int sea){
            return b.LocalAny == 0 ? sea : math.max(sea, (int)b.LocalLevel[Index(c / N, c % N)]);
        }

        /// <summary>Whether the fluid under the water level of chunk-relative column (x, z) is local lava.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsLava(in DensityChunkBuffers b, int x, int z, int sea){
            if (b.LocalAny == 0) return false;
            int c = Index(x, z);
            return b.LocalLevel[c] > sea && b.LocalKind[c] == (byte)LocalFluidKind.Lava;
        }

        /// <summary>The highest water level over the map (the sea's where no local level passes it).</summary>
        public static int MaxLevel(in DensityChunkBuffers b, int sea){
            if (b.LocalAny == 0) return sea;
            int level = sea;
            for (int c = 0; c < Columns; c++) level = math.max(level, b.LocalLevel[c]);
            return level;
        }
    }
}
