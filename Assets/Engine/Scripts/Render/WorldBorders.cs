using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Engine.Scripts.Utils;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Render{
    /// <summary>What <see cref="WorldBorders" /> draws.</summary>
    public enum BorderMode{
        Off,

        /// <summary>The chunk of the camera with a grid of 8 blocks on its sides, and the corners of the chunks round it, joined below and above the camera.</summary>
        Chunks,

        /// <summary>The partitions round the camera, its own one stronger, and the corners of their chunks.</summary>
        Partitions
    }

    /// <summary>
    ///     Lines in the world along the borders of chunks and partitions round the camera, for looking at what the engine
    ///     does per chunk or partition (console command borders). One draw; the lines change only when the camera comes to
    ///     another partition. They get fainter with the distance. While it is off nothing is drawn, and nothing is held.
    /// </summary>
    public sealed class WorldBorders : IDisposable{
        /// <summary>Blocks between two lines of the grid on the sides of the camera's chunk.</summary>
        internal const int GridStep = 8;

        /// <summary>Chunks to each side of the camera's that are shown when nothing else is asked for.</summary>
        public const int DefaultChunks = 4;

        /// <summary><see cref="DefaultChunks" /> for partitions, also up and down.</summary>
        public const int DefaultPartitions = 2;

        private const int VerticesPerLine = 6;

        /// <summary>The look of a line; WorldBorders.shader holds a colour and a width for each.</summary>
        internal enum LineKind{ Grid, Own, Neighbour, Partition, OwnPartition }

        /// <summary>A line as WorldBorders.shader reads it: the ends, and its kind in the first one's w.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct Line{
            public float4 From, To;

            public Line(float3 from, float3 to, LineKind kind){
                From = new float4(from, (float)kind);
                To = new float4(to, 0f);
            }
        }

        private static readonly int LinesId = Shader.PropertyToID("_BorderLines");
        private static readonly int ReachId = Shader.PropertyToID("_BorderReach");

        private readonly Shader _shader;
        private readonly List<Line> _lines = new();
        private Material _material;
        private GraphicsBuffer _buffer;
        private int3 _partition;
        private BorderMode _filled;
        private int _filledRings;

        public WorldBorders(Shader shader){
            _shader = shader;
        }

        /// <summary>What is drawn; off until the console asks for it.</summary>
        public static BorderMode Mode{ get; private set; }

        /// <summary>How many chunks or partitions to each side of the camera's are shown.</summary>
        public static int Rings{ get; private set; }

        /// <summary>Lines drawn now, for tests.</summary>
        internal int Lines => _material ? _lines.Count : 0;

        /// <summary>Sets what is drawn, and how far.</summary>
        public static void Show(BorderMode mode, int rings){
            Mode = mode;
            Rings = math.max(rings, 0);
        }

        public void Dispose(){
            _buffer?.Dispose();
            _buffer = null;
            if (_material) CoreUtils.Destroy(_material);
            _material = null;
            _lines.Clear();
            _lines.TrimExcess();
            _filled = BorderMode.Off;
        }

        /// <summary>
        ///     Queues the draw for a camera. The lines lie round the game's main camera; every other one (the Scene view) shows
        ///     the same.
        /// </summary>
        public void Draw(Camera cam){
            if (Mode == BorderMode.Off){
                if (_material) Dispose();
                return;
            }

            bool main = cam.cameraType == CameraType.Game && cam.CompareTag("MainCamera");
            if (main) Follow(cam.transform.position);
            if (!_material) return;
            RenderParams rp = new(_material){
                camera = cam, layer = 0, worldBounds = new Bounds(cam.transform.position, Vector3.one * 4096f),
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false
            };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, _lines.Count * VerticesPerLine);
        }

        private void Follow(float3 eye){
            int3 partition = (int3)math.floor(eye / PartitionWidth);
            if (_material && _filled == Mode && _filledRings == Rings && partition.Equals(_partition)) return;
            if (!_material) _material = new Material(_shader){ hideFlags = HideFlags.HideAndDontSave };
            _partition = partition;
            _filled = Mode;
            _filledRings = Rings;
            Fill(_lines, Mode, Rings, partition);
            if (_buffer == null || _buffer.count < _lines.Count){
                _buffer?.Dispose();
                _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _lines.Count, Marshal.SizeOf<Line>());
                _material.SetBuffer(LinesId, _buffer);
            }

            _material.SetFloat(ReachId, (Rings + 1) * ChunkWidth);
            _buffer.SetData(_lines);
        }

        /// <summary>
        ///     Writes the lines for a camera in <paramref name="partition" /> (which may lie above or below the world). Later
        ///     ones are drawn over earlier ones.
        /// </summary>
        internal static void Fill(List<Line> into, BorderMode mode, int rings, int3 partition){
            into.Clear();
            if (mode == BorderMode.Off) return;
            void Add(int3 from, int3 to, LineKind kind) => into.Add(new Line(from, to, kind));

            int3 low = partition * PartitionWidth; // the camera's partition, inside the world
            low.y = math.clamp(low.y, 0, ChunkHeight - PartitionHeight);
            int up = mode == BorderMode.Partitions ? rings : 1;
            int bottom = math.max(low.y - up * PartitionHeight, 0), top = math.min(low.y + (up + 1) * PartitionHeight, ChunkHeight);
            int3 origin = new(low.x, 0, low.z);

            // A net of the borders at each partition plane; round chunks only at the floor and the ceiling of the camera's partition
            int first = -rings * ChunkWidth, last = (rings + 1) * ChunkWidth;
            bool chunks = mode == BorderMode.Chunks;
            for (int y = chunks ? low.y : bottom; y <= (chunks ? low.y + PartitionHeight : top); y += PartitionHeight)
            for (int s = first; s <= last; s += ChunkWidth){
                LineKind kind = chunks ? LineKind.Neighbour : LineKind.Partition;
                Add(origin + new int3(first, y, s), origin + new int3(last, y, s), kind);
                Add(origin + new int3(s, y, first), origin + new int3(s, y, last), kind);
            }

            if (chunks){
                for (int side = 0; side < 4; side++){
                    int3 a = origin + Corner(side), b = origin + Corner(side + 1), way = (b - a) / ChunkWidth;
                    for (int s = GridStep; s < ChunkWidth; s += GridStep) Add(a + way * s, a + way * s + new int3(0, ChunkHeight, 0), LineKind.Grid);
                    for (int y = bottom; y <= top; y += GridStep) Add(a + new int3(0, y, 0), b + new int3(0, y, 0), LineKind.Grid);
                }
            }

            for (int x = first; x <= last; x += ChunkWidth)
            for (int z = first; z <= last; z += ChunkWidth){
                bool own = x is 0 or ChunkWidth && z is 0 or ChunkWidth;
                Add(origin + new int3(x, 0, z), origin + new int3(x, ChunkHeight, z), own ? LineKind.Own : LineKind.Neighbour);
            }

            if (mode == BorderMode.Partitions)
                for (int side = 0; side < 4; side++){
                    int3 a = low + Corner(side), b = low + Corner(side + 1), height = new(0, PartitionHeight, 0);
                    Add(a, b, LineKind.OwnPartition);
                    Add(a + height, b + height, LineKind.OwnPartition);
                    Add(a, a + height, LineKind.OwnPartition);
                }
        }

        // The corners of a chunk's square, once round
        private static int3 Corner(int i){
            return new int3((i & 3) is 1 or 2 ? ChunkWidth : 0, 0, (i & 3) >= 2 ? ChunkWidth : 0);
        }
    }
}
