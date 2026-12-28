using System;
using Engine.Scripts.Utils;
using Engine.Scripts.World.Collision;
using Unity.Mathematics;

namespace Engine.Tests.Shared{
    /// <summary>
    ///     The check of the body tests in both modes, called after every frame: a body is never in something solid, never
    ///     below the world and never held for long. It compares the body with the boxes of the voxels itself and uses nothing
    ///     of the mover. One watch per body.
    /// </summary>
    public sealed class BodyWatch{
        /// <summary>Less than this in a box is rounding.</summary>
        public const float Rounding = 0.0125f;

        private BodyBox _box;
        private readonly float _heldLimit;
        private readonly Func<ushort, string> _nameOf;
        private readonly CollisionShapes _shapes;
        private float _held;
        private float3 _last = float.NaN;

        /// <param name="shapes">The boxes of the voxels.</param>
        /// <param name="box">The size of the body.</param>
        /// <param name="heldLimit">Seconds a body may be held before it counts as stuck.</param>
        /// <param name="nameOf">The name of a voxel for the message; its number without one.</param>
        public BodyWatch(in CollisionShapes shapes, in BodyBox box, float heldLimit = 20f, Func<ushort, string> nameOf = null){
            _shapes = shapes;
            _box = box;
            _heldLimit = heldLimit;
            _nameOf = nameOf ?? (id => "voxel " + id);
        }

        /// <summary>Frames looked at.</summary>
        public int Frames{ get; private set; }

        /// <summary>The longest time the body was held at a stretch, in seconds.</summary>
        public float LongestHold{ get; private set; }

        /// <summary>The body was set down there: it did not move there itself.</summary>
        public void Placed(float3 feet){
            _last = feet;
        }

        /// <summary>The body has another size from now on: it lay down or got up.</summary>
        public void Resized(in BodyBox box){
            _box = box;
        }

        /// <summary>Looks at the body after a frame.</summary>
        /// <param name="held">The body is held: it may not move, and only the time counts.</param>
        /// <param name="seconds">The time since the last look.</param>
        /// <returns>What is wrong, or null.</returns>
        public string See<T>(ref T world, float3 feet, bool held, float seconds) where T : struct, IVoxelSource{
            Frames++;
            _held = held ? _held + seconds : 0f;
            LongestHold = math.max(LongestHold, _held);
            if (held) return _held > _heldLimit ? $"frame {Frames}: held for more than {_heldLimit:0} s, feet {Text(feet)}" : null;
            // A chunk that goes away around a body that stands still is no fault; one the body moves into is
            bool moved = math.distance(feet, _last) > 1e-4f;
            _last = feet;
            // Far out a position is only as exact as a float
            float allowed = math.max(Rounding, math.cmax(math.abs(feet)) * 2.5e-7f);
            if (feet.y < -allowed) return $"frame {Frames}: below the world, feet {Text(feet)}";
            float depth = Depth(ref world, feet, out string what, moved);
            return depth > allowed ? $"frame {Frames}: {depth:F3} deep in {what}, feet {Text(feet)}" : null;
        }

        /// <summary>How deep the body is in the deepest box around it, over the smallest axis.</summary>
        public float Depth<T>(ref T world, float3 feet, out string what, bool countUnloaded = true) where T : struct, IVoxelSource{
            float3 min = feet - new float3(_box.HalfWidth, 0f, _box.HalfWidth), max = feet + new float3(_box.HalfWidth, _box.Height, _box.HalfWidth);
            int3 from = (int3)math.floor(min), to = (int3)math.floor(max), at = default;
            float deepest = 0f;
            ushort of = 0;
            bool known = true;
            for (int x = from.x; x <= to.x; x++)
            for (int y = from.y; y <= math.min(to.y, VoxelConstants.ChunkHeight - 1); y++)
            for (int z = from.z; z <= to.z; z++){
                int3 cell = new(x, y, z);
                ushort id = 0;
                bool loaded = y >= 0 && world.TryGetVoxel(cell, out id);
                if (y >= 0 && !loaded && !countUnloaded) continue;
                int2 range = loaded ? _shapes.RangeOf(id) : _shapes.SolidRange;
                for (int b = range.x; b < range.x + range.y; b++){
                    CollisionBox box = _shapes.Box(b);
                    float depth = math.cmin(math.min(max, cell + box.Max) - math.max(min, cell + box.Min));
                    if (depth <= deepest) continue;
                    (deepest, at, of, known) = (depth, cell, id, loaded);
                }
            }

            what = deepest <= 0f ? "" : at.y < 0 ? "the bottom of the world" : known ? $"{_nameOf(of)} at {at}" : "a chunk that is not loaded";
            return deepest;
        }

        private static string Text(float3 v){
            return FormattableString.Invariant($"{v.x:F3} {v.y:F3} {v.z:F3}");
        }
    }
}
