using System;
using System.Collections.Generic;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Mathematics;

namespace Engine.Scripts.World{
    /// <summary>
    ///     The pick shapes of every voxel id (<see cref="VoxelTarget" />): one box, or one box per model element when the
    ///     elements make a real shape (<see cref="KeepsElementBoxes" />), and how far any shape reaches out of its own
    ///     cell, so <see cref="VoxelRaycast" /> knows which neighbours to test (a tall plant's upper half, a shifted plant).
    /// </summary>
    public sealed class VoxelTargetShapes{
        /// <summary>The most boxes one pick shape keeps; a model with more elements is picked as one box.</summary>
        public const int MaxBoxes = 8;

        /// <summary>An element box thinner than one texel on any axis is a plane: such a shape is picked as one box.</summary>
        public const float MinThickness = 1f / 16f - 1e-4f;

        /// <summary>
        ///     The element boxes must fill at least this share of the box around them: a stair (three quarters) keeps its
        ///     parts, a bunch of small sea pickles or sponge tubes is picked as one box, easy to hit.
        /// </summary>
        public const float MinFill = 0.5f;

        // Two boxes that share more than this on every axis overlap in volume
        private const float OverlapTolerance = 1e-4f;

        /// <summary>No ids: nothing is targeted.</summary>
        public static readonly VoxelTargetShapes Empty = new(Array.Empty<VoxelTarget>(), Array.Empty<float3>());

        private readonly float3[] _boxes;
        private readonly VoxelTarget[] _targets;

        /// <param name="targets">The target of every voxel id, by id.</param>
        /// <param name="boxes">
        ///     The element boxes of all targets with <see cref="VoxelTarget.BoxCount" /> above 0: min and max per box,
        ///     in blocks from the voxel's corner, at <see cref="VoxelTarget.BoxStart" />.
        /// </param>
        public VoxelTargetShapes(VoxelTarget[] targets, float3[] boxes){
            _targets = targets ?? Array.Empty<VoxelTarget>();
            _boxes = boxes ?? Array.Empty<float3>();

            float3 lo = new(float.MaxValue), hi = new(float.MinValue);
            for (int i = 0; i < _targets.Length; i++){
                VoxelTarget t = _targets[i];
                if (!t.Targetable) continue;
                float3 shiftLo = ShiftMin(t.Offset), shiftHi = ShiftMax(t.Offset);
                for (int b = 0; b < BoxCount((ushort)i); b++){
                    GetBox((ushort)i, b, out float3 min, out float3 max);
                    lo = math.min(lo, min + shiftLo);
                    hi = math.max(hi, max + shiftHi);
                }
            }

            ReachMin = math.any(lo > hi) ? float3.zero : math.min(lo, 0f);
            ReachMax = math.any(lo > hi) ? new float3(1f) : math.max(hi, 1f);
        }

        /// <summary>
        ///     The lowest corner any pick shape reaches, random offsets included, in blocks from its voxel's corner (at
        ///     most 0 on each axis).
        /// </summary>
        public float3 ReachMin{ get; }

        /// <summary>The highest corner any pick shape reaches, offsets included (at least 1 on each axis).</summary>
        public float3 ReachMax{ get; }

        /// <summary>Number of ids.</summary>
        public int Count => _targets.Length;

        /// <summary>The target of <paramref name="id" />; not targetable for an unknown id.</summary>
        public VoxelTarget TargetOf(ushort id){
            return id < _targets.Length ? _targets[id] : default;
        }

        /// <summary>How many boxes make the pick shape of <paramref name="id" />: 0 when it is not targeted.</summary>
        public int BoxCount(ushort id){
            VoxelTarget t = TargetOf(id);
            if (!t.Targetable) return 0;
            return t.BoxCount == 0 ? 1 : t.BoxCount;
        }

        /// <summary>Box <paramref name="index" /> of the pick shape of <paramref name="id" />, in blocks from the voxel's corner.</summary>
        public void GetBox(ushort id, int index, out float3 min, out float3 max){
            VoxelTarget t = TargetOf(id);
            if (t.BoxCount == 0){
                min = t.Min;
                max = t.Max;
                return;
            }

            int k = (t.BoxStart + index) * 2;
            min = _boxes[k];
            max = _boxes[k + 1];
        }

        /// <summary>
        ///     Whether a voxel is picked at its model's element boxes rather than at one box around everything it draws:
        ///     2 … <see cref="MaxBoxes" /> boxes, none thinner than a texel, no two overlapping in volume, together at
        ///     least <see cref="MinFill" /> of the box around them, and no random rotation (the boxes would depend on
        ///     the column). Stairs keep their parts; sea pickles, tube sponges, crossed planes, fans, flat plants, cubes
        ///     and slabs are one box.
        /// </summary>
        public static bool KeepsElementBoxes(IReadOnlyList<(float3 min, float3 max)> boxes, bool randomRotation){
            if (randomRotation || boxes == null || boxes.Count < 2 || boxes.Count > MaxBoxes) return false;
            float3 whole = new(float.MaxValue), wholeMax = new(float.MinValue);
            float volume = 0f;
            for (int i = 0; i < boxes.Count; i++){
                float3 size = boxes[i].max - boxes[i].min;
                if (math.any(size < MinThickness)) return false;
                volume += size.x * size.y * size.z;
                whole = math.min(whole, boxes[i].min);
                wholeMax = math.max(wholeMax, boxes[i].max);
                for (int j = i + 1; j < boxes.Count; j++){
                    float3 overlap = math.min(boxes[i].max, boxes[j].max) - math.max(boxes[i].min, boxes[j].min);
                    if (math.all(overlap > OverlapTolerance)) return false;
                }
            }

            float3 extent = wholeMax - whole;
            return volume >= MinFill * extent.x * extent.y * extent.z;
        }

        private static float3 ShiftMin(VoxelRandomOffset mode){
            return mode switch{
                VoxelRandomOffset.None => float3.zero,
                VoxelRandomOffset.SidewaysAndDown => new float3(-VoxelRenderConstants.PlantOffsetMax,
                    -VoxelRenderConstants.PlantOffsetDownMax, -VoxelRenderConstants.PlantOffsetMax),
                _ => new float3(-VoxelRenderConstants.PlantOffsetMax, 0f, -VoxelRenderConstants.PlantOffsetMax)
            };
        }

        private static float3 ShiftMax(VoxelRandomOffset mode){
            return mode == VoxelRandomOffset.None
                ? float3.zero
                : new float3(VoxelRenderConstants.PlantOffsetMax, 0f, VoxelRenderConstants.PlantOffsetMax);
        }
    }
}
