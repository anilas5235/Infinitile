using Unity.Mathematics;

namespace Engine.Scripts.World.Collision{
    /// <summary>
    ///     The height of the eye over the feet while a body changes its stance: it glides from one height to the other with
    ///     a soft start and a soft end, and turns round softly where the stance changes again on the way. The curve is
    ///     exact, so it looks the same at every frame rate.
    /// </summary>
    public struct EyeGlide{
        /// <summary>Seconds for lying down and getting up again.</summary>
        public const float LyingTime = 0.25f;

        /// <summary>Seconds between standing and sneaking, a much shorter way.</summary>
        public const float SneakingTime = 0.12f;

        // Room around the eye that stays free, for the picture's near corners
        private const float HalfWidth = 0.2f, HalfHeight = 0.1f;

        private static BodyBox Room => new(HalfWidth, 2f * HalfHeight, 0f);

        // A cubic from one height with a speed to another at rest
        private float _from, _speed, _to, _duration, _time;

        /// <summary>The eye over the feet, in blocks.</summary>
        public float Height{ get; private set; }

        public readonly bool Moving => _time < _duration;

        /// <summary>Puts the eye at a height at once.</summary>
        public void Set(float height){
            Height = _from = _to = height;
            _speed = _time = _duration = 0f;
        }

        /// <summary>
        ///     The feet were moved by <paramref name="up" /> and the eye was not: it goes on from where it is, as fast as
        ///     before. Its place over the new feet comes with the next <see cref="To" />.
        /// </summary>
        public void Raise(float up){
            Height -= up;
            _from -= up;
            _to -= up;
        }

        /// <summary>Glides to a height, from where the eye is and as fast as it moves now.</summary>
        public void To(float height, float duration){
            float speed = Speed(), way = height - Height;
            // Not over the end where it is on its way there already
            if (speed * way > 0f) duration = math.min(duration, 3f * way / speed);
            if (duration <= 0f || way == 0f && speed == 0f){
                Set(height);
                return;
            }

            (_from, _speed, _to, _duration, _time) = (Height, speed, height, duration, 0f);
        }

        private readonly float Speed(){
            if (!Moving) return 0f;
            float s = _time / _duration;
            return _speed * (1f - 4f * s + 3f * s * s) + (_to - _from) / _duration * 6f * s * (1f - s);
        }

        /// <summary>Lets time pass.</summary>
        public void Advance(float time){
            if (!Moving) return;
            _time += time;
            if (!Moving){
                Set(_to);
                return;
            }

            float s = _time / _duration;
            Height = _from + _speed * _duration * s * (1f - s) * (1f - s) + (_to - _from) * s * s * (3f - 2f * s);
        }

        /// <summary>
        ///     Keeps the eye out of what is above a body that lies down: it is in the low box at once, the eye still over it.
        ///     Where the body goes into a low passage the eye hurries, so that it is down when it gets there.
        /// </summary>
        /// <param name="speed">Of the body, in blocks per second.</param>
        /// <param name="swims">The body takes steps up without standing on anything.</param>
        public void KeepClear<T>(ref T world, in CollisionShapes shapes, float3 feet, float3 speed, in BodyBox body, bool swims)
            where T : struct, IVoxelSource{
            if (!Moving || _to >= Height) return;
            float left = _duration - _time, clear = Under(ref world, shapes, feet, Height, body);
            if (clear < Height){
                Height = clear;
                _time = _duration; // it stands still there for a moment
                To(_to, left);
                if (!Moving) return;
            }

            float level = math.length(speed.xz);
            if (level < 0.1f) return;
            float3 eye = feet + new float3(0f, Height - HalfHeight, 0f);
            BodyMoveResult sees = VoxelBoxMover.Move(ref world, shapes, eye, speed * left, Room, false, false);
            if (sees.Waiting || !sees.HitWall) return;
            BodyMoveResult goes = VoxelBoxMover.Move(ref world, shapes, feet, speed * left, body, false, false, false, swims);
            float free = math.length(sees.Feet.xz - eye.xz);
            if (math.length(goes.Feet.xz - feet.xz) > free + 0.02f) To(_to, math.min(left, math.max(free / level, 0.01f)));
        }

        /// <summary>How high over the feet an eye may be that wants to be at <paramref name="height" />: under what is above the body.</summary>
        public static float Under<T>(ref T world, in CollisionShapes shapes, float3 feet, float height, in BodyBox body)
            where T : struct, IVoxelSource{
            float inside = body.Height - HalfHeight;
            if (height <= inside) return height;
            float3 from = feet + new float3(0f, inside - HalfHeight, 0f);
            BodyMoveResult up = VoxelBoxMover.Move(ref world, shapes, from, new float3(0f, height - inside, 0f), Room, false, false);
            if (up.Waiting) return inside;
            return up.HitCeiling ? math.clamp(inside + up.Feet.y - from.y, inside, height) : height;
        }
    }
}
