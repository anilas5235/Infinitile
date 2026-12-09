using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Builds runtime ScriptableObjects and textures for registry tests and destroys them again in TearDown.
    ///     Everything created here lives only in memory; no asset is written to the project.
    /// </summary>
    internal sealed class RegistryTestFixtures{
        public const string Prefix = "std";
        private readonly List<Object> _created = new();

        public Texture2D CreateTexture(string name, Color32 colour){
            Texture2D tex = new(VoxelRegistry.TextureSize, VoxelRegistry.TextureSize, TextureFormat.RGBA32, false){
                name = name
            };
            Color32[] pixels = new Color32[VoxelRegistry.TextureSize * VoxelRegistry.TextureSize];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = colour;
            tex.SetPixels32(pixels);
            tex.Apply();
            _created.Add(tex);
            return tex;
        }

        /// <summary>A voxel model read from <paramref name="json" /> (Voxel.model), as a text asset in memory.</summary>
        public TextAsset CreateModel(string name, string json){
            TextAsset model = new(json){ name = name };
            _created.Add(model);
            return model;
        }

        /// <summary>One always-drawn quad over the block's back side.</summary>
        public TextAsset CreateQuadModel(string name = "Quad"){
            return CreateModel(name, "{\"elements\": [{\"from\": [0, 0, 0], \"to\": [16, 16, 0], \"faces\": {\"north\": {}}}]}");
        }

        /// <summary>A full block with the given faces (up, down, south, north, west, east), each culled on its side.</summary>
        public TextAsset CreateCubeModel(string name, params string[] faces){
            string list = string.Join(", ", System.Array.ConvertAll(faces, f => $"\"{f}\": {{\"cullface\": \"{f}\"}}"));
            return CreateModel(name, $"{{\"elements\": [{{\"from\": [0, 0, 0], \"to\": [16, 16, 16], \"faces\": {{{list}}}}}]}}");
        }

        public VoxelDataPackage CreatePackage(string prefix){
            VoxelDataPackage package = ScriptableObject.CreateInstance<VoxelDataPackage>();
            package.name = prefix + "Package";
            package.packagePrefix = prefix;
            package.voxel = new List<Voxel>();
            package.biomes = new List<Biome>();
            _created.Add(package);
            return package;
        }

        public Voxel CreateVoxel(string name, VoxelDataPackage package, TextAsset model, Texture2D all,
            MeshLayer layer = MeshLayer.Solid, bool collision = true){
            Voxel voxel = ScriptableObject.CreateInstance<Voxel>();
            voxel.name = name;
            voxel.package = package;
            voxel.model = model;
            voxel.all = all;
            voxel.meshLayer = layer;
            voxel.collision = collision;
            voxel.TextureMode = Voxel.VoxelTexMode.AllSame;
            package.voxel.Add(voxel);
            _created.Add(voxel);
            return voxel;
        }

        public Biome CreateBiome(string name, Voxel top, Voxel under, Voxel stone, float temperature = 0.5f){
            Biome biome = ScriptableObject.CreateInstance<Biome>();
            biome.name = name;
            biome.TopBlock = top;
            biome.UnderBlock = under;
            biome.StoneBlock = stone;
            biome.TargetTemperature = temperature;
            _created.Add(biome);
            return biome;
        }

        public VoxelStructure CreateStructure(string name, Voxel voxel){
            VoxelStructure structure = ScriptableObject.CreateInstance<VoxelStructure>();
            structure.name = name;
            structure.parts = new[]{ new StructurePart{ voxel = voxel, placements = new VoxelPlacement[1] } };
            _created.Add(structure);
            return structure;
        }

        /// <summary>A small, finalised voxel registry: std:air (0), std:Grass (1), std:Dirt (2), std:Stone (3).</summary>
        public VoxelRegistry CreateStandardVoxelRegistry(out VoxelDataPackage package, out Voxel[] voxels){
            package = CreatePackage(Prefix);
            TextAsset shape = CreateQuadModel();
            Texture2D tex = CreateTexture("Tex", new Color32(10, 20, 30, 255));
            voxels = new[]{
                CreateVoxel("Grass", package, shape, tex),
                CreateVoxel("Dirt", package, shape, tex),
                CreateVoxel("Stone", package, shape, tex)
            };

            return CreateVoxelRegistry(voxels);
        }

        /// <summary>A finalised voxel registry of std:air (0) and the given voxels in order.</summary>
        public VoxelRegistry CreateVoxelRegistry(params Voxel[] voxels){
            VoxelRegistry registry = new();
            registry.Initialize(
                CreateTexture("ErrSolid", new Color32(255, 0, 255, 255)),
                CreateTexture("ErrTransparent", new Color32(255, 0, 255, 128)),
                CreateTexture("ErrFoliage", new Color32(255, 0, 255, 64)));
            foreach (Voxel voxel in voxels) registry.Register(Prefix, voxel);
            registry.FinalizeRegistry();
            return registry;
        }

        public void DestroyAll(){
            foreach (Object obj in _created)
                if (obj) Object.DestroyImmediate(obj);
            _created.Clear();
        }
    }
}
