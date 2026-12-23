using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     The land volcanoes' carves (§10.18, W2-CAV-02: features carve), in two steps of the cave passes. Both read only
    ///     the chunk's feature list and the world position, so the two chunks at a seam carve the same voxels; a chunk
    ///     that lists no shape does nothing.
    ///     <list type="bullet">
    ///         <item>
    ///             <see cref="Tubes{TPrograms}" />, after the cave carver and before the sea caves and the rock skin: the lava
    ///             tubes (<see cref="LavaTubes" />), carved air like a canyon's, so the skin keeps them away from water and
    ///             the aquifer treats them as caves. Their pieces for the chunk and the flora ring round it stay in
    ///             <see cref="DensityChunkBuffers.TubeSegments" />.
    ///         </item>
    ///         <item>
    ///             <see cref="Deep" />, after the aquifer and the floor pools: the magma chamber and an active volcano's vent
    ///             pipe (<see cref="VolcanoUnderground" />, AD-219, AD-220): carved lava, the chamber full to its roof. First their
    ///             own seal: another carver's air, water or lava within <see cref="VolcanoUnderground.Shell" /> of their lava
    ///             (outside them) becomes rock, so no cave and no pool meets the lava. The aquifer never decides their voxels.
    ///         </item>
    ///     </list>
    ///     Both keep the raw carve of the flora's carved test (§11.4): their own voxels count as carved, the seal as a change after it.
    /// </summary>
    internal static unsafe class VolcanoCarvePass{
        private const int N = DensityLayout.ChunkSize;
        private const int H = DensityLayout.Height;
        private const int Blocks = DensityLayout.BlocksPerColumn;

        /// <summary>The tube pieces kept reach this far round the chunk: the flora ring's reach (28) and a margin.</summary>
        public const int Margin = 32;

        /// <summary>The most tube pieces a chunk keeps (a volcano has at most 3 × 55 + 6).</summary>
        public const int MaxSegments = 512;

        private static bool IsVolcano(ref DensityChunkBuffers b, in Feature f){
            return !f.IsMember && f.ShapeRadius > 0 && b.FeatureTypes[f.Type].Shape == (byte)FeatureShape.Volcano;
        }

        /// <summary>The most lava flows a chunk keeps: two active volcanoes hardly ever stand that close.</summary>
        public const int MaxFlows = 4;

        /// <summary>
        ///     The lava flows of the listed active volcanoes near the chunk: where rising land ends their arms (<see cref="VolcanoShapes.LavaFlow.Solve" />).
        ///     It carves nothing; the surface rules, the dress and the flora read them.
        /// </summary>
        internal static void Flows<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, ref DensityChunkBuffers b,
            ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            b.LavaFlowCount = 0;
            if (b.FeatureNodes == 0) return;
            int slot = terrain.SurfaceUnfeaturedSlot;
            if (slot < 0) return;
            int program = FeatureList.Writes(code, terrain.Graph.PlacementProgram, slot) ? terrain.Graph.PlacementProgram : terrain.Graph.LatticeProgram;
            const float near = Margin + VolcanoShapes.LavaFlow.NodeStep + 2f * VolcanoDress.TongueReach;
            float2 lo = (float2)chunk - near, hi = (float2)chunk + N + near;
            const int most = VolcanoShapes.LavaFlow.MaxNodes;
            float2* xz = stackalloc float2[most];
            int2* points = stackalloc int2[most];
            float* m = stackalloc float[most];
            for (int i = 0; i < b.FeatureCount && b.LavaFlowCount < MaxFlows; i++){
                Feature f = b.Features[i];
                if (!IsVolcano(ref b, f) || f.Activity != VolcanoShapes.Active) continue;
                VolcanoShapes.LavaFlow flow = VolcanoShapes.LavaFlow.Of(f);
                bool any = false;
                for (int arm = 0; arm < flow.Arms; arm++){
                    int nodes = flow.Nodes(f, arm, xz, points);
                    float2 nlo = xz[0], nhi = xz[0];
                    for (int j = 1; j < nodes; j++){
                        nlo = math.min(nlo, xz[j]);
                        nhi = math.max(nhi, xz[j]);
                    }

                    if (math.any(nhi < lo) || math.any(nlo > hi)) continue;
                    any = true;
                    GraphPoints.Run(programs, code, program, seed, points, nodes, &slot, 1, m, b.Registers, b.Scratch, ref counters.Graph);
                    flow.Solve(f, arm, xz, m, nodes);
                }

                if (any) b.LavaFlows[b.LavaFlowCount++] = flow;
            }
        }

        /// <summary>The lava tubes of the listed volcanoes that reach the chunk or its ring, carved into the chunk.</summary>
        internal static void Tubes<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, uint seed, int2 chunk, int seaLevel,
            int lavaLevel, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            b.TubeSegmentCount = 0;
            if (b.FeatureNodes == 0) return;
            int slot = terrain.SurfaceUnfeaturedSlot;
            if (slot < 0) return;
            int program = FeatureList.Writes(code, terrain.Graph.PlacementProgram, slot) ? terrain.Graph.PlacementProgram : terrain.Graph.LatticeProgram;
            float2 lo = chunk - Margin, hi = chunk + N + Margin;
            float2* xz = stackalloc float2[LavaTubes.MaxNodes];
            int2* points = stackalloc int2[LavaTubes.MaxNodes];
            float* m = stackalloc float[LavaTubes.MaxNodes];
            const int pieces = LavaTubes.MaxNodes + LavaTubes.SkylightMax;
            LavaTubes.Segment* built = stackalloc LavaTubes.Segment[pieces];
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (!IsVolcano(ref b, f)) continue;
                float reach = LavaTubes.Reach(f) + 8f;
                if (f.Centre.x + reach < lo.x || f.Centre.x - reach > hi.x || f.Centre.y + reach < lo.y || f.Centre.y - reach > hi.y) continue;
                int tubes = LavaTubes.Count(f);
                for (int k = 0; k < tubes; k++){
                    int nodes = LavaTubes.Nodes(f, k, xz, points);
                    if (nodes < LavaTubes.MinNodes) continue;
                    // Only a tube whose nodes come near the box reads its M.
                    float2 nlo = xz[0], nhi = xz[0];
                    for (int j = 1; j < nodes; j++){
                        nlo = math.min(nlo, xz[j]);
                        nhi = math.max(nhi, xz[j]);
                    }

                    const float pad = LavaTubes.NodeStep + LavaTubes.HalfWidthMax + LavaTubes.SkylightPad + 2f;
                    if (nhi.x + pad < lo.x || nlo.x - pad > hi.x || nhi.y + pad < lo.y || nlo.y - pad > hi.y) continue;
                    GraphPoints.Run(programs, code, program, seed, points, nodes, &slot, 1, m, b.Registers, b.Scratch, ref counters.Graph);
                    counters.Caves.VolcanoTubes++;
                    counters.Caves.TubePoints += nodes;
                    int count = LavaTubes.Build(f, k, xz, m, nodes, seaLevel, built, pieces);
                    for (int s = 0; s < count; s++){
                        built[s].Bounds(H, out int3 blo, out int3 bhi);
                        if (bhi.x < lo.x || blo.x > hi.x || bhi.z < lo.y || blo.z > hi.y) continue;
                        if (b.TubeSegmentCount >= MaxSegments){
                            counters.Caves.TubeOverflow++;
                            continue;
                        }

                        built[s].Owner = (short)i;
                        b.TubeSegments[b.TubeSegmentCount++] = built[s];
                    }
                }
            }

            counters.Caves.TubeSegments += b.TubeSegmentCount;
            for (int s = 0; s < b.TubeSegmentCount; s++){
                LavaTubes.Segment seg = b.TubeSegments[s];
                seg.Bounds(H, out int3 blo, out int3 bhi);
                int x0 = math.max(0, blo.x - chunk.x), x1 = math.min(N - 1, bhi.x - chunk.x);
                int z0 = math.max(0, blo.z - chunk.y), z1 = math.min(N - 1, bhi.z - chunk.y);
                int y0 = math.max(CavePass.FloorY + 1, blo.y), y1 = math.min(H - 1, bhi.y);
                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++){
                    int c = x * N + z, top = b.Heightmap[c];
                    byte* column = b.Solid + c * H;
                    int yTop = seg.Kind == LavaTubes.Skylight ? math.min(y1, top) : y1;
                    for (int y = y0; y <= yTop; y++){
                        if (column[y] != 1 || !seg.Contains(chunk.x + x, y, chunk.y + z, top)) continue;
                        counters.Caves.TubeVoxels++;
                        int cell = (z >> 2) * DensityLayout.CellColumns + (x >> 2);
                        b.CutCells[cell] = 1;
                        if (y <= lavaLevel){
                            column[y] = 3;
                            continue;
                        }

                        column[y] = 2;
                        b.CarvedBlocks[cell * Blocks + y / DensityLayout.BlockHeight] = 1;
                    }
                }
            }
        }

        /// <summary>The magma chambers and active vent pipes of the listed volcanoes, with their seal.</summary>
        internal static void Deep(int2 chunk, ref DensityChunkBuffers b, ref DensityWorkCounters counters){
            if (b.FeatureNodes == 0) return;
            float3* axis = stackalloc float3[H];
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (!IsVolcano(ref b, f)) continue;
                bool chamber = VolcanoUnderground.HasChamber(f), pipe = VolcanoUnderground.HasLavaPipe(f);
                if (!chamber && !pipe) continue;
                VolcanoUnderground.Chamber ch = chamber ? VolcanoUnderground.ChamberOf(f) : default;
                VolcanoUnderground.Pipe shape = VolcanoUnderground.PipeOf(f);
                int radius = shape.Radius, bottom = shape.Lowest;
                float pipeReach = radius + VolcanoUnderground.Shell + VolcanoUnderground.PipeSwing;
                float reach = math.max(chamber ? ch.HalfWidth + VolcanoUnderground.Shell : 0f, pipe ? pipeReach : 0f) + 1f;
                int x0 = math.max(0, (int)math.floor(f.Centre.x - reach) - chunk.x), x1 = math.min(N - 1, (int)math.ceil(f.Centre.x + reach) - chunk.x);
                int z0 = math.max(0, (int)math.floor(f.Centre.y - reach) - chunk.y), z1 = math.min(N - 1, (int)math.ceil(f.Centre.y + reach) - chunk.y);
                if (x0 > x1 || z0 > z1) continue;
                counters.Caves.VolcanoDeep++;
                if (pipe)
                    for (int y = math.max(0, bottom - 1); y < H; y++)
                        axis[y] = new float3(shape.Axis(y), shape.RadiusAt(y));
                int chLo = chamber ? (int)math.floor(ch.Centre.y - ch.HalfHeight - VolcanoUnderground.Shell) - 1 : H;
                int chHi = chamber ? (int)math.ceil(ch.Centre.y + ch.HalfHeight + VolcanoUnderground.Shell) + 1 : -1;
                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++){
                    int c = x * N + z, top = b.Heightmap[c];
                    int wx = chunk.x + x, wz = chunk.y + z;
                    float cx = wx - f.Centre.x, cz = wz - f.Centre.y;
                    bool nearPipe = pipe && cx * cx + cz * cz < pipeReach * pipeReach && top >= bottom;
                    int ya = math.max(CavePass.FloorY + 1, math.min(chLo, nearPipe ? bottom : H));
                    int yb = math.min(H - 1, math.max(chHi, nearPipe ? top : -1));
                    if (ya > yb) continue;
                    byte* column = b.Solid + c * H;
                    for (int y = ya; y <= yb; y++){
                        byte s = column[y];
                        if (s == 0) continue;
                        float3 p = new(wx + .5f, y + .5f, wz + .5f);
                        bool inChamber = chamber && ch.Value(p) < 1f;
                        float d2 = float.MaxValue, pr = 0f;
                        if (nearPipe && y >= bottom - 1){
                            float2 d = new float2(wx, wz) - axis[y].xy;
                            d2 = d.x * d.x + d.y * d.y;
                            pr = axis[y].z;
                        }

                        bool inPipe = y >= bottom && y <= top && d2 <= pr * pr;
                        if (!inPipe && !inChamber){
                            // The seal: another carver's air, water or lava round the chamber, and its air or water beside the
                            // pipe, becomes rock.
                            if (s < 2) continue;
                            bool shell = chamber && ch.Grown(p, VolcanoUnderground.Shell) < 1f;
                            bool beside = shell ||
                                          s != 3 && y <= top && d2 < (pr + VolcanoUnderground.Shell) * (pr + VolcanoUnderground.Shell);
                            if (!beside) continue;
                            column[y] = 1;
                            b.TrackCarve(x, y, z, s, 1);
                            counters.Caves.VolcanoSealVoxels++;
                            continue;
                        }

                        column[y] = 3;
                        // The chamber and the pipe are a carver's own space: the raw carve takes them.
                        b.ClearCarveFlip(x, y, z);
                        b.CutCells[(z >> 2) * DensityLayout.CellColumns + (x >> 2)] = 1;
                        if (inPipe) counters.Caves.PipeVoxels++;
                        else counters.Caves.ChamberVoxels++;
                    }
                }
            }
        }

        /// <summary>
        ///     The flora's carved test (§11.4) for the volcanoes: marks the <paramref name="count" /> queries (chunk-relative
        ///     terrain voxels with their columns' top terrain voxels) inside a tube piece the chunk keeps, a chamber or an
        ///     active pipe, as the owning chunk carves them.
        /// </summary>
        internal static void Queries(int2 chunk, int3* queries, short* tops, byte* carved, int count, ref DensityChunkBuffers b){
            if (b.FeatureNodes == 0) return;
            for (int q = 0; q < count; q++){
                if (carved[q] != 0) continue;
                int3 v = queries[q];
                if (v.y <= CavePass.FloorY) continue;
                int wx = chunk.x + v.x, wz = chunk.y + v.z, top = tops[q];
                if (LavaTubes.Contains(b.TubeSegments, b.TubeSegmentCount, wx, v.y, wz, top)){
                    carved[q] = 1;
                    continue;
                }

                for (int i = 0; i < b.FeatureCount; i++){
                    Feature f = b.Features[i];
                    if (!IsVolcano(ref b, f) || !VolcanoUnderground.Contains(f, wx, v.y, wz, top)) continue;
                    carved[q] = 1;
                    break;
                }
            }
        }
    }
}
