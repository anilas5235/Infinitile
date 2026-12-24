using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Geology;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     The space of the shaped sea caves (§10.19): which voxels a <see cref="SeaCaveSite" /> opens, and which of them hold the
    ///     sea. Arithmetic, square roots and divisions only, and every value from the record and the world position alone, so
    ///     every chunk and every tool computes the same bits.
    /// </summary>
    public static unsafe class SeaCaveShapes{
        /// <summary>How far from its place a surf cave with its way inland reaches at most, one without it, and a hole or grotto from its middle.</summary>
        public const int SurfReach = 102, RoomReach = 48, HoleReach = 29;

        /// <summary>The dry blocks behind the water a surf cave needs for a way inland: more than the rock skin is thick.</summary>
        public const int LinkDry = 7;

        /// <summary>How far a room stays from a cave highlight's shape radius.</summary>
        public const float HighlightGap = 8f;

        /// <summary>How far a surf cave's inlet reaches into the sea, and the longest cave from the shore inland.</summary>
        private const float Out = 16f, DeepMin = 12f, DeepMax = 30f;

        /// <summary>The rock over a surf cave under the line of its own ground, and over its way inland under each column's ground.</summary>
        private const float Roof = 4f;

        /// <summary>The air over the water that a surf cave has at least where it has a roof.</summary>
        private const float Headroom = 4f;

        /// <summary>The most a room's uneven rock moves its walls.</summary>
        private const float SurfRough = 1.5f, HoleRough = 2.4f;

        /// <summary>The way inland: how far before the back it starts, its longest course and widest radius, and how far it swings.</summary>
        private const float LinkBack = 5f, LinkMin = 40f, LinkMax = 64f, LinkWide = 2.3f, LinkSwing = 2.5f;

        /// <summary>The lowest ground of a hole's hall: over the aquifer's lava.</summary>
        internal const int FootMin = 60;

        /// <summary>The height of a blue hole's ledges.</summary>
        private const float LedgeStep = 8f;

        /// <summary>The cells of a surf cave's fallen boulders.</summary>
        private const int BoulderCell = 6;

        private const int RollDeep = 16, RollMouth = 17, RollHigh = 18, RollBed = 19, RollBack = 20, RollLinkTurn = 21, RollLinkLong = 22, RollLinkFall = 23, RollLinkWide = 24;

        private const int RollRim = 32, RollFoot = 33, RollHall = 34, RollAcross = 35, RollHallHigh = 36, RollOff = 37, RollOpen = 38, RollMound = 39;

        /// <summary>What a column has of a sea cave, before its heights are read (<see cref="Space.At" />).</summary>
        public struct Column{
            public int X, Z;

            public bool Room, Link;

            /// <summary>A surf cave's column with no roof: open up to the sky, or to a high cliff over it.</summary>
            public bool Sky;

            /// <summary>The lowest open height of the room.</summary>
            public float Floor;

            /// <summary>How much of the floor is a fallen boulder.</summary>
            public float Fallen;

            /// <summary>A surf cave: how far inland the column lies, how far beside the middle, the half width there and the roof.</summary>
            public float Along, Side, Half, Top;

            /// <summary>A surf cave: from where up the front of its roof is cut back, and where the inlet ends under a high cliff.</summary>
            public float Cut, Cap;

            /// <summary>A hole or a grotto: the distance from the shaft's middle, and the square of the one from the hall's in shares of its outline.</summary>
            public float Shaft, Q2;

            /// <summary>The way inland: the square of the distance from its line in plan, its height and its radius here.</summary>
            public float LinkSide2, LinkHeight, LinkRadius;

            /// <summary>The voxels the cave can take in the column.</summary>
            public int Low, High;
        }

        /// <summary>The roof of a surf cave is left out where it would be this thin or thinner, so no crust or loose knob hangs over an inlet.</summary>
        public const int ThinRoof = 3;

        /// <summary>The space of one sea cave, solved once from its record.</summary>
        public struct Space{
            public SeaCaveKind Kind;
            public bool Room, Link;
            public float2 Place, Dir;

            /// <summary>The sea level: water fills every own voxel under it.</summary>
            public int Sea;

            public uint Seed;

            /// <summary>A surf cave: its depth from the shore, half the width of its mouth, its bed at the mouth and at the back, its height, and how far inland the sky is open.</summary>
            public float Deep, Mouth, Bed, Back, High, Open;

            /// <summary>Where the bed leaves the water, and the dry blocks behind that.</summary>
            public float Shore, Dry;

            /// <summary>The unfeatured surface 12, 16, 24 and 32 blocks inland.</summary>
            public float4 Ground;

            /// <summary>The way inland: its start, direction, length, height there, how it falls and its radius.</summary>
            public float2 LinkFrom, LinkDir;

            public float LinkLength, LinkY, LinkFall, LinkRadius;

            /// <summary>A hole or a grotto: the sea's floor over it, the shaft's middle and radius, and the hall's middle, axis, half axes, ground and height.</summary>
            public float Floor, Rim, Half, Across, Foot, HallHigh;

            public float2 Shaft, Hall, Axis;

            /// <summary>How high the mound under a grotto's opening is.</summary>
            public float Mound;

            public static Space Of(in SeaCaveSite site){
                Space s = default;
                s.Kind = site.Kind;
                s.Room = site.Room != 0;
                s.Link = site.Link != 0;
                s.Place = site.At;
                s.Dir = site.Dir;
                s.Sea = site.WaterLevel;
                s.Seed = site.Id;
                if (site.Kind == SeaCaveKind.Surf) s.SolveSurf(site);
                else s.SolveHole(site);
                return s;
            }

            private void SolveSurf(in SeaCaveSite site){
                uint id = site.Id;
                Ground = site.Ground;
                Mouth = math.lerp(2.5f, 5f, U(id, RollMouth));
                Bed = Sea - math.lerp(4f, 6f, U(id, RollBed));
                // Under a gentle slope the roof starts farther in.
                Open = 0f;
                while (Open < 12f && Line(Open) - Roof < Sea + Headroom) Open += .5f;
                Deep = math.lerp(math.max(DeepMin, Open + 9f), DeepMax, U(id, RollDeep));
                // The bed leaves the water about half way in; from there the beach rises little.
                Shore = Deep * math.lerp(.42f, .58f, U(id, RollBack));
                Back = Sea + math.lerp(1.6f, 3.2f, U(id, RollBack));
                High = math.lerp(6.5f, 12f, U(id, RollHigh));
                Dry = Deep - Shore;
                float turn = .7f * U(id, RollLinkTurn) - .35f;
                float2 d = Dir + turn * new float2(-Dir.y, Dir.x);
                LinkDir = d / math.sqrt(math.dot(d, d));
                LinkFrom = Place + (Deep - LinkBack) * Dir + Bend(Deep - LinkBack) * new float2(-Dir.y, Dir.x);
                LinkRadius = math.lerp(1.7f, LinkWide, U(id, RollLinkWide));
                LinkLength = math.lerp(LinkMin, LinkMax, U(id, RollLinkLong));
                LinkY = math.max(BedAt(Deep - LinkBack), Sea + 1f) + LinkRadius + .6f;
                LinkFall = math.lerp(.2f, .4f, U(id, RollLinkFall));
            }

            private void SolveHole(in SeaCaveSite site){
                uint id = site.Id;
                Floor = site.Ground.x;
                float lowest = site.Ground.y;
                Axis = Dir;
                bool hole = Kind == SeaCaveKind.BlueHole;
                if (hole){
                    Rim = math.lerp(8f, 14f, U(id, RollRim));
                    Foot = math.max(FootMin, math.floor(Floor - math.lerp(38f, 55f, U(id, RollFoot))));
                    Half = math.lerp(14f, 20f, U(id, RollHall));
                    HallHigh = math.lerp(12f, 18f, U(id, RollHallHigh));
                    Shaft = Place;
                    // The hall is always wider than the shaft over it.
                    Half = math.max(Half, Rim + 6f);
                    Hall = Place + math.lerp(1f, 5f, U(id, RollOff)) * Dir;
                }
                else{
                    Rim = math.lerp(3.2f, 5f, U(id, RollOpen));
                    Half = math.lerp(16f, 25f, U(id, RollHall));
                    HallHigh = math.lerp(10f, 20f, .5f * (U(id, RollHall) + U(id, RollHallHigh)));
                    Foot = math.max(FootMin, math.floor(lowest - math.lerp(5f, 12f, U(id, RollFoot)) - HallHigh * (1f + HoleRough / Half)));
                    Hall = Place;
                    Shaft = Place + math.lerp(.2f, .4f, U(id, RollOff)) * Half * Dir;
                    Mound = math.lerp(2f, 4f, U(id, RollMound));
                }

                Across = Half * math.lerp(.75f, 1f, U(id, RollAcross));
            }

            /// <summary>The ground over a surf cave along its middle, from the points of its record.</summary>
            private readonly float Line(float along){
                if (along <= 0f) return Sea;
                if (along < 12f) return math.lerp(Sea, Ground.x, along / 12f);
                if (along < 16f) return math.lerp(Ground.x, Ground.y, (along - 12f) / 4f);
                if (along < 24f) return math.lerp(Ground.y, Ground.z, (along - 16f) / 8f);
                return math.lerp(Ground.z, Ground.w, math.min(1f, (along - 24f) / 8f));
            }

            /// <summary>The bed of a surf cave along its middle: level at the mouth, rising inland, and rising toward the open floor at its outer end.</summary>
            internal readonly float BedAt(float along){
                if (along < 0f) return Bed + .4f * math.max(0f, -along - 9f);
                if (along < Shore) return math.lerp(Bed, Sea, along / Shore);
                float t = math.min(1f, (along - Shore) / (Deep - Shore));
                return Sea + (Back - Sea) * t * (.4f + .6f * t);
            }

            /// <summary>How far a surf cave's middle lies beside its line.</summary>
            internal readonly float Bend(float along){
                return 5f * math.saturate((along + 4f) / 12f) * (Value(along / 13f, .5f, 1u) - .5f);
            }

            /// <summary>The heights that hold every own voxel; a surf cave's inlet reaches up to the sky under all but high cliffs.</summary>
            public readonly int Highest => Kind == SeaCaveKind.Surf ? Room ? Sea + 19 + ThinRoof : (int)math.ceil(LinkY + 6f) : Sea - 1;

            /// <inheritdoc cref="Highest" />
            public readonly int Lowest => Kind != SeaCaveKind.Surf ? (int)Foot - 1 : (int)math.floor(math.min(Room ? Bed - 2f : Sea, Link ? LinkY - LinkFall * LinkLength - 5f : Sea));

            /// <summary>The box in plan that holds the cave.</summary>
            public readonly void Bounds(out int2 lo, out int2 hi){
                float2 low = float.MaxValue, high = float.MinValue;
                if (Kind != SeaCaveKind.Surf){
                    low = math.min(Hall - Half - HoleRough, Shaft - Rim - 5f);
                    high = math.max(Hall + Half + HoleRough, Shaft + Rim + 5f);
                }
                else{
                    if (Room){
                        const float wide = 5f + 2.5f + SurfRough + 5f;
                        low = math.min(Place - Out * Dir, Place + Deep * Dir) - wide;
                        high = math.max(Place - Out * Dir, Place + Deep * Dir) + wide;
                    }

                    if (Link){
                        const float wide = LinkSwing + LinkWide + 1f;
                        float2 end = LinkFrom + LinkLength * LinkDir;
                        low = math.min(low, math.min(LinkFrom, end) - wide);
                        high = math.max(high, math.max(LinkFrom, end) + wide);
                    }
                }

                lo = (int2)math.floor(low);
                hi = (int2)math.ceil(high);
            }

            /// <summary>How far <paramref name="p" /> lies from the cave's walls in plan at least (negative inside); <paramref name="link" />: from the way inland too.</summary>
            public readonly float Distance(float2 p, bool link){
                if (Kind != SeaCaveKind.Surf) return math.distance(p, Place) - HoleReach;
                float d = float.MaxValue;
                if (Room) d = Segment(p, Place - Out * Dir, Place + Deep * Dir) - 8f;
                if (link && Link) d = math.min(d, Segment(p, LinkFrom, LinkFrom + LinkLength * LinkDir) - 6f);
                return d;
            }

            /// <summary>The cave's column at (<paramref name="x" />, <paramref name="z" />); false where it has none.</summary>
            public readonly bool At(int x, int z, out Column c){
                c = default;
                c.X = x;
                c.Z = z;
                c.Low = int.MaxValue;
                c.High = int.MinValue;
                if (Kind != SeaCaveKind.Surf) Hollow(ref c);
                else{
                    if (Room) Tunnel(ref c);
                    if (Link) Way(ref c);
                }

                return c.Room || c.Link;
            }

            private readonly void Tunnel(ref Column c){
                float2 d = new float2(c.X, c.Z) - Place;
                float along = math.dot(d, Dir);
                if (along <= -Out || along >= Deep) return;
                float side = d.y * Dir.x - d.x * Dir.y - Bend(along);
                // Both ends round off; inland the walls close in.
                float end = math.min((along + Out) / 7f, (Deep - along) / 6f);
                float round = end < 1f ? math.sqrt(1f - (1f - end) * (1f - end)) : 1f;
                float half = math.max(math.min(Mouth, 2.4f), Mouth * (1f - .35f * math.saturate(along / Deep))) * round;
                if (math.abs(side) >= half + 4f + SurfRough) return;
                c.Room = true;
                c.Along = along;
                c.Side = math.abs(side);
                c.Half = half;
                // One wavy line across the cave is the edge of its roof.
                float edge = along - Open - 3.6f * (Value(side / 3.3f, 7.5f, 2u) - .5f);
                c.Sky = edge < 0f;
                float bed = BedAt(along), q = math.min(1f, c.Side / math.max(half, 1f));
                c.Floor = bed + 1.7f * (Value(c.X / 5f, c.Z / 5f, 3u) - .5f) + 1.2f * q * q;
                // Fallen rock lies beside the way, and not in the narrow end.
                if (along > Shore - 2f && c.Side > 1.3f && end >= .5f) c.Fallen = Boulder(c.X, c.Z);
                float headroom = c.Floor + 3f;
                c.Floor += c.Fallen;
                float wish = bed + High * (1f - .4f * math.saturate(along / Deep));
                // The roof comes down to the back in a curve with the walls, uneven across.
                if (along > 0f && end < 1f) wish = math.lerp(bed + 1.5f + 2.5f * Value(side / 2.5f, 9.5f, 4u), wish, end * (2f - end));
                // Over the water the roof keeps its headroom: where the line of the ground is too low for that the sky is open.
                if (bed < Sea) wish = math.max(wish, Sea + Headroom);
                c.Top = math.max(math.min(wish, Line(along) - Roof), headroom);
                c.Low = (int)math.ceil(c.Floor);
                // The front of the roof leans back, and high up a cliff stays whole over the inlet.
                c.Cut = c.Sky ? Sea : c.Top + ThinRoof + 2f + 1.2f * edge;
                c.Cap = Sea + 14f + 5f * Value(side / 3f, along / 3f, 5u);
                c.High = (int)math.ceil(c.Sky || c.Cut < c.Cap ? c.Cap : c.Top + 1f);
            }

            /// <summary>Whether a surf cave is open at height <paramref name="y" /> of the column.</summary>
            private readonly bool Hewn(in Column c, int y){
                if (y < c.Floor || y >= c.High) return false;
                float half = c.Half;
                if (c.Sky || y >= c.Cut) half += .16f * math.clamp(y - Sea, 0f, 25f) * math.saturate(half / 2.5f);
                else{
                    // Upright walls under an arch.
                    float v = (y - c.Floor) / math.max(1f, c.Top - c.Floor + 1f);
                    if (v >= 1f) return false;
                    float arch = math.max(0f, (v - .45f) / .55f);
                    half *= math.sqrt(1f - arch * arch);
                }

                // The surf cuts deepest at the water line.
                half += .9f * math.max(0f, 1f - math.abs(y - Sea + .5f) / 2.5f) * math.saturate(c.Half / 2f);
                float rough = math.min(SurfRough, .35f * c.Half);
                if (c.Side >= half + rough) return false;
                if (c.Side <= half - rough) return true;
                float3 p = new(c.X, y, c.Z);
                float n = .6f * HighlightShapes.Noise(p, 8f, Seed) + .4f * HighlightShapes.Noise(p, 3.7f, Seed ^ 0x5bd1e995u);
                return c.Side < half + rough * math.clamp(3.4f * n - 1.7f, -1f, 1f);
            }

            /// <summary>How high fallen rock stands over the beach at the column, 0 beside it.</summary>
            private readonly float Boulder(int x, int z){
                int2 cell = (int2)math.floor(new float2(x, z) / BoulderCell);
                float u = Value(cell.x + .5f, cell.y + .5f, 11u);
                if (Core.Hash.Hash01(cell.x, cell.y, Seed, 12u) > .45f) return 0f;
                float radius = 1f + 1.1f * u;
                float2 at = (float2)(cell * BoulderCell) + 1.5f + 2f * new float2(Core.Hash.Hash01(cell.x, cell.y, Seed, 13u), Core.Hash.Hash01(cell.x, cell.y, Seed, 14u)), d = new float2(x, z) - at;
                float left = radius * radius - math.dot(d, d) * (1f + .5f * Value(x / 2.5f, z / 2.5f, 15u));
                return left > 0f ? 1.1f * math.sqrt(left) : 0f;
            }

            private readonly void Way(ref Column c){
                float2 d = new float2(c.X, c.Z) - LinkFrom;
                float s = math.dot(d, LinkDir);
                if (s < 0f || s > LinkLength) return;
                float free = math.saturate(s / 8f), side = d.y * LinkDir.x - d.x * LinkDir.y - 2f * LinkSwing * free * (Value(s / 13f, 20.5f, 21u) - .5f);
                float radius = LinkRadius + .7f * (Value(s / 5f, 40.5f, 21u) - .5f), end = (LinkLength - s) / 4f;
                if (end < 1f) radius *= math.sqrt(math.max(0f, 1f - (1f - end) * (1f - end)));
                c.LinkSide2 = side * side;
                if (c.LinkSide2 >= radius * radius) return;
                c.Link = true;
                c.LinkRadius = radius;
                // A sill first, then down to where the caves are.
                c.LinkHeight = LinkY + .12f * math.min(s, 7f) - LinkFall * math.max(0f, s - 7f) + 1.5f * free * (Value(s / 11f, 60.5f, 21u) - .5f);
                c.Low = math.min(c.Low, (int)math.floor(c.LinkHeight - radius));
                c.High = math.max(c.High, (int)math.ceil(c.LinkHeight + radius));
            }

            private readonly void Hollow(ref Column c){
                float2 p = new(c.X, c.Z), d = p - Hall, q = new(math.dot(d, Axis) / Half, (d.y * Axis.x - d.x * Axis.y) / Across);
                // No opening is round: longer one way, with bays.
                bool wide = Kind == SeaCaveKind.BlueHole;
                float2 off = p - Shaft;
                float away = math.sqrt(math.dot(off, off));
                off /= math.max(1f, away);
                float along = math.dot(off, Axis), bays = Value(1.7f * off.x + 4.5f, 1.7f * off.y + 9.5f, 36u);
                c.Shaft = away >= Rim + 5f ? math.max(away, 2f * Rim + 5f) : away * (wide ? .88f + .2f * along * along + .24f * bays : .75f + .4f * along * along + .5f * bays);
                c.Q2 = math.dot(q, q);
                float limit = 1f + HoleRough / Across;
                bool hall = c.Q2 < limit * limit;
                if (!hall && away >= Rim + 5f) return;
                c.Room = true;
                float share = math.sqrt(c.Q2), foot = math.saturate((share - .6f) / .4f);
                float rise = 2f * Value(c.X / 9f, c.Z / 9f, 31u) + 4f * foot * foot * Value(c.X / 6f, c.Z / 6f, 32u);
                float heap = math.saturate(1f - c.Shaft / 11f);
                if (Kind == SeaCaveKind.Grotto) rise = math.lerp(rise, Mound + 2.4f * Value(c.X / 4f, c.Z / 4f, 33u) - .7f, heap * heap * (3f - 2f * heap));
                c.Floor = Foot + rise;
                c.Low = (int)math.ceil(c.Floor);
                c.High = c.Shaft < Rim + 5f ? Sea - 1 : (int)math.ceil(Foot + math.sqrt(math.max(0f, limit * limit - c.Q2)) * HallHigh);
            }

            /// <summary>Whether a hole or a grotto is open at height <paramref name="y" /> of the column.</summary>
            private readonly bool Drowned(in Column c, int y){
                if (y < c.Floor || y >= Sea) return false;
                float e = math.max(0f, y - Foot) / HallHigh, rough = HoleRough / Across, v = math.sqrt(c.Q2 + e * e);
                if (v <= 1f - rough) return true;
                float n = float.NaN;
                if (v < 1f + rough){
                    n = Uneven(c, y);
                    if (v < 1f + rough * n) return true;
                }

                if (c.Shaft >= Rim + 5f) return false;
                float radius = Rim;
                if (Kind == SeaCaveKind.BlueHole){
                    // Wider downwards, with ledges that run part of the way round, and a worn rim.
                    radius *= 1f + .14f * math.saturate((Floor - y) / math.max(1f, Floor - Foot));
                    float2 way = (new float2(c.X, c.Z) - Shaft) / math.max(1f, c.Shaft);
                    float step = math.floor((y + 4f * Value(2f * way.x, 2f * way.y, 34u)) / LedgeStep);
                    radius -= 3f * math.saturate(2.4f * Value(1.6f * way.x + 5.3f * step, 1.6f * way.y, 35u) - .9f);
                    float worn = math.saturate((y - Floor + 3f) / 4f);
                    radius += 2f * worn * worn;
                }
                else radius += 1.6f * math.saturate((Foot + HallHigh + 2f - y) / 5f) + 1.8f * math.saturate((y - Floor + 3f) / 4f);

                float move = math.min(1.6f, .3f * Rim);
                if (c.Shaft >= radius + move) return false;
                if (c.Shaft <= radius - move) return true;
                if (Kind == SeaCaveKind.Grotto) n = math.clamp(3f * HighlightShapes.Noise(new float3(c.X, .7f * y, c.Z), 3.6f, Seed ^ 0x2545F491u) - 1.5f, -1f, 1f);
                else if (math.isnan(n)) n = Uneven(c, y);
                return c.Shaft < radius + move * n;
            }

            /// <summary>Broad bays and noses with smaller ones on them, −1 to 1.</summary>
            private readonly float Uneven(in Column c, int y){
                float3 p = new(c.X, y, c.Z);
                return math.clamp(3.4f * (.62f * HighlightShapes.Noise(p, 11f, Seed) + .38f * HighlightShapes.Noise(p, 5f, Seed ^ 0x5bd1e995u)) - 1.7f, -1f, 1f);
            }

            /// <summary>Whether the room holds voxel <paramref name="y" /> of the column: water under the sea level, air from it up.</summary>
            public readonly bool TakesRoom(in Column c, int y){
                return c.Room && (Kind == SeaCaveKind.Surf ? Hewn(c, y) : Drowned(c, y));
            }

            /// <summary>
            ///     Whether the room opens the ground voxel <paramref name="y" /> of a column whose ground ends at <paramref name="top" />: its own
            ///     voxels, and over a surf cave what would be left of a roof up to <see cref="ThinRoof" /> voxels thick.
            /// </summary>
            public readonly bool Opens(in Column c, int y, int top){
                if (y > top) return false;
                if (TakesRoom(c, y)) return true;
                if (Kind != SeaCaveKind.Surf || !c.Room || y <= top - ThinRoof) return false;
                for (int under = y - 1; under >= top - ThinRoof; under--)
                    if (TakesRoom(c, under))
                        return true;
                return false;
            }

            /// <summary>Whether the way inland holds voxel <paramref name="y" /> of a column whose ground ends at <paramref name="top" />.</summary>
            public readonly bool TakesLink(in Column c, int y, int top){
                if (!c.Link || y > top - Roof) return false;
                float up = y - c.LinkHeight;
                return c.LinkSide2 + up * up < c.LinkRadius * c.LinkRadius;
            }

            /// <summary>
            ///     Whether the room may open the ground of a column that ends at <paramref name="top" />: the holes and grottos
            ///     lie under the sea only.
            /// </summary>
            public readonly bool Under(int top){
                return Kind == SeaCaveKind.Surf || top < Sea - 1;
            }

            /// <summary>Whether voxel (<paramref name="x" />, <paramref name="y" />, <paramref name="z" />) is ground of the room, which no other pass floods or dresses.</summary>
            public readonly bool OwnFloor(int x, int y, int z){
                return At(x, z, out Column c) && c.Room && !TakesRoom(c, y) && TakesRoom(c, y + 1);
            }

            private readonly float Value(float x, float z, uint salt){
                return VolcanoDress.Value(x, z, Seed, salt);
            }
        }

        /// <summary>Whether <paramref name="site" /> opens the ground voxel (<paramref name="x" />, <paramref name="y" />, <paramref name="z" />) of a column whose ground ends at <paramref name="top" />: what the carve and the flora ask.</summary>
        public static bool Contains(in Space s, int x, int y, int z, int top){
            if (y > top || y <= CavePass.FloorY || !s.At(x, z, out Column c) || y < c.Low || y > c.High + ThinRoof) return false;
            return s.Under(top) && s.Opens(c, y, top) || s.TakesLink(c, y, top);
        }

        /// <summary>
        ///     Where a visitor of <paramref name="site" /> arrives: on the dry beach of a surf cave, over the middle of the
        ///     opening of the others, at the top of the sea.
        /// </summary>
        public static int3 Stand(in SeaCaveSite site){
            Space s = Space.Of(site);
            if (s.Kind != SeaCaveKind.Surf || !s.Room){
                int2 middle = (int2)math.round(s.Kind == SeaCaveKind.Surf ? s.Place : s.Shaft);
                return new int3(middle.x, s.Sea, middle.y);
            }

            float2 side = new(-s.Dir.y, s.Dir.x);
            for (int step = 0; step < 5 * 16; step++){
                float along = s.Deep * .8f - .5f * (step / 5), beside = .5f * ((step % 5 & 1) == 0 ? step % 5 : -(step % 5) - 1);
                int2 at = (int2)math.round(s.Place + along * s.Dir + (beside + s.Bend(along)) * side);
                if (!s.At(at.x, at.y, out Column c) || !c.Room || c.Fallen > 0f) continue;
                int y = math.max((int)math.ceil(c.Floor), s.Sea);
                if (s.TakesRoom(c, y) && s.TakesRoom(c, y + 1) && !s.TakesRoom(c, y - 1)) return new int3(at.x, y, at.y);
            }

            return new int3((int)s.Place.x, s.Sea, (int)s.Place.y);
        }

        private static float U(uint id, int roll){
            return SeaCaveSites.U(id, roll);
        }

        private static float Segment(float2 p, float2 a, float2 b){
            float2 ab = b - a;
            return math.distance(p, a + math.saturate(math.dot(p - a, ab) / math.max(1e-3f, math.dot(ab, ab))) * ab);
        }
    }
}
