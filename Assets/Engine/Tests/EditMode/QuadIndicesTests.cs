using Engine.Scripts.Render;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Every voxel layer draws through <see cref="GpuCuller.QuadIndices" />, and the vertex shader reads the index
    ///     as corner <c>id % 4</c> of point <c>id / 4</c>. A wrong index draws wrong triangles or reads past a page,
    ///     so the buffer's size and its first and last quad are pinned here.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class QuadIndicesTests{
        private const string PageCullingPath = "Assets/Engine/Shaders/Urp/ComputeShaders/PageCulling.compute";

        [Test]
        public void QuadIndices_CoverAFullBuffer_TwoTrianglesPerQuad(){
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(PageCullingPath);
            Assert.IsNotNull(shader, PageCullingPath);

            using var culler = new GpuCuller(shader);
            GraphicsBuffer indices = culler.QuadIndices;
            Assert.AreEqual(GpuCuller.QuadIndexCount, indices.count, "index count");
            Assert.AreEqual(RenderBufferSize * IndicesPerQuad, indices.count, "one quad per point of a full buffer");
            Assert.AreEqual(sizeof(uint), indices.stride, "32-bit indices: a full buffer has over 65536 corners");

            var first = new uint[IndicesPerQuad];
            indices.GetData(first, 0, 0, IndicesPerQuad);
            CollectionAssert.AreEqual(new uint[]{ 0, 1, 2, 2, 1, 3 }, first, "first quad");

            var last = new uint[IndicesPerQuad];
            indices.GetData(last, 0, indices.count - IndicesPerQuad, IndicesPerQuad);
            uint v = (uint)((RenderBufferSize - 1) * VerticesPerQuad);
            CollectionAssert.AreEqual(new[]{ v, v + 1, v + 2, v + 2, v + 1, v + 3 }, last, "last quad");
        }
    }
}
