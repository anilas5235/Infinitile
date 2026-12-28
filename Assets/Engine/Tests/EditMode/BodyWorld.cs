using System;
using System.Collections.Generic;
using Engine.Scripts.Utils;
using Engine.Scripts.World.Collision;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     A small hand-made world for the body tests: air above a floor of whole blocks whose top is at
    ///     <see cref="Floor" />, single voxels on top, and optionally an edge where the loaded voxels end.
    /// </summary>
    internal sealed class BodyWorld : IDisposable{
        /// <summary>Top of the ground.</summary>
        public const int Floor = 64;

        public const ushort Air = 0, Stone = 1, Slab = 2, UpperSlab = 3, Stair = 4, Layer = 5, HighLayer = 6, Post = 7, Cluster = 8,
            HungCluster = 9, Carpet = 10, Flower = 11, Kinds = 12;

        /// <summary>The kinds with a liquid in them, after the dry ones that <see cref="Kinds" /> counts.</summary>
        public const ushort Water = 12, WetFlower = 13, WetSlab = 14, Lava = 15;

        /// <summary>The boxes of each kind by hand; the stair rises towards +x.</summary>
        public static readonly CollisionBox[][] Boxes = {
            null,
            new[]{ CollisionBox.Full },
            new[]{ Of(0, 0, 0, 16, 8, 16) },
            new[]{ Of(0, 8, 0, 16, 16, 16) },
            new[]{ Of(0, 0, 0, 16, 8, 16), Of(8, 8, 0, 16, 16, 16) },
            new[]{ Of(0, 0, 0, 16, 2, 16) },
            new[]{ Of(0, 0, 0, 16, 10, 16) },
            new[]{ Of(4, 0, 4, 12, 16, 12) },
            new[]{ Of(3, 0, 3, 13, 8, 13) },
            new[]{ Of(3, 8, 3, 13, 16, 13) },
            new[]{ Of(0, 0, 0, 16, 1, 16) },
            Array.Empty<CollisionBox>(),
            null,
            null,
            new[]{ Of(0, 0, 0, 16, 8, 16) },
            null
        };

        /// <summary>How fast a body moves in the liquid of each kind.</summary>
        private static readonly float[] Liquids = { 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 1f, 1f, 1f, 0.5f };

        public static readonly BodyBox Player = new(0.3f, 1.8f, 0.55f), Sneaker = new(0.3f, 1.5f, 0.55f);

        /// <summary>The player's sizes and speeds in a liquid.</summary>
        public static readonly BodySizes Sizes = new(){ HalfWidth = 0.3f, StepHeight = 0.55f, Standing = 1.8f, Sneaking = 1.5f, Lying = 0.6f };

        public static readonly SwimSpeeds Swimming = new(){ Upright = 3f, Lying = 5.5f, Vertical = 3f, Sinking = 0.5f };

        public CollisionShapes Shapes = new(Boxes, Allocator.Persistent, Liquids);
        public Source World = new(){ Cells = new Dictionary<int3, ushort>(), LoadedTo = int.MaxValue };

        private static CollisionBox Of(int x0, int y0, int z0, int x1, int y1, int z1){
            return new CollisionBox(new float3(x0, y0, z0) / 16f, new float3(x1, y1, z1) / 16f);
        }

        public ushort this[int x, int y, int z]{
            set => World.Cells[new int3(x, y, z)] = value;
        }

        /// <summary>Fills a box of cells, the upper corner included.</summary>
        public void Fill(int3 from, int3 to, ushort id){
            for (int x = from.x; x <= to.x; x++)
            for (int y = from.y; y <= to.y; y++)
            for (int z = from.z; z <= to.z; z++)
                World.Cells[new int3(x, y, z)] = id;
        }

        public BodyMoveResult Move(float3 feet, float3 way, bool grounded = true, bool follow = true){
            return VoxelBoxMover.Move(ref World, Shapes, feet, way, Player, grounded, follow);
        }

        /// <summary>How deep a body is in the voxels around it: the smallest overlap over the axes of the deepest box.</summary>
        public float Depth(float3 feet, in BodyBox body){
            float3 min = feet - new float3(body.HalfWidth, 0f, body.HalfWidth), max = feet + new float3(body.HalfWidth, body.Height, body.HalfWidth);
            float depth = 0f;
            int3 from = (int3)math.floor(min), to = (int3)math.floor(max);
            for (int x = from.x; x <= to.x; x++)
            for (int y = from.y; y <= to.y; y++)
            for (int z = from.z; z <= to.z; z++){
                int3 cell = new(x, y, z);
                foreach (CollisionBox box in BoxesAt(cell)){
                    float3 overlap = math.min(max, cell + box.Max) - math.max(min, cell + box.Min);
                    depth = math.max(depth, math.cmin(overlap));
                }
            }

            return depth;
        }

        private IReadOnlyList<CollisionBox> BoxesAt(int3 cell){
            if (cell.y >= VoxelConstants.ChunkHeight) return Array.Empty<CollisionBox>();
            if (cell.y < 0 || !World.TryGetVoxel(cell, out ushort id)) return Boxes[Stone];
            return Boxes[id] ?? Array.Empty<CollisionBox>();
        }

        public void Dispose(){
            Shapes.Dispose();
        }

        /// <summary>The cells; x from <see cref="LoadedTo" /> on is not loaded.</summary>
        public struct Source : IVoxelSource{
            public Dictionary<int3, ushort> Cells;
            public int LoadedTo;

            public bool TryGetVoxel(int3 position, out ushort id){
                id = Air;
                if (position.x >= LoadedTo) return false;
                if (!Cells.TryGetValue(position, out id)) id = position.y < Floor ? Stone : Air;
                return true;
            }
        }
    }
}
