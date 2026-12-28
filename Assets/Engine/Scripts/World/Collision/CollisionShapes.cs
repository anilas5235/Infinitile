using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.World.Collision{
    /// <summary>One solid box of a voxel, in blocks from the voxel's corner.</summary>
    public readonly struct CollisionBox{
        public readonly float3 Min, Max;

        public CollisionBox(float3 min, float3 max){
            Min = min;
            Max = max;
        }

        /// <summary>The whole block.</summary>
        public static CollisionBox Full => new(float3.zero, new float3(1f));
    }

    /// <summary>
    ///     What stops a body in each voxel id: no box (air, plants, liquids), the whole block, or a few boxes (slabs,
    ///     stairs, snow layers, crystal clusters). Every box lies inside its own cell, so a body only looks at the cells
    ///     it touches. It also knows which ids are filled with a liquid a body swims in. Native arrays, so Burst jobs can
    ///     read it. Built by the voxel registry; tests build their own.
    /// </summary>
    public struct CollisionShapes : IDisposable{
        // Per id the first box and the number of boxes; box 0 is the whole block
        [ReadOnly] private NativeArray<int2> _ranges;
        [ReadOnly] private NativeArray<CollisionBox> _boxes;

        // Per id how fast a body moves in the liquid of the cell; 0 for no liquid
        [ReadOnly] private NativeArray<float> _liquids;

        /// <param name="shapes">The boxes of every voxel id, by id; null or empty for none. Boxes are cut to the cell.</param>
        /// <param name="allocator">Who keeps the arrays.</param>
        /// <param name="liquids">By id what <see cref="LiquidOf" /> gives; null for no liquids at all.</param>
        public CollisionShapes(IReadOnlyList<IReadOnlyList<CollisionBox>> shapes, Allocator allocator, IReadOnlyList<float> liquids = null){
            List<CollisionBox> boxes = new(){ CollisionBox.Full };
            _ranges = new NativeArray<int2>(shapes.Count, allocator);
            for (int id = 0; id < shapes.Count; id++){
                IReadOnlyList<CollisionBox> shape = shapes[id];
                if (shape == null) continue;
                int start = boxes.Count;
                foreach (CollisionBox box in shape){
                    float3 min = math.saturate(box.Min), max = math.saturate(box.Max);
                    if (math.any(min >= max)) continue;
                    if (math.all(min <= 0f) && math.all(max >= 1f)){
                        boxes.RemoveRange(start, boxes.Count - start);
                        start = 0;
                        break;
                    }

                    boxes.Add(new CollisionBox(min, max));
                }

                _ranges[id] = start == 0 ? FullBlock : new int2(start, boxes.Count - start);
            }

            _boxes = new NativeArray<CollisionBox>(boxes.Count, allocator);
            for (int i = 0; i < boxes.Count; i++) _boxes[i] = boxes[i];
            _liquids = new NativeArray<float>(shapes.Count, allocator);
            for (int id = 0; id < shapes.Count && liquids != null; id++) _liquids[id] = math.saturate(liquids[id]);
        }

        private static int2 FullBlock => new(0, 1);

        public readonly bool IsCreated => _ranges.IsCreated;

        /// <summary>Number of ids.</summary>
        public readonly int Count => _ranges.Length;

        /// <summary>
        ///     The boxes of <paramref name="id" />: x is the first one for <see cref="Box" />, y their number (0: nothing
        ///     stops there). An unknown id is a whole block.
        /// </summary>
        public readonly int2 RangeOf(ushort id){
            return id < _ranges.Length ? _ranges[id] : FullBlock;
        }

        /// <summary>
        ///     How fast a body moves in the liquid that fills the cell of <paramref name="id" />, 1 for as fast as in water;
        ///     0 when there is none. A plant or a slab that stands in a liquid counts as that liquid (AD-411).
        /// </summary>
        public readonly float LiquidOf(ushort id){
            return id < _liquids.Length ? _liquids[id] : 0f;
        }

        /// <summary>The boxes of a cell whose content is not known: a whole block.</summary>
        public readonly int2 SolidRange => FullBlock;

        /// <summary>A box by its index, see <see cref="RangeOf" />.</summary>
        public readonly CollisionBox Box(int index){
            return _boxes[index];
        }

        public void Dispose(){
            if (_ranges.IsCreated) _ranges.Dispose();
            if (_boxes.IsCreated) _boxes.Dispose();
            if (_liquids.IsCreated) _liquids.Dispose();
        }
    }
}
