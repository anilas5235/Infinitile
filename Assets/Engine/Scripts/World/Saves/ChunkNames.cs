using System;
using System.Collections.Generic;
using System.Text;
using Engine.Scripts.Data;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.WorldGen.Caves;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.World.Saves{
    /// <summary>
    ///     A voxel as a kept chunk names it. Ids move when a voxel is added to a package, so none is ever stored.
    /// </summary>
    internal struct VoxelKey : IEquatable<VoxelKey>{
        /// <summary>The base voxel's full name, <c>package:Name</c>.</summary>
        public FixedString32Bytes Name;

        public byte Orientation;

        /// <summary>The layers of a layered voxel (snow); 0 for any other.</summary>
        public byte Layers;

        /// <summary>1 when the voxel stands in its liquid.</summary>
        public byte InLiquid;

        public bool Equals(VoxelKey other){
            return Name.Equals(other.Name) && Orientation == other.Orientation && Layers == other.Layers && InLiquid == other.InLiquid;
        }

        public override int GetHashCode(){
            return Name.GetHashCode() ^ (Orientation << 8 | Layers << 16 | InLiquid << 24);
        }
    }

    /// <summary>
    ///     The names of voxels and biomes for the jobs that pack and unpack kept chunks. An own copy, so that a job may still run
    ///     when the registries go.
    /// </summary>
    internal struct ChunkNames : IDisposable{
        /// <summary>The place of a column without a biome, or with one this world does not have.</summary>
        internal const byte NoBiome = byte.MaxValue;

        [ReadOnly] internal NativeArray<VoxelKey> Voxels; // by voxel id
        [ReadOnly] internal NativeHashMap<VoxelKey, ushort> Ids;
        [ReadOnly] internal NativeArray<FixedString64Bytes> Biomes; // by index in the active biome set
        [ReadOnly] internal NativeArray<FixedString64Bytes> CaveBiomeNames; // by CaveBiome

        internal ChunkNames(VoxelRegistry registry, IReadOnlyList<string> biomes){
            List<KeyValuePair<ushort, FixedString32Bytes>> entries = registry.GetAllEntries();
            int count = 0;
            foreach (KeyValuePair<ushort, FixedString32Bytes> entry in entries) count = math.max(count, entry.Key + 1);
            Voxels = new NativeArray<VoxelKey>(count, Allocator.Persistent);
            Ids = new NativeHashMap<VoxelKey, ushort>(count, Allocator.Persistent);
            VoxelVariantTable variants = registry.GetVariantTable();
            foreach (KeyValuePair<ushort, FixedString32Bytes> entry in entries){
                ushort id = entry.Key;
                registry.TryGetName(variants.BaseOf(id), out FixedString32Bytes name);
                VoxelKey key = new(){
                    Name = name, Orientation = variants.OrientationOf(id), Layers = (byte)variants.LayersOf(id),
                    InLiquid = (byte)(variants.DryOf(id) == id ? 0 : 1)
                };
                Voxels[id] = key;
                if (!Ids.TryAdd(key, id))
                    VoxelEngineLogger.Error<ChunkNames>($"Voxels {Ids[key]} and {id} have the same name {name}: a kept chunk cannot tell them apart");
            }

            CaveBiomeNames = Texts(CaveBiomes.Names);
            Biomes = Texts(biomes);
        }

        /// <summary>Puts other biomes in the place of the old; no job may read the names.</summary>
        internal void SetBiomes(IReadOnlyList<string> biomes){
            NativeArray<FixedString64Bytes> next = Texts(biomes);
            Biomes.Dispose();
            Biomes = next;
        }

        private static NativeArray<FixedString64Bytes> Texts(IReadOnlyList<string> names){
            NativeArray<FixedString64Bytes> texts = new(names.Count, Allocator.Persistent);
            for (int i = 0; i < names.Count; i++){
                string name = names[i] ?? "";
                if (Encoding.UTF8.GetByteCount(name) > FixedString64Bytes.UTF8MaxLengthInBytes){
                    VoxelEngineLogger.Error<ChunkNames>($"The biome name '{name}' is longer than {FixedString64Bytes.UTF8MaxLengthInBytes} bytes: kept chunks forget this biome");
                    name = "";
                }

                texts[i] = new FixedString64Bytes(name);
            }

            return texts;
        }

        public void Dispose(){
            if (Voxels.IsCreated) Voxels.Dispose();
            if (Ids.IsCreated) Ids.Dispose();
            if (Biomes.IsCreated) Biomes.Dispose();
            if (CaveBiomeNames.IsCreated) CaveBiomeNames.Dispose();
        }
    }
}
