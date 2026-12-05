using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>
    ///     P1g (WorldGen v2 §2.2, §10.11, V6g G1): right after P1, the geology facts of every chunk column from P1's
    ///     lattice, bilinear per column as every 2D value: the province with its border weights (AD-81) and the fault
    ///     side, distance and region flag (AD-83), and the datum's jump on the up side (G5). The datum (G3) and the feature
    ///     list (G2) join it later.
    /// </summary>
    internal static unsafe class GeologyPass{
        public static void Run(in GeologySlots slots, ref DensityChunkBuffers b){
            if (!slots.IsCreated) return;
            const int size = DensityLayout.LatticeSize, n = DensityLayout.ChunkSize, offset = DensityLayout.ChunkLatticeOffset;
            const int plane = size * size;
            float* a = b.Lattice + slots.ProvinceA * plane;
            float* pb = b.Lattice + slots.ProvinceB * plane;
            float* f = b.Lattice + slots.FaultField * plane;
            float* region = b.Lattice + slots.FaultRegion * plane;
            float* faultThrow = slots.FaultThrow >= 0 ? b.Lattice + slots.FaultThrow * plane : null;
            float* ct = stackalloc float[16];
            float* ca = stackalloc float[16];
            float* cb = stackalloc float[16];
            float* cf = stackalloc float[16];
            float* cr = stackalloc float[16];
            for (int cz = 0; cz < DensityLayout.CellColumns; cz++)
            for (int cx = 0; cx < DensityLayout.CellColumns; cx++){
                int l = (cz + offset) * size + cx + offset;
                GraphInterpolation.Bilinear(a[l], a[l + 1], a[l + size], a[l + size + 1], ca);
                GraphInterpolation.Bilinear(pb[l], pb[l + 1], pb[l + size], pb[l + size + 1], cb);
                GraphInterpolation.Bilinear(f[l], f[l + 1], f[l + size], f[l + size + 1], cf);
                GraphInterpolation.Bilinear(region[l], region[l + 1], region[l + size], region[l + size + 1], cr);
                if (faultThrow != null) GraphInterpolation.Bilinear(faultThrow[l], faultThrow[l + 1], faultThrow[l + size], faultThrow[l + size + 1], ct);
                else
                    for (int i = 0; i < 16; i++) ct[i] = 0f;
                for (int i = 0; i < 16; i++){
                    int lx = i & 3, lz = i >> 2;
                    int c = (cx * 4 + lx) * n + cz * 4 + lz;
                    b.Province[c] = (byte)GeologyLayer.ProvinceOf(ca[i], cb[i]);
                    b.ProvinceWeights[c] = GeologyLayer.ProvinceWeights(ca[i], cb[i]);
                    bool inside = GeologyLayer.InFaultRegion(cr[i]);
                    float2 gradient = GeologyLayer.CellGradient(f[l], f[l + 1], f[l + size], f[l + size + 1], lx * 0.25f, lz * 0.25f);
                    b.FaultSide[c] = GeologyLayer.FaultSide(cf[i]);
                    b.FaultDistance[c] = inside ? GeologyLayer.FaultDistance(cf[i], gradient) : GeologyLayer.MaxFaultDistance;
                    b.FaultRegion[c] = inside ? (byte)1 : (byte)0;
                    b.FaultThrow[c] = GeologyLayer.DatumThrow(cf[i], ct[i]);
                }
            }
        }
    }
}
