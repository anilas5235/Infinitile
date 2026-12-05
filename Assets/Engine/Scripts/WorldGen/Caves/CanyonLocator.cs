using System.Collections.Generic;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     Finds canyons from their start hashes alone: no chunk is generated. A canyon's place is the middle of its path
    ///     (where it is widest), at the top of the column there.
    /// </summary>
    public static class CanyonLocator{
        /// <summary>The search radius in blocks around the caller.</summary>
        public const int MaxRadius = 2048;

        /// <summary>A canyon found by <see cref="Find" />: its start, its middle column and the distance from the caller.</summary>
        public readonly struct Found{
            public readonly CanyonPath.Start Start;
            public readonly int2 Middle;
            public readonly float Distance;

            public Found(in CanyonPath.Start start, int2 middle, float distance){
                Start = start;
                Middle = middle;
                Distance = distance;
            }
        }

        /// <summary>The column in the middle of the canyon's path: the path's x and z do not depend on its start height.</summary>
        public static int2 Middle(in CanyonPath.Start start, uint seed, in CaveConfig caves){
            return Middle(start, seed, caves, start.Length);
        }

        /// <summary>The column in the middle of the first <paramref name="length" /> steps of the canyon's path.</summary>
        public static int2 Middle(in CanyonPath.Start start, uint seed, in CaveConfig caves, int length){
            float3 p = new(start.Column.x + .5f, 0f, start.Column.y + .5f);
            CanyonPath.Heading h = new(start.Direction);
            int half = length / 2;
            for (int step = 0; step < half; step++){
                p += h.Direction;
                CanyonPath.Steer(ref h, start.Id, step, seed, caves);
            }

            return (int2)math.floor(p.xz);
        }

        /// <summary>
        ///     Up to <paramref name="count" /> canyons nearest to <paramref name="from" /> (by their middle) within
        ///     <paramref name="radius" /> blocks, nearest first, into <paramref name="found" />. False when canyons are off or none lies within reach.
        /// </summary>
        public static bool Find(in CaveConfig caves, uint seed, int2 from, int count, List<Found> found, int radius = MaxRadius){
            found.Clear();
            if (!caves.Canyons || caves.CanyonChance <= 0f) return false;
            int2 home = from >> 5;
            int r = (radius >> 5) + 1;
            for (int dz = -r; dz <= r; dz++)
            for (int dx = -r; dx <= r; dx++){
                if (!CanyonPath.StartOf(home + new int2(dx, dz), seed, caves, out CanyonPath.Start start)) continue;
                int2 middle = Middle(start, seed, caves);
                float distance = math.distance((float2)middle, (float2)from);
                if (distance <= radius) found.Add(new Found(start, middle, distance));
            }

            found.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            if (found.Count > count) found.RemoveRange(count, found.Count - count);
            return found.Count > 0;
        }

        /// <summary>
        ///     <see cref="Find" /> as located columns: the middle of each canyon the water test keeps (§10.17, the middle of
        ///     its shortened path), with its top terrain voxel and wet flag from the density generator's 2D program.
        /// </summary>
        public static bool Find(CompiledNoiseGraph graph, in WorldGenConfig worldGen, int2 from, int count, List<LocatedColumn> places, int radius = MaxRadius){
            List<Found> found = new(count);
            if (!Find(worldGen.Caves, worldGen.Seed, from, math.max(4 * count, count + 8), found, radius)) return false;
            int kept = 0;
            foreach (Found f in found){
                if (kept == count) break;
                int length = CanyonPath.WaterEnd(graph, f.Start, worldGen.Seed, worldGen.Caves, worldGen.WaterLevel);
                if (worldGen.Caves.CanyonWaterDistance > 0 && length < math.max(1, worldGen.Caves.CanyonMinLength)) continue;
                int2 middle = Middle(f.Start, worldGen.Seed, worldGen.Caves, length);
                BiomeLocator.Top(graph, worldGen.Layout, worldGen.Seed, middle, out int top, out bool wet, worldGen.WaterLevel);
                places.Add(new LocatedColumn(middle, top, wet));
                kept++;
            }

            return kept > 0;
        }
    }
}
