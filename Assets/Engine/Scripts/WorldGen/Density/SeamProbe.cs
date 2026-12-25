using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Density{
    /// <summary>
    ///     What the next chunk holds in the voxels right beside this one, for passes after the cave passes that open rock at the chunk's
    ///     border: every input is a pure function of the position, as in the flora's carved test (<see cref="FloraCarve" />).
    ///     Doubt goes to the fluid: a voxel that a seal turned back to rock still counts as open, or as fluid where a fluid would lie in it,
    ///     lava that dried up counts as fluid, and so does a lava tube with nothing in it. Floor pools and rimstone terraces never reach a
    ///     border column, and the river stretches run above the rock this is asked for (y 77 at least, the geodes end at y 76).
    /// </summary>
    internal static unsafe class SeamProbe{
        /// <summary>The states: rock no carver opens, air, and water or lava.</summary>
        public const byte Rock = 0, Open = 1, Fluid = 2;

        /// <summary>The <paramref name="state" /> of the <paramref name="count" /> voxels <paramref name="at" />, chunk-relative, one column outside the chunk.</summary>
        internal static void Answer<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in WorldGenConfig cfg, int2 chunk, int3* at,
            byte* state, int count, ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            if (count == 0) return;
            counters.Caves.SeamQueries += count;
            // The passes' own counters keep to their own work.
            DensityWorkCounters own = default;
            int water = math.clamp(cfg.WaterLevel, 0, DensityLayout.Height);
            int3* rock = (int3*)UnsafeUtility.Malloc(count * sizeof(int3), 16, Allocator.Temp);
            int* from = (int*)UnsafeUtility.Malloc(count * sizeof(int), 16, Allocator.Temp);
            short* tops = (short*)UnsafeUtility.Malloc(count * sizeof(short), 16, Allocator.Temp);
            byte* flags = (byte*)UnsafeUtility.Malloc(3 * count, 16, Allocator.Temp), carved = flags, held = flags + count, lava = held + count;
            FloraRing ring = FloraRing.Allocate(Allocator.Temp);
            ring.Reset(terrain, code, ref b);
            int n = 0;
            for (int i = 0; i < count; i++){
                int3 q = at[i];
                if (ring.Solid(programs, terrain, code, cfg.Seed, chunk, q.x, q.y, q.z, ref b, ref own)){
                    state[i] = Rock;
                    rock[n] = q;
                    tops[n] = ring.Heights[FloraRing.Index(q.x, q.z)];
                    from[n++] = i;
                }
                else state[i] = q.y < LocalFluid.Level(b, q.x, q.z, water) ? Fluid : Open;
            }

            if (n > 0){
                FloraCarve.Answer(programs, terrain, code, cfg.Caves, cfg.Seed, chunk, water, rock, tops, carved, n, ref b, ref own);
                // The sea caves are flooded, a volcano's chamber and pipe hold lava.
                UnsafeUtility.MemClear(held, n);
                SeaCavePass.Queries(chunk, water, rock, tops, held, n, ref b);
                VolcanoCarvePass.Queries(chunk, rock, tops, held, n, ref b);
                AquiferPass.Lavas(terrain, cfg.Caves, cfg.Seed, chunk, rock, lava, n, ref b, ref own);
                for (int i = 0; i < n; i++)
                    if (carved[i] != 0)
                        state[from[i]] = rock[i].y <= cfg.Caves.LavaLevel || (held[i] | lava[i]) != 0 ? Fluid : Open;
            }

            ring.Dispose();
            UnsafeUtility.Free(flags, Allocator.Temp);
            UnsafeUtility.Free(tops, Allocator.Temp);
            UnsafeUtility.Free(from, Allocator.Temp);
            UnsafeUtility.Free(rock, Allocator.Temp);
        }

        /// <summary>Voxels per column of <see cref="All{TPrograms}" />, from y 0.</summary>
        internal const int ProbeHeight = 128;

        /// <summary>For the tests: the states of every column beside the chunk, [side][along][y], the sides −z, −x, +z, +x.</summary>
        internal static void All<TPrograms>(TPrograms programs, in DensityTerrainGraph terrain, in GraphCode code, in WorldGenConfig cfg, int2 chunk, byte* state,
            ref DensityChunkBuffers b, ref DensityWorkCounters counters) where TPrograms : struct, IGraphPrograms{
            const int n = DensityLayout.ChunkSize, count = 4 * n * ProbeHeight;
            int3* at = (int3*)UnsafeUtility.Malloc(count * sizeof(int3), 16, Allocator.Temp);
            for (int i = 0; i < count; i++){
                int side = i / (n * ProbeHeight), along = i / ProbeHeight % n, y = i % ProbeHeight;
                at[i] = side switch{ 0 => new int3(along, y, -1), 1 => new int3(-1, y, along), 2 => new int3(along, y, n), _ => new int3(n, y, along) };
            }

            Answer(programs, terrain, code, cfg, chunk, at, state, count, ref b, ref counters);
            UnsafeUtility.Free(at, Allocator.Temp);
        }
    }
}
