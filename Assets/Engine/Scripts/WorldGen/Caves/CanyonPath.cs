using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     The path of a canyon as a pure function of its start: every chunk that replays a start walks the same steps, so
    ///     the carving is bit-equal on both sides of a chunk border. The direction steers with momentum: a yaw rate and a
    ///     pitch rate carry over from step to step, decay and take a random push each step, and the direction turns by a
    ///     small-angle polynomial rotation, normalised with <c>sqrt</c> again; no angle function is used.
    /// </summary>
    public static class CanyonPath{
        /// <summary>Upper bounds the settings are clamped to; the replay radius is sized for them.</summary>
        public const float MaxRadiusLimit = 8f, MaxVerticalFactor = 4f;

        /// <summary>Start chunks a chunk replays on each side: a path of up to 127 steps plus its radius reaches 5 chunks.</summary>
        public const int ReplayChunks = 5;

        /// <summary>A canyon start: the rolls of its start chunk.</summary>
        public struct Start{
            /// <summary>Hash of the start, the seed of its per-step and per-layer rolls.</summary>
            public uint Id;

            /// <summary>The start column (world x, z) and the unit direction of the first step.</summary>
            public int2 Column;

            public float3 Direction;

            /// <summary>Steps (blocks) and the largest horizontal radius.</summary>
            public int Length;

            public float Width;

            /// <summary>A roll in [0, 1) for the start height, which <see cref="StartY" /> maps to y.</summary>
            public float DepthRoll;

            /// <summary>True when the start lies below the ground (the preliminary surface at the start), false for an absolute height.</summary>
            public bool FromGround;
        }

        /// <summary>The steering state along a path: the unit direction and the yaw and pitch rates.</summary>
        public struct Heading{
            public float3 Direction;
            public float YawRate, PitchRate;

            public Heading(float3 direction){
                Direction = direction;
                YawRate = 0f;
                PitchRate = 0f;
            }
        }

        /// <summary>Whether chunk <paramref name="chunk" /> (in chunks) holds a canyon start, and its rolls.</summary>
        public static bool StartOf(int2 chunk, uint seed, in CaveConfig caves, out Start start){
            start = default;
            if (Hash.Hash01(chunk.x, chunk.y, seed, HashSalts.CanyonStart) >= caves.CanyonChance) return false;
            uint id = Hash.Hash32(chunk.x, chunk.y, seed, HashSalts.CanyonStart ^ 0x9E3779B9u);
            start.Id = id;
            start.Column = chunk * 32 + new int2((int)(Roll(id, 0, seed) * 32f), (int)(Roll(id, 1, seed) * 32f));
            // A random horizontal unit vector from a point in the square, and a slight pitch.
            float2 h = new(Roll(id, 2, seed) * 2f - 1f, Roll(id, 3, seed) * 2f - 1f);
            float len = math.sqrt(math.lengthsq(h));
            h = len > 1e-3f ? h / len : new float2(1f, 0f);
            float pitch = (Roll(id, 4, seed) * 2f - 1f) * caves.CanyonMaxPitch;
            start.Direction = Normalise(new float3(h.x, pitch, h.y));
            start.Length = caves.CanyonLength.x + (int)(Roll(id, 5, seed) * (caves.CanyonLength.y - caves.CanyonLength.x + 1));
            start.Width = caves.CanyonMaxRadius * (.75f + .25f * Roll(id, 6, seed));
            start.DepthRoll = Roll(id, 7, seed);
            start.FromGround = Roll(id, 8, seed) < caves.CanyonGroundShare;
            return true;
        }

        /// <summary>
        ///     The start's y: <see cref="CaveConfig.CanyonDepth" /> below <paramref name="surface" /> (the preliminary
        ///     surface at <see cref="SurfaceColumn" />) for a ground start, otherwise within <see cref="CaveConfig.CanyonStartY" />.
        /// </summary>
        public static int StartY(in Start start, float surface, in CaveConfig caves){
            if (!start.FromGround) return caves.CanyonStartY.x + (int)(start.DepthRoll * (caves.CanyonStartY.y - caves.CanyonStartY.x + 1));
            int depth = caves.CanyonDepth.x + (int)(start.DepthRoll * (caves.CanyonDepth.y - caves.CanyonDepth.x + 1));
            return (int)math.floor(surface) - depth;
        }

        /// <summary>The lattice column whose preliminary surface sets a ground start's height: the start column snapped to the lattice.</summary>
        public static int2 SurfaceColumn(in Start start){
            return GraphPoints.Snap(start.Column);
        }

        private static float Roll(uint id, int i, uint seed){
            return Hash.Hash01((int)id, i, seed, HashSalts.CanyonStart);
        }

        /// <summary>A unit vector along <paramref name="v" /> (normalised with <c>sqrt</c>).</summary>
        public static float3 Normalise(float3 v){
            return v / math.sqrt(math.lengthsq(v));
        }

        /// <summary>
        ///     The heading after step <paramref name="step" />: the direction turns about y by the yaw rate times
        ///     <see cref="CaveConfig.CanyonMaxTurn" />, and its slope keeps 0.7 of itself plus the pitch rate times the same
        ///     gain, within <see cref="CaveConfig.CanyonMaxPitch" />. Then the yaw rate keeps half of itself and the pitch
        ///     rate 0.8, and each takes a push of (a − b) · c, up to 4 and 2.
        /// </summary>
        public static void Steer(ref Heading h, uint id, int step, uint seed, in CaveConfig caves){
            float3 d = h.Direction;
            float yaw = h.YawRate * caves.CanyonMaxTurn;
            // cos and sin of a small angle as polynomials.
            float c = 1f - yaw * yaw * .5f, s = yaw - yaw * yaw * yaw * (1f / 6f);
            float horizontal = math.sqrt(d.x * d.x + d.z * d.z);
            float slope = d.y / horizontal * .7f + h.PitchRate * caves.CanyonMaxTurn;
            slope = math.clamp(slope, -caves.CanyonMaxPitch, caves.CanyonMaxPitch);
            float2 x = new float2(d.x * c - d.z * s, d.x * s + d.z * c) / horizontal;
            h.Direction = Normalise(new float3(x.x, slope, x.y));
            h.YawRate = h.YawRate * .5f + Push(id, step, seed, HashSalts.CanyonSteer) * 4f;
            h.PitchRate = h.PitchRate * .8f + Push(id, step, seed, HashSalts.CanyonSteer ^ 0x85EBCA77u) * 2f;
        }

        /// <summary>(a − b) · c of three rolls: a push in (−1, 1), most of them small.</summary>
        private static float Push(uint id, int step, uint seed, uint salt){
            return (Hash.Hash01((int)id, step, seed, salt) - Hash.Hash01((int)id, step, seed, salt ^ 0x27D4EB2Fu)) *
                   Hash.Hash01((int)id, step, seed, salt ^ 0x165667B1u);
        }

        /// <summary>The horizontal radius at step <paramref name="step" /> of <paramref name="length" />: the bulge 4t(1 − t), at least 1.</summary>
        public static float Radius(float width, int step, int length){
            float t = (step + .5f) / length;
            return math.max(1f, width * 4f * t * (1f - t));
        }

        /// <summary>
        ///     The per-layer width divisors from y 0 up, into <paramref name="into" />: a divisor k = 1 + jitter · a · b holds
        ///     for <see cref="CaveConfig.CanyonWidthSmoothness" /> layers on average, and the squared radius of a layer is
        ///     divided by k². Layers up to twice as narrow as their neighbours make ledges and overhangs in the walls.
        /// </summary>
        public static unsafe void LayerDivisors(uint id, uint seed, in CaveConfig caves, float* into, int height){
            float reset = 1f / math.max(1, caves.CanyonWidthSmoothness), k = 1f;
            for (int y = 0; y < height; y++){
                if (y == 0 || Hash.Hash01((int)id, y, seed, HashSalts.CanyonWidth) < reset)
                    k = 1f + caves.CanyonWidthJitter * Hash.Hash01((int)id, y, seed, HashSalts.CanyonWidth ^ 0x27D4EB2Fu) *
                        Hash.Hash01((int)id, y, seed, HashSalts.CanyonWidth ^ 0x165667B1u);
                into[y] = k * k;
            }
        }

        /// <summary><see cref="LayerDivisors(uint, uint, in CaveConfig, float*, int)" /> into a new array.</summary>
        public static unsafe float[] LayerDivisors(uint id, uint seed, in CaveConfig caves, int height){
            float[] a = new float[height];
            fixed (float* p = a) LayerDivisors(id, seed, caves, p, height);
            return a;
        }
    }
}
