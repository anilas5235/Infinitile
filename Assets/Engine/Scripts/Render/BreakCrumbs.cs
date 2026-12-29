using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using Random = Unity.Mathematics.Random;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     The crumbs of broken blocks (GAME-30): small cubes in plain colours of the block's own tiles that fly out, fall,
    ///     lie on the ground for a moment and shrink away. A break writes its crumbs once into a ring buffer, and a
    ///     compute pass gives each its colour once (BreakCrumbs.compute); the vertex shader works out where they are from the
    ///     time, so a frame costs one draw while crumbs fly and nothing otherwise. Where a crumb comes down is asked of
    ///     the world at the break, and again when the block under it is broken.
    /// </summary>
    public sealed class BreakCrumbs : IDisposable{
        /// <summary>
        ///     Crumbs the ring holds. Digging with the button held keeps fewer than 250 alive, in a meadow fewer than 400; before it is full the
        ///     oldest shrink away early (<see cref="Reserve" />).
        /// </summary>
        public const int Capacity = 1024;

        /// <summary>
        ///     Places the ring keeps free: what four breaks throw at most. The oldest need the time of three held breaks to shrink
        ///     away (<see cref="Shrink" />), and the newest break needs its own places.
        /// </summary>
        internal const int Reserve = 4 * (PerBlock + PerRest);

        /// <summary>Crumbs of a whole block; smaller voxels give fewer, plants at most half.</summary>
        public const int PerBlock = 24;

        /// <summary>Crumbs of a whole block when the button is held on, from the second block on; of anything smaller fewer in the same way.</summary>
        public const int PerHeldBlock = 14;

        /// <summary>Crumbs of all the other voxels together that one break takes along (plants that lose their hold).</summary>
        internal const int PerRest = 72;

        /// <summary>
        ///     An edit that breaks more voxels than this throws no crumbs at all. More than a plant from the bottom of the
        ///     deepest sea to its surface has, which a single break takes along.
        /// </summary>
        public const int MostCells = 128;

        /// <summary>Voxels further than this from the camera throw none, in blocks.</summary>
        public const float Farthest = 32f;

        /// <summary>The longest a crumb lives, in seconds.</summary>
        public const float LongestLife = Life * (1f + LifeSpread) * WaterLife;

        private const int Fewest = 6;
        private const float Size = 0.091f, PlantSize = 0.75f;
        private const float Life = 2f, LifeSpread = 0.25f, WaterLife = 1.25f;

        /// <summary>How long a crumb shrinks at its end, in seconds; BreakCrumbs.shader holds the same (SHRINK_SECONDS).</summary>
        internal const float Shrink = 0.33f;
        private const int Vertices = 36;

        /// <summary>Downward pull in blocks per second squared; BreakCrumbs.shader holds the same (CRUMB_GRAVITY).</summary>
        internal const float Gravity = 15f;

        // Blocks per second a crumb is thrown at most to get over an edge
        private const float FastestThrow = 4f;

        // How much of its way beyond a wall a crumb comes back
        private const float BackFromWall = 0.5f;

        /// <summary>Crumbs one thread group of BreakCrumbs.compute colours (numthreads there).</summary>
        internal const int ColourThreads = 8;

        // How far down a crumb looks for ground; without any it is gone before it has fallen further
        private const int Depth = 12;

        // Nothing under a crumb: far below, so that it falls on
        private const float NoFloor = -100000f;

        /// <summary>One crumb as BreakCrumbs.shader reads it.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct Crumb{
            public float3 Position;
            public float Floor; // height of the ground it comes to lie on
            public float3 Velocity;
            public float Start; // when it left Position with Velocity
            public uint Light; // as VoxelLight
            public uint Turns; // which way and how often it turns over
            public float Size;
            public float Birth;
            public float Life;
            public float Land; // seconds after Start when it comes down; 0 in a liquid, where it only sinks
            public float Spin; // seconds after Start when it stops turning over
            public float Yaw;
            public uint Pair; // quad and texture its colour comes from
            public float InLiquid;

            /// <summary>Where it touches down, or sinks to.</summary>
            public float2 LandsAt => Position.xz + Velocity.xz * (InLiquid > 0f ? LiquidReach : Land);
        }

        /// <summary>A voxel an edit breaks, and for those that throw crumbs the light around it before the edit.</summary>
        private struct Broken{
            public int3 Cell;
            public ushort Id;
            public bool ToLiquid; // a liquid takes its place
            public uint Light;
            public int Crumbs; // how many it threw
        }

        // What a break has found out about a column of the world: nothing solid from From down to above Ground, and there
        // GroundId, or 0 when nobody has looked
        private struct Column{
            public int2 At;
            public int Break, From, Ground;
            public ushort GroundId;
        }

        // Way of a crumb in a liquid as a share of its speed: 1.1 / 3 in the shader, the limit of its drag
        internal const float LiquidReach = 1.1f / 3f;

        private static readonly int CrumbsId = Shader.PropertyToID("_Crumbs");
        private static readonly int ColoursId = Shader.PropertyToID("_CrumbColours");
        private static readonly int NowId = Shader.PropertyToID("_CrumbNow");
        private static readonly int FirstId = Shader.PropertyToID("_CrumbFirst");
        private static readonly int CountId = Shader.PropertyToID("_CrumbCount");
        private static readonly int LookId = Shader.PropertyToID("_CrumbLook");
        private static readonly int PlaceId = Shader.PropertyToID("_CrumbPlace");
        private static readonly int AoCurveId = Shader.PropertyToID("_AOCurve");
        private static readonly int AoIntensityId = Shader.PropertyToID("_AOIntensity");
        private static readonly int AoPowerId = Shader.PropertyToID("_AOPower");

        private static readonly int3[] Around = {
            new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1)
        };

        private readonly ComputeShader _pickColours;
        private readonly RendererSettings _settings;
        private readonly VoxelWorld _world;
        private readonly bool[] _open = new bool[6];
        private readonly List<Broken> _broken = new(), _sources = new();
        private readonly Column[] _columns = new Column[256];
        private int _break;
        private CollisionShapes _shapes; // the registry's, for the break at work
        private Material _material;
        private NativeArray<Crumb> _crumbs;
        private GraphicsBuffer _buffer, _colours;
        private Bounds _bounds;
        private int _first, _count;
        private double _epoch;
        private uint _seed;

        /// <param name="settings">Holds the shaders and the voxel materials, whose shade of an open face the crumbs take.</param>
        /// <param name="world">Tells what is around a broken block.</param>
        public BreakCrumbs(RendererSettings settings, VoxelWorld world){
            _settings = settings;
            _pickColours = settings.crumbColours;
            _world = world;
            try{
                Create(settings);
                WarmUp();
            }
            catch{
                Dispose(); // nobody holds it yet
                throw;
            }
        }

        private void Create(RendererSettings settings){
            _material = new Material(settings.crumbShader){ hideFlags = HideFlags.HideAndDontSave };
            _crumbs = new NativeArray<Crumb>(Capacity, Allocator.Persistent);
            _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Capacity, Marshal.SizeOf<Crumb>());
            _colours = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Capacity, 4 * sizeof(float));
            _material.SetBuffer(CrumbsId, _buffer);
            _material.SetBuffer(ColoursId, _colours);
        }

        /// <summary>Crumbs in the air or on the ground, up to <see cref="Capacity" />; 0 draws nothing.</summary>
        public int Flying{
            get{
                DropOld();
                return _count;
            }
        }

        /// <summary>Draws made since the start, for tests.</summary>
        internal int Draws{ get; private set; }

        /// <summary>The colours the GPU gave, for tests.</summary>
        internal GraphicsBuffer Colours => _colours;

        // Counted from the first crumb after a pause, so the shader's time stays small and exact
        internal float Now => (float)(Time.timeAsDouble - _epoch);

        public void Dispose(){
            _buffer?.Dispose();
            _colours?.Dispose();
            _buffer = _colours = null;
            if (_crumbs.IsCreated) _crumbs.Dispose();
            if (_material) CoreUtils.Destroy(_material);
            _material = null;
            _count = 0;
        }

        /// <summary>A crumb by its age order, the oldest first, and its place in the ring (tests).</summary>
        internal Crumb At(int index, out int slot){
            slot = (_first + index) % Capacity;
            return _crumbs[slot];
        }

        // ── A break ──────────────────────────────────────────────────────────

        /// <summary>
        ///     Throws crumbs once before there is a world to see, and forgets them: the first time, the code and the colour
        ///     pass are made ready, which would hold up the frame of the player's first break. <see cref="Draw" /> does the same
        ///     for the shader.
        /// </summary>
        private void WarmUp(){
            NativeArray<Voxel.VoxelDef> defs = Registry.GetVoxelGenData().VoxelRenderDefs;
            int id = 1;
            while (id < defs.Length && (defs[id].Liquid || defs[id].Always.y + defs[id].Up.y == 0)) id++;
            if (id >= defs.Length) return;
            Note(new (int3, ushort)[]{ (int3.zero, 0) }, float3.zero);
            // The second one finds crumbs of the first
            for (int i = 0; i < 2; i++){
                _broken.Clear();
                _sources.Clear();
                Broken source = new(){ Id = (ushort)id, Light = LightAround(int3.zero, 0) };
                _broken.Add(source);
                _sources.Add(source);
                Throw(i > 0);
            }

            Clear();
            _seed = 0;
            for (int i = 0; i < Capacity; i++) _crumbs[i] = default;
            Upload(0, Capacity);
        }

        /// <summary>No crumbs any more: the world they flew in is gone, or the player is somewhere else.</summary>
        public void Clear(){
            _count = 0;
            _broken.Clear();
            _sources.Clear();
        }

        /// <summary>
        ///     Notes what an edit is about to break, while the world still holds it: the voxels it leaves empty or gives back
        ///     to a liquid, the one that was hit first. <see cref="Throw" /> lets the crumbs fly once the edit is done. This is the
        ///     only way to crumbs: what breaks several voxels at once comes through here too, for the limit of
        ///     <see cref="MostCells" />. Fills and other bulk edits do not call it.
        /// </summary>
        /// <param name="writes">The edit as the world gets it.</param>
        /// <param name="eye">Where the camera is.</param>
        public void Note(IReadOnlyList<(int3 position, ushort id)> writes, float3 eye){
            _broken.Clear();
            _sources.Clear();
            NativeArray<Voxel.VoxelDef> defs = Registry.GetVoxelGenData().VoxelRenderDefs;
            for (int i = 0; i < writes.Count; i++){
                (int3 cell, ushort after) = writes[i];
                if (after != 0 && !defs[after].Liquid) continue;
                if (!_world.TryGetVoxel(cell, out ushort id) || id == 0 || defs[id].Liquid) continue;
                if (_broken.Count == MostCells){
                    _broken.Clear();
                    return;
                }

                _broken.Add(new Broken{ Cell = cell, Id = id, ToLiquid = after != 0 });
            }

            // The first one, and of the others as many as get crumbs, spread evenly over them
            int near = 0;
            for (int i = 1; i < _broken.Count; i++)
                if (IsNear(_broken[i].Cell, eye)) near++;
            int taken = math.min(near, PerRest / Fewest), seen = 0;
            for (int i = 0; i < _broken.Count; i++){
                if (!IsNear(_broken[i].Cell, eye)) continue;
                if (i > 0 && ++seen * taken / near == (seen - 1) * taken / near) continue;
                Broken source = _broken[i];
                source.Light = LightAround(source.Cell, defs[source.Id].LightEmission);
                _sources.Add(source);
            }
        }

        private static bool IsNear(int3 cell, float3 eye){
            return math.distancesq(cell + new float3(0.5f), eye) <= Farthest * Farthest;
        }

        // Read before the edit: a big one takes the light of its chunks away until it is worked out again
        private uint LightAround(int3 cell, uint own){
            uint light = own;
            foreach (int3 side in Around)
                if (_world.TryGetLight(cell + side, out ushort l)) light = Brighter(light, l);
            return light;
        }

        /// <summary>The crumbs of what <see cref="Note" /> saw fly, and those that lay on it fall on.</summary>
        /// <param name="heldOn">This press broke something before: fewer crumbs, so that digging on stays calm.</param>
        public void Throw(bool heldOn = false){
            if (_broken.Count == 0) return;
            _break++;
            _shapes = Registry.CollisionShapes;
            DropOld();
            if (_count == 0){
                _epoch = Time.timeAsDouble;
                _bounds = new Bounds((float3)_broken[0].Cell, Vector3.zero);
            }

            DropRested();
            HurryOldest();
            int start = (_first + _count) % Capacity, all = 0, rest = PerRest;
            for (int i = 0; i < _sources.Count; i++){
                Broken source = _sources[i];
                if (i == 0) source.Crumbs = Burst(source, PerBlock, heldOn);
                else if (rest >= Fewest) rest -= source.Crumbs = Burst(source, math.clamp(rest / (_sources.Count - i), Fewest, PerBlock), heldOn);
                _sources[i] = source;
                all += source.Crumbs;
            }

            if (all > 0) Upload(start, all);
            // One pass for neighbours in the list of the same kind: a pass costs more than its crumbs
            for (int i = 0; i < _sources.Count;){
                Broken source = _sources[i];
                int count = 0;
                for (; i < _sources.Count && _sources[i].Id == source.Id; i++) count += _sources[i].Crumbs;
                if (count > 0) PickColours(source, start, count);
                start = (start + count) % Capacity;
            }

            _broken.Clear();
            _sources.Clear();
        }

        private static VoxelRegistry Registry => DataImporter.Instance.VoxelRegistry;

        /// <summary>The crumbs of one voxel, at most <paramref name="most" />.</summary>
        private int Burst(in Broken broken, int most, bool heldOn){
            int3 cell = broken.Cell;
            ushort id = broken.Id;
            VoxelRegistry registry = Registry;
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            Voxel.VoxelDef def = defs[id];
            uint faces = def.Always.y + def.Right.y + def.Left.y + def.Up.y + def.Down.y + def.Front.y + def.Back.y;
            if (faces == 0) return 0;

            VoxelTarget box = registry.TargetOf(id);
            float3 min = math.max(box.Min, 0f), size = math.max(math.min(box.Max, 1f) - min, 0.1f);
            bool plant = def.IsFoliage && !box.Collision;
            int count = math.max((int)math.round(PerBlock * math.sqrt(size.x * size.y * size.z)), Fewest);
            count = math.min(count, plant ? PerBlock / 2 : PerBlock);
            if (heldOn) count = math.max((int)math.round(count * (float)PerHeldBlock / PerBlock), Fewest);
            count = math.min(count, most);

            bool wet = false, wetAbove = false, dryBelow = false, drySide = false;
            for (int i = 0; i < 6; i++){
                int3 next = cell + Around[i];
                bool known = _world.TryGetVoxel(next, out ushort neighbour);
                _open[i] = known && IsOpen(_shapes, neighbour);
                bool liquid = known && (defs[neighbour].Liquid || defs[neighbour].InLiquid != 0);
                wet |= liquid;
                bool dry = _open[i] && !liquid;
                if (i == 2) wetAbove = liquid;
                if (i == 3) dryBelow = dry;
                drySide |= dry;
            }

            // A block on the shore, over the water or in the wall of a dry tunnel has a liquid beside it, but breaks in the open
            // air. Under water the holes the player dug before are dry too, so there the liquid above counts.
            bool inLiquid = broken.ToLiquid || wetAbove && !dryBelow || wet && !drySide;

            Random random = new(++_seed * 7919u + 13u);
            int start = MakeRoom(count);
            for (int i = 0; i < count; i++){
                float edge = Size * (plant ? PlantSize : 1f) * random.NextFloat(0.65f, 1.25f);
                float3 from = min + size * random.NextFloat3(0.1f, 0.9f);
                float3 velocity = (from - (min + 0.5f * size)) / math.max(size, 0.5f) * 2.6f + random.NextFloat3(-0.6f, 0.6f);
                velocity.y = random.NextFloat(1.2f, 3.6f) * (_open[2] ? 1f : 0.15f);
                // Out of an open side: a wall's block sends its crumbs to where there is room
                if (_open[0] != _open[1]) velocity.x = math.abs(velocity.x) * (_open[0] ? 1.4f : -1.4f);
                if (_open[4] != _open[5]) velocity.z = math.abs(velocity.z) * (_open[4] ? 1.4f : -1.4f);
                if (inLiquid) velocity *= 0.8f;

                Crumb crumb = new(){
                    Position = cell + from, Velocity = velocity, Start = Now, Birth = Now, Light = broken.Light, Size = edge,
                    Turns = random.NextUInt() & 3u, Yaw = random.NextFloat(2f * math.PI),
                    Life = Life * random.NextFloat(1f - LifeSpread, 1f + LifeSpread) * (inLiquid ? WaterLife : 1f),
                    Pair = PairOf(registry, def, random.NextUInt(faces)), InLiquid = inLiquid ? 1f : 0f
                };
                Aim(ref crumb, cell);
                _crumbs[(start + i) % Capacity] = crumb;
            }

            _bounds.Encapsulate(new Bounds((float3)cell + 0.5f, new Vector3(8f, 2f * Depth, 8f)));
            return count;
        }

        // Room beside a block: nothing solid, or something lower than a block (a slab, snow) that crumbs fly onto
        private static bool IsOpen(in CollisionShapes shapes, ushort id){
            int2 range = shapes.RangeOf(id);
            for (int i = range.x; i < range.x + range.y; i++)
                if (shapes.Box(i).Max.y > 0.99f) return false;
            return true;
        }

        /// <summary>
        ///     Works out where a crumb comes down, and turns it back at walls: at a closed side of the broken cell, and at a
        ///     block beyond that stands higher than the crumb.
        /// </summary>
        private void Aim(ref Crumb crumb, int3 cell){
            float half = 0.5f * crumb.Size;
            float2 low = (float2)cell.xz + half, high = (float2)cell.xz + 1f - half;
            float ground = FloorUnder(crumb.Position.xz, cell.y);
            bool settled = false;
            for (int round = 0; round < 6 && !settled; round++){
                float2 at = crumb.LandsAt;
                bool wall = false;
                if (!_open[0] && at.x > high.x || !_open[1] && at.x < low.x) wall |= Keep(ref crumb, 0, low.x, high.x);
                if (!_open[4] && at.y > high.y || !_open[5] && at.y < low.y) wall |= Keep(ref crumb, 2, low.y, high.y);
                at = crumb.LandsAt;
                int2 column = (int2)math.floor(at);
                if (math.any(column != cell.xz) && SolidUnder(column, cell.y, out ushort beside) == cell.y && Top(beside, new int3(column.x, cell.y, column.y), at) > crumb.Position.y - half){
                    // The other side of an edge or of a wall that stands further out
                    if (column.x != cell.x) wall |= Keep(ref crumb, 0, low.x, high.x);
                    if (column.y != cell.z) wall |= Keep(ref crumb, 2, low.y, high.y);
                    at = crumb.LandsAt;
                }

                crumb.Floor = FloorUnder(at, cell.y);
                if (crumb.InLiquid <= 0f && crumb.Floor < ground - 0.01f && !ClearsEdge(ref crumb, cell, ground)){
                    wall |= Keep(ref crumb, 0, low.x, high.x) | Keep(ref crumb, 2, low.y, high.y);
                    crumb.Floor = FloorUnder(crumb.LandsAt, cell.y);
                }

                float land = crumb.InLiquid > 0f ? 0f : Fall(crumb.Position.y - crumb.Floor - half, crumb.Velocity.y);
                settled = !wall && math.abs(land - crumb.Land) < 0.002f;
                crumb.Land = land;
            }

            if (!settled){
                // Between two grounds of different height there is no end to it: straight up and down
                crumb.Velocity.x = crumb.Velocity.z = 0f;
                crumb.Floor = FloorUnder(crumb.Position.xz, cell.y);
                if (crumb.InLiquid <= 0f) crumb.Land = Fall(crumb.Position.y - crumb.Floor - half, crumb.Velocity.y);
            }

            EndInTheAir(ref crumb, cell.y);
            crumb.Spin = math.min(crumb.Land, crumb.Life);
        }

        // A crumb without ground lives no longer than it takes to fall as far as was searched, from a cell downwards: what
        // lies deeper it would fall through
        private static void EndInTheAir(ref Crumb crumb, int searchedFrom){
            if (crumb.Floor > NoFloor || crumb.InLiquid > 0f) return;
            float fall = Fall(crumb.Position.y - (searchedFrom - Depth), crumb.Velocity.y);
            crumb.Life = math.min(crumb.Life, crumb.Start - crumb.Birth + fall);
        }

        // A crumb that comes down lower beside the broken cell must be over the edge before it is down to the cell's own
        // ground, or it would fall through the block there: it is thrown faster, and false when it would have to be too fast
        private static bool ClearsEdge(ref Crumb crumb, int3 cell, float ground){
            float half = 0.5f * crumb.Size, time = 0.95f * Fall(crumb.Position.y - ground - half, crumb.Velocity.y);
            float faster = float.MaxValue;
            for (int axis = 0; axis < 3; axis += 2){
                float speed = crumb.Velocity[axis], from = crumb.Position[axis] - cell[axis];
                float way = speed > 0f ? 1f + half - from : from + half;
                if (math.abs(speed) > 0.01f) faster = math.min(faster, way / (math.abs(speed) * time));
            }

            if (faster <= 1f) return true;
            float2 thrown = crumb.Velocity.xz * faster;
            if (!(math.lengthsq(thrown) <= FastestThrow * FastestThrow)) return false;
            crumb.Velocity.xz = thrown;
            return true;
        }

        // Slows a crumb down along one axis so that it comes down between low and high; false when it already does. As if it
        // came back from there a little, the further the faster it was, or all of them would lie in a row along the wall.
        private static bool Keep(ref Crumb crumb, int axis, float low, float high){
            float time = crumb.InLiquid > 0f ? LiquidReach : math.max(crumb.Land, 0.1f), from = crumb.Position[axis];
            float at = from + crumb.Velocity[axis] * time, over = math.max(at - high, low - at);
            if (over <= 0.001f * time) return false;
            float back = math.min(BackFromWall * over, high - low);
            crumb.Velocity[axis] = ((at > high ? high - back : low + back) - from) / time;
            return true;
        }

        /// <summary>Seconds until something thrown up at a speed is <paramref name="height" /> below where it started.</summary>
        internal static float Fall(float height, float up){
            return (up + math.sqrt(math.max(up * up + 2f * Gravity * height, 0f))) / Gravity;
        }

        /// <summary>The highest ground under a point, from the cell at <paramref name="y" /> downwards.</summary>
        private float FloorUnder(float2 at, int y){
            int2 column = (int2)math.floor(at);
            for (int cell = SolidUnder(column, y, out ushort id); cell >= y - Depth; cell = SolidUnder(column, cell - 1, out id)){
                float top = Top(id, new int3(column.x, cell, column.y), at);
                if (top > NoFloor) return top;
            }

            return NoFloor;
        }

        // The highest cell with something solid in it from y downwards, or one below y - Depth. The crumbs of a break ask for
        // the same few columns again and again, so what one found out serves the others.
        private int SolidUnder(int2 column, int y, out ushort id){
            ref Column known = ref _columns[column.x & 15 | (column.y & 15) << 4];
            if (known.Break != _break || math.any(known.At != column)) known = new Column{ At = column, Break = _break, From = y, Ground = y };
            id = 0;
            int cell = y;
            while (cell >= y - Depth){
                if (cell <= known.From && cell > known.Ground) cell = known.Ground;
                else if (cell == known.Ground && known.GroundId != 0){
                    id = known.GroundId;
                    known.From = math.max(y, known.From);
                    return cell;
                }
                else if (_world.TryGetVoxel(new int3(column.x, cell, column.y), out id) && _shapes.RangeOf(id).y > 0) break;
                else cell--;
            }

            known.From = y > known.Ground ? math.max(y, known.From) : y;
            known.Ground = cell;
            known.GroundId = cell >= y - Depth ? id : (ushort)0;
            return cell;
        }

        /// <summary>Height of what is solid of a voxel in a cell under a point of it; <see cref="NoFloor" /> for nothing.</summary>
        private float Top(ushort id, int3 cell, float2 at){
            int2 range = _shapes.RangeOf(id);
            float top = NoFloor;
            float2 inside = at - (float2)cell.xz;
            for (int i = range.x; i < range.x + range.y; i++){
                CollisionBox box = _shapes.Box(i);
                if (math.all(inside >= box.Min.xz) && math.all(inside <= box.Max.xz)) top = math.max(top, cell.y + box.Max.y);
            }

            return top;
        }

        /// <summary>Crumbs whose ground was broken fall on, those that lie there and those still in the air.</summary>
        private void DropRested(){
            float now = Now, lowest = float.MaxValue, highest = float.MinValue;
            foreach (Broken broken in _broken){
                lowest = math.min(lowest, broken.Cell.y);
                highest = math.max(highest, broken.Cell.y + 1f);
            }

            bool changed = false;
            for (int i = 0; i < _count; i++){
                int slot = (_first + i) % Capacity;
                Crumb crumb = _crumbs[slot];
                float under = crumb.Floor - 0.01f;
                if (under < lowest || under >= highest) continue; // the most by far
                float2 at = crumb.LandsAt;
                if (!LiesOnBroken(new float3(at.x, under, at.y))) continue;
                if (crumb.InLiquid > 0f) crumb.Floor = FloorUnder(at, (int)math.floor(under));
                else FallOn(ref crumb, at, now);
                _crumbs[slot] = crumb;
                changed = true;
            }

            if (changed) Upload(_first, _count);
        }

        // Up and down a crumb stays on the curve it is on; only its way to the side changes, from where it is now, or the
        // longer fall would carry it into the side of the hole
        private void FallOn(ref Crumb crumb, float2 at, float now){
            float half = 0.5f * crumb.Size;
            if (now - crumb.Start >= crumb.Land){
                crumb.Position = new float3(at.x, crumb.Floor + half, at.y);
                crumb.Velocity = 0f;
                crumb.Yaw += YawTurn;
                crumb.Start = now;
                crumb.Land = 0f;
                crumb.Spin = 0f;
            }

            bool lay = crumb.Spin <= 0f;
            float flown = now - crumb.Start, left = crumb.Land - flown;
            float2 here = crumb.Position.xz + crumb.Velocity.xz * flown, cell = math.floor(at);
            // To where it was going, but inside the hole with all of it
            float2 to = math.clamp(at, cell + half, cell + 1f - half);
            int from = (int)math.floor(crumb.Floor - 0.01f);
            crumb.Floor = FloorUnder(to, from);
            crumb.Land = Fall(crumb.Position.y - crumb.Floor - half, crumb.Velocity.y);
            float2 speed = (to - here) / math.max(crumb.Land - flown, 0.02f);
            if (math.any(math.floor(here + speed * left) != cell)){
                // From beside the hole it would come over it too late: straight down where it is
                speed = 0f;
                from = (int)math.floor(crumb.Position.y + crumb.Velocity.y * flown - 0.5f * Gravity * flown * flown);
                crumb.Floor = FloorUnder(here, from);
                crumb.Land = Fall(crumb.Position.y - crumb.Floor - half, crumb.Velocity.y);
            }

            crumb.Position.xz = here - speed * flown;
            crumb.Velocity.xz = speed;
            EndInTheAir(ref crumb, from);
            if (lay) crumb.Spin = math.min(crumb.Land, crumb.Life);
        }

        /// <summary>How far a crumb turns about the vertical while it turns over; BreakCrumbs.shader holds the same (CRUMB_YAW).</summary>
        internal const float YawTurn = 1.2f;

        private bool LiesOnBroken(float3 point){
            int3 cell = (int3)math.floor(point);
            foreach (Broken broken in _broken)
                if (broken.Cell.Equals(cell)) return true;
            return false;
        }

        // ── The ring ─────────────────────────────────────────────────────────

        private void DropOld(){
            if (_count == 0) return;
            float now = Now;
            while (_count > 0 && now - _crumbs[_first].Birth >= _crumbs[_first].Life) DropFirst(1);
        }

        private void DropFirst(int count){
            _first = (_first + count) % Capacity;
            _count -= count;
        }

        // So that none is thrown out of the full ring while it is still to be seen: the oldest beyond the reserve begin to
        // shrink now
        private void HurryOldest(){
            int many = _count - (Capacity - Reserve), from = -1, to = 0;
            float end = Now + Shrink;
            for (int i = 0; i < many; i++){
                int slot = (_first + i) % Capacity;
                Crumb crumb = _crumbs[slot];
                if (crumb.Birth + crumb.Life <= end) continue;
                crumb.Life = end - crumb.Birth;
                _crumbs[slot] = crumb;
                if (from < 0) from = i;
                to = i + 1;
            }

            if (from >= 0) Upload((_first + from) % Capacity, to - from);
        }

        // The first of the free places for some more crumbs
        private int MakeRoom(int count){
            if (_count + count > Capacity) DropFirst(_count + count - Capacity);
            int start = (_first + _count) % Capacity;
            _count += count;
            return start;
        }

        private void Upload(int start, int count){
            int whole = math.min(count, Capacity - start);
            _buffer.SetData(_crumbs, start, start, whole);
            if (whole < count) _buffer.SetData(_crumbs, 0, 0, count - whole);
        }

        // ── Colour and light ─────────────────────────────────────────────────

        private void PickColours(in Broken broken, int start, int count){
            VoxelRegistry registry = Registry;
            Voxel.VoxelDef def = registry.GetVoxelGenData().VoxelRenderDefs[broken.Id];
            MeshLayer layer = def.IsFoliage ? MeshLayer.Foliage : def.IsTransparent ? MeshLayer.Transparent : MeshLayer.Solid;
            Material material = layer == MeshLayer.Foliage ? _settings.foliageMaterial
                : layer == MeshLayer.Transparent ? _settings.cutoutMaterial : _settings.solidMaterial;
            registry.ApplyToCompute(_pickColours, 0, layer);
            _pickColours.SetBuffer(0, CrumbsId, _buffer);
            _pickColours.SetBuffer(0, ColoursId, _colours);
            _pickColours.SetInt(FirstId, start);
            _pickColours.SetInt(CountId, count);
            _pickColours.SetVector(LookId, new Vector4(OpenFaceShade(material), def.Glow));
            _pickColours.SetVector(PlaceId, (Vector3)(broken.Cell + new float3(0.5f)));
            _pickColours.Dispatch(0, (count + ColourThreads - 1) / ColourThreads, 1, 1);
        }

        /// <summary>What a voxel material multiplies a face with that nothing stands around, so the crumbs are no paler than their block.</summary>
        private static float OpenFaceShade(Material material){
            return material
                ? Mathf.Pow(Mathf.Abs(material.GetVector(AoCurveId).w * material.GetFloat(AoIntensityId)), material.GetFloat(AoPowerId))
                : 1f;
        }

        // The quad and texture of one of a voxel's faces, counted through its directions
        private static uint PairOf(VoxelRegistry registry, in Voxel.VoxelDef def, uint face){
            uint start = def.Always.x;
            if (face >= def.Always.y){
                face -= def.Always.y;
                for (int i = 0; i < 6; i++){
                    uint2 range = i switch{ 0 => def.Right, 1 => def.Left, 2 => def.Up, 3 => def.Down, 4 => def.Front, _ => def.Back };
                    start = range.x;
                    if (face < range.y) break;
                    face -= range.y;
                }
            }

            return registry.QuadTexPairs[(int)(start + face)];
        }

        // The larger of two lights in each of their four channels
        private static uint Brighter(uint a, uint b){
            uint brighter = 0;
            for (int shift = 0; shift < 16; shift += 4) brighter |= math.max(a >> shift & 15u, b >> shift & 15u) << shift;
            return brighter;
        }

        // ── Drawing ──────────────────────────────────────────────────────────

        /// <summary>Whether the shader has been made ready by a draw that shows nothing.</summary>
        internal bool IsWarm{ get; private set; }

        /// <summary>Queues the draw for a camera; does nothing while no crumb flies, but for the first time.</summary>
        public void Draw(Camera cam){
            if (!_material) return;
            if (!IsWarm && cam.cameraType == CameraType.Game){
                IsWarm = true;
                // One crumb whose life is over, where the camera is sure to see it
                if (_count == 0) Queue(cam, new Bounds(cam.transform.position, 100f * Vector3.one), 1);
            }

            if (_count == 0) return;
            DropOld();
            if (_count == 0) return;
            Queue(cam, _bounds, _count);
            Draws++;
        }

        private void Queue(Camera cam, Bounds bounds, int count){
            _material.SetFloat(NowId, Now);
            _material.SetInteger(FirstId, _first);
            RenderParams rp = new(_material){
                camera = cam, layer = 0, worldBounds = bounds, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false
            };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, Vertices, count);
        }
    }
}
