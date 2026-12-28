using Unity.Mathematics;

namespace Engine.Scripts.World.Collision{
    /// <summary>How a body holds itself, from high to low.</summary>
    public enum BodyStance{
        Standing,
        Sneaking,

        /// <summary>Flat, as it swims under water; on land it crawls.</summary>
        Lying
    }

    /// <summary>The boxes of a body in its stances (<see cref="BodyStance" />).</summary>
    public struct BodySizes{
        public float HalfWidth, StepHeight, Standing, Sneaking, Lying;

        public readonly BodyBox Of(BodyStance stance){
            return new BodyBox(HalfWidth, stance switch{
                BodyStance.Standing => Standing,
                BodyStance.Sneaking => Sneaking,
                _ => Lying
            }, StepHeight);
        }

        // On a stick: forward begins half way and ends at a quarter, so a hand that is not quite still while it moves
        // sideways does not turn the body over and over
        private const float ForwardBegins = 0.5f, ForwardEnds = 0.25f;

        /// <summary>
        ///     Whether the player sprints ahead. Lying it goes on as long as forward is held, also when the sprint key is let
        ///     go; once it has ended, only the sprint key starts it again.
        /// </summary>
        /// <param name="before">It did so in the frame before.</param>
        /// <param name="now">The stance the body has.</param>
        /// <param name="sprints">The sprint key is held, or switched on.</param>
        /// <param name="switches">A press switches sprinting on and off: then a second press ends it.</param>
        /// <param name="forward">How far forward is pressed: 1 for a key, less on a stick.</param>
        public static bool Ahead(bool before, BodyStance now, bool sprints, bool switches, float forward){
            return forward > (before ? ForwardEnds : ForwardBegins) && (sprints || before && !switches && now == BodyStance.Lying);
        }

        /// <summary>
        ///     The stance a body wants. It lies down only in water its eye is in, never on land, however it sprints. Lying it
        ///     goes on until it no longer swims ahead; whether it can get up then is up to <see cref="Change{T}" />.
        /// </summary>
        /// <param name="ahead">It sprints forward (<see cref="Ahead" />).</param>
        /// <param name="eye">Height of the eye over the feet in the stance it has now.</param>
        public static BodyStance Wanted(in BodyWalk walk, BodyStance now, bool sneaks, bool ahead, float eye){
            if (ahead && walk.Swims && walk.Liquid.Speed >= 1f && (now == BodyStance.Lying || walk.Liquid.Surface > eye))
                return BodyStance.Lying;
            return sneaks && !walk.Swims ? BodyStance.Sneaking : BodyStance.Standing;
        }

        /// <summary>
        ///     Goes from one stance to another as far as there is room above the feet, which stay where they are: to the
        ///     wanted one, else to the next lower one, else it stays. A body is never moved down to make room. Only at the
        ///     surface, once it has room, a lying body lets its legs down to where it rests upright, or it would stand out
        ///     of the water and fall back.
        /// </summary>
        /// <returns>The stance the body has now; at the surface <paramref name="feet" /> are lower afterwards.</returns>
        public readonly BodyStance Change<T>(ref T world, in CollisionShapes shapes, ref float3 feet, BodyStance now, BodyStance wanted)
            where T : struct, IVoxelSource{
            if (wanted >= now) return wanted;
            for (BodyStance stance = wanted; stance < now; stance++){
                if (!VoxelBoxMover.IsFree(ref world, shapes, feet, Of(stance))) continue;
                if (now == BodyStance.Lying) feet = LegsDown(ref world, shapes, feet, Of(stance));
                return stance;
            }

            return now;
        }

        // Where the feet of a body are that lay and now is upright: as deep as it rests, or as far as the ground lets them
        private readonly float3 LegsDown<T>(ref T world, in CollisionShapes shapes, float3 feet, in BodyBox upright)
            where T : struct, IVoxelSource{
            BodyBox lying = Of(BodyStance.Lying);
            BodyLiquid liquid = VoxelBoxMover.LiquidAt(ref world, shapes, feet, Lying, Standing);
            float down = BodyWalk.RestDepth(upright) - liquid.Surface;
            if (liquid.Depth < BodyWalk.SwimDepth(lying) || !(down > 0f)) return feet;
            BodyMoveResult move = VoxelBoxMover.Move(ref world, shapes, feet, new float3(0f, -down, 0f), lying, false, false);
            return move.Waiting ? feet : move.Feet;
        }

        /// <summary>
        ///     The highest stance a body has room for at <paramref name="feet" />; standing where there is none, so that
        ///     free room is looked for in full size. One that lay at the surface lets its legs down, as in <see cref="Change{T}" />.
        /// </summary>
        public readonly BodyStance Fit<T>(ref T world, in CollisionShapes shapes, ref float3 feet, BodyStance now) where T : struct, IVoxelSource{
            for (BodyStance stance = BodyStance.Standing; stance <= BodyStance.Lying; stance++){
                if (!VoxelBoxMover.IsFree(ref world, shapes, feet, Of(stance))) continue;
                if (now == BodyStance.Lying && stance != now) feet = LegsDown(ref world, shapes, feet, Of(stance));
                return stance;
            }

            return BodyStance.Standing;
        }
    }

    /// <summary>How fast a body swims, in blocks per second as in water, and what its keys ask for.</summary>
    public struct SwimSpeeds{
        /// <summary>Sideways while upright, and the limit where it wades.</summary>
        public float Upright;

        /// <summary>Lying, along the view.</summary>
        public float Lying;

        /// <summary>Up and down.</summary>
        public float Vertical;

        /// <summary>Down without a key.</summary>
        public float Sinking;

        // Looking further down than 20 degrees dives; above that a lying body stays at the surface
        private const float DiveView = -0.342f;

        /// <summary>The way a body goes in a liquid for the keys that are held.</summary>
        /// <param name="lies">It lies and sprints ahead: it follows the view.</param>
        /// <param name="along">Direction of the view, turned to the keys, of length 1 or 0.</param>
        /// <param name="sideways">The same on the level, along x and z.</param>
        public readonly BodySwim For(bool lies, float3 along, float2 sideways, bool up, bool down){
            float vertical = up == down ? 0f : up ? Vertical : -Vertical;
            BodySwim swim = new(){ WadeSpeed = Upright, Climbs = up };
            if (lies){
                swim.Speed = along * Lying + new float3(0f, vertical, 0f);
                swim.KeepsSurface = !down && along.y > DiveView;
            }
            else swim.Speed = new float3(sideways.x * Upright, vertical == 0f ? -Sinking : vertical, sideways.y * Upright);

            return swim;
        }
    }
}
