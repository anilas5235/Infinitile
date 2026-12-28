using Unity.Mathematics;

namespace Engine.Scripts.World.Collision{
    /// <summary>What a body does as soon as it is in a liquid (<see cref="BodyWalk.Walk{T}" />).</summary>
    public struct BodySwim{
        /// <summary>Where it wants to go, in blocks per second as in water, y up. The liquid slows it (<see cref="CollisionShapes.LiquidOf" />).</summary>
        public float3 Speed;

        /// <summary>The fastest way sideways where the liquid is too shallow to swim; 0 for no limit.</summary>
        public float WadeSpeed;

        /// <summary>Climbs out at a bank it moves against.</summary>
        public bool Climbs;

        /// <summary>At the surface it stays there instead of going down.</summary>
        public bool KeepsSurface;
    }

    /// <summary>
    ///     A walking body with gravity and jumps, on top of <see cref="VoxelBoxMover" />: what it keeps from one frame to
    ///     the next. The height follows the exact curve of a jump, and a long frame is walked in short steps, so a jump is
    ///     equally high and a step equally reachable at every frame rate.
    ///     In a liquid it swims: no gravity, and its speed nears the wanted one along an exact curve as well (AD-412), so it
    ///     sinks, rises and glides equally far at every frame rate. In a shallow one it wades: as on land, but slower.
    /// </summary>
    public struct BodyWalk{
        /// <summary>The longest time walked in one go, in seconds.</summary>
        public const float MaxStep = 0.02f;

        /// <summary>How quickly a liquid brings a body to the wanted speed: 95 % of the way in 3 / this seconds.</summary>
        public const float Drag = 8f;

        /// <summary>How quickly a rising body settles at the surface, per second; under half of <see cref="Drag" /> it hardly swings.</summary>
        public const float Settle = 4f;

        /// <summary>Speed up a bank in blocks per second.</summary>
        public const float ClimbSpeed = 5f;

        /// <summary>
        ///     How far above the surface a bank may end: ground level with the liquid, whose surface is drawn a little lower, and
        ///     on it no more than a step on land, like a slab or a few snow layers.
        /// </summary>
        public const float BankHeight = 0.65f;

        // How much of the body has to be in the liquid to begin a climb, and to be slowed where it is too shallow to swim
        private const float ClimbDepth = 0.5f, WadeDepth = 0.3f;

        // A body that keeps to the surface is held there from this far below the place where it rests
        private const float SurfaceBand = 0.3f;

        // Slower than this and this close to its place a body rests at the surface
        private const float RestSpeed = 0.3f, RestBand = 0.05f;

        // How far above the feet the surface is looked for. One further up is too far away to slow a body that rises.
        private const float SurfaceReach = 2.5f;

        /// <summary>Blocks per second, up positive.</summary>
        public float VerticalSpeed;

        /// <summary>The body stands on something.</summary>
        public bool Grounded;

        /// <summary>The liquid the body was in, as of the start of its last step.</summary>
        public BodyLiquid Liquid;

        /// <summary>The body was deep enough in the liquid to swim in its last step.</summary>
        public bool Swims;

        /// <summary>The body is upright, holds itself up at the surface and swims nowhere, as of its last step.</summary>
        public bool RestsAtSurface;

        /// <summary>The body's speed as of its last step, in blocks per second; sideways as it would go without a wall.</summary>
        public readonly float3 Speed => new(_sideways.x, VerticalSpeed, _sideways.y);

        // Sideways speed, kept for the glide in a liquid; and the height a bank may have while the body climbs it
        private float2 _sideways;
        private float _bankLimit;
        private bool _climbs, _climbed; // now; and since the key went down, so it does not jump on top of the climb
        private float _wades; // the liquid's speed since it was in one, until it stands out of it: hopping is no way round the drag

        /// <summary>
        ///     How deep the feet of a body that rests at the surface are: the head of an upright one is out of the liquid, and
        ///     a shelf one block deep is a step for it. One that lies is half in it.
        /// </summary>
        public static float RestDepth(in BodyBox body){
            return Lies(body) ? 0.5f * body.Height : body.Height - 0.4f;
        }

        /// <summary>How much of a body has to be in a liquid for it to swim; one block of water is too little for an upright one.</summary>
        public static float SwimDepth(in BodyBox body){
            return Lies(body) ? 0.1f : 1f;
        }

        // Lower than a block: it swims or crawls and cannot jump
        private static bool Lies(in BodyBox body){
            return body.Height < 1f;
        }

