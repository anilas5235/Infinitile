using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Data;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;
using Object = UnityEngine.Object;
using O = Engine.Scripts.VoxelConfig.Data.Voxel.VoxelOrientation;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Four real chunks of stone up to y 31 with the shipped voxels, and clicks and breaks in them through
    ///     <see cref="PlantEdit" />, as the player makes them.
    /// </summary>
    public abstract class PlantEditFixture{
        protected const int Ground = PartitionHeight - 1; // the top stone
        protected static readonly int3 Up = new(0, 1, 0), Down = new(0, -1, 0);
        protected static readonly float3 Look = math.normalize(new float3(0.2f, -0.3f, 1f));

        protected VoxelRegistry _registry;
        protected ChunkManager _manager;
        protected NativeParallelHashMap<int2, ChunkVoxelData> _chunks;
        protected VoxelEngineSettings _settings;
        protected PlantEdit _edit;

        [OneTimeSetUp]
        public void LoadVoxels(){
            Texture2D error = Resources.Load<Texture2D>("Artwork/TexErrorT");
            _registry = new VoxelRegistry();
            _registry.Initialize(Resources.Load<Texture2D>("Artwork/TexError"), error, error);
            foreach (VoxelDataPackage package in Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages")){
                foreach (Voxel voxel in package.voxel.Where(v => v)) _registry.Register(package.packagePrefix, voxel);
                _registry.RegisterPlants(package.plants);
            }

            _registry.FinalizeRegistry();
        }

        [OneTimeTearDown]
        public void DisposeVoxels(){
            _registry?.Dispose();
        }

        [SetUp]
        public void SetUp(){
            _settings = TestFixtures.CreateSettings(2);
            _manager = new ChunkManager(_settings){ Plants = _registry.Plants };
            _chunks = new NativeParallelHashMap<int2, ChunkVoxelData>(4, Allocator.Persistent);
            for (int x = 0; x <= 1; x++)
            for (int z = 0; z <= 1; z++){
                ChunkVoxelData data = new(2 * ChunkWidth * ChunkDepth);
                for (int column = 0; column < ChunkWidth * ChunkDepth; column++){
                    data.AddVoxels(Id("Stone"), Ground + 1);
                    data.AddVoxels(0, ChunkHeight - Ground - 1);
                }

                _chunks.Add(new int2(x, z), data);
            }

            _manager.AddChunks(_chunks); // the manager owns the chunk data from here on
            _edit = new PlantEdit(_registry, _manager.TryGetVoxel, _manager.ReadColumn);
        }

        [TearDown]
        public void TearDown(){
            _manager?.Dispose();
            if (_chunks.IsCreated) _chunks.Dispose();
            if (_settings) Object.DestroyImmediate(_settings);
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        protected ushort Id(string name){
            return _registry.GetIdOrThrow("std:" + name);
        }

        protected void Set(int3 cell, string name){
            _manager.SetVoxel(name == null ? (ushort)0 : Id(name), cell);
        }

        /// <summary>The asset name of the voxel in a cell, with ~ in a liquid and ^ upside down; "" for air.</summary>
        protected string At(int3 cell){
            ushort id = _manager.GetVoxel(cell);
            if (id == 0) return "";
            Assert.IsTrue(_registry.TryGet(id, out Voxel voxel));
            return voxel.name + ((_registry.OrientationOf(id) & O.UpsideDown) != 0 ? "^" : "") + (_registry.DryOf(id) != id ? "~" : "");
        }

        protected string[] Column(int3 from, int3 step, int count){
            return Enumerable.Range(0, count).Select(i => At(from + step * i)).ToArray();
        }

        protected void Commit(){
            _manager.SetVoxels(_edit.Writes);
        }

        /// <summary>A click with <paramref name="name" /> on the face of a cell.</summary>
        protected bool Click(string name, int3 cell, int3 normal, bool mayGrow = true){
            _edit.Clear();
            float3 point = (float3)cell + 0.5f + 0.5f * (float3)normal;
            bool placed = _edit.Place(Id(name), _manager.GetVoxel(cell), cell, normal, point, Look, mayGrow, out int3 _);
            if (placed) Commit();
            return placed;
        }

        protected void Break(int3 cell){
            _edit.Clear();
            _edit.Break(cell);
            Commit();
        }

        protected void FillWater(int3 from, int height){
            for (int y = 0; y < height; y++) Set(from + new int3(0, y, 0), "Water");
        }
    }
}
