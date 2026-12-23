using System;
using System.Runtime.CompilerServices;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>The voxels of the volcanoes' surface dress (<see cref="VolcanoDress" />) as the job reads them; 0: that part is off.</summary>
    public struct VolcanoDressConfig{
        public ushort Scoria, Magma, Glow, Columns;

        /// <summary>The dark scoria of the cinder cones' flanks and the banks; the red one without it.</summary>
        public ushort DarkScoria;

        public readonly bool Any => Scoria != 0 || Magma != 0 || Glow != 0 || Columns != 0;

        /// <summary>The dress of <paramref name="s" />; empty without the cone rock, which it is written over, or without <paramref name="voxelId" />.</summary>
        public static VolcanoDressConfig Create(VolcanoBodySettings s, Func<VoxelAsset, ushort> voxelId){
            if (s == null || voxelId == null || !s.Rock) return default;
            ushort Id(VoxelAsset v){
                return v ? voxelId(v) : (ushort)0;
            }

            VolcanoDressConfig d = new(){ Scoria = Id(s.Scoria), DarkScoria = Id(s.DarkScoria), Magma = Id(s.Magma), Glow = Id(s.Glow), Columns = Id(s.Columns) };
            if (d.DarkScoria == 0) d.DarkScoria = d.Scoria;
            return d;
        }
    }

    /// <summary>
    ///     The volcanic dress (§10.18), after the cone rock: cinder cones of scoria, magma and glowing crust
    ///     round the lava of the active volcanoes, flows that cool from lava to black rock, a crust round the magma
    ///     chamber and the active pipe, plugs of basalt columns, and cliffs of basalt columns on the rocky headlands of the
    ///     warm sea islands, with a few low steps in the water before them. Only the headlands' columns change the ground,
    ///     and only upward.
    ///     <para>
    ///         Two glow levels by the distance to the lava: magma right at it, glowing crust in patches a little farther off,
    ///         then the plain rock. A dormant or extinct volcano has no open lava and no glow above the ground; a dormant one's chamber still has its crust.
    ///     </para>
    ///     <para>
    ///         Everything reads the world position, the chunk's feature list and its own column, so chunks agree at their
    ///         borders. The flora ring decides its plants from the feature list alone, so where the dress must stay bare
    ///         <see cref="CinderBare" /> and <see cref="FieldBare" /> say so from the feature too.
    ///     </para>
    /// </summary>
    public static unsafe class VolcanoDress{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        // ---- Cinder cones -----------------------------------------------------------------------------------------------

        /// <summary>How far out the scoria covers a cinder cone, in shares of its radius, by the volcano's activity (extinct, dormant, active).</summary>
        public const float CoverExtinct = .5f, CoverDormant = .7f, CoverActive = .74f;

        /// <summary>The cover's edge: ± half of these shares of the radius, in lobes of <see cref="LobeSpan" /> and frays of <see cref="FraySpan" /> blocks.</summary>
        public const float CoverLobe = .36f, CoverFray = .1f, LobeSpan = 11f, FraySpan = 6f;

        /// <summary>The scoria's least depth.</summary>
        public const int ScoriaDepth = 3;

        /// <summary>
        ///     The lanes of black basalt that run down the red cone, no two alike: two, or with <see cref="LaneThird" /> three, turned
        ///     off their even places by a tangent up to <see cref="LaneTurn" />, half <see cref="LaneThin" />…<see cref="LaneWide" />
        ///     of the cone's radius wide at its foot. The first starts on the top, the others <see cref="LaneStartMin" />…
        ///     <see cref="LaneStartMax" /> of the radius down from it, so that no two meet up there. They bend by up to
        ///     <see cref="LaneBend" /> of the way down, and their edges are ragged.
        /// </summary>
        public const float LaneThird = .5f, LaneTurn = .4f, LaneThin = .08f, LaneWide = .2f, LaneStartMin = .22f, LaneStartMax = .34f, LaneBend = .2f;

        /// <summary>The red cap on a cinder cone's dark flanks: out to this share of its radius, ± half of <see cref="CapSwing" /> in lobes.</summary>
        public const float Cap = .3f, CapSwing = .3f;

        // ---- Lava ------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     The magma reaches a noise-drawn distance of <see cref="MagmaMin" />…<see cref="MagmaMax" /> blocks from the lava
        ///     (under 0: a gap in the rim), the glowing crust in patches out to <see cref="GlowReach" />, thinning outward.
        ///     A block of height counts <see cref="Rise" /> of a block of distance.
        /// </summary>
        public const float MagmaMin = -1.4f, MagmaMax = 3.4f, GlowReach = 5.5f, Rise = .6f, MagmaSpan = 3.1f, GlowSpan = 3.4f;

        /// <summary>The noise a glow patch needs right at the lava and at <see cref="GlowReach" />.</summary>
        public const float GlowNear = .36f, GlowFar = .74f;

        /// <summary>The plain rock round a volcano's lava lake, past the glow: out to a noise-drawn distance from the lava, over the pale ash. A shield has no ash there.</summary>
        public const float MarginMin = 4.5f, MarginMax = 9f;

        /// <summary>The channel's banks: their width swings with the noise, in bulges this long; scoria over this noise.</summary>
        public const float BankMin = 2.5f, BankMax = 8.5f, BankSpan = 7f, BankScoria = .55f, FlowScoriaSpan = 5.5f;

        /// <summary>The hot edge of the open channel: this share of the columns so near the lava is magma or glowing crust.</summary>
        public const float EdgeReach = 2f, EdgeShare = .92f;

        /// <summary>
        ///     A flow cools downhill: a length of the open lava counts this many blocks of distance from it, on the volcano and on
        ///     the island's short flow, so magma follows on the lava's end, then glowing crust, then black rock.
        /// </summary>
        public const float CoolChannel = 9f, CoolFlow = 4f;

        /// <summary>
        ///     A cave that opens at the channel ends this many blocks under the ground, on the open lava and right beside it: the lava with
        ///     a few blocks of rock under it, enough where the ground steps down to the next column's lava.
        /// </summary>
        public const int SealDepth = 5;

        /// <summary>The surface rules' lava lies this deep in the middle of the channel and at its edge, the middle out to this share of its half width.</summary>
        private const int LavaDeep = 3, LavaShallow = 2;

        private const float LavaCore = .5f;

        /// <summary>That distance swings by this share either way, in patches this long, so that magma and crust mix and lie in no bands.</summary>
        private const float CoolSwing = .6f, CoolSpan = 2.7f;

        /// <summary>
        ///     The cooled flow's half width at the lava's end and at its own, frayed by half of <see cref="TongueFray" /> either way
        ///     in bulges of <see cref="TongueSpan" /> blocks. It is this deep, so that no pale ash shows in its steps.
        /// </summary>
        public const float TongueFrom = 3f, TongueTo = 5.5f, TongueFray = 3f, TongueSpan = 5f, TongueReach = TongueTo + TongueFray / 2f;

        /// <summary>Before the end of an arm at rising land its crust cools within so many blocks.</summary>
        private const float StopCool = 10f;

        /// <summary>The ground belongs to other land from this many blocks over the cone on, wholly at twice as many.</summary>
        private const float OtherLand = 5f;

        public const int TongueDepth = 3;

        // ---- The crust underground --------------------------------------------------------------------------------------

        /// <summary>
        ///     The crust round the magma chamber and the active pipe: magma and glowing crust mixed over the first blocks from the lava,
        ///     <see cref="CrustHotMin" />…<see cref="CrustHotMax" /> by a noise, then basalt with single obsidian blocks out to
        ///     <see cref="CrustMin" />…<see cref="CrustMax" />. The pipe's is thinner by <see cref="CrustPipe" />.
        /// </summary>
        public const float CrustHotMin = 1.2f, CrustHotMax = 3.2f, CrustMin = 3f, CrustMax = 5.4f, CrustPipe = .85f, CrustObsidian = .08f;

        /// <summary>The noise that mixes magma and glowing crust and the one that swings the crust's thickness: their wavelengths.</summary>
        private const float CrustMix = 3.5f, CrustSwing = 7f;

        // ---- Columns ----------------------------------------------------------------------------------------------------

        /// <summary>How far under its base a plug's columns begin.</summary>
        public const int PlugColumnRoot = 2;

        /// <summary>The flow runs into the sea down to a noise-drawn depth of these, in tongues this long.</summary>
        public const float FlowEndMin = 3f, FlowEndMax = 11f, FlowEndSpan = 6f;

        /// <summary>From so many blocks over the water down, the flow is plain black basalt.</summary>
        public const int FlowPlain = 5;

        /// <summary>
        ///     The bare basalt of a rocky headland turns to columns where the headland is at least this strong, out to this many
        ///     blocks off the coast, where its top lies this far over or under the sea, this deep.
        /// </summary>
        public const float CoastCrag = .25f, CoastOut = 23f;

        public const int CoastAbove = 14, CoastBelow = 12, CoastDepth = 8;

        /// <summary>
        ///     Under this temperature an island is cold, as the surface rules have it (island_black_sand, island_cold_snow), and has
        ///     no basalt columns; over <see cref="ColdFade" /> more they thin out toward it.
        /// </summary>
        public const float Cold = -.05f, ColdFade = .03f;

        /// <summary>
        ///     The columns of a rocky headland, in stretched blocks off its coast: how far their steps go out to sea, most of it
        ///     under water, and how far they reach up the land, on a small island the <see cref="Small" /> share of it. Both swing by ±
        ///     <see cref="RimSwing" />. A block is up to two stretched ones, and the water begins some seven of them off the coast.
        /// </summary>
        public const float FieldLength = 23f, FieldInland = 11f, Small = .6f, RimSwing = .35f;

        /// <summary>The columns' cells: one jittered point per square of this side; a cell shares one top.</summary>
        public const float Cell = 2.8f;

        /// <summary>
        ///     The cliff: the least height of its front over the water's top voxel, the swing of its cells, and the first
        ///     blocks off the coast that still belong to it. Before it the steps fall from <see cref="StepTop" /> to
        ///     <see cref="StepEnd" /> at the sea rim, about where the sea floor (<see cref="IslandShapes.SubSlope" />) lies, and
        ///     follow the floor where it lies higher or lower (<see cref="SeaProud" />).
        /// </summary>
        public const float CliffLeast = 1.5f, CliffSwing = 1.6f, CliffFront = 1f, StepTop = 2f, StepEnd = -8f;

        /// <summary>
        ///     Under the sea a cell stands one to this many blocks out of the floor, one at the sea rim, and no higher than
        ///     <see cref="SeaRise" /> at the shore and <see cref="SeaRiseEnd" /> at the rim: the field goes down with the floor.
        /// </summary>
        public const float SeaProud = 3f, SeaRise = 8f, SeaRiseEnd = 2f;

        /// <summary>No column stands higher out of the land than this: the cliff's front closes the slope of the shore under it.</summary>
        public const int FieldRise = 7;

        /// <summary>
        ///     Between these strengths of the headland (<see cref="IslandCoast.Distance" />) the columns set in. A cell stands where
        ///     its strength, swung by the clumps' noise and its own roll, is over <see cref="FieldKeep" />.
        /// </summary>
        private const float FieldFrom = .2f, FieldWhole = .75f, ClumpSwing = .6f, CellSwing = .3f, FieldKeep = .34f;

        /// <summary>A cell with less strength than this over the least is worn down to a stub: its columns within the first distance of its point at none, the second at this one.</summary>
        private const float StubFrom = .2f, StubReach = .9f, StubFull = 2.6f;

        /// <summary>The share of the cells that stand a block out of the ground on the land.</summary>
        private const float FieldProud = .3f;

        /// <summary>The plants keep this far off a field's columns.</summary>
        private const int FieldMargin = 1;

        // ---- The pass ---------------------------------------------------------------------------------------------------

        /// <summary>Writes the dress; returns the first y over everything written, at least <paramref name="airFrom" />.</summary>
        public static int Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b, int airFrom){
            VolcanoDressConfig dress = cfg.VolcanoDress;
            b.AnyRaised = 0;
            if (b.FeatureNodes == 0 || !dress.Any || !cfg.VolcanoBody.On) return airFrom;
            Context k = new(){
                To = (ushort*)voxels.GetUnsafePtr(), Origin = origin, Seed = cfg.Seed, Dress = dress, Body = cfg.VolcanoBody,
                Ground = cfg.PlantGround.IsCreated ? (byte*)cfg.PlantGround.GetUnsafeReadOnlyPtr() : null,
                Grounds = cfg.PlantGround.IsCreated ? cfg.PlantGround.Length : 0, High = airFrom, TemperatureSlot = cfg.SurfaceRules.TemperatureSlot,
                Lava = cfg.Caves.LavaVoxel
            };
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (f.ShapeRadius <= 0) continue;
                switch ((FeatureShape)b.FeatureTypes[f.Type].Shape){
                    case FeatureShape.Volcano:
                        if (f.IsMember) Cinder(ref k, ref b, f);
                        else if (f.Fluid == (byte)LocalFluidKind.Lava){
                            LavaLake(ref k, ref b, f, false);
                            Channel(ref k, ref b, f);
                        }

                        if (!f.IsMember && VolcanoUnderground.HasChamber(f)) Crust(ref k, ref b, f);

                        break;
                    case FeatureShape.Plug:
                        Plug(ref k, ref b, f);
                        break;
                    case FeatureShape.Hotspot:
                        if (f.Variant == IslandShapes.Guyot) break;
                        if (f.Fluid == (byte)LocalFluidKind.Lava) Flow(ref k, ref b, f);
                        Coast(ref k, ref b, f);
                        if (f.Fluid == (byte)LocalFluidKind.Lava){
                            // Round the lake the rim's heat covers the start of the flow.
                            k.OverFlow = true;
                            LavaLake(ref k, ref b, f, true);
                            k.OverFlow = false;
                        }

                        break;
                }
            }

            return k.High;
        }

        /// <summary>What every part reads and writes.</summary>
        private struct Context{
            public ushort* To;
            public int2 Origin;
            public uint Seed;
            public VolcanoDressConfig Dress;
            public VolcanoBodyConfig Body;
            public byte* Ground;
            public int Grounds, High;
            public int TemperatureSlot;
            public ushort Lava;

            /// <summary>Whether the dress may cover the scoria and glowing crust it wrote itself.</summary>
            public bool OverFlow;

            /// <summary>The chunk's columns within <paramref name="reach" /> of <paramref name="centre" />, as a box; false when none.</summary>
            public readonly bool Box(int2 centre, float reach, out int2 lo, out int2 hi){
                int r = (int)math.ceil(reach);
                lo = math.max(centre - r - Origin, 0);
                hi = math.min(centre + r - Origin, N - 1);
                return math.all(lo <= hi);
            }

            /// <summary>Whether the dress may take voxel <paramref name="v" />: the volcano's rock and its dress, foreign rock (the ice of the strata too, <see cref="VolcanoBodyConfig.Foreign" />), soil and sand; never snow or a fluid.</summary>
            public readonly bool Takes(ushort v){
                if (v == 0) return false;
                if (v == Body.Rock || v == Body.FootRock || v == Body.Ash || v == Body.Obsidian || v == Body.Sulfur) return true;
                if (v < Body.Foreign.Length && Body.Foreign[v] != 0) return true;
                if (OverFlow && (v == Dress.Scoria || v == Dress.DarkScoria || v == Dress.Glow)) return true;
                return Loose(v);
            }

            /// <summary>Whether voxel <paramref name="v" /> is soil or sand.</summary>
            public readonly bool Loose(ushort v){
                return v < Grounds && (Ground[v] == (byte)VoxelPlantGround.Soil || Ground[v] == (byte)VoxelPlantGround.Sand);
            }

            /// <summary>Writes lava rock <paramref name="block" /> over the solid voxels from <paramref name="from" /> up to <paramref name="to" />, black sand and gravel too.</summary>
            public readonly void Pour(int c, byte* solid, int from, int to, ushort block){
                if (block == 0) return;
                ushort* column = To + c * H;
                for (int y = math.max(1, from); y <= to; y++)
                    if (solid[y] == 1 && (Takes(column[y]) || (column[y] < Grounds && Ground[column[y]] == (byte)VoxelPlantGround.Rock))) column[y] = block;
            }

            /// <summary>Writes <paramref name="block" /> over the solid voxels the dress takes from <paramref name="from" /> up to <paramref name="to" />.</summary>
            public readonly void Fill(int c, byte* solid, int from, int to, ushort block){
                if (block == 0) return;
                ushort* column = To + c * H;
                for (int y = math.max(1, from); y <= to; y++)
                    if (solid[y] == 1 && Takes(column[y])) column[y] = block;
            }
        }

        // ---- Cinder cones -----------------------------------------------------------------------------------------------

        /// <summary>How far out the scoria covers cinder cone <paramref name="f" />, in shares of its radius.</summary>
        private static float Cover(in Feature f){
            return f.Activity == VolcanoShapes.Active ? CoverActive : f.Activity == VolcanoShapes.Dormant ? CoverDormant : CoverExtinct;
        }

        /// <summary>Whether cinder cone <paramref name="f" /> is bare at (<paramref name="dx" />, <paramref name="dz" />) from its centre: a ragged disc, less of it on a quiet volcano.</summary>
        public static bool CinderBare(in Feature f, float dx, float dz){
            float cover = Cover(f);
            float t = math.sqrt(dx * dx + dz * dz) / f.ShapeRadius, most = (CoverLobe + CoverFray) / 2f;
            if (t <= cover - most) return true;
            if (t >= math.min(1f, cover + most)) return false;
            // By the direction alone, so that no hole opens in the cover.
            float2 rim = new float2(dx, dz) * (cover / t);
            t += CoverLobe * (Value(rim.x / LobeSpan, rim.y / LobeSpan, f.Hash, HashSalts.VolcanoDress) - .5f);
            t += CoverFray * (Value(rim.x / FraySpan, rim.y / FraySpan, f.Hash, HashSalts.VolcanoDress + 1u) - .5f);
            return t < cover;
        }

        /// <summary>
        ///     The skin of cinder cone <paramref name="f" /> at (<paramref name="dx" />, <paramref name="dz" />) from its centre: dark
        ///     scoria under a red cap, and a few broad lanes of black basalt that run down from its top.
        /// </summary>
        private static ushort Skin(in Context k, in Feature f, float dx, float dz){
            const uint salt = HashSalts.VolcanoDress + 2u;
            int lanes = Hash.Hash01(0, 0, f.Hash, salt) < LaneThird ? 3 : 2;
            float2 first = new float2(Hash.Hash01(0, 1, f.Hash, salt), Hash.Hash01(0, 2, f.Hash, salt)) - .5f;
            first = math.lengthsq(first) < 1e-4f ? new float2(1f, 0f) : math.normalize(first);
            float rough = Value(dx / 5f, dz / 5f, f.Hash, HashSalts.VolcanoDress + 14u) - .5f;
            for (int i = 0; i < lanes; i++){
                // A third of a turn on from the lane before, and off that by its own tangent.
                float2 u = i == 0 ? first : new float2(-.5f * first.x - (i == 1 ? .8660254f : -.8660254f) * first.y, (i == 1 ? .8660254f : -.8660254f) * first.x - .5f * first.y);
                float turn = LaneTurn * (2f * Hash.Hash01(i, 3, f.Hash, salt) - 1f);
                u = math.normalize(new float2(u.x - turn * u.y, u.y + turn * u.x));
                float along = u.x * dx + u.y * dz, start = i == 0 ? 0f : f.ShapeRadius * math.lerp(LaneStartMin, LaneStartMax, Hash.Hash01(i, 4, f.Hash, salt));
                if (along <= start) continue;
                float bend = LaneBend * along * (2f * Value(along / 17f, i, f.Hash, HashSalts.VolcanoDress + 15u) - 1f);
                float half = f.ShapeRadius * math.lerp(LaneThin, LaneWide, Hash.Hash01(i, 5, f.Hash, salt)) * math.lerp(.4f, 1f, math.saturate(along / f.ShapeRadius));
                half *= math.sqrt(math.saturate((along - start) / 9f));
                if (math.abs(u.x * dz - u.y * dx - bend) < half + math.min(4f, half) * rough) return k.Body.Rock;
            }

            float cap = Cap + CapSwing * (Value(dx / LobeSpan, dz / LobeSpan, f.Hash, HashSalts.VolcanoDress + 17u) - .5f);
            return dx * dx + dz * dz < cap * cap * f.ShapeRadius * f.ShapeRadius ? k.Dress.Scoria : k.Dress.DarkScoria;
        }

        private static void Cinder(ref Context k, ref DensityChunkBuffers b, in Feature f){
            if (k.Dress.Scoria == 0 || !k.Box(f.Centre, f.ShapeRadius, out int2 lo, out int2 hi)) return;
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int c = x * N + z, surface = b.Heightmap[c], wx = k.Origin.x + x, wz = k.Origin.y + z;
                float dx = wx - f.Centre.x, dz = wz - f.Centre.y;
                if (surface < 1 || !CinderBare(f, dx, dz)) continue;
                byte* solid = b.Solid + c * H;
                float t = math.sqrt(dx * dx + dz * dz) / f.ShapeRadius;
                int depth = math.max(ScoriaDepth, (int)math.ceil(f.Top * (1f - t)));
                k.Fill(c, solid, surface - depth, surface, Skin(k, f, dx, dz));
            }
        }

        // ---- Lava -------------------------------------------------------------------------------------------------------

        /// <summary>
        ///     The glow at distance <paramref name="e" /> from the lava, at world column (<paramref name="x" />,
        ///     <paramref name="z" />): the magma voxel, the glowing crust's, or 0 for the plain rock.
        /// </summary>
        private static ushort Heat(in Context k, int x, int z, float e){
            if (e >= GlowReach) return 0;
            if (e < math.lerp(MagmaMin, MagmaMax, Value(x / MagmaSpan, z / MagmaSpan, k.Seed, HashSalts.VolcanoDress + 4u))) return k.Dress.Magma;
            float n = Value(x / GlowSpan, z / GlowSpan, k.Seed, HashSalts.VolcanoDress + 5u);
            return n > math.lerp(GlowNear, GlowFar, math.saturate(e / GlowReach)) ? k.Dress.Glow : (ushort)0;
        }

        /// <summary>
        ///     The radius at which the bowl of <paramref name="f" /> meets its lava's top, toward (<paramref name="dx" />,
        ///     <paramref name="dz" />): the bowl rises with (r / crater)² from its floor to its rim.
        /// </summary>
        public static float LavaEdge(in Feature f, float dx, float dz, float r, bool island){
            float rim = f.Top, floor = f.Top - f.Depth;
            if (!island){
                float along = r > 1e-3f ? (f.Dir.x * dx + f.Dir.y * dz) / r : 0f, a = math.saturate((along - .9f) / .1f);
                rim = VolcanoShapes.SmoothMin(f.Top - f.Notch * a * a * (3f - 2f * a), VolcanoShapes.SoftCap, VolcanoShapes.SoftCapK);
                floor = VolcanoShapes.SmoothMin(floor, VolcanoShapes.SoftCap, VolcanoShapes.SoftCapK);
            }

            return f.Crater * math.sqrt(math.saturate((f.Level - .5f - floor) / math.max(1f, rim - floor)));
        }

        private static void LavaLake(ref Context k, ref DensityChunkBuffers b, in Feature f, bool island){
            if (k.Dress.Magma == 0 && k.Dress.Glow == 0) return;
            float reach = f.Crater + MarginMax;
            if (f.Level < 1 || !k.Box(f.Centre, reach, out int2 lo, out int2 hi)) return;
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int c = x * N + z, surface = b.Heightmap[c], wx = k.Origin.x + x, wz = k.Origin.y + z;
                // Under the lake the bed stays as it is.
                if (surface < f.Level - 1) continue;
                float dx = wx - f.Centre.x, dz = wz - f.Centre.y, r = math.sqrt(dx * dx + dz * dz);
                if (r > reach) continue;
                float d = math.max(0f, r - LavaEdge(f, dx, dz, r, island));
                if (d >= (island ? GlowReach : MarginMax)) continue;
                float margin = island ? 0f : math.lerp(MarginMin, MarginMax, Value(wx / BankSpan, wz / BankSpan, k.Seed, HashSalts.VolcanoDress + 3u));
                byte* solid = b.Solid + c * H;
                for (int y = math.max(f.Level - 2, surface - 3); y <= surface; y++){
                    float up = Rise * math.max(0, y - (f.Level - 1)), e = math.sqrt(d * d + up * up);
                    ushort block = Heat(k, wx, wz, e);
                    k.Fill(c, solid, y, y, block == 0 && !island && e < margin ? k.Body.Rock : block);
                }
            }
        }

        /// <summary>
        ///     The lava flow of an active volcano: hot banks beside the open lava, magma and glowing crust between its last clots and
        ///     past them, and then a tongue of black rock down over the pale ash. The lava itself comes from the surface rules.
        /// </summary>
        private static void Channel(ref Context k, ref DensityChunkBuffers b, in Feature f){
            float length = VolcanoShapes.FlowLength(f), open = VolcanoShapes.ChannelShare * length, reach = (f.Crater + VolcanoShapes.Band + length) * 1.2f + VolcanoShapes.StemWiggle + VolcanoShapes.ArmWiggle;
            if (!k.Box(f.Centre, reach, out int2 lo, out int2 hi)) return;
            const float wide = VolcanoShapes.ChannelWide + BankMax;
            VolcanoShapes.LavaFlow flow = VolcanoShapes.LavaFlow.Find(b.LavaFlows, b.LavaFlowCount, f);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int c = x * N + z, surface = b.Heightmap[c], wx = k.Origin.x + x, wz = k.Origin.y + z;
                float dx = wx - f.Centre.x, dz = wz - f.Centre.y;
                if (surface < 1 || !VolcanoShapes.OnFlow(f, dx, dz, math.sqrt(dx * dx + dz * dz), wide, ref flow, out float t, out float s, out float half, out float left)) continue;
                byte* solid = b.Solid + c * H;
                float q = math.max(0f, t) / open, side = math.abs(s), d = math.max(0f, side - half);
                if (t < open + 2f && side < half + 2f) Seal(k, ref b, f, ref flow, x, z, surface);
                float bank = math.lerp(BankMin, BankMax, Value(wx / BankSpan, wz / BankSpan, k.Seed, HashSalts.VolcanoDress + 3u)) * math.saturate(2f * (1.1f - q));
                float tongue = 0f;
                if (q > VolcanoShapes.FlowBreak){
                    // The crust the lava sinks into, wider and more ragged down to its rounded end.
                    float down = (t - VolcanoShapes.FlowBreak * open) / (length - VolcanoShapes.FlowBreak * open);
                    tongue = math.lerp(half + 1f, math.lerp(TongueFrom, TongueTo, down), math.saturate(4f * down));
                    tongue += TongueFray * (Value(wx / TongueSpan, wz / TongueSpan, k.Seed, HashSalts.VolcanoDress + 18u) - .5f) * math.saturate(4f * down);
                    tongue *= math.sqrt(math.saturate((length - t) / TongueTo));
                }

                // Where rising land ends the arm, a rounded crust closes it off.
                if (left < TongueTo) tongue = math.max(tongue, half + 1f) * math.sqrt(left / TongueTo);

                // No single blocks at its ends.
                if (tongue < 1.5f) tongue = 0f;
                if (side < tongue){
                    // The cooled flow bridges a cave that cuts into it, but not a lava tube's mouth.
                    for (int y = math.max(1, surface - TongueDepth); y <= surface; y++){
                        if (solid[y] == 1 || LavaTubes.Contains(b.TubeSegments, b.TubeSegmentCount, wx, y, wz, surface)) continue;
                        b.TrackCarve(x, y, z, solid[y], 1);
                        solid[y] = 1;
                        k.To[c * H + y] = k.Body.Rock;
                    }

                    k.Pour(c, solid, surface - TongueDepth, surface, k.Body.Rock);
                }

                if (d > bank && side >= tongue) continue;
                float cool = CoolChannel * math.max(0f, q - 1f) * Cooling(k, wx, wz);
                cool += GlowReach * math.saturate(1f - left / StopCool);
                // Past the open lava the flow is cold and black where it lies on other land.
                if (q >= 1f) cool += GlowReach * math.saturate((VolcanoShapes.OverCone(f, dx, dz, math.sqrt(dx * dx + dz * dz), surface) - OtherLand) / OtherLand);
                if (cool >= GlowReach) continue;
                // A narrow bank cools within its width.
                float narrow = d > 0f && side >= tongue ? math.max(1f, .7f * GlowReach / bank) : 1f;
                ushort block = Heat(k, wx, wz, d * narrow + cool);
                // Right beside the open lava hardly a block stays cold, up the outlet's walls too.
                bool edge = q < 1f && d > 0f && d < EdgeReach;
                if (block == 0 && edge && Hash.Hash01(wx, wz, k.Seed, HashSalts.VolcanoDress + 24u) < EdgeShare) block = k.Dress.Glow;
                if (block == 0 && q < 1f && Value(wx / FlowScoriaSpan, wz / FlowScoriaSpan, k.Seed, HashSalts.VolcanoDress + 6u) > BankScoria) block = k.Dress.DarkScoria;
                k.Fill(c, solid, surface - (edge ? 3 : 1), surface, block);
            }
        }

        /// <summary>
        ///     Closes a cave that cuts into the open channel, in the column's top blocks, where the column or one beside it holds the
        ///     channel's lava: the lava back where the cave took it, rock under and beside it. The cave stays open below.
        /// </summary>
        private static void Seal(in Context k, ref DensityChunkBuffers b, in Feature f, ref VolcanoShapes.LavaFlow flow, int x, int z, int surface){
            int c = x * N + z, from = math.max(1, surface - SealDepth);
            byte* solid = b.Solid + c * H;
            bool any = false;
            for (int y = from; y <= surface; y++) any |= solid[y] != 1;
            if (!any) return;
            float dx = k.Origin.x + x - f.Centre.x, dz = k.Origin.y + z - f.Centre.y;
            float lava = OpenLava(f, dx, dz, ref flow);
            if (lava >= 1f && OpenLava(f, dx + 1f, dz, ref flow) >= 1f && OpenLava(f, dx - 1f, dz, ref flow) >= 1f && OpenLava(f, dx, dz + 1f, ref flow) >= 1f && OpenLava(f, dx, dz - 1f, ref flow) >= 1f) return;
            // Inside the crater under the lake lies its bed.
            bool bed = surface < f.Level - 1 && math.sqrt(dx * dx + dz * dz) <= VolcanoShapes.LakeRadius(f);
            int depth = lava >= 1f || bed ? 0 : lava <= LavaCore ? LavaDeep : LavaShallow;
            // Where the cave took the whole top, the rules laid lava on its floor.
            int floor = surface;
            while (floor > 0 && solid[floor] != 1) floor--;
            if (floor <= surface - depth && k.To[c * H + floor] == k.Lava) k.To[c * H + floor] = k.Body.Rock;
            for (int y = from; y <= surface; y++){
                if (solid[y] == 1) continue;
                b.TrackCarve(x, y, z, solid[y], 1);
                solid[y] = 1;
                k.To[c * H + y] = y > surface - depth ? k.Lava : k.Body.Rock;
            }
        }

        private static float OpenLava(in Feature f, float dx, float dz, ref VolcanoShapes.LavaFlow flow){
            return VolcanoShapes.OpenLava(f, dx, dz, math.sqrt(dx * dx + dz * dz), ref flow);
        }

        /// <summary>
        ///     The active shield's flow: a few blocks of open lava from the lake, magma and glowing crust right after them, then narrow
        ///     arms of black rock over the beach into the sea, ending in tongues on its floor.
        /// </summary>
        private static void Flow(ref Context k, ref DensityChunkBuffers b, in Feature f){
            float reach = IslandShapes.LiftEnd * f.ShapeRadius;
            if (!IslandShapes.HasFlow(f) || !k.Box(f.Centre, reach, out int2 lo, out int2 hi)) return;
            float open = IslandShapes.FlowLava(f);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int c = x * N + z, surface = b.Heightmap[c], wx = k.Origin.x + x, wz = k.Origin.y + z;
                float dx = wx - f.Centre.x, dz = wz - f.Centre.y, r = math.sqrt(dx * dx + dz * dz);
                if (r > reach || surface < 1) continue;
                float under = IslandShapes.Sea - 1f - surface;
                if (under > FlowEndMin && under > math.lerp(FlowEndMin, FlowEndMax, Value(wx / FlowEndSpan, wz / FlowEndSpan, k.Seed, HashSalts.VolcanoDress + 13u))) continue;
                float flow = IslandShapes.Flows(f, dx, dz, r, out float t);
                // The lava's hot edge, beside the flow too.
                float q = math.max(0f, t) / open, hot = IslandShapes.FlowStem * math.max(0f, flow - IslandShapes.LavaShare(math.min(q, 1f)));
                hot += CoolFlow * math.max(0f, q - 1f) * Cooling(k, wx, wz);
                if (flow >= 1f){
                    if (q < 1f && hot < GlowReach && under <= -FlowPlain) k.Fill(c, b.Solid + c * H, surface - 1, surface, Heat(k, wx, wz, hot));
                    continue;
                }

                k.Pour(c, b.Solid + c * H, surface - 3, surface, k.Body.Rock);
                if (under > -FlowPlain) continue;
                k.Fill(c, b.Solid + c * H, surface - 1, surface, Heat(k, wx, wz, hot));
            }
        }

        private static float Cooling(in Context k, int x, int z){
            return 1f - CoolSwing + 2f * CoolSwing * Value(x / CoolSpan, z / CoolSpan, k.Seed, HashSalts.VolcanoDress + 23u);
        }

        // ---- The crust underground --------------------------------------------------------------------------------------

        /// <summary>The crust round the chamber of volcano <paramref name="f" /> and, on an active one, round its pipe, in solid rock only: caves keep their walls' dress.</summary>
        private static void Crust(ref Context k, ref DensityChunkBuffers b, in Feature f){
            VolcanoUnderground.Chamber ch = VolcanoUnderground.ChamberOf(f);
            float a = ch.HalfWidth, h = ch.HalfHeight, ga = a + CrustMax, gh = h + CrustMax;
            if (!k.Box(f.Centre, ga + 1f, out int2 lo, out int2 hi)) return;
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int c = x * N + z, wx = k.Origin.x + x, wz = k.Origin.y + z;
                float dx = wx - f.Centre.x, dz = wz - f.Centre.y, d2 = dx * dx + dz * dz, outer = 1f - d2 / (ga * ga);
                if (outer <= 0f) continue;
                int up = (int)math.ceil(gh * math.sqrt(outer)), within = (int)math.floor(h * math.sqrt(math.max(0f, 1f - d2 / (a * a)))) - 1, mid = (int)math.floor(ch.Centre.y);
                float swing = Value(wx / CrustSwing, wz / CrustSwing, k.Seed, HashSalts.VolcanoDress + 19u);
                byte* solid = b.Solid + c * H;
                for (int y = math.max(1, mid - up); y <= math.min(b.Heightmap[c], mid + up); y++){
                    // Over the lava's layers of this column.
                    if (math.abs(y - mid) < within){
                        y = mid + within - 1;
                        continue;
                    }

                    if (solid[y] != 1 || !k.Takes(k.To[c * H + y])) continue;
                    float dy = y - mid, e = dx * dx / (a * a) + dz * dz / (a * a) + dy * dy / (h * h);
                    if (e < 1f) continue;
                    // The distance to the ellipsoid to first order.
                    float m = math.sqrt(e), slope = math.sqrt(d2 / (a * a * a * a) + dy * dy / (h * h * h * h)) / m;
                    Harden(k, ref b, c, wx, y, wz, (m - 1f) / slope, swing, 1f);
                }
            }

            if (VolcanoUnderground.HasLavaPipe(f)) PipeCrust(k, ref b, f);
        }

        private static void PipeCrust(in Context k, ref DensityChunkBuffers b, in Feature f){
            VolcanoUnderground.Pipe pipe = VolcanoUnderground.PipeOf(f);
            const float past = CrustMax * CrustPipe;
            if (!k.Box(f.Centre, pipe.Radius + VolcanoUnderground.PipeSwing + past, out int2 lo, out int2 hi)) return;
            for (int y = math.max(1, pipe.Lowest); y < f.Level; y++){
                float2 axis = pipe.Axis(y);
                float radius = pipe.RadiusAt(y), reach = radius + past;
                // Only this layer's ring, a block wider than its edge.
                int2 from = math.max(lo, (int2)math.floor(axis - reach) - k.Origin), to = math.min(hi, (int2)math.ceil(axis + reach) - k.Origin);
                for (int x = from.x; x <= to.x; x++){
                    float dx = k.Origin.x + x - axis.x, half = math.sqrt(math.max(0f, reach * reach - dx * dx)) + 1f;
                    int first = math.max(from.y, (int)math.floor(axis.y - half) - k.Origin.y), last = math.min(to.y, (int)math.ceil(axis.y + half) - k.Origin.y);
                    for (int z = first; z <= last; z++){
                        int c = x * N + z, wx = k.Origin.x + x, wz = k.Origin.y + z;
                        // The voxel first: the noise only where the crust may lie.
                        if (y > b.Heightmap[c] || b.Solid[c * H + y] != 1 || !k.Takes(k.To[c * H + y])) continue;
                        float d2 = math.distancesq(new float2(wx, wz), axis);
                        if (d2 > reach * reach || d2 <= radius * radius) continue;
                        Harden(k, ref b, c, wx, y, wz, math.sqrt(d2) - radius, Value((wx + wz) / CrustSwing, y / CrustSwing, k.Seed, HashSalts.VolcanoDress + 19u), CrustPipe);
                    }
                }
            }
        }

        /// <summary>One voxel of the crust, <paramref name="d" /> blocks from the lava; <paramref name="swing" /> moves its zones, <paramref name="thick" /> scales them.</summary>
        private static void Harden(in Context k, ref DensityChunkBuffers b, int c, int wx, int y, int wz, float d, float swing, float thick){
            // Each block on its own edge, so that the zones mix and lie in no shells.
            float roll = Hash.Hash01(wx + 57 * y, wz - 31 * y, k.Seed, HashSalts.VolcanoDress + 20u), at = d / thick + 1.2f * (roll - .5f);
            if (at > math.lerp(CrustMin, CrustMax, swing)) return;
            ushort block = k.Body.Rock;
            if (at < math.lerp(CrustHotMin, CrustHotMax, swing)){
                float n = Value((wx + .5f * y) / CrustMix, (wz - .5f * y) / CrustMix, k.Seed, HashSalts.VolcanoDress + 21u) + .3f * (roll - .5f);
                block = n > .5f ? k.Dress.Magma : k.Dress.Glow;
            }
            else if (d > 2f && Hash.Hash01(wx - 23 * y, wz + 41 * y, k.Seed, HashSalts.VolcanoDress + 22u) < CrustObsidian) block = k.Body.Obsidian;

            k.Fill(c, b.Solid + c * H, y, y, block == 0 ? k.Body.Rock : block);
        }

        // ---- Columns ----------------------------------------------------------------------------------------------------

        /// <summary>A plug's tower and wall: its rock becomes columns; the talus round it and the dress on its top stay.</summary>
        private static void Plug(ref Context k, ref DensityChunkBuffers b, in Feature f){
            float reach = f.Crater + RelativeShapes.PlugWall;
            if (k.Dress.Columns == 0 || !k.Box(f.Centre, reach, out int2 lo, out int2 hi)) return;
            int start = math.max(1, (int)math.floor(f.BaseY) - PlugColumnRoot);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                float dx = k.Origin.x + x - f.Centre.x, dz = k.Origin.y + z - f.Centre.y;
                if (dx * dx + dz * dz <= reach * reach) ToColumns(ref k, ref b, x * N + z, start);
            }
        }

        /// <summary>Turns the volcano's basalt of column <paramref name="c" /> into columns, from <paramref name="from" /> up to its top.</summary>
        private static void ToColumns(ref Context k, ref DensityChunkBuffers b, int c, int from){
            ushort* column = k.To + c * H;
            byte* solid = b.Solid + c * H;
            for (int y = math.max(1, from); y <= b.Heightmap[c]; y++)
                if (solid[y] == 1 && (column[y] == k.Body.Rock || column[y] == k.Body.FootRock)) column[y] = k.Dress.Columns;
        }

        /// <summary>How far from its centre island <paramref name="f" /> may have a column of a field.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FieldReach(in Feature f){
            // From CoastEnd R on a stretched block is no longer than a block.
            return math.max(f.ShapeRadius * IslandShapes.CoastEnd, f.ShapeRadius + (1f + RimSwing) * FieldLength) + Cell;
        }

        /// <summary>The share of the field's lengths island <paramref name="f" /> has.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Share(in Feature f){
            return f.ShapeRadius < IslandCoast.SmallIsland ? Small : 1f;
        }

        /// <summary>
        ///     Whether the point (<paramref name="dx" />, <paramref name="dz" />) from the centre of <paramref name="f" /> lies within
        ///     <paramref name="margin" /> blocks of a rocky headland's columns. <paramref name="v" />: how far off the coast it lies,
        ///     in stretched blocks (under 0 on the land), <paramref name="crag" /> the headland's strength there.
        /// </summary>
        private static bool Place(in Feature f, in IslandCoast coast, float dx, float dz, float margin, out float v, out float crag){
            v = crag = 0f;
            float r = math.sqrt(dx * dx + dz * dz);
            if (r < 1f || !coast.NearCrag(dx, dz, r, margin)) return false;
            v = coast.Distance(dx, dz, r, out crag) - f.ShapeRadius;
            // A block on the ground is up to two stretched ones.
            float share = (1f + RimSwing) * Share(f);
            return v >= -share * FieldInland - 2f * margin && v <= share * FieldLength + 2f * margin;
        }

        /// <summary>
        ///     Whether world column (<paramref name="x" />, <paramref name="z" />) is one of the headland's columns, from its cell's
        ///     own point, the same for the whole cell: a cliff over the shore, low steps in the water before it and on down the sea
        ///     floor, breaking up into clumps toward the rims. <paramref name="top" /> is its height over the water's top voxel, <paramref name="proud" />
        ///     its height over the ground or the sea floor, at most <paramref name="most" />, <paramref name="over" /> its strength over
        ///     the least a cell stands with.
        /// </summary>
        private static bool Stands(in Feature f, in IslandCoast coast, int x, int z, out int top, out int proud, out int most, out float over){
            top = proud = 0;
            most = FieldRise;
            over = 0f;
            float2 s = CellOf(x, z, f.Hash, out int2 id) - f.Centre;
            if (!Place(f, coast, s.x, s.y, 0f, out float v, out float crag)) return false;
            float whole = math.smoothstep(FieldFrom, FieldWhole, crag);
            if (whole <= 0f) return false;
            float swing = 2f * Value(s.x / 6f, s.y / 6f, f.Hash, HashSalts.VolcanoDress + 9u) - 1f;
            float t = math.max(0f, v < 0f ? -v / FieldInland : (v - CliffFront) / FieldLength) / (Share(f) * (.5f + .5f * whole) * (1f + RimSwing * swing));
            if (t >= 1f) return false;
            // Off the coast the field stays whole further out and ends sooner.
            float worn = v < 0f ? t * t : t * t * t * t;
            over = whole * (1f - worn) + ClumpSwing * (Value(s.x / 5f, s.y / 5f, f.Hash, HashSalts.VolcanoDress + 10u) - .5f) +
                   CellSwing * (Hash.Hash01(id.x, id.y, f.Hash, HashSalts.VolcanoDress + 11u) - .5f) - FieldKeep;
            if (over <= 0f) return false;
            // Toward the rims of the field a cell is worn down to a few low columns.
            float wear = 1f - math.saturate(over / StubFrom), near = math.lerp(StubFull, StubReach, wear);
            if (wear > 0f && math.distancesq(new float2(x, z) + .5f - f.Centre, s) > near * near) return false;
            float jitter = Hash.Hash01(id.x, id.y, f.Hash, HashSalts.VolcanoDress + 12u);
            float h = v <= CliffFront ? math.max(CliffLeast, IslandShapes.Cliff(f) * crag) * (1f - .6f * wear) : math.lerp(StepTop, StepEnd, t);
            h += CliffSwing * (jitter - .5f) + .5f * swing;
            // A top level with the water looks like a floating tile.
            top = (int)math.floor(h);
            if (top == 0) top = h < .5f ? -1 : 1;
            if (v <= CliffFront) proud = jitter < FieldProud ? 1 : 0;
            else{
                proud = 1 + (int)(SeaProud * jitter * (1f - t));
                most = (int)math.lerp(SeaRise, SeaRiseEnd, t);
            }

            return true;
        }

        /// <summary>The strength a cell needs where the land is <paramref name="warm" /> over the <see cref="Cold" /> temperature: toward a cold land the field thins out.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Least(float warm){
            return .7f * (1f - math.saturate(warm / ColdFade));
        }

        /// <summary>
        ///     Whether plants keep off world column (<paramref name="x" />, <paramref name="z" />) for a column field of island
        ///     <paramref name="f" />: on its columns and right beside them, none where the land is cold (<paramref name="warm" />,
        ///     <see cref="Warmth" /> at the column).
        /// </summary>
        public static bool FieldBare(in Feature f, int x, int z, float warm = ColdFade){
            if (warm <= 0f) return false;
            // A column beside this one may be a trace warmer.
            float least = math.max(0f, Least(warm) - .1f), dx = x - f.Centre.x, dz = z - f.Centre.y, reach = FieldReach(f) + FieldMargin;
            if (f.Variant == IslandShapes.Guyot || f.ShapeRadius <= 0 || dx * dx + dz * dz > reach * reach) return false;
            IslandCoast coast = IslandCoast.Of(f);
            if (!Place(f, coast, dx, dz, Cell + FieldMargin, out _, out _)) return false;
            if (Stands(f, coast, x, z, out _, out _, out _, out float over) && over > least || Stands(f, coast, x - FieldMargin, z, out _, out _, out _, out over) && over > least ||
                Stands(f, coast, x + FieldMargin, z, out _, out _, out _, out over) && over > least || Stands(f, coast, x, z - FieldMargin, out _, out _, out _, out over) && over > least ||
                Stands(f, coast, x, z + FieldMargin, out _, out _, out _, out over) && over > least)
                return true;
            return false;
        }

        /// <summary>The jittered point of the column cell world column (<paramref name="x" />, <paramref name="z" />) lies in: the nearest of the squares round it, on a grid turned against the world's axes so that no row of cells ends along a line of blocks.</summary>
        private static float2 CellOf(int x, int z, uint seed, out int2 id){
            float2 at = new(.8f * (x + .5f) + .6f * (z + .5f), .8f * (z + .5f) - .6f * (x + .5f));
            int2 own = (int2)math.floor(at / Cell);
            float best = float.MaxValue;
            float2 point = at;
            id = own;
            for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++){
                int2 g = own + new int2(i, j);
                float2 s = (g + new float2(.15f + .7f * Hash.Hash01(g.x, g.y, seed, HashSalts.VolcanoDress + 7u),
                    .15f + .7f * Hash.Hash01(g.x, g.y, seed, HashSalts.VolcanoDress + 8u))) * Cell;
                float d = math.distancesq(s, at);
                if (d >= best) continue;
                best = d;
                point = s;
                id = g;
            }

            return new float2(.8f * point.x - .6f * point.y, .6f * point.x + .8f * point.y);
        }

        /// <summary>How far column (<paramref name="x" />, <paramref name="z" />) of the chunk or its flora ring is over the <see cref="Cold" /> temperature; <see cref="ColdFade" /> without a temperature.</summary>
        public static float Warmth(int temperatureSlot, in DensityChunkBuffers b, int x, int z){
            return temperatureSlot >= 0 ? SurfacePass.Lattice(b.Lattice, temperatureSlot, x, z) - Cold : ColdFade;
        }

        /// <summary>The rocky headlands of a sea island over the sea: their columns, and their bare basalt as columns; not where the land is cold (snow and ice down to a black shore).</summary>
        private static void Coast(ref Context k, ref DensityChunkBuffers b, in Feature f){
            if (k.Dress.Columns == 0) return;
            float reach = FieldReach(f);
            if (!k.Box(f.Centre, reach, out int2 lo, out int2 hi)) return;
            const int water = (int)IslandShapes.Sea - 1;
            if (b.AnyRaised == 0) UnsafeUtility.MemClear(b.Raised, DensityLayout.Columns);
            IslandCoast coast = IslandCoast.Of(f);
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.y; z <= hi.y; z++){
                int c = x * N + z, surface = b.Heightmap[c], wx = k.Origin.x + x, wz = k.Origin.y + z;
                float dx = wx - f.Centre.x, dz = wz - f.Centre.y, r2 = dx * dx + dz * dz;
                if (surface < 1 || r2 > reach * reach) continue;
                float warm = Warmth(k.TemperatureSlot, b, x, z);
                if (warm <= 0f) continue;
                if (!Place(f, coast, dx, dz, Cell, out float v, out float crag)) continue;
                if (Stands(f, coast, wx, wz, out int top, out int proud, out int most, out float over) && over > Least(warm)){
                    // A worn cell may be a single column: none stands alone in or at the water.
                    bool stub = over < StubFrom;
                    if (stub && surface == water) continue;
                    int to = water + top;
                    // On the land the columns close the shore's slope to a cliff and lie on the ground behind it, some a block out of it.
                    if (surface >= water) to = math.max(math.min(to, surface + FieldRise), math.max(surface + proud, water + 1));
                    else{
                        // Under water they stand out of the floor and go down with it; none ends level with the water.
                        to = math.max(math.min(to, surface + most), math.min(surface + proud, water - 1));
                        if (to == water || stub) to = math.min(to, water - 1);
                    }

                    Raise(ref k, ref b, c, surface, to);
                }
                else if (crag > CoastCrag && v < CoastOut && surface <= water + CoastAbove && surface >= water - CoastBelow) ToColumns(ref k, ref b, c, surface - CoastDepth);
            }
        }

        /// <summary>Builds column <paramref name="c" /> of a field up to <paramref name="top" />, through the water; ground that stands higher only gets a top of columns.</summary>
        private static void Raise(ref Context k, ref DensityChunkBuffers b, int c, int surface, int top){
            ushort* column = k.To + c * H;
            byte* solid = b.Solid + c * H;
            // Never over an opening a cave cut into the ground.
            if (solid[surface] != 1) return;
            k.Pour(c, solid, surface - 4, surface, k.Dress.Columns);
            top = math.min(top, H - 2);
            if (top <= surface) return;
            for (int y = surface + 1; y <= top; y++){
                column[y] = k.Dress.Columns;
                solid[y] = 1;
            }

            b.Raised[c] += (byte)(top - surface);
            b.AnyRaised = 1;
            b.Heightmap[c] = (short)top;
            k.High = math.max(k.High, top + 1);
        }

        // ---- Noise ------------------------------------------------------------------------------------------------------

        /// <summary>A smooth value noise in [0, 1) at (x, z) over the integer lattice, hashed from the seed and salt.</summary>
        internal static float Value(float x, float z, uint seed, uint salt){
            float fx = math.floor(x), fz = math.floor(z);
            int ix = (int)fx, iz = (int)fz;
            float tx = x - fx, tz = z - fz;
            tx = tx * tx * (3f - 2f * tx);
            tz = tz * tz * (3f - 2f * tz);
            float a = Hash.Hash01(ix, iz, seed, salt), b = Hash.Hash01(ix + 1, iz, seed, salt);
            float c = Hash.Hash01(ix, iz + 1, seed, salt), d = Hash.Hash01(ix + 1, iz + 1, seed, salt);
            return math.lerp(math.lerp(a, b, tx), math.lerp(c, d, tx), tz);
        }
    }
}
