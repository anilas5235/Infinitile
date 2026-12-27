using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Biomes;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Editor.Performance{
    /// <summary>
    ///     Where a player stands and flies at the place of a row, worked out from the row's first chunk as it is generated:
    ///     on open ground or above the water, or, for a row under the ground or the water, in a hollow where its content shows.
    /// </summary>
    internal static class PerfPlaces{
        /// <summary>The eye above the block the player stands on.</summary>
        private const float EyeHeight = 1.6f;

        /// <summary>The free blocks a hollow needs over its floor.</summary>
        private const int Room = 3;

        /// <summary>What a flight keeps free under it, and the columns looked at for that: every so many blocks, along the way and to both sides.</summary>
        private const int Clearance = 15, ClearStep = 8, ClearAcross = 24;

        /// <summary>Blocks round a standing place that count as seen from it, sideways and up or down; and how many of them are enough.</summary>
        private const int SeenAcross = 5, SeenUp = 4, SeenEnough = 60;

        /// <summary>The eye in <paramref name="chunk" />, near <paramref name="place" /> when that lies in it; null when the chunk has no place to stand.</summary>
        public static Vector3? Eye(PerfWorld world, PerfRow row, int2 chunk, Vector3Int? place){
            NativeParallelHashMap<int2, ChunkVoxelData> made = world.Generate(new[]{ chunk }, false);
            try{
                ushort[] voxels = new ushort[ChunkWidth * ChunkDepth * ChunkHeight];
                for (int x = 0; x < ChunkWidth; x++)
                for (int z = 0; z < ChunkDepth; z++)
                    for (int y = 0; y < ChunkHeight; y++)
                        voxels[Index(x, y, z)] = made[chunk].GetVoxel(new int3(x, y, z));
                NativeArray<Voxel.VoxelDef> defs = world.Registry.GetVoxelGenData().VoxelRenderDefs;
                int2 corner = chunk * ChunkWidth;
                int3? found = place is{ } p ? new int3(p.x - corner.x, p.y, p.z - corner.y) : null;
                if (found is{ } f && (math.any(f.xz < 0) || math.any(f.xz >= ChunkWidth))) found = null;
                int3? floor = row.Underground ? Hollow(world, row, voxels, defs, found) : Ground(world, voxels, defs, found);
                if (floor is not{ } at) return null;
                return new Vector3(corner.x + at.x + .5f, at.y + 1 + EyeHeight, corner.y + at.z + .5f);
            }
            finally{
                foreach (KeyValue<int2, ChunkVoxelData> kv in made) kv.Value.Dispose();
                made.Dispose();
            }
        }

        /// <summary>Which voxels are parts of a tree, by their id.</summary>
        private static bool[] Trees(PerfWorld world) =>
            world.VoxelNames.Select(n => n != null && (n.StartsWith("Leaves", StringComparison.Ordinal) || n.StartsWith("Log", StringComparison.Ordinal))).ToArray();

        private static int Index(int x, int y, int z) => (x * ChunkDepth + z) * ChunkHeight + y;

        /// <summary>Whether an eye may be in the block: air or water; no lava, no leaf and no plant right before it.</summary>
        private static bool Free(in Voxel.VoxelDef def) => def.IsAir || def.Liquid && def.LightEmission == 0;

        /// <summary>The block nearest to the found place, or to the middle of the chunk, that has only sky over it; one that is not a part of a tree when there is any.</summary>
        private static int3? Ground(PerfWorld world, ushort[] voxels, NativeArray<Voxel.VoxelDef> defs, int3? place){
            float2 middle = place is{ } p ? p.xz : ChunkWidth / 2;
            bool[] tree = Trees(world);
            int3? best = null;
            float bestScore = float.MaxValue;
            for (int x = 0; x < ChunkWidth; x++)
            for (int z = 0; z < ChunkDepth; z++){
                int y = ChunkHeight - 4;
                while (y > 0 && !defs[voxels[Index(x, y, z)]].Collision && !defs[voxels[Index(x, y, z)]].Liquid) y--;
                if (y == 0 || !Free(defs[voxels[Index(x, y + 2, z)]])) continue;
                float score = math.distance(new float2(x, z), middle) + (tree[voxels[Index(x, y, z)]] ? 1000f : 0f);
                if (score >= bestScore) continue;
                bestScore = score;
                best = new int3(x, y, z);
            }

            return best;
        }

        /// <summary>
        ///     The floor of a hollow under rock or water. Of all of them the one with the most of the row's content round it; where
        ///     the content is no voxel, the one nearest to the found place, or the highest one when that lies elsewhere. A place found
        ///     in water is given at the water's surface: there the nearest one counts sideways, first one with water in it.
        /// </summary>
        private static int3? Hollow(PerfWorld world, PerfRow row, ushort[] voxels, NativeArray<Voxel.VoxelDef> defs, int3? place){
            bool[] shown = Shown(world, row), tree = Trees(world);
            bool look = voxels.Any(id => shown[id]);
            bool atSurface = place is{ } wet && wet.y == world.Config.WorldGen.WaterLevel + 1;
            int3? best = null;
            float bestScore = float.MinValue;
            for (int x = 1; x < ChunkWidth - 1; x++)
            for (int z = 1; z < ChunkDepth - 1; z++){
                int roof = ChunkHeight - 1; // the highest block that covers, trees left out: nothing over it is under the ground
                while (roof > 0 && (!defs[voxels[Index(x, roof, z)]].Collision || tree[voxels[Index(x, roof, z)]])) roof--;
                for (int y = 2, free = 0; y < ChunkHeight - 1; y++){
                    if (Free(defs[voxels[Index(x, y, z)]])){
                        free++;
                        continue;
                    }

                    if (free >= Room) Rate(y - free - 1, free);
                    free = 0;
                }

                if (!row.OnSeaFloor) continue;
                int bed = roof;
                if (bed > 0 && Enumerable.Range(1, Room).All(i => bed + i < ChunkHeight && defs[voxels[Index(x, bed + i, z)]].Liquid && Free(defs[voxels[Index(x, bed + i, z)]]))) Rate(bed, Room);
                continue;

                void Rate(int floor, int height){
                    if (!defs[voxels[Index(x, floor, z)]].Collision || floor + Room > roof && !defs[voxels[Index(x, floor + 2, z)]].Liquid) return;
                    int3 at = new(x, floor, z);
                    float score = look ? math.min(Seen(voxels, shown, at), SeenEnough) + math.min(height, 12) * .5f : place is not{ } p ? height :
                        atSurface ? (defs[voxels[Index(x, floor + 1, z)]].Liquid ? 5f : 0f) - math.distance(at.xz, p.xz) + floor * .001f : -math.distance(at, p);
                    if (score <= bestScore) return;
                    bestScore = score;
                    best = at;
                }
            }

            if (best is not{ } stand || row.OnSeaFloor) return best;
            // A river or a lake with air over it: at the surface, not on its bed.
            int top = stand.y;
            while (top + 1 < ChunkHeight && defs[voxels[Index(stand.x, top + 1, stand.z)]].Liquid) top++;
            if (top > stand.y && top + 2 < ChunkHeight && defs[voxels[Index(stand.x, top + 1, stand.z)]].IsAir && defs[voxels[Index(stand.x, top + 2, stand.z)]].IsAir) stand.y = top;
            return stand;
        }

        private static int Seen(ushort[] voxels, bool[] shown, int3 at){
            int n = 0;
            for (int x = math.max(0, at.x - SeenAcross); x <= math.min(ChunkWidth - 1, at.x + SeenAcross); x++)
            for (int z = math.max(0, at.z - SeenAcross); z <= math.min(ChunkDepth - 1, at.z + SeenAcross); z++)
            for (int y = math.max(0, at.y - SeenUp); y <= math.min(ChunkHeight - 1, at.y + 2 * SeenUp); y++)
                if (shown[voxels[Index(x, y, z)]] && ++n >= SeenEnough)
                    return n;
            return n;
        }

        /// <summary>Which voxels the row's place is looked for by: <see cref="PerfRow.Look" />, or the voxels it needs.</summary>
        private static bool[] Shown(PerfWorld world, PerfRow row){
            string[] names = row.Look?.Split('|') ?? row.Needs.SelectMany(n => n.Facts).ToArray();
            return world.VoxelNames.Select((v, id) => id > 0 && names.Any(n => n.EndsWith("*", StringComparison.Ordinal) ? v.StartsWith(n[..^1], StringComparison.Ordinal) : v == n)).ToArray();
        }

        /// <summary>
        ///     A flight over the biome of a biome row: through the middle of one of its chunks along the line that keeps longest to the
        ///     biome. The share says how much of the way lies over it: a rare biome is smaller than a flight. The height is that of the
        ///     goal run, or higher where the ground under the way comes too near to it.
        /// </summary>
        public static PerfTourFlight Flight(PerfWorld world, PerfRow row, IEnumerable<int2> chunks){
            int[] map = world.Map(out _);
            int biome = Array.IndexOf(world.BiomeNames, row.Target);
            PerfTourFlight best = default;
            foreach (int2 chunk in chunks)
                for (int yaw = 0; yaw < 180; yaw += 45){
                    float2 middle = chunk * ChunkWidth + ChunkWidth / 2, way = new(math.sin(math.radians(yaw)), math.cos(math.radians(yaw)));
                    int over = 0, steps = 0;
                    for (float t = -PerfTour.FlightLength / 2; t <= PerfTour.FlightLength / 2; t += ChunkWidth / 2f, steps++){
                        int2 at = (int2)math.floor((middle + way * t) / ChunkWidth) + PerfWorld.MapHalf;
                        if (math.all(at >= 0) && math.all(at < 2 * PerfWorld.MapHalf) && map[at.y * 2 * PerfWorld.MapHalf + at.x] == biome) over++;
                    }

                    if ((float)over / steps <= best.share) continue;
                    float2 from = middle - way * PerfTour.FlightLength / 2;
                    best = new PerfTourFlight{ x = from.x, z = from.y, yaw = yaw, share = (float)over / steps };
                }

            if (best.share <= 0f) return best;
            float2 start = new(best.x, best.z), ahead = new(math.sin(math.radians(best.yaw)), math.cos(math.radians(best.yaw))), side = new(-ahead.y, ahead.x);
            List<float2> points = new();
            for (float t = 0f; t <= PerfTour.FlightLength; t += ClearStep)
                for (float s = -ClearAcross; s <= ClearAcross; s += ClearStep)
                    points.Add(math.floor(start + ahead * t + side * s));
            using BiomeColumns columns = BiomeColumnSampler.Sample(world.Graph, world.Config.WorldGen.Layout, PerfWorld.Seed, points.ToArray(), true, waterLevel: world.Config.WorldGen.WaterLevel);
            best.y = GoalRunRig.FlightHeight;
            for (int i = 0; i < points.Count; i++) best.y = math.max(best.y, columns.Top[i] + Clearance);
            return best;
        }
    }
}
