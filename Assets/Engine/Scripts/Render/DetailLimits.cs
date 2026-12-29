using System;
using UnityEngine;

namespace Engine.Scripts.Render{
    /// <summary>What of the world is drawn more simply, or stands still, from some distance on.</summary>
    [Flags]
    public enum Detail{
        None = 0,

        /// <summary>Leaf blocks: still, closed and without inner faces (<see cref="FarLeaves.From" />).</summary>
        Leaves = 1,

        /// <summary>Plants stand still (<see cref="VoxelWind.PlantsFrom" />).</summary>
        Plants = 2,

        /// <summary>The waves and the drifting pattern on liquids go over into a plain surface.</summary>
        Water = 4,

        /// <summary>The light pattern under water goes over into its mean brightness.</summary>
        Caustics = 8,

        /// <summary>The chimneys do not smoke (<see cref="ChimneySmoke.From" />).</summary>
        Smoke = 16,
        All = Leaves | Plants | Water | Caustics | Smoke
    }

    /// <summary>
    ///     The distances from the camera, in blocks, from which on parts of the picture get simpler, in one place, to be tried
    ///     in the running game (console command detail). <see cref="Marked" /> colours what lies beyond them.
    /// </summary>
    public static class DetailLimits{
        /// <summary>As good as no limit.</summary>
        public const float None = 1e6f;

        private const float FadeShare = 0.25f;
        private static readonly int DetailId = Shader.PropertyToID("_VoxelDetail");
        private static readonly int DetailFadeId = Shader.PropertyToID("_VoxelDetailFade");

        private static float _water = None, _caustics = None;

        /// <summary>
        ///     Whether everything beyond its limit is coloured: leaves red, plants blue, liquids orange, caustics magenta. Leaves
        ///     that are not yet far but lose their wind are yellow; the other colours grow the same way.
        /// </summary>
        public static bool Marked{ get; set; }

        /// <summary>The limit of one part, in blocks.</summary>
        public static float Get(Detail part) => part switch{
            Detail.Leaves => FarLeaves.From,
            Detail.Plants => VoxelWind.PlantsFrom,
            Detail.Water => _water,
            Detail.Caustics => _caustics,
            Detail.Smoke => ChimneySmoke.From,
            _ => throw new ArgumentOutOfRangeException(nameof(part), part, "one part at a time")
        };

        /// <summary>Sets the limit of all the given parts.</summary>
        public static void Set(Detail parts, float blocks){
            if ((parts & Detail.Leaves) != 0) FarLeaves.From = blocks;
            if ((parts & Detail.Plants) != 0) VoxelWind.PlantsFrom = blocks;
            if ((parts & Detail.Water) != 0) _water = blocks;
            if ((parts & Detail.Caustics) != 0) _caustics = blocks;
            if ((parts & Detail.Smoke) != 0) ChimneySmoke.From = Mathf.Min(blocks, ChimneySmoke.Farthest);
        }

        /// <summary>Everything as shipped.</summary>
        public static void Reset(){
            FarLeaves.From = FarLeaves.DefaultFrom;
            FarLeaves.Closed = true;
            VoxelWind.PlantsFrom = VoxelWind.DefaultPlantsFrom;
            ChimneySmoke.From = ChimneySmoke.Farthest;
            _water = _caustics = None;
            Marked = false;
        }

        /// <summary>Sets the shader globals of this frame (VoxelShaderCommon.hlsl); those of leaves and plants have their own.</summary>
        internal static void Apply(){
            Shader.SetGlobalVector(DetailId, new Vector4(Marked ? 1f : 0f, _water, _caustics, 0f));
            Shader.SetGlobalVector(DetailFadeId, new Vector4(0f, 1f / (FadeShare * _water), 1f / (FadeShare * _caustics), 0f));
        }
    }
}
