using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Engine.Scripts.Data;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.World;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     The dark smoke over the chimneys of the deep sea's vent fields (GAME-38). A chimney is found in the voxels, not in
    ///     the generator: a stack of the vents' chimney rock with water over it, the highest one around. So a broken tip
    ///     smokes from the block below. A chunk is searched once when it arrives and after each edit, a few per frame. A plume is a fixed
    ///     number of puffs whose places the shader works out from the time; a frame costs one draw while a
    ///     chimney is near and nothing otherwise.
    /// </summary>
    [BurstCompile]
    public sealed class ChimneySmoke : IDisposable{
        /// <summary>Puffs of one plume; ChimneySmoke.shader holds the same (PUFFS).</summary>
        public const int PuffsPerPlume = 36;

        /// <summary>Plumes drawn at once, the nearest ones: more than the largest vent field has chimneys.</summary>
        public const int MostPlumes = 12;

        /// <summary>No smoke further than this from the camera, in blocks; the shader thins it out over the last quarter.</summary>
        public const float Farthest = 192f;

        /// <summary>The limit in use, at most <see cref="Farthest" />.</summary>
        public static float From{ get; set; } = Farthest;

        // Chunks searched per frame, so a world that loads does not search all of them at once
        private const int ChunksPerFrame = 2;

        // Blocks of rock on top of each other that make a chimney, and how far round it the rock beside it is its own
        private const int LeastHeight = 3, Apart = 2;

        // Stacks looked at in a chunk; a chunk of the generator has fewer than half as many
        private const int MostStacks = 256, MostTips = 16;

        // A plume ends this far under the end of the water over its chimney, and is not worth it below this height
        private const float UnderSurface = 2f, LeastPlume = 2f;

        private const int Vertices = 6;

        /// <summary>A stack of chimney rock: its top block, its height, and the blocks of water over it.</summary>
        internal struct Stack{
            public int3 Top; // in the chunk
            public int Height, Water;
        }

        /// <summary>A plume as ChimneySmoke.shader reads it.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct Plume{
            public float3 Mouth; // middle of the top block's upper side
            public float Height, Radius;
            public float Start; // when it began to rise
            public float Seed;
            public float Unused;
        }

        private struct Found{
            public int2 Chunk;
            public int3 Tip;
            public Plume Plume;
        }

        private static readonly int PlumesId = Shader.PropertyToID("_Plumes");
        private static readonly int NowId = Shader.PropertyToID("_SmokeNow");
        private static readonly int FarthestId = Shader.PropertyToID("_SmokeFarthest");

        private readonly VoxelWorld _world;
        private readonly Queue<int2> _waiting = new(2048);
        private readonly HashSet<int2> _isWaiting = new(2048);
        private readonly List<Found> _found = new(64);
        private readonly Plume[] _near = new Plume[MostPlumes];
        private readonly float[] _distances = new float[MostPlumes];
        private Material _material;
        private GraphicsBuffer _buffer;
        private readonly Stack[] _tips = new Stack[MostTips];
        private Bounds _bounds;
        private double _epoch;

        public ChimneySmoke(Shader shader, VoxelWorld world){
            _world = world;
            _material = new Material(shader){ hideFlags = HideFlags.HideAndDontSave };
            try{
                _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MostPlumes, Marshal.SizeOf<Plume>());
                _material.SetBuffer(PlumesId, _buffer);
            }
            catch{
                Dispose(); // nobody holds it yet
                throw;
            }
        }

        /// <summary>Plumes drawn now, at most <see cref="MostPlumes" />.</summary>
        public int Plumes{ get; private set; }

        /// <summary>Chunks still to be searched, for tests.</summary>
        internal int Waiting => _waiting.Count;

        /// <summary>Draws made since the start, for tests.</summary>
        internal int Draws{ get; private set; }

        /// <summary>Plume <paramref name="index" /> of the drawn ones, for tests.</summary>
        internal Plume At(int index) => _near[index];

        // Counted from the first plume after none, so the shader's time stays small and exact
        private float Now => (float)(Time.timeAsDouble - _epoch);

        public void Dispose(){
            _buffer?.Dispose();
            _buffer = null;
            if (_material) CoreUtils.Destroy(_material);
            _material = null;
            Plumes = 0;
        }

        // ── Finding the chimneys ─────────────────────────────────────────────

        /// <summary>The voxels of a chunk are new or have changed: it is searched in one of the next frames.</summary>
        public void Look(int2 chunk){
            if (_isWaiting.Add(chunk)) _waiting.Enqueue(chunk);
        }

        /// <summary>A chunk is gone, its smoke with it.</summary>
        public void Forget(int2 chunk){
            for (int i = _found.Count - 1; i >= 0; i--)
                if (_found[i].Chunk.Equals(chunk)) _found.RemoveAt(i);
        }

        /// <summary>Searches some of the waiting chunks and takes the plumes nearest to <paramref name="eye" />.</summary>
        public void Update(float3 eye){
            if (_waiting.Count > 0)
                using (VoxelProfilerMarkers.SmokeSearch.Auto())
                    for (int i = 0; i < ChunksPerFrame && _waiting.Count > 0; i++) Search(_waiting.Dequeue());
            Choose(eye);
        }

        private unsafe void Search(int2 position){
            _isWaiting.Remove(position);
            if (_world.ChunkManager == null || !_world.ChunkManager.TryGetChunk(position, out Chunk chunk)) return;
            (ushort rock, ushort water) = _world.ChimneyVoxels;
            int count = 0;
            if (rock != 0)
                fixed (Stack* tips = _tips) count = FindTips(chunk.VoxelData.Data, rock, water, tips, MostTips);
            int old = _found.Count;
            for (int i = 0; i < count; i++) Add(position, _tips[i], old);
            for (int i = old - 1; i >= 0; i--)
                if (_found[i].Chunk.Equals(position)) _found.RemoveAt(i);
        }

        // One that was there before an edit, perhaps a block higher, goes on smoking
        private void Add(int2 chunk, in Stack stack, int old){
            int3 tip = stack.Top + new int3(chunk.x * ChunkWidth, 0, chunk.y * ChunkDepth);
            float room = stack.Water - UnderSurface;
            if (room < LeastPlume) return;
            if (_found.Count == 0) _epoch = Time.timeAsDouble;
            float start = Now, seed = math.frac(math.hash(tip.xz) * 2.3283064e-10f);
            for (int i = 0; i < old; i++){
                Found before = _found[i];
                if (!before.Chunk.Equals(chunk) || math.distancesq(before.Tip.xz, tip.xz) > Apart * Apart) continue;
                start = before.Plume.Start;
                seed = before.Plume.Seed;
            }

            // A tall chimney has the big plume
            float tall = math.saturate((stack.Height - 4) / 8f);
            _found.Add(new Found{
                Chunk = chunk, Tip = tip, Plume = new Plume{
                    Mouth = tip + new float3(.5f, 1f, .5f), Height = math.min(math.lerp(8f, 15f, tall), room), Radius = math.lerp(.62f, 1.05f, tall), Start = start, Seed = seed
                }
            });
        }

        /// <summary>
        ///     The chimneys' tips in a chunk: of the stacks of <paramref name="rock" /> with <paramref name="water" /> over them
        ///     those with no higher one beside them. One that begins above the tip is the foot of another chimney on higher
        ///     ground. A tip's height reaches down to the lowest foot beside it.
        /// </summary>
        [BurstCompile]
        internal static unsafe int FindTips(in UnsafeIntervalList<ushort> voxels, ushort rock, ushort water, Stack* tips, int most){
            int count = 0;
            NativeArray<Stack> stacks = default;
            int found = 0, from = 0, nodes = voxels.CompressedLength;
            for (int i = 0; i < nodes - 1 && found < MostStacks; i++){
                UnsafeIntervalList<ushort>.Node node = voxels.NodeAt(i);
                int bottom = from;
                from = node.Count;
                if (node.Value != rock || node.Count - bottom < LeastHeight) continue;
                UnsafeIntervalList<ushort>.Node over = voxels.NodeAt(i + 1);
                int column = bottom / ChunkHeight, columnEnd = (column + 1) * ChunkHeight;
                if (over.Value != water || node.Count >= columnEnd) continue;
                if (!stacks.IsCreated) stacks = new NativeArray<Stack>(MostStacks, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                stacks[found++] = new Stack{
                    Top = new int3(column / ChunkDepth, node.Count - 1 - column * ChunkHeight, column % ChunkDepth),
                    Height = node.Count - bottom, Water = math.min(over.Count, columnEnd) - node.Count
                };
            }

            for (int i = 0; i < found && count < most; i++){
                Stack tip = stacks[i];
                bool highest = true;
                int foot = tip.Top.y - tip.Height;
                for (int j = 0; j < found && highest; j++){
                    Stack other = stacks[j];
                    if (math.distancesq(other.Top.xz, tip.Top.xz) > Apart * Apart) continue;
                    if (other.Top.y - other.Height > tip.Top.y || tip.Top.y - tip.Height > other.Top.y) continue;
                    highest = other.Top.y < tip.Top.y || other.Top.y == tip.Top.y && j >= i;
                    foot = math.min(foot, other.Top.y - other.Height);
                }

                if (!highest) continue;
                tip.Height = tip.Top.y - foot;
                tips[count++] = tip;
            }

            if (stacks.IsCreated) stacks.Dispose();
            return count;
        }

        // ── Drawing ──────────────────────────────────────────────────────────

        // The nearest ones, sorted in as they come; there are hardly ever more than a handful
        private void Choose(float3 eye){
            Plumes = 0;
            foreach (Found one in _found){
                float distance = math.distancesq(one.Plume.Mouth, eye);
                if (distance >= From * From || Plumes == MostPlumes && distance >= _distances[MostPlumes - 1]) continue;
                int at = Plumes == MostPlumes ? MostPlumes - 1 : Plumes++;
                for (; at > 0 && _distances[at - 1] > distance; at--){
                    _distances[at] = _distances[at - 1];
                    _near[at] = _near[at - 1];
                }

                _distances[at] = distance;
                _near[at] = one.Plume;
            }

            if (Plumes == 0) return;
            for (int i = 0; i < Plumes; i++){
                Plume plume = _near[i];
                Bounds bounds = new((Vector3)plume.Mouth + new Vector3(0f, .5f * plume.Height, 0f), new Vector3(1.4f * plume.Height, 1.3f * plume.Height + 2f, 1.4f * plume.Height));
                if (i == 0) _bounds = bounds;
                else _bounds.Encapsulate(bounds);
            }

            _buffer.SetData(_near, 0, 0, Plumes);
        }

        /// <summary>Queues the draw for a camera; does nothing without a chimney near.</summary>
        public void Draw(Camera cam){
            if (Plumes == 0 || !_material) return;
            _material.SetFloat(NowId, Now);
            _material.SetFloat(FarthestId, From);
            RenderParams rp = new(_material){
                camera = cam, layer = 0, worldBounds = _bounds, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false
            };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, Vertices, Plumes * PuffsPerPlume);
            Draws++;
        }
    }
}
