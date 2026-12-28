using Unity.Mathematics;

namespace Engine.Scripts.World.Collision{
    /// <summary>
    ///     The slow swing of the eye of a body that rests at the surface of a liquid. Only the picture swings, the body
    ///     stays where it is. It goes down from the height of the eye and back, never above it, begins and ends softly, and
    ///     is the same at every frame rate.
    /// </summary>
    public struct SurfaceBob{
        /// <summary>How far down it swings, in blocks; less than the eye of a resting body is above the surface.</summary>
        public const float Depth = 0.12f;

        /// <summary>Seconds for one swing.</summary>
        public const float Period = 2.5f;

        // Seconds until it swings fully, and until it has stopped
        private const float Begin = 1f, End = 0.5f;

        private float _time, _share;

        /// <summary>How far the eye is below its place, in blocks, 0 or negative.</summary>
        public readonly float Height => -0.5f * Depth * math.smoothstep(0f, 1f, _share) * (1f - math.cos(2f * math.PI * _time / Period));

        public readonly bool Moving => _share > 0f;

        /// <summary>Lets time pass.</summary>
        /// <param name="rests">The body rests at the surface (<see cref="BodyWalk.RestsAtSurface" />).</param>
        public void Advance(bool rests, float time){
            if (!rests && !Moving) return;
            _share = math.saturate(_share + (rests ? time / Begin : -time / End));
            _time = Moving ? math.fmod(_time + time, Period) : 0f;
        }
    }
}
