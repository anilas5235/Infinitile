using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Editor.Performance;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.Jobs.Light;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Graph;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Writes places of the shipped world to disk for the world tour (<c>Docs/Tools/world_tour</c>, skill
    ///     <c>world-tour</c>), which checks them block by block and finds free views in them. Sets no limits.
    ///     <c>run.py dump</c> starts it and says by environment variables what to write: <c>TOUR_OUT</c> (the folder),
    ///     <c>TOUR_SEEDS</c> (with commas), <c>TOUR_RANDOM</c> (random areas per seed) and <c>TOUR_ONLY</c> (words with
    ///     commas; only places whose name has one of them).
    ///     <para>
    ///         An area is 7 × 7 chunks round a place of <see cref="WorldLocator" /> or a random one. Written are its voxel
    ///         ids (<c>.vox</c>), the light of the inner 5 × 5 chunks (<c>.light</c>) and the surface biomes
    ///         (<c>.surface</c>), all in the order x, z, y; per seed also maps of biome, water and height with one point
    ///         every 16 blocks, and <c>regions.tsv</c>; for all seeds <c>voxels.tsv</c> (what each id is) and
    ///         <c>biomes.txt</c>. In every third area some chunks are generated again in another order: <c>dump.txt</c>
    ///         says how many differ, and there must be none.
    ///     </para>
    /// </summary>
    [Category(TestTiers.Report)]
    [Explicit(TestTiers.ReportReason)]
    [Category(TestAreas.Terrain)]
    public unsafe class WorldDumpTests{
        private const int W = 32, H = 512;
        private const int Reach = 3, Side = (2 * Reach + 1) * W, LightSide = Side - 2 * W;
        private const int MapSide = 640, MapStep = 16;

        [BurstCompile]
        private struct CopyVoxelsJob : IJobParallelFor{
            [ReadOnly] public NativeArray<int2> Chunks;
            [ReadOnly] public NativeParallelHashMap<int2, ChunkVoxelData>.ReadOnly Voxels;
            public int2 First;
            [NativeDisableParallelForRestriction] public NativeArray<ushort> Out;
            [NativeDisableParallelForRestriction] public NativeArray<byte> Surface;

            public void Execute(int i){
                ChunkVoxelData chunk = Voxels[Chunks[i]];
                int2 at = (Chunks[i] - First) * W;
                for (int x = 0; x < W; x++)
                for (int z = 0; z < W; z++){
                    int column = (at.x + x) * Side + at.y + z;
                    Surface[column] = chunk.GetSurfaceBiome(x, z);
                    for (int y = 0; y < H;){
                        int run = chunk.RunUp(new int3(x, y, z), H - y, out ushort id);
                        for (int k = 0; k < run; k++) Out[column * H + y + k] = id;
                        y += run;
                    }
                }
            }
        }

        [BurstCompile]
        private struct CopyLightJob : IJobParallelFor{
            [ReadOnly] public NativeArray<int2> Chunks;
            [ReadOnly] public NativeParallelHashMap<int2, ChunkLightData>.ReadOnly Light;
            public int2 First;
            [NativeDisableParallelForRestriction] public NativeArray<ushort> Out;

            public void Execute(int i){
                ChunkLightData chunk = Light[Chunks[i]];
                int2 at = (Chunks[i] - First) * W;
                for (int x = 0; x < W; x++)
                for (int z = 0; z < W; z++)
                for (int y = 0; y < H; y++)
                    Out[((at.x + x) * LightSide + at.y + z) * H + y] = chunk.GetLight(new int3(x, y, z));
            }
        }

        private StringBuilder _said;
        private Stopwatch _watch;
        private string _root;

        [Test]
        [Timeout(3600000)] // one hour; NUnit's default is 180 s
        public void Dump(){
            _root = Environment.GetEnvironmentVariable("TOUR_OUT") ?? Path.Combine(Directory.GetCurrentDirectory(), "Logs", "tour");
            uint[] seeds = (Environment.GetEnvironmentVariable("TOUR_SEEDS") ?? PerfWorld.Seed.ToString()).Split(',').Select(uint.Parse).ToArray();
            int random = int.Parse(Environment.GetEnvironmentVariable("TOUR_RANDOM") ?? "48");
            string[] only = (Environment.GetEnvironmentVariable("TOUR_ONLY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
            Directory.CreateDirectory(_root);
            _said = new StringBuilder();
            _watch = Stopwatch.StartNew();

            using PerfWorld world = PerfWorld.Load();
            WriteVoxels(world);
            foreach (uint seed in seeds){
                GeneratorConfig config = new(){ Voxels = world.Registry.VoxelMap, WorldGen = world.Settings.ToConfig((int)seed, world.Registry) };
                try{
                    ChunkScheduler.BindGraph(ref config.WorldGen, world.Settings, world.Graph, world.Registry);
                    string folder = Path.Combine(_root, seed.ToString());
                    Directory.CreateDirectory(folder);
                    WriteMaps(world, config, seed, folder);
                    WriteAreas(world, config, seed, folder, Places(world, config, seed, random, only));
                }
                finally{
                    config.Dispose();
                }
            }

            Say("END");
        }

        private void Say(string text){
            _said.AppendLine(FormattableString.Invariant($"{_watch.Elapsed.TotalSeconds:F1} {text}"));
            File.WriteAllText(Path.Combine(_root, "dump.txt"), _said.ToString());
        }

        private static void Save<T>(string path, NativeArray<T> data) where T : unmanaged{
            using FileStream file = new(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            file.Write(new ReadOnlySpan<byte>(data.GetUnsafeReadOnlyPtr(), data.Length * sizeof(T)));
        }

        private void WriteVoxels(PerfWorld world){
            VoxelRegistry registry = world.Registry;
            VoxelLightTable light = registry.GetLightTable();
            VoxelPlantTable plants = registry.Plants;
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            StringBuilder table = new("id\tname\tdry\torient\tcollision\tliquid\tinliquid\tlayer\thides\tfloor\tatten\temission\tsupport\thx\thy\thz\tholdson\tholder\tform_strand\tform_group\tstacked\tentry\n");
            static int Bit(bool b) => b ? 1 : 0;
            for (int i = 0; i < defs.Length; i++){
                ushort id = (ushort)i;
                Voxel.VoxelDef def = defs[i];
                int3 hold = plants.ToHolder(id);
                table.Append(string.Join("\t", i, world.VoxelNames[i], registry.DryOf(id), registry.OrientationOf(id), Bit(def.Collision), Bit(def.Liquid), def.InLiquid, def.MeshLayer,
                    Bit(def.HidesNeighbourFaces), def.FloorHeight, light.Attenuation[i], light.Emission[i], (int)plants.SupportOf(id), hold.x, hold.y, hold.z, (int)plants.HoldsOn(id), (int)plants.HolderOf(id),
                    Bit(plants.HangsOnItself(id)), Bit(plants.HoldsTogether(id)), Bit(plants.IsStacked(id)), plants.EntryOf(id))).Append('\n');
            }

            File.WriteAllText(Path.Combine(_root, "voxels.tsv"), table.ToString());
            File.WriteAllText(Path.Combine(_root, "biomes.txt"), string.Join("\n", world.BiomeNames));
        }

        private static void WriteMaps(PerfWorld world, in GeneratorConfig config, uint seed, string folder){
            float2[] points = new float2[MapSide * MapSide];
            for (int i = 0; i < points.Length; i++) points[i] = (new int2(i / MapSide, i % MapSide) - MapSide / 2) * MapStep;
            using BiomeColumns columns = BiomeColumnSampler.Sample(world.Graph, config.WorldGen.Layout, seed, points, true, waterLevel: config.WorldGen.WaterLevel);
            Save(Path.Combine(folder, "map_biome.u8"), columns.Biome);
            Save(Path.Combine(folder, "map_wet.u8"), columns.Wet);
            Save(Path.Combine(folder, "map_top.i16"), columns.Top);
        }

        /// <summary>The nearest two of everything the game can locate on the shipped seed, one on another, and random places within 8 km.</summary>
        private List<(string name, Vector3Int at)> Places(PerfWorld world, in GeneratorConfig config, uint seed, int random, string[] only){
            int each = seed == PerfWorld.Seed ? 2 : 1;
            List<(string name, Vector3Int at)> places = new();
            foreach (string target in WorldLocator.Targets(world.Graph, config.WorldGen, world.BiomeNames)){
                if (only.Length > 0 && !only.Any(word => target.Contains(word, StringComparison.OrdinalIgnoreCase))) continue;
                List<Vector3Int> found = new();
                if (!WorldLocator.TryLocate(world.Graph, config.WorldGen, world.BiomeNames, target, Vector3.zero, each, found, out string error)) Say($"{seed} {target} not found: {error}");
                for (int k = 0; k < math.min(each, found.Count); k++) places.Add(($"{target}-{k}", found[k]));
            }

            Unity.Mathematics.Random rng = new(seed * 7919 + 1);
            for (int k = 0; k < random; k++) places.Add(($"random-{k}", new Vector3Int(rng.NextInt(-8000, 8000), 0, rng.NextInt(-8000, 8000))));
            Say($"{seed} {places.Count} places");
            return places;
        }

        private void WriteAreas(PerfWorld world, in GeneratorConfig config, uint seed, string folder, List<(string name, Vector3Int at)> places){
            using NativeArray<ushort> voxels = new(Side * Side * H, Allocator.Persistent), light = new(LightSide * LightSide * H, Allocator.Persistent);
            using NativeArray<byte> surface = new(Side * Side, Allocator.Persistent);
            StringBuilder rows = new("name\tx\ty\tz\tx0\tz0\tside\tlightside\n");
            int differ = 0, compared = 0;
            for (int i = 0; i < places.Count; i++){
                (string name, Vector3Int at) = places[i];
                int2 first = (int2)math.floor(new float2(at.x, at.z) / W) - Reach;
                List<int2> chunks = new(), inner = new();
                for (int x = 0; x <= 2 * Reach; x++)
                for (int z = 0; z <= 2 * Reach; z++){
                    chunks.Add(first + new int2(x, z));
                    if (x is > 0 and < 2 * Reach && z is > 0 and < 2 * Reach) inner.Add(first + new int2(x, z));
                }

                NativeParallelHashMap<int2, ChunkVoxelData> made = Generate(world, config, chunks);
                try{
                    if (i % 3 == 0){
                        compared += 12;
                        differ += CountDifferent(world, config, made, Enumerable.Reverse(inner).Take(12).ToList(), $"{seed} {name}");
                    }

                    CopyArea(world, made, chunks, inner, first, voxels, surface, light);
                }
                finally{
                    Free(made);
                }

                Save(Path.Combine(folder, name + ".vox"), voxels);
                Save(Path.Combine(folder, name + ".light"), light);
                Save(Path.Combine(folder, name + ".surface"), surface);
                rows.Append(string.Join("\t", name, at.x, at.y, at.z, first.x * W, first.y * W, Side, LightSide)).Append('\n');
                File.WriteAllText(Path.Combine(folder, "regions.tsv"), rows.ToString());
                if (i % 20 == 0) Say($"{seed} area {i} of {places.Count}");
            }

            Say($"{seed} done, {differ} of {compared} chunks differ when they are generated again in another order");
        }

        private int CountDifferent(PerfWorld world, in GeneratorConfig config, NativeParallelHashMap<int2, ChunkVoxelData> made, List<int2> chunks, string where){
            NativeParallelHashMap<int2, ChunkVoxelData> again = Generate(world, config, chunks);
            int differ = 0;
            foreach (int2 chunk in chunks){
                if (HashOf(made[chunk]) == HashOf(again[chunk])) continue;
                differ++;
                Say($"{where} DIFFERENT chunk {chunk}");
            }

            Free(again);
            return differ;
        }

        private static void CopyArea(PerfWorld world, NativeParallelHashMap<int2, ChunkVoxelData> made, List<int2> chunks, List<int2> inner, int2 first, NativeArray<ushort> voxels, NativeArray<byte> surface,
            NativeArray<ushort> light){
            NativeArray<int2> all = new(chunks.ToArray(), Allocator.TempJob), lit = new(inner.ToArray(), Allocator.TempJob);
            NativeList<int2> jobs = new(inner.Count, Allocator.TempJob);
            jobs.AddRange(lit);
            NativeParallelHashMap<int2, ChunkLightData> lights = new(inner.Count, Allocator.Persistent);
            new LightJob{ Jobs = jobs, Chunks = made.AsReadOnly(), Table = world.Registry.GetLightTable(), Results = lights.AsParallelWriter() }.Schedule(inner.Count, 1).Complete();
            JobHandle.CombineDependencies(new CopyVoxelsJob{ Chunks = all, Voxels = made.AsReadOnly(), First = first, Out = voxels, Surface = surface }.Schedule(all.Length, 1),
                new CopyLightJob{ Chunks = lit, Light = lights.AsReadOnly(), First = first + 1, Out = light }.Schedule(lit.Length, 1)).Complete();
            foreach (KeyValue<int2, ChunkLightData> entry in lights) entry.Value.Dispose();
            lights.Dispose();
            jobs.Dispose();
            all.Dispose();
            lit.Dispose();
        }

        private static NativeParallelHashMap<int2, ChunkVoxelData> Generate(PerfWorld world, in GeneratorConfig config, List<int2> chunks){
            NativeList<int2> jobs = new(chunks.Count, Allocator.TempJob);
            foreach (int2 chunk in chunks) jobs.Add(chunk);
            NativeParallelHashMap<int2, ChunkVoxelData> results = new(chunks.Count, Allocator.Persistent);
            DensityChunkJob<ShippedNoiseGraphCode> job = new(){ Jobs = jobs, Results = results.AsParallelWriter(), Config = config, Terrain = world.Terrain };
            SlicedParallelFor.Schedule(job, jobs.Length, SlicedParallelFor.ChunksPerSlice).Complete();
            jobs.Dispose();
            return results;
        }

        private static ulong HashOf(ChunkVoxelData chunk){
            ulong hash = 1469598103934665603UL; // FNV-1a over the runs
            for (int x = 0; x < W; x++)
            for (int z = 0; z < W; z++)
            for (int y = 0; y < H;){
                int run = chunk.RunUp(new int3(x, y, z), H - y, out ushort id);
                hash = (hash ^ id) * 1099511628211UL;
                hash = (hash ^ (ulong)run) * 1099511628211UL;
                y += run;
            }

            return hash;
        }

        private static void Free(NativeParallelHashMap<int2, ChunkVoxelData> chunks){
            foreach (KeyValue<int2, ChunkVoxelData> entry in chunks) entry.Value.Dispose();
            chunks.Dispose();
        }
    }
}
