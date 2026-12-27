using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Jobs.Core;
using Engine.Scripts.VoxelConfig.Data;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.WorldGen.Biomes;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using VoxelLimits = Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Editor.Performance{
    /// <summary>
    ///     The shipped world as the game builds it, without a running game: the registry's voxel ids, the shipped settings
    ///     and the shipped noise graph. The performance suite finds and times its chunks on it.
    /// </summary>
    public sealed class PerfWorld : IDisposable{
        /// <summary>The seed of every row: the one the goal run and the shot lists use.</summary>
        public const uint Seed = 1337;

        private const string SettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        /// <summary>Half the side of <see cref="Map" /> in chunks (8 km).</summary>
        public const int MapHalf = 256;

        private int[] _map;
        private bool[] _wet;

        private PerfWorld(){ }

        public VoxelRegistry Registry{ get; private set; }
        public WorldGenSettings Settings{ get; private set; }
        public CompiledNoiseGraph Graph{ get; private set; }
        public GeneratorConfig Config{ get; private set; }
        public DensityTerrainGraph Terrain{ get; private set; }

        /// <summary>The biome names in id order.</summary>
        public string[] BiomeNames{ get; private set; }

        /// <summary>The template set each flora rule of the config places, null for the other rules.</summary>
        public string[] RuleSets{ get; private set; }

        /// <summary>The asset name per voxel id; a variant (turned, layered, in a liquid) has its base voxel's.</summary>
        public string[] VoxelNames{ get; private set; }

        public static PerfWorld Load(){
            PerfWorld world = new();
            try{
                world.Settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(SettingsPath);
                if (!world.Settings) throw new InvalidOperationException("The shipped WorldGenSettings asset is missing.");
                GraphCompileResult graph = ShippedNoiseGraph.Compile();
                if (!graph.Succeeded) throw new InvalidOperationException("The shipped graph does not compile:\n" + string.Join("\n", graph.Messages));
                world.Graph = graph.Graph;
                if (!DensityTerrainGraph.TryCreate(world.Graph, out DensityTerrainGraph terrain, out string error)) throw new InvalidOperationException(error);
                world.Terrain = terrain;
                world.Registry = LoadRegistry();
                GeneratorConfig config = new(){ Voxels = world.Registry.VoxelMap, WorldGen = world.Settings.ToConfig((int)Seed, world.Registry) };
                world.Config = config;
                ChunkScheduler.BindGraph(ref config.WorldGen, world.Settings, world.Graph, world.Registry);
                world.Config = config;
                List<Biome> biomes = world.Settings.ActiveBiomes();
                world.BiomeNames = biomes.Select(b => b.name).ToArray();
                world.RuleSets = SetsOfRules(world.Settings, biomes, config.WorldGen);
                world.VoxelNames = new string[world.Registry.GetVoxelGenData().VoxelRenderDefs.Length];
                for (int id = 0; id < world.VoxelNames.Length; id++) world.VoxelNames[id] = id > 0 && world.Registry.TryGet((ushort)id, out Voxel v) && v ? v.name : "air";
                return world;
            }
            catch{
                world.Dispose();
                throw;
            }
        }

        /// <summary>The registry of every shipped voxel package, as the game fills it.</summary>
        public static VoxelRegistry LoadRegistry(){
            VoxelDataPackage[] packages = Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages");
            if (packages.Length == 0) throw new InvalidOperationException("no VoxelDataPackage in Resources/VoxelDataPackages");
            Texture2D transparent = Resources.Load<Texture2D>("Artwork/TexErrorT");
            VoxelRegistry registry = new();
            registry.Initialize(Resources.Load<Texture2D>("Artwork/TexError"), transparent, transparent);
            foreach (VoxelDataPackage package in packages){
                foreach (Voxel voxel in package.voxel.Where(v => v)) registry.Register(package.packagePrefix, voxel);
                registry.RegisterPlants(package.plants);
            }

            registry.FinalizeRegistry();
            return registry;
        }

        public void Dispose(){
            if (Config.WorldGen.IsCreated) Config.Dispose();
            Config = default;
            Graph?.Dispose();
            Graph = null;
            Registry?.Dispose();
            Registry = null;
        }

        /// <summary>The name of a template set asset without its suffix.</summary>
        public static string SetName(TextAsset set){
            return set.name.EndsWith(PlantTemplateLibrary.SetSuffix, StringComparison.Ordinal) ? set.name[..^PlantTemplateLibrary.SetSuffix.Length] : set.name;
        }

        /// <summary>The template sets the shipped settings place: the biomes' and the volcanoes'.</summary>
        public static IEnumerable<string> ShippedSets(WorldGenSettings settings){
            return settings.ActiveBiomes().Where(b => b.FloraRules != null).SelectMany(b => b.FloraRules).Where(r => r != null && r.IsValid && r.TemplateSet).Select(r => r.TemplateSet)
                .Concat(new[]{ settings.Volcano?.DeadTrees, settings.Volcano?.PalmTrees }.Where(s => s)).Select(SetName).Distinct();
        }

        // The config keeps no names. Its rules follow the biomes' in order, so within one biome the rules of one species do too.
        private static string[] SetsOfRules(WorldGenSettings settings, List<Biome> biomes, in WorldGenConfig cfg){
            string[] sets = new string[cfg.FloraRules.Length], species = settings.FloraSpeciesNames();
            for (int b = 0; b < biomes.Count; b++){
                Biome.BiomeDef def = cfg.Biomes[b];
                Dictionary<string, Queue<string>> open = new();
                foreach (FloraRule rule in (biomes[b].FloraRules ?? new List<FloraRule>()).Where(r => r != null && r.IsValid && r.TemplateSet)){
                    string name = rule.SpeciesTree ? rule.SpeciesTree.name : rule.SpeciesStructure ? rule.SpeciesStructure.name : rule.SpeciesVoxel.name;
                    if (!open.TryGetValue(name, out Queue<string> queue)) open[name] = queue = new Queue<string>();
                    queue.Enqueue(SetName(rule.TemplateSet));
                }

                for (int i = def.floraRuleStart; i < def.floraRuleStart + def.floraRuleCount; i++)
                    if (cfg.FloraRules[i].TemplateSet >= 0)
                        sets[i] = open[species[cfg.FloraRules[i].Species]].Dequeue();
            }

            if (cfg.FloraDeadTree > 0) sets[cfg.FloraDeadTree - 1] = SetName(settings.Volcano.DeadTrees);
            if (cfg.FloraPalm > 0) sets[cfg.FloraPalm - 1] = SetName(settings.Volcano.PalmTrees);
            return sets;
        }

        /// <summary>
        ///     The biome in the middle of every chunk of the square of ± <see cref="MapHalf" /> chunks, [z][x], from the 2D
        ///     program alone; <paramref name="wet" /> tells whether water stands there.
        /// </summary>
        public int[] Map(out bool[] wet){
            if (_map == null){
                const int side = 2 * MapHalf;
                float2[] points = new float2[side * side];
                for (int i = 0; i < points.Length; i++) points[i] = MapChunk(i) * VoxelLimits.ChunkWidth + VoxelLimits.ChunkWidth / 2;
                using BiomeColumns columns = BiomeColumnSampler.Sample(Graph, Config.WorldGen.Layout, Seed, points, waterLevel: Config.WorldGen.WaterLevel);
                _map = new int[points.Length];
                _wet = new bool[points.Length];
                for (int i = 0; i < points.Length; i++){
                    _map[i] = columns.Biome[i];
                    _wet[i] = columns.Wet[i] != 0;
                }
            }

            wet = _wet;
            return _map;
        }

        /// <summary>The chunk of element <paramref name="i" /> of <see cref="Map" />.</summary>
        public static int2 MapChunk(int i){
            return new int2(i % (2 * MapHalf), i / (2 * MapHalf)) - MapHalf;
        }

        /// <summary>
        ///     Chunks <paramref name="centers" /> and, with <paramref name="rings" />, their 3 × 3 rings, built by the game's chunk job on
        ///     every worker. The caller disposes the chunks and the map.
        /// </summary>
        public NativeParallelHashMap<int2, ChunkVoxelData> Generate(IEnumerable<int2> centers, bool rings, Allocator allocator = Allocator.Persistent){
            HashSet<int2> chunks = new();
            foreach (int2 center in centers)
                if (rings)
                    for (int i = 0; i < 9; i++) chunks.Add(center + new int2(i % 3 - 1, i / 3 - 1));
                else chunks.Add(center);
            NativeList<int2> jobs = new(chunks.Count, Allocator.TempJob);
            // Its parallel writer cannot grow: room for every chunk, or the job stops at the first that does not fit.
            NativeParallelHashMap<int2, ChunkVoxelData> results = new(math.max(8, chunks.Count), allocator);
            try{
                foreach (int2 chunk in chunks) jobs.Add(chunk);
                DensityChunkJob<ShippedNoiseGraphCode> job = new(){ Jobs = jobs, Results = results.AsParallelWriter(), Config = Config, Terrain = Terrain };
                SlicedParallelFor.Schedule(job, jobs.Length, SlicedParallelFor.ChunksPerSlice).Complete();
            }
            finally{
                jobs.Dispose();
            }

            return results;
        }
    }
}
