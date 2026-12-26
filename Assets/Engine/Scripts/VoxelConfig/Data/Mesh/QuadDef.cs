using System;
using Unity.Mathematics;

namespace Engine.Scripts.VoxelConfig.Data.Mesh{
    /// <summary>
    ///     One quad of a voxel model as the GPU reads it (<c>QuadData</c> in VoxelCommon.hlsl, 120 bytes): four corners
    ///     relative to the voxel origin, the basis the light and ambient occlusion step along, the corners' UVs and the
    ///     quad's flags (<see cref="QuadFlags" />). Triangles 00-01-02 and 02-01-03; the front side is the one
    ///     <see cref="normal" /> points to.
    /// </summary>
    public struct QuadDef : IEquatable<QuadDef>{
        public float3 position00;
        public float3 position01;
        public float3 position02;
        public float3 position03;
        public float3 normal;
        public float3 up;
        public float3 right;
        public float2 uv00;
        public float2 uv01;
        public float2 uv02;
        public float2 uv03;

        /// <summary>Glow, minimum block light and ambient occlusion of the quad (<see cref="QuadFlags" />).</summary>
        public uint flags;

        /// <summary>A quad from its corners and UVs; the basis follows from the corners (<see cref="CalculateBasis" />).</summary>
        public static QuadDef FromCorners(float3 p00, float3 p01, float3 p02, float3 p03, float2 uv00, float2 uv01,
            float2 uv02, float2 uv03, uint flags = 0u){
            QuadDef quad = new(){
                position00 = p00, position01 = p01, position02 = p02, position03 = p03,
                uv00 = uv00, uv01 = uv01, uv02 = uv02, uv03 = uv03, flags = flags
            };
            CalculateBasis(p00, p01, p02, p03, out quad.normal, out quad.up, out quad.right);
            return quad;
        }

        /// <summary>
        ///     Normal (p01 - p00) × (p02 - p00), the second triangle's for degenerate corners; up is the world up (forward
        ///     for a horizontal quad) made perpendicular to the normal, right completes the basis.
        /// </summary>
        public static void CalculateBasis(float3 p00, float3 p01, float3 p02, float3 p03, out float3 normal,
            out float3 up, out float3 right){
            const float epsilon = 1e-6f;
            float3 cross = math.cross(p01 - p00, p02 - p00);
            if (math.lengthsq(cross) < epsilon) cross = math.cross(p02 - p00, p03 - p00);
            normal = math.lengthsq(cross) > epsilon ? math.normalize(cross) : new float3(0f, 1f, 0f);

            float3 referenceUp = math.abs(math.dot(normal, new float3(0f, 1f, 0f))) > 0.999f
                ? new float3(0f, 0f, 1f)
                : new float3(0f, 1f, 0f);
            right = math.normalize(math.cross(referenceUp, normal));
            up = math.normalize(math.cross(normal, right));
            right *= -1f;
        }

        public bool Equals(QuadDef other){
            return position00.Equals(other.position00) && position01.Equals(other.position01) &&
                   position02.Equals(other.position02) && position03.Equals(other.position03) &&
                   normal.Equals(other.normal) && up.Equals(other.up) && right.Equals(other.right) &&
                   uv00.Equals(other.uv00) && uv01.Equals(other.uv01) && uv02.Equals(other.uv02) &&
                   uv03.Equals(other.uv03) && flags == other.flags;
        }

        public override bool Equals(object obj){
            return obj is QuadDef other && Equals(other);
        }

        public override int GetHashCode(){
            HashCode hash = new();
            hash.Add(position00);
            hash.Add(position01);
            hash.Add(position02);
            hash.Add(position03);
            hash.Add(uv00);
            hash.Add(uv01);
            hash.Add(uv02);
            hash.Add(uv03);
            hash.Add(flags);
            return hash.ToHashCode();
        }
    }

    /// <summary>
    ///     The flags word of a <see cref="QuadDef" />, read by the point builder (PointBuilder.compute):
    ///     bits 0-7 glow (the point's glow is the larger of this and the voxel's), bits 8-11 the least block light of
    ///     every corner (the part shines even in the dark), bit 12 no ambient occlusion (from the model, or set by
    ///     the baker, <see cref="NoAo" />), bit 13 inset (set by the baker, <see cref="Inset" />).
    /// </summary>
    public static class QuadFlags{
        /// <summary>Bits of the glow (QUAD_GLOW_MASK).</summary>
        public const uint GlowMask = 255u;

        /// <summary>First bit of the least block light, 4 bits (QUAD_EMISSION_SHIFT).</summary>
        public const int EmissionShift = 8;

        /// <summary>
        ///     No ambient occlusion: the quad skips the eight neighbour lookups (QUAD_FLAG_NO_AO). A model asks for it, and the
        ///     baker sets it where the lookups would never leave the voxel's own cell.
        /// </summary>
        public const uint NoAo = 4096u;

        /// <summary>
        ///     Inset (QUAD_FLAG_INSET): the quad lies flat across the whole block inside it, not on its boundary
        ///     (the top of a snow layer or a slab). Its smooth light and ambient occlusion are read around the voxel's
        ///     own cell instead of the cell in front, as Minecraft does for faces that are not flush with the block.
        ///     The baker sets it from the corners; a model never writes it.
        /// </summary>
        public const uint Inset = 8192u;

        /// <summary>The flags word of a quad with this glow (0-255), least block light (0-15) and ambient occlusion.</summary>
        public static uint Make(int glow, int lightEmission, bool ambientOcclusion){
            return ((uint)math.clamp(glow, 0, 255) & GlowMask) |
                   (uint)math.clamp(lightEmission, 0, 15) << EmissionShift |
                   (ambientOcclusion ? 0u : NoAo);
        }

        public static int Glow(uint flags){
            return (int)(flags & GlowMask);
        }

        public static int LightEmission(uint flags){
            return (int)(flags >> EmissionShift & 15u);
        }

        public static bool AmbientOcclusion(uint flags){
            return (flags & NoAo) == 0u;
        }

        public static bool IsInset(uint flags){
            return (flags & Inset) != 0u;
        }
    }
}
