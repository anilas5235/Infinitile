using Unity.Mathematics;

namespace Engine.Scripts.World.Collision{
    /// <summary>
    ///     A walking body with gravity and jumps, on top of <see cref="VoxelBoxMover" />: what it keeps from one frame to
    ///     the next. The height follows the exact curve of a jump, and a long frame is walked in short steps, so a jump is
    ///     equally high and a step equally reachable at every frame rate.
    /// </summary>
    public struct BodyWalk{
        /// <summary>The longest time walked in one go, in seconds.</summary>
        public const float MaxStep = 0.02f;

        /// <summary>Blocks per second, up positive.</summary>
        public float VerticalSpeed;

        /// <summary>The body stands on something.</summary>
        public bool Grounded;

        /// <summary>Walks for <paramref name="time" /> seconds.</summary>
        /// <param name="speed">Sideways speed along x and z in blocks per second.</param>
        /// <param name="jump">Jumps as soon as the body stands on the ground.</param>
        /// <param name="gravity">Blocks per second squared, negative for down.</param>
        /// <param name="holdEdges">On the ground it does not go over an edge (<see cref="VoxelBoxMover.Move{T}" />).</param>
        public BodyMoveResult Walk<T>(ref T world, in CollisionShapes shapes, float3 feet, float2 speed, bool jump,
            float jumpHeight, float gravity, float time, in BodyBox body, bool holdEdges = false) where T : struct, IVoxelSource{
            BodyMoveResult all = new(){ Feet = feet, Grounded = Grounded };
            if (time <= 0f) return all;
            int steps = math.max(1, (int)math.ceil(time / MaxStep - 1e-3f));
            float t = time / steps;
            if (holdEdges && !Grounded && VerticalSpeed == 0f){
                // Set down at an edge it does not know yet that it stands: feel for the ground before the first step
                all = VoxelBoxMover.Move(ref world, shapes, feet, float3.zero, body, false, true);
                if (all.Waiting) return all;
                Grounded = all.Grounded;
            }

            for (int i = 0; i < steps; i++){
                if (Grounded) VerticalSpeed = jump ? math.sqrt(math.max(0f, -2f * gravity * jumpHeight)) : 0f;
                float up = VerticalSpeed * t + 0.5f * gravity * t * t;
                BodyMoveResult step = VoxelBoxMover.Move(ref world, shapes, all.Feet, new float3(speed.x * t, up, speed.y * t),
                    body, Grounded, true, holdEdges);
                all.Feet = step.Feet;
                all.Waiting = step.Waiting;
                if (step.Waiting) break; // stands still until the voxels are there
                VerticalSpeed += gravity * t;
                Grounded = step.Grounded;
                if (Grounded || (step.HitCeiling && VerticalSpeed > 0f)) VerticalSpeed = 0f;
                all.HitWall |= step.HitWall;
                all.HitCeiling |= step.HitCeiling;
                all.Stepped += step.Stepped;
            }

            all.Grounded = Grounded;
            return all;
        }
    }
}
