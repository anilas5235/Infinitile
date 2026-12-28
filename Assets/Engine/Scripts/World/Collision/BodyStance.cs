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

        /// <summary>
        ///     The stance a body wants. It lies down only in water its eye is in, never on land, however it sprints. Lying it
        ///     goes on until it no longer swims ahead; whether it can get up then is up to <see cref="Change{T}" />.
        /// </summary>
        /// <param name="ahead">It sprints forward.</param>
        /// <param name="eye">Height of the eye over the feet in the stance it has now.</param>
        public static BodyStance Wanted(in BodyWalk walk, BodyStance now, bool sneaks, bool ahead, float eye){
            if (ahead && walk.Swims && walk.Liquid.Speed >= 1f && (now == BodyStance.Lying || walk.Liquid.Surface > eye))
                return BodyStance.Lying;
            return sneaks && !walk.Swims ? BodyStance.Sneaking : BodyStance.Standing;
        }

        /// <summary>
        ///     Goes from one stance to another as far as there is room: to the wanted one, else to the next lower one, else it
        ///     stays. Lying down and getting up keep the top of the body where it is, so in water the eye hardly moves; on
        ///     the ground getting up starts from the feet.
        /// </summary>
        /// <returns>The stance the body has now; <paramref name="feet" /> are moved to where it stands in it.</returns>
        public readonly BodyStance Change<T>(ref T world, in CollisionShapes shapes, ref float3 feet, BodyStance now, BodyStance wanted)
            where T : struct, IVoxelSource{
            if (wanted == now) return now;
            if (wanted > now){
                if (wanted == BodyStance.Lying) feet.y += Of(now).Height - Lying;
                return wanted;
            }

            for (BodyStance stance = wanted; stance < now; stance++){
                float3 place = feet;
                if (now == BodyStance.Lying){
                    BodyMoveResult down = VoxelBoxMover.Move(ref world, shapes, feet, new float3(0f, Lying - Of(stance).Height, 0f),
                        Of(now), false, false);
                    if (down.Waiting) return now;
                    place = down.Feet;
                }

                if (!VoxelBoxMover.IsFree(ref world, shapes, place, Of(stance))) continue;
                feet = place;
                return stance;
            }

            return now;
        }

        /// <summary>
        ///     The highest stance a body has room for at <paramref name="feet" />; standing where there is none, so that
        ///     free room is looked for in full size.
        /// </summary>
        public readonly BodyStance Fit<T>(ref T world, in CollisionShapes shapes, float3 feet) where T : struct, IVoxelSource{
            for (BodyStance stance = BodyStance.Standing; stance <= BodyStance.Lying; stance++)
                if (VoxelBoxMover.IsFree(ref world, shapes, feet, Of(stance)))
                    return stance;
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
