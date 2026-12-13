using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Graph{
    /// <summary>
    ///     The interval interpreter: runs a program on intervals instead of values, one interval per lane, with the
    ///     rules of <see cref="GraphBoundsJob" /> on compiled instructions. Each lane's result contains every value
    ///     the program gives for inputs inside the lane's input intervals, so a lower bound above 0 proves that no
    ///     voxel of a block carves (§5.4, the tunnel cell test generalised to every cave term). Lows and highs are two
    ///     register files laid out as <see cref="GraphInterpreter" />'s; the caller fills rows 0…2 (x, y, z) and the
    ///     input rows. Every result except a constant's is widened by <see cref="GraphLimits.BoundsMargin" /> ·
    ///     max(1, |bound|), so rounding in the value programs never leaves the interval. Only called from Burst jobs.
    /// </summary>
    internal static unsafe class GraphIntervals{
        private const int Lanes = GraphLimits.MaxLanes;

        /// <summary>
        ///     Runs <paramref name="program" /> on the first <paramref name="lanes" /> lanes. When
        ///     <paramref name="watch" /> is given, the low row of instruction <c>watch[t]</c> (relative to the
        ///     program's start, ascending) is copied to <c>watched + t · Lanes</c> right after it runs, before a later
        ///     instruction can reuse its register.
        /// </summary>
        public static void Run(in GraphProgram program, GraphInstruction* instructions, NoiseEntry* entries, NoiseOctave* octaves, SplinePoint* points,
            float* lo, float* hi, int lanes, int* watch, int watchCount, float* watched){
            int quads = (lanes + 3) >> 2;
            GraphInstruction* code = instructions + program.InstructionStart;
            int next = 0;
            for (int i = 0; i < program.InstructionCount; i++){
                GraphInstruction ins = code[i];
                float4* dl = (float4*)(lo + ins.Dst * Lanes);
                float4* dh = (float4*)(hi + ins.Dst * Lanes);
                float4* al = (float4*)(lo + ins.A * Lanes);
                float4* ah = (float4*)(hi + ins.A * Lanes);
                float4* bl = (float4*)(lo + ins.B * Lanes);
                float4* bh = (float4*)(hi + ins.B * Lanes);
                float4* cl = (float4*)(lo + ins.C * Lanes);
                float4* ch = (float4*)(hi + ins.C * Lanes);
                float k = ins.P0;
                bool widen = true;

                switch (ins.Op){
                    case GraphOp.Const:
                        for (int q = 0; q < quads; q++) dl[q] = dh[q] = k;
                        widen = false;
                        break;
                    case GraphOp.Noise:{
                        NoiseEntry e = entries[ins.Aux];
                        float l = 0f, h = 0f;
                        for (int o = 0; o < e.OctaveCount; o++){
                            float amp = octaves[e.OctaveStart + o].Amplitude;
                            if (e.Mode == NoiseMode.Ridged){
                                l += math.min(0f, amp);
                                h += math.max(0f, amp);
                            }
                            else{
                                l -= math.abs(amp);
                                h += math.abs(amp);
                            }
                        }

                        for (int q = 0; q < quads; q++){
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    }
                    case GraphOp.Add:
                        for (int q = 0; q < quads; q++){
                            float4 l = al[q] + bl[q], h = ah[q] + bh[q];
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.Sub:
                        for (int q = 0; q < quads; q++){
                            float4 l = al[q] - bh[q], h = ah[q] - bl[q];
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.Mul:
                        for (int q = 0; q < quads; q++){
                            float4 p0 = al[q] * bl[q], p1 = al[q] * bh[q], p2 = ah[q] * bl[q], p3 = ah[q] * bh[q];
                            dl[q] = math.min(math.min(p0, p1), math.min(p2, p3));
                            dh[q] = math.max(math.max(p0, p1), math.max(p2, p3));
                        }

                        break;
                    case GraphOp.Min:
                        for (int q = 0; q < quads; q++){
                            float4 l = math.min(al[q], bl[q]), h = math.min(ah[q], bh[q]);
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.Max:
                        for (int q = 0; q < quads; q++){
                            float4 l = math.max(al[q], bl[q]), h = math.max(ah[q], bh[q]);
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.AddK:
                        for (int q = 0; q < quads; q++){
                            float4 l = al[q] + k, h = ah[q] + k;
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.SubK:
                        for (int q = 0; q < quads; q++){
                            float4 l = al[q] - k, h = ah[q] - k;
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.KSub:
                        for (int q = 0; q < quads; q++){
                            float4 l = k - ah[q], h = k - al[q];
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.MulK:
                        for (int q = 0; q < quads; q++){
                            float4 p0 = al[q] * k, p1 = ah[q] * k;
                            dl[q] = math.min(p0, p1);
                            dh[q] = math.max(p0, p1);
                        }

                        break;
                    case GraphOp.MinK:
                        for (int q = 0; q < quads; q++){
                            float4 l = math.min(al[q], k), h = math.min(ah[q], k);
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.MaxK:
                        for (int q = 0; q < quads; q++){
                            float4 l = math.max(al[q], k), h = math.max(ah[q], k);
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.Abs:
                        for (int q = 0; q < quads; q++){
                            float4 l = al[q], h = ah[q];
                            float4 m = math.max(-l, h);
                            dl[q] = math.select(math.select(float4.zero, -h, h <= 0f), l, l >= 0f);
                            dh[q] = math.select(math.select(m, -l, h <= 0f), h, l >= 0f);
                        }

                        break;
                    case GraphOp.Neg:
                        for (int q = 0; q < quads; q++){
                            float4 l = -ah[q], h = -al[q];
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.Square:
                        for (int q = 0; q < quads; q++){
                            float4 l = al[q], h = ah[q];
                            float4 l2 = l * l, h2 = h * h;
                            dl[q] = math.select(math.select(float4.zero, h2, h <= 0f), l2, l >= 0f);
                            dh[q] = math.max(l2, h2);
                        }

                        break;
                    case GraphOp.Cube:
                    case GraphOp.HalfNegative:
                    case GraphOp.QuarterNegative:
                    case GraphOp.SoftClamp:
                    case GraphOp.Clamp:
                    case GraphOp.Smoothstep:
                    case GraphOp.ClampedMap:
                        // Monotone in A (smoothstep and clamped maps may be decreasing): the ends map to the ends.
                        for (int q = 0; q < quads; q++){
                            float4 l = GraphKernels.Apply(ins.Op, al[q], 0f, 0f, ins.P0, ins.P1, ins.P2, ins.P3);
                            float4 h = GraphKernels.Apply(ins.Op, ah[q], 0f, 0f, ins.P0, ins.P1, ins.P2, ins.P3);
                            dl[q] = math.min(l, h);
                            dh[q] = math.max(l, h);
                        }

                        break;
                    case GraphOp.Lerp:
                        // b + t (c − b) is linear in each of t, b and c: the extremes lie on the corners of the box.
                        for (int q = 0; q < quads; q++){
                            float4 l = float.PositiveInfinity, h = float.NegativeInfinity;
                            for (int corner = 0; corner < 8; corner++){
                                float4 t = (corner & 1) == 0 ? al[q] : ah[q];
                                float4 b = (corner & 2) == 0 ? bl[q] : bh[q];
                                float4 c = (corner & 4) == 0 ? cl[q] : ch[q];
                                float4 v = GraphKernels.Lerp(t, b, c);
                                l = math.min(l, v);
                                h = math.max(h, v);
                            }

                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    case GraphOp.RangeChoice:
                        for (int q = 0; q < quads; q++){
                            float4 l = al[q], h = ah[q];
                            bool4 inside = (l >= k) & (h < ins.P1);
                            bool4 outside = (h < k) | (l >= ins.P1);
                            float4 bothLo = math.min(bl[q], cl[q]), bothHi = math.max(bh[q], ch[q]);
                            float4 rl = math.select(math.select(bothLo, cl[q], outside), bl[q], inside);
                            float4 rh = math.select(math.select(bothHi, ch[q], outside), bh[q], inside);
                            dl[q] = rl;
                            dh[q] = rh;
                        }

                        break;
                    case GraphOp.Spline:
                        Spline(ins, points, lo, hi, dl, dh, al, ah, lanes);
                        break;
                    case GraphOp.Input:{
                        // Input instructions run only in lattice programs; their values reach a voxel program as lattice inputs.
                        GraphBounds channel = GraphInputs.Bounds(ins.Aux);
                        for (int q = 0; q < quads; q++){
                            dl[q] = channel.Min;
                            dh[q] = channel.Max;
                        }

                        break;
                    }
                    case GraphOp.Marker:
                        for (int q = 0; q < quads; q++){
                            float4 l = al[q], h = ah[q];
                            dl[q] = l;
                            dh[q] = h;
                        }

                        break;
                    default:
                        for (int q = 0; q < quads; q++){
                            dl[q] = float.NegativeInfinity;
                            dh[q] = float.PositiveInfinity;
                        }

                        widen = false;
                        break;
                }

                if (widen)
                    for (int q = 0; q < quads; q++){
                        float4 l = dl[q], h = dh[q];
                        float4 m = GraphLimits.BoundsMargin * math.max(1f, math.max(math.abs(l), math.abs(h)));
                        dl[q] = l - m;
                        dh[q] = h + m;
                    }

                while (next < watchCount && watch[next] == i){
                    float4* to = (float4*)(watched + next * Lanes);
                    for (int q = 0; q < quads; q++) to[q] = dl[q];
                    next++;
                }
            }
        }

        /// <summary>
        ///     Hull of the point values of every segment the coordinate's interval reaches (per lane). A cubic segment adds
        ///     its overshoot: the Hermite terms t (1 − t)² ≤ 4/27 and t² (1 − t) ≤ 4/27 times span · derivative; linear and
        ///     monotone segments stay inside the hull of their two values.
        /// </summary>
        private static void Spline(in GraphInstruction ins, SplinePoint* points, float* lo, float* hi, float4* dl, float4* dh, float4* al, float4* ah, int lanes){
            SplinePoint* p = points + ins.Aux;
            int count = ins.B;
            int mode = ins.C;
            float* rl = (float*)dl, rh = (float*)dh, cl = (float*)al, chi = (float*)ah;
            int padded = (lanes + 3) & ~3;
            for (int lane = 0; lane < padded; lane++){
                float c0 = cl[lane], c1 = chi[lane];
                float l = float.PositiveInfinity, h = float.NegativeInfinity;
                if (count == 1 || c0 < p[0].Location){
                    Value(p[0], lo, hi, lane, out float vl, out float vh);
                    l = math.min(l, vl);
                    h = math.max(h, vh);
                }

                if (c1 >= p[count - 1].Location){
                    Value(p[count - 1], lo, hi, lane, out float vl, out float vh);
                    l = math.min(l, vl);
                    h = math.max(h, vh);
                }

                for (int s = 0; s < count - 1; s++){
                    if (c1 < p[s].Location || c0 >= p[s + 1].Location) continue;
                    Value(p[s], lo, hi, lane, out float l0, out float h0);
                    Value(p[s + 1], lo, hi, lane, out float l1, out float h1);
                    float segLo = math.min(l0, l1), segHi = math.max(h0, h1);
                    if (mode == SplineMode.Cubic){
                        float o = 4f / 27f * p[s].Span;
                        float a = o * p[s].Derivative, b = -o * p[s + 1].Derivative;
                        segLo += math.min(0f, a) + math.min(0f, b);
                        segHi += math.max(0f, a) + math.max(0f, b);
                    }

                    l = math.min(l, segLo);
                    h = math.max(h, segHi);
                }

                rl[lane] = l;
                rh[lane] = h;
            }
        }

        private static void Value(in SplinePoint p, float* lo, float* hi, int lane, out float l, out float h){
            if (p.Value >= 0){
                l = lo[p.Value * Lanes + lane];
                h = hi[p.Value * Lanes + lane];
            }
            else l = h = p.Constant;
        }
    }
}
