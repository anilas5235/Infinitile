using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     Blocky clouds (Engine/VoxelClouds): makes the tiling cloud map once, one texel per cell, and draws the
    ///     full-screen cloud pass for every camera that shows voxels. The map holds two layers: heap clouds with a flat
    ///     underside and a stepped dome, and a thin veil far above them. The material holds the heights, cell sizes,
    ///     drift and fade; the colour comes from the sky material (<see cref="SkyPalette" />).
    /// </summary>
    public sealed class VoxelClouds : IDisposable{
        /// <summary>Cells per map edge; the clouds repeat every MapSize × cell size blocks.</summary>
        public const int MapSize = 256;

        /// <summary>Steps of the highest dome; MAX_LEVEL in VoxelClouds.shader is the same.</summary>
        public const int MaxLevel = 7;

        /// <summary>
        ///     Largest cloud in cells. A larger one is thinned from its rim until it falls apart or fits, so no single
        ///     underside covers the sky.
        /// </summary>
        public const int LargestCloud = 140;

        /// <summary>Smallest cloud in cells; smaller ones are left out.</summary>
        public const int SmallestCloud = 12;

        /// <summary>Smallest field of the veil and smallest hole in it, in cells.</summary>
        public const int SmallestVeil = 14, SmallestVeilHole = 6;

        // widest noise lattice, in cells: the map's edge must be a multiple of it
        private const int WidestLattice = 64;

        // a cell is cloud, or veil, where the noise is above these
        private const float CloudThreshold = 0.56f, VeilThreshold = 0.6f;

        // how much the threshold rises per round that thins a cloud over the largest size
        private const float ThinningStep = 0.01f;

        // height of a dome in steps: the square root of the distance to the rim times this, varied by up to ± the bump
        private const float DomeSteepness = 2.7f, DomeBump = 0.3f;

        public const uint DefaultSeed = 0x5EEDC10Du;

        private readonly Material _material;
        private Texture2D _map;

        public VoxelClouds(Material material){
            _material = material;
            _map = CreateMap(MapSize, DefaultSeed);
            Shader.SetGlobalTexture(VoxelCloudMapNameID, _map);
        }

        public void Dispose(){
            if (_map == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(_map);
            else UnityEngine.Object.DestroyImmediate(_map);
            _map = null;
        }

        /// <summary>
        ///     Queues the cloud pass for <paramref name="cam" />; <see cref="Post.VoxelGlassFeature" /> draws it right
        ///     after the skybox, before every transparent, and the clouds write their depth where they are opaque
        ///     enough. A camera without the depth texture gets no clouds, since the pass could not tell terrain in
        ///     front of a cloud.
        /// </summary>
        public void Draw(Camera cam){
            if (_map == null || _material == null || !HasDepthTexture(cam)) return;
            float size = Mathf.Max(cam.farClipPlane, 1f) * 2f;
            var rp = new RenderParams(_material){
                camera = cam,
                layer = 0,
                worldBounds = new Bounds(cam.transform.position, new Vector3(size, size, size)),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false
            };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, 3);
        }

        private static bool HasDepthTexture(Camera cam){
            if (cam.TryGetComponent(out UniversalAdditionalCameraData data)) return data.requiresDepthTexture;
            return UniversalRenderPipeline.asset != null && UniversalRenderPipeline.asset.supportsCameraDepthTexture;
        }

        /// <summary>
        ///     The cloud map: point filtered, repeating, two 8-bit channels. Red holds the steps of the cloud over the
        ///     cell and how far the clear cells are from a cloud (<see cref="WithClearDistance" />), green is 255 where
        ///     the veil is.
        /// </summary>
        public static Texture2D CreateMap(int size, uint seed){
            return CreateMap(WithClearDistance(CreateLevels(size, seed), size), CreateVeil(size, seed), size);
        }

        /// <summary>The map of the given red channel and veil.</summary>
        internal static Texture2D CreateMap(byte[] red, bool[] veil, int size){
            var texels = new byte[red.Length * 2];
            for (int i = 0; i < red.Length; i++){
                texels[2 * i] = red[i];
                texels[2 * i + 1] = veil[i] ? (byte)255 : (byte)0;
            }

            var map = new Texture2D(size, size, TextureFormat.RG16, false, true){
                name = "VoxelCloudMap",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat,
                hideFlags = HideFlags.DontSave
            };
            map.SetPixelData(texels, 0);
            map.Apply(false, true);
            return map;
        }

        /// <summary>
        ///     Steps of the heap clouds on a size × size map that tiles, row-major, 0 = clear, at most
        ///     <see cref="MaxLevel" />: single clouds of <see cref="SmallestCloud" /> to <see cref="LargestCloud" />
        ///     cells that rise from one or two steps at the rim to a dome in the middle.
        /// </summary>
        public static byte[] CreateLevels(int size, uint seed){
            CheckSize(size);
            var noise = new float[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                noise[y * size + x] = 0.65f * ValueNoise(x, y, 8, 8, size, seed) +
                                      0.35f * ValueNoise(x, y, 4, 4, size, seed + 1u);

            var cloud = new bool[noise.Length];
            bool[] rest = new bool[noise.Length], seen = new bool[noise.Length]; // both clear again after every round
            var thresholds = new Queue<(List<int> cells, float threshold)>();
            foreach (List<int> piece in Pieces(Above(noise, CloudThreshold), true, size))
                thresholds.Enqueue((piece, CloudThreshold));
            while (thresholds.Count > 0){
                (List<int> cells, float threshold) = thresholds.Dequeue();
                if (cells.Count <= LargestCloud){
                    if (cells.Count >= SmallestCloud)
                        foreach (int i in cells)
                            cloud[i] = true;
                    continue;
                }

                threshold += ThinningStep;
                foreach (int i in cells) rest[i] = noise[i] > threshold;
                foreach (List<int> piece in Pieces(rest, true, size, cells, seen)) thresholds.Enqueue((piece, threshold));
                foreach (int i in cells) rest[i] = false;
            }

            int[] rim = Distance(cloud, 4, size); // 1 at the rim
            var levels = new byte[cloud.Length];
            for (int i = 0; i < levels.Length; i++){
                if (!cloud[i]) continue;
                float bump = 1f - DomeBump + 2f * DomeBump * ValueNoise(i % size, i / size, 4, 4, size, seed + 7u);
                int level = Mathf.RoundToInt(Mathf.Sqrt(rim[i] - 0.35f) * DomeSteepness * bump);
                levels[i] = (byte)Mathf.Clamp(level, 1, MaxLevel);
            }

            return levels;
        }

        /// <summary>
        ///     The levels with every clear cell set to <see cref="MaxLevel" /> plus its distance to the nearest cloud in
        ///     cells, diagonal steps counting as one, so the shader jumps over the clear square around it. A map
        ///     without clouds stays 0.
        /// </summary>
        internal static byte[] WithClearDistance(byte[] levels, int size){
            var clear = new bool[levels.Length];
            for (int i = 0; i < clear.Length; i++) clear[i] = levels[i] == 0;
            int[] distance = Distance(clear, 8, size);
            var red = new byte[levels.Length];
            for (int i = 0; i < red.Length; i++)
                red[i] = clear[i] && distance[i] > 0
                    ? (byte)Mathf.Min(MaxLevel + distance[i], byte.MaxValue)
                    : levels[i];
            return red;
        }

        /// <summary>
        ///     Cells of the veil on a size × size map that tiles, row-major: a few connected fields, longer along x (the
        ///     drift), without single cells or small holes.
        /// </summary>
        public static bool[] CreateVeil(int size, uint seed){
            CheckSize(size);
            var veil = new bool[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++){
                float n = 0.55f * ValueNoise(x, y, 8, 4, size, seed + 21u) +
                          0.25f * ValueNoise(x, y, 4, 2, size, seed + 22u) +
                          0.2f * ValueNoise(x, y, 32, 32, size, seed + 23u);
                // wide stretches with more and with less of it
                n += 0.35f * (ValueNoise(x, y, WidestLattice, 32, size, seed + 24u) - 0.5f);
                veil[y * size + x] = n > VeilThreshold;
            }

            foreach (List<int> field in Pieces(veil, true, size))
                if (field.Count < SmallestVeil)
                    foreach (int i in field)
                        veil[i] = false;
            foreach (List<int> hole in Pieces(veil, false, size))
                if (hole.Count < SmallestVeilHole)
                    foreach (int i in hole)
                        veil[i] = true;
            return veil;
        }

        private static void CheckSize(int size){
            if (size <= 0 || (size & (size - 1)) != 0 || size % WidestLattice != 0)
                throw new ArgumentException(
                    $"The cloud map size must be a power of two of at least {WidestLattice}.", nameof(size));
        }

        private static bool[] Above(float[] noise, float threshold){
            var above = new bool[noise.Length];
            for (int i = 0; i < above.Length; i++) above[i] = noise[i] > threshold;
            return above;
        }

        /// <summary>
        ///     The connected groups of the cells that are <paramref name="value" />, over the four sides and across the
        ///     map's edges. <paramref name="among" /> names the cells to look at, all when left out.
        ///     <paramref name="seen" /> is a buffer of the map's size to work in, all false before and after.
        /// </summary>
        internal static List<List<int>> Pieces(bool[] cells, bool value, int size, List<int> among = null,
            bool[] seen = null){
            var pieces = new List<List<int>>();
            seen ??= new bool[cells.Length];
            int count = among?.Count ?? cells.Length;
            for (int k = 0; k < count; k++){
                int start = among?[k] ?? k;
                if (seen[start] || cells[start] != value) continue;
                seen[start] = true;
                var piece = new List<int>{ start };
                for (int next = 0; next < piece.Count; next++)
                    for (int side = 0; side < 4; side++){
                        int i = Neighbour(piece[next], side, size);
                        if (seen[i] || cells[i] != value) continue;
                        seen[i] = true;
                        piece.Add(i);
                    }

                pieces.Add(piece);
            }

            foreach (List<int> piece in pieces)
                foreach (int i in piece)
                    seen[i] = false;
            return pieces;
        }

        /// <summary>
        ///     Steps from each cell that is set to the nearest one that is not, 0 for the others, over the four sides or
        ///     with <paramref name="sides" /> = 8 over the corners too. All 0 when every cell is set.
        /// </summary>
        private static int[] Distance(bool[] cells, int sides, int size){
            var distance = new int[cells.Length];
            var queue = new Queue<int>();
            for (int i = 0; i < cells.Length; i++)
                if (!cells[i]) queue.Enqueue(i);
            while (queue.Count > 0){
                int from = queue.Dequeue();
                for (int side = 0; side < sides; side++){
                    int i = Neighbour(from, side, size);
                    if (!cells[i] || distance[i] != 0) continue;
                    distance[i] = distance[from] + 1;
                    queue.Enqueue(i);
                }
            }

            return distance;
        }

        // the four sides of a cell, then its four corners
        private static readonly int[] SideX = { 1, -1, 0, 0, 1, 1, -1, -1 }, SideY = { 0, 0, 1, -1, 1, -1, 1, -1 };

        // the cell next to a cell of the map, across the edges too; the size is a power of two
        private static int Neighbour(int cell, int side, int size){
            int x = (cell + SideX[side]) & (size - 1), y = (cell / size + SideY[side]) & (size - 1);
            return y * size + x;
        }

        /// <summary>
        ///     Smooth value noise, 0 to 1, on a lattice <paramref name="scaleX" /> × <paramref name="scaleY" /> cells
        ///     apart that repeats at the edge of a map of <paramref name="size" /> cells.
        /// </summary>
        private static float ValueNoise(int x, int y, int scaleX, int scaleY, int size, uint seed){
            int ix = x / scaleX, iy = y / scaleY, px = size / scaleX, py = size / scaleY;
            float fx = Smooth((x - ix * scaleX) / (float)scaleX), fy = Smooth((y - iy * scaleY) / (float)scaleY);
            float a = Lattice(ix % px, iy % py, seed), b = Lattice((ix + 1) % px, iy % py, seed);
            float c = Lattice(ix % px, (iy + 1) % py, seed), d = Lattice((ix + 1) % px, (iy + 1) % py, seed);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        private static float Smooth(float t){
            return t * t * (3f - 2f * t);
        }

        private static float Lattice(int x, int y, uint seed){
            uint h = (uint)x * 374761393u + (uint)y * 668265263u + seed * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFFu) / 16777215f;
        }
    }
}
