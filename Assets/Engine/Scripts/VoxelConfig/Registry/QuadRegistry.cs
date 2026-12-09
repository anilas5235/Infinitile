using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Unity.Mathematics;

namespace Engine.Scripts.VoxelConfig.Registry{
    /// <summary>
    ///     The runtime quad array of the voxel models: every distinct baked quad once, in the order first registered, its
    ///     index the quad id the points carry (16 bits).
    /// </summary>
    public class QuadRegistry{
        private readonly Dictionary<QuadDef, ushort> _ids;
        private readonly List<QuadDef> _quads;

        public QuadRegistry(int initCapacity){
            _ids = new Dictionary<QuadDef, ushort>(initCapacity);
            _quads = new List<QuadDef>(initCapacity);
        }

        /// <summary>Number of distinct quads registered.</summary>
        public int Count => _quads.Count;

        /// <summary>The registered quads by id; set by <see cref="PrepareArray" />.</summary>
        public QuadDef[] QuadArray{ get; private set; }

        /// <summary>The id of <paramref name="quad" />, registering it when no equal quad is registered yet.</summary>
        public ushort Register(QuadDef quad){
            if (_ids.TryGetValue(quad, out ushort id)) return id;
            if (_quads.Count > ushort.MaxValue) throw new InvalidOperationException("Quad registry is full (65536).");
            id = (ushort)_quads.Count;
            _ids.Add(quad, id);
            _quads.Add(quad);
            return id;
        }

        /// <summary>The id of <paramref name="quad" /> turned about the voxel centre (<see cref="Rotate" />).</summary>
        public ushort RegisterRotated(QuadDef quad, int3x3 rotation){
            return Register(rotation.Equals(int3x3.identity) ? quad : Rotate(quad, rotation));
        }

        /// <summary>
        ///     A quad turned about the voxel centre (0.5, 0.5, 0.5); exact for the integer rotations of the orientations.
        ///     Positions, normal, up and right turn; the UVs and flags stay with their corners, so the texture turns with
        ///     the quad and the ambient occlusion and corner light stay aligned with it.
        /// </summary>
        public static QuadDef Rotate(QuadDef quad, int3x3 rotation){
            float3x3 r = rotation;
            float3 centre = new(0.5f);
            quad.position00 = math.mul(r, quad.position00 - centre) + centre;
            quad.position01 = math.mul(r, quad.position01 - centre) + centre;
            quad.position02 = math.mul(r, quad.position02 - centre) + centre;
            quad.position03 = math.mul(r, quad.position03 - centre) + centre;
            quad.normal = math.mul(r, quad.normal);
            quad.up = math.mul(r, quad.up);
            quad.right = math.mul(r, quad.right);
            return quad;
        }

        /// <summary>Builds the runtime quad array from the registered quads.</summary>
        public void PrepareArray(){
            QuadArray = _quads.ToArray();
        }
    }
}
