using System;
using Engine.Scripts.Utils;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     The wind that sways plants and leaves, and the slow swell under water. Drawing only: the cut-out voxel shader moves
    ///     the corners of a plant and of leaf blocks sideways in its vertex stage (VoxelWind.hlsl); collision and
    ///     picking stay at the resting shape, the outline of a targeted leaf block goes with it. One rule for every plant: how far its free end goes follows
    ///     from its height alone, a plant asset only says that it sways (<see cref="VoxelConfig.Data.Voxel.VoxelPlant.sway" />).
    ///     Leaves are every cut-out block (<see cref="VoxelConfig.Data.Voxel.Voxel.alphaCutout" />); a corner of theirs that
    ///     touches anything but air and leaves stands still, so no slit opens towards wood, ground, water or snow.
    /// </summary>
    public static class VoxelWind{
        /// <summary>How far the tip of a plant one block high goes in air, in blocks.</summary>
        public const float AirWay = 0.25f;

        /// <summary>How fast that gets less per further block of height in air: way / (1 + fall · (height − 1)).</summary>
        public const float AirFall = 0.15f;

        /// <summary><see cref="AirWay" /> for a plant that lives under water.</summary>
        public const float WaterWay = 0.2f;

        /// <summary><see cref="AirFall" /> for a plant that lives under water.</summary>
        public const float WaterFall = 0.07f;

        /// <summary>The most the free end of a hanging plant goes, in blocks.</summary>
        public const float HangingWay = 0.14f;

        /// <summary>The shipped <see cref="PlantsFrom" />: four chunks. Tall grass shows its movement the furthest (DEC-1216).</summary>
        public const float DefaultPlantsFrom = 128f;

        /// <summary>The share of <see cref="PlantsFrom" /> over which the movement fades out before it.</summary>
        private const float FadeShare = 0.4f;

        /// <summary>Blocks from the camera from which on plants stand still. Leaves: <see cref="FarLeaves" />.</summary>
        public static float PlantsFrom{ get; set; } = DefaultPlantsFrom;

        /// <summary>
        ///     Seconds of one round of the waves in air: the gust, its strength over the land, the swing along the wind and
        ///     the one across. They do not fit into each other, so a plant never repeats itself noticeably.
        /// </summary>
        private static readonly double4 AirPeriods = new(6, 13, 3.1, 4.3);

        /// <summary>Seconds of one round of the two waves under water.</summary>
        private static readonly double2 WaterPeriods = new(10, 19);

        /// <summary>
        ///     Whether plants and leaves sway, the player's choice in the settings menu. Off: they are drawn at their resting shape
        ///     and the shader skips the waves.
        /// </summary>
        public static bool On{ get; set; } = true;

        /// <summary>
        ///     Sets the shader globals for this frame. <paramref name="time" /> is the game's clock in seconds: while the
        ///     game stands still, the plants do.
        /// </summary>
        public static void Apply(double time){
            float from = math.max(PlantsFrom, 1f);
            Shader.SetGlobalVector(VoxelWindNameID, new Vector4(On ? 1f : 0f, HangingWay, from, 1f / (FadeShare * from)));
            Shader.SetGlobalVector(VoxelWindRuleNameID, new Vector4(AirWay, AirFall, WaterWay, WaterFall));
            Shader.SetGlobalVector(VoxelWindPhaseNameID, AirPhases(time));
            Shader.SetGlobalVector(VoxelWindWaterPhaseNameID, WaterPhases(time));
        }

        /// <summary>
        ///     Phases of the waves in air at a time, 0 to 2π. Taken from the whole time in double precision, so hours of play
        ///     cost no smoothness.
        /// </summary>
        internal static float4 AirPhases(double time){
            return (float4)(math.frac(time / AirPeriods) * (2.0 * Math.PI));
        }

        /// <summary>Phases of the two waves under water, as <see cref="AirPhases" />.</summary>
        internal static float4 WaterPhases(double time){
            return new float4((float2)(math.frac(time / WaterPeriods) * (2.0 * Math.PI)), 0f, 0f);
        }

        /// <summary>
        ///     How far a place of a plant goes at a wave of 1, in blocks (wind_reach in VoxelWind.hlsl), from its distance to
        ///     the hold and to the free end in blocks. The free end goes less the higher the plant is, down to 8 blocks; the
        ///     rest follows a bent stem. Both distances stop at <see cref="WindPiecesMax" />, the most a point carries, and they
        ///     stop alike on both sides of a joint, so two neighbouring pieces always work out the same place.
        /// </summary>
        public static float Reach(PlantWindKind kind, float toHold, float toEnd){
            float hold = math.min(toHold, WindPiecesMax);
            float height = math.max(hold + math.clamp(toEnd, 0f, WindPiecesMax), 1f);
            float s = math.saturate(hold / height);
            float2 rule = kind == PlantWindKind.InWater ? new float2(WaterWay, WaterFall) : new float2(AirWay, AirFall);
            float way = rule.x / (1f + rule.y * (math.min(height, 8f) - 1f));
            if (kind == PlantWindKind.Hanging) way = math.min(way, HangingWay);
            return way * (kind == PlantWindKind.Standing ? s * math.sqrt(s) : math.sqrt(s));
        }
    }

    /// <summary>How a plant moves (WIND_* in VoxelGpuConstants.hlsl).</summary>
    public enum PlantWindKind{
        /// <summary>It does not.</summary>
        None = 0,

        /// <summary>On the ground, in the wind; also where its foot stands in water.</summary>
        Standing = WindStanding,

        /// <summary>On the ground under water, in the swell.</summary>
        InWater = WindInWater,

        /// <summary>From the ceiling, in the wind.</summary>
        Hanging = WindHanging
    }
}
