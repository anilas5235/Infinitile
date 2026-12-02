using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     The path of a canyon as a pure function of its start: every chunk that replays a start walks the same steps, so
    ///     the carving is bit-equal on both sides of a chunk border. The direction turns per step by a small-angle
    ///     polynomial rotation and is normalised with <c>sqrt</c> again; no angle function is used.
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
        ///     The direction after step <paramref name="step" />: turned about y by a small yaw and tilted by a small pitch,
        ///     each the per-step roll times <see cref="CaveConfig.CanyonMaxTurn" />, then normalised; the slope stays
        ///     within <see cref="CaveConfig.CanyonMaxPitch" />.
        /// </summary>
        public static float3 Turn(float3 d, uint id, int step, uint seed, in CaveConfig caves){
            float yaw = (Hash.Hash01((int)id, step, seed, HashSalts.CanyonSteer) * 2f - 1f) * caves.CanyonMaxTurn;
            float tilt = (Hash.Hash01((int)id, step, seed, HashSalts.CanyonSteer ^ 0x85EBCA77u) * 2f - 1f) * caves.CanyonMaxTurn * .5f;
            // cos and sin of a small angle as polynomials.
            float c = 1f - yaw * yaw * .5f, s = yaw - yaw * yaw * yaw * (1f / 6f);
            float3 r = new(d.x * c - d.z * s, d.y + tilt, d.x * s + d.z * c);
            float horizontal = math.sqrt(r.x * r.x + r.z * r.z);
            r.y = math.clamp(r.y, -caves.CanyonMaxPitch * horizontal, caves.CanyonMaxPitch * horizontal);
            return Normalise(r);
        }

        /// <summary>The horizontal radius at step <paramref name="step" /> of <paramref name="length" />: the bulge 4t(1 − t), at least 1.</summary>
        public static float Radius(float width, int step, int length){
            float t = (step + .5f) / length;
            return math.max(1f, width * 4f * t * (1f - t));
        }

        /// <summary>The per-layer factor on the horizontal radius at y: 1 ± the jitter, so the walls step.</summary>
        public static float LayerFactor(uint id, int y, uint seed, float jitter){
            return 1f + (Hash.Hash01((int)id, y, seed, HashSalts.CanyonWidth) * 2f - 1f) * jitter;
        }
    }
}
