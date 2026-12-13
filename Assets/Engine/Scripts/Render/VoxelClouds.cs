using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.Render{
    /// <summary>
    ///     Blocky clouds (Engine/VoxelClouds): makes the tiling cloud map once, one texel per cloud cell, and draws the
    ///     full-screen cloud pass for every camera that shows voxels. The material holds the height, thickness, cell
    ///     size, drift and fade; the colour comes from the sky material (<see cref="SkyPalette" />).
    /// </summary>
    public sealed class VoxelClouds : IDisposable{
        /// <summary>Cells per map edge; the clouds repeat every MapSize × cell size blocks.</summary>
        public const int MapSize = 256;

        /// <summary>Lattice spacing of the large cloud shapes, in cells.</summary>
        public const int ShapeScale = 4;

        /// <summary>Lattice spacing of the ragged edges, in cells.</summary>
        public const int EdgeScale = 2;

        /// <summary>Weight of the edge noise against the shape noise.</summary>
        public const float EdgeWeight = 0.2f;

        /// <summary>A cell is cloud where the noise is above this.</summary>
        public const float Threshold = 0.6f;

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

        /// <summary>The cloud map: R8, point filtered, repeating, 255 where a cell is cloud.</summary>
        public static Texture2D CreateMap(int size, uint seed){
            byte[] cells = CreateCells(size, seed);
            var map = new Texture2D(size, size, TextureFormat.R8, false, true){
                name = "VoxelCloudMap",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat,
                hideFlags = HideFlags.DontSave
            };
            map.SetPixelData(cells, 0);
            map.Apply(false, true);
            return map;
        }

        /// <summary>
        ///     Cloud cells of a size × size map that tiles: two octaves of value noise on lattices that divide the
        ///     size, so the noise wraps at the edges. Row-major, 255 = cloud.
        /// </summary>
        public static byte[] CreateCells(int size, uint seed){
            if (size <= 0 || (size & (size - 1)) != 0 || size % ShapeScale != 0)
                throw new ArgumentException($"The cloud map size must be a power of two of at least {ShapeScale}.",
                    nameof(size));
            var cells = new byte[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++){
                float n = (1f - EdgeWeight) * ValueNoise(x, y, ShapeScale, size / ShapeScale, seed) +
                          EdgeWeight * ValueNoise(x, y, EdgeScale, size / EdgeScale, seed + 1u);
                cells[y * size + x] = n > Threshold ? (byte)255 : (byte)0;
            }

            return cells;
        }

        /// <summary>Smooth value noise on a lattice <paramref name="scale" /> cells apart that repeats every
        ///     <paramref name="period" /> lattice points.</summary>
        private static float ValueNoise(int x, int y, int scale, int period, uint seed){
            int ix = x / scale, iy = y / scale;
            float fx = Smooth((x - ix * scale) / (float)scale), fy = Smooth((y - iy * scale) / (float)scale);
            float a = Lattice(ix, iy, period, seed), b = Lattice(ix + 1, iy, period, seed);
            float c = Lattice(ix, iy + 1, period, seed), d = Lattice(ix + 1, iy + 1, period, seed);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        private static float Smooth(float t){
            return t * t * (3f - 2f * t);
        }

        private static float Lattice(int x, int y, int period, uint seed){
            uint h = (uint)(x % period) * 374761393u + (uint)(y % period) * 668265263u + seed * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFFu) / 16777215f;
        }
    }
}
