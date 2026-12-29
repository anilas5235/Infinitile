using System;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>What of the world is drawn more simply, or stands still, from some distance on.</summary>
    [Flags]
    public enum Detail{
        None = 0,

        /// <summary>Leaf blocks: still, closed and without inner faces (<see cref="FarLeaves" />).</summary>
        Leaves = 1,

        /// <summary>Plants on land and under water stand still (<see cref="VoxelWind" />).</summary>
        Plants = 2,

        /// <summary>The waves and the drifting pattern on water and lava go over into a plain surface.</summary>
        Liquids = 4,

        /// <summary>The light pattern under water goes over into its mean brightness (<see cref="VoxelCaustics" />).</summary>
        Caustics = 8,

        /// <summary>The chimneys do not smoke (<see cref="ChimneySmoke" />).</summary>
        Smoke = 16,
        All = Leaves | Plants | Liquids | Caustics | Smoke
    }

    /// <summary>
    ///     The one place for the distances from the camera, in blocks, from which on parts of the picture stand still or get
    ///     simpler. Multiples of <see cref="Step" />, the side of a partition, so what is decided for whole partitions and what
    ///     fades corner by corner or pixel by pixel fit together. Every change ends at its limit: nothing jumps there. The
    ///     shaders read them from VoxelDetail.hlsl; the console command detail changes them while the game runs.
    /// </summary>
    public static class DetailLimits{
        /// <summary>Limits are multiples of this, in blocks.</summary>
        public const int Step = 32;

        /// <summary>As good as no limit.</summary>
        public const float None = 1e6f;

        /// <summary>The keyword that compiles the colours of <see cref="Marked" /> into the voxel shaders.</summary>
        public const string MarkKeyword = "VOXEL_DETAIL_MARK";

        /// <summary>The share of a limit over which its part changes before it.</summary>
        internal const float LeavesFade = 0.25f, PlantsFade = 0.4f, LiquidsFade = 0.5f, CausticsFade = 0.25f;

        private static bool _marked;

        static DetailLimits(){
            Marked = false; // the keyword outlives a reload of the scripts
            Reset();
        }

        public static float Leaves{ get; private set; }
        public static float Plants{ get; private set; }
        public static float Liquids{ get; private set; }
        public static float Caustics{ get; private set; }
        public static float Smoke{ get; private set; }

        /// <summary>
        ///     Whether everything beyond its limit is coloured: leaves red, plants blue, liquids orange, caustics magenta. Leaves
        ///     that are not yet far but lose their wind are yellow. Off, the shaders in use have nothing of it.
        /// </summary>
        public static bool Marked{
            get => _marked;
            set{
                _marked = value;
                if (value) Shader.EnableKeyword(MarkKeyword);
                else Shader.DisableKeyword(MarkKeyword);
            }
        }

        /// <summary>The shipped limit of one part.</summary>
        public static float Shipped(Detail part) => part switch{
            Detail.Leaves => 64f,
            Detail.Plants => 128f,
            Detail.Liquids => 64f,
            Detail.Caustics => 128f,
            Detail.Smoke => 192f,
            _ => throw new ArgumentOutOfRangeException(nameof(part), part, "one part at a time")
        };

        /// <summary>The limit of one part.</summary>
        public static float Get(Detail part) => part switch{
            Detail.Leaves => Leaves,
            Detail.Plants => Plants,
            Detail.Liquids => Liquids,
            Detail.Caustics => Caustics,
            Detail.Smoke => Smoke,
            _ => throw new ArgumentOutOfRangeException(nameof(part), part, "one part at a time")
        };

        /// <summary>Sets the limit of all the given parts.</summary>
        public static void Set(Detail parts, float blocks){
            blocks = math.max(blocks, 1f);
            if ((parts & Detail.Leaves) != 0) Leaves = blocks;
            if ((parts & Detail.Plants) != 0) Plants = blocks;
            if ((parts & Detail.Liquids) != 0) Liquids = blocks;
            if ((parts & Detail.Caustics) != 0) Caustics = blocks;
            if ((parts & Detail.Smoke) != 0) Smoke = blocks;
        }

        /// <summary>The shipped limits.</summary>
        public static void Reset(){
            Leaves = Shipped(Detail.Leaves);
            Plants = Shipped(Detail.Plants);
            Liquids = Shipped(Detail.Liquids);
            Caustics = Shipped(Detail.Caustics);
            Smoke = Shipped(Detail.Smoke);
        }

        /// <summary>Sets the shader globals of this frame (VoxelDetail.hlsl).</summary>
        public static void Apply(){
            float4 limits = new(Leaves, Plants, Liquids, Caustics);
            Shader.SetGlobalVector(VoxelDetailNameID, limits);
            Shader.SetGlobalVector(VoxelDetailFadeNameID, 1f / (new float4(LeavesFade, PlantsFade, LiquidsFade, CausticsFade) * limits));
        }
    }
}
