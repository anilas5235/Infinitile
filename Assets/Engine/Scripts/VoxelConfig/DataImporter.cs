using System;
using System.Collections.Generic;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.Settings;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using UnityEngine;
using Biome = Engine.Scripts.VoxelConfig.Data.Generation.Biome;
using FixedString32Bytes = Unity.Collections.FixedString32Bytes;

namespace Engine.Scripts.VoxelConfig{
    /// <summary>
    ///     Loads all <see cref="VoxelDataPackage" /> assets from Resources, registers their definitions in the
    ///     <see cref="VoxelRegistry" />, and updates the world's voxel materials (from its
    ///     <see cref="RendererSettings" />) with texture atlas and mesh layer information.
    ///     The singleton lifecycle controls the registry lifetime.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public class DataImporter : Singleton<DataImporter>{
        public VoxelWorld world;

        private Dictionary<FixedString32Bytes, VoxelDataPackage> _voxelPackages;

        /// <summary>
        ///     Registry containing all registered <see cref="Voxel" /> instances.
        /// </summary>
        public VoxelRegistry VoxelRegistry{ get; } = new();

        public BiomeRegistry BiomeRegistry{ get; } = new();

        /// <summary>
        ///     The voxel texture filter mode the player picked (the game's video settings), used instead of the
        ///     settings asset's <see cref="RendererSettings.textureFilter" /> mode when the render data is set up; the
        ///     anisotropic level always stays the asset's. Null keeps the asset's mode. A measurement run or a test
        ///     (<see cref="AutomatedRun" />) ignores it. Set before the world loads, or through
        ///     <see cref="ChangeTextureFilterMode" />.
        /// </summary>
        public static VoxelTextureFilterMode? RequestedTextureFilterMode{ get; set; }

        /// <summary>
        ///     Switches the voxel texture filter mode of the running world at once (with the asset's anisotropic level)
        ///     and keeps it as <see cref="RequestedTextureFilterMode" /> for a world built later.
        /// </summary>
        public void ChangeTextureFilterMode(VoxelTextureFilterMode mode){
            RequestedTextureFilterMode = mode;
            if (VoxelRegistry.IsFinalized) VoxelRegistry.SetTextureFilter(TextureFilterFor(mode));
        }

        /// <summary><paramref name="mode" /> with the settings asset's anisotropic level.</summary>
        private VoxelTextureFilter TextureFilterFor(VoxelTextureFilterMode mode){
            return new VoxelTextureFilter(mode, world.Settings.Renderer.textureFilter.anisoLevel);
        }

        public VoxelStructureRegistry VoxelStructureRegistry{ get; } = new();

        /// <summary>
        ///     Loads packages, registers voxels and updates materials when the importer is created, and then starts the
        ///     world. When any of it fails, the world stays off and <see cref="WorldFailure" /> knows why.
        /// </summary>
        protected override void Awake(){
            base.Awake();
            WorldFailure.Clear();
            try{
                _voxelPackages = FindPackages();
                LoadVoxels();
                LoadBioms();
                LoadVoxelStructures();
                SetUpRenderData();
                SetUpGenerationData();
                // An error in the Awake of the world or its renderer does not come back here; they report it themselves
                world.gameObject.SetActive(true);
            }
            catch (Exception e){
                WorldFailure.Report<DataImporter>(e);
            }

            if (WorldFailure.Happened && world) world.gameObject.SetActive(false);
        }

        /// <summary>
        ///     Disposes the registry when the importer is destroyed.
        /// </summary>
        protected override void OnDestroy(){
            base.OnDestroy();
            // The chunk and light jobs read the registries; the world may still have them running when the scene
            // unloads and this importer is destroyed first.
            if (world) world.WaitForJobs();
            VoxelRegistry.Dispose();
            BiomeRegistry.Dispose();
            VoxelStructureRegistry.Dispose();
        }