        /// <summary>Walks for <paramref name="time" /> seconds.</summary>
        /// <param name="speed">Sideways speed along x and z in blocks per second.</param>
        /// <param name="jump">Jumps as soon as the body stands on the ground.</param>
        /// <param name="gravity">Blocks per second squared, negative for down.</param>
        /// <param name="holdEdges">On the ground it does not go over an edge (<see cref="VoxelBoxMover.Move{T}" />).</param>
        /// <param name="swim">What it does where it is in a liquid.</param>
        public BodyMoveResult Walk<T>(ref T world, in CollisionShapes shapes, float3 feet, float2 speed, bool jump,
            float jumpHeight, float gravity, float time, in BodyBox body, bool holdEdges = false, in BodySwim swim = default)
            where T : struct, IVoxelSource{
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
                Liquid = VoxelBoxMover.LiquidAt(ref world, shapes, all.Feet, body.Height, SurfaceReach);
                Swims = Liquid.Depth >= SwimDepth(body);
                if (Liquid.Depth > WadeDepth) _wades = Liquid.Speed;
                else if (Grounded) _wades = 0f;
                float3 way = default, after = default; // the way of this step and the speed at its end
                bool climbs = Climb(ref world, shapes, all.Feet, Swims ? swim.Speed.xz : speed, body, swim.Climbs, out float rise);
                _climbed = swim.Climbs && (_climbed || climbs);
                if (climbs || !Swims){
                    float2 sideways = Wade(Swims ? swim.Speed.xz : speed, swim.WadeSpeed);
                    if (climbs){
                        // Up until the bank is a step away; the mover takes the step
                        way.y = math.clamp(rise - body.StepHeight + VoxelBoxMover.Tolerance, 0f, ClimbSpeed * t);
                        after.y = 0f;
                    }
                    else{
                        if (Grounded) VerticalSpeed = jump && !_climbed && !Lies(body) ? math.sqrt(math.max(0f, -2f * gravity * jumpHeight)) : 0f;
                        way.y = VerticalSpeed * t + 0.5f * gravity * t * t;
                        after.y = VerticalSpeed + gravity * t;
                    }

                    way.xz = sideways * t;
                    after.xz = sideways;
                }
                else{
                    float3 from = new(_sideways.x, VerticalSpeed, _sideways.y), to = Target(swim, body);
                    float left = math.exp(-Drag * t);
                    way = to * t + (from - to) * ((1f - left) / Drag);
                    after = to + (from - to) * left;
                }

                bool wet = climbs || Swims;
                BodyMoveResult step = VoxelBoxMover.Move(ref world, shapes, all.Feet, way, body, Grounded && !climbs, !wet,
                    holdEdges && !wet, wet);
                all.Feet = step.Feet;
                all.Waiting = step.Waiting;
                if (step.Waiting) break; // stands still until the voxels are there
                VerticalSpeed = after.y;
                _sideways = after.xz;
                Grounded = step.Grounded;
                RestsAtSurface = Swims && !climbs && swim.Climbs && !Lies(body) && math.lengthsq(_sideways) < RestSpeed * RestSpeed &&
                                 math.abs(Liquid.Surface - RestDepth(body)) < RestBand;
                if (Grounded || (step.HitCeiling && VerticalSpeed > 0f)) VerticalSpeed = 0f;
                all.HitWall |= step.HitWall;
                all.HitCeiling |= step.HitCeiling;
                all.Stepped += step.Stepped;
            }

            all.Grounded = Grounded;
            return all;
        }

        // The speed a swimming body nears: as asked for, but no higher than to where it rests at the surface
        private readonly float3 Target(in BodySwim swim, in BodyBox body){
            float3 to = swim.Speed * Liquid.Speed;
            float below = Liquid.Surface - RestDepth(body);
            if (to.y > 0f) to.y = math.min(to.y, Settle * below);
            else if (swim.KeepsSurface && below < SurfaceBand) to.y = Settle * below;
            return to;
        }

        private readonly float2 Wade(float2 speed, float limit){
            if (_wades <= 0f || limit <= 0f) return speed;
            float length = math.length(speed);
            limit *= _wades;
            return length > limit ? speed * (limit / length) : speed;
        }

        // Whether the body climbs a bank in this step. It begins at the surface of a liquid and goes on above it.
        private bool Climb<T>(ref T world, in CollisionShapes shapes, float3 feet, float2 way, in BodyBox body, bool wanted,
            out float rise) where T : struct, IVoxelSource{
            rise = 0f;
            bool before = _climbs;
            _climbs = false;
            if (!wanted || math.all(way == 0f)) return false;
            if (Liquid.Depth >= math.min(ClimbDepth, 0.4f * body.Height) && Liquid.Surface <= body.Height)
                _bankLimit = feet.y + Liquid.Surface + BankHeight;
            else if (!before) return false;
            _climbs = VoxelBoxMover.TryFindBank(ref world, shapes, feet, way, _bankLimit - feet.y, body, out rise);
            return _climbs;
        }
    }
}
