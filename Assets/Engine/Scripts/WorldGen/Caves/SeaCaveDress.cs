using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>The voxels of <see cref="SeaCaveDress" /> as the job reads them, the plants in their form under water; 0: that part is off.</summary>
    public struct SeaCaveDressConfig{
        public ushort Gravel, Sand, Sponge, TubeSponge;

        /// <summary>One voxel per colour: the coral rock, the corals on it, and those on a wall whose rock lies at −z, −x, +z and +x.</summary>
        public VoxelIds4 Blocks, Branches, Fans, WallBack, WallLeft, WallFront, WallRight;

        public VoxelIds4 Grass, Pickles;
        public int Colours, Grasses, PickleSizes;

        public static SeaCaveDressConfig Create(SeaCaveDressSettings s, Func<VoxelAsset, ushort> voxelId, Func<ushort, byte, ushort> variantOf, Func<ushort, ushort> inLiquidOf){
            SeaCaveDressConfig d = default;
            if (s == null || voxelId == null) return d;

            ushort Id(VoxelAsset v){
                return v ? voxelId(v) : (ushort)0;
            }

            ushort Plant(VoxelAsset v, byte orientation){
                // The form under water first: a turned id need not know its own.
                ushort id = Id(v);
                if (id != 0 && inLiquidOf != null) id = inLiquidOf(id);
                return id != 0 && variantOf != null ? variantOf(id, orientation) : id;
            }

            VoxelIds4 Four(List<VoxelAsset> list, Func<VoxelAsset, ushort> of){
                ushort At(int i){
                    return list != null && i < list.Count ? of(list[i]) : (ushort)0;
                }

                return new VoxelIds4{ X = At(0), Y = At(1), Z = At(2), W = At(3) };
            }

            d.Gravel = Id(s.Gravel);
            d.Sand = Id(s.Sand);
            d.Sponge = Id(s.Sponge);
            d.TubeSponge = Plant(s.TubeSponge, 0);
            d.Blocks = Four(s.CoralBlocks, Id);
            d.Branches = Four(s.CoralBranches, v => Plant(v, 0));
            d.Fans = Four(s.CoralFans, v => Plant(v, 0));
            // The front points out of the rock.
            d.WallBack = Four(s.CoralWallFans, v => Plant(v, VoxelOrientation.FrontPosZ));
            d.WallLeft = Four(s.CoralWallFans, v => Plant(v, VoxelOrientation.FrontPosX));
            d.WallFront = Four(s.CoralWallFans, v => Plant(v, VoxelOrientation.FrontNegZ));
            d.WallRight = Four(s.CoralWallFans, v => Plant(v, VoxelOrientation.FrontNegX));
            d.Grass = Four(s.Seagrass, v => Plant(v, 0));
            d.Pickles = Four(s.Pickles, v => Plant(v, 0));
            d.Colours = math.min(4, s.CoralBlocks?.Count ?? 0);
            d.Grasses = math.min(4, s.Seagrass?.Count ?? 0);
            d.PickleSizes = math.min(4, s.Pickles?.Count ?? 0);
            return d;
        }
    }

    /// <summary>
    ///     The ground and the life of the shaped sea caves (§10.19): the gravel and sand of a surf cave's beach; corals and
    ///     sponges on the rim and the upper ledges of a blue hole, fewer with the depth, and a bare sandy hall with single sea pickles; a
    ///     sand mound with seagrass and corals in the light under a grotto's opening, and rock and sand with single sea pickles in the
    ///     dark. Every choice follows from the cave's record and the world position. A plant takes only a water voxel over ground of the same
    ///     column, or beside rock of the same chunk, so no neighbour is asked.
    /// </summary>
    internal static unsafe class SeaCaveDress{
        private const int N = DensityLayout.ChunkSize, H = DensityLayout.Height;

        /// <summary>How deep under the sea's floor a blue hole's corals grow, and how far round its opening.</summary>
        private const float LifeDepth = 24f, LifeRound = 5f;

        /// <summary>How far round a grotto's opening its garden reaches.</summary>
        private const float Garden = 6f;

        /// <summary>How high over the sea a surf cave's walls are rock at least; it ends in tongues up to 8 higher.</summary>
        private const int BareTo = 4;

        /// <summary>The chance of sea pickles per voxel of a hall's floor.</summary>
        private const float PickleChance = .012f;

        /// <summary>Rows of the open voxels kept per column: the highest hole.</summary>
        private const int Rows = 128, RowWords = Rows / 64, Side = N + 2;

        private const uint BeachEdge = 41u, BeachSand = 42u, BareEdge = 43u, HallSand = 44u, GardenEdge = 45u, PlantRoll = 46u, KindRoll = 47u, WallRoll = 48u, PickleRoll = 49u;

        private struct Work{
            public ushort* Voxels;
            public SeaCaveDressConfig D;
            public SeaCaveShapes.Space S;
            public int2 Origin;
            public ushort Water;
            public long Ground, Plants;

            /// <summary>The cave's open voxels per column of the chunk and one round it, from <see cref="Low" /> up.</summary>
            public ulong* Open;

            public int Low;

            public readonly bool IsOpen(int x, int y, int z){
                int r = y - Low;
                return r >= 0 && r < Rows && (Open[((x + 1) * Side + z + 1) * RowWords + (r >> 6)] >> (r & 63) & 1ul) != 0;
            }

            public readonly float Value(int x, int z, float cell, uint salt){
                return VolcanoDress.Value((Origin.x + x) / cell, (Origin.y + z) / cell, S.Seed, salt);
            }

            public readonly float Roll(int x, int y, int z, uint salt){
                return Hash.Hash01((Origin.x + x) * 31 + y, Origin.y + z, S.Seed, salt);
            }

            public readonly float Noise(int x, int y, int z, float cell, uint salt){
                return HighlightShapes.Noise(new float3(Origin.x + x, y, Origin.y + z), cell, S.Seed ^ salt * 0x9E3779B9u);
            }

            /// <summary>The colour of the corals round a voxel: broad patches of one.</summary>
            public readonly int Colour(int x, int y, int z){
                return math.min(D.Colours - 1, (int)(math.saturate(2.2f * Noise(x, y, z, 8f, 50u) - .6f) * D.Colours));
            }

            public bool Lay(int x, int y, int z, ushort id, in WorldGenConfig worldGen){
                ushort* v = Voxels + (x * N + z) * H + y;
                if (id == 0 || y <= CavePass.FloorY || *v != D.Gravel && !TreeRoots.Takes(*v, worldGen)) return false;
                *v = id;
                Ground++;
                return true;
            }

            public bool Plant(int x, int y, int z, ushort id){
                ushort* v = Voxels + (x * N + z) * H + y;
                // Never at the surface: nothing of it may stand out of the sea or under its ice.
                if (id == 0 || *v != Water || v[1] != Water) return false;
                *v = id;
                Plants++;
                return true;
            }
        }

        internal static void Run(NativeArray<ushort> voxels, in WorldGenConfig worldGen, int2 origin, ref DensityChunkBuffers b, ref CaveWorkCounters counters){
            CaveDecorConfig decor = worldGen.Caves.Decor;
            if (b.SeaRoomCount == 0 || !decor.Enabled || !worldGen.Caves.Dressing) return;
            Work w = new(){ Voxels = (ushort*)voxels.GetUnsafePtr(), D = decor.SeaCaves, Origin = origin, Water = worldGen.WaterVoxel };
            for (int i = 0; i < b.SeaRoomCount; i++){
                w.S = b.SeaRooms[i];
                if (!w.S.Room) continue;
                SeaCavePass.Box(w.S, origin, 0, out int2 lo, out int2 hi);
                if (math.any(lo > hi)) continue;
                if (w.S.Kind == SeaCaveKind.Surf) Beach(ref w, worldGen, lo, hi, ref b);
                else Drowned(ref w, worldGen, lo, hi, ref b);
            }

            counters.SeaCaveGround += w.Ground;
            counters.SeaCavePlants += w.Plants;
        }

        /// <summary>Sand with patches of gravel under the water and up the shore, ending in tongues; behind it and on the fallen boulders the rock stays.</summary>
        private static void Beach(ref Work w, in WorldGenConfig worldGen, int2 lo, int2 hi, ref DensityChunkBuffers b){
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                if (!w.S.At(w.Origin.x + x, w.Origin.y + z, out SeaCaveShapes.Column c) || !c.Room || SeaCavePass.Taken(b, w.Origin.x + x, w.Origin.y + z)) continue;
                Bare(ref w, worldGen, c, x, z, b.Heightmap[x * N + z]);
                // Fallen rock and the feet of the walls stay bare.
                if (c.Fallen > 0f || c.Floor > w.S.BedAt(c.Along) + 1.7f) continue;
                if (c.Along / w.S.Deep + .3f * (w.Value(x, z, 4f, BeachEdge) - .5f) > .84f) continue;
                // Not the ledges that the walls have higher up.
                int y = c.Low;
                ushort over = w.Voxels[(x * N + z) * H + y];
                if (!w.S.TakesRoom(c, y) || over != 0 && over != w.Water) continue;
                w.Lay(x, y - 1, z, w.Value(x, z, 5.5f, BeachSand) > .3f ? w.D.Sand : w.D.Gravel, worldGen);
            }
        }

        /// <summary>
        ///     Soil and sand that a surf cave cuts through turn into the rock under them, in its ceiling and in its walls, up to
        ///     about <see cref="BareTo" /> over the sea; what lies open to the sky keeps its cover.
        /// </summary>
        private static void Bare(ref Work w, in WorldGenConfig worldGen, in SeaCaveShapes.Column c, int x, int z, int top){
            ushort* v = w.Voxels + (x * N + z) * H;
            int4 dx = new(-1, 1, 0, 0), dz = new(0, 0, -1, 1);
            SeaCaveShapes.Column* round = stackalloc SeaCaveShapes.Column[4];
            bool asked = false;
            ushort rock = 0;
            int end = math.min(top, w.S.Sea + BareTo + (int)(8f * w.Value(x, z, 2.5f, BareEdge)));
            for (int y = math.max(CavePass.FloorY + 1, (int)w.S.Bed - 1); y < end; y++){
                if (worldGen.PlantGroundOf(v[y]) is not ((byte)VoxelPlantGround.Soil or (byte)VoxelPlantGround.Sand)){
                    if (v[y] != 0 && v[y] != w.Water && TreeRoots.Takes(v[y], worldGen)) rock = v[y];
                    continue;
                }

                if (w.S.Opens(c, y, top)) continue;
                bool open = w.S.Opens(c, y - 1, top);
                for (int i = 0; i < 4 && !open; i++){
                    if (!asked)
                        for (int k = 0; k < 4; k++)
                            w.S.At(w.Origin.x + x + dx[k], w.Origin.y + z + dz[k], out round[k]);
                    asked = true;
                    open = w.S.TakesRoom(round[i], y);
                }

                if (!open) continue;
                v[y] = rock != 0 ? rock : worldGen.DensityStoneVoxel;
                w.Ground++;
            }
        }

        private static void Drowned(ref Work w, in WorldGenConfig worldGen, int2 lo, int2 hi, ref DensityChunkBuffers b){
            ulong* open = stackalloc ulong[Side * Side * RowWords];
            UnsafeUtility.MemClear(open, Side * Side * RowWords * sizeof(ulong));
            w.Open = open;
            w.Low = (int)w.S.Foot - 2;
            SeaCavePass.Box(w.S, w.Origin, 1, out int2 low, out int2 high);
            for (int x = low.x; x <= high.x; x++)
            for (int z = low.y; z <= high.y; z++){
                if (!w.S.At(w.Origin.x + x, w.Origin.y + z, out SeaCaveShapes.Column c) || !c.Room) continue;
                ulong* bits = open + ((x + 1) * Side + z + 1) * RowWords;
                for (int y = c.Low; y <= math.min(c.High, w.Low + Rows - 1); y++)
                    if (w.S.TakesRoom(c, y))
                        bits[(y - w.Low) >> 6] |= 1ul << ((y - w.Low) & 63);
            }

            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int top = b.Heightmap[x * N + z];
                if (!w.S.Under(top) || !w.S.At(w.Origin.x + x, w.Origin.y + z, out SeaCaveShapes.Column c) || SeaCavePass.Taken(b, w.Origin.x + x, w.Origin.y + z)) continue;
                if (w.S.Kind == SeaCaveKind.BlueHole) Hole(ref w, worldGen, c, x, z, top);
                else Grotto(ref w, worldGen, c, x, z, top);
            }

            // The corals on the walls, once every wall has its rock.
            if (w.S.Kind == SeaCaveKind.BlueHole)
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.y; z <= hi.y; z++)
                    Walls(ref w, x, z);
        }

        private static void Hole(ref Work w, in WorldGenConfig worldGen, in SeaCaveShapes.Column c, int x, int z, int top){
            ushort* v = w.Voxels + (x * N + z) * H;
            float round = math.saturate(1f - (c.Shaft - w.S.Rim) / LifeRound);
            for (int y = math.max(w.Low, CavePass.FloorY + 1); y <= top; y++){
                if (w.IsOpen(x, y, z)) continue;
                // The sea's own floor round the opening counts as a ledge.
                bool up = w.IsOpen(x, y + 1, z) || y == top && v[y + 1] == w.Water;
                float depth = w.S.Floor - y, life = math.saturate(1f - depth / LifeDepth) * (y == top ? round : 1f);
                if (life <= 0f){
                    if (up) Hall(ref w, worldGen, c, x, y, z, .28f);
                    continue;
                }

                if (!up && !w.IsOpen(x - 1, y, z) && !w.IsOpen(x + 1, y, z) && !w.IsOpen(x, y, z - 1) && !w.IsOpen(x, y, z + 1)) continue;
                float n = w.Noise(x, y, z, 5f, 51u);
                bool coral = n < .2f + .34f * life;
                int colour = w.Colour(x, y, z);
                if (coral) w.Lay(x, y, z, w.D.Blocks[colour], worldGen);
                else if (w.Noise(x, y, z, 3f, 52u) > .84f) w.Lay(x, y, z, w.D.Sponge, worldGen);
                if (!up || w.Roll(x, y, z, PlantRoll) > (coral ? .55f : .2f) * life) continue;
                float kind = w.Roll(x, y, z, KindRoll);
                w.Plant(x, y + 1, z, kind < .45f ? w.D.Branches[colour] : kind < .85f ? w.D.Fans[colour] : w.D.TubeSponge);
            }
        }

        /// <summary>The floor of a hall in the dark: sand, with bare rock toward the walls, and here and there a sea pickle.</summary>
        private static void Hall(ref Work w, in WorldGenConfig worldGen, in SeaCaveShapes.Column c, int x, int y, int z, float bare){
            float wall = math.saturate((math.sqrt(c.Q2) - .55f) / .45f);
            if (w.Value(x, z, 6f, HallSand) + .5f * (w.Value(x, z, 2f, HallSand) - .5f) > bare + .5f * wall)
                for (int k = 0; k < 2; k++)
                    if (!w.Lay(x, y - k, z, w.D.Sand, worldGen))
                        break;
            float roll = w.Roll(x, y, z, PickleRoll);
            if (roll < PickleChance && w.D.PickleSizes > 0) w.Plant(x, y + 1, z, w.D.Pickles[roll < .3f * PickleChance ? math.min(1, w.D.PickleSizes - 1) : 0]);
        }

        private static void Grotto(ref Work w, in WorldGenConfig worldGen, in SeaCaveShapes.Column c, int x, int z, int top){
            float light = 1f - (c.Shaft - w.S.Rim + 1f) / Garden + .5f * (w.Value(x, z, 4f, GardenEdge) - .5f);
            for (int y = math.max(w.Low, CavePass.FloorY + 1); y <= math.min(top, (int)w.S.Foot + 12); y++){
                if (w.IsOpen(x, y, z) || !w.IsOpen(x, y + 1, z)) continue;
                if (light <= 0f){
                    Hall(ref w, worldGen, c, x, y, z, .42f);
                    continue;
                }

                light = math.min(1f, light);
                bool coral = light > .25f && w.Noise(x, (int)w.S.Foot, z, 5f, 53u) > .5f;
                int colour = w.Colour(x, y, z);
                for (int k = 0; k < 3; k++)
                    if (!w.Lay(x, y - k, z, coral && k == 0 ? w.D.Blocks[colour] : w.D.Sand, worldGen))
                        break;
                float roll = w.Roll(x, y, z, PlantRoll), kind = w.Roll(x, y, z, KindRoll);
                if (coral){
                    if (roll < .7f) w.Plant(x, y + 1, z, kind < .5f ? w.D.Branches[colour] : w.D.Fans[colour]);
                }
                else if (roll < .5f * light && w.D.Grasses > 0) w.Plant(x, y + 1, z, w.D.Grass[math.min(w.D.Grasses - 1, (int)(kind * w.D.Grasses))]);
            }
        }

        private static void Walls(ref Work w, int x, int z){
            for (int y = math.max(w.Low, (int)(w.S.Floor - LifeDepth)); y <= w.S.Floor; y++){
                if (!w.IsOpen(x, y, z)) continue;
                float life = 1f - (w.S.Floor - y) / LifeDepth, roll = w.Roll(x, y, z, WallRoll);
                if (roll >= .16f * life) continue;
                int colour = w.Colour(x, y, z);
                if (Carries(w, x, y, z - 1)) w.Plant(x, y, z, w.D.WallBack[colour]);
                else if (Carries(w, x - 1, y, z)) w.Plant(x, y, z, w.D.WallLeft[colour]);
                else if (Carries(w, x, y, z + 1)) w.Plant(x, y, z, w.D.WallFront[colour]);
                else if (Carries(w, x + 1, y, z)) w.Plant(x, y, z, w.D.WallRight[colour]);
            }
        }

        /// <summary>Whether a voxel of the chunk is coral rock.</summary>
        private static bool Carries(in Work w, int x, int y, int z){
            if (x < 0 || x >= N || z < 0 || z >= N) return false;
            ushort id = w.Voxels[(x * N + z) * H + y];
            for (int i = 0; i < w.D.Colours; i++)
                if (id == w.D.Blocks[i])
                    return true;
            return false;
        }
    }
}