        private Dictionary<FixedString32Bytes, VoxelDataPackage> FindPackages(){
            Dictionary<FixedString32Bytes, VoxelDataPackage> packages = new();

            VoxelDataPackage[] voxelDataPackages = Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages");

            if (voxelDataPackages == null || voxelDataPackages.Length == 0)
                throw new InvalidOperationException("No VoxelDataPackage found in Resources/VoxelDataPackages.");

            foreach (VoxelDataPackage package in voxelDataPackages){
                if (!VoxelNames.TryMake(package.packagePrefix, out FixedString32Bytes prefix)){
                    VoxelEngineLogger.Error<DataImporter>(
                        $"VoxelDataPackage prefix '{package.packagePrefix}' exceeds the maximum length of {VoxelNames.MaxBytes} bytes. Package will be ignored.");
                    continue;
                }

                if (prefix.IsEmpty){
                    VoxelEngineLogger.Warn<DataImporter>("VoxelDataPackage prefix is empty. Package will be ignored.");
                    continue;
                }

                packages.Add(prefix, package);
            }

            VoxelEngineLogger.Info<DataImporter>($"Found {packages.Count} valid packages.");

            return packages;
        }

        private void LoadVoxels(){
            Texture2D texError = Resources.Load<Texture2D>("Artwork/TexError");
            Texture2D texErrorT = Resources.Load<Texture2D>("Artwork/TexErrorT");
            VoxelRegistry.Initialize(texError, texErrorT, texErrorT);

            foreach ((FixedString32Bytes prefix, VoxelDataPackage package) in _voxelPackages){
                foreach (Voxel definition in package.voxel){
                    if (!definition){
                        VoxelEngineLogger.Warn<DataImporter>("Found null VoxelDefinition in package: " + prefix);
                        continue;
                    }

                    VoxelRegistry.Register(prefix, definition);
                }

                VoxelRegistry.RegisterPlants(package.plants);
            }
        }

        private void LoadBioms(){
            BiomeRegistry.Initialize();

            foreach ((FixedString32Bytes prefix, VoxelDataPackage package) in _voxelPackages){
                foreach (Biome biome in package.biomes){
                    if (!biome){
                        VoxelEngineLogger.Warn<DataImporter>("Found null BiomeDefinition in package: " + prefix);
                        continue;
                    }

                    BiomeRegistry.Register(prefix, biome);
                }
            }
        }

        private void LoadVoxelStructures(){
            VoxelStructureRegistry.Initialize();

            foreach ((FixedString32Bytes prefix, VoxelDataPackage package) in _voxelPackages){
                foreach (VoxelStructure structure in package.structures){
                    if (!structure){
                        VoxelEngineLogger.Warn<DataImporter>(
                            "Found null VoxelStructureDefinition in package: " + prefix);
                        continue;
                    }

                    VoxelStructureRegistry.Register(prefix, structure);
                }
            }
        }

        private void SetUpRenderData(){
            VoxelRegistry.FinalizeRegistry();

            // The renderer draws with these materials, so they are the only reference to them.
            RendererSettings materials = world.Settings.Renderer;
            VoxelRegistry.ApplyToMaterial(materials.solidMaterial, MeshLayer.Solid);
            VoxelRegistry.ApplyToMaterial(materials.transparentMaterial, MeshLayer.Transparent);
            VoxelRegistry.ApplyToMaterial(materials.cutoutMaterial, MeshLayer.Transparent);
            VoxelRegistry.ApplyToMaterial(materials.foliageMaterial, MeshLayer.Foliage);
            VoxelRegistry.SetTextureFilter(!AutomatedRun.Active && RequestedTextureFilterMode is{ } picked
                ? TextureFilterFor(picked)
                : materials.textureFilter);
        }

        private void SetUpGenerationData(){
            BiomeRegistry.FinalizeRegistry(VoxelRegistry);
            VoxelStructureRegistry.FinalizeRegistry(VoxelRegistry);
        }

        /// <summary>
        ///     Creates a <see cref="GeneratorConfig" /> with resolved voxel IDs for procedural world generation.
        /// </summary>
        /// <returns>Filled generator configuration structure.</returns>
        public GeneratorConfig CreateConfig(){
            GeneratorConfig config = new(){
                Voxels = VoxelRegistry.VoxelMap,
                View = VoxelRegistry.ViewTable
            };

            return config;
        }
    }
}
