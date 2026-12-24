using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     The crystals of a crystal cave (§10.19, DEC-943, DEC-1000): the pale lining on its floor, walls and roof with patches of
    ///     glowing crystal, beams that lean through the room, and clusters on both. A beam comes from the record alone; the rock
    ///     round the room is a function of the record too (<see cref="HighlightShapes.Space.InSkin" />), so what a voxel at the
    ///     chunk's edge touches in the next chunk is computed, not read, and both chunks at a seam agree.
    /// </summary>
    internal static unsafe class CrystalDress{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;

        /// <summary>The fewest and the most beams of a room, by its size.</summary>
        internal const int BeamsMin = 7, BeamsMax = 14;

        /// <summary>The share of the free voxels at the lining and at the beams that hold a cluster: over a floor, and elsewhere inside and outside a group.</summary>
        internal const float FloorShare = .15f, GroupShare = .3f, LooseShare = .025f;

        /// <summary>The clusters' groups: their cell, and the noise over which one is.</summary>
        private const float GroupCell = 6f, GroupMin = .56f;

        /// <summary>
        ///     The glowing crystal in the lining: most of the floor, and few large patches of the walls and the roof, so the beams
        ///     stand out against them. The patches' cell, and the noise over which it glows on a floor and elsewhere.
        /// </summary>
        private const float PatchCell = 7f, FloorMin = .36f, WallMin = .76f;

        /// <summary>The free blocks between two beams; none in a room so small that they find no place.</summary>
        private const float Apart = 1.5f;

        /// <summary>How many blocks of a beam stand in the open at least, so none is a lone block on a wall.</summary>
        private const int OpenLength = 7;

        /// <summary>How near to the way in no beam comes, over its own radius.</summary>
        private const float MouthRoom = 4.5f;

        /// <summary>One beam: from inside the rock along its direction, tapering to a point.</summary>
        internal struct Beam{
            public float3 From, Dir;
            public float Length, Radius;

            /// <summary>Whether the voxel lies in the beam.</summary>
            public readonly bool Holds(int x, int y, int z){
                float3 d = new float3(x, y, z) - From;
                float t = math.dot(d, Dir);
                if (t < 0f || t > Length) return false;
                float r = Radius * math.min(1f, .3f + (Length - t) / 5f);
                return math.dot(d, d) - t * t < r * r;
            }
        }

        /// <summary>The beams of the room into <paramref name="beams" /> (<see cref="BeamsMax" />); how many.</summary>
        internal static int Beams(in HighlightShapes.Space s, Beam* beams){
            float size = math.saturate((s.Half - 11f) / 7f);
            int wanted = (int)math.round(math.lerp(BeamsMin, BeamsMax, size)), count = 0;
            float2 side = new(-s.Axis.y, s.Axis.x);
            // The way in: from the tube's mouth to where a visitor arrives.
            float3 mouth = At(s.Middle + s.Dir * s.TubeFrom, s.TubeY), inside = At(s.Middle + s.Dir * (s.TubeFrom - 6f), s.TubeY);
            // One too near to the way in or to another, or hidden in the rock, is drawn again.
            int tries = 12 * wanted;
            for (int k = 0; k < tries && count < wanted; k++){
                uint h = Hash.Hash32(k, 0, s.Seed, 22u), g = Hash.Mix(h ^ 0x9E3779B9u);
                float place = (h & 0xFF) / 256f, across = (h >> 8 & 0xFF) / 256f, turn = (h >> 16 & 0xFF) / 256f, lean = (h >> 24) / 256f;
                float2 outward = Turn(16f * ((k + place) / wanted % 1f)), away = Turn(16f * turn);
                float3 q, dir;
                if (k % 5 < 2){
                    // Out of the floor, leaning over it.
                    q = new float3(outward * math.lerp(.25f, .8f, across), 0f);
                    dir = At(Unit(away - outward) * math.lerp(.35f, 1.5f, lean), 1f);
                }
                else if (k % 5 < 4){
                    // Out of a wall, across the room.
                    float up = math.lerp(.15f, .7f, across);
                    q = new float3(outward * math.sqrt(1f - up * up), up);
                    dir = At(Unit(away * .8f - outward), math.lerp(-.5f, .8f, lean) * (up > .45f ? -1f : 1f));
                }
                else{
                    // Down from the roof.
                    q = new float3(outward * math.lerp(.15f, .6f, across), 0f);
                    q.z = math.sqrt(1f - math.dot(q.xy, q.xy));
                    dir = At(Unit(away - outward) * math.lerp(.4f, 1.6f, lean), -1f);
                }

                // The axes of the room in the world; a floor's beam starts under the lowest floor.
                float2 plan = q.x * s.Half * s.Axis + q.y * s.Across * side;
                float2 way = dir.x * s.Axis + dir.z * side;
                Beam beam = new(){ From = At(s.Middle + plan, s.Foot + q.z * s.Height), Dir = At(way, dir.y) };
                beam.Dir /= math.sqrt(math.dot(beam.Dir, beam.Dir));
                float root = k % 5 < 2 ? 1.5f : s.Rough + 2f;
                beam.From -= beam.Dir * root;
                beam.Radius = math.lerp(1f, 1.3f + .4f * size, (g & 0xFF) / 256f * (g & 0xFF) / 256f);
                beam.Length = root + math.lerp(10f, 17f + 11f * size, (g >> 8 & 0xFF) / 256f);
                float free = MouthRoom + beam.Radius;
                if (Distance2(beam, mouth) < free * free || Distance2(beam, inside) < free * free) continue;
                if (Touches(beam, beams, count, k < tries / 2 ? Apart : 0f) || !InTheOpen(s, beam)) continue;
                beams[count++] = beam;
            }

            return count;
        }

        /// <summary>Whether the beam comes too near to one of the others.</summary>
        private static bool Touches(in Beam beam, Beam* beams, int count, float apart){
            const int steps = 12;
            for (int i = 0; i < count; i++){
                float least = beam.Radius + beams[i].Radius + apart;
                for (int k = 0; k <= steps; k++)
                    if (Distance2(beams[i], beam.From + beam.Dir * (beam.Length * k / steps)) < least * least)
                        return true;
            }

            return false;
        }

        /// <summary>Whether enough of the beam's middle line runs through the room.</summary>
        private static bool InTheOpen(in HighlightShapes.Space s, in Beam beam){
            int open = 0;
            for (int t = 1; t < beam.Length && open < OpenLength; t++){
                int3 p = (int3)math.round(beam.From + beam.Dir * t);
                if (s.At(p.x, p.z, out HighlightShapes.Column column) && s.Takes(column, p.y)) open++;
            }

            return open >= OpenLength;
        }

        private static float3 At(float2 plan, float y){
            return new float3(plan.x, y, plan.y);
        }

        private static float2 Unit(float2 v){
            float length = math.sqrt(math.dot(v, v));
            return length > .05f ? v / length : new float2(1f, 0f);
        }

        /// <summary>The direction of <paramref name="sixteenths" /> of a turn, between two of the exact ones.</summary>
        private static float2 Turn(float sixteenths){
            int whole = (int)sixteenths;
            return Unit(math.lerp(HighlightShapes.Turn16(whole & 15), HighlightShapes.Turn16(whole + 1 & 15), sixteenths - whole));
        }

        private static float Distance2(in Beam beam, float3 p){
            float3 d = p - beam.From;
            d -= beam.Dir * math.clamp(math.dot(d, beam.Dir), 0f, beam.Length);
            return math.dot(d, d);
        }

        /// <summary>What the voxels of the room and of the rock round it are, by the record alone: for those in the next chunk.</summary>
        private struct Room{
            public HighlightShapes.Space Space;
            public Beam* Beams;
            public int Count;

            public readonly bool Open(int x, int y, int z){
                return Space.At(x, z, out HighlightShapes.Column column) && Space.Takes(column, y);
            }

            public readonly bool InBeam(int x, int y, int z){
                for (int i = 0; i < Count; i++)
                    if (Beams[i].Holds(x, y, z))
                        return true;
                return false;
            }

            /// <summary>Whether a cluster can sit on the voxel: the lining, or a beam in the open.</summary>
            public readonly bool Carries(int x, int y, int z){
                return Open(x, y, z) ? InBeam(x, y, z) : Space.InSkin(x, y, z);
            }
        }

        internal static void Run(ushort* vox, in WorldGenConfig cfg, in HighlightShapes.Space s, int2 origin, ref CaveWorkCounters counters){
            ushort lining = cfg.Caves.Decor.CrystalLining, crystal = cfg.Caves.Decor.Crystal;
            if (lining == 0 || crystal == 0) return;
            // The room's box with the rock beside it; the tube's far part has none of it.
            int reach = (int)math.ceil(s.Half + s.Rough) + 2;
            int2 middle = (int2)math.round(s.Middle), lo = math.max(0, middle - reach - origin), hi = math.min(N - 1, middle + reach - origin);
            if (math.any(lo > hi)) return;
            Beam* beams = stackalloc Beam[BeamsMax];
            Room room = new(){ Space = s, Beams = beams, Count = Beams(s, beams) };
            int low = math.max(CavePass.FloorY + 2, (int)s.Foot - 2), high = math.min(H - 2, (int)math.ceil(s.Foot + (1f + s.Band) * s.Height) + 2);
            Lining(vox, cfg, room, lining, crystal, origin, lo, hi, low, high, ref counters);
            for (int i = 0; i < room.Count; i++) Place(vox, room, beams[i], crystal, origin, lo, hi, low, high, ref counters);
            if (cfg.Caves.Clusters.IsCreated && cfg.Caves.Clusters[ClusterForms.Gypsum * ClusterForms.Count] != 0)
                Clusters(vox, cfg, room, lining, crystal, origin, lo, hi, low, high, ref counters);
        }

        /// <summary>The rock beside the room's own open voxels.</summary>
        private static void Lining(ushort* vox, in WorldGenConfig cfg, in Room room, ushort lining, ushort crystal, int2 origin, int2 lo, int2 hi, int low, int high,
            ref CaveWorkCounters counters){
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int wx = origin.x + x, wz = origin.y + z;
                ushort* column = vox + (x * N + z) * H;
                for (int y = low; y <= high; y++){
                    ushort old = column[y];
                    if (old == 0 || old == cfg.WaterVoxel || old == cfg.Caves.LavaVoxel) continue;
                    bool beside = column[y - 1] == 0 && room.Open(wx, y - 1, wz) || column[y + 1] == 0 && room.Open(wx, y + 1, wz) ||
                                  (x == 0 || column[y - N * H] == 0) && room.Open(wx - 1, y, wz) || (x == N - 1 || column[y + N * H] == 0) && room.Open(wx + 1, y, wz) ||
                                  (z == 0 || column[y - H] == 0) && room.Open(wx, y, wz - 1) || (z == N - 1 || column[y + H] == 0) && room.Open(wx, y, wz + 1);
                    // The tube's own rock farther out stays what it is.
                    if (!beside || !room.Space.InSkin(wx, y, wz)) continue;
                    bool glows = HighlightShapes.Noise(new float3(wx, y, wz), PatchCell, room.Space.Seed ^ 0xC2B2AE35u) > (column[y + 1] == 0 ? FloorMin : WallMin);
                    column[y] = glows ? crystal : lining;
                    counters.CrystalVoxels++;
                }
            }
        }

        /// <summary>One beam, in the room's air only.</summary>
        private static void Place(ushort* vox, in Room room, in Beam beam, ushort crystal, int2 origin, int2 lo, int2 hi, int low, int high, ref CaveWorkCounters counters){
            float3 end = beam.From + beam.Dir * beam.Length;
            int3 from = (int3)math.floor(math.min(beam.From, end) - beam.Radius), to = (int3)math.ceil(math.max(beam.From, end) + beam.Radius);
            lo = math.max(lo, from.xz - origin);
            hi = math.min(hi, to.xz - origin);
            low = math.max(low, from.y);
            high = math.min(high, to.y);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                ushort* column = vox + (x * N + z) * H;
                for (int y = low; y <= high; y++){
                    if (column[y] != 0 || !beam.Holds(origin.x + x, y, origin.y + z) || !room.Open(origin.x + x, y, origin.y + z)) continue;
                    column[y] = crystal;
                    counters.CrystalVoxels++;
                }
            }
        }

        /// <summary>The clusters, growing away from the lining or a beam.</summary>
        private static void Clusters(ushort* vox, in WorldGenConfig cfg, in Room room, ushort lining, ushort crystal, int2 origin, int2 lo, int2 hi, int low, int high,
            ref CaveWorkCounters counters){
            // The way in stays free to walk.
            float2 mouth = room.Space.Middle + room.Space.Dir * (room.Space.TubeFrom - 2f);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int wx = origin.x + x, wz = origin.y + z;
                float2 off = new float2(wx, wz) - mouth;
                if (math.dot(off, off) < 16f) continue;
                ushort* column = vox + (x * N + z) * H;
                for (int y = low; y <= high; y++){
                    if (column[y] != 0) continue;
                    uint roll = Hash.Hash32(wx, y, wz, room.Space.Seed, 23u);
                    if ((roll & 0xFFFF) >= 65536f * GroupShare || !room.Open(wx, y, wz)) continue;
                    int faces = 0;
                    if (z > 0 ? Is(column[y - H]) : room.Carries(wx, y, wz - 1)) faces |= 1;
                    if (x > 0 ? Is(column[y - N * H]) : room.Carries(wx - 1, y, wz)) faces |= 2;
                    if (z < N - 1 ? Is(column[y + H]) : room.Carries(wx, y, wz + 1)) faces |= 4;
                    if (x < N - 1 ? Is(column[y + N * H]) : room.Carries(wx + 1, y, wz)) faces |= 8;
                    if (Is(column[y - 1])) faces |= 16;
                    if (Is(column[y + 1])) faces |= 32;
                    if (faces == 0) continue;
                    float share = (faces & 16) != 0 ? FloorShare :
                        HighlightShapes.Noise(new float3(wx, y, wz), GroupCell, room.Space.Seed ^ 0x165667B1u) > GroupMin ? GroupShare : LooseShare;
                    if ((roll & 0xFFFF) >= 65536f * share) continue;
                    column[y] = cfg.Caves.Clusters[ClusterForms.Gypsum * ClusterForms.Count + ClusterForms.Pick(faces, roll >> 16)];
                    counters.CrystalClusters++;
                }
            }

            bool Is(ushort id){
                return id == lining || id == crystal;
            }
        }
    }
}
