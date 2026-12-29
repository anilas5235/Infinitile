using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;
using Random = Unity.Mathematics.Random;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     Minecraft's cave carver (its <c>cave</c> carver) as a pure function of its start cell. A cell of
    ///     <see cref="CellSize" /> blocks holds caves with <see cref="CaveConfig.CarverChance" />, their number biased low
    ///     (three nested rolls). Each cave starts at a random column and height, sometimes with a room, and sends out one or
    ///     more tunnels: a walk of up to <see cref="CaveConfig.CarverRange" /> steps whose yaw and pitch take random pushes
    ///     that carry over, with a radius that bulges to the middle. A thick tunnel splits once into two thin branches.
    ///     Every roll comes from a generator seeded by the cell or by the tunnel, drawn in a fixed order, so every chunk that
    ///     replays a cell walks the same tunnels and the carving is bit-equal on both sides of a chunk border.
    /// </summary>
    public static class CaveCarver{
        /// <summary>Edge of a start cell in blocks (a Minecraft chunk).</summary>
        public const int CellSize = 16;

        /// <summary>Upper bounds the settings are clamped to; the replay radius is sized for them.</summary>
        public const int MaxRangeLimit = 128;

        public const float MaxMultiplierLimit = 2f;

        /// <summary>Largest tunnel thickness: (2 + 1) · (1 + 3).</summary>
        public const float MaxThickness = 12f;

        /// <summary>Largest horizontal radius of a room: 1.5 + 7.</summary>
        public const float MaxRoomRadius = 8.5f;

        private const float TwoPi = 2f * math.PI, HalfPi = .5f * math.PI;

        /// <summary>What a replayed cave does with its tunnels and rooms.</summary>
        public interface ISink{
            /// <summary>
            ///     Whether a tunnel at <paramref name="p" />, <paramref name="step" /> of <paramref name="steps" />, whose
            ///     horizontal radius stays within <paramref name="width" />, can still reach the area; false ends the tunnel and
            ///     its branches. The answer must never be false for a tunnel that would still carve the area, or the carving
            ///     would differ between neighbouring chunks.
            /// </summary>
            bool Reaches(float3 p, int step, int steps, float width);

            /// <summary>
            ///     Carve the ellipsoid at <paramref name="centre" /> with the given radii, above <paramref name="floor" /> (a
            ///     share of the vertical radius below the centre, −1…0).
            /// </summary>
            void Carve(float3 centre, float horizontal, float vertical, float floor);
        }

        /// <summary>
        ///     One row set of start rolls: Minecraft runs two cave carvers that differ only in these (<c>cave</c> and
        ///     <c>cave_extra_underground</c>, DEC-574); the tunnels and rooms are the same rows of <see cref="CaveConfig" />.
        ///     Each set draws its starts from its own salt, so the two never share a cell's rolls.
        /// </summary>
        public struct Starts{
            public float Chance;

            /// <summary>World y of a cave's start: lowest and highest.</summary>
            public int2 Y;

            public uint Salt;
        }

        /// <summary>The system field's fade: S = smoothstep(<see cref="SystemFrom" />, <see cref="SystemTo" />, sys) (AD-260).</summary>
        public const float SystemFrom = -.25f, SystemTo = .15f;

        /// <summary>A cave starts only where S reaches this at its start (AD-260).</summary>
        public const float SystemStart = .3f;

        /// <summary>
        ///     Where the slope of the unfeatured surface over 8 blocks stays under this, the carver keeps the top
        ///     <see cref="SurfaceGateDepth" /> blocks of a column (AD-266): the middle of the graph's mouth fade
        ///     (<c>cave_slope_closed</c>, 0.35…0.55).
        /// </summary>
        public const float SurfaceGateSlope = .45f;

        public const int SurfaceGateDepth = 12;

        /// <summary>Swamp weight from which the carver keeps the top blocks too: where the graph's <c>cave_swamp_closed</c> starts.</summary>
        public const float SurfaceGateSwamp = .3f;

        /// <summary>
        ///     Whether a cave may start at a point: inside a cave system, where the system field S (the graph's noise
        ///     <c>cave_system</c>, read directly at the start) reaches <see cref="SystemStart" /> (AD-260). Off lets every start through.
        /// </summary>
        public unsafe struct SystemGate{
            public NoiseEntry Entry;
            public NoiseOctave* Octaves;
            public uint Seed;
            public int On;

            public static SystemGate Off => default;

            public static SystemGate Of(in GraphData graph, int entry, uint seed){
                if (entry < 0) return Off;
                return new SystemGate{
                    Entry = graph.Entries[entry], Octaves = (NoiseOctave*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(graph.Octaves),
                    Seed = seed, On = 1
                };
            }

            /// <summary>S at <paramref name="p" />.</summary>
            public float System(float3 p){
                return math.smoothstep(SystemFrom, SystemTo, Noise(p));
            }

            /// <summary>The noise itself at <paramref name="p" />.</summary>
            public float Noise(float3 p){
                return GraphKernels.NoiseReference(Entry, Octaves, p.x, p.y, p.z, Seed).x;
            }

            public bool Open(float3 p){
                return On == 0 || System(p) >= SystemStart;
            }
        }

        /// <summary>The main carver's starts (Minecraft's <c>cave</c>).</summary>
        public static Starts Main(in CaveConfig caves){
            return new Starts{ Chance = caves.CarverChance, Y = caves.CarverY, Salt = HashSalts.CarverStart };
        }

        /// <summary>The deep carver's starts (Minecraft's <c>cave_extra_underground</c>, DEC-574).</summary>
        public static Starts Deep(in CaveConfig caves){
            return new Starts{ Chance = caves.DeepCarverChance, Y = caves.DeepCarverY, Salt = HashSalts.CarverDeepStart };
        }

        /// <summary>A tunnel to walk: its generator seed, its point, thickness, yaw and pitch, and the step it starts at.</summary>
        private struct Leg{
            public uint Seed;
            public float3 P;
            public float Thickness, Yaw, Pitch;
            public int From;
        }

        /// <summary>The largest horizontal radius a carving of these rows reaches.</summary>
        public static float MaxRadius(in CaveConfig caves){
            return math.max((1.5f + MaxThickness) * caves.CarverHorizontal.y, MaxRoomRadius + 1f);
        }

        /// <summary>Blocks from a cave's start column within which it can carve.</summary>
        public static float Reach(in CaveConfig caves){
            return caves.CarverRange + MaxRadius(caves) + 2f;
        }

        /// <summary>Whether cell <paramref name="cell" /> (in cells) holds caves of the main carver.</summary>
        public static bool IsStart(int2 cell, uint seed, in CaveConfig caves){
            return IsStart(cell, seed, Main(caves));
        }

        /// <summary>Whether cell <paramref name="cell" /> (in cells) holds caves of the row set <paramref name="starts" />.</summary>
        public static bool IsStart(int2 cell, uint seed, in Starts starts){
            return starts.Chance > 0f && Hash.Hash01(cell.x, cell.y, seed, starts.Salt) < starts.Chance;
        }

        /// <summary>Replays the main carver's caves of a start cell (<see cref="Run{TSink}(int2, uint, in CaveConfig, in Starts, float2, float, ref TSink)" />).</summary>
        public static int Run<TSink>(int2 cell, uint seed, in CaveConfig caves, float2 near, float nearRadius, ref TSink sink) where TSink : struct, ISink{
            return Run(cell, seed, caves, Main(caves), near, nearRadius, ref sink);
        }

        /// <summary>
        ///     Replays the caves of a start cell of row set <paramref name="starts" /> into <paramref name="sink" />: the rooms
        ///     and the tunnels of every cave whose start column lies within <see cref="Reach" /> plus
        ///     <paramref name="nearRadius" /> of <paramref name="near" />. The rolls of the other caves are still drawn, so the
        ///     result does not depend on the area.
        /// </summary>
        /// <returns>The caves replayed.</returns>
        public static int Run<TSink>(int2 cell, uint seed, in CaveConfig caves, in Starts starts, float2 near, float nearRadius, ref TSink sink)
            where TSink : struct, ISink{
            return Run(cell, seed, caves, starts, SystemGate.Off, near, nearRadius, ref sink);
        }

        /// <summary>
        ///     <see cref="Run{TSink}(int2, uint, in CaveConfig, in Starts, float2, float, ref TSink)" /> with the caves that start
        ///     outside a cave system left out (<paramref name="gate" />); their rolls are still drawn.
        /// </summary>
        public static int Run<TSink>(int2 cell, uint seed, in CaveConfig caves, in Starts starts, in SystemGate gate, float2 near, float nearRadius,
            ref TSink sink) where TSink : struct, ISink{
            if (!IsStart(cell, seed, starts)) return 0;
            Random r = new(Hash.Hash32(cell.x, cell.y, seed, starts.Salt ^ 0x9E3779B9u) | 1u);
            int count = r.NextInt(r.NextInt(r.NextInt(math.max(1, caves.CarverBound)) + 1) + 1);
            float reach = Reach(caves) + nearRadius;
            int range = math.max(4, caves.CarverRange), replayed = 0;
            for (int i = 0; i < count; i++){
                float3 p = new(cell.x * CellSize + r.NextInt(CellSize), starts.Y.x + r.NextInt(starts.Y.y - starts.Y.x + 1),
                    cell.y * CellSize + r.NextInt(CellSize));
                float hMul = math.lerp(caves.CarverHorizontal.x, caves.CarverHorizontal.y, r.NextFloat());
                float vMul = math.lerp(caves.CarverVertical.x, caves.CarverVertical.y, r.NextFloat());
                float floor = math.lerp(caves.CarverFloor.x, caves.CarverFloor.y, r.NextFloat());
                int tunnels = 1;
                float roomScale = 0f, roomRadius = 0f;
                bool room = r.NextInt(4) == 0;
                if (room){
                    roomScale = math.lerp(caves.CarverRoomYScale.x, caves.CarverRoomYScale.y, r.NextFloat());
                    roomRadius = 1.5f + 1f + r.NextFloat() * 6f;
                    tunnels += r.NextInt(4);
                }

                bool inside = math.lengthsq(p.xz - near) <= reach * reach && gate.Open(p);
                if (inside){
                    replayed++;
                    if (room) sink.Carve(p + new float3(1f, 0f, 0f), roomRadius, roomRadius * roomScale, floor);
                }

                for (int j = 0; j < tunnels; j++){
                    Leg leg = new(){ Yaw = r.NextFloat() * (2f * math.PI), Pitch = (r.NextFloat() - .5f) * .25f, Thickness = Thickness(ref r), P = p };
                    int steps = range - r.NextInt(range / 4);
                    leg.Seed = r.NextUInt();
                    if (!inside) continue;
                    if (Walk(leg, steps, hMul, vMul, floor, ref sink, out Leg left, out Leg right)){
                        Walk(left, steps, hMul, vMul, floor, ref sink, out _, out _);
                        Walk(right, steps, hMul, vMul, floor, ref sink, out _, out _);
                    }
                }
            }

            return replayed;
        }

        /// <summary>A tunnel's thickness: 2a + b, and one in ten times widened by up to four times.</summary>
        private static float Thickness(ref Random r){
            float f = r.NextFloat() * 2f + r.NextFloat();
            if (r.NextInt(10) == 0) f *= r.NextFloat() * r.NextFloat() * 3f + 1f;
            return f;
        }

        /// <summary>
        ///     Walks one tunnel from step <see cref="Leg.From" /> to <paramref name="steps" />: each step moves one block along
        ///     the yaw and pitch, the pitch decays (slower on a steep tunnel), and both take a push that carries over. Three
        ///     steps in four carve. A tunnel thicker than 1 splits at a random step into two branches at right angles.
        /// </summary>
        /// <returns>True when it split; <paramref name="left" /> and <paramref name="right" /> are the branches then.</returns>
        private static bool Walk<TSink>(in Leg leg, int steps, float hMul, float vMul, float floor, ref TSink sink, out Leg left, out Leg right)
            where TSink : struct, ISink{
            left = right = default;
            Random r = new(leg.Seed | 1u);
            int split = r.NextInt(math.max(1, steps / 2)) + steps / 4;
            bool steep = r.NextInt(6) == 0;
            float yaw = leg.Yaw, pitch = leg.Pitch, yawMod = 0f, pitchMod = 0f;
            float3 p = leg.P;
            for (int k = leg.From; k < steps; k++){
                float hr = 1.5f + Sin(math.PI * k / steps) * leg.Thickness;
                float sy = Sin(yaw), cy = Sin(yaw + HalfPi), sp = Sin(pitch), cp = Sin(pitch + HalfPi);
                p += new float3(cy * cp, sp, sy * cp);
                pitch *= steep ? .92f : .7f;
                pitch += pitchMod * .1f;
                yaw += yawMod * .1f;
                pitchMod *= .9f;
                yawMod *= .75f;
                pitchMod += (r.NextFloat() - r.NextFloat()) * r.NextFloat() * 2f;
                yawMod += (r.NextFloat() - r.NextFloat()) * r.NextFloat() * 4f;
                if (k == split && leg.Thickness > 1f){
                    left = new Leg{ Seed = r.NextUInt(), P = p, Thickness = r.NextFloat() * .5f + .5f, Yaw = yaw - math.PI * .5f, Pitch = pitch / 3f, From = k };
                    right = new Leg{ Seed = r.NextUInt(), P = p, Thickness = r.NextFloat() * .5f + .5f, Yaw = yaw + math.PI * .5f, Pitch = pitch / 3f, From = k };
                    return true;
                }

                if (r.NextInt(4) == 0) continue;
                if (!sink.Reaches(p, k, steps, (1.5f + leg.Thickness) * hMul)) return false;
                sink.Carve(p, hr * hMul, hr * vMul, floor);
            }

            return false;
        }

        /// <summary>
        ///     sin x from add, mul and floor only, so a replay gives the same bits on every machine: x is folded into
        ///     −π/2…π/2 and the Taylor series runs to x⁹ (error under 1e-5 for |x| up to 40).
        /// </summary>
        public static float Sin(float x){
            x -= TwoPi * math.floor(x * (1f / TwoPi) + .5f);
            if (x > HalfPi) x = math.PI - x;
            else if (x < -HalfPi) x = -math.PI - x;
            float x2 = x * x;
            return x * (1f + x2 * (-1f / 6f + x2 * (1f / 120f + x2 * (-1f / 5040f + x2 * (1f / 362880f)))));
        }
    }
}
